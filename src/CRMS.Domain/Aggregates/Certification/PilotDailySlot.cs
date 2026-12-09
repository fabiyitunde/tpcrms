using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Certification;

/// <summary>
/// One of a pilot switch's postings for one bank day (CRMS-LR-020 §11 MaxPostingsPerDay). A posting claims slot n, the next free number,
/// before its instruction is raised; the database's unique index on (switch, day, slot) lets only one claim take each number, so two
/// postings raised at the same moment can never both take the last slot, and a pilot never raises more than its limit in a day. A
/// second unique index on (switch, day, source) means one posting holds one slot, however often it is submitted.
/// </summary>
public class PilotDailySlot : Entity
{
    public string SwitchName { get; private set; } = string.Empty;
    public DateOnly Day { get; private set; }
    public int Slot { get; private set; }
    /// <summary>The posting holding it: source system, source transaction and type.</summary>
    public string SourceKey { get; private set; } = string.Empty;
    public DateTime ClaimedAt { get; private set; }

    private PilotDailySlot() { }

    public static PilotDailySlot Claim(string switchName, DateOnly day, int slot, string sourceKey, string actor, DateTime nowUtc)
    {
        var s = new PilotDailySlot
        {
            SwitchName = switchName,
            Day = day,
            Slot = slot,
            SourceKey = sourceKey.Length <= 200 ? sourceKey : sourceKey[..200],
            ClaimedAt = nowUtc,
        };
        s.SetAuditInfo(actor, isNew: true);
        return s;
    }
}
