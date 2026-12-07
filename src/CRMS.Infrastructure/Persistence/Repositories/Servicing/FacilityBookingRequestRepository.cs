using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class FacilityBookingRequestRepository : IFacilityBookingRequestRepository
{
    private readonly CRMSDbContext _context;

    public FacilityBookingRequestRepository(CRMSDbContext context) => _context = context;

    private IQueryable<FacilityBookingRequest> WithEvents() =>
        _context.FacilityBookingRequests.Include(r => r.Events).AsSplitQuery();

    public Task<FacilityBookingRequest?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        WithEvents().FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<FacilityBookingRequest?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default) =>
        WithEvents().FirstOrDefaultAsync(r => r.IdempotencyKey == key, ct);

    public Task<FacilityBookingRequest?> GetByApprovalRequestIdAsync(Guid approvalRequestId, CancellationToken ct = default) =>
        WithEvents().FirstOrDefaultAsync(r => r.ApprovalRequestId == approvalRequestId, ct);

    public Task<FacilityBookingRequest?> GetOpenForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        WithEvents().FirstOrDefaultAsync(r => r.OpenSlot == facilityId, ct);

    public async Task<IReadOnlyList<FacilityBookingRequest>> GetForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await WithEvents().Where(r => r.FacilityId == facilityId).OrderByDescending(r => r.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<FacilityBookingRequest>> ListAsync(
        IReadOnlyCollection<FacilityBookingRequestStatus> statuses, int take, CancellationToken ct = default) =>
        await _context.FacilityBookingRequests.AsNoTracking()
            .Where(r => statuses.Contains(r.Status))
            .OrderByDescending(r => r.RequestedAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task AddAsync(FacilityBookingRequest request, CancellationToken ct = default) =>
        await _context.FacilityBookingRequests.AddAsync(request, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException
            || ex.InnerException?.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase) == true)
        {
            foreach (var entry in _context.ChangeTracker.Entries()
                         .Where(e => e.Entity is FacilityBookingRequest or FacilityBookingRequestEvent or CreditFacility
                             or FacilityDrawdown or FacilityBookingAttempt && e.State != EntityState.Unchanged)
                         .ToList())
                entry.State = EntityState.Detached;
            return false;
        }
    }
}
