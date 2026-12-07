using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Commodity;

/// <summary>
/// One approved price for one commodity and grade on one settlement route (CRMS-LR-008 VAL-001 to VAL-003).
/// Proposed by an FC maker and approved by a different FC checker; never edited and never deleted. A change
/// is a new version, and the one it replaces is marked Superseded and stops applying the day before the new
/// one starts. No price is coded anywhere: with no approved version in force, nothing can be valued (EWR-014).
/// <para>
/// A grade is its own price line, so a grade adjustment is simply the approved price of that grade (VAL-006):
/// grain verified at another grade is repriced at that grade's approved price, or refused when it has none
/// (EWR-009).
/// </para>
/// </summary>
public class CommodityPriceVersion : AggregateRoot
{
    /// <summary>The programme's canonical switch code (RHSHF for GMP grain).</summary>
    public string Programme { get; private set; } = string.Empty;
    public string Commodity { get; private set; } = string.Empty;
    public string Grade { get; private set; } = string.Empty;
    public CommodityRoute Route { get; private set; }
    public int Version { get; private set; }
    public string Currency { get; private set; } = CommodityMath.Currency;
    public string Unit { get; private set; } = CommodityMath.Unit;
    public decimal PricePerTonne { get; private set; }
    /// <summary>Where the price comes from (AFEX, NCX, a BOA committee decision...). Required.</summary>
    public string PriceSource { get; private set; } = string.Empty;
    public string? SourceReference { get; private set; }
    /// <summary>The day the source quoted the price. A price older than the policy allows is stale.</summary>
    public DateOnly PriceDate { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }
    /// <summary>The last day the price applies; null while open-ended. Set when a later version supersedes it.</summary>
    public DateOnly? EffectiveTo { get; private set; }
    public CommodityPriceStatus Status { get; private set; }
    public string? Reason { get; private set; }

    public Guid MakerUserId { get; private set; }
    public string MakerName { get; private set; } = string.Empty;
    public DateTime ProposedAt { get; private set; }
    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? RejectionReason { get; private set; }
    public int? SupersededByVersion { get; private set; }

    /// <summary>Concurrency token, up by one on every change.</summary>
    public int Revision { get; private set; }

    private CommodityPriceVersion() { }

