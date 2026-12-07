using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Namp.Services;

/// <summary>
/// The offer figures the NAMP portal is shown while an offer is open: rate, instalment, total
/// interest and total repayable, from the schedule of the loan deployment will book.
/// </summary>
/// <param name="InterestRatePerAnnum">Null only when no rate is known and
/// the <see cref="FinancialSwitchNames.NampRequireInterestRate"/> switch is on.</param>
/// <param name="Available">True when a schedule was calculated. Still true for the CRMS's estimate,
/// as the portal has always read it; whether to tell the portal which kind it got is the portal
/// team's call.</param>
public sealed record NampOfferFigures(
    decimal? InterestRatePerAnnum,
    decimal? Instalment,
    decimal? TotalInterest,
    decimal? TotalRepayable,
    bool Available,
    /// <summary>INDICATIVE_NOT_BOOKED while the IndicativePreviewMarking switch is on (CRMS-LR-004 BR-001):
    /// figures before booking are a preview. Null, as before, while it is off.</summary>
    string? ScheduleBasis = null)
{
    /// <summary>
    /// The instalment the offer letter prints: the average of the schedule's instalments, to the kobo.
    /// With equal instalments it is the instalment itself, give or take the last one's rounding; with
    /// equal principal it is what the borrower pays on average. The portal is sent the same figure
    /// (CRMSQA#8), so the borrower never sees one amount on the letter and another on the portal.
    /// </summary>
    public static decimal LetterInstalment(ProposedRepaymentSchedule schedule) =>
        schedule.Installments.Count > 0 ? Math.Round(schedule.Installments.Average(i => i.TotalDue), 2) : 0m;

    /// <summary>The rate NAMP used to assume when none had been read from core banking.</summary>
    public const decimal LegacyAssumedRate = 9m;

    public static async Task<NampOfferFigures> BuildAsync(
        NampApplication app, IFineractDirectService fineract, IFinancialSwitches? switches,
        ILogger logger, CancellationToken ct)
    {
        decimal? rate = app.ApprovedInterestRate ?? app.FineractNominalInterestRate;
        if (rate is null)
        {
            if (await switches.SwitchedOnAsync(FinancialSwitchNames.NampRequireInterestRate, ct))
            {
                // No rate has been read from core banking, so there is nothing true to show: say so
                // rather than quote 9%.
                logger.LogWarning("NAMP portal status: no interest rate on {Ref}; offer figures withheld", app.ApplicationReference);
                return new NampOfferFigures(null, null, null, null, false,
                    await IndicativePreview.OnAsync(switches, ct) ? IndicativePreview.PortalBasis : null);
            }
            rate = LegacyAssumedRate;
        }

        decimal? instalment = null, totalInterest = null, totalRepayable = null;
        var available = false;

        if (app.FineractProductId.HasValue && app.LoanAmount.HasValue && app.RequestedTenorMonths.HasValue)
        {
            try
            {
                // The schedule of the loan deployment will book: same product, customer, amount, tenor and rate.
                var result = await fineract.PreviewBookingScheduleAsync(new LoanSchedulePreviewRequest(
                    ClientId: app.FineractClientId ?? 0,
                    ProductId: app.FineractProductId.Value,
                    Principal: app.LoanAmount.Value,
                    TenorMonths: app.RequestedTenorMonths.Value,
                    InterestRatePerAnnum: rate.Value,
                    ExpectedDisbursementDate: DateTime.UtcNow.Date), ct);
                if (result.IsSuccess)
                {
                    var schedule = result.Value;
                    instalment = await switches.SwitchedOnAsync(FinancialSwitchNames.NampPortalInstalmentAsLetter, ct)
                        ? LetterInstalment(schedule)
                        : schedule.Installments.FirstOrDefault(i => i.PeriodNumber == 1)?.TotalDue;
                    totalInterest = schedule.TotalInterest;
                    totalRepayable = schedule.TotalRepayment;
                    available = true;
                }
                else
                {
                    logger.LogWarning("NAMP portal status: Fineract schedule calc failed for {Ref} — {Error}",
                        app.ApplicationReference, result.Error);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "NAMP portal status: Fineract schedule calc threw for {Ref}", app.ApplicationReference);
            }
        }

        return new NampOfferFigures(rate, instalment, totalInterest, totalRepayable, available,
            await IndicativePreview.OnAsync(switches, ct) ? IndicativePreview.PortalBasis : null);
    }
}
