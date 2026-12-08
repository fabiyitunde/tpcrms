using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;

namespace CRMS.Infrastructure.Tests.Mixed;

/// <summary>
/// The two ways a source asks for room on a loan (CRMS-LR-011 M1): the portal reserving a grain offset keyed on its
/// allocation id, and staff reserving a verified cash credit. Both go through the one reservation service.
/// </summary>
public class MixedRepaymentRequestTests
{
    private static ReservePortalGrainHandler Portal(MixedHarness h, Persistence.CRMSDbContext db) =>
        new(new PortalFacilityResolver(new CreditFacilityRepository(db), h.Switches), new RepaymentReservationRepository(db));

    [Fact]
    public async Task M1_the_portals_mixed_route_reserves_no_grain_itself_and_answers_a_reservation_already_held_once_per_allocation_id()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var body = new PortalGrainReservationRequest(MixedHarness.Borrower, "PORTAL-ALLOC-1", l + 200_000m, "NGN", "EWR-77/BATCH-9 verified");

        // Grain has one route in (the LR-007 grain allocation intake): a new allocation id is refused and pointed there.
        PortalServicingResult<ReservationOutcomeDto> refused;
        await using (var db = h.Ctx()) refused = await Portal(h, db).Handle(new ReservePortalGrainCommand(h.FacilityReference, body));
        Assert.Equal("REFUSED", refused.Data!.Decision);
        Assert.Contains("v1/grain-allocations", refused.Data.Message);
        Assert.Empty(await h.ReservationsAsync());

        // Once reserved (as the intake reserves it), the same id is answered with that reservation and what was cut.
        var held = await h.ReserveAsync(ReservationChannel.Grain, "PORTAL-ALLOC-1", l + 200_000m);
        Assert.Equal(ReservationDecision.Partial, held.Decision);
        PortalServicingResult<ReservationOutcomeDto> again;
        await using (var db = h.Ctx()) again = await Portal(h, db).Handle(new ReservePortalGrainCommand(h.FacilityReference, body));
        Assert.Equal("DUPLICATE", again.Data!.Decision);
        Assert.Equal(held.Reservation!.Id, again.Data.ReservationId);
        Assert.Equal(l, again.Data.Reserved);
        Assert.Equal(200_000m, again.Data.Excess);
        Assert.Equal("HELD", again.Data.ExcessStatus);
        Assert.Single(await h.ReservationsAsync());
    }

    [Fact]
    public async Task M1_another_FACs_portal_request_and_one_while_switched_off_reserve_nothing()
    {
        var h = await MixedHarness.StartAsync();
        PortalServicingResult<ReservationOutcomeDto> otherFac, off;
        await using (var db = h.Ctx())
            otherFac = await Portal(h, db).Handle(new ReservePortalGrainCommand(h.FacilityReference,
                new PortalGrainReservationRequest("FAC-2", "PORTAL-ALLOC-2", 10_000m, "NGN", "verified")));
        h.Switches.On.Remove(FinancialSwitchNames.MixedRepaymentEnabled);
        await using (var db = h.Ctx())
            off = await Portal(h, db).Handle(new ReservePortalGrainCommand(h.FacilityReference,
                new PortalGrainReservationRequest(MixedHarness.Borrower, "PORTAL-ALLOC-3", 10_000m, "NGN", "verified")));

        Assert.Equal(PortalServicingRefusal.NotFound, otherFac.Refusal);
        Assert.Equal(PortalServicingRefusal.NotEnabled, off.Refusal);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task Staff_reserve_a_verified_cash_credit_only_with_a_bank_reference_and_a_role_that_may()
    {
        // A cash source is a real bank credit: a matched collection-account statement line (CRMS-LR-010), named by its id.
        var c = await Cash.CashHarness.StartAsync(mixedOn: true);
        Assert.True((await c.ImportAsync(Cash.CashHarness.Csv(Cash.CashHarness.Row("FT123", 50_000m, payRef: c.FacilityReference)))).IsSuccess);
        var line = await c.LineAsync("FT123");
        await using var db = c.Ctx();
        var handler = new ReserveCashSourceHandler(c.Route(db), c.Approvals.RoleRepo());
        var key = line.Id.ToString();

        var admin = await handler.Handle(new ReserveCashSourceCommand(c.FacilityId, key, 50_000m, "NGN", "FT123", null, ApprovalHarness.Admin, "Ade Admin"));
        var noReference = await handler.Handle(new ReserveCashSourceCommand(c.FacilityId, key, 50_000m, "NGN", " ", null, ApprovalHarness.IcMaker, "Ike"));
        var ok = await handler.Handle(new ReserveCashSourceCommand(c.FacilityId, key, 50_000m, "NGN", "FT123", null, ApprovalHarness.IcMaker, "Ike"));

        Assert.False(admin.IsSuccess);
        Assert.False(noReference.IsSuccess);
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal("RESERVED", ok.Data!.Decision);
        var r = Assert.Single(await c.ReservationsAsync());
        Assert.Equal(ReservationChannel.Cash, r.Channel);
        Assert.Equal("FT123", r.SourceReference);
        Assert.Equal(line.Id, r.StatementLineId);
    }
}