using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Mixed;

/// <summary>
/// The per-loan repayment reservation every channel shares (CRMS-LR-011 M1, Stage A to D, MX-CALC). A source is checked
/// (right loan, right borrower, naira, verified, no hold on the loan, not a duplicate), what core banking says the loan owes
/// now is read live, what other sources already reserved is taken off, and the source is given all of what is left up to
/// what it asked for. More than fits is excess attributed to that source (MX-EX2): grain is cut and the rest held (M2);
/// cash opens a case for an approved treatment.
/// <para>
/// The cap is the database's: the loan's running total carries a concurrency token and a check constraint, so of two
/// sources racing for the last of what a loan owes on two servers, one save lands and the other reads again and is cut or
/// held (first to reserve wins, M3; MIX-013). The same source key reserves once (MIX-011, MIX-012). A reservation reduces
/// nothing: core banking's balance moves only when the posting is confirmed (MIX-R005).
/// </para>
/// </summary>
public class RepaymentReservationService
{
    public const string Actor = "Repayment reservation";
    private const int MaxAttempts = 4;

    private readonly IRepaymentReservationRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialPostingRepository _postings;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly MixedRepaymentEvents _events;
    private readonly TimeProvider _clock;
    private readonly ILogger<RepaymentReservationService> _logger;

    public RepaymentReservationService(IRepaymentReservationRepository repo, ICreditFacilityRepository facilities, IFinancialPostingRepository postings,
        ILoanServicingRepository servicing, IFineractDirectService cbs, IFinancialSwitches switches, IServicingPolicy policy, MixedRepaymentEvents events,
        ILogger<RepaymentReservationService> logger, TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _postings = postings;
        _servicing = servicing;
        _cbs = cbs;
        _switches = switches;
        _policy = policy;
        _events = events;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>Whether mixed repayment is switched on for the facility's programme and product.</summary>
    public Task<bool> EnabledAsync(CreditFacility f, CancellationToken ct = default) =>
        _switches.IsOnAsync(FinancialSwitchNames.MixedRepaymentEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);

    /// <summary>
    /// Whether the loan's reservations are kept at all: mixed repayment is on for it, or the collection-account route
    /// (CRMS-LR-010) is on, whose matched bank credits reserve through this same ledger. The one ledger every channel shares.
    /// </summary>
    public static async Task<bool> LedgerOnAsync(IFinancialSwitches switches, CreditFacility f, CancellationToken ct = default) =>
        await switches.IsOnAsync(FinancialSwitchNames.MixedRepaymentEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct)
        || await switches.IsOnAsync(FinancialSwitchNames.CashCollectionAccountRoute, null, null, ct);

    /// <summary>A cash source matched on the collection route reserves while that route is on; anything else needs mixed repayment on.</summary>
    private async Task<bool> MayReserveAsync(ReservationRequest req, CreditFacility f, CancellationToken ct) =>
        await EnabledAsync(f, ct)
        || req.Channel == ReservationChannel.Cash && (req.StatementLineId is not null || CRMS.Application.Cash.CashSources.IsCash(req.SourceKey))
           && await _switches.IsOnAsync(FinancialSwitchNames.CashCollectionAccountRoute, null, null, ct);

    /// <summary>
    /// Sources that arrive together (cash and grain for the same loan in one batch) are reserved one after the other in the
    /// order the priority rule in force gives (M3, MX-PRIO), and each records the rule and its version.
    /// </summary>
    public async Task<IReadOnlyList<ReservationOutcome>> ReserveTogetherAsync(IReadOnlyList<ReservationRequest> requests, CancellationToken ct = default)
    {
        var (rule, _) = await _policy.GetWithVersionAsync<string>(ServicingPolicyKeys.ReservationPriority, ct);
        var outcomes = new List<ReservationOutcome>();
        foreach (var r in ReservationPriorityRules.Order(requests, rule, Now))
            outcomes.Add(await ReserveAsync(r, ct));
        return outcomes;
    }

    public async Task<ReservationOutcome> ReserveAsync(ReservationRequest request, CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (outcome, saved) = await TryReserveAsync(request, ct);
            if (saved || attempt >= MaxAttempts)
            {
                if (!saved)
                    _logger.LogWarning("Reservation for {Channel} {Source} lost {Attempts} races in a row; held", request.Channel, request.SourceKey, attempt);
                return saved ? outcome : ReservationOutcome.No(ReservationDecision.Held,
                    "Other repayments were being reserved on this loan at the same moment. Nothing was reserved; ask again.");
            }
            // Another source changed the loan's total between the read and the save: read everything again.
        }
    }

