namespace CRMS.Domain.Enums;

/// <summary>
/// External case status for RH-SHF credit-profiling, matching §5 of the portal integration brief.
/// RH-SHF is a separate loan track from NAMP — this enum must never be merged with NampEnums.
/// </summary>
public enum RhshfCaseStatus
{
    Received,
    ProfilingPending,
    ProfilingInProgress,
    UnderReview,
    Approved,
    Declined,
    InfoRequired,
    Expired,
    Cancelled,
}

/// <summary>
/// FAC-facing steps inside the CRMS-hosted profiling form (design doc §4). Directors and
/// management staff are captured on the CreditBureauCheck stage.
/// </summary>
public enum RhshfProfilingStage
{
    CompanyVerification = 1,
    CreditBureauCheck = 2,
    EopReview = 3,
    SupportingDocuments = 4,
    ReviewAndSubmit = 5,
}

/// <summary>
/// Final decision outcome, matching §4.4/§5 of the integration brief.
/// </summary>
public enum RhshfDecisionOutcome
{
    Approved,
    Declined,
    InfoRequired,
}

/// <summary>Outcome of the automated business credit-bureau pull at the CreditBureauCheck stage.
/// Informational for now — feeds the Phase 4+ credit officer's review, not an automated gate.</summary>
public enum RhshfBureauOutcome
{
    NotRun,
    Cleared,
    Flagged,
    Failed,
    /// <summary>Neither bureau holds a file on the company: an answer, not a failure, and not a
    /// clean pass either — there is no history to judge.</summary>
    NoRecord,
}

/// <summary>Internal-only granularity behind the external UnderReview status (design doc §4/§5) —
/// tracks where a case sits in the post-profiling staff pipeline. Null before the case first
/// reaches UnderReview, and reset to null on any ReturnToFac or terminal Decline.</summary>
/// <summary>
/// Category of a document the FAC attaches during profiling. Replaces the original v1 behaviour of
/// accepting any number of uncategorised files with no notion of what was actually required — which
/// meant a case could be submitted for credit review with nothing attached at all.
/// </summary>
public enum RhshfDocumentCategory
{
    /// <summary>Anything that doesn't fit a defined requirement.</summary>
    Other = 0,
    CacCertificate,
    /// <summary>Audited financial statements (eligibility criterion S/N 15).</summary>
    AuditedFinancials,
    /// <summary>Signed off-take / market linkage agreement.</summary>
    OffTakeAgreement,
    /// <summary>The Farmers Register — the smallholders aggregated under this FAC, with biometric
    /// capture evidence. Member name kept as FarmerRegister: the category is persisted by name on
    /// RhshfSupportingDocuments and RhshfDocumentRequirements, so renaming it would orphan existing
    /// rows. The portal-facing label lives on the requirement's Title (admin-editable), not here.</summary>
    FarmerRegister,
    /// <summary>Proof of warehousing and transport capacity.</summary>
    WarehousingEvidence,
    /// <summary>Board/partnership resolution authorising the facility.</summary>
    BoardResolution,
    /// <summary>Bank statements for the BOA operational account.</summary>
    BankStatement,
    /// <summary>Land title, lease or usage rights for the cultivated hectares.</summary>
    LandDocumentation,
    /// <summary>The Credit Appraisal Memorandum. Optional on the documents stage (seeded as optional;
    /// the flag is admin-owned on Admin &gt; RH-SHF Document Requirements). Where the FAC already supplied
    /// one on an earlier session it can be carried over instead of re-uploaded — see
    /// RhshfSupportingDocument's reuse provenance.</summary>
    CreditAppraisalMemorandum,
    /// <summary>The FAC's company profile.</summary>
    CompanyProfile,
    /// <summary>A comprehensive business plan, alongside the structured farm plan.</summary>
    BusinessPlan,
    /// <summary>One per director — see <see cref="RhshfRequirementAppliesTo.EachDirector"/>.</summary>
    DirectorCv,
    /// <summary>Scan of the director's means of identification, one per director.</summary>
    DirectorMeansOfId,
    /// <summary>One per member of management staff.</summary>
    ManagementCv,
    /// <summary>Satisfied by the CV of whoever the FAC flags as Chief Promoter, director or manager —
    /// never a separate upload, so a promoter is not asked for the same CV twice.</summary>
    ChiefPromoterCv,
}

