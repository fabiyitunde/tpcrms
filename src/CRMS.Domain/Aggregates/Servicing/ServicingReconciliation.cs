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

    // ── The one exception register (CRMS-LR-014 §12, §13). Null on rows raised before LR-014; they read as Open, with
    // their reference worked out from the id, and their category from the type. ─────────────────────────────────────

    /// <summary>The register's unique reference (EXC-yyyyMMdd-xxxxxxxx). Null on rows raised before it was kept:
    /// <see cref="DisplayReference"/> works one out from the id.</summary>
    public string? Reference { get; private set; }
    /// <summary>The issue's category when a person raised it with one; otherwise worked out from the type.</summary>
    public Corrections.FinancialExceptionCategory? CategoryOverride { get; private set; }
    public Corrections.FinancialExceptionStage Stage { get; private set; }
    public Guid? AssignedToUserId { get; private set; }
    public string? AssignedToName { get; private set; }
    public DateTime? AssignedAt { get; private set; }
    /// <summary>The money at stake, when known: what a correction would move, or what the two sides differ by.</summary>
    public decimal? FinancialExposure { get; private set; }
    /// <summary>The transaction it is about (a posting reference, a core banking transaction, a bank line).</summary>
    public string? SourceTransactionId { get; private set; }
    /// <summary>An earlier exception this one repeats (REV-021): linked, never merged, so both histories stay.</summary>
    public Guid? LinkedExceptionId { get; private set; }
    /// <summary>What was done about it, in words (the resolution action).</summary>
    public string? ResolutionAction { get; private set; }
    /// <summary>The approval that authorised the correction which settles it.</summary>
    public string? ApprovalReference { get; private set; }
    public Guid? CorrectionRequestId { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public Guid? ClosedByUserId { get; private set; }
    public string? ClosedBy { get; private set; }
    /// <summary>The evidence the closure rests on (closure evidence).</summary>
    public Guid? ClosureEvidenceId { get; private set; }
    public string? ClosureNote { get; private set; }
    public int ReopenCount { get; private set; }

    private readonly List<ServicingExceptionResolutionStep> _resolutionSteps = [];
    public IReadOnlyCollection<ServicingExceptionResolutionStep> ResolutionSteps => _resolutionSteps.AsReadOnly();
    private readonly List<FinancialExceptionEvidence> _evidence = [];
    public IReadOnlyCollection<FinancialExceptionEvidence> Evidence => _evidence.AsReadOnly();

    public bool HasPendingResolution => Status == ServicingExceptionStatus.Open && ResolutionRequestedByUserId is not null;

    public string DisplayReference => Reference ?? $"EXC-{FirstSeenAt:yyyyMMdd}-{Id.ToString("N")[..8].ToUpperInvariant()}";

    public Corrections.FinancialExceptionCategory Category => CategoryOverride ?? FinancialExceptionCategories.Of(ExceptionType);

    /// <summary>Material: money is at stake, or it is of high severity. Closing one needs evidence a second person saw.</summary>
    public bool IsMaterial => FinancialExposure is > 0 || Severity == ServicingExceptionSeverity.High;

    private ServicingReconciliationException() { }

    public static ServicingReconciliationException Open(Guid facilityId, string facilityReference, ServicingExceptionType type,
        ServicingExceptionSeverity severity, string expected, string actual, string detail, Guid? runId, DateTime at, string? owner = null,
        string? subjectKey = null)
    {
        var x = new ServicingReconciliationException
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
            Stage = Corrections.FinancialExceptionStage.Open,
        };
        x.Reference = $"EXC-{at:yyyyMMdd}-{x.Id.ToString("N")[..8].ToUpperInvariant()}";
        return x;
    }

    /// <summary>The register's own fields on a new exception: its category, the money at stake, the transaction it is about,
    /// and an earlier exception it repeats (linked, never merged: REV-021).</summary>
    public void Describe(Corrections.FinancialExceptionCategory? category, decimal? exposure, string? sourceTransactionId, Guid? linkedTo = null)
    {
        if (category is not null) CategoryOverride = category;
        if (exposure is not null) FinancialExposure = exposure;
        if (!string.IsNullOrWhiteSpace(sourceTransactionId)) SourceTransactionId = Cut(sourceTransactionId.Trim(), 120);
        if (linkedTo is { } l && l != Id && LinkedExceptionId is null)
        {
            LinkedExceptionId = l;
            AddStep(ServicingExceptionResolutionAction.LinkedDuplicate, null, "Exception register",
                $"Repeats exception {l}; linked, both histories kept.", LastSeenAt);
        }
        Revision++;
    }

    // ── The lifecycle (CRMS-LR-014 §13) ──────────────────────────────────────────────────────────

    /// <summary>Gives the exception an owner. Anyone who may assign can; the assignee must be named.</summary>
    public Result Assign(Guid assigneeUserId, string assigneeName, Guid byUserId, string byName, IEnumerable<string> roles, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open) return Result.Failure("Only an open exception is assigned.");
        if (byUserId == Guid.Empty || assigneeUserId == Guid.Empty) return Result.Failure("Sign in again, and name who it is assigned to.");
        if (!FinancialExceptionRoles.CanAssign(roles)) return Result.Failure(FinancialExceptionRoles.AssignRefused);
        AssignedToUserId = assigneeUserId;
        AssignedToName = Cut(assigneeName, 200);
        AssignedAt = at;
        Stage = Corrections.FinancialExceptionStage.Assigned;
        Revision++;
        AddStep(ServicingExceptionResolutionAction.Assigned, byUserId, byName, $"Assigned to {assigneeName}.", at);
        return Result.Success();
    }

    /// <summary>The owner starts looking into it.</summary>
    public Result StartInvestigation(Guid userId, string userName, string? note, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open) return Result.Failure("Only an open exception is investigated.");
        if (AssignedToUserId is null) return Result.Failure("Assign the exception to someone first.");
        if (userId != AssignedToUserId) return Result.Failure($"The exception is assigned to {AssignedToName}; only they start the investigation.");
        Stage = Corrections.FinancialExceptionStage.UnderInvestigation;
        Revision++;
        AddStep(ServicingExceptionResolutionAction.InvestigationStarted, userId, userName, note, at);
        return Result.Success();
    }

    /// <summary>Waiting on someone outside the CRMS (the bank, core banking's team, the portal).</summary>
    public Result AwaitExternalConfirmation(Guid userId, string userName, string note, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open) return Result.Failure("Only an open exception waits on others.");
        if (AssignedToUserId is null) return Result.Failure("Assign the exception to someone first.");
        if (userId != AssignedToUserId) return Result.Failure($"The exception is assigned to {AssignedToName}.");
        if (string.IsNullOrWhiteSpace(note)) return Result.Failure("Say who the confirmation is awaited from.");
        Stage = Corrections.FinancialExceptionStage.AwaitingExternalConfirmation;
        Revision++;
        AddStep(ServicingExceptionResolutionAction.AwaitingExternal, userId, userName, note.Trim(), at);
        return Result.Success();
    }

    /// <summary>A file kept with the exception, fingerprinted on upload. Never removed; a later file only adds to it.</summary>
    public Result<FinancialExceptionEvidence> AddEvidence(string evidenceType, string fileName, string contentType, long sizeBytes, string storagePath,
        string contentHash, string? note, Guid userId, string userName, IEnumerable<string> roles, DateTime at)
    {
        if (userId == Guid.Empty) return Result.Failure<FinancialExceptionEvidence>("Sign in again to add evidence.");
        if (!FinancialExceptionRoles.CanAddEvidence(roles) && userId != AssignedToUserId)
            return Result.Failure<FinancialExceptionEvidence>(FinancialExceptionRoles.EvidenceRefused);
        if (Stage == Corrections.FinancialExceptionStage.Closed)
            return Result.Failure<FinancialExceptionEvidence>("The exception is closed; reopen it to add more.");
        if (string.IsNullOrWhiteSpace(contentHash) || contentHash.Length != 64)
            return Result.Failure<FinancialExceptionEvidence>("The file's fingerprint is missing.");
        if (_evidence.Any(e => e.ContentHash == contentHash))
            return Result.Failure<FinancialExceptionEvidence>("That file is already kept with this exception.");
        var e = FinancialExceptionEvidence.Record(Id, evidenceType, fileName, contentType, sizeBytes, storagePath, contentHash, note, userId, userName, at);
        _evidence.Add(e);
        Revision++;
        AddStep(ServicingExceptionResolutionAction.EvidenceAdded, userId, userName, $"{evidenceType}: {fileName} (sha256 {contentHash[..12]}...).", at);
        return Result.Success(e);
    }

    /// <summary>A correction (reversal, cancellation, adjustment) was asked for to settle it: its approval is what it waits on.</summary>
    public void LinkCorrection(Guid correctionId, string correctionReference, string? approvalReference, string actor, DateTime at)
    {
        if (CorrectionRequestId == correctionId) return;
        CorrectionRequestId = correctionId;
        ApprovalReference = approvalReference;
        if (Status == ServicingExceptionStatus.Open)
            Stage = Corrections.FinancialExceptionStage.PendingCorrectionApproval;
        Revision++;
        AddStep(ServicingExceptionResolutionAction.CorrectionLinked, null, actor,
            $"Correction {correctionReference} raised to settle it" + (approvalReference is null ? "." : $"; approval {approvalReference}."), at);
    }

    /// <summary>The linked correction moved on: approved and sent (in progress), or confirmed by core banking (reconciliation pending).</summary>
    public void CorrectionMoved(bool confirmedByCoreBanking, string correctionReference, string actor, DateTime at)
    {
        if (Status != ServicingExceptionStatus.Open) return;
        var stage = confirmedByCoreBanking ? Corrections.FinancialExceptionStage.ReconciliationPending : Corrections.FinancialExceptionStage.CorrectionInProgress;
        if (Stage == stage) return;
        Stage = stage;
        Revision++;
        AddStep(confirmedByCoreBanking ? ServicingExceptionResolutionAction.CorrectionConfirmed : ServicingExceptionResolutionAction.CorrectionStarted,
            null, actor, confirmedByCoreBanking
                ? $"Core banking confirmed correction {correctionReference}; its GL and the CRMS's record are being checked."
                : $"Correction {correctionReference} approved and with core banking.", at);
    }

    /// <summary>
    /// Closes a resolved exception (§13 Closed). Needs the confirmed resolution (or a read-back that cleared it), evidence kept
    /// with it, and the right to close. A material exception is never closed by the person who proposed its resolution.
    /// </summary>
    public Result Close(Guid userId, string userName, IEnumerable<string> roles, Guid evidenceId, string note, DateTime at)
    {
        if (Stage == Corrections.FinancialExceptionStage.Closed) return Result.Failure("The exception is already closed.");
        if (Status == ServicingExceptionStatus.Open)
            return Result.Failure("An open exception is closed only once its resolution is confirmed by a second person, or a read clears it.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again to close an exception.");
        if (!FinancialExceptionRoles.CanClose(roles)) return Result.Failure(FinancialExceptionRoles.CloseRefused);
        if (string.IsNullOrWhiteSpace(note)) return Result.Failure("Say what the closure rests on.");
        if (_evidence.All(e => e.Id != evidenceId))
            return Result.Failure("Closing needs evidence kept with this exception; add the file that shows it was put right, and name it.");
        if (IsMaterial && Status == ServicingExceptionStatus.Resolved && ResolvedByUserId is not null
            && _resolutionSteps.LastOrDefault(s => s.Action == ServicingExceptionResolutionAction.Requested)?.ActorUserId == userId)
            return Result.Failure("The person who proposed the resolution cannot close it as well. A second person must.");
        ClosedAt = at;
        ClosedByUserId = userId;
        ClosedBy = Cut(userName, 200);
        ClosureEvidenceId = evidenceId;
        ClosureNote = Cut(note.Trim(), 2000);
        Stage = Corrections.FinancialExceptionStage.Closed;
        Revision++;
        AddStep(ServicingExceptionResolutionAction.Closed, userId, userName, ClosureNote, at);
        return Result.Success();
    }

    /// <summary>Opens a resolved, cleared or closed exception again (§13 Reopened): its history stays, and it is open once more.</summary>
    public Result Reopen(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime at)
    {
        if (Status == ServicingExceptionStatus.Open) return Result.Failure("The exception is still open.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again to reopen an exception.");
        if (!FinancialExceptionRoles.CanClose(roles)) return Result.Failure(FinancialExceptionRoles.CloseRefused);
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Say why it is reopened.");
        Status = ServicingExceptionStatus.Open;
        Stage = Corrections.FinancialExceptionStage.Reopened;
        ReopenCount++;
        ClearedAt = null;
        ClosedAt = null;
        ResolvedAt = null;
        ResolvedByUserId = null;
        ResolvedBy = null;
        ClearPendingResolution();
        Revision++;
        AddStep(ServicingExceptionResolutionAction.Reopened, userId, userName, reason.Trim(), at);
        return Result.Success();
    }

    /// <summary>Records what was done, for the register (the resolution action), without changing the status.</summary>
    public void RecordResolutionAction(string action)
    {
        ResolutionAction = Cut(action, 500);
        Revision++;
    }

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
        // The lifecycle follows (CRMS-LR-014 §13): a difference a read cleared is resolved, ready to be closed on evidence.
        Stage = Corrections.FinancialExceptionStage.Resolved;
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
        // CRMS-LR-014 §13: an exception with money at stake is never resolved on a note alone.
        if (FinancialExposure is > 0 && _evidence.Count == 0)
            return Result.Failure("Money is at stake on this exception: keep the evidence of what was done with it before confirming the resolution.");

        Status = ServicingExceptionStatus.Resolved;
        Stage = Corrections.FinancialExceptionStage.Resolved;
        ResolutionAction ??= ResolutionNote;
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
/// A file kept with an exception (CRMS-LR-014 §14 FinancialExceptionEvidence): what it is, where it is stored, the SHA-256
/// of its bytes as received, and who added it when. Written once; never changed or removed, so a closure can always be
/// traced to the evidence it rests on.
/// </summary>
public class FinancialExceptionEvidence
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid ExceptionId { get; private set; }
    public string EvidenceType { get; private set; } = string.Empty;
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    /// <summary>Where the bytes are stored (the document reference).</summary>
    public string StoragePath { get; private set; } = string.Empty;
    public string ContentHash { get; private set; } = string.Empty;
    public string? Note { get; private set; }
    public Guid UploadedByUserId { get; private set; }
    public string UploadedBy { get; private set; } = string.Empty;
    public DateTime UploadedAt { get; private set; }

    private FinancialExceptionEvidence() { }

    internal static FinancialExceptionEvidence Record(Guid exceptionId, string evidenceType, string fileName, string contentType, long sizeBytes,
        string storagePath, string contentHash, string? note, Guid userId, string userName, DateTime at) => new()
    {
        ExceptionId = exceptionId,
        EvidenceType = Cut(string.IsNullOrWhiteSpace(evidenceType) ? "Supporting document" : evidenceType.Trim(), 100),
        FileName = Cut(Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "evidence" : fileName), 260),
        ContentType = Cut(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType, 100),
        SizeBytes = sizeBytes,
        StoragePath = Cut(storagePath, 500),
        ContentHash = contentHash.ToLowerInvariant(),
        Note = string.IsNullOrWhiteSpace(note) ? null : Cut(note.Trim(), 1000),
        UploadedByUserId = userId,
        UploadedBy = Cut(userName, 200),
        UploadedAt = at,
    };

    public static string HashOf(byte[] content) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>
