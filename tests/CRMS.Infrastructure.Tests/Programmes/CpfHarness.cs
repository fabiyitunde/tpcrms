using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Programmes;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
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

/// <summary>The bank's CPF legal borrower setting as a test sets it; every other setting is the real service's.</summary>
internal sealed class HarnessPolicy(IServicingPolicy inner, Func<string?> cpfBorrower) : IServicingPolicy
{
    public async Task<T> GetAsync<T>(string key, CancellationToken ct = default) => (await GetWithVersionAsync<T>(key, ct)).Value;

    public Task<(T Value, int Version)> GetWithVersionAsync<T>(string key, CancellationToken ct = default) =>
        key == ServicingPolicyKeys.CpfBorrower && cpfBorrower() is { } value && typeof(T) == typeof(string)
            ? Task.FromResult(((T)(object)value, 2))
            : inner.GetWithVersionAsync<T>(key, ct);
}

/// <summary>
/// The CPF adapter end to end (CRMS-LR-019 slice A): the portal's cooperative, members and application taken in, two-person verification and
/// policy approval, the credit decision through the real approval engine, the facility mappings, and booking through the real LR-003 request,
/// approval and gate against the CRMS's own FineractDirectService on the core banking simulator. Every call runs on a fresh context of the
/// same database, as each Blazor action and API call does. A fixed clock; nothing reaches the sandbox.
/// </summary>
internal sealed class CpfHarness
{
    public static readonly Guid Credit = Guid.NewGuid();
    public static readonly Guid Credit2 = Guid.NewGuid();
    public static readonly Guid Risk = Guid.NewGuid();
    public static readonly Guid Risk2 = Guid.NewGuid();
    public static readonly Guid FcMaker = Guid.NewGuid();
    public static readonly Guid FcChecker = Guid.NewGuid();
    public static readonly Guid Officer = Guid.NewGuid();
    public static readonly Guid Gm = Guid.NewGuid();
    public static readonly Guid Admin = Guid.NewGuid();

    public const int OnionProductId = 501;
    public const string CoopAccount = "0200000001";
    public const string Member1Account = "0200000011";
    public const string Member2Account = "0200000012";
    public const string CoopId = "COOP-7001";
    public const string CoopRegistration = "RC-778899";
    public const string Member1 = "MBR-1";
    public const string Member2 = "MBR-2";
    public const string Callback = "https://portal.example.test/crms/callback";

