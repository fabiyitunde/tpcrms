using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Approvals;

/// <summary>
/// An acting assignment (CRMS-LR-012 SOD-006, DELEG): while the holder of an approval role is away, a
/// stand-in may act in that one role between two times. An administrator records it and a different
/// person approves it; until then it gives nothing. The stand-in is still bound by the separate-people
/// rule, and cannot sign a request the absent holder has already signed. Outside its dates, or once
/// revoked, it is refused.
/// </summary>
public class ApprovalDelegation : AggregateRoot
{
    public Guid DelegatorUserId { get; private set; }
    public string DelegatorName { get; private set; } = string.Empty;
    public Guid DelegateUserId { get; private set; }
    public string DelegateName { get; private set; } = string.Empty;
    /// <summary>The one approval role the stand-in may act in.</summary>
    public string Role { get; private set; } = string.Empty;
    /// <summary>Comma-separated programme codes the stand-in may act for; null means every programme.</summary>
    public string? ProgrammeScope { get; private set; }
    public DateTime StartsAt { get; private set; }
    public DateTime EndsAt { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public ApprovalDelegationStatus Status { get; private set; }

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }
    public Guid? ApprovedByUserId { get; private set; }
    public string? ApprovedByName { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public string? RejectionReason { get; private set; }
    public Guid? RevokedByUserId { get; private set; }
    public string? RevokedByName { get; private set; }
    public DateTime? RevokedAt { get; private set; }

    public int Revision { get; private set; }

    private ApprovalDelegation() { }

    public static Result<ApprovalDelegation> Request(
        Guid delegatorUserId, string delegatorName, IEnumerable<string> delegatorRoles,
        Guid delegateUserId, string delegateName,
        string role, string? programmeScope, DateTime startsAtUtc, DateTime endsAtUtc, string reason,
        Guid requestedByUserId, string requestedByName, IEnumerable<string> requesterRoles, DateTime nowUtc)
    {
        if (requestedByUserId == Guid.Empty)
            return Result.Failure<ApprovalDelegation>("Sign in again to record an acting assignment.");
        if (!FinancialControlRoles.CanControl(requesterRoles))
            return Result.Failure<ApprovalDelegation>("Only a system administrator or a risk manager can record an acting assignment.");
        if (!ApprovalRoles.All.Contains(role))
            return Result.Failure<ApprovalDelegation>("An acting assignment is for one of the four approval roles.");
        if (delegatorUserId == Guid.Empty || delegateUserId == Guid.Empty)
            return Result.Failure<ApprovalDelegation>("Choose both the person who is away and the stand-in.");
        if (delegatorUserId == delegateUserId)
            return Result.Failure<ApprovalDelegation>("The stand-in must be a different person from the one who is away.");
        if (!delegatorRoles.Contains(role, StringComparer.Ordinal))
            return Result.Failure<ApprovalDelegation>("The person who is away does not hold that role, so there is nothing to hand over.");
        if (endsAtUtc <= startsAtUtc)
            return Result.Failure<ApprovalDelegation>("The assignment must end after it starts.");
        if (endsAtUtc <= nowUtc)
            return Result.Failure<ApprovalDelegation>("The assignment would already have ended.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ApprovalDelegation>("Give the reason for the assignment.");

        var d = new ApprovalDelegation
        {
            DelegatorUserId = delegatorUserId,
            DelegatorName = delegatorName,
            DelegateUserId = delegateUserId,
            DelegateName = delegateName,
            Role = role,
            ProgrammeScope = FinancialSwitch.NormaliseScope(programmeScope),
            StartsAt = DateTime.SpecifyKind(startsAtUtc, DateTimeKind.Utc),
            EndsAt = DateTime.SpecifyKind(endsAtUtc, DateTimeKind.Utc),
            Reason = reason.Trim(),
            Status = ApprovalDelegationStatus.PendingApproval,
            RequestedByUserId = requestedByUserId,
            RequestedByName = requestedByName,
            RequestedAt = nowUtc,
            Revision = 1,
        };
        d.SetAuditInfo(requestedByName, isNew: true);
        return Result.Success(d);
    }

    /// <summary>A second person approves. Neither the person who recorded it nor the two people it names
    /// may approve it.</summary>
    public Result Approve(Guid userId, string userName, IEnumerable<string> roles, DateTime nowUtc, int? expectedRevision = null)
    {
        if (Status != ApprovalDelegationStatus.PendingApproval)
            return Result.Failure("Only an assignment waiting for approval can be approved.");
        if (expectedRevision is { } expected && expected != Revision)
            return Result.Failure("The assignment has changed since you opened it. Reload and check it again.");
        if (userId == RequestedByUserId)
            return Result.Failure("The person who recorded an assignment cannot approve it. A second person must approve it.");
        if (userId == DelegatorUserId || userId == DelegateUserId)
            return Result.Failure("Neither the person who is away nor the stand-in can approve the assignment.");
        if (!FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can approve an acting assignment.");
        if (EndsAt <= nowUtc)
            return Result.Failure("The assignment has already ended; record a new one.");

        Status = ApprovalDelegationStatus.Active;
        ApprovedByUserId = userId;
        ApprovedByName = userName;
        ApprovedAt = nowUtc;
        Revision++;
        return Result.Success();
    }

    public Result Reject(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime nowUtc)
    {
        if (Status != ApprovalDelegationStatus.PendingApproval)
            return Result.Failure("Only an assignment waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the assignment.");
        if (userId != RequestedByUserId && !FinancialControlRoles.CanControl(roles))
            return Result.Failure("Only a system administrator or a risk manager can reject an acting assignment.");

        Status = ApprovalDelegationStatus.Rejected;
        ApprovedByUserId = userId;
        ApprovedByName = userName;
        ApprovedAt = nowUtc;
        RejectionReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    /// <summary>Ends an approved assignment early.</summary>
    public Result Revoke(Guid userId, string userName, IEnumerable<string> roles, DateTime nowUtc)
    {
        if (Status != ApprovalDelegationStatus.Active)
            return Result.Failure("Only an approved assignment can be revoked.");
        if (!FinancialControlRoles.CanControl(roles) && userId != DelegatorUserId)
            return Result.Failure("Only a system administrator, a risk manager or the person who is away can revoke an assignment.");

        Status = ApprovalDelegationStatus.Revoked;
        RevokedByUserId = userId;
        RevokedByName = userName;
        RevokedAt = nowUtc;
        Revision++;
        return Result.Success();
    }

    public bool IsActiveAt(DateTime nowUtc) =>
        Status == ApprovalDelegationStatus.Active && StartsAt <= nowUtc && nowUtc < EndsAt;

    public bool IsExpiredAt(DateTime nowUtc) => Status == ApprovalDelegationStatus.Active && nowUtc >= EndsAt;

    public bool CoversProgramme(string? programme)
    {
        if (ProgrammeScope is null) return true;
        // A scope of RHSHF covers an RH-SHF-DRY-2026 request; a scope of RH-SHF-DRY-2025 does not.
        return ProgrammeScope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(scope => Servicing.SwitchProgrammes.Covers(scope, programme));
    }

    /// <summary>What the page shows: Expired once an approved assignment has run out.</summary>
    public string StateAt(DateTime nowUtc) =>
        IsExpiredAt(nowUtc) ? "Expired"
        : Status == ApprovalDelegationStatus.Active && nowUtc < StartsAt ? "Approved, not started"
        : Status.ToString();
}
