using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using static CRMS.Infrastructure.Tests.Portfolio.PortfolioHarness;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>
/// CRMS-LR-017 snapshots (§11, §12, §13): what each records, that it reconciles against LR-005 and LR-013, that it is never edited and changes
/// only by restatement, that it replays to the same figures, and that freshness and reconciliation status are always shown.
/// </summary>
public class PortfolioSnapshotTests
{
    [Fact]
    public async Task P_SNAP_and_P_TBL_a_snapshot_records_its_as_of_extraction_watermark_projection_set_policy_and_totals()
    {
        var h = new PortfolioHarness(nameof(P_SNAP_and_P_TBL_a_snapshot_records_its_as_of_extraction_watermark_projection_set_policy_and_totals));
        var f = h.Facility("S-1", 1_000_000m, 1_000_000m);
        h.Disbursement(f, 1_000_000m, new DateOnly(2026, 9, 1));
        h.Balance(f, 1_000_000m);

        var s = await h.SnapshotAsync();
        var stored = h.Db.PortfolioReportingSnapshots.Include(x => x.Totals).Include(x => x.Checks).Single(x => x.Id == s.Id);

        Assert.Equal("PS-20261207-1", stored.SnapshotReference);
        Assert.Equal(Today, stored.AsOfDate);
        Assert.Equal(Now, stored.ExtractedAt);
        Assert.NotNull(stored.SourceWatermark);
        Assert.NotNull(stored.ProjectionWatermark);
        Assert.Equal(64, stored.ProjectionSetHash.Length);
        Assert.Contains("ArrearsBuckets@v0", stored.PolicyVersion);
        Assert.Equal(PortfolioSnapshotStatus.Complete, stored.Status);
        Assert.Equal(1, stored.FacilityCount);
        Assert.Single(stored.Totals);
        Assert.NotEmpty(stored.Checks);
        // The issue's tables: snapshot, facility risk, recovery, recovery case, audit.
        Assert.Single(h.Db.FacilityRiskSnapshots.Where(r => r.PortfolioSnapshotId == s.Id));
        Assert.Single(h.Db.PortfolioRecoverySnapshots.Where(r => r.PortfolioSnapshotId == s.Id));
        Assert.Contains(h.Db.PortfolioReportingAudits, a => a.Action == PortfolioAuditAction.SnapshotBuilt && a.SnapshotReference == stored.SnapshotReference);
    }

    [Fact]
    public void P_TBL_the_database_holds_one_row_per_facility_per_as_of_date_and_one_snapshot_per_date_and_version()
    {
        using var db = CRMS.Infrastructure.Tests.Servicing.FacilityTestCases.NewDb(nameof(P_TBL_the_database_holds_one_row_per_facility_per_as_of_date_and_one_snapshot_per_date_and_version));
        bool Unique(Type t, params string[] cols) => db.Model.FindEntityType(t)!.GetIndexes()
            .Any(i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(cols));

        Assert.True(Unique(typeof(PortfolioReportingSnapshot), nameof(PortfolioReportingSnapshot.AsOfDate), nameof(PortfolioReportingSnapshot.RestatementVersion)));
        Assert.True(Unique(typeof(FacilityRiskSnapshot), nameof(FacilityRiskSnapshot.FacilityId), nameof(FacilityRiskSnapshot.AsOfDate),
            nameof(FacilityRiskSnapshot.RestatementVersion)));
        Assert.True(Unique(typeof(FacilityRiskSnapshot), nameof(FacilityRiskSnapshot.PortfolioSnapshotId), nameof(FacilityRiskSnapshot.FacilityId)));
        Assert.True(Unique(typeof(PortfolioRecoverySnapshot), nameof(PortfolioRecoverySnapshot.PortfolioSnapshotId), nameof(PortfolioRecoverySnapshot.FacilityId),
            nameof(PortfolioRecoverySnapshot.ReportingPeriod)));
        Assert.True(Unique(typeof(RecoveryCase), nameof(RecoveryCase.OpenFacilityKey)));
        Assert.True(Unique(typeof(PortfolioFacilityAttribute), nameof(PortfolioFacilityAttribute.Source), nameof(PortfolioFacilityAttribute.MessageId)));
        Assert.True(Unique(typeof(PortfolioAccessGrant), nameof(PortfolioAccessGrant.ActiveKey)));
        // Money is decimal(18,2).
        Assert.Equal(2, db.Model.FindEntityType(typeof(FacilityRiskSnapshot))!.FindProperty(nameof(FacilityRiskSnapshot.OutstandingPrincipal))!.GetScale());
        Assert.Equal(18, db.Model.FindEntityType(typeof(PortfolioRecoverySnapshot))!.FindProperty(nameof(PortfolioRecoverySnapshot.NetRecovered))!.GetPrecision());
    }

