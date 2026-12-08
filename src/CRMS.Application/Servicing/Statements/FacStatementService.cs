using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Statements;

/// <summary>A recorded document found for the portal, with the facility it is on and who asked.</summary>
public sealed record FacPortalDocument(FacStatement Statement, CreditFacility Facility, FacDocumentActor Actor);

/// <summary>Who is asking for a document, for the access log.</summary>
public sealed record FacDocumentActor(FacStatementAudience Audience, string ActorId, string? ActorName, string? FacId = null);

/// <summary>The renderer for FAC documents (QuestPDF and ClosedXML in Infrastructure).</summary>
public interface IFacDocumentRenderer
{
    byte[] StatementPdf(FacStatementDto statement);
    byte[] StatementExcel(FacStatementDto statement);
    byte[] SchedulePdf(FacScheduleDocumentDto schedule);
    byte[] ScheduleExcel(FacScheduleDocumentDto schedule);
}

/// <summary>
/// Produces FAC loan statements and schedule documents, reads them again by reference, renders their PDF and Excel
/// files, and logs every one of those, allowed or refused (CRMS-LR-016 Journey F, MOD-6, §9, §10, §13; FAC-017 to
/// FAC-019, FAC-022, FAC-023, FAC-029, FAC-030). Nothing here changes a figure.
/// <para>
/// A statement is recorded with its snapshot (the mirror's rows up to the moment it was made, the balance snapshot and
/// the schedule version it used) and a fingerprint of its figures; reading it again rebuilds it from that same snapshot,
/// so the figures and fingerprint come out the same however much has happened to the loan since.
/// </para>
/// </summary>
public class FacStatementService
{
    public const string ActionIssue = "ISSUE";
    public const string ActionReplay = "REPLAY";
    public const string ActionDownload = "DOWNLOAD";
    public const string StatementNotFound = "No statement with that reference was found for this loan.";

    private readonly FacLoanFeedService _feed;
    private readonly IFacStatementRepository _statements;
    private readonly ILoanServicingRepository _repo;
    private readonly IOpeningBalanceCertifications _certifications;
    private readonly IFacDocumentRenderer _renderer;
    private readonly ILogger<FacStatementService> _logger;

    public FacStatementService(FacLoanFeedService feed, IFacStatementRepository statements, ILoanServicingRepository repo,
        IOpeningBalanceCertifications certifications, IFacDocumentRenderer renderer, ILogger<FacStatementService> logger)
    {
        _feed = feed;
        _statements = statements;
        _repo = repo;
        _certifications = certifications;
        _renderer = renderer;
        _logger = logger;
    }

    // ── Portal entry points: the asking FAC's own facility, with the dashboard on ────────────────────

    public async Task<PortalServicingResult<FacStatementDto>> PortalIssueStatementAsync(string reference, FacStatementRequest body, CancellationToken ct = default)
    {
        var actor = new FacDocumentActor(FacStatementAudience.Portal, body.RequestedBy ?? "rhshf-portal", body.RequestedByName, body.FacId);
        if (string.IsNullOrWhiteSpace(body.RequestId))
            return PortalServicingResult<FacStatementDto>.Invalid("requestId is required.");
        var (f, refusal, message) = await _feed.ResolveAsync(new PortalServicingRequest(reference, body.FacId, body.Cycle), ct);
        if (f is null)
        {
            await DenyAsync(actor, reference, null, null, FacDocumentKind.Statement, FacDocumentFormat.Json, ActionIssue, message!, ct);
            return PortalServicingResult<FacStatementDto>.No(refusal!.Value, message!);
        }
        if (await _statements.FindByPortalRequestAsync(body.RequestId.Trim(), ct) is { } earlier)
            return await SameRequestAsync(earlier, f, FacDocumentKind.Statement, body.From, body.To, actor, ct);
        var issued = await IssueStatementAsync(f, body.From, body.To, actor, body.RequestId.Trim(), ct);
        if (issued.Refusal == PortalServicingRefusal.Conflict
            && await _statements.FindByPortalRequestAsync(body.RequestId.Trim(), ct) is { } winner)
            return await SameRequestAsync(winner, f, FacDocumentKind.Statement, body.From, body.To, actor, ct);
        return issued;
    }

