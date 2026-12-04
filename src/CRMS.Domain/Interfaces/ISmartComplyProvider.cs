using CRMS.Domain.Common;

namespace CRMS.Domain.Interfaces;

public interface ISmartComplyProvider
{
    #region Individual Credit Reports
    
    Task<Result<SmartComplyIndividualCreditReport>> GetFirstCentralSummaryAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyIndividualCreditReport>> GetFirstCentralFullAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyCreditScore>> GetFirstCentralScoreAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyIndividualCreditReport>> GetCreditRegistrySummaryAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyIndividualCreditReport>> GetCreditRegistryFullAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyIndividualCreditReport>> GetCreditRegistryAdvancedAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyCreditScore>> GetCRCScoreAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyIndividualCreditReport>> GetCRCHistoryAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyIndividualCreditReport>> GetCRCFullAsync(string bvn, CancellationToken ct = default);
    Task<Result<SmartComplyIndividualCreditReport>> GetCreditPremiumAsync(string bvn, CancellationToken ct = default);
    // Diagnostics: one individual pull, returned raw alongside exactly what the loan checks would read.
    // "bureau" must be one of: "crc", "first_central", "credit_registry", "premium"; "kind" is "report" or "score".
    Task<Result<SmartComplyIndividualCreditProbe>> ProbeIndividualCreditAsync(string bureau, string kind, string bvn, CancellationToken ct = default);

    #endregion
    
    #region Business Credit Reports
    
    Task<Result<SmartComplyBusinessCreditReport>> GetCRCBusinessHistoryAsync(string rcNumber, CancellationToken ct = default);
    Task<Result<SmartComplyBusinessCreditReport>> GetFirstCentralBusinessAsync(string rcNumber, CancellationToken ct = default);
    Task<Result<SmartComplyBusinessCreditReport>> GetPremiumBusinessAsync(string rcNumber, CancellationToken ct = default);
    // "bureau" must be one of: "crc", "first_central", "premium"
    Task<Result<string>> GetBusinessCreditRawJsonAsync(string bureau, string rcNumber, CancellationToken ct = default);

    #endregion

    #region Consolidated Credit Reports (one call, every bureau)

    /// <summary>
    /// SmartComply's consolidated credit API: one call asks CRC, First Central and Credit Registry and
    /// answers with a section per bureau, so no client-side bureau chain is needed. The summary
    /// product stops at totals and loan lists; the full product adds the bureau's score and the
    /// histories. Never throws for a failed call: the pull says what happened and whether
    /// SmartComply charged for it.
    /// </summary>
    Task<SmartComplyCreditPull> GetConsolidatedIndividualSummaryAsync(string bvn, CancellationToken ct = default);
    Task<SmartComplyCreditPull> GetConsolidatedIndividualFullAsync(string bvn, CancellationToken ct = default);
    /// <summary>A company by registration number (RC, BN or IT prefix; a bare number is sent as RC). CRC and First Central only.</summary>
    Task<SmartComplyCreditPull> GetConsolidatedBusinessReportAsync(string rcNumber, CancellationToken ct = default);

    #endregion

    #region Loan Fraud Check
    
    Task<Result<SmartComplyLoanFraudResult>> CheckIndividualLoanFraudAsync(SmartComplyIndividualLoanRequest request, CancellationToken ct = default);
    Task<Result<SmartComplyLoanFraudResult>> CheckBusinessLoanFraudAsync(SmartComplyBusinessLoanRequest request, CancellationToken ct = default);
    
    #endregion
    
    #region KYC/Identity Verification
    
