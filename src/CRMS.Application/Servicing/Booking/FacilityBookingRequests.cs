using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Booking;

public static class BookingSteps
{
    public const string MakerCheckerOff =
        "Booking requests are switched off (Admin > Financial Controls, \"Booking: request and independent approval\"). Book from the case as before.";

    /// <summary>The booking switch, read through the canonical switch programme. Before a facility exists the case's own
    /// programme and product stand in, so a switch scoped to a programme or product reads the same before and after.</summary>
    public static Task<bool> MakerCheckerOnAsync(IFinancialSwitches switches, FacilityTrack track, CreditFacility? facility, CancellationToken ct,
        CreditFacilityOrigin? origin = null) =>
        switches.IsOnAsync(FinancialSwitchNames.FacilityBookingMakerChecker, FacilityBookingGate.ProgrammeOf(track, facility, origin?.Programme),
            facility?.ProductCode ?? origin?.ProductCode, ct);
}

// ── Raise ──────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// The booking maker raises a booking request (CRMS-LR-003 FR-005). The case must pass the readiness check,
/// which is sealed on the request as its conditions evidence; the facility is recorded (or found) so the
/// request names it; and the request goes to the approval engine for the independent checker (GM Finance by
/// default). The same idempotency key gives the same request back (BK-06, BK-28); a second open request for
/// the facility is refused (BI-04).
/// </summary>
public record RaiseFacilityBookingRequestCommand(
    FacilityTrack Track,
    Guid SourceId,
    Guid UserId,
    string UserName,
    decimal? Amount = null,
    DateOnly? RequiredBookingDate = null,
    FacilityDrawdownBasis DrawdownBasis = FacilityDrawdownBasis.FullAtBooking,
    decimal? InitialDrawdownAmount = null,
    string? Note = null,
    string? IdempotencyKey = null,
    string? CorrelationId = null) : IRequest<ApplicationResult<FacilityBookingRequestDto>>;

public class RaiseFacilityBookingRequestHandler : IRequestHandler<RaiseFacilityBookingRequestCommand, ApplicationResult<FacilityBookingRequestDto>>
{
    private readonly IFacilityCaseOrigins _origins;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFacilityBookingRequestRepository _requests;
    private readonly GetFacilityBookingReadinessHandler _readiness;
    private readonly CreateApprovalRequestHandler _createApproval;
    private readonly SubmitApprovalRequestHandler _submitApproval;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;
    private readonly IFacilityBookingEvents? _events;
    private readonly TimeProvider? _clock;

    public RaiseFacilityBookingRequestHandler(IFacilityCaseOrigins origins, ICreditFacilityRepository facilities,
        IFacilityBookingRequestRepository requests, GetFacilityBookingReadinessHandler readiness, CreateApprovalRequestHandler createApproval,
        SubmitApprovalRequestHandler submitApproval, IFinancialSwitches switches, IRoleRepository roles, IUnitOfWork uow,
        IFacilityBookingEvents? events = null, TimeProvider? clock = null)
    {
        _origins = origins;
        _facilities = facilities;
        _requests = requests;
        _readiness = readiness;
        _createApproval = createApproval;
        _submitApproval = submitApproval;
        _switches = switches;
        _roles = roles;
        _uow = uow;
        _events = events;
        _clock = clock;
    }

