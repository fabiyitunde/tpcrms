using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// A nightly standing-instruction debit that core banking tried and did not take (CRMS-LR-010
/// CS-FAILED, CT-02): the debit is all or nothing, so an account short of the full amount pays
/// nothing that night. It never changes a balance; it is shown to staff and sent to the portal.
/// Append-only, one row per core banking history entry (<see cref="HistoryKey"/>, unique).
/// </summary>
public class ServicingDebitFailure : AggregateRoot
{
    public Guid FacilityId { get; private set; }
    public long CbsLoanId { get; private set; }
    public long StandingInstructionId { get; private set; }
    /// <summary>Core banking gives the history row no id, so the instruction, day, outcome and amount
    /// stand in for one.</summary>
    public string HistoryKey { get; private set; } = string.Empty;
    public DateOnly ExecutionDate { get; private set; }
    public decimal AmountDue { get; private set; }
    public string? FromAccountNumberMasked { get; private set; }
    public string? Reason { get; private set; }
    public DateTime FirstSeenAt { get; private set; }
    public string? CorrelationId { get; private set; }

    private ServicingDebitFailure() { }

    public static ServicingDebitFailure Record(Guid facilityId, long cbsLoanId, long standingInstructionId, string historyKey,
        DateOnly executionDate, decimal amountDue, string? fromAccountNumber, string? reason, DateTime seenAt, string? correlationId) => new()
    {
        FacilityId = facilityId,
        CbsLoanId = cbsLoanId,
        StandingInstructionId = standingInstructionId,
        HistoryKey = historyKey,
        ExecutionDate = executionDate,
        AmountDue = amountDue,
        FromAccountNumberMasked = CreditFacility.Mask(fromAccountNumber),
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Length > 1000 ? reason[..1000] : reason.Trim(),
        FirstSeenAt = seenAt,
        CorrelationId = correlationId,
    };
}
