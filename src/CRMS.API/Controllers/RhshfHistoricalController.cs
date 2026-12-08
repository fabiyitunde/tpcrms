using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Servicing.Historical;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// The RH-SHF portal's side of historical onboarding (CRMS-LR-015): send the read-only evidence pack for a FAC and season,
/// with each record's evidence file, and read whether the FAC's historical opening balances are certified. The portal is an
/// evidence source only: nothing it sends is ever a facility, an interest figure or a balance. Same X-Api-Key and guard as the
/// other servicing endpoints.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1/historical")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class RhshfHistoricalController : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly ReceiveHistoricalEvidencePackHandler _receive;
    private readonly AttachHistoricalEvidenceFileHandler _attach;
    private readonly GetPortalHistoricalOpeningsHandler _openings;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfHistoricalController> _logger;

    public RhshfHistoricalController(ReceiveHistoricalEvidencePackHandler receive, AttachHistoricalEvidenceFileHandler attach,
        GetPortalHistoricalOpeningsHandler openings, IOptions<RhshfSettings> settings, ILogger<RhshfHistoricalController> logger)
    {
        _receive = receive;
        _attach = attach;
        _openings = openings;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>Send a FAC's evidence pack for one season.</summary>
    /// <remarks>
    /// One row per source record (EOP, CREDIT_CASE, LOAN_BOOKING, SUPPLIER_PAYMENT, FINANCING_PAYMENT, TRANCHE, GRAIN_SETTLEMENT,
    /// REPAYMENT or DISBURSEMENT) with its stable `sourceRecordId`, amount, date, core banking reference, maker, checker and the
    /// SHA-256 of its evidence, cut at the cutover (later records marked `afterCutover`). `packHash` is the SHA-256 of one line per
    /// record ordered by `sourceRecordId`, each `sourceRecordId|recordType|amount(0.00)|date(yyyy-MM-dd)|cbsReference|evidenceHash`,
    /// joined with a line feed; the CRMS recomputes it and refuses a pack that does not match. Each (`source`, `packId`) is kept
    /// once: the same pack again is answered `duplicate: true`; the same id with other content is 409, so send a changed pack
    /// under a new `packId`. A changed pack on a facility whose opening balance was put forward for certification makes it be
    /// certified again (`recertificationNeeded`). The CRMS keeps the SHA-256 of the body as received. Matched to the FAC's
    /// facilities by `facId`, `season` and `programme` only. `not_enabled` while the bank has not switched historical onboarding on.
    /// </remarks>
    [HttpPost("evidence-packs")]
    [RequestBodyDoc(typeof(HistoricalEvidencePackInput),
        Example = """{"source":"RHSHF-PORTAL","packId":"PACK-FAC123-2026DRY-1","facId":"FAC-123","programme":"RH-SHF-DRY-2026","season":"2026-DRY","cutoverAt":"2026-11-30T23:00:00Z","packHash":"<sha-256 of the records>","records":[{"sourceRecordId":"EOP-778","recordType":"EOP","amount":12000000.00,"currency":"NGN","date":"2026-05-02","cbsReference":null,"maker":"m.bello","checker":"a.okafor","evidenceHash":"<sha-256 of the evidence file>"}]}""")]
    [ProducesResponseType(typeof(HistoricalEvidencePackResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Pack(CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("RH-SHF historical pack: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new ApiError("unauthorized", "Invalid or missing API key.", null));
        }
        string raw;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
            raw = await reader.ReadToEndAsync(ct);
        HistoricalEvidencePackInput? body;
        try { body = JsonSerializer.Deserialize<HistoricalEvidencePackInput>(raw, Json); }
        catch (JsonException) { body = null; }
        if (body is null)
            return BadRequest(new ApiError("invalid", "The body is not an evidence pack.", null));

        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        var r = await _receive.Handle(new ReceiveHistoricalEvidencePackCommand(body, sha, "API", "rhshf-portal"), ct);
        if (r.IsSuccess) return Ok(r.Data);
        if (r.Error == HistoricalOnboardingSteps.Off) return NotFound(new ApiError("not_enabled", r.Error, null));
        if (r.Error!.StartsWith(ReceiveHistoricalEvidencePackHandler.ConflictPrefix, StringComparison.Ordinal))
            return Conflict(new ApiError("conflict", r.Error, null));
        return BadRequest(new ApiError("invalid", r.Error, null));
    }

    /// <summary>Send the evidence file of one record of a pack.</summary>
    /// <remarks>
    /// The file's SHA-256 must be the `evidenceHash` the record was sent with; any other file is refused. The same file again
    /// is answered with its hash and changes nothing. At most 20 MB.
    /// </remarks>
    [HttpPost("evidence-packs/{source}/{packId}/records/{sourceRecordId}/file")]
    [ProducesResponseType(typeof(HistoricalEvidenceFileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> File(string source, string packId, string sourceRecordId, [FromBody] HistoricalEvidenceFileBody body, CancellationToken ct)
    {
        if (!IsAuthorized())
            return Unauthorized(new ApiError("unauthorized", "Invalid or missing API key.", null));
        byte[] content;
        try { content = Convert.FromBase64String(body.ContentBase64 ?? ""); }
        catch (FormatException) { return BadRequest(new ApiError("invalid", "contentBase64 is not base64.", null)); }
        var r = await _attach.Handle(new AttachHistoricalEvidenceFileCommand(source, packId, sourceRecordId, content, body.FileName ?? "evidence",
            body.ContentType ?? "application/octet-stream", "rhshf-portal"), ct);
        if (r.IsSuccess) return Ok(new HistoricalEvidenceFileResult(r.Data!));
        if (r.Error == HistoricalOnboardingSteps.Off) return NotFound(new ApiError("not_enabled", r.Error, null));
        return r.Error!.StartsWith(ReceiveHistoricalEvidencePackHandler.InvalidPrefix, StringComparison.Ordinal)
            ? BadRequest(new ApiError("invalid", r.Error, null))
            : NotFound(new ApiError("not_found", r.Error, null));
    }

    /// <summary>A FAC's historical opening balances and whether each is certified.</summary>
    /// <remarks>
    /// UNDER_CERTIFICATION: IC and FC have not certified it yet, so nothing is final and no figure is given. CERTIFIED: certified
    /// on `certifiedOn`, as at `cutoverDate`, with the opening figures; show "opening balance certified on {certifiedOn}".
    /// HISTORY_ONLY: programme history with no booked loan, never a liability. Only the FAC named by `facId`.
    /// </remarks>
    [HttpGet("opening-balances")]
    [ProducesResponseType(typeof(List<PortalHistoricalOpeningDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> OpeningBalances([FromQuery] string? facId, [FromQuery] string? season, CancellationToken ct)
    {
        if (!IsAuthorized())
            return Unauthorized(new ApiError("unauthorized", "Invalid or missing API key.", null));
        var r = await _openings.Handle(new GetPortalHistoricalOpeningsQuery(facId ?? "", season), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(new ApiError("not_enabled", r.Error, null));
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

/// <summary>A record's evidence file: its name, media type and content as base64.</summary>
public record HistoricalEvidenceFileBody(string? FileName, string? ContentType, string? ContentBase64);

/// <summary>The SHA-256 of the evidence file the CRMS kept.</summary>
public record HistoricalEvidenceFileResult(string Sha256);
