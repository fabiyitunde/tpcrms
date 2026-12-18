using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Application.Integration;

/// <summary>The conceptual credit lifecycle of CRMS-LR-018 §6, which every track's real states map onto.</summary>
public enum LogicalCreditStage
{
    ProgrammeApplication,
    CreditApplication,
    CreditAssessment,
    CreditDecision,
    ApprovedOffer,
    FacilityBooking,
    ConfirmedDisbursement,
    RepaymentSchedule,
    RepaymentProcessing,
    LoanSettlement,
    /// <summary>Declined, cancelled, lapsed or withdrawn: the case ended without (or before) a loan.</summary>
    Ended,
}

/// <summary>
/// Maps each track's actual states onto the logical lifecycle (CRMS-LR-018 §6, L18-LIFE). The CRMS's own states stay
/// authoritative; this is a reading of them. Two rules are built in and tested: an approved offer is never a booked facility
/// (every offer state maps to <see cref="LogicalCreditStage.ApprovedOffer"/>), and a booked facility is never drawn principal
/// (a facility reaches <see cref="LogicalCreditStage.ConfirmedDisbursement"/> only once core banking shows principal drawn).
/// Every enum member is mapped explicitly, so a new state fails the build's tests until someone places it.
/// </summary>
public static class CreditLifecycleMap
{
    public static LogicalCreditStage OfRhshf(RhshfCaseStatus status, RhshfInternalStage? stage)
    {
        if (status is RhshfCaseStatus.Declined or RhshfCaseStatus.Expired or RhshfCaseStatus.Cancelled)
            return LogicalCreditStage.Ended;
        if (stage is { } s)
            return s switch
            {
                RhshfInternalStage.Appraisal or RhshfInternalStage.LegalClearance or RhshfInternalStage.RiskReview => LogicalCreditStage.CreditAssessment,
                RhshfInternalStage.CommitteeVoting or RhshfInternalStage.Ratification => LogicalCreditStage.CreditDecision,
                RhshfInternalStage.OfferGenerated or RhshfInternalStage.AwaitingOfferAcceptance
                    or RhshfInternalStage.PreDeploymentVerification => LogicalCreditStage.ApprovedOffer,
                RhshfInternalStage.Disbursement => LogicalCreditStage.FacilityBooking,
                RhshfInternalStage.Completed or RhshfInternalStage.Active => LogicalCreditStage.ConfirmedDisbursement,
                RhshfInternalStage.Closed => LogicalCreditStage.LoanSettlement,
                _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unmapped RhshfInternalStage."),
            };
        return status switch
        {
            RhshfCaseStatus.Received => LogicalCreditStage.ProgrammeApplication,
            RhshfCaseStatus.ProfilingPending or RhshfCaseStatus.ProfilingInProgress or RhshfCaseStatus.InfoRequired => LogicalCreditStage.CreditApplication,
            RhshfCaseStatus.UnderReview => LogicalCreditStage.CreditAssessment,
            // DECIDED/APPROVED is sent only once the loan is booked and disbursed (CRMSQA#2 item 9).
            RhshfCaseStatus.Approved => LogicalCreditStage.ConfirmedDisbursement,
            RhshfCaseStatus.Declined or RhshfCaseStatus.Expired or RhshfCaseStatus.Cancelled => LogicalCreditStage.Ended,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unmapped RhshfCaseStatus."),
        };
    }

    public static LogicalCreditStage OfCorporate(LoanApplicationStatus status) => status switch
    {
        LoanApplicationStatus.Draft or LoanApplicationStatus.Submitted or LoanApplicationStatus.DataGathering => LogicalCreditStage.CreditApplication,
        LoanApplicationStatus.BranchReview or LoanApplicationStatus.BranchApproved or LoanApplicationStatus.BranchReturned
            or LoanApplicationStatus.CreditAnalysis or LoanApplicationStatus.HOReview or LoanApplicationStatus.LegalReview
            or LoanApplicationStatus.LegalApproval or LoanApplicationStatus.CreditReview => LogicalCreditStage.CreditAssessment,
        LoanApplicationStatus.CommitteeCirculation or LoanApplicationStatus.CommitteeApproved or LoanApplicationStatus.FinalApproval
            or LoanApplicationStatus.Approved or LoanApplicationStatus.Ratification => LogicalCreditStage.CreditDecision,
        LoanApplicationStatus.OfferGenerated or LoanApplicationStatus.OfferAccepted or LoanApplicationStatus.SecurityPerfection
            or LoanApplicationStatus.SecurityApproval => LogicalCreditStage.ApprovedOffer,
        LoanApplicationStatus.DisbursementPending or LoanApplicationStatus.DisbursementBranchApproval
            or LoanApplicationStatus.DisbursementHQApproval or LoanApplicationStatus.Disbursement => LogicalCreditStage.FacilityBooking,
        LoanApplicationStatus.Disbursed => LogicalCreditStage.ConfirmedDisbursement,
        LoanApplicationStatus.Closed => LogicalCreditStage.LoanSettlement,
        LoanApplicationStatus.BranchRejected or LoanApplicationStatus.CommitteeRejected or LoanApplicationStatus.Rejected
            or LoanApplicationStatus.Cancelled or LoanApplicationStatus.RatificationDeclined => LogicalCreditStage.Ended,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unmapped LoanApplicationStatus."),
    };

