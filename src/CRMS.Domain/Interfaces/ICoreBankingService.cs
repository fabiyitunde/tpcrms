using CRMS.Domain.Common;

namespace CRMS.Domain.Interfaces;

public interface ICoreBankingService
{
    // Customer Operations
    Task<Result<CustomerInfo>> GetCustomerByAccountNumberAsync(string accountNumber, CancellationToken ct = default);
    Task<Result<CustomerInfo>> GetCustomerByIdAsync(string customerId, CancellationToken ct = default);
    Task<Result<string>> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken ct = default);
    
    // Corporate Operations
    Task<Result<CorporateInfo>> GetCorporateInfoAsync(string accountNumber, CancellationToken ct = default);
    Task<Result<IReadOnlyList<DirectorInfo>>> GetDirectorsAsync(string corporateId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<SignatoryInfo>>> GetSignatoriesAsync(string accountNumber, CancellationToken ct = default);
    
    // Account Operations
    Task<Result<AccountInfo>> GetAccountInfoAsync(string accountNumber, CancellationToken ct = default);
    Task<Result<AccountStatement>> GetStatementAsync(string accountNumber, DateTime fromDate, DateTime toDate, CancellationToken ct = default);
    Task<Result<decimal>> GetAccountBalanceAsync(string accountNumber, CancellationToken ct = default);
    
    // Loan Operations
    Task<Result<string>> CreateLoanAsync(CreateLoanRequest request, CancellationToken ct = default);
    Task<Result> ApproveLoanAsync(string loanId, CancellationToken ct = default);
    Task<Result> DisburseLoanAsync(DisbursementRequest request, CancellationToken ct = default);
    Task<Result<LoanInfo>> GetLoanInfoAsync(string loanId, CancellationToken ct = default);
    Task<Result<RepaymentSchedule>> GetRepaymentScheduleAsync(string loanId, CancellationToken ct = default);
    Task<Result<LoanStatus>> GetLoanStatusAsync(string loanId, CancellationToken ct = default);

    // Diagnostics
    Task<Result<string>> GetAccountRawJsonAsync(string accountNumber, CancellationToken ct = default);

    // Exposure Operations
    // TODO: Pending CBS API specification from core banking provider.
    // This should return the customer's total active credit exposure held AT THIS BANK
    // (sum of all outstanding loan balances across all facilities for the given account).
    // This is distinct from the credit bureau total which covers all institutions.
    // Required by: GenerateCreditAdvisoryCommand — ExistingExposure field in AIAdvisoryRequest.
    Task<Result<CustomerExposure>> GetCustomerExposureAsync(string accountNumber, CancellationToken ct = default);

}

// Customer Models
public record CustomerInfo(
    string CustomerId,
    string FullName,
    CustomerType CustomerType,
    string? Email,
    string? PhoneNumber,
    string? BVN,
    DateTime? DateOfBirth,
    string? Address,
    // Customer-record facts the customer credit check reports; null when the source does not carry them.
    string? Status = null,
    string? KycLevel = null,
    DateTime? CustomerSince = null
);

public enum CustomerType
{
    Individual,
    Corporate
}

public record CreateCustomerRequest(
    string FullName,
    CustomerType CustomerType,
    string? Email,
    string? PhoneNumber,
    string? BVN,
    DateTime? DateOfBirth,
    string? Address
);

// Corporate Models
public record CorporateInfo(
    string CorporateId,
    string CompanyName,
    string? RegistrationNumber,
    string? Industry,
    DateTime? IncorporationDate,
    string? RegisteredAddress,
    string? TaxIdentificationNumber
);

public record DirectorInfo(
    string DirectorId,
    string FullName,
    string? BVN,
    string? Email,
    string? PhoneNumber,
    string? Address,
    DateTime? DateOfBirth,
    string? Nationality,
    decimal? ShareholdingPercent
);

public record SignatoryInfo(
    string SignatoryId,
    string FullName,
    string? BVN,
    string? Email,
    string? PhoneNumber,
    string MandateType,
    string? Designation
);

// Account Models
public record AccountInfo(
    string AccountNumber,
    string AccountName,
    string AccountType,
    string Currency,
    decimal CurrentBalance,
    decimal AvailableBalance,
    string Status,
    DateTime OpenedDate
);

public record AccountStatement(
    string AccountNumber,
    DateTime FromDate,
    DateTime ToDate,
    decimal OpeningBalance,
    decimal ClosingBalance,
    decimal TotalCredits,
    decimal TotalDebits,
    IReadOnlyList<StatementTransaction> Transactions
);

public record StatementTransaction(
    string TransactionId,
    DateTime Date,
    string Description,
    decimal Amount,
    TransactionType Type,
    decimal RunningBalance,
    string? Reference
);

public enum TransactionType
{
    Credit,
    Debit
}

