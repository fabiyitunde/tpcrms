namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// The credit paper's cash flow, profit and loss, and sensitivity tables. Each is a rearrangement of
/// the figures <see cref="RhshfViabilityCalculator.ComputeBankModel"/> already produces, or a re-run of
/// it, never a second model: the BOA papers studied (Global Auxiliary, Tallstone) were built by hand
/// and their tables contradict one another, which is what one source of figures prevents.
/// </summary>
public static class RhshfAppraisalProjections
{
    /// <summary>Single-season cash flow: what comes in (sales, the loan, the FAC's own money) against
    /// what goes out (the inputs and costs, then the loan and its interest).</summary>
    public static RhshfCashFlowProjection CashFlow(RhshfBankModelResult r) => new(
        RevenueFromSales: r.GrossRevenue,
        LoanProceeds: r.FinancedCost,
        BorrowerContribution: r.BorrowerEquity,
        FinancedInputs: r.FinancedCost,
        FieldCosts: r.FieldCosts,
        Overheads: r.Overheads,
        BankCharges: r.BankCharges,
        PrincipalRepayment: r.FinancedCost,
        InterestPayment: r.Interest);

    /// <summary>
    /// Projected profit and loss with the three returns the BOA papers quote. The papers do not define
    /// them, and Global Auxiliary's ROE (76.47) cannot be reproduced from its own figures, so the CRMS
    /// uses the conventional ones over the project's own capital: ROS on sales, ROCE on the total
    /// project cost (loan plus the FAC's contribution), ROE on the FAC's contribution alone.
    /// </summary>
    public static RhshfProfitAndLoss ProfitAndLoss(RhshfBankModelResult r) => new(
        Revenue: r.GrossRevenue,
        DirectCost: r.DirectCost,
        Overheads: r.Overheads,
        Interest: r.Interest,
        BankCharges: r.BankCharges,
        NetProfit: r.NetProfit,
        ReturnOnSalesPercent: Percent(r.NetProfit, r.GrossRevenue),
        ReturnOnCapitalEmployedPercent: Percent(r.NetProfit, r.ProjectCost),
        ReturnOnEquityPercent: Percent(r.NetProfit, r.BorrowerEquity));

    /// <summary>
    /// The model re-run with every crop's yield and price scaled by each scenario, everything else
    /// held: the loan, its interest, the field costs and overheads do not move with the harvest.
    /// </summary>
    public static IReadOnlyList<RhshfSensitivityRow> Sensitivity(
        RhshfBankModelInputs input, RhshfBankModelLimits limits, IReadOnlyList<RhshfSensitivityScenario>? scenarios = null)
    {
        var rows = new List<RhshfSensitivityRow>();
        foreach (var s in scenarios ?? RhshfSensitivityScenario.Standard)
        {
            var scaled = input with
            {
                Crops = input.Crops
                    .Select(c => c with
                    {
                        YieldKgPerHectare = c.YieldKgPerHectare * s.YieldPercent / 100m,
                        PricePerKg = c.PricePerKg * s.PricePercent / 100m,
                    })
                    .ToList(),
            };
            var r = RhshfViabilityCalculator.ComputeBankModel(scaled, limits);
            rows.Add(new RhshfSensitivityRow(
                s, r.GrossRevenue, r.NetProfit, r.CashAfterRepayment, r.RevenueCoverage, r.Dscr, r.DscrPass,
                r.AllGatesPass, r.Verdict));
        }
        return rows;
    }

    private static decimal? Percent(decimal part, decimal whole) =>
        whole == 0m ? null : Math.Round(part / whole * 100m, 2, MidpointRounding.AwayFromZero);
}

public sealed record RhshfCashFlowProjection(
    decimal RevenueFromSales,
    decimal LoanProceeds,
    decimal BorrowerContribution,
    decimal FinancedInputs,
    decimal FieldCosts,
    decimal Overheads,
    decimal BankCharges,
    decimal PrincipalRepayment,
    decimal InterestPayment)
{
    public decimal TotalInflows => RevenueFromSales + LoanProceeds + BorrowerContribution;
    public decimal OperatingOutflows => FinancedInputs + FieldCosts + Overheads + BankCharges;
    public decimal DebtService => PrincipalRepayment + InterestPayment;
    public decimal TotalOutflows => OperatingOutflows + DebtService;
    public decimal NetCashBalance => TotalInflows - TotalOutflows;
}

public sealed record RhshfProfitAndLoss(
    decimal Revenue,
    // The financed inputs plus the farmers' field costs.
    decimal DirectCost,
    decimal Overheads,
    decimal Interest,
    decimal BankCharges,
    decimal NetProfit,
    decimal? ReturnOnSalesPercent,
    decimal? ReturnOnCapitalEmployedPercent,
    decimal? ReturnOnEquityPercent)
{
    public decimal GrossProfit => Revenue - DirectCost;
    public decimal TotalExpenses => Overheads + Interest + BankCharges;
}

/// <summary>One what-if: the harvest's yield and price as a percentage of the plan.</summary>
public sealed record RhshfSensitivityScenario(string Name, decimal YieldPercent, decimal PricePercent)
{
    /// <summary>The scenarios in BOA's Tallstone paper. One list, so the bank can change them in one place.</summary>
    public static readonly IReadOnlyList<RhshfSensitivityScenario> Standard =
    [
        new("Base case", 100m, 100m),
        new("5% yield and price decline", 95m, 95m),
        new("10% yield and price decline", 90m, 90m),
        new("Severe downside", 80m, 85m),
    ];
}

public sealed record RhshfSensitivityRow(
    RhshfSensitivityScenario Scenario,
    decimal GrossRevenue,
    decimal NetProfit,
    decimal CashAfterRepayment,
    decimal RevenueCoverage,
    decimal Dscr,
    bool DscrPass,
    bool AllGatesPass,
    RhshfAppraisalVerdict Verdict);
