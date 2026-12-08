using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using static CRMS.Infrastructure.Tests.Portfolio.PortfolioHarness;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>
/// CRMS-LR-017 recovery reporting (§7, §8): only what core banking posted counts as recovered, each transaction once, by channel; reversals,
/// write-offs, pending and unapplied amounts are shown apart; and the recovery metrics, recovery cases and trends built on them.
/// </summary>
public class PortfolioRecoveryTests
{
    private static readonly DateOnly Dec3 = new(2026, 12, 3);

    [Fact]
    public async Task PORT_013_PORT_014_and_P_RECOV_cash_debit_and_grain_recoveries_are_each_counted_once_under_their_channel()
    {
        var h = new PortfolioHarness(nameof(PORT_013_PORT_014_and_P_RECOV_cash_debit_and_grain_recoveries_are_each_counted_once_under_their_channel));
        var f = h.Facility("R-1", 5_000_000m, 5_000_000m);
        h.Disbursement(f, 5_000_000m, new DateOnly(2026, 9, 1));
        h.Repayment(f, 300_000m, Dec3, RepaymentChannel.Teller);
        h.Repayment(f, 200_000m, Dec3, RepaymentChannel.StandingInstruction);
        h.Repayment(f, 500_000m, Dec3, RepaymentChannel.GrainOffset);
        h.Balance(f, 4_000_000m, repaid: 1_000_000m);

        var s = await h.SnapshotAsync();
        var rec = h.Recovery(s.Id, f);

        Assert.Equal(300_000m, rec.CashRecovered);
        Assert.Equal(200_000m, rec.DebitRecovered);
        Assert.Equal(500_000m, rec.GrainRecovered);
        Assert.Equal(1_000_000m, rec.NetRecovered);
        Assert.Equal(1_000_000m, rec.LifetimeNetRecovered);
        Assert.Equal("Clean", s.ReconciliationStatus);

        var byChannel = await h.Ok(h.Queries.GetRecoveryAsync(Risk, "Risk", "channel", PortfolioFilterInput.None));
        Assert.Equal(300_000m, byChannel.ByDimension.Single(g => g.Key == "Cash").NetRecovered);
        Assert.Equal(500_000m, byChannel.ByDimension.Single(g => g.Key == "Grain").NetRecovered);
    }

    [Fact]
    public async Task PORT_015_a_mixed_repayment_counts_each_component_once_and_shows_the_mixed_part_inside_them()
    {
        var h = new PortfolioHarness(nameof(PORT_015_a_mixed_repayment_counts_each_component_once_and_shows_the_mixed_part_inside_them));
        var f = h.Facility("R-2", 5_000_000m, 5_000_000m);
        h.Disbursement(f, 5_000_000m, new DateOnly(2026, 9, 1));
        h.Db.FinancialPostingInstructions.Add(MixedInstruction(f, "CRMS-MIX-CASH-1", PostingComponent.Cash, 400_000m));
        h.Db.FinancialPostingInstructions.Add(MixedInstruction(f, "CRMS-MIX-GRAIN-1", PostingComponent.Grain, 600_000m));
        h.Db.SaveChanges();
        h.Repayment(f, 400_000m, Dec3, RepaymentChannel.Teller, externalId: "CRMS-MIX-CASH-1");
        h.Repayment(f, 600_000m, Dec3, RepaymentChannel.GrainOffset, externalId: "CRMS-MIX-GRAIN-1");
        h.Balance(f, 4_000_000m, repaid: 1_000_000m);

        var rec = h.Recovery((await h.SnapshotAsync()).Id, f);

        Assert.Equal(400_000m, rec.CashRecovered);
        Assert.Equal(600_000m, rec.GrainRecovered);
        Assert.Equal(1_000_000m, rec.MixedComponentRecovered);
        Assert.Equal(1_000_000m, rec.NetRecovered);     // not 2,000,000
    }

    [Fact]
    public void PORT_016_and_DOD_05_the_same_core_banking_transaction_read_twice_is_recovered_once()
    {
        var facility = Guid.NewGuid();
        var once = LoanFinancialEvent.FromCoreBanking(facility, 777, Domain.Interfaces.FineractLoanTransaction.Repayment, "repayment",
            LoanFinancialEventType.Repayment, 250_000m, 250_000m, 0, 0, 0, 0, null, "NGN", Dec3, Dec3, null, null, null, RepaymentChannel.Teller, false, Now.AddDays(-4), "a");
        var again = LoanFinancialEvent.FromCoreBanking(facility, 777, Domain.Interfaces.FineractLoanTransaction.Repayment, "repayment",
            LoanFinancialEventType.Repayment, 250_000m, 250_000m, 0, 0, 0, 0, null, "NGN", Dec3, Dec3, null, null, null, RepaymentChannel.Teller, false, Now.AddDays(-3), "b");

        var r = PortfolioRecovery.Classify([once, again], new DateOnly(2026, 12, 1), Today, Now);

        Assert.Equal(250_000m, r.Net);
        Assert.Equal(250_000m, r.Cash);
    }

