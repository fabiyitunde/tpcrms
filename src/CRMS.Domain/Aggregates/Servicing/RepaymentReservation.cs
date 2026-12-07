using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>The kind of money a reservation holds room for on a loan. Persisted by name: never rename, only add.</summary>
public enum ReservationChannel
{
    Grain,
    Cash,
}

/// <summary>Where a reservation stands. Persisted by name: never rename, only add.</summary>
public enum RepaymentReservationStatus
{
    /// <summary>Holds room on the loan: counted against what the loan still owes.</summary>
    Active,
    /// <summary>Core banking applied the repayment, so its outstanding already reflects it.</summary>
    Consumed,
    /// <summary>Nothing was applied (refused, cancelled, a confirmed failure): the room is free again.</summary>
    Released,
}

/// <summary>
/// One repayment's claim on what a loan still owes, made before anything is posted (CRMS-LR-011 M1, M3, Stage D; LR-007
/// OFFSET-CAP). It reduces nothing: core banking stays the only balance (MIX-R001, MIX-R005). It exists so that two
/// repayments arriving together, by any channel the CRMS posts for (cash or grain), can never between them be worth more
/// than the loan owes (MIX-R004). The rule that ordered it (first to reserve wins, by default) and its version are kept on
/// it (MX-PRIO), with what core banking said the loan owed and what was already reserved when it was made, and the order
/// it was accepted in on its loan.
/// <para>
/// The source's own key (the portal's allocation id, the bank statement line) is unique per channel, so the same source
/// reserves once (MIX-R006, MIX-011, MIX-012). Once consumed or released a reservation never becomes active again, and a
/// reversed repayment never recreates it (MX-REV).
/// </para>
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

    // ── CRMS-LR-011: the mixed-repayment fields ──────────────────────────────────────────────────

    /// <summary>The order the reservation was accepted in on its loan, 1 first (M3). Zero when made before LR-011.</summary>
    public int Sequence { get; private set; }
    /// <summary>The legal borrower the source named; checked against the facility's before anything is reserved.</summary>
    public string? BorrowerId { get; private set; }
    /// <summary>The source's own reference, as its channel gave it (a bank reference, a batch reference).</summary>
    public string? SourceReference { get; private set; }
    /// <summary>What verified the source (Stage B): the bank statement line, the portal's verified grain facts.</summary>
    public string? VerificationReference { get; private set; }
    /// <summary>What the source asked for. More than <see cref="Amount"/> when it was cut to what the loan could take;
    /// the difference is the excess attributed to this source (MX-EX2).</summary>
    public decimal RequestedAmount { get; private set; }
    /// <summary>The mixed repayment the reservation belongs to, when the sources came together (FT-004 group).</summary>
    public string? GroupReference { get; private set; }
    /// <summary>The posting instruction (CRMS-LR-013) that carries it to core banking. Never a second path (Stage E).</summary>
    public Guid? PostingInstructionId { get; private set; }
    /// <summary>Core banking's transaction id once consumed: the authoritative reference (Stage F).</summary>
    public string? CbsTransactionReference { get; private set; }
    /// <summary>Core banking's split of the consumed repayment (Stage F), taken from the mirror.</summary>
    public decimal? PrincipalPortion { get; private set; }
    public decimal? InterestPortion { get; private set; }
    public decimal? FeePortion { get; private set; }
    public decimal? PenaltyPortion { get; private set; }
    /// <summary>Set when core banking reversed the consumed repayment. The reservation stays consumed and is never
    /// recreated: a new repayment needs a new source and its own approval (MX-REV).</summary>
    public DateTime? ReversedAt { get; private set; }
    public string? CorrelationId { get; private set; }
    /// <summary>
    /// For a cash source: the matched collection-account bank statement line (CRMS-LR-010) the money is. Unique in the
    /// database, so one bank credit backs one reservation, whichever path (the collection route or a mixed repayment)
    /// asked for it. Null for grain.
    /// </summary>
    public Guid? StatementLineId { get; private set; }

    private RepaymentReservation() { }

    public static RepaymentReservation Make(Guid facilityId, ReservationChannel channel, string sourceKey, decimal amount, string currency,
        string priorityRule, int priorityRuleVersion, string capBasis, decimal outstanding, decimal reservedBefore, DateTime at,
        string? borrowerId = null, string? sourceReference = null, string? verificationReference = null, decimal? requestedAmount = null,
        string? groupReference = null, string? correlationId = null, Guid? statementLineId = null) => new()
    {
        StatementLineId = channel == ReservationChannel.Cash ? statementLineId : null,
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
        BorrowerId = string.IsNullOrWhiteSpace(borrowerId) ? null : borrowerId.Trim(),
        SourceReference = Cut(sourceReference, 120),
        VerificationReference = Cut(verificationReference, 200),
        RequestedAmount = requestedAmount ?? amount,
        GroupReference = Cut(groupReference, 60),
        CorrelationId = Cut(correlationId, 64),
    };

    public bool IsActive => Status == RepaymentReservationStatus.Active;

    /// <summary>The value the source asked for beyond what was reserved: the excess this source carries.</summary>
    public decimal CutAmount => Math.Max(0m, RequestedAmount - Amount);

    public void Consume(string reason, DateTime at) => Close(RepaymentReservationStatus.Consumed, reason, at);

    public void Release(string reason, DateTime at) => Close(RepaymentReservationStatus.Released, reason, at);

    /// <summary>The ledger numbers it as it is added (M3).</summary>
    internal void Number(int sequence)
    {
        if (Sequence == 0) Sequence = sequence;
    }

    /// <summary>The posting instruction that carries it. Once named it never changes: one source, one posting.</summary>
    public Result AttachPosting(Guid instructionId)
    {
        if (PostingInstructionId == instructionId) return Result.Success();
        if (PostingInstructionId is not null)
            return Result.Failure($"Reservation {Id} is already carried by posting {PostingInstructionId}; one source posts once.");
        if (!IsActive)
            return Result.Failure($"Reservation {Id} is {Status}; only an active reservation can be posted.");
        PostingInstructionId = instructionId;
        Version++;
        return Result.Success();
    }

    /// <summary>Stage F: core banking's transaction and its split, recorded once with the consumption.</summary>
    public void RecordConfirmation(string cbsReference, LoanFinancialEventSplit? split)
    {
        if (CbsTransactionReference is null)
        {
            CbsTransactionReference = cbsReference;
            Version++;
        }
        // The split once, when the mirror first holds the transaction; never overwritten after.
        if (split is { } s && PrincipalPortion is null && CbsTransactionReference == cbsReference)
        {
            PrincipalPortion = s.Principal;
            InterestPortion = s.Interest;
            FeePortion = s.Fees;
            PenaltyPortion = s.Penalties;
            Version++;
        }
    }

    /// <summary>Core banking reversed the repayment the reservation was consumed by. Recorded once; nothing is recreated.</summary>
    public bool MarkReversed(DateTime at)
    {
        if (Status != RepaymentReservationStatus.Consumed || ReversedAt is not null) return false;
        ReversedAt = at;
        Version++;
        return true;
    }

    private void Close(RepaymentReservationStatus to, string reason, DateTime at)
    {
        // A closed reservation never moves again: a late or stale update cannot reopen or flip it (MIX-028).
        if (Status != RepaymentReservationStatus.Active) return;
        Status = to;
        ClosedAt = at;
        CloseReason = reason.Length > 300 ? reason[..300] : reason;
        Version++;
    }

    private static string? Cut(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];
}

