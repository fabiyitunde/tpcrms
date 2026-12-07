using CRMS.Application.Commodity;
using CRMS.Application.Common;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Mixed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Commodity;

/// <summary>The LR-007 allocation register as a test sets it up: allocations by id, and the tonnes claimed per receipt.</summary>
internal sealed class FakeGrainAllocations : IGrainAllocationLookup
{
    public bool Wired { get; set; } = true;
    public Dictionary<Guid, GrainAllocationView> Allocations { get; } = [];
    public Dictionary<string, decimal> Claimed { get; } = [];

    public Task<GrainAllocationView?> FindAsync(Guid grainAllocationId, CancellationToken ct = default) =>
        Task.FromResult(Allocations.TryGetValue(grainAllocationId, out var a) ? a : null);

    public Task<decimal> ClaimedTonnesAsync(string exchangeOperator, string receiptNumber, CancellationToken ct = default) =>
        Task.FromResult(Claimed.TryGetValue(CommodityMath.ReceiptKey(exchangeOperator, receiptNumber), out var t) ? t : 0m);
}

/// <summary>An exchange interface a test scripts: it answers what <see cref="Next"/> says, or does not answer at all.</summary>
internal sealed class ScriptedExchange(string code) : IExchangeReceiptVerifier
{
    public string ExchangeCode => code;
    public ExchangeCapabilities Capabilities => ExchangeCapabilities.ReceiptVerification | ExchangeCapabilities.HolderVerification
                                                | ExchangeCapabilities.EncumbranceCheck | ExchangeCapabilities.QuantityAndGrade;
    public ExchangeReceiptAnswer? Next { get; set; }
    public bool Hang { get; set; }
    public int Calls { get; private set; }

    public async Task<ExchangeReceiptAnswer> VerifyAsync(ExchangeReceiptQuery query, CancellationToken ct = default)
    {
        Calls++;
        if (Hang) await Task.Delay(Timeout.Infinite, ct);
        return Next ?? throw new InvalidOperationException("The test did not script an answer.");
    }
}

/// <summary>
/// CRMS-LR-008 end to end over one in-memory database: the receipt, price, valuation and pledge handlers as the host wires
/// them, each call on a fresh context as each request is, on top of the mixed-repayment harness (a booked RH-SHF loan of
/// FAC-1 in the core banking simulator, the approval engine's users and roles, the reservation). Nothing reaches the sandbox.
/// </summary>
internal sealed class EwrHarness
{
    public const string Exchange = "AFEX";
    public const string Fac = MixedHarness.Borrower;
    public static readonly Guid IcMaker = ApprovalHarness.IcMaker;
    public static readonly Guid IcChecker = ApprovalHarness.IcChecker;
    public static readonly Guid FcMaker = ApprovalHarness.FcMaker;
    public static readonly Guid FcChecker = ApprovalHarness.FcChecker;

    public MixedHarness M { get; }
    public TestClock Clock => M.Clock;
    public ProgrammeSwitches Switches => M.Switches;
    public FakeGrainAllocations Allocations { get; } = new();
    public ScriptedExchange Afex { get; } = new(Exchange);
    public CommoditySettings Settings { get; } = new() { ExchangeTimeoutSeconds = 1 };
    public DateOnly Today => DateOnly.FromDateTime(Clock.Now);

    private EwrHarness(MixedHarness m) => M = m;

    /// <summary>The e-WR side on a loan another harness already set up (the grain posting tests, CRMS-LR-009), reading
    /// the real LR-007 allocation register instead of the fake one.</summary>
    public static EwrHarness On(MixedHarness m, bool switchesOn = true)
    {
        var h = new EwrHarness(m) { RealLookup = db => new GrainAllocationRegisterLookup(new GrainAllocationRepository(db)) };
        if (switchesOn)
        {
            h.Switches.On[FinancialSwitchNames.CommodityReceiptVerificationEnabled] = null;
            h.Switches.On[FinancialSwitchNames.CommodityValuationEnabled] = null;
            h.Switches.On[FinancialSwitchNames.WarehouseReceiptPledgesEnabled] = null;
        }
        return h;
    }

    /// <summary>When set, the allocation register the handlers read; otherwise <see cref="Allocations"/>.</summary>
    public Func<CRMSDbContext, IGrainAllocationLookup>? RealLookup { get; init; }

    private IGrainAllocationLookup Lookup(CRMSDbContext db) => RealLookup?.Invoke(db) ?? Allocations;

    public static async Task<EwrHarness> StartAsync(bool switchesOn = true, Func<CRMSDbContext>? make = null)
    {
        var h = new EwrHarness(await MixedHarness.StartAsync(make: make));
        if (switchesOn)
        {
            h.Switches.On[FinancialSwitchNames.CommodityReceiptVerificationEnabled] = null;
            h.Switches.On[FinancialSwitchNames.CommodityValuationEnabled] = null;
            h.Switches.On[FinancialSwitchNames.WarehouseReceiptPledgesEnabled] = null;
        }
        return h;
    }

