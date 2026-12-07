using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// The financial switch registry and servicing policy end to end through the handlers and
/// repositories (in-memory database): seeding, two-person changes with roles read from the database,
/// environment and pilot scoping, and policy versions taking over from the defaults
/// (CRMS-LR-020 UAT-033/034/035, G1 "financial switches off by default"; CRMS-LR-018 INT-018/025/026).
/// </summary>
public class ServicingControlsTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid RiskManager = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    private sealed class Harness
    {
        public CRMSDbContext Db { get; }
        public FinancialSwitchRepository Switches { get; }
        public ServicingPolicyRepository Policies { get; }
        public IRoleRepository Roles { get; }
        public AuditService Audit { get; }
        public IServicingEnvironment Env { get; }

        public Harness(string environment = "UAT", string? databaseName = null)
        {
            Db = new CRMSDbContext(new DbContextOptionsBuilder<CRMSDbContext>()
                .UseInMemoryDatabase(databaseName ?? "Servicing_" + Guid.NewGuid()).Options);
            Switches = new FinancialSwitchRepository(Db);
            Policies = new ServicingPolicyRepository(Db);
            var roles = new Mock<IRoleRepository>();
            roles.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid id, CancellationToken _) =>
                    id == Admin ? [Role(Domain.Constants.Roles.SystemAdmin)]
                    : id == RiskManager ? [Role(Domain.Constants.Roles.RiskManager)]
                    : (IReadOnlyList<ApplicationRole>)[Role(Domain.Constants.Roles.CreditOfficer)]);
            Roles = roles.Object;
            Audit = new AuditService(new AuditLogRepository(Db), new DataAccessLogRepository(Db), Db);
            Env = new ServicingEnvironment(environment);
        }

        private static ApplicationRole Role(string name) => ApplicationRole.Create(name, name, RoleType.System);

        public Task SeedAsync() => ServicingControlsSeeder.SeedAsync(Db, NullLogger.Instance);

        public IFinancialSwitches SwitchService() => new FinancialSwitchService(Switches, Env, NullLogger<FinancialSwitchService>.Instance);
        public IServicingPolicy PolicyService() => new ServicingPolicyService(Policies, NullLogger<ServicingPolicyService>.Instance);

        public Task<Application.Common.ApplicationResult> RequestAsync(string name, bool on, Guid user, string? programmes = null) =>
            new RequestFinancialSwitchChangeHandler(Switches, Roles, Env, Audit)
                .Handle(new RequestFinancialSwitchChangeCommand(name, on, programmes, null, on ? "BOA-REL-7" : null, "Pilot", user, "User"));

        public Task<Application.Common.ApplicationResult> ApproveAsync(string name, Guid user) =>
            new ApproveFinancialSwitchChangeHandler(Switches, Roles, Audit)
                .Handle(new ApproveFinancialSwitchChangeCommand(name, user, "Approver"));
    }

    [Fact]
    public async Task Seeder_registers_every_switch_off_and_every_policy_default_once()
    {
        var h = new Harness();
        await h.SeedAsync();
        await h.SeedAsync();

        var switches = await h.Db.FinancialSwitches.ToListAsync();
        Assert.Equal(FinancialSwitchNames.All.Select(d => d.Name).OrderBy(n => n), switches.Select(s => s.Name).OrderBy(n => n));
        Assert.All(switches, s => Assert.False(s.IsOn));
        Assert.Equal(FinancialSwitchNames.All.Count, await h.Db.FinancialSwitchChanges.CountAsync());

        var versions = await h.Db.ServicingPolicyVersions.ToListAsync();
        Assert.Equal(ServicingPolicyKeys.All.Count, versions.Count);
        Assert.All(versions, v => Assert.Equal(ServicingPolicyStatus.Active, v.Status));
    }

    [Fact]
    public async Task Seeder_adds_missing_rows_without_touching_a_switch_already_on()
    {
        var name = "Servicing_" + Guid.NewGuid();
        var h = new Harness(databaseName: name);
        await h.SeedAsync();
        Assert.True((await h.RequestAsync(FinancialSwitchNames.LoanRepaymentEngineEnabled, true, Admin)).IsSuccess);
        Assert.True((await h.ApproveAsync(FinancialSwitchNames.LoanRepaymentEngineEnabled, RiskManager)).IsSuccess);
        // A switch added in a later release: drop one row and re-run.
        h.Db.FinancialSwitchChanges.RemoveRange(h.Db.FinancialSwitchChanges.Where(c => c.SwitchName == FinancialSwitchNames.MixedRepaymentEnabled));
        h.Db.FinancialSwitches.Remove(h.Db.FinancialSwitches.Single(s => s.Name == FinancialSwitchNames.MixedRepaymentEnabled));
        await h.Db.SaveChangesAsync();

        var fresh = new Harness(databaseName: name);
        await fresh.SeedAsync();

        Assert.True(await fresh.SwitchService().IsOnAsync(FinancialSwitchNames.LoanRepaymentEngineEnabled));
        Assert.Equal(FinancialSwitchNames.All.Count, await fresh.Db.FinancialSwitches.CountAsync());
    }

    /// <summary>Refuses any save that adds the named switch, as the unique name does when another server
    /// registered it between this one's read and its save.</summary>
    private sealed class TakenNameInterceptor(string name) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<FinancialSwitch>().Any(e => e.State == EntityState.Added && e.Entity.Name == name))
                throw new DbUpdateException($"Duplicate entry '{name}' for key 'IX_FinancialSwitches_Name'");
            return base.SavingChangesAsync(eventData, result, ct);
        }
    }

    [Fact]
    public async Task Seeder_carries_on_when_another_server_registered_a_switch_a_moment_before()
    {
        var taken = FinancialSwitchNames.FacilityExposureCheckAtBooking;
        await using var db = new CRMSDbContext(new DbContextOptionsBuilder<CRMSDbContext>()
            .UseInMemoryDatabase("Servicing_" + Guid.NewGuid()).AddInterceptors(new TakenNameInterceptor(taken)).Options);

        await ServicingControlsSeeder.SeedAsync(db, NullLogger.Instance);

        var names = await db.FinancialSwitches.Select(s => s.Name).ToListAsync();
        Assert.Equal(FinancialSwitchNames.All.Count - 1, names.Count);
        Assert.DoesNotContain(taken, names);
        Assert.Equal(ServicingPolicyKeys.All.Count, await db.ServicingPolicyVersions.CountAsync());
        Assert.DoesNotContain(db.ChangeTracker.Entries(), e => e.State == EntityState.Added);
    }

    [Fact]
    public async Task A_switch_read_for_the_whole_environment_cannot_be_limited_to_a_programme()
    {
        var h = new Harness();
        await h.SeedAsync();

        foreach (var name in FinancialSwitchNames.EnvironmentWideNames)
        {
            var scoped = await h.RequestAsync(name, true, Admin, programmes: "RHSHF");
            Assert.False(scoped.IsSuccess);
            Assert.Contains("whole environment", scoped.Error);
        }
        Assert.Contains(FinancialSwitchNames.FacilityExposureCheckAtBooking, FinancialSwitchNames.EnvironmentWideNames);
        Assert.True(FinancialSwitchNames.Find(FinancialSwitchNames.RhshfCoreBankingDisbursementDate)!.EnvironmentWide);
        Assert.False(FinancialSwitchNames.Find(FinancialSwitchNames.ServicingPortalEventsEnabled)!.EnvironmentWide);

        // With no scope it goes through as before, and reads on for every programme.
        var name0 = FinancialSwitchNames.FacilityExposureCheckAtBooking;
        Assert.True((await h.RequestAsync(name0, true, Admin)).IsSuccess);
        Assert.True((await h.ApproveAsync(name0, RiskManager)).IsSuccess);
        Assert.True(await h.SwitchService().IsOnAsync(name0));
        var dto = (await new GetFinancialSwitchesHandler(h.Switches, h.Env).Handle(new GetFinancialSwitchesQuery())).Data!
            .Switches.Single(s => s.Name == name0);
        Assert.True(dto.EnvironmentWide);
        Assert.Equal(FinancialSwitchNames.Groups.BookingCorrections, dto.Group);
    }

    [Fact]
    public async Task Every_switch_reads_off_after_seeding_and_unknown_names_read_off()
    {
        var h = new Harness();
        await h.SeedAsync();
        var service = h.SwitchService();
        foreach (var def in FinancialSwitchNames.All)
            Assert.False(await service.IsOnAsync(def.Name, "RHSHF", "7"));
        Assert.False(await service.IsOnAsync("NoSuchSwitch"));
    }

    [Fact]
    public async Task Two_people_turn_a_switch_on_and_it_takes_effect_at_once()
    {
        var h = new Harness();
        await h.SeedAsync();
        var name = FinancialSwitchNames.CashRepaymentPostingEnabled;

        Assert.True((await h.RequestAsync(name, true, Admin)).IsSuccess);
        Assert.False(await h.SwitchService().IsOnAsync(name));

        var self = await h.ApproveAsync(name, Admin);
        Assert.False(self.IsSuccess);
        Assert.False(await h.SwitchService().IsOnAsync(name));

        Assert.True((await h.ApproveAsync(name, RiskManager)).IsSuccess);
        Assert.True(await h.SwitchService().IsOnAsync(name));

        var history = await h.Db.FinancialSwitchChanges.Where(c => c.SwitchName == name).OrderBy(c => c.Revision).ToListAsync();
        Assert.Equal([FinancialSwitchChangeAction.Registered, FinancialSwitchChangeAction.Requested, FinancialSwitchChangeAction.Approved],
            history.Select(c => c.Action));
        Assert.True(await h.Db.AuditLogs.AnyAsync(a => a.EntityReference == name));
    }

    [Fact]
    public async Task Roles_come_from_the_database_so_an_officer_can_neither_request_nor_approve()
    {
        var h = new Harness();
        await h.SeedAsync();
        var name = FinancialSwitchNames.GrainRepaymentPostingEnabled;

        Assert.False((await h.RequestAsync(name, true, Officer)).IsSuccess);
        Assert.True((await h.RequestAsync(name, true, Admin)).IsSuccess);
        Assert.False((await h.ApproveAsync(name, Officer)).IsSuccess);
        Assert.False(await h.SwitchService().IsOnAsync(name));
    }

    [Fact]
    public async Task Switch_approved_in_one_environment_reads_off_in_another_sharing_the_database()
    {
        var name = "Servicing_" + Guid.NewGuid();
        var uat = new Harness("UAT", name);
        await uat.SeedAsync();
        await uat.RequestAsync(FinancialSwitchNames.FinancialReversalEnabled, true, Admin);
        await uat.ApproveAsync(FinancialSwitchNames.FinancialReversalEnabled, RiskManager);

        var copied = new Harness("Production", name);
        Assert.True(await uat.SwitchService().IsOnAsync(FinancialSwitchNames.FinancialReversalEnabled));
        Assert.False(await copied.SwitchService().IsOnAsync(FinancialSwitchNames.FinancialReversalEnabled));
    }

    [Fact]
    public async Task Pilot_scoped_to_RHSHF_is_off_for_other_programmes()
    {
        var h = new Harness();
        await h.SeedAsync();
        var name = FinancialSwitchNames.LoanRepaymentEngineEnabled;
        await h.RequestAsync(name, true, Admin, programmes: "RHSHF");
        await h.ApproveAsync(name, RiskManager);

        var service = h.SwitchService();
        Assert.True(await service.IsOnAsync(name, "RHSHF"));
        Assert.False(await service.IsOnAsync(name, "CPF"));
        Assert.False(await service.IsOnAsync(name));
    }

    [Fact]
    public async Task Deactivation_blocks_again_once_approved()
    {
        var h = new Harness();
        await h.SeedAsync();
        var name = FinancialSwitchNames.CashRepaymentPostingEnabled;
        await h.RequestAsync(name, true, Admin);
        await h.ApproveAsync(name, RiskManager);

        Assert.True((await h.RequestAsync(name, false, RiskManager)).IsSuccess);
        Assert.True(await h.SwitchService().IsOnAsync(name));
        Assert.True((await h.ApproveAsync(name, Admin)).IsSuccess);
        Assert.False(await h.SwitchService().IsOnAsync(name));
    }

    [Fact]
    public async Task Policy_reads_the_seeded_defaults()
    {
        var h = new Harness();
        await h.SeedAsync();
        var policy = h.PolicyService();

        Assert.Equal("FullOutstanding", await policy.GetAsync<string>(ServicingPolicyKeys.CapBasis));
        Assert.False(await policy.GetAsync<bool>(ServicingPolicyKeys.BackdatingAllowed));
        Assert.True(await policy.GetAsync<bool>(ServicingPolicyKeys.RhshfDebitWindow));
        Assert.Equal(24, await policy.GetAsync<int>(ServicingPolicyKeys.BalanceFreshnessHours));
        Assert.Equal(new[] { "0", "1-30", "31-60", "61-90", "91-180", "181+" }, await policy.GetAsync<string[]>(ServicingPolicyKeys.ArrearsBuckets));
        Assert.Equal(new[] { 1, 30, 60, 90 }, await policy.GetAsync<int[]>(ServicingPolicyKeys.ParThresholds));
        Assert.Null(await policy.GetAsync<DateOnly?>(ServicingPolicyKeys.HistoricalCutoverDate));
        Assert.Equal((("Esp"), 1), await policy.GetWithVersionAsync<string>(ServicingPolicyKeys.NapeifpBorrower));
    }

    [Fact]
    public async Task Policy_without_any_row_falls_back_to_the_coded_default_as_version_zero()
    {
        var h = new Harness();
        Assert.Equal(("TwoPerson", 0), await h.PolicyService().GetWithVersionAsync<string>(ServicingPolicyKeys.UnknownOutcomeResolution));
    }

    [Fact]
    public async Task Approved_policy_change_supersedes_the_old_version()
    {
        var h = new Harness();
        await h.SeedAsync();
        var propose = new ProposeServicingPolicyChangeHandler(h.Policies, h.Roles, h.Audit);
        var approve = new ApproveServicingPolicyVersionHandler(h.Policies, h.Roles, h.Audit);

        var proposed = await propose.Handle(new ProposeServicingPolicyChangeCommand(
            ServicingPolicyKeys.BalanceFreshnessHours, "12", null, "Fresher balances", Admin, "Admin"));
        Assert.True(proposed.IsSuccess);
        Assert.Equal(24, await h.PolicyService().GetAsync<int>(ServicingPolicyKeys.BalanceFreshnessHours));

        Assert.False((await approve.Handle(new ApproveServicingPolicyVersionCommand(proposed.Data, Admin, "Admin"))).IsSuccess);
        Assert.True((await approve.Handle(new ApproveServicingPolicyVersionCommand(proposed.Data, RiskManager, "Risk"))).IsSuccess);

        Assert.Equal((12, 2), await h.PolicyService().GetWithVersionAsync<int>(ServicingPolicyKeys.BalanceFreshnessHours));
        var versions = await h.Policies.GetVersionsAsync(ServicingPolicyKeys.BalanceFreshnessHours);
        Assert.Equal([ServicingPolicyStatus.Active, ServicingPolicyStatus.Superseded], versions.Select(v => v.Status));
    }

    [Theory]
    [InlineData(ServicingPolicyKeys.CapBasis, "\"Whatever\"")]
    [InlineData(ServicingPolicyKeys.BalanceFreshnessHours, "\"twelve\"")]
    [InlineData(ServicingPolicyKeys.BalanceFreshnessHours, "-1")]
    [InlineData(ServicingPolicyKeys.ParThresholds, "[]")]
    [InlineData(ServicingPolicyKeys.BackdatingAllowed, "null")]
    [InlineData(ServicingPolicyKeys.ArrearsBuckets, "not json")]
    public async Task Policy_values_are_checked_against_the_setting(string key, string json)
    {
        var h = new Harness();
        await h.SeedAsync();
        var result = await new ProposeServicingPolicyChangeHandler(h.Policies, h.Roles, h.Audit)
            .Handle(new ProposeServicingPolicyChangeCommand(key, json, null, "Why", Admin, "Admin"));
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Cut_over_date_may_be_set_and_reads_back_as_a_date()
    {
        var h = new Harness();
        await h.SeedAsync();
        var proposed = await new ProposeServicingPolicyChangeHandler(h.Policies, h.Roles, h.Audit)
            .Handle(new ProposeServicingPolicyChangeCommand(ServicingPolicyKeys.HistoricalCutoverDate, "\"2026-10-01\"", null, "Decided", RiskManager, "Risk"));
        Assert.True(proposed.IsSuccess);
        await new ApproveServicingPolicyVersionHandler(h.Policies, h.Roles, h.Audit)
            .Handle(new ApproveServicingPolicyVersionCommand(proposed.Data, Admin, "Admin"));
        Assert.Equal(new DateOnly(2026, 10, 1), await h.PolicyService().GetAsync<DateOnly?>(ServicingPolicyKeys.HistoricalCutoverDate));
    }

    [Fact]
    public async Task Two_approvals_of_one_request_through_separate_contexts_apply_once()
    {
        var name = "Servicing_" + Guid.NewGuid();
        var setup = new Harness(databaseName: name);
        await setup.SeedAsync();
        await setup.RequestAsync(FinancialSwitchNames.MixedRepaymentEnabled, true, Admin);

        var first = new Harness(databaseName: name);
        var second = new Harness(databaseName: name);
        var a = await first.Switches.GetByNameAsync(FinancialSwitchNames.MixedRepaymentEnabled);
        var b = await second.Switches.GetByNameAsync(FinancialSwitchNames.MixedRepaymentEnabled);
        Assert.True(a!.Approve(RiskManager, "Risk", [Roles.RiskManager]).IsSuccess);
        Assert.True(b!.Approve(Guid.NewGuid(), "Other admin", [Roles.SystemAdmin]).IsSuccess);

        Assert.True(await first.Switches.TrySaveAsync());
        Assert.False(await second.Switches.TrySaveAsync());

        // The in-memory provider has no transactions, so the losing save's history row is not rolled
        // back here; that half (exactly one Approved row) is proven on MySQL in FinancialSwitchRealDbTests.
        var check = new Harness(databaseName: name);
        var stored = await check.Db.FinancialSwitches.AsNoTracking().SingleAsync(s => s.Name == FinancialSwitchNames.MixedRepaymentEnabled);
        Assert.True(stored.IsOn);
        Assert.Equal(RiskManager, stored.ActivatedByUserId);
    }
}
