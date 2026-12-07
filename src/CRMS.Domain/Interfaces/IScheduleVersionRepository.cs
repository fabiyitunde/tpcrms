using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Domain.Interfaces;

/// <summary>Schedule versions and schedule amendment requests (CRMS-LR-004).</summary>
public interface IScheduleVersionRepository
{
    /// <summary>The facility's active version with its lines, tracked.</summary>
    Task<ScheduleVersion?> GetActiveAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>The facility's highest-numbered version (active, held or superseded) with its lines.</summary>
    Task<ScheduleVersion?> GetLatestAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>Every version of the facility with its lines, oldest first, untracked.</summary>
    Task<IReadOnlyList<ScheduleVersion>> GetAllAsync(Guid facilityId, CancellationToken ct = default);
    Task<ScheduleVersion?> GetByIdAsync(Guid versionId, CancellationToken ct = default);
    /// <summary>Whether a version with these exact lines is already recorded for the facility.</summary>
    Task<ScheduleVersion?> FindByLinesFingerprintAsync(Guid facilityId, string linesFingerprint, CancellationToken ct = default);
    Task<int> GetMaxVersionNumberAsync(Guid facilityId, CancellationToken ct = default);
    Task AddAsync(ScheduleVersion version, CancellationToken ct = default);

    Task<ScheduleAmendmentRequest?> GetAmendmentAsync(Guid requestId, CancellationToken ct = default);
    Task<IReadOnlyList<ScheduleAmendmentRequest>> GetAmendmentsAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>Approved amendments core banking may have applied that the CRMS has not yet read back.</summary>
    Task<IReadOnlyList<ScheduleAmendmentRequest>> GetAmendmentsAwaitingReadBackAsync(Guid facilityId, CancellationToken ct = default);
    Task AddAmendmentAsync(ScheduleAmendmentRequest request, CancellationToken ct = default);

    /// <summary>Saves. False, with nothing written, when another writer changed a version or request first
    /// (a concurrency token or the one-active-version index): the caller reloads, never overwrites.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
