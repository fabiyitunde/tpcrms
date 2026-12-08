using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

/// <summary>Where a facility's case puts it: state, LGA and branch from the case, region from the branch's place in the bank.</summary>
public sealed record PortfolioSourceAttributes(
    string? State,
    string? Lga,
    Guid? BranchId,
    string? BranchName,
    string? Region,
    string? Season,
    string? Commodity);

/// <summary>Cash received and not applied to any loan (suspense), by facility when one is named.</summary>
public sealed record PortfolioUnappliedCash(Guid? FacilityId, string Currency, decimal Amount);

/// <summary>
/// Which facility rows a portfolio read covers (CRMS-LR-017 §10). Applied in the database, on indexed columns. Every read also
/// carries the programmes the reader may see: <see cref="AllowedProgrammes"/> null means every programme.
/// </summary>
public sealed record PortfolioRowFilter(
    IReadOnlyCollection<string>? AllowedProgrammes = null,
    string? Programme = null,
    string? ProductCode = null,
    string? State = null,
    string? Lga = null,
    string? Region = null,
    Guid? BranchId = null,
    string? Season = null,
    string? Currency = null,
    string? ArrearsBucket = null,
    FacilityBorrowerType? BorrowerType = null,
    string? Borrower = null,
    CreditFacilityStatus? FacilityStatus = null,
    PortfolioExposureStatus? ExposureStatus = null,
    string? Reconciliation = null,
    FacilityTrack? Track = null,
    string? Commodity = null,
    int? MinDaysPastDue = null,
    Guid? FacilityId = null,
    string? BranchName = null)
{
    public static readonly PortfolioRowFilter All = new();
}

/// <summary>
/// Reads and writes for portfolio reporting (CRMS-LR-017). The figures it reads are the repayment module's: the facility register,
/// core banking's balances as the CRMS last read them, the mirror of core banking's transactions, reservations, postings and
/// suspense. It writes only portfolio reporting's own records: snapshots, cases, exports, grants, audit and the portal's attributes.
/// </summary>
public interface IPortfolioRepository
{
    // ── Sources ───────────────────────────────────────────────────────────────────────────────
    /// <summary>The ids of the facilities a snapshot covers: every one but those cancelled or never booked, in id order.</summary>
    Task<IReadOnlyList<Guid>> GetFacilityIdsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CreditFacility>> GetFacilitiesAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
    Task<CreditFacility?> FindFacilityAsync(Guid? facilityId, string? facilityReference, CancellationToken ct = default);
    /// <summary>Facilities linked to a loan core banking already held (historical onboarding).</summary>
    Task<HashSet<Guid>> GetLinkedFacilityIdsAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
    Task<Dictionary<Guid, LoanBalanceProjection>> GetLatestProjectionsAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
    Task<Dictionary<Guid, LoanBalanceProjection>> GetProjectionsByIdAsync(IReadOnlyCollection<Guid> projectionIds, CancellationToken ct = default);
    Task<Dictionary<Guid, List<LoanFinancialEvent>>> GetEventsAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
    Task<long?> GetMaxCbsTransactionIdAsync(CancellationToken ct = default);
    /// <summary>The CRMS references of postings that were a mixed repayment's components.</summary>
    Task<HashSet<string>> GetMixedPostingReferencesAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
    /// <summary>Repayments reserved or sent to core banking and not yet confirmed, per facility.</summary>
    Task<Dictionary<Guid, decimal>> GetPendingRecoveryAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioUnappliedCash>> GetUnappliedCashAsync(CancellationToken ct = default);
    /// <summary>Confirmed repayment postings core banking holds that the CRMS's mirror does not (the LR-013 check).</summary>
    Task<IReadOnlyList<string>> GetConfirmedPostingsMissingFromMirrorAsync(CancellationToken ct = default);
    Task<Dictionary<Guid, PortfolioSourceAttributes>> GetSourceAttributesAsync(IReadOnlyCollection<CreditFacility> facilities, CancellationToken ct = default);
    Task<Dictionary<Guid, PortfolioFacilityAttribute>> GetCurrentAttributesAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
    Task<Dictionary<Guid, (Guid? OfficerId, string? Officer)>> GetOpenCaseOfficersAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
    Task<IReadOnlyList<ServicingReconciliationException>> GetOpenExceptionsAsync(int take, CancellationToken ct = default);

