using CRMS.Application.Posting;
using CRMS.Application.Certification;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Certification;

/// <summary>
/// The FinancialActivationGate suite (CRMS-LR-020 TS-13): activation phases 0 to 5 as switch-registry states (PHASES),
/// what each switch change records (SW-AUDIT), shadow mode that records and compares but posts nothing, a scoped pilot
/// enforced where money moves, deactivation, and the production guard that keeps posting switches off until G8 is signed
/// (DOD-16). The UAT steps UAT-033, UAT-034 and UAT-035 are proven here first and repeated on staging.
/// </summary>
public class ActivationGateTests
{
    private const decimal Pay = 100_000m;

    // ── PHASES ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PHASES_a_switch_in_shadow_reads_off_everywhere_and_says_it_is_in_shadow()
    {
        var h = await CertificationHarness.StartAsync();
        await h.SetSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, activation: new ActivationSettings(ActivationPhase.Shadow));

        var sw = await h.ReadSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled);
        Assert.True(sw.IsOn);
        Assert.Equal(ActivationPhase.Shadow, sw.EffectivePhase);
        Assert.False(sw.AppliesTo(CertificationHarness.Environment, SwitchProgrammes.Rhshf, null));
        Assert.True(sw.IsShadowFor(CertificationHarness.Environment, SwitchProgrammes.Rhshf, null));
        await using var db = h.Ctx();
        var reader = new FinancialSwitchService(new FinancialSwitchRepository(db), h.Env, NullLogger<FinancialSwitchService>.Instance);
        Assert.False(await reader.IsOnAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, SwitchProgrammes.Rhshf));
    }

    [Fact]
    public async Task PHASES_a_phase_belongs_only_to_a_posting_switch_a_pilot_must_be_scoped_and_limits_belong_to_a_pilot()
    {
        var h = await CertificationHarness.StartAsync();

        var notPosting = await h.RequestSwitchAsync(FinancialSwitchNames.FacLoanStatementsEnabled, true, activation: new ActivationSettings(ActivationPhase.Pilot));
        Assert.False(notPosting.IsSuccess);
        var unscoped = await h.RequestSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, activation: new ActivationSettings(ActivationPhase.Pilot));
        Assert.False(unscoped.IsSuccess);
        Assert.Contains("pilot must be limited", unscoped.Error);
        var limitsInGeneral = await h.RequestSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, "RHSHF",
            new ActivationSettings(ActivationPhase.General, MaxAmountPerPosting: 1_000m));
        Assert.False(limitsInGeneral.IsSuccess);
        var zeroLimit = await h.RequestSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, "RHSHF",
            new ActivationSettings(ActivationPhase.Pilot, MaxAmountPerPosting: 0m));
        Assert.False(zeroLimit.IsSuccess);
        var disabledAsOn = await h.RequestSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, "RHSHF",
            new ActivationSettings(ActivationPhase.Disabled));
        Assert.False(disabledAsOn.IsSuccess);
        var envWide = await h.RequestSwitchAsync(FinancialSwitchNames.CashCollectionAccountRoute, true,
            activation: new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "RHS-1"));
        Assert.False(envWide.IsSuccess);

        Assert.True((await h.RequestSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, "RHSHF",
            new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "rhs-1, RHS-2", MaxAmountPerPosting: 500_000m, MaxPostingsPerDay: 3))).IsSuccess);
    }

    [Fact]
    public async Task PHASES_in_production_a_switch_moves_forward_one_phase_at_a_time_and_never_on_its_own()
    {
        var h = await CertificationHarness.StartAsync(production: true);
        await h.SignAllAsync();
        var name = FinancialSwitchNames.CashRepaymentPostingEnabled;

        var noPhase = await h.RequestSwitchAsync(name, true, "RHSHF");
        Assert.False(noPhase.IsSuccess);
        var skip = await h.RequestSwitchAsync(name, true, "RHSHF", new ActivationSettings(ActivationPhase.General));
        Assert.False(skip.IsSuccess);
        Assert.Contains("one phase at a time", skip.Error);

        foreach (var phase in new[] { ActivationPhase.Shadow, ActivationPhase.Pilot, ActivationPhase.ControlledExpansion, ActivationPhase.General,
                     ActivationPhase.PostActivationMonitoring })
        {
            var settings = phase is ActivationPhase.Pilot ? new ActivationSettings(phase, FacilityScope: h.Posting.FacilityReference) : new ActivationSettings(phase);
            await h.SetSwitchAsync(name, true, "RHSHF", settings);
            Assert.Equal(phase, (await h.ReadSwitchAsync(name)).EffectivePhase);
        }
        // Back down is always allowed, straight to off.
        await h.SetSwitchAsync(name, false);
        Assert.Equal(ActivationPhase.Disabled, (await h.ReadSwitchAsync(name)).EffectivePhase);
    }

    [Fact]
    public async Task PHASES_outside_production_the_switches_behave_as_before_with_no_phase_needed()
    {
        var h = await CertificationHarness.StartAsync(production: false);
        await h.SetSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true);
        var sw = await h.ReadSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled);
        Assert.Null(sw.Phase);
        Assert.Equal(ActivationPhase.General, sw.EffectivePhase);
        Assert.True(sw.AppliesTo(CertificationHarness.Environment, SwitchProgrammes.Namp, null));
    }

    // ── SW-AUDIT ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SW_AUDIT_each_change_records_environment_programme_product_scope_phase_limits_reference_and_who()
    {
        var h = await CertificationHarness.StartAsync();
        var r = await h.RequestSwitchAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, true, "RH-SHF-DRY-2026",
            new ActivationSettings(ActivationPhase.Pilot, BranchScope: "Kano", FacilityScope: "RHS-9", MaxAmountPerPosting: 2_000_000m, MaxPostingsPerDay: 5),
            products: "rhshf-in");
        Assert.True(r.IsSuccess, r.Error);
        Assert.True((await h.ApproveSwitchAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled)).IsSuccess);

        var sw = await h.ReadSwitchAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled);
        Assert.Equal("UAT", sw.Environment);
        Assert.Equal("RHSHF", sw.ProgrammeScope);
        Assert.Equal("RHSHF-IN", sw.ProductScope);
        Assert.Equal("BOA-REL-24", sw.ApprovalReference);
        Assert.Equal(ApprovalHarness.Admin, sw.ActivatedByUserId);
        Assert.NotNull(sw.ActivatedAt);
        Assert.False(string.IsNullOrWhiteSpace(sw.DeactivationProcedure));
        var approved = sw.Changes.Single(c => c.Action == FinancialSwitchChangeAction.Approved);
        Assert.Equal(ActivationPhase.Pilot, approved.Phase);
        Assert.Equal("KANO", approved.BranchScope);
        Assert.Equal("RHS-9", approved.FacilityScope);
        Assert.Equal(2_000_000m, approved.MaxAmountPerPosting);
        Assert.Equal(5, approved.MaxPostingsPerDay);
        Assert.Equal(CertificationHarness.Maker, approved.RequestedByUserId);
        Assert.Equal(ApprovalHarness.Admin, approved.ActorUserId);
        var requested = sw.Changes.Single(c => c.Action == FinancialSwitchChangeAction.Requested);
        Assert.Equal(ActivationPhase.Pilot, requested.Phase);
        Assert.True(await AuditRowsAsync(h) >= 2);
    }

    private static async Task<int> AuditRowsAsync(CertificationHarness h)
    {
        await using var db = h.Ctx();
        return await db.AuditLogs.CountAsync();
    }

    // ── DOD-16 and the G8 guard ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task DOD_16_in_production_a_posting_switch_cannot_be_turned_on_until_G8_is_signed_for_its_programme()
    {
        var h = await CertificationHarness.StartAsync(production: true);
        var name = FinancialSwitchNames.CashRepaymentPostingEnabled;

        var before = await h.RequestSwitchAsync(name, true, "RHSHF", new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "RHS-1"));
        Assert.False(before.IsSuccess);
        Assert.Contains("G8", before.Error);
        // Shadow posts nothing, so it may come before G8.
        await h.SetSwitchAsync(name, true, "RHSHF", new ActivationSettings(ActivationPhase.Shadow));
        // Naming no programme is refused: G8 is signed per programme.
        var allProgrammes = await h.RequestSwitchAsync(name, true, null, new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "RHS-1"));
        Assert.False(allProgrammes.IsSuccess);

        await h.SignAllAsync(SwitchProgrammes.Rhshf);
        await h.SetSwitchAsync(name, true, "RHSHF", new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "RHS-1"));
        // Signed for RH-SHF is not signed for NAMP.
        var namp = await h.RequestSwitchAsync(FinancialSwitchNames.MixedRepaymentEnabled, true, "RHSHF,NAMP", new ActivationSettings(ActivationPhase.Shadow));
        Assert.True(namp.IsSuccess);
        Assert.True((await h.ApproveSwitchAsync(FinancialSwitchNames.MixedRepaymentEnabled)).IsSuccess);
        var nampPilot = await h.RequestSwitchAsync(FinancialSwitchNames.MixedRepaymentEnabled, true, "RHSHF,NAMP",
            new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "RHS-1"));
        Assert.False(nampPilot.IsSuccess);
        Assert.Contains("NAMP", nampPilot.Error);
        // Turning off is never refused.
        await h.SetSwitchAsync(name, false);
    }

    [Fact]
    public async Task DOD_16_the_guard_is_checked_again_at_approval_so_a_revoked_G8_stops_an_activation_in_flight()
    {
        var h = await CertificationHarness.StartAsync(production: true);
        await h.SignAllAsync();
        var name = FinancialSwitchNames.FinancialReversalEnabled;
        await h.SetSwitchAsync(name, true, "RHSHF", new ActivationSettings(ActivationPhase.Shadow));
        Assert.True((await h.RequestSwitchAsync(name, true, "RHSHF", new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "RHS-1"))).IsSuccess);

        var g8 = await h.GateAsync(ReleaseGateCode.G8);
        await using (var db = h.Ctx())
            Assert.True((await h.Gates(db).RevokeAsync(g8.Id, "P0 found in pilot rehearsal", CertificationHarness.Maker, "Remi Risk")).IsSuccess);

        var approve = await h.ApproveSwitchAsync(name);
        Assert.False(approve.IsSuccess);
        Assert.Equal(ActivationPhase.Shadow, (await h.ReadSwitchAsync(name)).EffectivePhase);
    }

    [Fact]
    public async Task DOD_16_an_environment_wide_production_switch_needs_G8_signed_for_all_programmes()
    {
        var h = await CertificationHarness.StartAsync(production: true);
        await h.SignAllAsync(SwitchProgrammes.Rhshf);
        var route = await h.RequestSwitchAsync(FinancialSwitchNames.CashCollectionAccountRoute, true);
        Assert.False(route.IsSuccess);
        Assert.Contains("ALL", route.Error);

        await h.SignAllAsync(ReleaseGateCatalogue.AllProgrammes);
        Assert.True((await h.RequestSwitchAsync(FinancialSwitchNames.CashCollectionAccountRoute, true)).IsSuccess);
    }

    [Fact]
    public async Task DOD_16_the_CPF_and_NAPEIFP_adapter_switches_wait_for_G8_signed_for_their_own_programme()
    {
        var h = await CertificationHarness.StartAsync(production: true);
        var cpf = FinancialSwitchNames.CpfRepaymentAdapterEnabled;
        var napeifp = FinancialSwitchNames.NapeifpRepaymentAdapterEnabled;
        Assert.True(FinancialSwitchNames.IsProductionGuarded(cpf));
        Assert.True(FinancialSwitchNames.IsProductionGuarded(napeifp));

        // Shadow first (one phase at a time), then a pilot: refused for both while no G8 is signed.
        await h.SetSwitchAsync(cpf, true, "CPF-ONION-2027", new ActivationSettings(ActivationPhase.Shadow));
        await h.SetSwitchAsync(napeifp, true, "NAPEIFP", new ActivationSettings(ActivationPhase.Shadow));
        var cpfBefore = await h.RequestSwitchAsync(cpf, true, "CPF-ONION-2027", new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "CPF-1"));
        Assert.False(cpfBefore.IsSuccess);
        Assert.Contains("G8", cpfBefore.Error);

        // G8 signed for RH-SHF covers neither programme.
        await h.SignAllAsync(SwitchProgrammes.Rhshf);
        Assert.False((await h.RequestSwitchAsync(napeifp, true, "NAPEIFP", new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "NAP-1"))).IsSuccess);

        // G8 for CPF covers a specific CPF programme, and still not NAPEIFP.
        await h.SignAllAsync(SwitchProgrammes.Cpf);
        await h.SetSwitchAsync(cpf, true, "CPF-ONION-2027", new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "CPF-1"));
        var nap = await h.RequestSwitchAsync(napeifp, true, "NAPEIFP", new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "NAP-1"));
        Assert.False(nap.IsSuccess);
        Assert.Contains("NAPEIFP", nap.Error);

        await h.SignAllAsync(SwitchProgrammes.Napeifp);
        await h.SetSwitchAsync(napeifp, true, "NAPEIFP", new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "NAP-1"));
    }

    [Fact]
    public async Task DOD_16_a_switch_that_cannot_post_money_is_not_held_back_by_G8()
    {
        var h = await CertificationHarness.StartAsync(production: true);
        Assert.True((await h.RequestSwitchAsync(FinancialSwitchNames.FacLoanStatementsEnabled, true, "RHSHF")).IsSuccess);
    }

    // ── UAT-033, UAT-035: off and deactivation ──────────────────────────────────────────────

    [Fact]
    public async Task UAT_033_with_the_switch_off_nothing_is_raised_recorded_or_sent()
    {
        var h = await CertificationHarness.StartAsync();
        h.Posting.Switches.On.Remove(FinancialSwitchNames.CashRepaymentPostingEnabled);
        var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-33");

        var r = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-33"));

        Assert.False(r.IsSuccess);
        Assert.Contains("is off", r.Error);
        Assert.Empty(await h.Posting.ReadQueueIdsAsync());
        Assert.Empty(h.Posting.PostingCalls());
        await using var db = h.Ctx();
        Assert.Equal(0, await db.ShadowPostingRecords.CountAsync());
    }

    [Fact]
    public async Task UAT_035_deactivation_blocks_new_postings_and_holds_queued_ones_without_sending()
    {
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync();
        var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-35");
        var queued = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-35"));
        Assert.True(queued.IsSuccess, queued.Error);

        await h.SetSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, false);
        h.Posting.Switches.On.Remove(FinancialSwitchNames.CashRepaymentPostingEnabled);

        var sent = await h.Posting.SendAsync(queued.Value.Id);
        Assert.False(sent.IsSuccess);
        Assert.StartsWith("Waiting:", sent.Error);
        Assert.Equal(PostingStatus.Queued, (await h.Posting.ReadAsync(queued.Value.Id)).Status);
        var approval2 = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-35B");
        Assert.False((await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, approval2, "BANK-35B"))).IsSuccess);
        Assert.Empty(h.Posting.PostingCalls());
    }

    // ── UAT-034: a scoped pilot ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task UAT_034_a_scoped_pilot_posts_only_for_the_approved_facilities()
    {
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "RHS-NOT-THIS-ONE"), "RHSHF");
        var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-34");

        var outside = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-34"));
        Assert.False(outside.IsSuccess);
        Assert.Contains("not in the", outside.Error);
        Assert.Empty(await h.Posting.ReadQueueIdsAsync());

        await h.SetSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, "RHSHF",
            new ActivationSettings(ActivationPhase.Pilot, FacilityScope: h.Posting.FacilityReference));
        var inside = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-34"));
        Assert.True(inside.IsSuccess, inside.Error);
        var sent = await h.Posting.SendAsync(inside.Value.Id);
        Assert.True(sent.IsSuccess, sent.Error);
        Assert.Single(h.Posting.CbsRepayments());
    }

    [Fact]
    public async Task UAT_034_a_pilot_limited_by_branch_refuses_a_facility_whose_branch_is_not_in_it()
    {
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Pilot, BranchScope: "Kano Main"), "RHSHF");
        var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-34B");
        var r = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-34B"));
        Assert.False(r.IsSuccess);
        Assert.Contains("branch", r.Error);
    }

    [Fact]
    public async Task UAT_034_a_pilot_refuses_a_posting_above_its_amount_limit_or_beyond_its_daily_count()
    {
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: h.Posting.FacilityReference,
            MaxAmountPerPosting: 150_000m, MaxPostingsPerDay: 1), "RHSHF");

        var big = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 200_000m, "BANK-BIG");
        var tooBig = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, 200_000m, big, "BANK-BIG"));
        Assert.False(tooBig.IsSuccess);
        Assert.Contains("limit", tooBig.Error);

        var first = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-D1");
        Assert.True((await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, first, "BANK-D1"))).IsSuccess);
        var second = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-D2");
        var over = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, second, "BANK-D2"));
        Assert.False(over.IsSuccess);
        Assert.Contains("a day", over.Error);

        // The next day counts afresh.
        h.Clock.Now = h.Clock.Now.AddDays(1);
        var third = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-D3");
        Assert.True((await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, third, "BANK-D3"))).IsSuccess);
    }

    [Fact]
    public async Task UAT_034_a_pilots_daily_limit_is_held_by_numbered_slots_one_per_posting_and_rechecked_at_send()
    {
        // The counter logic, in memory. The race itself (two raises at once both reading slot 1 free) is settled by the unique index on
        // (switch, day, slot) in MySQL, which the in-memory provider does not enforce: see the TEST check in test-environment-checks.md.
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: h.Posting.FacilityReference, MaxPostingsPerDay: 2), "RHSHF");
        var name = FinancialSwitchNames.CashRepaymentPostingEnabled;
        var day = DateOnly.FromDateTime(h.Clock.Now);

        var a = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-S1");
        var raisedA = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, a, "BANK-S1"));
        Assert.True(raisedA.IsSuccess, raisedA.Error);
        // The same posting submitted again holds its one slot; it never takes a second.
        Assert.True((await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, a, "BANK-S1"))).IsSuccess);
        await using (var db = h.Ctx())
        {
            var slots = await db.PilotDailySlots.AsNoTracking().Where(s => s.SwitchName == name && s.Day == day).ToListAsync();
            var only = Assert.Single(slots);
            Assert.Equal(1, only.Slot);
        }

        // A slot taken by a raise that then lost its race (no instruction): it still counts, so the limit is never exceeded.
        await using (var db = h.Ctx())
            Assert.True(await h.Repo(db).TryClaimSlotAsync(Domain.Aggregates.Certification.PilotDailySlot.Claim(name, day, 2, "Crms:CashRepayment:ELSEWHERE",
                "Other worker", h.Clock.Now)));
        var b = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-S2");
        var refused = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, b, "BANK-S2"));
        Assert.False(refused.IsSuccess);
        Assert.Contains("a day", refused.Error);

        // At send: a posting holding a slot goes; one that holds none on a full day waits (raised past the limit, as a race could leave it).
        Assert.True((await h.Posting.SendAsync(raisedA.Value.Id)).IsSuccess);
        await using (var db = h.Ctx())
        {
            var scope = h.Scope(db);
            var i = await db.FinancialPostingInstructions.AsNoTracking().SingleAsync(x => x.Id == raisedA.Value.Id);
            var f = await db.CreditFacilities.AsNoTracking().SingleAsync(x => x.Id == i.FacilityId);
            Assert.Equal(ActivationVerdictKind.Allowed, (await scope.CheckAsync(i, f, countToday: false)).Kind);
            db.PilotDailySlots.RemoveRange(db.PilotDailySlots.Where(s => s.SourceKey == ActivationScope.SlotKey(i)));
            await db.SaveChangesAsync();
            db.PilotDailySlots.Add(Domain.Aggregates.Certification.PilotDailySlot.Claim(name, day, 1, "Crms:CashRepayment:RACER", "Racer", h.Clock.Now));
            await db.SaveChangesAsync();
            var verdict = await scope.CheckAsync(i, f, countToday: false);
            Assert.Equal(ActivationVerdictKind.OutsidePilot, verdict.Kind);
            Assert.Contains("taken by others", verdict.Reason);
        }
    }

    [Fact]
    public async Task UAT_034_a_pilot_narrowed_after_a_posting_was_raised_holds_it_without_failing_it()
    {
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Pilot, FacilityScope: h.Posting.FacilityReference), "RHSHF");
        var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-N");
        var queued = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-N"));
        Assert.True(queued.IsSuccess, queued.Error);

        await h.SetSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, "RHSHF",
            new ActivationSettings(ActivationPhase.Pilot, FacilityScope: "RHS-ELSEWHERE"));
        var sent = await h.Posting.SendAsync(queued.Value.Id);

        Assert.False(sent.IsSuccess);
        Assert.StartsWith("Waiting:", sent.Error);
        Assert.Equal(PostingStatus.Queued, (await h.Posting.ReadAsync(queued.Value.Id)).Status);
        Assert.Empty(h.Posting.PostingCalls());
    }

    // ── Shadow mode ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PHASES_shadow_records_what_the_CRMS_would_post_once_and_sends_raises_and_claims_nothing()
    {
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Shadow), "RHSHF");
        h.Posting.Switches.On.Remove(FinancialSwitchNames.CashRepaymentPostingEnabled); // shadow reads off
        var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-SH");
        var draft = h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay, approval, "BANK-SH");

        var first = await h.Posting.SubmitAsync(draft);
        var again = await h.Posting.SubmitAsync(draft);

        Assert.False(first.IsSuccess);
        Assert.Contains("Shadow mode", first.Error);
        Assert.False(again.IsSuccess);
        await using var db = h.Ctx();
        var record = Assert.Single(await db.ShadowPostingRecords.AsNoTracking().ToListAsync());
        Assert.Equal(Pay, record.Amount);
        Assert.Equal("FT-002", record.TypeCode);
        Assert.Equal(h.Posting.FacilityReference, record.FacilityReference);
        Assert.Equal(h.Posting.Loan.Id, record.CbsLoanId);
        Assert.Equal(FinancialSwitchNames.CashRepaymentPostingEnabled, record.ShadowSwitches);
        Assert.Equal(ShadowComparisonStatus.Pending, record.Status);
        Assert.Empty(await h.Posting.ReadQueueIdsAsync());
        Assert.Empty(h.Posting.PostingCalls());
        Assert.Null((await h.Approvals.ReadAsync(approval.Id)).ExecutionClaimKey);
    }

    [Fact]
    public async Task PHASES_shadow_records_nothing_for_a_posting_that_would_have_been_refused()
    {
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Shadow), "RHSHF");
        h.Posting.Switches.On.Remove(FinancialSwitchNames.CashRepaymentPostingEnabled);
        var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, Pay, "BANK-SH2");

        // Asks for more than was approved: refused, not shadowed.
        var r = await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, Pay + 1m, approval, "BANK-SH2"));
        Assert.False(r.IsSuccess);
        Assert.DoesNotContain("Shadow mode", r.Error);
        await using var db = h.Ctx();
        Assert.Equal(0, await db.ShadowPostingRecords.CountAsync());
    }

    [Fact]
    public async Task PHASES_shadow_comparison_matches_differs_or_finds_nothing_in_core_banking_and_posts_nothing()
    {
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Shadow), "RHSHF");
        h.Posting.Switches.On.Remove(FinancialSwitchNames.CashRepaymentPostingEnabled);
        foreach (var (source, amount) in new[] { ("BANK-M", 100_000m), ("BANK-D", 70_000m), ("BANK-X", 30_000m) })
        {
            var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, amount, source);
            await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, amount, approval, source));
        }
        // A teller posts 100,000 and 65,000 in core banking itself while the CRMS is in shadow.
        Assert.True(h.Posting.Sim.Repay(h.Posting.Loan.Id, h.Posting.Sim.Today, 100_000m, "TELLER-1").IsSuccess);
        Assert.True(h.Posting.Sim.Repay(h.Posting.Loan.Id, h.Posting.Sim.Today, 65_000m, "TELLER-2").IsSuccess);
        var callsBefore = h.Posting.PostingCalls().Count;

        await using (var db = h.Ctx())
        {
            var counts = await new ShadowComparisonService(h.Repo(db), h.Posting.Sim.CreateFineractDirectService(), clock: h.Clock).RunAsync();
            Assert.Equal(2, counts.Compared);
        }
        // A week later nothing matched the 30,000.
        h.Clock.Now = h.Clock.Now.AddDays(ShadowComparisonService.WindowDays + 1);
        await using (var db = h.Ctx())
            await new ShadowComparisonService(h.Repo(db), h.Posting.Sim.CreateFineractDirectService(), clock: h.Clock).RunAsync();

        await using var read = h.Ctx();
        var rows = await read.ShadowPostingRecords.AsNoTracking().ToListAsync();
        Assert.Equal(ShadowComparisonStatus.Matched, rows.Single(r => r.SourceTransactionId == "BANK-M").Status);
        var differs = rows.Single(r => r.SourceTransactionId == "BANK-D");
        Assert.Equal(ShadowComparisonStatus.Differs, differs.Status);
        Assert.Equal(-5_000m, differs.Difference);
        var missing = rows.Single(r => r.SourceTransactionId == "BANK-X");
        Assert.Equal(ShadowComparisonStatus.NotInCoreBanking, missing.Status);
        Assert.Equal(-30_000m, missing.Difference);
        Assert.Equal(callsBefore, h.Posting.PostingCalls().Count);
    }

    [Fact]
    public async Task PHASES_the_shadow_comparison_run_by_both_hosts_at_once_never_overwrites_the_other_hosts_answer()
    {
        // The API and the intranet both run the hourly comparison, as every loan repayment worker runs in both hosts. A pass that read
        // the records before the other host saved its answers loses: each record's revision is a concurrency token.
        var h = await CertificationHarness.StartAsync();
        await h.CashPostingOnAsync(new ActivationSettings(ActivationPhase.Shadow), "RHSHF");
        h.Posting.Switches.On.Remove(FinancialSwitchNames.CashRepaymentPostingEnabled);
        var approval = await h.Posting.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 100_000m, "BANK-2H");
        await h.Posting.SubmitAsync(h.Posting.Draft(FinancialTransactionType.CashRepayment, 100_000m, approval, "BANK-2H"));
        Assert.True(h.Posting.Sim.Repay(h.Posting.Loan.Id, h.Posting.Sim.Today, 100_000m, "TELLER-2H").IsSuccess);

        await using var intranet = h.Ctx();
        var stale = Assert.Single(await h.Repo(intranet).GetPendingShadowAsync(10));

        await using (var api = h.Ctx())
            Assert.Equal(1, (await new ShadowComparisonService(h.Repo(api), h.Posting.Sim.CreateFineractDirectService(), clock: h.Clock).RunAsync()).Matched);

        stale.Compared(ShadowComparisonStatus.NotInCoreBanking, null, null, "A late pass from a stale read.", h.Clock.Now);
        Assert.False(await h.Repo(intranet).TrySaveAsync());

        await using var read = h.Ctx();
        var row = Assert.Single(await read.ShadowPostingRecords.AsNoTracking().ToListAsync());
        Assert.Equal(ShadowComparisonStatus.Matched, row.Status);
    }
}
