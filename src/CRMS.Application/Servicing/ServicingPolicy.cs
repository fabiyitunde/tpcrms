using System.Text.Json;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing;

/// <summary>
/// The servicing policy setting in force for a key (see <see cref="ServicingPolicyKeys"/>). Read
/// from the database on every call; when no approved version exists yet (an environment that has
/// not run the seeder) the agreed default is returned, so callers always get a defined answer.
/// </summary>
public interface IServicingPolicy
{
    Task<T> GetAsync<T>(string key, CancellationToken ct = default);
    /// <summary>The version in force for <paramref name="key"/>: what a decision records it applied.
    /// Version 0 means the coded default (nothing approved in the database).</summary>
    Task<(T Value, int Version)> GetWithVersionAsync<T>(string key, CancellationToken ct = default);
}

public class ServicingPolicyService : IServicingPolicy
{
    private readonly IServicingPolicyRepository _policies;
    private readonly ILogger<ServicingPolicyService> _logger;

    public ServicingPolicyService(IServicingPolicyRepository policies, ILogger<ServicingPolicyService> logger)
    {
        _policies = policies;
        _logger = logger;
    }

    public async Task<T> GetAsync<T>(string key, CancellationToken ct = default) =>
        (await GetWithVersionAsync<T>(key, ct)).Value;

    public async Task<(T Value, int Version)> GetWithVersionAsync<T>(string key, CancellationToken ct = default)
    {
        var def = ServicingPolicyKeys.Find(key)
            ?? throw new ArgumentException($"Unknown servicing policy setting '{key}'.", nameof(key));

        var inForce = await _policies.GetInForceAsync(key, DateTime.UtcNow, ct);
        if (inForce is not null)
        {
            try
            {
                return (JsonSerializer.Deserialize<T>(inForce.ValueJson, ServicingPolicyValues.Json)!, inForce.Version);
            }
            catch (JsonException ex)
            {
                // Validated on the way in, so this means a hand edit in the database. Say so loudly and
                // fall back to the agreed default rather than act on a value nobody can read.
                _logger.LogError(ex, "Servicing policy {Key} v{Version} does not read as {Type}; using the default.",
                    key, inForce.Version, typeof(T).Name);
            }
        }
        return (JsonSerializer.Deserialize<T>(def.DefaultJson, ServicingPolicyValues.Json)!, 0);
    }
}

/// <summary>Checks and normalises a proposed value against its setting's definition.</summary>
public static class ServicingPolicyValues
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static Result<string> Validate(ServicingPolicyKeys.Definition def, string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson))
            return Result.Failure<string>("Enter a value.");
        object? value;
        try
        {
            value = JsonSerializer.Deserialize(valueJson, def.ValueType, Json);
        }
        catch (JsonException)
        {
            return Result.Failure<string>($"That is not a valid value for {def.Label}.");
        }

        // Only a setting declared optional (a nullable value type, such as the cut-over date) may be unset.
        if (value is null && Nullable.GetUnderlyingType(def.ValueType) is null)
            return Result.Failure<string>($"{def.Label} needs a value.");
        if (value is string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return Result.Failure<string>($"{def.Label} needs a value.");
            if (def.AllowedValues is { } allowed && !allowed.Contains(text, StringComparer.Ordinal))
                return Result.Failure<string>($"{def.Label} must be one of: {string.Join(", ", allowed)}.");
        }
        if (value is decimal money && money < 0)
            return Result.Failure<string>($"{def.Label} cannot be negative.");
        if (value is int number && number < 0)
            return Result.Failure<string>($"{def.Label} cannot be negative.");
        if (value is int[] numbers && (numbers.Length == 0 || numbers.Any(n => n < 0)))
            return Result.Failure<string>($"{def.Label} needs at least one value, none negative.");
        if (value is string[] texts && (texts.Length == 0 || texts.Any(string.IsNullOrWhiteSpace)))
            return Result.Failure<string>($"{def.Label} needs at least one value, none blank.");

        // Stored in one canonical form, so two versions with the same value read the same.
        return Result.Success(JsonSerializer.Serialize(value, def.ValueType));
    }
}

// ── Admin > Financial Controls: servicing policy ─────────────────────────────────────────────────

public record ServicingPolicyVersionDto(
    Guid Id, string Key, string ValueJson, int Version, DateTime EffectiveFrom, string Status, string? Reason,
    Guid? MakerUserId, string MakerName, DateTime? SubmittedAt, string? CheckerName, DateTime? DecidedAt,
    string? RejectionReason, int Revision);

public record ServicingPolicySettingDto(
    string Key,
    string Label,
    string Description,
    string ValueType,
    IReadOnlyList<string>? AllowedValues,
    string DefaultJson,
    /// <summary>Null when nothing approved is in force yet (the default applies).</summary>
    ServicingPolicyVersionDto? InForce,
    List<ServicingPolicyVersionDto> Versions);

public record GetServicingPoliciesQuery : IRequest<ApplicationResult<List<ServicingPolicySettingDto>>>;

