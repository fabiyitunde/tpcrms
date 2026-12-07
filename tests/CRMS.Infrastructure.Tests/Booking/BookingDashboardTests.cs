using System.Net;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 FR-017: the booking reconciliation dashboard's ten views, each line naming the responsible system,
/// the owner, the reason and the next action; and the approval matrix's booking actions (BD-02, BD-10).
/// </summary>
public class BookingDashboardTests
{
    private static async Task<BookingReconciliationDashboard> ReadAsync(BookingHarness h)
    {
        await using var db = h.Ctx();
        return (await new GetBookingReconciliationDashboardHandler(new BookingReconciliationReader(db), h.Switches)
            .Handle(new GetBookingReconciliationDashboardQuery())).Data!;
    }

    private static void Explained(IEnumerable<BookingDashboardRow> rows) => Assert.All(rows, r =>
    {
        Assert.False(string.IsNullOrWhiteSpace(r.ResponsibleSystem));
        Assert.False(string.IsNullOrWhiteSpace(r.Owner));
        Assert.False(string.IsNullOrWhiteSpace(r.Reason));
        Assert.False(string.IsNullOrWhiteSpace(r.NextAction));
    });

    [Fact]
    public async Task FR_017_With_the_switch_off_the_dashboard_shows_nothing()
    {
        var h = new BookingHarness(nameof(FR_017_With_the_switch_off_the_dashboard_shows_nothing));
        await h.SeedAsync();

        var d = await ReadAsync(h);

        Assert.False(d.Enabled);
        Assert.Empty(d.OffersAwaitingBooking);
    }

    [Fact]
    public async Task FR_017_A_case_moves_through_the_views_from_awaiting_booking_to_booked_and_undrawn()
    {
        var h = new BookingHarness(nameof(FR_017_A_case_moves_through_the_views_from_awaiting_booking_to_booked_and_undrawn));
        await DrawdownTests.SeedBelowEopAsync(h);
        h.On(FinancialSwitchNames.FacilityBookingReconciliation, FinancialSwitchNames.FacilityBookingMakerChecker, FinancialSwitchNames.FacilityPartialDrawdowns);

        var awaitingOffer = await ReadAsync(h);
        var raised = await h.RaiseAsync(basis: FacilityDrawdownBasis.Progressive);
        var awaitingApproval = await ReadAsync(h);
        await h.DecideAsync(raised.Data!.Id, approve: true);
        var awaitingCbs = await ReadAsync(h);
        await h.BookAsync();
        var booked = await ReadAsync(h);

        Assert.True(awaitingOffer.Enabled);
        Assert.Single(awaitingOffer.OffersAwaitingBooking, r => r.SourceId == h.ProfileId);
        Explained(awaitingOffer.OffersAwaitingBooking);
        Assert.Empty(awaitingApproval.OffersAwaitingBooking);
        var waiting = Assert.Single(awaitingApproval.RequestsAwaitingApproval);
        Assert.Equal(BookingDashboardText.BookingChecker, waiting.Owner);
        Explained(awaitingApproval.RequestsAwaitingApproval);
        Assert.Single(awaitingCbs.AwaitingCoreBanking);
        Explained(awaitingCbs.AwaitingCoreBanking);
        Assert.Single(booked.ConfirmedBooked);
        var undrawn = Assert.Single(booked.ApprovedUndrawn);
        Assert.Equal(DrawdownTests.Offer, undrawn.Amount);
        Explained(booked.ConfirmedBooked.Concat(booked.ApprovedUndrawn));
    }

    [Fact]
    public async Task FR_017_Unclear_outcomes_drawdowns_to_reconcile_duplicates_unmatched_loans_and_programme_differences_are_shown()
    {
        var h = new BookingHarness(nameof(FR_017_Unclear_outcomes_drawdowns_to_reconcile_duplicates_unmatched_loans_and_programme_differences_are_shown));
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingReconciliation, FinancialSwitchNames.FacilityBookingMakerChecker);
        await h.ApprovedRequestAsync();
        h.Sim.TimeoutAfterCommit("disburse");
        for (var i = 0; i < 10; i++) h.Sim.RejectNext("read", HttpStatusCode.ServiceUnavailable, "down");
        await h.BookAsync();
        h.Sim.ClearFaults();

