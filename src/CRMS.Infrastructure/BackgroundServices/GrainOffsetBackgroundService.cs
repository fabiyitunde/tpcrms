using CRMS.Application.Grain;
using CRMS.Application.Posting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// The grain offset worker (CRMS-LR-007): on the posting worker's interval it checks held offsets again (a debit window
/// that has passed, core banking readable again), follows their money approvals, raises an approved offset's posting
/// through the LR-013 orchestrator and follows it to core banking's reconciled repayment. Both hosts run it; each
/// allocation's concurrency token and the orchestrator's one-instruction-per-source rule mean an offset is raised once.
/// It does nothing while GrainRepaymentPostingEnabled is off.
/// </summary>
public class GrainOffsetBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly PostingSettings _settings;
    private readonly ILogger<GrainOffsetBackgroundService> _logger;

    public GrainOffsetBackgroundService(IServiceScopeFactory scopeFactory, PostingSettings settings, ILogger<GrainOffsetBackgroundService> logger)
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
                var c = await scope.ServiceProvider.GetRequiredService<GrainOffsetService>().ProcessAsync(stoppingToken);
                if (c.Reserved + c.Approved + c.PostingsRaised + c.Posted + c.Reconciled + c.Rejected + c.Unknown + c.Reversed + c.Alerts > 0)
                    _logger.LogInformation("Grain offset worker: {Reserved} reserved, {Approved} approved, {Raised} postings raised, {Posted} posted, " +
                        "{Reconciled} reconciled, {Rejected} rejected, {Unknown} unknown, {Reversed} reversed, {Alerts} alerts", c.Reserved, c.Approved,
                        c.PostingsRaised, c.Posted, c.Reconciled, c.Rejected, c.Unknown, c.Reversed, c.Alerts);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Grain offset worker pass failed");
            }
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
