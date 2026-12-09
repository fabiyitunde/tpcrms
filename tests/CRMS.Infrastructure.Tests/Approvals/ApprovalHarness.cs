using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using R = CRMS.Domain.Constants.Roles;

namespace CRMS.Infrastructure.Tests.Approvals;

/// <summary>A clock the tests move.</summary>
internal sealed class TestClock(DateTime utc) : TimeProvider
{
    public DateTime Now { get; set; } = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
    public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
}

/// <summary>Files kept in memory; <see cref="Tamper"/> changes one behind the engine's back.</summary>
internal sealed class MemoryFileStorage : IFileStorageService
{
    public Dictionary<string, byte[]> Files { get; } = [];

    public Task<string> UploadAsync(string containerName, string fileName, byte[] content, string contentType, CancellationToken ct = default)
    {
        var path = $"{containerName}/{fileName}";
        Files[path] = content.ToArray();
        return Task.FromResult(path);
    }

    public async Task<string> UploadAsync(string containerName, string fileName, Stream content, string contentType, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, ct);
        return await UploadAsync(containerName, fileName, ms.ToArray(), contentType, ct);
    }

    public Task<byte[]> DownloadAsync(string storagePath, CancellationToken ct = default) => Task.FromResult(Files[storagePath].ToArray());
    public Task<Stream> GetStreamAsync(string storagePath, CancellationToken ct = default) => Task.FromResult<Stream>(new MemoryStream(Files[storagePath]));
    public Task<bool> DeleteAsync(string storagePath, CancellationToken ct = default) => Task.FromResult(Files.Remove(storagePath));
    public Task<bool> ExistsAsync(string storagePath, CancellationToken ct = default) => Task.FromResult(Files.ContainsKey(storagePath));
    public Task<string?> GetPresignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken ct = default) => Task.FromResult<string?>(null);
    public Task<IEnumerable<string>> ListFilesAsync(string containerName, string? prefix = null, CancellationToken ct = default) =>
        Task.FromResult(Files.Keys.Where(k => k.StartsWith(containerName)));

    public void Tamper(string path) => Files[path] = [.. Files[path], 0x00];
}

/// <summary>
/// Switches for these tests: on for the programmes named (or every programme), and for the products named in
/// <see cref="Products"/> (or every product), off otherwise. Scopes are matched by the production rule
/// (<see cref="FinancialSwitch.ScopesAllow"/>), so programmes compare by their canonical switch code.
/// </summary>
internal sealed class ProgrammeSwitches : IFinancialSwitches
{
    public Dictionary<string, string[]?> On { get; } = [];
    public Dictionary<string, string[]> Products { get; } = [];

    public Task<bool> IsOnAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default) =>
        Task.FromResult(On.TryGetValue(name, out var scope)
            && FinancialSwitch.ScopesAllow(
                scope is null ? null : FinancialSwitch.NormaliseProgrammeScope(string.Join(",", scope)),
                Products.TryGetValue(name, out var products) ? FinancialSwitch.NormaliseScope(string.Join(",", products)) : null,
                programme, product));

    /// <summary>Switches in shadow (CRMS-LR-020 phase 1): they read off, but a flow that ends at the posting orchestrator still runs.</summary>
    public HashSet<string> Shadow { get; } = [];

    public async Task<bool> IsOnOrShadowAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default) =>
        Shadow.Contains(name) || await IsOnAsync(name, programme, product, ct);
}

/// <summary>
/// The approval engine end to end over the in-memory database: every call goes through its handler on
/// a fresh context of the same database, as each Blazor action and each API call does, so nothing is
/// carried in memory between steps.
/// </summary>
internal sealed class ApprovalHarness
{
    public static readonly Guid Requester = Guid.NewGuid();
    public static readonly Guid IcMaker = Guid.NewGuid();
    public static readonly Guid IcMaker2 = Guid.NewGuid();
    public static readonly Guid IcChecker = Guid.NewGuid();
    public static readonly Guid IcChecker2 = Guid.NewGuid();
    public static readonly Guid FcMaker = Guid.NewGuid();
    public static readonly Guid FcChecker = Guid.NewGuid();
    public static readonly Guid FcChecker2 = Guid.NewGuid();
    public static readonly Guid Admin = Guid.NewGuid();
    public static readonly Guid RiskManager = Guid.NewGuid();
    public static readonly Guid Outsider = Guid.NewGuid();
    public static readonly Guid Auditor = Guid.NewGuid();
    /// <summary>Holds IC maker and IC checker both: the separate-people rule is all that stops them.</summary>
    public static readonly Guid IcBoth = Guid.NewGuid();

