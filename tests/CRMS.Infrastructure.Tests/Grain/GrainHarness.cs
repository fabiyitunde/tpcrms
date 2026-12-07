using CRMS.Application.Approvals;
using CRMS.Application.Commodity;
using CRMS.Application.Grain;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Mixed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Grain;

/// <summary>
/// GMP batch classification and settlement exclusivity end to end (CRMS-LR-007, CRMSQA#11): the portal's allocation
/// messages go through the real intake, the real per-loan reservation ledger (mixed repayment's, the one every channel
/// shares), the real LR-012 approval engine, the real LR-013 orchestrator and the core banking simulator, each step on a
/// fresh context of one in-memory database, as each request and worker pass does. Mixed repayment is switched OFF here:
/// grain offsets use the ledger under GrainRepaymentPostingEnabled alone. Nothing reaches the sandbox.
/// </summary>
internal sealed class GrainHarness
{
    public MixedHarness M { get; }
    public CoreBankingSimulator Sim => M.Sim;
    public TestClock Clock => M.Clock;
    public ProgrammeSwitches Switches => M.Switches;
    public ApprovalHarness Approvals => M.Approvals;
    public Guid FacilityId => M.FacilityId;
    /// <summary>The loan's case reference (the facility's source reference) the portal names.</summary>
    public string CaseReference => M.FacilityReference;
    public const string Fac = MixedHarness.Borrower;

    private GrainHarness(MixedHarness m) => M = m;

    public static async Task<GrainHarness> StartAsync(bool mixedOn = false, Func<CRMSDbContext>? make = null)
    {
        var m = await MixedHarness.StartAsync(make: make);
        if (!mixedOn) m.Switches.On.Remove(FinancialSwitchNames.MixedRepaymentEnabled);
        return new GrainHarness(m);
    }

    public CRMSDbContext Ctx() => M.Ctx();
    public decimal Owed => M.Owed;

    /// <summary>The e-WR side (CRMS-LR-008) as the host wires it, over the same context: it asks for nothing while
    /// CommodityValuationEnabled is off, as it is unless a test turns it on.</summary>
    public CommodityOffsetEvidence Evidence(CRMSDbContext db) =>
        new(new CommodityRepository(db), Switches, Approvals.Policy(db), new CommodityExceptionWriter(new LoanServicingRepository(db)), Clock);

    /// <summary>The CRMS-LR-009 check just before posting, as the host wires it.</summary>
    public GrainOffsetPostingGate Gate(CRMSDbContext db, IFineractDirectService? cbs = null)
    {
        var core = cbs ?? Sim.CreateFineractDirectService();
        return new GrainOffsetPostingGate(new GrainAllocationRepository(db), new CreditFacilityRepository(db), new RepaymentReservationRepository(db),
            new FinancialPostingRepository(db), new LoanServicingRepository(db), Approvals.Repo(db), Approvals.Gate(db), Switches, Approvals.Policy(db), core,
            M.Reservations(db, core), Evidence(db), Clock);
    }

    public GrainOffsetService Service(CRMSDbContext db, IFineractDirectService? cbs = null)
    {
        var core = cbs ?? Sim.CreateFineractDirectService();
        return new GrainOffsetService(new GrainAllocationRepository(db), new CreditFacilityRepository(db), Switches, Approvals.Policy(db), core,
            new LoanServicingRepository(db), Approvals.Repo(db), new FinancialPostingRepository(db), M.Orchestrator(db, core),
            M.Reservations(db, core), M.Coordinator(db, core), Gate(db, core), Approvals.Gate(db), NullLogger<GrainOffsetService>.Instance, Clock,
            new ServicingPortalEventWriter(new LoanServicingRepository(db), new RhshfCallbackAttemptRepository(db),
                new GrainRepaymentEventEnricher(new GrainAllocationRepository(db))),
            Evidence(db));
    }

    // ── The portal's messages ────────────────────────────────────────────────────────────────────

    public GrainAllocationIntakeRequest Message(string allocationId, string classification = "DEBT_OFFSET", decimal quantityMt = 10m,
        decimal perMt = 100_000m, int revision = 1, string batch = "GMP-B1", decimal accepted = 30m, string? ewr = "EWR-1", string fac = Fac,
        string? caseReference = "", bool priceApproved = true, bool acceptanceConfirmed = true, string maker = "maker-1", string checker = "checker-1",
        string? settlementStatus = null, string? reason = null, decimal deductions = 0m, string programme = "RHSHF", string currency = "NGN",
        string? facilityReference = null)
    {
        var gross = quantityMt * perMt;
        return new GrainAllocationIntakeRequest(allocationId, revision, classification, programme, fac,
            caseReference == "" ? CaseReference : caseReference, null, facilityReference,
            new GrainBatchFactsDto(batch, "Maize", "2026-DRY", accepted, acceptanceConfirmed, "QC-1"),
            ewr is null ? null : new GrainReceiptFactsDto("AFEX", ewr),
            quantityMt, new GrainValuationDto(perMt, gross, deductions, gross - deductions, currency, "PRICE-2026-DRY", priceApproved, "V1"),
            new GrainPortalApprovalsDto(maker, "Mo Maker", null, checker, "Chi Checker"), settlementStatus, null, reason, "corr-gmp");
    }

