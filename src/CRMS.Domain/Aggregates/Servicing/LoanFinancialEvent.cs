using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// The CRMS's mirror of one core banking loan transaction (CRMS-LR-005 SL-DB, LR-010). Core banking
/// stays the ledger; this records what it posted, against the facility, so the CRMS can show it,
/// reconcile it and tell the portal once.
/// <para>
/// Append-only. One row per facility, transaction and <see cref="Revision"/>; the database refuses a
/// second row for the same three. Revision 0 is the transaction as first read. When core banking
/// later marks it reversed, a <see cref="LoanFinancialEventType.Reversal"/> row is appended with the
/// split negated; when a replay changes its split, a <see cref="LoanFinancialEventType.RepaymentAdjustment"/>
/// row is appended with the difference. Amounts are never edited, so the rows for one transaction
/// always add up to what core banking holds for it now, and the history of how it got there stays.
/// The only field that changes after insert is <see cref="IsReversed"/> on the original, a flag.
/// </para>
/// </summary>
public class LoanFinancialEvent : AggregateRoot
{
    public Guid FacilityId { get; private set; }
    public FinancialEventSource SourceSystem { get; private set; }
    public long CbsTransactionId { get; private set; }
    public int Revision { get; private set; }
    /// <summary>Core banking's transaction type id. Copied onto reversal and adjustment rows, so a
    /// reversal of a repayment still counts against repayments.</summary>
    public int CbsTypeId { get; private set; }
    public string? CbsTypeCode { get; private set; }
    public LoanFinancialEventType EventType { get; private set; }

    public decimal Amount { get; private set; }
    public decimal PrincipalPortion { get; private set; }
    public decimal InterestPortion { get; private set; }
    public decimal FeePortion { get; private set; }
    public decimal PenaltyPortion { get; private set; }
    public decimal OverpaymentPortion { get; private set; }
    /// <summary>Core banking's outstanding principal after this transaction, as it reported it when
    /// this row was written.</summary>
    public decimal? OutstandingAfter { get; private set; }
    public string Currency { get; private set; } = "NGN";

    public DateOnly ValueDate { get; private set; }
    public DateOnly? PostingDate { get; private set; }
    public string? ExternalId { get; private set; }
    public string? PaymentType { get; private set; }
    public string? ReceiptNumber { get; private set; }
    public RepaymentChannel Channel { get; private set; }

    /// <summary>On a revision-0 row: core banking has marked the transaction reversed. The reversal itself
    /// is its own row.</summary>
    public bool IsReversed { get; private set; }
    /// <summary>On a Reversal or RepaymentAdjustment row: the revision-0 row it compensates.</summary>
    public Guid? RelatesToEventId { get; private set; }

    public FinancialConfirmationStatus ConfirmationStatus { get; private set; }
    /// <summary>When the CRMS first read it from core banking.</summary>
    public DateTime FirstSeenAt { get; private set; }
    /// <summary>The read that found it: the reconciliation run, or a staff refresh.</summary>
    public string? CorrelationId { get; private set; }

    private LoanFinancialEvent() { }

    /// <summary>The transaction as core banking first showed it.</summary>
    public static LoanFinancialEvent FromCoreBanking(
        Guid facilityId, long cbsTransactionId, int cbsTypeId, string? cbsTypeCode, LoanFinancialEventType eventType,
        decimal amount, decimal principal, decimal interest, decimal fees, decimal penalties, decimal overpayment,
        decimal? outstandingAfter, string currency, DateOnly valueDate, DateOnly? postingDate, string? externalId,
        string? paymentType, string? receiptNumber, RepaymentChannel channel, bool reversed, DateTime seenAt, string? correlationId)
        => new()
        {
            FacilityId = facilityId,
            SourceSystem = FinancialEventSource.CoreBanking,
            CbsTransactionId = cbsTransactionId,
            Revision = 0,
            CbsTypeId = cbsTypeId,
            CbsTypeCode = cbsTypeCode,
            EventType = eventType,
            Amount = amount,
            PrincipalPortion = principal,
            InterestPortion = interest,
            FeePortion = fees,
            PenaltyPortion = penalties,
            OverpaymentPortion = overpayment,
            OutstandingAfter = outstandingAfter,
            Currency = string.IsNullOrWhiteSpace(currency) ? "NGN" : currency.Trim().ToUpperInvariant(),
            ValueDate = valueDate,
            PostingDate = postingDate,
            ExternalId = Trim(externalId),
            PaymentType = Trim(paymentType),
            ReceiptNumber = Trim(receiptNumber),
            Channel = channel,
            IsReversed = reversed,
            ConfirmationStatus = FinancialConfirmationStatus.Posted,
            FirstSeenAt = seenAt,
            CorrelationId = correlationId,
        };

