using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

/// <summary>Warehouse receipts, prices, allocations, pledges and notices (CRMS-LR-008). Collections load with split queries.</summary>
public class CommodityRepository : ICommodityRepository
{
    private readonly CRMSDbContext _context;

    public CommodityRepository(CRMSDbContext context) => _context = context;

    private IQueryable<WarehouseReceiptVerification> Receipts => _context.WarehouseReceiptVerifications.Include(r => r.History).AsSplitQuery();

    public Task<WarehouseReceiptVerification?> GetReceiptAsync(Guid id, CancellationToken ct = default) =>
        Receipts.FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<WarehouseReceiptVerification?> GetReceiptByKeyAsync(string receiptKey, CancellationToken ct = default) =>
        Receipts.FirstOrDefaultAsync(r => r.ReceiptKey == receiptKey, ct);

    public async Task<IReadOnlyList<WarehouseReceiptVerification>> GetReceiptsAsync(string? ownerPartyId, ReceiptVerificationStatus? status, int take,
        CancellationToken ct = default)
    {
        var q = _context.WarehouseReceiptVerifications.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(ownerPartyId)) q = q.Where(r => r.OwnerPartyId == ownerPartyId.Trim());
        if (status is { } s) q = q.Where(r => r.Status == s);
        return await q.OrderByDescending(r => r.RegisteredAt).Take(take).ToListAsync(ct);
    }

    public async Task AddReceiptAsync(WarehouseReceiptVerification receipt, CancellationToken ct = default) =>
        await _context.WarehouseReceiptVerifications.AddAsync(receipt, ct);

    public Task<CommodityPriceVersion?> GetPriceAsync(Guid id, CancellationToken ct = default) =>
        _context.CommodityPriceVersions.FirstOrDefaultAsync(p => p.Id == id, ct);

    public async Task<IReadOnlyList<CommodityPriceVersion>> GetPriceLineAsync(string programme, string commodity, string grade, CommodityRoute route,
        CancellationToken ct = default) =>
        await _context.CommodityPriceVersions
            .Where(p => p.Programme == programme && p.Commodity == commodity && p.Grade == grade && p.Route == route)
            .OrderBy(p => p.Version).ToListAsync(ct);

    public async Task<IReadOnlyList<CommodityPriceVersion>> GetPricesAsync(string? programme, string? commodity, CancellationToken ct = default)
    {
        var q = _context.CommodityPriceVersions.AsNoTracking();
        if (programme is not null) q = q.Where(p => p.Programme == programme);
        if (commodity is not null) q = q.Where(p => p.Commodity == commodity);
        return await q.OrderBy(p => p.Commodity).ThenBy(p => p.Grade).ThenBy(p => p.Route).ThenByDescending(p => p.Version).ToListAsync(ct);
    }

    public Task<bool> AnyApprovedPriceForGradeAsync(string programme, string commodity, string grade, CancellationToken ct = default) =>
        _context.CommodityPriceVersions.AnyAsync(p => p.Programme == programme && p.Commodity == commodity && p.Grade == grade
                                                      && (p.Status == CommodityPriceStatus.Active || p.Status == CommodityPriceStatus.Superseded), ct);

    public async Task AddPriceAsync(CommodityPriceVersion price, CancellationToken ct = default) =>
        await _context.CommodityPriceVersions.AddAsync(price, ct);

    private IQueryable<CommodityAllocation> Allocations => _context.CommodityAllocations.Include(a => a.Lines).AsSplitQuery();

    public Task<CommodityAllocation?> GetAllocationAsync(Guid id, CancellationToken ct = default) =>
        Allocations.FirstOrDefaultAsync(a => a.Id == id, ct);

    public Task<CommodityAllocation?> GetAllocationByExternalIdAsync(string externalAllocationId, CancellationToken ct = default) =>
        Allocations.FirstOrDefaultAsync(a => a.ExternalAllocationId == externalAllocationId, ct);

    public async Task<IReadOnlyList<CommodityAllocation>> GetAllocationsForReceiptAsync(Guid receiptId, CancellationToken ct = default) =>
        await Allocations.Where(a => a.ReceiptId == receiptId).ToListAsync(ct);

    public async Task<IReadOnlyList<CommodityAllocation>> GetOpenOffsetAllocationsAsync(Guid facilityId, CancellationToken ct = default) =>
        await _context.CommodityAllocations
            .Where(a => a.FacilityId == facilityId && a.Route == CommodityRoute.LoanOffset
                        && (a.Status == CommodityAllocationStatus.PendingApproval || a.Status == CommodityAllocationStatus.Approved
                            || a.Status == CommodityAllocationStatus.ReleasePending))
            .ToListAsync(ct);

    public async Task AddAllocationAsync(CommodityAllocation allocation, CancellationToken ct = default) =>
        await _context.CommodityAllocations.AddAsync(allocation, ct);

    public Task<WarehouseReceiptPledge?> GetPledgeAsync(Guid id, CancellationToken ct = default) =>
        _context.WarehouseReceiptPledges.FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<WarehouseReceiptPledge?> GetLivePledgeAsync(string receiptKey, CancellationToken ct = default) =>
        _context.WarehouseReceiptPledges.FirstOrDefaultAsync(p => p.LiveReceiptKey == receiptKey, ct);

    public async Task<IReadOnlyList<WarehouseReceiptPledge>> GetPledgesForReceiptAsync(Guid receiptId, CancellationToken ct = default) =>
        await _context.WarehouseReceiptPledges.Where(p => p.ReceiptId == receiptId).ToListAsync(ct);

    public async Task<IReadOnlyList<WarehouseReceiptPledge>> GetPledgesForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await _context.WarehouseReceiptPledges.Where(p => p.FacilityId == facilityId).ToListAsync(ct);

    public async Task AddPledgeAsync(WarehouseReceiptPledge pledge, CancellationToken ct = default) =>
        await _context.WarehouseReceiptPledges.AddAsync(pledge, ct);

    public Task<ReceiptStatusNotice?> GetNoticeAsync(string source, string eventId, CancellationToken ct = default) =>
        _context.ReceiptStatusNotices.FirstOrDefaultAsync(n => n.Source == source && n.EventId == eventId, ct);

    public async Task<IReadOnlyList<ReceiptStatusNotice>> GetNoticesAsync(string receiptKey, CancellationToken ct = default) =>
        await _context.ReceiptStatusNotices.Where(n => n.ReceiptKey == receiptKey).ToListAsync(ct);

    public async Task AddNoticeAsync(ReceiptStatusNotice notice, CancellationToken ct = default) =>
        await _context.ReceiptStatusNotices.AddAsync(notice, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique index (receipt key, live pledge, portal allocation id, notice id) or the receipt's revision lost
            // a race. The loser writes nothing.
            _context.ChangeTracker.Clear();
            return false;
        }
    }
}
