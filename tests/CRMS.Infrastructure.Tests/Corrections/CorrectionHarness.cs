using CRMS.Application.Approvals;
using CRMS.Application.Corrections;
using CRMS.Application.Grain;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Mixed;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Corrections;

/// <summary>
/// Reversals, cancellations and the exception register end to end (CRMS-LR-014): an RH-SHF loan booked in the core banking simulator
/// (which keeps core banking's real faults: undo and adjust with no double-reverse or belongs-to-loan guard, the unique externalId,
/// timeouts after commit, late or missing GL journals), approvals through the real LR-012 engine, postings through the real LR-013
/// orchestrator with the correction workflow's hold on it, and every step on a fresh context of one in-memory database, as each
/// request and worker pass does. The clock is fixed (7 Dec 2026, 09:00 UTC) and moved only by the tests. Nothing reaches the sandbox.
/// </summary>
internal sealed class CorrectionHarness
{
    /// <summary>Financial Control maker: asks for corrections. Never decides one: the approval engine refuses a requester.</summary>
    public static readonly Guid Requester = PostingHarness.Poster;
    public const string RequesterName = "Femi Poster";

    public MixedHarness M { get; }
    public PostingHarness P => M.P;
    public CoreBankingSimulator Sim => M.Sim;
    public ApprovalHarness Approvals => M.Approvals;
    public ProgrammeSwitches Switches => M.Switches;
    public TestClock Clock => M.Clock;
    public Guid FacilityId => M.FacilityId;
    public string FacilityReference => M.FacilityReference;
    /// <summary>Set when the loan carries grain offsets: the grain service the correction follows up with.</summary>
    public Func<CRMSDbContext, IFineractDirectService, GrainOffsetService>? Grain { get; set; }

    public CorrectionHarness(MixedHarness m) => M = m;

    public static async Task<CorrectionHarness> StartAsync(bool reversalsOn = true, decimal principal = PostingHarness.Principal,
        Domain.Enums.FacilityTrack track = Domain.Enums.FacilityTrack.Rhshf)
    {
        var m = await MixedHarness.StartAsync(principal, track: track);
        var h = new CorrectionHarness(m);
        if (reversalsOn) h.Switches.On[FinancialSwitchNames.FinancialReversalEnabled] = null;
        else h.Switches.On.Remove(FinancialSwitchNames.FinancialReversalEnabled);
        return h;
    }

    public CRMSDbContext Ctx() => M.Ctx();
    public decimal Owed => M.Owed;

    // ── The services, wired as the host wires them, over one context ─────────────────────────────

    public FinancialPostingOrchestrator Orchestrator(CRMSDbContext db, IFineractDirectService? cbs = null)
    {
        var core = cbs ?? Sim.CreateFineractDirectService();
        var servicing = new LoanServicingRepository(db);
        var postings = new FinancialPostingRepository(db);
        var corrections = new FinancialCorrectionRepository(db);
        var writer = new ServicingPortalEventWriter(servicing, new RhshfCallbackAttemptRepository(db),
            new CorrectionEventEnricher(corrections, new GrainRepaymentEventEnricher(new GrainAllocationRepository(db))));
        var sync = new LoanServicingSync(core, servicing, writer, Switches, db,
            new ServicingReadBackSettings { GrainOffsetPaymentTypeId = SimPaymentType.GmpOffset.Id }, NullLogger<LoanServicingSync>.Instance,
            () => Clock.Now);
        return new FinancialPostingOrchestrator(postings, new CreditFacilityRepository(db), Approvals.Repo(db), Approvals.Gate(db), Switches, core,
            servicing, new GlReconciliationService(core, postings, servicing, P.Settings, Clock), P.Settings,
            NullLogger<FinancialPostingOrchestrator>.Instance, Clock, sync, writer, null,
            new CorrectionPostingHolds(corrections));
    }

    public FinancialCorrectionService Service(CRMSDbContext db, IFineractDirectService? cbs = null)
    {
        var core = cbs ?? Sim.CreateFineractDirectService();
        var corrections = new FinancialCorrectionRepository(db);
        var postings = new FinancialPostingRepository(db);
        var facilities = new CreditFacilityRepository(db);
        var servicing = new LoanServicingRepository(db);
        var approvals = Approvals.Repo(db);
        return new FinancialCorrectionService(corrections, postings, facilities, approvals, Approvals.Gate(db), Switches, servicing, core,
            Approvals.RoleRepo(), Orchestrator(db, core), new ReversalEligibilityService(postings, corrections, facilities, servicing, core, Switches),
            new CancellationEligibilityService(postings, approvals, corrections, facilities),
            new CreateApprovalRequestHandler(approvals, facilities, Approvals.Routing(db), Switches, Clock),
            new AddApprovalEvidenceHandler(approvals, Approvals.Routing(db), Switches, Approvals.Storage, NullLogger<AddApprovalEvidenceHandler>.Instance, Clock),
            new SubmitApprovalRequestHandler(approvals, Approvals.Routing(db), Switches, Clock),
            NullLogger<FinancialCorrectionService>.Instance, Clock, new RepaymentReservationRepository(db), M.Reservations(db, core),
            Grain?.Invoke(db, core), M.Excess(db, core));
    }

    public FinancialExceptionService Register(CRMSDbContext db) =>
        new(new FinancialCorrectionRepository(db), new LoanServicingRepository(db), new CreditFacilityRepository(db), new FinancialPostingRepository(db),
            Approvals.RoleRepo(), Switches, Approvals.Storage, Approvals.Policy(db), Clock,
            new Domain.Services.AuditService(new Persistence.Repositories.AuditLogRepository(db), new Persistence.Repositories.DataAccessLogRepository(db), db));

