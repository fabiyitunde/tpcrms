using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Domain.Interfaces;

/// <summary>The grain allocations the portal sent (CRMS-LR-007), the exclusivity register and the per-loan reservations.</summary>
public interface IGrainAllocationRepository
{
    Task<GrainAllocation?> GetAsync(Guid id, CancellationToken ct = default);
    Task<GrainAllocation?> GetByPortalIdAsync(string portalAllocationId, CancellationToken ct = default);
    Task<GrainAllocation?> GetByReferenceAsync(string reference, CancellationToken ct = default);
    Task<IReadOnlyList<GrainAllocation>> GetForBatchAsync(string batchReference, CancellationToken ct = default);
    Task<IReadOnlyList<GrainAllocation>> GetForKeyAsync(string economicQuantityKey, CancellationToken ct = default);
    Task<IReadOnlyList<GrainAllocation>> GetForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>The staff queue: newest first, without children.</summary>
    Task<IReadOnlyList<GrainAllocation>> GetQueueAsync(IReadOnlyCollection<GrainAllocationStatus>? statuses, string? search, int take,
        CancellationToken ct = default);
    /// <summary>Ids the worker follows: held for a window or an unreadable balance, awaiting approval, approved, posting,
    /// posted not yet reconciled, reversal requested.</summary>
    Task<IReadOnlyList<Guid>> GetIdsToWorkAsync(int take, CancellationToken ct = default);
    Task AddAsync(GrainAllocation allocation, CancellationToken ct = default);

    Task<GrainQuantityLedger?> GetLedgerAsync(string economicQuantityKey, CancellationToken ct = default);
    Task<GrainQuantityLedger?> GetLedgerByBatchAsync(string batchReference, CancellationToken ct = default);
    Task AddLedgerAsync(GrainQuantityLedger ledger, CancellationToken ct = default);

    Task<RepaymentReservation?> GetReservationAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<RepaymentReservation>> GetReservationsAsync(Guid facilityId, CancellationToken ct = default);
    Task AddReservationAsync(RepaymentReservation reservation, CancellationToken ct = default);
    /// <summary>The loan's reservation total row, created (in its own save) the first time it is asked for.</summary>
    Task<FacilityReservationLedger> GetOrCreateReservationLedgerAsync(Guid facilityId, CancellationToken ct = default);

    /// <summary>Saves; false when a unique index or a concurrency token lost a race (the tracker is then cleared).</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
    void Clear();
}
