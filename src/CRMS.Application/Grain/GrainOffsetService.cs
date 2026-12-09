using System.Text.Json;
using CRMS.Application.Approvals;
using CRMS.Application.Commodity;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Grain;

/// <summary>What one worker pass did.</summary>
public sealed record GrainWorkCounts(int Reserved, int Approved, int PostingsRaised, int Posted, int Reconciled, int Rejected, int Unknown,
    int Reversed, int Alerts);

/// <summary>
/// GMP batch classification and settlement exclusivity, the CRMS's side (CRMS-LR-007, CRMSQA#11). The portal stays the
/// system of record for batches, receipts, accepted tonnes and the cash route; core banking stays the ledger. This
/// service:
/// <list type="number">
/// <item>takes each allocation the portal approved, keyed on its allocation id and revision (<see cref="IntakeAsync"/>):
/// a repeat is answered as the first time, a changed repeat refused;</item>
/// <item>classifies it by the portal's route A to E and claims its tonnes in the exclusivity register, so the same tonne
/// is never both paid in cash and set against a loan, nor claimed twice (EX-001 to EX-003, EX-009, EX-010);</item>
/// <item>for a debt offset, checks the loan is the FAC's and open, reads what it owes live from core banking, reserves the
/// amount it can take (first to reserve wins, M3) and cuts the tonnes to fit, holding the rest (M2); nothing is reserved
/// in the nightly debit window of a due loan;</item>
/// <item>tells the portal REPAYMENT_RECEIVED, REPAYMENT_HELD or REPAYMENT_REJECTED through the outbox, and puts every
/// difference in the one exception register;</item>
/// <item>and, once two people approve the money (the LR-012 grain offset action), raises the posting through the LR-013
/// orchestrator and follows it to core banking's confirmed, reconciled repayment (<see cref="ProcessAsync"/>). It never
/// calls core banking's repayment endpoints itself.</item>
/// </list>
/// </summary>
public class GrainOffsetService
{
    public const string Actor = "Grain offset service";
    public const string PortalActor = "RH-SHF portal";
    private const int MaxSaveAttempts = 3;

    private readonly IGrainAllocationRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly IFineractDirectService _cbs;
    private readonly ILoanServicingRepository _servicing;
    private readonly IApprovalRepository _approvals;
    private readonly IFinancialPostingRepository _postings;
    private readonly FinancialPostingOrchestrator _orchestrator;
    private readonly RepaymentReservationService _reservations;
    private readonly MixedRepaymentCoordinator _coordination;
    private readonly GrainOffsetPostingGate _gate;
    private readonly IApprovalGate _approvalGate;
    private readonly CommodityOffsetEvidence? _evidence;
    private readonly ServicingPortalEventWriter? _portal;
    private readonly ILogger<GrainOffsetService> _logger;
    private readonly TimeProvider _clock;

    public GrainOffsetService(IGrainAllocationRepository repo, ICreditFacilityRepository facilities, IFinancialSwitches switches,
        IServicingPolicy policy, IFineractDirectService cbs, ILoanServicingRepository servicing, IApprovalRepository approvals,
        IFinancialPostingRepository postings, FinancialPostingOrchestrator orchestrator, RepaymentReservationService reservations,
        MixedRepaymentCoordinator coordination, GrainOffsetPostingGate gate, IApprovalGate approvalGate, ILogger<GrainOffsetService> logger,
        TimeProvider? clock = null, ServicingPortalEventWriter? portal = null, CommodityOffsetEvidence? evidence = null)
    {
        _gate = gate;
        _approvalGate = approvalGate;
        _evidence = evidence;
        _repo = repo;
        _facilities = facilities;
        _switches = switches;
        _policy = policy;
        _cbs = cbs;
        _servicing = servicing;
        _approvals = approvals;
        _postings = postings;
        _orchestrator = orchestrator;
        _reservations = reservations;
        _coordination = coordination;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _portal = portal;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    // ═══ Intake ═════════════════════════════════════════════════════════════════════════════════

    /// <summary>One message from the portal about one allocation. Idempotent on (allocation id, revision).</summary>
    public async Task<GrainIntakeResult> IntakeAsync(GrainAllocationIntakeRequest request, CancellationToken ct = default)
    {
        var errors = GrainIntakeValidation.Check(request);
        if (errors.Count > 0)
            return GrainIntakeResult.Bad(errors);
        if (!await EnabledAsync(request, ct))
            return GrainIntakeResult.Off();

        var hash = GrainVocabulary.Fingerprint(request);
        var json = JsonSerializer.Serialize(request, GrainVocabulary.Json);
        var revision = request.Revision!.Value;
        var portalId = request.AllocationId!.Trim();
        var correlation = string.IsNullOrWhiteSpace(request.CorrelationId) ? $"gmp-{Guid.NewGuid():N}" : request.CorrelationId.Trim();
        var facts = GrainIntakeValidation.Facts(request, correlation);

        for (var attempt = 1; attempt <= MaxSaveAttempts; attempt++)
        {
            var now = Now;
            var existing = await _repo.GetByPortalIdAsync(portalId, ct);
            GrainAllocation a;
            GrainAllocationMessage message;
            var reserve = false;
            if (existing is not null)
            {
                if (existing.MessageFor(revision) is { } seen)
                    return seen.PayloadHash == hash
                        ? GrainIntakeResult.Ok(Replay(seen, existing))
                        : GrainIntakeResult.Clash($"Revision {revision} of allocation {portalId} was already received with different content. " +
                                                  "Send a change as the next revision.");
                if (revision <= existing.LatestRevision)
                    return GrainIntakeResult.Clash($"Allocation {portalId} is already at revision {existing.LatestRevision}; revision {revision} is older.");
                a = existing;
                var added = a.AddMessage(revision, facts.Route, hash, json, now);
                if (added.IsFailure) return GrainIntakeResult.Clash(added.Error);
                message = added.Value;
                reserve = await ApplyRevisionAsync(a, facts, ct);
            }
            else
            {
                a = GrainAllocation.Receive(facts, KeyOf(facts), now);
                message = a.AddMessage(revision, facts.Route, hash, json, now).Value;
                await _repo.AddAsync(a, ct);
                reserve = await EvaluateAsync(a, facts, ct);
            }

            var answer = GrainVocabulary.Answer(a, revision, false, now);
            // An offset that needs room on the loan is saved first, tonnes claimed as held, and reserved after: the per-loan
            // reservation ledger saves on its own, so the allocation's claim never rides on (or is lost with) its race.
            if (!reserve) message.Answer(JsonSerializer.Serialize(answer, GrainVocabulary.Json));
            if (await _repo.TrySaveAsync(ct))
            {
                if (reserve)
                {
                    var reserved = await ReserveHeldAsync(a.Id, Actor, revision, ct);
                    answer = reserved ?? answer;
                }
                _logger.LogInformation("Grain allocation {Allocation} r{Revision}: {Outcome} {Status} {Reason}", portalId, revision, answer.Outcome,
                    answer.Status, answer.ReasonCode);
                return GrainIntakeResult.Ok(answer);
            }
            // Another request for the same allocation, the same tonnes or the same loan landed first: read again.
            _repo.Clear();
        }
        return GrainIntakeResult.TryLater();
    }

    private async Task<bool> EnabledAsync(GrainAllocationIntakeRequest request, CancellationToken ct)
    {
        var programme = SwitchProgrammes.Canonical(request.Programme) ?? SwitchProgrammes.Rhshf;
        string? product = null;
        if (!string.IsNullOrWhiteSpace(request.CaseReference))
            product = (await FindFacilityAsync(request.CaseReference, request.Cycle, ct))?.ProductCode;
        return await _switches.IsOnOrShadowAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, programme, product, ct);
    }

    private static GrainAllocationAnswerDto Replay(GrainAllocationMessage seen, GrainAllocation a)
    {
        var first = seen.AnswerJson is { } j ? JsonSerializer.Deserialize<GrainAllocationAnswerDto>(j, GrainVocabulary.Json) : null;
        return (first ?? GrainVocabulary.Answer(a, seen.Revision, true, seen.ReceivedAt)) with { Replayed = true };
    }

    private static string KeyOf(GrainAllocationFacts f) => f.Route == GmpSettlementRoute.CancelledOrReversed && string.IsNullOrWhiteSpace(f.BatchReference)
        ? $"NONE:{f.PortalAllocationId}"
        : GrainQuantityLedger.KeyFor(f.ExchangeOperator, f.WarehouseReceiptNumber, f.BatchReference);

    /// <summary>A later revision of an allocation already held. Facts never change once reserved (EX-007).</summary>
    /// <returns>True when the allocation now waits for room on the loan (reserved after the save).</returns>
    private async Task<bool> ApplyRevisionAsync(GrainAllocation a, GrainAllocationFacts f, CancellationToken ct)
    {
        var now = Now;
        switch (f.Route)
        {
            case GmpSettlementRoute.CancelledOrReversed:
                await CancelOrReverseAsync(a, f.Reason ?? "Cancelled by the portal.", ct);
                return false;

            case GmpSettlementRoute.ReconciliationHold when !a.HasPosting && a.Status is GrainAllocationStatus.Reserved
                or GrainAllocationStatus.AwaitingApproval or GrainAllocationStatus.Approved or GrainAllocationStatus.Recorded:
                // CL-D: both routes blocked. The tonnes and the reservation stay where they are; nothing is sent.
                a.HoldInPlace(GrainHoldReason.ReconciliationHold, f.Reason ?? "Held by the portal.", PortalActor, now);
                await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentHeld, ct);
                return false;
        }

