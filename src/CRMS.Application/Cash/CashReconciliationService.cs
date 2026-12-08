using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Cash;

/// <summary>
/// Three-way reconciliation of the collection-account route (CRMS-LR-010 §11, CS-RECON3, DOD-08): each bank credit is
/// compared with the core banking loan posting it became and with the CRMS record of the loan (the transaction mirror),
/// on identity, amount, currency, facility, posting reference and reversal. The state is kept on the receipt; every
/// difference is an exception in the one servicing exception register, on the facility, keyed to the receipt, and holds
/// further postings on that loan until a person resolves it. Nothing is adjusted to make the three agree.
/// <para>
/// The borrower's-own-account route (the nightly debit) is reconciled by the nightly servicing reconciliation, which
/// compares each standing-instruction debit with the loan posting (DebitWithoutLoanPosting).
/// </para>
/// </summary>
public class CashReconciliationService
{
    private readonly ICashRepaymentRepository _cash;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialPostingRepository _postings;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly CashRepaymentSettings _settings;
    private readonly ILogger<CashReconciliationService> _logger;
    private readonly TimeProvider _clock;
    private readonly ILoanServicingSync? _sync;
    private readonly PostingExceptions _exceptions;
    private readonly IRepaymentReservationRepository? _reservations;

    public CashReconciliationService(ICashRepaymentRepository cash, ICreditFacilityRepository facilities, IFinancialPostingRepository postings,
        ILoanServicingRepository servicing, IFinancialSwitches switches, IRoleRepository roles, CashRepaymentSettings settings,
        ILogger<CashReconciliationService> logger, TimeProvider? clock = null, ILoanServicingSync? sync = null,
        IRepaymentReservationRepository? reservations = null)
    {
        _reservations = reservations;
        _cash = cash;
        _facilities = facilities;
        _postings = postings;
        _servicing = servicing;
        _switches = switches;
        _roles = roles;
        _settings = settings;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _sync = sync;
        _exceptions = new PostingExceptions(servicing);
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public static string KeyOf(Guid lineId) => $"CASH:{lineId:N}:";

    /// <summary>A person runs it (staff screen or API).</summary>
    public async Task<ApplicationResult<CashReconciliationRunDto>> RunAsync(Guid? collectionAccountId, DateOnly? from, DateOnly? to, Guid userId,
        string userName, CancellationToken ct = default)
    {
        if (userId == Guid.Empty || !CashPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), CashPermissions.Reconcile))
            return ApplicationResult<CashReconciliationRunDto>.Failure("Only Internal Control, Financial Control or GM Finance can run the cash reconciliation.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CashCollectionAccountRoute, null, null, ct))
            return ApplicationResult<CashReconciliationRunDto>.Failure(CollectionRouteService.RouteOff);
        return ApplicationResult<CashReconciliationRunDto>.Success(await ReconcileAsync(collectionAccountId, from, to, userName, ct));
    }

