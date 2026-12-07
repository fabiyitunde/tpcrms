using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

// ── DTOs: the Repayments tab and Admin > Servicing Reconciliation ─────────────────────────────────

public record LoanBalanceProjectionDto(
    int ProjectionVersion,
    DateTime AsOf,
    DateTime FirstTakenAt,
    ServicingReconciliationStatus ReconciliationStatus,
    int OpenExceptionCount,
    string? UnavailableReason,
    long? LastCbsTransactionId,
    string Currency,
    string? CbsStatus,
    decimal? ApprovedPrincipal,
    decimal? DrawnPrincipal,
    decimal? OutstandingPrincipal,
    decimal? OutstandingInterest,
    decimal? OutstandingFees,
    decimal? OutstandingPenalties,
    decimal? TotalOutstanding,
    decimal? DueNow,
    decimal? Overdue,
    int? DaysInArrears,
    bool? InArrears,
    decimal? OverpaidCredit,
    decimal? ConfirmedRepaymentsTotal,
    DateOnly? NextDueDate,
    decimal? NextDueAmount,
    DateOnly? MaturityDate,
    string? ScheduleHash)
{
    public bool IsAvailable => ReconciliationStatus != ServicingReconciliationStatus.Unavailable;

    public static LoanBalanceProjectionDto From(LoanBalanceProjection p) => new(
        p.ProjectionVersion, p.AsOf, p.CreatedAt, p.ReconciliationStatus, p.OpenExceptionCount, p.UnavailableReason,
        p.LastCbsTransactionId, p.Currency, p.CbsStatus, p.ApprovedPrincipal, p.DrawnPrincipal, p.OutstandingPrincipal,
        p.OutstandingInterest, p.OutstandingFees, p.OutstandingPenalties, p.TotalOutstanding, p.DueNow, p.Overdue,
        p.DaysInArrears, p.InArrears, p.OverpaidCredit, p.ConfirmedRepaymentsTotal, p.NextDueDate, p.NextDueAmount,
        p.MaturityDate, p.ScheduleHash);
}

public record LoanFinancialEventDto(
    Guid Id,
    long CbsTransactionId,
    int Revision,
    LoanFinancialEventType EventType,
    string? CbsTypeCode,
    decimal Amount,
    decimal Principal,
    decimal Interest,
    decimal Fees,
    decimal Penalties,
    decimal Overpayment,
    decimal? OutstandingAfter,
    DateOnly ValueDate,
    DateOnly? PostingDate,
    string? ExternalId,
    string? PaymentType,
    RepaymentChannel Channel,
    bool IsReversed,
    Guid? RelatesToEventId,
    FinancialConfirmationStatus ConfirmationStatus,
    DateTime FirstSeenAt)
{
    public static LoanFinancialEventDto From(LoanFinancialEvent e) => new(
        e.Id, e.CbsTransactionId, e.Revision, e.EventType, e.CbsTypeCode, e.Amount, e.PrincipalPortion, e.InterestPortion,
        e.FeePortion, e.PenaltyPortion, e.OverpaymentPortion, e.OutstandingAfter, e.ValueDate, e.PostingDate, e.ExternalId,
        e.PaymentType, e.Channel, e.IsReversed, e.RelatesToEventId, e.ConfirmationStatus, e.FirstSeenAt);
}

public record ServicingDebitFailureDto(DateOnly ExecutionDate, decimal AmountDue, string? Reason, string? FromAccountNumberMasked, DateTime FirstSeenAt)
{
    public static ServicingDebitFailureDto From(ServicingDebitFailure f) => new(f.ExecutionDate, f.AmountDue, f.Reason, f.FromAccountNumberMasked, f.FirstSeenAt);
}

