using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class CreditFacilityRepository : ICreditFacilityRepository
{
    private readonly CRMSDbContext _context;

    public CreditFacilityRepository(CRMSDbContext context)
    {
        _context = context;
    }

    private IQueryable<CreditFacility> WithAttempts() =>
        _context.CreditFacilities.Include(f => f.Attempts).Include(f => f.Drawdowns).AsSplitQuery();

    public Task<CreditFacility?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => WithAttempts().FirstOrDefaultAsync(f => f.Id == id, ct);

    public Task<CreditFacility?> GetBySourceAsync(FacilityTrack track, Guid sourceId, int cycle, CancellationToken ct = default)
        => WithAttempts().FirstOrDefaultAsync(f => f.Track == track && f.SourceId == sourceId && f.Cycle == cycle, ct);

    public Task<CreditFacility?> GetByReferenceAsync(string facilityReference, CancellationToken ct = default)
        => WithAttempts().FirstOrDefaultAsync(f => f.FacilityReference == facilityReference, ct);

    public async Task<IReadOnlyList<Guid>> GetIdsWaitingOnCoreBankingApprovalAsync(CancellationToken ct = default)
        => await _context.CreditFacilities
            .Where(f => f.Status == CreditFacilityStatus.BookingPending
                        || f.Drawdowns.Any(d => d.Status == FacilityDrawdownStatus.AwaitingCoreBankingApproval
                                               || d.Status == FacilityDrawdownStatus.PendingReconciliation))
            .OrderBy(f => f.CreatedAt).Select(f => f.Id).ToListAsync(ct);

    public Task<CreditFacility?> GetByCbsLoanIdAsync(long cbsLoanId, CancellationToken ct = default)
        => WithAttempts().FirstOrDefaultAsync(f => f.CbsLoanId == cbsLoanId, ct);

    public async Task<IReadOnlyList<CreditFacility>> GetAllBySourceAsync(FacilityTrack track, Guid sourceId, CancellationToken ct = default)
        => await WithAttempts()
            .Where(f => f.Track == track && f.SourceId == sourceId)
            .OrderByDescending(f => f.Cycle)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CreditFacility>> GetAllBySourceReferenceAsync(FacilityTrack track, string sourceReference, CancellationToken ct = default)
        => await WithAttempts()
            .Where(f => f.Track == track && f.SourceReference == sourceReference)
            .OrderByDescending(f => f.Cycle)
            .ToListAsync(ct);

    public Task<int> CountBookedOnAsync(FacilityTrack track, DateOnly bankDay, CancellationToken ct = default)
        => _context.CreditFacilities.CountAsync(f => f.Track == track && f.BookingDate == bankDay && f.CbsLoanId != null, ct);

    public async Task AddAsync(CreditFacility facility, CancellationToken ct = default)
        => await _context.CreditFacilities.AddAsync(facility, ct);

    public void Forget(CreditFacility facility)
    {
        foreach (var drawdown in facility.Drawdowns)
            _context.Entry(drawdown).State = EntityState.Detached;
        foreach (var attempt in facility.Attempts)
            _context.Entry(attempt).State = EntityState.Detached;
        _context.Entry(facility).State = EntityState.Detached;
    }
}