    public CRMSDbContext Ctx() => M.Ctx();

    // ── Wiring, one context each ────────────────────────────────────────────────────────────────

    public CommodityRepository Repo(CRMSDbContext db) => new(db);
    public CommodityExceptionWriter Exceptions(CRMSDbContext db) => new(new LoanServicingRepository(db));
    private Domain.Interfaces.IRoleRepository Roles() => M.Approvals.RoleRepo();
    private Application.Servicing.IServicingPolicy Policy(CRMSDbContext db) => M.Approvals.Policy(db);

    public async Task<ApplicationResult<WarehouseReceiptDto>> RegisterAsync(string number, decimal declared = 30m, string owner = Fac,
        string commodity = "MAIZE", string grade = "A", string? batch = "GMP-B-1", string? warehouse = null, Guid? by = null)
    {
        await using var db = Ctx();
        return await new RegisterWarehouseReceiptHandler(Repo(db), Roles(), Switches, Exceptions(db), Clock)
            .Handle(new RegisterWarehouseReceiptCommand(Exchange, number, "RHSHF", batch, owner, $"{owner} Aggregation Centre", commodity, grade,
                declared, warehouse, null, by ?? IcMaker, ApprovalHarness.Name(by ?? IcMaker)));
    }

    public static ReceiptFacts Facts(decimal accepted = 30m, ReceiptRegistryStatus registry = ReceiptRegistryStatus.Active,
        ReceiptOwnershipStatus owner = ReceiptOwnershipStatus.Confirmed, ReceiptEncumbranceStatus enc = ReceiptEncumbranceStatus.Clear,
        string commodity = "MAIZE", string grade = "A", string? warehouse = null, DateOnly? expiry = null, decimal? delivered = null) =>
        new(registry, owner, enc, commodity, grade, warehouse, accepted, new DateOnly(2026, 11, 30), expiry, delivered, "EXT-REF");

    public static byte[] Evidence(string text = "warehouse receipt scan") => System.Text.Encoding.UTF8.GetBytes(text);

