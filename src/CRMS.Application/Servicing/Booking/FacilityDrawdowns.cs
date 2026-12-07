using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Constants;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Booking;

/// <summary>One drawdown as staff and the API see it.</summary>
public record FacilityDrawdownDto(
    Guid Id, int Sequence, string ExternalId, decimal Amount, DateOnly ValueDate, string? UtilisationReference, string RequestedByName,
    DateTime RequestedAt, Guid? ApprovalRequestId, string? DecidedByName, DateTime? DecidedAt, FacilityDrawdownStatus Status,
    DateTime? SubmittedAt, long? CbsTransactionId, DateOnly? DisbursedOn, decimal? DisbursedAmount, string? Note)
{
    public static FacilityDrawdownDto From(FacilityDrawdown d) => new(d.Id, d.Sequence, d.ExternalId, d.Amount, d.ValueDate,
        d.UtilisationReference, d.RequestedByName, d.RequestedAt, d.ApprovalRequestId, d.DecidedByName, d.DecidedAt, d.Status,
        d.SubmittedAt, d.CbsTransactionId, d.DisbursedOn, d.DisbursedAmount, d.Note);
}

/// <summary>A facility's separate measures and its drawdowns (FR-004, AC-04, BK-13).</summary>
public record FacilityDrawdownsView(
    Guid FacilityId, string FacilityReference, string Currency, decimal? RequestedAmount, decimal? ApprovedEopAmount, decimal ApprovedAmount,
    decimal FacilityLimit, decimal? BookedPrincipal, decimal? DrawnPrincipal, decimal UndrawnAmount, decimal CommittedDrawdowns,
    string Status, IReadOnlyList<FacilityDrawdownDto> Drawdowns);

public static class DrawdownSteps
{
    public const string Off = "Partial drawdowns are switched off (Admin > Financial Controls, BOA decision BD-04).";

    public static Task<bool> OnAsync(IFinancialSwitches switches, CreditFacility facility, CancellationToken ct) =>
        switches.IsOnAsync(FinancialSwitchNames.FacilityPartialDrawdowns, SwitchProgrammes.Of(facility), facility.ProductCode, ct);

    public static FacilityDrawdownsView View(CreditFacility f) => new(f.Id, f.FacilityReference, f.Currency, f.RequestedAmount,
        f.ApprovedEopAmount, f.ApprovedAmount, f.FacilityLimit, f.BookedPrincipal, f.DrawnPrincipal, f.UndrawnAmount, f.CommittedDrawdowns,
        f.Status.ToString(), f.Drawdowns.OrderBy(d => d.Sequence).Select(FacilityDrawdownDto.From).ToList());
}

public record GetFacilityDrawdownsQuery(Guid FacilityId) : IRequest<ApplicationResult<FacilityDrawdownsView>>;

public class GetFacilityDrawdownsHandler : IRequestHandler<GetFacilityDrawdownsQuery, ApplicationResult<FacilityDrawdownsView>>
{
    private readonly ICreditFacilityRepository _facilities;
    public GetFacilityDrawdownsHandler(ICreditFacilityRepository facilities) => _facilities = facilities;

    public async Task<ApplicationResult<FacilityDrawdownsView>> Handle(GetFacilityDrawdownsQuery request, CancellationToken ct = default) =>
        await _facilities.GetByIdAsync(request.FacilityId, ct) is { } f
            ? ApplicationResult<FacilityDrawdownsView>.Success(DrawdownSteps.View(f))
            : ApplicationResult<FacilityDrawdownsView>.Failure("Facility not found.");
}

// ── Request ────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// The booking officer asks to draw part of a booked facility's limit (CRMS-LR-003 FR-004, FR-008, BD-04). The
/// request goes to the approval engine for a second person (GM Finance by default) before anything is sent. A
/// supplier commitment or an unassigned input is never a drawdown by itself (BI-09, BI-10): its reference may be
/// named as evidence, but only an approved drawdown core banking confirms moves drawn principal.
/// </summary>
public record RequestFacilityDrawdownCommand(Guid FacilityId, decimal Amount, DateOnly? ValueDate, string? UtilisationReference,
    Guid UserId, string UserName) : IRequest<ApplicationResult<FacilityDrawdownDto>>;

