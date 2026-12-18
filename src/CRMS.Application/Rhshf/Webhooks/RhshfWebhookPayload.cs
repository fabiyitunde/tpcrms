using System.Text.Json.Serialization;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Application.Rhshf.Webhooks;

/// <summary>
/// Matches the brief's §4.4 example field-for-field. ActionRequired is omitted from the serialized
/// JSON entirely (not sent as null) on the terminal Decided payload — only the non-terminal
/// OfferReady payload sets it. Lives in Application (not Infrastructure, despite being consumed by
/// Infrastructure's RhshfCallbackService) because it has no Infrastructure dependency of its own,
/// and Phase 11's status endpoint reuses RhshfWebhookDecisionPayload directly for its "decision"
/// field — "same shape as §4.4's payload once populated" per the brief, at the type level, not just
/// structurally.
/// </summary>
public record RhshfWebhookPayload(
    string Reference,
    Guid SubmissionId,
    string Status,
    RhshfWebhookDecisionPayload? Decision,
    string EventId,
    DateTime OccurredAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActionRequired = null,
    /// <summary>Where the FAC must go to satisfy ActionRequired — the portal appends its own freshly
    /// minted token. Omitted from the JSON when null, same as ActionRequired.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActionUrl = null,
    /// <summary>Why this was sent. Additive — the fields below were added for the portal's credit
    /// status display and are ignored by a consumer that does not know them.</summary>
    string? EventType = null,
    string? CreditStatus = null,
    int StateVersion = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RhshfPortalOfferPayload? Offer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RhshfPortalCorrectionPayload? Correction = null,
    /// <summary>The EOPs the offer or decision was made on (CRMSQA#3 contract point 4). Omitted until
    /// there is an offer or a final decision.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RhshfPortalDecisionBasis>? DecisionBasis = null,
    /// <summary>By when the FAC must act on ActionRequired; omitted when there is no deadline.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? ActionDeadline = null,
    /// <summary>See <see cref="RhshfPortalStateBuilder.SchemaVersion"/>.</summary>
    int SchemaVersion = RhshfPortalStateBuilder.SchemaVersion,
    /// <summary>Why the case is where it is; omitted when there is no reason to give.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StatusReasonCode = null,
    /// <summary>Set while the current review follows an amendment of the EOPs (CRMSQA#3); omitted otherwise.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RhshfPortalAmendment? Amendment = null,
    /// <summary>The booked loan, on FACILITY_BOOKED only (CRMS-LR-003, CRMSQA#10 and #14); omitted otherwise.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RhshfPortalFacilityPayload? Facility = null,
    /// <summary>The bank's recommended loan, where it lends less than the EOP (December 2026): each EOP's
    /// farmers and amount, and each line, as sent and as recommended. Sent with an offer or an approval,
    /// only when the recommendation is below the EOP; omitted otherwise.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RhshfPortalRecommendationPayload? Recommendation = null);

public record RhshfWebhookDecisionPayload(
    string Outcome,
    decimal? ApprovedAmount,
    string Currency,
    string[] Reasons,
    DateTime DecidedAt,
    string DecidedBy,
    /// <summary>The core banking loan account the approval was booked as. Additive and behind
    /// the ServicingPortalEventsEnabled financial switch; omitted while that is off and before booking.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LoanNumber = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? DisbursementDate = null);

/// <summary>
/// The booked facility as the portal sees it. Carries the identifiers the portal keys on (programme,
/// season, FAC, EOPs, case and cycle) beside the CRMS's and core banking's, so the portal can match it
/// without the FAC's name. The repayment account is masked to its last four digits.
/// </summary>
public record RhshfPortalFacilityPayload(
    Guid FacilityId,
    string FacilityReference,
    string Status,
    int Version,
    string? Programme,
    string? Season,
    string? FacId,
    IReadOnlyList<Guid> EopIds,
    string CaseReference,
    int Cycle,
    long? CbsLoanId,
    string? LoanAccountNumber,
    long? CbsClientId,
    string? RepaymentAccountMasked,
    DateOnly? BookingDate,
    DateOnly? DisbursementDate,
    string Currency,
    decimal ApprovedAmount,
    decimal FacilityLimit,
    decimal? BookedPrincipal,
    decimal? DrawnPrincipal,
    /// <summary>The product and the version of it the loan was booked on (CRMS-LR-002 CP-24). Only on a
    /// facility booked while ProductVersioningEnabled was on; omitted otherwise.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProductCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ProductVersion = null,
    /// <summary>CRMS-LR-006 section 5 (CRMSQA#10): the booking status, the offer it was booked on, the participant
    /// type and each EOP with its approval snapshot. Sent only while ServicingPortalLifecycleUpdates is on.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BookingStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? OfferId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? OfferVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ParticipantType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RhshfPortalFacilityEop>? Eops = null);

/// <summary>
/// The bank's recommended loan against the EOPs. The portal's own ids are used throughout, so it can
/// match each EOP and line to its record and adjust the EOP and supplier releases to what is financed.
/// Every line and charge of every EOP is listed, changed or not, so the figures foot without the portal
/// having to fill gaps from its own copy: an EOP's loan amount is the sum of its lines and charges that
/// are in the loan, and the recommended loan is the sum of the EOPs plus <see cref="UnallocatedAmount"/>.
/// </summary>
public record RhshfPortalRecommendationPayload(
    string Currency,
    decimal EopLoanAmount,
    decimal RecommendedLoanAmount,
    int? FarmersFinanced,
    string? Rationale,
    IReadOnlyList<RhshfPortalRecommendedEop> Eops,
    /// <summary>Any part of the loan the portal did not attribute to an EOP, carried unchanged.</summary>
    decimal UnallocatedAmount = 0m);

/// <summary>One EOP as recommended. Excluded means the bank finances none of it.</summary>
public record RhshfPortalRecommendedEop(
    Guid? EopId, string? EopReference, bool Excluded, int? OriginalFarmers, int? Farmers,
    decimal OriginalLoanAmount, decimal LoanAmount, string? Reason, IReadOnlyList<RhshfPortalRecommendedLine> Lines,
    IReadOnlyList<RhshfPortalRecommendedCharge>? Charges = null);

/// <summary>One line as recommended. Amounts include the line's packaging excess. InLoan is false for a
/// line the portal sent as outside the loan: it is listed but not counted in the EOP's loan amount.</summary>
public record RhshfPortalRecommendedLine(
    Guid? LineId, string Item, bool Excluded, decimal? OriginalQuantityPerFarmer, decimal? QuantityPerFarmer,
    decimal OriginalAmount, decimal Amount, string? Reason,
    bool InLoan = true, bool PerFarmer = true, string? Unit = null, string? Supplier = null);

/// <summary>One of an EOP's charges as recommended: insurance, workingCapital or techServicesFee.</summary>
public record RhshfPortalRecommendedCharge(string Code, string Label, decimal OriginalAmount, decimal Amount, bool InLoan);

/// <summary>One EOP a facility finances, with the approval snapshot the portal sent for it.</summary>
public record RhshfPortalFacilityEop(Guid? EopId, string? EopReference, int? EopRevision, string? SnapshotHash, decimal LoanAmount);

/// <summary>Builds the envelope off the profile's CURRENT state, not the state when the event fired.
/// A retry that lands after the case has moved on therefore reports where the case is now — with a
/// higher stateVersion — rather than replaying a stale instruction such as "review the offer" for an
/// offer already accepted. The event type only records what prompted the send.</summary>
public static class RhshfWebhookPayloadBuilder
{
    /// <param name="currentOffer">The offer for the profile's current cycle, if any.</param>
    /// <param name="offerUrl">The FAC-facing offer page, resolved by the caller (which has the
    /// configured public host); null omits it.</param>
    /// <param name="profilingUrl">The FAC-facing profiling form, for a correction; null omits it.</param>
    /// <param name="facility">The case's facility for the current cycle, if one is recorded. Sent as the
    /// facility block on FACILITY_BOOKED.</param>
    /// <param name="includeLoanDetails">the ServicingPortalEventsEnabled financial switch: adds the loan number and
    /// disbursement date to an approved decision.</param>
    public static RhshfWebhookPayload Build(
        RhshfCreditProfile profile, RhshfCallbackEventType eventType, string eventId, DateTime eventOccurredAt,
        RhshfOffer? currentOffer = null, string? offerUrl = null, string? profilingUrl = null,
        CreditFacility? facility = null, bool includeLoanDetails = false, string? bookingStatus = null,
        RhshfLoanRecommendation? recommendation = null)
    {
        var state = RhshfPortalStateBuilder.Build(profile, currentOffer, offerUrl, profilingUrl);

        var decision = BuildDecision(profile, eventOccurredAt);
        if (decision is not null && includeLoanDetails && profile.DecisionOutcome == RhshfDecisionOutcome.Approved
            && facility?.CbsLoanAccountNumber is not null)
            decision = decision with { LoanNumber = facility.CbsLoanAccountNumber, DisbursementDate = facility.DisbursementDate };

        return new RhshfWebhookPayload(
            Reference: profile.Reference,
            SubmissionId: profile.SubmissionId,
            Status: profile.Status.ToExternalStatus(),
            Decision: decision,
            EventId: eventId,
            OccurredAt: eventOccurredAt,
            ActionRequired: state.ActionRequired,
            ActionUrl: state.ActionUrl,
            EventType: eventType.ToExternalEventType(),
            CreditStatus: state.CreditStatus,
            StateVersion: state.StateVersion,
            Offer: state.Offer,
            Correction: state.Correction,
            DecisionBasis: state.DecisionBasis,
            ActionDeadline: state.ActionDeadline,
            StatusReasonCode: state.StatusReasonCode,
            Amendment: state.Amendment,
            Facility: eventType == RhshfCallbackEventType.FacilityBooked && facility is not null
                ? BuildFacility(profile, facility, bookingStatus)
                : null,
            Recommendation: BuildRecommendation(profile, currentOffer, recommendation));
    }

    /// <param name="bookingStatus">The LR-006 booking status; given only while ServicingPortalLifecycleUpdates is on, and
    /// with it the offer, participant type and EOP snapshots are added.</param>
    public static RhshfPortalFacilityPayload BuildFacility(RhshfCreditProfile profile, CreditFacility facility, string? bookingStatus = null) => new(
        FacilityId: facility.Id,
        FacilityReference: facility.FacilityReference,
        Status: ToExternalFacilityStatus(facility.Status),
        Version: facility.Version,
        Programme: facility.Programme,
        Season: facility.Season,
        FacId: facility.BorrowerPartyId,
        EopIds: profile.FinancingEops.Where(e => e.EopId is not null).Select(e => e.EopId!.Value).ToList(),
        CaseReference: profile.Reference,
        Cycle: facility.Cycle,
        CbsLoanId: facility.CbsLoanId,
        LoanAccountNumber: facility.CbsLoanAccountNumber,
        CbsClientId: facility.CbsClientId,
        RepaymentAccountMasked: facility.RepaymentAccountNumberMasked,
        BookingDate: facility.BookingDate,
        DisbursementDate: facility.DisbursementDate,
        Currency: facility.Currency,
        ApprovedAmount: facility.ApprovedAmount,
        FacilityLimit: facility.FacilityLimit,
        BookedPrincipal: facility.BookedPrincipal,
        DrawnPrincipal: facility.DrawnPrincipal,
        ProductCode: facility.ProductVersionNumber is null ? null : facility.ProductCode,
        ProductVersion: facility.ProductVersionNumber,
        BookingStatus: bookingStatus,
        OfferId: bookingStatus is null ? null : facility.OfferId,
        OfferVersion: bookingStatus is null ? null : facility.OfferVersion,
        ParticipantType: bookingStatus is null ? null : "FAC",
        Eops: bookingStatus is null ? null : profile.FinancingEops
            .Select(e => new RhshfPortalFacilityEop(e.EopId, e.EopReference, e.EopRevision, e.SnapshotHash, e.LoanAmount)).ToList());

    public static string ToExternalFacilityStatus(CreditFacilityStatus status) => status switch
    {
        CreditFacilityStatus.BookingRequested => "BOOKING_REQUESTED",
        CreditFacilityStatus.BookingPending => "BOOKING_PENDING",
        CreditFacilityStatus.PendingReconciliation => "PENDING_RECONCILIATION",
        CreditFacilityStatus.Booked => "BOOKED",
        CreditFacilityStatus.Active => "ACTIVE",
        CreditFacilityStatus.Settled => "SETTLED",
        CreditFacilityStatus.Overpaid => "OVERPAID",
        CreditFacilityStatus.Cancelled => "CANCELLED",
        CreditFacilityStatus.BookingFailed => "BOOKING_FAILED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unmapped CreditFacilityStatus."),
    };

    /// <summary>
    /// The recommendation block: only once there is an offer or an approval (the portal acts on what
    /// was offered, not on a working figure), only for a recommendation below the EOP made in the
    /// current cycle, and only while it is still the amount the case carries.
    /// </summary>
    public static RhshfPortalRecommendationPayload? BuildRecommendation(
        RhshfCreditProfile profile, RhshfOffer? currentOffer, RhshfLoanRecommendation? recommendation)
    {
        if (recommendation is not { IsReduced: true }
            || recommendation.RhshfCreditProfileId != profile.Id
            || recommendation.CycleNumber != profile.CurrentCycleNumber
            || profile.CurrentRecommendedAmount != recommendation.RecommendedLoanAmount)
            return null;
        if (currentOffer is null && profile.Status != RhshfCaseStatus.Approved)
            return null;

        var breakdown = recommendation.Breakdown;
        var lines = profile.FinancingLines.ToDictionary(l => l.Id);
        var eops = profile.FinancingEops.ToDictionary(e => e.Id);
        return new RhshfPortalRecommendationPayload(
            Currency: profile.Currency,
            EopLoanAmount: breakdown.OriginalLoanAmount,
            RecommendedLoanAmount: breakdown.RecommendedLoanAmount,
            FarmersFinanced: breakdown.Eops.Where(e => !e.Excluded).Select(e => e.Farmers)
                .Aggregate((int?)0, (sum, f) => f is null ? sum : sum + f),
            Rationale: recommendation.Rationale,
            Eops: breakdown.Eops.Select(e =>
            {
                var eop = eops.GetValueOrDefault(e.Key);
                return new RhshfPortalRecommendedEop(
                    eop?.EopId, eop?.EopReference, e.Excluded, e.OriginalFarmers, e.Excluded ? 0 : e.Farmers,
                    e.OriginalLoan, e.Loan, e.Reason,
                    e.Lines.Select(l => new RhshfPortalRecommendedLine(
                        lines.GetValueOrDefault(l.LineId)?.LineId, lines.GetValueOrDefault(l.LineId)?.Item ?? l.Description,
                        l.Excluded || e.Excluded, l.OriginalQuantity, l.Quantity,
                        l.OriginalAmount, l.Amount, l.Reason, l.InLoan, l.PerFarmer, l.Unit, l.Supplier)).ToList(),
                    e.Charges.Select(c => new RhshfPortalRecommendedCharge(c.Code, c.Label, c.OriginalAmount, c.Amount, c.InLoan)).ToList());
            }).ToList(),
            UnallocatedAmount: breakdown.Unallocated);
    }

    /// <summary>"reasons" is populated on DECLINE / INFO_REQUIRED only (brief §4.4) — DecisionNotes
    /// on an Approved outcome is an internal audit note (e.g. "Booked as Fineract loan LN-000123."),
    /// not a decline reason, so it must not leak into this array. Shared by both the webhook and
    /// Phase 11's status endpoint.</summary>
    public static RhshfWebhookDecisionPayload? BuildDecision(RhshfCreditProfile profile, DateTime fallbackDecidedAt)
    {
        if (profile.DecisionOutcome is null)
            return null;

        return new RhshfWebhookDecisionPayload(
            Outcome: profile.DecisionOutcome.Value.ToExternalOutcome(),
            ApprovedAmount: profile.ApprovedAmount,
            Currency: profile.Currency,
            Reasons: profile.DecisionOutcome != RhshfDecisionOutcome.Approved && !string.IsNullOrWhiteSpace(profile.DecisionNotes)
                ? [profile.DecisionNotes]
                : [],
            DecidedAt: profile.DecidedAt ?? fallbackDecidedAt,
            DecidedBy: profile.DecidedBy ?? "CRMS");
    }
}
