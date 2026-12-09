using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Grain;

/// <summary>
/// Who may do what with grain allocations (CRMS-LR-007 §9, SEC-GMP). Read from the database at the moment of the
/// action. A system administrator role gives nothing here: no Super Administrator bypass.
/// </summary>
public static class GrainPermissions
{
    public static readonly string[] View =
    [
        Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.InternalControlMaker, Roles.InternalControlChecker,
        Roles.GMFinance, Roles.RiskManager, Roles.Auditor, Roles.DisbursementOfficer,
    ];
    /// <summary>Send a reserved offset for its money approval, check a held one again, raise a requested reversal. The
    /// person who raises an approval can never decide it (LR-012).</summary>
    public static readonly string[] Act = [Roles.DisbursementOfficer, Roles.FinancialControlMaker, Roles.GMFinance];

    public static bool Has(IEnumerable<string> roles, string[] allowed) => roles.Any(r => allowed.Contains(r, StringComparer.Ordinal));
}

// ── The portal ─────────────────────────────────────────────────────────────────────────────────

public record IntakeGrainAllocationCommand(GrainAllocationIntakeRequest Request) : IRequest<GrainIntakeResult>;

public class IntakeGrainAllocationHandler : IRequestHandler<IntakeGrainAllocationCommand, GrainIntakeResult>
{
    private readonly GrainOffsetService _service;

    public IntakeGrainAllocationHandler(GrainOffsetService service) => _service = service;

    public Task<GrainIntakeResult> Handle(IntakeGrainAllocationCommand command, CancellationToken ct = default) =>
        _service.IntakeAsync(command.Request, ct);
}

/// <summary>EX-008: where an allocation stands, by the portal's allocation id. The FAC must be the allocation's.</summary>
public record GetPortalGrainAllocationQuery(string AllocationId, string FacId) : IRequest<PortalServicingResult<GrainAllocationAnswerDto>>;

public class GetPortalGrainAllocationHandler : IRequestHandler<GetPortalGrainAllocationQuery, PortalServicingResult<GrainAllocationAnswerDto>>
{
    public const string NotFoundMessage = "No grain allocation with that id was found for this FAC.";
    private readonly IGrainAllocationRepository _repo;
    private readonly IFinancialSwitches _switches;

    public GetPortalGrainAllocationHandler(IGrainAllocationRepository repo, IFinancialSwitches switches)
    {
        _repo = repo;
        _switches = switches;
    }

    public async Task<PortalServicingResult<GrainAllocationAnswerDto>> Handle(GetPortalGrainAllocationQuery q, CancellationToken ct = default)
    {
        if (!await _switches.IsOnOrShadowAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, SwitchProgrammes.Rhshf, null, ct))
            return PortalServicingResult<GrainAllocationAnswerDto>.No(PortalServicingRefusal.NotEnabled, "Grain repayments are not enabled yet.");
        if (string.IsNullOrWhiteSpace(q.AllocationId) || string.IsNullOrWhiteSpace(q.FacId))
            return PortalServicingResult<GrainAllocationAnswerDto>.No(PortalServicingRefusal.NotFound, NotFoundMessage);
        var a = await _repo.GetByPortalIdAsync(q.AllocationId, ct);
        if (a is null || !string.Equals(a.FacId, q.FacId.Trim(), StringComparison.OrdinalIgnoreCase))
            return PortalServicingResult<GrainAllocationAnswerDto>.No(PortalServicingRefusal.NotFound, NotFoundMessage);
        return PortalServicingResult<GrainAllocationAnswerDto>.Ok(GrainVocabulary.Answer(a, a.LatestRevision, false, a.LastChangedAt));
    }
}

/// <summary>WF-G and GMP-024: a batch's quantities and values as the CRMS knows them, for the FAC whose batch it is.</summary>
public record GetPortalGrainBatchQuery(string BatchReference, string FacId) : IRequest<PortalServicingResult<GrainBatchReconciliationDto>>;

public class GetPortalGrainBatchHandler : IRequestHandler<GetPortalGrainBatchQuery, PortalServicingResult<GrainBatchReconciliationDto>>
{
    public const string NotFoundMessage = "No batch with that reference was found for this FAC.";
    private readonly GrainOffsetService _service;
    private readonly IFinancialSwitches _switches;

