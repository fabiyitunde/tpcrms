using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>
/// The IRR tests here check against independently-derivable answers rather than against whatever
/// the implementation happens to return. This is the metric NAMP got wrong (its "IRR" is
/// annualSurplus/equity − 0.05, which is not an IRR), so it gets the most scrutiny.
/// </summary>
public class RhshfIrrTests
{
    [Fact]
    public void Irr_DoublingOverOneYear_Is100Percent()
    {
        // -100 at t=0, +200 at t=1 → NPV zero at r = 1.0 exactly.
        var irr = RhshfViabilityCalculator.Irr([-100m, 200m], cycleYears: 1m);

        Assert.NotNull(irr);
        Assert.Equal(1.0m, irr!.Value, precision: 4);
    }

    [Fact]
    public void Irr_NoGainOverOneYear_IsZero()
    {
        var irr = RhshfViabilityCalculator.Irr([-100m, 100m], cycleYears: 1m);

        Assert.NotNull(irr);
        Assert.Equal(0m, irr!.Value, precision: 4);
    }

    [Fact]
    public void Irr_HalfLossOverOneYear_IsMinus50Percent()
    {
        var irr = RhshfViabilityCalculator.Irr([-100m, 50m], cycleYears: 1m);

        Assert.NotNull(irr);
        Assert.Equal(-0.5m, irr!.Value, precision: 4);
    }

    [Fact]
    public void Irr_IsAnnualised_NotPeriodReturn()
    {
        // +21% over exactly half a year annualises to (1.21)^2 - 1 = 46.41%.
        // A period-return implementation would wrongly report 21% — this is the assertion that
        // distinguishes a real annualised IRR from a naive ratio.
        var irr = RhshfViabilityCalculator.Irr([-100m, 121m], cycleYears: 0.5m);

        Assert.NotNull(irr);
        Assert.Equal(0.4641m, irr!.Value, precision: 3);
    }

    [Fact]
    public void Irr_SixMonthCycle_MatchesClosedFormForTwoPointSeries()
    {
        // For a 2-point series the analytic answer is (inflow/outflow)^(1/years) - 1.
        // 180/150 = 1.2 over 0.5y → 1.2^2 - 1 = 0.44
        var irr = RhshfViabilityCalculator.Irr([-150m, 180m], cycleYears: 0.5m);

        Assert.NotNull(irr);
        Assert.Equal(0.44m, irr!.Value, precision: 3);
    }

    [Fact]
    public void Irr_AllPositiveFlows_ReturnsNull_RatherThanInventingANumber()
        => Assert.Null(RhshfViabilityCalculator.Irr([100m, 200m], cycleYears: 1m));

    [Fact]
    public void Irr_AllNegativeFlows_ReturnsNull()
        => Assert.Null(RhshfViabilityCalculator.Irr([-100m, -50m], cycleYears: 1m));

    [Fact]
    public void Irr_ZeroCycleLength_ReturnsNull()
        => Assert.Null(RhshfViabilityCalculator.Irr([-100m, 200m], cycleYears: 0m));

    [Fact]
    public void Npv_AtIrr_IsZero()
    {
        // Definitional cross-check: discounting at the computed IRR must zero the NPV.
        decimal[] series = [-250_000m, 410_000m];
        var irr = RhshfViabilityCalculator.Irr(series, cycleYears: 0.5m);

        var npvAtIrr = RhshfViabilityCalculator.Npv(series, cycleYears: 0.5m, hurdleRatePercent: irr!.Value * 100m);

        Assert.True(Math.Abs(npvAtIrr) < 0.5m, $"NPV at IRR should be ~0 but was {npvAtIrr}");
    }
}

/// <summary>
/// The bank's credit appraisal model. The anchor is the sample case built into BOA's own calculator
/// (docs/rhshf resources/RHSHF boa_credit_appraisal_financial_evaluation_calculator.html), worked by
/// hand on the core banking product's terms: a 9-month single bullet at 9% a year.
/// </summary>
public class RhshfViabilityCalculatorTests
{
    private static readonly RhshfBankModelLimits BankLimits = new(
        MinBorrowerEquityPercent: 20m, MaxLoanToPeakTurnoverPercent: 200m, ObligorLimit: 10_000_000_000m,
        MinBcr: 1.0m, MinDscr: 1.20m, HurdleRatePercent: 15m, BankChargesPercent: 1m);

