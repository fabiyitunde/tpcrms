using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Approvals;

// ── The matrix ─────────────────────────────────────────────────────────────────────────────────

/// <summary>One rule of a matrix version.</summary>
/// <param name="IsDefault">True for an action the version in force does not name: the engine routes it by this seeded
/// default rule, which is not yet in an approved version (an administrator proposes a version that names it, and a
/// second person approves it).</param>
public record ApprovalMatrixRuleDto(string Action, string ActionLabel, string? Programme, decimal MinAmount, decimal? MaxAmount,
    IReadOnlyList<string> Stages, bool EvidenceRequired, bool IsDefault = false);

public record ApprovalMatrixVersionDto(Guid Id, int Version, DateTime EffectiveFrom, string Status, string? Reason, Guid? MakerUserId,
    string MakerName, DateTime? SubmittedAt, string? CheckerName, DateTime? DecidedAt, string? RejectionReason, int Revision,
    List<ApprovalMatrixRuleDto> Rules);

/// <summary>A policy setting the matrix page shows; <see cref="Value"/> null is "Not yet set by BOA".</summary>
public record ApprovalPolicySettingDto(string Key, string Label, decimal? Value, int Version);

public record ApprovalMatrixView(
    bool EngineOn,
    ApprovalMatrixVersionDto? InForce,
    ApprovalMatrixVersionDto? Open,
    List<ApprovalMatrixVersionDto> Versions,
    ApprovalPolicySettingDto EscalationThreshold,
    List<ApprovalPolicySettingDto> Limits);

public record GetApprovalMatrixQuery : IRequest<ApplicationResult<ApprovalMatrixView>>;