/// <summary>Who a document requirement is asked of. Persisted by name; Case is the behaviour every
/// requirement had before per-person documents existed.</summary>
public enum RhshfRequirementAppliesTo
{
    Case,
    EachDirector,
    EachManagementStaff,
    ChiefPromoter,
}

/// <summary>A reviewer's check of one FAC document. Every upload starts Pending; a re-upload
/// replaces the file and so starts Pending again.</summary>
public enum RhshfDocumentVerificationStatus
{
    Pending,
    Verified,
    Rejected,
}

/// <summary>Means of identification a director may present.</summary>
public enum RhshfMeansOfIdType
{
    NationalIdCard,
    InternationalPassport,
    DriversLicence,
    VotersCard,
    NinSlip,
}

/// <summary>Non-document profiling items an admin can make mandatory or optional
/// (Admin &gt; RH-SHF Document Requirements). Persisted by name.</summary>
public enum RhshfProfilingFieldKey
{
    DirectorNin,
    DirectorPhone,
    DirectorMeansOfId,
    ManagementStaffRequired,
    ManagementPhone,
    ChiefPromoterDesignated,
}

/// <summary>Repayment capacity band, derived from DSCR relative to the configured minimum.</summary>
public enum RhshfRepaymentCapacityRating
{
    Strong,
    Adequate,
    Marginal,
    Insufficient,
}

/// <summary>Credit Officer's conclusion on the financial appraisal. Binary like NAMP's — the
/// nuance lives in the gate outcomes and the override justification, not in a third enum value.</summary>
public enum RhshfCreditRecommendation
{
    Pass,
    Fail,
}

public enum RhshfInternalStage
{
    Appraisal,
    // Legal sights, opines on and perfects the security BEFORE the case is circulated — so Risk is the
    // last internal look before voting, and the committee votes on a file with nothing left to discover.
    // (Legal used to sit after offer acceptance, which let a post-approval legal finding kill an
    // already-approved case.) Persisted by name, so this reordering is cosmetic for existing rows.
    LegalClearance,
    RiskReview,
    CommitteeVoting,
    Ratification,
    OfferGenerated,
    AwaitingOfferAcceptance,
    PreDeploymentVerification,
    Disbursement,
    /// <summary>Legacy terminal marker — pre-dates Active/Closed monitoring. New disbursements set
    /// Active instead; kept for backward compatibility with rows already in this state (this enum is
    /// persisted by name, not ordinal, so old rows keep reading back correctly either way).</summary>
    Completed,
    Active,
    Closed,
}

/// <summary>Credit Officer's outcome at the Appraisal stage (design doc §3.6).</summary>
public enum RhshfAppraisalOutcome
{
    Proceed,
    ReturnToFac,
    Decline,
}

/// <summary>Risk Officer's outcome at the RiskReview stage (design doc §3.6) — must be a different
/// person from that cycle's appraising Credit Officer.</summary>
public enum RhshfRiskReviewOutcome
{
    Cleared,
    ReturnToFac,
    Decline,
}

/// <summary>An individual committee member's vote (design doc §3.6, Phase 5).</summary>
public enum RhshfCommitteeVoteChoice
{
    Approve,
    Reject,
    Abstain,
}

/// <summary>Committee's outcome. Approved/Rejected are reached automatically once quorum is met
/// (design doc §3.6); Deferred is reserved for a future chair action, not reachable in v1;
/// ReturnToFac is a separate explicit action, not a vote tally result.</summary>
public enum RhshfCommitteeDecision
{
    Approved,
    Rejected,
    Deferred,
    ReturnToFac,
}

/// <summary>Final Approver's outcome at the Ratification stage (design doc §3.6, Phase 6) — must
/// differ from the committee members who approved (and from that cycle's Appraisal/RiskReview
/// actors). Ratified requires ApprovedAmount == TotalEopValue exactly (design doc §6 #1).</summary>
public enum RhshfRatificationOutcome
{
    Ratified,
    ReturnToFac,
    Declined,
}

/// <summary>Lifecycle of the generated offer document (design doc §3.6). Acceptance/rejection by
/// the FAC is Phase 7 — not wired yet; Generated is the only status this phase produces.</summary>
/// <summary>Which issued document a FAC's signed upload is returning. Legacy/uncategorised uploads are
/// Other; acceptance is gated on the signed offer letter (and the signed KFS when one was issued).</summary>
public enum RhshfOfferDocumentKind
{
    Other,
    SignedOfferLetter,
    SignedKfs,
}

