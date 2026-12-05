using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories;

public class FinancialSwitchRepository : IFinancialSwitchRepository
{
    private readonly CRMSDbContext _context;

    public FinancialSwitchRepository(CRMSDbContext context) => _context = context;

    // History rows are only ever appended, so the decision paths load the switch without them: the
    // new row is added through the collection and saved, and the old ones are never needed to decide.
    public Task<FinancialSwitch?> GetByNameAsync(string name, CancellationToken ct = default)
        => _context.FinancialSwitches.FirstOrDefaultAsync(s => s.Name == name, ct);

    public Task<FinancialSwitch?> FindStateAsync(string name, CancellationToken ct = default)
        => _context.FinancialSwitches.AsNoTracking().FirstOrDefaultAsync(s => s.Name == name, ct);

    public Task<List<FinancialSwitch>> GetAllAsync(CancellationToken ct = default)
        => _context.FinancialSwitches.AsNoTracking().ToListAsync(ct);

    public Task<List<FinancialSwitchChange>> GetHistoryAsync(Guid switchId, int take, CancellationToken ct = default)
        => _context.FinancialSwitchChanges.AsNoTracking()
            .Where(c => c.FinancialSwitchId == switchId)
            .OrderByDescending(c => c.OccurredAt).ThenByDescending(c => c.Revision)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(ct);

    public async Task AddAsync(FinancialSwitch sw, CancellationToken ct = default)
        => await _context.FinancialSwitches.AddAsync(sw, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (IsConflict(ex))
        {
            DiscardPending<FinancialSwitch, FinancialSwitchChange>(_context);
            return false;
        }
    }

    /// <summary>
    /// The other decision got there first. Usually a concurrency-token miss; but two saves that each
    /// insert a history row (taking a shared lock on the switch through its foreign key) and then update
    /// the switch can deadlock instead, and MySQL rolls one of them back. Either way the loser wrote
    /// nothing.
    /// </summary>
    internal static bool IsConflict(DbUpdateException ex) =>
        ex is DbUpdateConcurrencyException
        || ex.InnerException is MySqlConnector.MySqlException
        {
            ErrorCode: MySqlConnector.MySqlErrorCode.LockDeadlock or MySqlConnector.MySqlErrorCode.LockWaitTimeout
        };

    /// <summary>
    /// Drops the losing side of a conflict from the change tracker, so nothing it changed is written by
    /// a later save in the same scope.
    /// </summary>
    internal static void DiscardPending<TRoot, TChild>(DbContext context) where TRoot : class where TChild : class
    {
        foreach (var entry in context.ChangeTracker.Entries()
                     .Where(e => e.Entity is TRoot or TChild && e.State != EntityState.Unchanged)
                     .ToList())
            entry.State = EntityState.Detached;
    }
}

public class ServicingPolicyRepository : IServicingPolicyRepository
{
    private readonly CRMSDbContext _context;

    public ServicingPolicyRepository(CRMSDbContext context) => _context = context;

    public Task<ServicingPolicyVersion?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => _context.ServicingPolicyVersions.FirstOrDefaultAsync(v => v.Id == id, ct);

    public Task<List<ServicingPolicyVersion>> GetVersionsAsync(string key, CancellationToken ct = default)
        => _context.ServicingPolicyVersions.AsNoTracking()
            .Where(v => v.Key == key)
            .OrderByDescending(v => v.Version)
            .ToListAsync(ct);

    public Task<ServicingPolicyVersion?> GetInForceAsync(string key, DateTime asOf, CancellationToken ct = default)
        => _context.ServicingPolicyVersions.AsNoTracking()
            .Where(v => v.Key == key
                && (v.Status == ServicingPolicyStatus.Active || v.Status == ServicingPolicyStatus.Superseded)
                && v.EffectiveFrom <= asOf)
            .OrderByDescending(v => v.Version)
            .FirstOrDefaultAsync(ct);

    public Task<ServicingPolicyVersion?> GetActiveAsync(string key, CancellationToken ct = default)
        => _context.ServicingPolicyVersions
            .Where(v => v.Key == key && v.Status == ServicingPolicyStatus.Active)
            .OrderByDescending(v => v.Version)
            .FirstOrDefaultAsync(ct);

    public async Task<int> GetMaxVersionAsync(string key, CancellationToken ct = default)
        => await _context.ServicingPolicyVersions.Where(v => v.Key == key).MaxAsync(v => (int?)v.Version, ct) ?? 0;

    public Task<List<ServicingPolicyVersion>> GetOpenAsync(CancellationToken ct = default)
        => _context.ServicingPolicyVersions.AsNoTracking()
            .Where(v => v.Status == ServicingPolicyStatus.Draft || v.Status == ServicingPolicyStatus.PendingApproval)
            .OrderBy(v => v.Key)
            .ToListAsync(ct);

    public async Task<Dictionary<string, ServicingPolicyVersion>> GetAllInForceAsync(DateTime asOf, CancellationToken ct = default)
    {
        var candidates = await _context.ServicingPolicyVersions.AsNoTracking()
            .Where(v => (v.Status == ServicingPolicyStatus.Active || v.Status == ServicingPolicyStatus.Superseded)
                && v.EffectiveFrom <= asOf)
            .ToListAsync(ct);
        return candidates
            .GroupBy(v => v.Key)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.Version).First());
    }

    public async Task AddAsync(ServicingPolicyVersion version, CancellationToken ct = default)
        => await _context.ServicingPolicyVersions.AddAsync(version, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (FinancialSwitchRepository.IsConflict(ex) || IsDuplicateKey(ex))
        {
            // A concurrency conflict (another decision changed the row first) or the (Key, Version)
            // unique index (another maker took this version number first).
            FinancialSwitchRepository.DiscardPending<ServicingPolicyVersion, ServicingPolicyVersion>(_context);
            return false;
        }
    }

    /// <summary>MySQL error 1062, "Duplicate entry ... for key ...".</summary>
    private static bool IsDuplicateKey(DbUpdateException ex) =>
        ex.InnerException?.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase) == true;
}
