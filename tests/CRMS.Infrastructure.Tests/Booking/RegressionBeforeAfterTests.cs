using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 BK-26, BK-27, AC-17: the booking work leaves every existing record it does not own exactly as it was:
/// the case's EOP, financing and supplier records, another loan's facility and its booking history, and the seeded
/// configuration on a second start.
/// </summary>
public class RegressionBeforeAfterTests
{
    private sealed record CaseSnapshot(decimal TotalEop, decimal? ApprovedEopTotal, int EopLines, int FinancingLines, int FinancingEops,
        decimal FinancingEopTotal, decimal? ApprovedAmount, string Programme, string Session);

    private sealed record FacilitySnapshot(Guid Id, int Version, CreditFacilityStatus Status, decimal Approved, decimal? Booked, decimal? Drawn,
        long? LoanId, int Attempts, DateTime UpdatedAt);

    private static CaseSnapshot Snap(Domain.Aggregates.Rhshf.RhshfCreditProfile p) => new(p.TotalEopValue, p.ApprovedEopTotal, p.EopLines.Count,
        p.FinancingLines.Count, p.FinancingEops.Count, p.FinancingEops.Sum(e => e.ApprovedTotal), p.ApprovedAmount, p.ProgrammeCode, p.SessionCode);

    private static FacilitySnapshot Snap(CreditFacility f) => new(f.Id, f.Version, f.Status, f.ApprovedAmount, f.BookedPrincipal, f.DrawnPrincipal,
        f.CbsLoanId, f.Attempts.Count, f.UpdatedAt);

    [Fact]
    public async Task BK_26_BK_27_Booking_requests_approvals_drawdowns_and_bookings_leave_every_other_record_unchanged()
    {
        var h = new BookingHarness(nameof(BK_26_BK_27_Booking_requests_approvals_drawdowns_and_bookings_leave_every_other_record_unchanged));
        await DrawdownTests.SeedBelowEopAsync(h);
        // Another case's loan, booked before any of this.
        Guid otherId;
        await using (var db = h.Ctx())
        {
            var other = FacilityTestCases.RhshfDisbursed(5001, "LN-005001");
            db.RhshfCreditProfiles.Add(other);
            var f = CreditFacility.Create(FacilityOrigins.ForRhshf(other, 1, FacilityTestCases.RhshfAmount, null, null)).Value;
            f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: 5001,
                CbsLoanAccountNumber: "LN-005001", Principal: FacilityTestCases.RhshfAmount, DisbursedOn: new DateOnly(2026, 10, 1)));
            db.CreditFacilities.Add(f);
            await db.SaveChangesAsync();
            otherId = f.Id;
        }
        CaseSnapshot caseBefore;
        FacilitySnapshot otherBefore;
        await using (var db = h.Ctx())
        {
            caseBefore = Snap((await new Persistence.Repositories.Rhshf.RhshfCreditProfileRepository(db).GetByIdAsync(h.ProfileId))!);
            otherBefore = Snap((await new Persistence.Repositories.Servicing.CreditFacilityRepository(db).GetByIdAsync(otherId))!);
        }

        h.On(FinancialSwitchNames.FacilityBookingMakerChecker, FinancialSwitchNames.FacilityPartialDrawdowns,
            FinancialSwitchNames.FacilityBookingReadinessGate, FinancialSwitchNames.FacilityBookingEvents, FinancialSwitchNames.ServicingPortalEventsEnabled);
        await h.ApprovedRequestAsync(basis: FacilityDrawdownBasis.Progressive);
        Assert.True((await h.BookAsync()).IsSuccess);

        await using (var db = h.Ctx())
        {
            var caseAfter = Snap((await new Persistence.Repositories.Rhshf.RhshfCreditProfileRepository(db).GetByIdAsync(h.ProfileId))!);
            var otherAfter = Snap((await new Persistence.Repositories.Servicing.CreditFacilityRepository(db).GetByIdAsync(otherId))!);
            Assert.Equal(caseBefore, caseAfter);
            Assert.Equal(otherBefore, otherAfter);
            // Nothing was posted against the other loan in core banking either.
            Assert.DoesNotContain(h.Sim.Calls, c => c.Path.StartsWith("loans/5001", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task AC_17_A_second_start_changes_no_seeded_switch_or_approved_matrix_rule()
    {
        var h = new BookingHarness(nameof(AC_17_A_second_start_changes_no_seeded_switch_or_approved_matrix_rule));
        await h.SeedAsync();
        List<(string Name, bool On)> switchesBefore;
        string matrixBefore;
        await using (var db = h.Ctx())
        {
            switchesBefore = (await db.FinancialSwitches.AsNoTracking().ToListAsync()).Select(s => (s.Name, s.IsOn)).OrderBy(s => s.Name).ToList();
            matrixBefore = (await db.ApprovalMatrixVersions.AsNoTracking().SingleAsync()).RulesJson;
        }

        await using (var db = h.Ctx())
        {
            await ServicingControlsSeeder.SeedAsync(db, NullLogger.Instance);
            await ApprovalMatrixSeeder.SeedAsync(db, NullLogger.Instance);
        }

        await using var read = h.Ctx();
        Assert.Equal(switchesBefore, (await read.FinancialSwitches.AsNoTracking().ToListAsync()).Select(s => (s.Name, s.IsOn)).OrderBy(s => s.Name).ToList());
        Assert.All(switchesBefore.Where(s => s.Name.StartsWith("FacilityBooking") || s.Name is FinancialSwitchNames.FacilityPartialDrawdowns
            or FinancialSwitchNames.RhshfOfferBelowEop), s => Assert.False(s.On));
        Assert.Equal(matrixBefore, (await read.ApprovalMatrixVersions.AsNoTracking().SingleAsync()).RulesJson);
    }
}