    private async Task<(ReservationOutcome Outcome, bool Saved)> TryReserveAsync(ReservationRequest req, CancellationToken ct)
    {
        var now = Now;
        var key = req.SourceKey?.Trim() ?? "";
        if (key.Length is 0 or > 120)
            return (ReservationOutcome.No(ReservationDecision.Refused, "A repayment source needs its own id (at most 120 characters)."), true);

        // MIX-017: the loan must exist and be the one the source names.
        var facility = await _facilities.GetByIdAsync(req.FacilityId, ct);
        if (facility is null || (!string.IsNullOrWhiteSpace(req.FacilityReference)
                                 && !string.Equals(req.FacilityReference.Trim(), facility.FacilityReference, StringComparison.OrdinalIgnoreCase)))
            return (ReservationOutcome.No(ReservationDecision.Refused, "No loan matches the facility the source names."), true);
        if (!await MayReserveAsync(req, facility, ct))
            return (ReservationOutcome.No(ReservationDecision.Refused, "Mixed cash and grain repayment is not switched on for this loan's programme."), true);

        // MIX-011, MIX-012, MIX-R006: the same source again reserves nothing new.
        var existing = await _repo.FindReservationAsync(req.Channel, key, ct);
        // CRMS-LR-010: one bank credit backs one reservation, whatever key the second request carries.
        if (req.Channel == ReservationChannel.Cash && req.StatementLineId is { } lineId
            && await _repo.FindReservationByStatementLineAsync(lineId, ct) is { } byLine && byLine.SourceKey != key)
            return (ReservationOutcome.No(ReservationDecision.Refused,
                $"That bank credit already backs reservation #{byLine.Sequence} ({byLine.SourceKey}); one bank credit is reserved once."), true);
        if (existing is not null)
        {
            if (existing.FacilityId != facility.Id || existing.RequestedAmount != req.Amount)
                return (ReservationOutcome.No(ReservationDecision.Refused,
                    $"Source {key} was already registered for {existing.RequestedAmount:N2} on another loan or for another amount; it is not changed."), true);
            var dupCase = await _repo.FindExcessCaseAsync(ExcessDedupKey(req.Channel, key), ct);
            return (new ReservationOutcome(ReservationDecision.Duplicate, existing, dupCase, existing.Amount, existing.CutAmount,
                $"Source {key} was already reserved ({existing.Amount:N2}, {existing.Status}). Nothing new was reserved."), true);
        }
        if (await _repo.FindExcessCaseAsync(ExcessDedupKey(req.Channel, key), ct) is { } heldCase)
            return (new ReservationOutcome(ReservationDecision.Duplicate, null, heldCase, 0, heldCase.Amount,
                $"Source {key} was already found to be more than the loan could take ({heldCase.Amount:N2}, case {heldCase.Reference})."), true);

        // Stage C.
        if (facility.Status != CreditFacilityStatus.Active)
            return (ReservationOutcome.No(ReservationDecision.Refused,
                $"Loan {facility.FacilityReference} is {facility.Status}; only an active loan takes repayments."), true);
        // MIX-018: the legal borrower.
        if (!string.IsNullOrWhiteSpace(req.BorrowerId) && !string.Equals(req.BorrowerId.Trim(), facility.BorrowerPartyId, StringComparison.OrdinalIgnoreCase))
            return (ReservationOutcome.No(ReservationDecision.Refused,
                $"The source names borrower {req.BorrowerId.Trim()}, but loan {facility.FacilityReference} belongs to another borrower."), true);
        if (req.Amount <= 0 || decimal.Round(req.Amount, 2) != req.Amount)
            return (ReservationOutcome.No(ReservationDecision.Refused, "A repayment is for more than zero, in at most two decimal places."), true);
        // MIX-019: another currency is held, never converted.
        var currency = (req.Currency ?? "").Trim().ToUpperInvariant();
        if (currency != facility.Currency || currency != CreditFacility.DefaultCurrency)
            return (ReservationOutcome.No(ReservationDecision.Held,
                $"The source is in {(currency.Length == 0 ? "no currency" : currency)}; loan {facility.FacilityReference} is repaid in {facility.Currency}. " +
                "It is held and nothing is reserved."), true);
        // Stage B, MIX-016: pending is not paid.
        if (string.IsNullOrWhiteSpace(req.VerificationReference))
            return (ReservationOutcome.No(ReservationDecision.Held,
                "The source is not verified yet (no matched bank credit or verified grain facts). Pending is not paid: nothing is reserved."), true);
        // No unresolved hold on the loan (MC-024).
        var holds = (await _servicing.GetExceptionsAsync(facility.Id, ct)).Where(x => x.Status == ServicingExceptionStatus.Open).ToList();
        if (holds.Count > 0)
            return (ReservationOutcome.No(ReservationDecision.Held,
                $"Loan {facility.FacilityReference} has {holds.Count} open reconciliation difference(s) ({string.Join(", ", holds.Select(h => h.ExceptionType).Distinct())}). " +
                "Nothing is reserved until they are resolved."), true);
        if (facility.CbsLoanId is not { } loanId)
            return (ReservationOutcome.No(ReservationDecision.Refused, $"Loan {facility.FacilityReference} has no core banking loan."), true);

        // The live outstanding, read from core banking now (CapBasis): never a stored figure.
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure || !read.Value.Loan.SummaryReported)
            return (ReservationOutcome.No(ReservationDecision.Held,
                "Core banking could not be read, so what the loan owes is not known. Nothing is assumed and nothing is reserved."), true);
        var loan = read.Value;
        if (!string.IsNullOrWhiteSpace(loan.CurrencyCode) && !string.Equals(loan.CurrencyCode, currency, StringComparison.OrdinalIgnoreCase))
            return (ReservationOutcome.No(ReservationDecision.Held, $"Core banking holds the loan in {loan.CurrencyCode}; the source is in {currency}."), true);

