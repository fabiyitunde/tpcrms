using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// Runs the servicing reconciliation once a night (CRMS-LR-005, LR-010), by default at 02:00 Lagos time,
/// after core banking's own standing-instruction debit. Both hosts run this service; the run row's unique
/// day means only the first to start does the night's work. A host that was down at the hour catches
/// up when it starts, for that day only.
/// <para>
/// Nothing happens unless both ServicingReadBackEnabled and ServicingReconciliationEnabled are on, since
/// the run reads core banking: the job checks both switches for each facility, and with either off
/// everywhere it records no run.
/// </para>
/// </summary>
public class ServicingReconciliationBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(3);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ServicingReadBackSettings _settings;
    private readonly ILogger<ServicingReconciliationBackgroundService> _logger;

    public ServicingReconciliationBackgroundService(
        IServiceScopeFactory scopeFactory, ServicingReadBackSettings settings, ILogger<ServicingReconciliationBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(InitialDelay, stoppingToken); } catch (OperationCanceledException) { return; }

        var zone = _settings.ResolveTimeZone();
        var at = _settings.ReconciliationTime;
        while (!stoppingToken.IsCancellationRequested)
        {
            var (lastDue, next) = Schedule(DateTime.UtcNow, zone, at);
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var job = scope.ServiceProvider.GetRequiredService<ServicingReconciliationJob>();
                var run = await job.RunAsync(ServicingReconciliationTrigger.Scheduled, lastDue, "Nightly schedule", stoppingToken);
                if (run is not null)
                    _logger.LogInformation(
                        "Servicing reconciliation {Day}: {Read} read, {Unavailable} unavailable, {Mismatched} with differences, {Opened} exceptions opened",
                        lastDue, run.FacilitiesRead, run.FacilitiesUnavailable, run.FacilitiesMismatched, run.ExceptionsOpened);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Servicing reconciliation for {Day} failed", lastDue);
            }

            var wait = next - DateTime.UtcNow;
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            try { await Task.Delay(wait, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>The bank day of the most recent run time already passed, and the UTC instant of the next one.</summary>
    public static (DateOnly LastDue, DateTime NextUtc) Schedule(DateTime nowUtc, TimeZoneInfo zone, TimeOnly at)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone);
        var today = DateOnly.FromDateTime(local);
        var todayRun = today.ToDateTime(at);
        var lastDue = local >= todayRun ? today : today.AddDays(-1);
        var nextLocal = local >= todayRun ? todayRun.AddDays(1) : todayRun;
        var nextUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(nextLocal, DateTimeKind.Unspecified), zone);
        return (lastDue, nextUtc);
    }
}
