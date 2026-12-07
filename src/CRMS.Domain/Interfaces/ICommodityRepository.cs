using CRMS.Domain.Aggregates.Commodity;

namespace CRMS.Domain.Interfaces;

/// <summary>
/// Warehouse receipt verifications, commodity prices, valuations of LR-007 allocations, pledges and the
/// exchange notices (CRMS-LR-008). The database holds the duplicate guards: one record per receipt key, one live
/// pledge per receipt, one live valuation per LR-007 allocation, one notice per (source, event id); and each
/// receipt's revision is its concurrency token, so two valuations cannot both claim the same tonnes.
/// </summary>
public interface ICommodityRepository
{
    /// <summary>A receipt, tracked, with its history.</summary>
    Task<WarehouseReceiptVerification?> GetReceiptAsync(Guid id, CancellationToken ct = default);
    Task<WarehouseReceiptVerification?> GetReceiptByKeyAsync(string receiptKey, CancellationToken ct = default);
    Task<IReadOnlyList<WarehouseReceiptVerification>> GetReceiptsAsync(string? ownerPartyId, ReceiptVerificationStatus? status, int take,
        CancellationToken ct = default);
    Task AddReceiptAsync(WarehouseReceiptVerification receipt, CancellationToken ct = default);

    Task<CommodityPriceVersion?> GetPriceAsync(Guid id, CancellationToken ct = default);
    /// <summary>Every version of one price line (programme, commodity, grade, route), oldest first.</summary>
    Task<IReadOnlyList<CommodityPriceVersion>> GetPriceLineAsync(string programme, string commodity, string grade, CommodityRoute route,
        CancellationToken ct = default);
    Task<IReadOnlyList<CommodityPriceVersion>> GetPricesAsync(string? programme, string? commodity, CancellationToken ct = default);
    /// <summary>Whether any route has an approved price for the grade: a grade with one can be repriced (EWR-009).</summary>
    Task<bool> AnyApprovedPriceForGradeAsync(string programme, string commodity, string grade, CancellationToken ct = default);
    Task AddPriceAsync(CommodityPriceVersion price, CancellationToken ct = default);

    Task<CommodityValuation?> GetValuationAsync(Guid id, CancellationToken ct = default);
    /// <summary>The live valuation (pending, approved, release pending or settled) of an LR-007 allocation, if any.</summary>
    Task<CommodityValuation?> GetLiveValuationForAllocationAsync(Guid grainAllocationId, CancellationToken ct = default);
    /// <summary>The live valuation of the allocation the portal knows by this id, if any.</summary>
    Task<CommodityValuation?> GetLiveValuationByPortalAllocationIdAsync(string portalAllocationId, CancellationToken ct = default);
    Task<IReadOnlyList<CommodityValuation>> GetValuationsForReceiptAsync(Guid receiptId, CancellationToken ct = default);
    Task AddValuationAsync(CommodityValuation valuation, CancellationToken ct = default);

    Task<WarehouseReceiptPledge?> GetPledgeAsync(Guid id, CancellationToken ct = default);
    Task<WarehouseReceiptPledge?> GetLivePledgeAsync(string receiptKey, CancellationToken ct = default);
    Task<IReadOnlyList<WarehouseReceiptPledge>> GetPledgesForReceiptAsync(Guid receiptId, CancellationToken ct = default);
    Task<IReadOnlyList<WarehouseReceiptPledge>> GetPledgesForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    Task AddPledgeAsync(WarehouseReceiptPledge pledge, CancellationToken ct = default);

    Task<ReceiptStatusNotice?> GetNoticeAsync(string source, string eventId, CancellationToken ct = default);
    Task<IReadOnlyList<ReceiptStatusNotice>> GetNoticesAsync(string receiptKey, CancellationToken ct = default);
    Task AddNoticeAsync(ReceiptStatusNotice notice, CancellationToken ct = default);

    /// <summary>Saves. False when a unique index or a concurrency token lost a race; nothing is written.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
