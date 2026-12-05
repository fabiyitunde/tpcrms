namespace CRMS.Application.Common;

/// <summary>
/// On/off switches for the loan-servicing corrections (CRMSQA#6, #7), bound from the "Servicing"
/// configuration section. Each one changes what an officer sees at booking, so each defaults to off:
/// a deploy changes nothing until the bank turns the switch on (e.g. Servicing__RhshfBookOnAcceptedOfferTerms=true).
/// </summary>
public class ServicingOptions
{
    public const string SectionName = "Servicing";

    /// <summary>
    /// RH-SHF: book on the rate and tenor of the offer the FAC accepted, and refuse the booking when
    /// the core banking product no longer matches them. Off: books on the product's terms of the day,
    /// as before.
    /// </summary>
    public bool RhshfBookOnAcceptedOfferTerms { get; set; }

    /// <summary>
    /// Corporate: the Loan Officer's offer-acceptance step, and the booking after it, refuse while a
    /// mandatory condition precedent is neither satisfied nor waived — the check the older
    /// Operations path always made.
    /// </summary>
    public bool CorporateConditionsPrecedentGate { get; set; }

    /// <summary>
    /// Corporate and NAMP: confirm and hold the case at its booking stage before anything goes to core
    /// banking, so a loan core banking creates always has a case at the right stage to land on.
    /// </summary>
    public bool ClaimStageBeforeBooking { get; set; }

    /// <summary>Servicing:PortalEventsEnabled (CRMS-LR-003/006). Sends FACILITY_BOOKED to the RH-SHF
    /// portal and adds the loan number and disbursement date to its final-outcome update. Read live
    /// through <see cref="Servicing.IServicingSwitches"/>.</summary>
    public bool PortalEventsEnabled { get; set; }
}
