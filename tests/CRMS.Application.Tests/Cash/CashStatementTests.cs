using CRMS.Application.Cash;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using System.Text;

namespace CRMS.Application.Tests.Cash;

/// <summary>Bank statement reading (CRMS-LR-010 channel F) and the receipt's own rules (CS-STATUS, CS-ALLOC, CS-SUSP).</summary>
public class CashStatementTests
{
    private const string Mt940 = """
        :20:STMT2026120401
        :25:BOANGLA/2000123456
        :28C:00341/001
        :60F:C261203NGN1000000,00
        :61:2612041204C450000,00NTRFRHS-AB12CD34-C1//FT26120400001
        :86:/EREF/RHS-AB12CD34-C1/ACCT/0123456789/ORDP/Alliedsoft Limited/REMI/Loan repayment
        :61:2612041204C25000,00NCSHNONREF//FT26120400002
        :86:Cash deposit at Ikeja branch
        :61:2612051205RC25000,00NRTINONREF//FT26120500003
        :86:/RTRN/FT26120400002/REMI/Returned unpaid
        :62F:C261205NGN1450000,00
        -
        """;

    [Fact]
    public void CH_F_an_MT940_statement_is_read_with_its_account_balances_lines_payer_reference_and_returns()
    {
        var r = CashStatementParsers.Parse("statement.sta", Encoding.UTF8.GetBytes(Mt940));

        Assert.True(r.IsSuccess, r.IsFailure ? r.Error : null);
        var s = r.Value;
        Assert.Equal(CashStatementFormat.Mt940, s.Format);
        Assert.Equal("2000123456", s.AccountNumber);
        Assert.Equal("NGN", s.Currency);
        Assert.Equal("00341/001", s.StatementNumber);
        Assert.Equal(1_000_000m, s.OpeningBalance);
        Assert.Equal(1_450_000m, s.ClosingBalance);
        Assert.Equal(3, s.Lines.Count);

        var transfer = s.Lines[0];
        Assert.Equal("FT26120400001", transfer.LineReference);
        Assert.Equal(450_000m, transfer.Amount);
        Assert.Equal(CashLineDirection.Credit, transfer.Direction);
        Assert.Equal("RHS-AB12CD34-C1", transfer.PaymentReference);
        Assert.Equal("0123456789", transfer.PayerAccountNumber);
        Assert.Equal(CashLineChannel.Transfer, transfer.Channel);
        Assert.Equal(new DateOnly(2026, 12, 4), transfer.ValueDate);

        Assert.Equal(CashLineChannel.BranchDeposit, s.Lines[1].Channel);
        var returned = s.Lines[2];
        Assert.Equal(CashLineDirection.Debit, returned.Direction);
        Assert.Equal("FT26120400002", returned.ReturnOfReference);
    }

    [Fact]
    public void CH_F_a_CSV_statement_is_read_by_header_name_with_credit_and_debit_columns()
    {
        var csv = "Value Date,Tran Ref,Credit Amount,Debit Amount,Payer Account,Customer Reference,Remarks\n" +
                  "04/12/2026,FT-1,\"450,000.00\",,0123456789,RHS-1-C1,repayment\n" +
                  "05/12/2026,CHG-1,,250.00,,,charges\n";
        var r = CashStatementParsers.Parse("s.csv", Encoding.UTF8.GetBytes(csv));

        Assert.True(r.IsSuccess, r.IsFailure ? r.Error : null);
        Assert.Equal(2, r.Value.Lines.Count);
        Assert.Equal(450_000m, r.Value.Lines[0].Amount);
        Assert.Equal("RHS-1-C1", r.Value.Lines[0].PaymentReference);
        Assert.Equal(CashLineDirection.Debit, r.Value.Lines[1].Direction);
    }

    [Theory]
    [InlineData("ValueDate,Reference,Credit\n2026-12-04,FT-1,0.00\n")]
    [InlineData("ValueDate,Reference,Credit\n2026-12-04,FT-1,10.005\n")]
    [InlineData("ValueDate,Reference,Credit\nnot a date,FT-1,10.00\n")]
    [InlineData("ValueDate,Reference,Credit\n2026-12-04,,10.00\n")]
    [InlineData("Reference,Credit\nFT-1,10.00\n")]
    [InlineData("ValueDate,Reference,Credit\n2026-12-04,FT-1,-10.00\n")]
    public void CS_VERIFY_a_file_with_any_line_it_cannot_read_in_full_is_refused_whole(string csv)
    {
        Assert.True(CashStatementParsers.Parse("s.csv", Encoding.UTF8.GetBytes(csv)).IsFailure);
    }

