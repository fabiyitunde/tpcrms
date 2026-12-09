using CRMS.Domain.Aggregates.Programmes;

namespace CRMS.Domain.Interfaces;

/// <summary>The programme adapters' records (CRMS-LR-019): participants, product policies, applications, facility mappings, the
/// integration audit and repayment attributions. Collections are loaded with split queries.</summary>
public interface IProgrammeRepository
{
    Task<ProgrammeParticipant?> GetParticipantAsync(Guid id, CancellationToken ct = default);
    Task<ProgrammeParticipant?> GetParticipantBySourceAsync(string programme, ProgrammeParticipantType type, string sourceParticipantId, CancellationToken ct = default);
    Task<ProgrammeParticipant?> GetCooperativeByRegistrationAsync(string programme, string registrationNumber, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeParticipant>> GetParticipantsAsync(string programme, ProgrammeParticipantType? type, Guid? parentId, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeParticipant>> GetParticipantsByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default);
    Task AddParticipantAsync(ProgrammeParticipant participant, CancellationToken ct = default);

    Task<ProgrammeProductPolicy?> GetPolicyAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeProductPolicy>> GetPolicyVersionsAsync(string programme, string policyCode, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeProductPolicy>> GetPoliciesAsync(string? programmeFamily, CancellationToken ct = default);
    Task AddPolicyAsync(ProgrammeProductPolicy policy, CancellationToken ct = default);

    Task<ProgrammeFinancingApplication?> GetApplicationAsync(Guid id, CancellationToken ct = default);
    Task<ProgrammeFinancingApplication?> GetApplicationBySourceAsync(string programme, string sourceApplicationId, CancellationToken ct = default);
    Task<ProgrammeFinancingApplication?> GetApplicationByCreditApprovalAsync(Guid approvalRequestId, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeFinancingApplication>> GetApplicationsAsync(string? programmeFamily, Guid? applicantId, CancellationToken ct = default);
    Task AddApplicationAsync(ProgrammeFinancingApplication application, CancellationToken ct = default);

    Task<ProgrammeFacilityMapping?> GetMappingAsync(Guid id, CancellationToken ct = default);
    Task<ProgrammeFacilityMapping?> GetMappingByFacilityAsync(Guid facilityId, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeFacilityMapping>> GetMappingsForApplicationAsync(Guid applicationId, CancellationToken ct = default);
    Task AddMappingAsync(ProgrammeFacilityMapping mapping, CancellationToken ct = default);

    Task AddAuditAsync(ProgrammeIntegrationAudit audit, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeIntegrationAudit>> GetAuditAsync(Guid? applicationId, string? sourceReference, int take, CancellationToken ct = default);

    Task<ProgrammeRepaymentAttribution?> GetAttributionAsync(string sourceKind, string sourceKey, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeRepaymentAttribution>> GetAttributionsForFacilityAsync(Guid facilityId, CancellationToken ct = default);
    Task AddAttributionAsync(ProgrammeRepaymentAttribution attribution, CancellationToken ct = default);

    // ── NAPEIFP (slice B) ──
    /// <summary>The participant of a type holding a normalised registration (an ESP's accreditation) number in the programme.</summary>
    Task<ProgrammeParticipant?> GetParticipantByRegistrationAsync(string programme, ProgrammeParticipantType type, string registrationNumber, CancellationToken ct = default);

    Task<ProgrammeAsset?> GetAssetAsync(Guid id, CancellationToken ct = default);
    Task<ProgrammeAsset?> GetAssetBySerialAsync(string programme, ProgrammeAssetType type, string serialNumber, CancellationToken ct = default);
    Task<ProgrammeAsset?> GetAssetByVirtualAccountAsync(string virtualAccountNumber, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeAsset>> GetAssetsForApplicationAsync(Guid applicationId, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeAsset>> GetAssetsAsync(string programmeFamily, CancellationToken ct = default);
    Task AddAssetAsync(ProgrammeAsset asset, CancellationToken ct = default);
    /// <summary>An asset's beneficiary history, oldest first (NAP-003, NAP-010).</summary>
    Task<IReadOnlyList<ProgrammeAssetBeneficiaryPeriod>> GetBeneficiaryHistoryAsync(Guid assetId, CancellationToken ct = default);
    Task AddBeneficiaryPeriodAsync(ProgrammeAssetBeneficiaryPeriod period, CancellationToken ct = default);

    Task<ProgrammeSubsidy?> GetSubsidyAsync(Guid id, CancellationToken ct = default);
    Task<ProgrammeSubsidy?> GetSubsidyForAssetAsync(Guid assetId, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeSubsidy>> GetSubsidiesForApplicationAsync(Guid applicationId, CancellationToken ct = default);
    Task<IReadOnlyList<ProgrammeSubsidyEntry>> GetSubsidyEntriesAsync(IEnumerable<Guid> subsidyIds, CancellationToken ct = default);
    Task<bool> SubsidyReceiptKeyExistsAsync(string receiptKey, CancellationToken ct = default);
    Task AddSubsidyAsync(ProgrammeSubsidy subsidy, CancellationToken ct = default);
    Task AddSubsidyEntryAsync(ProgrammeSubsidyEntry entry, CancellationToken ct = default);

    /// <summary>Saves; false when a unique index or concurrency token refused it (a racing duplicate), with the refused changes dropped.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct = default);
}
