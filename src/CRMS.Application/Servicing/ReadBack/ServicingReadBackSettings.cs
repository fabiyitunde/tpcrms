namespace CRMS.Application.Servicing;

/// <summary>
/// Settings for reading booked loans back from core banking and reconciling them (CRMS-LR-005, LR-010),
/// bound from the "Servicing" section beside the other servicing settings, with no property name in
/// common with them. None of these turns anything on: the read-back, the nightly reconciliation and
/// the portal updates each stay behind their financial switch (Admin > Financial Controls).
/// </summary>
public class ServicingReadBackSettings
{
    public const string SectionName = "Servicing";

    /// <summary>The time of day the nightly reconciliation runs, in <see cref="ReconciliationTimeZone"/>.
    /// After core banking's own nightly standing-instruction debit, so the night's collections are in.</summary>
    public string ReconciliationTimeOfDay { get; set; } = "02:00";

    /// <summary>IANA name. Nigeria keeps West Africa Time all year; if the host does not know the zone,
    /// UTC+1 is used.</summary>
    public string ReconciliationTimeZone { get; set; } = "Africa/Lagos";

    /// <summary>Core banking's payment type id for grain (GMP) offsets, when the bank has created one
    /// (CRMS-LR-007 Dec 1). A repayment posted under it is shown as a grain offset, never as cash.</summary>
    public long? GrainOffsetPaymentTypeId { get; set; }

    /// <summary>How many days of standing-instruction history the first read of a facility looks back
    /// over for failed nightly debits. Later reads start from the last day already read without error
    /// (the facility's DebitHistoryReadThrough), however long ago that was. A failure already recorded
    /// is not recorded again.</summary>
    public int DebitFailureLookbackDays { get; set; } = 7;

    /// <summary>Core banking's code value id for the reschedule reason an approved schedule amendment is sent
    /// with (code "LoanRescheduleReason", CRMS-LR-004). Core banking refuses a reschedule without one; until the
    /// bank names the code value, the amendment fails with core banking's own message and nothing changes.</summary>
    public long RescheduleReasonCodeId { get; set; } = 1;

    /// <summary>How long a schedule amendment the CRMS has started sending to core banking, with no answer
    /// recorded, is left alone before a retry may treat its answer as lost. Until then a retry is refused, so a
    /// request still on its way is never sent twice; after it, the retry looks the request up in core banking by
    /// the CRMS reference before it sends anything.</summary>
    public int RescheduleSendSettleMinutes { get; set; } = 10;

    /// <summary>The least time between two reads of one loan the RH-SHF portal can ask for (RequestAuthoritativeRefresh,
    /// CRMS-LR-006 L6-OP11). A request sooner is answered with the last read and when the next is possible.</summary>
    public int PortalRefreshMinIntervalMinutes { get; set; } = 15;

    public TimeOnly ReconciliationTime =>
        TimeOnly.TryParse(ReconciliationTimeOfDay, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : new TimeOnly(2, 0);

    public TimeZoneInfo ResolveTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(ReconciliationTimeZone); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("WAT", TimeSpan.FromHours(1), "West Africa Time", "West Africa Time");
        }
    }
}
