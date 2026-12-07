using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Grain;

/// <summary>The facts the portal sends for one allocation, frozen on the allocation when it is first evaluated.</summary>
public sealed record GrainAllocationFacts(
    string PortalAllocationId,
    GmpSettlementRoute Route,
    string Programme,
    string FacId,
    string? CaseReference,
    int? Cycle,
    string? FacilityReference,
    string BatchReference,
    string? ExchangeOperator,
    string? WarehouseReceiptNumber,
    string? Commodity,
    string? Season,
    decimal AcceptedQuantityMt,
    bool AcceptanceConfirmed,
    string? QcReference,
    decimal QuantityMt,
    decimal ValuePerMt,
    decimal GrossValue,
    decimal Deductions,
    decimal NetValue,
    string Currency,
    string? PriceReference,
    bool PriceApproved,
    string? ValuationVersion,
    string? PortalMakerId,
    string? PortalMakerName,
    string? PortalCheckerId,
    string? PortalCheckerName,
    DateTime? PortalApprovedAt,
    string? SettlementStatus,
    string? SettlementReference,
    string? Reason,
    string CorrelationId)
{
    /// <summary>The figures that, once reserved, may never change under the same allocation id (EX-007).</summary>
    public bool SameMoneyFactsAs(GrainAllocationFacts other) =>
        Route == other.Route && QuantityMt == other.QuantityMt && NetValue == other.NetValue && GrossValue == other.GrossValue
        && string.Equals(BatchReference, other.BatchReference, StringComparison.OrdinalIgnoreCase)
        && string.Equals(WarehouseReceiptNumber ?? "", other.WarehouseReceiptNumber ?? "", StringComparison.OrdinalIgnoreCase)
        && string.Equals(FacId, other.FacId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(CaseReference ?? "", other.CaseReference ?? "", StringComparison.OrdinalIgnoreCase)
        && Cycle == other.Cycle;
}

/// <summary>
/// One allocation of a GMP batch the RH-SHF portal told the CRMS about (CRMS-LR-007, CRMSQA#11): the portal's
/// GMPSettlementAllocation as the CRMS received it, keyed on the portal's allocation id (unique), with every message
/// the portal sent for it (unique per revision) and an append-only audit of every change.
/// <para>
/// The CRMS acts only on a debt offset (route B): it checks the facility and borrower, claims the tonnes in the
/// exclusivity register, reserves the amount against the loan's live outstanding (cutting the tonnes to fit and
/// holding the rest, M2), takes the CRMS's money approval and posts through the LR-013 orchestrator. Classifying a
/// batch posts nothing (EX-005): only core banking's confirmed repayment, read back, counts. Facts never change after
/// they are reserved; a change needs the portal to cancel and send a new allocation (EX-007).
/// </para>
/// </summary>
public class GrainAllocation : AggregateRoot
{
    public const int MaxPortalIdLength = 64;

    public string Reference { get; private set; } = string.Empty;
    public string PortalAllocationId { get; private set; } = string.Empty;
    public int LatestRevision { get; private set; }
    public GmpSettlementRoute Route { get; private set; }
    public GrainAllocationStatus Status { get; private set; }
    public GrainHoldReason HoldReason { get; private set; }
    public GrainRefusalCode RefusalCode { get; private set; }
    public string? StatusReason { get; private set; }

    public string Programme { get; private set; } = string.Empty;
    public string FacId { get; private set; } = string.Empty;
    public string? CaseReference { get; private set; }
    public int? Cycle { get; private set; }
    public Guid? FacilityId { get; private set; }
    public string? FacilityReference { get; private set; }

    public string BatchReference { get; private set; } = string.Empty;
    public string EconomicQuantityKey { get; private set; } = string.Empty;
    public string? ExchangeOperator { get; private set; }
    public string? WarehouseReceiptNumber { get; private set; }
    public string? Commodity { get; private set; }
    public string? Season { get; private set; }
    public decimal AcceptedQuantityMt { get; private set; }
    public string? QcReference { get; private set; }

    public decimal RequestedQuantityMt { get; private set; }
    /// <summary>Tonnes on the allocation's route (offset or cash) in the exclusivity register.</summary>
    public decimal AppliedQuantityMt { get; private set; }
    /// <summary>Tonnes claimed but on no route: the whole allocation while held, the excess cut from an offset (M2),
    /// or a reversed offset.</summary>
    public decimal HeldQuantityMt { get; private set; }

    public decimal ValuePerMt { get; private set; }
    public decimal GrossValue { get; private set; }
    public decimal Deductions { get; private set; }
    public decimal NetValue { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public string? PriceReference { get; private set; }
    public bool PriceApproved { get; private set; }
    public string? ValuationVersion { get; private set; }

    /// <summary>The offset the CRMS will ask core banking to apply: never more than the loan owed, less what was
    /// already reserved, when it was checked (OFFSET-CAP).</summary>
    public decimal AppliedAmount { get; private set; }
    public decimal HeldAmount { get; private set; }
    public string? CapBasis { get; private set; }
    public decimal? OutstandingAtCheck { get; private set; }
    public decimal? ReservedBeforeAtCheck { get; private set; }
    /// <summary>The most the loan could take when it was checked: what the portal is told when it sends more (GR-009).</summary>
    public decimal? MaximumAmountAtCheck { get; private set; }
    public DateTime? CapCheckedAt { get; private set; }

    public string? PortalMakerId { get; private set; }
    public string? PortalMakerName { get; private set; }
    public string? PortalCheckerId { get; private set; }
    public string? PortalCheckerName { get; private set; }
    public DateTime? PortalApprovedAt { get; private set; }

    public string? SettlementStatus { get; private set; }
    public string? SettlementReference { get; private set; }
    public string? Reason { get; private set; }

    /// <summary>The per-loan reservation (mixed repayment's RepaymentReservation, the one ledger every channel shares).</summary>
    public Guid? ReservationId { get; private set; }
    /// <summary>The excess-value case for the part above what the loan could take (M2: held by policy, never posted).</summary>
    public Guid? ExcessCaseId { get; private set; }
    public string? ExcessCaseReference { get; private set; }

    // ── Evidence links (CRMS-LR-008 #12, checked by LR-009 #13 before posting) ───────────────────────
    /// <summary>The CRMS's own e-WR verification this allocation rests on (#12 WarehouseReceiptVerification.Id).</summary>
    public Guid? WarehouseReceiptVerificationId { get; private set; }
    /// <summary>SHA-256 of the verification's facts when linked; #13's pre-posting recheck compares it again.</summary>
    public string? WarehouseReceiptVerificationFingerprint { get; private set; }
    /// <summary>The approved valuation the offset's value rests on (#12 CommodityValuation.Id, with CommodityValuation.Fingerprint).</summary>
    public Guid? CommodityValuationId { get; private set; }
    /// <summary>SHA-256 of the valuation when linked; a changed valuation stops the posting (#13).</summary>
    public string? CommodityValuationFingerprint { get; private set; }
    public Guid? ApprovalRequestId { get; private set; }
    public string? ApprovalReference { get; private set; }
    public Guid? PostingInstructionId { get; private set; }
    public string? PostingReference { get; private set; }
    public string? CbsTransactionReference { get; private set; }
    public decimal? ConfirmedAmount { get; private set; }
    public Guid? ReversalApprovalRequestId { get; private set; }
    public Guid? ReversalInstructionId { get; private set; }

    public string CorrelationId { get; private set; } = string.Empty;
    public DateTime ReceivedAt { get; private set; }
    public DateTime LastChangedAt { get; private set; }
    public DateTime? ConfirmedAt { get; private set; }
    public DateTime? ReconciledAt { get; private set; }
    public int Version { get; private set; }

    private readonly List<GrainAllocationMessage> _messages = [];
    private readonly List<GrainAllocationAudit> _audit = [];
    public IReadOnlyList<GrainAllocationMessage> Messages => _messages.AsReadOnly();
    public IReadOnlyList<GrainAllocationAudit> AuditTrail => _audit.AsReadOnly();

    private GrainAllocation() { }

    /// <summary>A new allocation, from the first message the portal sent for it.</summary>
    public static GrainAllocation Receive(GrainAllocationFacts f, string economicQuantityKey, DateTime at)
    {
        var a = new GrainAllocation
        {
            PortalAllocationId = f.PortalAllocationId.Trim(),
            ReceivedAt = at,
            Version = 1,
        };
        a.Reference = $"GOA-{at:yyyyMMdd}-{a.Id.ToString("N")[..8].ToUpperInvariant()}";
        a.TakeFacts(f, economicQuantityKey);
        a.LastChangedAt = at;
        a.Status = GrainAllocationStatus.Held;
        a.HoldReason = GrainHoldReason.None;
        a.Log("Received", null, f.Route.ToString(), "Portal", at, $"Allocation {a.PortalAllocationId} received.");
        return a;
    }

    /// <summary>Takes the portal's facts again (a refused or held allocation re-sent under a new revision).</summary>
    public void TakeFacts(GrainAllocationFacts f, string economicQuantityKey)
    {
        Route = f.Route;
        Programme = f.Programme;
        FacId = f.FacId.Trim();
        CaseReference = f.CaseReference?.Trim();
        Cycle = f.Cycle;
        FacilityReference = f.FacilityReference?.Trim();
        BatchReference = f.BatchReference.Trim().ToUpperInvariant();
        EconomicQuantityKey = economicQuantityKey;
        ExchangeOperator = f.ExchangeOperator?.Trim().ToUpperInvariant();
        WarehouseReceiptNumber = f.WarehouseReceiptNumber?.Trim().ToUpperInvariant();
        Commodity = f.Commodity?.Trim();
        Season = f.Season?.Trim();
        AcceptedQuantityMt = f.AcceptedQuantityMt;
        QcReference = f.QcReference?.Trim();
        RequestedQuantityMt = f.QuantityMt;
        ValuePerMt = f.ValuePerMt;
        GrossValue = f.GrossValue;
        Deductions = f.Deductions;
        NetValue = f.NetValue;
        Currency = f.Currency.Trim().ToUpperInvariant();
        PriceReference = f.PriceReference?.Trim();
        PriceApproved = f.PriceApproved;
        ValuationVersion = f.ValuationVersion?.Trim();
        PortalMakerId = f.PortalMakerId?.Trim();
        PortalMakerName = f.PortalMakerName?.Trim();
        PortalCheckerId = f.PortalCheckerId?.Trim();
        PortalCheckerName = f.PortalCheckerName?.Trim();
        PortalApprovedAt = f.PortalApprovedAt;
        SettlementStatus = f.SettlementStatus?.Trim().ToUpperInvariant();
        SettlementReference = f.SettlementReference?.Trim();
        Reason = f.Reason?.Trim();
        CorrelationId = f.CorrelationId;
    }

    /// <summary>The loan the offset is for, once the CRMS found it and checked it is the FAC's.</summary>
    public void SetFacility(Guid? facilityId, string? facilityReference)
    {
        FacilityId = facilityId;
        if (facilityReference is not null) FacilityReference = facilityReference;
    }

    public GrainAllocationFacts Facts => new(PortalAllocationId, Route, Programme, FacId, CaseReference, Cycle, FacilityReference, BatchReference,
        ExchangeOperator, WarehouseReceiptNumber, Commodity, Season, AcceptedQuantityMt, true, QcReference, RequestedQuantityMt, ValuePerMt,
        GrossValue, Deductions, NetValue, Currency, PriceReference, PriceApproved, ValuationVersion, PortalMakerId, PortalMakerName, PortalCheckerId,
        PortalCheckerName, PortalApprovedAt, SettlementStatus, SettlementReference, Reason, CorrelationId);

    // ── What the status means ────────────────────────────────────────────────────────────────────

    /// <summary>Anything has been, or may have been, sent to core banking for it.</summary>
    public bool HasPosting => PostingInstructionId is not null;

    /// <summary>Nothing has gone to core banking, so the portal may still cancel it outright.</summary>
    public bool IsCancellable => !HasPosting && Status is GrainAllocationStatus.Held or GrainAllocationStatus.Reserved
        or GrainAllocationStatus.AwaitingApproval or GrainAllocationStatus.Approved or GrainAllocationStatus.Recorded
        or GrainAllocationStatus.PostingRejected or GrainAllocationStatus.Refused;

    /// <summary>Re-evaluated from the start when the portal sends a new revision: nothing is reserved for it.</summary>
    public bool IsReevaluable => !HasPosting && ReservationId is null && Status is GrainAllocationStatus.Refused or GrainAllocationStatus.Held;

    public bool IsFinal => Status is GrainAllocationStatus.Reconciled or GrainAllocationStatus.Cancelled or GrainAllocationStatus.Reversed
        or GrainAllocationStatus.CashSettled;

    // ── Posting identity (CRMS-LR-009 §8, §10) ──────────────────────────────────────────────────

    public const string ExternalIdPrefix = "CRMS-GO-";

    /// <summary>
    /// The externalId core banking stores on the offset's repayment, fixed by the allocation itself: one allocation can only
    /// ever reach core banking under this one identity (core banking refuses a second transaction with it), whatever
    /// happens to the CRMS's own instruction row, worker or retry.
    /// </summary>
    public string PostingExternalId => ExternalIdFor(Id);

    public static string ExternalIdFor(Guid allocationId) => $"{ExternalIdPrefix}{allocationId:N}";

    /// <summary>The allocation a grain offset's externalId names, or null for any other externalId.</summary>
    public static Guid? AllocationIdFromExternalId(string? externalId) =>
        externalId is { } e && e.StartsWith(ExternalIdPrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(e[ExternalIdPrefix.Length..], "N", out var id) ? id : null;

    /// <summary>
    /// The check just before posting found a material change, so the approval it was given no longer covers it: a new money
    /// approval replaces it (CRMS-LR-009 Stage C, GR-011). Only an approved offset held by that check, with nothing posted.
    /// </summary>
    public Result RenewApproval(Guid approvalRequestId, string approvalReference, string actor, DateTime at)
    {
        if (Status != GrainAllocationStatus.Approved || HoldReason != GrainHoldReason.PostingGate || HasPosting)
            return Result.Failure($"Allocation {PortalAllocationId} is {Status} ({HoldReason}); only an approved offset held by the check before posting " +
                                  "is sent for a new approval.");
        if (approvalRequestId == ApprovalRequestId)
            return Result.Failure("The new approval must be a different request from the one it replaces.");
        var old = ApprovalReference;
        ApprovalRequestId = approvalRequestId;
        ApprovalReference = approvalReference;
        HoldReason = GrainHoldReason.None;
        StatusReason = null;
        Status = GrainAllocationStatus.AwaitingApproval;
        Log("ApprovalRenewed", old, approvalReference, actor, at, "The approval was replaced after the check before posting found a change.");
        Touch(at);
        return Result.Success();
    }

    /// <summary>
    /// The tonnes of a reversed offset are held, never put back on their own (LR-014 X2). Two people approve their release
    /// (a ReversedGrainRelease approval); only then are they given back to the batch for the portal to reallocate.
    /// Returns the tonnes released.
    /// </summary>
    public Result<decimal> ReleaseReversedTonnes(string approvalReference, string actor, DateTime at)
    {
        if (Status != GrainAllocationStatus.Reversed)
            return Result.Failure<decimal>($"Allocation {PortalAllocationId} is {Status}; only a reversed offset's held tonnes are released this way.");
        if (HeldQuantityMt <= 0)
            return Result.Failure<decimal>($"Allocation {PortalAllocationId} holds no tonnes; they were already released.");
        var mt = HeldQuantityMt;
        HeldQuantityMt = 0;
        HeldAmount = 0;
        Log("ReversedTonnesReleased", $"{mt:N3} MT held", "0 MT held", actor, at, $"Released for reallocation under approval {approvalReference}.");
        Touch(at);
        return Result.Success(mt);
    }

    // ── Messages ─────────────────────────────────────────────────────────────────────────────────

    public GrainAllocationMessage? MessageFor(int revision) => _messages.FirstOrDefault(m => m.Revision == revision);

    public Result<GrainAllocationMessage> AddMessage(int revision, GmpSettlementRoute route, string payloadHash, string payloadJson, DateTime at)
    {
        if (revision < 1) return Result.Failure<GrainAllocationMessage>("The revision starts at 1.");
        if (MessageFor(revision) is not null) return Result.Failure<GrainAllocationMessage>($"Revision {revision} was already received.");
        if (revision <= LatestRevision)
            return Result.Failure<GrainAllocationMessage>($"Revision {revision} is older than revision {LatestRevision}, already received.");
        var m = new GrainAllocationMessage(Id, revision, route, payloadHash, payloadJson, at);
        _messages.Add(m);
        LatestRevision = revision;
        Touch(at);
        return Result.Success(m);
    }

    // ── Transitions ──────────────────────────────────────────────────────────────────────────────

    public void Refuse(GrainRefusalCode code, string reason, string actor, DateTime at)
    {
        var from = Status;
        Status = GrainAllocationStatus.Refused;
        RefusalCode = code;
        HoldReason = GrainHoldReason.None;
        StatusReason = Cut(reason);
        AppliedQuantityMt = 0;
        HeldQuantityMt = 0;
        AppliedAmount = 0;
        HeldAmount = 0;
        Log("Refused", from.ToString(), code.ToString(), actor, at, reason);
    }

    /// <summary>Held: the tonnes are claimed (as held) and nothing is reserved against the loan. A quantity conflict
    /// claims nothing: what the batch holds is itself in doubt.</summary>
    public void Hold(GrainHoldReason reason, string text, string actor, DateTime at, bool claimTonnes = true)
    {
        var from = Status;
        Status = GrainAllocationStatus.Held;
        HoldReason = reason;
        RefusalCode = GrainRefusalCode.None;
        StatusReason = Cut(text);
        AppliedQuantityMt = 0;
        HeldQuantityMt = claimTonnes ? RequestedQuantityMt : 0;
        AppliedAmount = 0;
        HeldAmount = claimTonnes ? NetValue : 0;
        ReservationId = null;
        Log("Held", from.ToString(), reason.ToString(), actor, at, text);
    }

    /// <summary>The CRMS found a reason to hold an allocation it already reserved (D from the portal, a conflict).
    /// The reservation and the tonnes stay; nothing is sent while it is held.</summary>
    public void HoldInPlace(GrainHoldReason reason, string text, string actor, DateTime at)
    {
        HoldReason = reason;
        StatusReason = Cut(text);
        Log("Hold", Status.ToString(), reason.ToString(), actor, at, text);
        Touch(at);
    }

    public void ClearHoldInPlace(string actor, DateTime at)
    {
        if (HoldReason == GrainHoldReason.None) return;
        Log("HoldCleared", HoldReason.ToString(), null, actor, at, null);
        HoldReason = GrainHoldReason.None;
        StatusReason = null;
        Touch(at);
    }

    /// <summary>The cap check: what the loan owed, what others had reserved, and the most it could take.</summary>
    public void RecordCap(string basis, decimal outstanding, decimal reservedBefore, DateTime at)
    {
        CapBasis = basis;
        OutstandingAtCheck = outstanding;
        ReservedBeforeAtCheck = reservedBefore;
        MaximumAmountAtCheck = Math.Max(0, outstanding - reservedBefore);
        CapCheckedAt = at;
    }

    /// <summary>
    /// Reserved: <paramref name="appliedMt"/> tonnes worth <paramref name="appliedAmount"/> go to the loan; the rest of
    /// the allocation is held (M2: cut the tonnes, hold the rest).
    /// </summary>
    public Result Reserve(Guid reservationId, decimal appliedMt, decimal appliedAmount, string actor, DateTime at)
    {
        if (appliedMt <= 0 || appliedAmount <= 0) return Result.Failure("A reservation is for more than nothing.");
        if (appliedMt > RequestedQuantityMt || appliedAmount > NetValue)
            return Result.Failure("A reservation can never be for more than the allocation.");
        var from = Status;
        ReservationId = reservationId;
        AppliedQuantityMt = appliedMt;
        AppliedAmount = appliedAmount;
        HeldQuantityMt = RequestedQuantityMt - appliedMt;
        HeldAmount = NetValue - appliedAmount;
        Status = GrainAllocationStatus.Reserved;
        HoldReason = GrainHoldReason.None;
        RefusalCode = GrainRefusalCode.None;
        StatusReason = HeldQuantityMt > 0
            ? $"Cut to {appliedMt:N3} MT ({appliedAmount:N2}), what the loan can take; {HeldQuantityMt:N3} MT ({HeldAmount:N2}) is held."
            : null;
        Log("Reserved", from.ToString(), $"{appliedMt:N3} MT / {appliedAmount:N2}", actor, at, StatusReason);
        return Result.Success();
    }

    /// <summary>The part above what the loan could take was recorded as an excess-value case (held by policy, M2).</summary>
    public void RecordExcess(Guid caseId, string caseReference)
    {
        if (ExcessCaseId is not null) return;
        ExcessCaseId = caseId;
        ExcessCaseReference = caseReference;
    }

    /// <summary>
    /// Links the CRMS's own e-WR verification and commodity valuation (CRMS-LR-008) with their fingerprints. Set once per
    /// link: a different verification or valuation later is a change the pre-posting recheck (LR-009) refuses, never a
    /// silent swap.
    /// </summary>
    public Result LinkEvidence(Guid? verificationId, string? verificationFingerprint, Guid? valuationId, string? valuationFingerprint,
        string actor, DateTime at)
    {
        if (verificationId is { } v && WarehouseReceiptVerificationId is { } hadV && hadV != v)
            return Result.Failure($"Allocation {PortalAllocationId} already rests on verification {hadV}.");
        if (valuationId is { } l && CommodityValuationId is { } hadL && hadL != l)
            return Result.Failure($"Allocation {PortalAllocationId} already rests on valuation {hadL}.");
        if (verificationId is not null)
        {
            WarehouseReceiptVerificationId = verificationId;
            WarehouseReceiptVerificationFingerprint = verificationFingerprint?.Trim();
        }
        if (valuationId is not null)
        {
            CommodityValuationId = valuationId;
            CommodityValuationFingerprint = valuationFingerprint?.Trim();
        }
        Log("EvidenceLinked", null, $"{verificationId} / {valuationId}", actor, at, null);
        Touch(at);
        return Result.Success();
    }

    /// <summary>An ordinary sale (route A): recorded so the tonnes can never also repay a loan.</summary>
    public void RecordSale(string actor, DateTime at)
    {
        var from = Status;
        Status = SettlementStatus == "CONFIRMED" ? GrainAllocationStatus.CashSettled : GrainAllocationStatus.Recorded;
        HoldReason = GrainHoldReason.None;
        RefusalCode = GrainRefusalCode.None;
        StatusReason = null;
        AppliedQuantityMt = RequestedQuantityMt;
        HeldQuantityMt = 0;
        AppliedAmount = 0;
        HeldAmount = 0;
        Log("SaleRecorded", from.ToString(), Status.ToString(), actor, at, SettlementReference);
    }

    public void ConfirmSale(string? settlementReference, string actor, DateTime at)
    {
        if (Status != GrainAllocationStatus.Recorded) return;
        SettlementStatus = "CONFIRMED";
        SettlementReference = settlementReference ?? SettlementReference;
        Status = GrainAllocationStatus.CashSettled;
        Log("SaleConfirmed", GrainAllocationStatus.Recorded.ToString(), Status.ToString(), actor, at, settlementReference);
        Touch(at);
    }

    public void AwaitApproval(Guid approvalRequestId, string approvalReference, string actor, DateTime at)
    {
        var from = Status;
        ApprovalRequestId = approvalRequestId;
        ApprovalReference = approvalReference;
        Status = GrainAllocationStatus.AwaitingApproval;
        Log("SentForApproval", from.ToString(), approvalReference, actor, at, null);
        Touch(at);
    }

    public void Approved(string actor, DateTime at) => Move(GrainAllocationStatus.Approved, "Approved", actor, at, ApprovalReference);

    public void ApprovalRefused(string reason, string actor, DateTime at)
    {
        var from = Status;
        Status = GrainAllocationStatus.Refused;
        RefusalCode = GrainRefusalCode.CrmsApprovalRejected;
        StatusReason = Cut(reason);
        // The tonnes stay claimed, as held: only the portal's own cancellation gives them back.
        HeldQuantityMt += AppliedQuantityMt;
        HeldAmount += AppliedAmount;
        AppliedQuantityMt = 0;
        AppliedAmount = 0;
        Log("ApprovalRefused", from.ToString(), Status.ToString(), actor, at, reason);
        Touch(at);
    }

    public void Posting(Guid instructionId, string instructionReference, string actor, DateTime at)
    {
        PostingInstructionId = instructionId;
        PostingReference = instructionReference;
        Move(GrainAllocationStatus.Posting, "PostingRaised", actor, at, instructionReference);
    }

    public void PostingUnknown(string reason, string actor, DateTime at)
    {
        StatusReason = Cut(reason);
        Move(GrainAllocationStatus.PostingUnknown, "PostingUnknown", actor, at, reason);
    }

    public void Posted(string cbsReference, decimal confirmedAmount, string actor, DateTime at)
    {
        CbsTransactionReference = cbsReference;
        ConfirmedAmount = confirmedAmount;
        ConfirmedAt ??= at;
        StatusReason = null;
        Move(GrainAllocationStatus.Posted, "Posted", actor, at, $"core banking {cbsReference} for {confirmedAmount:N2}");
    }

    public void Reconciled(string actor, DateTime at)
    {
        ReconciledAt ??= at;
        Move(GrainAllocationStatus.Reconciled, "Reconciled", actor, at, CbsTransactionReference);
    }

    public void PostingRejected(string reason, string actor, DateTime at)
    {
        var from = Status;
        Status = GrainAllocationStatus.PostingRejected;
        RefusalCode = GrainRefusalCode.PostingRejected;
        StatusReason = Cut(reason);
        // GR-L7: a refused posting never gives the grain back on its own. The money room on the loan is freed by
        // the caller (nothing was applied); the tonnes stay claimed, held, until the portal cancels.
        HeldQuantityMt += AppliedQuantityMt;
        HeldAmount += AppliedAmount;
        AppliedQuantityMt = 0;
        AppliedAmount = 0;
        Log("PostingRejected", from.ToString(), Status.ToString(), actor, at, reason);
        Touch(at);
    }

    /// <summary>The portal cancelled it before anything reached core banking: the caller releases its tonnes and reservation.</summary>
    public Result Cancel(string reason, string actor, DateTime at)
    {
        if (!IsCancellable) return Result.Failure($"Allocation {PortalAllocationId} is {Status}; a posted offset is reversed, not cancelled.");
        var from = Status;
        Status = GrainAllocationStatus.Cancelled;
        StatusReason = Cut(reason);
        AppliedQuantityMt = 0;
        HeldQuantityMt = 0;
        AppliedAmount = 0;
        HeldAmount = 0;
        Log("Cancelled", from.ToString(), Status.ToString(), actor, at, reason);
        Touch(at);
        return Result.Success();
    }

    public void RequestReversal(string reason, string actor, DateTime at)
    {
        if (Status is GrainAllocationStatus.ReversalRequested or GrainAllocationStatus.Reversed) return;
        StatusReason = Cut(reason);
        Move(GrainAllocationStatus.ReversalRequested, "ReversalRequested", actor, at, reason);
    }

    public void ReversalRaised(Guid approvalRequestId, string actor, DateTime at)
    {
        ReversalApprovalRequestId = approvalRequestId;
        Log("ReversalApprovalRaised", null, approvalRequestId.ToString(), actor, at, null);
        Touch(at);
    }

    public void ReversalPosting(Guid instructionId, string actor, DateTime at)
    {
        ReversalInstructionId = instructionId;
        Log("ReversalPostingRaised", null, instructionId.ToString(), actor, at, null);
        Touch(at);
    }

    /// <summary>Core banking reversed the offset. The tonnes go to held, never back to unallocated on their own (LR-014 X2).</summary>
    public void Reversed(string actor, DateTime at)
    {
        var from = Status;
        Status = GrainAllocationStatus.Reversed;
        HeldQuantityMt += AppliedQuantityMt;
        HeldAmount += AppliedAmount;
        AppliedQuantityMt = 0;
        AppliedAmount = 0;
        Log("Reversed", from.ToString(), Status.ToString(), actor, at, CbsTransactionReference);
        Touch(at);
    }

    /// <summary>Why it has not moved on yet. Recorded once per new reason, so a worker that finds the same reason on
    /// every pass writes no history and does not reset how long it has waited.</summary>
    public void Waiting(string actor, DateTime at, string reason)
    {
        var text = Cut(reason);
        if (StatusReason == text) return;
        StatusReason = text;
        _audit.Add(new GrainAllocationAudit(Id, _audit.Count + 1, "Waiting", null, null, actor, at, CorrelationId, text));
        Version++;
    }

    public void Note(string action, string actor, DateTime at, string? note)
    {
        Log(action, null, null, actor, at, note);
        Touch(at);
    }

    private void Move(GrainAllocationStatus to, string action, string actor, DateTime at, string? note)
    {
        if (Status == to) return;
        var from = Status;
        Status = to;
        Log(action, from.ToString(), to.ToString(), actor, at, note);
        Touch(at);
    }

    private void Log(string action, string? oldValue, string? newValue, string actor, DateTime at, string? note)
    {
        _audit.Add(new GrainAllocationAudit(Id, _audit.Count + 1, action, oldValue, newValue, actor, at, CorrelationId, note is null ? null : Cut(note)));
        LastChangedAt = at;
    }

    private void Touch(DateTime at)
    {
        LastChangedAt = at;
        Version++;
    }

    private static string Cut(string s) => s.Length > 1000 ? s[..1000] : s;
}

/// <summary>
/// One message the portal sent for an allocation, kept as received, with the answer the CRMS gave. Unique per
/// allocation and revision: the same revision again gets the same answer (GMP-014, GMP-023); the same revision with
/// different content is refused. Never changed after it is written.
/// </summary>
public class GrainAllocationMessage
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid GrainAllocationId { get; private set; }
    public int Revision { get; private set; }
    public GmpSettlementRoute Route { get; private set; }
    public string PayloadHash { get; private set; } = string.Empty;
    public string PayloadJson { get; private set; } = string.Empty;
    public DateTime ReceivedAt { get; private set; }
    public string? AnswerJson { get; private set; }

    private GrainAllocationMessage() { }

    internal GrainAllocationMessage(Guid allocationId, int revision, GmpSettlementRoute route, string payloadHash, string payloadJson, DateTime at)
    {
        GrainAllocationId = allocationId;
        Revision = revision;
        Route = route;
        PayloadHash = payloadHash;
        PayloadJson = payloadJson.Length > 16000 ? payloadJson[..16000] : payloadJson;
        ReceivedAt = at;
    }

    /// <summary>The answer is written once, in the same save as the message.</summary>
    public void Answer(string answerJson) => AnswerJson ??= answerJson.Length > 8000 ? answerJson[..8000] : answerJson;
}

/// <summary>One change to an allocation: who, when, from what to what. Append-only.</summary>
public class GrainAllocationAudit
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid GrainAllocationId { get; private set; }
    public int Sequence { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string? OldValue { get; private set; }
    public string? NewValue { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public DateTime At { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public string? Note { get; private set; }

    private GrainAllocationAudit() { }

    internal GrainAllocationAudit(Guid allocationId, int sequence, string action, string? oldValue, string? newValue, string actor, DateTime at,
        string correlationId, string? note)
    {
        GrainAllocationId = allocationId;
        Sequence = sequence;
        Action = action;
        OldValue = oldValue;
        NewValue = newValue;
        Actor = actor;
        At = at;
        CorrelationId = correlationId;
        Note = note;
    }
}
