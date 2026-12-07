using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing;

// CRMS-LR-004 GOV, AM-023, AM-024: schedule amendments. One person asks, a different person approves, core
// banking carries it out through its reschedule API, and the new schedule is read back into a new version.

/// <summary>
/// The approval seam for schedule amendments: who may ask, and who may decide. Today it is the CRMS's
/// maker-checker by user id with the roles in <see cref="ScheduleAmendmentRoles"/>; when the LR-012 approval
/// engine is merged it replaces this implementation and nothing else changes. Both checks read the person's
/// roles from the database, never from what a page says, and there is no administrator bypass.
/// </summary>
public interface IScheduleAmendmentApproval
{
    Task<(bool Allowed, IReadOnlyList<string> Roles, string? Refusal)> CanRequestAsync(Guid userId, CancellationToken ct = default);
    Task<(bool Allowed, IReadOnlyList<string> Roles, string? Refusal)> CanDecideAsync(ScheduleAmendmentRequest request, Guid userId,
        CancellationToken ct = default);
}

public class ScheduleAmendmentApproval : IScheduleAmendmentApproval
{
    private readonly IRoleRepository _roles;

    public ScheduleAmendmentApproval(IRoleRepository roles) => _roles = roles;

    public async Task<(bool Allowed, IReadOnlyList<string> Roles, string? Refusal)> CanRequestAsync(Guid userId, CancellationToken ct = default)
    {
        var roles = await RolesAsync(userId, ct);
        return ScheduleAmendmentRoles.CanRequest(roles)
            ? (true, roles, null)
            : (false, roles, "Only a credit officer, risk manager, GM Finance or final approver can request a schedule change.");
    }

    public async Task<(bool Allowed, IReadOnlyList<string> Roles, string? Refusal)> CanDecideAsync(ScheduleAmendmentRequest request, Guid userId,
        CancellationToken ct = default)
    {
        var roles = await RolesAsync(userId, ct);
        if (userId == request.RequestedByUserId)
            return (false, roles, "The person who asked for a schedule change cannot approve it. A second person must decide.");
        return ScheduleAmendmentRoles.CanDecide(roles)
            ? (true, roles, null)
            : (false, roles, "Only a risk manager, GM Finance or final approver can decide a schedule change.");
    }

