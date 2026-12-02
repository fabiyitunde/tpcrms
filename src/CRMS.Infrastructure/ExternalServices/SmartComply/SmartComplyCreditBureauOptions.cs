using CRMS.Application.CreditBureau;
using Microsoft.Extensions.Options;

namespace CRMS.Infrastructure.ExternalServices.SmartComply;

/// <summary>Hands the SmartComply section's bureau-check switches to the Application layer.</summary>
public sealed class SmartComplyCreditBureauOptions : ICreditBureauOptions
{
    private readonly IOptionsMonitor<SmartComplySettings> _settings;

    public SmartComplyCreditBureauOptions(IOptionsMonitor<SmartComplySettings> settings)
    {
        _settings = settings;
    }

    public bool ConsolidatedCredit => _settings.CurrentValue.ConsolidatedCredit;

    public int StaleReportDays => Math.Max(1, _settings.CurrentValue.StaleReportDays);
}
