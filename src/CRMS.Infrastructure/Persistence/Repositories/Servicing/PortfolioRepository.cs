using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using LO = CRMS.Domain.Aggregates.Location;

namespace CRMS.Infrastructure.Persistence.Repositories.Servicing;

/// <summary>Portfolio reporting's reads and writes (CRMS-LR-017). Reads of the repayment module's records are no-tracking: the
/// portfolio never changes them.</summary>
public class PortfolioRepository : IPortfolioRepository
{
    private static readonly CreditFacilityStatus[] Excluded = [CreditFacilityStatus.Cancelled, CreditFacilityStatus.BookingFailed];
    private static readonly PostingStatus[] InFlight = [PostingStatus.Approved, PostingStatus.Queued, PostingStatus.Sending, PostingStatus.Sent, PostingStatus.Unknown];
    private static readonly FinancialTransactionType[] RepaymentTypes =
        [FinancialTransactionType.CashRepayment, FinancialTransactionType.GrainOffset, FinancialTransactionType.MixedRepayment];

    private readonly CRMSDbContext _db;

    public PortfolioRepository(CRMSDbContext db) => _db = db;

    // ── Sources ───────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<Guid>> GetFacilityIdsAsync(CancellationToken ct = default) =>
        (await _db.CreditFacilities.AsNoTracking().Where(f => !Excluded.Contains(f.Status)).Select(f => f.Id).ToListAsync(ct))
        .OrderBy(id => id).ToList();

