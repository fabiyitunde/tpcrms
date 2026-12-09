using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Integration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Canonical identifiers across the tracks (CRMS-LR-018 §5). Staff only. Reads the authoritative records; the one write records
/// identifier links, never a figure.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/canonical-references")]
public class CanonicalReferencesController : ControllerBase
{
    private readonly ResolveCanonicalReferenceHandler _resolve;
    private readonly LinkBorrowerPartiesHandler _link;

    public CanonicalReferencesController(ResolveCanonicalReferenceHandler resolve, LinkBorrowerPartiesHandler link)
    {
        _resolve = resolve;
        _link = link;
    }

    /// <summary>Find a facility by any of its identifiers.</summary>
    /// <remarks>
    /// Give the kind of identifier and its value: facility id or reference, case reference or application number, credit application
    /// id, offer id, core banking loan id, loan account number or client id, the participant id (the portal's FAC id or the corporate
    /// customer number), the portal's submission id, a mirrored transaction, a schedule version, or a repayment transaction
    /// reference. The answer lists every facility it names with all of its identifiers: programme, legal borrower type and key,
    /// offer, product, core banking references, active schedule and lifecycle stage. A borrower is never looked up by name, phone or
    /// contact, and two borrowers found by one identifier are listed separately, never merged. Only a system administrator, a risk
    /// manager, an Internal or Financial Control maker or checker, or an auditor may look one up (roles read from the database); the
    /// loan account number is answered masked.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(CanonicalResolution), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Resolve([FromQuery] CanonicalIdentifierKind kind, [FromQuery] string? value, CancellationToken ct)
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return Unauthorized(new ApiError("refused", "Sign in again.", null));
        var r = await _resolve.Handle(new ResolveCanonicalReferenceQuery(kind, value ?? string.Empty, userId), ct);
        if (r.IsSuccess) return Ok(r.Data);
        return r.Error == ResolveCanonicalReferenceHandler.NotPermitted
            ? StatusCode(StatusCodes.Status403Forbidden, new ApiError("refused", r.Error, null))
            : BadRequest(new ApiError("refused", r.Error, null));
    }

    /// <summary>Record the canonical borrower link for every booked facility now.</summary>
    /// <remarks>
    /// The same step the nightly run takes, for a system administrator or risk manager. Under the CanonicalBorrowerLinks switch, per
    /// programme and product: with it off, nothing is written. A facility that would tie one participant to a second core banking
    /// client, or one client to a second participant, is not linked; it is raised in the exception register. Answers the count of
    /// facilities by outcome.
    /// </remarks>
    [HttpPost("link-borrowers")]
    [ProducesResponseType(typeof(Dictionary<BorrowerLinkOutcome, int>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> LinkBorrowers(CancellationToken ct)
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return Unauthorized(new ApiError("refused", "Sign in again.", null));
        var r = await _link.Handle(new LinkBorrowerPartiesCommand(userId), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, new ApiError("refused", r.Error, null));
    }
}
