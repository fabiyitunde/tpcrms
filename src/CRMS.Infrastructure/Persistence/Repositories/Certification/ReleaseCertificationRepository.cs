using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Certification;

public class ReleaseCertificationRepository : IReleaseCertificationRepository
{
    private readonly CRMSDbContext _db;

    public ReleaseCertificationRepository(CRMSDbContext db) => _db = db;

    private IQueryable<ReleaseGate> Gates => _db.ReleaseGates
        .Include(g => g.Criteria).Include(g => g.Signatories).Include(g => g.Events)
        .AsSplitQuery();

    public Task<ReleaseGate?> GetGateAsync(Guid id, CancellationToken ct = default) =>
        Gates.FirstOrDefaultAsync(g => g.Id == id, ct);

    public Task<ReleaseGate?> ReadGateAsync(Guid id, CancellationToken ct = default) =>
        Gates.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct);

    public Task<ReleaseGate?> FindGateAsync(ReleaseGateCode code, string programme, string environment, CancellationToken ct = default) =>
        Gates.FirstOrDefaultAsync(g => g.Code == code && g.Programme == programme && g.Environment == environment, ct);

    public Task<List<ReleaseGate>> ListGatesAsync(string? environment, CancellationToken ct = default) =>
        _db.ReleaseGates.AsNoTracking()
            .Include(g => g.Criteria).Include(g => g.Signatories)
            .AsSplitQuery()
            .Where(g => environment == null || g.Environment == environment)
            .OrderBy(g => g.Environment).ThenBy(g => g.Programme).ThenBy(g => g.Code)
            .ToListAsync(ct);

    public Task<bool> IsSignedAsync(ReleaseGateCode code, string programme, string environment, CancellationToken ct = default) =>
        _db.ReleaseGates.AsNoTracking().AnyAsync(g => g.Code == code && g.Programme == programme && g.Environment == environment
                                                     && g.Status == ReleaseGateStatus.Signed, ct);

    public async Task AddGateAsync(ReleaseGate gate, CancellationToken ct = default) => await _db.ReleaseGates.AddAsync(gate, ct);

    public Task<ReleaseTestRun?> GetRunAsync(Guid id, CancellationToken ct = default) =>
        _db.ReleaseTestRuns.FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<ReleaseTestRun?> FindRunByFingerprintAsync(string sha256, CancellationToken ct = default) =>
        _db.ReleaseTestRuns.AsNoTracking().FirstOrDefaultAsync(r => r.ArtefactSha256 == sha256, ct);

    public Task<List<ReleaseTestRun>> ListRunsAsync(int take, CancellationToken ct = default) =>
        _db.ReleaseTestRuns.AsNoTracking().OrderByDescending(r => r.ImportedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);

    public async Task AddRunAsync(ReleaseTestRun run, CancellationToken ct = default) => await _db.ReleaseTestRuns.AddAsync(run, ct);

    public async Task AddEvidenceAsync(IEnumerable<ReleaseEvidenceRecord> records, CancellationToken ct = default) =>
        await _db.ReleaseEvidenceRecords.AddRangeAsync(records, ct);

    public Task<ReleaseEvidenceRecord?> GetEvidenceAsync(Guid id, CancellationToken ct = default) =>
        _db.ReleaseEvidenceRecords.FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<List<ReleaseEvidenceRecord>> GetRunEvidenceAsync(Guid runId, CancellationToken ct = default) =>
        _db.ReleaseEvidenceRecords.Where(r => r.TestRunId == runId).ToListAsync(ct);

    public Task<List<ReleaseEvidenceRecord>> SearchEvidenceAsync(string? issue, string? requirement, string? text, int take, CancellationToken ct = default)
    {
        var q = _db.ReleaseEvidenceRecords.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(issue))
        {
            var i = issue.Trim().ToUpperInvariant();
            q = q.Where(r => r.Issue == i);
        }
        if (!string.IsNullOrWhiteSpace(requirement))
        {
            var req = requirement.Trim().ToUpperInvariant();
            q = q.Where(r => r.RequirementId == req);
        }
        if (!string.IsNullOrWhiteSpace(text))
        {
            var t = text.Trim();
            q = q.Where(r => r.TestId.Contains(t) || r.EvidenceReference.Contains(t));
        }
        return q.OrderByDescending(r => r.RecordedAt).ThenBy(r => r.Issue).ThenBy(r => r.RequirementId)
            .Take(Math.Clamp(take, 1, 2000)).ToListAsync(ct);
    }

    public Task<ShadowPostingRecord?> FindShadowAsync(string sourceSystem, string sourceTransactionId, string transactionType, CancellationToken ct = default) =>
        _db.ShadowPostingRecords.AsNoTracking().FirstOrDefaultAsync(r => r.SourceSystem == sourceSystem
            && r.SourceTransactionId == sourceTransactionId && r.TransactionType == transactionType, ct);

    public async Task AddShadowAsync(ShadowPostingRecord record, CancellationToken ct = default) => await _db.ShadowPostingRecords.AddAsync(record, ct);

    public Task<int> CountSlotsAsync(string switchName, DateOnly day, CancellationToken ct = default) =>
        _db.PilotDailySlots.CountAsync(s => s.SwitchName == switchName && s.Day == day, ct);

    public Task<bool> HoldsSlotAsync(string switchName, DateOnly day, string sourceKey, CancellationToken ct = default) =>
        _db.PilotDailySlots.AnyAsync(s => s.SwitchName == switchName && s.Day == day && s.SourceKey == sourceKey, ct);

    public async Task<bool> TryClaimSlotAsync(PilotDailySlot slot, CancellationToken ct = default)
    {
        var entry = await _db.PilotDailySlots.AddAsync(slot, ct);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (IsDuplicate(ex))
        {
            entry.State = EntityState.Detached;
            return false;
        }
    }

    public Task<List<ShadowPostingRecord>> GetPendingShadowAsync(int take, CancellationToken ct = default) =>
        _db.ShadowPostingRecords.Where(r => r.Status == ShadowComparisonStatus.Pending || r.Status == ShadowComparisonStatus.Differs)
            .OrderBy(r => r.RecordedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);

    public Task<List<ShadowPostingRecord>> ListShadowAsync(int take, CancellationToken ct = default) =>
        _db.ShadowPostingRecords.AsNoTracking().OrderByDescending(r => r.RecordedAt).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct);

    public Task<List<long>> GetMatchedShadowTransactionsAsync(long cbsLoanId, CancellationToken ct = default) =>
        _db.ShadowPostingRecords.AsNoTracking()
            .Where(r => r.CbsLoanId == cbsLoanId && r.Status == ShadowComparisonStatus.Matched && r.CbsTransactionId != null)
            .Select(r => r.CbsTransactionId!.Value).ToListAsync(ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || IsDuplicate(ex) || FinancialSwitchRepository.IsConflict(ex))
        {
            foreach (var entry in _db.ChangeTracker.Entries()
                         .Where(e => e.Entity.GetType().Namespace == typeof(ReleaseGate).Namespace && e.State != EntityState.Unchanged)
                         .ToList())
                entry.State = EntityState.Detached;
            return false;
        }
    }

    private static bool IsDuplicate(DbUpdateException ex) =>
        ex.InnerException is MySqlConnector.MySqlException { ErrorCode: MySqlConnector.MySqlErrorCode.DuplicateKeyEntry };
}
