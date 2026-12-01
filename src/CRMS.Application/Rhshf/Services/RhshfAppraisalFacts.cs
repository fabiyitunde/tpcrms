using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Services;

/// <summary>
/// The figures the financial appraisal reads from elsewhere rather than asks the officer for. One
/// place, so the live calculator on the appraisal screen and the server-side save agree.
/// </summary>
public static class RhshfAppraisalFacts
{
    /// <summary>How many of the most recent audited years the peak is taken from, as the bank's
    /// calculator has it.</summary>
    public const int TurnoverYears = 3;

    /// <summary>The FAC's highest annual revenue across its last three audited years, with the year.
    /// The bank accepts audited accounts only (its confirmation of 30 November 2026), so management,
    /// draft and projected years and rejected statements are left out. Null when no audited year
    /// carries revenue.</summary>
    public static (decimal Amount, int Year)? PeakTurnover(IEnumerable<RhshfFinancialStatement> statements) =>
        statements
            .Where(s => s.YearType == RhshfFinancialYearType.Audited && s.Status != RhshfFinancialStatementStatus.Rejected)
            .Where(s => s.Revenue is > 0)
            .OrderByDescending(s => s.FinancialYear)
            .Take(TurnoverYears)
            .OrderByDescending(s => s.Revenue)
            .ThenByDescending(s => s.FinancialYear)
            .Select(s => ((decimal Amount, int Year)?)(s.Revenue!.Value, s.FinancialYear))
            .FirstOrDefault();

    /// <summary>
    /// What the core banking product charges upfront on a loan of <paramref name="principal"/>:
    /// percentage charges on the loan amount plus flat ones. Charges the EOP already finances are
    /// left out, as the offer letter and the booking leave them out, and so are overdue penalties.
    /// </summary>
    public static decimal UpfrontFees(
        IEnumerable<FineractLoanProductCharge> productCharges,
        IEnumerable<(string Code, string Label)> financedCharges,
        decimal principal)
    {
        var financed = financedCharges.ToList();
        return Math.Round(productCharges
            .Where(c => c.TimeTypeId != FineractLoanProductCharge.OverdueInstallmentTimeType)
            .Where(c => !RhshfFinancedChargeMatcher.IsAlreadyFinanced(c.Name, financed))
            .Sum(c => c.IsPercentage ? principal * c.Amount / 100m : c.Amount), 2, MidpointRounding.AwayFromZero);
    }
}
