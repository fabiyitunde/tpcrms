namespace CRMS.Domain.Aggregates.Cash;

// Cash repayment and bank reconciliation (CRMS-LR-010, CRMSQA#14). Every enum here is persisted by name:
// never rename a member, only add.

/// <summary>An approved account the bank collects repayments into, or a virtual account under one that
/// names one facility (channel B, matched first).</summary>
public enum CashCollectionAccountKind
{
    CollectionAccount,
    VirtualAccount,
}

public enum CashCollectionAccountStatus
{
    PendingApproval,
    Active,
    Rejected,
    Retired,
}

/// <summary>The statement formats the import reads (channel F).</summary>
public enum CashStatementFormat
{
    Csv,
    Mt940,
}

public enum CashLineDirection
{
    Credit,
    Debit,
}

/// <summary>How the money reached the collection account, as far as the statement says.</summary>
public enum CashLineChannel
{
    /// <summary>Channel A: a transfer into the collection account.</summary>
    Transfer,
    /// <summary>Channel C: a deposit over the counter at a branch.</summary>
    BranchDeposit,
    /// <summary>Channel B: a payment into a virtual account under the collection account.</summary>
    VirtualAccount,
    Unknown,
}

/// <summary>
/// What the CRMS has done with one statement line. Posting progress is the posting instruction's and is
/// never copied here; <see cref="CashPaymentStage"/> works the issue's status names out from both.
/// </summary>
public enum CashLineStatus
{
    /// <summary>Read from an approved account's statement: the bank confirms the money arrived.</summary>
    Received,
    /// <summary>Matched to one facility by virtual account, payment reference or payer account, or proposed
    /// by a person; not yet put forward for approval.</summary>
    Matched,
    /// <summary>A two-person approval of the match and amount is open.</summary>
    AwaitingApproval,
    /// <summary>The approved amount was raised as a posting instruction (FT-002) with the orchestrator.</summary>
    PostingRaised,
    /// <summary>Held in suspense: not identified, ambiguous, in another currency, for an ineligible loan, disputed.</summary>
    Suspense,
    /// <summary>The bank later took the money back (a returned payment or chargeback).</summary>
    Returned,
    /// <summary>A debit on the collection account that is not a repayment (bank charges, sweeps out). Kept for the
    /// statement totals only.</summary>
    NotARepayment,
    /// <summary>A debit that returns an earlier credit; linked to it.</summary>
    ReturnOfCredit,
    /// <summary>Reserved on the loan as the cash component of a mixed repayment (CRMS-LR-011): the mixed repayment's own
    /// approval and FT-004 posting carry it, never the collection route's.</summary>
    ReservedForMixed,
}

/// <summary>How a line was attributed to a facility, strongest first (CS-MATCH). Never by name, amount or narration.</summary>
public enum CashMatchMethod
{
    VirtualAccount,
    PaymentReference,
    PayerAccount,
    Manual,
}

public enum CashSuspenseReason
{
    /// <summary>Nothing on the line names a facility or a known payer.</summary>
    Unidentified,
    /// <summary>More than one facility matches at the strongest level that matched.</summary>
    Ambiguous,
    CurrencyMismatch,
    /// <summary>The facility is closed, not disbursed or otherwise cannot take a repayment.</summary>
    LoanIneligible,
    /// <summary>The part of a receipt above what the loan owed (CT-06): held pending BOA's treatment (Dec 4).</summary>
    Excess,
    Disputed,
    /// <summary>The approval of the match was rejected; the money waits for a person.</summary>
    MatchRejected,
    /// <summary>The posting failed or was refused and the money is back with a person.</summary>
    PostingNotMade,
}

public enum CashSuspenseStatus
{
    Open,
    /// <summary>An allocation to a facility is waiting for its four-stage approval or its posting.</summary>
    AllocationPending,
    /// <summary>A release to BOA operations (refund to the payer, return to sender) waits for a second person.</summary>
    ReleasePending,
    /// <summary>Nothing left: allocated, released or both.</summary>
    Resolved,
}

public enum CashSuspenseActionType
{
    Opened,
    AllocationRequested,
    AllocationPosted,
    AllocationWithdrawn,
    ReleaseRequested,
    ReleaseConfirmed,
    ReleaseRejected,
    OwnerAssigned,
    Note,
}

/// <summary>What the CRMS does with a payment notice: it only helps matching (C1, Dec 5).</summary>
public enum CashPaymentNoticeStatus
{
    /// <summary>Recorded, unverified; no effect on any balance.</summary>
    Received,
    /// <summary>A statement line the bank confirmed carries the notice's bank reference.</summary>
    LinedUp,
}

/// <summary>Three-way reconciliation of one receipt: the bank credit, the core banking loan posting, the CRMS record (§11).</summary>
public enum CashReconciliationState
{
    NotChecked,
    Reconciled,
    BankConfirmedPostingPending,
    PostingConfirmedBankPending,
    AmountMismatch,
    FacilityMismatch,
    DuplicateSuspected,
    ReversalMismatch,
    UnknownOutcome,
    ManualReviewRequired,
}

public enum CashReconciliationRunStatus
{
    Running,
    Completed,
    Failed,
}

/// <summary>
/// The issue's payment status model (§4), worked out from the line, its approval and its posting instruction so
/// nothing stores a second status that can disagree (CS-STATUS). Bank-confirmed, posted and reconciled stay distinct.
/// </summary>
public enum CashPaymentStage
{
    PaymentInitiated,
    NotificationReceived,
    PendingBankVerification,
    BankConfirmed,
    Unmatched,
    MatchedPendingAllocation,
    PendingPosting,
    PostingUnknown,
    PostingConfirmed,
    Reconciled,
    Suspense,
    Rejected,
    ReversalPending,
    Reversed,
    ReconciliationHold,
}
