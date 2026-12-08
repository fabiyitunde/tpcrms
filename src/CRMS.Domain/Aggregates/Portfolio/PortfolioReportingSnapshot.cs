using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Portfolio;

/// <summary>
/// One portfolio reporting snapshot (CRMS-LR-017 §11, §13 PortfolioReportingSnapshot, P-SNAP): the whole portfolio on one as-of date,
/// built from the repayment module's projection (LR-005) and the core banking mirror, with what it was built from, the policy it
/// applied, and whether it reconciled. Once complete it is never edited: a corrected figure for the same as-of date is a restatement,
/// a new snapshot with the next <see cref="RestatementVersion"/> that supersedes this one, which keeps its rows. The database holds
/// one snapshot per (as-of date, restatement version).
/// </summary>
public class PortfolioReportingSnapshot : AggregateRoot
{
    public string SnapshotReference { get; private set; } = string.Empty;
    public DateOnly AsOfDate { get; private set; }
    public int RestatementVersion { get; private set; }
    public Guid? SupersedesSnapshotId { get; private set; }
    public Guid? SupersededBySnapshotId { get; private set; }
    public string? RestatementReason { get; private set; }
    public PortfolioSnapshotTrigger Trigger { get; private set; }
    public PortfolioSnapshotStatus Status { get; private set; }
    public PortfolioReconciliationStatus ReconciliationStatus { get; private set; }

    /// <summary>When the figures were read (the data extraction timestamp).</summary>
    public DateTime ExtractedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    /// <summary>The highest core banking transaction id the CRMS had mirrored: the source watermark.</summary>
    public long? SourceWatermark { get; private set; }
    /// <summary>The newest balance read any row is built on.</summary>
    public DateTime? ProjectionWatermark { get; private set; }
    /// <summary>SHA-256 of every row's projection id and version: which projection versions the snapshot is built on.</summary>
    public string ProjectionSetHash { get; private set; } = string.Empty;
    /// <summary>The policy settings and the version of each that applied.</summary>
    public string PolicyVersion { get; private set; } = string.Empty;
    /// <summary>The policy values themselves, so a replay applies exactly these.</summary>
    public string PolicyJson { get; private set; } = string.Empty;

    public int FacilityCount { get; private set; }
    public int IncludedCount { get; private set; }
    public int NotDrawnCount { get; private set; }
    public int ClosedCount { get; private set; }
    public int HeldCount { get; private set; }
    public int UnavailableCount { get; private set; }
    public int StaleCount { get; private set; }
    public int MismatchCount { get; private set; }
    /// <summary>SHA-256 over every facility row's hash, in facility order: two builds from the same inputs give the same value.</summary>
    public string ContentHash { get; private set; } = string.Empty;

    public Guid? BuiltByUserId { get; private set; }
    public string BuiltByName { get; private set; } = string.Empty;
    public string? Error { get; private set; }

    private readonly List<PortfolioSnapshotTotal> _totals = [];
    /// <summary>The totals, one row per currency: two currencies are never added (PORT-022).</summary>
    public IReadOnlyList<PortfolioSnapshotTotal> Totals => _totals.AsReadOnly();

    private readonly List<PortfolioSnapshotCheck> _checks = [];
    /// <summary>Each reconciliation the snapshot ran against LR-005 and LR-013 (§12).</summary>
    public IReadOnlyList<PortfolioSnapshotCheck> Checks => _checks.AsReadOnly();

    private PortfolioReportingSnapshot() { }

