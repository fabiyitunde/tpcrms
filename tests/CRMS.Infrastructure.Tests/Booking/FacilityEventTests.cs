using System.Net;
using System.Text.Json;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.Namp;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 EVT-BK, AC-14, BK-23: the booking lifecycle's updates to the RH-SHF portal, each with its own event
/// id, correlation id, source system, schema version, facility or offer reference, timestamp and state version,
/// through the outbox the dispatcher retries; and the NAMP partner update, now retried too.
/// </summary>
public class FacilityEventTests
{
    private static async Task<BookingHarness> OnAsync(string name, bool eventsOn = true)
    {
        var h = new BookingHarness(name);
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);
        if (eventsOn)
            h.On(FinancialSwitchNames.FacilityBookingEvents, FinancialSwitchNames.ServicingPortalEventsEnabled);
        return h;
    }

    [Fact]
    public async Task EVT_BK_AC_14_Each_booking_step_raises_one_versioned_auditable_update_through_the_outbox()
    {
        var h = await OnAsync(nameof(EVT_BK_AC_14_Each_booking_step_raises_one_versioned_auditable_update_through_the_outbox));

        var approved = await h.ApprovedRequestAsync();
        await h.BookAsync();

        var events = await h.PortalEventsAsync();
        var types = events.Select(e => e.EventType).ToList();
        Assert.Equal([RhshfCallbackEventType.FacilityBookingRequested, RhshfCallbackEventType.FacilityBookingApproved,
            RhshfCallbackEventType.FacilityBookingSubmitted], types.Where(t => ServicingPortalEvent.FamilyOf(t) == ServicingPortalEventFamily.Booking).ToList());
        Assert.Equal([1, 2, 3], events.Select(e => e.FamilyVersion).ToList());
        Assert.Equal(events.Count, events.Select(e => e.EventId).Distinct().Count());

        var last = JsonDocument.Parse(events[^1].PayloadJson).RootElement;
        Assert.Equal("FACILITY_BOOKING_SUBMITTED", last.GetProperty("eventType").GetString());
        Assert.Equal(ServicingPortalEvent.SchemaVersion, last.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("BOOKING", last.GetProperty("family").GetString());
        Assert.Equal("corr-booking-1", last.GetProperty("correlationId").GetString());
        Assert.Equal(h.FacilityReference, last.GetProperty("facilityReference").GetString());
        var booking = last.GetProperty("booking");
        Assert.Equal("CRMS", booking.GetProperty("sourceSystem").GetString());
        Assert.Equal(approved.Reference, booking.GetProperty("bookingRequestReference").GetString());
        Assert.Equal(approved.OfferId, booking.GetProperty("offerId").GetGuid());
        Assert.True(booking.GetProperty("stateVersion").GetInt32() > 0);

        // Each sits in the RH-SHF outbox, which the dispatcher retries until the portal takes it (BK-23).
        await using var db = h.Ctx();
        var outbox = await db.RhshfCallbackAttempts.AsNoTracking().Where(a => a.ServicingPortalEventId != null).ToListAsync();
        Assert.Equal(events.Count, outbox.Count);
        Assert.All(outbox, a => Assert.True(a.IsServicingUpdate));
    }

    [Fact]
    public async Task EVT_BK_A_drawdown_confirmation_and_a_reconciliation_raise_their_updates()
    {
        var h = new BookingHarness(nameof(EVT_BK_A_drawdown_confirmation_and_a_reconciliation_raise_their_updates));
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker, FinancialSwitchNames.FacilityBookingReconciliation,
            FinancialSwitchNames.FacilityBookingEvents, FinancialSwitchNames.ServicingPortalEventsEnabled);
        await h.ApprovedRequestAsync();
        h.Sim.TimeoutAfterCommit("disburse");
        for (var i = 0; i < 10; i++) h.Sim.RejectNext("read", HttpStatusCode.ServiceUnavailable, "down");
        await h.BookAsync();
        h.Sim.ClearFaults();
        await h.ResolveAsync((await h.FacilityAsync())!.Id);

        var types = (await h.PortalEventsAsync()).Select(e => e.EventType).ToList();

        Assert.Contains(RhshfCallbackEventType.FacilityBookingReconciliationRequired, types);
        Assert.Contains(RhshfCallbackEventType.FacilityReconciled, types);
        Assert.Single(types, t => t == RhshfCallbackEventType.FacilityBookingReconciliationRequired);
    }

    [Fact]
    public async Task EVT_BK_With_the_switch_off_no_booking_update_is_raised()
    {
        var h = await OnAsync(nameof(EVT_BK_With_the_switch_off_no_booking_update_is_raised), eventsOn: false);

        await h.ApprovedRequestAsync();
        await h.BookAsync();

        Assert.Empty(await h.PortalEventsAsync());
    }

    [Fact]
    public async Task BK_12_The_same_step_raised_twice_is_one_update()
    {
        var h = await OnAsync(nameof(BK_12_The_same_step_raised_twice_is_one_update));
        var approved = await h.ApprovedRequestAsync();

        await using (var db = h.Ctx())
        {
            var facility = (await new Persistence.Repositories.Servicing.CreditFacilityRepository(db).GetByIdAsync(approved.FacilityId))!;
            var request = (await new Persistence.Repositories.Servicing.FacilityBookingRequestRepository(db).GetByIdAsync(approved.Id))!;
            await h.Events(db).RaiseAsync(facility, RhshfCallbackEventType.FacilityBookingApproved, request);
            await h.Events(db).RaiseAsync(facility, RhshfCallbackEventType.FacilityBookingApproved, request);
        }

        Assert.Single(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.FacilityBookingApproved);
    }

    private sealed class FlakyPartner(int failures) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(Calls <= failures ? HttpStatusCode.BadGateway : HttpStatusCode.OK));
        }
    }

    private static NampCallbackService Partner(FlakyPartner partner, ProgrammeSwitches switches) => new(
        new HttpClient(partner), Options.Create(new NampSettings { CallbackUrl = "https://pays.example/callback" }),
        NullLogger<NampCallbackService>.Instance, switches, [TimeSpan.Zero, TimeSpan.Zero]);

    [Fact]
    public async Task BK_23_The_NAMP_partner_update_is_retried_when_it_fails_and_sent_once_while_the_switch_is_off()
    {
        var on = new ProgrammeSwitches();
        on.On[FinancialSwitchNames.FacilityBookingEvents] = null;
        var flakyOn = new FlakyPartner(failures: 2);
        var flakyOff = new FlakyPartner(failures: 2);

        await Partner(flakyOn, on).SendCallbackAsync("PAYS-0042", NampCallbackStatus.Active);
        await Partner(flakyOff, new ProgrammeSwitches()).SendCallbackAsync("PAYS-0042", NampCallbackStatus.Active);

        Assert.Equal(3, flakyOn.Calls);
        Assert.Equal(1, flakyOff.Calls);
    }
}
