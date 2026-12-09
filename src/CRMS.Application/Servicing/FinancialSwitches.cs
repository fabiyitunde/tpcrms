using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing;

/// <summary>
/// Whether a financial switch is on. Read from the database on every call, so an approval takes
/// effect straight away on every server; an unknown name, a switch scoped to other programmes or
/// products, or one approved for a different environment all read as off.
/// </summary>
public interface IFinancialSwitches
{
    Task<bool> IsOnAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default);

    /// <summary>
    /// Whether the switch is on or in shadow (CRMS-LR-020 §11 phase 1). Only a flow that ends at the posting orchestrator asks
    /// this, so that in shadow it still reaches the orchestrator, which records what it would post and sends nothing. Anything
    /// that tells the portal or a person that money moved keeps asking <see cref="IsOnAsync"/>, which reads shadow as off.
    /// </summary>
    Task<bool> IsOnOrShadowAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default) =>
        IsOnAsync(name, programme, product, ct);

    /// <summary>
    /// Whether the switch could be on for anything in this environment (on, not in shadow, for at least one programme or product). A
    /// batch asks this once before reading item by item: false means every item reads off. True only means each item must still be
    /// asked with <see cref="IsOnAsync"/>; a reader that cannot tell answers true.
    /// </summary>
    Task<bool> IsOnAnywhereAsync(string name, CancellationToken ct = default) => Task.FromResult(true);
}

public static class FinancialSwitchesExtensions
{
    /// <summary>Whether an environment-wide switch is on; a handler built without the registry (an older
    /// test, a tool) reads every switch as off, the behaviour before the switch.</summary>
    public static Task<bool> SwitchedOnAsync(this IFinancialSwitches? switches, string name, CancellationToken ct = default) =>
        switches is null ? Task.FromResult(false) : switches.IsOnAsync(name, null, null, ct);
}

/// <summary>The name of the environment this host runs in, as switches are approved for it
/// (configuration Servicing:EnvironmentName, else the host environment).</summary>
public interface IServicingEnvironment
{
    string Name { get; }
}

public class FinancialSwitchService : IFinancialSwitches
{
    private readonly IFinancialSwitchRepository _switches;
    private readonly IServicingEnvironment _environment;
    private readonly ILogger<FinancialSwitchService> _logger;

    public FinancialSwitchService(IFinancialSwitchRepository switches, IServicingEnvironment environment, ILogger<FinancialSwitchService> logger)
    {
        _switches = switches;
        _environment = environment;
        _logger = logger;
    }

