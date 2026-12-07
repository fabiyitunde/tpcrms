namespace CRMS.Domain.Aggregates.Commodity;

// Exchange and e-WR verification and commodity valuation (CRMS-LR-008, CRMSQA#12). Every enum here is
// persisted by name: never rename a member, only add.

/// <summary>The settlement route a quantity of grain is valued and allocated for (LR-008 VAL-002, §7).</summary>
public enum CommodityRoute
{
    /// <summary>An ordinary GMP sale, settled in cash to the FAC.</summary>
    OrdinarySale,
    /// <summary>A debt offset: the grain repays a loan, through the posting workflow only (VAL-010).</summary>
    LoanOffset,
}

/// <summary>Where a commodity price version is in its own two-person life (VAL-003).</summary>
public enum CommodityPriceStatus
{
    PendingApproval,
    Active,
    Superseded,
    Rejected,
}

/// <summary>What the exchange or registry says of the receipt itself (WR-007).</summary>
public enum ReceiptRegistryStatus
{
    Unknown,
    Active,
    Cancelled,
    Expired,
    Suspended,
    Disputed,
}

/// <summary>Whether the FAC is entitled to use the receipt's quantity (WR-002).</summary>
public enum ReceiptOwnershipStatus
{
    Unknown,
    Confirmed,
    Mismatch,
}

/// <summary>Pledges, liens, locks and disputes the registry reports on the receipt (WR-006).</summary>
public enum ReceiptEncumbranceStatus
{
    Unknown,
    Clear,
    Pledged,
    Locked,
    Disputed,
}

/// <summary>
/// Where the CRMS's verification of one e-WR stands. Only <see cref="Verified"/> (and fresh) lets grain be
/// valued, allocated or pledged; nothing reaches it without either an authoritative exchange answer or a
/// manual verification recorded by one officer and confirmed by a second.
/// </summary>
public enum ReceiptVerificationStatus
{
    /// <summary>Registered, or the exchange could not be reached: never approved (WR-010).</summary>
    PendingVerification,
    /// <summary>A manual verification is recorded and waits for a second officer.</summary>
    AwaitingConfirmation,
    Verified,
    /// <summary>Something needs authority before the receipt can be used: wrong owner, encumbered, disputed,
    /// suspended, a quantity or warehouse mismatch (EWR-003, EWR-005).</summary>
    Held,
    /// <summary>Unknown receipt, wrong commodity, or a grade with no approved price (EWR-002, EWR-008, EWR-009).</summary>
    Rejected,
    /// <summary>Cancelled or expired (EWR-004).</summary>
    Ineligible,
    /// <summary>A confirmed verification withdrawn by two officers. The history stays (EWR-024).</summary>
    Reversed,
}

/// <summary>Who supplied the facts a verification rests on.</summary>
public enum ReceiptVerificationSource
{
    None,
    Manual,
    Exchange,
}

/// <summary>A two-person step waiting on a receipt.</summary>
public enum ReceiptPendingAction
{
    None,
    ManualVerification,
    Reversal,
}

/// <summary>One line of a receipt's history. Each is written once and never changed.</summary>
public enum ReceiptHistoryAction
{
    Registered,
    ExchangeChecked,
    ExchangeUnavailable,
    ExchangeInvalidResponse,
    ManualRecorded,
    ManualConfirmed,
    ManualRejected,
    StatusNoticeApplied,
    StatusNoticeOutOfOrder,
    ReversalRequested,
    ReversalConfirmed,
    ReversalRejected,
    QuantityReserved,
    QuantityReleased,
    QuantitySettled,
    PledgeRecorded,
    PledgeCleared,
    DuplicateRefused,
    /// <summary>The valuation fixed at verification (accepted tonnes at the approved prices in force).</summary>
    ValuationFixed,
}

/// <summary>Where the valuation of one LR-007 allocation stands (§7, §8).</summary>
public enum CommodityValuationStatus
{
    /// <summary>Raised by the FC maker; its tonnes are already claimed on the receipt so a concurrent valuation cannot take them.</summary>
    PendingApproval,
    Approved,
    Rejected,
    /// <summary>A release is recorded and waits for a second person; the tonnes stay claimed until then.</summary>
    ReleasePending,
    Released,
    /// <summary>The posting (offset) or the cash settlement was confirmed. Never released afterwards.</summary>
    Settled,
}

/// <summary>An itemised line on a valuation (VAL-006, VAL-007).</summary>
public enum CommodityValuationItemKind
{
    /// <summary>An approved quality or grade adjustment.</summary>
    Adjustment,
    /// <summary>An authorised deduction (storage, handling, levy...).</summary>
    Deduction,
}

/// <summary>A warehouse receipt taken as security for a loan (WR-006, LR-008 Dec 1).</summary>
public enum ReceiptPledgeStatus
{
    PendingApproval,
    Active,
    ReleasePending,
    Released,
    Rejected,
}

/// <summary>What happened to a status notice relayed from an exchange (EWR-011, EWR-012).</summary>
public enum ReceiptNoticeOutcome
{
    Applied,
    /// <summary>Older than the last notice applied: recorded, never applied over newer state.</summary>
    OutOfOrder,
    /// <summary>For a receipt the CRMS does not hold.</summary>
    UnknownReceipt,
}
