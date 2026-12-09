using CRMS.Application.Approvals;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using R = CRMS.Domain.Constants.Roles;

namespace CRMS.Infrastructure.Tests.Posting;

/// <summary>
/// The posting orchestrator end to end (CRMS-LR-013): approvals through the real LR-012 engine, a loan booked in the
/// core banking simulator (which keeps core banking's real faults: unique externalId refused with a generic error,
/// Idempotency-Key ignored, timeouts after commit, OVERPAID, late or broken GL journals), and every step on a fresh
/// context of one in-memory database, as each worker pass and each request does. Nothing reaches the sandbox.
/// </summary>
internal sealed class PostingHarness
{
    public const string Programme = ApprovalHarness.RhshfProgramme;
    public static readonly DateOnly Disbursed = new(2026, 9, 1);
    public const decimal Principal = 5_000_000m;
    public static readonly Guid Poster = Guid.NewGuid();
    public static readonly Guid FcMaker = ApprovalHarness.FcMaker;
    public static readonly Guid FcChecker = ApprovalHarness.FcChecker;
    public static readonly Guid FcChecker2 = ApprovalHarness.FcChecker2;

    public ApprovalHarness Approvals { get; }
    public CoreBankingSimulator Sim { get; }
    public TestClock Clock => Approvals.Clock;
    public ProgrammeSwitches Switches => Approvals.Switches;
    public PostingSettings Settings { get; } = new();
    /// <summary>The activation phases' scope the orchestrator reads (CRMS-LR-020); none unless a test sets it.</summary>
    public Func<CRMSDbContext, IActivationScope?>? Activation { get; set; }
    public SimLoan Loan { get; private set; } = null!;
    public SimSavingsAccount Savings { get; private set; } = null!;
    public long ClientId { get; private set; }
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = $"RHS-{Guid.NewGuid().ToString("N")[..8]}-C1";
    public Guid OtherFacilityId { get; private set; }
    /// <summary>The loan's own programme: RH-SHF's unless the harness was started on another track (CRMS-LR-019 runs it on CPF).</summary>
    public string FacilityProgramme { get; private set; } = Programme;
    public string OtherFacilityReference { get; } = $"NAMP-{Guid.NewGuid().ToString("N")[..8]}";

    public PostingHarness(Func<CRMSDbContext>? make = null)
    {
        Approvals = make is null ? new ApprovalHarness("Posting_" + Guid.NewGuid()) : new ApprovalHarness(make);
        Approvals.Roles[Poster] = [R.FinancialControlMaker];
        Sim = new CoreBankingSimulator { UtcNow = () => Clock.Now };
    }

    public CRMSDbContext Ctx() => Approvals.Ctx();

    /// <summary>Every switch a posting of any type needs, on for every programme.</summary>
    public void AllSwitchesOn()
    {
        foreach (var name in new[]
                 {
                     FinancialSwitchNames.PostingOrchestratorEnabled, FinancialSwitchNames.LoanRepaymentEngineEnabled,
                     FinancialSwitchNames.CashRepaymentPostingEnabled, FinancialSwitchNames.GrainRepaymentPostingEnabled,
                     FinancialSwitchNames.MixedRepaymentEnabled, FinancialSwitchNames.FinancialReversalEnabled,
                 })
            Switches.On[name] = null;
    }

