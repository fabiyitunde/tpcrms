using CRMS.Application.Approvals;
using CRMS.Application.Posting;
using CRMS.Application.Programmes;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;
using CRMS.Infrastructure.ExternalServices.FineractDirect;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Namp;
using CRMS.Infrastructure.Persistence.Repositories.Programmes;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Services;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using R = CRMS.Domain.Constants.Roles;

namespace CRMS.Infrastructure.Tests.Programmes;

/// <summary>
/// The NAPEIFP adapter end to end (CRMS-LR-019 slice B): staff record the ESP from its accreditation record and its farmer beneficiaries,
/// two people verify the ESP and approve the product policy, the ESP's application and credit decision go through the real approval engine,
/// the ESP's facility is booked through the real LR-003 request, approval and gate against the CRMS's own FineractDirectService on the core
/// banking simulator, and the subsidy treatment goes through the real LR-012 engine and LR-013 orchestrator. Every call runs on a fresh
/// context of the same in-memory database, as each Blazor action does. A fixed clock; nothing reaches the sandbox.
/// </summary>
internal sealed class NapeifpHarness
{
    public static readonly Guid Credit = Guid.NewGuid();
    public static readonly Guid Credit2 = Guid.NewGuid();
    public static readonly Guid Risk = Guid.NewGuid();
    public static readonly Guid Risk2 = Guid.NewGuid();
    public static readonly Guid FcMaker = Guid.NewGuid();
    public static readonly Guid FcMaker2 = Guid.NewGuid();
    public static readonly Guid FcChecker = Guid.NewGuid();
    public static readonly Guid IcMaker = Guid.NewGuid();
    public static readonly Guid IcChecker = Guid.NewGuid();
    public static readonly Guid Officer = Guid.NewGuid();
    public static readonly Guid Gm = Guid.NewGuid();
    public static readonly Guid Admin = Guid.NewGuid();
    /// <summary>Holds every maker and checker role at once: only the separate-people rule stops them deciding their own step.</summary>
    public static readonly Guid Both = Guid.NewGuid();

    public const int SolarProductId = 601;
    public const string EspAccount = "0300000001";
    public const string EspId = "ESP-0001";
    public const string Accreditation = "REA/ESP/2026/014";
    public const string Farmer1 = "NAP-FARMER-1";
    public const string Farmer2 = "NAP-FARMER-2";
    public const string Programme = "NAPEIFP";
    public const string PolicyCode = "NAP-SOLAR";

