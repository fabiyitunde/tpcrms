using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Approvals;

public record ApprovalQueueItem(
    Guid Id, string Reference, string Action, string Programme, string FacilityReference, string? BorrowerName,
    string Currency, decimal Amount, string Status, string? CurrentStage, int Version, string RequestedByName,
    DateTime RequestedAt, DateTime? SubmittedAt, string Stages);

public record MyApprovalsView(bool EngineOn, IReadOnlyList<string> MyStages, List<ApprovalQueueItem> WaitingForMe, List<ApprovalQueueItem> Mine);

/// <summary>"My approvals": what is waiting at a stage I may decide, and what I raised or decided.</summary>
public record GetMyApprovalsQuery(Guid UserId, string UserName) : IRequest<ApplicationResult<MyApprovalsView>>;

public class GetMyApprovalsHandler : IRequestHandler<GetMyApprovalsQuery, ApplicationResult<MyApprovalsView>>
{
    private readonly IApprovalRepository _repo;
    private readonly IApprovalAuthorityReader _authority;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public GetMyApprovalsHandler(IApprovalRepository repo, IApprovalAuthorityReader authority, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _authority = authority;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult<MyApprovalsView>> Handle(GetMyApprovalsQuery request, CancellationToken ct = default)
    {
        var now = ApprovalHandlerSteps.Now(_clock);
        var engineOn = await _switches.IsOnAsync(FinancialSwitchNames.ApprovalEngineEnabled, null, null, ct);
        var who = await _authority.ReadAsync(request.UserId, request.UserName, ct);

        var own = ApprovalRoles.StagesHeldForAnyAction(who.Roles);
        var acting = who.Delegations.Where(d => d.IsActiveAt(now)).ToList();
        var stages = own.Concat(acting.Select(d => ApprovalRoles.StageFor(d.Role)).OfType<ApprovalStage>()).Distinct().ToList();

        var waiting = new List<ApprovalQueueItem>();
        if (stages.Count > 0)
        {
            foreach (var r in await _repo.GetAwaitingAsync(stages, ct))
            {
                if (r.CurrentStage is not { } stage) continue;
                var canByRole = who.Roles.Contains(ApprovalRoles.RoleFor(stage, r.ActionType), StringComparer.Ordinal)
                    || acting.Any(d => d.Role == ApprovalRoles.RoleFor(stage, r.ActionType) && d.CoversProgramme(r.Programme)
                        && d.DelegatorUserId != r.RequestedByUserId);
                if (!canByRole || r.RequestedByUserId == request.UserId) continue;
                // Someone who signed another stage of it cannot take this one.
                if (r.Decisions.Any(d => (d.DeciderUserId == request.UserId || d.ActingForUserId == request.UserId) && d.Stage != stage)) continue;
                waiting.Add(Item(r));
            }
        }

        var mine = (await _repo.GetInvolvingAsync(request.UserId, 100, ct)).Select(Item).ToList();
        return ApplicationResult<MyApprovalsView>.Success(new MyApprovalsView(engineOn, stages.Select(ApprovalRoles.Label).ToList(), waiting, mine));
    }

    internal static ApprovalQueueItem Item(ApprovalRequest r) => new(
        r.Id, r.Reference, ApprovalRoles.Label(r.ActionType), r.Programme, r.FacilityReference, r.BorrowerName, r.Currency, r.Amount,
        r.Status.ToString(), r.CurrentStage is { } s ? ApprovalRoles.Label(s) : null, r.Version, r.RequestedByName, r.RequestedAt,
        r.SubmittedAt, r.StagesText());
}

// ── Detail ─────────────────────────────────────────────────────────────────────────────────────

public record ApprovalStageState(string Stage, string StageKey, string Role, string State, string? DecidedBy, DateTime? DecidedAt,
    string? Outcome, bool Carried, string? ActingFor);

public record ApprovalDecisionDto(Guid Id, int Version, string Stage, string Outcome, string DeciderName, string RoleUsed, string? ActingFor,
    string? Comment, DateTime DecidedAt, decimal Amount, string EvidenceFingerprint, bool Carried, bool CountsNow);

public record ApprovalEvidenceDto(Guid Id, string EvidenceType, string FileName, long SizeBytes, string Sha256, string UploadedByName,
    DateTime UploadedAt, int AddedInVersion, Guid? Supersedes, bool Replaced);

public record ApprovalVersionDto(int Version, decimal Amount, string Currency, string FacilityReference, string Stages, int MatrixVersion,
    bool Escalated, string EvidenceFingerprint, string? FirstAffectedStage, string Reason, string CreatedByName, DateTime CreatedAt);

public record ApprovalEventDto(int Sequence, string EventType, string FromStatus, string ToStatus, int Version, string ActorName,
    DateTime OccurredAt, string Detail);

public record ApprovalRequestDetail(
    Guid Id, string Reference, string Action, string ActionKey, string Programme, Guid FacilityId, string FacilityReference,
    string? BorrowerId, string? BorrowerName, string Currency, decimal Amount, string? SourceTransactionId,
    string? OriginalTransactionReference, string? SubjectReference, string Description, string CorrelationId,
    string RequestedByName, DateTime RequestedAt, int Version, string Status, string? CurrentStage, string? CurrentStageKey,
    int MatrixVersion, bool Escalated, decimal? EscalationThreshold, bool EvidenceRequired, DateTime? ApprovedAt,
    string? ExecutionClaimKey, bool EngineOn,
    bool IsRequester, bool IsReviewer, IReadOnlyList<string> AllowedOutcomes, string? CannotDecideReason,
    List<ApprovalStageState> Stages, List<ApprovalVersionDto> Versions, List<ApprovalDecisionDto> Decisions,
    List<ApprovalEvidenceDto> Evidence, List<ApprovalEventDto> Events);

/// <summary>
/// One request, for the detail page and for replaying its history (MC-025). Reviewers see everything;
/// an auditor or risk manager sees the request and its trail but not its files.
/// </summary>
public record GetApprovalRequestQuery(Guid RequestId, Guid UserId, string UserName) : IRequest<ApplicationResult<ApprovalRequestDetail>>;

public class GetApprovalRequestHandler : IRequestHandler<GetApprovalRequestQuery, ApplicationResult<ApprovalRequestDetail>>
{
    private readonly IApprovalRepository _repo;
    private readonly IApprovalAuthorityReader _authority;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public GetApprovalRequestHandler(IApprovalRepository repo, IApprovalAuthorityReader authority, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _authority = authority;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult<ApprovalRequestDetail>> Handle(GetApprovalRequestQuery request, CancellationToken ct = default)
    {
        var r = await _repo.ReadRequestAsync(request.RequestId, ct);
        if (r is null) return ApplicationResult<ApprovalRequestDetail>.Failure("Request not found.");
        var now = ApprovalHandlerSteps.Now(_clock);
        var who = await _authority.ReadAsync(request.UserId, request.UserName, ct);
        var reviewer = r.IsReviewer(request.UserId, who.Roles, who.Delegations, now);
        var oversight = who.Roles.Any(x => x is Roles.Auditor or Roles.RiskManager);
        if (!reviewer && !oversight)
            return ApplicationResult<ApprovalRequestDetail>.Failure("Request not found.");

        var engineOn = await _switches.IsOnAsync(FinancialSwitchNames.ApprovalEngineEnabled, r.Programme, null, ct);
        var (allowed, cannot) = WhatCanIDo(r, who, now, engineOn);

        var current = r.DecisionsOn(r.Version);
        var stages = r.RequiredStages.Select(s =>
        {
            var d = current.LastOrDefault(x => x.Stage == s);
            var state = d is not null && d.IsPositive ? "Done"
                : r.CurrentStage == s && r.IsAwaitingDecision ? "Waiting"
                : r.Status == ApprovalRequestStatus.Approved ? "Done" : "Not reached";
            return new ApprovalStageState(ApprovalRoles.Label(s), s.ToString(), ApprovalRoles.RoleFor(s, r.ActionType), state,
                d?.DeciderName, d?.DecidedAt, d?.Outcome.ToString(), d?.CarriedFromDecisionId is not null,
                d?.ActingForUserId is null ? null : "acting");
        }).ToList();

        var replaced = r.Evidence.Where(e => e.SupersedesEvidenceId is not null).Select(e => e.SupersedesEvidenceId!.Value).ToHashSet();
        var detail = new ApprovalRequestDetail(
            r.Id, r.Reference, ApprovalRoles.Label(r.ActionType), r.ActionType.ToString(), r.Programme, r.FacilityId, r.FacilityReference,
            r.BorrowerId, r.BorrowerName, r.Currency, r.Amount, r.SourceTransactionId, r.OriginalTransactionReference, r.SubjectReference,
            r.Description, r.CorrelationId, r.RequestedByName, r.RequestedAt, r.Version, r.Status.ToString(),
            r.CurrentStage is { } cs ? ApprovalRoles.Label(cs) : null, r.CurrentStage?.ToString(),
            r.MatrixVersion, r.Escalated, r.EscalationThreshold, r.EvidenceRequired, r.ApprovedAt, r.ExecutionClaimKey, engineOn,
            r.RequestedByUserId == request.UserId, reviewer, allowed, cannot, stages,
            r.Versions.OrderByDescending(v => v.Version).Select(v => new ApprovalVersionDto(v.Version, v.Amount, v.Currency, v.FacilityReference,
                string.Join(", ", v.RequiredStages.Select(ApprovalRoles.Label)), v.MatrixVersion, v.Escalated, v.EvidenceFingerprint,
                v.FirstAffectedStage is { } fa ? ApprovalRoles.Label(fa) : null, v.Reason, v.CreatedByName, v.CreatedAt)).ToList(),
            r.Decisions.OrderBy(d => d.RequestVersion).ThenBy(d => d.Stage).ThenBy(d => d.DecidedAt).Select(d => new ApprovalDecisionDto(
                d.Id, d.RequestVersion, ApprovalRoles.Label(d.Stage), d.Outcome.ToString(), d.DeciderName, d.RoleUsed,
                d.ActingForUserId is null ? null : "acting assignment", d.Comment, d.DecidedAt, d.Amount, d.EvidenceFingerprint,
                d.CarriedFromDecisionId is not null, d.RequestVersion == r.Version)).ToList(),
            // Files are listed only to the request's reviewers (EVID).
            reviewer
                ? r.Evidence.OrderBy(e => e.UploadedAt).Select(e => new ApprovalEvidenceDto(e.Id, e.EvidenceType, e.FileName, e.SizeBytes,
                    e.Sha256, e.UploadedByName, e.UploadedAt, e.AddedInVersion, e.SupersedesEvidenceId, replaced.Contains(e.Id))).ToList()
                : [],
            r.Events.OrderBy(e => e.Sequence).Select(e => new ApprovalEventDto(e.Sequence, e.EventType.ToString(), e.FromStatus.ToString(),
                e.ToStatus.ToString(), e.RequestVersion, e.ActorName, e.OccurredAt, e.Detail)).ToList());
        return ApplicationResult<ApprovalRequestDetail>.Success(detail);
    }

    /// <summary>The buttons to show. The server checks everything again when one is pressed.</summary>
    internal static (IReadOnlyList<string> Allowed, string? Reason) WhatCanIDo(ApprovalRequest r, ApprovalAuthority who, DateTime now, bool engineOn)
    {
        if (!engineOn) return ([], "The money approval engine is off.");
        if (!r.IsAwaitingDecision || r.CurrentStage is not { } stage) return ([], null);
        if (r.RequestedByUserId == who.UserId) return ([], "You raised this request, so another person must decide each stage.");
        if (r.Decisions.Any(d => (d.DeciderUserId == who.UserId || d.ActingForUserId == who.UserId) && d.Stage != stage))
            return ([], "You decided another stage of this request, so another person must decide this one.");
        var role = ApprovalRoles.RoleFor(stage, r.ActionType);
        var holds = who.Roles.Contains(role, StringComparer.Ordinal)
            || who.Delegations.Any(d => d.Role == role && d.IsActiveAt(now) && d.CoversProgramme(r.Programme));
        if (!holds) return ([], $"Waiting for someone holding the {ApprovalRoles.Label(stage)} role.");
        if (who.Limits.TryGetValue(stage, out var limit) && limit is { } max && r.Amount > max)
            return ([], $"The amount is above the {ApprovalRoles.Label(stage)} limit of {r.Currency} {max:N2}.");
        IReadOnlyList<string> outcomes = ApprovalRoles.IsMaker(stage)
            ? r.RequiredStages.Count < ApprovalRoles.AllStages.Count
                ? ["Recommend", "Return", "Escalate"]
                : ["Recommend", "Return"]
            : ["Approve", "Reject", "Return"];
        return (outcomes, null);
    }
}

// ── Evidence file ──────────────────────────────────────────────────────────────────────────────

public record ApprovalEvidenceFile(byte[] Content, string FileName, string ContentType);

/// <summary>
/// One evidence file, for a reviewer of its request only (EVID). The bytes are fingerprinted again on
/// the way out; a file that no longer matches what was uploaded is refused, not served.
/// </summary>
public record GetApprovalEvidenceFileQuery(Guid EvidenceId, Guid UserId) : IRequest<ApplicationResult<ApprovalEvidenceFile>>;

public class GetApprovalEvidenceFileHandler : IRequestHandler<GetApprovalEvidenceFileQuery, ApplicationResult<ApprovalEvidenceFile>>
{
    private readonly IApprovalRepository _repo;
    private readonly IApprovalAuthorityReader _authority;
    private readonly IFileStorageService _storage;
    private readonly TimeProvider? _clock;

