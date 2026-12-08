using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Corrections;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Reversals, cancellations and corrections (CRMS-LR-014). A confirmed posting is never edited or deleted: it is corrected by its own
/// authorised, compensating posting, confirmed by core banking and reconciled with its GL. Every role is read from the database at
/// the moment of the call; an administrator role gives nothing here. Approving a correction is the LR-012 approval of its request.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/corrections")]
public class CorrectionsController : ControllerBase
{
    private readonly FinancialCorrectionService _service;
    private readonly CorrectionQueries _queries;

    public CorrectionsController(FinancialCorrectionService service, CorrectionQueries queries)
    {
        _service = service;
        _queries = queries;
    }

    /// <summary>Check whether a posting can be cancelled.</summary>
    /// <remarks>
    /// Stage B of a cancellation: only something that never reached core banking can be cancelled (RC-001). A posting sent and not
    /// yet confirmed, or whose answer was lost, is not cancellable: it stays on hold until core banking's answer is established
    /// (RC-002). One already in core banking is reversed instead (RC-003). Name the posting or, before any posting exists, the approval.
    /// </remarks>
    [HttpGet("cancellation-eligibility")]
    [ProducesResponseType(typeof(CancellationEligibility), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> CancellationEligibility([FromQuery] Guid? instructionId, [FromQuery] Guid? approvalRequestId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _queries.CancellationEligibilityAsync(instructionId, approvalRequestId, user.Id, ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>Ask for a cancellation.</summary>
    /// <remarks>
    /// Stage A to C of §5: the original, the reason and the evidence, checked for eligibility, then a cancellation approval
    /// (Financial Control maker and checker by default) raised for you to have decided by others. While it is decided, the posting is
    /// held and not sent. Once approved, the posting is stopped through its own lifecycle and its reservations let go; the original and
    /// the reason are kept. The same `idempotencyKey` again gives the first request back.
    /// </remarks>
    [HttpPost("cancellations")]
    [ProducesResponseType(typeof(CorrectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RequestCancellation([FromBody] CancellationRequestBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.RequestCancellationAsync(new RequestCancellationCommand(body.InstructionId, body.ApprovalRequestId, body.ReasonCode,
            body.Reason ?? "", Files(body.Evidence), user.Id, user.Name, body.IdempotencyKey, body.SubjectExceptionId), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Check whether a repayment can be reversed, and by how much.</summary>
    /// <remarks>
    /// Stage B of §6, against core banking now: the original exists and is confirmed, is on this loan and this borrower, is held in
    /// the CRMS's record, and has no reversal pending. Answers O (the original), R (reversed and confirmed), P (pending) and
    /// A = O - R - P, the most that can still be reversed. A partial amount leaves the rest on the loan as a new core banking
    /// transaction in its place (core banking's adjust).
    /// </remarks>
    [HttpGet("reversal-eligibility")]
    [ProducesResponseType(typeof(ReversalEligibility), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ReversalEligibility([FromQuery] Guid facilityId, [FromQuery] Guid? instructionId, [FromQuery] long? cbsTransactionId,
        [FromQuery] decimal? amount, [FromQuery] string? borrowerId, [FromQuery] string? programme, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _queries.ReversalEligibilityAsync(new ReversalQuery(facilityId, instructionId, cbsTransactionId, amount, borrowerId, programme), user.Id, ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>Ask for a reversal, whole or partial.</summary>
    /// <remarks>
    /// Stage A to C of §6: the original posting (or core banking transaction), the amount, the reason and the evidence. Refused if the
    /// original is not on this loan or borrower, already reversed, or if the amount is more than is still reversible. The database lets
    /// only one live reversal of an original at a time. A Reversal approval (all four stages by default) is raised; once approved, one
    /// FT-007 posting is sent under the correction's own reference, confirmed only by reading core banking back, and reconciled with
    /// its GL. A lost answer is read back, never sent again under a new reference.
    /// </remarks>
    [HttpPost("reversals")]
    [ProducesResponseType(typeof(CorrectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RequestReversal([FromBody] ReversalRequestBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.RequestReversalAsync(new RequestReversalCommand(body.FacilityId, body.InstructionId, body.CbsTransactionId, body.Amount,
            body.ReasonCode, body.Reason ?? "", Files(body.Evidence), user.Id, user.Name, body.IdempotencyKey, body.BorrowerId, body.Programme,
            body.SubjectExceptionId), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Ask for an interest or charge correction.</summary>
    /// <remarks>
    /// §11: an incorrect or duplicate interest posting or charge is compensated by an approved adjustment (all four stages by default)
    /// posted through the posting orchestrator; the original accrual, posting or charge is never rewritten. Name the interest posting or
    /// charge (a CRMS posting reference, or core banking's transaction or charge id). Each original is compensated once.
    /// </remarks>
    [HttpPost("adjustments")]
    [ProducesResponseType(typeof(CorrectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RequestAdjustment([FromBody] AdjustmentRequestBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.RequestAdjustmentAsync(new RequestAdjustmentCorrectionCommand(body.FacilityId, body.Kind, body.OriginalReference ?? "",
            body.Amount, body.ReasonCode, body.Reason ?? "", Files(body.Evidence), user.Id, user.Name, body.IdempotencyKey, body.SubjectExceptionId), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Record a metadata correction.</summary>
    /// <remarks>
    /// RC-007: a correction that changes no money (a narrative, a reference) is recorded with the field, the old and new values and the
    /// reason, and nothing is sent to core banking. It is never shown as a reversal.
    /// </remarks>
    [HttpPost("administrative")]
    [ProducesResponseType(typeof(CorrectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RecordAdministrative([FromBody] AdministrativeCorrectionBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.RecordAdministrativeAsync(new RecordAdministrativeCorrectionCommand(body.FacilityId, body.OriginalReference ?? "",
            body.Field ?? "", body.PreviousValue, body.NewValue ?? "", body.Reason ?? "", user.Id, user.Name, body.IdempotencyKey), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>The corrections.</summary>
    /// <remarks>Newest first, filtered by status and facility. Approving or rejecting one is done in Money Approvals on its approval.</remarks>
    [HttpGet]
    [ProducesResponseType(typeof(List<CorrectionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> List([FromQuery] CorrectionStatus[]? status, [FromQuery] Guid? facilityId, [FromQuery] int take = 200,
        CancellationToken ct = default)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _queries.ListAsync(status, facilityId, take, user.Id, ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>A correction's status, with everything known about it.</summary>
    /// <remarks>
    /// The request, its approval's status, its posting's stage with core banking, its GL and reconciliation statuses, the other
    /// corrections of the same original, and the immutable audit.
    /// </remarks>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(CorrectionDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _queries.DetailAsync(id, user.Id, ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>A correction's audit trail.</summary>
    /// <remarks>Every step from the request to completion, never changed afterwards (REV-030).</remarks>
    [HttpGet("{id:guid}/audit")]
    [ProducesResponseType(typeof(List<CorrectionAuditDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Audit(Guid id, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _queries.AuditAsync(id, user.Id, ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Read the correction's posting back from core banking now.</summary>
    /// <remarks>
    /// The safe status inquiry for an unknown outcome (REV-008): core banking is read and the correction follows what it shows. Nothing
    /// is sent. An outcome still unknown after the settle time is resolved by two people on the posting (Resolve unknown posting).
    /// </remarks>
    [HttpPost("{id:guid}/read-back")]
    [ProducesResponseType(typeof(CorrectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReadBack(Guid id, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var view = await _queries.DetailAsync(id, user.Id, ct);
        if (!view.IsSuccess) return NotFound(Err(view.Error!));
        var r = await _service.ReadBackAsync(id, ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Withdraw a correction before it is carried out.</summary>
    /// <remarks>Only its requester, and only before it is approved and carried out. Its approval is cancelled with it, and its slot let go.</remarks>
    [HttpPost("{id:guid}/withdraw")]
    [ProducesResponseType(typeof(CorrectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Withdraw(Guid id, [FromBody] CorrectionReasonBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.WithdrawAsync(id, user.Id, user.Name, body.Reason ?? "", ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    private static IReadOnlyList<CorrectionEvidenceFile> Files(IReadOnlyList<EvidenceFileBody>? files) =>
        (files ?? []).Select(f => new CorrectionEvidenceFile(f.FileName ?? "evidence", f.ContentType ?? "application/octet-stream",
            TryDecode(f.ContentBase64), f.EvidenceType)).ToList();

    internal static byte[] TryDecode(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return [];
        try { return Convert.FromBase64String(base64); }
        catch (FormatException) { return []; }
    }

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>A file of evidence, its bytes in base64 (at most 20 MB).</summary>
public record EvidenceFileBody(string? FileName, string? ContentType, string? ContentBase64, string? EvidenceType = null);

/// <summary>A cancellation of a posting, or of an approval no posting has used yet.</summary>
public record CancellationRequestBody(Guid? InstructionId, Guid? ApprovalRequestId, CorrectionReasonCode ReasonCode, string? Reason,
    IReadOnlyList<EvidenceFileBody>? Evidence, string? IdempotencyKey = null, Guid? SubjectExceptionId = null);

/// <summary>A reversal: the facility, the original (a posting id or a core banking transaction id) and the amount.</summary>
public record ReversalRequestBody(Guid FacilityId, Guid? InstructionId, long? CbsTransactionId, decimal Amount, CorrectionReasonCode ReasonCode, string? Reason,
    IReadOnlyList<EvidenceFileBody>? Evidence, string? IdempotencyKey = null, string? BorrowerId = null, string? Programme = null,
    Guid? SubjectExceptionId = null);

/// <summary>An interest or charge correction: `kind` is InterestCorrection or ChargeCorrection.</summary>
public record AdjustmentRequestBody(Guid FacilityId, CorrectionKind Kind, string? OriginalReference, decimal Amount, CorrectionReasonCode ReasonCode,
    string? Reason, IReadOnlyList<EvidenceFileBody>? Evidence, string? IdempotencyKey = null, Guid? SubjectExceptionId = null);

/// <summary>A metadata correction: which field of which record, the old and new values, and why.</summary>
public record AdministrativeCorrectionBody(Guid FacilityId, string? OriginalReference, string? Field, string? PreviousValue, string? NewValue, string? Reason,
    string? IdempotencyKey = null);

/// <summary>Why.</summary>
public record CorrectionReasonBody(string? Reason);
