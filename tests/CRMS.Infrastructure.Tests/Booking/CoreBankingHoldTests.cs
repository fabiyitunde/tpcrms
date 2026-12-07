using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Infrastructure.ExternalServices.FineractDirect;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 BI-06 follow-up (CRMSQA#7): a drawdown or booking core banking parks for its own checker is settled from
/// core banking's command log (GET /audits). Run there, the loan read-back counts it; rejected or deleted there, it never
/// ran, so the drawdown fails and frees its share of the limit (with an audit row) and the booking is recorded as
/// refused; still held, it waits with its age on the booking reconciliation dashboard. The staff read-back and the
/// nightly reconciliation both do it. Against the core banking simulator's maker-checker.
/// </summary>
public class CoreBankingHoldTests
{
    private const decimal Draw = 350_000_000m;

    /// <summary>A progressive facility with one approved drawdown sent while core banking parks every disbursement.</summary>
    private static async Task<(BookingHarness H, Guid FacilityId, Guid DrawdownId, long CommandId)> HeldDrawdownAsync(string name)
    {
        var h = await DrawdownTests.ProgressiveBookedAsync(name);
        var id = (await h.FacilityAsync())!.Id;
        var asked = await DrawdownTests.AskAsync(h, id, Draw);
        Assert.True(asked.IsSuccess, asked.Error);
        Assert.True((await DrawdownTests.DecideAsync(h, id, asked.Data!.Id, approve: true)).IsSuccess);
        h.Sim.HoldForChecker("disburse");

        var sent = await DrawdownTests.SendAsync(h, id, asked.Data.Id);

        Assert.False(sent.IsSuccess);
        var f = (await h.FacilityAsync())!;
        Assert.Equal(FacilityDrawdownStatus.AwaitingCoreBankingApproval, f.FindDrawdown(asked.Data.Id)!.Status);
        Assert.Equal(Draw, f.CommittedDrawdowns);
        var command = h.Sim.CommandLog("LOAN", f.CbsLoanId, SimCommandStatus.AwaitingApproval).Single();
        return (h, id, asked.Data.Id, command.Id);
    }

    private static AuditService Audit(CRMSDbContext db) => new(new AuditLogRepository(db), new DataAccessLogRepository(db), db);

    private static async Task<Application.Common.ApplicationResult<FacilityDrawdownDto>> ReadBackAsync(BookingHarness h, Guid facilityId, Guid drawdownId)
    {
        await using var db = h.Ctx();
        var execution = new FacilityDrawdownExecution(new CreditFacilityRepository(db), new ApprovalRepository(db), h.ApprovalGate(db), h.Cbs(),
            h.Switches, h.RoleRepo(), db, NullLogger<FacilityDrawdownExecution>.Instance, h.Events(db), null, h.Clock, Audit(db));
        return await execution.Handle(new ResolveFacilityDrawdownCommand(facilityId, drawdownId, BookingHarness.Officer, "Dayo Disbursement"));
    }

    private static async Task<List<Domain.Aggregates.Audit.AuditLog>> AuditRowsAsync(BookingHarness h)
    {
        await using var db = h.Ctx();
        return await db.AuditLogs.AsNoTracking().ToListAsync();
    }

    [Fact]
    public async Task BI_06_A_drawdown_core_bankings_checker_rejected_fails_frees_its_limit_and_leaves_an_audit_row()
    {
        var (h, id, drawdownId, command) = await HeldDrawdownAsync(nameof(BI_06_A_drawdown_core_bankings_checker_rejected_fails_frees_its_limit_and_leaves_an_audit_row));
        Assert.True(h.Sim.CheckerReject(command));

        var read = await ReadBackAsync(h, id, drawdownId);

        Assert.False(read.IsSuccess);
        Assert.Contains("rejected", read.Error);
        var f = (await h.FacilityAsync())!;
        var d = f.FindDrawdown(drawdownId)!;
        Assert.Equal(FacilityDrawdownStatus.Failed, d.Status);
        Assert.Contains($"request {command}", d.Note);
        Assert.Equal(0m, f.CommittedDrawdowns);
        Assert.Equal(0m, f.DrawnPrincipal ?? 0m);
        var audit = Assert.Single(await AuditRowsAsync(h), a => a.EntityType == "FacilityDrawdown");
        Assert.Equal(drawdownId, audit.EntityId);
        Assert.Contains("AwaitingCoreBankingApproval", audit.OldValues);
        Assert.Contains("Failed", audit.NewValues);
    }

    [Fact]
    public async Task BI_06_A_drawdown_core_bankings_checker_deleted_fails_and_may_be_sent_again_under_the_same_reference()
    {
        var (h, id, drawdownId, command) = await HeldDrawdownAsync(nameof(BI_06_A_drawdown_core_bankings_checker_deleted_fails_and_may_be_sent_again_under_the_same_reference));
        Assert.True(h.Sim.CheckerDelete(command));

        await ReadBackAsync(h, id, drawdownId);

        Assert.Equal(FacilityDrawdownStatus.Failed, (await h.FacilityAsync())!.FindDrawdown(drawdownId)!.Status);
        h.Sim.HoldForChecker("disburse", on: false);
        var resent = await DrawdownTests.SendAsync(h, id, drawdownId);
        Assert.True(resent.IsSuccess, resent.Error);
        var f = (await h.FacilityAsync())!;
        Assert.Equal(FacilityDrawdownStatus.Confirmed, f.FindDrawdown(drawdownId)!.Status);
        Assert.Equal(Draw, f.DrawnPrincipal);
        Assert.Single(h.Sim.TransactionsOf(f.CbsLoanId!.Value), t => t.ExternalId == f.FindDrawdown(drawdownId)!.ExternalId);
    }

    [Fact]
    public async Task BI_06_A_drawdown_core_bankings_checker_approved_is_counted_by_the_loan_read_back()
    {
        var (h, id, drawdownId, command) = await HeldDrawdownAsync(nameof(BI_06_A_drawdown_core_bankings_checker_approved_is_counted_by_the_loan_read_back));
        Assert.Null(h.Sim.CheckerApprove(command));

        var read = await ReadBackAsync(h, id, drawdownId);

        Assert.True(read.IsSuccess, read.Error);
        var f = (await h.FacilityAsync())!;
        Assert.Equal(FacilityDrawdownStatus.Confirmed, f.FindDrawdown(drawdownId)!.Status);
        Assert.Equal(Draw, f.DrawnPrincipal);
        Assert.Empty(await AuditRowsAsync(h));
    }

    [Fact]
    public async Task BI_06_A_drawdown_still_held_stays_waiting_and_shows_its_age_on_the_dashboard()
    {
        var (h, id, drawdownId, command) = await HeldDrawdownAsync(nameof(BI_06_A_drawdown_still_held_stays_waiting_and_shows_its_age_on_the_dashboard));
        h.On(FinancialSwitchNames.FacilityBookingReconciliation);

        var read = await ReadBackAsync(h, id, drawdownId);

        Assert.False(read.IsSuccess);
        Assert.Contains("second user there", read.Error);
        var d = (await h.FacilityAsync())!.FindDrawdown(drawdownId)!;
        Assert.Equal(FacilityDrawdownStatus.AwaitingCoreBankingApproval, d.Status);
        Assert.Contains($"request {command}", d.Note);
        Assert.Equal(Draw, (await h.FacilityAsync())!.CommittedDrawdowns);

        await using var db = h.Ctx();
        var dashboard = (await new GetBookingReconciliationDashboardHandler(new BookingReconciliationReader(db), h.Switches)
            .Handle(new GetBookingReconciliationDashboardQuery())).Data!;
        var row = Assert.Single(dashboard.UtilisationAwaitingReconciliation, r => r.DrawdownId == drawdownId);
        Assert.Equal(d.SubmittedAt, row.Since);
        Assert.False(string.IsNullOrWhiteSpace(row.Waiting));
        Assert.Contains("core banking's checker", row.NextAction);
    }

    [Fact]
    public async Task BI_06_An_unclear_drawdown_the_log_shows_parked_waits_for_core_bankings_checker_not_for_two_people()
    {
        var h = await DrawdownTests.ProgressiveBookedAsync(nameof(BI_06_An_unclear_drawdown_the_log_shows_parked_waits_for_core_bankings_checker_not_for_two_people));
        var id = (await h.FacilityAsync())!.Id;
        var asked = await DrawdownTests.AskAsync(h, id, Draw);
        await DrawdownTests.DecideAsync(h, id, asked.Data!.Id, approve: true);
        h.Sim.HoldForChecker("disburse");
        // Parked, then the answer is lost: the CRMS sees a timeout.
        h.Sim.TimeoutAfterCommit("disburse");

        await DrawdownTests.SendAsync(h, id, asked.Data.Id);
        Assert.Equal(FacilityDrawdownStatus.PendingReconciliation, (await h.FacilityAsync())!.FindDrawdown(asked.Data.Id)!.Status);

        await ReadBackAsync(h, id, asked.Data.Id);

        Assert.Equal(FacilityDrawdownStatus.AwaitingCoreBankingApproval, (await h.FacilityAsync())!.FindDrawdown(asked.Data.Id)!.Status);
    }

    [Fact]
    public async Task BI_06_An_unclear_drawdown_the_log_does_not_hold_is_never_concluded_failed_by_the_log()
    {
        var h = await DrawdownTests.ProgressiveBookedAsync(nameof(BI_06_An_unclear_drawdown_the_log_does_not_hold_is_never_concluded_failed_by_the_log));
        var id = (await h.FacilityAsync())!.Id;
        var asked = await DrawdownTests.AskAsync(h, id, Draw);
        await DrawdownTests.DecideAsync(h, id, asked.Data!.Id, approve: true);
        h.Sim.RejectNext("disburse", System.Net.HttpStatusCode.GatewayTimeout, "Gateway timeout");

        await DrawdownTests.SendAsync(h, id, asked.Data.Id);
        await ReadBackAsync(h, id, asked.Data.Id);

        Assert.Equal(FacilityDrawdownStatus.PendingReconciliation, (await h.FacilityAsync())!.FindDrawdown(asked.Data.Id)!.Status);
    }

    [Fact]
    public async Task BI_06_A_held_drawdown_is_not_failed_when_the_log_shows_nothing_for_the_loan()
    {
        var (h, id, drawdownId, _) = await HeldDrawdownAsync(nameof(BI_06_A_held_drawdown_is_not_failed_when_the_log_shows_nothing_for_the_loan));
        // Core banking's user cannot see the loan's commands at all: an empty log is not evidence of a deletion.
        var cbs = new Moq.Mock<IFineractDirectService>();
        var real = h.Cbs();
        cbs.Setup(c => c.GetLoanWithTransactionsAsync(Moq.It.IsAny<long>(), Moq.It.IsAny<CancellationToken>()))
            .Returns((long l, CancellationToken ct) => real.GetLoanWithTransactionsAsync(l, ct));
        cbs.Setup(c => c.GetLoanCommandLogAsync(Moq.It.IsAny<long?>(), Moq.It.IsAny<string?>(), Moq.It.IsAny<DateTime?>(), Moq.It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(Domain.Common.Result.Success<IReadOnlyList<FineractLoggedCommand>>([])));

        await using (var db = h.Ctx())
            await DrawdownTests.Execution(h, db, cbs.Object).Handle(new ResolveFacilityDrawdownCommand(id, drawdownId, BookingHarness.Officer, "Dayo"));

        Assert.Equal(FacilityDrawdownStatus.AwaitingCoreBankingApproval, (await h.FacilityAsync())!.FindDrawdown(drawdownId)!.Status);
    }

    [Fact]
    public async Task BI_06_A_held_drawdown_stays_waiting_when_the_log_cannot_be_read()
    {
        var (h, id, drawdownId, command) = await HeldDrawdownAsync(nameof(BI_06_A_held_drawdown_stays_waiting_when_the_log_cannot_be_read));
        Assert.True(h.Sim.CheckerReject(command));
        h.Sim.RejectNext("commandlog", System.Net.HttpStatusCode.ServiceUnavailable, "Down for maintenance");

        await ReadBackAsync(h, id, drawdownId);

        Assert.Equal(FacilityDrawdownStatus.AwaitingCoreBankingApproval, (await h.FacilityAsync())!.FindDrawdown(drawdownId)!.Status);
    }

    // ── The nightly reconciliation ────────────────────────────────────────────────────────────────

    private static async Task<int> NightlyAsync(BookingHarness h)
    {
        await using var db = h.Ctx();
        var core = h.Cbs();
        var servicing = new LoanServicingRepository(db);
        var writer = new ServicingPortalEventWriter(servicing, new Persistence.Repositories.Rhshf.RhshfCallbackAttemptRepository(db));
        var sync = new LoanServicingSync(core, servicing, writer, h.Switches, db, new ServicingReadBackSettings(),
            NullLogger<LoanServicingSync>.Instance, () => h.Clock.Now);
        var drawdowns = new FacilityDrawdownExecution(new CreditFacilityRepository(db), new ApprovalRepository(db), h.ApprovalGate(db), core,
            h.Switches, h.RoleRepo(), db, NullLogger<FacilityDrawdownExecution>.Instance, h.Events(db), null, h.Clock, Audit(db));
        var bookings = new ResolveFacilityBookingHandler(new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db), core, h.Switches, db,
            NullLogger<ResolveFacilityBookingHandler>.Instance, h.Events(db), Audit(db));
        var job = new ServicingReconciliationJob(servicing, new CreditFacilityRepository(db), sync, h.Switches, db,
            NullLogger<ServicingReconciliationJob>.Instance, drawdowns: drawdowns, bookings: bookings);
        return await job.SettleCoreBankingHoldsAsync();
    }

    [Fact]
    public async Task BI_06_The_nightly_run_fails_a_drawdown_core_bankings_checker_rejected_and_leaves_a_held_one_waiting()
    {
        var (h, id, drawdownId, command) = await HeldDrawdownAsync(nameof(BI_06_The_nightly_run_fails_a_drawdown_core_bankings_checker_rejected_and_leaves_a_held_one_waiting));

        Assert.Equal(0, await NightlyAsync(h));
        Assert.Equal(FacilityDrawdownStatus.AwaitingCoreBankingApproval, (await h.FacilityAsync())!.FindDrawdown(drawdownId)!.Status);

        Assert.True(h.Sim.CheckerReject(command));
        Assert.Equal(1, await NightlyAsync(h));

        var f = (await h.FacilityAsync())!;
        Assert.Equal(FacilityDrawdownStatus.Failed, f.FindDrawdown(drawdownId)!.Status);
        Assert.Equal(0m, f.CommittedDrawdowns);
        var audit = Assert.Single(await AuditRowsAsync(h), a => a.EntityType == "FacilityDrawdown");
        Assert.Equal("Nightly reconciliation", audit.UserName);
        Assert.Equal(id, f.Id);
    }

    [Fact]
    public async Task BI_06_The_nightly_run_counts_a_drawdown_core_bankings_checker_approved()
    {
        var (h, _, drawdownId, command) = await HeldDrawdownAsync(nameof(BI_06_The_nightly_run_counts_a_drawdown_core_bankings_checker_approved));
        Assert.Null(h.Sim.CheckerApprove(command));

        Assert.Equal(1, await NightlyAsync(h));

        var f = (await h.FacilityAsync())!;
        Assert.Equal(FacilityDrawdownStatus.Confirmed, f.FindDrawdown(drawdownId)!.Status);
        Assert.Equal(Draw, f.DrawnPrincipal);
    }

    [Fact]
    public async Task BI_06_The_nightly_run_leaves_drawdowns_alone_while_partial_drawdowns_are_off()
    {
        var (h, _, drawdownId, command) = await HeldDrawdownAsync(nameof(BI_06_The_nightly_run_leaves_drawdowns_alone_while_partial_drawdowns_are_off));
        Assert.True(h.Sim.CheckerReject(command));
        h.Off(FinancialSwitchNames.FacilityPartialDrawdowns);

        Assert.Equal(0, await NightlyAsync(h));

        Assert.Equal(FacilityDrawdownStatus.AwaitingCoreBankingApproval, (await h.FacilityAsync())!.FindDrawdown(drawdownId)!.Status);
    }

    // ── Bookings core banking holds ───────────────────────────────────────────────────────────────

    private static async Task<BookingHarness> HeldBookingAsync(string name, string held)
    {
        var h = new BookingHarness(name);
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker, FinancialSwitchNames.FacilityBookingReconciliation);
        await h.ApprovedRequestAsync();
        h.Sim.HoldForChecker(held);
        await h.BookAsync();
        Assert.Equal(CreditFacilityStatus.BookingPending, (await h.FacilityAsync())!.Status);
        return h;
    }

    private static async Task<Application.Common.ApplicationResult<FacilityBookingResolutionDto>> ResolveBookingAsync(BookingHarness h)
    {
        await using var db = h.Ctx();
        return await new ResolveFacilityBookingHandler(new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db), h.Cbs(), h.Switches,
                db, NullLogger<ResolveFacilityBookingHandler>.Instance, h.Events(db), Audit(db))
            .Handle(new ResolveFacilityBookingCommand((await h.FacilityAsync())!.Id, BookingHarness.Officer, "Dayo Disbursement"));
    }

    [Fact]
    public async Task BI_06_A_booking_whose_disbursement_core_banking_holds_reads_back_as_held_with_its_age()
    {
        var h = await HeldBookingAsync(nameof(BI_06_A_booking_whose_disbursement_core_banking_holds_reads_back_as_held_with_its_age), "disburse");

        var r = await ResolveBookingAsync(h);

        Assert.True(r.IsSuccess, r.Error);
        Assert.Equal("HeldInCoreBanking", r.Data!.Outcome);
        Assert.Contains("Do not book again", r.Data.NextAction);
        Assert.Equal(CreditFacilityStatus.BookingPending, (await h.FacilityAsync())!.Status);

        await using var db = h.Ctx();
        var dashboard = (await new GetBookingReconciliationDashboardHandler(new BookingReconciliationReader(db), h.Switches)
            .Handle(new GetBookingReconciliationDashboardQuery())).Data!;
        var row = Assert.Single(dashboard.AwaitingCoreBanking, x => x.Status == "Booking held in core banking");
        Assert.False(string.IsNullOrWhiteSpace(row.Waiting));
    }

    [Fact]
    public async Task BI_06_A_booking_whose_held_disbursement_core_bankings_checker_rejected_is_recorded_refused_with_an_audit_row()
    {
        var h = await HeldBookingAsync(nameof(BI_06_A_booking_whose_held_disbursement_core_bankings_checker_rejected_is_recorded_refused_with_an_audit_row), "disburse");
        var loanId = (await h.FacilityAsync())!.CbsLoanId!.Value;
        var command = h.Sim.CommandLog("LOAN", loanId, SimCommandStatus.AwaitingApproval).Single();
        Assert.True(h.Sim.CheckerReject(command.Id));

        var r = await ResolveBookingAsync(h);

        Assert.Equal("RefusedInCoreBanking", r.Data!.Outcome);
        Assert.Contains("continue the same loan", r.Data.NextAction);
        Assert.Single(await AuditRowsAsync(h), a => a.EntityType == "CreditFacility");
        // Booking again continues the same loan; nothing is created twice.
        h.Sim.HoldForChecker("disburse", on: false);
        await h.BookAsync();
        Assert.Equal(1, h.LoanCreates);
        Assert.True((await h.FacilityAsync())!.IsLive);
    }

    [Fact]
    public async Task BI_06_A_booking_whose_loan_creation_core_banking_holds_is_never_read_back_as_no_loan()
    {
        var h = await HeldBookingAsync(nameof(BI_06_A_booking_whose_loan_creation_core_banking_holds_is_never_read_back_as_no_loan), "create");

        var r = await ResolveBookingAsync(h);

        Assert.Equal("HeldInCoreBanking", r.Data!.Outcome);
        Assert.NotEqual(CreditFacilityStatus.BookingFailed, (await h.FacilityAsync())!.Status);

        var command = h.Sim.CommandLog("LOAN", status: SimCommandStatus.AwaitingApproval, actionName: "CREATE").Single();
        Assert.True(h.Sim.CheckerReject(command.Id));
        var after = await ResolveBookingAsync(h);
        Assert.Equal("RefusedInCoreBanking", after.Data!.Outcome);
        Assert.Equal(CreditFacilityStatus.BookingFailed, (await h.FacilityAsync())!.Status);
    }

    [Fact]
    public async Task BI_06_The_nightly_run_records_a_booking_only_once_core_bankings_checker_settled_it()
    {
        var h = await HeldBookingAsync(nameof(BI_06_The_nightly_run_records_a_booking_only_once_core_bankings_checker_settled_it), "disburse");
        var attempts = (await h.FacilityAsync())!.Attempts.Count;

        await NightlyAsync(h);
        Assert.Equal(attempts, (await h.FacilityAsync())!.Attempts.Count);

        var loanId = (await h.FacilityAsync())!.CbsLoanId!.Value;
        Assert.Null(h.Sim.CheckerApprove(h.Sim.CommandLog("LOAN", loanId, SimCommandStatus.AwaitingApproval).Single().Id));
        await NightlyAsync(h);

        Assert.True((await h.FacilityAsync())!.IsLive);
    }

    // ── Reading core banking's command log ────────────────────────────────────────────────────────

    [Fact]
    public void The_command_log_is_read_with_its_processing_result_time_and_externalId()
    {
        const string body = """
            [{"id":41,"actionName":"DISBURSE","entityName":"LOAN","resourceId":9000,"maker":"mk","madeOnDate":1765098000000,
              "checker":"ck","checkedOnDate":1765101600000,"processingResult":"rejected","commandAsJson":"{\"externalId\":\"DRAW-1\",\"transactionAmount\":5}"},
             {"id":42,"actionName":"DISBURSE","entityName":"LOAN","resourceId":9000,"madeOnDate":"2026-12-07T10:00:00Z","processingResult":"Awaiting Approval",
              "commandAsJson":"{\"externalId\":\"DRAW-2\"}"},
             {"id":43,"actionName":"APPROVE","entityName":"LOAN","resourceId":9000,"processingResult":"processed"}]
            """;

        var log = FineractDirectService.ParseCommandLog(body);

        Assert.Equal(3, log.Count);
        Assert.Equal(FineractCommandState.Rejected, log[0].State);
        Assert.Equal("DRAW-1", log[0].ExternalId);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1765098000000).UtcDateTime, log[0].MadeOnUtc);
        Assert.Equal("ck", log[0].Checker);
        Assert.Equal(FineractCommandState.AwaitingApproval, log[1].State);
        Assert.Equal(new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc), log[1].MadeOnUtc);
        Assert.Equal(FineractCommandState.Processed, log[2].State);
        Assert.Null(log[2].ExternalId);
        Assert.Equal(FineractHeldCommandOutcome.Rejected, FineractHeldCommands.Find(log, "DRAW-1").Outcome);
        Assert.Equal(FineractHeldCommandOutcome.StillHeld, FineractHeldCommands.Find(log, "DRAW-2").Outcome);
        Assert.Equal(FineractHeldCommandOutcome.NotInLog, FineractHeldCommands.Find(log, "DRAW-3").Outcome);
    }

    [Fact]
    public void A_resend_held_again_after_a_rejection_counts_as_still_held()
    {
        FineractLoggedCommand C(long id, FineractCommandState s) => new(id, "DISBURSE", "LOAN", 1, s, null, null, null, null, null, "DRAW-1");

        Assert.Equal(FineractHeldCommandOutcome.StillHeld,
            FineractHeldCommands.Find([C(1, FineractCommandState.Rejected), C(2, FineractCommandState.AwaitingApproval)], "DRAW-1").Outcome);
        Assert.Equal(FineractHeldCommandOutcome.Approved,
            FineractHeldCommands.Find([C(1, FineractCommandState.Rejected), C(2, FineractCommandState.Processed)], "DRAW-1").Outcome);
    }

    [Fact]
    public async Task The_simulator_lists_parked_commands_and_the_crms_reads_them()
    {
        var sim = new CoreBankingSimulator();
        sim.AddLoanProduct(1, "P", 9m);
        var client = sim.AddClient("C");
        var loan = sim.CreateLoan(client.Id, 1, 1000m, 6, 1, 9m, sim.Today, sim.Today, "L-1", null, false).Value!;
        sim.Approve(loan.Id, sim.Today, null);
        sim.HoldForChecker("disburse");
        var cbs = sim.CreateFineractDirectService();

        var sent = await cbs.DisburseTrancheAsync(new FineractTrancheRequest(loan.Id, 400m, sim.Today, "DRAW-X"));
        var log = await cbs.GetLoanCommandLogAsync(loan.Id);

        Assert.True(sent.Value.AwaitingCoreBankingApproval);
        var held = Assert.Single(log.Value);
        Assert.Equal(FineractCommandState.AwaitingApproval, held.State);
        Assert.Equal("DRAW-X", held.ExternalId);
        Assert.Empty(sim.TransactionsOf(loan.Id));
    }
}