    public async Task<ApplicationResult<WarehouseReceiptDto>> RecordAsync(Guid receiptId, ReceiptFacts f, Guid? by = null, byte[]? evidence = null)
    {
        await using var db = Ctx();
        var who = by ?? IcMaker;
        return await new RecordManualReceiptVerificationHandler(Repo(db), Roles(), Switches, M.Approvals.Storage, Settings, Clock)
            .Handle(new RecordManualReceiptVerificationCommand(receiptId, f.RegistryStatus, f.Ownership, f.Encumbrance, f.Commodity, f.Grade,
                f.WarehouseCode, f.AcceptedTonnes, f.DeliveredTonnes, f.IssueDate, f.ExpiryDate, f.ExternalReference, "scan.pdf", "application/pdf",
                evidence ?? Evidence(), who, ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> DecideManualAsync(Guid receiptId, bool confirm = true, Guid? by = null, string? note = null)
    {
        await using var db = Ctx();
        var who = by ?? IcChecker;
        return await new DecideManualReceiptVerificationHandler(Repo(db), Roles(), Switches, Exceptions(db), Policy(db), Clock)
            .Handle(new DecideManualReceiptVerificationCommand(receiptId, confirm, note, null, who, ApprovalHarness.Name(who)));
    }

    /// <summary>Registered, recorded by the IC maker and confirmed by the IC checker.</summary>
    public async Task<WarehouseReceiptDto> VerifiedAsync(string number, decimal declared = 30m, decimal accepted = 30m, string grade = "A")
    {
        var r = await RegisterAsync(number, declared, grade: grade);
        Assert.True(r.IsSuccess, r.Error);
        var rec = await RecordAsync(r.Data!.Id, Facts(accepted, grade: grade));
        Assert.True(rec.IsSuccess, rec.Error);
        var ok = await DecideManualAsync(r.Data.Id);
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal(nameof(ReceiptVerificationStatus.Verified), ok.Data!.Status);
        return ok.Data;
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> VerifyWithExchangeAsync(Guid receiptId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? IcMaker;
        return await new VerifyReceiptWithExchangeHandler(Repo(db), Roles(), Switches, new ExchangeReceiptVerifiers([Afex, new ManualReceiptVerifier()]),
                Exceptions(db), Settings, Policy(db), NullLogger<VerifyReceiptWithExchangeHandler>.Instance, Clock)
            .Handle(new VerifyReceiptWithExchangeCommand(receiptId, who, ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> RequestReversalAsync(Guid receiptId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? IcMaker;
        return await new RequestReceiptReversalHandler(Repo(db), Roles(), Switches, Clock)
            .Handle(new RequestReceiptReversalCommand(receiptId, "The warehouse withdrew the receipt", who, ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> DecideReversalAsync(Guid receiptId, bool confirm = true, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? IcChecker;
        return await new DecideReceiptReversalHandler(Repo(db), Roles(), Switches, Clock)
            .Handle(new DecideReceiptReversalCommand(receiptId, confirm, confirm ? "Checked with the warehouse" : "Not so", null, who, ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<ReceiptNoticeResultDto>> NoticeAsync(string number, string eventId, long sequence,
        ReceiptRegistryStatus? registry = null, ReceiptEncumbranceStatus? enc = null, string source = Exchange)
    {
        await using var db = Ctx();
        return await new ApplyReceiptStatusNoticeHandler(Repo(db), Switches, Exceptions(db), Clock)
            .Handle(new ApplyReceiptStatusNoticeCommand(source, eventId, Exchange, number, sequence, Clock.Now, registry, enc, new string('a', 64)));
    }

    // ── Prices ──────────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<CommodityPriceDto>> ProposePriceAsync(CommodityRoute route, decimal price, string grade = "A",
        DateOnly? priceDate = null, DateOnly? from = null, DateOnly? to = null, Guid? by = null, string currency = "NGN")
    {
        await using var db = Ctx();
        var who = by ?? FcMaker;
        return await new ProposeCommodityPriceHandler(Repo(db), Roles(), Switches, Clock)
            .Handle(new ProposeCommodityPriceCommand("RHSHF", "MAIZE", grade, route, currency, price, "BOA pricing committee", "PC-2026-12",
                priceDate ?? Today.AddDays(-1), from ?? Today.AddDays(-1), to, "December GMP season prices", who, ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<CommodityPriceDto>> DecidePriceAsync(Guid id, bool approve = true, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? FcChecker;
        return await new DecideCommodityPriceHandler(Repo(db), Roles(), Switches, Clock)
            .Handle(new DecideCommodityPriceCommand(id, approve, approve ? null : "Not the committee's figure", null, who, ApprovalHarness.Name(who)));
    }

    public async Task<CommodityPriceDto> PriceAsync(CommodityRoute route, decimal price, string grade = "A", DateOnly? priceDate = null,
        DateOnly? from = null, DateOnly? to = null)
    {
        var p = await ProposePriceAsync(route, price, grade, priceDate, from, to);
        Assert.True(p.IsSuccess, p.Error);
        var a = await DecidePriceAsync(p.Data!.Id);
        Assert.True(a.IsSuccess, a.Error);
        return a.Data!;
    }

    // ── Valuations ──────────────────────────────────────────────────────────────────────────────

    /// <summary>An allocation LR-007 holds for the receipt: route, FAC, tonnes and (for an offset) the loan.</summary>
    public Guid Allocation(string receiptNumber, CommodityRoute? route, decimal tonnes, string fac = Fac, Guid? facilityId = null,
        string commodity = "MAIZE", string? portalId = null)
    {
        var id = Guid.NewGuid();
        Allocations.Allocations[id] = new GrainAllocationView(id, portalId ?? $"PA-{id.ToString("N")[..8]}", route, fac, Exchange, receiptNumber,
            commodity, tonnes, route == CommodityRoute.LoanOffset ? facilityId ?? M.FacilityId : facilityId);
        return id;
    }

    public async Task<ApplicationResult<CommodityValuationDto>> ValueAsync(Guid receiptId, Guid allocationId,
        IReadOnlyList<CommodityValuationItemInput>? lines = null, Guid? priceVersionId = null, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? FcMaker;
        return await new RequestCommodityValuationHandler(Repo(db), Lookup(db), new CreditFacilityRepository(db), Roles(), Switches, Policy(db),
                Exceptions(db), Clock)
            .Handle(new RequestCommodityValuationCommand(allocationId, receiptId, lines, priceVersionId, null, who, ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<CommodityValuationDto>> DecideValuationAsync(Guid valuationId, bool approve = true, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? FcChecker;
        return await new DecideCommodityValuationHandler(Repo(db), new CreditFacilityRepository(db), Roles(), Switches, Policy(db), Clock)
            .Handle(new DecideCommodityValuationCommand(valuationId, approve, approve ? null : "Wrong figures", null, who, ApprovalHarness.Name(who)));
    }

    public async Task<CommodityValuationDto> ApprovedValuationAsync(Guid receiptId, Guid allocationId, IReadOnlyList<CommodityValuationItemInput>? lines = null)
    {
        var v = await ValueAsync(receiptId, allocationId, lines);
        Assert.True(v.IsSuccess, v.Error);
        var a = await DecideValuationAsync(v.Data!.Id);
        Assert.True(a.IsSuccess, a.Error);
        return a.Data!;
    }

    public async Task<ApplicationResult<CommodityValuationDto>> RequestReleaseAsync(Guid valuationId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? FcMaker;
        return await new RequestValuationReleaseHandler(Repo(db), Roles(), Switches, Clock)
            .Handle(new RequestValuationReleaseCommand(valuationId, "The portal cancelled the allocation", who, ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<CommodityValuationDto>> DecideReleaseAsync(Guid valuationId, bool confirm = true, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? FcChecker;
        return await new DecideValuationReleaseHandler(Repo(db), Roles(), Switches, Clock)
            .Handle(new DecideValuationReleaseCommand(valuationId, confirm, null, who, ApprovalHarness.Name(who)));
    }

    public CommodityOffsetEvidence Evidence(CRMSDbContext db) => new(Repo(db), Switches, Policy(db), Exceptions(db), Clock);

    // ── Pledges ─────────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<ReceiptPledgeDto>> PledgeAsync(Guid receiptId, decimal tonnes, Guid? facilityId = null, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? IcMaker;
        return await new RequestReceiptPledgeHandler(Repo(db), new CreditFacilityRepository(db), Roles(), Switches, Policy(db), Lookup(db), Clock)
            .Handle(new RequestReceiptPledgeCommand(receiptId, facilityId ?? M.FacilityId, tonnes, "Security for the dry-season loan", who,
                ApprovalHarness.Name(who)));
    }

    private ReceiptPledgeDecisionHandler PledgeDecisions(CRMSDbContext db) => new(Repo(db), Roles(), Switches, Clock);

    public async Task<ApplicationResult<ReceiptPledgeDto>> DecidePledgeAsync(Guid pledgeId, bool approve = true, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? IcChecker;
        return await PledgeDecisions(db).Handle(new DecideReceiptPledgeCommand(pledgeId, approve, approve ? null : "Not acceptable security", null, who,
            ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<ReceiptPledgeDto>> RequestPledgeReleaseAsync(Guid pledgeId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? IcMaker;
        return await PledgeDecisions(db).Handle(new RequestPledgeReleaseCommand(pledgeId, "Loan repaid", who, ApprovalHarness.Name(who)));
    }

    public async Task<ApplicationResult<ReceiptPledgeDto>> DecidePledgeReleaseAsync(Guid pledgeId, bool confirm = true, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? IcChecker;
        return await PledgeDecisions(db).Handle(new DecidePledgeReleaseCommand(pledgeId, confirm, null, who, ApprovalHarness.Name(who)));
    }

    // ── Reads ───────────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<ReceiptEligibilityDto>> EligibilityAsync(string number, string? facId = Fac, Guid? staff = null)
    {
        await using var db = Ctx();
        return await new GetReceiptEligibilityHandler(Repo(db), Roles(), Switches, Policy(db), Clock)
            .Handle(new GetReceiptEligibilityQuery(Exchange, number, staff is null ? facId : null, staff));
    }

    public async Task<ApplicationResult<ReceiptHistoryDto>> HistoryAsync(Guid receiptId, Guid? by = null)
    {
        await using var db = Ctx();
        return await new GetReceiptHistoryHandler(Repo(db), Roles()).Handle(new GetReceiptHistoryQuery(receiptId, by ?? ApprovalHarness.Auditor));
    }

    public async Task<ApplicationResult<int>> ReconcileReceiptsAsync()
    {
        await using var db = Ctx();
        return await new ReconcileCommodityReceiptsHandler(Repo(db), Roles(), Exceptions(db), Clock)
            .Handle(new ReconcileCommodityReceiptsCommand(ApprovalHarness.Auditor));
    }

    public async Task<WarehouseReceiptVerification> ReceiptAsync(Guid id)
    {
        await using var db = Ctx();
        return await db.WarehouseReceiptVerifications.AsNoTracking().Include(r => r.History).AsSplitQuery().SingleAsync(r => r.Id == id);
    }

    public async Task<List<ServicingReconciliationException>> ReceiptExceptionsAsync()
    {
        await using var db = Ctx();
        return await db.ServicingReconciliationExceptions.AsNoTracking().Where(x => x.SubjectKey != null && x.SubjectKey.StartsWith("EWR:")).ToListAsync();
    }

    public async Task<int> PostingCountAsync()
    {
        await using var db = Ctx();
        return await db.FinancialPostingInstructions.CountAsync();
    }

    public ReservePortalGrainHandler PortalGrain(CRMSDbContext db) =>
        new(new Application.Servicing.PortalFacilityResolver(new CreditFacilityRepository(db), Switches), M.Reservations(db), new RepaymentReservationRepository(db), Evidence(db));
}
