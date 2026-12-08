using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Portfolio;

/// <summary>
/// The dashboard modules A to I (CRMS-LR-017 §9) and their drill-down (§10), each read from one snapshot, filtered in the database and
/// limited to the reader's programmes, with borrower identifiers masked to the reader. Every answer carries the snapshot's provenance and
/// any freshness or reconciliation warning; none mixes figures from two snapshots, and none moves money or changes a balance.
/// </summary>
public class PortfolioQueryService
{
    public const string NoSnapshot = "No portfolio snapshot has been taken yet.";
    private const int ApproachingDays = 30;

    private readonly IPortfolioRepository _repo;
    private readonly PortfolioAccessService _access;

    public PortfolioQueryService(IPortfolioRepository repo, PortfolioAccessService access)
    {
        _repo = repo;
        _access = access;
    }

    private sealed record Context(PortfolioScope Scope, PortfolioReportingSnapshot Snapshot, PortfolioRowFilter Filter, PortfolioProvenanceDto Provenance,
        PortfolioPolicy Policy);

    private async Task<(Context? Ctx, string? Error)> OpenAsync(Guid userId, string userName, string report, PortfolioFilterInput filter, CancellationToken ct)
    {
        var (scope, error) = await _access.ForReadAsync(userId, userName, report, filter, ct);
        if (scope is null)
            return (null, error);
        var snapshot = await _repo.GetCurrentSnapshotAsync(filter.AsOf, ct);
        if (snapshot is null)
            return (null, filter.AsOf is { } d ? $"No portfolio snapshot was taken as of {d:dd/MM/yyyy}." : NoSnapshot);
        var ctx = new Context(scope, snapshot, filter.ToRowFilter(PortfolioAccessService.Allowed(scope)), Provenance(snapshot),
            PortfolioPolicyJson.Read(snapshot.PolicyJson));
        await _access.AuditAsync(report, PortfolioAuditAction.Viewed, userId, userName, filter, snapshot.SnapshotReference, "Shown", ct: ct);
        return (ctx, null);
    }

    /// <summary>Where the figures came from and what to be careful of (§11, §12, PORT-024, DOD-10).</summary>
    public PortfolioProvenanceDto Provenance(PortfolioReportingSnapshot s)
    {
        var warnings = new List<string>();
        var age = _access.BankToday.DayNumber - s.AsOfDate.DayNumber;
        if (age > 1)
            warnings.Add($"These figures are as of {s.AsOfDate:dd/MM/yyyy}, {age} days ago. A newer snapshot has not been taken.");
        if (s.StaleCount > 0)
            warnings.Add($"{s.StaleCount} facilities' figures were older than the freshness limit when the snapshot was taken; their outstanding principal is shown apart.");
        if (s.UnavailableCount > 0)
            warnings.Add($"Core banking could not be read for {s.UnavailableCount} facilities. They have no figures here and are not counted as zero.");
        if (s.HeldCount > 0)
            warnings.Add($"{s.HeldCount} historical facilities are held out of every total until their opening position is certified.");
        if (s.ReconciliationStatus == PortfolioReconciliationStatus.Mismatch)
            warnings.Add("Some figures do not reconcile with core banking. See Reconciliation exceptions.");
        if (s.Status == PortfolioSnapshotStatus.Superseded)
            warnings.Add("This snapshot was restated; the restatement is the one in force.");
        return new PortfolioProvenanceDto(s.Id, s.SnapshotReference, s.AsOfDate, s.RestatementVersion, s.ExtractedAt, s.SourceWatermark, s.ProjectionWatermark,
            s.PolicyVersion, s.ReconciliationStatus.ToString(), "Core banking, as last read by the CRMS (loan balances and the transaction mirror)",
            age > 1 || s.StaleCount > 0, warnings);
    }

    private static bool Unfiltered(Context c) => c.Scope.AllProgrammes && c.Filter == PortfolioRowFilter.All;