    public static PortfolioReportingSnapshot Start(DateOnly asOf, int restatementVersion, PortfolioSnapshotTrigger trigger, DateTime extractedAt,
        Guid? supersedes, string? reason, Guid? userId, string userName, PortfolioPolicy policy) => new()
    {
        SnapshotReference = $"PS-{asOf:yyyyMMdd}-{restatementVersion}",
        AsOfDate = asOf,
        RestatementVersion = restatementVersion,
        SupersedesSnapshotId = supersedes,
        RestatementReason = Cap(reason, 1000),
        Trigger = trigger,
        Status = PortfolioSnapshotStatus.Building,
        ReconciliationStatus = PortfolioReconciliationStatus.Clean,
        ExtractedAt = extractedAt,
        BuiltByUserId = userId,
        BuiltByName = Cap(userName, 200) ?? "",
        PolicyVersion = Cap(policy.Versions, 1000) ?? "",
        PolicyJson = PortfolioPolicyJson.Write(policy),
    };

    public void SetWatermarks(long? sourceWatermark, DateTime? projectionWatermark, string projectionSetHash)
    {
        SourceWatermark = sourceWatermark;
        ProjectionWatermark = projectionWatermark;
        ProjectionSetHash = projectionSetHash;
    }

    /// <summary>Records the totals and checks and closes the snapshot. Called once.</summary>
    public void Complete(IEnumerable<FacilityRiskSnapshot> rows, IEnumerable<PortfolioSnapshotTotal> totals, IEnumerable<PortfolioSnapshotCheck> checks,
        DateTime completedAt)
    {
        if (Status != PortfolioSnapshotStatus.Building)
            throw new InvalidOperationException("Only a snapshot being built can be completed.");
        var list = rows.ToList();
        FacilityCount = list.Count;
        IncludedCount = list.Count(r => r.ExposureStatus == PortfolioExposureStatus.Included);
        NotDrawnCount = list.Count(r => r.ExposureStatus == PortfolioExposureStatus.NotDrawn);
        ClosedCount = list.Count(r => r.ExposureStatus == PortfolioExposureStatus.Closed);
        HeldCount = list.Count(r => r.ExposureStatus == PortfolioExposureStatus.HeldUncertified);
        UnavailableCount = list.Count(r => r.ExposureStatus == PortfolioExposureStatus.Unavailable);
        StaleCount = list.Count(r => r.IsStale);
        MismatchCount = list.Count(r => r.SourceReconciliationStatus == Enums.ServicingReconciliationStatus.Mismatch || r.OpenExceptionCount > 0);
        ContentHash = HashOf(list);
        foreach (var t in totals) { t.Attach(Id); _totals.Add(t); }
        foreach (var c in checks) { c.Attach(Id); _checks.Add(c); }

        ReconciliationStatus =
            MismatchCount > 0 || _checks.Any(c => c.Status == PortfolioCheckStatus.Failed) ? PortfolioReconciliationStatus.Mismatch
            : UnavailableCount > 0 ? PortfolioReconciliationStatus.Partial
            : StaleCount > 0 ? PortfolioReconciliationStatus.Stale
            : PortfolioReconciliationStatus.Clean;
        Status = PortfolioSnapshotStatus.Complete;
        CompletedAt = completedAt;
    }

    public void Fail(string error, DateTime at)
    {
        if (Status != PortfolioSnapshotStatus.Building) return;
        Status = PortfolioSnapshotStatus.Failed;
        Error = Cap(error, 2000);
        CompletedAt = at;
    }

    /// <summary>A restatement for the same as-of date is complete: this one stays, as it was, marked as replaced.</summary>
    public void SupersedeBy(Guid restatementId)
    {
        if (Status != PortfolioSnapshotStatus.Complete)
            throw new InvalidOperationException("Only a complete snapshot can be superseded.");
        Status = PortfolioSnapshotStatus.Superseded;
        SupersededBySnapshotId = restatementId;
    }

    public static string HashOf(IEnumerable<FacilityRiskSnapshot> rows) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
            rows.OrderBy(r => r.FacilityId).Select(r => $"{r.FacilityId}:{r.RowHash}"))))).ToLowerInvariant();

    public static string ProjectionHashOf(IEnumerable<FacilityRiskSnapshot> rows) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
            rows.OrderBy(r => r.FacilityId).Select(r => $"{r.FacilityId}:{r.ProjectionId}:{r.ProjectionVersion}"))))).ToLowerInvariant();

    private static string? Cap(string? v, int max) => v is null || v.Length <= max ? v : v[..max];
}

