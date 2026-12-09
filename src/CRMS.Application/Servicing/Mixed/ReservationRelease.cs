using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Mixed;

/// <summary>
/// The way out for a repayment reservation that will never be posted (CRMS-LR-011 #15 §2 point 5): the room it holds on the
/// loan is given back. Staff do it with two people through the LR-012 engine (one asks, the matrix's stages approve, the
/// asker never signing); the portal does it when it cancels the grain allocation the reservation was made for. Either way
/// only a reservation whose posting never reached core banking (none, a draft, or a settled failure) is released: one
/// whose posting is in flight or unknown waits for core banking's answer (MIX-014). After a release the loan's stale and
/// over-cap reminders are checked again at once, so a cured one clears without waiting for the next pass.
/// </summary>
public class ReservationReleaseService
{
    public const string RequestedAction = "ReleaseRequested";
    public const string NotEnabled =
        "Neither mixed repayment nor the route this reservation was made under (the collection-account route) is switched on for this loan.";

    private readonly IRepaymentReservationRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialPostingRepository _postings;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalGate _gate;
    private readonly IRoleRepository _roles;
    private readonly CreateApprovalRequestHandler _raise;
    private readonly RepaymentReservationService _reservations;
    private readonly MixedRepaymentCoordinator _coordinator;
    private readonly TimeProvider _clock;
    private readonly IGrainAllocationRepository? _grain;

    public ReservationReleaseService(IRepaymentReservationRepository repo, ICreditFacilityRepository facilities, IFinancialPostingRepository postings,
        IApprovalRepository approvals, IApprovalGate gate, IRoleRepository roles, CreateApprovalRequestHandler raise,
        RepaymentReservationService reservations, MixedRepaymentCoordinator coordinator, TimeProvider? clock = null,
        IGrainAllocationRepository? grain = null)
    {
        _grain = grain;
        _repo = repo;
        _facilities = facilities;
        _postings = postings;
        _approvals = approvals;
        _gate = gate;
        _roles = roles;
        _raise = raise;
        _reservations = reservations;
        _coordinator = coordinator;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public static string ExecutionKey(Guid reservationId) => $"RELEASE:{reservationId:N}";

    /// <summary>Why a reservation cannot be released now, or null when it can.</summary>
    public async Task<string?> WhyNotAsync(RepaymentReservation r, CancellationToken ct = default)
    {
        if (!r.IsActive) return $"The reservation is {r.Status}; only an active reservation is released.";
        // A reservation a GMP allocation made (CRMS-LR-007) belongs to that allocation: it is released by cancelling the
        // allocation (v1/grain-allocations), which also gives back its tonnes. Releasing it here would leave the allocation
        // counting room on the loan it no longer has.
        if (r.Channel == ReservationChannel.Grain && _grain is not null
            && await _grain.GetByPortalIdAsync(r.SourceKey, ct) is { } gmp && gmp.ReservationId == r.Id)
            return $"The reservation belongs to GMP allocation {gmp.PortalAllocationId} ({gmp.Reference}); it is released by cancelling that allocation, which also gives back its tonnes.";
        if (r.PostingInstructionId is { } pid && await _postings.GetAsync(pid, ct) is { } i
            && i.Status is not (PostingStatus.Failed or PostingStatus.Rejected or PostingStatus.Draft))
            return $"Its posting {i.Reference} is {i.Status}; the reservation is released only once core banking's answer is settled.";
        return null;
    }

    /// <summary>One person asks for the release; the approval request is raised in the LR-012 engine and they cannot sign it.</summary>
    public async Task<Result<CreateApprovalRequestResult>> RequestAsync(Guid reservationId, string reason, Guid userId, string userName, Guid? facilityId = null,
        CancellationToken ct = default)
    {
        if (!MixedRepaymentPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), MixedRepaymentPermissions.Request))
            return Result.Failure<CreateApprovalRequestResult>("You cannot ask for a repayment reservation to be released.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<CreateApprovalRequestResult>("Say why the reservation is to be released.");
        var r = await _repo.GetReservationAsync(reservationId, ct);
        if (r is null || (facilityId is { } fid && r.FacilityId != fid)) return Result.Failure<CreateApprovalRequestResult>("There is no reservation with that id on this loan.");
        var facility = await _facilities.GetByIdAsync(r.FacilityId, ct);
        if (facility is null || !await _reservations.ReleaseEnabledAsync(r, facility, ct))
            return Result.Failure<CreateApprovalRequestResult>(NotEnabled);
        if (await WhyNotAsync(r, ct) is { } no) return Result.Failure<CreateApprovalRequestResult>(no);

        // Each request for the same reservation is its own approval (a refused one can be asked for again).
        var asked = (await _repo.GetAuditAsync(r.FacilityId, ct)).Count(a => a.EntityId == r.Id && a.Action == RequestedAction);
        var raised = await _raise.Handle(new CreateApprovalRequestCommand(ApprovalActionType.ReservationRelease, r.FacilityId, null, r.Amount,
            $"Release reservation #{r.Sequence} ({r.Channel} {r.SourceKey}, {r.Amount:N2} {r.Currency}): {reason.Trim()}",
            userId, userName, null, r.SourceKey, null, r.Id.ToString(), r.CorrelationId, $"RELEASE-{r.Id:N}-{asked + 1}"), ct);
        if (!raised.IsSuccess) return Result.Failure<CreateApprovalRequestResult>(raised.Error ?? "The approval request could not be raised.");

        await _repo.AddAuditAsync(new MixedRepaymentAudit(r.FacilityId, MixedRepaymentAudit.ReservationEntity, r.Id, RequestedAction,
            r.Status.ToString(), r.Status.ToString(), r.Amount, userName, userId, Now, r.CorrelationId,
            $"Release asked for under approval {raised.Data!.Reference}: {reason.Trim()}"), ct);
        await _repo.TrySaveAsync(ct);
        return Result.Success(raised.Data);
    }