    private static (CashStatementImport Import, CashStatementLine Line) Line(decimal amount = 500_000m)
    {
        var account = CashCollectionAccount.Propose(CashCollectionAccountKind.CollectionAccount, "BOA", "2000123456", "Collections", "NGN", null, null, null,
            null, "RH-SHF", Guid.NewGuid(), "Femi", DateTime.UtcNow).Value;
        var import = CashStatementImport.Start(account, CashStatementFormat.Csv, "s.csv", "abc", 10, null, "NGN", null, null, null, null, null,
            Guid.NewGuid(), "Rita", DateTime.UtcNow, "corr");
        var line = CashStatementLine.Read(import, 1, new CashStatementLineData("FT-1", new DateOnly(2026, 12, 4), null, amount, CashLineDirection.Credit,
            "NGN", "0123456789", "Payer", null, null, "RHS-1", null, null, CashLineChannel.Transfer), DateTime.UtcNow);
        return (import, line);
    }

    [Fact]
    public void CS_ALLOC_a_receipt_put_forward_is_split_into_applied_and_unapplied_that_add_up_and_is_reserved_only_once()
    {
        var (_, line) = Line();
        Assert.True(line.Match(Guid.NewGuid(), "RHS-1", CashMatchMethod.PaymentReference, "payment reference RHS-1", null, DateTime.UtcNow).IsSuccess);
        Assert.True(line.IsMatchedAndUnreserved);
        Assert.False(line.PutForward(Guid.NewGuid(), "APR-1", Guid.Empty, 450_000m, DateTime.UtcNow).IsSuccess);
        Assert.False(line.PutForward(Guid.NewGuid(), "APR-1", Guid.NewGuid(), 500_000.01m, DateTime.UtcNow).IsSuccess);

        Assert.True(line.PutForward(Guid.NewGuid(), "APR-1", Guid.NewGuid(), 450_000m, DateTime.UtcNow).IsSuccess);
        Assert.Equal(450_000m, line.AppliedAmount);
        Assert.Equal(50_000m, line.UnappliedAmount);
        Assert.True(line.AllocationAddsUp);
        Assert.False(line.IsMatchedAndUnreserved);
        Assert.False(line.ReserveForMixed(Guid.NewGuid(), 450_000m, DateTime.UtcNow).IsSuccess);
        Assert.Equal("******6789", line.PayerAccountMasked);
    }

    [Fact]
    public void CS_MATCH_a_manual_match_never_happens_on_the_line_itself_and_only_credits_match()
    {
        var (_, line) = Line();
        Assert.False(line.Match(Guid.NewGuid(), "RHS-1", CashMatchMethod.Manual, "by hand", null, DateTime.UtcNow).IsSuccess);
        Assert.Equal(CashLineStatus.Received, line.Status);
    }

