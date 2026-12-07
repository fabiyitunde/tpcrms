using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Cash;
using CRMS.Application.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// What the RH-SHF portal reads and sends about cash (CRMS-LR-010 C1, C2): where the FAC repays, the collection-account
/// receipts for its facility, and its non-binding payment notices. Same X-Api-Key, guard and `facId` rule as the other
/// servicing reads; another FAC's case, an unknown case and a case on another programme are all 404.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1/credit-profiles/{reference}/cash")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class RhshfCashController : ControllerBase
{
    private readonly CashPortalService _cash;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfCashController> _logger;

    public RhshfCashController(CashPortalService cash, IOptions<RhshfSettings> settings, ILogger<RhshfCashController> logger)
    {
        _cash = cash;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>Where the FAC repays, and its collection-account receipts.</summary>
    /// <remarks>
    /// `howToPay`: the FAC's own BOA account (masked to the last four digits), from which core banking's nightly debit collects each
    /// instalment in full or not at all, and, while the bank uses its collection-account route, any approved virtual account for the
    /// facility. `receipts`: each collection-account receipt with `received` = `applied` + `notApplied` and its `status` (PENDING,
    /// IN_SUSPENSE, CONFIRMED, REVERSED); only CONFIRMED is a repayment, and the balance is core banking's (read the balance endpoint).
    /// `notices`: the FAC's payment notices, never repayments. `not_enabled` while the bank has not switched the how-to-pay read on.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PortalCashDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Read(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF cash read: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        var result = await _cash.ReadAsync(new PortalServicingRequest(reference, facId ?? "", cycle), ct);
        return Answer(result);
    }

    /// <summary>Tell BOA a FAC says it has paid.</summary>
    /// <remarks>
    /// Non-binding (C1): the CRMS records the notice as unverified. It never changes a balance, is never a repayment and never decides
    /// which loan a bank credit belongs to; it only points the person matching at the bank line carrying `bankReference`. Keyed on your
    /// `noticeId`: the same id again answers with the first notice; the same id with other details is 409. `not_enabled` while the bank has
    /// not switched payment notices on.
    /// </remarks>
    [HttpPost("payment-notices")]
    [ProducesResponseType(typeof(PortalPaymentNoticeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Notice(string reference, [FromBody] PortalPaymentNoticeRequest? body, CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF payment notice: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        if (body is null || string.IsNullOrWhiteSpace(body.FacId) || string.IsNullOrWhiteSpace(body.NoticeId))
            return BadRequest(new { error = "missing_field", message = "facId and noticeId are required." });
        return Answer(await _cash.RecordNoticeAsync(reference, body, ct));
    }

    private IActionResult Answer<T>(PortalServicingResult<T> result)
    {
        if (result.Data is not null) return Ok(result.Data);
        return result.Refusal switch
        {
            PortalServicingRefusal.Invalid => BadRequest(new { error = "invalid", message = result.Message }),
            PortalServicingRefusal.Conflict => Conflict(new { error = "conflict", message = result.Message }),
            PortalServicingRefusal.NotEnabled => NotFound(new { error = "not_enabled", message = result.Message }),
            _ => NotFound(new { error = "not_found", message = result.Message }),
        };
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