/// <summary>
/// The running total of a loan's active reservations, one row per facility. Every reservation is added and every
/// release taken off in the same save as the reservation itself, and <see cref="Version"/> is a concurrency token: of
/// two reservations racing for the last of what a loan owes, one save lands and the other re-reads and is cut or held
/// (first to reserve wins, LR-011 M3; GMP-021).
/// <para>
/// The cap is held in the row too (<see cref="CapAmount"/>: what core banking said the loan owed at the last
/// reservation, less what was consumed since), and the database refuses a total above it with a check constraint, so
/// even a writer that skipped this class cannot over-reserve a loan (MIX-R004, MIX-013).
/// </para>
/// </summary>
public class FacilityReservationLedger
{
    public Guid FacilityId { get; private set; }
    public decimal ActiveTotal { get; private set; }
    public int ActiveCount { get; private set; }
    public DateTime? LastChangedAt { get; private set; }
    public int Version { get; private set; }
    /// <summary>The most the active reservations may add up to: the outstanding the last reservation was made against,
    /// less what core banking has since applied from them. The database holds <see cref="ActiveTotal"/> to it.</summary>
    public decimal CapAmount { get; private set; }
    /// <summary>How many reservations the loan has ever accepted: the next one is numbered after it (M3).</summary>
    public int LastSequence { get; private set; }

