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
            // Returns as soon as the run is handed to the background; the run itself never runs in the circuit.
            var result = await scope.ServiceProvider.GetRequiredService<RunServicingReconciliationHandler>()
                .Handle(new RunServicingReconciliationCommand(user.FullName));
            return result.Data == ServicingRunLaunch.Started
                ? ApiResponse.Ok("Run started. It reads every booked loan one at a time; this page shows it as Running until it finishes.")
                : ApiResponse.Fail("A reconciliation run is already in progress. Wait for it to finish.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting servicing reconciliation");
            return ApiResponse.Fail("The reconciliation could not be started.");
        }
    }

    /// <summary>Whether a manual run started from this server is still going.</summary>
    public bool IsServicingReconciliationRunningHere() =>
        _sp.GetService<IServicingReconciliationLauncher>()?.IsRunningHere ?? false;

    public Task<ApiResponse> RequestServicingExceptionResolveAsync(Guid exceptionId, string note) =>
        RunControlAsync<RequestServicingExceptionResolveHandler>("proposing a reconciliation resolution", (handler, user) =>
            handler.Handle(new RequestServicingExceptionResolveCommand(exceptionId, note, user.Id, user.FullName)));

    public Task<ApiResponse> ConfirmServicingExceptionResolveAsync(Guid exceptionId, string? note) =>
        RunControlAsync<ConfirmServicingExceptionResolveHandler>("confirming a reconciliation resolution", (handler, user) =>
            handler.Handle(new ConfirmServicingExceptionResolveCommand(exceptionId, note, user.Id, user.FullName)));

    public Task<ApiResponse> RejectServicingExceptionResolveAsync(Guid exceptionId, string reason) =>
        RunControlAsync<RejectServicingExceptionResolveHandler>("rejecting a reconciliation resolution", (handler, user) =>
            handler.Handle(new RejectServicingExceptionResolveCommand(exceptionId, reason, user.Id, user.FullName)));

    /// <summary>How far behind the updates to the portal are (CRMS-LR-006 L6-PERF). Null on any error.</summary>
    public async Task<CRMS.Domain.Interfaces.ServicingOutboxHealth?> GetServicingOutboxHealthAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetServicingOutboxHealthHandler>()
                .Handle(new GetServicingOutboxHealthQuery());
            return result.Data;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the servicing outbox");
            return null;
        }
    }

    // ── Rebuilding a balance from the stored transactions (CRMS-LR-005 SL-API) ──────────────────────

    public async Task<ProjectionReplayDto?> GetProjectionReplayAsync(string facilityReference)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetProjectionReplayHandler>()
                .Handle(new GetProjectionReplayQuery(Guid.Empty, facilityReference));
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error replaying facility {Reference}", facilityReference);
            return null;
        }
    }

    public async Task<IReadOnlyList<ProjectionRebuildDto>> GetPendingProjectionRebuildsAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetPendingProjectionRebuildsHandler>()
                .Handle(new GetPendingProjectionRebuildsQuery());
            return result.Data ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading pending balance rebuilds");
            return [];
        }
    }

    public Task<ApiResponse> RequestProjectionRebuildAsync(Guid facilityId, string reason) =>
        RunRebuildAsync<RequestProjectionRebuildHandler>("asking for a balance rebuild", (handler, user) =>
            handler.Handle(new RequestProjectionRebuildCommand(facilityId, reason, user.Id, user.FullName)));

    public Task<ApiResponse> ConfirmProjectionRebuildAsync(Guid requestId, string? note) =>
        RunRebuildAsync<ConfirmProjectionRebuildHandler>("confirming a balance rebuild", (handler, user) =>
            handler.Handle(new ConfirmProjectionRebuildCommand(requestId, note, user.Id, user.FullName)));

    public Task<ApiResponse> RejectProjectionRebuildAsync(Guid requestId, string reason) =>
        RunRebuildAsync<RejectProjectionRebuildHandler>("rejecting a balance rebuild", (handler, user) =>
            handler.Handle(new RejectProjectionRebuildCommand(requestId, reason, user.Id, user.FullName)));

    private async Task<ApiResponse> RunRebuildAsync<THandler>(string what,
        Func<THandler, UserInfo, Task<CRMS.Application.Common.ApplicationResult<ProjectionRebuildDto>>> run) where THandler : notnull
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await run(scope.ServiceProvider.GetRequiredService<THandler>(), user);
            if (!result.IsSuccess)
                return ApiResponse.Fail(result.Error ?? "The change could not be saved.");
            return ApiResponse.Ok(result.Data!.Status switch
            {
                "NoChange" => "Rebuilt from the stored transactions: the balance is exactly as shown. Nothing changed.",
                "Requested" => "Rebuild asked for. A second person must confirm it before the new figures are used.",
                "Applied" => $"Rebuild confirmed: version {result.Data.AppliedProjectionVersion} of the balance is now in force.",
                _ => "Rebuild rejected. The balance stays as it was.",
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error {What}", what);
            return ApiResponse.Fail("The change could not be saved.");
        }
    }
}
