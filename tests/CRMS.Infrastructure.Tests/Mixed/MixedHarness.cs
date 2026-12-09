using CRMS.Application.Approvals;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Mixed;

/// <summary>
/// Mixed cash and grain repayment end to end (CRMS-LR-011): an RH-SHF loan booked in the core banking simulator (which
/// keeps core banking's real behaviour: OVERPAID on a repayment above what is owed, the unique externalId, the
/// creditBalanceRefund, its own waterfall), approvals through the real LR-012 engine, postings through the real LR-013
/// orchestrator wired to the coordination, and every step on a fresh context of one in-memory database, as each request
/// and worker pass does. Nothing reaches the sandbox.
/// </summary>
internal sealed class MixedHarness
{
    public PostingHarness P { get; }
    public CoreBankingSimulator Sim => P.Sim;
    public TestClock Clock => P.Clock;
    public ProgrammeSwitches Switches => P.Switches;
    public ApprovalHarness Approvals => P.Approvals;
    public Guid FacilityId => P.FacilityId;
    /// <summary>The activation phases the orchestrator reads (CRMS-LR-020); none unless a test sets it.</summary>
    public Func<CRMSDbContext, CRMS.Application.Posting.IActivationScope?>? Activation { get; set; }
    public string FacilityReference => P.FacilityReference;
    public const string Borrower = "FAC-1";

    private MixedHarness(PostingHarness p) => P = p;

    public static async Task<MixedHarness> StartAsync(decimal principal = PostingHarness.Principal, bool portalEvents = true,
        Func<CRMSDbContext>? make = null, FacilityTrack track = FacilityTrack.Rhshf, Guid? sourceId = null, string? facilityReference = null)
    {
        var p = await PostingHarness.StartAsync(principal: principal, make: make, track: track, sourceId: sourceId, facilityReference: facilityReference);
        p.Switches.On[FinancialSwitchNames.MixedRepaymentEnabled] = null;
        p.Switches.On[FinancialSwitchNames.ServicingReadBackEnabled] = null;
        p.Switches.On[FinancialSwitchNames.ServicingReconciliationEnabled] = null;
        p.Switches.On[FinancialSwitchNames.GlReconciliationEnabled] = null;
        if (portalEvents) p.Switches.On[FinancialSwitchNames.ServicingPortalEventsEnabled] = null;
        return new MixedHarness(p);
    }

    public CRMSDbContext Ctx() => P.Ctx();

    /// <summary>What core banking says the loan owes now.</summary>
    public decimal Owed => Sim.FindLoan(P.Loan.Id)!.TotalOutstanding;

    // ── The services, wired as the host wires them, over one context ─────────────────────────────

    public MixedRepaymentEvents Events(CRMSDbContext db) =>
        new(Switches, new ServicingPortalEventWriter(new LoanServicingRepository(db), new RhshfCallbackAttemptRepository(db)));

