namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// The RH-SHF financial appraisal, as BOA's credit appraisal calculator defines it
/// (docs/rhshf resources/RHSHF boa_credit_appraisal_financial_evaluation_calculator.html).
///
/// Lives in the domain and is re-computed server-side on every save, and the appraisal screen calls
/// the same method as the officer types — unlike NAMP's equivalent, which computes in the Razor view
/// and whose handler stores whatever the browser posted.
///
/// Three deliberate departures from the bank's HTML, decided when it was adopted (2026-11-30) and
/// raised with the bank for confirmation:
/// <list type="bullet">
/// <item>The loan's terms are the core banking product's rate, interest method and repayment style,
/// over the tenor and grace period the case's season sets, not the template's hard-coded 6 months
/// with 4 months' grace. The interest is the repayment schedule's (see <see cref="RhshfBankModelInputs.Interest"/>),
/// which is how the template itself works the months out.</item>
/// <item>DSCR counts the loan principal once. The template deducts it as a project cost and then
/// divides by a repayment that includes it again, so its own sample case — ₦1.28B net profit,
/// revenue covering the repayment 4.7 times — scores 0.71 and is declined.</item>
/// <item>NPV is discounted at the hurdle rate over the product tenor, where the template uses a flat
/// 0.87 (one year at 15%) while describing it as six months.</item>
/// </list>
/// NPV &gt; 0 and BCR ≥ 1 are both kept because the bank's criteria list both, but they cannot
/// disagree: each compares the same revenue with the same costs.
/// </summary>
public static class RhshfViabilityCalculator
{
    public static RhshfBankModelResult ComputeBankModel(RhshfBankModelInputs input, RhshfBankModelLimits limits)
    {
        var crops = input.Crops.Where(c => c.Hectares > 0).ToList();
        var loss = Math.Clamp(input.AggregationLossPercent, 0m, 100m) / 100m;
        var tenorYears = input.TenorMonths <= 0 ? 0m : input.TenorMonths / 12m;

        // ── Output and revenue ───────────────────────────────────────────
        var totalHectares = crops.Sum(c => c.Hectares);
        var grossOutputKg = crops.Sum(c => c.Hectares * c.YieldKgPerHectare);
        var netMarketableKg = grossOutputKg * (1m - loss);
        // Per crop, so a high-value crop's price is not averaged onto a low-value crop's tonnage.
        var grossRevenue = crops.Sum(c => c.Hectares * c.YieldKgPerHectare * (1m - loss) * c.PricePerKg);

        // ── Costs ────────────────────────────────────────────────────────
        var fieldCosts = totalHectares * input.FieldOpCostPerHectare;
        var directCost = input.FinancedCost + fieldCosts;
        var overheads = input.ManagementOverheads;
        var bankCharges = grossRevenue * limits.BankChargesPercent / 100m;

        // The schedule's interest when the caller has it (every appraisal does: RhshfProductTerms gives
        // the same estimate the offer letter prints). Without one, interest on the whole amount for the
        // whole tenor, which is right only for a single payment at the end or a flat-rate product.
        var interest = input.Interest ?? input.FinancedCost * input.InterestRatePercent / 100m * tenorYears;
        var amountDue = input.FinancedCost + interest;

        var netProfit = grossRevenue - directCost - overheads - interest - bankCharges;

        // What is left at harvest to repay the bank: sales less the costs the borrower funded itself.
        // The financed inputs are not deducted — they are the loan, and repaying it is the debt service.
        var cashForDebtService = grossRevenue - fieldCosts - overheads - bankCharges;
        var dscr = amountDue == 0 ? 0m : cashForDebtService / amountDue;
        var revenueCoverage = amountDue == 0 ? 0m : grossRevenue / amountDue;

        // ── Viability ────────────────────────────────────────────────────
        var discountFactor = (decimal)(1d / Math.Pow(1d + (double)(limits.HurdleRatePercent / 100m), (double)tenorYears));
        var projectCostBeforeFinance = directCost + overheads;
        var npv = discountFactor * (grossRevenue - projectCostBeforeFinance);
        var bcr = projectCostBeforeFinance == 0 ? 0m : grossRevenue / projectCostBeforeFinance;

        decimal? loanToTurnover = input.PeakTurnover is > 0 ? input.FinancedCost / input.PeakTurnover.Value * 100m : null;

        // Borrower equity is what the FAC and its farmers carry themselves, as the bank's template
        // defines it: their field costs and overheads, set against the loan.
        var borrowerEquity = fieldCosts + overheads;
        var projectCost = input.FinancedCost + borrowerEquity;
        var equityPercent = projectCost == 0 ? 0m : borrowerEquity / projectCost * 100m;
        var debtPercent = projectCost == 0 ? 0m : input.FinancedCost / projectCost * 100m;
        var equityToDebt = input.FinancedCost == 0 ? 0m : borrowerEquity / input.FinancedCost;

        // ── Supporting figures (shown, not gated) ────────────────────────
        var blendedYield = totalHectares == 0 ? 0m : grossOutputKg / totalHectares;
        var blendedPrice = netMarketableKg == 0 ? 0m : grossRevenue / netMarketableKg;
        var grossMarginPercent = grossRevenue == 0 ? 0m : netProfit / grossRevenue * 100m;

        // The farmer's own money goes in at the start (field costs); everything else settles at harvest.
        var netAtHarvest = grossRevenue - overheads - bankCharges - amountDue;
        var irr = Irr([-fieldCosts, netAtHarvest], tenorYears);

        // Yield and price at which DSCR falls to exactly 1, everything else held. Bank charges move
        // with revenue, so the revenue needed is grossed up for them.
        var chargeFactor = 1m - limits.BankChargesPercent / 100m;
        var requiredRevenue = chargeFactor <= 0 ? (decimal?)null : (amountDue + fieldCosts + overheads) / chargeFactor;
        decimal? breakEvenYield = requiredRevenue is { } ry && totalHectares > 0 && blendedPrice > 0 && loss < 1m
            ? ry / (totalHectares * (1m - loss) * blendedPrice) : null;
        decimal? breakEvenPrice = requiredRevenue is { } rp && netMarketableKg > 0 ? rp / netMarketableKg : null;

        // ── Gates ────────────────────────────────────────────────────────
        var equityPass = input.FinancedCost > 0 && equityPercent >= limits.MinBorrowerEquityPercent;
        var turnoverPass = loanToTurnover is { } ltt && ltt <= limits.MaxLoanToPeakTurnoverPercent;
        var obligorPass = input.FinancedCost <= limits.ObligorLimit;
        var npvPass = npv > 0;
        var bcrPass = bcr >= limits.MinBcr;
        // The bank: "any figure above 1.0". At exactly the minimum the borrower only breaks even.
        var dscrPass = dscr > limits.MinDscr;

        var allPass = equityPass && turnoverPass && obligorPass && npvPass && bcrPass && dscrPass;
        var onlyTurnoverFails = !turnoverPass && loanToTurnover.HasValue
            && equityPass && obligorPass && npvPass && bcrPass && dscrPass;

        var verdict = allPass && netProfit > 0 ? RhshfAppraisalVerdict.Recommended
            : onlyTurnoverFails && netProfit > 0 ? RhshfAppraisalVerdict.Conditional
            : RhshfAppraisalVerdict.NotRecommended;

        return new RhshfBankModelResult(
            TotalHectares: totalHectares,
            GrossOutputKg: Round(grossOutputKg),
            NetMarketableKg: Round(netMarketableKg),
            GrossRevenue: Round(grossRevenue),
            FinancedCost: Round(input.FinancedCost),
            FieldCosts: Round(fieldCosts),
            DirectCost: Round(directCost),
            Overheads: Round(overheads),
            BankCharges: Round(bankCharges),
            Interest: Round(interest),
            AmountDue: Round(amountDue),
            NetProfit: Round(netProfit),
            CashForDebtService: Round(cashForDebtService),
            Dscr: Round(dscr, 4),
            RevenueCoverage: Round(revenueCoverage, 4),
            DiscountFactor: Round(discountFactor, 6),
            Npv: Round(npv),
            Bcr: Round(bcr, 4),
            PeakTurnover: input.PeakTurnover,
            LoanToTurnoverPercent: loanToTurnover is { } l ? Round(l) : null,
            BorrowerEquity: Round(borrowerEquity),
            ProjectCost: Round(projectCost),
            EquityPercent: Round(equityPercent),
            DebtPercent: Round(debtPercent),
            EquityToDebt: Round(equityToDebt, 4),
            UpfrontFees: Round(input.UpfrontFees),
            BlendedYieldKgPerHectare: Round(blendedYield),
            BlendedPricePerKg: Round(blendedPrice),
            GrossMarginPercent: Round(grossMarginPercent),
            Irr: irr is { } i ? Round(i, 6) : null,
            NetReturnToFarmer: Round(netAtHarvest - fieldCosts),
            BreakEvenYieldKgPerHectare: breakEvenYield is { } by ? Round(by) : null,
            BreakEvenPricePerKg: breakEvenPrice is { } bp ? Round(bp) : null,
            YieldHeadroomPercent: HeadroomPercent(blendedYield, breakEvenYield) is { } yh ? Round(yh) : null,
            PriceHeadroomPercent: HeadroomPercent(blendedPrice, breakEvenPrice) is { } ph ? Round(ph) : null,
            EquityPass: equityPass,
            TurnoverCapPass: turnoverPass,
            ObligorPass: obligorPass,
            NpvPass: npvPass,
            BcrPass: bcrPass,
            DscrPass: dscrPass,
            Verdict: verdict);
    }

