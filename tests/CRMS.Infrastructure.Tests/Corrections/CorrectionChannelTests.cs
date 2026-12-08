using CRMS.Application.Cash;
using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Tests.Cash;
using CRMS.Infrastructure.Tests.Grain;

namespace CRMS.Infrastructure.Tests.Corrections;

/// <summary>The correction workflow on the grain and cash routes (CRMS-LR-014 §8, §9; TYPE-GRAIN, TYPE-CASH, REV-011, REV-013, CS-REV).</summary>
public class CorrectionChannelTests
{
    [Fact]
    public async Task REV_013_and_TYPE_GRAIN_and_REV_R011_and_DOD_10_a_reconciled_grain_offset_reversed_holds_its_tonnes_and_never_releases_them_by_itself()
    {
        var g = await GrainHarness.StartAsync();
        g.Switches.On[FinancialSwitchNames.FinancialReversalEnabled] = null;
        var a = await g.OffsetToCoreBankingAsync("GSA-COR-1", quantityMt: 5m);
        Assert.True(a.Status is GrainAllocationStatus.Reconciled or GrainAllocationStatus.Posted, a.Status.ToString());
        var h = new CorrectionHarness(g.M) { Grain = (db, cbs) => g.Service(db, cbs) };
        var original = await h.PostingAsync(a.PostingInstructionId!.Value);
        var owedBefore = h.Owed;

        // A reversal request alone releases nothing.
        var asked = await h.ReverseAsync(original, original.Amount, reason: CorrectionReasonCode.GrainOffsetInvalid);
        Assert.True(asked.IsSuccess, asked.Error);
        Assert.Equal(5m, (await g.LedgerAsync("GMP-B1"))!.OffsetMt);
        Assert.Contains((await h.ReadAsync(asked.Data!.Id)).AuditTrail, x => x.Note?.Contains("REV-011") == true);
        // Partial reversal of grain is refused: tonnes cannot be split.
        Assert.False((await h.ReverseAsync(original, 100_000m, key: "PART")).IsSuccess);

        var c = await h.ApproveAndRunAsync(asked.Data.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.Equal(owedBefore + original.Amount, h.Owed);
        a = await g.AllocationAsync("GSA-COR-1");
        Assert.Equal(GrainAllocationStatus.Reversed, a.Status);
        Assert.Equal(5m, a.HeldQuantityMt);
        var ledger = (await g.LedgerAsync("GMP-B1"))!;
        Assert.Equal(5m, ledger.HeldMt);
        Assert.Equal(0m, ledger.OffsetMt);
        Assert.Contains(c.AuditTrail, x => x.Action == "GrainHeld");
    }

    [Fact]
    public async Task CS_REV_and_DOD_09_a_suspense_allocation_posted_before_the_bank_returned_the_credit_is_reversed_through_the_correction_workflow()
    {
        var cash = await CashHarness.StartAsync();
        cash.Switches.On[FinancialSwitchNames.FinancialReversalEnabled] = null;
        Assert.True((await cash.ImportAsync(CashHarness.Csv(CashHarness.Row("RET-C", 40_000m, payer: "7777777777")), "p.csv")).IsSuccess);
        var item = Assert.Single(await cash.SuspenseAsync());
        await using (var db = cash.Ctx())
            Assert.True((await cash.Route(db).RequestAllocationAsync(item.Id, cash.FacilityReference, 40_000m, true, "Payer called", CashHarness.Officer, "Rita"))
                .IsSuccess);
        await cash.ApproveAsync((await cash.SuspenseAsync()).Single().PendingApprovalRequestId!.Value);
        await cash.WorkAsync();
        await cash.M.PostingWorkAsync();
        var owedAfterPosting = cash.Owed;
        Assert.True((await cash.ImportAsync(CashHarness.Csv(CashHarness.Row("RT-C", 40_000m, debit: true, returnOf: "RET-C", date: "2026-12-06")),
            "returns.csv")).IsSuccess);
        await cash.ReconcileAsync();
        var mismatch = Assert.Single(await cash.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashReversalMismatch);
        var line = await cash.LineAsync("RET-C");

        var h = new CorrectionHarness(cash.M);
        Application.Common.ApplicationResult<IReadOnlyList<CorrectionDto>> asked;
        await using (var db = cash.Ctx())
            asked = await cash.Route(db).RequestReturnedCreditReversalAsync(line.Id, null, "The bank recalled it on 6 Dec", CorrectionHarness.Evidence(),
                CashHarness.Officer, "Rita Requester", h.Service(db));
        Assert.True(asked.IsSuccess, asked.Error);
        var requested = Assert.Single(asked.Data!);
        Assert.Equal(mismatch.Id, requested.SubjectExceptionId);
        Assert.Equal("CashReturn", requested.SourceKind);
        Assert.Equal(4, (await cash.Approvals.ReadAsync(requested.ApprovalRequestId!.Value)).RequiredStages.Count);

        // The receipt's own reversal difference never holds the reversal that settles it.
        var c = await h.ApproveAndRunAsync(requested.Id);
        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.Equal(owedAfterPosting + 40_000m, cash.Owed);
        await cash.ReconcileAsync();
        Assert.DoesNotContain(await cash.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.CashReversalMismatch
                                                                 && e.Status == ServicingExceptionStatus.Open);
        Assert.Contains(await cash.AuditAsync(), x => x.Action == "CorrectionRequested");
        // Asked again: nothing stands, nothing more is reversed.
        await using (var db = cash.Ctx())
            Assert.False((await cash.Route(db).RequestReturnedCreditReversalAsync(line.Id, null, "again", CorrectionHarness.Evidence(), CashHarness.Officer,
                "Rita Requester", h.Service(db))).IsSuccess);
    }

    [Fact]
    public async Task CS_REV_a_receipt_that_was_never_returned_has_no_returned_credit_reversal()
    {
        var cash = await CashHarness.StartAsync();
        cash.Switches.On[FinancialSwitchNames.FinancialReversalEnabled] = null;
        Assert.True((await cash.ImportAsync(CashHarness.Csv(CashHarness.Row("KEEP-1", 10_000m, payer: "5555555555")), "k.csv")).IsSuccess);
        var line = await cash.LineAsync("KEEP-1");
        var h = new CorrectionHarness(cash.M);

        await using var db = cash.Ctx();
        var r = await cash.Route(db).RequestReturnedCreditReversalAsync(line.Id, null, "why", CorrectionHarness.Evidence(), CashHarness.Officer, "Rita",
            h.Service(db));

        Assert.False(r.IsSuccess);
        Assert.Contains("bank took back", r.Error);
    }
}
