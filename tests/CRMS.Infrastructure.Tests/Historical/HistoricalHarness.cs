using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Historical;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Services;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Booking;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using R = CRMS.Domain.Constants.Roles;

namespace CRMS.Infrastructure.Tests.Historical;

/// <summary>
/// CRMS-LR-015 end to end over one in-memory database: an RH-SHF case whose customer core banking (the simulator) already
/// holds a Wet Season loan for, every step through its handler on a fresh context as each request is, the approval engine for
/// real, and the CRMS's real FineractDirectService against the simulator. The clock is fixed (2026-12-07 09:00 UTC) and the
/// cutover is 2026-11-30, so nothing depends on the real date. Nothing reaches the sandbox.
/// </summary>
internal sealed class HistoricalHarness
{
    public static readonly Guid Preparer = BookingHarness.Officer;
    public static readonly Guid IcMaker = Guid.NewGuid();
    public static readonly Guid IcChecker = Guid.NewGuid();
    public static readonly Guid FcMaker = BookingHarness.FcMaker;
    public static readonly Guid FcChecker = BookingHarness.FcChecker;
    public static readonly Guid Risk = Guid.NewGuid();
    public static readonly DateOnly Cutover = new(2026, 11, 30);
    public static readonly DateOnly Disbursed = new(2026, 6, 1);
    public const decimal Principal = 30_000_000m;

    public BookingHarness B { get; }
    public CoreBankingSimulator Sim => B.Sim;
    public ProgrammeSwitches Switches => B.Switches;
    public TestClock Clock => B.Clock;
    public ServicingReadBackSettings Settings { get; } = new() { GrainOffsetPaymentTypeId = SimPaymentType.GmpOffset.Id };
    public MemoryFileStorage Files { get; } = new();

    private HistoricalHarness(BookingHarness b) => B = b;

    public static async Task<HistoricalHarness> StartAsync(string name, bool switchOn = true, DateOnly? cutover = null, bool setCutover = true)
    {
        var b = new BookingHarness(name);
        await b.SeedAsync();
        b.Roles[IcMaker] = [R.InternalControlMaker];
        b.Roles[IcChecker] = [R.InternalControlChecker];
        b.Roles[Risk] = [R.RiskManager];
        var h = new HistoricalHarness(b);
        if (switchOn)
            b.On(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled);
        if (setCutover)
            await h.SetCutoverAsync(cutover ?? Cutover);
        return h;
    }

    public CRMSDbContext Ctx() => B.Ctx();
    public Guid ProfileId => B.ProfileId;

    public static string Name(Guid id) =>
        id == IcMaker ? "Ifeoma IC Maker" : id == IcChecker ? "Idris IC Checker" : BookingHarness.Name(id);

    /// <summary>The cutover date, set as the bank sets it: proposed by one person, approved by another (H1).</summary>
    public async Task SetCutoverAsync(DateOnly cutover)
    {
        await using var db = Ctx();
        var repo = new ServicingPolicyRepository(db);
        var audit = new AuditService(new AuditLogRepository(db), new DataAccessLogRepository(db), db);
        var proposed = await new ProposeServicingPolicyChangeHandler(repo, B.RoleRepo(), audit)
            .Handle(new ProposeServicingPolicyChangeCommand(ServicingPolicyKeys.HistoricalCutoverDate, $"\"{cutover:yyyy-MM-dd}\"",
                DateTime.UtcNow.AddMinutes(-1), "BOA cutover decision", BookingHarness.Admin, "Ade Admin"));
        Assert.True(proposed.IsSuccess, proposed.Error);
        var approved = await new ApproveServicingPolicyVersionHandler(repo, B.RoleRepo(), audit)
            .Handle(new ApproveServicingPolicyVersionCommand(proposed.Data, Risk, "Remi Risk"));
        Assert.True(approved.IsSuccess, approved.Error);
    }

    // ── Core banking (the simulator) ─────────────────────────────────────────────────────────

    /// <summary>A Wet Season loan core banking holds for the case's customer: monthly over nine months from 1 June 2026, so five
    /// instalments fall due on or before the cutover.</summary>
    public SimLoan WetSeasonLoan(decimal principal = Principal, string externalId = "WET-2026-0042", long? clientId = null)
    {
        var loan = Sim.CreateLoan(clientId ?? B.Client.Id, BookingHarness.CbsProductId, principal, 9, 1, 12.5m, Disbursed, Disbursed, externalId, null, false).Value!;
        Sim.Approve(loan.Id, Disbursed, null);
        Sim.Disburse(loan.Id, Disbursed, null, toSavings: false);
        return loan;
    }