/// Who may do what in the exception register (CRMS-LR-014 §17). Read from the database at the moment of the action. A
/// system administrator role gives nothing: no Super Administrator bypass.
/// </summary>
public static class FinancialExceptionRoles
{
    public static readonly string[] View =
    [
        Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.InternalControlMaker, Roles.InternalControlChecker,
        Roles.GMFinance, Roles.RiskManager, Roles.Auditor, Roles.DisbursementOfficer,
    ];
    public static readonly string[] Assign = [Roles.FinancialControlChecker, Roles.InternalControlChecker, Roles.GMFinance, Roles.RiskManager];
    /// <summary>Add evidence: the money and control roles; the assignee can always add to their own exception.</summary>
    public static readonly string[] Evidence =
    [
        Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.InternalControlMaker, Roles.InternalControlChecker,
        Roles.GMFinance, Roles.RiskManager,
    ];
    /// <summary>Close and reopen: the same authorities that confirm a resolution.</summary>
    public static readonly string[] Close = [Roles.RiskManager, Roles.GMFinance, Roles.FinancialControlChecker];

    public const string AssignRefused = "Only a Financial or Internal Control checker, GM Finance or a risk manager can assign an exception.";
    public const string EvidenceRefused = "Only the control and finance roles, or the person it is assigned to, can add evidence.";
    public const string CloseRefused = "Only a risk manager, GM Finance or a Financial Control checker can close or reopen an exception.";

