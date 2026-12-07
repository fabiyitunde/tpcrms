using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using CRMS.Application.Grain;
using CRMS.Application.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// The RH-SHF portal's grain allocations (CRMS-LR-007, CRMSQA#11): each allocation of a GMP batch the portal approved,
/// by route (debt offset, ordinary sale, unclassified, held, cancelled), so that the same tonnes can never both be
/// paid in cash and set against a loan, and a debt offset is applied to the FAC's loan only through the CRMS's own
/// approval and core banking. Same X-Api-Key as the credit-profile endpoints.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1")]
[PortalInboundGuard(PortalInboundGuardAttribute.Submissions)]
public class RhshfGrainRepaymentsController : ControllerBase
{
    private readonly IntakeGrainAllocationHandler _intake;
    private readonly GetPortalGrainAllocationHandler _status;
    private readonly GetPortalGrainBatchHandler _batch;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfGrainRepaymentsController> _logger;

    public RhshfGrainRepaymentsController(IntakeGrainAllocationHandler intake, GetPortalGrainAllocationHandler status, GetPortalGrainBatchHandler batch,
        IOptions<RhshfSettings> settings, ILogger<RhshfGrainRepaymentsController> logger)
    {
        _intake = intake;
        _status = status;
        _batch = batch;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>Send one grain allocation, or a change to one.</summary>
    /// <remarks>
    /// One message per allocation and per change, keyed on your `allocationId` and its `revision` (1, then 2, 3, ...).
    /// The same allocation and revision again is answered exactly as the first time and changes nothing; the same
    /// revision with different content is 409.
    ///
    /// `classification` is the route your maker and checker approved: DEBT_OFFSET, ORDINARY_SALE, UNCLASSIFIED,
    /// RECONCILIATION_HOLD or CANCELLED. Every allocation's tonnes are claimed against the batch's accepted quantity
    /// (`batch.acceptedQuantityMt`) and its warehouse receipt, under any route: tonnes already claimed can never be
    /// claimed again, by a sale or an offset, and one receipt backs one batch. An UNCLASSIFIED allocation is refused.
    ///
    /// For a DEBT_OFFSET the CRMS checks the case is the FAC's open loan, reads what the loan owes from core banking
    /// now, and reserves `valuation.netValue` against it. More than the loan can take is cut to whole kilograms and the
    /// rest is held, never credited (`heldQuantityMt`, `heldAmount`, `maximumAmount`). A price that is not approved, a
    /// due loan during core banking's nightly debit, or core banking out of reach holds it. Nothing changes what the loan
    /// owes until the CRMS's two approvers approve it and core banking posts it: watch REPAYMENT_CONFIRMED.
    ///
    /// CANCELLED gives back an allocation's tonnes while nothing has been posted for it; a posted offset is instead
    /// queued for reversal. RECONCILIATION_HOLD stops an allocation where it is; send it again with its first route to
    /// release it. The answer is also sent as REPAYMENT_RECEIVED, REPAYMENT_HELD or REPAYMENT_REJECTED.
    /// </remarks>
    [HttpPost("grain-allocations")]
    [ProducesResponseType(typeof(GrainAllocationAnswerDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Intake([FromBody] GrainAllocationIntakeRequest? body, CancellationToken ct)
    {
        if (!IsAuthorized()) return Refused("grain allocation");
        if (body is null)
            return BadRequest(new { error = "missing_body", message = "The allocation is required." });
        var result = await _intake.Handle(new IntakeGrainAllocationCommand(body), ct);
        return result.Kind switch
        {
            GrainIntakeKind.Answered => Ok(result.Answer),
            GrainIntakeKind.Invalid => BadRequest(new { error = "invalid_allocation", message = result.Errors[0], messages = result.Errors }),
            GrainIntakeKind.Conflict => Conflict(new { error = "revision_conflict", message = result.Errors[0] }),
            GrainIntakeKind.NotEnabled => NotFound(new { error = "not_enabled", message = result.Errors[0] }),
            _ => StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "try_again", message = result.Errors[0] }),
        };
    }

    /// <summary>Where one grain allocation stands.</summary>
    /// <remarks>
    /// The CRMS's latest answer for the allocation: `outcome` (ACCEPTED, HELD or REJECTED), `status`, the tonnes and
    /// amount applied and held, its posting and core banking references once raised, and `confirmed`, true only once
    /// core banking holds the repayment and the CRMS reconciled it. Ask this before sending anything again after a
    /// timeout: a posting whose outcome is unknown is read back from core banking, never sent twice. Send the FAC's id
    /// as `facId`; another FAC's allocation is 404, the same as one that does not exist.
    /// </remarks>
    [HttpGet("grain-allocations/{allocationId}")]
    [ProducesResponseType(typeof(GrainAllocationAnswerDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Status(string allocationId, [FromQuery] string? facId, CancellationToken ct)
    {
        if (!IsAuthorized()) return Refused("grain allocation status");
        return Answer(await _status.Handle(new GetPortalGrainAllocationQuery(allocationId, facId ?? ""), ct));
    }

    /// <summary>A batch's tonnes and values as the CRMS holds them.</summary>
    /// <remarks>
    /// The batch's accepted quantity and how the allocations the CRMS was sent split it: `cashMt`, `offsetMt`, `heldMt`
    /// and `unallocatedMt`, which always add up to `acceptedMt`; what core banking confirmed as offset; and every
    /// allocation with its own answer. `balanced` is false, with the `differences` listed, when the allocations and
    /// the CRMS's register disagree. Same `facId` rule as the allocation status.
    /// </remarks>
    [HttpGet("grain-batches/{batchReference}")]
    [ProducesResponseType(typeof(GrainBatchReconciliationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Batch(string batchReference, [FromQuery] string? facId, CancellationToken ct)
    {
        if (!IsAuthorized()) return Refused("grain batch");
        return Answer(await _batch.Handle(new GetPortalGrainBatchQuery(batchReference, facId ?? ""), ct));
    }

    private IActionResult Answer<T>(PortalServicingResult<T> result) =>
        result.Data is not null
            ? Ok(result.Data)
            : NotFound(new { error = result.Refusal == PortalServicingRefusal.NotEnabled ? "not_enabled" : "not_found", message = result.Message });

    private IActionResult Refused(string what)
    {
        _logger.LogWarning("RH-SHF {What}: invalid API key from {RemoteIp}", what, HttpContext.Connection.RemoteIpAddress);
        return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
    }

    private bool IsAuthorized()
    {
        if (string.IsNullOrEmpty(_settings.ApiKey))
            return true; // no key configured — local/dev only, same fallback as RhshfSubmissionController

        Request.Headers.TryGetValue("X-Api-Key", out var providedKey);
        var a = System.Text.Encoding.UTF8.GetBytes(_settings.ApiKey);
        var b = System.Text.Encoding.UTF8.GetBytes(providedKey.ToString());
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
    }
}
