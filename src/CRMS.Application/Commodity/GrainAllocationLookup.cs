using CRMS.Domain.Aggregates.Commodity;

namespace CRMS.Application.Commodity;

/// <summary>
/// One GMP allocation as the CRMS holds it from the portal (GrainAllocation, CRMS-LR-007), seen from the e-WR side.
/// <see cref="Route"/> is null for a route that is neither an ordinary sale nor a debt offset (unclassified, on hold,
/// cancelled): such an allocation is never valued.
/// </summary>
public sealed record GrainAllocationView(Guid Id, string PortalAllocationId, CommodityRoute? Route, string FacId, string? ExchangeOperator,
    string? WarehouseReceiptNumber, string? Commodity, decimal QuantityMt, Guid? FacilityId);

/// <summary>
/// The LR-007 allocation register, read by the e-WR verification and valuation (CRMS-LR-008). The allocations, their
/// routes and the exclusivity register belong to LR-007; this side only reads them, so there is one allocation register.
/// The host wires it to the GrainAllocation repository; until then <see cref="Wired"/> is false and nothing is valued.
/// </summary>
public interface IGrainAllocationLookup
{
    bool Wired { get; }
    Task<GrainAllocationView?> FindAsync(Guid grainAllocationId, CancellationToken ct = default);
    /// <summary>Tonnes the LR-007 exclusivity register holds claimed (any route, held included) on the receipt.</summary>
    Task<decimal> ClaimedTonnesAsync(string exchangeOperator, string receiptNumber, CancellationToken ct = default);
}

/// <summary>Stands in until the LR-007 register is wired: knows no allocation and claims nothing.</summary>
public sealed class UnwiredGrainAllocationLookup : IGrainAllocationLookup
{
    public bool Wired => false;
    public Task<GrainAllocationView?> FindAsync(Guid grainAllocationId, CancellationToken ct = default) => Task.FromResult<GrainAllocationView?>(null);
    public Task<decimal> ClaimedTonnesAsync(string exchangeOperator, string receiptNumber, CancellationToken ct = default) => Task.FromResult(0m);
}
