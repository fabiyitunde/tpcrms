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

    /// <summary>The highest core banking transaction the mirror held when the figures were read.</summary>
    public void SetSourceWatermark(long? sourceWatermark) => SourceWatermark = sourceWatermark;

    /// <summary>Records the counts, totals and checks from the tally of every row, and closes the snapshot. Called once.</summary>
    public void Complete(PortfolioTally tally, IEnumerable<PortfolioSnapshotCheck> checks, DateTime completedAt)
    {
        if (Status != PortfolioSnapshotStatus.Building)
            throw new InvalidOperationException("Only a snapshot being built can be completed.");
        FacilityCount = tally.FacilityCount;
        IncludedCount = tally.Count(PortfolioExposureStatus.Included);
        NotDrawnCount = tally.Count(PortfolioExposureStatus.NotDrawn);
        ClosedCount = tally.Count(PortfolioExposureStatus.Closed);
        HeldCount = tally.Count(PortfolioExposureStatus.HeldUncertified);
        UnavailableCount = tally.Count(PortfolioExposureStatus.Unavailable);
        StaleCount = tally.StaleCount;
        MismatchCount = tally.MismatchCount;
        ContentHash = tally.ContentHash;
        ProjectionSetHash = tally.ProjectionSetHash;
        ProjectionWatermark = tally.ProjectionWatermark;
        foreach (var t in tally.Totals()) { t.Attach(Id); _totals.Add(t); }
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

    /// <summary>One currency's totals over these rows: what a filtered page adds up, by the same rules as the snapshot.</summary>
    public static PortfolioSnapshotTotal Create(string currency, IEnumerable<FacilityRiskSnapshot> rows,
        IEnumerable<PortfolioRecoverySnapshot> recovery, IReadOnlyList<int> parThresholds, decimal unattributedUnapplied)
    {
        var tally = new PortfolioTally(parThresholds);
        foreach (var r in rows.Where(r => r.Currency == currency)) tally.Add(r);
        foreach (var r in recovery.Where(r => r.Currency == currency)) tally.Add(r);
        tally.AddUnapplied(currency, unattributedUnapplied);
        return tally.Totals().FirstOrDefault(t => t.Currency == currency) ?? Empty(currency, parThresholds);
    }

    internal static PortfolioSnapshotTotal Empty(string currency, IReadOnlyList<int> thresholds) => new()
    {
        Currency = currency,
        ParJson = JsonSerializer.Serialize(thresholds.Distinct().OrderBy(t => t).Select(t => new PortfolioParJson(t, 0, 0, null))),
    };

    internal static PortfolioSnapshotTotal From(PortfolioTally.Sums s, IReadOnlyList<PortfolioParFigure> par) => new()
    {
        Currency = s.Currency,
        FacilityCount = s.Facilities,
        BorrowerCount = s.Borrowers.Count,
        ApprovedLimit = s.ApprovedLimit,
        DrawnPrincipal = s.Drawn,
        UndrawnCommitment = s.Undrawn,
        OutstandingPrincipal = s.Outstanding,
        InterestOutstanding = s.Interest,
        ChargesOutstanding = s.Charges,
        TotalObligation = s.Obligation,
        AmountDue = s.Due,
        AmountOverdue = s.Overdue,
        ArrearsFacilityCount = s.InArrears,
        ContingentUnassigned = s.Contingent,
        StaleOutstandingPrincipal = s.StaleOutstanding,
        ParJson = JsonSerializer.Serialize(par.Select(p => new PortfolioParJson(p.Threshold, p.Numerator, p.Denominator, p.Ratio))),
        NetRecoveredInPeriod = s.Net,
        CashRecoveredInPeriod = s.Cash,
        DebitRecoveredInPeriod = s.Debit,
        GrainRecoveredInPeriod = s.Grain,
        ReversedInPeriod = s.Reversed,
        WrittenOffInPeriod = s.WrittenOff,
        PendingRecovery = s.Pending,
        UnappliedCash = s.Unapplied,
    };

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

/// <summary>
/// Adds a snapshot up one row at a time (CRMS-LR-017 §17): the counts, the per-currency totals with PAR at each threshold, and the
/// hashes, without holding every row in memory. The same rules as <see cref="PortfolioSnapshotTotal.Create"/>, which uses it.
/// </summary>
public sealed class PortfolioTally
{
    public sealed class Sums
    {
        public string Currency = "NGN";
        public int Facilities, InArrears;
        public decimal ApprovedLimit, Drawn, Undrawn, Outstanding, Interest, Charges, Obligation, Due, Overdue, Contingent, StaleOutstanding;
        public decimal ParDenominator;
        public readonly Dictionary<int, decimal> ParNumerator = [];
        public decimal Net, Cash, Debit, Grain, Reversed, WrittenOff, Pending, Unapplied;
        public readonly HashSet<string> Borrowers = new(StringComparer.Ordinal);
    }

    private readonly IReadOnlyList<int> _thresholds;
    private readonly Dictionary<string, Sums> _byCurrency = new(StringComparer.Ordinal);
    private readonly Dictionary<PortfolioExposureStatus, int> _counts = [];
    private readonly List<string> _rowHashes = [];
    private readonly List<string> _projectionKeys = [];

    public PortfolioTally(IReadOnlyList<int> parThresholds) => _thresholds = parThresholds.Distinct().OrderBy(t => t).ToList();

    public int FacilityCount { get; private set; }
    public int StaleCount { get; private set; }
    public int MismatchCount { get; private set; }
    public DateTime? ProjectionWatermark { get; private set; }

    public int Count(PortfolioExposureStatus status) => _counts.GetValueOrDefault(status);

    private Sums For(string currency)
    {
        if (!_byCurrency.TryGetValue(currency, out var s))
            _byCurrency[currency] = s = new Sums { Currency = currency };
        return s;
    }

    public void Add(FacilityRiskSnapshot r)
    {
        FacilityCount++;
        _counts[r.ExposureStatus] = _counts.GetValueOrDefault(r.ExposureStatus) + 1;
        if (r.IsStale) StaleCount++;
        if (r.SourceReconciliationStatus == Enums.ServicingReconciliationStatus.Mismatch || r.OpenExceptionCount > 0) MismatchCount++;
        if (r.ProjectionAsOf is { } at && (ProjectionWatermark is null || at > ProjectionWatermark)) ProjectionWatermark = at;
        _rowHashes.Add($"{r.FacilityId}:{r.RowHash}");
        _projectionKeys.Add($"{r.FacilityId}:{r.ProjectionId}:{r.ProjectionVersion}");

        var s = For(r.Currency);
        s.Contingent += r.ContingentUnassigned ?? 0m;
        if (!r.InTotals) return;
        s.Facilities++;
        s.Borrowers.Add(PortfolioSnapshotTotal.BorrowerKey(r));
        s.ApprovedLimit += r.ApprovedLimit;
        s.Drawn += r.DrawnPrincipal ?? 0m;
        s.Undrawn += r.UndrawnCommitment ?? 0m;
        s.Outstanding += r.OutstandingPrincipal ?? 0m;
        s.Interest += r.InterestOutstanding ?? 0m;
        s.Charges += r.ChargesOutstanding ?? 0m;
        s.Obligation += r.TotalObligation ?? 0m;
        s.Due += r.AmountDue ?? 0m;
        s.Overdue += r.AmountOverdue ?? 0m;
        if (r.DaysPastDue > 0) s.InArrears++;
        if (r.IsStale) s.StaleOutstanding += r.OutstandingPrincipal ?? 0m;
        if (r.ParEligible)
        {
            var principal = r.OutstandingPrincipal!.Value;
            s.ParDenominator += principal;
            foreach (var t in _thresholds.Where(t => (r.DaysPastDue ?? 0) > t))
                s.ParNumerator[t] = s.ParNumerator.GetValueOrDefault(t) + principal;
        }
    }

    public void Add(PortfolioRecoverySnapshot r)
    {
        var s = For(r.Currency);
        s.Net += r.NetRecovered;
        s.Cash += r.CashRecovered;
        s.Debit += r.DebitRecovered;
        s.Grain += r.GrainRecovered;
        s.Reversed += r.ReversedRecoveries;
        s.WrittenOff += r.WrittenOff;
        s.Pending += r.PendingAmount;
        s.Unapplied += r.UnappliedAmount;
    }

    /// <summary>Cash in suspense that names no facility yet.</summary>
    public void AddUnapplied(string currency, decimal amount)
    {
        if (amount != 0) For(currency).Unapplied += amount;
    }

    public IReadOnlyList<PortfolioSnapshotTotal> Totals() => _byCurrency.Values.OrderBy(s => s.Currency, StringComparer.Ordinal)
        .Select(s => PortfolioSnapshotTotal.From(s, _thresholds.Select(t =>
        {
            var n = s.ParNumerator.GetValueOrDefault(t);
            return new PortfolioParFigure(t, n, s.ParDenominator,
                s.ParDenominator > 0 ? Math.Round(n / s.ParDenominator * 100m, 4, MidpointRounding.ToEven) : null);
        }).ToList())).ToList();

    public string ContentHash => Hash(_rowHashes);
    public string ProjectionSetHash => Hash(_projectionKeys);

    private static string Hash(IEnumerable<string> lines) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines.Order(StringComparer.Ordinal))))).ToLowerInvariant();
}