    private async Task<IReadOnlyList<string>> RolesAsync(Guid userId, CancellationToken ct) =>
        userId == Guid.Empty ? [] : (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();
}

public record ScheduleAmendmentDto(
    Guid Id,
    string Reference,
    Guid FacilityId,
    string FacilityReference,
    string Kind,
    string Status,
    int? BasedOnVersionNumber,
    DateOnly? RescheduleFromDate,
    int? GraceOnPrincipal,
    int? GraceOnInterest,
    int? ExtraTerms,
    decimal? NewInterestRate,
    DateOnly? AdjustedDueDate,
    Guid? HeldVersionId,
    string Reason,
    string ApprovalReference,
    string RequestedByName,
    DateTime RequestedAt,
    string? DecidedByName,
    DateTime? DecidedAt,
    string? DecisionNote,
    long? CbsRescheduleRequestId,
    Guid? ResultVersionId,
    string? LastError,
    int RowVersion,
    IReadOnlyList<ScheduleAmendmentStepDto> Steps)
{
    public static ScheduleAmendmentDto From(ScheduleAmendmentRequest r) => new(
        r.Id, r.Reference, r.FacilityId, r.FacilityReference, r.Kind.ToString(), r.Status.ToString(), r.BasedOnVersionNumber,
        r.RescheduleFromDate, r.GraceOnPrincipal, r.GraceOnInterest, r.ExtraTerms, r.NewInterestRate, r.AdjustedDueDate, r.HeldVersionId,
        r.Reason, r.ApprovalReference, r.RequestedByName, r.RequestedAt, r.DecidedByName, r.DecidedAt, r.DecisionNote,
        r.CbsRescheduleRequestId, r.ResultVersionId, r.LastError, r.RowVersion,
        r.Steps.OrderBy(s => s.Sequence).Select(s => new ScheduleAmendmentStepDto(s.Sequence, s.Action.ToString(), s.ActorName, s.Note, s.OccurredAt)).ToList());
}

public record ScheduleAmendmentStepDto(int Sequence, string Action, string Actor, string? Note, DateTime OccurredAt);

/// <summary>Asks for a schedule change (the maker step). Nothing reaches core banking until a second person approves.</summary>
public record RequestScheduleAmendmentCommand(
    Guid FacilityId,
    ScheduleAmendmentKind Kind,
    ScheduleAmendmentTerms Terms,
    string Reason,
    string ApprovalReference,
    Guid UserId,
    string UserName,
    string? IpAddress = null) : IRequest<ApplicationResult<ScheduleAmendmentDto>>;

public record ApproveScheduleAmendmentCommand(Guid RequestId, Guid UserId, string UserName, string? Note = null, int? ExpectedRowVersion = null,
    string? IpAddress = null) : IRequest<ApplicationResult<ScheduleAmendmentDto>>;

public record RejectScheduleAmendmentCommand(Guid RequestId, Guid UserId, string UserName, string Reason, int? ExpectedRowVersion = null,
    string? IpAddress = null) : IRequest<ApplicationResult<ScheduleAmendmentDto>>;

public record WithdrawScheduleAmendmentCommand(Guid RequestId, Guid UserId, string UserName, string? IpAddress = null)
    : IRequest<ApplicationResult<ScheduleAmendmentDto>>;

/// <summary>Finishes an approved amendment whose core banking step failed or whose answer was lost: looks the
/// request up in core banking first, and never sends a second one when the first exists.</summary>
public record RetryScheduleAmendmentCommand(Guid RequestId, Guid UserId, string UserName, string? IpAddress = null)
    : IRequest<ApplicationResult<ScheduleAmendmentDto>>;

public record GetScheduleAmendmentsQuery(Guid FacilityId) : IRequest<ApplicationResult<List<ScheduleAmendmentDto>>>;

public class RequestScheduleAmendmentHandler : IRequestHandler<RequestScheduleAmendmentCommand, ApplicationResult<ScheduleAmendmentDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IScheduleVersionRepository _versions;
    private readonly IScheduleAmendmentApproval _approval;
    private readonly IFinancialSwitches _switches;
    private readonly AuditService _audit;

    public RequestScheduleAmendmentHandler(ICreditFacilityRepository facilities, IScheduleVersionRepository versions,
        IScheduleAmendmentApproval approval, IFinancialSwitches switches, AuditService audit)
    {
        _facilities = facilities;
        _versions = versions;
        _approval = approval;
        _switches = switches;
        _audit = audit;
    }

