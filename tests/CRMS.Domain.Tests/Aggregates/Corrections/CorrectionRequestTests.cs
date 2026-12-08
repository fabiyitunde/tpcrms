using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Corrections;

/// <summary>
/// The correction case and the register's lifecycle as pure rules (CRMS-LR-014 §7 PARTIAL, REV-R005, REV-R006, REV-R012, RC-001, RC-007,
/// XLIFE, XEVID). The clock is fixed.
/// </summary>
public class CorrectionRequestTests
{
    private static readonly DateTime T = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Maker = Guid.NewGuid();

    private static CorrectionDraft Reversal(decimal requested, decimal original = 1_000_000m, decimal reversed = 0, decimal pending = 0,
        decimal? replacement = null, int revision = 0, string key = "K1") =>
        new(CorrectionKind.Reversal, replacement is null ? CorrectionClassification.ConfirmedReversal : CorrectionClassification.PartialReversal,
            CorrectionReasonCode.BankChargeback, "Recalled by the payer's bank", Guid.NewGuid(), "RHS-1", "RH-SHF", "FAC-1", "NGN", requested, Guid.NewGuid(),
            null, 77, 1001, 1001, "FT-002", "PI-1", original, reversed, pending, replacement, revision, null, "Posting", null, null, key, Maker, "Femi");

    [Fact]
    public void PARTIAL_and_REV_R006_A_is_O_less_R_less_P_and_a_request_above_it_is_refused()
    {
        Assert.Equal(600_000m, FinancialCorrectionRequest.Reversible(1_000_000m, 400_000m, 0m));
        Assert.Equal(500_000m, FinancialCorrectionRequest.Reversible(1_000_000m, 400_000m, 100_000m));

        Assert.True(FinancialCorrectionRequest.Create(Reversal(400_000m, replacement: 600_000m), T).IsSuccess);
        Assert.True(FinancialCorrectionRequest.Create(Reversal(500_000m, reversed: 400_000m, pending: 100_000m), T).IsSuccess);
        var over = FinancialCorrectionRequest.Create(Reversal(500_000.01m, reversed: 400_000m, pending: 100_000m), T);
        Assert.True(over.IsFailure);
        Assert.Contains("Only 500,000.00", over.Error);
    }

    [Fact]
    public void REV_R012_nothing_is_reversed_once_what_was_reversed_already_exceeds_the_original()
    {
        var r = FinancialCorrectionRequest.Create(Reversal(1m, original: 100m, reversed: 101m), T);
        Assert.True(r.IsFailure);
        Assert.True(FinancialCorrectionRequest.Create(Reversal(0m), T).IsFailure);
        Assert.True(FinancialCorrectionRequest.Create(Reversal(10.001m), T).IsFailure);
    }

    [Fact]
    public void REV_R005_a_live_reversal_holds_its_slot_and_lets_it_go_when_refused_or_withdrawn()
    {
        var c = FinancialCorrectionRequest.Create(Reversal(100m, revision: 2), T).Value;
        Assert.Equal(FinancialCorrectionRequest.SlotFor(77, 1001, 2), c.ActiveSlotKey);
        Assert.True(c.AttachApproval(Guid.NewGuid(), "APR-1", 1, "Femi", T).IsSuccess);
        Assert.True(c.IsPendingReversal);
        Assert.True(c.ApprovalRefused("turned down", "worker", T).IsSuccess);
        Assert.Null(c.ActiveSlotKey);
        Assert.False(c.IsPendingReversal);

        var w = FinancialCorrectionRequest.Create(Reversal(100m, key: "K2"), T).Value;
        Assert.False(w.Withdraw(Guid.NewGuid(), "someone else", "no", T).IsSuccess);
        Assert.True(w.Withdraw(Maker, "Femi", "Raised in error", T).IsSuccess);
        Assert.Null(w.ActiveSlotKey);
    }

