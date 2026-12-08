using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Application.Servicing.Historical;

/// <summary>One historical facility being onboarded (CRMS-LR-015): who it is, what kind of position, and where it is.</summary>
public record HistoricalOnboardingSummaryDto(
    Guid Id,
    string Reference,
    string Classification,
    string Status,
    string? StatusReason,
    string Track,
    Guid? SourceId,
    int Cycle,
    string? CaseReference,
    string? FacId,
    string? Programme,
    string? Season,
    string? EopReference,
    long? CbsLoanId,
    string? CbsLoanAccountNumber,
    string Currency,
    Guid? FacilityId,
    string? FacilityReference,
    DateOnly? CutoverDate,
    string? CertificationReference,
    DateTime? CertifiedAt,
    DateTime? ActivatedAt,
    DateTime UpdatedAt,
    int Revision)
{
    public static HistoricalOnboardingSummaryDto From(HistoricalFacilityOnboarding o) => new(
        o.Id, o.Reference, o.Classification.ToString(), o.Status.ToString(), o.StatusReason, o.Track.ToString(), o.SourceId, o.Cycle,
        o.CaseReference, o.FacId, o.Programme, o.Season, o.EopReference, o.CbsLoanId, o.CbsLoanAccountNumber, o.Currency, o.FacilityId,
        o.FacilityReference, o.CutoverDate, o.CertificationReference, o.CertifiedAt, o.ActivatedAt, o.UpdatedAt, o.Revision);
}

/// <summary>One source record's attribution in a snapshot: counted, excluded, after the cutover, held, a duplicate,
/// information only, or rejected, and why.</summary>
public record HistoricalAttributionDto(string SourceSystem, string SourceRecordId, string SourceType, string Component, decimal Amount,
    DateOnly? ValueDate, string Status, string? Reason, string? ReconciliationReference)
{
    public static HistoricalAttributionDto From(HistoricalSourceAttribution a) => new(a.SourceSystem, a.SourceRecordId, a.SourceType.ToString(),
        a.FinancialComponent.ToString(), a.Amount, a.ValueDate, a.AttributionStatus.ToString(), a.Reason, a.ReconciliationReference);
}

/// <summary>One reconstruction of the opening position at the cutover, with every figure and every attribution.</summary>
public record HistoricalSnapshotDto(
    Guid Id,
    int Version,
    DateOnly CutoverDate,
    long? Watermark,
    DateTime ReadAtUtc,
    string Currency,
    HistoricalOpeningFigures Figures,
    string ReconciliationStatus,
    int FindingCount,
    string? PackHash,
    string SnapshotHash,
    IReadOnlyList<HistoricalAttributionDto> Attributions)
{
    public static HistoricalSnapshotDto From(HistoricalFinancialSnapshot s) => new(s.Id, s.SnapshotVersion, s.CutoverDate, s.SourceWatermark,
        s.ReadAtUtc, s.Currency, s.Figures, s.ReconciliationStatus.ToString(), s.FindingCount, s.PackHash, s.SnapshotHash,
        s.Attributions.OrderBy(a => a.SourceSystem, StringComparer.Ordinal).ThenBy(a => a.SourceRecordId, StringComparer.Ordinal)
            .Select(HistoricalAttributionDto.From).ToList());
}

/// <summary>One exception in the register about the onboarding, and whether it stops certification.</summary>
public record HistoricalExceptionDto(Guid Id, string Type, string Status, string Severity, string Expected, string Actual, string Detail,
    string? SubjectKey, bool BlocksCertification, string Owner, DateTime FirstSeenAt, DateTime LastSeenAt)
{
    public static HistoricalExceptionDto From(ServicingReconciliationException x) => new(x.Id, x.ExceptionType.ToString(), x.Status.ToString(),
        x.Severity.ToString(), x.Expected, x.Actual, x.Detail, x.SubjectKey,
        x.Status == ServicingExceptionStatus.Open && HistoricalOnboardingSteps.BlocksCertification(x.ExceptionType), x.Owner, x.FirstSeenAt, x.LastSeenAt);
}

/// <summary>One IC/FC certification (H-REC): the snapshot and its hash, the figures, the IC and FC references and its status.</summary>
public record OpeningBalanceCertificationDto(
    Guid Id,
    string Reference,
    int CertificationVersion,
    string Status,
    Guid SnapshotId,
    int SnapshotVersion,
    string SnapshotHash,
    Guid ApprovalRequestId,
    string ApprovalReference,
    string FacilityReference,
    string? BorrowerId,
    string Currency,
    DateOnly CutoverDate,
    long? SourceWatermark,
    long? CbsLoanId,
    string? CbsLoanAccountNumber,
    decimal OpeningPrincipal,
    decimal PostedInterest,
    decimal? AccruedInterest,
    decimal Charges,
    decimal OpeningTotal,
    decimal Due,
    decimal Overdue,
    decimal UnappliedCash,
    string ReconciliationReference,
    string? IcApprovalReference,
    string? FcApprovalReference,
    string RequestedByName,
    DateTime RequestedAt,
    DateTime? CertifiedAt,
    DateTime? ActivatedAt,
    string? EndReason)
{
    public static OpeningBalanceCertificationDto From(OpeningBalanceCertification c) => new(c.Id, c.Reference, c.CertificationVersion,
        c.Status.ToString(), c.SnapshotId, c.SnapshotVersion, c.SnapshotHash, c.ApprovalRequestId, c.ApprovalReference, c.FacilityReference,
        c.BorrowerId, c.Currency, c.CutoverDate, c.SourceWatermark, c.CbsLoanId, c.CbsLoanAccountNumber, c.OpeningPrincipal, c.PostedInterest,
        c.AccruedInterest, c.Charges, c.OpeningTotal, c.Due, c.Overdue, c.UnappliedCash, c.ReconciliationReference, c.IcApprovalReference,
        c.FcApprovalReference, c.RequestedByName, c.RequestedAt, c.CertifiedAt, c.ActivatedAt, c.EndReason);
}

