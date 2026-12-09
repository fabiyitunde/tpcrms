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
    /// <summary>Cooperative Production Financing (CRMS-LR-019 slice A): a facility booked through the CPF programme adapter, for the
    /// cooperative or for one of its members as the approved borrower structure says. Its source is the programme facility mapping.</summary>
    Cpf,
    /// <summary>NAPEIFP energy-asset financing (CRMS-LR-019 slice B): a facility booked through the NAPEIFP programme adapter for the
    /// Energy Service Provider, the legal borrower (NAP-002). Its source is the programme facility mapping. NAMP is not reused.</summary>
    Napeifp,
}

/// <summary>Who is legally liable on the facility (CRMS-LR-003 FR-009), and the borrower types a product
/// version may be offered to (CRMS-LR-002). CooperativeMember, Cooperative and Esp are for CPF and
/// NAPEIFP, which the CRMS does not book yet.</summary>
public enum FacilityBorrowerType
{
    Fac,
    Corporate,
    Individual,
    CooperativeMember,
    Esp,
    /// <summary>A cooperative borrowing in its own name (CRMS-LR-002 Dec 4). Never the borrower on a
    /// member's facility: CPF books each member as the individual borrower.</summary>
    Cooperative,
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
    /// <summary>Not an attempt: a loan core banking already held was linked to the facility after two
    /// people approved it (CRMS-LR-003 FR-016). Nothing was posted.</summary>
    Linked,
}

// ── Booking requests and drawdowns (CRMS-LR-003) ──────────────────────────────────────────────────

/// <summary>
/// Where a booking request stands (FR-002, FR-006, FR-007). Kept apart from the credit decision, the offer
/// and the facility's own status. Persisted by name: only add members.
/// </summary>
public enum FacilityBookingRequestStatus
{
    /// <summary>Raised by the booking maker; waiting for the independent checker.</summary>
    AwaitingApproval,
    /// <summary>The checker approved it; nothing has gone to core banking yet.</summary>
    Approved,
    Rejected,
    /// <summary>Withdrawn by its maker before anything went to core banking.</summary>
    Cancelled,
    /// <summary>The booking instruction has gone to core banking (booking pending).</summary>
    Submitted,
    /// <summary>Core banking confirmed the loan.</summary>
    Booked,
    /// <summary>Core banking refused it before any loan existed. A retry continues the same instruction.</summary>
    Failed,
    /// <summary>Core banking did not confirm the outcome. Resolved by reading the loan back, never by booking again.</summary>
    PendingReconciliation,
    /// <summary>Still unclear after reading back; a named officer owns it (BD-09).</summary>
    UnderInvestigation,
}

/// <summary>How the facility is to be drawn: in full at booking, or in parts afterwards (BD-04).</summary>
public enum FacilityDrawdownBasis
{
    FullAtBooking,
    Progressive,
}

/// <summary>Where one drawdown stands. Persisted by name: only add members.</summary>
public enum FacilityDrawdownStatus
{
    AwaitingApproval,
    Approved,
    Rejected,
    Cancelled,
    /// <summary>Sent to core banking as a disbursement.</summary>
    Submitted,
    /// <summary>Core banking disbursed it; read back and counted.</summary>
    Confirmed,
    /// <summary>Core banking did not confirm; resolved by reading the loan back for this drawdown's reference.</summary>
    PendingReconciliation,
    /// <summary>Core banking refused it; nothing moved.</summary>
    Failed,
    /// <summary>Core banking parked the disbursement for approval by a second user there. It may still be disbursed,
    /// so it is resolved only by reading it back, never concluded as not disbursed while it waits.</summary>
    AwaitingCoreBankingApproval,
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
    /// <summary>Core banking's schedule changed without an amendment approved in the CRMS (CRMS-LR-004 GOV).
    /// The new schedule is recorded but held, not made active, until two people adopt it.</summary>
    ScheduleChangedOutsideCrms,
    /// <summary>Core banking's schedule fails a CRMS-LR-004 invariant (principal does not add up, a line's
    /// opening less principal is not its closing, a total is not its parts, or principal grows).</summary>
    ScheduleInvariantFailed,
    /// <summary>The schedule was built on a core banking product other than the facility's, or names none.</summary>
    ScheduleProductMismatch,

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

