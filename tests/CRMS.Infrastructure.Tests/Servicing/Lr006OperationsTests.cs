using System.Text.Json;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Rhshf;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// The operating side of the CRMS-LR-006 and LR-005 rows Wave A left partial: a booked case with no facility
/// is detected (L6-RECDET), the outbox's lag and give-ups can be watched (L6-PERF), one read's updates share
/// its correlation id and a retry resends the same event (L6-TECH), and every event is classified and marked
/// (LR-005 SL-EV).
/// </summary>
public class Lr006OperationsTests
{
    private sealed class Failing : IRhshfCallbackService
    {
        public Task<RhshfCallbackSendResult> SendAsync(string callbackUrl, object payload, CancellationToken ct = default) =>
            Task.FromResult(new RhshfCallbackSendResult(false, null, "The operation was canceled (timeout)."));
    }

    private static RhshfCallbackDispatcher Dispatcher(ServicingReadBackHarness h, IRhshfCallbackService callback) =>
        new(h.Db, new RhshfCreditProfileRepository(h.Db), new RhshfCallbackAttemptRepository(h.Db), new RhshfOfferRepository(h.Db),
            callback, h.Db, new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance,
            new CreditFacilityRepository(h.Db), h.Switches);

    [Fact]
    public async Task L6_RECDET_A_case_booked_in_core_banking_with_no_facility_is_held_until_it_has_one()
    {
        var h = new ServicingReadBackHarness(nameof(L6_RECDET_A_case_booked_in_core_banking_with_no_facility_is_held_until_it_has_one));
        var orphan = FacilityTestCases.RhshfDisbursed(999, "LN-999");
        h.Db.RhshfCreditProfiles.Add(orphan);
        await h.Db.SaveChangesAsync();

        await h.Job().RunAsync(ServicingReconciliationTrigger.Manual, null, "test");

        var x = Assert.Single(h.Db.ServicingReconciliationExceptions.Where(e => e.ExceptionType == ServicingExceptionType.FacilityMissing));
        Assert.Equal($"{orphan.Reference}-C1", x.FacilityReference);
        Assert.Equal(ServicingExceptionStatus.Open, x.Status);
        Assert.Contains("loan 999", x.Detail);

        // The facility is recorded (by the back-fill or a person); the next run finds it and the difference clears.
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(orphan, 1, FacilityTestCases.RhshfAmount, null, null)).Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.BackFilled, null, null, CbsLoanId: 999));
        h.Db.CreditFacilities.Add(facility);
        await h.Db.SaveChangesAsync();
        await h.Job().RunAsync(ServicingReconciliationTrigger.Manual, null, "test");

        Assert.Equal(ServicingExceptionStatus.Cleared,
            h.Db.ServicingReconciliationExceptions.Single(e => e.ExceptionType == ServicingExceptionType.FacilityMissing).Status);
    }

    [Fact]
    public async Task L6_PERF_The_outbox_shows_what_waits_since_when_and_what_was_given_up()
    {
        var h = new ServicingReadBackHarness(nameof(L6_PERF_The_outbox_shows_what_waits_since_when_and_what_was_given_up));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();

        var waiting = await h.Repo.GetOutboxHealthAsync();
        Assert.True(waiting.Waiting >= 3); // FACILITY_BOOKED, the repayment and the balance
        Assert.NotNull(waiting.OldestWaitingSince);
        Assert.Equal(0, waiting.GivenUp);

        // FACILITY_BOOKED fails every attempt: after the last, it is given up and counted, never dropped silently.
        var dispatcher = Dispatcher(h, new Failing());
        var attempt = h.Db.RhshfCallbackAttempts.Single(a => a.EventType == RhshfCallbackEventType.FacilityBooked);
        for (var i = 0; i < RhshfCallbackDispatcher.MaxAttempts; i++)
        {
            await dispatcher.ProcessAttemptAsync(attempt.Id);
            attempt = h.Db.RhshfCallbackAttempts.Where(a => a.EventId == attempt.EventId).OrderByDescending(a => a.AttemptNumber).First();
        }

        var after = await h.Repo.GetOutboxHealthAsync();
        Assert.Equal(1, after.GivenUp);
        Assert.Equal(RhshfCallbackDispatcher.MaxAttempts, h.Db.RhshfCallbackAttempts.Count(a => a.EventType == RhshfCallbackEventType.FacilityBooked));
    }

    [Fact]
    public async Task L6_TECH_One_reads_updates_share_its_correlation_id_and_a_retry_sends_the_same_event()
    {
        var h = new ServicingReadBackHarness(nameof(L6_TECH_One_reads_updates_share_its_correlation_id_and_a_retry_sends_the_same_event));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));

        var run = await h.Job().RunAsync(ServicingReconciliationTrigger.Manual, null, "test");

        Assert.NotNull(run);
        Assert.All(h.PortalEvents(), e =>
            Assert.Equal(run!.CorrelationId, JsonDocument.Parse(e.PayloadJson).RootElement.GetProperty("correlationId").GetString()));
        Assert.All(h.Events(), e => Assert.Equal(run!.CorrelationId, e.CorrelationId));
        Assert.All(h.Projections(), p => Assert.Equal(run!.CorrelationId, p.CorrelationId));

        // A timeout is retried only because sending the same frozen event again is safe: same event id, same payload.
        var booked = h.Db.RhshfCallbackAttempts.Single(a => a.EventType == RhshfCallbackEventType.FacilityBooked);
        await Dispatcher(h, new Failing()).ProcessAttemptAsync(booked.Id);
        var retry = h.Db.RhshfCallbackAttempts.Single(a => a.EventType == RhshfCallbackEventType.FacilityBooked && a.AttemptNumber == 2);
        Assert.Equal(booked.EventId, retry.EventId);
        Assert.True(retry.NextRetryAt > DateTime.UtcNow);
    }

    [Fact]
    public async Task SL_EV_Every_event_is_classified_and_marked_and_a_repayment_and_its_allocation_are_one()
    {
        var h = new ServicingReadBackHarness(nameof(SL_EV_Every_event_is_classified_and_marked_and_a_repayment_and_its_allocation_are_one));
        var undone = h.Repay(300_000m, new DateOnly(2026, 10, 1));
        h.Repay(1_000_000m, new DateOnly(2026, 10, 2));
        h.Sim.Accrue(h.Loan.Id, new DateOnly(2026, 10, 1), 515_000m);
        await h.ReadAsync();
        h.Sim.Undo(h.Loan.Id, undone.Id);
        await h.ReadAsync();
        var facility = h.Db.CreditFacilities.Single(f => f.Id == h.Facility.Id);

        var timeline = LoanEventTimeline.Build(facility, h.Events());

        Assert.Contains(timeline, e => e.Category == "BOOKED" && e.Marking == LoanEventTimeline.Confirmed);
        Assert.Contains(timeline, e => e.Category == "DISBURSED" && e.Marking == LoanEventTimeline.Posted);
        Assert.Contains(timeline, e => e.Category == "ACCRUED");
        Assert.Contains(timeline, e => e.Category == "REVERSED" && e.CbsTransactionId == undone.Id);
        Assert.Contains(timeline, e => e.Category == "ADJUSTED"); // the later repayment's split moved
        Assert.Equal(2, timeline.Count(e => e.Category == "CONFIRMED")); // two repayments, no separate allocation entries
        Assert.All(timeline.Where(e => e.Category != "BOOKED"), e => Assert.Equal(LoanEventTimeline.Posted, e.Marking));
    }
}
