using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Corrections;

public sealed record FinancialExceptionDto(
    Guid Id,
    string Reference,
    Guid FacilityId,
    string FacilityReference,
    string ExceptionType,
    string Category,
    string Severity,
    string Status,
    string Stage,
    string Owner,
    Guid? AssignedToUserId,
    string? AssignedTo,
    string Expected,
    string Actual,
    string Detail,
    decimal? FinancialExposure,
    string? SourceTransactionId,
    DateTime FirstSeenAt,
    DateTime LastSeenAt,
    int Occurrences,
    double AgeHours,
    int SlaHours,
    bool Overdue,
    bool HasPendingResolution,
    string? ResolutionRequestedBy,
    string? ResolutionNote,
    string? ResolutionAction,
    string? ApprovalReference,
    Guid? CorrectionRequestId,
    Guid? LinkedExceptionId,
    DateTime? ResolvedAt,
    string? ResolvedBy,
    DateTime? ClosedAt,
    string? ClosedBy,
    Guid? ClosureEvidenceId,
    string? ClosureNote,
    int ReopenCount,
    bool Material);

public sealed record FinancialExceptionStepDto(string Action, string Actor, string? Note, string Expected, string Actual, DateTime OccurredAt);

public sealed record FinancialExceptionEvidenceDto(Guid Id, string EvidenceType, string FileName, string ContentType, long SizeBytes, string ContentHash,
    string? Note, string UploadedBy, DateTime UploadedAt);

public sealed record FinancialExceptionDetailDto(
    FinancialExceptionDto Exception,
    IReadOnlyList<FinancialExceptionStepDto> Steps,
    IReadOnlyList<FinancialExceptionEvidenceDto> Evidence,
    CorrectionDto? Correction,
    CorrectionPostingStatusDto? Posting,
    FinancialExceptionDto? Linked);

/// <summary>What raising an exception came to: a new one, the same one found again (deduplicated), or a new one linked to an
/// earlier, already resolved one (REV-021).</summary>
public sealed record RaisedExceptionDto(FinancialExceptionDto Exception, bool Deduplicated, Guid? LinkedTo);

public sealed record RaiseFinancialExceptionCommand(Guid FacilityId, FinancialExceptionCategory Category, ServicingExceptionSeverity Severity,
    string SourceTransactionId, string? OtherTransactionId, decimal? FinancialExposure, string Detail, Guid UserId, string UserName);

public sealed record ExceptionEvidenceFile(string FileName, string ContentType, byte[] Content, string? EvidenceType = null, string? Note = null);

public sealed record ExceptionEvidenceDownload(byte[] Content, string FileName, string ContentType);

/// <summary>
/// The one exception register (CRMS-LR-014 §12, §13; default X1: in the CRMS). Every difference the CRMS finds, whichever check found
/// it, is a row here: it can be raised by a person (a suspected duplicate, RC-005, never reversed on likeness alone; a historical
/// conflict), assigned, investigated, held for an outside confirmation, settled by a correction through its own approval, resolved
/// by two people and closed only on evidence kept with it, and reopened. Nothing here writes a balance or posts to core banking.
/// Roles are read from the database at the moment; an administrator role gives nothing.
/// </summary>
public class FinancialExceptionService
{
    public const string EvidenceContainer = "exception-evidence";
    public const long MaxEvidenceBytes = 20 * 1024 * 1024;

    private readonly IFinancialCorrectionRepository _repo;
    private readonly ILoanServicingRepository _servicing;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialPostingRepository _postings;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IFileStorageService _storage;
    private readonly IServicingPolicy _policy;
    private readonly TimeProvider _clock;
    private readonly Domain.Services.AuditService? _audit;
    private readonly IUserNameResolver? _names;

