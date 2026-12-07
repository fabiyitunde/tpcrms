using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

/// <summary>One entry in a loan's financial history, with what kind of event it is and how far it has gone.</summary>
/// <param name="Category">BOOKED, DISBURSED, ACCRUED, CHARGED, CONFIRMED (a repayment, its allocation inside it),
/// REVERSED, ADJUSTED, SETTLED.</param>
/// <param name="Marking">INDICATIVE (a CRMS estimate), OPERATIONAL (asked for, not yet confirmed by core banking),
/// CONFIRMED (core banking confirmed it) or POSTED (core banking posted it to the loan and its ledger).</param>
public sealed record LoanEventTimelineEntry(DateTime At, DateOnly? ValueDate, string Category, string Marking, decimal? Amount,
    string Description, long? CbsTransactionId);

/// <summary>
/// The event categories of CRMS-LR-005 SL-EV, each marked indicative, operational, confirmed or posted, from what
/// the CRMS holds: the facility's booking attempts and status, and the mirror of core banking's transactions.
/// Every mirrored row is POSTED, since the CRMS records only what core banking has posted. A repayment and its
/// allocation are one entry (CRMSQA#13): the split is part of the confirmed repayment, never a second amount.
/// </summary>
public static class LoanEventTimeline
{
    public const string Indicative = "INDICATIVE";
    public const string Operational = "OPERATIONAL";
    public const string Confirmed = "CONFIRMED";
    public const string Posted = "POSTED";

    public static string CategoryOf(LoanFinancialEvent e) => e.EventType switch
    {
        LoanFinancialEventType.Disbursement => "DISBURSED",
        LoanFinancialEventType.Repayment => "CONFIRMED",
        LoanFinancialEventType.Accrual => "ACCRUED",
        LoanFinancialEventType.Charge => "CHARGED",
        LoanFinancialEventType.Reversal => "REVERSED",
        LoanFinancialEventType.RepaymentAdjustment or LoanFinancialEventType.Waiver or LoanFinancialEventType.Writeoff
            or LoanFinancialEventType.Refund => "ADJUSTED",
        _ => "ADJUSTED",
    };

    public static IReadOnlyList<LoanEventTimelineEntry> Build(CreditFacility facility, IEnumerable<LoanFinancialEvent> events)
    {
        var list = new List<LoanEventTimelineEntry>();
        foreach (var a in facility.Attempts.OrderBy(a => a.AttemptNumber))
        {
            var marking = a.Outcome switch
            {
                FacilityBookingOutcome.Disbursed or FacilityBookingOutcome.BackFilled or FacilityBookingOutcome.CreatedNotDisbursed => Confirmed,
                FacilityBookingOutcome.Failed => null,
                _ => Operational,
            };
            if (marking is not null)
                list.Add(new(a.AttemptedAt, null, "BOOKED", marking, null, $"Booking attempt {a.AttemptNumber}: {a.Outcome}.", a.CbsLoanId));
        }
        foreach (var e in events.OrderBy(e => e.FirstSeenAt).ThenBy(e => e.CbsTransactionId).ThenBy(e => e.Revision))
            list.Add(new(e.FirstSeenAt, e.ValueDate, CategoryOf(e), Posted, e.Amount,
                e.EventType == LoanFinancialEventType.Reversal ? $"Reversal of transaction {e.CbsTransactionId}." : e.CbsTypeCode ?? e.EventType.ToString(),
                e.CbsTransactionId));
        if (facility.Status == CreditFacilityStatus.Settled)
            list.Add(new(facility.UpdatedAt, null, "SETTLED", Confirmed, null, "Core banking closed the loan and the CRMS's record reconciled.", null));
        return list;
    }
}