/// <summary>One currency's totals in a snapshot. Money is never added across currencies (PORT-022).</summary>
public class PortfolioSnapshotTotal
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid PortfolioSnapshotId { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public int FacilityCount { get; private set; }
    public int BorrowerCount { get; private set; }
    public decimal ApprovedLimit { get; private set; }
    public decimal DrawnPrincipal { get; private set; }
    public decimal UndrawnCommitment { get; private set; }
    public decimal OutstandingPrincipal { get; private set; }
    public decimal InterestOutstanding { get; private set; }
    public decimal ChargesOutstanding { get; private set; }
    public decimal TotalObligation { get; private set; }
    public decimal AmountDue { get; private set; }
    public decimal AmountOverdue { get; private set; }
    public int ArrearsFacilityCount { get; private set; }
    public decimal ContingentUnassigned { get; private set; }
    /// <summary>Of the outstanding principal, what rests on figures older than the freshness limit.</summary>
    public decimal StaleOutstandingPrincipal { get; private set; }
    /// <summary>The PAR figures at each threshold, as JSON: the thresholds are a setting.</summary>
    public string ParJson { get; private set; } = "[]";
    public decimal NetRecoveredInPeriod { get; private set; }
    public decimal CashRecoveredInPeriod { get; private set; }
    public decimal DebitRecoveredInPeriod { get; private set; }
    public decimal GrainRecoveredInPeriod { get; private set; }
    public decimal ReversedInPeriod { get; private set; }
    public decimal WrittenOffInPeriod { get; private set; }
    public decimal PendingRecovery { get; private set; }
    /// <summary>Cash in suspense: what the facility rows carry plus what no facility is named for yet.</summary>
    public decimal UnappliedCash { get; private set; }

    private PortfolioSnapshotTotal() { }

    internal void Attach(Guid snapshotId) => PortfolioSnapshotId = snapshotId;

    public static PortfolioSnapshotTotal Create(string currency, IReadOnlyList<FacilityRiskSnapshot> rows,
        IReadOnlyList<PortfolioRecoverySnapshot> recovery, IReadOnlyList<int> parThresholds, decimal unattributedUnapplied)
    {
        var inTotals = rows.Where(r => r.InTotals).ToList();
        var eligible = rows.Where(r => r.ParEligible).Select(r => (r.OutstandingPrincipal!.Value, r.DaysPastDue ?? 0)).ToList();
        var par = parThresholds.Distinct().OrderBy(t => t).Select(t => PortfolioPar.Compute(eligible, t)).ToList();
        return new PortfolioSnapshotTotal
        {
            Currency = currency,
            FacilityCount = inTotals.Count,
            BorrowerCount = inTotals.Select(r => BorrowerKey(r)).Distinct().Count(),
            ApprovedLimit = inTotals.Sum(r => r.ApprovedLimit),
            DrawnPrincipal = inTotals.Sum(r => r.DrawnPrincipal ?? 0m),
            UndrawnCommitment = inTotals.Sum(r => r.UndrawnCommitment ?? 0m),
            OutstandingPrincipal = inTotals.Sum(r => r.OutstandingPrincipal ?? 0m),
            InterestOutstanding = inTotals.Sum(r => r.InterestOutstanding ?? 0m),
            ChargesOutstanding = inTotals.Sum(r => r.ChargesOutstanding ?? 0m),
            TotalObligation = inTotals.Sum(r => r.TotalObligation ?? 0m),
            AmountDue = inTotals.Sum(r => r.AmountDue ?? 0m),
            AmountOverdue = inTotals.Sum(r => r.AmountOverdue ?? 0m),
            ArrearsFacilityCount = inTotals.Count(r => r.DaysPastDue > 0),
            ContingentUnassigned = rows.Sum(r => r.ContingentUnassigned ?? 0m),
            StaleOutstandingPrincipal = inTotals.Where(r => r.IsStale).Sum(r => r.OutstandingPrincipal ?? 0m),
            ParJson = JsonSerializer.Serialize(par.Select(p => new PortfolioParJson(p.Threshold, p.Numerator, p.Denominator, p.Ratio))),
            NetRecoveredInPeriod = recovery.Sum(r => r.NetRecovered),
            CashRecoveredInPeriod = recovery.Sum(r => r.CashRecovered),
            DebitRecoveredInPeriod = recovery.Sum(r => r.DebitRecovered),
            GrainRecoveredInPeriod = recovery.Sum(r => r.GrainRecovered),
            ReversedInPeriod = recovery.Sum(r => r.ReversedRecoveries),
            WrittenOffInPeriod = recovery.Sum(r => r.WrittenOff),
            PendingRecovery = recovery.Sum(r => r.PendingAmount),
            UnappliedCash = recovery.Sum(r => r.UnappliedAmount) + unattributedUnapplied,
        };
    }

    public IReadOnlyList<PortfolioParFigure> Par =>
        (JsonSerializer.Deserialize<List<PortfolioParJson>>(ParJson) ?? [])
        .Select(p => new PortfolioParFigure(p.Threshold, p.Numerator, p.Denominator, p.Ratio)).ToList();

    /// <summary>Two facilities are the same borrower only when the same legal borrower id says so; a name alone never merges them.</summary>
    public static string BorrowerKey(FacilityRiskSnapshot r) =>
        string.IsNullOrWhiteSpace(r.BorrowerPartyId) ? $"facility:{r.FacilityId}" : $"{r.BorrowerType}:{r.BorrowerPartyId.Trim().ToUpperInvariant()}";
}

