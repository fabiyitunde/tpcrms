using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using static CRMS.Infrastructure.Tests.Servicing.Schedules.GoldenMasterCatalogue;

namespace CRMS.Infrastructure.Tests.Servicing.Schedules;

/// <summary>
/// CRMS-LR-004 golden masters AM-001 to AM-017 (methods AM-M01 to AM-M07), run through core banking's
/// calculateLoanSchedule on the simulator, which ports core banking's own schedule generator. Core banking
/// stays the schedule engine: the CRMS does not calculate a booked schedule, so what these prove is that the
/// calculator the CRMS reads from gives the independently expected figures, and where it does not, exactly
/// why. Every expected figure is a literal from <see cref="GoldenMasterCatalogue"/>'s reference (textbook
/// formula with kobo rounding per period, or the sandbox's own recorded answer), never a second call to the
/// code under test. The same requests run on the sandbox in AmortisationGoldenMasterLiveIntegrationTests.
/// </summary>
public class AmortisationGoldenMasterTests
{
    private static async Task<GoldenSchedule> Run(string id)
    {
        var c = Get(id);
        var sim = new CoreBankingSimulator { Calendar = c.Calendar ?? SimCalendar.AllDays };
        sim.AddLoanProduct(c.Product);
        var (schedule, error) = await CalculateAsync(sim.CreateHttpClient(), c.Request);
        Assert.True(schedule is not null, error);
        // Every schedule: principal adds up to the loan and ends at zero, each line opening less principal is
        // its closing, and each total is principal plus interest (INV-1 to INV-4 on core banking's answer).
        var principal = (decimal)c.Request["principal"];
        Assert.Equal(principal, schedule!.Rows.Sum(r => r.Principal));
        Assert.Equal(0m, schedule.Rows[^1].Balance);
        var opening = principal;
        foreach (var r in schedule.Rows)
        {
            Assert.Equal(opening - r.Principal, r.Balance);
            Assert.Equal(r.Principal + r.Interest, r.Total);
            Assert.True(r.Principal >= 0 && r.Balance <= opening, $"{id} period {r.Period} amortises negatively");
            opening = r.Balance;
        }
        return schedule;
    }

    [Fact]
    public async Task AM_001_Zero_interest_equal_instalment_divides_the_principal()
    {
        var s = await Run("AM-001");
        Assert.All(s.Rows.Take(11), r => Assert.Equal(83_333.33m, r.Total));
        Assert.Equal(83_333.37m, s[12].Total);
        Assert.Equal(0m, s.TotalInterest);
    }

    [Fact]
    public async Task AM_002_Fixed_rate_annuity_matches_the_sandboxs_recorded_answer()
    {
        var s = await Run("AM-002");
        Assert.Equal(10_000.00m, s[1].Interest);
        Assert.Equal(9_212.00m, s[2].Interest);
        Assert.All(s.Rows.Take(11), r => Assert.Equal(88_800.00m, r.Total));
        Assert.Equal(89_418.75m, s[12].Total);
        Assert.Equal(66_218.75m, s.TotalInterest);
    }

    [Fact]
    public async Task AM_002K_Fixed_rate_annuity_to_the_kobo_matches_the_textbook()
    {
        var s = await Run("AM-002K");
        Assert.Equal(10_000.00m, s[1].Interest);
        Assert.Equal(9_211.51m, s[2].Interest);
        Assert.All(s.Rows.Take(11), r => Assert.Equal(88_848.79m, r.Total));
        Assert.Equal(88_848.76m, s[12].Total);
        Assert.Equal(66_185.45m, s.TotalInterest);
    }

    [Fact]
    public async Task AM_003_Equal_principal_gives_declining_instalments()
    {
        var s = await Run("AM-003");
        Assert.All(s.Rows, r => Assert.Equal(100_000m, r.Principal));
        for (var k = 1; k <= 12; k++)
            Assert.Equal(12_000m - (k - 1) * 1_000m, s[k].Interest);
        Assert.Equal(78_000m, s.TotalInterest);
        Assert.True(s.Rows.Zip(s.Rows.Skip(1)).All(p => p.Second.Total < p.First.Total));
    }