    public RepaymentReservationService Reservations(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(new RepaymentReservationRepository(db), new CreditFacilityRepository(db), new FinancialPostingRepository(db), new LoanServicingRepository(db),
            cbs ?? Sim.CreateFineractDirectService(), Switches, Approvals.Policy(db), Events(db), NullLogger<RepaymentReservationService>.Instance, Clock);

    public MixedRepaymentCoordinator Coordinator(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(new RepaymentReservationRepository(db), new CreditFacilityRepository(db), new FinancialPostingRepository(db), new LoanServicingRepository(db),
            cbs ?? Sim.CreateFineractDirectService(), Switches, Approvals.Policy(db), Approvals.Repo(db), Events(db),
            NullLogger<MixedRepaymentCoordinator>.Instance, Clock, new GrainAllocationRepository(db));

    public ExcessValueService Excess(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(new RepaymentReservationRepository(db), new CreditFacilityRepository(db), new LoanServicingRepository(db), cbs ?? Sim.CreateFineractDirectService(),
            Switches, Approvals.Repo(db), Approvals.Gate(db), Approvals.RoleRepo(),
            new CreateApprovalRequestHandler(Approvals.Repo(db), new CreditFacilityRepository(db), Approvals.Routing(db), Switches, Clock),
            new FinancialPostingRepository(db), Events(db), NullLogger<ExcessValueService>.Instance, Clock);

    public ReservationReleaseService Release(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(new RepaymentReservationRepository(db), new CreditFacilityRepository(db), new FinancialPostingRepository(db), Approvals.Repo(db),
            Approvals.Gate(db), Approvals.RoleRepo(),
            new CreateApprovalRequestHandler(Approvals.Repo(db), new CreditFacilityRepository(db), Approvals.Routing(db), Switches, Clock),
            Reservations(db, cbs), Coordinator(db, cbs), Clock, new GrainAllocationRepository(db));

    public CancelPortalGrainReservationHandler PortalCancel(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(new PortalFacilityResolver(new CreditFacilityRepository(db), Switches), Release(db, cbs));

    /// <summary>A release asked for by <paramref name="by"/>, approved by the matrix's stages, then carried out by <paramref name="releasedBy"/>.</summary>
    public async Task<Domain.Common.Result<RepaymentReservation>> ReleaseByTwoAsync(Guid reservationId, Guid? by = null, Guid? releasedBy = null)
    {
        var who = by ?? ApprovalHarness.Requester;
        Domain.Common.Result<CreateApprovalRequestResult> asked;
        await using (var db = Ctx())
            asked = await Release(db).RequestAsync(reservationId, "The source was returned to the payer.", who, ApprovalHarness.Name(who));
        if (asked.IsFailure) return Domain.Common.Result.Failure<RepaymentReservation>(asked.Error);
        await ApproveAsync(asked.Value.Id);
        int version;
        await using (var db = Ctx())
            version = (await Approvals.Repo(db).ReadRequestAsync(asked.Value.Id))!.Version;
        var doer = releasedBy ?? ApprovalHarness.FcChecker;
        await using (var db = Ctx())
            return await Release(db).ReleaseApprovedAsync(reservationId, asked.Value.Id, version, doer, ApprovalHarness.Name(doer));
    }

    public LoanServicingSync Sync(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(cbs ?? Sim.CreateFineractDirectService(), new LoanServicingRepository(db),
            new ServicingPortalEventWriter(new LoanServicingRepository(db), new RhshfCallbackAttemptRepository(db),
                new CRMS.Application.Grain.GrainRepaymentEventEnricher(new GrainAllocationRepository(db))), Switches, db,
            new ServicingReadBackSettings { GrainOffsetPaymentTypeId = SimPaymentType.GmpOffset.Id }, NullLogger<LoanServicingSync>.Instance,
            () => Clock.Now, settlementGate: Coordinator(db, cbs));

    /// <summary>The orchestrator as the host builds it: with the mirror's read-back, the portal writer and the coordination.</summary>
    public FinancialPostingOrchestrator Orchestrator(CRMSDbContext db, IFineractDirectService? cbs = null)
    {
        var core = cbs ?? Sim.CreateFineractDirectService();
        var servicing = new LoanServicingRepository(db);
        var postings = new FinancialPostingRepository(db);
        // The grain offset (CRMS-LR-009) names its allocation on the repayment updates it raises; no allocation, no change.
        var writer = new ServicingPortalEventWriter(servicing, new RhshfCallbackAttemptRepository(db),
            new CRMS.Application.Grain.GrainRepaymentEventEnricher(new GrainAllocationRepository(db)));
        var sync = new LoanServicingSync(core, servicing, writer, Switches, db,
            new ServicingReadBackSettings { GrainOffsetPaymentTypeId = SimPaymentType.GmpOffset.Id }, NullLogger<LoanServicingSync>.Instance,
            () => Clock.Now);
        return new FinancialPostingOrchestrator(postings, new CreditFacilityRepository(db), Approvals.Repo(db), Approvals.Gate(db), Switches, core,
            servicing, new GlReconciliationService(core, postings, servicing, P.Settings, Clock), P.Settings,
            NullLogger<FinancialPostingOrchestrator>.Instance, Clock, sync, writer, Coordinator(db, cbs), activation: Activation?.Invoke(db));
    }

    // ── Steps ────────────────────────────────────────────────────────────────────────────────────

    public ReservationRequest Request(ReservationChannel channel, string key, decimal amount, string? borrower = Borrower, string currency = "NGN",
        string? verified = "verified", Guid? facilityId = null, string? facilityReference = null, bool allowPartial = true, DateTime? arrivedAt = null,
        string? group = null) =>
        new(channel, key, facilityId ?? FacilityId, facilityReference, borrower, amount, currency, $"{channel}-REF-{key}", verified, allowPartial, group,
            arrivedAt, "corr-mix");

    public async Task<ReservationOutcome> ReserveAsync(ReservationChannel channel, string key, decimal amount, IFineractDirectService? cbs = null,
        string? borrower = Borrower, string currency = "NGN", string? verified = "verified", Guid? facilityId = null, bool allowPartial = true)
    {
        await using var db = Ctx();
        return await Reservations(db, cbs).ReserveAsync(Request(channel, key, amount, borrower, currency, verified, facilityId, allowPartial: allowPartial));
    }

    public async Task<IReadOnlyList<ReservationOutcome>> ReserveTogetherAsync(params ReservationRequest[] requests)
    {
        await using var db = Ctx();
        return await Reservations(db).ReserveTogetherAsync(requests);
    }

    public static ApprovalActionType ActionFor(ReservationChannel channel) =>
        channel == ReservationChannel.Grain ? ApprovalActionType.GrainOffset : ApprovalActionType.ManualCollectionMatch;

    /// <summary>The component's approval (FC pair for grain, IC pair for cash), then the FT-004 posting, sent at once.</summary>
    public async Task<Domain.Common.Result<FinancialPostingInstruction>> PostAsync(RepaymentReservation r, IFineractDirectService? cbs = null,
        bool sendNow = true)
    {
        var approval = await P.ApprovedAsync(ActionFor(r.Channel), r.Amount, r.SourceKey);
        await using var db = Ctx();
        return await Coordinator(db, cbs).SubmitComponentAsync(Orchestrator(db, cbs), r.Id, approval.Id, approval.Version, PostingHarness.Poster,
            "Femi Poster", sendNow);
    }

    public async Task<Domain.Common.Result<FinancialPostingInstruction>> SendAsync(Guid instructionId, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Orchestrator(db, cbs).SendAsync(instructionId);
    }

    public async Task<PostingWorkCounts> PostingWorkAsync(IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Orchestrator(db, cbs).ProcessAsync();
    }

    public async Task<CoordinationCounts> CoordinateAsync(IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Coordinator(db, cbs).CoordinateAsync(FacilityId, Excess(db, cbs));
    }

    /// <summary>The nightly reconciliation's read of the loan (records differences and settles).</summary>
    public async Task<ServicingFacilitySyncCounts> ReconcileLoanAsync(IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        var f = (await new CreditFacilityRepository(db).GetByIdAsync(FacilityId))!;
        return await Sync(db, cbs).SyncAsync(f, new ServicingSyncContext(null, "nightly", Reconcile: true));
    }

    public async Task<MixedRepaymentSummaryDto> SummaryAsync()
    {
        await using var db = Ctx();
        var f = (await new CreditFacilityRepository(db).GetByIdAsync(FacilityId))!;
        return await new MixedRepaymentSummaryBuilder(new RepaymentReservationRepository(db), new LoanServicingRepository(db), new FinancialPostingRepository(db),
            Coordinator(db)).BuildAsync(f);
    }

    /// <summary>A treatment proposed by the disbursement officer, its approval through all four stages, then carried out.</summary>
    public async Task<Domain.Common.Result<ExcessValueCase>> ProposeAsync(Guid caseId, ExcessTreatment treatment, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? ApprovalHarness.Requester;
        return await Excess(db).ProposeAsync(caseId, treatment, "BOA instruction", who, ApprovalHarness.Name(who));
    }

    public async Task ApproveAsync(Guid approvalId)
    {
        Assert.True((await Approvals.AddEvidenceAsync(approvalId)).IsSuccess);
        var submitted = await Approvals.SubmitAsync(approvalId);
        Assert.True(submitted.IsSuccess, submitted.Error);
        await Approvals.ApproveAllAsync(approvalId);
    }

    public async Task<Domain.Common.Result<ExcessValueCase>> ExecuteAsync(Guid caseId, Guid? by = null, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        var who = by ?? ApprovalHarness.FcChecker;
        return await Excess(db, cbs).ExecuteAsync(Orchestrator(db, cbs), caseId, who, ApprovalHarness.Name(who));
    }

    // ── Reads ────────────────────────────────────────────────────────────────────────────────────

    public async Task<List<RepaymentReservation>> ReservationsAsync()
    {
        await using var db = Ctx();
        return await db.RepaymentReservations.AsNoTracking().Where(r => r.FacilityId == FacilityId).OrderBy(r => r.Sequence).ToListAsync();
    }

    public async Task<RepaymentReservation> ReservationAsync(Guid id)
    {
        await using var db = Ctx();
        return await db.RepaymentReservations.AsNoTracking().SingleAsync(r => r.Id == id);
    }

    public async Task<FacilityReservationLedger> LedgerAsync()
    {
        await using var db = Ctx();
        return await db.FacilityReservationLedgers.AsNoTracking().SingleAsync(l => l.FacilityId == FacilityId);
    }

    public async Task<List<ExcessValueCase>> CasesAsync()
    {
        await using var db = Ctx();
        return await db.ExcessValueCases.AsNoTracking().Where(c => c.FacilityId == FacilityId).OrderBy(c => c.DetectedAt).ToListAsync();
    }

    public async Task<List<MixedRepaymentAudit>> AuditAsync()
    {
        await using var db = Ctx();
        return await db.MixedRepaymentAudits.AsNoTracking().Where(a => a.FacilityId == FacilityId).OrderBy(a => a.At).ToListAsync();
    }

    public async Task<CreditFacility> FacilityAsync()
    {
        await using var db = Ctx();
        return await db.CreditFacilities.AsNoTracking().SingleAsync(f => f.Id == FacilityId);
    }

    public Task<List<ServicingPortalEvent>> PortalEventsAsync() => P.PortalEventsAsync();
    public Task<List<ServicingReconciliationException>> ExceptionsAsync() => P.ExceptionsAsync();
    public Task<FinancialPostingInstruction> PostingAsync(Guid id) => P.ReadAsync(id);
}