    public async Task<ApplicationResult<ScheduleAmendmentDto>> Handle(RequestScheduleAmendmentCommand request, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        if (facility is null)
            return ApplicationResult<ScheduleAmendmentDto>.Failure("Facility not found.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ScheduleVersionsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return ApplicationResult<ScheduleAmendmentDto>.Failure("Schedule versions are not switched on for this loan, so its schedule cannot be changed from the CRMS.");

        var (allowed, roles, refusal) = await _approval.CanRequestAsync(request.UserId, ct);
        if (!allowed)
            return ApplicationResult<ScheduleAmendmentDto>.Failure(refusal!);

        if ((await _versions.GetAmendmentsAsync(facility.Id, ct)).Any(a => a.IsOpen))
            return ApplicationResult<ScheduleAmendmentDto>.Failure("Another schedule change for this loan is still open. Finish or withdraw it first.");

        var active = await _versions.GetActiveAsync(facility.Id, ct);
        if (request.Kind == ScheduleAmendmentKind.AdoptCoreBankingSchedule)
        {
            var held = request.Terms.HeldVersionId is { } id ? await _versions.GetByIdAsync(id, ct) : null;
            // A version of another facility is never adopted here, whoever asks (AM-028).
            if (held is null || held.FacilityId != facility.Id)
                return ApplicationResult<ScheduleAmendmentDto>.Failure("That schedule version does not belong to this loan.");
            if (held.Status != ScheduleVersionStatus.Held)
                return ApplicationResult<ScheduleAmendmentDto>.Failure("Only a held schedule version can be adopted.");
        }

        var created = ScheduleAmendmentRequest.Request(facility, active, request.Kind, request.Terms, request.Reason, request.ApprovalReference,
            request.UserId, request.UserName, roles, DateTime.UtcNow);
        if (created.IsFailure)
            return ApplicationResult<ScheduleAmendmentDto>.Failure(created.Error);

        await _versions.AddAmendmentAsync(created.Value, ct);
        if (!await _versions.TrySaveAsync(ct))
            return ApplicationResult<ScheduleAmendmentDto>.Failure("The schedule changed at the same moment. Reload and try again.");

        await _audit.LogAsync(AuditAction.Create, AuditCategory.LoanApplication,
            $"Asked for a schedule change ({request.Kind}) on {facility.FacilityReference}: {created.Value.Reference}.",
            nameof(ScheduleAmendmentRequest), created.Value.Id, created.Value.Reference, request.UserId, request.UserName,
            string.Join(",", roles), request.IpAddress, newValues: request.Terms, ct: ct);
        return ApplicationResult<ScheduleAmendmentDto>.Success(ScheduleAmendmentDto.From(created.Value));
    }
}

public class ApproveScheduleAmendmentHandler : IRequestHandler<ApproveScheduleAmendmentCommand, ApplicationResult<ScheduleAmendmentDto>>
{
    private readonly IScheduleVersionRepository _versions;
    private readonly IScheduleAmendmentApproval _approval;
    private readonly ScheduleAmendmentExecutor _executor;
    private readonly AuditService _audit;

    public ApproveScheduleAmendmentHandler(IScheduleVersionRepository versions, IScheduleAmendmentApproval approval,
        ScheduleAmendmentExecutor executor, AuditService audit)
    {
        _versions = versions;
        _approval = approval;
        _executor = executor;
        _audit = audit;
    }

    public async Task<ApplicationResult<ScheduleAmendmentDto>> Handle(ApproveScheduleAmendmentCommand request, CancellationToken ct = default)
    {
        var amendment = await _versions.GetAmendmentAsync(request.RequestId, ct);
        if (amendment is null)
            return ApplicationResult<ScheduleAmendmentDto>.Failure("Schedule change request not found.");

        var (allowed, roles, refusal) = await _approval.CanDecideAsync(amendment, request.UserId, ct);
        if (!allowed)
            return ApplicationResult<ScheduleAmendmentDto>.Failure(refusal!);

        var active = await _versions.GetActiveAsync(amendment.FacilityId, ct);
        var approved = amendment.Approve(request.UserId, request.UserName, roles, active, request.Note, DateTime.UtcNow, request.ExpectedRowVersion);
        if (approved.IsFailure)
            return ApplicationResult<ScheduleAmendmentDto>.Failure(approved.Error);
        // The row version is the concurrency token: a second approval racing this one lands nothing.
        if (!await _versions.TrySaveAsync(ct))
            return ApplicationResult<ScheduleAmendmentDto>.Failure("This request was decided by someone else a moment ago. Reload to see it as it is now.");

        await _audit.LogAsync(AuditAction.Approve, AuditCategory.LoanApplication,
            $"Approved schedule change {amendment.Reference} on {amendment.FacilityReference}.",
            nameof(ScheduleAmendmentRequest), amendment.Id, amendment.Reference, request.UserId, request.UserName, string.Join(",", roles),
            request.IpAddress, newValues: new { amendment.Kind, amendment.ApprovalReference, request.Note }, ct: ct);

        var outcome = await _executor.ExecuteAsync(amendment, ct);
        // The executor may have re-read the request after a lost race; answer with it as it now stands.
        var latest = await _versions.GetAmendmentAsync(amendment.Id, ct) ?? amendment;
        return outcome.IsSuccess
            ? ApplicationResult<ScheduleAmendmentDto>.Success(ScheduleAmendmentDto.From(latest))
            : ApplicationResult<ScheduleAmendmentDto>.Failure($"Approved, but not yet applied: {outcome.Error}");
    }
}

public class RejectScheduleAmendmentHandler : IRequestHandler<RejectScheduleAmendmentCommand, ApplicationResult<ScheduleAmendmentDto>>
{
    private readonly IScheduleVersionRepository _versions;
    private readonly IScheduleAmendmentApproval _approval;
    private readonly AuditService _audit;

