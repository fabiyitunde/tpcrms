using System.Net;
using System.Text;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;

namespace CRMS.Infrastructure.Tests.Posting;

/// <summary>
/// The core banking facts the posting orchestrator rests on (CRMS-LR-013 G2, IDEM-POST, ORCH-E), shown on the CRMS's
/// real client against the simulator, which keeps the fork's behaviour: externalId unique but not searchable, the
/// generic integrity error, Idempotency-Key ignored, OVERPAID accepted, GL journals that come late.
/// </summary>
public class CoreBankingPostingContractTests
{
    private static (CoreBankingSimulator Sim, FineractDirectService Cbs, SimLoan Loan) Loan(decimal principal = 1_000_000m)
    {
        var sim = new CoreBankingSimulator { UtcNow = () => new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc) };
        sim.AddLoanProduct(1, "Test", 12m, defaultNumberOfRepayments: 3);
        var client = sim.AddClient("Borrower");
        var loan = sim.CreateLoan(client.Id, 1, principal, 3, 1, 12m, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 1), "FAC-1", null, false).Value!;
        sim.Approve(loan.Id, new DateOnly(2026, 9, 1), null);
        sim.Disburse(loan.Id, new DateOnly(2026, 9, 1), null, false);
        return (sim, sim.CreateFineractDirectService(), loan);
    }

    private static FineractLoanTransactionRequest Repay(SimLoan loan, decimal amount, string key) =>
        new(loan.Id, "repayment", new DateOnly(2026, 12, 7), amount, key, SimPaymentType.Cash.Id, "test", key);

    [Fact]
    public async Task ORCH_E_a_repayment_is_sent_with_the_crms_externalId_and_payment_type_and_answered_committed()
    {
        var (sim, cbs, loan) = Loan();

        var r = await cbs.PostLoanTransactionAsync(Repay(loan, 10_000m, "CRMS-PI-1"));

        Assert.Equal(FineractWriteOutcome.Committed, r.Outcome);
        var tx = sim.FindTransaction(r.ResourceId!.Value)!;
        Assert.Equal("CRMS-PI-1", tx.ExternalId);
        Assert.Equal(SimPaymentType.Cash.Id, tx.PaymentType!.Id);
        Assert.Contains("\"externalId\":\"CRMS-PI-1\"", r.RequestBody);
        Assert.Equal(200, r.HttpStatus);
    }

    [Fact]
    public async Task IDEM_POST_a_second_post_with_the_same_externalId_gets_core_bankings_generic_error_and_is_unknown_not_rejected()
    {
        var (sim, cbs, loan) = Loan();
        await cbs.PostLoanTransactionAsync(Repay(loan, 10_000m, "CRMS-PI-1"));

        var again = await cbs.PostLoanTransactionAsync(Repay(loan, 10_000m, "CRMS-PI-1"));

        Assert.Equal(FineractWriteOutcome.Unknown, again.Outcome);
        Assert.Equal(403, again.HttpStatus);
        Assert.Contains("data-integrity", again.Error);
        Assert.Single(sim.TransactionsOf(loan.Id), t => t.Type == SimTransactionType.Repayment);
    }

    [Fact]
    public async Task IDEM_POST_core_banking_ignores_the_Idempotency_Key_header_so_the_crms_relies_on_externalId()
    {
        var (sim, cbs, loan) = Loan();
        using var http = sim.CreateHttpClient();
        for (var n = 0; n < 2; n++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"loans/{loan.Id}/transactions?command=repayment")
            {
                Content = new StringContent("{\"transactionDate\":\"07 December 2026\",\"dateFormat\":\"dd MMMM yyyy\",\"locale\":\"en\",\"transactionAmount\":5000}",
                    Encoding.UTF8, "application/json"),
            };
            message.Headers.Add("Idempotency-Key", "same-key");
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(message)).StatusCode);
        }
        // Posted twice under one Idempotency-Key.
        Assert.Equal(2, sim.TransactionsOf(loan.Id).Count(t => t.Type == SimTransactionType.Repayment));

        // The CRMS still sends it, so each attempt shows what went; its protection is the externalId.
        await cbs.PostLoanTransactionAsync(Repay(loan, 10_000m, "CRMS-PI-9"));
        Assert.Equal("CRMS-PI-9", sim.Calls[^1].IdempotencyKey);
    }

    [Fact]
    public async Task CBS_008_a_timeout_after_commit_is_answered_unknown_and_the_loan_read_back_shows_the_posting()
    {
        var (sim, cbs, loan) = Loan();
        sim.TimeoutAfterCommit("repayment");

        var r = await cbs.PostLoanTransactionAsync(Repay(loan, 10_000m, "CRMS-PI-1"));

        Assert.Equal(FineractWriteOutcome.Unknown, r.Outcome);
        Assert.Null(r.ResourceId);
        var read = await cbs.GetLoanWithTransactionsAsync(loan.Id);
        Assert.Single(read.Value.Transactions, t => t.ExternalId == "CRMS-PI-1");
    }

    [Fact]
    public async Task OVERPAID_core_banking_takes_more_than_is_owed_and_marks_the_loan_overpaid()
    {
        var (sim, cbs, loan) = Loan(100_000m);

        var r = await cbs.PostLoanTransactionAsync(Repay(loan, loan.TotalOutstanding + 5_000m, "CRMS-PI-1"));

        Assert.Equal(FineractWriteOutcome.Committed, r.Outcome);
        var read = await cbs.GetLoanWithTransactionsAsync(loan.Id);
        Assert.Equal(700, read.Value.Loan.StatusCode);
        Assert.Equal(5_000m, read.Value.TotalOverpaid);
    }

    [Fact]
    public async Task GL_delay_the_journal_is_not_there_until_core_bankings_accounting_catches_up()
    {
        var (sim, cbs, loan) = Loan();
        var now = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);
        sim.UtcNow = () => now;
        sim.JournalEntryDelay = TimeSpan.FromMinutes(5);
        var r = await cbs.PostLoanTransactionAsync(Repay(loan, 10_000m, "CRMS-PI-1"));

        Assert.Empty((await cbs.GetJournalEntriesForTransactionAsync(loan.Id, r.ResourceId!.Value)).Value);
        now = now.AddMinutes(6);
        Assert.NotEmpty((await cbs.GetJournalEntriesForTransactionAsync(loan.Id, r.ResourceId!.Value)).Value);
    }

    [Theory]
    [InlineData(200, "{\"resourceId\":71}", FineractWriteOutcome.Committed)]
    [InlineData(200, "{\"commandId\":12}", FineractWriteOutcome.AwaitingCoreBankingApproval)]
    [InlineData(200, "{}", FineractWriteOutcome.Unknown)]
    [InlineData(400, "{\"defaultUserMessage\":\"The parameter `transactionDate` is mandatory.\"}", FineractWriteOutcome.Rejected)]
    [InlineData(404, "{\"defaultUserMessage\":\"Loan with identifier 9 does not exist\"}", FineractWriteOutcome.Rejected)]
    [InlineData(403, "{\"userMessageGlobalisationCode\":\"error.msg.unknown.data.integrity.issue\"}", FineractWriteOutcome.Unknown)]
    // Core banking's refusal of a transaction externalId it already holds: a 400 that is not a definite refusal.
    [InlineData(400, "{\"userMessageGlobalisationCode\":\"validation.msg.validation.errors.exist\",\"errors\":[{\"userMessageGlobalisationCode\":\"validation.msg.loan.transaction.externalId.value.must.be.unique\",\"defaultUserMessage\":\"Failed data validation due to: value.must.be.unique.\",\"parameterName\":\"externalId\"}]}", FineractWriteOutcome.Unknown)]
    [InlineData(500, "{\"defaultUserMessage\":\"Internal error\"}", FineractWriteOutcome.Unknown)]
    [InlineData(504, "", FineractWriteOutcome.Unknown)]
    public void ORCH_F_core_bankings_answers_are_sorted_by_whether_the_posting_may_have_landed(int status, string body, FineractWriteOutcome expected)
    {
        Assert.Equal(expected, FineractPostingMapper.Classify((HttpStatusCode)status, body).Outcome);
    }
}