/// <summary>How a pre-deployment checklist item is satisfied — bind the gate to evidence that usually
/// already exists in the system rather than asking for a blind re-upload.
/// <list type="bullet">
/// <item><b>Manual</b> — a plain Disbursement-Officer attestation (fallback).</item>
/// <item><b>OfferDocuments</b> — auto-satisfied when the FAC's signed offer letter (and KFS, if one was
/// issued) is already on the offer; the officer doesn't confirm it, the system derives it.</item>
/// <item><b>AccountConfirmation</b> — the officer confirms after reviewing the live BOA account details
/// pulled from Core Banking.</item>
/// <item><b>CollateralReview</b> — the officer confirms after reviewing the collateral records and their
/// documents captured at profiling.</item>
/// </list></summary>
public enum RhshfPreDeploymentVerificationKind
{
    Manual,
    OfferDocuments,
    AccountConfirmation,
    CollateralReview,
}

public enum RhshfOfferStatus
{
    Generated,
    AwaitingFacResponse,
    Accepted,
    Rejected,
    Expired,
    /// <summary>Replaced by a corrected offer after acceptance. Kept, with its signed copies, as the
    /// record of what the FAC first agreed to.</summary>
    Superseded,
}

/// <summary>Legal Officer's outcome at the LegalClearance stage (design doc §3.6, Phase 8).
/// Returned routes back to Ratification, not Appraisal — a legal issue isn't a re-appraisal of the
/// credit (§6 #12). Must differ from that cycle's Final Approver.</summary>
public enum RhshfLegalClearanceOutcome
{
    Granted,
    /// <summary>Forwarded with a documented defect — the security is not (or not fully) perfected, but
    /// the case goes on to Risk and the committee with the problem stated, for them to decide with
    /// their eyes open rather than Legal killing it alone. Name kept under 20 chars: the stored column
    /// is varchar(20).</summary>
    GrantedWithCaveat,
    Returned,
    Declined,
}

/// <summary>
/// What the committee decided about security that was not perfected when it voted. Null on an
/// approval means the question never arose (everything was perfected). Deferred keeps the obligation
/// alive as a blocking pre-deployment item — no money moves until perfection is done. Waived is the
/// committee accepting the facility without it, recorded deliberately.
/// </summary>
public enum RhshfPerfectionDisposition
{
    Deferred,
    Waived,
}

/// <summary>Outcome of a Disbursement Officer's booking attempt (design doc §3.6, Phase 9). Failed
/// is retryable — the case stays at the Disbursement stage, not a terminal outcome.</summary>
public enum RhshfDisbursementStatus
{
    Booked,
    Failed,
}

