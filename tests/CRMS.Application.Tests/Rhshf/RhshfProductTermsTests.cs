using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Tests.Rhshf;

/// <summary>
/// Rate and interest method come from the core banking product, the one it books (CRMSQA#2); the
/// tenor and grace period come from the case's season (December 2026: dry 6 months with 4 months'
/// grace, wet 9 with 6).
/// </summary>
public class RhshfProductTermsTests
{
    private static readonly RhshfRepaymentPlan Dry = new(RhshfSeason.Dry, 6, 4);
    private static readonly RhshfRepaymentPlan Wet = new(RhshfSeason.Wet, 9, 6);

    // TEST's RH-SHF product: one repayment every nine months at 9% a year, overrides allowed.
    private static FineractLoanProduct Product(int repayments = 1, int every = 9, string frequency = "Months", decimal rate = 9m,
        bool? allowsOverrides = true, int? minRepayments = null, int? maxRepayments = null)
        => new(7, "Renewed Hope Smallholder Farmers Programme (RHSHFP)", "RHSH", null, "NGN", "₦",
            1_000_000m, 5_000_000m, 10_000_000_000m, rate, rate, rate, rate, "Per year",
            repayments, minRepayments, maxRepayments, every, frequency, "Equal installments", "Declining Balance",
            1, null, null, true,
            AllowsRepaymentEveryOverride: allowsOverrides, AllowsGraceOverride: allowsOverrides);

    [Fact]
    public void Tenor_and_grace_are_the_seasons_and_the_rate_is_the_products()
    {
        var terms = RhshfProductTermsResolver.Build(Product(), Wet).Value;

        Assert.Equal(9, terms.TenorMonths);
        Assert.Equal(6, terms.GraceMonths);
        Assert.Equal(3, terms.NumberOfRepayments);
        Assert.Equal(9m, terms.AnnualRatePercent);
        Assert.Equal("Declining Balance", terms.InterestType);
    }

    [Fact]
    public void Dry_season_is_repaid_in_months_five_and_six_and_the_instalments_repay_the_principal()
    {
        var schedule = RhshfProductTermsResolver.Build(Product(), Dry).Value.EstimatedSchedule(1_000_000m);

        Assert.Equal([5, 6], schedule.Select(i => i.Month));
        Assert.Equal(1_000_000m, schedule.Sum(i => i.Principal));
    }

    [Fact]
    public void Interest_for_the_grace_months_is_collected_with_the_first_instalment()
    {
        // 1,000,000 at 9%: 7,500 a month. Four grace months (30,000) plus month 5's own 7,500.
        var first = RhshfProductTermsResolver.Build(Product(), Dry).Value.EstimatedSchedule(1_000_000m)[0];

        Assert.Equal(37_500m, first.Interest);
    }

    [Fact]
    public void Old_single_payment_offers_still_cost_simple_interest_over_the_tenor()
        // Grandbai: 12,884,464.00 over nine months at 9%, one payment.
        => Assert.Equal(869_701.32m, RhshfProductTermsResolver.Build(Product(), RhshfRepaymentPlan.SinglePayment(RhshfSeason.Dry, 9))
            .Value.EstimatedInterest(12_884_464.00m));

    [Fact]
    public void A_product_not_counted_in_months_is_refused_rather_than_guessed()
    {
        var result = RhshfProductTermsResolver.Build(Product(repayments: 36, every: 1, frequency: "Weeks"), Dry);

        Assert.True(result.IsFailure);
        Assert.Contains("months", result.Error);
    }

    [Fact]
    public void A_product_that_would_ignore_the_grace_period_is_refused()
    {
        // Core banking replaces terms a product does not let a loan override, without an error.
        var result = RhshfProductTermsResolver.Build(Product(every: 1, allowsOverrides: false), Dry);

        Assert.True(result.IsFailure);
        Assert.Contains("grace period", result.Error);
    }

    [Fact]
    public void A_product_capped_below_the_seasons_periods_is_refused()
    {
        var result = RhshfProductTermsResolver.Build(Product(minRepayments: 1, maxRepayments: 1), Wet);

        Assert.True(result.IsFailure);
        Assert.Contains("number of repayments", result.Error);
    }

    [Fact]
    public void A_monthly_product_whose_own_grace_matches_needs_no_override()
    {
        var product = Product(every: 1, allowsOverrides: null) with { GraceOnPrincipalPayment = 4, GraceOnInterestPayment = 4 };

        Assert.True(RhshfProductTermsResolver.Build(product, Dry).IsSuccess);
    }
}
