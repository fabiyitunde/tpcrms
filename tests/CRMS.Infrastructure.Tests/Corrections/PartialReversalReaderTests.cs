using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Tests.Cash;

namespace CRMS.Infrastructure.Tests.Corrections;

/// <summary>
/// A partial reversal (CRMS-LR-014 RC-004) leaves the original posting standing in part: confirmed, with the replacement core banking
/// posted in its place recorded on it. Every reader that looks at the original must take what stands, not the whole amount and not
/// nothing: the cash reconciliation, the portal's receipt, the shared reservation ledger and the reversal routes.
/// </summary>
public class PartialReversalReaderTests
{
    /// <summary>A collection-account receipt matched to the loan, approved, posted and reconciled.</summary>
    private static async Task<(CashHarness Cash, CorrectionHarness H, CashStatementLine Line, FinancialPostingInstruction Original)> PostedReceiptAsync(
        decimal amount, string reference)
    {
        var cash = await CashHarness.StartAsync();
        cash.Switches.On[FinancialSwitchNames.FinancialReversalEnabled] = null;
        cash.Switches.On[FinancialSwitchNames.CashHowToPayOnPortal] = null;
        Assert.True((await cash.ImportAsync(CashHarness.Csv(CashHarness.Row(reference, amount, payRef: cash.FacilityReference)))).IsSuccess);
        var line = await cash.LineAsync(reference);
        Assert.True((await cash.PutForwardAsync(line.Id)).IsSuccess);
        await cash.ApproveAndPostAsync(line.Id);
        await cash.ReconcileAsync();
        line = await cash.LineAsync(reference);
        Assert.Equal(CashReconciliationState.Reconciled, line.ReconciliationState);
        var h = new CorrectionHarness(cash.M);
        var original = await h.PostingAsync(line.PostingInstructionId!.Value);
        Assert.Equal(PostingStatus.Confirmed, original.Status);
        return (cash, h, line, original);
    }

    [Fact]
    public async Task RC_004_a_partial_reversal_leaves_the_original_confirmed_with_what_stands_and_never_marks_it_reversed()
    {
        var (_, h, _, original) = await PostedReceiptAsync(100_000m, "PART-1");

        var c = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 30_000m)).Data!.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        var after = await h.PostingAsync(original.Id);
        Assert.Equal(PostingStatus.Confirmed, after.Status);
        Assert.True(after.IsPartiallyReversed);
        Assert.Equal(70_000m, after.StandingAmount);
        Assert.Equal(70_000m, after.AmountOnLoan);
        Assert.Equal(c.ReplacementCbsTransactionId, after.StandingCbsTransactionId);
        Assert.Equal(c.PostingInstructionId, after.ReversedByInstructionId);
        Assert.Equal(100_000m, after.Amount);
        Assert.Contains(after.AuditTrail, a => a.Action == "PartiallyReversed");
        // The reversal instruction itself is confirmed, never marked reversed.
        Assert.Equal(PostingStatus.Confirmed, (await h.PostingAsync(c.PostingInstructionId!.Value)).Status);
    }

    [Fact]
    public async Task RC_004_and_CS_REV_cash_reconciliation_of_a_kept_receipt_partly_reversed_raises_no_reversal_mismatch()
    {
        var (cash, h, line, original) = await PostedReceiptAsync(100_000m, "PART-2");
        await h.ApproveAndRunAsync((await h.ReverseAsync(original, 30_000m)).Data!.Id);

        await cash.ReconcileAsync();

        Assert.DoesNotContain(await cash.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashReversalMismatch);
        Assert.DoesNotContain(await cash.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashAmountMismatch);
        Assert.Equal(CashReconciliationState.Reconciled, (await cash.LineAsync(line.Id)).ReconciliationState);
    }

    [Fact]
    public async Task RC_004_and_CS_REV_a_returned_receipt_partly_reversed_still_shows_what_stands()
    {
        var (cash, h, line, original) = await PostedReceiptAsync(100_000m, "PART-3");
        await h.ApproveAndRunAsync((await h.ReverseAsync(original, 30_000m)).Data!.Id);
        Assert.True((await cash.ImportAsync(CashHarness.Csv(CashHarness.Row("RT-PART-3", 100_000m, debit: true, returnOf: "PART-3", date: "2026-12-06")),
            "returns.csv")).IsSuccess);

        await cash.ReconcileAsync();
        var mismatch = Assert.Single(await cash.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashReversalMismatch
                                                                        && e.Status == ServicingExceptionStatus.Open);
        Assert.Contains("70,000.00", mismatch.Detail);
    }

    [Fact]
    public async Task RC_004_and_PT_CASH_the_portal_shows_a_partly_reversed_receipt_confirmed_for_what_stands()
    {
        var (cash, h, _, original) = await PostedReceiptAsync(100_000m, "PART-4");
        await h.ApproveAndRunAsync((await h.ReverseAsync(original, 30_000m)).Data!.Id);
        await cash.ReconcileAsync();

        await using var db = cash.Ctx();
        var r = Assert.Single((await cash.Portal(db).ReadAsync(new PortalServicingRequest(cash.FacilityReference, "FAC-1", null))).Data!.Receipts);
        Assert.Equal("CONFIRMED", r.Status);
        Assert.Equal(100_000m, r.Received);
        Assert.Equal(70_000m, r.Applied);
        Assert.Equal(30_000m, r.NotApplied);
    }

    [Fact]
    public async Task RC_004_and_MX_REV_the_shared_reservation_is_not_marked_reversed_while_part_of_its_posting_stands()
    {
        var (cash, h, line, original) = await PostedReceiptAsync(100_000m, "PART-5");
        var reservationId = (await cash.LineAsync(line.Id)).ReservationId!.Value;
        Assert.Equal(RepaymentReservationStatus.Consumed, (await cash.M.ReservationAsync(reservationId)).Status);

        await h.ApproveAndRunAsync((await h.ReverseAsync(original, 30_000m)).Data!.Id);
        await cash.M.CoordinateAsync();

        Assert.Null((await cash.M.ReservationAsync(reservationId)).ReversedAt);
    }
}