public record ServicingExceptionDto(
    Guid Id,
    Guid FacilityId,
    string FacilityReference,
    ServicingExceptionType ExceptionType,
    ServicingExceptionSeverity Severity,
    ServicingExceptionStatus Status,
    string Expected,
    string Actual,
    string Detail,
    string Owner,
    DateTime FirstSeenAt,
    DateTime LastSeenAt,
    int Occurrences,
    DateTime? ClearedAt,
    bool HasPendingResolution = false,
    Guid? ResolutionRequestedByUserId = null,
    string? ResolutionRequestedBy = null,
    DateTime? ResolutionRequestedAt = null,
    string? ResolutionNote = null)
{
    public static ServicingExceptionDto From(ServicingReconciliationException x) => new(
        x.Id, x.FacilityId, x.FacilityReference, x.ExceptionType, x.Severity, x.Status, x.Expected, x.Actual, x.Detail, x.Owner,
        x.FirstSeenAt, x.LastSeenAt, x.Occurrences, x.ClearedAt, x.HasPendingResolution, x.ResolutionRequestedByUserId,
        x.ResolutionRequestedBy, x.ResolutionRequestedAt, x.ResolutionNote);
}

public record ServicingReconciliationRunDto(
    Guid Id,
    ServicingReconciliationTrigger Trigger,
    DateOnly? ScheduledFor,
    string? InitiatedBy,
    ServicingReconciliationRunStatus Status,
    DateTime StartedAt,
    DateTime? FinishedAt,
    int FacilitiesConsidered,
    int FacilitiesRead,
    int FacilitiesUnavailable,
    int FacilitiesSkipped,
    int FacilitiesClean,
    int FacilitiesMismatched,
    int EventsAdded,
    int ReversalsAdded,
    int AdjustmentsAdded,
    int DebitFailuresAdded,
    int ExceptionsOpened,
    int ExceptionsCleared,
    string? Error)
{
    public static ServicingReconciliationRunDto From(ServicingReconciliationRun r) => new(
        r.Id, r.Trigger, r.ScheduledFor, r.InitiatedBy, r.Status, r.StartedAt, r.FinishedAt, r.FacilitiesConsidered, r.FacilitiesRead,
        r.FacilitiesUnavailable, r.FacilitiesSkipped, r.FacilitiesClean, r.FacilitiesMismatched, r.EventsAdded, r.ReversalsAdded,
        r.AdjustmentsAdded, r.DebitFailuresAdded, r.ExceptionsOpened, r.ExceptionsCleared, r.Error);
}

/// <summary>Everything the Repayments tab shows for one case.</summary>
public record RepaymentsViewDto(
    bool Enabled,
    bool ReconciliationEnabled,
    int FreshnessHours,
    CreditFacilityDto? Facility,
    LoanBalanceProjectionDto? Latest,
    LoanBalanceProjectionDto? LatestAvailable,
    bool IsStale,
    IReadOnlyList<ServicingScheduleRow> Schedule,
    IReadOnlyList<LoanFinancialEventDto> Transactions,
    IReadOnlyList<ServicingDebitFailureDto> DebitFailures,
    IReadOnlyList<ServicingExceptionDto> Exceptions);

public record ServicingReconciliationOverviewDto(
    bool ReconciliationSwitchOn,
    IReadOnlyList<ServicingReconciliationRunDto> Runs,
    IReadOnlyList<ServicingExceptionDto> OpenExceptions);

// ── Queries and commands ─────────────────────────────────────────────────────────────────────────

/// <summary>
/// The Repayments tab for a case (CRMS-LR-005, LR-010): the facility, core banking's latest balance with
/// its as-of time and reconciliation status, the schedule, every mirrored transaction with its split and
/// channel, the nightly-debit failures and the exceptions. Reads the CRMS's mirror only; the refresh
/// command is what reads core banking. Enabled is false while ServicingReadBackEnabled is off for the
/// case's programme, and then nothing else is filled in.
/// </summary>
/// <param name="SourceReference">Used instead of <paramref name="SourceId"/> when that is empty: the RH-SHF
/// case page knows its case by reference.</param>
public record GetRepaymentsViewQuery(FacilityTrack Track, Guid SourceId, string? SourceReference = null) : IRequest<ApplicationResult<RepaymentsViewDto>>;