    public async Task<PortalServicingResult<FacScheduleDocumentDto>> PortalIssueScheduleAsync(string reference, FacScheduleDocumentRequest body,
        CancellationToken ct = default)
    {
        var actor = new FacDocumentActor(FacStatementAudience.Portal, body.RequestedBy ?? "rhshf-portal", body.RequestedByName, body.FacId);
        if (string.IsNullOrWhiteSpace(body.RequestId))
            return PortalServicingResult<FacScheduleDocumentDto>.Invalid("requestId is required.");
        var (f, refusal, message) = await _feed.ResolveAsync(new PortalServicingRequest(reference, body.FacId, body.Cycle), ct);
        if (f is null)
        {
            await DenyAsync(actor, reference, null, null, FacDocumentKind.Schedule, FacDocumentFormat.Json, ActionIssue, message!, ct);
            return PortalServicingResult<FacScheduleDocumentDto>.No(refusal!.Value, message!);
        }
        if (await _statements.FindByPortalRequestAsync(body.RequestId.Trim(), ct) is { } earlier)
        {
            if (!earlier.SameRequestAs(f.Id, FacDocumentKind.Schedule, null, null))
                return PortalServicingResult<FacScheduleDocumentDto>.Conflict($"Request {earlier.PortalRequestId} was already used for another document; it is not changed.");
            var again = await ReplayScheduleAsync(earlier, f, actor, ct);
            return PortalServicingResult<FacScheduleDocumentDto>.Ok(again);
        }
        return await IssueScheduleAsync(f, actor, body.RequestId.Trim(), ct);
    }

