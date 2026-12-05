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