    // A posting the CRMS sent, or a transaction it mirrors, against core banking and its GL (CRMS-LR-013 §10).
    // Each is held against the instruction (subject key POST:{id}:{type}) or the core banking transaction
    // (GL:{loan}:{txn}:{kind}). An open one holds every further posting on the loan (the approval gate's
    // MC-024); no synthetic entry is ever made to hide it.
    /// <summary>Core banking answered that it posted the instruction, but the loan read back does not show it.</summary>
    PostingMissingFromCoreBanking,
    /// <summary>Core banking's GL journal for the transaction is still missing after the longer limit.</summary>
    PostingGlEntryMissing,
    /// <summary>More than one core banking transaction carries the instruction's reference.</summary>
    PostingDuplicateCbs,
    /// <summary>The GL journal holds the transaction more than once.</summary>
    PostingDuplicateGlJournal,
    /// <summary>The transaction core banking holds under the reference is on another loan.</summary>
    PostingWrongFacility,
    /// <summary>The loan core banking posted to belongs to another client than the facility's borrower.</summary>
    PostingWrongBorrower,
    /// <summary>Core banking posted, or the GL journalled, a different amount from the instruction.</summary>
    PostingAmountMismatch,
    PostingCurrencyMismatch,
    /// <summary>The GL journal hit accounts other than the approved account mapping names.</summary>
    PostingInvalidAccountMapping,
    /// <summary>Core banking's answer was lost and the read-back has not found the posting after the settle time.</summary>
    PostingOutcomeUnknown,
    /// <summary>Core banking holds the transaction but its GL journal has not appeared within the grace period.</summary>
    PostingGlDelayed,
    /// <summary>A reversal core banking confirmed does not undo what the original posted.</summary>
    PostingReversalMismatch,
    /// <summary>The CRMS mirror does not hold a transaction core banking confirmed.</summary>
    PostingStaleMirror,
    /// <summary>The GL journal's debits and credits do not balance.</summary>
    PostingUnbalancedJournal,

    // A collection-account receipt compared three ways: the bank credit, the core banking loan posting and the CRMS
    // record (CRMS-LR-010 §11, CS-RECON3). Each is held against the receipt (subject key CASH:{line}:{type}) on the
    // facility it was matched to, waits for a person, and holds further postings on the loan like any other.
    /// <summary>The bank confirmed the money but it has not reached the loan within the grace period. A reminder, not a
    /// disagreement with core banking: it does not hold the loan, since the receipt's own posting is what cures it.</summary>
    CashBankCreditNotPosted,
    /// <summary>The bank credit, the posting and the CRMS record disagree on the amount or currency.</summary>
    CashAmountMismatch,
    /// <summary>The posting, or core banking's record of it, is on a different facility from the one the receipt was matched to.</summary>
    CashFacilityMismatch,
    /// <summary>The same bank credit looks to have reached a loan more than once.</summary>
    CashDuplicateSuspected,
    /// <summary>The bank took the money back but the posting stands, or core banking reversed a posting the bank did not return.</summary>
    CashReversalMismatch,
    /// <summary>Core banking holds the posting but the CRMS record of the loan does not, past the grace period.</summary>
    CashRecordMissing,
    /// <summary>Core banking holds a CRMS cash repayment that no bank statement line or suspense item accounts for.</summary>
    CashPostingWithoutBankCredit,

    // Mixed cash and grain repayment (CRMS-LR-011 MX-H, MIX-029). Subject key MIX:{reservation or case id}:{type}.
    /// <summary>A repayment reservation has held room on the loan past the alert time without reaching core banking.</summary>
    MixedReservationStale,
    /// <summary>A consumed reservation and what core banking applied for it differ (amount, or no posting at all).</summary>
    MixedReservationMismatch,
    /// <summary>The reservations active on the loan add up to more than core banking says it now owes (a teller or the
    /// nightly debit got there first): the postings wait and the sources are cut or held.</summary>
    MixedReservationOverCap,

