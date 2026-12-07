using CRMS.Domain.Common;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// One pass of reading every live facility back from core banking and comparing it with the CRMS's
/// record (CRMS-LR-005 SL-R09, LR-010 CS-RECON3). A scheduled run carries the bank day it is for, and
/// the database holds one per day, so two servers starting the nightly job at once run it once.
/// </summary>
public class ServicingReconciliationRun : AggregateRoot
{
    /// <summary>A run still marked Running after this long is taken to have died with its server (a
    /// restart mid-run), so it no longer stops a manual run from starting.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(3);

    /// <summary>Whether a run counts as still going: marked Running and started within
    /// <see cref="StaleAfter"/>. The same rule the server applies before starting a manual run, so a
    /// page does not wait on a run that died with its server.</summary>
    public static bool CountsAsRunning(ServicingReconciliationRunStatus status, DateTime startedAt, DateTime now) =>
        status == ServicingReconciliationRunStatus.Running && startedAt >= now - StaleAfter;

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
/// exception per facility and type, or per facility, type and subject for a type about single items
/// (a debit that never reached the loan: <see cref="SubjectKey"/>): a run that finds it again counts it and moves its last-seen time
/// on; a run that finds the two agree again marks it Cleared, and the row stays as the audit.
/// <para>
/// No exception stays open for ever: a person can close it by hand in two steps. One person records
/// what was found and done (<see cref="RequestResolve"/>), and a different person confirms it
/// (<see cref="ConfirmResolve"/>) or turns it down (<see cref="RejectResolve"/>). Resolving changes
/// only this row: it never writes a balance and never posts anything to core banking. Every step adds
/// a <see cref="ServicingExceptionResolutionStep"/> row that is never changed afterwards.
/// </para>
/// </summary>
public class ServicingReconciliationException : AggregateRoot
{
    public const string DefaultOwner = "Loan Operations";

    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public ServicingExceptionType ExceptionType { get; private set; }
    /// <summary>
    /// The one thing this exception is about, for a type that holds one exception per thing rather than
    /// one per facility: for a debit without a loan posting, the debit's standing-instruction history
    /// key. Null for the facility-wide types, and on rows raised before it was kept.
    /// </summary>
    public string? SubjectKey { get; private set; }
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

    // The resolution waiting for a second person. The note stays once confirmed, as the reason it was closed.
    public Guid? ResolutionRequestedByUserId { get; private set; }
    public string? ResolutionRequestedBy { get; private set; }
    public DateTime? ResolutionRequestedAt { get; private set; }
    public string? ResolutionNote { get; private set; }

    public DateTime? ResolvedAt { get; private set; }
    public Guid? ResolvedByUserId { get; private set; }
    public string? ResolvedBy { get; private set; }

    /// <summary>Goes up on every change and is the row's concurrency token, so two people deciding the
    /// same proposal at once, or a decision racing the nightly read, cannot both land.</summary>
    public int Revision { get; private set; }

    private readonly List<ServicingExceptionResolutionStep> _resolutionSteps = [];
    public IReadOnlyCollection<ServicingExceptionResolutionStep> ResolutionSteps => _resolutionSteps.AsReadOnly();

    public bool HasPendingResolution => Status == ServicingExceptionStatus.Open && ResolutionRequestedByUserId is not null;

    private ServicingReconciliationException() { }

    public static ServicingReconciliationException Open(Guid facilityId, string facilityReference, ServicingExceptionType type,
        ServicingExceptionSeverity severity, string expected, string actual, string detail, Guid? runId, DateTime at, string? owner = null,
        string? subjectKey = null) => new()
    {
        FacilityId = facilityId,
        FacilityReference = facilityReference,
        ExceptionType = type,
        SubjectKey = string.IsNullOrWhiteSpace(subjectKey) ? null : Cut(subjectKey, 120),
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
        Revision = 1,
    };

