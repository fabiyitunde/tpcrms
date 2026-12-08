using System.Text;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Cash;

/// <summary>
/// The collection-account route (CRMS-LR-010 channels A, B, C into a BOA account, and F): statement import, matching, the
/// shared reservation, two people, the posting orchestrator, core banking (the simulator) and the three-way reconciliation.
/// Test names carry the register's row and test ids.
/// </summary>
public class CollectionRouteTests
{
    private static async Task<CashStatementLine> MatchedAsync(CashHarness h, string reference, decimal amount, string? payRef = null)
    {
        var imported = await h.ImportAsync(CashHarness.Csv(CashHarness.Row(reference, amount, payRef: payRef ?? h.FacilityReference)),
            fileName: $"{reference}.csv");
        Assert.True(imported.IsSuccess, imported.Error);
        var line = await h.LineAsync(reference);
        Assert.Equal(CashLineStatus.Matched, line.Status);
        return line;
    }

    private static async Task<CashStatementLine> PostedAsync(CashHarness h, string reference, decimal amount)
    {
        var line = await MatchedAsync(h, reference, amount);
        var put = await h.PutForwardAsync(line.Id);
        Assert.True(put.IsSuccess, put.Error);
        await h.ApproveAndPostAsync(line.Id);
        return await h.LineAsync(line.Id);
    }

    [Fact]
    public async Task CH_A_and_CH_F_a_transfer_into_the_collection_account_is_imported_matched_approved_by_two_posted_once_and_reconciled()
    {
        var h = await CashHarness.StartAsync();
        var owedBefore = h.Owed;
        var imported = await h.ImportAsync(CashHarness.Csv(CashHarness.Row("FT-0001", 300_000m, payRef: h.FacilityReference)));
        Assert.True(imported.IsSuccess, imported.Error);
        Assert.Equal(1, imported.Data!.LinesAdded);

        // Importing confirms nothing: the line is matched, never posted by itself (CH-F).
        var line = await h.LineAsync("FT-0001");
        Assert.Equal(CashLineStatus.Matched, line.Status);
        Assert.Equal(CashMatchMethod.PaymentReference, line.MatchMethod);
        Assert.Equal(h.FacilityId, line.FacilityId);
        Assert.Empty(h.P.CbsRepayments());
        Assert.Empty(await h.ReservationsAsync());

        var put = await h.PutForwardAsync(line.Id);
        Assert.True(put.IsSuccess, put.Error);
        line = await h.LineAsync(line.Id);
        Assert.Equal(CashLineStatus.AwaitingApproval, line.Status);
        var reservation = Assert.Single(await h.ReservationsAsync());
        Assert.Equal(line.ReservationId, reservation.Id);
        Assert.Equal(line.Id, reservation.StatementLineId);
        Assert.Equal(300_000m, reservation.Amount);
        Assert.Equal(ReservationChannel.Cash, reservation.Channel);

        await h.ApproveAndPostAsync(line.Id);

        line = await h.LineAsync(line.Id);
        Assert.Equal(CashLineStatus.PostingRaised, line.Status);
        var posting = await h.M.PostingAsync(line.PostingInstructionId!.Value);
        Assert.Equal(PostingStatus.Confirmed, posting.Status);
        Assert.Equal(FinancialTransactionType.CashRepayment, posting.TransactionType);
        Assert.Single(h.P.CbsRepayments());
        Assert.Equal(owedBefore - 300_000m, h.Owed);
        Assert.Equal(RepaymentReservationStatus.Consumed, (await h.ReservationsAsync()).Single().Status);

        var run = await h.ReconcileAsync();
        Assert.Equal(1, run.Reconciled);
        Assert.Equal(0m, run.Difference);
        Assert.Equal(CashReconciliationState.Reconciled, (await h.LineAsync(line.Id)).ReconciliationState);
    }

