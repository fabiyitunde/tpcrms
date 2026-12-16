using CRMS.Domain.Common;

namespace CRMS.Domain.Interfaces;

public interface IFineractDirectService
{
    /// <summary>
    /// Calculate a proposed repayment schedule.
    /// If FineractProductId is set in the request, calls Fineract API for exact schedule.
    /// If not set, uses in-house financial math calculation.
    /// </summary>
    Task<Result<ProposedRepaymentSchedule>> CalculateRepaymentScheduleAsync(
        ScheduleCalculationRequest request, CancellationToken ct = default);

    /// <summary>
    /// Get all accounts (savings, loans, shares) for a Fineract client.
    /// The clientId is the clientDetails.id from the middleware fulldetailsbynuban response.
    /// </summary>
    Task<Result<ClientAccountSummary>> GetClientAccountsAsync(
        long clientId, CancellationToken ct = default);

    /// <summary>
    /// Get full loan details including repayment schedule for a specific loan.
    /// </summary>
    Task<Result<FineractLoanDetail>> GetLoanDetailAsync(
        long loanId, CancellationToken ct = default);

    /// <summary>
    /// Get the total existing credit exposure for a client by aggregating all active loans.
    /// Combines GetClientAccountsAsync + GetLoanDetailAsync for each active loan.
    /// </summary>
    Task<Result<CustomerExposure>> GetCustomerExposureAsync(
        long clientId, string accountNumber, string customerName, CancellationToken ct = default);

    /// <summary>
    /// List all loan products configured in Fineract (GET /loanproducts).
    /// When activeOnly=true, filters out products whose closeDate is in the past.
    /// </summary>
    Task<Result<IReadOnlyList<FineractLoanProduct>>> GetLoanProductsAsync(
        bool activeOnly = true, CancellationToken ct = default);

    /// <summary>
    /// The schedule of the loan booking would create (POST /loans?command=calculateLoanSchedule with the
    /// booking's own terms). Falls back to the CRMS's estimate, flagged FromCoreBanking=false, when core
    /// banking cannot calculate it. The default is the estimate, for stand-ins without core banking.
    /// </summary>
    Task<Result<ProposedRepaymentSchedule>> PreviewBookingScheduleAsync(
        LoanSchedulePreviewRequest request, CancellationToken ct = default) =>
        CalculateRepaymentScheduleAsync(new ScheduleCalculationRequest(
            ProductId: 0,
            Principal: request.Principal,
            NumberOfRepayments: request.TenorMonths,
            RepaymentEvery: 1,
            RepaymentFrequencyType: 2,
            InterestRatePerPeriod: request.InterestRatePerAnnum,
            InterestRateFrequencyType: 3,
            AmortizationType: 1,
            InterestType: 0,
            InterestCalculationPeriodType: 1,
            ExpectedDisbursementDate: request.ExpectedDisbursementDate), ct);

    /// <summary>
    /// One loan product with its charges (GET /loanproducts/{id}). Core banking leaves charges out of
    /// the product list, so anything that states or checks fees reads the product here. The default
    /// picks the product out of the list, which is all a stand-in without that split needs.
    /// </summary>
    async Task<Result<FineractLoanProduct>> GetLoanProductAsync(int productId, CancellationToken ct = default)
    {
        var catalogue = await GetLoanProductsAsync(activeOnly: false, ct);
        if (catalogue.IsFailure)
            return Result.Failure<FineractLoanProduct>(catalogue.Error);
        var match = catalogue.Value.FirstOrDefault(p => p.Id == productId);
        return match is null
            ? Result.Failure<FineractLoanProduct>($"Loan product {productId} was not found in core banking.")
            : Result.Success(match);
    }

    /// <summary>
    /// Get client details by clientId (GET /clients/{clientId}).
    /// Returns officeId and officeName, which map to a CRMS branch/location.
    /// Used at NAMP webhook ingest to resolve which branch the applicant belongs to.
    /// </summary>
    Task<Result<FineractClientInfo>> GetClientByIdAsync(long clientId, CancellationToken ct = default);