        await using (var db = h.Ctx())
        {
            var f = await db.CreditFacilities.Include(x => x.Attempts).Include(x => x.Drawdowns).SingleAsync();
            // Core banking also answered with another loan this facility does not hold, and a drawdown awaits its answer.
            f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.OutcomeUnconfirmed, BookingHarness.Officer, null, CbsLoanId: 999_001));
            db.ServicingReconciliationExceptions.Add(ServicingReconciliationException.Open(f.Id, f.FacilityReference,
                ServicingExceptionType.FacilityProgrammeMismatch, ServicingExceptionSeverity.High, "RH-SHF-DRY-2026", "CPF-2026",
                "The facility's programme differs from the case's.", null, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var d = await ReadAsync(h);

        Assert.NotEmpty(d.FailedOrUncertain);
        Assert.Contains(d.FailedOrUncertain, r => r.NextAction.Contains("Resolve"));
        Assert.Single(d.DuplicateBookingExceptions);
        Assert.Contains(d.UnmatchedCoreBankingLoans, r => r.Reason.Contains("999001"));
        Assert.Single(d.ProgrammeDiscrepancies);
        Explained(d.FailedOrUncertain.Concat(d.DuplicateBookingExceptions).Concat(d.UnmatchedCoreBankingLoans).Concat(d.ProgrammeDiscrepancies));
    }

    [Fact]
    public async Task FR_017_A_drawdown_sent_but_not_confirmed_waits_under_utilisation_to_reconcile()
    {
        var h = new BookingHarness(nameof(FR_017_A_drawdown_sent_but_not_confirmed_waits_under_utilisation_to_reconcile));
        await DrawdownTests.SeedBelowEopAsync(h);
        h.On(FinancialSwitchNames.FacilityBookingReconciliation, FinancialSwitchNames.FacilityBookingMakerChecker, FinancialSwitchNames.FacilityPartialDrawdowns);
        await h.ApprovedRequestAsync(basis: FacilityDrawdownBasis.Progressive);
        await h.BookAsync();
        await using (var db = h.Ctx())
        {
            var f = await db.CreditFacilities.Include(x => x.Attempts).Include(x => x.Drawdowns).SingleAsync();
            var d = f.RequestDrawdown(100_000_000m, new DateOnly(2026, 12, 7), "FIN-78-001", BookingHarness.Officer, "Dayo", DateTime.UtcNow).Value;
            f.ChangeDrawdown(d.Id, x => x.Approve(BookingHarness.Gm, "Gbenga", DateTime.UtcNow));
            f.ChangeDrawdown(d.Id, x => x.MarkSubmitted(BookingHarness.Officer, DateTime.UtcNow));
            f.ChangeDrawdown(d.Id, x => x.MarkUnconfirmed("Core banking did not answer."));
            await db.SaveChangesAsync();
        }

        var view = await ReadAsync(h);

        var row = Assert.Single(view.UtilisationAwaitingReconciliation);
        Assert.Equal(BookingDashboardText.CoreBanking, row.ResponsibleSystem);
        Assert.NotNull(row.DrawdownId);
        Explained(view.UtilisationAwaitingReconciliation);
    }

    [Fact]
    public async Task BD_02_An_environment_approved_before_the_booking_actions_routes_them_by_their_default_and_writes_no_version()
    {
        var h = new BookingHarness(nameof(BD_02_An_environment_approved_before_the_booking_actions_routes_them_by_their_default_and_writes_no_version));
        string rulesBefore;
        await using (var db = h.Ctx())
        {
            // An environment seeded before CRMSQA#7: v1 holds every rule but the booking ones.
            var v1 = ApprovalMatrixVersion.SeedStarting(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
            var old = ApprovalMatrixVersion.StartingRules().Where(r => r.Action is not (ApprovalActionType.FacilityBooking
                or ApprovalActionType.FacilityDrawdown or ApprovalActionType.HistoricalFacilityLink)).ToList();
            Servicing.FacilityTestCases.Set(v1, nameof(ApprovalMatrixVersion.RulesJson), ApprovalMatrixVersion.Serialise(old));
            db.ApprovalMatrixVersions.Add(v1);
            await db.SaveChangesAsync();
            rulesBefore = v1.RulesJson;
        }

        await using (var db = h.Ctx()) await ApprovalMatrixSeeder.SeedAsync(db, NullLogger.Instance);
        await using (var db = h.Ctx()) await ApprovalMatrixSeeder.SeedAsync(db, NullLogger.Instance);

        // Nothing written: no system version, no rule of the approved version touched.
        await using var read = h.Ctx();
        var only = Assert.Single(await read.ApprovalMatrixVersions.ToListAsync());
        Assert.Equal(ApprovalMatrixStatus.Active, only.Status);
        Assert.Equal(rulesBefore, only.RulesJson);

        // The engine routes the new actions by their seeded default, read at the time, under the version in force.
        var (booking, isDefault) = only.FindOrDefault(ApprovalActionType.FacilityBooking, "RH-SHF-DRY-2026", 51_500_000m);
        Assert.True(isDefault);
        Assert.Equal([ApprovalStage.FinancialControlChecker], booking!.Stages);
        Assert.False(booking.EvidenceRequired);
        var route = await h.Routing(read).RouteAsync(ApprovalActionType.FacilityDrawdown, "RH-SHF-DRY-2026", 1_000_000m);
        Assert.True(route.IsSuccess, route.IsFailure ? route.Error : null);
        Assert.Equal(only.Version, route.Value.MatrixVersion);
        Assert.Equal([ApprovalStage.FinancialControlChecker], route.Value.Stages);
        // An action the approved version names keeps its approved rule, never a default.
        Assert.False(only.FindOrDefault(ApprovalActionType.GrainOffset, null, 1m).IsDefault);

        // Approval Matrix shows them as defaults not yet in an approved version.
        var view = await new Application.Approvals.GetApprovalMatrixHandler(new ApprovalRepository(read), h.Policy(read), h.Switches, h.Clock)
            .Handle(new Application.Approvals.GetApprovalMatrixQuery());
        var defaults = view.Data!.InForce!.Rules.Where(r => r.IsDefault).Select(r => r.Action).OrderBy(a => a).ToList();
        Assert.Equal([nameof(ApprovalActionType.FacilityBooking), nameof(ApprovalActionType.FacilityDrawdown),
            nameof(ApprovalActionType.HistoricalFacilityLink)], defaults);
        Assert.DoesNotContain(view.Data.Versions.Single().Rules, r => r.IsDefault);
        Assert.Equal(Domain.Constants.Roles.GMFinance, ApprovalRoles.RoleFor(ApprovalStage.FinancialControlChecker, ApprovalActionType.FacilityDrawdown));
        Assert.Equal(Domain.Constants.Roles.FinancialControlChecker,
            ApprovalRoles.RoleFor(ApprovalStage.FinancialControlChecker, ApprovalActionType.HistoricalFacilityLink));
    }
}
