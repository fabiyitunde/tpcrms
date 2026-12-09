using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Programmes;

public class ProgrammeRepository : IProgrammeRepository
{
    private readonly CRMSDbContext _db;

    public ProgrammeRepository(CRMSDbContext db) => _db = db;

    private IQueryable<ProgrammeFinancingApplication> Applications() =>
        _db.ProgrammeFinancingApplications.Include(a => a.Allocations).Include(a => a.Guarantees).AsSplitQuery();

    private static string Family(string programme) => SwitchProgrammes.Canonical(programme) ?? programme.Trim().ToUpperInvariant();

    public Task<ProgrammeParticipant?> GetParticipantAsync(Guid id, CancellationToken ct = default) =>
        _db.ProgrammeParticipants.FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<ProgrammeParticipant?> GetParticipantBySourceAsync(string programme, ProgrammeParticipantType type, string sourceParticipantId,
        CancellationToken ct = default)
    {
        var code = Family(programme);
        var id = sourceParticipantId.Trim();
        return _db.ProgrammeParticipants.FirstOrDefaultAsync(p => p.ProgrammeCode == code && p.ParticipantType == type && p.SourceParticipantId == id, ct);
    }

    public Task<ProgrammeParticipant?> GetCooperativeByRegistrationAsync(string programme, string registrationNumber, CancellationToken ct = default)
    {
        var code = Family(programme);
        var number = ProgrammeParticipant.NormaliseRegistration(registrationNumber);
        return _db.ProgrammeParticipants.FirstOrDefaultAsync(p => p.ProgrammeCode == code && p.ParticipantType == ProgrammeParticipantType.Cooperative
                                                                  && p.RegistrationNumber == number, ct);
    }

    public async Task<IReadOnlyList<ProgrammeParticipant>> GetParticipantsAsync(string programme, ProgrammeParticipantType? type, Guid? parentId,
        CancellationToken ct = default)
    {
        var code = Family(programme);
        var q = _db.ProgrammeParticipants.Where(p => p.ProgrammeCode == code);
        if (type is { } t) q = q.Where(p => p.ParticipantType == t);
        if (parentId is { } parent) q = q.Where(p => p.ParentParticipantId == parent);
        return await q.OrderBy(p => p.Name).Take(2000).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ProgrammeParticipant>> GetParticipantsByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await _db.ProgrammeParticipants.Where(p => list.Contains(p.Id)).ToListAsync(ct);
    }

    public async Task AddParticipantAsync(ProgrammeParticipant participant, CancellationToken ct = default) =>
        await _db.ProgrammeParticipants.AddAsync(participant, ct);

    public Task<ProgrammeProductPolicy?> GetPolicyAsync(Guid id, CancellationToken ct = default) =>
        _db.ProgrammeProductPolicies.FirstOrDefaultAsync(p => p.Id == id, ct);

