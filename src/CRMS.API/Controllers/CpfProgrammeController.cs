using System.Security.Cryptography;
using System.Text;
using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Common;
using CRMS.Application.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// Cooperative Production Financing for the Farmers Portal, its programme source (CRMS-LR-019 slice A, A19-API, A19-COOP). The portal sends
/// a cooperative and its members (participant type COOPERATIVE or COOPERATIVE_MEMBER) and the cooperative's credit application; the CRMS
/// resolves the legal borrower, takes the credit decision through two-person approval and books through its shared booking. Same X-Api-Key
/// and guard as the other portal endpoints. Every read is scoped to the cooperative that applied (send its id as `participantId`);
/// anything else is 404. Everything answers `not_enabled` while the bank has CPF switched off.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration, which is also CPF's programme source.")]
[Route("v1/programmes/cpf")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class CpfProgrammeController : ControllerBase
{
    private readonly ProgrammeFinancingService _programmes;
    private readonly RhshfSettings _settings;
    private readonly ILogger<CpfProgrammeController> _logger;

    public CpfProgrammeController(ProgrammeFinancingService programmes, IOptions<RhshfSettings> settings, ILogger<CpfProgrammeController> logger)
    {
        _programmes = programmes;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>Send a cooperative or one of its members.</summary>
    /// <remarks>
    /// `participantType` is COOPERATIVE or COOPERATIVE_MEMBER; a member names its cooperative's id as `cooperativeId`, and the cooperative
    /// must have been sent first. A cooperative is mapped to its registration record: one cooperative per normalised `registrationNumber`,
    /// whatever id it comes under. Keyed on your `participantId` and `version`: the same version again is answered `duplicate: true` and
    /// changes nothing; an older version is answered `Stale`; changed details need a higher version. `eligibility` (ELIGIBLE, NOT_ELIGIBLE,
    /// PENDING) is kept as you send it. A participant never owes anything by being one: no loan or facility is made here. `callbackUrl` on a
    /// cooperative is where its PROGRAMME_* updates go.
    /// </remarks>
    [HttpPost("participants")]
    [ProducesResponseType(typeof(ProgrammeIntakeResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Participant([FromBody] ProgrammeParticipantMessage body, CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        if (Wrong(body.Programme) is { } refused) return refused;
        return Answer(await _programmes.ReceiveParticipantAsync(body, ct));
    }

    /// <summary>Send a cooperative's credit application.</summary>
    /// <remarks>
    /// Made by a cooperative (`participantType` COOPERATIVE) the CRMS already holds, under an approved product policy in force (`policyCode`).
    /// `members` lists the members asked for, each by id; they must have been sent first. `guarantees` are kept as credit evidence only and
    /// never become a loan. Keyed on your `applicationId` and `version` like participants: a resend is the same application; the same
    /// version with other content is refused and raised for a person. Nothing is owed until the bank has approved the financing and core
    /// banking has disbursed it; you hear each step as a PROGRAMME_* update.
    /// </remarks>
    [HttpPost("applications")]
    [ProducesResponseType(typeof(ProgrammeIntakeResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Application([FromBody] ProgrammeApplicationMessage body, CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        if (Wrong(body.Programme) is { } refused) return refused;
        return Answer(await _programmes.ReceiveApplicationAsync(body, ct));
    }

    /// <summary>Check whether a participant may apply, and who would borrow.</summary>
    /// <remarks>
    /// Says whether the CRMS holds the participant, whether two people have verified its registration record and BOA account, whether it
    /// may apply, and the legal borrower type the bank's current CPF structure gives it (`legalBorrowerType`, `borrowerStructure`).
    /// `problems` lists what stands in the way.
    /// </remarks>
    [HttpGet("participants/{participantId}/validation")]
    [ProducesResponseType(typeof(ProgrammeApplicantValidationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Validation(string participantId, [FromQuery] string? participantType, CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        return Answer(await _programmes.ValidateApplicantAsync(SwitchProgrammes.Cpf, participantType ?? "COOPERATIVE", participantId, ct));
    }

    /// <summary>Read an application: its credit decision, facilities, balances and exceptions.</summary>
    /// <remarks>
    /// The approved offer (`creditApprovalReference`, `approvedAmount`, `borrowerModel`, members' sub-limits), each legal borrower's facility
    /// mapping with the facility's status, masked loan account and balance as core banking last gave it (null when not read, never zero),
    /// and open exceptions. Only the cooperative that applied may read it: send its id as `participantId`; anything else is 404.
    /// </remarks>
    [HttpGet("applications/{applicationId}")]
    [ProducesResponseType(typeof(ProgrammeApplicationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReadApplication(string applicationId, [FromQuery] string? participantId, [FromQuery] string? programme,
        CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        return Answer(await _programmes.ApplicationForSourceAsync(programme ?? SwitchProgrammes.Cpf, applicationId, participantId ?? "", ct));
    }

    /// <summary>Read an application's audit history.</summary>
    /// <remarks>Every message, refusal, decision and booking step on the application, oldest first, with who, when and the correlation id.
    /// Scoped like the application read.</remarks>
    [HttpGet("applications/{applicationId}/audit")]
    [ProducesResponseType(typeof(IReadOnlyList<ProgrammeAuditDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Audit(string applicationId, [FromQuery] string? participantId, [FromQuery] string? programme, CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        var app = await _programmes.ApplicationForSourceAsync(programme ?? SwitchProgrammes.Cpf, applicationId, participantId ?? "", ct);
        if (!app.IsSuccess) return Answer(app);
        return Answer(await _programmes.AuditTrailAsync(app.Data!.Id, ct));
    }

    /// <summary>Preview a facility's repayment schedule (indicative).</summary>
    /// <remarks>Core banking's own calculation for the policy's product, marked Indicative: the schedule the loan is booked on is core
    /// banking's. `shapeMatchesPolicy` says whether the product gives the policy's harvest-aligned shape. Name the facility by its
    /// `mappingId` from the application read. Scoped like the application read.</remarks>
    [HttpGet("applications/{applicationId}/facilities/{mappingId:guid}/schedule-preview")]
    [ProducesResponseType(typeof(ProgrammeSchedulePreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Schedule(string applicationId, Guid mappingId, [FromQuery] string? participantId, [FromQuery] string? programme,
        CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        var app = await _programmes.ApplicationForSourceAsync(programme ?? SwitchProgrammes.Cpf, applicationId, participantId ?? "", ct);
        if (!app.IsSuccess) return Answer(app);
        if (app.Data!.Mappings.All(m => m.Id != mappingId)) return NotFound(new { error = "not_found", message = ProgrammeFinancingService.NotFound });
        return Answer(await _programmes.PreviewScheduleAsync(mappingId, null, ct));
    }

    /// <summary>Wrong programme for this endpoint (ADP-018): only CPF and its specific programmes come here.</summary>
    private BadRequestObjectResult? Wrong(string? programme) =>
        SwitchProgrammes.Canonical(programme) == SwitchProgrammes.Cpf
            ? null
            : BadRequest(new { error = "wrong_programme", message = $"Programme {programme ?? "(none)"} is not Cooperative Production Financing." });

    private IActionResult Answer<T>(ApplicationResult<T> r)
    {
        if (r.IsSuccess) return Ok(r.Data);
        return r.Error switch
        {
            ProgrammeFinancingService.NotEnabled => NotFound(new { error = "not_enabled", message = r.Error }),
            ProgrammeFinancingService.NotFound => NotFound(new { error = "not_found", message = "Not found." }),
            _ => BadRequest(new { error = "refused", message = r.Error }),
        };
    }

    private bool IsAuthorized()
    {
        if (string.IsNullOrEmpty(_settings.ApiKey))
            return true; // no key configured: local/dev only, same fallback as the other portal controllers
        Request.Headers.TryGetValue("X-Api-Key", out var providedKey);
        var ok = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(_settings.ApiKey), Encoding.UTF8.GetBytes(providedKey.ToString()));
        if (!ok)
            _logger.LogWarning("CPF programme: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
        return ok;
    }
}