    /// <summary>
    /// Automates the booking, approval, and disbursement of an approved loan in Fineract.
    /// Returns Success for a partial booking too (loan created but approve or disburse failed), with
    /// <see cref="FineractBookingResult.Disbursed"/> false — callers MUST branch on Disbursed, never on
    /// IsSuccess or Booked, before recording money as having moved. Pass
    /// <see cref="FineractLoanBookingRequest.ExternalId"/> so a retry resumes the existing loan.
    /// </summary>
    Task<Result<FineractBookingResult>> BookApprovedLoanAsync(
        FineractLoanBookingRequest request, CancellationToken ct = default);

    /// <summary>
    /// Looks up a BOA savings account by its external ID to retrieve the Fineract clientId.
    /// Endpoint: GET /tp/savingsaccounts/byexternalId/{boaAccountNumber}
    /// Used at NAMP webhook ingest and recall to resolve the Fineract client for the applicant.
    /// </summary>
    Task<Result<NampBoaAccountInfo>> GetNampBoaAccountAsync(string boaAccountNumber, CancellationToken ct = default);

    /// <summary>
    /// Finds the clients matching one or more criteria (POST /tp/clients/find). The BVN is the
    /// client's externalId, so <see cref="FineractClientSearch.ExternalId"/> is how a customer is
    /// found by BVN. With <paramref name="includeAccounts"/> (the ?accounts=true flag) each match
    /// carries its savings accounts: number, product and balance only, no status or dates, and no
    /// loans, which still need <see cref="GetClientAccountsAsync"/>.
    /// An empty list means no such customer; a failure means core banking could not be asked.
    /// </summary>
    Task<Result<IReadOnlyList<FineractClientMatch>>> FindClientsAsync(
        FineractClientSearch search, bool includeAccounts = true, CancellationToken ct = default);

    // ── Servicing read-back (CRMS-LR-005, LR-010) ────────────────────────────────────────────────
    // Core banking stays the ledger. These read what it holds; nothing here writes. The defaults
    // answer "not available" for stand-ins without core banking, and a caller must treat that as
    // unknown, never as an empty loan.

    /// <summary>
    /// The loan with every transaction and its schedule (GET /loans/{id}?associations=transactions,repaymentSchedule).
    /// This is the only way back to a transaction: core banking keeps loan transaction externalIds
    /// unique but has no lookup by them.
    /// </summary>
    Task<Result<FineractLoanWithTransactions>> GetLoanWithTransactionsAsync(long loanId, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<FineractLoanWithTransactions>("Loan transactions are not available from this core banking connection."));

    /// <summary>
    /// The standing-instruction run history (GET /standinginstructionrunhistory): one row per nightly
    /// debit attempt, successful or not. A failed debit changes nothing on the loan; this is the only
    /// place it shows.
    /// </summary>
    Task<Result<IReadOnlyList<FineractStandingInstructionRun>>> GetStandingInstructionHistoryAsync(
        StandingInstructionHistoryQuery query, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<IReadOnlyList<FineractStandingInstructionRun>>("Standing-instruction history is not available from this core banking connection."));

    /// <summary>
    /// The GL journal entries core banking's accounting rules wrote for one loan transaction
    /// (GET /journalentries?loanId=..&amp;transactionId=L{id}). The CRMS never posts GL itself.
    /// </summary>
    Task<Result<IReadOnlyList<FineractJournalEntry>>> GetJournalEntriesForTransactionAsync(
        long loanId, long transactionId, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<IReadOnlyList<FineractJournalEntry>>("Journal entries are not available from this core banking connection."));

    // ── Reschedule (CRMS-LR-004): the only write the schedule work makes. Core banking stays the schedule
    // engine; the CRMS asks it to reschedule only after two people approved the amendment.

    /// <summary>POST /rescheduleloans: core banking's id for the new request. Nothing changes on the loan until it is approved.</summary>
    Task<Result<long>> CreateRescheduleRequestAsync(FineractRescheduleRequest request, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<long>("Rescheduling is not available from this core banking connection."));

