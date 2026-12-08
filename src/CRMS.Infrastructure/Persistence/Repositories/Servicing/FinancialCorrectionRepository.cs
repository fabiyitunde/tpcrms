using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class FinancialCorrectionRepository : IFinancialCorrectionRepository
{
    private readonly CRMSDbContext _context;

    public FinancialCorrectionRepository(CRMSDbContext context) => _context = context;

    private IQueryable<FinancialCorrectionRequest> WithAudit => _context.FinancialCorrectionRequests.Include(c => c.AuditTrail).AsSplitQuery();

    public Task<FinancialCorrectionRequest?> GetAsync(Guid id, CancellationToken ct = default) =>
        WithAudit.FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<FinancialCorrectionRequest?> GetByReferenceAsync(string reference, CancellationToken ct = default) =>
        WithAudit.FirstOrDefaultAsync(c => c.Reference == reference, ct);

    public Task<FinancialCorrectionRequest?> FindByKeyAsync(string idempotencyKey, CancellationToken ct = default) =>
        WithAudit.FirstOrDefaultAsync(c => c.IdempotencyKey == idempotencyKey, ct);

    public Task<FinancialCorrectionRequest?> FindByApprovalAsync(Guid approvalRequestId, CancellationToken ct = default) =>
        WithAudit.FirstOrDefaultAsync(c => c.ApprovalRequestId == approvalRequestId, ct);

    public Task<FinancialCorrectionRequest?> FindByPostingAsync(Guid instructionId, CancellationToken ct = default) =>
        WithAudit.FirstOrDefaultAsync(c => c.PostingInstructionId == instructionId, ct);

    public async Task<IReadOnlyList<FinancialCorrectionRequest>> GetForOriginalAsync(long cbsLoanId, long rootTransactionId, CancellationToken ct = default) =>
        await _context.FinancialCorrectionRequests.AsNoTracking()
            .Where(c => c.CbsLoanId == cbsLoanId && c.RootCbsTransactionId == rootTransactionId)
            .OrderBy(c => c.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<FinancialCorrectionRequest>> GetForInstructionAsync(Guid instructionId, CancellationToken ct = default) =>
        await _context.FinancialCorrectionRequests.AsNoTracking()
            .Where(c => c.OriginalInstructionId == instructionId).OrderBy(c => c.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<FinancialCorrectionRequest>> GetForApprovalTargetAsync(Guid approvalRequestId, CancellationToken ct = default) =>
        await _context.FinancialCorrectionRequests.AsNoTracking()
            .Where(c => c.OriginalApprovalRequestId == approvalRequestId).OrderBy(c => c.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<FinancialCorrectionRequest>> GetForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await _context.FinancialCorrectionRequests.AsNoTracking()
            .Where(c => c.FacilityId == facilityId).OrderBy(c => c.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<FinancialCorrectionRequest>> ListAsync(IReadOnlyCollection<CorrectionStatus>? statuses, Guid? facilityId, int take,
        CancellationToken ct = default)
    {
        var q = _context.FinancialCorrectionRequests.AsNoTracking().AsQueryable();
        if (statuses is { Count: > 0 }) q = q.Where(c => statuses.Contains(c.Status));
        if (facilityId is { } f) q = q.Where(c => c.FacilityId == f);
        return await q.OrderByDescending(c => c.RequestedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> GetIdsToWorkAsync(int take, CancellationToken ct = default) =>
        await _context.FinancialCorrectionRequests.AsNoTracking()
            .Where(c => c.Status == CorrectionStatus.AwaitingApproval || c.Status == CorrectionStatus.Approved || c.Status == CorrectionStatus.OnHold
                        || c.Status == CorrectionStatus.Executing || c.Status == CorrectionStatus.ReconciliationPending)
            .OrderBy(c => c.RequestedAt).Select(c => c.Id).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);

    public async Task AddAsync(FinancialCorrectionRequest correction, CancellationToken ct = default) =>
        await _context.FinancialCorrectionRequests.AddAsync(correction, ct);

    public async Task<IReadOnlyList<ServicingReconciliationException>> QueryExceptionsAsync(FinancialExceptionFilter filter, CancellationToken ct = default)
    {
        var q = _context.ServicingReconciliationExceptions.AsNoTracking().AsQueryable();
        if (filter.Statuses is { Count: > 0 } statuses) q = q.Where(x => statuses.Contains(x.Status));
        if (filter.Stages is { Count: > 0 } stages) q = q.Where(x => stages.Contains(x.Stage));
        if (filter.Types is { Count: > 0 } types) q = q.Where(x => types.Contains(x.ExceptionType));
        if (filter.Severities is { Count: > 0 } severities) q = q.Where(x => severities.Contains(x.Severity));
        if (filter.FacilityId is { } f) q = q.Where(x => x.FacilityId == f);
        if (filter.AssignedToUserId is { } a) q = q.Where(x => x.AssignedToUserId == a);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var s = filter.Search.Trim();
            q = q.Where(x => x.FacilityReference.Contains(s) || (x.Reference != null && x.Reference.Contains(s))
                             || (x.SourceTransactionId != null && x.SourceTransactionId.Contains(s)) || x.Detail.Contains(s));
        }
        return await q.OrderByDescending(x => x.Severity).ThenBy(x => x.FirstSeenAt).Take(Math.Clamp(filter.Take, 1, 1000)).ToListAsync(ct);
    }

    public Task<ServicingReconciliationException?> GetExceptionAsync(Guid id, CancellationToken ct = default) =>
        _context.ServicingReconciliationExceptions.Include(x => x.ResolutionSteps).Include(x => x.Evidence).AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<ServicingReconciliationException?> GetExceptionByReferenceAsync(string reference, CancellationToken ct = default) =>
        _context.ServicingReconciliationExceptions.Include(x => x.ResolutionSteps).Include(x => x.Evidence).AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Reference == reference, ct);

    public Task<FinancialExceptionEvidence?> GetEvidenceAsync(Guid evidenceId, CancellationToken ct = default) =>
        _context.FinancialExceptionEvidence.AsNoTracking().FirstOrDefaultAsync(e => e.Id == evidenceId, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique slot or a concurrency token lost a race (a second live reversal of the same original and revision, a
            // second cancellation of the same instruction, two workers on one correction). The loser writes nothing.
            _context.ChangeTracker.Clear();
            return false;
        }
    }

    public void Clear() => _context.ChangeTracker.Clear();
}
