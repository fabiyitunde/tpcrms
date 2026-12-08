using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>What a FAC document is. Persisted by name: never rename, only add.</summary>
public enum FacDocumentKind
{
    /// <summary>A loan statement for a period: opening position, confirmed movements, closing position.</summary>
    Statement,
    /// <summary>The loan's repayment schedule as core banking holds it.</summary>
    Schedule,
}

/// <summary>Whether a statement was produced. Persisted by name: never rename, only add.</summary>
public enum FacStatementOutcome
{
    Issued,
    /// <summary>The figures did not reconcile (or could not be checked), so no statement was produced.</summary>
    Withheld,
}

/// <summary>Who asked. Persisted by name: never rename, only add.</summary>
public enum FacStatementAudience
{
    /// <summary>A FAC user, through the RH-SHF portal.</summary>
    Portal,
    /// <summary>A BOA officer, in the CRMS.</summary>
    Staff,
}

/// <summary>The form a document was served in. Persisted by name: never rename, only add.</summary>
public enum FacDocumentFormat
{
    Json,
    Pdf,
    Excel,
}

/// <summary>Whether an access was allowed. Persisted by name: never rename, only add.</summary>
public enum FacDocumentAccessOutcome
{
    Served,
    Denied,
}

/// <summary>
/// One FAC statement or schedule document the CRMS produced (CRMS-LR-016 §13 FacStatementGenerationAudit, FAC-029):
/// who asked, for which facility and period, from which snapshot of the CRMS's record of core banking, and the
/// fingerprint of the figures. The figures themselves are not stored: they are rebuilt from the append-only mirror
/// (every transaction the CRMS had read by <see cref="SnapshotCutoff"/>), the balance snapshot named by
/// <see cref="ProjectionVersion"/> and the schedule version named by <see cref="ScheduleVersionNumber"/>, none of
/// which is ever edited, so a replay gives the same figures and the same <see cref="ContentHash"/>.
/// <para>
/// Written once. A withheld statement is recorded too, with why, so a FAC's "statement unavailable" is traceable.
/// <see cref="Reference"/> is unique; <see cref="PortalRequestId"/> is unique where set, so the portal's retry of
/// the same request gets the same statement (idempotent on the portal's id).
/// </para>
/// </summary>
public class FacStatement : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    public FacDocumentKind Kind { get; private set; }
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string CaseReference { get; private set; } = string.Empty;
    /// <summary>The FAC (the legal borrower's party id) the document is about.</summary>
    public string? BorrowerPartyId { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateOnly? PeriodFrom { get; private set; }
    public DateOnly? PeriodTo { get; private set; }

    public FacStatementOutcome Outcome { get; private set; }
    /// <summary>A short code for why it was withheld (UNDER_CERTIFICATION, NOT_RECONCILED, MISMATCH, NOT_AVAILABLE).</summary>
    public string? WithheldCode { get; private set; }
    public string? WithheldReason { get; private set; }
    /// <summary>CLEAN, MISMATCH, STALE or UNAVAILABLE at the moment it was produced.</summary>
    public string ReconciliationStatus { get; private set; } = string.Empty;

    /// <summary>Every mirror row first seen at or before this instant is in the document; none after.</summary>
    public DateTime SnapshotCutoff { get; private set; }
    /// <summary>The balance snapshot the document was checked against, and when core banking gave it.</summary>
    public int? ProjectionVersion { get; private set; }
    public DateTime? DataAsOf { get; private set; }
    /// <summary>The highest core banking transaction id in the document.</summary>
    public long? Watermark { get; private set; }
    public int? ScheduleVersionNumber { get; private set; }
    public string? ScheduleFingerprint { get; private set; }

    public decimal? OpeningTotal { get; private set; }
    public decimal? ClosingTotal { get; private set; }
    public int LineCount { get; private set; }
    /// <summary>SHA-256 of the canonical figures: the replay check.</summary>
    public string ContentHash { get; private set; } = string.Empty;

    public FacStatementAudience Audience { get; private set; }
    /// <summary>The portal's own id for the request; unique where set.</summary>
    public string? PortalRequestId { get; private set; }
    public string RequestedById { get; private set; } = string.Empty;
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime GeneratedAt { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;

    private FacStatement() { }

    public static FacStatement Record(FacStatementRecordFacts f)
    {
        var s = new FacStatement
        {
            Kind = f.Kind,
            FacilityId = f.FacilityId,
            FacilityReference = f.FacilityReference,
            CaseReference = f.CaseReference,
            BorrowerPartyId = Cut(f.BorrowerPartyId, 100),
            Currency = f.Currency,
            PeriodFrom = f.PeriodFrom,
            PeriodTo = f.PeriodTo,
            Outcome = f.Outcome,
            WithheldCode = Cut(f.WithheldCode, 40),
            WithheldReason = Cut(f.WithheldReason, 1000),
            ReconciliationStatus = f.ReconciliationStatus,
            SnapshotCutoff = f.SnapshotCutoff,
            ProjectionVersion = f.ProjectionVersion,
            DataAsOf = f.DataAsOf,
            Watermark = f.Watermark,
            ScheduleVersionNumber = f.ScheduleVersionNumber,
            ScheduleFingerprint = f.ScheduleFingerprint,
            OpeningTotal = f.OpeningTotal,
            ClosingTotal = f.ClosingTotal,
            LineCount = f.LineCount,
            ContentHash = f.ContentHash,
            Audience = f.Audience,
            PortalRequestId = Cut(f.PortalRequestId, 64),
            RequestedById = Cut(f.RequestedById, 100) ?? "unknown",
            RequestedByName = Cut(f.RequestedByName, 200) ?? "unknown",
            GeneratedAt = f.GeneratedAt,
            CorrelationId = f.CorrelationId,
        };
        var prefix = f.Kind == FacDocumentKind.Statement ? "STM" : "SCH";
        s.Reference = $"{prefix}-{f.GeneratedAt:yyyyMMdd}-{s.Id.ToString("N")[..10].ToUpperInvariant()}";
        return s;
    }

    /// <summary>Whether a repeat of the portal's request asks for the same thing: same facility, kind and period.</summary>
    public bool SameRequestAs(Guid facilityId, FacDocumentKind kind, DateOnly? from, DateOnly? to) =>
        FacilityId == facilityId && Kind == kind && PeriodFrom == from && PeriodTo == to;

    private static string? Cut(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length > max ? value.Trim()[..max] : value.Trim();
}

/// <summary>Everything a <see cref="FacStatement"/> is recorded from.</summary>
public sealed record FacStatementRecordFacts(
    FacDocumentKind Kind,
    Guid FacilityId,
    string FacilityReference,
    string CaseReference,
    string? BorrowerPartyId,
    string Currency,
    DateOnly? PeriodFrom,
    DateOnly? PeriodTo,
    FacStatementOutcome Outcome,
    string? WithheldCode,
    string? WithheldReason,
    string ReconciliationStatus,
    DateTime SnapshotCutoff,
    int? ProjectionVersion,
    DateTime? DataAsOf,
    long? Watermark,
    int? ScheduleVersionNumber,
    string? ScheduleFingerprint,
    decimal? OpeningTotal,
    decimal? ClosingTotal,
    int LineCount,
    string ContentHash,
    FacStatementAudience Audience,
    string? PortalRequestId,
    string? RequestedById,
    string? RequestedByName,
    DateTime GeneratedAt,
    string CorrelationId);

/// <summary>
/// One access to a FAC document, allowed or refused (CRMS-LR-016 §10 "log the download action", FAC-022, FAC-030):
/// who, through which channel, which facility and document, in what form, and when. Append-only; its own aggregate,
/// added through its own set, never edited.
/// </summary>
public class FacDocumentAccess : AggregateRoot
{
    public DateTime At { get; private set; }
    public FacStatementAudience Audience { get; private set; }
    public string ActorId { get; private set; } = string.Empty;
    public string? ActorName { get; private set; }
    /// <summary>The FAC the caller said it was acting for (portal), as given.</summary>
    public string? FacId { get; private set; }
    public string? CaseReference { get; private set; }
    public Guid? FacilityId { get; private set; }
    public Guid? StatementId { get; private set; }
    public string? StatementReference { get; private set; }
    public FacDocumentKind? Kind { get; private set; }
    public FacDocumentFormat Format { get; private set; }
    /// <summary>ISSUE (produce a statement), REPLAY (read an issued one again) or DOWNLOAD (a file).</summary>
    public string Action { get; private set; } = string.Empty;
    public FacDocumentAccessOutcome Outcome { get; private set; }
    public string? Reason { get; private set; }
    public int? ProjectionVersion { get; private set; }
    public long? ByteCount { get; private set; }

    private FacDocumentAccess() { }

    public static FacDocumentAccess Log(DateTime at, FacStatementAudience audience, string? actorId, string? actorName, string? facId,
        string? caseReference, Guid? facilityId, FacStatement? statement, FacDocumentKind? kind, FacDocumentFormat format, string action,
        FacDocumentAccessOutcome outcome, string? reason, long? byteCount = null) => new()
    {
        At = at,
        Audience = audience,
        ActorId = Cut(actorId, 100) ?? "unknown",
        ActorName = Cut(actorName, 200),
        FacId = Cut(facId, 100),
        CaseReference = Cut(caseReference, 80),
        FacilityId = facilityId ?? statement?.FacilityId,
        StatementId = statement?.Id,
        StatementReference = statement?.Reference,
        Kind = kind ?? statement?.Kind,
        Format = format,
        Action = action,
        Outcome = outcome,
        Reason = Cut(reason, 500),
        ProjectionVersion = statement?.ProjectionVersion,
        ByteCount = byteCount,
    };

    private static string? Cut(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length > max ? value.Trim()[..max] : value.Trim();
}