public class RequestFacilityDrawdownHandler : IRequestHandler<RequestFacilityDrawdownCommand, ApplicationResult<FacilityDrawdownDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly CreateApprovalRequestHandler _createApproval;
    private readonly SubmitApprovalRequestHandler _submitApproval;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;
    private readonly TimeProvider? _clock;

    public RequestFacilityDrawdownHandler(ICreditFacilityRepository facilities, CreateApprovalRequestHandler createApproval,
        SubmitApprovalRequestHandler submitApproval, IFinancialSwitches switches, IRoleRepository roles, IUnitOfWork uow, TimeProvider? clock = null)
    {
        _facilities = facilities;
        _createApproval = createApproval;
        _submitApproval = submitApproval;
        _switches = switches;
        _roles = roles;
        _uow = uow;
        _clock = clock;
    }

    public async Task<ApplicationResult<FacilityDrawdownDto>> Handle(RequestFacilityDrawdownCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<FacilityDrawdownDto> Fail(string e) => ApplicationResult<FacilityDrawdownDto>.Failure(e);
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        if (facility is null)
            return Fail("Facility not found.");
        if (!await DrawdownSteps.OnAsync(_switches, facility, ct))
            return Fail(DrawdownSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, request.UserId, [BookingRoles.MakerRole(facility.Track)], ct))
            return Fail($"Only a {BookingRoles.MakerRole(facility.Track)} can ask for a drawdown.");

        var now = ApprovalHandlerSteps.Now(_clock);
        var asked = facility.RequestDrawdown(request.Amount, request.ValueDate ?? CreditFacility.BankDate(now), request.UtilisationReference,
            request.UserId, request.UserName, now);
        if (asked.IsFailure)
            return Fail(asked.Error);
        try
        {
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Two drawdowns at once read the same facility version; the second is refused (BI-02).
            _facilities.Forget(facility);
            return Fail("Someone else changed this facility a moment ago. Reload it and check what is left to draw.");
        }

        var d = asked.Value;
        var approval = await _createApproval.Handle(new CreateApprovalRequestCommand(
            ApprovalActionType.FacilityDrawdown, facility.Id, null, d.Amount,
            $"Drawdown {d.Sequence} of {facility.Currency} {d.Amount:N2} on {facility.FacilityReference}" +
            (d.UtilisationReference is null ? "." : $", financing {d.UtilisationReference}."),
            request.UserId, request.UserName, SourceTransactionId: d.ExternalId, SubjectReference: d.Id.ToString(),
            IdempotencyKey: $"DRAW-{d.ExternalId}"), ct);
        if (approval.IsSuccess)
            approval = await _submitApproval.Handle(new SubmitApprovalRequestCommand(approval.Data!.Id, request.UserId, request.UserName), ct) is { IsSuccess: true }
                ? approval
                : ApplicationResult<CreateApprovalRequestResult>.Failure("The drawdown's approval request could not be submitted.");
        if (!approval.IsSuccess)
        {
            facility.ChangeDrawdown(d.Id, x => x.Cancel(request.UserId, $"The approval request could not be raised: {approval.Error}"));
            await _uow.SaveChangesAsync(ct);
            return Fail(approval.Error ?? "The approval request could not be raised.");
        }
        facility.ChangeDrawdown(d.Id, x => x.AttachApproval(approval.Data!.Id));
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<FacilityDrawdownDto>.Success(FacilityDrawdownDto.From(d));
    }
}

// ── Decide ─────────────────────────────────────────────────────────────────────────────────────

