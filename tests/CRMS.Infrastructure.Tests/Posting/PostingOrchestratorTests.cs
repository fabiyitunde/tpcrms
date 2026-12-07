using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Tests.Approvals;

namespace CRMS.Infrastructure.Tests.Posting;

/// <summary>
/// CRMS-LR-013 (CRMSQA#17): the posting rules CBS-R001 to CBS-R010 and the mandatory tests CBS-001 to CBS-030, against
/// the core banking simulator and the real approval engine. Each test is named after the IDs it evidences.
/// </summary>
public class PostingOrchestratorTests
{
    private const decimal Pay = 100_000m;

    [Fact]
    public async Task CBS_001_and_CBS_R001_a_valid_authorised_posting_is_confirmed_by_core_banking_and_reconciled()
    {
        var h = await PostingHarness.StartAsync();

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        Assert.Equal(PostingStatus.Confirmed, i.Status);
        var tx = Assert.Single(h.CbsRepayments());
        Assert.Equal(i.IdempotencyKey, tx.ExternalId);
        Assert.Equal(Pay, tx.Amount);
        Assert.Equal(tx.Id.ToString(), i.ExternalTransactionReference);
        var stored = await h.ReadAsync(i.Id);
        var confirmation = Assert.Single(stored.Confirmations);
        Assert.Equal("Loan read-back", confirmation.Source);
        Assert.Equal(PostingApprovalStatus.Verified, stored.ApprovalStatus);
        Assert.Equal(PostingGlStatus.Confirmed, stored.GlStatus);
        Assert.Equal(PostingReconciliationStatus.Reconciled, stored.ReconciliationStatus);
        Assert.Equal(PostingLifecycleStage.Reconciled, stored.LifecycleStage());
        Assert.Single(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_R001_a_success_answer_core_banking_cannot_show_is_never_confirmed()
    {
        var h = await PostingHarness.StartAsync();
        var cbs = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.SaidCommitted(r)) };
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));

        var sent = await h.SendAsync(submitted.Value.Id, cbs);

        Assert.Equal(PostingStatus.Sent, sent.Value.Status);
        Assert.Null(sent.Value.ConfirmedAt);
        Assert.Empty(h.CbsRepayments());
        // After the settle time the read-back still cannot find it: raised for a person, never confirmed.
        h.Clock.Now = h.Clock.Now.AddMinutes(h.Settings.UnknownSettleMinutes + 1);
        await h.ResolveAsync(submitted.Value.Id, cbs);
        Assert.Equal(PostingStatus.Sent, (await h.ReadAsync(submitted.Value.Id)).Status);
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingMissingFromCoreBanking
                                                         && x.Status == ServicingExceptionStatus.Open);
    }

    [Fact]
    public async Task CBS_002_and_CBS_R002_a_posting_whose_approval_is_not_complete_is_blocked()
    {
        var h = await PostingHarness.StartAsync();
        // Raised and submitted, but nobody has decided it yet.
        var id = await h.Approvals.SubmittedAsync(ApprovalActionType.ManualCollectionMatch, Pay, h.FacilityId);
        var version = (await h.Approvals.ReadAsync(id)).Version;

        var r = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, (id, version), "CBS-TXN-1"));

        Assert.True(r.IsFailure);
        Assert.Contains("approval does not allow", r.Error);
        Assert.Empty(h.PostingCalls());
        // And with no approval at all, an instruction cannot even be made.
        var none = FinancialPostingInstruction.Create(h.Draft(FinancialTransactionType.CashRepayment, Pay, (Guid.Empty, 1), "X") with
            { ApprovalRequestId = null }, PostingHarness.Poster, "p", DateTime.UtcNow);
        Assert.True(none.IsFailure);
    }

    [Fact]
    public async Task CBS_003_and_CBS_R003_a_posting_for_the_wrong_facility_is_blocked()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");

        // The approval is for one loan; the instruction names another.
        var r = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1",
            facilityId: h.OtherFacilityId, facilityReference: h.OtherFacilityReference, programme: "NAMP"));

        Assert.True(r.IsFailure);
        Assert.Contains("different loan", r.Error);
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_004_and_CBS_R004_a_posting_naming_another_borrower_is_blocked()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");

        var r = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1", borrower: "FAC-2"));

        Assert.True(r.IsFailure);
        Assert.Contains("legal borrower", r.Error);
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_005_and_CBS_R006_a_posting_above_the_approved_amount_is_blocked()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");

        var r = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay + 1m, approval, "BANK-1"));

        Assert.True(r.IsFailure);
        Assert.Contains("more than the", r.Error);
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_R006_a_repayment_above_what_the_loan_owes_is_stopped_before_core_banking_could_make_it_overpaid()
    {
        var h = await PostingHarness.StartAsync(principal: 300_000m);
        var owed = h.Loan.TotalOutstanding;
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, owed + 50_000m, "BANK-9");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, owed + 50_000m, approval, "BANK-9"));
        Assert.True(submitted.IsSuccess, submitted.Error);

        var sent = await h.SendAsync(submitted.Value.Id);

        Assert.True(sent.IsFailure);
        Assert.Contains("excess-value", sent.Error);
        Assert.Equal(PostingStatus.Failed, (await h.ReadAsync(submitted.Value.Id)).Status);
        Assert.Empty(h.CbsRepayments());
        Assert.NotEqual(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.Loan.Id)!.Status);
    }

    [Fact]
    public async Task CBS_006_and_CBS_R007_the_same_instruction_twice_gives_one_effective_posting()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var draft = h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1");

        var first = await h.SubmitAsync(draft);
        var second = await h.SubmitAsync(draft);
        Assert.Equal(first.Value.Id, second.Value.Id);

        Assert.True((await h.SendAsync(first.Value.Id)).IsSuccess);
        var again = await h.SendAsync(first.Value.Id);

        Assert.True(again.IsFailure);
        Assert.Single(h.CbsRepayments());
        Assert.Single(h.PostingCalls());
        // The approval is used once: a second source on the same approval is refused.
        var other = await h.SubmitAsync(draft with { SourceTransactionId = "BANK-2" });
        Assert.True(other.IsFailure);
        Assert.Contains("already used", other.Error);
    }

    [Fact]
    public async Task CBS_007_concurrent_sends_of_one_instruction_do_not_double_post()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));

        // Worker B reads the queued instruction; worker A sends it first; then B tries from what it read.
        await using var dbB = h.Ctx();
        var workerB = h.Orchestrator(dbB);
        var seenByB = await new Persistence.Repositories.Servicing.FinancialPostingRepository(dbB).GetAsync(submitted.Value.Id);
        Assert.Equal(PostingStatus.Queued, seenByB!.Status);

        Assert.True((await h.SendAsync(submitted.Value.Id)).IsSuccess);
        var b = await workerB.SendAsync(submitted.Value.Id);

        Assert.True(b.IsFailure);
        Assert.Single(h.CbsRepayments());
        Assert.Single(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_007_never_two_postings_in_flight_on_one_loan()
    {
        var h = await PostingHarness.StartAsync();
        var lost = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };
        var a = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var b = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-2");
        var first = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, a, "BANK-1"));
        var second = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, b, "BANK-2"));

        await h.SendAsync(first.Value.Id, lost);
        Assert.Equal(PostingStatus.Unknown, (await h.ReadAsync(first.Value.Id)).Status);
        var waits = await h.SendAsync(second.Value.Id);

        Assert.True(waits.IsFailure);
        Assert.Contains("in flight", waits.Error);
        Assert.Equal(PostingStatus.Queued, (await h.ReadAsync(second.Value.Id)).Status);
        Assert.Empty(h.CbsRepayments());
    }

    [Fact]
    public async Task CBS_008_and_CBS_R008_a_timeout_after_commit_is_unknown_then_confirmed_by_read_back_without_a_second_post()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.TimeoutAfterCommit("repayment");

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        var stored = await h.ReadAsync(i.Id);
        Assert.Equal(PostingAttemptOutcome.Unknown, Assert.Single(stored.Attempts).Outcome);
        Assert.Contains(stored.AuditTrail, a => a.NewValue == nameof(PostingStatus.Unknown));
        Assert.Equal(PostingStatus.Confirmed, stored.Status);
        Assert.Single(h.CbsRepayments());
        Assert.Single(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_008_and_CBS_R008_an_unknown_outcome_is_never_resent_and_two_people_resolve_it_then_a_retry_keeps_the_reference()
    {
        var h = await PostingHarness.StartAsync();
        var cbs = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));
        var key = submitted.Value.IdempotencyKey;

        await h.SendAsync(submitted.Value.Id, cbs);
        Assert.Equal(PostingStatus.Unknown, (await h.ReadAsync(submitted.Value.Id)).Status);

        // Worker passes read back; none sends again.
        h.Clock.Now = h.Clock.Now.AddMinutes(h.Settings.UnknownSettleMinutes + 1);
        await h.WorkAsync(cbs);
        await h.WorkAsync(cbs);
        Assert.Equal(1, cbs.Posts);
        Assert.Equal(PostingStatus.Unknown, (await h.ReadAsync(submitted.Value.Id)).Status);
        var unknown = Assert.Single(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingOutcomeUnknown);

        // Two people resolve it as never posted (the resolution approval names the exception it settles).
        var resolution = await h.ApprovedAsync(ApprovalActionType.UnknownPostingResolution, Pay, "BANK-1", subject: unknown.Id.ToString());
        await using (var db = h.Ctx())
        {
            var resolved = await h.Orchestrator(db, cbs).ResolveUnknownAsNotPostedAsync(submitted.Value.Id, resolution.Id, resolution.Version, "Funmi");
            Assert.True(resolved.IsSuccess, resolved.Error);
            Assert.Equal(PostingStatus.Failed, resolved.Value.Status);
        }
        Assert.Equal(ServicingExceptionStatus.Cleared, (await h.ExceptionsAsync()).Single(x => x.Id == unknown.Id).Status);

        // A controlled retry goes under the same externalId.
        await using (var db = h.Ctx())
            Assert.True((await h.Orchestrator(db).RetryAsync(submitted.Value.Id, "Funmi", "Core banking confirmed nothing arrived")).IsSuccess);
        var sent = await h.SendAsync(submitted.Value.Id);
        Assert.True(sent.IsSuccess, sent.Error);
        Assert.Equal(PostingStatus.Confirmed, sent.Value.Status);
        Assert.Equal(key, Assert.Single(h.CbsRepayments()).ExternalId);
    }

    [Fact]
    public async Task CBS_008_an_unknown_posting_is_not_resolved_before_the_settle_time_has_raised_its_difference()
    {
        var h = await PostingHarness.StartAsync();
        var cbs = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));
        await h.SendAsync(submitted.Value.Id, cbs);
        Assert.Equal(PostingStatus.Unknown, (await h.ReadAsync(submitted.Value.Id)).Status);
        // Raised at once, naming something other than this instruction's difference (there is none yet).
        var resolution = await h.ApprovedAsync(ApprovalActionType.UnknownPostingResolution, Pay, "BANK-1", subject: Guid.NewGuid().ToString());

        await using (var db = h.Ctx())
        {
            var early = await h.Orchestrator(db, cbs).ResolveUnknownAsNotPostedAsync(submitted.Value.Id, resolution.Id, resolution.Version, "Funmi");
            Assert.False(early.IsSuccess);
        }
        Assert.Equal(PostingStatus.Unknown, (await h.ReadAsync(submitted.Value.Id)).Status);

        // After the settle time the read-back raises the difference; an approval naming something else still resolves nothing.
        h.Clock.Now = h.Clock.Now.AddMinutes(h.Settings.UnknownSettleMinutes + 1);
        await h.WorkAsync(cbs);
        var unknown = Assert.Single(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingOutcomeUnknown);
        await using (var db = h.Ctx())
        {
            var wrong = await h.Orchestrator(db, cbs).ResolveUnknownAsNotPostedAsync(submitted.Value.Id, resolution.Id, resolution.Version, "Funmi");
            Assert.False(wrong.IsSuccess);
            Assert.Contains(unknown.Id.ToString(), wrong.Error);
        }
        Assert.Equal(PostingStatus.Unknown, (await h.ReadAsync(submitted.Value.Id)).Status);
    }

    [Fact]
    public async Task CBS_008_a_posting_still_being_sent_is_never_resolved_as_not_posted()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));
        var resolution = await h.ApprovedAsync(ApprovalActionType.UnknownPostingResolution, Pay, "BANK-1", subject: Guid.NewGuid().ToString());
        Domain.Common.Result<FinancialPostingInstruction>? midSend = null;
        var inner = h.Sim.CreateFineractDirectService();
        var cbs = new ScriptedCoreBanking(inner)
        {
            // While the posting is on its way, someone tries to resolve it as never posted.
            OnPost = async r =>
            {
                await using (var db = h.Ctx())
                    midSend = await h.Orchestrator(db).ResolveUnknownAsNotPostedAsync(submitted.Value.Id, resolution.Id, resolution.Version, "Funmi");
                return await inner.PostLoanTransactionAsync(r);
            },
        };

        var sent = await h.SendAsync(submitted.Value.Id, cbs);

        Assert.NotNull(midSend);
        Assert.False(midSend!.IsSuccess);
        Assert.Equal(PostingStatus.Confirmed, sent.Value.Status);
    }

    [Fact]
    public async Task CBS_009_a_rejected_posting_whose_read_back_failed_does_not_hold_the_loan_for_ever()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.RejectNext("repayment", System.Net.HttpStatusCode.BadRequest, "The parameter `transactionAmount` is invalid.");
        var inner = h.Sim.CreateFineractDirectService();
        var cbs = new ScriptedCoreBanking(inner);
        // Core banking refuses the posting, then cannot be read back straight after.
        cbs.OnPost = async r =>
        {
            var answer = await inner.PostLoanTransactionAsync(r);
            cbs.ReadsDown = true;
            return answer;
        };
        var first = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay,
            await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1"), "BANK-1"));
        await h.SendAsync(first.Value.Id, cbs);
        Assert.Equal(PostingStatus.Rejected, (await h.ReadAsync(first.Value.Id)).Status);

        var second = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay,
            await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-2"), "BANK-2"));
        var waits = await h.SendAsync(second.Value.Id);
        Assert.False(waits.IsSuccess);

        // Core banking can be read again: the worker reads the rejected posting back, frees the loan, and sends the next.
        cbs.OnPost = null;
        cbs.ReadsDown = false;
        await h.WorkAsync(cbs);

        Assert.Equal(PostingStatus.Confirmed, (await h.ReadAsync(second.Value.Id)).Status);
        Assert.Equal(PostingStatus.Rejected, (await h.ReadAsync(first.Value.Id)).Status);
    }

    [Fact]
    public async Task CBS_009_core_banking_rejects_the_posting_and_no_repayment_is_confirmed()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.RejectNext("repayment", System.Net.HttpStatusCode.BadRequest, "The parameter `transactionAmount` is invalid.");
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));

        var sent = await h.SendAsync(submitted.Value.Id);

        Assert.Equal(PostingStatus.Rejected, sent.Value.Status);
        Assert.Empty(h.CbsRepayments());
        Assert.Empty((await h.MirrorAsync()).Where(e => e.ExternalId == submitted.Value.IdempotencyKey));
        Assert.Equal(PostingLifecycleStage.PostingRejected, sent.Value.LifecycleStage());
        // The loan is free for the next posting.
        var next = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-2");
        Assert.Equal(PostingStatus.Confirmed, next.Status);
    }

    [Fact]
    public async Task CBS_010_a_confirmed_posting_is_mirrored_once_as_the_right_financial_event()
    {
        var h = await PostingHarness.StartAsync();

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        var ev = Assert.Single(await h.MirrorAsync(), e => e.ExternalId == i.IdempotencyKey);
        Assert.Equal(LoanFinancialEventType.Repayment, ev.EventType);
        Assert.Equal(Pay, ev.Amount);
        Assert.Equal(long.Parse(i.ExternalTransactionReference!), ev.CbsTransactionId);
        Assert.Equal(RepaymentChannel.Api, ev.Channel);
    }

    [Fact]
    public async Task CBS_011_reading_the_same_confirmation_twice_applies_it_once()
    {
        var h = await PostingHarness.StartAsync();
        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        // The confirmation arrives again (another read, another host): nothing doubles.
        await h.ResolveAsync(i.Id);
        await h.ReconcileAsync(i.Id);
        await h.WorkAsync();
        var stored = await h.ReadAsync(i.Id);
        Assert.False(stored.Confirm(stored.Confirmations[0], DateTime.UtcNow, "again").Value);

        Assert.Single(stored.Confirmations);
        Assert.Single(await h.MirrorAsync(), e => e.ExternalId == i.IdempotencyKey && e.Revision == 0);
        Assert.Single(h.CbsRepayments());
    }

    [Fact]
    public async Task CBS_015_a_posting_with_no_approved_account_mapping_or_a_changed_one_is_blocked()
    {
        var h = await PostingHarness.StartAsync(mappings: false);
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var draft = h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1");

        var none = await h.SubmitAsync(draft);
        Assert.True(none.IsFailure);
        Assert.Contains("no approved account mapping", none.Error);

        // A mapping only proposed is not in force.
        var proposed = await h.ProposeMappingAsync(FinancialTransactionType.CashRepayment, null);
        Assert.True((await h.SubmitAsync(draft)).IsFailure);
        Assert.True((await h.DecideMappingAsync(proposed.Data!.Id, true, PostingHarness.FcChecker)).IsSuccess);
        var submitted = await h.SubmitAsync(draft);
        Assert.True(submitted.IsSuccess, submitted.Error);

        // The mapping changes between approval and send: the posting is stopped, not sent on the new accounts.
        var v2 = await h.ProposeMappingAsync(FinancialTransactionType.CashRepayment, 12);
        Assert.True((await h.DecideMappingAsync(v2.Data!.Id, true, PostingHarness.FcChecker)).IsSuccess);
        var sent = await h.SendAsync(submitted.Value.Id);
        Assert.True(sent.IsFailure);
        Assert.Contains("account mapping changed", sent.Error);
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_016_and_CBS_R005_a_posting_in_the_wrong_currency_is_blocked()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");

        var r = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1", currency: "USD"));

        Assert.True(r.IsFailure);
        Assert.Contains("USD", r.Error);
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_017_core_banking_posting_a_different_amount_holds_the_reconciliation()
    {
        var h = await PostingHarness.StartAsync();
        var real = h.Sim.CreateFineractDirectService();
        var cbs = new ScriptedCoreBanking(real) { OnPost = r => real.PostLoanTransactionAsync(r with { Amount = r.Amount - 1_000m }) };
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));

        var sent = await h.SendAsync(submitted.Value.Id, cbs);

        Assert.Equal(PostingStatus.Confirmed, sent.Value.Status);
        var stored = await h.ReadAsync(submitted.Value.Id);
        Assert.Equal(PostingReconciliationStatus.Hold, stored.ReconciliationStatus);
        Assert.Equal(PostingLifecycleStage.ReconciliationHold, stored.LifecycleStage());
        Assert.Contains(await h.ExceptionsAsync(), x => x.ExceptionType == ServicingExceptionType.PostingAmountMismatch && x.Status == ServicingExceptionStatus.Open);
        // And it holds the next posting on the loan (MC-024).
        var next = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-2");
        Assert.True((await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, next, "BANK-2"))).IsFailure);
    }

    [Fact]
    public async Task CBS_021_a_send_cut_off_by_a_restart_is_recovered_by_read_back_never_resent()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));

        // The worker saved Sending, the call reached core banking, and the process died before recording the answer.
        await using (var db = h.Ctx())
        {
            var i = await new Persistence.Repositories.Servicing.FinancialPostingRepository(db).GetAsync(submitted.Value.Id);
            Assert.True(i!.BeginSend(h.Clock.Now).IsSuccess);
            await db.SaveChangesAsync();
            h.Sim.Repay(h.Loan.Id, h.Sim.Today, Pay, i.IdempotencyKey, i.IdempotencyKey, SimPaymentType.Cash);
        }
        h.Clock.Now = h.Clock.Now.AddMinutes(h.Settings.StaleSendingMinutes + 1);

        await h.WorkAsync();

        var stored = await h.ReadAsync(submitted.Value.Id);
        Assert.Equal(PostingStatus.Confirmed, stored.Status);
        Assert.Contains(stored.AuditTrail, a => a.Action == "Recovered");
        Assert.Single(h.CbsRepayments());
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_021_a_send_cut_off_before_core_banking_got_it_becomes_unknown_not_resent()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));
        await using (var db = h.Ctx())
        {
            var i = await new Persistence.Repositories.Servicing.FinancialPostingRepository(db).GetAsync(submitted.Value.Id);
            i!.BeginSend(h.Clock.Now);
            await db.SaveChangesAsync();
        }
        h.Clock.Now = h.Clock.Now.AddMinutes(h.Settings.StaleSendingMinutes + 1);

        await h.WorkAsync();

        Assert.Equal(PostingStatus.Unknown, (await h.ReadAsync(submitted.Value.Id)).Status);
        Assert.Empty(h.PostingCalls());
        Assert.Empty(h.CbsRepayments());
    }

    [Fact]
    public async Task CBS_022_an_older_read_back_arriving_late_never_overwrites_a_newer_state()
    {
        var h = await PostingHarness.StartAsync();
        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");
        var stored = await h.ReadAsync(i.Id);
        var newest = stored.LastReadBackAt!.Value;

        Assert.False(stored.TakeReadBack(newest.AddSeconds(-30)));
        Assert.True(stored.NotFoundOnReadBack(DateTime.UtcNow).IsSuccess);
        Assert.Equal(PostingStatus.Confirmed, stored.Status);
        Assert.True(stored.MarkUnknown("late", DateTime.UtcNow).IsFailure);
        Assert.Equal(newest, stored.LastReadBackAt);
    }

    [Fact]
    public async Task CBS_023_a_maker_cannot_approve_their_own_mapping_or_their_own_money_request()
    {
        var h = await PostingHarness.StartAsync(mappings: false);
        var proposed = await h.ProposeMappingAsync(FinancialTransactionType.CashRepayment, null, by: ApprovalHarness.FcChecker);
        // GM Finance holds both roles; the separate-people rule is all that stops them, and it does.
        var own = await h.DecideMappingAsync(proposed.Data!.Id, true, ApprovalHarness.FcChecker);
        Assert.False(own.IsSuccess);
        Assert.Contains("cannot approve", own.Error);
        // A system administrator is no checker.
        Assert.False((await h.DecideMappingAsync(proposed.Data!.Id, true, ApprovalHarness.Admin)).IsSuccess);

        var request = await h.Approvals.SubmittedAsync(ApprovalActionType.ManualCollectionMatch, Pay, h.FacilityId);
        h.Approvals.Roles[ApprovalHarness.Requester] = [CRMS.Domain.Constants.Roles.InternalControlMaker];
        var self = await h.Approvals.DecideAsync(request, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Requester);
        Assert.False(self.IsSuccess);
    }

    [Fact]
    public async Task CBS_024_a_posting_across_programmes_is_denied()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.GrainOffset, Pay, "ALLOC-1");

        var otherProgramme = await h.SubmitAsync(h.Draft(FinancialTransactionType.GrainOffset, Pay, approval, "ALLOC-1", programme: "NAMP"));
        Assert.True(otherProgramme.IsFailure);
        Assert.Contains("belongs to", otherProgramme.Error);

        // The RH-SHF portal cannot post on a NAMP loan, whatever approval it names.
        var namp = await h.ApprovedAsync(ApprovalActionType.GrainOffset, Pay, "ALLOC-2", facilityId: h.OtherFacilityId);
        var portal = await h.SubmitAsync(h.Draft(FinancialTransactionType.GrainOffset, Pay, namp, "ALLOC-2", facilityId: h.OtherFacilityId,
            facilityReference: h.OtherFacilityReference, programme: "NAMP", system: PostingSourceSystem.RhshfPortal));
        Assert.True(portal.IsFailure);
        Assert.Contains("RH-SHF portal", portal.Error);
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task CBS_R010_a_confirmed_posting_is_never_overwritten_or_sent_back_and_has_no_delete()
    {
        var h = await PostingHarness.StartAsync();
        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");
        var stored = await h.ReadAsync(i.Id);

        Assert.True(stored.Block("no", "x", DateTime.UtcNow).IsFailure);
        Assert.True(stored.Retry("x", DateTime.UtcNow, "again").IsFailure);
        Assert.True(stored.Queue("x", DateTime.UtcNow).IsFailure);
        Assert.True(stored.BeginSend(DateTime.UtcNow).IsFailure);
        Assert.True(stored.Confirm(new FinancialPostingConfirmation(stored.Id, "123", h.Loan.Id, 1m, "NGN", h.Sim.Today, null, "Posted", "x",
            DateTime.UtcNow), DateTime.UtcNow, "x").IsFailure);
        Assert.Equal(PostingStatus.Confirmed, stored.Status);
        Assert.DoesNotContain(typeof(CRMS.Domain.Interfaces.IFinancialPostingRepository).GetMethods(), m => m.Name.Contains("Delete") || m.Name.Contains("Remove"));
    }

    [Fact]
    public async Task Switches_off_nothing_is_raised_and_a_queued_posting_waits_until_they_are_on()
    {
        var h = await PostingHarness.StartAsync(switchesOn: false);
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var draft = h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1");

        var off = await h.SubmitAsync(draft);
        Assert.True(off.IsFailure);
        Assert.Contains("is off", off.Error);

        h.AllSwitchesOn();
        var submitted = await h.SubmitAsync(draft);
        Assert.True(submitted.IsSuccess, submitted.Error);
        h.Switches.On.Remove(FinancialSwitchNames.CashRepaymentPostingEnabled);
        var waits = await h.SendAsync(submitted.Value.Id);
        Assert.True(waits.IsFailure);
        Assert.Equal(PostingStatus.Queued, (await h.ReadAsync(submitted.Value.Id)).Status);
        Assert.Empty(h.PostingCalls());

        // The other types are gated by their own switches only.
        var grain = await h.PostAsync(FinancialTransactionType.GrainOffset, Pay, ApprovalActionType.GrainOffset, "ALLOC-1");
        Assert.Equal(PostingStatus.Confirmed, grain.Status);
    }
}
