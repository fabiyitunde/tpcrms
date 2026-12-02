using System.Text.Json;
using System.Text.Json.Serialization;

namespace CRMS.Infrastructure.ExternalServices.SmartComply;

// Wire layout of SmartComply's consolidated credit API (/api/v2/credit/...), schema_version 1, as
// documented at docs.smartcomply.com/v3/credit and confirmed against live answers on 30 November
// 2026. Every date is kept as text and parsed in the mapper, because the bureaus are not consistent
// about formats and a bad date must never sink a billed report. Amounts arrive as decimal strings
// inside a money object. The same envelope carries errors: status "failed", error_code, message.

internal sealed class ConsolidatedEnvelope
{
    [JsonPropertyName("status")] public string? Status { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("error_code")] public string? ErrorCode { get; set; }
    /// <summary>Only on HTTP 429, whose body is {"detail": "Request was throttled. ..."}.</summary>
    [JsonPropertyName("detail")] public string? Detail { get; set; }
    [JsonPropertyName("data")] public ConsolidatedReportData? Data { get; set; }
}

internal sealed class ConsolidatedReportData
{
    [JsonPropertyName("report_id")] public string? ReportId { get; set; }
    [JsonPropertyName("product")] public string? Product { get; set; }
    [JsonPropertyName("schema_version")] public int? SchemaVersion { get; set; }
    [JsonPropertyName("report_status")] public string? ReportStatus { get; set; }
    [JsonPropertyName("has_credit_history")] public bool? HasCreditHistory { get; set; }
    [JsonPropertyName("retrieved_at")] public string? RetrievedAt { get; set; }
    [JsonPropertyName("searched_at")] public string? SearchedAt { get; set; }
    [JsonPropertyName("warnings")] public List<string>? Warnings { get; set; }
    [JsonPropertyName("subject")] public ConsolidatedSubject? Subject { get; set; }
    [JsonPropertyName("bureaus")] public List<ConsolidatedSection>? Bureaus { get; set; }
}

/// <summary>Individual and company subjects share one class; each fills its own fields.</summary>
internal sealed class ConsolidatedSubject
{
    [JsonPropertyName("bvn")] public string? Bvn { get; set; }
    [JsonPropertyName("registration_number")] public string? RegistrationNumber { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("gender")] public string? Gender { get; set; }
    [JsonPropertyName("date_of_birth")] public string? DateOfBirth { get; set; }
    [JsonPropertyName("registration_date")] public string? RegistrationDate { get; set; }
    [JsonPropertyName("business_type")] public string? BusinessType { get; set; }
    [JsonPropertyName("industry")] public string? Industry { get; set; }
    [JsonPropertyName("tax_id")] public string? TaxId { get; set; }
    [JsonPropertyName("website")] public string? Website { get; set; }
    [JsonPropertyName("phone")] public string? Phone { get; set; }
    [JsonPropertyName("email")] public string? Email { get; set; }
    [JsonPropertyName("address")] public string? Address { get; set; }
}

internal sealed class ConsolidatedSection
{
    [JsonPropertyName("bureau")] public string? Bureau { get; set; }
    [JsonPropertyName("status")] public string? Status { get; set; }
    [JsonPropertyName("detail")] public string? Detail { get; set; }
    [JsonPropertyName("retrieved_at")] public string? RetrievedAt { get; set; }
    [JsonPropertyName("has_credit_history")] public bool? HasCreditHistory { get; set; }
    [JsonPropertyName("last_reported")] public string? LastReported { get; set; }
    [JsonPropertyName("totals")] public ConsolidatedTotals? Totals { get; set; }
    [JsonPropertyName("enquiry_counts")] public ConsolidatedEnquiryCounts? EnquiryCounts { get; set; }
    [JsonPropertyName("loans")] public List<ConsolidatedLoan>? Loans { get; set; }
    [JsonPropertyName("loan_performance")] public List<ConsolidatedLoanPerformance>? LoanPerformance { get; set; }
    [JsonPropertyName("enquiries")] public List<ConsolidatedEnquiry>? Enquiries { get; set; }
    [JsonPropertyName("creditors")] public List<ConsolidatedCreditor>? Creditors { get; set; }
    [JsonPropertyName("employment_history")] public List<ConsolidatedEmployment>? EmploymentHistory { get; set; }
    [JsonPropertyName("account_type_counts")] public List<ConsolidatedAccountTypeCount>? AccountTypeCounts { get; set; }
    [JsonPropertyName("score")] public ConsolidatedScore? Score { get; set; }
    [JsonPropertyName("guarantors")] public List<ConsolidatedGuarantor>? Guarantors { get; set; }
    [JsonPropertyName("address_history")] public List<ConsolidatedAddressRecord>? AddressHistory { get; set; }
    [JsonPropertyName("phone_history")] public List<ConsolidatedPhoneRecord>? PhoneHistory { get; set; }
    [JsonPropertyName("identification_history")] public List<ConsolidatedIdentityDocument>? IdentificationHistory { get; set; }
    // Company sections only
    [JsonPropertyName("directors")] public List<ConsolidatedDirector>? Directors { get; set; }
    [JsonPropertyName("profile_indicators")] public List<ConsolidatedProfileIndicator>? ProfileIndicators { get; set; }
    [JsonPropertyName("highest_delinquency_rating")] public string? HighestDelinquencyRating { get; set; }
}

