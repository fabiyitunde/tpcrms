using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Approvals;

/// <summary>Shared steps of the request handlers: the switch, the clock and the save.</summary>
public static class ApprovalHandlerSteps
{
    public const string EngineOff =
        "The money approval engine is off. Nothing can be raised or decided until two people turn it on in Admin > Financial Controls.";

    public const string SaveConflict =
        "Someone else changed this request a moment ago. Reload it and check it again.";

    public static Task<bool> EngineOnAsync(IFinancialSwitches switches, string? programme, CancellationToken ct) =>
        switches.IsOnAsync(FinancialSwitchNames.ApprovalEngineEnabled, programme, null, ct);

    public static DateTime Now(TimeProvider? clock) => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
}

// ── Raise ──────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Raises a money action for approval (§5 stage 1). The originating workflow passes its own key: the
/// same key with the same content gives the first request back (MC-019); the same key with different
/// content is refused. Programme comes from the loan; a programme named that differs is refused (MC-021).
/// </summary>
public record CreateApprovalRequestCommand(
    ApprovalActionType Action,
    Guid? FacilityId,
    string? FacilityReference,
    decimal Amount,
    string Description,
    Guid UserId,
    string UserName,
    string? Programme = null,
    string? SourceTransactionId = null,
    string? OriginalTransactionReference = null,
    string? SubjectReference = null,
    string? CorrelationId = null,
    string? IdempotencyKey = null) : IRequest<ApplicationResult<CreateApprovalRequestResult>>;

public record CreateApprovalRequestResult(Guid Id, string Reference, bool AlreadyExisted);

public class CreateApprovalRequestHandler : IRequestHandler<CreateApprovalRequestCommand, ApplicationResult<CreateApprovalRequestResult>>
{
    private readonly IApprovalRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRouting _routing;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public CreateApprovalRequestHandler(IApprovalRepository repo, ICreditFacilityRepository facilities, IApprovalRouting routing,
        IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _routing = routing;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult<CreateApprovalRequestResult>> Handle(CreateApprovalRequestCommand request, CancellationToken ct = default)
    {
        var facility = request.FacilityId is { } id && id != Guid.Empty
            ? await _facilities.GetByIdAsync(id, ct)
            : string.IsNullOrWhiteSpace(request.FacilityReference) ? null : await _facilities.GetByReferenceAsync(request.FacilityReference.Trim(), ct);
        if (facility is null)
            return ApplicationResult<CreateApprovalRequestResult>.Failure("No loan was found with that reference.");

        var programme = ApprovalProgrammes.Of(facility);
        if (ApprovalRoles.NormaliseProgramme(request.Programme) is { } claimed && claimed != programme)
            return ApplicationResult<CreateApprovalRequestResult>.Failure(
                $"That loan belongs to the {programme} programme, not {claimed}. A request cannot cross programmes.");
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, programme, ct))
            return ApplicationResult<CreateApprovalRequestResult>.Failure(ApprovalHandlerSteps.EngineOff);

        var draft = new ApprovalRequestDraft(request.Action, programme, facility.Id, facility.FacilityReference,
            facility.BorrowerPartyId, facility.BorrowerPartyName, facility.Currency, request.Amount, request.SourceTransactionId,
            request.OriginalTransactionReference, request.SubjectReference, request.Description, request.CorrelationId ?? "",
            string.IsNullOrWhiteSpace(request.IdempotencyKey) ? $"CRMS-{Guid.NewGuid():N}" : request.IdempotencyKey.Trim(),
            request.UserId, request.UserName);

        var existing = await _repo.GetByIdempotencyKeyAsync(draft.IdempotencyKey, ct);
        if (existing is not null)
            return Same(existing, draft);

        var route = await _routing.RouteAsync(request.Action, programme, request.Amount, ct);
        if (route.IsFailure)
            return ApplicationResult<CreateApprovalRequestResult>.Failure(route.Error);
        var created = ApprovalRequest.Create(draft, route.Value, ApprovalHandlerSteps.Now(_clock));
        if (created.IsFailure)
            return ApplicationResult<CreateApprovalRequestResult>.Failure(created.Error);

        await _repo.AddRequestAsync(created.Value, ct);
        if (await _repo.TrySaveAsync(ct))
            return ApplicationResult<CreateApprovalRequestResult>.Success(new(created.Value.Id, created.Value.Reference, false));

        // The unique key: another raise with the same key landed first.
        var winner = await _repo.GetByIdempotencyKeyAsync(draft.IdempotencyKey, ct);
        return winner is null
            ? ApplicationResult<CreateApprovalRequestResult>.Failure("The request could not be saved. Try again.")
            : Same(winner, draft);
    }

    private static ApplicationResult<CreateApprovalRequestResult> Same(ApprovalRequest existing, ApprovalRequestDraft draft) =>
        existing.IsSameAs(draft)
            ? ApplicationResult<CreateApprovalRequestResult>.Success(new(existing.Id, existing.Reference, true))
            : ApplicationResult<CreateApprovalRequestResult>.Failure(
                $"That key was already used for a different request ({existing.Reference}). Nothing new was raised.");
}

