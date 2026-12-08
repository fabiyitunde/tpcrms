using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Portfolio;

/// <summary>
/// Takes portfolio snapshots (CRMS-LR-017 §11, §12, P-SNAP, P-RECON), restates them and checks they replay. A snapshot is built from
/// the repayment module's records only: the facility register, core banking's latest balance as the CRMS read it (LR-005) and the
/// mirror of core banking's transactions, never from a figure the CRMS works out for itself. Facilities are read a page at a time
/// and each page is saved and let go, so a large portfolio is taken in bounded memory (§17).
/// </summary>
public class PortfolioSnapshotService
{
    private readonly IPortfolioRepository _repo;
    private readonly PortfolioAccessService _access;
    private readonly IServicingPolicy _policy;
    private readonly IPortfolioOpeningCertification _opening;
    private readonly ILogger<PortfolioSnapshotService> _logger;

    public PortfolioSnapshotService(IPortfolioRepository repo, PortfolioAccessService access, IServicingPolicy policy,
        IPortfolioOpeningCertification opening, ILogger<PortfolioSnapshotService> logger)
    {
        _repo = repo;
        _access = access;
        _policy = policy;
        _opening = opening;
        _logger = logger;
    }

    /// <summary>Facilities read and saved per page.</summary>
    public int PageSize { get; set; } = 500;

    /// <summary>The portfolio policy in force now, with the version of each setting (version 0 is the agreed default).</summary>
    public async Task<PortfolioPolicy> CurrentPolicyAsync(CancellationToken ct = default)
    {
        var (bands, vb) = await _policy.GetWithVersionAsync<string[]>(ServicingPolicyKeys.ArrearsBuckets, ct);
        var (par, vp) = await _policy.GetWithVersionAsync<int[]>(ServicingPolicyKeys.ParThresholds, ct);
        var (grace, vg) = await _policy.GetWithVersionAsync<int>(ServicingPolicyKeys.PortfolioGraceDays, ct);
        var (rule, vr) = await _policy.GetWithVersionAsync<string>(ServicingPolicyKeys.PortfolioDueDateRule, ct);
        var (fresh, vf) = await _policy.GetWithVersionAsync<int>(ServicingPolicyKeys.BalanceFreshnessHours, ct);
        var (geo, vgeo) = await _policy.GetWithVersionAsync<string>(ServicingPolicyKeys.PortfolioGeographyBasis, ct);
        var (elig, ve) = await _policy.GetWithVersionAsync<string>(ServicingPolicyKeys.PortfolioParEligibility, ct);
        var versions = string.Join(";",
            $"{ServicingPolicyKeys.ArrearsBuckets}@v{vb}", $"{ServicingPolicyKeys.ParThresholds}@v{vp}", $"{ServicingPolicyKeys.PortfolioGraceDays}@v{vg}",
            $"{ServicingPolicyKeys.PortfolioDueDateRule}@v{vr}", $"{ServicingPolicyKeys.BalanceFreshnessHours}@v{vf}",
            $"{ServicingPolicyKeys.PortfolioGeographyBasis}@v{vgeo}", $"{ServicingPolicyKeys.PortfolioParEligibility}@v{ve}");
        return new PortfolioPolicy(PortfolioArrears.ParseBands(bands), par is { Length: > 0 } ? par : [1, 30, 60, 90], Math.Max(0, grace),
            Enum.TryParse<PortfolioDueDateRule>(rule, out var r) ? r : PortfolioDueDateRule.Calendar, fresh <= 0 ? 24 : fresh,
            geo ?? PortfolioPolicyValues.FacRegisteredState, elig ?? PortfolioPolicyValues.DrawnWithOutstandingPrincipal, versions);
    }

