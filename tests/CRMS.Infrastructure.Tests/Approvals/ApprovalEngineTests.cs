using CRMS.Application.Approvals;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using static CRMS.Infrastructure.Tests.Approvals.ApprovalHarness;
using R = CRMS.Domain.Constants.Roles;
using Outcome = CRMS.Domain.Aggregates.Approvals.ApprovalDecisionOutcome;
using Stage = CRMS.Domain.Aggregates.Approvals.ApprovalStage;

namespace CRMS.Infrastructure.Tests.Approvals;

/// <summary>
/// The money approval engine (CRMS-LR-012, CRMSQA#16), CRMS side: the IC/FC maker-checker chain, the
/// separate-people rule, authority and limits read at decision time, delegation, versions, evidence and
/// the audit trail. Test names carry the issue's IDs (MC-xxx, SOD-xxx, A1-A3).
/// </summary>
public class ApprovalEngineTests
{
    private static async Task<ApprovalHarness> Started()
    {
        var h = new ApprovalHarness();
        await h.SeedAsync();
        return h;
    }

    // ── The chain ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task STG_1_a_request_records_what_it_is_for_who_raised_it_and_the_matrix_version()
    {
        var h = await Started();
        var raised = await h.RaiseAsync(ApprovalActionType.Refund, 250_000m);
        Assert.True(raised.IsSuccess, raised.Error);
        var r = await h.ReadAsync(raised.Data!.Id);

        Assert.Equal(ApprovalActionType.Refund, r.ActionType);
        Assert.Equal("CBS-TXN-1", r.SourceTransactionId);
        Assert.Equal("FAC-1", r.BorrowerId);
        Assert.Equal(h.RhshfFacilityId, r.FacilityId);
        Assert.Equal(250_000m, r.Amount);
        Assert.Equal("NGN", r.Currency);
        Assert.Equal(RhshfProgramme, r.Programme);
        Assert.Equal(Requester, r.RequestedByUserId);
        Assert.Equal(h.Clock.Now, r.RequestedAt);
        Assert.Equal(1, r.MatrixVersion);
        Assert.Equal("corr-1", r.CorrelationId);
        Assert.Equal(ApprovalRequestStatus.Draft, r.Status);
        Assert.Equal(ApprovalRoles.AllStages, r.RequiredStages);
    }

    [Fact]
    public async Task MC_001_valid_IC_maker_review_is_submitted()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        Assert.Equal(ApprovalRequestStatus.Submitted, (await h.ReadAsync(id)).Status);

