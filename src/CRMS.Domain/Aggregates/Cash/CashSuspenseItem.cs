using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Cash;

/// <summary>
/// Money on a collection account the CRMS will not apply to a loan by itself (CRMS-LR-010 §10, CS-SUSP): unidentified,
/// ambiguous, in another currency, for a loan that cannot take it, disputed, the part of a receipt above what the loan
/// owed, or a match two people turned down. The money stays in BOA's own suspense ledger; this is the CRMS's queue of it.
/// <para>
/// Nothing leaves it without two people: identifying the borrower is a manual match (IC maker and IC checker), any
/// other move to a loan is a suspense allocation (all four stages), and a release to BOA operations (a refund to the
/// payer or a return to sender, paid by the bank outside the loan) is asked by one person and confirmed by another.
/// Every step is an appended <see cref="CashSuspenseAction"/>; amounts are never edited, and what is still held is
/// always <see cref="Amount"/> less what was allocated, released or is reserved by an open request.
/// </para>
/// </summary>
public class CashSuspenseItem : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    public Guid LineId { get; private set; }
    public string BankCode { get; private set; } = string.Empty;
    public string CollectionAccountNumber { get; private set; } = string.Empty;
    public string BankReference { get; private set; } = string.Empty;
    public DateOnly ValueDate { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public CashSuspenseReason Reason { get; private set; }
    public string ReasonDetail { get; private set; } = string.Empty;
    public string Owner { get; private set; } = DefaultOwner;
    /// <summary>The facility the money is known to belong to (an excess, a loan that could not take it), if any.</summary>
    public Guid? FacilityId { get; private set; }
    public string? FacilityReference { get; private set; }
    public CashSuspenseStatus Status { get; private set; }

    public decimal AllocatedAmount { get; private set; }
    public decimal ReleasedAmount { get; private set; }
    /// <summary>Reserved by the open allocation or release request.</summary>
    public decimal PendingAmount { get; private set; }
    public int AllocationCount { get; private set; }
    public Guid? PendingApprovalRequestId { get; private set; }
    public string? PendingApprovalReference { get; private set; }
    public Guid? PendingFacilityId { get; private set; }
    public string? PendingFacilityReference { get; private set; }
    /// <summary>The source id the open allocation's approval and posting carry: CASH-SUS-{item}-{n}.</summary>
    public string? PendingSourceId { get; private set; }
    public Guid? PendingInstructionId { get; private set; }
    /// <summary>The repayment reservation (the per-loan ledger every channel shares) holding room on the loan for the open allocation.</summary>
    public Guid? PendingReservationId { get; private set; }
    public Guid? ReleaseRequestedByUserId { get; private set; }
    public string? ReleaseRequestedBy { get; private set; }
    public string? ReleaseNote { get; private set; }

    public string? ResolutionReference { get; private set; }
    public string? ResolutionDecision { get; private set; }
    public DateTime ReceivedAt { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public int Revision { get; private set; }

    public const string DefaultOwner = "Collections reconciliation";

    private readonly List<CashSuspenseAction> _actions = [];
    public IReadOnlyCollection<CashSuspenseAction> Actions => _actions.AsReadOnly();

    private CashSuspenseItem() { }

    public decimal Remaining => Amount - AllocatedAmount - ReleasedAmount - PendingAmount;

    /// <summary>An item a manual match settles (the borrower is not known yet), rather than a suspense allocation.</summary>
    public bool NeedsIdentification => Reason is CashSuspenseReason.Unidentified or CashSuspenseReason.Ambiguous;

    public static CashSuspenseItem Open(CashStatementLine line, decimal amount, CashSuspenseReason reason, string detail, Guid? facilityId,
        string? facilityReference, DateTime at)
    {
        var item = new CashSuspenseItem
        {
            Reference = $"SUS-{at:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
            LineId = line.Id,
            BankCode = line.BankCode,
            CollectionAccountNumber = line.AccountNumber,
            BankReference = line.LineReference,
            ValueDate = line.ValueDate,
            Amount = amount,
            Currency = line.Currency,
            Reason = reason,
            ReasonDetail = Cut(detail, 500),
            FacilityId = facilityId,
            FacilityReference = facilityReference,
            Status = CashSuspenseStatus.Open,
            ReceivedAt = line.ReceivedAt,
            Revision = 1,
        };
        item.Add(CashSuspenseActionType.Opened, amount, null, null, null, "Collections reconciliation", $"{reason}: {detail}", at);
        return item;
    }

    public Result AssignOwner(string owner, Guid userId, string userName, DateTime at)
    {
        if (string.IsNullOrWhiteSpace(owner)) return Result.Failure("Name the owner.");
        Owner = Cut(owner.Trim(), 100);
        Revision++;
        Add(CashSuspenseActionType.OwnerAssigned, null, null, null, userId, userName, $"Owner: {Owner}", at);
        return Result.Success();
    }

    /// <summary>One person asks for part or all of the money to go to a loan; the approval (raised by the caller) decides.</summary>
    public Result RequestAllocation(Guid facilityId, string facilityReference, decimal amount, Guid approvalId, string approvalReference,
        Guid userId, string userName, string note, DateTime at)
    {
        var refused = CheckRequest(amount, userId, note);
        if (refused is not null) return Result.Failure(refused);
        PendingAmount = decimal.Round(amount, 2);
        PendingApprovalRequestId = approvalId;
        PendingApprovalReference = approvalReference;
        PendingFacilityId = facilityId;
        PendingFacilityReference = facilityReference;
        Status = CashSuspenseStatus.AllocationPending;
        Revision++;
        Add(CashSuspenseActionType.AllocationRequested, PendingAmount, facilityId, approvalReference, userId, userName,
            $"To {facilityReference}: {note.Trim()}", at);
        return Result.Success();
    }

    /// <summary>Counts a new allocation attempt and gives the source id its reservation, approval and posting carry. Each attempt
    /// has its own, so one that is refused or withdrawn never blocks the next.</summary>
    public string BeginAllocation()
    {
        AllocationCount++;
        Revision++;
        return SourceIdOf(Id, AllocationCount);
    }

    /// <summary>The source id the next allocation's approval and posting will carry.</summary>
    public string NextSourceId() => SourceIdOf(Id, AllocationCount + 1);

    public static string SourceIdOf(Guid itemId, int n) => $"CASH-SUS-{itemId:N}-{n}";

    public void SetPendingSource(string sourceId, Guid? reservationId = null)
    {
        PendingSourceId = sourceId;
        PendingReservationId = reservationId;
    }

    /// <summary>The approved allocation was raised as a posting instruction. The money counts as allocated from here;
    /// whether core banking took it is the instruction's (and the reconciliation's) to say.</summary>
    public Result AllocationRaised(Guid instructionId, string externalId, string actor, DateTime at)
    {
        if (Status != CashSuspenseStatus.AllocationPending)
            return Result.Failure("No allocation is waiting on this item.");
        PendingInstructionId = instructionId;
        AllocatedAmount += PendingAmount;
        Add(CashSuspenseActionType.AllocationPosted, PendingAmount, PendingFacilityId, externalId, null, actor,
            $"Raised as posting {externalId} to {PendingFacilityReference}.", at);
        ResolutionReference = externalId;
        ResolutionDecision = $"Allocated {Currency} {AllocatedAmount:N2} to {PendingFacilityReference}";
        PendingAmount = 0;
        PendingApprovalRequestId = null;
        PendingApprovalReference = null;
        PendingSourceId = null;
        Status = Remaining == 0 ? CashSuspenseStatus.Resolved : CashSuspenseStatus.Open;
        if (Status == CashSuspenseStatus.Resolved) ResolvedAt = at;
        Revision++;
        return Result.Success();
    }

    /// <summary>The approval was rejected or cancelled, or the posting was never made: the reservation goes back.</summary>
    public Result WithdrawAllocation(string why, string actor, DateTime at)
    {
        if (Status != CashSuspenseStatus.AllocationPending)
            return Result.Failure("No allocation is waiting on this item.");
        Add(CashSuspenseActionType.AllocationWithdrawn, PendingAmount, PendingFacilityId, PendingApprovalReference, null, actor, why, at);
        PendingAmount = 0;
        PendingApprovalRequestId = null;
        PendingApprovalReference = null;
        PendingFacilityId = null;
        PendingFacilityReference = null;
        PendingSourceId = null;
        PendingReservationId = null;
        Status = CashSuspenseStatus.Open;
        Revision++;
        return Result.Success();
    }

    /// <summary>One person asks for the money to be handed to BOA operations to refund or return; a second confirms.</summary>
    public Result RequestRelease(decimal amount, Guid userId, string userName, string note, DateTime at)
    {
        var refused = CheckRequest(amount, userId, note);
        if (refused is not null) return Result.Failure(refused);
        PendingAmount = decimal.Round(amount, 2);
        ReleaseRequestedByUserId = userId;
        ReleaseRequestedBy = Cut(userName, 200);
        ReleaseNote = Cut(note.Trim(), 1000);
        Status = CashSuspenseStatus.ReleasePending;
        Revision++;
        Add(CashSuspenseActionType.ReleaseRequested, PendingAmount, null, null, userId, userName, note.Trim(), at);
        return Result.Success();
    }

    /// <summary>The second person, never the one who asked. Confirming needs the bank's reference for the refund or return.</summary>
    public Result DecideRelease(bool confirm, Guid userId, string userName, string? bankReference, string? note, DateTime at)
    {
        if (Status != CashSuspenseStatus.ReleasePending) return Result.Failure("No release is waiting on this item.");
        if (userId == Guid.Empty) return Result.Failure("Sign in again to decide.");
        if (userId == ReleaseRequestedByUserId)
            return Result.Failure("You asked for this release, so a different person must confirm or reject it.");
        if (confirm && string.IsNullOrWhiteSpace(bankReference))
            return Result.Failure("Give the bank's reference for the refund or return.");
        if (!confirm && string.IsNullOrWhiteSpace(note))
            return Result.Failure("Give the reason for rejecting the release.");
        if (confirm)
        {
            ReleasedAmount += PendingAmount;
            ResolutionReference = Cut(bankReference!.Trim(), 100);
            ResolutionDecision = $"Released {Currency} {PendingAmount:N2} to BOA operations: {ReleaseNote}";
            Add(CashSuspenseActionType.ReleaseConfirmed, PendingAmount, null, ResolutionReference, userId, userName, note, at);
        }
        else
            Add(CashSuspenseActionType.ReleaseRejected, PendingAmount, null, null, userId, userName, note, at);
        PendingAmount = 0;
        ReleaseRequestedByUserId = null;
        ReleaseRequestedBy = null;
        ReleaseNote = null;
        Status = confirm && Remaining == 0 ? CashSuspenseStatus.Resolved : CashSuspenseStatus.Open;
        if (Status == CashSuspenseStatus.Resolved) ResolvedAt = at;
        Revision++;
        return Result.Success();
    }

    public void AddNote(Guid userId, string userName, string note, DateTime at)
    {
        Add(CashSuspenseActionType.Note, null, null, null, userId, userName, note, at);
        Revision++;
    }

    private string? CheckRequest(decimal amount, Guid userId, string note)
    {
        if (Status != CashSuspenseStatus.Open) return $"This item is {Status}; finish the open request first.";
        if (userId == Guid.Empty) return "Sign in again.";
        if (amount <= 0) return "The amount must be more than zero.";
        if (decimal.Round(amount, 2) > Remaining) return $"Only {Currency} {Remaining:N2} is held on this item.";
        if (string.IsNullOrWhiteSpace(note)) return "Say why; the note is kept with the item.";
        return null;
    }

    private void Add(CashSuspenseActionType type, decimal? amount, Guid? facilityId, string? reference, Guid? userId, string actor, string? note, DateTime at) =>
        _actions.Add(new CashSuspenseAction(Id, _actions.Count + 1, type, amount, facilityId, reference, userId, actor, note, at));

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>One step in a suspense item's life. Append-only: appended to a loaded item, so it is in the
/// Modified-to-Added flip of the database context.</summary>
public class CashSuspenseAction : Entity
{
    public Guid SuspenseItemId { get; private set; }
    public int Sequence { get; private set; }
    public CashSuspenseActionType Action { get; private set; }
    public decimal? Amount { get; private set; }
    public Guid? FacilityId { get; private set; }
    public string? Reference { get; private set; }
    public Guid? UserId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public string? Note { get; private set; }
    public DateTime At { get; private set; }

    private CashSuspenseAction() { }

    internal CashSuspenseAction(Guid itemId, int sequence, CashSuspenseActionType action, decimal? amount, Guid? facilityId, string? reference,
        Guid? userId, string actor, string? note, DateTime at)
    {
        SuspenseItemId = itemId;
        Sequence = sequence;
        Action = action;
        Amount = amount;
        FacilityId = facilityId;
        Reference = reference is null ? null : reference.Length > 100 ? reference[..100] : reference;
        UserId = userId;
        Actor = actor.Length > 200 ? actor[..200] : actor;
        Note = note is null ? null : note.Length > 1000 ? note[..1000] : note;
        At = at;
    }
}
