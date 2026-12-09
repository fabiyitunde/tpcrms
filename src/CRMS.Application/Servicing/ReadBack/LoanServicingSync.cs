using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing;

/// <param name="RunId">The reconciliation run this read belongs to, if any.</param>
/// <param name="Reconcile">Record exceptions and settle closed loans (ServicingReconciliationEnabled).
/// Without it the read still mirrors transactions and takes a snapshot, and works out whether the two
/// records agree, but records no exception.</param>
public sealed record ServicingSyncContext(Guid? RunId, string CorrelationId, bool Reconcile);

/// <summary>
/// Reads one facility's loan back from core banking and brings the CRMS's mirror up to it (CRMS-LR-005,
/// LR-006, LR-010): transactions, nightly-debit failures, the balance snapshot, the comparison with
/// the CRMS's record, and the portal updates that follow. Used by the nightly reconciliation and by
/// the staff "Refresh from core banking" button, so both see the same thing.
/// <para>
/// Core banking is never written to. When it cannot be read, the snapshot says Unavailable with no
/// figures and nothing else changes: no repayment is assumed and no balance is zeroed.
/// </para>
/// </summary>
public interface ILoanServicingSync
{
    Task<ServicingFacilitySyncCounts> SyncAsync(CreditFacility facility, ServicingSyncContext context, CancellationToken ct = default);
}

public class LoanServicingSync : ILoanServicingSync
{
    private readonly IFineractDirectService _cbs;
    private readonly ILoanServicingRepository _repo;
    private readonly ServicingPortalEventWriter _portal;
    private readonly IFinancialSwitches _switches;
    private readonly IUnitOfWork _uow;
    private readonly ServicingReadBackSettings _settings;
    private readonly ILogger<LoanServicingSync> _logger;
    private readonly Func<DateTime> _clock;
    private readonly IScheduleVersionRecorder? _schedules;
    private readonly ServicingLifecycleUpdates? _lifecycle;
    private readonly FacilityBookingCheck? _bookingCheck;
    private readonly IFacilitySettlementGate? _settlementGate;