internal sealed class ConsolidatedMoney
{
    [JsonPropertyName("amount")] public string? Amount { get; set; }
    [JsonPropertyName("currency")] public string? Currency { get; set; }
}

internal sealed class ConsolidatedTotals
{
    [JsonPropertyName("loans")] public int? Loans { get; set; }
    [JsonPropertyName("institutions")] public int? Institutions { get; set; }
    [JsonPropertyName("active_loans")] public int? ActiveLoans { get; set; }
    [JsonPropertyName("closed_loans")] public int? ClosedLoans { get; set; }
    [JsonPropertyName("performing_loans")] public int? PerformingLoans { get; set; }
    [JsonPropertyName("delinquent_facilities")] public int? DelinquentFacilities { get; set; }
    [JsonPropertyName("overdue_accounts")] public int? OverdueAccounts { get; set; }
    [JsonPropertyName("borrowed")] public ConsolidatedMoney? Borrowed { get; set; }
    [JsonPropertyName("outstanding")] public ConsolidatedMoney? Outstanding { get; set; }
    [JsonPropertyName("overdue")] public ConsolidatedMoney? Overdue { get; set; }
    [JsonPropertyName("highest_loan")] public ConsolidatedMoney? HighestLoan { get; set; }
    [JsonPropertyName("monthly_instalment")] public ConsolidatedMoney? MonthlyInstalment { get; set; }
    [JsonPropertyName("max_days_overdue")] public int? MaxDaysOverdue { get; set; }
    [JsonPropertyName("judgements")] public int? Judgements { get; set; }
    [JsonPropertyName("judgement_amount")] public ConsolidatedMoney? JudgementAmount { get; set; }
    [JsonPropertyName("last_judgement_date")] public string? LastJudgementDate { get; set; }
    [JsonPropertyName("dishonoured_cheques")] public int? DishonouredCheques { get; set; }
    [JsonPropertyName("dishonoured_amount")] public ConsolidatedMoney? DishonouredAmount { get; set; }
    [JsonPropertyName("last_dishonoured_date")] public string? LastDishonouredDate { get; set; }
    [JsonPropertyName("rating")] public string? Rating { get; set; }
}

internal sealed class ConsolidatedEnquiryCounts
{
    [JsonPropertyName("last_3_months")] public int? Last3Months { get; set; }
    [JsonPropertyName("last_12_months")] public int? Last12Months { get; set; }
    [JsonPropertyName("last_36_months")] public int? Last36Months { get; set; }
}