    /// <summary>
    /// Releases the reservation once its approval is complete: the gate checks every stage itself, the approval is used once
    /// (by this reservation's release), and then the room is given back.
    /// </summary>
    public async Task<Result<RepaymentReservation>> ReleaseApprovedAsync(Guid reservationId, Guid approvalRequestId, int approvalVersion, Guid userId,
        string userName, Guid? facilityId = null, CancellationToken ct = default)
    {
        var roles = (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();
        if (!MixedRepaymentPermissions.Has(roles, MixedRepaymentPermissions.Request) && !MixedRepaymentPermissions.Has(roles, MixedRepaymentPermissions.Execute))
            return Result.Failure<RepaymentReservation>("You cannot release repayment reservations.");
        var r = await _repo.GetReservationAsync(reservationId, ct);
        if (r is null || (facilityId is { } fid && r.FacilityId != fid)) return Result.Failure<RepaymentReservation>("There is no reservation with that id on this loan.");
        if (r.Status == RepaymentReservationStatus.Released) return Result.Success(r);
        var facility = await _facilities.GetByIdAsync(r.FacilityId, ct);
        if (facility is null || !await _reservations.ReleaseEnabledAsync(r, facility, ct))
            return Result.Failure<RepaymentReservation>(NotEnabled);

        var approval = await _approvals.ReadRequestAsync(approvalRequestId, ct);
        if (approval is null || approval.ActionType != ApprovalActionType.ReservationRelease || approval.SubjectReference != r.Id.ToString())
            return Result.Failure<RepaymentReservation>("That approval is not for releasing this reservation.");
        if (await WhyNotAsync(r, ct) is { } no) return Result.Failure<RepaymentReservation>(no);

        var key = ExecutionKey(r.Id);
        var verdict = await _gate.VerifyAsync(approvalRequestId, approvalVersion, r.Amount, r.FacilityId, ApprovalActionType.ReservationRelease, ct, key);
        if (!verdict.IsEligible)
            return Result.Failure<RepaymentReservation>($"The approval does not allow it ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}");
        var claimed = await _gate.ClaimExecutionAsync(approvalRequestId, approvalVersion, key, ct);
        if (claimed.IsFailure) return Result.Failure<RepaymentReservation>(claimed.Error);

        var (ok, message) = await _reservations.ReleaseAsync(r.Id, $"Released under approval {approval.Reference} v{approvalVersion}.", userName, userId, ct);
        if (!ok) return Result.Failure<RepaymentReservation>(message);
        await _coordinator.CoordinateAsync(r.FacilityId, null, ct);
        return Result.Success((await _repo.GetReservationAsync(reservationId, ct))!);
    }

    /// <summary>
    /// The portal cancelled the grain allocation a reservation was made for (#15 §2 point 5). The portal's own cancellation
    /// is the decision; the CRMS releases only what never reached core banking, and the same cancellation again changes
    /// nothing.
    /// </summary>
    public async Task<ReservationCancelDto> CancelForPortalAsync(CreditFacility facility, string allocationId, string? reason, CancellationToken ct = default)
    {
        var key = allocationId.Trim();
        var r = await _repo.FindReservationAsync(ReservationChannel.Grain, key, ct);
        if (r is null || r.FacilityId != facility.Id)
            return new ReservationCancelDto(key, ReservationCancelDto.NotFound, null, null, "No grain reservation on this loan has that allocation id.");
        if (r.Status == RepaymentReservationStatus.Released)
            return ReservationCancelDto.From(r, ReservationCancelDto.AlreadyReleased, $"The reservation was already released: {r.CloseReason}");
        if (await WhyNotAsync(r, ct) is { } no)
            return ReservationCancelDto.From(r, ReservationCancelDto.NotReleased,
                r.Status == RepaymentReservationStatus.Consumed
                    ? "The offset was already applied in core banking; undoing it is a reversal, not a cancellation."
                    : no);

        var note = string.IsNullOrWhiteSpace(reason) ? "" : $": {reason.Trim()}";
        var (ok, message) = await _reservations.ReleaseAsync(r.Id, $"The portal cancelled allocation {key}{note}", "RH-SHF portal", null, ct);
        if (!ok) return ReservationCancelDto.From(r, ReservationCancelDto.NotReleased, message);
        await _coordinator.CoordinateAsync(r.FacilityId, null, ct);
        var after = (await _repo.GetReservationAsync(r.Id, ct))!;
        return ReservationCancelDto.From(after, ReservationCancelDto.Released, $"{after.Amount:N2} reserved for allocation {key} is released.");
    }
}

/// <summary>What a cancellation of a grain allocation did to its reservation.</summary>
/// <param name="Decision">RELEASED; ALREADY_RELEASED (the same cancellation again); NOT_RELEASED (its posting is in flight,
/// unknown or already applied); NOT_FOUND.</param>
public sealed record ReservationCancelDto(string AllocationId, string Decision, Guid? ReservationId, decimal? Amount, string Message,
    string? ReservationStatus = null)
{
    public const string Released = "RELEASED";
    public const string AlreadyReleased = "ALREADY_RELEASED";
    public const string NotReleased = "NOT_RELEASED";
    public const string NotFound = "NOT_FOUND";

    public static ReservationCancelDto From(RepaymentReservation r, string decision, string message) =>
        new(r.SourceKey, decision, r.Id, r.Amount, message, r.Status.ToString().ToUpperInvariant());
}

/// <summary>The approval a staff release request raised.</summary>
public sealed record ReservationReleaseRequestDto(Guid ReservationId, Guid ApprovalRequestId, string ApprovalReference, bool AlreadyExisted);

public sealed record RequestReservationReleaseCommand(Guid ReservationId, string Reason, Guid UserId, string UserName, Guid? FacilityId = null)
    : IRequest<ApplicationResult<ReservationReleaseRequestDto>>;

public class RequestReservationReleaseHandler : IRequestHandler<RequestReservationReleaseCommand, ApplicationResult<ReservationReleaseRequestDto>>
{
    private readonly ReservationReleaseService _release;

