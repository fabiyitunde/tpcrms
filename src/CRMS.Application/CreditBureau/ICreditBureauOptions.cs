namespace CRMS.Application.CreditBureau;

/// <summary>
/// The two bureau-check settings the handlers and pages need to read, without a dependency on the
/// SmartComply client's own settings class. Bound from the SmartComply section of configuration.
/// </summary>
public interface ICreditBureauOptions
{
    /// <summary>Send bureau checks through SmartComply's consolidated credit API (one call, every
    /// bureau) rather than the older per-bureau endpoints and the CRC-first chain.</summary>
    bool ConsolidatedCredit { get; }

    /// <summary>Bureau information older than this many days is flagged as stale on report cards.</summary>
    int StaleReportDays { get; }
}
