namespace CRMS.Domain.Interfaces;

// What core banking answers about a loan after booking (CRMS-LR-005, LR-010). Field names follow core
// banking's own LoanTransactionData, StandingInstructionHistoryData and JournalEntryData.

/// <summary>A loan as core banking holds it, with its transactions.</summary>
/// <param name="ExternalId">The loan's externalId: the CRMS facility reference it was booked under.</param>
/// <param name="LinkedAccountId">The savings account the standing instruction debits.</param>
/// <param name="TotalOverpaid">Money paid beyond what is owed, held as a credit on the loan.</param>
/// <param name="ReadAtUtc">When the CRMS read it: the as-of time of every figure here.</param>
public record FineractLoanWithTransactions(
    FineractLoanDetail Loan,
    string? ExternalId,
    long? ClientId,
    long? LinkedAccountId,
    string? CurrencyCode,
    decimal TotalOverpaid,
    IReadOnlyList<FineractLoanTransaction> Transactions,
    DateTime ReadAtUtc);

/// <summary>
/// One loan transaction. Core banking never deletes one: an undo marks it
/// <see cref="ManuallyReversed"/> and replays the loan, which can change the split of later
/// repayments.
/// </summary>
/// <param name="TypeId">Core banking's LoanTransactionType id (1 disbursement, 2 repayment, ...).</param>
/// <param name="Date">The value date.</param>
/// <param name="SubmittedOn">The day it was entered: the posting date.</param>
/// <param name="TransferDescription">Set when the money came by account transfer; a standing
/// instruction's reads "... Standing instruction transfer".</param>
public record FineractLoanTransaction(
    long Id,
    int TypeId,
    string? TypeCode,
    string? TypeValue,
    DateOnly Date,
    DateOnly? SubmittedOn,
    decimal Amount,
    decimal PrincipalPortion,
    decimal InterestPortion,
    decimal FeeChargesPortion,
    decimal PenaltyChargesPortion,
    decimal OverpaymentPortion,
    decimal? OutstandingLoanBalance,
    string? ExternalId,
    bool ManuallyReversed,
    long? PaymentTypeId,
    string? PaymentTypeName,
    bool? PaymentTypeIsCash,
    string? ReceiptNumber,
    long? TransferId,
    string? TransferDescription,
    string? CurrencyCode)
{
    public const int Disbursement = 1;
    public const int Repayment = 2;
    public const int Contra = 3;
    public const int WaiveInterest = 4;
    public const int RepaymentAtDisbursement = 5;
    public const int WriteOff = 6;
    public const int RecoveryRepayment = 8;
    public const int WaiveCharges = 9;
    public const int Accrual = 10;
    public const int Refund = 16;
    public const int ChargePayment = 17;
    public const int RefundForActiveLoan = 18;
    public const int IncomePosting = 19;
    public const int CreditBalanceRefund = 20;

    /// <summary>Money the borrower paid toward the loan: what a repayment total counts.</summary>
    public static bool IsPaymentType(int typeId) =>
        typeId is Repayment or RepaymentAtDisbursement or RecoveryRepayment or ChargePayment;
}

/// <summary>Which standing-instruction runs to read. Core banking filters on execution date, with
/// <see cref="ToDate"/> exclusive.</summary>
public record StandingInstructionHistoryQuery(
    long? ClientId = null,
    long? FromAccountId = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null);

/// <summary>
/// One nightly debit attempt. Core banking gives the history row no id of its own, so
/// <see cref="HistoryKey"/> stands in: the instruction, the day, the outcome and the amount.
/// </summary>
public record FineractStandingInstructionRun(
    long StandingInstructionId,
    string? Name,
    long? FromAccountId,
    string? FromAccountNo,
    int? ToAccountTypeId,
    long? ToAccountId,
    string? ToAccountNo,
    long? ClientId,
    decimal Amount,
    string Status,
    DateOnly? ExecutionDate,
    string? ErrorLog)
{
    /// <summary>Core banking's account type id for a loan (2 is savings).</summary>
    public const int LoanAccountType = 1;

    public bool Succeeded => string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase);

    public string HistoryKey =>
        $"SI{StandingInstructionId}:{ExecutionDate:yyyy-MM-dd}:{Status.Trim().ToLowerInvariant()}:{Amount:0.00}";
}

/// <summary>One GL line core banking's accounting rules wrote.</summary>
/// <param name="TransactionId">Core banking's GL transaction reference, "L{loan transaction id}" for loans.</param>
public record FineractJournalEntry(
    long Id,
    long GlAccountId,
    string? GlAccountName,
    string? GlAccountCode,
    string? GlAccountType,
    DateOnly? TransactionDate,
    string EntryType,
    decimal Amount,
    string? TransactionId,
    long? EntityId,
    bool Reversed);