    /// <summary>POST /rescheduleloans/{id}?command=approve: core banking regenerates the schedule.</summary>
    Task<Result> ApproveRescheduleRequestAsync(long requestId, DateOnly approvedOn, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Rescheduling is not available from this core banking connection."));

    /// <summary>GET /rescheduleloans/{id}.</summary>
    Task<Result<FineractRescheduleRequestState>> GetRescheduleRequestAsync(long requestId, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<FineractRescheduleRequestState>("Rescheduling is not available from this core banking connection."));

    /// <summary>GET /rescheduleloans?command=all: every request, for finding one whose create answer was lost.</summary>
    Task<Result<IReadOnlyList<FineractRescheduleRequestState>>> GetRescheduleRequestsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<IReadOnlyList<FineractRescheduleRequestState>>("Rescheduling is not available from this core banking connection."));

    // ── Booking reconciliation and drawdowns (CRMS-LR-003) ──────────────────────────────────────

    /// <summary>
    /// The loan holding this externalId (GET /loans?externalId=). Success(null) when core banking holds no such
    /// loan; a failure when core banking could not be asked, which must never be read as "no loan".
    /// </summary>
    Task<Result<long?>> FindLoanIdByExternalIdAsync(string externalId, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<long?>("Loan lookup by reference is not available from this core banking connection."));

    /// <summary>
    /// One drawdown on an approved loan (POST /loans/{id}?command=disburse with transactionAmount and the
    /// drawdown's own externalId). Never trust the answer alone: read the loan back for the externalId.
    /// </summary>
    Task<Result<FineractTrancheResult>> DisburseTrancheAsync(FineractTrancheRequest request, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<FineractTrancheResult>("Drawdowns are not available from this core banking connection."));

    /// <summary>
    /// Core banking's command log for loans (GET /audits?entityName=LOAN&amp;resourceId={loanId}&amp;includeJson=true, narrowed by
    /// action and by when it was made when given; with no loan, every loan command, as a parked create has no loan yet):
    /// every command recorded against it, waiting for core banking's own checker, run, or rejected there, each with the
    /// externalId its body carried. A command a checker deleted is not listed. Reads only. A failure means core banking
    /// could not be asked, never "no commands".
    /// </summary>
    Task<Result<IReadOnlyList<FineractLoggedCommand>>> GetLoanCommandLogAsync(long? loanId, string? actionName = null, DateTime? madeFromUtc = null,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<IReadOnlyList<FineractLoggedCommand>>("Core banking's command log is not available from this core banking connection."));

    // ── Postings (CRMS-LR-013). Only the posting orchestrator calls these, after two people approved the money
    // action and the approval was re-checked. Each answer is classified, never thrown: Committed, Rejected (nothing
    // applied), or Unknown (it may have been applied; read the loan back, never send again under a new reference).
    // The defaults send nothing and answer Blocked, for stand-ins without core banking.

    /// <summary>POST /loans/{id}/transactions?command=repayment|goodwillCredit|creditBalanceRefund with the CRMS's externalId.</summary>
    Task<FineractWriteResult> PostLoanTransactionAsync(FineractLoanTransactionRequest request, CancellationToken ct = default) =>
        Task.FromResult(FineractWriteResult.NotAvailable("Posting is not available from this core banking connection."));

    /// <summary>
    /// POST /loans/{loanId}/transactions/{transactionId}?command=undo. Core banking checks neither that the transaction
    /// belongs to the loan nor that it is not already reversed, so the CRMS reads the loan first and refuses either.
    /// </summary>
    Task<FineractWriteResult> UndoLoanTransactionAsync(long loanId, long transactionId, DateOnly transactionDate, string? note,
        CancellationToken ct = default) =>
        Task.FromResult(FineractWriteResult.NotAvailable("Reversal is not available from this core banking connection."));

    /// <summary>
    /// POST /loans/{loanId}/transactions/{transactionId} with no command: core banking's "adjust", which undoes the transaction
    /// and, in the same step, posts <see cref="FineractAdjustRequest.RemainingAmount"/> as a new repayment carrying the CRMS's
    /// externalId (a partial reversal, CRMS-LR-014 RC-004). Core banking checks neither that the transaction belongs to the loan
    /// nor that it is not already reversed, so the CRMS reads the loan first and refuses either; the replacement is read back
    /// by its externalId like any posting.
    /// </summary>
    Task<FineractWriteResult> AdjustLoanTransactionAsync(FineractAdjustRequest request, CancellationToken ct = default) =>
        Task.FromResult(FineractWriteResult.NotAvailable("Partial reversal is not available from this core banking connection."));

