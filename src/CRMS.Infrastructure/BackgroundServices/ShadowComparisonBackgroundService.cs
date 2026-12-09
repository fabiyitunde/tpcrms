using CRMS.Application.Certification;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// The shadow comparison (CRMS-LR-020 §11 phase 1), hourly: compares what the CRMS recorded it would have posted, while a
/// posting switch was in shadow, with what core banking holds. It only reads core banking. With no switch in shadow there
/// are no shadow records and a pass does nothing.
/// </summary>
public class ShadowComparisonBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ShadowComparisonBackgroundService> _logger;

    public ShadowComparisonBackgroundService(IServiceScopeFactory scopeFactory, ILogger<ShadowComparisonBackgroundService> logger)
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
                var c = await scope.ServiceProvider.GetRequiredService<ShadowComparisonService>().RunAsync(ct: stoppingToken);
                if (c.Compared > 0)
                    _logger.LogInformation("Shadow comparison: {Compared} compared, {Matched} matched, {Differs} differ, {Missing} not in core banking, {Pending} pending",
                        c.Compared, c.Matched, c.Differs, c.NotInCoreBanking, c.StillPending);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Shadow comparison pass failed");
            }
            try { await Task.Delay(Interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
