using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Portfolio;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// The Farmers Portal's attribute feed for portfolio reporting (CRMS-LR-017 P-FEED): one message per booked RH-SHF facility, keyed by the CRMS
/// facility id, with where the FAC is and what it grows, so the CRMS's dashboards can filter by state, LGA, season and commodity without reading
/// the portal's database. Same X-Api-Key and guard as the other servicing endpoints. Nothing here is exposure or moves money.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1/portfolio")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class RhshfPortfolioFeedController : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly PortfolioFeedService _feed;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfPortfolioFeedController> _logger;

    public RhshfPortfolioFeedController(PortfolioFeedService feed, IOptions<RhshfSettings> settings, ILogger<RhshfPortfolioFeedController> logger)
    {
        _feed = feed;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>Send a booked facility's programme attributes.</summary>
    /// <remarks>
    /// Send one when a booking is confirmed and again whenever the FAC's state or LGA, its crops or its EOPs change. Name the facility by the CRMS's
    /// `facilityId` (or its `facilityReference`). Each `messageId` is applied once: the same message again is answered `duplicate: true` with the
    /// first outcome and changes nothing. `sequence` orders your messages for one facility (higher is newer): an older message is kept but never
    /// applied over a newer one (`outcome` OutOfOrder). A facility the CRMS does not hold is kept and answered `UnknownFacility`.
    /// `approvedEopValue` and `assignedEopValue` are programme figures: the difference is reported as approved but unassigned financing, never as
    /// drawn principal. The CRMS keeps the SHA-256 of the body as received. `not_enabled` while the bank has not switched portfolio reporting on.
    /// </remarks>
    [HttpPost("facility-attributes")]
    [RequestBodyDoc(typeof(PortalPortfolioAttributeRequest),
        Example = """{"messageId":"attr-000123","sequence":3,"facilityId":"3f2a9c1e-0b7d-4c55-9a51-1d2e3f4a5b6c","facId":"FAC-0042","programme":"RH-SHF-DRY-2026","season":"2026-DRY","state":"Kano","lga":"Bichi","crops":["Rice","Maize"],"eopIds":["EOP-981","EOP-982"],"approvedEopValue":12500000.00,"assignedEopValue":11000000.00,"currency":"NGN","occurredAt":"2026-12-07T09:30:00Z"}""")]
    [ProducesResponseType(typeof(PortfolioAttributeResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FacilityAttributes(CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF portfolio attributes: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        string raw;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
            raw = await reader.ReadToEndAsync(ct);
        PortalPortfolioAttributeRequest? body;
        try { body = JsonSerializer.Deserialize<PortalPortfolioAttributeRequest>(raw, Json); }
        catch (JsonException) { body = null; }
        if (body is null || string.IsNullOrWhiteSpace(body.MessageId) || (body.FacilityId is null && string.IsNullOrWhiteSpace(body.FacilityReference)))
            return BadRequest(new { error = "missing_field", message = "messageId and facilityId (or facilityReference) are required." });

        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        var result = await _feed.ReceiveAsync(new PortfolioAttributeMessage(body.MessageId, body.Sequence, body.FacilityId, body.FacilityReference, body.FacId,
            body.Programme, body.Season, body.State, body.Lga, body.Crops, body.EopIds, body.ApprovedEopValue, body.AssignedEopValue, body.Currency,
            body.OccurredAt), sha, ct);
        if (result.IsSuccess) return Ok(result.Data);
        return result.Error == PortfolioAccessService.NotEnabled
            ? NotFound(new { error = "not_enabled", message = result.Error })
            : BadRequest(new { error = "refused", message = result.Error });
    }

    private bool IsAuthorized()
    {
        if (string.IsNullOrEmpty(_settings.ApiKey))
            return true; // no key configured: local/dev only, same fallback as the other RH-SHF controllers
        Request.Headers.TryGetValue("X-Api-Key", out var providedKey);
        var a = Encoding.UTF8.GetBytes(_settings.ApiKey);
        var b = Encoding.UTF8.GetBytes(providedKey.ToString());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}

/// <summary>One booked facility's programme attributes, as the portal holds them.</summary>
/// <param name="MessageId">Your id for this message. Applied once.</param>
/// <param name="Sequence">Your order of messages for the facility; higher is newer.</param>
/// <param name="FacilityId">The CRMS facility id (preferred).</param>
/// <param name="FacilityReference">The CRMS facility reference, when you do not hold its id.</param>
/// <param name="FacId">The FAC's portal id.</param>
/// <param name="Programme">The portal's programme code.</param>
/// <param name="Season">The farming season.</param>
/// <param name="State">The state the portal holds for the FAC.</param>
/// <param name="Lga">The local government area.</param>
/// <param name="Crops">The crops or commodities financed.</param>
/// <param name="EopIds">The EOPs financed by the facility.</param>
/// <param name="ApprovedEopValue">The EOP value approved for the programme. Not exposure.</param>
/// <param name="AssignedEopValue">Of it, what is assigned to suppliers.</param>
/// <param name="Currency">Three-letter currency of the values; NGN when omitted.</param>
/// <param name="OccurredAt">When the attributes changed on the portal (UTC).</param>
public record PortalPortfolioAttributeRequest(
    string MessageId,
    long Sequence,
    Guid? FacilityId,
    string? FacilityReference,
    string? FacId,
    string? Programme,
    string? Season,
    string? State,
    string? Lga,
    IReadOnlyList<string>? Crops,
    IReadOnlyList<string>? EopIds,
    decimal? ApprovedEopValue,
    decimal? AssignedEopValue,
    string? Currency,
    DateTime? OccurredAt);