public class GetRepaymentsViewHandler : IRequestHandler<GetRepaymentsViewQuery, ApplicationResult<RepaymentsViewDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _repo;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy? _policy;

    public GetRepaymentsViewHandler(ICreditFacilityRepository facilities, ILoanServicingRepository repo, IFinancialSwitches switches,
        IServicingPolicy? policy = null)
    {
        _facilities = facilities;
        _repo = repo;
        _switches = switches;
        _policy = policy;
    }

    public async Task<ApplicationResult<RepaymentsViewDto>> Handle(GetRepaymentsViewQuery request, CancellationToken ct = default)
    {
        var facility = await LatestFacilityAsync(_facilities, request.Track, request.SourceId, request.SourceReference, ct);
        var hours = await FreshnessHoursAsync(_policy, ct);
        var enabled = await _switches.IsOnAsync(FinancialSwitchNames.ServicingReadBackEnabled, SwitchProgrammes.Of(facility), facility?.ProductCode, ct);
        if (!enabled)
            return ApplicationResult<RepaymentsViewDto>.Success(new RepaymentsViewDto(false, false, hours, null, null, null, false, [], [], [], []));

        var reconcile = await _switches.IsOnAsync(FinancialSwitchNames.ServicingReconciliationEnabled, SwitchProgrammes.Of(facility), facility?.ProductCode, ct);
        if (facility is null)
            return ApplicationResult<RepaymentsViewDto>.Success(new RepaymentsViewDto(true, reconcile, hours, null, null, null, false, [], [], [], []));

        // Sequential on purpose: one DbContext.
        var latest = await _repo.GetLatestProjectionAsync(facility.Id, ct);
        var available = latest is { IsAvailable: true } ? latest : await _repo.GetLatestAvailableProjectionAsync(facility.Id, ct);
        var events = await _repo.GetEventsAsync(facility.Id, ct);
        var failures = await _repo.GetDebitFailuresAsync(facility.Id, ct);
        var exceptions = await _repo.GetExceptionsAsync(facility.Id, ct);

        return ApplicationResult<RepaymentsViewDto>.Success(new RepaymentsViewDto(
            Enabled: true,
            ReconciliationEnabled: reconcile,
            FreshnessHours: hours,
            Facility: CreditFacilityDto.From(facility),
            Latest: latest is null ? null : LoanBalanceProjectionDto.From(latest),
            LatestAvailable: available is null ? null : LoanBalanceProjectionDto.From(available),
            IsStale: latest is not null && IsStale(latest.AsOf, hours, DateTime.UtcNow),
            Schedule: BalanceProjectionBuilder.ReadSchedule(available?.ScheduleJson),
            Transactions: events.OrderByDescending(e => e.ValueDate).ThenByDescending(e => e.CbsTransactionId).ThenBy(e => e.Revision)
                .Select(LoanFinancialEventDto.From).ToList(),
            DebitFailures: failures.Select(ServicingDebitFailureDto.From).ToList(),
            Exceptions: exceptions.Select(ServicingExceptionDto.From).ToList()));
    }

    /// <summary>The case's latest facility, by id or, failing that, by reference.</summary>
    public static async Task<CreditFacility?> LatestFacilityAsync(
        ICreditFacilityRepository facilities, FacilityTrack track, Guid sourceId, string? sourceReference, CancellationToken ct) =>
        sourceId != Guid.Empty
            ? (await facilities.GetAllBySourceAsync(track, sourceId, ct)).FirstOrDefault()
            : string.IsNullOrWhiteSpace(sourceReference)
                ? null
                : (await facilities.GetAllBySourceReferenceAsync(track, sourceReference.Trim(), ct)).FirstOrDefault();

    public static bool IsStale(DateTime asOf, int hours, DateTime now) => now - asOf > TimeSpan.FromHours(hours);

    public static async Task<int> FreshnessHoursAsync(IServicingPolicy? policy, CancellationToken ct)
    {
        if (policy is null) return 24;
        try
        {
            var hours = await policy.GetAsync<int>(ServicingPolicyKeys.BalanceFreshnessHours, ct);
            return hours > 0 ? hours : 24;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return 24;
        }
    }
}

