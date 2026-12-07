using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Posting;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Mixed cash and grain repayment for staff (CRMS-LR-011). One loan balance, core banking's; the CRMS reserves room on the
/// loan for each repayment that goes through it, posts each only through the posting orchestrator, and records every
/// excess with its source and a treatment two or more people approved. Nothing here is available while
/// MixedRepaymentEnabled is off. Every role is read from the database at the moment of the call; an administrator role
/// gives nothing here.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/facilities/{facilityId:guid}/mixed-repayment")]
public class MixedRepaymentsController : ControllerBase
{
    private readonly GetMixedRepaymentSummaryHandler _summary;
    private readonly GetMixedRepaymentAuditHandler _audit;
    private readonly ProposeExcessTreatmentHandler _propose;
    private readonly ExecuteExcessTreatmentHandler _execute;
    private readonly SubmitMixedComponentHandler _component;
    private readonly ReserveCashSourceHandler _reserveCash;
    private readonly RequestReservationReleaseHandler _requestRelease;
    private readonly ReleaseReservationHandler _release;

    public MixedRepaymentsController(GetMixedRepaymentSummaryHandler summary, GetMixedRepaymentAuditHandler audit, ProposeExcessTreatmentHandler propose,
        ExecuteExcessTreatmentHandler execute, SubmitMixedComponentHandler component, ReserveCashSourceHandler reserveCash,
        RequestReservationReleaseHandler requestRelease, ReleaseReservationHandler release)
    {
        _summary = summary;
        _audit = audit;
        _propose = propose;
        _execute = execute;
        _component = component;
        _reserveCash = reserveCash;
        _requestRelease = requestRelease;
        _release = release;
    }