    public static LogicalCreditStage OfNamp(NampApplicationStatus status) => status switch
    {
        NampApplicationStatus.Received or NampApplicationStatus.RecallPending => LogicalCreditStage.ProgrammeApplication,
        NampApplicationStatus.Draft or NampApplicationStatus.Submitted => LogicalCreditStage.CreditApplication,
        NampApplicationStatus.FinancialAppraisal or NampApplicationStatus.RiskReview => LogicalCreditStage.CreditAssessment,
        NampApplicationStatus.BranchCommitteeCirculation or NampApplicationStatus.ZonalCommitteeCirculation
            or NampApplicationStatus.RegionalCommitteeCirculation or NampApplicationStatus.HOCommitteeCirculation
            or NampApplicationStatus.Ratification => LogicalCreditStage.CreditDecision,
        NampApplicationStatus.OfferGenerated or NampApplicationStatus.OfferAccepted or NampApplicationStatus.LegalClearance
            or NampApplicationStatus.LegalReturned or NampApplicationStatus.PreDeploymentVerification => LogicalCreditStage.ApprovedOffer,
        // Booking and delivery: whether principal is drawn is the facility's to say, never the case's.
        NampApplicationStatus.Deployment => LogicalCreditStage.FacilityBooking,
        NampApplicationStatus.Active => LogicalCreditStage.RepaymentProcessing,
        NampApplicationStatus.Closed => LogicalCreditStage.LoanSettlement,
        NampApplicationStatus.FinancialDeclined or NampApplicationStatus.RiskDeclined or NampApplicationStatus.BranchCommitteeDeclined
            or NampApplicationStatus.ZonalCommitteeDeclined or NampApplicationStatus.RegionalCommitteeDeclined
            or NampApplicationStatus.HOCommitteeDeclined or NampApplicationStatus.RatificationDeclined or NampApplicationStatus.OfferLapsed
            or NampApplicationStatus.LegalDeclined or NampApplicationStatus.Declined => LogicalCreditStage.Ended,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unmapped NampApplicationStatus."),
    };

    /// <summary>
    /// A facility's stage, from its own status and core banking's figures. Booked is booking, never disbursement: only drawn
    /// principal above zero (core banking's) makes it <see cref="LogicalCreditStage.ConfirmedDisbursement"/> (L18-LIFE, INT-008).
    /// </summary>
    public static LogicalCreditStage OfFacility(CreditFacilityStatus status, decimal? drawnPrincipal, bool hasActiveSchedule = false,
        bool hasRepayments = false) => status switch
    {
        CreditFacilityStatus.BookingRequested or CreditFacilityStatus.BookingPending or CreditFacilityStatus.PendingReconciliation
            => LogicalCreditStage.FacilityBooking,
        CreditFacilityStatus.Booked or CreditFacilityStatus.Active => drawnPrincipal is > 0m
            ? hasRepayments ? LogicalCreditStage.RepaymentProcessing
              : hasActiveSchedule ? LogicalCreditStage.RepaymentSchedule
              : LogicalCreditStage.ConfirmedDisbursement
            : LogicalCreditStage.FacilityBooking,
        CreditFacilityStatus.Settled or CreditFacilityStatus.Overpaid => LogicalCreditStage.LoanSettlement,
        CreditFacilityStatus.Cancelled or CreditFacilityStatus.BookingFailed => LogicalCreditStage.Ended,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unmapped CreditFacilityStatus."),
    };

    public static LogicalCreditStage OfFacility(CreditFacility facility, bool hasActiveSchedule = false, bool hasRepayments = false) =>
        OfFacility(facility.Status, facility.DrawnPrincipal, hasActiveSchedule, hasRepayments);
}

/// <summary>The canonical economic events named in CRMS-LR-018 §18.</summary>
public enum CanonicalEconomicEvent
{
    CreditApplicationSubmitted,
    CreditDecisionRecorded,
    CreditOfferApproved,
    FacilityBooked,
    DisbursementConfirmed,
    RepaymentScheduleActivated,
    CashRepaymentConfirmed,
    GrainDebtOffsetConfirmed,
    FinancialPostingReversed,
    FacilitySettled,
}