    // GMP batch classification and settlement exclusivity (CRMS-LR-007 §10). Each is held against the portal's
    // allocation (subject key GMP:{allocation id}:{type}): against its facility when one was found, against no facility
    // otherwise. They hold the allocation's tonnes, never the whole loan, so the approval gate's loan-wide
    // reconciliation hold (MC-024) leaves them out (ServicingExceptionScopes.QuantityScoped).
    /// <summary>The same batch reference arrived with a different warehouse receipt.</summary>
    GmpDuplicateBatchReference,
    /// <summary>A warehouse receipt already backs another batch (EX-002).</summary>
    GmpDuplicateWarehouseReceipt,
    /// <summary>An allocation asked for more tonnes than the batch has unallocated (EX-009).</summary>
    GmpQuantityOverAllocated,
    /// <summary>The allocation names a FAC other than the batch's.</summary>
    GmpWrongFac,
    /// <summary>The loan named belongs to another borrower.</summary>
    GmpWrongBorrower,
    /// <summary>No open RH-SHF loan matches the case, cycle or facility named.</summary>
    GmpWrongFacility,
    /// <summary>The price is not an approved one: held (GMP-011).</summary>
    GmpUnapprovedPrice,
    /// <summary>The batch's acceptance is not confirmed.</summary>
    GmpMissingAcceptance,
    /// <summary>The same allocation id came back with a different route or different tonnes after it was reserved (EX-007).</summary>
    GmpConflictingRoute,
    /// <summary>An ordinary sale the portal has not confirmed as paid.</summary>
    GmpPendingCashSettlement,
    /// <summary>A debt offset reserved or approved and not yet posted.</summary>
    GmpPendingDebtOffset,
    /// <summary>The offset's posting outcome is unknown; read back only, never sent again.</summary>
    GmpUnknownPostingOutcome,
    /// <summary>Core banking applied a different amount from the offset approved.</summary>
    GmpPaymentOffsetMismatch,
    /// <summary>An offset was cut to what the loan could take, or the batch's quantities do not add up.</summary>
    GmpPartialSettlementDiscrepancy,
    /// <summary>The portal asked for a posted offset to be undone; waiting for the reversal's approval and core banking.</summary>
    GmpReversalPending,

    // Warehouse receipts and commodity valuation (CRMS-LR-008 §15). Held against the receipt (subject key
    // EWR:{receipt key}:{type}) or the allocation's facility; resolving one never writes money.
    ReceiptUnknown,
    ReceiptDuplicate,
    ReceiptWrongOwner,
    ReceiptWrongCommodity,
    ReceiptWrongWarehouse,
    ReceiptWrongGrade,
    ReceiptQuantityMismatch,
    ReceiptPledged,
    ReceiptCancelled,
    ReceiptExpired,
    /// <summary>Suspended, disputed or of unknown status at the registry.</summary>
    ReceiptDisputed,
    ExchangeUnavailable,
    ExchangeInvalidResponse,
    CommodityPriceMissing,
    CommodityPriceStale,
    CommodityValuationDiscrepancy,
    CommoditySettlementQuantityConflict,
    CommodityWrongFacility,
    CommodityReconciliationMismatch,

    // Grain repayment posting (CRMS-LR-009). Held against the portal's allocation like the GMP types above, and quantity
    // scoped with them: it holds that one allocation, never the whole loan.
    /// <summary>The check just before posting (Stage C) found a material change since the money approval: the e-WR or
    /// valuation, the reservation, the loan or the cap. Nothing was posted; a new approval or a new allocation is needed.</summary>
    GmpPostingGateBlocked,