    /// <summary>One run over the credits of one collection account (or all of them) in a period (or all time).</summary>
    public async Task<CashReconciliationRunDto> ReconcileAsync(Guid? collectionAccountId, DateOnly? from, DateOnly? to, string startedBy,
        CancellationToken ct = default)
    {
        var now = Now;
        var account = collectionAccountId is { } aid ? await _cash.GetAccountAsync(aid, ct) : null;
        var run = CashReconciliationRun.Start(collectionAccountId, account?.AccountNumber, from, to, startedBy, now);
        await _cash.AddRunAsync(run, ct);
        await _cash.TrySaveAsync(ct);

        try
        {
            var credits = await _cash.GetCreditsAsync(collectionAccountId, from, to, ct);
            await RefreshMirrorsAsync(credits, ct);

            int reconciled = 0, pending = 0, exceptions = 0;
            decimal posted = 0, held = 0, inFlight = 0, returned = 0;
            var duplicates = DuplicatesSuspected(credits);
            var mirrors = new Dictionary<Guid, IReadOnlyList<LoanFinancialEvent>>();

            foreach (var listed in credits)
            {
                var line = await _cash.GetLineAsync(listed.Id, ct);
                if (line is null) continue;
                var suspense = await _cash.GetSuspenseOfLineAsync(line.Id, ct);
                held += suspense.Sum(s => s.Remaining + s.PendingAmount);

                var outcome = await CheckLineAsync(line, suspense, duplicates.Contains(line.Id), mirrors, now, ct);
                posted += outcome.Posted;
                inFlight += outcome.InFlight;
                returned += outcome.Returned;
                line.RecordReconciliation(outcome.State, outcome.Detail, now);

                var facilityId = outcome.OnFacility ?? line.FacilityId ?? suspense.Select(s => s.FacilityId).FirstOrDefault(f => f is not null);
                var facility = facilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
                if (outcome.Exception is { } type && facility is not null)
                {
                    await _exceptions.ClearAsync(facility.Id, KeyOf(line.Id), now, ct, type);
                    await _exceptions.RaiseAsync(facility, KeyOf(line.Id) + type, type, Severity(type), outcome.Expected, outcome.Actual, outcome.Detail, now, ct);
                    exceptions++;
                }
                else if (facility is not null && outcome.State is CashReconciliationState.Reconciled)
                    await _exceptions.ClearAsync(facility.Id, KeyOf(line.Id), now, ct);

                if (outcome.State == CashReconciliationState.Reconciled) reconciled++;
                else if (outcome.Exception is null) pending++;
                await _cash.TrySaveAsync(ct);
            }

            exceptions += await PostingsWithoutBankCreditAsync(now, ct);
            await _cash.TrySaveAsync(ct);

            var tracked = await _cash.GetRunsAsync(50, ct);
            var mine = tracked.FirstOrDefault(r => r.Id == run.Id) ?? run;
            mine.Complete(credits.Count, reconciled, pending, exceptions, credits.Sum(c => c.Amount), posted, held + inFlight + returned, Now);
            await _cash.TrySaveAsync(ct);
            _logger.LogInformation("Cash reconciliation: {Checked} receipts, {Reconciled} reconciled, {Pending} pending, {Exceptions} exceptions, difference {Difference}",
                mine.ReceiptsChecked, reconciled, pending, exceptions, mine.Difference);
            return CashReconciliationRunDto.From(mine);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Cash reconciliation failed");
            var tracked = (await _cash.GetRunsAsync(50, ct)).FirstOrDefault(r => r.Id == run.Id) ?? run;
            tracked.Fail(ex.Message, Now);
            await _cash.TrySaveAsync(ct);
            return CashReconciliationRunDto.From(tracked);
        }
    }

    private sealed record LineOutcome(CashReconciliationState State, ServicingExceptionType? Exception, string Expected, string Actual, string Detail,
        decimal Posted, decimal InFlight, decimal Returned, Guid? OnFacility = null);