        // MX-WINDOW (Dec 4): no grain offset is reserved inside the RH-SHF nightly debit window on or after a due date.
        if (req.Channel == ReservationChannel.Grain && facility.Track == FacilityTrack.Rhshf && await InDebitWindowAsync(loan, now, ct))
            return (ReservationOutcome.No(ReservationDecision.Held,
                "Core banking's nightly debit may be collecting an instalment due on this loan now. The grain offset is reserved once the window has passed."), true);

        var (basis, basisVersion) = await _policy.GetWithVersionAsync<string>(ServicingPolicyKeys.CapBasis, ct);
        var outstanding = basis == "DueAndOverdue" ? RepaymentWindow.DueAndOverdue(loan, now) : loan.Loan.Summary.TotalOutstanding;
        var ledger = await _repo.GetOrCreateReservationLedgerAsync(facility.Id, ct);
        var existingReservations = await _repo.GetReservationsAsync(facility.Id, ct);
        var postings = await _postings.GetForFacilityAsync(facility.Id, ct);
        // A reservation whose posting core banking already confirmed is in the outstanding just read: it is consumed now,
        // in this save, so it is not counted twice (the coordination pass adds core banking's split later).
        foreach (var done in existingReservations.Where(r => r.IsActive && r.PostingInstructionId is not null))
        {
            var i = postings.FirstOrDefault(p => p.Id == done.PostingInstructionId);
            if (i is not { Status: PostingStatus.Confirmed or PostingStatus.Reversed, ExternalTransactionReference: { } cbsRef }) continue;
            done.Consume($"Core banking applied it as transaction {cbsRef} (posting {i.Reference}).", now);
            done.RecordConfirmation(cbsRef, null);
            ledger.Remove(done, now);
            await AuditAsync(facility.Id, MixedRepaymentAudit.ReservationEntity, done.Id, "Consumed", RepaymentReservationStatus.Active.ToString(),
                done.Status.ToString(), done.Amount, Actor, null, now, done.CorrelationId, done.CloseReason, ct);
        }
        // Postings already on their way that no reservation covers (another route) count against the loan too.
        var reservedPostings = existingReservations.Where(r => r.PostingInstructionId is not null)
            .Select(r => r.PostingInstructionId!.Value).ToHashSet();
        var unreserved = postings.Where(i => i.IsOutstandingClaim && !reservedPostings.Contains(i.Id)).Sum(i => i.Amount);
        var reservedBefore = ledger.ActiveTotal + unreserved;
        // MX-CALC: A = min(R, L); E = max(0, R - L), with L what is left after earlier reservations. Never below zero (MIX-R009).
        var available = Math.Max(0m, outstanding - reservedBefore);
        var amount = Math.Min(req.Amount, available);
        if (amount < req.Amount && !req.AllowPartial)
            return (ReservationOutcome.No(ReservationDecision.Held,
                $"The loan can take {available:N2} now and the source is for {req.Amount:N2}, which may not be split. Nothing is reserved."), true);