    /// <summary>A statement or schedule document read again by its reference, only on the asking FAC's own facility.</summary>
    public async Task<PortalServicingResult<FacPortalDocument>> PortalFindAsync(string reference, string facId, int? cycle, string documentReference,
        FacDocumentFormat format, string action, string? requestedBy, CancellationToken ct = default)
    {
        var actor = new FacDocumentActor(FacStatementAudience.Portal, requestedBy ?? "rhshf-portal", null, facId);
        var (f, refusal, message) = await _feed.ResolveAsync(new PortalServicingRequest(reference, facId, cycle), ct);
        if (f is null)
        {
            await DenyAsync(actor, reference, null, null, null, format, action, message!, ct);
            return PortalServicingResult<FacPortalDocument>.No(refusal!.Value, message!);
        }
        var s = await _statements.GetByReferenceAsync((documentReference ?? "").Trim(), ct);
        // Another facility's statement, or another FAC's, is not found: the same answer as one that does not exist.
        if (s is null || s.FacilityId != f.Id
            || !string.Equals(s.BorrowerPartyId?.Trim(), facId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            await DenyAsync(actor, reference, f.Id, null, null, format, action, $"{StatementNotFound} ({documentReference})", ct);
            return PortalServicingResult<FacPortalDocument>.No(PortalServicingRefusal.NotFound, StatementNotFound);
        }
        return PortalServicingResult<FacPortalDocument>.Ok(new FacPortalDocument(s, f, actor));
    }

    // ── Statements ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Produces a statement for <paramref name="from"/> to <paramref name="to"/>, records it (issued or withheld) and logs the
    /// request. A period that cannot be served (ends after core banking was last read, starts before a certified opening
    /// date, or would carry more lines than the bank's limit) is refused without a record.
    /// </summary>
    public async Task<PortalServicingResult<FacStatementDto>> IssueStatementAsync(CreditFacility f, DateOnly from, DateOnly to, FacDocumentActor actor,
        string? portalRequestId, CancellationToken ct = default)
    {
        if (from > to)
            return PortalServicingResult<FacStatementDto>.Invalid("The statement period must start on or before the day it ends.");
        var now = _feed.UtcNow;
        var projections = await _repo.GetProjectionsAsync(f.Id, ct);
        var latest = projections.OrderBy(p => p.ProjectionVersion).LastOrDefault();
        var lastGood = projections.Where(p => p.IsAvailable).OrderBy(p => p.ProjectionVersion).LastOrDefault();
        var cert = await _certifications.GetAsync(f.Id, ct);
        if (lastGood is not null && to > CreditFacility.BankDate(lastGood.AsOf))
            return PortalServicingResult<FacStatementDto>.Invalid(
                $"The statement can run to {CreditFacility.BankDate(lastGood.AsOf):yyyy-MM-dd} at the latest: core banking was last read then.");
        if (cert is { State: OpeningBalanceCertificationState.Certified } && from < cert.OpeningDate)
            return PortalServicingResult<FacStatementDto>.Invalid(
                $"Statements for this loan start at its certified opening date, {cert.OpeningDate:yyyy-MM-dd}.");

        var status = latest is null || !latest.IsAvailable
            ? lastGood is null ? "UNAVAILABLE" : "STALE"
            : ServicingPortalVocabulary.Status(latest.ReconciliationStatus);
        var branding = await _feed.BrandingAsync(ct);
        var pending = (await _feed.PendingOfAsync(f, ct)).Items;
        var rows = (await _repo.GetEventsAsync(f.Id, ct)).Where(r => r.FirstSeenAt <= now).ToList();

        FacStatementDto dto;
        if (lastGood is null)
        {
            dto = new FacStatementDto(null, FacStatementBuilder.Withheld, FacStatementBuilder.WithheldNotAvailable,
                "Statement unavailable: core banking has not yet been read for this loan.", FacStatementBuilder.Header(f, branding, from, to),
                "TRANSACTIONS", null, [], null, [], status, now, null, null, FacStatementBuilder.Watermark(rows), "", pending, branding.Footer);
        }
        else
        {
            dto = FacStatementBuilder.Build(new FacStatementInputs(f, rows, BalanceProjectionBuilder.ReadSchedule(lastGood.ScheduleJson), lastGood, status,
                cert, await _feed.GrainByTransactionAsync(f.Id, ct), await _feed.MixedGroupsAsync(f.Id, ct), pending, from, to, now, branding,
                actor.Audience == FacStatementAudience.Staff));
            var max = await _feed.MaxLinesAsync(ct);
            if (dto.Lines.Count > max)
                return PortalServicingResult<FacStatementDto>.Invalid(
                    $"That period has {dto.Lines.Count} lines, more than the {max} one statement may carry. Choose a shorter period.");
        }

        var record = FacStatement.Record(new FacStatementRecordFacts(FacDocumentKind.Statement, f.Id, f.FacilityReference, f.SourceReference,
            f.BorrowerPartyId, f.Currency, from, to, dto.Outcome == FacStatementBuilder.Issued ? FacStatementOutcome.Issued : FacStatementOutcome.Withheld,
            dto.WithheldCode, dto.WithheldReason, status, now, lastGood?.ProjectionVersion, lastGood?.AsOf, dto.Watermark, null, null,
            dto.Opening?.Total, dto.Closing?.Total, dto.Lines.Count, dto.ContentHash, actor.Audience, portalRequestId, actor.ActorId, actor.ActorName,
            now, $"stmt_{Guid.NewGuid():N}"));
        await _statements.AddAsync(record, ct);
        await _statements.AddAccessAsync(FacDocumentAccess.Log(now, actor.Audience, actor.ActorId, actor.ActorName, actor.FacId, f.SourceReference, f.Id,
            record, FacDocumentKind.Statement, FacDocumentFormat.Json, ActionIssue, FacDocumentAccessOutcome.Served,
            record.Outcome == FacStatementOutcome.Withheld ? $"Withheld: {record.WithheldCode}" : null), ct);
        if (!await _statements.TrySaveAsync(ct))
        {
            _statements.Forget(record);
            return PortalServicingResult<FacStatementDto>.Conflict("The same request was recorded at the same moment; read it again by its id.");
        }
        _logger.LogInformation("FAC statement {Reference} {Outcome} for {Facility} {From}..{To} by {Actor}", record.Reference, record.Outcome,
            f.FacilityReference, from, to, actor.ActorId);
        return PortalServicingResult<FacStatementDto>.Ok(dto with { Reference = record.Reference });
    }

    /// <summary>A statement rebuilt from its recorded snapshot: the same figures and fingerprint as when it was issued (FAC-029).</summary>
    public async Task<FacStatementDto> ReplayStatementAsync(FacStatement s, CreditFacility f, FacDocumentActor actor, bool log = true, CancellationToken ct = default)
    {
        var rows = (await _repo.GetEventsAsync(f.Id, ct)).Where(r => r.FirstSeenAt <= s.SnapshotCutoff).ToList();
        var projection = s.ProjectionVersion is { } v ? (await _repo.GetProjectionsAsync(f.Id, ct)).FirstOrDefault(p => p.ProjectionVersion == v) : null;
        var branding = await _feed.BrandingAsync(ct);
        var from = s.PeriodFrom ?? DateOnly.MinValue;
        var to = s.PeriodTo ?? DateOnly.MaxValue;
        FacStatementDto dto;
        if (projection is null)
        {
            dto = new FacStatementDto(s.Reference, FacStatementBuilder.Withheld, s.WithheldCode, s.WithheldReason, FacStatementBuilder.Header(f, branding, from, to),
                "TRANSACTIONS", null, [], null, [], s.ReconciliationStatus, s.GeneratedAt, s.DataAsOf, s.ProjectionVersion, s.Watermark, s.ContentHash, [], branding.Footer);
        }
        else
        {
            dto = FacStatementBuilder.Build(new FacStatementInputs(f, rows, BalanceProjectionBuilder.ReadSchedule(projection.ScheduleJson), projection,
                s.ReconciliationStatus, await _certifications.GetAsync(f.Id, ct), await _feed.GrainByTransactionAsync(f.Id, ct),
                await _feed.MixedGroupsAsync(f.Id, ct), [], from, to, s.GeneratedAt, branding, actor.Audience == FacStatementAudience.Staff))
                with { Reference = s.Reference, DataAsOf = s.DataAsOf };
            var same = dto.ContentHash == s.ContentHash;
            dto = dto with
            {
                Checks = [.. dto.Checks, new FacStatementCheckDto("REPLAY_MATCHES_ISSUED", same, false,
                    actor.Audience == FacStatementAudience.Staff ? (same ? "Rebuilt from its snapshot with the same fingerprint." : "The rebuilt figures differ from those issued.") : null)],
            };
            if (!same)
                _logger.LogError("FAC statement {Reference} rebuilt with a different fingerprint ({Issued} vs {Rebuilt})", s.Reference, s.ContentHash, dto.ContentHash);
        }
        if (log)
        {
            await _statements.AddAccessAsync(FacDocumentAccess.Log(_feed.UtcNow, actor.Audience, actor.ActorId, actor.ActorName, actor.FacId, f.SourceReference,
                f.Id, s, s.Kind, FacDocumentFormat.Json, ActionReplay, FacDocumentAccessOutcome.Served, null), ct);
            await _statements.TrySaveAsync(ct);
        }
        return dto;
    }

    // ── Schedule documents ──────────────────────────────────────────────────────────────────────────

    public async Task<PortalServicingResult<FacScheduleDocumentDto>> IssueScheduleAsync(CreditFacility f, FacDocumentActor actor, string? portalRequestId,
        CancellationToken ct = default)
    {
        var now = _feed.UtcNow;
        var staff = actor.Audience == FacStatementAudience.Staff;
        var doc = await _feed.ScheduleOfAsync(f, staff, await _feed.BrandingAsync(ct), now, ct: ct);
        if (!doc.Available)
            return PortalServicingResult<FacScheduleDocumentDto>.Ok(doc);
        var projections = await _repo.GetProjectionsAsync(f.Id, ct);
        var projection = projections.Where(p => p.IsAvailable).OrderBy(p => p.ProjectionVersion).LastOrDefault();
        var record = FacStatement.Record(new FacStatementRecordFacts(FacDocumentKind.Schedule, f.Id, f.FacilityReference, f.SourceReference, f.BorrowerPartyId,
            f.Currency, null, null, FacStatementOutcome.Issued, null, null, doc.ReconciliationStatus, now, projection?.ProjectionVersion, doc.DataAsOf, null,
            doc.ScheduleId is null ? null : doc.ScheduleVersion, doc.Fingerprint, null, doc.TotalDue, doc.Lines.Count, ScheduleHash(doc), actor.Audience,
            portalRequestId, actor.ActorId, actor.ActorName, now, $"sched_{Guid.NewGuid():N}"));
        await _statements.AddAsync(record, ct);
        await _statements.AddAccessAsync(FacDocumentAccess.Log(now, actor.Audience, actor.ActorId, actor.ActorName, actor.FacId, f.SourceReference, f.Id,
            record, FacDocumentKind.Schedule, FacDocumentFormat.Json, ActionIssue, FacDocumentAccessOutcome.Served, doc.Basis), ct);
        if (!await _statements.TrySaveAsync(ct))
        {
            _statements.Forget(record);
            if (portalRequestId is not null && await _statements.FindByPortalRequestAsync(portalRequestId, ct) is { } winner)
                return PortalServicingResult<FacScheduleDocumentDto>.Ok(await ReplayScheduleAsync(winner, f, actor, ct));
            return PortalServicingResult<FacScheduleDocumentDto>.Conflict("The same request was recorded at the same moment; read it again by its id.");
        }
        return PortalServicingResult<FacScheduleDocumentDto>.Ok(doc with { Reference = record.Reference });
    }

    public async Task<FacScheduleDocumentDto> ReplayScheduleAsync(FacStatement s, CreditFacility f, FacDocumentActor actor, CancellationToken ct = default)
    {
        var doc = await _feed.ScheduleOfAsync(f, actor.Audience == FacStatementAudience.Staff, await _feed.BrandingAsync(ct), s.GeneratedAt,
            s.ScheduleVersionNumber, s.ProjectionVersion, ct);
        return doc with { Reference = s.Reference };
    }

    // ── Files ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The PDF or Excel file of a recorded document, rebuilt from its snapshot, and the download logged. A withheld
    /// statement has no file.</summary>
    public async Task<PortalServicingResult<FacDocumentFile>> RenderAsync(FacStatement s, CreditFacility f, FacDocumentFormat format, FacDocumentActor actor,
        CancellationToken ct = default)
    {
        if (format == FacDocumentFormat.Json)
            return PortalServicingResult<FacDocumentFile>.Invalid("Ask for pdf or xlsx.");
        if (s.Outcome == FacStatementOutcome.Withheld)
        {
            await DenyAsync(actor, f.SourceReference, f.Id, s, s.Kind, format, ActionDownload, "Withheld statement: no file is produced.", ct);
            return PortalServicingResult<FacDocumentFile>.Invalid(FacStatementBuilder.UnavailableMessage);
        }
        byte[] bytes;
        string name;
        if (s.Kind == FacDocumentKind.Statement)
        {
            var dto = await ReplayStatementAsync(s, f, actor, log: false, ct);
            if (dto.Outcome != FacStatementBuilder.Issued)
                return PortalServicingResult<FacDocumentFile>.Invalid(FacStatementBuilder.UnavailableMessage);
            bytes = format == FacDocumentFormat.Pdf ? _renderer.StatementPdf(dto) : _renderer.StatementExcel(dto);
        }
        else
        {
            var doc = await ReplayScheduleAsync(s, f, actor, ct);
            bytes = format == FacDocumentFormat.Pdf ? _renderer.SchedulePdf(doc) : _renderer.ScheduleExcel(doc);
        }
        name = FacExportSafety.FileName(s.Reference, format == FacDocumentFormat.Pdf ? "pdf" : "xlsx");
        await _statements.AddAccessAsync(FacDocumentAccess.Log(_feed.UtcNow, actor.Audience, actor.ActorId, actor.ActorName, actor.FacId, f.SourceReference,
            f.Id, s, s.Kind, format, ActionDownload, FacDocumentAccessOutcome.Served, null, bytes.LongLength), ct);
        await _statements.TrySaveAsync(ct);
        return PortalServicingResult<FacDocumentFile>.Ok(new FacDocumentFile(bytes,
            format == FacDocumentFormat.Pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name));
    }

    /// <summary>Logs a refused access (FAC-022, FAC-030): who asked for what, and why it was refused.</summary>
    public async Task DenyAsync(FacDocumentActor actor, string? caseReference, Guid? facilityId, FacStatement? statement, FacDocumentKind? kind,
        FacDocumentFormat format, string action, string reason, CancellationToken ct = default)
    {
        try
        {
            await _statements.AddAccessAsync(FacDocumentAccess.Log(_feed.UtcNow, actor.Audience, actor.ActorId, actor.ActorName, actor.FacId, caseReference,
                facilityId, statement, kind, format, action, FacDocumentAccessOutcome.Denied, reason), ct);
            await _statements.TrySaveAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not log a refused FAC document access ({Action}, {Case})", action, caseReference);
        }
    }

    public static FacDocumentFormat? FormatOf(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "pdf" => FacDocumentFormat.Pdf,
        "xlsx" or "excel" => FacDocumentFormat.Excel,
        _ => null,
    };

    private async Task<PortalServicingResult<FacStatementDto>> SameRequestAsync(FacStatement earlier, CreditFacility f, FacDocumentKind kind, DateOnly from,
        DateOnly to, FacDocumentActor actor, CancellationToken ct)
    {
        if (!earlier.SameRequestAs(f.Id, kind, from, to))
            return PortalServicingResult<FacStatementDto>.Conflict($"Request {earlier.PortalRequestId} was already used for another statement; it is not changed.");
        return PortalServicingResult<FacStatementDto>.Ok(await ReplayStatementAsync(earlier, f, actor, ct: ct));
    }

    /// <summary>SHA-256 of a schedule document's lines.</summary>
    public static string ScheduleHash(FacScheduleDocumentDto d)
    {
        var sb = new StringBuilder(d.Header.FacilityReference).Append('|').Append(d.ScheduleVersion).Append('|').Append(d.Fingerprint);
        foreach (var l in d.Lines)
            sb.Append('|').Append(l.Instalment).Append(',').Append(l.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
                .Append(l.PrincipalDue.ToString("0.00", CultureInfo.InvariantCulture)).Append(',').Append(l.InterestDue.ToString("0.00", CultureInfo.InvariantCulture))
                .Append(',').Append(l.ChargesDue.ToString("0.00", CultureInfo.InvariantCulture));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}
