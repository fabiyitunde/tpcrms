using CRMS.Domain.Aggregates.ProductCatalog;

namespace CRMS.Domain.Interfaces;

/// <summary>Product versions, programme mappings, their history and core banking differences (CRMS-LR-002).</summary>
public interface IProductConfigurationRepository
{
    Task<LoanProductVersion?> GetVersionAsync(Guid id, CancellationToken ct = default);
    /// <summary>Every version of a product, newest first, untracked.</summary>
    Task<List<LoanProductVersion>> GetVersionsAsync(Guid productId, CancellationToken ct = default);
    /// <summary>Every approved version of every product, untracked.</summary>
    Task<List<LoanProductVersion>> GetApprovedVersionsAsync(CancellationToken ct = default);
    /// <summary>The product's Active version, tracked for change.</summary>
    Task<LoanProductVersion?> GetActiveVersionAsync(Guid productId, CancellationToken ct = default);
    Task<int> GetMaxVersionNumberAsync(Guid productId, CancellationToken ct = default);
    Task<bool> AnyVersionAsync(Guid productId, CancellationToken ct = default);
    Task AddVersionAsync(LoanProductVersion version, CancellationToken ct = default);

    Task<ProgrammeProductMapping?> GetMappingAsync(Guid id, CancellationToken ct = default);
    /// <summary>All mappings, untracked, optionally for one programme.</summary>
    Task<List<ProgrammeProductMapping>> GetMappingsAsync(string? programmeCode = null, CancellationToken ct = default);
    Task AddMappingAsync(ProgrammeProductMapping mapping, CancellationToken ct = default);

    Task AddChangeAsync(ProductConfigurationChange change, CancellationToken ct = default);
    /// <summary>History, newest first; for one product, or all when null.</summary>
    Task<List<ProductConfigurationChange>> GetChangesAsync(Guid? productId, int take, CancellationToken ct = default);

    /// <summary>The open exception for this version and these core banking terms, tracked.</summary>
    Task<ProductTermsException?> FindOpenExceptionAsync(Guid versionId, string actualFingerprint, CancellationToken ct = default);
    /// <summary>Open exceptions, tracked; for one product, or all when null.</summary>
    Task<List<ProductTermsException>> GetOpenExceptionsAsync(Guid? productId, CancellationToken ct = default);
    Task AddExceptionAsync(ProductTermsException exception, CancellationToken ct = default);

    /// <summary>
    /// Saves. False, with nothing written, when another decision changed a row first (revision), or a
    /// unique index refused it (two makers taking the same version number, a second Active version, a
    /// second open change).
    /// </summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