    public GetPortalGrainBatchHandler(GrainOffsetService service, IFinancialSwitches switches)
    {
        _service = service;
        _switches = switches;
    }

    public async Task<PortalServicingResult<GrainBatchReconciliationDto>> Handle(GetPortalGrainBatchQuery q, CancellationToken ct = default)
    {
        if (!await _switches.IsOnOrShadowAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, SwitchProgrammes.Rhshf, null, ct))
            return PortalServicingResult<GrainBatchReconciliationDto>.No(PortalServicingRefusal.NotEnabled, "Grain repayments are not enabled yet.");
        if (string.IsNullOrWhiteSpace(q.BatchReference) || string.IsNullOrWhiteSpace(q.FacId))
            return PortalServicingResult<GrainBatchReconciliationDto>.No(PortalServicingRefusal.NotFound, NotFoundMessage);
        var batch = await _service.ReconcileBatchAsync(q.BatchReference, ct);
        if (batch is null || !string.Equals(batch.FacId, q.FacId.Trim(), StringComparison.OrdinalIgnoreCase))
            return PortalServicingResult<GrainBatchReconciliationDto>.No(PortalServicingRefusal.NotFound, NotFoundMessage);
        return PortalServicingResult<GrainBatchReconciliationDto>.Ok(batch);
    }
}

// ── Staff: queue, detail, batch ─────────────────────────────────────────────────────────────────

public sealed record GrainAllocationRowDto(Guid Id, string Reference, string AllocationId, int Revision, string Classification, string Status,
    string Outcome, string? ReasonCode, string FacId, string? CaseReference, string? FacilityReference, string BatchReference,
    string? WarehouseReceipt, decimal RequestedQuantityMt, decimal AppliedQuantityMt, decimal HeldQuantityMt, decimal NetValue, decimal AppliedAmount,
    decimal HeldAmount, string? ApprovalReference, string? PostingReference, string? CbsReference, DateTime ReceivedAt, DateTime LastChangedAt)
{
    public static GrainAllocationRowDto From(GrainAllocation a) => new(a.Id, a.Reference, a.PortalAllocationId, a.LatestRevision,
        GrainVocabulary.Classification(a.Route), a.Status.ToString(), GrainVocabulary.Outcome(a), GrainVocabulary.ReasonCode(a), a.FacId,
        a.CaseReference, a.FacilityReference, a.BatchReference,
        a.WarehouseReceiptNumber is null ? null : $"{a.ExchangeOperator} {a.WarehouseReceiptNumber}", a.RequestedQuantityMt, a.AppliedQuantityMt,
        a.HeldQuantityMt, a.NetValue, a.AppliedAmount, a.HeldAmount, a.ApprovalReference, a.PostingReference, a.CbsTransactionReference,
        a.ReceivedAt, a.LastChangedAt);
}

public sealed record GrainMessageDto(int Revision, string Classification, string PayloadHash, string PayloadJson, string? AnswerJson, DateTime ReceivedAt);
public sealed record GrainAuditDto(int Sequence, string Action, string? OldValue, string? NewValue, string Actor, DateTime At, string? Note);
public sealed record GrainReservationDto(Guid Id, string Channel, string SourceKey, decimal Amount, string Status, string PriorityRule,
    int PriorityRuleVersion, string CapBasis, decimal OutstandingAtReserve, decimal ReservedBeforeAtReserve, DateTime ReservedAt, DateTime? ClosedAt,
    string? CloseReason);
public sealed record GrainExceptionDto(Guid Id, string Type, string Severity, string Status, string Expected, string Actual, string Detail,
    DateTime FirstSeenAt, DateTime LastSeenAt);

