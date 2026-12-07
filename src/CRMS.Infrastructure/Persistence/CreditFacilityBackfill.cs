using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Persistence;

/// <summary>
/// Gives every loan the CRMS had already recorded as disbursed a facility (CRMS-LR-003), from the
/// CRMS's own records only: core banking is not asked anything. Runs at every startup and only adds
/// what is missing, like the seeders. It also repairs a facility the booking path could not save.
/// <para>
/// A facility that exists is left alone, with one exception: a facility holding no core banking loan
/// and not live (a booking recorded as failed, say) whose case now shows the loan disbursed. That one
/// is completed: the loan's ids, Active, and the dates are filled in where empty, and a BackFilled
/// attempt is added to its history. Nothing it already holds is written over.
/// </para>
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
            await RhshfAsync(context, known, logger, ct);
            await NampAsync(context, known, logger, ct);
            await CorporateAsync(context, known, logger, ct);
            if (known.Added > 0)
                logger.LogInformation("Credit facility back-fill: {Count} facility record(s) created for loans already disbursed.", known.Added);
            if (known.Completed > 0)
                logger.LogInformation(
                    "Credit facility back-fill: {Count} facility record(s) holding no loan completed from a case that shows the loan disbursed.",
                    known.Completed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A missing table (migrations held back) or one bad row must not stop the CRMS starting. The
            // intranet and the API both run this at startup; if they race, the unique indexes refuse the
            // second insert and it lands here.
            logger.LogError(ex, "Credit facility back-fill did not complete; it will try again at the next start.");
            foreach (var entry in context.ChangeTracker.Entries()
                         .Where(e => e.Entity is CreditFacility or FacilityBookingAttempt
                                     && e.State is EntityState.Added or EntityState.Modified)
                         .ToList())
                entry.State = EntityState.Detached;
        }
    }

    private sealed class Known
    {
        public HashSet<(FacilityTrack, Guid, int)> Sources { get; } = [];
        public HashSet<string> References { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<long> LoanIds { get; } = [];
        /// <summary>Facilities that hold no core banking loan and are not live: the ones a case that
        /// shows the loan disbursed may complete.</summary>
        public Dictionary<(FacilityTrack, Guid, int), Guid> Incomplete { get; } = [];
        public int Added { get; set; }
        public int Completed { get; set; }

        /// <summary>The case already has a facility that needs nothing from the back-fill.</summary>
        public bool Done(FacilityTrack track, Guid sourceId, int cycle) =>
            Sources.Contains((track, sourceId, cycle)) && !Incomplete.ContainsKey((track, sourceId, cycle));
    }

    private static async Task<Known> KnownAsync(CRMSDbContext context, CancellationToken ct)
    {
        var rows = await context.CreditFacilities.AsNoTracking()
            .Select(f => new { f.Id, f.Track, f.SourceId, f.Cycle, f.FacilityReference, f.CbsLoanId, f.Status })
            .ToListAsync(ct);
        var known = new Known();
        foreach (var r in rows)
        {
            known.Sources.Add((r.Track, r.SourceId, r.Cycle));
            known.References.Add(r.FacilityReference);
            if (r.CbsLoanId is { } id)
                known.LoanIds.Add(id);
            else if (r.Status is not (CreditFacilityStatus.Active or CreditFacilityStatus.Settled
                     or CreditFacilityStatus.Overpaid or CreditFacilityStatus.Cancelled))
                known.Incomplete[(r.Track, r.SourceId, r.Cycle)] = r.Id;
        }
        return known;
    }

    /// <summary>Adds the facility if nothing already claims its case, reference or loan, or completes the
    /// case's facility when it holds no loan yet. True when a facility was added or completed.</summary>
    private static async Task<bool> TryAddAsync(
        CRMSDbContext context, Known known, CreditFacilityOrigin origin, long? loanId, string? loanAccount,
        DateTime disbursedAt, decimal principal, bool closed, ILogger logger, CancellationToken ct, DateOnly? coreBankingDisbursedOn = null)
    {
        var source = (origin.Track, origin.SourceId, origin.Cycle);
        if (known.Incomplete.TryGetValue(source, out var incompleteId))
            return await TryCompleteAsync(context, known, origin, incompleteId, loanId, loanAccount, disbursedAt, principal, closed,
                logger, ct, coreBankingDisbursedOn);
        if (known.Sources.Contains(source))
            return false;
        if (known.References.Contains(origin.FacilityReference) || (loanId is { } l && known.LoanIds.Contains(l)))
        {
            logger.LogWarning(
                "Credit facility back-fill: {Track} {Reference} skipped — its reference or core banking loan {LoanId} is already held by another facility.",
                origin.Track, origin.FacilityReference, loanId);
            return false;
        }

        if (!CreditFacility.NormaliseCurrency(origin.Currency).Valid)
            logger.LogWarning(
                "Credit facility back-fill: {Track} {Reference} has currency '{Currency}', which is not a three-letter code; NGN is recorded.",
                origin.Track, origin.FacilityReference, origin.Currency);
        var created = CreditFacility.Create(origin);
        if (created.IsFailure)
        {
            logger.LogWarning("Credit facility back-fill: {Track} {Reference} skipped — {Error}",
                origin.Track, origin.FacilityReference, created.Error);
            return false;
        }

        var facility = created.Value;
        facility.RecordAttempt(BackFilledAttempt(loanId, loanAccount, disbursedAt, principal, coreBankingDisbursedOn));
        if (closed)
            facility.MarkSettledFromClosedCase();
        context.CreditFacilities.Add(facility);

        known.Sources.Add(source);
        known.References.Add(origin.FacilityReference);
        if (loanId is { } id)
            known.LoanIds.Add(id);
        known.Added++;
        return true;
    }

    /// <summary>
    /// Completes a facility that holds no loan (a booking recorded as failed, then put right) from a case
    /// that shows the loan disbursed. The attempt fills only what the facility does not hold: the loan's
    /// ids, the Active status, and the booking and disbursement dates and principals.
    /// </summary>
    private static async Task<bool> TryCompleteAsync(
        CRMSDbContext context, Known known, CreditFacilityOrigin origin, Guid facilityId, long? loanId, string? loanAccount,
        DateTime disbursedAt, decimal principal, bool closed, ILogger logger, CancellationToken ct, DateOnly? coreBankingDisbursedOn)
    {
        if (loanId is { } l && known.LoanIds.Contains(l))
        {
            logger.LogWarning(
                "Credit facility back-fill: {Track} {Reference} not completed — core banking loan {LoanId} is already held by another facility.",
                origin.Track, origin.FacilityReference, loanId);
            return false;
        }

        var facility = await context.CreditFacilities.Include(f => f.Attempts).AsSplitQuery()
            .FirstOrDefaultAsync(f => f.Id == facilityId, ct);
        if (facility is null || facility.CbsLoanId is not null || facility.IsLive)
            return false;

        facility.RecordAttempt(BackFilledAttempt(loanId, loanAccount, disbursedAt, principal, coreBankingDisbursedOn));
        if (closed)
            facility.MarkSettledFromClosedCase();

        known.Incomplete.Remove((origin.Track, origin.SourceId, origin.Cycle));
        if (loanId is { } id)
            known.LoanIds.Add(id);
        known.Completed++;
        return true;
    }

    private static FacilityBookingAttemptDetails BackFilledAttempt(
        long? loanId, string? loanAccount, DateTime disbursedAt, decimal principal, DateOnly? coreBankingDisbursedOn) =>
        new(FacilityBookingOutcome.BackFilled, null, Actor,
            CbsLoanId: loanId, CbsLoanAccountNumber: loanAccount, Principal: principal,
            // Core banking's own disbursement date where the case recorded it (RH-SHF); otherwise the
            // facility falls back to the bank day the CRMS recorded the disbursement, and says so.
            AttemptedAt: disbursedAt, DisbursedOn: coreBankingDisbursedOn);

    private static async Task<int> RhshfAsync(CRMSDbContext context, Known known, ILogger logger, CancellationToken ct)
    {
        // The latest successful booking of each cycle; a cycle books once, so there is normally one.
        var booked = (await context.RhshfDisbursements.AsNoTracking()
                .Where(d => d.Status == RhshfDisbursementStatus.Booked)
                .ToListAsync(ct))
            .GroupBy(d => (d.RhshfCreditProfileId, d.CycleNumber))
            .Select(g => g.OrderByDescending(d => d.BookedAt).First())
            .Where(d => !known.Done(FacilityTrack.Rhshf, d.RhshfCreditProfileId, d.CycleNumber))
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
            if (await TryAddAsync(context, known, origin, d.FineractLoanId, d.FineractLoanAccountNumber, d.BookedAt, d.DisbursedAmount, closed, logger,
                    ct, d.CoreBankingDisbursedOn))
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
            .Where(a => !known.Done(FacilityTrack.Namp, a.Id, CreditFacility.SingleCycle))
            .ToList();
        if (apps.Count == 0)
            return 0;

        var productIds = apps.Select(a => a.LoanProductId).Distinct().ToList();
        var products = await context.LoanProducts.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

        var added = 0;
        foreach (var app in apps)
        {
            var origin = FacilityOrigins.ForNamp(app, products.GetValueOrDefault(app.LoanProductId));
            if (await TryAddAsync(context, known, origin, app.FineractLoanId, app.FineractLoanAccountNumber, app.FineractDisbursedOn!.Value,
                    app.LoanAmount ?? 0m, app.Status == NampApplicationStatus.Closed, logger, ct))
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
            .Where(a => !known.Done(FacilityTrack.Corporate, a.Id, CreditFacility.SingleCycle))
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
            if (await TryAddAsync(context, known, origin, app.FineractLoanId, app.CoreBankingLoanId, app.DisbursedAt!.Value,
                    app.ApprovedAmount?.Amount ?? 0m, app.Status == LoanApplicationStatus.Closed, logger, ct))
                added++;
        }

        if (added > 0)
            await context.SaveChangesAsync(ct);
        return added;
    }
}