    public FinancialExceptionService(IFinancialCorrectionRepository repo, ILoanServicingRepository servicing, ICreditFacilityRepository facilities,
        IFinancialPostingRepository postings, IRoleRepository roles, IFinancialSwitches switches, IFileStorageService storage, IServicingPolicy policy,
        TimeProvider? clock = null, Domain.Services.AuditService? audit = null, IUserNameResolver? names = null)
    {
        _audit = audit;
        _names = names;
        _repo = repo;
        _servicing = servicing;
        _facilities = facilities;
        _postings = postings;
        _roles = roles;
        _switches = switches;
        _storage = storage;
        _policy = policy;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private async Task<IReadOnlyList<string>> RolesOf(Guid userId, CancellationToken ct) =>
        (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();

    private async Task<string?> SwitchOffAsync(Guid facilityId, CancellationToken ct)
    {
        var f = facilityId == Guid.Empty ? null : await _facilities.GetByIdAsync(facilityId, ct);
        var on = f is null
            ? await _switches.IsOnAsync(FinancialSwitchNames.FinancialReversalEnabled, null, null, ct)
            : await _switches.IsOnAsync(FinancialSwitchNames.FinancialReversalEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);
        return on ? null : "The exception register's lifecycle is part of financial reversals and corrections, which are switched off for this programme.";
    }

    // ── Raising (RC-005, REV-021) ────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<RaisedExceptionDto>> RaiseAsync(RaiseFinancialExceptionCommand c, CancellationToken ct = default)
    {
        if (c.UserId == Guid.Empty) return ApplicationResult<RaisedExceptionDto>.Failure("Sign in again to raise an exception.");
        if (!FinancialExceptionRoles.CanAddEvidence(await RolesOf(c.UserId, ct)))
            return ApplicationResult<RaisedExceptionDto>.Failure("Only the control and finance roles can raise an exception.");
        if (string.IsNullOrWhiteSpace(c.SourceTransactionId) || string.IsNullOrWhiteSpace(c.Detail))
            return ApplicationResult<RaisedExceptionDto>.Failure("Name the transaction it is about and say what is wrong.");
        if (c.FinancialExposure is < 0) return ApplicationResult<RaisedExceptionDto>.Failure("The money at stake is not negative.");
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (facility is null) return ApplicationResult<RaisedExceptionDto>.Failure("There is no facility with that id.");
        if (await SwitchOffAsync(facility.Id, ct) is { } off) return ApplicationResult<RaisedExceptionDto>.Failure(off);

        var duplicate = c.Category == FinancialExceptionCategory.DuplicateSuspected;
        if (duplicate && string.IsNullOrWhiteSpace(c.OtherTransactionId))
            return ApplicationResult<RaisedExceptionDto>.Failure("A suspected duplicate names both transactions that look the same.");
        var type = duplicate ? ServicingExceptionType.CorrectionDuplicateSuspected : ServicingExceptionType.CorrectionRaisedByStaff;
        var pair = new[] { c.SourceTransactionId.Trim(), c.OtherTransactionId?.Trim() ?? "" }.Where(s => s.Length > 0).OrderBy(s => s, StringComparer.Ordinal);
        var key = duplicate ? $"DUP:{string.Join(":", pair)}" : $"STAFF:{c.Category}:{c.SourceTransactionId.Trim()}";
        if (key.Length > 120) key = key[..120];
        var now = Now;
        var same = (await _servicing.GetExceptionsAsync(facility.Id, ct)).Where(x => x.ExceptionType == type && x.SubjectKey == key).ToList();
        var open = same.FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open);
        var expected = duplicate ? "one transaction" : c.Category.ToString();
        var actual = duplicate ? $"{string.Join(" and ", pair)} look like the same money" : c.SourceTransactionId.Trim();
        if (open is not null)
        {
            // REV-021: the same finding again is the same exception, counted again, never a second row.
            open.SeenAgain(open.Expected, open.Actual, open.Detail, c.Severity, null, now);
            if (!await _servicing.TrySaveExceptionAsync(ct))
                return ApplicationResult<RaisedExceptionDto>.Failure("Someone else changed that exception at the same moment; open it again.");
            return ApplicationResult<RaisedExceptionDto>.Success(new(await DtoAsync(open, ct), true, null));
        }
        var earlier = same.OrderByDescending(x => x.LastSeenAt).FirstOrDefault();
        var x = ServicingReconciliationException.Open(facility.Id, facility.FacilityReference, type, c.Severity, expected, actual,
            $"{c.Detail.Trim()} (raised by {c.UserName}" + (duplicate ? "; never reversed on the likeness alone, RC-005)" : ")"), null, now,
            duplicate ? PostingExceptions.OperationsOwner : PostingExceptions.FinanceOwner, key);
        x.Describe(c.Category, c.FinancialExposure, c.SourceTransactionId, earlier?.Id);
        await _servicing.AddExceptionAsync(x, ct);
        if (!await _servicing.TrySaveExceptionAsync(ct))
            return ApplicationResult<RaisedExceptionDto>.Failure("The exception could not be saved; try again.");
        return ApplicationResult<RaisedExceptionDto>.Success(new(await DtoAsync(x, ct), false, earlier?.Id));
    }

    // ── The lifecycle (§13) ──────────────────────────────────────────────────────────────────────

    public Task<ApplicationResult<FinancialExceptionDto>> AssignAsync(Guid id, Guid assigneeUserId, string assigneeName, Guid userId, string userName,
        CancellationToken ct = default) =>
        ApplyAsync(id, userId, (x, roles, at) => x.Assign(assigneeUserId, assigneeName, userId, userName, roles, at), ct);

    public Task<ApplicationResult<FinancialExceptionDto>> StartInvestigationAsync(Guid id, string? note, Guid userId, string userName, CancellationToken ct = default) =>
        ApplyAsync(id, userId, (x, _, at) => x.StartInvestigation(userId, userName, note, at), ct);

    public Task<ApplicationResult<FinancialExceptionDto>> AwaitExternalAsync(Guid id, string note, Guid userId, string userName, CancellationToken ct = default) =>
        ApplyAsync(id, userId, (x, _, at) => x.AwaitExternalConfirmation(userId, userName, note, at), ct);

    /// <summary>RC-006: the first person records the authoritative evidence of what was found and done.</summary>
    public Task<ApplicationResult<FinancialExceptionDto>> ProposeResolutionAsync(Guid id, string note, Guid userId, string userName, CancellationToken ct = default) =>
        ApplyAsync(id, userId, (x, roles, at) => x.RequestResolve(userId, userName, roles, note, at), ct);

    /// <summary>A second person confirms; one with money at stake needs evidence kept with it.</summary>
    public Task<ApplicationResult<FinancialExceptionDto>> ConfirmResolutionAsync(Guid id, string? note, Guid userId, string userName, CancellationToken ct = default) =>
        ApplyAsync(id, userId, (x, roles, at) => x.ConfirmResolve(userId, userName, roles, note, at), ct);

    public Task<ApplicationResult<FinancialExceptionDto>> RejectResolutionAsync(Guid id, string reason, Guid userId, string userName, CancellationToken ct = default) =>
        ApplyAsync(id, userId, (x, roles, at) => x.RejectResolve(userId, userName, roles, reason, at), ct);

    /// <summary>REV-022: closed only on evidence kept with it, after a confirmed resolution, by someone allowed to close.</summary>
    public Task<ApplicationResult<FinancialExceptionDto>> CloseAsync(Guid id, Guid evidenceId, string note, Guid userId, string userName, CancellationToken ct = default) =>
        ApplyAsync(id, userId, (x, roles, at) => x.Close(userId, userName, roles, evidenceId, note, at), ct);

    public async Task<ApplicationResult<FinancialExceptionDto>> ReopenAsync(Guid id, string reason, Guid userId, string userName, CancellationToken ct = default)
    {
        var x = await _repo.GetExceptionAsync(id, ct);
        if (x is null) return ApplicationResult<FinancialExceptionDto>.Failure("That exception was not found.");
        // One open exception per subject: a later finding already open is worked instead of reopening the old one.
        if (x.SubjectKey is not null && (await _servicing.GetExceptionsAsync(x.FacilityId, ct))
                .Any(o => o.Id != x.Id && o.Status == ServicingExceptionStatus.Open && o.ExceptionType == x.ExceptionType && o.SubjectKey == x.SubjectKey))
            return ApplicationResult<FinancialExceptionDto>.Failure("A newer exception about the same thing is already open; work that one.");
        return await ApplyAsync(id, userId, (e, roles, at) => e.Reopen(userId, userName, roles, reason, at), ct);
    }

    /// <summary>A file kept with the exception (XEVID): its SHA-256 taken from the bytes as received, before they are stored.</summary>
    public async Task<ApplicationResult<FinancialExceptionEvidenceDto>> AddEvidenceAsync(Guid id, ExceptionEvidenceFile file, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (file.Content is null || file.Content.Length == 0) return ApplicationResult<FinancialExceptionEvidenceDto>.Failure("The file is empty.");
        if (file.Content.Length > MaxEvidenceBytes) return ApplicationResult<FinancialExceptionEvidenceDto>.Failure("The file is larger than 20 MB.");
        var x = await _repo.GetExceptionAsync(id, ct);
        if (x is null) return ApplicationResult<FinancialExceptionEvidenceDto>.Failure("That exception was not found.");
        if (await SwitchOffAsync(x.FacilityId, ct) is { } off) return ApplicationResult<FinancialExceptionEvidenceDto>.Failure(off);
        var roles = await RolesOf(userId, ct);
        var hash = FinancialExceptionEvidence.HashOf(file.Content);
        var safe = Path.GetFileName(string.IsNullOrWhiteSpace(file.FileName) ? "evidence" : file.FileName);
        // Only the kinds of file evidence comes as are kept, and each is stored under its own type, never the uploader's word for it.
        if (ExceptionEvidenceTypes.ForFile(safe) is not { } contentType)
            return ApplicationResult<FinancialExceptionEvidenceDto>.Failure(ExceptionEvidenceTypes.Refused);
        // Checked before storing, so a refused file is never written.
        if (!FinancialExceptionRoles.CanAddEvidence(roles) && userId != x.AssignedToUserId)
            return ApplicationResult<FinancialExceptionEvidenceDto>.Failure(FinancialExceptionRoles.EvidenceRefused);
        var path = await _storage.UploadAsync(EvidenceContainer, $"{x.Id:N}/{Guid.NewGuid():N}-{safe}", file.Content, contentType, ct);
        var added = x.AddEvidence(file.EvidenceType ?? "Supporting document", safe, contentType, file.Content.LongLength, path, hash, file.Note,
            userId, userName, roles, Now);
        if (added.IsFailure) return ApplicationResult<FinancialExceptionEvidenceDto>.Failure(added.Error);
        if (!await _repo.TrySaveAsync(ct))
            return ApplicationResult<FinancialExceptionEvidenceDto>.Failure("Someone else changed this exception at the same moment; add the file again.");
        return ApplicationResult<FinancialExceptionEvidenceDto>.Success(EvidenceDto(added.Value));
    }

    /// <summary>The stored file, only when its bytes still match the fingerprint taken on upload.</summary>
    public async Task<ApplicationResult<ExceptionEvidenceDownload>> EvidenceFileAsync(Guid evidenceId, Guid userId, CancellationToken ct = default)
    {
        if (!FinancialExceptionRoles.CanView(await RolesOf(userId, ct))) return ApplicationResult<ExceptionEvidenceDownload>.Failure("Not found.");
        var e = await _repo.GetEvidenceAsync(evidenceId, ct);
        if (e is null) return ApplicationResult<ExceptionEvidenceDownload>.Failure("Not found.");
        var bytes = await _storage.DownloadAsync(e.StoragePath, ct);
        if (FinancialExceptionEvidence.HashOf(bytes) != e.ContentHash)
            return ApplicationResult<ExceptionEvidenceDownload>.Failure(
                "The stored file no longer matches the one uploaded (its fingerprint has changed). It is not shown; report this to Internal Control.");
        await LogAccessAsync(e, userId, ct);
        // Served only under a type on the list; anything else (a row stored before the list) goes out as plain bytes.
        return ApplicationResult<ExceptionEvidenceDownload>.Success(new(bytes, e.FileName, ExceptionEvidenceTypes.Safe(e.ContentType)));
    }

    /// <summary>Who downloaded which evidence file, when (as the FAC document and portfolio export downloads are logged). A failed
    /// log line never blocks the download: the person was already allowed it.</summary>
    private async Task LogAccessAsync(FinancialExceptionEvidence e, Guid userId, CancellationToken ct)
    {
        if (_audit is null) return;
        try
        {
            var userName = _names is null ? userId.ToString() : await _names.ResolveAsync(userId, ct);
            await _audit.LogDataAccessAsync(userId, userName, string.Empty, SensitiveDataType.FinancialStatement, nameof(FinancialExceptionEvidence), e.Id,
                DataAccessType.Download, entityReference: e.FileName, accessReason: $"Exception register evidence {e.ContentHash[..12]} downloaded", ct: ct);
        }
        catch
        {
            // Swallowed by design: see the summary.
        }
    }

    private async Task<ApplicationResult<FinancialExceptionDto>> ApplyAsync(Guid id, Guid userId,
        Func<ServicingReconciliationException, IReadOnlyList<string>, DateTime, Domain.Common.Result> step, CancellationToken ct)
    {
        if (userId == Guid.Empty) return ApplicationResult<FinancialExceptionDto>.Failure("Sign in again.");
        var x = await _repo.GetExceptionAsync(id, ct);
        if (x is null) return ApplicationResult<FinancialExceptionDto>.Failure("That exception was not found.");
        if (await SwitchOffAsync(x.FacilityId, ct) is { } off) return ApplicationResult<FinancialExceptionDto>.Failure(off);
        var r = step(x, await RolesOf(userId, ct), Now);
        if (r.IsFailure) return ApplicationResult<FinancialExceptionDto>.Failure(r.Error);
        if (!await _repo.TrySaveAsync(ct))
            return ApplicationResult<FinancialExceptionDto>.Failure("Someone else, or a reconciliation, changed this exception at the same moment. Open it again.");
        return ApplicationResult<FinancialExceptionDto>.Success(await DtoAsync(x, ct));
    }

    // ── Reading ──────────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<IReadOnlyList<FinancialExceptionDto>>> ListAsync(FinancialExceptionFilter filter, FinancialExceptionCategory? category,
        bool overdueOnly, Guid userId, CancellationToken ct = default)
    {
        if (!FinancialExceptionRoles.CanView(await RolesOf(userId, ct)))
            return ApplicationResult<IReadOnlyList<FinancialExceptionDto>>.Failure("You cannot see the exception register.");
        var sla = await SlaAsync(ct);
        var rows = (await _repo.QueryExceptionsAsync(filter, ct)).Select(x => Dto(x, sla)).ToList();
        if (category is { } cat) rows = rows.Where(r => r.Category == cat.ToString()).ToList();
        if (overdueOnly) rows = rows.Where(r => r.Overdue).ToList();
        return ApplicationResult<IReadOnlyList<FinancialExceptionDto>>.Success(rows);
    }