public class GetApprovalMatrixHandler : IRequestHandler<GetApprovalMatrixQuery, ApplicationResult<ApprovalMatrixView>>
{
    private readonly IApprovalRepository _repo;
    private readonly IServicingPolicy _policy;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public GetApprovalMatrixHandler(IApprovalRepository repo, IServicingPolicy policy, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _policy = policy;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult<ApprovalMatrixView>> Handle(GetApprovalMatrixQuery request, CancellationToken ct = default)
    {
        var engineOn = await _switches.IsOnAsync(FinancialSwitchNames.ApprovalEngineEnabled, null, null, ct);
        var inForce = await _repo.GetMatrixInForceAsync(ApprovalHandlerSteps.Now(_clock), ct);
        var versions = await _repo.GetMatrixVersionsAsync(ct);
        var open = versions.FirstOrDefault(v => v.Status == ApprovalMatrixStatus.PendingApproval);

        var threshold = await Setting(ServicingPolicyKeys.ApprovalEscalationThreshold, ct);
        var limits = new List<ApprovalPolicySettingDto>();
        foreach (var stage in ApprovalRoles.AllStages)
            limits.Add(await Setting(ServicingPolicyKeys.ApprovalLimitKey(stage), ct));

        return ApplicationResult<ApprovalMatrixView>.Success(new ApprovalMatrixView(engineOn, inForce is null ? null : InForceDto(inForce),
            open is null ? null : ToDto(open), versions.Select(ToDto).ToList(), threshold, limits));
    }

    /// <summary>The version in force as the engine routes by it: its own rules, plus the seeded default for each action
    /// it does not name, marked as a default not yet in an approved version.</summary>
    internal static ApprovalMatrixVersionDto InForceDto(ApprovalMatrixVersion v)
    {
        var dto = ToDto(v);
        dto.Rules.AddRange(v.MissingStartingRules().Select(r => Rule(r) with { IsDefault = true }));
        return dto;
    }

    private static ApprovalMatrixRuleDto Rule(ApprovalMatrixRule r) => new(r.Action.ToString(), ApprovalRoles.Label(r.Action), r.Programme,
        r.MinAmount, r.MaxAmount, r.Stages.Select(s => s.ToString()).ToList(), r.EvidenceRequired);

    private async Task<ApprovalPolicySettingDto> Setting(string key, CancellationToken ct)
    {
        var (value, version) = await _policy.GetWithVersionAsync<decimal?>(key, ct);
        return new ApprovalPolicySettingDto(key, ServicingPolicyKeys.Find(key)!.Label, value, version);
    }

    internal static ApprovalMatrixVersionDto ToDto(ApprovalMatrixVersion v) => new(
        v.Id, v.Version, v.EffectiveFrom, v.Status.ToString(), v.Reason, v.MakerUserId, v.MakerName, v.SubmittedAt, v.CheckerName,
        v.DecidedAt, v.RejectionReason, v.Revision, v.Rules.Select(Rule).ToList());
}

/// <summary>The maker step for a new matrix version (MATRIX): the whole table, sent for approval.</summary>
public record ProposeApprovalMatrixCommand(
    IReadOnlyList<ApprovalMatrixRule> Rules, DateTime? EffectiveFrom, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<Guid>>;

public class ProposeApprovalMatrixHandler : IRequestHandler<ProposeApprovalMatrixCommand, ApplicationResult<Guid>>
{
    private readonly IApprovalRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly TimeProvider? _clock;

    public ProposeApprovalMatrixHandler(IApprovalRepository repo, IRoleRepository roles, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _clock = clock;
    }

    public async Task<ApplicationResult<Guid>> Handle(ProposeApprovalMatrixCommand request, CancellationToken ct = default)
    {
        var versions = await _repo.GetMatrixVersionsAsync(ct);
        if (versions.Any(v => v.Status == ApprovalMatrixStatus.PendingApproval))
            return ApplicationResult<Guid>.Failure("A change to the matrix is already waiting for approval. Approve or reject it first.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var next = await _repo.GetMaxMatrixVersionAsync(ct) + 1;
        var proposed = ApprovalMatrixVersion.Propose(next, request.Rules, request.EffectiveFrom ?? ApprovalHandlerSteps.Now(_clock),
            request.Reason, request.UserId, request.UserName, roles);
        if (proposed.IsFailure) return ApplicationResult<Guid>.Failure(proposed.Error);

        await _repo.AddMatrixVersionAsync(proposed.Value, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<Guid>.Success(proposed.Value.Id)
            : ApplicationResult<Guid>.Failure("Someone else proposed a matrix version at the same moment. Reload and check it.");
    }
}

public record ApproveApprovalMatrixCommand(Guid VersionId, int ExpectedRevision, Guid UserId, string UserName) : IRequest<ApplicationResult>;

public class ApproveApprovalMatrixHandler : IRequestHandler<ApproveApprovalMatrixCommand, ApplicationResult>
{
    private readonly IApprovalRepository _repo;
    private readonly IRoleRepository _roles;

    public ApproveApprovalMatrixHandler(IApprovalRepository repo, IRoleRepository roles)
    {
        _repo = repo;
        _roles = roles;
    }

    public async Task<ApplicationResult> Handle(ApproveApprovalMatrixCommand request, CancellationToken ct = default)
    {
        var version = await _repo.GetMatrixVersionAsync(request.VersionId, ct);
        if (version is null) return ApplicationResult.Failure("Version not found.");
        var active = await _repo.GetActiveMatrixAsync(ct);
        if (active is not null && active.Version > version.Version)
            return ApplicationResult.Failure("A later version of the matrix has already been approved. Reject this one and propose again.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var approved = version.Approve(request.UserId, request.UserName, roles, request.ExpectedRevision);
        if (approved.IsFailure) return ApplicationResult.Failure(approved.Error);
        // Superseding the active row in the same save makes two racing approvals safe.
        if (active is not null && active.Id != version.Id)
        {
            var superseded = active.Supersede(version.Version);
            if (superseded.IsFailure) return ApplicationResult.Failure(superseded.Error);
        }
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("The matrix was changed by someone else a moment ago. Reload to see it as it is now.");
    }
}

public record RejectApprovalMatrixCommand(Guid VersionId, string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult>;

public class RejectApprovalMatrixHandler : IRequestHandler<RejectApprovalMatrixCommand, ApplicationResult>
{
    private readonly IApprovalRepository _repo;
    private readonly IRoleRepository _roles;

    public RejectApprovalMatrixHandler(IApprovalRepository repo, IRoleRepository roles)
    {
        _repo = repo;
        _roles = roles;
    }

    public async Task<ApplicationResult> Handle(RejectApprovalMatrixCommand request, CancellationToken ct = default)
    {
        var version = await _repo.GetMatrixVersionAsync(request.VersionId, ct);
        if (version is null) return ApplicationResult.Failure("Version not found.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var rejected = version.Reject(request.UserId, request.UserName, roles, request.Reason);
        if (rejected.IsFailure) return ApplicationResult.Failure(rejected.Error);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else changed this version a moment ago. Reload and check it.");
    }
}

// ── Acting assignments ─────────────────────────────────────────────────────────────────────────

public record ApprovalDelegationDto(Guid Id, Guid DelegatorUserId, string DelegatorName, Guid DelegateUserId, string DelegateName,
    string Role, string? ProgrammeScope, DateTime StartsAt, DateTime EndsAt, string Reason, string State, Guid RequestedByUserId,
    string RequestedByName, DateTime RequestedAt, string? ApprovedByName, DateTime? ApprovedAt, string? RejectionReason,
    string? RevokedByName, DateTime? RevokedAt, int Revision);

public record GetApprovalDelegationsQuery : IRequest<ApplicationResult<List<ApprovalDelegationDto>>>;

public class GetApprovalDelegationsHandler : IRequestHandler<GetApprovalDelegationsQuery, ApplicationResult<List<ApprovalDelegationDto>>>
{
    private readonly IApprovalRepository _repo;
    private readonly TimeProvider? _clock;

    public GetApprovalDelegationsHandler(IApprovalRepository repo, TimeProvider? clock = null)
    {
        _repo = repo;
        _clock = clock;
    }

    public async Task<ApplicationResult<List<ApprovalDelegationDto>>> Handle(GetApprovalDelegationsQuery request, CancellationToken ct = default)
    {
        var now = ApprovalHandlerSteps.Now(_clock);
        var list = await _repo.GetDelegationsAsync(200, ct);
        return ApplicationResult<List<ApprovalDelegationDto>>.Success(list.Select(d => new ApprovalDelegationDto(
            d.Id, d.DelegatorUserId, d.DelegatorName, d.DelegateUserId, d.DelegateName, d.Role, d.ProgrammeScope, d.StartsAt, d.EndsAt,
            d.Reason, d.StateAt(now), d.RequestedByUserId, d.RequestedByName, d.RequestedAt, d.ApprovedByName, d.ApprovedAt,
            d.RejectionReason, d.RevokedByName, d.RevokedAt, d.Revision)).ToList());
    }
}

public record RequestApprovalDelegationCommand(
    Guid DelegatorUserId, Guid DelegateUserId, string Role, string? ProgrammeScope, DateTime StartsAtUtc, DateTime EndsAtUtc,
    string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult<Guid>>;

public class RequestApprovalDelegationHandler : IRequestHandler<RequestApprovalDelegationCommand, ApplicationResult<Guid>>
{
    private readonly IApprovalRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IUserRepository _users;
    private readonly TimeProvider? _clock;

    public RequestApprovalDelegationHandler(IApprovalRepository repo, IRoleRepository roles, IUserRepository users, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _users = users;
        _clock = clock;
    }

    public async Task<ApplicationResult<Guid>> Handle(RequestApprovalDelegationCommand request, CancellationToken ct = default)
    {
        var delegator = await _users.GetByIdAsync(request.DelegatorUserId, ct);
        var standIn = await _users.GetByIdAsync(request.DelegateUserId, ct);
        if (delegator is null || standIn is null)
            return ApplicationResult<Guid>.Failure("Choose both the person who is away and the stand-in.");
        var delegatorRoles = (await _roles.GetUserRolesAsync(request.DelegatorUserId, ct)).Select(r => r.Name).ToList();
        var requesterRoles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();

        var made = ApprovalDelegation.Request(delegator.Id, delegator.FullName, delegatorRoles, standIn.Id, standIn.FullName,
            request.Role, request.ProgrammeScope, request.StartsAtUtc, request.EndsAtUtc, request.Reason,
            request.UserId, request.UserName, requesterRoles, ApprovalHandlerSteps.Now(_clock));
        if (made.IsFailure) return ApplicationResult<Guid>.Failure(made.Error);
        await _repo.AddDelegationAsync(made.Value, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<Guid>.Success(made.Value.Id)
            : ApplicationResult<Guid>.Failure("The assignment could not be saved. Try again.");
    }
}

public enum ApprovalDelegationAction { Approve, Reject, Revoke }

public record DecideApprovalDelegationCommand(
    Guid DelegationId, ApprovalDelegationAction Action, string? Reason, int? ExpectedRevision, Guid UserId, string UserName)
    : IRequest<ApplicationResult>;

/// <summary>The second person approves or rejects an assignment; an approved one can be revoked early.</summary>
public class DecideApprovalDelegationHandler : IRequestHandler<DecideApprovalDelegationCommand, ApplicationResult>
{
    private readonly IApprovalRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly TimeProvider? _clock;

    public DecideApprovalDelegationHandler(IApprovalRepository repo, IRoleRepository roles, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(DecideApprovalDelegationCommand request, CancellationToken ct = default)
    {
        var d = await _repo.GetDelegationAsync(request.DelegationId, ct);
        if (d is null) return ApplicationResult.Failure("Assignment not found.");
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var now = ApprovalHandlerSteps.Now(_clock);
        var result = request.Action switch
        {
            ApprovalDelegationAction.Approve => d.Approve(request.UserId, request.UserName, roles, now, request.ExpectedRevision),
            ApprovalDelegationAction.Reject => d.Reject(request.UserId, request.UserName, roles, request.Reason ?? "", now),
            _ => d.Revoke(request.UserId, request.UserName, roles, now),
        };
        if (result.IsFailure) return ApplicationResult.Failure(result.Error);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else changed this assignment a moment ago. Reload and check it.");
    }
}