    [Fact]
    public void CS_STATUS_the_payment_stage_keeps_bank_confirmed_posted_and_reconciled_apart()
    {
        var (_, line) = Line();
        Assert.Equal(CashPaymentStage.BankConfirmed, CashPaymentStages.Of(line, null));
        line.Match(Guid.NewGuid(), "RHS-1", CashMatchMethod.PaymentReference, "ref", null, DateTime.UtcNow);
        Assert.Equal(CashPaymentStage.MatchedPendingAllocation, CashPaymentStages.Of(line, null));
        line.PutForward(Guid.NewGuid(), "APR-1", Guid.NewGuid(), 500_000m, DateTime.UtcNow);
        line.RaisePosting(Guid.NewGuid(), "EXT-1", DateTime.UtcNow);
        Assert.Equal(CashPaymentStage.PendingPosting, CashPaymentStages.Of(line, PostingStatus.Queued));
        Assert.Equal(CashPaymentStage.PostingUnknown, CashPaymentStages.Of(line, PostingStatus.Unknown));
        Assert.Equal(CashPaymentStage.PostingConfirmed, CashPaymentStages.Of(line, PostingStatus.Confirmed));
        line.RecordReconciliation(CashReconciliationState.AmountMismatch, "differs", DateTime.UtcNow);
        Assert.Equal(CashPaymentStage.ReconciliationHold, CashPaymentStages.Of(line, PostingStatus.Confirmed));
        line.RecordReconciliation(CashReconciliationState.Reconciled, "ok", DateTime.UtcNow);
        Assert.Equal(CashPaymentStage.Reconciled, CashPaymentStages.Of(line, PostingStatus.Confirmed));
        Assert.Equal(CashPaymentStage.Rejected, CashPaymentStages.Of(line, PostingStatus.Failed));
        line.MarkReturned(Guid.NewGuid(), DateTime.UtcNow);
        Assert.Equal(CashPaymentStage.ReversalPending, CashPaymentStages.Of(line, PostingStatus.Confirmed));
        Assert.Equal(CashPaymentStage.Reversed, CashPaymentStages.Of(line, PostingStatus.Reversed));
    }

    [Fact]
    public void CS_SUSP_suspense_money_is_never_edited_each_step_is_appended_and_a_release_needs_a_second_person()
    {
        var (_, line) = Line(90_000m);
        var item = CashSuspenseItem.Open(line, 90_000m, CashSuspenseReason.Unidentified, "nothing names a loan", null, null, DateTime.UtcNow);
        var maker = Guid.NewGuid();
        Assert.False(item.RequestRelease(100_000m, maker, "Rita", "too much", DateTime.UtcNow).IsSuccess);
        Assert.False(item.RequestRelease(10_000m, maker, "Rita", " ", DateTime.UtcNow).IsSuccess);
        Assert.True(item.RequestRelease(10_000m, maker, "Rita", "payer asked", DateTime.UtcNow).IsSuccess);
        Assert.Equal(80_000m, item.Remaining);
        Assert.False(item.DecideRelease(true, maker, "Rita", "RF-1", null, DateTime.UtcNow).IsSuccess);
        Assert.True(item.DecideRelease(true, Guid.NewGuid(), "Funmi", "RF-1", null, DateTime.UtcNow).IsSuccess);
        Assert.Equal(10_000m, item.ReleasedAmount);
        Assert.Equal(90_000m, item.Amount);
        Assert.Equal([CashSuspenseActionType.Opened, CashSuspenseActionType.ReleaseRequested, CashSuspenseActionType.ReleaseConfirmed],
            item.Actions.OrderBy(a => a.Sequence).Select(a => a.Action));
        // Each allocation attempt has its own source id.
        var first = item.BeginAllocation();
        Assert.NotEqual(first, item.BeginAllocation());
    }

    [Fact]
    public void C1_a_payment_notice_is_recorded_unverified_and_refuses_bad_figures()
    {
        Assert.True(CashPaymentNotice.Record("N-1", Guid.NewGuid(), "RHS-1", "RHS-1", "FAC-1", 0m, "NGN", new DateOnly(2026, 12, 4), null, null, null, null,
            DateTime.UtcNow, "c").IsFailure);
        Assert.True(CashPaymentNotice.Record("N-1", Guid.NewGuid(), "RHS-1", "RHS-1", "FAC-1", 10.001m, "NGN", new DateOnly(2026, 12, 4), null, null, null,
            null, DateTime.UtcNow, "c").IsFailure);
        Assert.True(CashPaymentNotice.Record("N-1", Guid.NewGuid(), "RHS-1", "RHS-1", "FAC-1", 10m, "NGN", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
            null, null, null, null, DateTime.UtcNow, "c").IsFailure);
        var ok = CashPaymentNotice.Record("N-1", Guid.NewGuid(), "RHS-1", "RHS-1", "FAC-1", 10m, "NGN", new DateOnly(2026, 12, 4), "FT-1", null, null, null,
            DateTime.UtcNow, "c");
        Assert.True(ok.IsSuccess);
        Assert.Equal(CashPaymentNoticeStatus.Received, ok.Value.Status);
        Assert.Equal(CashPaymentStage.NotificationReceived, CashPaymentStages.Of(ok.Value));
    }
}
