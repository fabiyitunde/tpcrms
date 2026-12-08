using CRMS.Application.Corrections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// The correction worker (CRMS-LR-014 §6 Stage D to H): every few minutes it moves each live correction on from what the approval
/// engine and the posting orchestrator now hold: an approval decided, a cancellation carried out, a reversal raised once and
/// followed through core banking's answer to reconciliation. Everything it decides comes from stored state and core banking, so a
/// restart picks up where it stopped and nothing is raised twice (REV-023). Inert while FinancialReversalEnabled is off: an
/// approved correction then waits on hold.
/// </summary>
public class CorrectionWorkerBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(3);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CorrectionWorkerBackgroundService> _logger;

    public CorrectionWorkerBackgroundService(IServiceScopeFactory scopeFactory, ILogger<CorrectionWorkerBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(InitialDelay, stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var c = await scope.ServiceProvider.GetRequiredService<FinancialCorrectionService>().ProcessAsync(stoppingToken);
                if (c.Approved + c.Refused + c.Cancelled + c.Raised + c.Confirmed + c.Completed + c.Failed + c.Held > 0)
                    _logger.LogInformation("Corrections: {Approved} approved, {Refused} refused, {Cancelled} cancelled, {Raised} raised, {Confirmed} confirmed, " +
                        "{Completed} completed, {Failed} failed, {Held} held", c.Approved, c.Refused, c.Cancelled, c.Raised, c.Confirmed, c.Completed, c.Failed, c.Held);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Correction worker pass failed");
            }
            try { await Task.Delay(Interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
