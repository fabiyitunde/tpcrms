using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class LoanServicingRepository : ILoanServicingRepository
{
    private static readonly CreditFacilityStatus[] Reconciled =
    [
        CreditFacilityStatus.Booked,
        CreditFacilityStatus.Active,
        CreditFacilityStatus.Overpaid,
        CreditFacilityStatus.BookingPending,
        CreditFacilityStatus.PendingReconciliation,
    ];

    private readonly CRMSDbContext _context;

    public LoanServicingRepository(CRMSDbContext context) => _context = context;

    public async Task<IReadOnlyList<Guid>> GetFacilityIdsToReconcileAsync(CancellationToken ct = default)
        => await _context.CreditFacilities
            .Where(f => f.CbsLoanId != null && Reconciled.Contains(f.Status))
            .OrderBy(f => f.CreatedAt)
            .Select(f => f.Id)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<LoanFinancialEvent>> GetEventsAsync(Guid facilityId, CancellationToken ct = default)
        => await _context.LoanFinancialEvents
            .Where(e => e.FacilityId == facilityId)
            .OrderBy(e => e.CbsTransactionId).ThenBy(e => e.Revision)
            .ToListAsync(ct);

    public async Task AddEventAsync(LoanFinancialEvent ev, CancellationToken ct = default)
        => await _context.LoanFinancialEvents.AddAsync(ev, ct);

    public Task<LoanBalanceProjection?> GetLatestProjectionAsync(Guid facilityId, CancellationToken ct = default)
        => _context.LoanBalanceProjections
            .Where(p => p.FacilityId == facilityId)
            .OrderByDescending(p => p.ProjectionVersion)
            .FirstOrDefaultAsync(ct);

    public Task<LoanBalanceProjection?> GetLatestAvailableProjectionAsync(Guid facilityId, CancellationToken ct = default)
        => _context.LoanBalanceProjections
            .Where(p => p.FacilityId == facilityId && p.ReconciliationStatus != ServicingReconciliationStatus.Unavailable)
            .OrderByDescending(p => p.ProjectionVersion)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<LoanBalanceProjection>> GetProjectionsAsync(Guid facilityId, CancellationToken ct = default)
        => await _context.LoanBalanceProjections
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId)
            .OrderBy(p => p.ProjectionVersion)
            .ToListAsync(ct);

    public async Task AddProjectionAsync(LoanBalanceProjection projection, CancellationToken ct = default)
        => await _context.LoanBalanceProjections.AddAsync(projection, ct);

    public Task<DateTime?> GetLastReconciledAtAsync(Guid facilityId, CancellationToken ct = default)
        => _context.LoanBalanceProjections
            .Where(p => p.FacilityId == facilityId && p.ReconciliationStatus == ServicingReconciliationStatus.Clean)
            .MaxAsync(p => (DateTime?)p.AsOf, ct);

    public async Task<IReadOnlyList<ServicingDebitFailure>> GetDebitFailuresAsync(Guid facilityId, CancellationToken ct = default)
        => await _context.ServicingDebitFailures
            .Where(f => f.FacilityId == facilityId)
            .OrderByDescending(f => f.ExecutionDate)
            .ToListAsync(ct);

    public async Task<bool> DebitFailureExistsAsync(string historyKey, CancellationToken ct = default)
        => await _context.ServicingDebitFailures.AnyAsync(f => f.HistoryKey == historyKey, ct)
           || _context.ServicingDebitFailures.Local.Any(f => f.HistoryKey == historyKey);

    public async Task AddDebitFailureAsync(ServicingDebitFailure failure, CancellationToken ct = default)
        => await _context.ServicingDebitFailures.AddAsync(failure, ct);

    public async Task<IReadOnlyList<ServicingReconciliationException>> GetExceptionsAsync(Guid facilityId, CancellationToken ct = default)
        => await _context.ServicingReconciliationExceptions
            .Where(x => x.FacilityId == facilityId)
            .OrderByDescending(x => x.LastSeenAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ServicingReconciliationException>> GetOpenExceptionsAsync(int take, CancellationToken ct = default)
        => await _context.ServicingReconciliationExceptions
            .AsNoTracking()
            .Where(x => x.Status == ServicingExceptionStatus.Open)
            .OrderByDescending(x => x.Severity).ThenByDescending(x => x.LastSeenAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task AddExceptionAsync(ServicingReconciliationException exception, CancellationToken ct = default)
        => await _context.ServicingReconciliationExceptions.AddAsync(exception, ct);

    // The steps are appended through the exception's collection without loading it: they are never
    // read back through it, and the history is read on its own below.
    public Task<ServicingReconciliationException?> GetExceptionForResolutionAsync(Guid exceptionId, CancellationToken ct = default)
        // The evidence is loaded: a resolution with money at stake is confirmed only with evidence kept (CRMS-LR-014).
        => _context.ServicingReconciliationExceptions.Include(x => x.Evidence).FirstOrDefaultAsync(x => x.Id == exceptionId, ct);

    public async Task<IReadOnlyList<ServicingExceptionResolutionStep>> GetResolutionStepsAsync(Guid exceptionId, CancellationToken ct = default)
        => await _context.ServicingExceptionResolutionSteps
            .AsNoTracking()
            .Where(s => s.ExceptionId == exceptionId)
            .OrderBy(s => s.OccurredAt)
            .ToListAsync(ct);

    public async Task<bool> TrySaveExceptionAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (FinancialSwitchRepository.IsConflict(ex))
        {
            FinancialSwitchRepository.DiscardPending<ServicingReconciliationException, ServicingExceptionResolutionStep>(_context);
            return false;
        }
    }

    public Task<ServicingReconciliationRun?> GetRunAsync(Guid runId, CancellationToken ct = default)
        => _context.ServicingReconciliationRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);

    public async Task<IReadOnlyList<ServicingReconciliationRun>> GetRecentRunsAsync(int take, CancellationToken ct = default)
        => await _context.ServicingReconciliationRuns
            .AsNoTracking()
            .OrderByDescending(r => r.StartedAt)
            .Take(take)
            .ToListAsync(ct);

    public Task<bool> IsRunInProgressAsync(DateTime since, CancellationToken ct = default)
        => _context.ServicingReconciliationRuns.AnyAsync(
            r => r.Status == ServicingReconciliationRunStatus.Running && r.StartedAt >= since, ct);

    public async Task<bool> TryStartRunAsync(ServicingReconciliationRun run, CancellationToken ct = default)
    {
        if (run.ScheduledFor is { } day && await _context.ServicingReconciliationRuns.AnyAsync(r => r.ScheduledFor == day, ct))
            return false;
        // A manual run never starts beside another run, scheduled or manual, on any server. Two clicks
        // on two servers in the same instant can still both pass this check; the in-process guard in
        // front of it stops the common case (a double click, two people on one server).
        if (run.Trigger == ServicingReconciliationTrigger.Manual
            && await IsRunInProgressAsync(run.StartedAt - ServicingReconciliationRun.StaleAfter, ct))
            return false;
        await _context.ServicingReconciliationRuns.AddAsync(run, ct);
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Another server claimed the same night between the check and the insert.
            _context.Entry(run).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<bool> PortalEventExistsAsync(string dedupKey, CancellationToken ct = default)
        => _context.ServicingPortalEvents.Local.Any(e => e.DedupKey == dedupKey)
           || await _context.ServicingPortalEvents.AnyAsync(e => e.DedupKey == dedupKey, ct);

    public async Task<int> GetLatestPortalFamilyVersionAsync(Guid facilityId, ServicingPortalEventFamily family, CancellationToken ct = default)
    {
        var saved = await _context.ServicingPortalEvents
            .Where(e => e.FacilityId == facilityId && e.Family == family)
            .MaxAsync(e => (int?)e.FamilyVersion, ct) ?? 0;
        // Events raised earlier in the same read are not saved yet.
        var pending = _context.ServicingPortalEvents.Local
            .Where(e => e.FacilityId == facilityId && e.Family == family)
            .Select(e => e.FamilyVersion)
            .DefaultIfEmpty(0)
            .Max();
        return Math.Max(saved, pending);
    }

    public async Task<IReadOnlyList<ServicingPortalEvent>> GetPortalEventsAsync(Guid facilityId, CancellationToken ct = default)
        => await _context.ServicingPortalEvents
            .AsNoTracking()
            .Where(e => e.FacilityId == facilityId)
            .OrderBy(e => e.OccurredAt)
            .ToListAsync(ct);

    public Task<ServicingPortalEvent?> GetPortalEventAsync(Guid id, CancellationToken ct = default)
        => _context.ServicingPortalEvents.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task AddPortalEventAsync(ServicingPortalEvent ev, CancellationToken ct = default)
        => await _context.ServicingPortalEvents.AddAsync(ev, ct);

    public async Task<IReadOnlyList<(string FacilityReference, long? CbsLoanId)>> GetBookedCasesWithoutFacilityAsync(CancellationToken ct = default)
    {
        var rows = await (from d in _context.RhshfDisbursements.AsNoTracking()
                          join p in _context.RhshfCreditProfiles.AsNoTracking() on d.RhshfCreditProfileId equals p.Id
                          where d.Status == RhshfDisbursementStatus.Booked
                                && !_context.CreditFacilities.Any(f => f.Track == FacilityTrack.Rhshf && f.SourceId == d.RhshfCreditProfileId && f.Cycle == d.CycleNumber)
                          select new { p.Reference, d.CycleNumber, d.FineractLoanId })
            .ToListAsync(ct);
        return rows.Select(r => (Application.Servicing.FacilityOrigins.RhshfReference(r.Reference, r.CycleNumber), r.FineractLoanId))
            .Distinct().ToList();
    }

    public async Task<IReadOnlyList<ServicingReconciliationException>> GetOpenExceptionsOfTypeAsync(ServicingExceptionType type, CancellationToken ct = default)
        => await _context.ServicingReconciliationExceptions
            .Where(x => x.ExceptionType == type && x.Status == ServicingExceptionStatus.Open)
            .ToListAsync(ct);

    public async Task<ServicingOutboxHealth> GetOutboxHealthAsync(CancellationToken ct = default)
    {
        var servicing = _context.RhshfCallbackAttempts.AsNoTracking()
            .Where(a => a.ServicingPortalEventId != null || a.EventType == RhshfCallbackEventType.FacilityBooked);
        var waiting = servicing.Where(a => !a.Succeeded && a.NextRetryAt != null);
        var count = await waiting.CountAsync(ct);
        var oldest = await waiting.MinAsync(a => (DateTime?)a.EventOccurredAt, ct);
        // Given up: the last attempt failed and nothing is scheduled, with no success for the same event.
        var givenUp = await servicing
            .Where(a => !a.Succeeded && a.NextRetryAt == null && a.SentAt != null)
            .Select(a => a.EventId).Distinct()
            .Where(id => !servicing.Any(b => b.EventId == id && (b.Succeeded || b.NextRetryAt != null)))
            .CountAsync(ct);
        var last = await servicing.Where(a => a.Succeeded).MaxAsync(a => a.SentAt, ct);
        return new ServicingOutboxHealth(count, oldest, givenUp, last);
    }

    public async Task AddRebuildAsync(ProjectionRebuildRequest request, CancellationToken ct = default)
        => await _context.ServicingProjectionRebuilds.AddAsync(request, ct);

    public Task<ProjectionRebuildRequest?> GetRebuildAsync(Guid id, CancellationToken ct = default)
        => _context.ServicingProjectionRebuilds.FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<IReadOnlyList<ProjectionRebuildRequest>> GetRebuildsAsync(Guid facilityId, CancellationToken ct = default)
        => await _context.ServicingProjectionRebuilds.AsNoTracking()
            .Where(r => r.FacilityId == facilityId)
            .OrderByDescending(r => r.RequestedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ProjectionRebuildRequest>> GetPendingRebuildsAsync(int take, CancellationToken ct = default)
        => await _context.ServicingProjectionRebuilds.AsNoTracking()
            .Where(r => r.Status == ProjectionRebuildStatus.Requested)
            .OrderBy(r => r.RequestedAt)
            .Take(take)
            .ToListAsync(ct);
}
