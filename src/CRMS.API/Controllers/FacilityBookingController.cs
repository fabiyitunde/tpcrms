using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Approvals;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Booking an approved offer as a loan (CRMS-LR-003): readiness, the booking request and its independent approval,
/// the facility with its drawdowns and reconciliation, linking a loan core banking already holds, and the booking
/// exceptions. Core banking stays the ledger: nothing here posts, and a booking is only ever sent by the track's own
/// booking once its request is approved. Each write is behind its own financial switch, off until two people turn it on.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms")]
public class FacilityBookingController : ControllerBase
{
    private readonly IServiceProvider _sp;

    public FacilityBookingController(IServiceProvider sp) => _sp = sp;

    private T H<T>() where T : notnull => _sp.GetRequiredService<T>();

    /// <summary>Check whether an approved offer may be booked.</summary>
    /// <remarks>
    /// Every condition, passed or not: decision approved, offer accepted, conditions met, borrower identified, product
    /// linked to core banking, amount and currency set, nothing holding the case, not already booked; and, while the
    /// readiness gate is on, the offer is the current one, the security is verified, the borrower and programme match
    /// and the amount is within the authority. Read only; asks core banking nothing. An offer being ready is never
    /// authority to book.
    /// </remarks>
    [HttpGet("credit-offers/{track}/{sourceId:guid}/booking-readiness")]
    [ProducesResponseType(typeof(FacilityBookingReadinessDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Readiness(FacilityTrack track, Guid sourceId, [FromQuery] decimal? amount, CancellationToken ct)
    {
        var r = await H<GetFacilityBookingReadinessHandler>().Handle(new GetFacilityBookingReadinessQuery(track, sourceId, amount), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Where a case stands from credit approval to an active facility.</summary>
    /// <remarks>The credit decision, the offer, the facility's configuration, the booking, the drawdowns and the repayment state, each on its own, and the case's place on the lifecycle.</remarks>
    [HttpGet("credit-offers/{track}/{sourceId:guid}/lifecycle")]
    [ProducesResponseType(typeof(FacilityLifecycleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Lifecycle(FacilityTrack track, Guid sourceId, CancellationToken ct)
    {
        var r = await H<GetFacilityLifecycleHandler>().Handle(new GetFacilityLifecycleQuery(track, sourceId), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Raise a booking request for an approved offer.</summary>
    /// <remarks>
    /// The booking maker (Disbursement Officer; Deployment Officer for NAMP) asks for the loan to be booked. The case
    /// must pass every readiness check, which is sealed on the request as its evidence. The request goes to the
    /// approval matrix for a different person (GM Finance by default). The same `idempotencyKey` gives the first
    /// request back; a second open request for the same loan is refused. Needs the switch "Booking: request and
    /// independent approval" and the money approval engine on.
    /// </remarks>
    [HttpPost("facility-booking-requests")]
    [ProducesResponseType(typeof(FacilityBookingRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Raise([FromBody] RaiseBookingRequestBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<RaiseFacilityBookingRequestHandler>().Handle(new RaiseFacilityBookingRequestCommand(body.Track, body.SourceId, user.Id,
            user.Name, body.Amount, body.RequiredBookingDate, body.DrawdownBasis ?? FacilityDrawdownBasis.FullAtBooking, body.InitialDrawdownAmount,
            body.Note, body.IdempotencyKey, body.CorrelationId), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>One booking request with its history.</summary>
    /// <remarks>Who raised it, for what amount on which offer, the sealed readiness evidence and its fingerprint, the checker's decision, what core banking answered, and every status move.</remarks>
    [HttpGet("facility-booking-requests/{id:guid}")]
    [ProducesResponseType(typeof(FacilityBookingRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRequest(Guid id, CancellationToken ct)
    {
        var r = await H<GetFacilityBookingRequestHandler>().Handle(new GetFacilityBookingRequestQuery(id), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Approve a booking request (independent checker).</summary>
    /// <remarks>
    /// The checker's role, limit and independence are read on the server: the maker can never approve their own
    /// request, and a system administrator gets no approval by being one. The case is checked again against the current
    /// offer before an approval is recorded. Approving does not book: the maker then books from the case, and only
    /// that approved instruction is sent to core banking.
    /// </remarks>
    [HttpPost("facility-booking-requests/{id:guid}/approve")]
    [ProducesResponseType(typeof(FacilityBookingRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Approve(Guid id, [FromBody] BookingDecisionBody? body, CancellationToken ct) => Decide(id, true, body?.Reason, ct);

    /// <summary>Reject a booking request (independent checker).</summary>
    /// <remarks>A reason is required and kept with the decision. The loan is then free for a new request.</remarks>
    [HttpPost("facility-booking-requests/{id:guid}/reject")]
    [ProducesResponseType(typeof(FacilityBookingRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Reject(Guid id, [FromBody] BookingDecisionBody? body, CancellationToken ct) => Decide(id, false, body?.Reason, ct);

    private async Task<IActionResult> Decide(Guid id, bool approve, string? reason, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<DecideFacilityBookingRequestHandler>().Handle(new DecideFacilityBookingRequestCommand(id, approve, reason, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Withdraw a booking request before it goes to core banking.</summary>
    /// <remarks>Only its maker, and only while nothing has been sent to core banking. Once sent, the loan may exist, and only reading it back can say.</remarks>
    [HttpPost("facility-booking-requests/{id:guid}/cancel")]
    [ProducesResponseType(typeof(FacilityBookingRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] BookingDecisionBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<CancelFacilityBookingRequestHandler>().Handle(new CancelFacilityBookingRequestCommand(id, body.Reason ?? "", user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Put an unclear booking under investigation with a named owner.</summary>
    /// <remarks>For a booking whose outcome reading back has not settled (BOA decision BD-09). Nothing is booked again. Needs the switch "Booking reconciliation dashboard" on.</remarks>
    [HttpPost("facility-booking-requests/{id:guid}/investigation")]
    [ProducesResponseType(typeof(FacilityBookingRequestDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Investigate(Guid id, [FromBody] InvestigationBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<InvestigateFacilityBookingHandler>().Handle(new InvestigateFacilityBookingCommand(id, body.OwnerUserId, body.OwnerName,
            body.Reason, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>The facility: the CRMS's identity for the loan.</summary>
    /// <remarks>Borrower, programme, season, offer and its version, product and its version, core banking loan, the approved amount, limit, booked and drawn principal kept apart, and every booking attempt.</remarks>
    [HttpGet("facilities/{id:guid}")]
    [ProducesResponseType(typeof(CreditFacilityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Facility(Guid id, CancellationToken ct)
    {
        var r = await H<GetFacilityByIdHandler>().Handle(new GetFacilityByIdQuery(id), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>The facility's measures and drawdowns.</summary>
    /// <remarks>Requested, approved EOP, the offer, the limit, booked, drawn and undrawn, each on its own, and every drawdown with its core banking reference and where it stands.</remarks>
    [HttpGet("facilities/{id:guid}/drawdowns")]
    [ProducesResponseType(typeof(FacilityDrawdownsView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Drawdowns(Guid id, CancellationToken ct)
    {
        var r = await H<GetFacilityDrawdownsHandler>().Handle(new GetFacilityDrawdownsQuery(id), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Ask for a drawdown on a booked facility's limit.</summary>
    /// <remarks>
    /// Never more than is left to draw after the drawdowns already asked for. A supplier assignment or financing line
    /// named as `utilisationReference` is evidence only: no principal moves until a second person approves the
    /// drawdown and core banking confirms it. Needs the switch "Facilities: partial and progressive drawdowns" on.
    /// </remarks>
    [HttpPost("facilities/{id:guid}/drawdowns")]
    [ProducesResponseType(typeof(FacilityDrawdownDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RequestDrawdown(Guid id, [FromBody] DrawdownBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<RequestFacilityDrawdownHandler>().Handle(new RequestFacilityDrawdownCommand(id, body.Amount, body.ValueDate,
            body.UtilisationReference, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Approve or reject a drawdown (a second person).</summary>
    /// <remarks>Through the approval matrix; GM Finance by default. The person who asked cannot decide it.</remarks>
    [HttpPost("facilities/{id:guid}/drawdowns/{drawdownId:guid}/decision")]
    [ProducesResponseType(typeof(FacilityDrawdownDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecideDrawdown(Guid id, Guid drawdownId, [FromBody] DrawdownDecisionBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<DecideFacilityDrawdownHandler>().Handle(new DecideFacilityDrawdownCommand(id, drawdownId, body.Approve, body.Reason, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Send an approved drawdown to core banking.</summary>
    /// <remarks>One disbursement under the drawdown's own reference, then the loan is read back: counted only once core banking shows it. An unclear answer leaves it pending reconciliation; it is never sent twice.</remarks>
    [HttpPost("facilities/{id:guid}/drawdowns/{drawdownId:guid}/send")]
    [ProducesResponseType(typeof(FacilityDrawdownDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SendDrawdown(Guid id, Guid drawdownId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<FacilityDrawdownExecution>().Handle(new ExecuteFacilityDrawdownCommand(id, drawdownId, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Read a drawdown back from core banking.</summary>
    /// <remarks>
    /// For a drawdown whose answer was unclear. Counts it once core banking shows it under its reference; otherwise it
    /// stays pending reconciliation (or awaiting core banking's own approval). Never concludes that it was not
    /// disbursed, and sends nothing. For the booking officer of the track, Financial Control and GM Finance.
    /// </remarks>
    [HttpPost("facilities/{id:guid}/drawdowns/{drawdownId:guid}/resolve")]
    [Authorize(Roles = "DisbursementOfficer,DeploymentOfficer,FinancialControlMaker,FinancialControlChecker,GMFinance")]
    [ProducesResponseType(typeof(FacilityDrawdownDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResolveDrawdown(Guid id, Guid drawdownId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<FacilityDrawdownExecution>().Handle(new ResolveFacilityDrawdownCommand(id, drawdownId, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Conclude that an unclear drawdown was never disbursed.</summary>
    /// <remarks>
    /// Needs a "Resolving an unknown posting" request approved by two people, for this loan and the drawdown's amount,
    /// whose subject is the drawdown's id or reference. Refused before the settle time has passed since the send,
    /// while core banking holds the drawdown for its own approval, or if a fresh read-back shows it (it is then
    /// counted). Marks it failed, so it may be sent again under the same reference. Sends nothing. Financial Control
    /// checker or GM Finance only.
    /// </remarks>
    [HttpPost("facilities/{id:guid}/drawdowns/{drawdownId:guid}/conclude-not-disbursed")]
    [Authorize(Roles = "FinancialControlChecker,GMFinance")]
    [ProducesResponseType(typeof(FacilityDrawdownDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ConcludeDrawdownNotDisbursed(Guid id, Guid drawdownId, [FromBody] DrawdownResolutionBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<FacilityDrawdownExecution>().Handle(new ConcludeFacilityDrawdownNotDisbursedCommand(id, drawdownId,
            body.ResolutionApprovalId, body.ResolutionApprovalVersion, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>The facility's booking and utilisation reconciliation.</summary>
    /// <remarks>Its measures and drawdowns, its booking requests, and every difference held against it, open ones first.</remarks>
    [HttpGet("facilities/{id:guid}/reconciliation")]
    [ProducesResponseType(typeof(FacilityReconciliationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reconciliation(Guid id, CancellationToken ct)
    {
        var r = await H<GetFacilityReconciliationHandler>().Handle(new GetFacilityReconciliationQuery(id), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Settle an unclear booking by reading the loan back.</summary>
    /// <remarks>
    /// Looks the loan up in core banking by the facility's reference and records what core banking holds: disbursed,
    /// waiting, or no loan at all. Never books. Needs the switch "Booking reconciliation dashboard" on.
    /// </remarks>
    [HttpPost("facilities/{id:guid}/booking/resolve")]
    [ProducesResponseType(typeof(FacilityBookingResolutionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResolveBooking(Guid id, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<ResolveFacilityBookingHandler>().Handle(new ResolveFacilityBookingCommand(id, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>The booking reconciliation views and exceptions.</summary>
    /// <remarks>
    /// Ten views: offers awaiting booking, requests awaiting approval, bookings awaiting core banking, booked facilities,
    /// undrawn amounts, utilisation to reconcile, duplicate bookings, unmatched core banking loans, programme
    /// differences and unclear outcomes. Every line names the responsible system, the owner, the reason and the next
    /// action. Empty while the switch "Booking reconciliation dashboard" is off.
    /// </remarks>
    [HttpGet("facility-booking-exceptions")]
    [ProducesResponseType(typeof(BookingReconciliationDashboard), StatusCodes.Status200OK)]
    public async Task<IActionResult> Exceptions([FromQuery] int take = 100, CancellationToken ct = default) =>
        Ok((await H<GetBookingReconciliationDashboardHandler>().Handle(new GetBookingReconciliationDashboardQuery(take), ct)).Data);

    /// <summary>The loans core banking holds for a case's customer.</summary>
    /// <remarks>Found by the BOA account the case repays from. Each says whether a CRMS facility already holds it. Read only. Needs the switch "Historical facility onboarding" on.</remarks>
    [HttpGet("credit-offers/{track}/{sourceId:guid}/core-banking-loans")]
    [ProducesResponseType(typeof(List<CoreBankingLoanCandidate>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CoreBankingLoans(FacilityTrack track, Guid sourceId, CancellationToken ct)
    {
        var r = await H<SearchCoreBankingLoansForLinkHandler>().Handle(new SearchCoreBankingLoansForLinkQuery(track, sourceId), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Ask for an existing core banking loan to be linked to a case's facility.</summary>
    /// <remarks>
    /// For a Wet Season or other loan booked before the CRMS. The loan must be the case customer's and held by no
    /// other facility. A second person approves the link; nothing is posted to core banking, and the facility is never
    /// booked again. Needs the switch "Historical facility onboarding" on.
    /// </remarks>
    [HttpPost("facility-links")]
    [ProducesResponseType(typeof(CreateApprovalRequestResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Link([FromBody] LinkBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<RequestHistoricalFacilityLinkHandler>().Handle(new RequestHistoricalFacilityLinkCommand(body.Track, body.SourceId, body.Cycle,
            body.CbsLoanId, body.Reason, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Approve or reject a link (a second person).</summary>
    /// <remarks>Approved, the loan is read back from core banking and recorded on the facility as it stands there.</remarks>
    [HttpPost("facility-links/{approvalRequestId:guid}/decision")]
    [ProducesResponseType(typeof(FacilityLinkResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecideLink(Guid approvalRequestId, [FromBody] DrawdownDecisionBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await H<DecideHistoricalFacilityLinkHandler>().Handle(new DecideHistoricalFacilityLinkCommand(approvalRequestId, body.Approve,
            body.Reason, user.Id, user.Name), ct);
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

/// <summary>A booking request. Amount: the approved amount when left out. Booking date: today when left out.</summary>
public record RaiseBookingRequestBody(FacilityTrack Track, Guid SourceId, decimal? Amount, DateOnly? RequiredBookingDate,
    FacilityDrawdownBasis? DrawdownBasis, decimal? InitialDrawdownAmount, string? Note, string? IdempotencyKey, string? CorrelationId);

/// <summary>A checker's note or reason.</summary>
public record BookingDecisionBody(string? Reason);

/// <summary>Who owns an unclear booking, and why.</summary>
public record InvestigationBody(Guid OwnerUserId, string OwnerName, string Reason);

/// <summary>A drawdown: the amount, the bank day it carries (today when left out) and the financing it pays for.</summary>
public record DrawdownBody(decimal Amount, DateOnly? ValueDate, string? UtilisationReference);

/// <summary>A decision on a drawdown or a link.</summary>
public record DrawdownDecisionBody(bool Approve, string? Reason);

/// <summary>The approved "Resolving an unknown posting" request, and the version approved, that settles an unclear drawdown.</summary>
public record DrawdownResolutionBody(Guid ResolutionApprovalId, int ResolutionApprovalVersion);

/// <summary>The case, its cycle (RH-SHF) and the core banking loan to link.</summary>
public record LinkBody(FacilityTrack Track, Guid SourceId, int? Cycle, long CbsLoanId, string Reason);
