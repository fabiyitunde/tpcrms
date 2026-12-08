using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Portfolio;

/// <summary>
/// A recovery case on one facility in arrears (CRMS-LR-017 §13 RecoveryCase, Module G). It tracks who is working the borrower,
/// what they did and what comes next; it moves no money and changes no balance. A facility has at most one open case, which the
/// database holds with a unique index on <see cref="OpenFacilityKey"/> (the facility id while open, null once closed).
/// </summary>
public class RecoveryCase : AggregateRoot
{
    public string CaseReference { get; private set; } = string.Empty;
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string? BorrowerId { get; private set; }
    public string BorrowerName { get; private set; } = string.Empty;
    public RecoveryCaseStatus CaseStatus { get; private set; }
    public RecoveryPriority RecoveryPriority { get; private set; }
    public Guid? AssignedOfficerUserId { get; private set; }
    public string? AssignedOfficer { get; private set; }
    public DateTime OpenedAt { get; private set; }
    public Guid OpenedByUserId { get; private set; }
    public string OpenedBy { get; private set; } = string.Empty;
    public DateTime LastActionAt { get; private set; }
    public DateOnly? NextActionDate { get; private set; }
    public string? NextAction { get; private set; }
    /// <summary>Days past due when the case was opened, from the snapshot it was opened from.</summary>
    public int? DaysPastDueAtOpening { get; private set; }
    public string? EscalationReason { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public string? ClosureReference { get; private set; }
    public Guid? OpenFacilityKey { get; private set; }
    public int Version { get; private set; }

    private readonly List<RecoveryCaseAction> _actions = [];
    /// <summary>Every step on the case, never edited or removed.</summary>
    public IReadOnlyList<RecoveryCaseAction> Actions => _actions.AsReadOnly();

    private RecoveryCase() { }

    public bool IsOpen => CaseStatus != RecoveryCaseStatus.Closed;

    public static Result<RecoveryCase> Open(Guid facilityId, string facilityReference, string programme, string? borrowerId, string borrowerName,
        RecoveryPriority priority, int? dpd, DateOnly? nextActionDate, string? nextAction, Guid userId, string userName, DateTime now)
    {
        if (facilityId == Guid.Empty) return Result.Failure<RecoveryCase>("Choose a facility.");
        var c = new RecoveryCase
        {
            CaseReference = $"RC-{now:yyyyMMdd}-{facilityReference}",
            FacilityId = facilityId,
            FacilityReference = facilityReference,
            Programme = programme,
            BorrowerId = borrowerId,
            BorrowerName = borrowerName,
            CaseStatus = RecoveryCaseStatus.Open,
            RecoveryPriority = priority,
            OpenedAt = now,
            OpenedByUserId = userId,
            OpenedBy = userName,
            LastActionAt = now,
            NextActionDate = nextActionDate,
            NextAction = Cap(nextAction, 500),
            DaysPastDueAtOpening = dpd,
            OpenFacilityKey = facilityId,
        };
        c.CaseReference = c.CaseReference.Length > 80 ? c.CaseReference[..80] : c.CaseReference;
        c.Append(RecoveryCaseActionType.Opened, $"Opened at priority {priority}.", nextActionDate, userId, userName, now);
        return Result.Success(c);
    }

    public Result Assign(Guid officerId, string officerName, Guid userId, string userName, DateTime now)
    {
        if (!IsOpen) return Result.Failure("This case is closed.");
        if (officerId == Guid.Empty) return Result.Failure("Choose an officer.");
        AssignedOfficerUserId = officerId;
        AssignedOfficer = Cap(officerName, 200);
        if (CaseStatus == RecoveryCaseStatus.Open) CaseStatus = RecoveryCaseStatus.InProgress;
        Append(RecoveryCaseActionType.Assigned, $"Assigned to {officerName}.", NextActionDate, userId, userName, now);
        return Result.Success();
    }

    public Result LogAction(string note, DateOnly? nextActionDate, string? nextAction, Guid userId, string userName, DateTime now)
    {
        if (!IsOpen) return Result.Failure("This case is closed.");
        if (string.IsNullOrWhiteSpace(note)) return Result.Failure("Say what was done.");
        NextActionDate = nextActionDate;
        NextAction = Cap(nextAction, 500);
        if (CaseStatus == RecoveryCaseStatus.Open) CaseStatus = RecoveryCaseStatus.InProgress;
        Append(RecoveryCaseActionType.ActionLogged, note, nextActionDate, userId, userName, now);
        return Result.Success();
    }

    public Result Escalate(string reason, Guid userId, string userName, DateTime now)
    {
        if (!IsOpen) return Result.Failure("This case is closed.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason for escalating.");
        CaseStatus = RecoveryCaseStatus.Escalated;
        EscalationReason = Cap(reason, 1000);
        if (RecoveryPriority < RecoveryPriority.High) RecoveryPriority = RecoveryPriority.High;
        Append(RecoveryCaseActionType.Escalated, reason, NextActionDate, userId, userName, now);
        return Result.Success();
    }

    /// <summary>Closes the case with the reference that ends it: the settlement, the restructure, the write-off approval.</summary>
    public Result Close(string closureReference, string note, Guid userId, string userName, DateTime now)
    {
        if (!IsOpen) return Result.Failure("This case is already closed.");
        if (string.IsNullOrWhiteSpace(closureReference)) return Result.Failure("Give the reference that closes the case.");
        CaseStatus = RecoveryCaseStatus.Closed;
        ClosureReference = Cap(closureReference.Trim(), 200);
        ClosedAt = now;
        OpenFacilityKey = null;
        Append(RecoveryCaseActionType.Closed, string.IsNullOrWhiteSpace(note) ? $"Closed: {closureReference}." : note, null, userId, userName, now);
        return Result.Success();
    }

    private void Append(RecoveryCaseActionType type, string note, DateOnly? next, Guid userId, string userName, DateTime now)
    {
        _actions.Add(new RecoveryCaseAction(Id, _actions.Count + 1, type, Cap(note, 2000)!, next, userId, Cap(userName, 200)!, now));
        LastActionAt = now;
        Version++;
    }

    private static string? Cap(string? v, int max) => v is null || v.Length <= max ? v : v[..max];
}

/// <summary>One step on a recovery case. Append-only.</summary>
public class RecoveryCaseAction
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid RecoveryCaseId { get; private set; }
    public int Sequence { get; private set; }
    public RecoveryCaseActionType ActionType { get; private set; }
    public string Note { get; private set; } = string.Empty;
    public DateOnly? NextActionDate { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public DateTime At { get; private set; }

    private RecoveryCaseAction() { }

    internal RecoveryCaseAction(Guid caseId, int sequence, RecoveryCaseActionType type, string note, DateOnly? next, Guid userId, string actor, DateTime at)
    {
        RecoveryCaseId = caseId;
        Sequence = sequence;
        ActionType = type;
        Note = note;
        NextActionDate = next;
        ActorUserId = userId;
        Actor = actor;
        At = at;
    }
}