    /// <summary>Found again: the latest figures each side holds, and when. A resolution proposed for
    /// other figures no longer describes the difference, so it is set aside for a fresh look.</summary>
    public void SeenAgain(string expected, string actual, string detail, ServicingExceptionSeverity severity, Guid? runId, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open) return;
        var newExpected = Cut(expected, 500);
        var newActual = Cut(actual, 500);
        if (HasPendingResolution && (newExpected != Expected || newActual != Actual))
        {
            AddStep(ServicingExceptionResolutionAction.Superseded, null, "Reconciliation",
                $"The figures changed after the resolution was proposed (was {Expected} / {Actual}). Propose it again if it still holds.", at);
            ClearPendingResolution();
        }
        Expected = newExpected;
        Actual = newActual;
        Detail = Cut(detail, 2000);
        if (severity > Severity) Severity = severity;
        LastRunId = runId;
        LastSeenAt = at;
        Occurrences++;
        Revision++;
    }

    /// <summary>Names the one thing an exception raised before subject keys were kept is about, once a
    /// read has matched it to that thing. A key already held is never changed.</summary>
    public void AdoptSubjectKey(string subjectKey)
    {
        if (SubjectKey is not null || string.IsNullOrWhiteSpace(subjectKey)) return;
        SubjectKey = Cut(subjectKey, 120);
        Revision++;
    }

