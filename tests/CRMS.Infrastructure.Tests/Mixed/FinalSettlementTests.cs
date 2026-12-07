using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;

namespace CRMS.Infrastructure.Tests.Mixed;

/// <summary>
/// Final settlement (CRMS-LR-011 MX-SETTLE, MX-OVERPAID): a loan is settled only when core banking closed it, everything
/// reconciles, nothing is held, no reservation is open and no excess is unresolved; then FACILITY_SETTLED is sent once.
/// An overpaid loan is Overpaid, its excess a refundable credit, and settles only after a refund four people approved and
/// core banking confirmed.
/// </summary>
public class FinalSettlementTests
{
    private static async Task SettleWithCashAndGrainAsync(MixedHarness h)
    {
        var l = h.Owed;
        var cash = decimal.Round(l * 0.4m, 2);
        foreach (var (channel, key, amount) in new[] { (ReservationChannel.Cash, "BANK-SET", cash), (ReservationChannel.Grain, "ALLOC-SET", l - cash) })
        {
            var o = await h.ReserveAsync(channel, key, amount);
            Assert.Equal(ReservationDecision.Reserved, o.Decision);
            var posted = await h.PostAsync(o.Reservation!);
            Assert.True(posted.IsSuccess, posted.Error);
        }
        await h.CoordinateAsync();
    }

    [Fact]
    public async Task MIX_006_a_mixed_repayment_equal_to_the_debt_makes_the_loan_ready_and_settles_it()
    {
        var h = await MixedHarness.StartAsync();
        await SettleWithCashAndGrainAsync(h);
        await h.ReconcileLoanAsync();

        var s = await h.SummaryAsync();
        Assert.Equal(0m, s.Outstanding);
        Assert.True(s.SettlementReady, string.Join(" ", s.SettlementBlockers));
        Assert.Equal(CreditFacilityStatus.Settled, (await h.FacilityAsync()).Status);
        Assert.Single(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.FacilitySettled);
    }

    [Fact]
    public async Task MIX_026_and_MX_SETTLE_an_open_reservation_holds_settlement_until_it_is_released()
    {
        var h = await MixedHarness.StartAsync();
        await SettleWithCashAndGrainAsync(h);
        // Grain for this loan arrived after it was paid off: nothing fits, so nothing is reserved; but an older reservation
        // still open (here made before the last posting, never posted) holds settlement.
        RepaymentReservation stray;
        await using (var db = h.Ctx())
        {
            var repo = new Persistence.Repositories.Servicing.RepaymentReservationRepository(db);
            var ledger = await repo.GetOrCreateReservationLedgerAsync(h.FacilityId);
            stray = RepaymentReservation.Make(h.FacilityId, ReservationChannel.Cash, "BANK-STRAY", 1_000m, "NGN", "FirstToReserve", 0, "FullOutstanding v0",
                ledger.CapAmount + 1_000m, ledger.ActiveTotal, h.Clock.Now);
            Assert.True(ledger.Add(stray, h.Clock.Now).IsSuccess);
            await repo.AddReservationAsync(stray);
            Assert.True(await repo.TrySaveAsync());
        }
        await h.ReconcileLoanAsync();
        Assert.Equal(CreditFacilityStatus.Active, (await h.FacilityAsync()).Status);
        var s = await h.SummaryAsync();
        Assert.False(s.SettlementReady);
        Assert.Contains(s.SettlementBlockers, b => b.Contains("reservation"));
        Assert.DoesNotContain(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.FacilitySettled);

        await using (var db = h.Ctx())
            Assert.True((await h.Reservations(db).ReleaseAsync(stray.Id, "The bank credit was returned to the payer.", "Funmi FC Checker")).Ok);
        await h.ReconcileLoanAsync();
        Assert.Equal(CreditFacilityStatus.Settled, (await h.FacilityAsync()).Status);
        Assert.Single(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.FacilitySettled);
    }