    // ── Module A ──────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<PortfolioSummaryDto>> GetSummaryAsync(Guid userId, string userName, PortfolioFilterInput filter, CancellationToken ct = default)
    {
        var (c, error) = await OpenAsync(userId, userName, "Summary", filter, ct);
        if (c is null) return ApplicationResult<PortfolioSummaryDto>.Failure(error!);
        var s = c.Snapshot;
        var exceptions = await _repo.GetOpenExceptionsAsync(1000, ct);
        if (Unfiltered(c))
        {
            var allRecovery = await _repo.GetRecoveryRowsAsync(s.Id, c.Filter, ct);
            return ApplicationResult<PortfolioSummaryDto>.Success(new PortfolioSummaryDto(c.Provenance, s.FacilityCount, s.IncludedCount, s.NotDrawnCount,
                s.ClosedCount, s.HeldCount, s.UnavailableCount, s.StaleCount, s.MismatchCount, s.Totals.Select(Figures).ToList(),
                s.Totals.Select(t => RecoveryTotals(t, s, allRecovery, null, null)).ToList(), Checks(s), exceptions.Count));
        }
        var rows = await _repo.GetRiskRowsAsync(s.Id, c.Filter, ct);
        var recovery = await _repo.GetRecoveryRowsAsync(s.Id, c.Filter, ct);
        var totals = Currencies(rows).Select(cur => PortfolioSnapshotTotal.Create(cur, rows, recovery, c.Policy.ParThresholds, 0m)).ToList();
        var ids = rows.Select(r => r.FacilityId).ToHashSet();
        return ApplicationResult<PortfolioSummaryDto>.Success(new PortfolioSummaryDto(c.Provenance, rows.Count,
            rows.Count(r => r.ExposureStatus == PortfolioExposureStatus.Included), rows.Count(r => r.ExposureStatus == PortfolioExposureStatus.NotDrawn),
            rows.Count(r => r.ExposureStatus == PortfolioExposureStatus.Closed), rows.Count(r => r.ExposureStatus == PortfolioExposureStatus.HeldUncertified),
            rows.Count(r => r.ExposureStatus == PortfolioExposureStatus.Unavailable), rows.Count(r => r.IsStale),
            rows.Count(r => r.SourceReconciliationStatus == ServicingReconciliationStatus.Mismatch || r.OpenExceptionCount > 0),
            totals.Select(Figures).ToList(), totals.Select(t => RecoveryTotals(t, s, recovery, null, null)).ToList(), Checks(s),
            exceptions.Count(e => ids.Contains(e.FacilityId))));
    }

    // ── Modules B and C, and any other breakdown ──────────────────────────────────────────────

    /// <summary>Exposure grouped by programme (Module B), state, region, LGA or branch (Module C), product, season, commodity, borrower
    /// type, track or facility status. Each group is split by currency.</summary>
    public async Task<ApplicationResult<PortfolioBreakdownDto>> GetBreakdownAsync(Guid userId, string userName, string dimension, PortfolioFilterInput filter,
        CancellationToken ct = default)
    {
        Func<FacilityRiskSnapshot, string?> key = (dimension ?? "").ToLowerInvariant() switch
        {
            "programme" => r => r.Programme,
            "product" => r => r.ProductCode,
            "state" => r => r.State,
            "region" => r => r.Region,
            "lga" => r => r.Lga is null ? null : $"{r.State} / {r.Lga}",
            "branch" => r => r.BranchName,
            "season" => r => r.Season,
            "commodity" => r => r.Commodity,
            "borrowertype" => r => r.BorrowerType.ToString(),
            "track" => r => r.Track.ToString(),
            "status" => r => r.FacilityStatus.ToString(),
            "currency" => r => r.Currency,
            _ => null!,
        };
        if (key is null)
            return ApplicationResult<PortfolioBreakdownDto>.Failure("Unknown breakdown. Use programme, product, state, region, lga, branch, season, commodity, borrowertype, track, status or currency.");
        var (c, error) = await OpenAsync(userId, userName, $"Breakdown:{dimension}", filter, ct);
        if (c is null) return ApplicationResult<PortfolioBreakdownDto>.Failure(error!);
        var rows = await _repo.GetRiskRowsAsync(c.Snapshot.Id, c.Filter, ct);
        var groups = rows.GroupBy(r => (Key: key(r) ?? "(not recorded)", r.Currency))
            .OrderBy(g => g.Key.Key).ThenBy(g => g.Key.Currency)
            .Select(g => new PortfolioGroupDto(g.Key.Key, g.Key.Key, Figures(PortfolioSnapshotTotal.Create(g.Key.Currency, g, [], c.Policy.ParThresholds, 0m))))
            .ToList();
        return ApplicationResult<PortfolioBreakdownDto>.Success(new PortfolioBreakdownDto(c.Provenance, dimension!.ToLowerInvariant(), groups));
    }