// ── Submit, resubmit, amend, evidence, cancel ─────────────────────────────────────────────────

public record SubmitApprovalRequestCommand(Guid RequestId, Guid UserId, string UserName) : IRequest<ApplicationResult>;

public class SubmitApprovalRequestHandler : IRequestHandler<SubmitApprovalRequestCommand, ApplicationResult>
{
    private readonly IApprovalRepository _repo;
    private readonly IApprovalRouting _routing;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public SubmitApprovalRequestHandler(IApprovalRepository repo, IApprovalRouting routing, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _routing = routing;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(SubmitApprovalRequestCommand request, CancellationToken ct = default)
    {
        var r = await _repo.GetRequestAsync(request.RequestId, ct);
        if (r is null) return ApplicationResult.Failure("Request not found.");
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, r.Programme, ct))
            return ApplicationResult.Failure(ApprovalHandlerSteps.EngineOff);
        var route = await _routing.RouteAsync(r.ActionType, r.Programme, r.Amount, ct);
        if (route.IsFailure) return ApplicationResult.Failure(route.Error);

        var now = ApprovalHandlerSteps.Now(_clock);
        var result = r.Status == ApprovalRequestStatus.Returned
            ? r.Resubmit(request.UserId, request.UserName, route.Value, now)
            : r.Submit(request.UserId, request.UserName, route.Value, now);
        if (result.IsFailure) return ApplicationResult.Failure(result.Error);
        return await _repo.TrySaveAsync(ct) ? ApplicationResult.Success() : ApplicationResult.Failure(ApprovalHandlerSteps.SaveConflict);
    }
}

public record AmendApprovalRequestCommand(
    Guid RequestId, decimal Amount, string FacilityReference, string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult>;

public class AmendApprovalRequestHandler : IRequestHandler<AmendApprovalRequestCommand, ApplicationResult>
{
    private readonly IApprovalRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRouting _routing;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public AmendApprovalRequestHandler(IApprovalRepository repo, ICreditFacilityRepository facilities, IApprovalRouting routing,
        IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _routing = routing;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(AmendApprovalRequestCommand request, CancellationToken ct = default)
    {
        var r = await _repo.GetRequestAsync(request.RequestId, ct);
        if (r is null) return ApplicationResult.Failure("Request not found.");
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, r.Programme, ct))
            return ApplicationResult.Failure(ApprovalHandlerSteps.EngineOff);

        var facility = await _facilities.GetByReferenceAsync(request.FacilityReference?.Trim() ?? "", ct);
        if (facility is null) return ApplicationResult.Failure("No loan was found with that reference.");
        if (ApprovalProgrammes.Of(facility) != r.Programme)
            return ApplicationResult.Failure($"That loan belongs to the {ApprovalProgrammes.Of(facility)} programme. A request cannot move to another programme.");

        var route = await _routing.RouteAsync(r.ActionType, r.Programme, request.Amount, ct);
        if (route.IsFailure) return ApplicationResult.Failure(route.Error);
        var result = r.Amend(request.Amount, facility.Id, facility.FacilityReference, facility.BorrowerPartyId, facility.BorrowerPartyName,
            facility.Currency, request.Reason, request.UserId, request.UserName, route.Value, ApprovalHandlerSteps.Now(_clock));
        if (result.IsFailure) return ApplicationResult.Failure(result.Error);
        return await _repo.TrySaveAsync(ct) ? ApplicationResult.Success() : ApplicationResult.Failure(ApprovalHandlerSteps.SaveConflict);
    }
}

/// <summary>Uploads a file to a request: fingerprinted with SHA-256 from the bytes received, then stored.</summary>
public record AddApprovalEvidenceCommand(
    Guid RequestId, string EvidenceType, string FileName, string ContentType, byte[] Content, Guid? SupersedesEvidenceId,
    Guid UserId, string UserName) : IRequest<ApplicationResult<Guid>>;

public class AddApprovalEvidenceHandler : IRequestHandler<AddApprovalEvidenceCommand, ApplicationResult<Guid>>
{
    public const long MaxBytes = 20 * 1024 * 1024;
    public const string Container = "approval-evidence";

    private readonly IApprovalRepository _repo;
    private readonly IApprovalRouting _routing;
    private readonly IFinancialSwitches _switches;
    private readonly IFileStorageService _storage;
    private readonly ILogger<AddApprovalEvidenceHandler> _logger;
    private readonly TimeProvider? _clock;

    public AddApprovalEvidenceHandler(IApprovalRepository repo, IApprovalRouting routing, IFinancialSwitches switches,
        IFileStorageService storage, ILogger<AddApprovalEvidenceHandler> logger, TimeProvider? clock = null)
    {
        _repo = repo;
        _routing = routing;
        _switches = switches;
        _storage = storage;
        _logger = logger;
        _clock = clock;
    }