    private async Task<LineOutcome> CheckLineAsync(CashStatementLine line, IReadOnlyList<CashSuspenseItem> suspense, bool duplicate,
        Dictionary<Guid, IReadOnlyList<LoanFinancialEvent>> mirrors, DateTime now, CancellationToken ct)
    {
        var money = $"{line.Currency} {line.Amount:N2}";
        var pastGrace = CreditFacility.BankDate(now).DayNumber - CreditFacility.BankDate(line.ReceivedAt).DayNumber > _settings.BankCreditPostingGraceDays;

        switch (line.Status)
        {
            case CashLineStatus.Received or CashLineStatus.Matched or CashLineStatus.AwaitingApproval:
                return Pending(line, money, pastGrace, line.AppliedAmount ?? line.Amount, "the receipt is waiting for its two-person approval");

            case CashLineStatus.Suspense:
            {
                // The bank credit is accounted for by what was allocated from it (each allocation checked like a posting) and what is still held.
                decimal postedHere = 0, inFlightHere = 0;
                foreach (var item in suspense)
                    for (var n = 1; n <= item.AllocationCount; n++)
                    {
                        var instruction = await _postings.FindBySourceAsync(PostingSourceSystem.Crms, CashSuspenseItem.SourceIdOf(item.Id, n),
                            FinancialTransactionType.CashRepayment, ct);
                        if (instruction is null) continue;
                        var check = await CheckPostingAsync(instruction, instruction.Amount, instruction.FacilityId, line.Currency, returned: false, mirrors, now, ct);
                        if (check.Exception is not null || check.State != CashReconciliationState.Reconciled)
                            return check;
                        postedHere += check.Posted;
                        inFlightHere += check.InFlight;
                    }
                return new LineOutcome(CashReconciliationState.Reconciled, null, money, money,
                    "Held in suspense or allocated through approved postings that core banking holds.", postedHere, inFlightHere, 0);
            }

            case CashLineStatus.PostingRaised or CashLineStatus.ReservedForMixed:
            {
                // A mixed repayment's cash component is carried by the posting its reservation names (CRMS-LR-011).
                var postingId = line.PostingInstructionId ?? (line.Status == CashLineStatus.ReservedForMixed && line.ReservationId is { } rid && _reservations is not null
                    ? (await _reservations.GetReservationAsync(rid, ct))?.PostingInstructionId : null);
                var instruction = postingId is { } pid ? await _postings.GetAsync(pid, ct) : null;
                if (instruction is null)
                    return Pending(line, money, pastGrace, line.AppliedAmount ?? 0, "the posting instruction could not be found");
                if (duplicate)
                    return new LineOutcome(CashReconciliationState.DuplicateSuspected, ServicingExceptionType.CashDuplicateSuspected, "one receipt",
                        "another receipt with the same payer, amount and value date on the same loan",
                        $"Bank line {line.LineReference} ({money}, {line.ValueDate:dd MMM yyyy}, payer {line.PayerAccountMasked ?? "not given"}) looks like another " +
                        $"receipt already posted to {line.FacilityReference}. Check with the bank whether the money came twice.",
                        instruction.Status == PostingStatus.Confirmed ? instruction.AmountOnLoan : 0, 0, 0);
                return await CheckPostingAsync(instruction, line.AppliedAmount ?? 0, line.FacilityId!.Value, line.Currency, returned: false, mirrors, now, ct);
            }

            case CashLineStatus.Returned:
            {
                if (line.StatusBeforeReturn != CashLineStatus.PostingRaised || line.PostingInstructionId is not { } pid)
                {
                    // Returned from suspense or as a mixed repayment's cash component: a posting raised from it before the return
                    // (a suspense allocation, the mixed posting) is money core banking holds that the bank took back.
                    var standing = await PostingsCarryingAsync(line, suspense, ct);
                    if (standing.Count > 0)
                        return new LineOutcome(CashReconciliationState.ReversalMismatch, ServicingExceptionType.CashReversalMismatch, "nothing on a loan",
                            string.Join(", ", standing.Select(i => $"{i.Reference} {i.Status}")),
                            $"The bank took back receipt {line.LineReference} ({money}), but " +
                            string.Join(", ", standing.Select(i => $"posting {i.Reference} of {i.Currency} {i.AmountOnLoan:N2} on {i.FacilityReference} ({i.Status})")) +
                            " was raised from it before the return. It must be reversed through its own reversal approval; the cash route does not reverse it by itself.",
                            standing.Where(i => i.Status == PostingStatus.Confirmed).Sum(i => i.AmountOnLoan), 0, 0, standing[0].FacilityId);
                    // A posting raised from it and since reversed (through its own approval, CRMS-LR-014) leaves the receipt reconciled; the
                    // loan it was on is named so the reversal difference raised there is cleared.
                    var reversedOn = (await PostingsCarryingAsync(line, suspense, ct, includeSettled: true)).FirstOrDefault(i => i.Status == PostingStatus.Reversed)?.FacilityId;
                    return new LineOutcome(CashReconciliationState.Reconciled, null, money, money,
                        reversedOn is null ? "Returned by the bank before it reached a loan." : "Returned by the bank; what was posted from it has been reversed.",
                        0, 0, line.Amount - suspense.Sum(s => s.Remaining + s.PendingAmount), reversedOn);
                }
                var instruction = await _postings.GetAsync(pid, ct);
                if (instruction is null)
                    return Pending(line, money, pastGrace, 0, "the posting instruction could not be found");
                var check = await CheckPostingAsync(instruction, line.AppliedAmount ?? 0, line.FacilityId!.Value, line.Currency, returned: true, mirrors, now, ct);
                return check.State == CashReconciliationState.Reconciled ? check with { Returned = line.AppliedAmount ?? 0 } : check;
            }

            default:
                return new LineOutcome(CashReconciliationState.NotChecked, null, money, money, "Not a receipt.", 0, 0, 0);
        }
    }

