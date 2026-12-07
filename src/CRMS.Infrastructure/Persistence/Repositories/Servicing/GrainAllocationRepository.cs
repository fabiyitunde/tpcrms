using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class GrainAllocationRepository : IGrainAllocationRepository
{
    private readonly CRMSDbContext _context;

    public GrainAllocationRepository(CRMSDbContext context) => _context = context;

    private IQueryable<GrainAllocation> WithChildren =>
        _context.GrainAllocations.Include(a => a.Messages).Include(a => a.AuditTrail).AsSplitQuery();

    public Task<GrainAllocation?> GetAsync(Guid id, CancellationToken ct = default) =>
        WithChildren.FirstOrDefaultAsync(a => a.Id == id, ct);

    public Task<GrainAllocation?> GetByPortalIdAsync(string portalAllocationId, CancellationToken ct = default)
    {
        var id = portalAllocationId.Trim();
        return WithChildren.FirstOrDefaultAsync(a => a.PortalAllocationId == id, ct);
    }

    public Task<GrainAllocation?> GetByReferenceAsync(string reference, CancellationToken ct = default)
    {
        var r = reference.Trim();
        return WithChildren.FirstOrDefaultAsync(a => a.Reference == r, ct);
    }

    public async Task<IReadOnlyList<GrainAllocation>> GetForBatchAsync(string batchReference, CancellationToken ct = default)
    {
        var b = batchReference.Trim().ToUpperInvariant();
        return await WithChildren.Where(a => a.BatchReference == b).OrderBy(a => a.ReceivedAt).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<GrainAllocation>> GetForKeyAsync(string economicQuantityKey, CancellationToken ct = default) =>
        await _context.GrainAllocations.Where(a => a.EconomicQuantityKey == economicQuantityKey).OrderBy(a => a.ReceivedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<GrainAllocation>> GetForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await _context.GrainAllocations.Where(a => a.FacilityId == facilityId).OrderBy(a => a.ReceivedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<GrainAllocation>> GetQueueAsync(IReadOnlyCollection<GrainAllocationStatus>? statuses, string? search, int take,
        CancellationToken ct = default)
    {
        var q = _context.GrainAllocations.AsNoTracking().AsQueryable();
        if (statuses is { Count: > 0 }) q = q.Where(a => statuses.Contains(a.Status));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            var upper = s.ToUpperInvariant();
            q = q.Where(a => a.PortalAllocationId == s || a.Reference == upper || a.BatchReference == upper || a.FacId == s
                             || a.CaseReference == s || a.WarehouseReceiptNumber == upper);
        }
        return await q.OrderByDescending(a => a.LastChangedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> GetIdsToWorkAsync(int take, CancellationToken ct = default) =>
        await _context.GrainAllocations.AsNoTracking()
            .Where(a => (a.Status == GrainAllocationStatus.Held
                         && (a.HoldReason == GrainHoldReason.DebitWindow || a.HoldReason == GrainHoldReason.BalanceUnavailable
                             || a.HoldReason == GrainHoldReason.LoanOnHold || a.HoldReason == GrainHoldReason.None))
                        || a.Status == GrainAllocationStatus.Reserved || a.Status == GrainAllocationStatus.Recorded
                        || a.Status == GrainAllocationStatus.AwaitingApproval || a.Status == GrainAllocationStatus.Approved
                        || a.Status == GrainAllocationStatus.Posting || a.Status == GrainAllocationStatus.PostingUnknown
                        || a.Status == GrainAllocationStatus.Posted || a.Status == GrainAllocationStatus.ReversalRequested)
            .OrderBy(a => a.LastChangedAt).Select(a => a.Id).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);

    public async Task AddAsync(GrainAllocation allocation, CancellationToken ct = default) =>
        await _context.GrainAllocations.AddAsync(allocation, ct);

    public Task<GrainQuantityLedger?> GetLedgerAsync(string economicQuantityKey, CancellationToken ct = default) =>
        _context.GrainQuantityLedgers.FirstOrDefaultAsync(l => l.EconomicQuantityKey == economicQuantityKey, ct);

    public Task<GrainQuantityLedger?> GetLedgerByBatchAsync(string batchReference, CancellationToken ct = default)
    {
        var b = batchReference.Trim().ToUpperInvariant();
        return _context.GrainQuantityLedgers.FirstOrDefaultAsync(l => l.BatchReference == b, ct);
    }

    public async Task AddLedgerAsync(GrainQuantityLedger ledger, CancellationToken ct = default) =>
        await _context.GrainQuantityLedgers.AddAsync(ledger, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique index or a concurrency token lost a race: the same allocation or revision landed first, or
            // another request claimed the same tonnes or the same room on the loan. The loser writes nothing.
            _context.ChangeTracker.Clear();
            return false;
        }
    }

    public void Clear() => _context.ChangeTracker.Clear();
}