    /// <summary>POST /loans/{id}/charges with core banking's charge id and the CRMS's externalId.</summary>
    Task<FineractWriteResult> AddLoanChargeAsync(FineractLoanChargeRequest request, CancellationToken ct = default) =>
        Task.FromResult(FineractWriteResult.NotAvailable("Charges are not available from this core banking connection."));

    /// <summary>GET /loans/{id}/charges: the charges on the loan with their externalIds, the only way back to one.</summary>
    Task<Result<IReadOnlyList<FineractLoanCharge>>> GetLoanChargesAsync(long loanId, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<IReadOnlyList<FineractLoanCharge>>("Loan charges are not available from this core banking connection."));
}

/// <summary>How core banking answered a posting.</summary>
public enum FineractWriteOutcome
{
    /// <summary>Success, naming the resource it created.</summary>
    Committed,
    /// <summary>Success, but core banking parked it for a second user to approve there: nothing applied yet.</summary>
    AwaitingCoreBankingApproval,
    /// <summary>A validation or business-rule refusal: nothing was applied.</summary>
    Rejected,
    /// <summary>No answer, a server error, or core banking's generic data-integrity error (which is also how a
    /// duplicate externalId is refused): it may or may not have been applied.</summary>
    Unknown,
    /// <summary>The CRMS did not send it (its own guard, or no posting on this connection).</summary>
    Blocked,
    /// <summary>The CRMS did not send it because the loan already shows the effect (an undo already applied).</summary>
    AlreadyApplied,
}

/// <summary>One posting call and its answer, kept on the attempt row. <see cref="RequestBody"/> carries no credentials.</summary>
public sealed record FineractWriteResult(
    FineractWriteOutcome Outcome,
    long? ResourceId,
    int? HttpStatus,
    string? RequestBody,
    string? ResponseBody,
    string? Error,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    string Operation = "")
{
    public static FineractWriteResult NotAvailable(string error) =>
        new(FineractWriteOutcome.Blocked, null, null, null, null, error, DateTime.UtcNow, DateTime.UtcNow);
}

/// <summary>A loan transaction the CRMS posts. <paramref name="Command"/> is repayment, goodwillCredit or creditBalanceRefund.</summary>
public sealed record FineractLoanTransactionRequest(
    long LoanId,
    string Command,
    DateOnly TransactionDate,
    decimal Amount,
    string ExternalId,
    long? PaymentTypeId,
    string? Note,
    string? IdempotencyKey = null);

public sealed record FineractLoanChargeRequest(
    long LoanId,
    long ChargeId,
    decimal Amount,
    DateOnly DueDate,
    string ExternalId,
    string? IdempotencyKey = null);

/// <summary>A partial reversal: undo <paramref name="TransactionId"/> and leave <paramref name="RemainingAmount"/> on the loan as a
/// new repayment under <paramref name="ExternalId"/>, dated <paramref name="TransactionDate"/>, with the original's payment type.</summary>
public sealed record FineractAdjustRequest(
    long LoanId,
    long TransactionId,
    decimal RemainingAmount,
    DateOnly TransactionDate,
    string ExternalId,
    long? PaymentTypeId,
    string? Note);

/// <summary>A charge on a loan as core banking holds it.</summary>
public sealed record FineractLoanCharge(long Id, long ChargeId, string? Name, decimal Amount, DateOnly? DueDate, string? ExternalId, string? CurrencyCode);

/// <summary>Criteria for <see cref="IFineractDirectService.FindClientsAsync"/>; null ones are not sent.</summary>
public record FineractClientSearch(
    string? ExternalId = null,
    string? MobileNo = null,
    string? EmailAddress = null,
    string? Nuban = null);

