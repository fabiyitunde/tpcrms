using System.Reflection;
using System.Text.Json;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Events.Handlers;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Rhshf;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// CRMS-LR-006 (CRMSQA#10) mandatory test matrix, CRMS half, named after its IDs (INT-001 to INT-025), with the
/// contract rows it proves (L6-BOOK, L6-BOOKVAL, L6-SUPPLY, L6-ORDER). The portal's half of each Both row is
/// the portal team's suite; INT-019 and INT-021 to INT-024 are theirs, and the CRMS's part of them is what
/// it sends and refuses here. Core banking is the simulator; nothing reaches the sandbox.
/// </summary>
public class Lr006ContractTests
{
    private static readonly string[] Contract =
    [
        FinancialSwitchNames.ServicingPortalEventsEnabled, FinancialSwitchNames.ServicingPortalLifecycleUpdates,
        FinancialSwitchNames.ServicingPortalBalanceTotals,
    ];

    private static ServicingReadBackHarness Harness(string name, params string[] on)
    {
        var h = new ServicingReadBackHarness(name);
        foreach (var s in on) h.Switches.On.Add(s);
        return h;
    }

    private static PortalFacilityResolver Resolver(ServicingReadBackHarness h) => new(new CreditFacilityRepository(h.Db), h.Switches);
    private static PortalServicingRequest Ask(ServicingReadBackHarness h, string? facId = null) => new(h.Profile.Reference, facId ?? h.Profile.FacId.ToString());

    private static RhshfCallbackDispatcher Dispatcher(ServicingReadBackHarness h, Capturing callback) =>
        new(h.Db, new RhshfCreditProfileRepository(h.Db), new RhshfCallbackAttemptRepository(h.Db), new RhshfOfferRepository(h.Db),
            callback, h.Db, new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance,
            new CreditFacilityRepository(h.Db), h.Switches);

    private static FacilityBookedCallbackHandler BookedHandler(ServicingReadBackHarness h) =>
        new(new RhshfCallbackAttemptRepository(h.Db), h.Switches, new CreditFacilityRepository(h.Db), h.Db,
            NullLogger<FacilityBookedCallbackHandler>.Instance, h.BookingCheck());

    private static Task Booked(ServicingReadBackHarness h) =>
        BookedHandler(h).HandleAsync(new CreditFacilityBookedEvent(h.Facility.Id, FacilityTrack.Rhshf, h.Profile.Id, h.Facility.Cycle));

    private static JsonElement Payload(ServicingPortalEvent e) => JsonDocument.Parse(e.PayloadJson).RootElement;

    private static List<ServicingPortalEvent> Of(ServicingReadBackHarness h, ServicingPortalEventFamily family) =>
        h.PortalEvents().Where(e => e.Family == family).OrderBy(e => e.FamilyVersion).ToList();

    private static List<ServicingReconciliationException> OpenExceptions(ServicingReadBackHarness h) =>
        h.Db.ServicingReconciliationExceptions.Where(x => x.Status == ServicingExceptionStatus.Open).ToList();

    private sealed class Capturing : IRhshfCallbackService
    {
        public List<object> Sent { get; } = [];
        public Task<RhshfCallbackSendResult> SendAsync(string callbackUrl, object payload, CancellationToken ct = default)
        {
            Sent.Add(payload);
            return Task.FromResult(new RhshfCallbackSendResult(true, 200, null));
        }
    }

    // ── Facility booking (section 5) ────────────────────────────────────────────────────────────

