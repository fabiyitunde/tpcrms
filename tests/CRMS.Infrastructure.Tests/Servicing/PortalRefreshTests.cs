using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// RequestAuthoritativeRefresh (CRMS-LR-006 L6-OP11): the portal can ask for a FAC's loan to be read back from
/// core banking now. It reads, never posts; it is bounded per facility; it answers another FAC's case as not
/// found; and it is off until two people switch it on.
/// </summary>
public class PortalRefreshTests
{
    private static RequestPortalRefreshHandler Handler(ServicingReadBackHarness h, Func<DateTime>? clock = null) =>
        new(new PortalFacilityResolver(new CreditFacilityRepository(h.Db), h.Switches), h.Repo, h.Sync(), h.Switches, h.Db,
            new ServicingReadBackSettings { PortalRefreshMinIntervalMinutes = 15 }, clock);

    private static RequestPortalRefreshCommand Ask(ServicingReadBackHarness h, string? facId = null) =>
        new(h.Profile.Reference, new PortalRefreshRequest(facId ?? h.Profile.FacId.ToString(), RequestId: "req-1"));

    [Fact]
    public async Task L6_OP11_A_refresh_reads_core_banking_once_per_interval_and_posts_nothing()
    {
        var h = new ServicingReadBackHarness(nameof(L6_OP11_A_refresh_reads_core_banking_once_per_interval_and_posts_nothing));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalRefreshRequests);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        var calls = h.Sim.Calls.Count;

        var first = await Handler(h).Handle(Ask(h));
        var afterFirst = h.Sim.Calls.Count;
        var second = await Handler(h).Handle(Ask(h));

        Assert.True(first.Data!.Read);
        Assert.Equal("req-1", first.Data.RequestId);
        Assert.Equal(1, first.Data.ProjectionVersion);
        Assert.False(second.Data!.Read);
        Assert.NotNull(second.Data.NextRefreshAfter);
        Assert.Equal(afterFirst, h.Sim.Calls.Count); // the second asked core banking nothing
        Assert.True(afterFirst > calls);
        // Only reads went to core banking; the CRMS posted nothing of its own.
        Assert.All(h.Sim.Calls.Skip(calls), c => Assert.Equal("GET", c.Method));
        Assert.All(h.Events(), e => Assert.Equal(FinancialEventSource.CoreBanking, e.SourceSystem));
    }

    [Fact]
    public async Task L6_OP11_With_its_switch_off_a_refresh_is_not_enabled_and_reads_nothing()
    {
        var h = new ServicingReadBackHarness(nameof(L6_OP11_With_its_switch_off_a_refresh_is_not_enabled_and_reads_nothing));
        var calls = h.Sim.Calls.Count;

        var result = await Handler(h).Handle(Ask(h));

        Assert.Equal(PortalServicingRefusal.NotEnabled, result.Refusal);
        Assert.Equal(calls, h.Sim.Calls.Count);
    }

    [Fact]
    public async Task L6_OP11_Another_FACs_case_is_not_found_and_not_read()
    {
        var h = new ServicingReadBackHarness(nameof(L6_OP11_Another_FACs_case_is_not_found_and_not_read));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalRefreshRequests);
        var calls = h.Sim.Calls.Count;

        var result = await Handler(h).Handle(Ask(h, Guid.NewGuid().ToString()));

        Assert.Equal(PortalServicingRefusal.NotFound, result.Refusal);
        Assert.Equal(calls, h.Sim.Calls.Count);
    }

    [Fact]
    public async Task L6_OP11_Core_banking_down_answers_not_read_and_assumes_nothing()
    {
        var h = new ServicingReadBackHarness(nameof(L6_OP11_Core_banking_down_answers_not_read_and_assumes_nothing));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalRefreshRequests);
        h.Cbs.Down = true;

        var result = (await Handler(h).Handle(Ask(h))).Data!;

        Assert.False(result.Read);
        Assert.Equal("UNAVAILABLE", result.ReconciliationStatus);
        Assert.Empty(h.Events());
    }
}
