using CRMS.API.OpenApi;
using CRMS.Application.Approvals;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CRMS.API.Controllers;

/// <summary>
/// The approval matrix the CRMS holds for money actions (CRMS-LR-012 A1), read by the Farmers Portal for
/// its own money steps so that there is one matrix, not two. Read only; the CRMS records and checks the
/// approvals itself. Same X-Api-Key as the RH-SHF credit-profile endpoints.
/// </summary>
[ApiController]
[ApiKeyAuth("The Farmers Portal's key for the RH-SHF integration.")]
[Route("v1/approval-policy")]
public class ApprovalPolicyController : ControllerBase
{
    private readonly GetPortalApprovalStagesHandler _stages;
    private readonly RhshfSettings _settings;
    private readonly ILogger<ApprovalPolicyController> _logger;

    public ApprovalPolicyController(GetPortalApprovalStagesHandler stages, IOptions<RhshfSettings> settings, ILogger<ApprovalPolicyController> logger)
    {
        _stages = stages;
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>Which CRMS approval stages a money action needs.</summary>
    /// <remarks>
    /// Send the `action` (GrainOffset, ManualCollectionMatch, UnknownPostingResolution,
    /// NoMoneyExceptionResolution, SuspenseAllocation, Refund, Reversal, Adjustment, SettlementCorrection,
    /// ExcessValueResolution or AutomaticCollection; GRAIN_OFFSET style is accepted too), the `programme`
    /// code and the `amount` in naira. The answer lists the stages in the order they must run
    /// (InternalControlMaker, InternalControlChecker, FinancialControlMaker, FinancialControlChecker), the
    /// matrix version that answered, and whether supporting evidence is required. `manualApprovalRequired`
    /// is false only for collections core banking makes itself, which are checked by reconciliation.
    /// `escalated` is true when the amount is above the bank's escalation threshold and the action's
    /// stages were raised to all four; `escalationThreshold` is null while the bank has not set one. When
    /// the approval engine is not enabled for the programme the answer is 404 with `not_enabled`; an
    /// unknown action or a missing programme is 400.
    /// </remarks>
    [HttpGet("stages")]
    [ProducesResponseType(typeof(PortalApprovalStagesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Stages([FromQuery] string? action, [FromQuery] string? programme, [FromQuery] decimal? amount,
        CancellationToken ct)
    {
        if (!IsAuthorized())
        {
            _logger.LogWarning("Approval policy read: invalid API key from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "unauthorized", message = "Invalid or missing API key." });
        }
        if (string.IsNullOrWhiteSpace(action) || amount is null)
            return BadRequest(new { error = "invalid", message = "Send action, programme and amount." });

        var result = await _stages.Handle(new GetPortalApprovalStagesQuery(action, programme ?? "", amount.Value), ct);
        return result.Refusal switch
        {
            PortalApprovalStagesRefusal.None => Ok(result.Data),
            PortalApprovalStagesRefusal.NotEnabled => NotFound(new { error = "not_enabled", message = result.Message }),
            _ => BadRequest(new { error = "invalid", message = result.Message }),
        };
    }

    private bool IsAuthorized()
    {
        if (string.IsNullOrEmpty(_settings.ApiKey))
            return true; // no key configured: local/dev only, the same fallback as the other RH-SHF endpoints

        Request.Headers.TryGetValue("X-Api-Key", out var providedKey);
        var a = System.Text.Encoding.UTF8.GetBytes(_settings.ApiKey);
        var b = System.Text.Encoding.UTF8.GetBytes(providedKey.ToString());
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
    }
}
