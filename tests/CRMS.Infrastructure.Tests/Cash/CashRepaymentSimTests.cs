using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Tests.Servicing;

namespace CRMS.Infrastructure.Tests.Cash;

/// <summary>
/// The main cash route, the borrower's own BOA account (CRMS-LR-010 channel E, with B and C paying into it): core banking
/// collects and the CRMS only reads, shows and reconciles what it did; the CRMS posts nothing here. Against the core banking
/// simulator, which keeps core banking's own waterfall and its all-or-nothing nightly debit; only the sandbox proves the
/// real overdue sweep and run history (check V in docs/loan-repayment/test-environment-checks.md).
/// </summary>
public class CashRepaymentSimTests
{
    [Fact]
    public async Task CT_03_and_CS_PARTIAL_a_partial_repayment_core_banking_takes_is_applied_and_the_rest_stays_due()
    {
        // With the overdue sweep on, core banking posts what the account holds toward an overdue instalment; the simulator
        // posts the same kind of repayment for part of what is due.
        var h = new ServicingReadBackHarness(nameof(CT_03_and_CS_PARTIAL_a_partial_repayment_core_banking_takes_is_applied_and_the_rest_stays_due));
        await h.ReadAsync();
        var before = h.Loan.TotalOutstanding;
        h.Repay(150_000m, new DateOnly(2026, 11, 5), SimPaymentType.Cash);

        await h.ReadAsync();

        var latest = h.Projections()[^1];
        Assert.Equal(before - 150_000m, latest.TotalOutstanding);
        Assert.True(latest.TotalOutstanding > 0);
        Assert.Equal(150_000m, latest.ConfirmedRepaymentsTotal);
        Assert.NotEqual(CreditFacilityStatus.Settled, h.Db.CreditFacilities.Single().Status);
    }

    [Fact]
    public async Task DOD_05_and_CS_ALLOC_the_split_of_each_cash_repayment_is_core_bankings_own_and_adds_up_to_what_was_received()
    {
        var h = new ServicingReadBackHarness(nameof(DOD_05_and_CS_ALLOC_the_split_of_each_cash_repayment_is_core_bankings_own_and_adds_up_to_what_was_received),
            savings: 100_000_000m);
        h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1));
        h.Repay(80_000m, new DateOnly(2026, 10, 9), SimPaymentType.Cash);

        await h.ReadAsync();

        var repayments = h.Events().Where(e => e.EventType == LoanFinancialEventType.Repayment).ToList();
        Assert.Equal(2, repayments.Count);
        Assert.All(repayments, e =>
        {
            var s = e.Split;
            Assert.Equal(e.Amount, s.Principal + s.Interest + s.Fees + s.Penalties + s.Overpayment);
            var cbs = h.Sim.TransactionsOf(h.Loan.Id).Single(t => t.Id == e.CbsTransactionId);
            Assert.Equal(cbs.PrincipalPortion, s.Principal);
            Assert.Equal(cbs.InterestPortion, s.Interest);
        });
    }

    [Fact]
    public async Task DOD_02_and_CS_FAILED_a_nightly_debit_the_account_cannot_cover_takes_nothing_and_no_cash_is_assumed()
    {
        var h = new ServicingReadBackHarness(nameof(DOD_02_and_CS_FAILED_a_nightly_debit_the_account_cannot_cover_takes_nothing_and_no_cash_is_assumed),
            savings: 1_000m);
        var before = h.Loan.TotalOutstanding;
        var run = Assert.Single(h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1)));
        Assert.False(run.Success);

        await h.ReadAsync();

        Assert.DoesNotContain(h.Events(), e => e.EventType == LoanFinancialEventType.Repayment);
        Assert.Equal(before, h.Projections()[^1].TotalOutstanding);
    }
}