    // ── Snapshots ─────────────────────────────────────────────────────────────────────────────
    Task<PortfolioReportingSnapshot?> GetSnapshotAsync(Guid id, CancellationToken ct = default);
    /// <summary>The snapshot in force: the highest complete restatement for the as-of date, or the newest as-of date when none is given.</summary>
    Task<PortfolioReportingSnapshot?> GetCurrentSnapshotAsync(DateOnly? asOf, CancellationToken ct = default);
    /// <summary>The snapshot in force for the latest as-of date on or before <paramref name="day"/>.</summary>
    Task<PortfolioReportingSnapshot?> GetSnapshotOnOrBeforeAsync(DateOnly day, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioReportingSnapshot>> GetSnapshotsAsync(int take, CancellationToken ct = default);
    /// <summary>Complete snapshots with as-of dates in the range, with their totals, oldest first.</summary>
    Task<IReadOnlyList<PortfolioReportingSnapshot>> GetCompleteSnapshotsBetweenAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<int> GetLastRestatementVersionAsync(DateOnly asOf, CancellationToken ct = default);
    /// <summary>Adds the snapshot and saves at once; false when another writer took the same as-of date and version first.</summary>
    Task<bool> TryClaimSnapshotAsync(PortfolioReportingSnapshot snapshot, CancellationToken ct = default);
    Task AddRiskRowsAsync(IEnumerable<FacilityRiskSnapshot> rows, CancellationToken ct = default);
    Task AddRecoveryRowsAsync(IEnumerable<PortfolioRecoverySnapshot> rows, CancellationToken ct = default);
    Task<IReadOnlyList<FacilityRiskSnapshot>> GetRiskRowsAsync(Guid snapshotId, PortfolioRowFilter filter, CancellationToken ct = default);
    Task<(IReadOnlyList<FacilityRiskSnapshot> Rows, int Total)> GetRiskRowsPageAsync(Guid snapshotId, PortfolioRowFilter filter, int skip, int take,
        string? sort, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioRecoverySnapshot>> GetRecoveryRowsAsync(Guid snapshotId, PortfolioRowFilter filter, CancellationToken ct = default);
    Task<IReadOnlyList<FacilityRiskSnapshot>> GetFacilityHistoryAsync(Guid facilityId, int take, CancellationToken ct = default);

    // ── Cases, grants, exports, attributes, audit ─────────────────────────────────────────────
    Task<RecoveryCase?> GetCaseAsync(Guid id, CancellationToken ct = default);
    Task<RecoveryCase?> GetOpenCaseForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    Task<IReadOnlyList<RecoveryCase>> GetCasesAsync(bool openOnly, Guid? officerId, IReadOnlyCollection<string>? allowedProgrammes, int take,
        CancellationToken ct = default);
    Task AddCaseAsync(RecoveryCase recoveryCase, CancellationToken ct = default);

    Task<IReadOnlyList<PortfolioAccessGrant>> GetActiveGrantsAsync(Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioAccessGrant>> GetGrantsAsync(bool activeOnly, CancellationToken ct = default);
    Task<PortfolioAccessGrant?> GetGrantAsync(Guid id, CancellationToken ct = default);
    Task AddGrantAsync(PortfolioAccessGrant grant, CancellationToken ct = default);

    Task AddExportAsync(PortfolioExport export, CancellationToken ct = default);
    Task<PortfolioExport?> GetExportAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioExport>> GetPendingExportsAsync(int take, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioExport>> GetExportsOfUserAsync(Guid userId, int take, CancellationToken ct = default);

    Task<PortfolioFacilityAttribute?> FindAttributeAsync(string source, string messageId, CancellationToken ct = default);
    Task<long?> GetLatestAppliedSequenceAsync(Guid facilityId, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioFacilityAttribute>> GetAttributesAsync(Guid? facilityId, int take, CancellationToken ct = default);
    Task AddAttributeAsync(PortfolioFacilityAttribute attribute, CancellationToken ct = default);

    Task AddAuditAsync(PortfolioReportingAudit audit, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioReportingAudit>> GetAuditAsync(string? reportReference, Guid? actorUserId, int take, CancellationToken ct = default);

    Task SaveAsync(CancellationToken ct = default);
    /// <summary>Saves; false when a unique index or concurrency token refused the write. Nothing of the refused change stays pending.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
    /// <summary>Stops tracking what was loaded, so a long snapshot keeps memory bounded between pages.</summary>
    void ReleaseTracked();
}
