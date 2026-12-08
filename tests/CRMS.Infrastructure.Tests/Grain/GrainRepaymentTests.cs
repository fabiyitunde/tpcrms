using CRMS.Application.Approvals;
using CRMS.Application.Grain;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Commodity;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Grain;

/// <summary>
/// CRMS-LR-009 (CRMSQA#13): grain repayment approval and posting orchestration, as a delta on the CRMS-LR-007 grain offset
/// (one allocation model, one reservation ledger, one posting orchestrator, one approval engine). Each test is named after
/// the register rows it proves: the CRMS's two-person money approval carrying the e-WR and valuation fingerprints, the check
/// just before posting, posting as a repayment with the GMP offset payment type under the allocation's own externalId, the
/// read-back, the REPAYMENT_CONFIRMED and REPAYMENT_REVERSED updates, cancellation and reversal. Core banking is the
/// simulator throughout: nothing reaches the sandbox.
/// </summary>
public class GrainRepaymentTests
{
    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>Reserved, sent for approval by <paramref name="by"/> and approved by FC maker and FC checker; not yet worked.</summary>
    private static async Task<GrainAllocation> ApprovedAsync(GrainHarness h, string id, decimal quantityMt = 10m, Guid? by = null,
        string batch = "GMP-B1", decimal accepted = 30m)
    {
        var answer = await h.AnswerAsync(h.Message(id, quantityMt: quantityMt, batch: batch, accepted: accepted));
        Assert.Equal("RESERVED", answer.Status);
        var a = await h.AllocationAsync(id);
        var sent = await h.SendForApprovalAsync(a.Id, by);
        Assert.True(sent.Ok, sent.Message);
        a = await h.AllocationAsync(id);
        await h.Approvals.ApproveAllAsync(a.ApprovalRequestId!.Value);
        return await h.AllocationAsync(id);
    }

    /// <summary>The worker's first half of a turn: the approval is seen complete and the allocation marked approved, nothing raised yet.</summary>
    private static async Task<GrainAllocation> MarkApprovedAsync(GrainHarness h, string id)
    {
        await using (var db = h.Ctx())
        {
            var repo = new GrainAllocationRepository(db);
            var a = (await repo.GetByPortalIdAsync(id))!;
            a.Approved(GrainOffsetService.Actor, h.Clock.Now);
            Assert.True(await repo.TrySaveAsync());
        }
        return await h.AllocationAsync(id);
    }

    private static async Task<int> InstructionsForAsync(GrainHarness h, string id)
    {
        await using var db = h.Ctx();
        return await db.FinancialPostingInstructions.CountAsync(i => i.SourceTransactionId == id);
    }

    private static async Task<GrainRepaymentHistoryDto> HistoryAsync(GrainHarness h, Guid allocationId)
    {
        await using var db = h.Ctx();
        var r = await new GetGrainRepaymentHistoryHandler(new GrainAllocationRepository(db), h.Approvals.Repo(db), new FinancialPostingRepository(db),
            new RepaymentReservationRepository(db), new LoanServicingRepository(db), h.Approvals.RoleRepo())
            .Handle(new GetGrainRepaymentHistoryQuery(allocationId, ApprovalHarness.Auditor));
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    private static async Task<GrainPostingGateVerdict> GateAsync(GrainHarness h, string id, IFineractDirectService? cbs = null)
    {
        await using var db = h.Ctx();
        var a = await new GrainAllocationRepository(db).GetByPortalIdAsync(id);
        return await h.Gate(db, cbs).CheckAsync(a!);
    }

    private static async Task SetFacilityAsync(GrainHarness h, string property, object value)
    {
        await using var db = h.Ctx();
        var f = await db.CreditFacilities.SingleAsync(x => x.Id == h.FacilityId);
        db.Entry(f).Property(property).CurrentValue = value;
        await db.SaveChangesAsync();
    }

    /// <summary>A teller repayment core banking takes on its own, outside the CRMS: the loan owes less than when it was approved.</summary>
    private static async Task TellerRepaysAsync(GrainHarness h, decimal amount) =>
        Assert.Equal(FineractWriteOutcome.Committed, (await h.Sim.CreateFineractDirectService().PostLoanTransactionAsync(new FineractLoanTransactionRequest(
            h.M.P.Loan.Id, "repayment", DateOnly.FromDateTime(h.Clock.Now), amount, $"TELLER-{Guid.NewGuid():N}"[..20], null, "Teller"))).Outcome);

    // ── Stage A and B: the proposal and the two-person money approval ────────────────────────────

    [Fact]
    public async Task GR_001_and_GR_MAKER_and_GR_ELIG_and_DOD_01_a_valid_grain_repayment_gives_one_proposal_carrying_its_money_facts()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;
        await h.AnswerAsync(h.Message("GR-001", quantityMt: 10m, perMt: 100_000m));
        var a = await h.AllocationAsync("GR-001");

        var sent = await h.SendForApprovalAsync(a.Id);

        Assert.True(sent.Ok, sent.Message);
        a = await h.AllocationAsync("GR-001");
        Assert.Equal(GrainAllocationStatus.AwaitingApproval, a.Status);
        var r = await h.Approvals.ReadAsync(a.ApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.GrainOffset, r.ActionType);
        Assert.Equal(1_000_000m, r.Amount);
        Assert.Equal(h.FacilityId, r.FacilityId);
        Assert.Equal([ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker], r.RequiredStages);
        // The approvers sign the money facts: amount, tonnes, reservation, externalId (and the e-WR fingerprints when linked).
        var facts = Assert.Single(r.ActiveEvidence(), e => e.EvidenceType == GrainOffsetMoneyFacts.EvidenceType);
        Assert.Equal(GrainOffsetMoneyFacts.Hash(a), facts.Sha256);
        Assert.Contains(r.ActiveEvidence(), e => e.EvidenceType == GrainOffsetService.PortalEvidenceType);
        var json = System.Text.Encoding.UTF8.GetString(GrainOffsetMoneyFacts.Bytes(a));
        Assert.Contains(a.PostingExternalId, json);
        Assert.Contains(a.ReservationId!.Value.ToString("N"), json);
        // A proposal is not a repayment: nothing reaches core banking and the loan owes what it did.
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(owed, h.Owed);
        Assert.Equal(GrainRepaymentState.PendingCheckerApproval, GrainRepaymentStates.Of(a));
    }

    [Fact]
    public async Task GR_CHECKER_and_GR_010_and_DOD_04_and_GR_SEC_the_maker_cannot_approve_their_own_offset_and_no_administrator_bypasses_it()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GR-010"));
        var a = await h.AllocationAsync("GR-010");
        // The FC maker raises it, so the FC maker cannot also be its maker stage.
        Assert.True((await h.SendForApprovalAsync(a.Id, ApprovalHarness.FcMaker)).Ok);
        a = await h.AllocationAsync("GR-010");
        var id = a.ApprovalRequestId!.Value;

        Assert.False((await h.Approvals.DecideAsync(id, ApprovalStage.FinancialControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.FcMaker)).IsSuccess);
        Assert.False((await h.Approvals.DecideAsync(id, ApprovalStage.FinancialControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Admin)).IsSuccess);
        await h.TurnAsync();

