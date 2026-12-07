using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Grain;

/// <summary>
/// The CRMS-LR-009 §5 grain repayment states. Worked out from the allocation and its postings, never stored, so the issue's
/// names can be shown without a second status that could disagree (as CRMS-LR-013 does for its own states).
/// <see cref="Draft"/> and <see cref="EligibilityVerified"/> are the portal's and the intake's moments: the intake checks
/// eligibility and reserves in one step, so the CRMS never rests in them.
/// </summary>
public enum GrainRepaymentState
{
    Draft,
    PendingEligibilityVerification,
    EligibilityVerified,
    PendingMakerSubmission,
    PendingCheckerApproval,
    Rejected,
    ApprovedForPosting,
    PostingRequested,
    PostingPending,
    PostingUnknown,
    PostingConfirmedPendingReconciliation,
    Reconciled,
    PostingRejected,
    ReversalRequested,
    ReversalPending,
    Reversed,
    ReconciliationHold,
    /// <summary>Not in §5: the portal cancelled it before anything was posted.</summary>
    Cancelled,
    /// <summary>Not in §5: an ordinary sale or a route that is not a debt offset; LR-009 does not apply.</summary>
    NotAnOffset,
}

public static class GrainRepaymentStates
{
    /// <summary>The §5 state of an allocation, from its status, hold and postings.</summary>
    /// <param name="posting">The offset's posting instruction, if one was raised.</param>
    /// <param name="reversal">The reversal's posting instruction, if one was raised.</param>
    /// <param name="openMismatch">Whether a confirmed-amount difference (GmpPaymentOffsetMismatch) is open on it.</param>
    public static GrainRepaymentState Of(GrainAllocation a, FinancialPostingInstruction? posting = null, FinancialPostingInstruction? reversal = null,
        bool openMismatch = false)
    {
        if (a.Route != GmpSettlementRoute.DebtOffset && a.Status is GrainAllocationStatus.Recorded or GrainAllocationStatus.CashSettled)
            return GrainRepaymentState.NotAnOffset;
        if (a.HoldReason is GrainHoldReason.PostingGate or GrainHoldReason.ReconciliationHold or GrainHoldReason.QuantityConflict
            && a.Status is not (GrainAllocationStatus.Cancelled or GrainAllocationStatus.Refused))
            return GrainRepaymentState.ReconciliationHold;
        return a.Status switch
        {
            GrainAllocationStatus.Held => GrainRepaymentState.PendingEligibilityVerification,
            GrainAllocationStatus.Refused => a.RefusalCode == GrainRefusalCode.PostingRejected ? GrainRepaymentState.PostingRejected : GrainRepaymentState.Rejected,
            GrainAllocationStatus.Reserved => GrainRepaymentState.PendingMakerSubmission,
            GrainAllocationStatus.AwaitingApproval => GrainRepaymentState.PendingCheckerApproval,
            GrainAllocationStatus.Approved => GrainRepaymentState.ApprovedForPosting,
            GrainAllocationStatus.Posting => posting?.Status switch
            {
                PostingStatus.Sending or PostingStatus.Sent => GrainRepaymentState.PostingPending,
                PostingStatus.Unknown => GrainRepaymentState.PostingUnknown,
                PostingStatus.Confirmed => GrainRepaymentState.PostingConfirmedPendingReconciliation,
                PostingStatus.Rejected or PostingStatus.Failed => GrainRepaymentState.PostingRejected,
                _ => GrainRepaymentState.PostingRequested,
            },
            GrainAllocationStatus.PostingUnknown => GrainRepaymentState.PostingUnknown,
            GrainAllocationStatus.Posted => openMismatch || posting?.ReconciliationStatus == PostingReconciliationStatus.Hold
                ? GrainRepaymentState.ReconciliationHold
                : GrainRepaymentState.PostingConfirmedPendingReconciliation,
            GrainAllocationStatus.Reconciled => openMismatch ? GrainRepaymentState.ReconciliationHold : GrainRepaymentState.Reconciled,
            GrainAllocationStatus.PostingRejected => GrainRepaymentState.PostingRejected,
            GrainAllocationStatus.ReversalRequested => reversal is null ? GrainRepaymentState.ReversalRequested : GrainRepaymentState.ReversalPending,
            GrainAllocationStatus.Reversed => GrainRepaymentState.Reversed,
            GrainAllocationStatus.Cancelled => GrainRepaymentState.Cancelled,
            _ => GrainRepaymentState.NotAnOffset,
        };
    }
}

/// <summary>One thing that happened to a grain repayment, from whichever record holds it.</summary>
public sealed record GrainHistoryEntryDto(DateTime At, string Source, string Reference, string Action, string? From, string? To, string Actor, string? Detail);

