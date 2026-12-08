using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;

namespace CRMS.Infrastructure.Tests.Corrections;

/// <summary>Cancellations and the classification of corrections (CRMS-LR-014 §3, §5; RC-001, RC-002, RC-007; REV-001, REV-002).</summary>
public class CancellationTests
{
    [Fact]
    public async Task REV_001_and_RC_001_and_CANC_WF_and_DOD_02_an_unposted_posting_is_cancelled_through_its_own_approval_and_its_reservation_let_go()
    {
        var h = await CorrectionHarness.StartAsync();
        var reserved = await h.M.ReserveAsync(ReservationChannel.Cash, "CASH-C1", 80_000m);
        var queued = await h.M.PostAsync(reserved.Reservation!, sendNow: false);
        Assert.True(queued.IsSuccess, queued.Error);
        Assert.Equal(PostingStatus.Queued, queued.Value.Status);

        // Stage A, B: asked, checked as genuinely unposted, and an FC maker and checker approval raised.
        var asked = await h.CancelAsync(queued.Value.Id);
        Assert.True(asked.IsSuccess, asked.Error);
        Assert.Equal(nameof(CorrectionClassification.UnpostedCancellation), asked.Data!.Classification);
        var approval = await h.Approvals.ReadAsync(asked.Data.ApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.CorrectionCancellation, approval.ActionType);
        Assert.Equal([ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker], approval.RequiredStages);

        // While two people decide, the posting is held and not sent.
        await using (var db = h.Ctx())
        {
            var held = await h.Orchestrator(db).SendAsync(queued.Value.Id);
            Assert.False(held.IsSuccess);
            Assert.Contains("cancellation", held.Error);
        }
        Assert.Empty(h.P.CbsRepayments());

        // Stage C, D, E: approved, the posting stopped through its own lifecycle, the reservation released, the original kept.
        await h.ApproveAsync(asked.Data.Id);
        Assert.Equal(CorrectionStatus.Completed, await h.StepAsync(asked.Data.Id));
        var stopped = await h.PostingAsync(queued.Value.Id);
        Assert.Equal(PostingStatus.Failed, stopped.Status);
        Assert.Contains(asked.Data.Reference, stopped.StatusReason);
        Assert.Equal(80_000m, stopped.Amount);
        Assert.Equal(RepaymentReservationStatus.Released, (await h.M.ReservationAsync(reserved.Reservation!.Id)).Status);
        var c = await h.ReadAsync(asked.Data.Id);
        Assert.Contains(c.AuditTrail, a => a.Note?.Contains("Released: reservation") == true);
        Assert.Empty(h.P.CbsRepayments());
    }

    [Fact]
    public async Task REV_001_an_approval_no_posting_has_used_yet_is_voided_by_an_approved_cancellation()
    {
        var h = await CorrectionHarness.StartAsync();
        var target = await h.Approvals.SubmittedAsync(ApprovalActionType.ManualCollectionMatch, 45_000m, h.FacilityId);

        var asked = await h.CancelAsync(null, target);
        Assert.True(asked.IsSuccess, asked.Error);
        await h.ApproveAsync(asked.Data!.Id);
        await h.StepAsync(asked.Data.Id);

        Assert.Equal(ApprovalRequestStatus.Cancelled, (await h.Approvals.ReadAsync(target)).Status);
        Assert.Equal(CorrectionStatus.Completed, (await h.ReadAsync(asked.Data.Id)).Status);
    }

