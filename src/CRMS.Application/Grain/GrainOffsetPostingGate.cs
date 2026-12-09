using System.Globalization;
using System.Text;
using System.Text.Json;
using CRMS.Application.Approvals;
using CRMS.Application.Commodity;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Grain;

/// <summary>
/// The money facts of one grain offset that the CRMS's two approvers sign (CRMS-LR-009 §6 Stage A/B): the allocation,
/// its reservation, the tonnes and amount going to the loan, and the e-WR verification and valuation fingerprints it rests
/// on (CRMS-LR-008). Attached to the GrainOffset approval as evidence, so its SHA-256 is sealed in the approved version;
/// the check before posting rebuilds it from the allocation as it stands and refuses a difference (GR-011, GR-REVAL).
/// Every figure is written as fixed text, so the same facts always give the same bytes.
/// </summary>
public static class GrainOffsetMoneyFacts
{
    public const string EvidenceType = "Grain offset money facts";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public sealed record Facts(
        string Schema,
        string AllocationId,
        string PortalAllocationId,
        string Reference,
        string FacId,
        string? FacilityId,
        string? FacilityReference,
        string? ReservationId,
        string BatchReference,
        string? ExchangeOperator,
        string? WarehouseReceiptNumber,
        string AppliedQuantityMt,
        string AppliedAmount,
        string NetValue,
        string Currency,
        string? PriceReference,
        string? PortalValuationVersion,
        string? WarehouseReceiptVerificationId,
        string? WarehouseReceiptVerificationFingerprint,
        string? CommodityValuationId,
        string? CommodityValuationFingerprint,
        string ExternalId);

    public static Facts Of(GrainAllocation a) => new("grain-offset-money-facts/1", a.Id.ToString("N"), a.PortalAllocationId, a.Reference, a.FacId,
        a.FacilityId?.ToString("N"), a.FacilityReference, a.ReservationId?.ToString("N"), a.BatchReference, a.ExchangeOperator, a.WarehouseReceiptNumber,
        a.AppliedQuantityMt.ToString("F3", CultureInfo.InvariantCulture), a.AppliedAmount.ToString("F2", CultureInfo.InvariantCulture),
        a.NetValue.ToString("F2", CultureInfo.InvariantCulture), a.Currency, a.PriceReference, a.ValuationVersion,
        a.WarehouseReceiptVerificationId?.ToString("N"), a.WarehouseReceiptVerificationFingerprint?.ToLowerInvariant(),
        a.CommodityValuationId?.ToString("N"), a.CommodityValuationFingerprint?.ToLowerInvariant(), a.PostingExternalId);

    public static byte[] Bytes(GrainAllocation a) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Of(a), Json));

    public static string Hash(GrainAllocation a) => ApprovalEvidence.HashOf(Bytes(a));

    public static string FileName(GrainAllocation a) => $"{a.PortalAllocationId}-money-facts.json";
}

public enum GrainPostingGateOutcome
{
    /// <summary>Every check passed: the posting may be raised now.</summary>
    Ready,
    /// <summary>Something passing (the switch, core banking unreadable, the nightly debit window, a loan-wide hold, the
    /// allocation's own open differences): the offset stays approved and is checked again on the next pass.</summary>
    Wait,
    /// <summary>A material change since the approval (§6 Stage C): nothing is posted until a new approval, or the portal
    /// cancels and sends a new allocation.</summary>
    Hold,
}

/// <summary>One check made just before posting, passed or not.</summary>
public sealed record GrainPostingGateCheck(string Code, bool Passed, bool Material, string Detail);

public sealed record GrainPostingGateVerdict(
    GrainPostingGateOutcome Outcome,
    IReadOnlyList<GrainPostingGateCheck> Checks,
    decimal? LiveOutstanding,
    decimal? Room,
    Guid? ApprovalRequestId,
    int? ApprovalVersion)
{
    public bool IsReady => Outcome == GrainPostingGateOutcome.Ready;

    public IReadOnlyList<GrainPostingGateCheck> Failed => Checks.Where(c => !c.Passed).ToList();

    public string Reason => string.Join(" ", Failed.Select(c => c.Detail));
}

