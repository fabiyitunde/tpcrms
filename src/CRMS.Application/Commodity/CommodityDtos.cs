using CRMS.Domain.Aggregates.Commodity;

namespace CRMS.Application.Commodity;

/// <summary>A warehouse receipt as the CRMS verified it. Quantities are tonnes; each figure is kept apart (ACC-REC).</summary>
public record WarehouseReceiptDto(
    Guid Id, string ReceiptKey, string ExchangeCode, string ReceiptNumber, string Programme, string? GmpBatchReference,
    string OwnerPartyId, string OwnerName, string Commodity, string DeclaredGrade, string? Grade, string? ExpectedWarehouseCode,
    string? WarehouseCode, decimal DeclaredTonnes, decimal? DeliveredTonnes, decimal? AcceptedTonnes, decimal? RejectedTonnes,
    decimal AllocatedTonnes, decimal AvailableTonnes, DateOnly? IssueDate, DateOnly? ExpiryDate, string RegistryStatus,
    string OwnershipStatus, string EncumbranceStatus, string Status, string Source, string? HoldReason, DateTime? VerifiedAt,
    string? VerificationReference, string? EvidenceSha256, string? EvidenceReference, int EvidenceVersion, string CorrelationId,
    string PendingAction, string? PendingBy, DateTime? PendingAt, string? PendingReason, int Revision)
{
    public static WarehouseReceiptDto From(WarehouseReceiptVerification r) => new(
        r.Id, r.ReceiptKey, r.ExchangeCode, r.ReceiptNumber, r.Programme, r.GmpBatchReference, r.OwnerPartyId, r.OwnerName, r.Commodity,
        r.DeclaredGrade, r.Grade, r.ExpectedWarehouseCode, r.WarehouseCode, r.DeclaredTonnes, r.DeliveredTonnes, r.AcceptedTonnes,
        r.RejectedTonnes, r.AllocatedTonnes, r.AvailableTonnes, r.IssueDate, r.ExpiryDate, r.RegistryStatus.ToString(),
        r.OwnershipStatus.ToString(), r.EncumbranceStatus.ToString(), r.Status.ToString(), r.Source.ToString(), r.HoldReason, r.VerifiedAt,
        r.VerificationReference, r.EvidenceSha256, r.EvidenceReference, r.EvidenceVersion, r.CorrelationId, r.PendingAction.ToString(),
        r.PendingByName, r.PendingAt, r.PendingReason, r.Revision);
}

public record ReceiptHistoryLineDto(int Sequence, string Action, string? FromStatus, string ToStatus, string Actor, string? Detail,
    decimal? AcceptedTonnes, decimal AllocatedTonnes, string? EvidenceSha256, int EvidenceVersion, DateTime OccurredAt);

public record CommodityPriceDto(
    Guid Id, string Programme, string Commodity, string Grade, string Route, int Version, string Currency, string Unit, decimal PricePerTonne,
    string PriceSource, string? SourceReference, DateOnly PriceDate, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Status,
    string? Reason, string MakerName, DateTime ProposedAt, string? CheckerName, DateTime? DecidedAt, string? RejectionReason,
    int? SupersededByVersion, int Revision)
{
    public static CommodityPriceDto From(CommodityPriceVersion p) => new(
        p.Id, p.Programme, p.Commodity, p.Grade, p.Route.ToString(), p.Version, p.Currency, p.Unit, p.PricePerTonne, p.PriceSource,
        p.SourceReference, p.PriceDate, p.EffectiveFrom, p.EffectiveTo, p.Status.ToString(), p.Reason, p.MakerName, p.ProposedAt,
        p.CheckerName, p.DecidedAt, p.RejectionReason, p.SupersededByVersion, p.Revision);
}

public record CommodityValuationLineDto(string Kind, string Code, string Description, decimal Amount);

