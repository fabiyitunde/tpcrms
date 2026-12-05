using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// One version of one servicing policy setting (the repayment module's business rules that the bank
/// may change without a deploy: how a repayment is capped, how arrears are bucketed, and so on).
/// <para>
/// A version is written by one person (the maker) and approved by another (the checker), who must
/// hold a <see cref="FinancialControlRoles.Checkers"/> role. Approved versions are never edited: a
/// change is a new version, and the one it replaces is marked Superseded with the history kept. The
/// setting in force is the highest approved version whose <see cref="EffectiveFrom"/> has passed, so
/// a change can be approved ahead of the date it starts.
/// </para>
/// </summary>
public class ServicingPolicyVersion : AggregateRoot
{
    public string Key { get; private set; } = string.Empty;
    /// <summary>The setting's value as JSON, in the shape <see cref="ServicingPolicyKeys"/> defines for the key.</summary>
    public string ValueJson { get; private set; } = "null";
    public int Version { get; private set; }
    /// <summary>When the version takes effect (UTC).</summary>
    public DateTime EffectiveFrom { get; private set; }
    public ServicingPolicyStatus Status { get; private set; }
    public string? Reason { get; private set; }

    public Guid? MakerUserId { get; private set; }
    public string MakerName { get; private set; } = string.Empty;
    public DateTime? SubmittedAt { get; private set; }

    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? RejectionReason { get; private set; }

    public DateTime? SupersededAt { get; private set; }
    public int? SupersededByVersion { get; private set; }

    /// <summary>Concurrency token, up by one on every change (see <see cref="FinancialSwitch.Revision"/>).</summary>
    public int Revision { get; private set; }

    private ServicingPolicyVersion() { }

    /// <summary>The default a new environment starts with: version 1, active, put in by the system.</summary>
    public static ServicingPolicyVersion SeedDefault(string key, string valueJson, DateTime effectiveFrom)
    {
        var v = new ServicingPolicyVersion
        {
            Key = key,
            ValueJson = valueJson,
            Version = 1,
            EffectiveFrom = effectiveFrom,
            Status = ServicingPolicyStatus.Active,
            Reason = "Default from the agreed design, put in by the system.",
            MakerName = "System Seeder",
            CheckerName = "System Seeder",
            SubmittedAt = effectiveFrom,
            DecidedAt = effectiveFrom,
            Revision = 1,
        };
        v.SetAuditInfo("System Seeder", isNew: true);
        return v;
    }

    /// <summary>A maker's draft of the next version of <paramref name="key"/>.</summary>
    public static Result<ServicingPolicyVersion> Draft(string key, string valueJson, int version, DateTime effectiveFrom,
        string reason, Guid makerUserId, string makerName, IEnumerable<string> makerRoles)
    {
        if (string.IsNullOrWhiteSpace(key))
            return Result.Failure<ServicingPolicyVersion>("The setting is required.");
        if (version < 1)
            return Result.Failure<ServicingPolicyVersion>("The version number must be 1 or more.");
        if (makerUserId == Guid.Empty)
            return Result.Failure<ServicingPolicyVersion>("Sign in again to propose a change.");
        if (!FinancialControlRoles.CanControl(makerRoles))
            return Result.Failure<ServicingPolicyVersion>("Only a system administrator or a risk manager can propose a servicing policy change.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ServicingPolicyVersion>("Give the reason for the change; it is kept with the version.");

        var v = new ServicingPolicyVersion
        {
            Key = key.Trim(),
            ValueJson = valueJson,
            Version = version,
            EffectiveFrom = DateTime.SpecifyKind(effectiveFrom, DateTimeKind.Utc),
            Status = ServicingPolicyStatus.Draft,
            Reason = reason.Trim(),
            MakerUserId = makerUserId,
            MakerName = makerName,
            Revision = 1,
        };
        v.SetAuditInfo(makerName, isNew: true);
        return Result.Success(v);
    }

    /// <summary>The maker sends the draft to a checker.</summary>
    public Result Submit(Guid userId)
    {
        if (Status != ServicingPolicyStatus.Draft)
            return Result.Failure("Only a draft can be sent for approval.");
        if (userId != MakerUserId)
            return Result.Failure("Only the person who wrote the draft can send it for approval.");
        Status = ServicingPolicyStatus.PendingApproval;
        SubmittedAt = DateTime.UtcNow;
        Revision++;
        return Result.Success();
    }

    /// <summary>
    /// The checker approves. The caller supersedes the version this replaces in the same save, so the
    /// two land together or not at all.
    /// </summary>
    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, int? expectedRevision = null)
    {
        if (Status != ServicingPolicyStatus.PendingApproval)
            return Result.Failure("Only a version waiting for approval can be approved.");
        if (expectedRevision is { } expected && expected != Revision)
            return Result.Failure("The version has changed since you opened it. Reload and check it again before approving.");
        if (checkerUserId == Guid.Empty)
            return Result.Failure("Sign in again to approve a change.");
        if (checkerUserId == MakerUserId)
            return Result.Failure("The person who proposed a change cannot approve it. A second person must approve it.");
        if (!FinancialControlRoles.CanControl(checkerRoles))
            return Result.Failure("Only a system administrator or a risk manager can approve a servicing policy change.");

        Status = ServicingPolicyStatus.Active;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = DateTime.UtcNow;
        Revision++;
        return Result.Success();
    }

    public Result Reject(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, string reason)
    {
        if (Status != ServicingPolicyStatus.PendingApproval && Status != ServicingPolicyStatus.Draft)
            return Result.Failure("Only a draft or a version waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the change.");
        // The maker may drop their own draft; anyone else needs a checker role.
        if (checkerUserId != MakerUserId && !FinancialControlRoles.CanControl(checkerRoles))
            return Result.Failure("Only a system administrator or a risk manager can reject a servicing policy change.");

        Status = ServicingPolicyStatus.Rejected;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = DateTime.UtcNow;
        RejectionReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    /// <summary>Called on the active version when a later one is approved.</summary>
    public Result Supersede(int byVersion)
    {
        if (Status != ServicingPolicyStatus.Active)
            return Result.Failure("Only the active version can be superseded.");
        if (byVersion <= Version)
            return Result.Failure("A version can only be superseded by a later one.");
        Status = ServicingPolicyStatus.Superseded;
        SupersededAt = DateTime.UtcNow;
        SupersededByVersion = byVersion;
        Revision++;
        return Result.Success();
    }

    /// <summary>Whether this version can be the one in force at <paramref name="asOf"/>.</summary>
    public bool IsInForceCandidate(DateTime asOf) =>
        (Status == ServicingPolicyStatus.Active || Status == ServicingPolicyStatus.Superseded) && EffectiveFrom <= asOf;
}

public enum ServicingPolicyStatus
{
    Draft,
    PendingApproval,
    Active,
    Superseded,
    Rejected,
}