    public RejectScheduleAmendmentHandler(IScheduleVersionRepository versions, IScheduleAmendmentApproval approval, AuditService audit)
    {
        _versions = versions;
        _approval = approval;
        _audit = audit;
    }

    public async Task<ApplicationResult<ScheduleAmendmentDto>> Handle(RejectScheduleAmendmentCommand request, CancellationToken ct = default)
    {
        var amendment = await _versions.GetAmendmentAsync(request.RequestId, ct);
        if (amendment is null)
            return ApplicationResult<ScheduleAmendmentDto>.Failure("Schedule change request not found.");
        var (_, roles, _) = await _approval.CanDecideAsync(amendment, request.UserId, ct);
        var rejected = amendment.Reject(request.UserId, request.UserName, roles, request.Reason, DateTime.UtcNow, request.ExpectedRowVersion);
        if (rejected.IsFailure)
            return ApplicationResult<ScheduleAmendmentDto>.Failure(rejected.Error);
        if (!await _versions.TrySaveAsync(ct))
            return ApplicationResult<ScheduleAmendmentDto>.Failure("This request was decided by someone else a moment ago. Reload to see it as it is now.");

        await _audit.LogAsync(AuditAction.Reject, AuditCategory.LoanApplication,
            $"Rejected schedule change {amendment.Reference} on {amendment.FacilityReference}. The active schedule is unchanged.",
            nameof(ScheduleAmendmentRequest), amendment.Id, amendment.Reference, request.UserId, request.UserName, string.Join(",", roles),
            request.IpAddress, newValues: new { request.Reason }, ct: ct);
        return ApplicationResult<ScheduleAmendmentDto>.Success(ScheduleAmendmentDto.From(amendment));
    }
}

public class WithdrawScheduleAmendmentHandler : IRequestHandler<WithdrawScheduleAmendmentCommand, ApplicationResult<ScheduleAmendmentDto>>
{
    private readonly IScheduleVersionRepository _versions;
    private readonly AuditService _audit;

    public WithdrawScheduleAmendmentHandler(IScheduleVersionRepository versions, AuditService audit)
    {
        _versions = versions;
        _audit = audit;
    }

    public async Task<ApplicationResult<ScheduleAmendmentDto>> Handle(WithdrawScheduleAmendmentCommand request, CancellationToken ct = default)
    {
        var amendment = await _versions.GetAmendmentAsync(request.RequestId, ct);
        if (amendment is null)
            return ApplicationResult<ScheduleAmendmentDto>.Failure("Schedule change request not found.");
        var withdrawn = amendment.Withdraw(request.UserId, request.UserName, DateTime.UtcNow);
        if (withdrawn.IsFailure)
            return ApplicationResult<ScheduleAmendmentDto>.Failure(withdrawn.Error);
        if (!await _versions.TrySaveAsync(ct))
            return ApplicationResult<ScheduleAmendmentDto>.Failure("This request was decided by someone else a moment ago. Reload to see it as it is now.");
        await _audit.LogAsync(AuditAction.Update, AuditCategory.LoanApplication,
            $"Withdrew schedule change {amendment.Reference} on {amendment.FacilityReference}.",
            nameof(ScheduleAmendmentRequest), amendment.Id, amendment.Reference, request.UserId, request.UserName, null, request.IpAddress, ct: ct);
        return ApplicationResult<ScheduleAmendmentDto>.Success(ScheduleAmendmentDto.From(amendment));
    }
}

public class RetryScheduleAmendmentHandler : IRequestHandler<RetryScheduleAmendmentCommand, ApplicationResult<ScheduleAmendmentDto>>
{
    private readonly IScheduleVersionRepository _versions;
    private readonly IScheduleAmendmentApproval _approval;
    private readonly ScheduleAmendmentExecutor _executor;

