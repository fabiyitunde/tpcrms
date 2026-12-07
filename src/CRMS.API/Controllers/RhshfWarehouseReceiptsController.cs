using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Commodity;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// The RH-SHF portal's side of the CRMS's warehouse receipt record (CRMS-LR-008): relaying an exchange's receipt status
/// notice, and reading whether a FAC's receipt may be used. Same X-Api-Key and guard as the other servicing endpoints.
/// Nothing here verifies a receipt, values grain or moves money.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1/warehouse-receipts")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class RhshfWarehouseReceiptsController : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly ApplyReceiptStatusNoticeHandler _notice;
    private readonly GetReceiptEligibilityHandler _eligibility;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfWarehouseReceiptsController> _logger;

    public RhshfWarehouseReceiptsController(ApplyReceiptStatusNoticeHandler notice, GetReceiptEligibilityHandler eligibility,
        IOptions<RhshfSettings> settings, ILogger<RhshfWarehouseReceiptsController> logger)
    {
        _notice = notice;
        _eligibility = eligibility;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>Relay an exchange's status notice for a warehouse receipt.</summary>
    /// <remarks>
    /// Send each notice the exchange gave you, with the exchange's own event id as `eventId` and its order as `sequence`
    /// (higher is newer). The CRMS applies each (`source`, `eventId`) once: the same notice again is answered `duplicate: true`
    /// with the first outcome and changes nothing. A notice older than the last one applied is kept but never applied over
    /// newer state (`outcome` OutOfOrder). A cancellation or expiry makes the receipt ineligible; a pledge, lock, dispute or
    /// suspension holds it; a notice that clears it never verifies it: the receipt must be verified again. A notice for a
    /// receipt the CRMS does not hold is kept (`outcome` UnknownReceipt). The CRMS keeps the SHA-256 of the body as received.
    /// `not_enabled` while the bank has not switched warehouse receipt verification on.
    /// </remarks>
    [HttpPost("notices")]
    [RequestBodyDoc(typeof(PortalReceiptNoticeRequest),
        Example = """{"source":"NCX","eventId":"ncx-evt-000123","exchangeCode":"NCX","receiptNumber":"EWR-2026-000123","sequence":7,"occurredAt":"2026-12-07T09:30:00Z","registryStatus":"Active","encumbranceStatus":"Pledged"}""")]
    [ProducesResponseType(typeof(ReceiptNoticeResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Notice(CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF receipt notice: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        string raw;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
            raw = await reader.ReadToEndAsync(ct);
        PortalReceiptNoticeRequest? body;
        try { body = JsonSerializer.Deserialize<PortalReceiptNoticeRequest>(raw, Json); }
        catch (JsonException) { body = null; }
        if (body is null || string.IsNullOrWhiteSpace(body.Source) || string.IsNullOrWhiteSpace(body.EventId)
            || string.IsNullOrWhiteSpace(body.ExchangeCode) || string.IsNullOrWhiteSpace(body.ReceiptNumber))
            return BadRequest(new { error = "missing_field", message = "source, eventId, exchangeCode and receiptNumber are required." });

        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        var result = await _notice.Handle(new ApplyReceiptStatusNoticeCommand(body.Source, body.EventId, body.ExchangeCode, body.ReceiptNumber,
            body.Sequence, (body.OccurredAt ?? DateTime.UtcNow).ToUniversalTime(), body.RegistryStatus, body.EncumbranceStatus, sha), ct);
        if (result.IsSuccess) return Ok(result.Data);
        return result.Error == CommodityGate.VerificationOff
            ? NotFound(new { error = "not_enabled", message = result.Error })
            : BadRequest(new { error = "refused", message = result.Error });
    }

    /// <summary>Whether a FAC's warehouse receipt may be used now.</summary>
    /// <remarks>
    /// `eligible` is true only when the receipt is verified, was verified within the bank's freshness window (`freshUntil`),
    /// is not pledged as loan security, and some of its accepted tonnes are not yet valued; otherwise `reasons` says why.
    /// Check it again just before you commit a settlement: a verification is not good for ever. Another FAC's receipt and an
    /// unknown receipt are both 404. `not_enabled` while the bank has not switched warehouse receipt verification on.
    /// </remarks>
    [HttpGet("eligibility")]
    [ProducesResponseType(typeof(ReceiptEligibilityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Eligibility([FromQuery] string? facId, [FromQuery] string? exchangeCode, [FromQuery] string? receiptNumber,
        CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF receipt eligibility: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        if (string.IsNullOrWhiteSpace(facId))
            return NotFound(new { error = "not_found", message = GetReceiptEligibilityHandler.NotFound });
        var result = await _eligibility.Handle(new GetReceiptEligibilityQuery(exchangeCode ?? "", receiptNumber ?? "", facId, null), ct);
        if (result.IsSuccess) return Ok(result.Data);
        return NotFound(new
        {
            error = result.Error == CommodityGate.VerificationOff ? "not_enabled" : "not_found",
            message = result.Error == CommodityGate.VerificationOff ? result.Error : GetReceiptEligibilityHandler.NotFound,
        });
    }

    private bool IsAuthorized()
    {
        if (string.IsNullOrEmpty(_settings.ApiKey))
            return true; // no key configured — local/dev only, same fallback as the other RH-SHF controllers
        Request.Headers.TryGetValue("X-Api-Key", out var providedKey);
        var a = Encoding.UTF8.GetBytes(_settings.ApiKey);
        var b = Encoding.UTF8.GetBytes(providedKey.ToString());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}

/// <summary>An exchange's status notice for one receipt, as the portal relays it.</summary>
/// <param name="Source">Who issued the notice (the exchange code, e.g. NCX or AFEX).</param>
/// <param name="EventId">The issuer's own id for the notice. With `source`, applied once.</param>
/// <param name="ExchangeCode">The exchange that issued the receipt.</param>
/// <param name="ReceiptNumber">The receipt number within that exchange.</param>
/// <param name="Sequence">The notice's order at the issuer; a higher number is newer.</param>
/// <param name="OccurredAt">When the issuer says the change happened (UTC).</param>
/// <param name="RegistryStatus">Active, Cancelled, Expired, Suspended, Disputed or Unknown; omit when unchanged.</param>
/// <param name="EncumbranceStatus">Clear, Pledged, Locked, Disputed or Unknown; omit when unchanged.</param>
public record PortalReceiptNoticeRequest(string Source, string EventId, string ExchangeCode, string ReceiptNumber, long Sequence,
    DateTime? OccurredAt, ReceiptRegistryStatus? RegistryStatus, ReceiptEncumbranceStatus? EncumbranceStatus);
