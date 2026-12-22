using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>
/// The estimated schedule for each season, as the credit paper prints it. Dry is checked against BOA's
/// own Global Auxiliary paper (₦1,568,552,000 at 9%, 4 months' grace, 2 equal instalments), which
/// matches BOA's dry-season calculator. Wet follows the bank's rule of 2026-12-21: 6 months' grace,
/// then 3 monthly instalments.
/// </summary>
public class RhshfRepaymentScheduleTests
{
    private static void Near(decimal expected, decimal actual) =>
        Assert.InRange(actual - expected, -0.02m, 0.02m);

    [Fact]
    public void Dry_season_matches_the_global_auxiliary_paper()
    {
        var plan = new RhshfRepaymentPlan(RhshfSeason.Dry, 6, 4);

        var s = plan.Estimate(1_568_552_000m, 9m, flatInterest: false, equalInstalments: true);

        Assert.Equal([5, 6], s.Select(i => i.Month));
        // Month 5 carries its own interest and the 4 grace months' interest (4 × ₦11,764,140).
        Near(781_345_952.68m, s[0].Principal);
        Near(11_764_140m + 47_056_560m, s[0].Interest);
        Near(787_206_047.32m, s[1].Principal);
        Near(5_904_045.35m, s[1].Interest);
        Near(64_724_745.35m, s.Sum(i => i.Interest));
        Assert.Equal(1_568_552_000m, s.Sum(i => i.Principal));
    }

    [Fact]
    public void Wet_season_is_six_months_grace_then_three_instalments()
    {
        const decimal principal = 2_554_524_000m;
        const decimal r = 0.09m / 12m;
        var plan = new RhshfRepaymentPlan(RhshfSeason.Wet, 9, 6);

        var s = plan.Estimate(principal, 9m, flatInterest: false, equalInstalments: true);

        Assert.Equal([7, 8, 9], s.Select(i => i.Month));
        Assert.Equal(principal, s.Sum(i => i.Principal));

        // Equal instalments on a declining balance over the three repayment months.
        var annuity = principal * r / (1m - 1m / ((1m + r) * (1m + r) * (1m + r)));
        Near(annuity, s[0].Principal + principal * r);           // month 7, before the grace interest
        Near(principal * r * 6m, s[0].Interest - principal * r);  // the 6 grace months, settled at month 7
        Near(annuity, s[1].Total);
        Near(annuity, s[2].Total);
    }

    [Fact]
    public void An_instalment_plan_allows_one_early_payment_within_the_tenor()
    {
        Assert.Contains("9-month tenor", new RhshfRepaymentPlan(RhshfSeason.Wet, 9, 6).EarlyRepaymentNote());
        Assert.Null(RhshfRepaymentPlan.SinglePayment(RhshfSeason.Wet, 9).EarlyRepaymentNote());
    }
}