    // ── Module D ──────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<PortfolioAgeingDto>> GetAgeingAsync(Guid userId, string userName, PortfolioFilterInput filter, int approachingDays = ApproachingDays,
        CancellationToken ct = default)
    {
        var (c, error) = await OpenAsync(userId, userName, "Ageing", filter, ct);
        if (c is null) return ApplicationResult<PortfolioAgeingDto>.Failure(error!);
        var rows = (await _repo.GetRiskRowsAsync(c.Snapshot.Id, c.Filter, ct)).Where(r => r.InTotals && r.DaysPastDue is not null).ToList();
        var bands = new List<PortfolioAgeingRowDto>();
        foreach (var currency in Currencies(rows))
            foreach (var band in c.Policy.Bands)
            {
                var inBand = rows.Where(r => r.Currency == currency && r.ArrearsBucket == band.Code).ToList();
                bands.Add(new PortfolioAgeingRowDto(band.Code, band.Label, currency, inBand.Count, inBand.Sum(r => r.OutstandingPrincipal ?? 0m),
                    inBand.Sum(r => r.AmountOverdue ?? 0m), inBand.Sum(r => r.TotalObligation ?? 0m)));
            }
        var par = Currencies(rows).Select(cur => new PortfolioParByCurrencyDto(cur,
            PortfolioSnapshotTotal.Create(cur, rows, [], c.Policy.ParThresholds, 0m).Par.Select(Par).ToList())).ToList();
        var days = Math.Clamp(approachingDays, 1, 365);
        var until = c.Snapshot.AsOfDate.AddDays(days);
        var approaching = rows.Where(r => r.ExposureStatus == PortfolioExposureStatus.Included && r.NextDueDate is { } d && d >= c.Snapshot.AsOfDate && d <= until)
            .OrderBy(r => r.NextDueDate).ThenByDescending(r => r.NextDueAmount).Take(500).Select(r => Row(r, c.Scope)).ToList();
        return ApplicationResult<PortfolioAgeingDto>.Success(new PortfolioAgeingDto(c.Provenance, bands, par, approaching, days));
    }

    // ── Module E ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Recovery performance (§7, §8): confirmed cash, debit and grain recoveries with mixed components shown inside them, reversals,
    /// write-offs apart, what is pending and unapplied, collection efficiency, recovery rate, cure rate and roll rates.</summary>
    public async Task<ApplicationResult<PortfolioRecoveryDto>> GetRecoveryAsync(Guid userId, string userName, string? dimension, PortfolioFilterInput filter,
        CancellationToken ct = default)
    {
        var (c, error) = await OpenAsync(userId, userName, "Recovery", filter, ct);
        if (c is null) return ApplicationResult<PortfolioRecoveryDto>.Failure(error!);
        var s = c.Snapshot;
        var rows = await _repo.GetRiskRowsAsync(s.Id, c.Filter, ct);
        var recovery = await _repo.GetRecoveryRowsAsync(s.Id, c.Filter, ct);

        // The period starts on the first of the as-of month: its opening position is the latest snapshot before that day.
        var periodStart = PortfolioRecoverySnapshot.PeriodStartOf(s.AsOfDate);
        var opening = await _repo.GetSnapshotOnOrBeforeAsync(periodStart.AddDays(-1), ct);
        var openingRows = opening is null ? [] : await _repo.GetRiskRowsAsync(opening.Id, c.Filter, ct);

        var byCurrency = Currencies(rows).Concat(recovery.Select(r => r.Currency)).Distinct().Order()
            .Select(cur => RecoveryTotals(PortfolioSnapshotTotal.Create(cur, rows, recovery, c.Policy.ParThresholds, 0m), s, recovery, openingRows, opening))
            .ToList();

        var dim = (dimension ?? "programme").ToLowerInvariant();
        var groups = Group(recovery, dim, c.Scope);
        var cure = Cure(rows, openingRows, opening);
        var roll = RollRates(rows, openingRows, c.Policy);
        var trend = await RecoveryTrendAsync(c, ct);
        return ApplicationResult<PortfolioRecoveryDto>.Success(new PortfolioRecoveryDto(c.Provenance, byCurrency, groups, dim, cure, roll, trend));
    }

    private static List<PortfolioRecoveryGroupDto> Group(IReadOnlyList<PortfolioRecoverySnapshot> rows, string dim, PortfolioScope scope)
    {
        if (dim == "channel")
        {
            return rows.GroupBy(r => r.Currency).SelectMany(g => new[]
            {
                new PortfolioRecoveryGroupDto("Cash", g.Key, g.Sum(r => r.CashRecovered), 0, 0, 0, 0, g.Sum(r => r.CashRecovered), 0, 0, 0),
                new PortfolioRecoveryGroupDto("Debit", g.Key, 0, g.Sum(r => r.DebitRecovered), 0, 0, 0, g.Sum(r => r.DebitRecovered), 0, 0, 0),
                new PortfolioRecoveryGroupDto("Grain", g.Key, 0, 0, g.Sum(r => r.GrainRecovered), 0, 0, g.Sum(r => r.GrainRecovered), 0, 0, 0),
                new PortfolioRecoveryGroupDto("Unattributed", g.Key, 0, 0, 0, g.Sum(r => r.UnattributedRecovered), 0, g.Sum(r => r.UnattributedRecovered), 0, 0, 0),
                new PortfolioRecoveryGroupDto("Reversed", g.Key, 0, 0, 0, 0, g.Sum(r => r.ReversedRecoveries), -g.Sum(r => r.ReversedRecoveries), 0, 0, 0),
            }).ToList();
        }
        Func<PortfolioRecoverySnapshot, string?> key = dim switch
        {
            "facility" => r => r.FacilityReference,
            "borrower" => r => $"{r.BorrowerName} ({scope.Show(r.BorrowerPartyId) ?? "no id"})",
            "season" => r => r.Season,
            "state" => r => r.State,
            "commodity" => r => r.Commodity,
            "officer" => r => r.RecoveryOfficerName,
            "period" => r => r.ReportingPeriod,
            "product" => r => r.ProductCode,
            "branch" => r => r.BranchName,
            _ => r => r.Programme,
        };
        return rows.GroupBy(r => (Key: key(r) ?? "(not recorded)", r.Currency)).OrderBy(g => g.Key.Key)
            .Select(g => new PortfolioRecoveryGroupDto(g.Key.Key, g.Key.Currency, g.Sum(r => r.CashRecovered), g.Sum(r => r.DebitRecovered),
                g.Sum(r => r.GrainRecovered), g.Sum(r => r.UnattributedRecovered), g.Sum(r => r.ReversedRecoveries), g.Sum(r => r.NetRecovered),
                g.Sum(r => r.WrittenOff), g.Sum(r => r.PendingAmount), g.Sum(r => r.UnappliedAmount))).ToList();
    }

    public const string RecoveryRateBasis = "Overdue at the start of the period plus what fell due in it";

    private static PortfolioRecoveryTotalsDto RecoveryTotals(PortfolioSnapshotTotal t, PortfolioReportingSnapshot s, IReadOnlyList<PortfolioRecoverySnapshot>? rows,
        IReadOnlyList<FacilityRiskSnapshot>? openingRows, PortfolioReportingSnapshot? opening)
    {
        var mine = rows?.Where(r => r.Currency == t.Currency).ToList();
        decimal Sum(Func<PortfolioRecoverySnapshot, decimal> f) => mine?.Sum(f) ?? 0m;
        decimal? due = mine?.Sum(r => r.DueInPeriod ?? 0m);
        decimal? paid = mine?.Sum(r => r.PaidAgainstDueInPeriod ?? 0m);
        decimal? efficiency = due is > 0 ? Math.Round(paid!.Value / due.Value * 100m, 2) : null;
        decimal? rate = null;
        if (opening is not null && openingRows is not null && due is not null)
        {
            var basis = openingRows.Where(r => r.Currency == t.Currency && r.InTotals).Sum(r => r.AmountOverdue ?? 0m) + due.Value;
            rate = basis > 0 ? Math.Round(t.NetRecoveredInPeriod / basis * 100m, 2) : null;
        }
        return new PortfolioRecoveryTotalsDto(t.Currency, PortfolioRecoverySnapshot.PeriodOf(s.AsOfDate), t.CashRecoveredInPeriod, t.DebitRecoveredInPeriod,
            t.GrainRecoveredInPeriod, Sum(r => r.UnattributedRecovered), Sum(r => r.MixedComponentRecovered), t.ReversedInPeriod, t.NetRecoveredInPeriod,
            t.WrittenOffInPeriod, Sum(r => r.PrincipalRecovered), Sum(r => r.InterestRecovered), Sum(r => r.ChargesRecovered), t.PendingRecovery, t.UnappliedCash,
            efficiency, rate, RecoveryRateBasis);
    }

    /// <summary>Facilities in arrears at the period start that are no longer in arrears now (§8 cure rate).</summary>
    public static PortfolioCureDto? Cure(IReadOnlyList<FacilityRiskSnapshot> now, IReadOnlyList<FacilityRiskSnapshot> start, PortfolioReportingSnapshot? opening)
    {
        if (opening is null) return null;
        var current = now.ToDictionary(r => r.FacilityId);
        var inArrears = start.Where(r => r.InTotals && r.DaysPastDue > 0).ToList();
        var cured = inArrears.Count(r => current.TryGetValue(r.FacilityId, out var n)
                                         && (n.ExposureStatus == PortfolioExposureStatus.Closed || n.DaysPastDue == 0));
        return new PortfolioCureDto(opening.SnapshotReference, opening.AsOfDate, inArrears.Count, cured,
            inArrears.Count > 0 ? Math.Round(cured * 100m / inArrears.Count, 2) : null);
    }

    /// <summary>How facilities moved between bands from the period start to now (§8 roll rate).</summary>
    public static List<PortfolioRollRateDto> RollRates(IReadOnlyList<FacilityRiskSnapshot> now, IReadOnlyList<FacilityRiskSnapshot> start, PortfolioPolicy policy)
    {
        var current = now.Where(r => r.ArrearsBucket is not null).ToDictionary(r => r.FacilityId, r => r.ArrearsBucket!);
        var pairs = start.Where(r => r.ArrearsBucket is not null && current.ContainsKey(r.FacilityId))
            .Select(r => (From: r.ArrearsBucket!, To: current[r.FacilityId])).ToList();
        var order = policy.Bands.Select((b, i) => (b.Code, i)).ToDictionary(x => x.Code, x => x.i);
        return pairs.GroupBy(p => p).OrderBy(g => order.GetValueOrDefault(g.Key.From)).ThenBy(g => order.GetValueOrDefault(g.Key.To))
            .Select(g =>
            {
                var fromCount = pairs.Count(p => p.From == g.Key.From);
                return new PortfolioRollRateDto(g.Key.From, g.Key.To, g.Count(), fromCount > 0 ? Math.Round(g.Count() * 100m / fromCount, 2) : null);
            }).ToList();
    }

    private async Task<List<PortfolioRecoveryTrendPointDto>> RecoveryTrendAsync(Context c, CancellationToken ct)
    {
        var points = new List<PortfolioRecoveryTrendPointDto>();
        foreach (var snap in MonthEnds(await _repo.GetCompleteSnapshotsBetweenAsync(c.Snapshot.AsOfDate.AddMonths(-12), c.Snapshot.AsOfDate, ct)))
        {
            if (Unfiltered(c))
            {
                points.AddRange(snap.Totals.Select(t => new PortfolioRecoveryTrendPointDto(snap.AsOfDate, PortfolioRecoverySnapshot.PeriodOf(snap.AsOfDate), t.Currency,
                    t.NetRecoveredInPeriod, t.CashRecoveredInPeriod, t.DebitRecoveredInPeriod, t.GrainRecoveredInPeriod, t.ReversedInPeriod, t.WrittenOffInPeriod)));
                continue;
            }
            var rows = await _repo.GetRecoveryRowsAsync(snap.Id, c.Filter, ct);
            points.AddRange(rows.GroupBy(r => r.Currency).Select(g => new PortfolioRecoveryTrendPointDto(snap.AsOfDate, PortfolioRecoverySnapshot.PeriodOf(snap.AsOfDate),
                g.Key, g.Sum(r => r.NetRecovered), g.Sum(r => r.CashRecovered), g.Sum(r => r.DebitRecovered), g.Sum(r => r.GrainRecovered),
                g.Sum(r => r.ReversedRecoveries), g.Sum(r => r.WrittenOff))));
        }
        return points;
    }

    /// <summary>The latest snapshot of each month: what the month reported.</summary>
    private static IEnumerable<PortfolioReportingSnapshot> MonthEnds(IEnumerable<PortfolioReportingSnapshot> snapshots) =>
        snapshots.GroupBy(s => (s.AsOfDate.Year, s.AsOfDate.Month)).OrderBy(g => g.Key)
            .Select(g => g.OrderByDescending(s => s.AsOfDate).ThenByDescending(s => s.RestatementVersion).First());

    // ── Module F ──────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<PortfolioConcentrationDto>> GetConcentrationAsync(Guid userId, string userName, PortfolioFilterInput filter, int top = 20,
        CancellationToken ct = default)
    {
        var (c, error) = await OpenAsync(userId, userName, "Concentration", filter, ct);
        if (c is null) return ApplicationResult<PortfolioConcentrationDto>.Failure(error!);
        var rows = (await _repo.GetRiskRowsAsync(c.Snapshot.Id, c.Filter, ct)).Where(r => r.InTotals).ToList();
        var n = Math.Clamp(top, 1, 200);
        var borrowers = new List<PortfolioConcentrationRowDto>();
        var facilities = new List<PortfolioConcentrationRowDto>();
        var shares = new List<PortfolioCurrencyShareDto>();
        foreach (var currency in Currencies(rows))
        {
            var mine = rows.Where(r => r.Currency == currency).ToList();
            var total = mine.Sum(r => r.OutstandingPrincipal ?? 0m);
            decimal? Share(decimal v) => total > 0 ? Math.Round(v / total * 100m, 2) : null;
            // Borrowers are grouped by their legal borrower id only; two names alike are never merged.
            var byBorrower = mine.GroupBy(PortfolioSnapshotTotal.BorrowerKey)
                .Select(g => (Key: g.Key, First: g.First(), Count: g.Count(), Outstanding: g.Sum(r => r.OutstandingPrincipal ?? 0m),
                    Obligation: g.Sum(r => r.TotalObligation ?? 0m), Programmes: string.Join(", ", g.Select(r => r.Programme).Distinct())))
                .OrderByDescending(x => x.Outstanding).ToList();
            borrowers.AddRange(byBorrower.Take(n).Select((x, i) => new PortfolioConcentrationRowDto(i + 1, x.Key, x.First.BorrowerName,
                c.Scope.Show(x.First.BorrowerPartyId), x.Programmes, currency, x.Count, x.Outstanding, x.Obligation, Share(x.Outstanding))));
            facilities.AddRange(mine.OrderByDescending(r => r.OutstandingPrincipal ?? 0m).Take(n).Select((r, i) => new PortfolioConcentrationRowDto(i + 1,
                r.FacilityReference, r.BorrowerName, c.Scope.Show(r.BorrowerPartyId), r.Programme, currency, 1, r.OutstandingPrincipal ?? 0m,
                r.TotalObligation ?? 0m, Share(r.OutstandingPrincipal ?? 0m))));
            shares.Add(new PortfolioCurrencyShareDto(currency, total, Share(byBorrower.Take(10).Sum(x => x.Outstanding)) ?? 0m,
                Share(byBorrower.Take(20).Sum(x => x.Outstanding)) ?? 0m));
        }
        return ApplicationResult<PortfolioConcentrationDto>.Success(new PortfolioConcentrationDto(c.Provenance, borrowers, facilities, shares));
    }

    // ── Drill-down ────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<PortfolioFacilityPageDto>> GetFacilitiesAsync(Guid userId, string userName, PortfolioFilterInput filter, int page, int pageSize,
        string? sort, int? minDaysPastDue = null, CancellationToken ct = default)
    {
        var (c, error) = await OpenAsync(userId, userName, "Facilities", filter, ct);
        if (c is null) return ApplicationResult<PortfolioFacilityPageDto>.Failure(error!);
        var size = Math.Clamp(pageSize, 1, 500);
        var p = Math.Max(1, page);
        var (rows, total) = await _repo.GetRiskRowsPageAsync(c.Snapshot.Id, c.Filter with { MinDaysPastDue = minDaysPastDue }, (p - 1) * size, size, sort, ct);
        return ApplicationResult<PortfolioFacilityPageDto>.Success(new PortfolioFacilityPageDto(c.Provenance, rows.Select(r => Row(r, c.Scope)).ToList(), total, p, size));
    }

    /// <summary>One facility (PORT-029): refused when it is outside the reader's programmes, or, for a recovery officer, when its case is not theirs.</summary>
    public async Task<ApplicationResult<PortfolioFacilityDetailDto>> GetFacilityAsync(Guid userId, string userName, Guid facilityId, DateOnly? asOf,
        CancellationToken ct = default)
    {
        var filter = new PortfolioFilterInput(AsOf: asOf);
        var (c, error) = await OpenAsync(userId, userName, "Facility", filter, ct);
        if (c is null) return ApplicationResult<PortfolioFacilityDetailDto>.Failure(error!);
        var current = (await _repo.GetRiskRowsAsync(c.Snapshot.Id, PortfolioRowFilter.All with { FacilityId = facilityId }, ct)).FirstOrDefault();
        if (current is null)
            return ApplicationResult<PortfolioFacilityDetailDto>.Failure("That facility is not in this snapshot.");
        var openCase = await _repo.GetOpenCaseForFacilityAsync(facilityId, ct);
        if (!c.Scope.Allows(current.Programme) || (c.Scope.CasesOwnOnly && openCase?.AssignedOfficerUserId != userId))
        {
            await _access.DenyAsync("Facility", userId, userName, new { facilityId }, PortfolioAccess.ProgrammeNotAllowed, ct);
            return ApplicationResult<PortfolioFacilityDetailDto>.Failure(PortfolioAccess.ProgrammeNotAllowed);
        }
        var history = await _repo.GetFacilityHistoryAsync(facilityId, 36, ct);
        var recovery = await _repo.GetRecoveryRowsAsync(c.Snapshot.Id, PortfolioRowFilter.All with { FacilityId = facilityId }, ct);
        return ApplicationResult<PortfolioFacilityDetailDto>.Success(new PortfolioFacilityDetailDto(c.Provenance, Row(current, c.Scope),
            history.Select(h => Row(h, c.Scope)).ToList(), Group(recovery, "period", c.Scope),
            openCase is null ? null : RecoveryCaseService.ToDto(openCase, current.DaysPastDue, _access.UtcNow)));
    }

    // ── Module H ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Unmatched payments, stale balances, posting mismatches and unresolved financial exceptions, live from the one exception register
    /// (and the snapshot's own checks), limited to the reader's programmes.</summary>
    public async Task<ApplicationResult<PortfolioExceptionsDto>> GetExceptionsAsync(Guid userId, string userName, PortfolioFilterInput filter, CancellationToken ct = default)
    {
        var (scope, error) = await _access.ForReadAsync(userId, userName, "Exceptions", filter, ct);
        if (scope is null) return ApplicationResult<PortfolioExceptionsDto>.Failure(error!);
        var snapshot = await _repo.GetCurrentSnapshotAsync(filter.AsOf, ct);
        var open = await _repo.GetOpenExceptionsAsync(2000, ct);
        var facilities = (await _repo.GetFacilitiesAsync(open.Select(e => e.FacilityId).Distinct().ToList(), ct)).ToDictionary(f => f.Id);
        var wanted = string.IsNullOrWhiteSpace(filter.Programme) ? null : PortfolioAccess.ProgrammeKey(filter.Programme);
        var rows = open.Select(e => (e, Programme: facilities.TryGetValue(e.FacilityId, out var f) ? SwitchProgrammes.Of(f) ?? "" : ""))
            .Where(x => scope.Allows(x.Programme) || (scope.AllProgrammes && x.Programme == ""))
            .Where(x => wanted is null || x.Programme == wanted)
            .Select(x => new PortfolioExceptionDto(x.e.Id, x.e.FacilityId, x.e.FacilityReference, x.Programme, x.e.ExceptionType.ToString(), x.e.Severity.ToString(),
                x.e.Expected, x.e.Actual, x.e.Detail, x.e.FirstSeenAt, x.e.LastSeenAt, x.e.Occurrences)).ToList();
        var unapplied = scope.AllProgrammes ? (await _repo.GetUnappliedCashAsync(ct)).Sum(u => u.Amount) : 0m;
        var missing = scope.AllProgrammes ? await _repo.GetConfirmedPostingsMissingFromMirrorAsync(ct) : [];
        await _access.AuditAsync("Exceptions", PortfolioAuditAction.Viewed, userId, userName, filter, snapshot?.SnapshotReference, "Shown", rows: rows.Count, ct: ct);
        return ApplicationResult<PortfolioExceptionsDto>.Success(new PortfolioExceptionsDto(snapshot is null ? null : Provenance(snapshot), _access.UtcNow, rows,
            snapshot is null ? [] : Checks(snapshot), snapshot?.StaleCount ?? 0, snapshot?.UnavailableCount ?? 0, unapplied, missing));
    }

    // ── Module I ──────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<PortfolioTrendsDto>> GetTrendsAsync(Guid userId, string userName, PortfolioFilterInput filter, int months = 12,
        CancellationToken ct = default)
    {
        var (c, error) = await OpenAsync(userId, userName, "Trends", filter, ct);
        if (c is null) return ApplicationResult<PortfolioTrendsDto>.Failure(error!);
        var monthly = new List<PortfolioTrendPointDto>();
        var snapshots = MonthEnds(await _repo.GetCompleteSnapshotsBetweenAsync(c.Snapshot.AsOfDate.AddMonths(-Math.Clamp(months, 1, 60)), c.Snapshot.AsOfDate, ct)).ToList();
        foreach (var snap in snapshots)
        {
            IEnumerable<PortfolioSnapshotTotal> totals;
            if (Unfiltered(c))
                totals = snap.Totals;
            else
            {
                var rows = await _repo.GetRiskRowsAsync(snap.Id, c.Filter, ct);
                var rec = await _repo.GetRecoveryRowsAsync(snap.Id, c.Filter, ct);
                totals = Currencies(rows).Select(cur => PortfolioSnapshotTotal.Create(cur, rows, rec, PortfolioPolicyJson.Read(snap.PolicyJson).ParThresholds, 0m));
            }
            monthly.AddRange(totals.Select(t => new PortfolioTrendPointDto(snap.AsOfDate, snap.SnapshotReference, t.Currency, t.FacilityCount, t.DrawnPrincipal,
                t.OutstandingPrincipal, t.AmountOverdue, t.Par.FirstOrDefault(p => p.Threshold == 30)?.Ratio, t.Par.FirstOrDefault(p => p.Threshold == 90)?.Ratio,
                t.NetRecoveredInPeriod, snap.ReconciliationStatus.ToString())));
        }
        var current = await _repo.GetRiskRowsAsync(c.Snapshot.Id, c.Filter, ct);
        var lifetime = (await _repo.GetRecoveryRowsAsync(c.Snapshot.Id, c.Filter, ct)).ToDictionary(r => r.FacilityId, r => r.LifetimeNetRecovered);
        var seasonal = current.Where(r => r.InTotals).GroupBy(r => (Season: r.Season ?? "(no season)", r.Currency)).OrderBy(g => g.Key.Season)
            .Select(g => new PortfolioSeasonDto(g.Key.Season, g.Key.Currency, g.Count(), g.Sum(r => r.ApprovedLimit), g.Sum(r => r.DrawnPrincipal ?? 0m),
                g.Sum(r => r.OutstandingPrincipal ?? 0m), g.Sum(r => r.AmountOverdue ?? 0m), g.Sum(r => lifetime.GetValueOrDefault(r.FacilityId)))).ToList();
        return ApplicationResult<PortfolioTrendsDto>.Success(new PortfolioTrendsDto(monthly, seasonal));
    }

    // ── Mapping ───────────────────────────────────────────────────────────────────────────────

    private static IEnumerable<string> Currencies(IEnumerable<FacilityRiskSnapshot> rows) => rows.Select(r => r.Currency).Distinct().Order(StringComparer.Ordinal);

    private static List<PortfolioCheckDto> Checks(PortfolioReportingSnapshot s) =>
        s.Checks.Select(k => new PortfolioCheckDto(k.Name, k.Against, k.Expected, k.Actual, k.Status.ToString(), k.Detail)).ToList();

    private static PortfolioParDto Par(PortfolioParFigure p) => new(p.Label, p.Threshold, p.Numerator, p.Denominator, p.Ratio);

    public static PortfolioCurrencyFiguresDto Figures(PortfolioSnapshotTotal t) => new(t.Currency, t.FacilityCount, t.BorrowerCount, t.ApprovedLimit,
        t.DrawnPrincipal, t.UndrawnCommitment, t.OutstandingPrincipal, t.InterestOutstanding, t.ChargesOutstanding, t.TotalObligation, t.AmountDue,
        t.AmountOverdue, t.ArrearsFacilityCount, t.ContingentUnassigned, t.StaleOutstandingPrincipal, t.Par.Select(Par).ToList());

    public static PortfolioFacilityRiskDto Row(FacilityRiskSnapshot r, PortfolioScope scope) => new(r.FacilityId, r.FacilityReference, r.Track.ToString(),
        r.Programme, r.ProductCode, r.Season, r.State, r.Lga, r.Region, r.BranchName, r.Commodity, r.BorrowerName, scope.Show(r.BorrowerPartyId),
        r.BorrowerType.ToString(), r.LegalBorrowerBasis, r.Currency, r.FacilityStatus.ToString(), r.ExposureStatus.ToString(), r.OpeningStatus.ToString(),
        r.ApprovedLimit, r.DrawnPrincipal, r.UndrawnCommitment, r.OutstandingPrincipal, r.InterestOutstanding, r.ChargesOutstanding, r.TotalObligation,
        r.AmountDue, r.AmountOverdue, r.ContingentUnassigned, r.DaysPastDue, r.ArrearsBucket, r.RiskClassification, r.InGrace, r.OldestUnpaidDueDate,
        r.EffectiveDueDate, r.NextDueDate, r.NextDueAmount, r.MaturityDate, r.CbsLoanId, r.ProjectionVersion, r.ProjectionAsOf,
        r.SourceReconciliationStatus?.ToString(), r.OpenExceptionCount, r.IsStale);
}