    /// <summary>
    /// Takes the snapshot for <paramref name="asOf"/> (today's bank day when null). An as-of date that already has a complete snapshot is
    /// refused: its figures were reported and change only by restatement. A person needs a snapshot role; the scheduled run passes none.
    /// </summary>
    public async Task<ApplicationResult<PortfolioSnapshotDto>> BuildAsync(DateOnly? asOf, PortfolioSnapshotTrigger trigger, Guid? userId, string userName,
        CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct))
            return ApplicationResult<PortfolioSnapshotDto>.Failure(PortfolioAccessService.NotEnabled);
        if (userId is { } uid && !(await _access.ScopeAsync(uid, ct)).CanManageSnapshots)
        {
            await _access.DenyAsync("Snapshot", uid, userName, new { asOf }, "No snapshot role.", ct);
            return ApplicationResult<PortfolioSnapshotDto>.Failure("You are not allowed to take portfolio snapshots.");
        }
        var day = asOf ?? _access.BankToday;
        if (day > _access.BankToday)
            return ApplicationResult<PortfolioSnapshotDto>.Failure("A snapshot cannot be taken for a day that has not come yet.");
        if (await _repo.GetCurrentSnapshotAsync(day, ct) is not null)
            return ApplicationResult<PortfolioSnapshotDto>.Failure(
                $"The portfolio as of {day:dd/MM/yyyy} was already taken. Its figures change only by restatement.");
        var version = await _repo.GetLastRestatementVersionAsync(day, ct) + 1;
        return await BuildCoreAsync(day, version, trigger, null, null, userId, userName, ct);
    }

    /// <summary>
    /// Restates a reported as-of date: takes it again as the next version and marks the one it replaces as superseded, which keeps every
    /// row it had. Only the risk and finance authorities restate, and only with a reason.
    /// </summary>
    public async Task<ApplicationResult<PortfolioSnapshotDto>> RestateAsync(DateOnly asOf, string reason, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct))
            return ApplicationResult<PortfolioSnapshotDto>.Failure(PortfolioAccessService.NotEnabled);
        if (!(await _access.ScopeAsync(userId, ct)).CanRestate)
        {
            await _access.DenyAsync("Snapshot", userId, userName, new { asOf }, "No restatement role.", ct);
            return ApplicationResult<PortfolioSnapshotDto>.Failure("Only a risk manager, GM Finance or an FC checker can restate a reported portfolio.");
        }
        if (string.IsNullOrWhiteSpace(reason))
            return ApplicationResult<PortfolioSnapshotDto>.Failure("Give the reason for the restatement.");
        var current = await _repo.GetCurrentSnapshotAsync(asOf, ct);
        if (current is null)
            return ApplicationResult<PortfolioSnapshotDto>.Failure("There is no reported snapshot for that date to restate.");
        var version = await _repo.GetLastRestatementVersionAsync(asOf, ct) + 1;
        return await BuildCoreAsync(asOf, version, PortfolioSnapshotTrigger.Restatement, current.Id, reason.Trim(), userId, userName, ct);
    }

    /// <summary>The scheduled run: takes today's snapshot once the snapshot hour has passed, if none was taken today.</summary>
    public async Task<PortfolioSnapshotDto?> EnsureDailyAsync(CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct))
            return null;
        var hour = await _policy.GetAsync<int>(ServicingPolicyKeys.PortfolioSnapshotHour, ct);
        var lagosNow = _access.UtcNow.AddHours(1);
        if (lagosNow.Hour < Math.Clamp(hour, 0, 23))
            return null;
        var today = _access.BankToday;
        if (await _repo.GetCurrentSnapshotAsync(today, ct) is not null)
            return null;
        // A build that keeps failing is not tried every pass, each try leaving another Failed row: after each failure today the
        // next try waits twice as long (30 minutes, 1, 2, 4 hours, then every 6 hours). A person can still take one at once.
        var failed = (await _repo.GetSnapshotsAsync(50, ct))
            .Where(s => s.AsOfDate == today && s.Trigger == PortfolioSnapshotTrigger.Scheduled && s.Status == PortfolioSnapshotStatus.Failed)
            .ToList();
        if (failed.Count > 0 && failed.Max(s => s.CompletedAt ?? s.ExtractedAt) + RetryWait(failed.Count) > _access.UtcNow)
            return null;
        var r = await BuildCoreAsync(today, await _repo.GetLastRestatementVersionAsync(today, ct) + 1, PortfolioSnapshotTrigger.Scheduled, null, null,
            null, "Portfolio snapshot worker", ct);
        return r.IsSuccess ? r.Data : null;
    }

    /// <summary>How long the scheduled run waits after the <paramref name="failures"/>th failed build of the day: 15 minutes doubled per
    /// failure, at most six hours.</summary>
    public static TimeSpan RetryWait(int failures) =>
        TimeSpan.FromMinutes(Math.Min(360, 15 * Math.Pow(2, Math.Min(Math.Max(failures, 1), 10))));

    private async Task<ApplicationResult<PortfolioSnapshotDto>> BuildCoreAsync(DateOnly asOf, int version, PortfolioSnapshotTrigger trigger, Guid? supersedes,
        string? reason, Guid? userId, string userName, CancellationToken ct)
    {
        var policy = await CurrentPolicyAsync(ct);
        var extractedAt = _access.UtcNow;
        var watermark = await _repo.GetMaxCbsTransactionIdAsync(ct);
        var snapshot = PortfolioReportingSnapshot.Start(asOf, version, trigger, extractedAt, supersedes, reason, userId, userName, policy);
        snapshot.SetSourceWatermark(watermark);
        if (!await _repo.TryClaimSnapshotAsync(snapshot, ct))
            return ApplicationResult<PortfolioSnapshotDto>.Failure("A snapshot for that date is being taken by someone else. Reload in a moment.");
        var snapshotId = snapshot.Id;
        _repo.ReleaseTracked();

        try
        {
            var tally = new PortfolioTally(policy.ParThresholds);
            var recon = new ReconciliationTotals();
            var ids = await _repo.GetFacilityIdsAsync(ct);
            var unapplied = await _repo.GetUnappliedCashAsync(ct);
            var unappliedByFacility = unapplied.Where(u => u.FacilityId is not null).GroupBy(u => u.FacilityId!.Value)
                .ToDictionary(g => g.Key, g => g.Sum(u => u.Amount));
            var known = ids.ToHashSet();
            foreach (var u in unapplied.Where(u => u.FacilityId is null || !known.Contains(u.FacilityId.Value)))
                tally.AddUnapplied(u.Currency, u.Amount);

            for (var i = 0; i < ids.Count; i += Math.Max(1, PageSize))
            {
                ct.ThrowIfCancellationRequested();
                var page = ids.Skip(i).Take(Math.Max(1, PageSize)).ToList();
                var facilities = (await _repo.GetFacilitiesAsync(page, ct)).OrderBy(f => f.Id).ToList();
                var inputs = await LoadPageAsync(facilities, policy, ct);
                var riskRows = new List<FacilityRiskSnapshot>(facilities.Count);
                var recoveryRows = new List<PortfolioRecoverySnapshot>(facilities.Count);
                foreach (var f in facilities)
                {
                    var input = inputs.Risk[f.Id];
                    var risk = FacilityRiskSnapshot.Build(snapshotId, asOf, version, extractedAt, input, policy);
                    var events = inputs.Events.GetValueOrDefault(f.Id) ?? [];
                    var recovery = Recovery(risk, input, events, asOf, extractedAt, inputs.Mixed, inputs.Pending.GetValueOrDefault(f.Id),
                        unappliedByFacility.GetValueOrDefault(f.Id), inputs.Officers.GetValueOrDefault(f.Id));
                    recon.Add(f, input.Projection, risk, events, extractedAt, asOf);
                    tally.Add(risk);
                    tally.Add(recovery);
                    riskRows.Add(risk);
                    recoveryRows.Add(recovery);
                }
                await _repo.AddRiskRowsAsync(riskRows, ct);
                await _repo.AddRecoveryRowsAsync(recoveryRows, ct);
                await _repo.SaveAsync(ct);
                _repo.ReleaseTracked();
            }

            var missing = await _repo.GetConfirmedPostingsMissingFromMirrorAsync(ct);
            var checks = recon.Checks(ids.Count, tally.FacilityCount, missing, tally.Count(PortfolioExposureStatus.HeldUncertified));

            var stored = await _repo.GetSnapshotAsync(snapshotId, ct) ?? throw new InvalidOperationException("The snapshot being built has gone.");
            stored.Complete(tally, checks, _access.UtcNow);
            if (supersedes is { } old && await _repo.GetSnapshotAsync(old, ct) is { Status: PortfolioSnapshotStatus.Complete } previous)
                previous.SupersedeBy(snapshotId);
            await _repo.SaveAsync(ct);
            await _access.AuditAsync("Snapshot", trigger == PortfolioSnapshotTrigger.Restatement ? PortfolioAuditAction.SnapshotRestated : PortfolioAuditAction.SnapshotBuilt,
                userId, userName, new { asOf, version }, stored.SnapshotReference, stored.ReconciliationStatus.ToString(), reason, stored.FacilityCount, stored.ContentHash, ct);
            _logger.LogInformation("Portfolio snapshot {Reference}: {Facilities} facilities, {Status}", stored.SnapshotReference, stored.FacilityCount,
                stored.ReconciliationStatus);
            return ApplicationResult<PortfolioSnapshotDto>.Success(ToDto(stored));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Portfolio snapshot for {AsOf} v{Version} failed", asOf, version);
            _repo.ReleaseTracked();
            if (await _repo.GetSnapshotAsync(snapshotId, ct) is { } failed)
            {
                failed.Fail(ex.Message, _access.UtcNow);
                await _repo.TrySaveAsync(ct);
            }
            await _access.AuditAsync("Snapshot", PortfolioAuditAction.SnapshotFailed, userId, userName, new { asOf, version }, $"PS-{asOf:yyyyMMdd}-{version}",
                "Failed", ex.Message, ct: ct);
            return ApplicationResult<PortfolioSnapshotDto>.Failure("The snapshot could not be completed: " + ex.Message);
        }
    }

    private sealed record PageInputs(
        Dictionary<Guid, PortfolioRiskInput> Risk,
        Dictionary<Guid, List<LoanFinancialEvent>> Events,
        HashSet<string> Mixed,
        Dictionary<Guid, decimal> Pending,
        Dictionary<Guid, (Guid? OfficerId, string? Officer)> Officers);

    // Sequential on purpose: one DbContext.
    private async Task<PageInputs> LoadPageAsync(IReadOnlyList<CreditFacility> facilities, PortfolioPolicy policy, CancellationToken ct)
    {
        var ids = facilities.Select(f => f.Id).ToList();
        var projections = await _repo.GetLatestProjectionsAsync(ids, ct);
        var events = await _repo.GetEventsAsync(ids, ct);
        var mixed = await _repo.GetMixedPostingReferencesAsync(ids, ct);
        var pending = await _repo.GetPendingRecoveryAsync(ids, ct);
        var sources = await _repo.GetSourceAttributesAsync(facilities, ct);
        var feed = await _repo.GetCurrentAttributesAsync(ids, ct);
        var officers = await _repo.GetOpenCaseOfficersAsync(ids, ct);
        var opening = await _opening.GetAsync(ids, ct);

        var risk = new Dictionary<Guid, PortfolioRiskInput>();
        foreach (var f in facilities)
        {
            var p = projections.GetValueOrDefault(f.Id);
            var officer = officers.GetValueOrDefault(f.Id);
            risk[f.Id] = new PortfolioRiskInput(PortfolioFacilityFacts.Of(f), p, Schedule(p),
                Attribute(f, sources.GetValueOrDefault(f.Id), feed.GetValueOrDefault(f.Id), officer.OfficerId, officer.Officer, policy),
                opening.GetValueOrDefault(f.Id, PortfolioOpeningStatus.NotHistorical));
        }
        return new PageInputs(risk, events, mixed, pending, officers);
    }

    public static IReadOnlyList<PortfolioInstalment> Schedule(LoanBalanceProjection? p) =>
        p is null || !p.IsAvailable ? [] : BalanceProjectionBuilder.ReadSchedule(p.ScheduleJson)
            .Select(r => new PortfolioInstalment(r.Period, r.DueDate, r.TotalDue, r.TotalPaid, r.TotalOutstanding)).ToList();

    /// <summary>
    /// Where a facility sits and who its legal borrower is (§4, P-ATTR). The programme is the facility's own; the legal borrower is the one
    /// the facility was booked to (the FAC for RH-SHF, the ESP for NAPEIFP, the cooperative or member for CPF), never a person inferred from
    /// membership. Geography follows the setting: the FAC's registered state (decision P2), or the portal's latest. A GMP allocation is not
    /// read here at all: grain creates no exposure, and only a debt offset core banking posted reduces one.
    /// </summary>
    public static PortfolioAttribution Attribute(CreditFacility f, PortfolioSourceAttributes? source, PortfolioFacilityAttribute? feed, Guid? officerId,
        string? officer, PortfolioPolicy policy)
    {
        var fromFeed = policy.GeographyBasis == PortfolioPolicyValues.PortalFeedState && !string.IsNullOrWhiteSpace(feed?.State);
        return new PortfolioAttribution(
            Programme: SwitchProgrammes.Of(f) ?? SwitchProgrammes.Corporate,
            Season: f.Season ?? source?.Season ?? feed?.Season,
            State: fromFeed ? feed!.State : source?.State ?? feed?.State,
            Lga: fromFeed ? feed!.Lga : source?.Lga ?? feed?.Lga,
            Region: source?.Region,
            BranchId: source?.BranchId,
            BranchName: source?.BranchName,
            Commodity: feed?.Crops ?? source?.Commodity,
            LegalBorrowerBasis: LegalBorrowerBasis(f.BorrowerType),
            ContingentUnassigned: feed?.UnassignedEopValue,
            RecoveryOfficerUserId: officerId,
            RecoveryOfficerName: officer);
    }

    public static string LegalBorrowerBasis(FacilityBorrowerType type) => type switch
    {
        FacilityBorrowerType.Fac => "FAC (booked facility)",
        FacilityBorrowerType.Esp => "ESP (NAPEIFP legal borrower)",
        FacilityBorrowerType.Cooperative => "Cooperative (CPF legal borrower)",
        FacilityBorrowerType.CooperativeMember => "Cooperative member (CPF legal borrower)",
        FacilityBorrowerType.Corporate => "Company",
        _ => "Individual",
    };

    /// <summary>The facility's recovery row: the calendar month to the as-of date, from the mirror rows read by the extraction time.</summary>
    public static PortfolioRecoverySnapshot Recovery(FacilityRiskSnapshot risk, PortfolioRiskInput input, IReadOnlyList<LoanFinancialEvent> events, DateOnly asOf,
        DateTime extractedAt, IReadOnlySet<string> mixed, decimal pending, decimal unapplied, (Guid? OfficerId, string? Officer) officer)
    {
        var start = PortfolioRecoverySnapshot.PeriodStartOf(asOf);
        var period = PortfolioRecovery.Classify(events, start, asOf, extractedAt, mixed);
        var lifetime = PortfolioRecovery.Classify(events, DateOnly.MinValue, asOf, extractedAt, mixed);
        decimal? due = null, paid = null;
        if (input.Schedule.Count > 0 && risk.ExposureStatus is PortfolioExposureStatus.Included or PortfolioExposureStatus.Closed)
        {
            var inPeriod = input.Schedule.Where(r => r.DueDate >= start && r.DueDate <= asOf).ToList();
            due = inPeriod.Sum(r => r.TotalDue);
            paid = inPeriod.Sum(r => r.TotalPaid);
        }
        return PortfolioRecoverySnapshot.Create(risk, start, asOf, period, lifetime.Net, pending, unapplied, due, paid, officer.OfficerId, officer.Officer);
    }

    /// <summary>The snapshot's own reconciliation with the repayment module (LR-005) and the postings (LR-013), §12.</summary>
    private sealed class ReconciliationTotals
    {
        private decimal _projectionOutstanding, _mirrorOutstanding, _recordedDrawn, _projectionDrawn, _projectionReversed, _mirrorReversed,
            _projectionRepaid, _mirrorRepaid;
        private int _outstandingDiffs, _drawnDiffs, _reversalDiffs, _repaidDiffs;

        public void Add(CreditFacility f, LoanBalanceProjection? p, FacilityRiskSnapshot risk, IReadOnlyList<LoanFinancialEvent> events, DateTime seenBy, DateOnly asOf)
        {
            if (risk.ExposureStatus is not (PortfolioExposureStatus.Included or PortfolioExposureStatus.Closed) || p is null || !p.IsAvailable)
                return;
            var seen = events.Where(e => e.FirstSeenAt <= seenBy).ToList();
            if (p.OutstandingPrincipal is { } po && seen.Count > 0)
            {
                var mo = ServicingReconciliationRules.OutstandingPrincipal(seen);
                _projectionOutstanding += po;
                _mirrorOutstanding += mo;
                if (mo != po) _outstandingDiffs++;
            }
            if (p.DrawnPrincipal is { } pd)
            {
                _projectionDrawn += pd;
                _recordedDrawn += f.DrawnPrincipal ?? 0m;
                if ((f.DrawnPrincipal ?? 0m) != pd) _drawnDiffs++;
            }
            if (p.ReversedRepaymentsTotal is { } pr)
            {
                var mr = BalanceProjectionBuilder.ReversedRepayments(seen);
                _projectionReversed += pr;
                _mirrorReversed += mr;
                if (mr != pr) _reversalDiffs++;
            }
            if (p.ConfirmedRepaymentsTotal is { } pc)
            {
                var mc = ServicingReconciliationRules.ConfirmedRepayments(seen);
                _projectionRepaid += pc;
                _mirrorRepaid += mc;
                if (mc != pc) _repaidDiffs++;
            }
        }

        public List<PortfolioSnapshotCheck> Checks(int registerCount, int rowCount, IReadOnlyList<string> postingsMissing, int held)
        {
            static string M(decimal v) => PortfolioSnapshotCheck.Money(v);
            return
            [
                PortfolioSnapshotCheck.Of("Facility count", "Facility register", registerCount.ToString(), rowCount.ToString(),
                    "Every facility in the register (all but cancelled or never booked) has exactly one row."),
                PortfolioSnapshotCheck.Of("Drawn principal", "LR-003 facility register", M(_recordedDrawn), M(_projectionDrawn),
                    $"What the CRMS recorded as drawn against what core banking disbursed; {_drawnDiffs} facilities differ."),
                PortfolioSnapshotCheck.Of("Outstanding principal", "LR-005 mirror", M(_projectionOutstanding), M(_mirrorOutstanding),
                    $"Core banking's outstanding principal against drawn less repaid in the CRMS's mirror; {_outstandingDiffs} facilities differ."),
                PortfolioSnapshotCheck.Of("Confirmed repayments", "LR-005 mirror", M(_projectionRepaid), M(_mirrorRepaid),
                    $"Repayments in core banking's balance against those in the mirror; {_repaidDiffs} facilities differ."),
                PortfolioSnapshotCheck.Of("Reversals", "LR-005 mirror", M(_projectionReversed), M(_mirrorReversed),
                    $"Reversed repayments in core banking's balance against those in the mirror; {_reversalDiffs} facilities differ."),
                PortfolioSnapshotCheck.Of("Confirmed postings mirrored", "LR-013 postings", "0", postingsMissing.Count.ToString(),
                    postingsMissing.Count == 0 ? "Every confirmed repayment posting is in the mirror."
                        : "Confirmed postings not yet in the mirror: " + string.Join(", ", postingsMissing.Take(20))),
                PortfolioSnapshotCheck.Of("Historical opening balances", "LR-015 certification", "0", held.ToString(),
                    held == 0 ? "No historical facility is waiting for certification."
                        : $"{held} historical facilities are held out of every total until their opening position is certified.",
                    held == 0 ? PortfolioCheckStatus.Passed : PortfolioCheckStatus.NotChecked),
            ];
        }
    }

    // ── Replay (PORT-028) ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Builds a snapshot again from what it recorded (the facility facts and attribution on each row, the exact projection version, the
    /// policy it applied and the mirror rows read by its extraction time) and compares the result with what was stored. The stored snapshot
    /// is never changed by this.
    /// </summary>
    public async Task<ApplicationResult<PortfolioReplayDto>> ReplayAsync(Guid snapshotId, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct))
            return ApplicationResult<PortfolioReplayDto>.Failure(PortfolioAccessService.NotEnabled);
        var scope = await _access.ScopeAsync(userId, ct);
        if (!scope.CanManageSnapshots && !scope.AllProgrammes)
            return ApplicationResult<PortfolioReplayDto>.Failure(PortfolioAccess.NotAllowed);
        var snapshot = await _repo.GetSnapshotAsync(snapshotId, ct);
        if (snapshot is null || snapshot.Status is not (PortfolioSnapshotStatus.Complete or PortfolioSnapshotStatus.Superseded))
            return ApplicationResult<PortfolioReplayDto>.Failure("Snapshot not found, or not complete.");

        var result = await ReplayCoreAsync(snapshot, ct);
        await _access.AuditAsync("Snapshot", PortfolioAuditAction.ReplayChecked, userId, userName, null, snapshot.SnapshotReference,
            result.Same ? "Same" : "Different", string.Join("; ", result.Differences.Take(10)), result.Facilities, result.ReplayedHash, ct);
        return ApplicationResult<PortfolioReplayDto>.Success(result);
    }

    public async Task<PortfolioReplayDto> ReplayCoreAsync(PortfolioReportingSnapshot snapshot, CancellationToken ct = default)
    {
        var policy = PortfolioPolicyJson.Read(snapshot.PolicyJson);
        var stored = await _repo.GetRiskRowsAsync(snapshot.Id, PortfolioRowFilter.All, ct);
        var storedRecovery = (await _repo.GetRecoveryRowsAsync(snapshot.Id, PortfolioRowFilter.All, ct)).ToDictionary(r => r.FacilityId);
        var tally = new PortfolioTally(policy.ParThresholds);
        var differences = new List<string>();
        foreach (var chunk in stored.Chunk(Math.Max(1, PageSize)))
        {
            var projections = await _repo.GetProjectionsByIdAsync(chunk.Where(r => r.ProjectionId != null).Select(r => r.ProjectionId!.Value).ToList(), ct);
            var events = await _repo.GetEventsAsync(chunk.Select(r => r.FacilityId).ToList(), ct);
            foreach (var row in chunk)
            {
                var p = row.ProjectionId is { } pid ? projections.GetValueOrDefault(pid) : null;
                var attribution = new PortfolioAttribution(row.Programme, row.Season, row.State, row.Lga, row.Region, row.BranchId, row.BranchName,
                    row.Commodity, row.LegalBorrowerBasis, row.ContingentUnassigned);
                var input = new PortfolioRiskInput(PortfolioFacilityFacts.Of(row), p, Schedule(p), attribution, row.OpeningStatus);
                var again = FacilityRiskSnapshot.Build(snapshot.Id, snapshot.AsOfDate, snapshot.RestatementVersion, snapshot.ExtractedAt, input, policy);
                tally.Add(again);
                if (again.RowHash != row.RowHash)
                    differences.Add($"{row.FacilityReference}: figures differ");
                if (storedRecovery.TryGetValue(row.FacilityId, out var rec))
                {
                    var net = PortfolioRecovery.Classify(events.GetValueOrDefault(row.FacilityId) ?? [], rec.PeriodStart, rec.PeriodEnd, snapshot.ExtractedAt).Net;
                    if (net != rec.NetRecovered)
                        differences.Add($"{row.FacilityReference}: recovered {PortfolioSnapshotCheck.Money(rec.NetRecovered)} stored, {PortfolioSnapshotCheck.Money(net)} replayed");
                }
            }
        }
        var same = differences.Count == 0 && tally.ContentHash == snapshot.ContentHash;
        return new PortfolioReplayDto(snapshot.SnapshotReference, same, snapshot.ContentHash, tally.ContentHash, stored.Count, differences);
    }

    public async Task<ApplicationResult<List<PortfolioSnapshotDto>>> GetSnapshotsAsync(Guid userId, int take, CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct))
            return ApplicationResult<List<PortfolioSnapshotDto>>.Failure(PortfolioAccessService.NotEnabled);
        var scope = await _access.ScopeAsync(userId, ct);
        if (!scope.CanView && !scope.CanManageSnapshots)
            return ApplicationResult<List<PortfolioSnapshotDto>>.Failure(PortfolioAccess.NotAllowed);
        return ApplicationResult<List<PortfolioSnapshotDto>>.Success((await _repo.GetSnapshotsAsync(Math.Clamp(take, 1, 500), ct)).Select(ToDto).ToList());
    }

    public static PortfolioSnapshotDto ToDto(PortfolioReportingSnapshot s) => new(s.Id, s.SnapshotReference, s.AsOfDate, s.RestatementVersion,
        s.Status.ToString(), s.ReconciliationStatus.ToString(), s.Trigger.ToString(), s.ExtractedAt, s.CompletedAt, s.SourceWatermark, s.ProjectionWatermark,
        s.ProjectionSetHash, s.PolicyVersion, s.ContentHash, s.FacilityCount, s.HeldCount, s.UnavailableCount, s.StaleCount, s.MismatchCount, s.BuiltByName,
        s.RestatementReason, s.SupersededBySnapshotId, s.Error);
}
