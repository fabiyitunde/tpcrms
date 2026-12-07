using System.Text;
using CRMS.Application.Approvals;
using CRMS.Application.Cash;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Mixed;
using CRMS.Infrastructure.Tests.Posting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Cash;

/// <summary>
/// Cash repayment and bank reconciliation end to end (CRMS-LR-010): an RH-SHF loan booked in the core banking simulator,
/// an approved BOA collection account, bank statements imported as CSV or MT940, matching, the shared repayment reservation
/// ledger (LR-011), approvals through the real LR-012 engine, postings through the real LR-013 orchestrator, and the
/// three-way reconciliation, each step on a fresh context of one in-memory database. Nothing reaches the sandbox.
/// </summary>
internal sealed class CashHarness
{
    public const string Bank = "BOA";
    public const string CollectionAccount = "2000123456";
    /// <summary>The borrower's own BOA account the loan was booked against (PostingHarness books it so).</summary>
    public const string BorrowerAccount = "0123456789";
    public static readonly Guid Officer = ApprovalHarness.Requester;

    public MixedHarness M { get; }
    public PostingHarness P => M.P;
    public ApprovalHarness Approvals => M.Approvals;
    public ProgrammeSwitches Switches => M.Switches;
    public TestClock Clock => M.Clock;
    public Guid FacilityId => M.FacilityId;
    public string FacilityReference => M.FacilityReference;
    public Guid AccountId { get; private set; }

    private CashHarness(MixedHarness m) => M = m;

    /// <summary>The route on (switch and the bank's setting), an approved collection account, mixed repayment off unless asked.</summary>
    public static async Task<CashHarness> StartAsync(bool routeOn = true, bool mixedOn = false, decimal principal = PostingHarness.Principal,
        string? accountProgramme = null, Func<CRMSDbContext>? make = null)
    {
        var h = new CashHarness(await MixedHarness.StartAsync(principal, make: make));
        if (!mixedOn) h.Switches.On.Remove(FinancialSwitchNames.MixedRepaymentEnabled);
        if (routeOn) await h.RouteOnAsync();
        var proposed = await h.ProposeAccountAsync(CashCollectionAccountKind.CollectionAccount, CollectionAccount, programme: accountProgramme);
        Assert.True(proposed.IsSuccess, proposed.Error);
        var approved = await h.DecideAccountAsync(proposed.Data!.Id, true, ApprovalHarness.FcChecker);
        Assert.True(approved.IsSuccess, approved.Error);
        h.AccountId = proposed.Data.Id;
        return h;
    }

    public async Task RouteOnAsync()
    {
        Switches.On[FinancialSwitchNames.CashCollectionAccountRoute] = null;
        await Approvals.SetPolicyAsync(ServicingPolicyKeys.CollectionAccountRoute, "\"On\"");
    }

    public CRMSDbContext Ctx() => M.Ctx();

    // ── The services, wired as the host wires them ───────────────────────────────────────────────

