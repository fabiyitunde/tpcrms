using CRMS.Domain.Enums;

namespace CRMS.Application.Rhshf.DTOs;

/// <summary>Row in a staff queue (Appraisal or RiskReview) — deliberately thin; the full picture
/// lives in RhshfCaseWorkspaceDto, opened when a staff member picks up a case.</summary>
public record RhshfQueueItemDto(
    string Reference,
    string CompanyName,
    decimal TotalEopValue,
    string Currency,
    int CurrentCycleNumber,
    DateTime UpdatedAt,
    CRMS.Domain.Enums.RhshfCaseStatus Status,
    CRMS.Domain.Enums.RhshfInternalStage? InternalStage,
    /// <summary>This cycle's recommended loan amount, if the Credit Officer recommended one.</summary>
    decimal? RecommendedLoanAmount = null);

/// <summary>The staff-side case review workspace (design doc Phase 4 §7) — everything a Credit
/// Officer or Risk Officer needs to make a decision: company verification data, bureau report, EOP
/// breakdown, and uploaded documents, plus this cycle's appraisal/risk-review history.</summary>
public record RhshfCaseWorkspaceDto(
    string Reference,
    Guid SubmissionId,
    RhshfCaseStatus Status,
    RhshfInternalStage? InternalStage,
    /// <summary>Where the FAC is in the profiling form, when the case is with them. Null once it
    /// has been submitted — Status/InternalStage carry the position from then on.</summary>
    RhshfProfilingStage? CurrentProfilingStage,
    int CurrentCycleNumber,
    string CompanyName,
    string RcNumber,
    string? Tin,
    string BoaAccountNumber,
    string State,
    string Lga,
    decimal TotalEopValue,
    string Currency,
    int? FarmerCount,
    List<RhshfEopLineDto> EopLines,
    RhshfBureauOutcome BureauCheckOutcome,
    int? BureauTotalLoans,
    int? BureauActiveLoans,
    int? BureauDelinquentFacilities,
    decimal? BureauTotalOutstanding,
    decimal? BureauTotalOverdue,
    string? BureauRawJson,
    List<RhshfSupportingDocumentDto> SupportingDocuments,
    List<RhshfAppraisalDto> Appraisals,
    List<RhshfRiskReviewDto> RiskReviews,
    List<RhshfRatificationDto> Ratifications,
    RhshfDecisionOutcome? DecisionOutcome,
    decimal? ApprovedAmount,
    DateTime? DecidedAt,
    string? DecidedBy,
    string? DecisionNotes,
    /// <summary>Why this case landed on the branch it did (resolved from the BOA account via
    /// Fineract at submission). Written since day one and displayed nowhere until now — staff had
    /// no way to see, or challenge, the routing decision.</summary>
    string? BranchResolutionNote,
    DateTime ReceivedAt,
    DateTime UpdatedAt,
    /// <summary>The committee tier the facility routes to, resolved from TotalEopValue against the
    /// RhshfRoutingConfig bands — available from submission, before any committee review exists, so
    /// the header/Overview can show it up front. Null only if no band matches (misconfiguration).
    /// "Regional", "Branch", etc. — the friendly label, with CommitteeTierBand carrying the range.</summary>
    string? CommitteeTier = null,
    string? CommitteeTierBand = null,
    /// <summary>Farmers the facility finances, from the approved EOPs. FarmerCount is everyone
    /// registered under the FAC, which the portal sends in its place (220 against 30 for Grandbai),
    /// so displays prefer this and fall back to FarmerCount only when no breakdown was sent.</summary>
    int? FinancedFarmerCount = null,
    /// <summary>False when the portal sent no itemised breakdown.</summary>
    bool HasItemisedFinancing = true,
    /// <summary>What the offer letter would be missing if ratified now — ratification then needs an
    /// override with a reason. Null or empty when the offer would be complete.</summary>
    List<string>? OfferGapList = null,
    /// <summary>Set when the review under way follows an amendment of the EOPs by the portal (CRMSQA#3).</summary>
    RhshfAmendmentNoticeDto? Amendment = null,
    /// <summary>An administrator withdrew the case as test data.</summary>
    bool IsTestData = false,
    string ProgrammeCode = "",
    string ProgrammeName = "",
    string SessionCode = "",
    string SessionName = "",
    /// <summary>Read from the session code; decides the tenor and grace period.</summary>
    RhshfSeason Season = RhshfSeason.Unknown,
    bool SeasonSetManually = false,
    /// <summary>The season's repayment terms as a new offer would state them. Null when the season
    /// is not known or no RH-SHF product is configured.</summary>
    string? SeasonTerms = null,
    string ContactEmail = "",
    string ContactPhone = "",
    /// <summary>The portal administrator who certified the submission, and when.</summary>
    string? CertifiedByAdmin = null,
    DateTime? CertifiedAt = null,
    /// <summary>The portal's itemised breakdown as received. Null when it sent none.</summary>
    RhshfFinancingViewDto? Financing = null,
    /// <summary>This cycle's recommended loan amount, null when the Credit Officer has not recommended one
    /// in this cycle. The case is then assessed on the EOP total.</summary>
    decimal? RecommendedLoanAmount = null)
{
    public List<string> OfferGaps => OfferGapList ?? [];

    /// <summary>The loan amount the case is assessed, routed and approved on: the recommendation, else the EOP.</summary>
    public decimal AmountUnderReview => RecommendedLoanAmount ?? TotalEopValue;

    /// <summary>The farmer count to show: financed where known, otherwise what the portal sent.</summary>
    public int? FarmersFinanced => FinancedFarmerCount ?? FarmerCount;

    /// <summary>True when the farmers the portal declared differ from the farmers the EOPs finance
    /// (220 declared against 30 financed for Grandbai), so a display can show both.</summary>
    public bool FarmerCountsDiffer =>
        FarmerCount is { } declared && FinancedFarmerCount is { } financed && declared != financed;
}

