namespace CRMS.Domain.Aggregates.Approvals;

/// <summary>
/// The money actions the approval engine governs (CRMS-LR-012 §4). Persisted by name: never rename a
/// member, only add.
/// </summary>
public enum ApprovalActionType
{
    /// <summary>A repayment core banking collected itself (nightly debit, overdue sweep, a teller posting
    /// the CRMS picks up). No manual stage: reconciliation only.</summary>
    AutomaticCollection,
    /// <summary>The CRMS's money side of a grain (commodity) offset; the portal's chain covers the grain facts.</summary>
    GrainOffset,
    /// <summary>Manual matching of cash received in a collection account to a loan.</summary>
    ManualCollectionMatch,
    /// <summary>Resolving a posting whose outcome core banking never confirmed.</summary>
    UnknownPostingResolution,
    /// <summary>Resolving a reconciliation exception where no money moves.</summary>
    NoMoneyExceptionResolution,
    SuspenseAllocation,
    Refund,
    Reversal,
    Adjustment,
    SettlementCorrection,
    /// <summary>What happens to value received above what the loan can take.</summary>
    ExcessValueResolution,
    /// <summary>Booking an approved offer as a loan in core banking (CRMS-LR-003 FR-006). The booking maker
    /// raises it; by default GM Finance approves it, and the booking goes to core banking only after.</summary>
    FacilityBooking,
    /// <summary>A drawdown on a booked facility's approved limit (CRMS-LR-003 FR-004, BD-04): one core
    /// banking disbursement, approved by a second person before it is sent.</summary>
    FacilityDrawdown,
    /// <summary>Linking a loan core banking already holds (a Wet Season or other historical loan) to a CRMS
    /// facility without booking it again (CRMS-LR-003 FR-016).</summary>
    HistoricalFacilityLink,
    /// <summary>Releasing a repayment reservation that was never posted (CRMS-LR-011): the room it held on the loan is freed.
    /// No money moves, so a reconciliation difference on the loan does not hold it; a reservation whose posting is in flight
    /// or unknown is never released.</summary>
    ReservationRelease,
    /// <summary>Giving back the tonnes of a reversed grain offset so the portal may reallocate them (CRMS-LR-009, LR-014
    /// X2): reversed grain is held and never reallocated without this separate approval. No money moves.</summary>
    ReversedGrainRelease,
    /// <summary>Cancelling a money instruction or approval before it reaches core banking (CRMS-LR-014 RC-001, §5): the
    /// instruction is stopped and its reservations let go. No money moves, so a reconciliation difference on the loan does
    /// not hold it.</summary>
    CorrectionCancellation,
    /// <summary>Certifying a historical facility's opening balance (CRMS-LR-015 H-CERT): IC maker, IC checker, FC maker and FC
    /// checker on one immutable snapshot, by four different people, none of them the preparer. The amount is the opening
    /// total, which is zero for a settled loan (HFC-004). Nothing is posted: activation only links the loan.</summary>
    HistoricalOpeningCertification,
    /// <summary>Approving a programme adapter's financing (CRMS-LR-019 CPF-004, NAP-005): the approved amount, the legal borrower structure
    /// and any member sub-limits a programme application is booked on. Raised by a credit officer; never decided by them. The subject is
    /// the programme application (no facility exists yet), so the request names the application's id and reference.</summary>
    ProgrammeCreditApproval,
    /// <summary>Applying a confirmed REA subsidy receipt to a NAPEIFP ESP loan's principal (CRMS-LR-019 NAP-008, ADP-013, DOD-08): allowed only
    /// where the product policy carries the approved treatment rule, for at most what two people confirmed as received. Posted by the
    /// LR-013 orchestrator as FT-008, never written to a balance. The subject is the ESP's facility.</summary>
    ProgrammeSubsidyTreatment,
    /// <summary>Signing off a release gate, G1 to G7 (CRMS-LR-020): two people other than the one who put the gate forward
    /// confirm that its criteria are met on the evidence recorded. Nothing is posted; the amount is zero.</summary>
    ReleaseGateSignOff,
    /// <summary>Signing off gate G8, BOA's production activation for a programme (CRMS-LR-020 §10): the production posting
    /// switches cannot be turned on for that programme until this is approved and recorded. Nothing is posted; the amount
    /// is zero.</summary>
    ProductionActivationSignOff,
}

/// <summary>
/// The four approval stages, in the only order they may run: Internal Control before Financial Control,
/// maker before checker. A request needs some or all of them, as the matrix says.
/// </summary>
public enum ApprovalStage
{
    InternalControlMaker = 1,
    InternalControlChecker = 2,
    FinancialControlMaker = 3,
    FinancialControlChecker = 4,
}

/// <summary>
/// Approval state only; posting state is the posting orchestrator's and is never kept here (§9).
/// Submitted: waiting for its first stage. Pending: at least one stage done, waiting at
/// <see cref="ApprovalRequest.CurrentStage"/>.
/// </summary>
public enum ApprovalRequestStatus
{
    Draft,
    Submitted,
    Pending,
    Approved,
    Returned,
    Rejected,
    Cancelled,
}

public enum ApprovalDecisionOutcome
{
    /// <summary>A maker's recommendation to approve. Never final.</summary>
    Recommend,
    /// <summary>A checker's approval of the stage.</summary>
    Approve,
    /// <summary>Back to the requester for correction; makes a new version.</summary>
    Return,
    /// <summary>A checker turns the request down for good.</summary>
    Reject,
    /// <summary>A maker sends a request that needs fewer stages through all four.</summary>
    Escalate,
}

public enum ApprovalRequestEventType
{
    Created,
    Amended,
    EvidenceAdded,
    Submitted,
    Decided,
    Returned,
    Escalated,
    Resubmitted,
    Approved,
    Rejected,
    Cancelled,
    ExecutionClaimed,
}

/// <summary>Where a matrix version is in its own two-person life.</summary>
public enum ApprovalMatrixStatus
{
    Draft,
    PendingApproval,
    Active,
    Superseded,
    Rejected,
}

public enum ApprovalDelegationStatus
{
    PendingApproval,
    Active,
    Rejected,
    Revoked,
}
