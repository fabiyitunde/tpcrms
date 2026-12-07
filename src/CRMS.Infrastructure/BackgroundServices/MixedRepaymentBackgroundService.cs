using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.BackgroundServices;

/// <summary>
/// The mixed-repayment coordination worker (CRMS-LR-011 Stage F to H): every few minutes, for each loan with an open
/// reservation, an excess case still open or an overpaid status, it consumes or releases reservations from what the
/// posting orchestrator found in core banking, checks what is still reserved against core banking's live balance, and moves
/// the excess cases on. Everything it decides comes from stored state and core banking, so a restart picks up where it
/// stopped (MIX-027). Each loan is skipped while MixedRepaymentEnabled is off for its programme.
/// </summary>
public class MixedRepaymentBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MixedRepaymentBackgroundService> _logger;

    public MixedRepaymentBackgroundService(IServiceScopeFactory scopeFactory, ILogger<MixedRepaymentBackgroundService> logger)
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
                IReadOnlyList<Guid> ids;
                using (var scope = _scopeFactory.CreateScope())
                    ids = await scope.ServiceProvider.GetRequiredService<IRepaymentReservationRepository>().GetFacilityIdsToCoordinateAsync(200, stoppingToken);
                foreach (var id in ids)
                {
                    // One scope per loan: one loan's failure or lost race never leaves another's changes half-saved.
                    using var scope = _scopeFactory.CreateScope();
                    var sp = scope.ServiceProvider;
                    try
                    {
                        var c = await sp.GetRequiredService<MixedRepaymentCoordinator>().CoordinateAsync(id, sp.GetRequiredService<ExcessValueService>(), stoppingToken);
                        if (c.Consumed + c.Released + c.Reversed + c.ExceptionsRaised + c.CasesMoved > 0)
                            _logger.LogInformation("Mixed repayment {Facility}: {Consumed} consumed, {Released} released, {Reversed} reversed, " +
                                "{Raised} differences raised, {Moved} excess cases moved", id, c.Consumed, c.Released, c.Reversed, c.ExceptionsRaised, c.CasesMoved);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "Mixed repayment coordination failed for facility {Facility}", id);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Mixed repayment coordination pass failed");
            }
            try { await Task.Delay(Interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