    public GetApprovalEvidenceFileHandler(IApprovalRepository repo, IApprovalAuthorityReader authority, IFileStorageService storage, TimeProvider? clock = null)
    {
        _repo = repo;
        _authority = authority;
        _storage = storage;
        _clock = clock;
    }

    public async Task<ApplicationResult<ApprovalEvidenceFile>> Handle(GetApprovalEvidenceFileQuery request, CancellationToken ct = default)
    {
        var evidence = await _repo.GetEvidenceAsync(request.EvidenceId, ct);
        if (evidence is null) return ApplicationResult<ApprovalEvidenceFile>.Failure("Not found.");
        var r = await _repo.ReadRequestAsync(evidence.ApprovalRequestId, ct);
        if (r is null) return ApplicationResult<ApprovalEvidenceFile>.Failure("Not found.");
        var who = await _authority.ReadAsync(request.UserId, "", ct);
        if (!r.IsReviewer(request.UserId, who.Roles, who.Delegations, ApprovalHandlerSteps.Now(_clock)))
            return ApplicationResult<ApprovalEvidenceFile>.Failure("Not found.");

        var bytes = await _storage.DownloadAsync(evidence.StoragePath, ct);
        if (ApprovalEvidence.HashOf(bytes) != evidence.Sha256)
            return ApplicationResult<ApprovalEvidenceFile>.Failure(
                "The stored file no longer matches the one uploaded (its fingerprint has changed). It is not shown; report this to Internal Control.");
        return ApplicationResult<ApprovalEvidenceFile>.Success(new(bytes, evidence.FileName, evidence.ContentType));
    }
}

// ── The portal's read of the matrix ────────────────────────────────────────────────────────────

/// <summary>What the portal reads for one of its money steps (A1): which CRMS stages it needs.</summary>
/// <param name="Stages">The stages in order, by name (InternalControlMaker, InternalControlChecker,
/// FinancialControlMaker, FinancialControlChecker). Empty when no manual approval is needed.</param>
/// <param name="ManualApprovalRequired">False only for automatic core banking collections under the
/// matrix in force: those are checked by reconciliation.</param>
/// <param name="EscalationThreshold">Above this amount, fewer than four stages become four. Null while
/// BOA has not set it.</param>
public record PortalApprovalStagesDto(
    string Action,
    string Programme,
    decimal Amount,
    IReadOnlyList<string> Stages,
    bool ManualApprovalRequired,
    bool Escalated,
    decimal? EscalationThreshold,
    int MatrixVersion,
    bool EvidenceRequired);

public enum PortalApprovalStagesRefusal { None, NotEnabled, Invalid }

public record PortalApprovalStagesResult(PortalApprovalStagesDto? Data, PortalApprovalStagesRefusal Refusal, string? Message);

public record GetPortalApprovalStagesQuery(string Action, string Programme, decimal Amount) : IRequest<PortalApprovalStagesResult>;

public class GetPortalApprovalStagesHandler : IRequestHandler<GetPortalApprovalStagesQuery, PortalApprovalStagesResult>
{
    private readonly IApprovalRouting _routing;
    private readonly IFinancialSwitches _switches;

