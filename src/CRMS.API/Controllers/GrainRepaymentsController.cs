using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Grain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Grain repayment approval and posting for staff (CRMS-LR-009). A GMP debt offset the RH-SHF portal sent becomes a loan
/// repayment only through the CRMS's two-person money approval, the check just before posting and the posting
/// orchestrator, and counts only once core banking's confirmed repayment is read back and reconciled. Every role is read
/// from the database at the moment of the call; an administrator role gives nothing here.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/grain-allocations/{allocationId:guid}")]
public class GrainRepaymentsController : ControllerBase
{
    private readonly GetGrainAllocationDetailHandler _detail;
    private readonly GetGrainPostingReadinessHandler _readiness;
    private readonly GetGrainRepaymentHistoryHandler _history;
    private readonly ActOnGrainAllocationHandler _act;

    public GrainRepaymentsController(GetGrainAllocationDetailHandler detail, GetGrainPostingReadinessHandler readiness,
        GetGrainRepaymentHistoryHandler history, ActOnGrainAllocationHandler act)
    {
        _detail = detail;
        _readiness = readiness;
        _history = history;
        _act = act;
    }

    /// <summary>One grain allocation as the CRMS holds it.</summary>
    /// <remarks>
    /// The portal's facts, the tonnes and amount going to the loan and held, the reservation, the approval, the posting and its
    /// core banking reference, the CRMS-LR-009 state, the externalId core banking holds the repayment under, the exceptions
    /// raised and what the caller may do next.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(GrainAllocationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Detail(Guid allocationId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _detail.Handle(new GetGrainAllocationDetailQuery(allocationId, user.Id), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>Whether the approved offset may be posted now, and why not.</summary>
    /// <remarks>
    /// Runs the check made just before posting without acting on it: the switch, the loan (open, the FAC's), the reservation,
    /// the batch's tonnes, the e-WR verification and valuation, the money facts the approvers signed, the approval itself,
    /// core banking read now, the nightly debit window, any loan-wide hold, and whether the loan can still take the amount.
    /// `outcome` is Ready, Wait (something passing) or Hold (a material change: a new approval is needed). Nothing is held,
    /// raised or posted by asking.
    /// </remarks>
    [HttpGet("posting-readiness")]
    [ProducesResponseType(typeof(GrainPostingReadinessDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Readiness(Guid allocationId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _readiness.Handle(new GetGrainPostingReadinessQuery(allocationId, user.Id), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>Everything recorded about the grain repayment, in order.</summary>
    /// <remarks>
    /// The portal's messages, the allocation's audit, every approval raised for it with each decision and its evidence
    /// fingerprints, the reservation's audit, each posting with its attempts at core banking and the externalId sent, and the
    /// exceptions raised. Read from the append-only records.
    /// </remarks>
    [HttpGet("history")]
    [ProducesResponseType(typeof(GrainRepaymentHistoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> History(Guid allocationId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _history.Handle(new GetGrainRepaymentHistoryQuery(allocationId, user.Id), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>Act on a grain allocation.</summary>
    /// <remarks>
    /// `SendForApproval` raises the CRMS's money approval for a reserved offset (FC maker and FC checker by default), or a new
    /// one for an approved offset the check before posting held. `Recheck` checks a held offset against the loan again.
    /// `RaiseReversal` raises the four-stage reversal of a posted offset the portal asked to undo. `RequestTonnesRelease`
    /// asks for a reversed offset's held tonnes to be given back to the batch, and `ReleaseTonnes` gives them back once that
    /// approval is complete. The person who raises an approval can never decide it.
    /// </remarks>
    [HttpPost("actions/{action}")]
    [ProducesResponseType(typeof(GrainActionResultDoc), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Act(Guid allocationId, GrainAllocationAction action, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _act.Handle(new ActOnGrainAllocationCommand(allocationId, action, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(new GrainActionResultDoc(r.Data!)) : BadRequest(Err(r.Error!));
    }

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>What was done.</summary>
/// <param name="Message">A sentence saying what happened (for example "Sent for approval as APR-...").</param>
public record GrainActionResultDoc(string Message);