        var (rule, ruleVersion) = await _policy.GetWithVersionAsync<string>(ServicingPolicyKeys.ReservationPriority, ct);
        RepaymentReservation? reservation = null;
        if (amount > 0)
        {
            reservation = RepaymentReservation.Make(facility.Id, req.Channel, key, amount, currency, rule, ruleVersion, $"{basis} v{basisVersion}",
                outstanding - unreserved, ledger.ActiveTotal, now, req.BorrowerId, req.SourceReference, req.VerificationReference, req.Amount,
                req.GroupReference, req.CorrelationId, req.StatementLineId);
            var added = ledger.Add(reservation, now);
            if (added.IsFailure)
                return (ReservationOutcome.No(ReservationDecision.Held, added.Error), true);
            await _repo.AddReservationAsync(reservation, ct);
            await AuditAsync(facility.Id, MixedRepaymentAudit.ReservationEntity, reservation.Id, "Reserved", null, reservation.Status.ToString(), amount,
                Actor, null, now, req.CorrelationId,
                $"{req.Channel} {key}: {amount:N2} of {req.Amount:N2} reserved (#{reservation.Sequence}, {rule} v{ruleVersion}); core banking said {outstanding:N2} owed, " +
                $"{reservedBefore:N2} already reserved or on its way.", ct);
        }

        // Stage G, MX-EX2: the excess is this source's, by the order it was reserved in.
        ExcessValueCase? excess = null;
        var excessAmount = req.Amount - amount;
        if (excessAmount > 0 && req.RecordExcess)
        {
            var detected = ExcessValueCase.Detect(facility.Id, facility.FacilityReference,
                req.Channel == ReservationChannel.Grain ? ExcessValueType.Grain : ExcessValueType.Cash, ExcessDedupKey(req.Channel, key), excessAmount,
                currency, now, reservation?.Id, req.Channel, key, req.SourceReference, correlationId: req.CorrelationId);
            if (detected.IsFailure) return (ReservationOutcome.No(ReservationDecision.Refused, detected.Error), true);
            excess = detected.Value;
            await _repo.AddExcessCaseAsync(excess, ct);
            await AuditAsync(facility.Id, MixedRepaymentAudit.ExcessCaseEntity, excess.Id, "Detected", null, excess.Status.ToString(), excessAmount,
                Actor, null, now, req.CorrelationId,
                $"{req.Channel} {key} asked for {req.Amount:N2}; the loan could take {amount:N2}. {excessAmount:N2} is excess from this source.", ct);
            if (req.Channel == ReservationChannel.Grain)
            {
                // M2: cut the tonnes and hold the rest. The policy is the approved treatment; the tonnes are the portal's.
                var (excessPolicy, excessVersion) = await _policy.GetWithVersionAsync<string>(ServicingPolicyKeys.ExcessGrain, ct);
                excess.HoldByPolicy($"{ServicingPolicyKeys.ExcessGrain} {excessPolicy} v{excessVersion}", now);
                await AuditAsync(facility.Id, MixedRepaymentAudit.ExcessCaseEntity, excess.Id, "HeldByPolicy", ExcessCaseStatus.Open.ToString(),
                    excess.Status.ToString(), excessAmount, Actor, null, now, req.CorrelationId,
                    $"{excessAmount:N2} of grain value is never posted: the quantity is cut to fit and the rest held ({excessPolicy}).", ct);
            }
        }

