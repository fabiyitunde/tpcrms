using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Booked loans' repayment schedules (CRMS-LR-004). Core banking calculates and holds every schedule; the
/// CRMS records each version core banking produces, never edits one, and changes a schedule only through
/// core banking's reschedule after two different people approved it. Previews are indicative and store nothing.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms")]
public class ScheduleVersionsController : ControllerBase
{
    private readonly PreviewFacilityScheduleHandler _preview;
    private readonly CaptureScheduleVersionHandler _capture;
    private readonly GetActiveScheduleVersionHandler _active;
    private readonly GetScheduleVersionsHandler _versions;
    private readonly GetScheduleVersionHandler _detail;
    private readonly ReplayScheduleVersionHandler _replay;
    private readonly GetScheduleAmendmentsHandler _amendments;
    private readonly RequestScheduleAmendmentHandler _request;
    private readonly ApproveScheduleAmendmentHandler _approve;
    private readonly RejectScheduleAmendmentHandler _reject;
    private readonly WithdrawScheduleAmendmentHandler _withdraw;
    private readonly RetryScheduleAmendmentHandler _retry;

    public ScheduleVersionsController(
        PreviewFacilityScheduleHandler preview, CaptureScheduleVersionHandler capture, GetActiveScheduleVersionHandler active,
        GetScheduleVersionsHandler versions, GetScheduleVersionHandler detail, ReplayScheduleVersionHandler replay,
        GetScheduleAmendmentsHandler amendments, RequestScheduleAmendmentHandler request, ApproveScheduleAmendmentHandler approve,
        RejectScheduleAmendmentHandler reject, WithdrawScheduleAmendmentHandler withdraw, RetryScheduleAmendmentHandler retry)
    {
        _preview = preview;
        _capture = capture;
        _active = active;
        _versions = versions;
        _detail = detail;
        _replay = replay;
        _amendments = amendments;
        _request = request;
        _approve = approve;
        _reject = reject;
        _withdraw = withdraw;
        _retry = retry;
    }

