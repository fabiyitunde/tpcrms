using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Booking;

/// <summary>
/// The booking lifecycle's updates to the RH-SHF portal (CRMS-LR-003 EVT-BK, AC-14): one per step, each with its
/// own event id, the correlation id of the booking request, the schema version, the family version and the
/// facility's state version, through the same outbox and retries as every servicing update (BK-23). Raised only
/// while FacilityBookingEvents and ServicingPortalEventsEnabled are both on; never stops what raised it.
/// Corporate and NAMP have no portal for these: their audit is the booking request's own history.
/// </summary>
public interface IFacilityBookingEvents
{
    Task RaiseAsync(CreditFacility facility, RhshfCallbackEventType type, FacilityBookingRequest? request, string? reason = null,
        FacilityDrawdown? drawdown = null, CancellationToken ct = default);
}

public class FacilityBookingEvents : IFacilityBookingEvents
{
    private readonly ServicingPortalEventWriter _writer;
    private readonly IFinancialSwitches _switches;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<FacilityBookingEvents> _logger;

    public FacilityBookingEvents(ServicingPortalEventWriter writer, IFinancialSwitches switches, IUnitOfWork uow, ILogger<FacilityBookingEvents> logger)
    {
        _writer = writer;
        _switches = switches;
        _uow = uow;
        _logger = logger;
    }

    /// <summary>The key that keeps each step to one update: the request (or drawdown), the step, and the
    /// state it reports, so a repeated step raises nothing new (BK-12, BK-22).</summary>
    public static string Key(RhshfCallbackEventType type, Guid facilityId, FacilityBookingRequest? request, FacilityDrawdown? drawdown) =>
        $"BK:{type}:{facilityId:N}:{request?.Id.ToString("N") ?? "-"}:{drawdown?.Id.ToString("N") ?? "-"}";

    public async Task RaiseAsync(CreditFacility facility, RhshfCallbackEventType type, FacilityBookingRequest? request, string? reason = null,
        FacilityDrawdown? drawdown = null, CancellationToken ct = default)
    {
        if (!Programmes.ServicingPortalTracks.Sends(facility.Track))
            return;
        try
        {
            if (!await _switches.IsOnAsync(FinancialSwitchNames.FacilityBookingEvents, SwitchProgrammes.Of(facility), facility.ProductCode, ct)
                || !await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
                return;

            var payload = new PortalBookingPayload(
                SourceSystem: "CRMS",
                BookingRequestReference: request?.Reference,
                InstructionReference: request?.InstructionReference,
                OfferId: facility.OfferId,
                OfferVersion: facility.OfferVersion,
                Status: request is not null ? request.Status.ToString() : facility.Status.ToString(),
                ApprovedAmount: facility.ApprovedAmount,
                FacilityLimit: facility.FacilityLimit,
                BookedPrincipal: facility.BookedPrincipal,
                DrawnPrincipal: facility.DrawnPrincipal,
                UndrawnAmount: facility.UndrawnAmount,
                StateVersion: facility.Version,
                DrawdownReference: drawdown?.ExternalId,
                DrawdownAmount: drawdown?.DisbursedAmount ?? drawdown?.Amount,
                DrawdownDate: drawdown?.DisbursedOn,
                Reason: reason);
            var raised = await _writer.RaiseBookingAsync(facility, type, Key(type, facility.Id, request, drawdown), DateTime.UtcNow,
                request?.CorrelationId, payload, ct);
            if (raised is not null)
                await _uow.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Facility {Reference}: the {Type} update to the portal could not be raised.", facility.FacilityReference, type);
        }
    }
}