    private readonly Func<CRMSDbContext> _ctx;
    public TestClock Clock { get; } = new(new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc));
    public ProgrammeSwitches Switches { get; } = new();
    public CoreBankingSimulator Sim { get; } = new();
    public SimClient EspClient { get; }
    public Guid LoanProductId { get; private set; }
    public PostingSettings PostingSettings { get; } = new();

    public Dictionary<Guid, string[]> Roles { get; } = new()
    {
        [Credit] = [R.CreditOfficer],
        [Credit2] = [R.CreditOfficer],
        [Risk] = [R.RiskManager],
        [Risk2] = [R.RiskManager],
        [FcMaker] = [R.FinancialControlMaker],
        [FcMaker2] = [R.FinancialControlMaker],
        [FcChecker] = [R.FinancialControlChecker],
        [IcMaker] = [R.InternalControlMaker],
        [IcChecker] = [R.InternalControlChecker],
        [Officer] = [R.DisbursementOfficer],
        [Gm] = [R.GMFinance],
        // An administrator holds no approval role by being one (no SystemAdmin bypass).
        [Admin] = [R.SystemAdmin],
        [Both] = [R.CreditOfficer, R.RiskManager, R.FinancialControlMaker, R.FinancialControlChecker],
    };

    public NapeifpHarness(string name, Func<CRMSDbContext>? factory = null)
    {
        var options = new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase($"Nap_{name}_{Guid.NewGuid()}").Options;
        _ctx = factory ?? (() => new CRMSDbContext(options));
        Sim.UtcNow = () => Clock.Now;
        // A solar irrigation kit financing product in core banking: twelve monthly instalments. The rate is the product's, never the CRMS's.
        Sim.AddLoanProduct(new SimLoanProduct(SolarProductId, "NAPEIFP Solar Kits", "NAPSOL", 15m, 12, 1, false, false, "NGN"));
        EspClient = Sim.AddClient("SunAgro Energy Services Ltd", externalId: "RC-554433");
        Sim.AddSavingsAccount(EspClient.Id, EspAccount, 0m);
        On(FinancialSwitchNames.NapeifpRepaymentAdapterEnabled, FinancialSwitchNames.ApprovalEngineEnabled, FinancialSwitchNames.FacilityBookingMakerChecker);
    }

    public CRMSDbContext Ctx() => _ctx();

    /// <summary>Switches on for NAPEIFP only.</summary>
    public void On(params string[] names)
    {
        foreach (var n in names) Switches.On[n] = [SwitchProgrammes.Napeifp];
    }

    public void Off(string name) => Switches.On.Remove(name);

    public static string Name(Guid id) =>
        id == Credit ? "Chika Credit" : id == Credit2 ? "Chidi Credit" : id == Risk ? "Remi Risk" : id == Risk2 ? "Rita Risk" : id == FcMaker ? "Femi FC Maker"
        : id == FcMaker2 ? "Fola FC Maker" : id == FcChecker ? "Funmi FC Checker" : id == IcMaker ? "Ike IC Maker" : id == IcChecker ? "Ifeoma IC Checker"
        : id == Officer ? "Dayo Disbursement" : id == Gm ? "Gbenga GM Finance" : id == Admin ? "Ade Admin" : "Someone";

    public IRoleRepository RoleRepo()
    {
        var mock = new Mock<IRoleRepository>();
        mock.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => (IReadOnlyList<ApplicationRole>)(Roles.TryGetValue(id, out var names) ? names : [])
                .Select(n => ApplicationRole.Create(n, n, RoleType.System)).ToList());
        return mock.Object;
    }

    public async Task SeedAsync(string productCode = "NAP-SOLAR")
    {
        await using var db = Ctx();
        await ServicingControlsSeeder.SeedAsync(db, NullLogger.Instance, clock: Clock);
        await ApprovalMatrixSeeder.SeedAsync(db, NullLogger.Instance, clock: Clock);
        var product = LoanProduct.Create(productCode, "NAPEIFP Solar Kits", "Solar irrigation kits through ESPs", LoanProductType.Corporate,
            Money.Create(100_000), Money.Create(900_000_000), 12, 12, 15m).Value;
        product.Update("NAPEIFP Solar Kits", "Solar irrigation kits through ESPs", Money.Create(100_000), Money.Create(900_000_000), 12, 12, 15m, SolarProductId);
        product.Activate();
        db.LoanProducts.Add(product);
        await db.SaveChangesAsync();
        LoanProductId = product.Id;
    }

    // ── Builders ──────────────────────────────────────────────────────────────────────────────

    public FineractDirectService Cbs() => Sim.CreateFineractDirectService();
    public IServicingPolicy Policy(CRMSDbContext db) => new ServicingPolicyService(new ServicingPolicyRepository(db), NullLogger<ServicingPolicyService>.Instance);
    public IApprovalRouting Routing(CRMSDbContext db) => new ApprovalRouting(new ApprovalRepository(db), Policy(db), Clock);
    public IApprovalAuthorityReader Authority(CRMSDbContext db) => new ApprovalAuthorityReader(RoleRepo(), new ApprovalRepository(db), Routing(db));
    public IApprovalGate ApprovalGate(CRMSDbContext db) => new ApprovalGate(new ApprovalRepository(db), Switches, new LoanServicingRepository(db), Clock);

    public IProgrammeAdapterRegistry Registry(CRMSDbContext db) => new ProgrammeAdapterRegistry([
        new CpfFinancingAdapter(new ProgrammeRepository(db), new CreditFacilityRepository(db), new LoanProductRepository(db), new LoanServicingRepository(db)),
        new NapeifpFinancingAdapter(new ProgrammeRepository(db), new CreditFacilityRepository(db), new LoanProductRepository(db), new LoanServicingRepository(db)),
        new RhshfFinancingAdapter(new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db), new LoanProductRepository(db)),
    ]);

    public ServicingPortalEventWriter Writer(CRMSDbContext db) => new(new LoanServicingRepository(db), new RhshfCallbackAttemptRepository(db));
    public ProgrammePortalEvents Events(CRMSDbContext db) => new(Writer(db), Switches, Registry(db), NullLogger<ProgrammePortalEvents>.Instance);

    public ProgrammeFinancingService Service(CRMSDbContext db) => new(new ProgrammeRepository(db), Registry(db), Switches, RoleRepo(),
        new LoanProductRepository(db), Cbs(), new CreditFacilityRepository(db), new LoanServicingRepository(db), new ApprovalRepository(db), Routing(db),
        ApprovalGate(db), new SubmitApprovalRequestHandler(new ApprovalRepository(db), Routing(db), Switches, Clock),
        new DecideApprovalHandler(new ApprovalRepository(db), Routing(db), Authority(db), Switches, Clock), Policy(db), Events(db),
        new ProgrammeExceptions(new LoanServicingRepository(db)), new LoanApplicationRepository(db), new CashRepaymentRepository(db),
        NullLogger<ProgrammeFinancingService>.Instance, Clock);

    public FinancialPostingOrchestrator Orchestrator(CRMSDbContext db)
    {
        var cbs = Cbs();
        var postings = new FinancialPostingRepository(db);
        var servicing = new LoanServicingRepository(db);
        return new FinancialPostingOrchestrator(postings, new CreditFacilityRepository(db), new ApprovalRepository(db), ApprovalGate(db), Switches, cbs,
            servicing, new GlReconciliationService(cbs, postings, servicing, PostingSettings, Clock), PostingSettings,
            NullLogger<FinancialPostingOrchestrator>.Instance, Clock, activation: Certification.SwitchRows.Scope(db, Clock));
    }

    public NapeifpProgrammeService Napeifp(CRMSDbContext db) => new(new ProgrammeRepository(db), Registry(db), Switches, RoleRepo(),
        new CreditFacilityRepository(db), new CashRepaymentRepository(db), new FinancialPostingRepository(db), new LoanServicingRepository(db),
        new ApprovalRepository(db), Routing(db), new SubmitApprovalRequestHandler(new ApprovalRepository(db), Routing(db), Switches, Clock),
        new DecideApprovalHandler(new ApprovalRepository(db), Routing(db), Authority(db), Switches, Clock), Orchestrator(db), Policy(db), Service(db),
        Events(db), new ProgrammeExceptions(new LoanServicingRepository(db)), NullLogger<NapeifpProgrammeService>.Instance, Clock);

    public GetFacilityBookingReadinessHandler Readiness(CRMSDbContext db) => new(
        new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db), new NampApplicationRepository(db), new LoanApplicationRepository(db),
        new LoanProductRepository(db), new CreditFacilityRepository(db), Switches, Registry(db));

    public FacilityCaseOrigins Origins(CRMSDbContext db) => new(new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db),
        new NampApplicationRepository(db), new LoanApplicationRepository(db), new LoanProductRepository(db), new OfferLetterRepository(db), Registry(db));

    public IFacilityBookingEvents BookingEvents(CRMSDbContext db) => new FacilityBookingEvents(Writer(db), Switches, db, NullLogger<FacilityBookingEvents>.Instance);

    public FacilityBookingGate Gate(CRMSDbContext db) => new(new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db), Switches,
        RoleRepo(), Readiness(db), ApprovalGate(db), new ApprovalRepository(db), NullLogger<FacilityBookingGate>.Instance, BookingEvents(db), Origins(db));

    public ProgrammeFacilityBooking Booking(CRMSDbContext db)
    {
        var cbs = Cbs();
        var routing = Routing(db);
        return new ProgrammeFacilityBooking(new ProgrammeRepository(db), Registry(db), Switches, new CreditFacilityRepository(db), cbs, Gate(db),
            new FacilityBookingRecorder(new CreditFacilityRepository(db), db, NullLogger<FacilityBookingRecorder>.Instance, null, cbs, Switches,
                new FacilityBookingRequestRepository(db), BookingEvents(db)),
            new RaiseFacilityBookingRequestHandler(Origins(db), new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db), Readiness(db),
                new CreateApprovalRequestHandler(new ApprovalRepository(db), new CreditFacilityRepository(db), routing, Switches, Clock),
                new SubmitApprovalRequestHandler(new ApprovalRepository(db), routing, Switches, Clock), Switches, RoleRepo(), db, BookingEvents(db), Clock),
            new DecideFacilityBookingRequestHandler(new FacilityBookingRequestRepository(db), new CreditFacilityRepository(db), new ApprovalRepository(db),
                new DecideApprovalHandler(new ApprovalRepository(db), routing, Authority(db), Switches, Clock), Readiness(db), Switches, BookingEvents(db), Clock),
            Events(db), NullLogger<ProgrammeFacilityBooking>.Instance,
            new ResolveFacilityBookingHandler(new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db), cbs, Switches, db,
                NullLogger<ResolveFacilityBookingHandler>.Instance, BookingEvents(db)),
            Clock, Certification.SwitchRows.Scope(db, Clock));
    }

    // ── Steps ─────────────────────────────────────────────────────────────────────────────────

    public async Task<T> Run<T>(Func<ProgrammeFinancingService, Task<T>> call)
    {
        await using var db = Ctx();
        return await call(Service(db));
    }

    public async Task<T> Nap<T>(Func<NapeifpProgrammeService, Task<T>> call)
    {
        await using var db = Ctx();
        return await call(Napeifp(db));
    }

    public async Task<T> Book<T>(Func<ProgrammeFacilityBooking, Task<T>> call)
    {
        await using var db = Ctx();
        return await call(Booking(db));
    }

    public async Task<T> Read<T>(Func<CRMSDbContext, Task<T>> read)
    {
        await using var db = Ctx();
        return await read(db);
    }

    public static NapeifpEspRequest Esp(string id = EspId, string accreditation = Accreditation, string? account = EspAccount) =>
        new(id, "SunAgro Energy Services Ltd", accreditation, "REA", "Kebbi", "Argungu", account);

    public static NapeifpFarmerRequest Farmer(string id, string eligibility = "ELIGIBLE", string esp = EspId) =>
        new(id, esp, id == Farmer1 ? "Musa Garba" : "Hauwa Bello", "Kebbi", "Argungu", eligibility, eligibility == "ELIGIBLE" ? null : "Not a smallholder");

    public static NapeifpApplicationRequest AppRequest(int version = 1, decimal amount = 20_000_000m, string policy = PolicyCode, string id = "NAP-APP-0001",
        string esp = EspId, IReadOnlyList<string>? farmers = null) =>
        new(id, esp, policy, amount, "NGN", "2027", "Solar irrigation kits", farmers ?? [Farmer1, Farmer2], null, version, "NAPEIFP-SOLAR-2027", "corr-nap-1");

    public ProgrammePolicyProposalRequest SolarPolicy(string treatment = "HoldSeparately", decimal? cap = 60m, IReadOnlyList<string>? channels = null,
        string borrower = "Esp", bool grain = false) =>
        new("NAPEIFP-SOLAR-2027", PolicyCode, "Solar irrigation kits through ESPs", LoanProductId, borrower, "Solar irrigation", null, null, 12, 0, 0,
            "Monthly", null, null, "EqualInstalments", "Per product", channels ?? ["BANK_TRANSFER", "VIRTUAL_ACCOUNT"], grain, false, null,
            "REA subsidy up to 60% of the gross asset cost, subject to KPIs", "NAPEIFP credit committee", CreditFacility.BankDate(Clock.Now), null,
            "BOA/NAPEIFP/2027/01", "Illustrative NAPEIFP terms", cap, treatment);

    /// <summary>Proposed by one risk manager, approved by another.</summary>
    public async Task<ProgrammePolicyDto> ApprovedPolicyAsync(string treatment = "HoldSeparately")
    {
        var proposed = await Run(s => s.ProposePolicyAsync(SolarPolicy(treatment), Risk, Name(Risk)));
        Assert.True(proposed.IsSuccess, proposed.Error);
        var approved = await Run(s => s.DecidePolicyAsync(proposed.Data!.Id, true, null, Risk2, Name(Risk2)));
        Assert.True(approved.IsSuccess, approved.Error);
        return approved.Data!;
    }

    public async Task<Guid> ParticipantIdAsync(ProgrammeParticipantType type, string sourceId) =>
        (await Read(db => new ProgrammeRepository(db).GetParticipantBySourceAsync(Programme, type, sourceId)))!.Id;

    /// <summary>The ESP verified by one credit officer, confirmed by another.</summary>
    public async Task VerifyEspAsync(string id = EspId)
    {
        var pid = await ParticipantIdAsync(ProgrammeParticipantType.Esp, id);
        var recorded = await Run(s => s.RecordVerificationAsync(pid, "Checked against the REA accreditation register.", Credit, Name(Credit)));
        Assert.True(recorded.IsSuccess, recorded.Error);
        var confirmed = await Run(s => s.ConfirmVerificationAsync(pid, true, null, Credit2, Name(Credit2)));
        Assert.True(confirmed.IsSuccess, confirmed.Error);
    }

    /// <summary>The ESP with two eligible farmers, verified, an approved policy and the application recorded.</summary>
    public async Task<Guid> ReceivedAsync(string treatment = "HoldSeparately")
    {
        await SeedAsync();
        await ApprovedPolicyAsync(treatment);
        var esp = await Nap(s => s.RecordEspAsync(Esp(), Credit, Name(Credit)));
        Assert.True(esp.IsSuccess, esp.Error);
        Assert.True((await Nap(s => s.RecordFarmerAsync(Farmer(Farmer1), Credit, Name(Credit)))).IsSuccess);
        Assert.True((await Nap(s => s.RecordFarmerAsync(Farmer(Farmer2), Credit, Name(Credit)))).IsSuccess);
        await VerifyEspAsync();
        var received = await Nap(s => s.RecordApplicationAsync(AppRequest(), Credit, Name(Credit)));
        Assert.True(received.IsSuccess, received.Error);
        return received.Data!.Id;
    }

    public static ProgrammeCreditProposalRequest Proposal(decimal amount = 20_000_000m) =>
        new(amount, null, null, "BUREAU-NAP-1", "The ESP's cash flow from its existing kits covers the instalments.");

    /// <summary>Raised by a credit officer, then FC maker recommends and FC checker approves through the engine.</summary>
    public async Task<ProgrammeApplicationDto> ApprovedAsync(Guid applicationId, decimal amount = 20_000_000m)
    {
        var raised = await Run(s => s.RaiseCreditApprovalAsync(applicationId, Proposal(amount), Credit, Name(Credit)));
        Assert.True(raised.IsSuccess, raised.Error);
        var recommended = await Run(s => s.DecideCreditAsync(applicationId, true, "Within policy.", FcMaker, Name(FcMaker)));
        Assert.True(recommended.IsSuccess, recommended.Error);
        var approved = await Run(s => s.DecideCreditAsync(applicationId, true, "Approved.", FcChecker, Name(FcChecker)));
        Assert.True(approved.IsSuccess, approved.Error);
        Assert.Equal("Approved", approved.Data!.Status);
        return approved.Data;
    }

    public static NapeifpAssetRequest Solar(string serial = "SK-2027-0001", decimal cost = 4_000_000m) =>
        new("SolarIrrigationKit", null, serial, "SunPump", "SP-3HP", cost, "NGN", "Kebbi", "Argungu", "Lambu irrigation cluster, plot 12", "12.745,4.525");

    public static NapeifpAssetRequest Tricycle(string serial = "ET-2027-0001", decimal cost = 3_500_000m) =>
        new("ElectricCargoTricycle", null, serial, "Kekeco", "EC-200", cost, "NGN", "Kebbi", "Argungu", "Argungu market depot", null);

    public async Task<NapeifpAssetDto> AssetAsync(Guid applicationId, NapeifpAssetRequest request)
    {
        var made = await Nap(s => s.RecordAssetAsync(applicationId, request, Credit, Name(Credit)));
        Assert.True(made.IsSuccess, made.Error);
        return made.Data!;
    }

    /// <summary>Approved, one solar kit recorded, the booking request raised and approved, and the ESP's facility booked.</summary>
    public async Task<(Guid ApplicationId, ProgrammeFacilityMapping Mapping, CreditFacility Facility, NapeifpAssetDto Asset)> BookedAsync(
        string treatment = "HoldSeparately")
    {
        var app = await ReceivedAsync(treatment);
        await ApprovedAsync(app);
        var asset = await AssetAsync(app, Solar());
        var mapping = Assert.Single(await MappingsAsync(app));
        var raised = await Book(b => b.RaiseBookingRequestAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(raised.IsSuccess, raised.Error);
        var decided = await Book(b => b.DecideBookingRequestAsync(mapping.Id, raised.Data!.BookingRequestId!.Value, true, null, Gm, Name(Gm)));
        Assert.True(decided.IsSuccess, decided.Error);
        var booked = await Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));
        Assert.True(booked.IsSuccess, booked.Error);
        var facility = Assert.Single(await FacilitiesAsync());
        return (app, Assert.Single(await MappingsAsync(app)), facility, asset);
    }

    /// <summary>The ESP facility's FT-008 account mapping, proposed by an FC maker and approved by an FC checker (Finance's, never the adapter's).</summary>
    public async Task MapAdjustmentAsync()
    {
        await using (var db = Ctx())
        {
            var proposed = await new ProposePostingAccountMappingHandler(new FinancialPostingRepository(db), RoleRepo(), Clock)
                .Handle(new ProposePostingAccountMappingCommand(FinancialTransactionType.FinancialAdjustment, null, "NGN", SimPaymentType.Cash.Id, null, null, null,
                    "FT-008 as BOA set it: REA subsidy applied to principal", FcMaker, Name(FcMaker)));
            Assert.True(proposed.IsSuccess, proposed.Error);
            await using var db2 = Ctx();
            var decided = await new DecidePostingAccountMappingHandler(new FinancialPostingRepository(db2), RoleRepo(), Clock)
                .Handle(new DecidePostingAccountMappingCommand(proposed.Data!.Id, true, FcChecker, Name(FcChecker), null, null));
            Assert.True(decided.IsSuccess, decided.Error);
        }
    }

    public async Task<IReadOnlyList<ProgrammeFacilityMapping>> MappingsAsync(Guid applicationId) =>
        await Read(db => new ProgrammeRepository(db).GetMappingsForApplicationAsync(applicationId));

    public async Task<List<CreditFacility>> FacilitiesAsync() =>
        await Read(async db => await db.CreditFacilities.Include(f => f.Attempts).AsSplitQuery().Where(f => f.Track == FacilityTrack.Napeifp).ToListAsync());

    public async Task<List<ServicingPortalEvent>> PortalEventsAsync() =>
        await Read(async db => await db.ServicingPortalEvents.AsNoTracking().OrderBy(e => e.OccurredAt).ThenBy(e => e.FamilyVersion).ToListAsync());

    public async Task<List<ServicingReconciliationException>> ExceptionsAsync(Guid subject) =>
        await Read(async db => await db.ServicingReconciliationExceptions.AsNoTracking().Where(x => x.FacilityId == subject).ToListAsync());

    public int LoanCreates => Sim.Calls.Count(c => c.Method == "POST" && c.Path == "loans");
}