public class GetServicingPoliciesHandler : IRequestHandler<GetServicingPoliciesQuery, ApplicationResult<List<ServicingPolicySettingDto>>>
{
    private readonly IServicingPolicyRepository _policies;

    public GetServicingPoliciesHandler(IServicingPolicyRepository policies) => _policies = policies;

    public async Task<ApplicationResult<List<ServicingPolicySettingDto>>> Handle(GetServicingPoliciesQuery request, CancellationToken ct = default)
    {
        var inForce = await _policies.GetAllInForceAsync(DateTime.UtcNow, ct);
        var list = new List<ServicingPolicySettingDto>();
        foreach (var def in ServicingPolicyKeys.All)
        {
            var versions = await _policies.GetVersionsAsync(def.Key, ct);
            list.Add(new ServicingPolicySettingDto(
                def.Key, def.Label, def.Description, TypeLabel(def.ValueType), def.AllowedValues, def.DefaultJson,
                inForce.TryGetValue(def.Key, out var v) ? ToDto(v) : null,
                versions.Select(ToDto).ToList()));
        }
        return ApplicationResult<List<ServicingPolicySettingDto>>.Success(list);
    }

    internal static ServicingPolicyVersionDto ToDto(ServicingPolicyVersion v) => new(
        v.Id, v.Key, v.ValueJson, v.Version, v.EffectiveFrom, v.Status.ToString(), v.Reason,
        v.MakerUserId, v.MakerName, v.SubmittedAt, v.CheckerName, v.DecidedAt, v.RejectionReason, v.Revision);

    private static string TypeLabel(Type t) =>
        t == typeof(bool) ? "Yes/No"
        : t == typeof(int) ? "Number"
        : t == typeof(int[]) ? "List of numbers"
        : t == typeof(string[]) ? "List of text"
        : t == typeof(DateOnly?) ? "Date (optional)"
        : t == typeof(decimal?) ? "Amount (optional)"
        : "Text";
}

/// <summary>The maker step: a new version of a setting, sent straight for approval unless
/// <paramref name="SubmitNow"/> is false.</summary>
public record ProposeServicingPolicyChangeCommand(
    string Key,
    string ValueJson,
    DateTime? EffectiveFrom,
    string Reason,
    Guid UserId,
    string UserName,
    bool SubmitNow = true,
    string? IpAddress = null) : IRequest<ApplicationResult<Guid>>;

public class ProposeServicingPolicyChangeHandler : IRequestHandler<ProposeServicingPolicyChangeCommand, ApplicationResult<Guid>>
{
    private readonly IServicingPolicyRepository _policies;
    private readonly IRoleRepository _roles;
    private readonly AuditService _audit;

    public ProposeServicingPolicyChangeHandler(IServicingPolicyRepository policies, IRoleRepository roles, AuditService audit)
    {
        _policies = policies;
        _roles = roles;
        _audit = audit;
    }

    public async Task<ApplicationResult<Guid>> Handle(ProposeServicingPolicyChangeCommand request, CancellationToken ct = default)
    {
        var def = ServicingPolicyKeys.Find(request.Key);
        if (def is null)
            return ApplicationResult<Guid>.Failure("Unknown servicing policy setting.");

        var value = ServicingPolicyValues.Validate(def, request.ValueJson);
        if (value.IsFailure)
            return ApplicationResult<Guid>.Failure(value.Error);

        var open = (await _policies.GetVersionsAsync(def.Key, ct))
            .Any(v => v.Status is ServicingPolicyStatus.Draft or ServicingPolicyStatus.PendingApproval);
        if (open)
            return ApplicationResult<Guid>.Failure("A change to this setting is already open. Approve or reject it first.");

        var current = await _policies.GetInForceAsync(def.Key, DateTime.UtcNow, ct);
        if (current is not null && current.ValueJson == value.Value && request.EffectiveFrom is null)
            return ApplicationResult<Guid>.Failure("That is already the value in force.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var next = await _policies.GetMaxVersionAsync(def.Key, ct) + 1;
        var draft = ServicingPolicyVersion.Draft(def.Key, value.Value, next, request.EffectiveFrom ?? DateTime.UtcNow,
            request.Reason, request.UserId, request.UserName, roles);
        if (draft.IsFailure)
            return ApplicationResult<Guid>.Failure(draft.Error);

        if (request.SubmitNow)
        {
            var submitted = draft.Value.Submit(request.UserId);
            if (submitted.IsFailure)
                return ApplicationResult<Guid>.Failure(submitted.Error);
        }

        await _policies.AddAsync(draft.Value, ct);
        // The (Key, Version) index stops two makers claiming the same number at once.
        if (!await _policies.TrySaveAsync(ct))
            return ApplicationResult<Guid>.Failure("Someone else proposed a change to this setting at the same moment. Reload and check it.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Proposed servicing policy {def.Key} v{next}.",
            nameof(ServicingPolicyVersion), draft.Value.Id, $"{def.Key} v{next}", request.UserId, request.UserName,
            string.Join(",", roles), request.IpAddress,
            oldValues: current is null ? null : new { current.Version, current.ValueJson },
            newValues: new { Version = next, ValueJson = value.Value, draft.Value.EffectiveFrom, request.Reason }, ct: ct);
        return ApplicationResult<Guid>.Success(draft.Value.Id);
    }
}

public record SubmitServicingPolicyVersionCommand(Guid VersionId, Guid UserId, string UserName) : IRequest<ApplicationResult>;

public class SubmitServicingPolicyVersionHandler : IRequestHandler<SubmitServicingPolicyVersionCommand, ApplicationResult>
{
    private readonly IServicingPolicyRepository _policies;

