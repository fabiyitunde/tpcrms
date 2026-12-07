using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Posting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Money postings to core banking (CRMS-LR-013). Core banking stays the ledger and writes the GL: the CRMS sends a posting
/// only from a completed two-person approval (LR-012), once, under its own reference, and calls it done only when the loan
/// read back shows it, its GL journal matches and the CRMS's record holds it. A posting whose answer was lost is never
/// sent again under a new reference. Every role is read from the database at the moment of the call; an administrator
/// role gives nothing here.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms")]
public class PostingsController : ControllerBase
{
    private readonly SubmitPostingInstructionHandler _submit;
    private readonly ActOnPostingHandler _act;
    private readonly GetPostingQueueHandler _queue;
    private readonly GetPostingDetailHandler _detail;
    private readonly ProposePostingAccountMappingHandler _propose;
    private readonly DecidePostingAccountMappingHandler _decide;
    private readonly GetPostingAccountMappingsHandler _mappings;

    public PostingsController(SubmitPostingInstructionHandler submit, ActOnPostingHandler act, GetPostingQueueHandler queue,
        GetPostingDetailHandler detail, ProposePostingAccountMappingHandler propose, DecidePostingAccountMappingHandler decide,
        GetPostingAccountMappingsHandler mappings)
    {
        _submit = submit;
        _act = act;
        _queue = queue;
        _detail = detail;
        _propose = propose;
        _decide = decide;
        _mappings = mappings;
    }

