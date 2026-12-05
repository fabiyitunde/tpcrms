using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Events.Handlers;

/// <summary>
/// Queues FACILITY_BOOKED for the RH-SHF portal when an RH-SHF loan is booked and disbursed
/// (CRMS-LR-003, CRMSQA#10). The same outbox as every other portal update: this writes the row,
/// RhshfCallbackBackgroundService sends, signs and retries it. Only while Servicing:PortalEventsEnabled
/// is on; with it off the facility is still recorded, and nobody outside the CRMS is told.
/// </summary>
public class FacilityBookedCallbackHandler : IDomainEventHandler<CreditFacilityBookedEvent>
{
    private readonly IRhshfCallbackAttemptRepository _repo;
    private readonly IServicingSwitches _switches;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<FacilityBookedCallbackHandler> _logger;

    public FacilityBookedCallbackHandler(
        IRhshfCallbackAttemptRepository repo, IServicingSwitches switches, IUnitOfWork uow, ILogger<FacilityBookedCallbackHandler> logger)
    {
        _repo = repo;
        _switches = switches;
        _uow = uow;
        _logger = logger;
    }

    public async Task HandleAsync(CreditFacilityBookedEvent domainEvent, CancellationToken ct = default)
    {
        if (domainEvent.Track != FacilityTrack.Rhshf || !_switches.PortalEventsEnabled)
            return;

        var attempt = RhshfCallbackAttempt.CreateFirst(domainEvent.SourceId, RhshfCallbackEventType.FacilityBooked, domainEvent.OccurredAt);
        await _repo.AddAsync(attempt, ct);
        await _uow.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Enqueued RH-SHF FACILITY_BOOKED webhook {EventId} for profile {ProfileId}, facility {FacilityId}",
            attempt.EventId, domainEvent.SourceId, domainEvent.CreditFacilityId);
    }
}