        if (reservation is not null)
            await _events.ReservedAsync(facility, reservation, excessAmount > 0 ? $"{excessAmount:N2} above what the loan could take" : null, now, ct);
        if (excess is not null)
        {
            await _events.ExcessAsync(facility, excess, false, now, ct);
            if (!excess.IsOpen) await _events.ExcessAsync(facility, excess, true, now, ct);
        }

        if (!await _repo.TrySaveAsync(ct))
            return (ReservationOutcome.No(ReservationDecision.Held, "Lost a race."), false);

        if (reservation is null)
            return (new ReservationOutcome(ReservationDecision.Held, null, excess, 0, excessAmount,
                $"Loan {facility.FacilityReference} owes {outstanding:N2} and {reservedBefore:N2} is already reserved or on its way: nothing of this source fits. " +
                (req.Channel == ReservationChannel.Grain ? "The grain is held, never credited." : "The cash is recorded as excess for an approved treatment.")), true);
        return (new ReservationOutcome(excessAmount > 0 ? ReservationDecision.Partial : ReservationDecision.Reserved, reservation, excess, amount,
            excessAmount, excessAmount > 0
                ? $"{amount:N2} reserved; {excessAmount:N2} is more than the loan can take and is " +
                  (excess is null ? "left with the source to hold." : $"recorded as excess ({excess.Reference}).")
                : $"{amount:N2} reserved (#{reservation.Sequence})."), true);
    }

    /// <summary>
    /// Lets go of an active reservation whose source was cancelled before posting, or whose posting failed for good. Never
    /// one whose posting is still in flight or unknown: that waits for core banking (MIX-014).
    /// </summary>
    public async Task<(bool Ok, string Message)> ReleaseAsync(Guid reservationId, string reason, string actor, Guid? actorUserId = null,
        CancellationToken ct = default)
    {
        var r = await _repo.GetReservationAsync(reservationId, ct);
        if (r is null) return (false, "There is no reservation with that id.");
        if (!r.IsActive) return (true, $"Reservation is already {r.Status}.");
        if (r.PostingInstructionId is { } pid && await _postings.GetAsync(pid, ct) is { } i
            && i.Status is not (PostingStatus.Failed or PostingStatus.Rejected or PostingStatus.Draft))
            return (false, $"Its posting {i.Reference} is {i.Status}; the reservation is released only once core banking's answer is settled.");
        var now = Now;
        r.Release(reason, now);
        (await _repo.GetOrCreateReservationLedgerAsync(r.FacilityId, ct)).Remove(r, now);
        await AuditAsync(r.FacilityId, MixedRepaymentAudit.ReservationEntity, r.Id, "Released", RepaymentReservationStatus.Active.ToString(),
            r.Status.ToString(), r.Amount, actor, actorUserId, now, r.CorrelationId, reason, ct);
        if (await _facilities.GetByIdAsync(r.FacilityId, ct) is { } f)
            await _events.ReservedAsync(f, r, reason, now, ct);
        return await _repo.TrySaveAsync(ct) ? (true, "Released.") : (false, "Someone else changed the reservation at the same moment; read it again.");
    }

    /// <summary>LR-011 Dec 4, with the policy in force: inside the window hours, on a loan with an instalment due.</summary>
    public async Task<bool> InDebitWindowAsync(FineractLoanWithTransactions loan, DateTime nowUtc, CancellationToken ct)
    {
        if (!await _policy.GetAsync<bool>(ServicingPolicyKeys.RhshfDebitWindow, ct)) return false;
        var hours = await _policy.GetAsync<string>(ServicingPolicyKeys.RhshfDebitWindowHours, ct);
        return RepaymentWindow.InWindow(nowUtc, hours) && RepaymentWindow.InstalmentDue(loan, nowUtc);
    }

    public static string ExcessDedupKey(ReservationChannel channel, string sourceKey) => $"SRC:{channel}:{sourceKey.Trim()}";

    private Task AuditAsync(Guid facilityId, string entity, Guid entityId, string action, string? from, string? to, decimal? amount, string actor,
        Guid? actorUserId, DateTime at, string? correlationId, string? note, CancellationToken ct) =>
        _repo.AddAuditAsync(new MixedRepaymentAudit(facilityId, entity, entityId, action, from, to, amount, actor, actorUserId, at, correlationId, note), ct);
}
