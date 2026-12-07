using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Mixed;

/// <summary>
/// The per-loan reservation (CRMS-LR-011 M1, M2, M3, Stage D and G): what a source is given against core banking's live
/// outstanding, how the excess is attributed to its source by reservation order, the priority rule, the RH-SHF debit
/// window, and what happens to excess cash and grain.
/// </summary>
public class ReservationTests
{
    private static decimal Part(decimal owed, decimal share) => decimal.Round(owed * share, 2);

    [Fact]
    public async Task MX_CALC_each_source_gets_what_is_still_owed_and_the_rest_is_excess_never_negative_debt()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var c = Part(l, 0.7m);
        var g = Part(l, 0.6m);

        var cash = await h.ReserveAsync(ReservationChannel.Cash, "BANK-CALC", c);
        var grain = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-CALC", g);

        // R = C + G; A = min(R, L); E = max(0, R - L); remaining = max(0, L - A).
        var a = cash.ReservedAmount + grain.ReservedAmount;
        Assert.Equal(Math.Min(c + g, l), a);
        Assert.Equal(Math.Max(0, c + g - l), cash.ExcessAmount + grain.ExcessAmount);
        Assert.Equal(0m, Math.Max(0, l - a));
        Assert.Equal(l, (await h.LedgerAsync()).ActiveTotal);
        Assert.True((await h.LedgerAsync()).ActiveTotal <= (await h.LedgerAsync()).CapAmount);
    }

    [Fact]
    public async Task MX_EX1_four_parts_cash_and_six_parts_grain_against_ten_settle_the_loan_to_zero()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var c = Part(l, 0.4m);
        var g = l - c;

        foreach (var (channel, key, amount) in new[] { (ReservationChannel.Cash, "BANK-EX1", c), (ReservationChannel.Grain, "ALLOC-EX1", g) })
        {
            var o = await h.ReserveAsync(channel, key, amount);
            Assert.Equal(ReservationDecision.Reserved, o.Decision);
            Assert.True((await h.PostAsync(o.Reservation!)).IsSuccess);
        }
        await h.CoordinateAsync();

        Assert.Equal(0m, h.Owed);
        Assert.Equal(SimLoanStatus.Closed, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        Assert.Empty(await h.CasesAsync());
        var s = await h.SummaryAsync();
        Assert.Equal(c, s.CashConfirmed);
        Assert.Equal(g, s.GrainConfirmed);
    }

    [Fact]
    public async Task MX_EX2_seven_cash_then_six_grain_against_ten_the_excess_is_grain_cut_and_held()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var c = Part(l, 0.7m);
        var g = Part(l, 0.6m);

        await h.ReserveAsync(ReservationChannel.Cash, "BANK-EX2", c);
        var grain = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-EX2", g);

        Assert.Equal(ReservationDecision.Partial, grain.Decision);
        Assert.Equal(l - c, grain.ReservedAmount);
        var x = Assert.Single(await h.CasesAsync());
        Assert.Equal(ExcessValueType.Grain, x.ExcessType);
        Assert.Equal(c + g - l, x.Amount);
        Assert.Equal("ALLOC-EX2", x.SourceKey);
        // M2: cut the tonnes, hold the rest. Held by the approved policy; never posted, never refunded.
        Assert.Equal(ExcessCaseStatus.Held, x.Status);
        Assert.Equal(ExcessTreatment.CutAndHold, x.Treatment);
        Assert.StartsWith(ServicingPolicyKeys.ExcessGrain, x.PolicyReference);
        Assert.Equal(g, (await h.ReservationAsync(grain.Reservation!.Id)).RequestedAmount);
    }

    [Fact]
    public async Task MX_EX2_six_grain_then_seven_cash_against_ten_the_excess_is_cash_for_an_approved_treatment()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var c = Part(l, 0.7m);
        var g = Part(l, 0.6m);

        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-EX2B", g);
        var cash = await h.ReserveAsync(ReservationChannel.Cash, "BANK-EX2B", c);

        Assert.Equal(l - g, cash.ReservedAmount);
        var x = Assert.Single(await h.CasesAsync());
        Assert.Equal(ExcessValueType.Cash, x.ExcessType);
        Assert.Equal(c + g - l, x.Amount);
        Assert.Equal(ExcessCaseStatus.Open, x.Status);
        Assert.Null(x.Treatment);
    }

    [Fact]
    public async Task MIX_007_a_mixed_repayment_above_the_debt_opens_an_excess_case_against_its_source()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var outcomes = await h.ReserveTogetherAsync(
            h.Request(ReservationChannel.Cash, "BANK-007", Part(l, 0.5m), arrivedAt: h.Clock.Now.AddMinutes(-2)),
            h.Request(ReservationChannel.Grain, "ALLOC-007", Part(l, 0.8m), arrivedAt: h.Clock.Now.AddMinutes(-1)));

        Assert.Equal(ReservationDecision.Reserved, outcomes[0].Decision);
        Assert.Equal(ReservationDecision.Partial, outcomes[1].Decision);
        var x = Assert.Single(await h.CasesAsync());
        Assert.Equal(outcomes[1].Reservation!.Id, x.ReservationId);
        Assert.Contains(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.ExcessValueDetected);
    }

    [Fact]
    public async Task MIX_008_and_MX_XCASH_excess_cash_goes_to_suspense_only_once_every_stage_approved_it()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-008", l);
        await h.ReserveAsync(ReservationChannel.Cash, "BANK-008", 300_000m);
        var x = Assert.Single(await h.CasesAsync());
        Assert.Equal(300_000m, x.Amount);

        // Nothing is done without a proposal and its approval.
        Assert.True((await h.ExecuteAsync(x.Id)).IsFailure);
        var proposed = await h.ProposeAsync(x.Id, ExcessTreatment.Suspense);
        Assert.True(proposed.IsSuccess, proposed.Error);
        Assert.True((await h.ExecuteAsync(x.Id)).IsFailure);

        var approval = await h.Approvals.ReadAsync(proposed.Value.ApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.ExcessValueResolution, approval.ActionType);
        Assert.Equal(4, approval.RequiredStages.Count);
        await h.ApproveAsync(approval.Id);
        var done = await h.ExecuteAsync(x.Id);
        Assert.True(done.IsSuccess, done.Error);
        Assert.Equal(ExcessCaseStatus.Resolved, done.Value.Status);
        Assert.Equal(ExcessTreatment.Suspense, done.Value.Treatment);
        Assert.NotNull((await h.Approvals.ReadAsync(approval.Id)).ExecutionClaimKey);
        // No money moved in core banking for it.
        Assert.Empty(h.P.CbsRepayments());
    }

    [Fact]
    public async Task MX_XCASH_a_cash_refund_is_paid_by_the_collection_route_and_recorded_by_someone_other_than_its_proposer()
    {
        var h = await MixedHarness.StartAsync();
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-XC", h.Owed);
        await h.ReserveAsync(ReservationChannel.Cash, "BANK-XC", 50_000m);
        var x = Assert.Single(await h.CasesAsync());
        var proposed = await h.ProposeAsync(x.Id, ExcessTreatment.Refund);
        Assert.True(proposed.IsSuccess, proposed.Error);
        Assert.Equal(ApprovalActionType.Refund, (await h.Approvals.ReadAsync(proposed.Value.ApprovalRequestId!.Value)).ActionType);
        await h.ApproveAsync(proposed.Value.ApprovalRequestId!.Value);

        var viaLoan = await h.ExecuteAsync(x.Id);
        Assert.True(viaLoan.IsFailure);
        Assert.Contains("suspense", viaLoan.Error);

        await using (var db = h.Ctx())
        {
            await h.Excess(db).CoordinateAsync((await new CreditFacilityRepository(db).GetByIdAsync(h.FacilityId))!);
            await db.SaveChangesAsync();
        }
        await using (var db = h.Ctx())
        {
            var byProposer = await h.Excess(db).RecordCarriedOutAsync(x.Id, "SUSP-OUT-1", ApprovalHarness.Requester, "Rita Requester");
            Assert.True(byProposer.IsFailure);
        }
        await using (var db = h.Ctx())
        {
            var recorded = await h.Excess(db).RecordCarriedOutAsync(x.Id, "SUSP-OUT-1", ApprovalHarness.FcChecker, "Funmi FC Checker");
            Assert.True(recorded.IsSuccess, recorded.Error);
            Assert.Equal(ExcessCaseStatus.Resolved, recorded.Value.Status);
        }
    }

    [Fact]
    public async Task MX_XGRAIN_excess_grain_is_never_refunded_or_treated_as_cash()
    {
        var h = await MixedHarness.StartAsync();
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-XG", h.Owed + 100_000m);
        var x = Assert.Single(await h.CasesAsync());
        Assert.Equal(ExcessCaseStatus.Held, x.Status);
        Assert.True((await h.ProposeAsync(x.Id, ExcessTreatment.Refund)).IsFailure);
        Assert.True((await h.ProposeAsync(x.Id, ExcessTreatment.Suspense)).IsFailure);
    }

    [Fact]
    public async Task MIX_R008_excess_follows_the_approved_policy_recorded_with_its_version()
    {
        var h = await MixedHarness.StartAsync();
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-R008", h.Owed + 1_000m);
        var x = Assert.Single(await h.CasesAsync());
        Assert.Matches(@"^ExcessGrain CutAndHold v\d+$", x.PolicyReference);
        Assert.Contains(await h.AuditAsync(), a => a.EntityId == x.Id && a.Action == "HeldByPolicy");
    }

    [Fact]
    public async Task MIX_023_a_refund_without_its_approval_is_refused_and_nothing_reaches_core_banking()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 40_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        var x = Assert.Single(await h.CasesAsync());
        Assert.Equal(ExcessValueType.Overpayment, x.ExcessType);

        Assert.True((await h.ExecuteAsync(x.Id)).IsFailure);
        var proposed = await h.ProposeAsync(x.Id, ExcessTreatment.Refund);
        Assert.True(proposed.IsSuccess, proposed.Error);
        var notYet = await h.ExecuteAsync(x.Id);
        Assert.True(notYet.IsFailure);

        // Even straight at the orchestrator, a refund without a completed approval is never raised.
        var direct = await h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.RefundOrExcess, 40_000m, (proposed.Value.ApprovalRequestId!.Value, 1),
            x.Reference));
        Assert.True(direct.IsFailure);
        Assert.DoesNotContain(h.Sim.TransactionsOf(h.P.Loan.Id), t => t.Type == SimTransactionType.CreditBalanceRefund);
    }

    [Fact]
    public async Task MIX_022_the_person_who_proposed_a_refund_cannot_approve_any_stage_of_it()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 25_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        var x = Assert.Single(await h.CasesAsync());
        var proposed = await h.ProposeAsync(x.Id, ExcessTreatment.Refund, ApprovalHarness.IcMaker);
        Assert.True(proposed.IsSuccess, proposed.Error);
        var id = proposed.Value.ApprovalRequestId!.Value;
        Assert.True((await h.Approvals.AddEvidenceAsync(id, by: ApprovalHarness.IcMaker)).IsSuccess);
        Assert.True((await h.Approvals.SubmitAsync(id, ApprovalHarness.IcMaker)).IsSuccess);

        var own = await h.Approvals.DecideAsync(id, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.IcMaker);
        Assert.False(own.IsSuccess);
        // An administrator gets no way round it either.
        var admin = await h.Approvals.DecideAsync(id, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Admin);
        Assert.False(admin.IsSuccess);
        Assert.Equal(ExcessCaseStatus.TreatmentProposed, (await h.CasesAsync()).Single().Status);
    }

    [Fact]
    public async Task MIX_R009_a_loan_is_never_reserved_below_zero()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var whole = await h.ReserveAsync(ReservationChannel.Cash, "BANK-R009A", l + 1_000m, allowPartial: false);
        Assert.Equal(ReservationDecision.Held, whole.Decision);
        Assert.Empty(await h.ReservationsAsync());

        var cut = await h.ReserveAsync(ReservationChannel.Cash, "BANK-R009B", l + 1_000m);
        Assert.Equal(l, cut.ReservedAmount);
        var none = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-R009C", 5_000m);
        Assert.Equal(ReservationDecision.Held, none.Decision);
        Assert.Equal(0m, none.ReservedAmount);
        Assert.Equal(l, (await h.LedgerAsync()).ActiveTotal);
    }

    [Fact]
    public async Task MX_PRIO_first_to_reserve_wins_by_arrival_and_the_rule_and_version_are_recorded_on_each_reservation()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var outcomes = await h.ReserveTogetherAsync(
            h.Request(ReservationChannel.Grain, "ALLOC-PRIO", Part(l, 0.6m), arrivedAt: h.Clock.Now.AddMinutes(-1)),
            h.Request(ReservationChannel.Cash, "BANK-PRIO", Part(l, 0.7m), arrivedAt: h.Clock.Now.AddMinutes(-5)));

        var cash = outcomes.Single(o => o.Reservation?.Channel == ReservationChannel.Cash).Reservation!;
        var grain = outcomes.Single(o => o.Reservation?.Channel == ReservationChannel.Grain).Reservation!;
        Assert.Equal(1, cash.Sequence);
        Assert.Equal(2, grain.Sequence);
        Assert.Equal(Part(l, 0.7m), cash.Amount);
        Assert.All(await h.ReservationsAsync(), r => Assert.Equal(ReservationPriorityRules.FirstToReserve, r.PriorityRule));
    }

    [Fact]
    public async Task MX_PRIO_a_rule_the_bank_approves_is_applied_the_same_way_and_recorded_with_its_version()
    {
        var h = await MixedHarness.StartAsync();
        await h.Approvals.SetPolicyAsync(ServicingPolicyKeys.ReservationPriority, "\"GrainFirst\"");
        var l = h.Owed;
        var outcomes = await h.ReserveTogetherAsync(
            h.Request(ReservationChannel.Cash, "BANK-GF", Part(l, 0.7m), arrivedAt: h.Clock.Now.AddMinutes(-5)),
            h.Request(ReservationChannel.Grain, "ALLOC-GF", Part(l, 0.6m), arrivedAt: h.Clock.Now.AddMinutes(-1)));

        var grain = outcomes.Single(o => o.Reservation?.Channel == ReservationChannel.Grain).Reservation!;
        Assert.Equal(1, grain.Sequence);
        Assert.Equal(Part(l, 0.6m), grain.Amount);
        Assert.Equal(ExcessValueType.Cash, Assert.Single(await h.CasesAsync()).ExcessType);
        Assert.All(await h.ReservationsAsync(), r =>
        {
            Assert.Equal("GrainFirst", r.PriorityRule);
            Assert.True(r.PriorityRuleVersion >= 1);
        });
    }

    [Fact]
    public async Task MX_WINDOW_no_grain_offset_is_reserved_or_posted_in_the_nightly_debit_window_on_or_after_a_due_date()
    {
        var h = await MixedHarness.StartAsync();
        // The loan's first instalments fell due in October and November: the nightly debit may be collecting them.
        var day = h.Clock.Now.Date;
        h.Clock.Now = day.AddHours(22).AddMinutes(30); // 23:30 in Lagos
        var inWindow = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-WIN", 100_000m);
        Assert.Equal(ReservationDecision.Held, inWindow.Decision);
        Assert.Contains("nightly debit", inWindow.Message);
        // Cash through the CRMS is not held by the window.
        Assert.Equal(ReservationDecision.Reserved, (await h.ReserveAsync(ReservationChannel.Cash, "BANK-WIN", 100_000m)).Decision);

        h.Clock.Now = day.AddHours(9);
        var outside = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-WIN", 100_000m);
        Assert.Equal(ReservationDecision.Reserved, outside.Decision);
        var raised = await h.PostAsync(outside.Reservation!, sendNow: false);
        Assert.True(raised.IsSuccess, raised.Error);

        h.Clock.Now = day.AddDays(1).AddHours(3); // 04:00 in Lagos, the next night
        var waiting = await h.SendAsync(raised.Value.Id);
        Assert.True(waiting.IsFailure);
        Assert.StartsWith("Waiting", waiting.Error);
        Assert.Equal(PostingStatus.Queued, (await h.PostingAsync(raised.Value.Id)).Status);
        Assert.Empty(h.P.CbsRepayments());

        h.Clock.Now = day.AddDays(1).AddHours(9);
        Assert.True((await h.SendAsync(raised.Value.Id)).IsSuccess);
        Assert.Single(h.P.CbsRepayments());
    }

    [Fact]
    public async Task MX_WINDOW_the_window_can_be_switched_off_by_the_bank()
    {
        var h = await MixedHarness.StartAsync();
        await h.Approvals.SetPolicyAsync(ServicingPolicyKeys.RhshfDebitWindow, "false");
        h.Clock.Now = h.Clock.Now.Date.AddHours(22).AddMinutes(30);
        Assert.Equal(ReservationDecision.Reserved, (await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-WOFF", 100_000m)).Decision);
    }

    [Fact]
    public async Task MIX_011_and_MIX_R006_the_same_bank_credit_reported_twice_is_reserved_and_posted_once()
    {
        var h = await MixedHarness.StartAsync();
        var first = await h.ReserveAsync(ReservationChannel.Cash, "BANK-011", 150_000m);
        var again = await h.ReserveAsync(ReservationChannel.Cash, "BANK-011", 150_000m);

        Assert.Equal(ReservationDecision.Duplicate, again.Decision);
        Assert.Equal(first.Reservation!.Id, again.Reservation!.Id);
        Assert.Single(await h.ReservationsAsync());
        Assert.Equal(150_000m, (await h.LedgerAsync()).ActiveTotal);

        var p1 = await h.PostAsync(first.Reservation);
        Assert.True(p1.IsSuccess, p1.Error);
        await h.CoordinateAsync();
        var p2 = await h.PostAsync(await h.ReservationAsync(first.Reservation.Id));
        Assert.True(p2.IsSuccess, p2.Error);
        Assert.Equal(p1.Value.Id, p2.Value.Id);
        Assert.Single(h.P.CbsRepayments());
    }

    [Fact]
    public async Task MIX_012_the_same_grain_allocation_sent_twice_is_reserved_and_posted_once()
    {
        var h = await MixedHarness.StartAsync();
        var first = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-012", 175_000m);
        Assert.True((await h.PostAsync(first.Reservation!)).IsSuccess);
        var again = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-012", 175_000m);
        Assert.Equal(ReservationDecision.Duplicate, again.Decision);
        await h.CoordinateAsync();
        Assert.Single(h.P.CbsRepayments());
        Assert.Equal(175_000m, (await h.SummaryAsync()).GrainConfirmed);
    }

    [Fact]
    public async Task MIX_010_CRMS_half_the_same_allocation_id_for_a_different_amount_is_refused_not_reserved_again()
    {
        var h = await MixedHarness.StartAsync();
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-010", 100_000m);
        var changed = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-010", 160_000m);
        Assert.Equal(ReservationDecision.Refused, changed.Decision);
        Assert.Equal(100_000m, Assert.Single(await h.ReservationsAsync()).Amount);
    }

    [Fact]
    public async Task MIX_016_a_pending_cash_payment_changes_nothing()
    {
        var h = await MixedHarness.StartAsync();
        await h.ReconcileLoanAsync();
        var owed = h.Owed;
        var pending = await h.ReserveAsync(ReservationChannel.Cash, "BANK-016", 200_000m, verified: null);
        Assert.Equal(ReservationDecision.Held, pending.Decision);
        Assert.Equal(owed, h.Owed);
        var s = await h.SummaryAsync();
        Assert.Equal(owed, s.Outstanding);
        Assert.Equal(0m, s.CashPending);
        Assert.Equal(0m, s.TotalConfirmed);
    }

    [Fact]
    public async Task MIX_013_and_MIX_R004_two_sources_racing_for_the_last_of_the_loan_one_save_lands_and_the_other_is_cut()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        await using var a = h.Ctx();
        await using var b = h.Ctx();
        // Both read the loan's total before either saves (two hosts at the same moment).
        var repoA = new RepaymentReservationRepository(a);
        var repoB = new RepaymentReservationRepository(b);
        var ledgerA = await repoA.GetOrCreateReservationLedgerAsync(h.FacilityId);
        var ledgerB = await repoB.GetOrCreateReservationLedgerAsync(h.FacilityId);
        var ra = RepaymentReservation.Make(h.FacilityId, ReservationChannel.Cash, "BANK-RACE", Part(l, 0.7m), "NGN", "FirstToReserve", 1, "FullOutstanding v1",
            l, 0, h.Clock.Now);
        var rb = RepaymentReservation.Make(h.FacilityId, ReservationChannel.Grain, "ALLOC-RACE", Part(l, 0.6m), "NGN", "FirstToReserve", 1, "FullOutstanding v1",
            l, 0, h.Clock.Now);
        Assert.True(ledgerA.Add(ra, h.Clock.Now).IsSuccess);
        Assert.True(ledgerB.Add(rb, h.Clock.Now).IsSuccess);
        await repoA.AddReservationAsync(ra);
        // The in-memory store has no transactions, so B's row is left out here: the real-MySQL test (ReservationRealDbTests)
        // shows the whole of B's save rolled back. What is checked here is the token on the loan's total.

        Assert.True(await repoA.TrySaveAsync());
        Assert.False(await repoB.TrySaveAsync()); // the loan's total moved under it: B's change is refused

        // The loser asks again through the service: it reads the new total and is cut to what is left.
        var retried = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-RACE", Part(l, 0.6m));
        Assert.Equal(ReservationDecision.Partial, retried.Decision);
        Assert.Equal(l - Part(l, 0.7m), retried.ReservedAmount);
        var ledger = await h.LedgerAsync();
        Assert.Equal(l, ledger.ActiveTotal);
        Assert.True(ledger.ActiveTotal <= ledger.CapAmount);
    }

    [Fact]
    public async Task MIX_013_concurrent_reservations_through_the_service_never_add_up_to_more_than_is_owed()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        async Task<ReservationOutcome> Reserve(ReservationChannel ch, string key, decimal amount)
        {
            await using var db = h.Ctx();
            return await h.Reservations(db).ReserveAsync(h.Request(ch, key, amount));
        }

        var outcomes = await Task.WhenAll(Reserve(ReservationChannel.Cash, "BANK-CC", Part(l, 0.7m)),
            Reserve(ReservationChannel.Grain, "ALLOC-CC", Part(l, 0.6m)), Reserve(ReservationChannel.Cash, "BANK-CC2", Part(l, 0.3m)));

        var total = (await h.ReservationsAsync()).Where(r => r.Status == RepaymentReservationStatus.Active).Sum(r => r.Amount);
        Assert.True(total <= l, $"{total:N2} reserved against {l:N2} owed");
        Assert.Equal(total, (await h.LedgerAsync()).ActiveTotal);
        Assert.Equal(outcomes.Sum(o => o.ReservedAmount), total);
    }

    [Fact]
    public async Task MX_C_a_teller_payment_made_after_a_reservation_stops_its_posting_and_the_source_comes_back_for_less()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var grain = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-TELL", Part(l, 0.6m));
        // A teller posts cash straight to the loan in core banking: it bypasses the reservation (Dec 2).
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, Part(l, 0.7m), null, paymentType: SimPaymentType.Cash);

        var posted = await h.PostAsync(grain.Reservation!);
        Assert.True(posted.IsFailure);
        Assert.Equal(PostingStatus.Failed, (await h.PostingAsync((await h.ReservationAsync(grain.Reservation!.Id)).PostingInstructionId!.Value)).Status);
        await h.CoordinateAsync();
        Assert.Equal(RepaymentReservationStatus.Released, (await h.ReservationAsync(grain.Reservation.Id)).Status);
        Assert.NotEqual(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.P.Loan.Id)!.Status);

        // The portal cuts the tonnes and sends a new allocation for what is left.
        var smaller = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-TELL-2", h.Owed);
        Assert.True((await h.PostAsync(smaller.Reservation!)).IsSuccess);
        Assert.Equal(0m, h.Owed);
        Assert.NotEqual(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
    }

    [Fact]
    public async Task MIX_R004_a_posting_confirmed_between_the_live_read_and_the_ledger_read_never_lets_a_reservation_exceed_what_is_owed()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var a = await h.ReserveAsync(ReservationChannel.Cash, "BANK-A", l);
        // A's posting leaves the CRMS but its answer is lost: it is in flight, and core banking has not applied it yet.
        var real = h.Sim.CreateFineractDirectService();
        var lost = new ScriptedCoreBanking(real);
        lost.OnPost = r =>
        {
            lost.ReadsDown = true;
            return Task.FromResult(ScriptedCoreBanking.Lost(r));
        };
        await h.PostAsync(a.Reservation!, lost);
        var p = await h.PostingAsync((await h.ReservationAsync(a.Reservation!.Id)).PostingInstructionId!.Value);
        Assert.True(p.IsInFlight);

        // B reads core banking (A not applied: the whole loan owed), and right then A lands and is confirmed.
        var fired = false;
        var racing = new ScriptedCoreBanking(real)
        {
            AfterRead = async () =>
            {
                if (fired) return;
                fired = true;
                Assert.True(h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, l, p.IdempotencyKey, paymentType: SimPaymentType.Cash).IsSuccess);
                await h.PostingWorkAsync();
            },
        };
        var b = await h.ReserveAsync(ReservationChannel.Cash, "BANK-B", l, racing);

        Assert.True(fired);
        Assert.Equal(PostingStatus.Confirmed, (await h.PostingAsync(p.Id)).Status);
        // A's room was still counted: B gets nothing, so the portal is never told the loan can take what it no longer owes.
        Assert.Equal(0m, b.ReservedAmount);
        Assert.Equal(0m, h.Owed);
    }

    [Fact]
    public async Task MX_PRIO_a_later_source_cannot_post_into_room_an_earlier_reservation_was_promised()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var early = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-EARLY", Part(l, 0.6m));
        var late = await h.ReserveAsync(ReservationChannel.Cash, "BANK-LATE", Part(l, 0.4m));
        // A teller takes some of what is owed before either posts.
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, 100_000m, null, paymentType: SimPaymentType.Cash);

        // The later cash, sent first, finds the earlier grain still promised: it is stopped, not the grain.
        Assert.True((await h.PostAsync(late.Reservation!)).IsFailure);
        Assert.True((await h.PostAsync(early.Reservation!)).IsSuccess);
        Assert.Equal(l - 100_000m - Part(l, 0.6m), h.Owed);
    }
}
