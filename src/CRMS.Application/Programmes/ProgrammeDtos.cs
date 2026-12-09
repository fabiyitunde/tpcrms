using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Application.Programmes;

// ── Messages from the programme source (the RH-SHF portal for CPF) ──────────────────────────────

/// <summary>A participant as the programme source sends it (A19-COOP). <c>participantType</c> is COOPERATIVE or COOPERATIVE_MEMBER;
/// a member names its cooperative's id. Keyed on the source's own id and version, never the name.</summary>
public sealed record ProgrammeParticipantMessage(
    string Programme,
    string ParticipantType,
    string ParticipantId,
    int Version,
    string Name,
    string? CooperativeId = null,
    string? RegistrationNumber = null,
    string? RegistrationAuthority = null,
    string? State = null,
    string? Lga = null,
    string? BoaAccountNumber = null,
    string? CallbackUrl = null,
    string? SourceReference = null,
    string? Eligibility = null,
    string? EligibilityReason = null,
    string? EspId = null);

public sealed record ProgrammeApplicationMemberMessage(string MemberId, decimal RequestedAmount);

public sealed record ProgrammeApplicationGuaranteeMessage(string Kind, string Reference, string? GuarantorName = null, decimal? Amount = null,
    string? EvidenceHash = null);

/// <summary>A credit application as the programme source sends it, keyed on its own application id and version (ADP-015).</summary>
public sealed record ProgrammeApplicationMessage(
    string Programme,
    string ParticipantType,
    string ParticipantId,
    string ApplicationId,
    int Version,
    string PolicyCode,
    decimal RequestedAmount,
    string? Currency = null,
    string? Season = null,
    string? Commodity = null,
    IReadOnlyList<ProgrammeApplicationMemberMessage>? Members = null,
    IReadOnlyList<ProgrammeApplicationGuaranteeMessage>? Guarantees = null,
    string? CorrelationId = null);

/// <summary>What became of one message. <c>duplicate</c> is true when the same message was already applied and nothing changed.</summary>
public sealed record ProgrammeIntakeResultDto(string Outcome, Guid Id, string Reference, string Status, bool Duplicate);

// ── Reads ─────────────────────────────────────────────────────────────────────────────────────

public sealed record ProgrammeParticipantDto(
    Guid Id, string Programme, string ParticipantType, string ParticipantId, int Version, Guid? ParentParticipantId, string Name,
    string? RegistrationNumber, string? RegistrationAuthority, string? State, string? Lga, string? BoaAccountMasked, bool HasCoreBankingClient,
    string VerificationStatus, string? VerificationRecordedBy, string? VerificationNote, string? VerifiedBy, DateTime? VerifiedAt,
    string Eligibility, string? EligibilityReason, DateTime UpdatedAt)
{
    public static ProgrammeParticipantDto From(ProgrammeParticipant p) => new(
        p.Id, p.ProgrammeCode, p.ParticipantType.ToString(), p.SourceParticipantId, p.SourceVersion, p.ParentParticipantId, p.Name, p.RegistrationNumber,
        p.RegistrationAuthority, p.State, p.Lga, CreditFacility.Mask(p.BoaAccountNumber), p.CbsClientId is > 0, p.VerificationStatus.ToString(),
        p.VerificationRecordedBy, p.VerificationNote, p.VerifiedBy, p.VerifiedAt, p.Eligibility.ToString(), p.EligibilityReason, p.UpdatedAt);
}

