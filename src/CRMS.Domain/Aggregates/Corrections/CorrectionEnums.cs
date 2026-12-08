namespace CRMS.Domain.Aggregates.Corrections;

// Reversals, cancellations and exception management (CRMS-LR-014, CRMSQA#18). Every enum here is persisted by name:
// never rename a member, only add.

/// <summary>
/// The issue's transaction correction classification (§3, RC-001 to RC-007). Worked out by the eligibility services from
/// where the original stands with core banking, never chosen freely by the requester.
/// </summary>
public enum CorrectionClassification
{
    /// <summary>RC-001. Never submitted to core banking: cancelled through its own lifecycle, keeping the instruction and the reason.</summary>
    UnpostedCancellation,
    /// <summary>RC-002. Sent but its outcome is not known: never cancelled as if unposted; the outcome is established first.</summary>
    SubmittedUnconfirmed,
    /// <summary>RC-003. Confirmed by core banking: corrected only by an authorised reversal (core banking's undo).</summary>
    ConfirmedReversal,
    /// <summary>RC-004. Part of a confirmed posting reversed (core banking's adjust: the original undone and the rest re-posted).</summary>
    PartialReversal,
    /// <summary>RC-005. A suspected duplicate: investigated in the exception register, never reversed on similarity alone.</summary>
    DuplicatePosting,
    /// <summary>RC-006. A reconciliation exception, resolved on authoritative evidence.</summary>
    ReconciliationException,
    /// <summary>RC-007. A non-financial correction (a narrative, a reference, a note): recorded, never posted, never a reversal.</summary>
    AdministrativeCorrection,
}

/// <summary>What a correction request does.</summary>
public enum CorrectionKind
{
    /// <summary>Stops an instruction or approval that has not reached core banking.</summary>
    Cancellation,
    /// <summary>Undoes all or part of a confirmed repayment in core banking (FT-007).</summary>
    Reversal,
    /// <summary>Compensates incorrect or duplicate interest with an approved adjustment (FT-008); history is not rewritten.</summary>
    InterestCorrection,
    /// <summary>Compensates an incorrect or duplicate charge with an approved adjustment (FT-008); history is not rewritten.</summary>
    ChargeCorrection,
    /// <summary>Records a metadata correction (RC-007). Nothing is sent to core banking.</summary>
    AdministrativeCorrection,
}

/// <summary>
/// Where a correction request stands. Approval state is the LR-012 engine's and posting state the LR-013 orchestrator's;
/// this only says which step of the issue's workflow (§5, §6) the request has reached.
/// </summary>
public enum CorrectionStatus
{
    /// <summary>Raised; its approval is being put together.</summary>
    Requested,
    /// <summary>Waiting for the stages the approval matrix names.</summary>
    AwaitingApproval,
    /// <summary>Approved; waiting to be carried out.</summary>
    Approved,
    /// <summary>Cannot go on yet: the original's outcome is unknown (RC-002), or a switch is off. Nothing was sent.</summary>
    OnHold,
    /// <summary>The reversal or adjustment is with the posting orchestrator: sent or being sent, not yet confirmed.</summary>
    Executing,
    /// <summary>Core banking confirmed it; the GL journal and the CRMS's record are still being checked (Stage H).</summary>
    ReconciliationPending,
    /// <summary>Done: cancelled, or reversed and reconciled with core banking, its GL and the CRMS's record.</summary>
    Completed,
    /// <summary>The approval was turned down or cancelled. Nothing was changed.</summary>
    Rejected,
    /// <summary>The requester withdrew it before any decision. Nothing was changed.</summary>
    Withdrawn,
    /// <summary>Core banking refused the reversal, or the original moved on before the cancellation: the original stands.</summary>
    Failed,
}

/// <summary>Why a correction is asked for. Reported on the request and to the portal.</summary>
public enum CorrectionReasonCode
{
    BankChargeback,
    BankReturn,
    DuplicatePosting,
    WrongFacility,
    WrongBorrower,
    WrongAmount,
    GrainOffsetInvalid,
    InterestError,
    DuplicateInterest,
    ChargeError,
    DuplicateCharge,
    OperatorError,
    CustomerDispute,
    Other,
}

/// <summary>
/// The issue's exception categories (§12). An exception's category is worked out from its type unless a person raised it
/// with one; the register filters on it.
/// </summary>
public enum FinancialExceptionCategory
{
    PostingUnknown,
    DuplicateSuspected,
    MissingCBSPosting,
    MissingGLJournal,
    AmountMismatch,
    CurrencyMismatch,
    FacilityMismatch,
    BorrowerMismatch,
    ReversalMismatch,
    AllocationMismatch,
    BankReconciliationMismatch,
    GrainSettlementConflict,
    SuspenseMismatch,
    InterestCalculationMismatch,
    HistoricalDataConflict,
    /// <summary>A difference none of the issue's categories describes (a booking or schedule check, say).</summary>
    Other,
}

/// <summary>
/// The issue's exception lifecycle (§13), held on the one register beside its open/cleared/resolved status. A material
/// exception is never closed by setting a stage: closing needs a confirmed resolution and evidence.
/// </summary>
public enum FinancialExceptionStage
{
    Open,
    Assigned,
    UnderInvestigation,
    AwaitingExternalConfirmation,
    PendingCorrectionApproval,
    CorrectionInProgress,
    ReconciliationPending,
    Resolved,
    Closed,
    Reopened,
}
