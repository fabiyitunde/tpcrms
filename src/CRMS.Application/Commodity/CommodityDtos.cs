using CRMS.Domain.Aggregates.Commodity;

namespace CRMS.Application.Commodity;

/// <summary>A warehouse receipt as the CRMS verified it. Quantities are tonnes; each figure is kept apart (ACC-REC).</summary>
public record WarehouseReceiptDto(
    Guid Id, string ReceiptKey, string ExchangeCode, string ReceiptNumber, string Programme, string? GmpBatchReference,
    string OwnerPartyId, string OwnerName, string Commodity, string DeclaredGrade, string? Grade, string? ExpectedWarehouseCode,
    string? WarehouseCode, decimal DeclaredTonnes, decimal? DeliveredTonnes, decimal? AcceptedTonnes, decimal? RejectedTonnes,
    decimal ValuedTonnes, decimal AvailableTonnes, DateOnly? IssueDate, DateOnly? ExpiryDate, string RegistryStatus,
    string OwnershipStatus, string EncumbranceStatus, string Status, string Source, string? HoldReason, DateTime? VerifiedAt,
    string? VerificationReference, string? EvidenceSha256, string? EvidenceReference, int EvidenceVersion, string CorrelationId,
    string PendingAction, string? PendingBy, DateTime? PendingAt, string? PendingReason, int Revision,
    decimal? OffsetPricePerTonne = null, decimal? OffsetValueAtVerification = null, decimal? SalePricePerTonne = null,
    decimal? SaleValueAtVerification = null, DateTime? ValuationFixedAt = null, string? VerificationFingerprint = null)
{
    public static WarehouseReceiptDto From(WarehouseReceiptVerification r) => new(
        r.Id, r.ReceiptKey, r.ExchangeCode, r.ReceiptNumber, r.Programme, r.GmpBatchReference, r.OwnerPartyId, r.OwnerName, r.Commodity,
        r.DeclaredGrade, r.Grade, r.ExpectedWarehouseCode, r.WarehouseCode, r.DeclaredTonnes, r.DeliveredTonnes, r.AcceptedTonnes,
        r.RejectedTonnes, r.ValuedTonnes, r.AvailableTonnes, r.IssueDate, r.ExpiryDate, r.RegistryStatus.ToString(),
        r.OwnershipStatus.ToString(), r.EncumbranceStatus.ToString(), r.Status.ToString(), r.Source.ToString(), r.HoldReason, r.VerifiedAt,
        r.VerificationReference, r.EvidenceSha256, r.EvidenceReference, r.EvidenceVersion, r.CorrelationId, r.PendingAction.ToString(),
        r.PendingByName, r.PendingAt, r.PendingReason, r.Revision, r.OffsetPricePerTonne, r.OffsetValueAtVerification, r.SalePricePerTonne,
        r.SaleValueAtVerification, r.ValuationFixedAt, r.VerificationFingerprint);
}

public record ReceiptHistoryLineDto(int Sequence, string Action, string? FromStatus, string ToStatus, string Actor, string? Detail,
    decimal? AcceptedTonnes, decimal ValuedTonnes, string? EvidenceSha256, int EvidenceVersion, DateTime OccurredAt);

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

public record CommodityValuationItemDto(string Kind, string Code, string Description, decimal Amount);

/// <summary>The valuation of one LR-007 allocation, as fixed when it was raised.</summary>
public record CommodityValuationDto(
    Guid Id, Guid GrainAllocationId, string PortalAllocationId, Guid ReceiptId, string ReceiptKey, string Route, Guid? FacilityId,
    string? FacilityReference, decimal Tonnes, string Commodity, string Grade, Guid PriceVersionId, int PriceVersion, decimal PricePerTonne,
    DateOnly PriceDate, string PriceSource, string Currency, decimal GrossValue, decimal AdjustmentsTotal, decimal DeductionsTotal, decimal NetValue,
    IReadOnlyList<CommodityValuationItemDto> Items, DateTime ValuedAt, string? Fingerprint, string Status, string MakerName, DateTime RaisedAt,
    string? CheckerName, DateTime? DecidedAt, string? DecisionNote, string? ReleaseRequestedBy, string? ReleaseReason, DateTime? ReleasedAt,
    string? SettlementReference, DateTime? SettledAt, string CorrelationId, int Revision)
{
    public static CommodityValuationDto From(CommodityValuation a) => new(
        a.Id, a.GrainAllocationId, a.PortalAllocationId, a.ReceiptId, a.ReceiptKey, a.Route.ToString(), a.FacilityId, a.FacilityReference, a.Tonnes,
        a.Commodity, a.Grade, a.PriceVersionId, a.PriceVersion, a.PricePerTonne, a.PriceDate, a.PriceSource, a.Currency, a.GrossValue,
        a.AdjustmentsTotal, a.DeductionsTotal, a.NetValue,
        a.Items.Select(l => new CommodityValuationItemDto(l.Kind.ToString(), l.Code, l.Description, l.Amount)).ToList(), a.ValuedAt, a.Fingerprint,
        a.Status.ToString(), a.MakerName, a.RaisedAt, a.CheckerName, a.DecidedAt, a.DecisionNote, a.ReleaseRequestedBy, a.ReleaseReason,
        a.ReleasedAt, a.SettlementReference, a.SettledAt, a.CorrelationId, a.Revision);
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
    bool Pledged, decimal? AcceptedTonnes, decimal ValuedTonnes, decimal AvailableTonnes, bool Eligible, IReadOnlyList<string> Reasons);

/// <summary>The quantity identity Qa = Qc + Ql + Qu, worked out from the allocations themselves (§8, QCONS).</summary>
public record ReceiptQuantityReconciliationDto(decimal Accepted, decimal OrdinarySale, decimal LoanOffset, decimal Unallocated,
    decimal RecordedAllocated, bool Reconciles);

/// <summary>Everything that happened to a receipt, in order (EWR-024, EWR-025).</summary>
public record ReceiptHistoryDto(WarehouseReceiptDto Receipt, IReadOnlyList<ReceiptHistoryLineDto> History,
    IReadOnlyList<CommodityValuationDto> Valuations, IReadOnlyList<ReceiptPledgeDto> Pledges, IReadOnlyList<ReceiptNoticeDto> Notices,
    ReceiptQuantityReconciliationDto Quantities);