    public async Task<ApplicationResult<FinancialExceptionDetailDto>> DetailAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        if (!FinancialExceptionRoles.CanView(await RolesOf(userId, ct)))
            return ApplicationResult<FinancialExceptionDetailDto>.Failure("That exception was not found.");
        var x = await _repo.GetExceptionAsync(id, ct);
        if (x is null) return ApplicationResult<FinancialExceptionDetailDto>.Failure("That exception was not found.");
        var sla = await SlaAsync(ct);
        CorrectionDto? correction = null;
        CorrectionPostingStatusDto? posting = null;
        if (x.CorrectionRequestId is { } cid && await _repo.GetAsync(cid, ct) is { } c)
        {
            correction = CorrectionDto.From(c);
            if (c.PostingInstructionId is { } pid && await _postings.GetAsync(pid, ct) is { } i)
                posting = PostingStatus(i);
        }
        FinancialExceptionDto? linked = null;
        if (x.LinkedExceptionId is { } lid && await _repo.GetExceptionAsync(lid, ct) is { } l) linked = Dto(l, sla);
        return ApplicationResult<FinancialExceptionDetailDto>.Success(new(Dto(x, sla),
            x.ResolutionSteps.OrderBy(s => s.OccurredAt).Select(s => new FinancialExceptionStepDto(s.Action.ToString(), s.ActorName, s.Note, s.Expected, s.Actual, s.OccurredAt)).ToList(),
            x.Evidence.OrderBy(e => e.UploadedAt).Select(EvidenceDto).ToList(), correction, posting, linked));
    }

    internal static CorrectionPostingStatusDto PostingStatus(FinancialPostingInstruction i) => new(i.Id, i.Reference, i.LifecycleStage().ToString(),
        i.Status.ToString(), i.ApprovalStatus.ToString(), i.GlStatus.ToString(), i.ReconciliationStatus.ToString(), i.ExternalTransactionReference,
        i.GlJournalReference, i.StatusReason);

    private async Task<FinancialExceptionDto> DtoAsync(ServicingReconciliationException x, CancellationToken ct) => Dto(x, await SlaAsync(ct));

    private async Task<int[]> SlaAsync(CancellationToken ct)
    {
        try
        {
            var v = await _policy.GetAsync<int[]>(ServicingPolicyKeys.ExceptionSlaHours, ct);
            return v is { Length: 3 } ? v : [24, 72, 168];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [24, 72, 168];
        }
    }

    private FinancialExceptionDto Dto(ServicingReconciliationException x, int[] sla)
    {
        var slaHours = x.Severity switch { ServicingExceptionSeverity.High => sla[0], ServicingExceptionSeverity.Medium => sla[1], _ => sla[2] };
        var end = x.Status == ServicingExceptionStatus.Open ? Now : x.ResolvedAt ?? x.ClearedAt ?? x.ClosedAt ?? x.LastSeenAt;
        var age = Math.Max(0, (end - x.FirstSeenAt).TotalHours);
        return new FinancialExceptionDto(x.Id, x.DisplayReference, x.FacilityId, x.FacilityReference, x.ExceptionType.ToString(), x.Category.ToString(),
            x.Severity.ToString(), x.Status.ToString(), x.Stage.ToString(), x.Owner, x.AssignedToUserId, x.AssignedToName, x.Expected, x.Actual, x.Detail,
            x.FinancialExposure, x.SourceTransactionId, x.FirstSeenAt, x.LastSeenAt, x.Occurrences, Math.Round(age, 1), slaHours,
            x.Status == ServicingExceptionStatus.Open && age > slaHours, x.HasPendingResolution, x.ResolutionRequestedBy, x.ResolutionNote,
            x.ResolutionAction, x.ApprovalReference, x.CorrectionRequestId, x.LinkedExceptionId, x.ResolvedAt, x.ResolvedBy, x.ClosedAt, x.ClosedBy,
            x.ClosureEvidenceId, x.ClosureNote, x.ReopenCount, x.IsMaterial);
    }

    private static FinancialExceptionEvidenceDto EvidenceDto(FinancialExceptionEvidence e) =>
        new(e.Id, e.EvidenceType, e.FileName, e.ContentType, e.SizeBytes, e.ContentHash, e.Note, e.UploadedBy, e.UploadedAt);
}

/// <summary>
/// The kinds of file kept as exception evidence (XEVID), by extension, each with the one content type it is stored and served
/// under. The uploader's own content type is never trusted: a file is accepted only by its extension, and served only under a
/// type on this list (anything else goes out as application/octet-stream, always as an attachment).
/// </summary>
public static class ExceptionEvidenceTypes
{
    public const string OctetStream = "application/octet-stream";

    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".csv"] = "text/csv",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".txt"] = "text/plain",
    };

    private static readonly HashSet<string> Allowed = new(ByExtension.Values, StringComparer.OrdinalIgnoreCase);

    public const string Refused = "Evidence is kept only as a PDF, PNG, JPEG, CSV, XLSX, DOCX or TXT file.";

    /// <summary>The type a file is stored under, from its extension; null when its kind is not kept.</summary>
    public static string? ForFile(string? fileName) =>
        ByExtension.GetValueOrDefault(Path.GetExtension(fileName ?? string.Empty));

    /// <summary>The type a stored file is served under: its own when on the list, otherwise plain bytes.</summary>
    public static string Safe(string? contentType)
    {
        var type = contentType?.Split(';')[0].Trim();
        return type is not null && Allowed.TryGetValue(type, out var known) ? known : OctetStream;
    }
}