        var result = await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        Assert.True(result.IsSuccess, result.Error);
        var r = await h.ReadAsync(id);
        Assert.Equal(ApprovalRequestStatus.Pending, r.Status);
        Assert.Equal(Stage.InternalControlChecker, r.CurrentStage);
        var d = Assert.Single(r.Decisions);
        Assert.Equal((IcMaker, Outcome.Recommend, 1, R.InternalControlMaker), (d.DeciderUserId, d.Outcome, d.RequestVersion, d.RoleUsed));
    }

    [Fact]
    public async Task MC_002_IC_maker_self_approval_is_denied()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);

        // A maker cannot approve at all: only recommend, return or escalate.
        var approveAsMaker = await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Approve, IcBoth);
        Assert.False(approveAsMaker.IsSuccess);
        Assert.Contains("only a checker can approve", approveAsMaker.Error);

        // Holding both IC roles, the maker cannot then check their own review.
        Assert.True((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcBoth)).IsSuccess);
        var selfCheck = await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcBoth);
        Assert.False(selfCheck.IsSuccess);
        Assert.Contains("Every stage needs a different person", selfCheck.Error);
        Assert.Equal(Stage.InternalControlChecker, (await h.ReadAsync(id)).CurrentStage);
    }

    [Fact]
    public async Task MC_003_valid_IC_checker_approval_completes_internal_control()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        var result = await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker);

        Assert.True(result.IsSuccess, result.Error);
        var r = await h.ReadAsync(id);
        Assert.Equal(Stage.FinancialControlMaker, r.CurrentStage);
        Assert.Equal(ApprovalRequestStatus.Pending, r.Status);
    }

    [Fact]
    public async Task MC_004_FC_maker_before_IC_approval_is_blocked()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);

        var beforeAny = await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        var beforeChecker = await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);

        Assert.False(beforeAny.IsSuccess);
        Assert.False(beforeChecker.IsSuccess);
        Assert.Contains("cannot start before the IC checker step is done", beforeChecker.Error);
        Assert.Single((await h.ReadAsync(id)).Decisions);
    }

    [Fact]
    public async Task MC_005_valid_FC_maker_review_is_submitted()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker);

        var result = await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(Stage.FinancialControlChecker, (await h.ReadAsync(id)).CurrentStage);
    }

    [Fact]
    public async Task MC_006_FC_maker_self_approval_is_denied()
    {
        var h = await Started();
        h.Roles[FcMaker] = [R.FinancialControlMaker, R.FinancialControlChecker];
        var id = await h.SubmittedAsync(ApprovalActionType.GrainOffset);
        await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);

        var result = await h.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Approve, FcMaker);

        Assert.False(result.IsSuccess);
        Assert.Contains("different person", result.Error);
        Assert.Equal(ApprovalRequestStatus.Pending, (await h.ReadAsync(id)).Status);
    }

    [Fact]
    public async Task MC_007_valid_FC_checker_approval_is_financially_approved()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);

        await h.ApproveAllAsync(id);

        var r = await h.ReadAsync(id);
        Assert.Equal(ApprovalRequestStatus.Approved, r.Status);
        Assert.Null(r.CurrentStage);
        Assert.Equal(h.Clock.Now, r.ApprovedAt);
        Assert.Equal(r.Decisions.Single(d => d.Stage == Stage.FinancialControlChecker).Id, r.FinalDecisionId);
        Assert.Equal(4, r.Decisions.Select(d => d.DeciderUserId).Distinct().Count());
    }

    [Fact]
    public async Task ROLE_ICM_ICC_FCM_FCC_each_stage_needs_its_own_role()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);

        Assert.False((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, FcMaker)).IsSuccess);
        Assert.True((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker)).IsSuccess);
        Assert.False((await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, FcChecker)).IsSuccess);
        Assert.True((await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker)).IsSuccess);
        Assert.False((await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, IcMaker2)).IsSuccess);
        Assert.True((await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker)).IsSuccess);
        // The FC checker confirms the limit and gives the final approval.
        Assert.False((await h.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Recommend, FcChecker)).IsSuccess);
        Assert.True((await h.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Approve, FcChecker)).IsSuccess);
    }

    [Fact]
    public async Task STG_2_IC_maker_may_return_or_escalate_instead_of_recommending()
    {
        var h = await Started();
        var returned = await h.SubmittedAsync(ApprovalActionType.ManualCollectionMatch);
        Assert.True((await h.DecideAsync(returned, Stage.InternalControlMaker, Outcome.Return, IcMaker)).IsSuccess);
        Assert.Equal(ApprovalRequestStatus.Returned, (await h.ReadAsync(returned)).Status);

        var escalated = await h.SubmittedAsync(ApprovalActionType.ManualCollectionMatch);
        var result = await h.DecideAsync(escalated, Stage.InternalControlMaker, Outcome.Escalate, IcMaker, comment: "Unusual pattern");
        Assert.True(result.IsSuccess, result.Error);
        var r = await h.ReadAsync(escalated);
        Assert.Equal(ApprovalRoles.AllStages, r.RequiredStages);
        Assert.True(r.Escalated);
        Assert.Equal(2, r.Version);
        Assert.Equal(Stage.InternalControlMaker, r.CurrentStage);
    }

    [Fact]
    public async Task STG_3_IC_checker_may_reject_and_nothing_more_happens()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        Assert.True((await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Reject, IcChecker, comment: "No bank confirmation")).IsSuccess);

        var r = await h.ReadAsync(id);
        Assert.Equal(ApprovalRequestStatus.Rejected, r.Status);
        Assert.False((await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker)).IsSuccess);
    }

    // ── Separate people, authority, limits ───────────────────────────────────────────────────

    [Fact]
    public async Task SOD_001_maker_cannot_approve_own_submission()
    {
        var h = await Started();
        h.Roles[Requester] = [R.DisbursementOfficer, R.InternalControlMaker, R.InternalControlChecker, R.FinancialControlMaker, R.FinancialControlChecker];
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);

        foreach (var stage in ApprovalRoles.AllStages)
        {
            var result = await h.DecideAsync(id, stage, ApprovalRoles.IsMaker(stage) ? Outcome.Recommend : Outcome.Approve, Requester);
            Assert.False(result.IsSuccess);
        }
        Assert.Contains("You raised this request", (await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, Requester)).Error);
    }

    [Fact]
    public async Task SOD_002_one_user_cannot_be_maker_and_checker_for_one_stage()
    {
        var h = await Started();
        h.Roles[IcMaker] = [R.InternalControlMaker, R.FinancialControlMaker];
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker);

        // Nor any two stages of one request: every signer is a different person.
        var result = await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, IcMaker);

        Assert.False(result.IsSuccess);
        Assert.Contains("already decided the IC maker step", result.Error);
    }

    [Fact]
    public async Task SOD_003_originator_cannot_approve_where_policy_forbids()
    {
        var h = await Started();
        // The originator holds the checker role; the policy is that whoever raised a request never signs it.
        h.Roles[Requester] = [R.FinancialControlChecker, R.FinancialControlMaker];
        var id = await h.SubmittedAsync(ApprovalActionType.GrainOffset);

        Assert.False((await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, Requester)).IsSuccess);
        Assert.True((await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker)).IsSuccess);
        Assert.False((await h.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Approve, Requester)).IsSuccess);
    }

    [Fact]
    public async Task SOD_004_authority_is_verified_at_decision_time()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        // The page was opened while the person held the role; it was taken away before they pressed the button.
        h.Roles[IcMaker] = [R.LoanOfficer];

        var result = await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        Assert.False(result.IsSuccess);
        Assert.Contains("do not hold the IC maker role", result.Error);
    }

    [Fact]
    public async Task MC_013_checker_without_permission_is_denied()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        var outsider = await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, Outsider);
        var riskManager = await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, RiskManager);
        var gmFinanceOnly = await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, FcChecker);

        Assert.False(outsider.IsSuccess);
        Assert.False(riskManager.IsSuccess);
        Assert.False(gmFinanceOnly.IsSuccess);
        Assert.Equal(Stage.InternalControlChecker, (await h.ReadAsync(id)).CurrentStage);
    }

    [Fact]
    public async Task MC_014_and_SOD_005_amount_above_the_limit_is_denied_and_above_the_threshold_is_escalated()
    {
        var h = await Started();
        await h.SetPolicyAsync(ServicingPolicyKeys.ApprovalLimitFinancialControlChecker, "1000000");
        var big = await h.SubmittedAsync(ApprovalActionType.GrainOffset, 1_500_000m);
        await h.DecideAsync(big, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);

        var overLimit = await h.DecideAsync(big, Stage.FinancialControlChecker, Outcome.Approve, FcChecker);

        Assert.False(overLimit.IsSuccess);
        Assert.Contains("above the FC checker limit", overLimit.Error);
        var within = await h.SubmittedAsync(ApprovalActionType.GrainOffset, 900_000m);
        await h.DecideAsync(within, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);
        Assert.True((await h.DecideAsync(within, Stage.FinancialControlChecker, Outcome.Approve, FcChecker)).IsSuccess);

        // Escalated: a two-stage action above the threshold needs all four.
        await h.SetPolicyAsync(ServicingPolicyKeys.ApprovalEscalationThreshold, "2000000");
        var escalated = await h.SubmittedAsync(ApprovalActionType.GrainOffset, 2_500_000m);
        var r = await h.ReadAsync(escalated);
        Assert.True(r.Escalated);
        Assert.Equal(ApprovalRoles.AllStages, r.RequiredStages);
        Assert.Equal(2_000_000m, r.EscalationThreshold);
    }

    [Fact]
    public async Task MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);

        foreach (var stage in ApprovalRoles.AllStages)
        {
            var result = await h.DecideAsync(id, stage, ApprovalRoles.IsMaker(stage) ? Outcome.Recommend : Outcome.Approve, Admin);
            Assert.False(result.IsSuccess);
        }
        var first = await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, Admin);
        Assert.Contains("system administrator cannot act as IC maker", first.Error);

        // An administrator who does hold one approval role may act in that role only, once.
        h.Roles[Admin] = [R.SystemAdmin, R.InternalControlMaker];
        Assert.True((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, Admin)).IsSuccess);
        Assert.False((await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, Admin)).IsSuccess);
    }

    // ── Delegation ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SOD_006_and_DELEG_delegation_is_explicit_time_bound_approved_by_a_second_person_and_audited()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        var start = h.Clock.Now.AddHours(-1);
        var end = h.Clock.Now.AddDays(3);

        // Recorded but not yet approved: it gives nothing.
        var pending = await h.DelegateAsync(IcMaker, Outsider, R.InternalControlMaker, start, end, approve: false);
        Assert.False((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, Outsider)).IsSuccess);

        // The person who recorded it cannot approve it, nor can the two people it names.
        await using (var db = h.Ctx())
        {
            var handler = new DecideApprovalDelegationHandler(h.Repo(db), h.RoleRepo(), h.Clock);
            Assert.False((await handler.Handle(new DecideApprovalDelegationCommand(pending, ApprovalDelegationAction.Approve, null, null, Admin, "Ade"))).IsSuccess);
            h.Roles[IcMaker] = [R.InternalControlMaker, R.RiskManager];
            Assert.False((await handler.Handle(new DecideApprovalDelegationCommand(pending, ApprovalDelegationAction.Approve, null, null, IcMaker, "Ike"))).IsSuccess);
            h.Roles[IcMaker] = [R.InternalControlMaker];
            Assert.True((await handler.Handle(new DecideApprovalDelegationCommand(pending, ApprovalDelegationAction.Approve, null, null, RiskManager, "Remi"))).IsSuccess);
        }

        var acted = await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, Outsider);

        Assert.True(acted.IsSuccess, acted.Error);
        var d = Assert.Single((await h.ReadAsync(id)).Decisions);
        Assert.Equal(pending, d.DelegationId);
        Assert.Equal(IcMaker, d.ActingForUserId);
        Assert.Contains("acting for", (await h.ReadAsync(id)).Events.Last().Detail);
        // The holder cannot then sign another stage through anyone, nor themselves.
        h.Roles[IcMaker] = [R.InternalControlMaker, R.InternalControlChecker];
        Assert.False((await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcMaker)).IsSuccess);
    }

    [Fact]
    public async Task MC_015_expired_delegation_is_denied()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DelegateAsync(IcMaker, Outsider, R.InternalControlMaker, h.Clock.Now.AddHours(-1), h.Clock.Now.AddHours(2));

        h.Clock.Now = h.Clock.Now.AddHours(3);
        var result = await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, Outsider);

        Assert.False(result.IsSuccess);
        Assert.Contains("acting assignment as IC maker ended", result.Error);
    }

    [Fact]
    public async Task DELEG_a_stand_in_is_still_bound_by_the_separate_people_rule()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        // The IC maker signs, then becomes the stand-in for the IC checker.
        await h.DelegateAsync(IcChecker, IcMaker, R.InternalControlChecker, h.Clock.Now.AddHours(-1), h.Clock.Now.AddDays(1));
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        var result = await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcMaker);

        Assert.False(result.IsSuccess);
        Assert.Contains("different person", result.Error);
    }

    [Fact]
    public async Task MC_021_and_DOD_10_cross_programme_access_is_denied()
    {
        var h = await Started();

        // A request naming one programme for another programme's loan.
        var crossed = await h.RaiseAsync(ApprovalActionType.Refund, 1_000m, h.NampFacilityId, programme: RhshfProgramme);
        Assert.False(crossed.IsSuccess);
        Assert.Contains("cannot cross programmes", crossed.Error);

        // A request moved to another programme's loan.
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        var moved = await h.AmendAsync(id, 250_000m, h.NampFacilityReference);
        Assert.False(moved.IsSuccess);
        Assert.Contains("cannot move to another programme", moved.Error);

        // A stand-in whose assignment covers RH-SHF only cannot act on a NAMP request.
        await h.DelegateAsync(IcMaker, Outsider, R.InternalControlMaker, h.Clock.Now.AddHours(-1), h.Clock.Now.AddDays(1), programmes: RhshfProgramme);
        var namp = await h.SubmittedAsync(ApprovalActionType.Refund, 1_000m, h.NampFacilityId);
        var acting = await h.DecideAsync(namp, Stage.InternalControlMaker, Outcome.Recommend, Outsider);
        Assert.False(acting.IsSuccess);
        Assert.Contains("does not cover the NAMP programme", acting.Error);
        Assert.True((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, Outsider)).IsSuccess);

        // The engine can be on for one programme and off for another.
        h.Switches.On[FinancialSwitchNames.ApprovalEngineEnabled] = [RhshfProgramme];
        Assert.False((await h.RaiseAsync(ApprovalActionType.Refund, 1_000m, h.NampFacilityId)).IsSuccess);
        Assert.True((await h.RaiseAsync(ApprovalActionType.Refund, 1_000m)).IsSuccess);
    }

    // ── Versions ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SOD_008_decisions_reference_an_immutable_request_version()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        var v1 = (await h.ReadAsync(id)).VersionRow(1)!;

        Assert.True((await h.AmendAsync(id, 240_000m)).IsSuccess);

        // A decision made on what the checker saw before the change is refused.
        var stale = await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker, version: 1);
        Assert.False(stale.IsSuccess);
        Assert.Contains("now version 2", stale.Error);

        var r = await h.ReadAsync(id);
        var sealedV1 = r.VersionRow(1)!;
        Assert.Equal((250_000m, v1.EvidenceFingerprint), (sealedV1.Amount, sealedV1.EvidenceFingerprint));
        Assert.Equal(240_000m, r.VersionRow(2)!.Amount);
        Assert.All(r.Decisions, d => Assert.False(string.IsNullOrEmpty(d.EvidenceFingerprint)));
        Assert.Equal(sealedV1.EvidenceFingerprint, r.Decisions.First().EvidenceFingerprint);
    }

    [Fact]
    public async Task MC_010_and_SOD_009_amount_changed_after_approval_voids_the_approval()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.ApproveAllAsync(id);
        Assert.True((await h.VerifyAsync(id, 1, 250_000m)).IsEligible);

        Assert.True((await h.AmendAsync(id, 300_000m)).IsSuccess);

        var r = await h.ReadAsync(id);
        Assert.Equal(2, r.Version);
        // The IC stages did not see the amount; their decisions carry. FC is decided again.
        Assert.Equal(ApprovalRequestStatus.Pending, r.Status);
        Assert.Equal(Stage.FinancialControlMaker, r.CurrentStage);
        Assert.Equal(Stage.FinancialControlMaker, r.VersionRow(2)!.FirstAffectedStage);
        Assert.Equal([Stage.InternalControlMaker, Stage.InternalControlChecker], r.DecisionsOn(2).Select(d => d.Stage));
        Assert.All(r.DecisionsOn(2), d => Assert.NotNull(d.CarriedFromDecisionId));
        Assert.Null(r.ApprovedAt);
        Assert.False((await h.VerifyAsync(id, 1, 250_000m)).IsEligible);
        Assert.False((await h.VerifyAsync(id, 2, 300_000m)).IsEligible);

        await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);
        await h.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Approve, FcChecker);
        Assert.True((await h.VerifyAsync(id, 2, 300_000m)).IsEligible);
    }

    [Fact]
    public async Task MC_011_facility_changed_after_approval_voids_it()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.GrainOffset);
        await h.ApproveAllAsync(id);

        Assert.True((await h.AmendAsync(id, 250_000m, h.RhshfFacility2Reference)).IsSuccess);

        var r = await h.ReadAsync(id);
        Assert.Equal(ApprovalRequestStatus.Submitted, r.Status);
        Assert.Equal(Stage.FinancialControlMaker, r.CurrentStage);
        Assert.Empty(r.DecisionsOn(2));
        Assert.Equal(h.RhshfFacility2Id, r.FacilityId);
        Assert.False((await h.VerifyAsync(id, 1, 250_000m, h.RhshfFacilityId)).IsEligible);
        Assert.False((await h.VerifyAsync(id, 2, 250_000m, h.RhshfFacility2Id)).IsEligible);
    }

    [Fact]
    public async Task MC_012_and_EVID_replaced_evidence_needs_approval_again_from_the_first_stage()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.ApproveAllAsync(id);
        var original = (await h.ReadAsync(id)).Evidence.Single();

        var replaced = await h.AddEvidenceAsync(id, "corrected bank confirmation", supersedes: original.Id);
        Assert.True(replaced.IsSuccess, replaced.Error);

        var r = await h.ReadAsync(id);
        Assert.Equal(2, r.Version);
        Assert.Equal(ApprovalRequestStatus.Submitted, r.Status);
        Assert.Equal(Stage.InternalControlMaker, r.CurrentStage);
        Assert.Empty(r.DecisionsOn(2));
        // Never replaced: both files stay, the old one marked as replaced and out of the current set.
        Assert.Equal(2, r.Evidence.Count);
        Assert.Equal(replaced.Data, Assert.Single(r.ActiveEvidence()).Id);
        Assert.NotEqual(r.VersionRow(1)!.EvidenceFingerprint, r.VersionRow(2)!.EvidenceFingerprint);
        // A file can be replaced once; a correction of the correction names the newer file.
        Assert.False((await h.AddEvidenceAsync(id, "again", supersedes: original.Id)).IsSuccess);
    }

    [Fact]
    public async Task EVID_evidence_is_fingerprinted_on_upload_and_readable_only_by_reviewers()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.ManualCollectionMatch);
        var evidence = (await h.ReadAsync(id)).Evidence.Single();
        Assert.Equal(ApprovalEvidence.HashOf("bank confirmation"u8.ToArray()), evidence.Sha256);

        async Task<bool> CanRead(Guid user)
        {
            await using var db = h.Ctx();
            return (await new GetApprovalEvidenceFileHandler(h.Repo(db), h.Authority(db), h.Storage, h.Clock)
                .Handle(new GetApprovalEvidenceFileQuery(evidence.Id, user))).IsSuccess;
        }

        Assert.True(await CanRead(Requester));
        Assert.True(await CanRead(IcMaker));
        Assert.True(await CanRead(IcChecker));
        // FC roles are not on this request's chain; administrators and auditors are not reviewers.
        Assert.False(await CanRead(FcMaker));
        Assert.False(await CanRead(Admin));
        Assert.False(await CanRead(Auditor));
        Assert.False(await CanRead(Outsider));

        // Only the requester adds evidence.
        Assert.False((await h.AddEvidenceAsync(id, "from someone else", by: IcMaker)).IsSuccess);

        // A file changed in storage is refused, not served.
        h.Storage.Tamper(evidence.StoragePath);
        await using var db2 = h.Ctx();
        var tampered = await new GetApprovalEvidenceFileHandler(h.Repo(db2), h.Authority(db2), h.Storage, h.Clock)
            .Handle(new GetApprovalEvidenceFileQuery(evidence.Id, IcMaker));
        Assert.False(tampered.IsSuccess);
        Assert.Contains("no longer matches", tampered.Error);
    }

    [Fact]
    public async Task MC_017_returned_request_gets_a_new_version_and_keeps_its_history()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        Assert.True((await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Return, IcChecker, comment: "Wrong account")).IsSuccess);

        var r = await h.ReadAsync(id);
        Assert.Equal(ApprovalRequestStatus.Returned, r.Status);
        Assert.Equal(2, r.Version);
        Assert.Contains("Wrong account", r.VersionRow(2)!.Reason);
        Assert.Equal(2, r.DecisionsOn(1).Count);

        // The requester corrects and resubmits; the chain starts again, earlier decisions kept.
        Assert.True((await h.AmendAsync(id, 200_000m)).IsSuccess);
        Assert.True((await h.SubmitAsync(id)).IsSuccess);
        r = await h.ReadAsync(id);
        Assert.Equal(3, r.Version);
        Assert.Equal(ApprovalRequestStatus.Submitted, r.Status);
        Assert.Equal(Stage.InternalControlMaker, r.CurrentStage);
        Assert.Equal(2, r.Decisions.Count);
        Assert.Equal([1, 2, 3], r.Versions.Select(v => v.Version).OrderBy(v => v));
    }

    [Fact]
    public async Task MC_016_rejected_request_cannot_post_or_change()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.GrainOffset);
        await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker);
        await h.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Reject, FcChecker, comment: "Price not supported");

        var gate = await h.VerifyAsync(id, 1, 250_000m);

        Assert.Equal(ApprovalGateOutcome.NotApproved, gate.Outcome);
        Assert.Contains(gate.Problems, p => p.Contains("rejected"));
        Assert.False((await h.AmendAsync(id, 1m)).IsSuccess);
        Assert.False((await h.SubmitAsync(id)).IsSuccess);
    }

    // ── Repeats, concurrency, restart, history ───────────────────────────────────────────────

    [Fact]
    public async Task MC_019_duplicate_approval_request_is_idempotent()
    {
        var h = await Started();
        var first = await h.RaiseAsync(ApprovalActionType.Refund, 5_000m, key: "LR011-REFUND-77");
        var again = await h.RaiseAsync(ApprovalActionType.Refund, 5_000m, key: "LR011-REFUND-77");
        var different = await h.RaiseAsync(ApprovalActionType.Refund, 6_000m, key: "LR011-REFUND-77");

        Assert.True(first.IsSuccess && again.IsSuccess);
        Assert.Equal(first.Data!.Id, again.Data!.Id);
        Assert.True(again.Data.AlreadyExisted);
        Assert.False(different.IsSuccess);
        await using var db = h.Ctx();
        Assert.Equal(1, await db.ApprovalRequests.CountAsync(r => r.IdempotencyKey == "LR011-REFUND-77"));

        // Pressing the same decision twice records it once.
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        Assert.True((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker, version: 1)).IsSuccess);
        Assert.False((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker, version: 1)).IsSuccess);
        Assert.Single((await h.ReadAsync(id)).Decisions);
    }

    [Fact]
    public async Task MC_018_concurrent_approvals_make_one_valid_transition()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);

        // Two IC checkers open the same request and both decide before either saves.
        await using var dbA = h.Ctx();
        await using var dbB = h.Ctx();
        var repoA = h.Repo(dbA);
        var repoB = h.Repo(dbB);
        var a = (await repoA.GetRequestAsync(id))!;
        var b = (await repoB.GetRequestAsync(id))!;
        var whoA = await h.Authority(dbA).ReadAsync(IcChecker, "A");
        var whoB = await h.Authority(dbB).ReadAsync(IcChecker2, "B");
        Assert.True(a.Decide(Stage.InternalControlChecker, Outcome.Approve, 1, null, whoA, null, h.Clock.Now).IsSuccess);
        Assert.True(b.Decide(Stage.InternalControlChecker, Outcome.Reject, 1, "No", whoB, null, h.Clock.Now).IsSuccess);

        var savedA = await repoA.TrySaveAsync();
        var savedB = await repoB.TrySaveAsync();

        Assert.True(savedA);
        Assert.False(savedB);
        var r = await h.ReadAsync(id);
        Assert.Equal((ApprovalRequestStatus.Pending, Stage.FinancialControlMaker), (r.Status, r.CurrentStage!.Value));
        Assert.Contains(r.Decisions, d => d.Stage == Stage.InternalControlChecker && d.DeciderUserId == IcChecker);
        // The in-memory provider has no transaction, so the loser's decision row can linger here; on
        // MySQL the save is one transaction and the (request, version, stage) key refuses it as well:
        // ApprovalEngineRealDbTests.MC_018 and check D on TEST.
    }

    [Fact]
    public async Task MC_029_restart_keeps_approval_state()
    {
        var name = "Approvals_restart_" + Guid.NewGuid();
        var before = new ApprovalHarness(name);
        await before.SeedAsync();
        var id = await before.SubmittedAsync(ApprovalActionType.Refund);
        await before.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        await before.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker);

        // A new process: new contexts, new handlers, nothing carried in memory.
        var after = new ApprovalHarness(name);
        var r = await after.ReadAsync(id);
        Assert.Equal((ApprovalRequestStatus.Pending, Stage.FinancialControlMaker, 1), (r.Status, r.CurrentStage!.Value, r.Version));
        Assert.True((await after.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker)).IsSuccess);
        Assert.True((await after.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Approve, FcChecker)).IsSuccess);
        Assert.Equal(ApprovalRequestStatus.Approved, (await after.ReadAsync(id)).Status);
    }

    [Fact]
    public async Task MC_025_historical_approval_replay_is_complete()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.Refund);
        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Return, IcChecker, comment: "Missing statement");
        await h.AddEvidenceAsync(id, "statement");
        await h.SubmitAsync(id);
        await h.ApproveAllAsync(id);

        await using var db = h.Ctx();
        var detail = await new GetApprovalRequestHandler(h.Repo(db), h.Authority(db), h.Switches, h.Clock)
            .Handle(new GetApprovalRequestQuery(id, Auditor, "Audrey Auditor"));

        Assert.True(detail.IsSuccess, detail.Error);
        var d = detail.Data!;
        Assert.Equal(
            ["Created", "EvidenceAdded", "Submitted", "Decided", "Returned", "EvidenceAdded", "Resubmitted",
             "Decided", "Decided", "Decided", "Decided", "Approved"],
            d.Events.Select(e => e.EventType));
        Assert.Equal(Enumerable.Range(1, d.Events.Count), d.Events.Select(e => e.Sequence));
        Assert.Equal(6, d.Decisions.Count);
        Assert.Equal(2, d.Decisions.Count(x => !x.CountsNow));
        Assert.Equal([3, 2, 1], d.Versions.Select(v => v.Version));
        // The auditor sees the trail, not the files.
        Assert.Empty(d.Evidence);
        Assert.Equal("Approved", d.Status);
    }

    // ── The switch ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ApprovalEngineEnabled_is_registered_off_and_off_refuses_everything()
    {
        var h = await Started();
        await using (var db = h.Ctx())
        {
            var sw = await db.FinancialSwitches.SingleAsync(s => s.Name == FinancialSwitchNames.ApprovalEngineEnabled);
            Assert.False(sw.IsOn);
        }
        var id = await h.SubmittedAsync(ApprovalActionType.GrainOffset);
        await h.ApproveAllAsync(id);
        h.Switches.On.Remove(FinancialSwitchNames.ApprovalEngineEnabled);

        Assert.False((await h.RaiseAsync(ApprovalActionType.Refund, 1m)).IsSuccess);
        Assert.Equal(ApprovalGateOutcome.NotEnabled, (await h.VerifyAsync(id, 1, 250_000m)).Outcome);
        var portal = await new GetPortalApprovalStagesHandler(h.Routing(h.Ctx()), h.Switches)
            .Handle(new GetPortalApprovalStagesQuery("GrainOffset", RhshfProgramme, 10m));
        Assert.Equal(PortalApprovalStagesRefusal.NotEnabled, portal.Refusal);
    }

    [Fact]
    public async Task My_approvals_lists_what_I_may_decide_and_not_what_I_may_not()
    {
        var h = await Started();
        var refund = await h.SubmittedAsync(ApprovalActionType.Refund);
        var grain = await h.SubmittedAsync(ApprovalActionType.GrainOffset);

        async Task<MyApprovalsView> Queue(Guid user)
        {
            await using var db = h.Ctx();
            return (await new GetMyApprovalsHandler(h.Repo(db), h.Authority(db), h.Switches, h.Clock)
                .Handle(new GetMyApprovalsQuery(user, Name(user)))).Data!;
        }

        Assert.Equal([refund], (await Queue(IcMaker)).WaitingForMe.Select(i => i.Id));
        Assert.Equal([grain], (await Queue(FcMaker)).WaitingForMe.Select(i => i.Id));
        Assert.Empty((await Queue(Admin)).WaitingForMe);
        Assert.Empty((await Queue(Requester)).WaitingForMe);
        Assert.Equal(2, (await Queue(Requester)).Mine.Count);

        await h.DecideAsync(refund, Stage.InternalControlMaker, Outcome.Recommend, IcBoth);
        // Ibe recommended, so the IC checker step is not offered to Ibe.
        Assert.DoesNotContain(refund, (await Queue(IcBoth)).WaitingForMe.Select(i => i.Id));
        Assert.Contains(refund, (await Queue(IcChecker)).WaitingForMe.Select(i => i.Id));
    }
}