    [Fact]
    public void REV_R001_a_confirmed_reversal_cannot_fail_and_its_trail_only_grows()
    {
        var c = FinancialCorrectionRequest.Create(Reversal(100m), T).Value;
        c.AttachApproval(Guid.NewGuid(), "APR-1", 1, "Femi", T);
        c.ApprovalGranted(1, "worker", T);
        c.StartExecution(Guid.NewGuid(), "PI-9", "worker", T);
        c.Confirmed("1001", null, "worker", T);
        var steps = c.AuditTrail.Count;

        Assert.True(c.Fail("late refusal", "worker", T).IsFailure);
        Assert.True(c.Reconciled("worker", T, "agrees").IsSuccess);
        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.True(c.AuditTrail.Count > steps);
        Assert.Equal(Enumerable.Range(1, c.AuditTrail.Count), c.AuditTrail.Select(a => a.Sequence));
    }

    [Fact]
    public void RC_001_a_cancellation_names_what_it_stops_and_RC_007_a_metadata_correction_moves_no_money()
    {
        var noTarget = new CorrectionDraft(CorrectionKind.Cancellation, CorrectionClassification.UnpostedCancellation, CorrectionReasonCode.OperatorError, "wrong",
            Guid.NewGuid(), "RHS-1", "RH-SHF", null, "NGN", 10m, null, null, null, null, null, "FT-002", "PI-1", 10m, 0, 0, null, 0, null, "Posting", null, null,
            "C1", Maker, "Femi");
        Assert.True(FinancialCorrectionRequest.Create(noTarget, T).IsFailure);
        Assert.True(FinancialCorrectionRequest.Create(noTarget with { OriginalInstructionId = Guid.NewGuid(), Classification = CorrectionClassification.SubmittedUnconfirmed }, T).IsFailure);

        var admin = new CorrectionDraft(CorrectionKind.AdministrativeCorrection, CorrectionClassification.AdministrativeCorrection, CorrectionReasonCode.OperatorError,
            "narrative", Guid.NewGuid(), "RHS-1", "RH-SHF", null, "NGN", 0m, null, null, null, null, null, "Metadata", "PI-1", 0, 0, 0, null, 0, null, "Metadata",
            null, null, "A1", Maker, "Femi");
        var ok = FinancialCorrectionRequest.Create(admin, T);
        Assert.True(ok.IsSuccess);
        Assert.Equal(CorrectionStatus.Completed, ok.Value.Status);
        Assert.Null(ok.Value.ActiveSlotKey);
        Assert.True(FinancialCorrectionRequest.Create(admin with { RequestedAmount = 5m }, T).IsFailure);
    }

    [Fact]
    public void XLIFE_and_XEVID_closing_needs_a_resolution_and_evidence_and_reopening_keeps_the_history()
    {
        var x = ServicingReconciliationException.Open(Guid.NewGuid(), "RHS-1", ServicingExceptionType.CorrectionDuplicateSuspected,
            ServicingExceptionSeverity.Medium, "one", "two", "two receipts", null, T, subjectKey: "DUP:1:2");
        Assert.StartsWith("EXC-20261207-", x.Reference);
        Assert.Equal(FinancialExceptionCategory.DuplicateSuspected, x.Category);
        var risk = new[] { Roles.RiskManager };
        var gm = new[] { Roles.GMFinance };
        var proposer = Guid.NewGuid();
        var confirmer = Guid.NewGuid();

        Assert.True(x.Close(confirmer, "Remi", risk, Guid.NewGuid(), "closing", T).IsFailure);
        Assert.True(x.RequestResolve(proposer, "Funmi", gm, "explained", T).IsSuccess);
        Assert.True(x.ConfirmResolve(confirmer, "Remi", risk, null, T).IsSuccess);
        Assert.True(x.Close(confirmer, "Remi", risk, Guid.NewGuid(), "closing", T).IsFailure);
        var e = x.AddEvidence("Letter", "a.pdf", "application/pdf", 3, "path", new string('a', 64), null, confirmer, "Remi", risk, T).Value;
        Assert.True(x.AddEvidence("Letter", "b.pdf", "application/pdf", 3, "path2", new string('a', 64), null, confirmer, "Remi", risk, T).IsFailure);
        Assert.True(x.Close(confirmer, "Remi", risk, e.Id, "closing on the letter", T).IsSuccess);
        Assert.Equal(FinancialExceptionStage.Closed, x.Stage);
        Assert.True(x.AddEvidence("More", "c.pdf", "application/pdf", 3, "p3", new string('b', 64), null, confirmer, "Remi", risk, T).IsFailure);

        Assert.True(x.Reopen(confirmer, "Remi", risk, "bank withdrew the letter", T).IsSuccess);
        Assert.Equal(ServicingExceptionStatus.Open, x.Status);
        Assert.Equal(FinancialExceptionStage.Reopened, x.Stage);
        Assert.Single(x.Evidence);
        Assert.Contains(x.ResolutionSteps, s => s.Action == ServicingExceptionResolutionAction.Closed);
    }

