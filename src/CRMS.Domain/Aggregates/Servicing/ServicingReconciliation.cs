using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// One pass of reading every live facility back from core banking and comparing it with the CRMS's
/// record (CRMS-LR-005 SL-R09, LR-010 CS-RECON3). A scheduled run carries the bank day it is for, and
/// the database holds one per day, so two servers starting the nightly job at once run it once.
/// </summary>
public class ServicingReconciliationRun : AggregateRoot
{
    public ServicingReconciliationTrigger Trigger { get; private set; }
    /// <summary>The bank day a scheduled run is for; null on a manual run.</summary>
    public DateOnly? ScheduledFor { get; private set; }
    public string? InitiatedBy { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public ServicingReconciliationRunStatus Status { get; private set; }
    public DateTime StartedAt { get; private set; }
    public DateTime? FinishedAt { get; private set; }

    public int FacilitiesConsidered { get; private set; }
    public int FacilitiesRead { get; private set; }
    public int FacilitiesUnavailable { get; private set; }
    public int FacilitiesSkipped { get; private set; }
    public int FacilitiesClean { get; private set; }
    public int FacilitiesMismatched { get; private set; }
    public int EventsAdded { get; private set; }
    public int ReversalsAdded { get; private set; }
    public int AdjustmentsAdded { get; private set; }
    public int DebitFailuresAdded { get; private set; }
    public int ExceptionsOpened { get; private set; }
    public int ExceptionsCleared { get; private set; }
    public string? Error { get; private set; }

    private ServicingReconciliationRun() { }

    public static ServicingReconciliationRun Start(ServicingReconciliationTrigger trigger, DateOnly? scheduledFor, string? initiatedBy, DateTime startedAt)
    {
        var run = new ServicingReconciliationRun
        {
            Trigger = trigger,
            ScheduledFor = trigger == ServicingReconciliationTrigger.Scheduled ? scheduledFor : null,
            InitiatedBy = initiatedBy,
            Status = ServicingReconciliationRunStatus.Running,
            StartedAt = startedAt,
        };
        run.CorrelationId = $"recon_{run.Id:N}";
        return run;
    }

    /// <summary>Adds one facility's outcome to the run's counts.</summary>
    public void Count(ServicingFacilitySyncCounts c)
    {
        FacilitiesConsidered++;
        if (c.Skipped) FacilitiesSkipped++;
        else if (c.Unavailable) FacilitiesUnavailable++;
        else
        {
            FacilitiesRead++;
            if (c.Clean) FacilitiesClean++; else FacilitiesMismatched++;
        }
        EventsAdded += c.EventsAdded;
        ReversalsAdded += c.ReversalsAdded;
        AdjustmentsAdded += c.AdjustmentsAdded;
        DebitFailuresAdded += c.DebitFailuresAdded;
        ExceptionsOpened += c.ExceptionsOpened;
        ExceptionsCleared += c.ExceptionsCleared;
    }

    public void Finish(DateTime at)
    {
        Status = ServicingReconciliationRunStatus.Completed;
        FinishedAt = at;
    }

    public void Fail(DateTime at, string error)
    {
        Status = ServicingReconciliationRunStatus.Failed;
        FinishedAt = at;
        Error = error.Length > 2000 ? error[..2000] : error;
    }
}

/// <summary>What reading one facility back changed, for the run's totals.</summary>
public sealed record ServicingFacilitySyncCounts(
    bool Skipped = false,
    bool Unavailable = false,
    bool Clean = false,
    int EventsAdded = 0,
    int ReversalsAdded = 0,
    int AdjustmentsAdded = 0,
    int DebitFailuresAdded = 0,
    int ExceptionsOpened = 0,
    int ExceptionsCleared = 0);

/// <summary>
/// A difference between the CRMS and core banking on one facility (LR-006 L6-EXC, LR-005 SL-R09). Held
/// for a person with the figure each side holds; nothing is adjusted to make them agree. One open
/// exception per facility and type: a run that finds it again counts it and moves its last-seen time
/// on; a run that finds the two agree again marks it Cleared, and the row stays as the audit.
/// </summary>
public class ServicingReconciliationException : AggregateRoot
{
    public const string DefaultOwner = "Loan Operations";

    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public ServicingExceptionType ExceptionType { get; private set; }
    public ServicingExceptionSeverity Severity { get; private set; }
    public ServicingExceptionStatus Status { get; private set; }
    public string Expected { get; private set; } = string.Empty;
    public string Actual { get; private set; } = string.Empty;
    public string Detail { get; private set; } = string.Empty;
    /// <summary>The role expected to resolve it.</summary>
    public string Owner { get; private set; } = DefaultOwner;
    public Guid? FirstRunId { get; private set; }
    public Guid? LastRunId { get; private set; }
    public DateTime FirstSeenAt { get; private set; }
    public DateTime LastSeenAt { get; private set; }
    public int Occurrences { get; private set; }
    public DateTime? ClearedAt { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public string? ResolvedBy { get; private set; }
    public string? ResolutionNote { get; private set; }

    private ServicingReconciliationException() { }

    public static ServicingReconciliationException Open(Guid facilityId, string facilityReference, ServicingExceptionType type,
        ServicingExceptionSeverity severity, string expected, string actual, string detail, Guid? runId, DateTime at, string? owner = null) => new()
    {
        FacilityId = facilityId,
        FacilityReference = facilityReference,
        ExceptionType = type,
        Severity = severity,
        Status = ServicingExceptionStatus.Open,
        Expected = Cut(expected, 500),
        Actual = Cut(actual, 500),
        Detail = Cut(detail, 2000),
        Owner = string.IsNullOrWhiteSpace(owner) ? DefaultOwner : owner,
        FirstRunId = runId,
        LastRunId = runId,
        FirstSeenAt = at,
        LastSeenAt = at,
        Occurrences = 1,
    };

    /// <summary>Found again: the latest figures each side holds, and when.</summary>
    public void SeenAgain(string expected, string actual, string detail, ServicingExceptionSeverity severity, Guid? runId, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open) return;
        Expected = Cut(expected, 500);
        Actual = Cut(actual, 500);
        Detail = Cut(detail, 2000);
        if (severity > Severity) Severity = severity;
        LastRunId = runId;
        LastSeenAt = at;
        Occurrences++;
    }

    /// <summary>A later read found the two records agree again.</summary>
    public void Clear(Guid? runId, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open) return;
        Status = ServicingExceptionStatus.Cleared;
        LastRunId = runId;
        ClearedAt = at;
    }

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}
