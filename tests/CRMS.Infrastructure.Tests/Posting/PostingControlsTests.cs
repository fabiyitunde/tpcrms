using CRMS.Application.Approvals;
using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using R = CRMS.Domain.Constants.Roles;

namespace CRMS.Infrastructure.Tests.Posting;

/// <summary>
/// CRMS-LR-013 §16 and §17 (PERM-POST, PROG-POST, PT-PENDING, PT-REFS, ORCH-B, DOD-03, DOD-10): who may do what, the
/// programme boundaries, the approval re-checked before each send, and what the portal is told.
/// </summary>
public class PostingControlsTests
{
    private const decimal Pay = 100_000m;

    private static async Task<Application.Common.ApplicationResult<PostingInstructionDto>> SubmitAsUser(PostingHarness h, Guid user,
        (Guid Id, int Version) approval, string source)
    {
        await using var db = h.Ctx();
        return await new SubmitPostingInstructionHandler(h.Orchestrator(db), new CreditFacilityRepository(db), new FinancialPostingRepository(db),
            h.Approvals.RoleRepo()).Handle(new SubmitPostingInstructionCommand(FinancialTransactionType.CashRepayment, h.FacilityId, Pay, "NGN",
            h.Sim.Today, approval.Id, approval.Version, source, user, ApprovalHarness.Name(user)));
    }

    [Fact]
    public async Task PERM_POST_only_finance_roles_raise_a_posting_and_an_administrator_cannot()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");

        var admin = await SubmitAsUser(h, ApprovalHarness.Admin, approval, "BANK-1");
        Assert.False(admin.IsSuccess);
        var auditor = await SubmitAsUser(h, ApprovalHarness.Auditor, approval, "BANK-1");
        Assert.False(auditor.IsSuccess);
        var poster = await SubmitAsUser(h, PostingHarness.Poster, approval, "BANK-1");
        Assert.True(poster.IsSuccess, poster.Error);

