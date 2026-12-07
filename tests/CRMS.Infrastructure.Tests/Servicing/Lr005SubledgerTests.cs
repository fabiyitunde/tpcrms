using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// CRMS-LR-005 (CRMSQA#9) rows the Wave A tests left partial or not done, named after their register IDs:
/// interest accrual and posting read back from core banking (SL-T04, SL-T05), the full set of balance totals
/// (SL-BAL, SL-R10), the PM's worked examples run through core banking's order (SL-X1, SL-X2), and the
/// principal identity made to fail (SL-INV). Core banking (the simulator) is the ledger throughout; the CRMS
/// only reads it back.
/// </summary>
public class Lr005SubledgerTests
{
    // ₦1,000,000 over 12 months at 24% a year: the first instalment carries ₦20,000 interest, as in the PM's
    // examples on CRMSQA#9.
    private static ServicingReadBackHarness PmLoan(string name) =>
        new(name, repayments: 12, loanPrincipal: 1_000_000m, annualRate: 24m);

    private static PortalFacilityResolver Resolver(ServicingReadBackHarness h) => new(new CreditFacilityRepository(h.Db), h.Switches);

    private static PortalServicingRequest Ask(ServicingReadBackHarness h) => new(h.Profile.Reference, h.Profile.FacId.ToString());

    [Fact]
    public async Task SL_T04_Interest_accrual_is_taken_from_core_bankings_accruals_beyond_what_has_fallen_due()
    {
        var h = PmLoan(nameof(SL_T04_Interest_accrual_is_taken_from_core_bankings_accruals_beyond_what_has_fallen_due));
        // Core banking's periodic accrual: each period's interest as it falls due (1 Oct, 1 Nov, 1 Dec), and four
        // days of December's on 5 Dec.
        var due = h.Loan.Schedule.Take(3).Sum(p => p.InterestDue);
        foreach (var p in h.Loan.Schedule.Take(3))
            h.Sim.Accrue(h.Loan.Id, p.Due, p.InterestDue);
        h.Sim.Accrue(h.Loan.Id, new DateOnly(2026, 12, 5), 2_000m);

        await h.ReadAsync();

        var accruals = h.Events().Where(e => e.EventType == LoanFinancialEventType.Accrual).ToList();
        Assert.Equal(4, accruals.Count);
        Assert.All(accruals, a => Assert.Equal(0m, a.PrincipalPortion));
        var p0 = h.Projections().Single();
        Assert.Equal(ServicingReconciliationStatus.Clean, p0.ReconciliationStatus);
        Assert.Equal(2_000m, p0.AccruedUnpostedInterest);
        Assert.Equal(due, p0.PostedUnpaidInterest);
        // An accrual is income recognition, not money in: no repayment, and nothing owed moves.
        Assert.Equal(0m, p0.ConfirmedRepaymentsTotal);
        Assert.Equal(1_000_000m, p0.OutstandingPrincipal);
    }

    [Fact]
    public async Task SL_T04_A_loan_core_banking_posts_no_accruals_for_has_no_accrued_figure_not_zero()
    {
        var h = PmLoan(nameof(SL_T04_A_loan_core_banking_posts_no_accruals_for_has_no_accrued_figure_not_zero));

        await h.ReadAsync();

        Assert.Null(h.Projections().Single().AccruedUnpostedInterest);
    }