        if (a.IsReevaluable)
        {
            // Nothing is reserved for it: start again from the new facts.
            var oldKey = a.EconomicQuantityKey;
            var before = (a.AppliedQuantityMt, a.HeldQuantityMt, a.Route);
            if (before.AppliedQuantityMt + before.HeldQuantityMt > 0 && await _repo.GetLedgerAsync(oldKey, ct) is { } old)
            {
                old.Release(before.Route, before.AppliedQuantityMt, now);
                old.Release(GmpSettlementRoute.ReconciliationHold, before.HeldQuantityMt, now);
            }
            a.TakeFacts(f, KeyOf(f));
            a.Hold(GrainHoldReason.None, "Re-evaluated from revision " + a.LatestRevision + ".", PortalActor, now, claimTonnes: false);
            return await EvaluateAsync(a, f, ct);
        }

        var same = a.Facts.SameMoneyFactsAs(f);
        if (same && a.HoldReason == GrainHoldReason.ReconciliationHold && f.Route == a.Route)
        {
            // The portal lifted its hold: the allocation carries on where it was.
            a.ClearHoldInPlace(PortalActor, now);
            return false;
        }
        if (same && f.Route == GmpSettlementRoute.OrdinarySale && string.Equals(f.SettlementStatus, "CONFIRMED", StringComparison.OrdinalIgnoreCase))
        {
            a.ConfirmSale(f.SettlementReference, PortalActor, now);
            await ClearAsync(a, ct, ServicingExceptionType.GmpPendingCashSettlement);
            return false;
        }
        if (same)
        {
            a.Note("RevisionUnchanged", PortalActor, now, "The facts are the same as before; nothing changed.");
            return false;
        }

