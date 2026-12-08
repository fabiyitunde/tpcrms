using CRMS.Application.Portfolio;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// Portfolio reporting's worker (CRMS-LR-017 §17): every minute it makes the exports people asked for, and once a day, after the snapshot
/// hour (Lagos time), it takes the day's portfolio snapshot if none was taken. Everything it does is decided from stored state, so a
/// restart picks up where it stopped. Idle while "Portfolio financial reporting" is off.
/// </summary>
public class PortfolioReportingBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SnapshotCheckInterval = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PortfolioReportingBackgroundService> _logger;

    public PortfolioReportingBackgroundService(IServiceScopeFactory scopeFactory, ILogger<PortfolioReportingBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(InitialDelay, stoppingToken); } catch (OperationCanceledException) { return; }
        var lastSnapshotCheck = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using (var scope = _scopeFactory.CreateScope())
                {
                    var made = await scope.ServiceProvider.GetRequiredService<PortfolioExportService>().ProcessPendingAsync(10, stoppingToken);
                    if (made > 0)
                        _logger.LogInformation("Portfolio exports made: {Count}", made);
                }
                if (DateTime.UtcNow - lastSnapshotCheck >= SnapshotCheckInterval)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var taken = await scope.ServiceProvider.GetRequiredService<PortfolioSnapshotService>().EnsureDailyAsync(stoppingToken);
                    if (taken is not null)
                        _logger.LogInformation("Portfolio snapshot {Reference} taken: {Facilities} facilities, {Status}", taken.Reference, taken.Facilities,
                            taken.ReconciliationStatus);
                    lastSnapshotCheck = DateTime.UtcNow;
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Portfolio reporting pass failed");
            }
            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
