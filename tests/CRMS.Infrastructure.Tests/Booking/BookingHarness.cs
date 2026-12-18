using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Namp;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Services;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using R = CRMS.Domain.Constants.Roles;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// The booking work end to end (CRMS-LR-003): an RH-SHF case at disbursement over the in-memory database, every
/// call through its handler on a fresh context of the same database (as each Blazor action and each API call
/// does), the approval engine for real, and the CRMS's real FineractDirectService against the core banking
/// simulator. Nothing reaches the sandbox.
/// </summary>
internal sealed class BookingHarness
{
    public static readonly Guid Officer = Guid.NewGuid();
    public static readonly Guid Officer2 = Guid.NewGuid();
    public static readonly Guid Gm = Guid.NewGuid();
    public static readonly Guid Gm2 = Guid.NewGuid();
    public static readonly Guid Admin = Guid.NewGuid();
    public static readonly Guid FcChecker = Guid.NewGuid();
    public static readonly Guid FcMaker = Guid.NewGuid();
    public static readonly Guid LoanOfficer = Guid.NewGuid();
    public static readonly Guid DeployOfficer = Guid.NewGuid();
    public const int CbsProductId = 77;
    public const string Account = "0123456789";

    private readonly DbContextOptions<CRMSDbContext> _options;
    public TestClock Clock { get; } = new(new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc));
    public ProgrammeSwitches Switches { get; } = new();
    public CoreBankingSimulator Sim { get; } = new();
    public SimClient Client { get; }
    public Dictionary<Guid, string[]> Roles { get; } = new()
    {
        [Officer] = [R.DisbursementOfficer],
        [Officer2] = [R.DisbursementOfficer],
        [Gm] = [R.GMFinance],
        [Gm2] = [R.GMFinance],
        // An administrator holds every non-approval role an administrator usually has, and still no booking role.
        [Admin] = [R.SystemAdmin, R.RiskManager],
        [FcChecker] = [R.FinancialControlChecker],
        [FcMaker] = [R.FinancialControlMaker],
        [LoanOfficer] = [R.LoanOfficer],
        [DeployOfficer] = [R.DeploymentOfficer],
    };

    public Guid ProfileId { get; set; }
    public string CaseReference { get; set; } = string.Empty;
    public string FacilityReference => $"{CaseReference}-C1";

    public BookingHarness(string name)
    {
        _options = new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase($"Booking_{name}_{Guid.NewGuid()}").Options;
        // The booking handler dates the disbursement by the real clock (DateTime.UtcNow), so core banking's
        // "today" must never be earlier than the machine's, or every booking after 2026-12-07 is refused as
        // disbursed in the future. Tests that move the clock forward still move core banking with it.
        Sim.UtcNow = () => Clock.Now > DateTime.UtcNow ? Clock.Now : DateTime.UtcNow;
        Sim.AddLoanProduct(new SimLoanProduct(CbsProductId, "RH-SHF Dry Season", "RHSHF", 12.5m, 1, 9, false, false, "NGN") { MultiDisburse = true });
        Client = Sim.AddClient("Alliedsoft Limited", externalId: "22200000042");
        Sim.AddSavingsAccount(Client.Id, Account, 0m);
        Switches.On[FinancialSwitchNames.ApprovalEngineEnabled] = null;
    }

    public CRMSDbContext Ctx() => new(_options);

    public void On(params string[] names)
    {
        foreach (var n in names) Switches.On[n] = null;
    }

    public void Off(string name) => Switches.On.Remove(name);

    public static string Name(Guid id) =>
        id == Officer ? "Dayo Disbursement" : id == Officer2 ? "Dupe Disbursement" : id == Gm ? "Gbenga GM Finance" : id == Gm2 ? "Grace GM Finance"
        : id == Admin ? "Ade Admin" : id == FcChecker ? "Funmi FC Checker" : id == FcMaker ? "Femi FC Maker" : "Someone";

    public IRoleRepository RoleRepo()
    {
        var mock = new Mock<IRoleRepository>();
        mock.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => (IReadOnlyList<ApplicationRole>)(Roles.TryGetValue(id, out var names) ? names : [])
                .Select(n => ApplicationRole.Create(n, n, RoleType.System)).ToList());
        return mock.Object;
    }

    /// <summary>An RH-SHF case at disbursement with an accepted offer, its product linked to core banking product 77.</summary>
    public async Task SeedAsync(decimal? approvedBelowEop = null)
    {
        await using var db = Ctx();
        await ServicingControlsSeeder.SeedAsync(db, NullLogger.Instance, clock: Clock);
        await ApprovalMatrixSeeder.SeedAsync(db, NullLogger.Instance, clock: Clock);
        var profile = approvedBelowEop is { } below ? RhshfBelowEop(below) : FacilityTestCases.RhshfAtDisbursement(Account);
        db.RhshfCreditProfiles.Add(profile);
        db.RhshfOffers.Add(FacilityTestCases.AcceptedOffer(profile));
        db.LoanProducts.Add(FacilityTestCases.RhshfProduct(CbsProductId));
        await db.SaveChangesAsync();
        ProfileId = profile.Id;
        CaseReference = profile.Reference;
    }

    /// <summary>The same case, ratified for less than its EOP total (BK-01), as a loan recommendation allows.</summary>
    public static RhshfCreditProfile RhshfBelowEop(decimal approved)
    {
        var p = FacilityTestCases.RhshfAtDisbursement(Account);
        FacilityTestCases.Set(p, nameof(RhshfCreditProfile.ApprovedAmount), approved);
        return p;
    }

    // ── Builders, one context each ───────────────────────────────────────────────────────────

    public IServicingPolicy Policy(CRMSDbContext db) => new ServicingPolicyService(new ServicingPolicyRepository(db), NullLogger<ServicingPolicyService>.Instance);
    public IApprovalRouting Routing(CRMSDbContext db) => new ApprovalRouting(new ApprovalRepository(db), Policy(db), Clock);
    public IApprovalAuthorityReader Authority(CRMSDbContext db) => new ApprovalAuthorityReader(RoleRepo(), new ApprovalRepository(db), Routing(db));
    public IApprovalGate ApprovalGate(CRMSDbContext db) => new ApprovalGate(new ApprovalRepository(db), Switches, new LoanServicingRepository(db), Clock);
    public FineractDirectService Cbs() => Sim.CreateFineractDirectService();

    public GetFacilityBookingReadinessHandler Readiness(CRMSDbContext db) => new(
        new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db), new NampApplicationRepository(db),
        new LoanApplicationRepository(db), new LoanProductRepository(db), new CreditFacilityRepository(db), Switches);

    public IFacilityBookingEvents Events(CRMSDbContext db) => new FacilityBookingEvents(
        new ServicingPortalEventWriter(new LoanServicingRepository(db), new RhshfCallbackAttemptRepository(db)), Switches, db,
        NullLogger<FacilityBookingEvents>.Instance);

    public FacilityCaseOrigins Origins(CRMSDbContext db) => new(new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db),
        new NampApplicationRepository(db), new LoanApplicationRepository(db), new LoanProductRepository(db), new OfferLetterRepository(db));

    public FacilityBookingGate Gate(CRMSDbContext db) => new(new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db), Switches,
        RoleRepo(), Readiness(db), ApprovalGate(db), new ApprovalRepository(db), NullLogger<FacilityBookingGate>.Instance, Events(db), Origins(db));

    public FacilityBookingRecorder Recorder(CRMSDbContext db, IFineractDirectService cbs) => new(new CreditFacilityRepository(db), db,
        NullLogger<FacilityBookingRecorder>.Instance, null, cbs, Switches, new FacilityBookingRequestRepository(db), Events(db));

    public CreateApprovalRequestHandler CreateApproval(CRMSDbContext db) =>
        new(new ApprovalRepository(db), new CreditFacilityRepository(db), Routing(db), Switches, Clock);
    public SubmitApprovalRequestHandler SubmitApproval(CRMSDbContext db) => new(new ApprovalRepository(db), Routing(db), Switches, Clock);
    public DecideApprovalHandler DecideApproval(CRMSDbContext db) => new(new ApprovalRepository(db), Routing(db), Authority(db), Switches, Clock);

    // ── Steps ────────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<FacilityBookingRequestDto>> RaiseAsync(Guid? by = null, decimal? amount = null, string? key = null,
        FacilityDrawdownBasis basis = FacilityDrawdownBasis.FullAtBooking, FacilityTrack track = FacilityTrack.Rhshf, Guid? source = null)
    {
        await using var db = Ctx();
        var who = by ?? Officer;
        return await new RaiseFacilityBookingRequestHandler(Origins(db), new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db),
                Readiness(db), CreateApproval(db), SubmitApproval(db), Switches, RoleRepo(), db, Events(db), Clock)
            .Handle(new RaiseFacilityBookingRequestCommand(track, source ?? ProfileId, who, Name(who), amount, DrawdownBasis: basis,
                IdempotencyKey: key, CorrelationId: "corr-booking-1"));
    }

    public async Task<ApplicationResult<FacilityBookingRequestDto>> DecideAsync(Guid requestId, bool approve, Guid? by = null, string? reason = null)
    {
        await using var db = Ctx();
        var who = by ?? Gm;
        return await new DecideFacilityBookingRequestHandler(new FacilityBookingRequestRepository(db), new CreditFacilityRepository(db),
                new ApprovalRepository(db), DecideApproval(db), Readiness(db), Switches, Events(db), Clock)
            .Handle(new DecideFacilityBookingRequestCommand(requestId, approve, reason ?? (approve ? null : "Not now."), who, Name(who)));
    }

    public async Task<ApplicationResult<FacilityBookingRequestDto>> CancelAsync(Guid requestId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? Officer;
        return await new CancelFacilityBookingRequestHandler(new FacilityBookingRequestRepository(db),
                new CancelApprovalRequestHandler(new ApprovalRepository(db), Switches, Clock), new ApprovalRepository(db), Clock)
            .Handle(new CancelFacilityBookingRequestCommand(requestId, "Withdrawn by the maker.", who, Name(who)));
    }

    /// <summary>The RH-SHF Book button, with the gate wired in.</summary>
    public async Task<ApplicationResult> BookAsync(Guid? by = null, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        var service = cbs ?? Cbs();
        return await new BookRhshfDisbursementHandler(new RhshfCreditProfileRepository(db), new LoanProductRepository(db), service, db,
                new RhshfOfferRepository(db), new RhshfDisbursementLookup(db), Switches, Recorder(db, service), null, Gate(db))
            .Handle(new BookRhshfDisbursementCommand(CaseReference, by ?? Officer));
    }

    public async Task<ApplicationResult<FacilityBookingResolutionDto>> ResolveAsync(Guid facilityId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? Officer;
        return await new ResolveFacilityBookingHandler(new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db), Cbs(), Switches, db,
                NullLogger<ResolveFacilityBookingHandler>.Instance, Events(db))
            .Handle(new ResolveFacilityBookingCommand(facilityId, who, Name(who)));
    }

    public async Task<CreditFacility?> FacilityAsync()
    {
        await using var db = Ctx();
        return await new CreditFacilityRepository(db).GetBySourceAsync(FacilityTrack.Rhshf, ProfileId, 1);
    }

    public async Task<FacilityBookingRequest?> RequestAsync(Guid id)
    {
        await using var db = Ctx();
        return await new FacilityBookingRequestRepository(db).GetByIdAsync(id);
    }

    public async Task<RhshfCreditProfile> ProfileAsync()
    {
        await using var db = Ctx();
        return (await new RhshfCreditProfileRepository(db).GetByIdAsync(ProfileId))!;
    }

    public async Task<ApprovalRequest?> ApprovalAsync(Guid id)
    {
        await using var db = Ctx();
        return await new ApprovalRepository(db).ReadRequestAsync(id);
    }

    public async Task<List<ServicingPortalEvent>> PortalEventsAsync()
    {
        await using var db = Ctx();
        return await db.ServicingPortalEvents.AsNoTracking().OrderBy(e => e.OccurredAt).ToListAsync();
    }

    public int LoanCreates => Sim.Calls.Count(c => c.Method == "POST" && c.Path == "loans");

    /// <summary>Raise as the officer and approve as GM Finance: what every booking test starts from.</summary>
    public async Task<FacilityBookingRequestDto> ApprovedRequestAsync(decimal? amount = null, FacilityDrawdownBasis basis = FacilityDrawdownBasis.FullAtBooking)
    {
        var raised = await RaiseAsync(amount: amount, basis: basis);
        Assert.True(raised.IsSuccess, raised.Error);
        var approved = await DecideAsync(raised.Data!.Id, approve: true);
        Assert.True(approved.IsSuccess, approved.Error);
        Assert.Equal(FacilityBookingRequestStatus.Approved, approved.Data!.Status);
        return approved.Data;
    }
}
