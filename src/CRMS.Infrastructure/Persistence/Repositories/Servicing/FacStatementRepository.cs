using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class FacStatementRepository : IFacStatementRepository
{
    private readonly CRMSDbContext _db;

    public FacStatementRepository(CRMSDbContext db) => _db = db;

    public Task<FacStatement?> GetByReferenceAsync(string reference, CancellationToken ct = default) =>
        _db.FacStatements.FirstOrDefaultAsync(s => s.Reference == reference, ct);

    public Task<FacStatement?> FindByPortalRequestAsync(string portalRequestId, CancellationToken ct = default) =>
        _db.FacStatements.FirstOrDefaultAsync(s => s.PortalRequestId == portalRequestId, ct);

    public async Task<IReadOnlyList<FacStatement>> GetForFacilityAsync(Guid facilityId, int take, CancellationToken ct = default) =>
        await _db.FacStatements.Where(s => s.FacilityId == facilityId).OrderByDescending(s => s.GeneratedAt).Take(take).ToListAsync(ct);

    public async Task AddAsync(FacStatement statement, CancellationToken ct = default) => await _db.FacStatements.AddAsync(statement, ct);

    public async Task AddAccessAsync(FacDocumentAccess access, CancellationToken ct = default) => await _db.FacDocumentAccessLog.AddAsync(access, ct);

    public async Task<IReadOnlyList<FacDocumentAccess>> GetAccessForFacilityAsync(Guid facilityId, int take, CancellationToken ct = default) =>
        await _db.FacDocumentAccessLog.Where(a => a.FacilityId == facilityId).OrderByDescending(a => a.At).Take(take).ToListAsync(ct);

    public async Task<IReadOnlyList<CreditFacility>> GetFacilitiesOfBorrowerAsync(FacilityTrack track, string borrowerPartyId, CancellationToken ct = default)
    {
        var id = borrowerPartyId.Trim();
        return await _db.CreditFacilities.Include(f => f.Attempts).Include(f => f.Drawdowns).AsSplitQuery()
            .Where(f => f.Track == track && f.BorrowerPartyId == id)
            .ToListAsync(ct);
    }

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique index lost a race (the same portal request twice at once); the loser writes nothing.
            _db.ChangeTracker.Clear();
            return false;
        }
    }

    public void Forget(FacStatement statement)
    {
        var entry = _db.Entry(statement);
        if (entry.State != EntityState.Detached) entry.State = EntityState.Detached;
    }
}