    // Reversals, cancellations and exception management (CRMS-LR-014). Raised by a person or by the correction workflow,
    // never by the nightly read-back, so a read not finding them again proves nothing: they close only through the
    // register's own two-person resolution with evidence.
    /// <summary>Two transactions look like the same money twice (RC-005). Investigated; never reversed on the likeness alone.</summary>
    CorrectionDuplicateSuspected,
    /// <summary>A difference a person raised in the register under one of the issue's categories (a historical data conflict,
    /// a suspense or interest calculation mismatch) that no automatic check finds.</summary>
    CorrectionRaisedByStaff,
    // Historical FAC onboarding (CRMS-LR-015 H-EXC). Held against the onboarding (subject key HIST:{onboarding id}:{subject}),
    // on its facility once it has one and against no facility before. Found by the reconstruction, never by the nightly read,
    // so none clears itself there; each blocks certification and activation until the reconstruction no longer finds it or
    // two people resolve it.
    /// <summary>No CRMS case or FAC id the loan can be tied to (HIST-004). Never matched by name, phone or narration.</summary>
    HistoricalMissingBorrowerMapping,
    /// <summary>The portal names a core banking booking the CRMS cannot find on the loan.</summary>
    HistoricalMissingFacilityReference,
    /// <summary>More than one loan, or a loan already held, for the same case and cycle (HFC-005, HIST-003).</summary>
    HistoricalDuplicateFacility,
    /// <summary>The reconstructed opening principal differs from core banking's at the cutover (HIST-019).</summary>
    HistoricalPrincipalMismatch,
    HistoricalInterestMismatch,
    HistoricalChargeMismatch,
    /// <summary>A repayment the evidence shows that core banking does not hold: never deducted (H-REPAY).</summary>
    HistoricalMissingRepayment,
    /// <summary>The same repayment evidenced twice, or already counted for another facility (HIST-009).</summary>
    HistoricalDuplicateRepayment,
    /// <summary>A disbursement the evidence shows that core banking does not hold, or core banking's total differs (HIST-006).</summary>
    HistoricalMissingDisbursement,
    /// <summary>Supplier or financing evidence that conflicts with another facility's or with core banking.</summary>
    HistoricalSupplierAttributionConflict,
    /// <summary>A legacy tranche already counted elsewhere (HIST-013).</summary>
    HistoricalLegacyTrancheDuplication,
    /// <summary>Financing evidence whose purpose is unknown (HFC-003): a reconciliation hold (HIST-014).</summary>
    HistoricalUnclassifiedFinancing,
    HistoricalWrongSeason,
    HistoricalWrongProgramme,
    /// <summary>A record of another FAC sent with this FAC's evidence (HIST-026).</summary>
    HistoricalWrongBorrower,
    /// <summary>A record would be counted both in the opening balance and as a new event (HIST-017).</summary>
    HistoricalCutoverOverlap,
    /// <summary>A transaction dated on or before the cutover reached core banking after the watermark (HIST-018). A reminder for
    /// a person: the transaction is processed once, as a new event, and the loan is not held for it.</summary>
    HistoricalLateArrival,
    /// <summary>A repayment counted in the certified opening balance was reversed in core banking afterwards.</summary>
    HistoricalReversalMismatch,
    /// <summary>Core banking's GL journal for a counted transaction is missing, unbalanced or of another amount (HIST-020).</summary>
    HistoricalGlDifference,
    /// <summary>Something in the certified snapshot changed: a new certification is needed (HIST-023).</summary>
    HistoricalSnapshotChanged,

    // Canonical identity (CRMS-LR-018 §5, INT-006). A booking that would map one participant to a second core banking
    // client, or one client to a second participant, in the same source system. Found by the borrower linker, never by the
    // nightly read, so it never clears itself there: a person decides which mapping is right, and the link already held stays.
    BorrowerIdentityConflict,
    // The same participant and the same core banking client, but booked as a different kind of legal borrower (a customer number on a
    // retail application and then a corporate one, say). Nobody else's money is at risk: it is a classification for a person to settle,
    // so it holds nothing (ServicingReconciliationRules.HoldsMoney), unlike a conflict between two borrowers.
    BorrowerTypeDiffers,

    // Programme adapters (CRMS-LR-019 A19-EXC). Raised by the adapters' intake, mapping, booking and reconciliation, never by the
    // nightly read-back, so none clears itself: each closes only through the register's two-person resolution. An intake exception
    // raised before any facility exists is held on the programme application's id, which is never a facility id.
    /// <summary>A message names a programme participant the CRMS does not hold (a member of an unknown cooperative, say).</summary>
    ProgrammeParticipantMissing,
    /// <summary>A participant of a type the programme's borrower structure does not allow.</summary>
    ProgrammeWrongBorrowerType,
    /// <summary>The same participant or facility mapped twice, or a resend that changed what was mapped.</summary>
    ProgrammeDuplicateMapping,
    /// <summary>No approved product policy in force for the programme and product.</summary>
    ProgrammePolicyMissing,
    /// <summary>The product policy named is not approved, or no longer in force.</summary>
    ProgrammePolicyUnapproved,
    /// <summary>A message or posting for one programme names another programme's participant, application or facility.</summary>
    ProgrammeWrongProgramme,
    /// <summary>A repayment channel the product policy does not allow (grain on a product without grain enabled, say).</summary>
    ProgrammeInvalidChannel,
    /// <summary>A subsidy recorded as received that has not been verified (NAPEIFP).</summary>
    ProgrammeUnverifiedSubsidy,
    /// <summary>Installation evidence a booking or claim needs is missing (NAPEIFP).</summary>
    ProgrammeMissingInstallationEvidence,
    /// <summary>The booked facility differs from its programme mapping (borrower, amount, product or programme).</summary>
    ProgrammeFacilityMismatch,
    /// <summary>Core banking's loan for a programme facility differs from what the mapping approved.</summary>
    ProgrammeCbsMismatch,
}

