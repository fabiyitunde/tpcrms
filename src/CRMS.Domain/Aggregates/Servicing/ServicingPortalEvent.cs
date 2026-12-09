using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// One servicing update raised for the RH-SHF portal (CRMS-LR-006 L6-REPAY, L6-REV, L6-BAL; LR-010
/// CS-FAILED), with its payload frozen as JSON when it was raised. The existing outbox
/// (RhshfCallbackAttempt) sends, signs and retries it; unlike the case-status updates, a retry sends
/// exactly what was raised, since a repayment is a fact about a moment, not a state to refresh.
/// <para>
/// <see cref="DedupKey"/> is unique, so a transaction is announced once however many reads find it.
/// <see cref="FamilyVersion"/> counts each family (repayment, balance, facility) separately per
/// facility, and is unique within it (repayment, balance, facility and schedule), so the portal can spot a gap or a replay in each stream.
/// </para>
/// </summary>
public class ServicingPortalEvent : AggregateRoot
{
    public const int SchemaVersion = 1;

    public Guid FacilityId { get; private set; }
    public Guid RhshfCreditProfileId { get; private set; }
    public ServicingPortalEventFamily Family { get; private set; }
    public int FamilyVersion { get; private set; }
    public RhshfCallbackEventType EventType { get; private set; }
    public string DedupKey { get; private set; } = string.Empty;
    public string EventId { get; private set; } = string.Empty;
    public string PayloadJson { get; private set; } = string.Empty;
    public DateTime OccurredAt { get; private set; }

    private ServicingPortalEvent() { }

    public static ServicingPortalEvent Raise(Guid facilityId, Guid profileId, ServicingPortalEventFamily family, int familyVersion,
        RhshfCallbackEventType eventType, string dedupKey, string eventId, string payloadJson, DateTime occurredAt) => new()
    {
        FacilityId = facilityId,
        RhshfCreditProfileId = profileId,
        Family = family,
        FamilyVersion = familyVersion,
        EventType = eventType,
        DedupKey = dedupKey,
        EventId = eventId,
        PayloadJson = payloadJson,
        OccurredAt = occurredAt,
    };

    public static string NewEventId() => $"evt_{Guid.NewGuid():N}";

    public static ServicingPortalEventFamily FamilyOf(RhshfCallbackEventType type) => type switch
    {
        RhshfCallbackEventType.RepaymentConfirmed or RhshfCallbackEventType.RepaymentReversed
            or RhshfCallbackEventType.RepaymentDebitFailed or RhshfCallbackEventType.RepaymentReserved
            or RhshfCallbackEventType.ExcessValueDetected or RhshfCallbackEventType.ExcessValueResolved or RhshfCallbackEventType.RepaymentReceived
            or RhshfCallbackEventType.RepaymentHeld or RhshfCallbackEventType.RepaymentRejected => ServicingPortalEventFamily.Repayment,
        RhshfCallbackEventType.BalanceUpdated => ServicingPortalEventFamily.Balance,
        RhshfCallbackEventType.FacilitySettled or RhshfCallbackEventType.FacilityAmended
            or RhshfCallbackEventType.FacilityClosed or RhshfCallbackEventType.OpeningCertified => ServicingPortalEventFamily.Facility,
        RhshfCallbackEventType.ScheduleActivated or RhshfCallbackEventType.ScheduleSuperseded
            or RhshfCallbackEventType.ScheduleIssued or RhshfCallbackEventType.ScheduleAmended => ServicingPortalEventFamily.Schedule,
        RhshfCallbackEventType.BookingRequested or RhshfCallbackEventType.BookingApproved
            or RhshfCallbackEventType.BookingSubmitted or RhshfCallbackEventType.BookingFailed
            or RhshfCallbackEventType.BookingReconRequired or RhshfCallbackEventType.DrawdownConfirmed
            or RhshfCallbackEventType.FacilityReconciled => ServicingPortalEventFamily.Booking,
        RhshfCallbackEventType.PostingStatusChanged => ServicingPortalEventFamily.Posting,
        RhshfCallbackEventType.ProgrammeApplication or RhshfCallbackEventType.ProgrammeCredit or RhshfCallbackEventType.ProgrammeBooked
            or RhshfCallbackEventType.ProgrammeException or RhshfCallbackEventType.ProgrammeSubsidy => ServicingPortalEventFamily.Programme,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a servicing update."),
    };
}
