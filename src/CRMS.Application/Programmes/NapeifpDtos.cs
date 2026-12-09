using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Application.Programmes;

// ── NAPEIFP staff intake (decision N1: ESPs and farmers do not use the portal; staff record them from the programme's own records) ──

/// <summary>An Energy Service Provider as a staff member records it, mapped to its accreditation record (NAP-001).</summary>
public sealed record NapeifpEspRequest(
    string EspId,
    string Name,
    string AccreditationNumber,
    string? AccreditationAuthority,
    string? State,
    string? Lga,
    string? BoaAccountNumber,
    string? CallbackUrl = null,
    string? SourceReference = null);

/// <summary>A farmer beneficiary under its ESP, with the eligibility the programme recorded (NAP-003). Never a borrower.</summary>
public sealed record NapeifpFarmerRequest(
    string FarmerId,
    string EspId,
    string Name,
    string? State,
    string? Lga,
    string Eligibility,
    string? EligibilityReason = null,
    string? SourceReference = null);

/// <summary>An ESP's financing application, keyed on the ESP's own application id (ADP-015). The farmers it lists are beneficiaries.</summary>
public sealed record NapeifpApplicationRequest(
    string ApplicationId,
    string EspId,
    string PolicyCode,
    decimal RequestedAmount,
    string? Currency,
    string? Season,
    string? AssetClass,
    IReadOnlyList<string>? FarmerIds,
    IReadOnlyList<ProgrammeApplicationGuaranteeMessage>? Guarantees,
    int Version = 1,
    string Programme = "NAPEIFP",
    string? CorrelationId = null);

public sealed record NapeifpAssetRequest(
    string AssetType,
    string? OtherDescription,
    string SerialNumber,
    string? Manufacturer,
    string? Model,
    decimal GrossCost,
    string? Currency,
    string? DeploymentState,
    string? DeploymentLga,
    string? DeploymentLocation,
    string? GpsCoordinates);

public sealed record NapeifpBeneficiaryRequest(Guid FarmerParticipantId, int? LeaseTermMonths, DateOnly? LeaseStartDate, decimal? LeaseInstalment);

// ── Reads ─────────────────────────────────────────────────────────────────────────────────────

public sealed record NapeifpAssetDto(
    Guid Id, Guid ApplicationId, string ApplicationReference, Guid EspParticipantId, string AssetType, string? OtherDescription, string SerialNumber,
    string Reference, string? Manufacturer, string? Model, decimal GrossCost, string Currency, string? DeploymentState, string? DeploymentLga,
    string? DeploymentLocation, string? GpsCoordinates, Guid? BeneficiaryParticipantId, string? BeneficiaryId, string LeaseStatus, int? LeaseTermMonths,
    DateOnly? LeaseStartDate, decimal? LeaseInstalment, DateOnly? OwnershipTransferredOn, string? VirtualAccountMasked, string Status,
    string? InstallationReference, DateOnly? InstalledOn, string? InstallationRecordedBy, string? InstallationVerifiedBy, string? InstallationNote,
    string RecordedBy, DateTime RecordedAt, int Version)
{
    public static NapeifpAssetDto From(ProgrammeAsset a) => new(
        a.Id, a.ApplicationId, a.ApplicationReference, a.EspParticipantId, a.AssetType.ToString(), a.OtherDescription, a.SerialNumber, a.Reference,
        a.Manufacturer, a.Model, a.GrossCost, a.Currency, a.DeploymentState, a.DeploymentLga, a.DeploymentLocation, a.GpsCoordinates,
        a.BeneficiaryParticipantId, a.BeneficiarySourceId, a.LeaseStatus.ToString(), a.LeaseTermMonths, a.LeaseStartDate, a.LeaseInstalment,
        a.OwnershipTransferredOn, CreditFacility.Mask(a.VirtualAccountNumber), a.Status.ToString(), a.InstallationReference, a.InstalledOn,
        a.InstallationRecordedBy, a.InstallationVerifiedBy, a.InstallationNote, a.RecordedBy, a.RecordedAt, a.Version);
}

public sealed record NapeifpSubsidyEntryDto(int Sequence, string EntryType, decimal EntitlementDelta, decimal ClaimedDelta, decimal ReceivedDelta,
    decimal AppliedDelta, decimal PendingDelta, string? Reference, string? Note, string Actor, DateTime OccurredAt)
{
    public static NapeifpSubsidyEntryDto From(ProgrammeSubsidyEntry e) => new(e.Sequence, e.EntryType.ToString(), e.EntitlementDelta, e.ClaimedDelta,
        e.ReceivedDelta, e.AppliedDelta, e.PendingDelta, e.Reference, e.Note, e.Actor, e.OccurredAt);
}

