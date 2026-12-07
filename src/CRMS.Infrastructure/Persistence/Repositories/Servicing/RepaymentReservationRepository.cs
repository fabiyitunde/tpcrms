using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

public class RepaymentReservationRepository : IRepaymentReservationRepository
{
    private readonly CRMSDbContext _context;
    private DbContextOptions<CRMSDbContext>? _options;

    public RepaymentReservationRepository(CRMSDbContext context) => _context = context;

    public Task<RepaymentReservation?> GetReservationAsync(Guid id, CancellationToken ct = default) =>
        _context.RepaymentReservations.FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<RepaymentReservation?> FindReservationByStatementLineAsync(Guid statementLineId, CancellationToken ct = default) =>
        _context.RepaymentReservations.FirstOrDefaultAsync(r => r.StatementLineId == statementLineId, ct);

    public Task<RepaymentReservation?> FindReservationAsync(ReservationChannel channel, string sourceKey, CancellationToken ct = default)
    {
        var key = sourceKey.Trim();
        return _context.RepaymentReservations.FirstOrDefaultAsync(r => r.Channel == channel && r.SourceKey == key, ct);
    }

    public Task<RepaymentReservation?> FindReservationByPostingAsync(Guid instructionId, CancellationToken ct = default) =>
        _context.RepaymentReservations.FirstOrDefaultAsync(r => r.PostingInstructionId == instructionId, ct);

    public async Task<IReadOnlyList<RepaymentReservation>> GetReservationsAsync(Guid facilityId, CancellationToken ct = default) =>
        (await _context.RepaymentReservations.Where(r => r.FacilityId == facilityId).ToListAsync(ct))
        .OrderBy(r => r.Sequence == 0 ? int.MaxValue : r.Sequence).ThenBy(r => r.ReservedAt).ToList();

    public async Task AddReservationAsync(RepaymentReservation reservation, CancellationToken ct = default) =>
        await _context.RepaymentReservations.AddAsync(reservation, ct);

    public async Task<FacilityReservationLedger> GetOrCreateReservationLedgerAsync(Guid facilityId, CancellationToken ct = default)
    {
        var existing = await _context.FacilityReservationLedgers.FirstOrDefaultAsync(l => l.FacilityId == facilityId, ct);
        if (existing is not null) return existing;
        // Created in a save of its own, as the posting lock is, so the reservation that follows races only on its token.
        await using (var scratch = new CRMSDbContext(_options ??= (DbContextOptions<CRMSDbContext>)_context.GetService<IDbContextOptions>()))
        {
            try
            {
                scratch.FacilityReservationLedgers.Add(new FacilityReservationLedger(facilityId));
                await scratch.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or ArgumentException)
            {
                // Another request created it first; either way it exists now.
            }
        }
        return await _context.FacilityReservationLedgers.FirstAsync(l => l.FacilityId == facilityId, ct);
    }

    public async Task<IReadOnlyList<Guid>> GetFacilityIdsToCoordinateAsync(int take, CancellationToken ct = default)
    {
        var withReservations = await _context.RepaymentReservations.AsNoTracking()
            .Where(r => r.Status == RepaymentReservationStatus.Active
                        || (r.Status == RepaymentReservationStatus.Consumed && r.CbsTransactionReference == null))
            .Select(r => r.FacilityId).Distinct().ToListAsync(ct);
        var withCases = await _context.ExcessValueCases.AsNoTracking()
            .Where(c => c.Status != ExcessCaseStatus.Resolved && c.Status != ExcessCaseStatus.Held)
            .Select(c => c.FacilityId).Distinct().ToListAsync(ct);
        var overpaid = await _context.CreditFacilities.AsNoTracking()
            .Where(f => f.Status == Domain.Enums.CreditFacilityStatus.Overpaid).Select(f => f.Id).ToListAsync(ct);
        // A stale or over-cap reminder clears only when the coordination sees it cured, which may be after the last
        // reservation on the loan was released: the loan stays in the pass while one is open.
        var withReminders = await _context.ServicingReconciliationExceptions.AsNoTracking()
            .Where(x => x.Status == Domain.Enums.ServicingExceptionStatus.Open
                        && (x.ExceptionType == Domain.Enums.ServicingExceptionType.MixedReservationStale
                            || x.ExceptionType == Domain.Enums.ServicingExceptionType.MixedReservationOverCap))
            .Select(x => x.FacilityId).Distinct().ToListAsync(ct);
        return withReservations.Concat(withCases).Concat(overpaid).Concat(withReminders).Distinct().Take(Math.Clamp(take, 1, 500)).ToList();
    }

    public Task<ExcessValueCase?> GetExcessCaseAsync(Guid id, CancellationToken ct = default) =>
        _context.ExcessValueCases.FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<ExcessValueCase?> FindExcessCaseAsync(string dedupKey, CancellationToken ct = default) =>
        _context.ExcessValueCases.FirstOrDefaultAsync(c => c.DedupKey == dedupKey, ct);

    public async Task<IReadOnlyList<ExcessValueCase>> GetExcessCasesAsync(Guid facilityId, CancellationToken ct = default) =>
        await _context.ExcessValueCases.Where(c => c.FacilityId == facilityId).OrderBy(c => c.DetectedAt).ToListAsync(ct);

    public async Task AddExcessCaseAsync(ExcessValueCase excessCase, CancellationToken ct = default) =>
        await _context.ExcessValueCases.AddAsync(excessCase, ct);

    public async Task AddAuditAsync(MixedRepaymentAudit entry, CancellationToken ct = default) =>
        await _context.MixedRepaymentAudits.AddAsync(entry, ct);

    public async Task<IReadOnlyList<MixedRepaymentAudit>> GetAuditAsync(Guid facilityId, CancellationToken ct = default) =>
        await _context.MixedRepaymentAudits.AsNoTracking().Where(a => a.FacilityId == facilityId)
            .OrderBy(a => a.At).ToListAsync(ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique index, the cap's check constraint or a concurrency token lost a race. The loser writes nothing.
            _context.ChangeTracker.Clear();
            return false;
        }
    }
}
