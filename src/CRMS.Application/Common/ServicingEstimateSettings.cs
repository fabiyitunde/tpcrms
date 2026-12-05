namespace CRMS.Application.Common;

/// <summary>
/// Switches for the estimate fixes promised on CRMSQA#8 (CRMS-LR-004): the CRMS's own schedule
/// figures, where core banking's are not available, and how letters describe the repayment method.
/// <para>
/// Every switch changes what officers, borrowers or the portal see, so each defaults to off and is
/// turned on per environment (<c>Servicing__PerPeriodEstimateRate=true</c> and so on). Off is the
/// behaviour before the fix, kept until QA has checked the change on TEST.
/// </para>
/// </summary>
public sealed class ServicingEstimateSettings
{
    public const string SectionName = "Servicing";

    /// <summary>
    /// The CRMS's fallback schedule charges interest for the whole repayment period. Off, it charges
    /// one month's interest per instalment whatever the interval, so a quarterly loan shows about a
    /// third of its interest.
    /// </summary>
    public bool PerPeriodEstimateRate { get; set; }

    /// <summary>
    /// The corporate schedule download serves the schedule saved with the offer letter, or asks core
    /// banking for it with the real product and customer, and labels it by where it actually came
    /// from. Off, it always recalculates the CRMS estimate and prints the letter's source label.
    /// </summary>
    public bool CoreBankingScheduleDownload { get; set; }

    /// <summary>
    /// The corporate Key Facts Statement download serves the KFS saved when the offer was made. Off,
    /// it rebuilds one with no fees and its own effective rate, which can differ from the one issued.
    /// </summary>
    public bool StoredKfsDownload { get; set; }

    /// <summary>
    /// The NAMP portal is sent the instalment the offer letter prints (the average of the schedule),
    /// not the first instalment.
    /// </summary>
    public bool NampPortalInstalmentAsLetter { get; set; }

    /// <summary>
    /// NAMP no longer assumes 9% a year when no rate has been read from core banking: the portal is
    /// told no figures are available, and the appraisal says the rate is missing.
    /// </summary>
    public bool NampRequireInterestRate { get; set; }

    /// <summary>
    /// Letters describe the repayment frequency and method of the product core banking books, say
    /// that interest is charged per repayment period (as the CRMS books every loan), and say plainly
    /// when a schedule is the CRMS's estimate rather than core banking's.
    /// </summary>
    public bool ProductMethodWording { get; set; }
}
