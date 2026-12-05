using CRMS.Application.Common;
using CRMS.Application.Servicing;
using Microsoft.Extensions.Options;

namespace CRMS.Infrastructure.Services.Servicing;

public class ServicingSwitches : IServicingSwitches
{
    private readonly IOptionsMonitor<ServicingOptions> _options;

    public ServicingSwitches(IOptionsMonitor<ServicingOptions> options) => _options = options;

    public bool PortalEventsEnabled => _options.CurrentValue.PortalEventsEnabled;
}
