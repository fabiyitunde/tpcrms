using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;

namespace CRMS.Application.Certification;

public record ReleaseGateCriterionDto(string Key, string Text, string Status, string? EvidenceReferences, string? Note, string? AssessedBy, DateTime? AssessedAt);
public record ReleaseGateSignatoryDto(string Role, string RoleLabel, string Name, string Reference, DateOnly SignedOn, string RecordedBy, DateTime RecordedAt);
public record ReleaseGateEventDto(int Sequence, string Action, string Actor, DateTime OccurredAt, string Detail);

public record ReleaseGateDto(
    Guid Id, string Code, string Programme, string Environment, string Reference, string Title, string Acceptance, string Status,
    int CriteriaMet, int CriteriaTotal, string? ApprovalReference, Guid? ApprovalRequestId, string? SubmittedBy, DateTime? SubmittedAt,
    DateTime? SignedAt, string? SignedBy, string? SignedFingerprint, string CurrentFingerprint, int Revision,
    List<ReleaseGateCriterionDto> Criteria, List<ReleaseGateSignatoryDto> Signatories, List<ReleaseGateEventDto> Events,
    List<string> ReadinessProblems)
{
    public static ReleaseGateDto From(ReleaseGate g) => new(
        g.Id, g.Code.ToString(), g.Programme, g.Environment, g.Reference, g.Title, ReleaseGateCatalogue.Of(g.Code).Acceptance, g.Status.ToString(),
        g.Criteria.Count(c => c.Status is ReleaseCriterionStatus.Met or ReleaseCriterionStatus.NotApplicable), g.Criteria.Count,
        g.ApprovalReference, g.ApprovalRequestId, g.SubmittedByName, g.SubmittedAt, g.SignedAt, g.SignedBy, g.SignedFingerprint, g.Fingerprint(), g.Revision,
        g.Criteria.OrderBy(c => c.Order).Select(c => new ReleaseGateCriterionDto(c.Key, c.Text, c.Status.ToString(), c.EvidenceReferences, c.Note,
            c.AssessedByName, c.AssessedAt)).ToList(),
        g.CurrentSignatories().Select(s => new ReleaseGateSignatoryDto(s.Role.ToString(), ReleaseGateCatalogue.Label(s.Role), s.SignatoryName, s.Reference,
            s.SignedOn, s.RecordedByName, s.RecordedAt)).ToList(),
        g.Events.OrderByDescending(e => e.Sequence).Select(e => new ReleaseGateEventDto(e.Sequence, e.Action, e.ActorName, e.OccurredAt, e.Detail)).ToList(),
        g.ReadinessProblems().ToList());
}

/// <summary>
/// The release gates G1 to G8 (CRMS-LR-020 §3 to §10) as records: opened per programme and environment with the issue's
/// criteria, assessed against evidence, and signed by two or more people through the LR-012 approval engine.
/// <list type="number">
/// <item>One person assesses the criteria (each Met on evidence, or Not applicable with the reason); for G8 they record each
/// BOA stakeholder's sign-off; G8 also needs G1 to G7 signed for the programme.</item>
/// <item>They put the gate forward: its content is sealed as a fingerprint and an approval request is raised and submitted
/// in the engine (action <see cref="ApprovalActionType.ReleaseGateSignOff"/>, or <see cref="ApprovalActionType.ProductionActivationSignOff"/>
/// for G8), with the gate as its subject and the fingerprint as its subject reference. The engine routes it by the matrix
/// in force (by default IC checker and FC checker for G1 to G7, all four stages for G8) and refuses the raiser, a system
/// administrator, or one person signing two stages.</item>
/// <item>Once approved, anyone with access records the sign-off: the approval gate verifies the approval afresh, it is
/// claimed for this gate once, and the gate is signed only if its content still has the fingerprint the signers saw.</item>
/// </list>
/// </summary>
public class ReleaseGateService
{
    private const string GateSubject = "GATE:";

    private readonly IReleaseCertificationRepository _repo;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalRouting _routing;
    private readonly IApprovalGate _gate;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly SubmitApprovalRequestHandler _submit;
    private readonly IServicingEnvironment _environment;
    private readonly AuditService? _audit;
    private readonly TimeProvider _clock;