    public async Task<bool> IsOnAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default)
    {
        var sw = await _switches.FindStateAsync(name, ct);
        if (sw is null)
        {
            _logger.LogWarning("Financial switch {Name} is not registered; treating it as off.", name);
            return false;
        }
        return sw.AppliesTo(_environment.Name, programme, product);
    }

    public async Task<bool> IsOnOrShadowAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default)
    {
        var sw = await _switches.FindStateAsync(name, ct);
        return sw is not null && (sw.AppliesTo(_environment.Name, programme, product) || sw.IsShadowFor(_environment.Name, programme, product));
    }

    public async Task<bool> IsOnAnywhereAsync(string name, CancellationToken ct = default)
    {
        var sw = await _switches.FindStateAsync(name, ct);
        return sw is { IsOn: true } && sw.EffectivePhase != ActivationPhase.Shadow
               && string.Equals(sw.Environment, _environment.Name?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

// ── Admin > Financial Controls: switches ─────────────────────────────────────────────────────────

public record FinancialSwitchChangeDto(
    string Action, bool IsOnBefore, bool IsOnAfter, string? Environment, string? ProgrammeScope, string? ProductScope,
    string? ApprovalReference, string? Reason, string ActorName, DateTime OccurredAt, int Revision,
    string? Phase = null, string? BranchScope = null, string? FacilityScope = null, decimal? MaxAmountPerPosting = null, int? MaxPostingsPerDay = null);

/// <summary>A switch's activation phase, pilot scope and limits (CRMS-LR-020 §11), current and waiting for approval.</summary>
public record FinancialSwitchActivationDto(
    bool Phased,
    bool ProductionGuarded,
    string Phase,
    string? BranchScope,
    string? FacilityScope,
    decimal? MaxAmountPerPosting,
    int? MaxPostingsPerDay,
    string? PendingPhase,
    string? PendingBranchScope,
    string? PendingFacilityScope,
    decimal? PendingMaxAmountPerPosting,
    int? PendingMaxPostingsPerDay);

public record FinancialSwitchDto(
    string Name,
    string Label,
    string Description,
    bool IsOn,
    /// <summary>On for this environment (the switch's environment matches the host's).</summary>
    bool IsOnHere,
    string? Environment,
    string? ProgrammeScope,
    string? ProductScope,
    string? ApprovalReference,
    string DeactivationProcedure,
    DateTime? ActivatedAt,
    string? ActivatedByName,
    DateTime? DeactivatedAt,
    string? DeactivatedByName,
    bool HasPendingChange,
    bool? PendingIsOn,
    string? PendingEnvironment,
    string? PendingProgrammeScope,
    string? PendingProductScope,
    string? PendingApprovalReference,
    string? PendingReason,
    Guid? PendingRequestedByUserId,
    string? PendingRequestedByName,
    DateTime? PendingRequestedAt,
    int Revision,
    List<FinancialSwitchChangeDto> History,
    /// <summary>The heading Admin > Financial Controls lists it under.</summary>
    string Group = FinancialSwitchNames.Groups.RepaymentModule,
    /// <summary>Read for the whole environment, never per programme or product, so it cannot be scoped.</summary>
    bool EnvironmentWide = false,
    FinancialSwitchActivationDto? Activation = null);

/// <param name="ProductionControls">This host is configured as production: the G8 activation guard and the one-phase-at-a-time
/// rule apply (CRMS-LR-020).</param>
public record FinancialSwitchesView(string EnvironmentName, List<FinancialSwitchDto> Switches, bool ProductionControls = false);

public record GetFinancialSwitchesQuery(int HistoryRows = 20) : IRequest<ApplicationResult<FinancialSwitchesView>>;

public class GetFinancialSwitchesHandler : IRequestHandler<GetFinancialSwitchesQuery, ApplicationResult<FinancialSwitchesView>>
{
    private readonly IFinancialSwitchRepository _switches;
    private readonly IServicingEnvironment _environment;
    private readonly Certification.IReleaseActivationGuard? _guard;

    public GetFinancialSwitchesHandler(IFinancialSwitchRepository switches, IServicingEnvironment environment,
        Certification.IReleaseActivationGuard? guard = null)
    {
        _switches = switches;
        _environment = environment;
        _guard = guard;
    }

    public async Task<ApplicationResult<FinancialSwitchesView>> Handle(GetFinancialSwitchesQuery request, CancellationToken ct = default)
    {
        var env = _environment.Name;
        var saved = await _switches.GetAllAsync(ct);
        var order = FinancialSwitchNames.All.Select((d, i) => (d.Name, i)).ToDictionary(x => x.Name, x => x.i);
        var list = new List<FinancialSwitchDto>();
        // Sequential on purpose: one DbContext.
        foreach (var s in saved.OrderBy(s => order.GetValueOrDefault(s.Name, int.MaxValue)).ThenBy(s => s.Name))
        {
            var history = await _switches.GetHistoryAsync(s.Id, request.HistoryRows, ct);
            list.Add(FinancialSwitchMapper.ToDto(s, env, history));
        }
        return ApplicationResult<FinancialSwitchesView>.Success(new FinancialSwitchesView(env, list, _guard?.ProductionControls ?? false));
    }
}

internal static class FinancialSwitchMapper
{
    public static FinancialSwitchDto ToDto(FinancialSwitch s, string env, IEnumerable<FinancialSwitchChange> history)
    {
        var def = FinancialSwitchNames.Find(s.Name);
        return new FinancialSwitchDto(
            s.Name, def?.Label ?? s.Name, def?.Description ?? s.Description,
            s.IsOn, s.IsOn && string.Equals(s.Environment, env, StringComparison.OrdinalIgnoreCase),
            s.Environment, s.ProgrammeScope, s.ProductScope, s.ApprovalReference, s.DeactivationProcedure,
            s.ActivatedAt, s.ActivatedByName, s.DeactivatedAt, s.DeactivatedByName,
            s.HasPendingChange, s.PendingIsOn, s.PendingEnvironment, s.PendingProgrammeScope, s.PendingProductScope,
            s.PendingApprovalReference, s.PendingReason, s.PendingRequestedByUserId, s.PendingRequestedByName, s.PendingRequestedAt,
            s.Revision,
            history.Select(h => new FinancialSwitchChangeDto(
                h.Action.ToString(), h.IsOnBefore, h.IsOnAfter, h.Environment, h.ProgrammeScope, h.ProductScope,
                h.ApprovalReference, h.Reason, h.ActorName, h.OccurredAt, h.Revision,
                h.Phase?.ToString(), h.BranchScope, h.FacilityScope, h.MaxAmountPerPosting, h.MaxPostingsPerDay)).ToList(),
            def?.Group ?? FinancialSwitchNames.Groups.RepaymentModule,
            def?.EnvironmentWide ?? false,
            new FinancialSwitchActivationDto(
                FinancialSwitchNames.IsActivationPhased(s.Name), FinancialSwitchNames.IsProductionGuarded(s.Name),
                s.EffectivePhase.ToString(), s.BranchScope, s.FacilityScope, s.MaxAmountPerPosting, s.MaxPostingsPerDay,
                s.PendingPhase?.ToString(), s.PendingBranchScope, s.PendingFacilityScope, s.PendingMaxAmountPerPosting, s.PendingMaxPostingsPerDay));
    }
}

public record RequestFinancialSwitchChangeCommand(
    string Name,
    bool TurnOn,
    string? ProgrammeScope,
    string? ProductScope,
    string? ApprovalReference,
    string Reason,
    Guid UserId,
    string UserName,
    string? IpAddress = null,
    /// <summary>The activation phase, pilot branches, facilities and limits (CRMS-LR-020 §11); null for a plain on or off.</summary>
    ActivationSettings? Activation = null) : IRequest<ApplicationResult>;

public class RequestFinancialSwitchChangeHandler : IRequestHandler<RequestFinancialSwitchChangeCommand, ApplicationResult>
{
    private readonly IFinancialSwitchRepository _switches;
    private readonly IRoleRepository _roles;
    private readonly IServicingEnvironment _environment;
    private readonly AuditService _audit;
    private readonly Certification.IReleaseActivationGuard? _guard;

    public RequestFinancialSwitchChangeHandler(IFinancialSwitchRepository switches, IRoleRepository roles,
        IServicingEnvironment environment, AuditService audit, Certification.IReleaseActivationGuard? guard = null)
    {
        _switches = switches;
        _roles = roles;
        _environment = environment;
        _audit = audit;
        _guard = guard;
    }

    public async Task<ApplicationResult> Handle(RequestFinancialSwitchChangeCommand request, CancellationToken ct = default)
    {
        var sw = await _switches.GetByNameAsync(request.Name, ct);
        if (sw is null)
            return ApplicationResult.Failure("Unknown financial switch.");

        // A switch the code reads with no programme or product would show On for a programme and still
        // read Off, so it cannot be limited to one.
        if (request.TurnOn && FinancialSwitchNames.IsEnvironmentWide(sw.Name)
            && (!string.IsNullOrWhiteSpace(request.ProgrammeScope) || !string.IsNullOrWhiteSpace(request.ProductScope)))
            return ApplicationResult.Failure(
                "This switch applies to the whole environment and cannot be limited to a programme or product. Leave those fields empty.");

        // A pilot's facility list, branches and limits are checked where money moves, at the posting orchestrator, which
        // never knows a switch read for the whole environment.
        if (request.TurnOn && FinancialSwitchNames.IsEnvironmentWide(sw.Name) && request.Activation is { } a
            && (!string.IsNullOrWhiteSpace(a.BranchScope) || !string.IsNullOrWhiteSpace(a.FacilityScope) || a.MaxAmountPerPosting is not null || a.MaxPostingsPerDay is not null))
            return ApplicationResult.Failure("This switch applies to the whole environment and cannot be limited to branches, facilities or amounts.");

        // CRMS-LR-020 G8: in production, no production financial switch is asked for on before BOA signed its activation.
        if (_guard is not null)
        {
            var guarded = await _guard.CheckAsync(sw.Name, request.TurnOn, request.Activation?.Phase, request.ProgrammeScope, _environment.Name, ct);
            if (guarded.IsFailure)
                return ApplicationResult.Failure(guarded.Error);
        }

        // Roles from the database, not from what the page says the user is.
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var result = sw.RequestChange(request.TurnOn, _environment.Name, request.ProgrammeScope, request.ProductScope,
            request.ApprovalReference, request.Reason, request.UserId, request.UserName, roles, request.Activation, _guard?.ProductionControls ?? false);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        if (!await _switches.TrySaveAsync(ct))
            return ApplicationResult.Failure("Someone else changed this switch at the same moment. Reload and try again.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Asked for financial switch {sw.Name} to be turned {(request.TurnOn ? "on" : "off")} in {_environment.Name}.",
            nameof(FinancialSwitch), sw.Id, sw.Name, request.UserId, request.UserName, string.Join(",", roles), request.IpAddress,
            newValues: new { TurnOn = request.TurnOn, sw.PendingProgrammeScope, sw.PendingProductScope, sw.PendingApprovalReference, request.Reason,
                sw.PendingPhase, sw.PendingBranchScope, sw.PendingFacilityScope, sw.PendingMaxAmountPerPosting, sw.PendingMaxPostingsPerDay },
            ct: ct);
        return ApplicationResult.Success();
    }
}

public record ApproveFinancialSwitchChangeCommand(
    string Name,
    Guid UserId,
    string UserName,
    string? Notes = null,
    int? ExpectedRevision = null,
    string? IpAddress = null) : IRequest<ApplicationResult>;

public class ApproveFinancialSwitchChangeHandler : IRequestHandler<ApproveFinancialSwitchChangeCommand, ApplicationResult>
{
    private readonly IFinancialSwitchRepository _switches;
    private readonly IRoleRepository _roles;
    private readonly AuditService _audit;
    private readonly Certification.IReleaseActivationGuard? _guard;

    public ApproveFinancialSwitchChangeHandler(IFinancialSwitchRepository switches, IRoleRepository roles, AuditService audit,
        Certification.IReleaseActivationGuard? guard = null)
    {
        _switches = switches;
        _roles = roles;
        _audit = audit;
        _guard = guard;
    }

    public async Task<ApplicationResult> Handle(ApproveFinancialSwitchChangeCommand request, CancellationToken ct = default)
    {
        var sw = await _switches.GetByNameAsync(request.Name, ct);
        if (sw is null)
            return ApplicationResult.Failure("Unknown financial switch.");

        // CRMS-LR-020 G8, checked again at approval: the sign-off may have been revoked since the request was made.
        if (_guard is not null && sw.PendingIsOn is true)
        {
            var guarded = await _guard.CheckAsync(sw.Name, true, sw.PendingPhase, sw.PendingProgrammeScope, sw.PendingEnvironment ?? "", ct);
            if (guarded.IsFailure)
                return ApplicationResult.Failure(guarded.Error);
        }

        var before = new { sw.IsOn, sw.Environment, sw.ProgrammeScope, sw.ProductScope, sw.ApprovalReference, sw.Phase, sw.BranchScope, sw.FacilityScope };
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var result = sw.Approve(request.UserId, request.UserName, roles, request.Notes, request.ExpectedRevision);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        // The revision is the row's concurrency token, so a second approval racing this one fails here
        // and the change is applied exactly once.
        if (!await _switches.TrySaveAsync(ct))
            return ApplicationResult.Failure("This request was decided by someone else a moment ago. Reload to see the switch as it is now.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Approved: financial switch {sw.Name} is now {(sw.IsOn ? "on" : "off")} in {sw.Environment}.",
            nameof(FinancialSwitch), sw.Id, sw.Name, request.UserId, request.UserName, string.Join(",", roles), request.IpAddress,
            oldValues: before,
            newValues: new { sw.IsOn, sw.Environment, sw.ProgrammeScope, sw.ProductScope, sw.ApprovalReference, sw.Phase, sw.BranchScope, sw.FacilityScope, sw.MaxAmountPerPosting, sw.MaxPostingsPerDay },
            ct: ct);
        return ApplicationResult.Success();
    }
}

public record RejectFinancialSwitchChangeCommand(
    string Name,
    Guid UserId,
    string UserName,
    string Reason,
    int? ExpectedRevision = null,
    string? IpAddress = null) : IRequest<ApplicationResult>;

public class RejectFinancialSwitchChangeHandler : IRequestHandler<RejectFinancialSwitchChangeCommand, ApplicationResult>
{
    private readonly IFinancialSwitchRepository _switches;
    private readonly IRoleRepository _roles;
    private readonly AuditService _audit;

    public RejectFinancialSwitchChangeHandler(IFinancialSwitchRepository switches, IRoleRepository roles, AuditService audit)
    {
        _switches = switches;
        _roles = roles;
        _audit = audit;
    }

    public async Task<ApplicationResult> Handle(RejectFinancialSwitchChangeCommand request, CancellationToken ct = default)
    {
        var sw = await _switches.GetByNameAsync(request.Name, ct);
        if (sw is null)
            return ApplicationResult.Failure("Unknown financial switch.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var result = sw.Reject(request.UserId, request.UserName, roles, request.Reason, request.ExpectedRevision);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        if (!await _switches.TrySaveAsync(ct))
            return ApplicationResult.Failure("This request was decided by someone else a moment ago. Reload to see the switch as it is now.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Rejected a change to financial switch {sw.Name}.",
            nameof(FinancialSwitch), sw.Id, sw.Name, request.UserId, request.UserName, string.Join(",", roles), request.IpAddress,
            newValues: new { request.Reason }, ct: ct);
        return ApplicationResult.Success();
    }
}

public record WithdrawFinancialSwitchChangeCommand(string Name, Guid UserId, string UserName, string? IpAddress = null)
    : IRequest<ApplicationResult>;

public class WithdrawFinancialSwitchChangeHandler : IRequestHandler<WithdrawFinancialSwitchChangeCommand, ApplicationResult>
{
    private readonly IFinancialSwitchRepository _switches;
    private readonly AuditService _audit;

    public WithdrawFinancialSwitchChangeHandler(IFinancialSwitchRepository switches, AuditService audit)
    {
        _switches = switches;
        _audit = audit;
    }

    public async Task<ApplicationResult> Handle(WithdrawFinancialSwitchChangeCommand request, CancellationToken ct = default)
    {
        var sw = await _switches.GetByNameAsync(request.Name, ct);
        if (sw is null)
            return ApplicationResult.Failure("Unknown financial switch.");

        var result = sw.Withdraw(request.UserId, request.UserName);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        if (!await _switches.TrySaveAsync(ct))
            return ApplicationResult.Failure("This request was decided by someone else a moment ago. Reload to see the switch as it is now.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Withdrew a change request on financial switch {sw.Name}.",
            nameof(FinancialSwitch), sw.Id, sw.Name, request.UserId, request.UserName, null, request.IpAddress, ct: ct);
        return ApplicationResult.Success();
    }
}