    public CollectionRouteService Route(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(new CashRepaymentRepository(db), new CreditFacilityRepository(db), Approvals.Repo(db),
            new CreateApprovalRequestHandler(Approvals.Repo(db), new CreditFacilityRepository(db), Approvals.Routing(db), Switches, Clock),
            new AddApprovalEvidenceHandler(Approvals.Repo(db), Approvals.Routing(db), Switches, Approvals.Storage, NullLogger<AddApprovalEvidenceHandler>.Instance, Clock),
            new SubmitApprovalRequestHandler(Approvals.Repo(db), Approvals.Routing(db), Switches, Clock),
            Switches, Approvals.Policy(db), M.Reservations(db, cbs), M.Coordinator(db, cbs), new RepaymentReservationRepository(db), M.Orchestrator(db, cbs),
            new FinancialPostingRepository(db), Approvals.RoleRepo(), Approvals.Storage, new CashRepaymentSettings(), NullLogger<CollectionRouteService>.Instance,
            Clock);

    public CashReconciliationService Recon(CRMSDbContext db, IFineractDirectService? cbs = null) =>
        new(new CashRepaymentRepository(db), new CreditFacilityRepository(db), new FinancialPostingRepository(db), new LoanServicingRepository(db), Switches,
            Approvals.RoleRepo(), new CashRepaymentSettings(), NullLogger<CashReconciliationService>.Instance, Clock, M.Sync(db, cbs),
            new RepaymentReservationRepository(db));

    public CashAccountService Accounts(CRMSDbContext db) =>
        new(new CashRepaymentRepository(db), new CreditFacilityRepository(db), Approvals.RoleRepo(), Clock);

    public CashQueryService Queries(CRMSDbContext db) =>
        new(new CashRepaymentRepository(db), new FinancialPostingRepository(db), Switches, Approvals.Policy(db), Approvals.RoleRepo());

    public CashPortalService Portal(CRMSDbContext db) =>
        new(new PortalFacilityResolver(new CreditFacilityRepository(db), Switches), new CashRepaymentRepository(db), new FinancialPostingRepository(db), Switches,
            Approvals.Policy(db), NullLogger<CashPortalService>.Instance, Clock);

    // ── Steps ────────────────────────────────────────────────────────────────────────────────────

    public async Task<Application.Common.ApplicationResult<CashCollectionAccountDto>> ProposeAccountAsync(CashCollectionAccountKind kind, string number,
        Guid? by = null, string? parent = null, string? facilityReference = null, string? programme = null)
    {
        await using var db = Ctx();
        var who = by ?? ApprovalHarness.FcMaker;
        return await Accounts(db).ProposeAsync(kind, Bank, number, "BOA RH-SHF collections", "NGN", programme, parent, facilityReference,
            "Repayments for RH-SHF", who, ApprovalHarness.Name(who));
    }

    public async Task<Application.Common.ApplicationResult<CashCollectionAccountDto>> DecideAccountAsync(Guid id, bool approve, Guid by)
    {
        await using var db = Ctx();
        return await Accounts(db).DecideAsync(id, approve, approve ? null : "Not ours", by, ApprovalHarness.Name(by));
    }

    /// <summary>A virtual account for the loan under the collection account, proposed and approved.</summary>
    public async Task<string> VirtualAccountAsync(string number = "9900112233", string? facilityReference = null)
    {
        var p = await ProposeAccountAsync(CashCollectionAccountKind.VirtualAccount, number, parent: CollectionAccount,
            facilityReference: facilityReference ?? FacilityReference);
        Assert.True(p.IsSuccess, p.Error);
        Assert.True((await DecideAccountAsync(p.Data!.Id, true, ApprovalHarness.FcChecker)).IsSuccess);
        return number;
    }

    public static string Csv(params string[] rows) =>
        "ValueDate,Reference,Credit,Debit,Currency,PayerAccount,PayerName,VirtualAccount,PaymentReference,Narration,ReturnOf\n" + string.Join("\n", rows);

    /// <summary>One CSV row. Amounts are credits unless <paramref name="debit"/>.</summary>
    public static string Row(string reference, decimal amount, string? payer = null, string? va = null, string? payRef = null, string date = "2026-12-04",
        bool debit = false, string? returnOf = null, string currency = "NGN", string? narration = null) =>
        $"{date},{reference},{(debit ? "" : amount.ToString("0.00"))},{(debit ? amount.ToString("0.00") : "")},{currency},{payer},Some Payer,{va},{payRef},{narration},{returnOf}";

    public async Task<Application.Common.ApplicationResult<CashStatementImportDto>> ImportAsync(string content, string fileName = "statement.csv",
        Guid? by = null, Guid? account = null, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        var who = by ?? Officer;
        return await Route(db, cbs).ImportAsync(account ?? AccountId, fileName, Encoding.UTF8.GetBytes(content), who, ApprovalHarness.Name(who));
    }

    public async Task<Application.Common.ApplicationResult<CashLineDto>> PutForwardAsync(Guid lineId, Guid? by = null, IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        var who = by ?? Officer;
        return await Route(db, cbs).PutForwardAsync(lineId, who, ApprovalHarness.Name(who));
    }

    public async Task<CashWorkCounts> WorkAsync(IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Route(db, cbs).ProcessApprovalsAsync();
    }

    /// <summary>Every stage of the approval, each by its own person (IC maker and IC checker for a match; four for suspense).</summary>
    public Task ApproveAsync(Guid approvalId) => Approvals.ApproveAllAsync(approvalId);

    /// <summary>Approved, raised as a posting, sent to core banking, read back and the reservation consumed.</summary>
    public async Task ApproveAndPostAsync(Guid lineId, IFineractDirectService? cbs = null)
    {
        var line = await LineAsync(lineId);
        await ApproveAsync(line.ApprovalRequestId!.Value);
        await WorkAsync(cbs);
        await M.PostingWorkAsync(cbs);
        await M.CoordinateAsync(cbs);
    }

    public async Task<CashReconciliationRunDto> ReconcileAsync(IFineractDirectService? cbs = null)
    {
        await using var db = Ctx();
        return await Recon(db, cbs).ReconcileAsync(null, null, null, "test");
    }

    // ── Reads ────────────────────────────────────────────────────────────────────────────────────

    public async Task<List<CashStatementLine>> LinesAsync()
    {
        await using var db = Ctx();
        return await db.CashStatementLines.AsNoTracking().OrderBy(l => l.ReceivedAt).ThenBy(l => l.Sequence).ToListAsync();
    }

    public async Task<CashStatementLine> LineAsync(Guid id)
    {
        await using var db = Ctx();
        return await db.CashStatementLines.AsNoTracking().SingleAsync(l => l.Id == id);
    }

    public async Task<CashStatementLine> LineAsync(string reference)
    {
        await using var db = Ctx();
        return await db.CashStatementLines.AsNoTracking().SingleAsync(l => l.LineReference == reference);
    }

    public async Task<List<CashSuspenseItem>> SuspenseAsync()
    {
        await using var db = Ctx();
        return await db.CashSuspenseItems.AsNoTracking().Include(s => s.Actions).OrderBy(s => s.ReceivedAt).ToListAsync();
    }

    public async Task<List<CashStatementImport>> ImportsAsync()
    {
        await using var db = Ctx();
        return await db.CashStatementImports.AsNoTracking().ToListAsync();
    }

    public async Task<List<CashAuditEntry>> AuditAsync()
    {
        await using var db = Ctx();
        return await db.CashAuditEntries.AsNoTracking().OrderBy(a => a.At).ToListAsync();
    }

    public async Task<ApprovalRequest> ApprovalAsync(Guid id) => await Approvals.ReadAsync(id);

    public Task<List<RepaymentReservation>> ReservationsAsync() => M.ReservationsAsync();
    public Task<List<ServicingReconciliationException>> ExceptionsAsync() => M.ExceptionsAsync();
    public decimal Owed => M.Owed;
}
