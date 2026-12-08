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
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CRMS.Infrastructure.Tests.Grain;

/// <summary>
/// CRMS-LR-007 (CRMSQA#11): the CRMS's half of GMP batch classification and settlement exclusivity. Each test is named
/// after the register rows it proves. The portal stays the system of record for batches and tonnes; these tests prove the
/// CRMS never lets the same tonnes settle twice, applies a debt offset only through its own two-person approval and core
/// banking, caps it at what core banking says the loan owes, and tells the portal where each allocation stands.
/// </summary>
public class GrainOffsetTests
{
    private static string Upper(GrainAllocationStatus s) => GrainVocabulary.Upper(s.ToString());

    // ── Classification ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GMP_002_and_CL_B_and_WF_E_and_EX_005_and_GMP_012_a_valid_debt_offset_is_reserved_and_changes_nothing_before_core_banking()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;

        var answer = await h.AnswerAsync(h.Message("GSA-002", quantityMt: 10m, perMt: 100_000m));

        Assert.Equal("ACCEPTED", answer.Outcome);
        Assert.Equal(Upper(GrainAllocationStatus.Reserved), answer.Status);
        Assert.Equal(1_000_000m, answer.AppliedAmount);
        Assert.Equal(10m, answer.AppliedQuantityMt);
        Assert.False(answer.Confirmed);
        // EX-005, GMP-012: classifying as a repayment posts nothing and the balance is core banking's, unchanged.
        Assert.Equal(owed, h.Owed);
        Assert.Empty(h.CbsRepayments());
        // The one per-loan ledger holds the room, under the portal's allocation id.
        var r = Assert.Single(await h.ReservationsAsync());
        Assert.Equal("GSA-002", r.SourceKey);
        Assert.Equal(ReservationChannel.Grain, r.Channel);
        Assert.Equal(RepaymentReservationStatus.Active, r.Status);
        Assert.Equal(1_000_000m, r.Amount);
        var ledger = await h.LedgerAsync("GMP-B1");
        Assert.Equal(10m, ledger!.OffsetMt);
        Assert.Equal(20m, ledger.UnallocatedMt);
    }

    [Fact]
    public async Task GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;

        var a = await h.OffsetToCoreBankingAsync("GSA-013", quantityMt: 5m, perMt: 100_000m);

        Assert.True(a.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled, a.Status + " " + a.StatusReason);
        var tx = Assert.Single(h.CbsRepayments());
        Assert.Equal(500_000m, tx.Amount);
        Assert.Equal(SimPaymentType.GmpOffset.Id, tx.PaymentType?.Id);
        Assert.Equal(owed - 500_000m, h.Owed);
        Assert.Equal(500_000m, a.ConfirmedAmount);
        Assert.Equal(tx.Id.ToString(), a.CbsTransactionReference);
        // The room on the loan is consumed by core banking's repayment, never left to count twice.
        Assert.Equal(RepaymentReservationStatus.Consumed, Assert.Single(await h.ReservationsAsync()).Status);
        Assert.Equal(0m, (await h.MoneyLedgerAsync()).ActiveTotal);
        var posting = await h.PostingAsync(a.PostingInstructionId!.Value);
        Assert.Equal(FinancialTransactionType.GrainOffset, posting.TransactionType);
        Assert.Equal(PostingSourceSystem.RhshfPortal, posting.SourceSystem);
        Assert.Equal("GSA-013", posting.SourceTransactionId);

        // DOD-08: the nightly reconciliation (LR-005) finds the loan clean, and the allocation follows the posting to reconciled.
        await h.M.ReconcileLoanAsync();
        await h.M.PostingWorkAsync();
        await h.WorkAsync();
        Assert.DoesNotContain(await h.ExceptionsAsync(), x => x.Status == ServicingExceptionStatus.Open && !ServicingExceptionScopes.QuantityScoped(x.ExceptionType)
                                                              && x.ExceptionType.ToString().StartsWith("Posting") is false
                                                              && x.Severity == ServicingExceptionSeverity.High);
        Assert.Equal(GrainAllocationStatus.Reconciled, (await h.AllocationAsync("GSA-013")).Status);
    }

    [Fact]
    public async Task GMP_001_and_CL_A_an_ordinary_sale_is_recorded_so_its_tonnes_can_never_repay_a_loan()
    {
        var h = await GrainHarness.StartAsync();
        var sale = await h.AnswerAsync(h.Message("GSA-001", "ORDINARY_SALE", quantityMt: 12m, settlementStatus: "PENDING"));

        Assert.Equal("ACCEPTED", sale.Outcome);
        Assert.Equal(Upper(GrainAllocationStatus.Recorded), sale.Status);
        Assert.Equal(0m, sale.AppliedAmount);
        Assert.Empty(await h.ReservationsAsync());
        Assert.Equal(12m, (await h.LedgerAsync("GMP-B1"))!.CashMt);

        // The portal confirms it paid: recorded as settled, still nothing on the loan.
        var paid = await h.AnswerAsync(h.Message("GSA-001", "ORDINARY_SALE", quantityMt: 12m, settlementStatus: "CONFIRMED", revision: 2));
        Assert.Equal(Upper(GrainAllocationStatus.CashSettled), paid.Status);
        Assert.Empty(h.CbsRepayments());
    }

    [Fact]
    public async Task GMP_003_and_CL_C_an_unclassified_allocation_is_refused_and_claims_nothing()
    {
        var h = await GrainHarness.StartAsync();
        var a = await h.AnswerAsync(h.Message("GSA-003", "UNCLASSIFIED"));
        Assert.Equal("REJECTED", a.Outcome);
        Assert.Equal("UNCLASSIFIED", a.ReasonCode);
        Assert.Null(await h.LedgerAsync("GMP-B1"));
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task CL_D_a_reconciliation_hold_blocks_both_routes_and_lifting_it_carries_on()
    {
        var h = await GrainHarness.StartAsync();
        // Held from the first message: the tonnes are claimed, nothing is reserved.
        var held = await h.AnswerAsync(h.Message("GSA-D1", "RECONCILIATION_HOLD", quantityMt: 5m, reason: "Receipt being checked"));
        Assert.Equal("HELD", held.Outcome);
        Assert.Equal(5m, (await h.LedgerAsync("GMP-B1"))!.HeldMt);
        Assert.Empty(await h.ReservationsAsync());

        // A reserved offset put on hold stays where it is and is not sent for approval or posted.
        await h.AnswerAsync(h.Message("GSA-D2", quantityMt: 5m));
        var onHold = await h.AnswerAsync(h.Message("GSA-D2", "RECONCILIATION_HOLD", quantityMt: 5m, revision: 2, reason: "Weight dispute"));
        Assert.Equal("HELD", onHold.Outcome);
        var a = await h.AllocationAsync("GSA-D2");
        Assert.False((await h.SendForApprovalAsync(a.Id)).Ok);

        // Sent again with its first route, it carries on from where it was.
        var lifted = await h.AnswerAsync(h.Message("GSA-D2", quantityMt: 5m, revision: 3));
        Assert.Equal("ACCEPTED", lifted.Outcome);
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        Assert.Single(await h.ReservationsAsync());
    }

    [Fact]
    public async Task CL_E_and_GMP_006_CRMS_half_a_cancelled_offset_gives_its_tonnes_and_its_room_back_and_keeps_its_history()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-E", quantityMt: 10m));
        var cancelled = await h.AnswerAsync(h.Message("GSA-E", "CANCELLED", revision: 2, reason: "Wrong batch"));

        Assert.Equal(Upper(GrainAllocationStatus.Cancelled), cancelled.Status);
        Assert.Equal(RepaymentReservationStatus.Released, Assert.Single(await h.ReservationsAsync()).Status);
        Assert.Equal(0m, (await h.MoneyLedgerAsync()).ActiveTotal);
        Assert.Equal(30m, (await h.LedgerAsync("GMP-B1"))!.UnallocatedMt);
        var a = await h.AllocationAsync("GSA-E");
        Assert.Equal(2, a.Messages.Count);
        Assert.Contains(a.AuditTrail, x => x.Action == "Reserved");
        Assert.Contains(a.AuditTrail, x => x.Action == "Cancelled");
    }

    // ── Exclusivity ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GMP_005_and_GMP_016_and_EX_001_and_EX_003_and_DOD_04_tonnes_sold_for_cash_can_never_also_offset_a_loan()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-005-SALE", "ORDINARY_SALE", quantityMt: 30m, settlementStatus: "CONFIRMED"));

        var offset = await h.AnswerAsync(h.Message("GSA-005-OFFSET", quantityMt: 10m));

        Assert.Equal("REJECTED", offset.Outcome);
        Assert.Equal("OVER_ALLOCATED", offset.ReasonCode);
        Assert.Empty(await h.ReservationsAsync());
        var ledger = await h.LedgerAsync("GMP-B1");
        Assert.Equal(30m, ledger!.CashMt);
        Assert.Equal(0m, ledger.OffsetMt);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpQuantityOverAllocated);
    }

    [Fact]
    public async Task EX_003_and_DOD_04_tonnes_sold_for_cash_cannot_offset_a_loan_through_the_mixed_repayment_route_either()
    {
        // Mixed repayment and grain repayment posting both on, as in any live grain configuration.
        var h = await GrainHarness.StartAsync(mixedOn: true);
        Assert.Equal("ACCEPTED", (await h.AnswerAsync(h.Message("GSA-X-SALE", "ORDINARY_SALE", quantityMt: 30m, settlementStatus: "CONFIRMED"))).Outcome);

        // The portal names the same tonnes as a grain offset through the mixed-repayment route: nothing is reserved.
        PortalServicingResult<Application.Servicing.Mixed.ReservationOutcomeDto> answer;
        await using (var db = h.Ctx())
            answer = await new Application.Servicing.Mixed.ReservePortalGrainHandler(new PortalFacilityResolver(new CreditFacilityRepository(db), h.Switches),
                    new RepaymentReservationRepository(db))
                .Handle(new Application.Servicing.Mixed.ReservePortalGrainCommand(h.CaseReference,
                    new Application.Servicing.Mixed.PortalGrainReservationRequest(GrainHarness.Fac, "GSA-X-OFFSET", 1_000_000m, "NGN", "EWR-1 GMP-B1",
                        BatchReference: "GMP-B1")));
        Assert.Equal("REFUSED", answer.Data!.Decision);
        Assert.Contains("v1/grain-allocations", answer.Data.Message);
        Assert.Empty(await h.ReservationsAsync());
        var ledger = await h.LedgerAsync("GMP-B1");
        Assert.Equal(30m, ledger!.CashMt);
        Assert.Equal(0m, ledger.OffsetMt);
    }

    [Fact]
    public async Task GMP_006_and_EX_002_one_warehouse_receipt_backs_one_batch_and_one_batch_one_receipt()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-006-A", batch: "GMP-B1", ewr: "EWR-6", quantityMt: 5m));

        var reused = await h.AnswerAsync(h.Message("GSA-006-B", batch: "GMP-B2", ewr: "EWR-6", quantityMt: 5m));
        Assert.Equal("REJECTED", reused.Outcome);
        Assert.Equal("RECEIPT_REUSED", reused.ReasonCode);

        var otherReceipt = await h.AnswerAsync(h.Message("GSA-006-C", batch: "GMP-B1", ewr: "EWR-7", quantityMt: 5m));
        Assert.Equal("REJECTED", otherReceipt.Outcome);
        Assert.Equal("DUPLICATE_BATCH_REFERENCE", otherReceipt.ReasonCode);

        Assert.Single(await h.ReservationsAsync());
        var types = (await h.AllExceptionsAsync()).Select(x => x.ExceptionType).ToList();
        Assert.Contains(ServicingExceptionType.GmpDuplicateWarehouseReceipt, types);
        Assert.Contains(ServicingExceptionType.GmpDuplicateBatchReference, types);
    }

    [Fact]
    public async Task GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused()
    {
        var h = await GrainHarness.StartAsync();
        Assert.Equal("ACCEPTED", (await h.AnswerAsync(h.Message("GSA-007-1", quantityMt: 12m, perMt: 10_000m))).Outcome);
        Assert.Equal("ACCEPTED", (await h.AnswerAsync(h.Message("GSA-007-2", quantityMt: 8m, perMt: 10_000m))).Outcome);
        Assert.Equal("ACCEPTED", (await h.AnswerAsync(h.Message("GSA-007-3", "ORDINARY_SALE", quantityMt: 10m))).Outcome);

        var over = await h.AnswerAsync(h.Message("GSA-007-4", quantityMt: 0.001m, perMt: 10_000m));
        Assert.Equal("REJECTED", over.Outcome);
        Assert.Equal("OVER_ALLOCATED", over.ReasonCode);
        Assert.Equal(0m, (await h.LedgerAsync("GMP-B1"))!.UnallocatedMt);

        // The schema refuses an allocation above the batch's accepted quantity outright.
        var tooBig = await h.SendAsync(h.Message("GSA-007-5", quantityMt: 31m));
        Assert.Equal(GrainIntakeKind.Invalid, tooBig.Kind);
    }

    [Fact]
    public async Task EX_010_an_allocation_for_another_programme_is_refused()
    {
        var h = await GrainHarness.StartAsync();
        var r = await h.SendAsync(h.Message("GSA-010", programme: "NAMP"));
        // The switch is for RH-SHF; another programme is either switched off or refused, never taken.
        if (r.Kind == GrainIntakeKind.Answered)
        {
            Assert.Equal("REJECTED", r.Answer!.Outcome);
            Assert.Equal("PROGRAMME_MISMATCH", r.Answer.ReasonCode);
        }
        else Assert.Equal(GrainIntakeKind.NotEnabled, r.Kind);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task EX_007_a_reserved_allocation_is_never_silently_reclassified()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-007X", quantityMt: 10m));
        var changed = await h.AnswerAsync(h.Message("GSA-007X", "ORDINARY_SALE", quantityMt: 10m, revision: 2));

        Assert.Equal(Upper(GrainAllocationStatus.Reserved), changed.Status);
        var a = await h.AllocationAsync("GSA-007X");
        Assert.Equal(GmpSettlementRoute.DebtOffset, a.Route);
        Assert.Contains(a.AuditTrail, x => x.Action == "ChangeRefused");
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpConflictingRoute);
        Assert.Equal(10m, (await h.LedgerAsync("GMP-B1"))!.OffsetMt);
        Assert.Equal(0m, (await h.LedgerAsync("GMP-B1"))!.CashMt);
    }

    [Fact]
    public async Task ST_01_and_BR_GMP_007_01_a_30_MT_batch_splits_20_MT_offset_and_10_MT_cash_with_quantity_exclusivity()
    {
        var h = await GrainHarness.StartAsync();
        var offset = await h.AnswerAsync(h.Message("GSA-ST01-OFF", quantityMt: 20m, perMt: 50_000m));
        var cash = await h.AnswerAsync(h.Message("GSA-ST01-CASH", "ORDINARY_SALE", quantityMt: 10m));

        Assert.Equal("ACCEPTED", offset.Outcome);
        Assert.Equal("ACCEPTED", cash.Outcome);
        var ledger = await h.LedgerAsync("GMP-B1");
        Assert.Equal(20m, ledger!.OffsetMt);
        Assert.Equal(10m, ledger.CashMt);
        Assert.Equal(0m, ledger.UnallocatedMt);
        Assert.Equal(1_000_000m, Assert.Single(await h.ReservationsAsync()).Amount);
    }

    // ── The loan named ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GMP_009_an_offset_against_another_FACs_loan_is_refused_as_not_found_and_noted_against_no_loan()
    {
        var h = await GrainHarness.StartAsync();
        var a = await h.AnswerAsync(h.Message("GSA-009", fac: "FAC-2"));

        Assert.Equal("REJECTED", a.Outcome);
        Assert.Equal("FACILITY_NOT_FOUND", a.ReasonCode);
        Assert.Empty(await h.ReservationsAsync());
        var x = Assert.Single(await h.AllExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.GmpWrongBorrower);
        Assert.Equal(Guid.Empty, x.FacilityId);
        // Nothing about FAC-1's loan is told to anyone on FAC-2's behalf.
        Assert.DoesNotContain(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.RepaymentRejected);
    }

    [Fact]
    public async Task GMP_010_an_offset_naming_no_loan_or_the_wrong_facility_is_refused()
    {
        var h = await GrainHarness.StartAsync();
        var unknown = await h.AnswerAsync(h.Message("GSA-010-A", caseReference: "RHS-NO-SUCH-CASE"));
        Assert.Equal("FACILITY_NOT_FOUND", unknown.ReasonCode);

        var wrong = await h.AnswerAsync(h.Message("GSA-010-B", facilityReference: "RHS-SOMETHING-ELSE"));
        Assert.Equal("WRONG_FACILITY", wrong.ReasonCode);
        Assert.Empty(await h.ReservationsAsync());
        Assert.Contains(await h.AllExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.GmpWrongFacility);
    }

    [Fact]
    public async Task GMP_011_an_unapproved_price_is_held_and_a_later_revision_with_an_approved_price_is_reserved()
    {
        var h = await GrainHarness.StartAsync();
        var held = await h.AnswerAsync(h.Message("GSA-011", priceApproved: false));
        Assert.Equal("HELD", held.Outcome);
        Assert.Equal("UNAPPROVED_PRICE", held.ReasonCode);
        Assert.Empty(await h.ReservationsAsync());
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpUnapprovedPrice && x.Status == ServicingExceptionStatus.Open);

        var approved = await h.AnswerAsync(h.Message("GSA-011", revision: 2));
        Assert.Equal("ACCEPTED", approved.Outcome);
        Assert.Single(await h.ReservationsAsync());
        Assert.Equal(10m, (await h.LedgerAsync("GMP-B1"))!.OffsetMt);
        Assert.Equal(0m, (await h.LedgerAsync("GMP-B1"))!.HeldMt);
    }

    [Fact]
    public async Task GMP_019_and_SEC_GMP_and_ST_09_and_DOD_07_one_person_cannot_both_propose_and_approve_an_offset()
    {
        var h = await GrainHarness.StartAsync();
        // The portal's own maker-checker: the same person twice is refused.
        var same = await h.AnswerAsync(h.Message("GSA-019-A", maker: "u-7", checker: "u-7"));
        Assert.Equal("MAKER_CHECKER_SAME_PERSON", same.ReasonCode);

        // The CRMS's money approval: FC maker then FC checker, by other people than the one who raised it.
        await h.AnswerAsync(h.Message("GSA-019-B"));
        var a = await h.AllocationAsync("GSA-019-B");
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        a = await h.AllocationAsync("GSA-019-B");
        var request = await h.Approvals.ReadAsync(a.ApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.GrainOffset, request.ActionType);
        Assert.Equal([ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker], request.RequiredStages);
        var self = await h.Approvals.DecideAsync(request.Id, ApprovalStage.FinancialControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Requester);
        Assert.False(self.IsSuccess);
        var admin = await h.Approvals.DecideAsync(request.Id, ApprovalStage.FinancialControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Admin);
        Assert.False(admin.IsSuccess);

        // Nothing is posted without the approval.
        await h.TurnAsync();
        Assert.Empty(h.CbsRepayments());
        Assert.Equal(GrainAllocationStatus.AwaitingApproval, (await h.AllocationAsync("GSA-019-B")).Status);
    }

    // ── The cap and the excess (OFFSET-CAP, M2, VALN) ────────────────────────────────────────────

    [Fact]
    public async Task OFFSET_CAP_and_M2_an_offset_worth_more_than_the_loan_owes_is_cut_to_whole_kilograms_and_the_rest_held()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;
        var perMt = 333_333.33m;
        var q = Math.Ceiling(owed / perMt) + 5m; // comfortably more than the loan can take
        var answer = await h.AnswerAsync(h.Message("GSA-CAP", quantityMt: q, perMt: perMt, accepted: q + 10m));

        Assert.Equal("ACCEPTED", answer.Outcome);
        Assert.Equal("EXCESS_HELD", answer.ReasonCode);
        Assert.True(answer.AppliedAmount <= owed);
        Assert.Equal(owed, answer.MaximumAmount);
        // Whole kilograms, and the reserved amount is exactly their value.
        Assert.Equal(decimal.Round(answer.AppliedQuantityMt, 3), answer.AppliedQuantityMt);
        Assert.Equal(Math.Floor(answer.AppliedQuantityMt * (q * perMt / q) * 100m) / 100m, answer.AppliedAmount);
        Assert.Equal(q - answer.AppliedQuantityMt, answer.HeldQuantityMt);
        var r = Assert.Single(await h.ReservationsAsync());
        Assert.Equal(answer.AppliedAmount, r.Amount);
        Assert.Equal(q * perMt, r.RequestedAmount);
        // The excess is recorded with its source and held by policy, never posted.
        var excess = Assert.Single(await h.CasesAsync());
        Assert.Equal(ExcessValueType.Grain, excess.ExcessType);
        Assert.False(excess.IsOpen);
        var ledger = await h.LedgerAsync("GMP-B1");
        Assert.Equal(answer.AppliedQuantityMt, ledger!.OffsetMt);
        Assert.Equal(answer.HeldQuantityMt, ledger.HeldMt);
        Assert.Contains(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.RepaymentHeld);
    }

    [Fact]
    public async Task OFFSET_CAP_and_GMP_021_CRMS_half_two_offsets_for_the_last_of_the_loan_first_to_reserve_wins_and_the_second_is_cut()
    {
        var h = await GrainHarness.StartAsync();
        var owed = h.Owed;
        var perMt = 100_000m;
        var q = Math.Floor(owed * 0.6m / perMt);
        await h.AnswerAsync(h.Message("GSA-FIRST", quantityMt: q, perMt: perMt, batch: "GMP-X1", ewr: "EWR-X1", accepted: q));
        var second = await h.AnswerAsync(h.Message("GSA-SECOND", quantityMt: q, perMt: perMt, batch: "GMP-X2", ewr: "EWR-X2", accepted: q));

        var reservations = await h.ReservationsAsync();
        Assert.Equal(2, reservations.Count);
        Assert.True(reservations.Sum(r => r.Amount) <= owed);
        Assert.Equal(1, reservations.Single(r => r.SourceKey == "GSA-FIRST").Sequence);
        Assert.True(second.AppliedAmount < q * perMt);
        Assert.True(second.HeldQuantityMt > 0);
    }

    [Fact]
    public async Task VALN_the_offset_is_the_net_value_after_deductions_and_the_confirmed_amount_not_the_gross()
    {
        var h = await GrainHarness.StartAsync();
        var answer = await h.AnswerAsync(h.Message("GSA-VALN", quantityMt: 4m, perMt: 250_000m, deductions: 50_000m));
        Assert.Equal(950_000m, answer.NetValue);
        Assert.Equal(950_000m, answer.AppliedAmount);

        // V = Q × P and N = V − D are checked: a message that does not add up is refused before anything is stored.
        var bad = h.Message("GSA-VALN-BAD", quantityMt: 4m, perMt: 250_000m) with
        {
            Valuation = new GrainValuationDto(250_000m, 1_200_000m, 0m, 1_200_000m, "NGN", "P", true, "V1"),
        };
        Assert.Equal(GrainIntakeKind.Invalid, (await h.SendAsync(bad)).Kind);
    }

    [Fact]
    public void M2_the_kilogram_fit_maps_a_reserved_amount_back_to_exactly_the_same_tonnes()
    {
        foreach (var (q, v, avail) in new[] { (10m, 1_000_000m, 333_333.33m), (7.5m, 999_999.99m, 1m), (123.456m, 9_876_543.21m, 4_444_444.44m) })
        {
            var (mt, amount) = GrainOffsetService.Fit(q, v, avail);
            Assert.True(amount <= avail);
            Assert.Equal(decimal.Round(mt, 3), mt);
            Assert.Equal((mt, amount), GrainOffsetService.Fit(q, v, amount));
        }
        Assert.Equal((10m, 1_000_000m), GrainOffsetService.Fit(10m, 1_000_000m, 2_000_000m));
        Assert.Equal((0m, 0m), GrainOffsetService.Fit(10m, 1_000_000m, 0m));
    }

    // ── The nightly debit window and holds ──────────────────────────────────────────────────────

    [Fact]
    public async Task MX_WINDOW_LR_011_Dec_4_no_grain_offset_is_reserved_in_the_nightly_debit_window_of_a_due_loan_and_the_worker_reserves_it_after()
    {
        var h = await GrainHarness.StartAsync();
        var day = h.Clock.Now.Date;
        h.Clock.Now = day.AddHours(22).AddMinutes(30); // 23:30 in Lagos; the loan's instalments are due
        var held = await h.AnswerAsync(h.Message("GSA-WIN"));
        Assert.Equal("HELD", held.Outcome);
        Assert.Equal("DEBIT_WINDOW", held.ReasonCode);
        Assert.Empty(await h.ReservationsAsync());

        h.Clock.Now = day.AddDays(1).AddHours(9);
        await h.WorkAsync();
        Assert.Equal(GrainAllocationStatus.Reserved, (await h.AllocationAsync("GSA-WIN")).Status);
        Assert.Single(await h.ReservationsAsync());
    }

    [Fact]
    public async Task OFFSET_CAP_core_banking_out_of_reach_holds_the_offset_and_assumes_nothing()
    {
        var h = await GrainHarness.StartAsync();
        var down = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { ReadsDown = true };
        var held = await h.AnswerAsync(h.Message("GSA-DOWN"), down);
        Assert.Equal("BALANCE_UNAVAILABLE", held.ReasonCode);
        Assert.Empty(await h.ReservationsAsync());

        var a = await h.AllocationAsync("GSA-DOWN");
        var recheck = await h.RecheckAsync(a.Id);
        Assert.True(recheck.Ok, recheck.Message);
        Assert.Equal(GrainAllocationStatus.Reserved, (await h.AllocationAsync("GSA-DOWN")).Status);
    }

    [Fact]
    public async Task MC_024_a_GMP_allocations_own_difference_never_holds_the_whole_loan()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-PRICE", priceApproved: false, batch: "GMP-P1", ewr: "EWR-P1"));
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpUnapprovedPrice && x.Status == ServicingExceptionStatus.Open);

        var other = await h.AnswerAsync(h.Message("GSA-OTHER", batch: "GMP-P2", ewr: "EWR-P2"));
        Assert.Equal("ACCEPTED", other.Outcome);
    }

    // ── Posting outcomes ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GMP_015_and_EX_008_an_unknown_outcome_is_held_read_back_by_allocation_id_and_never_sent_again()
    {
        var h = await GrainHarness.StartAsync();
        var lost = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };
        await h.AnswerAsync(h.Message("GSA-015"));
        var a = await h.AllocationAsync("GSA-015");
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        await h.Approvals.ApproveAllAsync((await h.AllocationAsync("GSA-015")).ApprovalRequestId!.Value);

        await h.TurnAsync(lost);
        h.Clock.Now = h.Clock.Now.AddMinutes(h.M.P.Settings.UnknownSettleMinutes + 1);
        await h.TurnAsync(lost);

        Assert.Equal(1, lost.Posts);
        a = await h.AllocationAsync("GSA-015");
        Assert.Equal(GrainAllocationStatus.PostingUnknown, a.Status);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpUnknownPostingOutcome);
        // The room stays reserved while the outcome is unknown: nothing else may take it.
        Assert.Equal(RepaymentReservationStatus.Active, Assert.Single(await h.ReservationsAsync()).Status);

        // EX-008: the portal reads where it stands by its own allocation id.
        await using var db = h.Ctx();
        var status = await new GetPortalGrainAllocationHandler(new GrainAllocationRepository(db), h.Switches)
            .Handle(new GetPortalGrainAllocationQuery("GSA-015", GrainHarness.Fac));
        Assert.Null(status.Refusal);
        Assert.Equal("HELD", status.Data!.Outcome);
        Assert.Equal("UNKNOWN_POSTING_OUTCOME", status.Data.ReasonCode);
    }

    [Fact]
    public async Task ST_05_partial_settlement_one_offset_posts_and_one_refused_by_core_banking_frees_its_room_and_holds_its_tonnes()
    {
        var h = await GrainHarness.StartAsync();
        var good = await h.OffsetToCoreBankingAsync("GSA-ST05-OK", quantityMt: 5m);
        Assert.True(good.Status is GrainAllocationStatus.Posted or GrainAllocationStatus.Reconciled);

        var refusing = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService())
        {
            OnPost = r => Task.FromResult(new FineractWriteResult(FineractWriteOutcome.Rejected, null, 400, "{}",
                "{\"defaultUserMessage\":\"Transaction date cannot be in the future\"}", "Transaction date cannot be in the future",
                DateTime.UtcNow, DateTime.UtcNow, r.Command)),
        };
        await h.AnswerAsync(h.Message("GSA-ST05-NO", quantityMt: 5m));
        var a = await h.AllocationAsync("GSA-ST05-NO");
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        await h.Approvals.ApproveAllAsync((await h.AllocationAsync("GSA-ST05-NO")).ApprovalRequestId!.Value);
        await h.TurnAsync(refusing);
        await h.M.PostingWorkAsync(refusing);
        await h.WorkAsync(refusing);

        a = await h.AllocationAsync("GSA-ST05-NO");
        Assert.Equal(GrainAllocationStatus.PostingRejected, a.Status);
        Assert.Equal(5m, a.HeldQuantityMt);
        Assert.Single(h.CbsRepayments());
        Assert.Equal(RepaymentReservationStatus.Released, (await h.ReservationsAsync()).Single(r => r.SourceKey == "GSA-ST05-NO").Status);
        var ledger = await h.LedgerAsync("GMP-B1");
        Assert.Equal(5m, ledger!.OffsetMt);
        Assert.Equal(5m, ledger.HeldMt);
        Assert.Contains(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.RepaymentRejected);
    }

    // ── Reversal (CL-E, GMP-017, GMP-018) ───────────────────────────────────────────────────────

    [Fact]
    public async Task GMP_017_and_CL_E_an_approved_reversal_is_compensated_in_core_banking_and_the_grain_is_held_never_reallocated()
    {
        var h = await GrainHarness.StartAsync();
        var a = await h.OffsetToCoreBankingAsync("GSA-017", quantityMt: 5m);
        var owedAfter = h.Owed;

        var asked = await h.AnswerAsync(h.Message("GSA-017", "CANCELLED", revision: 2, reason: "Wrong FAC on the batch"));
        Assert.Equal(Upper(GrainAllocationStatus.ReversalRequested), asked.Status);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpReversalPending);

        var raised = await h.RaiseReversalAsync(a.Id);
        Assert.True(raised.Ok, raised.Message);
        a = await h.AllocationAsync("GSA-017");
        var reversal = await h.Approvals.ReadAsync(a.ReversalApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.Reversal, reversal.ActionType);
        Assert.Equal(4, reversal.RequiredStages.Count);
        await h.Approvals.ApproveAllAsync(reversal.Id);
        await h.TurnAsync();
        await h.TurnAsync();

        a = await h.AllocationAsync("GSA-017");
        Assert.Equal(GrainAllocationStatus.Reversed, a.Status);
        Assert.Equal(owedAfter + 500_000m, h.Owed);
        // The grain is held, never put back to unallocated on its own (LR-014 X2), and every step is kept.
        Assert.Equal(5m, a.HeldQuantityMt);
        Assert.Equal(5m, (await h.LedgerAsync("GMP-B1"))!.HeldMt);
        Assert.Equal(0m, (await h.LedgerAsync("GMP-B1"))!.OffsetMt);
        Assert.Contains(a.AuditTrail, x => x.Action == "Posted");
        Assert.Contains(a.AuditTrail, x => x.Action == "Reversed");
        // The consumed reservation is never recreated.
        Assert.Equal(RepaymentReservationStatus.Consumed, Assert.Single(await h.ReservationsAsync()).Status);
    }

    [Fact]
    public async Task GMP_018_a_second_reversal_of_the_same_offset_is_refused()
    {
        var h = await GrainHarness.StartAsync();
        var a = await h.OffsetToCoreBankingAsync("GSA-018", quantityMt: 5m);
        await h.AnswerAsync(h.Message("GSA-018", "CANCELLED", revision: 2, reason: "Undo"));
        Assert.True((await h.RaiseReversalAsync(a.Id)).Ok);
        a = await h.AllocationAsync("GSA-018");
        await h.Approvals.ApproveAllAsync(a.ReversalApprovalRequestId!.Value);
        await h.TurnAsync();
        await h.TurnAsync();
        Assert.Equal(GrainAllocationStatus.Reversed, (await h.AllocationAsync("GSA-018")).Status);

        Assert.False((await h.RaiseReversalAsync(a.Id)).Ok);
        var again = await h.AnswerAsync(h.Message("GSA-018", "CANCELLED", revision: 3, reason: "Undo again"));
        Assert.Equal(Upper(GrainAllocationStatus.Reversed), again.Status);
        Assert.Equal(1, h.Sim.TransactionsOf(h.M.P.Loan.Id).Count(t => t.Reversed));
    }

    // ── Idempotency, replay and restart ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GMP_004_and_GMP_023_and_DBINV_the_same_message_again_is_answered_as_before_and_settles_nothing_twice()
    {
        var h = await GrainHarness.StartAsync();
        var first = await h.AnswerAsync(h.Message("GSA-004"));
        var again = await h.AnswerAsync(h.Message("GSA-004"));

        Assert.True(again.Replayed);
        Assert.Equal(first.CrmsReference, again.CrmsReference);
        Assert.Equal(first.AppliedAmount, again.AppliedAmount);
        Assert.Single(await h.ReservationsAsync());
        Assert.Equal(10m, (await h.LedgerAsync("GMP-B1"))!.OffsetMt);

        // The same revision with other content is a conflict, never a second allocation.
        var clash = await h.SendAsync(h.Message("GSA-004", quantityMt: 11m));
        Assert.Equal(GrainIntakeKind.Conflict, clash.Kind);

        // After posting, a replay and extra worker passes still make one repayment.
        var a = await h.AllocationAsync("GSA-004");
        Assert.True((await h.SendForApprovalAsync(a.Id)).Ok);
        await h.Approvals.ApproveAllAsync((await h.AllocationAsync("GSA-004")).ApprovalRequestId!.Value);
        await h.TurnAsync();
        await h.AnswerAsync(h.Message("GSA-004"));
        await h.TurnAsync();
        Assert.Single(h.CbsRepayments());
    }

    [Fact]
    public async Task GMP_022_a_restart_between_the_reservation_and_the_allocation_save_keeps_the_one_reservation()
    {
        var h = await GrainHarness.StartAsync();
        var down = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { ReadsDown = true };
        await h.AnswerAsync(h.Message("GSA-022"), down);

        // The ledger saved the reservation, then the host stopped before the allocation was saved with it.
        await using (var db = h.Ctx())
        {
            var o = await h.M.Reservations(db).ReserveAsync(new Application.Servicing.Mixed.ReservationRequest(ReservationChannel.Grain, "GSA-022",
                h.FacilityId, null, GrainHarness.Fac, 1_000_000m, "NGN", "GMP-B1", "verified", EnablingSwitch: FinancialSwitchNames.GrainRepaymentPostingEnabled));
            Assert.True(o.Accepted, o.Message);
        }

        // A new worker, on a new context, finds the same reservation and applies it; nothing is reserved twice.
        await h.WorkAsync();
        await h.WorkAsync();
        var a = await h.AllocationAsync("GSA-022");
        Assert.Equal(GrainAllocationStatus.Reserved, a.Status);
        var r = Assert.Single(await h.ReservationsAsync());
        Assert.Equal(r.Id, a.ReservationId);
        Assert.Equal(1_000_000m, (await h.MoneyLedgerAsync()).ActiveTotal);
    }

    [Fact]
    public async Task GMP_021_and_DOD_10_two_claims_on_the_same_tonnes_saved_at_once_one_lands_and_the_other_writes_nothing()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-021-A", "ORDINARY_SALE", quantityMt: 10m));

        await using var a = h.Ctx();
        await using var b = h.Ctx();
        var la = await new GrainAllocationRepository(a).GetLedgerByBatchAsync("GMP-B1");
        var lb = await new GrainAllocationRepository(b).GetLedgerByBatchAsync("GMP-B1");
        Assert.True(la!.Claim(GmpSettlementRoute.OrdinarySale, 20m, h.Clock.Now).IsSuccess);
        Assert.True(lb!.Claim(GmpSettlementRoute.DebtOffset, 20m, h.Clock.Now).IsSuccess);
        Assert.True(await new GrainAllocationRepository(a).TrySaveAsync());
        Assert.False(await new GrainAllocationRepository(b).TrySaveAsync());

        var ledger = await h.LedgerAsync("GMP-B1");
        Assert.Equal(30m, ledger!.CashMt);
        Assert.Equal(0m, ledger.OffsetMt);
    }

    // ── Events, batch reconciliation and exceptions ─────────────────────────────────────────────

    [Fact]
    public async Task EVT_GMP_and_GMP_014_received_held_and_rejected_are_told_once_each_and_never_as_a_repayment()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-EVT-1"));
        await h.AnswerAsync(h.Message("GSA-EVT-1"));           // a resend
        await h.AnswerAsync(h.Message("GSA-EVT-2", priceApproved: false, batch: "GMP-E2", ewr: "EWR-E2"));

        var events = await h.PortalEventsAsync();
        var received = Assert.Single(events, e => e.EventType == RhshfCallbackEventType.RepaymentReceived);
        Assert.Single(events, e => e.EventType == RhshfCallbackEventType.RepaymentHeld);
        Assert.DoesNotContain(events, e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        Assert.Equal(ServicingPortalEventFamily.Repayment, received.Family);
        Assert.Contains("\"confirmed\":false", received.PayloadJson);
        Assert.Contains("GSA-EVT-1", received.PayloadJson);
        Assert.Equal("REPAYMENT_RECEIVED", RhshfCallbackEventType.RepaymentReceived.ToExternalEventType());
        Assert.Equal("REPAYMENT_HELD", RhshfCallbackEventType.RepaymentHeld.ToExternalEventType());
        Assert.Equal("REPAYMENT_REJECTED", RhshfCallbackEventType.RepaymentRejected.ToExternalEventType());
    }

    [Fact]
    public async Task GMP_024_and_WF_G_and_ST_10_a_batch_reconciles_from_its_allocations_and_its_history_can_be_rebuilt()
    {
        var h = await GrainHarness.StartAsync();
        await h.OffsetToCoreBankingAsync("GSA-024-OFF", quantityMt: 20m, perMt: 50_000m);
        await h.AnswerAsync(h.Message("GSA-024-CASH", "ORDINARY_SALE", quantityMt: 10m, settlementStatus: "CONFIRMED"));

        var batch = await h.BatchAsync("GMP-B1");
        Assert.NotNull(batch);
        Assert.True(batch.Balanced, string.Join("; ", batch.Differences));
        Assert.Equal(30m, batch.AcceptedMt);
        Assert.Equal(20m, batch.OffsetMt);
        Assert.Equal(10m, batch.CashMt);
        Assert.Equal(0m, batch.UnallocatedMt);
        Assert.Equal(20m, batch.ConfirmedOffsetMt);
        Assert.Equal(1_000_000m, batch.ConfirmedOffsetAmount);
        Assert.Equal(10m, batch.CashSettledMt);
        Assert.Equal(2, batch.Allocations.Count);

        // Every message as received, with the answer given, and every change, in order.
        var a = await h.AllocationAsync("GSA-024-OFF");
        Assert.All(a.Messages, m => Assert.NotNull(m.AnswerJson));
        Assert.Equal(Enumerable.Range(1, a.AuditTrail.Count), a.AuditTrail.OrderBy(x => x.Sequence).Select(x => x.Sequence));
    }

    [Fact]
    public async Task EXC_GMP_a_GMP_difference_is_not_cleared_by_the_nightly_read_back_that_never_looks_for_it()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-EXC", priceApproved: false));
        var open = Assert.Single(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpUnapprovedPrice);

        await h.M.ReconcileLoanAsync();

        Assert.Equal(ServicingExceptionStatus.Open, (await h.ExceptionsAsync()).Single(x => x.Id == open.Id).Status);
        foreach (var t in Enum.GetValues<ServicingExceptionType>().Where(ServicingExceptionScopes.QuantityScoped))
            Assert.False(ServicingReconciliationRules.ClearsItself(t), t.ToString());
    }

    [Fact]
    public async Task EXC_GMP_a_reserved_offset_waiting_too_long_is_raised_in_the_one_register()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-SLOW"));
        h.Clock.Now = h.Clock.Now.AddHours(73);
        await h.WorkAsync();
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.GmpPendingDebtOffset
                                                       && x.SubjectKey == GrainOffsetService.SubjectKey("GSA-SLOW", ServicingExceptionType.GmpPendingDebtOffset));
    }

    // ── Switch, cross-FAC reads and what is untouched ───────────────────────────────────────────

    [Fact]
    public async Task GrainRepaymentPostingEnabled_off_takes_nothing_and_stores_nothing()
    {
        var h = await GrainHarness.StartAsync();
        h.Switches.On.Remove(FinancialSwitchNames.GrainRepaymentPostingEnabled);
        var r = await h.SendAsync(h.Message("GSA-OFF"));
        Assert.Equal(GrainIntakeKind.NotEnabled, r.Kind);
        await using var db = h.Ctx();
        Assert.False(await db.GrainAllocations.AnyAsync());
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task GMP_020_another_FAC_cannot_read_an_allocation_or_a_batch()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-020"));
        await using var db = h.Ctx();
        var status = await new GetPortalGrainAllocationHandler(new GrainAllocationRepository(db), h.Switches)
            .Handle(new GetPortalGrainAllocationQuery("GSA-020", "FAC-2"));
        Assert.NotNull(status.Refusal);
        Assert.Equal(GetPortalGrainAllocationHandler.NotFoundMessage, status.Message);
        var batch = await new GetPortalGrainBatchHandler(h.Service(db), h.Switches).Handle(new GetPortalGrainBatchQuery("GMP-B1", "FAC-2"));
        Assert.NotNull(batch.Refusal);
    }

    [Fact]
    public async Task GMP_025_the_grain_flow_changes_no_EOP_and_no_supplier_payment()
    {
        var h = await GrainHarness.StartAsync();
        int eops, eopLines;
        await using (var db = h.Ctx())
        {
            eops = await db.RhshfFinancingEops.CountAsync();
            eopLines = await db.RhshfEopLines.CountAsync();
        }
        await h.OffsetToCoreBankingAsync("GSA-025", quantityMt: 5m);
        await h.AnswerAsync(h.Message("GSA-025-SALE", "ORDINARY_SALE", quantityMt: 5m, settlementStatus: "CONFIRMED"));

        await using (var db = h.Ctx())
        {
            Assert.Equal(eops, await db.RhshfFinancingEops.CountAsync());
            Assert.Equal(eopLines, await db.RhshfEopLines.CountAsync());
        }
        // The only money core banking saw is the offset itself: no transfer to or from any savings or supplier account.
        Assert.Single(h.CbsRepayments());
        Assert.DoesNotContain(h.Sim.Calls, c => c.Method == "POST" && c.Path.Contains("savingsaccounts"));
        Assert.DoesNotContain(h.Sim.Calls, c => c.Method == "POST" && c.Path.Contains("accounttransfers"));
    }

    [Fact]
    public async Task DBINV_the_database_holds_one_allocation_per_portal_id_one_message_per_revision_and_the_quantity_invariant()
    {
        var h = await GrainHarness.StartAsync();
        await using var db = h.Ctx();
        var allocation = db.Model.FindEntityType(typeof(GrainAllocation))!;
        Assert.Contains(allocation.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual([nameof(GrainAllocation.PortalAllocationId)]));
        Assert.Contains(allocation.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual([nameof(GrainAllocation.ReservationId)]));
        Assert.Contains(allocation.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual([nameof(GrainAllocation.PostingInstructionId)]));
        Assert.True(allocation.FindProperty(nameof(GrainAllocation.Version))!.IsConcurrencyToken);
        var message = db.Model.FindEntityType(typeof(GrainAllocationMessage))!;
        Assert.Contains(message.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["GrainAllocationId", "Revision"]));
        var ledger = db.Model.FindEntityType(typeof(GrainQuantityLedger))!;
        Assert.Contains(ledger.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual([nameof(GrainQuantityLedger.BatchReference)]));
        Assert.True(ledger.FindProperty(nameof(GrainQuantityLedger.Version))!.IsConcurrencyToken);
        var design = db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model.FindEntityType(typeof(GrainQuantityLedger))!;
        Assert.Contains(design.GetCheckConstraints(), c => c.Name == "CK_GrainQuantityLedgers_WithinAccepted");
        Assert.Equal(3, ledger.FindProperty(nameof(GrainQuantityLedger.AcceptedMt))!.GetScale());
        Assert.Equal(2, allocation.FindProperty(nameof(GrainAllocation.AppliedAmount))!.GetScale());
        // The append-only children are flipped to Added when appended to a loaded allocation.
        Assert.Equal(PropertyAccessMode.Field, allocation.FindNavigation(nameof(GrainAllocation.Messages))!.GetPropertyAccessMode());
    }

    [Fact]
    public async Task LR_009_seam_the_e_WR_verification_and_valuation_link_once_and_never_swap()
    {
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-SEAM"));
        var wrv = Guid.NewGuid();
        var val = Guid.NewGuid();
        await using (var db = h.Ctx())
        {
            var a = await new GrainAllocationRepository(db).GetByPortalIdAsync("GSA-SEAM");
            Assert.True(a!.LinkEvidence(wrv, new string('a', 64), val, new string('b', 64), "Test", h.Clock.Now).IsSuccess);
            Assert.True(await new GrainAllocationRepository(db).TrySaveAsync());
        }
        await using (var db = h.Ctx())
        {
            var a = await new GrainAllocationRepository(db).GetByPortalIdAsync("GSA-SEAM");
            Assert.Equal(wrv, a!.WarehouseReceiptVerificationId);
            Assert.Equal(val, a.CommodityValuationId);
            Assert.True(a.LinkEvidence(Guid.NewGuid(), "x", null, null, "Test", h.Clock.Now).IsFailure);
            Assert.True(a.LinkEvidence(wrv, new string('a', 64), val, new string('b', 64), "Test", h.Clock.Now).IsSuccess);
        }
    }

    [Fact]
    public async Task LR_008_seam_the_e_WR_side_reads_the_one_allocation_register()
    {
        // CRMS-LR-008 values and pledges against GrainAllocation itself (no second allocation register): its lookup maps
        // the LR-007 route and reads the claimed tonnes from the exclusivity ledger.
        var h = await GrainHarness.StartAsync();
        await h.AnswerAsync(h.Message("GSA-LOOK", quantityMt: 10m));
        await h.AnswerAsync(h.Message("GSA-SALE", classification: "ORDINARY_SALE", quantityMt: 5m));
        await using var db = h.Ctx();
        var repo = new GrainAllocationRepository(db);
        var lookup = new CRMS.Application.Commodity.GrainAllocationRegisterLookup(repo);
        Assert.True(lookup.Wired);
        var offset = await lookup.FindAsync((await repo.GetByPortalIdAsync("GSA-LOOK"))!.Id);
        Assert.Equal(CRMS.Domain.Aggregates.Commodity.CommodityRoute.LoanOffset, offset!.Route);
        Assert.Equal(10m, offset.QuantityMt);
        Assert.Equal("EWR-1", offset.WarehouseReceiptNumber);
        var sale = await lookup.FindAsync((await repo.GetByPortalIdAsync("GSA-SALE"))!.Id);
        Assert.Equal(CRMS.Domain.Aggregates.Commodity.CommodityRoute.OrdinarySale, sale!.Route);
        Assert.Null(CRMS.Application.Commodity.GrainAllocationRegisterLookup.RouteOf(GmpSettlementRoute.Unclassified));
        Assert.Null(await lookup.FindAsync(Guid.NewGuid()));
        Assert.Equal(15m, await lookup.ClaimedTonnesAsync("afex", "ewr-1"));
        Assert.Equal(0m, await lookup.ClaimedTonnesAsync("AFEX", "EWR-OTHER"));
    }

    [Fact]
    public async Task EX_007_and_MIX_026_a_GMP_reservation_is_released_only_by_cancelling_its_allocation()
    {
        // One reservation ledger, two ways in: the mixed-repayment release (staff two-person, or the portal cancel) must not
        // free the room a GMP allocation holds, or the allocation would go on counting room the loan no longer gives it.
        var h = await GrainHarness.StartAsync(mixedOn: true);
        await h.AnswerAsync(h.Message("GSA-OWNED", quantityMt: 10m));
        var r = Assert.Single(await h.ReservationsAsync());
        await using (var db = h.Ctx())
        {
            var cancel = await h.M.PortalCancel(db).Handle(new CRMS.Application.Servicing.Mixed.CancelPortalGrainReservationCommand(
                h.CaseReference, "GSA-OWNED", new CRMS.Application.Servicing.Mixed.PortalGrainCancellationRequest(GrainHarness.Fac, "cancelled")));
            Assert.Equal(CRMS.Application.Servicing.Mixed.ReservationCancelDto.NotReleased, cancel.Data!.Decision);
            Assert.Contains("GMP allocation GSA-OWNED", cancel.Data.Message);
            var staff = await h.M.Release(db).RequestAsync(r.Id, "returned", CRMS.Infrastructure.Tests.Approvals.ApprovalHarness.Requester, "Requester");
            Assert.True(staff.IsFailure);
            Assert.Contains("GMP allocation GSA-OWNED", staff.Error);
        }
        Assert.Equal(RepaymentReservationStatus.Active, Assert.Single(await h.ReservationsAsync()).Status);
    }
}
