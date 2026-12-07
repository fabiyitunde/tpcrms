using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing;

/// <summary>
/// The reconciliation run (CRMS-LR-005 SL-R09, LR-010 CS-RECON3): every facility core banking holds a
/// loan for is read back and compared, one at a time (one unit of work), and the run records what it
/// found. Only facilities with both ServicingReadBackEnabled and ServicingReconciliationEnabled on are
/// read, since reconciling reads core banking; with either off everywhere, nothing runs and no run is
/// recorded.
/// </summary>
public class ServicingReconciliationJob
{
    private readonly ILoanServicingRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingSync _sync;
    private readonly IFinancialSwitches _switches;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<ServicingReconciliationJob> _logger;

    public ServicingReconciliationJob(
        ILoanServicingRepository repo, ICreditFacilityRepository facilities, ILoanServicingSync sync, IFinancialSwitches switches,
        IUnitOfWork uow, ILogger<ServicingReconciliationJob> logger)
    {
        _repo = repo;
        _facilities = facilities;
        _sync = sync;
        _switches = switches;
        _uow = uow;
        _logger = logger;
    }

    /// <returns>The run, or null when there was nothing to run (switch off everywhere) or a scheduled run
    /// for the same day was already claimed by another server.</returns>
    public async Task<ServicingReconciliationRun?> RunAsync(
        ServicingReconciliationTrigger trigger, DateOnly? scheduledFor, string? initiatedBy, CancellationToken ct = default)
    {
        var eligible = new List<Guid>();
        var skipped = 0;
        foreach (var id in await _repo.GetFacilityIdsToReconcileAsync(ct))
        {
            var facility = await _facilities.GetByIdAsync(id, ct);
            if (facility is null) continue;
            if (await _switches.IsOnAsync(FinancialSwitchNames.ServicingReadBackEnabled, facility.Programme, facility.ProductCode, ct)
                && await _switches.IsOnAsync(FinancialSwitchNames.ServicingReconciliationEnabled, facility.Programme, facility.ProductCode, ct))
                eligible.Add(id);
            else
                skipped++;
        }
        if (eligible.Count == 0)
        {
            _logger.LogInformation("Servicing reconciliation: switched off for every facility ({Skipped}); nothing run.", skipped);
            return null;
        }

        var run = ServicingReconciliationRun.Start(trigger, scheduledFor, initiatedBy, DateTime.UtcNow);
        if (!await _repo.TryStartRunAsync(run, ct))
        {
            _logger.LogInformation("Servicing reconciliation for {Day} was already started elsewhere.", scheduledFor);
            return null;
        }
        var runId = run.Id;
        for (var i = 0; i < skipped; i++)
            run.Count(new ServicingFacilitySyncCounts(Skipped: true));

        try
        {
            foreach (var id in eligible)
            {
                ct.ThrowIfCancellationRequested();
                ServicingFacilitySyncCounts counts;
                try
                {
                    var facility = await _facilities.GetByIdAsync(id, ct);
                    counts = facility is null
                        ? new ServicingFacilitySyncCounts(Skipped: true)
                        : await _sync.SyncAsync(facility, new ServicingSyncContext(runId, run.CorrelationId, Reconcile: true), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One facility's failure (a lost unique-index race with a staff refresh, say) must not
                    // stop the night. Its changes are dropped; the next run reads it again.
                    _logger.LogError(ex, "Servicing reconciliation: facility {FacilityId} could not be read back", id);
                    _uow.DiscardChanges();
                    run = await _repo.GetRunAsync(runId, ct) ?? run;
                    counts = new ServicingFacilitySyncCounts(Unavailable: true);
                }
                run.Count(counts);
                await _uow.SaveChangesAsync(ct);
            }
            run.Finish(DateTime.UtcNow);
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Servicing reconciliation run {RunId} failed", runId);
            _uow.DiscardChanges();
            run = await _repo.GetRunAsync(runId, CancellationToken.None) ?? run;
            run.Fail(DateTime.UtcNow, ex.Message);
            await _uow.SaveChangesAsync(CancellationToken.None);
        }
        return run;
    }
}

/// <summary>Admin: run a reconciliation now, outside the nightly schedule.</summary>
public record RunServicingReconciliationCommand(string InitiatedBy) : IRequest<ApplicationResult<ServicingReconciliationRunDto?>>;

public class RunServicingReconciliationHandler : IRequestHandler<RunServicingReconciliationCommand, ApplicationResult<ServicingReconciliationRunDto?>>
{
    private readonly ServicingReconciliationJob _job;

    public RunServicingReconciliationHandler(ServicingReconciliationJob job) => _job = job;

    public async Task<ApplicationResult<ServicingReconciliationRunDto?>> Handle(RunServicingReconciliationCommand request, CancellationToken ct = default)
    {
        var run = await _job.RunAsync(ServicingReconciliationTrigger.Manual, null, request.InitiatedBy, ct);
        return ApplicationResult<ServicingReconciliationRunDto?>.Success(run is null ? null : ServicingReconciliationRunDto.From(run));
    }
}