/// <summary>
/// "Refresh from core banking" on the Repayments tab: reads the case's loan back now, the same read the
/// nightly reconciliation makes. Records exceptions only while ServicingReconciliationEnabled is on.
/// Refused while ServicingReadBackEnabled is off.
/// </summary>
public record RefreshFacilityFromCoreBankingCommand(FacilityTrack Track, Guid SourceId, string RequestedBy, string? SourceReference = null)
    : IRequest<ApplicationResult<ServicingFacilitySyncCounts>>;

public class RefreshFacilityFromCoreBankingHandler : IRequestHandler<RefreshFacilityFromCoreBankingCommand, ApplicationResult<ServicingFacilitySyncCounts>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingSync _sync;
    private readonly IFinancialSwitches _switches;
    private readonly IUnitOfWork _uow;

    public RefreshFacilityFromCoreBankingHandler(ICreditFacilityRepository facilities, ILoanServicingSync sync, IFinancialSwitches switches, IUnitOfWork uow)
    {
        _facilities = facilities;
        _sync = sync;
        _switches = switches;
        _uow = uow;
    }

    public async Task<ApplicationResult<ServicingFacilitySyncCounts>> Handle(RefreshFacilityFromCoreBankingCommand request, CancellationToken ct = default)
    {
        // Re-fetch first: the page loaded its facility when it opened, and it may have moved since.
        var facility = await GetRepaymentsViewHandler.LatestFacilityAsync(_facilities, request.Track, request.SourceId, request.SourceReference, ct);
        if (facility is null)
            return ApplicationResult<ServicingFacilitySyncCounts>.Failure("This case has no booked loan to read back.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ServicingReadBackEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return ApplicationResult<ServicingFacilitySyncCounts>.Failure("Reading loans back from core banking is switched off.");
        if (facility.CbsLoanId is null)
            return ApplicationResult<ServicingFacilitySyncCounts>.Failure("Core banking holds no loan for this facility yet.");

        var reconcile = await _switches.IsOnAsync(FinancialSwitchNames.ServicingReconciliationEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct);
        try
        {
            var counts = await _sync.SyncAsync(facility,
                new ServicingSyncContext(null, $"refresh_{Guid.NewGuid():N}", reconcile), ct);
            return ApplicationResult<ServicingFacilitySyncCounts>.Success(counts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Most likely the nightly run recorded the same transaction a moment earlier. Drop this read's
            // changes; reading again finds them recorded.
            _uow.DiscardChanges();
            return ApplicationResult<ServicingFacilitySyncCounts>.Failure($"The loan could not be read back just now. Try again. ({ex.Message})");
        }
    }
}

/// <summary>Admin > Servicing Reconciliation: recent runs and the open exceptions across all facilities.</summary>
public record GetServicingReconciliationOverviewQuery(int Runs = 30, int Exceptions = 300) : IRequest<ApplicationResult<ServicingReconciliationOverviewDto>>;

public class GetServicingReconciliationOverviewHandler
    : IRequestHandler<GetServicingReconciliationOverviewQuery, ApplicationResult<ServicingReconciliationOverviewDto>>
{
    private readonly ILoanServicingRepository _repo;
    private readonly IFinancialSwitchRepository _switches;
    private readonly IServicingEnvironment _environment;

    public GetServicingReconciliationOverviewHandler(ILoanServicingRepository repo, IFinancialSwitchRepository switches, IServicingEnvironment environment)
    {
        _repo = repo;
        _switches = switches;
        _environment = environment;
    }

    public async Task<ApplicationResult<ServicingReconciliationOverviewDto>> Handle(GetServicingReconciliationOverviewQuery request, CancellationToken ct = default)
    {
        var sw = await _switches.FindStateAsync(FinancialSwitchNames.ServicingReconciliationEnabled, ct);
        var on = sw is not null && sw.IsOn && string.Equals(sw.Environment, _environment.Name, StringComparison.OrdinalIgnoreCase);
        var runs = await _repo.GetRecentRunsAsync(request.Runs, ct);
        var open = await _repo.GetOpenExceptionsAsync(request.Exceptions, ct);
        return ApplicationResult<ServicingReconciliationOverviewDto>.Success(new ServicingReconciliationOverviewDto(
            on, runs.Select(ServicingReconciliationRunDto.From).ToList(), open.Select(ServicingExceptionDto.From).ToList()));
    }
}
