using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Booking;

/// <summary>
/// Where a case stands from offer to facility (CRMS-LR-003 FR-002), with each status kept apart: the credit
/// decision, the offer, the facility's configuration, the booking, the drawdowns and the repayment state are
/// never folded into one "approved". <see cref="Stage"/> places the case on the issue's logical chain (Credit
/// Approved, Offer Issued, Offer Accepted, Conditions Satisfied, Booking Requested, Booking Pending, Booked,
/// Active) or on one of its exceptional outcomes (Booking Rejected, Failed, Pending Reconciliation, Cancelled,
/// Under Investigation).
/// </summary>
public record FacilityLifecycleDto(
    FacilityTrack Track,
    Guid SourceId,
    string Stage,
    string CreditApproval,
    string OfferAcceptance,
    string FacilityConfiguration,
    string LoanBooking,
    string Drawdown,
    string Repayment,
    Guid? FacilityId,
    string? BookingRequestReference);

public record GetFacilityLifecycleQuery(FacilityTrack Track, Guid SourceId) : IRequest<ApplicationResult<FacilityLifecycleDto>>;

public class GetFacilityLifecycleHandler : IRequestHandler<GetFacilityLifecycleQuery, ApplicationResult<FacilityLifecycleDto>>
{
    private readonly GetFacilityBookingReadinessHandler _readiness;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFacilityBookingRequestRepository _requests;

    public GetFacilityLifecycleHandler(GetFacilityBookingReadinessHandler readiness, ICreditFacilityRepository facilities,
        IFacilityBookingRequestRepository requests)
    {
        _readiness = readiness;
        _facilities = facilities;
        _requests = requests;
    }

    public async Task<ApplicationResult<FacilityLifecycleDto>> Handle(GetFacilityLifecycleQuery request, CancellationToken ct = default)
    {
        var ready = await _readiness.Handle(new GetFacilityBookingReadinessQuery(request.Track, request.SourceId), ct);
        if (!ready.IsSuccess)
            return ApplicationResult<FacilityLifecycleDto>.Failure(ready.Error ?? "The case could not be read.");
        var r = ready.Data!;
        bool Passed(string code) => r.Conditions.FirstOrDefault(c => c.Code == code)?.Passed == true;

        var facility = await _facilities.GetBySourceAsync(request.Track, request.SourceId, r.Cycle, ct);
        var bookings = facility is null ? [] : await _requests.GetForFacilityAsync(facility.Id, ct);
        var booking = bookings.FirstOrDefault(b => b.IsOpen) ?? bookings.FirstOrDefault();

        var approval = Passed(ReadinessConditions.DecisionApproved) ? "Approved" : "Not approved";
        var offer = Passed(ReadinessConditions.OfferAccepted) ? "Accepted" : "Not accepted";
        var configuration = facility is null ? "Not recorded"
            : $"Limit {facility.Currency} {facility.FacilityLimit:N2} of {facility.ApprovedAmount:N2} approved";
        var bookingStatus = booking is not null ? FacilityBookingRequest.Describe(booking.Status) : facility?.Status.ToString() ?? "Not requested";
        var drawdown = facility is null ? "None"
            : facility.Drawdowns.Count == 0
                ? facility.DrawnPrincipal is { } d ? $"Drawn {facility.Currency} {d:N2} at booking" : "Undrawn"
                : $"{facility.Drawdowns.Count(x => x.Status == FacilityDrawdownStatus.Confirmed)} confirmed, {facility.Drawdowns.Count(x => x.IsOpen)} open; " +
                  $"drawn {facility.Currency} {(facility.DrawnPrincipal ?? 0m):N2}, undrawn {facility.UndrawnAmount:N2}";
        var repayment = facility?.Status switch
        {
            CreditFacilityStatus.Active => "Being repaid",
            CreditFacilityStatus.Settled => "Settled",
            CreditFacilityStatus.Overpaid => "Overpaid",
            _ => "Not serviceable",
        };

        var stage = booking?.Status switch
        {
            FacilityBookingRequestStatus.Rejected => "Booking Rejected",
            FacilityBookingRequestStatus.Cancelled when facility?.IsLive != true => "Booking Cancelled",
            FacilityBookingRequestStatus.Failed => "Booking Failed",
            FacilityBookingRequestStatus.PendingReconciliation => "Booking Pending Reconciliation",
            FacilityBookingRequestStatus.UnderInvestigation => "Booking Under Investigation",
            FacilityBookingRequestStatus.AwaitingApproval or FacilityBookingRequestStatus.Approved => "Booking Requested",
            FacilityBookingRequestStatus.Submitted => "Booking Pending",
            _ => null,
        } ?? facility?.Status switch
        {
            CreditFacilityStatus.Active or CreditFacilityStatus.Settled or CreditFacilityStatus.Overpaid => "Active",
            CreditFacilityStatus.Booked => "Booked",
            CreditFacilityStatus.BookingPending => "Booking Pending",
            CreditFacilityStatus.PendingReconciliation => "Booking Pending Reconciliation",
            CreditFacilityStatus.BookingFailed => "Booking Failed",
            CreditFacilityStatus.Cancelled => "Booking Cancelled",
            _ => null,
        } ?? (Passed(ReadinessConditions.ConditionsMet) && Passed(ReadinessConditions.OfferAccepted) ? "Conditions Satisfied"
            : Passed(ReadinessConditions.OfferAccepted) ? "Offer Accepted"
            : Passed(ReadinessConditions.DecisionApproved) ? "Offer Issued"
            : "Credit Approval");

        return ApplicationResult<FacilityLifecycleDto>.Success(new(request.Track, request.SourceId, stage, approval, offer, configuration,
            bookingStatus, drawdown, repayment, facility?.Id, booking?.Reference));
    }
}

