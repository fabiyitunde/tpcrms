using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Portfolio;

// What the portfolio pages and API return (CRMS-LR-017 §14). Every answer names the snapshot it comes from, its as-of date, when
// its figures were read and from where, and whether it reconciled: a figure is never shown without where it came from.

/// <summary>The filters a page or API call sends (§10). Blank means no filter.</summary>
public sealed record PortfolioFilterInput(
    string? Programme = null,
    string? ProductCode = null,
    string? State = null,
    string? Lga = null,
    string? Region = null,
    Guid? BranchId = null,
    string? Season = null,
    string? Currency = null,
    string? ArrearsBucket = null,
    FacilityBorrowerType? BorrowerType = null,
    string? Borrower = null,
    CreditFacilityStatus? FacilityStatus = null,
    PortfolioExposureStatus? ExposureStatus = null,
    string? Reconciliation = null,
    FacilityTrack? Track = null,
    string? Commodity = null,
    PortfolioRecoveryChannel? Channel = null,
    DateOnly? AsOf = null,
    string? Branch = null)
{
    public static readonly PortfolioFilterInput None = new();

    public PortfolioRowFilter ToRowFilter(IReadOnlyCollection<string>? allowed) => new(
        allowed, T(Programme) is { } p ? PortfolioAccess.ProgrammeKey(p) : null, T(ProductCode), T(State), T(Lga), T(Region), BranchId, T(Season),
        T(Currency)?.ToUpperInvariant(), T(ArrearsBucket), BorrowerType, T(Borrower), FacilityStatus, ExposureStatus, T(Reconciliation), Track, T(Commodity),
        BranchName: T(Branch));

    private static string? T(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}

/// <summary>Where a figure comes from and how fresh it is (§11, §12, PORT-024, DOD-10).</summary>
public sealed record PortfolioProvenanceDto(
    Guid SnapshotId,
    string SnapshotReference,
    DateOnly AsOfDate,
    int RestatementVersion,
    DateTime ExtractedAt,
    long? SourceWatermark,
    DateTime? ProjectionWatermark,
    string PolicyVersion,
    string ReconciliationStatus,
    string Source,
    bool IsStale,
    IReadOnlyList<string> Warnings);

public sealed record PortfolioParDto(string Label, int Threshold, decimal Numerator, decimal Denominator, decimal? Ratio);

/// <summary>One currency's figures. Two currencies are never added together (PORT-022).</summary>
public sealed record PortfolioCurrencyFiguresDto(
    string Currency,
    int Facilities,
    int Borrowers,
    decimal ApprovedLimit,
    decimal DrawnPrincipal,
    decimal UndrawnCommitment,
    decimal OutstandingPrincipal,
    decimal InterestOutstanding,
    decimal ChargesOutstanding,
    decimal TotalObligation,
    decimal AmountDue,
    decimal AmountOverdue,
    int FacilitiesInArrears,
    decimal ContingentUnassigned,
    decimal StaleOutstandingPrincipal,
    IReadOnlyList<PortfolioParDto> Par);

/// <summary>Module A: the executive overview.</summary>
public sealed record PortfolioSummaryDto(
    PortfolioProvenanceDto Provenance,
    int TotalFacilities,
    int IncludedFacilities,
    int NotDrawnFacilities,
    int ClosedFacilities,
    int HeldUncertifiedFacilities,
    int UnavailableFacilities,
    int StaleFacilities,
    int MismatchFacilities,
    IReadOnlyList<PortfolioCurrencyFiguresDto> ByCurrency,
    IReadOnlyList<PortfolioRecoveryTotalsDto> RecoveryByCurrency,
    IReadOnlyList<PortfolioCheckDto> Checks,
    int OpenExceptions);

public sealed record PortfolioCheckDto(string Name, string Against, string Expected, string Actual, string Status, string Detail);

/// <summary>A group in a breakdown (Module B programme, Module C geography, Module D band).</summary>
public sealed record PortfolioGroupDto(string Key, string Label, PortfolioCurrencyFiguresDto Figures);

public sealed record PortfolioBreakdownDto(PortfolioProvenanceDto Provenance, string Dimension, IReadOnlyList<PortfolioGroupDto> Groups);

/// <summary>Module D: the ageing table, and the loans approaching their next repayment date (P-PHASE-2).</summary>
public sealed record PortfolioAgeingDto(
    PortfolioProvenanceDto Provenance,
    IReadOnlyList<PortfolioAgeingRowDto> Bands,
    IReadOnlyList<PortfolioParByCurrencyDto> Par,
    IReadOnlyList<PortfolioFacilityRiskDto> ApproachingDue,
    int ApproachingWithinDays);

public sealed record PortfolioAgeingRowDto(string Code, string Label, string Currency, int Facilities, decimal OutstandingPrincipal, decimal AmountOverdue,
    decimal TotalObligation);

public sealed record PortfolioParByCurrencyDto(string Currency, IReadOnlyList<PortfolioParDto> Par);

/// <summary>Recovered in the snapshot's period, one currency (§7).</summary>
public sealed record PortfolioRecoveryTotalsDto(
    string Currency,
    string Period,
    decimal Cash,
    decimal Debit,
    decimal Grain,
    decimal Unattributed,
    decimal MixedComponents,
    decimal Reversed,
    decimal NetRecovered,
    decimal WrittenOff,
    decimal Principal,
    decimal Interest,
    decimal Charges,
    decimal Pending,
    decimal Unapplied,
    decimal? CollectionEfficiency,
    decimal? RecoveryRate,
    string RecoveryRateBasis);

/// <summary>Module E: recovery performance, with its metrics (§8).</summary>
public sealed record PortfolioRecoveryDto(
    PortfolioProvenanceDto Provenance,
    IReadOnlyList<PortfolioRecoveryTotalsDto> ByCurrency,
    IReadOnlyList<PortfolioRecoveryGroupDto> ByDimension,
    string Dimension,
    PortfolioCureDto? Cure,
    IReadOnlyList<PortfolioRollRateDto> RollRates,
    IReadOnlyList<PortfolioRecoveryTrendPointDto> Trend);

public sealed record PortfolioRecoveryGroupDto(string Key, string Currency, decimal Cash, decimal Debit, decimal Grain, decimal Unattributed, decimal Reversed,
    decimal NetRecovered, decimal WrittenOff, decimal Pending, decimal Unapplied);

/// <summary>Facilities exiting arrears ÷ facilities in arrears at the start of the period × 100 (§8).</summary>
public sealed record PortfolioCureDto(string FromSnapshot, DateOnly FromAsOf, int InArrearsAtStart, int Cured, decimal? CureRate);

/// <summary>How many facilities moved from one band at the period start to another now (§8 roll rate).</summary>
public sealed record PortfolioRollRateDto(string FromBand, string ToBand, int Facilities, decimal? ShareOfFromBand);

public sealed record PortfolioRecoveryTrendPointDto(DateOnly AsOf, string Period, string Currency, decimal NetRecovered, decimal Cash, decimal Debit,
    decimal Grain, decimal Reversed, decimal WrittenOff);

/// <summary>Module F: the largest exposures and their share (§9).</summary>
public sealed record PortfolioConcentrationDto(PortfolioProvenanceDto Provenance, IReadOnlyList<PortfolioConcentrationRowDto> Borrowers,
    IReadOnlyList<PortfolioConcentrationRowDto> Facilities, IReadOnlyList<PortfolioCurrencyShareDto> TopShares);

public sealed record PortfolioConcentrationRowDto(int Rank, string Key, string Name, string? BorrowerId, string Programme, string Currency, int Facilities,
    decimal OutstandingPrincipal, decimal TotalObligation, decimal? SharePercent);

public sealed record PortfolioCurrencyShareDto(string Currency, decimal PortfolioOutstanding, decimal Top10Share, decimal Top20Share);

/// <summary>One facility's row: the drill-down (§10), masked to the reader.</summary>
public sealed record PortfolioFacilityRiskDto(
    Guid FacilityId,
    string FacilityReference,
    string Track,
    string Programme,
    string? ProductCode,
    string? Season,
    string? State,
    string? Lga,
    string? Region,
    string? BranchName,
    string? Commodity,
    string BorrowerName,
    string? BorrowerId,
    string BorrowerType,
    string LegalBorrowerBasis,
    string Currency,
    string FacilityStatus,
    string ExposureStatus,
    string OpeningStatus,
    decimal ApprovedLimit,
    decimal? DrawnPrincipal,
    decimal? UndrawnCommitment,
    decimal? OutstandingPrincipal,
    decimal? InterestOutstanding,
    decimal? ChargesOutstanding,
    decimal? TotalObligation,
    decimal? AmountDue,
    decimal? AmountOverdue,
    decimal? ContingentUnassigned,
    int? DaysPastDue,
    string? ArrearsBucket,
    string? RiskClassification,
    bool InGrace,
    DateOnly? OldestUnpaidDueDate,
    DateOnly? EffectiveDueDate,
    DateOnly? NextDueDate,
    decimal? NextDueAmount,
    DateOnly? MaturityDate,
    long? CbsLoanId,
    int? ProjectionVersion,
    DateTime? FiguresReadAt,
    string? SourceReconciliation,
    int OpenExceptions,
    bool IsStale);

public sealed record PortfolioFacilityPageDto(PortfolioProvenanceDto Provenance, IReadOnlyList<PortfolioFacilityRiskDto> Rows, int Total, int Page, int PageSize);

/// <summary>One facility: its row now, its history across snapshots, its recoveries and its open case (PORT-029).</summary>
public sealed record PortfolioFacilityDetailDto(PortfolioProvenanceDto Provenance, PortfolioFacilityRiskDto Current,
    IReadOnlyList<PortfolioFacilityRiskDto> History, IReadOnlyList<PortfolioRecoveryGroupDto> Recovery, RecoveryCaseDto? OpenCase);

/// <summary>Module H: the reconciliation exceptions, live from the one exception register, with the snapshot's own checks.</summary>
public sealed record PortfolioExceptionsDto(
    PortfolioProvenanceDto? Provenance,
    DateTime ReadAt,
    IReadOnlyList<PortfolioExceptionDto> Exceptions,
    IReadOnlyList<PortfolioCheckDto> SnapshotChecks,
    int StaleFacilities,
    int UnavailableFacilities,
    decimal UnappliedCash,
    IReadOnlyList<string> PostingsMissingFromMirror);

public sealed record PortfolioExceptionDto(Guid Id, Guid FacilityId, string FacilityReference, string Programme, string Type, string Severity, string Expected,
    string Actual, string Detail, DateTime FirstSeenAt, DateTime LastSeenAt, int Occurrences);

/// <summary>Module I: monthly and seasonal movement, from the snapshots taken.</summary>
public sealed record PortfolioTrendsDto(IReadOnlyList<PortfolioTrendPointDto> Monthly, IReadOnlyList<PortfolioSeasonDto> Seasonal);

public sealed record PortfolioTrendPointDto(DateOnly AsOf, string SnapshotReference, string Currency, int Facilities, decimal DrawnPrincipal,
    decimal OutstandingPrincipal, decimal AmountOverdue, decimal? Par30, decimal? Par90, decimal NetRecoveredInPeriod, string ReconciliationStatus);

public sealed record PortfolioSeasonDto(string Season, string Currency, int Facilities, decimal ApprovedLimit, decimal DrawnPrincipal, decimal OutstandingPrincipal,
    decimal AmountOverdue, decimal LifetimeNetRecovered);

public sealed record PortfolioSnapshotDto(
    Guid Id,
    string Reference,
    DateOnly AsOfDate,
    int RestatementVersion,
    string Status,
    string ReconciliationStatus,
    string Trigger,
    DateTime ExtractedAt,
    DateTime? CompletedAt,
    long? SourceWatermark,
    DateTime? ProjectionWatermark,
    string ProjectionSetHash,
    string PolicyVersion,
    string ContentHash,
    int Facilities,
    int Held,
    int Unavailable,
    int Stale,
    int Mismatch,
    string BuiltBy,
    string? RestatementReason,
    Guid? SupersededBy,
    string? Error);

/// <summary>Whether a snapshot, built again from the inputs it recorded, gives the same figures (PORT-028).</summary>
public sealed record PortfolioReplayDto(string SnapshotReference, bool Same, string StoredHash, string ReplayedHash, int Facilities,
    IReadOnlyList<string> Differences);

public sealed record RecoveryCaseDto(
    Guid Id,
    string CaseReference,
    Guid FacilityId,
    string FacilityReference,
    string Programme,
    string BorrowerName,
    string? BorrowerId,
    string Status,
    string Priority,
    string? AssignedOfficer,
    Guid? AssignedOfficerUserId,
    DateTime OpenedAt,
    string OpenedBy,
    DateTime LastActionAt,
    DateOnly? NextActionDate,
    string? NextAction,
    int AgeDays,
    int? DaysPastDueAtOpening,
    int? DaysPastDueNow,
    string? EscalationReason,
    string? ClosureReference,
    IReadOnlyList<RecoveryCaseActionDto> Actions);

public sealed record RecoveryCaseActionDto(int Sequence, string Type, string Note, DateOnly? NextActionDate, string Actor, DateTime At);

public sealed record PortfolioExportDto(Guid Id, string Reference, string Kind, string Format, string SnapshotReference, string Status, DateTime RequestedAt,
    DateTime? CompletedAt, int? Rows, string? FileName, string? Sha256, bool Masked, string? Error);

public sealed record PortfolioExportFileDto(string FileName, string ContentType, byte[] Content, string Sha256);

public sealed record PortfolioAccessGrantDto(Guid Id, Guid UserId, string UserName, string Programme, string Reason, string GrantedBy, DateTime GrantedAt,
    bool Active, string? RevokedBy, DateTime? RevokedAt);

public sealed record PortfolioAuditDto(DateTime Timestamp, string Action, string ReportReference, string Actor, string Outcome, string? Filters,
    string? SnapshotReference, int? Rows, string? FileSha256, string? Detail);

/// <summary>What one person may do here, for the page to show or hide its controls.</summary>
public sealed record PortfolioScopeDto(bool Enabled, bool CanView, bool AllProgrammes, IReadOnlyList<string> Programmes, bool CanExport, bool Unmasked,
    bool CanManageSnapshots, bool CanRestate, bool CanManageCases, bool CanWorkCases, bool CanManageGrants);

/// <summary>One attribute message from the portal, as received (P-FEED).</summary>
public sealed record PortfolioAttributeMessage(
    string MessageId,
    long Sequence,
    Guid? FacilityId,
    string? FacilityReference,
    string? FacId,
    string? Programme,
    string? Season,
    string? State,
    string? Lga,
    IReadOnlyList<string>? Crops,
    IReadOnlyList<string>? EopIds,
    decimal? ApprovedEopValue,
    decimal? AssignedEopValue,
    string? Currency,
    DateTime? OccurredAt);

public sealed record PortfolioAttributeResultDto(string MessageId, bool Duplicate, string Outcome, string? FacilityReference, DateTime ReceivedAt);

public sealed record PortfolioAttributeDto(string MessageId, long Sequence, string FacilityReference, string? FacId, string? Programme, string? Season,
    string? State, string? Lga, string? Crops, string? EopIds, decimal? ApprovedEopValue, decimal? AssignedEopValue, decimal? UnassignedEopValue,
    string Outcome, DateTime ReceivedAt);