    Task<Result<SmartComplyBvnResult>> VerifyBvnAsync(string bvn, CancellationToken ct = default);
    /// <summary>BVN advanced. SmartComply's docs list date_of_birth (yyyy-MM-dd) beside the BVN;
    /// send it when known, it is left out when null.</summary>
    Task<Result<SmartComplyBvnAdvancedResult>> VerifyBvnAdvancedAsync(string bvn, string? dateOfBirth = null, CancellationToken ct = default);
    Task<Result<SmartComplyNinResult>> VerifyNinAsync(string nin, CancellationToken ct = default);
    Task<Result<SmartComplyTinResult>> VerifyTinAsync(string tin, CancellationToken ct = default);
    /// <summary>Basic CAC lookup. SmartComply requires the registration number (digits only), the
    /// company name and the registry type (RC, BN or IT) together, the same as the advanced call.</summary>
    Task<Result<SmartComplyCacResult>> VerifyCacAsync(string rcNumber, string companyName, string companyType = "RC", CancellationToken ct = default);
    Task<Result<SmartComplyCacResult>> VerifyCacAdvancedAsync(string rcNumber, string companyName, string companyType = "RC", CancellationToken ct = default);
    Task<Result<string>> GetCacAdvancedRawJsonAsync(string rcNumber, string companyName, string companyType = "RC", CancellationToken ct = default);
    
    #endregion

    /// <summary>
    /// Whether SmartComply accepts this host's API key. Sends a bureau request with no subject in
    /// it, so nothing is looked up and nothing is billed; the answer is either "BVN is required"
    /// (key accepted) or "Authorization Failed" (key rejected). Found necessary on 2026-11-09, when
    /// one production host carried a rejected key and every NAMP bureau job it picked up failed.
    /// </summary>
    Task<SmartComplyAccessCheck> CheckAccessAsync(CancellationToken ct = default);
}

/// <summary>Outcome of <see cref="ISmartComplyProvider.CheckAccessAsync"/>.</summary>
public record SmartComplyAccessCheck(bool Accepted, string Summary, string Host, string BaseUrl, string KeyHint)
{
    public static string HintFor(string? apiKey) =>
        string.IsNullOrEmpty(apiKey) ? "(no key)" : apiKey.Length <= 6 ? "(short key)" : $"{apiKey[..3]}…{apiKey[^3..]} ({apiKey.Length} chars)";
}

#region Domain Result Records

public record SmartComplyIndividualCreditReport(
    string? Id,
    string? Bvn,
    string? Name,
    string? Phone,
    string? Gender,
    string? DateOfBirth,
    string? Address,
    string? Email,
    SmartComplyCreditSummary Summary,
    List<SmartComplyCreditor> Creditors,
    List<SmartComplyCreditEnquiry> CreditEnquiries,
    List<SmartComplyLoanPerformance> LoanPerformance,
    List<SmartComplyLoanHistory> LoanHistory,
    DateTime? SearchedDate
);

public record SmartComplyCreditSummary(
    int TotalNoOfLoans,
    int TotalNoOfInstitutions,
    int TotalNoOfActiveLoans,
    int TotalNoOfClosedLoans,
    int TotalNoOfPerformingLoans,
    int TotalNoOfDelinquentFacilities,
    decimal HighestLoanAmount,
    decimal TotalMonthlyInstallment,
    decimal TotalBorrowed,
    decimal TotalOutstanding,
    decimal TotalOverdue,
    int MaxNoOfDays,
    string? ReportOrderNumber
);

public record SmartComplyCreditor(
    string? SubscriberId,
    string? Name,
    string? Phone,
    string? Address
);

public record SmartComplyCreditEnquiry(
    string? LoanProvider,
    string? Reason,
    DateTime? Date,
    string? ContactPhone
);

public record SmartComplyLoanPerformance(
    string? LoanProvider,
    string? AccountNumber,
    decimal LoanAmount,
    decimal OutstandingBalance,
    string? Status,
    string? PerformanceStatus,
    decimal OverdueAmount,
    string? Type,
    string? LoanDuration,
    string? RepaymentFrequency,
    string? RepaymentBehavior,
    string? PaymentProfile,
    DateTime? DateAccountOpened,
    DateTime? LastUpdatedAt
);

public record SmartComplyLoanHistory(
    string? LoanProvider,
    string? LoanProviderAddress,
    string? AccountNumber,
    string? Type,
    decimal LoanAmount,
    decimal? InstallmentAmount,
    decimal OverdueAmount,
    DateTime? LastPaymentDate,
    string? LoanDuration,
    DateTime? DisbursedDate,
    DateTime? MaturityDate,
    string? PerformanceStatus,
    string? Status,
    decimal OutstandingBalance,
    string? Collateral,
    decimal CollateralValue,
    string? PaymentHistory,
    DateTime? LastUpdatedAt
);

