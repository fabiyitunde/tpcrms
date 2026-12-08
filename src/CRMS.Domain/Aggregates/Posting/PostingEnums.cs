namespace CRMS.Domain.Aggregates.Posting;

// The posting orchestrator (CRMS-LR-013, CRMSQA#17). Every enum here is persisted by name: never rename a
// member, only add.

/// <summary>The financial transaction types of CRMS-LR-013 §3, FT-001 to FT-010.</summary>
public enum FinancialTransactionType
{
    /// <summary>FT-001. Core banking disburses at booking; the CRMS consumes its confirmation.</summary>
    PrincipalDisbursement,
    /// <summary>FT-002. A verified cash repayment.</summary>
    CashRepayment,
    /// <summary>FT-003. An approved grain (commodity) debt offset.</summary>
    GrainOffset,
    /// <summary>FT-004. One component (cash or grain) of a mixed repayment, confirmed on its own.</summary>
    MixedRepayment,
    /// <summary>FT-005. Core banking accrues and posts interest; the CRMS consumes its confirmation.</summary>
    InterestPosting,
    /// <summary>FT-006. An approved fee or charge added to the loan.</summary>
    Charge,
    /// <summary>FT-007. The reversal (undo) of a confirmed repayment.</summary>
    RepaymentReversal,
    /// <summary>FT-008. An independently approved correction (core banking's goodwill credit).</summary>
    FinancialAdjustment,
    /// <summary>FT-009. Refund of value above what the loan owed (core banking's credit balance refund).</summary>
    RefundOrExcess,
    /// <summary>FT-010. The repayment that settles everything outstanding; reconciled only once core banking closes the loan.</summary>
    FinalSettlement,
}

/// <summary>
/// Where an instruction stands with core banking. Draft until its approval is verified; Approved once it is;
/// Queued once ready to send; Sending while the call is out (persisted before the call); Sent when core
/// banking answered success but the read-back has not yet shown it; Unknown when the answer was lost or
/// ambiguous, resolved only by reading the loan back; Confirmed once the read-back shows it; Rejected when
/// core banking refused it and the read-back shows nothing; Failed when it was stopped before it was sent,
/// or an Unknown was found by two people to have never reached core banking; Reversed once a confirmed
/// reversal undid all of it (a partial reversal leaves it Confirmed, with what stands recorded on it).
/// </summary>
public enum PostingStatus
{
    Draft,
    Approved,
    Queued,
    Sending,
    Sent,
    Unknown,
    Confirmed,
    Rejected,
    Failed,
    Reversed,
}

/// <summary>The approval side of an instruction, held apart from core banking's and the GL's (§5).</summary>
public enum PostingApprovalStatus
{
    /// <summary>The approval has not been checked yet.</summary>
    Pending,
    /// <summary>The approval gate found every decision in place for this amount, loan and version.</summary>
    Verified,
    /// <summary>An automatic source: core banking posted it itself and the CRMS only consumes it.</summary>
    NotRequired,
    /// <summary>The gate refused the approval at the last check.</summary>
    Refused,
}

/// <summary>The GL side: core banking's journal entries for the posting, read back.</summary>
public enum PostingGlStatus
{
    NotChecked,
    /// <summary>No entries yet, inside the grace period: pending, not reconciled (CBS-018).</summary>
    Pending,
    Confirmed,
    /// <summary>Entries missing past the grace period, unbalanced, duplicated, or for the wrong amount or accounts.</summary>
    Hold,
    /// <summary>Core banking writes no journal for this kind of posting when it is made (a charge is
    /// journalled when it is accrued or paid).</summary>
    NotApplicable,
}

/// <summary>The four-way match: instruction, core banking transaction, GL entries, CRMS mirror (§9).</summary>
public enum PostingReconciliationStatus
{
    NotReconciled,
    Hold,
    Reconciled,
}

/// <summary>
/// The state machine of CRMS-LR-013 §5, worked out from the separate statuses so the issue's names can be
/// shown and sent without storing a second status that could disagree.
/// </summary>
public enum PostingLifecycleStage
{
    Draft,
    PendingApproval,
    ApprovedForPosting,
    ReadyForPosting,
    PostingSubmitted,
    PostingPending,
    PostingUnknown,
    PostingRejected,
    CBSConfirmed,
    GLPending,
    GLConfirmed,
    ReconciliationHold,
    Reconciled,
    ReversalRequested,
    ReversalPending,
    Reversed,
    /// <summary>Stopped before reaching core banking (readiness failed at the last check, or an unknown
    /// outcome was resolved as never posted). Not one of the issue's names; nothing moved.</summary>
    NotPosted,
}

/// <summary>Where an instruction came from.</summary>
public enum PostingSourceSystem
{
    /// <summary>A CRMS officer, from an approval the engine completed.</summary>
    Crms,
    /// <summary>The RH-SHF portal (a grain offset instruction, LR-009), carrying its allocation id.</summary>
    RhshfPortal,
    /// <summary>Core banking posted it itself (disbursement, interest); the CRMS consumes it.</summary>
    CoreBanking,
}

/// <summary>The part of a mixed repayment an FT-004 instruction carries.</summary>
public enum PostingComponent
{
    Cash,
    Grain,
}

/// <summary>What core banking's answer to one send came to.</summary>
public enum PostingAttemptOutcome
{
    /// <summary>Core banking answered success and named the transaction it made.</summary>
    Committed,
    /// <summary>Core banking answered success but parked it for a second user there.</summary>
    AwaitingCoreBankingApproval,
    /// <summary>Core banking refused it with a validation or business-rule error: nothing was applied.</summary>
    Rejected,
    /// <summary>No answer, a server error, or core banking's generic data-integrity error (a duplicate
    /// externalId looks exactly like this): it may or may not have been applied.</summary>
    Unknown,
    /// <summary>The CRMS's own guard stopped the call before it was made.</summary>
    Blocked,
    /// <summary>Not sent: the read-back already showed the effect (a reversal already applied).</summary>
    AlreadyApplied,
}

public enum PostingAccountMappingStatus
{
    PendingApproval,
    Active,
    Superseded,
    Rejected,
}

/// <summary>What a GL check of one core banking transaction found.</summary>
public enum GlReconciliationStatus
{
    Pending,
    Matched,
    Missing,
    Unbalanced,
    Duplicate,
    AmountMismatch,
    AccountMismatch,
}

/// <summary>Whether a GL check is of a transaction as posted or of its reversal.</summary>
public enum GlEntryKind
{
    Original,
    Reversal,
}
