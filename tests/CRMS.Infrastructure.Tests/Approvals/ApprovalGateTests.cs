using CRMS.Application.Approvals;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using static CRMS.Infrastructure.Tests.Approvals.ApprovalHarness;
using Outcome = CRMS.Domain.Aggregates.Approvals.ApprovalDecisionOutcome;
using Stage = CRMS.Domain.Aggregates.Approvals.ApprovalStage;

namespace CRMS.Infrastructure.Tests.Approvals;

/// <summary>
/// The approval gate the posting orchestrator (CRMS-LR-013) calls before it moves money (CRMS-LR-012
/// §13, STG-6, DOD-08): it reads the request afresh and checks every required decision on the exact
/// version, the signers, the amount, the loan, the action and the loan's reconciliation, and lets an
/// approval be used by one posting only. The engine itself never posts.
/// </summary>
public class ApprovalGateTests
{
    private static async Task<ApprovalHarness> Started()
    {
        var h = new ApprovalHarness();
        await h.SeedAsync();
        return h;
    }

    [Fact]
    public async Task MC_008_posting_before_approvals_is_blocked()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker);
        await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);

        var gate = await h.VerifyAsync(id, 1, 250_000m);

        Assert.Equal(ApprovalGateOutcome.NotApproved, gate.Outcome);
        Assert.Contains(gate.Problems, p => p.Contains("FC checker decision is missing"));
    }

    [Fact]
    public async Task MC_009_and_STG_6_posting_after_approvals_is_eligible_and_names_what_it_rests_on()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.ApproveAllAsync(id);
        var r = await h.ReadAsync(id);

        var gate = await h.VerifyAsync(id, 1, 250_000m, action: ApprovalActionType.Refund);

        Assert.True(gate.IsEligible, string.Join("; ", gate.Problems));
        Assert.Equal((id, 1, 1, r.FinalDecisionId), (gate.RequestId!.Value, gate.Version!.Value, gate.MatrixVersion!.Value, gate.FinalDecisionId));
        // Any figure that differs from what was approved blocks it.
        Assert.Equal(ApprovalGateOutcome.Mismatch, (await h.VerifyAsync(id, 1, 250_000.01m)).Outcome);
        Assert.Equal(ApprovalGateOutcome.Mismatch, (await h.VerifyAsync(id, 1, 250_000m, h.RhshfFacility2Id)).Outcome);
        Assert.Equal(ApprovalGateOutcome.Mismatch, (await h.VerifyAsync(id, 2, 250_000m)).Outcome);
        Assert.Equal(ApprovalGateOutcome.NotFound, (await h.VerifyAsync(Guid.NewGuid(), 1, 250_000m)).Outcome);
    }

    [Fact]
    public async Task MC_022_reversal_without_approval_is_denied()
    {
        var h = await Started();
        var reversal = await h.SubmittedAsync(ApprovalActionType.Reversal);
        await h.DecideAsync(reversal, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        Assert.False((await h.VerifyAsync(reversal, 1, 250_000m, action: ApprovalActionType.Reversal)).IsEligible);

        // An approval for something else cannot be used for a reversal.
        var refund = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.ApproveAllAsync(refund);
        var borrowed = await h.VerifyAsync(refund, 1, 250_000m, action: ApprovalActionType.Reversal);
        Assert.Equal(ApprovalGateOutcome.Mismatch, borrowed.Outcome);
        Assert.Contains(borrowed.Problems, p => p.Contains("not Reversal"));
    }

    [Fact]
    public async Task MC_023_refund_without_approval_is_denied()
    {
        var h = await Started();
        var raised = await h.RaiseAsync(ApprovalActionType.Refund, 10_000m);
        Assert.Equal(ApprovalGateOutcome.NotApproved, (await h.VerifyAsync(raised.Data!.Id, 1, 10_000m, action: ApprovalActionType.Refund)).Outcome);

        var grain = await h.SubmittedAsync(ApprovalActionType.GrainOffset, 10_000m);
        await h.ApproveAllAsync(grain);
        Assert.Equal(ApprovalGateOutcome.Mismatch, (await h.VerifyAsync(grain, 1, 10_000m, action: ApprovalActionType.Refund)).Outcome);
    }

    [Fact]
    public async Task MC_024_reconciliation_mismatch_holds_the_posting()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.ApproveAllAsync(id);
        Guid exceptionId;
        await using (var db = h.Ctx())
        {
            var e = ServicingReconciliationException.Open(h.RhshfFacilityId, h.RhshfFacilityReference, ServicingExceptionType.DrawnPrincipalMismatch,
                ServicingExceptionSeverity.High, "5000000.00", "4900000.00", "Drawn principal differs", null, DateTime.UtcNow);
            db.ServicingReconciliationExceptions.Add(e);
            await db.SaveChangesAsync();
            exceptionId = e.Id;
        }

        var gate = await h.VerifyAsync(id, 1, 250_000m);

        Assert.Equal(ApprovalGateOutcome.ReconciliationHold, gate.Outcome);
        Assert.Contains(gate.Problems, p => p.Contains("DrawnPrincipalMismatch"));

        // Resolving that very difference, where no money moves, is not held by it.
        var resolution = await h.RaiseAsync(ApprovalActionType.NoMoneyExceptionResolution, 0m, subject: exceptionId.ToString());
        Assert.True(resolution.IsSuccess, resolution.Error);
        await h.AddEvidenceAsync(resolution.Data!.Id);
        await h.SubmitAsync(resolution.Data.Id);
        await h.ApproveAllAsync(resolution.Data.Id);
        Assert.True((await h.VerifyAsync(resolution.Data.Id, 1, 0m)).IsEligible);
    }

    [Fact]
    public async Task MC_030_an_approval_is_used_by_one_posting_only()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.ApproveAllAsync(id);

        await using (var db = h.Ctx())
            Assert.True((await h.Gate(db).ClaimExecutionAsync(id, 1, "POST-1")).IsSuccess);
        await using (var db = h.Ctx())
            Assert.True((await h.Gate(db).ClaimExecutionAsync(id, 1, "POST-1")).IsSuccess);
        await using (var db = h.Ctx())
            Assert.False((await h.Gate(db).ClaimExecutionAsync(id, 1, "POST-2")).IsSuccess);

        Assert.Equal(ApprovalGateOutcome.AlreadyExecuted, (await h.VerifyAsync(id, 1, 250_000m)).Outcome);
        // Once used, the request cannot be changed into something else.
        Assert.False((await h.AmendAsync(id, 1_000m)).IsSuccess);
    }

    [Fact]
    public async Task MC_030_two_postings_claiming_at_once_land_once()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.ApproveAllAsync(id);

        await using var dbA = h.Ctx();
        await using var dbB = h.Ctx();
        var a = (await h.Repo(dbA).GetRequestAsync(id))!;
        var b = (await h.Repo(dbB).GetRequestAsync(id))!;
        Assert.True(a.ClaimExecution("POST-A", "Posting", h.Clock.Now).IsSuccess);
        Assert.True(b.ClaimExecution("POST-B", "Posting", h.Clock.Now).IsSuccess);

        var saved = new[] { await h.Repo(dbA).TrySaveAsync(), await h.Repo(dbB).TrySaveAsync() };

        Assert.Equal([true, false], saved);
        Assert.Equal("POST-A", (await h.ReadAsync(id)).ExecutionClaimKey);
    }
}
