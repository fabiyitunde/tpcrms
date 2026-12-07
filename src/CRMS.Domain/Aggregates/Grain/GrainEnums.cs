namespace CRMS.Domain.Aggregates.Grain;

// GMP batch classification and settlement exclusivity (CRMS-LR-007, CRMSQA#11). Every enum here is persisted by
// name: never rename a member, only add.

/// <summary>
/// The settlement route the portal approved for one allocation of a GMP batch: the issue's classifications A to E
/// (§3), as the portal sends them. The CRMS acts only on <see cref="DebtOffset"/>; it records an ordinary sale so the
/// same tonnes can never also repay a loan, and it refuses or holds the rest.
/// </summary>
public enum GmpSettlementRoute
{
    /// <summary>A. Settled through the portal's GMP cash payment. No loan effect in the CRMS.</summary>
    OrdinarySale,
    /// <summary>B. Applied against the FAC's loan through the CRMS's grain offset posting.</summary>
    DebtOffset,
    /// <summary>C. No authorised route yet: no settlement of any kind.</summary>
    Unclassified,
    /// <summary>D. Conflicting or incomplete records: both routes blocked until resolved.</summary>
    ReconciliationHold,
    /// <summary>E. A route cancelled or reversed by the portal's controlled workflow. History stays.</summary>
    CancelledOrReversed,
}

/// <summary>
/// Where one allocation stands in the CRMS. Only <see cref="Posted"/> and <see cref="Reconciled"/> mean core
/// banking applied the offset; nothing before them changes what the loan owes.
/// </summary>
public enum GrainAllocationStatus
{
    /// <summary>Refused at intake or by the CRMS approval: nothing reserved, nothing posted.</summary>
    Refused,
    /// <summary>Not yet reserved against the loan (unapproved price, reconciliation hold, the nightly debit window,
    /// core banking unreadable, or nothing left to repay). The tonnes stay claimed for this allocation.</summary>
    Held,
    /// <summary>The applied amount is reserved against the loan; waiting for the CRMS's money approval.</summary>
    Reserved,
    /// <summary>A grain offset approval was raised and is with the approvers.</summary>
    AwaitingApproval,
    /// <summary>The approval is complete; the posting is raised next (outside the nightly debit window).</summary>
    Approved,
    /// <summary>A posting instruction exists and core banking has not yet confirmed it.</summary>
    Posting,
    /// <summary>Core banking's outcome was lost; read back only, never sent again.</summary>
    PostingUnknown,
    /// <summary>Core banking holds the repayment (read back), not yet reconciled.</summary>
    Posted,
    /// <summary>Core banking holds the repayment, its GL journal agrees and the CRMS mirror holds it.</summary>
    Reconciled,
    /// <summary>Core banking refused the posting, or it was stopped before it was sent. Nothing applied.</summary>
    PostingRejected,
    /// <summary>The portal cancelled the allocation before anything was posted.</summary>
    Cancelled,
    /// <summary>The portal asked to undo a posted offset; a reversal goes through the four-stage approval.</summary>
    ReversalRequested,
    /// <summary>Core banking reversed the offset. The tonnes are held, never reallocated on their own.</summary>
    Reversed,
    /// <summary>An ordinary sale (route A) recorded so the tonnes cannot also repay a loan.</summary>
    Recorded,
    /// <summary>The portal confirmed the ordinary sale was paid.</summary>
    CashSettled,
}

/// <summary>Why an allocation is held. The tonnes stay claimed, nothing is posted.</summary>
public enum GrainHoldReason
{
    None,
    /// <summary>GMP-011: the price is not an approved one.</summary>
    UnapprovedPrice,
    /// <summary>The portal classified the allocation D, or the CRMS found conflicting records.</summary>
    ReconciliationHold,
    /// <summary>Core banking's nightly standing-instruction debit may be running on a due loan (LR-011 Dec 4).</summary>
    DebitWindow,
    /// <summary>Core banking could not be read, so what the loan owes is not known. Nothing is assumed.</summary>
    BalanceUnavailable,
    /// <summary>The loan has nothing left to repay once other reservations are counted (M2: hold the rest).</summary>
    NothingOutstanding,
    /// <summary>The batch's accepted quantity disagrees with what an earlier allocation said.</summary>
    QuantityConflict,
    /// <summary>The loan has an open reconciliation difference (MC-024): nothing is reserved on it until it is resolved.</summary>
    LoanOnHold,
    /// <summary>CRMS-LR-009 Stage C: the check just before posting found a material change since the money approval (the
    /// e-WR or valuation, the reservation, the loan, the cap). Nothing is posted; it needs a new approval, or the portal
    /// cancels and sends a new allocation.</summary>
    PostingGate,
}

/// <summary>Why an allocation was refused. Sent to the portal as its upper-case name with underscores.</summary>
public enum GrainRefusalCode
{
    None,
    Unclassified,
    InvalidRequest,
    FacilityNotFound,
    FacilityNotOpen,
    WrongFacility,
    CrossFac,
    ReceiptReused,
    DuplicateBatchReference,
    OverAllocated,
    MakerCheckerSamePerson,
    AcceptanceMissing,
    CurrencyMismatch,
    ProgrammeMismatch,
    CrmsApprovalRejected,
    PostingRejected,
    ChangedAfterReservation,
    NotEnabled,
    /// <summary>The per-loan reservation ledger refused the offset (another currency on core banking, a source already
    /// used for another amount or loan).</summary>
    ReservationRefused,
}