    public SimTransaction Repay(long loanId, DateOnly on, decimal amount, string? externalId = null, SimPaymentType? type = null) =>
        Sim.Repay(loanId, on, amount, externalId, paymentType: type ?? SimPaymentType.Cash).Value!;

    public int CbsWrites => Sim.Calls.Count(c => c.Method == "POST");

    // ── Wiring, one context each ─────────────────────────────────────────────────────────────

    public HistoricalOnboardingRepository Repo(CRMSDbContext db) => new(db);
    public HistoricalOnboardingService Svc(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(Repo(db), new LoanServicingRepository(db), cbs ?? B.Cbs(), B.Policy(db), Settings, Clock);
    public ServicingPortalEventWriter Portal(CRMSDbContext db) => new(new LoanServicingRepository(db), new RhshfCallbackAttemptRepository(db));
    public LoanServicingSync Sync(CRMSDbContext db, IFineractDirectService? cbs = null) => new(cbs ?? B.Cbs(), new LoanServicingRepository(db), Portal(db),
        Switches, db, Settings, NullLogger<LoanServicingSync>.Instance, () => Clock.Now);

    // ── Steps ────────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<List<HistoricalOnboardingSummaryDto>>> DiscoverAsync(Guid? source = null, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? Preparer;
        return await new DiscoverHistoricalFacilitiesHandler(Repo(db), Svc(db), B.Origins(db), B.Cbs(), new CreditFacilityRepository(db), Switches, B.RoleRepo())
            .Handle(new DiscoverHistoricalFacilitiesCommand(FacilityTrack.Rhshf, source ?? ProfileId, null, who, Name(who)));
    }

    public async Task<HistoricalOnboardingSummaryDto> DiscoveredAsync(Guid? source = null)
    {
        var r = await DiscoverAsync(source);
        Assert.True(r.IsSuccess, r.Error);
        return Assert.Single(r.Data!);
    }

    public async Task<ApplicationResult<HistoricalOnboardingSummaryDto>> DiscoverLoanAsync(long loanId)
    {
        await using var db = Ctx();
        return await new DiscoverHistoricalLoanHandler(Repo(db), Svc(db), B.Cbs(), new CreditFacilityRepository(db), Switches, B.RoleRepo())
            .Handle(new DiscoverHistoricalLoanCommand(loanId, Preparer, Name(Preparer)));
    }

    public async Task<ApplicationResult<HistoricalOnboardingSummaryDto>> AssignAsync(Guid onboardingId, Guid? source = null)
    {
        await using var db = Ctx();
        return await new AssignHistoricalLoanToCaseHandler(Repo(db), Svc(db), B.Origins(db), B.Cbs(), new CreditFacilityRepository(db), Switches, B.RoleRepo())
            .Handle(new AssignHistoricalLoanToCaseCommand(onboardingId, FacilityTrack.Rhshf, source ?? ProfileId, null,
                "The Wet Season loan of this FAC, confirmed with the branch.", Preparer, Name(Preparer)));
    }

    public async Task<ApplicationResult<HistoricalOnboardingDetailDto>> ReconstructAsync(Guid onboardingId, Guid? by = null, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        var who = by ?? Preparer;
        return await new ReconstructHistoricalOpeningBalanceHandler(Repo(db), Svc(db, cbs), new CreditFacilityRepository(db), Switches, B.RoleRepo())
            .Handle(new ReconstructHistoricalOpeningBalanceCommand(onboardingId, who, Name(who)));
    }

