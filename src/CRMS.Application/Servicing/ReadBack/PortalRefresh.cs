using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

/// <summary>The portal's request to read a FAC's loan back from core banking now (CRMS-LR-006 L6-OP11,
/// RequestAuthoritativeRefresh).</summary>
/// <param name="FacId">The FAC asking; the case must be its own, as on every read.</param>
/// <param name="Cycle">The review cycle; the latest when not given.</param>
/// <param name="RequestId">The portal's own id for the request, echoed back and kept in the read's correlation id.</param>
public record PortalRefreshRequest(string FacId, int? Cycle = null, string? RequestId = null);

/// <summary>
/// What a refresh did. <c>Read</c> is false when the loan was read within the minimum interval (the answer then
/// names when) or core banking could not be read; the figures are always the ones now held, read with the
/// balance and schedule endpoints. Nothing is ever posted.
/// </summary>
public record PortalRefreshDto(
    string FacilityReference,
    bool Read,
    string? RequestId,
    string Message,
    DateTime? AsOf,
    int? ProjectionVersion,
    string ReconciliationStatus,
    DateTime? NextRefreshAfter);

public record RequestPortalRefreshCommand(string Reference, PortalRefreshRequest Body) : IRequest<PortalServicingResult<PortalRefreshDto>>;

public class RequestPortalRefreshHandler : IRequestHandler<RequestPortalRefreshCommand, PortalServicingResult<PortalRefreshDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly ILoanServicingRepository _repo;
    private readonly ILoanServicingSync _sync;
    private readonly IFinancialSwitches _switches;
    private readonly IUnitOfWork _uow;
    private readonly ServicingReadBackSettings _settings;
    private readonly Func<DateTime> _clock;

    public RequestPortalRefreshHandler(PortalFacilityResolver resolver, ILoanServicingRepository repo, ILoanServicingSync sync,
        IFinancialSwitches switches, IUnitOfWork uow, ServicingReadBackSettings settings, Func<DateTime>? clock = null)
    {
        _resolver = resolver;
        _repo = repo;
        _sync = sync;
        _switches = switches;
        _uow = uow;
        _settings = settings;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<PortalServicingResult<PortalRefreshDto>> Handle(RequestPortalRefreshCommand command, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(new PortalServicingRequest(command.Reference, command.Body.FacId, command.Body.Cycle), ct);
        if (f is null)
            return PortalServicingResult<PortalRefreshDto>.No(refusal!.Value, message!);
        if (!await _resolver.SwitchOnAsync(FinancialSwitchNames.ServicingPortalRefreshRequests, f, ct))
            return PortalServicingResult<PortalRefreshDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);

        var now = _clock();
        var interval = TimeSpan.FromMinutes(Math.Max(1, _settings.PortalRefreshMinIntervalMinutes));
        var requestId = string.IsNullOrWhiteSpace(command.Body.RequestId) ? null : command.Body.RequestId.Trim()[..Math.Min(64, command.Body.RequestId.Trim().Length)];
        var latest = await _repo.GetLatestProjectionAsync(f.Id, ct);
        // Bounded: one read per facility per interval, however often the portal asks.
        if (latest is not null && now - latest.AsOf < interval)
            return PortalServicingResult<PortalRefreshDto>.Ok(Answer(f, latest, false, requestId,
                $"Read from core banking at {latest.AsOf:HH:mm} UTC; it is read again at most every {(int)interval.TotalMinutes} minutes.",
                latest.AsOf + interval));

        var reconcile = await _switches.IsOnAsync(FinancialSwitchNames.ServicingReconciliationEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);
        try
        {
            var counts = await _sync.SyncAsync(f, new ServicingSyncContext(null, $"portal_refresh_{requestId ?? Guid.NewGuid().ToString("N")}", reconcile), ct);
            latest = await _repo.GetLatestProjectionAsync(f.Id, ct);
            return PortalServicingResult<PortalRefreshDto>.Ok(Answer(f, latest, !counts.Unavailable, requestId,
                counts.Unavailable ? "Core banking could not be read. Nothing was assumed; the balance is not available." : "Read from core banking.",
                now + interval));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Most likely the nightly run recorded the same transaction a moment earlier; reading again finds it.
            _uow.DiscardChanges();
            return PortalServicingResult<PortalRefreshDto>.Ok(Answer(f, latest, false, requestId,
                "The loan could not be read back just now. Try again later.", now + interval));
        }
    }

    private static PortalRefreshDto Answer(CreditFacility f, LoanBalanceProjection? p, bool read, string? requestId, string message, DateTime? next) =>
        new(f.FacilityReference, read, requestId, message, p?.AsOf, p?.ProjectionVersion,
            ServicingPortalVocabulary.Status(p?.ReconciliationStatus ?? ServicingReconciliationStatus.Unavailable), next);
}

/// <summary>Admin > Servicing Reconciliation: how far behind the updates to the portal are (CRMS-LR-006 L6-PERF):
/// how many wait to go and since when, how many the retries gave up on, and when one last went.</summary>
public record GetServicingOutboxHealthQuery : IRequest<ApplicationResult<ServicingOutboxHealth>>;

public class GetServicingOutboxHealthHandler : IRequestHandler<GetServicingOutboxHealthQuery, ApplicationResult<ServicingOutboxHealth>>
{
    private readonly ILoanServicingRepository _repo;

    public GetServicingOutboxHealthHandler(ILoanServicingRepository repo) => _repo = repo;

    public async Task<ApplicationResult<ServicingOutboxHealth>> Handle(GetServicingOutboxHealthQuery query, CancellationToken ct = default) =>
        ApplicationResult<ServicingOutboxHealth>.Success(await _repo.GetOutboxHealthAsync(ct));
}