    [Fact]
    public async Task MX_SETTLE_a_posting_not_yet_reconciled_holds_settlement()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-UNREC", l);
        var raised = await h.PostAsync(o.Reservation!, sendNow: false);
        Assert.True(raised.IsSuccess, raised.Error);
        // Paid off at a branch instead; the CRMS's own posting is still queued.
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, l, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();

        Assert.Equal(SimLoanStatus.Closed, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        Assert.Equal(CreditFacilityStatus.Active, (await h.FacilityAsync()).Status);
        Assert.Contains((await h.SummaryAsync()).SettlementBlockers, b => b.Contains("not yet reconciled"));
    }

    [Fact]
    public async Task MX_OVERPAID_a_teller_payment_after_the_offset_overpays_and_the_loan_settles_only_after_an_approved_refund()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var grain = decimal.Round(l * 0.6m, 2);
        var g = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-OVER", grain);
        Assert.True((await h.PostAsync(g.Reservation!)).IsSuccess);
        // The FAC also pays everything in cash at a branch: core banking accepts it and holds the loan OVERPAID (Dec 2).
        var teller = decimal.Round(l * 0.7m, 2);
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, teller, null, paymentType: SimPaymentType.Cash);
        Assert.Equal(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        var over = grain + teller - l;

        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();

        Assert.Equal(CreditFacilityStatus.Overpaid, (await h.FacilityAsync()).Status);
        var x = Assert.Single(await h.CasesAsync());
        Assert.Equal(ExcessValueType.Overpayment, x.ExcessType);
        Assert.Equal(over, x.Amount);
        Assert.StartsWith("Teller", x.SourceKey); // the excess is the teller's cash, not the grain
        Assert.NotNull(x.ExceptionId);
        Assert.DoesNotContain(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.FacilitySettled);

        // A disbursement officer requests the refund; four people approve it; it goes through the orchestrator as FT-009.
        var proposed = await h.ProposeAsync(x.Id, ExcessTreatment.Refund);
        Assert.True(proposed.IsSuccess, proposed.Error);
        await h.ApproveAsync(proposed.Value.ApprovalRequestId!.Value);
        var done = await h.ExecuteAsync(x.Id);
        Assert.True(done.IsSuccess, done.Error);

        var refund = Assert.Single(h.Sim.TransactionsOf(h.P.Loan.Id), t => t.Type == SimTransactionType.CreditBalanceRefund);
        Assert.Equal(over, refund.Amount);
        var instruction = await h.PostingAsync((await h.CasesAsync()).Single().PostingInstructionId!.Value);
        Assert.Equal(FinancialTransactionType.RefundOrExcess, instruction.TransactionType);
        Assert.Equal(SimLoanStatus.Closed, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        Assert.Equal(ExcessCaseStatus.Resolved, (await h.CasesAsync()).Single().Status);

        await h.ReconcileLoanAsync();
        Assert.Equal(CreditFacilityStatus.Settled, (await h.FacilityAsync()).Status);
        var settled = Assert.Single(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.FacilitySettled);
        Assert.Contains(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.ExcessValueResolved);
        Assert.True((await h.SummaryAsync()).SettlementReady);
        Assert.NotNull(settled);
    }

    [Fact]
    public async Task MX_OVERPAID_the_refund_is_never_more_than_core_banking_holds_over()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 60_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        var x = Assert.Single(await h.CasesAsync());
        var proposed = await h.ProposeAsync(x.Id, ExcessTreatment.Refund);
        Assert.True(proposed.IsSuccess, proposed.Error);
        await h.ApproveAsync(proposed.Value.ApprovalRequestId!.Value);
        // Part of the overpayment is taken back in core banking before the refund goes.
        var payment = h.Sim.TransactionsOf(h.P.Loan.Id).Last(t => t.Type == SimTransactionType.Repayment);
        h.Sim.Undo(h.P.Loan.Id, payment.Id);
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 10_000m, null, paymentType: SimPaymentType.Cash);

        await h.ExecuteAsync(x.Id);
        Assert.DoesNotContain(h.Sim.TransactionsOf(h.P.Loan.Id), t => t.Type == SimTransactionType.CreditBalanceRefund);
        Assert.NotEqual(ExcessCaseStatus.Resolved, (await h.CasesAsync()).Single().Status);
        Assert.NotEqual(CreditFacilityStatus.Settled, (await h.FacilityAsync()).Status);
    }

    [Fact]
    public async Task MX_OVERPAID_a_refund_core_banking_refused_can_be_retried_under_a_fresh_approval_and_posting()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 60_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        var x = Assert.Single(await h.CasesAsync());
        var proposed = await h.ProposeAsync(x.Id, ExcessTreatment.Refund);
        Assert.True(proposed.IsSuccess, proposed.Error);
        var firstApproval = proposed.Value.ApprovalRequestId!.Value;
        await h.ApproveAsync(firstApproval);

        // Core banking refuses the refund: nothing reaches the borrower.
        var real = h.Sim.CreateFineractDirectService();
        var refusing = new ScriptedCoreBanking(real)
        {
            OnPost = r => r.Command == "creditBalanceRefund"
                ? Task.FromResult(new FineractWriteResult(FineractWriteOutcome.Rejected, null, 400, "{}",
                    "{\"defaultUserMessage\":\"Payment type is not allowed\"}", "Payment type is not allowed", DateTime.UtcNow, DateTime.UtcNow, r.Command))
                : real.PostLoanTransactionAsync(r),
        };
        await h.ExecuteAsync(x.Id, cbs: refusing);
        await h.PostingWorkAsync();
        await h.CoordinateAsync();
        var failedPosting = (await h.AuditAsync()).Single(a => a.EntityId == x.Id && a.Action == "RefundSent");
        Assert.DoesNotContain(h.Sim.TransactionsOf(h.P.Loan.Id), t => t.Type == SimTransactionType.CreditBalanceRefund);

        // The case is open again, with nothing tying it to the used approval or the failed posting.
        var reopened = (await h.CasesAsync()).Single();
        Assert.Equal(ExcessCaseStatus.Open, reopened.Status);
        Assert.Null(reopened.ApprovalRequestId);
        Assert.Null(reopened.PostingInstructionId);
        Assert.Single(await h.AuditAsync(), a => a.EntityId == x.Id && a.Action == "RefundFailed");

        // A fresh proposal, a fresh approval and a fresh posting refund it.
        var again = await h.ProposeAsync(x.Id, ExcessTreatment.Refund);
        Assert.True(again.IsSuccess, again.Error);
        Assert.NotEqual(firstApproval, again.Value.ApprovalRequestId);
        await h.ApproveAsync(again.Value.ApprovalRequestId!.Value);
        var done = await h.ExecuteAsync(x.Id);
        Assert.True(done.IsSuccess, done.Error);

        var refund = Assert.Single(h.Sim.TransactionsOf(h.P.Loan.Id), t => t.Type == SimTransactionType.CreditBalanceRefund);
        Assert.Equal(60_000m, refund.Amount);
        var final = (await h.CasesAsync()).Single();
        Assert.Equal(ExcessCaseStatus.Resolved, final.Status);
        var retryPosting = await h.PostingAsync(final.PostingInstructionId!.Value);
        Assert.Equal($"{x.Reference}-R2", retryPosting.SourceTransactionId);
        Assert.Equal(PostingStatus.Confirmed, retryPosting.Status);
        Assert.NotNull(failedPosting);
    }

    [Fact]
    public async Task MX_OVERPAID_an_overpayment_that_grows_after_its_refund_was_proposed_gets_a_case_for_the_rest()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 10_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        var first = Assert.Single(await h.CasesAsync());
        Assert.Equal(10_000m, first.Amount);
        var proposed = await h.ProposeAsync(first.Id, ExcessTreatment.Refund);
        Assert.True(proposed.IsSuccess, proposed.Error);

        // A nightly debit overpays the loan by another 5,000 while the refund of the first 10,000 waits for approval.
        Assert.True(h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, 5_000m, null, paymentType: SimPaymentType.Cash).IsSuccess);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        Assert.Single(await h.CasesAsync()); // the proposed case keeps its amount; nothing doubles up while it is open

        await h.ApproveAsync(proposed.Value.ApprovalRequestId!.Value);
        var done = await h.ExecuteAsync(first.Id);
        Assert.True(done.IsSuccess, done.Error);
        Assert.Equal(ExcessCaseStatus.Resolved, (await h.CasesAsync()).Single(c => c.Id == first.Id).Status);
        Assert.Equal(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.P.Loan.Id)!.Status);

        // The 5,000 core banking still holds over is a new episode and gets its own case.
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        var cases = await h.CasesAsync();
        Assert.Equal(2, cases.Count);
        var second = cases.Single(c => c.Id != first.Id);
        Assert.Equal(ExcessValueType.Overpayment, second.ExcessType);
        Assert.Equal(5_000m, second.Amount);
        Assert.Equal(ExcessCaseStatus.Open, second.Status);
        Assert.Equal(CreditFacilityStatus.Overpaid, (await h.FacilityAsync()).Status);

        // Read again, the same episode finds its case: still two.
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        Assert.Equal(2, (await h.CasesAsync()).Count);
    }

    [Fact]
    public async Task MX_OVERPAID_with_mixed_repayment_off_an_overpaid_loan_is_left_as_before()
    {
        var h = await MixedHarness.StartAsync();
        h.Switches.On.Remove(FinancialSwitchNames.MixedRepaymentEnabled);
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 5_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        Assert.Equal(CreditFacilityStatus.Active, (await h.FacilityAsync()).Status);
        Assert.Empty(await h.CasesAsync());
    }

    [Fact]
    public async Task MX_OVERPAID_a_reversed_overpayment_returns_the_facility_to_active_and_it_takes_repayments_again()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 5_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        Assert.Equal(CreditFacilityStatus.Overpaid, (await h.FacilityAsync()).Status);

        // The teller payment is reversed in core banking: the loan is active again and owes money.
        var teller = h.Sim.TransactionsOf(h.P.Loan.Id).Last(t => t.Type == SimTransactionType.Repayment);
        Assert.True(h.Sim.Undo(h.P.Loan.Id, teller.Id).IsSuccess);
        Assert.Equal(SimLoanStatus.Active, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();

        Assert.Equal(CreditFacilityStatus.Active, (await h.FacilityAsync()).Status);
        Assert.Equal(ExcessCaseStatus.Resolved, Assert.Single(await h.CasesAsync()).Status);
        var o = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-AFTER-REV", 100_000m);
        Assert.Equal(ReservationDecision.Reserved, o.Decision);
    }

    [Fact]
    public async Task MX_OVERPAID_the_coordination_alone_returns_an_overpaid_facility_to_active()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 5_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        Assert.Equal(CreditFacilityStatus.Overpaid, (await h.FacilityAsync()).Status);
        var teller = h.Sim.TransactionsOf(h.P.Loan.Id).Last(t => t.Type == SimTransactionType.Repayment);
        Assert.True(h.Sim.Undo(h.P.Loan.Id, teller.Id).IsSuccess);

        await h.CoordinateAsync();
        Assert.Equal(CreditFacilityStatus.Active, (await h.FacilityAsync()).Status);
    }

    [Fact]
    public async Task MX_OVERPAID_an_overpaid_loan_still_settles_after_mixed_repayment_is_switched_off()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 5_000m, null, paymentType: SimPaymentType.Cash);
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        Assert.Equal(CreditFacilityStatus.Overpaid, (await h.FacilityAsync()).Status);

        // The bank switches mixed repayment off (its rollback); the overpayment is refunded by another route.
        h.Switches.On.Remove(FinancialSwitchNames.MixedRepaymentEnabled);
        Assert.True(h.Sim.CreditBalanceRefund(h.P.Loan.Id, h.Sim.Today, 5_000m, "BRANCH-REFUND-1").IsSuccess);
        Assert.Equal(SimLoanStatus.Closed, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        await h.ReconcileLoanAsync();
        await h.ReconcileLoanAsync();

        Assert.Equal(CreditFacilityStatus.Settled, (await h.FacilityAsync()).Status);
    }
}