public sealed record PortfolioParJson(int Threshold, decimal Numerator, decimal Denominator, decimal? Ratio);

/// <summary>One reconciliation a snapshot ran (§12): what it expected, what it found, and whether they agree.</summary>
public class PortfolioSnapshotCheck
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid PortfolioSnapshotId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Against { get; private set; } = string.Empty;
    public string Expected { get; private set; } = string.Empty;
    public string Actual { get; private set; } = string.Empty;
    public PortfolioCheckStatus Status { get; private set; }
    public string Detail { get; private set; } = string.Empty;

    private PortfolioSnapshotCheck() { }

    internal void Attach(Guid snapshotId) => PortfolioSnapshotId = snapshotId;

    public static PortfolioSnapshotCheck Of(string name, string against, string expected, string actual, string detail, PortfolioCheckStatus? status = null) => new()
    {
        Name = name,
        Against = against,
        Expected = expected,
        Actual = actual,
        Status = status ?? (expected == actual ? PortfolioCheckStatus.Passed : PortfolioCheckStatus.Failed),
        Detail = detail.Length > 1000 ? detail[..1000] : detail,
    };

    public static string Money(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);
}

/// <summary>The policy as a snapshot stores it.</summary>
public static class PortfolioPolicyJson
{
    private sealed record Stored(List<PortfolioArrearsBand> Bands, List<int> ParThresholds, int GraceDays, PortfolioDueDateRule DueDateRule,
        int FreshnessHours, string GeographyBasis, string ParEligibility, string Versions);

    public static string Write(PortfolioPolicy p) => JsonSerializer.Serialize(new Stored([.. p.Bands], [.. p.ParThresholds], p.GraceDays,
        p.DueDateRule, p.FreshnessHours, p.GeographyBasis, p.ParEligibility, p.Versions));

    public static PortfolioPolicy Read(string json)
    {
        var s = JsonSerializer.Deserialize<Stored>(json)!;
        return new PortfolioPolicy(s.Bands, s.ParThresholds, s.GraceDays, s.DueDateRule, s.FreshnessHours, s.GeographyBasis, s.ParEligibility, s.Versions);
    }
}
