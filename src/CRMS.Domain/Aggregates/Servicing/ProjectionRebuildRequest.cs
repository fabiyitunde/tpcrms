using CRMS.Domain.Common;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Aggregates.Servicing;

public enum ProjectionRebuildStatus
{
    /// <summary>Rebuilt figures differ from the snapshot in force; waiting for a second person.</summary>
    Requested,
    /// <summary>Rebuilding gave exactly the snapshot in force. Nothing visible changed, so no second person
    /// was needed; the request is kept as the record that the check was made.</summary>
    NoChange,
    /// <summary>A second person confirmed; the rebuilt figures were added as a new snapshot version.</summary>
    Applied,
    Rejected,
    /// <summary>A read of core banking, or another rebuild, added a snapshot after this was requested, so
    /// what was proposed no longer follows from the snapshot in force.</summary>
    Superseded,
}

/// <summary>
/// A request to rebuild a facility's balance snapshot from what the CRMS already holds (CRMS-LR-005 SL-API,
/// SL-T16, AC-08): core banking's figures from the snapshot in force, and the figures the CRMS works out
/// from its own mirror (confirmed and reversed repayments, interest accrued and not yet due, whether the
/// loan reconciles with nothing open) worked out again from the stored transactions.
/// <para>
/// Rebuilding reads nothing from core banking and never edits a snapshot: when the result is the same,
/// nothing changes; when it differs, the rebuilt figures become a new snapshot version only once a second
/// person, never the one who asked, confirms them (maker-checker by user id, no administrator bypass).
/// </para>
/// </summary>
public class ProjectionRebuildRequest : AggregateRoot
{
    public static readonly string[] Deciders = [Roles.RiskManager, Roles.GMFinance];

    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public int BasedOnProjectionVersion { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public ProjectionRebuildStatus Status { get; private set; }
    /// <summary>The rebuilt figures as JSON, and the differences from the snapshot in force, in words.</summary>
    public string ProposedFiguresJson { get; private set; } = string.Empty;
    public string ProposedFiguresHash { get; private set; } = string.Empty;
    public string Differences { get; private set; } = string.Empty;

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public string? DecidedByName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }
    public int? AppliedProjectionVersion { get; private set; }

    private ProjectionRebuildRequest() { }

    public static Result<ProjectionRebuildRequest> Create(Guid facilityId, string facilityReference, int basedOnVersion, string reason,
        string proposedJson, string proposedHash, string differences, bool changesAnything, Guid userId, string userName,
        IEnumerable<string> roles, DateTime at)
    {
        if (!roles.Any(r => Deciders.Contains(r, StringComparer.Ordinal)))
            return Result.Failure<ProjectionRebuildRequest>(NotAllowedMessage);
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ProjectionRebuildRequest>("Say why the balance is being rebuilt.");
        var request = new ProjectionRebuildRequest
        {
            FacilityId = facilityId,
            FacilityReference = facilityReference,
            BasedOnProjectionVersion = basedOnVersion,
            Reason = Cut(reason.Trim(), 1000)!,
            Status = changesAnything ? ProjectionRebuildStatus.Requested : ProjectionRebuildStatus.NoChange,
            ProposedFiguresJson = proposedJson,
            ProposedFiguresHash = proposedHash,
            Differences = Cut(differences, 2000)!,
            RequestedByUserId = userId,
            RequestedByName = Cut(userName, 200)!,
            RequestedAt = at,
        };
        request.SetAuditInfo(request.RequestedByName, isNew: true);
        return Result.Success(request);
    }

    public const string NotAllowedMessage = "Only a risk manager or GM Finance can rebuild a loan's balance.";

    private Result CheckDecider(Guid userId, IEnumerable<string> roles)
    {
        if (Status != ProjectionRebuildStatus.Requested)
            return Result.Failure("This rebuild is no longer waiting for a decision.");
        if (userId == RequestedByUserId)
            return Result.Failure("The person who asked for the rebuild cannot also confirm or reject it.");
        if (!roles.Any(r => Deciders.Contains(r, StringComparer.Ordinal)))
            return Result.Failure(NotAllowedMessage);
        return Result.Success();
    }

    /// <summary>A second person confirms; the caller then adds the rebuilt snapshot as <paramref name="newVersion"/>.</summary>
    public Result Apply(Guid userId, string userName, IEnumerable<string> roles, int newVersion, string? note, DateTime at)
    {
        var refused = CheckDecider(userId, roles);
        if (refused.IsFailure)
            return refused;
        Decide(ProjectionRebuildStatus.Applied, userId, userName, note, at);
        AppliedProjectionVersion = newVersion;
        return Result.Success();
    }

    public Result Reject(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime at)
    {
        var refused = CheckDecider(userId, roles);
        if (refused.IsFailure)
            return refused;
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say why the rebuild is rejected.");
        Decide(ProjectionRebuildStatus.Rejected, userId, userName, reason, at);
        return Result.Success();
    }

    /// <summary>The snapshot moved on before anyone decided. Anyone may record that; nothing is applied.</summary>
    public void Supersede(DateTime at)
    {
        if (Status != ProjectionRebuildStatus.Requested)
            return;
        Status = ProjectionRebuildStatus.Superseded;
        DecidedAt = at;
        DecisionNote = "The balance was read or rebuilt again after this was asked for; ask again if it is still needed.";
    }

    private void Decide(ProjectionRebuildStatus status, Guid userId, string userName, string? note, DateTime at)
    {
        Status = status;
        DecidedByUserId = userId;
        DecidedByName = Cut(userName, 200);
        DecidedAt = at;
        DecisionNote = Cut(note, 1000);
        SetAuditInfo(DecidedByName ?? "", isNew: false);
    }

    private static string? Cut(string? v, int max) => v is null ? null : v.Length > max ? v[..max] : v;
}