/// <summary>One client from a search. <see cref="SavingsAccounts"/> is empty unless accounts were
/// asked for, and then holds number, product and balance only (Status is blank, dates null).</summary>
public record FineractClientMatch(
    long Id,
    string? AccountNo,
    string? ExternalId,
    string DisplayName,
    string? Status,
    bool Active,
    DateTime? ActivatedOn,
    string? MobileNo,
    string? EmailAddress,
    DateTime? DateOfBirth,
    string? Gender,
    string? ClientType,
    int OfficeId,
    string? OfficeName,
    int? KycLevel,
    IReadOnlyList<ClientSavingsAccountSummary> SavingsAccounts);

public record NampBoaAccountInfo(long ClientId, string AccountStatus, long SavingsAccountId, string? SavingsAccountNo);

public record FineractClientInfo(long Id, int OfficeId, string OfficeName, string DisplayName);

// Loan Booking and Disbursement
public record FineractLoanBookingRequest(
    long ClientId,
    int ProductId,
    decimal Principal,
    int TenorMonths,
    decimal InterestRatePerAnnum,
    DateTime ValueDate,
    string RepaymentAccountNumber,
    bool DisburseToSavings,
    // When true (default), Fineract auto-creates a savings -> loan repayment standing instruction
    // at disbursement so the linked savings account (RepaymentAccountNumber) is auto-debited for
    // loan dues. This is independent of DisburseToSavings: the loan can disburse to a vendor while
    // repayments are still auto-collected from the applicant's savings.
    bool CreateRepaymentStandingInstruction = true,
    // A stable, unique CRMS reference for the loan (application number / case reference + cycle).
    // Sent as the core banking loan's externalId, which core banking stores and enforces uniqueness on.
    // This is what makes booking resumable: if a previous attempt created the loan but failed to
    // approve or disburse it, the next attempt finds that loan by externalId and continues from the
    // step that failed instead of creating a second loan for the same application.
    string? ExternalId = null,
    // Product charges to leave off this loan, by core banking charge id. Booking otherwise sends
    // every charge on the product, because core banking applies only the charges the create
    // request lists — it never copies the product's own. RH-SHF uses this to drop a product charge
    // that duplicates something the EOP already finances.
    IReadOnlyCollection<int>? ExcludedChargeIds = null,
    // CRMS-LR-003 BD-04 (progressive facility): create and approve the loan for the limit, and stop there.
    // Each drawdown is then its own disbursement (DisburseTrancheAsync). Off by default: the loan is disbursed
    // in full at booking, as before.
    bool ApproveOnly = false,
    // Months at the start of the tenor with nothing to repay. When set, the loan is repaid monthly
    // (TenorMonths repayment periods, the first GraceMonths of them with no principal or interest
    // collected) instead of by the product's own repayment interval. RH-SHF sets it from the season.
    int? GraceMonths = null
);

public record FineractBookingResult(
    long LoanId,
    string LoanAccountNumber,
    bool Booked,
    bool Approved,
    bool Disbursed,
    string Status,
    // True when this call did not create the loan but picked up one an earlier attempt had already
    // created (matched on ExternalId) — for logging and officer-facing wording, nothing else.
    bool Resumed = false,
    // True when core banking parked the last step for a second user to approve there (maker-checker).
    // It answered 200, but nothing was applied: the money moves only once that user approves it.
    bool AwaitingCoreBankingApproval = false,
    // True when core banking did not answer a step and the loan could not be read back afterwards,
    // so whether that step took effect is not known.
    bool OutcomeUnconfirmed = false
)
{
    /// <summary>What an officer should do next about a loan that was not disbursed.</summary>
    public string NotDisbursedAdvice =>
        AwaitingCoreBankingApproval
            ? "Core Banking is holding this step for approval by a second user there, so no funds have moved yet. " +
              "Once it is approved in Core Banking, retry here to record it — the existing loan will be picked up, not duplicated."
        : OutcomeUnconfirmed
            ? "Core Banking did not confirm the outcome in time. Check the loan in Core Banking before retrying — " +
              "a retry picks up the same loan and only disburses it if Core Banking still shows it undisbursed."
        : "No funds have moved. Check Core Banking, then retry — the existing loan will be resumed, not duplicated.";

    /// <summary>
    /// For a caller that records a loan id from every success: a booking answered as not booked (the loan's creation held
    /// for core banking's own checker, so no loan exists yet) is turned into the failure such callers always got for it.
    /// </summary>
    public static Result<FineractBookingResult> NotBookedAsFailure(Result<FineractBookingResult> result) =>
        result.IsSuccess && !result.Value.Booked
            ? Result.Failure<FineractBookingResult>(result.Value.AwaitingCoreBankingApproval
                ? "Core Banking is holding the new loan for approval by a second user there, so nothing has been created yet. " +
                  "Once it is approved in Core Banking, retry here: the loan will be picked up by its reference, not created twice."
                : $"Booking did not complete (status: {result.Value.Status}).")
            : result;
}