/// <summary>
/// One canonical event mapped to the existing contract that carries it (CRMS-LR-018 §18, L18-EVT). The programme is a field on
/// the event (and the switch scope), never part of its name: there is one FACILITY_BOOKED for every programme.
/// </summary>
/// <param name="Direction">"portal to CRMS" or "CRMS to portal".</param>
/// <param name="ContractEventType">The event type on the wire; for an inbound event, the endpoint.</param>
/// <param name="Discriminator">What tells it apart when one wire type carries several canonical events.</param>
/// <param name="Switches">The financial switches that must be on for it to be sent; none for a #1 to #4 event that always goes.</param>
public record CanonicalEventMapping(
    CanonicalEconomicEvent Event,
    string Direction,
    string ContractEventType,
    RhshfCallbackEventType? CallbackType,
    string Discriminator,
    IReadOnlyList<string> Switches);

public static class CanonicalEventMap
{
    public const string Inbound = "portal to CRMS";
    public const string Outbound = "CRMS to portal";

    public static readonly IReadOnlyList<CanonicalEventMapping> All =
    [
        new(CanonicalEconomicEvent.CreditApplicationSubmitted, Inbound, "POST /v1/credit-profiles", null,
            "The portal's submission; the CRMS answers SUBMITTED_FOR_REVIEW once profiling is complete", []),
        new(CanonicalEconomicEvent.CreditDecisionRecorded, Outbound, RhshfCallbackEventType.Decided.ToExternalEventType(), RhshfCallbackEventType.Decided,
            "decision.outcome DECLINED or INFO_REQUIRED (a decline); APPROVED only once booked (see DisbursementConfirmed)", []),
        new(CanonicalEconomicEvent.CreditOfferApproved, Outbound, RhshfCallbackEventType.OfferReady.ToExternalEventType(), RhshfCallbackEventType.OfferReady,
            "creditStatus OFFER_READY; never releases supply", []),
        new(CanonicalEconomicEvent.FacilityBooked, Outbound, RhshfCallbackEventType.FacilityBooked.ToExternalEventType(), RhshfCallbackEventType.FacilityBooked,
            "facility block present", [FinancialSwitchNames.ServicingPortalEventsEnabled]),
        new(CanonicalEconomicEvent.DisbursementConfirmed, Outbound, RhshfCallbackEventType.Decided.ToExternalEventType(), RhshfCallbackEventType.Decided,
            "decision.outcome APPROVED / creditStatus CREDIT_APPROVED (sent only after booking and disbursement); a later drawdown is " +
            RhshfCallbackEventType.DrawdownConfirmed.ToExternalEventType(), []),
        new(CanonicalEconomicEvent.RepaymentScheduleActivated, Outbound, RhshfCallbackEventType.ScheduleActivated.ToExternalEventType(),
            RhshfCallbackEventType.ScheduleActivated, "schedule block", [FinancialSwitchNames.ScheduleVersionsEnabled, FinancialSwitchNames.ServicingPortalEventsEnabled]),
        new(CanonicalEconomicEvent.CashRepaymentConfirmed, Outbound, RhshfCallbackEventType.RepaymentConfirmed.ToExternalEventType(),
            RhshfCallbackEventType.RepaymentConfirmed, "repayment.source CASH (own-account debit or collection account)", [FinancialSwitchNames.ServicingPortalEventsEnabled]),
        new(CanonicalEconomicEvent.GrainDebtOffsetConfirmed, Outbound, RhshfCallbackEventType.RepaymentConfirmed.ToExternalEventType(),
            RhshfCallbackEventType.RepaymentConfirmed, "repayment.source GRAIN (posted under the GMP-offset payment type)", [FinancialSwitchNames.ServicingPortalEventsEnabled]),
        new(CanonicalEconomicEvent.FinancialPostingReversed, Outbound, RhshfCallbackEventType.RepaymentReversed.ToExternalEventType(),
            RhshfCallbackEventType.RepaymentReversed, "reversal block naming the original transaction", [FinancialSwitchNames.ServicingPortalEventsEnabled]),
        new(CanonicalEconomicEvent.FacilitySettled, Outbound, RhshfCallbackEventType.FacilitySettled.ToExternalEventType(),
            RhshfCallbackEventType.FacilitySettled, "settlement block", [FinancialSwitchNames.ServicingPortalEventsEnabled]),
    ];

    public static CanonicalEventMapping Of(CanonicalEconomicEvent e) => All.Single(m => m.Event == e);
}