    /// <summary>The postings raised from a credit other than as its own receipt (a suspense allocation, a mixed repayment's
    /// posting) that still stand or are on their way: none was refused, failed or reversed.</summary>
    private async Task<List<FinancialPostingInstruction>> PostingsCarryingAsync(CashStatementLine line, IReadOnlyList<CashSuspenseItem> suspense,
        CancellationToken ct, bool includeSettled = false)
    {
        var found = new Dictionary<Guid, FinancialPostingInstruction>();
        var ids = new List<Guid>();
        if (line.PostingInstructionId is { } own) ids.Add(own);
        if (line.ReservationId is { } rid && _reservations is not null && (await _reservations.GetReservationAsync(rid, ct))?.PostingInstructionId is { } carried)
            ids.Add(carried);
        foreach (var id in ids)
            if (await _postings.GetAsync(id, ct) is { } i) found[i.Id] = i;
        foreach (var item in suspense)
            for (var n = 1; n <= item.AllocationCount; n++)
                if (await _postings.FindBySourceAsync(PostingSourceSystem.Crms, CashSuspenseItem.SourceIdOf(item.Id, n), FinancialTransactionType.CashRepayment, ct)
                    is { } i)
                    found[i.Id] = i;
        return includeSettled ? found.Values.ToList()
            : found.Values.Where(i => i.Status is not (PostingStatus.Rejected or PostingStatus.Failed or PostingStatus.Reversed)).ToList();
    }

    private static LineOutcome Pending(CashStatementLine line, string money, bool pastGrace, decimal inFlight, string why) =>
        new(CashReconciliationState.BankConfirmedPostingPending, pastGrace && line.FacilityId is not null ? ServicingExceptionType.CashBankCreditNotPosted : null,
            $"{money} on the loan", "not posted",
            $"The bank confirmed {money} on {line.ValueDate:dd MMM yyyy} (line {line.LineReference}), but it has not reached {line.FacilityReference ?? "a loan"}: {why}.",
            0, inFlight, 0);

    private async Task<LineOutcome> CheckPostingAsync(FinancialPostingInstruction i, decimal expected, Guid facilityId, string currency, bool returned,
        Dictionary<Guid, IReadOnlyList<LoanFinancialEvent>> mirrors, DateTime now, CancellationToken ct)
    {
        var exp = $"{currency} {expected:N2}";
        var pastGrace = (now - (i.LastAttemptAt ?? i.CreatedAt)).TotalDays > _settings.BankCreditPostingGraceDays;
        switch (i.Status)
        {
            case PostingStatus.Unknown:
                return new(CashReconciliationState.UnknownOutcome, null, exp, "unknown",
                    $"Core banking never confirmed posting {i.Reference}; it is resolved only by reading the loan back.", 0, expected, 0);
            case PostingStatus.Draft or PostingStatus.Approved or PostingStatus.Queued or PostingStatus.Sending or PostingStatus.Sent
                or PostingStatus.Rejected or PostingStatus.Failed:
                return new(CashReconciliationState.BankConfirmedPostingPending, pastGrace ? ServicingExceptionType.CashBankCreditNotPosted : null, exp,
                    i.Status.ToString(), $"Posting {i.Reference} for {exp} is {i.Status}: the bank holds the money but the loan does not yet.", 0, expected, 0);
        }

        // Confirmed or Reversed: core banking holds (or held) it. Compare all three.
        if (i.FacilityId != facilityId)
            return new(CashReconciliationState.FacilityMismatch, ServicingExceptionType.CashFacilityMismatch, $"posting on {facilityId}", $"posting on {i.FacilityReference}",
                $"Posting {i.Reference} is on {i.FacilityReference}, not the facility the receipt was matched to.", i.Amount, 0, 0);
        if (!string.Equals(i.Currency, currency, StringComparison.OrdinalIgnoreCase) || i.Amount != expected)
            return new(CashReconciliationState.AmountMismatch, ServicingExceptionType.CashAmountMismatch, exp, $"{i.Currency} {i.Amount:N2}",
                $"Posting {i.Reference} is for {i.Currency} {i.Amount:N2}; the receipt applied {exp}.", i.Amount, 0, 0);

        if (!mirrors.TryGetValue(i.FacilityId, out var events))
            mirrors[i.FacilityId] = events = await _servicing.GetEventsAsync(i.FacilityId, ct);
        var originals = events.Where(e => e.Revision == 0 && string.Equals(e.ExternalId, i.IdempotencyKey, StringComparison.Ordinal)).ToList();
        if (originals.Count > 1)
            return new(CashReconciliationState.DuplicateSuspected, ServicingExceptionType.CashDuplicateSuspected, "one loan posting",
                $"{originals.Count} loan postings", $"Core banking holds {originals.Count} transactions under {i.IdempotencyKey}.", i.Amount, 0, 0);
        if (originals.Count == 0)
        {
            var late = i.ConfirmedAt is { } at && (now - at).TotalHours > _settings.RecordGraceHours;
            return new(late ? CashReconciliationState.ManualReviewRequired : CashReconciliationState.BankConfirmedPostingPending,
                late ? ServicingExceptionType.CashRecordMissing : null, "in the CRMS record of the loan", "not there",
                $"Core banking confirmed posting {i.Reference} ({i.ExternalTransactionReference}), but the CRMS record of the loan does not hold it yet. " +
                "Refresh the loan from core banking.", i.Amount, 0, 0);
        }
        var original = originals[0];
        if (i.IsPartiallyReversed)
            return CheckPartlyReversed(i, events, exp, returned);
        var reversedInCbs = original.IsReversed || i.Status == PostingStatus.Reversed;
        if (!reversedInCbs && original.Amount != expected)
            return new(CashReconciliationState.AmountMismatch, ServicingExceptionType.CashAmountMismatch, exp, $"{original.Currency} {original.Amount:N2}",
                $"Core banking's transaction {original.CbsTransactionId} is for {original.Currency} {original.Amount:N2}; the receipt applied {exp}.",
                original.Amount, 0, 0);
        if (returned && !reversedInCbs)
            return new(CashReconciliationState.ReversalMismatch, ServicingExceptionType.CashReversalMismatch, "posting reversed", "posting stands",
                $"The bank took the money back, but posting {i.Reference} still stands on {i.FacilityReference}. Ask for its reversal: it needs all four approvals.",
                i.Amount, 0, 0);
        if (!returned && reversedInCbs)
            return new(CashReconciliationState.ReversalMismatch, ServicingExceptionType.CashReversalMismatch, "posting stands", "posting reversed",
                $"Core banking reversed transaction {original.CbsTransactionId} ({i.Reference}), but the bank did not return the money: it is still in the collection account.",
                0, 0, 0);
        return new(CashReconciliationState.Reconciled, null, exp, exp,
            $"Bank credit, core banking transaction {original.CbsTransactionId} and the CRMS record agree.", reversedInCbs ? 0 : expected, 0, 0);
    }

