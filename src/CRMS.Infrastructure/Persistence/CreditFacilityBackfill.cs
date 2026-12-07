using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Persistence;

/// <summary>
/// Gives every loan the CRMS had already recorded as disbursed a facility (CRMS-LR-003), from the
/// CRMS's own records only: core banking is not asked anything. Runs at every startup and only adds
/// what is missing, like the seeders; a facility that exists is never touched, so an attempt recorded
/// since is never overwritten. It also repairs a facility the booking path could not save.
/// <para>
/// A loan that core banking created but never disbursed is left alone: its next booking attempt
/// creates the facility. A loan id or reference already held by another facility is logged and
/// skipped rather than guessed at.
/// </para>
/// </summary>
public static class CreditFacilityBackfill
{
    public const string Actor = "Startup back-fill";

    public static async Task RunAsync(CRMSDbContext context, ILogger logger, CancellationToken ct = default)
    {
        try
        {
            var known = await KnownAsync(context, ct);
            var added = 0;
            added += await RhshfAsync(context, known, logger, ct);
            added += await NampAsync(context, known, logger, ct);
            added += await CorporateAsync(context, known, logger, ct);
            if (added > 0)
                logger.LogInformation("Credit facility back-fill: {Count} facility record(s) created for loans already disbursed.", added);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A missing table (migrations held back) or one bad row must not stop the CRMS starting. The
            // intranet and the API both run this at startup; if they race, the unique indexes refuse the
            // second insert and it lands here.
            logger.LogError(ex, "Credit facility back-fill did not complete; it will try again at the next start.");
            foreach (var entry in context.ChangeTracker.Entries()
                         .Where(e => e.Entity is CreditFacility or FacilityBookingAttempt && e.State == EntityState.Added)
                         .ToList())
                entry.State = EntityState.Detached;
        }
    }

    private sealed class Known
    {
        public HashSet<(FacilityTrack, Guid, int)> Sources { get; } = [];
        public HashSet<string> References { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<long> LoanIds { get; } = [];
    }

    private static async Task<Known> KnownAsync(CRMSDbContext context, CancellationToken ct)
    {
        var rows = await context.CreditFacilities.AsNoTracking()
            .Select(f => new { f.Track, f.SourceId, f.Cycle, f.FacilityReference, f.CbsLoanId })
            .ToListAsync(ct);
        var known = new Known();
        foreach (var r in rows)
        {
            known.Sources.Add((r.Track, r.SourceId, r.Cycle));
            known.References.Add(r.FacilityReference);
            if (r.CbsLoanId is { } id)
                known.LoanIds.Add(id);
        }
        return known;
    }

    /// <summary>Adds the facility if nothing already claims its case, reference or loan.</summary>
    private static bool TryAdd(
        CRMSDbContext context, Known known, CreditFacilityOrigin origin, long? loanId, string? loanAccount,
        DateTime disbursedAt, decimal principal, bool closed, ILogger logger, DateOnly? coreBankingDisbursedOn = null)
    {
        if (known.Sources.Contains((origin.Track, origin.SourceId, origin.Cycle)))
            return false;
        if (known.References.Contains(origin.FacilityReference) || (loanId is { } l && known.LoanIds.Contains(l)))
        {
            logger.LogWarning(
                "Credit facility back-fill: {Track} {Reference} skipped — its reference or core banking loan {LoanId} is already held by another facility.",
                origin.Track, origin.FacilityReference, loanId);
            return false;
        }

        var created = CreditFacility.Create(origin);
        if (created.IsFailure)
        {
            logger.LogWarning("Credit facility back-fill: {Track} {Reference} skipped — {Error}",
                origin.Track, origin.FacilityReference, created.Error);
            return false;
        }

        var facility = created.Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(
            FacilityBookingOutcome.BackFilled, null, Actor,
            CbsLoanId: loanId, CbsLoanAccountNumber: loanAccount, Principal: principal,
            // Core banking's own disbursement date where the case recorded it (RH-SHF); otherwise the
            // facility falls back to the bank day the CRMS recorded the disbursement, and says so.
            AttemptedAt: disbursedAt, DisbursedOn: coreBankingDisbursedOn));
        if (closed)
            facility.MarkSettledFromClosedCase();
        context.CreditFacilities.Add(facility);

        known.Sources.Add((origin.Track, origin.SourceId, origin.Cycle));
        known.References.Add(origin.FacilityReference);
        if (loanId is { } id)
            known.LoanIds.Add(id);
        return true;
    }