    public GetPortalApprovalStagesHandler(IApprovalRouting routing, IFinancialSwitches switches)
    {
        _routing = routing;
        _switches = switches;
    }

    public async Task<PortalApprovalStagesResult> Handle(GetPortalApprovalStagesQuery request, CancellationToken ct = default)
    {
        if (!Enum.TryParse<ApprovalActionType>(request.Action?.Replace("_", ""), ignoreCase: true, out var action)
            || !Enum.IsDefined(action) || int.TryParse(request.Action, out _))
            return new(null, PortalApprovalStagesRefusal.Invalid,
                $"Unknown action. Use one of: {string.Join(", ", Enum.GetNames<ApprovalActionType>())}.");
        var programme = ApprovalRoles.NormaliseProgramme(request.Programme);
        if (programme is null)
            return new(null, PortalApprovalStagesRefusal.Invalid, "The programme is required.");
        if (request.Amount < 0)
            return new(null, PortalApprovalStagesRefusal.Invalid, "The amount cannot be negative.");
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, programme, ct))
            return new(null, PortalApprovalStagesRefusal.NotEnabled, "The money approval engine is not enabled for this programme.");

        var route = await _routing.RouteAsync(action, programme, request.Amount, ct);
        if (route.IsFailure)
            return new(null, PortalApprovalStagesRefusal.Invalid, route.Error);
        var v = route.Value;
        return new(new PortalApprovalStagesDto(action.ToString(), programme, request.Amount, v.Stages.Select(s => s.ToString()).ToList(),
            v.Stages.Count > 0, v.Escalated, v.EscalationThreshold, v.MatrixVersion, v.EvidenceRequired), PortalApprovalStagesRefusal.None, null);
    }
}
