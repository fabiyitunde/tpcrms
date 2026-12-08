using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Portfolio exposure, arrears and recovery reporting (CRMS-LR-017). Every figure is read from a portfolio snapshot built from core
/// banking's balances as the CRMS last read them and the CRMS's mirror of core banking's transactions; each answer names its snapshot,
/// as-of date, when the figures were read and whether they reconciled. Reads are limited to the caller's programmes (roles read from the
/// database at the moment of the call, programme grants for programme-scoped roles) and identifiers are masked unless the role needs
/// them. Nothing here moves money or changes a loan. Every call is refused while "Portfolio financial reporting" is off.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/portfolio")]
public class PortfolioController : ControllerBase
{
    private readonly PortfolioQueryService _queries;
    private readonly PortfolioSnapshotService _snapshots;
    private readonly RecoveryCaseService _cases;
    private readonly PortfolioExportService _exports;
    private readonly PortfolioAccessService _access;
    private readonly PortfolioFeedService _feed;

    public PortfolioController(PortfolioQueryService queries, PortfolioSnapshotService snapshots, RecoveryCaseService cases, PortfolioExportService exports,
        PortfolioAccessService access, PortfolioFeedService feed)
    {
        _queries = queries;
        _snapshots = snapshots;
        _cases = cases;
        _exports = exports;
        _access = access;
        _feed = feed;
    }

