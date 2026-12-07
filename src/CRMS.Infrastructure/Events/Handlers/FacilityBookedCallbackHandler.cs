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
/// RhshfCallbackBackgroundService sends, signs and retries it. Only while the ServicingPortalEventsEnabled
/// financial switch is on for the facility; with it off the facility is still recorded, and nobody outside
/// the CRMS is told until the switch is on and the facility's first servicing update raises it then.
/// </summary>
public class FacilityBookedCallbackHandler : IDomainEventHandler<CreditFacilityBookedEvent>
{
    private readonly IRhshfCallbackAttemptRepository _repo;
    private readonly IFinancialSwitches _switches;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<FacilityBookedCallbackHandler> _logger;
    private readonly FacilityBookingCheck? _bookingCheck;

    public FacilityBookedCallbackHandler(
        IRhshfCallbackAttemptRepository repo, IFinancialSwitches switches, ICreditFacilityRepository facilities, IUnitOfWork uow,
        ILogger<FacilityBookedCallbackHandler> logger, FacilityBookingCheck? bookingCheck = null)
    {
        _bookingCheck = bookingCheck;
        _repo = repo;
        _switches = switches;
        _facilities = facilities;
        _uow = uow;
        _logger = logger;
    }

    public async Task HandleAsync(CreditFacilityBookedEvent domainEvent, CancellationToken ct = default)
    {
        if (domainEvent.Track != FacilityTrack.Rhshf)
            return;
        var facility = await _facilities.GetByIdAsync(domainEvent.CreditFacilityId, ct);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility?.ProductCode, ct))
            return;
        // LR-006 L6-BOOKVAL: a booking that does not match its case is held for a person, not announced.
        if (facility is not null && _bookingCheck is not null && await _bookingCheck.HoldAsync(facility, null, DateTime.UtcNow, ct))
        {
            await _uow.SaveChangesAsync(ct);
            _logger.LogWarning("RH-SHF FACILITY_BOOKED held for facility {Reference}: the booking does not match its case",
                facility.FacilityReference);
            return;
        }
        // Once per facility, whoever raised it first.
        if (await _repo.FacilityBookedRaisedAsync(domainEvent.SourceId, domainEvent.CreditFacilityId, domainEvent.OccurredAt, ct))
            return;

        var attempt = RhshfCallbackAttempt.CreateFacilityBooked(domainEvent.SourceId, domainEvent.CreditFacilityId, domainEvent.OccurredAt);
        await _repo.AddAsync(attempt, ct);
        await _uow.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Enqueued RH-SHF FACILITY_BOOKED webhook {EventId} for profile {ProfileId}, facility {FacilityId}",
            attempt.EventId, domainEvent.SourceId, domainEvent.CreditFacilityId);
    }
}
