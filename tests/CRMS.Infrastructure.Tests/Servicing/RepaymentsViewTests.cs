using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>The staff Repayments tab and its refresh (CRMS-LR-005, LR-010), and ledger edge cases.</summary>
public class RepaymentsViewTests
{
    private static GetRepaymentsViewHandler View(ServicingReadBackHarness h) => new(new CreditFacilityRepository(h.Db), h.Repo, h.Switches);

    private static RefreshFacilityFromCoreBankingHandler Refresh(ServicingReadBackHarness h) =>
        new(new CreditFacilityRepository(h.Db), h.Sync(), h.Switches, h.Db);

    [Fact]
    public async Task With_read_back_off_the_tab_is_hidden_and_refresh_is_refused()
    {
        var h = new ServicingReadBackHarness(nameof(With_read_back_off_the_tab_is_hidden_and_refresh_is_refused));
        h.Switches.On.Clear();

        var view = await View(h).Handle(new GetRepaymentsViewQuery(FacilityTrack.Rhshf, h.Profile.Id));
        var refresh = await Refresh(h).Handle(new RefreshFacilityFromCoreBankingCommand(FacilityTrack.Rhshf, h.Profile.Id, "Officer"));

        Assert.False(view.Data!.Enabled);
        Assert.Null(view.Data.Facility);
        Assert.False(refresh.IsSuccess);
        Assert.Empty(h.Events());
    }

    [Fact]
    public async Task Refresh_reads_the_loan_and_the_tab_shows_balance_schedule_and_transactions_by_case_reference()
    {
        var h = new ServicingReadBackHarness(nameof(Refresh_reads_the_loan_and_the_tab_shows_balance_schedule_and_transactions_by_case_reference));
        h.Repay(2_000_000m, new DateOnly(2026, 10, 1));

        var refresh = await Refresh(h).Handle(new RefreshFacilityFromCoreBankingCommand(FacilityTrack.Rhshf, Guid.Empty, "Officer", h.Profile.Reference));
        var view = (await View(h).Handle(new GetRepaymentsViewQuery(FacilityTrack.Rhshf, Guid.Empty, h.Profile.Reference))).Data!;

        Assert.True(refresh.IsSuccess, refresh.Error);
        Assert.True(view.Enabled);
        Assert.Equal(h.Facility.Id, view.Facility!.FacilityId);
        Assert.Equal(ServicingReconciliationStatus.Clean, view.Latest!.ReconciliationStatus);
        Assert.Equal(h.Loan.TotalOutstanding, view.LatestAvailable!.TotalOutstanding);
        Assert.Equal(h.Loan.Schedule.Count, view.Schedule.Count);
        Assert.Equal(2, view.Transactions.Count);
        Assert.Empty(view.Exceptions);
    }

    [Fact]
    public async Task A_case_with_no_booked_loan_shows_no_facility()
    {
        var h = new ServicingReadBackHarness(nameof(A_case_with_no_booked_loan_shows_no_facility));

        var view = (await View(h).Handle(new GetRepaymentsViewQuery(FacilityTrack.Namp, Guid.NewGuid()))).Data!;

        Assert.True(view.Enabled);
        Assert.Null(view.Facility);
    }

    [Fact]
    public void A_transaction_first_seen_already_reversed_is_recorded_with_its_reversal_and_nets_to_nothing()
    {
        var tx = new FineractLoanTransaction(5, FineractLoanTransaction.Repayment, "loanTransactionType.repayment", "Repayment",
            new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1), 100m, 80m, 20m, 0, 0, 0, 900m, null, ManuallyReversed: true,
            null, null, null, null, null, null, "NGN");

        var changes = LoanEventLedger.Apply(Guid.NewGuid(), "NGN", [], [tx, tx], _ => RepaymentChannel.Unknown, DateTime.UtcNow, "c");

        Assert.Equal(1, changes.NewTransactions);
        Assert.Equal(2, changes.Added.Count);
        Assert.True(changes.Added[0].IsReversed);
        Assert.Equal(LoanFinancialEventType.Reversal, changes.Added[1].EventType);
        Assert.True(LoanEventLedger.Net(changes.Added).IsZero);
    }

    [Fact]
    public void A_transaction_core_banking_no_longer_lists_is_reported_not_removed()
    {
        var facilityId = Guid.NewGuid();
        var held = LoanFinancialEvent.FromCoreBanking(facilityId, 9, FineractLoanTransaction.Repayment, null, LoanFinancialEventType.Repayment,
            50m, 50m, 0, 0, 0, 0, null, "NGN", new DateOnly(2026, 10, 1), null, null, null, null, RepaymentChannel.Unknown, false,
            DateTime.UtcNow, null);

        var changes = LoanEventLedger.Apply(facilityId, "NGN", [held], [], _ => RepaymentChannel.Unknown, DateTime.UtcNow, "c");

        Assert.Equal([9L], changes.MissingFromCoreBanking);
        Assert.Empty(changes.Added);
    }
}
