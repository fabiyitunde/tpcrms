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
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfMixedRepaymentController> _logger;

    public RhshfMixedRepaymentController(GetPortalMixedRepaymentHandler summary, IOptions<RhshfSettings> settings,
        ILogger<RhshfMixedRepaymentController> logger)
    {
        _summary = summary;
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
