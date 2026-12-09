using CRMS.Application.Approvals;
using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Mixed;

/// <summary>What one coordination pass did on one loan.</summary>
public sealed record CoordinationCounts(int Consumed, int Released, int Reversed, int ExceptionsRaised, int ExceptionsCleared, int CasesMoved)
{
    public static readonly CoordinationCounts None = new(0, 0, 0, 0, 0, 0);
}

/// <summary>
/// The unified repayment coordination (CRMS-LR-011 §4, Stage E to H). It never posts itself: a reservation is carried to
/// core banking by the LR-013 posting orchestrator, as an FT-004 component (cash or grain) or by its channel's own posting
/// (LR-009 grain, LR-010 cash), never a second path (MX-E). From what the orchestrator then finds in core banking it
/// consumes the reservation with core banking's split (MX-F), releases it after a settled failure, keeps it while the
/// outcome is unknown (MIX-014), and never recreates it after a reversal (MX-REV). Each pass also reconciles the loan's
/// reservations against core banking (MX-H, MIX-029) and moves the excess cases on.
/// <para>
/// It is also the orchestrator's <see cref="IRepaymentCoordination"/> (the reservation order and the debit window at send
/// time) and the read-back's <see cref="IFacilitySettlementGate"/> (MX-SETTLE). All of it is inert while
/// MixedRepaymentEnabled is off.
/// </para>
/// </summary>
public class MixedRepaymentCoordinator : IRepaymentCoordination, IFacilitySettlementGate
{
    public const string Actor = "Mixed repayment coordination";

    private readonly IRepaymentReservationRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialPostingRepository _postings;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly IApprovalRepository _approvals;
    private readonly MixedRepaymentEvents _events;
    private readonly TimeProvider _clock;
    private readonly ILogger<MixedRepaymentCoordinator> _logger;
    private readonly IGrainAllocationRepository? _grain;

    public MixedRepaymentCoordinator(IRepaymentReservationRepository repo, ICreditFacilityRepository facilities, IFinancialPostingRepository postings,
        ILoanServicingRepository servicing, IFineractDirectService cbs, IFinancialSwitches switches, IServicingPolicy policy,
        IApprovalRepository approvals, MixedRepaymentEvents events, ILogger<MixedRepaymentCoordinator> logger, TimeProvider? clock = null,
        IGrainAllocationRepository? grain = null)
    {
        _grain = grain;
        _repo = repo;
        _facilities = facilities;
        _postings = postings;
        _servicing = servicing;
        _cbs = cbs;
        _switches = switches;
        _policy = policy;
        _approvals = approvals;
        _events = events;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private Task<bool> EnabledAsync(CreditFacility f, CancellationToken ct) =>
        _switches.IsOnOrShadowAsync(FinancialSwitchNames.MixedRepaymentEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);

    /// <summary>The per-loan reservation ledger is in use on this loan: mixed repayment is on, the cash collection-account
    /// route is on (CRMS-LR-010), or GMP grain offsets (CRMS-LR-007) reserve through it while GrainRepaymentPostingEnabled
    /// is on. The orchestrator's send-time checks (the room reserved ahead, the debit window) apply whenever the ledger is
    /// in use.</summary>
    private async Task<bool> LedgerInUseAsync(CreditFacility f, CancellationToken ct) =>
        await RepaymentReservationService.LedgerOnAsync(_switches, f, ct)
        || await _switches.IsOnOrShadowAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);

    // ── Stage E: the component goes to core banking through the orchestrator ──────────────────────