    [Fact]
    public async Task SL_T05_Interest_posting_state_due_unpaid_paid_and_restored_on_reversal()
    {
        var h = PmLoan(nameof(SL_T05_Interest_posting_state_due_unpaid_paid_and_restored_on_reversal));
        var dueInterest = h.Loan.Schedule.Take(3).Sum(p => p.InterestDue);

        await h.ReadAsync();
        Assert.Equal(dueInterest, h.Projections()[^1].PostedUnpaidInterest);

        // ₦20,000 pays the first instalment's interest: posted and paid.
        var pay = h.Repay(20_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var paid = h.Projections()[^1];
        Assert.Equal(dueInterest - 20_000m, paid.PostedUnpaidInterest);
        Assert.Equal(20_000m, h.Events().Single(e => e.CbsTransactionId == pay.Id && e.Revision == 0).InterestPortion);

        // Reversed in core banking: the interest is unpaid again, and the reversal is counted apart.
        h.Sim.Undo(h.Loan.Id, pay.Id);
        await h.ReadAsync();
        var undone = h.Projections()[^1];
        Assert.Equal(dueInterest, undone.PostedUnpaidInterest);
        Assert.Equal(20_000m, undone.ReversedRepaymentsTotal);
        Assert.Equal(0m, undone.ConfirmedRepaymentsTotal);
    }

    [Fact]
    public async Task SL_X1_A_15000_receipt_pays_the_5000_charge_and_10000_interest_and_leaves_principal_untouched()
    {
        var h = PmLoan(nameof(SL_X1_A_15000_receipt_pays_the_5000_charge_and_10000_interest_and_leaves_principal_untouched));
        h.Sim.AddCharge(h.Loan.Id, new DateOnly(2026, 10, 1), 5_000m);

        var receipt = h.Repay(15_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();

        var row = h.Events().Single(e => e.CbsTransactionId == receipt.Id);
        Assert.Equal((15_000m, 5_000m, 10_000m, 0m), (row.Amount, row.FeePortion, row.InterestPortion, row.PrincipalPortion));
        var first = (await h.Cbs.GetLoanWithTransactionsAsync(h.Loan.Id)).Value.Loan.RepaymentSchedule.Single(p => p.Period == 1);
        Assert.Equal(10_000m, first.InterestOutstanding); // ₦10,000 of interest still due
        Assert.Equal(1_000_000m, h.Projections()[^1].OutstandingPrincipal);
        Assert.Equal(ServicingReconciliationStatus.Clean, h.Projections()[^1].ReconciliationStatus);
    }

    [Fact]
    public async Task SL_X2_Reversing_100000_restores_charges_interest_and_principal_and_keeps_the_original()
    {
        var h = PmLoan(nameof(SL_X2_Reversing_100000_restores_charges_interest_and_principal_and_keeps_the_original));
        h.Sim.AddCharge(h.Loan.Id, new DateOnly(2026, 10, 1), 5_000m);

        var payment = h.Repay(100_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var original = h.Events().Single(e => e.CbsTransactionId == payment.Id);
        Assert.Equal((5_000m, 20_000m, 75_000m), (original.FeePortion, original.InterestPortion, original.PrincipalPortion));
        Assert.Equal(925_000m, h.Projections()[^1].OutstandingPrincipal);

        h.Sim.Undo(h.Loan.Id, payment.Id);
        await h.ReadAsync();

        var rows = h.Events().Where(e => e.CbsTransactionId == payment.Id).OrderBy(e => e.Revision).ToList();
        Assert.Equal(2, rows.Count);
        Assert.True(rows[0].IsReversed);
        Assert.Equal(100_000m, rows[0].Amount); // the original is kept as posted
        Assert.Equal(LoanFinancialEventType.Reversal, rows[1].EventType);
        Assert.Equal(0m, LoanEventLedger.Net(rows).Amount);
        var after = h.Projections()[^1];
        Assert.Equal(1_000_000m, after.OutstandingPrincipal);
        Assert.Equal(5_000m, after.OutstandingFees);
        Assert.Equal(100_000m, after.ReversedRepaymentsTotal);
        Assert.Equal(ServicingReconciliationStatus.Clean, after.ReconciliationStatus);
    }

    [Fact]
    public async Task SL_BAL_The_balance_carries_every_total_once_its_switch_is_on()
    {
        var h = PmLoan(nameof(SL_BAL_The_balance_carries_every_total_once_its_switch_is_on));
        h.Sim.AddCharge(h.Loan.Id, new DateOnly(2026, 11, 1), 5_000m);
        foreach (var period in h.Loan.Schedule.Take(3))
            h.Sim.Accrue(h.Loan.Id, period.Due, period.InterestDue);
        h.Sim.Accrue(h.Loan.Id, new DateOnly(2026, 12, 5), 1_500m);
        var undone = h.Repay(30_000m, new DateOnly(2026, 10, 1));
        h.Repay(103_333.33m, new DateOnly(2026, 10, 1));
        h.Sim.Undo(h.Loan.Id, undone.Id);
        await h.ReadAsync();
        var handler = new GetPortalBalanceHandler(Resolver(h), h.Repo, clock: h.Sim.UtcNow);

        var without = (await handler.Handle(new GetPortalBalanceQuery(Ask(h)))).Data!;
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalBalanceTotals);
        var with = (await handler.Handle(new GetPortalBalanceQuery(Ask(h)))).Data!;

        Assert.Null(without.Totals);
        var t = with.Totals!;
        var p = h.Projections()[^1];
        Assert.Equal(h.Facility.FacilityLimit, t.FacilityLimit);
        Assert.Equal(0m, t.Undrawn); // fully disbursed (Scenario A)
        Assert.Equal(1_500m, t.AccruedUnpostedInterest);
        Assert.Equal(p.PostedUnpaidInterest, t.PostedUnpaidInterest);
        Assert.Equal(5_000m, t.UnpaidCharges);
        Assert.Equal(0m, t.UnappliedFunds);
        Assert.Equal(30_000m, t.ReversedRepaymentsTotal);
        Assert.Equal(p.TotalOutstanding - p.DueNow, t.NotYetDue);
        Assert.Equal("NOT_SETTLED", t.SettlementStatus);
        Assert.Equal(p.AsOf, t.LastReconciledAt);
        Assert.Equal(0, t.OpenExceptions);
    }

    [Fact]
    public async Task SL_R10_Projected_due_overdue_and_confirmed_are_kept_apart()
    {
        var h = PmLoan(nameof(SL_R10_Projected_due_overdue_and_confirmed_are_kept_apart));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalBalanceTotals);
        h.Repay(103_333.33m, new DateOnly(2026, 10, 1)); // the first instalment, exactly
        await h.ReadAsync();

        var b = (await new GetPortalBalanceHandler(Resolver(h), h.Repo, clock: h.Sim.UtcNow)
            .Handle(new GetPortalBalanceQuery(Ask(h)))).Data!;

        Assert.Equal(103_333.33m, b.ConfirmedRepaymentsTotal);
        Assert.True(b.DueNow > 0);
        Assert.True(b.Overdue > 0);
        Assert.Equal(b.TotalOutstanding, b.DueNow + b.Totals!.NotYetDue);
        // Nothing is disputed: no difference with core banking is open.
        Assert.Equal(0, b.Totals.OpenExceptions);
    }

    [Fact]
    public async Task SL_BAL_A_balance_core_banking_could_not_give_has_a_totals_block_with_no_figures()
    {
        var h = PmLoan(nameof(SL_BAL_A_balance_core_banking_could_not_give_has_a_totals_block_with_no_figures));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalBalanceTotals);
        h.Cbs.Down = true;
        await h.ReadAsync();

        var t = (await new GetPortalBalanceHandler(Resolver(h), h.Repo).Handle(new GetPortalBalanceQuery(Ask(h)))).Data!.Totals!;

        Assert.Null(t.Undrawn);
        Assert.Null(t.PostedUnpaidInterest);
        Assert.Null(t.UnpaidCharges);
        Assert.Null(t.NotYetDue);
        Assert.Null(t.LastReconciledAt);
    }