    [Fact]
    public async Task INT_001_A_valid_booking_links_the_FACs_facility_with_every_identifier()
    {
        var h = Harness(nameof(INT_001_A_valid_booking_links_the_FACs_facility_with_every_identifier), Contract);
        await Booked(h);
        var callback = new Capturing();

        await Dispatcher(h, callback).ProcessAttemptAsync(h.Db.RhshfCallbackAttempts.Single().Id);

        var json = JsonSerializer.SerializeToElement(Assert.Single(callback.Sent), RhshfCallbackService.JsonOptions);
        Assert.Equal("FACILITY_BOOKED", json.GetProperty("eventType").GetString());
        var f = json.GetProperty("facility");
        Assert.Equal(FacilityBookingStatus.BookedPendingReconciliation, f.GetProperty("bookingStatus").GetString());
        Assert.Equal(h.Profile.FacId.ToString(), f.GetProperty("facId").GetString());
        Assert.Equal("RH-SHF-DRY-2026", f.GetProperty("programme").GetString());
        Assert.Equal("2026-DRY", f.GetProperty("season").GetString());
        Assert.Equal(h.Profile.Reference, f.GetProperty("caseReference").GetString());
        Assert.Equal(1, f.GetProperty("cycle").GetInt32());
        Assert.Equal(h.Loan.Id, f.GetProperty("cbsLoanId").GetInt64());
        Assert.Equal("FAC", f.GetProperty("participantType").GetString());
        Assert.Equal("NGN", f.GetProperty("currency").GetString());
        Assert.Equal(FacilityTestCases.RhshfAmount, f.GetProperty("approvedAmount").GetDecimal());
        Assert.Equal(JsonValueKind.Array, f.GetProperty("eops").ValueKind);

        // The first read that reconciles moves the booking on, and the portal is told once.
        await h.ReadAsync();
        await h.ReadAsync();
        var amended = Assert.Single(Of(h, ServicingPortalEventFamily.Facility));
        Assert.Equal(RhshfCallbackEventType.FacilityAmended, amended.EventType);
        Assert.Equal(FacilityBookingStatus.BookedReconciled, Payload(amended).GetProperty("facility").GetProperty("bookingStatus").GetString());
    }

    [Fact]
    public async Task INT_001_With_the_lifecycle_switch_off_FACILITY_BOOKED_is_exactly_as_before()
    {
        var h = Harness(nameof(INT_001_With_the_lifecycle_switch_off_FACILITY_BOOKED_is_exactly_as_before),
            FinancialSwitchNames.ServicingPortalEventsEnabled);
        await Booked(h);
        var callback = new Capturing();

        await Dispatcher(h, callback).ProcessAttemptAsync(h.Db.RhshfCallbackAttempts.Single().Id);
        await h.ReadAsync();

        var f = JsonSerializer.SerializeToElement(Assert.Single(callback.Sent), RhshfCallbackService.JsonOptions).GetProperty("facility");
        Assert.False(f.TryGetProperty("bookingStatus", out _));
        Assert.False(f.TryGetProperty("eops", out _));
        Assert.Empty(Of(h, ServicingPortalEventFamily.Facility));
        Assert.Empty(Of(h, ServicingPortalEventFamily.Schedule));
    }

    [Fact]
    public async Task INT_002_An_approved_offer_not_yet_booked_shows_no_facility_to_the_portal()
    {
        var h = Harness(nameof(INT_002_An_approved_offer_not_yet_booked_shows_no_facility_to_the_portal), Contract);
        var offered = FacilityTestCases.RhshfAtDisbursement();
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(offered, offered.CurrentCycleNumber, FacilityTestCases.RhshfAmount, null, null)).Value;
        h.Db.RhshfCreditProfiles.Add(offered);
        h.Db.CreditFacilities.Add(facility);
        await h.Db.SaveChangesAsync();
        var ask = new PortalServicingRequest(offered.Reference, offered.FacId.ToString());

        var read = await new GetPortalFacilityHandler(Resolver(h)).Handle(new GetPortalFacilityQuery(ask));
        var balance = await new GetPortalBalanceHandler(Resolver(h), h.Repo).Handle(new GetPortalBalanceQuery(ask));

