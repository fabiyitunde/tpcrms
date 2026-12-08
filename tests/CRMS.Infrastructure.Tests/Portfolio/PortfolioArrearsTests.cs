using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using static CRMS.Infrastructure.Tests.Portfolio.PortfolioHarness;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>
/// CRMS-LR-017 days past due, arrears bands and portfolio at risk (§5, §6): the rule applied to core banking's own schedule, with the
/// bank's grace and due-date settings, and PAR on the whole principal of each qualifying facility.
/// </summary>
public class PortfolioArrearsTests
{
    [Fact]
    public void P_DPD_days_past_due_is_the_as_of_date_less_the_effective_due_date_never_below_zero()
    {
        var due = new DateOnly(2026, 11, 6);
        Assert.Equal(31, PortfolioArrears.DaysPastDue(Today, due));
        Assert.Equal(0, PortfolioArrears.DaysPastDue(Today, Today.AddDays(5)));
        // A due date on Saturday 5 December falls due Monday 7 December under the business-day rule.
        var saturday = new DateOnly(2026, 12, 5);
        Assert.Equal(new DateOnly(2026, 12, 7), PortfolioArrears.EffectiveDueDate(saturday, 0, PortfolioDueDateRule.NextBusinessDay));
        Assert.Equal(saturday, PortfolioArrears.EffectiveDueDate(saturday, 0, PortfolioDueDateRule.Calendar));
        Assert.Equal(new DateOnly(2026, 12, 12), PortfolioArrears.EffectiveDueDate(saturday, 5, PortfolioDueDateRule.NextBusinessDay));
    }

    [Fact]
    public void P_DPD_the_bands_are_a_setting_and_default_to_current_1_30_31_60_61_90_91_180_and_over_180()
    {
        var bands = PortfolioArrears.ParseBands(["0", "1-30", "31-60", "61-90", "91-180", "181+"]);
        Assert.Equal(["Current", "1–30 days", "31–60 days", "61–90 days", "91–180 days", "Over 180 days"], bands.Select(b => b.Label));
        Assert.Equal("0", PortfolioArrears.BandFor(0, bands).Code);
        Assert.Equal("1-30", PortfolioArrears.BandFor(1, bands).Code);
        Assert.Equal("31-60", PortfolioArrears.BandFor(31, bands).Code);
        Assert.Equal("181+", PortfolioArrears.BandFor(400, bands).Code);

        var bankOwn = PortfolioArrears.ParseBands(["0", "1-90", "91+"]);
        Assert.Equal("1-90", PortfolioArrears.BandFor(60, bankOwn).Code);
        Assert.Equal(PortfolioArrears.Default, PortfolioArrears.ParseBands(["nonsense"]));
    }

    [Fact]
    public async Task PORT_008_and_DOD_03_a_facility_inside_its_grace_is_due_but_not_overdue()
    {
        var h = new PortfolioHarness(nameof(PORT_008_and_DOD_03_a_facility_inside_its_grace_is_due_but_not_overdue));
        await SetPolicyAsync(h, ServicingPolicyKeys.PortfolioGraceDays, "5");
        var f = h.Facility("RHSHF-0100", 2_000_000m, 2_000_000m);
        h.Balance(f, 2_000_000m, schedule: [Line(1, Today.AddDays(-3), 1_000_000m), Line(2, Today.AddDays(27), 1_000_000m)]);

        var row = h.Row((await h.SnapshotAsync()).Id, f);

        Assert.Equal(1_000_000m, row.AmountDue);
        Assert.Equal(0m, row.AmountOverdue);
        Assert.Equal(0, row.DaysPastDue);
        Assert.True(row.InGrace);
        Assert.Equal("0", row.ArrearsBucket);
        Assert.Equal(Today.AddDays(2), row.EffectiveDueDate);
    }

    [Fact]
    public async Task PORT_009_and_EXP_007_an_instalment_one_day_late_is_one_day_past_due_and_overdue()
    {
        var h = new PortfolioHarness(nameof(PORT_009_and_EXP_007_an_instalment_one_day_late_is_one_day_past_due_and_overdue));
        var f = h.Facility("RHSHF-0101", 2_000_000m, 2_000_000m);
        h.Balance(f, 2_000_000m, schedule: [Line(1, Today.AddDays(-1), 1_000_000m), Line(2, Today.AddDays(29), 1_000_000m)]);

        var row = h.Row((await h.SnapshotAsync()).Id, f);

        Assert.Equal(1, row.DaysPastDue);
        Assert.Equal(1_000_000m, row.AmountOverdue);
        Assert.Equal("1-30", row.ArrearsBucket);
        Assert.False(row.InGrace);
    }

    [Fact]
    public async Task PORT_010_PORT_012_P_PAR_and_DOD_04_thirty_one_days_late_is_in_PAR30_on_the_whole_principal()
    {
        var h = new PortfolioHarness(nameof(PORT_010_PORT_012_P_PAR_and_DOD_04_thirty_one_days_late_is_in_PAR30_on_the_whole_principal));
        var late = h.Facility("RHSHF-0102", 6_000_000m, 6_000_000m);
        var current = h.Facility("RHSHF-0103", 4_000_000m, 4_000_000m);
        // 31 days late on one 500,000 instalment; 6,000,000 of principal outstanding.
        h.Balance(late, 6_000_000m, schedule: [Line(1, Today.AddDays(-31), 500_000m), Line(2, Today.AddDays(30), 500_000m)]);
        h.Balance(current, 4_000_000m, schedule: [Line(1, Today.AddDays(10), 500_000m)]);

        var s = await h.SnapshotAsync();
        Assert.Equal(31, h.Row(s.Id, late).DaysPastDue);
        Assert.Equal("31-60", h.Row(s.Id, late).ArrearsBucket);

        var ageing = await h.Ok(h.Queries.GetAgeingAsync(Risk, "Risk", PortfolioFilterInput.None));
        var par = ageing.Par.Single().Par.ToDictionary(p => p.Threshold);
        // PAR30 = 6,000,000 (the whole principal, not the 500,000 overdue) / 10,000,000 × 100.
        Assert.Equal(6_000_000m, par[30].Numerator);
        Assert.Equal(10_000_000m, par[30].Denominator);
        Assert.Equal(60m, par[30].Ratio);
        Assert.Equal(60m, par[1].Ratio);
        Assert.Equal(0m, par[60].Ratio);
        Assert.Equal(0m, par[90].Ratio);
        // The snapshot's stored totals say the same.
        var stored = h.Db.PortfolioSnapshotTotals.Single(t => t.PortfolioSnapshotId == s.Id).Par.Single(p => p.Threshold == 30);
        Assert.Equal(60m, stored.Ratio);
    }

