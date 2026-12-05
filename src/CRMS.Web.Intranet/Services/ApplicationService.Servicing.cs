using CRMS.Application.Servicing;
using CRMS.Domain.Enums;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// The Repayments tab on the three case pages and Admin &gt; Servicing Reconciliation (CRMS-LR-005,
/// LR-010). Each call runs in its own scope: a refresh can lose a unique-index race with the nightly run
/// and throw its changes away, which must not touch the circuit's own context.
/// </summary>
public partial class ApplicationService
{
    /// <summary>Whether the case page shows a Repayments tab: ServicingReadBackEnabled for the case's
    /// programme. False on any error, so a fault hides the new tab rather than breaking the page.</summary>
    public async Task<bool> IsRepaymentsTabEnabledAsync(FacilityTrack track, Guid sourceId, string? sourceReference = null)
    {
        var view = await GetRepaymentsViewAsync(track, sourceId, sourceReference);
        return view?.Enabled == true;
    }

    public async Task<RepaymentsViewDto?> GetRepaymentsViewAsync(FacilityTrack track, Guid sourceId, string? sourceReference = null)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetRepaymentsViewHandler>()
                .Handle(new GetRepaymentsViewQuery(track, sourceId, sourceReference));
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the repayments of {Track} {SourceId}", track, sourceId);
            return null;
        }
    }

    /// <summary>Reads the case's loan back from core banking now. The handler re-fetches the facility first.</summary>
    public async Task<ApiResponse> RefreshRepaymentsFromCoreBankingAsync(FacilityTrack track, Guid sourceId, string? sourceReference = null)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<RefreshFacilityFromCoreBankingHandler>()
                .Handle(new RefreshFacilityFromCoreBankingCommand(track, sourceId, user.FullName, sourceReference));
            if (!result.IsSuccess)
                return ApiResponse.Fail(result.Error ?? "The loan could not be read back.");
            var c = result.Data!;
            return ApiResponse.Ok(c.Unavailable
                ? "Core banking could not be read. The balance is shown as not available."
                : $"Read from core banking: {c.EventsAdded} new transaction(s), {c.ReversalsAdded} reversal(s), {c.DebitFailuresAdded} failed debit(s)" +
                  (c.Clean ? "; the CRMS's record agrees." : "; there are differences to look at."));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refreshing {Track} {SourceId} from core banking", track, sourceId);
            return ApiResponse.Fail("The loan could not be read back.");
        }
    }

    public async Task<ServicingReconciliationOverviewDto?> GetServicingReconciliationOverviewAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetServicingReconciliationOverviewHandler>()
                .Handle(new GetServicingReconciliationOverviewQuery());
            return result.Data;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading servicing reconciliation runs");
            return null;
        }
    }

    public async Task<ApiResponse> RunServicingReconciliationNowAsync()
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<RunServicingReconciliationHandler>()
                .Handle(new RunServicingReconciliationCommand(user.FullName));
            return result.Data is null
                ? ApiResponse.Ok("Nothing to run: reconciliation is switched off for every booked loan.")
                : ApiResponse.Ok($"Run finished: {result.Data.FacilitiesRead} read, {result.Data.FacilitiesUnavailable} not readable, {result.Data.ExceptionsOpened} new exception(s).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running servicing reconciliation");
            return ApiResponse.Fail("The reconciliation could not be run.");
        }
    }
}