    /// <summary>Preview a schedule for a facility, marked Indicative / Not booked.</summary>
    /// <remarks>
    /// Asks core banking's calculator for the schedule the facility's terms would give, with any of principal,
    /// number of repayments, rate or disbursement date changed. The answer is always marked indicative, is never
    /// stored and never becomes the loan's schedule. `fromCoreBanking` is false when core banking could not
    /// calculate it and the CRMS's estimate stands in.
    /// </remarks>
    [HttpPost("facilities/{facilityId:guid}/amortisation/preview")]
    [ProducesResponseType(typeof(SchedulePreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Preview(Guid facilityId, [FromBody] SchedulePreviewRequest? body, CancellationToken ct)
    {
        var r = await _preview.Handle(new PreviewFacilityScheduleQuery(facilityId, body?.Principal, body?.NumberOfRepayments,
            body?.AnnualInterestRate, body?.ExpectedDisbursementDate), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Preview the interest a facility's schedule would charge, without posting anything.</summary>
    /// <remarks>
    /// The interest lines of the same indicative preview: per instalment and in total, from core banking's
    /// calculator. Nothing is accrued, posted or stored.
    /// </remarks>
    [HttpPost("facilities/{facilityId:guid}/amortisation/interest/preview")]
    [ProducesResponseType(typeof(SchedulePreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> InterestPreview(Guid facilityId, [FromBody] SchedulePreviewRequest? body, CancellationToken ct) =>
        Preview(facilityId, body, ct);

    /// <summary>Read core banking's schedule now and record it if it changed.</summary>
    /// <remarks>
    /// The "generate" step: reads the loan from core banking and records its schedule as a new version only when
    /// the lines differ from every version already recorded; otherwise returns the version it matches. A changed
    /// schedule with no approved amendment behind it is recorded as held, not made active. Writes nothing to core
    /// banking. Needs the ScheduleVersionsEnabled switch on for the loan.
    /// </remarks>
    [HttpPost("facilities/{facilityId:guid}/amortisation/generate")]
    [ProducesResponseType(typeof(ScheduleVersionSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Generate(Guid facilityId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _capture.Handle(new CaptureScheduleVersionCommand(facilityId, user.Id, user.Name), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>The facility's active schedule version.</summary>
    /// <remarks>The one authoritative schedule: its lines with opening and closing principal, the terms core banking built it from, and its fingerprint.</remarks>
    [HttpGet("facilities/{facilityId:guid}/amortisation/active")]
    [ProducesResponseType(typeof(ScheduleVersionDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Active(Guid facilityId, CancellationToken ct)
    {
        var r = await _active.Handle(new GetActiveScheduleVersionQuery(facilityId), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Every schedule version of the facility.</summary>
    /// <remarks>Active, superseded and held versions, oldest first. None is ever edited; a change is always a new version.</remarks>
    [HttpGet("facilities/{facilityId:guid}/amortisation/versions")]
    [ProducesResponseType(typeof(List<ScheduleVersionSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Versions(Guid facilityId, CancellationToken ct) =>
        Ok((await _versions.Handle(new GetScheduleVersionsQuery(facilityId), ct)).Data);

    /// <summary>One schedule version with its lines and terms.</summary>
    /// <remarks>Instalment lines, the terms core banking built the schedule from, the invariant results and, for a held version, why it is held.</remarks>
    [HttpGet("amortisation/schedules/{scheduleId:guid}")]
    [ProducesResponseType(typeof(ScheduleVersionDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Detail(Guid scheduleId, CancellationToken ct)
    {
        var r = await _detail.Handle(new GetScheduleVersionQuery(scheduleId), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Check a schedule version against its fingerprint and core banking's calculator.</summary>
    /// <remarks>
    /// The audit replay: recomputes the fingerprint from what is stored, and asks core banking's calculator for the
    /// schedule the recorded terms give, comparing every line. Stores nothing.
    /// </remarks>
    [HttpPost("amortisation/schedules/{scheduleId:guid}/replay")]
    [ProducesResponseType(typeof(ScheduleReplayDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Replay(Guid scheduleId, CancellationToken ct)
    {
        var r = await _replay.Handle(new ReplayScheduleVersionQuery(scheduleId), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>The facility's schedule change requests.</summary>
    /// <remarks>Every request, newest first, with each step: who asked, who decided, what core banking was sent and what came back.</remarks>
    [HttpGet("facilities/{facilityId:guid}/amortisation/recalculation-requests")]
    [ProducesResponseType(typeof(List<ScheduleAmendmentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Amendments(Guid facilityId, CancellationToken ct) =>
        Ok((await _amendments.Handle(new GetScheduleAmendmentsQuery(facilityId), ct)).Data);

    /// <summary>Ask for a schedule change (the maker step).</summary>
    /// <remarks>
    /// A reschedule, tenor change, rate change, moved due date, or adopting a held schedule. Needs the reason and the
    /// bank's approval reference. Nothing reaches core banking until a different person with a checker role approves.
    /// `kind` is Reschedule, TenorChange, RateChange, DueDateChange or AdoptCoreBankingSchedule.
    /// </remarks>
    [HttpPost("facilities/{facilityId:guid}/amortisation/recalculation-requests")]
    [ProducesResponseType(typeof(ScheduleAmendmentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RequestChange(Guid facilityId, [FromBody] ScheduleAmendmentApiRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        if (!Enum.TryParse<ScheduleAmendmentKind>(body.Kind, true, out var kind))
            return BadRequest(Err("Unknown kind of schedule change."));
        var r = await _request.Handle(new RequestScheduleAmendmentCommand(facilityId, kind,
            new ScheduleAmendmentTerms(body.RescheduleFromDate, body.GraceOnPrincipal, body.GraceOnInterest, body.ExtraTerms,
                body.NewInterestRate, body.AdjustedDueDate, body.HeldVersionId),
            body.Reason ?? "", body.ApprovalReference ?? "", user.Id, user.Name, Ip()), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Approve a schedule change and have core banking carry it out.</summary>
    /// <remarks>
    /// The checker step: a different person from the one who asked, holding a checker role; an administrator has no
    /// bypass. Core banking is then sent the reschedule, approves it, and the new schedule is read back as the next
    /// version; the old version is kept. Send the `rowVersion` you were shown so a request changed since is refused.
    /// </remarks>
    [HttpPost("amortisation/recalculation-requests/{requestId:guid}/approve")]
    [ProducesResponseType(typeof(ScheduleAmendmentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Approve(Guid requestId, [FromBody] ScheduleDecisionApiRequest? body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _approve.Handle(new ApproveScheduleAmendmentCommand(requestId, user.Id, user.Name, body?.Note, body?.RowVersion, Ip()), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Reject a schedule change.</summary>
    /// <remarks>Needs a reason. The active schedule and core banking are left exactly as they were.</remarks>
    [HttpPost("amortisation/recalculation-requests/{requestId:guid}/reject")]
    [ProducesResponseType(typeof(ScheduleAmendmentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Reject(Guid requestId, [FromBody] ScheduleDecisionApiRequest body, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _reject.Handle(new RejectScheduleAmendmentCommand(requestId, user.Id, user.Name, body.Note ?? "", body.RowVersion, Ip()), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Withdraw your own schedule change request.</summary>
    /// <remarks>Only the person who asked, and only while it waits for approval.</remarks>
    [HttpPost("amortisation/recalculation-requests/{requestId:guid}/withdraw")]
    [ProducesResponseType(typeof(ScheduleAmendmentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Withdraw(Guid requestId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _withdraw.Handle(new WithdrawScheduleAmendmentCommand(requestId, user.Id, user.Name, Ip()), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    /// <summary>Finish an approved schedule change core banking did not complete.</summary>
    /// <remarks>
    /// For a change whose core banking step failed or whose answer was lost: looks the request up in core banking first
    /// and never sends a second one when the first exists, then approves it there and reads the schedule back.
    /// </remarks>
    [HttpPost("amortisation/recalculation-requests/{requestId:guid}/retry")]
    [ProducesResponseType(typeof(ScheduleAmendmentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Retry(Guid requestId, CancellationToken ct)
    {
        if (Who() is not { } user) return Unauthorized(Err("Sign in again."));
        var r = await _retry.Handle(new RetryScheduleAmendmentCommand(requestId, user.Id, user.Name, Ip()), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);

    private string? Ip() => HttpContext?.Connection.RemoteIpAddress?.ToString();
}

/// <summary>What to change in a preview; anything left out is the facility's own term.</summary>
public record SchedulePreviewRequest(decimal? Principal, int? NumberOfRepayments, decimal? AnnualInterestRate, DateOnly? ExpectedDisbursementDate);

/// <summary>A schedule change request.</summary>
public record ScheduleAmendmentApiRequest(
    string Kind,
    DateOnly? RescheduleFromDate,
    int? GraceOnPrincipal,
    int? GraceOnInterest,
    int? ExtraTerms,
    decimal? NewInterestRate,
    DateOnly? AdjustedDueDate,
    Guid? HeldVersionId,
    string? Reason,
    string? ApprovalReference);

/// <summary>A decision on a schedule change: a note (the reason, when rejecting) and the row version you were shown.</summary>
public record ScheduleDecisionApiRequest(string? Note, int? RowVersion);
