using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Certification;

public enum ShadowComparisonStatus
{
    /// <summary>Recorded; not yet compared with core banking.</summary>
    Pending,
    /// <summary>Core banking holds a transaction for the same loan, amount and date: the CRMS would have posted what core banking holds.</summary>
    Matched,
    /// <summary>Core banking holds a payment in the window, but for a different amount.</summary>
    Differs,
    /// <summary>The window closed with nothing in core banking that matches what the CRMS would have posted.</summary>
    NotInCoreBanking,
}

/// <summary>
/// What the CRMS would have posted while a posting switch was in shadow (CRMS-LR-020 §11 phase 1). Written by the posting
/// orchestrator where it would have raised the instruction, instead of raising it: no instruction exists, no approval is
/// claimed and nothing is sent. The shadow comparison then reads the loan from core banking and records whether core
/// banking holds the same thing. One record per source transaction and type (a unique index), so a repeat is not a second
/// record.
/// </summary>
public class ShadowPostingRecord : AggregateRoot
{
    public string SourceSystem { get; private set; } = string.Empty;
    public string SourceTransactionId { get; private set; } = string.Empty;
    public string TransactionType { get; private set; } = string.Empty;
    public string TypeCode { get; private set; } = string.Empty;
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string? ProductCode { get; private set; }
    public long? CbsLoanId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateOnly ValueDate { get; private set; }
    public Guid? ApprovalRequestId { get; private set; }
    /// <summary>The switches that were in shadow, comma-separated.</summary>
    public string ShadowSwitches { get; private set; } = string.Empty;
    public string Environment { get; private set; } = string.Empty;
    public DateTime RecordedAt { get; private set; }
    public string RecordedByName { get; private set; } = string.Empty;

    public ShadowComparisonStatus Status { get; private set; }
    public long? CbsTransactionId { get; private set; }
    public decimal? CbsAmount { get; private set; }
    public decimal? Difference { get; private set; }
    public DateTime? ComparedAt { get; private set; }
    public string? ComparisonNote { get; private set; }
    public int Revision { get; private set; }

    private ShadowPostingRecord() { }

    public static ShadowPostingRecord Record(string sourceSystem, string sourceTransactionId, string transactionType, string typeCode,
        Guid facilityId, string facilityReference, string programme, string? productCode, long? cbsLoanId, decimal amount, string currency,
        DateOnly valueDate, Guid? approvalRequestId, IEnumerable<string> shadowSwitches, string environment, string recordedBy, DateTime nowUtc)
    {
        var r = new ShadowPostingRecord
        {
            SourceSystem = sourceSystem, SourceTransactionId = sourceTransactionId.Trim(), TransactionType = transactionType, TypeCode = typeCode,
            FacilityId = facilityId, FacilityReference = facilityReference, Programme = programme, ProductCode = productCode, CbsLoanId = cbsLoanId,
            Amount = amount, Currency = currency, ValueDate = valueDate, ApprovalRequestId = approvalRequestId,
            ShadowSwitches = string.Join(",", shadowSwitches.Distinct().OrderBy(s => s, StringComparer.Ordinal)),
            Environment = environment, RecordedAt = nowUtc, RecordedByName = recordedBy, Status = ShadowComparisonStatus.Pending, Revision = 1,
        };
        r.SetAuditInfo(recordedBy, isNew: true);
        return r;
    }

    public bool IsFinal => Status is ShadowComparisonStatus.Matched or ShadowComparisonStatus.NotInCoreBanking;

    public void Compared(ShadowComparisonStatus status, long? cbsTransactionId, decimal? cbsAmount, string note, DateTime nowUtc)
    {
        Status = status;
        CbsTransactionId = cbsTransactionId;
        CbsAmount = cbsAmount;
        Difference = cbsAmount is { } a ? a - Amount : status == ShadowComparisonStatus.NotInCoreBanking ? -Amount : null;
        ComparedAt = nowUtc;
        ComparisonNote = note;
        Revision++;
    }
}