    private readonly Func<CRMSDbContext> _ctx;
    public TestClock Clock { get; } = new(new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc));
    public ProgrammeSwitches Switches { get; } = new();
    public CoreBankingSimulator Sim { get; } = new();
    public SimClient CoopClient { get; }
    public SimClient Member1Client { get; }
    public SimClient Member2Client { get; }
    public string? CpfBorrowerSetting { get; set; }
    public Guid LoanProductId { get; private set; }

    public Dictionary<Guid, string[]> Roles { get; } = new()
    {
        [Credit] = [R.CreditOfficer],
        [Credit2] = [R.CreditOfficer],
        [Risk] = [R.RiskManager],
        [Risk2] = [R.RiskManager],
        [FcMaker] = [R.FinancialControlMaker],
        [FcChecker] = [R.FinancialControlChecker],
        [Officer] = [R.DisbursementOfficer],
        [Gm] = [R.GMFinance],
        // An administrator holds no approval role by being one (no SystemAdmin bypass).
        [Admin] = [R.SystemAdmin],
    };

    public CpfHarness(string name) : this(null, name) { }

    public CpfHarness(Func<CRMSDbContext>? factory, string name)
    {
        var options = new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase($"Cpf_{name}_{Guid.NewGuid()}").Options;
        _ctx = factory ?? (() => new CRMSDbContext(options));
        // Core banking's day is the test clock's: nothing here depends on the machine's date.
        Sim.UtcNow = () => Clock.Now;
        // The onions pilot as a core banking product (CPF-ONION): six monthly periods, four months' grace on principal and interest,
        // so the principal falls due after the harvest, in months five and six. The rate is the product's, never the CRMS's.
        Sim.AddLoanProduct(new SimLoanProduct(OnionProductId, "CPF Onions Pilot", "CPFON", 18m, 6, 1, false, false, "NGN")
        {
            GraceOnPrincipal = 4,
            GraceOnInterestPayment = 4,
        });
        CoopClient = Sim.AddClient("Kano Onion Growers Cooperative", externalId: "CO-778899");
        Sim.AddSavingsAccount(CoopClient.Id, CoopAccount, 0m);
        Member1Client = Sim.AddClient("Amina Sule", externalId: "22200000101");
        Sim.AddSavingsAccount(Member1Client.Id, Member1Account, 0m);
        Member2Client = Sim.AddClient("Bala Musa", externalId: "22200000102");
        Sim.AddSavingsAccount(Member2Client.Id, Member2Account, 0m);
        On(FinancialSwitchNames.CpfRepaymentAdapterEnabled, FinancialSwitchNames.ApprovalEngineEnabled, FinancialSwitchNames.FacilityBookingMakerChecker);
    }

    public CRMSDbContext Ctx() => _ctx();

    public void On(params string[] names)
    {
        foreach (var n in names) Switches.On[n] = [SwitchProgrammes.Cpf];
    }

    public void Off(string name) => Switches.On.Remove(name);

    public static string Name(Guid id) =>
        id == Credit ? "Chika Credit" : id == Credit2 ? "Chidi Credit" : id == Risk ? "Remi Risk" : id == Risk2 ? "Rita Risk" : id == FcMaker ? "Femi FC Maker"
        : id == FcChecker ? "Funmi FC Checker" : id == Officer ? "Dayo Disbursement" : id == Gm ? "Gbenga GM Finance" : id == Admin ? "Ade Admin" : "Someone";

    public IRoleRepository RoleRepo()
    {
        var mock = new Mock<IRoleRepository>();
        mock.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => (IReadOnlyList<ApplicationRole>)(Roles.TryGetValue(id, out var names) ? names : [])
                .Select(n => ApplicationRole.Create(n, n, RoleType.System)).ToList());
        return mock.Object;
    }

    public async Task SeedAsync(string productCode = "CPF-ONION")
    {
        await using var db = Ctx();
        await ServicingControlsSeeder.SeedAsync(db, NullLogger.Instance, clock: Clock);
        await ApprovalMatrixSeeder.SeedAsync(db, NullLogger.Instance, clock: Clock);
        var product = LoanProduct.Create(productCode, "CPF Onions Pilot", "Cooperative production financing, onions", LoanProductType.Corporate,
            Money.Create(100_000), Money.Create(500_000_000), 6, 6, 18m).Value;
        product.Update("CPF Onions Pilot", "Cooperative production financing, onions", Money.Create(100_000), Money.Create(500_000_000), 6, 6, 18m, OnionProductId);
        product.Activate();
        db.LoanProducts.Add(product);
        await db.SaveChangesAsync();
        LoanProductId = product.Id;
    }

    // ── Builders ──────────────────────────────────────────────────────────────────────────────

    public FineractDirectService Cbs() => Sim.CreateFineractDirectService();
    public IServicingPolicy Policy(CRMSDbContext db) =>
        new HarnessPolicy(new ServicingPolicyService(new ServicingPolicyRepository(db), NullLogger<ServicingPolicyService>.Instance), () => CpfBorrowerSetting);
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
            Clock);
    }

    // ── Steps ─────────────────────────────────────────────────────────────────────────────────

    public async Task<T> Run<T>(Func<ProgrammeFinancingService, Task<T>> call)
    {
        await using var db = Ctx();
        return await call(Service(db));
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

    public static ProgrammeParticipantMessage Cooperative(int version = 1, string? id = null, string? registration = null, string? account = CoopAccount) =>
        new("CPF", "COOPERATIVE", id ?? CoopId, version, "Kano Onion Growers Cooperative", null, registration ?? CoopRegistration, "CAC", "Kano", "Bichi",
            account, Callback, "EOI-0042", null, null);

    public static ProgrammeParticipantMessage Member(string id, string account, string eligibility = "ELIGIBLE", int version = 1) =>
        new("CPF", "COOPERATIVE_MEMBER", id, version, id == Member1 ? "Amina Sule" : "Bala Musa", CoopId, null, null, "Kano", "Bichi", account, null,
            $"EOI-0042/{id}", eligibility, null);

    public static ProgrammeApplicationMessage AppMessage(int version = 1, decimal amount = 3_000_000m, string policy = "CPF-ONION",
        IReadOnlyList<ProgrammeApplicationMemberMessage>? members = null, string id = "CPF-APP-0001", string participantType = "COOPERATIVE",
        string programme = "CPF-ONION-2027", IReadOnlyList<ProgrammeApplicationGuaranteeMessage>? guarantees = null) =>
        new(programme, participantType, CoopId, id, version, policy, amount, "NGN", "2027-DRY", "Onion",
            members ?? [new(Member1, 1_000_000m), new(Member2, 1_000_000m)],
            guarantees ?? [new("COOPERATIVE_GUARANTEE", "GUAR-001", "Kano Onion Growers Cooperative", 3_000_000m, "abc123")],
            "corr-cpf-1");

    public ProgrammePolicyProposalRequest OnionPolicy(string borrowerModel = "Cooperative", bool grain = false, string programme = "CPF-ONION-2027",
        int tenor = 6, int grace = 4) =>
        new(programme, "CPF-ONION", "Onions pilot", LoanProductId, borrowerModel, "Onion", "Dry season", "2027-DRY", tenor, grace, grace, "Monthly", 4, 6,
            "Balloon", "Management fee per product", grain ? ["CASH_OWN_ACCOUNT", "CASH_COLLECTION_ACCOUNT", "GRAIN_OFFSET"] : ["CASH_OWN_ACCOUNT", "CASH_COLLECTION_ACCOUNT"],
            grain, true, 1_500_000m, null, "CPF pilot minutes", CreditFacility.BankDate(Clock.Now), null, "BOA/CPF/2027/01", "Onions pilot, illustrative terms");

    /// <summary>Proposed by one risk manager, approved by another.</summary>
    public async Task<ProgrammePolicyDto> ApprovedPolicyAsync(string borrowerModel = "Cooperative")
    {
        var proposed = await Run(s => s.ProposePolicyAsync(OnionPolicy(borrowerModel), Risk, Name(Risk)));
        Assert.True(proposed.IsSuccess, proposed.Error);
        var approved = await Run(s => s.DecidePolicyAsync(proposed.Data!.Id, true, null, Risk2, Name(Risk2)));
        Assert.True(approved.IsSuccess, approved.Error);
        return approved.Data!;
    }

    public async Task<Guid> ParticipantIdAsync(ProgrammeParticipantType type, string sourceId) =>
        (await Read(db => new ProgrammeRepository(db).GetParticipantBySourceAsync("CPF", type, sourceId)))!.Id;

    /// <summary>Verified by one credit officer, confirmed by another.</summary>
    public async Task VerifyAsync(ProgrammeParticipantType type, string sourceId)
    {
        var id = await ParticipantIdAsync(type, sourceId);
        var recorded = await Run(s => s.RecordVerificationAsync(id, "Checked against the CAC registration record.", Credit, Name(Credit)));
        Assert.True(recorded.IsSuccess, recorded.Error);
        var confirmed = await Run(s => s.ConfirmVerificationAsync(id, true, null, Credit2, Name(Credit2)));
        Assert.True(confirmed.IsSuccess, confirmed.Error);
    }

    /// <summary>The cooperative with two eligible members, verified, an approved policy, and the application received.</summary>
    public async Task<Guid> ReceivedAsync(string borrowerModel = "Cooperative")
    {
        await SeedAsync();
        if (borrowerModel != "Cooperative") CpfBorrowerSetting = borrowerModel;
        await ApprovedPolicyAsync(borrowerModel);
        Assert.True((await Run(s => s.ReceiveParticipantAsync(Cooperative()))).IsSuccess);
        Assert.True((await Run(s => s.ReceiveParticipantAsync(Member(Member1, Member1Account)))).IsSuccess);
        Assert.True((await Run(s => s.ReceiveParticipantAsync(Member(Member2, Member2Account)))).IsSuccess);
        await VerifyAsync(ProgrammeParticipantType.Cooperative, CoopId);
        if (borrowerModel != "Cooperative")
        {
            await VerifyAsync(ProgrammeParticipantType.CooperativeMember, Member1);
            await VerifyAsync(ProgrammeParticipantType.CooperativeMember, Member2);
        }
        var received = await Run(s => s.ReceiveApplicationAsync(AppMessage()));
        Assert.True(received.IsSuccess, received.Error);
        return received.Data!.Id;
    }

    public async Task<ProgrammeCreditProposalRequest> ProposalAsync(string borrowerModel, decimal amount = 3_000_000m)
    {
        var m1 = await ParticipantIdAsync(ProgrammeParticipantType.CooperativeMember, Member1);
        var m2 = await ParticipantIdAsync(ProgrammeParticipantType.CooperativeMember, Member2);
        return borrowerModel switch
        {
            "Member" => new(amount, [new(m1, amount / 2), new(m2, amount / 2)], null, "BUREAU-77", "Cash flow from last two onion seasons covers it."),
            "Both" => new(amount, [new(m1, 1_000_000m), new(m2, 1_000_000m)], null, "BUREAU-77", "Members' share and the cooperative's own share."),
            _ => new(amount, [new(m1, 1_000_000m), new(m2, 1_000_000m)], null, "BUREAU-77", "Cooperative borrows; members' shares are attribution."),
        };
    }

    /// <summary>Raised by a credit officer, then FC maker recommends and FC checker approves through the engine.</summary>
    public async Task<ProgrammeApplicationDto> ApprovedAsync(Guid applicationId, string borrowerModel = "Cooperative")
    {
        var proposal = await ProposalAsync(borrowerModel);
        var raised = await Run(s => s.RaiseCreditApprovalAsync(applicationId, proposal, Credit, Name(Credit)));
        Assert.True(raised.IsSuccess, raised.Error);
        var recommended = await Run(s => s.DecideCreditAsync(applicationId, true, "Within policy.", FcMaker, Name(FcMaker)));
        Assert.True(recommended.IsSuccess, recommended.Error);
        var approved = await Run(s => s.DecideCreditAsync(applicationId, true, "Approved.", FcChecker, Name(FcChecker)));
        Assert.True(approved.IsSuccess, approved.Error);
        Assert.Equal("Approved", approved.Data!.Status);
        return approved.Data;
    }

    /// <summary>The booking request raised by the officer and approved by GM Finance.</summary>
    public async Task<ProgrammeBookingResultDto> BookingApprovedAsync(Guid mappingId)
    {
        var raised = await Book(b => b.RaiseBookingRequestAsync(mappingId, Officer, Name(Officer)));
        Assert.True(raised.IsSuccess, raised.Error);
        var decided = await Book(b => b.DecideBookingRequestAsync(mappingId, raised.Data!.BookingRequestId!.Value, true, null, Gm, Name(Gm)));
        Assert.True(decided.IsSuccess, decided.Error);
        return decided.Data!;
    }

    public async Task<IReadOnlyList<ProgrammeFacilityMapping>> MappingsAsync(Guid applicationId) =>
        await Read(db => new ProgrammeRepository(db).GetMappingsForApplicationAsync(applicationId));

    public async Task<List<CreditFacility>> FacilitiesAsync() =>
        await Read(async db => await db.CreditFacilities.Include(f => f.Attempts).AsSplitQuery().Where(f => f.Track == FacilityTrack.Cpf).ToListAsync());

    public async Task<List<ServicingPortalEvent>> PortalEventsAsync() =>
        await Read(async db => await db.ServicingPortalEvents.AsNoTracking().OrderBy(e => e.OccurredAt).ThenBy(e => e.FamilyVersion).ToListAsync());

    public int LoanCreates => Sim.Calls.Count(c => c.Method == "POST" && c.Path == "loans");
}
