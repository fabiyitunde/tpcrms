using CRMS.Application.Certification;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace CRMS.Infrastructure.Services;

/// <summary>
/// Builds this host's release-guard settings (CRMS-LR-020 G8) from configuration and the host: on unless
/// Servicing:ReleaseControls:Production is explicitly false, and never off on a production host (ASP.NET Production whose
/// Servicing:EnvironmentName does not name a test environment). A host that cannot say what it is counts as production.
/// </summary>
public static class ReleaseControlSetup
{
    public static ReleaseControlSettings Build(IConfiguration configuration, IHostEnvironment? host, string servicingEnvironment)
    {
        var settings = configuration.GetSection(ReleaseControlSettings.SectionName).Get<ReleaseControlSettings>() ?? new ReleaseControlSettings();
        settings.HostIsProduction = ReleaseControlSettings.IsProductionHost(host is null || host.IsProduction(), servicingEnvironment);
        return settings;
    }
}