    public static Result<CommodityPriceVersion> Propose(string programme, string commodity, string grade, CommodityRoute route, int version,
        string currency, decimal pricePerTonne, string priceSource, string? sourceReference, DateOnly priceDate, DateOnly effectiveFrom,
        DateOnly? effectiveTo, string reason, Guid makerUserId, string makerName, IEnumerable<string> makerRoles, DateTime at)
    {
        if (makerUserId == Guid.Empty)
            return Result.Failure<CommodityPriceVersion>("Sign in again to propose a price.");
        if (!CommodityRoles.Holds(makerRoles, CommodityRoles.ValuationMakers))
            return Result.Failure<CommodityPriceVersion>("Only an FC maker can propose a commodity price.");
        if (string.IsNullOrWhiteSpace(programme) || string.IsNullOrWhiteSpace(commodity) || string.IsNullOrWhiteSpace(grade))
            return Result.Failure<CommodityPriceVersion>("The programme, commodity and grade are required.");
        if (!string.Equals(currency?.Trim(), CommodityMath.Currency, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<CommodityPriceVersion>($"Prices are in {CommodityMath.Currency} only until BOA approves another currency.");
        if (pricePerTonne <= 0 || decimal.Round(pricePerTonne, 2) != pricePerTonne)
            return Result.Failure<CommodityPriceVersion>("The price per tonne must be more than zero, to the kobo.");
        if (string.IsNullOrWhiteSpace(priceSource))
            return Result.Failure<CommodityPriceVersion>("Name the approved price source.");
        if (priceDate > effectiveFrom)
            return Result.Failure<CommodityPriceVersion>("A price cannot start before the day it was quoted.");
        if (effectiveTo is { } to && to < effectiveFrom)
            return Result.Failure<CommodityPriceVersion>("The price cannot end before it starts.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<CommodityPriceVersion>("Give the reason for the price; it is kept with the version.");
        if (version < 1)
            return Result.Failure<CommodityPriceVersion>("The version number must be 1 or more.");

        var p = new CommodityPriceVersion
        {
            Programme = CommodityMath.Normalise(programme),
            Commodity = CommodityMath.Normalise(commodity),
            Grade = CommodityMath.Normalise(grade),
            Route = route,
            Version = version,
            Currency = CommodityMath.Currency,
            Unit = CommodityMath.Unit,
            PricePerTonne = pricePerTonne,
            PriceSource = priceSource.Trim(),
            SourceReference = string.IsNullOrWhiteSpace(sourceReference) ? null : sourceReference.Trim(),
            PriceDate = priceDate,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo,
            Status = CommodityPriceStatus.PendingApproval,
            Reason = reason.Trim(),
            MakerUserId = makerUserId,
            MakerName = makerName,
            ProposedAt = at,
            Revision = 1,
        };
        p.SetAuditInfo(makerName, isNew: true);
        return Result.Success(p);
    }

    /// <summary>The checker approves. The caller supersedes the version in force in the same save.</summary>
    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, DateTime at, int? expectedRevision = null)
    {
        if (Status != CommodityPriceStatus.PendingApproval)
            return Result.Failure("Only a price waiting for approval can be approved.");
        if (expectedRevision is { } r && r != Revision)
            return Result.Failure("The price has changed since you opened it. Reload and check it again.");
        if (checkerUserId == Guid.Empty)
            return Result.Failure("Sign in again to approve a price.");
        if (checkerUserId == MakerUserId)
            return Result.Failure("The person who proposed a price cannot approve it. A second person must.");
        if (!CommodityRoles.Holds(checkerRoles, CommodityRoles.ValuationCheckers))
            return Result.Failure("Only an FC checker can approve a commodity price.");
        Status = CommodityPriceStatus.Active;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = at;
        Revision++;
        return Result.Success();
    }

    public Result Reject(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, string reason, DateTime at)
    {
        if (Status != CommodityPriceStatus.PendingApproval)
            return Result.Failure("Only a price waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the price.");
        if (checkerUserId != MakerUserId && !CommodityRoles.Holds(checkerRoles, CommodityRoles.ValuationCheckers))
            return Result.Failure("Only an FC checker can reject a commodity price.");
        Status = CommodityPriceStatus.Rejected;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = at;
        RejectionReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    /// <summary>Called on the version in force when a later one is approved: it stops the day before the new one starts.</summary>
    public Result Supersede(CommodityPriceVersion by)
    {
        if (Status != CommodityPriceStatus.Active)
            return Result.Failure("Only an active price can be superseded.");
        if (by.Version <= Version)
            return Result.Failure("A price can only be superseded by a later version.");
        var lastDay = by.EffectiveFrom.AddDays(-1);
        if (EffectiveTo is null || EffectiveTo > lastDay)
            EffectiveTo = lastDay < EffectiveFrom ? EffectiveFrom.AddDays(-1) : lastDay;
        Status = CommodityPriceStatus.Superseded;
        SupersededByVersion = by.Version;
        Revision++;
        return Result.Success();
    }

    /// <summary>Approved and covering <paramref name="day"/>. A superseded version still covers the days before its successor.</summary>
    public bool Covers(DateOnly day) =>
        (Status == CommodityPriceStatus.Active || Status == CommodityPriceStatus.Superseded)
        && EffectiveFrom <= day && (EffectiveTo is null || EffectiveTo >= day);

    /// <summary>True when the quote is older than <paramref name="maxAgeDays"/> on <paramref name="day"/>.</summary>
    public bool IsStale(DateOnly day, int maxAgeDays) => day.DayNumber - PriceDate.DayNumber > maxAgeDays;
}