    /// <summary>NPV of a dated series at a hurdle rate. Element 0 is at t=0; element 1 at t=cycleYears.</summary>
    public static decimal Npv(decimal[] series, decimal cycleYears, decimal hurdleRatePercent)
    {
        var rate = (double)(hurdleRatePercent / 100m);
        double npv = 0;
        for (var i = 0; i < series.Length; i++)
        {
            var t = i == 0 ? 0d : (double)cycleYears;
            npv += (double)series[i] / Math.Pow(1 + rate, t);
        }
        return (decimal)npv;
    }

    /// <summary>
    /// Annualised IRR by bisection on the discount rate that zeroes NPV.
    ///
    /// A real root-find, not NAMP's closed-form stand-in (annual surplus ÷ equity, minus a flat 5
    /// percentage points), which is not an internal rate of return by any definition and cannot be
    /// reconciled with the cash flows it claims to describe.
    ///
    /// Returns null when the series has no sign change (all-positive or all-negative flows), because
    /// no IRR exists — reporting a number there would be inventing one.
    /// </summary>
    public static decimal? Irr(decimal[] series, decimal cycleYears, decimal tolerance = 0.0000001m, int maxIterations = 200)
    {
        if (series.Length < 2 || cycleYears <= 0) return null;
        if (series.All(v => v >= 0) || series.All(v => v <= 0)) return null;

        double NpvAt(double rate)
        {
            double sum = 0;
            for (var i = 0; i < series.Length; i++)
            {
                var t = i == 0 ? 0d : (double)cycleYears;
                sum += (double)series[i] / Math.Pow(1 + rate, t);
            }
            return sum;
        }

        // Bracket the root. Lower bound sits just above -100% (a total loss asymptote); expand the
        // upper bound until the sign flips or we give up.
        double lo = -0.9999, hi = 1.0;
        var fLo = NpvAt(lo);
        var fHi = NpvAt(hi);

        var expansions = 0;
        while (fLo * fHi > 0 && expansions++ < 60)
        {
            hi *= 2;
            fHi = NpvAt(hi);
        }
        if (fLo * fHi > 0) return null; // no sign change found within a sane range

        for (var i = 0; i < maxIterations; i++)
        {
            var mid = (lo + hi) / 2;
            var fMid = NpvAt(mid);

            if (Math.Abs(fMid) < (double)tolerance || (hi - lo) / 2 < (double)tolerance)
                return (decimal)mid;

            if (fLo * fMid < 0) { hi = mid; fHi = fMid; }
            else { lo = mid; fLo = fMid; }
        }

        return (decimal)((lo + hi) / 2);
    }

