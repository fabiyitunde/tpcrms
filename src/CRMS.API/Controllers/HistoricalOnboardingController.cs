using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using CRMS.API.OpenApi;
using CRMS.Application.Common;
using CRMS.Application.Servicing.Historical;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Historical FAC onboarding and opening-balance certification (CRMS-LR-015): discover the loans core banking holds that no
/// CRMS facility booked, take the portal's evidence, reconstruct the opening balance at the cutover, certify it by IC and FC
/// on a hashed snapshot, and activate it by linking the loan to its facility. Nothing here books, posts or adjusts anything in
/// core banking. Every write needs the switch "Historical facility onboarding" on.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/historical-onboardings")]
public class HistoricalOnboardingController : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly IServiceProvider _sp;

    public HistoricalOnboardingController(IServiceProvider sp) => _sp = sp;

    private T H<T>() where T : notnull => _sp.GetRequiredService<T>();

    /// <summary>Discover a case's historical loans in core banking.</summary>
    /// <remarks>
    /// The case's customer is found by the BOA account the case repays from (never by name or phone), and every disbursed loan
    /// core banking holds for it that no CRMS booking made gets one onboarding. One loan is the case's; none means credit was
    /// approved without a booking (history only, no liability); more than one is held as a duplicate until an officer assigns
    /// the right one. Running it again finds the same onboardings. Reads core banking; writes nothing there.
    /// </remarks>
    [HttpPost("discover")]
    [ProducesResponseType(typeof(List<HistoricalOnboardingSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Discover([FromBody] HistoricalDiscoverBody body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await H<DiscoverHistoricalFacilitiesHandler>().Handle(new DiscoverHistoricalFacilitiesCommand(body.Track, body.SourceId, body.Cycle,
            u.Id, u.Name), ct));
    }

    /// <summary>Discover one core banking loan whose case is not known yet.</summary>
    /// <remarks>The onboarding is blocked, with a missing borrower mapping in the exception register, until its case is assigned.</remarks>
    [HttpPost("discover-loan")]
    [ProducesResponseType(typeof(HistoricalOnboardingSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> DiscoverLoan([FromBody] HistoricalDiscoverLoanBody body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await H<DiscoverHistoricalLoanHandler>().Handle(new DiscoverHistoricalLoanCommand(body.CbsLoanId, u.Id, u.Name), ct));
    }

    /// <summary>Assign a discovered loan to its CRMS case.</summary>
    /// <remarks>The loan must belong to the case customer's core banking client, found by the case's BOA account. A case and cycle has one loan.</remarks>
    [HttpPost("{id:guid}/case")]
    [ProducesResponseType(typeof(HistoricalOnboardingSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Assign(Guid id, [FromBody] HistoricalAssignBody body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await H<AssignHistoricalLoanToCaseHandler>().Handle(new AssignHistoricalLoanToCaseCommand(id, body.Track, body.SourceId, body.Cycle,
            body.Reason, u.Id, u.Name), ct));
    }

    /// <summary>The historical onboardings, most recently changed first.</summary>
    /// <remarks>Optionally only those in one status (Discovered, Held, ReadyForCertification, CertificationPending, Certified, Activated, HistoryOnly, Blocked).</remarks>
    [HttpGet]
    [ProducesResponseType(typeof(List<HistoricalOnboardingSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> List([FromQuery] HistoricalOnboardingStatus? status, [FromQuery] int take = 100, CancellationToken ct = default) =>
        Answer(await H<ListHistoricalOnboardingsHandler>().Handle(new ListHistoricalOnboardingsQuery(status, take), ct));

    /// <summary>One onboarding: identity, opening balance preview, source records, differences, exceptions and certifications.</summary>
    /// <remarks>
    /// The current snapshot's figures at the cutover, every source record's attribution (counted, excluded, after the cutover,
    /// held, a duplicate, information only or rejected) and the differences between core banking and the portal's evidence.
    /// </remarks>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(HistoricalOnboardingDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var r = await H<GetHistoricalOnboardingHandler>().Handle(new GetHistoricalOnboardingQuery(id), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Reconstruct and reconcile the opening balance at the cutover.</summary>
    /// <remarks>
    /// Rebuilt from core banking's own transactions up to the cutover date the bank set (nothing is reconstructed until it is
    /// set), checked against core banking's summary and its GL journals, and against the portal's evidence. Every difference is
    /// held in the exception register and stops certification. The same result as last time writes nothing new; a different one
    /// is a new snapshot, and a certification on the old one must be made again.
    /// </remarks>
    [HttpPost("{id:guid}/reconstruct")]
    [ProducesResponseType(typeof(HistoricalOnboardingDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Reconstruct(Guid id, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await H<ReconstructHistoricalOpeningBalanceHandler>().Handle(new ReconstructHistoricalOpeningBalanceCommand(id, u.Id, u.Name), ct));
    }

    /// <summary>The exceptions held for one onboarding.</summary>
    /// <remarks>Resolved by two people through the servicing exception register; each says whether it stops certification.</remarks>
    [HttpGet("{id:guid}/exceptions")]
    [ProducesResponseType(typeof(List<HistoricalExceptionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Exceptions(Guid id, CancellationToken ct)
    {
        var r = await H<GetHistoricalOnboardingHandler>().Handle(new GetHistoricalOnboardingQuery(id), ct);
        return r.IsSuccess ? Ok(r.Data!.Exceptions) : NotFound(Err(r.Error!));
    }

    /// <summary>Put the opening balance forward for IC and FC certification.</summary>
    /// <remarks>
    /// Only a snapshot with nothing left to resolve, at the cutover still in force. The IC maker, IC checker, FC maker and FC
    /// checker then decide it, four different people, none of them the one who put it forward.
    /// </remarks>
    [HttpPost("{id:guid}/certification")]
    [ProducesResponseType(typeof(OpeningBalanceCertificationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Submit(Guid id, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await H<SubmitOpeningBalanceCertificationHandler>().Handle(new SubmitOpeningBalanceCertificationCommand(id, u.Id, u.Name), ct));
    }

    /// <summary>Decide the certification's current stage (IC or FC review).</summary>
    /// <remarks>
    /// A maker recommends or returns; a checker approves or rejects. Self-approval and administrators without the stage's role
    /// are refused. If the snapshot or the evidence pack changed since it was put forward, the certification is superseded.
    /// </remarks>
    [HttpPost("certifications/{certificationId:guid}/decision")]
    [ProducesResponseType(typeof(OpeningBalanceCertificationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Decide(Guid certificationId, [FromBody] HistoricalDecisionBody body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await H<DecideOpeningBalanceCertificationHandler>().Handle(new DecideOpeningBalanceCertificationCommand(certificationId, body.Approve,
            body.Reason, u.Id, u.Name), ct));
    }

    /// <summary>Activate a certified historical facility.</summary>
    /// <remarks>
    /// Checks the certification's approval once more, the cutover, and that a fresh reconstruction gives the certified hash;
    /// then links the loan to its facility as core banking holds it and builds the balance projection. Nothing is posted to
    /// core banking. Activating again answers `alreadyActivated` and changes nothing.
    /// </remarks>
    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType(typeof(HistoricalActivationResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Activate(Guid id, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await H<ActivateHistoricalFacilityHandler>().Handle(new ActivateHistoricalFacilityCommand(id, u.Id, u.Name), ct));
    }

    /// <summary>Check an activated facility for late arrivals and later reversals.</summary>
    /// <remarks>
    /// A transaction dated on or before the cutover that reached core banking after the certified watermark, or a repayment in
    /// the certified opening that core banking has since reversed, is held for a person. Neither holds the loan's money.
    /// </remarks>
    [HttpPost("{id:guid}/after-activation-check")]
    [ProducesResponseType(typeof(List<HistoricalExceptionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> CheckAfterActivation(Guid id, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await H<CheckHistoricalFacilityAfterActivationHandler>().Handle(new CheckHistoricalFacilityAfterActivationCommand(id, u.Id, u.Name), ct));
    }

    /// <summary>Every certification of an onboarding, with its IC and FC references.</summary>
    /// <remarks>Oldest first: superseded, rejected, certified and activated certifications all stay.</remarks>
    [HttpGet("{id:guid}/certifications")]
    [ProducesResponseType(typeof(List<OpeningBalanceCertificationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Certifications(Guid id, CancellationToken ct) =>
        Answer(await H<GetHistoricalCertificationHistoryHandler>().Handle(new GetHistoricalCertificationHistoryQuery(id), ct));

    /// <summary>Every step of an onboarding, in order, with who took it.</summary>
    /// <remarks>Written once and never changed.</remarks>
    [HttpGet("{id:guid}/audit")]
    [ProducesResponseType(typeof(List<HistoricalAuditDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Audit(Guid id, CancellationToken ct) =>
        Answer(await H<GetHistoricalOnboardingAuditHandler>().Handle(new GetHistoricalOnboardingAuditQuery(id), ct));

    /// <summary>Upload a portal evidence pack file for a FAC and season.</summary>
    /// <remarks>
    /// The same JSON pack the portal can send by API, as a file (base64). Its SHA-256 is kept, its pack hash checked against the
    /// records, and it is kept once on (source, pack id).
    /// </remarks>
    [HttpPost("evidence-packs")]
    [ProducesResponseType(typeof(HistoricalEvidencePackResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UploadPack([FromBody] HistoricalPackUploadBody body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        byte[] content;
        try { content = Convert.FromBase64String(body.ContentBase64 ?? ""); }
        catch (FormatException) { return BadRequest(Err("contentBase64 is not base64.")); }
        HistoricalEvidencePackInput? pack;
        try { pack = JsonSerializer.Deserialize<HistoricalEvidencePackInput>(content, Json); }
        catch (JsonException) { pack = null; }
        if (pack is null)
            return BadRequest(Err("The file is not an evidence pack (JSON)."));
        var r = await H<ReceiveHistoricalEvidencePackHandler>().Handle(new ReceiveHistoricalEvidencePackCommand(pack, HistoricalHashing.Sha256(content),
            "FILE", u.Name, content, body.FileName ?? "pack.json"), ct);
        return PackAnswer(r);
    }

    internal IActionResult PackAnswer(ApplicationResult<HistoricalEvidencePackResultDto> r)
    {
        if (r.IsSuccess) return Ok(r.Data);
        return r.Error!.StartsWith(ReceiveHistoricalEvidencePackHandler.ConflictPrefix, StringComparison.Ordinal)
            ? Conflict(Err(r.Error))
            : BadRequest(Err(r.Error));
    }

    private IActionResult Answer<T>(ApplicationResult<T> r) => r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error ?? "Refused."));

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>The case whose historical loans to discover: its track, its id, and (RH-SHF) the cycle, the current one when left out.</summary>
public record HistoricalDiscoverBody(FacilityTrack Track, Guid SourceId, int? Cycle);

/// <summary>A core banking loan id.</summary>
public record HistoricalDiscoverLoanBody(long CbsLoanId);

/// <summary>The case a discovered loan belongs to, and why (kept in the audit).</summary>
public record HistoricalAssignBody(FacilityTrack Track, Guid SourceId, int? Cycle, string Reason);

/// <summary>A certification stage's decision: approve (a maker recommends, a checker approves) or not, with the reason.</summary>
public record HistoricalDecisionBody(bool Approve, string? Reason);

/// <summary>An evidence pack file: its name and its content as base64.</summary>
public record HistoricalPackUploadBody(string? FileName, string? ContentBase64);