/// <summary>The second person approves or rejects a drawdown, through the approval engine.</summary>
public record DecideFacilityDrawdownCommand(Guid FacilityId, Guid DrawdownId, bool Approve, string? Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<FacilityDrawdownDto>>;

public class DecideFacilityDrawdownHandler : IRequestHandler<DecideFacilityDrawdownCommand, ApplicationResult<FacilityDrawdownDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRepository _approvals;
    private readonly DecideApprovalHandler _decide;
    private readonly IFinancialSwitches _switches;
    private readonly IUnitOfWork _uow;
    private readonly TimeProvider? _clock;

    public DecideFacilityDrawdownHandler(ICreditFacilityRepository facilities, IApprovalRepository approvals, DecideApprovalHandler decide,
        IFinancialSwitches switches, IUnitOfWork uow, TimeProvider? clock = null)
    {
        _facilities = facilities;
        _approvals = approvals;
        _decide = decide;
        _switches = switches;
        _uow = uow;
        _clock = clock;
    }

    public async Task<ApplicationResult<FacilityDrawdownDto>> Handle(DecideFacilityDrawdownCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<FacilityDrawdownDto> Fail(string e) => ApplicationResult<FacilityDrawdownDto>.Failure(e);
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        var d = facility?.FindDrawdown(request.DrawdownId);
        if (facility is null || d is null)
            return Fail("Drawdown not found.");
        if (!await DrawdownSteps.OnAsync(_switches, facility, ct))
            return Fail(DrawdownSteps.Off);
        if (d.Status != FacilityDrawdownStatus.AwaitingApproval || d.ApprovalRequestId is not { } approvalId)
            return Fail($"This drawdown is {d.Status}; there is nothing to decide.");
        if (request.UserId == d.RequestedByUserId)
            return Fail("You asked for this drawdown, so a second person must decide it.");
        if (!request.Approve && string.IsNullOrWhiteSpace(request.Reason))
            return Fail("Give the reason for rejecting the drawdown.");

        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        if (approval?.CurrentStage is not { } stage)
            return Fail("The drawdown's approval request is not waiting for a decision.");
        var outcome = request.Approve
            ? ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Recommend : ApprovalDecisionOutcome.Approve
            : ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Return : ApprovalDecisionOutcome.Reject;
        var decided = await _decide.Handle(new DecideApprovalCommand(approvalId, stage, outcome, approval.Version, request.Reason,
            request.UserId, request.UserName), ct);
        if (!decided.IsSuccess)
            return Fail(decided.Error ?? "The decision could not be recorded.");

        var after = await _approvals.ReadRequestAsync(approvalId, ct);
        var now = ApprovalHandlerSteps.Now(_clock);
        var moved = after?.Status switch
        {
            ApprovalRequestStatus.Approved => facility.ChangeDrawdown(d.Id, x => x.Approve(request.UserId, request.UserName, now)),
            ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Returned =>
                facility.ChangeDrawdown(d.Id, x => x.Reject(request.UserId, request.UserName, request.Reason ?? "Rejected.", now)),
            _ => Result.Success(),
        };
        if (moved.IsFailure)
            return Fail(moved.Error);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<FacilityDrawdownDto>.Success(FacilityDrawdownDto.From(d));
    }
}

// ── Send to core banking, and read back ──────────────────────────────────────────────────────────

/// <summary>
/// Sends an approved drawdown to core banking as one disbursement under its own reference, then reads the loan
/// back for that reference (FR-007, FR-008): counted only once core banking shows the transaction (BI-03, BI-05).
/// No answer leaves it pending reconciliation, resolved by reading back, never by sending a new one (BI-06).
/// The approval is used once, under the drawdown's reference; sending again after a refusal uses the same one.
/// </summary>
public record ExecuteFacilityDrawdownCommand(Guid FacilityId, Guid DrawdownId, Guid UserId, string UserName)
    : IRequest<ApplicationResult<FacilityDrawdownDto>>;

/// <summary>Reads core banking back for a drawdown whose answer was unclear, and settles it. Sends nothing.</summary>
public record ResolveFacilityDrawdownCommand(Guid FacilityId, Guid DrawdownId, Guid UserId, string UserName)
    : IRequest<ApplicationResult<FacilityDrawdownDto>>;

