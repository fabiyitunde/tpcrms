using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Domain.Interfaces;

public interface IFinancialSwitchRepository
{
    /// <summary>The switch with its history, tracked for change.</summary>
    Task<FinancialSwitch?> GetByNameAsync(string name, CancellationToken ct = default);
    /// <summary>The switch alone, untracked: for answering "is it on?".</summary>
    Task<FinancialSwitch?> FindStateAsync(string name, CancellationToken ct = default);
    Task<List<FinancialSwitch>> GetAllAsync(CancellationToken ct = default);
    Task<List<FinancialSwitchChange>> GetHistoryAsync(Guid switchId, int take, CancellationToken ct = default);
    Task AddAsync(FinancialSwitch sw, CancellationToken ct = default);
    /// <summary>
    /// Saves a decision on a switch. False, with nothing written, when someone else changed the switch
    /// after it was read (the revision no longer matches): two approvals of one request, for instance,
    /// where only the first may land.
    /// </summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}

public interface IServicingPolicyRepository
{
    Task<ServicingPolicyVersion?> GetByIdAsync(Guid id, CancellationToken ct = default);
    /// <summary>Every version of <paramref name="key"/>, newest first, untracked.</summary>
    Task<List<ServicingPolicyVersion>> GetVersionsAsync(string key, CancellationToken ct = default);
    /// <summary>The highest approved version of <paramref name="key"/> already in effect at <paramref name="asOf"/>.</summary>
    Task<ServicingPolicyVersion?> GetInForceAsync(string key, DateTime asOf, CancellationToken ct = default);
    /// <summary>The version currently marked Active, tracked for change.</summary>
    Task<ServicingPolicyVersion?> GetActiveAsync(string key, CancellationToken ct = default);
    Task<int> GetMaxVersionAsync(string key, CancellationToken ct = default);
    /// <summary>Every version still open (Draft or PendingApproval), across all keys.</summary>
    Task<List<ServicingPolicyVersion>> GetOpenAsync(CancellationToken ct = default);
    /// <summary>The version in force for every key, keyed by setting.</summary>
    Task<Dictionary<string, ServicingPolicyVersion>> GetAllInForceAsync(DateTime asOf, CancellationToken ct = default);
    Task AddAsync(ServicingPolicyVersion version, CancellationToken ct = default);
    /// <summary>As <see cref="IFinancialSwitchRepository.TrySaveAsync"/>; also false when two drafts
    /// claim the same version number of a setting.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