    [Fact]
    public async Task REV_002_and_RC_002_a_posting_sent_with_an_unknown_outcome_is_never_cancelled_as_if_unposted()
    {
        var h = await CorrectionHarness.StartAsync();
        var approval = await h.P.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 50_000m, "BANK-UNK");
        var submitted = await h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.CashRepayment, 50_000m, approval, "BANK-UNK"));
        var lost = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };
        await h.P.SendAsync(submitted.Value.Id, lost);
        Assert.Equal(PostingStatus.Unknown, (await h.PostingAsync(submitted.Value.Id)).Status);

        var asked = await h.CancelAsync(submitted.Value.Id);

        Assert.False(asked.IsSuccess);
        Assert.Contains("outcome is unknown", asked.Error);
        await using var db = h.Ctx();
        var e = (await h.Queries(db).CancellationEligibilityAsync(submitted.Value.Id, null, CorrectionHarness.Requester)).Data!;
        Assert.Equal(CorrectionClassification.SubmittedUnconfirmed, e.Classification);
        Assert.False(e.Eligible);
        Assert.Equal(PostingStatus.Unknown, (await h.PostingAsync(submitted.Value.Id)).Status);
    }

    [Fact]
    public async Task REV_002_a_cancellation_whose_posting_went_out_first_waits_on_hold_and_never_stops_it()
    {
        var h = await CorrectionHarness.StartAsync();
        var approval = await h.P.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 40_000m, "BANK-RACE");
        var submitted = await h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.CashRepayment, 40_000m, approval, "BANK-RACE"));
        var asked = await h.CancelAsync(submitted.Value.Id);
        Assert.True(asked.IsSuccess, asked.Error);
        // The posting worker of another host, without the hold, sends it with its answer lost.
        var lost = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };
        await h.P.SendAsync(submitted.Value.Id, lost);

        await h.ApproveAsync(asked.Data!.Id);
        Assert.Equal(CorrectionStatus.OnHold, await h.StepAsync(asked.Data.Id));
        Assert.Contains("reached core banking", (await h.ReadAsync(asked.Data.Id)).StatusReason);
        Assert.Equal(PostingStatus.Unknown, (await h.PostingAsync(submitted.Value.Id)).Status);
    }

    [Fact]
    public async Task RC_003_a_confirmed_posting_is_not_cancelled_it_is_reversed()
    {
        var h = await CorrectionHarness.StartAsync();
        var posted = await h.CashRepaymentAsync(30_000m, "BANK-RC3");

        var asked = await h.CancelAsync(posted.Id);

        Assert.False(asked.IsSuccess);
        Assert.Contains("reversal", asked.Error);
    }

    [Fact]
    public async Task RC_007_a_metadata_correction_is_recorded_and_never_posted_or_shown_as_a_reversal()
    {
        var h = await CorrectionHarness.StartAsync();
        var posted = await h.CashRepaymentAsync(30_000m, "BANK-RC7");
        var callsBefore = h.P.PostingCalls().Count;

        Application.Common.ApplicationResult<CorrectionDto> r;
        await using (var db = h.Ctx())
            r = await h.Service(db).RecordAdministrativeAsync(new RecordAdministrativeCorrectionCommand(h.FacilityId, posted.Reference, "Narrative",
                posted.Narrative, "Teller receipt 0042 for FAC-1", "The narrative named the wrong receipt", CorrectionHarness.Requester,
                CorrectionHarness.RequesterName));

        Assert.True(r.IsSuccess, r.Error);
        Assert.Equal(nameof(CorrectionClassification.AdministrativeCorrection), r.Data!.Classification);
        Assert.Equal(nameof(CorrectionStatus.Completed), r.Data.Status);
        Assert.Null(r.Data.ApprovalRequestId);
        Assert.Null(r.Data.PostingInstructionId);
        Assert.Equal(0m, r.Data.RequestedAmount);
        Assert.Equal(callsBefore, h.P.PostingCalls().Count);
        await using var db2 = h.Ctx();
        Assert.Empty(await h.Queries(db2).CorrectedRepaymentsAsync(h.FacilityId));
    }

    [Fact]
    public async Task CANC_WF_a_cancellation_turned_down_changes_nothing_and_the_posting_goes_on()
    {
        var h = await CorrectionHarness.StartAsync();
        var approval = await h.P.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 35_000m, "BANK-CTD");
        var submitted = await h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.CashRepayment, 35_000m, approval, "BANK-CTD"));
        var asked = await h.CancelAsync(submitted.Value.Id);
        var cancellation = await h.Approvals.ReadAsync(asked.Data!.ApprovalRequestId!.Value);
        Assert.True((await h.Approvals.DecideAsync(cancellation.Id, ApprovalStage.FinancialControlMaker, ApprovalDecisionOutcome.Recommend,
            ApprovalHarness.FcMaker)).IsSuccess);
        Assert.True((await h.Approvals.DecideAsync(cancellation.Id, ApprovalStage.FinancialControlChecker, ApprovalDecisionOutcome.Reject,
            ApprovalHarness.FcChecker)).IsSuccess);

        Assert.Equal(CorrectionStatus.Rejected, await h.StepAsync(asked.Data.Id));
        await using (var db = h.Ctx())
            Assert.True((await h.Orchestrator(db).SendAsync(submitted.Value.Id)).IsSuccess);
        Assert.Equal(PostingStatus.Confirmed, (await h.PostingAsync(submitted.Value.Id)).Status);
    }

    [Fact]
    public async Task CANC_WF_the_requester_can_withdraw_before_approval_and_nobody_else_can()
    {
        var h = await CorrectionHarness.StartAsync();
        var approval = await h.P.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 25_000m, "BANK-WD");
        var submitted = await h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.CashRepayment, 25_000m, approval, "BANK-WD"));
        var asked = await h.CancelAsync(submitted.Value.Id);

        await using (var db = h.Ctx())
            Assert.False((await h.Service(db).WithdrawAsync(asked.Data!.Id, ApprovalHarness.FcChecker, "Funmi", "not mine")).IsSuccess);
        await using (var db = h.Ctx())
            Assert.True((await h.Service(db).WithdrawAsync(asked.Data!.Id, CorrectionHarness.Requester, CorrectionHarness.RequesterName, "Raised in error")).IsSuccess);

        var c = await h.ReadAsync(asked.Data!.Id);
        Assert.Equal(CorrectionStatus.Withdrawn, c.Status);
        Assert.Null(c.ActiveSlotKey);
        Assert.Equal(ApprovalRequestStatus.Cancelled, (await h.Approvals.ReadAsync(c.ApprovalRequestId!.Value)).Status);
    }

    [Fact]
    public async Task CANC_WF_evidence_and_a_reason_are_required()
    {
        var h = await CorrectionHarness.StartAsync();
        var approval = await h.P.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 25_000m, "BANK-EV");
        var submitted = await h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.CashRepayment, 25_000m, approval, "BANK-EV"));

        await using var db = h.Ctx();
        var noEvidence = await h.Service(db).RequestCancellationAsync(new RequestCancellationCommand(submitted.Value.Id, null, CorrectionReasonCode.OperatorError,
            "Wrong receipt", [], CorrectionHarness.Requester, CorrectionHarness.RequesterName));
        var noReason = await h.Service(db).RequestCancellationAsync(new RequestCancellationCommand(submitted.Value.Id, null, CorrectionReasonCode.OperatorError,
            " ", CorrectionHarness.Evidence(), CorrectionHarness.Requester, CorrectionHarness.RequesterName));

        Assert.False(noEvidence.IsSuccess);
        Assert.Contains("evidence", noEvidence.Error);
        Assert.False(noReason.IsSuccess);
    }
}