    public ReleaseGateService(IReleaseCertificationRepository repo, IApprovalRepository approvals, IApprovalRouting routing, IApprovalGate gate,
        IFinancialSwitches switches, IRoleRepository roles, SubmitApprovalRequestHandler submit, IServicingEnvironment environment,
        AuditService? audit = null, TimeProvider? clock = null)
    {
        _repo = repo;
        _approvals = approvals;
        _routing = routing;
        _gate = gate;
        _switches = switches;
        _roles = roles;
        _submit = submit;
        _environment = environment;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public string EnvironmentName => _environment.Name;

    private async Task<List<string>> RolesAsync(Guid userId, CancellationToken ct) =>
        (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();

    private static ApplicationResult<T> Fail<T>(string error) => ApplicationResult<T>.Failure(error);

    public async Task<ApplicationResult<List<ReleaseGateDto>>> ListAsync(string? environment, Guid userId, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Viewers))
            return Fail<List<ReleaseGateDto>>("You do not have access to release certification.");
        var gates = await _repo.ListGatesAsync(environment, ct);
        return ApplicationResult<List<ReleaseGateDto>>.Success(gates.Select(ReleaseGateDto.From).ToList());
    }

    public async Task<ApplicationResult<ReleaseGateDto>> GetAsync(Guid gateId, Guid userId, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Viewers))
            return Fail<ReleaseGateDto>("You do not have access to release certification.");
        var g = await _repo.ReadGateAsync(gateId, ct);
        return g is null ? Fail<ReleaseGateDto>("Gate not found.") : ApplicationResult<ReleaseGateDto>.Success(ReleaseGateDto.From(g));
    }

    /// <summary>Opens G1 to G8 for a programme (or ALL) in this environment; gates already open are left as they are.</summary>
    public async Task<ApplicationResult<int>> OpenGatesAsync(string? programme, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Recorders))
            return Fail<int>("You cannot open release gates.");
        var prog = ReleaseGateCatalogue.NormaliseProgramme(programme);
        var env = _environment.Name;
        var opened = 0;
        foreach (var code in Enum.GetValues<ReleaseGateCode>())
        {
            if (await _repo.FindGateAsync(code, prog, env, ct) is not null) continue;
            var g = ReleaseGate.Open(code, prog, env, userId, userName, Now);
            if (g.IsFailure) return Fail<int>(g.Error);
            await _repo.AddGateAsync(g.Value, ct);
            opened++;
        }
        if (opened > 0 && !await _repo.TrySaveAsync(ct))
            return Fail<int>("Someone opened these gates at the same moment. Reload to see them.");
        await AuditAsync($"Opened {opened} release gate(s) for {prog} in {env}.", null, prog, userId, userName, ct);
        return ApplicationResult<int>.Success(opened);
    }

    public async Task<ApplicationResult> AssessAsync(Guid gateId, string key, ReleaseCriterionStatus status, string? evidence, string? note,
        Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Recorders))
            return ApplicationResult.Failure("You cannot assess release gates.");
        var g = await _repo.GetGateAsync(gateId, ct);
        if (g is null) return ApplicationResult.Failure("Gate not found.");
        var r = g.Assess(key, status, evidence, note, userId, userName, Now);
        if (r.IsFailure) return ApplicationResult.Failure(r.Error);
        return await _repo.TrySaveAsync(ct) ? ApplicationResult.Success() : ApplicationResult.Failure("The gate changed a moment ago. Reload it.");
    }

    public async Task<ApplicationResult> RecordSignatoryAsync(Guid gateId, ReleaseSignatoryRole role, string name, string reference, DateOnly signedOn,
        Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Recorders))
            return ApplicationResult.Failure("You cannot record sign-offs.");
        var g = await _repo.GetGateAsync(gateId, ct);
        if (g is null) return ApplicationResult.Failure("Gate not found.");
        var r = g.RecordSignatory(role, name, reference, signedOn, userId, userName, Now);
        if (r.IsFailure) return ApplicationResult.Failure(r.Error);
        return await _repo.TrySaveAsync(ct) ? ApplicationResult.Success() : ApplicationResult.Failure("The gate changed a moment ago. Reload it.");
    }

    /// <summary>Puts the gate forward and raises its sign-off in the approval engine.</summary>
    public async Task<ApplicationResult<string>> PutForwardAsync(Guid gateId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Recorders))
            return Fail<string>("You cannot put a release gate forward.");
        var g = await _repo.GetGateAsync(gateId, ct);
        if (g is null) return Fail<string>("Gate not found.");
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, g.Programme, ct))
            return Fail<string>(ApprovalHandlerSteps.EngineOff);

        if (g.Code == ReleaseGateCode.G8)
        {
            var unsigned = new List<string>();
            foreach (var code in Enum.GetValues<ReleaseGateCode>().Where(c => c != ReleaseGateCode.G8))
                if (!await _repo.IsSignedAsync(code, g.Programme, g.Environment, ct)
                    && !await _repo.IsSignedAsync(code, ReleaseGateCatalogue.AllProgrammes, g.Environment, ct))
                    unsigned.Add(code.ToString());
            if (unsigned.Count > 0)
                return Fail<string>($"G8 comes last: {string.Join(", ", unsigned)} must be signed for {g.Programme} in {g.Environment} first.");
        }

        var put = g.PutForward(userId, userName, Now);
        if (put.IsFailure) return Fail<string>(put.Error);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<string>("The gate changed a moment ago. Reload it.");

        var action = g.Code == ReleaseGateCode.G8 ? ApprovalActionType.ProductionActivationSignOff : ApprovalActionType.ReleaseGateSignOff;
        var route = await _routing.RouteAsync(action, g.Programme, 0m, ct);
        if (route.IsFailure) return await UndoAsync(g, route.Error, ct);

        var draft = new ApprovalRequestDraft(action, g.Programme, g.Id, g.Reference, null, null, "NGN", 0m, g.Id.ToString(), null,
            GateSubject + put.Value,
            $"Sign off {g.Reference}: {g.Title}. {g.Criteria.Count} criteria assessed" +
            (g.Code == ReleaseGateCode.G8 ? $", {g.CurrentSignatories().Count} BOA stakeholder sign-offs recorded" : "") +
            $". Content fingerprint {put.Value}. Nothing is posted.",
            g.Id.ToString("N"), g.ApprovalKey, userId, userName);

        var request = await _approvals.GetByIdempotencyKeyAsync(g.ApprovalKey, ct);
        if (request is null)
        {
            var created = ApprovalRequest.Create(draft, route.Value, Now);
            if (created.IsFailure) return await UndoAsync(g, created.Error, ct);
            request = created.Value;
            await _approvals.AddRequestAsync(request, ct);
            if (!await _approvals.TrySaveAsync(ct))
                return await UndoAsync(g, "The sign-off request could not be saved. Try again.", ct);
            var submitted = await _submit.Handle(new SubmitApprovalRequestCommand(request.Id, userId, userName), ct);
            if (!submitted.IsSuccess) return await UndoAsync(g, submitted.Error ?? "The sign-off could not be sent.", ct);
        }

        g = (await _repo.GetGateAsync(gateId, ct))!;
        g.AttachApproval(request.Id, request.Reference, userName, Now);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<string>("The gate changed a moment ago. Reload it.");
        await AuditAsync($"Put {g.Reference} forward for sign-off as approval {request.Reference} (fingerprint {put.Value}).", g.Id, g.Reference, userId, userName, ct);
        return ApplicationResult<string>.Success(request.Reference);
    }

    private async Task<ApplicationResult<string>> UndoAsync(ReleaseGate g, string why, CancellationToken ct)
    {
        var fresh = await _repo.GetGateAsync(g.Id, ct);
        if (fresh is not null && fresh.ReturnToOpen("Not sent for sign-off: " + why, null, "Release certification", Now).IsSuccess)
            await _repo.TrySaveAsync(ct);
        return Fail<string>(why);
    }

    /// <summary>
    /// Records the sign-off once the approval is complete; if the signers turned it down or it was cancelled, the gate goes
    /// back to Open.
    /// </summary>
    public async Task<ApplicationResult<ReleaseGateDto>> RecordSignOffAsync(Guid gateId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Recorders))
            return Fail<ReleaseGateDto>("You cannot record a gate's sign-off.");
        var g = await _repo.GetGateAsync(gateId, ct);
        if (g is null) return Fail<ReleaseGateDto>("Gate not found.");
        if (g.Status != ReleaseGateStatus.AwaitingSignOff || g.ApprovalRequestId is not { } requestId)
            return Fail<ReleaseGateDto>($"The gate is {g.Status} with no sign-off in progress.");
        var approval = await _approvals.ReadRequestAsync(requestId, ct);
        if (approval is null) return Fail<ReleaseGateDto>("The sign-off request cannot be found.");

        if (approval.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Cancelled)
        {
            g.ReturnToOpen($"Approval {approval.Reference} was {approval.Status.ToString().ToLowerInvariant()}.", userId, userName, Now);
            await _repo.TrySaveAsync(ct);
            return Fail<ReleaseGateDto>($"The sign-off was {approval.Status.ToString().ToLowerInvariant()}; the gate is open again.");
        }
        if (approval.Status != ApprovalRequestStatus.Approved)
            return Fail<ReleaseGateDto>($"Approval {approval.Reference} is {approval.Status.ToString().ToLowerInvariant()}: waiting for {approval.CurrentStage?.ToString() ?? "its stages"}.");
        if (approval.SubjectReference != GateSubject + g.SubmittedFingerprint || approval.FacilityId != g.Id)
            return Fail<ReleaseGateDto>("The approval is not for this gate as it was put forward.");

        var action = g.Code == ReleaseGateCode.G8 ? ApprovalActionType.ProductionActivationSignOff : ApprovalActionType.ReleaseGateSignOff;
        var verdict = await _gate.VerifyAsync(approval.Id, approval.Version, 0m, g.Id, action, ct, g.ApprovalKey);
        if (!verdict.IsEligible)
            return Fail<ReleaseGateDto>($"The sign-off does not hold ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}");
        if (g.Fingerprint() != g.SubmittedFingerprint)
            return Fail<ReleaseGateDto>("The gate changed after it was put forward. Put it forward again.");

        var claimed = await _gate.ClaimExecutionAsync(approval.Id, approval.Version, g.ApprovalKey, ct);
        if (claimed.IsFailure) return Fail<ReleaseGateDto>(claimed.Error);

        var signedBy = string.Join("; ", approval.DecisionsOn(approval.Version).Where(d => d.IsPositive)
            .GroupBy(d => d.Stage).Select(x => x.Last()).OrderBy(d => d.Stage)
            .Select(d => $"{ApprovalRoles.Label(d.Stage)}: {d.DeciderName}"));
        g = (await _repo.GetGateAsync(gateId, ct))!;
        var signed = g.Sign(signedBy, userId, userName, Now);
        if (signed.IsFailure) return Fail<ReleaseGateDto>(signed.Error);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<ReleaseGateDto>("The gate changed a moment ago. Reload it.");
        await AuditAsync($"{g.Reference} signed through {approval.Reference} by {signedBy}.", g.Id, g.Reference, userId, userName, ct);
        return ApplicationResult<ReleaseGateDto>.Success(ReleaseGateDto.From(g));
    }

    public async Task<ApplicationResult> RevokeAsync(Guid gateId, string reason, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!CertificationRoles.Any(await RolesAsync(userId, ct), CertificationRoles.Revokers))
            return ApplicationResult.Failure("Only a risk manager, a system administrator or an IC or FC checker can revoke a sign-off.");
        var g = await _repo.GetGateAsync(gateId, ct);
        if (g is null) return ApplicationResult.Failure("Gate not found.");
        var r = g.Revoke(reason, userId, userName, Now);
        if (r.IsFailure) return ApplicationResult.Failure(r.Error);
        if (!await _repo.TrySaveAsync(ct)) return ApplicationResult.Failure("The gate changed a moment ago. Reload it.");
        await AuditAsync($"Revoked {g.Reference}: {reason}", g.Id, g.Reference, userId, userName, ct);
        return ApplicationResult.Success();
    }

    private async Task AuditAsync(string what, Guid? id, string? reference, Guid userId, string userName, CancellationToken ct)
    {
        if (_audit is null) return;
        await _audit.LogAsync(AuditAction.ConfigChange, AuditCategory.Configuration, what, nameof(ReleaseGate), id, reference,
            userId, userName, null, null, ct: ct);
    }
}
