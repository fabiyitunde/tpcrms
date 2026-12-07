using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories;

public class ProductConfigurationRepository : IProductConfigurationRepository
{
    private readonly CRMSDbContext _context;

    public ProductConfigurationRepository(CRMSDbContext context) => _context = context;

    public Task<LoanProductVersion?> GetVersionAsync(Guid id, CancellationToken ct = default)
        => _context.LoanProductVersions.FirstOrDefaultAsync(v => v.Id == id, ct);

    public Task<List<LoanProductVersion>> GetVersionsAsync(Guid productId, CancellationToken ct = default)
        => _context.LoanProductVersions.AsNoTracking()
            .Where(v => v.LoanProductId == productId)
            .OrderByDescending(v => v.VersionNumber)
            .ToListAsync(ct);

    public Task<List<LoanProductVersion>> GetApprovedVersionsAsync(CancellationToken ct = default)
        => _context.LoanProductVersions.AsNoTracking()
            .Where(v => v.Status == ProductVersionStatus.Active || v.Status == ProductVersionStatus.Superseded
                        || v.Status == ProductVersionStatus.Retired)
            .OrderBy(v => v.ProductCode).ThenBy(v => v.VersionNumber)
            .ToListAsync(ct);

    public Task<LoanProductVersion?> GetActiveVersionAsync(Guid productId, CancellationToken ct = default)
        => _context.LoanProductVersions
            .Where(v => v.LoanProductId == productId && v.Status == ProductVersionStatus.Active)
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync(ct);

    public async Task<int> GetMaxVersionNumberAsync(Guid productId, CancellationToken ct = default)
        => await _context.LoanProductVersions.Where(v => v.LoanProductId == productId).MaxAsync(v => (int?)v.VersionNumber, ct) ?? 0;

    public Task<bool> AnyVersionAsync(Guid productId, CancellationToken ct = default)
        => _context.LoanProductVersions.AnyAsync(v => v.LoanProductId == productId, ct);

    public async Task AddVersionAsync(LoanProductVersion version, CancellationToken ct = default)
        => await _context.LoanProductVersions.AddAsync(version, ct);

    public Task<ProgrammeProductMapping?> GetMappingAsync(Guid id, CancellationToken ct = default)
        => _context.ProgrammeProductMappings.FirstOrDefaultAsync(m => m.Id == id, ct);

    public Task<List<ProgrammeProductMapping>> GetMappingsAsync(string? programmeCode = null, CancellationToken ct = default)
    {
        var query = _context.ProgrammeProductMappings.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(programmeCode))
        {
            var code = ProgrammeProductMapping.NormaliseProgramme(programmeCode);
            query = query.Where(m => m.ProgrammeCode == code);
        }
        return query.OrderBy(m => m.ProgrammeCode).ThenBy(m => m.EffectiveFrom).ToListAsync(ct);
    }

    public async Task AddMappingAsync(ProgrammeProductMapping mapping, CancellationToken ct = default)
        => await _context.ProgrammeProductMappings.AddAsync(mapping, ct);

    public async Task AddChangeAsync(ProductConfigurationChange change, CancellationToken ct = default)
        => await _context.ProductConfigurationChanges.AddAsync(change, ct);

    public Task<List<ProductConfigurationChange>> GetChangesAsync(Guid? productId, int take, CancellationToken ct = default)
    {
        var query = _context.ProductConfigurationChanges.AsNoTracking();
        if (productId is { } id)
            query = query.Where(c => c.LoanProductId == id);
        return query.OrderByDescending(c => c.OccurredAt).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct);
    }

    public Task<ProductTermsException?> FindOpenExceptionAsync(Guid versionId, string actualFingerprint, CancellationToken ct = default)
        => _context.ProductTermsExceptions.FirstOrDefaultAsync(e =>
            e.LoanProductVersionId == versionId && e.ActualFingerprint == actualFingerprint && e.Status == ProductTermsExceptionStatus.Open, ct);

    public Task<List<ProductTermsException>> GetOpenExceptionsAsync(Guid? productId, CancellationToken ct = default)
    {
        var query = _context.ProductTermsExceptions.Where(e => e.Status == ProductTermsExceptionStatus.Open);
        if (productId is { } id)
            query = query.Where(e => e.LoanProductId == id);
        return query.OrderByDescending(e => e.LastSeenAt).ToListAsync(ct);
    }

    public async Task AddExceptionAsync(ProductTermsException exception, CancellationToken ct = default)
        => await _context.ProductTermsExceptions.AddAsync(exception, ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (FinancialSwitchRepository.IsConflict(ex) || IsDuplicateKey(ex))
        {
            // Nothing of the losing side may be written by a later save in this scope.
            foreach (var entry in _context.ChangeTracker.Entries()
                         .Where(e => e.Entity is LoanProductVersion or ProgrammeProductMapping or ProductConfigurationChange
                                     or ProductTermsException && e.State != EntityState.Unchanged)
                         .ToList())
                entry.State = EntityState.Detached;
            return false;
        }
    }

    /// <summary>MySQL error 1062, "Duplicate entry ... for key ...".</summary>
    private static bool IsDuplicateKey(DbUpdateException ex) =>
        ex.InnerException?.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase) == true;
}
