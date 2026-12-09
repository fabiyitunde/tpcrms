using CRMS.Domain.Enums;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class FinancialPostingRepository : IFinancialPostingRepository
{
    private readonly CRMSDbContext _context;

    public FinancialPostingRepository(CRMSDbContext context) => _context = context;

    private IQueryable<FinancialPostingInstruction> WithChildren =>
        _context.FinancialPostingInstructions
            .Include(i => i.Attempts)
            .Include(i => i.Confirmations)
            .Include(i => i.AuditTrail)
            .AsSplitQuery();

    public Task<FinancialPostingInstruction?> GetAsync(Guid id, CancellationToken ct = default) =>
        WithChildren.FirstOrDefaultAsync(i => i.Id == id, ct);

    public Task<FinancialPostingInstruction?> GetByReferenceAsync(string reference, CancellationToken ct = default) =>
        WithChildren.FirstOrDefaultAsync(i => i.Reference == reference, ct);

    public Task<FinancialPostingInstruction?> FindBySourceAsync(PostingSourceSystem source, string sourceTransactionId, FinancialTransactionType type,
        CancellationToken ct = default) =>
        WithChildren.FirstOrDefaultAsync(i => i.SourceSystem == source && i.SourceTransactionId == sourceTransactionId && i.TransactionType == type, ct);

    public Task<FinancialPostingInstruction?> FindByApprovalAsync(Guid approvalRequestId, CancellationToken ct = default) =>
        WithChildren.FirstOrDefaultAsync(i => i.ApprovalRequestId == approvalRequestId, ct);

    public async Task<FinancialPostingInstruction?> FindReversalOfAsync(long cbsLoanId, long cbsTransactionId, CancellationToken ct = default) =>
        (await WithChildren
            .Where(i => i.TransactionType == FinancialTransactionType.RepaymentReversal && i.ReversesCbsTransactionId == cbsTransactionId
                        && (i.CbsLoanId == cbsLoanId || i.CbsLoanId == null))
            .ToListAsync(ct))
        .OrderBy(i => i.Status is PostingStatus.Rejected or PostingStatus.Failed ? 1 : 0).ThenByDescending(i => i.CreatedAt)
        .FirstOrDefault();

    public async Task<IReadOnlyList<FinancialPostingInstruction>> GetForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await _context.FinancialPostingInstructions.Where(i => i.FacilityId == facilityId).OrderByDescending(i => i.CreatedAt).ToListAsync(ct);

    public Task<int> CountRaisedAsync(IReadOnlyCollection<FinancialTransactionType> types, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default) =>
        _context.FinancialPostingInstructions.CountAsync(i => types.Contains(i.TransactionType) && i.SourceSystem != PostingSourceSystem.CoreBanking
                                                             && i.CreatedAt >= fromUtc && i.CreatedAt < toUtc, ct);

    public Task<int> CountRaisedOnTrackAsync(FacilityTrack track, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default) =>
        _context.FinancialPostingInstructions.CountAsync(i => i.SourceSystem != PostingSourceSystem.CoreBanking && i.CreatedAt >= fromUtc && i.CreatedAt < toUtc
                                                             && _context.CreditFacilities.Any(f => f.Id == i.FacilityId && f.Track == track), ct);

    public async Task<IReadOnlyList<FinancialPostingInstruction>> GetQueueAsync(IReadOnlyCollection<PostingStatus>? statuses, Guid? facilityId,
        int take, CancellationToken ct = default)
    {
        var q = _context.FinancialPostingInstructions.AsNoTracking().AsQueryable();
        if (statuses is { Count: > 0 }) q = q.Where(i => statuses.Contains(i.Status));
        if (facilityId is { } f) q = q.Where(i => i.FacilityId == f);
        return await q.OrderByDescending(i => i.CreatedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> GetIdsToWorkAsync(int take, CancellationToken ct = default) =>
        await _context.FinancialPostingInstructions.AsNoTracking()
            .Where(i => i.Status == PostingStatus.Queued || i.Status == PostingStatus.Sending || i.Status == PostingStatus.Sent
                        || i.Status == PostingStatus.Unknown
                        // A refusal whose read-back failed still holds the loan: read it back again until it frees it.
                        || (i.Status == PostingStatus.Rejected && _context.PostingFacilityLocks.Any(l => l.HolderInstructionId == i.Id))
                        || ((i.Status == PostingStatus.Confirmed || i.Status == PostingStatus.Reversed)
                            && i.ReconciliationStatus == PostingReconciliationStatus.NotReconciled))
            .OrderBy(i => i.CreatedAt).Select(i => i.Id).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);

    public async Task AddAsync(FinancialPostingInstruction instruction, CancellationToken ct = default) =>
        await _context.FinancialPostingInstructions.AddAsync(instruction, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique index or a concurrency token lost a race (a second instruction for the same source, approval
            // or key; a second worker on the same instruction or loan). The loser writes nothing.
            _context.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<PostingFacilityLock> GetOrCreateLockAsync(Guid facilityId, CancellationToken ct = default)
    {
        var existing = await _context.PostingFacilityLocks.FirstOrDefaultAsync(l => l.FacilityId == facilityId, ct);
        if (existing is not null) return existing;
        var created = new PostingFacilityLock(facilityId);
        await using (var scratch = new CRMSDbContext(_contextOptions ??= OptionsOf(_context)))
        {
            try
            {
                scratch.PostingFacilityLocks.Add(created);
                await scratch.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or ArgumentException)
            {
                // The other host created it first; either way it exists now.
            }
        }
        return await _context.PostingFacilityLocks.FirstAsync(l => l.FacilityId == facilityId, ct);
    }

    private DbContextOptions<CRMSDbContext>? _contextOptions;

    private static DbContextOptions<CRMSDbContext> OptionsOf(CRMSDbContext context) =>
        (DbContextOptions<CRMSDbContext>)context.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>();

    public Task<PostingAccountMapping?> GetMappingAsync(Guid id, CancellationToken ct = default) =>
        _context.PostingAccountMappings.FirstOrDefaultAsync(m => m.Id == id, ct);

    public async Task<PostingAccountMapping?> GetActiveMappingAsync(FinancialTransactionType type, string? programme, CancellationToken ct = default)
    {
        // Most specific first (CRMS-LR-013): the programme's own code (RH-SHF-DRY-2026), then its canonical code (RHSHF),
        // then all programmes. Sequential: one DbContext.
        foreach (var key in Domain.Aggregates.Servicing.SwitchProgrammes.LookupChain(programme))
            if (await GetActiveMappingExactAsync(type, key, ct) is { } own)
                return own;
        return await GetActiveMappingExactAsync(type, PostingAccountMapping.AllProgrammes, ct);
    }

    public Task<PostingAccountMapping?> GetActiveMappingExactAsync(FinancialTransactionType type, string programmeKey, CancellationToken ct = default) =>
        _context.PostingAccountMappings
            .Where(m => m.TransactionType == type && m.Programme == programmeKey && m.Status == PostingAccountMappingStatus.Active)
            .OrderByDescending(m => m.Version).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<PostingAccountMapping>> GetMappingsAsync(CancellationToken ct = default) =>
        await _context.PostingAccountMappings.OrderBy(m => m.TransactionType).ThenBy(m => m.Programme).ThenByDescending(m => m.Version).ToListAsync(ct);

    public async Task<int> GetLatestMappingVersionAsync(FinancialTransactionType type, string programmeKey, CancellationToken ct = default) =>
        await _context.PostingAccountMappings.Where(m => m.TransactionType == type && m.Programme == programmeKey)
            .Select(m => (int?)m.Version).MaxAsync(ct) ?? 0;

    public async Task AddMappingAsync(PostingAccountMapping mapping, CancellationToken ct = default) =>
        await _context.PostingAccountMappings.AddAsync(mapping, ct);

    public Task<GlPostingReconciliation?> GetGlAsync(long cbsLoanId, long cbsTransactionId, GlEntryKind kind, CancellationToken ct = default) =>
        _context.GlPostingReconciliations.FirstOrDefaultAsync(g => g.CbsLoanId == cbsLoanId && g.CbsTransactionId == cbsTransactionId && g.Kind == kind, ct);

    public async Task<IReadOnlyList<GlPostingReconciliation>> GetGlForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        await _context.GlPostingReconciliations.Where(g => g.FacilityId == facilityId).OrderBy(g => g.CbsTransactionId).ToListAsync(ct);

    public async Task AddGlAsync(GlPostingReconciliation gl, CancellationToken ct = default) =>
        await _context.GlPostingReconciliations.AddAsync(gl, ct);
}