public record SmartComplyCreditScore(
    int Score,
    string? Grade,
    string? Provider,
    DateTime? GeneratedDate
);

/// <summary>A diagnostics pull: the raw response, what the CRMS made of it, and which response
/// fields the CRMS does not read (UnreadFields) — the quick way to spot a bureau whose payload uses
/// different names from the ones the mapping expects.</summary>
public record SmartComplyIndividualCreditProbe(
    string Bureau,
    string Kind,
    string RawJson,
    SmartComplyIndividualCreditReport? Report,
    SmartComplyCreditScore? Score,
    string? ParseError,
    IReadOnlyList<string> UnreadFields
);

public record SmartComplyBusinessCreditReport(
    string? Id,
    string? BusinessRegNo,
    string? Name,
    string? Phone,
    string? DateOfRegistration,
    string? Address,
    string? Website,
    string? TaxIdentificationNumber,
    int NoOfDirectors,
    string? Industry,
    string? BusinessType,
    string? Email,
    SmartComplyBusinessCreditSummary Summary,
    DateTime? SearchedDate,
    // Per-account rows, same shapes as the individual report; null where the bureau sends none.
    List<SmartComplyLoanPerformance>? LoanPerformance = null,
    List<SmartComplyLoanHistory>? LoanHistory = null
);

public record SmartComplyBusinessCreditSummary(
    int TotalNoOfLoans,
    int TotalNoOfActiveLoans,
    int TotalNoOfClosedLoans,
    int TotalNoOfInstitutions,
    decimal TotalOverdue,
    decimal TotalBorrowed,
    decimal HighestLoanAmount,
    decimal TotalOutstanding,
    decimal TotalMonthlyInstallment,
    int TotalNoOfOverdueAccounts,
    int TotalNoOfPerformingLoans,
    int TotalNoOfDelinquentFacilities,
    string? LastReportedDate,
    string? ReportOrderNumber,
    int MaxNoOfDays = 0
);

public record SmartComplyIndividualLoanRequest(
    string FirstName,
    string LastName,
    string? OtherName,
    string DateOfBirth,
    string Gender,
    string Country,
    string? City,
    string? CurrentAddress,
    string Bvn,
    string? PhoneNumber,
    string? EmailAddress,
    string? EmploymentType,
    string? JobRole,
    string? EmployerName,
    decimal AnnualIncome,
    string? BankName,
    string? AccountNumber,
    decimal LoanAmountRequested,
    string? PurposeOfLoan,
    string LoanRepaymentDurationType,
    int LoanRepaymentDurationValue,
    bool CollateralRequired,
    decimal? CollateralValue,
    bool RunAmlCheck
);

public record SmartComplyBusinessLoanRequest(
    string BusinessName,
    string? BusinessAddress,
    string RcNumber,
    string? City,
    string Country,
    string? PhoneNumber,
    string? EmailAddress,
    decimal AnnualRevenue,
    string? BankName,
    string? AccountNumber,
    decimal LoanAmountRequested,
    string? PurposeOfLoan,
    string LoanRepaymentDurationType,
    int LoanRepaymentDurationValue,
    bool CollateralRequired,
    decimal? CollateralValue,
    bool RunAmlCheck
);

public record SmartComplyLoanFraudResult(
    int Id,
    string? ApplicantName,
    string? ApplicantIdentifier,
    bool IsIndividual,
    bool IsBusiness,
    int FraudRiskScore,
    string? Recommendation,
    string? Status,
    SmartComplyFinancialAnalysis? FinancialAnalysis,
    SmartComplyLoanFraudHistory? History,
    DateTime? DateCreated
);

public record SmartComplyFinancialAnalysis(
    SmartComplyRiskItem? IncomeStability,
    SmartComplyRiskItem? RepaymentDuration,
    SmartComplyRiskItem? CollateralCoverage,
    SmartComplyRiskItem? DebtServiceability,
    SmartComplyRiskItem? DebtToIncomeRatio
);

public record SmartComplyRiskItem(
    int RiskScore,
    string? Observation
);