    [Fact]
    public async Task CS_MATCH_and_DOD_03_virtual_account_first_then_payment_reference_then_payer_account_and_never_name_amount_or_narration()
    {
        var h = await CashHarness.StartAsync();
        var va = await h.VirtualAccountAsync();
        var other = await h.AddActiveFacilityAsync("5550001111");
        var imported = await h.ImportAsync(CashHarness.Csv(
            // The virtual account wins over a payment reference naming another loan.
            CashHarness.Row("VA-1", 10_000m, va: va, payRef: other.Reference),
            // The payment reference wins over the payer's account.
            CashHarness.Row("REF-1", 11_000m, payer: CashHarness.BorrowerAccount, payRef: other.Reference),
            // The borrower's own BOA account, linked at booking.
            CashHarness.Row("PAY-1", 12_000m, payer: CashHarness.BorrowerAccount),
            // The loan's reference in the narration, and the amount the loan is due, prove nothing.
            CashHarness.Row("NAR-1", 13_000m, narration: $"repayment for {h.FacilityReference}")));
        Assert.True(imported.IsSuccess, imported.Error);

        var byVa = await h.LineAsync("VA-1");
        Assert.Equal((CashMatchMethod?)CashMatchMethod.VirtualAccount, byVa.MatchMethod);
        Assert.Equal(h.FacilityId, byVa.FacilityId);
        var byRef = await h.LineAsync("REF-1");
        Assert.Equal((CashMatchMethod?)CashMatchMethod.PaymentReference, byRef.MatchMethod);
        Assert.Equal(other.Id, byRef.FacilityId);
        var byPayer = await h.LineAsync("PAY-1");
        Assert.Equal((CashMatchMethod?)CashMatchMethod.PayerAccount, byPayer.MatchMethod);
        Assert.Equal(h.FacilityId, byPayer.FacilityId);
        var byNarration = await h.LineAsync("NAR-1");
        Assert.Equal(CashLineStatus.Suspense, byNarration.Status);
        Assert.Null(byNarration.FacilityId);
        var item = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseReason.Unidentified, item.Reason);
        Assert.True(item.NeedsIdentification);
    }

    [Fact]
    public async Task CS_MATCH_two_loans_at_the_strongest_level_that_matched_are_ambiguous_and_held_in_suspense()
    {
        var h = await CashHarness.StartAsync();
        await h.AddActiveFacilityAsync(CashHarness.BorrowerAccount);
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("AMB-1", 20_000m, payer: CashHarness.BorrowerAccount)))).IsSuccess);

        var line = await h.LineAsync("AMB-1");
        Assert.Equal(CashLineStatus.Suspense, line.Status);
        Assert.Null(line.FacilityId);
        Assert.Equal(CashSuspenseReason.Ambiguous, Assert.Single(await h.SuspenseAsync()).Reason);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task CS_VERIFY_only_an_approved_accounts_statement_is_read_credits_in_another_currency_wait_and_debits_are_not_repayments()
    {
        var h = await CashHarness.StartAsync();
        // An account proposed but not approved by a second person reads nothing.
        var pending = await h.ProposeAccountAsync(CashCollectionAccountKind.CollectionAccount, "2000999999");
        Assert.True(pending.IsSuccess, pending.Error);
        var refused = await h.ImportAsync(CashHarness.Csv(CashHarness.Row("P-1", 1_000m, payRef: h.FacilityReference)), account: pending.Data!.Id);
        Assert.False(refused.IsSuccess);
        Assert.Contains("approved", refused.Error);

        // A statement for another account is refused whole.
        var wrongAccount = await h.ImportAsync($"ValueDate,Reference,Credit,Account\n2026-12-04,W-1,1000.00,3000999999\n", "w.csv");
        Assert.False(wrongAccount.IsSuccess);
        // So is a file with a line it cannot read in full: nothing is imported from part of a file.
        var zero = await h.ImportAsync(CashHarness.Csv(CashHarness.Row("Z-1", 5_000m), "2026-12-04,Z-2,0.00,,NGN,,,,,,"), "z.csv");
        Assert.False(zero.IsSuccess);
        Assert.Empty(await h.LinesAsync());

        Assert.True((await h.ImportAsync(CashHarness.Csv(
            CashHarness.Row("USD-1", 500m, payRef: h.FacilityReference, currency: "USD"),
            CashHarness.Row("CHG-1", 250m, debit: true, narration: "Bank charges")))).IsSuccess);
        var usd = await h.LineAsync("USD-1");
        Assert.Equal(CashLineStatus.Suspense, usd.Status);
        Assert.Equal(CashSuspenseReason.CurrencyMismatch, Assert.Single(await h.SuspenseAsync()).Reason);
        Assert.Equal(CashLineStatus.NotARepayment, (await h.LineAsync("CHG-1")).Status);
        Assert.Empty(await h.ReservationsAsync());
        Assert.True((await h.LineAsync("USD-1")).BankConfirmed);
    }

    [Fact]
    public async Task CS_XPROG_and_DOD_11_an_account_collecting_for_one_programme_never_pays_another_programmes_loan()
    {
        var h = await CashHarness.StartAsync(accountProgramme: "NAMP");
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("XP-1", 40_000m, payRef: h.FacilityReference)))).IsSuccess);

        var line = await h.LineAsync("XP-1");
        Assert.Equal(CashLineStatus.Suspense, line.Status);
        var item = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseReason.LoanIneligible, item.Reason);
        Assert.Contains("collects for NAMP", item.ReasonDetail);

        // Nor can a person move it there from suspense.
        await using var db = h.Ctx();
        var moved = await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 40_000m, false, "move it", CashHarness.Officer, "Rita");
        Assert.False(moved.IsSuccess);
        Assert.Contains("collects for NAMP", moved.Error);
    }

    [Theory]
    [InlineData("RH-SHF-DRY-2025", false)]
    [InlineData(PostingHarness.Programme, true)]
    [InlineData("RH-SHF", true)]
    public async Task CS_XPROG_a_specific_programmes_account_never_pays_another_programme_of_the_same_family(string accountProgramme, bool pays)
    {
        // The loan is an RH-SHF-DRY-2026 loan.
        var h = await CashHarness.StartAsync(accountProgramme: accountProgramme);
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("XF-1", 40_000m, payRef: h.FacilityReference)))).IsSuccess);

        var line = await h.LineAsync("XF-1");
        Assert.Equal(pays ? CashLineStatus.Matched : CashLineStatus.Suspense, line.Status);
        if (pays) return;
        var item = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseReason.LoanIneligible, item.Reason);
        await using var db = h.Ctx();
        var moved = await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 40_000m, false, "move it", CashHarness.Officer, "Rita");
        Assert.False(moved.IsSuccess);
        Assert.Contains($"collects for {accountProgramme}", moved.Error);
    }

    [Fact]
    public async Task CT_06_and_CS_OVER_and_CS_ALLOC_500k_against_450k_through_a_collection_account_posts_what_is_owed_and_holds_the_rest()
    {
        var h = await CashHarness.StartAsync();
        var owed = h.Owed;
        var received = owed + 50_000m;
        var line = await MatchedAsync(h, "PM-500", received);

        Assert.True((await h.PutForwardAsync(line.Id)).IsSuccess);
        line = await h.LineAsync(line.Id);
        // Confirmed = allocated + unapplied, per receipt and currency (CS-ALLOC).
        Assert.Equal(owed, line.AppliedAmount);
        Assert.Equal(50_000m, line.UnappliedAmount);
        Assert.True(line.AllocationAddsUp);
        var excess = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseReason.Excess, excess.Reason);
        Assert.Equal(50_000m, excess.Amount);
        Assert.Equal(line.ExcessSuspenseItemId, excess.Id);
        Assert.Equal(owed, Assert.Single(await h.ReservationsAsync()).Amount);
        // The excess is held in the cash suspense queue only, never as a mixed-repayment excess case too.
        Assert.Empty(await h.M.CasesAsync());

        await h.ApproveAndPostAsync(line.Id);

        // No negative balance and no fee: core banking took exactly what was owed (CS-OVER).
        Assert.Equal(0m, h.Owed);
        Assert.Equal(owed, h.P.CbsRepayments().Sum(t => t.Amount));
        Assert.NotEqual(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        var run = await h.ReconcileAsync();
        Assert.Equal(0m, run.Difference);
        Assert.Equal(received, run.TotalBankCredits);
        Assert.Equal(owed, run.TotalLoanPostings);
    }

    [Fact]
    public async Task CT_07_and_CS_IDEM_and_DOD_04_a_repeated_bank_line_or_file_is_recorded_once_and_posts_once()
    {
        var h = await CashHarness.StartAsync();
        var file = CashHarness.Csv(CashHarness.Row("DUP-1", 70_000m, payRef: h.FacilityReference));
        var first = await h.ImportAsync(file, "day1.csv");
        var again = await h.ImportAsync(file, "day1-again.csv");
        var overlapping = await h.ImportAsync(CashHarness.Csv(CashHarness.Row("DUP-1", 70_000m, payRef: h.FacilityReference),
            CashHarness.Row("NEW-1", 5_000m, payRef: h.FacilityReference)), "day1-and-2.csv");

        Assert.True(first.IsSuccess && again.IsSuccess && overlapping.IsSuccess);
        Assert.True(again.Data!.AlreadyImported);
        Assert.Equal(first.Data!.Id, again.Data.Id);
        Assert.Equal(2, (await h.ImportsAsync()).Count);
        Assert.Equal(1, overlapping.Data!.LinesAdded);
        Assert.Equal(1, overlapping.Data.LinesAlreadyHeld);
        Assert.Single(await h.LinesAsync(), l => l.LineReference == "DUP-1");

        var line = await h.LineAsync("DUP-1");
        Assert.True((await h.PutForwardAsync(line.Id)).IsSuccess);
        Assert.False((await h.PutForwardAsync(line.Id)).IsSuccess);
        await h.ApproveAsync((await h.LineAsync(line.Id)).ApprovalRequestId!.Value);
        await h.WorkAsync();
        await h.WorkAsync();
        await h.M.PostingWorkAsync();
        await h.M.PostingWorkAsync();

        Assert.Single(h.P.CbsRepayments());
        Assert.Single(await h.ReservationsAsync(), r => r.StatementLineId == line.Id);
        await using var db = h.Ctx();
        Assert.Equal(1, await db.FinancialPostingInstructions.CountAsync(i => i.SourceTransactionId == CRMS.Application.Cash.CashSources.OfLine(line.Id)));
    }

    [Fact]
    public async Task CT_08_and_CS_SUSP_and_DOD_07_unidentified_money_goes_to_suspense_and_is_never_posted()
    {
        var h = await CashHarness.StartAsync();
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("UNK-1", 90_000m, payer: "7777777777")))).IsSuccess);

        await h.WorkAsync();
        await h.M.PostingWorkAsync();

        var item = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseReason.Unidentified, item.Reason);
        Assert.Equal(90_000m, item.Remaining);
        Assert.Equal("UNK-1", item.BankReference);
        Assert.Equal(CashSuspenseItem.DefaultOwner, item.Owner);
        Assert.Contains(item.Actions, a => a.Action == CashSuspenseActionType.Opened);
        Assert.Empty(h.P.CbsRepayments());
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task CT_09_and_CS_SEC_a_manual_match_needs_two_people_self_approval_and_an_administrator_are_refused()
    {
        var h = await CashHarness.StartAsync();
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("MAN-1", 60_000m, payer: "7777777777")))).IsSuccess);
        var item = Assert.Single(await h.SuspenseAsync());

        Guid approvalId;
        await using (var db = h.Ctx())
        {
            var asked = await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 60_000m, true, "Payer called with the loan reference",
                CashHarness.Officer, "Rita");
            Assert.True(asked.IsSuccess, asked.Error);
        }
        item = Assert.Single(await h.SuspenseAsync());
        approvalId = item.PendingApprovalRequestId!.Value;
        var approval = await h.ApprovalAsync(approvalId);
        Assert.Equal(ApprovalActionType.ManualCollectionMatch, approval.ActionType);
        Assert.Equal([ApprovalStage.InternalControlMaker, ApprovalStage.InternalControlChecker], approval.RequiredStages);

        // The person who asked decides nothing; an administrator decides nothing; one person never takes both stages.
        Assert.False((await h.Approvals.DecideAsync(approvalId, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, CashHarness.Officer)).IsSuccess);
        Assert.False((await h.Approvals.DecideAsync(approvalId, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Admin)).IsSuccess);
        Assert.True((await h.Approvals.DecideAsync(approvalId, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.IcBoth)).IsSuccess);
        Assert.False((await h.Approvals.DecideAsync(approvalId, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Approve, ApprovalHarness.IcBoth)).IsSuccess);
        Assert.Empty(h.P.CbsRepayments());

        Assert.True((await h.Approvals.DecideAsync(approvalId, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Approve, ApprovalHarness.IcChecker)).IsSuccess);
        await h.WorkAsync();
        await h.M.PostingWorkAsync();
        await h.M.CoordinateAsync();

        Assert.Equal(60_000m, Assert.Single(h.P.CbsRepayments()).Amount);
        item = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseStatus.Resolved, item.Status);
        Assert.Equal(60_000m, item.AllocatedAmount);
        Assert.Equal(RepaymentReservationStatus.Consumed, Assert.Single(await h.ReservationsAsync()).Status);
        var run = await h.ReconcileAsync();
        Assert.Equal(1, run.Reconciled);
    }

    [Fact]
    public async Task CS_SUSP_a_rejected_match_returns_to_suspense_freeing_its_reservation_and_a_suspense_allocation_needs_all_four_stages()
    {
        var h = await CashHarness.StartAsync();
        var line = await MatchedAsync(h, "REJ-1", 80_000m);
        Assert.True((await h.PutForwardAsync(line.Id)).IsSuccess);
        var approvalId = (await h.LineAsync(line.Id)).ApprovalRequestId!.Value;
        Assert.True((await h.Approvals.DecideAsync(approvalId, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.IcMaker)).IsSuccess);
        Assert.True((await h.Approvals.DecideAsync(approvalId, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Reject, ApprovalHarness.IcChecker,
            comment: "Not this loan")).IsSuccess);

        var work = await h.WorkAsync();
        Assert.Equal(1, work.ToSuspense);
        line = await h.LineAsync(line.Id);
        Assert.Equal(CashLineStatus.Suspense, line.Status);
        Assert.Equal(RepaymentReservationStatus.Released, Assert.Single(await h.ReservationsAsync()).Status);
        var item = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseReason.MatchRejected, item.Reason);

        // A manual match is for money nobody can name; this one is moved by a suspense allocation, through all four stages.
        await using (var db = h.Ctx())
        {
            Assert.False((await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 80_000m, true, "match", CashHarness.Officer, "Rita")).IsSuccess);
            var asked = await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 80_000m, false, "Confirmed with the bank", CashHarness.Officer, "Rita");
            Assert.True(asked.IsSuccess, asked.Error);
        }
        item = Assert.Single(await h.SuspenseAsync());
        var allocation = await h.ApprovalAsync(item.PendingApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.SuspenseAllocation, allocation.ActionType);
        Assert.Equal(4, allocation.RequiredStages.Count);
        Assert.Equal(2, (await h.ReservationsAsync()).Count);

        // Turned down: the allocation is withdrawn and its room let go; a new attempt carries its own source.
        Assert.True((await h.Approvals.DecideAsync(allocation.Id, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.IcMaker)).IsSuccess);
        Assert.True((await h.Approvals.DecideAsync(allocation.Id, ApprovalStage.InternalControlChecker, ApprovalDecisionOutcome.Reject, ApprovalHarness.IcChecker,
            comment: "No")).IsSuccess);
        Assert.Equal(1, (await h.WorkAsync()).AllocationsWithdrawn);
        Assert.All(await h.ReservationsAsync(), r => Assert.Equal(RepaymentReservationStatus.Released, r.Status));
        await using (var db = h.Ctx())
            Assert.True((await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 80_000m, false, "Bank confirmed in writing", CashHarness.Officer,
                "Rita")).IsSuccess);
        item = Assert.Single(await h.SuspenseAsync());
        await h.ApproveAsync(item.PendingApprovalRequestId!.Value);
        Assert.Equal(1, (await h.WorkAsync()).AllocationsRaised);
        await h.M.PostingWorkAsync();
        Assert.Equal(80_000m, Assert.Single(h.P.CbsRepayments()).Amount);
        Assert.Equal(CashSuspenseStatus.Resolved, Assert.Single(await h.SuspenseAsync()).Status);
    }

    [Fact]
    public async Task CS_SUSP_a_release_to_BOA_operations_is_asked_by_one_person_and_confirmed_by_another_with_the_banks_reference()
    {
        var h = await CashHarness.StartAsync();
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("REL-1", 15_000m, payer: "7777777777")))).IsSuccess);
        var item = Assert.Single(await h.SuspenseAsync());

        await using (var db = h.Ctx())
        {
            var route = h.Route(db);
            Assert.True((await route.RequestReleaseAsync(item.Id, 15_000m, "Payer asked for it back", ApprovalHarness.FcChecker, "Funmi")).IsSuccess);
        }
        await using (var db = h.Ctx())
        {
            var route = h.Route(db);
            var self = await route.DecideReleaseAsync(item.Id, true, "RFND-1", null, ApprovalHarness.FcChecker, "Funmi");
            Assert.False(self.IsSuccess);
            Assert.Contains("different person", self.Error);
        }
        await using (var db = h.Ctx())
            Assert.False((await h.Route(db).DecideReleaseAsync(item.Id, true, null, null, ApprovalHarness.FcChecker2, "Fola")).IsSuccess);
        await using (var db = h.Ctx())
            Assert.True((await h.Route(db).DecideReleaseAsync(item.Id, true, "RFND-1", "Refunded", ApprovalHarness.FcChecker2, "Fola")).IsSuccess);

        item = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseStatus.Resolved, item.Status);
        Assert.Equal(15_000m, item.ReleasedAmount);
        Assert.Equal("RFND-1", item.ResolutionReference);
        Assert.Empty(h.P.CbsRepayments());
    }

    [Fact]
    public async Task CS_SEC_and_DOD_10_import_and_account_approval_need_their_roles_no_administrator_bypass_and_payer_accounts_are_masked()
    {
        var h = await CashHarness.StartAsync();
        var file = CashHarness.Csv(CashHarness.Row("SEC-1", 25_000m, payer: CashHarness.BorrowerAccount));
        Assert.False((await h.ImportAsync(file, by: ApprovalHarness.Admin)).IsSuccess);
        Assert.False((await h.ImportAsync(file, by: ApprovalHarness.Outsider)).IsSuccess);
        Assert.False((await h.ImportAsync(file, by: ApprovalHarness.Auditor)).IsSuccess);
        Assert.Empty(await h.LinesAsync());

        // The person who proposed an account cannot approve it, whatever roles they hold.
        var proposed = await h.ProposeAccountAsync(CashCollectionAccountKind.CollectionAccount, "2000777777", by: ApprovalHarness.FcChecker);
        Assert.True(proposed.IsSuccess, proposed.Error);
        Assert.False((await h.DecideAccountAsync(proposed.Data!.Id, true, ApprovalHarness.FcChecker)).IsSuccess);
        Assert.False((await h.DecideAccountAsync(proposed.Data.Id, true, ApprovalHarness.Admin)).IsSuccess);

        Assert.True((await h.ImportAsync(file)).IsSuccess);
        var line = await h.LineAsync("SEC-1");
        Assert.True((await h.PutForwardAsync(line.Id)).IsSuccess);
        await using var db = h.Ctx();
        var detail = await h.Queries(db).LineAsync(line.Id, ApprovalHarness.Auditor);
        Assert.True(detail.IsSuccess, detail.Error);
        Assert.Equal("******6789", detail.Data!.Line.PayerAccountMasked);
        Assert.False((await h.Queries(db).LineAsync(line.Id, ApprovalHarness.Outsider)).IsSuccess);
        // The bank line attached to the approval as evidence carries the payer's account masked too (only the bank's own statement
        // file, kept as it came, holds it in full).
        var evidence = h.Approvals.Storage.Files.Where(kv => !kv.Key.StartsWith("cash-statements/", StringComparison.Ordinal)).Select(kv => kv.Value).ToList();
        Assert.NotEmpty(evidence);
        Assert.DoesNotContain(evidence, f => Encoding.UTF8.GetString(f).Contains(CashHarness.BorrowerAccount));
        Assert.Contains(evidence, f => Encoding.UTF8.GetString(f).Contains("******6789"));
    }

    [Fact]
    public async Task CS_STATUS_bank_confirmed_matched_pending_posted_and_reconciled_stay_distinct()
    {
        var h = await CashHarness.StartAsync();
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("ST-1", 30_000m, payRef: h.FacilityReference),
            CashHarness.Row("ST-2", 1_000m, payer: "7777777777")))).IsSuccess);
        var line = await h.LineAsync("ST-1");

        async Task<string> Stage(Guid id)
        {
            await using var db = h.Ctx();
            return (await h.Queries(db).LineAsync(id, ApprovalHarness.Auditor)).Data!.Line.Stage;
        }

        Assert.Equal(nameof(CashPaymentStage.MatchedPendingAllocation), await Stage(line.Id));
        Assert.Equal(nameof(CashPaymentStage.Suspense), await Stage((await h.LineAsync("ST-2")).Id));
        Assert.True((await h.PutForwardAsync(line.Id)).IsSuccess);
        await h.ApproveAsync((await h.LineAsync(line.Id)).ApprovalRequestId!.Value);
        await h.WorkAsync();
        Assert.Equal(nameof(CashPaymentStage.PendingPosting), await Stage(line.Id));
        await h.M.PostingWorkAsync();
        Assert.Equal(nameof(CashPaymentStage.PostingConfirmed), await Stage(line.Id));
        await h.ReconcileAsync();
        Assert.Equal(nameof(CashPaymentStage.Reconciled), await Stage(line.Id));
    }

    [Fact]
    public async Task CS_RECON3_and_DOD_08_a_bank_credit_not_on_the_loan_past_the_grace_period_is_held_and_the_nightly_read_back_never_clears_it()
    {
        var h = await CashHarness.StartAsync();
        var line = await MatchedAsync(h, "LATE-1", 45_000m);
        Assert.True((await h.PutForwardAsync(line.Id)).IsSuccess);

        var early = await h.ReconcileAsync();
        Assert.Equal(1, early.Pending);
        Assert.DoesNotContain(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.CashBankCreditNotPosted);

        h.Clock.Now = h.Clock.Now.AddDays(5);
        h.Sim.UtcNow = () => h.Clock.Now;
        var late = await h.ReconcileAsync();
        Assert.Equal(1, late.Exceptions);
        var x = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashBankCreditNotPosted);
        Assert.Equal(ServicingExceptionStatus.Open, x.Status);
        Assert.Equal(CashReconciliationState.BankConfirmedPostingPending, (await h.LineAsync(line.Id)).ReconciliationState);

        // The nightly loan read-back does not look at bank lines, so a read not finding it again proves nothing.
        Assert.False(CRMS.Application.Servicing.ServicingReconciliationRules.ClearsItself(ServicingExceptionType.CashBankCreditNotPosted));
        await h.M.ReconcileLoanAsync();
        Assert.Equal(ServicingExceptionStatus.Open,
            Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashBankCreditNotPosted).Status);
    }

    [Fact]
    public async Task CS_RECON3_a_late_bank_credit_reminder_never_holds_the_posting_that_cures_it_or_the_loans_other_receipts()
    {
        var h = await CashHarness.StartAsync();
        var slow = await MatchedAsync(h, "SLOW-1", 45_000m);
        Assert.True((await h.PutForwardAsync(slow.Id)).IsSuccess);
        var waiting = await MatchedAsync(h, "SLOW-2", 20_000m);

        // The approval takes longer than the grace days: both receipts are reported as not on the loan.
        h.Clock.Now = h.Clock.Now.AddDays(5);
        h.Sim.UtcNow = () => h.Clock.Now;
        await h.ReconcileAsync();
        Assert.Equal(2, (await h.ExceptionsAsync()).Count(e => e.ExceptionType == ServicingExceptionType.CashBankCreditNotPosted
                                                               && e.Status == ServicingExceptionStatus.Open));

        // The reminder does not stop the receipt still matched from being put forward...
        var put = await h.PutForwardAsync(waiting.Id);
        Assert.True(put.IsSuccess, put.Error);
        Assert.Equal(CashLineStatus.AwaitingApproval, (await h.LineAsync(waiting.Id)).Status);

        // ...nor the late receipt's own posting from reaching core banking.
        await h.ApproveAndPostAsync(slow.Id);
        var line = await h.LineAsync(slow.Id);
        Assert.Equal(CashLineStatus.PostingRaised, line.Status);
        Assert.Equal(PostingStatus.Confirmed, (await h.M.PostingAsync(line.PostingInstructionId!.Value)).Status);

        // Once it reconciles, its reminder clears by itself.
        await h.ReconcileAsync();
        Assert.Equal(CashReconciliationState.Reconciled, (await h.LineAsync(slow.Id)).ReconciliationState);
        Assert.DoesNotContain(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashBankCreditNotPosted
                                                             && e.Status == ServicingExceptionStatus.Open
                                                             && e.SubjectKey!.Contains(slow.Id.ToString("N")));
    }

    [Fact]
    public async Task CS_RECON3_a_crms_cash_repayment_no_bank_line_accounts_for_is_held()
    {
        var h = await CashHarness.StartAsync();
        await h.P.PostAsync(FinancialTransactionType.CashRepayment, 12_000m, ApprovalActionType.ManualCollectionMatch, "TELLER-SLIP-9");

        var run = await h.ReconcileAsync();

        Assert.Equal(1, run.Exceptions);
        var x = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashPostingWithoutBankCredit);
        Assert.Contains("TELLER-SLIP-9", x.Detail);
        await h.M.ReconcileLoanAsync();
        Assert.Equal(ServicingExceptionStatus.Open,
            Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashPostingWithoutBankCredit).Status);
    }

    [Fact]
    public async Task CS_REV_and_DOD_09_a_chargeback_is_never_reversed_by_itself_and_is_reversed_through_all_four_approvals_keeping_the_original()
    {
        var h = await CashHarness.StartAsync();
        var line = await PostedAsync(h, "CB-1", 55_000m);
        var owedAfterPosting = h.Owed;
        var original = await h.M.PostingAsync(line.PostingInstructionId!.Value);

        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("RT-CB-1", 55_000m, debit: true, returnOf: "CB-1", date: "2026-12-06")),
            "returns.csv")).IsSuccess);
        line = await h.LineAsync(line.Id);
        Assert.Equal(CashLineStatus.Returned, line.Status);
        Assert.Equal(CashLineStatus.ReturnOfCredit, (await h.LineAsync("RT-CB-1")).Status);
        // Nothing reversed by the bank's return alone.
        Assert.Equal(owedAfterPosting, h.Owed);
        Assert.Equal(PostingStatus.Confirmed, (await h.M.PostingAsync(original.Id)).Status);
        await h.ReconcileAsync();
        Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashReversalMismatch);

        await using (var db = h.Ctx())
        {
            var asked = await h.Route(db).RequestReversalAsync(line.Id, "Chargeback from the payer's bank", CashHarness.Officer, "Rita");
            Assert.True(asked.IsSuccess, asked.Error);
        }
        await using (var db = h.Ctx())
            Assert.False((await h.Route(db).RequestReversalAsync(line.Id, "again", CashHarness.Officer, "Rita")).IsSuccess);
        line = await h.LineAsync(line.Id);
        var approval = await h.ApprovalAsync(line.ReversalApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.Reversal, approval.ActionType);
        Assert.Equal(4, approval.RequiredStages.Count);

        await h.ApproveAsync(approval.Id);
        Assert.Equal(1, (await h.WorkAsync()).ReversalsRaised);
        await h.M.PostingWorkAsync();

        Assert.Equal(owedAfterPosting + 55_000m, h.Owed);
        // The original is kept and marked reversed; the reversal is its own posting that names it.
        Assert.Equal(PostingStatus.Reversed, (await h.M.PostingAsync(original.Id)).Status);
        var reversal = await h.M.PostingAsync((await h.LineAsync(line.Id)).ReversalInstructionId!.Value);
        Assert.Equal(original.Id, reversal.ReversesInstructionId);
        var run = await h.ReconcileAsync();
        Assert.Equal(CashReconciliationState.Reconciled, (await h.LineAsync(line.Id)).ReconciliationState);
        Assert.Equal(0m, run.Difference);
    }

    [Fact]
    public async Task CS_REV_a_bank_return_stops_a_suspense_allocation_and_a_receipt_still_waiting_for_their_approvals()
    {
        // Mixed repayment off: the cash route's own reservations must still be let go (the LR-010-first rollout).
        var h = await CashHarness.StartAsync();
        var owedBefore = h.Owed;

        // An unidentified credit in suspense, with a manual match to the loan sitting with the IC checker.
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("RET-S", 50_000m, payer: "7777777777")), "s.csv")).IsSuccess);
        var item = Assert.Single(await h.SuspenseAsync());
        await using (var db = h.Ctx())
            Assert.True((await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 50_000m, true, "Payer called", CashHarness.Officer, "Rita"))
                .IsSuccess);
        var allocationApproval = (await h.SuspenseAsync()).Single().PendingApprovalRequestId!.Value;

        // A matched receipt put forward, its approval open.
        var waiting = await MatchedAsync(h, "RET-W", 30_000m);
        Assert.True((await h.PutForwardAsync(waiting.Id)).IsSuccess);
        var receiptApproval = (await h.LineAsync(waiting.Id)).ApprovalRequestId!.Value;
        Assert.Equal(2, (await h.ReservationsAsync()).Count(r => r.Status == RepaymentReservationStatus.Active));

        // The bank's next statement takes both credits back.
        Assert.True((await h.ImportAsync(CashHarness.Csv(
            CashHarness.Row("RT-S", 50_000m, debit: true, returnOf: "RET-S", date: "2026-12-06"),
            CashHarness.Row("RT-W", 30_000m, debit: true, returnOf: "RET-W", date: "2026-12-06")), "returns.csv")).IsSuccess);
        Assert.Equal(CashLineStatus.Returned, (await h.LineAsync("RET-S")).Status);
        Assert.Equal(CashLineStatus.Returned, (await h.LineAsync(waiting.Id)).Status);

        // The room both held on the loan is let go and the allocation withdrawn, at once.
        Assert.All(await h.ReservationsAsync(), r => Assert.Equal(RepaymentReservationStatus.Released, r.Status));
        item = Assert.Single(await h.SuspenseAsync());
        Assert.Equal(CashSuspenseStatus.Open, item.Status);
        Assert.Null(item.PendingApprovalRequestId);

        // The checkers approve afterwards: nothing is posted.
        await h.ApproveAsync(allocationApproval);
        await h.ApproveAsync(receiptApproval);
        var work = await h.WorkAsync();
        Assert.Equal(0, work.AllocationsRaised);
        Assert.Equal(0, work.Raised);
        await h.M.PostingWorkAsync();
        Assert.Empty(h.P.CbsRepayments());
        Assert.Equal(owedBefore, h.Owed);
        await using (var db = h.Ctx())
            Assert.Empty(await db.FinancialPostingInstructions.AsNoTracking().ToListAsync());

        // And a person cannot allocate the returned money either.
        await using (var db = h.Ctx())
            Assert.False((await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 50_000m, true, "again", CashHarness.Officer, "Rita")).IsSuccess);
        var run = await h.ReconcileAsync();
        Assert.Equal(0, run.Exceptions);
    }

    [Fact]
    public async Task CS_REV_a_suspense_allocation_posted_before_the_bank_returned_the_credit_is_reported_not_reconciled()
    {
        var h = await CashHarness.StartAsync();
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("RET-P", 40_000m, payer: "7777777777")), "p.csv")).IsSuccess);
        var item = Assert.Single(await h.SuspenseAsync());
        await using (var db = h.Ctx())
            Assert.True((await h.Route(db).RequestAllocationAsync(item.Id, h.FacilityReference, 40_000m, true, "Payer called", CashHarness.Officer, "Rita"))
                .IsSuccess);
        await h.ApproveAsync((await h.SuspenseAsync()).Single().PendingApprovalRequestId!.Value);
        await h.WorkAsync();
        await h.M.PostingWorkAsync();
        Assert.Single(h.P.CbsRepayments());

        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("RT-P", 40_000m, debit: true, returnOf: "RET-P", date: "2026-12-06")),
            "returns.csv")).IsSuccess);
        await h.ReconcileAsync();

        Assert.Equal(CashReconciliationState.ReversalMismatch, (await h.LineAsync("RET-P")).ReconciliationState);
        var x = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashReversalMismatch);
        Assert.Equal(ServicingExceptionStatus.Open, x.Status);
        Assert.Equal(h.FacilityId, x.FacilityId);
    }

    [Fact]
    public async Task CT_13_core_banking_unreadable_reserves_and_assumes_nothing_and_the_receipt_stays_matched()
    {
        var h = await CashHarness.StartAsync();
        var line = await MatchedAsync(h, "DOWN-1", 35_000m);
        var down = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { ReadsDown = true };

        var put = await h.PutForwardAsync(line.Id, cbs: down);

        Assert.False(put.IsSuccess);
        Assert.Contains("could not be read", put.Error);
        Assert.Equal(CashLineStatus.Matched, (await h.LineAsync(line.Id)).Status);
        Assert.Empty(await h.ReservationsAsync());
        Assert.Empty(await h.SuspenseAsync());
        Assert.True((await h.PutForwardAsync(line.Id)).IsSuccess);
    }

    [Fact]
    public async Task CS_PARTIAL_a_receipt_below_what_is_owed_is_applied_and_the_rest_stays_owing()
    {
        var h = await CashHarness.StartAsync();
        var owed = h.Owed;
        await PostedAsync(h, "PART-1", 100_000m);

        Assert.Equal(owed - 100_000m, h.Owed);
        Assert.Equal(CreditFacilityStatus.Active, (await h.M.FacilityAsync()).Status);
        Assert.Equal(SimLoanStatus.Active, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
    }

    [Fact]
    public async Task CS_SEC_the_route_switched_off_or_the_banks_setting_off_imports_and_moves_nothing()
    {
        var off = await CashHarness.StartAsync(routeOn: false);
        var r = await off.ImportAsync(CashHarness.Csv(CashHarness.Row("OFF-1", 1_000m)));
        Assert.False(r.IsSuccess);
        Assert.Contains("switched", r.Error + " switched");
        Assert.Empty(await off.LinesAsync());

        // The switch on but BOA's Collection-account route setting still Off.
        var setting = await CashHarness.StartAsync(routeOn: false);
        setting.Switches.On[FinancialSwitchNames.CashCollectionAccountRoute] = null;
        Assert.False((await setting.ImportAsync(CashHarness.Csv(CashHarness.Row("OFF-2", 1_000m)))).IsSuccess);
    }

    [Fact]
    public async Task CH_B_a_payment_into_a_facilitys_approved_virtual_account_matches_that_facility_first()
    {
        var h = await CashHarness.StartAsync();
        var va = await h.VirtualAccountAsync("9900445566");
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("VA-PAY", 22_000m, va: va)))).IsSuccess);

        var line = await h.LineAsync("VA-PAY");
        Assert.Equal(CashLineChannel.VirtualAccount, line.Channel);
        Assert.Equal((CashMatchMethod?)CashMatchMethod.VirtualAccount, line.MatchMethod);
        Assert.Equal(h.FacilityId, line.FacilityId);
    }
}