    /// <summary>Headroom as a percentage of the expected figure. Positive = buffer, negative = the
    /// plan is already under water on that dimension.</summary>
    public static decimal? HeadroomPercent(decimal expected, decimal? breakEven)
    {
        if (breakEven is null || expected <= 0) return null;
        return (expected - breakEven.Value) / expected * 100m;
    }

    private static decimal Round(decimal value, int places = 2) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero);
}

/// <summary>One crop on the farm plan, as the calculator needs it.</summary>
public record RhshfCropLine(decimal Hectares, decimal YieldKgPerHectare, decimal PricePerKg);

/// <summary>What the appraisal is computed from. The loan amount, rate and tenor are the case's and
/// the product's; the officer supplies only the cost and loss assumptions.</summary>
/// <param name="Interest">The interest the loan's repayment schedule charges over the tenor
/// (<c>RhshfProductTerms.EstimatedInterest</c>): on a reducing balance it falls as each instalment is
/// paid. Null falls back to the whole amount for the whole tenor.</param>
public record RhshfBankModelInputs(
    IReadOnlyList<RhshfCropLine> Crops,
    decimal FinancedCost,
    decimal FieldOpCostPerHectare,
    decimal ManagementOverheads,
    decimal AggregationLossPercent,
    decimal InterestRatePercent,
    int TenorMonths,
    decimal? PeakTurnover,
    decimal UpfrontFees,
    decimal? Interest = null);