    public static bool CanView(IEnumerable<string> roles) => Has(roles, View);
    public static bool CanAssign(IEnumerable<string> roles) => Has(roles, Assign);
    public static bool CanAddEvidence(IEnumerable<string> roles) => Has(roles, Evidence);
    public static bool CanClose(IEnumerable<string> roles) => Has(roles, Close);

    private static bool Has(IEnumerable<string> roles, string[] allowed) => roles.Any(r => allowed.Contains(r, StringComparer.Ordinal));
}

/// <summary>The issue's category (§12) of each exception type the register holds.</summary>
public static class FinancialExceptionCategories
{
    public static Corrections.FinancialExceptionCategory Of(ServicingExceptionType type) => type switch
    {
        ServicingExceptionType.PostingOutcomeUnknown or ServicingExceptionType.GmpUnknownPostingOutcome
            => Corrections.FinancialExceptionCategory.PostingUnknown,
        ServicingExceptionType.PostingDuplicateCbs or ServicingExceptionType.PostingDuplicateGlJournal or ServicingExceptionType.CashDuplicateSuspected
            or ServicingExceptionType.CorrectionDuplicateSuspected or ServicingExceptionType.GmpDuplicateBatchReference
            or ServicingExceptionType.ReceiptDuplicate
            => Corrections.FinancialExceptionCategory.DuplicateSuspected,
        ServicingExceptionType.PostingMissingFromCoreBanking or ServicingExceptionType.TransactionMissingFromCoreBanking
            or ServicingExceptionType.DebitWithoutLoanPosting or ServicingExceptionType.CashBankCreditNotPosted
            => Corrections.FinancialExceptionCategory.MissingCBSPosting,
        ServicingExceptionType.PostingGlEntryMissing or ServicingExceptionType.PostingGlDelayed or ServicingExceptionType.PostingUnbalancedJournal
            or ServicingExceptionType.PostingInvalidAccountMapping
            => Corrections.FinancialExceptionCategory.MissingGLJournal,
        ServicingExceptionType.PostingAmountMismatch or ServicingExceptionType.CashAmountMismatch or ServicingExceptionType.BookedPrincipalMismatch
            or ServicingExceptionType.DrawnPrincipalMismatch or ServicingExceptionType.PrincipalRepaidMismatch or ServicingExceptionType.FeesRepaidMismatch
            or ServicingExceptionType.PenaltiesRepaidMismatch or ServicingExceptionType.OutstandingPrincipalMismatch
            or ServicingExceptionType.FacilityAmountMismatch or ServicingExceptionType.GmpPaymentOffsetMismatch
            => Corrections.FinancialExceptionCategory.AmountMismatch,
        ServicingExceptionType.PostingCurrencyMismatch => Corrections.FinancialExceptionCategory.CurrencyMismatch,
        ServicingExceptionType.PostingWrongFacility or ServicingExceptionType.CashFacilityMismatch or ServicingExceptionType.LoanReferenceMismatch
            or ServicingExceptionType.GmpWrongFacility or ServicingExceptionType.CommodityWrongFacility or ServicingExceptionType.FacilityMissing
            => Corrections.FinancialExceptionCategory.FacilityMismatch,
        ServicingExceptionType.PostingWrongBorrower or ServicingExceptionType.FacilityBorrowerMismatch or ServicingExceptionType.GmpWrongBorrower
            or ServicingExceptionType.GmpWrongFac or ServicingExceptionType.ReceiptWrongOwner
            or ServicingExceptionType.BorrowerIdentityConflict or ServicingExceptionType.BorrowerTypeDiffers
            => Corrections.FinancialExceptionCategory.BorrowerMismatch,
        ServicingExceptionType.PostingReversalMismatch or ServicingExceptionType.CashReversalMismatch or ServicingExceptionType.ReversalWithdrawn
            or ServicingExceptionType.GmpReversalPending
            => Corrections.FinancialExceptionCategory.ReversalMismatch,
        ServicingExceptionType.MixedReservationMismatch or ServicingExceptionType.MixedReservationOverCap or ServicingExceptionType.MixedReservationStale
            or ServicingExceptionType.PostingStaleMirror or ServicingExceptionType.CashRecordMissing
            => Corrections.FinancialExceptionCategory.AllocationMismatch,
        ServicingExceptionType.CashPostingWithoutBankCredit => Corrections.FinancialExceptionCategory.BankReconciliationMismatch,
        ServicingExceptionType.InterestRepaidMismatch => Corrections.FinancialExceptionCategory.InterestCalculationMismatch,
        ServicingExceptionType.LoanOverpaid => Corrections.FinancialExceptionCategory.SuspenseMismatch,
        _ when ServicingExceptionScopes.QuantityScoped(type) || type.ToString().StartsWith("Receipt", StringComparison.Ordinal)
               || type.ToString().StartsWith("Commodity", StringComparison.Ordinal)
            => Corrections.FinancialExceptionCategory.GrainSettlementConflict,
        // CRMS-LR-019 A19-EXC: the programme adapters' exceptions.
        ServicingExceptionType.ProgrammeDuplicateMapping => Corrections.FinancialExceptionCategory.DuplicateSuspected,
        ServicingExceptionType.ProgrammeWrongBorrowerType or ServicingExceptionType.ProgrammeParticipantMissing
            => Corrections.FinancialExceptionCategory.BorrowerMismatch,
        ServicingExceptionType.ProgrammeFacilityMismatch or ServicingExceptionType.ProgrammeWrongProgramme
            => Corrections.FinancialExceptionCategory.FacilityMismatch,
        ServicingExceptionType.ProgrammeCbsMismatch => Corrections.FinancialExceptionCategory.AmountMismatch,
        _ => Corrections.FinancialExceptionCategory.Other,
    };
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