    public const string RhshfProgramme = "RH-SHF-DRY-2026";

    private readonly Func<CRMSDbContext> _make;
    public TestClock Clock { get; } = new(new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc));
    public MemoryFileStorage Storage { get; } = new();
    public ProgrammeSwitches Switches { get; } = new();
    public Dictionary<Guid, string[]> Roles { get; } = new()
    {
        [Requester] = [R.DisbursementOfficer],
        [IcMaker] = [R.InternalControlMaker],
        [IcMaker2] = [R.InternalControlMaker],
        [IcChecker] = [R.InternalControlChecker],
        [IcChecker2] = [R.InternalControlChecker],
        [FcMaker] = [R.FinancialControlMaker],
        [FcChecker] = [R.FinancialControlChecker, R.GMFinance],
        [FcChecker2] = [R.FinancialControlChecker],
        [Admin] = [R.SystemAdmin],
        [RiskManager] = [R.RiskManager],
        [Outsider] = [R.LoanOfficer],
        [Auditor] = [R.Auditor],
        [IcBoth] = [R.InternalControlMaker, R.InternalControlChecker],
    };

    public Guid RhshfFacilityId { get; private set; }
    public string RhshfFacilityReference { get; } = $"RHS-{Guid.NewGuid().ToString("N")[..8]}-C1";
    public Guid RhshfFacility2Id { get; private set; }
    public string RhshfFacility2Reference { get; } = $"RHS-{Guid.NewGuid().ToString("N")[..8]}-C1";
    public Guid NampFacilityId { get; private set; }
    public string NampFacilityReference { get; } = $"NAMP-{Guid.NewGuid().ToString("N")[..8]}";

    public ApprovalHarness(string? databaseName = null)
    {
        var options = new DbContextOptionsBuilder<CRMSDbContext>()
            .UseInMemoryDatabase(databaseName ?? "Approvals_" + Guid.NewGuid()).Options;
        _make = () => new CRMSDbContext(options);
        Switches.On[FinancialSwitchNames.ApprovalEngineEnabled] = null;
    }

    /// <summary>The same engine over another database (the real-MySQL tests).</summary>
    public ApprovalHarness(Func<CRMSDbContext> make)
    {
        _make = make;
        Switches.On[FinancialSwitchNames.ApprovalEngineEnabled] = null;
    }

    public CRMSDbContext Ctx() => _make();

    public IRoleRepository RoleRepo()
    {
        var mock = new Mock<IRoleRepository>();
        mock.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => (IReadOnlyList<ApplicationRole>)(Roles.TryGetValue(id, out var names) ? names : [])
                .Select(n => ApplicationRole.Create(n, n, RoleType.System)).ToList());
        return mock.Object;
    }

    public static string Name(Guid id) =>
        id == Requester ? "Rita Requester" : id == IcMaker ? "Ike IC Maker" : id == IcMaker2 ? "Ina IC Maker" : id == IcChecker ? "Ifa IC Checker"
        : id == IcChecker2 ? "Ivo IC Checker" : id == FcMaker ? "Femi FC Maker" : id == FcChecker ? "Funmi FC Checker"
        : id == FcChecker2 ? "Fola FC Checker" : id == Admin ? "Ade Admin" : id == RiskManager ? "Remi Risk" : id == IcBoth ? "Ibe Both"
        : "Someone";

    public async Task SeedAsync()
    {
        await using var db = Ctx();
        await ServicingControlsSeeder.SeedAsync(db, NullLogger.Instance, clock: Clock);
        await ApprovalMatrixSeeder.SeedAsync(db, NullLogger.Instance, clock: Clock);
        RhshfFacilityId = await AddFacilityAsync(db, FacilityTrack.Rhshf, RhshfFacilityReference, RhshfProgramme, "FAC-1");
        RhshfFacility2Id = await AddFacilityAsync(db, FacilityTrack.Rhshf, RhshfFacility2Reference, RhshfProgramme, "FAC-2");
        NampFacilityId = await AddFacilityAsync(db, FacilityTrack.Namp, NampFacilityReference, "NAMP", null);
    }

    private static async Task<Guid> AddFacilityAsync(CRMSDbContext db, FacilityTrack track, string reference, string programme, string? partyId)
    {
        var f = CreditFacility.Create(new CreditFacilityOrigin(track, Guid.NewGuid(), 1, reference, reference, "Alliedsoft Limited", partyId,
            FacilityBorrowerType.Fac, programme, "2026-DRY", null, null, null, null, null, "NGN", 5_000_000m, 5_000_000m, "0123456789")).Value;
        db.CreditFacilities.Add(f);
        await db.SaveChangesAsync();
        return f.Id;
    }

    // ── Builders, one context each ───────────────────────────────────────────────────────────

    public ApprovalRepository Repo(CRMSDbContext db) => new(db);
    public IServicingPolicy Policy(CRMSDbContext db) => new ServicingPolicyService(new ServicingPolicyRepository(db), NullLogger<ServicingPolicyService>.Instance);
    public IApprovalRouting Routing(CRMSDbContext db) => new ApprovalRouting(Repo(db), Policy(db), Clock);
    public IApprovalAuthorityReader Authority(CRMSDbContext db) => new ApprovalAuthorityReader(RoleRepo(), Repo(db), Routing(db));
    public IApprovalGate Gate(CRMSDbContext db) => new ApprovalGate(Repo(db), Switches, new LoanServicingRepository(db), Clock);

    public async Task<ApplicationResult<CreateApprovalRequestResult>> RaiseAsync(ApprovalActionType action, decimal amount,
        Guid? facilityId = null, Guid? by = null, string? key = null, string? programme = null, string? original = null, string? subject = null)
    {
        await using var db = Ctx();
        var who = by ?? Requester;
        return await new CreateApprovalRequestHandler(Repo(db), new CreditFacilityRepository(db), Routing(db), Switches, Clock)
            .Handle(new CreateApprovalRequestCommand(action, facilityId ?? RhshfFacilityId, null, amount, $"{action} for the test", who, Name(who),
                programme, "CBS-TXN-1", original ?? (action is ApprovalActionType.Reversal or ApprovalActionType.Adjustment
                    or ApprovalActionType.SettlementCorrection ? "CBS-TXN-0" : null), subject, "corr-1", key));
    }

    public async Task<ApplicationResult<Guid>> AddEvidenceAsync(Guid id, string text = "bank confirmation", Guid? by = null, Guid? supersedes = null)
    {
        await using var db = Ctx();
        var who = by ?? Requester;
        return await new AddApprovalEvidenceHandler(Repo(db), Routing(db), Switches, Storage, NullLogger<AddApprovalEvidenceHandler>.Instance, Clock)
            .Handle(new AddApprovalEvidenceCommand(id, "Bank confirmation", "confirmation.pdf", "application/pdf",
                System.Text.Encoding.UTF8.GetBytes(text), supersedes, who, Name(who)));
    }

    public async Task<ApplicationResult> SubmitAsync(Guid id, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? Requester;
        return await new SubmitApprovalRequestHandler(Repo(db), Routing(db), Switches, Clock)
            .Handle(new SubmitApprovalRequestCommand(id, who, Name(who)));
    }

    /// <summary>Raised, with evidence, and submitted.</summary>
    public async Task<Guid> SubmittedAsync(ApprovalActionType action, decimal amount = 250_000m, Guid? facilityId = null)
    {
        var raised = await RaiseAsync(action, amount, facilityId);
        Assert.True(raised.IsSuccess, raised.Error);
        var id = raised.Data!.Id;
        Assert.True((await AddEvidenceAsync(id)).IsSuccess);
        var submitted = await SubmitAsync(id);
        Assert.True(submitted.IsSuccess, submitted.Error);
        return id;
    }

    public async Task<ApplicationResult> DecideAsync(Guid id, ApprovalStage stage, ApprovalDecisionOutcome outcome, Guid by,
        int? version = null, string? comment = null)
    {
        version ??= (await ReadAsync(id)).Version;
        await using var db = Ctx();
        return await new DecideApprovalHandler(Repo(db), Routing(db), Authority(db), Switches, Clock)
            .Handle(new DecideApprovalCommand(id, stage, outcome, version.Value,
                comment ?? (outcome is ApprovalDecisionOutcome.Recommend or ApprovalDecisionOutcome.Approve ? null : "Needs correcting"), by, Name(by)));
    }

    public async Task<ApplicationResult> AmendAsync(Guid id, decimal amount, string? facilityReference = null, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? Requester;
        return await new AmendApprovalRequestHandler(Repo(db), new CreditFacilityRepository(db), Routing(db), Switches, Clock)
            .Handle(new AmendApprovalRequestCommand(id, amount, facilityReference ?? RhshfFacilityReference, "Corrected", who, Name(who)));
    }

    public async Task<ApprovalRequest> ReadAsync(Guid id)
    {
        await using var db = Ctx();
        return (await Repo(db).ReadRequestAsync(id))!;
    }

    public async Task<ApprovalGateResult> VerifyAsync(Guid id, int version, decimal amount, Guid? facilityId = null, ApprovalActionType? action = null)
    {
        await using var db = Ctx();
        return await Gate(db).VerifyAsync(id, version, amount, facilityId ?? RhshfFacilityId, action);
    }

    /// <summary>Takes a request through every stage it needs, each by its own person.</summary>
    public async Task ApproveAllAsync(Guid id)
    {
        foreach (var stage in (await ReadAsync(id)).RequiredStages)
        {
            var (who, outcome) = stage switch
            {
                ApprovalStage.InternalControlMaker => (IcMaker, ApprovalDecisionOutcome.Recommend),
                ApprovalStage.InternalControlChecker => (IcChecker, ApprovalDecisionOutcome.Approve),
                ApprovalStage.FinancialControlMaker => (FcMaker, ApprovalDecisionOutcome.Recommend),
                _ => (FcChecker, ApprovalDecisionOutcome.Approve),
            };
            var r = await DecideAsync(id, stage, outcome, who);
            Assert.True(r.IsSuccess, r.Error);
        }
    }

    /// <summary>A servicing policy value, set the way the bank sets one: proposed by one person, approved by another.</summary>
    public async Task SetPolicyAsync(string key, string valueJson)
    {
        await using var db = Ctx();
        var repo = new ServicingPolicyRepository(db);
        var audit = new AuditService(new AuditLogRepository(db), new DataAccessLogRepository(db), db);
        var proposed = await new ProposeServicingPolicyChangeHandler(repo, RoleRepo(), audit)
            .Handle(new ProposeServicingPolicyChangeCommand(key, valueJson, DateTime.UtcNow.AddMinutes(-1), "BOA decision", Admin, "Ade Admin"));
        Assert.True(proposed.IsSuccess, proposed.Error);
        var approved = await new ApproveServicingPolicyVersionHandler(repo, RoleRepo(), audit)
            .Handle(new ApproveServicingPolicyVersionCommand(proposed.Data, RiskManager, "Remi Risk"));
        Assert.True(approved.IsSuccess, approved.Error);
    }

    public async Task<Guid> DelegateAsync(Guid delegator, Guid standIn, string role, DateTime startsAt, DateTime endsAt,
        string? programmes = null, bool approve = true)
    {
        await using var db = Ctx();
        var made = await new RequestApprovalDelegationHandler(Repo(db), RoleRepo(), UserRepo(), Clock)
            .Handle(new RequestApprovalDelegationCommand(delegator, standIn, role, programmes, startsAt, endsAt, "Annual leave", Admin, "Ade Admin"));
        Assert.True(made.IsSuccess, made.Error);
        if (approve)
        {
            var ok = await new DecideApprovalDelegationHandler(Repo(db), RoleRepo(), Clock)
                .Handle(new DecideApprovalDelegationCommand(made.Data, ApprovalDelegationAction.Approve, null, null, RiskManager, "Remi Risk"));
            Assert.True(ok.IsSuccess, ok.Error);
        }
        return made.Data;
    }

    public IUserRepository UserRepo()
    {
        var mock = new Mock<IUserRepository>();
        mock.Setup(u => u.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) =>
            {
                var user = ApplicationUser.Create(id.ToString("N")[..8] + "@crms.test", id.ToString("N")[..8], Name(id).Split(' ')[0],
                    Name(id).Split(' ').Last(), UserType.Staff, null).Value;
                typeof(Domain.Common.Entity).GetProperty(nameof(Domain.Common.Entity.Id))!.SetValue(user, id);
                return user;
            });
        return mock.Object;
    }
}