/// <summary>One asset's REA subsidy, each step apart (NAP-SUBSIDY). <c>HeldSeparately</c> is confirmed money never netted into the loan.</summary>
public sealed record NapeifpSubsidyDto(
    Guid Id, Guid AssetId, string AssetReference, Guid ApplicationId, string Currency, decimal GrossCost, decimal MaxPercent, decimal EntitlementPercent,
    decimal EntitlementAmount, string Conditions, string ReaApprovalReference, string EntitlementRecordedBy, string? EntitlementApprovedBy,
    string? KpiReference, DateOnly? KpiCompletedOn, string? KpiVerifiedBy, string? ClaimReference, decimal ClaimedAmount, DateOnly? ClaimedOn,
    decimal? PendingReceiptAmount, string? PendingReceiptReference, decimal ReceivedAmount, decimal HeldSeparately, decimal AppliedToPrincipal,
    decimal TreatmentPendingAmount, string? TreatmentApprovalReference, Guid? TreatmentApprovalRequestId, Guid? TreatmentInstructionId, string Status,
    int Version, IReadOnlyList<NapeifpSubsidyEntryDto> Ledger, IReadOnlyList<string> LedgerProblems)
{
    public static NapeifpSubsidyDto From(ProgrammeSubsidy s, IReadOnlyList<ProgrammeSubsidyEntry> entries) => new(
        s.Id, s.AssetId, s.AssetReference, s.ApplicationId, s.Currency, s.GrossCost, s.MaxPercent, s.EntitlementPercent, s.EntitlementAmount, s.Conditions,
        s.ReaApprovalReference, s.EntitlementRecordedBy, s.EntitlementApprovedBy, s.KpiReference, s.KpiCompletedOn, s.KpiVerifiedBy, s.ClaimReference,
        s.ClaimedAmount, s.ClaimedOn, s.PendingReceiptAmount, s.PendingReceiptReference, s.ReceivedAmount, s.HeldSeparately, s.AppliedToPrincipal,
        s.TreatmentPendingAmount, s.TreatmentApprovalReference, s.TreatmentApprovalRequestId, s.TreatmentInstructionId, s.Status.ToString(), s.Version,
        entries.Where(e => e.SubsidyId == s.Id).OrderBy(e => e.Sequence).Select(NapeifpSubsidyEntryDto.From).ToList(), s.Reconcile(entries));
}

/// <summary>What one pass of virtual-account attribution did (NAP-010, ADP-014).</summary>
public sealed record NapeifpAttributionRunDto(Guid FacilityId, string FacilityReference, int Attributed, int AlreadyAttributed, int NoAssetForAccount,
    int Mismatched, IReadOnlyList<string> Findings, int NoBeneficiaryOnValueDate = 0);

/// <summary>What NAPEIFP's reconciliation found: the shared mapping-facility-core banking checks, the subsidy ledgers, the subsidy postings
/// and the installation evidence.</summary>
public sealed record NapeifpReconciliationDto(Guid ApplicationId, string Reference, int ExceptionsOpened, IReadOnlyList<string> Findings);

/// <summary>
/// One asset in the lease-to-own report (NAP-003, LR-017 P-ATTR): the farmer's arrangement is with the ESP, so it is reported here as a
/// programme record and never counted as BOA exposure; BOA's exposure is the ESP's facility.
/// </summary>
public sealed record NapeifpLeaseToOwnLineDto(
    Guid AssetId, string AssetReference, string AssetType, string EspId, string? EspName, string? FacilityReference, string? FarmerId, string? FarmerName,
    string LeaseStatus, int? LeaseTermMonths, DateOnly? LeaseStartDate, decimal? LeaseInstalment, DateOnly? OwnershipTransferredOn, bool Installed,
    decimal GrossCost, string Currency, string? SubsidyStatus, decimal SubsidyEntitled, decimal SubsidyReceived, decimal SubsidyHeldSeparately,
    decimal SubsidyAppliedToPrincipal);

/// <summary>Per ESP: its facility (the only BOA liability) and the assets and leases it finances.</summary>
public sealed record NapeifpEspPortfolioDto(
    Guid EspParticipantId, string EspId, string EspName, IReadOnlyList<string> FacilityReferences, decimal ApprovedAmount, decimal? OutstandingFromCoreBanking,
    int Assets, int SolarIrrigationKits, int ElectricCargoTricycles, int OtherAssets, int Installed, int ActiveLeases, int OwnershipTransferred,
    decimal GrossAssetCost, decimal SubsidyEntitled, decimal SubsidyReceived, decimal SubsidyAppliedToPrincipal);

public sealed record NapeifpLeaseToOwnReportDto(DateTime AsOf, IReadOnlyList<NapeifpEspPortfolioDto> Esps, IReadOnlyList<NapeifpLeaseToOwnLineDto> Lines,
    string Note);