    /// <summary>How a loan is being repaid, by cash and by grain.</summary>
    /// <remarks>
    /// Confirmed repayments by source (cash and grain the CRMS posted, core banking's nightly debit, teller postings), net of
    /// reversals; reserved and pending amounts apart; what core banking says is owed; every repayment source with its
    /// reservation, cut, order, priority rule, posting and core banking split; every excess case; and what still stands in
    /// the way of settlement.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(MixedRepaymentSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Summary(Guid facilityId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _summary.Handle(new GetMixedRepaymentSummaryQuery(facilityId, user.Id), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>The loan's mixed-repayment audit trail.</summary>
    /// <remarks>Every reservation, posting, consumption, release, cut, excess case, proposal, approval and refund, in order, with who or what did it. Never edited.</remarks>
    [HttpGet("audit")]
    [ProducesResponseType(typeof(List<MixedRepaymentAuditDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Audit(Guid facilityId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _audit.Handle(new GetMixedRepaymentAuditQuery(facilityId, user.Id), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>Reserve a verified cash credit on the loan.</summary>
    /// <remarks>
    /// Registers a bank credit seen on the collection route and reserves it. `sourceKey` is the matched bank statement line's id
    /// (from the cash match queue), `bankReference` its bank reference and `amount` the whole credit; anything else is refused, as is a
    /// line already reserved (one bank credit backs one reservation). It is reserved against what core banking says the loan owes now, after what other repayments
    /// already reserved. The same `sourceKey` again reserves nothing new. Cash above what fits is recorded as an excess
    /// case for an approved treatment. Nothing is paid by a reservation; it is posted from the manual-match approval.
    /// Internal Control maker, Financial Control maker or disbursement officer.
    /// </remarks>
    [HttpPost("reservations")]
    [ProducesResponseType(typeof(ReservationOutcomeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReserveCash(Guid facilityId, [FromBody] CashReservationRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _reserveCash.Handle(new ReserveCashSourceCommand(facilityId, body.SourceKey, body.Amount, body.Currency ?? "NGN", body.BankReference,
            body.BorrowerId, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Post a reservation as a mixed-repayment component.</summary>
    /// <remarks>
    /// Raises the FT-004 cash or grain component for one reservation from its completed approval (grain: FC maker and FC
    /// checker; cash: IC maker and IC checker). The posting orchestrator checks the approval itself, uses it once and sends
    /// the component under its own reference; with `sendNow` it is sent at once.
    /// </remarks>
    [HttpPost("reservations/{reservationId:guid}/post")]
    [ProducesResponseType(typeof(PostingInstructionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Post(Guid facilityId, Guid reservationId, [FromBody] MixedComponentRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _component.Handle(new SubmitMixedComponentCommand(reservationId, body.ApprovalRequestId, body.ApprovalVersion, user.Id, user.Name,
            body.SendNow), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Ask for an unposted reservation to be released.</summary>
    /// <remarks>
    /// Raises a "Releasing a repayment reservation" approval request (FC maker and FC checker by default) for a reservation
    /// that will never be posted (the source was cancelled or returned, or it no longer fits after a teller payment). The
    /// asker can never approve it. Refused while its posting is in flight or unknown: that waits for core banking's answer.
    /// Disbursement officer, FC maker, IC maker or GM Finance.
    /// </remarks>
    [HttpPost("reservations/{reservationId:guid}/release-request")]
    [ProducesResponseType(typeof(ReservationReleaseRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RequestRelease(Guid facilityId, Guid reservationId, [FromBody] ReservationReleaseRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _requestRelease.Handle(new RequestReservationReleaseCommand(reservationId, body.Reason, user.Id, user.Name, facilityId), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Release a reservation under its completed approval.</summary>
    /// <remarks>
    /// Gives back the room the reservation held on the loan, once every stage of its release approval is complete. The
    /// approval is checked afresh and used once. Any stale or over-cap reminder the release cures clears at once.
    /// </remarks>
    [HttpPost("reservations/{reservationId:guid}/release")]
    [ProducesResponseType(typeof(MixedRepaymentSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Release(Guid facilityId, Guid reservationId, [FromBody] ReservationReleaseApproval body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _release.Handle(new ReleaseReservationCommand(reservationId, body.ApprovalRequestId, body.ApprovalVersion, user.Id, user.Name,
            facilityId), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Propose what is done with an excess.</summary>
    /// <remarks>
    /// Raises the approval request (a refund as Refund, anything else as Excess-value resolution; all four stages by
    /// default). Overpayments can only be refunded; excess grain is held by policy and is not proposed here. The proposer
    /// can never approve it.
    /// </remarks>
    [HttpPost("excess-cases/{caseId:guid}/propose")]
    [ProducesResponseType(typeof(ExcessValueCaseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Propose(Guid facilityId, Guid caseId, [FromBody] ExcessTreatmentRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _propose.Handle(new ProposeExcessTreatmentCommand(caseId, body.Treatment, body.Note, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Carry out an approved excess treatment.</summary>
    /// <remarks>
    /// A refund of an overpayment goes to core banking as FT-009 through the posting orchestrator, never for more than core
    /// banking holds over. A treatment that moves no money is recorded once its approval is complete. An approved cash
    /// refund or suspense move paid by the collection route is recorded with `carriedOutReference`.
    /// </remarks>
    [HttpPost("excess-cases/{caseId:guid}/execute")]
    [ProducesResponseType(typeof(ExcessValueCaseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Execute(Guid facilityId, Guid caseId, [FromBody] ExcessExecutionRequest? body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _execute.Handle(new ExecuteExcessTreatmentCommand(caseId, user.Id, user.Name, body?.CarriedOutReference), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>The completed approval a mixed-repayment component is posted from.</summary>
public record MixedComponentRequest(Guid ApprovalRequestId, int ApprovalVersion, bool SendNow = false);

/// <summary>The treatment proposed for an excess (Unapplied, Suspense, AdvancePayment or Refund) and why.</summary>
public record ExcessTreatmentRequest(ExcessTreatment Treatment, string? Note);

/// <summary>For a cash treatment the collection route carried out: its payment reference.</summary>
public record ExcessExecutionRequest(string? CarriedOutReference);

/// <summary>A verified cash credit to reserve: the statement line's id, the bank's reference, the amount and currency.</summary>
public record CashReservationRequest(string SourceKey, decimal Amount, string? Currency, string BankReference, string? BorrowerId = null);

/// <summary>Why an unposted reservation is to be released (the source was cancelled, returned or no longer fits).</summary>
public record ReservationReleaseRequest(string Reason);

/// <summary>The completed release approval a reservation is released under.</summary>
public record ReservationReleaseApproval(Guid ApprovalRequestId, int ApprovalVersion);
