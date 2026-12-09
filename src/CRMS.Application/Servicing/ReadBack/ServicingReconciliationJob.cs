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
    private readonly Posting.GlReconciliationService? _gl;
    private readonly Posting.FinancialPostingOrchestrator? _posting;
    private readonly Booking.FacilityDrawdownExecution? _drawdowns;
    private readonly Booking.ResolveFacilityBookingHandler? _bookings;
    private readonly Historical.CheckHistoricalFacilityAfterActivationHandler? _historical;
    private readonly IHistoricalOnboardingRepository? _historicalRepo;
    private readonly CRMS.Application.Integration.IBorrowerPartyLinker? _linker;

    public ServicingReconciliationJob(
        ILoanServicingRepository repo, ICreditFacilityRepository facilities, ILoanServicingSync sync, IFinancialSwitches switches,
        IUnitOfWork uow, ILogger<ServicingReconciliationJob> logger, Posting.GlReconciliationService? gl = null,
        Posting.FinancialPostingOrchestrator? posting = null, Booking.FacilityDrawdownExecution? drawdowns = null,
        Booking.ResolveFacilityBookingHandler? bookings = null, Historical.CheckHistoricalFacilityAfterActivationHandler? historical = null,
        IHistoricalOnboardingRepository? historicalRepo = null, CRMS.Application.Integration.IBorrowerPartyLinker? linker = null)
    {
        _historical = historical;
        _historicalRepo = historicalRepo;
        _linker = linker;
        _repo = repo;
        _facilities = facilities;
        _sync = sync;
        _switches = switches;
        _uow = uow;
        _logger = logger;
        _gl = gl;
        _posting = posting;
        _drawdowns = drawdowns;
        _bookings = bookings;
    }

    /// <returns>The run, or null when there was nothing to run (switch off everywhere) or a scheduled run
    /// for the same day was already claimed by another server.</returns>
    public async Task<ServicingReconciliationRun?> RunAsync(
        ServicingReconciliationTrigger trigger, DateOnly? scheduledFor, string? initiatedBy, CancellationToken ct = default)
    {
        // Bookings and drawdowns waiting on core banking (its own approval queue included) are settled first, under
        // their own switches (FacilityBookingReconciliation, FacilityPartialDrawdowns), whatever the servicing switches say.
        await SettleCoreBankingHoldsAsync(ct);
        await LinkBorrowersAsync(ct);

        var eligible = new List<Guid>();
        var skipped = 0;
        foreach (var id in await _repo.GetFacilityIdsToReconcileAsync(ct))
        {
            var facility = await _facilities.GetByIdAsync(id, ct);
            if (facility is null) continue;
            if (await _switches.IsOnAsync(FinancialSwitchNames.ServicingReadBackEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct)
                && await _switches.IsOnAsync(FinancialSwitchNames.ServicingReconciliationEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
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
                    if (facility is not null && !counts.Skipped && !counts.Unavailable)
                        await CheckPostingsAndGlAsync(facility, ct);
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
                if (await CheckHistoricalOpeningAsync(id, ct))
                    run = await _repo.GetRunAsync(runId, ct) ?? run;
            }
            await CheckBookedCasesHaveFacilitiesAsync(runId, ct);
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

    /// <summary>
    /// CRMS-LR-015 step 9: a historical facility activated with a certified opening balance is checked each night for a late
    /// arrival (a transaction dated on or before the cutover that reached core banking after the certified watermark) and a
    /// later reversal of a repayment in the certified opening. Each is held for a person; neither holds the loan. Runs only
    /// while HistoricalFacilityOnboardingEnabled is on (the check's own switch). True when it touched the database.
    /// </summary>
    private async Task<bool> CheckHistoricalOpeningAsync(Guid facilityId, CancellationToken ct)
    {
        if (_historical is null || _historicalRepo is null)
            return false;
        try
        {
            var facility = await _facilities.GetByIdAsync(facilityId, ct);
            if (facility is not { OpeningBalanceStatus: FacilityOpeningBalanceStatus.Certified, CbsLoanId: { } loanId })
                return false;
            if (await _historicalRepo.GetByCbsLoanIdAsync(loanId, ct) is not { Status: HistoricalOnboardingStatus.Activated } o)
                return false;
            var checkedAfter = await _historical.Handle(new Historical.CheckHistoricalFacilityAfterActivationCommand(o.Id, Guid.Empty, "Nightly reconciliation"), ct);
            if (!checkedAfter.IsSuccess)
                _logger.LogInformation("Servicing reconciliation: historical facility {Reference} not checked: {Error}", facility.FacilityReference, checkedAfter.Error);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Servicing reconciliation: historical check of facility {FacilityId} failed", facilityId);
            _uow.DiscardChanges();
            return true;
        }
    }

    /// <summary>
    /// CRMS-LR-003 (BI-06 follow-up): every facility with a booking pending in core banking or a drawdown sent and not
    /// settled is read back, and its core banking approval queue read: run there, it is counted; rejected or deleted
    /// there, the drawdown has failed (its share of the limit freed, with an audit row) or the booking is recorded as
    /// refused; still held, it stays waiting, with its age on the booking reconciliation dashboard. Sends nothing. One
    /// facility's failure never stops the others.
    /// </summary>
    /// <summary>
    /// The canonical borrower links (CRMS-LR-018), under CanonicalBorrowerLinks per programme and product. The linker reads the switch for
    /// each facility, so with it off nothing is read or written beyond the facility list. A failure is logged and never stops the run.
    /// </summary>
    private async Task LinkBorrowersAsync(CancellationToken ct)
    {
        if (_linker is null) return;
        try
        {
            await _linker.LinkAllAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Servicing reconciliation: linking borrowers failed; the run goes on.");
        }
    }

    public async Task<int> SettleCoreBankingHoldsAsync(CancellationToken ct = default)
    {
        if (_drawdowns is null && _bookings is null) return 0;
        var changed = 0;
        foreach (var id in await _facilities.GetIdsWaitingOnCoreBankingApprovalAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var facility = await _facilities.GetByIdAsync(id, ct);
                if (facility is null) continue;
                if (facility.Status == CreditFacilityStatus.BookingPending && _bookings is not null)
                {
                    var before = facility.Status;
                    var r = await _bookings.Handle(new Booking.ResolveFacilityBookingCommand(id, Guid.Empty, "Nightly reconciliation", OnlyWhenSettled: true), ct);
                    if (r.IsSuccess && r.Data!.FacilityStatus != before.ToString()) changed++;
                }
                else if (_drawdowns is not null)
                {
                    changed += await _drawdowns.SettleWaitingAsync(facility, ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Servicing reconciliation: facility {FacilityId}'s core banking holds could not be settled", id);
                _uow.DiscardChanges();
            }
        }
        return changed;
    }

    /// <summary>
    /// CRMS-LR-013: core banking's own disbursements and interest postings recorded as consumed postings (with
    /// PostingOrchestratorEnabled), and, with GlReconciliationEnabled, the GL journal of every transaction the CRMS
    /// mirrors for the loan compared with the transaction (missing, unbalanced, duplicated or a different amount is
    /// raised as an exception). This is the GL half of the nightly reconciliation the Wave A run left out. The CRMS
    /// never posts GL; it reads core banking's journal.
    /// </summary>
    private async Task CheckPostingsAndGlAsync(CreditFacility facility, CancellationToken ct)
    {
        if (_posting is not null)
            await _posting.ConsumeCoreBankingPostingsAsync(facility, ct);
        if (_gl is not null
            && await _switches.IsOnAsync(FinancialSwitchNames.GlReconciliationEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
        {
            var differences = await _gl.CheckMirroredAsync(facility, _gl.Now, ct);
            await _uow.SaveChangesAsync(ct);
            if (differences > 0)
                _logger.LogWarning("Servicing reconciliation: facility {Facility} has {Count} GL journal differences", facility.FacilityReference, differences);
        }
    }

    /// <summary>
    /// CRMS-LR-006 L6-RECDET: every RH-SHF case core banking holds a booked loan for must have a facility record.
    /// One with none is held as an exception against its case and cycle, never created here (the start-up
    /// back-fill or a person does that); once it has one, the exception clears itself.
    /// </summary>
    private async Task CheckBookedCasesHaveFacilitiesAsync(Guid runId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var missing = await _repo.GetBookedCasesWithoutFacilityAsync(ct);
        var open = await _repo.GetOpenExceptionsOfTypeAsync(ServicingExceptionType.FacilityMissing, ct);
        foreach (var (reference, loanId) in missing)
        {
            var detail = $"The case is recorded as booked in core banking{(loanId is { } id ? $" as loan {id}" : "")}, but the CRMS holds no facility for it.";
            var held = open.FirstOrDefault(x => x.SubjectKey == reference);
            if (held is not null)
                held.SeenAgain("a facility record", "none", detail, ServicingExceptionSeverity.High, runId, now);
            else
                await _repo.AddExceptionAsync(ServicingReconciliationException.Open(Guid.Empty, reference, ServicingExceptionType.FacilityMissing,
                    ServicingExceptionSeverity.High, "a facility record", "none", detail, runId, now, subjectKey: reference), ct);
        }
        foreach (var x in open.Where(x => missing.All(m => m.FacilityReference != x.SubjectKey)))
            x.Clear(runId, now);
        await _uow.SaveChangesAsync(ct);
    }
}

/// <summary>What asking for a manual run came to.</summary>
public enum ServicingRunLaunch
{
    /// <summary>The run was handed to the background; it shows on the page as Running once it starts.</summary>
    Started,
    /// <summary>A run is already in progress, here or on the other server; nothing was started.</summary>
    AlreadyRunning,
}

/// <summary>
/// Starts a manual reconciliation off the caller's thread, in its own scope (CRMS-LR-005, LR-010). A run
/// reads every booked loan from core banking one at a time and can take minutes, so it never runs inside
/// a Blazor circuit or a request. Refuses while another run is in progress.
/// </summary>
public interface IServicingReconciliationLauncher
{
    Task<ServicingRunLaunch> LaunchAsync(string initiatedBy, CancellationToken ct = default);

    /// <summary>True while a manual run started by this server has not finished.</summary>
    bool IsRunningHere { get; }
}

/// <summary>Admin: run a reconciliation now, outside the nightly schedule. Returns as soon as the run is
/// handed to the background.</summary>
public record RunServicingReconciliationCommand(string InitiatedBy) : IRequest<ApplicationResult<ServicingRunLaunch>>;

public class RunServicingReconciliationHandler : IRequestHandler<RunServicingReconciliationCommand, ApplicationResult<ServicingRunLaunch>>
{
    private readonly IServicingReconciliationLauncher _launcher;

    public RunServicingReconciliationHandler(IServicingReconciliationLauncher launcher) => _launcher = launcher;

    public async Task<ApplicationResult<ServicingRunLaunch>> Handle(RunServicingReconciliationCommand request, CancellationToken ct = default) =>
        ApplicationResult<ServicingRunLaunch>.Success(await _launcher.LaunchAsync(request.InitiatedBy, ct));
}