/// <summary>Which reconciliation exceptions hold only the subject they name, not the whole loan.</summary>
public static class ServicingExceptionScopes
{
    /// <summary>The CRMS-LR-007 and LR-009 grain exceptions: they hold one grain allocation, and the grain offset service
    /// checks them itself before it posts that allocation.</summary>
    public static bool QuantityScoped(ServicingExceptionType type) =>
        type is >= ServicingExceptionType.GmpDuplicateBatchReference and <= ServicingExceptionType.GmpReversalPending
            or ServicingExceptionType.GmpPostingGateBlocked;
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
    // The register's lifecycle (CRMS-LR-014 §13). The column holds 20 characters: keep new names that short.
    Assigned,
    InvestigationStarted,
    AwaitingExternal,
    EvidenceAdded,
    CorrectionLinked,
    CorrectionStarted,
    CorrectionConfirmed,
    Closed,
    Reopened,
    LinkedDuplicate,
}

/// <summary>The independent version streams of portal updates (LR-006 L6-ORDER).</summary>
public enum ServicingPortalEventFamily
{
    Repayment,
    Balance,
    Facility,
    /// <summary>SCHEDULE_ACTIVATED and SCHEDULE_SUPERSEDED (CRMS-LR-004 EVT-SCH).</summary>
    Schedule,
    /// <summary>The booking lifecycle and drawdowns (CRMS-LR-003 EVT-BK).</summary>
    Booking,
    /// <summary>POSTING_STATUS_CHANGED (CRMS-LR-013 Stage I): one stream per loan for the postings the CRMS made on it.</summary>
    Posting,
    /// <summary>The programme adapters' updates (CRMS-LR-019 A19-EVT): application received, credit decided, programme facility booked,
    /// exception raised. One stream per programme subject (the application, or the facility once booked).</summary>
    Programme,
}

// ── Schedule versions (CRMS-LR-004) ──────────────────────────────────────────────────────────────

/// <summary>
/// Where a recorded core banking schedule stands. The issue's lifecycle maps onto it: Preview is never
/// stored (a preview is computed and returned, marked indicative); Generated, Pending Review/Approval,
/// Approved and Rejected belong to the amendment request (<see cref="ScheduleAmendmentStatus"/>); a schedule
/// core banking holds is Active (the one authoritative schedule), Superseded (history) or Held (recorded
/// but not trusted: a check failed and a person must decide).
/// </summary>
public enum ScheduleVersionStatus
{
    Active,
    Superseded,
    Held,
}

/// <summary>How the CRMS came to record the schedule.</summary>
public enum ScheduleVersionSource
{
    /// <summary>Read from core banking straight after the loan was booked.</summary>
    Booking,
    /// <summary>Found by the nightly or staff read-back (also the first record of a loan booked earlier).</summary>
    ReadBack,
    /// <summary>Read back after core banking applied an approved amendment.</summary>
    Reschedule,
    /// <summary>A held schedule two people adopted as the active one.</summary>
    Adoption,
}

public enum ScheduleAmendmentKind
{
    /// <summary>Moves instalments on (grace on principal or interest).</summary>
    Reschedule,
    /// <summary>Adds instalments (extraTerms).</summary>
    TenorChange,
    /// <summary>A new rate from an instalment on.</summary>
    RateChange,
    /// <summary>Moves one due date, the rest following it (a harvest date).</summary>
    DueDateChange,
    /// <summary>Makes a held schedule (changed in core banking outside the CRMS) the active one. Nothing is sent
    /// to core banking.</summary>
    AdoptCoreBankingSchedule,
}

/// <summary>
/// An amendment's progress. PendingApproval until a second person decides; Rejected and Withdrawn change
/// nothing. Approved is sent to core banking: CreatedInCoreBanking once core banking holds the request,
/// Applied once core banking approved it and the CRMS read the new schedule back. Failed means core banking
/// refused and nothing changed; OutcomeUnknown means an answer was lost and the request must be looked up,
/// never resent blind.
/// </summary>
public enum ScheduleAmendmentStatus
{
    PendingApproval,
    Rejected,
    Withdrawn,
    Approved,
    CreatedInCoreBanking,
    Applied,
    Failed,
    OutcomeUnknown,
}

public enum ScheduleAmendmentAction
{
    Requested,
    Approved,
    Rejected,
    Withdrawn,
    SentToCoreBanking,
    CreatedInCoreBanking,
    ApprovedInCoreBanking,
    Applied,
    Failed,
    OutcomeUnknown,
}