/// <summary>
/// The grain offset's check immediately before posting (CRMS-LR-009 §6 Stage C, §12, §13; GR-REVAL): everything that may
/// have changed since the CRMS's two approvers signed is read again, and the posting is raised only when all of it still
/// holds. The posting orchestrator then checks the approval and the loan once more before every send (LR-013 Stage D);
/// this gate is the grain side's own, made before the instruction exists.
/// <list type="bullet">
/// <item>GrainRepaymentPostingEnabled is on for the loan's programme;</item>
/// <item>the allocation is approved, not held, and nothing else was raised for it; one instruction at most exists for it, and
/// it is this allocation's own (its derived externalId);</item>
/// <item>the loan is open, RH-SHF, the FAC's, in the offset's currency (cross-FAC refused, GR-024);</item>
/// <item>the reservation is still this allocation's, active and for the approved amount, through the one per-loan ledger
/// (RepaymentReservationService), tied to no other posting; and the batch register still holds its tonnes on the offset
/// route (never also a cash sale);</item>
/// <item>when the e-WR side asks for evidence (CommodityValuationEnabled): the verification and valuation are linked, still
/// valid and fresh, not pledged, unchanged (fingerprints) and the valuation not already used;</item>
/// <item>the money facts the approvers signed are the facts now (their SHA-256 on the approval), and the LR-012 approval
/// gate answers Eligible for this amount, this loan and this allocation's externalId;</item>
/// <item>core banking is read now: outside the RH-SHF nightly debit window of a due loan, and what the loan owes now still
/// covers the offset after what other repayments reserved first (O ≤ min(N, L), GR-CAP);</item>
/// <item>the loan has no open reconciliation hold, and the allocation no open difference of its own.</item>
/// </list>
/// A passing problem waits; a material one holds the offset for a new approval. Reading never moves money.
/// </summary>
public class GrainOffsetPostingGate
{
    private readonly IGrainAllocationRepository _allocations;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IRepaymentReservationRepository _reservations;
    private readonly IFinancialPostingRepository _postings;
    private readonly ILoanServicingRepository _servicing;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalGate _gate;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly IFineractDirectService _cbs;
    private readonly RepaymentReservationService _ledger;
    private readonly CommodityOffsetEvidence? _evidence;
    private readonly TimeProvider _clock;