/// <summary>
/// Everything recorded about one grain repayment (CRMS-LR-009 §15 "audit history", GR-025): the portal's messages, the
/// allocation's own audit, every approval raised for it with each decision and who made it, the reservation's audit, each
/// posting with its attempts and audit, and the exceptions raised. Read from the append-only records; nothing is rebuilt.
/// </summary>
public sealed record GrainRepaymentHistoryDto(
    Guid AllocationId,
    string PortalAllocationId,
    string Reference,
    GrainRepaymentState State,
    string ExternalId,
    IReadOnlyList<GrainHistoryEntryDto> Entries);

public sealed record GetGrainRepaymentHistoryQuery(Guid AllocationId, Guid UserId) : IRequest<ApplicationResult<GrainRepaymentHistoryDto>>;

public class GetGrainRepaymentHistoryHandler : IRequestHandler<GetGrainRepaymentHistoryQuery, ApplicationResult<GrainRepaymentHistoryDto>>
{
    private readonly IGrainAllocationRepository _repo;
    private readonly IApprovalRepository _approvals;
    private readonly IFinancialPostingRepository _postings;
    private readonly IRepaymentReservationRepository _reservations;
    private readonly ILoanServicingRepository _servicing;
    private readonly IRoleRepository _roles;

    public GetGrainRepaymentHistoryHandler(IGrainAllocationRepository repo, IApprovalRepository approvals, IFinancialPostingRepository postings,
        IRepaymentReservationRepository reservations, ILoanServicingRepository servicing, IRoleRepository roles)
    {
        _repo = repo;
        _approvals = approvals;
        _postings = postings;
        _reservations = reservations;
        _servicing = servicing;
        _roles = roles;
    }

    public async Task<ApplicationResult<GrainRepaymentHistoryDto>> Handle(GetGrainRepaymentHistoryQuery q, CancellationToken ct = default)
    {
        if (!GrainPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), GrainPermissions.View))
            return ApplicationResult<GrainRepaymentHistoryDto>.Failure("You do not have access to grain allocations.");
        var a = await _repo.GetAsync(q.AllocationId, ct);
        if (a is null) return ApplicationResult<GrainRepaymentHistoryDto>.Failure("There is no allocation with that id.");
        var entries = new List<GrainHistoryEntryDto>();

        foreach (var m in a.Messages.OrderBy(m => m.Revision))
            entries.Add(new(m.ReceivedAt, "Portal", a.PortalAllocationId, $"Revision {m.Revision} received", null, m.Route.ToString(),
                GrainOffsetService.PortalActor, $"SHA-256 {m.PayloadHash}"));
        foreach (var x in a.AuditTrail.OrderBy(x => x.Sequence))
            entries.Add(new(x.At, "Allocation", a.Reference, x.Action, x.OldValue, x.NewValue, x.Actor, x.Note));

        // Every approval raised for it: the money approval (and any that replaced it), the reversal, the tonnes release.
        var approvalIds = new HashSet<Guid>();
        if (a.ApprovalRequestId is { } current) approvalIds.Add(current);
        if (a.ReversalApprovalRequestId is { } rev) approvalIds.Add(rev);
        foreach (var key in new[] { $"GRAIN:{a.PortalAllocationId}", GrainOffsetService.TonnesReleaseKey(a) })
            if (await _approvals.GetByIdempotencyKeyAsync(key, ct) is { } byKey) approvalIds.Add(byKey.Id);
        // A replaced money approval is followed by the key of the one that replaced it (SendForApprovalAsync).
        if (await _approvals.GetByIdempotencyKeyAsync($"GRAIN:{a.PortalAllocationId}", ct) is { } first)
            for (var at = first.Id; await _approvals.GetByIdempotencyKeyAsync($"GRAIN:{a.PortalAllocationId}:RENEW:{at:N}", ct) is { } next && approvalIds.Count < 50; at = next.Id)
                approvalIds.Add(next.Id);
        foreach (var id in approvalIds)
        {
            var r = await _approvals.ReadRequestAsync(id, ct);
            if (r is null) continue;
            foreach (var e in r.Events.OrderBy(e => e.OccurredAt))
                entries.Add(new(e.OccurredAt, "Approval", r.Reference, e.EventType.ToString(), e.FromStatus.ToString(), e.ToStatus.ToString(), e.ActorName,
                    $"{ApprovalRoles.Label(r.ActionType)} v{e.RequestVersion}{(e.Stage is { } s ? " " + ApprovalRoles.Label(s) : "")}"));
            foreach (var d in r.Decisions.OrderBy(d => d.DecidedAt))
                entries.Add(new(d.DecidedAt, "Approval", r.Reference, $"Decision {ApprovalRoles.Label(d.Stage)}", null, d.Outcome.ToString(), d.DeciderName,
                    $"Role {d.RoleUsed}, version {d.RequestVersion}{(string.IsNullOrWhiteSpace(d.Comment) ? "" : ": " + d.Comment)}"));
            foreach (var ev in r.Evidence)
                entries.Add(new(ev.UploadedAt, "Approval", r.Reference, "Evidence", null, ev.EvidenceType, ev.UploadedByName, $"{ev.FileName} SHA-256 {ev.Sha256}"));
        }

        if (a.FacilityId is { } fid && a.ReservationId is { } resId)
            foreach (var x in (await _reservations.GetAuditAsync(fid, ct)).Where(x => x.EntityId == resId).OrderBy(x => x.At))
                entries.Add(new(x.At, "Reservation", resId.ToString("N")[..8], x.Action, x.OldValue, x.NewValue, x.Actor, x.Note));

        foreach (var pid in new[] { a.PostingInstructionId, a.ReversalInstructionId }.OfType<Guid>())
        {
            var i = await _postings.GetAsync(pid, ct);
            if (i is null) continue;
            foreach (var x in i.AuditTrail.OrderBy(x => x.Sequence))
                entries.Add(new(x.At, "Posting", i.Reference, x.Action, x.OldValue, x.NewValue, x.Actor, x.Note));
            foreach (var t in i.Attempts.OrderBy(t => t.AttemptNumber))
                entries.Add(new(t.StartedAt, "Core banking", i.Reference, $"Attempt {t.AttemptNumber} {t.Operation}", null, t.Outcome.ToString(),
                    "Posting orchestrator", $"externalId {t.IdempotencyKeySent ?? i.IdempotencyKey}, HTTP {t.ResponseStatus?.ToString() ?? "none"}" +
                                            (t.ExternalReference is { } er ? $", transaction {er}" : "") + (t.Error is { } err ? $": {err}" : "")));
        }

        var prefix = $"GMP:{a.PortalAllocationId}:";
        foreach (var x in (await _servicing.GetExceptionsAsync(a.FacilityId ?? Guid.Empty, ct))
                 .Where(x => x.SubjectKey?.StartsWith(prefix, StringComparison.Ordinal) == true))
            entries.Add(new(x.FirstSeenAt, "Exception", x.ExceptionType.ToString(), "Raised", x.Expected, x.Actual, x.Owner, x.Detail));

        var posting = a.PostingInstructionId is { } p ? await _postings.GetAsync(p, ct) : null;
        var reversal = a.ReversalInstructionId is { } rp ? await _postings.GetAsync(rp, ct) : null;
        var mismatch = (await _servicing.GetExceptionsAsync(a.FacilityId ?? Guid.Empty, ct)).Any(x => x.Status == ServicingExceptionStatus.Open
            && x.SubjectKey == GrainOffsetService.SubjectKey(a, ServicingExceptionType.GmpPaymentOffsetMismatch));
        return ApplicationResult<GrainRepaymentHistoryDto>.Success(new GrainRepaymentHistoryDto(a.Id, a.PortalAllocationId, a.Reference,
            GrainRepaymentStates.Of(a, posting, reversal, mismatch), a.PostingExternalId, entries.OrderBy(e => e.At).ToList()));
    }
}