// Schedule Calculation
public record ScheduleCalculationRequest(
    int ProductId,
    decimal Principal,
    int NumberOfRepayments,
    int RepaymentEvery,
    int RepaymentFrequencyType,       // 0=Days, 1=Weeks, 2=Months
    decimal InterestRatePerPeriod,
    int InterestRateFrequencyType,    // 2=Per Month, 3=Per Year
    int AmortizationType,             // 0=Equal Principal, 1=Equal Installments (EMI)
    int InterestType,                 // 0=Declining Balance, 1=Flat
    int InterestCalculationPeriodType,// 0=Daily, 1=Same as Repayment Period
    DateTime ExpectedDisbursementDate,
    int TransactionProcessingStrategyId = 1,
    string LoanType = "individual",
    int? GraceOnPrincipalPayment = null,
    int? GraceOnInterestPayment = null
);

public record ProposedRepaymentSchedule(
    decimal TotalPrincipal,
    decimal TotalInterest,
    decimal TotalFees,
    decimal TotalRepayment,
    IReadOnlyList<ProposedInstallment> Installments,
    // True when core banking calculated it; false when the CRMS's own calculation stood in (no product,
    // no core banking customer yet, or core banking refused or did not answer). Only a core banking
    // schedule is the one the loan will be booked on; the other is an estimate.
    bool FromCoreBanking = false
)
{
    /// <summary>The value stored and printed as an offer letter's schedule source.</summary>
    public string SourceLabel => FromCoreBanking ? "Fineract" : "InHouse";
}

/// <summary>
/// The schedule of the loan core banking would book: the same product, customer, principal, tenor and
/// rate that <see cref="IFineractDirectService.BookApprovedLoanAsync"/> sends, with every other term
/// taken from the product as booking takes it.
/// </summary>
public record LoanSchedulePreviewRequest(
    // Core banking works out due dates from the customer's branch calendar, so it needs a real
    // customer. Zero means none is known yet, and the CRMS's own estimate is used.
    long ClientId,
    int ProductId,
    decimal Principal,
    int TenorMonths,
    decimal InterestRatePerAnnum,
    DateTime ExpectedDisbursementDate
);

public record ProposedInstallment(
    int PeriodNumber,
    DateTime FromDate,
    DateTime DueDate,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal FeesDue,
    decimal TotalDue,
    decimal OutstandingBalance
);

// Client Account Summary
public record ClientAccountSummary(
    long ClientId,
    IReadOnlyList<ClientLoanAccountSummary> LoanAccounts,
    IReadOnlyList<ClientSavingsAccountSummary> SavingsAccounts
);

public record ClientLoanAccountSummary(
    long Id,
    string AccountNo,
    string ProductName,
    int ProductId,
    string Status,
    int StatusCode,
    string LoanType,
    string? ExternalId = null,
    bool InArrears = false,
    DateTime? DisbursedOn = null,
    DateTime? MaturityOn = null
);

public record ClientSavingsAccountSummary(
    long Id,
    string AccountNo,
    string ProductName,
    string Status,
    decimal AccountBalance,
    string? ExternalId = null,
    string? AccountType = null,
    DateTime? ActivatedOn = null,
    DateTime? LastActiveTransactionDate = null
);