/// <summary>The bank's acceptance criteria and the two rates the model depends on.</summary>
public record RhshfBankModelLimits(
    decimal MinBorrowerEquityPercent,
    decimal MaxLoanToPeakTurnoverPercent,
    decimal ObligorLimit,
    decimal MinBcr,
    decimal MinDscr,
    decimal HurdleRatePercent,
    decimal BankChargesPercent);

/// <summary>The system's suggestion, in the bank template's three outcomes. The officer still decides.</summary>
public enum RhshfAppraisalVerdict
{
    Recommended,
    /// <summary>Viable, but the loan is over the turnover cap: it needs a parent guarantee or a smaller facility.</summary>
    Conditional,
    NotRecommended
}

/// <summary>Computed appraisal figures. All derived — never user-entered.</summary>
public record RhshfBankModelResult(
    decimal TotalHectares,
    decimal GrossOutputKg,
    decimal NetMarketableKg,
    decimal GrossRevenue,
    decimal FinancedCost,
    decimal FieldCosts,
    decimal DirectCost,
    decimal Overheads,
    decimal BankCharges,
    decimal Interest,
    decimal AmountDue,
    decimal NetProfit,
    decimal CashForDebtService,
    decimal Dscr,
    decimal RevenueCoverage,
    decimal DiscountFactor,
    decimal Npv,
    decimal Bcr,
    decimal? PeakTurnover,
    decimal? LoanToTurnoverPercent,
    decimal BorrowerEquity,
    decimal ProjectCost,
    decimal EquityPercent,
    decimal DebtPercent,
    decimal EquityToDebt,
    decimal UpfrontFees,
    decimal BlendedYieldKgPerHectare,
    decimal BlendedPricePerKg,
    decimal GrossMarginPercent,
    decimal? Irr,
    decimal NetReturnToFarmer,
    decimal? BreakEvenYieldKgPerHectare,
    decimal? BreakEvenPricePerKg,
    decimal? YieldHeadroomPercent,
    decimal? PriceHeadroomPercent,
    bool EquityPass,
    bool TurnoverCapPass,
    bool ObligorPass,
    bool NpvPass,
    bool BcrPass,
    bool DscrPass,
    RhshfAppraisalVerdict Verdict)
{
    public bool AllGatesPass => EquityPass && TurnoverCapPass && ObligorPass && NpvPass && BcrPass && DscrPass;

    /// <summary>Cash left at harvest once the loan is repaid.</summary>
    public decimal CashAfterRepayment => CashForDebtService - AmountDue;

    /// <summary>Whether that cash would fund next season's field costs and overheads. The bank's
    /// cash-flow check (2026-11-30): shown for information, not a criterion, as RH-SHF is a one-off
    /// facility.</summary>
    public bool CoversNextCycle => CashAfterRepayment >= BorrowerEquity;

    /// <summary>The facility the turnover cap would allow, for the Conditional verdict.</summary>
    public decimal? MaxFacilityAtTurnoverCap(RhshfBankModelLimits limits) =>
        PeakTurnover is > 0 ? Math.Round(PeakTurnover.Value * limits.MaxLoanToPeakTurnoverPercent / 100m, 2) : null;

    /// <summary>The six criteria in the bank's order, each with the figure reached and the bar it
    /// had to clear. One list for the screen, the PDF, the save refusal and the advisory.</summary>
    public IReadOnlyList<RhshfAppraisalGate> Gates(RhshfBankModelLimits limits, string currency) =>
        RhshfAppraisalGate.BankGates(
            EquityPercent, DebtPercent, LoanToTurnoverPercent, FinancedCost, Npv, Bcr, Dscr,
            EquityPass, TurnoverCapPass, ObligorPass, NpvPass, BcrPass, DscrPass,
            limits.MinBorrowerEquityPercent, limits.MaxLoanToPeakTurnoverPercent, limits.ObligorLimit,
            limits.MinBcr, limits.MinDscr, limits.HurdleRatePercent, currency);
}