/// <summary>One check of the check before posting, as the readiness page shows it.</summary>
public sealed record GrainPostingCheckDto(string Code, bool Passed, bool Material, string Detail);

public sealed record GrainPostingReadinessDto(Guid AllocationId, string PortalAllocationId, string Outcome, decimal? LiveOutstanding, decimal? Room,
    IReadOnlyList<GrainPostingCheckDto> Checks);

public sealed record GetGrainPostingReadinessQuery(Guid AllocationId, Guid UserId) : IRequest<ApplicationResult<GrainPostingReadinessDto>>;

/// <summary>§15 "get posting readiness": what the check before posting says now. Read only.</summary>
public class GetGrainPostingReadinessHandler : IRequestHandler<GetGrainPostingReadinessQuery, ApplicationResult<GrainPostingReadinessDto>>
{
    private readonly IGrainAllocationRepository _repo;
    private readonly GrainOffsetPostingGate _gate;
    private readonly IRoleRepository _roles;

    public GetGrainPostingReadinessHandler(IGrainAllocationRepository repo, GrainOffsetPostingGate gate, IRoleRepository roles)
    {
        _repo = repo;
        _gate = gate;
        _roles = roles;
    }

    public async Task<ApplicationResult<GrainPostingReadinessDto>> Handle(GetGrainPostingReadinessQuery q, CancellationToken ct = default)
    {
        if (!GrainPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), GrainPermissions.View))
            return ApplicationResult<GrainPostingReadinessDto>.Failure("You do not have access to grain allocations.");
        var a = await _repo.GetAsync(q.AllocationId, ct);
        if (a is null) return ApplicationResult<GrainPostingReadinessDto>.Failure("There is no allocation with that id.");
        var v = await _gate.CheckAsync(a, includeApproval: true, ct);
        return ApplicationResult<GrainPostingReadinessDto>.Success(new GrainPostingReadinessDto(a.Id, a.PortalAllocationId, v.Outcome.ToString(),
            v.LiveOutstanding, v.Room, v.Checks.Select(c => new GrainPostingCheckDto(c.Code, c.Passed, c.Material, c.Detail)).ToList()));
    }
}