    public SubmitServicingPolicyVersionHandler(IServicingPolicyRepository policies) => _policies = policies;

    public async Task<ApplicationResult> Handle(SubmitServicingPolicyVersionCommand request, CancellationToken ct = default)
    {
        var version = await _policies.GetByIdAsync(request.VersionId, ct);
        if (version is null)
            return ApplicationResult.Failure("Version not found.");
        var result = version.Submit(request.UserId);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);
        return await _policies.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else changed this version a moment ago. Reload and check it.");
    }
}

public record ApproveServicingPolicyVersionCommand(
    Guid VersionId, Guid UserId, string UserName, int? ExpectedRevision = null, string? IpAddress = null)
    : IRequest<ApplicationResult>;

public class ApproveServicingPolicyVersionHandler : IRequestHandler<ApproveServicingPolicyVersionCommand, ApplicationResult>
{
    private readonly IServicingPolicyRepository _policies;
    private readonly IRoleRepository _roles;
    private readonly AuditService _audit;

    public ApproveServicingPolicyVersionHandler(IServicingPolicyRepository policies, IRoleRepository roles, AuditService audit)
    {
        _policies = policies;
        _roles = roles;
        _audit = audit;
    }

    public async Task<ApplicationResult> Handle(ApproveServicingPolicyVersionCommand request, CancellationToken ct = default)
    {
        var version = await _policies.GetByIdAsync(request.VersionId, ct);
        if (version is null)
            return ApplicationResult.Failure("Version not found.");

        var active = await _policies.GetActiveAsync(version.Key, ct);
        if (active is not null && active.Version > version.Version)
            return ApplicationResult.Failure("A later version of this setting has already been approved. Reject this one and propose again.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var result = version.Approve(request.UserId, request.UserName, roles, request.ExpectedRevision);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        // Superseding the old active row in the same save is what makes two racing approvals safe: both
        // change that row, and its revision lets only one of them through.
        if (active is not null && active.Id != version.Id)
        {
            var superseded = active.Supersede(version.Version);
            if (superseded.IsFailure)
                return ApplicationResult.Failure(superseded.Error);
        }

        if (!await _policies.TrySaveAsync(ct))
            return ApplicationResult.Failure("This setting was changed by someone else a moment ago. Reload to see it as it is now.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Approved servicing policy {version.Key} v{version.Version}.",
            nameof(ServicingPolicyVersion), version.Id, $"{version.Key} v{version.Version}", request.UserId, request.UserName,
            string.Join(",", roles), request.IpAddress,
            oldValues: active is null ? null : new { active.Version, active.ValueJson },
            newValues: new { version.Version, version.ValueJson, version.EffectiveFrom, MakerName = version.MakerName }, ct: ct);
        return ApplicationResult.Success();
    }
}

public record RejectServicingPolicyVersionCommand(Guid VersionId, Guid UserId, string UserName, string Reason, string? IpAddress = null)
    : IRequest<ApplicationResult>;

public class RejectServicingPolicyVersionHandler : IRequestHandler<RejectServicingPolicyVersionCommand, ApplicationResult>
{
    private readonly IServicingPolicyRepository _policies;
    private readonly IRoleRepository _roles;
    private readonly AuditService _audit;

    public RejectServicingPolicyVersionHandler(IServicingPolicyRepository policies, IRoleRepository roles, AuditService audit)
    {
        _policies = policies;
        _roles = roles;
        _audit = audit;
    }

    public async Task<ApplicationResult> Handle(RejectServicingPolicyVersionCommand request, CancellationToken ct = default)
    {
        var version = await _policies.GetByIdAsync(request.VersionId, ct);
        if (version is null)
            return ApplicationResult.Failure("Version not found.");

        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        var result = version.Reject(request.UserId, request.UserName, roles, request.Reason);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        if (!await _policies.TrySaveAsync(ct))
            return ApplicationResult.Failure("Someone else changed this version a moment ago. Reload and check it.");

        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration,
            $"Rejected servicing policy {version.Key} v{version.Version}.",
            nameof(ServicingPolicyVersion), version.Id, $"{version.Key} v{version.Version}", request.UserId, request.UserName,
            string.Join(",", roles), request.IpAddress, newValues: new { request.Reason }, ct: ct);
        return ApplicationResult.Success();
    }
}