// Loan Models
public record CreateLoanRequest(
    string CustomerId,
    string AccountNumber,
    string ProductCode,
    decimal PrincipalAmount,
    int TenorMonths,
    decimal InterestRatePerAnnum,
    DateTime ExpectedDisbursementDate,
    string RepaymentFrequency,
    string IdempotencyKey
);

public record DisbursementRequest(
    string LoanId,
    string DisbursementAccountNumber,
    decimal Amount,
    DateTime DisbursementDate,
    string IdempotencyKey
);

public record LoanInfo(
    string LoanId,
    string CustomerId,
    string AccountNumber,
    decimal PrincipalAmount,
    decimal OutstandingBalance,
    decimal InterestRate,
    int TenorMonths,
    DateTime? DisbursementDate,
    DateTime? MaturityDate,
    LoanStatus Status
);

public enum LoanStatus
{
    PendingApproval,
    Approved,
    Active,
    Closed,
    WrittenOff,
    Rejected,
    // Core banking took more than the loan owed (OVERPAID, 700). Not settled: the excess belongs to the
    // borrower until it is refunded.
    Overpaid
}

/// <summary>
/// Core banking's loan statuses in the CRMS's terms. Codes and names are core banking's
/// (loanStatusType): 100 submitted, 200 approved, 300 active, 303/304 transfer in progress or on hold,
/// 400 withdrawn, 500 rejected, 600 closed (obligations met), 601 written off, 602 closed by
/// rescheduling, 700 overpaid.
/// </summary>
public static class LoanStatusMapping
{
    /// <summary>Null for a code with no CRMS status: 0 (invalid), 400 (withdrawn by the client, so
    /// never a loan and not a credit decision either), and any code core banking adds later.</summary>
    public static LoanStatus? FromCoreBankingCode(int statusCode) => statusCode switch
    {
        100 => LoanStatus.PendingApproval,
        200 => LoanStatus.Approved,
        // A loan being moved between branches still owes everything it owed.
        300 or 303 or 304 => LoanStatus.Active,
        500 => LoanStatus.Rejected,
        // 602: the outstanding amount moved to a new, rescheduled loan; this one owes nothing more.
        600 or 602 => LoanStatus.Closed,
        601 => LoanStatus.WrittenOff,
        700 => LoanStatus.Overpaid,
        _ => null,
    };

    /// <summary>The same mapping from the status's code ("loanStatusType.overpaid") or an upper-case
    /// name ("OVERPAID"), for answers that carry no numeric id.</summary>
    public static LoanStatus? FromCoreBankingName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var key = name.Trim();
        if (key.StartsWith("loanStatusType.", StringComparison.OrdinalIgnoreCase))
            key = key["loanStatusType.".Length..];
        key = key.Replace(".", "_").Replace(" ", "_").ToUpperInvariant();
        return key switch
        {
            "SUBMITTED_AND_PENDING_APPROVAL" => LoanStatus.PendingApproval,
            "APPROVED" => LoanStatus.Approved,
            "ACTIVE" or "TRANSFER_IN_PROGRESS" or "TRANSFER_ON_HOLD" => LoanStatus.Active,
            "REJECTED" => LoanStatus.Rejected,
            "CLOSED_OBLIGATIONS_MET" or "CLOSED_RESCHEDULE_OUTSTANDING_AMOUNT" => LoanStatus.Closed,
            "CLOSED_WRITTEN_OFF" => LoanStatus.WrittenOff,
            "OVERPAID" => LoanStatus.Overpaid,
            _ => null,
        };
    }
}

public record RepaymentSchedule(
    string LoanId,
    IReadOnlyList<RepaymentInstallment> Installments
);

public record RepaymentInstallment(
    int InstallmentNumber,
    DateTime DueDate,
    decimal PrincipalAmount,
    decimal InterestAmount,
    decimal TotalAmount,
    decimal OutstandingAfter,
    InstallmentStatus Status
);

public enum InstallmentStatus
{
    Pending,
    Paid,
    Overdue,
    PartiallyPaid
}

// Exposure Models
// TODO: CBS provider to confirm exact field names and endpoint path.
// Expected endpoint shape (to be agreed with provider):
//   GET /core/account/exposure/{accountNumber}
//   Returns: total outstanding balance of all active loan facilities for the customer.
public record CustomerExposure(
    string AccountNumber,
    string CustomerName,
    int ActiveFacilitiesCount,          // Number of active loan facilities at this bank
    decimal TotalOutstandingBalance,    // Sum of outstanding principal across all facilities
    decimal TotalApprovedLimit,         // Sum of approved limits across all facilities
    IReadOnlyList<FacilitySummary> Facilities
);

public record FacilitySummary(
    string FacilityId,
    string ProductType,                 // e.g. "Term Loan", "Overdraft", "LPO Finance"
    decimal ApprovedAmount,
    decimal OutstandingBalance,
    string Status,                      // Active, Overdue, etc.
    DateTime? MaturityDate
);
