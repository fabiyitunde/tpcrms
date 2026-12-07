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
    DateTime ReadAtUtc,
    FineractLoanTerms? Terms = null);

/// <summary>
/// The terms core banking built the loan's schedule from: the loan's own copy of its product's settings
/// (CRMS-LR-004 BR-004). Text values are core banking's own labels ("Declining Balance", "Actual"); null
/// where core banking did not say.
/// </summary>
public record FineractLoanTerms(
    int? ProductId,
    decimal? InterestRatePerPeriod,
    string? InterestRateFrequency,
    int? RepaymentEvery,
    string? RepaymentFrequency,
    int? TermFrequency,
    string? InterestType,
    string? AmortizationType,
    string? InterestCalculationPeriod,
    string? DaysInYear,
    string? DaysInMonth,
    int? GraceOnPrincipal,
    int? GraceOnInterestPayment,
    int? GraceOnInterestCharged,
    decimal? FixedPrincipalPercentagePerInstallment,
    int? InstallmentAmountInMultiplesOf);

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

// ── Reschedule (CRMS-LR-004 schedule amendments) ─────────────────────────────────────────────────

/// <summary>
/// A reschedule request for core banking (POST /rescheduleloans). Core banking changes the schedule only
/// when the request is approved, from the instalment due on <paramref name="RescheduleFromDate"/>.
/// <paramref name="ReasonComment"/> carries the CRMS's amendment reference: core banking has no external id
/// on a reschedule request, so the comment is how a request whose answer was lost is found again.
/// </summary>
public record FineractRescheduleRequest(
    long LoanId,
    DateOnly RescheduleFromDate,
    DateOnly SubmittedOn,
    long ReasonCodeId,
    string ReasonComment,
    int? GraceOnPrincipal = null,
    int? GraceOnInterest = null,
    int? ExtraTerms = null,
    decimal? NewInterestRate = null,
    DateOnly? AdjustedDueDate = null);

/// <summary>A reschedule request as core banking holds it. Status 100 submitted, 200 approved, 300 rejected.</summary>
public record FineractRescheduleRequestState(
    long Id,
    long LoanId,
    int StatusId,
    DateOnly? RescheduleFromDate,
    string? ReasonComment,
    DateOnly? SubmittedOn,
    DateOnly? ApprovedOn)
{
    public const int Submitted = 100;
    public const int Approved = 200;
    public const int Rejected = 300;
}

/// <summary>How a reschedule write that never got an answer is reported: the caller cannot tell whether core
/// banking applied it, so it must look (GET /rescheduleloans) before trying again.</summary>
public static class FineractRescheduleOutcome
{
    public const string UnknownPrefix = "Core banking did not answer; the request may or may not have been applied. ";

    public static bool IsUnknown(string? error) => error?.StartsWith(UnknownPrefix, StringComparison.Ordinal) == true;
}

/// <summary>One drawdown to send to core banking (CRMS-LR-003 BD-04).</summary>
public record FineractTrancheRequest(long LoanId, decimal Amount, DateOnly DisbursedOn, string ExternalId, bool ToSavings = false);

/// <summary>
/// What core banking answered for a drawdown. Accepted: it answered 200 (read the loan back to count it).
/// OutcomeUnknown: no answer, so whether it took effect is not known. AwaitingCoreBankingApproval: parked for a
/// second user there. Otherwise refused, with core banking's sentence in <see cref="Error"/>.
/// </summary>
public record FineractTrancheResult(bool Accepted, bool OutcomeUnknown, bool AwaitingCoreBankingApproval, string? Error);

/// <summary>Where a command core banking recorded for its own maker-checker stands (its processing result).</summary>
public enum FineractCommandState
{
    /// <summary>Parked for a second user in core banking: nothing applied yet.</summary>
    AwaitingApproval,
    /// <summary>Run: approved by core banking's checker (or never held). Read the loan back to see its effect.</summary>
    Processed,
    /// <summary>Core banking's checker rejected it: it never ran and never will.</summary>
    Rejected,
    /// <summary>Core banking marked it invalid, or answered a result the CRMS does not know.</summary>
    Other,
}

/// <summary>
/// One command from core banking's command log (GET /audits, the same rows /makercheckers lists while they wait), with
/// the externalId its body carried. A command a checker deleted is gone from the log, so it is simply not listed.
/// </summary>
public record FineractLoggedCommand(
    long Id, string ActionName, string EntityName, long? ResourceId, FineractCommandState State, string? ProcessingResult,
    DateTime? MadeOnUtc, string? Maker, DateTime? CheckedOnUtc, string? Checker, string? ExternalId);

/// <summary>What core banking's command log says about one write the CRMS sent under its own externalId.</summary>
public enum FineractHeldCommandOutcome
{
    /// <summary>The log holds a command under the reference still waiting for core banking's checker.</summary>
    StillHeld,
    /// <summary>Core banking's checker approved it (it ran): the loan read-back is what counts it.</summary>
    Approved,
    /// <summary>Core banking's checker rejected it: it never ran.</summary>
    Rejected,
    /// <summary>The log holds no command under the reference: a parked one was deleted by core banking's checker.</summary>
    NotInLog,
}

public static class FineractHeldCommands
{
    /// <summary>
    /// The newest command the log holds under this externalId and what it means. Null command and
    /// <see cref="FineractHeldCommandOutcome.NotInLog"/> when none carries it.
    /// </summary>
    public static (FineractHeldCommandOutcome Outcome, FineractLoggedCommand? Command) Find(IEnumerable<FineractLoggedCommand> log, string externalId)
    {
        var mine = log.Where(c => string.Equals(c.ExternalId?.Trim(), externalId.Trim(), StringComparison.Ordinal))
            .OrderByDescending(c => c.Id).ToList();
        // One still waiting wins over an older rejected one: a send after a rejection is parked again under the same reference.
        var held = mine.FirstOrDefault(c => c.State == FineractCommandState.AwaitingApproval);
        if (held is not null) return (FineractHeldCommandOutcome.StillHeld, held);
        var ran = mine.FirstOrDefault(c => c.State == FineractCommandState.Processed);
        if (ran is not null) return (FineractHeldCommandOutcome.Approved, ran);
        var rejected = mine.FirstOrDefault(c => c.State == FineractCommandState.Rejected);
        if (rejected is not null) return (FineractHeldCommandOutcome.Rejected, rejected);
        return (FineractHeldCommandOutcome.NotInLog, mine.FirstOrDefault());
    }
}
