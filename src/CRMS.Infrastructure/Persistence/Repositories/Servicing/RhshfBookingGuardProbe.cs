using CRMS.Application.Servicing;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

/// <summary>
/// Reads whether IX_RhshfDisbursements_Profile_BookedCycle exists and which cases hold more than one
/// Booked row for a cycle. Read-only: it never creates the index or touches the rows, because which
/// of two booked records is the real one is for the bank to decide.
/// </summary>
public class RhshfBookingGuardProbe : IRhshfBookingGuardProbe
{
    private const string MySqlProvider = "Pomelo.EntityFrameworkCore.MySql";

    private readonly CRMSDbContext _db;

    public RhshfBookingGuardProbe(CRMSDbContext db) => _db = db;

    public async Task<RhshfBookingGuardStatus> CheckAsync(CancellationToken ct = default)
    {
        var duplicates = await FindDuplicatesAsync(ct);

        bool? indexPresent = null;
        string? error = null;
        if (_db.Database.ProviderName == MySqlProvider)
        {
            try
            {
                indexPresent = await _db.Database.SqlQueryRaw<long>(
                        "SELECT COUNT(*) AS `Value` FROM information_schema.STATISTICS " +
                        "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'RhshfDisbursements' AND INDEX_NAME = {0}",
                        RhshfBookingGuardStatus.IndexName)
                    .SingleAsync(ct) > 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The duplicate check above stands on its own; only the index's presence is unknown.
                error = ex.Message;
            }
        }

        return new RhshfBookingGuardStatus(indexPresent, duplicates, error);
    }

    private async Task<IReadOnlyList<RhshfDuplicateBooking>> FindDuplicatesAsync(CancellationToken ct)
    {
        var pairs = await _db.RhshfDisbursements.AsNoTracking()
            .Where(d => d.Status == RhshfDisbursementStatus.Booked)
            .GroupBy(d => new { d.RhshfCreditProfileId, d.CycleNumber })
            .Where(g => g.Count() > 1)
            .Select(g => new { g.Key.RhshfCreditProfileId, g.Key.CycleNumber, Rows = g.Count() })
            .ToListAsync(ct);
        if (pairs.Count == 0) return [];

        var ids = pairs.Select(p => p.RhshfCreditProfileId).Distinct().ToList();
        var references = await _db.RhshfCreditProfiles.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Reference })
            .ToDictionaryAsync(p => p.Id, p => p.Reference, ct);

        return pairs
            .OrderBy(p => references.GetValueOrDefault(p.RhshfCreditProfileId)).ThenBy(p => p.CycleNumber)
            .Select(p => new RhshfDuplicateBooking(
                p.RhshfCreditProfileId, references.GetValueOrDefault(p.RhshfCreditProfileId), p.CycleNumber, p.Rows))
            .ToList();
    }
}