        Assert.Equal(PortalServicingRefusal.NotFound, read.Refusal);
        Assert.Equal(PortalServicingRefusal.NotFound, balance.Refusal);
        Assert.Equal(FacilityBookingStatus.BookingRequested, FacilityBookingStatus.Of(facility, null, false));
        Assert.DoesNotContain(h.Db.RhshfCallbackAttempts, a => a.RhshfCreditProfileId == offered.Id);
    }

    [Fact]
    public async Task INT_003_A_booking_naming_another_FAC_is_held_and_nothing_is_sent()
    {
        var h = Harness(nameof(INT_003_A_booking_naming_another_FAC_is_held_and_nothing_is_sent), Contract);
        h.Db.Entry(h.Facility).Property(nameof(CreditFacility.BorrowerPartyId)).CurrentValue = Guid.NewGuid().ToString();
        await h.Db.SaveChangesAsync();
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));

        await Booked(h);
        await h.ReadAsync();

        Assert.Empty(h.Db.RhshfCallbackAttempts);
        Assert.Empty(h.PortalEvents());
        var x = Assert.Single(OpenExceptions(h), e => e.ExceptionType == ServicingExceptionType.FacilityBorrowerMismatch);
        Assert.Equal(h.Profile.FacId.ToString(), x.Expected);
        Assert.Equal(ServicingReconciliationStatus.Mismatch, h.Projections()[^1].ReconciliationStatus);
    }

    [Fact]
    public async Task INT_003_A_FACILITY_BOOKED_already_queued_is_held_at_send_while_the_booking_does_not_match()
    {
        var h = Harness(nameof(INT_003_A_FACILITY_BOOKED_already_queued_is_held_at_send_while_the_booking_does_not_match),
            FinancialSwitchNames.ServicingPortalEventsEnabled);
        await Booked(h); // queued while the lifecycle switch was off
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalLifecycleUpdates);
        h.Db.Entry(h.Facility).Property(nameof(CreditFacility.BorrowerPartyId)).CurrentValue = "FAC-SOMEONE-ELSE";
        await h.Db.SaveChangesAsync();
        await h.ReadAsync();
        var callback = new Capturing();

        var sent = await Dispatcher(h, callback).ProcessAttemptAsync(h.Db.RhshfCallbackAttempts.Single().Id);

        Assert.False(sent);
        Assert.Empty(callback.Sent);
    }

    [Fact]
    public async Task INT_004_A_booking_whose_EOPs_no_longer_add_up_is_held()
    {
        var h = Harness(nameof(INT_004_A_booking_whose_EOPs_no_longer_add_up_is_held), Contract);
        var eops = (List<RhshfFinancingEop>)typeof(RhshfCreditProfile)
            .GetField("_financingEops", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(h.Profile)!;
        eops.Add(new RhshfFinancingEop(h.Profile.Id, new RhshfFinancingEopInput(Guid.NewGuid(), "Rice", "Kano", 600, 30_000_000m, 0, 0, 0, 0,
            30_000_000m, 30_000_000m, "EOP-1", DateTime.UtcNow, 2, "hash-1")));
        eops.Add(new RhshfFinancingEop(h.Profile.Id, new RhshfFinancingEopInput(null, "Maize", "Kano", 600, 20_000_000m, 0, 0, 0, 0,
            20_000_000m, 20_000_000m)));
        await h.Db.SaveChangesAsync();

        await h.ReadAsync();

        var x = Assert.Single(OpenExceptions(h), e => e.ExceptionType == ServicingExceptionType.FacilityEopMismatch);
        Assert.Contains("50,000,000.00 over 2 EOPs, 1 without an EOP id", x.Actual);
        Assert.Empty(h.PortalEvents());
    }

    [Fact]
    public async Task INT_005_A_booking_for_another_season_is_held()
    {
        var h = Harness(nameof(INT_005_A_booking_for_another_season_is_held), Contract);
        h.Db.Entry(h.Facility).Property(nameof(CreditFacility.Season)).CurrentValue = "2025-WET";
        await h.Db.SaveChangesAsync();

        await h.ReadAsync();

        var x = Assert.Single(OpenExceptions(h), e => e.ExceptionType == ServicingExceptionType.FacilitySeasonMismatch);
        Assert.Equal(("2026-DRY", "2025-WET"), (x.Expected, x.Actual));
        Assert.Empty(h.PortalEvents());
    }

    [Fact]
    public async Task INT_006_A_principal_that_differs_from_the_approval_is_never_accepted_silently()
    {
        var h = Harness(nameof(INT_006_A_principal_that_differs_from_the_approval_is_never_accepted_silently), Contract);
        h.Db.Entry(h.Profile).Property(nameof(RhshfCreditProfile.ApprovedAmount)).CurrentValue = 50_000_000m;
        await h.Db.SaveChangesAsync();

        await h.ReadAsync();
        var x = Assert.Single(OpenExceptions(h), e => e.ExceptionType == ServicingExceptionType.FacilityAmountMismatch);
        Assert.Equal(("50,000,000.00", "51,500,000.00"), (x.Expected, x.Actual));
        Assert.Empty(h.PortalEvents());
        // The booked figure is kept as core banking holds it; nothing is adjusted to make them agree.
        Assert.Equal(FacilityTestCases.RhshfAmount, h.Db.CreditFacilities.Single(f => f.Id == h.Facility.Id).BookedPrincipal);

        // Released only by two different people (INT-020 for corrections), and then the next read tells the portal.
        Guid maker = Guid.NewGuid(), checker = Guid.NewGuid();
        Assert.True(x.RequestResolve(maker, "Maker", [Roles.RiskManager], "Approval reduced after booking; core banking is right.", DateTime.UtcNow).IsSuccess);
        Assert.True(x.ConfirmResolve(maker, "Maker", [Roles.RiskManager, Roles.GMFinance], null, DateTime.UtcNow).IsFailure);
        Assert.True(x.ConfirmResolve(checker, "Checker", [Roles.GMFinance], null, DateTime.UtcNow).IsSuccess);
        await h.Db.SaveChangesAsync();
        await h.ReadAsync();

        Assert.NotEmpty(h.PortalEvents());
        Assert.DoesNotContain(OpenExceptions(h), e => e.ExceptionType == ServicingExceptionType.FacilityAmountMismatch);
    }

    [Fact]
    public async Task INT_007_A_duplicate_booking_event_is_applied_once()
    {
        var h = Harness(nameof(INT_007_A_duplicate_booking_event_is_applied_once), Contract);

        await Booked(h);
        await Booked(h);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync(); // the first servicing update would raise FACILITY_BOOKED if it had not been

        var booked = h.Db.RhshfCallbackAttempts.Where(a => a.EventType == RhshfCallbackEventType.FacilityBooked).ToList();
        var one = Assert.Single(booked);
        Assert.Equal(RhshfCallbackAttempt.FacilityBookedEventId(h.Facility.Id), one.EventId);
    }

    [Fact]
    public async Task INT_008_Facility_updates_go_in_one_ordered_stream_and_wait_for_FACILITY_BOOKED()
    {
        var h = Harness(nameof(INT_008_Facility_updates_go_in_one_ordered_stream_and_wait_for_FACILITY_BOOKED), Contract);
        await h.ReadAsync();
        h.Repay(h.Loan.TotalOutstanding, new DateOnly(2026, 12, 1)); // the whole loan: core banking closes it
        await h.ReadAsync();

        var facility = Of(h, ServicingPortalEventFamily.Facility);
        Assert.Equal([RhshfCallbackEventType.FacilityAmended, RhshfCallbackEventType.FacilityClosed, RhshfCallbackEventType.FacilitySettled],
            facility.Select(e => e.EventType));
        Assert.Equal([1, 2, 3], facility.Select(e => e.FamilyVersion));
        Assert.True(Payload(facility[1]).GetProperty("closure").GetProperty("settlementFollows").GetBoolean());

        // Out of order at send time: nothing about the facility goes before FACILITY_BOOKED has.
        var callback = new Capturing();
        var dispatcher = Dispatcher(h, callback);
        var amendedAttempt = h.Db.RhshfCallbackAttempts.Single(a => a.ServicingPortalEventId == facility[0].Id);
        Assert.False(await dispatcher.ProcessAttemptAsync(amendedAttempt.Id));
        var booked = h.Db.RhshfCallbackAttempts.Single(a => a.EventType == RhshfCallbackEventType.FacilityBooked);
        Assert.True(await dispatcher.ProcessAttemptAsync(booked.Id));
        Assert.True(await dispatcher.ProcessAttemptAsync(amendedAttempt.Id));
    }

    // ── Schedule (section 6) ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task L6_SCHED_With_schedule_versions_on_the_recorded_versions_own_the_schedule_family()
    {
        // CRMS-LR-004 sends SCHEDULE_ACTIVATED/SUPERSEDED from the recorded versions; the snapshot-based
        // SCHEDULE_ISSUED/AMENDED would be a second, differently numbered stream, so it stays quiet.
        var h = Harness(nameof(L6_SCHED_With_schedule_versions_on_the_recorded_versions_own_the_schedule_family),
            [.. Contract, FinancialSwitchNames.ScheduleVersionsEnabled]);

        await h.ReadAsync();

        Assert.DoesNotContain(h.PortalEvents(), e => e.EventType is RhshfCallbackEventType.ScheduleIssued or RhshfCallbackEventType.ScheduleAmended);
        Assert.NotEmpty(Of(h, ServicingPortalEventFamily.Balance));
    }

    [Fact]
    public async Task INT_009_A_valid_schedule_is_issued_with_core_bankings_instalments_and_terms()
    {
        var h = Harness(nameof(INT_009_A_valid_schedule_is_issued_with_core_bankings_instalments_and_terms), Contract);

        await h.ReadAsync();

        var issued = Assert.Single(Of(h, ServicingPortalEventFamily.Schedule));
        Assert.Equal(RhshfCallbackEventType.ScheduleIssued, issued.EventType);
        var s = Payload(issued).GetProperty("schedule");
        Assert.Equal(1, s.GetProperty("scheduleVersion").GetInt32());
        Assert.Equal("ACTIVE", s.GetProperty("scheduleStatus").GetString());
        var terms = s.GetProperty("terms");
        Assert.Equal(FacilityTestCases.RhshfAmount, terms.GetProperty("principalBasis").GetDecimal());
        Assert.Equal("Declining Balance", terms.GetProperty("interestMethod").GetString());
        Assert.Equal(12m, terms.GetProperty("annualInterestRate").GetDecimal());
        Assert.Equal("Months", terms.GetProperty("repaymentFrequency").GetString());
        Assert.Equal(3, terms.GetProperty("instalments").GetInt32());
        Assert.Equal(0, terms.GetProperty("graceOnPrincipalPeriods").GetInt32());
        var rows = s.GetProperty("instalments").EnumerateArray().ToList();
        Assert.Equal(h.Loan.Schedule.Count, rows.Count);
        foreach (var (row, sim) in rows.Zip(h.Loan.Schedule))
        {
            Assert.Equal(sim.PrincipalDue, row.GetProperty("principalDue").GetDecimal());
            Assert.Equal(sim.InterestDue, row.GetProperty("interestDue").GetDecimal());
            Assert.Equal(sim.BalanceAfter, row.GetProperty("outstandingScheduledPrincipal").GetDecimal());
        }

        // The schedule read carries the same terms and the principal left after each instalment.
        var read = (await new GetPortalScheduleHandler(Resolver(h), h.Repo, clock: h.Sim.UtcNow).Handle(new GetPortalScheduleQuery(Ask(h)))).Data!;
        Assert.Equal("Declining Balance", read.Terms!.InterestMethod);
        Assert.Equal(0m, read.Periods[^1].OutstandingScheduledPrincipal);
    }

    [Fact]
    public async Task INT_010_A_schedule_amendment_is_a_new_version_and_the_old_one_is_kept()
    {
        var h = Harness(nameof(INT_010_A_schedule_amendment_is_a_new_version_and_the_old_one_is_kept), Contract);
        await h.ReadAsync();

        h.Sim.AddCharge(h.Loan.Id, new DateOnly(2026, 11, 1), 25_000m); // core banking changes what is due
        await h.ReadAsync();

        var schedule = Of(h, ServicingPortalEventFamily.Schedule);
        Assert.Equal([RhshfCallbackEventType.ScheduleIssued, RhshfCallbackEventType.ScheduleAmended], schedule.Select(e => e.EventType));
        var amended = Payload(schedule[1]).GetProperty("schedule");
        Assert.Equal(2, amended.GetProperty("scheduleVersion").GetInt32());
        Assert.Equal(1, amended.GetProperty("supersedesScheduleVersion").GetInt32());
        var history = (await new GetPortalScheduleHistoryHandler(Resolver(h), h.Repo).Handle(new GetPortalScheduleHistoryQuery(Ask(h)))).Data!;
        Assert.Equal([1, 2], history.Versions.Select(v => v.ScheduleVersion));
        Assert.Equal(0m, history.Versions[0].Periods.Sum(p => p.FeesDue)); // version 1 as it was
    }

    [Fact]
    public async Task INT_011_An_older_schedule_can_never_be_sent_after_a_newer_one()
    {
        var h = Harness(nameof(INT_011_An_older_schedule_can_never_be_sent_after_a_newer_one), Contract);
        await h.ReadAsync();
        h.Sim.AddCharge(h.Loan.Id, new DateOnly(2026, 11, 1), 25_000m);
        await h.ReadAsync();

        await h.ReadAsync();
        await h.ReadAsync();

        var schedule = Of(h, ServicingPortalEventFamily.Schedule);
        Assert.Equal(2, schedule.Count);
        var versions = schedule.Select(e => Payload(e).GetProperty("schedule").GetProperty("scheduleVersion").GetInt32()).ToList();
        Assert.Equal(versions.OrderBy(v => v), versions);
        Assert.Equal([1, 2], schedule.Select(e => e.FamilyVersion));
    }

    // ── Repayments and balance (sections 7 to 9) ────────────────────────────────────────────────

    [Fact]
    public async Task INT_012_A_confirmed_repayment_updates_the_projection_and_the_portal_once()
    {
        var h = Harness(nameof(INT_012_A_confirmed_repayment_updates_the_projection_and_the_portal_once), Contract);
        await h.ReadAsync();
        var before = h.Projections()[^1];

        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();

        var after = h.Projections()[^1];
        Assert.Equal(before.ProjectionVersion + 1, after.ProjectionVersion);
        Assert.Equal(1_000_000m, after.ConfirmedRepaymentsTotal);
        Assert.Single(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        var balance = Payload(h.PortalEvents().Last(e => e.EventType == RhshfCallbackEventType.BalanceUpdated)).GetProperty("balance");
        Assert.Equal(1_000_000m, balance.GetProperty("confirmedRepaymentsTotal").GetDecimal());
        Assert.True(balance.TryGetProperty("totals", out _));
    }

    [Fact]
    public async Task INT_013_A_pending_or_failed_debit_leaves_the_confirmed_balance_alone()
    {
        var h = Harness(nameof(INT_013_A_pending_or_failed_debit_leaves_the_confirmed_balance_alone), Contract);
        var owed = h.Loan.TotalOutstanding;

        h.Sim.RunStandingInstructions(new DateOnly(2026, 12, 1)); // no money in the account: nothing is taken
        await h.ReadAsync();

        var after = h.Projections()[^1];
        Assert.Equal(0m, after.ConfirmedRepaymentsTotal);
        Assert.Equal(owed, after.TotalOutstanding);
        Assert.DoesNotContain(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        Assert.Single(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentDebitFailed);
    }

    [Fact]
    public async Task INT_014_A_repayment_read_again_is_told_once_under_one_event_id()
    {
        var h = Harness(nameof(INT_014_A_repayment_read_again_is_told_once_under_one_event_id), Contract);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));

        await h.ReadAsync();
        await h.ReadAsync();
        await h.ReadAsync();

        var confirmed = Assert.Single(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        Assert.Single(h.Db.RhshfCallbackAttempts, a => a.ServicingPortalEventId == confirmed.Id);
        Assert.Single(h.Events(), e => e.EventType == LoanFinancialEventType.Repayment);
    }

    [Fact]
    public async Task INT_015_A_reversal_restores_the_balance_and_names_the_repayment_it_undoes()
    {
        var h = Harness(nameof(INT_015_A_reversal_restores_the_balance_and_names_the_repayment_it_undoes), Contract);
        await h.ReadAsync();
        var before = h.Projections()[^1];
        var paid = h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();

        h.Sim.Undo(h.Loan.Id, paid.Id);
        await h.ReadAsync();

        var after = h.Projections()[^1];
        Assert.Equal(before.TotalOutstanding, after.TotalOutstanding);
        Assert.Equal(before.OutstandingPrincipal, after.OutstandingPrincipal);
        Assert.Equal(1_000_000m, after.ReversedRepaymentsTotal);
        var confirmed = h.PortalEvents().Single(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        var reversed = Payload(h.PortalEvents().Single(e => e.EventType == RhshfCallbackEventType.RepaymentReversed)).GetProperty("reversal");
        Assert.Equal(confirmed.EventId, reversed.GetProperty("originalEventId").GetString());
    }

    [Fact]
    public async Task INT_016_A_booking_whose_outcome_is_unknown_is_held_and_its_repayments_with_it()
    {
        var h = Harness(nameof(INT_016_A_booking_whose_outcome_is_unknown_is_held_and_its_repayments_with_it), Contract);
        var unknown = CreditFacility.Create(FacilityOrigins.ForRhshf(h.Profile, 2, 1m, null, null)).Value;
        unknown.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.OutcomeUnconfirmed, null, null));
        Assert.Equal(FacilityBookingStatus.BookingUnknown, FacilityBookingStatus.Of(unknown, null, false));

        // A loan whose record does not agree with core banking holds its repayments back from the portal.
        var held = new ServicingReadBackHarness(nameof(INT_016_A_booking_whose_outcome_is_unknown_is_held_and_its_repayments_with_it) + "2",
            recordedDrawn: FacilityTestCases.RhshfAmount - 1m);
        foreach (var s in Contract) held.Switches.On.Add(s);
        held.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await held.ReadAsync();

        Assert.DoesNotContain(held.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        Assert.Equal(ServicingReconciliationStatus.Mismatch, held.Projections()[^1].ReconciliationStatus);
    }

    [Fact]
    public async Task INT_017_Core_banking_unavailable_assumes_no_success_and_sends_no_figures()
    {
        var h = Harness(nameof(INT_017_Core_banking_unavailable_assumes_no_success_and_sends_no_figures), Contract);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        h.Cbs.Down = true;

        await h.ReadAsync();

        Assert.Empty(h.Events());
        Assert.Empty(h.PortalEvents());
        var b = (await new GetPortalBalanceHandler(Resolver(h), h.Repo).Handle(new GetPortalBalanceQuery(Ask(h)))).Data!;
        Assert.False(b.Available);
        Assert.Null(b.TotalOutstanding);
        Assert.Null(b.ConfirmedRepaymentsTotal);
    }

    [Fact]
    public async Task INT_018_A_balance_older_than_the_freshness_limit_is_STALE_with_a_warning()
    {
        var h = Harness(nameof(INT_018_A_balance_older_than_the_freshness_limit_is_STALE_with_a_warning));
        await h.ReadAsync();
        var asOf = h.Projections()[^1].AsOf;

        var fresh = (await new GetPortalBalanceHandler(Resolver(h), h.Repo, clock: () => asOf.AddHours(23))
            .Handle(new GetPortalBalanceQuery(Ask(h)))).Data!;
        var stale = (await new GetPortalBalanceHandler(Resolver(h), h.Repo, clock: () => asOf.AddHours(25))
            .Handle(new GetPortalBalanceQuery(Ask(h)))).Data!;
        var schedule = (await new GetPortalScheduleHandler(Resolver(h), h.Repo, clock: () => asOf.AddHours(25))
            .Handle(new GetPortalScheduleQuery(Ask(h)))).Data!;

        Assert.False(fresh.IsStale);
        Assert.Equal("CLEAN", fresh.ReconciliationStatus);
        Assert.True(stale.IsStale);
        Assert.Equal("STALE", stale.ReconciliationStatus);
        Assert.Equal("These figures are more than 24 hours old.", stale.Message);
        Assert.NotNull(stale.TotalOutstanding); // shown, with the warning, never zeroed
        Assert.True(schedule.IsStale);
        Assert.Equal("STALE", schedule.ReconciliationStatus);
    }

    [Fact]
    public async Task INT_019_Another_FACs_case_is_refused_on_every_read_the_same_way()
    {
        var h = Harness(nameof(INT_019_Another_FACs_case_is_refused_on_every_read_the_same_way), Contract);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var other = Ask(h, Guid.NewGuid().ToString());
        var r = Resolver(h);

        var refusals = new PortalServicingRefusal?[]
        {
            (await new GetPortalFacilityHandler(r).Handle(new GetPortalFacilityQuery(other))).Refusal,
            (await new GetPortalScheduleHandler(r, h.Repo).Handle(new GetPortalScheduleQuery(other))).Refusal,
            (await new GetPortalScheduleHistoryHandler(r, h.Repo).Handle(new GetPortalScheduleHistoryQuery(other))).Refusal,
            (await new GetPortalBalanceHandler(r, h.Repo).Handle(new GetPortalBalanceQuery(other))).Refusal,
            (await new GetPortalRepaymentsHandler(r, h.Repo).Handle(new GetPortalRepaymentsQuery(other))).Refusal,
            (await new GetPortalReconciliationHandler(r, h.Repo).Handle(new GetPortalReconciliationQuery(other))).Refusal,
        };

        Assert.All(refusals, x => Assert.Equal(PortalServicingRefusal.NotFound, x));
    }

    [Fact]
    public async Task INT_021_to_INT_024_and_L6_SUPPLY_No_CRMS_update_carries_a_supply_distribution_or_season_instruction()
    {
        var h = Harness(nameof(INT_021_to_INT_024_and_L6_SUPPLY_No_CRMS_update_carries_a_supply_distribution_or_season_instruction), Contract);
        await Booked(h);
        await h.ReadAsync();
        h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1));
        var paid = h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        h.Sim.Undo(h.Loan.Id, paid.Id);
        h.Sim.AddCharge(h.Loan.Id, new DateOnly(2026, 11, 1), 1_000m);
        await h.ReadAsync();
        h.Repay(h.Loan.TotalOutstanding, new DateOnly(2026, 12, 1));
        await h.ReadAsync();
        var callback = new Capturing();
        await Dispatcher(h, callback).ProcessAttemptAsync(h.Db.RhshfCallbackAttempts.Single(a => a.EventType == RhshfCallbackEventType.FacilityBooked).Id);

        var bodies = h.PortalEvents().Select(e => e.PayloadJson)
            .Append(JsonSerializer.Serialize(callback.Sent.Single(), RhshfCallbackService.JsonOptions)).ToList();
        // Every update type the CRMS sends: repayment, reversal, failed debit, balance, the facility and schedule families.
        Assert.True(h.PortalEvents().Select(e => e.EventType).Distinct().Count() >= 8);
        string[] forbidden = ["supply", "supplier", "distribution", "approvedtosupply", "paymentbatch", "invoice", "eligib", "wetseason", "dryseason"];
        foreach (var body in bodies)
            foreach (var name in PropertyNames(JsonDocument.Parse(body).RootElement))
                Assert.DoesNotContain(forbidden, f => name.Contains(f, StringComparison.OrdinalIgnoreCase));
        // The case's credit status is reported as it always was: FACILITY_BOOKED does not restate it as approval to supply.
        Assert.Equal("FACILITY_BOOKED", JsonDocument.Parse(bodies[^1]).RootElement.GetProperty("eventType").GetString());
    }

    [Fact]
    public async Task L6_ORDER_and_L6_IDS_Every_update_is_schema_version_1_with_its_family_version_programme_and_participant_type()
    {
        var h = Harness(nameof(L6_ORDER_and_L6_IDS_Every_update_is_schema_version_1_with_its_family_version_programme_and_participant_type), Contract);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        h.Sim.AddCharge(h.Loan.Id, new DateOnly(2026, 11, 1), 1_000m);
        await h.ReadAsync();

        var events = h.PortalEvents();
        Assert.NotEmpty(events);
        foreach (var e in events)
        {
            var p = Payload(e);
            // The portal holds anything above version 1 unapplied until it knows it; every update today is 1.
            Assert.Equal(ServicingPortalEvent.SchemaVersion, p.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(1, ServicingPortalEvent.SchemaVersion);
            Assert.Equal(ServicingPortalVocabulary.Family(e.Family), p.GetProperty("family").GetString());
            Assert.Equal(e.FamilyVersion, p.GetProperty("familyVersion").GetInt32());
            Assert.Equal("RH-SHF-DRY-2026", p.GetProperty("programme").GetString());
            Assert.Equal("FAC", p.GetProperty("participantType").GetString());
            Assert.Equal(h.Facility.FacilityReference, p.GetProperty("facilityReference").GetString());
            Assert.False(p.TryGetProperty("borrowerName", out _)); // names are never keys, and never sent
        }
        // Each family counts from 1 with no gap.
        foreach (var family in events.GroupBy(e => e.Family))
            Assert.Equal(Enumerable.Range(1, family.Count()), family.Select(e => e.FamilyVersion).OrderBy(v => v));
    }

    private static IEnumerable<string> PropertyNames(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().SelectMany(p => PropertyNames(p.Value).Prepend(p.Name)),
        JsonValueKind.Array => e.EnumerateArray().SelectMany(PropertyNames),
        _ => [],
    };

    // ── L6-BOOK ─────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(FacilityBookingOutcome.Disbursed, true, false, FacilityBookingStatus.BookedReconciled)]
    [InlineData(FacilityBookingOutcome.Disbursed, false, false, FacilityBookingStatus.BookedPendingReconciliation)]
    [InlineData(FacilityBookingOutcome.Disbursed, true, true, FacilityBookingStatus.BookedPendingReconciliation)]
    [InlineData(FacilityBookingOutcome.CreatedNotDisbursed, true, false, FacilityBookingStatus.BookingPending)]
    [InlineData(FacilityBookingOutcome.AwaitingCoreBankingApproval, false, false, FacilityBookingStatus.BookingPending)]
    [InlineData(FacilityBookingOutcome.OutcomeUnconfirmed, false, false, FacilityBookingStatus.BookingUnknown)]
    [InlineData(FacilityBookingOutcome.Failed, false, false, FacilityBookingStatus.BookingRejected)]
    public void L6_BOOK_Each_facility_state_maps_to_one_booking_status_and_an_offer_is_never_booked(
        FacilityBookingOutcome outcome, bool reconciled, bool openBookingDifference, string expected)
    {
        var profile = FacilityTestCases.RhshfAtDisbursement();
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, 1, 1m, null, null)).Value;
        Assert.Equal(FacilityBookingStatus.BookingRequested, FacilityBookingStatus.Of(facility, null, false));

        facility.RecordAttempt(new FacilityBookingAttemptDetails(outcome, null, null,
            CbsLoanId: outcome == FacilityBookingOutcome.Failed ? null : 5, CoreBankingApproved: true));

        Assert.Equal(expected, FacilityBookingStatus.Of(facility, reconciled ? DateTime.UtcNow : null, openBookingDifference));
    }
}
