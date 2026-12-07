using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Tests.Aggregates.Posting;

/// <summary>CRMS-LR-013 §5 (SM-POST), §7 (INSTR) and the account mapping's two-person rule (FT-CFG, PERM-POST).</summary>
public class PostingStateTests
{
    private static readonly DateTime T = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);

    private static PostingAccountMapping Mapping(FinancialTransactionType type = FinancialTransactionType.CashRepayment)
    {
        var m = PostingAccountMapping.Propose(type, null, 1, "NGN", 1, type == FinancialTransactionType.Charge ? 5 : null, null, null, "Cash in",
            Guid.NewGuid(), "Maker", [Roles.FinancialControlMaker], T).Value;
        Assert.True(m.Approve(Guid.NewGuid(), "Checker", [Roles.FinancialControlChecker], T).IsSuccess);
        return m;
    }

    private static FinancialPostingInstruction Queued(FinancialTransactionType type = FinancialTransactionType.CashRepayment, long? reverses = null)
    {
        var i = FinancialPostingInstruction.Create(new PostingInstructionDraft(type, PostingSourceSystem.Crms, "SRC-1", Guid.NewGuid(), "RHS-1",
            "RHSHF", "FAC-1", 1000m, "NGN", new DateOnly(2026, 12, 7), Guid.NewGuid(), 1, ReversesCbsTransactionId: reverses),
            Guid.NewGuid(), "Poster", T).Value;
        Assert.True(i.MarkApproved(1, Guid.NewGuid(), Mapping(type), 9000, "Poster", T).IsSuccess);
        Assert.True(i.Queue("Poster", T).IsSuccess);
        return i;
    }

    private static FinancialPostingAttempt Attempt(FinancialPostingInstruction i, PostingAttemptOutcome outcome) =>
        new(i.Id, i.AttemptCount, "c", "repayment", "{}", i.IdempotencyKey, 200, "{}", outcome, "1", null, T, T.AddSeconds(1));

    private static FinancialPostingConfirmation Confirmation(FinancialPostingInstruction i, string reference = "70001") =>
        new(i.Id, reference, 9000, i.Amount, "NGN", i.ValueDate, i.ValueDate, "Posted", "Loan read-back", T);

    [Fact]
    public void SM_POST_the_issues_states_are_worked_out_from_the_separate_statuses()
    {
        var i = FinancialPostingInstruction.Create(new PostingInstructionDraft(FinancialTransactionType.CashRepayment, PostingSourceSystem.Crms,
            "SRC-1", Guid.NewGuid(), "RHS-1", "RHSHF", null, 1000m, "NGN", new DateOnly(2026, 12, 7), Guid.NewGuid(), 1), Guid.NewGuid(), "P", T).Value;
        Assert.Equal(PostingLifecycleStage.PendingApproval, i.LifecycleStage());
        i.MarkApproved(1, null, Mapping(), 9000, "P", T);
        Assert.Equal(PostingLifecycleStage.ApprovedForPosting, i.LifecycleStage());
        i.Queue("P", T);
        Assert.Equal(PostingLifecycleStage.ReadyForPosting, i.LifecycleStage());
        i.BeginSend(T);
        Assert.Equal(PostingLifecycleStage.PostingSubmitted, i.LifecycleStage());
        i.RecordAttempt(Attempt(i, PostingAttemptOutcome.Committed), T);
        Assert.Equal(PostingLifecycleStage.PostingPending, i.LifecycleStage());
        i.MarkUnknown("lost", T);
        Assert.Equal(PostingLifecycleStage.PostingUnknown, i.LifecycleStage());
        i.Confirm(Confirmation(i), T, "read-back");
        Assert.Equal(PostingLifecycleStage.CBSConfirmed, i.LifecycleStage());
        i.RecordGl(PostingGlStatus.Pending, "L70001", null, T);
        Assert.Equal(PostingLifecycleStage.GLPending, i.LifecycleStage());
        i.RecordGl(PostingGlStatus.Confirmed, "L70001", null, T);
        Assert.Equal(PostingLifecycleStage.GLConfirmed, i.LifecycleStage());
        Assert.Equal(PostingLifecycleStage.ReversalPending, i.LifecycleStage(reversalInFlight: true));
        i.Reconcile(mirrorHoldsIt: true, null, T);
        Assert.Equal(PostingLifecycleStage.Reconciled, i.LifecycleStage());
        i.MarkReversed(Guid.NewGuid(), "read-back", T);
        Assert.Equal(PostingLifecycleStage.Reversed, i.LifecycleStage());

        var held = Queued();
        held.BeginSend(T);
        held.RecordAttempt(Attempt(held, PostingAttemptOutcome.Committed), T);
        held.Confirm(Confirmation(held), T, "rb");
        held.Reconcile(true, "The amount differs.", T);
        Assert.Equal(PostingLifecycleStage.ReconciliationHold, held.LifecycleStage());

        var rejected = Queued();
        rejected.BeginSend(T);
        rejected.RecordAttempt(Attempt(rejected, PostingAttemptOutcome.Rejected), T);
        Assert.Equal(PostingLifecycleStage.PostingRejected, rejected.LifecycleStage());

        var reversal = Queued(FinancialTransactionType.RepaymentReversal, reverses: 70001);
        Assert.Equal(PostingLifecycleStage.ReversalRequested, reversal.LifecycleStage());
        reversal.BeginSend(T);
        Assert.Equal(PostingLifecycleStage.ReversalPending, reversal.LifecycleStage());
    }

    [Fact]
    public void CBS_R009_a_confirmed_posting_is_not_reconciled_without_the_gl_and_the_mirror()
    {
        var i = Queued();
        i.BeginSend(T);
        i.RecordAttempt(Attempt(i, PostingAttemptOutcome.Committed), T);
        i.Confirm(Confirmation(i), T, "rb");

        i.Reconcile(mirrorHoldsIt: true, null, T);
        Assert.Equal(PostingReconciliationStatus.NotReconciled, i.ReconciliationStatus);
        i.RecordGl(PostingGlStatus.Confirmed, "L70001", null, T);
        i.Reconcile(mirrorHoldsIt: false, null, T);
        Assert.Equal(PostingReconciliationStatus.NotReconciled, i.ReconciliationStatus);
        i.Reconcile(mirrorHoldsIt: true, null, T);
        Assert.Equal(PostingReconciliationStatus.Reconciled, i.ReconciliationStatus);
    }

    [Fact]
    public void INSTR_the_contract_fields_are_set_once_and_the_key_is_fixed_before_anything_is_sent()
    {
        var i = Queued();
        var key = i.IdempotencyKey;
        Assert.StartsWith("CRMS-PI-", key);
        Assert.True(key.Length <= FinancialPostingInstruction.MaxKeyLength);
        Assert.NotEqual(Guid.Empty, i.Id);
        Assert.Equal("SRC-1", i.SourceTransactionId);
        Assert.Equal("FAC-1", i.BorrowerId);
        Assert.Equal(1, i.ApprovalPolicyVersion);
        Assert.Equal(1, i.AccountMappingVersion);
        Assert.False(string.IsNullOrEmpty(i.CorrelationId));
        // No public setter on any field.
        Assert.All(typeof(FinancialPostingInstruction).GetProperties(), p => Assert.True(p.SetMethod is null || !p.SetMethod.IsPublic, p.Name));

        i.BeginSend(T);
        i.RecordAttempt(Attempt(i, PostingAttemptOutcome.Rejected), T);
        i.Retry("Checker", T, "Fixed the loan in core banking");
        Assert.Equal(key, i.IdempotencyKey);
        Assert.Equal(PostingStatus.Queued, i.Status);
        Assert.Equal(2, i.BeginSend(T).IsSuccess ? i.AttemptCount : 0);
    }

    [Fact]
    public void INSTR_consumed_types_cannot_be_raised_and_sent_types_need_an_approval()
    {
        Assert.True(FinancialPostingInstruction.Create(new PostingInstructionDraft(FinancialTransactionType.PrincipalDisbursement, PostingSourceSystem.Crms,
            "S", Guid.NewGuid(), "R", "P", null, 1m, "NGN", new DateOnly(2026, 1, 1), Guid.NewGuid(), 1), Guid.NewGuid(), "x", T).IsFailure);
        Assert.True(FinancialPostingInstruction.Create(new PostingInstructionDraft(FinancialTransactionType.CashRepayment, PostingSourceSystem.Crms,
            "S", Guid.NewGuid(), "R", "P", null, 1m, "NGN", new DateOnly(2026, 1, 1), null, null), Guid.NewGuid(), "x", T).IsFailure);
        Assert.True(FinancialPostingInstruction.Create(new PostingInstructionDraft(FinancialTransactionType.CashRepayment, PostingSourceSystem.Crms,
            "S", Guid.NewGuid(), "R", "P", null, 1.005m, "NGN", new DateOnly(2026, 1, 1), Guid.NewGuid(), 1), Guid.NewGuid(), "x", T).IsFailure);
        var consumed = FinancialPostingInstruction.Consume(FinancialTransactionType.InterestPosting, Guid.NewGuid(), "R", "P", null, 9000, 70002, 500m,
            "NGN", new DateOnly(2026, 10, 1), null, T, null);
        Assert.Equal(PostingStatus.Confirmed, consumed.Value.Status);
        Assert.Equal(PostingApprovalStatus.NotRequired, consumed.Value.ApprovalStatus);
        Assert.Equal("CBS:9000:70002", consumed.Value.SourceTransactionId);
    }

    [Fact]
    public void FT_CFG_every_type_has_its_code_operation_approvals_and_switches()
    {
        Assert.Equal(10, FinancialTransactionTypes.All.Count);
        Assert.Equal(Enumerable.Range(1, 10).Select(n => $"FT-{n:000}"), FinancialTransactionTypes.All.Select(r => r.Code));
        Assert.All(FinancialTransactionTypes.All, r => Assert.Contains(FinancialSwitchNames.PostingOrchestratorEnabled, r.Switches));
        Assert.All(FinancialTransactionTypes.All.Where(r => !r.IsConsumed), r =>
        {
            Assert.NotEmpty(r.ApprovalActions);
            Assert.Contains(FinancialSwitchNames.LoanRepaymentEngineEnabled, r.Switches);
        });
        Assert.Contains(FinancialSwitchNames.CashRepaymentPostingEnabled, FinancialTransactionTypes.Of(FinancialTransactionType.CashRepayment).Switches);
        Assert.Contains(FinancialSwitchNames.GrainRepaymentPostingEnabled, FinancialTransactionTypes.Of(FinancialTransactionType.GrainOffset).Switches);
        Assert.Contains(FinancialSwitchNames.FinancialReversalEnabled, FinancialTransactionTypes.Of(FinancialTransactionType.RepaymentReversal).Switches);
        Assert.Contains(FinancialSwitchNames.GrainRepaymentPostingEnabled,
            FinancialTransactionTypes.SwitchesFor(FinancialTransactionType.MixedRepayment, PostingComponent.Grain));
        Assert.Contains(FinancialSwitchNames.MixedRepaymentEnabled, FinancialTransactionTypes.SwitchesFor(FinancialTransactionType.MixedRepayment, PostingComponent.Cash));
        Assert.Equal([ApprovalActionType.GrainOffset], FinancialTransactionTypes.ApprovalActionsFor(FinancialTransactionType.MixedRepayment, PostingComponent.Grain));
    }

    [Fact]
    public void PERM_POST_and_CBS_023_an_account_mapping_needs_a_second_person_of_finance_and_no_administrator_bypass()
    {
        var maker = Guid.NewGuid();
        Assert.True(PostingAccountMapping.Propose(FinancialTransactionType.CashRepayment, null, 1, "NGN", 1, null, null, null, "x", maker, "M",
            [Roles.SystemAdmin], T).IsFailure);
        var m = PostingAccountMapping.Propose(FinancialTransactionType.CashRepayment, null, 1, "NGN", 1, null, 12, [11, 41], "Cash in", maker, "M",
            [Roles.GMFinance], T).Value;
        Assert.True(m.Approve(maker, "M", [Roles.GMFinance], T).IsFailure);
        Assert.True(m.Approve(Guid.NewGuid(), "Admin", [Roles.SystemAdmin], T).IsFailure);
        Assert.True(m.Approve(Guid.NewGuid(), "C", [Roles.FinancialControlChecker], T, expectedRowVersion: 99).IsFailure);
        Assert.True(m.Approve(Guid.NewGuid(), "C", [Roles.FinancialControlChecker], T).IsSuccess);
        Assert.Equal([11L, 41L], m.CreditAccounts);
        Assert.True(m.Supersede(1).IsFailure);
        Assert.True(m.Supersede(2).IsSuccess);
        // A repayment type needs core banking's payment type; a charge needs its charge id.
        Assert.True(PostingAccountMapping.Propose(FinancialTransactionType.CashRepayment, null, 1, "NGN", null, null, null, null, "x", maker, "M",
            [Roles.FinancialControlMaker], T).IsFailure);
        Assert.True(PostingAccountMapping.Propose(FinancialTransactionType.Charge, null, 1, "NGN", null, null, null, null, "x", maker, "M",
            [Roles.FinancialControlMaker], T).IsFailure);
    }

    [Fact]
    public void IDEM_POST_the_facility_lock_lets_one_instruction_in_at_a_time()
    {
        var facility = Guid.NewGuid();
        var l = new PostingFacilityLock(facility);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.True(l.TryTake(a, T));
        Assert.False(l.TryTake(b, T));
        Assert.True(l.TryTake(a, T));
        l.Release(b);
        Assert.True(l.IsHeldByOther(b));
        l.Release(a);
        Assert.True(l.TryTake(b, T));
    }
}
