using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Enums;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Admin &gt; Booking Reconciliation (CRMS-LR-003 FR-017): the ten booking views, settling an unclear booking by
/// reading it back, and putting one under investigation. Each call runs in its own scope, so a refused save never
/// touches the circuit's own context.
/// </summary>
public partial class ApplicationService
{
    public async Task<BookingReconciliationDashboard?> GetBookingReconciliationDashboardAsync(int take = 100)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<GetBookingReconciliationDashboardHandler>()
                .Handle(new GetBookingReconciliationDashboardQuery(take));
            return r.IsSuccess ? r.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the booking reconciliation dashboard");
            return null;
        }
    }

    /// <summary>Reads the facility's loan back from core banking by its reference. Never books.</summary>
    public async Task<ApiResponse> ResolveFacilityBookingAsync(Guid facilityId)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<ResolveFacilityBookingHandler>()
                .Handle(new ResolveFacilityBookingCommand(facilityId, user.Id, user.FullName));
            return r.IsSuccess
                ? ApiResponse.Ok(r.Data!.NextAction is { } next ? $"{r.Data.Detail} {next}" : r.Data.Detail)
                : ApiResponse.Fail(r.Error ?? "The loan could not be read back.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading back the booking of facility {FacilityId}", facilityId);
            return ApiResponse.Fail("The loan could not be read back. Try again later; do not book again.");
        }
    }

    /// <summary>Puts an unclear booking under investigation, owned by the signed-in officer.</summary>
    public async Task<ApiResponse> InvestigateFacilityBookingAsync(Guid bookingRequestId, string reason)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<InvestigateFacilityBookingHandler>()
                .Handle(new InvestigateFacilityBookingCommand(bookingRequestId, user.Id, user.FullName, reason, user.Id, user.FullName));
            return r.IsSuccess ? ApiResponse.Ok($"You own {r.Data!.Reference} now.") : ApiResponse.Fail(r.Error ?? "It could not be put under investigation.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error putting booking request {RequestId} under investigation", bookingRequestId);
            return ApiResponse.Fail("It could not be put under investigation.");
        }
    }
}

public partial class ApplicationService
{
    /// <summary>Raises a booking request for the case as the signed-in officer (CRMS-LR-003 FR-005). The server checks
    /// the officer's role, the case's readiness and the switches; GM Finance then decides it on My Approvals.</summary>
    public async Task<ApiResponse> RaiseFacilityBookingRequestAsync(FacilityTrack track, Guid sourceId)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<RaiseFacilityBookingRequestHandler>()
                .Handle(new RaiseFacilityBookingRequestCommand(track, sourceId, user.Id, user.FullName,
                    IdempotencyKey: $"BOOK-{track}-{sourceId:N}-{user.Id:N}-{DateTime.UtcNow:yyyyMMddHHmm}"));
            return r.IsSuccess
                ? ApiResponse.Ok($"Booking request {r.Data!.Reference} raised; it now waits for GM Finance on My Approvals.")
                : ApiResponse.Fail(r.Error ?? "The booking request could not be raised.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error raising a booking request for {Track} {SourceId}", track, sourceId);
            return ApiResponse.Fail("The booking request could not be raised.");
        }
    }
}