    [Fact]
    public async Task AM_004_Flat_interest_is_on_the_original_principal()
    {
        var s = await Run("AM-004");
        Assert.All(s.Rows, r =>
        {
            Assert.Equal(12_000m, r.Interest);
            Assert.Equal(100_000m, r.Principal);
        });
        Assert.Equal(144_000m, s.TotalInterest);
    }

    [Fact]
    public async Task AM_005_Bullet_principal_falls_due_at_maturity()
    {
        var s = await Run("AM-005");
        Assert.All(s.Rows.Take(5), r =>
        {
            Assert.Equal(0m, r.Principal);
            Assert.Equal(10_000m, r.Interest);
            Assert.Equal(1_000_000m, r.Balance);
        });
        Assert.Equal(1_000_000m, s[6].Principal);
        Assert.Equal(10_000m, s[6].Interest);

        var single = await Run("AM-005S");
        Assert.Single(single.Rows);
        Assert.Equal(new DateOnly(2026, 12, 1), single[1].Due);
        Assert.Equal(60_000m, single[1].Interest);
    }

    [Fact]
    public async Task AM_006_Balloon_leaves_the_residual_principal_to_the_last_instalment()
    {
        var s = await Run("AM-006");
        Assert.All(s.Rows.Take(5), r => Assert.Equal(100_000m, r.Principal));
        Assert.Equal(500_000m, s[6].Principal);
        Assert.Equal([10_000m, 9_000m, 8_000m, 7_000m, 6_000m, 5_000m], s.Rows.Select(r => r.Interest));
    }

    [Fact]
    public async Task AM_007_Interest_only_grace_keeps_the_principal_unchanged()
    {
        var s = await Run("AM-007");
        Assert.All(s.Rows.Take(2), r =>
        {
            Assert.Equal(0m, r.Principal);
            Assert.Equal(10_000m, r.Interest);
            Assert.Equal(1_000_000m, r.Balance);
        });
        Assert.All(s.Rows.Skip(2).Take(3), r => Assert.Equal(256_281.09m, r.Total));
        Assert.Equal([10_000.00m, 7_537.19m, 5_049.75m, 2_537.44m], s.Rows.Skip(2).Select(r => r.Interest));
        Assert.Equal(256_281.11m, s[6].Total);
    }

    [Fact]
    public async Task AM_008_Full_payment_grace_defers_the_interest_without_capitalising_it()
    {
        var s = await Run("AM-008");
        Assert.All(s.Rows.Take(2), r =>
        {
            Assert.Equal(0m, r.Total);
            Assert.Equal(1_000_000m, r.Balance);
        });
        Assert.Equal(30_000m, s[3].Interest);
        Assert.Equal(250_000m, s[3].Principal);
        Assert.Equal([7_500m, 5_000m, 2_500m], s.Rows.Skip(3).Select(r => r.Interest));
        Assert.Equal(45_000m, s.TotalInterest);
    }

    [Fact]
    public async Task AM_009_Interest_free_grace_charges_nothing_and_capitalises_nothing()
    {
        var s = await Run("AM-009");
        Assert.All(s.Rows.Take(2), r =>
        {
            Assert.Equal(0m, r.Interest);
            Assert.Equal(1_000_000m, r.Balance);
        });
        Assert.Equal([10_000m, 7_500m, 5_000m, 2_500m], s.Rows.Skip(2).Select(r => r.Interest));
        // BR-008: no line ever owes more principal than was lent.
        Assert.All(s.Rows, r => Assert.True(r.Balance <= 1_000_000m));
    }

    [Fact]
    public async Task AM_010_Actual_365_accrues_by_the_day()
    {
        var s = await Run("AM-010");
        Assert.Equal([9_863.01m, 6_794.52m, 3_397.26m], s.Rows.Select(r => r.Interest));
    }

    [Fact]
    public async Task AM_011_Actual_360_accrues_by_the_day()
    {
        var s = await Run("AM-011");
        Assert.Equal([10_000.00m, 6_888.89m, 3_444.44m], s.Rows.Select(r => r.Interest));
    }

    [Fact]
    public async Task AM_012_Leap_year_February_counts_29_days_over_365()
    {
        var s = await Run("AM-012");
        Assert.Equal(new DateOnly(2028, 3, 1), s[1].Due);
        Assert.Equal(9_534.25m, s[1].Interest);       // core banking: 29 / 365
        Assert.NotEqual(9_508.20m, s[1].Interest);    // Actual/Actual would be 29 / 366
    }