    public async Task<HistoricalOnboardingDetailDto> ReconstructedAsync(Guid onboardingId)
    {
        var r = await ReconstructAsync(onboardingId);
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    public async Task<ApplicationResult<OpeningBalanceCertificationDto>> SubmitAsync(Guid onboardingId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? Preparer;
        return await new SubmitOpeningBalanceCertificationHandler(Repo(db), Svc(db), new CreditFacilityRepository(db), B.Origins(db), B.CreateApproval(db),
                B.SubmitApproval(db), Switches, B.RoleRepo(), db)
            .Handle(new SubmitOpeningBalanceCertificationCommand(onboardingId, who, Name(who)));
    }

    public async Task<ApplicationResult<OpeningBalanceCertificationDto>> DecideAsync(Guid certificationId, Guid by, bool approve = true, string? reason = null)
    {
        await using var db = Ctx();
        return await new DecideOpeningBalanceCertificationHandler(Repo(db), Svc(db), new ApprovalRepository(db), B.DecideApproval(db), Switches)
            .Handle(new DecideOpeningBalanceCertificationCommand(certificationId, approve, reason ?? (approve ? null : "The figures need another look."), by, Name(by)));
    }

    /// <summary>IC maker, IC checker, FC maker and FC checker, four different people, in order.</summary>
    public async Task<OpeningBalanceCertificationDto> CertifyAsync(Guid onboardingId)
    {
        var submitted = await SubmitAsync(onboardingId);
        Assert.True(submitted.IsSuccess, submitted.Error);
        OpeningBalanceCertificationDto last = submitted.Data!;
        foreach (var who in new[] { IcMaker, IcChecker, FcMaker, FcChecker })
        {
            var r = await DecideAsync(last.Id, who);
            Assert.True(r.IsSuccess, r.Error);
            last = r.Data!;
        }
        Assert.Equal(nameof(OpeningBalanceCertificationStatus.Certified), last.Status);
        return last;
    }

    public async Task<ApplicationResult<HistoricalActivationResultDto>> ActivateAsync(Guid onboardingId, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        var service = cbs ?? B.Cbs();
        return await new ActivateHistoricalFacilityHandler(Repo(db), Svc(db, service), new CreditFacilityRepository(db), new ApprovalRepository(db),
                B.ApprovalGate(db), Sync(db, service), new LoanServicingRepository(db), Portal(db), Switches, B.RoleRepo(), db,
                NullLogger<ActivateHistoricalFacilityHandler>.Instance)
            .Handle(new ActivateHistoricalFacilityCommand(onboardingId, Preparer, Name(Preparer)));
    }

    public async Task<HistoricalActivationResultDto> ActivatedAsync(Guid onboardingId)
    {
        var r = await ActivateAsync(onboardingId);
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    /// <summary>Discover, reconstruct, certify and activate the case's one loan.</summary>
    public async Task<(HistoricalOnboardingSummaryDto Onboarding, HistoricalActivationResultDto Activation)> OnboardAsync()
    {
        var o = await DiscoveredAsync();
        var d = await ReconstructedAsync(o.Id);
        Assert.Equal(nameof(HistoricalOnboardingStatus.ReadyForCertification), d.Onboarding.Status);
        await CertifyAsync(o.Id);
        return (o, await ActivatedAsync(o.Id));
    }

    public async Task<ApplicationResult<List<HistoricalExceptionDto>>> CheckAfterAsync(Guid onboardingId)
    {
        await using var db = Ctx();
        return await new CheckHistoricalFacilityAfterActivationHandler(Repo(db), Svc(db), B.Cbs(), Switches)
            .Handle(new CheckHistoricalFacilityAfterActivationCommand(onboardingId, Preparer, Name(Preparer)));
    }

    public async Task<ApplicationResult<HistoricalEvidencePackResultDto>> ReceivePackAsync(HistoricalEvidencePackInput pack, string? bodySha = null)
    {
        await using var db = Ctx();
        return await new ReceiveHistoricalEvidencePackHandler(Repo(db), Svc(db), Switches, Files)
            .Handle(new ReceiveHistoricalEvidencePackCommand(pack, bodySha ?? HistoricalHashing.Sha256(System.Text.Json.JsonSerializer.Serialize(pack)),
                "API", "rhshf-portal"));
    }

    public async Task<ApplicationResult<string>> AttachFileAsync(string packId, string recordId, byte[] content)
    {
        await using var db = Ctx();
        return await new AttachHistoricalEvidenceFileHandler(Repo(db), Switches, Files)
            .Handle(new AttachHistoricalEvidenceFileCommand(HistoricalSources.RhshfPortal, packId, recordId, content, "evidence.pdf", "application/pdf", "rhshf-portal"));
    }

    public async Task<HistoricalOnboardingDetailDto> DetailAsync(Guid onboardingId)
    {
        await using var db = Ctx();
        var r = await new GetHistoricalOnboardingHandler(Repo(db)).Handle(new GetHistoricalOnboardingQuery(onboardingId));
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    public async Task<List<HistoricalAuditDto>> AuditAsync(Guid onboardingId)
    {
        await using var db = Ctx();
        return (await new GetHistoricalOnboardingAuditHandler(Repo(db)).Handle(new GetHistoricalOnboardingAuditQuery(onboardingId))).Data!;
    }

    public async Task<List<PortalHistoricalOpeningDto>> PortalOpeningsAsync(string facId)
    {
        await using var db = Ctx();
        var r = await new GetPortalHistoricalOpeningsHandler(Repo(db), Switches).Handle(new GetPortalHistoricalOpeningsQuery(facId, null));
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    public async Task<PortalServicingResult<PortalBalanceDto>> PortalBalanceAsync(string caseReference, string facId)
    {
        await using var db = Ctx();
        return await new GetPortalBalanceHandler(new PortalFacilityResolver(new CreditFacilityRepository(db), Switches), new LoanServicingRepository(db),
            B.Policy(db), () => Clock.Now).Handle(new GetPortalBalanceQuery(new PortalServicingRequest(caseReference, facId)));
    }

    public async Task ReadBackAsync(Guid facilityId)
    {
        await using var db = Ctx();
        var f = (await new CreditFacilityRepository(db).GetByIdAsync(facilityId))!;
        await Sync(db).SyncAsync(f, new ServicingSyncContext(null, "corr-readback", Reconcile: true));
    }

    public async Task<CreditFacility?> FacilityAsync() => await B.FacilityAsync();

    public async Task<HistoricalFacilityOnboarding> OnboardingAsync(Guid id)
    {
        await using var db = Ctx();
        return (await db.HistoricalFacilityOnboardings.AsNoTracking().FirstAsync(o => o.Id == id));
    }

    public async Task<List<ServicingReconciliationException>> ExceptionsAsync(Guid onboardingId)
    {
        await using var db = Ctx();
        return (await Repo(db).GetExceptionsAsync(onboardingId)).ToList();
    }

    public async Task<string> FacIdAsync(Guid? source = null)
    {
        await using var db = Ctx();
        return (await db.RhshfCreditProfiles.AsNoTracking().FirstAsync(p => p.Id == (source ?? ProfileId))).FacId.ToString();
    }

    /// <summary>A second FAC's case, with its own BOA account and core banking client, for the cross-FAC tests.</summary>
    public async Task<(Guid ProfileId, string FacId, SimClient Client)> SecondCaseAsync(string account = "0987654321")
    {
        var client = Sim.AddClient("Second FAC Limited", externalId: "22200000099");
        Sim.AddSavingsAccount(client.Id, account, 0m);
        await using var db = Ctx();
        var profile = FacilityTestCases.RhshfAtDisbursement(account);
        db.RhshfCreditProfiles.Add(profile);
        db.RhshfOffers.Add(FacilityTestCases.AcceptedOffer(profile));
        await db.SaveChangesAsync();
        return (profile.Id, profile.FacId.ToString(), client);
    }

    // ── Evidence packs ───────────────────────────────────────────────────────────────────────

    public static string Sha(string text) => HistoricalHashing.Sha256(text);

    public static HistoricalEvidenceRecordInput Record(string id, string type, decimal amount, DateOnly? date = null, string? cbsRef = null,
        string? classification = null, bool afterCutover = false, string? facId = null, string? season = null, string? programme = null,
        string? purpose = null) =>
        new(id, type, amount, "NGN", date ?? new DateOnly(2026, 6, 1), cbsRef, "Portal Maker", "Portal Checker", Sha($"evidence {id}"),
            classification, afterCutover, facId, programme, season, "EOP-2026-001", null, purpose);

    public static HistoricalEvidencePackInput Pack(string packId, string facId, IReadOnlyList<HistoricalEvidenceRecordInput> records,
        string season = "2026-DRY", string programme = "RH-SHF-DRY-2026") =>
        new(HistoricalSources.RhshfPortal, packId, facId, programme, season, new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc),
            HistoricalHashing.PackHash(records.Select(r => (r.SourceRecordId, r.RecordType, r.Amount, r.Date!.Value, r.CbsReference, r.EvidenceHash))), records);
}