    public async Task<ApplicationResult<FacilityBookingRequestDto>> Handle(RaiseFacilityBookingRequestCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<FacilityBookingRequestDto> Fail(string e) => ApplicationResult<FacilityBookingRequestDto>.Failure(e);
        var now = ApprovalHandlerSteps.Now(_clock);

        var origin = await _origins.BuildAsync(request.Track, request.SourceId, ct: ct);
        if (origin.IsFailure)
            return Fail(origin.Error);
        var facility = await _facilities.GetBySourceAsync(origin.Value.Track, origin.Value.SourceId, origin.Value.Cycle, ct);

        // BK-25: the new path is refused while its switch is off.
        if (!await BookingSteps.MakerCheckerOnAsync(_switches, request.Track, facility, ct, origin.Value))
            return Fail(BookingSteps.MakerCheckerOff);
        var programme = FacilityBookingGate.ProgrammeOf(request.Track, facility, origin.Value.Programme);
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, programme, ct))
            return Fail(ApprovalHandlerSteps.EngineOff);
        // BK-30: the maker's role is read from the database here; an administrator has no booking role by being one.
        if (!await BookingRoles.HoldsAsync(_roles, request.UserId, [BookingRoles.MakerRole(request.Track)], ct))
            return Fail($"Only a {BookingRoles.MakerRole(request.Track)} can raise a booking request on a {BookingRoles.TrackLabel(request.Track)} loan.");

        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? $"BOOK-{origin.Value.FacilityReference}-{Guid.NewGuid():N}" : request.IdempotencyKey.Trim();
        if (await _requests.GetByIdempotencyKeyAsync(key, ct) is { } earlier)
            return earlier.FacilityId == facility?.Id && (request.Amount is null || request.Amount == earlier.Amount) && request.DrawdownBasis == earlier.DrawdownBasis
                ? ApplicationResult<FacilityBookingRequestDto>.Success(FacilityBookingRequestDto.From(earlier, alreadyExisted: true))
                : Fail($"That key was already used for booking request {earlier.Reference}, for something else. Nothing new was raised.");

        if (request.DrawdownBasis == FacilityDrawdownBasis.Progressive)
        {
            if (request.Track != FacilityTrack.Rhshf)
                return Fail("Progressive drawdowns are offered on RH-SHF facilities only; corporate and NAMP loans are drawn in full at booking.");
            if (!await _switches.IsOnAsync(FinancialSwitchNames.FacilityPartialDrawdowns, programme, facility?.ProductCode ?? origin.Value.ProductCode, ct))
                return Fail("Partial drawdowns are switched off (BOA decision BD-04). Book the facility in full.");
        }

        var amount = request.Amount ?? origin.Value.ApprovedAmount;
        var readiness = await _readiness.Handle(new GetFacilityBookingReadinessQuery(request.Track, request.SourceId, amount), ct);
        if (!readiness.IsSuccess)
            return Fail(readiness.Error ?? "The booking readiness could not be checked.");
        var failing = readiness.Data!.Conditions.Where(c => !c.Passed).ToList();
        if (failing.Count > 0)
            return Fail("This loan is not ready to book: " + string.Join("; ", failing.Select(c => c.Detail is null ? c.Description : $"{c.Description} ({c.Detail})")) + ".");

        if (facility is null)
        {
            var created = CreditFacility.Create(origin.Value);
            if (created.IsFailure)
                return Fail(created.Error);
            facility = created.Value;
            await _facilities.AddAsync(facility, ct);
        }
        else
        {
            // BK-20: never book one borrower's or programme's loan on a facility recorded for another.
            if (!string.Equals(facility.BorrowerPartyName.Trim(), origin.Value.BorrowerPartyName.Trim(), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(facility.BorrowerPartyId ?? "", origin.Value.BorrowerPartyId ?? "", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(facility.Programme ?? "", origin.Value.Programme ?? "", StringComparison.OrdinalIgnoreCase))
                return Fail("The facility already recorded for this case names a different borrower or programme. It must be put right before booking.");
            if (await _requests.GetOpenForFacilityAsync(facility.Id, ct) is { } open)
                return Fail($"Booking request {open.Reference} is already open for this loan ({FacilityBookingRequest.Describe(open.Status)}). One booking per loan.");
        }

        var raised = FacilityBookingRequest.Raise(new FacilityBookingRequestDraft(
            facility, amount, request.RequiredBookingDate ?? CreditFacility.BankDate(now), request.DrawdownBasis, request.InitialDrawdownAmount,
            FacilityBookingGate.Evidence(readiness.Data), request.CorrelationId ?? "", key, request.UserId, request.UserName, request.Note), now);
        if (raised.IsFailure)
            return Fail(raised.Error);
        var booking = raised.Value;
        await _requests.AddAsync(booking, ct);
        // BI-04, BK-07: two makers at once both pass the check above; the unique open slot refuses the second.
        if (!await _requests.TrySaveAsync(ct))
        {
            var winner = await _requests.GetOpenForFacilityAsync(facility.Id, ct);
            return Fail(winner is null
                ? "The booking request could not be saved. Try again."
                : $"Booking request {winner.Reference} was raised for this loan a moment ago. One booking per loan.");
        }

        var approval = await _createApproval.Handle(new CreateApprovalRequestCommand(
            ApprovalActionType.FacilityBooking, facility.Id, null, amount,
            $"Book {facility.FacilityReference} for {facility.Currency} {amount:N2} ({booking.DrawdownBasis}); booking request {booking.Reference}.",
            request.UserId, request.UserName, SourceTransactionId: booking.Reference, SubjectReference: booking.Id.ToString(),
            CorrelationId: booking.CorrelationId, IdempotencyKey: $"BOOK-{booking.Id:N}"), ct);
        if (!approval.IsSuccess)
            return await Abandon(booking, approval.Error ?? "The approval request could not be raised.", request, now, ct);
        var submitted = await _submitApproval.Handle(new SubmitApprovalRequestCommand(approval.Data!.Id, request.UserId, request.UserName), ct);
        if (!submitted.IsSuccess)
            return await Abandon(booking, submitted.Error ?? "The approval request could not be submitted.", request, now, ct);
        booking.AttachApproval(approval.Data.Id, approval.Data.Reference);
        await _uow.SaveChangesAsync(ct);

        if (_events is not null)
            await _events.RaiseAsync(facility, RhshfCallbackEventType.BookingRequested, booking, ct: ct);
        return ApplicationResult<FacilityBookingRequestDto>.Success(FacilityBookingRequestDto.From(booking));
    }

    /// <summary>The approval could not be raised: the request is withdrawn so it does not hold the loan's one open slot.</summary>
    private async Task<ApplicationResult<FacilityBookingRequestDto>> Abandon(FacilityBookingRequest booking, string error,
        RaiseFacilityBookingRequestCommand request, DateTime now, CancellationToken ct)
    {
        booking.Cancel(request.UserId, request.UserName, $"The approval request could not be raised: {error}", now);
        await _requests.TrySaveAsync(ct);
        return ApplicationResult<FacilityBookingRequestDto>.Failure(error);
    }
}

