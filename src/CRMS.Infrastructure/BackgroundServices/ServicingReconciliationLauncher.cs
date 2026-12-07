using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// Runs a manual reconciliation in the background, in a scope of its own, so the admin's page returns
/// at once and the run never shares the page's database context (CRMS-LR-005, LR-010). One at a time:
/// a run already going on this server is refused here, and one going on the other server (or the
/// nightly run) is refused by the database check before anything starts. The job checks again when it
/// claims its run row.
/// </summary>
public sealed class ServicingReconciliationLauncher : IServicingReconciliationLauncher
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ServicingReconciliationLauncher> _logger;
    private readonly CancellationToken _stopping;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ServicingReconciliationLauncher(
        IServiceScopeFactory scopeFactory, ILogger<ServicingReconciliationLauncher> logger, IHostApplicationLifetime? lifetime = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _stopping = lifetime?.ApplicationStopping ?? CancellationToken.None;
    }

    /// <summary>The run in progress, for tests to wait on.</summary>
    public Task? Current { get; private set; }

    public bool IsRunningHere => _gate.CurrentCount == 0;

    public async Task<ServicingRunLaunch> LaunchAsync(string initiatedBy, CancellationToken ct = default)
    {
        if (!_gate.Wait(0))
            return ServicingRunLaunch.AlreadyRunning;

        try
        {
            using (var scope = _scopeFactory.CreateScope())
            {
                var repo = scope.ServiceProvider.GetRequiredService<ILoanServicingRepository>();
                if (await repo.IsRunInProgressAsync(DateTime.UtcNow - ServicingReconciliationRun.StaleAfter, ct))
                {
                    _gate.Release();
                    return ServicingRunLaunch.AlreadyRunning;
                }
            }
        }
        catch
        {
            _gate.Release();
            throw;
        }

        Current = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var job = scope.ServiceProvider.GetRequiredService<ServicingReconciliationJob>();
                var run = await job.RunAsync(ServicingReconciliationTrigger.Manual, null, initiatedBy, _stopping);
                if (run is null)
                    _logger.LogInformation("Manual servicing reconciliation by {User}: nothing run (switched off, or another run started first).", initiatedBy);
                else
                    _logger.LogInformation("Manual servicing reconciliation by {User}: {Read} read, {Unavailable} not readable, {Opened} exceptions opened.",
                        initiatedBy, run.FacilitiesRead, run.FacilitiesUnavailable, run.ExceptionsOpened);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Manual servicing reconciliation by {User} failed", initiatedBy);
            }
            finally
            {
                _gate.Release();
            }
        }, CancellationToken.None);
        return ServicingRunLaunch.Started;
    }
}