/// <summary>A product policy version. It carries no interest rate: core banking's product holds the rate and method.</summary>
public sealed record ProgrammePolicyDto(
    Guid Id, string Programme, string AdapterType, string PolicyCode, int Version, string Name, Guid LoanProductId, string ProductCode,
    int CbsProductId, string BorrowerModel, string? Commodity, string? FarmingCycle, string? Season, int TenorMonths, int PrincipalGraceMonths,
    int InterestGraceMonths, string RepaymentFrequency, int? HarvestWindowFromMonth, int? HarvestWindowToMonth, string PrincipalAllocation,
    string? ApprovedCharges, IReadOnlyList<string> RepaymentChannels, bool GrainEnabled, bool GuaranteeReferencesRequired, decimal? MaxMemberSubLimit,
    string? SubsidyPolicy, string ApprovalAuthority, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Status, string MakerName,
    string? CheckerName, DateTime? DecidedAt, string? RejectionReason, DateTime? FirstUsedAt, string ApprovalReference, string Reason, int Revision,
    decimal? SubsidyMaxPercent = null, string? SubsidyTreatment = null)
{
    public static ProgrammePolicyDto From(ProgrammeProductPolicy p) => new(
        p.Id, p.ProgrammeCode, p.AdapterType.ToString(), p.PolicyCode, p.VersionNumber, p.Name, p.LoanProductId, p.ProductCode, p.CbsProductId,
        p.BorrowerModel.ToString(), p.Commodity, p.FarmingCycle, p.Season, p.TenorMonths, p.PrincipalGraceMonths, p.InterestGraceMonths,
        p.RepaymentFrequency.ToString(), p.HarvestWindowFromMonth, p.HarvestWindowToMonth, p.PrincipalAllocation.ToString(), p.ApprovedCharges,
        p.Channels, p.GrainEnabled, p.GuaranteeReferencesRequired, p.MaxMemberSubLimit, p.SubsidyPolicy, p.ApprovalAuthority, p.EffectiveFrom,
        p.EffectiveTo, p.Status.ToString(), p.MakerName, p.CheckerName, p.DecidedAt, p.RejectionReason, p.FirstUsedAt, p.ApprovalReference, p.Reason,
        p.Revision, p.SubsidyMaxPercent, p.SubsidyTreatment.ToString());
}

public sealed record ProgrammeAllocationDto(Guid Id, Guid MemberParticipantId, string MemberId, string? MemberName, int Sequence, decimal Requested,
    decimal? SubLimit, string Status, string? Eligibility);

public sealed record ProgrammeGuaranteeDto(string Kind, string Reference, string? GuarantorName, decimal? Amount, string? EvidenceHash, DateTime ReceivedAt);

/// <summary>One legal borrower's facility mapping, with the facility as the shared booking holds it and its balance as core banking last
/// gave it (null when not read or not fresh, never zero).</summary>
public sealed record ProgrammeMappingDto(
    Guid Id, string FacilityReference, string Status, bool IsUmbrella, Guid? ParentMappingId, Guid ParticipantId, string ParticipantId_Source,
    string? BorrowerName, string LegalBorrowerType, decimal Amount, string Currency, Guid? FacilityId, string? FacilityStatus, string? LoanAccountMasked,
    decimal? BookedPrincipal, decimal? Outstanding, DateTime? BalanceAsOf, string? ReconciliationStatus, Guid ApprovedOfferId, string ApprovedOfferReference,
    int PolicyVersion);

public sealed record ProgrammeApplicationDto(
    Guid Id, string Reference, string Programme, string AdapterType, string SourceApplicationId, int SourceVersion, Guid ApplicantParticipantId,
    string ApplicantId, string? ApplicantName, string PolicyCode, int PolicyVersion, Guid PolicyId, string? Season, string? Commodity,
    decimal RequestedAmount, decimal? ProposedAmount, decimal? ApprovedAmount, string Currency, string? BorrowerModel, Guid? CreditApplicationId,
    string? CreditAssessmentReference, string? CreditNote, Guid? CreditApprovalRequestId, string? CreditApprovalReference, string? CreditRaisedBy,
    DateTime? DecidedAt, string? DecisionNote, string Status, DateTime ReceivedAt, string CorrelationId, int Version,
    IReadOnlyList<ProgrammeAllocationDto> Allocations, IReadOnlyList<ProgrammeGuaranteeDto> Guarantees, IReadOnlyList<ProgrammeMappingDto> Mappings,
    IReadOnlyList<ProgrammeExceptionDto> Exceptions);

