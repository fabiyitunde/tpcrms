using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

/// <summary>Historical FAC onboarding (CRMS-LR-015): the onboarding cases, their snapshots, certifications, audit, source
/// claims and the portal's evidence packs.</summary>
public interface IHistoricalOnboardingRepository
{
    Task<HistoricalFacilityOnboarding?> GetAsync(Guid id, CancellationToken ct = default);
    Task<HistoricalFacilityOnboarding?> GetByReferenceAsync(string reference, CancellationToken ct = default);
    Task<HistoricalFacilityOnboarding?> GetByCbsLoanIdAsync(long cbsLoanId, CancellationToken ct = default);
    Task<HistoricalFacilityOnboarding?> GetByCaseAsync(Guid sourceId, int cycle, CancellationToken ct = default);
    Task<IReadOnlyList<HistoricalFacilityOnboarding>> GetBySourceAsync(Guid sourceId, CancellationToken ct = default);
    /// <summary>The onboardings of one FAC, in one season and programme when given. Matched on the FAC id only, never a name.</summary>
    Task<IReadOnlyList<HistoricalFacilityOnboarding>> GetByFacAsync(string facId, string? season, string? programme, CancellationToken ct = default);
    Task<IReadOnlyList<HistoricalFacilityOnboarding>> ListAsync(HistoricalOnboardingStatus? status, int take, CancellationToken ct = default);
    Task AddAsync(HistoricalFacilityOnboarding onboarding, CancellationToken ct = default);

    Task<HistoricalFinancialSnapshot?> GetSnapshotAsync(Guid snapshotId, CancellationToken ct = default);
    Task<IReadOnlyList<HistoricalFinancialSnapshot>> GetSnapshotsAsync(Guid onboardingId, CancellationToken ct = default);
    Task AddSnapshotAsync(HistoricalFinancialSnapshot snapshot, CancellationToken ct = default);

    Task<OpeningBalanceCertification?> GetCertificationAsync(Guid id, CancellationToken ct = default);
    Task<OpeningBalanceCertification?> GetCertificationByApprovalAsync(Guid approvalRequestId, CancellationToken ct = default);
    Task<IReadOnlyList<OpeningBalanceCertification>> GetCertificationsAsync(Guid onboardingId, CancellationToken ct = default);
    Task AddCertificationAsync(OpeningBalanceCertification certification, CancellationToken ct = default);

    Task<IReadOnlyList<HistoricalOnboardingAudit>> GetAuditAsync(Guid onboardingId, CancellationToken ct = default);
    Task AddAuditAsync(HistoricalOnboardingAudit audit, CancellationToken ct = default);

    /// <summary>Who has claimed each of these source records, if anyone.</summary>
    Task<IReadOnlyList<HistoricalSourceClaim>> GetClaimsAsync(string sourceSystem, IReadOnlyCollection<string> sourceRecordIds, CancellationToken ct = default);
    Task AddClaimAsync(HistoricalSourceClaim claim, CancellationToken ct = default);

    Task<HistoricalEvidencePack?> GetPackAsync(Guid id, CancellationToken ct = default);
    Task<HistoricalEvidencePack?> GetPackBySourceIdAsync(string source, string packId, CancellationToken ct = default);
    Task AddPackAsync(HistoricalEvidencePack pack, CancellationToken ct = default);
    /// <summary>The latest pack received for a FAC, season and programme (matched on those ids only).</summary>
    Task<HistoricalEvidencePack?> GetLatestPackAsync(string facId, string season, string programme, CancellationToken ct = default);

    /// <summary>The register's exceptions about one onboarding (subject key HIST:{onboarding id}:...), whatever facility they sit on.</summary>
    Task<IReadOnlyList<ServicingReconciliationException>> GetExceptionsAsync(Guid onboardingId, CancellationToken ct = default);

    /// <summary>Saves; false when a unique index or a concurrency token lost a race (nothing of this save is written).</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