/// <summary>What prompted an outbound webhook (design doc §4.4, Phase 10). Decided is the terminal
/// outcome call; the rest are the non-terminal points at which the FAC's next step changes. Every
/// payload carries the case's current state, so the type only says why it was sent. Persisted by
/// name into a 20-character column — keep new names within that.</summary>
public enum RhshfCallbackEventType
{
    Decided,
    OfferReady,
    SubmittedForReview,
    CorrectionRequired,
    CorrectionSubmitted,
    OfferAccepted,
    /// <summary>The loan was booked and disbursed in core banking (CRMS-LR-003). Sent only while
    /// the ServicingPortalEventsEnabled financial switch is on.</summary>
    FacilityBooked,
    /// <summary>Servicing updates (CRMS-LR-006, LR-010). Each has a payload of its own, frozen when it
    /// was raised (ServicingPortalEvent), and is sent only while the ServicingPortalEventsEnabled
    /// financial switch is on.</summary>
    RepaymentConfirmed,
    RepaymentReversed,
    RepaymentDebitFailed,
    BalanceUpdated,
    FacilitySettled,
    /// <summary>A new schedule version became the active one (CRMS-LR-004 EVT-SCH). Sent only while both
    /// ScheduleVersionsEnabled and ServicingPortalEventsEnabled are on.</summary>
    ScheduleActivated,
    /// <summary>A schedule version was replaced; it stays in the history.</summary>
    ScheduleSuperseded,
    /// <summary>The rest of the LR-006 facility and schedule families (CRMSQA#10). Raised only while both
    /// ServicingPortalEventsEnabled and ServicingPortalLifecycleUpdates are on.</summary>
    FacilityAmended,
    FacilityClosed,
    ScheduleIssued,
    ScheduleAmended,
    /// <summary>The booking lifecycle (CRMS-LR-003 EVT-BK). Raised only while both FacilityBookingEvents and
    /// ServicingPortalEventsEnabled are on. LoanFacilityBooked is FacilityBooked above. Names kept within the 20
    /// characters RhshfCallbackAttempts.EventType holds; the portal sees FACILITY_BOOKING_* (ToExternalEventType).</summary>
    BookingRequested,
    BookingApproved,
    BookingSubmitted,
    BookingFailed,
    BookingReconRequired,
    DrawdownConfirmed,
    FacilityReconciled,
    /// <summary>A posting the CRMS made on the loan moved on (CRMS-LR-013 Stage I): its instruction id, core banking and GL
    /// references and the separate approval, core banking, GL and reconciliation statuses. Only Reconciled means confirmed.
    /// Raised only while both PostingOrchestratorEnabled and ServicingPortalEventsEnabled are on.</summary>
    PostingStatusChanged,
    /// <summary>Mixed cash and grain repayment (CRMS-LR-011). A repayment source was given room on the loan: how much of
    /// what it asked for, in which order and under which priority rule. Never a repayment: only REPAYMENT_CONFIRMED is.
    /// Raised only while both MixedRepaymentEnabled and ServicingPortalEventsEnabled are on.</summary>
    RepaymentReserved,
    /// <summary>Value above what the loan could take was found, with its source and amount (Stage G). Never negative debt.</summary>
    ExcessValueDetected,
    /// <summary>An excess was dealt with: held by policy, or its approved treatment carried out.</summary>
    ExcessValueResolved,
    /// <summary>A grain allocation the portal sent for a loan (CRMS-LR-007): received, its tonnes claimed and the amount
    /// the loan can take reserved. Never a repayment: only REPAYMENT_CONFIRMED is. Raised only while both
    /// GrainRepaymentPostingEnabled and ServicingPortalEventsEnabled are on.</summary>
    RepaymentReceived,
    /// <summary>A grain allocation, or the part of one above what the loan can take, is held and nothing is posted for it.</summary>
    RepaymentHeld,
    /// <summary>A grain allocation the CRMS refused, or whose posting core banking refused. Nothing was applied.</summary>
    RepaymentRejected,
    /// <summary>A historical facility's opening balance was certified by IC and FC and activated (CRMS-LR-015 H-PANEL): the
    /// portal may show "opening balance certified on {date}". Raised only while both HistoricalFacilityOnboardingEnabled and
    /// ServicingPortalEventsEnabled are on. The portal sees FACILITY_OPENING_BALANCE_CERTIFIED.</summary>
    OpeningCertified,
    /// <summary>Programme adapter updates (CRMS-LR-019 A19-EVT) to the portal that is a programme's source (CPF: the RH-SHF portal,
    /// where cooperatives register and apply). Stored servicing updates at schemaVersion 1, each carrying programme and participantType,
    /// so a cooperative's update can never touch a FAC record. Raised only while ServicingPortalEventsEnabled is on for the programme.
    /// The portal sees PROGRAMME_APPLICATION_RECEIVED, PROGRAMME_CREDIT_DECIDED, PROGRAMME_FACILITY_BOOKED, PROGRAMME_EXCEPTION_RAISED.</summary>
    ProgrammeApplication,
    ProgrammeCredit,
    ProgrammeBooked,
    ProgrammeException,
    /// <summary>NAPEIFP (CRMS-LR-019 NAP-SUBSIDY, A19-EVT): a REA subsidy receipt two people confirmed, or its approved treatment of the
    /// loan principal. PROGRAMME_SUBSIDY_CONFIRMED. The subsidy never changes the loan by being confirmed.</summary>
    ProgrammeSubsidy,
}

/// <summary>Collateral instrument types named in the RH-SHF programme document (S/N 16) — a fixed,
/// small set of specific instruments (unlike NAMP's generic asset-collateral shape), so
/// RhshfCollateral models these directly rather than a free-text "collateral type" string.</summary>
public enum RhshfCollateralType
{
    BankGuarantee,
    NirsalCrg,
    LegalMortgage,
}

/// <summary>Perfection status of a legal mortgage collateral instrument.</summary>
public enum RhshfCollateralPerfectionStatus
{
    Pending,
    Perfected,
}

/// <summary>A guarantor is either a person (credit-checked individually by BVN) or a company
/// (checked as a business by RC number) — which determines the bureau path and the identifier shown.</summary>
public enum RhshfGuarantorType
{
    Individual,
    Corporate,
}

