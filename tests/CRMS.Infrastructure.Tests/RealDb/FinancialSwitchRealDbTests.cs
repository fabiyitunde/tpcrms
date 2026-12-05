using CRMS.Application.Common;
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

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// Concurrent decisions on financial controls against real MySQL (CRMS-LR-020 G3 "concurrent MC
/// decisions", UAT-022 duplicate activation; CRMS-LR-018 INT-028). Two checkers approving the same
/// switch request at the same moment must apply it once, with one history row; two makers drafting
/// the same policy version must not both get the number. Skipped when Docker is not running.
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class FinancialSwitchRealDbTests
{
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid CheckerA = Guid.NewGuid();
    private static readonly Guid CheckerB = Guid.NewGuid();

    private readonly MySqlRealDbFixture _db;

    public FinancialSwitchRealDbTests(MySqlRealDbFixture db) => _db = db;

    private static IRoleRepository Roles()
    {
        var roles = new Mock<IRoleRepository>();
        roles.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => id == Maker
                ? [ApplicationRole.Create(Domain.Constants.Roles.SystemAdmin, null, RoleType.System)]
                : (IReadOnlyList<ApplicationRole>)[ApplicationRole.Create(Domain.Constants.Roles.RiskManager, null, RoleType.System)]);
        return roles.Object;
    }

    private static AuditService Audit(CRMSDbContext db) => new(new AuditLogRepository(db), new DataAccessLogRepository(db), db);

    private async Task SeedAndRequestAsync(string name)
    {
        await using var db = _db.CreateContext();
        await ServicingControlsSeeder.SeedAsync(db, NullLogger.Instance);
        var result = await new RequestFinancialSwitchChangeHandler(new FinancialSwitchRepository(db), Roles(), new ServicingEnvironment("UAT"), Audit(db))
            .Handle(new RequestFinancialSwitchChangeCommand(name, true, "RHSHF", null, "BOA-REL-9", "Pilot", Maker, "Maker"));
        Assert.True(result.IsSuccess, result.Error);
    }

    [SkippableFact]
    public async Task Two_checkers_approving_the_same_request_at_once_apply_it_exactly_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var name = FinancialSwitchNames.MixedRepaymentEnabled;
        await SeedAndRequestAsync(name);

        // Both read the request before either saves, so both decide on the same revision.
        await using var dbA = _db.CreateContext();
        await using var dbB = _db.CreateContext();
        var repoA = new FinancialSwitchRepository(dbA);
        var repoB = new FinancialSwitchRepository(dbB);
        var a = await repoA.GetByNameAsync(name);
        var b = await repoB.GetByNameAsync(name);
        var revision = a!.Revision;
        Assert.True(a.Approve(CheckerA, "Checker A", [Domain.Constants.Roles.RiskManager]).IsSuccess);
        Assert.True(b!.Approve(CheckerB, "Checker B", [Domain.Constants.Roles.SystemAdmin]).IsSuccess);

        var saved = await Task.WhenAll(repoA.TrySaveAsync(), repoB.TrySaveAsync());

        Assert.Equal(1, saved.Count(s => s));
        await using var check = _db.CreateContext();
        var stored = await check.FinancialSwitches.AsNoTracking().SingleAsync(s => s.Name == name);
        Assert.True(stored.IsOn);
        Assert.Equal(revision + 1, stored.Revision);
        Assert.Equal(saved[0] ? CheckerA : CheckerB, stored.ActivatedByUserId);
        Assert.Equal(1, await check.FinancialSwitchChanges.CountAsync(c => c.SwitchName == name && c.Action == FinancialSwitchChangeAction.Approved));
    }

    [SkippableFact]
    public async Task Racing_approve_handlers_leave_one_success_and_one_refusal()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var name = FinancialSwitchNames.HistoricalFacilityOnboardingEnabled;
        await SeedAndRequestAsync(name);

        async Task<ApplicationResult> ApproveAs(Guid user)
        {
            await using var db = _db.CreateContext();
            return await new ApproveFinancialSwitchChangeHandler(new FinancialSwitchRepository(db), Roles(), Audit(db))
                .Handle(new ApproveFinancialSwitchChangeCommand(name, user, user == CheckerA ? "Checker A" : "Checker B"));
        }

        var results = await Task.WhenAll(ApproveAs(CheckerA), ApproveAs(CheckerB));

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.FinancialSwitchChanges.CountAsync(c => c.SwitchName == name && c.Action == FinancialSwitchChangeAction.Approved));
        var service = new FinancialSwitchService(new FinancialSwitchRepository(check), new ServicingEnvironment("UAT"), NullLogger<FinancialSwitchService>.Instance);
        Assert.True(await service.IsOnAsync(name, "RHSHF"));
        Assert.False(await service.IsOnAsync(name, "CPF"));
    }

    [SkippableFact]
    public async Task Two_makers_cannot_both_take_the_next_policy_version()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        await using (var seed = _db.CreateContext())
            await ServicingControlsSeeder.SeedAsync(seed, NullLogger.Instance);

        await using var dbA = _db.CreateContext();
        await using var dbB = _db.CreateContext();
        var repoA = new ServicingPolicyRepository(dbA);
        var repoB = new ServicingPolicyRepository(dbB);
        var key = ServicingPolicyKeys.ParThresholds;
        var next = await repoA.GetMaxVersionAsync(key) + 1;
        Assert.Equal(next, await repoB.GetMaxVersionAsync(key) + 1);

        await repoA.AddAsync(ServicingPolicyVersion.Draft(key, "[1,30]", next, DateTime.UtcNow, "A", Maker, "A", [Domain.Constants.Roles.SystemAdmin]).Value);
        await repoB.AddAsync(ServicingPolicyVersion.Draft(key, "[1,90]", next, DateTime.UtcNow, "B", CheckerA, "B", [Domain.Constants.Roles.RiskManager]).Value);
        var saved = await Task.WhenAll(repoA.TrySaveAsync(), repoB.TrySaveAsync());

        Assert.Equal(1, saved.Count(s => s));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.ServicingPolicyVersions.CountAsync(v => v.Key == key && v.Version == next));
    }
}