internal sealed class ConsolidatedPaymentMonth
{
    [JsonPropertyName("position")] public int? Position { get; set; }
    [JsonPropertyName("month")] public string? Month { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
}

internal sealed class ConsolidatedLoan
{
    [JsonPropertyName("lender")] public string? Lender { get; set; }
    [JsonPropertyName("lender_address")] public string? LenderAddress { get; set; }
    [JsonPropertyName("account_number")] public string? AccountNumber { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("amount")] public ConsolidatedMoney? Amount { get; set; }
    [JsonPropertyName("outstanding")] public ConsolidatedMoney? Outstanding { get; set; }
    [JsonPropertyName("overdue")] public ConsolidatedMoney? Overdue { get; set; }
    [JsonPropertyName("instalment")] public ConsolidatedMoney? Instalment { get; set; }
    [JsonPropertyName("written_off")] public ConsolidatedMoney? WrittenOff { get; set; }
    [JsonPropertyName("status")] public string? Status { get; set; }
    [JsonPropertyName("performance_status")] public string? PerformanceStatus { get; set; }
    [JsonPropertyName("days_overdue")] public int? DaysOverdue { get; set; }
    [JsonPropertyName("disbursed_date")] public string? DisbursedDate { get; set; }
    [JsonPropertyName("maturity_date")] public string? MaturityDate { get; set; }
    [JsonPropertyName("last_payment_date")] public string? LastPaymentDate { get; set; }
    [JsonPropertyName("last_updated")] public string? LastUpdated { get; set; }
    [JsonPropertyName("reported_date")] public string? ReportedDate { get; set; }
    [JsonPropertyName("duration")] public string? Duration { get; set; }
    [JsonPropertyName("repayment_frequency")] public string? RepaymentFrequency { get; set; }
    [JsonPropertyName("collateral")] public string? Collateral { get; set; }
    [JsonPropertyName("collateral_value")] public ConsolidatedMoney? CollateralValue { get; set; }
    [JsonPropertyName("guarantor")] public string? Guarantor { get; set; }
    [JsonPropertyName("purpose")] public string? Purpose { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("ranking")] public string? Ranking { get; set; }
    [JsonPropertyName("payment_history")] public List<ConsolidatedPaymentMonth>? PaymentHistory { get; set; }
    [JsonPropertyName("payment_profile")] public string? PaymentProfile { get; set; }
}

internal sealed class ConsolidatedLoanPerformance
{
    [JsonPropertyName("lender")] public string? Lender { get; set; }
    [JsonPropertyName("account_number")] public string? AccountNumber { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("amount")] public ConsolidatedMoney? Amount { get; set; }
    [JsonPropertyName("outstanding")] public ConsolidatedMoney? Outstanding { get; set; }
    [JsonPropertyName("overdue")] public ConsolidatedMoney? Overdue { get; set; }
    [JsonPropertyName("monthly_instalment")] public ConsolidatedMoney? MonthlyInstalment { get; set; }
    [JsonPropertyName("status")] public string? Status { get; set; }
    [JsonPropertyName("performance_status")] public string? PerformanceStatus { get; set; }
    [JsonPropertyName("date_opened")] public string? DateOpened { get; set; }
    [JsonPropertyName("last_updated")] public string? LastUpdated { get; set; }
    [JsonPropertyName("duration")] public string? Duration { get; set; }
    [JsonPropertyName("repayment_frequency")] public string? RepaymentFrequency { get; set; }
    [JsonPropertyName("repayment_behaviour")] public string? RepaymentBehaviour { get; set; }
    [JsonPropertyName("payment_profile")] public string? PaymentProfile { get; set; }
    [JsonPropertyName("loan_count")] public int? LoanCount { get; set; }
    [JsonPropertyName("performing_count")] public int? PerformingCount { get; set; }
    [JsonPropertyName("non_performing_count")] public int? NonPerformingCount { get; set; }
}

internal sealed class ConsolidatedEnquiry
{
    [JsonPropertyName("lender")] public string? Lender { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("loan_type")] public string? LoanType { get; set; }
    [JsonPropertyName("institution_type")] public string? InstitutionType { get; set; }
    [JsonPropertyName("enquiry_date")] public string? EnquiryDate { get; set; }
    [JsonPropertyName("contact_phone")] public string? ContactPhone { get; set; }
}

internal sealed class ConsolidatedCreditor
{
    [JsonPropertyName("subscriber_id")] public string? SubscriberId { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("phone")] public string? Phone { get; set; }
    [JsonPropertyName("address")] public string? Address { get; set; }
}

internal sealed class ConsolidatedEmployment
{
    [JsonPropertyName("employer")] public string? Employer { get; set; }
    [JsonPropertyName("occupation")] public string? Occupation { get; set; }
    [JsonPropertyName("address")] public string? Address { get; set; }
    [JsonPropertyName("reported_date")] public string? ReportedDate { get; set; }
}

internal sealed class ConsolidatedAccountTypeCount
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("good")] public int? Good { get; set; }
    [JsonPropertyName("bad")] public int? Bad { get; set; }
}

internal sealed class ConsolidatedScore
{
    [JsonPropertyName("value")] public int? Value { get; set; }
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("rating")] public string? Rating { get; set; }
    [JsonPropertyName("score_date")] public string? ScoreDate { get; set; }
    /// <summary>Documented as text; the older score endpoints sent a list, so either is accepted.</summary>
    [JsonPropertyName("reasons")] public JsonElement Reasons { get; set; }
    [JsonPropertyName("factors")] public List<ConsolidatedScoreFactor>? Factors { get; set; }
}

internal sealed class ConsolidatedScoreFactor
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("score")] public int? Score { get; set; }
    [JsonPropertyName("out_of")] public int? OutOf { get; set; }
}

internal sealed class ConsolidatedGuarantor
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("gender")] public string? Gender { get; set; }
    [JsonPropertyName("date_of_birth")] public string? DateOfBirth { get; set; }
    [JsonPropertyName("phone")] public string? Phone { get; set; }
    [JsonPropertyName("address")] public string? Address { get; set; }
}

internal sealed class ConsolidatedAddressRecord
{
    [JsonPropertyName("address")] public string? Address { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("updated_date")] public string? UpdatedDate { get; set; }
}

internal sealed class ConsolidatedPhoneRecord
{
    [JsonPropertyName("number")] public string? Number { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("updated_date")] public string? UpdatedDate { get; set; }
}

internal sealed class ConsolidatedIdentityDocument
{
    [JsonPropertyName("number")] public string? Number { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("updated_date")] public string? UpdatedDate { get; set; }
}

internal sealed class ConsolidatedDirector
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("date_of_birth")] public string? DateOfBirth { get; set; }
    [JsonPropertyName("appointed_date")] public string? AppointedDate { get; set; }
}

internal sealed class ConsolidatedProfileIndicator
{
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }
}