    /// <summary>
    /// A posting part of which an approved partial reversal undid (CRMS-LR-014 RC-004): core banking's original transaction is marked
    /// reversed, and the replacement it posted in its place carries what still stands. The replacement is what is compared: it stands
    /// for a receipt the bank kept, and must be reversed too for one the bank took back.
    /// </summary>
    private static LineOutcome CheckPartlyReversed(FinancialPostingInstruction i, IReadOnlyList<LoanFinancialEvent> events, string exp, bool returned)
    {
        var standing = i.StandingAmount!.Value;
        var stands = $"{i.Currency} {standing:N2}";
        var replacement = events.FirstOrDefault(e => e.Revision == 0 && e.CbsTransactionId == i.StandingCbsTransactionId);
        if (replacement is null)
            return new(CashReconciliationState.BankConfirmedPostingPending, null, $"{stands} in the CRMS record of the loan", "not there",
                $"Posting {i.Reference} was partly reversed and core banking holds {stands} of it as transaction {i.StandingCbsTransactionId}, but the CRMS " +
                "record of the loan does not hold that transaction yet. Refresh the loan from core banking.", standing, 0, 0);
        if (!replacement.IsReversed && replacement.Amount != standing)
            return new(CashReconciliationState.AmountMismatch, ServicingExceptionType.CashAmountMismatch, stands, $"{replacement.Currency} {replacement.Amount:N2}",
                $"Posting {i.Reference} was partly reversed to leave {stands}, but core banking's transaction {replacement.CbsTransactionId} is for " +
                $"{replacement.Currency} {replacement.Amount:N2}.", replacement.Amount, 0, 0);
        if (returned && !replacement.IsReversed)
            return new(CashReconciliationState.ReversalMismatch, ServicingExceptionType.CashReversalMismatch, "posting reversed", $"{stands} still stands",
                $"The bank took the money back, but {stands} of posting {i.Reference} still stands on {i.FacilityReference} as transaction " +
                $"{replacement.CbsTransactionId} after its partial reversal. Ask for the reversal of what stands: it needs all four approvals.", standing, 0, 0);
        if (!returned && replacement.IsReversed)
            return new(CashReconciliationState.ReversalMismatch, ServicingExceptionType.CashReversalMismatch, $"{stands} stands", "posting reversed",
                $"Core banking reversed transaction {replacement.CbsTransactionId}, what stood of posting {i.Reference}, but the bank did not return the money: " +
                "it is still in the collection account.", 0, 0, 0);
        return new(CashReconciliationState.Reconciled, null, exp, returned ? "reversed" : stands,
            returned
                ? $"The bank took the money back and posting {i.Reference} has been reversed in full, partly and then what stood."
                : $"Posting {i.Reference} was partly reversed through an approved correction: {i.Currency} {i.Amount - standing:N2} of it was undone and " +
                  $"{stands} stands as core banking transaction {replacement.CbsTransactionId}, which the CRMS record holds.",
            returned ? 0 : standing, 0, 0);
    }

