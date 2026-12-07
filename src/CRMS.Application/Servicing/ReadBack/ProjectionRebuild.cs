using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;

namespace CRMS.Application.Servicing;

/// <summary>What the CRMS's mirror adds up to, replayed from its stored transactions alone.</summary>
/// <param name="TransactionsReplayed">Rows replayed (originals, reversals and replays of a split).</param>
public sealed record ReplayedLedger(
    int TransactionsReplayed,
    decimal DrawnPrincipal,
    decimal PrincipalRepaid,
    decimal InterestRepaid,
    decimal FeesRepaid,
    decimal PenaltiesRepaid,
    decimal OverpaymentReceived,
    decimal ConfirmedRepayments,
    decimal ReversedRepayments,
    decimal InterestAccrued,
    decimal OutstandingPrincipal);

/// <summary>
/// Replays and rebuilds from what the CRMS already holds (CRMS-LR-005 SL-API, SL-T16, SL-T19, AC-08; LR-006
/// INT-025). Pure: no core banking read, no write. The same stored transactions always give the same answer.
/// </summary>
public static class ProjectionReplay
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// The mirror replayed in the order the CRMS recorded it. With <paramref name="knownAt"/>, only what the
    /// CRMS had read by then: the audit of what it knew on a past day, reversals and changed splits included.
    /// </summary>
    public static ReplayedLedger Replay(IEnumerable<LoanFinancialEvent> events, DateTime? knownAt = null)
    {
        var rows = events.Where(e => knownAt is null || e.FirstSeenAt <= knownAt)
            .OrderBy(e => e.FirstSeenAt).ThenBy(e => e.CbsTransactionId).ThenBy(e => e.Revision).ToList();
        var payments = rows.Where(e => FineractLoanTransaction.IsPaymentType(e.CbsTypeId)).ToList();
        var paid = LoanEventLedger.Net(payments);
        // A reversal is counted only once it was known: the original as reversed by then, not as it stands now.
        var reversed = payments.Where(e => e.EventType == LoanFinancialEventType.Reversal).Sum(e => -e.Amount);
        return new ReplayedLedger(
            TransactionsReplayed: rows.Count,
            DrawnPrincipal: rows.Where(e => e.CbsTypeId == FineractLoanTransaction.Disbursement).Sum(e => e.Amount),
            PrincipalRepaid: paid.Principal,
            InterestRepaid: paid.Interest,
            FeesRepaid: paid.Fees,
            PenaltiesRepaid: paid.Penalties,
            OverpaymentReceived: paid.Overpayment,
            ConfirmedRepayments: ServicingReconciliationRules.ConfirmedRepayments(rows),
            ReversedRepayments: reversed,
            InterestAccrued: rows.Where(e => e.CbsTypeId is FineractLoanTransaction.Accrual or FineractLoanTransaction.IncomePosting)
                .Sum(e => e.InterestPortion),
            OutstandingPrincipal: ServicingReconciliationRules.OutstandingPrincipal(rows));
    }

    /// <summary>
    /// The snapshot rebuilt: core banking's own figures exactly as <paramref name="basis"/> holds them, and the
    /// figures the CRMS works out from its mirror worked out again from the stored transactions. The
    /// reconciliation status follows the differences still open now.
    /// </summary>
    public static (LoanBalanceFigures Figures, ServicingReconciliationStatus Status) Rebuild(
        LoanBalanceProjection basis, IReadOnlyList<LoanFinancialEvent> events, int openExceptions)
    {
        var held = basis.Figures ?? throw new InvalidOperationException("A snapshot without figures cannot be rebuilt.");
        var today = CreditFacility.BankDate(basis.AsOf);
        var rows = BalanceProjectionBuilder.ReadSchedule(basis.ScheduleJson);
        var accruals = events.Where(e => e.CbsTypeId is FineractLoanTransaction.Accrual or FineractLoanTransaction.IncomePosting).ToList();
        decimal? accrued = accruals.Count == 0
            ? null
            : Math.Max(0m, accruals.Sum(e => e.InterestPortion) - rows.Where(r => r.DueDate <= today).Sum(r => r.InterestDue));
        var figures = held with
        {
            ConfirmedRepaymentsTotal = Math.Round(ServicingReconciliationRules.ConfirmedRepayments(events), 2, MidpointRounding.ToEven),
            ReversedRepaymentsTotal = Math.Round(BalanceProjectionBuilder.ReversedRepayments(events), 2, MidpointRounding.ToEven),
            AccruedUnpostedInterest = accrued is { } a ? Math.Round(a, 2, MidpointRounding.ToEven) : null,
        };
        return (figures, openExceptions == 0 ? ServicingReconciliationStatus.Clean : ServicingReconciliationStatus.Mismatch);
    }

    public static string Serialize(LoanBalanceFigures figures, ServicingReconciliationStatus status, int open) =>
        JsonSerializer.Serialize(new { figures, status = status.ToString(), openExceptions = open }, Json);

    public static string Hash(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();

    /// <summary>The differences between the snapshot in force and the rebuilt one, in words. Empty when none.</summary>
    public static string Differences(LoanBalanceProjection basis, LoanBalanceFigures rebuilt, ServicingReconciliationStatus status, int open)
    {
        var held = basis.Figures!;
        var parts = new List<string>();
        void Money(string what, decimal? before, decimal? after)
        {
            if (before != after)
                parts.Add($"{what} {Show(before)} to {Show(after)}");
        }
        Money("confirmed repayments", held.ConfirmedRepaymentsTotal, rebuilt.ConfirmedRepaymentsTotal);
        Money("reversed repayments", held.ReversedRepaymentsTotal, rebuilt.ReversedRepaymentsTotal);
        Money("interest accrued, not yet due", held.AccruedUnpostedInterest, rebuilt.AccruedUnpostedInterest);
        if (basis.ReconciliationStatus != status)
            parts.Add($"reconciliation {basis.ReconciliationStatus} to {status}");
        if (basis.OpenExceptionCount != open)
            parts.Add($"open differences {basis.OpenExceptionCount} to {open}");
        return string.Join("; ", parts);
    }

    private static string Show(decimal? v) => v is { } d ? d.ToString("N2", CultureInfo.InvariantCulture) : "not given";
}

