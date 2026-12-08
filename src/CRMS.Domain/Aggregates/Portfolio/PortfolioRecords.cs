using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Portfolio;

/// <summary>
/// One line of the portfolio reporting audit (CRMS-LR-017 §13 PortfolioReportingAudit, PORT-030): who looked at or took out which
/// report, from which snapshot, with which filters, and what was refused. Append-only.
/// </summary>
public class PortfolioReportingAudit
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public string ReportReference { get; private set; } = string.Empty;
    public PortfolioAuditAction Action { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public DateTime Timestamp { get; private set; }
    public string? Filters { get; private set; }
    public string? SnapshotReference { get; private set; }
    public string Outcome { get; private set; } = string.Empty;
    public string? Detail { get; private set; }
    public int? RowCount { get; private set; }
    public string? FileSha256 { get; private set; }

    private PortfolioReportingAudit() { }

    public static PortfolioReportingAudit Record(string reportReference, PortfolioAuditAction action, Guid? userId, string actor, DateTime at,
        string? filters, string? snapshotReference, string outcome, string? detail = null, int? rowCount = null, string? fileSha256 = null) => new()
    {
        ReportReference = Cap(reportReference, 100)!,
        Action = action,
        ActorUserId = userId,
        Actor = Cap(actor, 200) ?? "",
        Timestamp = at,
        Filters = Cap(filters, 4000),
        SnapshotReference = Cap(snapshotReference, 60),
        Outcome = Cap(outcome, 40)!,
        Detail = Cap(detail, 2000),
        RowCount = rowCount,
        FileSha256 = fileSha256,
    };

    private static string? Cap(string? v, int max) => v is null || v.Length <= max ? v : v[..max];
}

