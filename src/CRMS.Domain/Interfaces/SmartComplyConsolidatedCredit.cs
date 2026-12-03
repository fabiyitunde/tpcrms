using CRMS.Domain.Enums;

namespace CRMS.Domain.Interfaces;

// SmartComply's consolidated credit API (/api/v2/credit/...), reviewed and live-tested on
// 30 November 2026. One call asks every bureau at once and answers with one section per bureau;
// SmartComply charges per call whatever the bureaus said, and per-bureau figures all share one
// layout, so these records replace the per-bureau field names of the older reports. The older
// per-bureau endpoints stay available until SmartComply retires them, so both shapes coexist.

/// <summary>Which consolidated product a call asked for.</summary>
public enum SmartComplyCreditProduct
{
    /// <summary>Totals and, where the bureau gives them, loan lists. No score or histories.</summary>
    IndividualSummary,
    /// <summary>Loan lists plus score, guarantors and address, phone and identification history.</summary>
    IndividualFull,
    /// <summary>A company by registration number. CRC and First Central only.</summary>
    Business
}

/// <summary>What one bureau said inside a consolidated report.</summary>
public enum SmartComplyBureauStatus
{
    /// <summary>The bureau answered with a file.</summary>
    Ok,
    /// <summary>The bureau answered and holds no file for this subject.</summary>
    NoRecord,
    /// <summary>The bureau did not answer, so nothing is known either way.</summary>
    Unavailable
}

/// <summary>An amount in the currency the bureau reported it in. Loans can be in foreign currency,
/// so amounts from different loans are only added together when their currencies match.</summary>
public sealed record SmartComplyMoney(decimal Amount, string Currency);

public sealed record SmartComplyBureauTotals(
    int? Loans,
    int? Institutions,
    int? ActiveLoans,
    int? ClosedLoans,
    int? PerformingLoans,
    int? DelinquentFacilities,
    int? OverdueAccounts,
    SmartComplyMoney? Borrowed,
    SmartComplyMoney? Outstanding,
    SmartComplyMoney? Overdue,
    SmartComplyMoney? HighestLoan,
    SmartComplyMoney? MonthlyInstalment,
    int? MaxDaysOverdue,
    int? Judgements,
    SmartComplyMoney? JudgementAmount,
    DateOnly? LastJudgementDate,
    int? DishonouredCheques,
    SmartComplyMoney? DishonouredAmount,
    DateOnly? LastDishonouredDate,
    string? Rating);

public sealed record SmartComplyEnquiryCounts(int? Last3Months, int? Last12Months, int? Last36Months);

/// <summary>One month of a loan's repayment record. Codes are the bureau's own.</summary>
public sealed record SmartComplyPaymentMonth(int Position, string? Month, string? Code);

public sealed record SmartComplyBureauLoan(
    string? Lender,
    string? LenderAddress,
    string? AccountNumber,
    string? Type,
    SmartComplyMoney? Amount,
    SmartComplyMoney? Outstanding,
    SmartComplyMoney? Overdue,
    SmartComplyMoney? Instalment,
    SmartComplyMoney? WrittenOff,
    string? Status,
    string? PerformanceStatus,
    int? DaysOverdue,
    DateOnly? DisbursedDate,
    DateOnly? MaturityDate,
    DateOnly? LastPaymentDate,
    DateOnly? LastUpdated,
    DateOnly? ReportedDate,
    string? Duration,
    string? RepaymentFrequency,
    string? Collateral,
    SmartComplyMoney? CollateralValue,
    string? Guarantor,
    string? Purpose,
    string? Reason,
    string? Ranking,
    IReadOnlyList<SmartComplyPaymentMonth> PaymentHistory,
    /// <summary>One character per month, newest first, when the bureau gives the record that way.</summary>
    string? PaymentProfile);

public sealed record SmartComplyBureauLoanPerformance(
    string? Lender,
    string? AccountNumber,
    string? Type,
    SmartComplyMoney? Amount,
    SmartComplyMoney? Outstanding,
    SmartComplyMoney? Overdue,
    SmartComplyMoney? MonthlyInstalment,
    string? Status,
    string? PerformanceStatus,
    DateOnly? DateOpened,
    DateOnly? LastUpdated,
    string? Duration,
    string? RepaymentFrequency,
    string? RepaymentBehaviour,
    string? PaymentProfile,
    int? LoanCount,
    int? PerformingCount,
    int? NonPerformingCount);

