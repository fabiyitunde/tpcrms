using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Commodity;

/// <summary>
/// A verified warehouse receipt taken as security for a loan (CRMS-LR-008 WR-006, Dec 1; the CRMS's answer on
/// CRMSQA#12 item 3): the exchange, the receipt number and the pledged quantity, recorded against the facility
/// by an IC maker and approved by a different IC checker, and released the same way.
/// <para>
/// A receipt is pledged once: <see cref="LiveReceiptKey"/> holds the receipt key while the pledge is pending,
/// active or being released, and is cleared when it ends, and the database holds it unique (many rows may hold
/// none). While a pledge is live, none of the receipt can be allocated to a sale or an offset, and the portal's
/// eligibility read says so, so pledged grain is never used twice.
/// </para>
/// </summary>
public class WarehouseReceiptPledge : AggregateRoot
{
    public Guid ReceiptId { get; private set; }
    public string ReceiptKey { get; private set; } = string.Empty;
    /// <summary>The receipt key while the pledge is live; null once it ends. Unique.</summary>
    public string? LiveReceiptKey { get; private set; }
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public decimal PledgedTonnes { get; private set; }
    public ReceiptPledgeStatus Status { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    public Guid MakerUserId { get; private set; }
    public string MakerName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }
    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public Guid? ReleaseRequestedByUserId { get; private set; }
    public string? ReleaseRequestedBy { get; private set; }
    public string? ReleaseReason { get; private set; }
    public Guid? ReleasedByUserId { get; private set; }
    public DateTime? ReleasedAt { get; private set; }
    public string? DecisionNote { get; private set; }

    public int Revision { get; private set; }

    public bool IsLive => Status is ReceiptPledgeStatus.PendingApproval or ReceiptPledgeStatus.Active or ReceiptPledgeStatus.ReleasePending;

    private WarehouseReceiptPledge() { }

    public static Result<WarehouseReceiptPledge> Request(WarehouseReceiptVerification receipt, Guid facilityId, string facilityReference,
        decimal tonnes, string reason, Guid userId, string userName, IEnumerable<string> roles, DateTime at)
    {
        if (userId == Guid.Empty) return Result.Failure<WarehouseReceiptPledge>("Sign in again to record a pledge.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationMakers))
            return Result.Failure<WarehouseReceiptPledge>("Only an IC maker can record a warehouse receipt pledge.");
        if (!CommodityMath.IsTonnes(tonnes))
            return Result.Failure<WarehouseReceiptPledge>("The pledged quantity must be more than zero tonnes, to the kilogram.");
        if (receipt.AllocatedTonnes > 0)
            return Result.Failure<WarehouseReceiptPledge>($"{receipt.AllocatedTonnes:0.###} MT of the receipt is already allocated. A receipt is used once: as security or for settlement, not both.");
        if (tonnes > (receipt.AcceptedTonnes ?? 0))
            return Result.Failure<WarehouseReceiptPledge>($"Only {receipt.AcceptedTonnes ?? 0:0.###} MT was accepted on the receipt.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure<WarehouseReceiptPledge>("Give the reason for the pledge (the security condition it meets).");

        var p = new WarehouseReceiptPledge
        {
            ReceiptId = receipt.Id,
            ReceiptKey = receipt.ReceiptKey,
            LiveReceiptKey = receipt.ReceiptKey,
            FacilityId = facilityId,
            FacilityReference = facilityReference,
            PledgedTonnes = tonnes,
            Status = ReceiptPledgeStatus.PendingApproval,
            Reason = reason.Trim(),
            MakerUserId = userId,
            MakerName = userName,
            RequestedAt = at,
            Revision = 1,
        };
        p.SetAuditInfo(userName, isNew: true);
        return Result.Success(p);
    }

    public Result Decide(bool approve, Guid userId, string userName, IEnumerable<string> roles, string? note, DateTime at, int? expectedRevision = null)
    {
        if (Status != ReceiptPledgeStatus.PendingApproval) return Result.Failure("There is no pledge waiting for approval.");
        var refused = CheckSecond(userId, MakerUserId, roles, expectedRevision);
        if (refused is not null) return Result.Failure(refused);
        if (!approve && string.IsNullOrWhiteSpace(note)) return Result.Failure("Give the reason for turning the pledge down.");
        CheckerUserId = userId;
        CheckerName = userName;
        DecisionNote = note?.Trim();
        if (approve)
        {
            Status = ReceiptPledgeStatus.Active;
            ApprovedAt = at;
        }
        else
        {
            Status = ReceiptPledgeStatus.Rejected;
            LiveReceiptKey = null;
        }
        Revision++;
        return Result.Success();
    }

    public Result RequestRelease(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime at)
    {
        if (Status != ReceiptPledgeStatus.Active) return Result.Failure("Only an active pledge can be released.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again.");
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationMakers))
            return Result.Failure("Only an IC maker can ask for a pledge to be released.");
        if (string.IsNullOrWhiteSpace(reason)) return Result.Failure("Give the reason for the release.");
        Status = ReceiptPledgeStatus.ReleasePending;
        ReleaseRequestedByUserId = userId;
        ReleaseRequestedBy = userName;
        ReleaseReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    public Result DecideRelease(bool confirm, Guid userId, string userName, IEnumerable<string> roles, DateTime at, int? expectedRevision = null)
    {
        if (Status != ReceiptPledgeStatus.ReleasePending) return Result.Failure("There is no release waiting for a decision.");
        var refused = CheckSecond(userId, ReleaseRequestedByUserId, roles, expectedRevision);
        if (refused is not null) return Result.Failure(refused);
        if (confirm)
        {
            Status = ReceiptPledgeStatus.Released;
            LiveReceiptKey = null;
            ReleasedByUserId = userId;
            ReleasedAt = at;
        }
        else
        {
            Status = ReceiptPledgeStatus.Active;
            ReleaseRequestedByUserId = null;
            ReleaseRequestedBy = null;
            ReleaseReason = null;
        }
        Revision++;
        return Result.Success();
    }

    private string? CheckSecond(Guid userId, Guid? firstUserId, IEnumerable<string> roles, int? expectedRevision)
    {
        if (expectedRevision is { } r && r != Revision) return "The pledge has changed since you opened it. Reload and check it again.";
        if (userId == Guid.Empty) return "Sign in again.";
        if (userId == firstUserId) return "The officer who recorded this step cannot decide it. A second officer must.";
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationCheckers)) return "Only an IC checker can decide a pledge.";
        return null;
    }
}

