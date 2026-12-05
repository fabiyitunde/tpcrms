using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Domain.Interfaces;

/// <summary>
/// Reads RH-SHF bookings straight from the database, past whatever the unit of work is tracking. A
/// case page loads its profile once and keeps it, so the copy in memory can say "still at
/// disbursement" after another officer has booked; this is the question asked of the database itself.
/// </summary>
public interface IRhshfDisbursementLookup
{
    /// <summary>The booked disbursement for this case and review cycle, or null when there is none.</summary>
    Task<RhshfDisbursement?> FindBookedAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default);
}