    [Fact]
    public void XLIFE_the_stage_follows_the_status_when_a_read_clears_an_exception_or_two_people_resolve_it()
    {
        var cleared = ServicingReconciliationException.Open(Guid.NewGuid(), "RHS-1", ServicingExceptionType.CorrectionDuplicateSuspected,
            ServicingExceptionSeverity.Medium, "one", "two", "two receipts", null, T, subjectKey: "DUP:1:3");
        Assert.True(cleared.Assign(Guid.NewGuid(), "Ife", Guid.NewGuid(), "Remi", [Roles.RiskManager], T).IsSuccess);
        Assert.Equal(FinancialExceptionStage.Assigned, cleared.Stage);
        cleared.Clear(null, T);
        Assert.Equal(ServicingExceptionStatus.Cleared, cleared.Status);
        Assert.Equal(FinancialExceptionStage.Resolved, cleared.Stage);

        var resolved = ServicingReconciliationException.Open(Guid.NewGuid(), "RHS-1", ServicingExceptionType.CorrectionDuplicateSuspected,
            ServicingExceptionSeverity.Medium, "one", "two", "two receipts", null, T, subjectKey: "DUP:1:4");
        Assert.True(resolved.RequestResolve(Guid.NewGuid(), "Funmi", [Roles.GMFinance], "explained", T).IsSuccess);
        Assert.True(resolved.ConfirmResolve(Guid.NewGuid(), "Remi", [Roles.RiskManager], null, T).IsSuccess);
        Assert.Equal(ServicingExceptionStatus.Resolved, resolved.Status);
        Assert.Equal(FinancialExceptionStage.Resolved, resolved.Stage);
    }

    [Fact]
    public void REV_R005_the_posting_instructions_reversal_slot_is_held_while_live_and_let_go_on_refusal()
    {
        var draft = new PostingInstructionDraft(FinancialTransactionType.RepaymentReversal, PostingSourceSystem.Crms, "COR-1", Guid.NewGuid(), "RHS-1",
            "RHSHF", null, 400_000m, "NGN", new DateOnly(2026, 12, 7), Guid.NewGuid(), 1, ReversesCbsTransactionId: 1001, ReplacementAmount: 600_000m);
        var i = FinancialPostingInstruction.Create(draft, Guid.NewGuid(), "x", T).Value;
        Assert.Equal(600_000m, i.ReplacementAmount);
        var m = PostingAccountMapping.Propose(FinancialTransactionType.RepaymentReversal, null, 1, "NGN", null, null, null, null, "rev", Guid.NewGuid(), "M",
            [Roles.FinancialControlMaker], T).Value;
        m.Approve(Guid.NewGuid(), "C", [Roles.FinancialControlChecker], T);
        Assert.True(i.MarkApproved(1, null, m, 77, "x", T).IsSuccess);
        Assert.Equal("77:1001", i.ReversalSlot);
        Assert.True(i.Block("stopped", "x", T).IsSuccess);
        Assert.Null(i.ReversalSlot);

        Assert.True(FinancialPostingInstruction.Create(draft with { Type = FinancialTransactionType.CashRepayment, ReversesCbsTransactionId = null }, Guid.NewGuid(),
            "x", T).IsFailure);
    }
}
