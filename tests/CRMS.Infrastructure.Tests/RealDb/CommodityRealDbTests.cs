using CRMS.Domain.Aggregates.Commodity;
using CRMS.Infrastructure.Tests.Commodity;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// The e-WR guards against real MySQL (CRMS-LR-008 EWR-006, EWR-011, EWR-019, WR-006, DOD-12): the unique receipt key,
/// the unique live pledge and live valuation per allocation, the unique (source, event id) notice and the receipt's
/// concurrency token behave as in production only on the real engine. Skipped unless CRMS_REALDB_TESTS=1 with Docker
/// running; the same guards are checked by hand on TEST (docs/loan-repayment/test-environment-checks.md, check EWR).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class CommodityRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public CommodityRealDbTests(MySqlRealDbFixture db) => _db = db;

    private Task<EwrHarness> Started() => EwrHarness.StartAsync(make: () => _db.CreateContext());

    [SkippableFact]
    public async Task EWR_006_the_same_receipt_registered_by_two_hosts_at_once_is_held_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await Started();
        var number = $"RDB-{Guid.NewGuid():N}"[..20];
        await Task.WhenAll(h.RegisterAsync(number), h.RegisterAsync(number, owner: "FAC-2"));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.WarehouseReceiptVerifications.CountAsync(r => r.ReceiptKey == CommodityMath.ReceiptKey("AFEX", number)));
    }

    [SkippableFact]
    public async Task EWR_019_two_valuations_of_the_last_tonnes_on_two_hosts_never_value_more_than_was_accepted()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await Started();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        await h.PriceAsync(CommodityRoute.OrdinarySale, 420_000m);
        var number = $"RDB-{Guid.NewGuid():N}"[..20];
        var r = await h.VerifiedAsync(number);
        await Task.WhenAll(h.ValueAsync(r.Id, h.Allocation(number, CommodityRoute.LoanOffset, 20m)),
            h.ValueAsync(r.Id, h.Allocation(number, CommodityRoute.OrdinarySale, 20m)));
        await using var check = _db.CreateContext();
        var valued = await check.CommodityValuations.Where(v => v.ReceiptId == r.Id && v.LiveGrainAllocationId != null).SumAsync(v => v.Tonnes);
        Assert.True(valued <= 30m);
        Assert.Equal(valued, (await check.WarehouseReceiptVerifications.SingleAsync(x => x.Id == r.Id)).ValuedTonnes);
    }

    [SkippableFact]
    public async Task EWR_019_one_allocation_valued_by_two_hosts_at_once_has_one_live_valuation()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await Started();
        await h.PriceAsync(CommodityRoute.LoanOffset, 400_000m);
        var number = $"RDB-{Guid.NewGuid():N}"[..20];
        var r = await h.VerifiedAsync(number);
        var a = h.Allocation(number, CommodityRoute.LoanOffset, 5m);
        await Task.WhenAll(h.ValueAsync(r.Id, a), h.ValueAsync(r.Id, a));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.CommodityValuations.CountAsync(v => v.LiveGrainAllocationId == a));
    }

    [SkippableFact]
    public async Task WR_006_two_pledges_of_one_receipt_on_two_hosts_leave_one_live()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await Started();
        var number = $"RDB-{Guid.NewGuid():N}"[..20];
        var r = await h.VerifiedAsync(number);
        await Task.WhenAll(h.PledgeAsync(r.Id, 10m), h.PledgeAsync(r.Id, 20m));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.WarehouseReceiptPledges.CountAsync(p => p.LiveReceiptKey == r.ReceiptKey));
    }

    [SkippableFact]
    public async Task EWR_011_the_same_exchange_notice_relayed_twice_at_once_is_applied_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await Started();
        var number = $"RDB-{Guid.NewGuid():N}"[..20];
        var r = await h.VerifiedAsync(number);
        var evt = $"evt-{Guid.NewGuid():N}";
        await Task.WhenAll(h.NoticeAsync(number, evt, 3, enc: ReceiptEncumbranceStatus.Pledged),
            h.NoticeAsync(number, evt, 3, enc: ReceiptEncumbranceStatus.Pledged));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.ReceiptStatusNotices.CountAsync(n => n.EventId == evt));
        Assert.Equal(1, await check.WarehouseReceiptVerificationEvents.CountAsync(e => e.ReceiptId == r.Id
            && e.Action == ReceiptHistoryAction.StatusNoticeApplied));
    }
}