    /// <summary>
    /// Raises the FT-004 mixed-repayment component for a reservation, from its completed LR-012 approval (grain: FC maker and
    /// FC checker; cash: IC maker and IC checker, by the seeded matrix), through the orchestrator, which checks the approval
    /// itself, claims it once and sends under its own externalId. The reservation is tied to the posting in the same save.
    /// With <paramref name="sendNow"/> it is sent at once; otherwise the posting worker sends it.
    /// </summary>
    public async Task<Result<FinancialPostingInstruction>> SubmitComponentAsync(FinancialPostingOrchestrator orchestrator, Guid reservationId,
        Guid approvalRequestId, int approvalVersion, Guid userId, string userName, bool sendNow = false, CancellationToken ct = default)
    {
        var r = await _repo.GetReservationAsync(reservationId, ct);
        if (r is null) return Result.Failure<FinancialPostingInstruction>("There is no reservation with that id.");
        var facility = await _facilities.GetByIdAsync(r.FacilityId, ct);
        if (facility is null) return Result.Failure<FinancialPostingInstruction>("The reservation's loan no longer exists.");
        if (!await EnabledAsync(facility, ct))
            return Result.Failure<FinancialPostingInstruction>("Mixed cash and grain repayment is not switched on for this loan's programme.");
        if (r.PostingInstructionId is { } already && await _postings.GetAsync(already, ct) is { } existing)
            return Result.Success(existing);
        if (!r.IsActive)
            return Result.Failure<FinancialPostingInstruction>($"The reservation is {r.Status}; only an active reservation is posted.");
        // A grain offset that came through the GMP intake (CRMS-LR-007) is posted only by its allocation (FT-003), after its
        // own approval and the check just before posting (CRMS-LR-009). Never as a mixed component, which would skip both.
        if (r.Channel == ReservationChannel.Grain && _grain is not null && await _grain.GetByPortalIdAsync(r.SourceKey, ct) is { } gmp)
            return Result.Failure<FinancialPostingInstruction>(
                $"The reservation belongs to GMP allocation {gmp.PortalAllocationId} ({gmp.Reference}); a grain offset is posted only by its " +
                "allocation, after its own approval and the check just before posting.");

        var draft = new PostingInstructionDraft(FinancialTransactionType.MixedRepayment,
            r.Channel == ReservationChannel.Grain && facility.Track == FacilityTrack.Rhshf ? PostingSourceSystem.RhshfPortal : PostingSourceSystem.Crms,
            r.SourceKey, facility.Id, facility.FacilityReference, ApprovalProgrammes.Of(facility), r.BorrowerId, r.Amount, r.Currency,
            CreditFacility.BankDate(Now), approvalRequestId, approvalVersion,
            r.Channel == ReservationChannel.Grain ? PostingComponent.Grain : PostingComponent.Cash,
            r.GroupReference ?? $"MX-{r.Id.ToString("N")[..12].ToUpperInvariant()}",
            Narrative: $"Mixed repayment {r.Channel.ToString().ToLowerInvariant()} component, reservation #{r.Sequence}");
        var submitted = await orchestrator.SubmitAsync(draft, userId, userName, r.CorrelationId, ct);
        if (submitted.IsFailure) return submitted;
        var i = submitted.Value;

        // The orchestrator's save may have cleared what this context tracked when it lost a race: read the reservation again.
        r = await _repo.GetReservationAsync(reservationId, ct);
        if (r is null) return Result.Failure<FinancialPostingInstruction>("The reservation disappeared while the posting was raised.");
        var attached = r.AttachPosting(i.Id);
        if (attached.IsFailure) return Result.Failure<FinancialPostingInstruction>(attached.Error);
        await AuditAsync(r.FacilityId, MixedRepaymentAudit.ReservationEntity, r.Id, "Posting", null, i.Status.ToString(), r.Amount, userName, userId,
            Now, r.CorrelationId, $"Carried by posting {i.Reference} ({i.Rule.Code}, {i.IdempotencyKey}) from approval {approvalRequestId} v{approvalVersion}.", ct);
        if (!await _repo.TrySaveAsync(ct))
            return Result.Failure<FinancialPostingInstruction>("Someone else changed the reservation at the same moment; read it again.");
        return sendNow ? await orchestrator.SendAsync(i.Id, ct) : Result.Success(i);
    }

