using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Tests.Posting;

namespace CRMS.Infrastructure.Tests.Corrections;

/// <summary>
/// The correction workflow's hold on the posting orchestrator (CRMS-LR-014 §5): what two people stopped, or a requester withdrew,
/// is never sent, whichever lands first and whatever the switch says.
/// </summary>
public class CorrectionHoldTests
{
    /// <summary>An approved reversal held before it was carried out (the switch was off when the worker reached it).</summary>
    private static async Task<(CorrectionHarness H, FinancialPostingInstruction Original, FinancialCorrectionRequest C)> HeldReversalAsync(string source)
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(80_000m, source);
        var asked = await h.ReverseAsync(original, 80_000m);
        Assert.True(asked.IsSuccess, asked.Error);
        await h.ApproveAsync(asked.Data!.Id);
        h.Switches.On.Remove(FinancialSwitchNames.FinancialReversalEnabled);
        Assert.Equal(CorrectionStatus.OnHold, await h.StepAsync(asked.Data.Id));
        h.Switches.On[FinancialSwitchNames.FinancialReversalEnabled] = null;
        return (h, original, await h.ReadAsync(asked.Data.Id));
    }

    /// <summary>What the worker does between raising the correction's posting and recording it on the correction.</summary>
    private static async Task<FinancialPostingInstruction> RaiseAsWorkerAsync(CorrectionHarness h, FinancialCorrectionRequest c, FinancialPostingInstruction original)
    {
        var approval = await h.Approvals.ReadAsync(c.ApprovalRequestId!.Value);
        await using var db = h.Ctx();
        var draft = new PostingInstructionDraft(FinancialTransactionType.RepaymentReversal, PostingSourceSystem.Crms, c.Reference, h.FacilityId,
            h.FacilityReference, PostingHarness.Programme.ToUpperInvariant(), null, c.RequestedAmount, "NGN", h.Sim.Today, approval.Id, approval.Version,
            ReversesInstructionId: original.Id, ReversesCbsTransactionId: c.TargetCbsTransactionId);
        var raised = await h.Orchestrator(db).SubmitAsync(draft, CorrectionHarness.Requester, "Correction workflow");
        Assert.True(raised.IsSuccess, raised.Error);
        Assert.Equal(PostingStatus.Queued, raised.Value.Status);
        return raised.Value;
    }

    [Fact]
    public async Task REV_WF_a_withdrawal_landing_while_the_worker_raises_the_posting_leaves_nothing_the_posting_worker_sends()
    {
        var (h, original, c) = await HeldReversalAsync("BANK-W1");

        // 1. The worker loaded the held correction and is raising its posting. 2. The requester withdraws it meanwhile.
        await using (var db = h.Ctx())
        {
            var withdrawn = await h.Service(db).WithdrawAsync(c.Id, CorrectionHarness.Requester, CorrectionHarness.RequesterName, "Raised in error");
            Assert.True(withdrawn.IsSuccess, withdrawn.Error);
        }
        // 3. The worker's posting lands after the withdrawal.
        var orphan = await RaiseAsWorkerAsync(h, c, original);

        // 4. The posting worker reaches it first: it is stopped, never sent.
        await using (var db = h.Ctx())
            await h.Orchestrator(db).ProcessAsync();
        var after = await h.PostingAsync(orphan.Id);
        Assert.Equal(PostingStatus.Failed, after.Status);
        Assert.Equal(0, after.AttemptCount);
        Assert.Contains("withdrawn", after.StatusReason);
        Assert.Equal(0, h.Sim.FindTransaction(long.Parse(original.ExternalTransactionReference!))!.UndoCount);
        Assert.Equal(PostingStatus.Confirmed, (await h.PostingAsync(original.Id)).Status);
        // The correction worker reaching it later changes nothing either.
        Assert.Equal(CorrectionStatus.Withdrawn, await h.StepAsync(c.Id));
        Assert.Equal(0, h.Sim.FindTransaction(long.Parse(original.ExternalTransactionReference!))!.UndoCount);
    }

    [Fact]
    public async Task REV_WF_once_its_posting_is_raised_a_correction_can_no_longer_be_withdrawn_and_the_posting_waits_for_it()
    {
        var (h, original, c) = await HeldReversalAsync("BANK-W2");
        var raised = await RaiseAsWorkerAsync(h, c, original);

        // The posting worker does not send a correction's posting before the correction takes it up.
        await using (var db = h.Ctx())
            await h.Orchestrator(db).ProcessAsync();
        Assert.Equal(PostingStatus.Queued, (await h.PostingAsync(raised.Id)).Status);

        await using (var db = h.Ctx())
        {
            var withdrawn = await h.Service(db).WithdrawAsync(c.Id, CorrectionHarness.Requester, CorrectionHarness.RequesterName, "Too late");
            Assert.False(withdrawn.IsSuccess);
            Assert.Contains("can no longer be withdrawn", withdrawn.Error);
        }

        // The correction worker takes it up and carries it out, once.
        await h.StepAsync(c.Id);
        await h.StepAsync(c.Id);
        Assert.Equal(CorrectionStatus.Completed, (await h.ReadAsync(c.Id)).Status);
        Assert.Equal(1, h.Sim.FindTransaction(long.Parse(original.ExternalTransactionReference!))!.UndoCount);
    }

    [Fact]
    public async Task CANC_WF_turning_FinancialReversalEnabled_off_never_releases_a_posting_two_people_are_cancelling()
    {
        var h = await CorrectionHarness.StartAsync();
        var reserved = await h.M.ReserveAsync(ReservationChannel.Cash, "CASH-OFF", 70_000m);
        var queued = await h.M.PostAsync(reserved.Reservation!, sendNow: false);
        Assert.True(queued.IsSuccess, queued.Error);
        var asked = await h.CancelAsync(queued.Value.Id);
        Assert.True(asked.IsSuccess, asked.Error);

        h.Switches.On.Remove(FinancialSwitchNames.FinancialReversalEnabled);

        await using (var db = h.Ctx())
        {
            var held = await h.Orchestrator(db).SendAsync(queued.Value.Id);
            Assert.False(held.IsSuccess);
            Assert.Contains("cancellation", held.Error);
        }
        await using (var db = h.Ctx())
            await h.Orchestrator(db).ProcessAsync();
        Assert.Equal(PostingStatus.Queued, (await h.PostingAsync(queued.Value.Id)).Status);
        Assert.Empty(h.P.CbsRepayments());
    }
}
