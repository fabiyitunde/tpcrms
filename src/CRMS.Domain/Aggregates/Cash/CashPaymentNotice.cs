using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Cash;

/// <summary>
/// A borrower's "I paid" notice sent through the portal (C1, Dec 5). Non-binding: it is recorded unverified, never
/// changes a balance, is never a repayment and never decides a match. It only helps the person matching, by pointing
/// at the statement line that carries the bank reference it names. Unique on the portal's own notice id, so a notice
/// sent twice is one row.
/// </summary>
public class CashPaymentNotice : AggregateRoot
{
    public string PortalNoticeId { get; private set; } = string.Empty;
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string CaseReference { get; private set; } = string.Empty;
    public string FacId { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateOnly PaidOn { get; private set; }
    public string? BankReference { get; private set; }
    public string? PayerAccountNumber { get; private set; }
    public string? Channel { get; private set; }
    public string? Note { get; private set; }
    public CashPaymentNoticeStatus Status { get; private set; }
    public Guid? LineId { get; private set; }
    public DateTime ReceivedAt { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;

    private CashPaymentNotice() { }

    public static Result<CashPaymentNotice> Record(string portalNoticeId, Guid facilityId, string facilityReference, string caseReference,
        string facId, decimal amount, string currency, DateOnly paidOn, string? bankReference, string? payerAccount, string? channel,
        string? note, DateTime at, string correlationId)
    {
        if (string.IsNullOrWhiteSpace(portalNoticeId)) return Result.Failure<CashPaymentNotice>("noticeId is required.");
        if (portalNoticeId.Trim().Length > 64) return Result.Failure<CashPaymentNotice>("noticeId is longer than 64 characters.");
        if (amount <= 0) return Result.Failure<CashPaymentNotice>("amount must be more than zero.");
        if (decimal.Round(amount, 2) != amount) return Result.Failure<CashPaymentNotice>("amount has more than two decimal places.");
        if (string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3) return Result.Failure<CashPaymentNotice>("currency must be a three-letter code.");
        if (paidOn > DateOnly.FromDateTime(at.AddHours(1)).AddDays(1)) return Result.Failure<CashPaymentNotice>("paidOn is in the future.");
        return Result.Success(new CashPaymentNotice
        {
            PortalNoticeId = portalNoticeId.Trim(),
            FacilityId = facilityId,
            FacilityReference = facilityReference,
            CaseReference = caseReference,
            FacId = facId.Trim(),
            Amount = amount,
            Currency = currency.Trim().ToUpperInvariant(),
            PaidOn = paidOn,
            BankReference = Clean(bankReference, 64),
            PayerAccountNumber = Clean(payerAccount, 34),
            Channel = Clean(channel, 40),
            Note = Clean(note, 500),
            Status = CashPaymentNoticeStatus.Received,
            ReceivedAt = at,
            CorrelationId = correlationId.Length > 64 ? correlationId[..64] : correlationId,
        });
    }

    /// <summary>Same notice id with the same content: the same notice. Different content under the same id is refused.</summary>
    public bool IsSameAs(Guid facilityId, decimal amount, string currency, DateOnly paidOn, string? bankReference) =>
        FacilityId == facilityId && Amount == amount && string.Equals(Currency, currency.Trim(), StringComparison.OrdinalIgnoreCase)
        && PaidOn == paidOn && string.Equals(BankReference ?? "", bankReference?.Trim() ?? "", StringComparison.Ordinal);

    public void LineUp(Guid lineId)
    {
        LineId = lineId;
        Status = CashPaymentNoticeStatus.LinedUp;
    }

    private static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        return v.Length > max ? v[..max] : v;
    }
}