/// <summary>One acceptance criterion's outcome. <see cref="Failure"/> is the sentence used when an
/// officer has to justify passing a case that missed it.</summary>
public record RhshfAppraisalGate(string Name, string Actual, string Benchmark, bool Pass, string Failure)
{
    public static IReadOnlyList<RhshfAppraisalGate> BankGates(
        decimal equityPercent, decimal debtPercent, decimal? loanToTurnoverPercent, decimal financedCost,
        decimal npv, decimal bcr, decimal dscr,
        bool equityPass, bool turnoverPass, bool obligorPass, bool npvPass, bool bcrPass, bool dscrPass,
        decimal minEquityPercent, decimal maxLoanToTurnoverPercent, decimal obligorLimit,
        decimal minBcr, decimal minDscr, decimal hurdleRatePercent, string currency) =>
    [
        new("Equity / debt financing",
            $"{equityPercent:N1}% equity / {debtPercent:N1}% debt",
            $"Borrower equity at least {minEquityPercent:0.##}% of project cost",
            equityPass,
            $"borrower equity is {equityPercent:N1}% of project cost against a minimum of {minEquityPercent:0.##}%"),
        new("Loan to peak turnover",
            loanToTurnoverPercent is { } ltt ? $"{ltt:N0}% of peak turnover" : "No turnover on file",
            $"At most {maxLoanToTurnoverPercent:0.##}% of peak annual turnover",
            turnoverPass,
            loanToTurnoverPercent is { } l
                ? $"the loan is {l:N0}% of peak annual turnover against a cap of {maxLoanToTurnoverPercent:0.##}%"
                : "there is no turnover to measure the loan against (no audited financial statements captured)"),
        new("Single obligor limit",
            $"{currency} {financedCost:N2}",
            $"At most {currency} {obligorLimit:N0}",
            obligorPass,
            $"the loan of {currency} {financedCost:N2} is over the single obligor limit of {currency} {obligorLimit:N0}"),
        new("Net present value",
            $"{currency} {npv:N2}",
            $"Positive at {hurdleRatePercent:0.##}% discount rate",
            npvPass,
            $"NPV is {currency} {npv:N2}, which is not positive"),
        new("Benefit-cost ratio",
            $"{bcr:N2}",
            $"At least {minBcr:0.00}",
            bcrPass,
            $"BCR is {bcr:N2} against a minimum of {minBcr:0.00}"),
        new("Debt service coverage",
            $"{dscr:N2}×",
            $"Above {minDscr:0.00}×",
            dscrPass,
            $"DSCR is {dscr:N2}; it must be above {minDscr:0.00}"),
    ];
}

/// <summary>The suggested outcome in words, as the bank's calculator words it, for the screen, the
/// credit appraisal memo and the loan pack.</summary>
public static class RhshfAppraisalNarrative
{
    public static string Headline(RhshfAppraisalVerdict verdict) => verdict switch
    {
        RhshfAppraisalVerdict.Recommended => "Recommended for approval",
        RhshfAppraisalVerdict.Conditional => "Conditional approval: turnover cap exceeded",
        _ => "Not recommended",
    };

    public static string For(
        RhshfAppraisalVerdict verdict, string applicant, string currency,
        decimal loan, decimal netProfit, decimal npv, decimal bcr, decimal revenueCoverage, decimal equityPercent,
        decimal? loanToTurnoverPercent, decimal? peakTurnover, decimal? maxFacility, decimal maxLoanToTurnoverPercent,
        IEnumerable<string> failures)
    {
        var who = string.IsNullOrWhiteSpace(applicant) ? "the applicant" : applicant;
        var missed = failures.ToList();
        if (netProfit <= 0) missed.Add("the project makes no net profit");
        return verdict switch
        {
            RhshfAppraisalVerdict.Recommended =>
                $"The facility of {currency} {loan:N2} for {who} meets every acceptance criterion under the RH-SHF window. "
                + $"Sales cover the repayment {revenueCoverage:N1} times and the projected net profit is {currency} {netProfit:N2} "
                + $"(NPV {currency} {npv:N2}, BCR {bcr:N2}, borrower equity {equityPercent:N1}% of project cost).",
            RhshfAppraisalVerdict.Conditional =>
                $"The project is viable, but the facility of {currency} {loan:N2} is {loanToTurnoverPercent:N0}% of the applicant's "
                + $"peak annual turnover ({currency} {peakTurnover:N2}), above the {maxLoanToTurnoverPercent:0.##}% cap. "
                + $"It may proceed with a verified parent company guarantee, or with the facility reduced to {currency} {maxFacility:N2}.",
            _ =>
                $"The projected net profit is {currency} {netProfit:N2}, and the appraisal misses: {string.Join("; ", missed)}. "
                + "Restructure the economics of production before presenting the case to committee.",
        };
    }
}
