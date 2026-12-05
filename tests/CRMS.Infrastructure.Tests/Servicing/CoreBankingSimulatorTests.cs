using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// The core banking simulator behaves like the sandbox in the ways the repayment module must defend
/// against (CRMS-LR-020 test infrastructure, deliverable D "contract-compatible CBS/GL simulators"):
/// externalId uniqueness with a generic error, an ignored Idempotency-Key, timeouts after commit,
/// overpayment, unguarded undo, late GL, and all-or-nothing standing instructions. The booking tests
/// drive the CRMS's real FineractDirectService against it.
/// </summary>
public class CoreBankingSimulatorTests
{
    private static readonly DateOnly Disbursed = new(2026, 10, 1);

    private sealed class Book
    {
        public CoreBankingSimulator Sim { get; } = new();
        public HttpClient Http { get; }
        public SimClient Client { get; }
        public SimSavingsAccount Savings { get; }

        public Book()
        {
            Sim.UtcNow = () => new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
            Sim.AddLoanProduct(7, "RH-SHF Inputs", 12m, defaultNumberOfRepayments: 6);
            Client = Sim.AddClient("Kano Farmers Coop", externalId: "22211111111");
            Savings = Sim.AddSavingsAccount(Client.Id, "0123456789", balance: 0m);
            Http = Sim.CreateHttpClient();
        }

        public SimLoan ActiveLoan(decimal principal = 600_000m, string externalId = "RHSHF-2026-0001-C1")
        {
            var loan = Sim.CreateLoan(Client.Id, 7, principal, 6, 1, 12m, Disbursed, Disbursed, externalId, Savings.Id, true).Value!;
            Sim.Approve(loan.Id, Disbursed, null);
            Sim.Disburse(loan.Id, Disbursed, null, toSavings: false);
            return loan;
        }