// ── Decide ─────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// The independent checker approves or rejects a booking request (CRMS-LR-003 FR-006, BK-05). The decision is the
/// approval engine's: it refuses the maker, anyone without the stage's role (GM Finance by default), and an
/// administrator who does not hold it. Before an approval, the case is checked again against the current offer
/// (BK-08, BK-09): a request whose offer or amount has moved on, or whose case is no longer ready, is not approved.
/// </summary>
public record DecideFacilityBookingRequestCommand(Guid RequestId, bool Approve, string? Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<FacilityBookingRequestDto>>;

public class DecideFacilityBookingRequestHandler : IRequestHandler<DecideFacilityBookingRequestCommand, ApplicationResult<FacilityBookingRequestDto>>
{
    private readonly IFacilityBookingRequestRepository _requests;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRepository _approvals;
    private readonly DecideApprovalHandler _decide;
    private readonly GetFacilityBookingReadinessHandler _readiness;
    private readonly IFinancialSwitches _switches;
    private readonly IFacilityBookingEvents? _events;
    private readonly TimeProvider? _clock;

    public DecideFacilityBookingRequestHandler(IFacilityBookingRequestRepository requests, ICreditFacilityRepository facilities,
        IApprovalRepository approvals, DecideApprovalHandler decide, GetFacilityBookingReadinessHandler readiness, IFinancialSwitches switches,
        IFacilityBookingEvents? events = null, TimeProvider? clock = null)
    {
        _requests = requests;
        _facilities = facilities;
        _approvals = approvals;
        _decide = decide;
        _readiness = readiness;
        _switches = switches;
        _events = events;
        _clock = clock;
    }

    public async Task<ApplicationResult<FacilityBookingRequestDto>> Handle(DecideFacilityBookingRequestCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<FacilityBookingRequestDto> Fail(string e) => ApplicationResult<FacilityBookingRequestDto>.Failure(e);
        var booking = await _requests.GetByIdAsync(request.RequestId, ct);
        if (booking is null)
            return Fail("Booking request not found.");
        var facility = await _facilities.GetByIdAsync(booking.FacilityId, ct);
        if (facility is null)
            return Fail("The booking request's facility cannot be found.");
        if (!await BookingSteps.MakerCheckerOnAsync(_switches, booking.Track, facility, ct))
            return Fail(BookingSteps.MakerCheckerOff);
        if (booking.Status != FacilityBookingRequestStatus.AwaitingApproval)
            return Fail($"Booking request {booking.Reference} is {FacilityBookingRequest.Describe(booking.Status)}; there is nothing to decide.");
        if (booking.ApprovalRequestId is not { } approvalId)
            return Fail("The booking request has no approval request.");
        // BK-05: checked here too, before the engine is asked.
        if (request.UserId == booking.RequestedByUserId)
            return Fail("You raised this booking request, so a second person must decide it.");
        if (!request.Approve && string.IsNullOrWhiteSpace(request.Reason))
            return Fail("Give the reason for rejecting the booking.");

        if (request.Approve)
        {
            // FR-010, BK-08: the request stands on the offer and amount of its day.
            if (booking.ApprovedAmount != facility.ApprovedAmount || booking.OfferId != facility.OfferId)
                return Fail("The offer or approved amount has changed since this request was raised. Reject it; the maker raises a new one.");
            var ready = await _readiness.Handle(new GetFacilityBookingReadinessQuery(booking.Track, booking.SourceId, booking.Amount), ct);
            if (!ready.IsSuccess)
                return Fail(ready.Error ?? "The booking readiness could not be checked.");
            var failing = ready.Data!.Conditions.Where(c => !c.Passed).ToList();
            if (failing.Count > 0)
                return Fail("The loan is no longer ready to book: " + string.Join("; ", failing.Select(c => c.Detail is null ? c.Description : $"{c.Description} ({c.Detail})")) + ".");
        }

        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        if (approval?.CurrentStage is not { } stage)
            return Fail("The approval request is not waiting for a decision.");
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
            ApprovalRequestStatus.Approved => booking.MarkApproved(request.UserId, request.UserName, request.Reason, now),
            ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Returned => booking.MarkRejected(request.UserId, request.UserName,
                request.Reason ?? "Rejected.", now),
            _ => Domain.Common.Result.Success(),
        };
        if (moved.IsFailure)
            return Fail(moved.Error);
        if (!await _requests.TrySaveAsync(ct))
            return Fail("Someone else changed this booking request a moment ago. Reload it.");

        if (_events is not null && booking.Status == FacilityBookingRequestStatus.Approved)
            await _events.RaiseAsync(facility, RhshfCallbackEventType.BookingApproved, booking, ct: ct);
        return ApplicationResult<FacilityBookingRequestDto>.Success(FacilityBookingRequestDto.From(booking));
    }
}