/// <summary>The portal's evidence pack as received.</summary>
public record HistoricalEvidencePackDto(Guid Id, string Source, string PackId, string FacId, string Programme, string Season, DateTime? CutoverAt,
    string PackHash, string BodySha256, string ReceivedVia, DateTime ReceivedAt, int RecordCount, int FilesKept, Guid? OnboardingId)
{
    public static HistoricalEvidencePackDto From(HistoricalEvidencePack p) => new(p.Id, p.Source, p.PackId, p.FacId, p.Programme, p.Season,
        p.CutoverAt, p.PackHash, p.BodySha256, p.ReceivedVia, p.ReceivedAt, p.Records.Count, p.Records.Count(r => r.FileStoragePath is not null),
        p.OnboardingId);
}

/// <summary>
/// Everything about one onboarding (the preview step): identity, the current snapshot with its figures and attributions, the
/// differences between core banking and the portal's evidence, the exceptions, the certifications and the evidence pack.
/// </summary>
public record HistoricalOnboardingDetailDto(
    HistoricalOnboardingSummaryDto Onboarding,
    HistoricalSnapshotDto? Snapshot,
    IReadOnlyList<HistoricalAttributionDto> Differences,
    IReadOnlyList<HistoricalExceptionDto> Exceptions,
    IReadOnlyList<OpeningBalanceCertificationDto> Certifications,
    HistoricalEvidencePackDto? EvidencePack);

public record HistoricalAuditDto(int Sequence, string Action, string Detail, string ActorName, DateTime At)
{
    public static HistoricalAuditDto From(HistoricalOnboardingAudit a) => new(a.Sequence, a.Action, a.Detail, a.ActorName, a.At);
}

/// <summary>What activation did: the facility the loan is now linked to, and whether this call or an earlier one did it.</summary>
public record HistoricalActivationResultDto(Guid OnboardingId, string Reference, Guid FacilityId, string FacilityReference, string FacilityStatus,
    string? OpeningBalanceStatus, long? CbsLoanId, DateTime? ActivatedAt, bool AlreadyActivated, bool ProjectionAvailable);

/// <summary>The CRMS's answer to an evidence pack.</summary>
/// <param name="Duplicate">The same pack (source and pack id, same content) was already received; nothing changed.</param>
public record HistoricalEvidencePackResultDto(string Source, string PackId, bool Duplicate, string PackHash, int Records, int AfterCutover,
    IReadOnlyList<string> Onboardings, IReadOnlyList<string> RecertificationNeeded);

/// <summary>
/// A historical facility's opening balance, as the portal may show it (CRMS-LR-015 H-PANEL, LR-016 FAC-R009). <c>status</c>:
/// UNDER_CERTIFICATION (nothing is final; no figure is given), CERTIFIED (certified on <c>certifiedOn</c>, with the figures),
/// or HISTORY_ONLY (programme history, no liability).
/// </summary>
public record PortalHistoricalOpeningDto(string Reference, string FacId, string? Programme, string? Season, string Status, bool Final,
    string? CaseReference, string? FacilityReference, DateOnly? CertifiedOn, DateOnly? CutoverDate, PortalOpeningBalancePayload? Opening);

/// <summary>One record of an evidence pack, as the portal sends it.</summary>
/// <param name="SourceRecordId">The portal's stable id for the record. With the pack's source, used once (H-DUP).</param>
/// <param name="RecordType">EOP, CREDIT_CASE, LOAN_BOOKING, SUPPLIER_PAYMENT, FINANCING_PAYMENT, TRANCHE, GRAIN_SETTLEMENT,
/// REPAYMENT or DISBURSEMENT.</param>
/// <param name="EvidenceHash">SHA-256 (64 hex) of the record's evidence file.</param>
/// <param name="Classification">The portal's pre-classification, if any: HFC-003 (legacy tranche hold) or HFC-006 (no booking).</param>
/// <param name="AfterCutover">The record was created after the cutover watermark: a new event, never an opening item.</param>
public record HistoricalEvidenceRecordInput(
    string SourceRecordId,
    string RecordType,
    decimal Amount,
    string? Currency,
    DateOnly? Date,
    string? CbsReference,
    string? Maker,
    string? Checker,
    string EvidenceHash,
    string? Classification = null,
    bool AfterCutover = false,
    string? FacId = null,
    string? Programme = null,
    string? Season = null,
    string? EopReference = null,
    string? CreditCaseReference = null,
    string? Purpose = null);

/// <summary>An evidence pack for one FAC and season, cut at the cutover.</summary>
/// <param name="Source">Who sent it (RHSHF-PORTAL).</param>
/// <param name="PackId">The portal's id for this version of the pack. With the source, used once.</param>
/// <param name="PackHash">SHA-256 of the records, as <see cref="HistoricalHashing.PackHash"/> defines it.</param>
public record HistoricalEvidencePackInput(
    string Source,
    string PackId,
    string FacId,
    string Programme,
    string Season,
    DateTime? CutoverAt,
    string PackHash,
    IReadOnlyList<HistoricalEvidenceRecordInput> Records);
