using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Tests.Corrections;
using CRMS.Infrastructure.Tests.Mixed;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// The correction workflow's duplicate guards against real MySQL (CRMS-LR-014 REV-005 to REV-007, REV-023, CONC-COR, DOD-04, DOD-05,
/// DOD-09, DOD-13): the unique slot on a live correction per original and revision, the unique reversal slot on the posting instruction
/// per core banking transaction, and the concurrency tokens, behave as in production only on the real engine (the in-memory provider
/// enforces no unique index). Skipped unless CRMS_REALDB_TESTS=1 with Docker running, and they need the LR-014 migration; the same
/// guards are checked by hand on TEST.
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class ReversalRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public ReversalRealDbTests(MySqlRealDbFixture db) => _db = db;

    private async Task<CorrectionHarness> StartAsync()
    {
        var m = await MixedHarness.StartAsync(make: () => _db.CreateContext());
        var h = new CorrectionHarness(m);
        h.Switches.On[FinancialSwitchNames.FinancialReversalEnabled] = null;
        return h;
    }

    [SkippableFact]
    public async Task REV_007_and_CONC_COR_and_DOD_13_two_reversals_of_one_original_asked_at_once_leave_one_live_and_no_over_reversal()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await StartAsync();
        var original = await h.CashRepaymentAsync(500_000m, "RDB-REV-7");

        var results = await Task.WhenAll(h.ReverseAsync(original, 400_000m, key: "RDB-A"), h.ReverseAsync(original, 400_000m, key: "RDB-B"));

        Assert.Single(results, r => r.IsSuccess);
        await using var check = _db.CreateContext();
        var live = await check.FinancialCorrectionRequests.Where(c => c.FacilityId == h.FacilityId && c.ActiveSlotKey != null).ToListAsync();
        Assert.Single(live);
        Assert.Equal(400_000m, live.Sum(c => c.RequestedAmount));
    }

    [SkippableFact]
    public async Task REV_006_and_REV_R005_and_DOD_05_two_reversal_postings_of_one_transaction_raised_at_once_make_one()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await StartAsync();
        var original = await h.CashRepaymentAsync(120_000m, "RDB-REV-6");
        var txn = long.Parse(original.ExternalTransactionReference!);
        var a = await h.P.ApprovedAsync(ApprovalActionType.Reversal, 120_000m, "RDB-REV-6A", original: txn.ToString());
        var b = await h.P.ApprovedAsync(ApprovalActionType.Reversal, 120_000m, "RDB-REV-6B", original: txn.ToString());

        var results = await Task.WhenAll(
            h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.RepaymentReversal, 120_000m, a, "RDB-REV-6A", reverses: txn, reversesInstruction: original.Id)),
            h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.RepaymentReversal, 120_000m, b, "RDB-REV-6B", reverses: txn, reversesInstruction: original.Id)));

        Assert.Single(results, r => r.IsSuccess);
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.FinancialPostingInstructions.CountAsync(i => i.ReversesCbsTransactionId == txn && i.ReversalSlot != null));
    }

    [SkippableFact]
    public async Task REV_023_and_DOD_09_two_workers_carrying_out_one_approved_reversal_at_once_reverse_once_and_compensate_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await StartAsync();
        var original = await h.CashRepaymentAsync(90_000m, "RDB-REV-23");
        var c = (await h.ReverseAsync(original, 90_000m)).Data!;
        await h.ApproveAsync(c.Id);

        await Task.WhenAll(h.StepAsync(c.Id), h.StepAsync(c.Id));
        await h.StepAsync(c.Id);
        await h.StepAsync(c.Id);

        var txn = long.Parse(original.ExternalTransactionReference!);
        Assert.Equal(1, h.Sim.FindTransaction(txn)!.UndoCount);
        Assert.Single(await h.ReversalPostingsAsync());
        Assert.Equal(CorrectionStatus.Completed, (await h.ReadAsync(c.Id)).Status);
        Assert.Single((await h.MirrorAsync()).Where(e => e.CbsTransactionId == txn && e.EventType == Domain.Enums.LoanFinancialEventType.Reversal));
    }

    [SkippableFact]
    public async Task XEVID_the_same_file_twice_on_one_exception_is_refused_by_the_database()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await StartAsync();
        await using var db = h.Ctx();
        var raised = await h.Register(db).RaiseAsync(new RaiseFinancialExceptionCommand(h.FacilityId, FinancialExceptionCategory.HistoricalDataConflict,
            Domain.Enums.ServicingExceptionSeverity.Medium, "WET-1", null, null, "Opening balance differs", Approvals.ApprovalHarness.FcChecker, "Funmi"));
        Assert.True(raised.IsSuccess, raised.Error);
        var file = new ExceptionEvidenceFile("a.pdf", "application/pdf", "same bytes"u8.ToArray());

        var results = await Task.WhenAll(
            Add(h, raised.Data!.Exception.Id, file),
            Add(h, raised.Data.Exception.Id, file));

        Assert.Single(results, r => r);
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.FinancialExceptionEvidence.CountAsync(e => e.ExceptionId == raised.Data.Exception.Id));

        static async Task<bool> Add(CorrectionHarness h, Guid id, ExceptionEvidenceFile f)
        {
            await using var db = h.Ctx();
            return (await h.Register(db).AddEvidenceAsync(id, f, Approvals.ApprovalHarness.FcChecker, "Funmi")).IsSuccess;
        }
    }
}