    public async Task<GrainIntakeResult> SendAsync(GrainAllocationIntakeRequest message, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Service(db, cbs).IntakeAsync(message);
    }

    public async Task<GrainAllocationAnswerDto> AnswerAsync(GrainAllocationIntakeRequest message, IFineractDirectService? cbs = null)
    {
        var r = await SendAsync(message, cbs);
        Assert.True(r.Kind == GrainIntakeKind.Answered, string.Join("; ", r.Errors));
        return r.Answer!;
    }

    // ── Staff and the worker ─────────────────────────────────────────────────────────────────────

    public async Task<(bool Ok, string Message)> SendForApprovalAsync(Guid allocationId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? ApprovalHarness.Requester;
        return await Service(db).SendForApprovalAsync(allocationId, who, ApprovalHarness.Name(who),
            new CreateApprovalRequestHandler(Approvals.Repo(db), new CreditFacilityRepository(db), Approvals.Routing(db), Switches, Clock),
            new AddApprovalEvidenceHandler(Approvals.Repo(db), Approvals.Routing(db), Switches, Approvals.Storage,
                NullLogger<AddApprovalEvidenceHandler>.Instance, Clock),
            new SubmitApprovalRequestHandler(Approvals.Repo(db), Approvals.Routing(db), Switches, Clock));
    }

    public async Task<(bool Ok, string Message)> RaiseReversalAsync(Guid allocationId, Guid? by = null)
    {
        await using var db = Ctx();
        var who = by ?? ApprovalHarness.Requester;
        return await Service(db).RaiseReversalAsync(allocationId, who, ApprovalHarness.Name(who),
            new CreateApprovalRequestHandler(Approvals.Repo(db), new CreditFacilityRepository(db), Approvals.Routing(db), Switches, Clock),
            new AddApprovalEvidenceHandler(Approvals.Repo(db), Approvals.Routing(db), Switches, Approvals.Storage,
                NullLogger<AddApprovalEvidenceHandler>.Instance, Clock),
            new SubmitApprovalRequestHandler(Approvals.Repo(db), Approvals.Routing(db), Switches, Clock));
    }

    public async Task<(bool Ok, string Message)> RecheckAsync(Guid allocationId)
    {
        await using var db = Ctx();
        return await Service(db).RecheckAsync(allocationId, "Rita Requester");
    }

    public async Task<GrainWorkCounts> WorkAsync(IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Service(db, cbs).ProcessAsync();
    }

    /// <summary>The grain worker, then the posting worker, then the grain worker again: one full turn of both.</summary>
    public async Task TurnAsync(IFineractDirectService? cbs = null)
    {
        await WorkAsync(cbs);
        await M.PostingWorkAsync(cbs);
        await WorkAsync(cbs);
    }

    /// <summary>A debt offset from intake to core banking's confirmed repayment: reserved, approved by FC maker and FC
    /// checker, posted by the orchestrator, followed to Posted or Reconciled.</summary>
    public async Task<GrainAllocation> OffsetToCoreBankingAsync(string allocationId, decimal quantityMt = 10m, decimal perMt = 100_000m,
        string batch = "GMP-B1", decimal accepted = 30m)
    {
        var answer = await AnswerAsync(Message(allocationId, quantityMt: quantityMt, perMt: perMt, batch: batch, accepted: accepted));
        Assert.Equal("RESERVED", answer.Status);
        var a = await AllocationAsync(allocationId);
        var sent = await SendForApprovalAsync(a.Id);
        Assert.True(sent.Ok, sent.Message);
        a = await AllocationAsync(allocationId);
        await Approvals.ApproveAllAsync(a.ApprovalRequestId!.Value);
        await TurnAsync();
        return await AllocationAsync(allocationId);
    }

    // ── Reads ────────────────────────────────────────────────────────────────────────────────────

    public async Task<GrainAllocation> AllocationAsync(string portalId)
    {
        await using var db = Ctx();
        return (await new GrainAllocationRepository(db).GetByPortalIdAsync(portalId))!;
    }

    public async Task<GrainQuantityLedger?> LedgerAsync(string batch)
    {
        await using var db = Ctx();
        return await new GrainAllocationRepository(db).GetLedgerByBatchAsync(batch);
    }

    public async Task<GrainBatchReconciliationDto?> BatchAsync(string batch)
    {
        await using var db = Ctx();
        return await Service(db).ReconcileBatchAsync(batch);
    }

    public Task<List<RepaymentReservation>> ReservationsAsync() => M.ReservationsAsync();
    public Task<FacilityReservationLedger> MoneyLedgerAsync() => M.LedgerAsync();
    public Task<List<ExcessValueCase>> CasesAsync() => M.CasesAsync();
    public Task<List<ServicingReconciliationException>> ExceptionsAsync() => M.ExceptionsAsync();
    public Task<List<ServicingPortalEvent>> PortalEventsAsync() => M.PortalEventsAsync();
    public List<SimTransaction> CbsRepayments() => M.P.CbsRepayments();

    public async Task<List<ServicingReconciliationException>> AllExceptionsAsync()
    {
        await using var db = Ctx();
        return await db.ServicingReconciliationExceptions.AsNoTracking().ToListAsync();
    }

    public async Task<FinancialPostingInstruction> PostingAsync(Guid id) => await M.PostingAsync(id);
}
