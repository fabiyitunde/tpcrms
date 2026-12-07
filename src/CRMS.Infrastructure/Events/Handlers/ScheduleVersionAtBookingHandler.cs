using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Events.Handlers;

/// <summary>
/// Records a newly booked loan's schedule from core banking as version 1 (CRMS-LR-004 BR-001, SCOPE-8), on
/// every track, while ScheduleVersionsEnabled is on for the facility. Reads core banking only; never books,
/// approves or posts. If core banking cannot be read now, nothing is lost: the next read-back records the
/// schedule as the loan's first version.
/// </summary>
public class ScheduleVersionAtBookingHandler : IDomainEventHandler<CreditFacilityBookedEvent>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;
    private readonly IFineractDirectService _cbs;
    private readonly IScheduleVersionRecorder _recorder;
    private readonly IScheduleVersionRepository _versions;
    private readonly ILogger<ScheduleVersionAtBookingHandler> _logger;

    public ScheduleVersionAtBookingHandler(ICreditFacilityRepository facilities, IFinancialSwitches switches, IFineractDirectService cbs,
        IScheduleVersionRecorder recorder, IScheduleVersionRepository versions, ILogger<ScheduleVersionAtBookingHandler> logger)
    {
        _facilities = facilities;
        _switches = switches;
        _cbs = cbs;
        _recorder = recorder;
        _versions = versions;
        _logger = logger;
    }

    public async Task HandleAsync(CreditFacilityBookedEvent domainEvent, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(domainEvent.CreditFacilityId, ct);
        if (facility?.CbsLoanId is not { } loanId)
            return;
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ScheduleVersionsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return;

        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
        {
            _logger.LogWarning("Schedule at booking: core banking could not be read for {Facility}: {Error}. The read-back will record it.",
                facility.FacilityReference, read.Error);
            return;
        }
        var captured = await _recorder.CaptureAsync(facility, read.Value,
            new ScheduleCaptureRequest(ScheduleVersionSource.Booking, "Core banking's schedule when the loan was booked.",
                $"booking-{facility.Id:N}", RaiseExceptions: true), ct);
        if (captured.Version is not null && !await _versions.TrySaveAsync(ct))
            _logger.LogInformation("Schedule at booking for {Facility} was recorded by another writer first.", facility.FacilityReference);
    }
}