public sealed record ProgrammeExceptionDto(Guid Id, string Reference, string Type, string Severity, string Status, string Detail, DateTime FirstSeenAt,
    string FacilityReference);

public sealed record ProgrammeAuditDto(DateTime OccurredAt, string Action, string Status, string Actor, string EntityType, Guid? EntityId,
    string SourceReference, string CorrelationId, string? Detail);

/// <summary>What validating an applicant found (A19-API "validate applicant", "resolve borrower").</summary>
public sealed record ProgrammeApplicantValidationDto(
    string Programme, string ParticipantType, string ParticipantId, bool Known, bool Verified, bool MayApply, string? LegalBorrowerType,
    string? BorrowerStructure, IReadOnlyList<string> Problems);

public sealed record ProgrammeScheduleLineDto(int Period, DateOnly DueDate, decimal Principal, decimal Interest, decimal Fees, decimal Total,
    decimal BalanceAfter);

/// <summary>
/// A programme facility's schedule. Indicative (a preview core banking calculated, or the CRMS's estimate where it could not, marked as
/// such) until the loan is booked; the booked schedule is core banking's, recorded through LR-004 schedule versions. The shape checks say
/// whether core banking's product gives the policy's harvest-aligned shape (CPF-006, CPF-007).
/// </summary>
public sealed record ProgrammeSchedulePreviewDto(
    string FacilityReference, bool Indicative, bool FromCoreBanking, string Label, int CbsProductId, int TenorMonths, int PrincipalGraceMonths,
    int InterestGraceMonths, int? HarvestWindowFromMonth, int? HarvestWindowToMonth, decimal Principal, decimal TotalInterest, decimal TotalRepayment,
    IReadOnlyList<ProgrammeScheduleLineDto> Lines, bool ShapeMatchesPolicy, IReadOnlyList<string> ShapeProblems);

public sealed record ProgrammeAttributionDto(Guid Id, Guid FacilityId, string FacilityReference, string MemberId, string SourceKind, string SourceKey,
    decimal Amount, string Currency, string Method, string? Note, string AttributedBy, DateTime AttributedAt, string? AssetReference = null)
{
    public static ProgrammeAttributionDto From(ProgrammeRepaymentAttribution a) => new(a.Id, a.FacilityId, a.FacilityReference, a.MemberSourceId,
        a.SourceKind, a.SourceKey, a.Amount, a.Currency, a.Method.ToString(), a.Note, a.AttributedBy, a.AttributedAt, a.AssetReference);
}

/// <summary>What one programme reconciliation pass found (CPF-010).</summary>
public sealed record ProgrammeReconciliationDto(Guid ApplicationId, string Reference, int MappingsChecked, int ExceptionsOpened, IReadOnlyList<string> Findings);

/// <summary>A credit officer's proposal, as the staff page sends it.</summary>
public sealed record ProgrammeCreditProposalRequest(decimal ApprovedAmount, IReadOnlyList<ProgrammeSubLimitRequest>? SubLimits, Guid? CreditApplicationId,
    string? CreditAssessmentReference, string Note);

public sealed record ProgrammeSubLimitRequest(Guid MemberParticipantId, decimal SubLimit);

/// <summary>A product policy as the staff page proposes it.</summary>
public sealed record ProgrammePolicyProposalRequest(
    string Programme, string PolicyCode, string Name, Guid LoanProductId, string BorrowerModel, string? Commodity, string? FarmingCycle,
    string? Season, int TenorMonths, int PrincipalGraceMonths, int InterestGraceMonths, string RepaymentFrequency, int? HarvestWindowFromMonth,
    int? HarvestWindowToMonth, string PrincipalAllocation, string? ApprovedCharges, IReadOnlyList<string> RepaymentChannels, bool GrainEnabled,
    bool GuaranteeReferencesRequired, decimal? MaxMemberSubLimit, string? SubsidyPolicy, string ApprovalAuthority, DateOnly EffectiveFrom,
    DateOnly? EffectiveTo, string ApprovalReference, string Reason, decimal? SubsidyMaxPercent = null, string? SubsidyTreatment = null);
