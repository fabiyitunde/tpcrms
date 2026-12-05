namespace CRMS.Application.Common;

/// <summary>
/// Switches for showing core banking's own figure where the CRMS used to show one it worked out or
/// recorded itself (CRMSQA#9). Each changes what officers or partners see, so each starts off and is
/// turned on per environment once QA has checked it: Servicing__ExposureOverdueFromCoreBanking=true.
/// </summary>
public class CoreBankingFactSettings
{
    public const string SectionName = "Servicing";

    /// <summary>Farmer 360 takes a loan's overdue amount and days past due from core banking's arrears
    /// figures, the ones the NAMP partner already receives, instead of adding up the schedule itself,
    /// and says which of the two each figure came from.</summary>
    public bool ExposureOverdueFromCoreBanking { get; set; }

    /// <summary>An RH-SHF loan's disbursement date is core banking's, not the moment the officer
    /// pressed the button. The date is captured either way; this only decides whether it is shown.</summary>
    public bool RhshfCoreBankingDisbursementDate { get; set; }
}