    /// <summary>
    /// Ties a reservation to the posting its own channel raised (an FT-003 grain offset under LR-009, an FT-002 cash
    /// repayment under LR-010). One reservation, one posting: both are unique in the database.
    /// </summary>
    public async Task<Result> AttachPostingAsync(Guid reservationId, Guid instructionId, string actor, CancellationToken ct = default)
    {
        var r = await _repo.GetReservationAsync(reservationId, ct);
        if (r is null) return Result.Failure("There is no reservation with that id.");
        var i = await _postings.GetAsync(instructionId, ct);
        if (i is null) return Result.Failure("There is no posting with that id.");
        if (i.FacilityId != r.FacilityId) return Result.Failure("The posting is for another loan.");
        if (!i.Rule.ReducesObligation) return Result.Failure($"{i.Rule.Code} does not repay the loan.");
        if (i.Amount > r.Amount) return Result.Failure($"The posting is for {i.Amount:N2}, more than the {r.Amount:N2} reserved.");
        var attached = r.AttachPosting(i.Id);
        if (attached.IsFailure) return attached;
        await AuditAsync(r.FacilityId, MixedRepaymentAudit.ReservationEntity, r.Id, "Posting", null, i.Status.ToString(), r.Amount, actor, null, Now,
            r.CorrelationId, $"Carried by posting {i.Reference} ({i.Rule.Code}).", ct);
        return await _repo.TrySaveAsync(ct) ? Result.Success() : Result.Failure("Someone else changed the reservation at the same moment.");
    }

    // ── Stage F to H: one pass over a loan ───────────────────────────────────────────────────────

    /// <summary>
    /// Brings a loan's reservations up to what the orchestrator found in core banking, checks them against core banking's
    /// live balance, and moves its excess cases on. Safe to run again at any time, after a restart too (MIX-027): every step
    /// is decided from stored state and core banking's answer, and a closed reservation never moves again (MIX-028).
    /// </summary>
    public async Task<CoordinationCounts> CoordinateAsync(Guid facilityId, ExcessValueService? excess = null, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(facilityId, ct);
        if (facility is null || !await RepaymentReservationService.LedgerOnAsync(_switches, facility, ct)) return CoordinationCounts.None;
        var now = Now;
        int consumed = 0, released = 0, reversed = 0, raised = 0, cleared = 0, moved = 0;

        var reservations = await _repo.GetReservationsAsync(facility.Id, ct);
        var events = await _servicing.GetEventsAsync(facility.Id, ct);
        var ledger = await _repo.GetOrCreateReservationLedgerAsync(facility.Id, ct);
        var exceptions = new PostingExceptions(_servicing);

        foreach (var r in reservations.Where(r => r.PostingInstructionId is not null))
        {
            var i = await _postings.GetAsync(r.PostingInstructionId!.Value, ct);
            if (i is null) continue;
            if (r.IsActive && i.ExternalTransactionReference is { } cbsRef && i.Status is PostingStatus.Confirmed or PostingStatus.Reversed)
            {
                // MX-F: core banking applied it; its split is taken from the mirror when the mirror holds it.
                r.Consume($"Core banking applied it as transaction {cbsRef} (posting {i.Reference}).", now);
                ledger.Remove(r, now);
                r.RecordConfirmation(cbsRef, SplitOf(events, cbsRef));
                consumed++;
                await AuditAsync(r.FacilityId, MixedRepaymentAudit.ReservationEntity, r.Id, "Consumed", RepaymentReservationStatus.Active.ToString(),
                    r.Status.ToString(), r.Amount, Actor, null, now, r.CorrelationId, r.CloseReason, ct);
            }
            else if (r.Status == RepaymentReservationStatus.Consumed && r.CbsTransactionReference is { } cr && r.PrincipalPortion is null
                     && SplitOf(events, cr) is { } late)
            {
                // Consumed when a later reservation found its posting confirmed; the split follows once the mirror holds it.
                r.RecordConfirmation(cr, late);
            }

            if (r.Status == RepaymentReservationStatus.Consumed && r.CbsTransactionReference is { } applied)
            {
                // Told once (the event's key), however the reservation came to be consumed.
                await _events.ReservedAsync(facility, r, null, now, ct);
                // What core banking actually applied, from its confirmation; the instruction's own amount is what was approved.
                var amountApplied = i.Confirmations.LastOrDefault(c => c.CbsReference == applied)?.ConfirmedAmount ?? i.Amount;
                if (amountApplied != r.Amount)
                {
                    await exceptions.RaiseAsync(facility, Key(r.Id, ServicingExceptionType.MixedReservationMismatch), ServicingExceptionType.MixedReservationMismatch,
                        ServicingExceptionSeverity.High, $"{r.Amount:N2} reserved", $"{amountApplied:N2} applied",
                        $"Reservation #{r.Sequence} ({r.Channel} {r.SourceKey}) was for {r.Amount:N2}; core banking applied {amountApplied:N2} " +
                        $"as {applied} (posting {i.Reference}).", now, ct);
                    raised++;
                }
            }
            else if (r.IsActive && (i.Status == PostingStatus.Failed
                     // A refusal still holding the loan's lock has not been read back yet: the orchestrator settles it first.
                     || i.Status == PostingStatus.Rejected && (await _postings.GetOrCreateLockAsync(facility.Id, ct)).HolderInstructionId != i.Id))
            {
                // A settled failure: core banking holds nothing for it (refused, stopped before sending, or resolved by two
                // people as never posted). The room is free again; the source must come back to be reserved anew.
                r.Release($"Posting {i.Reference} is {i.Status}: {i.StatusReason ?? "nothing was applied"}.", now);
                ledger.Remove(r, now);
                released++;
                await AuditAsync(r.FacilityId, MixedRepaymentAudit.ReservationEntity, r.Id, "Released", RepaymentReservationStatus.Active.ToString(),
                    r.Status.ToString(), r.Amount, Actor, null, now, r.CorrelationId, r.CloseReason, ct);
                await _events.ReservedAsync(facility, r, r.CloseReason, now, ct);
            }

            // MX-REV: a reversed component compensates only itself. The reservation stays consumed, marked reversed, and is
            // never recreated: the source needs a new reservation and its own approval to be applied again.
            if (i.Status == PostingStatus.Reversed && r.MarkReversed(now))
            {
                reversed++;
                await AuditAsync(r.FacilityId, MixedRepaymentAudit.ReservationEntity, r.Id, "Reversed", r.Status.ToString(), r.Status.ToString(), r.Amount,
                    Actor, null, now, r.CorrelationId, $"Core banking reversed {r.CbsTransactionReference}; the reservation is not recreated.", ct);
            }
        }

        // MX-H, MIX-029: what is still reserved against what core banking says the loan owes now.
        (raised, cleared) = await CheckAgainstCoreBankingAsync(facility, reservations, exceptions, raised, cleared, now, ct);

        if (excess is not null)
            moved += await excess.CoordinateAsync(facility, ct);

        await _repo.TrySaveAsync(ct);
        return new CoordinationCounts(consumed, released, reversed, raised, cleared, moved);
    }