    private FacilityReservationLedger() { }

    public FacilityReservationLedger(Guid facilityId)
    {
        FacilityId = facilityId;
        Version = 1;
    }

    /// <summary>What is still free to reserve against <paramref name="outstanding"/>: never below zero (MIX-R009).</summary>
    public decimal Available(decimal outstanding) => Math.Max(0m, outstanding - ActiveTotal);

    public Result Add(RepaymentReservation r, DateTime at)
    {
        if (r.FacilityId != FacilityId) return Result.Failure("The reservation is for another loan.");
        if (r.Amount <= 0) return Result.Failure("A reservation is for more than zero.");
        // The cap is what core banking said the loan owed when this reservation was read for.
        if (ActiveTotal + r.Amount > r.OutstandingAtReserve)
            return Result.Failure($"The loan owes {r.OutstandingAtReserve:N2} and {ActiveTotal:N2} is already reserved; {r.Amount:N2} more does not fit.");
        CapAmount = r.OutstandingAtReserve;
        ActiveTotal += r.Amount;
        ActiveCount++;
        LastSequence++;
        r.Number(LastSequence);
        LastChangedAt = at;
        Version++;
        return Result.Success();
    }

    /// <summary>Takes a closed reservation off the total. One consumed by a repayment also lowers the cap, since the loan
    /// now owes that much less.</summary>
    public void Remove(RepaymentReservation r, DateTime at)
    {
        ActiveTotal = Math.Max(0, ActiveTotal - r.Amount);
        ActiveCount = Math.Max(0, ActiveCount - 1);
        if (r.Status == RepaymentReservationStatus.Consumed)
            CapAmount = Math.Max(ActiveTotal, CapAmount - r.Amount);
        LastChangedAt = at;
        Version++;
    }
}

/// <summary>
/// One step in the life of a reservation or an excess-value case (CRMS-LR-011 §12 MixedRepaymentAudit): append-only,
/// never changed, so how every part of a loan's repayment was reserved, posted, cut, refunded or released can be
/// reconstructed afterwards (MIX-030, MIX-R010).
/// </summary>
public class MixedRepaymentAudit
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid FacilityId { get; private set; }
    /// <summary>Reservation or ExcessValueCase.</summary>
    public string EntityType { get; private set; } = string.Empty;
    public Guid EntityId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string? OldValue { get; private set; }
    public string? NewValue { get; private set; }
    public decimal? Amount { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public Guid? ActorUserId { get; private set; }
    public DateTime At { get; private set; }
    public string? CorrelationId { get; private set; }
    public string? Note { get; private set; }

    private MixedRepaymentAudit() { }

    public MixedRepaymentAudit(Guid facilityId, string entityType, Guid entityId, string action, string? oldValue, string? newValue,
        decimal? amount, string actor, Guid? actorUserId, DateTime at, string? correlationId, string? note)
    {
        FacilityId = facilityId;
        EntityType = entityType;
        EntityId = entityId;
        Action = action;
        OldValue = oldValue;
        NewValue = newValue;
        Amount = amount;
        Actor = string.IsNullOrWhiteSpace(actor) ? "CRMS" : actor.Length <= 200 ? actor : actor[..200];
        ActorUserId = actorUserId;
        At = at;
        CorrelationId = correlationId is { Length: > 64 } c ? c[..64] : correlationId;
        Note = note is { Length: > 2000 } n ? n[..2000] : note;
    }

    public const string ReservationEntity = "Reservation";
    public const string ExcessCaseEntity = "ExcessValueCase";
}
