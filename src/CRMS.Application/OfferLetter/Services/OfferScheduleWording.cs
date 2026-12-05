using CRMS.Application.Common;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.OfferLetter.Services;

/// <summary>
/// What a corporate offer letter, its schedule and its KFS say about how the loan is repaid and where
/// the schedule came from. With <see cref="ServicingEstimateSettings.ProductMethodWording"/> off it is
/// the old fixed wording; on, it follows the core banking product and says plainly when the schedule
/// is the CRMS's estimate (CRMSQA#8).
/// </summary>
public sealed record OfferScheduleWording(
    string RepaymentFrequency,
    string AmortizationMethod,
    string ScheduleSource,
    string? EstimateNotice,
    // Null keeps the KFS's own fixed wording.
    string? KfsRepaymentFrequency,
    string? KfsAmortizationMethod)
{
    public static OfferScheduleWording For(
        ServicingEstimateSettings settings, FineractLoanProduct? product, ProposedRepaymentSchedule schedule)
    {
        if (!settings.ProductMethodWording)
            return new("Monthly", "Equal Installments (EMI)", schedule.SourceLabel, null, null, null);

        // The estimate follows the product's repayment pattern too, so the product describes either.
        var frequency = RepaymentMethodWording.Frequency(product);
        var method = RepaymentMethodWording.Method(product);
        return new(
            frequency,
            method,
            RepaymentMethodWording.Source(schedule.FromCoreBanking),
            schedule.FromCoreBanking ? null : RepaymentMethodWording.EstimateNotice,
            frequency,
            method);
    }
}