public sealed record GrainAllocationDetailDto(
    GrainAllocationRowDto Row,
    string? StatusReason,
    string? HoldReason,
    string? RefusalCode,
    string Programme,
    int? Cycle,
    string? Commodity,
    string? Season,
    decimal AcceptedQuantityMt,
    string? QcReference,
    decimal ValuePerMt,
    decimal GrossValue,
    decimal Deductions,
    string Currency,
    string? PriceReference,
    bool PriceApproved,
    string? ValuationVersion,
    string? PortalMaker,
    string? PortalChecker,
    DateTime? PortalApprovedAt,
    string? SettlementStatus,
    string? SettlementReference,
    string? CapBasis,
    decimal? OutstandingAtCheck,
    decimal? ReservedBeforeAtCheck,
    decimal? MaximumAmountAtCheck,
    DateTime? CapCheckedAt,
    Guid? ApprovalRequestId,
    Guid? PostingInstructionId,
    decimal? ConfirmedAmount,
    DateTime? ConfirmedAt,
    DateTime? ReconciledAt,
    Guid? ReversalApprovalRequestId,
    Guid? ReversalInstructionId,
    string CorrelationId,
    GrainReservationDto? Reservation,
    IReadOnlyList<GrainMessageDto> Messages,
    IReadOnlyList<GrainAuditDto> Audit,
    IReadOnlyList<GrainExceptionDto> Exceptions,
    GrainBatchReconciliationDto? Batch,
    bool CanSendForApproval,
    bool CanRecheck,
    bool CanRaiseReversal,
    string? ExcessCaseReference = null,
    Guid? WarehouseReceiptVerificationId = null,
    Guid? CommodityValuationId = null,
    string? RepaymentState = null,
    string? PostingExternalId = null,
    bool CanRenewApproval = false,
    bool CanRequestTonnesRelease = false,
    bool CanReleaseTonnes = false);

public sealed record GetGrainIntakeQueueQuery(Guid UserId, IReadOnlyCollection<GrainAllocationStatus>? Statuses = null, string? Search = null, int Take = 200)
    : IRequest<ApplicationResult<IReadOnlyList<GrainAllocationRowDto>>>;

public class GetGrainIntakeQueueHandler : IRequestHandler<GetGrainIntakeQueueQuery, ApplicationResult<IReadOnlyList<GrainAllocationRowDto>>>
{
    private readonly IGrainAllocationRepository _repo;
    private readonly IRoleRepository _roles;

    public GetGrainIntakeQueueHandler(IGrainAllocationRepository repo, IRoleRepository roles)
    {
        _repo = repo;
        _roles = roles;
    }

    public async Task<ApplicationResult<IReadOnlyList<GrainAllocationRowDto>>> Handle(GetGrainIntakeQueueQuery q, CancellationToken ct = default)
    {
        if (!GrainPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), GrainPermissions.View))
            return ApplicationResult<IReadOnlyList<GrainAllocationRowDto>>.Failure("You do not have access to grain allocations.");
        var rows = await _repo.GetQueueAsync(q.Statuses, q.Search, q.Take, ct);
        return ApplicationResult<IReadOnlyList<GrainAllocationRowDto>>.Success(rows.Select(GrainAllocationRowDto.From).ToList());
    }
}

public sealed record GetGrainAllocationDetailQuery(Guid AllocationId, Guid UserId) : IRequest<ApplicationResult<GrainAllocationDetailDto>>;

public class GetGrainAllocationDetailHandler : IRequestHandler<GetGrainAllocationDetailQuery, ApplicationResult<GrainAllocationDetailDto>>
{
    private readonly IGrainAllocationRepository _repo;
    private readonly IRepaymentReservationRepository _reservations;
    private readonly ILoanServicingRepository _servicing;
    private readonly GrainOffsetService _service;
    private readonly IRoleRepository _roles;

    public GetGrainAllocationDetailHandler(IGrainAllocationRepository repo, IRepaymentReservationRepository reservations, ILoanServicingRepository servicing,
        GrainOffsetService service, IRoleRepository roles)
    {
        _repo = repo;
        _reservations = reservations;
        _servicing = servicing;
        _service = service;
        _roles = roles;
    }

