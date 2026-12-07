using System.Text.Json;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Rhshf;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// Reading booked loans back from core banking (CRMS-LR-005, LR-006, LR-010) against the simulator:
/// the transaction mirror, the balance projection, the reconciliation and the portal updates.
/// </summary>
public class LoanServicingSyncTests
{
    // ── Mirror: idempotent, append-only ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Reading_twice_records_each_transaction_once()
    {
        var h = new ServicingReadBackHarness(nameof(Reading_twice_records_each_transaction_once));
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));

        var first = await h.ReadAsync();
        var second = await h.ReadAsync();

        Assert.Equal(2, first.EventsAdded);
        Assert.Equal(0, second.EventsAdded);
        Assert.Equal(2, h.Events().Count);
        Assert.Single(h.Projections()); // nothing changed, so no new version
    }

    [Fact]
    public async Task A_reversal_appends_a_compensating_row_and_never_edits_the_original()
    {
        var h = new ServicingReadBackHarness(nameof(A_reversal_appends_a_compensating_row_and_never_edits_the_original));
        var tx = h.Repay(2_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var original = h.Events().Single(e => e.CbsTransactionId == tx.Id);
        var split = original.Split;

        h.Sim.Undo(h.Loan.Id, tx.Id);
        var counts = await h.ReadAsync();
        await h.ReadAsync(); // reading again adds no second reversal

        var rows = h.Events().Where(e => e.CbsTransactionId == tx.Id).ToList();
        Assert.Equal(1, counts.ReversalsAdded);
        Assert.Equal(2, rows.Count);
        Assert.True(rows[0].IsReversed);
        Assert.Equal(split, rows[0].Split); // the original's amounts are untouched
        Assert.Equal(LoanFinancialEventType.Reversal, rows[1].EventType);
        Assert.Equal(rows[0].Id, rows[1].RelatesToEventId);
        Assert.True(LoanEventLedger.Net(rows).IsZero);
    }

    [Fact]
    public async Task A_replay_that_moves_a_later_repayments_split_is_recorded_as_an_adjustment()
    {
        var h = new ServicingReadBackHarness(nameof(A_replay_that_moves_a_later_repayments_split_is_recorded_as_an_adjustment));
        var early = h.Repay(5_000_000m, new DateOnly(2026, 10, 1));
        var later = h.Repay(5_000_000m, new DateOnly(2026, 10, 15));
        await h.ReadAsync();
        var laterBefore = h.Events().Single(e => e.CbsTransactionId == later.Id).Split;

        h.Sim.Undo(h.Loan.Id, early.Id); // core banking replays: the later repayment now pays the earliest interest
        var counts = await h.ReadAsync();

        var laterRows = h.Events().Where(e => e.CbsTransactionId == later.Id).ToList();
        Assert.Equal(1, counts.AdjustmentsAdded);
        Assert.Equal(laterBefore, laterRows[0].Split);
        Assert.Equal(LoanFinancialEventType.RepaymentAdjustment, laterRows[1].EventType);
        var now = h.Sim.TransactionsOf(h.Loan.Id).Single(t => t.Id == later.Id);
        var net = LoanEventLedger.Net(laterRows);
        Assert.Equal((now.Amount, now.PrincipalPortion, now.InterestPortion), (net.Amount, net.Principal, net.Interest));
        Assert.Equal(ServicingReconciliationStatus.Clean, h.Projections()[^1].ReconciliationStatus);
    }

    [Fact]
    public async Task Channels_tell_standing_instruction_teller_and_grain_apart()
    {
        var h = new ServicingReadBackHarness(nameof(Channels_tell_standing_instruction_teller_and_grain_apart), savings: 100_000_000m);
        h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1));
        var teller = h.Repay(10_000m, new DateOnly(2026, 10, 5), SimPaymentType.Cash);
        var grain = h.Repay(20_000m, new DateOnly(2026, 10, 6), SimPaymentType.GmpOffset);

        await h.ReadAsync();

        var repayments = h.Events().Where(e => e.EventType == LoanFinancialEventType.Repayment).ToList();
        Assert.Equal(RepaymentChannel.StandingInstruction, repayments.Single(e => e.ValueDate == new DateOnly(2026, 10, 1)).Channel);
        Assert.Equal(RepaymentChannel.Teller, repayments.Single(e => e.CbsTransactionId == teller.Id).Channel);
        Assert.Equal(RepaymentChannel.GrainOffset, repayments.Single(e => e.CbsTransactionId == grain.Id).Channel);
    }

    // ── Projection ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_projection_takes_core_bankings_figures_and_versions_only_on_change()
    {
        var h = new ServicingReadBackHarness(nameof(The_projection_takes_core_bankings_figures_and_versions_only_on_change));
        await h.ReadAsync();
        h.Repay(1_500_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();

        var p = h.Projections();
        Assert.Equal([1, 2], p.Select(x => x.ProjectionVersion));
        var latest = p[^1];
        Assert.Equal(ServicingReconciliationStatus.Clean, latest.ReconciliationStatus);
        Assert.Equal(h.Loan.PrincipalOutstanding, latest.OutstandingPrincipal);
        Assert.Equal(h.Loan.TotalOutstanding, latest.TotalOutstanding);
        Assert.Equal(Math.Round(ServicingReadBackHarness.Principal, 2), latest.DrawnPrincipal);
        Assert.Equal(1_500_000m, latest.ConfirmedRepaymentsTotal);
        Assert.NotNull(latest.ScheduleHash);
        Assert.Equal(p[0].ScheduleHash, latest.ScheduleHash); // a payment is not a new schedule
        Assert.Equal(h.Sim.TransactionsOf(h.Loan.Id).Max(t => t.Id), latest.LastCbsTransactionId);
    }

    [Fact]
    public async Task When_core_banking_cannot_be_read_the_projection_is_unavailable_and_never_zero()
    {
        var h = new ServicingReadBackHarness(nameof(When_core_banking_cannot_be_read_the_projection_is_unavailable_and_never_zero));
        await h.ReadAsync();
        h.Cbs.Down = true;

        var counts = await h.ReadAsync();
        await h.ReadAsync(); // still down: the same unavailable snapshot, moved on

        Assert.True(counts.Unavailable);
        var p = h.Projections();
        Assert.Equal(2, p.Count);
        var down = p[^1];
        Assert.Equal(ServicingReconciliationStatus.Unavailable, down.ReconciliationStatus);
        Assert.Null(down.OutstandingPrincipal);
        Assert.Null(down.TotalOutstanding);
        Assert.Null(down.DrawnPrincipal);
        Assert.Contains("did not answer", down.UnavailableReason);
        Assert.NotNull(p[0].OutstandingPrincipal); // the last good figures are kept, not overwritten
        var exception = Assert.Single(h.Db.ServicingReconciliationExceptions.ToList());
        Assert.Equal(ServicingExceptionType.CoreBankingUnavailable, exception.ExceptionType);
        Assert.Equal(2, exception.Occurrences);
    }

    // ── Reconciliation ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch()
    {
        // The CRMS recorded less drawn than core banking disbursed.
        var h = new ServicingReadBackHarness(nameof(A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch),
            recordedDrawn: ServicingReadBackHarness.Principal - 1_000m);

        var counts = await h.ReadAsync();
        await h.ReadAsync();

        Assert.False(counts.Clean);
        Assert.Equal(ServicingReconciliationStatus.Mismatch, h.Projections()[^1].ReconciliationStatus);
        var x = h.Db.ServicingReconciliationExceptions.Single(e => e.ExceptionType == ServicingExceptionType.DrawnPrincipalMismatch);
        Assert.Equal(ServicingExceptionStatus.Open, x.Status);
        Assert.Equal(ServicingExceptionSeverity.High, x.Severity);
        Assert.Equal(ServicingReconciliationRules.Money(ServicingReadBackHarness.Principal - 1_000m), x.Expected);
        Assert.Equal(ServicingReconciliationRules.Money(ServicingReadBackHarness.Principal), x.Actual);
        Assert.Equal(2, x.Occurrences); // found again, not duplicated
        Assert.Equal(ServicingReadBackHarness.Principal - 1_000m, h.Facility.DrawnPrincipal); // nothing adjusted
    }

    [Fact]
    public async Task Without_the_reconciliation_switch_a_read_records_no_exception_but_still_shows_the_mismatch()
    {
        var h = new ServicingReadBackHarness(nameof(Without_the_reconciliation_switch_a_read_records_no_exception_but_still_shows_the_mismatch),
            recordedDrawn: 1m);

        await h.ReadAsync(reconcile: false);

        Assert.Empty(h.Db.ServicingReconciliationExceptions.ToList());
        Assert.Equal(ServicingReconciliationStatus.Mismatch, h.Projections()[^1].ReconciliationStatus);
    }

    [Fact]
    public async Task An_overpaid_loan_is_held()
    {
        var h = new ServicingReadBackHarness(nameof(An_overpaid_loan_is_held));
        h.Repay(ServicingReadBackHarness.Principal * 2, new DateOnly(2026, 10, 1));

        await h.ReadAsync();

        Assert.Contains(h.Db.ServicingReconciliationExceptions.ToList(), x => x.ExceptionType == ServicingExceptionType.LoanOverpaid);
        Assert.True(h.Projections()[^1].OverpaidCredit > 0);
        Assert.Equal(CreditFacilityStatus.Active, h.Facility.Status); // not settled while held
    }

    [Fact]
    public async Task A_failed_nightly_debit_is_recorded_once_and_changes_no_balance()
    {
        var h = new ServicingReadBackHarness(nameof(A_failed_nightly_debit_is_recorded_once_and_changes_no_balance), savings: 10m);
        h.Sim.UtcNow = () => new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        var before = h.Projections()[^1].TotalOutstanding;
        h.Sim.UtcNow = () => new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        h.Sim.RunStandingInstructions(new DateOnly(2026, 12, 1)); // after the last day already read

        var first = await h.ReadAsync();
        var second = await h.ReadAsync();

        Assert.Equal(1, first.DebitFailuresAdded);
        Assert.Equal(0, second.DebitFailuresAdded);
        var failure = Assert.Single(h.Db.ServicingDebitFailures.ToList());
        Assert.Equal(new DateOnly(2026, 12, 1), failure.ExecutionDate);
        Assert.Contains("Insufficient", failure.Reason);
        Assert.Equal(before, h.Projections()[^1].TotalOutstanding);
    }

    [Fact]
    public async Task A_loan_core_banking_closed_and_that_reconciles_is_settled()
    {
        var h = new ServicingReadBackHarness(nameof(A_loan_core_banking_closed_and_that_reconciles_is_settled));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Repay(h.Loan.TotalOutstanding, new DateOnly(2026, 10, 1));

        await h.ReadAsync();
        await h.ReadAsync();

        Assert.Equal(CreditFacilityStatus.Settled, h.Facility.Status);
        Assert.Single(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.FacilitySettled);
    }

    // ── Portal updates ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task With_portal_events_off_nothing_is_raised()
    {
        var h = new ServicingReadBackHarness(nameof(With_portal_events_off_nothing_is_raised));
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));

        await h.ReadAsync();

        Assert.Empty(h.PortalEvents());
        Assert.Empty(h.Db.RhshfCallbackAttempts.ToList());
    }

    [Fact]
    public async Task A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source()
    {
        var h = new ServicingReadBackHarness(nameof(A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        var tx = h.Repay(1_000_000m, new DateOnly(2026, 10, 1), SimPaymentType.Cash);

        await h.ReadAsync();
        await h.ReadAsync();

        var confirmed = Assert.Single(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        using var doc = JsonDocument.Parse(confirmed.PayloadJson);
        var root = doc.RootElement;
        Assert.Equal("REPAYMENT_CONFIRMED", root.GetProperty("eventType").GetString());
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("REPAYMENT", root.GetProperty("family").GetString());
        Assert.Equal(1, root.GetProperty("familyVersion").GetInt32());
        Assert.Equal("RH-SHF-DRY-2026", root.GetProperty("programme").GetString());
        Assert.Equal("FAC", root.GetProperty("participantType").GetString());
        Assert.Equal(h.Profile.FacId.ToString(), root.GetProperty("facId").GetString());
        var r = root.GetProperty("repayment");
        Assert.Equal(tx.Id, r.GetProperty("cbsTransactionId").GetInt64());
        Assert.Equal(1_000_000m, r.GetProperty("received").GetDecimal());
        Assert.Equal(r.GetProperty("received").GetDecimal(), r.GetProperty("applied").GetDecimal() + r.GetProperty("unapplied").GetDecimal());
        Assert.Equal("CASH", r.GetProperty("source").GetString());
        Assert.Equal("TELLER", r.GetProperty("channel").GetString());
        Assert.Equal("POSTED", r.GetProperty("postingStatus").GetString());

        var attempt = Assert.Single(h.Db.RhshfCallbackAttempts.ToList(), a => a.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        Assert.Equal(confirmed.Id, attempt.ServicingPortalEventId);
        Assert.Equal(confirmed.EventId, attempt.EventId);
        Assert.Equal(confirmed.EventId, root.GetProperty("eventId").GetString());
    }

    [Fact]
    public async Task A_repayment_is_held_back_from_the_portal_while_the_loan_does_not_reconcile()
    {
        var h = new ServicingReadBackHarness(nameof(A_repayment_is_held_back_from_the_portal_while_the_loan_does_not_reconcile), recordedDrawn: 1m);
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));

        await h.ReadAsync();

        Assert.DoesNotContain(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        Assert.Contains(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.BalanceUpdated);
    }

    [Fact]
    public async Task A_reversal_is_sent_naming_the_repayment_it_undoes()
    {
        var h = new ServicingReadBackHarness(nameof(A_reversal_is_sent_naming_the_repayment_it_undoes));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        var tx = h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        h.Sim.Undo(h.Loan.Id, tx.Id);

        await h.ReadAsync();
        await h.ReadAsync();

        var confirmed = h.PortalEvents().Single(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        var reversed = Assert.Single(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentReversed);
        using var doc = JsonDocument.Parse(reversed.PayloadJson);
        var rev = doc.RootElement.GetProperty("reversal");
        Assert.Equal(tx.Id, rev.GetProperty("originalCbsTransactionId").GetInt64());
        Assert.Equal(confirmed.EventId, rev.GetProperty("originalEventId").GetString());
        Assert.Equal(1_000_000m, rev.GetProperty("reversedAmount").GetDecimal());
        Assert.Equal(2, reversed.FamilyVersion); // the repayment family's own counter
    }

    [Fact]
    public async Task Each_family_counts_its_own_versions_and_a_failed_debit_is_announced()
    {
        var h = new ServicingReadBackHarness(nameof(Each_family_counts_its_own_versions_and_a_failed_debit_is_announced), savings: 10m);
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Sim.UtcNow = () => new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        h.Sim.UtcNow = () => new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        h.Sim.RunStandingInstructions(new DateOnly(2026, 12, 1));
        await h.ReadAsync();

        var events = h.PortalEvents();
        var failed = Assert.Single(events, e => e.EventType == RhshfCallbackEventType.RepaymentDebitFailed);
        Assert.Equal(1, failed.FamilyVersion);
        // The balance moved with the days between the reads, so it has its own versions, counted apart.
        var balance = events.Where(e => e.Family == ServicingPortalEventFamily.Balance).Select(e => e.FamilyVersion).ToList();
        Assert.Equal(Enumerable.Range(1, balance.Count), balance);
        using var doc = JsonDocument.Parse(failed.PayloadJson);
        Assert.Contains("Insufficient", doc.RootElement.GetProperty("debitFailure").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task The_outbox_sends_a_servicing_update_exactly_as_it_was_raised()
    {
        var h = new ServicingReadBackHarness(nameof(The_outbox_sends_a_servicing_update_exactly_as_it_was_raised));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var stored = h.PortalEvents().Single(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        var attempt = h.Db.RhshfCallbackAttempts.Single(a => a.ServicingPortalEventId == stored.Id);
        var callback = new CapturingCallback();
        var dispatcher = new RhshfCallbackDispatcher(h.Db, new RhshfCreditProfileRepository(h.Db), new RhshfCallbackAttemptRepository(h.Db),
            new RhshfOfferRepository(h.Db), callback, h.Db, new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance,
            new CreditFacilityRepository(h.Db), h.Switches);

        var booked = h.Db.RhshfCallbackAttempts.Single(a => a.EventType == RhshfCallbackEventType.FacilityBooked);
        await dispatcher.ProcessAttemptAsync(booked.Id);
        callback.Sent.Clear();

        await dispatcher.ProcessAttemptAsync(attempt.Id);

        var sent = Assert.IsType<JsonElement>(Assert.Single(callback.Sent));
        Assert.Equal(stored.PayloadJson, JsonSerializer.Serialize(sent));
        Assert.True(h.Db.RhshfCallbackAttempts.Single(a => a.Id == attempt.Id).Succeeded);
    }

    // ── L6-ORDER and the send-time switch ────────────────────────────────────────────────────────

    private static RhshfCallbackDispatcher Dispatcher(ServicingReadBackHarness h, CapturingCallback callback) =>
        new(h.Db, new RhshfCreditProfileRepository(h.Db), new RhshfCallbackAttemptRepository(h.Db),
            new RhshfOfferRepository(h.Db), callback, h.Db, new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance,
            new CreditFacilityRepository(h.Db), h.Switches);

    [Fact]
    public async Task A_facility_with_no_FACILITY_BOOKED_gets_one_raised_once_before_its_first_update()
    {
        // The harness facility never raised FACILITY_BOOKED, as a back-filled one would not have.
        var h = new ServicingReadBackHarness(nameof(A_facility_with_no_FACILITY_BOOKED_gets_one_raised_once_before_its_first_update));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));

        await h.ReadAsync();
        h.Repay(500_000m, new DateOnly(2026, 11, 1));
        await h.ReadAsync();

        var booked = Assert.Single(h.Db.RhshfCallbackAttempts.ToList(), a => a.EventType == RhshfCallbackEventType.FacilityBooked);
        Assert.Equal(CRMS.Domain.Aggregates.Rhshf.RhshfCallbackAttempt.FacilityBookedEventId(h.Facility.Id), booked.EventId);
        var callback = new CapturingCallback();
        await Dispatcher(h, callback).ProcessDueAttemptsAsync();
        var first = Assert.IsType<CRMS.Application.Rhshf.Webhooks.RhshfWebhookPayload>(callback.Sent[0]);
        Assert.Equal("FACILITY_BOOKED", first.EventType);
        Assert.True(callback.Sent.Count > 1);
    }

    [Fact]
    public async Task With_portal_events_off_nothing_raises_FACILITY_BOOKED_either()
    {
        var h = new ServicingReadBackHarness(nameof(With_portal_events_off_nothing_raises_FACILITY_BOOKED_either));
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));

        await h.ReadAsync();

        Assert.Empty(h.Db.RhshfCallbackAttempts.ToList());
    }

    [Fact]
    public async Task A_servicing_update_switched_off_after_it_was_raised_waits_and_goes_when_back_on()
    {
        var h = new ServicingReadBackHarness(nameof(A_servicing_update_switched_off_after_it_was_raised_waits_and_goes_when_back_on));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var pending = h.Db.RhshfCallbackAttempts.Count();
        var callback = new CapturingCallback();

        h.Switches.On.Remove(FinancialSwitchNames.ServicingPortalEventsEnabled);
        var processed = await Dispatcher(h, callback).ProcessDueAttemptsAsync();

        Assert.Equal(0, processed);
        Assert.Empty(callback.Sent);
        Assert.All(h.Db.RhshfCallbackAttempts.ToList(), a =>
        {
            Assert.False(a.Succeeded);
            Assert.NotNull(a.NextRetryAt);
            Assert.Equal(1, a.AttemptNumber);
            Assert.Null(a.SentAt);
        });

        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        processed = await Dispatcher(h, callback).ProcessDueAttemptsAsync();

        Assert.Equal(pending, processed);
        Assert.Equal(pending, callback.Sent.Count);
        Assert.All(h.Db.RhshfCallbackAttempts.ToList(), a => Assert.True(a.Succeeded));
    }

    [Fact]
    public async Task A_servicing_update_waits_while_the_cases_FACILITY_BOOKED_has_not_gone()
    {
        var h = new ServicingReadBackHarness(nameof(A_servicing_update_waits_while_the_cases_FACILITY_BOOKED_has_not_gone));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var update = h.Db.RhshfCallbackAttempts.First(a => a.ServicingPortalEventId != null);
        var callback = new CapturingCallback();

        var sent = await Dispatcher(h, callback).ProcessAttemptAsync(update.Id);

        Assert.False(sent);
        Assert.Empty(callback.Sent);
    }

    [Fact]
    public async Task The_nightly_run_needs_read_back_on_as_well_as_reconciliation()
    {
        var h = new ServicingReadBackHarness(nameof(The_nightly_run_needs_read_back_on_as_well_as_reconciliation));
        h.Switches.On.Remove(FinancialSwitchNames.ServicingReadBackEnabled);

        var run = await h.Job().RunAsync(ServicingReconciliationTrigger.Scheduled, new DateOnly(2026, 12, 5), "test");

        Assert.Null(run);
        Assert.Empty(h.Db.ServicingReconciliationRuns.ToList());
        Assert.Empty(h.Events());
    }

    private sealed class CapturingCallback : IRhshfCallbackService
    {
        public List<object> Sent { get; } = [];
        public Task<RhshfCallbackSendResult> SendAsync(string callbackUrl, object payload, CancellationToken ct = default)
        {
            Sent.Add(payload);
            return Task.FromResult(new RhshfCallbackSendResult(true, 200, null));
        }
    }

    // ── The nightly run ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_nightly_run_records_its_counts_and_runs_once_per_day()
    {
        var h = new ServicingReadBackHarness(nameof(The_nightly_run_records_its_counts_and_runs_once_per_day));
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        var day = new DateOnly(2026, 12, 5);

        var run = await h.Job().RunAsync(ServicingReconciliationTrigger.Scheduled, day, "test");
        var again = await h.Job().RunAsync(ServicingReconciliationTrigger.Scheduled, day, "test");

        Assert.NotNull(run);
        Assert.Null(again);
        Assert.Equal(ServicingReconciliationRunStatus.Completed, run.Status);
        Assert.Equal(1, run.FacilitiesConsidered);
        Assert.Equal(1, run.FacilitiesRead);
        Assert.Equal(1, run.FacilitiesClean);
        Assert.Equal(2, run.EventsAdded);
        Assert.NotNull(run.FinishedAt);
        Assert.Single(h.Db.ServicingReconciliationRuns.ToList());
    }

    [Fact]
    public async Task With_reconciliation_switched_off_nothing_runs_and_no_run_is_recorded()
    {
        var h = new ServicingReadBackHarness(nameof(With_reconciliation_switched_off_nothing_runs_and_no_run_is_recorded));
        h.Switches.On.Clear();

        var run = await h.Job().RunAsync(ServicingReconciliationTrigger.Scheduled, new DateOnly(2026, 12, 5), "test");

        Assert.Null(run);
        Assert.Empty(h.Db.ServicingReconciliationRuns.ToList());
        Assert.Empty(h.Events());
    }

    [Fact]
    public void The_nightly_time_is_two_in_the_morning_in_Lagos()
    {
        var zone = new ServicingReadBackSettings().ResolveTimeZone();

        var (lastDue, next) = CRMS.Infrastructure.BackgroundServices.ServicingReconciliationBackgroundService.Schedule(
            new DateTime(2026, 12, 5, 0, 30, 0, DateTimeKind.Utc), zone, new TimeOnly(2, 0)); // 01:30 in Lagos

        Assert.Equal(new DateOnly(2026, 12, 4), lastDue);
        Assert.Equal(new DateTime(2026, 12, 5, 1, 0, 0, DateTimeKind.Utc), next);
    }
}
