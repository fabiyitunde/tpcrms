using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// Reading a booked loan back from core banking (CRMS-LR-005 TxnReadback, LR-010): the shapes in
/// Fixtures/CoreBanking follow core banking's own LoanTransactionData, StandingInstructionHistoryData
/// and JournalEntryData field names; the simulator round trips drive the real client.
/// </summary>
public class CoreBankingReadBackMappingTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CoreBanking", name));

    [Fact]
    public void Loan_transactions_map_with_their_split_dates_channel_details_and_reversal_flag()
    {
        var read = FineractServicingMapper.MapLoanWithTransactions(Fixture("loan-with-transactions.json"), new DateTime(2026, 12, 5, 8, 0, 0, DateTimeKind.Utc));

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error : null);
        var loan = read.Value;
        Assert.Equal("RHSHF-2026-0042-C1", loan.ExternalId);
        Assert.Equal(1001, loan.ClientId);
        Assert.Equal(5001, loan.LinkedAccountId);
        Assert.Equal("NGN", loan.CurrencyCode);
        Assert.Equal(925_000m, loan.Loan.Summary.PrincipalOutstanding);
        Assert.Equal(2, loan.Loan.RepaymentSchedule.Count);
        Assert.Equal(3, loan.Transactions.Count);

        var disbursement = loan.Transactions[0];
        Assert.Equal(FineractLoanTransaction.Disbursement, disbursement.TypeId);
        Assert.Equal(1_000_000m, disbursement.Amount);

        var debit = loan.Transactions[1];
        Assert.Equal(70002, debit.Id);
        Assert.Equal(new DateOnly(2026, 11, 1), debit.Date);
        Assert.Equal(new DateOnly(2026, 11, 2), debit.SubmittedOn);
        Assert.Equal((100_000m, 75_000m, 20_000m, 5_000m, 0m, 0m),
            (debit.Amount, debit.PrincipalPortion, debit.InterestPortion, debit.FeeChargesPortion, debit.PenaltyChargesPortion, debit.OverpaymentPortion));
        Assert.Equal(925_000m, debit.OutstandingLoanBalance);
        Assert.Contains("Standing instruction", debit.TransferDescription);
        Assert.False(debit.ManuallyReversed);

        var teller = loan.Transactions[2];
        Assert.True(teller.ManuallyReversed);
        Assert.Equal("BOA-TLR-55120", teller.ExternalId);
        Assert.Equal("Cash", teller.PaymentTypeName);
        Assert.True(teller.PaymentTypeIsCash);
        Assert.Equal("R-0091", teller.ReceiptNumber);
        Assert.Equal("NGN", teller.CurrencyCode); // the loan's, when the transaction leaves it out
    }

    [Fact]
    public void A_transaction_without_an_id_or_date_refuses_the_whole_read_rather_than_guessing()
    {
        var json = Fixture("loan-with-transactions.json").Replace("\"date\": [2026, 11, 15], ", "");

        var read = FineractServicingMapper.MapLoanWithTransactions(json, DateTime.UtcNow);

        Assert.True(read.IsFailure);
    }

    [Fact]
    public void Standing_instruction_history_maps_successes_and_failures_with_a_stable_key()
    {
        var runs = FineractServicingMapper.MapStandingInstructionHistory(Fixture("standing-instruction-history.json"));

        Assert.Equal(2, runs.Count);
        Assert.True(runs[0].Succeeded);
        var failed = runs[1];
        Assert.False(failed.Succeeded);
        Assert.Equal(9123, failed.ToAccountId);
        Assert.Equal(FineractStandingInstructionRun.LoanAccountType, failed.ToAccountTypeId);
        Assert.Equal(5001, failed.FromAccountId);
        Assert.Equal(520_000m, failed.Amount);
        Assert.Equal(new DateOnly(2026, 12, 1), failed.ExecutionDate);
        Assert.Equal("Insufficient account balance.", failed.ErrorLog);
        Assert.Equal("SI300:2026-12-01:failed:520000.00", failed.HistoryKey);
        Assert.NotEqual(runs[0].HistoryKey, failed.HistoryKey);
    }

    [Fact]
    public void Journal_entries_map_account_side_and_transaction_reference()
    {
        var entries = FineractServicingMapper.MapJournalEntries(Fixture("journal-entries.json"));

        Assert.Equal(2, entries.Count);
        Assert.Equal(("DEBIT", 100_000m, "L70002", "LIABILITY"), (entries[0].EntryType, entries[0].Amount, entries[0].TransactionId, entries[0].GlAccountType));
        Assert.Equal(("CREDIT", 75_000m, "130100"), (entries[1].EntryType, entries[1].Amount, entries[1].GlAccountCode));
        Assert.Equal(9123, entries[1].EntityId);
    }

    [Fact]
    public void Dates_written_as_text_are_read_as_well_as_arrays()
    {
        var runs = FineractServicingMapper.MapStandingInstructionHistory(
            """[{"standingInstructionId":1,"toAccount":{"id":2},"amount":10,"status":"failed","executionTime":"2026-12-01"}]""");

        Assert.Equal(new DateOnly(2026, 12, 1), Assert.Single(runs).ExecutionDate);
    }

    // ── The real client against the simulator ────────────────────────────────────────────────────

    private static (CoreBankingSimulator Sim, FineractDirectService Cbs, SimLoan Loan, SimSavingsAccount Savings) ActiveLoan(decimal savings = 0m)
    {
        var sim = new CoreBankingSimulator { UtcNow = () => new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc) };
        sim.AddLoanProduct(7, "RH-SHF Inputs", 12m);
        var client = sim.AddClient("Kano Farmers Coop");
        var account = sim.AddSavingsAccount(client.Id, "0123456789", savings);
        var start = new DateOnly(2026, 9, 1);
        var loan = sim.CreateLoan(client.Id, 7, 600_000m, 6, 1, 12m, start, start, "RHSHF-2026-0001-C1", account.Id, true).Value!;
        sim.Approve(loan.Id, start, null);
        sim.Disburse(loan.Id, start, null, toSavings: false);
        return (sim, sim.CreateFineractDirectService(), loan, account);
    }

    [Fact]
    public async Task The_real_client_reads_a_simulated_loan_with_its_transactions()
    {
        var (sim, cbs, loan, _) = ActiveLoan();
        sim.Repay(loan.Id, new DateOnly(2026, 10, 1), 50_000m, "BOA-TLR-1", paymentType: SimPaymentType.Cash);

        var read = await cbs.GetLoanWithTransactionsAsync(loan.Id);

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error : null);
        Assert.Equal("RHSHF-2026-0001-C1", read.Value.ExternalId);
        Assert.Equal(2, read.Value.Transactions.Count);
        var repayment = read.Value.Transactions[1];
        Assert.Equal(50_000m, repayment.Amount);
        Assert.Equal(repayment.Amount, repayment.PrincipalPortion + repayment.InterestPortion + repayment.OverpaymentPortion);
        Assert.Equal("Cash", repayment.PaymentTypeName);
        Assert.Contains(sim.Calls, c => c.Path.Contains("associations=transactions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_real_client_reads_nightly_debit_failures_and_journal_entries_from_the_simulator()
    {
        var (sim, cbs, loan, savings) = ActiveLoan(savings: 10m);
        sim.RunStandingInstructions(new DateOnly(2026, 10, 1));

        var runs = await cbs.GetStandingInstructionHistoryAsync(new StandingInstructionHistoryQuery(
            FromAccountId: savings.Id, FromDate: new DateOnly(2026, 9, 25), ToDate: new DateOnly(2026, 10, 2)));
        var journal = await cbs.GetJournalEntriesForTransactionAsync(loan.Id, sim.TransactionsOf(loan.Id)[0].Id);

        Assert.True(runs.IsSuccess, runs.IsFailure ? runs.Error : null);
        var failed = Assert.Single(runs.Value);
        Assert.False(failed.Succeeded);
        Assert.Equal(loan.Id, failed.ToAccountId);
        Assert.Contains("Insufficient", failed.ErrorLog);
        Assert.True(journal.IsSuccess);
        Assert.Equal(2, journal.Value.Count);
        Assert.Equal(journal.Value.Where(j => j.EntryType == "DEBIT").Sum(j => j.Amount), journal.Value.Where(j => j.EntryType == "CREDIT").Sum(j => j.Amount));
    }

    [Fact]
    public async Task An_unreadable_loan_is_a_failure_never_an_empty_loan()
    {
        var (_, cbs, _, _) = ActiveLoan();

        var read = await cbs.GetLoanWithTransactionsAsync(424242);

        Assert.True(read.IsFailure);
    }
}
