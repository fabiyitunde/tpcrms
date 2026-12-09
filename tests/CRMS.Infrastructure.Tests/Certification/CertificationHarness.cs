using CRMS.Application.Approvals;
using CRMS.Application.Certification;
using CRMS.Application.Common;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Services;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Certification;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Services;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Certification;

/// <summary>
/// Release certification end to end (CRMS-LR-020) over one in-memory database: the posting harness's loan in the core
/// banking simulator and its LR-012 approval engine, the switch registry's real handlers in an environment named
/// <see cref="Environment"/>, release gates signed through the engine, and the activation scope the orchestrator reads.
/// Every step runs on a fresh context, as each page action and worker pass does. The clock is fixed.
/// </summary>
internal sealed class CertificationHarness
{
    public const string Environment = "UAT";
    public static readonly Guid Maker = ApprovalHarness.RiskManager;
    public static readonly Guid SecondAdmin = ApprovalHarness.Admin;

    public PostingHarness Posting { get; }
    public ApprovalHarness Approvals => Posting.Approvals;
    public TestClock Clock => Approvals.Clock;
    public ReleaseControlSettings Settings { get; } = new();
    public ServicingEnvironment Env { get; } = new(Environment);

    private CertificationHarness(PostingHarness posting) => Posting = posting;

    public static async Task<CertificationHarness> StartAsync(bool production = false)
    {
        var h = new CertificationHarness(await PostingHarness.StartAsync());
        h.Settings.Production = production;
        h.Posting.Activation = db => h.Scope(db);
        return h;
    }

    public CRMSDbContext Ctx() => Approvals.Ctx();

    public static string Name(Guid id) => ApprovalHarness.Name(id);

    public ReleaseCertificationRepository Repo(CRMSDbContext db) => new(db);

    public ActivationScope Scope(CRMSDbContext db) =>
        new(new FinancialSwitchRepository(db), Env, new FinancialPostingRepository(db), Repo(db), new PortfolioRepository(db),
            NullLogger<ActivationScope>.Instance, Clock);

    public AuditService Audit(CRMSDbContext db) => new(new AuditLogRepository(db), new DataAccessLogRepository(db), db);

    public ReleaseActivationGuard Guard(CRMSDbContext db) => new(Repo(db), Settings);

    public ReleaseGateService Gates(CRMSDbContext db) =>
        new(Repo(db), Approvals.Repo(db), Approvals.Routing(db), Approvals.Gate(db), Approvals.Switches, Approvals.RoleRepo(),
            new SubmitApprovalRequestHandler(Approvals.Repo(db), Approvals.Routing(db), Approvals.Switches, Clock), Env, Audit(db), Clock);

    public ReleaseEvidenceService Evidence(CRMSDbContext db) => new(Repo(db), Approvals.Storage, Approvals.RoleRepo(), Audit(db), Clock);

    // ── The switch registry, through its real handlers ───────────────────────────────────────

    public async Task<ApplicationResult> RequestSwitchAsync(string name, bool on, string? programmes = null, ActivationSettings? activation = null,
        Guid? by = null, string? products = null)
    {
        await using var db = Ctx();
        return await new RequestFinancialSwitchChangeHandler(new FinancialSwitchRepository(db), Approvals.RoleRepo(), Env, Audit(db), Guard(db))
            .Handle(new RequestFinancialSwitchChangeCommand(name, on, programmes, products, on ? "BOA-REL-24" : null, "Release step",
                by ?? Maker, Name(by ?? Maker), Activation: activation));
    }

    public async Task<ApplicationResult> ApproveSwitchAsync(string name, Guid? by = null)
    {
        await using var db = Ctx();
        return await new ApproveFinancialSwitchChangeHandler(new FinancialSwitchRepository(db), Approvals.RoleRepo(), Audit(db), Guard(db))
            .Handle(new ApproveFinancialSwitchChangeCommand(name, by ?? SecondAdmin, Name(by ?? SecondAdmin)));
    }

    /// <summary>Asked for by the risk manager, approved by the administrator.</summary>
    public async Task SetSwitchAsync(string name, bool on, string? programmes = null, ActivationSettings? activation = null)
    {
        var r = await RequestSwitchAsync(name, on, programmes, activation);
        Assert.True(r.IsSuccess, r.Error);
        var a = await ApproveSwitchAsync(name);
        Assert.True(a.IsSuccess, a.Error);
    }

