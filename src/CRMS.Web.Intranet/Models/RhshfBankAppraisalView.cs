using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Web.Intranet.Models;

/// <summary>
/// What the bank-model appraisal summary shows, whether it comes from the live calculation in the
/// appraisal modal or from a saved report on the tab. Both are produced by
/// RhshfViabilityCalculator.ComputeBankModel; this only puts them in one shape for the component.
/// </summary>
public record RhshfBankAppraisalView(
    string Currency,
    decimal GrossRevenue,
    decimal DirectCost,
    decimal NetProfit,
    decimal Principal,
    decimal Interest,
    decimal AmountDue,
    int TenorMonths,
    decimal InterestRatePercent,
    decimal UpfrontFees,
    decimal RevenueCoverage,
    decimal EquityPercent,
    decimal DebtPercent,
    decimal BorrowerEquity,
    decimal CashAfterRepayment,
    IReadOnlyList<RhshfAppraisalGate> Gates,
    RhshfAppraisalVerdict Verdict,
    string Narrative)
{
    public decimal EquityToDebt => Principal == 0 ? 0m : BorrowerEquity / Principal;

    /// <summary>Next season's field costs and overheads, funded from the cash left after repayment?</summary>
    public bool CoversNextCycle => CashAfterRepayment >= BorrowerEquity;

    public static RhshfBankAppraisalView FromLive(
        RhshfBankModelResult r, RhshfBankModelLimits limits, string applicant, string currency,
        int tenorMonths, decimal ratePercent)
    {
        var gates = r.Gates(limits, currency);
        return new(currency, r.GrossRevenue, r.DirectCost, r.NetProfit, r.FinancedCost, r.Interest, r.AmountDue,
            tenorMonths, ratePercent, r.UpfrontFees, r.RevenueCoverage, r.EquityPercent, r.DebtPercent, r.BorrowerEquity,
            r.CashAfterRepayment,
            gates, r.Verdict,
            RhshfAppraisalNarrative.For(r.Verdict, applicant, currency, r.FinancedCost, r.NetProfit, r.Npv, r.Bcr,
                r.RevenueCoverage, r.EquityPercent, r.LoanToTurnoverPercent, r.PeakTurnover,
                r.MaxFacilityAtTurnoverCap(limits), limits.MaxLoanToPeakTurnoverPercent,
                gates.Where(g => !g.Pass).Select(g => g.Failure)));
    }

    public static RhshfBankAppraisalView? FromSaved(RhshfAppraisalReportDto r, string applicant, string currency) =>
        r.Bank is not { } b ? null
            : new(currency, r.GrossRevenue, b.DirectProjectCost, b.NetProfit, r.FinancedInputCost, r.InterestCharge,
                r.AmountDueAtHarvest, r.CycleMonths, r.InterestRatePercent, b.UpfrontFees, b.RevenueCoverage,
                b.EquityPercent, b.DebtPercent, b.BorrowerEquity, b.CashAfterRepayment, r.Gates, b.Verdict,
                r.VerdictNarrative(applicant, currency) ?? string.Empty);
}