    /// <summary>Two different bank lines from the same payer, for the same amount on the same value date, both posted to the same loan.</summary>
    private static HashSet<Guid> DuplicatesSuspected(IReadOnlyList<CashStatementLine> credits) =>
        credits.Where(l => l.Status is CashLineStatus.PostingRaised or CashLineStatus.ReservedForMixed && l.PayerAccountNumber is not null)
            .GroupBy(l => (l.FacilityId, l.PayerAccountNumber, l.Amount, l.ValueDate))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.OrderBy(l => l.ReceivedAt).ThenBy(l => l.Sequence).Skip(1))
            .Select(l => l.Id)
            .ToHashSet();

    /// <summary>CRMS cash repayments (FT-002) core banking holds that no bank line or suspense item accounts for.</summary>
    private async Task<int> PostingsWithoutBankCreditAsync(DateTime now, CancellationToken ct)
    {
        var raised = 0;
        foreach (var i in await _postings.GetQueueAsync([PostingStatus.Confirmed], null, 500, ct))
        {
            if (i.TransactionType != FinancialTransactionType.CashRepayment || i.SourceSystem != PostingSourceSystem.Crms) continue;
            if (CashSources.IsCash(i.SourceTransactionId)) continue;
            var facility = await _facilities.GetByIdAsync(i.FacilityId, ct);
            if (facility is null) continue;
            await _exceptions.RaiseAsync(facility, $"CASH:PI:{i.Id:N}:{ServicingExceptionType.CashPostingWithoutBankCredit}",
                ServicingExceptionType.CashPostingWithoutBankCredit, ServicingExceptionSeverity.Medium, "a bank credit for the posting", "none on any statement",
                $"Cash repayment {i.Reference} of {i.Currency} {i.Amount:N2} on {i.FacilityReference} came from {i.SourceTransactionId}, which no imported bank " +
                "statement line or suspense item accounts for.", now, ct);
            raised++;
        }
        return raised;
    }

    /// <summary>Brings the CRMS record of each loan with a confirmed cash posting up to core banking first, while the read-back is on.</summary>
    private async Task RefreshMirrorsAsync(IReadOnlyList<CashStatementLine> credits, CancellationToken ct)
    {
        if (_sync is null) return;
        foreach (var fid in credits.Where(l => l.Status is CashLineStatus.PostingRaised or CashLineStatus.Returned && l.FacilityId is not null)
                     .Select(l => l.FacilityId!.Value).Distinct())
        {
            var f = await _facilities.GetByIdAsync(fid, ct);
            if (f is null || !await _switches.IsOnAsync(FinancialSwitchNames.ServicingReadBackEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct)) continue;
            var reconcile = await _switches.IsOnAsync(FinancialSwitchNames.ServicingReconciliationEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);
            try
            {
                await _sync.SyncAsync(f, new ServicingSyncContext(null, $"cash_recon_{Guid.NewGuid():N}", reconcile), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Cash reconciliation: the loan of {Facility} could not be read back first", f.FacilityReference);
            }
        }
    }

    private static ServicingExceptionSeverity Severity(ServicingExceptionType type) => type switch
    {
        ServicingExceptionType.CashBankCreditNotPosted or ServicingExceptionType.CashRecordMissing
            or ServicingExceptionType.CashPostingWithoutBankCredit => ServicingExceptionSeverity.Medium,
        _ => ServicingExceptionSeverity.High,
    };
}
