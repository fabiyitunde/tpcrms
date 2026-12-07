using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Mixed;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// The per-loan reservation's guards against real MySQL (CRMS-LR-011 MIX-R004, MIX-R006, MIX-013, MX-CONC, MIX-027): the
/// concurrency token and the cap's check constraint on the loan's total, the unique source per channel and the
/// transaction that makes a losing save write nothing behave as in production only on the real engine. Skipped unless
/// CRMS_REALDB_TESTS=1 with Docker running; the same guards are checked by hand on TEST
/// (docs/loan-repayment/test-environment-checks.md, check MX).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class ReservationRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public ReservationRealDbTests(MySqlRealDbFixture db) => _db = db;

    [SkippableFact]
    public async Task MIX_013_and_MIX_R004_cash_and_grain_reserved_at_once_on_two_hosts_never_add_up_to_more_than_owed()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await MixedHarness.StartAsync(make: () => _db.CreateContext());
        var l = h.Owed;
        async Task<ReservationOutcome> Reserve(ReservationChannel ch, string key, decimal amount)
        {
            await using var db = h.Ctx();
            return await h.Reservations(db).ReserveAsync(h.Request(ch, key, amount));
        }

        await Task.WhenAll(Reserve(ReservationChannel.Cash, "BANK-RDB", decimal.Round(l * 0.7m, 2)),
            Reserve(ReservationChannel.Grain, "ALLOC-RDB", decimal.Round(l * 0.6m, 2)));

        await using var check = _db.CreateContext();
        var active = await check.RepaymentReservations.Where(r => r.FacilityId == h.FacilityId && r.Status == RepaymentReservationStatus.Active)
            .SumAsync(r => r.Amount);
        var ledger = await check.FacilityReservationLedgers.SingleAsync(x => x.FacilityId == h.FacilityId);
        Assert.True(active <= l);
        Assert.Equal(active, ledger.ActiveTotal);
    }

    [SkippableFact]
    public async Task MIX_R006_the_same_source_sent_by_two_hosts_at_once_is_reserved_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await MixedHarness.StartAsync(make: () => _db.CreateContext());
        async Task<ReservationOutcome> Reserve()
        {
            await using var db = h.Ctx();
            return await h.Reservations(db).ReserveAsync(h.Request(ReservationChannel.Grain, "ALLOC-TWICE", 100_000m));
        }

        await Task.WhenAll(Reserve(), Reserve());

        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.RepaymentReservations.CountAsync(r => r.SourceKey == "ALLOC-TWICE"));
        Assert.Equal(100_000m, (await check.FacilityReservationLedgers.SingleAsync(x => x.FacilityId == h.FacilityId)).ActiveTotal);
    }

    [SkippableFact]
    public async Task MX_CONC_a_losing_save_writes_nothing_and_the_database_refuses_a_total_above_the_cap()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await MixedHarness.StartAsync(make: () => _db.CreateContext());
        var l = h.Owed;
        await using var a = h.Ctx();
        await using var b = h.Ctx();
        var repoA = new RepaymentReservationRepository(a);
        var repoB = new RepaymentReservationRepository(b);
        var ledgerA = await repoA.GetOrCreateReservationLedgerAsync(h.FacilityId);
        var ledgerB = await repoB.GetOrCreateReservationLedgerAsync(h.FacilityId);
        var ra = RepaymentReservation.Make(h.FacilityId, ReservationChannel.Cash, "BANK-CAP", l, "NGN", "FirstToReserve", 1, "FullOutstanding v1", l, 0, h.Clock.Now);
        var rb = RepaymentReservation.Make(h.FacilityId, ReservationChannel.Grain, "ALLOC-CAP", l, "NGN", "FirstToReserve", 1, "FullOutstanding v1", l, 0, h.Clock.Now);
        ledgerA.Add(ra, h.Clock.Now);
        ledgerB.Add(rb, h.Clock.Now);
        await repoA.AddReservationAsync(ra);
        await repoB.AddReservationAsync(rb);

        Assert.True(await repoA.TrySaveAsync());
        Assert.False(await repoB.TrySaveAsync());

        await using var check = _db.CreateContext();
        Assert.False(await check.RepaymentReservations.AnyAsync(r => r.SourceKey == "ALLOC-CAP"));

        // The check constraint: a total above the cap written straight to the table is refused.
        await Assert.ThrowsAnyAsync<Exception>(() => check.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE FacilityReservationLedgers SET ActiveTotal = CapAmount + 1 WHERE FacilityId = {h.FacilityId}"));
    }
}
