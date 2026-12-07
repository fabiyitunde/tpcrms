using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

/// <summary>Schedule versions and amendment requests (CRMS-LR-004). Collections load with AsSplitQuery.</summary>
public class ScheduleVersionRepository : IScheduleVersionRepository
{
    private readonly CRMSDbContext _context;

    public ScheduleVersionRepository(CRMSDbContext context) => _context = context;

    private IQueryable<ScheduleVersion> Versions => _context.ScheduleVersions.Include(v => v.Lines).AsSplitQuery();
    private IQueryable<ScheduleAmendmentRequest> Amendments => _context.ScheduleAmendmentRequests.Include(a => a.Steps).AsSplitQuery();

    public Task<ScheduleVersion?> GetActiveAsync(Guid facilityId, CancellationToken ct = default) =>
        Versions.FirstOrDefaultAsync(v => v.FacilityId == facilityId && v.Status == ScheduleVersionStatus.Active, ct);

    public Task<ScheduleVersion?> GetLatestAsync(Guid facilityId, CancellationToken ct = default) =>
        Versions.Where(v => v.FacilityId == facilityId).OrderByDescending(v => v.VersionNumber).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ScheduleVersion>> GetAllAsync(Guid facilityId, CancellationToken ct = default) =>
        await Versions.AsNoTracking().Where(v => v.FacilityId == facilityId).OrderBy(v => v.VersionNumber).ToListAsync(ct);

    public Task<ScheduleVersion?> GetByIdAsync(Guid versionId, CancellationToken ct = default) =>
        Versions.FirstOrDefaultAsync(v => v.Id == versionId, ct);

    public Task<ScheduleVersion?> FindByLinesFingerprintAsync(Guid facilityId, string linesFingerprint, CancellationToken ct = default) =>
        Versions.Where(v => v.FacilityId == facilityId && v.LinesFingerprint == linesFingerprint)
            .OrderByDescending(v => v.VersionNumber).FirstOrDefaultAsync(ct);

    public async Task<int> GetMaxVersionNumberAsync(Guid facilityId, CancellationToken ct = default)
    {
        // Versions added in this unit of work but not yet saved count too.
        var pending = _context.ChangeTracker.Entries<ScheduleVersion>()
            .Where(e => e.State == EntityState.Added && e.Entity.FacilityId == facilityId)
            .Select(e => e.Entity.VersionNumber).DefaultIfEmpty(0).Max();
        var saved = await _context.ScheduleVersions.Where(v => v.FacilityId == facilityId).MaxAsync(v => (int?)v.VersionNumber, ct) ?? 0;
        return Math.Max(pending, saved);
    }

    public async Task AddAsync(ScheduleVersion version, CancellationToken ct = default) =>
        await _context.ScheduleVersions.AddAsync(version, ct);

    public Task<ScheduleAmendmentRequest?> GetAmendmentAsync(Guid requestId, CancellationToken ct = default) =>
        Amendments.FirstOrDefaultAsync(a => a.Id == requestId, ct);

    public async Task<IReadOnlyList<ScheduleAmendmentRequest>> GetAmendmentsAsync(Guid facilityId, CancellationToken ct = default) =>
        await Amendments.Where(a => a.FacilityId == facilityId).OrderBy(a => a.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<ScheduleAmendmentRequest>> GetAmendmentsAwaitingReadBackAsync(Guid facilityId, CancellationToken ct = default) =>
        await Amendments.Where(a => a.FacilityId == facilityId
                                    && (a.Status == ScheduleAmendmentStatus.Approved || a.Status == ScheduleAmendmentStatus.CreatedInCoreBanking
                                        || a.Status == ScheduleAmendmentStatus.OutcomeUnknown))
            .ToListAsync(ct);

    public async Task AddAmendmentAsync(ScheduleAmendmentRequest request, CancellationToken ct = default) =>
        await _context.ScheduleAmendmentRequests.AddAsync(request, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (FinancialSwitchRepository.IsConflict(ex) || IsDuplicateKey(ex))
        {
            // Another writer got there first: a decision on the same request, or a second activation for the
            // same facility (the one-active index) or the same version number. The loser writes nothing.
            foreach (var entry in _context.ChangeTracker.Entries()
                         .Where(e => e.Entity is ScheduleVersion or ScheduleVersionLine or ScheduleAmendmentRequest or ScheduleAmendmentStep
                                     && e.State != EntityState.Unchanged)
                         .ToList())
                entry.State = EntityState.Detached;
            return false;
        }
    }

    private static bool IsDuplicateKey(DbUpdateException ex) =>
        ex.InnerException?.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase) == true;
}