    public async Task<IReadOnlyList<ProgrammeProductPolicy>> GetPolicyVersionsAsync(string programme, string policyCode, CancellationToken ct = default)
    {
        var code = SwitchProgrammes.Specific(programme) ?? "";
        var family = Family(programme);
        var policy = policyCode.Trim().ToUpperInvariant();
        return await _db.ProgrammeProductPolicies
            .Where(p => (p.ProgrammeCode == code || p.ProgrammeCode == family) && p.PolicyCode == policy)
            .OrderByDescending(p => p.VersionNumber).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ProgrammeProductPolicy>> GetPoliciesAsync(string? programmeFamily, CancellationToken ct = default)
    {
        var all = await _db.ProgrammeProductPolicies.OrderBy(p => p.ProgrammeCode).ThenBy(p => p.PolicyCode).ThenByDescending(p => p.VersionNumber)
            .Take(1000).ToListAsync(ct);
        return programmeFamily is null ? all : all.Where(p => SwitchProgrammes.Canonical(p.ProgrammeCode) == Family(programmeFamily)).ToList();
    }

    public async Task AddPolicyAsync(ProgrammeProductPolicy policy, CancellationToken ct = default) =>
        await _db.ProgrammeProductPolicies.AddAsync(policy, ct);

    public Task<ProgrammeFinancingApplication?> GetApplicationAsync(Guid id, CancellationToken ct = default) =>
        Applications().FirstOrDefaultAsync(a => a.Id == id, ct);

    /// <summary>The application under the programme's own code; failing that, one of the same family under the same source id (sent
    /// under the family's code, or another specific code of it), so a source can never create a second application by respelling its
    /// programme. The caller refuses a programme that differs from the one the application holds.</summary>
    public async Task<ProgrammeFinancingApplication?> GetApplicationBySourceAsync(string programme, string sourceApplicationId, CancellationToken ct = default)
    {
        var code = SwitchProgrammes.Specific(programme) ?? "";
        var family = Family(programme);
        var id = sourceApplicationId.Trim();
        var candidates = await Applications().Where(a => a.SourceApplicationId == id).ToListAsync(ct);
        return candidates.FirstOrDefault(a => a.ProgrammeCode == code)
               ?? candidates.FirstOrDefault(a => SwitchProgrammes.Canonical(a.ProgrammeCode) == family);
    }

    public Task<ProgrammeFinancingApplication?> GetApplicationByCreditApprovalAsync(Guid approvalRequestId, CancellationToken ct = default) =>
        Applications().FirstOrDefaultAsync(a => a.CreditApprovalRequestId == approvalRequestId, ct);

    public async Task<IReadOnlyList<ProgrammeFinancingApplication>> GetApplicationsAsync(string? programmeFamily, Guid? applicantId, CancellationToken ct = default)
    {
        var q = Applications();
        if (applicantId is { } applicant) q = q.Where(a => a.ApplicantParticipantId == applicant);
        var list = await q.OrderByDescending(a => a.ReceivedAt).Take(1000).ToListAsync(ct);
        return programmeFamily is null ? list : list.Where(a => SwitchProgrammes.Canonical(a.ProgrammeCode) == Family(programmeFamily)).ToList();
    }

    public async Task AddApplicationAsync(ProgrammeFinancingApplication application, CancellationToken ct = default) =>
        await _db.ProgrammeFinancingApplications.AddAsync(application, ct);

    public Task<ProgrammeFacilityMapping?> GetMappingAsync(Guid id, CancellationToken ct = default) =>
        _db.ProgrammeFacilityMappings.FirstOrDefaultAsync(m => m.Id == id, ct);

    public Task<ProgrammeFacilityMapping?> GetMappingByFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        _db.ProgrammeFacilityMappings.FirstOrDefaultAsync(m => m.FacilityId == facilityId, ct);

    public async Task<IReadOnlyList<ProgrammeFacilityMapping>> GetMappingsForApplicationAsync(Guid applicationId, CancellationToken ct = default) =>
        await _db.ProgrammeFacilityMappings.Where(m => m.ApplicationId == applicationId).OrderBy(m => m.FacilityReference).ToListAsync(ct);

    public async Task AddMappingAsync(ProgrammeFacilityMapping mapping, CancellationToken ct = default) =>
        await _db.ProgrammeFacilityMappings.AddAsync(mapping, ct);

    public async Task AddAuditAsync(ProgrammeIntegrationAudit audit, CancellationToken ct = default) =>
        await _db.ProgrammeIntegrationAudits.AddAsync(audit, ct);

    public async Task<IReadOnlyList<ProgrammeIntegrationAudit>> GetAuditAsync(Guid? applicationId, string? sourceReference, int take, CancellationToken ct = default)
    {
        var q = _db.ProgrammeIntegrationAudits.AsNoTracking();
        if (applicationId is { } app) q = q.Where(a => a.ApplicationId == app);
        if (!string.IsNullOrWhiteSpace(sourceReference)) q = q.Where(a => a.SourceReference == sourceReference);
        return await q.OrderBy(a => a.OccurredAt).ThenBy(a => a.CreatedAt).Take(Math.Clamp(take, 1, 5000)).ToListAsync(ct);
    }

    public Task<ProgrammeRepaymentAttribution?> GetAttributionAsync(string sourceKind, string sourceKey, CancellationToken ct = default) =>
        _db.ProgrammeRepaymentAttributions.FirstOrDefaultAsync(a => a.SourceKind == sourceKind && a.SourceKey == sourceKey, ct);

    public async Task<IReadOnlyList<ProgrammeRepaymentAttribution>> GetAttributionsForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await _db.ProgrammeRepaymentAttributions.Where(a => a.FacilityId == facilityId).OrderBy(a => a.AttributedAt).ToListAsync(ct);

    public async Task AddAttributionAsync(ProgrammeRepaymentAttribution attribution, CancellationToken ct = default) =>
        await _db.ProgrammeRepaymentAttributions.AddAsync(attribution, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException
            || ex.InnerException?.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase) == true)
        {
            foreach (var entry in _db.ChangeTracker.Entries()
                         .Where(e => e.Entity is ProgrammeParticipant or ProgrammeProductPolicy or ProgrammeFinancingApplication or ProgrammeMemberAllocation
                             or ProgrammeGuaranteeReference or ProgrammeFacilityMapping or ProgrammeRepaymentAttribution or ProgrammeIntegrationAudit
                             && e.State != EntityState.Unchanged)
                         .ToList())
                entry.State = EntityState.Detached;
            return false;
        }
    }
}
