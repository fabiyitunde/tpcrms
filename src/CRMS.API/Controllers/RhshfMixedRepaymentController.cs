using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// The RH-SHF portal's read of a loan's mixed cash and grain repayment (CRMS-LR-011 §13): how much was settled by cash
/// and by grain, what is reserved and pending, what is still owed and where every excess went. Read only; the CRMS's
/// record of what core banking last said. Same X-Api-Key, guard and `facId` rule as the other servicing reads.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1/credit-profiles/{reference}/mixed-repayment")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class RhshfMixedRepaymentController : ControllerBase
{
    private readonly GetPortalMixedRepaymentHandler _summary;
    private readonly ReservePortalGrainHandler _reserve;
    private readonly CancelPortalGrainReservationHandler _cancel;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfMixedRepaymentController> _logger;

    public RhshfMixedRepaymentController(GetPortalMixedRepaymentHandler summary, ReservePortalGrainHandler reserve,
        CancelPortalGrainReservationHandler cancel, IOptions<RhshfSettings> settings,
        ILogger<RhshfMixedRepaymentController> logger)
    {
        _summary = summary;
        _reserve = reserve;
        _cancel = cancel;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>How the loan is being repaid, by cash and by grain.</summary>
    /// <remarks>
    /// Confirmed repayments by where they came from (`cashConfirmed`, `grainConfirmed`, `automaticDebitConfirmed`,
    /// `tellerConfirmed`), each net of reversals and taken from core banking's own transactions; what is reserved for cash
    /// and grain but not yet posted (`cashPending`, `grainPending`: pending, never deducted); what core banking says is
    /// still owed (`outstanding`, null when it could not be read: show "not available", never zero); each repayment source
    /// with its own id, the amount it asked for, the amount reserved, any cut, its order and priority rule, and its posting
    /// and core banking references; and each excess with its source, amount and treatment (grain cut and held, cash in
    /// suspense, an overpayment refunded). `settlementReady` is true only when core banking owes nothing, nothing is
    /// pending, every posting is reconciled and no excess is unresolved. Answered `not_enabled` while the bank has not
    /// switched mixed repayment on; another FAC's case, an unknown case and a case on another programme are all 404.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(MixedRepaymentSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Summary(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF mixed repayment: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        var result = await _summary.Handle(new GetPortalMixedRepaymentQuery(new PortalServicingRequest(reference, facId ?? "", cycle)), ct);
        if (result.Data is not null) return Ok(result.Data);
        return NotFound(new
        {
            error = result.Refusal == PortalServicingRefusal.NotEnabled ? "not_enabled" : "not_found",
            message = result.Message,
        });
    }

    /// <summary>Reserve a grain offset on the loan before fixing its quantity.</summary>
    /// <remarks>
    /// The CRMS's per-loan reservation (CRMS-LR-011 M1). Send it at allocation approval, keyed on your `allocationId`, with
    /// the amount the offset is worth and `verificationReference` naming the verified grain facts it rests on. The CRMS
    /// reads what core banking says the loan owes now, takes off what other repayments already reserved, and reserves all,
    /// part or none of the amount: `decision` is RESERVED, PARTIAL, HELD or DUPLICATE. On PARTIAL, cut the offset's
    /// quantity to fit `reserved` (rounded down) and hold the rest; `excess` is the value above what the loan can take and is
    /// never posted. HELD reserves nothing (core banking unreadable, an open difference on the loan, the nightly debit
    /// window on or after a due date, nothing left owing, another currency, or no verification). The same `allocationId`
    /// again reserves nothing new and returns the first answer as DUPLICATE; another amount for it is refused. Nothing is
    /// paid by a reservation: only REPAYMENT_CONFIRMED is a repayment. `not_enabled` while the bank has not switched mixed
    /// repayment on.
    /// </remarks>
    [HttpPost("reservations")]
    [ProducesResponseType(typeof(ReservationOutcomeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reserve(string reference, [FromBody] PortalGrainReservationRequest? body, CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF grain reservation: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        if (body is null || string.IsNullOrWhiteSpace(body.FacId) || string.IsNullOrWhiteSpace(body.AllocationId))
            return BadRequest(new { error = "missing_field", message = "facId and allocationId are required." });
        var result = await _reserve.Handle(new ReservePortalGrainCommand(reference, body), ct);
        if (result.Data is not null) return Ok(result.Data);
        return NotFound(new
        {
            error = result.Refusal == PortalServicingRefusal.NotEnabled ? "not_enabled" : "not_found",
            message = result.Message,
        });
    }

    /// <summary>Tell the CRMS a grain allocation was cancelled, so its reservation is released.</summary>
    /// <remarks>
    /// Send it when an allocation you reserved for is cancelled or fails before its offset is posted (#15 §2 point 5). The
    /// CRMS releases the reservation only if its offset never reached core banking: `decision` is RELEASED. The same
    /// cancellation again changes nothing and answers ALREADY_RELEASED. While the offset's posting is in flight or its
    /// outcome is unknown, or once core banking has applied it, nothing is released: the answer is 409 with NOT_RELEASED
    /// and the reason (an applied offset is undone only by a reversal). An allocation id with no reservation on this case is
    /// 404. Same X-Api-Key, guard and `facId` rule as the reservation call; `not_enabled` while the bank has not switched
    /// mixed repayment on.
    /// </remarks>
    [HttpPost("reservations/{allocationId}/cancel")]
    [ProducesResponseType(typeof(ReservationCancelDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ReservationCancelDto), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Cancel(string reference, string allocationId, [FromBody] PortalGrainCancellationRequest? body, CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF grain reservation cancel: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        if (body is null || string.IsNullOrWhiteSpace(body.FacId) || string.IsNullOrWhiteSpace(allocationId))
            return BadRequest(new { error = "missing_field", message = "facId and allocationId are required." });
        var result = await _cancel.Handle(new CancelPortalGrainReservationCommand(reference, allocationId, body), ct);
        if (result.Data is { } d)
            return d.Decision switch
            {
                ReservationCancelDto.NotFound => NotFound(new { error = "not_found", message = d.Message }),
                ReservationCancelDto.NotReleased => Conflict(d),
                _ => Ok(d),
            };
        return NotFound(new
        {
            error = result.Refusal == PortalServicingRefusal.NotEnabled ? "not_enabled" : "not_found",
            message = result.Message,
        });
    }

    private bool IsAuthorized()
    {
        if (string.IsNullOrEmpty(_settings.ApiKey))
            return true; // no key configured — local/dev only, same fallback as the other RH-SHF controllers
        Request.Headers.TryGetValue("X-Api-Key", out var providedKey);
        var a = System.Text.Encoding.UTF8.GetBytes(_settings.ApiKey);
        var b = System.Text.Encoding.UTF8.GetBytes(providedKey.ToString());
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
    }
}
