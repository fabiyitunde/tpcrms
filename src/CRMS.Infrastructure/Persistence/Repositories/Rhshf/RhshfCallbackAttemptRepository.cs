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
        const Domain.Enums.RhshfCallbackEventType facilityBooked = Domain.Enums.RhshfCallbackEventType.FacilityBooked;
        var eventId = RhshfCallbackAttempt.FacilityBookedEventId(creditFacilityId);
        if (_context.RhshfCallbackAttempts.Local.Any(x => x.EventType == facilityBooked && x.EventId == eventId)
            || await _context.RhshfCallbackAttempts.AsNoTracking().AnyAsync(x => x.EventType == facilityBooked && x.EventId == eventId, ct))
            return true;

        // Before the event id named the facility it was a random id, so a FACILITY_BOOKED is recognised
        // by its case and date instead. Only such an attempt counts: one whose id names another facility
        // (the case's next cycle, say) is that facility's, not this one's.
        var candidates = _context.RhshfCallbackAttempts.Local
            .Where(x => x.EventType == facilityBooked && x.RhshfCreditProfileId == rhshfCreditProfileId && x.EventOccurredAt >= since)
            .Select(x => x.EventId)
            .Concat(await _context.RhshfCallbackAttempts.AsNoTracking()
                .Where(x => x.EventType == facilityBooked && x.RhshfCreditProfileId == rhshfCreditProfileId && x.EventOccurredAt >= since)
                .Select(x => x.EventId)
                .Distinct()
                .ToListAsync(ct))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (candidates.Count == 0)
            return false;

        var named = candidates.Select(RhshfCallbackAttempt.FacilityIdNamedBy).OfType<Guid>().Distinct().ToList();
        var facilities = named.Count == 0
            ? []
            : _context.CreditFacilities.Local.Where(f => named.Contains(f.Id)).Select(f => f.Id)
                .Concat(await _context.CreditFacilities.AsNoTracking().Where(f => named.Contains(f.Id)).Select(f => f.Id).ToListAsync(ct))
                .ToHashSet();
        return candidates.Any(id => RhshfCallbackAttempt.FacilityIdNamedBy(id) is not { } f || !facilities.Contains(f));
    }
}
