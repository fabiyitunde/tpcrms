using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Application.Servicing.Statements;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Booking;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Historical;

/// <summary>
/// A facility linked to an existing core banking loan through the Wave B FR-016 link before Wave D recorded no opening-balance
/// status. The Wave D migration back-fills it to UnderCertification (proven on TEST: check AB); until then, and for any row the
/// back-fill missed, every reader takes such a facility as under certification, never as one the CRMS booked itself.
/// </summary>
public class WaveBLinkedFacilityTests
{
    /// <summary>A loan linked through the Wave B link, with its opening-balance status taken back to NULL as a pre-Wave D row has it.</summary>
    private static async Task<(HistoricalHarness H, SimLoanRef Loan, Guid FacilityId)> WaveBLinkAsync(string name)
    {
        var h = await HistoricalHarness.StartAsync(name);
        h.B.On(FinancialSwitchNames.ServicingPortalEventsEnabled, FinancialSwitchNames.ServicingReadBackEnabled);
        var loan = h.WetSeasonLoan();
        h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        Guid facilityId;
        await using (var db = h.Ctx())
        {
            var asked = await new RequestHistoricalFacilityLinkHandler(h.B.Origins(db), new CreditFacilityRepository(db), h.B.Cbs(),
                    h.B.CreateApproval(db), h.B.SubmitApproval(db), h.Switches, h.B.RoleRepo(), db)
                .Handle(new RequestHistoricalFacilityLinkCommand(FacilityTrack.Rhshf, h.ProfileId, 1, loan.Id, "Wet Season loan", BookingHarness.Officer, "Dayo"));
            Assert.True(asked.IsSuccess, asked.Error);
            var linked = await new DecideHistoricalFacilityLinkHandler(new ApprovalRepository(db), h.B.DecideApproval(db), h.B.ApprovalGate(db),
                    new CreditFacilityRepository(db), h.B.Cbs(), h.Switches, db)
                .Handle(new DecideHistoricalFacilityLinkCommand(asked.Data!.Id, true, null, BookingHarness.FcChecker, "Funmi"));
            Assert.True(linked.IsSuccess, linked.Error);
            facilityId = linked.Data!.FacilityId;
        }
        await using (var db = h.Ctx())
        {
            var f = await db.CreditFacilities.SingleAsync(x => x.Id == facilityId);
            db.Entry(f).Property(nameof(CreditFacility.OpeningBalanceStatus)).CurrentValue = null;
            await db.SaveChangesAsync();
        }
        return (h, new SimLoanRef(loan.Id), facilityId);
    }

    private sealed record SimLoanRef(long Id);

    [Fact]
    public async Task FR_016_and_H_PANEL_a_pre_Wave_D_link_reads_as_under_certification_in_the_facility_the_statements_and_the_portfolio()
    {
        var (h, _, facilityId) = await WaveBLinkAsync(nameof(FR_016_and_H_PANEL_a_pre_Wave_D_link_reads_as_under_certification_in_the_facility_the_statements_and_the_portfolio));

        var f = (await h.FacilityAsync())!;
        Assert.Null(f.OpeningBalanceStatus);
        Assert.True(f.LinkedToExistingLoan);
        Assert.False(f.BookedThroughCrms);
        Assert.Equal(FacilityOpeningBalanceStatus.UnderCertification, f.OpeningStanding);
        Assert.Equal("UNDER_CERTIFICATION", PortalOpeningStatusDto.Of(f)!.Status);

        // The statements (LR-016) and portfolio (LR-017) read it alike.
        await using var db = h.Ctx();
        var reader = new HistoricalOpeningCertificationReader(db);
        Assert.Equal(OpeningBalanceCertificationState.UnderCertification, (await reader.GetAsync(facilityId))!.State);
        Assert.Equal(PortfolioOpeningStatus.Uncertified, (await reader.GetAsync([facilityId]))[facilityId]);
    }

    [Fact]
    public async Task FR_016_a_pre_Wave_D_link_raises_no_loan_reference_difference_on_the_nightly_read()
    {
        var (h, _, facilityId) = await WaveBLinkAsync(nameof(FR_016_a_pre_Wave_D_link_raises_no_loan_reference_difference_on_the_nightly_read));

        await h.ReadBackAsync(facilityId);

        await using var db = h.Ctx();
        Assert.DoesNotContain(await db.ServicingReconciliationExceptions.AsNoTracking().Where(x => x.FacilityId == facilityId).ToListAsync(),
            x => x.ExceptionType == ServicingExceptionType.LoanReferenceMismatch);
    }

    [Fact]
    public async Task HIST_001_and_FR_016_a_pre_Wave_D_link_is_discovered_certified_and_activated_as_historical_not_refused_as_booked_by_the_CRMS()
    {
        var (h, loan, facilityId) = await WaveBLinkAsync(nameof(HIST_001_and_FR_016_a_pre_Wave_D_link_is_discovered_certified_and_activated_as_historical_not_refused_as_booked_by_the_CRMS));

        var o = await h.DiscoveredAsync();
        // Named by its loan too, it is the same onboarding: never refused as booked through the CRMS.
        var byLoan = await h.DiscoverLoanAsync(loan.Id);
        Assert.True(byLoan.IsSuccess, byLoan.Error);
        Assert.Equal(o.Id, byLoan.Data!.Id);
        await h.ReconstructedAsync(o.Id);
        await h.CertifyAsync(o.Id);
        var activated = await h.ActivatedAsync(o.Id);

        Assert.Equal(facilityId, activated.FacilityId);
        Assert.Equal(FacilityOpeningBalanceStatus.Certified, (await h.FacilityAsync())!.OpeningBalanceStatus);
    }
}