    [Fact]
    public async Task P_METRICS_write_offs_are_shown_apart_and_never_as_cash_and_a_reversal_lowers_the_period_it_happened_in()
    {
        var h = new PortfolioHarness(nameof(P_METRICS_write_offs_are_shown_apart_and_never_as_cash_and_a_reversal_lowers_the_period_it_happened_in));
        var f = h.Facility("R-3", 2_000_000m, 2_000_000m);
        h.Disbursement(f, 2_000_000m, new DateOnly(2026, 9, 1));
        var nov = h.Repayment(f, 300_000m, new DateOnly(2026, 11, 20), RepaymentChannel.Teller);
        h.Reverse(nov, new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc));
        h.WriteOff(f, 1_000_000m, Dec3);
        h.Balance(f, 1_000_000m, reversed: 300_000m, repaid: 0m);

        var rec = h.Recovery((await h.SnapshotAsync()).Id, f);

        Assert.Equal(1_000_000m, rec.WrittenOff);
        Assert.Equal(0m, rec.CashRecovered);          // the November payment is not December's
        Assert.Equal(300_000m, rec.ReversedRecoveries); // its reversal is
        Assert.Equal(-300_000m, rec.NetRecovered);
        Assert.Equal(0m, rec.LifetimeNetRecovered);
    }

    [Fact]
    public async Task P_METRICS_P_MOD_E_and_P_PHASE_3_collection_efficiency_recovery_rate_cure_rate_and_roll_rates()
    {
        var h = new PortfolioHarness(nameof(P_METRICS_P_MOD_E_and_P_PHASE_3_collection_efficiency_recovery_rate_cure_rate_and_roll_rates));
        var cured = h.Facility("M-1", 1_000_000m, 1_000_000m);
        var worse = h.Facility("M-2", 1_000_000m, 1_000_000m);
        h.Disbursement(cured, 1_000_000m, new DateOnly(2026, 9, 1));
        h.Disbursement(worse, 1_000_000m, new DateOnly(2026, 9, 1));

        // End of November: both 25 days late on a 100,000 instalment.
        var nov30 = new DateOnly(2026, 11, 30);
        h.Balance(cured, 1_000_000m, schedule: [Line(1, nov30.AddDays(-25), 100_000m), Line(2, Dec3, 100_000m)], readAt: Now.AddDays(-7));
        h.Balance(worse, 1_000_000m, schedule: [Line(1, nov30.AddDays(-25), 100_000m), Line(2, Dec3, 100_000m)], readAt: Now.AddDays(-7));
        await h.SnapshotAsync(nov30);

        // December: the first pays everything due (200,000); the second pays nothing and is now 32 days late.
        h.Repayment(cured, 200_000m, Dec3, RepaymentChannel.Teller, principal: 200_000m);
        h.Balance(cured, 800_000m, schedule: [Line(1, nov30.AddDays(-25), 100_000m, paid: 100_000m), Line(2, Dec3, 100_000m, paid: 100_000m)], repaid: 200_000m);
        h.Balance(worse, 1_000_000m, schedule: [Line(1, nov30.AddDays(-25), 100_000m), Line(2, Dec3, 100_000m)]);
        await h.SnapshotAsync();

        var r = await h.Ok(h.Queries.GetRecoveryAsync(Risk, "Risk", "programme", PortfolioFilterInput.None));
        var ngn = r.ByCurrency.Single();

        // Collection efficiency: of 200,000 falling due in December (one instalment each), 100,000 was paid against it.
        Assert.Equal(50m, ngn.CollectionEfficiency);
        // Recovery rate: 200,000 recovered ÷ (200,000 overdue at the start + 200,000 due in December).
        Assert.Equal(50m, ngn.RecoveryRate);
        Assert.Equal(PortfolioQueryService.RecoveryRateBasis, ngn.RecoveryRateBasis);
        // Cure rate: one of the two in arrears on 30 November is no longer.
        Assert.Equal(2, r.Cure!.InArrearsAtStart);
        Assert.Equal(1, r.Cure.Cured);
        Assert.Equal(50m, r.Cure.CureRate);
        // Roll rates: 1-30 → Current, 1-30 → 31-60.
        Assert.Contains(r.RollRates, x => x.FromBand == "1-30" && x.ToBand == "0" && x.Facilities == 1);
        Assert.Contains(r.RollRates, x => x.FromBand == "1-30" && x.ToBand == "31-60" && x.Facilities == 1);
        // Module E trend: one point per month-end snapshot.
        Assert.Equal(2, r.Trend.Count);
    }

    [Fact]
    public async Task P_MOD_G_PORT_029_recovery_cases_are_opened_assigned_worked_and_closed_and_an_officer_sees_only_theirs()
    {
        var h = new PortfolioHarness(nameof(P_MOD_G_PORT_029_recovery_cases_are_opened_assigned_worked_and_closed_and_an_officer_sees_only_theirs));
        h.User(Officer, "Ada", "Recover");
        await h.GrantAsync(Officer, "RH-SHF");
        var mine = h.Facility("G-1", 1_000_000m, 1_000_000m);
        var other = h.Facility("G-2", 1_000_000m, 1_000_000m);
        h.Balance(mine, 1_000_000m, schedule: [Line(1, Today.AddDays(-40), 100_000m)]);
        h.Balance(other, 1_000_000m, schedule: [Line(1, Today.AddDays(-95), 100_000m)]);
        await h.SnapshotAsync();

        var c1 = await h.Ok(h.Cases.OpenAsync(mine.Id, RecoveryPriority.Medium, Today.AddDays(3), "Call the FAC", Risk, "Risk"));
        var c2 = await h.Ok(h.Cases.OpenAsync(other.Id, RecoveryPriority.High, null, null, Risk, "Risk"));
        Assert.False((await h.Cases.OpenAsync(mine.Id, RecoveryPriority.Low, null, null, Risk, "Risk")).IsSuccess); // one open case per facility
        Assert.Equal(40, c1.DaysPastDueAtOpening);

        Assert.True((await h.Cases.AssignAsync(c1.Id, Officer, Risk, "Risk")).IsSuccess);
        Assert.True((await h.Cases.LogActionAsync(c1.Id, "Visited the FAC; promise to pay Friday.", Today.AddDays(4), "Confirm payment", Officer, "Ada")).IsSuccess);
        Assert.False((await h.Cases.CloseAsync(c1.Id, "SETTLED-1", "", Officer, "Ada")).IsSuccess);   // an officer works, a manager closes
        Assert.True((await h.Cases.EscalateAsync(c1.Id, "Promise broken twice", Officer, "Ada")).IsSuccess);

        // The officer's list and drill-down hold only their case.
        var officerCases = await h.Ok(h.Cases.GetCasesAsync(Officer, "Ada", openOnly: true));
        Assert.Equal([c1.Id], officerCases.Select(c => c.Id));
        Assert.False((await h.Cases.GetCaseAsync(Officer, "Ada", c2.Id)).IsSuccess);
        Assert.True((await h.Queries.GetFacilityAsync(Officer, "Ada", mine.Id, null)).IsSuccess);
        Assert.False((await h.Queries.GetFacilityAsync(Officer, "Ada", other.Id, null)).IsSuccess);

        var detail = await h.Ok(h.Cases.GetCaseAsync(Risk, "Risk", c1.Id));
        Assert.Equal("Escalated", detail.Status);
        Assert.Equal("High", detail.Priority);
        Assert.Equal(["Opened", "Assigned", "ActionLogged", "Escalated"], detail.Actions.Select(a => a.Type));
        Assert.True((await h.Cases.CloseAsync(c1.Id, "RESTRUCTURE-9", "Restructured by committee", Risk, "Risk")).IsSuccess);
        Assert.Equal("Closed", (await h.Ok(h.Cases.GetCaseAsync(Risk, "Risk", c1.Id))).Status);
        // A closed case frees the facility for a new one.
        Assert.True((await h.Cases.OpenAsync(mine.Id, RecoveryPriority.Low, null, null, Risk, "Risk")).IsSuccess);
    }

    [Fact]
    public async Task P_MOD_I_monthly_and_seasonal_trends_come_from_the_month_end_snapshots()
    {
        var h = new PortfolioHarness(nameof(P_MOD_I_monthly_and_seasonal_trends_come_from_the_month_end_snapshots));
        var dry = h.Facility("T-1", 1_000_000m, 1_000_000m, season: "2026-DRY");
        var wet = h.Facility("T-2", 2_000_000m, 2_000_000m, season: "2026-WET");
        h.Balance(dry, 1_000_000m, readAt: Now.AddDays(-40));
        h.Balance(wet, 2_000_000m, readAt: Now.AddDays(-40));
        await h.SnapshotAsync(new DateOnly(2026, 10, 31));
        await h.SnapshotAsync(new DateOnly(2026, 11, 15));
        h.Balance(dry, 900_000m);
        await h.SnapshotAsync(new DateOnly(2026, 11, 30));
        await h.SnapshotAsync();

        var t = await h.Ok(h.Queries.GetTrendsAsync(Exec, "MD", PortfolioFilterInput.None));

        Assert.Equal([new DateOnly(2026, 10, 31), new DateOnly(2026, 11, 30), Today], t.Monthly.Select(p => p.AsOf));
        Assert.Equal(3_000_000m, t.Monthly[0].OutstandingPrincipal);
        Assert.Equal(2_900_000m, t.Monthly[1].OutstandingPrincipal);
        Assert.Equal(["2026-DRY", "2026-WET"], t.Seasonal.Select(x => x.Season));
        Assert.Equal(900_000m, t.Seasonal[0].OutstandingPrincipal);
    }

    private static FinancialPostingInstruction MixedInstruction(CreditFacility f, string externalId, PostingComponent component, decimal amount) =>
        FinancialPostingInstruction.Create(new PostingInstructionDraft(FinancialTransactionType.MixedRepayment, PostingSourceSystem.Crms, externalId, f.Id,
            f.FacilityReference, "RHSHF", null, amount, "NGN", Dec3, Guid.NewGuid(), 1, component, "MIX-1", ExternalId: externalId),
            Guid.NewGuid(), "test", Now.AddDays(-5)).Value;
}
