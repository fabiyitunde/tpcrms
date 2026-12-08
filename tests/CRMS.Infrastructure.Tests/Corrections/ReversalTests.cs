using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Corrections;

/// <summary>
/// Reversals (CRMS-LR-014 §6, §7; REV-001 to REV-030), against the core banking simulator. Tests are named after the issue's IDs. The
/// simulator stands in for core banking; anything only core banking itself can prove is checked again on TEST.
/// </summary>
public class ReversalTests
{
    [Fact]
    public async Task REV_003_and_RC_003_and_REV_R002_and_REV_R003_and_REV_WF_a_confirmed_repayment_is_reversed_by_an_approved_compensating_posting()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(300_000m, "BANK-R1");
        var txn = long.Parse(original.ExternalTransactionReference!);
        var owedBefore = h.Owed;

        var asked = await h.ReverseAsync(original, 300_000m);
        Assert.True(asked.IsSuccess, asked.Error);
        var c = await h.ReadAsync(asked.Data!.Id);
        // Stage C: a Reversal approval through all four stages by default, raised for the requester, who decides none.
        var approval = await h.Approvals.ReadAsync(c.ApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.Reversal, approval.ActionType);
        Assert.Equal(4, approval.RequiredStages.Count);
        Assert.Equal(CorrectionStatus.AwaitingApproval, c.Status);
        // REV-003: nothing is sent before the approval is complete.
        Assert.Equal(CorrectionStatus.AwaitingApproval, await h.StepAsync(c.Id));
        Assert.False(h.Sim.FindTransaction(txn)!.Reversed);

        c = await h.ApproveAndRunAsync(c.Id);