    public CorrectionQueries Queries(CRMSDbContext db, IFineractDirectService? cbs = null)
    {
        var core = cbs ?? Sim.CreateFineractDirectService();
        var corrections = new FinancialCorrectionRepository(db);
        var postings = new FinancialPostingRepository(db);
        var facilities = new CreditFacilityRepository(db);
        var servicing = new LoanServicingRepository(db);
        var approvals = Approvals.Repo(db);
        return new CorrectionQueries(corrections, postings, approvals, servicing, Approvals.RoleRepo(),
            new ReversalEligibilityService(postings, corrections, facilities, servicing, core, Switches),
            new CancellationEligibilityService(postings, approvals, corrections, facilities));
    }

    // ── Steps ────────────────────────────────────────────────────────────────────────────────────

    public static IReadOnlyList<CorrectionEvidenceFile> Evidence(string text = "bank advice: the payer's bank recalled the credit") =>
        [new CorrectionEvidenceFile("advice.pdf", "application/pdf", System.Text.Encoding.UTF8.GetBytes(text), "Bank advice")];

    /// <summary>A cash repayment confirmed by core banking, reconciled and held in the CRMS's record.</summary>
    public Task<FinancialPostingInstruction> CashRepaymentAsync(decimal amount, string source) =>
        P.PostAsync(FinancialTransactionType.CashRepayment, amount, ApprovalActionType.ManualCollectionMatch, source);

    public async Task<Application.Common.ApplicationResult<CorrectionDto>> ReverseAsync(FinancialPostingInstruction original, decimal amount,
        Guid? by = null, string? key = null, Guid? facilityId = null, long? cbsTransactionId = null, string? borrower = null, string? programme = null,
        Guid? subject = null, IReadOnlyList<CorrectionEvidenceFile>? evidence = null, CorrectionReasonCode reason = CorrectionReasonCode.BankChargeback,
        bool byInstruction = true, IFineractDirectService? cbs = null)
    {
        var who = by ?? Requester;
        await using var db = Ctx();
        return await Service(db, cbs).RequestReversalAsync(new RequestReversalCommand(facilityId ?? FacilityId, byInstruction ? original.Id : null,
            cbsTransactionId, amount, reason, "The bank recalled the money", evidence ?? Evidence(), who, ApprovalHarness.Name(who) is "Someone" ? RequesterName
                : ApprovalHarness.Name(who), key, borrower, programme, subject), default);
    }

    public async Task<Application.Common.ApplicationResult<CorrectionDto>> CancelAsync(Guid? instructionId, Guid? approvalId = null, Guid? by = null,
        string? key = null)
    {
        var who = by ?? Requester;
        await using var db = Ctx();
        return await Service(db).RequestCancellationAsync(new RequestCancellationCommand(instructionId, approvalId, CorrectionReasonCode.OperatorError,
            "Raised against the wrong receipt", Evidence("the receipt it should have been"), who, RequesterName, key));
    }

    /// <summary>Takes the correction's approval through every stage it needs, each by its own person.</summary>
    public async Task ApproveAsync(Guid correctionId)
    {
        var c = await ReadAsync(correctionId);
        await Approvals.ApproveAllAsync(c.ApprovalRequestId!.Value);
    }

    public async Task<CorrectionStatus?> StepAsync(Guid correctionId, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Service(db, cbs).StepAsync(correctionId);
    }

    /// <summary>Approved by every stage, then carried out: what the worker does over its passes.</summary>
    public async Task<FinancialCorrectionRequest> ApproveAndRunAsync(Guid correctionId, IFineractDirectService? cbs = null)
    {
        await ApproveAsync(correctionId);
        await StepAsync(correctionId, cbs);
        await StepAsync(correctionId, cbs);
        return await ReadAsync(correctionId);
    }

    public async Task<FinancialCorrectionRequest> ReadAsync(Guid id)
    {
        await using var db = Ctx();
        return (await new FinancialCorrectionRepository(db).GetAsync(id))!;
    }

    public async Task<List<FinancialCorrectionRequest>> CorrectionsAsync()
    {
        await using var db = Ctx();
        return await db.FinancialCorrectionRequests.AsNoTracking().Include(c => c.AuditTrail).Where(c => c.FacilityId == FacilityId).ToListAsync();
    }

    public Task<FinancialPostingInstruction> PostingAsync(Guid id) => P.ReadAsync(id);

    public async Task<List<FinancialPostingInstruction>> ReversalPostingsAsync()
    {
        await using var db = Ctx();
        return await db.FinancialPostingInstructions.AsNoTracking()
            .Where(i => i.FacilityId == FacilityId && i.TransactionType == FinancialTransactionType.RepaymentReversal).ToListAsync();
    }

    public async Task<ServicingReconciliationException> ExceptionAsync(Guid id)
    {
        await using var db = Ctx();
        return (await new FinancialCorrectionRepository(db).GetExceptionAsync(id))!;
    }

    public Task<List<ServicingReconciliationException>> ExceptionsAsync() => P.ExceptionsAsync();
    public Task<List<LoanFinancialEvent>> MirrorAsync() => P.MirrorAsync();
    public Task<List<ServicingPortalEvent>> PortalEventsAsync() => P.PortalEventsAsync();
}