// ── The operation: one person asks, a second confirms (CRMS-LR-005 SL-API) ──────────────────────────

public record ProjectionRebuildDto(
    Guid Id, Guid FacilityId, string FacilityReference, int BasedOnProjectionVersion, string Status, string Reason, string Differences,
    string RequestedByName, DateTime RequestedAt, string? DecidedByName, DateTime? DecidedAt, string? DecisionNote, int? AppliedProjectionVersion)
{
    public static ProjectionRebuildDto From(ProjectionRebuildRequest r) => new(r.Id, r.FacilityId, r.FacilityReference,
        r.BasedOnProjectionVersion, r.Status.ToString(), r.Reason, r.Differences, r.RequestedByName, r.RequestedAt, r.DecidedByName,
        r.DecidedAt, r.DecisionNote, r.AppliedProjectionVersion);
}

/// <summary>The balance a facility's stored transactions replay to, beside the snapshot in force, for staff.</summary>
public record ProjectionReplayDto(
    Guid FacilityId,
    string FacilityReference,
    int? ProjectionVersion,
    DateTime? AsOf,
    ReplayedLedger Replayed,
    decimal? CoreBankingOutstandingPrincipal,
    bool PrincipalAgrees,
    string? RebuildDifferences,
    IReadOnlyList<ProjectionRebuildDto> Rebuilds);

/// <summary>By facility id, or by facility reference when the id is empty.</summary>
public record GetProjectionReplayQuery(Guid FacilityId, string? FacilityReference = null) : IRequest<ApplicationResult<ProjectionReplayDto>>;
public record GetPendingProjectionRebuildsQuery(int Take = 100) : IRequest<ApplicationResult<IReadOnlyList<ProjectionRebuildDto>>>;

public class GetPendingProjectionRebuildsHandler : IRequestHandler<GetPendingProjectionRebuildsQuery, ApplicationResult<IReadOnlyList<ProjectionRebuildDto>>>
{
    private readonly ILoanServicingRepository _repo;

