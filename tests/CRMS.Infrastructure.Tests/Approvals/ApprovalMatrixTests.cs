using CRMS.Application.Approvals;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.EntityFrameworkCore;
using static CRMS.Infrastructure.Tests.Approvals.ApprovalHarness;
using R = CRMS.Domain.Constants.Roles;
using Outcome = CRMS.Domain.Aggregates.Approvals.ApprovalDecisionOutcome;
using Stage = CRMS.Domain.Aggregates.Approvals.ApprovalStage;

namespace CRMS.Infrastructure.Tests.Approvals;

/// <summary>
/// The one approval matrix (CRMS-LR-012 A1, A2, MATRIX, COVER, ROUTINE): the starting matrix, how it
/// routes each action, the escalation threshold, its versions and their two-person changes, and the
/// portal's read of it.
/// </summary>
public class ApprovalMatrixTests
{
    private static async Task<ApprovalHarness> Started()
    {
        var h = new ApprovalHarness();
        await h.SeedAsync();
        return h;
    }

    private static async Task<IReadOnlyList<Stage>> StagesFor(ApprovalHarness h, ApprovalActionType action, decimal amount = 100_000m,
        string programme = RhshfProgramme)
    {
        await using var db = h.Ctx();
        var route = await h.Routing(db).RouteAsync(action, programme, amount);
        Assert.True(route.IsSuccess, route.Error);
        return route.Value.Stages;
    }

