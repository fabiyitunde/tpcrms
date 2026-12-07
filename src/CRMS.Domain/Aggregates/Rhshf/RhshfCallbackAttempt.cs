using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// One outbound-webhook delivery attempt (design doc §4.4, Phase 10) — its own aggregate root, own
/// table (like RhshfCommitteeReview/RhshfOffer/RhshfLegalClearance), not a navigable child of
/// RhshfCreditProfile despite the plan's "child entity" phrasing — a background service polls due
/// attempts across ALL profiles at once, which needs a flat repository query, not a
/// load-one-profile-then-look-at-its-collection access pattern.
///
/// One row per attempt, immutable once resolved (RecordResult). EventId is stable across every
/// retry of the same logical event (the portal de-dupes on it); a failed-but-retryable attempt gets
/// a brand new row for the next attempt rather than mutating this one, so history is fully
/// preserved for the exhausted-retry manual-reconciliation case the brief asks for.
/// </summary>
public class RhshfCallbackAttempt : AggregateRoot
{
    public Guid RhshfCreditProfileId { get; private set; }
    public string EventId { get; private set; } = string.Empty;
    public RhshfCallbackEventType EventType { get; private set; }

    /// <summary>When the underlying domain event actually fired — stable across retries, used for
    /// the payload's decidedAt/occurredAt so it doesn't drift to "now" on a later retry.</summary>
    public DateTime EventOccurredAt { get; private set; }

    public int AttemptNumber { get; private set; }
    public DateTime? SentAt { get; private set; }
    public int? ResponseStatusCode { get; private set; }
    public bool Succeeded { get; private set; }

    /// <summary>Null once resolved (succeeded, or exhausted all attempts) — the background service's
    /// due-query is simply "not succeeded and NextRetryAt has passed", so an exhausted attempt
    /// naturally drops out without a separate status flag.</summary>
    public DateTime? NextRetryAt { get; private set; }

    /// <summary>Set on a servicing update (repayment, balance, settlement): the stored event whose
    /// frozen payload this attempt sends. Null on the case-status updates, whose payload is built from
    /// the case as it stands at send time.</summary>
    public Guid? ServicingPortalEventId { get; private set; }

    protected RhshfCallbackAttempt() { }

    public static RhshfCallbackAttempt CreateFirst(Guid rhshfCreditProfileId, RhshfCallbackEventType eventType, DateTime eventOccurredAt)
        => new()
        {
            RhshfCreditProfileId = rhshfCreditProfileId,
            EventId = $"evt_{Guid.NewGuid():N}",
            EventType = eventType,
            EventOccurredAt = eventOccurredAt,
            AttemptNumber = 1,
            NextRetryAt = DateTime.UtcNow,
        };

    /// <summary>The event id of a facility's FACILITY_BOOKED: one per facility, the same whoever raises it
    /// (the booking, or the first servicing update of a facility the back-fill brought in), so it is
    /// raised once and the portal de-dupes any repeat on it.</summary>
    public static string FacilityBookedEventId(Guid creditFacilityId) => $"evt_{creditFacilityId:N}";

    /// <summary>The facility id a FACILITY_BOOKED attempt's event id may name. An attempt raised before the
    /// event id named the facility carries a random id of the same shape (evt_ and a guid), so this is
    /// only a facility when a facility with this id exists; callers look it up, and fall back to the
    /// case's current cycle when none does.</summary>
    public Guid? FacilityBookedFacilityId =>
        EventType == RhshfCallbackEventType.FacilityBooked ? FacilityIdNamedBy(EventId) : null;

    /// <summary>The guid in an "evt_{guid}" event id, which names a facility only if one has that id.</summary>
    public static Guid? FacilityIdNamedBy(string eventId) =>
        eventId.StartsWith("evt_", StringComparison.Ordinal) && Guid.TryParseExact(eventId[4..], "N", out var id) ? id : null;

    /// <summary>The first attempt to send FACILITY_BOOKED for one facility (CRMS-LR-003, L6-ORDER).</summary>
    public static RhshfCallbackAttempt CreateFacilityBooked(Guid rhshfCreditProfileId, Guid creditFacilityId, DateTime eventOccurredAt)
        => new()
        {
            RhshfCreditProfileId = rhshfCreditProfileId,
            EventId = FacilityBookedEventId(creditFacilityId),
            EventType = RhshfCallbackEventType.FacilityBooked,
            EventOccurredAt = eventOccurredAt,
            AttemptNumber = 1,
            NextRetryAt = DateTime.UtcNow,
        };

    /// <summary>Whether this attempt carries a servicing update: one of the stored repayment, balance or
    /// settlement events, or FACILITY_BOOKED. Only these wait on the ServicingPortalEventsEnabled switch
    /// when they are sent.</summary>
    public bool IsServicingUpdate => ServicingPortalEventId is not null || EventType == RhshfCallbackEventType.FacilityBooked;

    /// <summary>The first attempt to send a servicing update. The event id is the one already written into
    /// the stored payload, so every retry and re-send carries the same id.</summary>
    public static RhshfCallbackAttempt CreateForServicingEvent(
        Guid rhshfCreditProfileId, RhshfCallbackEventType eventType, DateTime eventOccurredAt, Guid servicingPortalEventId, string eventId)
        => new()
        {
            RhshfCreditProfileId = rhshfCreditProfileId,
            EventId = eventId,
            EventType = eventType,
            EventOccurredAt = eventOccurredAt,
            AttemptNumber = 1,
            NextRetryAt = DateTime.UtcNow,
            ServicingPortalEventId = servicingPortalEventId,
        };

    /// <summary>Schedules the next attempt for the same logical event after this one failed.</summary>
    public RhshfCallbackAttempt CreateRetry(DateTime nextRetryAt)
        => new()
        {
            RhshfCreditProfileId = RhshfCreditProfileId,
            EventId = EventId,
            EventType = EventType,
            EventOccurredAt = EventOccurredAt,
            AttemptNumber = AttemptNumber + 1,
            NextRetryAt = nextRetryAt,
            ServicingPortalEventId = ServicingPortalEventId,
        };

    /// <summary>A staff-requested re-send of an event the automatic retries gave up on (or the
    /// portal says it never saw). Same EventId so a portal that did process it ignores the repeat;
    /// AttemptNumber restarts so the re-send gets its own full set of retries.</summary>
    public RhshfCallbackAttempt CreateManualResend()
        => new()
        {
            RhshfCreditProfileId = RhshfCreditProfileId,
            EventId = EventId,
            EventType = EventType,
            EventOccurredAt = EventOccurredAt,
            AttemptNumber = 1,
            NextRetryAt = DateTime.UtcNow,
            ServicingPortalEventId = ServicingPortalEventId,
        };

    /// <summary>Records the outcome of actually sending this attempt. Clears NextRetryAt regardless
    /// of outcome — on success there is nothing left to retry; on failure, the caller decides
    /// separately (via CreateRetry) whether a new row is warranted, so this row itself is done
    /// either way.</summary>
    public void RecordResult(bool succeeded, int? responseStatusCode)
    {
        SentAt = DateTime.UtcNow;
        Succeeded = succeeded;
        ResponseStatusCode = responseStatusCode;
        NextRetryAt = null;
    }
}
