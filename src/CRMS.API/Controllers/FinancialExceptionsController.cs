using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// The one exception register (CRMS-LR-014 §12, §13). Every role is read from the database at the moment of the call; an administrator
/// role gives nothing here. Nothing here writes a balance or posts to core banking.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/financial-exceptions")]
public class FinancialExceptionsController : ControllerBase
{
    private readonly FinancialExceptionService _service;
    private readonly FinancialCorrectionService _corrections;

    public FinancialExceptionsController(FinancialExceptionService service, FinancialCorrectionService corrections)
    {
        _service = service;
        _corrections = corrections;
    }

    /// <summary>The exception register.</summary>
    /// <remarks>
    /// Filtered by status, stage, category, severity, facility, assignee or text; most severe and oldest first. Each row carries its
    /// age in hours and its SLA by severity (a servicing policy), and whether it is past it.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(List<FinancialExceptionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> List([FromQuery] ServicingExceptionStatus[]? status, [FromQuery] FinancialExceptionStage[]? stage,
        [FromQuery] FinancialExceptionCategory? category, [FromQuery] ServicingExceptionSeverity[]? severity, [FromQuery] Guid? facilityId,
        [FromQuery] Guid? assignedTo, [FromQuery] string? search, [FromQuery] bool overdueOnly = false, [FromQuery] int take = 200, CancellationToken ct = default)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.ListAsync(new FinancialExceptionFilter(status, stage, null, severity, facilityId, assignedTo, search, take), category,
            overdueOnly, user.Id, ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>One exception, with its history and evidence.</summary>
    /// <remarks>Its fields, every step in its life (never changed), the evidence kept with it, the correction that settles it with where its posting stands (the reconciliation status), and an earlier exception it repeats.</remarks>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(FinancialExceptionDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.DetailAsync(id, user.Id, ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Raise an exception by hand.</summary>
    /// <remarks>
    /// For a difference no automatic check finds: a suspected duplicate (name both transactions; it is investigated, never reversed
    /// on the likeness alone, RC-005), or another category such as a historical data conflict. The same finding raised again is the same
    /// exception, counted again; one raised again after an earlier one was resolved is a new one linked to it.
    /// </remarks>
    [HttpPost]
    [ProducesResponseType(typeof(RaisedExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Raise([FromBody] RaiseExceptionBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.RaiseAsync(new RaiseFinancialExceptionCommand(body.FacilityId, body.Category, body.Severity, body.SourceTransactionId ?? "",
            body.OtherTransactionId, body.FinancialExposure, body.Detail ?? "", user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Assign an exception to someone.</summary>
    /// <remarks>By a Financial or Internal Control checker, GM Finance or a risk manager.</remarks>
    [HttpPost("{id:guid}/assign")]
    [ProducesResponseType(typeof(FinancialExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Assign(Guid id, [FromBody] AssignExceptionBody body, CancellationToken ct) =>
        Act(user => _service.AssignAsync(id, body.AssigneeUserId, body.AssigneeName ?? "", user.Id, user.Name, ct));

    /// <summary>Start investigating an exception.</summary>
    /// <remarks>By the person it is assigned to.</remarks>
    [HttpPost("{id:guid}/investigate")]
    [ProducesResponseType(typeof(FinancialExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Investigate(Guid id, [FromBody] ExceptionNoteBody body, CancellationToken ct) =>
        Act(user => _service.StartInvestigationAsync(id, body.Note, user.Id, user.Name, ct));

    /// <summary>Hold an exception for an outside confirmation.</summary>
    /// <remarks>By the person it is assigned to, naming who the confirmation is awaited from (the bank, core banking's team, the portal).</remarks>
    [HttpPost("{id:guid}/await-external")]
    [ProducesResponseType(typeof(FinancialExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> AwaitExternal(Guid id, [FromBody] ExceptionNoteBody body, CancellationToken ct) =>
        Act(user => _service.AwaitExternalAsync(id, body.Note ?? "", user.Id, user.Name, ct));

    /// <summary>Keep evidence with an exception.</summary>
    /// <remarks>The file is fingerprinted (SHA-256) as received, stored, and never removed; the same file twice is refused.</remarks>
    [HttpPost("{id:guid}/evidence")]
    [ProducesResponseType(typeof(FinancialExceptionEvidenceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AddEvidence(Guid id, [FromBody] ExceptionEvidenceBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _service.AddEvidenceAsync(id, new ExceptionEvidenceFile(body.FileName ?? "evidence", body.ContentType ?? "application/octet-stream",
            CorrectionsController.TryDecode(body.ContentBase64), body.EvidenceType, body.Note), user.Id, user.Name, ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Ask for the correction that settles an exception.</summary>
    /// <remarks>
    /// Raises a reversal of the posting at fault through the correction workflow, naming this exception as what it settles, so the
    /// exception never holds its own cure. The reversal then needs its own approval (all four stages by default).
    /// </remarks>
    [HttpPost("{id:guid}/request-correction")]
    [ProducesResponseType(typeof(CorrectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RequestCorrection(Guid id, [FromBody] ReversalRequestBody body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var files = (body.Evidence ?? []).Select(f => new CorrectionEvidenceFile(f.FileName ?? "evidence", f.ContentType ?? "application/octet-stream",
            CorrectionsController.TryDecode(f.ContentBase64), f.EvidenceType)).ToList();
        var r = await _corrections.RequestReversalAsync(new RequestReversalCommand(body.FacilityId, body.InstructionId, body.CbsTransactionId, body.Amount,
            body.ReasonCode, body.Reason ?? "", files, user.Id, user.Name, body.IdempotencyKey, body.BorrowerId, body.Programme, id, "Exception"), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Propose a resolution.</summary>
    /// <remarks>The first person records what was found and done, on authoritative evidence (RC-006). It stays open until a second person confirms.</remarks>
    [HttpPost("{id:guid}/propose-resolution")]
    [ProducesResponseType(typeof(FinancialExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Propose(Guid id, [FromBody] ExceptionNoteBody body, CancellationToken ct) =>
        Act(user => _service.ProposeResolutionAsync(id, body.Note ?? "", user.Id, user.Name, ct));

    /// <summary>Confirm a proposed resolution.</summary>
    /// <remarks>By someone other than the proposer, whatever roles either holds. With money at stake, evidence must be kept with it first.</remarks>
    [HttpPost("{id:guid}/confirm-resolution")]
    [ProducesResponseType(typeof(FinancialExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Confirm(Guid id, [FromBody] ExceptionNoteBody body, CancellationToken ct) =>
        Act(user => _service.ConfirmResolutionAsync(id, body.Note, user.Id, user.Name, ct));

    /// <summary>Turn down a proposed resolution.</summary>
    /// <remarks>By someone other than the proposer, with the reason. The exception stays open.</remarks>
    [HttpPost("{id:guid}/reject-resolution")]
    [ProducesResponseType(typeof(FinancialExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Reject(Guid id, [FromBody] ExceptionNoteBody body, CancellationToken ct) =>
        Act(user => _service.RejectResolutionAsync(id, body.Note ?? "", user.Id, user.Name, ct));

    /// <summary>Close a resolved exception.</summary>
    /// <remarks>
    /// Only once its resolution is confirmed (or a read cleared it), naming the evidence kept with it that the closure rests on (REV-022).
    /// A material exception is never closed by the person who proposed its resolution. Never by setting a status.
    /// </remarks>
    [HttpPost("{id:guid}/close")]
    [ProducesResponseType(typeof(FinancialExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Close(Guid id, [FromBody] CloseExceptionBody body, CancellationToken ct) =>
        Act(user => _service.CloseAsync(id, body.EvidenceId, body.Note ?? "", user.Id, user.Name, ct));

    /// <summary>Reopen an exception.</summary>
    /// <remarks>A resolved, cleared or closed exception is opened again with the reason; its history stays.</remarks>
    [HttpPost("{id:guid}/reopen")]
    [ProducesResponseType(typeof(FinancialExceptionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Reopen(Guid id, [FromBody] ExceptionNoteBody body, CancellationToken ct) =>
        Act(user => _service.ReopenAsync(id, body.Note ?? "", user.Id, user.Name, ct));

    private async Task<IActionResult> Act(Func<(Guid Id, string Name), Task<Application.Common.ApplicationResult<FinancialExceptionDto>>> action)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await action(user);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>An exception raised by hand. For a suspected duplicate, `otherTransactionId` names the second transaction.</summary>
public record RaiseExceptionBody(Guid FacilityId, FinancialExceptionCategory Category, ServicingExceptionSeverity Severity, string? SourceTransactionId,
    string? OtherTransactionId, decimal? FinancialExposure, string? Detail);

/// <summary>Who it is assigned to.</summary>
public record AssignExceptionBody(Guid AssigneeUserId, string? AssigneeName);

/// <summary>A note, or the reason.</summary>
public record ExceptionNoteBody(string? Note);

/// <summary>A file kept with an exception, its bytes in base64 (at most 20 MB).</summary>
public record ExceptionEvidenceBody(string? FileName, string? ContentType, string? ContentBase64, string? EvidenceType = null, string? Note = null);

/// <summary>The evidence kept with the exception that the closure rests on, and the closing note.</summary>
public record CloseExceptionBody(Guid EvidenceId, string? Note);