    public GrainOffsetPostingGate(IGrainAllocationRepository allocations, ICreditFacilityRepository facilities, IRepaymentReservationRepository reservations,
        IFinancialPostingRepository postings, ILoanServicingRepository servicing, IApprovalRepository approvals, IApprovalGate gate,
        IFinancialSwitches switches, IServicingPolicy policy, IFineractDirectService cbs, RepaymentReservationService ledger,
        CommodityOffsetEvidence? evidence = null, TimeProvider? clock = null)
    {
        _allocations = allocations;
        _facilities = facilities;
        _reservations = reservations;
        _postings = postings;
        _servicing = servicing;
        _approvals = approvals;
        _gate = gate;
        _switches = switches;
        _policy = policy;
        _cbs = cbs;
        _ledger = ledger;
        _evidence = evidence;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Codes of the checks, as the verdict and the readiness page name them.</summary>
    public static class Codes
    {
        public const string Switch = "SWITCH";
        public const string State = "STATE";
        public const string Facility = "FACILITY";
        public const string Reservation = "RESERVATION";
        public const string Tonnes = "TONNES";
        public const string Posting = "POSTING";
        public const string OwnDifferences = "OWN_DIFFERENCES";
        public const string Evidence = "EWR_EVIDENCE";
        public const string MoneyFacts = "MONEY_FACTS";
        public const string Approval = "APPROVAL";
        public const string CoreBanking = "CORE_BANKING";
        public const string DebitWindow = "DEBIT_WINDOW";
        public const string LoanHold = "LOAN_HOLD";
        public const string Cap = "CAP";
    }

    /// <summary>
    /// Runs every check for the allocation as it stands. <paramref name="includeApproval"/> false leaves out the approval
    /// and the signed money facts: what a new approval would have to cover (the renewal checks that first).
    /// </summary>
    public async Task<GrainPostingGateVerdict> CheckAsync(GrainAllocation a, bool includeApproval = true, CancellationToken ct = default)
    {
        var checks = new List<GrainPostingGateCheck>();
        void Pass(string code, string detail) => checks.Add(new(code, true, false, detail));
        void Wait(string code, string detail) => checks.Add(new(code, false, false, detail));
        void Hold(string code, string detail) => checks.Add(new(code, false, true, detail));
        GrainPostingGateVerdict Verdict(decimal? owed = null, decimal? room = null, ApprovalRequest? r = null) => new(
            checks.Any(c => !c.Passed && c.Material) ? GrainPostingGateOutcome.Hold
            : checks.Any(c => !c.Passed) ? GrainPostingGateOutcome.Wait : GrainPostingGateOutcome.Ready,
            checks, owed, room, r?.Id, r?.Version);

        // The loan.
        var facility = a.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
        if (facility is null)
        {
            Hold(Codes.Facility, $"Allocation {a.PortalAllocationId} names no loan the CRMS holds.");
            return Verdict();
        }
        if (!await _switches.IsOnOrShadowAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            Wait(Codes.Switch, "Grain repayments are switched off for this loan's programme; nothing is posted.");
        else
            Pass(Codes.Switch, "Grain repayments are on (in shadow the orchestrator only records what it would post).");

        if (a.Route != GmpSettlementRoute.DebtOffset || a.Status != GrainAllocationStatus.Approved)
            Hold(Codes.State, $"Allocation {a.PortalAllocationId} is {a.Status}; only an approved debt offset is posted.");
        else if (a.HoldReason != GrainHoldReason.None && a.HoldReason != GrainHoldReason.PostingGate)
            Hold(Codes.State, $"Allocation {a.PortalAllocationId} is held ({a.HoldReason}); nothing is posted while it is held.");
        else
            Pass(Codes.State, "Approved and not held.");

        if (facility.Track != FacilityTrack.Rhshf || facility.CbsLoanId is null)
            Hold(Codes.Facility, $"Loan {facility.FacilityReference} is not a booked RH-SHF loan.");
        else if (facility.Status != CreditFacilityStatus.Active)
            Hold(Codes.Facility, $"Loan {facility.FacilityReference} is {facility.Status}; an offset goes only to an open loan (a settled loan takes no repayment).");
        else if (string.IsNullOrWhiteSpace(facility.BorrowerPartyId)
                 || !string.Equals(facility.BorrowerPartyId.Trim(), a.FacId, StringComparison.OrdinalIgnoreCase))
            Hold(Codes.Facility, $"Loan {facility.FacilityReference} is not FAC {a.FacId}'s; an offset never crosses FACs.");
        else if (!string.Equals(facility.Currency, a.Currency, StringComparison.OrdinalIgnoreCase))
            Hold(Codes.Facility, $"The offset is in {a.Currency}; loan {facility.FacilityReference} is in {facility.Currency}.");
        else
            Pass(Codes.Facility, $"Loan {facility.FacilityReference} is open and the FAC's.");

        // The one posting this allocation may ever have: its own externalId, nothing else.
        var existing = await _postings.FindBySourceAsync(PostingSourceSystem.RhshfPortal, a.PortalAllocationId, FinancialTransactionType.GrainOffset, ct);
        // (A second instruction under the same externalId is refused by the database's unique key on it.)
        if (existing is not null && existing.IdempotencyKey != a.PostingExternalId)
            Hold(Codes.Posting, $"Posting {existing.Reference} already exists for allocation {a.PortalAllocationId} under another identity; it is never posted twice.");
        else if (a.HasPosting && a.PostingInstructionId != existing?.Id)
            Hold(Codes.Posting, $"Allocation {a.PortalAllocationId} already has posting {a.PostingReference}.");
        else
            Pass(Codes.Posting, existing is null ? "Nothing has been posted for it." : $"Its own posting {existing.Reference} exists already (picked up, never raised again).");

        // The reservation, through the one per-loan ledger.
        var reservation = a.ReservationId is { } rid ? await _reservations.GetReservationAsync(rid, ct) : null;
        if (reservation is null)
            Hold(Codes.Reservation, $"Allocation {a.PortalAllocationId} holds no reservation on the loan.");
        else if (!reservation.IsActive)
            Hold(Codes.Reservation, $"Its reservation #{reservation.Sequence} is {reservation.Status}; the room on the loan is no longer held for it.");
        else if (reservation.Channel != ReservationChannel.Grain || !string.Equals(reservation.SourceKey, a.PortalAllocationId, StringComparison.Ordinal)
                 || reservation.FacilityId != facility.Id)
            Hold(Codes.Reservation, $"Reservation #{reservation.Sequence} is not this allocation's on this loan.");
        else if (reservation.Amount != a.AppliedAmount)
            Hold(Codes.Reservation, $"Its reservation holds {reservation.Amount:N2}; {a.AppliedAmount:N2} was approved.");
        else if (reservation.PostingInstructionId is { } tied && tied != existing?.Id)
            Hold(Codes.Reservation, $"Its reservation is already tied to another posting.");
        else
            Pass(Codes.Reservation, $"Reservation #{reservation.Sequence} of {reservation.Amount:N2} is active and this allocation's.");

        var ledger = await _allocations.GetLedgerAsync(a.EconomicQuantityKey, ct);
        if (ledger is null || ledger.OffsetMt < a.AppliedQuantityMt)
            Hold(Codes.Tonnes, $"The batch register no longer holds {a.AppliedQuantityMt:N3} MT of batch {a.BatchReference} on the offset route.");
        else
            Pass(Codes.Tonnes, $"{a.AppliedQuantityMt:N3} MT of batch {a.BatchReference} are claimed on the offset route and nowhere else.");

        // The allocation's own open differences (not the reminders, not this gate's own hold).
        var prefix = $"GMP:{a.PortalAllocationId}:";
        var exceptions = await _servicing.GetExceptionsAsync(facility.Id, ct);
        var own = exceptions.Where(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey?.StartsWith(prefix, StringComparison.Ordinal) == true
                                        && x.ExceptionType is not (ServicingExceptionType.GmpPendingDebtOffset or ServicingExceptionType.GmpPendingCashSettlement
                                            or ServicingExceptionType.GmpPartialSettlementDiscrepancy or ServicingExceptionType.GmpUnapprovedPrice
                                            or ServicingExceptionType.GmpPostingGateBlocked))
            .ToList();
        if (own.Count > 0)
            Wait(Codes.OwnDifferences, "Open differences on the allocation: " + string.Join("; ", own.Select(x => $"{x.ExceptionType}: {x.Detail}")));
        else
            Pass(Codes.OwnDifferences, "No open difference on the allocation.");

        // The e-WR evidence (CRMS-LR-008).
        await CheckEvidenceAsync(a, facility, Pass, Hold, ct);

        // The approval and the money facts it signed.
        ApprovalRequest? approval = null;
        if (includeApproval)
        {
            approval = a.ApprovalRequestId is { } aid ? await _approvals.GetRequestAsync(aid, ct) : null;
            if (approval is null)
            {
                Hold(Codes.Approval, $"Allocation {a.PortalAllocationId} has no CRMS money approval.");
            }
            else
            {
                var signed = approval.ActiveEvidence().FirstOrDefault(e => e.EvidenceType == GrainOffsetMoneyFacts.EvidenceType);
                if (signed is null)
                    Hold(Codes.MoneyFacts, $"Approval {approval.Reference} carries no signed money facts; send the offset for a new approval.");
                else if (!string.Equals(signed.Sha256, GrainOffsetMoneyFacts.Hash(a), StringComparison.OrdinalIgnoreCase))
                    Hold(Codes.MoneyFacts, $"The money facts approved under {approval.Reference} (the amount, the tonnes, the reservation, the e-WR or the valuation) " +
                                           "are not the facts now. A new approval is needed.");
                else
                    Pass(Codes.MoneyFacts, $"The facts signed under {approval.Reference} are the facts now.");

                var verdict = await _gate.VerifyAsync(approval.Id, approval.Version, a.AppliedAmount, facility.Id, ApprovalActionType.GrainOffset, ct,
                    a.PostingExternalId);
                switch (verdict.Outcome)
                {
                    case ApprovalGateOutcome.Eligible:
                        Pass(Codes.Approval, $"Approval {approval.Reference} v{approval.Version} allows {a.AppliedAmount:N2} on this loan.");
                        break;
                    case ApprovalGateOutcome.ReconciliationHold or ApprovalGateOutcome.NotEnabled:
                        Wait(Codes.Approval, string.Join(" ", verdict.Problems));
                        break;
                    default:
                        Hold(Codes.Approval, $"Approval {approval.Reference} does not allow this posting ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}");
                        break;
                }
            }
        }

        // The loan-wide hold (MC-024), also for the renewal, which skips the approval gate.
        var holds = exceptions.Where(x => x.Status == ServicingExceptionStatus.Open && ServicingReconciliationRules.HoldsMoney(x.ExceptionType)
                                          && !ServicingExceptionScopes.QuantityScoped(x.ExceptionType)).ToList();
        if (holds.Count > 0)
            Wait(Codes.LoanHold, $"Loan {facility.FacilityReference} has open reconciliation differences ({string.Join(", ", holds.Select(h => h.ExceptionType).Distinct())}).");
        else
            Pass(Codes.LoanHold, "No open reconciliation difference on the loan.");

        // Core banking, read now.
        if (facility.CbsLoanId is not { } loanId)
            return Verdict(r: approval);
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure || !read.Value.Loan.SummaryReported)
        {
            Wait(Codes.CoreBanking, "Core banking could not be read, so what the loan owes now is not known. Nothing is assumed and nothing is posted.");
            return Verdict(r: approval);
        }
        Pass(Codes.CoreBanking, "Core banking read now.");
        var now = _clock.GetUtcNow().UtcDateTime;
        if (await _ledger.InDebitWindowAsync(read.Value, now, ct))
            Wait(Codes.DebitWindow, "Core banking's nightly debit may be collecting an instalment due on this loan now; the offset posts once the window has passed.");
        else
            Pass(Codes.DebitWindow, "Outside the nightly debit window.");

        // GR-CAP: O ≤ min(N, L), with L what core banking says is owed now, less what other repayments reserved first.
        var (basis, _) = await _policy.GetWithVersionAsync<string>(ServicingPolicyKeys.CapBasis, ct);
        var owed = basis == "DueAndOverdue" ? RepaymentWindow.DueAndOverdue(read.Value, now) : read.Value.Loan.Summary.TotalOutstanding;
        var all = await _reservations.GetReservationsAsync(facility.Id, ct);
        var postings = await _postings.GetForFacilityAsync(facility.Id, ct);
        bool InLoanAlready(RepaymentReservation r) => r.PostingInstructionId is { } p
                                                       && postings.FirstOrDefault(i => i.Id == p) is { Status: PostingStatus.Confirmed or PostingStatus.Reversed };
        var mine = reservation?.Sequence ?? int.MaxValue;
        var ahead = all.Where(r => r.IsActive && r.Id != reservation?.Id && r.Sequence < mine && !InLoanAlready(r)).Sum(r => r.Amount);
        var reserved = all.Where(r => r.PostingInstructionId is not null).Select(r => r.PostingInstructionId!.Value).ToHashSet();
        var unreserved = postings.Where(i => i.IsOutstandingClaim && !reserved.Contains(i.Id) && i.Id != existing?.Id).Sum(i => i.Amount);
        var room = Math.Max(0m, owed - ahead - unreserved);
        if (a.AppliedAmount > a.NetValue)
            Hold(Codes.Cap, $"The offset of {a.AppliedAmount:N2} is more than the grain's net value of {a.NetValue:N2}.");
        else if (a.AppliedAmount > room)
            Hold(Codes.Cap, $"Core banking says the loan owes {owed:N2} now and {ahead + unreserved:N2} is reserved ahead or on its way: it can take {room:N2}, " +
                            $"not the {a.AppliedAmount:N2} approved. Nothing above what the loan owes is ever posted; the portal cancels and sends a new allocation.");
        else
            Pass(Codes.Cap, $"The loan owes {owed:N2} and can take {room:N2}; {a.AppliedAmount:N2} fits.");

        return Verdict(owed, room, approval);
    }

    private async Task CheckEvidenceAsync(GrainAllocation a, CreditFacility facility, Action<string, string> pass, Action<string, string> hold,
        CancellationToken ct)
    {
        if (_evidence is null || !await _evidence.RequiredAsync(SwitchProgrammes.Of(facility), ct))
        {
            pass(Codes.Evidence, "The e-WR side asks for no evidence for this programme (commodity valuation is off).");
            return;
        }
        if (a.WarehouseReceiptVerificationId is not { } wv || a.CommodityValuationId is not { } cv
            || string.IsNullOrWhiteSpace(a.WarehouseReceiptVerificationFingerprint) || string.IsNullOrWhiteSpace(a.CommodityValuationFingerprint))
        {
            hold(Codes.Evidence, "The offset rests on no CRMS e-WR verification and valuation. Send it for a new approval once FC has valued it.");
            return;
        }
        var still = await _evidence.RecheckForPostingAsync(wv, a.WarehouseReceiptVerificationFingerprint, cv, a.CommodityValuationFingerprint, ct);
        if (still.IsFailure)
            hold(Codes.Evidence, still.Error);
        else
            pass(Codes.Evidence, "The receipt is still verified, fresh and unpledged, and the valuation unchanged and unused.");
    }
}
