using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Cash;

/// <summary>What a statement file says about one movement on the collection account.</summary>
public sealed record CashStatementLineData(
    string LineReference,
    DateOnly ValueDate,
    DateOnly? PostingDate,
    decimal Amount,
    CashLineDirection Direction,
    string Currency,
    string? PayerAccountNumber,
    string? PayerName,
    string? PayerBankCode,
    string? VirtualAccountNumber,
    string? PaymentReference,
    string? Narration,
    string? ReturnOfReference,
    CashLineChannel Channel);

/// <summary>
/// One movement on an approved collection account, as the bank's statement gave it (CRMS-LR-010 §5). The row is the
/// CRMS's receipt record: it keeps every identifier the issue asks for, how and to what it was matched, the
/// approval and the posting instruction that carry it to core banking, and what the three-way reconciliation found.
/// <para>
/// Unique on bank, account, line reference, value date and amount: the same bank line read again from any file is
/// the same row (CS-IDEM, CT-07). Amounts never change once read; for a credit put forward for posting,
/// <see cref="Amount"/> = <see cref="AppliedAmount"/> + <see cref="UnappliedAmount"/> (CS-ALLOC).
/// </para>
/// </summary>
public class CashStatementLine : AggregateRoot
{
    public Guid ImportId { get; private set; }
    public Guid CollectionAccountId { get; private set; }
    public string BankCode { get; private set; } = string.Empty;
    public string AccountNumber { get; private set; } = string.Empty;
    public int Sequence { get; private set; }
    public string LineReference { get; private set; } = string.Empty;
    public DateOnly ValueDate { get; private set; }
    public DateOnly? PostingDate { get; private set; }
    public decimal Amount { get; private set; }
    public CashLineDirection Direction { get; private set; }
    public string Currency { get; private set; } = "NGN";
    /// <summary>Held in full for matching; masked in every answer and log.</summary>
    public string? PayerAccountNumber { get; private set; }
    public string? PayerName { get; private set; }
    public string? PayerBankCode { get; private set; }
    public string? VirtualAccountNumber { get; private set; }
    public string? PaymentReference { get; private set; }
    public string? Narration { get; private set; }
    public string? ReturnOfReference { get; private set; }
    public CashLineChannel Channel { get; private set; }
    /// <summary>The statement came from the bank for an approved account: the bank confirms the movement.</summary>
    public bool BankConfirmed { get; private set; }

    public CashLineStatus Status { get; private set; }
    public Guid? FacilityId { get; private set; }
    public string? FacilityReference { get; private set; }
    public CashMatchMethod? MatchMethod { get; private set; }
    public string? MatchDetail { get; private set; }
    public DateTime? MatchedAt { get; private set; }
    public Guid? MatchedByUserId { get; private set; }
    public string? MatchedByName { get; private set; }
    /// <summary>The payment notice that pointed at this line, if any. It never decided the match.</summary>
    public Guid? PaymentNoticeId { get; private set; }

    public decimal? AppliedAmount { get; private set; }
    public decimal? UnappliedAmount { get; private set; }
    /// <summary>The per-loan repayment reservation (CRMS-LR-011's ledger, shared by every channel) this bank credit backs.
    /// Unique: one bank credit, one reservation.</summary>
    public Guid? ReservationId { get; private set; }
    public Guid? ApprovalRequestId { get; private set; }
    public string? ApprovalReference { get; private set; }
    public Guid? PostingInstructionId { get; private set; }
    /// <summary>The externalId the posting carries to core banking.</summary>
    public string? PostingReference { get; private set; }
    public Guid? SuspenseItemId { get; private set; }
    /// <summary>The suspense item holding the part not applied (CT-06).</summary>
    public Guid? ExcessSuspenseItemId { get; private set; }

    /// <summary>On a returned credit: the debit line that took it back. On a return debit: the credit it returns.</summary>
    public Guid? RelatedLineId { get; private set; }
    public CashLineStatus? StatusBeforeReturn { get; private set; }
    /// <summary>The four-stage Reversal approval asked for a posted receipt the bank took back, and the reversal posting it became.</summary>
    public Guid? ReversalApprovalRequestId { get; private set; }
    public Guid? ReversalInstructionId { get; private set; }

    public CashReconciliationState ReconciliationState { get; private set; }
    public DateTime? ReconciliationCheckedAt { get; private set; }
    public string? ReconciliationDetail { get; private set; }