    public async Task<ApplicationResult<GrainAllocationDetailDto>> Handle(GetGrainAllocationDetailQuery q, CancellationToken ct = default)
    {
        var roles = (await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name).ToList();
        if (!GrainPermissions.Has(roles, GrainPermissions.View))
            return ApplicationResult<GrainAllocationDetailDto>.Failure("You do not have access to grain allocations.");
        var a = await _repo.GetAsync(q.AllocationId, ct);
        if (a is null) return ApplicationResult<GrainAllocationDetailDto>.Failure("There is no allocation with that id.");
        var reservation = a.ReservationId is { } rid ? await _reservations.GetReservationAsync(rid, ct) : null;
        var prefix = $"GMP:{a.PortalAllocationId}:";
        var exceptions = (await _servicing.GetExceptionsAsync(a.FacilityId ?? Guid.Empty, ct))
            .Where(x => x.SubjectKey?.StartsWith(prefix, StringComparison.Ordinal) == true)
            .OrderByDescending(x => x.LastSeenAt)
            .Select(x => new GrainExceptionDto(x.Id, x.ExceptionType.ToString(), x.Severity.ToString(), x.Status.ToString(), x.Expected, x.Actual, x.Detail,
                x.FirstSeenAt, x.LastSeenAt))
            .ToList();
        var batch = string.IsNullOrWhiteSpace(a.BatchReference) ? null : await _service.ReconcileBatchAsync(a.BatchReference, ct);
        var act = GrainPermissions.Has(roles, GrainPermissions.Act);
        return ApplicationResult<GrainAllocationDetailDto>.Success(new GrainAllocationDetailDto(
            GrainAllocationRowDto.From(a), a.StatusReason, a.HoldReason == GrainHoldReason.None ? null : a.HoldReason.ToString(),
            a.RefusalCode == GrainRefusalCode.None ? null : a.RefusalCode.ToString(), a.Programme, a.Cycle, a.Commodity, a.Season, a.AcceptedQuantityMt,
            a.QcReference, a.ValuePerMt, a.GrossValue, a.Deductions, a.Currency, a.PriceReference, a.PriceApproved, a.ValuationVersion,
            a.PortalMakerName ?? a.PortalMakerId, a.PortalCheckerName ?? a.PortalCheckerId, a.PortalApprovedAt, a.SettlementStatus, a.SettlementReference,
            a.CapBasis, a.OutstandingAtCheck, a.ReservedBeforeAtCheck, a.MaximumAmountAtCheck, a.CapCheckedAt, a.ApprovalRequestId, a.PostingInstructionId,
            a.ConfirmedAmount, a.ConfirmedAt, a.ReconciledAt, a.ReversalApprovalRequestId, a.ReversalInstructionId, a.CorrelationId,
            reservation is null ? null : new GrainReservationDto(reservation.Id, reservation.Channel.ToString(), reservation.SourceKey, reservation.Amount,
                reservation.Status.ToString(), reservation.PriorityRule, reservation.PriorityRuleVersion, reservation.CapBasis,
                reservation.OutstandingAtReserve, reservation.ReservedBeforeAtReserve, reservation.ReservedAt, reservation.ClosedAt, reservation.CloseReason),
            a.Messages.OrderBy(m => m.Revision).Select(m => new GrainMessageDto(m.Revision, GrainVocabulary.Classification(m.Route), m.PayloadHash,
                m.PayloadJson, m.AnswerJson, m.ReceivedAt)).ToList(),
            a.AuditTrail.OrderBy(x => x.Sequence).Select(x => new GrainAuditDto(x.Sequence, x.Action, x.OldValue, x.NewValue, x.Actor, x.At, x.Note)).ToList(),
            exceptions, batch,
            CanSendForApproval: act && a.Status == GrainAllocationStatus.Reserved && a.HoldReason == GrainHoldReason.None,
            CanRenewApproval: act && a.Status == GrainAllocationStatus.Approved && a.HoldReason == GrainHoldReason.PostingGate && !a.HasPosting,
            CanRequestTonnesRelease: act && a.Status == GrainAllocationStatus.Reversed && a.HeldQuantityMt > 0,
            CanReleaseTonnes: act && a.Status == GrainAllocationStatus.Reversed && a.HeldQuantityMt > 0,
            RepaymentState: GrainRepaymentStates.Of(a).ToString(),
            PostingExternalId: a.Route == GmpSettlementRoute.DebtOffset ? a.PostingExternalId : null,
            CanRecheck: act && a.Status == GrainAllocationStatus.Held && a.Route == GmpSettlementRoute.DebtOffset
                        && a.HoldReason is GrainHoldReason.None or GrainHoldReason.DebitWindow or GrainHoldReason.BalanceUnavailable or GrainHoldReason.LoanOnHold,
            CanRaiseReversal: act && a.Status == GrainAllocationStatus.ReversalRequested && a.ReversalApprovalRequestId is null,
            ExcessCaseReference: a.ExcessCaseReference, WarehouseReceiptVerificationId: a.WarehouseReceiptVerificationId,
            CommodityValuationId: a.CommodityValuationId));
    }
}