    public RequestReservationReleaseHandler(ReservationReleaseService release) => _release = release;

    public async Task<ApplicationResult<ReservationReleaseRequestDto>> Handle(RequestReservationReleaseCommand c, CancellationToken ct = default)
    {
        var r = await _release.RequestAsync(c.ReservationId, c.Reason, c.UserId, c.UserName, c.FacilityId, ct);
        return r.IsSuccess
            ? ApplicationResult<ReservationReleaseRequestDto>.Success(new ReservationReleaseRequestDto(c.ReservationId, r.Value.Id, r.Value.Reference, r.Value.AlreadyExisted))
            : ApplicationResult<ReservationReleaseRequestDto>.Failure(r.Error);
    }
}

public sealed record ReleaseReservationCommand(Guid ReservationId, Guid ApprovalRequestId, int ApprovalVersion, Guid UserId, string UserName,
    Guid? FacilityId = null)
    : IRequest<ApplicationResult<MixedRepaymentSourceDto>>;

public class ReleaseReservationHandler : IRequestHandler<ReleaseReservationCommand, ApplicationResult<MixedRepaymentSourceDto>>
{
    private readonly ReservationReleaseService _release;

    public ReleaseReservationHandler(ReservationReleaseService release) => _release = release;

    public async Task<ApplicationResult<MixedRepaymentSourceDto>> Handle(ReleaseReservationCommand c, CancellationToken ct = default)
    {
        var r = await _release.ReleaseApprovedAsync(c.ReservationId, c.ApprovalRequestId, c.ApprovalVersion, c.UserId, c.UserName, c.FacilityId, ct);
        if (r.IsFailure) return ApplicationResult<MixedRepaymentSourceDto>.Failure(r.Error);
        var x = r.Value;
        return ApplicationResult<MixedRepaymentSourceDto>.Success(new MixedRepaymentSourceDto(x.Id, MixedRepaymentEvents.Source(x.Channel), x.SourceKey,
            x.SourceReference, x.VerificationReference, x.RequestedAmount, x.Amount, x.CutAmount, x.Status.ToString(), x.Sequence, x.PriorityRule,
            x.PriorityRuleVersion, x.CapBasis, x.OutstandingAtReserve, x.ReservedBeforeAtReserve, x.ReservedAt, x.ClosedAt, x.CloseReason,
            x.PostingInstructionId, null, null, x.CbsTransactionReference, x.PrincipalPortion, x.InterestPortion, x.FeePortion, x.PenaltyPortion,
            x.ReversedAt is not null));
    }
}

/// <summary>The portal cancelled a grain allocation: release its reservation if it never reached core banking.</summary>
public sealed record PortalGrainCancellationRequest(string FacId, string? Reason = null, int? Cycle = null);

public sealed record CancelPortalGrainReservationCommand(string Reference, string AllocationId, PortalGrainCancellationRequest Body)
    : IRequest<PortalServicingResult<ReservationCancelDto>>;

public class CancelPortalGrainReservationHandler : IRequestHandler<CancelPortalGrainReservationCommand, PortalServicingResult<ReservationCancelDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly ReservationReleaseService _release;

    public CancelPortalGrainReservationHandler(PortalFacilityResolver resolver, ReservationReleaseService release)
    {
        _resolver = resolver;
        _release = release;
    }

    public async Task<PortalServicingResult<ReservationCancelDto>> Handle(CancelPortalGrainReservationCommand c, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(new PortalServicingRequest(c.Reference, c.Body.FacId, c.Body.Cycle), ct);
        if (f is null) return PortalServicingResult<ReservationCancelDto>.No(refusal!.Value, message!);
        if (!await _resolver.SwitchOnOrShadowAsync(FinancialSwitchNames.MixedRepaymentEnabled, f, ct))
            return PortalServicingResult<ReservationCancelDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);
        return PortalServicingResult<ReservationCancelDto>.Ok(await _release.CancelForPortalAsync(f, c.AllocationId ?? "", c.Body.Reason, ct));
    }
}
