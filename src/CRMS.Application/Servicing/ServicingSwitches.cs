namespace CRMS.Application.Servicing;

/// <summary>The servicing switches as they stand now; read on each use, so a change to configuration
/// takes effect without a restart. Backed by <see cref="Common.ServicingOptions"/> (section "Servicing").</summary>
public interface IServicingSwitches
{
    bool PortalEventsEnabled { get; }
}