    private static async Task<int> RhshfAsync(CRMSDbContext context, Known known, ILogger logger, CancellationToken ct)
    {
        // The latest successful booking of each cycle; a cycle books once, so there is normally one.
        var booked = (await context.RhshfDisbursements.AsNoTracking()
                .Where(d => d.Status == RhshfDisbursementStatus.Booked)
                .ToListAsync(ct))
            .GroupBy(d => (d.RhshfCreditProfileId, d.CycleNumber))
            .Select(g => g.OrderByDescending(d => d.BookedAt).First())
            .Where(d => !known.Sources.Contains((FacilityTrack.Rhshf, d.RhshfCreditProfileId, d.CycleNumber)))
            .ToList();
        if (booked.Count == 0)
            return 0;

        var profileIds = booked.Select(d => d.RhshfCreditProfileId).Distinct().ToList();
        // Ratifications and status history are what the offer version is counted from.
        var profiles = await context.RhshfCreditProfiles.AsNoTracking()
            .Include(p => p.Ratifications)
            .Include(p => p.StatusHistory)
            .AsSplitQuery()
            .Where(p => profileIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, ct);
        var offers = await context.RhshfOffers.AsNoTracking()
            .Where(o => profileIds.Contains(o.RhshfCreditProfileId))
            .ToListAsync(ct);

        var added = 0;
        foreach (var d in booked)
        {
            if (!profiles.TryGetValue(d.RhshfCreditProfileId, out var profile))
                continue;
            var offer = offers.FirstOrDefault(o => o.RhshfCreditProfileId == profile.Id && o.CycleNumber == d.CycleNumber);
            // The disbursement does not say which product it booked on; left blank rather than assumed.
            var origin = FacilityOrigins.ForRhshf(profile, d.CycleNumber, d.DisbursedAmount, offer, product: null);
            var closed = profile.InternalStage == RhshfInternalStage.Closed && d.CycleNumber == profile.CurrentCycleNumber;
            if (TryAdd(context, known, origin, d.FineractLoanId, d.FineractLoanAccountNumber, d.BookedAt, d.DisbursedAmount, closed, logger,
                    d.CoreBankingDisbursedOn))
                added++;
        }

        if (added > 0)
            await context.SaveChangesAsync(ct);
        return added;
    }

    private static async Task<int> NampAsync(CRMSDbContext context, Known known, ILogger logger, CancellationToken ct)
    {
        var apps = (await context.NampApplications.AsNoTracking()
                .Where(a => a.FineractDisbursedOn != null && a.FineractLoanId != null)
                .ToListAsync(ct))
            .Where(a => !known.Sources.Contains((FacilityTrack.Namp, a.Id, CreditFacility.SingleCycle)))
            .ToList();
        if (apps.Count == 0)
            return 0;

        var productIds = apps.Select(a => a.LoanProductId).Distinct().ToList();
        var products = await context.LoanProducts.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

        var added = 0;
        foreach (var app in apps)
        {
            var origin = FacilityOrigins.ForNamp(app, products.GetValueOrDefault(app.LoanProductId));
            if (TryAdd(context, known, origin, app.FineractLoanId, app.FineractLoanAccountNumber, app.FineractDisbursedOn!.Value,
                    app.LoanAmount ?? 0m, app.Status == NampApplicationStatus.Closed, logger))
                added++;
        }

        if (added > 0)
            await context.SaveChangesAsync(ct);
        return added;
    }

    private static async Task<int> CorporateAsync(CRMSDbContext context, Known known, ILogger logger, CancellationToken ct)
    {
        var apps = (await context.LoanApplications.AsNoTracking()
                .Where(a => a.DisbursedAt != null
                            && (a.Status == LoanApplicationStatus.Disbursed || a.Status == LoanApplicationStatus.Closed))
                .ToListAsync(ct))
            .Where(a => !known.Sources.Contains((FacilityTrack.Corporate, a.Id, CreditFacility.SingleCycle)))
            .ToList();
        if (apps.Count == 0)
            return 0;

        var productIds = apps.Select(a => a.LoanProductId).Distinct().ToList();
        var products = await context.LoanProducts.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

        var added = 0;
        foreach (var app in apps)
        {
            var origin = FacilityOrigins.ForCorporate(app, products.GetValueOrDefault(app.LoanProductId));
            // Booked through the CRMS, CoreBankingLoanId holds core banking's account number. On the
            // older path an officer typed it in, and FineractLoanId is empty; it is kept as given.
            if (TryAdd(context, known, origin, app.FineractLoanId, app.CoreBankingLoanId, app.DisbursedAt!.Value,
                    app.ApprovedAmount?.Amount ?? 0m, app.Status == LoanApplicationStatus.Closed, logger))
                added++;
        }

        if (added > 0)
            await context.SaveChangesAsync(ct);
        return added;
    }
}