    [Fact]
    public async Task SL_INV_A_mirror_whose_principal_does_not_add_up_to_core_bankings_is_held_as_a_mismatch()
    {
        var h = PmLoan(nameof(SL_INV_A_mirror_whose_principal_does_not_add_up_to_core_bankings_is_held_as_a_mismatch));
        await h.ReadAsync();
        Assert.Equal(ServicingReconciliationStatus.Clean, h.Projections()[^1].ReconciliationStatus);

        // A repayment the CRMS holds that core banking never posted: drawn less repaid no longer equals core
        // banking's outstanding principal.
        h.Db.LoanFinancialEvents.Add(LoanFinancialEvent.FromCoreBanking(h.Facility.Id, 99_999, FineractLoanTransaction.Repayment,
            "loanTransactionType.repayment", LoanFinancialEventType.Repayment, 50_000m, 50_000m, 0, 0, 0, 0, 950_000m, "NGN",
            new DateOnly(2026, 10, 1), null, null, null, null, RepaymentChannel.Unknown, false, DateTime.UtcNow, "test"));
        await h.Db.SaveChangesAsync();
        await h.ReadAsync();

        var open = h.Db.ServicingReconciliationExceptions.Where(x => x.Status == ServicingExceptionStatus.Open).ToList();
        var inv = Assert.Single(open, x => x.ExceptionType == ServicingExceptionType.OutstandingPrincipalMismatch);
        Assert.Equal("950,000.00", inv.Expected);
        Assert.Equal("1,000,000.00", inv.Actual);
        Assert.Equal(ServicingReconciliationStatus.Mismatch, h.Projections()[^1].ReconciliationStatus);
        // Held, never adjusted: core banking's figure is what the snapshot shows.
        Assert.Equal(1_000_000m, h.Projections()[^1].OutstandingPrincipal);
    }
}
