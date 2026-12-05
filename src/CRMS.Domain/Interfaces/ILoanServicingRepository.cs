using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

/// <summary>
/// The CRMS's mirror of core banking for booked loans (CRMS-LR-005, LR-006, LR-010): transactions,
/// balance snapshots, nightly-debit failures, reconciliation runs and exceptions, and the servicing
/// updates raised for the portal. Every row here is either append-only or changes only a status.
/// </summary>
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

    Task<IReadOnlyList<ServicingDebitFailure>> GetDebitFailuresAsync(Guid facilityId, CancellationToken ct = default);
    Task<bool> DebitFailureExistsAsync(string historyKey, CancellationToken ct = default);
    Task AddDebitFailureAsync(ServicingDebitFailure failure, CancellationToken ct = default);

    Task<IReadOnlyList<ServicingReconciliationException>> GetExceptionsAsync(Guid facilityId, CancellationToken ct = default);
    Task<IReadOnlyList<ServicingReconciliationException>> GetOpenExceptionsAsync(int take, CancellationToken ct = default);
    Task AddExceptionAsync(ServicingReconciliationException exception, CancellationToken ct = default);

    Task<ServicingReconciliationRun?> GetRunAsync(Guid runId, CancellationToken ct = default);
    Task<IReadOnlyList<ServicingReconciliationRun>> GetRecentRunsAsync(int take, CancellationToken ct = default);
    /// <summary>Saves a new run straight away. False when a scheduled run for the same day is already
    /// recorded (the unique index), so the caller leaves the night to whoever claimed it.</summary>
    Task<bool> TryStartRunAsync(ServicingReconciliationRun run, CancellationToken ct = default);

    Task<bool> PortalEventExistsAsync(string dedupKey, CancellationToken ct = default);
    Task<int> GetLatestPortalFamilyVersionAsync(Guid facilityId, ServicingPortalEventFamily family, CancellationToken ct = default);
    Task<IReadOnlyList<ServicingPortalEvent>> GetPortalEventsAsync(Guid facilityId, CancellationToken ct = default);
    Task<ServicingPortalEvent?> GetPortalEventAsync(Guid id, CancellationToken ct = default);
    Task AddPortalEventAsync(ServicingPortalEvent ev, CancellationToken ct = default);
}