/// <summary>A route allocation with its valuation as fixed when it was raised.</summary>
public record CommodityAllocationDto(
    Guid Id, Guid ReceiptId, string ReceiptKey, string Route, string? ExternalAllocationId, Guid? FacilityId, string? FacilityReference,
    decimal Tonnes, string Commodity, string Grade, Guid PriceVersionId, int PriceVersion, decimal PricePerTonne, DateOnly PriceDate,
    string PriceSource, string Currency, decimal GrossValue, decimal AdjustmentsTotal, decimal DeductionsTotal, decimal NetValue,
    IReadOnlyList<CommodityValuationLineDto> Lines, DateTime ValuedAt, decimal? OutstandingAtCheck, DateTime? OutstandingCheckedAt,
    string Status, string MakerName, DateTime RaisedAt, string? CheckerName, DateTime? DecidedAt, string? DecisionNote,
    string? ReleaseRequestedBy, string? ReleaseReason, DateTime? ReleasedAt, string? SettlementReference, DateTime? SettledAt,
    string CorrelationId, int Revision)
{
    public static CommodityAllocationDto From(CommodityAllocation a) => new(
        a.Id, a.ReceiptId, a.ReceiptKey, a.Route.ToString(), a.ExternalAllocationId, a.FacilityId, a.FacilityReference, a.Tonnes, a.Commodity,
        a.Grade, a.PriceVersionId, a.PriceVersion, a.PricePerTonne, a.PriceDate, a.PriceSource, a.Currency, a.GrossValue, a.AdjustmentsTotal,
        a.DeductionsTotal, a.NetValue, a.Lines.Select(l => new CommodityValuationLineDto(l.Kind.ToString(), l.Code, l.Description, l.Amount)).ToList(),
        a.ValuedAt, a.OutstandingAtCheck, a.OutstandingCheckedAt, a.Status.ToString(), a.MakerName, a.RaisedAt, a.CheckerName, a.DecidedAt,
        a.DecisionNote, a.ReleaseRequestedBy, a.ReleaseReason, a.ReleasedAt, a.SettlementReference, a.SettledAt, a.CorrelationId, a.Revision);
}

/// <summary>A valuation worked out but not stored (Preview valuation): nothing is reserved or approved.</summary>
public record CommodityValuationPreviewDto(string ReceiptKey, string Route, decimal Tonnes, string Commodity, string Grade, Guid PriceVersionId,
    int PriceVersion, decimal PricePerTonne, DateOnly PriceDate, string Currency, decimal GrossValue, decimal AdjustmentsTotal,
    decimal DeductionsTotal, decimal NetValue, decimal AvailableTonnes);

public record ReceiptPledgeDto(Guid Id, Guid ReceiptId, string ReceiptKey, Guid FacilityId, string FacilityReference, decimal PledgedTonnes,
    string Status, string Reason, string MakerName, DateTime RequestedAt, string? CheckerName, DateTime? ApprovedAt, string? ReleaseRequestedBy,
    string? ReleaseReason, DateTime? ReleasedAt, string? DecisionNote, int Revision)
{
    public static ReceiptPledgeDto From(WarehouseReceiptPledge p) => new(p.Id, p.ReceiptId, p.ReceiptKey, p.FacilityId, p.FacilityReference,
        p.PledgedTonnes, p.Status.ToString(), p.Reason, p.MakerName, p.RequestedAt, p.CheckerName, p.ApprovedAt, p.ReleaseRequestedBy,
        p.ReleaseReason, p.ReleasedAt, p.DecisionNote, p.Revision);
}

public record ReceiptNoticeDto(string Source, string EventId, string ReceiptKey, long Sequence, DateTime OccurredAt, string? RegistryStatus,
    string? EncumbranceStatus, string Outcome, string? Detail, DateTime ReceivedAt);

/// <summary>The answer to a relayed status notice. <c>Duplicate</c> is true when the event id was seen before; nothing was applied again.</summary>
public record ReceiptNoticeResultDto(string Outcome, bool Duplicate, string? ReceiptStatus, string? Detail);

/// <summary>
/// Whether a receipt's grain may be allocated now (Retrieve settlement eligibility, Revalidate before settlement):
/// verified, verified recently enough, not pledged, and how much is still free.
/// </summary>
public record ReceiptEligibilityDto(string ReceiptKey, string Status, bool Verified, bool Fresh, DateTime? VerifiedAt, DateTime? FreshUntil,
    bool Pledged, decimal? AcceptedTonnes, decimal AllocatedTonnes, decimal AvailableTonnes, bool Eligible, IReadOnlyList<string> Reasons);

/// <summary>The quantity identity Qa = Qc + Ql + Qu, worked out from the allocations themselves (§8, QCONS).</summary>
public record ReceiptQuantityReconciliationDto(decimal Accepted, decimal OrdinarySale, decimal LoanOffset, decimal Unallocated,
    decimal RecordedAllocated, bool Reconciles);

/// <summary>Everything that happened to a receipt, in order (EWR-024, EWR-025).</summary>
public record ReceiptHistoryDto(WarehouseReceiptDto Receipt, IReadOnlyList<ReceiptHistoryLineDto> History,
    IReadOnlyList<CommodityAllocationDto> Allocations, IReadOnlyList<ReceiptPledgeDto> Pledges, IReadOnlyList<ReceiptNoticeDto> Notices,
    ReceiptQuantityReconciliationDto Quantities);