    // The template's defaults: 6,000 ha at 3 t/ha, ₦500,000/t, 0.5% loss, ₦927,000/ha field costs,
    // ₦111.4M overheads, a ₦1,831.8M loan and ₦2.5B peak turnover.
    private static RhshfBankModelInputs TemplateSample(
        decimal loan = 1_831_800_000m, decimal fieldPerHa = 927_000m, decimal overheads = 111_400_000m,
        decimal? turnover = 2_500_000_000m, decimal pricePerKg = 500m) =>
        new([new RhshfCropLine(6_000m, 3_000m, pricePerKg)], loan, fieldPerHa, overheads,
            AggregationLossPercent: 0.5m, InterestRatePercent: 9m, TenorMonths: 9, PeakTurnover: turnover, UpfrontFees: 36_636_000m);

    [Fact]
    public void TemplateSample_OutputAndRevenue_MatchTheBanksCalculator()
    {
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits);

        Assert.Equal(18_000_000m, r.GrossOutputKg);
        Assert.Equal(17_910_000m, r.NetMarketableKg);          // 0.5% aggregation loss
        Assert.Equal(8_955_000_000m, r.GrossRevenue);          // the calculator's ₦8.96B
        Assert.Equal(5_562_000_000m, r.FieldCosts);
        Assert.Equal(7_393_800_000m, r.DirectCost);            // loan + field costs, as the template has it
        Assert.Equal(89_550_000m, r.BankCharges);              // 1% of sales
    }

    [Fact]
    public void TemplateSample_OnTheProductsTerms_IsRecommended()
    {
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits);

        Assert.Equal(123_646_500m, r.Interest);                // 1,831.8M × 9% × 9/12
        Assert.Equal(1_955_446_500m, r.AmountDue);
        Assert.Equal(1_236_603_500m, r.NetProfit);
        Assert.Equal(1.6324m, r.Dscr);
        Assert.Equal(1.1932m, r.Bcr);
        Assert.Equal(75.59m, r.EquityPercent);
        Assert.Equal(73.27m, r.LoanToTurnoverPercent);
        Assert.True(r.Npv > 0);
        Assert.True(r.AllGatesPass);
        Assert.Equal(RhshfAppraisalVerdict.Recommended, r.Verdict);
    }

    [Fact]
    public void Dscr_CountsThePrincipalOnce()
    {
        // The template deducts the loan as a project cost and then divides by a repayment that
        // includes it again, scoring its own sample 0.71 and declining it. Cash for debt service is
        // sales less the costs the borrower funded itself; the financed inputs are the loan.
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits);

        Assert.Equal(r.GrossRevenue - r.FieldCosts - r.Overheads - r.BankCharges, r.CashForDebtService);
        var templateDscr = (r.GrossRevenue - r.DirectCost - r.Overheads - r.BankCharges) / r.AmountDue;
        Assert.True(templateDscr < 1m);
        Assert.True(r.Dscr > BankLimits.MinDscr);
    }

    [Fact]
    public void BorrowerEquity_IsFieldCostsAndOverheads_AgainstTheLoanPlusThoseCosts()
    {
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits);

        Assert.Equal(5_673_400_000m, r.BorrowerEquity);
        Assert.Equal(7_505_200_000m, r.ProjectCost);
        Assert.Equal(100m, r.EquityPercent + r.DebtPercent);
    }

    [Fact]
    public void EquityBelowTheMinimum_FailsThatCriterion()
    {
        // Field costs of ₦50,000/ha and ₦10M overheads against a ₦1.83B loan: about 14% equity.
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(fieldPerHa: 50_000m, overheads: 10_000_000m), BankLimits);

        Assert.True(r.EquityPercent < 20m);
        Assert.False(r.EquityPass);
        Assert.Equal(RhshfAppraisalVerdict.NotRecommended, r.Verdict);
    }

    [Fact]
    public void LoanOverTheTurnoverCap_AloneMakesItConditional_WithTheFacilityTheCapAllows()
    {
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(turnover: 800_000_000m), BankLimits);

        Assert.False(r.TurnoverCapPass);
        Assert.True(r.EquityPass && r.ObligorPass && r.NpvPass && r.BcrPass && r.DscrPass);
        Assert.Equal(RhshfAppraisalVerdict.Conditional, r.Verdict);
        Assert.Equal(1_600_000_000m, r.MaxFacilityAtTurnoverCap(BankLimits));
    }

    [Fact]
    public void NoTurnoverOnFile_FailsTheCap_AndIsNotConditional()
    {
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(turnover: null), BankLimits);

        Assert.Null(r.LoanToTurnoverPercent);
        Assert.False(r.TurnoverCapPass);
        Assert.Equal(RhshfAppraisalVerdict.NotRecommended, r.Verdict);
        Assert.Contains(r.Gates(BankLimits, "NGN"), g => !g.Pass && g.Failure.Contains("no audited financial statements"));
    }

    [Fact]
    public void LoanOverTheObligorLimit_FailsThatCriterion()
    {
        var r = RhshfViabilityCalculator.ComputeBankModel(
            TemplateSample(loan: 10_000_000_001m, turnover: 10_000_000_000m, pricePerKg: 5_000m), BankLimits);

        Assert.False(r.ObligorPass);
    }

    [Fact]
    public void NpvAndBcr_AlwaysAgree()
    {
        // Both compare the same sales with the same costs, so they pass or fail together. Kept
        // because the bank's criteria list both, not because they add information.
        foreach (var price in new[] { 100m, 300m, 420m, 500m, 900m })
        {
            var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(pricePerKg: price), BankLimits);
            Assert.Equal(r.NpvPass, r.BcrPass);
        }
    }

    [Fact]
    public void Npv_IsDiscountedAtTheHurdleRateOverTheTenor()
    {
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits);

        var expectedFactor = (decimal)(1 / Math.Pow(1.15, 0.75));
        Assert.Equal(Math.Round(expectedFactor, 6), r.DiscountFactor);
        Assert.Equal(Math.Round(expectedFactor * (r.GrossRevenue - r.DirectCost - r.Overheads), 0), Math.Round(r.Npv, 0));
    }

    [Fact]
    public void Revenue_IsPricedPerCrop_NotOnAnAveragePrice()
    {
        var inputs = new RhshfBankModelInputs(
            [new RhshfCropLine(10m, 1_000m, 100m), new RhshfCropLine(10m, 3_000m, 50m)],
            1_000_000m, 0m, 0m, AggregationLossPercent: 10m, InterestRatePercent: 9m, TenorMonths: 9,
            PeakTurnover: 1_000_000m, UpfrontFees: 0m);

        var r = RhshfViabilityCalculator.ComputeBankModel(inputs, BankLimits);

        // (10 × 1,000 × 0.9 × 100) + (10 × 3,000 × 0.9 × 50)
        Assert.Equal(900_000m + 1_350_000m, r.GrossRevenue);
    }

    [Fact]
    public void BreakEvenYield_IsTheYieldWhereDscrIsOne()
    {
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits);
        var atBreakEven = RhshfViabilityCalculator.ComputeBankModel(
            TemplateSample() with { Crops = [new RhshfCropLine(6_000m, r.BreakEvenYieldKgPerHectare!.Value, 500m)] },
            BankLimits);

        Assert.Equal(1m, atBreakEven.Dscr, precision: 3);
        Assert.True(r.YieldHeadroomPercent > 0);
    }

    [Fact]
    public void Headroom_IsPositiveWhenExpectedBeatsBreakEven_NegativeOtherwise()
    {
        Assert.Equal(32m, RhshfViabilityCalculator.HeadroomPercent(5_000m, 3_400m)!.Value, precision: 2);
        Assert.True(RhshfViabilityCalculator.HeadroomPercent(3_000m, 3_400m)!.Value < 0);
    }

    [Fact]
    public void Gates_AreTheBanksSix_InItsOrder()
    {
        var gates = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits).Gates(BankLimits, "NGN");

        Assert.Equal(
            ["Equity / debt financing", "Loan to peak turnover", "Single obligor limit", "Net present value",
             "Benefit-cost ratio", "Debt service coverage"],
            gates.Select(g => g.Name).ToArray());
    }

    [Fact]
    public void Dscr_MustBeAboveTheMinimum_NotEqualToIt()
    {
        // The bank: "any figure above 1.0". At exactly the minimum the borrower only breaks even.
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits);

        var atIt = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits with { MinDscr = r.Dscr });

        Assert.False(atIt.DscrPass);
        Assert.Contains(atIt.Gates(BankLimits with { MinDscr = r.Dscr }, "NGN"), g => g.Failure.Contains("must be above"));
    }

    [Fact]
    public void NextCycleCheck_IsInformationOnly()
    {
        // On the template's sample about 1.24B is left after repayment, against 5.67B of field costs
        // and overheads for next season: the check is not met, yet the case is still recommended.
        var r = RhshfViabilityCalculator.ComputeBankModel(TemplateSample(), BankLimits);

        Assert.Equal(1_236_603_500m, r.CashAfterRepayment);
        Assert.False(r.CoversNextCycle);
        Assert.Equal(RhshfAppraisalVerdict.Recommended, r.Verdict);
    }
}
