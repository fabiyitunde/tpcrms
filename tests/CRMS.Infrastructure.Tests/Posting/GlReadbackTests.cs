using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Posting;

/// <summary>
/// CRMS-LR-013 Stage G and §9-§10 (ORCH-G, GL-FIELDS, GL-BAL, REC4, EXC-POST): core banking's GL journal read back for
/// each posting and for every mirrored transaction in the nightly run, and every difference held for a person.
/// </summary>
public class GlReadbackTests
{
    private const decimal Pay = 100_000m;

    [Fact]
    public async Task CBS_018_and_CBS_R009_a_late_gl_journal_is_pending_not_reconciled_until_it_appears()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.JournalEntryDelay = TimeSpan.FromMinutes(10);

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        var stored = await h.ReadAsync(i.Id);
        Assert.Equal(PostingStatus.Confirmed, stored.Status);
        Assert.Equal(PostingGlStatus.Pending, stored.GlStatus);
        Assert.NotEqual(PostingReconciliationStatus.Reconciled, stored.ReconciliationStatus);
        Assert.Equal(PostingLifecycleStage.GLPending, stored.LifecycleStage());
        Assert.DoesNotContain(await h.ExceptionsAsync(), x => x.Status == ServicingExceptionStatus.Open);

        h.Clock.Now = h.Clock.Now.AddMinutes(11);
        await h.WorkAsync();

