using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// The RH-SHF portal's read side of loan servicing (CRMS-LR-006 L6-OP01 to L6-OP08): a case's booked
/// facility, its schedule and the schedule's earlier versions, its balance, its repayments and how each
/// was allocated, and whether its record reconciles with core banking. Every
/// answer is the CRMS's record of what core banking last said, with when; nothing here reads core
/// banking on the portal's behalf or works a figure out. Same X-Api-Key as the credit-profile endpoints.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1/credit-profiles/{reference}/facility")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class RhshfServicingController : ControllerBase
{
    private readonly GetPortalFacilityHandler _facility;
    private readonly GetPortalScheduleHandler _schedule;
    private readonly GetPortalScheduleHistoryHandler _scheduleHistory;
    private readonly GetPortalBalanceHandler _balance;
    private readonly GetPortalRepaymentsHandler _repayments;
    private readonly GetPortalRepaymentAllocationHandler _allocation;
    private readonly GetPortalReconciliationHandler _reconciliation;
    private readonly RequestPortalRefreshHandler _refresh;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfServicingController> _logger;

    public RhshfServicingController(
        GetPortalFacilityHandler facility,
        GetPortalScheduleHandler schedule,
        GetPortalScheduleHistoryHandler scheduleHistory,
        GetPortalBalanceHandler balance,
        GetPortalRepaymentsHandler repayments,
        GetPortalRepaymentAllocationHandler allocation,
        GetPortalReconciliationHandler reconciliation,
        RequestPortalRefreshHandler refresh,
        IOptions<RhshfSettings> settings,
        ILogger<RhshfServicingController> logger)
    {
        _facility = facility;
        _schedule = schedule;
        _scheduleHistory = scheduleHistory;
        _balance = balance;
        _repayments = repayments;
        _allocation = allocation;
        _reconciliation = reconciliation;
        _refresh = refresh;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>The loan a case was booked as.</summary>
    /// <remarks>
    /// The facility core banking holds for the case: its CRMS and core banking identifiers, the approved
    /// amount, what was booked and drawn, and the repayment account (last four digits only). Send the
    /// FAC's id as `facId`; a case that is not that FAC's is answered 404, the same as one that does not
    /// exist. A case whose offer is approved but not yet booked has no facility and is also 404. `cycle`
    /// picks a review cycle; without it, the latest.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PortalFacilityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Facility(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("facility", () => _facility.Handle(new GetPortalFacilityQuery(new PortalServicingRequest(reference, facId ?? "", cycle)), ct));

    /// <summary>The loan's current repayment schedule, as core banking holds it.</summary>
    /// <remarks>
    /// Every instalment with its due date, the principal, interest, fees and penalties due, and what is
    /// paid so far. `scheduleVersion` goes up only when core banking changes the dates or amounts due,
    /// not when an instalment is paid. Show it as given: do not recalculate it. When core banking has
    /// not yet been read for the loan, `available` is false and there are no periods. `reconciliationStatus`
    /// is STALE when the read is older than the bank's freshness limit.
    /// </remarks>
    [HttpGet("schedule")]
    [ProducesResponseType(typeof(PortalScheduleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Schedule(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("schedule", () => _schedule.Handle(new GetPortalScheduleQuery(new PortalServicingRequest(reference, facId ?? "", cycle)), ct));

    /// <summary>Every version the loan's schedule has had.</summary>
    /// <remarks>
    /// One entry per change core banking made to the schedule's dates or amounts due, oldest first, each
    /// with the instalments as they stood then and when the CRMS first and last saw it. Earlier versions
    /// are never overwritten.
    /// </remarks>
    [HttpGet("schedule/history")]
    [ProducesResponseType(typeof(PortalScheduleHistoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> ScheduleHistory(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("schedule history", () => _scheduleHistory.Handle(new GetPortalScheduleHistoryQuery(new PortalServicingRequest(reference, facId ?? "", cycle)), ct));

    /// <summary>The loan's balance, as core banking last gave it.</summary>
    /// <remarks>
    /// Drawn principal, what is outstanding by principal, interest, fees and penalties, what is due now
    /// and overdue, days in arrears, any credit from overpayment and the repayments core banking has
    /// confirmed, with `asOf`, `projectionVersion`, the transaction `watermark` and `reconciliationStatus`
    /// (CLEAN, MISMATCH, STALE or UNAVAILABLE). When core banking could not be read, `available` is false
    /// and every figure is null: show "not available", never zero.
    /// </remarks>
    [HttpGet("balance")]
    [ProducesResponseType(typeof(PortalBalanceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Balance(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("balance", () => _balance.Handle(new GetPortalBalanceQuery(new PortalServicingRequest(reference, facId ?? "", cycle)), ct));

    /// <summary>The repayments core banking has posted on the loan.</summary>
    /// <remarks>
    /// Each repayment with its value and posting dates, the amount received, how much was applied and
    /// how much core banking holds as overpayment, its split across principal, interest, fees and
    /// penalties, and where it came from (`source` CASH or GRAIN; `channel` such as STANDING_INSTRUCTION
    /// or TELLER). A reversed repayment stays in the list with `reversed` true and its amounts as posted.
    /// </remarks>
    [HttpGet("repayments")]
    [ProducesResponseType(typeof(PortalRepaymentHistoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Repayments(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("repayments", () => _repayments.Handle(new GetPortalRepaymentsQuery(new PortalServicingRequest(reference, facId ?? "", cycle)), ct));

    /// <summary>How one repayment was split across the loan.</summary>
    /// <remarks>
    /// The allocation core banking made of one repayment: principal, interest, fees and penalties, the
    /// amount it holds unapplied as overpayment, and where the money came from (`source` CASH or GRAIN;
    /// `channel` such as STANDING_INSTRUCTION or TELLER). `eventId` is core banking's transaction id, as in
    /// the repayments list, or the `eventId` of the REPAYMENT_CONFIRMED or REPAYMENT_REVERSED update the
    /// portal was sent for it. A live repayment is shown as it stands now, after any re-allocation core
    /// banking made (`adjustments` counts them); a reversed one as it was posted, with `reversed` true.
    /// Same `facId` rule as the other reads: another FAC's case, an unknown case and an id that is not a
    /// repayment on this loan are all 404.
    /// </remarks>
    [HttpGet("~/v1/credit-profiles/{reference}/repayments/{eventId}/allocation")]
    [ProducesResponseType(typeof(PortalRepaymentAllocationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> RepaymentAllocation(string reference, string eventId, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("repayment allocation", () => _allocation.Handle(
            new GetPortalRepaymentAllocationQuery(new PortalServicingRequest(reference, facId ?? "", cycle), eventId), ct));

    /// <summary>Whether the CRMS's record of the loan agrees with core banking's.</summary>
    /// <remarks>
    /// `reconciliationStatus` is CLEAN, MISMATCH, STALE (the last read is older than the bank's freshness
    /// limit) or UNAVAILABLE (core banking could not be read), with `asOf`, `projectionVersion` and the
    /// transaction `watermark` of the last read. Each difference still open is listed with its `type`
    /// (for example DRAWN_PRINCIPAL_MISMATCH or DEBIT_WITHOUT_LOAN_POSTING), `severity`, the figure the
    /// CRMS holds (`expected`), the figure core banking holds (`actual`) and when it was first found
    /// (`openedAt`). Staff notes are not included. Same `facId` and 404 rules as the other reads.
    /// </remarks>
    [HttpGet("~/v1/credit-profiles/{reference}/reconciliation")]
    [ProducesResponseType(typeof(PortalReconciliationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Reconciliation(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("reconciliation", () => _reconciliation.Handle(new GetPortalReconciliationQuery(new PortalServicingRequest(reference, facId ?? "", cycle)), ct));

    /// <summary>Asks the CRMS to read the loan back from core banking now (RequestAuthoritativeRefresh).</summary>
    /// <remarks>
    /// The only POST on the servicing endpoints, and it writes nothing financial: the CRMS reads the loan from
    /// core banking, as its nightly run does, and the new figures are then served by the balance, schedule and
    /// repayment reads and sent as the usual updates. A loan is read at most once per facility in the bank's set
    /// interval (15 minutes by default); a request sooner is answered with `read` false, the time of the last
    /// read and `nextRefreshAfter`. When core banking cannot be read, `read` is false and nothing is assumed.
    /// Same `facId` rule and 404 answers as the reads; `not_enabled` while the bank has not switched refresh
    /// requests on. `requestId` is echoed back.
    /// </remarks>
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(PortalRefreshDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Refresh(string reference, [FromBody] PortalRefreshRequest? body, CancellationToken ct)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.FacId))
            return Task.FromResult<IActionResult>(BadRequest(new { error = "missing_field", message = "facId is required." }));
        return Answer("refresh", () => _refresh.Handle(new RequestPortalRefreshCommand(reference, body), ct));
    }

    private async Task<IActionResult> Answer<T>(string what, Func<Task<PortalServicingResult<T>>> read)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF servicing {What}: invalid API key from {RemoteIp}", what, HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }

        var result = await read();
        if (result.Data is not null)
            return Ok(result.Data);
        return NotFound(new
        {
            error = result.Refusal == PortalServicingRefusal.NotEnabled ? "not_enabled" : "not_found",
            message = result.Message,
        });
    }

    private bool IsAuthorized()
    {
        if (string.IsNullOrEmpty(_settings.ApiKey))
            return true; // no key configured — local/dev only, same fallback as RhshfSubmissionController

        Request.Headers.TryGetValue("X-Api-Key", out var providedKey);
        var a = System.Text.Encoding.UTF8.GetBytes(_settings.ApiKey);
        var b = System.Text.Encoding.UTF8.GetBytes(providedKey.ToString());
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
    }
}