        // REV-R002: only core banking's read-back confirmed it; the original is marked reversed and kept (REV-R001).
        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.True(h.Sim.FindTransaction(txn)!.Reversed);
        Assert.Equal(1, h.Sim.FindTransaction(txn)!.UndoCount);
        Assert.Equal(PostingStatus.Reversed, (await h.PostingAsync(original.Id)).Status);
        var reversal = Assert.Single(await h.ReversalPostingsAsync());
        Assert.Equal(c.Reference, reversal.SourceTransactionId);
        Assert.Equal(txn, reversal.ReversesCbsTransactionId);
        Assert.Equal(PostingReconciliationStatus.Reconciled, reversal.ReconciliationStatus);
        Assert.Equal(owedBefore + 300_000m, h.Owed);
    }

    [Fact]
    public async Task REV_R004_and_REV_R001_a_reversal_names_the_original_and_its_core_banking_reference_and_the_original_stays()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(150_000m, "BANK-R4");
        var c = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 150_000m)).Data!.Id);

        Assert.Equal(original.Id, c.OriginalInstructionId);
        Assert.Equal(original.Reference, c.OriginalReference);
        Assert.Equal(long.Parse(original.ExternalTransactionReference!), c.RootCbsTransactionId);
        Assert.Equal(original.ExternalTransactionReference, c.ConfirmedCbsReference);
        var kept = await h.PostingAsync(original.Id);
        Assert.Equal(150_000m, kept.Amount);
        Assert.Equal(original.ExternalTransactionReference, kept.ExternalTransactionReference);
        var rows = (await h.MirrorAsync()).Where(e => e.CbsTransactionId == c.RootCbsTransactionId).ToList();
        Assert.Contains(rows, e => e.Revision == 0 && e.Amount == 150_000m && e.IsReversed);
    }

    [Fact]
    public async Task REV_004_and_RC_004_and_PARTIAL_and_PM_NET_one_million_with_four_hundred_thousand_reversed_leaves_six_hundred_thousand_linked_to_the_original()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(1_000_000m, "BANK-PM");
        var txn = long.Parse(original.ExternalTransactionReference!);
        var owedBefore = h.Owed;

        var asked = await h.ReverseAsync(original, 400_000m);
        Assert.True(asked.IsSuccess, asked.Error);
        Assert.Equal(CorrectionClassification.PartialReversal.ToString(), asked.Data!.Classification);
        Assert.Equal(600_000m, asked.Data.ReplacementAmount);
        Assert.Equal(1_000_000m, asked.Data.OriginalAmount);
        var c = await h.ApproveAndRunAsync(asked.Data.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        // Core banking's adjust: the original undone, 600,000 posted in its place under the correction's own externalId.
        Assert.True(h.Sim.FindTransaction(txn)!.Reversed);
        var replacement = h.Sim.FindTransaction(c.ReplacementCbsTransactionId!.Value)!;
        Assert.Equal(600_000m, replacement.Amount);
        Assert.False(replacement.Reversed);
        Assert.Equal(owedBefore + 400_000m, h.Owed);

        // PM-NET: shown as the original, a linked reversal, and the net; never an edited 600,000 repayment.
        await using var db = h.Ctx();
        var lines = await h.Queries(db).CorrectedRepaymentsAsync(h.FacilityId);
        var line = Assert.Single(lines);
        Assert.Equal(txn, line.OriginalCbsTransactionId);
        Assert.Equal(1_000_000m, line.OriginalAmount);
        Assert.Equal(400_000m, Assert.Single(line.Reversals).Amount);
        Assert.Equal(400_000m, line.ReversedTotal);
        Assert.Equal(600_000m, line.Net);
        // The CRMS's record keeps all three transactions' rows: the original, its compensating row, and the replacement.
        var mirror = await h.MirrorAsync();
        Assert.Contains(mirror, e => e.CbsTransactionId == txn && e.Revision == 0 && e.Amount == 1_000_000m);
        Assert.Contains(mirror, e => e.CbsTransactionId == txn && e.EventType == LoanFinancialEventType.Reversal);
        Assert.Contains(mirror, e => e.CbsTransactionId == replacement.Id && e.Amount == 600_000m);
    }

    [Fact]
    public async Task REV_004_a_second_partial_reversal_counts_against_the_same_original_and_adjusts_what_the_first_left()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(1_000_000m, "BANK-P2");
        var first = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 400_000m)).Data!.Id);

        var second = await h.ReverseAsync(original, 100_000m);
        Assert.True(second.IsSuccess, second.Error);
        Assert.Equal(1, second.Data!.Revision);
        Assert.Equal(400_000m, second.Data.AlreadyReversedAmount);
        Assert.Equal(first.ReplacementCbsTransactionId, second.Data.TargetCbsTransactionId);
        var c = await h.ApproveAndRunAsync(second.Data.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.Equal(500_000m, h.Sim.FindTransaction(c.ReplacementCbsTransactionId!.Value)!.Amount);
        await using var db = h.Ctx();
        var line = Assert.Single(await h.Queries(db).CorrectedRepaymentsAsync(h.FacilityId));
        Assert.Equal(500_000m, line.ReversedTotal);
        Assert.Equal(500_000m, line.Net);
    }

    [Fact]
    public async Task REV_005_and_REV_R006_and_REV_R012_and_DOD_04_a_reversal_above_what_is_left_is_refused_and_nothing_goes_negative()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(200_000m, "BANK-R5");

        var over = await h.ReverseAsync(original, 200_000.01m);
        Assert.False(over.IsSuccess);
        Assert.Contains("can still be reversed", over.Error);

        await h.ApproveAndRunAsync((await h.ReverseAsync(original, 50_000m)).Data!.Id);
        var tooMuch = await h.ReverseAsync(original, 150_000.01m);
        Assert.False(tooMuch.IsSuccess);
        Assert.Contains("Only 150,000.00", tooMuch.Error);
        Assert.Empty((await h.CorrectionsAsync()).Where(x => x.Status == CorrectionStatus.AwaitingApproval));
    }

    [Fact]
    public async Task REV_006_and_REV_R005_and_DOD_05_a_duplicate_reversal_is_applied_once()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(120_000m, "BANK-R6");
        var first = await h.ReverseAsync(original, 120_000m, key: "REV-KEY-1");
        Assert.True(first.IsSuccess, first.Error);

        // The same key again is the same request; a second request while one is pending is refused.
        var again = await h.ReverseAsync(original, 120_000m, key: "REV-KEY-1");
        Assert.Equal(first.Data!.Id, again.Data!.Id);
        var second = await h.ReverseAsync(original, 120_000m, key: "REV-KEY-2");
        Assert.False(second.IsSuccess);
        Assert.Contains("still pending", second.Error);

        await h.ApproveAndRunAsync(first.Data.Id);
        var after = await h.ReverseAsync(original, 1m, key: "REV-KEY-3");
        Assert.False(after.IsSuccess);
        Assert.Equal(1, h.Sim.FindTransaction(long.Parse(original.ExternalTransactionReference!))!.UndoCount);
        Assert.Single(await h.ReversalPostingsAsync());
    }

    [Fact]
    public async Task REV_008_and_REV_R007_and_DOD_06_a_timeout_is_unknown_read_back_safely_and_never_sent_again_under_a_new_identity()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(90_000m, "BANK-R8");
        var txn = long.Parse(original.ExternalTransactionReference!);
        var c = (await h.ReverseAsync(original, 90_000m)).Data!;
        await h.ApproveAsync(c.Id);

        // The undo commits and its answer is lost; the reads after the send are down too (the second read is the one just before sending).
        h.Sim.TimeoutAfterCommit("undo");
        var flaky = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService());
        var reads = 0;
        flaky.AfterRead = () => { if (++reads >= 2) flaky.ReadsDown = true; return Task.CompletedTask; };
        await h.StepAsync(c.Id, flaky);

        var stored = await h.ReadAsync(c.Id);
        Assert.Equal(CorrectionStatus.Executing, stored.Status);
        Assert.Equal(PostingStatus.Unknown, (await h.PostingAsync(stored.PostingInstructionId!.Value)).Status);
        Assert.Contains(stored.AuditTrail, a => a.Action == "Unknown");

        // Further passes never raise a second reversal; the safe inquiry reads core banking back and confirms it.
        await h.StepAsync(c.Id);
        await using (var db = h.Ctx())
            Assert.True((await h.Service(db).ReadBackAsync(c.Id)).IsSuccess);
        stored = await h.ReadAsync(c.Id);
        Assert.Equal(CorrectionStatus.Completed, stored.Status);
        Assert.Single(await h.ReversalPostingsAsync());
        Assert.Equal(1, h.Sim.FindTransaction(txn)!.UndoCount);
    }

    [Fact]
    public async Task REV_009_a_reversal_core_banking_refuses_fails_and_the_original_is_preserved()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(70_000m, "BANK-R9");
        var c = (await h.ReverseAsync(original, 70_000m)).Data!;
        await h.ApproveAsync(c.Id);
        h.Sim.RejectNext("undo", System.Net.HttpStatusCode.BadRequest, "Loan transaction cannot be adjusted on this date.");

        await h.StepAsync(c.Id);

        var stored = await h.ReadAsync(c.Id);
        Assert.Equal(CorrectionStatus.Failed, stored.Status);
        Assert.Null(stored.ActiveSlotKey);
        Assert.Equal(PostingStatus.Confirmed, (await h.PostingAsync(original.Id)).Status);
        Assert.False(h.Sim.FindTransaction(long.Parse(original.ExternalTransactionReference!))!.Reversed);
        // Its slot let go, a new request can be made.
        Assert.True((await h.ReverseAsync(original, 70_000m, key: "AGAIN")).IsSuccess);
    }

    [Fact]
    public async Task REV_010_and_REV_R008_and_DOD_09_a_confirmed_reversal_compensates_the_mirror_exactly_once()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(80_000m, "BANK-R10");
        var txn = long.Parse(original.ExternalTransactionReference!);
        var c = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 80_000m)).Data!.Id);
        // More passes and a full read-back change nothing.
        await h.StepAsync(c.Id);
        await h.M.ReconcileLoanAsync();
        await h.M.ReconcileLoanAsync();

        var rows = (await h.MirrorAsync()).Where(e => e.CbsTransactionId == txn).ToList();
        Assert.Single(rows, e => e.EventType == LoanFinancialEventType.Reversal);
        Assert.Equal(0m, rows.Sum(e => e.Amount));
    }

    [Fact]
    public async Task REV_012_and_TYPE_CASH_a_cash_repayment_reversal_restores_the_balance_and_keeps_the_bank_reference()
    {
        var h = await CorrectionHarness.StartAsync();
        var owedAtStart = h.Owed;
        var original = await h.CashRepaymentAsync(250_000m, "BANK-LINE-0042");
        Assert.Equal(owedAtStart - 250_000m, h.Owed);

        var c = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 250_000m, reason: CorrectionReasonCode.BankChargeback)).Data!.Id);

        Assert.Equal(owedAtStart, h.Owed);
        var kept = await h.PostingAsync(original.Id);
        Assert.Equal("BANK-LINE-0042", kept.SourceTransactionId);
        Assert.Equal(CorrectionReasonCode.BankChargeback, c.ReasonCode);
    }

    [Fact]
    public async Task REV_014_and_TYPE_MIXED_reversing_the_cash_component_of_a_mixed_repayment_leaves_the_grain_component()
    {
        var h = await CorrectionHarness.StartAsync();
        var cash = await h.P.PostAsync(FinancialTransactionType.MixedRepayment, 100_000m, ApprovalActionType.ManualCollectionMatch, "MIX-1-CASH",
            PostingComponent.Cash, "MIX-1");
        var grain = await h.P.PostAsync(FinancialTransactionType.MixedRepayment, 200_000m, ApprovalActionType.GrainOffset, "MIX-1-GRAIN",
            PostingComponent.Grain, "MIX-1");

        var partial = await h.ReverseAsync(cash, 40_000m);
        Assert.True(partial.IsSuccess, partial.Error);
        var c = await h.ApproveAndRunAsync(partial.Data!.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.Contains(c.AuditTrail, a => a.Action == "MixedComponent");
        Assert.Equal(PostingStatus.Confirmed, (await h.PostingAsync(grain.Id)).Status);
        Assert.False(h.Sim.FindTransaction(long.Parse(grain.ExternalTransactionReference!))!.Reversed);
        Assert.Equal(60_000m, h.Sim.FindTransaction(c.ReplacementCbsTransactionId!.Value)!.Amount);
        // A grain component is reversed whole: its tonnes cannot be split.
        var grainPartial = await h.ReverseAsync(grain, 50_000m);
        Assert.False(grainPartial.IsSuccess);
        Assert.Contains("reversed whole", grainPartial.Error);
    }

    [Fact]
    public async Task REV_017_and_PERM_COR_the_requester_cannot_approve_their_own_reversal()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(60_000m, "BANK-R17");
        var c = (await h.ReverseAsync(original, 60_000m)).Data!;
        h.Approvals.Roles[CorrectionHarness.Requester] = [Domain.Constants.Roles.FinancialControlMaker, Domain.Constants.Roles.InternalControlMaker];

        var own = await h.Approvals.DecideAsync(c.ApprovalRequestId!.Value, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend,
            CorrectionHarness.Requester);

        Assert.False(own.IsSuccess);
        Assert.Equal(CorrectionStatus.AwaitingApproval, await h.StepAsync(c.Id));
    }

    [Fact]
    public async Task REV_018_and_PERM_COR_an_unauthorised_officer_and_an_administrator_cannot_ask_for_a_reversal()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(60_000m, "BANK-R18");

        var officer = await h.ReverseAsync(original, 60_000m, by: ApprovalHarness.Outsider);
        var admin = await h.ReverseAsync(original, 60_000m, by: ApprovalHarness.Admin);

        Assert.False(officer.IsSuccess);
        Assert.False(admin.IsSuccess);
        Assert.Contains("Only Financial Control", admin.Error);
        Assert.Empty(await h.CorrectionsAsync());
    }

    [Fact]
    public async Task REV_019_a_reversal_naming_the_wrong_borrower_is_refused()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(60_000m, "BANK-R19");

        var r = await h.ReverseAsync(original, 60_000m, borrower: "FAC-OTHER");

        Assert.False(r.IsSuccess);
        Assert.Contains("legal borrower", r.Error);
    }

    [Fact]
    public async Task REV_020_and_BELONGS_a_reversal_on_the_wrong_facility_or_of_a_transaction_not_on_the_loan_is_refused()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(60_000m, "BANK-R20");

        var wrongFacility = await h.ReverseAsync(original, 60_000m, facilityId: h.P.OtherFacilityId);
        Assert.False(wrongFacility.IsSuccess);

        // A core banking transaction on another loan: core banking would undo it, the CRMS refuses.
        var otherClient = h.Sim.AddClient("Someone Else Ltd");
        var otherLoan = h.Sim.CreateLoan(otherClient.Id, 77, 1_000_000m, 3, 1, 12m, PostingHarness.Disbursed, PostingHarness.Disbursed, "OTHER-LOAN", null, false).Value!;
        h.Sim.Approve(otherLoan.Id, PostingHarness.Disbursed, null);
        h.Sim.Disburse(otherLoan.Id, PostingHarness.Disbursed, null, toSavings: false);
        var foreign = h.Sim.Repay(otherLoan.Id, h.Sim.Today, 10_000m, "OTHER-REPAY").Value!;
        var notOurs = await h.ReverseAsync(original, 10_000m, cbsTransactionId: foreign.Id, byInstruction: false);
        Assert.False(notOurs.IsSuccess);
        Assert.Contains("not in the CRMS's record", notOurs.Error);
        Assert.False(h.Sim.FindTransaction(foreign.Id)!.Reversed);
    }

    [Fact]
    public async Task REV_025_and_DOD_12_a_correction_never_crosses_programmes()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(60_000m, "BANK-R25");

        var r = await h.ReverseAsync(original, 60_000m, programme: "NAMP");

        Assert.False(r.IsSuccess);
        Assert.Contains("never crosses programmes", r.Error);
    }

    [Fact]
    public async Task FINANCIAL_REVERSAL_ENABLED_off_refuses_every_request_and_holds_an_approved_one()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(60_000m, "BANK-OFF");
        var c = (await h.ReverseAsync(original, 60_000m)).Data!;
        await h.ApproveAsync(c.Id);
        h.Switches.On.Remove(FinancialSwitchNames.FinancialReversalEnabled);

        Assert.Equal(CorrectionStatus.OnHold, await h.StepAsync(c.Id));
        Assert.False((await h.ReverseAsync(original, 1m, key: "OFF-2")).IsSuccess);
        Assert.False(h.Sim.FindTransaction(long.Parse(original.ExternalTransactionReference!))!.Reversed);
        h.Switches.On[FinancialSwitchNames.FinancialReversalEnabled] = null;
        await h.StepAsync(c.Id);
        await h.StepAsync(c.Id);
        Assert.Equal(CorrectionStatus.Completed, (await h.ReadAsync(c.Id)).Status);
    }

    [Fact]
    public async Task REV_023_a_restarted_worker_finds_the_reversal_it_raised_and_never_raises_a_second()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(55_000m, "BANK-R23");
        var c = (await h.ReverseAsync(original, 55_000m)).Data!;
        await h.ApproveAsync(c.Id);
        await h.StepAsync(c.Id);
        // A crash after the instruction was raised but before the correction recorded it: the instruction exists, unlinked.
        var approved = await h.ReadAsync(c.Id);
        var approval = await h.Approvals.ReadAsync(approved.ApprovalRequestId!.Value);
        await using (var db = h.Ctx())
        {
            var orchestrator = h.Orchestrator(db);
            var draft = new PostingInstructionDraft(FinancialTransactionType.RepaymentReversal, PostingSourceSystem.Crms, approved.Reference, h.FacilityId,
                h.FacilityReference, PostingHarness.Programme.ToUpperInvariant(), null, 55_000m, "NGN", h.Sim.Today, approval.Id, approval.Version,
                ReversesInstructionId: original.Id, ReversesCbsTransactionId: approved.TargetCbsTransactionId);
            Assert.True((await orchestrator.SubmitAsync(draft, CorrectionHarness.Requester, "x")).IsSuccess);
        }

        await h.StepAsync(c.Id);
        await h.StepAsync(c.Id);

        Assert.Single(await h.ReversalPostingsAsync());
        Assert.Equal(CorrectionStatus.Completed, (await h.ReadAsync(c.Id)).Status);
        Assert.Equal(1, h.Sim.FindTransaction(approved.TargetCbsTransactionId!.Value)!.UndoCount);
    }

    [Fact]
    public async Task REV_024_and_PT_REVVER_corrections_carry_their_revision_and_portal_updates_are_versioned_in_order()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(1_000_000m, "BANK-R24");
        await h.M.ReconcileLoanAsync();
        var first = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 400_000m)).Data!.Id);
        await h.M.ReconcileLoanAsync();

        var events = await h.PortalEventsAsync();
        var repayments = events.Where(e => e.Family == ServicingPortalEventFamily.Repayment).OrderBy(e => e.FamilyVersion).ToList();
        var confirmed = repayments.First(e => e.EventType == Domain.Enums.RhshfCallbackEventType.RepaymentConfirmed);
        var reversed = Assert.Single(repayments, e => e.EventType == Domain.Enums.RhshfCallbackEventType.RepaymentReversed);
        Assert.True(reversed.FamilyVersion > confirmed.FamilyVersion);
        Assert.Contains("\"correction\"", reversed.PayloadJson);
        Assert.Contains(first.Reference, reversed.PayloadJson);
        Assert.Contains("\"revision\":0", reversed.PayloadJson);
        Assert.Contains("\"netAmount\":600000", reversed.PayloadJson);
        // The replacement's confirmation names the same correction and comes after the reversal.
        var replacement = Assert.Single(repayments, e => e.EventType == Domain.Enums.RhshfCallbackEventType.RepaymentConfirmed && e.PayloadJson.Contains(first.Reference));
        Assert.True(replacement.FamilyVersion > confirmed.FamilyVersion);
        // A late, older read-back never moves a confirmed correction back.
        await h.StepAsync(first.Id);
        Assert.Equal(CorrectionStatus.Completed, (await h.ReadAsync(first.Id)).Status);
    }

    [Fact]
    public async Task REV_026_and_REV_030_the_history_replays_and_every_step_is_traced_from_request_to_reconciliation()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(500_000m, "BANK-R26");
        var c = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 200_000m)).Data!.Id);

        // REV-030: the correction's own trail, the approval's decisions and the posting's trail, end to end.
        var actions = c.AuditTrail.OrderBy(a => a.Sequence).Select(a => a.NewValue ?? a.Action).ToList();
        Assert.Equal("Requested", c.AuditTrail.OrderBy(a => a.Sequence).First().NewValue);
        Assert.Contains(nameof(CorrectionStatus.AwaitingApproval), actions);
        Assert.Contains(nameof(CorrectionStatus.Approved), actions);
        Assert.Contains(nameof(CorrectionStatus.Executing), actions);
        Assert.Contains(nameof(CorrectionStatus.ReconciliationPending), actions);
        Assert.Contains(nameof(CorrectionStatus.Completed), actions);
        var approval = await h.Approvals.ReadAsync(c.ApprovalRequestId!.Value);
        Assert.Equal(4, approval.Decisions.Count);
        Assert.All(approval.Decisions, d => Assert.NotEqual(CorrectionHarness.Requester, d.DeciderUserId));
        var posting = await h.PostingAsync(c.PostingInstructionId!.Value);
        Assert.Contains(posting.AuditTrail, a => a.NewValue == nameof(PostingStatus.Confirmed));
        Assert.Equal(c.CorrelationId.Length > 0, true);

        // REV-026: replayed from the stored records alone, the history gives the same figures as core banking.
        await using var db = h.Ctx();
        var line = Assert.Single(await h.Queries(db).CorrectedRepaymentsAsync(h.FacilityId));
        var cbsNet = h.Sim.TransactionsOf(h.P.Loan.Id).Where(t => !t.Reversed && (t.Id == c.RootCbsTransactionId || t.Id == c.ReplacementCbsTransactionId))
            .Sum(t => t.Amount);
        Assert.Equal(cbsNet, line.Net);
        var mirrorNet = (await h.MirrorAsync()).Where(e => e.CbsTransactionId == c.RootCbsTransactionId || e.CbsTransactionId == c.ReplacementCbsTransactionId)
            .Sum(e => e.Amount);
        Assert.Equal(cbsNet, mirrorNet);
    }

    [Fact]
    public async Task REV_027_and_DOD_08_after_a_reversal_the_loan_reconciles_with_core_banking_with_no_unexplained_difference()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(300_000m, "BANK-R27");
        await h.ApproveAndRunAsync((await h.ReverseAsync(original, 120_000m)).Data!.Id);

        var counts = await h.M.ReconcileLoanAsync();

        Assert.True(counts.Clean);
        Assert.DoesNotContain(await h.ExceptionsAsync(), x => x.Status == ServicingExceptionStatus.Open);
    }

    [Fact]
    public async Task REV_028_and_REV_R009_the_reversal_and_its_replacement_balance_in_the_gl()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(1_000_000m, "BANK-R28");
        var c = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 400_000m)).Data!.Id);

        var posting = await h.PostingAsync(c.PostingInstructionId!.Value);
        Assert.Equal(PostingGlStatus.Confirmed, posting.GlStatus);
        await using var db = h.Ctx();
        var gl = await db.GlPostingReconciliations.AsNoTracking().Where(g => g.FacilityId == h.FacilityId).ToListAsync();
        Assert.Contains(gl, g => g.CbsTransactionId == c.RootCbsTransactionId && g.Kind == GlEntryKind.Reversal && g.Status == GlReconciliationStatus.Matched);
        Assert.Contains(gl, g => g.CbsTransactionId == c.ReplacementCbsTransactionId && g.Kind == GlEntryKind.Original && g.Status == GlReconciliationStatus.Matched);
        var journal = h.Sim.JournalEntries(h.P.Loan.Id).Where(j => j.LoanTransactionId == c.RootCbsTransactionId || j.LoanTransactionId == c.ReplacementCbsTransactionId).ToList();
        Assert.Equal(journal.Where(j => j.Debit).Sum(j => j.Amount), journal.Where(j => !j.Debit).Sum(j => j.Amount));
    }

    [Fact]
    public async Task REV_029_a_reversal_on_a_settled_facility_reopens_it_under_control()
    {
        var h = await CorrectionHarness.StartAsync(principal: 300_000m);
        var settle = await h.P.PostAsync(FinancialTransactionType.FinalSettlement, h.Owed, ApprovalActionType.ManualCollectionMatch, "SETTLE-1");
        await h.M.ReconcileLoanAsync();
        Assert.Equal(CreditFacilityStatus.Settled, (await h.M.FacilityAsync()).Status);

        var c = await h.ApproveAndRunAsync((await h.ReverseAsync(settle, settle.Amount, reason: CorrectionReasonCode.BankChargeback)).Data!.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.Equal(CreditFacilityStatus.Active, (await h.M.FacilityAsync()).Status);
        Assert.Contains(c.AuditTrail, a => a.Action == "FacilityReopened");
        Assert.True(h.Owed > 0);
    }

    [Fact]
    public async Task REV_015_and_TYPE_INT_an_interest_correction_is_an_approved_adjustment_and_the_interest_posting_is_not_rewritten()
    {
        var h = await CorrectionHarness.StartAsync();
        // Core banking accrues interest itself (FT-005); the CRMS consumes it as its own record of that interest posting.
        var accrual = h.Sim.Accrue(h.P.Loan.Id, h.Sim.Today, 20_000m).Value!;
        await using (var db = h.Ctx())
            Assert.True(await h.Orchestrator(db).ConsumeCoreBankingPostingsAsync((await new CreditFacilityRepository(db).GetByIdAsync(h.FacilityId))!) > 0);
        FinancialPostingInstruction interest;
        await using (var db = h.Ctx())
            interest = await db.FinancialPostingInstructions.AsNoTracking().SingleAsync(i => i.TransactionType == FinancialTransactionType.InterestPosting
                && i.ExternalTransactionReference == accrual.Id.ToString());
        var txn = accrual.Id;
        var owedBefore = h.Owed;

        Application.Common.ApplicationResult<CorrectionDto> asked;
        await using (var db = h.Ctx())
            asked = await h.Service(db).RequestAdjustmentAsync(new RequestAdjustmentCorrectionCommand(h.FacilityId, CorrectionKind.InterestCorrection,
                interest.Reference, 5_000m, CorrectionReasonCode.InterestError, "Interest charged at the wrong rate for September", CorrectionHarness.Evidence(),
                CorrectionHarness.Requester, CorrectionHarness.RequesterName));
        Assert.True(asked.IsSuccess, asked.Error);
        Assert.Equal(ApprovalActionType.Adjustment, (await h.Approvals.ReadAsync(asked.Data!.ApprovalRequestId!.Value)).ActionType);
        var c = await h.ApproveAndRunAsync(asked.Data.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        var posting = await h.PostingAsync(c.PostingInstructionId!.Value);
        Assert.Equal(FinancialTransactionType.FinancialAdjustment, posting.TransactionType);
        Assert.Equal(owedBefore - 5_000m, h.Owed);
        Assert.False(h.Sim.FindTransaction(txn)!.Reversed);
        // The same interest is never compensated twice.
        await using (var db = h.Ctx())
            Assert.False((await h.Service(db).RequestAdjustmentAsync(new RequestAdjustmentCorrectionCommand(h.FacilityId, CorrectionKind.InterestCorrection,
                interest.Reference, 1_000m, CorrectionReasonCode.InterestError, "again", CorrectionHarness.Evidence(), CorrectionHarness.Requester,
                CorrectionHarness.RequesterName))).IsSuccess);
    }

    [Fact]
    public async Task REV_016_and_TYPE_INT_a_charge_correction_is_an_approved_adjustment_of_a_confirmed_charge()
    {
        var h = await CorrectionHarness.StartAsync();
        var charge = await h.P.PostAsync(FinancialTransactionType.Charge, 15_000m, ApprovalActionType.Adjustment, "CHG-1");
        Assert.Equal(PostingStatus.Confirmed, charge.Status);
        var owedBefore = h.Owed;

        Application.Common.ApplicationResult<CorrectionDto> asked;
        await using (var db = h.Ctx())
            asked = await h.Service(db).RequestAdjustmentAsync(new RequestAdjustmentCorrectionCommand(h.FacilityId, CorrectionKind.ChargeCorrection,
                charge.Reference, 15_000m, CorrectionReasonCode.DuplicateCharge, "The same fee was added twice", CorrectionHarness.Evidence(),
                CorrectionHarness.Requester, CorrectionHarness.RequesterName));
        Assert.True(asked.IsSuccess, asked.Error);
        var c = await h.ApproveAndRunAsync(asked.Data!.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.Equal(owedBefore - 15_000m, h.Owed);
        Assert.Equal(PostingStatus.Confirmed, (await h.PostingAsync(charge.Id)).Status);
        // An interest correction cannot be raised against a charge.
        await using (var db = h.Ctx())
            Assert.False((await h.Service(db).RequestAdjustmentAsync(new RequestAdjustmentCorrectionCommand(h.FacilityId, CorrectionKind.InterestCorrection,
                charge.Reference, 1_000m, CorrectionReasonCode.InterestError, "wrong kind", CorrectionHarness.Evidence(), CorrectionHarness.Requester,
                CorrectionHarness.RequesterName))).IsSuccess);
    }

    [Fact]
    public async Task REV_011_a_missing_gl_journal_holds_the_reversal_in_reconciliation_until_it_appears()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(75_000m, "BANK-R11");
        var c = (await h.ReverseAsync(original, 75_000m)).Data!;
        await h.ApproveAsync(c.Id);
        h.Sim.JournalEntryDelay = TimeSpan.FromHours(30);
        await h.StepAsync(c.Id);
        await h.StepAsync(c.Id);
        Assert.Equal(CorrectionStatus.ReconciliationPending, (await h.ReadAsync(c.Id)).Status);

        h.Clock.Now = h.Clock.Now.AddHours(25);
        await using (var db = h.Ctx())
            await h.Orchestrator(db).ReconcileAsync((await h.ReadAsync(c.Id)).PostingInstructionId!.Value);
        await h.StepAsync(c.Id);
        var held = await h.PostingAsync((await h.ReadAsync(c.Id)).PostingInstructionId!.Value);
        Assert.Equal(PostingReconciliationStatus.Hold, held.ReconciliationStatus);
        Assert.Equal(CorrectionStatus.ReconciliationPending, (await h.ReadAsync(c.Id)).Status);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingGlEntryMissing && x.Status == ServicingExceptionStatus.Open);

        h.Clock.Now = h.Clock.Now.AddHours(6);
        await using (var db = h.Ctx())
            await h.Orchestrator(db).ReconcileAsync(held.Id);
        await h.StepAsync(c.Id);
        Assert.Equal(CorrectionStatus.Completed, (await h.ReadAsync(c.Id)).Status);
    }

    [Fact]
    public async Task INV_05_and_AC_06_no_correction_moves_money_without_its_approval_and_none_is_ever_deleted()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(65_000m, "BANK-AC");
        var c = (await h.ReverseAsync(original, 65_000m)).Data!;
        // Rejected at the IC checker: nothing is sent, the correction and its approval stay as history.
        Assert.True((await h.Approvals.DecideAsync(c.ApprovalRequestId!.Value, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend,
            ApprovalHarness.IcMaker)).IsSuccess);
        Assert.True((await h.Approvals.DecideAsync(c.ApprovalRequestId!.Value, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Reject,
            ApprovalHarness.IcChecker)).IsSuccess);

        Assert.Equal(CorrectionStatus.Rejected, await h.StepAsync(c.Id));
        Assert.Empty(await h.ReversalPostingsAsync());
        Assert.False(h.Sim.FindTransaction(long.Parse(original.ExternalTransactionReference!))!.Reversed);
        Assert.Single(await h.CorrectionsAsync());
    }
}