/// <summary>
/// The portal's itemised breakdown, exactly as received, for staff to read: what each EOP finances,
/// line by line, and the charges financed inside the loan. Nothing here is recomputed; the totals are
/// the portal's own, and the CRMS refused the submission had they not reconciled.
/// </summary>
public record RhshfFinancingViewDto(
    decimal? InputsTotal,
    decimal? PackagingExcessTotal,
    decimal? ChargesTotal,
    decimal? ApprovedEopTotal,
    decimal? LoanAmount,
    decimal? ExcludedFromLoan,
    List<RhshfFinancingEopViewDto> Eops,
    List<RhshfFinancingLineViewDto> Lines,
    List<RhshfFinancingChargeViewDto> Charges)
{
    /// <summary>The farmers the portal says the case finances, and how it counted them
    /// ("aggregate-sum" adds each EOP's farmers, so a farmer on two EOPs counts twice).</summary>
    public int? PortalFinancedFarmerCount { get; init; }
    public string? PortalFinancedFarmerCountBasis { get; init; }
    /// <summary>Farmers counted once however many EOPs they are on. Null until the portal sends it.</summary>
    public int? PortalDistinctFinancedFarmerCount { get; init; }

    /// <summary>The lines of one EOP, inputs before services; lines the portal sent without an EOP fall
    /// under a null id.</summary>
    public List<RhshfFinancingLineViewDto> LinesFor(Guid? eopId) => Ordered(Lines.Where(l => l.EopId == eopId));

    /// <summary>Lines whose EOP is not among <see cref="Eops"/>, so a display can still show them.</summary>
    public List<RhshfFinancingLineViewDto> UngroupedLines =>
        Ordered(Lines.Where(l => Eops.All(e => e.EopId != l.EopId)));

    private static List<RhshfFinancingLineViewDto> Ordered(IEnumerable<RhshfFinancingLineViewDto> lines) =>
        lines.OrderBy(l => l.IsService).ThenBy(l => l.Category).ThenBy(l => l.Item).ThenBy(l => l.SpecificInput).ToList();
}