    [Fact]
    public async Task P_SNAP_a_reported_date_is_never_taken_again_and_changes_only_by_restatement_which_keeps_the_original()
    {
        var h = new PortfolioHarness(nameof(P_SNAP_a_reported_date_is_never_taken_again_and_changes_only_by_restatement_which_keeps_the_original));
        var f = h.Facility("S-2", 1_000_000m, 1_000_000m);
        h.Balance(f, 1_000_000m);
        var first = await h.SnapshotAsync();

        Assert.False((await h.Snapshots.BuildAsync(null, PortfolioSnapshotTrigger.Manual, Risk, "Risk")).IsSuccess);
        Assert.False((await h.Snapshots.RestateAsync(Today, "", Risk, "Risk")).IsSuccess);                  // a reason is required
        Assert.False((await h.Snapshots.RestateAsync(Today, "Late posting", Admin, "Admin")).IsSuccess);    // an administrator cannot restate

        h.Balance(f, 950_000m);   // core banking's balance was corrected
        var restated = await h.Ok(h.Snapshots.RestateAsync(Today, "Late posting corrected", FcChecker, "FC"));

        Assert.Equal(2, restated.RestatementVersion);
        var old = h.Db.PortfolioReportingSnapshots.Single(s => s.Id == first.Id);
        Assert.Equal(PortfolioSnapshotStatus.Superseded, old.Status);
        Assert.Equal(restated.Id, old.SupersededBySnapshotId);
        Assert.Equal(1_000_000m, h.Row(first.Id, f).OutstandingPrincipal);     // the original rows are as they were
        Assert.Equal(950_000m, h.Row(restated.Id, f).OutstandingPrincipal);
        var current = await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None));
        Assert.Equal(restated.Reference, current.Provenance.SnapshotReference);
        Assert.Contains(h.Db.PortfolioReportingAudits, a => a.Action == PortfolioAuditAction.SnapshotRestated && a.Detail == "Late posting corrected");
    }

    [Fact]
    public async Task PORT_028_and_DOD_09_a_snapshot_replayed_from_what_it_recorded_gives_the_same_figures_after_the_loan_moved_on()
    {
        var h = new PortfolioHarness(nameof(PORT_028_and_DOD_09_a_snapshot_replayed_from_what_it_recorded_gives_the_same_figures_after_the_loan_moved_on));
        var f = h.Facility("S-3", 2_000_000m, 2_000_000m);
        var g = h.Facility("S-4", 1_000_000m, null);
        h.Disbursement(f, 2_000_000m, new DateOnly(2026, 9, 1));
        h.Repayment(f, 100_000m, new DateOnly(2026, 12, 2), RepaymentChannel.Teller);
        h.Balance(f, 1_900_000m, schedule: [Line(1, Today.AddDays(-12), 200_000m, paid: 100_000m)], repaid: 100_000m);
        var s = await h.SnapshotAsync();

        // Later: a newer balance, another repayment, a policy change.
        h.Repayment(f, 100_000m, Today, RepaymentChannel.Teller, seenAt: Now.AddMinutes(30));
        h.Balance(f, 1_800_000m, schedule: [Line(1, Today.AddDays(-12), 200_000m, paid: 200_000m)], readAt: Now.AddMinutes(30));
        await PortfolioArrearsTests.SetPolicyAsync(h, CRMS.Domain.Aggregates.Servicing.ServicingPolicyKeys.PortfolioGraceDays, "30");

        var replay = await h.Ok(h.Snapshots.ReplayAsync(s.Id, Risk, "Risk"));

        Assert.True(replay.Same, string.Join("; ", replay.Differences));
        Assert.Equal(s.ContentHash, replay.ReplayedHash);
        Assert.Equal(2, replay.Facilities);
        Assert.Contains(h.Db.PortfolioReportingAudits, a => a.Action == PortfolioAuditAction.ReplayChecked && a.Outcome == "Same");
    }

    [Fact]
    public async Task PORT_023_and_P_RECON_a_difference_from_core_banking_shows_as_a_mismatch_with_its_exception_and_failed_check()
    {
        var h = new PortfolioHarness(nameof(PORT_023_and_P_RECON_a_difference_from_core_banking_shows_as_a_mismatch_with_its_exception_and_failed_check));
        var f = h.Facility("S-5", 3_000_000m, 3_000_000m);
        h.Disbursement(f, 3_000_000m, new DateOnly(2026, 9, 1));
        // Core banking says 2,700,000 outstanding; the CRMS's mirror holds no repayment, so drawn less repaid is 3,000,000.
        h.Balance(f, 2_700_000m, status: ServicingReconciliationStatus.Mismatch, openExceptions: 1);

        var s = await h.SnapshotAsync();
        var summary = await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None));

        Assert.Equal("Mismatch", s.ReconciliationStatus);
        Assert.Equal(1, s.Mismatch);
        var check = summary.Checks.Single(c => c.Name == "Outstanding principal");
        Assert.Equal("Failed", check.Status);
        Assert.Equal("LR-005 mirror", check.Against);
        Assert.Contains(summary.Provenance.Warnings, w => w.Contains("do not reconcile"));
        Assert.Single((await h.Ok(h.Queries.GetFacilitiesAsync(Risk, "Risk", new PortfolioFilterInput(Reconciliation: "Mismatch"), 1, 10, null))).Rows);
    }

    [Fact]
    public async Task P_RECON_a_confirmed_posting_missing_from_the_mirror_fails_the_LR_013_check()
    {
        var h = new PortfolioHarness(nameof(P_RECON_a_confirmed_posting_missing_from_the_mirror_fails_the_LR_013_check));
        var f = h.Facility("S-6", 1_000_000m, 1_000_000m);
        h.Balance(f, 1_000_000m);
        var i = CRMS.Domain.Aggregates.Posting.FinancialPostingInstruction.Create(new CRMS.Domain.Aggregates.Posting.PostingInstructionDraft(
            CRMS.Domain.Aggregates.Posting.FinancialTransactionType.CashRepayment, CRMS.Domain.Aggregates.Posting.PostingSourceSystem.Crms, "rcpt-1", f.Id,
            f.FacilityReference, "RHSHF", null, 50_000m, "NGN", Today, Guid.NewGuid(), 1), Guid.NewGuid(), "test", Now.AddDays(-1)).Value;
        CRMS.Infrastructure.Tests.Servicing.FacilityTestCases.Set(i, "Status", CRMS.Domain.Aggregates.Posting.PostingStatus.Confirmed);
        h.Db.FinancialPostingInstructions.Add(i);
        h.Db.SaveChanges();

        var s = await h.SnapshotAsync();
        var check = (await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None))).Checks.Single(c => c.Name == "Confirmed postings mirrored");

        Assert.Equal("Failed", check.Status);
        Assert.Equal("1", check.Actual);
        Assert.Equal("Mismatch", s.ReconciliationStatus);
    }

    [Fact]
    public async Task PORT_024_and_DOD_10_stale_figures_and_an_old_snapshot_are_warned_and_never_shown_as_current()
    {
        var h = new PortfolioHarness(nameof(PORT_024_and_DOD_10_stale_figures_and_an_old_snapshot_are_warned_and_never_shown_as_current));
        var fresh = h.Facility("S-7", 1_000_000m, 1_000_000m);
        var stale = h.Facility("S-8", 2_000_000m, 2_000_000m);
        var down = h.Facility("S-9", 3_000_000m, 3_000_000m);
        h.Balance(fresh, 1_000_000m);
        h.Balance(stale, 2_000_000m, readAt: Now.AddDays(-3));
        h.Unreadable(down);
        var s = await h.SnapshotAsync(Today.AddDays(-3));

        var summary = await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None));

        Assert.True(summary.Provenance.IsStale);
        Assert.Contains(summary.Provenance.Warnings, w => w.Contains("3 days ago"));
        Assert.Contains(summary.Provenance.Warnings, w => w.Contains("older than the freshness limit"));
        Assert.Contains(summary.Provenance.Warnings, w => w.Contains("could not be read"));
        Assert.Equal(PortfolioExposureStatus.Unavailable, h.Row(s.Id, down).ExposureStatus);
        Assert.Null(h.Row(s.Id, down).OutstandingPrincipal);                    // never a zero in place of an unknown
        var ngn = summary.ByCurrency.Single();
        Assert.Equal(3_000_000m, ngn.OutstandingPrincipal);                     // the unreadable facility is not counted
        Assert.Equal(2_000_000m, ngn.StaleOutstandingPrincipal);                // the stale part is shown apart
        Assert.Equal("Partial", summary.Provenance.ReconciliationStatus);
    }

    [Fact]
    public async Task P_SNAP_the_scheduled_run_takes_one_snapshot_a_day_after_the_snapshot_hour_and_only_with_the_switch_on()
    {
        var h = new PortfolioHarness(nameof(P_SNAP_the_scheduled_run_takes_one_snapshot_a_day_after_the_snapshot_hour_and_only_with_the_switch_on));
        var f = h.Facility("S-10", 1_000_000m, 1_000_000m);
        h.Balance(f, 1_000_000m);

        h.Switches.On.Clear();
        Assert.Null(await h.Snapshots.EnsureDailyAsync());
        Assert.False((await h.Snapshots.BuildAsync(null, PortfolioSnapshotTrigger.Manual, Risk, "Risk")).IsSuccess);
        h.Switches.On.Add(CRMS.Domain.Aggregates.Servicing.FinancialSwitchNames.PortfolioFinancialReportingEnabled);

        h.Clock.Now = new DateTime(2026, 12, 7, 4, 0, 0, DateTimeKind.Utc);   // 05:00 in Lagos, before the 06:00 default
        Assert.Null(await h.Snapshots.EnsureDailyAsync());
        h.Clock.Now = Now;
        var taken = await h.Snapshots.EnsureDailyAsync();
        Assert.NotNull(taken);
        Assert.Equal("Scheduled", taken!.Trigger);
        Assert.Null(await h.Snapshots.EnsureDailyAsync());                    // once a day
        Assert.Single(h.Db.PortfolioReportingSnapshots);
    }

    private sealed class BrokenOpening : IPortfolioOpeningCertification
    {
        public bool Broken { get; set; } = true;
        public Task<Dictionary<Guid, PortfolioOpeningStatus>> GetAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default) =>
            Broken ? throw new InvalidOperationException("The certification reader is down.")
                : Task.FromResult(facilityIds.ToDictionary(id => id, _ => PortfolioOpeningStatus.NotHistorical));
    }

    [Fact]
    public async Task P_SNAP_a_scheduled_build_that_keeps_failing_backs_off_instead_of_leaving_a_failed_row_every_pass()
    {
        var opening = new BrokenOpening();
        var h = new PortfolioHarness(nameof(P_SNAP_a_scheduled_build_that_keeps_failing_backs_off_instead_of_leaving_a_failed_row_every_pass), opening);
        var f = h.Facility("S-11", 1_000_000m, 1_000_000m);
        h.Balance(f, 1_000_000m);

        // A day of the worker's 15-minute passes (10:00 to 23:45 UTC) with the build failing every time.
        for (var pass = 0; pass < 56; pass++)
        {
            h.Clock.Now = Now.AddMinutes(15 * pass);
            Assert.Null(await h.Snapshots.EnsureDailyAsync());
        }
        var failed = h.Db.PortfolioReportingSnapshots.AsNoTracking().Where(s => s.Status == PortfolioSnapshotStatus.Failed).ToList();
        // 10:00, 10:30, 11:30, 13:30 and 17:30 UTC; the next would be 23:30, already the next bank day in Lagos, before its
        // snapshot hour. Five, not fifty-six.
        Assert.Equal(5, failed.Count);
        Assert.Equal(TimeSpan.FromMinutes(30), PortfolioSnapshotService.RetryWait(1));
        Assert.Equal(TimeSpan.FromHours(6), PortfolioSnapshotService.RetryWait(9));

        // Once the cause is gone the next due try takes the day's snapshot; a person need not wait at all.
        opening.Broken = false;
        h.Clock.Now = Now.AddDays(1).Date.AddHours(5).AddMinutes(30);    // 06:30 in Lagos the next day: a new day, no failures yet
        Assert.NotNull(await h.Snapshots.EnsureDailyAsync());
        Assert.True((await h.Snapshots.BuildAsync(Today, PortfolioSnapshotTrigger.Manual, Risk, "Risk")).IsSuccess);
    }

    [Fact]
    public async Task P_SNAP_a_snapshot_for_a_day_still_to_come_is_refused()
    {
        var h = new PortfolioHarness(nameof(P_SNAP_a_snapshot_for_a_day_still_to_come_is_refused));
        Assert.False((await h.Snapshots.BuildAsync(Today.AddDays(1), PortfolioSnapshotTrigger.Manual, Risk, "Risk")).IsSuccess);
    }
}
