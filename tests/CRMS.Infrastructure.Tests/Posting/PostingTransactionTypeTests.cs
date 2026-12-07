using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Posting;

/// <summary>
/// CRMS-LR-013 §3, FT-001 to FT-010, each against the core banking simulator, with the matching tests CBS-019, CBS-020,
/// CBS-025 to CBS-030 and the PM's ₦5 million trace.
/// </summary>
public class PostingTransactionTypeTests
{
    [Fact]
    public async Task FT_001_core_bankings_disbursement_is_consumed_once_and_its_gl_reconciled()
    {
        var h = await PostingHarness.StartAsync();
        await using (var db = h.Ctx())
        {
            var o = h.Orchestrator(db);
            var facility = (await new CreditFacilityRepository(db).GetByIdAsync(h.FacilityId))!;
            Assert.Equal(1, await o.ConsumeCoreBankingPostingsAsync(facility));
            Assert.Equal(0, await o.ConsumeCoreBankingPostingsAsync(facility));
        }
        await h.WorkAsync();

        await using var check = h.Ctx();
        var i = await check.FinancialPostingInstructions.SingleAsync(x => x.TransactionType == FinancialTransactionType.PrincipalDisbursement);
        Assert.Equal(PostingSourceSystem.CoreBanking, i.SourceSystem);
        Assert.Equal(PostingApprovalStatus.NotRequired, i.ApprovalStatus);
        Assert.Equal(PostingHarness.Principal, i.Amount);
        Assert.Equal(PostingReconciliationStatus.Reconciled, i.ReconciliationStatus);
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task FT_002_and_CBS_026_a_cash_repayment_reconciles_with_core_banking_and_its_gl()
    {
        var h = await PostingHarness.StartAsync();

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, 250_000m, ApprovalActionType.ManualCollectionMatch, "BANK-77");

        var stored = await h.ReadAsync(i.Id);
        Assert.Equal(PostingReconciliationStatus.Reconciled, stored.ReconciliationStatus);
        Assert.Equal($"L{stored.ExternalTransactionReference}", stored.GlJournalReference);
        await using var db = h.Ctx();
        var gl = await db.GlPostingReconciliations.SingleAsync(g => g.InstructionId == i.Id);
        Assert.Equal(GlReconciliationStatus.Matched, gl.Status);
        Assert.Equal(250_000m, gl.ActualDebit);
        Assert.Equal(gl.ActualDebit, gl.ActualCredit);
        Assert.Equal(SimPaymentType.Cash.Id, h.CbsRepayments().Single().PaymentType!.Id);
    }