public record RhshfFinancingEopViewDto(
    Guid? EopId,
    string? DisplayReference,
    string? Crop,
    string? State,
    int? Farmers,
    decimal Inputs,
    decimal PackagingExcess,
    decimal Insurance,
    decimal WorkingCapital,
    decimal TechServicesFee,
    decimal ApprovedTotal,
    decimal LoanAmount,
    DateTime? ApprovedAt,
    int? Revision,
    RhshfSnapshotHashCheck SnapshotHashCheck);

public record RhshfFinancingLineViewDto(
    Guid? EopId,
    string? Crop,
    string? Category,
    string Item,
    string? SpecificInput,
    string? Supplier,
    decimal? QuantityPerFarmer,
    string? Unit,
    decimal? UnitPrice,
    string? Basis,
    int? Farmers,
    decimal Amount,
    decimal PackagingExcess,
    bool InLoan)
{
    /// <summary>"6 Bags of 50 Kg at NGN 22,400.00 each", or null without pack detail.</summary>
    public string? PackDisplay { get; init; }
    public string? BaseUnit { get; init; }
    public decimal? ProcurementQuantity { get; init; }
    public decimal? PackagingExcessQuantity { get; init; }
    public int? PriceVersion { get; init; }
    public string? PriceVersionId { get; init; }
    public string? SupplierProductId { get; init; }
    public string? SupplierCatalogueReference { get; init; }
    public string? LineId { get; init; }

    // A service line's approved provider.
    public string? ProviderName { get; init; }
    public string? ProviderRegistrationReference { get; init; }
    public string? ProviderServiceType { get; init; }
    public decimal? ProviderRate { get; init; }
    public string? ProviderRateBasis { get; init; }
    public string? ProviderRateVersion { get; init; }
    public string? ProviderRateId { get; init; }
    public decimal? ProviderBillableQuantity { get; init; }
    public string? ProviderAssignmentId { get; init; }
    public string? ProviderAssignmentStatus { get; init; }
    /// <summary>"ASSIGNED" or "UNASSIGNED" on a service line, null otherwise.</summary>
    public string? ProviderStatus { get; init; }
    public string? ServiceInputReference { get; init; }

    /// <summary>The chosen product where one was recorded, otherwise the programme input.</summary>
    public string Description => string.IsNullOrWhiteSpace(SpecificInput) ? Item : SpecificInput;

    public bool IsService => string.Equals(Category, "Services", StringComparison.OrdinalIgnoreCase);

    /// <summary>A service line the portal says has no provider assigned yet.</summary>
    public bool ProviderUnassigned => string.Equals(ProviderStatus, "UNASSIGNED", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ProviderAssignmentStatus, "UNASSIGNED", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether there is anything beyond the main row worth expanding for.</summary>
    public bool HasDetail => PackDisplay is not null || ProcurementQuantity is not null || PriceVersion is not null
        || PriceVersionId is not null || SupplierProductId is not null || SupplierCatalogueReference is not null
        || ProviderName is not null || ProviderStatus is not null || ServiceInputReference is not null;
}

public record RhshfFinancingChargeViewDto(
    string Code,
    string Label,
    decimal? Rate,
    string? RateBasis,
    decimal Amount,
    bool InLoan);

/// <summary>What staff are told when a case's review follows an amendment of its EOPs.</summary>
public record RhshfAmendmentNoticeDto(
    DateTime AmendedAt,
    int CycleNumber,
    int ReplacedCycleNumber,
    decimal PreviousTotalEopValue,
    decimal NewTotalEopValue,
    List<string> Changes);

// Every actor-carrying DTO below gets a resolved *Name companion alongside the raw id. The id stays
// (callers still need it for "is this me?" comparisons); the name is what the UI renders. Populated
// via IUserNameResolver in the query handler — see Phase A of the RH-SHF/NAMP alignment plan.
public record RhshfAppraisalDto(int CycleNumber, Guid CreditOfficerId, string CreditOfficerName, DateTime AppraisedAt, RhshfAppraisalOutcome Outcome, string? Notes);

public record RhshfRiskReviewDto(int CycleNumber, Guid RiskOfficerId, string RiskOfficerName, DateTime ReviewedAt, RhshfRiskReviewOutcome Outcome, string? Notes);

public record RhshfRatificationDto(int CycleNumber, Guid FinalApproverId, string FinalApproverName, DateTime RatifiedAt, RhshfRatificationOutcome Outcome, decimal? ApprovedAmount, string? Notes);

public record RhshfAdvisoryDto(
    Guid Id,
    Guid RhshfCreditProfileId,
    string Status,
    decimal OverallScore,
    string OverallRating,
    string Recommendation,
    decimal? RecommendedAmount,
    string? ExecutiveSummary,
    string? StrengthsAnalysis,
    string? WeaknessesAnalysis,
    string? MitigatingFactors,
    string? KeyRisks,
    bool HasCriticalRedFlags,
    string ModelVersion,
    DateTime GeneratedAt,
    string? ErrorMessage,
    List<RhshfAdvisoryRiskScoreDto> RiskScores,
    List<string> RedFlags,
    List<string> Conditions,
    List<string> Covenants
);

public record RhshfAdvisoryRiskScoreDto(
    string Category, decimal Score, decimal Weight, decimal WeightedScore, string Rating, string Rationale,
    List<string> RedFlags, List<string> PositiveIndicators);

public record RhshfLoanAccountDto(
    long LoanId,
    string AccountNo,
    string ProductName,
    string Status,
    DateTime? DisbursementDate,
    DateTime? MaturityDate,
    decimal TotalExpectedRepayment,
    decimal TotalRepayment,
    decimal TotalOutstanding,
    decimal PrincipalDisbursed,
    decimal PrincipalPaid,
    decimal PrincipalOutstanding,
    decimal InterestCharged,
    decimal InterestPaid,
    decimal InterestOutstanding,
    decimal PenaltyChargesOutstanding,
    IReadOnlyList<RhshfLoanSchedulePeriodDto> Schedule
);

public record RhshfLoanSchedulePeriodDto(
    int Period,
    DateTime DueDate,
    decimal PrincipalDue,
    decimal PrincipalPaid,
    decimal InterestDue,
    decimal InterestPaid,
    decimal TotalDue,
    decimal TotalPaid,
    decimal TotalOutstanding,
    bool Complete,
    bool IsOverdue
);

public record RhshfPreDeploymentChecklistItemDto(
    Guid Id,
    string Title,
    string? Description,
    bool IsMandatory,
    RhshfPreDeploymentVerificationKind Kind,
    bool? IsConfirmed,
    Guid? ConfirmedByUserId,
    string? ConfirmedByName,
    DateTime? ConfirmedAt,
    string? Notes);

public record RhshfPreDeploymentChecklistTemplateDto(
    Guid Id,
    string Title,
    string? Description,
    bool IsMandatory,
    RhshfPreDeploymentVerificationKind Kind,
    int SortOrder,
    bool IsActive
);

/// <summary>Admin view of one FAC required-document rule. Category is shown but never edited
/// after creation — cases already judged against it must stay explicable.</summary>
public record RhshfDocumentRequirementDto(
    Guid Id,
    RhshfDocumentCategory Category,
    string Title,
    string? Description,
    bool IsMandatory,
    int SortOrder,
    bool IsActive,

    /// <summary>Formats this slot accepts; empty accepts anything.</summary>
    IReadOnlyList<RhshfDocumentFormat>? AllowedFormats = null,
    bool MustMatchFinancialTemplate = false,
    /// <summary>Audited accounts: years of accounts required (and files at most). Null elsewhere.</summary>
    int? YearsRequired = null
);

public record RhshfRoutingConfigDto(
    Guid Id,
    string Tier,
    decimal MinEopValue,
    decimal MaxEopValue,
    int Priority,
    bool IsActive,
    DateTime CreatedAt
);
