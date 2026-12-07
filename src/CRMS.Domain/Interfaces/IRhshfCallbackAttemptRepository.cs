using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Domain.Interfaces;

public interface IRhshfCallbackAttemptRepository
{
    /// <summary>Attempts ready to (re)send right now — not yet resolved and past their scheduled
    /// retry time. An exhausted attempt (all retries used up) naturally never appears here again
    /// since no further row gets a NextRetryAt.</summary>
    Task<IReadOnlyList<RhshfCallbackAttempt>> GetDueAsync(DateTime asOf, CancellationToken ct = default);

    /// <summary>Every attempt ever made for one case, for the staff-facing delivery history.</summary>
    Task<IReadOnlyList<RhshfCallbackAttempt>> GetByProfileAsync(Guid rhshfCreditProfileId, CancellationToken ct = default);

    Task AddAsync(RhshfCallbackAttempt attempt, CancellationToken ct = default);

    /// <summary>Whether FACILITY_BOOKED has been raised for this facility: under its own event id, or,
    /// before the event id named the facility, for its case on or after <paramref name="since"/>.
    /// Attempts added in this unit of work and not yet saved count too.</summary>
    Task<bool> FacilityBookedRaisedAsync(Guid rhshfCreditProfileId, Guid creditFacilityId, DateTime since, CancellationToken ct = default);
}