    public RetryScheduleAmendmentHandler(IScheduleVersionRepository versions, IScheduleAmendmentApproval approval, ScheduleAmendmentExecutor executor)
    {
        _versions = versions;
        _approval = approval;
        _executor = executor;
    }

    public async Task<ApplicationResult<ScheduleAmendmentDto>> Handle(RetryScheduleAmendmentCommand request, CancellationToken ct = default)
    {
        var amendment = await _versions.GetAmendmentAsync(request.RequestId, ct);
        if (amendment is null)
            return ApplicationResult<ScheduleAmendmentDto>.Failure("Schedule change request not found.");
        if (!amendment.AwaitsReadBack)
            return ApplicationResult<ScheduleAmendmentDto>.Failure("Only an approved change that core banking has not finished can be retried.");
        var roles = await _approval.CanRequestAsync(request.UserId, ct);
        if (!roles.Allowed && !ScheduleAmendmentRoles.CanDecide(roles.Roles))
            return ApplicationResult<ScheduleAmendmentDto>.Failure(roles.Refusal!);

        // A send already claimed and not yet answered is refused by the executor until its settle time has
        // passed, and is then looked up in core banking by the CRMS reference before anything is sent again.
        var outcome = await _executor.ExecuteAsync(amendment, ct);
        var latest = await _versions.GetAmendmentAsync(amendment.Id, ct) ?? amendment;
        return outcome.IsSuccess
            ? ApplicationResult<ScheduleAmendmentDto>.Success(ScheduleAmendmentDto.From(latest))
            : ApplicationResult<ScheduleAmendmentDto>.Failure(outcome.Error);
    }
}

public class GetScheduleAmendmentsHandler : IRequestHandler<GetScheduleAmendmentsQuery, ApplicationResult<List<ScheduleAmendmentDto>>>
{
    private readonly IScheduleVersionRepository _versions;

    public GetScheduleAmendmentsHandler(IScheduleVersionRepository versions) => _versions = versions;

    public async Task<ApplicationResult<List<ScheduleAmendmentDto>>> Handle(GetScheduleAmendmentsQuery request, CancellationToken ct = default) =>
        ApplicationResult<List<ScheduleAmendmentDto>>.Success(
            (await _versions.GetAmendmentsAsync(request.FacilityId, ct)).OrderByDescending(a => a.RequestedAt).Select(ScheduleAmendmentDto.From).ToList());
}

/// <summary>
/// Carries out an approved amendment. Adoption needs nothing from core banking: the held version becomes the
/// active one. Every other kind is sent to core banking's reschedule API (create, then approve), and the new
/// schedule is read back into a new version through <see cref="IScheduleVersionRecorder"/>, which supersedes
/// the old version and keeps it. Each step is saved as it happens, so a crash or a lost answer leaves a record
/// of how far it got; a retry looks the request up in core banking before sending anything again (core banking
/// has no external id on a reschedule request, so the CRMS's reference travels in its comment).
/// </summary>
public class ScheduleAmendmentExecutor
{
    private readonly IScheduleVersionRepository _versions;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFineractDirectService _cbs;
    private readonly IScheduleVersionRecorder _recorder;
    private readonly ServicingPortalEventWriter _portal;
    private readonly IFinancialSwitches _switches;
    private readonly ServicingReadBackSettings _settings;
    private readonly ILogger<ScheduleAmendmentExecutor> _logger;
    private readonly Func<DateTime> _clock;

