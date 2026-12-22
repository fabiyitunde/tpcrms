using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>
/// The credit paper's cash flow, P&amp;L and sensitivity tables must agree with the appraisal they come
/// from. Each test checks an identity the tables have to satisfy, not the implementation's output.
/// </summary>
public class RhshfAppraisalProjectionsTests
{
    private static readonly RhshfBankModelLimits Limits = new(
        MinBorrowerEquityPercent: 20m, MaxLoanToPeakTurnoverPercent: 200m, ObligorLimit: 10_000_000_000m,
        MinBcr: 1m, MinDscr: 1m, HurdleRatePercent: 15m, BankChargesPercent: 0.3m);

    // 1,000 ha at 3 t/ha and ₦500/kg, 10% loss: ₦1.35B of sales against a ₦500M loan.
    private static RhshfBankModelInputs Inputs(decimal fieldPerHa = 150_000m, decimal overheads = 10_000_000m) => new(
        Crops: [new RhshfCropLine(1_000m, 3_000m, 500m)],
        FinancedCost: 500_000_000m, FieldOpCostPerHectare: fieldPerHa, ManagementOverheads: overheads,
        AggregationLossPercent: 10m, InterestRatePercent: 9m, TenorMonths: 6,
        PeakTurnover: 1_000_000_000m, UpfrontFees: 0m);

    private static RhshfBankModelResult Model(RhshfBankModelInputs? input = null) =>
        RhshfViabilityCalculator.ComputeBankModel(input ?? Inputs(), Limits);

    [Fact]
    public void Cash_flow_inflows_are_sales_the_loan_and_the_facs_own_money()
    {
        var r = Model();
        var cf = RhshfAppraisalProjections.CashFlow(r);

        Assert.Equal(1_350_000_000m, cf.RevenueFromSales);
        Assert.Equal(r.GrossRevenue + r.FinancedCost + r.BorrowerEquity, cf.TotalInflows);
        Assert.Equal(r.FinancedCost + r.Interest, cf.DebtService);
    }

    [Fact]
    public void Net_cash_is_the_net_profit_plus_the_money_the_fac_put_in()
    {
        var r = Model();
        var cf = RhshfAppraisalProjections.CashFlow(r);

        // Each figure is rounded to kobo on its own, so allow a few kobo between them.
        Assert.InRange(cf.NetCashBalance - (r.NetProfit + r.BorrowerEquity), -0.05m, 0.05m);
    }

    [Fact]
    public void Profit_and_loss_foots_to_the_appraisals_net_profit()
    {
        var r = Model();
        var pl = RhshfAppraisalProjections.ProfitAndLoss(r);

        Assert.InRange(pl.GrossProfit - pl.TotalExpenses - r.NetProfit, -0.05m, 0.05m);
        Assert.Equal(r.DirectCost, pl.DirectCost);
    }

    [Fact]
    public void Returns_are_net_profit_over_sales_project_cost_and_the_facs_contribution()
    {
        var r = Model();
        var pl = RhshfAppraisalProjections.ProfitAndLoss(r);

        Assert.Equal(Math.Round(r.NetProfit / r.GrossRevenue * 100m, 2), pl.ReturnOnSalesPercent);
        Assert.Equal(Math.Round(r.NetProfit / (r.FinancedCost + r.BorrowerEquity) * 100m, 2), pl.ReturnOnCapitalEmployedPercent);
        Assert.Equal(Math.Round(r.NetProfit / r.BorrowerEquity * 100m, 2), pl.ReturnOnEquityPercent);
    }

    [Fact]
    public void There_is_no_return_on_equity_when_the_fac_put_nothing_in()
    {
        var pl = RhshfAppraisalProjections.ProfitAndLoss(Model(Inputs(fieldPerHa: 0m, overheads: 0m)));

        Assert.Null(pl.ReturnOnEquityPercent);
    }

    [Fact]
    public void The_base_case_is_the_appraisal_itself()
    {
        var input = Inputs();
        var baseRow = RhshfAppraisalProjections.Sensitivity(input, Limits)[0];
        var r = Model(input);

        Assert.Equal("Base case", baseRow.Scenario.Name);
        Assert.Equal(r.GrossRevenue, baseRow.GrossRevenue);
        Assert.Equal(r.NetProfit, baseRow.NetProfit);
        Assert.Equal(r.Verdict, baseRow.Verdict);
    }

    [Fact]
    public void Each_scenario_scales_sales_by_its_yield_and_price_together()
    {
        var rows = RhshfAppraisalProjections.Sensitivity(Inputs(), Limits);
        var baseRevenue = rows[0].GrossRevenue;

        Assert.Equal(4, rows.Count);
        Assert.Equal(baseRevenue * 0.95m * 0.95m, rows[1].GrossRevenue);
        Assert.Equal(baseRevenue * 0.90m * 0.90m, rows[2].GrossRevenue);
        Assert.Equal(baseRevenue * 0.80m * 0.85m, rows[3].GrossRevenue);
    }

    [Fact]
    public void Only_sales_and_the_charges_on_them_move_the_loan_does_not()
    {
        var rows = RhshfAppraisalProjections.Sensitivity(Inputs(), Limits);
        var lostSales = rows[0].GrossRevenue - rows[3].GrossRevenue;
        var savedCharges = lostSales * Limits.BankChargesPercent / 100m;

        Assert.InRange(rows[0].NetProfit - rows[3].NetProfit - (lostSales - savedCharges), -0.05m, 0.05m);
    }

    [Fact]
    public void A_deep_enough_fall_turns_the_verdict()
    {
        var rows = RhshfAppraisalProjections.Sensitivity(Inputs(), Limits,
            [new RhshfSensitivityScenario("Base", 100m, 100m), new RhshfSensitivityScenario("Collapse", 40m, 50m)]);

        Assert.Equal(RhshfAppraisalVerdict.Recommended, rows[0].Verdict);
        Assert.Equal(RhshfAppraisalVerdict.NotRecommended, rows[1].Verdict);
        Assert.False(rows[1].DscrPass);
    }
}