        Assert.Equal(GrainAllocationStatus.AwaitingApproval, (await h.AllocationAsync("GR-010")).Status);
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(0, await InstructionsForAsync(h, "GR-010"));
    }

    [Fact]
    public async Task GR_012_a_duplicate_proposal_or_message_creates_no_second_economic_obligation()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GR-012"));
        await h.AnswerAsync(h.Message("GR-012"));
        var a = await h.AllocationAsync("GR-012");
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        var again = await h.SendForApprovalAsync(a.Id);
        Assert.False(again.Ok); // already with the approvers: not a second proposal

        a = await h.AllocationAsync("GR-012");
        await h.Approvals.ApproveAllAsync(a.ApprovalRequestId!.Value);
        await h.TurnAsync();
        await h.TurnAsync();

        Assert.Single(await h.ReservationsAsync());
        Assert.Equal(1, await InstructionsForAsync(h, "GR-012"));
        Assert.Single(h.CbsRepayments());
        await using var db = h.Ctx();
        Assert.Equal(1, await db.ApprovalRequests.CountAsync(r => r.SourceTransactionId == "GR-012" && r.ActionType == ApprovalActionType.GrainOffset));
    }

    // ── Posting: the orchestrator, the GMP offset payment type, the allocation's own externalId ─────

    [Fact]
    public async Task GR_INSTR_and_GR_015_and_DOD_05_an_approved_offset_posts_once_as_a_GMP_offset_repayment_under_its_allocation_externalId_and_reconciles()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;
        var a = await ApprovedAsync(h, "GR-015", 5m);
        await h.TurnAsync();

        a = await h.AllocationAsync("GR-015");
        Assert.True(a.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled, a.Status + " " + a.StatusReason);
        var tx = Assert.Single(h.CbsRepayments());
        Assert.Equal(SimPaymentType.GmpOffset.Id, tx.PaymentType?.Id);
        Assert.Equal(500_000m, tx.Amount);
        Assert.Equal(owed - 500_000m, h.Owed);
        // The posting instruction is durable, names the exact approval version and carries the allocation's externalId.
        var i = await h.PostingAsync(a.PostingInstructionId!.Value);
        Assert.Equal(GrainAllocation.ExternalIdFor(a.Id), i.IdempotencyKey);
        Assert.Equal(a.PostingExternalId, tx.ExternalId);
        Assert.Equal(a.ApprovalRequestId, i.ApprovalRequestId);
        Assert.Equal(FinancialTransactionType.GrainOffset, i.TransactionType);
        Assert.Equal(a.Id, GrainAllocation.AllocationIdFromExternalId(i.IdempotencyKey));
        // GR-015: core banking's success starts the reconciliation (GL check and mirror), and the allocation follows it.
        Assert.NotEqual(PostingGlStatus.NotChecked, i.GlStatus);
        await h.M.ReconcileLoanAsync();
        await h.TurnAsync();
        Assert.Equal(GrainAllocationStatus.Reconciled, (await h.AllocationAsync("GR-015")).Status);
        Assert.Equal(PostingReconciliationStatus.Reconciled, (await h.PostingAsync(a.PostingInstructionId!.Value)).ReconciliationStatus);
    }

    [Fact]
    public void GR_IDEM_the_allocation_externalId_is_fixed_valid_and_maps_back_to_its_allocation()
    {
        var id = Guid.NewGuid();
        var key = GrainAllocation.ExternalIdFor(id);
        Assert.True(FinancialPostingInstruction.IsValidExternalId(key));
        Assert.True(key.Length <= FinancialPostingInstruction.MaxKeyLength);
        Assert.Equal(id, GrainAllocation.AllocationIdFromExternalId(key));
        Assert.Null(GrainAllocation.AllocationIdFromExternalId(FinancialPostingInstruction.NewKey(id)));
        Assert.False(FinancialPostingInstruction.IsValidExternalId("GO-" + id));
        Assert.False(FinancialPostingInstruction.IsValidExternalId("CRMS-" + new string('a', 60)));
        var bad = FinancialPostingInstruction.Create(new PostingInstructionDraft(FinancialTransactionType.GrainOffset, PostingSourceSystem.RhshfPortal, "X",
            Guid.NewGuid(), "F", "RHSHF", "FAC", 1m, "NGN", new DateOnly(2026, 12, 7), Guid.NewGuid(), 1, ExternalId: "not valid"), Guid.Empty, "t", DateTime.UtcNow);
        Assert.True(bad.IsFailure);
    }

    [Fact]
    public async Task GR_013_and_DOD_11_two_workers_posting_the_same_approved_offset_at_once_give_one_effective_posting()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-013", 5m);

        // Two workers load the same approved allocation and both raise its posting before either saves.
        await using (var db1 = h.Ctx())
        await using (var db2 = h.Ctx())
        {
            var s1 = h.Service(db1);
            var s2 = h.Service(db2);
            var a1 = (await new GrainAllocationRepository(db1).GetByPortalIdAsync("GR-013"))!;
            var a2 = (await new GrainAllocationRepository(db2).GetByPortalIdAsync("GR-013"))!;
            await s1.StepAsync(a1, default);
            await s2.StepAsync(a2, default);
            var saved1 = await new GrainAllocationRepository(db1).TrySaveAsync();
            var saved2 = await new GrainAllocationRepository(db2).TrySaveAsync();
            // Whichever saves second writes nothing: the reservation it ties is already tied, and the allocation's token moved on.
            Assert.True(saved1);
            _ = saved2;
        }
        await h.TurnAsync();
        await h.TurnAsync();

        Assert.Equal(1, await InstructionsForAsync(h, "GR-013"));
        Assert.Single(h.CbsRepayments());
        var done = await h.AllocationAsync("GR-013");
        Assert.True(done.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled);
        // (Which of the two allocation writes lands, atomically with its audit, is the database's: proved on MySQL in GrainOffsetRealDbTests.)
    }

    [Fact]
    public async Task GR_019_and_GR_IDEM_a_worker_cut_off_after_raising_the_posting_is_recovered_by_the_next_one_without_a_second_posting()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-019", 5m);
        var a = await MarkApprovedAsync(h, "GR-019");
        // The first worker raised the instruction (and claimed the approval) and died before saving the allocation.
        await using (var db = h.Ctx())
        {
            var f = (await new CreditFacilityRepository(db).GetByIdAsync(h.FacilityId))!;
            var r = (await h.Approvals.Repo(db).GetRequestAsync(a.ApprovalRequestId!.Value))!;
            var raised = await h.M.Orchestrator(db).SubmitAsync(GrainOffsetService.DraftFor(a, f, r, h.Clock.Now), Guid.Empty, GrainOffsetService.Actor);
            Assert.True(raised.IsSuccess, raised.Error);
        }
        Assert.Equal(GrainAllocationStatus.Approved, (await h.AllocationAsync("GR-019")).Status);

        // The approval is used by that instruction; the check before posting still passes for the allocation's own key.
        Assert.True((await GateAsync(h, "GR-019")).IsReady, (await GateAsync(h, "GR-019")).Reason);
        await h.TurnAsync();
        await h.TurnAsync();

        Assert.Equal(1, await InstructionsForAsync(h, "GR-019"));
        Assert.Single(h.CbsRepayments());
        a = await h.AllocationAsync("GR-019");
        Assert.True(a.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled);
        Assert.Equal(GrainAllocation.ExternalIdFor(a.Id), (await h.PostingAsync(a.PostingInstructionId!.Value)).IdempotencyKey);
    }

    // ── Stage C: the check just before posting ──────────────────────────────────────────────────

    [Fact]
    public async Task GR_REVAL_and_GR_004_a_loan_settled_after_approval_holds_the_offset_and_nothing_is_posted()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-004");
        await SetFacilityAsync(h, nameof(CreditFacility.Status), CreditFacilityStatus.Settled);

        await h.TurnAsync();

        var a = await h.AllocationAsync("GR-004");
        Assert.Equal(GrainAllocationStatus.Approved, a.Status);
        Assert.Equal(GrainHoldReason.PostingGate, a.HoldReason);
        Assert.Contains("Settled", a.StatusReason);
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(0, await InstructionsForAsync(h, "GR-004"));
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpPostingGateBlocked && x.Status == ServicingExceptionStatus.Open);
        Assert.Equal(GrainRepaymentState.ReconciliationHold, GrainRepaymentStates.Of(a));
        // The room stays reserved for it while it is held: nothing else can take it, and nothing is released on its own.
        Assert.Equal(RepaymentReservationStatus.Active, Assert.Single(await h.ReservationsAsync()).Status);
    }

    [Fact]
    public async Task GR_004_wrong_facility_is_refused_at_intake()
    {
        var h = await GrainHarness.StartAsync();
        var refused = await h.AnswerAsync(h.Message("GR-004-WRONG", facilityReference: "RHS-NOT-THIS-ONE"));
        Assert.Equal("REJECTED", refused.Outcome);
        Assert.Equal("WRONG_FACILITY", refused.ReasonCode);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task GR_003_and_GR_024_and_DOD_10_an_offset_whose_loan_is_found_to_be_another_FACs_before_posting_is_held_and_never_posted()
    {
        var h = await GrainHarness.StartAsync();
        // At intake another FAC's loan is answered as not found (cross-FAC refused).
        var other = await h.AnswerAsync(h.Message("GR-003-X", fac: "FAC-2"));
        Assert.Equal("REJECTED", other.Outcome);
        Assert.Equal("FACILITY_NOT_FOUND", other.ReasonCode);

        // And again just before posting: the loan's borrower is no longer the allocation's FAC.
        await ApprovedAsync(h, "GR-003");
        await SetFacilityAsync(h, nameof(CreditFacility.BorrowerPartyId), "FAC-9");
        var verdict = await GateAsync(h, "GR-003");
        Assert.Equal(GrainPostingGateOutcome.Hold, verdict.Outcome);
        Assert.Contains(verdict.Failed, c => c.Code == GrainOffsetPostingGate.Codes.Facility && c.Material);

        await h.TurnAsync();
        Assert.Equal(GrainHoldReason.PostingGate, (await h.AllocationAsync("GR-003")).HoldReason);
        Assert.Empty(h.CbsRepayments());
    }

    [Fact]
    public async Task GR_009_and_GR_CAP_an_offset_the_loan_can_no_longer_take_when_it_is_posted_is_held_never_posted_above_what_is_owed()
    {
        var h = await GrainHarness.StartAsync();
        // At intake: above what is owed is cut to whole kilograms and the portal is told the maximum (GR-009).
        var big = await h.AnswerAsync(h.Message("GR-009-BIG", quantityMt: 100m, perMt: 100_000m, accepted: 100m, batch: "GMP-B9"));
        Assert.Equal(h.Owed, big.MaximumAmount);
        Assert.True(big.AppliedAmount <= h.Owed);
        Assert.True(big.HeldQuantityMt > 0);

        // After approval the loan is paid down by a teller, so the approved offset no longer fits: held, never posted.
        var h2 = await GrainHarness.StartAsync();
        await ApprovedAsync(h2, "GR-009", 10m);
        await TellerRepaysAsync(h2, h2.Owed - 400_000m);
        var verdict = await GateAsync(h2, "GR-009");
        Assert.Equal(GrainPostingGateOutcome.Hold, verdict.Outcome);
        Assert.Contains(verdict.Failed, c => c.Code == GrainOffsetPostingGate.Codes.Cap);
        Assert.Equal(400_000m, verdict.Room);
        await h2.TurnAsync();
        Assert.Equal(GrainHoldReason.PostingGate, (await h2.AllocationAsync("GR-009")).HoldReason);
        Assert.DoesNotContain(h2.CbsRepayments(), t => t.PaymentType?.Id == SimPaymentType.GmpOffset.Id);
        // A new approval would not cover it either: the portal must cancel and send a new allocation.
        var renew = await h2.SendForApprovalAsync((await h2.AllocationAsync("GR-009")).Id);
        Assert.False(renew.Ok);
        Assert.Contains("can take", renew.Message);
    }

    [Fact]
    public async Task GR_029_and_GR_CBS_core_banking_unreadable_before_posting_assumes_nothing_and_posts_nothing()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;
        await ApprovedAsync(h, "GR-029");
        var down = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { ReadsDown = true };

        await h.WorkAsync(down);

        var a = await h.AllocationAsync("GR-029");
        Assert.Equal(GrainAllocationStatus.Approved, a.Status);
        Assert.Equal(GrainHoldReason.None, a.HoldReason);
        Assert.Contains("could not be read", a.StatusReason);
        Assert.Equal(0, down.Posts);
        Assert.Equal(0, await InstructionsForAsync(h, "GR-029"));
        Assert.Equal(owed, h.Owed);

        // Once core banking answers again, it posts.
        await h.TurnAsync();
        Assert.Single(h.CbsRepayments());
    }

    [Fact]
    public async Task GR_REVAL_and_MX_WINDOW_an_approved_offset_waits_out_the_nightly_debit_window_of_a_due_loan()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-WIN");
        var day = h.Clock.Now.Date;
        h.Clock.Now = day.AddHours(22).AddMinutes(30);

        await h.TurnAsync();
        var a = await h.AllocationAsync("GR-WIN");
        Assert.Equal(GrainAllocationStatus.Approved, a.Status);
        Assert.Equal(GrainHoldReason.None, a.HoldReason);
        Assert.Empty(h.CbsRepayments());

        h.Clock.Now = day.AddDays(1).AddHours(9);
        await h.TurnAsync();
        Assert.Single(h.CbsRepayments());
    }

    [Fact]
    public async Task GR_REVAL_a_loan_wide_reconciliation_hold_keeps_an_approved_offset_waiting()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-HOLD");
        await MarkApprovedAsync(h, "GR-HOLD");
        await using (var db = h.Ctx())
        {
            var f = (await new CreditFacilityRepository(db).GetByIdAsync(h.FacilityId))!;
            await new LoanServicingRepository(db).AddExceptionAsync(ServicingReconciliationException.Open(f.Id, f.FacilityReference,
                ServicingExceptionType.TransactionMissingFromCoreBanking, ServicingExceptionSeverity.High, "1", "2", "Test difference", null, h.Clock.Now));
            await db.SaveChangesAsync();
        }

        var verdict = await GateAsync(h, "GR-HOLD");
        Assert.Equal(GrainPostingGateOutcome.Wait, verdict.Outcome);
        Assert.Contains(verdict.Failed, c => c.Code == GrainOffsetPostingGate.Codes.LoanHold);
        await h.TurnAsync();
        Assert.Equal(GrainHoldReason.None, (await h.AllocationAsync("GR-HOLD")).HoldReason);
        Assert.Empty(h.CbsRepayments());
    }

    // ── The e-WR evidence (CRMS-LR-008) and a new approval after a material change ──────────────

    [Fact]
    public async Task GR_011_and_GR_L8_and_GR_REVAL_and_GR_002_a_receipt_verification_that_changes_after_approval_holds_the_posting_until_a_new_approval()
    {
        var h = await GrainHarness.StartAsync();
        var e = EwrHarness.On(h.M);
        await h.AnswerAsync(h.Message("GR-011", quantityMt: 10m, perMt: 100_000m, ewr: "EWR-11", batch: "GMP-B11", accepted: 10m));
        var a = await h.AllocationAsync("GR-011");

        // GR-002: no verified receipt and no valuation, so the approval is refused while the e-WR side asks for evidence.
        var refused = await h.SendForApprovalAsync(a.Id);
        Assert.False(refused.Ok);
        Assert.Contains("e-WR", refused.Message);

        var receipt = await e.VerifiedAsync("EWR-11", declared: 10m, accepted: 10m);
        await e.PriceAsync(Domain.Aggregates.Commodity.CommodityRoute.LoanOffset, 100_000m);
        var valuation = await e.ApprovedValuationAsync(receipt.Id, a.Id);
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        a = await h.AllocationAsync("GR-011");
        Assert.Equal(receipt.Id, a.WarehouseReceiptVerificationId);
        Assert.Equal(valuation.Id, a.CommodityValuationId);
        var first = a.ApprovalRequestId!.Value;
        var signed = Assert.Single((await h.Approvals.ReadAsync(first)).ActiveEvidence(), x => x.EvidenceType == GrainOffsetMoneyFacts.EvidenceType);
        Assert.Equal(GrainOffsetMoneyFacts.Hash(a), signed.Sha256);
        await h.Approvals.ApproveAllAsync(first);

        // The verification goes stale before the worker posts (more than the freshness hours): a material change.
        h.Clock.Now = h.Clock.Now.AddHours(25);
        await h.TurnAsync();
        a = await h.AllocationAsync("GR-011");
        Assert.Equal(GrainHoldReason.PostingGate, a.HoldReason);
        Assert.Empty(h.CbsRepayments());
        Assert.Contains(await h.PortalEventsAsync(), x => x.EventType == RhshfCallbackEventType.RepaymentHeld);

        // The receipt is verified again, so its fingerprint changes: the old approval no longer covers the facts.
        var again = await e.RecordAsync(receipt.Id, EwrHarness.Facts(10m));
        Assert.True(again.IsSuccess, again.Error);
        Assert.True((await e.DecideManualAsync(receipt.Id)).IsSuccess);
        var renewed = await h.SendForApprovalAsync(a.Id);
        Assert.True(renewed.Ok, renewed.Message);
        a = await h.AllocationAsync("GR-011");
        Assert.Equal(GrainAllocationStatus.AwaitingApproval, a.Status);
        Assert.NotEqual(first, a.ApprovalRequestId);
        Assert.DoesNotContain(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpPostingGateBlocked && x.Status == ServicingExceptionStatus.Open);
        await h.Approvals.ApproveAllAsync(a.ApprovalRequestId!.Value);
        await h.TurnAsync();
        await h.M.ReconcileLoanAsync();
        await h.TurnAsync();

        a = await h.AllocationAsync("GR-011");
        Assert.True(a.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled, a.Status + " " + a.StatusReason);
        Assert.Single(h.CbsRepayments());
        // The old approval was never used.
        Assert.Null((await h.Approvals.ReadAsync(first)).ExecutionClaimKey);
        if (a.Status == GrainAllocationStatus.Reconciled)
        {
            await using var db = h.Ctx();
            var v = await db.Set<Domain.Aggregates.Commodity.CommodityValuation>().AsNoTracking().SingleAsync(x => x.Id == valuation.Id);
            Assert.Equal(Domain.Aggregates.Commodity.CommodityValuationStatus.Settled, v.Status);
        }
    }

    [Fact]
    public async Task GR_L8_and_GR_002_a_receipt_pledged_after_approval_stops_the_posting()
    {
        var h = await GrainHarness.StartAsync();
        var e = EwrHarness.On(h.M);
        await h.AnswerAsync(h.Message("GR-PLEDGE", quantityMt: 10m, perMt: 100_000m, ewr: "EWR-12", batch: "GMP-B12", accepted: 10m));
        var a = await h.AllocationAsync("GR-PLEDGE");
        var receipt = await e.VerifiedAsync("EWR-12", declared: 10m, accepted: 10m);
        await e.PriceAsync(Domain.Aggregates.Commodity.CommodityRoute.LoanOffset, 100_000m);
        await e.ApprovedValuationAsync(receipt.Id, a.Id);
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        await h.Approvals.ApproveAllAsync((await h.AllocationAsync("GR-PLEDGE")).ApprovalRequestId!.Value);

        // The receipt's valuation is released after approval: the evidence the money facts rest on is gone.
        await using (var db = h.Ctx())
        {
            var v = await db.Set<Domain.Aggregates.Commodity.CommodityValuation>().SingleAsync(x => x.LiveGrainAllocationId == a.Id);
            Assert.True((await e.RequestReleaseAsync(v.Id)).IsSuccess);
            Assert.True((await e.DecideReleaseAsync(v.Id)).IsSuccess);
        }
        var verdict = await GateAsync(h, "GR-PLEDGE");
        Assert.Equal(GrainPostingGateOutcome.Hold, verdict.Outcome);
        Assert.Contains(verdict.Failed, c => c.Code == GrainOffsetPostingGate.Codes.Evidence);
        await h.TurnAsync();
        Assert.Empty(h.CbsRepayments());
    }

    [Fact]
    public async Task GR_L8_and_GR_SEC_a_held_gmp_offset_cannot_be_posted_as_a_mixed_component_with_its_unused_approval()
    {
        var h = await GrainHarness.StartAsync(mixedOn: true);
        var e = EwrHarness.On(h.M);
        await h.AnswerAsync(h.Message("GR-MIXED", quantityMt: 10m, perMt: 100_000m, ewr: "EWR-13", batch: "GMP-B13", accepted: 10m));
        var a = await h.AllocationAsync("GR-MIXED");
        var receipt = await e.VerifiedAsync("EWR-13", declared: 10m, accepted: 10m);
        await e.PriceAsync(Domain.Aggregates.Commodity.CommodityRoute.LoanOffset, 100_000m);
        await e.ApprovedValuationAsync(receipt.Id, a.Id);
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        await h.Approvals.ApproveAllAsync((await h.AllocationAsync("GR-MIXED")).ApprovalRequestId!.Value);

        // The evidence goes after approval, so the grain path holds the posting and the approval stays unused.
        await using (var db = h.Ctx())
        {
            var v = await db.Set<Domain.Aggregates.Commodity.CommodityValuation>().SingleAsync(x => x.LiveGrainAllocationId == a.Id);
            Assert.True((await e.RequestReleaseAsync(v.Id)).IsSuccess);
            Assert.True((await e.DecideReleaseAsync(v.Id)).IsSuccess);
        }
        await h.TurnAsync();
        Assert.Empty(h.CbsRepayments());

        // Someone with the right to submit tries the mixed route with the allocation's reservation and its approval.
        a = await h.AllocationAsync("GR-MIXED");
        var approval = await h.Approvals.ReadAsync(a.ApprovalRequestId!.Value);
        Domain.Common.Result<FinancialPostingInstruction> submitted;
        await using (var db = h.Ctx())
            submitted = await h.M.Coordinator(db).SubmitComponentAsync(h.M.Orchestrator(db), a.ReservationId!.Value, approval.Id, approval.Version,
                PostingHarness.Poster, "Femi Poster", sendNow: true);

        Assert.True(submitted.IsFailure);
        Assert.Contains("GMP allocation", submitted.Error);
        await h.M.PostingWorkAsync();
        Assert.Empty(h.CbsRepayments());
        await using (var db = h.Ctx())
            Assert.DoesNotContain(await db.FinancialPostingInstructions.AsNoTracking().ToListAsync(),
                i => i.TransactionType == FinancialTransactionType.MixedRepayment);
    }

    // ── Outcomes from core banking ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task GR_014_and_GR_CBS_a_posting_timeout_is_unknown_never_blindly_retried_and_keeps_the_allocation_reserved()
    {
        var h = await GrainHarness.StartAsync();
        var lost = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };
        await ApprovedAsync(h, "GR-014");

        await h.TurnAsync(lost);
        h.Clock.Now = h.Clock.Now.AddMinutes(h.M.P.Settings.UnknownSettleMinutes + 1);
        await h.TurnAsync(lost);
        await h.TurnAsync(lost);

        Assert.Equal(1, lost.Posts);
        var a = await h.AllocationAsync("GR-014");
        Assert.Equal(GrainAllocationStatus.PostingUnknown, a.Status);
        Assert.Equal(GrainRepaymentState.PostingUnknown, GrainRepaymentStates.Of(a));
        Assert.Equal(1, await InstructionsForAsync(h, "GR-014"));
        Assert.Equal(RepaymentReservationStatus.Active, Assert.Single(await h.ReservationsAsync()).Status);
        // The grain is not released for a competing cash sale while the outcome is unknown.
        var sale = await h.AnswerAsync(h.Message("GR-014-SALE", "ORDINARY_SALE", quantityMt: 25m));
        Assert.Equal("REJECTED", sale.Outcome);
    }

    [Fact]
    public async Task GR_RESOLVE_and_DOD_06_an_unknown_outcome_core_banking_did_apply_is_settled_by_the_read_back_job_without_a_second_send()
    {
        var h = await GrainHarness.StartAsync();
        var real = h.Sim.CreateFineractDirectService();
        var appliedButLost = new ScriptedCoreBanking(real)
        {
            OnPost = async r =>
            {
                await real.PostLoanTransactionAsync(r);
                return ScriptedCoreBanking.Lost(r);
            },
        };
        await ApprovedAsync(h, "GR-RES", 5m);

        await h.TurnAsync(appliedButLost);
        await h.TurnAsync(appliedButLost);

        Assert.Equal(1, appliedButLost.Posts);
        var a = await h.AllocationAsync("GR-RES");
        Assert.True(a.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled, a.Status.ToString());
        Assert.Equal(a.PostingExternalId, Assert.Single(h.CbsRepayments()).ExternalId);
    }

    [Fact]
    public async Task GR_017_a_posting_core_banking_rejects_credits_nothing_frees_the_room_and_keeps_the_tonnes_held()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;
        var refusing = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService())
        {
            OnPost = r => Task.FromResult(new FineractWriteResult(FineractWriteOutcome.Rejected, null, 400, "{}",
                "{\"defaultUserMessage\":\"Loan is not active\"}", "Loan is not active", DateTime.UtcNow, DateTime.UtcNow, r.Command)),
        };
        await ApprovedAsync(h, "GR-017", 5m);
        await h.TurnAsync(refusing);
        await h.M.PostingWorkAsync(refusing);
        await h.WorkAsync(refusing);

        var a = await h.AllocationAsync("GR-017");
        Assert.Equal(GrainAllocationStatus.PostingRejected, a.Status);
        Assert.Equal(GrainRepaymentState.PostingRejected, GrainRepaymentStates.Of(a));
        Assert.Equal(owed, h.Owed);
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(RepaymentReservationStatus.Released, Assert.Single(await h.ReservationsAsync()).Status);
        Assert.Equal(5m, a.HeldQuantityMt);
        Assert.DoesNotContain(await h.PortalEventsAsync(), x => x.EventType == RhshfCallbackEventType.RepaymentConfirmed);
    }

    [Fact]
    public async Task GR_027_a_partial_posting_failure_leaves_no_duplicate_or_competing_settlement_of_the_failed_tonnes()
    {
        var h = await GrainHarness.StartAsync();
        await h.OffsetToCoreBankingAsync("GR-027-OK", quantityMt: 10m);
        var refusing = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService())
        {
            OnPost = r => Task.FromResult(new FineractWriteResult(FineractWriteOutcome.Rejected, null, 400, "{}", "{}", "Refused", DateTime.UtcNow,
                DateTime.UtcNow, r.Command)),
        };
        await ApprovedAsync(h, "GR-027-NO", 10m);
        await h.TurnAsync(refusing);
        await h.M.PostingWorkAsync(refusing);
        await h.WorkAsync(refusing);
        Assert.Equal(GrainAllocationStatus.PostingRejected, (await h.AllocationAsync("GR-027-NO")).Status);

        // The failed 10 MT stay held: a cash sale of the batch's last 20 MT is refused, only the 10 truly free MT can go.
        Assert.Equal("REJECTED", (await h.AnswerAsync(h.Message("GR-027-SALE", "ORDINARY_SALE", quantityMt: 20m))).Outcome);
        Assert.Equal("ACCEPTED", (await h.AnswerAsync(h.Message("GR-027-SALE2", "ORDINARY_SALE", quantityMt: 10m))).Outcome);
        var ledger = (await h.LedgerAsync("GMP-B1"))!;
        Assert.Equal(10m, ledger.OffsetMt);
        Assert.Equal(10m, ledger.HeldMt);
        Assert.Equal(10m, ledger.CashMt);
        Assert.Single(h.CbsRepayments());
    }

    [Fact]
    public async Task GR_018_a_confirmed_amount_different_from_the_approved_one_is_held_for_reconciliation_never_shown_as_reconciled()
    {
        var h = await GrainHarness.StartAsync();
        var real = h.Sim.CreateFineractDirectService();
        var short_ = new ScriptedCoreBanking(real) { OnPost = r => real.PostLoanTransactionAsync(r with { Amount = r.Amount - 1_000m }) };
        await ApprovedAsync(h, "GR-018", 5m);

        await h.TurnAsync(short_);
        await h.M.PostingWorkAsync(short_);
        await h.WorkAsync(short_);

        var a = await h.AllocationAsync("GR-018");
        Assert.Equal(GrainAllocationStatus.Posted, a.Status);
        Assert.Equal(499_000m, a.ConfirmedAmount);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpPaymentOffsetMismatch && x.Status == ServicingExceptionStatus.Open);
        var i = await h.PostingAsync(a.PostingInstructionId!.Value);
        Assert.Equal(PostingReconciliationStatus.Hold, i.ReconciliationStatus);
        Assert.Equal(GrainRepaymentState.ReconciliationHold, GrainRepaymentStates.Of(a, i, null, openMismatch: true));
    }

    // ── One effective repayment, read back once, told once ──────────────────────────────────────

    [Fact]
    public async Task GR_016_and_GR_021_and_GR_L5_and_DOD_07_a_confirmed_offset_is_one_subledger_event_and_one_REPAYMENT_CONFIRMED_however_often_it_is_read()
    {
        var h = await GrainHarness.StartAsync();
        var a = await ApprovedAsync(h, "GR-016", 5m);
        await h.TurnAsync();
        for (var n = 0; n < 3; n++)
        {
            await h.M.ReconcileLoanAsync();
            await h.TurnAsync();
        }

        a = await h.AllocationAsync("GR-016");
        Assert.Equal(GrainAllocationStatus.Reconciled, a.Status);
        var txn = long.Parse(a.CbsTransactionReference!);
        await using var db = h.Ctx();
        Assert.Equal(1, await db.LoanFinancialEvents.CountAsync(e => e.FacilityId == h.FacilityId && e.CbsTransactionId == txn && e.Revision == 0));
        var confirmed = (await h.PortalEventsAsync()).Where(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed).ToList();
        Assert.Single(confirmed);
        Assert.Single(a.AuditTrail, x => x.Action == "Posted");
        Assert.Single(a.AuditTrail, x => x.Action == "Reconciled");
        Assert.Equal(RepaymentReservationStatus.Consumed, Assert.Single(await h.ReservationsAsync()).Status);
    }

    [Fact]
    public async Task GR_028_and_DOD_02_the_portal_hears_REPAYMENT_CONFIRMED_naming_the_allocation_only_once_core_banking_holds_it()
    {
        var h = await GrainHarness.StartAsync();
        var a = await ApprovedAsync(h, "GR-028", 5m);
        Assert.DoesNotContain(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        await h.TurnAsync();
        await h.M.ReconcileLoanAsync();
        await h.TurnAsync();

        var confirmed = Assert.Single(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        using var doc = System.Text.Json.JsonDocument.Parse(confirmed.PayloadJson);
        var grain = FindProperty(doc.RootElement, "grainAllocation");
        Assert.NotNull(grain);
        Assert.Equal("GR-028", FindProperty(grain!.Value, "allocationId")!.Value.GetString());
        Assert.True(FindProperty(grain.Value, "confirmed")!.Value.GetBoolean());
        Assert.Equal(a.PostingExternalId, FindProperty(FindProperty(doc.RootElement, "repayment")!.Value, "externalId")!.Value.GetString());
        // Before it, only REPAYMENT_RECEIVED (never confirmed) was told about this allocation.
        Assert.Contains(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.RepaymentReceived);
    }

    private static System.Text.Json.JsonElement? FindProperty(System.Text.Json.JsonElement e, string name)
    {
        foreach (var p in e.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    // ── Cancellation, reversal and reversed grain ───────────────────────────────────────────────

    [Fact]
    public async Task GR_CANCEL_and_GR_L7_an_approved_offset_cancelled_before_posting_releases_its_reservation_and_its_approval_never_posts()
    {
        var h = await GrainHarness.StartAsync();
        var a = await ApprovedAsync(h, "GR-CXL", 5m);

        var cancelled = await h.AnswerAsync(h.Message("GR-CXL", "CANCELLED", quantityMt: 5m, revision: 2, reason: "Sold elsewhere"));
        Assert.Equal("CANCELLED", cancelled.Status);
        await h.TurnAsync();
        await h.TurnAsync();

        a = await h.AllocationAsync("GR-CXL");
        Assert.Equal(GrainAllocationStatus.Cancelled, a.Status);
        Assert.Equal(GrainRepaymentState.Cancelled, GrainRepaymentStates.Of(a));
        Assert.Equal(RepaymentReservationStatus.Released, Assert.Single(await h.ReservationsAsync()).Status);
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(0, await InstructionsForAsync(h, "GR-CXL"));
        Assert.Equal(0m, (await h.LedgerAsync("GMP-B1"))!.ClaimedMt);
    }

    [Fact]
    public async Task GR_CANCEL_a_portal_cancellation_that_races_the_raising_of_the_posting_leaves_nothing_that_is_ever_sent()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-RACE", 5m);
        var a = await MarkApprovedAsync(h, "GR-RACE");

        // The worker has passed the check before posting and raises the FT-003 instruction...
        await using (var db = h.Ctx())
        {
            var facility = (await new CreditFacilityRepository(db).GetByIdAsync(a.FacilityId!.Value))!;
            var approval = (await h.Approvals.Repo(db).GetRequestAsync(a.ApprovalRequestId!.Value))!;
            var raised = await h.M.Orchestrator(db).SubmitAsync(GrainOffsetService.DraftFor(a, facility, approval, h.Clock.Now), Guid.Empty,
                GrainOffsetService.Actor, a.CorrelationId);
            Assert.True(raised.IsSuccess, raised.Error);
        }
        // ...while the portal's cancellation, which saw no posting on the allocation, lands first and commits.
        var cancelled = await h.AnswerAsync(h.Message("GR-RACE", "CANCELLED", quantityMt: 5m, revision: 2, reason: "Sold elsewhere"));
        Assert.Equal("CANCELLED", cancelled.Status);
        Assert.Equal(RepaymentReservationStatus.Released, Assert.Single(await h.ReservationsAsync()).Status);

        // The orphan instruction is stopped before sending: core banking never sees it, and the tonnes are not counted twice.
        await h.TurnAsync();
        await h.TurnAsync();
        Assert.Empty(h.CbsRepayments());
        await using (var db = h.Ctx())
        {
            var orphan = await db.FinancialPostingInstructions.AsNoTracking().SingleAsync(i => i.SourceTransactionId == "GR-RACE");
            Assert.Equal(PostingStatus.Failed, orphan.Status);
            Assert.Contains("let go", orphan.StatusReason);
        }
        Assert.Equal(GrainAllocationStatus.Cancelled, (await h.AllocationAsync("GR-RACE")).Status);
        Assert.Equal(0m, (await h.LedgerAsync("GMP-B1"))!.ClaimedMt);
    }

    [Fact]
    public async Task GR_022_and_GR_023_and_GR_020_and_DOD_09_a_reversal_keeps_the_original_is_never_doubled_and_an_old_update_never_overwrites_it()
    {
        var h = await GrainHarness.StartAsync();
        var a = await h.OffsetToCoreBankingAsync("GR-022", quantityMt: 5m);
        await h.M.ReconcileLoanAsync();
        await h.TurnAsync();
        Assert.Equal(GrainAllocationStatus.Reconciled, (await h.AllocationAsync("GR-022")).Status);

        await h.AnswerAsync(h.Message("GR-022", "CANCELLED", quantityMt: 5m, revision: 2, reason: "Wrong batch"));
        Assert.True((await h.RaiseReversalAsync(a.Id)).Ok);
        a = await h.AllocationAsync("GR-022");
        Assert.Equal(GrainRepaymentState.ReversalRequested, GrainRepaymentStates.Of(a));
        await h.Approvals.ApproveAllAsync(a.ReversalApprovalRequestId!.Value);
        await h.TurnAsync();
        await h.TurnAsync();
        await h.M.ReconcileLoanAsync();
        await h.TurnAsync();

        a = await h.AllocationAsync("GR-022");
        Assert.Equal(GrainAllocationStatus.Reversed, a.Status);
        // GR-022: the original repayment and its instruction are kept, marked reversed; the reversal is its own instruction.
        var original = await h.PostingAsync(a.PostingInstructionId!.Value);
        Assert.Equal(PostingStatus.Reversed, original.Status);
        Assert.Contains(h.Sim.TransactionsOf(h.M.P.Loan.Id), t => t.Id.ToString() == a.CbsTransactionReference && t.Reversed);
        Assert.NotNull(a.ReversalInstructionId);
        Assert.Contains(a.AuditTrail, x => x.Action == "Posted");
        Assert.Contains(a.AuditTrail, x => x.Action == "Reconciled");
        Assert.Contains(a.AuditTrail, x => x.Action == "Reversed");

        // GR-023: a second reversal is refused, and core banking holds one reversal.
        Assert.False((await h.RaiseReversalAsync(a.Id)).Ok);
        Assert.Equal(1, h.Sim.TransactionsOf(h.M.P.Loan.Id).Count(t => t.Reversed));

        // GR-020: later passes never move it back, and REPAYMENT_REVERSED comes after REPAYMENT_CONFIRMED in its family.
        await h.TurnAsync();
        await h.M.ReconcileLoanAsync();
        Assert.Equal(GrainAllocationStatus.Reversed, (await h.AllocationAsync("GR-022")).Status);
        var events = await h.PortalEventsAsync();
        var c = Assert.Single(events, e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        var r = Assert.Single(events, e => e.EventType == RhshfCallbackEventType.RepaymentReversed);
        Assert.Equal(c.Family, r.Family);
        Assert.True(r.FamilyVersion > c.FamilyVersion);
        Assert.Contains("GR-022", r.PayloadJson);
    }

    [Fact]
    public async Task GR_L7_reversed_grain_is_never_reallocated_without_its_own_two_person_approval()
    {
        var h = await GrainHarness.StartAsync();
        var a = await h.OffsetToCoreBankingAsync("GR-L7", quantityMt: 10m, accepted: 10m, batch: "GMP-L7");
        await h.AnswerAsync(h.Message("GR-L7", "CANCELLED", quantityMt: 10m, revision: 2, batch: "GMP-L7", accepted: 10m, reason: "Undo"));
        Assert.True((await h.RaiseReversalAsync(a.Id)).Ok);
        await h.Approvals.ApproveAllAsync((await h.AllocationAsync("GR-L7")).ReversalApprovalRequestId!.Value);
        await h.TurnAsync();
        await h.TurnAsync();
        a = await h.AllocationAsync("GR-L7");
        Assert.Equal(GrainAllocationStatus.Reversed, a.Status);
        Assert.Equal(10m, a.HeldQuantityMt);

        // The tonnes stay held: no new allocation can take them.
        Assert.Equal("REJECTED", (await h.AnswerAsync(h.Message("GR-L7-NEW", "ORDINARY_SALE", quantityMt: 10m, batch: "GMP-L7", accepted: 10m))).Outcome);

        // Released only through a ReversedGrainRelease approval: asked by one person, decided by FC maker and FC checker.
        async Task<(bool Ok, string Message)> Act(GrainAllocationAction action, Guid who)
        {
            await using var db = h.Ctx();
            var r = await new ActOnGrainAllocationHandler(h.Service(db), h.Approvals.RoleRepo(),
                    new CreateApprovalRequestHandler(h.Approvals.Repo(db), new CreditFacilityRepository(db), h.Approvals.Routing(db), h.Switches, h.Clock),
                    new AddApprovalEvidenceHandler(h.Approvals.Repo(db), h.Approvals.Routing(db), h.Switches, h.Approvals.Storage,
                        Microsoft.Extensions.Logging.Abstractions.NullLogger<AddApprovalEvidenceHandler>.Instance, h.Clock),
                    new SubmitApprovalRequestHandler(h.Approvals.Repo(db), h.Approvals.Routing(db), h.Switches, h.Clock))
                .Handle(new ActOnGrainAllocationCommand(a.Id, action, who, ApprovalHarness.Name(who)));
            return (r.IsSuccess, r.IsSuccess ? r.Data! : r.Error!);
        }
        Assert.False((await Act(GrainAllocationAction.ReleaseTonnes, ApprovalHarness.Requester)).Ok);
        var asked = await Act(GrainAllocationAction.RequestTonnesRelease, ApprovalHarness.Requester);
        Assert.True(asked.Ok, asked.Message);
        Assert.False((await Act(GrainAllocationAction.ReleaseTonnes, ApprovalHarness.Requester)).Ok);
        ApprovalRequest release;
        await using (var db = h.Ctx())
            release = (await h.Approvals.Repo(db).GetByIdempotencyKeyAsync(GrainOffsetService.TonnesReleaseKey(a)))!;
        Assert.Equal(ApprovalActionType.ReversedGrainRelease, release.ActionType);
        Assert.Equal([ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker], (await h.Approvals.ReadAsync(release.Id)).RequiredStages);
        // The requester can never decide it, nor an administrator.
        Assert.False((await h.Approvals.DecideAsync(release.Id, ApprovalStage.FinancialControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Admin)).IsSuccess);
        await h.Approvals.ApproveAllAsync(release.Id);
        var done = await Act(GrainAllocationAction.ReleaseTonnes, ApprovalHarness.FcChecker);
        Assert.True(done.Ok, done.Message);
        Assert.False((await Act(GrainAllocationAction.ReleaseTonnes, ApprovalHarness.FcChecker)).Ok);

        a = await h.AllocationAsync("GR-L7");
        Assert.Equal(GrainAllocationStatus.Reversed, a.Status);
        Assert.Equal(0m, a.HeldQuantityMt);
        Assert.Contains(a.AuditTrail, x => x.Action == "ReversedTonnesReleased");
        Assert.Equal(0m, (await h.LedgerAsync("GMP-L7"))!.HeldMt);
        Assert.Equal("ACCEPTED", (await h.AnswerAsync(h.Message("GR-L7-NEW2", "ORDINARY_SALE", quantityMt: 10m, batch: "GMP-L7", accepted: 10m))).Outcome);
    }

    // ── Partial batches, the routes, the register ───────────────────────────────────────────────

    [Fact]
    public async Task GR_007_and_GR_026_and_GR_PART_and_DOD_02_and_DOD_03_a_30_MT_batch_split_20_offset_10_cash_settles_each_on_its_own_route()
    {
        var h = await GrainHarness.StartAsync();
        var offset = await h.OffsetToCoreBankingAsync("GR-026-OFF", quantityMt: 20m, perMt: 100_000m);
        var sale = await h.AnswerAsync(h.Message("GR-026-CASH", "ORDINARY_SALE", quantityMt: 10m, settlementStatus: "CONFIRMED"));

        Assert.True(offset.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled);
        Assert.Equal(20m, offset.AppliedQuantityMt);
        Assert.Equal(2_000_000m, offset.ConfirmedAmount);
        Assert.Equal("CASH_SETTLED", sale.Status);
        var ledger = (await h.LedgerAsync("GMP-B1"))!;
        Assert.Equal(20m, ledger.OffsetMt);
        Assert.Equal(10m, ledger.CashMt);
        Assert.Equal(0m, ledger.UnallocatedMt);
        // Each allocation keeps its own id, route, statuses and references; only the offset reached core banking.
        var cash = await h.AllocationAsync("GR-026-CASH");
        Assert.Null(cash.PostingInstructionId);
        Assert.Null(cash.ApprovalRequestId);
        Assert.NotEqual(cash.Id, offset.Id);
        Assert.Single(h.CbsRepayments());
        // Not one more tonne can go either way (DOD-03).
        Assert.Equal("REJECTED", (await h.AnswerAsync(h.Message("GR-026-MORE", "DEBT_OFFSET", quantityMt: 0.001m))).Outcome);
        Assert.True((await h.BatchAsync("GMP-B1"))!.Balanced);
    }

    [Fact]
    public async Task GR_005_and_GR_006_and_GR_008_CRMS_half_a_quantity_mismatch_an_unapproved_price_and_a_cash_offset_conflict_are_refused_or_held()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GR-005-A", quantityMt: 5m, accepted: 30m));
        var mismatch = await h.AnswerAsync(h.Message("GR-005-B", quantityMt: 5m, accepted: 25m));
        Assert.Equal("HELD", mismatch.Outcome);
        var price = await h.AnswerAsync(h.Message("GR-006", quantityMt: 5m, priceApproved: false));
        Assert.Equal("HELD", price.Outcome);
        await h.AnswerAsync(h.Message("GR-008-CASH", "ORDINARY_SALE", quantityMt: 15m));
        var conflict = await h.AnswerAsync(h.Message("GR-008-OFF", quantityMt: 15m));
        Assert.Equal("REJECTED", conflict.Outcome);
        Assert.Equal("OVER_ALLOCATED", conflict.ReasonCode);
    }

    // ── Exceptions, audit and historical reconciliation ─────────────────────────────────────────

    [Fact]
    public async Task GR_EXC_the_check_before_posting_hold_is_never_cleared_by_the_nightly_read_back_and_never_shown_as_success()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-EXC");
        await SetFacilityAsync(h, nameof(CreditFacility.BorrowerPartyId), "FAC-9");
        await h.TurnAsync();
        var open = Assert.Single(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpPostingGateBlocked);
        await SetFacilityAsync(h, nameof(CreditFacility.BorrowerPartyId), GrainHarness.Fac);

        await h.M.ReconcileLoanAsync();

        Assert.Equal(ServicingExceptionStatus.Open, (await h.ExceptionsAsync()).Single(x => x.Id == open.Id).Status);
        Assert.False(ServicingReconciliationRules.ClearsItself(ServicingExceptionType.GmpPostingGateBlocked));
        Assert.True(ServicingExceptionScopes.QuantityScoped(ServicingExceptionType.GmpPostingGateBlocked));
        await using var db = h.Ctx();
        var status = await new GetPortalGrainAllocationHandler(new GrainAllocationRepository(db), h.Switches)
            .Handle(new GetPortalGrainAllocationQuery("GR-EXC", GrainHarness.Fac));
        Assert.Equal("HELD", status.Data!.Outcome);
        Assert.False(status.Data.Confirmed);
    }

    [Fact]
    public async Task GR_025_the_whole_grain_repayment_can_be_reconstructed_from_its_records()
    {
        var h = await GrainHarness.StartAsync();
        var a = await ApprovedAsync(h, "GR-025", 5m);
        await h.TurnAsync();
        await h.M.ReconcileLoanAsync();
        await h.TurnAsync();

        var history = await HistoryAsync(h, a.Id);

        Assert.Equal(GrainRepaymentState.Reconciled, history.State);
        Assert.Equal(GrainAllocation.ExternalIdFor(a.Id), history.ExternalId);
        Assert.Contains(history.Entries, e => e.Source == "Portal");
        Assert.Contains(history.Entries, e => e.Source == "Allocation" && e.Action == "Reserved");
        Assert.Contains(history.Entries, e => e.Source == "Approval" && e.Actor == ApprovalHarness.Name(ApprovalHarness.FcMaker));
        Assert.Contains(history.Entries, e => e.Source == "Approval" && e.Actor == ApprovalHarness.Name(ApprovalHarness.FcChecker));
        Assert.Contains(history.Entries, e => e.Source == "Approval" && e.Action == "Evidence" && e.To == GrainOffsetMoneyFacts.EvidenceType);
        Assert.Contains(history.Entries, e => e.Source == "Reservation" && e.Action == "Reserved");
        Assert.Contains(history.Entries, e => e.Source == "Core banking" && e.Detail!.Contains(a.PostingExternalId));
        Assert.Contains(history.Entries, e => e.Source == "Allocation" && e.Action == "Reconciled");
        Assert.Equal(history.Entries.OrderBy(e => e.At).Select(e => e.At), history.Entries.Select(e => e.At));
        // Another FAC's staff role is not enough: a loan officer has no access.
        await using var db = h.Ctx();
        var denied = await new GetGrainRepaymentHistoryHandler(new GrainAllocationRepository(db), h.Approvals.Repo(db), new FinancialPostingRepository(db),
            new RepaymentReservationRepository(db), new LoanServicingRepository(db), h.Approvals.RoleRepo())
            .Handle(new GetGrainRepaymentHistoryQuery(a.Id, ApprovalHarness.Outsider));
        Assert.False(denied.IsSuccess);
    }

    [Fact]
    public async Task GR_030_and_DOD_08_after_offsets_and_a_reversal_the_loan_and_the_batch_reconcile_with_no_unexplained_difference()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;
        await h.OffsetToCoreBankingAsync("GR-030-A", quantityMt: 5m);
        var b = await h.OffsetToCoreBankingAsync("GR-030-B", quantityMt: 3m);
        await h.AnswerAsync(h.Message("GR-030-B", "CANCELLED", quantityMt: 3m, revision: 2, reason: "Undo"));
        Assert.True((await h.RaiseReversalAsync(b.Id)).Ok);
        await h.Approvals.ApproveAllAsync((await h.AllocationAsync("GR-030-B")).ReversalApprovalRequestId!.Value);
        await h.TurnAsync();
        await h.TurnAsync();
        await h.M.ReconcileLoanAsync();
        await h.TurnAsync();

        Assert.Equal(owed - 500_000m, h.Owed);
        Assert.Equal(GrainAllocationStatus.Reconciled, (await h.AllocationAsync("GR-030-A")).Status);
        Assert.Equal(GrainAllocationStatus.Reversed, (await h.AllocationAsync("GR-030-B")).Status);
        Assert.DoesNotContain(await h.ExceptionsAsync(), x => x.Status == ServicingExceptionStatus.Open && !ServicingExceptionScopes.QuantityScoped(x.ExceptionType)
                                                              && x.Severity == ServicingExceptionSeverity.High);
        var batch = (await h.BatchAsync("GMP-B1"))!;
        Assert.True(batch.Balanced, string.Join("; ", batch.Differences));
        Assert.Equal(5m, batch.OffsetMt);
        Assert.Equal(3m, batch.HeldMt);
    }

    [Fact]
    public async Task GR_SM_the_LR_009_states_follow_the_allocation_from_proposal_to_reconciled()
    {
        var h = await GrainHarness.StartAsync();
        var held = await h.AnswerAsync(h.Message("GR-SM-H", quantityMt: 5m, priceApproved: false));
        Assert.Equal(GrainRepaymentState.PendingEligibilityVerification, GrainRepaymentStates.Of(await h.AllocationAsync("GR-SM-H")));
        Assert.Equal("HELD", held.Outcome);

        await h.AnswerAsync(h.Message("GR-SM", quantityMt: 5m));
        var a = await h.AllocationAsync("GR-SM");
        Assert.Equal(GrainRepaymentState.PendingMakerSubmission, GrainRepaymentStates.Of(a));
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        a = await h.AllocationAsync("GR-SM");
        Assert.Equal(GrainRepaymentState.PendingCheckerApproval, GrainRepaymentStates.Of(a));
        await h.Approvals.ApproveAllAsync(a.ApprovalRequestId!.Value);
        await h.WorkAsync();
        a = await h.AllocationAsync("GR-SM");
        var i = await h.PostingAsync(a.PostingInstructionId!.Value);
        Assert.Equal(GrainRepaymentState.PostingRequested, GrainRepaymentStates.Of(a, i));
        await h.M.PostingWorkAsync();
        await h.WorkAsync();
        a = await h.AllocationAsync("GR-SM");
        Assert.True(GrainRepaymentStates.Of(a, await h.PostingAsync(a.PostingInstructionId!.Value))
            is GrainRepaymentState.PostingConfirmedPendingReconciliation or GrainRepaymentState.Reconciled);
        await h.M.ReconcileLoanAsync();
        await h.TurnAsync();
        Assert.Equal(GrainRepaymentState.Reconciled, GrainRepaymentStates.Of(await h.AllocationAsync("GR-SM")));

        // Refused by the CRMS's checker: Rejected, and nothing posted.
        await h.AnswerAsync(h.Message("GR-SM-R", quantityMt: 5m));
        var r = await h.AllocationAsync("GR-SM-R");
        Assert.True((await h.SendForApprovalAsync(r.Id)).Ok);
        r = await h.AllocationAsync("GR-SM-R");
        Assert.True((await h.Approvals.DecideAsync(r.ApprovalRequestId!.Value, ApprovalStage.FinancialControlMaker, ApprovalDecisionOutcome.Recommend,
            ApprovalHarness.FcMaker)).IsSuccess);
        Assert.True((await h.Approvals.DecideAsync(r.ApprovalRequestId!.Value, ApprovalStage.FinancialControlChecker, ApprovalDecisionOutcome.Reject,
            ApprovalHarness.FcChecker, comment: "Not this one")).IsSuccess);
        await h.WorkAsync();
        Assert.Equal(GrainRepaymentState.Rejected, GrainRepaymentStates.Of(await h.AllocationAsync("GR-SM-R")));
    }

    [Fact]
    public async Task GR_READINESS_the_posting_readiness_names_every_check_and_moves_nothing()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-READY");
        var a = await MarkApprovedAsync(h, "GR-READY");
        await using var db = h.Ctx();
        var r = await new GetGrainPostingReadinessHandler(new GrainAllocationRepository(db), h.Gate(db), h.Approvals.RoleRepo())
            .Handle(new GetGrainPostingReadinessQuery(a.Id, ApprovalHarness.Auditor));
        Assert.True(r.IsSuccess, r.Error);
        Assert.Equal("Ready", r.Data!.Outcome);
        foreach (var code in new[] { GrainOffsetPostingGate.Codes.Switch, GrainOffsetPostingGate.Codes.Reservation, GrainOffsetPostingGate.Codes.Evidence,
                     GrainOffsetPostingGate.Codes.MoneyFacts, GrainOffsetPostingGate.Codes.Approval, GrainOffsetPostingGate.Codes.Cap,
                     GrainOffsetPostingGate.Codes.DebitWindow, GrainOffsetPostingGate.Codes.Tonnes })
            Assert.Contains(r.Data.Checks, c => c.Code == code && c.Passed);
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(GrainAllocationStatus.Approved, (await h.AllocationAsync("GR-READY")).Status);
    }

    [Fact]
    public async Task GrainRepaymentPostingEnabled_off_after_approval_posts_nothing()
    {
        var h = await GrainHarness.StartAsync();
        await ApprovedAsync(h, "GR-OFF");
        await MarkApprovedAsync(h, "GR-OFF");
        h.Switches.On.Remove(FinancialSwitchNames.GrainRepaymentPostingEnabled);
        await h.TurnAsync();
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(GrainAllocationStatus.Approved, (await h.AllocationAsync("GR-OFF")).Status);
        var verdict = await GateAsync(h, "GR-OFF");
        Assert.Contains(verdict.Failed, c => c.Code == GrainOffsetPostingGate.Codes.Switch);
    }
}
