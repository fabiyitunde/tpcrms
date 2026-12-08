using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Statements;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// What the RH-SHF portal's "My Loans &amp; Repayments" reads (CRMS-LR-016): a FAC's portfolio and register, each
/// facility's summary, balance and opening position, its pending and held items, and its loan statements and schedule
/// documents with signed PDF and Excel downloads. Same X-Api-Key, guard and `facId` rule as the servicing reads: another
/// FAC's case, an unknown case and a case on another track are all 404. Nothing here changes a figure; the two POSTs
/// produce a document from figures the CRMS already holds and are keyed on the portal's own `requestId`.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1/credit-profiles/{reference}/facility")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class RhshfFacLoansController : ControllerBase
{
    private readonly FacLoanFeedService _feed;
    private readonly FacStatementService _documents;
    private readonly PortalDocumentLinks _links;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfFacLoansController> _logger;

    public RhshfFacLoansController(FacLoanFeedService feed, FacStatementService documents, PortalDocumentLinks links, IOptions<RhshfSettings> settings,
        ILogger<RhshfFacLoansController> logger)
    {
        _feed = feed;
        _documents = documents;
        _links = links;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>A FAC's loans: portfolio totals per currency and the facility register.</summary>
    /// <remarks>
    /// Every booked RH-SHF loan of the FAC named by `facId`, across seasons and cycles; an approved offer that is not yet
    /// booked is never listed. `totals` has one entry per currency, never added across currencies; a facility whose
    /// balance is not currently available is left out of the money totals and counted in `facilitiesWithoutCurrentBalance`
    /// (`complete` false), never taken as zero. The register can be filtered by `programme`, `season`, `status`,
    /// `currency` and `product`, searched by facility or case reference (`search`), and paged (`page`, `pageSize` up to 100).
    /// A FAC with no booked loan gets `hasBookedFacility` false and an empty list. `not_enabled` while the bank has not
    /// switched the FAC dashboard on.
    /// </remarks>
    [HttpGet("~/v1/fac-loans")]
    [ProducesResponseType(typeof(FacPortfolioDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Portfolio([FromQuery] string? facId, [FromQuery] string? programme, [FromQuery] string? season, [FromQuery] string? status,
        [FromQuery] string? currency, [FromQuery] string? product, [FromQuery] string? search, [FromQuery] int? page, [FromQuery] int? pageSize,
        CancellationToken ct) =>
        Answer("portfolio", () => _feed.PortfolioAsync(new FacPortfolioQuery(facId ?? "", programme, season, status, currency, product, search,
            page ?? 1, pageSize ?? 20), ct));

    /// <summary>One facility's page: terms, balance under its own labels, and opening position.</summary>
    /// <remarks>
    /// What was booked (reference, programme, season, product, approved amount, drawn principal, booking and disbursement
    /// dates, loan account masked to its last four digits), the terms core banking booked it on (rate and method, tenor,
    /// frequency, grace, maturity), and the balance: facility limit, drawn principal, outstanding principal, posted unpaid
    /// interest, interest accrued and not yet posted, unpaid charges, total obligation, amount due, amount overdue and
    /// unapplied funds, each under its own label, with `asOf` and `reconciliationStatus`. A balance older than the bank's
    /// freshness limit, or one core banking could not give, has `available` false and no figures: show the message,
    /// never zero. `openingBalance.status` is NOT_HISTORICAL, CERTIFIED (with its figures) or UNDER_CERTIFICATION (no
    /// figures: show "Opening position under certification"). `authoritative` is false while any of that is not settled.
    /// </remarks>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(FacFacilitySummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Summary(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("summary", () => _feed.SummaryAsync(new PortalServicingRequest(reference, facId ?? "", cycle), ct));

    /// <summary>What is pending or held on the facility and so in no balance.</summary>
    /// <remarks>
    /// Grain offsets not yet posted (HELD, AWAITING_APPROVAL, AWAITING_CONFIRMATION, UNDER_REVIEW, REVERSAL_REQUESTED),
    /// collection-account money not yet applied (PENDING, IN_SUSPENSE), amounts reserved for a repayment in progress,
    /// payment notices (never repayments), nightly debits that collected nothing, and differences BOA is reviewing. None of
    /// these is a confirmed repayment; show them apart from the repayments. No internal BOA notes are included.
    /// </remarks>
    [HttpGet("pending")]
    [ProducesResponseType(typeof(FacPendingItemsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Pending(string reference, [FromQuery] string? facId, [FromQuery] int? cycle, CancellationToken ct) =>
        Answer("pending", () => _feed.PendingAsync(new PortalServicingRequest(reference, facId ?? "", cycle), ct));

    /// <summary>Produce a loan statement for a period.</summary>
    /// <remarks>
    /// Builds the statement from the CRMS's record of core banking's transactions: the opening position (principal,
    /// interest, fees, penalties, unapplied funds), one line per transaction and per instalment falling due, with its
    /// split, debit or credit and running balance, and the closing position. `outcome` is ISSUED only when the opening plus
    /// the movements equals the closing, the closing principal agrees with core banking, the record is not in mismatch
    /// and any historical opening balance is certified; otherwise WITHHELD with `withheldCode` (NOT_RECONCILED,
    /// MISMATCH, UNDER_CERTIFICATION, NOT_AVAILABLE) and no figures at all: show "Statement unavailable: awaiting financial
    /// reconciliation". `to` may not be later than the day core banking was last read. Keyed on your `requestId`: the same
    /// id again returns the same statement with the same figures; the same id for another period is 409. `downloads`
    /// carries signed PDF and Excel addresses, valid for four hours. Every request is logged with `requestedBy`.
    /// </remarks>
    [HttpPost("statements")]
    [ProducesResponseType(typeof(FacStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> IssueStatement(string reference, [FromBody] FacStatementRequest? body, CancellationToken ct)
    {
        if (!IsAuthorized()) return Refused("statement");
        if (body is null || string.IsNullOrWhiteSpace(body.FacId) || string.IsNullOrWhiteSpace(body.RequestId))
            return BadRequest(new { error = "missing_field", message = "facId, requestId, from and to are required." });
        var result = await _documents.PortalIssueStatementAsync(reference, body, ct);
        if (result.Data is { Reference: { } r } dto && dto.Outcome == FacStatementBuilder.Issued)
            return Ok(dto with { Downloads = Links(reference, r, body.FacId) });
        return Answer(result);
    }

    /// <summary>A statement produced earlier, read again by its reference.</summary>
    /// <remarks>
    /// Rebuilt from the snapshot it was produced from, so its figures and `contentHash` are the same as when it was issued,
    /// whatever has happened to the loan since. Another FAC's statement, or a reference that does not exist, is 404.
    /// </remarks>
    [HttpGet("statements/{statementReference}")]
    [ProducesResponseType(typeof(FacStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Statement(string reference, string statementReference, [FromQuery] string? facId, [FromQuery] int? cycle,
        [FromQuery] string? requestedBy, CancellationToken ct)
    {
        if (!IsAuthorized()) return Refused("statement replay");
        var found = await _documents.PortalFindAsync(reference, facId ?? "", cycle, statementReference, FacDocumentFormat.Json,
            FacStatementService.ActionReplay, requestedBy, ct);
        if (found.Data is not { } d || d.Statement.Kind != FacDocumentKind.Statement)
            return NotFound(new { error = "not_found", message = found.Message ?? FacStatementService.StatementNotFound });
        var dto = await _documents.ReplayStatementAsync(d.Statement, d.Facility, d.Actor, ct: ct);
        return Ok(dto.Outcome == FacStatementBuilder.Issued ? dto with { Downloads = Links(reference, d.Statement.Reference, facId ?? "") } : dto);
    }

    /// <summary>Produce the loan's repayment schedule as a document.</summary>
    /// <remarks>
    /// Core banking's schedule for the loan, as the CRMS recorded it: schedule id and version, effective date, each instalment
    /// with its due date, opening principal, principal, interest and charges due, total, what is paid, its status and the
    /// closing principal. Only the schedule in force; earlier versions are in the schedule history read. When core banking's
    /// schedule has not been read, `available` is false and there are no lines: the CRMS never works one out. Keyed on your
    /// `requestId`. `downloads` carries signed PDF and Excel addresses.
    /// </remarks>
    [HttpPost("schedule-document")]
    [ProducesResponseType(typeof(FacScheduleDocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> IssueSchedule(string reference, [FromBody] FacScheduleDocumentRequest? body, CancellationToken ct)
    {
        if (!IsAuthorized()) return Refused("schedule document");
        if (body is null || string.IsNullOrWhiteSpace(body.FacId) || string.IsNullOrWhiteSpace(body.RequestId))
            return BadRequest(new { error = "missing_field", message = "facId and requestId are required." });
        var result = await _documents.PortalIssueScheduleAsync(reference, body, ct);
        if (result.Data is { Reference: { } r, Available: true } doc)
            return Ok(doc with { Downloads = Links(reference, r, body.FacId) });
        return Answer(result);
    }

    /// <summary>Download a statement or schedule document as PDF or Excel.</summary>
    /// <remarks>
    /// Use the address from `downloads`: it carries a token for that one document and format, valid for four hours, and
    /// still needs the X-Api-Key and the FAC's `facId`. `format` is `pdf` or `xlsx`. The file is rebuilt from the document's
    /// snapshot, with account numbers and identifiers masked to their last four characters; spreadsheet text never starts a
    /// formula. A withheld statement has no file (400). An expired or edited address is 403. Every download, and every
    /// refusal, is logged with `requestedBy`.
    /// </remarks>
    [HttpGet("documents/{documentReference}/{format}")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Download(string reference, string documentReference, string format, [FromQuery] string? facId, [FromQuery] int? cycle,
        [FromQuery] string? requestedBy, [FromQuery(Name = PortalDocumentLinks.TokenParameter)] string? token, CancellationToken ct)
    {
        if (!IsAuthorized()) return Refused("document download");
        var kind = FacStatementService.FormatOf(format);
        if (kind is null)
            return BadRequest(new { error = "invalid", message = "format is pdf or xlsx." });
        var actor = new FacDocumentActor(FacStatementAudience.Portal, requestedBy ?? "rhshf-portal", null, facId);
        if (!_links.IsValid(Request.Path.Value ?? "", token))
        {
            await _documents.DenyAsync(actor, reference, null, null, null, kind.Value, FacStatementService.ActionDownload,
                $"Link expired or not valid for {documentReference}.", ct);
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "forbidden", message = "This link has expired or is not valid. Produce the document again." });
        }
        var found = await _documents.PortalFindAsync(reference, facId ?? "", cycle, documentReference, kind.Value, FacStatementService.ActionDownload, requestedBy, ct);
        if (found.Data is not { } d)
            return NotFound(new { error = found.Refusal == PortalServicingRefusal.NotEnabled ? "not_enabled" : "not_found", message = found.Message });
        var file = await _documents.RenderAsync(d.Statement, d.Facility, kind.Value, d.Actor, ct);
        if (file.Data is not { } f)
            return BadRequest(new { error = "invalid", message = file.Message });
        return File(f.Content, f.ContentType, f.FileName);
    }

    private FacDocumentLinksDto Links(string reference, string documentReference, string facId)
    {
        // Case and document references are URL-safe (letters, digits, hyphens), so the signed path is the path requested.
        var basePath = $"/v1/credit-profiles/{reference}/facility/documents/{documentReference}";
        var fac = $"&facId={Uri.EscapeDataString(facId)}";
        var pdf = _links.Sign($"{basePath}/pdf");
        var xlsx = _links.Sign($"{basePath}/xlsx");
        return new FacDocumentLinksDto(Request.PathBase + pdf.Url + fac, Request.PathBase + xlsx.Url + fac, pdf.ExpiresAt);
    }

    private async Task<IActionResult> Answer<T>(string what, Func<Task<PortalServicingResult<T>>> read)
    {
        if (!IsAuthorized()) return Refused(what);
        return Answer(await read());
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

    private IActionResult Refused(string what)
    {
        _logger.LogWarning("RH-SHF FAC loans {What}: invalid API key from {RemoteIp}", what, HttpContext.Connection.RemoteIpAddress);
        return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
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