    /// <summary>Raise a posting from a completed approval.</summary>
    /// <remarks>
    /// Stage A to C: the approval is checked by the approval gate (every stage decided, on this version, by different people,
    /// for this amount and loan), and the facility, legal borrower, currency, programme, approved account mapping and source
    /// transaction are checked. The approval is then used by this posting and by no other. Raising the same source
    /// transaction again returns the same instruction. With `sendNow` it is sent at once; otherwise the worker sends it.
    /// Nothing is raised while the type's switches are off.
    /// </remarks>
    [HttpPost("postings")]
    [ProducesResponseType(typeof(PostingInstructionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Submit([FromBody] SubmitPostingRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _submit.Handle(new SubmitPostingInstructionCommand(body.TransactionType, body.FacilityId, body.Amount, body.Currency ?? "NGN",
            body.ValueDate, body.ApprovalRequestId, body.ApprovalVersion, body.SourceTransactionId, user.Id, user.Name, PostingSourceSystem.Crms,
            body.Programme, body.BorrowerId, body.Component, body.GroupReference, null, body.ReversesCbsTransactionId, body.Narrative,
            body.CorrelationId, body.SendNow), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>The posting queue.</summary>
    /// <remarks>Newest first. Filter by `status` (Queued, Sending, Sent, Unknown, Confirmed, Rejected, Failed, Reversed) or by facility.</remarks>
    [HttpGet("postings")]
    [ProducesResponseType(typeof(List<PostingInstructionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Queue([FromQuery] PostingStatus[]? status, [FromQuery] Guid? facilityId, [FromQuery] int take = 200,
        CancellationToken ct = default)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _queue.Handle(new GetPostingQueueQuery(user.Id, status, facilityId, take), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>A posting's status, with everything known about it.</summary>
    /// <remarks>
    /// The instruction (its approval, core banking, GL and reconciliation statuses held apart, and the issue's lifecycle stage),
    /// each attempt with what was sent and answered, core banking's confirmation, the GL checks, the open and closed exceptions,
    /// and the audit trail. The repayment account is masked.
    /// </remarks>
    [HttpGet("postings/{id:guid}")]
    [ProducesResponseType(typeof(PostingInstructionDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        var r = await DetailAsync(id, ct);
        return r is null ? NotFound(Err("There is no posting with that id you can see.")) : Ok(r);
    }

    /// <summary>Core banking's confirmation of a posting.</summary>
    /// <remarks>What the loan read back showed: core banking's transaction (or charge) id, the amount, currency and dates. Empty until core banking shows it.</remarks>
    [HttpGet("postings/{id:guid}/cbs-confirmation")]
    [ProducesResponseType(typeof(List<PostingConfirmationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Confirmation(Guid id, CancellationToken ct) =>
        await DetailAsync(id, ct) is { } d ? Ok(d.Confirmations) : NotFound(Err("There is no posting with that id you can see."));

    /// <summary>The GL check of a posting.</summary>
    /// <remarks>Core banking's journal for the transaction ("L" and its id): expected and actual debits and credits, and whether it matched.</remarks>
    [HttpGet("postings/{id:guid}/gl")]
    [ProducesResponseType(typeof(List<GlReconciliationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Gl(Guid id, CancellationToken ct) =>
        await DetailAsync(id, ct) is { } d ? Ok(d.GlChecks) : NotFound(Err("There is no posting with that id you can see."));

    /// <summary>Where a posting's reconciliation stands.</summary>
    /// <remarks>The four statuses side by side and the lifecycle stage. Reconciled only when core banking and its GL both confirmed it and the CRMS's record holds it.</remarks>
    [HttpGet("postings/{id:guid}/reconciliation")]
    [ProducesResponseType(typeof(PostingReconciliationViewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reconciliation(Guid id, CancellationToken ct)
    {
        if (await DetailAsync(id, ct) is not { } d) return NotFound(Err("There is no posting with that id you can see."));
        var i = d.Instruction;
        return Ok(new PostingReconciliationViewDto(i.Id, i.Reference, i.Stage, i.ApprovalStatus, i.Status, i.GlStatus, i.ReconciliationStatus,
            i.CbsReference, i.GlReference, i.ReconciledAt, d.Exceptions.Where(x => x.Status == "Open").ToList()));
    }

    /// <summary>A posting's exceptions.</summary>
    /// <remarks>Every difference raised against the posting or its core banking transaction, with its owner. Each is closed by two people in Servicing Reconciliation, never evened out by a posting.</remarks>
    [HttpGet("postings/{id:guid}/exceptions")]
    [ProducesResponseType(typeof(List<PostingExceptionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Exceptions(Guid id, CancellationToken ct) =>
        await DetailAsync(id, ct) is { } d ? Ok(d.Exceptions) : NotFound(Err("There is no posting with that id you can see."));

    /// <summary>A posting's audit trail.</summary>
    /// <remarks>Every step, in order, with who or what took it and when. Never edited.</remarks>
    [HttpGet("postings/{id:guid}/audit")]
    [ProducesResponseType(typeof(List<PostingAuditDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Audit(Guid id, CancellationToken ct) =>
        await DetailAsync(id, ct) is { } d ? Ok(d.Audit) : NotFound(Err("There is no posting with that id you can see."));

    /// <summary>Send a queued posting now.</summary>
    /// <remarks>The approval and readiness are checked again against the loan read back now, then it is sent once. Refused while another posting on the loan is in flight.</remarks>
    [HttpPost("postings/{id:guid}/send")]
    [ProducesResponseType(typeof(PostingInstructionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Send(Guid id, CancellationToken ct) => ActAsync(id, PostingAction.Send, null, ct);

    /// <summary>Read the posting back from core banking now.</summary>
    /// <remarks>Resolves a sent or unknown posting from what core banking holds, or re-runs the GL and reconciliation check of a confirmed one. Never sends.</remarks>
    [HttpPost("postings/{id:guid}/read-back")]
    [ProducesResponseType(typeof(PostingInstructionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> ReadBack(Guid id, CancellationToken ct) => ActAsync(id, PostingAction.ReadBack, null, ct);

    /// <summary>Retry a rejected or not-posted posting under the same reference.</summary>
    /// <remarks>A controlled retry: queued again with the same externalId, so a send that did land is refused by core banking and found by the read-back instead of posted twice. Financial Control checker or GM Finance.</remarks>
    [HttpPost("postings/{id:guid}/retry")]
    [ProducesResponseType(typeof(PostingInstructionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Retry(Guid id, [FromBody] PostingReasonRequest body, CancellationToken ct) => ActAsync(id, PostingAction.Retry, body, ct);

    /// <summary>Resolve an unknown posting as never posted.</summary>
    /// <remarks>
    /// Needs an approved "resolving an unknown posting" request (two people) for the posting's loan and amount, whose subject is
    /// the posting's exception. The loan is read back once more first: if core banking holds the posting after all, it is
    /// confirmed instead.
    /// </remarks>
    [HttpPost("postings/{id:guid}/resolve-unknown")]
    [ProducesResponseType(typeof(PostingInstructionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResolveUnknown(Guid id, [FromBody] ResolveUnknownPostingRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _act.Handle(new ActOnPostingCommand(id, PostingAction.ResolveUnknownAsNotPosted, user.Id, user.Name, null,
            body.ApprovalRequestId, body.ApprovalVersion), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Request the reversal of a confirmed posting.</summary>
    /// <remarks>
    /// Raises an FT-007 reversal of the posting from an approved reversal request (approved in Money Approvals by the stages the
    /// matrix names). Core banking undoes the transaction once: the CRMS refuses a transaction already reversed or on another
    /// loan, and a second reversal of the same transaction. The original stays in the history, marked reversed.
    /// Needs Financial reversals switched on.
    /// </remarks>
    [HttpPost("postings/{id:guid}/reversal")]
    [ProducesResponseType(typeof(PostingInstructionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Reversal(Guid id, [FromBody] PostingReversalRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        if (await DetailAsync(id, ct) is not { } d) return NotFound(Err("There is no posting with that id you can see."));
        var i = d.Instruction;
        var r = await _submit.Handle(new SubmitPostingInstructionCommand(FinancialTransactionType.RepaymentReversal, i.FacilityId, i.Amount, i.Currency,
            body.ValueDate ?? i.ValueDate, body.ApprovalRequestId, body.ApprovalVersion, body.SourceTransactionId, user.Id, user.Name,
            ReversesInstructionId: i.Id, Narrative: body.Reason, SendNow: body.SendNow), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>The account mappings.</summary>
    /// <remarks>Every version of every transaction type's mapping: core banking payment type or charge, the GL accounts the check expects, and who proposed and approved it.</remarks>
    [HttpGet("posting-mappings")]
    [ProducesResponseType(typeof(List<PostingAccountMappingDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Mappings(CancellationToken ct) => Ok((await _mappings.Handle(new GetPostingAccountMappingsQuery(), ct)).Data);

    /// <summary>Propose an account mapping version.</summary>
    /// <remarks>Financial Control maker or GM Finance. It takes effect only when a different person approves it.</remarks>
    [HttpPost("posting-mappings")]
    [ProducesResponseType(typeof(PostingAccountMappingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ProposeMapping([FromBody] PostingMappingRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _propose.Handle(new ProposePostingAccountMappingCommand(body.TransactionType, body.Programme, body.Currency ?? "NGN",
            body.CbsPaymentTypeId, body.CbsChargeId, body.DebitGlAccountId, body.CreditGlAccountIds, body.Description ?? string.Empty, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Approve an account mapping version.</summary>
    /// <remarks>Financial Control checker or GM Finance, never the person who proposed it. The version in force for the same type and programme is superseded.</remarks>
    [HttpPost("posting-mappings/{id:guid}/approve")]
    [ProducesResponseType(typeof(PostingAccountMappingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> ApproveMapping(Guid id, [FromBody] PostingMappingDecisionRequest? body, CancellationToken ct) =>
        DecideMappingAsync(id, true, body, ct);

    /// <summary>Reject an account mapping version.</summary>
    /// <remarks>With the reason. The proposer may withdraw their own.</remarks>
    [HttpPost("posting-mappings/{id:guid}/reject")]
    [ProducesResponseType(typeof(PostingAccountMappingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> RejectMapping(Guid id, [FromBody] PostingMappingDecisionRequest? body, CancellationToken ct) =>
        DecideMappingAsync(id, false, body, ct);

    private async Task<IActionResult> DecideMappingAsync(Guid id, bool approve, PostingMappingDecisionRequest? body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _decide.Handle(new DecidePostingAccountMappingCommand(id, approve, user.Id, user.Name, body?.Note, body?.RowVersion), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    private async Task<IActionResult> ActAsync(Guid id, PostingAction action, PostingReasonRequest? body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _act.Handle(new ActOnPostingCommand(id, action, user.Id, user.Name, body?.Reason), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    private async Task<PostingInstructionDetailDto?> DetailAsync(Guid id, CancellationToken ct)
    {
        if (Who() is not { } user) return null;
        var r = await _detail.Handle(new GetPostingDetailQuery(id, user.Id), ct);
        return r.IsSuccess ? r.Data : null;
    }

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>A posting raised from a completed approval. `sourceTransactionId` must be the one the approval names.</summary>
public record SubmitPostingRequest(
    FinancialTransactionType TransactionType,
    Guid FacilityId,
    decimal Amount,
    string? Currency,
    DateOnly ValueDate,
    Guid ApprovalRequestId,
    int ApprovalVersion,
    string SourceTransactionId,
    string? Programme = null,
    string? BorrowerId = null,
    PostingComponent? Component = null,
    string? GroupReference = null,
    long? ReversesCbsTransactionId = null,
    string? Narrative = null,
    string? CorrelationId = null,
    bool SendNow = false);

/// <summary>Why a posting is retried.</summary>
public record PostingReasonRequest(string? Reason);

/// <summary>The approved request that resolves an unknown posting, and its version.</summary>
public record ResolveUnknownPostingRequest(Guid ApprovalRequestId, int ApprovalVersion);

/// <summary>A reversal of a confirmed posting, from an approved reversal request.</summary>
public record PostingReversalRequest(Guid ApprovalRequestId, int ApprovalVersion, string SourceTransactionId, string? Reason, DateOnly? ValueDate,
    bool SendNow = false);

/// <summary>An account mapping version. Credit GL accounts are core banking's GL account ids.</summary>
public record PostingMappingRequest(FinancialTransactionType TransactionType, string? Programme, string? Currency, long? CbsPaymentTypeId,
    long? CbsChargeId, long? DebitGlAccountId, IReadOnlyList<long>? CreditGlAccountIds, string? Description);

/// <summary>A decision on an account mapping: a note (the reason, when rejecting) and the row version you were shown.</summary>
public record PostingMappingDecisionRequest(string? Note, int? RowVersion);

/// <summary>A posting's statuses side by side.</summary>
public record PostingReconciliationViewDto(Guid InstructionId, string Reference, string Stage, string ApprovalStatus, string PostingStatus,
    string GlStatus, string ReconciliationStatus, string? CbsReference, string? GlReference, DateTime? ReconciledAt,
    IReadOnlyList<PostingExceptionDto> OpenExceptions);