/// <summary>
/// Two people concluded that a drawdown whose answer was unclear never reached the loan: names the approved
/// "Resolving an unknown posting" request (and its version) whose subject is the drawdown. Sends nothing.
/// </summary>
public record ConcludeFacilityDrawdownNotDisbursedCommand(Guid FacilityId, Guid DrawdownId, Guid ResolutionApprovalId,
    int ResolutionApprovalVersion, Guid UserId, string UserName) : IRequest<ApplicationResult<FacilityDrawdownDto>>;

public class FacilityDrawdownExecution :
    IRequestHandler<ExecuteFacilityDrawdownCommand, ApplicationResult<FacilityDrawdownDto>>,
    IRequestHandler<ResolveFacilityDrawdownCommand, ApplicationResult<FacilityDrawdownDto>>,
    IRequestHandler<ConcludeFacilityDrawdownNotDisbursedCommand, ApplicationResult<FacilityDrawdownDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalGate _approvalGate;
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<FacilityDrawdownExecution> _logger;
    private readonly IFacilityBookingEvents? _events;
    private readonly PostingSettings _settings;
    private readonly TimeProvider? _clock;
    private readonly CRMS.Domain.Services.AuditService? _audit;

    public FacilityDrawdownExecution(ICreditFacilityRepository facilities, IApprovalRepository approvals, IApprovalGate approvalGate,
        IFineractDirectService cbs, IFinancialSwitches switches, IRoleRepository roles, IUnitOfWork uow,
        ILogger<FacilityDrawdownExecution> logger, IFacilityBookingEvents? events = null, PostingSettings? settings = null, TimeProvider? clock = null,
        CRMS.Domain.Services.AuditService? audit = null)
    {
        _facilities = facilities;
        _approvals = approvals;
        _approvalGate = approvalGate;
        _cbs = cbs;
        _switches = switches;
        _roles = roles;
        _uow = uow;
        _logger = logger;
        _events = events;
        _settings = settings ?? new PostingSettings();
        _clock = clock;
        _audit = audit;
    }

    public async Task<ApplicationResult<FacilityDrawdownDto>> Handle(ExecuteFacilityDrawdownCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<FacilityDrawdownDto> Fail(string e) => ApplicationResult<FacilityDrawdownDto>.Failure(e);
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        var d = facility?.FindDrawdown(request.DrawdownId);
        if (facility is null || d is null)
            return Fail("Drawdown not found.");
        if (!await DrawdownSteps.OnAsync(_switches, facility, ct))
            return Fail(DrawdownSteps.Off);
        if (d.Status is FacilityDrawdownStatus.Confirmed)
            return ApplicationResult<FacilityDrawdownDto>.Success(FacilityDrawdownDto.From(d));
        if (d.AwaitsCoreBanking)
            return Fail("This drawdown was already sent and core banking's answer is not settled. Read it back; it is never sent twice.");
        if (d.Status is not (FacilityDrawdownStatus.Approved or FacilityDrawdownStatus.Failed))
            return Fail($"A drawdown that is {d.Status} cannot be sent.");
        if (!await BookingRoles.HoldsAsync(_roles, request.UserId, [BookingRoles.MakerRole(facility.Track)], ct))
            return Fail($"Only a {BookingRoles.MakerRole(facility.Track)} can send a drawdown to core banking.");
        if (facility.CbsLoanId is not { } loanId)
            return Fail("The facility has no core banking loan.");
        // BI-02: what is left to draw, the other drawdowns under way included.
        if (d.Amount > facility.UndrawnAmount - (facility.CommittedDrawdowns - (d.IsOpen ? d.Amount : 0m)))
            return Fail("The drawdown is more than is left to draw on the limit.");

        // A drawdown marked failed is sent again only once a read-back shows its money is not on the loan.
        if (d.Status == FacilityDrawdownStatus.Failed)
        {
            var before = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
            if (before.IsFailure)
                return Fail($"Core banking could not be read to check the earlier attempt is not on the loan, so nothing was sent: {before.Error}");
            if (Disbursement(before.Value, d) is { } landed)
            {
                var counted = facility.ConfirmDrawdown(d.Id, landed.Id, landed.Date, landed.Amount, DateTime.UtcNow);
                await _uow.SaveChangesAsync(ct);
                if (counted && _events is not null)
                    await _events.RaiseAsync(facility, RhshfCallbackEventType.DrawdownConfirmed, null, drawdown: d, ct: ct);
                return ApplicationResult<FacilityDrawdownDto>.Success(FacilityDrawdownDto.From(d));
            }
        }

        if (d.ApprovalRequestId is not { } approvalId)
            return Fail("The drawdown has no approval.");
        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        if (approval is null)
            return Fail("The drawdown's approval cannot be found.");
        // The drawdown's own reference is the execution key: sending it again is not a second use of the approval, but
        // it still passes every other check, the reconciliation hold (MC-024) included.
        var verified = await _approvalGate.VerifyAsync(approvalId, approval.Version, d.Amount, facility.Id, ApprovalActionType.FacilityDrawdown, ct,
            d.ExternalId);
        var again = approval.ExecutionClaimKey == d.ExternalId;
        if (!verified.IsEligible)
            return Fail((verified.Outcome == ApprovalGateOutcome.ReconciliationHold
                ? "The loan is held while its records and core banking disagree: "
                : "The drawdown approval does not hold: ") + string.Join(" ", verified.Problems));
        if (!again)
        {
            var claimed = await _approvalGate.ClaimExecutionAsync(approvalId, approval.Version, d.ExternalId, ct);
            if (claimed.IsFailure)
                return Fail(claimed.Error);
        }

        var now = DateTime.UtcNow;
        var sent = facility.ChangeDrawdown(d.Id, x => x.MarkSubmitted(request.UserId, now));
        if (sent.IsFailure)
            return Fail(sent.Error);
        try
        {
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _facilities.Forget(facility);
            return Fail("Someone else sent this drawdown a moment ago. Reload it.");
        }

        var answer = await _cbs.DisburseTrancheAsync(new FineractTrancheRequest(loanId, d.Amount, d.ValueDate, d.ExternalId), ct);
        if (answer.IsFailure)
            return await SettleAsync(facility, d, "Core banking could not be asked: " + answer.Error, false, ct);
        var a = answer.Value;
        if (!a.Accepted && !a.OutcomeUnknown && !a.AwaitingCoreBankingApproval)
        {
            facility.ChangeDrawdown(d.Id, x => x.MarkFailed(a.Error ?? "Core banking refused the drawdown."));
            await _uow.SaveChangesAsync(ct);
            return Fail($"Core banking did not disburse the drawdown: {a.Error}");
        }
        return await SettleAsync(facility, d,
            a.AwaitingCoreBankingApproval || a.OutcomeUnknown ? a.Error ?? "Core banking did not answer." : null, a.AwaitingCoreBankingApproval, ct);
    }

    /// <summary>The disbursement core banking holds under the drawdown's own reference, if any.</summary>
    private static FineractLoanTransaction? Disbursement(FineractLoanWithTransactions loan, FacilityDrawdown d) =>
        loan.Transactions.FirstOrDefault(t => t.ExternalId == d.ExternalId && t.TypeId == FineractLoanTransaction.Disbursement && !t.ManuallyReversed);

    /// <summary>Who may read an unclear drawdown back: the track's booking maker, Financial Control or GM Finance.</summary>
    public static IReadOnlyList<string> ReadBackRoles(FacilityTrack track) =>
        [BookingRoles.MakerRole(track), Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.GMFinance];

    /// <summary>Who may conclude, under a two-person approval, that an unclear drawdown never reached the loan (as for
    /// an unknown posting).</summary>
    public static readonly IReadOnlyList<string> ConcludeRoles = [Roles.FinancialControlChecker, Roles.GMFinance];

    public async Task<ApplicationResult<FacilityDrawdownDto>> Handle(ResolveFacilityDrawdownCommand request, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        var d = facility?.FindDrawdown(request.DrawdownId);
        if (facility is null || d is null)
            return ApplicationResult<FacilityDrawdownDto>.Failure("Drawdown not found.");
        if (!await DrawdownSteps.OnAsync(_switches, facility, ct))
            return ApplicationResult<FacilityDrawdownDto>.Failure(DrawdownSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, request.UserId, ReadBackRoles(facility.Track), ct))
            return ApplicationResult<FacilityDrawdownDto>.Failure(
                $"Only a {BookingRoles.MakerRole(facility.Track)}, Financial Control or GM Finance can read a drawdown back.");
        if (!d.AwaitsCoreBanking)
            return ApplicationResult<FacilityDrawdownDto>.Success(FacilityDrawdownDto.From(d));
        return await SettleAsync(facility, d, null, false, request.UserId, request.UserName, ct);
    }

    /// <summary>
    /// Two people concluded that a drawdown whose answer was unclear never reached the loan, as for an unknown posting
    /// (CRMS-LR-013): an approved "Resolving an unknown posting" request for this facility and the drawdown's amount,
    /// whose subject names the drawdown, decided by people other than its raiser; the person concluding is Financial
    /// Control's checker or GM Finance. Only once the settle time (Posting:UnknownSettleMinutes) has passed since the
    /// send, never while core banking holds it for its own approval, and only if a fresh read-back still does not show
    /// it. It is then Failed, and may be sent again under the same reference. Sends nothing.
    /// </summary>
    public async Task<ApplicationResult<FacilityDrawdownDto>> Handle(ConcludeFacilityDrawdownNotDisbursedCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<FacilityDrawdownDto> Fail(string e) => ApplicationResult<FacilityDrawdownDto>.Failure(e);
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        var d = facility?.FindDrawdown(request.DrawdownId);
        if (facility is null || d is null)
            return Fail("Drawdown not found.");
        if (!await DrawdownSteps.OnAsync(_switches, facility, ct))
            return Fail(DrawdownSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, request.UserId, ConcludeRoles, ct))
            return Fail("Only a Financial Control checker or GM Finance can conclude that a drawdown was never disbursed.");
        if (d.Status == FacilityDrawdownStatus.AwaitingCoreBankingApproval)
            return Fail("Core banking holds this drawdown for approval by a second user there, so it may still be disbursed. " +
                        "Approve or reject it in core banking, then read it back.");
        if (d.Status != FacilityDrawdownStatus.PendingReconciliation)
            return Fail($"Only a drawdown pending reconciliation can be concluded as not disbursed; this one is {d.Status}.");
        var now = _clock?.GetUtcNow().UtcDateTime ?? DateTime.UtcNow;
        if (d.SubmittedAt is not { } sentAt || now - sentAt < _settings.UnknownSettle)
            return Fail($"The drawdown was sent less than {_settings.UnknownSettle.TotalMinutes:0} minutes ago, and core banking may still show it. Read it back later.");

        var approval = await _approvals.ReadRequestAsync(request.ResolutionApprovalId, ct);
        if (approval is null || approval.ActionType != ApprovalActionType.UnknownPostingResolution)
            return Fail("Name an approved request to resolve an unknown outcome (Resolving an unknown posting) for this drawdown.");
        if (!NamesDrawdown(approval.SubjectReference, d))
            return Fail($"The resolution approval is for {approval.SubjectReference ?? "nothing named"}, not drawdown {d.ExternalId}.");
        var key = ResolutionKey(d);
        var verified = await _approvalGate.VerifyAsync(request.ResolutionApprovalId, request.ResolutionApprovalVersion, d.Amount, facility.Id,
            ApprovalActionType.UnknownPostingResolution, ct, key);
        if (!verified.IsEligible)
            return Fail((verified.Outcome == ApprovalGateOutcome.ReconciliationHold
                ? "The loan is held while its records and core banking disagree: "
                : "The resolution approval does not hold: ") + string.Join(" ", verified.Problems));

        // A fresh read-back first: if core banking shows it now, it is counted and the approval is not used.
        var loan = await _cbs.GetLoanWithTransactionsAsync(facility.CbsLoanId!.Value, ct);
        if (loan.IsFailure)
            return Fail($"Core banking could not be read back, so nothing was concluded: {loan.Error}");
        if (Disbursement(loan.Value, d) is not null)
            return await SettleAsync(facility, d, null, false, ct);

        if (approval.ExecutionClaimKey != key)
        {
            var claimed = await _approvalGate.ClaimExecutionAsync(request.ResolutionApprovalId, request.ResolutionApprovalVersion, key, ct);
            if (claimed.IsFailure)
                return Fail(claimed.Error);
        }
        var concluded = facility.ChangeDrawdown(d.Id, x => x.ConcludeNotDisbursed(request.ResolutionApprovalId,
            "Read back after the settle time: core banking holds no disbursement under this reference, and two people concluded it was never " +
            "disbursed. It may be sent again under the same reference."));
        if (concluded.IsFailure)
            return Fail(concluded.Error);
        try
        {
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _facilities.Forget(facility);
            return Fail("Someone else changed this drawdown a moment ago. Reload it.");
        }
        _logger.LogWarning("Facility {Reference}: drawdown {Drawdown} concluded as never disbursed under approval {Approval} by {User}.",
            facility.FacilityReference, d.ExternalId, request.ResolutionApprovalId, request.UserName);
        return ApplicationResult<FacilityDrawdownDto>.Success(FacilityDrawdownDto.From(d));
    }

    /// <summary>The execution key a drawdown's not-disbursed resolution claims its approval under.</summary>
    public static string ResolutionKey(FacilityDrawdown d) => $"RESOLVE-DRAW:{d.Id:N}";

    /// <summary>The resolution approval's subject names this drawdown: its id or its reference.</summary>
    public static bool NamesDrawdown(string? subject, FacilityDrawdown d) =>
        subject?.Trim() is { Length: > 0 } s
        && (string.Equals(s, d.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || string.Equals(s, d.Id.ToString("N"), StringComparison.OrdinalIgnoreCase)
            || string.Equals(s, d.ExternalId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reads the loan back and settles the drawdown by its reference: found, it is counted (once). Not found, it is
    /// never concluded here: a drawdown just sent waits as pending reconciliation, or as awaiting core banking's own
    /// approval when core banking said so. Concluding that it was never disbursed takes two people (above).
    /// </summary>
    private Task<ApplicationResult<FacilityDrawdownDto>> SettleAsync(CreditFacility facility, FacilityDrawdown d, string? unclear,
        bool awaitingCoreBankingApproval, CancellationToken ct) =>
        SettleAsync(facility, d, unclear, awaitingCoreBankingApproval, null, "CRMS", ct);

    /// <summary>
    /// The nightly reconciliation's pass over one facility's drawdowns waiting on core banking (sent, unclear, or held for
    /// core banking's own approval): each is read back and, when not on the loan, checked against core banking's approval
    /// queue. Sends nothing. Returns how many changed status.
    /// </summary>
    public async Task<int> SettleWaitingAsync(CreditFacility facility, CancellationToken ct = default)
    {
        if (facility.CbsLoanId is null || !await DrawdownSteps.OnAsync(_switches, facility, ct))
            return 0;
        var changed = 0;
        foreach (var d in facility.Drawdowns.Where(x => x.Status is FacilityDrawdownStatus.AwaitingCoreBankingApproval
                     or FacilityDrawdownStatus.PendingReconciliation).OrderBy(x => x.Sequence).ToList())
        {
            var before = d.Status;
            await SettleAsync(facility, d, null, false, null, "Nightly reconciliation", ct);
            if (d.Status != before) changed++;
        }
        return changed;
    }

    private async Task<ApplicationResult<FacilityDrawdownDto>> SettleAsync(CreditFacility facility, FacilityDrawdown d, string? unclear,
        bool awaitingCoreBankingApproval, Guid? actorUserId, string actorName, CancellationToken ct)
    {
        var loan = await _cbs.GetLoanWithTransactionsAsync(facility.CbsLoanId!.Value, ct);
        var tx = loan.IsSuccess ? Disbursement(loan.Value, d) : null;
        var now = DateTime.UtcNow;
        if (tx is not null)
        {
            var counted = facility.ConfirmDrawdown(d.Id, tx.Id, tx.Date, tx.Amount, now);
            await _uow.SaveChangesAsync(ct);
            if (counted && _events is not null)
                await _events.RaiseAsync(facility, RhshfCallbackEventType.DrawdownConfirmed, null, drawdown: d, ct: ct);
            return ApplicationResult<FacilityDrawdownDto>.Success(FacilityDrawdownDto.From(d));
        }

        if (d.Status == FacilityDrawdownStatus.Submitted)
        {
            var note = unclear ?? (loan.IsFailure ? $"The loan could not be read back: {loan.Error}" : "Not yet shown by core banking.");
            facility.ChangeDrawdown(d.Id, x => awaitingCoreBankingApproval ? x.MarkAwaitingCoreBankingApproval(note) : x.MarkUnconfirmed(note));
        }
        else if (loan.IsSuccess)
        {
            // Not on the loan, and not just sent: ask core banking's own approval queue whether it is still held there, or
            // was rejected or deleted there (then it never ran, has failed, and frees its share of the limit).
            var waitedAs = d.Status;
            var (verdict, detail) = await CoreBankingHolds.SettleDrawdownAsync(_cbs, facility, d, ct);
            if (verdict == CoreBankingHoldVerdict.Refused)
            {
                await _uow.SaveChangesAsync(ct);
                await AuditRefusedAsync(facility, d, waitedAs, detail, actorUserId, actorName, ct);
                _logger.LogWarning("Facility {Reference}: drawdown {Drawdown} refused in core banking; failed. {Detail}",
                    facility.FacilityReference, d.ExternalId, detail);
                return ApplicationResult<FacilityDrawdownDto>.Failure(detail);
            }
            if (verdict == CoreBankingHoldVerdict.StillHeld)
            {
                await _uow.SaveChangesAsync(ct);
                return ApplicationResult<FacilityDrawdownDto>.Failure(
                    $"{detail} Approve or reject it in core banking, then read it back; it is never sent twice.");
            }
        }
        await _uow.SaveChangesAsync(ct);
        _logger.LogWarning("Facility {Reference}: drawdown {Drawdown} not shown by core banking; {Status}.", facility.FacilityReference, d.ExternalId, d.Status);
        return d.Status == FacilityDrawdownStatus.AwaitingCoreBankingApproval
            ? ApplicationResult<FacilityDrawdownDto>.Failure(
                "Core banking holds the drawdown for approval by a second user there. Approve or reject it in core banking, then read it back; it is never sent twice.")
            : ApplicationResult<FacilityDrawdownDto>.Failure(
                "Core banking did not confirm the drawdown. It is pending reconciliation: read it back later; it is never sent twice. " +
                "Concluding that it was never disbursed needs a two-person approval.");
    }

    /// <summary>The audit row for a drawdown core banking's own checker refused: who saw it, and what the queue said.</summary>
    private async Task AuditRefusedAsync(CreditFacility facility, FacilityDrawdown d, FacilityDrawdownStatus before, string detail,
        Guid? actorUserId, string actorName,
        CancellationToken ct)
    {
        if (_audit is null) return;
        try
        {
            await _audit.LogAsync(AuditAction.StatusChange, AuditCategory.Integration,
                $"Drawdown {d.ExternalId} on {facility.FacilityReference} failed: {detail}", "FacilityDrawdown", d.Id, d.ExternalId,
                actorUserId, actorName,
                oldValues: new { Status = before.ToString() },
                newValues: new { Status = d.Status.ToString(), d.Amount, FacilityId = facility.Id }, ct: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Facility {Reference}: the audit row for drawdown {Drawdown} could not be written.", facility.FacilityReference, d.ExternalId);
        }
    }
}