    public ScheduleAmendmentExecutor(IScheduleVersionRepository versions, ICreditFacilityRepository facilities, ILoanServicingRepository servicing,
        IFineractDirectService cbs, IScheduleVersionRecorder recorder, ServicingPortalEventWriter portal, IFinancialSwitches switches,
        ServicingReadBackSettings settings, ILogger<ScheduleAmendmentExecutor> logger, Func<DateTime>? clock = null)
    {
        _versions = versions;
        _facilities = facilities;
        _servicing = servicing;
        _cbs = cbs;
        _recorder = recorder;
        _portal = portal;
        _switches = switches;
        _settings = settings;
        _logger = logger;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<Result> ExecuteAsync(ScheduleAmendmentRequest amendment, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(amendment.FacilityId, ct);
        if (facility?.CbsLoanId is not { } loanId)
            return Result.Failure("The facility has no core banking loan.");
        if (amendment.Kind == ScheduleAmendmentKind.AdoptCoreBankingSchedule)
            return await AdoptAsync(amendment, facility, ct);

        var now = _clock();
        var today = CreditFacility.BankDate(now);

        // 1. Make sure core banking holds the request exactly once.
        if (amendment.CbsRescheduleRequestId is null)
        {
            // A send someone already started, with no answer recorded, may still be on its way: never send again
            // while it could be. Once the settle time has passed it is treated as a lost answer and looked up.
            if (amendment.SendInFlightSince is { } claimedAt)
            {
                if (now - claimedAt < TimeSpan.FromMinutes(Math.Max(0, _settings.RescheduleSendSettleMinutes)))
                    return Result.Failure("This change is being sent to core banking right now. Wait a few minutes and reload; it is never sent twice.");
                amendment.RecordOutcomeUnknown($"Sent to core banking at {claimedAt:yyyy-MM-dd HH:mm} UTC with no answer recorded.", now);
                if (!await _versions.TrySaveAsync(ct))
                    return Result.Failure(LostRace);
            }
            if (amendment.Status == ScheduleAmendmentStatus.OutcomeUnknown)
            {
                var found = await FindInCoreBankingAsync(amendment, loanId, ct);
                if (found.IsFailure)
                    return await SaveAnd(Result.Failure($"Core banking could not be asked whether it holds the request: {found.Error}"), ct);
                if (found.Value is { } existing)
                {
                    var id = amendment.Id;
                    amendment.RecordCreatedInCoreBanking(existing.Id, now);
                    if (!await _versions.TrySaveAsync(ct))
                    {
                        var reconciled = await ReconcileCreatedAsync(id, existing.Id, ct);
                        if (reconciled.IsFailure)
                            return reconciled;
                        amendment = reconciled.Value;
                    }
                }
            }
            if (amendment.CbsRescheduleRequestId is null)
            {
                // The claim is saved before core banking is called. If it cannot be saved, someone else changed
                // or claimed the request at the same moment, and only they may send it.
                amendment.RecordSent(now);
                if (!await _versions.TrySaveAsync(ct))
                    return Result.Failure(LostRace);
                var created = await _cbs.CreateRescheduleRequestAsync(new FineractRescheduleRequest(
                    loanId, amendment.RescheduleFromDate!.Value, today, _settings.RescheduleReasonCodeId, amendment.CoreBankingComment,
                    amendment.GraceOnPrincipal, amendment.GraceOnInterest, amendment.ExtraTerms, amendment.NewInterestRate,
                    amendment.AdjustedDueDate), ct);
                if (created.IsFailure)
                {
                    if (FineractRescheduleOutcome.IsUnknown(created.Error))
                        amendment.RecordOutcomeUnknown(created.Error, _clock());
                    else
                        amendment.RecordFailed(created.Error, _clock());
                    return await SaveAnd(Result.Failure(created.Error), ct);
                }
                var amendmentId = amendment.Id;
                amendment.RecordCreatedInCoreBanking(created.Value, _clock());
                if (!await _versions.TrySaveAsync(ct))
                {
                    // Core banking holds the request but the CRMS could not write that down. Read the request
                    // again and record it there; never send it a second time.
                    var reconciled = await ReconcileCreatedAsync(amendmentId, created.Value, ct);
                    if (reconciled.IsFailure)
                        return reconciled;
                    amendment = reconciled.Value;
                }
            }
        }

        // 2. Approve it there, unless core banking already did.
        var state = await _cbs.GetRescheduleRequestAsync(amendment.CbsRescheduleRequestId!.Value, ct);
        if (state.IsSuccess && state.Value.StatusId == FineractRescheduleRequestState.Rejected)
        {
            amendment.RecordFailed("Core banking holds the reschedule request as rejected.", _clock());
            return await SaveAnd(Result.Failure("Core banking holds the reschedule request as rejected; the schedule is unchanged."), ct);
        }
        if (!state.IsSuccess || state.Value.StatusId != FineractRescheduleRequestState.Approved)
        {
            var approved = await _cbs.ApproveRescheduleRequestAsync(amendment.CbsRescheduleRequestId!.Value, today, ct);
            if (approved.IsFailure)
            {
                if (FineractRescheduleOutcome.IsUnknown(approved.Error))
                    amendment.RecordOutcomeUnknown(approved.Error, _clock());
                else
                    amendment.RecordFailed(approved.Error, _clock());
                return await SaveAnd(Result.Failure(approved.Error), ct);
            }
        }
        amendment.RecordApprovedInCoreBanking(_clock());
        await _versions.TrySaveAsync(ct);

        // 3. Read the new schedule back. If core banking cannot be read now, the nightly read-back records it
        //    and applies the amendment, since it is still waiting for its read-back.
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
            return await SaveAnd(Result.Failure($"Core banking applied the change but could not be read back yet: {read.Error}"), ct);
        var captured = await _recorder.CaptureAsync(facility, read.Value,
            new ScheduleCaptureRequest(ScheduleVersionSource.Reschedule, amendment.Reason, amendment.Reference, RaiseExceptions: true), ct);
        if (captured.Outcome == ScheduleCaptureOutcome.Unchanged && captured.Version is { Status: ScheduleVersionStatus.Active } same)
            amendment.RecordApplied(same.Id, _clock()); // core banking produced the schedule already held
        if (!await _versions.TrySaveAsync(ct))
            return Result.Failure("The schedule was recorded by someone else at the same moment. Reload to see it.");
        return amendment.Status == ScheduleAmendmentStatus.Applied
            ? Result.Success()
            : Result.Failure(captured.Version?.HeldReason ?? captured.Error ?? "Core banking's new schedule was not recorded.");
    }

    private const string LostRace =
        "Someone else changed or started sending this schedule change at the same moment, so nothing was sent from here. Reload to see it as it is now.";

    /// <summary>
    /// Core banking created request <paramref name="cbsRequestId"/> but the CRMS's record of it could not be
    /// saved (another writer changed the amendment first). Reads the amendment again and records the request
    /// there. Nothing is ever sent to core banking from here.
    /// </summary>
    private async Task<Result<ScheduleAmendmentRequest>> ReconcileCreatedAsync(Guid amendmentId, long cbsRequestId, CancellationToken ct)
    {
        _logger.LogWarning("Core banking holds reschedule request {CbsRequestId} for amendment {AmendmentId}, but recording it lost a race; re-reading.",
            cbsRequestId, amendmentId);
        var fresh = await _versions.GetAmendmentAsync(amendmentId, ct);
        var held = $"Core banking holds reschedule request {cbsRequestId} for this change";
        if (fresh is null)
            return Result.Failure<ScheduleAmendmentRequest>($"{held}, but the change could not be read again. Reload; it will not be sent twice.");
        if (fresh.CbsRescheduleRequestId == cbsRequestId)
            return Result.Success(fresh);
        if (fresh.CbsRescheduleRequestId is { } other)
        {
            _logger.LogError("Amendment {Reference} has two core banking reschedule requests: {Recorded} recorded and {Created} created.",
                fresh.Reference, other, cbsRequestId);
            return Result.Failure<ScheduleAmendmentRequest>(
                $"{held}, but the CRMS already records request {other}. Check both in core banking before going further.");
        }
        if (!fresh.AwaitsReadBack)
            return Result.Failure<ScheduleAmendmentRequest>($"{held}, but the CRMS now shows the change as {fresh.Status}. Check it in core banking.");
        fresh.RecordCreatedInCoreBanking(cbsRequestId, _clock());
        if (!await _versions.TrySaveAsync(ct))
            return Result.Failure<ScheduleAmendmentRequest>(
                $"{held}, but the CRMS could not record it yet. A retry finds it by its reference and never sends it again.");
        return Result.Success(fresh);
    }

    private async Task<Result<FineractRescheduleRequestState?>> FindInCoreBankingAsync(ScheduleAmendmentRequest amendment, long loanId, CancellationToken ct)
    {
        var all = await _cbs.GetRescheduleRequestsAsync(ct);
        if (all.IsFailure)
            return Result.Failure<FineractRescheduleRequestState?>(all.Error);
        var match = all.Value.Where(r => r.LoanId == loanId && r.ReasonComment is not null
                                         && r.ReasonComment.StartsWith($"CRMS {amendment.Reference}", StringComparison.Ordinal))
            .OrderByDescending(r => r.Id).FirstOrDefault();
        return Result.Success<FineractRescheduleRequestState?>(match);
    }

    private async Task<Result> AdoptAsync(ScheduleAmendmentRequest amendment, CreditFacility facility, CancellationToken ct)
    {
        var now = _clock();
        var held = amendment.HeldVersionId is { } id ? await _versions.GetByIdAsync(id, ct) : null;
        if (held is null || held.FacilityId != facility.Id)
            return Result.Failure("The held schedule version was not found for this loan.");
        var active = await _versions.GetActiveAsync(facility.Id, ct);
        var adopted = held.Adopt(amendment.Id, active?.Id, now);
        if (adopted.IsFailure)
        {
            amendment.RecordFailed(adopted.Error, now);
            return await SaveAnd(adopted, ct);
        }
        active?.Supersede(held.Id, now);
        amendment.RecordApplied(held.Id, now);

        // The difference the held version raised is settled by the two people who adopted it.
        var key = ScheduleVersionRecorder.HeldSubjectKey(held.LinesFingerprint);
        foreach (var x in (await _servicing.GetExceptionsAsync(facility.Id, ct)).Where(x => x.SubjectKey == key && x.Status == ServicingExceptionStatus.Open))
            x.Clear(null, now);

        if (facility.Track == FacilityTrack.Rhshf
            && await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
        {
            var known = new HashSet<string>(StringComparer.Ordinal);
            if (active is not null)
                await _portal.RaiseAsync(facility, RhshfCallbackEventType.ScheduleSuperseded,
                    ScheduleActivationKeys.Superseded(facility.Id, active.VersionNumber), now, amendment.Reference, known,
                    env => env with { ScheduleSuperseded = new PortalScheduleSupersededPayload(active.VersionNumber, active.Fingerprint, held.VersionNumber, now) }, ct);
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.ScheduleActivated,
                ScheduleActivationKeys.Activated(facility.Id, held.VersionNumber), now, amendment.Reference, known,
                env => env with { ActiveSchedule = PortalScheduleVersionPayload.From(held, active?.VersionNumber) }, ct);
        }
        return await SaveAnd(Result.Success(), ct);
    }

    private async Task<Result> SaveAnd(Result result, CancellationToken ct)
    {
        if (!await _versions.TrySaveAsync(ct))
            _logger.LogWarning("A schedule amendment step could not be saved: another writer changed the request first.");
        return result;
    }
}