/// <summary>
/// How a guarantor is connected to the FAC. Replaces a free-text field that accepted anything staff
/// typed, so the same relationship arrived spelled several ways and could not be reported on.
/// <para>
/// Persisted by name on a column of its own (RelationshipCategory) rather than over the original
/// free-text Relationship column: existing rows hold arbitrary text, and a string-converted enum
/// throws on reading any value that is not a member. The old column now carries the
/// <see cref="Other"/> specification instead, which is also where unrecognised historical text was
/// backfilled to — so nothing was discarded. Adding a category here is safe; renaming one orphans
/// rows.
/// </para>
/// </summary>
public enum RhshfGuarantorRelationship
{
    /// <summary>A director of the FAC.</summary>
    Director,
    /// <summary>A shareholder of the FAC who is not necessarily a director.</summary>
    Shareholder,
    BusinessPartner,
    /// <summary>A company that owns the FAC.</summary>
    ParentCompany,
    /// <summary>A company under common ownership or control with the FAC.</summary>
    RelatedCompany,
    /// <summary>Anything else — requires the relationship to be stated in RelationshipOther.</summary>
    Other,
}

/// <summary>Review lifecycle of a captured financial statement year (mirrors Corporate's
/// FinancialStatementStatus): entered as Draft, Submitted for review, then Verified or Rejected.</summary>
public enum RhshfFinancialStatementStatus
{
    Draft,
    PendingReview,
    Verified,
    Rejected,
}

/// <summary>How a financial statement year was captured — pasted/typed in CRMS, or parsed from the
/// uploaded Excel template the FAC filled.</summary>
public enum RhshfFinancialInputMethod
{
    ManualEntry,
    ExcelUpload,
    /// <summary>The headline figures keyed in by a Credit Officer from the FAC's audited accounts
    /// PDF (December 2026), with the auditor's details. Replaced the Excel template.</summary>
    AuditedAccounts,
}

/// <summary>Reliability tier of a financial statement year (audited carries most weight).</summary>
public enum RhshfFinancialYearType
{
    Audited,
    Management,
    Draft,
    Projected,
}

/// <summary>
/// The file formats a document slot will accept.
/// <para>
/// Held per requirement rather than hardcoded, because what counts as acceptable evidence is the
/// bank's call and differs by document: a board resolution is a formal PDF, while land
/// documentation and warehousing evidence are routinely photographed on a phone.
/// </para>
/// <para>
/// Persisted by name on RhshfDocumentRequirements, so renaming a member orphans existing rows.
/// </para>
/// </summary>
public enum RhshfDocumentFormat
{
    /// <summary>A PDF, verified by its signature rather than its extension.</summary>
    Pdf,

    /// <summary>An .xlsx workbook. The older binary .xls is deliberately excluded — the importer
    /// that reads these cannot open it, so accepting one would only defer the failure.</summary>
    Spreadsheet,

    /// <summary>A PNG or JPEG photograph or scan.</summary>
    Image,
}

/// <summary>Which decision a reason code explains. Persisted by name.</summary>
public enum RhshfReasonCodeType
{
    /// <summary>Why a case was sent back to the FAC.</summary>
    Correction,

    /// <summary>Why a case was declined.</summary>
    Decline,
}

/// <summary>
/// Whether the CRMS could confirm the portal's EOP snapshot hash against the EOP content it received
/// (CRMSQA#3). A decision is tied to the hash, so the hash has to describe what was actually decided.
/// Persisted by name.
/// </summary>
public enum RhshfSnapshotHashCheck
{
    /// <summary>The portal sent no hash.</summary>
    NotSent,

    /// <summary>The CRMS worked the hash out from the payload and it matched.</summary>
    Verified,

    /// <summary>The hash does not match the content received. Blocks ratification unless a Final
    /// Approver overrides with a reason.</summary>
    Mismatch,

    /// <summary>A hash scheme the CRMS does not know how to check. Kept, not checked.</summary>
    UnsupportedScheme,
}

/// <summary>
/// The farming season a case finances. It decides the loan's tenor and grace period (see
/// RhshfRepaymentPlan). Read from the portal's session code, which always carries DRY or WET.
/// Persisted by name.
/// </summary>
public enum RhshfSeason
{
    /// <summary>The session code named neither season, or both. Blocks the appraisal, the offer and
    /// booking until someone sets the season by hand.</summary>
    Unknown,
    Dry,
    Wet,
}
