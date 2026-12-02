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

    /// <summary>How many more times a consolidated call is tried after SmartComply answers that the
    /// bureaus are temporarily unavailable (none of those answers is billed). 0 turns the retry off.</summary>
    int ConsolidatedRetryAttempts { get; }

    /// <summary>Seconds to wait before each further attempt.</summary>
    int ConsolidatedRetryDelaySeconds { get; }
}
