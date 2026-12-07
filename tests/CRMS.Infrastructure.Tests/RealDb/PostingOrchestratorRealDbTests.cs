using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// The posting orchestrator's duplicate guards against real MySQL (CRMS-LR-013 CBS-006, CBS-007, CBS-021, IDEM-POST,
/// DOD-04, DOD-11): the unique indexes on the instruction's key, source and approval, and the concurrency tokens on the
/// instruction and the loan's posting lock, behave as in production only on the real engine. Skipped unless
/// CRMS_REALDB_TESTS=1 with Docker running; the same guards are checked by hand on TEST
/// (docs/loan-repayment/test-environment-checks.md, check K).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class PostingOrchestratorRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public PostingOrchestratorRealDbTests(MySqlRealDbFixture db) => _db = db;

    [SkippableFact]
    public async Task CBS_006_and_DOD_04_two_hosts_raising_the_same_source_at_once_make_one_instruction()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await PostingHarness.StartAsync(make: () => _db.CreateContext());
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 100_000m, "BANK-RDB-1");
        var draft = h.Draft(FinancialTransactionType.CashRepayment, 100_000m, approval, "BANK-RDB-1");

        var results = await Task.WhenAll(h.SubmitAsync(draft), h.SubmitAsync(draft));

        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error));
        Assert.Equal(results[0].Value.Id, results[1].Value.Id);
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.FinancialPostingInstructions.CountAsync(i => i.SourceTransactionId == "BANK-RDB-1"));
    }

    [SkippableFact]
    public async Task CBS_007_and_DOD_11_two_workers_sending_one_instruction_at_once_post_it_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await PostingHarness.StartAsync(make: () => _db.CreateContext());
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 100_000m, "BANK-RDB-2");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, 100_000m, approval, "BANK-RDB-2"));

        var sends = await Task.WhenAll(h.SendAsync(submitted.Value.Id), h.SendAsync(submitted.Value.Id));

        Assert.Single(h.CbsRepayments());
        Assert.Single(h.PostingCalls());
        Assert.Contains(sends, s => s.IsSuccess);
        Assert.Equal(PostingStatus.Confirmed, (await h.ReadAsync(submitted.Value.Id)).Status);
    }

    [SkippableFact]
    public async Task CBS_007_two_instructions_on_one_loan_are_never_in_flight_together()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await PostingHarness.StartAsync(make: () => _db.CreateContext());
        var a = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 100_000m, "BANK-RDB-3");
        var b = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 100_000m, "BANK-RDB-4");
        var first = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, 100_000m, a, "BANK-RDB-3"));
        var second = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, 100_000m, b, "BANK-RDB-4"));
        var lost = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };

        await Task.WhenAll(h.SendAsync(first.Value.Id, lost), h.SendAsync(second.Value.Id, lost));

        await using var check = _db.CreateContext();
        var inFlight = await check.FinancialPostingInstructions
            .Where(i => i.FacilityId == h.FacilityId && (i.Status == PostingStatus.Sending || i.Status == PostingStatus.Sent || i.Status == PostingStatus.Unknown))
            .CountAsync();
        Assert.Equal(1, inFlight);
        Assert.Equal(1, lost.Posts);
    }

    [SkippableFact]
    public async Task CBS_021_a_restarted_worker_recovers_by_reading_back_and_a_second_host_does_not_resend()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await PostingHarness.StartAsync(make: () => _db.CreateContext());
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 100_000m, "BANK-RDB-5");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, 100_000m, approval, "BANK-RDB-5"));
        await using (var db = _db.CreateContext())
        {
            var i = await new FinancialPostingRepository(db).GetAsync(submitted.Value.Id);
            i!.BeginSend(h.Clock.Now);
            await db.SaveChangesAsync();
            h.Sim.Repay(h.Loan.Id, h.Sim.Today, 100_000m, i.IdempotencyKey, i.IdempotencyKey, Infrastructure.ExternalServices.FineractDirect.Simulator.SimPaymentType.Cash);
        }
        h.Clock.Now = h.Clock.Now.AddMinutes(h.Settings.StaleSendingMinutes + 1);

        await Task.WhenAll(h.WorkAsync(), h.WorkAsync());

        Assert.Equal(PostingStatus.Confirmed, (await h.ReadAsync(submitted.Value.Id)).Status);
        Assert.Single(h.CbsRepayments());
        Assert.Empty(h.PostingCalls());
    }
}