    public static async Task<PostingHarness> StartAsync(bool switchesOn = true, decimal principal = Principal, bool mappings = true,
        Func<CRMSDbContext>? make = null, FacilityTrack track = FacilityTrack.Rhshf, Guid? sourceId = null, string? facilityReference = null)
    {
        var h = new PostingHarness(make);
        if (facilityReference is not null) h.FacilityReference = facilityReference;
        await h.Approvals.SeedAsync();
        h.Sim.AddLoanProduct(77, "RH-SHF Inputs", 12m, defaultNumberOfRepayments: 3);
        var client = h.Sim.AddClient("Alliedsoft Limited");
        h.ClientId = client.Id;
        h.Savings = h.Sim.AddSavingsAccount(client.Id, "0123456789", 0m);
        h.Loan = h.Sim.CreateLoan(client.Id, 77, principal, 3, 1, 12m, Disbursed, Disbursed, h.FacilityReference, h.Savings.Id, false).Value!;
        h.Sim.Approve(h.Loan.Id, Disbursed, null);
        h.Sim.Disburse(h.Loan.Id, Disbursed, null, toSavings: false);

        await using (var db = h.Ctx())
        {
            var cpf = track == FacilityTrack.Cpf;
            var nap = track == FacilityTrack.Napeifp;
            if (cpf) h.FacilityProgramme = "CPF-ONION-2027";
            if (nap) h.FacilityProgramme = "NAPEIFP-SOLAR-2027";
            var f = CreditFacility.Create(new CreditFacilityOrigin(track, sourceId ?? Guid.NewGuid(), 1, h.FacilityReference, h.FacilityReference,
                cpf ? "Kano Onion Growers Cooperative" : nap ? "SunAgro Energy Services Ltd" : "Alliedsoft Limited",
                cpf ? "COOP-7001" : nap ? "ESP-0001" : "FAC-1",
                cpf ? FacilityBorrowerType.Cooperative : nap ? FacilityBorrowerType.Esp : FacilityBorrowerType.Fac,
                h.FacilityProgramme, "2026-DRY", null, null, null, 77, "RHSHF-IN", "NGN",
                principal, principal, "0123456789")).Value;
            f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: h.Loan.Id,
                CbsLoanAccountNumber: h.Loan.AccountNo, CbsClientId: client.Id, Principal: principal, DisbursedOn: Disbursed));
            db.CreditFacilities.Add(f);
            var other = CreditFacility.Create(new CreditFacilityOrigin(FacilityTrack.Namp, Guid.NewGuid(), 1, h.OtherFacilityReference,
                h.OtherFacilityReference, "Other Farms Ltd", "NAMP-9", FacilityBorrowerType.Corporate, "NAMP", null, null, null, null, 78, "NAMP",
                "NGN", principal, principal, "0999999999")).Value;
            db.CreditFacilities.Add(other);
            await db.SaveChangesAsync();
            h.FacilityId = f.Id;
            h.OtherFacilityId = other.Id;
        }
        if (switchesOn) h.AllSwitchesOn();
        if (mappings) await h.MapAllAsync();
        return h;
    }

    /// <summary>The approved account mappings, proposed by an FC maker and approved by an FC checker.</summary>
    public async Task MapAllAsync()
    {
        foreach (var rule in FinancialTransactionTypes.All.Where(r => !r.IsConsumed))
        {
            var r = await ProposeMappingAsync(rule.Type, debitGl: null);
            Assert.True(r.IsSuccess, r.Error);
            var d = await DecideMappingAsync(r.Data!.Id, true, FcChecker);
            Assert.True(d.IsSuccess, d.Error);
        }
    }

    public async Task<Application.Common.ApplicationResult<PostingAccountMappingDto>> ProposeMappingAsync(FinancialTransactionType type,
        long? debitGl, Guid? by = null, string currency = "NGN", IReadOnlyList<long>? credits = null)
    {
        await using var db = Ctx();
        var rule = FinancialTransactionTypes.Of(type);
        var payment = type is FinancialTransactionType.GrainOffset ? SimPaymentType.GmpOffset.Id : SimPaymentType.Cash.Id;
        return await new ProposePostingAccountMappingHandler(new FinancialPostingRepository(db), Approvals.RoleRepo(), Clock)
            .Handle(new ProposePostingAccountMappingCommand(type, null, currency, rule.NeedsPaymentType ? payment : null,
                rule.Operation == CoreBankingPostingOperation.AddCharge ? 5 : null, debitGl, credits, $"{rule.Code} as BOA set it", by ?? FcMaker,
                ApprovalHarness.Name(by ?? FcMaker)));
    }

    public async Task<Application.Common.ApplicationResult<PostingAccountMappingDto>> DecideMappingAsync(Guid id, bool approve, Guid by)
    {
        await using var db = Ctx();
        return await new DecidePostingAccountMappingHandler(new FinancialPostingRepository(db), Approvals.RoleRepo(), Clock)
            .Handle(new DecidePostingAccountMappingCommand(id, approve, by, ApprovalHarness.Name(by), approve ? null : "Wrong account", null));
    }

    /// <summary>An approval completed through every stage it needs, for a source transaction of the caller's choosing.</summary>
    public async Task<(Guid Id, int Version)> ApprovedAsync(ApprovalActionType action, decimal amount, string source, Guid? facilityId = null,
        string? original = null, string? subject = null)
    {
        Guid id;
        await using (var db = Ctx())
        {
            var raised = await new CreateApprovalRequestHandler(Approvals.Repo(db), new CreditFacilityRepository(db), Approvals.Routing(db), Switches, Clock)
                .Handle(new CreateApprovalRequestCommand(action, facilityId ?? FacilityId, null, amount, $"{action} for the posting test",
                    ApprovalHarness.Requester, ApprovalHarness.Name(ApprovalHarness.Requester), null, source,
                    original ?? (action is ApprovalActionType.Adjustment or ApprovalActionType.SettlementCorrection ? "LOAN-BALANCE" : null),
                    subject, "corr-p", null));
            Assert.True(raised.IsSuccess, raised.Error);
            id = raised.Data!.Id;
        }
        Assert.True((await Approvals.AddEvidenceAsync(id)).IsSuccess);
        var submitted = await Approvals.SubmitAsync(id);
        Assert.True(submitted.IsSuccess, submitted.Error);
        await Approvals.ApproveAllAsync(id);
        var r = await Approvals.ReadAsync(id);
        Assert.Equal(ApprovalRequestStatus.Approved, r.Status);
        return (id, r.Version);
    }

    public FinancialPostingOrchestrator Orchestrator(CRMSDbContext db, IFineractDirectService? cbs = null, bool withSync = true)
    {
        var core = cbs ?? Sim.CreateFineractDirectService();
        var servicing = new LoanServicingRepository(db);
        var postings = new FinancialPostingRepository(db);
        var writer = new ServicingPortalEventWriter(servicing, new RhshfCallbackAttemptRepository(db));
        var sync = withSync
            ? new LoanServicingSync(core, servicing, writer, Switches, db,
                new ServicingReadBackSettings { GrainOffsetPaymentTypeId = SimPaymentType.GmpOffset.Id },
                NullLogger<LoanServicingSync>.Instance, () => Clock.Now)
            : null;
        return new FinancialPostingOrchestrator(postings, new CreditFacilityRepository(db), Approvals.Repo(db), Approvals.Gate(db), Switches, core,
            servicing, new GlReconciliationService(core, postings, servicing, Settings, Clock), Settings, NullLogger<FinancialPostingOrchestrator>.Instance,
            Clock, sync, writer, activation: Activation?.Invoke(db));
    }

    public PostingInstructionDraft Draft(FinancialTransactionType type, decimal amount, (Guid Id, int Version) approval, string source,
        Guid? facilityId = null, string? facilityReference = null, string? programme = null, string? borrower = null, string currency = "NGN",
        PostingComponent? component = null, string? group = null, long? reverses = null, Guid? reversesInstruction = null,
        PostingSourceSystem system = PostingSourceSystem.Crms, DateOnly? valueDate = null) =>
        new(type, system, source, facilityId ?? FacilityId, facilityReference ?? FacilityReference, programme ?? FacilityProgramme.ToUpperInvariant(),
            borrower, amount, currency, valueDate ?? Sim.Today, approval.Id, approval.Version, component, group, reversesInstruction, reverses);

    public async Task<Domain.Common.Result<FinancialPostingInstruction>> SubmitAsync(PostingInstructionDraft draft, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Orchestrator(db, cbs).SubmitAsync(draft, Poster, "Femi Poster");
    }

    public async Task<Domain.Common.Result<FinancialPostingInstruction>> SendAsync(Guid id, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Orchestrator(db, cbs).SendAsync(id);
    }

    public async Task<Domain.Common.Result<FinancialPostingInstruction>> ResolveAsync(Guid id, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Orchestrator(db, cbs).ResolveAsync(id);
    }

    public async Task<Domain.Common.Result<FinancialPostingInstruction>> ReconcileAsync(Guid id, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Orchestrator(db, cbs).ReconcileAsync(id);
    }

    public async Task<PostingWorkCounts> WorkAsync(IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Orchestrator(db, cbs).ProcessAsync();
    }

    /// <summary>Submits from a fresh approval and sends at once.</summary>
    public async Task<FinancialPostingInstruction> PostAsync(FinancialTransactionType type, decimal amount, ApprovalActionType action,
        string source, PostingComponent? component = null, string? group = null)
    {
        var approval = await ApprovedAsync(action, amount, source);
        var submitted = await SubmitAsync(Draft(type, amount, approval, source, component: component, group: group));
        Assert.True(submitted.IsSuccess, submitted.Error);
        var sent = await SendAsync(submitted.Value.Id);
        Assert.True(sent.IsSuccess, sent.Error);
        return sent.Value;
    }

    public async Task<FinancialPostingInstruction> ReadAsync(Guid id)
    {
        await using var db = Ctx();
        return (await new FinancialPostingRepository(db).GetAsync(id))!;
    }

    public async Task<List<Guid>> ReadQueueIdsAsync()
    {
        await using var db = Ctx();
        return await db.FinancialPostingInstructions.AsNoTracking().Where(i => i.FacilityId == FacilityId).Select(i => i.Id).ToListAsync();
    }

    public async Task<List<ServicingReconciliationException>> ExceptionsAsync()
    {
        await using var db = Ctx();
        return await db.ServicingReconciliationExceptions.AsNoTracking().Where(x => x.FacilityId == FacilityId).ToListAsync();
    }

    public async Task<List<LoanFinancialEvent>> MirrorAsync()
    {
        await using var db = Ctx();
        return await db.LoanFinancialEvents.AsNoTracking().Where(e => e.FacilityId == FacilityId).ToListAsync();
    }

    public async Task<List<ServicingPortalEvent>> PortalEventsAsync()
    {
        await using var db = Ctx();
        return await db.ServicingPortalEvents.AsNoTracking().Where(e => e.FacilityId == FacilityId).OrderBy(e => e.FamilyVersion).ToListAsync();
    }

    public List<SimTransaction> CbsRepayments() =>
        Sim.TransactionsOf(Loan.Id).Where(t => t.Type is SimTransactionType.Repayment or SimTransactionType.GoodwillCredit
            or SimTransactionType.CreditBalanceRefund).ToList();

    public List<SimulatedCall> PostingCalls() =>
        Sim.Calls.Where(c => c.Method == "POST" && (c.Path.Contains("/transactions") || c.Path.Contains("/charges"))).ToList();
}