    /// <summary>A later read found the two records agree again.</summary>
    public void Clear(Guid? runId, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open) return;
        if (HasPendingResolution)
        {
            AddStep(ServicingExceptionResolutionAction.Cleared, null, "Reconciliation",
                "A later read found the two records agree; the proposed resolution was not needed.", at);
            ClearPendingResolution();
        }
        Status = ServicingExceptionStatus.Cleared;
        LastRunId = runId;
        ClearedAt = at;
        Revision++;
    }

    /// <summary>
    /// The first person: records what was found and done about the difference. The exception stays open,
    /// and counts as open, until a different person confirms it.
    /// </summary>
    public Result RequestResolve(Guid userId, string userName, IEnumerable<string> roles, string note, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open)
            return Result.Failure("This difference is no longer open.");
        if (HasPendingResolution)
            return Result.Failure("A resolution is already waiting for a second person. Confirm or reject it first.");
        if (userId == Guid.Empty)
            return Result.Failure("Sign in again to resolve a difference.");
        if (!ServicingExceptionRoles.CanResolve(roles))
            return Result.Failure(ServicingExceptionRoles.NotAllowedMessage);
        if (string.IsNullOrWhiteSpace(note))
            return Result.Failure("Say what was found and what was done; the note is kept with the difference.");

        ResolutionRequestedByUserId = userId;
        ResolutionRequestedBy = Cut(userName, 200);
        ResolutionRequestedAt = at;
        ResolutionNote = Cut(note.Trim(), 2000);
        Revision++;
        AddStep(ServicingExceptionResolutionAction.Requested, userId, userName, ResolutionNote, at);
        return Result.Success();
    }

    /// <summary>
    /// The second person: confirms the proposed resolution and the exception is Resolved. It must be
    /// someone other than the person who proposed it, whatever roles either holds.
    /// </summary>
    public Result ConfirmResolve(Guid userId, string userName, IEnumerable<string> roles, string? note, DateTime at)
    {
        var refused = CheckDecider(userId, roles, "confirm");
        if (refused is not null)
            return Result.Failure(refused);

        Status = ServicingExceptionStatus.Resolved;
        ResolvedAt = at;
        ResolvedByUserId = userId;
        ResolvedBy = Cut(userName, 200);
        Revision++;
        AddStep(ServicingExceptionResolutionAction.Confirmed, userId, userName,
            string.IsNullOrWhiteSpace(note) ? ResolutionNote : $"{ResolutionNote} | Confirmed: {note.Trim()}", at);
        return Result.Success();
    }

    /// <summary>The second person turns the proposal down; the exception stays open with no proposal.</summary>
    public Result RejectResolve(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime at)
    {
        var refused = CheckDecider(userId, roles, "reject");
        if (refused is not null)
            return Result.Failure(refused);
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the resolution.");

        Revision++;
        AddStep(ServicingExceptionResolutionAction.Rejected, userId, userName, reason.Trim(), at);
        ClearPendingResolution();
        return Result.Success();
    }

    /// <summary>Whether a resolved exception already covers this finding: the same figures on both sides.
    /// A read finding exactly what a person resolved does not open it again; different figures do.</summary>
    public bool ResolvedFor(string expected, string actual) =>
        Status == ServicingExceptionStatus.Resolved && Expected == Cut(expected, 500) && Actual == Cut(actual, 500);

    private string? CheckDecider(Guid userId, IEnumerable<string> roles, string verb)
    {
        if (Status != ServicingExceptionStatus.Open)
            return "This difference is no longer open.";
        if (!HasPendingResolution)
            return "There is no resolution waiting for a decision on this difference.";
        if (userId == Guid.Empty)
            return $"Sign in again to {verb} a resolution.";
        // Checked on the user id alone: no role, administrator included, lets one person do both steps.
        if (userId == ResolutionRequestedByUserId)
            return $"The person who proposed the resolution cannot {verb} it. A second person must.";
        if (!ServicingExceptionRoles.CanResolve(roles))
            return ServicingExceptionRoles.NotAllowedMessage;
        return null;
    }

    private void ClearPendingResolution()
    {
        ResolutionRequestedByUserId = null;
        ResolutionRequestedBy = null;
        ResolutionRequestedAt = null;
        ResolutionNote = null;
    }

    private void AddStep(ServicingExceptionResolutionAction action, Guid? userId, string actorName, string? note, DateTime at) =>
        _resolutionSteps.Add(ServicingExceptionResolutionStep.Record(this, action, userId, actorName, note, at));

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>
/// One step in closing an exception by hand, with the figures as they stood. Written once and never
/// changed (CRMS-LR-006 L6-EXC audit).
/// </summary>
public class ServicingExceptionResolutionStep : Entity
{
    public Guid ExceptionId { get; private set; }
    public ServicingExceptionResolutionAction Action { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    public string? Note { get; private set; }
    public string Expected { get; private set; } = string.Empty;
    public string Actual { get; private set; } = string.Empty;
    /// <summary>Who proposed the resolution this step is about.</summary>
    public Guid? RequestedByUserId { get; private set; }
    public DateTime OccurredAt { get; private set; }

    private ServicingExceptionResolutionStep() { }

    internal static ServicingExceptionResolutionStep Record(ServicingReconciliationException x, ServicingExceptionResolutionAction action,
        Guid? actorUserId, string actorName, string? note, DateTime at)
    {
        var step = new ServicingExceptionResolutionStep
        {
            ExceptionId = x.Id,
            Action = action,
            ActorUserId = actorUserId,
            ActorName = actorName.Length > 200 ? actorName[..200] : actorName,
            Note = note is { Length: > 2000 } ? note[..2000] : note,
            Expected = x.Expected,
            Actual = x.Actual,
            RequestedByUserId = x.ResolutionRequestedByUserId,
            OccurredAt = at,
        };
        step.SetAuditInfo(step.ActorName, isNew: true);
        return step;
    }
}

/// <summary>
/// Who may propose, confirm or reject the resolution of a reconciliation exception: the bank's risk and
/// finance authorities. System administrators run the job but do not close its findings.
/// </summary>
public static class ServicingExceptionRoles
{
    public static readonly string[] Resolvers = [Roles.RiskManager, Roles.GMFinance];

    public const string NotAllowedMessage = "Only a risk manager or GM Finance can resolve a reconciliation difference.";

    public static bool CanResolve(IEnumerable<string> roles) =>
        roles.Any(r => Resolvers.Contains(r, StringComparer.Ordinal));
}