/// <summary>The facility by its id: the CRMS's identity for the loan, its measures and its booking attempts (FR-003).</summary>
public record GetFacilityByIdQuery(Guid FacilityId) : IRequest<ApplicationResult<CreditFacilityDto>>;

public class GetFacilityByIdHandler : IRequestHandler<GetFacilityByIdQuery, ApplicationResult<CreditFacilityDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    public GetFacilityByIdHandler(ICreditFacilityRepository facilities) => _facilities = facilities;

    public async Task<ApplicationResult<CreditFacilityDto>> Handle(GetFacilityByIdQuery request, CancellationToken ct = default) =>
        await _facilities.GetByIdAsync(request.FacilityId, ct) is { } f
            ? ApplicationResult<CreditFacilityDto>.Success(CreditFacilityDto.From(f))
            : ApplicationResult<CreditFacilityDto>.Failure("Facility not found.");
}

/// <summary>One open or closed reconciliation difference on the facility.</summary>
public record FacilityReconciliationItemDto(Guid Id, string Type, string Severity, string Status, string Expected, string Actual, string Detail,
    string Owner, DateTime FirstSeenAt, DateTime LastSeenAt);

/// <summary>
/// The facility's booking and utilisation reconciliation (FR-008, FR-017): its separate measures and drawdowns, its
/// booking requests, and every reconciliation difference held against it, open ones first.
/// </summary>
public record FacilityReconciliationDto(FacilityDrawdownsView Measures, IReadOnlyList<FacilityBookingRequestDto> BookingRequests,
    IReadOnlyList<FacilityReconciliationItemDto> Differences, bool Reconciled);

public record GetFacilityReconciliationQuery(Guid FacilityId) : IRequest<ApplicationResult<FacilityReconciliationDto>>;

public class GetFacilityReconciliationHandler : IRequestHandler<GetFacilityReconciliationQuery, ApplicationResult<FacilityReconciliationDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFacilityBookingRequestRepository _requests;
    private readonly ILoanServicingRepository _servicing;

    public GetFacilityReconciliationHandler(ICreditFacilityRepository facilities, IFacilityBookingRequestRepository requests, ILoanServicingRepository servicing)
    {
        _facilities = facilities;
        _requests = requests;
        _servicing = servicing;
    }

    public async Task<ApplicationResult<FacilityReconciliationDto>> Handle(GetFacilityReconciliationQuery request, CancellationToken ct = default)
    {
        var f = await _facilities.GetByIdAsync(request.FacilityId, ct);
        if (f is null)
            return ApplicationResult<FacilityReconciliationDto>.Failure("Facility not found.");
        var requests = await _requests.GetForFacilityAsync(f.Id, ct);
        var differences = (await _servicing.GetExceptionsAsync(f.Id, ct))
            .OrderBy(x => x.Status == ServicingExceptionStatus.Open ? 0 : 1).ThenByDescending(x => x.LastSeenAt)
            .Select(x => new FacilityReconciliationItemDto(x.Id, x.ExceptionType.ToString(), x.Severity.ToString(), x.Status.ToString(), x.Expected,
                x.Actual, x.Detail, x.Owner, x.FirstSeenAt, x.LastSeenAt)).ToList();
        var reconciled = differences.All(d => d.Status != nameof(ServicingExceptionStatus.Open))
                         && f.Drawdowns.All(d => d.Status is not (FacilityDrawdownStatus.Submitted or FacilityDrawdownStatus.PendingReconciliation))
                         && f.Status is not (CreditFacilityStatus.PendingReconciliation or CreditFacilityStatus.BookingPending);
        return ApplicationResult<FacilityReconciliationDto>.Success(new(DrawdownSteps.View(f),
            requests.Select(r => FacilityBookingRequestDto.From(r)).ToList(), differences, reconciled));
    }
}
