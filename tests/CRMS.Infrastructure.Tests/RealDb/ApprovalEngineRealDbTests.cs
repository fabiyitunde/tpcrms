using CRMS.Domain.Aggregates.Approvals;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;
using static CRMS.Infrastructure.Tests.Approvals.ApprovalHarness;
using Outcome = CRMS.Domain.Aggregates.Approvals.ApprovalDecisionOutcome;
using Stage = CRMS.Domain.Aggregates.Approvals.ApprovalStage;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// The approval engine against real MySQL (CRMS-LR-012 MC-018, MC-029, MC-030, DOD-11): concurrency
/// tokens, unique keys and row locks behave as in production only on the real engine. Skipped unless
/// CRMS_REALDB_TESTS=1 with Docker running; the same guards are checked by hand on TEST
/// (docs/loan-repayment/test-environment-checks.md).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class ApprovalEngineRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public ApprovalEngineRealDbTests(MySqlRealDbFixture db) => _db = db;

    private async Task<ApprovalHarness> Started()
    {
        var h = new ApprovalHarness(() => _db.CreateContext());
        await h.SeedAsync();
        return h;
    }

    [SkippableFact]
    public async Task MC_018_two_checkers_deciding_the_same_stage_at_once_make_one_transition()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        var results = await Task.WhenAll(
            h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker, version: 1),
            h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Reject, IcChecker2, version: 1, comment: "No"));

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.ApprovalDecisions.CountAsync(d => d.ApprovalRequestId == id && d.Stage == Stage.InternalControlChecker));
    }

    [SkippableFact]
    public async Task MC_029_restart_keeps_approval_state()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.GrainOffset);
        await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);

        var restarted = new ApprovalHarness(() => _db.CreateContext());
        var r = await restarted.ReadAsync(id);
        Assert.Equal((ApprovalRequestStatus.Pending, Stage.FinancialControlChecker), (r.Status, r.CurrentStage!.Value));
        Assert.True((await restarted.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Approve, FcChecker)).IsSuccess);
        Assert.Equal(ApprovalRequestStatus.Approved, (await restarted.ReadAsync(id)).Status);
    }

    [SkippableFact]
    public async Task MC_030_no_duplicate_request_approval_or_execution()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await Started();

        // The same originating key raised twice at once: one row.
        var key = "RACE-" + Guid.NewGuid();
        var raised = await Task.WhenAll(
            h.RaiseAsync(ApprovalActionType.Refund, 9_000m, key: key),
            h.RaiseAsync(ApprovalActionType.Refund, 9_000m, key: key));
        Assert.All(raised, r => Assert.True(r.IsSuccess, r.Error));
        Assert.Equal(raised[0].Data!.Id, raised[1].Data!.Id);

        // Two postings claiming one approval at once: it is used once.
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.ApproveAllAsync(id);
        async Task<bool> Claim(string k)
        {
            await using var db = _db.CreateContext();
            return (await h.Gate(db).ClaimExecutionAsync(id, 1, k)).IsSuccess;
        }
        var claims = await Task.WhenAll(Claim("POST-A"), Claim("POST-B"));

        Assert.Equal(1, claims.Count(c => c));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.ApprovalRequests.CountAsync(r => r.IdempotencyKey == key));
        Assert.Equal(4, await check.ApprovalDecisions.CountAsync(d => d.ApprovalRequestId == id));
    }
}
