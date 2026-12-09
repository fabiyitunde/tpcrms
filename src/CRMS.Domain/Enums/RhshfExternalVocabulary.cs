namespace CRMS.Domain.Enums;

/// <summary>
/// Maps RH-SHF's internal enums to the portal-facing UPPER_SNAKE_CASE vocabulary from the
/// integration brief §5 — used by both the outcome webhook (§4.4, Phase 10) and the status
/// endpoint (§4.5, Phase 11), kept here (Domain) so neither has to duplicate it.
/// </summary>
public static class RhshfExternalVocabulary
{
    public static string ToExternalStatus(this RhshfCaseStatus status) => status switch
    {
        RhshfCaseStatus.Received => "RECEIVED",
        RhshfCaseStatus.ProfilingPending => "PROFILING_PENDING",
        RhshfCaseStatus.ProfilingInProgress => "PROFILING_IN_PROGRESS",
        RhshfCaseStatus.UnderReview => "UNDER_REVIEW",
        RhshfCaseStatus.Approved => "APPROVED",
        RhshfCaseStatus.Declined => "DECLINED",
        RhshfCaseStatus.InfoRequired => "INFO_REQUIRED",
        RhshfCaseStatus.Expired => "EXPIRED",
        RhshfCaseStatus.Cancelled => "CANCELLED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unmapped RhshfCaseStatus."),
    };

    public static string ToExternalOutcome(this RhshfDecisionOutcome outcome) => outcome switch
    {
        RhshfDecisionOutcome.Approved => "APPROVED",
        RhshfDecisionOutcome.Declined => "DECLINED",
        RhshfDecisionOutcome.InfoRequired => "INFO_REQUIRED",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unmapped RhshfDecisionOutcome."),
    };

    /// <summary>camelCase slug for the status endpoint's stage.current (§4.5, Phase 11) — the
    /// brief's own example ("documents") doesn't map cleanly onto our 5 actual stage names, and the
    /// brief itself says the wire format is negotiable, so this uses CRMS's own stage vocabulary;
    /// confirm naming with the portal during onboarding.</summary>
    public static string ToExternalStageName(this RhshfProfilingStage stage) => stage switch
    {
        RhshfProfilingStage.CompanyVerification => "companyVerification",
        RhshfProfilingStage.CreditBureauCheck => "creditBureauCheck",
        RhshfProfilingStage.EopReview => "eopReview",
        RhshfProfilingStage.SupportingDocuments => "supportingDocuments",
        RhshfProfilingStage.ReviewAndSubmit => "reviewAndSubmit",
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unmapped RhshfProfilingStage."),
    };

    public static string ToExternalEventType(this RhshfCallbackEventType eventType) => eventType switch
    {
        RhshfCallbackEventType.Decided => "DECIDED",
        RhshfCallbackEventType.OfferReady => "OFFER_READY",
        RhshfCallbackEventType.SubmittedForReview => "SUBMITTED_FOR_REVIEW",
        RhshfCallbackEventType.CorrectionRequired => "CORRECTION_REQUIRED",
        RhshfCallbackEventType.CorrectionSubmitted => "CORRECTION_SUBMITTED",
        RhshfCallbackEventType.OfferAccepted => "OFFER_ACCEPTED",
        RhshfCallbackEventType.FacilityBooked => "FACILITY_BOOKED",
        RhshfCallbackEventType.RepaymentConfirmed => "REPAYMENT_CONFIRMED",
        RhshfCallbackEventType.RepaymentReversed => "REPAYMENT_REVERSED",
        RhshfCallbackEventType.RepaymentDebitFailed => "REPAYMENT_DEBIT_FAILED",
        RhshfCallbackEventType.BalanceUpdated => "BALANCE_UPDATED",
        RhshfCallbackEventType.FacilitySettled => "FACILITY_SETTLED",
        RhshfCallbackEventType.ScheduleActivated => "SCHEDULE_ACTIVATED",
        RhshfCallbackEventType.ScheduleSuperseded => "SCHEDULE_SUPERSEDED",
        RhshfCallbackEventType.FacilityAmended => "FACILITY_AMENDED",
        RhshfCallbackEventType.FacilityClosed => "FACILITY_CLOSED",
        RhshfCallbackEventType.ScheduleIssued => "SCHEDULE_ISSUED",
        RhshfCallbackEventType.ScheduleAmended => "SCHEDULE_AMENDED",
        RhshfCallbackEventType.BookingRequested => "FACILITY_BOOKING_REQUESTED",
        RhshfCallbackEventType.BookingApproved => "FACILITY_BOOKING_APPROVED",
        RhshfCallbackEventType.BookingSubmitted => "FACILITY_BOOKING_SUBMITTED",
        RhshfCallbackEventType.BookingFailed => "FACILITY_BOOKING_FAILED",
        RhshfCallbackEventType.BookingReconRequired => "FACILITY_BOOKING_RECONCILIATION_REQUIRED",
        RhshfCallbackEventType.DrawdownConfirmed => "FACILITY_DRAWDOWN_CONFIRMED",
        RhshfCallbackEventType.FacilityReconciled => "FACILITY_RECONCILED",
        RhshfCallbackEventType.PostingStatusChanged => "POSTING_STATUS_CHANGED",
        RhshfCallbackEventType.RepaymentReserved => "REPAYMENT_RESERVED",
        RhshfCallbackEventType.ExcessValueDetected => "REPAYMENT_EXCESS_DETECTED",
        RhshfCallbackEventType.ExcessValueResolved => "REPAYMENT_EXCESS_RESOLVED",
        RhshfCallbackEventType.RepaymentReceived => "REPAYMENT_RECEIVED",
        RhshfCallbackEventType.RepaymentHeld => "REPAYMENT_HELD",
        RhshfCallbackEventType.RepaymentRejected => "REPAYMENT_REJECTED",
        RhshfCallbackEventType.OpeningCertified => "FACILITY_OPENING_BALANCE_CERTIFIED",
        RhshfCallbackEventType.ProgrammeApplication => "PROGRAMME_APPLICATION_RECEIVED",
        RhshfCallbackEventType.ProgrammeCredit => "PROGRAMME_CREDIT_DECIDED",
        RhshfCallbackEventType.ProgrammeBooked => "PROGRAMME_FACILITY_BOOKED",
        RhshfCallbackEventType.ProgrammeException => "PROGRAMME_EXCEPTION_RAISED",
        RhshfCallbackEventType.ProgrammeSubsidy => "PROGRAMME_SUBSIDY_CONFIRMED",
        _ => throw new ArgumentOutOfRangeException(nameof(eventType), eventType, "Unmapped RhshfCallbackEventType."),
    };

    public static string ToExternalOfferStatus(this RhshfOfferStatus status) => status switch
    {
        RhshfOfferStatus.Generated or RhshfOfferStatus.AwaitingFacResponse => "AVAILABLE",
        RhshfOfferStatus.Accepted => "ACCEPTED",
        RhshfOfferStatus.Rejected => "REJECTED",
        RhshfOfferStatus.Expired => "EXPIRED",
        RhshfOfferStatus.Superseded => "SUPERSEDED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unmapped RhshfOfferStatus."),
    };
}
