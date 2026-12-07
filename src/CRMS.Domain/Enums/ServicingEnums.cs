namespace CRMS.Domain.Enums;

// Loan servicing (CRMS-LR-003 onwards). Persisted by name, like every other enum: add members, never
// rename them.

/// <summary>Which of the three loan products a facility was booked from. They share almost nothing
/// else, so a facility always says which one it belongs to.</summary>
public enum FacilityTrack
{
    Corporate,
    Namp,
    Rhshf,
}

/// <summary>Who is legally liable on the facility (CRMS-LR-003 FR-009). CooperativeMember and Esp are
/// for CPF and NAPEIFP, which the CRMS does not book yet.</summary>
public enum FacilityBorrowerType
{
    Fac,
    Corporate,
    Individual,
    CooperativeMember,
    Esp,
}

/// <summary>
/// Where the facility stands as a loan, kept apart from the credit decision and the offer (FR-002).
/// Booked means core banking holds an approved loan that has not been disbursed; Active means the
/// money moved and the loan is being repaid.
/// </summary>
public enum CreditFacilityStatus
{
    BookingRequested,
    /// <summary>Core banking created the loan but has not approved it, or is holding a step for a second
    /// user there.</summary>
    BookingPending,
    /// <summary>Core banking did not confirm a step, so whether it took effect is not known. Resolved by
    /// reading the loan back, never by booking again.</summary>
    PendingReconciliation,
    Booked,
    Active,
    Settled,
    Overpaid,
    Cancelled,
    /// <summary>A booking attempt failed before core banking created any loan.</summary>
    BookingFailed,
}

/// <summary>What one booking attempt came back with.</summary>
public enum FacilityBookingOutcome
{
    Disbursed,
    /// <summary>Core banking created the loan (and may have approved it) but did not disburse it.</summary>
    CreatedNotDisbursed,
    AwaitingCoreBankingApproval,
    OutcomeUnconfirmed,
    /// <summary>Refused or failed before a loan existed, or a CRMS-side check stopped it.</summary>
    Failed,
    /// <summary>Not an attempt: the facility was created at startup from a loan the CRMS had already
    /// recorded as disbursed before facilities existed.</summary>
    BackFilled,
}

// ── Core banking read-back, balance projection and reconciliation (CRMS-LR-005, LR-006, LR-010) ──

/// <summary>Where a financial event came from. Core banking is the only source in wave A; the CRMS
/// records what core banking posted and never posts a balance of its own.</summary>
public enum FinancialEventSource
{
    CoreBanking,
}

/// <summary>
/// What a mirrored core banking transaction was. Reversal and RepaymentAdjustment are never core
/// banking's own types: the CRMS appends them when core banking marks a transaction reversed, or
/// replays a loan and changes a transaction's split, so the original row is never edited.
/// </summary>
public enum LoanFinancialEventType
{
    Disbursement,
    Repayment,
    RepaymentAdjustment,
    Reversal,
    Charge,
    Waiver,
    Accrual,
    Writeoff,
    Refund,
    Other,
}

/// <summary>How money reached the loan, as far as core banking's record shows it.</summary>
public enum RepaymentChannel
{
    StandingInstruction,
    Teller,
    GrainOffset,
    Api,
    Unknown,
}

/// <summary>How far a financial event has gone. Only Posted exists in wave A: the CRMS mirrors only what
/// core banking has already posted, so nothing pending ever reduces a balance.</summary>
public enum FinancialConfirmationStatus
{
    Posted,
}

/// <summary>Whether a balance can be trusted. Unavailable means core banking could not be read, and
/// then no figure is shown, never a zero.</summary>
public enum ServicingReconciliationStatus
{
    Clean,
    Mismatch,
    Stale,
    Unavailable,
}

public enum ServicingReconciliationTrigger
{
    Scheduled,
    Manual,
}

public enum ServicingReconciliationRunStatus
{
    Running,
    Completed,
    Failed,
}

/// <summary>A difference between the CRMS's record and core banking's. Each one is held for a person;
/// nothing is adjusted to make the two agree.</summary>
public enum ServicingExceptionType
{
    CoreBankingUnavailable,
    LoanReferenceMismatch,
    BookedPrincipalMismatch,
    DrawnPrincipalMismatch,
    FacilityStatusMismatch,
    PrincipalRepaidMismatch,
    InterestRepaidMismatch,
    FeesRepaidMismatch,
    PenaltiesRepaidMismatch,
    OutstandingPrincipalMismatch,
    TransactionMissingFromCoreBanking,
    ReversalWithdrawn,
    LoanOverpaid,
    /// <summary>Core banking's nightly debit took money from the borrower's account for the loan, but
    /// core banking holds no loan repayment for it (CRMS-LR-010 CS-RECON3).</summary>
    DebitWithoutLoanPosting,

    // The booking against its case (CRMS-LR-006 section 5, L6-BOOKVAL; INT-003 to INT-006). Checked while the
    // ServicingPortalLifecycleUpdates switch is on; a booking that fails one is held from the portal until a
    // person resolves it.
    /// <summary>The facility names a different FAC from its case.</summary>
    FacilityBorrowerMismatch,
    FacilityProgrammeMismatch,
    FacilitySeasonMismatch,
    /// <summary>The EOPs the case finances no longer add up to the amount the facility was booked for, or one
    /// has no EOP id.</summary>
    FacilityEopMismatch,
    /// <summary>The principal booked, or its currency, differs from what the case approved.</summary>
    FacilityAmountMismatch,
    /// <summary>The facility was booked on an offer that is not the case's accepted offer for the cycle.</summary>
    FacilityOfferVersionMismatch,
    /// <summary>A case booked in core banking (an RH-SHF disbursement recorded as booked) has no facility record
    /// (CRMS-LR-006 L6-RECDET). Held against no facility: its reference is the case and cycle.</summary>
    FacilityMissing,
}

public enum ServicingExceptionSeverity
{
    Low,
    Medium,
    High,
}

/// <summary>Open until a person resolves it. Cleared means a later run found the two records agree
/// again; the row stays as the audit of the difference.</summary>
public enum ServicingExceptionStatus
{
    Open,
    Cleared,
    Resolved,
}

/// <summary>One step in closing an exception by hand (CRMS-LR-006 L6-EXC). One person proposes a
/// resolution and a different person confirms or rejects it. The read-back adds a row when it
/// supersedes a proposal (the figures moved) or clears the exception itself.</summary>
public enum ServicingExceptionResolutionAction
{
    Requested,
    Confirmed,
    Rejected,
    Superseded,
    Cleared,
}

/// <summary>The independent version streams of portal updates (LR-006 L6-ORDER).</summary>
public enum ServicingPortalEventFamily
{
    Repayment,
    Balance,
    Facility,
    Schedule,
}