// Loan Detail
public record FineractLoanDetail(
    long Id,
    string AccountNo,
    string ProductName,
    string Status,
    int StatusCode,
    decimal Principal,
    decimal ApprovedPrincipal,
    decimal InterestRate,
    int NumberOfRepayments,
    DateTime? DisbursementDate,
    DateTime? MaturityDate,
    FineractLoanSummary Summary,
    IReadOnlyList<FineractSchedulePeriod> RepaymentSchedule,
    // Core banking's own arrears flag (an instalment overdue past the product's tolerance). This, not
    // whether penalties were charged, says whether the loan is in arrears: many products charge none.
    bool InArrears = false,
    // True when core banking's answer carried a summary. Without one the summary above is all zeros,
    // which must not be read as "nothing overdue".
    bool SummaryReported = false
,
    // The terms the schedule was built on, as core banking gives them (CRMS-LR-006 section 6). Null when
    // core banking left them out.
    string? InterestMethod = null,
    string? AmortizationMethod = null,
    string? RepaymentFrequency = null,
    int? RepaymentEvery = null,
    int? GraceOnPrincipalPeriods = null,
    int? GraceOnInterestPeriods = null
)
{
    /// <summary>The loan's status in the CRMS's terms, from core banking's status code; null for a
    /// code the CRMS has no status for (withdrawn, or one core banking adds later).</summary>
    public LoanStatus? CrmsStatus => LoanStatusMapping.FromCoreBankingCode(StatusCode);
}

public record FineractLoanSummary(
    decimal TotalExpectedRepayment,
    decimal TotalRepayment,
    decimal TotalOutstanding,
    decimal PrincipalDisbursed,
    decimal PrincipalPaid,
    decimal PrincipalOutstanding,
    decimal InterestCharged,
    decimal InterestPaid,
    decimal InterestOutstanding,
    decimal FeeChargesCharged,
    decimal FeeChargesPaid,
    decimal FeeChargesOutstanding,
    decimal PenaltyChargesCharged,
    decimal PenaltyChargesPaid,
    decimal PenaltyChargesOutstanding,
    // What is due and unpaid now, and since when — core banking's figures.
    decimal TotalOverdue = 0,
    DateTime? OverdueSince = null
)
{
    /// <summary>Days the oldest unpaid instalment has been overdue, as of <paramref name="today"/>.</summary>
    public int DaysOverdue(DateTime today) =>
        OverdueSince is { } since && since.Date < today.Date ? (today.Date - since.Date).Days : 0;
}

public record FineractSchedulePeriod(
    int Period,
    DateTime FromDate,
    DateTime DueDate,
    decimal PrincipalDue,
    decimal PrincipalPaid,
    decimal PrincipalOutstanding,
    decimal InterestDue,
    decimal InterestPaid,
    decimal InterestOutstanding,
    decimal FeeChargesDue,
    decimal PenaltyChargesDue,
    decimal TotalDue,
    decimal TotalPaid,
    decimal TotalOutstanding,
    bool Complete
);