public sealed record SmartComplyBureauEnquiry(
    string? Lender, string? Reason, string? LoanType, string? InstitutionType, DateOnly? EnquiryDate, string? ContactPhone);

public sealed record SmartComplyBureauCreditor(string? SubscriberId, string? Name, string? Phone, string? Address);

public sealed record SmartComplyEmployment(string? Employer, string? Occupation, string? Address, DateOnly? ReportedDate);

public sealed record SmartComplyAccountTypeCount(string Type, int? Good, int? Bad);

public sealed record SmartComplyScoreFactor(string Name, int? Score, int? OutOf);

/// <summary>A bureau's own score. Each bureau has its own model and scale, so two bureaus' scores
/// are never compared or added; the model name travels with the value.</summary>
public sealed record SmartComplyBureauScore(
    int? Value, string Model, string? Rating, DateOnly? ScoreDate, string? Reasons, IReadOnlyList<SmartComplyScoreFactor> Factors);

public sealed record SmartComplyGuarantor(string? Name, string? Gender, DateOnly? DateOfBirth, string? Phone, string? Address);

public sealed record SmartComplyAddressRecord(string? Address, string? Type, DateOnly? UpdatedDate);

public sealed record SmartComplyPhoneRecord(string? Number, string? Type, DateOnly? UpdatedDate);

public sealed record SmartComplyIdentityDocument(string? Number, string? Type, DateOnly? UpdatedDate);

public sealed record SmartComplyBureauDirector(string? Name, DateOnly? DateOfBirth, DateOnly? AppointedDate);

public sealed record SmartComplyProfileIndicator(string Code, string? Description, string? Value);

/// <summary>Who the report is about, as the bureaus know them. Individual reports fill the BVN and
/// personal fields; company reports fill the registration number and company fields.</summary>
public sealed record SmartComplyReportSubject(
    string? Bvn,
    string? RegistrationNumber,
    string? Name,
    string? Gender,
    DateOnly? DateOfBirth,
    DateOnly? RegistrationDate,
    string? BusinessType,
    string? Industry,
    string? TaxId,
    string? Website,
    string? Phone,
    string? Email,
    string? Address);

/// <summary>
/// One bureau's part of a consolidated report. Which fields are filled depends on
/// <see cref="Detail"/>: "totals" carries only <see cref="Totals"/> and <see cref="EnquiryCounts"/>;
/// "loans" adds the loan lists, enquiries and creditors; "full" adds the score and the histories.
/// An empty list or a null therefore means "not part of this section", never "the subject has none".
/// </summary>
public sealed record SmartComplyBureauSection(
    CreditBureauProvider Bureau,
    /// <summary>The bureau exactly as SmartComply named it, kept in case a bureau we do not know appears.</summary>
    string BureauName,
    SmartComplyBureauStatus Status,
    string? Detail,
    DateTime? RetrievedAt,
    bool? HasCreditHistory,
    DateOnly? LastReported,
    SmartComplyBureauTotals? Totals,
    SmartComplyEnquiryCounts? EnquiryCounts,
    IReadOnlyList<SmartComplyBureauLoan> Loans,
    IReadOnlyList<SmartComplyBureauLoanPerformance> LoanPerformance,
    IReadOnlyList<SmartComplyBureauEnquiry> Enquiries,
    IReadOnlyList<SmartComplyBureauCreditor> Creditors,
    IReadOnlyList<SmartComplyEmployment> EmploymentHistory,
    IReadOnlyList<SmartComplyAccountTypeCount> AccountTypeCounts,
    SmartComplyBureauScore? Score,
    IReadOnlyList<SmartComplyGuarantor> Guarantors,
    IReadOnlyList<SmartComplyAddressRecord> AddressHistory,
    IReadOnlyList<SmartComplyPhoneRecord> PhoneHistory,
    IReadOnlyList<SmartComplyIdentityDocument> IdentificationHistory,
    IReadOnlyList<SmartComplyBureauDirector> Directors,
    IReadOnlyList<SmartComplyProfileIndicator> ProfileIndicators,
    string? HighestDelinquencyRating,
    /// <summary>This section exactly as SmartComply sent it.</summary>
    string RawJson);

