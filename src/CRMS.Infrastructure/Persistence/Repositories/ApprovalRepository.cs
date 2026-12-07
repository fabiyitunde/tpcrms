using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories;

public class ApprovalRepository : IApprovalRepository
{
    private readonly CRMSDbContext _context;

    public ApprovalRepository(CRMSDbContext context) => _context = context;

    // Four collections: split, never one joined statement (a cartesian product of versions, decisions,
    // evidence and events).
    private IQueryable<ApprovalRequest> Full() => _context.ApprovalRequests
        .Include(r => r.Versions)
        .Include(r => r.Decisions)
        .Include(r => r.Evidence)
        .Include(r => r.Events)
        .AsSplitQuery();

    public Task<ApprovalRequest?> GetRequestAsync(Guid id, CancellationToken ct = default)
        => Full().FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<ApprovalRequest?> ReadRequestAsync(Guid id, CancellationToken ct = default)
        => Full().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<ApprovalRequest?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default)
        => _context.ApprovalRequests.AsNoTracking().FirstOrDefaultAsync(r => r.IdempotencyKey == key, ct);

    public Task<List<ApprovalRequest>> GetAwaitingAsync(IReadOnlyCollection<ApprovalStage> stages, CancellationToken ct = default)
    {
        var wanted = stages.Select(s => (ApprovalStage?)s).ToList();
        return _context.ApprovalRequests.AsNoTracking()
            .Include(r => r.Decisions)
            .AsSplitQuery()
            .Where(r => (r.Status == ApprovalRequestStatus.Submitted || r.Status == ApprovalRequestStatus.Pending)
                && wanted.Contains(r.CurrentStage))
            .OrderBy(r => r.SubmittedAt)
            .Take(500)
            .ToListAsync(ct);
    }

    public Task<List<ApprovalRequest>> GetInvolvingAsync(Guid userId, int take, CancellationToken ct = default)
        => _context.ApprovalRequests.AsNoTracking()
            .Where(r => r.RequestedByUserId == userId
                || _context.ApprovalDecisions.Any(d => d.ApprovalRequestId == r.Id && d.DeciderUserId == userId))
            .OrderByDescending(r => r.RequestedAt)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(ct);

    /// <summary>Approved requests no posting has used yet: what a posting can be raised from (CRMS-LR-013).</summary>
    public Task<List<ApprovalRequest>> GetApprovedUnexecutedAsync(int take, CancellationToken ct = default)
        => _context.ApprovalRequests.AsNoTracking()
            .Where(r => r.Status == ApprovalRequestStatus.Approved && r.ExecutionClaimKey == null)
            .OrderByDescending(r => r.ApprovedAt)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(ct);

    public Task<ApprovalEvidence?> GetEvidenceAsync(Guid evidenceId, CancellationToken ct = default)
        => _context.ApprovalEvidence.AsNoTracking().FirstOrDefaultAsync(e => e.Id == evidenceId, ct);

    public async Task AddRequestAsync(ApprovalRequest request, CancellationToken ct = default)
        => await _context.ApprovalRequests.AddAsync(request, ct);

    public Task<ApprovalMatrixVersion?> GetMatrixInForceAsync(DateTime asOf, CancellationToken ct = default)
        => _context.ApprovalMatrixVersions.AsNoTracking()
            .Where(v => (v.Status == ApprovalMatrixStatus.Active || v.Status == ApprovalMatrixStatus.Superseded) && v.EffectiveFrom <= asOf)
            .OrderByDescending(v => v.Version)
            .FirstOrDefaultAsync(ct);

    public Task<ApprovalMatrixVersion?> GetMatrixVersionAsync(Guid id, CancellationToken ct = default)
        => _context.ApprovalMatrixVersions.FirstOrDefaultAsync(v => v.Id == id, ct);

    public Task<ApprovalMatrixVersion?> GetActiveMatrixAsync(CancellationToken ct = default)
        => _context.ApprovalMatrixVersions
            .Where(v => v.Status == ApprovalMatrixStatus.Active)
            .OrderByDescending(v => v.Version)
            .FirstOrDefaultAsync(ct);

    public Task<List<ApprovalMatrixVersion>> GetMatrixVersionsAsync(CancellationToken ct = default)
        => _context.ApprovalMatrixVersions.AsNoTracking().OrderByDescending(v => v.Version).ToListAsync(ct);

    public async Task<int> GetMaxMatrixVersionAsync(CancellationToken ct = default)
        => await _context.ApprovalMatrixVersions.MaxAsync(v => (int?)v.Version, ct) ?? 0;

    public async Task AddMatrixVersionAsync(ApprovalMatrixVersion version, CancellationToken ct = default)
        => await _context.ApprovalMatrixVersions.AddAsync(version, ct);

    public Task<ApprovalDelegation?> GetDelegationAsync(Guid id, CancellationToken ct = default)
        => _context.ApprovalDelegations.FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<List<ApprovalDelegation>> GetDelegationsForDelegateAsync(Guid delegateUserId, CancellationToken ct = default)
        => _context.ApprovalDelegations.AsNoTracking()
            .Where(d => d.DelegateUserId == delegateUserId && d.Status == ApprovalDelegationStatus.Active)
            .ToListAsync(ct);

    public Task<List<ApprovalDelegation>> GetDelegationsAsync(int take, CancellationToken ct = default)
        => _context.ApprovalDelegations.AsNoTracking()
            .OrderByDescending(d => d.RequestedAt)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(ct);

    public async Task AddDelegationAsync(ApprovalDelegation delegation, CancellationToken ct = default)
        => await _context.ApprovalDelegations.AddAsync(delegation, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (FinancialSwitchRepository.IsConflict(ex) || IsDuplicateKey(ex))
        {
            // Nothing the losing side changed may be written by a later save in the same scope.
            foreach (var entry in _context.ChangeTracker.Entries()
                         .Where(e => e.Entity is ApprovalRequest or ApprovalRequestVersion or ApprovalDecision or ApprovalEvidence
                             or ApprovalRequestEvent or ApprovalMatrixVersion or ApprovalDelegation
                             && e.State != EntityState.Unchanged)
                         .ToList())
                entry.State = EntityState.Detached;
            return false;
        }
    }

    /// <summary>MySQL error 1062, "Duplicate entry ... for key ...".</summary>
    private static bool IsDuplicateKey(DbUpdateException ex) =>
        ex.InnerException?.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase) == true;
}
