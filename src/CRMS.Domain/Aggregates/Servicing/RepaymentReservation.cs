using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>The kind of money a reservation holds room for on a loan. Persisted by name.</summary>
public enum ReservationChannel
{
    Grain,
    Cash,
}

/// <summary>Where a reservation stands. Persisted by name.</summary>
public enum RepaymentReservationStatus
{
    /// <summary>Holds room on the loan: counted against what the loan still owes.</summary>
    Active,
    /// <summary>Core banking applied the repayment, so its outstanding already reflects it.</summary>
    Consumed,
    /// <summary>Nothing was applied (refused, cancelled): the room is free again.</summary>
    Released,
}

/// <summary>
/// One repayment's claim on what a loan still owes, made before anything is posted (CRMS-LR-011 M1, M3; LR-007
/// OFFSET-CAP). It reduces nothing: core banking stays the only balance. It exists so that two repayments arriving
/// together, by any channel, can never between them be worth more than the loan owes. The rule that ordered it (first
/// to reserve wins, by default) and its version are kept on it (MX-PRIO), with what core banking said the loan owed
/// and what was already reserved when it was made.
/// </summary>
public class RepaymentReservation
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid FacilityId { get; private set; }
    public ReservationChannel Channel { get; private set; }
    /// <summary>The source's own key (for grain, the portal's allocation id). Unique per channel.</summary>
    public string SourceKey { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public RepaymentReservationStatus Status { get; private set; }
    public string PriorityRule { get; private set; } = string.Empty;
    public int PriorityRuleVersion { get; private set; }
    public string CapBasis { get; private set; } = string.Empty;
    /// <summary>What core banking said the loan owed (on the cap basis) when the reservation was made.</summary>
    public decimal OutstandingAtReserve { get; private set; }
    /// <summary>What other active reservations already held on the loan at that moment.</summary>
    public decimal ReservedBeforeAtReserve { get; private set; }
    public DateTime ReservedAt { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public string? CloseReason { get; private set; }
    public int Version { get; private set; }

    private RepaymentReservation() { }

    public static RepaymentReservation Make(Guid facilityId, ReservationChannel channel, string sourceKey, decimal amount, string currency,
        string priorityRule, int priorityRuleVersion, string capBasis, decimal outstanding, decimal reservedBefore, DateTime at) => new()
    {
        FacilityId = facilityId,
        Channel = channel,
        SourceKey = sourceKey.Trim(),
        Amount = amount,
        Currency = currency,
        Status = RepaymentReservationStatus.Active,
        PriorityRule = priorityRule,
        PriorityRuleVersion = priorityRuleVersion,
        CapBasis = capBasis,
        OutstandingAtReserve = outstanding,
        ReservedBeforeAtReserve = reservedBefore,
        ReservedAt = at,
        Version = 1,
    };

    public bool IsActive => Status == RepaymentReservationStatus.Active;

    public void Consume(string reason, DateTime at) => Close(RepaymentReservationStatus.Consumed, reason, at);

    public void Release(string reason, DateTime at) => Close(RepaymentReservationStatus.Released, reason, at);

    private void Close(RepaymentReservationStatus to, string reason, DateTime at)
    {
        if (Status != RepaymentReservationStatus.Active) return;
        Status = to;
        ClosedAt = at;
        CloseReason = reason.Length > 300 ? reason[..300] : reason;
        Version++;
    }
}

/// <summary>
/// The running total of a loan's active reservations, one row per facility. Every reservation is added and every
/// release taken off in the same save as the reservation itself, and <see cref="Version"/> is a concurrency token: of
/// two reservations racing for the last of what a loan owes, one save lands and the other re-reads and is cut or held
/// (first to reserve wins, LR-011 M3; GMP-021).
/// </summary>
public class FacilityReservationLedger
{
    public Guid FacilityId { get; private set; }
    public decimal ActiveTotal { get; private set; }
    public int ActiveCount { get; private set; }
    public DateTime? LastChangedAt { get; private set; }
    public int Version { get; private set; }

    private FacilityReservationLedger() { }

    public FacilityReservationLedger(Guid facilityId)
    {
        FacilityId = facilityId;
        Version = 1;
    }

    public Result Add(RepaymentReservation r, DateTime at)
    {
        if (r.FacilityId != FacilityId) return Result.Failure("The reservation is for another loan.");
        ActiveTotal += r.Amount;
        ActiveCount++;
        LastChangedAt = at;
        Version++;
        return Result.Success();
    }

    /// <summary>Takes a closed reservation off the total.</summary>
    public void Remove(RepaymentReservation r, DateTime at)
    {
        ActiveTotal = Math.Max(0, ActiveTotal - r.Amount);
        ActiveCount = Math.Max(0, ActiveCount - 1);
        LastChangedAt = at;
        Version++;
    }
}
