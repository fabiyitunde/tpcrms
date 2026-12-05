namespace CRMS.Application.Servicing;

/// <summary>
/// Settings for loan servicing (CRMS-LR-003 onwards), section "Servicing". Every switch here turns on
/// something the portal or users would see, and defaults off: recording facilities is always on, but
/// telling anyone outside the CRMS about them waits until the bank says so.
/// </summary>
public class ServicingOptions
{
    public const string SectionName = "Servicing";

    /// <summary>Servicing:PortalEventsEnabled. Sends FACILITY_BOOKED to the RH-SHF portal and adds the
    /// loan number and disbursement date to its final-outcome update.</summary>
    public bool PortalEventsEnabled { get; set; }
}

/// <summary>The servicing switches as they stand now; read on each use, so a change to configuration
/// takes effect without a restart.</summary>
public interface IServicingSwitches
{
    bool PortalEventsEnabled { get; }
}
