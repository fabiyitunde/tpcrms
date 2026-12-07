using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Rhshf;

public class RhshfCallbackAttemptRepository : IRhshfCallbackAttemptRepository
{
    private readonly CRMSDbContext _context;

    public RhshfCallbackAttemptRepository(CRMSDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<RhshfCallbackAttempt>> GetDueAsync(DateTime asOf, CancellationToken ct = default)
        => await _context.RhshfCallbackAttempts
            .Where(x => !x.Succeeded && x.NextRetryAt != null && x.NextRetryAt <= asOf)
            .OrderBy(x => x.NextRetryAt)
            // FACILITY_BOOKED first among attempts due at the same moment: it is raised just before the
            // first servicing update of a back-filled facility, and the portal must hear it first.
            .ThenBy(x => x.EventType == Domain.Enums.RhshfCallbackEventType.FacilityBooked ? 0 : 1)
            .ToListAsync(ct);

    /// <summary>Read fresh, never from this context's memory: the sender updates these rows from another
    /// context, and a staff session that queued a re-send kept showing it as waiting after the portal had
    /// accepted it, and would have refused a second re-send as still queued (CRMSQA#2).</summary>
    public async Task<IReadOnlyList<RhshfCallbackAttempt>> GetByProfileAsync(Guid rhshfCreditProfileId, CancellationToken ct = default)
        => await _context.RhshfCallbackAttempts
            .AsNoTracking()
            .Where(x => x.RhshfCreditProfileId == rhshfCreditProfileId)
            .ToListAsync(ct);

    public async Task AddAsync(RhshfCallbackAttempt attempt, CancellationToken ct = default)
        => await _context.RhshfCallbackAttempts.AddAsync(attempt, ct);

    public async Task<bool> FacilityBookedRaisedAsync(Guid rhshfCreditProfileId, Guid creditFacilityId, DateTime since, CancellationToken ct = default)
    {
        var eventId = RhshfCallbackAttempt.FacilityBookedEventId(creditFacilityId);
        if (_context.RhshfCallbackAttempts.Local.Any(x => x.EventType == Domain.Enums.RhshfCallbackEventType.FacilityBooked
                && (x.EventId == eventId || (x.RhshfCreditProfileId == rhshfCreditProfileId && x.EventOccurredAt >= since))))
            return true;
        return await _context.RhshfCallbackAttempts.AsNoTracking()
            .AnyAsync(x => x.EventType == Domain.Enums.RhshfCallbackEventType.FacilityBooked
                           && (x.EventId == eventId || (x.RhshfCreditProfileId == rhshfCreditProfileId && x.EventOccurredAt >= since)), ct);
    }
}