    public async Task<FinancialSwitch> ReadSwitchAsync(string name)
    {
        await using var db = Ctx();
        return (await db.FinancialSwitches.AsNoTracking().Include(s => s.Changes).FirstAsync(s => s.Name == name));
    }

    /// <summary>The posting switches the cash repayment needs, on in the registry (and in the harness's switch reader).</summary>
    public async Task CashPostingOnAsync(ActivationSettings? cashActivation = null, string? cashProgrammes = null)
    {
        await SetSwitchAsync(FinancialSwitchNames.PostingOrchestratorEnabled, true);
        await SetSwitchAsync(FinancialSwitchNames.LoanRepaymentEngineEnabled, true);
        await SetSwitchAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, true, cashProgrammes, cashActivation);
    }

    // ── Gates ─────────────────────────────────────────────────────────────────────────────────

    public async Task<ReleaseGate> GateAsync(ReleaseGateCode code, string programme = SwitchProgrammes.Rhshf)
    {
        await using var db = Ctx();
        var g = await Repo(db).FindGateAsync(code, ReleaseGateCatalogue.NormaliseProgramme(programme), Environment);
        Assert.NotNull(g);
        return g!;
    }

    public async Task OpenAsync(string programme = SwitchProgrammes.Rhshf)
    {
        await using var db = Ctx();
        var r = await Gates(db).OpenGatesAsync(programme, Maker, Name(Maker));
        Assert.True(r.IsSuccess, r.Error);
    }

    public async Task AssessAllMetAsync(ReleaseGateCode code, string programme = SwitchProgrammes.Rhshf)
    {
        var g = await GateAsync(code, programme);
        foreach (var c in g.Criteria)
        {
            await using var db = Ctx();
            var r = await Gates(db).AssessAsync(g.Id, c.Key, ReleaseCriterionStatus.Met, "EV-20261207-TEST", null, Maker, Name(Maker));
            Assert.True(r.IsSuccess, r.Error);
        }
        if (code == ReleaseGateCode.G8)
            foreach (var role in ReleaseGateCatalogue.G8Signatories)
            {
                await using var db = Ctx();
                var r = await Gates(db).RecordSignatoryAsync(g.Id, role, $"{role} signatory", $"BOA/REL/{role}", new DateOnly(2026, 12, 7), Maker, Name(Maker));
                Assert.True(r.IsSuccess, r.Error);
            }
    }

    public async Task<ApplicationResult<string>> PutForwardAsync(Guid gateId, Guid? by = null)
    {
        await using var db = Ctx();
        return await Gates(db).PutForwardAsync(gateId, by ?? Maker, Name(by ?? Maker));
    }

    public async Task<ApplicationResult<ReleaseGateDto>> RecordSignOffAsync(Guid gateId, Guid? by = null)
    {
        await using var db = Ctx();
        return await Gates(db).RecordSignOffAsync(gateId, by ?? Maker, Name(by ?? Maker));
    }

    /// <summary>Assessed, put forward, approved by every stage the matrix asks for (each its own person) and recorded.</summary>
    public async Task<ReleaseGate> SignAsync(ReleaseGateCode code, string programme = SwitchProgrammes.Rhshf)
    {
        await AssessAllMetAsync(code, programme);
        var g = await GateAsync(code, programme);
        var put = await PutForwardAsync(g.Id);
        Assert.True(put.IsSuccess, put.Error);
        g = await GateAsync(code, programme);
        await Approvals.ApproveAllAsync(g.ApprovalRequestId!.Value);
        var signed = await RecordSignOffAsync(g.Id);
        Assert.True(signed.IsSuccess, signed.Error);
        return await GateAsync(code, programme);
    }

    /// <summary>Every gate signed for the programme, G8 last.</summary>
    public async Task SignAllAsync(string programme = SwitchProgrammes.Rhshf)
    {
        await OpenAsync(programme);
        foreach (var code in Enum.GetValues<ReleaseGateCode>())
            await SignAsync(code, programme);
    }
}
