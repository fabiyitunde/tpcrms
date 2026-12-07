namespace CRMS.Application.Posting;

/// <summary>
/// Timings of the posting orchestrator (CRMS-LR-013), configuration section "Posting". None of them changes what is
/// posted; they say how long the CRMS waits before it calls something late or missing.
/// </summary>
public class PostingSettings
{
    public const string SectionName = "Posting";

    /// <summary>How often the worker looks for queued, in-flight and unreconciled postings.</summary>
    public int WorkerIntervalSeconds { get; set; } = 30;

    /// <summary>How many instructions one worker pass takes.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>An instruction still Sending this long after its call went out was cut off by a restart: read back.</summary>
    public int StaleSendingMinutes { get; set; } = 2;

    /// <summary>An unknown outcome the read-back still cannot find after this long is raised for a person.</summary>
    public int UnknownSettleMinutes { get; set; } = 15;

    /// <summary>Core banking's GL journal is waited for this long before it counts as delayed (CBS-018: pending, not reconciled).</summary>
    public int GlGraceMinutes { get; set; } = 30;

    /// <summary>A GL journal still missing after this long is missing, not delayed (CBS-012).</summary>
    public int GlMissingAfterHours { get; set; } = 24;

    public TimeSpan GlGrace => TimeSpan.FromMinutes(Math.Max(0, GlGraceMinutes));
    public TimeSpan GlMissingAfter => TimeSpan.FromHours(Math.Max(0, GlMissingAfterHours));
    public TimeSpan UnknownSettle => TimeSpan.FromMinutes(Math.Max(0, UnknownSettleMinutes));
    public TimeSpan StaleSending => TimeSpan.FromMinutes(Math.Max(0, StaleSendingMinutes));
}