    [Fact]
    public async Task A2_the_starting_matrix_is_seeded_once_as_version_1()
    {
        var h = await Started();
        await using var db = h.Ctx();
        await CRMS.Infrastructure.Persistence.ApprovalMatrixSeeder.SeedAsync(db, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        var v = await db.ApprovalMatrixVersions.SingleAsync();
        Assert.Equal((1, ApprovalMatrixStatus.Active), (v.Version, v.Status));
        Assert.True(ApprovalMatrixVersion.Validate(v.Rules).IsSuccess);
    }

    [Fact]
    public async Task COVER_every_action_has_a_route_and_DOD_09_reversals_and_adjustments_need_all_four()
    {
        var h = await Started();
        foreach (var action in Enum.GetValues<ApprovalActionType>())
            Assert.NotNull(await StagesFor(h, action));

        foreach (var action in new[] { ApprovalActionType.SuspenseAllocation, ApprovalActionType.Refund, ApprovalActionType.Reversal,
                     ApprovalActionType.Adjustment, ApprovalActionType.SettlementCorrection, ApprovalActionType.ExcessValueResolution })
            Assert.Equal(ApprovalRoles.AllStages, await StagesFor(h, action));
        Assert.Equal([Stage.FinancialControlMaker, Stage.FinancialControlChecker], await StagesFor(h, ApprovalActionType.UnknownPostingResolution));
        Assert.Equal([Stage.FinancialControlMaker, Stage.FinancialControlChecker], await StagesFor(h, ApprovalActionType.NoMoneyExceptionResolution, 0m));
    }

    [Fact]
    public async Task MC_026_and_ROUTINE_routine_automated_repayment_needs_no_manual_stage()
    {
        var h = await Started();

        Assert.Empty(await StagesFor(h, ApprovalActionType.AutomaticCollection, 50_000m));
        var raised = await h.RaiseAsync(ApprovalActionType.AutomaticCollection, 50_000m);
        Assert.False(raised.IsSuccess);
        Assert.Contains("needs no manual approval", raised.Error);

        // Even above an escalation threshold: escalation raises fewer than four stages, never none.
        await h.SetPolicyAsync(ServicingPolicyKeys.ApprovalEscalationThreshold, "10000");
        Assert.Empty(await StagesFor(h, ApprovalActionType.AutomaticCollection, 50_000m));
    }

    [Fact]
    public async Task MC_027_grain_offset_money_facts_go_FC_maker_then_FC_checker()
    {
        var h = await Started();
        Assert.Equal([Stage.FinancialControlMaker, Stage.FinancialControlChecker], await StagesFor(h, ApprovalActionType.GrainOffset));

        var id = await h.SubmittedAsync(ApprovalActionType.GrainOffset);
        Assert.Equal(Stage.FinancialControlMaker, (await h.ReadAsync(id)).CurrentStage);
        Assert.False((await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker)).IsSuccess);
        Assert.False((await h.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Approve, FcChecker)).IsSuccess);
        Assert.True((await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker)).IsSuccess);
        Assert.True((await h.DecideAsync(id, Stage.FinancialControlChecker, Outcome.Approve, FcChecker)).IsSuccess);
        Assert.Equal(ApprovalRequestStatus.Approved, (await h.ReadAsync(id)).Status);
    }

    [Fact]
    public async Task MC_028_cash_suspense_resolution_goes_through_all_four_stages_in_order()
    {
        var h = await Started();
        var id = await h.SubmittedAsync(ApprovalActionType.SuspenseAllocation);

        var order = new List<Stage>();
        while ((await h.ReadAsync(id)).CurrentStage is { } stage)
        {
            order.Add(stage);
            // Every later stage is refused while this one is open.
            foreach (var later in ApprovalRoles.AllStages.Where(s => s > stage))
                Assert.False((await h.DecideAsync(id, later, ApprovalRoles.IsMaker(later) ? Outcome.Recommend : Outcome.Approve, FcChecker2)).IsSuccess);
            var who = stage switch
            {
                Stage.InternalControlMaker => IcMaker, Stage.InternalControlChecker => IcChecker,
                Stage.FinancialControlMaker => FcMaker, _ => FcChecker,
            };
            Assert.True((await h.DecideAsync(id, stage, ApprovalRoles.IsMaker(stage) ? Outcome.Recommend : Outcome.Approve, who)).IsSuccess);
        }

        Assert.Equal(ApprovalRoles.AllStages, order);
        Assert.Equal(ApprovalRequestStatus.Approved, (await h.ReadAsync(id)).Status);
    }

    [Fact]
    public async Task SOD_010_cross_stage_role_combinations_follow_the_matrix()
    {
        var h = await Started();
        // Manual matching of collection-account cash: IC maker and IC checker only.
        var id = await h.SubmittedAsync(ApprovalActionType.ManualCollectionMatch);
        Assert.Equal([Stage.InternalControlMaker, Stage.InternalControlChecker], (await h.ReadAsync(id)).RequiredStages);
        Assert.False((await h.DecideAsync(id, Stage.FinancialControlMaker, Outcome.Recommend, FcMaker)).IsSuccess);

        await h.DecideAsync(id, Stage.InternalControlMaker, Outcome.Recommend, IcMaker);
        await h.DecideAsync(id, Stage.InternalControlChecker, Outcome.Approve, IcChecker);

        var r = await h.ReadAsync(id);
        Assert.Equal(ApprovalRequestStatus.Approved, r.Status);
        Assert.Equal([R.InternalControlMaker, R.InternalControlChecker], r.Decisions.OrderBy(d => d.Stage).Select(d => d.RoleUsed));
        Assert.True((await h.VerifyAsync(id, 1, 250_000m)).IsEligible);
    }

    [Fact]
    public async Task A2_with_no_escalation_threshold_set_nothing_is_escalated_and_the_page_says_not_yet_set()
    {
        var h = await Started();
        Assert.Equal(2, (await StagesFor(h, ApprovalActionType.GrainOffset, 999_999_999m)).Count);

        await using var db = h.Ctx();
        var view = (await new GetApprovalMatrixHandler(h.Repo(db), h.Policy(db), h.Switches, h.Clock).Handle(new GetApprovalMatrixQuery())).Data!;
        Assert.Null(view.EscalationThreshold.Value);
        Assert.All(view.Limits, l => Assert.Null(l.Value));
        Assert.Equal(1, view.InForce!.Version);
        Assert.Equal(ApprovalMatrixVersion.StartingRules().Count, view.InForce.Rules.Count);
    }

    [Fact]
    public async Task MATRIX_and_DOD_02_a_new_version_needs_a_second_person_and_takes_effect_on_its_date()
    {
        var h = await Started();
        // RH-SHF grain offsets from 1m upward need all four; below that, the starting rule.
        var rules = ApprovalMatrixVersion.StartingRules().ToList();
        rules.Add(new ApprovalMatrixRule(ApprovalActionType.GrainOffset, RhshfProgramme, 0m, 1_000_000m,
            [Stage.FinancialControlMaker, Stage.FinancialControlChecker]));
        rules.Add(new ApprovalMatrixRule(ApprovalActionType.GrainOffset, RhshfProgramme, 1_000_000m, null, ApprovalRoles.AllStages));

        await using var db = h.Ctx();
        var propose = new ProposeApprovalMatrixHandler(h.Repo(db), h.RoleRepo(), h.Clock);
        var proposed = await propose.Handle(new ProposeApprovalMatrixCommand(rules, h.Clock.Now.AddDays(1), "BOA memo 12", Admin, "Ade"));
        Assert.True(proposed.IsSuccess, proposed.Error);
        // One open proposal at a time.
        Assert.False((await propose.Handle(new ProposeApprovalMatrixCommand(rules, null, "Again", RiskManager, "Remi"))).IsSuccess);

        var version = (await h.Repo(db).GetMatrixVersionAsync(proposed.Data))!;
        var approve = new ApproveApprovalMatrixHandler(h.Repo(db), h.RoleRepo());
        Assert.False((await approve.Handle(new ApproveApprovalMatrixCommand(proposed.Data, version.Revision, Admin, "Ade"))).IsSuccess);
        Assert.False((await approve.Handle(new ApproveApprovalMatrixCommand(proposed.Data, version.Revision, FcChecker, "Funmi"))).IsSuccess);
        Assert.True((await approve.Handle(new ApproveApprovalMatrixCommand(proposed.Data, version.Revision, RiskManager, "Remi"))).IsSuccess);

        // Approved for tomorrow: today still routes by v1.
        Assert.Equal(2, (await StagesFor(h, ApprovalActionType.GrainOffset, 2_000_000m)).Count);
        h.Clock.Now = h.Clock.Now.AddDays(2);
        Assert.Equal(4, (await StagesFor(h, ApprovalActionType.GrainOffset, 2_000_000m)).Count);
        Assert.Equal(2, (await StagesFor(h, ApprovalActionType.GrainOffset, 500_000m)).Count);
        Assert.Equal(2, (await StagesFor(h, ApprovalActionType.GrainOffset, 2_000_000m, "NAMP")).Count);

        // Raised now, a request records the version that routed it.
        var raised = await h.RaiseAsync(ApprovalActionType.GrainOffset, 2_000_000m);
        Assert.Equal(2, (await h.ReadAsync(raised.Data!.Id)).MatrixVersion);
        await using var check = h.Ctx();
        var all = await check.ApprovalMatrixVersions.OrderBy(v => v.Version).ToListAsync();
        Assert.Equal([ApprovalMatrixStatus.Superseded, ApprovalMatrixStatus.Active], all.Select(v => v.Status));
    }

    [Fact]
    public void MATRIX_a_matrix_with_a_gap_an_overlap_or_a_manual_action_without_stages_is_refused()
    {
        var start = ApprovalMatrixVersion.StartingRules();
        Assert.True(ApprovalMatrixVersion.Validate(start).IsSuccess);

        var noStages = start.Select(r => r.Action == ApprovalActionType.Refund ? r with { Stages = [] } : r).ToList();
        Assert.False(ApprovalMatrixVersion.Validate(noStages).IsSuccess);

        var gap = start.Where(r => r.Action != ApprovalActionType.Refund).Append(
            new ApprovalMatrixRule(ApprovalActionType.Refund, null, 0m, 1000m, ApprovalRoles.AllStages)).Append(
            new ApprovalMatrixRule(ApprovalActionType.Refund, null, 2000m, null, ApprovalRoles.AllStages)).ToList();
        Assert.False(ApprovalMatrixVersion.Validate(gap).IsSuccess);

        var missing = start.Where(r => r.Action != ApprovalActionType.Reversal).ToList();
        Assert.False(ApprovalMatrixVersion.Validate(missing).IsSuccess);

        var twice = start.Select(r => r.Action == ApprovalActionType.Refund
            ? r with { Stages = [Stage.InternalControlMaker, Stage.InternalControlMaker] } : r).ToList();
        Assert.False(ApprovalMatrixVersion.Validate(twice).IsSuccess);
    }

    [Fact]
    public async Task A1_the_portal_reads_the_stages_from_the_one_matrix()
    {
        var h = await Started();
        await using var db = h.Ctx();
        var handler = new GetPortalApprovalStagesHandler(h.Routing(db), h.Switches);

        var grain = await handler.Handle(new GetPortalApprovalStagesQuery("GRAIN_OFFSET", RhshfProgramme, 750_000m));
        var auto = await handler.Handle(new GetPortalApprovalStagesQuery("AutomaticCollection", RhshfProgramme, 750_000m));
        var unknown = await handler.Handle(new GetPortalApprovalStagesQuery("PayEveryone", RhshfProgramme, 1m));
        var number = await handler.Handle(new GetPortalApprovalStagesQuery("3", RhshfProgramme, 1m));

        Assert.Equal(["FinancialControlMaker", "FinancialControlChecker"], grain.Data!.Stages);
        Assert.True(grain.Data.ManualApprovalRequired);
        Assert.Null(grain.Data.EscalationThreshold);
        Assert.Equal(1, grain.Data.MatrixVersion);
        Assert.False(auto.Data!.ManualApprovalRequired);
        Assert.Equal(PortalApprovalStagesRefusal.Invalid, unknown.Refusal);
        Assert.Equal(PortalApprovalStagesRefusal.Invalid, number.Refusal);
    }
}