    public GetPendingProjectionRebuildsHandler(ILoanServicingRepository repo) => _repo = repo;

    public async Task<ApplicationResult<IReadOnlyList<ProjectionRebuildDto>>> Handle(GetPendingProjectionRebuildsQuery query, CancellationToken ct = default) =>
        ApplicationResult<IReadOnlyList<ProjectionRebuildDto>>.Success(
            (await _repo.GetPendingRebuildsAsync(query.Take, ct)).Select(ProjectionRebuildDto.From).ToList());
}
public record RequestProjectionRebuildCommand(Guid FacilityId, string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult<ProjectionRebuildDto>>;
public record ConfirmProjectionRebuildCommand(Guid RequestId, string? Note, Guid UserId, string UserName) : IRequest<ApplicationResult<ProjectionRebuildDto>>;
public record RejectProjectionRebuildCommand(Guid RequestId, string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult<ProjectionRebuildDto>>;

public class GetProjectionReplayHandler : IRequestHandler<GetProjectionReplayQuery, ApplicationResult<ProjectionReplayDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _repo;

    public GetProjectionReplayHandler(ICreditFacilityRepository facilities, ILoanServicingRepository repo)
    {
        _facilities = facilities;
        _repo = repo;
    }

    public async Task<ApplicationResult<ProjectionReplayDto>> Handle(GetProjectionReplayQuery query, CancellationToken ct = default)
    {
        var facility = query.FacilityId != Guid.Empty
            ? await _facilities.GetByIdAsync(query.FacilityId, ct)
            : string.IsNullOrWhiteSpace(query.FacilityReference) ? null : await _facilities.GetByReferenceAsync(query.FacilityReference.Trim(), ct);
        if (facility is null)
            return ApplicationResult<ProjectionReplayDto>.Failure("That facility was not found.");
        // Sequential on purpose: one DbContext.
        var latest = await _repo.GetLatestProjectionAsync(facility.Id, ct);
        var events = await _repo.GetEventsAsync(facility.Id, ct);
        var exceptions = await _repo.GetExceptionsAsync(facility.Id, ct);
        var rebuilds = await _repo.GetRebuildsAsync(facility.Id, ct);
        var replayed = ProjectionReplay.Replay(events);
        string? differences = null;
        if (latest is { IsAvailable: true })
        {
            var open = exceptions.Count(x => x.Status == ServicingExceptionStatus.Open);
            var (figures, status) = ProjectionReplay.Rebuild(latest, events, open);
            differences = ProjectionReplay.Differences(latest, figures, status, open);
        }
        return ApplicationResult<ProjectionReplayDto>.Success(new ProjectionReplayDto(facility.Id, facility.FacilityReference,
            latest?.ProjectionVersion, latest?.AsOf, replayed, latest?.OutstandingPrincipal,
            latest?.OutstandingPrincipal is { } cbs && cbs == replayed.OutstandingPrincipal, differences,
            rebuilds.Select(ProjectionRebuildDto.From).ToList()));
    }
}

public class RequestProjectionRebuildHandler : IRequestHandler<RequestProjectionRebuildCommand, ApplicationResult<ProjectionRebuildDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;
    private readonly AuditService? _audit;
    private readonly Func<DateTime> _clock;
    private readonly IFinancialSwitches _switches;

    public RequestProjectionRebuildHandler(ICreditFacilityRepository facilities, ILoanServicingRepository repo, IRoleRepository roles,
        IUnitOfWork uow, IFinancialSwitches switches, AuditService? audit = null, Func<DateTime>? clock = null)
    {
        _switches = switches;
        _facilities = facilities;
        _repo = repo;
        _roles = roles;
        _uow = uow;
        _audit = audit;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<ApplicationResult<ProjectionRebuildDto>> Handle(RequestProjectionRebuildCommand request, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        if (facility is null)
            return ApplicationResult<ProjectionRebuildDto>.Failure("That facility was not found.");
        // Part of reconciling the CRMS's record, so it goes with that switch.
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ServicingReconciliationEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return ApplicationResult<ProjectionRebuildDto>.Failure("Servicing reconciliation is switched off, so balances are not rebuilt.");
        var latest = await _repo.GetLatestProjectionAsync(facility.Id, ct);
        if (latest is null)
            return ApplicationResult<ProjectionRebuildDto>.Failure("Core banking has not been read for this loan yet; there is nothing to rebuild.");
        if (!latest.IsAvailable)
            return ApplicationResult<ProjectionRebuildDto>.Failure("Core banking could not be read at the last attempt. Read it again before rebuilding.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var events = await _repo.GetEventsAsync(facility.Id, ct);
        var exceptions = await _repo.GetExceptionsAsync(facility.Id, ct);
        var open = exceptions.Count(x => x.Status == ServicingExceptionStatus.Open);
        var (figures, status) = ProjectionReplay.Rebuild(latest, events, open);
        var changes = !latest.SameAs(figures, status, open);
        var json = ProjectionReplay.Serialize(figures, status, open);
        var created = ProjectionRebuildRequest.Create(facility.Id, facility.FacilityReference, latest.ProjectionVersion, request.Reason,
            json, ProjectionReplay.Hash(json), changes ? ProjectionReplay.Differences(latest, figures, status, open) : "",
            changes, request.UserId, request.UserName, roles, _clock());
        if (created.IsFailure)
            return ApplicationResult<ProjectionRebuildDto>.Failure(created.Error);

        await _repo.AddRebuildAsync(created.Value, ct);
        await _uow.SaveChangesAsync(ct);
        if (_audit is not null)
            await _audit.LogAsync(AuditAction.Create, AuditCategory.Integration,
                $"Asked to rebuild the balance of facility {facility.FacilityReference} ({created.Value.Status}).",
                nameof(ProjectionRebuildRequest), created.Value.Id, facility.FacilityReference, request.UserId, request.UserName,
                string.Join(",", roles), newValues: new { created.Value.Differences, request.Reason }, ct: ct);
        return ApplicationResult<ProjectionRebuildDto>.Success(ProjectionRebuildDto.From(created.Value));
    }
}

public class ConfirmProjectionRebuildHandler : IRequestHandler<ConfirmProjectionRebuildCommand, ApplicationResult<ProjectionRebuildDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;
    private readonly ServicingPortalEventWriter _portal;
    private readonly IFinancialSwitches _switches;
    private readonly AuditService? _audit;
    private readonly Func<DateTime> _clock;

    public ConfirmProjectionRebuildHandler(ICreditFacilityRepository facilities, ILoanServicingRepository repo, IRoleRepository roles,
        IUnitOfWork uow, ServicingPortalEventWriter portal, IFinancialSwitches switches, AuditService? audit = null, Func<DateTime>? clock = null)
    {
        _facilities = facilities;
        _repo = repo;
        _roles = roles;
        _uow = uow;
        _portal = portal;
        _switches = switches;
        _audit = audit;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<ApplicationResult<ProjectionRebuildDto>> Handle(ConfirmProjectionRebuildCommand request, CancellationToken ct = default)
    {
        var rebuild = await _repo.GetRebuildAsync(request.RequestId, ct);
        if (rebuild is null)
            return ApplicationResult<ProjectionRebuildDto>.Failure("That rebuild was not found.");
        var facility = await _facilities.GetByIdAsync(rebuild.FacilityId, ct);
        if (facility is null)
            return ApplicationResult<ProjectionRebuildDto>.Failure("That facility was not found.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var now = _clock();

        // The figures confirmed must be the figures proposed, from the snapshot still in force.
        var latest = await _repo.GetLatestProjectionAsync(facility.Id, ct);
        var events = await _repo.GetEventsAsync(facility.Id, ct);
        var exceptions = await _repo.GetExceptionsAsync(facility.Id, ct);
        var open = exceptions.Count(x => x.Status == ServicingExceptionStatus.Open);
        if (latest is not { IsAvailable: true } || latest.ProjectionVersion != rebuild.BasedOnProjectionVersion)
            return await SupersededAsync(rebuild, now, ct);
        var (figures, status) = ProjectionReplay.Rebuild(latest, events, open);
        var json = ProjectionReplay.Serialize(figures, status, open);
        if (ProjectionReplay.Hash(json) != rebuild.ProposedFiguresHash)
            return await SupersededAsync(rebuild, now, ct);

        var applied = rebuild.Apply(request.UserId, request.UserName, roles, latest.ProjectionVersion + 1, request.Note, now);
        if (applied.IsFailure)
            return ApplicationResult<ProjectionRebuildDto>.Failure(applied.Error);

        // A new version, never an edit: as of core banking's last read, which is where its figures come from.
        var added = LoanBalanceProjection.Available(facility.Id, latest.ProjectionVersion + 1, latest.AsOf, figures, status, open,
            latest.LastCbsTransactionId, $"rebuild_{rebuild.Id:N}");
        await _repo.AddProjectionAsync(added, ct);

        if (facility.Track == FacilityTrack.Rhshf
            && await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
        {
            PortalBalanceTotals? totals = null;
            if (await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalBalanceTotals, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
                totals = ServicingPortalVocabulary.Totals(facility, added,
                    status == ServicingReconciliationStatus.Clean ? added.AsOf : await _repo.GetLastReconciledAtAsync(facility.Id, ct));
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.BalanceUpdated,
                ServicingPortalEventWriter.BalanceUpdatedKey(facility.Id, added.ProjectionVersion), now, added.CorrelationId,
                new HashSet<string>(StringComparer.Ordinal), env => env with { Balance = ServicingPortalVocabulary.Balance(added, totals: totals) }, ct);
        }

        try
        {
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Most likely a read of core banking added the same version a moment earlier (the unique index).
            _uow.DiscardChanges();
            return ApplicationResult<ProjectionRebuildDto>.Failure("The balance was read again at the same moment. Reload and ask for a new rebuild if it is still needed.");
        }

        if (_audit is not null)
            await _audit.LogAsync(AuditAction.Update, AuditCategory.Integration,
                $"Confirmed the rebuilt balance of facility {facility.FacilityReference} as version {added.ProjectionVersion}.",
                nameof(ProjectionRebuildRequest), rebuild.Id, facility.FacilityReference, request.UserId, request.UserName,
                string.Join(",", roles), newValues: new { rebuild.Differences, rebuild.RequestedByName }, ct: ct);
        return ApplicationResult<ProjectionRebuildDto>.Success(ProjectionRebuildDto.From(rebuild));
    }

    private async Task<ApplicationResult<ProjectionRebuildDto>> SupersededAsync(ProjectionRebuildRequest rebuild, DateTime now, CancellationToken ct)
    {
        if (rebuild.Status == ProjectionRebuildStatus.Requested)
        {
            rebuild.Supersede(now);
            await _uow.SaveChangesAsync(ct);
        }
        return ApplicationResult<ProjectionRebuildDto>.Failure(
            "The balance has changed since this rebuild was asked for, so it was not applied. Ask again if it is still needed.");
    }
}

public class RejectProjectionRebuildHandler : IRequestHandler<RejectProjectionRebuildCommand, ApplicationResult<ProjectionRebuildDto>>
{
    private readonly ILoanServicingRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;
    private readonly Func<DateTime> _clock;

    public RejectProjectionRebuildHandler(ILoanServicingRepository repo, IRoleRepository roles, IUnitOfWork uow, Func<DateTime>? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _uow = uow;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<ApplicationResult<ProjectionRebuildDto>> Handle(RejectProjectionRebuildCommand request, CancellationToken ct = default)
    {
        var rebuild = await _repo.GetRebuildAsync(request.RequestId, ct);
        if (rebuild is null)
            return ApplicationResult<ProjectionRebuildDto>.Failure("That rebuild was not found.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var rejected = rebuild.Reject(request.UserId, request.UserName, roles, request.Reason, _clock());
        if (rejected.IsFailure)
            return ApplicationResult<ProjectionRebuildDto>.Failure(rejected.Error);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<ProjectionRebuildDto>.Success(ProjectionRebuildDto.From(rebuild));
    }
}