/// <summary>
/// A receipt status notice the portal relayed from an exchange (EWR-011, EWR-012). One row per (source, event
/// id), held unique, so a repeat is answered with the first outcome and applied once; the sequence decides the
/// order, so a late older notice is kept but never applied over newer state.
/// </summary>
public class ReceiptStatusNotice : AggregateRoot
{
    public string Source { get; private set; } = string.Empty;
    public string EventId { get; private set; } = string.Empty;
    public string ReceiptKey { get; private set; } = string.Empty;
    public long Sequence { get; private set; }
    public DateTime OccurredAt { get; private set; }
    public ReceiptRegistryStatus? RegistryStatus { get; private set; }
    public ReceiptEncumbranceStatus? EncumbranceStatus { get; private set; }
    /// <summary>SHA-256 of the notice as received.</summary>
    public string PayloadSha256 { get; private set; } = string.Empty;
    public ReceiptNoticeOutcome Outcome { get; private set; }
    public string? Detail { get; private set; }
    public DateTime ReceivedAt { get; private set; }

    private ReceiptStatusNotice() { }

    public static ReceiptStatusNotice Record(string source, string eventId, string receiptKey, long sequence, DateTime occurredAt,
        ReceiptRegistryStatus? registryStatus, ReceiptEncumbranceStatus? encumbrance, string payloadSha256, ReceiptNoticeOutcome outcome,
        string? detail, DateTime receivedAt)
    {
        var n = new ReceiptStatusNotice
        {
            Source = CommodityMath.Normalise(source),
            EventId = eventId.Trim(),
            ReceiptKey = receiptKey,
            Sequence = sequence,
            OccurredAt = DateTime.SpecifyKind(occurredAt, DateTimeKind.Utc),
            RegistryStatus = registryStatus,
            EncumbranceStatus = encumbrance,
            PayloadSha256 = payloadSha256,
            Outcome = outcome,
            Detail = detail is { Length: > 1000 } ? detail[..1000] : detail,
            ReceivedAt = receivedAt,
        };
        n.SetAuditInfo(n.Source, isNew: true);
        return n;
    }
}