    public LoanServicingSync(
        IFineractDirectService cbs, ILoanServicingRepository repo, ServicingPortalEventWriter portal, IFinancialSwitches switches,
        IUnitOfWork uow, ServicingReadBackSettings settings, ILogger<LoanServicingSync> logger, Func<DateTime>? clock = null,
        IScheduleVersionRecorder? schedules = null, ServicingLifecycleUpdates? lifecycle = null, FacilityBookingCheck? bookingCheck = null,
        IFacilitySettlementGate? settlementGate = null)
    {
        _settlementGate = settlementGate;
        _schedules = schedules;
        _lifecycle = lifecycle;
        _bookingCheck = bookingCheck;
        _cbs = cbs;
        _repo = repo;
        _portal = portal;
        _switches = switches;
        _uow = uow;
        _settings = settings;
        _logger = logger;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<ServicingFacilitySyncCounts> SyncAsync(CreditFacility facility, ServicingSyncContext context, CancellationToken ct = default)
    {
        if (facility.CbsLoanId is not { } loanId)
            return new ServicingFacilitySyncCounts(Skipped: true);

        var now = _clock();
        var existing = await _repo.GetEventsAsync(facility.Id, ct);
        var watermark = existing.Count == 0 ? (long?)null : existing.Max(e => e.CbsTransactionId);
        var latest = await _repo.GetLatestProjectionAsync(facility.Id, ct);
        var exceptions = await _repo.GetExceptionsAsync(facility.Id, ct);

        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
            return await RecordUnavailableAsync(facility, context, latest, exceptions, watermark, read.Error, now, ct);

        var loan = read.Value;

        // 1. Transactions, idempotently, with their channel.
        var ledger = LoanEventLedger.Apply(facility.Id, facility.Currency, existing, loan.Transactions,
            tx => RepaymentChannelRules.Infer(tx, _settings.GrainOffsetPaymentTypeId), now, context.CorrelationId);
        foreach (var ev in ledger.Added)
            await _repo.AddEventAsync(ev, ct);
        var events = existing.Concat(ledger.Added).ToList();

        // 2. The nightly debit's history for this loan: failures recorded once; successes name the channel
        //    of repayments core banking recorded without one.
        var (newFailures, successfulDebits) = await ReadStandingInstructionsAsync(facility, loan, events, now, context, ct);

        // 2b. The schedule (CRMS-LR-004): a new version when core banking's schedule changed. A change nobody
        //     approved in the CRMS is held, and becomes a finding like any other difference.
        ServicingFinding? scheduleFinding = null;
        if (_schedules is not null
            && await _switches.IsOnAsync(FinancialSwitchNames.ScheduleVersionsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
        {
            var captured = await _schedules.CaptureAsync(facility, loan,
                new ScheduleCaptureRequest(ScheduleVersionSource.ReadBack, "Read back from core banking.", context.CorrelationId, RaiseExceptions: false), ct);
            scheduleFinding = captured.Finding;
        }

        // 3. Compare, and hold what differs. A difference a person has resolved, with the same figures
        //    on both sides, is not raised again; it is no longer open, so it does not hold the status.
        //    While ServicingPortalLifecycleUpdates is on, the booking is also checked against its case (LR-006
        //    L6-BOOKVAL): a difference is held like any other, and keeps every update about the facility back.
        var compared = ServicingReconciliationRules.Compare(facility, loan, events, ledger, successfulDebits);
        if (scheduleFinding is not null)
            compared.Add(scheduleFinding);
        if (_bookingCheck is not null && await _bookingCheck.EnabledAsync(facility, ct))
            compared.AddRange(await _bookingCheck.FindingsAsync(facility, ct));
        var findings = WithoutResolved(compared, exceptions);
        var bookingHeld = findings.Any(f => FacilityBookingCheck.IsCheckType(f.Type))
                          || exceptions.Any(x => x.Status == ServicingExceptionStatus.Open && FacilityBookingCheck.IsCheckType(x.ExceptionType));
        var (opened, cleared, open) = context.Reconcile
            ? await RecordExceptionsAsync(facility, exceptions, findings, context, now, ct)
            : (0, 0, OpenAfter(exceptions, findings));
        var status = open == 0 ? ServicingReconciliationStatus.Clean : ServicingReconciliationStatus.Mismatch;

        // 4. The balance snapshot: a new version only when something in it changed.
        var newWatermark = loan.Transactions.Count == 0 ? watermark : Math.Max(watermark ?? 0, loan.Transactions.Max(t => t.Id));
        var figures = BalanceProjectionBuilder.Build(loan, facility.Currency, events);
        LoanBalanceProjection? added = null;
        LoanBalanceProjection current;
        if (latest is not null && latest.SameAs(figures, status, open))
        {
            latest.Reconfirm(loan.ReadAtUtc, newWatermark, context.CorrelationId);
            current = latest;
        }
        else
        {
            added = LoanBalanceProjection.Available(facility.Id, (latest?.ProjectionVersion ?? 0) + 1, loan.ReadAtUtc, figures,
                status, open, newWatermark, context.CorrelationId);
            await _repo.AddProjectionAsync(added, ct);
            current = added;
        }

        // 5. Settlement: core banking closed the loan, and the CRMS's record agrees with nothing open. While mixed
        //    repayment is on (CRMS-LR-011 MX-SETTLE, MX-OVERPAID) the gate also asks that no reservation is open, every
        //    posting is reconciled and no excess is unresolved; an overpaid loan is Overpaid until its refund is done,
        //    then settles once core banking closes it.
        var gate = _settlementGate is null ? null : await _settlementGate.CheckAsync(facility, ct);
        if (context.Reconcile && gate is { Applies: true } && loan.Loan.StatusCode == ServicingReconciliationRules.CbsOverpaid)
            facility.MarkOverpaidFromCoreBanking();
        // An Overpaid facility follows core banking back to Active once core banking holds the loan active again (the
        // overpaying repayment was reversed), whether or not mixed repayment is still on: the borrower owes money again.
        if (context.Reconcile && loan.Loan.StatusCode == ServicingReconciliationRules.CbsActive)
            facility.MarkActiveFromCoreBanking();
        var closedAndClean = context.Reconcile && loan.Loan.StatusCode == ServicingReconciliationRules.CbsClosed
                             && status == ServicingReconciliationStatus.Clean && open == 0 && gate?.Blockers.Count is null or 0;
        // An Overpaid facility settles the same way once core banking closes it. With mixed repayment on, the gate's
        // blockers (above) already hold it until the refund case is resolved; with the switch turned off afterwards
        // (its documented rollback), nothing else would ever move it, so it is not made to wait for the gate.
        var settled = closedAndClean && (facility.MarkSettledFromCoreBanking() || facility.MarkSettledAfterRefund());

        // 6. What the portal is told, only once each, only while the switch is on.
        //    A booking that does not match its case tells the portal nothing until a person resolves it.
        //    A historical loan whose opening balance is still under certification (CRMS-LR-015) tells the portal nothing:
        //    nothing about it is final until IC and FC have certified it.
        if (Programmes.ServicingPortalTracks.Sends(facility.Track) && !bookingHeld
            && facility.OpeningStanding != FacilityOpeningBalanceStatus.UnderCertification
            && await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            await RaisePortalEventsAsync(facility, events, newFailures, added, current, status, loan.Loan.StatusCode, loan.Loan.Status,
                settled, now, context, ct);

        await _uow.SaveChangesAsync(ct);

        return new ServicingFacilitySyncCounts(
            Clean: status == ServicingReconciliationStatus.Clean,
            EventsAdded: ledger.NewTransactions,
            ReversalsAdded: ledger.Reversals,
            AdjustmentsAdded: ledger.Adjustments,
            DebitFailuresAdded: newFailures.Count,
            ExceptionsOpened: opened,
            ExceptionsCleared: cleared);
    }

    private async Task<ServicingFacilitySyncCounts> RecordUnavailableAsync(
        CreditFacility facility, ServicingSyncContext context, LoanBalanceProjection? latest,
        IReadOnlyList<ServicingReconciliationException> exceptions, long? watermark, string error, DateTime now, CancellationToken ct)
    {
        _logger.LogWarning("Servicing read-back: core banking could not be read for facility {Reference}: {Error}", facility.FacilityReference, error);

        if (latest is { IsAvailable: false })
            latest.Reconfirm(now, watermark, context.CorrelationId, error);
        else
            await _repo.AddProjectionAsync(LoanBalanceProjection.Unavailable(
                facility.Id, (latest?.ProjectionVersion ?? 0) + 1, now, error, watermark, context.CorrelationId), ct);

        var opened = 0;
        if (context.Reconcile)
        {
            var finding = new ServicingFinding(ServicingExceptionType.CoreBankingUnavailable, ServicingExceptionSeverity.Medium,
                "a readable loan", "not readable", error);
            var existing = exceptions.FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open && x.ExceptionType == finding.Type);
            if (existing is not null)
                existing.SeenAgain(finding.Expected, finding.Actual, finding.Detail, finding.Severity, context.RunId, now);
            else
            {
                await _repo.AddExceptionAsync(ServicingReconciliationException.Open(facility.Id, facility.FacilityReference, finding.Type,
                    finding.Severity, finding.Expected, finding.Actual, finding.Detail, context.RunId, now), ct);
                opened = 1;
            }
        }

        await _uow.SaveChangesAsync(ct);
        return new ServicingFacilitySyncCounts(Unavailable: true, ExceptionsOpened: opened);
    }

    private async Task<(List<ServicingDebitFailure> NewFailures, List<FineractStandingInstructionRun> Successful)> ReadStandingInstructionsAsync(
        CreditFacility facility, FineractLoanWithTransactions loan, List<LoanFinancialEvent> events, DateTime now,
        ServicingSyncContext context, CancellationToken ct)
    {
        var added = new List<ServicingDebitFailure>();
        if (loan.LinkedAccountId is null && loan.ClientId is null)
            return (added, []);

        var today = CreditFacility.BankDate(now);
        var history = await _cbs.GetStandingInstructionHistoryAsync(new StandingInstructionHistoryQuery(
            ClientId: loan.LinkedAccountId is null ? loan.ClientId : null,
            FromAccountId: loan.LinkedAccountId,
            FromDate: DebitHistoryFrom(facility, today, _settings.DebitFailureLookbackDays),
            ToDate: today.AddDays(1)), ct);
        if (history.IsFailure)
        {
            // Not knowing about a failed debit changes no balance; the next read starts from the same day,
            // so nothing in between is missed.
            _logger.LogWarning("Servicing read-back: standing-instruction history could not be read for {Reference}: {Error}",
                facility.FacilityReference, history.Error);
            return (added, []);
        }

        var forLoan = history.Value
            .Where(r => r.ToAccountId == facility.CbsLoanId
                        && (r.ToAccountTypeId is null || r.ToAccountTypeId == FineractStandingInstructionRun.LoanAccountType))
            .ToList();

        var successful = forLoan.Where(r => r.Succeeded).ToList();
        foreach (var ev in events.Where(e => RepaymentChannelRules.MatchesStandingInstruction(e, successful)))
            ev.AttributeChannel(RepaymentChannel.StandingInstruction);

        foreach (var run in forLoan.Where(r => !r.Succeeded && r.ExecutionDate is not null))
        {
            if (await _repo.DebitFailureExistsAsync(run.HistoryKey, ct))
                continue;
            var failure = ServicingDebitFailure.Record(facility.Id, facility.CbsLoanId!.Value, run.StandingInstructionId, run.HistoryKey,
                run.ExecutionDate!.Value, run.Amount, run.FromAccountNo, run.ErrorLog, now, context.CorrelationId);
            await _repo.AddDebitFailureAsync(failure, ct);
            added.Add(failure);
        }

        // Read without error through today. Today is read again next time, since tonight's debit may not
        // have run yet; a run already recorded is not recorded twice. Only a read that reconciles moves
        // the day on: a staff refresh with reconciliation off checks no debit against the loan, so moving
        // it would let the next reconciling read start after debits nobody checked.
        if (context.Reconcile)
            facility.RecordDebitHistoryRead(today);
        return (added, successful);
    }

    /// <summary>
    /// Where a read of the standing-instruction history starts: the last day already read without error,
    /// so failures that happened while the job was down are still found, however long that was. The
    /// first read of a facility, with nothing read before, looks back <paramref name="firstReadDays"/> days.
    /// </summary>
    public static DateOnly DebitHistoryFrom(CreditFacility facility, DateOnly today, int firstReadDays)
    {
        if (facility.DebitHistoryReadThrough is { } through)
            return through > today ? today : through;
        return today.AddDays(-Math.Max(1, firstReadDays));
    }

    /// <summary>Drops the findings a person has already resolved. A facility-wide type is dropped when a
    /// resolved exception holds exactly these figures (several findings of the type joined), and never
    /// while the type has an open exception. A finding about one thing (a debit) is dropped when that
    /// thing's exception was resolved, or, for rows from before the key was kept, when a resolved
    /// exception of the type holds the same figures: a resolved debit is never raised again.</summary>
    private static List<ServicingFinding> WithoutResolved(List<ServicingFinding> findings, IReadOnlyList<ServicingReconciliationException> exceptions)
    {
        var resolved = exceptions.Where(x => x.Status == ServicingExceptionStatus.Resolved).ToList();
        if (resolved.Count == 0)
            return findings;
        var openTypes = exceptions.Where(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey is null)
            .Select(x => x.ExceptionType).ToHashSet();
        var settled = findings.Where(f => f.SubjectKey is null).GroupBy(f => f.Type)
            .Where(g => !openTypes.Contains(g.Key))
            .Where(g =>
            {
                var merged = Merge(g);
                return resolved.Any(x => x.ExceptionType == g.Key && x.SubjectKey is null && x.ResolvedFor(merged.Expected, merged.Actual));
            })
            .Select(g => g.Key)
            .ToHashSet();
        return findings.Where(f => f.SubjectKey is null
                ? !settled.Contains(f.Type)
                : !resolved.Any(x => x.ExceptionType == f.Type
                                     && (x.SubjectKey == f.SubjectKey || (x.SubjectKey is null && x.ResolvedFor(f.Expected, f.Actual)))))
            .ToList();
    }

    private static ServicingFinding Merge(IEnumerable<ServicingFinding> ofOneType)
    {
        var group = ofOneType.ToList();
        return group.Count == 1 ? group[0] : new ServicingFinding(group[0].Type, group.Max(x => x.Severity),
            string.Join("; ", group.Select(x => x.Expected)), string.Join("; ", group.Select(x => x.Actual)),
            string.Join(" ", group.Select(x => x.Detail)));
    }

    /// <summary>What becomes one exception: one per facility-wide type (several findings of it joined), and
    /// one per thing for findings that name one.</summary>
    private static List<ServicingFinding> Grouped(List<ServicingFinding> findings) =>
        findings.Where(f => f.SubjectKey is null).GroupBy(f => f.Type).Select(Merge)
            .Concat(findings.Where(f => f.SubjectKey is not null).GroupBy(f => (f.Type, f.SubjectKey)).Select(g => g.First()))
            .ToList();

    /// <summary>The open exception a finding is found again on, if any. A finding about one thing matches
    /// that thing's exception; failing that, an open exception of its type raised before keys were kept
    /// and holding the same figures, which it then takes over.</summary>
    private static ServicingReconciliationException? Held(IEnumerable<ServicingReconciliationException> open, ServicingFinding f) =>
        f.SubjectKey is null
            ? open.FirstOrDefault(x => x.ExceptionType == f.Type && x.SubjectKey is null)
            : open.FirstOrDefault(x => x.ExceptionType == f.Type && x.SubjectKey == f.SubjectKey)
              ?? open.FirstOrDefault(x => x.ExceptionType == f.Type && x.SubjectKey is null
                                          && x.Expected == Cut(f.Expected, 500) && x.Actual == Cut(f.Actual, 500));

    /// <summary>How many exceptions would be open after recording these findings, without recording any:
    /// for a read that does not reconcile.</summary>
    private static int OpenAfter(IReadOnlyList<ServicingReconciliationException> exceptions, List<ServicingFinding> findings)
    {
        var open = exceptions.Where(x => x.Status == ServicingExceptionStatus.Open).ToList();
        var unclaimed = open.ToList();
        var matched = new HashSet<ServicingReconciliationException>();
        var added = 0;
        foreach (var f in Grouped(findings))
        {
            var held = Held(unclaimed, f);
            if (held is null) { added++; continue; }
            matched.Add(held);
            if (f.SubjectKey is not null) unclaimed.Remove(held);
        }
        return added + open.Count(x => (matched.Contains(x) || !ServicingReconciliationRules.ClearsItself(x.ExceptionType))
                                       && !ServicingReconciliationRules.IsHistoricalReminder(x.ExceptionType));
    }

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;

    private async Task<(int Opened, int Cleared, int Open)> RecordExceptionsAsync(
        CreditFacility facility, IReadOnlyList<ServicingReconciliationException> exceptions, List<ServicingFinding> findings,
        ServicingSyncContext context, DateTime now, CancellationToken ct)
    {
        int opened = 0, cleared = 0;
        var open = exceptions.Where(x => x.Status == ServicingExceptionStatus.Open).ToList();
        var seen = new HashSet<ServicingReconciliationException>();

        // One open exception per facility-wide type; several findings of one type (two missing
        // transactions) are one exception whose detail names them all. A debit that never reached the
        // loan is its own exception, found again by its history key, so a second such debit neither
        // overwrites the first nor sets aside a resolution proposed for it.
        foreach (var f in Grouped(findings))
        {
            var held = Held(open.Where(x => !seen.Contains(x)), f);
            if (held is not null)
            {
                if (f.SubjectKey is not null)
                    held.AdoptSubjectKey(f.SubjectKey);
                held.SeenAgain(f.Expected, f.Actual, f.Detail, f.Severity, context.RunId, now);
                seen.Add(held);
            }
            else
            {
                var x = ServicingReconciliationException.Open(facility.Id, facility.FacilityReference, f.Type, f.Severity,
                    f.Expected, f.Actual, f.Detail, context.RunId, now, subjectKey: f.SubjectKey);
                await _repo.AddExceptionAsync(x, ct);
                open.Add(x);
                seen.Add(x);
                opened++;
            }
        }

        foreach (var x in open.Where(x => !seen.Contains(x) && ServicingReconciliationRules.ClearsItself(x.ExceptionType)).ToList())
        {
            x.Clear(context.RunId, now);
            cleared++;
        }

        // A reminder about a certified historical opening (CRMS-LR-015) stays in the register but is not a difference with core banking.
        return (opened, cleared, open.Count(x => x.Status == ServicingExceptionStatus.Open && !ServicingReconciliationRules.IsHistoricalReminder(x.ExceptionType)));
    }

    private async Task RaisePortalEventsAsync(
        CreditFacility facility, List<LoanFinancialEvent> events, List<ServicingDebitFailure> newFailures,
        LoanBalanceProjection? newProjection, LoanBalanceProjection current, ServicingReconciliationStatus status, int cbsStatusCode,
        string? cbsStatus, bool settled, DateTime now, ServicingSyncContext context, CancellationToken ct)
    {
        var raised = await _repo.GetPortalEventsAsync(facility.Id, ct);
        var known = raised.Select(e => e.DedupKey).ToHashSet(StringComparer.Ordinal);
        var confirmedEventIds = raised.Where(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed)
            .ToDictionary(e => e.DedupKey, e => e.EventId, StringComparer.Ordinal);

        foreach (var original in events.Where(e => e.Revision == 0 && e.EventType == LoanFinancialEventType.Repayment)
                     .OrderBy(e => e.CbsTransactionId))
        {
            // CRMS-LR-015 H-CUT, HIST-017: a repayment in the certified opening balance is history, already in the opening
            // figures the portal was given; it is never told again as a new repayment.
            if (facility.InCertifiedOpening(original.CbsTransactionId, original.ValueDate))
                continue;
            var rows = events.Where(e => e.CbsTransactionId == original.CbsTransactionId).ToList();
            var confirmedKey = ServicingPortalEventWriter.RepaymentConfirmedKey(facility.Id, original.CbsTransactionId);

            // Confirmed only once the loan reconciles; a mismatch holds it until a clean read.
            if (!original.IsReversed && status == ServicingReconciliationStatus.Clean)
            {
                var net = LoanEventLedger.Net(rows);
                var ev = await _portal.RaiseAsync(facility, RhshfCallbackEventType.RepaymentConfirmed, confirmedKey, now,
                    context.CorrelationId, known, env => env with
                    {
                        Repayment = new PortalRepaymentPayload(original.CbsTransactionId, original.ExternalId, original.ValueDate,
                            original.PostingDate, original.ConfirmationStatus.ToString().ToUpperInvariant(), net.Amount, net.Applied,
                            net.Overpayment, net.Principal, net.Interest, net.Fees, net.Penalties,
                            ServicingPortalVocabulary.Source(original.Channel), ServicingPortalVocabulary.Channel(original.Channel),
                            original.PaymentType, rows.LastOrDefault(r => r.OutstandingAfter is not null)?.OutstandingAfter),
                    }, ct);
                if (ev is not null)
                    confirmedEventIds[confirmedKey] = ev.EventId;
            }

            // A reversal is told only about a repayment the portal was told about.
            if (original.IsReversed && confirmedEventIds.TryGetValue(confirmedKey, out var originalEventId))
            {
                var reversal = rows.FirstOrDefault(r => r.EventType == LoanFinancialEventType.Reversal);
                if (reversal is null)
                    continue;
                await _portal.RaiseAsync(facility, RhshfCallbackEventType.RepaymentReversed,
                    ServicingPortalEventWriter.RepaymentReversedKey(facility.Id, original.CbsTransactionId), now, context.CorrelationId, known,
                    env => env with
                    {
                        Reversal = new PortalRepaymentReversalPayload(original.CbsTransactionId, originalEventId, original.ValueDate,
                            -reversal.Amount, -reversal.PrincipalPortion, -reversal.InterestPortion, -reversal.FeePortion,
                            -reversal.PenaltyPortion, -reversal.OverpaymentPortion, reversal.FirstSeenAt),
                    }, ct);
            }
        }

        foreach (var failure in newFailures)
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.RepaymentDebitFailed,
                ServicingPortalEventWriter.DebitFailedKey(failure.HistoryKey), now, context.CorrelationId, known,
                env => env with
                {
                    DebitFailure = new PortalDebitFailurePayload(failure.ExecutionDate, failure.AmountDue, failure.Reason,
                        facility.RepaymentAccountNumberMasked),
                }, ct);

        if (newProjection is { IsAvailable: true })
        {
            // The totals block only while its own switch is on (CRMS-LR-006 §7): the portal sees nothing new before.
            PortalBalanceTotals? totals = null;
            if (await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalBalanceTotals, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
                totals = ServicingPortalVocabulary.Totals(facility, newProjection,
                    newProjection.ReconciliationStatus == ServicingReconciliationStatus.Clean
                        ? newProjection.AsOf
                        : await _repo.GetLastReconciledAtAsync(facility.Id, ct));
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.BalanceUpdated,
                ServicingPortalEventWriter.BalanceUpdatedKey(facility.Id, newProjection.ProjectionVersion), now, context.CorrelationId, known,
                env => env with { Balance = ServicingPortalVocabulary.Balance(newProjection, totals: totals) }, ct);
        }

        // The facility and schedule families (LR-006 section 5, 6), only while their own switch is on. Closed goes
        // before settled, in the facility family's order.
        var settles = (settled || facility.Status == CreditFacilityStatus.Settled)
                      && cbsStatusCode == ServicingReconciliationRules.CbsClosed && status == ServicingReconciliationStatus.Clean
                      && current.OpenExceptionCount == 0;
        if (_lifecycle is not null && await _lifecycle.EnabledAsync(facility, ct))
        {
            var projections = (await _repo.GetProjectionsAsync(facility.Id, ct))
                .Select(p => p.Id == current.Id ? current : p).ToList();
            if (projections.All(p => p.Id != current.Id))
                projections.Add(current);
            await _lifecycle.RaiseAsync(facility, raised, projections, current, status, cbsStatusCode, cbsStatus, settles, now,
                context.CorrelationId, known, ct);
        }

        // Settled is told when core banking closed the loan and it reconciles with nothing open, whether
        // or not this read is the one that moved the facility.
        if ((settled || facility.Status == CreditFacilityStatus.Settled)
            && cbsStatusCode == ServicingReconciliationRules.CbsClosed && status == ServicingReconciliationStatus.Clean
            && current.OpenExceptionCount == 0)
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.FacilitySettled,
                ServicingPortalEventWriter.FacilitySettledKey(facility.Id), now, context.CorrelationId, known,
                env => env with
                {
                    Settlement = new PortalSettlementPayload(now, current.ProjectionVersion, current.ConfirmedRepaymentsTotal, current.OverpaidCredit),
                }, ct);
    }
}