    public DateTime ReceivedAt { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public int Revision { get; private set; }

    private CashStatementLine() { }

    public static CashStatementLine Read(CashStatementImport import, int sequence, CashStatementLineData d, DateTime at) => new()
    {
        ImportId = import.Id,
        CollectionAccountId = import.CollectionAccountId,
        BankCode = import.BankCode,
        AccountNumber = import.AccountNumber,
        Sequence = sequence,
        LineReference = Cut(d.LineReference.Trim(), 64),
        ValueDate = d.ValueDate,
        PostingDate = d.PostingDate,
        Amount = decimal.Round(d.Amount, 2),
        Direction = d.Direction,
        Currency = (string.IsNullOrWhiteSpace(d.Currency) ? import.Currency : d.Currency).Trim().ToUpperInvariant(),
        PayerAccountNumber = Clean(d.PayerAccountNumber, 34),
        PayerName = Clean(d.PayerName, 200),
        PayerBankCode = Clean(d.PayerBankCode, 20),
        VirtualAccountNumber = Clean(d.VirtualAccountNumber, 34),
        PaymentReference = Clean(d.PaymentReference, 100),
        Narration = Clean(d.Narration, 500),
        ReturnOfReference = Clean(d.ReturnOfReference, 64),
        Channel = d.Channel,
        BankConfirmed = true,
        Status = d.Direction == CashLineDirection.Credit ? CashLineStatus.Received : CashLineStatus.NotARepayment,
        ReconciliationState = CashReconciliationState.NotChecked,
        ReceivedAt = at,
        CorrelationId = import.CorrelationId,
        Revision = 1,
    };

    /// <summary>The identity the database holds unique: bank, account, the bank's line reference, value date, amount.</summary>
    public string IdentityKey => IdentityOf(BankCode, AccountNumber, LineReference, ValueDate, Amount);

    public static string IdentityOf(string bank, string account, string reference, DateOnly valueDate, decimal amount) =>
        $"{bank}|{account}|{reference.Trim()}|{valueDate:yyyy-MM-dd}|{decimal.Round(amount, 2):0.00}";

    public bool IsCredit => Direction == CashLineDirection.Credit;

    public string? PayerAccountMasked => Mask(PayerAccountNumber);

    // ── Matching ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Matched by the CRMS's rules (virtual account, payment reference, payer account).</summary>
    public Result Match(Guid facilityId, string facilityReference, CashMatchMethod method, string detail, Guid? noticeId, DateTime at)
    {
        if (!IsCredit) return Result.Failure("Only money received can be matched to a loan.");
        if (Status != CashLineStatus.Received)
            return Result.Failure($"This receipt is {Status}; it was already dealt with.");
        if (method == CashMatchMethod.Manual)
            return Result.Failure("A manual match goes through suspense and two people.");
        FacilityId = facilityId;
        FacilityReference = facilityReference;
        MatchMethod = method;
        MatchDetail = Cut(detail, 300);
        MatchedAt = at;
        PaymentNoticeId = noticeId ?? PaymentNoticeId;
        Status = CashLineStatus.Matched;
        Revision++;
        return Result.Success();
    }

    /// <summary>A payment notice lined up with this line (C1): kept as a hint for the person matching, never a match.</summary>
    public void NoteNotice(Guid noticeId)
    {
        if (PaymentNoticeId is null)
        {
            PaymentNoticeId = noticeId;
            Revision++;
        }
    }

    /// <summary>
    /// The match and the amount are put forward for the two-person approval. <paramref name="applied"/> is what the
    /// loan's repayment reservation took (what core banking says it owes now, less what other repayments reserved
    /// first); the rest is not applied and is held in suspense.
    /// </summary>
    public Result PutForward(Guid approvalId, string approvalReference, Guid reservationId, decimal applied, DateTime at)
    {
        var split = Split(reservationId, applied);
        if (split.IsFailure) return split;
        ApprovalRequestId = approvalId;
        ApprovalReference = approvalReference;
        Status = CashLineStatus.AwaitingApproval;
        Revision++;
        return Result.Success();
    }

    /// <summary>The credit is the cash component of a mixed repayment (CRMS-LR-011): reserved on the loan, then carried by
    /// the mixed repayment's own approval and posting.</summary>
    public Result ReserveForMixed(Guid reservationId, decimal applied, DateTime at)
    {
        var split = Split(reservationId, applied);
        if (split.IsFailure) return split;
        Status = CashLineStatus.ReservedForMixed;
        Revision++;
        return Result.Success();
    }

    /// <summary>Whether this is a matched credit no reservation holds yet: the only kind a repayment may be made from.</summary>
    public bool IsMatchedAndUnreserved => IsCredit && Status == CashLineStatus.Matched && ReservationId is null;

    private Result Split(Guid reservationId, decimal applied)
    {
        if (!IsMatchedAndUnreserved)
            return Result.Failure($"This receipt is {Status}{(ReservationId is null ? "" : ", already reserved")}; only a matched, unreserved receipt can be applied.");
        if (reservationId == Guid.Empty) return Result.Failure("The receipt must be reserved on the loan first.");
        if (applied <= 0) return Result.Failure("Nothing of this receipt can be applied to the loan.");
        if (applied > Amount) return Result.Failure("More than the receipt cannot be applied.");
        ReservationId = reservationId;
        AppliedAmount = decimal.Round(applied, 2);
        UnappliedAmount = Amount - AppliedAmount;
        return Result.Success();
    }

    /// <summary>The mixed repayment's posting that carries this credit, once the reservation names it.</summary>
    public void LinkPosting(Guid instructionId, string externalId)
    {
        if (PostingInstructionId == instructionId) return;
        PostingInstructionId ??= instructionId;
        PostingReference ??= externalId;
        Revision++;
    }

    public Result RaisePosting(Guid instructionId, string externalId, DateTime at)
    {
        if (Status != CashLineStatus.AwaitingApproval)
            return Result.Failure($"This receipt is {Status}; it has no approved match to post.");
        PostingInstructionId = instructionId;
        PostingReference = externalId;
        Status = CashLineStatus.PostingRaised;
        Revision++;
        return Result.Success();
    }

    public void HoldExcess(Guid suspenseItemId)
    {
        ExcessSuspenseItemId = suspenseItemId;
        Revision++;
    }

    /// <summary>To suspense. The whole receipt waits for a person; nothing of it reaches a loan from here without two people.</summary>
    public Result ToSuspense(Guid suspenseItemId, DateTime at)
    {
        if (!IsCredit) return Result.Failure("Only money received is held in suspense.");
        if (Status is not (CashLineStatus.Received or CashLineStatus.Matched or CashLineStatus.AwaitingApproval or CashLineStatus.ReservedForMixed))
            return Result.Failure($"This receipt is {Status}; it cannot go to suspense now.");
        SuspenseItemId = suspenseItemId;
        Status = CashLineStatus.Suspense;
        // A rejected match keeps who it was matched to in the history, but applies nothing.
        AppliedAmount = 0m;
        UnappliedAmount = Amount;
        Revision++;
        return Result.Success();
    }

    // ── Returns and chargebacks ──────────────────────────────────────────────────────────────

    /// <summary>The bank took this credit back (<paramref name="debitLineId"/>). Nothing is reversed here: a posted
    /// receipt is reversed only through its own four-stage approval.</summary>
    public Result MarkReturned(Guid debitLineId, DateTime at)
    {
        if (!IsCredit) return Result.Failure("Only a credit can be returned.");
        if (Status == CashLineStatus.Returned) return Result.Failure("This receipt was already returned.");
        StatusBeforeReturn = Status;
        RelatedLineId = debitLineId;
        Status = CashLineStatus.Returned;
        Revision++;
        return Result.Success();
    }

    /// <summary>A posted receipt the bank took back: its reversal is asked for through its own approval, never made by itself.</summary>
    public Result RequestReversal(Guid approvalId)
    {
        if (Status != CashLineStatus.Returned || StatusBeforeReturn != CashLineStatus.PostingRaised || PostingInstructionId is null)
            return Result.Failure("Only a receipt that was posted to a loan and then returned by the bank is reversed.");
        if (ReversalApprovalRequestId is not null)
            return Result.Failure("A reversal was already asked for this receipt.");
        ReversalApprovalRequestId = approvalId;
        Revision++;
        return Result.Success();
    }

    /// <summary>The reversal approval was rejected or cancelled: a new one may be asked for.</summary>
    public void ReversalWithdrawn()
    {
        if (ReversalInstructionId is not null) return;
        ReversalApprovalRequestId = null;
        Revision++;
    }

    public void ReversalRaised(Guid instructionId)
    {
        ReversalInstructionId = instructionId;
        Revision++;
    }

    public void MarkReturnOf(Guid creditLineId)
    {
        RelatedLineId = creditLineId;
        Status = CashLineStatus.ReturnOfCredit;
        Revision++;
    }

    public void RecordReconciliation(CashReconciliationState state, string? detail, DateTime at)
    {
        if (ReconciliationState == state && ReconciliationDetail == detail)
        {
            ReconciliationCheckedAt = at;
            return;
        }
        ReconciliationState = state;
        ReconciliationDetail = detail is null ? null : Cut(detail, 1000);
        ReconciliationCheckedAt = at;
        Revision++;
    }

    /// <summary>CS-ALLOC: once split, confirmed = applied + unapplied, in the receipt's own currency.</summary>
    public bool AllocationAddsUp => AppliedAmount is null || AppliedAmount + UnappliedAmount == Amount;

    public static string? Mask(string? account)
    {
        if (string.IsNullOrWhiteSpace(account)) return null;
        var a = account.Trim();
        return a.Length <= 4 ? new string('*', a.Length) : new string('*', a.Length - 4) + a[^4..];
    }

    private static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        return v.Length > max ? v[..max] : v;
    }

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}