public record SmartComplyLoanFraudHistory(
    int TotalNoOfLoans,
    int TotalNoOfInstitutions,
    int TotalNoOfActiveLoans,
    int TotalNoOfClosedLoans,
    int TotalNoOfPerformingLoans,
    int TotalNoOfDelinquentFacilities,
    decimal HighestLoanAmount,
    decimal TotalBorrowed,
    decimal TotalOutstanding,
    decimal TotalOverdue
);

public record SmartComplyBvnResult(
    string? FirstName,
    string? MiddleName,
    string? LastName,
    string? DateOfBirth,
    string? PhoneNumber
);

public record SmartComplyBvnAdvancedResult(
    string? Bvn,
    string? Image,
    string? Title,
    string? Gender,
    string? FirstName,
    string? MiddleName,
    string? LastName,
    string? DateOfBirth,
    string? PhoneNumber1,
    string? PhoneNumber2,
    string? MaritalStatus,
    string? StateOfOrigin,
    string? LgaOfOrigin,
    string? StateOfResidence,
    string? LgaOfResidence,
    string? ResidentialAddress,
    string? EnrollmentBank,
    string? EnrollmentBranch,
    string? RegistrationDate,
    string? LevelOfAccount,
    string? WatchListed
);

public record SmartComplyNinResult(
    string? Nin,
    string? FirstName,
    string? MiddleName,
    string? LastName,
    string? DateOfBirth,
    string? Gender,
    string? PhoneNumber,
    string? Photo
);

public record SmartComplyTinResult(
    string? TaxIdentificationNumber,
    string? TaxpayerName,
    string? CacRegNumber,
    string? TaxOffice,
    string? PhoneNumber,
    string? Email
);

public record SmartComplyCacResult(
    string? CompanyName,
    string? RcNumber,
    string? CompanyType,        // entity_type (advanced) or company_type (basic)
    string? RegistrationDate,
    string? Address,
    string? City,
    string? State,
    string? Email,
    string? Status,
    string? NatureOfBusiness,
    decimal? ShareCapital,
    long? CompanyId,            // from advanced endpoint
    /// <summary>Active directors and shareholders, one row per person. What the loan tracks import
    /// as directors.</summary>
    List<SmartComplyCacDirector> Directors,
    string? Lga = null,
    /// <summary>The branch address when the registry holds one besides the head office address.</summary>
    string? BranchAddress = null,
    /// <summary>The registry's own "number" field, kept as sent in case it differs from RcNumber.</summary>
    string? RegistrationNumberRaw = null,
    double? SearchScore = null,
    /// <summary>Every active affiliate at the registry (directors, shareholders, secretaries, persons
    /// with significant control, …), one row per person, so a case can show the whole picture.
    /// Null for answers mapped before this member existed.</summary>
    List<SmartComplyCacDirector>? Affiliates = null
);

public record SmartComplyCacDirector(
    // Identity
    long? Id,
    string? Surname,
    string? FirstName,
    string? OtherName,
    string? FullName,           // computed: "FirstName OtherName Surname" (non-null parts joined)
    // Personal
    string? Gender,
    string? DateOfBirth,
    string? Nationality,
    string? Occupation,
    // Contact
    string? Email,
    string? PhoneNumber,
    string? Address,
    string? City,
    string? State,
    string? Lga,
    // Corporate role
    string? Status,
    bool? IsChairman,
    bool? IsCorporate,
    string? DateOfAppointment,
    string? AffiliateType,      // affiliateTypeFk.name
    // Shares
    string? TypeOfShares,
    long? NumSharesAlloted,
    // Identity document
    string? IdentityNumber,
    // Country
    string? Country,            // countryFk.name
    // The rest of what the registry says about the person; all optional so older stored answers still read.
    bool? IsDesignated = null,
    string? FormerName = null,
    string? FormerSurname = null,
    string? FormerFirstName = null,
    string? FormerNationality = null,
    /// <summary>For a corporate affiliate: the company that holds the position, and its RC number.</summary>
    string? CorporationName = null,
    string? CorporateRcNumber = null,
    string? Postcode = null,
    string? StreetNumber = null,
    string? OtherDirectorshipDetails = null,
    /// <summary>Person-with-significant-control information, as the registry sent it (flattened text).</summary>
    string? PscInformation = null,
    string? FormType = null
);

#endregion