    public async Task<IReadOnlyList<CreditFacility>> GetFacilitiesAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default) =>
        await _db.CreditFacilities.AsNoTracking().Where(f => facilityIds.Contains(f.Id)).ToListAsync(ct);

    public Task<CreditFacility?> FindFacilityAsync(Guid? facilityId, string? facilityReference, CancellationToken ct = default)
    {
        if (facilityId is { } id && id != Guid.Empty)
            return _db.CreditFacilities.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct);
        if (!string.IsNullOrWhiteSpace(facilityReference))
        {
            var r = facilityReference.Trim();
            return _db.CreditFacilities.AsNoTracking().FirstOrDefaultAsync(f => f.FacilityReference == r, ct);
        }
        return Task.FromResult<CreditFacility?>(null);
    }

    public async Task<Dictionary<Guid, LoanBalanceProjection>> GetLatestProjectionsAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default)
    {
        var latest = await _db.LoanBalanceProjections.AsNoTracking()
            .Where(p => facilityIds.Contains(p.FacilityId))
            .GroupBy(p => p.FacilityId)
            .Select(g => new { FacilityId = g.Key, Version = g.Max(p => p.ProjectionVersion) })
            .ToListAsync(ct);
        var keys = latest.Select(l => l.FacilityId).ToList();
        var rows = await _db.LoanBalanceProjections.AsNoTracking().Where(p => keys.Contains(p.FacilityId)).ToListAsync(ct);
        var wanted = latest.ToDictionary(l => l.FacilityId, l => l.Version);
        return rows.Where(p => wanted.TryGetValue(p.FacilityId, out var v) && v == p.ProjectionVersion)
            .GroupBy(p => p.FacilityId).ToDictionary(g => g.Key, g => g.First());
    }

    public async Task<Dictionary<Guid, LoanBalanceProjection>> GetProjectionsByIdAsync(IReadOnlyCollection<Guid> projectionIds, CancellationToken ct = default) =>
        (await _db.LoanBalanceProjections.AsNoTracking().Where(p => projectionIds.Contains(p.Id)).ToListAsync(ct)).ToDictionary(p => p.Id);

    public async Task<Dictionary<Guid, List<LoanFinancialEvent>>> GetEventsAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default) =>
        (await _db.LoanFinancialEvents.AsNoTracking().Where(e => facilityIds.Contains(e.FacilityId)).ToListAsync(ct))
        .GroupBy(e => e.FacilityId).ToDictionary(g => g.Key, g => g.OrderBy(e => e.CbsTransactionId).ThenBy(e => e.Revision).ToList());

    public async Task<long?> GetMaxCbsTransactionIdAsync(CancellationToken ct = default) =>
        await _db.LoanFinancialEvents.AsNoTracking().MaxAsync(e => (long?)e.CbsTransactionId, ct);

    public async Task<HashSet<string>> GetMixedPostingReferencesAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default) =>
        (await _db.FinancialPostingInstructions.AsNoTracking()
            .Where(i => facilityIds.Contains(i.FacilityId)
                        && (i.TransactionType == FinancialTransactionType.MixedRepayment || i.GroupReference != null || i.Component != null))
            .Select(i => i.IdempotencyKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

    public async Task<Dictionary<Guid, decimal>> GetPendingRecoveryAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default)
    {
        var reservations = await _db.RepaymentReservations.AsNoTracking()
            .Where(r => facilityIds.Contains(r.FacilityId) && r.Status == RepaymentReservationStatus.Active)
            .Select(r => new { r.FacilityId, r.Amount, r.PostingInstructionId }).ToListAsync(ct);
        var reservedInstructions = reservations.Where(r => r.PostingInstructionId != null).Select(r => r.PostingInstructionId!.Value).ToHashSet();
        var postings = await _db.FinancialPostingInstructions.AsNoTracking()
            .Where(i => facilityIds.Contains(i.FacilityId) && InFlight.Contains(i.Status) && RepaymentTypes.Contains(i.TransactionType))
            .Select(i => new { i.Id, i.FacilityId, i.Amount }).ToListAsync(ct);
        var result = new Dictionary<Guid, decimal>();
        foreach (var r in reservations)
            result[r.FacilityId] = result.GetValueOrDefault(r.FacilityId) + r.Amount;
        // A posting in flight already counted through its reservation is not counted twice.
        foreach (var p in postings.Where(p => !reservedInstructions.Contains(p.Id)))
            result[p.FacilityId] = result.GetValueOrDefault(p.FacilityId) + p.Amount;
        return result;
    }

    public async Task<IReadOnlyList<PortfolioUnappliedCash>> GetUnappliedCashAsync(CancellationToken ct = default)
    {
        var items = await _db.CashSuspenseItems.AsNoTracking()
            .Where(s => s.Status != Domain.Aggregates.Cash.CashSuspenseStatus.Resolved)
            .Select(s => new { s.FacilityId, s.PendingFacilityId, s.Currency, s.Amount, s.AllocatedAmount, s.ReleasedAmount })
            .ToListAsync(ct);
        return items
            .Select(s => new PortfolioUnappliedCash(s.FacilityId ?? s.PendingFacilityId, s.Currency, Math.Max(0m, s.Amount - s.AllocatedAmount - s.ReleasedAmount)))
            .Where(s => s.Amount > 0).ToList();
    }

    public async Task<IReadOnlyList<string>> GetConfirmedPostingsMissingFromMirrorAsync(CancellationToken ct = default)
    {
        var confirmed = await _db.FinancialPostingInstructions.AsNoTracking()
            .Where(i => i.Status == PostingStatus.Confirmed && RepaymentTypes.Contains(i.TransactionType))
            .Select(i => new { i.Reference, i.IdempotencyKey, i.FacilityId }).ToListAsync(ct);
        if (confirmed.Count == 0) return [];
        var keys = confirmed.Select(c => c.IdempotencyKey).ToList();
        var mirrored = (await _db.LoanFinancialEvents.AsNoTracking()
            .Where(e => e.ExternalId != null && keys.Contains(e.ExternalId)).Select(e => new { e.ExternalId, e.FacilityId }).ToListAsync(ct))
            .Select(e => (e.ExternalId!, e.FacilityId)).ToHashSet();
        return confirmed.Where(c => !mirrored.Contains((c.IdempotencyKey, c.FacilityId))).Select(c => c.Reference).ToList();
    }

    public async Task<Dictionary<Guid, PortfolioSourceAttributes>> GetSourceAttributesAsync(IReadOnlyCollection<CreditFacility> facilities,
        CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, PortfolioSourceAttributes>();
        var rhshfIds = facilities.Where(f => f.Track == FacilityTrack.Rhshf).Select(f => f.SourceId).ToList();
        var corpIds = facilities.Where(f => f.Track == FacilityTrack.Corporate).Select(f => f.SourceId).ToList();
        var nampIds = facilities.Where(f => f.Track == FacilityTrack.Namp).Select(f => f.SourceId).ToList();

        var rhshf = rhshfIds.Count == 0 ? [] : await _db.RhshfCreditProfiles.AsNoTracking().Where(p => rhshfIds.Contains(p.Id))
            .Select(p => new { p.Id, p.State, p.Lga, BranchId = p.ResolvedBranchId, Season = p.SessionName }).ToListAsync(ct);
        var crops = rhshfIds.Count == 0 ? [] : await _db.RhshfEopLines.AsNoTracking().Where(l => rhshfIds.Contains(l.RhshfCreditProfileId))
            .Select(l => new { l.RhshfCreditProfileId, l.Commodity }).ToListAsync(ct);
        var corp = corpIds.Count == 0 ? [] : await _db.LoanApplications.AsNoTracking().Where(a => corpIds.Contains(a.Id))
            .Select(a => new { a.Id, a.BranchId, a.CacState }).ToListAsync(ct);
        var namp = nampIds.Count == 0 ? [] : await _db.NampApplications.AsNoTracking().Where(a => nampIds.Contains(a.Id))
            .Select(a => new { a.Id, a.BranchId, a.StateOfResidence, a.CacState }).ToListAsync(ct);

        // CRMS-LR-019 (PORT-020): a CPF facility's source is its programme mapping; where the borrower is and what the application grows.
        // NAPEIFP (PORT-019) is read the same way: the ESP's state and LGA, and the asset class the application finances.
        var cpfIds = facilities.Where(f => f.Track is FacilityTrack.Cpf or FacilityTrack.Napeifp).Select(f => f.SourceId).ToList();
        var cpf = cpfIds.Count == 0 ? [] : await (
            from m in _db.ProgrammeFacilityMappings.AsNoTracking()
            join p in _db.ProgrammeParticipants.AsNoTracking() on m.ParticipantId equals p.Id
            join a in _db.ProgrammeFinancingApplications.AsNoTracking() on m.ApplicationId equals a.Id
            where cpfIds.Contains(m.Id)
            select new { m.Id, p.State, p.Lga, a.Commodity, a.Season }).ToListAsync(ct);

        var locations = await _db.Locations.AsNoTracking().Select(l => new { l.Id, l.Name, l.Type, l.ParentLocationId }).ToListAsync(ct);
        var byId = locations.ToDictionary(l => l.Id);
        (string? Branch, string? Region) Place(Guid? branchId)
        {
            if (branchId is not { } id || !byId.TryGetValue(id, out var loc)) return (null, null);
            var walk = loc;
            for (var i = 0; i < 10 && walk is not null; i++)
            {
                if (walk.Type == LO.LocationType.Region) return (loc.Name, walk.Name);
                walk = walk.ParentLocationId is { } p && byId.TryGetValue(p, out var parent) ? parent : null;
            }
            return (loc.Name, null);
        }

        foreach (var f in facilities)
        {
            switch (f.Track)
            {
                case FacilityTrack.Rhshf when rhshf.FirstOrDefault(p => p.Id == f.SourceId) is { } p:
                {
                    var (branch, region) = Place(p.BranchId);
                    var commodity = string.Join(",", crops.Where(c => c.RhshfCreditProfileId == p.Id && !string.IsNullOrWhiteSpace(c.Commodity))
                        .Select(c => c.Commodity.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
                    result[f.Id] = new(Blank(p.State), Blank(p.Lga), p.BranchId, branch, region, f.Season ?? Blank(p.Season), Blank(commodity));
                    break;
                }
                case FacilityTrack.Corporate when corp.FirstOrDefault(a => a.Id == f.SourceId) is { } a:
                {
                    var (branch, region) = Place(a.BranchId);
                    result[f.Id] = new(Blank(a.CacState), null, a.BranchId, branch, region, f.Season, null);
                    break;
                }
                case FacilityTrack.Cpf or FacilityTrack.Napeifp when cpf.FirstOrDefault(m => m.Id == f.SourceId) is { } m:
                    result[f.Id] = new(Blank(m.State), Blank(m.Lga), null, null, null, f.Season ?? Blank(m.Season), Blank(m.Commodity));
                    break;
                case FacilityTrack.Namp when namp.FirstOrDefault(a => a.Id == f.SourceId) is { } a:
                {
                    var (branch, region) = Place(a.BranchId);
                    result[f.Id] = new(Blank(a.StateOfResidence) ?? Blank(a.CacState), null, a.BranchId, branch, region, f.Season, null);
                    break;
                }
            }
        }
        return result;
    }

    private static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    public async Task<Dictionary<Guid, PortfolioFacilityAttribute>> GetCurrentAttributesAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default)
    {
        var rows = await _db.PortfolioFacilityAttributes.AsNoTracking()
            .Where(a => a.FacilityId != null && facilityIds.Contains(a.FacilityId.Value) && a.Outcome == PortfolioFeedOutcome.Applied)
            .ToListAsync(ct);
        return rows.GroupBy(a => a.FacilityId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Sequence).ThenByDescending(a => a.ReceivedAt).First());
    }

    public async Task<Dictionary<Guid, (Guid? OfficerId, string? Officer)>> GetOpenCaseOfficersAsync(IReadOnlyCollection<Guid> facilityIds,
        CancellationToken ct = default) =>
        (await _db.RecoveryCases.AsNoTracking()
            .Where(c => facilityIds.Contains(c.FacilityId) && c.CaseStatus != RecoveryCaseStatus.Closed)
            .Select(c => new { c.FacilityId, c.AssignedOfficerUserId, c.AssignedOfficer }).ToListAsync(ct))
        .GroupBy(c => c.FacilityId).ToDictionary(g => g.Key, g => (g.First().AssignedOfficerUserId, g.First().AssignedOfficer));

    public async Task<IReadOnlyList<ServicingReconciliationException>> GetOpenExceptionsAsync(int take, CancellationToken ct = default) =>
        await _db.ServicingReconciliationExceptions.AsNoTracking()
            .Where(e => e.Status == ServicingExceptionStatus.Open)
            .OrderByDescending(e => e.LastSeenAt).Take(take).ToListAsync(ct);

    // ── Snapshots ─────────────────────────────────────────────────────────────────────────────

    private IQueryable<PortfolioReportingSnapshot> Snapshots =>
        _db.PortfolioReportingSnapshots.Include(s => s.Totals).Include(s => s.Checks).AsSplitQuery();

    public Task<PortfolioReportingSnapshot?> GetSnapshotAsync(Guid id, CancellationToken ct = default) =>
        Snapshots.FirstOrDefaultAsync(s => s.Id == id, ct);

    public Task<PortfolioReportingSnapshot?> GetCurrentSnapshotAsync(DateOnly? asOf, CancellationToken ct = default)
    {
        var q = Snapshots.Where(s => s.Status == PortfolioSnapshotStatus.Complete);
        if (asOf is { } d) q = q.Where(s => s.AsOfDate == d);
        return q.OrderByDescending(s => s.AsOfDate).ThenByDescending(s => s.RestatementVersion).FirstOrDefaultAsync(ct);
    }

    public Task<PortfolioReportingSnapshot?> GetSnapshotOnOrBeforeAsync(DateOnly day, CancellationToken ct = default) =>
        Snapshots.Where(s => s.Status == PortfolioSnapshotStatus.Complete && s.AsOfDate <= day)
            .OrderByDescending(s => s.AsOfDate).ThenByDescending(s => s.RestatementVersion).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<PortfolioReportingSnapshot>> GetSnapshotsAsync(int take, CancellationToken ct = default) =>
        await Snapshots.AsNoTracking().OrderByDescending(s => s.AsOfDate).ThenByDescending(s => s.RestatementVersion).Take(take).ToListAsync(ct);

    public async Task<IReadOnlyList<PortfolioReportingSnapshot>> GetCompleteSnapshotsBetweenAsync(DateOnly from, DateOnly to, CancellationToken ct = default) =>
        await Snapshots.AsNoTracking()
            .Where(s => s.Status == PortfolioSnapshotStatus.Complete && s.AsOfDate >= from && s.AsOfDate <= to)
            .OrderBy(s => s.AsOfDate).ToListAsync(ct);

    public async Task<int> GetLastRestatementVersionAsync(DateOnly asOf, CancellationToken ct = default) =>
        await _db.PortfolioReportingSnapshots.AsNoTracking().Where(s => s.AsOfDate == asOf).MaxAsync(s => (int?)s.RestatementVersion, ct) ?? 0;

    public async Task<bool> TryClaimSnapshotAsync(PortfolioReportingSnapshot snapshot, CancellationToken ct = default)
    {
        // The in-memory provider used by the tests enforces no unique index, so the claim also checks first; on MySQL the
        // unique index on (AsOfDate, RestatementVersion) is what settles a race.
        if (await _db.PortfolioReportingSnapshots.AnyAsync(s => s.AsOfDate == snapshot.AsOfDate && s.RestatementVersion == snapshot.RestatementVersion, ct))
            return false;
        await _db.PortfolioReportingSnapshots.AddAsync(snapshot, ct);
        return await TrySaveAsync(ct);
    }

    public async Task AddRiskRowsAsync(IEnumerable<FacilityRiskSnapshot> rows, CancellationToken ct = default) =>
        await _db.FacilityRiskSnapshots.AddRangeAsync(rows, ct);

    public async Task AddRecoveryRowsAsync(IEnumerable<PortfolioRecoverySnapshot> rows, CancellationToken ct = default) =>
        await _db.PortfolioRecoverySnapshots.AddRangeAsync(rows, ct);

    private IQueryable<FacilityRiskSnapshot> RiskRows(Guid snapshotId, PortfolioRowFilter f)
    {
        var q = _db.FacilityRiskSnapshots.AsNoTracking().Where(r => r.PortfolioSnapshotId == snapshotId);
        if (f.AllowedProgrammes is { } allowed) q = q.Where(r => allowed.Contains(r.Programme));
        if (!string.IsNullOrWhiteSpace(f.Programme)) q = q.Where(r => r.Programme == f.Programme);
        if (!string.IsNullOrWhiteSpace(f.ProductCode)) q = q.Where(r => r.ProductCode == f.ProductCode);
        if (!string.IsNullOrWhiteSpace(f.State)) q = q.Where(r => r.State == f.State);
        if (!string.IsNullOrWhiteSpace(f.Lga)) q = q.Where(r => r.Lga == f.Lga);
        if (!string.IsNullOrWhiteSpace(f.Region)) q = q.Where(r => r.Region == f.Region);
        if (f.BranchId is { } b) q = q.Where(r => r.BranchId == b);
        if (!string.IsNullOrWhiteSpace(f.BranchName)) q = q.Where(r => r.BranchName == f.BranchName);
        if (!string.IsNullOrWhiteSpace(f.Season)) q = q.Where(r => r.Season == f.Season);
        if (!string.IsNullOrWhiteSpace(f.Currency)) q = q.Where(r => r.Currency == f.Currency);
        if (!string.IsNullOrWhiteSpace(f.ArrearsBucket)) q = q.Where(r => r.ArrearsBucket == f.ArrearsBucket);
        if (f.BorrowerType is { } bt) q = q.Where(r => r.BorrowerType == bt);
        if (!string.IsNullOrWhiteSpace(f.Borrower))
        {
            var s = f.Borrower.Trim();
            q = q.Where(r => r.BorrowerName.Contains(s) || r.BorrowerPartyId == s || r.FacilityReference == s);
        }
        if (f.FacilityStatus is { } fs) q = q.Where(r => r.FacilityStatus == fs);
        if (f.ExposureStatus is { } es) q = q.Where(r => r.ExposureStatus == es);
        if (f.Track is { } t) q = q.Where(r => r.Track == t);
        if (!string.IsNullOrWhiteSpace(f.Commodity)) q = q.Where(r => r.Commodity != null && r.Commodity.Contains(f.Commodity));
        if (f.MinDaysPastDue is { } min) q = q.Where(r => r.DaysPastDue >= min);
        if (f.FacilityId is { } id) q = q.Where(r => r.FacilityId == id);
        q = f.Reconciliation switch
        {
            "Mismatch" => q.Where(r => r.SourceReconciliationStatus == ServicingReconciliationStatus.Mismatch || r.OpenExceptionCount > 0),
            "Stale" => q.Where(r => r.IsStale),
            "Unavailable" => q.Where(r => r.ExposureStatus == PortfolioExposureStatus.Unavailable),
            "Clean" => q.Where(r => r.SourceReconciliationStatus == ServicingReconciliationStatus.Clean && r.OpenExceptionCount == 0 && !r.IsStale),
            _ => q,
        };
        return q;
    }

    public async Task<IReadOnlyList<FacilityRiskSnapshot>> GetRiskRowsAsync(Guid snapshotId, PortfolioRowFilter filter, CancellationToken ct = default) =>
        await RiskRows(snapshotId, filter).ToListAsync(ct);

    public async Task<(IReadOnlyList<FacilityRiskSnapshot> Rows, int Total)> GetRiskRowsPageAsync(Guid snapshotId, PortfolioRowFilter filter, int skip, int take,
        string? sort, CancellationToken ct = default)
    {
        var q = RiskRows(snapshotId, filter);
        var total = await q.CountAsync(ct);
        q = sort switch
        {
            "dpd" => q.OrderByDescending(r => r.DaysPastDue).ThenBy(r => r.FacilityReference),
            "overdue" => q.OrderByDescending(r => r.AmountOverdue).ThenBy(r => r.FacilityReference),
            "reference" => q.OrderBy(r => r.FacilityReference),
            _ => q.OrderByDescending(r => r.OutstandingPrincipal).ThenBy(r => r.FacilityReference),
        };
        return (await q.Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct), total);
    }

    public async Task<IReadOnlyList<PortfolioRecoverySnapshot>> GetRecoveryRowsAsync(Guid snapshotId, PortfolioRowFilter f, CancellationToken ct = default)
    {
        var q = _db.PortfolioRecoverySnapshots.AsNoTracking().Where(r => r.PortfolioSnapshotId == snapshotId);
        if (f.AllowedProgrammes is { } allowed) q = q.Where(r => allowed.Contains(r.Programme));
        if (!string.IsNullOrWhiteSpace(f.BranchName)) q = q.Where(r => r.BranchName == f.BranchName);
        if (!string.IsNullOrWhiteSpace(f.Programme)) q = q.Where(r => r.Programme == f.Programme);
        if (!string.IsNullOrWhiteSpace(f.ProductCode)) q = q.Where(r => r.ProductCode == f.ProductCode);
        if (!string.IsNullOrWhiteSpace(f.State)) q = q.Where(r => r.State == f.State);
        if (!string.IsNullOrWhiteSpace(f.Season)) q = q.Where(r => r.Season == f.Season);
        if (!string.IsNullOrWhiteSpace(f.Currency)) q = q.Where(r => r.Currency == f.Currency);
        if (!string.IsNullOrWhiteSpace(f.Commodity)) q = q.Where(r => r.Commodity != null && r.Commodity.Contains(f.Commodity));
        if (f.FacilityId is { } id) q = q.Where(r => r.FacilityId == id);
        if (!string.IsNullOrWhiteSpace(f.Borrower))
        {
            var s = f.Borrower.Trim();
            q = q.Where(r => r.BorrowerName.Contains(s) || r.BorrowerPartyId == s || r.FacilityReference == s);
        }
        if (f.BranchId is not null || !string.IsNullOrWhiteSpace(f.Region) || !string.IsNullOrWhiteSpace(f.Lga) || f.Track is not null
            || f.BorrowerType is not null || !string.IsNullOrWhiteSpace(f.ArrearsBucket))
        {
            // Filters the recovery row does not carry are taken from the facility rows of the same snapshot.
            var ids = RiskRows(snapshotId, f).Select(r => r.FacilityId);
            q = q.Where(r => ids.Contains(r.FacilityId));
        }
        return await q.ToListAsync(ct);
    }

    public async Task<IReadOnlyList<FacilityRiskSnapshot>> GetFacilityHistoryAsync(Guid facilityId, int take, CancellationToken ct = default) =>
        await _db.FacilityRiskSnapshots.AsNoTracking().Where(r => r.FacilityId == facilityId)
            .OrderByDescending(r => r.AsOfDate).ThenByDescending(r => r.RestatementVersion).Take(take).ToListAsync(ct);

    // ── Cases, grants, exports, attributes, audit ─────────────────────────────────────────────

    public Task<RecoveryCase?> GetCaseAsync(Guid id, CancellationToken ct = default) =>
        _db.RecoveryCases.Include(c => c.Actions).AsSplitQuery().FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<RecoveryCase?> GetOpenCaseForFacilityAsync(Guid facilityId, CancellationToken ct = default) =>
        _db.RecoveryCases.Include(c => c.Actions).AsSplitQuery()
            .FirstOrDefaultAsync(c => c.FacilityId == facilityId && c.CaseStatus != RecoveryCaseStatus.Closed, ct);

    public async Task<IReadOnlyList<RecoveryCase>> GetCasesAsync(bool openOnly, Guid? officerId, IReadOnlyCollection<string>? allowedProgrammes, int take,
        CancellationToken ct = default)
    {
        var q = _db.RecoveryCases.AsNoTracking().AsQueryable();
        if (openOnly) q = q.Where(c => c.CaseStatus != RecoveryCaseStatus.Closed);
        if (officerId is { } o) q = q.Where(c => c.AssignedOfficerUserId == o);
        if (allowedProgrammes is { } allowed) q = q.Where(c => allowed.Contains(c.Programme));
        return await q.OrderByDescending(c => c.RecoveryPriority).ThenBy(c => c.NextActionDate).ThenBy(c => c.OpenedAt).Take(take).ToListAsync(ct);
    }

    public async Task AddCaseAsync(RecoveryCase recoveryCase, CancellationToken ct = default) => await _db.RecoveryCases.AddAsync(recoveryCase, ct);

    public async Task<IReadOnlyList<PortfolioAccessGrant>> GetActiveGrantsAsync(Guid userId, CancellationToken ct = default) =>
        await _db.PortfolioAccessGrants.AsNoTracking().Where(g => g.UserId == userId && g.RevokedAt == null).ToListAsync(ct);

    public async Task<IReadOnlyList<PortfolioAccessGrant>> GetGrantsAsync(bool activeOnly, CancellationToken ct = default) =>
        await _db.PortfolioAccessGrants.AsNoTracking().Where(g => !activeOnly || g.RevokedAt == null)
            .OrderBy(g => g.UserName).ThenBy(g => g.Programme).ToListAsync(ct);

    public Task<PortfolioAccessGrant?> GetGrantAsync(Guid id, CancellationToken ct = default) =>
        _db.PortfolioAccessGrants.FirstOrDefaultAsync(g => g.Id == id, ct);

    public async Task AddGrantAsync(PortfolioAccessGrant grant, CancellationToken ct = default) => await _db.PortfolioAccessGrants.AddAsync(grant, ct);

    public async Task AddExportAsync(PortfolioExport export, CancellationToken ct = default) => await _db.PortfolioExports.AddAsync(export, ct);

    public Task<PortfolioExport?> GetExportAsync(Guid id, CancellationToken ct = default) =>
        _db.PortfolioExports.FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task<IReadOnlyList<PortfolioExport>> GetPendingExportsAsync(int take, CancellationToken ct = default) =>
        await _db.PortfolioExports.Where(e => e.Status == PortfolioExportStatus.Pending).OrderBy(e => e.RequestedAt).Take(take).ToListAsync(ct);

    public async Task<IReadOnlyList<PortfolioExport>> GetExportsOfUserAsync(Guid userId, int take, CancellationToken ct = default) =>
        await _db.PortfolioExports.AsNoTracking().Where(e => e.RequestedByUserId == userId).OrderByDescending(e => e.RequestedAt).Take(take)
            .Select(e => e).ToListAsync(ct);

    public Task<PortfolioFacilityAttribute?> FindAttributeAsync(string source, string messageId, CancellationToken ct = default) =>
        _db.PortfolioFacilityAttributes.AsNoTracking().FirstOrDefaultAsync(a => a.Source == source && a.MessageId == messageId, ct);

    public async Task<long?> GetLatestAppliedSequenceAsync(Guid facilityId, CancellationToken ct = default) =>
        await _db.PortfolioFacilityAttributes.AsNoTracking()
            .Where(a => a.FacilityId == facilityId && a.Outcome == PortfolioFeedOutcome.Applied).MaxAsync(a => (long?)a.Sequence, ct);

    public async Task<IReadOnlyList<PortfolioFacilityAttribute>> GetAttributesAsync(Guid? facilityId, int take, CancellationToken ct = default) =>
        await _db.PortfolioFacilityAttributes.AsNoTracking().Where(a => facilityId == null || a.FacilityId == facilityId)
            .OrderByDescending(a => a.ReceivedAt).Take(take).ToListAsync(ct);

    public async Task AddAttributeAsync(PortfolioFacilityAttribute attribute, CancellationToken ct = default) =>
        await _db.PortfolioFacilityAttributes.AddAsync(attribute, ct);

    public async Task AddAuditAsync(PortfolioReportingAudit audit, CancellationToken ct = default) => await _db.PortfolioReportingAudits.AddAsync(audit, ct);

    public async Task<IReadOnlyList<PortfolioReportingAudit>> GetAuditAsync(string? reportReference, Guid? actorUserId, int take, CancellationToken ct = default) =>
        await _db.PortfolioReportingAudits.AsNoTracking()
            .Where(a => (reportReference == null || a.ReportReference == reportReference) && (actorUserId == null || a.ActorUserId == actorUserId))
            .OrderByDescending(a => a.Timestamp).Take(take).ToListAsync(ct);

    public Task SaveAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A unique index or a concurrency token lost a race; the loser writes nothing.
            _db.ChangeTracker.Clear();
            return false;
        }
    }

    public void ReleaseTracked() => _db.ChangeTracker.Clear();
}
