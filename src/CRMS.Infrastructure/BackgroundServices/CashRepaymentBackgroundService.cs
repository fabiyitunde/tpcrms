using CRMS.Application.Cash;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// The collection-account route's worker (CRMS-LR-010): every minute it hands receipts and suspense allocations whose
/// two-person (or four-stage) approval is complete to the posting orchestrator, sends back to suspense what was turned
/// down, raises approved chargeback reversals, and follows mixed-repayment cash components; every hour it runs the three-way
/// reconciliation. Everything it decides comes from stored state, so a restart picks up where it stopped. Idle while the
/// "Cash: collection-account route" switch is off.
/// </summary>
public class CashRepaymentBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CashRepaymentSettings _settings;
    private readonly ILogger<CashRepaymentBackgroundService> _logger;

    public CashRepaymentBackgroundService(IServiceScopeFactory scopeFactory, CashRepaymentSettings settings, ILogger<CashRepaymentBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(InitialDelay, stoppingToken); } catch (OperationCanceledException) { return; }
        var lastReconciled = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var sp = scope.ServiceProvider;
                if (await sp.GetRequiredService<IFinancialSwitches>().IsOnAsync(FinancialSwitchNames.CashCollectionAccountRoute, null, null, stoppingToken))
                {
                    var c = await sp.GetRequiredService<CollectionRouteService>().ProcessApprovalsAsync(stoppingToken);
                    if (c.Raised + c.ToSuspense + c.AllocationsRaised + c.AllocationsWithdrawn + c.ReversalsRaised > 0)
                        _logger.LogInformation("Cash route: {Raised} receipts and {Allocations} suspense allocations raised as postings, {Suspense} back to suspense, " +
                            "{Withdrawn} allocations withdrawn, {Reversals} reversals raised", c.Raised, c.AllocationsRaised, c.ToSuspense, c.AllocationsWithdrawn,
                            c.ReversalsRaised);
                    if (DateTime.UtcNow - lastReconciled >= TimeSpan.FromMinutes(Math.Max(5, _settings.ReconciliationIntervalMinutes)))
                    {
                        using var reconScope = _scopeFactory.CreateScope();
                        await reconScope.ServiceProvider.GetRequiredService<CashReconciliationService>()
                            .ReconcileAsync(null, null, null, "Cash reconciliation worker", stoppingToken);
                        lastReconciled = DateTime.UtcNow;
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Cash route pass failed");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(15, _settings.WorkerIntervalSeconds)), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
