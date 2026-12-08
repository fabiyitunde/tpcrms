using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

/// <summary>Historical FAC onboarding (CRMS-LR-015). Collections load with split queries.</summary>
public class HistoricalOnboardingRepository : IHistoricalOnboardingRepository
{
    private readonly CRMSDbContext _context;

    public HistoricalOnboardingRepository(CRMSDbContext context) => _context = context;

    public Task<HistoricalFacilityOnboarding?> GetAsync(Guid id, CancellationToken ct = default) =>
        _context.HistoricalFacilityOnboardings.FirstOrDefaultAsync(o => o.Id == id, ct);

    public Task<HistoricalFacilityOnboarding?> GetByReferenceAsync(string reference, CancellationToken ct = default) =>
        _context.HistoricalFacilityOnboardings.FirstOrDefaultAsync(o => o.Reference == reference, ct);

    public Task<HistoricalFacilityOnboarding?> GetByCbsLoanIdAsync(long cbsLoanId, CancellationToken ct = default) =>
        _context.HistoricalFacilityOnboardings.FirstOrDefaultAsync(o => o.CbsLoanId == cbsLoanId, ct);

    public Task<HistoricalFacilityOnboarding?> GetByCaseAsync(Guid sourceId, int cycle, CancellationToken ct = default)
    {
        var key = $"{sourceId:N}:{cycle}";
        return _context.HistoricalFacilityOnboardings.FirstOrDefaultAsync(o => o.CaseKey == key, ct);
    }

    public async Task<IReadOnlyList<HistoricalFacilityOnboarding>> GetBySourceAsync(Guid sourceId, CancellationToken ct = default) =>
        await _context.HistoricalFacilityOnboardings.Where(o => o.SourceId == sourceId).OrderBy(o => o.DiscoveredAt).ToListAsync(ct);