/// <summary>A consolidated credit report: one call, every bureau.</summary>
public sealed record SmartComplyConsolidatedCreditReport(
    string ReportId,
    SmartComplyCreditProduct Product,
    int SchemaVersion,
    /// <summary>"complete" or "partial". Partial means at least one bureau did not answer.</summary>
    string ReportStatus,
    bool? HasCreditHistory,
    DateTime RetrievedAt,
    /// <summary>The bureau's own enquiry date, when it gives one. SmartComply serves stored bureau
    /// results rather than running a fresh enquiry on every call (confirmed 2 December 2026), so this,
    /// not <see cref="RetrievedAt"/>, says how old the information is.</summary>
    DateTime? SearchedAt,
    IReadOnlyList<string> Warnings,
    SmartComplyReportSubject Subject,
    IReadOnlyList<SmartComplyBureauSection> Sections)
{
    public bool Partial => string.Equals(ReportStatus, "partial", StringComparison.OrdinalIgnoreCase);

    /// <summary>The bureaus that answered with a file, in SmartComply's order (CRC, First Central, Credit Registry).</summary>
    public IReadOnlyList<SmartComplyBureauSection> Answered => Sections.Where(s => s.Status == SmartComplyBureauStatus.Ok).ToList();

    /// <summary>Every bureau answered, and none holds a file. The one reading that means "no record".</summary>
    public bool AllNoRecord => Sections.Count > 0 && Sections.All(s => s.Status == SmartComplyBureauStatus.NoRecord);

    /// <summary>No bureau produced a file, whether because it holds none or because it did not answer.</summary>
    public bool NoneAnswered => Sections.All(s => s.Status != SmartComplyBureauStatus.Ok);

    /// <summary>
    /// No bureau produced a file, at least one searched and holds none, and the rest did not answer.
    /// The case reads this as "no record", with the bureaus that did not answer named in a warning:
    /// every bureau that was heard said no, SmartComply's own has_credit_history is false, and failing
    /// the check would only have the case re-run (and pay again for) a call whose answer will not
    /// change until the silent bureau is back. Weaker than <see cref="AllNoRecord"/>, which needs
    /// every bureau to have answered.
    /// </summary>
    public bool NoRecordWhereAnswered => NoneAnswered && Sections.Any(s => s.Status == SmartComplyBureauStatus.NoRecord);

    /// <summary>The bureaus that searched and hold no file.</summary>
    public IReadOnlyList<string> NoRecordBureaus =>
        Sections.Where(s => s.Status == SmartComplyBureauStatus.NoRecord).Select(s => s.BureauName).ToList();

    public IReadOnlyList<string> UnavailableBureaus =>
        Sections.Where(s => s.Status == SmartComplyBureauStatus.Unavailable).Select(s => s.BureauName).ToList();

    public SmartComplyBureauSection? Section(CreditBureauProvider bureau) => Sections.FirstOrDefault(s => s.Bureau == bureau);
}

/// <summary>
/// The outcome of one consolidated credit call, success or not. Returned instead of a bare result
/// because two things about the call matter besides the report: what SmartComply charges for, and
/// why a call failed. SmartComply charges for every HTTP 200, including a report in which every
/// bureau says "no record", and for nothing else; a 404 for an unknown BVN is free.
/// </summary>
public sealed record SmartComplyCreditPull(
    SmartComplyCreditProduct Product,
    /// <summary>Null when SmartComply could not be reached at all.</summary>
    int? HttpStatus,
    SmartComplyConsolidatedCreditReport? Report,
    /// <summary>SmartComply's error_code, or one of ours: "throttled", "timeout", "connection_error",
    /// "unreadable_response", "key_rejected", "bureau_unavailable", "http_NNN".</summary>
    string? ErrorCode,
    /// <summary>Why the call did not deliver a report, in words a case officer can read. Null on success.</summary>
    string? ErrorMessage,
    /// <summary>The body exactly as received, whatever the status.</summary>
    string? RawJson,
    int DurationMs,
    /// <summary>SmartComply's x-request-id, which their support can trace.</summary>
    string? RequestId)
{
    /// <summary>What SmartComply charges for: any HTTP 200.</summary>
    public bool Billed => HttpStatus == 200;

    /// <summary>A report was received and read.</summary>
    public bool Delivered => Report is not null;

    /// <summary>No bureau recognises the subject at all. Not charged.</summary>
    public bool NotFound => ErrorCode is "bvn_not_found" or "registration_number_not_found";

    public bool KeyRejected => ErrorCode is "invalid_api_key" or "missing_api_key" or "api_key_disabled" or "key_rejected";

    public bool WalletShortfall => ErrorCode == "insufficient_funds";

    /// <summary>Worth trying again later without changing anything.</summary>
    public bool Retryable => ErrorCode is "lookup_in_progress" or "bureau_unavailable" or "bureau_error" or "throttled" or "timeout" or "connection_error";
}