    [Fact]
    public async Task PORT_011_a_partial_payment_reduces_the_overdue_amount_by_core_banking_allocation()
    {
        var h = new PortfolioHarness(nameof(PORT_011_a_partial_payment_reduces_the_overdue_amount_by_core_banking_allocation));
        var f = h.Facility("RHSHF-0104", 3_000_000m, 3_000_000m);
        // Core banking applied a 600,000 payment to the oldest instalment first (its waterfall); 400,000 of it stays overdue.
        h.Balance(f, 2_400_000m, schedule:
        [
            Line(1, Today.AddDays(-45), 1_000_000m, paid: 600_000m),
            Line(2, Today.AddDays(-15), 1_000_000m),
            Line(3, Today.AddDays(15), 1_000_000m),
        ]);

        var row = h.Row((await h.SnapshotAsync()).Id, f);

        Assert.Equal(1_400_000m, row.AmountOverdue);
        Assert.Equal(45, row.DaysPastDue);           // the oldest instalment is still partly unpaid
        Assert.Equal(Today.AddDays(-45), row.OldestUnpaidDueDate);
    }

    [Fact]
    public async Task P_MOD_D_and_P_PHASE_2_the_ageing_table_counts_each_band_and_lists_loans_approaching_their_due_date()
    {
        var h = new PortfolioHarness(nameof(P_MOD_D_and_P_PHASE_2_the_ageing_table_counts_each_band_and_lists_loans_approaching_their_due_date));
        var a = h.Facility("A-1", 1_000_000m, 1_000_000m);
        var b = h.Facility("A-2", 1_000_000m, 1_000_000m);
        var c = h.Facility("A-3", 1_000_000m, 1_000_000m);
        h.Balance(a, 1_000_000m, schedule: [Line(1, Today.AddDays(7), 100_000m)]);
        h.Balance(b, 1_000_000m, schedule: [Line(1, Today.AddDays(-70), 100_000m)]);
        h.Balance(c, 1_000_000m, schedule: [Line(1, Today.AddDays(-200), 100_000m)]);
        await h.SnapshotAsync();

        var ageing = await h.Ok(h.Queries.GetAgeingAsync(Risk, "Risk", PortfolioFilterInput.None, approachingDays: 14));

        Assert.Equal(1, ageing.Bands.Single(x => x.Code == "0").Facilities);
        Assert.Equal(1, ageing.Bands.Single(x => x.Code == "61-90").Facilities);
        Assert.Equal(1, ageing.Bands.Single(x => x.Code == "181+").Facilities);
        Assert.Equal(100_000m, ageing.Bands.Single(x => x.Code == "61-90").AmountOverdue);
        Assert.Equal(["A-1"], ageing.ApproachingDue.Select(r => r.FacilityReference));
        Assert.Equal(6, ageing.Bands.Count);
    }

    [Fact]
    public async Task P_DPD_a_policy_change_applies_to_the_next_snapshot_and_is_recorded_with_its_version()
    {
        var h = new PortfolioHarness(nameof(P_DPD_a_policy_change_applies_to_the_next_snapshot_and_is_recorded_with_its_version));
        var f = h.Facility("A-9", 1_000_000m, 1_000_000m);
        h.Balance(f, 1_000_000m, schedule: [Line(1, Today.AddDays(-10), 100_000m)]);
        var first = await h.SnapshotAsync(Today.AddDays(-1));
        Assert.Contains("PortfolioGraceDays@v0", first.PolicyVersion);
        Assert.Equal(9, h.Row(first.Id, f).DaysPastDue);

        await SetPolicyAsync(h, ServicingPolicyKeys.PortfolioGraceDays, "15");
        var second = await h.SnapshotAsync();

        Assert.Contains("PortfolioGraceDays@v1", second.PolicyVersion);
        Assert.Equal(0, h.Row(second.Id, f).DaysPastDue);
        Assert.Equal(9, h.Row(first.Id, f).DaysPastDue);   // the reported snapshot is untouched
    }

    /// <summary>Approves a servicing policy value by two people, as Admin > Financial Controls would.</summary>
    internal static async Task SetPolicyAsync(PortfolioHarness h, string key, string valueJson)
    {
        var version = h.Db.ServicingPolicyVersions.Count(v => v.Key == key) + 1;
        var draft = ServicingPolicyVersion.Draft(key, valueJson, version, DateTime.UtcNow.AddMinutes(-1), "test", Admin, "Admin", [Roles.SystemAdmin]).Value;
        draft.Submit(Admin);
        draft.Approve(Risk, "Risk", [Roles.RiskManager]);
        h.Db.ServicingPolicyVersions.Add(draft);
        await h.Db.SaveChangesAsync();
    }
}
