using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

/// <summary>
/// The CRMS's mirror of core banking for booked loans (CRMS-LR-005, LR-006, LR-010): transactions,
/// balance snapshots, nightly-debit failures, reconciliation runs and exceptions, and the servicing
/// updates raised for the portal. Every row here is either append-only or changes only a status.
/// </summary>
/// <summary>How the servicing outbox to the portal stands.</summary>
public sealed record ServicingOutboxHealth(int Waiting, DateTime? OldestWaitingSince, int GivenUp, DateTime? LastSentAt);

public interface ILoanServicingRepository
{
    /// <summary>Facilities core banking holds a loan for, whose loans may still move: the ones a
    /// reconciliation run reads.</summary>
    Task<IReadOnlyList<Guid>> GetFacilityIdsToReconcileAsync(CancellationToken ct = default);

    Task<IReadOnlyList<LoanFinancialEvent>> GetEventsAsync(Guid facilityId, CancellationToken ct = default);
    Task AddEventAsync(LoanFinancialEvent ev, CancellationToken ct = default);

    Task<LoanBalanceProjection?> GetLatestProjectionAsync(Guid facilityId, CancellationToken ct = default);
    /// <summary>The latest snapshot that has figures, for showing alongside an unavailable one.</summary>
    Task<LoanBalanceProjection?> GetLatestAvailableProjectionAsync(Guid facilityId, CancellationToken ct = default);
    Task<IReadOnlyList<LoanBalanceProjection>> GetProjectionsAsync(Guid facilityId, CancellationToken ct = default);
    Task AddProjectionAsync(LoanBalanceProjection projection, CancellationToken ct = default);
    /// <summary>When the facility's record last agreed with core banking: the latest as-of time of a clean
    /// snapshot, or null when it never has.</summary>
    Task<DateTime?> GetLastReconciledAtAsync(Guid facilityId, CancellationToken ct = default);

    Task<IReadOnlyList<ServicingDebitFailure>> GetDebitFailuresAsync(Guid facilityId, CancellationToken ct = default);
    Task<bool> DebitFailureExistsAsync(string historyKey, CancellationToken ct = default);
    Task AddDebitFailureAsync(ServicingDebitFailure failure, CancellationToken ct = default);

    Task<IReadOnlyList<ServicingReconciliationException>> GetExceptionsAsync(Guid facilityId, CancellationToken ct = default);
    Task<IReadOnlyList<ServicingReconciliationException>> GetOpenExceptionsAsync(int take, CancellationToken ct = default);
    Task AddExceptionAsync(ServicingReconciliationException exception, CancellationToken ct = default);
    /// <summary>One exception, tracked, for a person to decide on.</summary>
    Task<ServicingReconciliationException?> GetExceptionForResolutionAsync(Guid exceptionId, CancellationToken ct = default);
    /// <summary>An exception's resolution history, oldest first.</summary>
    Task<IReadOnlyList<ServicingExceptionResolutionStep>> GetResolutionStepsAsync(Guid exceptionId, CancellationToken ct = default);
    /// <summary>Saves a resolution step. False when someone else (or the nightly read) changed the
    /// exception first; nothing is written and the person is asked to reload.</summary>
    Task<bool> TrySaveExceptionAsync(CancellationToken ct = default);

    Task<ServicingReconciliationRun?> GetRunAsync(Guid runId, CancellationToken ct = default);
    Task<IReadOnlyList<ServicingReconciliationRun>> GetRecentRunsAsync(int take, CancellationToken ct = default);
    /// <summary>Whether a run started since <paramref name="since"/> is still running, on any server.</summary>
    Task<bool> IsRunInProgressAsync(DateTime since, CancellationToken ct = default);
    /// <summary>Saves a new run straight away. False when a scheduled run for the same day is already
    /// recorded (the unique index), so the caller leaves the night to whoever claimed it; false too for
    /// a manual run while another run started within <see cref="ServicingReconciliationRun.StaleAfter"/>
    /// is still running.</summary>
    Task<bool> TryStartRunAsync(ServicingReconciliationRun run, CancellationToken ct = default);

    Task<bool> PortalEventExistsAsync(string dedupKey, CancellationToken ct = default);
    Task<int> GetLatestPortalFamilyVersionAsync(Guid facilityId, ServicingPortalEventFamily family, CancellationToken ct = default);
    Task<IReadOnlyList<ServicingPortalEvent>> GetPortalEventsAsync(Guid facilityId, CancellationToken ct = default);
    Task<ServicingPortalEvent?> GetPortalEventAsync(Guid id, CancellationToken ct = default);
    Task AddPortalEventAsync(ServicingPortalEvent ev, CancellationToken ct = default);

    /// <summary>RH-SHF cases and cycles recorded as booked in core banking that have no facility record
    /// (CRMS-LR-006 L6-RECDET): their facility reference ("{case}-C{cycle}") and core banking loan id.</summary>
    Task<IReadOnlyList<(string FacilityReference, long? CbsLoanId)>> GetBookedCasesWithoutFacilityAsync(CancellationToken ct = default);
    /// <summary>Open exceptions of a type, by the thing they are about.</summary>
    Task<IReadOnlyList<ServicingReconciliationException>> GetOpenExceptionsOfTypeAsync(ServicingExceptionType type, CancellationToken ct = default);

    /// <summary>The servicing outbox to the portal (CRMS-LR-006 L6-PERF): updates waiting to go, the oldest of them,
    /// and updates the retries gave up on with no later success.</summary>
    Task<ServicingOutboxHealth> GetOutboxHealthAsync(CancellationToken ct = default);

    // Rebuilding a balance snapshot from what the CRMS holds (CRMS-LR-005 SL-API), two people.
    Task AddRebuildAsync(ProjectionRebuildRequest request, CancellationToken ct = default);
    /// <summary>One rebuild request, tracked, for a person to decide on.</summary>
    Task<ProjectionRebuildRequest?> GetRebuildAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<ProjectionRebuildRequest>> GetRebuildsAsync(Guid facilityId, CancellationToken ct = default);
    Task<IReadOnlyList<ProjectionRebuildRequest>> GetPendingRebuildsAsync(int take, CancellationToken ct = default);
}