// Loan Products
public record FineractLoanProduct(
    int Id,
    string Name,
    string ShortName,
    string? Description,
    string CurrencyCode,
    string CurrencySymbol,
    decimal MinPrincipal,
    decimal DefaultPrincipal,
    decimal MaxPrincipal,
    decimal DefaultInterestRatePerPeriod,
    decimal? MinInterestRatePerPeriod,
    decimal? MaxInterestRatePerPeriod,
    decimal AnnualInterestRate,
    string InterestRateFrequencyType,  // "Per month", "Per year"
    int DefaultNumberOfRepayments,
    int? MinNumberOfRepayments,
    int? MaxNumberOfRepayments,
    int RepaymentEvery,
    string RepaymentFrequencyType,     // "Months", "Weeks", "Days"
    string AmortizationType,           // "Equal installments", "Equal principal payments"
    string InterestType,               // "Declining Balance", "Flat"
    int TransactionProcessingStrategyId,
    DateTime? StartDate,
    DateTime? CloseDate,
    bool IsActive,
    /// <summary>
    /// Fees configured on the product. Core banking applies a charge only when the create request
    /// lists it, so booking sends these (less any the caller excludes) — which makes them the
    /// authoritative statement of what the borrower will be charged, and the only safe source for
    /// the fee lines on an offer letter.
    /// <para>
    /// Null and empty both mean "none defined"; read it through <see cref="ProductCharges"/> rather
    /// than directly. Optional so the many callers that only want principal and rate bounds are
    /// unaffected.
    /// </para>
    /// </summary>
    IReadOnlyList<FineractLoanProductCharge>? Charges = null,
    int? GraceOnPrincipalPayment = null,
    int? GraceOnInterestPayment = null,
    /// <summary>Whether a loan may set its own repayment interval and grace period. Core banking
    /// silently replaces a term the product does not allow to be overridden with the product's own,
    /// so a caller relying on one has to check these first. Null when core banking did not say.</summary>
    bool? AllowsRepaymentEveryOverride = null,
    bool? AllowsGraceOverride = null
)
{
    /// <summary>The product's fees, never null.</summary>
    public IReadOnlyList<FineractLoanProductCharge> ProductCharges => Charges ?? [];

    /// <summary>
    /// Why a loan on this product cannot be booked as <paramref name="tenorMonths"/> monthly periods
    /// with the first <paramref name="graceMonths"/> free of repayment, or null when it can. Core
    /// banking does not refuse such a loan on a product that forbids it: it swaps in the product's
    /// own interval and grace and books something else (a 6-month dry-season loan on a product
    /// repaid every 9 months would become 6 repayments 9 months apart). So the check is made here.
    /// </summary>
    public string? CannotBookMonthlyWithGrace(int tenorMonths, int graceMonths)
    {
        if (RepaymentEvery != 1 && AllowsRepaymentEveryOverride != true)
            return $"The core banking product \"{Name}\" repays every {RepaymentEvery} months and does not let a loan "
                + "set its own repayment interval. Ask the core banking team to allow the repayment interval to be "
                + "overridden on this product, or to set it to one month.";
        if (AllowsGraceOverride != true
            && ((GraceOnPrincipalPayment ?? 0) != graceMonths || (GraceOnInterestPayment ?? 0) != graceMonths))
            return $"The core banking product \"{Name}\" does not let a loan set its own grace period, which this loan "
                + $"needs ({graceMonths} months). Ask the core banking team to allow the grace on principal and "
                + "interest payment to be overridden on this product.";
        if (MinNumberOfRepayments is { } min && tenorMonths < min || MaxNumberOfRepayments is { } max && tenorMonths > max)
            return $"The core banking product \"{Name}\" allows {MinNumberOfRepayments}-{MaxNumberOfRepayments} repayment "
                + $"periods; this loan needs {tenorMonths} (one a month, grace months included). Ask the core banking team "
                + "to widen the product's minimum and maximum number of repayments.";
        return null;
    }
}

/// <summary>
/// One fee configured on a loan product. <paramref name="CalculationType"/> is what tells a reader
/// whether <paramref name="Amount"/> is naira or a percentage ("Flat" versus "% Approved Amount"),
/// so the two must always be presented together — an amount of 1 means a flat ₦1 or 1% depending on
/// it.
/// </summary>
public record FineractLoanProductCharge(
    int Id,
    string Name,
    decimal Amount,
    string CalculationType,
    string TimeType,
    string? CurrencyCode,
    // Core banking's chargeTimeType id (1 Disbursement, 2 Specified due date, 8 Instalment fee,
    // 9 Overdue instalment, 12 Tranche disbursement). Booking keys on this, not on TimeType's
    // display text. 0 when unknown.
    int TimeTypeId = 0)
{
    public const int SpecifiedDueDateTimeType = 2;
    public const int OverdueInstallmentTimeType = 9;

    /// <summary>True when Amount is a percentage rather than a naira figure.</summary>
    public bool IsPercentage =>
        CalculationType.Contains('%', StringComparison.Ordinal)
        || CalculationType.Contains("percent", StringComparison.OrdinalIgnoreCase);

    /// <summary>The fee as it should read on a document: "1% of approved amount" or "NGN 5,000.00".</summary>
    /// Core banking names its percentage basis "% Amount" (of the loan amount), which reads as noise
    /// on a letter, so that one is spelled out; any other basis is kept in its own words.
    public string Display => IsPercentage
        ? string.Equals(CalculationType.Trim(), "% Amount", StringComparison.OrdinalIgnoreCase)
            ? $"{Amount:0.##}% of the loan amount"
            : $"{Amount:0.##}% ({CalculationType})"
        : $"{CurrencyCode ?? "NGN"} {Amount:N2}";
}