        // EX-007: no silent reclassification. Nothing about the allocation changes; the portal cancels and sends a new one.
        a.Note("ChangeRefused", PortalActor, now, $"Revision {a.LatestRevision} changes the route, tonnes, value, batch or loan of an allocation " +
                                                  "already reserved. Cancel it and send a new allocation.");
        await RaiseExceptionAsync(a, ServicingExceptionType.GmpConflictingRoute, ServicingExceptionSeverity.High,
            $"{GrainVocabulary.Classification(a.Route)} {a.RequestedQuantityMt:N3} MT {a.NetValue:N2}",
            $"{GrainVocabulary.Classification(f.Route)} {f.QuantityMt:N3} MT {f.NetValue:N2}",
            $"Allocation {a.PortalAllocationId} came back changed at revision {a.LatestRevision} after it was {a.Status}. Nothing was changed.", ct);
        return false;
    }

    // ═══ Classification and exclusivity ═════════════════════════════════════════════════════════

    /// <summary>
    /// Evaluates an allocation that holds nothing yet: its route, its party and loan, its tonnes in the register and, for
    /// an offset, the reservation. Ends Refused, Held, Recorded or Reserved, with its tonnes claimed to match.
    /// </summary>
    private async Task<bool> EvaluateAsync(GrainAllocation a, GrainAllocationFacts f, CancellationToken ct)
    {
        var now = Now;
        if (!string.Equals(SwitchProgrammes.Canonical(f.Programme), SwitchProgrammes.Rhshf, StringComparison.Ordinal))
        {
            await RefuseAsync(a, GrainRefusalCode.ProgrammeMismatch, $"Grain allocations are taken for RH-SHF only, not {f.Programme} (EX-010).", ct);
            return false;
        }
        switch (f.Route)
        {
            case GmpSettlementRoute.Unclassified:
                await RefuseAsync(a, GrainRefusalCode.Unclassified,
                    "No settlement route has been approved for these tonnes, so nothing can settle them (CL-C).", ct);
                return false;
            case GmpSettlementRoute.CancelledOrReversed:
                await RefuseAsync(a, GrainRefusalCode.InvalidRequest, $"There is no allocation {a.PortalAllocationId} to cancel.", ct);
                return false;
        }
        if (!f.AcceptanceConfirmed)
        {
            await RefuseAsync(a, GrainRefusalCode.AcceptanceMissing, $"Batch {f.BatchReference} has no confirmed acceptance; nothing can settle it.", ct,
                ServicingExceptionType.GmpMissingAcceptance);
            return false;
        }
        if (f.PortalMakerId is { Length: > 0 } maker && string.Equals(maker, f.PortalCheckerId, StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(a, GrainRefusalCode.MakerCheckerSamePerson,
                $"The same person ({maker}) proposed and approved the allocation; it needs two people (GMP-019).", ct);
            return false;
        }

        CreditFacility? facility = null;
        if (f.Route == GmpSettlementRoute.DebtOffset)
        {
            facility = await CheckFacilityAsync(a, f, ct);
            if (facility is null) return false;
        }

        // The exclusivity register (EX-001, EX-002, EX-009, EX-010).
        var key = a.EconomicQuantityKey;
        var ledger = await _repo.GetLedgerAsync(key, ct);
        var batchOwner = await _repo.GetLedgerByBatchAsync(f.BatchReference, ct);
        if (batchOwner is not null && batchOwner.EconomicQuantityKey != key)
        {
            await RefuseAsync(a, GrainRefusalCode.DuplicateBatchReference,
                $"Batch {f.BatchReference} is already known with receipt {batchOwner.WarehouseReceiptNumber ?? "none"}; one batch has one receipt.", ct,
                ServicingExceptionType.GmpDuplicateBatchReference, facility);
            return false;
        }
        if (ledger is not null && !string.Equals(ledger.BatchReference, f.BatchReference.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(a, GrainRefusalCode.ReceiptReused,
                $"Warehouse receipt {f.ExchangeOperator} {f.WarehouseReceiptNumber} already backs batch {ledger.BatchReference}; it cannot back {f.BatchReference} (EX-002).",
                ct, ServicingExceptionType.GmpDuplicateWarehouseReceipt, facility);
            return false;
        }
        if (ledger is not null && !string.Equals(ledger.FacId, f.FacId, StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(a, GrainRefusalCode.CrossFac, $"Batch {f.BatchReference} belongs to another FAC; an allocation cannot cross FACs.", ct,
                ServicingExceptionType.GmpWrongFac, facility);
            return false;
        }
        if (ledger is not null && ledger.AcceptedMt != f.AcceptedQuantityMt)
        {
            a.Hold(GrainHoldReason.QuantityConflict, $"Batch {f.BatchReference} was accepted at {ledger.AcceptedMt:N3} MT in an earlier allocation, " +
                                                     $"{f.AcceptedQuantityMt:N3} MT in this one. Nothing is claimed until the portal reconciles it.", Actor, now,
                claimTonnes: false);
            await RaiseExceptionAsync(a, ServicingExceptionType.GmpPartialSettlementDiscrepancy, ServicingExceptionSeverity.High,
                $"{ledger.AcceptedMt:N3} MT accepted", $"{f.AcceptedQuantityMt:N3} MT accepted", a.StatusReason!, ct, facility);
            await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentHeld, ct, facility);
            return false;
        }
        if (ledger is null)
        {
            ledger = GrainQuantityLedger.Open(key, f.BatchReference, f.ExchangeOperator, f.WarehouseReceiptNumber, f.FacId,
                SwitchProgrammes.Canonical(f.Programme)!, f.Commodity, f.Season, f.AcceptedQuantityMt, now);
            await _repo.AddLedgerAsync(ledger, ct);
        }

        // A sale is claimed as cash; anything else is claimed as held first, and an offset moves onto its route only
        // for the tonnes the reservation takes.
        var route = f.Route == GmpSettlementRoute.OrdinarySale ? GmpSettlementRoute.OrdinarySale : GmpSettlementRoute.ReconciliationHold;
        var claim = ledger.Claim(route, f.QuantityMt, now);
        if (claim.IsFailure)
        {
            await RefuseAsync(a, GrainRefusalCode.OverAllocated, claim.Error + " The allocation is refused (EX-009).", ct,
                ServicingExceptionType.GmpQuantityOverAllocated, facility);
            return false;
        }

        switch (f.Route)
        {
            case GmpSettlementRoute.OrdinarySale:
                a.RecordSale(PortalActor, now);
                return false;
            case GmpSettlementRoute.ReconciliationHold:
                a.Hold(GrainHoldReason.ReconciliationHold, f.Reason ?? "Held by the portal.", PortalActor, now);
                return false;
        }

        // A debt offset.
        if (!f.PriceApproved)
        {
            a.Hold(GrainHoldReason.UnapprovedPrice, $"The price {f.PriceReference ?? "(none named)"} is not an approved one; the offset is held (GMP-011).",
                Actor, now);
            await RaiseExceptionAsync(a, ServicingExceptionType.GmpUnapprovedPrice, ServicingExceptionSeverity.Medium, "an approved price",
                f.PriceReference ?? "none", a.StatusReason!, ct, facility);
            await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentHeld, ct, facility);
            return false;
        }
        // Claimed as held; once saved, the per-loan reservation moves what the loan can take onto the offset route and the
        // rest stays held (ReserveHeldAsync).
        a.Hold(GrainHoldReason.None, CheckingText, Actor, now);
        return true;
    }

    /// <summary>The loan the offset names: booked, open, RH-SHF, the FAC's, the facility the portal named (GMP-009, GMP-010, GMP-020).</summary>
    private async Task<CreditFacility?> CheckFacilityAsync(GrainAllocation a, GrainAllocationFacts f, CancellationToken ct)
    {
        var all = await _facilities.GetAllBySourceReferenceAsync(FacilityTrack.Rhshf, f.CaseReference!.Trim(), ct);
        var facility = f.Cycle is { } c ? all.FirstOrDefault(x => x.Cycle == c) : all.FirstOrDefault();
        if (facility is null || facility.Track != FacilityTrack.Rhshf || facility.CbsLoanId is null)
        {
            await RefuseAsync(a, GrainRefusalCode.FacilityNotFound, PortalFacilityResolver.NotFoundMessage, ct, ServicingExceptionType.GmpWrongFacility);
            return null;
        }
        // Another FAC's loan is answered exactly as a loan that does not exist (LR-006 L6-SEC); the register knows which.
        if (string.IsNullOrWhiteSpace(facility.BorrowerPartyId)
            || !string.Equals(facility.BorrowerPartyId.Trim(), f.FacId, StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(a, GrainRefusalCode.FacilityNotFound, PortalFacilityResolver.NotFoundMessage, ct, ServicingExceptionType.GmpWrongBorrower,
                facility, internalDetail: $"Case {f.CaseReference} is FAC {facility.BorrowerPartyId}'s loan, not {f.FacId}'s.");
            return null;
        }
        if (f.FacilityReference is { Length: > 0 } named && !string.Equals(named, facility.FacilityReference, StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(a, GrainRefusalCode.WrongFacility, $"Case {f.CaseReference} is facility {facility.FacilityReference}, not {named}.", ct,
                ServicingExceptionType.GmpWrongFacility, facility);
            return null;
        }
        if (facility.Status != CreditFacilityStatus.Active)
        {
            await RefuseAsync(a, GrainRefusalCode.FacilityNotOpen,
                $"Facility {facility.FacilityReference} is {facility.Status}; an offset goes only to an open loan that still owes something.", ct, null, facility);
            return null;
        }
        if (!string.Equals(f.Currency, facility.Currency, StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(a, GrainRefusalCode.CurrencyMismatch, $"The offset is in {f.Currency}; the loan is in {facility.Currency}.", ct, null, facility);
            return null;
        }
        a.SetFacility(facility.Id, facility.FacilityReference);
        return facility;
    }

    // ═══ The reservation (OFFSET-CAP, M2, M3, the debit window) ═════════════════════════════════

    private const string CheckingText = "Checking what the loan can take.";

    /// <summary>
    /// Asks the per-loan reservation ledger (mixed repayment's <see cref="RepaymentReservationService"/>, the one every
    /// channel shares) for room on the loan for a held offset, and applies its answer to the allocation and its tonnes.
    /// The ledger reads what core banking says the loan owes now, takes off what other repayments already reserved (first
    /// to reserve wins, M3), refuses inside the nightly debit window of a due loan, and cuts the offset to the value of the
    /// whole kilograms that fit; the rest is an excess case held by policy (M2). The ledger saves on its own; the allocation
    /// is then read again and saved with the outcome. A lost race leaves the allocation held for the worker, and asking
    /// again finds the same reservation (one per allocation id), so nothing is reserved twice.
    /// </summary>
    /// <returns>The portal answer for <paramref name="answerRevision"/>, written on its message, when one was given.</returns>
    private async Task<GrainAllocationAnswerDto?> ReserveHeldAsync(Guid allocationId, string actor, int? answerRevision, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxSaveAttempts; attempt++)
        {
            var a = await _repo.GetAsync(allocationId, ct);
            if (a is null || a.Status != GrainAllocationStatus.Held || a.Route != GmpSettlementRoute.DebtOffset || a.FacilityId is not { } fid
                || a.HoldReason is not (GrainHoldReason.None or GrainHoldReason.DebitWindow or GrainHoldReason.BalanceUnavailable or GrainHoldReason.LoanOnHold))
                return null;
            var facility = await _facilities.GetByIdAsync(fid, ct);
            if (facility is null) return null;
            var q = a.RequestedQuantityMt;
            var v = a.NetValue;
            var outcome = await _reservations.ReserveAsync(new ReservationRequest(ReservationChannel.Grain, a.PortalAllocationId, facility.Id,
                facility.FacilityReference, a.FacId, v, a.Currency, a.BatchReference, VerificationOf(a), AllowPartial: true,
                CorrelationId: a.CorrelationId, EnablingSwitch: FinancialSwitchNames.GrainRepaymentPostingEnabled,
                Fit: available => Fit(q, v, available).Amount), ct);

            // The ledger's own save may have cleared what this context tracked: read everything again before applying.
            a = await _repo.GetAsync(allocationId, ct);
            if (a is null || a.Status != GrainAllocationStatus.Held) return null;
            var ledger = await _repo.GetLedgerAsync(a.EconomicQuantityKey, ct);
            if (ledger is null) return null;
            if (actor != Actor) a.Note("Recheck", actor, Now, $"Checked again (was held: {a.HoldReason}).");
            await ApplyReservationAsync(a, facility, ledger, outcome, ct);
            GrainAllocationAnswerDto? answer = null;
            if (answerRevision is { } rev && a.MessageFor(rev) is { AnswerJson: null } m)
            {
                answer = GrainVocabulary.Answer(a, rev, false, Now);
                m.Answer(JsonSerializer.Serialize(answer, GrainVocabulary.Json));
            }
            if (await _repo.TrySaveAsync(ct)) return answer ?? GrainVocabulary.Answer(a, a.LatestRevision, false, Now);
            _repo.Clear();
        }
        return null;
    }

    /// <summary>What verified the grain (Stage B): the portal's accepted batch, receipt, QC, approved price and valuation,
    /// and the CRMS's own e-WR verification and valuation when they are linked (CRMS-LR-008).</summary>
    private static string VerificationOf(GrainAllocation a) =>
        $"GMP {a.BatchReference} e-WR {a.ExchangeOperator ?? "-"}/{a.WarehouseReceiptNumber ?? "-"} QC {a.QcReference ?? "-"} " +
        $"price {a.PriceReference ?? "-"} valuation {a.ValuationVersion ?? "-"}" +
        (a.WarehouseReceiptVerificationId is { } wv ? $" WRV {wv:N}" : "") + (a.CommodityValuationId is { } cv ? $" VAL {cv:N}" : "");

    private async Task ApplyReservationAsync(GrainAllocation a, CreditFacility facility, GrainQuantityLedger ledger, ReservationOutcome o,
        CancellationToken ct)
    {
        var now = Now;
        if (o.Excess is { } excess) a.RecordExcess(excess.Id, excess.Reference);
        if (o.Reservation is { } r)
        {
            if (!r.IsActive)
            {
                // The allocation id already reserved once and that room was used or let go: the same tonnes never reserve again.
                await RefuseClaimedAsync(a, ledger, GrainRefusalCode.ReservationRefused,
                    $"Allocation {a.PortalAllocationId} already had a reservation on the loan ({r.Status}); it is never reserved again. " +
                    "Cancel it and send a new allocation.", facility, ct);
                return;
            }
            var (mt, value) = Fit(a.RequestedQuantityMt, a.NetValue, r.Amount);
            if (mt <= 0 || value != r.Amount)
                throw new InvalidOperationException($"Reservation {r.Id} of {r.Amount:N2} is not the value of whole kilograms of allocation {a.PortalAllocationId}.");
            a.RecordCap(r.CapBasis, r.OutstandingAtReserve, r.ReservedBeforeAtReserve, r.ReservedAt);
            var moved = ledger.MoveFromHeld(GmpSettlementRoute.DebtOffset, mt, now);
            if (moved.IsFailure) throw new InvalidOperationException(moved.Error);
            var reserved = a.Reserve(r.Id, mt, r.Amount, Actor, now);
            if (reserved.IsFailure) throw new InvalidOperationException(reserved.Error);

            await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentReceived, ct, facility);
            if (a.HeldQuantityMt > 0)
            {
                await RaiseExceptionAsync(a, ServicingExceptionType.GmpPartialSettlementDiscrepancy, ServicingExceptionSeverity.Low,
                    $"{a.RequestedQuantityMt:N3} MT worth {a.NetValue:N2}", $"{a.AppliedQuantityMt:N3} MT worth {a.AppliedAmount:N2} taken",
                    a.StatusReason + (a.ExcessCaseReference is { } x ? $" Excess case {x}." : ""), ct, facility);
                await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentHeld, ct, facility, partOnly: true);
            }
            await ClearAsync(a, ct, ServicingExceptionType.GmpUnapprovedPrice);
            return;
        }

        switch (o.Decision)
        {
            case ReservationDecision.Refused:
                await RefuseClaimedAsync(a, ledger, GrainRefusalCode.ReservationRefused, o.Message, facility, ct);
                return;
            case ReservationDecision.Held when o.HoldCode == ReservationHoldCodes.Currency:
                await RefuseClaimedAsync(a, ledger, GrainRefusalCode.CurrencyMismatch, o.Message, facility, ct);
                return;
        }
        var reason = o.HoldCode switch
        {
            ReservationHoldCodes.DebitWindow => GrainHoldReason.DebitWindow,
            ReservationHoldCodes.BalanceUnavailable => GrainHoldReason.BalanceUnavailable,
            ReservationHoldCodes.LoanOnHold => GrainHoldReason.LoanOnHold,
            ReservationHoldCodes.NothingFits => GrainHoldReason.NothingOutstanding,
            // Lost every race for the loan's room this time: still checking, the worker asks again.
            ReservationHoldCodes.Race => GrainHoldReason.None,
            _ => GrainHoldReason.ReconciliationHold,
        };
        KeepHeld(a, reason, o.Message, now);
        if (reason != GrainHoldReason.None)
            await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentHeld, ct, facility);
    }

    /// <summary>Refuses an allocation whose tonnes were already claimed as held: they are given back first.</summary>
    private async Task RefuseClaimedAsync(GrainAllocation a, GrainQuantityLedger ledger, GrainRefusalCode code, string reason, CreditFacility facility,
        CancellationToken ct)
    {
        ledger.Release(GmpSettlementRoute.ReconciliationHold, a.HeldQuantityMt, Now);
        await RefuseAsync(a, code, reason, ct, null, facility);
    }

    private static void KeepHeld(GrainAllocation a, GrainHoldReason reason, string text, DateTime at)
    {
        if (a.Status == GrainAllocationStatus.Held && a.HoldReason == reason && a.StatusReason == text) return;
        a.Hold(reason, text, Actor, at);
    }

    /// <summary>
    /// M2: the whole kilograms of an allocation of <paramref name="quantityMt"/> worth <paramref name="netValue"/> that fit in
    /// <paramref name="available"/>, and their value (to the kobo, rounded down). All of it when it fits. The same answer
    /// again for its own value (<c>Fit(q, v, Fit(q, v, a).Amount) == Fit(q, v, a)</c>), so a reservation made for that
    /// value maps back to exactly the same tonnes.
    /// </summary>
    public static (decimal AppliedMt, decimal Amount) Fit(decimal quantityMt, decimal netValue, decimal available)
    {
        if (available <= 0 || quantityMt <= 0 || netValue <= 0) return (0, 0);
        if (netValue <= available) return (quantityMt, netValue);
        var perMt = netValue / quantityMt;
        decimal Value(decimal mt) => Math.Floor(mt * perMt * 100m) / 100m;
        var kg = Math.Floor(available / perMt * 1000m) / 1000m;
        while (kg + 0.001m <= quantityMt && Value(kg + 0.001m) <= available) kg += 0.001m;
        while (kg > 0 && Value(kg) > available) kg -= 0.001m;
        return kg <= 0 ? (0, 0) : (kg, Value(kg));
    }

    // ═══ Cancellation and reversal requests from the portal ═════════════════════════════════════

    private async Task CancelOrReverseAsync(GrainAllocation a, string reason, CancellationToken ct)
    {
        var now = Now;
        if (a.Status is GrainAllocationStatus.Cancelled or GrainAllocationStatus.Reversed or GrainAllocationStatus.ReversalRequested)
        {
            a.Note("RevisionUnchanged", PortalActor, now, $"Already {a.Status}.");
            return;
        }
        if (a.IsCancellable)
        {
            var ledger = await _repo.GetLedgerAsync(a.EconomicQuantityKey, ct);
            var (applied, held, route) = (a.AppliedQuantityMt, a.HeldQuantityMt, a.Route);
            await ReleaseReservationAsync(a, "Cancelled by the portal", ct);
            if (a.Cancel(reason, PortalActor, now).IsFailure) return;
            ledger?.Release(route, applied, now);
            ledger?.Release(GmpSettlementRoute.ReconciliationHold, held, now);
            await ClearAsync(a, ct);
            return;
        }
        if (a.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled)
        {
            // A posted offset is never cancelled: it is reversed, by four people and core banking (CL-E, BD-09).
            a.RequestReversal(reason, PortalActor, now);
            await RaiseExceptionAsync(a, ServicingExceptionType.GmpReversalPending, ServicingExceptionSeverity.High,
                $"offset {a.CbsTransactionReference} reversed", "not yet reversed",
                $"The portal asked to reverse allocation {a.PortalAllocationId} ({a.ConfirmedAmount:N2}, core banking {a.CbsTransactionReference}). " +
                "Raise the reversal from the allocation; it needs every approval stage and is sent once.", ct);
            return;
        }
        // In flight: core banking's answer is awaited before anything else.
        a.Note("CancelWaits", PortalActor, now, $"The offset is {a.Status}; ask again once core banking has settled it.");
    }

    /// <summary>Gives the allocation's room on the loan back through the one ledger, in the caller's save.</summary>
    private async Task ReleaseReservationAsync(GrainAllocation a, string reason, CancellationToken ct)
    {
        if (a.ReservationId is not { } id) return;
        var (ok, message) = await _reservations.ReleaseAsync(id, reason, Actor, null, ct, save: false);
        if (!ok) _logger.LogWarning("Grain allocation {Allocation}: reservation {Reservation} not released: {Message}", a.PortalAllocationId, id, message);
    }

    /// <summary>Core banking applied the offset: the reservation is consumed through the one ledger, in the caller's save.</summary>
    private async Task ConsumeReservationAsync(GrainAllocation a, CancellationToken ct)
    {
        if (a.ReservationId is { } id) await _reservations.ConsumeConfirmedAsync(id, Actor, ct);
    }

    // ═══ Staff actions ══════════════════════════════════════════════════════════════════════════

    /// <summary>Re-checks a held offset now (a window that has passed, core banking readable again, a loan-wide hold resolved).</summary>
    public async Task<(bool Ok, string Message)> RecheckAsync(Guid allocationId, string actor, CancellationToken ct = default)
    {
        var a = await _repo.GetAsync(allocationId, ct);
        if (a is null) return (false, "There is no allocation with that id.");
        if (a.Status != GrainAllocationStatus.Held || a.Route != GmpSettlementRoute.DebtOffset
            || a.HoldReason is not (GrainHoldReason.None or GrainHoldReason.DebitWindow or GrainHoldReason.BalanceUnavailable or GrainHoldReason.LoanOnHold))
            return (false, $"Allocation {a.PortalAllocationId} is {a.Status} ({a.HoldReason}); only an offset held for the debit window, " +
                           "an unreadable balance or a hold on the loan is checked again here.");
        if (!await _switches.IsOnOrShadowAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, SwitchProgrammes.Rhshf, null, ct))
            return (false, "Grain repayments are switched off.");
        var answer = await ReserveHeldAsync(allocationId, actor, null, ct);
        if (answer is null) return (false, "Someone else changed the allocation or the loan at the same moment; try again.");
        return answer.Status == GrainVocabulary.Upper(GrainAllocationStatus.Reserved.ToString())
            ? (true, "Reserved.")
            : (true, $"Still held: {answer.Message}");
    }

    /// <summary>
    /// The CRMS's money approval for a reserved offset (LR-012 grain offset: FC maker and FC checker by default; CRMS-LR-009
    /// §6 Stage A). When the e-WR side asks for evidence (CommodityValuationEnabled), the allocation's CRMS verification and
    /// approved valuation are checked and linked first, with their fingerprints. The approval carries the portal's messages
    /// and the money facts (<see cref="GrainOffsetMoneyFacts"/>: amount, tonnes, reservation, e-WR and valuation
    /// fingerprints), so the approvers sign exactly what will be posted and the check before posting can prove it is
    /// unchanged. The person who raises it cannot decide it.
    /// <para>
    /// The same call replaces the approval of an approved offset the check before posting held (GR-011): only once every
    /// check but the approval passes again, under a new request; the old one is never reused.
    /// </para>
    /// </summary>
    public async Task<(bool Ok, string Message)> SendForApprovalAsync(Guid allocationId, Guid userId, string userName,
        CreateApprovalRequestHandler create, AddApprovalEvidenceHandler evidence, SubmitApprovalRequestHandler submit, CancellationToken ct = default)
    {
        var a = await _repo.GetAsync(allocationId, ct);
        if (a is null) return (false, "There is no allocation with that id.");
        var renewing = a.Status == GrainAllocationStatus.Approved && a.HoldReason == GrainHoldReason.PostingGate && !a.HasPosting;
        if (!renewing && (a.Status != GrainAllocationStatus.Reserved || a.HoldReason != GrainHoldReason.None))
            return (false, $"Allocation {a.PortalAllocationId} is {a.Status}{(a.HoldReason != GrainHoldReason.None ? $" and held ({a.HoldReason})" : "")}; " +
                           "only a reserved offset that is not held goes for approval.");
        if (await BlockingExceptionsAsync(a, ct) is { Count: > 0 } open)
            return (false, "Resolve the allocation's open differences first: " + string.Join("; ", open));
        if (a.FacilityId is not { } facilityId) return (false, "The allocation names no loan.");

        // Stage A evidence: the CRMS's own e-WR verification and valuation (CRMS-LR-008), linked with their fingerprints.
        var linked = await LinkEvidenceAsync(a, facilityId, ct);
        if (linked is not null) return (false, linked);

        if (renewing)
        {
            // Everything but the approval must pass again first: a new approval never covers a loan that cannot take it.
            var verdict = await _gate.CheckAsync(a, includeApproval: false, ct);
            var material = verdict.Failed.Where(c => c.Material && c.Code != GrainOffsetPostingGate.Codes.State).ToList();
            if (material.Count > 0)
                return (false, "A new approval would not cover it: " + string.Join(" ", material.Select(c => c.Detail)));
        }
        if (!await _repo.TrySaveAsync(ct)) return (false, "Someone else changed the allocation at the same moment; open it again.");

        var key = renewing ? $"GRAIN:{a.PortalAllocationId}:RENEW:{a.ApprovalRequestId:N}" : $"GRAIN:{a.PortalAllocationId}";
        var raised = await create.Handle(new CreateApprovalRequestCommand(ApprovalActionType.GrainOffset, a.FacilityId, a.FacilityReference, a.AppliedAmount,
            $"Grain offset {a.PortalAllocationId}: {a.AppliedQuantityMt:N3} MT of batch {a.BatchReference} for {a.AppliedAmount:N2}" +
            (a.HeldQuantityMt > 0 ? $" ({a.HeldQuantityMt:N3} MT held above what the loan can take)." : ".") +
            (a.CommodityValuationId is { } cv ? $" e-WR {a.ExchangeOperator}/{a.WarehouseReceiptNumber}, valuation {cv:N}." : "") +
            (renewing ? $" Replaces {a.ApprovalReference}: {a.StatusReason}" : ""),
            userId, userName, null, a.PortalAllocationId, null, a.Reference, a.CorrelationId, key), ct);
        if (!raised.IsSuccess) return (false, raised.Error ?? "The approval could not be raised.");
        var request = await _approvals.GetRequestAsync(raised.Data!.Id, ct);
        if (request is not null && request.Status == ApprovalRequestStatus.Draft)
        {
            var have = request.ActiveEvidence().Select(e => e.EvidenceType).ToHashSet(StringComparer.Ordinal);
            if (!have.Contains(PortalEvidenceType))
            {
                var payload = a.Messages.OrderBy(m => m.Revision).Select(m => m.PayloadJson).ToList();
                var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { allocation = a.Reference, messages = payload }));
                var added = await evidence.Handle(new AddApprovalEvidenceCommand(request.Id, PortalEvidenceType, $"{a.PortalAllocationId}.json",
                    "application/json", bytes, null, userId, userName), ct);
                if (!added.IsSuccess) return (false, added.Error ?? "The evidence could not be attached.");
            }
            if (!have.Contains(GrainOffsetMoneyFacts.EvidenceType))
            {
                var added = await evidence.Handle(new AddApprovalEvidenceCommand(request.Id, GrainOffsetMoneyFacts.EvidenceType,
                    GrainOffsetMoneyFacts.FileName(a), "application/json", GrainOffsetMoneyFacts.Bytes(a), null, userId, userName), ct);
                if (!added.IsSuccess) return (false, added.Error ?? "The money facts could not be attached.");
            }
            var sent = await submit.Handle(new SubmitApprovalRequestCommand(request.Id, userId, userName), ct);
            if (!sent.IsSuccess) return (false, sent.Error ?? "The approval could not be submitted.");
        }

        for (var attempt = 1; attempt <= MaxSaveAttempts; attempt++)
        {
            a = await _repo.GetAsync(allocationId, ct);
            if (a is null) return (false, "There is no allocation with that id.");
            if (a.ApprovalRequestId == raised.Data!.Id) return (true, $"Already with the approvers as {a.ApprovalReference}.");
            if (renewing)
            {
                var renewed = a.RenewApproval(raised.Data.Id, raised.Data.Reference, userName, Now);
                if (renewed.IsFailure) return (false, renewed.Error);
                await ClearAsync(a, ct, ServicingExceptionType.GmpPostingGateBlocked);
            }
            else
                a.AwaitApproval(raised.Data.Id, raised.Data.Reference, userName, Now);
            if (await _repo.TrySaveAsync(ct))
                return (true, renewing ? $"Sent for a new approval as {raised.Data.Reference}." : $"Sent for approval as {raised.Data.Reference}.");
            _repo.Clear();
        }
        return (false, "Someone else changed the allocation at the same moment; open it again.");
    }

    public const string PortalEvidenceType = "Portal grain allocation";

    /// <summary>
    /// When the e-WR side asks for evidence, checks the allocation's approved CRMS valuation and its receipt (approved, a
    /// loan offset on this loan, receipt verified, fresh, unpledged, value within tolerance of the portal's net value) and
    /// links both with their fingerprints. A re-verified receipt or a re-approved valuation updates the fingerprint; a
    /// different receipt or valuation is refused (never a silent swap). Returns why it cannot go ahead, or null.
    /// </summary>
    private async Task<string?> LinkEvidenceAsync(GrainAllocation a, Guid facilityId, CancellationToken ct)
    {
        if (_evidence is null) return null;
        var answer = await _evidence.CheckOffsetAsync(a.Id, facilityId, a.Programme, a.NetValue, ct);
        switch (answer.Outcome)
        {
            case CommodityOffsetEvidence.EvidenceOutcome.NotRequired:
                return null;
            case CommodityOffsetEvidence.EvidenceOutcome.Refused:
                return "The e-WR evidence does not allow the offset: " + answer.Message;
        }
        var e = answer.Evidence!;
        var link = a.LinkEvidence(e.VerificationId, e.VerificationFingerprint, e.ValuationId, e.ValuationFingerprint, Actor, Now);
        return link.IsFailure ? link.Error + " Cancel the allocation and send a new one." : null;
    }

    /// <summary>The reversal of a posted offset the portal asked to undo: a Reversal approval (every stage by default),
    /// naming core banking's transaction. Once approved the worker raises it through the orchestrator, once.</summary>
    public async Task<(bool Ok, string Message)> RaiseReversalAsync(Guid allocationId, Guid userId, string userName,
        CreateApprovalRequestHandler create, AddApprovalEvidenceHandler evidence, SubmitApprovalRequestHandler submit, CancellationToken ct = default)
    {
        var a = await _repo.GetAsync(allocationId, ct);
        if (a is null) return (false, "There is no allocation with that id.");
        if (a.Status != GrainAllocationStatus.ReversalRequested || a.CbsTransactionReference is null || a.ConfirmedAmount is not { } amount)
            return (false, $"Allocation {a.PortalAllocationId} is {a.Status}; a reversal is raised only for a posted offset the portal asked to undo.");
        var raised = await create.Handle(new CreateApprovalRequestCommand(ApprovalActionType.Reversal, a.FacilityId, a.FacilityReference, amount,
            $"Reverse grain offset {a.PortalAllocationId} (core banking {a.CbsTransactionReference}): {a.StatusReason}", userId, userName, null,
            $"{a.PortalAllocationId}:REV", a.CbsTransactionReference, a.Reference, a.CorrelationId, $"GRAIN-REV:{a.PortalAllocationId}"), ct);
        if (!raised.IsSuccess) return (false, raised.Error ?? "The reversal could not be raised.");
        var request = await _approvals.GetRequestAsync(raised.Data!.Id, ct);
        if (request is not null && request.Status == ApprovalRequestStatus.Draft)
        {
            if (request.ActiveEvidence().Count == 0)
            {
                var last = a.Messages.OrderBy(m => m.Revision).Last().PayloadJson;
                var added = await evidence.Handle(new AddApprovalEvidenceCommand(request.Id, "Portal reversal request", $"{a.PortalAllocationId}-reversal.json",
                    "application/json", System.Text.Encoding.UTF8.GetBytes(last), null, userId, userName), ct);
                if (!added.IsSuccess) return (false, added.Error ?? "The evidence could not be attached.");
            }
            var sent = await submit.Handle(new SubmitApprovalRequestCommand(request.Id, userId, userName), ct);
            if (!sent.IsSuccess) return (false, sent.Error ?? "The reversal could not be submitted.");
        }
        a = await _repo.GetAsync(allocationId, ct);
        if (a!.ReversalApprovalRequestId != raised.Data.Id)
        {
            a.ReversalRaised(raised.Data.Id, userName, Now);
            if (!await _repo.TrySaveAsync(ct)) return (false, "Someone else changed the allocation at the same moment; open it again.");
        }
        return (true, $"Reversal raised as {raised.Data.Reference}.");
    }

    /// <summary>The approval key of a reversed offset's tonnes release: one per allocation, so asking again finds the same request.</summary>
    public static string TonnesReleaseKey(GrainAllocation a) => $"GRAIN-RELEASE:{a.PortalAllocationId}";

    /// <summary>
    /// Asks for the tonnes of a reversed offset to be given back to the batch (CRMS-LR-009 §12, LR-014 X2): reversed grain is
    /// held and never reallocated without this separate approval (ReversedGrainRelease: FC maker and FC checker by default).
    /// No money moves. The person who asks cannot decide it.
    /// </summary>
    public async Task<(bool Ok, string Message)> RequestReversedTonnesReleaseAsync(Guid allocationId, Guid userId, string userName,
        CreateApprovalRequestHandler create, SubmitApprovalRequestHandler submit, CancellationToken ct = default)
    {
        var a = await _repo.GetAsync(allocationId, ct);
        if (a is null) return (false, "There is no allocation with that id.");
        if (a.Status != GrainAllocationStatus.Reversed || a.HeldQuantityMt <= 0)
            return (false, $"Allocation {a.PortalAllocationId} is {a.Status} holding {a.HeldQuantityMt:N3} MT; only a reversed offset's held tonnes are released.");
        var original = a.PostingInstructionId is { } pid ? await _postings.GetAsync(pid, ct) : null;
        if (original?.Status != PostingStatus.Reversed || original.ReconciliationStatus != PostingReconciliationStatus.Reconciled)
            return (false, "The reversal is not yet reconciled with core banking; the tonnes stay held until it is (§12).");
        var raised = await create.Handle(new CreateApprovalRequestCommand(ApprovalActionType.ReversedGrainRelease, a.FacilityId, a.FacilityReference,
            a.HeldAmount > 0 ? a.HeldAmount : a.NetValue,
            $"Give back {a.HeldQuantityMt:N3} MT of batch {a.BatchReference} held since grain offset {a.PortalAllocationId} was reversed " +
            $"(core banking {a.CbsTransactionReference}), so the portal may reallocate them. No money moves.",
            userId, userName, null, $"{a.PortalAllocationId}:RELEASE", a.CbsTransactionReference, a.Reference, a.CorrelationId, TonnesReleaseKey(a)), ct);
        if (!raised.IsSuccess) return (false, raised.Error ?? "The release could not be raised.");
        var request = await _approvals.GetRequestAsync(raised.Data!.Id, ct);
        if (request is not null && request.Status == ApprovalRequestStatus.Draft)
        {
            var sent = await submit.Handle(new SubmitApprovalRequestCommand(request.Id, userId, userName), ct);
            if (!sent.IsSuccess) return (false, sent.Error ?? "The release could not be submitted.");
        }
        a = await _repo.GetAsync(allocationId, ct);
        a!.Note("TonnesReleaseRequested", userName, Now, $"Release of {a.HeldQuantityMt:N3} MT raised as {raised.Data.Reference}.");
        await _repo.TrySaveAsync(ct);
        return (true, $"Release raised as {raised.Data.Reference}.");
    }

    /// <summary>
    /// Gives a reversed offset's held tonnes back to the batch once its ReversedGrainRelease approval is complete: the
    /// approval gate checks every decision (two different people, neither the requester; no administrator bypass) and the
    /// approval is used once. The allocation stays Reversed with its history; only the register's held tonnes go back.
    /// </summary>
    public async Task<(bool Ok, string Message)> ReleaseReversedTonnesAsync(Guid allocationId, string userName, CancellationToken ct = default)
    {
        var a = await _repo.GetAsync(allocationId, ct);
        if (a is null) return (false, "There is no allocation with that id.");
        var r = await _approvals.GetByIdempotencyKeyAsync(TonnesReleaseKey(a), ct);
        if (r is null || r.ActionType != ApprovalActionType.ReversedGrainRelease || r.SubjectReference != a.Reference)
            return (false, "No release of these tonnes has been asked for.");
        var key = $"GRAIN-RELEASE-EXEC:{a.Id:N}";
        var verdict = await _approvalGate.VerifyAsync(r.Id, r.Version, r.Amount, a.FacilityId ?? Guid.Empty, ApprovalActionType.ReversedGrainRelease, ct, key);
        if (!verdict.IsEligible)
            return (false, $"The release is not approved ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}");
        var released = a.ReleaseReversedTonnes(r.Reference, userName, Now);
        if (released.IsFailure) return (false, released.Error);
        var ledger = await _repo.GetLedgerAsync(a.EconomicQuantityKey, ct);
        if (ledger is null) return (false, "The batch register for these tonnes is missing.");
        ledger.Release(GmpSettlementRoute.ReconciliationHold, released.Value, Now);
        var claim = r.ClaimExecution(key, Actor, Now);
        if (claim.IsFailure) return (false, claim.Error);
        return await _repo.TrySaveAsync(ct)
            ? (true, $"{released.Value:N3} MT of batch {a.BatchReference} given back for the portal to reallocate.")
            : (false, "Someone else changed the allocation at the same moment; open it again.");
    }

    // ═══ The worker ═════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// One pass over the allocations still moving: held offsets checked again, approvals followed, approved offsets
    /// posted through the orchestrator (outside the debit window), postings followed to core banking's confirmed and
    /// reconciled repayment, reversals raised and followed, and long-pending items raised as exceptions. Reading never
    /// moves money; nothing is posted while the switches are off.
    /// </summary>
    public async Task<GrainWorkCounts> ProcessAsync(CancellationToken ct = default)
    {
        int reserved = 0, approved = 0, raised = 0, posted = 0, reconciled = 0, rejected = 0, unknown = 0, reversed = 0, alerts = 0;
        if (!await _switches.IsOnOrShadowAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, SwitchProgrammes.Rhshf, null, ct))
            return new(0, 0, 0, 0, 0, 0, 0, 0, 0);
        foreach (var id in await _repo.GetIdsToWorkAsync(100, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var a = await _repo.GetAsync(id, ct);
                if (a is null) continue;
                var before = a.Status;
                if (before == GrainAllocationStatus.Held)
                {
                    // The reservation ledger saves on its own; the allocation is read again and saved with its outcome.
                    if (await ReserveHeldAsync(id, Actor, null, ct) is { } held && held.Status == GrainVocabulary.Upper(GrainAllocationStatus.Reserved.ToString()))
                        reserved++;
                    continue;
                }
                var alerted = await StepAsync(a, ct);
                if (!await _repo.TrySaveAsync(ct)) { _repo.Clear(); continue; }
                if (alerted) alerts++;
                if (before == a.Status) continue;
                switch (a.Status)
                {
                    case GrainAllocationStatus.Reserved: reserved++; break;
                    case GrainAllocationStatus.Approved: approved++; break;
                    case GrainAllocationStatus.Posting: raised++; break;
                    case GrainAllocationStatus.Posted: posted++; break;
                    case GrainAllocationStatus.Reconciled: reconciled++; break;
                    case GrainAllocationStatus.PostingRejected or GrainAllocationStatus.Refused: rejected++; break;
                    case GrainAllocationStatus.PostingUnknown: unknown++; break;
                    case GrainAllocationStatus.Reversed: reversed++; break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _repo.Clear();
                _logger.LogError(ex, "Grain offset worker: allocation {Id} could not be worked", id);
            }
        }
        return new(reserved, approved, raised, posted, reconciled, rejected, unknown, reversed, alerts);
    }

    /// <summary>Moves one allocation on as far as it can go now. Returns true when it raised a pending alert.</summary>
    public async Task<bool> StepAsync(GrainAllocation a, CancellationToken ct)
    {
        var now = Now;
        switch (a.Status)
        {
            case GrainAllocationStatus.Held:
                // Handled by ReserveHeldAsync, which saves on its own.
                return false;

            case GrainAllocationStatus.Recorded:
                return await AlertIfPendingAsync(a, ServicingExceptionType.GmpPendingCashSettlement,
                    $"The ordinary sale of {a.AppliedQuantityMt:N3} MT has not been confirmed paid by the portal.", ct);

            case GrainAllocationStatus.Reserved:
                return await AlertIfPendingAsync(a, ServicingExceptionType.GmpPendingDebtOffset,
                    $"The offset of {a.AppliedAmount:N2} is reserved and has not been sent for approval.", ct);

            case GrainAllocationStatus.AwaitingApproval:
            {
                var r = a.ApprovalRequestId is { } rid ? await _approvals.GetRequestAsync(rid, ct) : null;
                if (r?.Status == ApprovalRequestStatus.Approved)
                {
                    a.Approved(Actor, now);
                    await RaisePostingAsync(a, ct);
                }
                else if (r?.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Cancelled)
                {
                    await ReleaseReservationAsync(a, $"The CRMS approval {r.Reference} was {r.Status}", ct);
                    await HoldTonnesAsync(a, ct);
                    a.ApprovalRefused($"The CRMS money approval {r.Reference} was {r.Status.ToString().ToLowerInvariant()}. Nothing was posted; " +
                                      "the tonnes stay held until the portal cancels the allocation.", Actor, now);
                    await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentRejected, ct);
                }
                else
                    return await AlertIfPendingAsync(a, ServicingExceptionType.GmpPendingDebtOffset,
                        $"The offset of {a.AppliedAmount:N2} has waited for its CRMS approval {a.ApprovalReference}.", ct);
                return false;
            }

            case GrainAllocationStatus.Approved:
                await RaisePostingAsync(a, ct);
                return a.Status == GrainAllocationStatus.Approved && await AlertIfPendingAsync(a, ServicingExceptionType.GmpPendingDebtOffset,
                    $"The approved offset of {a.AppliedAmount:N2} has not been posted: {a.StatusReason}", ct);

            case GrainAllocationStatus.Posting or GrainAllocationStatus.PostingUnknown or GrainAllocationStatus.Posted:
                await FollowPostingAsync(a, ct);
                return false;

            case GrainAllocationStatus.ReversalRequested:
                await FollowReversalAsync(a, ct);
                return false;
        }
        return false;
    }

    /// <summary>
    /// The posting instruction for an approved offset (CRMS-LR-009 §8): a grain offset (FT-003, posted by the orchestrator as a
    /// repayment with the GMP offset payment type) whose source is the portal's allocation id and whose externalId is fixed by
    /// the allocation (<see cref="GrainAllocation.PostingExternalId"/>), naming the exact approval version.
    /// </summary>
    public static PostingInstructionDraft DraftFor(GrainAllocation a, CreditFacility facility, ApprovalRequest approval, DateTime nowUtc) =>
        new(FinancialTransactionType.GrainOffset, PostingSourceSystem.RhshfPortal, a.PortalAllocationId, facility.Id, facility.FacilityReference,
            ApprovalProgrammes.Of(facility), a.FacId, a.AppliedAmount, a.Currency, CreditFacility.BankDate(nowUtc), approval.Id, approval.Version,
            Narrative: $"GMP offset {a.PortalAllocationId} batch {a.BatchReference} {a.AppliedQuantityMt:N3} MT", ExternalId: a.PostingExternalId);

    /// <summary>
    /// Raises the approved offset's posting through the orchestrator, once. The check just before posting
    /// (<see cref="GrainOffsetPostingGate"/>, Stage C) runs first: a passing problem leaves it approved and waiting; a
    /// material change holds it for a new approval, raises GmpPostingGateBlocked and tells the portal REPAYMENT_HELD.
    /// Only a Ready verdict submits, and the orchestrator checks the approval and the loan again before it sends.
    /// </summary>
    private async Task RaisePostingAsync(GrainAllocation a, CancellationToken ct)
    {
        var now = Now;
        if (a.HoldReason != GrainHoldReason.None || a.HasPosting || a.FacilityId is not { } fid) return;
        var verdict = await _gate.CheckAsync(a, includeApproval: true, ct);
        switch (verdict.Outcome)
        {
            case GrainPostingGateOutcome.Wait:
                a.Waiting(Actor, now, verdict.Reason);
                return;
            case GrainPostingGateOutcome.Hold:
                a.HoldInPlace(GrainHoldReason.PostingGate, "Held by the check before posting: " + verdict.Reason, Actor, now);
                await RaiseExceptionAsync(a, ServicingExceptionType.GmpPostingGateBlocked, ServicingExceptionSeverity.High, "the facts the approvers signed",
                    string.Join(", ", verdict.Failed.Where(c => c.Material).Select(c => c.Code)),
                    "Nothing was posted. " + verdict.Reason, ct);
                await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentHeld, ct);
                return;
        }
        var facility = await _facilities.GetByIdAsync(fid, ct);
        var r = a.ApprovalRequestId is { } rid ? await _approvals.GetRequestAsync(rid, ct) : null;
        if (facility is null || r is null) return;
        var submitted = await _orchestrator.SubmitAsync(DraftFor(a, facility, r, now), Guid.Empty, Actor, a.CorrelationId, ct);
        if (submitted.IsFailure)
        {
            a.Waiting(Actor, now, submitted.Error);
            return;
        }
        a.Posting(submitted.Value.Id, submitted.Value.Reference, Actor, now);
        // One reservation, one posting (both unique in the database). Saved with the allocation's own change.
        if (a.ReservationId is { } rid2)
        {
            var attached = await _coordination.AttachPostingAsync(rid2, submitted.Value.Id, Actor, ct);
            if (attached.IsFailure)
                _logger.LogWarning("Grain allocation {Allocation}: posting {Posting} not tied to reservation {Reservation}: {Error}",
                    a.PortalAllocationId, submitted.Value.Reference, rid2, attached.Error);
        }
    }

    /// <summary>
    /// What the check just before posting says about the allocation now (§15 "posting readiness"): every check with its
    /// outcome. Read only: nothing is held, raised or posted.
    /// </summary>
    public async Task<GrainPostingGateVerdict?> ReadinessAsync(Guid allocationId, CancellationToken ct = default)
    {
        var a = await _repo.GetAsync(allocationId, ct);
        return a is null ? null : await _gate.CheckAsync(a, includeApproval: true, ct);
    }

    /// <summary>Follows the orchestrator's instruction: only core banking's read-back moves the allocation on.</summary>
    private async Task FollowPostingAsync(GrainAllocation a, CancellationToken ct)
    {
        if (a.PostingInstructionId is not { } pid) return;
        var i = await _postings.GetAsync(pid, ct);
        if (i is null) return;
        var now = Now;
        switch (i.Status)
        {
            case PostingStatus.Unknown:
                if (a.Status != GrainAllocationStatus.PostingUnknown)
                {
                    a.PostingUnknown($"Core banking's answer to posting {i.Reference} was lost. It is read back, never sent again (EX-008).", Actor, now);
                    await RaiseExceptionAsync(a, ServicingExceptionType.GmpUnknownPostingOutcome, ServicingExceptionSeverity.High,
                        $"{i.Reference} ({i.IdempotencyKey})", "not confirmed", a.StatusReason!, ct);
                    await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentHeld, ct);
                }
                break;
            case PostingStatus.Confirmed or PostingStatus.Reversed:
                if (a.Status is GrainAllocationStatus.Posting or GrainAllocationStatus.PostingUnknown)
                {
                    var amount = i.Confirmations.LastOrDefault()?.ConfirmedAmount ?? i.Amount;
                    a.Posted(i.ExternalTransactionReference ?? "", amount, Actor, now);
                    await ConsumeReservationAsync(a, ct);
                    await ClearAsync(a, ct, ServicingExceptionType.GmpUnknownPostingOutcome, ServicingExceptionType.GmpPendingDebtOffset);
                    if (amount != a.AppliedAmount)
                        await RaiseExceptionAsync(a, ServicingExceptionType.GmpPaymentOffsetMismatch, ServicingExceptionSeverity.High,
                            $"{a.AppliedAmount:N2}", $"{amount:N2}", $"Core banking applied {amount:N2} for offset {a.PortalAllocationId}; {a.AppliedAmount:N2} was approved.", ct);
                }
                if (i.Status == PostingStatus.Reversed)
                {
                    await MarkReversedAsync(a, ct);
                    break;
                }
                if (i.ReconciliationStatus == PostingReconciliationStatus.Reconciled && a.Status == GrainAllocationStatus.Posted)
                {
                    // CRMS-LR-008 VAL-010: the valuation is used once, by this confirmed settlement (core banking's transaction).
                    if (a.CommodityValuationId is not null && _evidence is not null && a.CbsTransactionReference is { Length: > 0 } cbsRef)
                    {
                        var settled = await _evidence.MarkSettledAsync(a.Id, $"CBS {cbsRef}", ct);
                        if (settled.IsFailure)
                        {
                            a.Waiting(Actor, now, "Reconciled in core banking; the valuation could not be marked used yet: " + settled.Error);
                            break;
                        }
                    }
                    a.Reconciled(Actor, now);
                }
                break;
            case PostingStatus.Rejected or PostingStatus.Failed:
                if (a.Status == GrainAllocationStatus.PostingRejected) break;
                await ReleaseReservationAsync(a, $"Posting {i.Reference} {i.Status}", ct);
                await HoldTonnesAsync(a, ct);
                a.PostingRejected($"Posting {i.Reference} was {i.Status.ToString().ToLowerInvariant()}: {i.StatusReason}. Nothing was applied to the loan.",
                    Actor, now);
                await ClearAsync(a, ct, ServicingExceptionType.GmpUnknownPostingOutcome);
                await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentRejected, ct);
                break;
        }
    }

    private async Task FollowReversalAsync(GrainAllocation a, CancellationToken ct)
    {
        var now = Now;
        var original = a.PostingInstructionId is { } pid ? await _postings.GetAsync(pid, ct) : null;
        if (original?.Status == PostingStatus.Reversed)
        {
            await MarkReversedAsync(a, ct);
            return;
        }
        if (a.ReversalInstructionId is not null || a.ReversalApprovalRequestId is not { } rid || original is null) return;
        var r = await _approvals.GetRequestAsync(rid, ct);
        if (r?.Status != ApprovalRequestStatus.Approved || !long.TryParse(original.ExternalTransactionReference, out var txn)) return;
        var facility = await _facilities.GetByIdAsync(original.FacilityId, ct);
        if (facility is null) return;
        var draft = new PostingInstructionDraft(FinancialTransactionType.RepaymentReversal, PostingSourceSystem.RhshfPortal, $"{a.PortalAllocationId}:REV",
            facility.Id, facility.FacilityReference, ApprovalProgrammes.Of(facility), a.FacId, original.Amount, original.Currency,
            CreditFacility.BankDate(now), r.Id, r.Version, ReversesInstructionId: original.Id, ReversesCbsTransactionId: txn,
            Narrative: $"Reversal of GMP offset {a.PortalAllocationId}");
        var submitted = await _orchestrator.SubmitAsync(draft, Guid.Empty, Actor, a.CorrelationId, ct);
        if (submitted.IsFailure)
        {
            a.Waiting(Actor, now, "Reversal waits: " + submitted.Error);
            return;
        }
        a.ReversalPosting(submitted.Value.Id, Actor, now);
    }

    /// <summary>The offset's tonnes go from the offset route to held in the register; the allocation follows in the caller.</summary>
    private async Task HoldTonnesAsync(GrainAllocation a, CancellationToken ct)
    {
        if (a.AppliedQuantityMt <= 0) return;
        (await _repo.GetLedgerAsync(a.EconomicQuantityKey, ct))?.MoveToHeld(GmpSettlementRoute.DebtOffset, a.AppliedQuantityMt, Now);
    }

    /// <summary>
    /// A reversal raised through the correction workflow (CRMS-LR-014 TYPE-GRAIN, REV-013) undid the posting of an offset that may
    /// already be reconciled, which the worker no longer follows: the allocation is marked reversed and its tonnes held, exactly as
    /// for a portal-asked reversal. Nothing is released for reallocation or cash settlement (REV-011). True when it moved.
    /// </summary>
    public async Task<bool> FollowCorrectionReversalAsync(Guid postingInstructionId, CancellationToken ct = default)
    {
        var original = await _postings.GetAsync(postingInstructionId, ct);
        if (original is not { Status: PostingStatus.Reversed }) return false;
        var listed = (await _repo.GetForFacilityAsync(original.FacilityId, ct)).FirstOrDefault(x => x.PostingInstructionId == postingInstructionId);
        if (listed is null || listed.Status == GrainAllocationStatus.Reversed) return false;
        var a = await _repo.GetAsync(listed.Id, ct);
        if (a is null) return false;
        if (a.Status is GrainAllocationStatus.Posting or GrainAllocationStatus.PostingUnknown or GrainAllocationStatus.Posted)
            await FollowPostingAsync(a, ct);
        else
            await MarkReversedAsync(a, ct);
        return await _repo.TrySaveAsync(ct) && a.Status == GrainAllocationStatus.Reversed;
    }

    private async Task MarkReversedAsync(GrainAllocation a, CancellationToken ct)
    {
        if (a.Status == GrainAllocationStatus.Reversed) return;
        // LR-014 X2: reversed grain is held, never reallocated without the portal's own separate decision.
        await HoldTonnesAsync(a, ct);
        a.Reversed(Actor, Now);
        await ClearAsync(a, ct, ServicingExceptionType.GmpReversalPending);
    }

    private async Task<bool> AlertIfPendingAsync(GrainAllocation a, ServicingExceptionType type, string detail, CancellationToken ct)
    {
        var hours = await _policy.GetAsync<int>(ServicingPolicyKeys.GrainPendingAlertHours, ct);
        if (hours <= 0 || Now - a.LastChangedAt < TimeSpan.FromHours(hours)) return false;
        var key = SubjectKey(a, type);
        if ((await _servicing.GetExceptionsAsync(a.FacilityId ?? Guid.Empty, ct)).Any(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey == key))
            return false;
        await RaiseExceptionAsync(a, type, ServicingExceptionSeverity.Low, $"settled within {hours} hours", $"{a.Status} since {a.LastChangedAt:yyyy-MM-dd HH:mm} UTC",
            detail, ct);
        return true;
    }

    // ═══ Exceptions and portal updates ══════════════════════════════════════════════════════════

    public static string SubjectKey(GrainAllocation a, ServicingExceptionType type) => SubjectKey(a.PortalAllocationId, type);

    public static string SubjectKey(string portalAllocationId, ServicingExceptionType type)
    {
        var key = $"GMP:{portalAllocationId}:{type}";
        return key.Length > 120 ? key[..120] : key;
    }

    /// <summary>The allocation's open differences that stop it being posted (all but the reminders, the cut notice and the
    /// check before posting's own hold, which a new approval clears).</summary>
    public async Task<List<string>> BlockingExceptionsAsync(GrainAllocation a, CancellationToken ct)
    {
        var prefix = $"GMP:{a.PortalAllocationId}:";
        return (await _servicing.GetExceptionsAsync(a.FacilityId ?? Guid.Empty, ct))
            .Where(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey?.StartsWith(prefix, StringComparison.Ordinal) == true
                        && x.ExceptionType is not (ServicingExceptionType.GmpPendingDebtOffset or ServicingExceptionType.GmpPendingCashSettlement
                            or ServicingExceptionType.GmpPartialSettlementDiscrepancy or ServicingExceptionType.GmpUnapprovedPrice
                            or ServicingExceptionType.GmpPostingGateBlocked))
            .Select(x => $"{x.ExceptionType}: {x.Detail}")
            .ToList();
    }

    private async Task RefuseAsync(GrainAllocation a, GrainRefusalCode code, string reason, CancellationToken ct,
        ServicingExceptionType? exception = null, CreditFacility? facility = null, string? internalDetail = null)
    {
        a.Refuse(code, reason, Actor, Now);
        // Another FAC's loan is never named on the exception: it is held against no facility, so that FAC's own reads never show it.
        if (exception is { } type)
            await RaiseExceptionAsync(a, type, ServicingExceptionSeverity.Medium, "an allocation the CRMS can take", GrainVocabulary.Upper(code.ToString()),
                internalDetail is null ? reason : $"{reason} {internalDetail}", ct,
                type == ServicingExceptionType.GmpWrongBorrower ? null : facility);
        // The portal hears a refusal on the loan it named only when that loan is the FAC's: another FAC's case gets nothing.
        if (facility is not null && exception != ServicingExceptionType.GmpWrongBorrower)
            await RaiseEventAsync(a, RhshfCallbackEventType.RepaymentRejected, ct, facility);
    }

    private async Task RaiseExceptionAsync(GrainAllocation a, ServicingExceptionType type, ServicingExceptionSeverity severity, string expected,
        string actual, string detail, CancellationToken ct, CreditFacility? facility = null)
    {
        var facilityId = facility?.Id ?? a.FacilityId ?? Guid.Empty;
        var reference = facility?.FacilityReference ?? a.FacilityReference ?? a.CaseReference ?? a.PortalAllocationId;
        var key = SubjectKey(a, type);
        var open = (await _servicing.GetExceptionsAsync(facilityId, ct))
            .FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey == key && x.ExceptionType == type);
        var full = $"Allocation {a.PortalAllocationId} ({a.Reference}), batch {a.BatchReference}: {detail}";
        if (open is not null)
        {
            open.SeenAgain(expected, actual, full, severity, null, Now);
            return;
        }
        await _servicing.AddExceptionAsync(ServicingReconciliationException.Open(facilityId, reference, type, severity, expected, actual, full, null, Now,
            type is ServicingExceptionType.GmpPaymentOffsetMismatch or ServicingExceptionType.GmpUnknownPostingOutcome ? PostingExceptions.FinanceOwner
                : "Grain repayments", key), ct);
    }

    private async Task ClearAsync(GrainAllocation a, CancellationToken ct, params ServicingExceptionType[] only)
    {
        var prefix = $"GMP:{a.PortalAllocationId}:";
        foreach (var x in (await _servicing.GetExceptionsAsync(a.FacilityId ?? Guid.Empty, ct))
                 .Where(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey?.StartsWith(prefix, StringComparison.Ordinal) == true
                             && (only.Length == 0 || only.Contains(x.ExceptionType))))
            x.Clear(null, Now);
    }

    /// <summary>
    /// REPAYMENT_RECEIVED, REPAYMENT_HELD or REPAYMENT_REJECTED for the loan, once per allocation, event type and state
    /// (the same key never raises twice, so a resend carries the same event id: GMP-014). Needs the grain switch and
    /// the portal events switch; nothing is raised for a loan the FAC does not hold.
    /// </summary>
    private async Task RaiseEventAsync(GrainAllocation a, RhshfCallbackEventType type, CancellationToken ct, CreditFacility? facility = null,
        bool partOnly = false)
    {
        if (_portal is null) return;
        facility ??= a.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
        if (facility is null || facility.Track != FacilityTrack.Rhshf) return;
        var programme = SwitchProgrammes.Of(facility);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, programme, facility.ProductCode, ct)
            || !await _switches.IsOnAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, programme, facility.ProductCode, ct))
            return;
        var stateKey = partOnly ? "PART" : $"{a.Status}:{a.HoldReason}:{a.RefusalCode}";
        var key = $"GA:{a.PortalAllocationId}:{type}:{stateKey}";
        if (key.Length > 200) key = key[..200];
        var payload = new PortalGrainAllocationPayload(a.PortalAllocationId, a.Reference, a.LatestRevision, GrainVocabulary.Classification(a.Route),
            GrainVocabulary.Outcome(a), GrainVocabulary.Upper(a.Status.ToString()), GrainVocabulary.ReasonCode(a), a.StatusReason, a.BatchReference,
            a.ExchangeOperator, a.WarehouseReceiptNumber, a.RequestedQuantityMt, a.AppliedQuantityMt, a.HeldQuantityMt, a.NetValue, a.AppliedAmount,
            a.HeldAmount, a.MaximumAmountAtCheck, a.OutstandingAtCheck, a.CapCheckedAt, a.PostingReference, a.CbsTransactionReference,
            Confirmed: false);
        await _portal.RaiseAsync(facility, type, key, Now, a.CorrelationId, new HashSet<string>(StringComparer.Ordinal),
            e => e with { GrainAllocation = payload }, ct);
    }

    private async Task<CreditFacility?> FindFacilityAsync(string caseReference, int? cycle, CancellationToken ct)
    {
        var all = await _facilities.GetAllBySourceReferenceAsync(FacilityTrack.Rhshf, caseReference.Trim(), ct);
        return cycle is { } c ? all.FirstOrDefault(x => x.Cycle == c) : all.FirstOrDefault();
    }

    // ═══ Reads ══════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The batch as the CRMS knows it (WF-G, ST-10, GMP-024): the register's figures, rebuilt from the allocations and
    /// checked against them. Any difference is listed; a balanced batch has none.
    /// </summary>
    public async Task<GrainBatchReconciliationDto?> ReconcileBatchAsync(string batchReference, CancellationToken ct = default)
    {
        var ledger = await _repo.GetLedgerByBatchAsync(batchReference, ct);
        if (ledger is null) return null;
        var allocations = (await _repo.GetForKeyAsync(ledger.EconomicQuantityKey, ct)).ToList();
        var differences = new List<string>();
        decimal cash = 0, offset = 0, held = 0;
        foreach (var a in allocations)
        {
            held += a.HeldQuantityMt;
            if (a.Route == GmpSettlementRoute.OrdinarySale) cash += a.AppliedQuantityMt;
            else if (a.Route == GmpSettlementRoute.DebtOffset) offset += a.AppliedQuantityMt;
            else held += a.AppliedQuantityMt;
            if (a.AcceptedQuantityMt != ledger.AcceptedMt && a.Status != GrainAllocationStatus.Refused)
                differences.Add($"{a.PortalAllocationId} says the batch was accepted at {a.AcceptedQuantityMt:N3} MT, not {ledger.AcceptedMt:N3} MT.");
            if (a.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled && a.ConfirmedAmount is { } c && c != a.AppliedAmount)
                differences.Add($"{a.PortalAllocationId}: core banking applied {c:N2}, {a.AppliedAmount:N2} was approved.");
        }
        if (cash != ledger.CashMt) differences.Add($"Cash allocations add up to {cash:N3} MT; the register holds {ledger.CashMt:N3} MT.");
        if (offset != ledger.OffsetMt) differences.Add($"Offset allocations add up to {offset:N3} MT; the register holds {ledger.OffsetMt:N3} MT.");
        if (held != ledger.HeldMt) differences.Add($"Held tonnes add up to {held:N3} MT; the register holds {ledger.HeldMt:N3} MT.");
        if (ledger.UnallocatedMt < 0) differences.Add("More is claimed than was accepted.");

        var confirmed = allocations.Where(a => a.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled).ToList();
        var now = Now;
        return new GrainBatchReconciliationDto(ledger.BatchReference, ledger.EconomicQuantityKey, ledger.ExchangeOperator, ledger.WarehouseReceiptNumber,
            ledger.FacId, ledger.Programme, ledger.AcceptedMt, ledger.CashMt, ledger.OffsetMt, ledger.HeldMt, ledger.UnallocatedMt,
            confirmed.Sum(a => a.AppliedQuantityMt), confirmed.Sum(a => a.ConfirmedAmount ?? 0m),
            allocations.Where(a => a.Status == GrainAllocationStatus.CashSettled).Sum(a => a.AppliedQuantityMt),
            allocations.Where(a => a.Status is GrainAllocationStatus.Reserved or GrainAllocationStatus.AwaitingApproval or GrainAllocationStatus.Approved
                or GrainAllocationStatus.Posting or GrainAllocationStatus.PostingUnknown).Sum(a => a.AppliedAmount),
            differences.Count == 0, differences,
            allocations.Select(a => GrainVocabulary.Answer(a, a.LatestRevision, false, a.LastChangedAt)).ToList(), now);
    }
}

/// <summary>
/// REPAYMENT_RECEIVED, REPAYMENT_HELD and REPAYMENT_REJECTED (CRMS-LR-007): where a grain allocation stands with the
/// CRMS. <c>confirmed</c> is always false here: only REPAYMENT_CONFIRMED, raised once core banking holds the
/// repayment, says the loan was repaid (EX-005; no success before confirmation).
/// </summary>
public record PortalGrainAllocationPayload(
    string AllocationId,
    string CrmsReference,
    int Revision,
    string Classification,
    string Outcome,
    string Status,
    string? ReasonCode,
    string? Message,
    string BatchReference,
    string? ExchangeOperator,
    string? WarehouseReceiptNumber,
    decimal RequestedQuantityMt,
    decimal AppliedQuantityMt,
    decimal HeldQuantityMt,
    decimal NetValue,
    decimal AppliedAmount,
    decimal HeldAmount,
    decimal? MaximumAmount,
    decimal? OutstandingAtCheck,
    DateTime? CheckedAt,
    string? PostingReference,
    string? CbsReference,
    bool Confirmed);