    [Fact]
    public async Task AM_013_Month_end_dates_follow_core_bankings_calendar_rule()
    {
        var common = await Run("AM-013");
        Assert.Equal([new DateOnly(2027, 2, 28), new DateOnly(2027, 3, 28), new DateOnly(2027, 4, 28)], common.Rows.Select(r => r.Due));

        var c = Get("AM-013");
        var sim = new CoreBankingSimulator();
        sim.AddLoanProduct(c.Product);
        var leapBody = new Dictionary<string, object>(c.Request) { ["expectedDisbursementDate"] = "31 January 2028", ["submittedOnDate"] = "31 January 2028" };
        var (leap, _) = await CalculateAsync(sim.CreateHttpClient(), leapBody);
        Assert.Equal([new DateOnly(2028, 2, 29), new DateOnly(2028, 3, 31), new DateOnly(2028, 4, 30)], leap!.Rows.Select(r => r.Due));
    }

    [Fact]
    public async Task AM_014_Weekend_and_holiday_due_dates_move_to_the_next_working_day()
    {
        var s = await Run("AM-014");
        Assert.Equal([new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 3), new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 2)],
            s.Rows.Select(r => r.Due));
        Assert.Equal([10_000m, 7_500m, 5_000m, 2_500m], s.Rows.Select(r => r.Interest));
    }

    [Fact]
    public async Task AM_015_Irregular_harvest_dates_accrue_over_the_real_days()
    {
        var s = await Run("AM-015");
        Assert.Equal([new DateOnly(2026, 10, 15), new DateOnly(2026, 12, 15)], s.Rows.Select(r => r.Due));
        Assert.Equal([44_712.33m, 10_027.40m], s.Rows.Select(r => r.Interest));

        var pilot = await Run("AM-015P");
        Assert.All(pilot.Rows.Take(4), r => Assert.Equal(0m, r.Total));
        Assert.Equal(50_000m, pilot[5].Interest);
        Assert.Equal(500_000m, pilot[5].Principal);
        Assert.Equal(5_000m, pilot[6].Interest);
    }

    [Fact]
    public async Task AM_016_The_final_instalment_takes_the_rounding_and_leaves_no_residual()
    {
        var s = await Run("AM-002");
        // 11 x 88,800 leaves 88,533.42 principal; the last instalment takes it all, with its interest.
        Assert.Equal(88_533.42m, s[12].Principal);
        Assert.Equal(885.33m, s[12].Interest);
        Assert.Equal(0m, s[12].Balance);
        Assert.Equal(1_000_000m + s.TotalInterest, s.TotalRepayment);
    }

    [Fact]
    public async Task AM_017_A_negative_rate_is_refused()
    {
        var c = Get("AM-003");
        var sim = new CoreBankingSimulator();
        sim.AddLoanProduct(c.Product);
        var body = new Dictionary<string, object>(c.Request) { ["interestRatePerPeriod"] = -1m };

        var (schedule, error) = await CalculateAsync(sim.CreateHttpClient(), body);

        Assert.Null(schedule);
        Assert.Contains("interestRatePerPeriod", error);
    }

    [Fact]
    public void AM_M01_to_M07_every_method_has_a_golden_master()
    {
        // M01 equal principal, M02 annuity, M03 flat, M04 bullet, M05 balloon, M06 interest-only, M07 harvest dates.
        string[] methods = ["AM-003", "AM-002", "AM-004", "AM-005", "AM-006", "AM-007", "AM-015"];
        Assert.All(methods, id => Assert.Contains(Cases, c => c.Id == id));
        Assert.All(Cases, c => Assert.False(string.IsNullOrWhiteSpace(c.Reference)));
    }

    [Fact]
    public void Rates_are_held_to_eight_significant_digits_half_to_even_as_core_banking_holds_them()
    {
        Assert.Equal(0.032876712m, SimScheduleEngine.Mc(12m / 365m));
        Assert.Equal(0.033333333m, SimScheduleEngine.Mc(12m / 360m));
        Assert.Equal(1m, SimScheduleEngine.Mc(12m / 12m));
        Assert.Equal(88_800d, SimScheduleEngine.RoundToMultiplesOf(88_848.79, 100));
        Assert.Equal(88_900d, SimScheduleEngine.RoundToMultiplesOf(88_850.00, 100)); // a tie goes up
    }
}