/// <summary>
/// One attribute message from the Farmers Portal about a booked RH-SHF facility (CRMS-LR-017 P-FEED): the FAC, programme, season,
/// state, LGA, crops and EOPs the portal holds for the CRMS facility id, and the EOP value approved but not yet assigned (EXP-008,
/// a programme figure, never exposure). Kept as received, once per portal message id: the database refuses a second row for the
/// same (source, message id), and the same message again is answered as a duplicate with the first outcome. The facility's current
/// attributes are its applied message with the highest sequence; an older message never overwrites a newer one.
/// </summary>
public class PortfolioFacilityAttribute
{
    public const string PortalSource = "RhshfPortal";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public string Source { get; private set; } = PortalSource;
    public string MessageId { get; private set; } = string.Empty;
    public long Sequence { get; private set; }
    public Guid? FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string? FacId { get; private set; }
    public string? Programme { get; private set; }
    public string? Season { get; private set; }
    public string? State { get; private set; }
    public string? Lga { get; private set; }
    /// <summary>Comma-separated crop or commodity names.</summary>
    public string? Crops { get; private set; }
    /// <summary>Comma-separated EOP ids.</summary>
    public string? EopIds { get; private set; }
    public decimal? ApprovedEopValue { get; private set; }
    public decimal? AssignedEopValue { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateTime OccurredAt { get; private set; }
    public DateTime ReceivedAt { get; private set; }
    public string BodySha256 { get; private set; } = string.Empty;
    public PortfolioFeedOutcome Outcome { get; private set; }

    private PortfolioFacilityAttribute() { }

    /// <summary>EXP-008: approved EOP value not yet assigned to a supplier; null when the portal sent neither figure.</summary>
    public decimal? UnassignedEopValue => ApprovedEopValue is { } a ? Math.Max(0m, a - (AssignedEopValue ?? 0m)) : null;

    public static PortfolioFacilityAttribute Receive(string messageId, long sequence, Guid? facilityId, string facilityReference, string? facId,
        string? programme, string? season, string? state, string? lga, IEnumerable<string>? crops, IEnumerable<string>? eopIds,
        decimal? approvedEopValue, decimal? assignedEopValue, string? currency, DateTime occurredAt, DateTime receivedAt, string bodySha256,
        PortfolioFeedOutcome outcome) => new()
    {
        MessageId = Cap(messageId.Trim(), 100)!,
        Sequence = sequence,
        FacilityId = facilityId,
        FacilityReference = Cap(facilityReference.Trim(), 80)!,
        FacId = Cap(T(facId), 100),
        Programme = Cap(T(programme), 50),
        Season = Cap(T(season), 50),
        State = Cap(T(state), 100),
        Lga = Cap(T(lga), 100),
        Crops = Cap(Join(crops), 1000),
        EopIds = Cap(Join(eopIds), 4000),
        ApprovedEopValue = approvedEopValue is { } a ? Math.Round(a, 2) : null,
        AssignedEopValue = assignedEopValue is { } b ? Math.Round(b, 2) : null,
        Currency = string.IsNullOrWhiteSpace(currency) ? "NGN" : currency.Trim().ToUpperInvariant()[..Math.Min(3, currency.Trim().Length)],
        OccurredAt = occurredAt,
        ReceivedAt = receivedAt,
        BodySha256 = bodySha256,
        Outcome = outcome,
    };

    private static string? T(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    private static string? Join(IEnumerable<string>? values)
    {
        var list = values?.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct().ToList();
        return list is { Count: > 0 } ? string.Join(",", list) : null;
    }
    private static string? Cap(string? v, int max) => v is null || v.Length <= max ? v : v[..max];
}

/// <summary>
/// A portfolio report export (CRMS-LR-017 §14, §17): asked for on a page, made by the background worker from one snapshot with the
/// filters and masking of the person who asked, and downloadable only by them through a signed link. Every request, generation and
/// download is audited with the file's SHA-256.
/// </summary>
public class PortfolioExport : AggregateRoot
{
    /// <summary>The most rows one export holds; a larger report must be narrowed by its filters.</summary>
    public const int MaxRows = 100_000;

    public string Reference { get; private set; } = string.Empty;
    public PortfolioExportKind Kind { get; private set; }
    public PortfolioExportFormat Format { get; private set; }
    public Guid PortfolioSnapshotId { get; private set; }
    public string SnapshotReference { get; private set; } = string.Empty;
    public string FiltersJson { get; private set; } = "{}";
    public Guid RequestedByUserId { get; private set; }
    public string RequestedBy { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }
    public PortfolioExportStatus Status { get; private set; }
    public bool Masked { get; private set; }
    public string? FileName { get; private set; }
    public string? ContentType { get; private set; }
    public byte[]? Content { get; private set; }
    public string? Sha256 { get; private set; }
    public int? RowCount { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public string? Error { get; private set; }
    public int DownloadCount { get; private set; }

    private PortfolioExport() { }

    public static PortfolioExport Request(PortfolioExportKind kind, PortfolioExportFormat format, PortfolioReportingSnapshot snapshot, string filtersJson,
        bool masked, Guid userId, string userName, DateTime now) => new()
    {
        Reference = $"PX-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
        Kind = kind,
        Format = format,
        PortfolioSnapshotId = snapshot.Id,
        SnapshotReference = snapshot.SnapshotReference,
        FiltersJson = filtersJson.Length > 4000 ? filtersJson[..4000] : filtersJson,
        RequestedByUserId = userId,
        RequestedBy = userName.Length > 200 ? userName[..200] : userName,
        RequestedAt = now,
        Status = PortfolioExportStatus.Pending,
        Masked = masked,
    };

    public void Ready(string fileName, string contentType, byte[] content, string sha256, int rows, DateTime at)
    {
        FileName = fileName;
        ContentType = contentType;
        Content = content;
        Sha256 = sha256;
        RowCount = rows;
        Status = PortfolioExportStatus.Ready;
        CompletedAt = at;
    }

    public void Failed(string error, DateTime at)
    {
        Status = PortfolioExportStatus.Failed;
        Error = error.Length > 1000 ? error[..1000] : error;
        CompletedAt = at;
    }

    public void Downloaded() => DownloadCount++;
}

/// <summary>
/// A programme granted to one person holding a programme-scoped portfolio role (CRMS-LR-017 P-ROLES). The grant names the person,
/// the programme and who gave it; taking it away keeps the row. One active grant per person and programme, held by a unique index on
/// <see cref="ActiveKey"/>. Nobody grants themselves.
/// </summary>
public class PortfolioAccessGrant : AggregateRoot
{
    public Guid UserId { get; private set; }
    public string UserName { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public Guid GrantedByUserId { get; private set; }
    public string GrantedBy { get; private set; } = string.Empty;
    public DateTime GrantedAt { get; private set; }
    public Guid? RevokedByUserId { get; private set; }
    public string? RevokedBy { get; private set; }
    public DateTime? RevokedAt { get; private set; }
    public string? ActiveKey { get; private set; }

    private PortfolioAccessGrant() { }

    public bool IsActive => RevokedAt is null;

    public static Result<PortfolioAccessGrant> Grant(Guid userId, string userName, string programme, string reason, Guid byUserId, string byName, DateTime now)
    {
        var code = PortfolioAccess.ProgrammeKey(programme);
        if (userId == Guid.Empty) return Result.Failure<PortfolioAccessGrant>("Choose the person.");
        if (code.Length == 0) return Result.Failure<PortfolioAccessGrant>("Choose the programme.");
        if (userId == byUserId) return Result.Failure<PortfolioAccessGrant>("You cannot grant portfolio access to yourself.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure<PortfolioAccessGrant>("Give the reason for the grant.");
        return Result.Success(new PortfolioAccessGrant
        {
            UserId = userId,
            UserName = userName.Length > 200 ? userName[..200] : userName,
            Programme = code,
            Reason = reason.Length > 500 ? reason[..500] : reason,
            GrantedByUserId = byUserId,
            GrantedBy = byName.Length > 200 ? byName[..200] : byName,
            GrantedAt = now,
            ActiveKey = $"{userId:N}:{code}",
        });
    }

    public Result Revoke(Guid byUserId, string byName, DateTime now)
    {
        if (!IsActive) return Result.Failure("This grant was already taken away.");
        RevokedByUserId = byUserId;
        RevokedBy = byName.Length > 200 ? byName[..200] : byName;
        RevokedAt = now;
        ActiveKey = null;
        return Result.Success();
    }
}