    [Fact]
    public async Task FT_003_and_CBS_025_a_grain_offset_posts_with_the_gmp_payment_type_and_reconciles()
    {
        var h = await PostingHarness.StartAsync();

        var i = await h.PostAsync(FinancialTransactionType.GrainOffset, 400_000m, ApprovalActionType.GrainOffset, "ALLOC-123");

        var stored = await h.ReadAsync(i.Id);
        Assert.Equal(PostingReconciliationStatus.Reconciled, stored.ReconciliationStatus);
        Assert.Equal(SimPaymentType.GmpOffset.Id, h.CbsRepayments().Single().PaymentType!.Id);
        Assert.Equal(RepaymentChannel.GrainOffset, (await h.MirrorAsync()).Single(e => e.ExternalId == i.IdempotencyKey).Channel);
        // A grain offset cannot rest on a cash approval.
        var cash = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 1_000m, "ALLOC-124");
        Assert.True((await h.SubmitAsync(h.Draft(FinancialTransactionType.GrainOffset, 1_000m, cash, "ALLOC-124"))).IsFailure);
    }

    [Fact]
    public async Task FT_004_and_CBS_027_mixed_components_are_confirmed_apart_and_cannot_over_settle()
    {
        var h = await PostingHarness.StartAsync(principal: 300_000m);
        var owed = h.Loan.TotalOutstanding;
        var cashPart = owed - 50_000m;
        var grainPart = 80_000m; // together more than owed

        var cash = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, cashPart, "MIX-1-CASH");
        var grain = await h.ApprovedAsync(ApprovalActionType.GrainOffset, grainPart, "MIX-1-GRAIN");
        var c = await h.SubmitAsync(h.Draft(FinancialTransactionType.MixedRepayment, cashPart, cash, "MIX-1-CASH", component: PostingComponent.Cash, group: "MIX-1"));
        var g = await h.SubmitAsync(h.Draft(FinancialTransactionType.MixedRepayment, grainPart, grain, "MIX-1-GRAIN", component: PostingComponent.Grain, group: "MIX-1"));
        Assert.True(c.IsSuccess, c.Error);
        Assert.True(g.IsSuccess, g.Error);

        Assert.True((await h.SendAsync(c.Value.Id)).IsSuccess);
        var second = await h.SendAsync(g.Value.Id);

        Assert.True(second.IsFailure);
        Assert.Contains("more than the", second.Error);
        Assert.Equal(cashPart, h.CbsRepayments().Sum(t => t.Amount));
        Assert.NotEqual(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.Loan.Id)!.Status);
        // A component's approval must be of its own kind.
        var wrong = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 1_000m, "MIX-2-GRAIN");
        Assert.True((await h.SubmitAsync(h.Draft(FinancialTransactionType.MixedRepayment, 1_000m, wrong, "MIX-2-GRAIN",
            component: PostingComponent.Grain, group: "MIX-2"))).IsFailure);
    }

    [Fact]
    public async Task FT_005_core_bankings_interest_postings_are_consumed_with_their_gl()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.Accrue(h.Loan.Id, new DateOnly(2026, 10, 1), 50_000m);
        await using (var db = h.Ctx())
            await h.Orchestrator(db).ConsumeCoreBankingPostingsAsync((await new CreditFacilityRepository(db).GetByIdAsync(h.FacilityId))!);
        await h.WorkAsync();

        await using var check = h.Ctx();
        var i = await check.FinancialPostingInstructions.SingleAsync(x => x.TransactionType == FinancialTransactionType.InterestPosting);
        Assert.Equal(50_000m, i.Amount);
        Assert.Equal(PostingGlStatus.Confirmed, i.GlStatus);
        Assert.Equal(PostingReconciliationStatus.Reconciled, i.ReconciliationStatus);
        Assert.Equal(LoanFinancialEventType.Accrual, (await h.MirrorAsync()).Single(e => e.CbsTransactionId.ToString() == i.ExternalTransactionReference).EventType);
    }

    [Fact]
    public async Task FT_006_an_approved_charge_is_added_once_under_the_crms_reference_and_found_again()
    {
        var h = await PostingHarness.StartAsync();

        var i = await h.PostAsync(FinancialTransactionType.Charge, 7_500m, ApprovalActionType.Adjustment, "FEE-1");

        var charge = Assert.Single(h.Sim.ChargesOf(h.Loan.Id));
        Assert.Equal(i.IdempotencyKey, charge.ExternalId);
        Assert.Equal(5, charge.ChargeId);
        var stored = await h.ReadAsync(i.Id);
        Assert.Equal(charge.Id.ToString(), stored.ExternalTransactionReference);
        Assert.Equal(PostingGlStatus.NotApplicable, stored.GlStatus);
        Assert.Equal(PostingReconciliationStatus.Reconciled, stored.ReconciliationStatus);
        Assert.Equal(7_500m, h.Sim.FindLoan(h.Loan.Id)!.FeeOutstanding);
    }

    [Fact]
    public async Task FT_006_a_charge_whose_answer_was_lost_is_found_by_its_reference_not_added_twice()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.TimeoutAfterCommit("charge");

        var i = await h.PostAsync(FinancialTransactionType.Charge, 7_500m, ApprovalActionType.Adjustment, "FEE-1");

        Assert.Equal(PostingStatus.Confirmed, i.Status);
        Assert.Single(h.Sim.ChargesOf(h.Loan.Id));
    }

    [Fact]
    public async Task FT_007_and_CBS_019_an_approved_reversal_undoes_the_repayment_and_keeps_its_history()
    {
        var h = await PostingHarness.StartAsync();
        var original = await h.PostAsync(FinancialTransactionType.CashRepayment, 120_000m, ApprovalActionType.ManualCollectionMatch, "BANK-1");
        var txId = long.Parse(original.ExternalTransactionReference!);

        var approval = await h.ApprovedAsync(ApprovalActionType.Reversal, 120_000m, "REV-1", original: txId.ToString());
        var reversal = await h.SubmitAsync(h.Draft(FinancialTransactionType.RepaymentReversal, 120_000m, approval, "REV-1", reverses: txId,
            reversesInstruction: original.Id));
        Assert.True(reversal.IsSuccess, reversal.Error);
        var sent = await h.SendAsync(reversal.Value.Id);

        Assert.True(sent.IsSuccess, sent.Error);
        Assert.Equal(PostingStatus.Confirmed, sent.Value.Status);
        Assert.True(h.Sim.FindTransaction(txId)!.Reversed);
        Assert.Equal(1, h.Sim.FindTransaction(txId)!.UndoCount);
        var before = await h.ReadAsync(original.Id);
        Assert.Equal(PostingStatus.Reversed, before.Status);
        Assert.Equal(reversal.Value.Id, before.ReversedByInstructionId);
        var rows = (await h.MirrorAsync()).Where(e => e.CbsTransactionId == txId).ToList();
        Assert.Contains(rows, e => e.Revision == 0 && e.IsReversed && e.Amount == 120_000m);
        Assert.Contains(rows, e => e.EventType == LoanFinancialEventType.Reversal);
        var stored = await h.ReadAsync(reversal.Value.Id);
        Assert.Equal(PostingReconciliationStatus.Reconciled, stored.ReconciliationStatus);
        await using var db = h.Ctx();
        Assert.Equal(GlReconciliationStatus.Matched, (await db.GlPostingReconciliations.SingleAsync(g => g.CbsTransactionId == txId && g.Kind == GlEntryKind.Reversal)).Status);
    }

    [Fact]
    public async Task CBS_020_a_duplicate_reversal_reverses_nothing_twice()
    {
        var h = await PostingHarness.StartAsync();
        var original = await h.PostAsync(FinancialTransactionType.CashRepayment, 120_000m, ApprovalActionType.ManualCollectionMatch, "BANK-1");
        var txId = long.Parse(original.ExternalTransactionReference!);
        var a = await h.ApprovedAsync(ApprovalActionType.Reversal, 120_000m, "REV-1", original: txId.ToString());
        var b = await h.ApprovedAsync(ApprovalActionType.Reversal, 120_000m, "REV-2", original: txId.ToString());
        var first = await h.SubmitAsync(h.Draft(FinancialTransactionType.RepaymentReversal, 120_000m, a, "REV-1", reverses: txId));
        Assert.True((await h.SendAsync(first.Value.Id)).IsSuccess);

        var second = await h.SubmitAsync(h.Draft(FinancialTransactionType.RepaymentReversal, 120_000m, b, "REV-2", reverses: txId));

        Assert.True(second.IsFailure);
        Assert.Contains("never reversed twice", second.Error);
        Assert.Equal(1, h.Sim.FindTransaction(txId)!.UndoCount);
    }

    [Fact]
    public async Task CBS_020_an_undo_whose_answer_was_lost_is_never_sent_again()
    {
        var h = await PostingHarness.StartAsync();
        var original = await h.PostAsync(FinancialTransactionType.CashRepayment, 120_000m, ApprovalActionType.ManualCollectionMatch, "BANK-1");
        var txId = long.Parse(original.ExternalTransactionReference!);
        var a = await h.ApprovedAsync(ApprovalActionType.Reversal, 120_000m, "REV-1", original: txId.ToString());
        var reversal = await h.SubmitAsync(h.Draft(FinancialTransactionType.RepaymentReversal, 120_000m, a, "REV-1", reverses: txId));
        h.Sim.TimeoutAfterCommit("undo");

        await h.SendAsync(reversal.Value.Id);
        await h.WorkAsync();
        await h.WorkAsync();

        Assert.Equal(PostingStatus.Confirmed, (await h.ReadAsync(reversal.Value.Id)).Status);
        Assert.Equal(1, h.Sim.FindTransaction(txId)!.UndoCount);
    }

    [Fact]
    public async Task FT_007_the_crms_refuses_to_undo_a_transaction_on_another_loan_or_one_already_reversed()
    {
        var h = await PostingHarness.StartAsync();
        var cbs = h.Sim.CreateFineractDirectService();
        var otherClient = h.Sim.AddClient("Somebody Else");
        var otherLoan = h.Sim.CreateLoan(otherClient.Id, 77, 1_000_000m, 3, 1, 12m, PostingHarness.Disbursed, PostingHarness.Disbursed, null, null, false).Value!;
        h.Sim.Approve(otherLoan.Id, PostingHarness.Disbursed, null);
        h.Sim.Disburse(otherLoan.Id, PostingHarness.Disbursed, null, false);
        var foreign = h.Sim.Repay(otherLoan.Id, h.Sim.Today, 10_000m, null).Value!;

        var wrongLoan = await cbs.UndoLoanTransactionAsync(h.Loan.Id, foreign.Id, h.Sim.Today, "test");
        Assert.Equal(Domain.Interfaces.FineractWriteOutcome.Blocked, wrongLoan.Outcome);
        Assert.False(h.Sim.FindTransaction(foreign.Id)!.Reversed);

        var own = h.Sim.Repay(h.Loan.Id, h.Sim.Today, 10_000m, null).Value!;
        Assert.Equal(Domain.Interfaces.FineractWriteOutcome.Committed, (await cbs.UndoLoanTransactionAsync(h.Loan.Id, own.Id, h.Sim.Today, "test")).Outcome);
        var twice = await cbs.UndoLoanTransactionAsync(h.Loan.Id, own.Id, h.Sim.Today, "test");
        Assert.Equal(Domain.Interfaces.FineractWriteOutcome.AlreadyApplied, twice.Outcome);
        Assert.Equal(1, h.Sim.FindTransaction(own.Id)!.UndoCount);
    }

    [Fact]
    public async Task FT_008_an_approved_adjustment_posts_a_goodwill_credit_and_reconciles()
    {
        var h = await PostingHarness.StartAsync();

        var i = await h.PostAsync(FinancialTransactionType.FinancialAdjustment, 30_000m, ApprovalActionType.Adjustment, "ADJ-1");

        var tx = h.CbsRepayments().Single();
        Assert.Equal(SimTransactionType.GoodwillCredit, tx.Type);
        Assert.Equal(i.IdempotencyKey, tx.ExternalId);
        Assert.Equal(PostingReconciliationStatus.Reconciled, (await h.ReadAsync(i.Id)).ReconciliationStatus);
    }

    [Fact]
    public async Task FT_009_an_overpaid_loan_is_refunded_no_more_than_core_banking_holds_over()
    {
        var h = await PostingHarness.StartAsync(principal: 300_000m);
        // Someone paid in at a branch more than the loan owed: core banking marks it OVERPAID.
        h.Sim.Repay(h.Loan.Id, h.Sim.Today, h.Loan.TotalOutstanding + 20_000m, null, paymentType: SimPaymentType.Cash);
        Assert.Equal(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.Loan.Id)!.Status);

        var tooMuch = await h.ApprovedAsync(ApprovalActionType.Refund, 25_000m, "REF-1");
        var refused = await h.SubmitAsync(h.Draft(FinancialTransactionType.RefundOrExcess, 25_000m, tooMuch, "REF-1"));
        Assert.True(refused.IsSuccess, refused.Error);
        Assert.True((await h.SendAsync(refused.Value.Id)).IsFailure);

        var i = await h.PostAsync(FinancialTransactionType.RefundOrExcess, 20_000m, ApprovalActionType.Refund, "REF-2");
        Assert.Equal(PostingReconciliationStatus.Reconciled, (await h.ReadAsync(i.Id)).ReconciliationStatus);
        Assert.Equal(SimLoanStatus.Closed, h.Sim.FindLoan(h.Loan.Id)!.Status);
    }

    [Fact]
    public async Task FT_010_and_CBS_029_a_final_settlement_must_be_exactly_what_is_owed_and_leaves_everything_reconciled()
    {
        var h = await PostingHarness.StartAsync(principal: 300_000m);
        var paid = await h.PostAsync(FinancialTransactionType.CashRepayment, 100_000m, ApprovalActionType.ManualCollectionMatch, "BANK-1");
        var owed = h.Sim.FindLoan(h.Loan.Id)!.TotalOutstanding;

        var shortApproval = await h.ApprovedAsync(ApprovalActionType.SettlementCorrection, owed - 1m, "SETTLE-0");
        var tooShort = await h.SubmitAsync(h.Draft(FinancialTransactionType.FinalSettlement, owed - 1m, shortApproval, "SETTLE-0"));
        Assert.True((await h.SendAsync(tooShort.Value.Id)).IsFailure);

        var settle = await h.PostAsync(FinancialTransactionType.FinalSettlement, owed, ApprovalActionType.SettlementCorrection, "SETTLE-1");

        Assert.Equal(SimLoanStatus.Closed, h.Sim.FindLoan(h.Loan.Id)!.Status);
        Assert.Equal(PostingReconciliationStatus.Reconciled, (await h.ReadAsync(settle.Id)).ReconciliationStatus);
        Assert.Equal(PostingReconciliationStatus.Reconciled, (await h.ReadAsync(paid.Id)).ReconciliationStatus);
        Assert.DoesNotContain(await h.ExceptionsAsync(), x => x.Status == ServicingExceptionStatus.Open);
    }

    [Fact]
    public async Task CBS_028_reading_core_banking_again_gives_the_same_mirror_and_projection()
    {
        var h = await PostingHarness.StartAsync();
        await h.PostAsync(FinancialTransactionType.CashRepayment, 100_000m, ApprovalActionType.ManualCollectionMatch, "BANK-1");
        await h.PostAsync(FinancialTransactionType.GrainOffset, 50_000m, ApprovalActionType.GrainOffset, "ALLOC-1");
        int events, projections;
        await using (var db = h.Ctx())
        {
            events = await db.LoanFinancialEvents.CountAsync(e => e.FacilityId == h.FacilityId);
            projections = await db.LoanBalanceProjections.CountAsync(p => p.FacilityId == h.FacilityId);
        }

        // Replay: read core banking again, twice, and reconcile every posting again.
        await h.WorkAsync();
        foreach (var id in (await h.ReadQueueIdsAsync()))
            await h.ReconcileAsync(id);

        await using var check = h.Ctx();
        Assert.Equal(events, await check.LoanFinancialEvents.CountAsync(e => e.FacilityId == h.FacilityId));
        Assert.Equal(projections, await check.LoanBalanceProjections.CountAsync(p => p.FacilityId == h.FacilityId));
    }

    [Fact]
    public async Task CBS_030_and_PM_TRACE_a_5_million_repayment_is_traced_from_origin_to_programme()
    {
        var h = await PostingHarness.StartAsync(principal: 6_000_000m);
        h.Switches.On[FinancialSwitchNames.ServicingPortalEventsEnabled] = null;

        var i = await h.PostAsync(FinancialTransactionType.GrainOffset, 5_000_000m, ApprovalActionType.GrainOffset, "ALLOC-5M");

        await using var db = h.Ctx();
        var detail = await new GetPostingDetailHandler(new FinancialPostingRepository(db), new CreditFacilityRepository(db), new LoanServicingRepository(db),
            h.Approvals.RoleRepo()).Handle(new GetPostingDetailQuery(i.Id, PostingHarness.Poster));
        Assert.True(detail.IsSuccess, detail.Error);
        var d = detail.Data!;
        // Origin and approvals.
        Assert.Equal("ALLOC-5M", d.Instruction.SourceTransactionId);
        var approval = await h.Approvals.ReadAsync(d.Instruction.ApprovalRequestId!.Value);
        Assert.Equal(d.Instruction.IdempotencyKey, approval.ExecutionClaimKey);
        Assert.Equal(approval.RequiredStages.Count, approval.DecisionsOn(approval.Version).Count);
        Assert.Equal(approval.MatrixVersion, d.Instruction.ApprovalPolicyVersion);
        // Core banking and GL.
        Assert.NotNull(d.Instruction.CbsReference);
        Assert.Equal(d.Instruction.CbsReference, Assert.Single(d.Confirmations).CbsReference);
        Assert.Equal(GlReconciliationStatus.Matched.ToString(), Assert.Single(d.GlChecks).Status);
        Assert.Equal($"L{d.Instruction.CbsReference}", d.Instruction.GlReference);
        // The mirror.
        Assert.Single(await h.MirrorAsync(), e => e.CbsTransactionId.ToString() == d.Instruction.CbsReference && e.Revision == 0);
        // The programme: told once per stage, confirmed only when reconciled, with every reference.
        var posting = (await h.PortalEventsAsync()).Where(e => e.EventType == RhshfCallbackEventType.PostingStatusChanged).ToList();
        Assert.NotEmpty(posting);
        var last = System.Text.Json.JsonDocument.Parse(posting[^1].PayloadJson).RootElement.GetProperty("posting");
        Assert.True(last.GetProperty("confirmed").GetBoolean());
        Assert.Equal("Reconciled", last.GetProperty("stage").GetString());
        Assert.Equal(d.Instruction.CbsReference, last.GetProperty("cbsReference").GetString());
        Assert.Equal(d.Instruction.GlReference, last.GetProperty("glReference").GetString());
        Assert.Equal(i.Id, last.GetProperty("instructionId").GetGuid());
        Assert.All(posting.Take(posting.Count - 1), e =>
            Assert.False(System.Text.Json.JsonDocument.Parse(e.PayloadJson).RootElement.GetProperty("posting").GetProperty("confirmed").GetBoolean()));
        // And the audit trail names every step.
        Assert.Contains(d.Audit, a => a.NewValue == nameof(PostingStatus.Queued));
        Assert.Contains(d.Audit, a => a.NewValue == nameof(PostingStatus.Sending));
        Assert.Contains(d.Audit, a => a.NewValue == nameof(PostingStatus.Confirmed));
        Assert.Contains(d.Audit, a => a.NewValue == nameof(PostingReconciliationStatus.Reconciled));
        Assert.Single(d.Attempts);
    }
}