    public async Task<IReadOnlyList<HistoricalFacilityOnboarding>> GetByFacAsync(string facId, string? season, string? programme, CancellationToken ct = default)
    {
        var q = _context.HistoricalFacilityOnboardings.Where(o => o.FacId == facId.Trim());
        if (!string.IsNullOrWhiteSpace(season)) q = q.Where(o => o.Season == season.Trim());
        if (!string.IsNullOrWhiteSpace(programme)) q = q.Where(o => o.Programme == programme.Trim());
        return await q.OrderBy(o => o.DiscoveredAt).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<HistoricalFacilityOnboarding>> ListAsync(HistoricalOnboardingStatus? status, int take, CancellationToken ct = default)
    {
        var q = _context.HistoricalFacilityOnboardings.AsNoTracking();
        if (status is { } s) q = q.Where(o => o.Status == s);
        return await q.OrderByDescending(o => o.UpdatedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
    }

    public async Task AddAsync(HistoricalFacilityOnboarding onboarding, CancellationToken ct = default) =>
        await _context.HistoricalFacilityOnboardings.AddAsync(onboarding, ct);

    public Task<HistoricalFinancialSnapshot?> GetSnapshotAsync(Guid snapshotId, CancellationToken ct = default) =>
        _context.HistoricalFinancialSnapshots.Include(s => s.Attributions).AsSplitQuery().FirstOrDefaultAsync(s => s.Id == snapshotId, ct);

    public async Task<IReadOnlyList<HistoricalFinancialSnapshot>> GetSnapshotsAsync(Guid onboardingId, CancellationToken ct = default) =>
        await _context.HistoricalFinancialSnapshots.AsNoTracking().Where(s => s.OnboardingId == onboardingId)
            .OrderBy(s => s.SnapshotVersion).ToListAsync(ct);

    public async Task AddSnapshotAsync(HistoricalFinancialSnapshot snapshot, CancellationToken ct = default) =>
        await _context.HistoricalFinancialSnapshots.AddAsync(snapshot, ct);

    public Task<OpeningBalanceCertification?> GetCertificationAsync(Guid id, CancellationToken ct = default) =>
        _context.OpeningBalanceCertifications.FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<OpeningBalanceCertification?> GetCertificationByApprovalAsync(Guid approvalRequestId, CancellationToken ct = default) =>
        _context.OpeningBalanceCertifications.FirstOrDefaultAsync(c => c.ApprovalRequestId == approvalRequestId, ct);

    public async Task<IReadOnlyList<OpeningBalanceCertification>> GetCertificationsAsync(Guid onboardingId, CancellationToken ct = default) =>
        await _context.OpeningBalanceCertifications.Where(c => c.OnboardingId == onboardingId).OrderBy(c => c.CertificationVersion).ToListAsync(ct);

    public async Task AddCertificationAsync(OpeningBalanceCertification certification, CancellationToken ct = default) =>
        await _context.OpeningBalanceCertifications.AddAsync(certification, ct);

    public async Task<IReadOnlyList<HistoricalOnboardingAudit>> GetAuditAsync(Guid onboardingId, CancellationToken ct = default) =>
        await _context.HistoricalOnboardingAudits.AsNoTracking().Where(a => a.OnboardingId == onboardingId).OrderBy(a => a.Sequence).ToListAsync(ct);

    public async Task AddAuditAsync(HistoricalOnboardingAudit audit, CancellationToken ct = default) =>
        await _context.HistoricalOnboardingAudits.AddAsync(audit, ct);

    public async Task<IReadOnlyList<HistoricalSourceClaim>> GetClaimsAsync(string sourceSystem, IReadOnlyCollection<string> sourceRecordIds,
        CancellationToken ct = default)
    {
        if (sourceRecordIds.Count == 0) return [];
        var ids = sourceRecordIds.Distinct().ToList();
        return await _context.HistoricalSourceClaims.AsNoTracking()
            .Where(c => c.SourceSystem == sourceSystem && ids.Contains(c.SourceRecordId)).ToListAsync(ct);
    }

    public async Task AddClaimAsync(HistoricalSourceClaim claim, CancellationToken ct = default) =>
        await _context.HistoricalSourceClaims.AddAsync(claim, ct);

    public Task<HistoricalEvidencePack?> GetPackAsync(Guid id, CancellationToken ct = default) =>
        _context.HistoricalEvidencePacks.Include(p => p.Records).AsSplitQuery().FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<HistoricalEvidencePack?> GetPackBySourceIdAsync(string source, string packId, CancellationToken ct = default)
    {
        var s = source.Trim().ToUpperInvariant();
        var p = packId.Trim();
        return _context.HistoricalEvidencePacks.Include(x => x.Records).AsSplitQuery().FirstOrDefaultAsync(x => x.Source == s && x.PackId == p, ct);
    }

    public async Task AddPackAsync(HistoricalEvidencePack pack, CancellationToken ct = default) =>
        await _context.HistoricalEvidencePacks.AddAsync(pack, ct);

    public Task<HistoricalEvidencePack?> GetLatestPackAsync(string facId, string season, string programme, CancellationToken ct = default) =>
        _context.HistoricalEvidencePacks.Include(p => p.Records).AsSplitQuery()
            .Where(p => p.FacId == facId.Trim() && p.Season == season.Trim() && p.Programme == programme.Trim())
            .OrderByDescending(p => p.ReceivedAt).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ServicingReconciliationException>> GetExceptionsAsync(Guid onboardingId, CancellationToken ct = default)
    {
        var prefix = $"HIST:{onboardingId:N}:";
        return await _context.ServicingReconciliationExceptions
            .Where(x => x.SubjectKey != null && x.SubjectKey.StartsWith(prefix))
            .OrderBy(x => x.FirstSeenAt).ToListAsync(ct);
    }

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique index (loan, case, claim, pack, snapshot version, live certification) or a revision lost a race. The
            // loser writes nothing; the caller reads again.
            _context.ChangeTracker.Clear();
            return false;
        }
    }
}