        public Task<HttpResponseMessage> RepayAsync(long loanId, decimal amount, string? externalId, string? idempotencyKey = null, string date = "04 December 2026")
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"loans/{loanId}/transactions?command=repayment")
            {
                Content = JsonContent.Create(new Dictionary<string, object?>
                {
                    ["dateFormat"] = "dd MMMM yyyy",
                    ["locale"] = "en",
                    ["transactionDate"] = date,
                    ["transactionAmount"] = amount,
                    ["externalId"] = externalId,
                }),
            };
            if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
            return Http.SendAsync(request);
        }

        public async Task<JsonElement> LoanAsync(long loanId) =>
            await Http.GetFromJsonAsync<JsonElement>($"loans/{loanId}?associations=transactions,repaymentSchedule");
    }

    private static FineractLoanBookingRequest Booking(string externalId = "RHSHF-2026-0042-C1") => new(
        ClientId: 0, ProductId: 7, Principal: 600_000m, TenorMonths: 6, InterestRatePerAnnum: 12m,
        ValueDate: new DateTime(2026, 12, 1), RepaymentAccountNumber: "0123456789", DisburseToSavings: false,
        ExternalId: externalId);

    [Fact]
    public async Task Real_client_books_a_loan_with_a_standing_instruction_and_reads_it_back()
    {
        var book = new Book();
        var service = book.Sim.CreateFineractDirectService();

        var result = await service.BookApprovedLoanAsync(Booking() with { ClientId = book.Client.Id });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : null);
        Assert.True(result.Value.Disbursed);
        var loan = book.Sim.FindLoan(result.Value.LoanId)!;
        Assert.Equal(SimLoanStatus.Active, loan.Status);
        Assert.Equal(book.Savings.Id, loan.LinkAccountId);
        Assert.NotNull(loan.StandingInstructionId);

        var detail = await service.GetLoanDetailAsync(loan.Id);
        Assert.True(detail.IsSuccess);
        Assert.Equal(600_000m, detail.Value.Summary.PrincipalOutstanding);
        Assert.Equal(6, detail.Value.RepaymentSchedule.Count);
        Assert.Equal(600_000m, detail.Value.RepaymentSchedule.Sum(p => p.PrincipalDue));
    }

    [Fact]
    public async Task Rebooking_the_same_reference_resumes_and_never_creates_a_second_loan()
    {
        var book = new Book();
        var service = book.Sim.CreateFineractDirectService();
        var first = await service.BookApprovedLoanAsync(Booking() with { ClientId = book.Client.Id });
        var second = await service.BookApprovedLoanAsync(Booking() with { ClientId = book.Client.Id });

        Assert.Equal(first.Value.LoanId, second.Value.LoanId);
        Assert.True(second.Value.Resumed);
        Assert.Single(book.Sim.LoansOfClient(book.Client.Id));
    }

    [Fact]
    public async Task Disbursement_that_times_out_after_commit_is_recognised_by_reading_the_loan_back()
    {
        var book = new Book();
        book.Sim.TimeoutAfterCommit("disburse");
        var result = await book.Sim.CreateFineractDirectService().BookApprovedLoanAsync(Booking() with { ClientId = book.Client.Id });

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.Disbursed);
        Assert.Single(book.Sim.TransactionsOf(result.Value.LoanId), t => t.Type == SimTransactionType.Disbursement);
    }

    [Fact]
    public async Task Duplicate_transaction_externalId_is_refused_with_the_generic_integrity_error()
    {
        var book = new Book();
        var loan = book.ActiveLoan();

        var first = await book.RepayAsync(loan.Id, 50_000m, "RCPT-1");
        var again = await book.RepayAsync(loan.Id, 50_000m, "RCPT-1");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        var body = await again.Content.ReadAsStringAsync();
        Assert.Contains("error.msg.unknown.data.integrity.issue", body);
        Assert.DoesNotContain("externalId", body, StringComparison.OrdinalIgnoreCase);
        Assert.Single(book.Sim.TransactionsOf(loan.Id), t => t.Type == SimTransactionType.Repayment);
    }

    [Fact]
    public async Task Idempotency_key_is_ignored_so_a_resend_without_externalId_posts_twice()
    {
        var book = new Book();
        var loan = book.ActiveLoan();

        await book.RepayAsync(loan.Id, 50_000m, externalId: null, idempotencyKey: "same-key");
        await book.RepayAsync(loan.Id, 50_000m, externalId: null, idempotencyKey: "same-key");

        Assert.Equal(2, book.Sim.TransactionsOf(loan.Id).Count(t => t.Type == SimTransactionType.Repayment));
        Assert.All(book.Sim.Calls.Where(c => c.Path.Contains("repayment")), c => Assert.Equal("same-key", c.IdempotencyKey));
    }

    [Fact]
    public async Task Repayment_that_times_out_after_commit_is_only_found_on_the_loans_transactions()
    {
        var book = new Book();
        var loan = book.ActiveLoan();
        book.Sim.TimeoutAfterCommit("repayment");

        await Assert.ThrowsAsync<TaskCanceledException>(() => book.RepayAsync(loan.Id, 50_000m, "RCPT-T"));

        var json = await book.LoanAsync(loan.Id);
        var match = json.GetProperty("transactions").EnumerateArray()
            .Where(t => t.GetProperty("externalId").ValueKind == JsonValueKind.String && t.GetProperty("externalId").GetString() == "RCPT-T")
            .ToList();
        Assert.Single(match);
        Assert.Equal(50_000m, match[0].GetProperty("amount").GetDecimal());
        // There is no lookup by transaction externalId.
        var lookup = await book.Http.GetAsync("loans/transactions?externalId=RCPT-T");
        Assert.False(lookup.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Overpayment_is_accepted_and_the_loan_becomes_overpaid()
    {
        var book = new Book();
        var loan = book.ActiveLoan(principal: 100_000m);
        var owed = loan.TotalOutstanding;

        var response = await book.RepayAsync(loan.Id, owed + 5_000m, "RCPT-OVER");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await book.LoanAsync(loan.Id);
        Assert.Equal(700, json.GetProperty("status").GetProperty("id").GetInt32());
        Assert.Equal(5_000m, book.Sim.TransactionsOf(loan.Id).Single(t => t.ExternalId == "RCPT-OVER").OverpaymentPortion);
        Assert.Contains(book.Sim.JournalEntries(loan.Id), j => j.GlAccount == SimGlAccount.OverpaymentLiability && j.Amount == 5_000m);
    }

    [Fact]
    public async Task Undo_reverses_twice_without_complaint_and_ignores_the_loan_in_the_path()
    {
        var book = new Book();
        var loan = book.ActiveLoan();
        var other = book.ActiveLoan(externalId: "RHSHF-2026-0002-C1");
        await book.RepayAsync(loan.Id, 50_000m, "RCPT-U");
        var tx = book.Sim.TransactionsOf(loan.Id).Single(t => t.ExternalId == "RCPT-U");

        var first = await book.Http.PostAsJsonAsync($"loans/{other.Id}/transactions/{tx.Id}?command=undo", new { transactionAmount = 0 });
        var second = await book.Http.PostAsJsonAsync($"loans/{loan.Id}/transactions/{tx.Id}?command=undo", new { transactionAmount = 0 });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(tx.Reversed);
        Assert.Equal(2, tx.UndoCount);
        Assert.Equal(loan.Principal, book.Sim.FindLoan(loan.Id)!.PrincipalOutstanding);
        // One reversal set per undo: the cash side (fund source) is credited back twice.
        Assert.Equal(2, book.Sim.JournalEntries(transactionId: $"L{tx.Id}").Count(j => j.IsReversal && j.GlAccount == SimGlAccount.FundSource));
    }

    [Fact]
    public async Task Journal_entries_balance_and_can_arrive_late()
    {
        var book = new Book();
        var loan = book.ActiveLoan();
        var now = new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        book.Sim.JournalEntryDelay = TimeSpan.FromMinutes(10);
        await book.RepayAsync(loan.Id, 60_000m, "RCPT-GL");
        var tx = book.Sim.TransactionsOf(loan.Id).Single(t => t.ExternalId == "RCPT-GL");

        var early = await book.Http.GetFromJsonAsync<JsonElement>($"journalentries?transactionId=L{tx.Id}");
        Assert.Equal(0, early.GetProperty("totalFilteredRecords").GetInt32());

        book.Sim.UtcNow = () => now.AddMinutes(11);
        var late = await book.Http.GetFromJsonAsync<JsonElement>($"journalentries?transactionId=L{tx.Id}");
        var entries = late.GetProperty("pageItems").EnumerateArray().ToList();
        Assert.NotEmpty(entries);
        var debits = entries.Where(e => e.GetProperty("entryType").GetProperty("value").GetString() == "DEBIT").Sum(e => e.GetProperty("amount").GetDecimal());
        var credits = entries.Where(e => e.GetProperty("entryType").GetProperty("value").GetString() == "CREDIT").Sum(e => e.GetProperty("amount").GetDecimal());
        Assert.Equal(debits, credits);
        Assert.Equal(60_000m, debits);
    }

    [Fact]
    public async Task Missing_GL_can_be_simulated()
    {
        var book = new Book();
        var loan = book.ActiveLoan();
        book.Sim.DropJournalEntries = true;
        await book.RepayAsync(loan.Id, 10_000m, "RCPT-NOGL");
        var tx = book.Sim.TransactionsOf(loan.Id).Single(t => t.ExternalId == "RCPT-NOGL");
        Assert.Empty(book.Sim.JournalEntries(transactionId: $"L{tx.Id}"));
    }

    [Fact]
    public async Task Standing_instruction_is_all_or_nothing_and_failures_show_only_in_the_run_history()
    {
        var book = new Book();
        var loan = book.ActiveLoan();
        var firstDue = loan.Schedule[0];
        var due = firstDue.Outstanding;

        book.Sim.CreditSavings(book.Savings.Id, due - 1m);
        var failed = book.Sim.RunStandingInstructions(firstDue.Due);
        Assert.False(Assert.Single(failed).Success);
        Assert.Equal(due - 1m, book.Savings.Balance);
        Assert.DoesNotContain(book.Sim.TransactionsOf(loan.Id), t => t.Type == SimTransactionType.Repayment);

        book.Sim.CreditSavings(book.Savings.Id, 1m);
        var ok = book.Sim.RunStandingInstructions(firstDue.Due);
        Assert.True(Assert.Single(ok).Success);
        Assert.Equal(0m, book.Savings.Balance);

        var history = await book.Http.GetFromJsonAsync<JsonElement>($"standinginstructionrunhistory?clientId={book.Client.Id}");
        var statuses = history.GetProperty("pageItems").EnumerateArray().Select(r => r.GetProperty("status").GetString()).ToList();
        Assert.Equal(["failed", "success"], statuses);
        Assert.Contains("Insufficient", history.GetProperty("pageItems")[0].GetProperty("errorLog").GetString());
    }

    [Fact]
    public async Task Future_dated_repayment_and_repayment_on_an_undisbursed_loan_are_refused()
    {
        var book = new Book();
        var loan = book.ActiveLoan();
        var future = await book.RepayAsync(loan.Id, 1_000m, "RCPT-F", date: "06 December 2026");
        Assert.Equal(HttpStatusCode.Forbidden, future.StatusCode);

        var pending = book.Sim.CreateLoan(book.Client.Id, 7, 1_000m, 1, 1, 12m, Disbursed, Disbursed, "X-2", null, false).Value!;
        var notActive = await book.RepayAsync(pending.Id, 1_000m, "RCPT-P");
        Assert.Equal(HttpStatusCode.Forbidden, notActive.StatusCode);
    }

    [Fact]
    public async Task Injected_rejection_commits_nothing()
    {
        var book = new Book();
        var loan = book.ActiveLoan();
        book.Sim.RejectNext("repayment", HttpStatusCode.InternalServerError, "Core banking is down.");
        var response = await book.RepayAsync(loan.Id, 1_000m, "RCPT-R");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain(book.Sim.TransactionsOf(loan.Id), t => t.ExternalId == "RCPT-R");
    }
}