/// <summary>
/// How each financial switch touches the behaviour of CRMSQA #1 to #4 (CRMS-LR-018 §20, INT-025). A <see cref="SwitchEffect.Additive"/>
/// switch adds new event types, new optional fields or new endpoints and leaves every existing #1 to #4 message, answer and screen
/// as it was; a <see cref="SwitchEffect.DocumentedCorrection"/> is one of the corrections BOA asked for on #6 to #9, and changes the
/// named #1 to #4 output on purpose; <see cref="SwitchEffect.None"/> never reaches a #1 to #4 path. The regression tests turn every
/// switch on by class and check exactly this.
/// </summary>
public enum SwitchEffect
{
    None,
    Additive,
    DocumentedCorrection,
}

public static class ContractSwitchRegister
{
    /// <summary>The #1 to #4 output each correction changes, as the tests check it.</summary>
    public static readonly IReadOnlyDictionary<string, string> Corrections = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FinancialSwitchNames.ExposureOverdueFromCoreBanking] = "#4 party exposure: the overdue amount of a booked loan is core banking's, not the CRMS's estimate.",
        [FinancialSwitchNames.RhshfCoreBankingDisbursementDate] = "#4 party exposure and the RH-SHF loan: the disbursement date is core banking's.",
        [FinancialSwitchNames.RhshfBookOnAcceptedOfferTerms] = "#2 booking: the RH-SHF loan is booked on the accepted offer's rate and tenor, and refused on a mismatch.",
        [FinancialSwitchNames.CorporateConditionsPrecedentGate] = "Corporate offer acceptance checks conditions precedent (not #1 to #4).",
        [FinancialSwitchNames.ClaimStageBeforeBooking] = "Corporate and NAMP stages are claimed before booking (not #1 to #4).",
        [FinancialSwitchNames.FacilityExposureCheckAtBooking] = "#4 used at booking: a Farmer 360 exposure check runs before the loan is booked.",
        [FinancialSwitchNames.PerPeriodEstimateRate] = "Estimates divide the rate per period (#8).",
        [FinancialSwitchNames.CoreBankingScheduleDownload] = "Schedule download sends the real product (#8).",
        [FinancialSwitchNames.StoredKfsDownload] = "#2 offer: the KFS download is the stored one, not recalculated.",
        [FinancialSwitchNames.NampPortalInstalmentAsLetter] = "NAMP portal instalment (not #1 to #4).",
        [FinancialSwitchNames.NampRequireInterestRate] = "NAMP interest rate required (not #1 to #4).",
        [FinancialSwitchNames.ProductMethodWording] = "#2 offer letter wording of the interest method (#8).",
        [FinancialSwitchNames.RhshfOfferBelowEop] = "Retired: lending below the EOP is now a loan recommendation at Appraisal, not this switch.",
        [FinancialSwitchNames.PortalInboundRequestSigning] = "#1/#3 inbound: a signed portal request is required once both teams agree.",
        [FinancialSwitchNames.PortalInboundLimits] = "#1/#3 inbound: size and rate limits on the portal's calls.",
        [FinancialSwitchNames.WebhookSigningKeyRotation] = "#1 webhook: V2 signed with the primary key and a signature set added (V1 unchanged).",
        [FinancialSwitchNames.WebhookV1SignatureRetired] = "#1 webhook: the V1 signature header is no longer sent.",
    };

    public static SwitchEffect EffectOf(string name)
    {
        if (Corrections.ContainsKey(name))
            return SwitchEffect.DocumentedCorrection;
        // The rest add to the contract or never reach it; the regression tests prove the #1 to #4 output unchanged under all of them.
        return AdditiveNames.Contains(name) ? SwitchEffect.Additive : SwitchEffect.None;
    }

    /// <summary>Switches that add to a #1 to #4 message or endpoint without changing what was there.</summary>
    public static readonly IReadOnlySet<string> AdditiveNames = new HashSet<string>(StringComparer.Ordinal)
    {
        // DECIDED (APPROVED) gains loanNumber and disbursementDate; FACILITY_BOOKED and the servicing families are new types.
        FinancialSwitchNames.ServicingPortalEventsEnabled,
        FinancialSwitchNames.ServicingPortalLifecycleUpdates,
        FinancialSwitchNames.ServicingPortalBalanceTotals,
        FinancialSwitchNames.ServicingPortalRefreshRequests,
        FinancialSwitchNames.FacilityBookingEvents,
        FinancialSwitchNames.ProductVersioningEnabled,
    };

    /// <summary>Every switch that is neither a documented correction: the repayment contract switches.</summary>
    public static IEnumerable<string> RepaymentContractSwitches =>
        FinancialSwitchNames.All.Select(d => d.Name).Where(n => !Corrections.ContainsKey(n));
}