    /// <summary>What you may see and do in portfolio reporting.</summary>
    /// <remarks>Whether reporting is switched on, whether you see every programme or only those granted to you, and whether you may export,
    /// see identifiers in full, take snapshots, restate, and manage or work recovery cases.</remarks>
    [HttpGet("access")]
    [ProducesResponseType(typeof(PortfolioScopeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Access(CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Ok(await _access.DescribeAsync(u.Id, ct));
    }

    /// <summary>Executive overview (module A).</summary>
    /// <remarks>
    /// Facilities, borrowers, approved limits, drawn and outstanding principal, total obligations, arrears, PAR at each threshold and confirmed
    /// recoveries, one row per currency (two currencies are never added), with the snapshot's reconciliation checks and freshness warnings.
    /// Filter by `programme`, `productCode`, `state`, `lga`, `region`, `branchId`, `season`, `currency`, `arrearsBucket`, `borrowerType`,
    /// `borrower`, `facilityStatus`, `exposureStatus`, `reconciliation` (Clean, Mismatch, Stale, Unavailable), `track`, `commodity`; `asOf` picks
    /// an earlier snapshot. A programme outside your grants is refused (403).
    /// </remarks>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(PortfolioSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Summary([FromQuery] PortfolioFilterInput filter, CancellationToken ct) =>
        Read(u => _queries.GetSummaryAsync(u.Id, u.Name, filter, ct));

    /// <summary>Programme exposure (module B).</summary>
    /// <remarks>The exposure figures grouped by programme (RH-SHF, NAMP, corporate, CPF, NAPEIFP and others), each split by currency. Same filters as the summary.</remarks>
    [HttpGet("programmes")]
    [ProducesResponseType(typeof(PortfolioBreakdownDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Programmes([FromQuery] PortfolioFilterInput filter, CancellationToken ct) =>
        Read(u => _queries.GetBreakdownAsync(u.Id, u.Name, "programme", filter, ct));

    /// <summary>Exposure grouped by any dimension (module C geography and more).</summary>
    /// <remarks>`dimension` is programme, product, state, region, lga, branch, season, commodity, borrowertype, track, status or currency. State is
    /// the FAC's registered state unless the bank's setting says the portal's. Same filters as the summary.</remarks>
    [HttpGet("breakdown/{dimension}")]
    [ProducesResponseType(typeof(PortfolioBreakdownDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Breakdown(string dimension, [FromQuery] PortfolioFilterInput filter, CancellationToken ct) =>
        Read(u => _queries.GetBreakdownAsync(u.Id, u.Name, dimension, filter, ct));

    /// <summary>Arrears ageing (module D) and loans approaching their due date.</summary>
    /// <remarks>Facilities, outstanding principal, overdue and obligation in each days-past-due band (the bank's ArrearsBuckets setting), PAR per currency,
    /// and the loans with an instalment due within `approachingDays` (default 30). Days past due come from core banking's schedule with the bank's grace
    /// and due-date settings.</remarks>
    [HttpGet("ageing")]
    [ProducesResponseType(typeof(PortfolioAgeingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Ageing([FromQuery] PortfolioFilterInput filter, [FromQuery] int approachingDays = 30, CancellationToken ct = default) =>
        Read(u => _queries.GetAgeingAsync(u.Id, u.Name, filter, approachingDays, ct));

    /// <summary>Portfolio at risk.</summary>
    /// <remarks>PARn = the whole outstanding principal of facilities more than n days past due ÷ the eligible portfolio's outstanding principal × 100, per
    /// currency, at each of the bank's thresholds (default 1, 30, 60, 90).</remarks>
    [HttpGet("par")]
    [ProducesResponseType(typeof(List<PortfolioParByCurrencyDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Par([FromQuery] PortfolioFilterInput filter, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await _queries.GetAgeingAsync(u.Id, u.Name, filter, 30, ct);
        return r.IsSuccess ? Ok(r.Data!.Par) : Refused(r.Error!);
    }

    /// <summary>Recovery performance (module E).</summary>
    /// <remarks>Confirmed cash, debit and grain recoveries in the snapshot's month with mixed components shown inside them, reversals, write-offs apart,
    /// pending and unapplied amounts, collection efficiency, recovery rate (with its basis), cure rate, roll rates and the monthly trend. `dimension`
    /// groups them: programme, facility, borrower, season, state, commodity, channel, officer, period, product or branch.</remarks>
    [HttpGet("recovery")]
    [ProducesResponseType(typeof(PortfolioRecoveryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Recovery([FromQuery] PortfolioFilterInput filter, [FromQuery] string? dimension, CancellationToken ct) =>
        Read(u => _queries.GetRecoveryAsync(u.Id, u.Name, dimension, filter, ct));

    /// <summary>Borrower and facility concentration (module F).</summary>
    /// <remarks>The `top` largest borrowers (grouped by legal borrower id only, never by name) and facilities by outstanding principal, with their
    /// share of the portfolio in their currency, and the top 10 and top 20 shares.</remarks>
    [HttpGet("concentration")]
    [ProducesResponseType(typeof(PortfolioConcentrationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Concentration([FromQuery] PortfolioFilterInput filter, [FromQuery] int top = 20, CancellationToken ct = default) =>
        Read(u => _queries.GetConcentrationAsync(u.Id, u.Name, filter, top, ct));

    /// <summary>Facility risk details, one page at a time.</summary>
    /// <remarks>Each facility's exposure, arrears and attribution in the snapshot. `page` from 1, `pageSize` at most 500, `sort` outstanding (default),
    /// dpd, overdue or reference, `minDaysPastDue` to keep only loans that late.</remarks>
    [HttpGet("facilities")]
    [ProducesResponseType(typeof(PortfolioFacilityPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Facilities([FromQuery] PortfolioFilterInput filter, [FromQuery] int page = 1, [FromQuery] int pageSize = 50,
        [FromQuery] string? sort = null, [FromQuery] int? minDaysPastDue = null, CancellationToken ct = default) =>
        Read(u => _queries.GetFacilitiesAsync(u.Id, u.Name, filter, page, pageSize, sort, minDaysPastDue, ct));

    /// <summary>One facility's risk, history, recoveries and open case.</summary>
    /// <remarks>Refused for a facility outside your programmes, and for a recovery officer when its case is not assigned to them.</remarks>
    [HttpGet("facilities/{facilityId:guid}")]
    [ProducesResponseType(typeof(PortfolioFacilityDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Facility(Guid facilityId, [FromQuery] DateOnly? asOf, CancellationToken ct) =>
        Read(u => _queries.GetFacilityAsync(u.Id, u.Name, facilityId, asOf, ct));

    /// <summary>Reconciliation exceptions (module H).</summary>
    /// <remarks>Unmatched payments, stale balances, posting mismatches and unresolved differences, read live from the CRMS's one exception register for
    /// your programmes, with the current snapshot's own checks against the repayment module and the postings.</remarks>
    [HttpGet("exceptions")]
    [ProducesResponseType(typeof(PortfolioExceptionsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Exceptions([FromQuery] PortfolioFilterInput filter, CancellationToken ct) =>
        Read(u => _queries.GetExceptionsAsync(u.Id, u.Name, filter, ct));

    /// <summary>Monthly and seasonal trends (module I).</summary>
    /// <remarks>Each month's last snapshot over the past `months` (default 12): facilities, drawn, outstanding, overdue, PAR30, PAR90 and net recovered,
    /// per currency; and the current snapshot by farming season.</remarks>
    [HttpGet("trends")]
    [ProducesResponseType(typeof(PortfolioTrendsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Trends([FromQuery] PortfolioFilterInput filter, [FromQuery] int months = 12, CancellationToken ct = default) =>
        Read(u => _queries.GetTrendsAsync(u.Id, u.Name, filter, months, ct));

    /// <summary>Recovery cases (module G).</summary>
    /// <remarks>Assigned officer, next action, ageing, status and escalation. A recovery officer sees only the cases assigned to them.</remarks>
    [HttpGet("cases")]
    [ProducesResponseType(typeof(List<RecoveryCaseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Cases([FromQuery] bool openOnly = true, CancellationToken ct = default) =>
        Read(u => _cases.GetCasesAsync(u.Id, u.Name, openOnly, ct));

    /// <summary>One recovery case with its history.</summary>
    /// <remarks>Every step on the case, oldest first. A case outside your scope answers as not found.</remarks>
    [HttpGet("cases/{caseId:guid}")]
    [ProducesResponseType(typeof(RecoveryCaseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Case(Guid caseId, CancellationToken ct) => Read(u => _cases.GetCaseAsync(u.Id, u.Name, caseId, ct));

    /// <summary>Open a recovery case on a facility.</summary>
    /// <remarks>Risk managers and programme managers only. A facility has at most one open case. Moves no money.</remarks>
    [HttpPost("cases")]
    [ProducesResponseType(typeof(RecoveryCaseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> OpenCase([FromBody] OpenRecoveryCaseRequest body, CancellationToken ct) =>
        Read(u => _cases.OpenAsync(body.FacilityId, body.Priority, body.NextActionDate, body.NextAction, u.Id, u.Name, ct));

    /// <summary>Assign a recovery case to an officer.</summary>
    /// <remarks>Risk managers and programme managers only; the officer must hold a recovery role and the case's programme.</remarks>
    [HttpPost("cases/{caseId:guid}/assign")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Assign(Guid caseId, [FromBody] AssignRecoveryCaseRequest body, CancellationToken ct) =>
        Act(u => _cases.AssignAsync(caseId, body.OfficerUserId, u.Id, u.Name, ct));

    /// <summary>Record what was done on a recovery case and what comes next.</summary>
    /// <remarks>The assigned officer, a risk manager or a programme manager.</remarks>
    [HttpPost("cases/{caseId:guid}/actions")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> LogAction(Guid caseId, [FromBody] RecoveryCaseActionRequest body, CancellationToken ct) =>
        Act(u => _cases.LogActionAsync(caseId, body.Note, body.NextActionDate, body.NextAction, u.Id, u.Name, ct));

    /// <summary>Escalate a recovery case.</summary>
    /// <remarks>Raises its priority to at least High and records the reason.</remarks>
    [HttpPost("cases/{caseId:guid}/escalate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Escalate(Guid caseId, [FromBody] EscalateRecoveryCaseRequest body, CancellationToken ct) =>
        Act(u => _cases.EscalateAsync(caseId, body.Reason, u.Id, u.Name, ct));

    /// <summary>Close a recovery case.</summary>
    /// <remarks>Risk managers and programme managers only, with the reference that ends it (settlement, restructure, write-off approval).</remarks>
    [HttpPost("cases/{caseId:guid}/close")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Close(Guid caseId, [FromBody] CloseRecoveryCaseRequest body, CancellationToken ct) =>
        Act(u => _cases.CloseAsync(caseId, body.ClosureReference, body.Note ?? "", u.Id, u.Name, ct));

    /// <summary>The portfolio snapshots taken.</summary>
    /// <remarks>Newest first: each with its as-of date, restatement version, status, reconciliation, extraction time, source watermark, projection
    /// set and policy versions, content hash and counts.</remarks>
    [HttpGet("snapshots")]
    [ProducesResponseType(typeof(List<PortfolioSnapshotDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Snapshots([FromQuery] int take = 60, CancellationToken ct = default) =>
        Read(u => _snapshots.GetSnapshotsAsync(u.Id, take, ct));

    /// <summary>Take a snapshot now.</summary>
    /// <remarks>For `asOf` (today when omitted). A date already reported is refused: it changes only by restatement. Risk managers, GM Finance, FC
    /// officers and system administrators.</remarks>
    [HttpPost("snapshots")]
    [ProducesResponseType(typeof(PortfolioSnapshotDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> TakeSnapshot([FromBody] TakePortfolioSnapshotRequest body, CancellationToken ct) =>
        Read(u => _snapshots.BuildAsync(body.AsOf, PortfolioSnapshotTrigger.Manual, u.Id, u.Name, ct));

    /// <summary>Restate a reported date.</summary>
    /// <remarks>Takes the date again as the next version and marks the one it replaces as superseded; that one keeps every row. A risk manager, GM
    /// Finance or an FC checker, with a reason.</remarks>
    [HttpPost("snapshots/{asOf}/restatement")]
    [ProducesResponseType(typeof(PortfolioSnapshotDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Restate(DateOnly asOf, [FromBody] RestatePortfolioRequest body, CancellationToken ct) =>
        Read(u => _snapshots.RestateAsync(asOf, body.Reason, u.Id, u.Name, ct));

    /// <summary>Check that a snapshot replays to the same figures.</summary>
    /// <remarks>Builds the snapshot again from what it recorded (facility facts, projection versions, policy, mirror rows read by its extraction time)
    /// and compares; the stored snapshot is never changed.</remarks>
    [HttpPost("snapshots/{snapshotId:guid}/replay")]
    [ProducesResponseType(typeof(PortfolioReplayDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Replay(Guid snapshotId, CancellationToken ct) => Read(u => _snapshots.ReplayAsync(snapshotId, u.Id, u.Name, ct));

    /// <summary>Ask for a portfolio, arrears or recovery report export.</summary>
    /// <remarks>`kind` Portfolio, Arrears or Recovery; `format` Csv or Excel; the same filters as the summary. Made in the background from the current
    /// snapshot (or `asOf`), limited to your programmes and masked unless your role sees identifiers. Refused to roles not allowed to export.</remarks>
    [HttpPost("exports")]
    [ProducesResponseType(typeof(PortfolioExportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> RequestExport([FromBody] PortfolioExportRequest body, CancellationToken ct) =>
        Read(u => _exports.RequestAsync(body.Kind, body.Format, body.Filter ?? PortfolioFilterInput.None, u.Id, u.Name, ct));

    /// <summary>Your exports.</summary>
    /// <remarks>The last 50 you asked for, with their status, row count and SHA-256.</remarks>
    [HttpGet("exports")]
    [ProducesResponseType(typeof(List<PortfolioExportDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> MyExports(CancellationToken ct) => Read(u => _exports.GetMyExportsAsync(u.Id, ct));

    /// <summary>Download one of your exports.</summary>
    /// <remarks>Only the person who asked for it, while they may still export. Each download is audited with the file's SHA-256.</remarks>
    [HttpGet("exports/{exportId:guid}/file")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Download(Guid exportId, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await _exports.DownloadAsync(exportId, u.Id, u.Name, ct);
        return r.IsSuccess ? File(r.Data!.Content, r.Data.ContentType, r.Data.FileName) : Refused(r.Error!);
    }

    /// <summary>The portfolio reporting audit.</summary>
    /// <remarks>Who viewed or exported which report, from which snapshot and with which filters, what was refused, and every snapshot, case and grant
    /// change. Whole-portfolio roles and access managers only.</remarks>
    [HttpGet("audit")]
    [ProducesResponseType(typeof(List<PortfolioAuditDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Audit([FromQuery] string? report, [FromQuery] int take = 200, CancellationToken ct = default) =>
        Read(u => _access.GetAuditAsync(u.Id, report, take, ct));

    /// <summary>The attributes the Farmers Portal sent for facilities.</summary>
    /// <remarks>Newest first, each with its outcome (Applied, OutOfOrder, UnknownFacility). Filter by `facilityId`.</remarks>
    [HttpGet("attributes")]
    [ProducesResponseType(typeof(List<PortfolioAttributeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Attributes([FromQuery] Guid? facilityId, CancellationToken ct) => Read(u => _feed.GetAsync(u.Id, facilityId, ct));

    private async Task<IActionResult> Read<T>(Func<(Guid Id, string Name), Task<CRMS.Application.Common.ApplicationResult<T>>> call)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await call(u);
        return r.IsSuccess ? Ok(r.Data) : Refused(r.Error!);
    }

    private async Task<IActionResult> Act(Func<(Guid Id, string Name), Task<CRMS.Application.Common.ApplicationResult>> call)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await call(u);
        return r.IsSuccess ? NoContent() : Refused(r.Error!);
    }

    private IActionResult Refused(string error) => StatusCode(StatusCodes.Status403Forbidden, Err(error));

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>Open a recovery case on a facility in the current snapshot.</summary>
public record OpenRecoveryCaseRequest(Guid FacilityId, RecoveryPriority Priority, DateOnly? NextActionDate, string? NextAction);

/// <summary>The officer to work the case.</summary>
public record AssignRecoveryCaseRequest(Guid OfficerUserId);

/// <summary>What was done, and the next action with its date.</summary>
public record RecoveryCaseActionRequest(string Note, DateOnly? NextActionDate, string? NextAction);

/// <summary>Why the case is escalated.</summary>
public record EscalateRecoveryCaseRequest(string Reason);

/// <summary>The reference that closes the case, and a note.</summary>
public record CloseRecoveryCaseRequest(string ClosureReference, string? Note);

/// <summary>The as-of date to take; today when omitted.</summary>
public record TakePortfolioSnapshotRequest(DateOnly? AsOf);

/// <summary>Why the reported date is restated.</summary>
public record RestatePortfolioRequest(string Reason);

/// <summary>Which report, in which format, with which filters.</summary>
public record PortfolioExportRequest(PortfolioExportKind Kind, PortfolioExportFormat Format, PortfolioFilterInput? Filter);
