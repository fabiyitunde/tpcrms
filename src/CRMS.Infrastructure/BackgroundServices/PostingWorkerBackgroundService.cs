using CRMS.Application.Posting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// The posting worker (CRMS-LR-013 §11): every few seconds it recovers a send a restart cut off, resolves in-flight
/// outcomes by reading core banking back, sends what is queued (only while the posting switches are on) and reconciles
/// what core banking confirmed. Both hosts run it; the per-loan posting lock and each instruction's concurrency token
/// mean a posting is worked by one of them at a time and never sent twice.
/// </summary>
public class PostingWorkerBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly PostingSettings _settings;
    private readonly ILogger<PostingWorkerBackgroundService> _logger;

    public PostingWorkerBackgroundService(IServiceScopeFactory scopeFactory, PostingSettings settings, ILogger<PostingWorkerBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(InitialDelay, stoppingToken); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromSeconds(Math.Max(5, _settings.WorkerIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var counts = await scope.ServiceProvider.GetRequiredService<FinancialPostingOrchestrator>().ProcessAsync(stoppingToken);
                if (counts.Sent + counts.Confirmed + counts.Unknown + counts.Rejected + counts.Blocked + counts.Reconciled + counts.Held > 0)
                    _logger.LogInformation("Posting worker: {Sent} sent, {Confirmed} confirmed, {Unknown} unknown, {Rejected} rejected, " +
                        "{Blocked} stopped, {Reconciled} reconciled, {Held} held", counts.Sent, counts.Confirmed, counts.Unknown, counts.Rejected,
                        counts.Blocked, counts.Reconciled, counts.Held);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Posting worker pass failed");
            }
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