public sealed record GetGrainBatchQuery(string BatchReference, Guid UserId) : IRequest<ApplicationResult<GrainBatchReconciliationDto>>;

public class GetGrainBatchHandler : IRequestHandler<GetGrainBatchQuery, ApplicationResult<GrainBatchReconciliationDto>>
{
    private readonly GrainOffsetService _service;
    private readonly IRoleRepository _roles;

    public GetGrainBatchHandler(GrainOffsetService service, IRoleRepository roles)
    {
        _service = service;
        _roles = roles;
    }

    public async Task<ApplicationResult<GrainBatchReconciliationDto>> Handle(GetGrainBatchQuery q, CancellationToken ct = default)
    {
        if (!GrainPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), GrainPermissions.View))
            return ApplicationResult<GrainBatchReconciliationDto>.Failure("You do not have access to grain allocations.");
        var batch = await _service.ReconcileBatchAsync(q.BatchReference, ct);
        return batch is null
            ? ApplicationResult<GrainBatchReconciliationDto>.Failure("No allocation of that batch has been received.")
            : ApplicationResult<GrainBatchReconciliationDto>.Success(batch);
    }
}

// ── Staff: actions ──────────────────────────────────────────────────────────────────────────────

public enum GrainAllocationAction
{
    SendForApproval,
    Recheck,
    RaiseReversal,
    /// <summary>Ask two people to give a reversed offset's held tonnes back to the batch (CRMS-LR-009, ReversedGrainRelease).</summary>
    RequestTonnesRelease,
    /// <summary>Give them back once that approval is complete.</summary>
    ReleaseTonnes,
}

public sealed record ActOnGrainAllocationCommand(Guid AllocationId, GrainAllocationAction Action, Guid UserId, string UserName)
    : IRequest<ApplicationResult<string>>;

public class ActOnGrainAllocationHandler : IRequestHandler<ActOnGrainAllocationCommand, ApplicationResult<string>>
{
    private readonly GrainOffsetService _service;
    private readonly IRoleRepository _roles;
    private readonly CreateApprovalRequestHandler _create;
    private readonly AddApprovalEvidenceHandler _evidence;
    private readonly SubmitApprovalRequestHandler _submit;

    public ActOnGrainAllocationHandler(GrainOffsetService service, IRoleRepository roles, CreateApprovalRequestHandler create,
        AddApprovalEvidenceHandler evidence, SubmitApprovalRequestHandler submit)
    {
        _service = service;
        _roles = roles;
        _create = create;
        _evidence = evidence;
        _submit = submit;
    }

    public async Task<ApplicationResult<string>> Handle(ActOnGrainAllocationCommand c, CancellationToken ct = default)
    {
        if (!GrainPermissions.Has((await _roles.GetUserRolesAsync(c.UserId, ct)).Select(r => r.Name), GrainPermissions.Act))
            return ApplicationResult<string>.Failure("Only a disbursement officer, an FC maker or GM Finance can act on a grain allocation.");
        var (ok, message) = c.Action switch
        {
            GrainAllocationAction.SendForApproval => await _service.SendForApprovalAsync(c.AllocationId, c.UserId, c.UserName, _create, _evidence, _submit, ct),
            GrainAllocationAction.Recheck => await _service.RecheckAsync(c.AllocationId, c.UserName, ct),
            GrainAllocationAction.RaiseReversal => await _service.RaiseReversalAsync(c.AllocationId, c.UserId, c.UserName, _create, _evidence, _submit, ct),
            GrainAllocationAction.RequestTonnesRelease => await _service.RequestReversedTonnesReleaseAsync(c.AllocationId, c.UserId, c.UserName, _create, _submit, ct),
            GrainAllocationAction.ReleaseTonnes => await _service.ReleaseReversedTonnesAsync(c.AllocationId, c.UserName, ct),
            _ => (false, "Unknown action."),
        };
        return ok ? ApplicationResult<string>.Success(message) : ApplicationResult<string>.Failure(message);
    }
}