// ── Cancel ─────────────────────────────────────────────────────────────────────────────────────

/// <summary>The maker withdraws a booking request before anything has gone to core banking (BK-21).</summary>
public record CancelFacilityBookingRequestCommand(Guid RequestId, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<FacilityBookingRequestDto>>;

public class CancelFacilityBookingRequestHandler : IRequestHandler<CancelFacilityBookingRequestCommand, ApplicationResult<FacilityBookingRequestDto>>
{
    private readonly IFacilityBookingRequestRepository _requests;
    private readonly CancelApprovalRequestHandler _cancelApproval;
    private readonly IApprovalRepository _approvals;
    private readonly TimeProvider? _clock;

    public CancelFacilityBookingRequestHandler(IFacilityBookingRequestRepository requests, CancelApprovalRequestHandler cancelApproval,
        IApprovalRepository approvals, TimeProvider? clock = null)
    {
        _requests = requests;
        _cancelApproval = cancelApproval;
        _approvals = approvals;
        _clock = clock;
    }

    public async Task<ApplicationResult<FacilityBookingRequestDto>> Handle(CancelFacilityBookingRequestCommand request, CancellationToken ct = default)
    {
        var booking = await _requests.GetByIdAsync(request.RequestId, ct);
        if (booking is null)
            return ApplicationResult<FacilityBookingRequestDto>.Failure("Booking request not found.");
        var cancelled = booking.Cancel(request.UserId, request.UserName, request.Reason, ApprovalHandlerSteps.Now(_clock));
        if (cancelled.IsFailure)
            return ApplicationResult<FacilityBookingRequestDto>.Failure(cancelled.Error);
        // The booking and a cancellation racing it: only one save lands (BK-21).
        if (!await _requests.TrySaveAsync(ct))
            return ApplicationResult<FacilityBookingRequestDto>.Failure("The booking moved on a moment ago (it may have been sent to core banking). Reload it.");
        if (booking.ApprovalRequestId is { } approvalId && (await _approvals.ReadRequestAsync(approvalId, ct))?.IsOpen == true)
            await _cancelApproval.Handle(new CancelApprovalRequestCommand(approvalId, request.Reason, request.UserId, request.UserName), ct);
        return ApplicationResult<FacilityBookingRequestDto>.Success(FacilityBookingRequestDto.From(booking));
    }
}

// ── Pending reconciliation: read back, never book again ──────────────────────────────────────────

/// <summary>
/// Settles a booking whose outcome core banking never confirmed (CRMS-LR-003 FR-007, BD-09, BK-10, BK-11, BI-06):
/// the loan is looked up by the facility's reference and read back. Found and disbursed, the facility is recorded
/// as booked on that same loan; found and not disbursed, it waits on that loan; not found, it is safe to send the
/// same instruction again. Nothing is ever booked from here. Needs FacilityBookingReconciliation on.
/// </summary>
/// <param name="OnlyWhenSettled">The nightly pass: records nothing while a step is still held in core banking's own approval queue,
/// or while the loan is merely not disbursed; records what core banking's checker settled (rejected, deleted, or run).</param>
public record ResolveFacilityBookingCommand(Guid FacilityId, Guid UserId, string UserName, bool OnlyWhenSettled = false)
    : IRequest<ApplicationResult<FacilityBookingResolutionDto>>;

public record FacilityBookingResolutionDto(string Outcome, string Detail, string FacilityStatus, long? CbsLoanId, string? NextAction);

public class ResolveFacilityBookingHandler : IRequestHandler<ResolveFacilityBookingCommand, ApplicationResult<FacilityBookingResolutionDto>>
{
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFacilityBookingRequestRepository _requests;
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialSwitches _switches;
    private readonly IUnitOfWork _uow;
    private readonly IFacilityBookingEvents? _events;
    private readonly ILogger<ResolveFacilityBookingHandler> _logger;
    private readonly CRMS.Domain.Services.AuditService? _audit;

    public ResolveFacilityBookingHandler(ICreditFacilityRepository facilities, IFacilityBookingRequestRepository requests, IFineractDirectService cbs,
        IFinancialSwitches switches, IUnitOfWork uow, ILogger<ResolveFacilityBookingHandler> logger, IFacilityBookingEvents? events = null,
        CRMS.Domain.Services.AuditService? audit = null)
    {
        _facilities = facilities;
        _requests = requests;
        _cbs = cbs;
        _switches = switches;
        _uow = uow;
        _logger = logger;
        _events = events;
        _audit = audit;
    }

    public async Task<ApplicationResult<FacilityBookingResolutionDto>> Handle(ResolveFacilityBookingCommand request, CancellationToken ct = default)
    {
        static ApplicationResult<FacilityBookingResolutionDto> Fail(string e) => ApplicationResult<FacilityBookingResolutionDto>.Failure(e);
        if (!await _switches.SwitchedOnAsync(FinancialSwitchNames.FacilityBookingReconciliation, ct))
            return Fail("Booking reconciliation is switched off (Admin > Financial Controls).");
        var facility = await _facilities.GetByIdAsync(request.FacilityId, ct);
        if (facility is null)
            return Fail("Facility not found.");
        if (facility.IsLive)
            return ApplicationResult<FacilityBookingResolutionDto>.Success(new("AlreadyBooked",
                $"Core banking loan {facility.CbsLoanAccountNumber ?? facility.CbsLoanId?.ToString()} is already recorded.", facility.Status.ToString(), facility.CbsLoanId, null));

        var found = await _cbs.FindLoanIdByExternalIdAsync(facility.FacilityReference, ct);
        if (found.IsFailure)
            return Fail($"Core banking could not be asked ({found.Error}). Nothing was changed; try again later. Do not book again.");

        var now = DateTime.UtcNow;
        FacilityBookingAttemptDetails attempt;
        string outcome, detail, next;
        string? refused = null;
        if (found.Value is not { } loanId)
        {
            // No loan yet may mean its creation is parked for core banking's own checker: never "no loan" while it waits.
            var (verdict, held, since) = await CoreBankingHolds.ReadBookingAsync(_cbs, facility, null, ct);
            if (verdict == CoreBankingHoldVerdict.StillHeld)
            {
                if (request.OnlyWhenSettled)
                    return ApplicationResult<FacilityBookingResolutionDto>.Success(new("HeldInCoreBanking", held, facility.Status.ToString(), null,
                        "Approve or reject it in core banking."));
                attempt = new FacilityBookingAttemptDetails(FacilityBookingOutcome.AwaitingCoreBankingApproval, request.UserId, request.UserName,
                    ErrorText: $"Read back: {held}", AttemptedAt: now);
                outcome = "HeldInCoreBanking";
                detail = held + (since is { } s ? $" Waiting {CoreBankingHolds.Age(s, now)}." : "");
                next = "Have core banking's checker approve or reject it, then read it back here. Do not book again.";
            }
            else if (verdict == CoreBankingHoldVerdict.LogUnavailable && request.OnlyWhenSettled)
            {
                return Fail(held);
            }
            else
            {
                if (verdict == CoreBankingHoldVerdict.Refused) refused = held;
                attempt = new FacilityBookingAttemptDetails(FacilityBookingOutcome.Failed, request.UserId, request.UserName,
                    ErrorText: $"Read back: core banking holds no loan under reference {facility.FacilityReference}." + (refused is null ? "" : $" {refused}"),
                    AttemptedAt: now);
                outcome = refused is null ? "NoLoan" : "RefusedInCoreBanking";
                detail = $"Core banking holds no loan under {facility.FacilityReference}." + (refused is null ? "" : $" {refused}");
                next = "Book again from the case: the same instruction and reference are sent, and core banking refuses a second loan with it.";
            }
        }
        else
        {
            var loan = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
            if (loan.IsFailure)
                return Fail($"Core banking holds loan {loanId} for this facility, but it could not be read back ({loan.Error}). Nothing was changed.");
            var l = loan.Value.Loan;
            var disbursements = loan.Value.Transactions.Where(t => t.TypeId == FineractLoanTransaction.Disbursement && !t.ManuallyReversed).ToList();
            var disbursed = disbursements.Count > 0;
            var approved = l.ApprovedPrincipal > 0 && (disbursed || l.Status.Contains("Approved", StringComparison.OrdinalIgnoreCase));
            attempt = new FacilityBookingAttemptDetails(
                disbursed ? FacilityBookingOutcome.Disbursed : FacilityBookingOutcome.CreatedNotDisbursed, request.UserId, request.UserName,
                CbsLoanId: loanId, CbsLoanAccountNumber: string.IsNullOrWhiteSpace(l.AccountNo) ? null : l.AccountNo, CbsClientId: loan.Value.ClientId,
                Resumed: true, CoreBankingApproved: approved,
                Principal: disbursed ? disbursements.Sum(t => t.Amount) : l.ApprovedPrincipal,
                ErrorText: disbursed ? "Read back from core banking: the loan was disbursed." : $"Read back from core banking: the loan is {l.Status}, not disbursed.",
                AttemptedAt: now, DisbursedOn: disbursed ? disbursements.Min(t => t.Date) : null);
            outcome = disbursed ? "Disbursed" : "NotDisbursed";
            detail = disbursed ? $"Core banking disbursed loan {l.AccountNo}." : $"Core banking holds loan {l.AccountNo} ({l.Status}), not disbursed.";
            next = disbursed
                ? "Record it on the case: press Book on the case; core banking's loan is picked up, never created again."
                : "Continue the same loan: press Book on the case to approve or disburse it in core banking.";
            if (!disbursed)
            {
                // Not disbursed: is a step still parked for core banking's own checker, or did that checker refuse it?
                var (verdict, held, since) = await CoreBankingHolds.ReadBookingAsync(_cbs, facility, loanId, ct);
                if (verdict == CoreBankingHoldVerdict.StillHeld)
                {
                    if (request.OnlyWhenSettled)
                        return ApplicationResult<FacilityBookingResolutionDto>.Success(new("HeldInCoreBanking", held, facility.Status.ToString(),
                            facility.CbsLoanId, "Approve or reject it in core banking."));
                    attempt = attempt with { Outcome = FacilityBookingOutcome.AwaitingCoreBankingApproval, ErrorText = $"Read back: {held}" };
                    outcome = "HeldInCoreBanking";
                    detail = held + (since is { } s ? $" Waiting {CoreBankingHolds.Age(s, now)}." : "");
                    next = "Have core banking's checker approve or reject it, then read it back here. Do not book again.";
                }
                else if (verdict == CoreBankingHoldVerdict.Refused)
                {
                    refused = held;
                    attempt = attempt with { ErrorText = $"{attempt.ErrorText} {held}" };
                    outcome = "RefusedInCoreBanking";
                    detail = $"{detail} {held}";
                    next = "Book again from the case to continue the same loan: the refused step is sent again, never a second loan.";
                }
                else if (request.OnlyWhenSettled)
                {
                    // The nightly pass records only what core banking's checker settled.
                    return ApplicationResult<FacilityBookingResolutionDto>.Success(new(outcome, detail, facility.Status.ToString(), facility.CbsLoanId, next));
                }
            }
        }

        facility.RecordAttempt(attempt);
        var booking = await _requests.GetOpenForFacilityAsync(facility.Id, ct);
        booking?.RecordOutcome(facility, attempt.ErrorText, request.UserId, request.UserName, now);
        try
        {
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Facility {Reference}: the read-back could not be recorded.", facility.FacilityReference);
            return Fail("The read-back could not be recorded; someone may have changed the facility a moment ago. Reload it.");
        }
        if (refused is not null && _audit is not null)
        {
            try
            {
                await _audit.LogAsync(AuditAction.StatusChange, AuditCategory.Integration,
                    $"Booking of {facility.FacilityReference} refused in core banking: {refused}", "CreditFacility", facility.Id,
                    facility.FacilityReference, request.UserId == Guid.Empty ? null : request.UserId, request.UserName,
                    newValues: new { Status = facility.Status.ToString(), facility.CbsLoanId }, ct: ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Facility {Reference}: the audit row for the refused booking could not be written.", facility.FacilityReference);
            }
        }
        if (_events is not null && facility.IsLive)
            await _events.RaiseAsync(facility, RhshfCallbackEventType.FacilityReconciled, booking, detail, ct: ct);
        return ApplicationResult<FacilityBookingResolutionDto>.Success(new(outcome, detail, facility.Status.ToString(), facility.CbsLoanId, next));
    }
}

/// <summary>A named officer takes ownership of a booking reading back has not settled (BD-09). Needs FacilityBookingReconciliation on.</summary>
public record InvestigateFacilityBookingCommand(Guid RequestId, Guid OwnerUserId, string OwnerName, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<FacilityBookingRequestDto>>;

public class InvestigateFacilityBookingHandler : IRequestHandler<InvestigateFacilityBookingCommand, ApplicationResult<FacilityBookingRequestDto>>
{
    private readonly IFacilityBookingRequestRepository _requests;
    private readonly IFinancialSwitches _switches;

    public InvestigateFacilityBookingHandler(IFacilityBookingRequestRepository requests, IFinancialSwitches switches)
    {
        _requests = requests;
        _switches = switches;
    }

    public async Task<ApplicationResult<FacilityBookingRequestDto>> Handle(InvestigateFacilityBookingCommand request, CancellationToken ct = default)
    {
        if (!await _switches.SwitchedOnAsync(FinancialSwitchNames.FacilityBookingReconciliation, ct))
            return ApplicationResult<FacilityBookingRequestDto>.Failure("Booking reconciliation is switched off (Admin > Financial Controls).");
        var booking = await _requests.GetByIdAsync(request.RequestId, ct);
        if (booking is null)
            return ApplicationResult<FacilityBookingRequestDto>.Failure("Booking request not found.");
        var r = booking.PutUnderInvestigation(request.OwnerUserId, request.OwnerName, request.Reason, request.UserId, request.UserName, DateTime.UtcNow);
        if (r.IsFailure)
            return ApplicationResult<FacilityBookingRequestDto>.Failure(r.Error);
        return await _requests.TrySaveAsync(ct)
            ? ApplicationResult<FacilityBookingRequestDto>.Success(FacilityBookingRequestDto.From(booking))
            : ApplicationResult<FacilityBookingRequestDto>.Failure("Someone else changed this booking request a moment ago. Reload it.");
    }
}

// ── Reads ──────────────────────────────────────────────────────────────────────────────────────

public record FacilityBookingRequestEventDto(int Sequence, string? From, string To, string Actor, DateTime OccurredAt, string Detail);

public record FacilityBookingRequestDto(
    Guid Id, string Reference, Guid FacilityId, string FacilityReference, FacilityTrack Track, Guid SourceId, int Cycle, string SourceReference,
    string BorrowerPartyName, string? BorrowerPartyId, string? Programme, Guid? ProductId, string? ProductCode, Guid? ProductVersionId,
    Guid? OfferId, int? OfferVersion, string Currency, decimal ApprovedAmount, decimal Amount, DateOnly RequiredBookingDate,
    FacilityDrawdownBasis DrawdownBasis, decimal? InitialDrawdownAmount, string ConditionsEvidenceJson, string EvidenceSha256,
    string CorrelationId, string IdempotencyKey, string InstructionReference, Guid? ApprovalRequestId, string? ApprovalReference,
    string RequestedByName, DateTime RequestedAt, string? CheckerName, DateTime? DecidedAt, string? DecisionReason,
    DateTime? SubmittedAt, long? CbsLoanId, string? CbsLoanAccountNumber, DateTime? ConfirmedAt, string? LastOutcomeText,
    string? InvestigationOwnerName, string? InvestigationReason, FacilityBookingRequestStatus Status, int Version, bool AlreadyExisted,
    IReadOnlyList<FacilityBookingRequestEventDto> Events)
{
    public static FacilityBookingRequestDto From(FacilityBookingRequest r, bool alreadyExisted = false) => new(
        r.Id, r.Reference, r.FacilityId, r.FacilityReference, r.Track, r.SourceId, r.Cycle, r.SourceReference, r.BorrowerPartyName,
        r.BorrowerPartyId, r.Programme, r.ProductId, r.ProductCode, r.ProductVersionId, r.OfferId, r.OfferVersion, r.Currency,
        r.ApprovedAmount, r.Amount, r.RequiredBookingDate, r.DrawdownBasis, r.InitialDrawdownAmount, r.ConditionsEvidenceJson,
        r.EvidenceSha256, r.CorrelationId, r.IdempotencyKey, r.InstructionReference, r.ApprovalRequestId, r.ApprovalReference,
        r.RequestedByName, r.RequestedAt, r.CheckerName, r.DecidedAt, r.DecisionReason, r.SubmittedAt, r.CbsLoanId,
        r.CbsLoanAccountNumber, r.ConfirmedAt, r.LastOutcomeText, r.InvestigationOwnerName, r.InvestigationReason, r.Status, r.Version,
        alreadyExisted,
        r.Events.OrderBy(e => e.Sequence).Select(e => new FacilityBookingRequestEventDto(e.Sequence, e.FromStatus?.ToString(),
            e.ToStatus.ToString(), e.ActorName, e.OccurredAt, e.Detail)).ToList());
}

public record GetFacilityBookingRequestQuery(Guid RequestId) : IRequest<ApplicationResult<FacilityBookingRequestDto>>;

public class GetFacilityBookingRequestHandler : IRequestHandler<GetFacilityBookingRequestQuery, ApplicationResult<FacilityBookingRequestDto>>
{
    private readonly IFacilityBookingRequestRepository _requests;
    public GetFacilityBookingRequestHandler(IFacilityBookingRequestRepository requests) => _requests = requests;

    public async Task<ApplicationResult<FacilityBookingRequestDto>> Handle(GetFacilityBookingRequestQuery request, CancellationToken ct = default) =>
        await _requests.GetByIdAsync(request.RequestId, ct) is { } r
            ? ApplicationResult<FacilityBookingRequestDto>.Success(FacilityBookingRequestDto.From(r))
            : ApplicationResult<FacilityBookingRequestDto>.Failure("Booking request not found.");
}

/// <summary>Every booking request raised for a facility, newest first.</summary>
public record GetFacilityBookingRequestsQuery(Guid FacilityId) : IRequest<ApplicationResult<List<FacilityBookingRequestDto>>>;

public class GetFacilityBookingRequestsHandler : IRequestHandler<GetFacilityBookingRequestsQuery, ApplicationResult<List<FacilityBookingRequestDto>>>
{
    private readonly IFacilityBookingRequestRepository _requests;
    public GetFacilityBookingRequestsHandler(IFacilityBookingRequestRepository requests) => _requests = requests;

    public async Task<ApplicationResult<List<FacilityBookingRequestDto>>> Handle(GetFacilityBookingRequestsQuery request, CancellationToken ct = default) =>
        ApplicationResult<List<FacilityBookingRequestDto>>.Success(
            (await _requests.GetForFacilityAsync(request.FacilityId, ct)).Select(r => FacilityBookingRequestDto.From(r)).ToList());
}