    /// <summary>
    /// The compensating row for a transaction core banking has now marked reversed: the net split held
    /// so far, negated, so the transaction's rows add up to nothing. Flags the original as reversed.
    /// </summary>
    public LoanFinancialEvent AppendReversal(int revision, LoanFinancialEventSplit netSoFar, DateTime seenAt, string? correlationId)
    {
        if (Revision != 0)
            throw new InvalidOperationException("Only the original row of a transaction can be reversed.");
        IsReversed = true;
        return Derived(LoanFinancialEventType.Reversal, revision, netSoFar.Negate(), seenAt, correlationId, reversed: true);
    }

    /// <summary>
    /// The difference between the split core banking reports now and the net held so far, after core
    /// banking replayed the loan (a backdated payment or an undo of an earlier one).
    /// </summary>
    public LoanFinancialEvent AppendAdjustment(int revision, LoanFinancialEventSplit delta, decimal? outstandingAfter, DateTime seenAt, string? correlationId)
    {
        if (Revision != 0)
            throw new InvalidOperationException("Only the original row of a transaction can be adjusted.");
        var row = Derived(LoanFinancialEventType.RepaymentAdjustment, revision, delta, seenAt, correlationId, reversed: false);
        row.OutstandingAfter = outstandingAfter;
        return row;
    }

    public LoanFinancialEventSplit Split => new(Amount, PrincipalPortion, InterestPortion, FeePortion, PenaltyPortion, OverpaymentPortion);

    /// <summary>A rule found a better channel after insert (a standing-instruction run matching an
    /// unattributed repayment). Only Unknown is ever replaced.</summary>
    public void AttributeChannel(RepaymentChannel channel)
    {
        if (Channel == RepaymentChannel.Unknown && channel != RepaymentChannel.Unknown)
            Channel = channel;
    }

    private LoanFinancialEvent Derived(LoanFinancialEventType type, int revision, LoanFinancialEventSplit split, DateTime seenAt,
        string? correlationId, bool reversed) => new()
    {
        FacilityId = FacilityId,
        SourceSystem = SourceSystem,
        CbsTransactionId = CbsTransactionId,
        Revision = revision,
        CbsTypeId = CbsTypeId,
        CbsTypeCode = CbsTypeCode,
        EventType = type,
        Amount = split.Amount,
        PrincipalPortion = split.Principal,
        InterestPortion = split.Interest,
        FeePortion = split.Fees,
        PenaltyPortion = split.Penalties,
        OverpaymentPortion = split.Overpayment,
        OutstandingAfter = null,
        Currency = Currency,
        ValueDate = ValueDate,
        PostingDate = PostingDate,
        ExternalId = ExternalId,
        PaymentType = PaymentType,
        ReceiptNumber = ReceiptNumber,
        Channel = Channel,
        IsReversed = reversed,
        RelatesToEventId = Id,
        ConfirmationStatus = FinancialConfirmationStatus.Posted,
        FirstSeenAt = seenAt,
        CorrelationId = correlationId,
    };

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>An amount and how core banking split it.</summary>
public readonly record struct LoanFinancialEventSplit(
    decimal Amount, decimal Principal, decimal Interest, decimal Fees, decimal Penalties, decimal Overpayment)
{
    public static readonly LoanFinancialEventSplit Zero = new(0, 0, 0, 0, 0, 0);

    public LoanFinancialEventSplit Negate() => new(-Amount, -Principal, -Interest, -Fees, -Penalties, -Overpayment);

    public static LoanFinancialEventSplit operator +(LoanFinancialEventSplit a, LoanFinancialEventSplit b) =>
        new(a.Amount + b.Amount, a.Principal + b.Principal, a.Interest + b.Interest, a.Fees + b.Fees,
            a.Penalties + b.Penalties, a.Overpayment + b.Overpayment);

    public static LoanFinancialEventSplit operator -(LoanFinancialEventSplit a, LoanFinancialEventSplit b) => a + b.Negate();

    public bool IsZero => Amount == 0 && Principal == 0 && Interest == 0 && Fees == 0 && Penalties == 0 && Overpayment == 0;

    /// <summary>What the payment settled: everything but the overpayment.</summary>
    public decimal Applied => Amount - Overpayment;
}
