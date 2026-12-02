namespace CRMS.Infrastructure.ExternalServices.SmartComply;

public class SmartComplySettings
{
    public const string SectionName = "SmartComply";
    
    public string BaseUrl { get; set; } = "https://adhere-api.smartcomply.com";
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 60;
    public bool UseMock { get; set; } = true;
    public bool DumpCacResponseToFile { get; set; } = false;

    /// <summary>
    /// True (the default) sends bureau checks through SmartComply's consolidated credit API: one call,
    /// every bureau, billed per call. False keeps the older per-bureau endpoints and the CRC-first
    /// fallback chain. SmartComply keeps the older endpoints until it retires them deliberately
    /// (3 to 6 months from December 2026, at our pace), so this is the way back if the new path
    /// misbehaves in production. Settable as SmartComply__ConsolidatedCredit.
    /// </summary>
    public bool ConsolidatedCredit { get; set; } = true;

    /// <summary>
    /// SmartComply serves stored bureau results, not a fresh enquiry per call. Bureau information
    /// whose enquiry date is older than this many days is flagged on the report card so the officer
    /// knows how old it is. Information only, never a block. Default 30.
    /// </summary>
    public int StaleReportDays { get; set; } = 30;

    /// <summary>
    /// SmartComply answers 503 bureau_unavailable (not billed) when a bureau link is slow; on
    /// 2026-12-02 one consolidated call in two did so and the next attempt succeeded. This is how
    /// many more times a consolidated call is tried before the check is marked failed. 0 turns the
    /// retry off. Default 1.
    /// </summary>
    public int ConsolidatedRetryAttempts { get; set; } = 1;

    /// <summary>Seconds to wait before each further attempt. Default 5.</summary>
    public int ConsolidatedRetryDelaySeconds { get; set; } = 5;
}
