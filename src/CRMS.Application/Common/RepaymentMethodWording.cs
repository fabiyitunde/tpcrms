using CRMS.Domain.Interfaces;

namespace CRMS.Application.Common;

/// <summary>
/// How letters describe a loan's repayment: its frequency, its method and where its schedule came
/// from, all taken from the core banking product the loan is booked on (CRMSQA#8). The letters used to
/// print "Monthly" and "Equal Instalments (EMI)" whatever the product said. Used only when
/// <see cref="ServicingEstimateSettings.ProductMethodWording"/> is on.
/// </summary>
public static class RepaymentMethodWording
{
    /// <summary>Printed as the schedule's source when core banking calculated it.</summary>
    public const string CoreBankingSource = "Core banking";

    /// <summary>Printed as the schedule's source when the CRMS's own estimate stood in.</summary>
    public const string EstimateSource = "CRMS estimate";

    /// <summary>The note a letter carries when its schedule is the CRMS's estimate.</summary>
    public const string EstimateNotice =
        "The repayment schedule in this letter is an estimate. Core banking sets the final schedule when "
        + "the loan is booked, and its figures may differ slightly.";

    /// <summary>
    /// How interest is charged on every loan the CRMS books: core banking is asked to calculate it per
    /// repayment period (interestCalculationPeriodType 1), not per day.
    /// </summary>
    public static string InterestBasis(decimal annualRatePercent) =>
        $"Interest is charged at {annualRatePercent:0.##}% per annum for each repayment period.";

    public static string Source(bool fromCoreBanking) => fromCoreBanking ? CoreBankingSource : EstimateSource;

    /// <summary>"Monthly", "Quarterly", "Every 2 months", "Weekly"... Monthly when there is no
    /// product, because the CRMS's estimate is then monthly.</summary>
    public static string Frequency(FineractLoanProduct? product)
    {
        if (product is null) return "Monthly";
        var every = Math.Max(1, product.RepaymentEvery);
        var unit = product.RepaymentFrequencyType ?? "";

        if (unit.Contains("week", StringComparison.OrdinalIgnoreCase))
            return every switch { 1 => "Weekly", 2 => "Fortnightly", _ => $"Every {every} weeks" };
        if (unit.Contains("day", StringComparison.OrdinalIgnoreCase))
            return every == 1 ? "Daily" : $"Every {every} days";

        return every switch
        {
            1 => "Monthly",
            3 => "Quarterly",
            6 => "Half-yearly",
            12 => "Yearly",
            _ => $"Every {every} months"
        };
    }

    /// <summary>
    /// The product's amortisation and interest type in plain words. With no product, the CRMS's
    /// estimate's own method (equal instalments on the reducing balance), said to be the estimate's.
    /// </summary>
    public static string Method(FineractLoanProduct? product)
    {
        if (product is null)
            return "Equal instalments, interest on the reducing balance (estimate)";

        var instalments = (product.AmortizationType ?? "").Contains("installment", StringComparison.OrdinalIgnoreCase)
            || (product.AmortizationType ?? "").Contains("instalment", StringComparison.OrdinalIgnoreCase)
            ? "Equal instalments"
            : "Equal principal repayments";
        var interest = (product.InterestType ?? "").Contains("flat", StringComparison.OrdinalIgnoreCase)
            ? "flat interest on the amount borrowed"
            : "interest on the reducing balance";
        return $"{instalments}, {interest}";
    }
}