        stored = await h.ReadAsync(i.Id);
        Assert.Equal(PostingGlStatus.Confirmed, stored.GlStatus);
        Assert.Equal(PostingReconciliationStatus.Reconciled, stored.ReconciliationStatus);
    }

    [Fact]
    public async Task CBS_012_a_gl_journal_still_missing_is_delayed_then_missing_and_holds_the_posting()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.DropJournalEntries = true;
        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");
        Assert.Equal(PostingGlStatus.Pending, (await h.ReadAsync(i.Id)).GlStatus);

        h.Clock.Now = h.Clock.Now.AddMinutes(h.Settings.GlGraceMinutes + 1);
        await h.WorkAsync();
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingGlDelayed && x.Status == ServicingExceptionStatus.Open);
        Assert.NotEqual(PostingReconciliationStatus.Reconciled, (await h.ReadAsync(i.Id)).ReconciliationStatus);

        h.Clock.Now = h.Clock.Now.AddHours(h.Settings.GlMissingAfterHours);
        await h.WorkAsync();

        var stored = await h.ReadAsync(i.Id);
        Assert.Equal(PostingGlStatus.Hold, stored.GlStatus);
        Assert.Equal(PostingReconciliationStatus.Hold, stored.ReconciliationStatus);
        var exceptions = await h.ExceptionsAsync();
        var missing = Assert.Single(exceptions, x => x.ExceptionType == ServicingExceptionType.PostingGlEntryMissing && x.Status == ServicingExceptionStatus.Open);
        Assert.Equal(PostingExceptions.FinanceOwner, missing.Owner);
        Assert.DoesNotContain(exceptions, x => x.ExceptionType == ServicingExceptionType.PostingGlDelayed && x.Status == ServicingExceptionStatus.Open);
    }

    [Fact]
    public async Task CBS_013_a_duplicated_gl_journal_is_a_reconciliation_exception()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.DuplicateJournalNext = 1;

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        var stored = await h.ReadAsync(i.Id);
        Assert.Equal(PostingReconciliationStatus.Hold, stored.ReconciliationStatus);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingDuplicateGlJournal && x.Status == ServicingExceptionStatus.Open);
        await using var db = h.Ctx();
        Assert.Equal(GlReconciliationStatus.Duplicate, (await db.GlPostingReconciliations.SingleAsync(g => g.InstructionId == i.Id)).Status);
    }

    [Fact]
    public async Task CBS_014_and_GL_BAL_an_unbalanced_gl_journal_is_a_reconciliation_exception()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.UnbalancedJournalNext = 1;
        // A repayment that pays interest and principal writes three lines; one credit goes missing.
        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, 1_800_000m, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        Assert.Equal(PostingReconciliationStatus.Hold, (await h.ReadAsync(i.Id)).ReconciliationStatus);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingUnbalancedJournal && x.Status == ServicingExceptionStatus.Open);
    }

    [Fact]
    public async Task GL_FIELDS_journal_lines_outside_the_approved_account_mapping_are_held()
    {
        var h = await PostingHarness.StartAsync(mappings: false);
        // Finance names the GL account core banking's cash rule must debit: not the one the simulator's rule uses.
        var m = await h.ProposeMappingAsync(FinancialTransactionType.CashRepayment, debitGl: 999, credits: [11, 41, 42, 22]);
        Assert.True((await h.DecideMappingAsync(m.Data!.Id, true, PostingHarness.FcChecker)).IsSuccess);

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        Assert.Equal(PostingReconciliationStatus.Hold, (await h.ReadAsync(i.Id)).ReconciliationStatus);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingInvalidAccountMapping);
    }

    [Fact]
    public void GL_BAL_the_check_reads_the_totals_not_core_bankings_reversed_flag()
    {
        FineractJournalEntry E(long acct, string type, decimal amount, bool reversed = false) =>
            new(1, acct, null, null, null, null, type, amount, "L5", 9, reversed);

        Assert.Equal(GlReconciliationStatus.Matched, GlJournalCheck.Evaluate([E(12, "DEBIT", 100m), E(11, "CREDIT", 100m)], 100m, false).Status);
        Assert.Equal(GlReconciliationStatus.Missing, GlJournalCheck.Evaluate([], 100m, false).Status);
        Assert.Equal(GlReconciliationStatus.Unbalanced, GlJournalCheck.Evaluate([E(12, "DEBIT", 100m), E(11, "CREDIT", 90m)], 100m, false).Status);
        Assert.Equal(GlReconciliationStatus.Duplicate,
            GlJournalCheck.Evaluate([E(12, "DEBIT", 100m), E(11, "CREDIT", 100m), E(12, "DEBIT", 100m), E(11, "CREDIT", 100m)], 100m, false).Status);
        Assert.Equal(GlReconciliationStatus.AmountMismatch, GlJournalCheck.Evaluate([E(12, "DEBIT", 90m), E(11, "CREDIT", 90m)], 100m, false).Status);
        // A reversal: the original lines and their mirror, whichever way core banking flags them.
        Assert.Equal(GlReconciliationStatus.Matched, GlJournalCheck.Evaluate(
            [E(12, "DEBIT", 100m), E(11, "CREDIT", 100m), E(12, "CREDIT", 100m, true), E(11, "DEBIT", 100m, true)], 100m, true).Status);
        Assert.Equal(GlReconciliationStatus.Missing, GlJournalCheck.Evaluate([E(12, "DEBIT", 100m), E(11, "CREDIT", 100m)], 100m, true).Status);
    }

    [Fact]
    public async Task REC4_the_nightly_run_now_checks_the_gl_of_every_mirrored_transaction_including_ones_the_crms_did_not_post()
    {
        var h = await PostingHarness.StartAsync();
        h.Switches.On[FinancialSwitchNames.ServicingReadBackEnabled] = null;
        h.Switches.On[FinancialSwitchNames.ServicingReconciliationEnabled] = null;
        // A teller posting the CRMS never sent, journalled properly, and one whose journal core banking never wrote.
        h.Sim.Repay(h.Loan.Id, h.Sim.Today, 20_000m, null, paymentType: SimPaymentType.Cash);
        h.Sim.DropJournalEntries = true;
        var bare = h.Sim.Repay(h.Loan.Id, h.Sim.Today, 30_000m, null, paymentType: SimPaymentType.Cash).Value!;
        h.Sim.DropJournalEntries = false;

        // Off, the nightly run compares loan figures only, as before.
        await RunNightlyAsync(h);
        await using (var db = h.Ctx())
            Assert.Empty(await db.GlPostingReconciliations.ToListAsync());

        h.Switches.On[FinancialSwitchNames.GlReconciliationEnabled] = null;
        await RunNightlyAsync(h);
        h.Clock.Now = h.Clock.Now.AddHours(h.Settings.GlMissingAfterHours + 1);
        await RunNightlyAsync(h);

        await using var check = h.Ctx();
        var gl = await check.GlPostingReconciliations.ToListAsync();
        Assert.Contains(gl, g => g.Status == GlReconciliationStatus.Matched && g.ActualDebit == PostingHarness.Principal); // the disbursement
        Assert.Contains(gl, g => g.Status == GlReconciliationStatus.Matched && g.ActualDebit == 20_000m);
        Assert.Contains(gl, g => g.CbsTransactionId == bare.Id && g.Status == GlReconciliationStatus.Missing);
        var x = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.PostingGlEntryMissing);
        Assert.Equal($"GL:{h.Loan.Id}:{bare.Id}:{GlEntryKind.Original}:{ServicingExceptionType.PostingGlEntryMissing}", x.SubjectKey);
        // The read-back never clears it on its own.
        await RunNightlyAsync(h);
        Assert.Equal(ServicingExceptionStatus.Open, (await h.ExceptionsAsync()).Single(e => e.Id == x.Id).Status);
    }

    private static async Task RunNightlyAsync(PostingHarness h)
    {
        await using var db = h.Ctx();
        var core = h.Sim.CreateFineractDirectService();
        var servicing = new LoanServicingRepository(db);
        var postings = new FinancialPostingRepository(db);
        var writer = new ServicingPortalEventWriter(servicing, new Persistence.Repositories.Rhshf.RhshfCallbackAttemptRepository(db));
        var sync = new LoanServicingSync(core, servicing, writer, h.Switches, db, new ServicingReadBackSettings(),
            NullLogger<LoanServicingSync>.Instance, () => h.Clock.Now);
        var job = new ServicingReconciliationJob(servicing, new CreditFacilityRepository(db), sync, h.Switches, db,
            NullLogger<ServicingReconciliationJob>.Instance, new GlReconciliationService(core, postings, servicing, h.Settings, h.Clock), h.Orchestrator(db));
        // The GL check takes its own clock from the run; move the simulator's journal clock with the test's.
        var run = await job.RunAsync(ServicingReconciliationTrigger.Manual, null, "test");
        Assert.NotNull(run);
    }
}