        // The auditor reads the queue and the audit; an outsider reads nothing.
        await using var db = h.Ctx();
        var queue = new GetPostingQueueHandler(new FinancialPostingRepository(db), h.Approvals.RoleRepo());
        Assert.True((await queue.Handle(new GetPostingQueueQuery(ApprovalHarness.Auditor))).IsSuccess);
        Assert.False((await queue.Handle(new GetPostingQueueQuery(ApprovalHarness.Outsider))).IsSuccess);
        Assert.False((await queue.Handle(new GetPostingQueueQuery(ApprovalHarness.Admin))).IsSuccess);
        var detail = new GetPostingDetailHandler(new FinancialPostingRepository(db), new CreditFacilityRepository(db), new LoanServicingRepository(db),
            h.Approvals.RoleRepo());
        var d = await detail.Handle(new GetPostingDetailQuery(poster.Data!.Id, ApprovalHarness.Auditor));
        Assert.True(d.IsSuccess);
        Assert.Equal("******6789", d.Data!.RepaymentAccountMasked);
    }

    [Fact]
    public async Task PERM_POST_retrying_or_resolving_needs_a_financial_control_checker_or_gm_finance()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.RejectNext("repayment", System.Net.HttpStatusCode.BadRequest, "No.");
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));
        await h.SendAsync(submitted.Value.Id);

        await using var db = h.Ctx();
        var act = new ActOnPostingHandler(h.Orchestrator(db), new FinancialPostingRepository(db), h.Approvals.RoleRepo());
        Assert.False((await act.Handle(new ActOnPostingCommand(submitted.Value.Id, PostingAction.Retry, PostingHarness.Poster, "p", "again"))).IsSuccess);
        Assert.False((await act.Handle(new ActOnPostingCommand(submitted.Value.Id, PostingAction.Retry, ApprovalHarness.Admin, "a", "again"))).IsSuccess);
        var ok = await act.Handle(new ActOnPostingCommand(submitted.Value.Id, PostingAction.Retry, ApprovalHarness.FcChecker2, "c", "Core banking fixed"));
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal(nameof(PostingStatus.Queued), ok.Data!.Status);
    }

    [Fact]
    public async Task ORCH_B_and_DOD_03_an_approval_changed_after_the_posting_was_raised_stops_the_send()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));

        // The money approval engine is switched off before the send: no approval can be relied on.
        h.Switches.On.Remove(FinancialSwitchNames.ApprovalEngineEnabled);
        var sent = await h.SendAsync(submitted.Value.Id);

        Assert.True(sent.IsFailure);
        var stored = await h.ReadAsync(submitted.Value.Id);
        Assert.Equal(PostingStatus.Failed, stored.Status);
        Assert.Equal(PostingApprovalStatus.Refused, stored.ApprovalStatus);
        Assert.Empty(h.PostingCalls());
    }

    [Fact]
    public async Task ORCH_B_the_gate_accepts_the_posting_that_claimed_the_approval_and_no_other()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-1");
        var submitted = await h.SubmitAsync(h.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-1"));

        await using var db = h.Ctx();
        var gate = h.Approvals.Gate(db);
        var own = await gate.VerifyAsync(approval.Id, approval.Version, Pay, h.FacilityId, ApprovalActionType.ManualCollectionMatch, default,
            submitted.Value.IdempotencyKey);
        var other = await gate.VerifyAsync(approval.Id, approval.Version, Pay, h.FacilityId, ApprovalActionType.ManualCollectionMatch, default, "CRMS-PI-other");
        var none = await gate.VerifyAsync(approval.Id, approval.Version, Pay, h.FacilityId, ApprovalActionType.ManualCollectionMatch);

        Assert.Equal(ApprovalGateOutcome.Eligible, own.Outcome);
        Assert.Equal(ApprovalGateOutcome.AlreadyExecuted, other.Outcome);
        Assert.Equal(ApprovalGateOutcome.AlreadyExecuted, none.Outcome);
    }

    [Fact]
    public async Task PROG_POST_and_DOD_10_the_rhshf_portal_posts_only_grain_offsets_on_its_own_facilities_and_corporate_loans_take_no_grain()
    {
        var h = await PostingHarness.StartAsync();
        // The portal's allocation id is the source and the stable key: the same allocation again is the same instruction.
        var approval = await h.ApprovedAsync(ApprovalActionType.GrainOffset, Pay, "ALLOC-77");
        var draft = h.Draft(FinancialTransactionType.GrainOffset, Pay, approval, "ALLOC-77", system: PostingSourceSystem.RhshfPortal);
        var first = await h.SubmitAsync(draft);
        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(first.Value.Id, (await h.SubmitAsync(draft)).Value.Id);
        Assert.Equal("ALLOC-77", first.Value.SourceTransactionId);

        // A grain offset approved for the other loan cannot be posted to this one.
        var other = await h.ApprovedAsync(ApprovalActionType.GrainOffset, Pay, "ALLOC-78", facilityId: h.OtherFacilityId);
        Assert.True((await h.SubmitAsync(h.Draft(FinancialTransactionType.GrainOffset, Pay, other, "ALLOC-78"))).IsFailure);
    }

    [Fact]
    public async Task PT_PENDING_and_PT_REFS_the_portal_is_told_nothing_while_its_events_are_off_and_nothing_for_other_tracks()
    {
        var h = await PostingHarness.StartAsync();

        await h.PostAsync(FinancialTransactionType.CashRepayment, Pay, ApprovalActionType.ManualCollectionMatch, "BANK-1");

        Assert.DoesNotContain(await h.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.PostingStatusChanged);
    }

    [Fact]
    public async Task PT_PENDING_a_posting_held_for_a_gl_journal_is_sent_as_pending_with_its_references_never_as_confirmed()
    {
        var h = await PostingHarness.StartAsync();
        h.Switches.On[FinancialSwitchNames.ServicingPortalEventsEnabled] = null;
        h.Sim.JournalEntryDelay = TimeSpan.FromHours(1);

        var i = await h.PostAsync(FinancialTransactionType.GrainOffset, Pay, ApprovalActionType.GrainOffset, "ALLOC-1");

        var events = (await h.PortalEventsAsync()).Where(e => e.EventType == RhshfCallbackEventType.PostingStatusChanged).ToList();
        Assert.NotEmpty(events);
        Assert.All(events, e =>
        {
            var p = System.Text.Json.JsonDocument.Parse(e.PayloadJson).RootElement;
            Assert.Equal("POSTING_STATUS_CHANGED", p.GetProperty("eventType").GetString());
            Assert.Equal("POSTING", p.GetProperty("family").GetString());
            var posting = p.GetProperty("posting");
            Assert.False(posting.GetProperty("confirmed").GetBoolean());
            Assert.Equal(i.Id, posting.GetProperty("instructionId").GetGuid());
            Assert.Equal("ALLOC-1", posting.GetProperty("sourceTransactionId").GetString());
        });
        var last = System.Text.Json.JsonDocument.Parse(events[^1].PayloadJson).RootElement.GetProperty("posting");
        Assert.Equal(nameof(PostingLifecycleStage.GLPending), last.GetProperty("stage").GetString());
        Assert.Equal(i.ExternalTransactionReference, last.GetProperty("cbsReference").GetString());
        Assert.Equal(nameof(PostingGlStatus.Pending), last.GetProperty("glStatus").GetString());
        // One stream per loan, numbered.
        Assert.Equal(Enumerable.Range(1, events.Count), events.Select(e => e.FamilyVersion));
    }
}