    public async Task<ApplicationResult<Guid>> Handle(AddApprovalEvidenceCommand request, CancellationToken ct = default)
    {
        if (request.Content is null || request.Content.Length == 0)
            return ApplicationResult<Guid>.Failure("The file is empty.");
        if (request.Content.Length > MaxBytes)
            return ApplicationResult<Guid>.Failure("The file is larger than 20 MB.");

        var r = await _repo.GetRequestAsync(request.RequestId, ct);
        if (r is null) return ApplicationResult<Guid>.Failure("Request not found.");
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, r.Programme, ct))
            return ApplicationResult<Guid>.Failure(ApprovalHandlerSteps.EngineOff);
        if (request.UserId != r.RequestedByUserId)
            return ApplicationResult<Guid>.Failure("Only the person who raised the request can add evidence to it.");
        var route = await _routing.RouteAsync(r.ActionType, r.Programme, r.Amount, ct);
        if (route.IsFailure) return ApplicationResult<Guid>.Failure(route.Error);

        // The fingerprint is taken from the bytes as received, before they go anywhere.
        var sha = ApprovalEvidence.HashOf(request.Content);
        var safeName = Path.GetFileName(request.FileName ?? "evidence");
        var path = await _storage.UploadAsync(Container, $"{r.Id:N}/{Guid.NewGuid():N}-{safeName}", request.Content,
            string.IsNullOrWhiteSpace(request.ContentType) ? "application/octet-stream" : request.ContentType, ct);

        var added = r.AddEvidence(request.EvidenceType, safeName, request.ContentType, request.Content.LongLength, path, sha,
            request.SupersedesEvidenceId, request.UserId, request.UserName, route.Value, ApprovalHandlerSteps.Now(_clock));
        if (added.IsFailure) return ApplicationResult<Guid>.Failure(added.Error);
        if (!await _repo.TrySaveAsync(ct))
        {
            _logger.LogWarning("Approval evidence for {Reference} stored at {Path} but not recorded: the request changed underneath.", r.Reference, path);
            return ApplicationResult<Guid>.Failure(ApprovalHandlerSteps.SaveConflict);
        }
        return ApplicationResult<Guid>.Success(added.Value.Id);
    }
}

public record CancelApprovalRequestCommand(Guid RequestId, string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult>;

public class CancelApprovalRequestHandler : IRequestHandler<CancelApprovalRequestCommand, ApplicationResult>
{
    private readonly IApprovalRepository _repo;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public CancelApprovalRequestHandler(IApprovalRepository repo, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(CancelApprovalRequestCommand request, CancellationToken ct = default)
    {
        var r = await _repo.GetRequestAsync(request.RequestId, ct);
        if (r is null) return ApplicationResult.Failure("Request not found.");
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, r.Programme, ct))
            return ApplicationResult.Failure(ApprovalHandlerSteps.EngineOff);
        var result = r.Cancel(request.UserId, request.UserName, request.Reason, ApprovalHandlerSteps.Now(_clock));
        if (result.IsFailure) return ApplicationResult.Failure(result.Error);
        return await _repo.TrySaveAsync(ct) ? ApplicationResult.Success() : ApplicationResult.Failure(ApprovalHandlerSteps.SaveConflict);
    }
}

// ── Decide ─────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// One stage's decision. The decider's roles, acting assignments and limits are read from the database
/// here, at the moment of deciding, never taken from the page (SOD-004, SOD-005).
/// </summary>
public record DecideApprovalCommand(
    Guid RequestId, ApprovalStage Stage, ApprovalDecisionOutcome Outcome, int ExpectedVersion, string? Comment,
    Guid UserId, string UserName) : IRequest<ApplicationResult>;

public class DecideApprovalHandler : IRequestHandler<DecideApprovalCommand, ApplicationResult>
{
    private readonly IApprovalRepository _repo;
    private readonly IApprovalRouting _routing;
    private readonly IApprovalAuthorityReader _authority;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider? _clock;

    public DecideApprovalHandler(IApprovalRepository repo, IApprovalRouting routing, IApprovalAuthorityReader authority,
        IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _routing = routing;
        _authority = authority;
        _switches = switches;
        _clock = clock;
    }

    public async Task<ApplicationResult> Handle(DecideApprovalCommand request, CancellationToken ct = default)
    {
        var r = await _repo.GetRequestAsync(request.RequestId, ct);
        if (r is null) return ApplicationResult.Failure("Request not found.");
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, r.Programme, ct))
            return ApplicationResult.Failure(ApprovalHandlerSteps.EngineOff);

        var who = await _authority.ReadAsync(request.UserId, request.UserName, ct);
        ApprovalRoute? escalation = null;
        if (request.Outcome == ApprovalDecisionOutcome.Escalate)
        {
            var route = await _routing.RouteAsync(r.ActionType, r.Programme, r.Amount, ct);
            if (route.IsFailure) return ApplicationResult.Failure(route.Error);
            escalation = route.Value;
        }

        var decided = r.Decide(request.Stage, request.Outcome, request.ExpectedVersion, request.Comment, who, escalation,
            ApprovalHandlerSteps.Now(_clock));
        if (decided.IsFailure) return ApplicationResult.Failure(decided.Error);
        // Two people deciding the same stage at once both read the same revision; only the first lands (MC-018).
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult.Success()
            : ApplicationResult.Failure("Someone else decided this request a moment ago. Reload it to see where it is now.");
    }
}