    private async Task<(int Raised, int Cleared)> CheckAgainstCoreBankingAsync(CreditFacility facility, IReadOnlyList<RepaymentReservation> reservations,
        PostingExceptions exceptions, int raised, int cleared, DateTime now, CancellationToken ct)
    {
        var staleHours = await _policy.GetAsync<int>(ServicingPolicyKeys.ReservationStaleHours, ct);
        var active = reservations.Where(r => r.IsActive).ToList();
        var openKeys = (await _servicing.GetExceptionsAsync(facility.Id, ct))
            .Where(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey is not null).Select(x => x.SubjectKey!).ToHashSet(StringComparer.Ordinal);
        foreach (var r in reservations)
        {
            var key = Key(r.Id, ServicingExceptionType.MixedReservationStale);
            // Stale: still holding room, past the alert time, and not yet handed to core banking. Once its posting is raised
            // (queued, sending, sent or unknown) the posting's own checks follow it; once released or consumed it holds nothing.
            var posting = r.PostingInstructionId is { } pid ? await _postings.GetAsync(pid, ct) : null;
            var handedOver = posting is { Status: not (PostingStatus.Draft or PostingStatus.Failed or PostingStatus.Rejected) };
            if (r.IsActive && now - r.ReservedAt >= TimeSpan.FromHours(staleHours) && !handedOver)
            {
                await exceptions.RaiseAsync(facility, key, ServicingExceptionType.MixedReservationStale, ServicingExceptionSeverity.Medium,
                    $"posted within {staleHours} hours", $"reserved {r.ReservedAt:yyyy-MM-dd HH:mm} UTC, not posted",
                    $"Reservation #{r.Sequence} ({r.Channel} {r.SourceKey}, {r.Amount:N2}) still holds room on the loan. Post it, or ask for it to be " +
                    "released (two people).", now, ct);
                raised++;
            }
            else if (openKeys.Contains(key))
            {
                // Cured (posted, released or consumed): the reminder clears by itself.
                await exceptions.ClearAsync(facility.Id, key, now, ct);
                cleared++;
            }
        }

        if (facility.CbsLoanId is not { } loanId) return (raised, cleared);
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure || !read.Value.Loan.SummaryReported) return (raised, cleared);
        var outstanding = read.Value.Loan.Summary.TotalOutstanding;
        // Only room not yet in core banking counts: a posting in flight or confirmed is already (or about to be) in its figure.
        var notPosted = 0m;
        foreach (var r in active)
        {
            var i = r.PostingInstructionId is { } pid ? await _postings.GetAsync(pid, ct) : null;
            if (i is null || i.Status is PostingStatus.Draft or PostingStatus.Approved or PostingStatus.Queued)
                notPosted += r.Amount;
        }
        var overKey = $"MIX:{facility.Id:N}:{ServicingExceptionType.MixedReservationOverCap}";
        if (notPosted > outstanding)
        {
            // A teller posting or the nightly debit got there before the reserved sources: their postings will be stopped
            // by the orchestrator's check before sending; the sources are cut or held and come back for what is left.
            await exceptions.RaiseAsync(facility, overKey, ServicingExceptionType.MixedReservationOverCap, ServicingExceptionSeverity.High,
                $"at most {outstanding:N2} reserved", $"{notPosted:N2} reserved and not yet posted",
                $"Core banking says loan {facility.FacilityReference} owes {outstanding:N2}, but {notPosted:N2} is reserved and not yet posted. " +
                "The reserved postings wait; release what no longer fits and reserve again.", now, ct);
            raised++;
        }
        else if ((await _servicing.GetExceptionsAsync(facility.Id, ct)).Any(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey == overKey))
        {
            await exceptions.ClearAsync(facility.Id, overKey, now, ct);
            cleared++;
        }
        return (raised, cleared);
    }

    private static string Key(Guid id, ServicingExceptionType type) => $"MIX:{id:N}:{type}";

    private static LoanFinancialEventSplit? SplitOf(IReadOnlyList<LoanFinancialEvent> events, string cbsReference) =>
        long.TryParse(cbsReference, out var txn) && events.FirstOrDefault(e => e.CbsTransactionId == txn && e.Revision == 0) is { } ev
            ? ev.Split
            : null;

    // ── IRepaymentCoordination: the orchestrator's last check before sending ─────────────────────

    public async Task<decimal> ReservedAheadAsync(FinancialPostingInstruction instruction, CreditFacility facility, CancellationToken ct = default)
    {
        if (!await LedgerInUseAsync(facility, ct)) return 0m;
        var reservations = await _repo.GetReservationsAsync(facility.Id, ct);
        var own = reservations.FirstOrDefault(r => r.PostingInstructionId == instruction.Id);
        var ahead = 0m;
        foreach (var r in reservations.Where(r => r.IsActive && r.Id != own?.Id))
        {
            // Reserved before this one (or, for a posting no reservation covers, any reservation: it was promised first).
            if (own is not null && r.Sequence >= own.Sequence) continue;
            // Only room not yet sent counts: a posting in flight is counted by the orchestrator itself, a confirmed one is
            // already in core banking's outstanding, and a failed one is about to be released.
            if (r.PostingInstructionId is { } pid && await _postings.GetAsync(pid, ct) is { } p
                && p.Status is not (PostingStatus.Draft or PostingStatus.Approved or PostingStatus.Queued)) continue;
            ahead += r.Amount;
        }
        return ahead;
    }

    public async Task<string?> WaitReasonAsync(FinancialPostingInstruction instruction, CreditFacility facility, FineractLoanWithTransactions loan,
        CancellationToken ct = default)
    {
        var grain = instruction.TransactionType == FinancialTransactionType.GrainOffset || instruction.Component == PostingComponent.Grain;
        if (!grain || facility.Track != FacilityTrack.Rhshf || !await LedgerInUseAsync(facility, ct)) return null;
        if (!await _policy.GetAsync<bool>(ServicingPolicyKeys.RhshfDebitWindow, ct)) return null;
        var hours = await _policy.GetAsync<string>(ServicingPolicyKeys.RhshfDebitWindowHours, ct);
        return RepaymentWindow.InWindow(Now, hours) && RepaymentWindow.InstalmentDue(loan, Now)
            ? $"core banking's nightly debit may be collecting an instalment due on this loan ({hours} Lagos time); the grain offset posts once the window has passed."
            : null;
    }

    public async Task<string?> StopReasonAsync(FinancialPostingInstruction instruction, CreditFacility facility, CancellationToken ct = default)
    {
        // The reservation a grain offset (FT-003) or a mixed component (FT-004) carries is keyed on the posting's own source.
        ReservationChannel? channel = instruction.TransactionType == FinancialTransactionType.GrainOffset || instruction.Component == PostingComponent.Grain
            ? ReservationChannel.Grain
            : instruction.Component == PostingComponent.Cash ? ReservationChannel.Cash : null;
        if (channel is not { } c || !await LedgerInUseAsync(facility, ct)) return null;
        var r = await _repo.FindReservationAsync(c, instruction.SourceTransactionId, ct);
        if (r is null || r.FacilityId != facility.Id) return null;
        if (r.Status == RepaymentReservationStatus.Released)
            return $"The reservation it carries (#{r.Sequence}, {r.Channel} {r.SourceKey}) was let go before it was sent ({r.CloseReason}). Nothing was sent.";
        if (r.PostingInstructionId is { } other && other != instruction.Id)
            return $"The reservation it carries (#{r.Sequence}, {r.Channel} {r.SourceKey}) is carried by another posting. Nothing was sent.";
        return null;
    }

    // ── IFacilitySettlementGate: MX-SETTLE ───────────────────────────────────────────────────────

    public async Task<SettlementGateResult> CheckAsync(CreditFacility facility, CancellationToken ct = default)
    {
        if (!await RepaymentReservationService.LedgerOnAsync(_switches, facility, ct)) return SettlementGateResult.NotApplicable;
        var blockers = new List<string>();
        var active = (await _repo.GetReservationsAsync(facility.Id, ct)).Where(r => r.IsActive).ToList();
        if (active.Count > 0)
            blockers.Add($"{active.Count} repayment reservation(s) still open ({active.Sum(r => r.Amount):N2}).");
        var postings = await _postings.GetForFacilityAsync(facility.Id, ct);
        var unreconciled = postings.Where(i => i.Status is PostingStatus.Draft or PostingStatus.Approved or PostingStatus.Queued
                or PostingStatus.Sending or PostingStatus.Sent or PostingStatus.Unknown
            || i.Status is PostingStatus.Confirmed && i.ReconciliationStatus != PostingReconciliationStatus.Reconciled).ToList();
        if (unreconciled.Count > 0)
            blockers.Add($"{unreconciled.Count} posting(s) not yet reconciled: {string.Join(", ", unreconciled.Select(i => $"{i.Reference} {i.LifecycleStage()}"))}.");
        var cases = (await _repo.GetExcessCasesAsync(facility.Id, ct)).Where(c => c.IsOpen).ToList();
        if (cases.Count > 0)
            blockers.Add($"{cases.Count} excess case(s) not resolved: {string.Join(", ", cases.Select(c => $"{c.Reference} {c.Status}"))}.");
        return new SettlementGateResult(true, blockers);
    }

    private Task AuditAsync(Guid facilityId, string entity, Guid entityId, string action, string? from, string? to, decimal? amount, string actor,
        Guid? actorUserId, DateTime at, string? correlationId, string? note, CancellationToken ct) =>
        _repo.AddAuditAsync(new MixedRepaymentAudit(facilityId, entity, entityId, action, from, to, amount, actor, actorUserId, at, correlationId, note), ct);
}
