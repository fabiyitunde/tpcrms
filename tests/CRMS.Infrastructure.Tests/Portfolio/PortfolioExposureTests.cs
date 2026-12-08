using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Tests.Servicing;
using static CRMS.Infrastructure.Tests.Portfolio.PortfolioHarness;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>
/// CRMS-LR-017 exposure (EXP-001..008), legal-borrower attribution, and the modules built on them (A executive, B programme, C geography,
/// F concentration, H exceptions). Every figure comes from core banking's balance as the CRMS last read it.
/// </summary>
public class PortfolioExposureTests
{
    [Fact]
    public async Task EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_one_facility_shows_approved_drawn_outstanding_and_obligation_apart()
    {
        var h = new PortfolioHarness(nameof(EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_one_facility_shows_approved_drawn_outstanding_and_obligation_apart));
        var f = h.Facility("RHSHF-0001", 10_000_000m, 10_000_000m);
        h.Balance(f, 7_500_000m, drawn: 10_000_000m, interestUnpaid: 300_000m, fees: 20_000m, penalties: 5_000m);

        var s = await h.SnapshotAsync();
        var row = h.Row(s.Id, f);

        Assert.Equal(PortfolioExposureStatus.Included, row.ExposureStatus);
        Assert.Equal(10_000_000m, row.ApprovedLimit);          // EXP-001
        Assert.Equal(10_000_000m, row.DrawnPrincipal);         // EXP-002, core banking's disbursed figure
        Assert.Equal(7_500_000m, row.OutstandingPrincipal);    // EXP-003
        Assert.Equal(300_000m, row.InterestOutstanding);
        Assert.Equal(25_000m, row.ChargesOutstanding);
        Assert.Equal(7_825_000m, row.TotalObligation);         // EXP-005: principal + posted unpaid interest + charges
        Assert.Equal(0m, row.UndrawnCommitment);
        Assert.NotNull(row.ProjectionId);                      // DOD-01: built on the CRMS's read of core banking

        var summary = await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None));
        var ngn = Assert.Single(summary.ByCurrency);
        Assert.Equal(1, summary.TotalFacilities);
        Assert.Equal(10_000_000m, ngn.ApprovedLimit);
        Assert.Equal(10_000_000m, ngn.DrawnPrincipal);
        Assert.Equal(7_500_000m, ngn.OutstandingPrincipal);
        Assert.Contains("Core banking", summary.Provenance.Source);
    }

    [Fact]
    public async Task PORT_002_P_MOD_A_and_P_PHASE_1_several_facilities_add_up_and_the_executive_overview_counts_borrowers_once()
    {
        var h = new PortfolioHarness(nameof(PORT_002_P_MOD_A_and_P_PHASE_1_several_facilities_add_up_and_the_executive_overview_counts_borrowers_once));
        var a = h.Facility("RHSHF-0001", 10_000_000m, 10_000_000m, borrowerId: "FAC-1");
        var b = h.Facility("RHSHF-0002", 5_000_000m, 5_000_000m, borrowerId: "FAC-1");
        var c = h.Facility("NAMP-0001", 4_000_000m, 4_000_000m, programme: "NAMP", track: FacilityTrack.Namp, type: FacilityBorrowerType.Individual, borrowerId: "CUST-9");
        h.Balance(a, 8_000_000m);
        h.Balance(b, 5_000_000m);
        h.Balance(c, 3_000_000m);

        var s = await h.SnapshotAsync();
        var summary = await h.Ok(h.Queries.GetSummaryAsync(Exec, "MD", PortfolioFilterInput.None));
        var ngn = Assert.Single(summary.ByCurrency);

        Assert.Equal(3, s.Facilities);
        Assert.Equal(3, ngn.Facilities);
        Assert.Equal(2, ngn.Borrowers);                         // two facilities, one FAC
        Assert.Equal(19_000_000m, ngn.ApprovedLimit);
        Assert.Equal(19_000_000m, ngn.DrawnPrincipal);
        Assert.Equal(16_000_000m, ngn.OutstandingPrincipal);
        Assert.Equal("Clean", summary.Provenance.ReconciliationStatus);

        // Module B: exposure by programme.
        var byProgramme = await h.Ok(h.Queries.GetBreakdownAsync(Exec, "MD", "programme", PortfolioFilterInput.None));
        Assert.Equal(13_000_000m, byProgramme.Groups.Single(g => g.Key == "RHSHF").Figures.OutstandingPrincipal);
        Assert.Equal(3_000_000m, byProgramme.Groups.Single(g => g.Key == "NAMP").Figures.OutstandingPrincipal);
    }

    [Fact]
    public async Task PORT_003_and_EXP_004_an_approved_facility_not_disbursed_is_an_undrawn_commitment_never_drawn()
    {
        var h = new PortfolioHarness(nameof(PORT_003_and_EXP_004_an_approved_facility_not_disbursed_is_an_undrawn_commitment_never_drawn));
        var f = h.Facility("RHSHF-0003", 8_000_000m, drawn: null);

        var s = await h.SnapshotAsync();
        var row = h.Row(s.Id, f);

        Assert.Equal(PortfolioExposureStatus.NotDrawn, row.ExposureStatus);
        Assert.Equal(0m, row.DrawnPrincipal);
        Assert.Equal(0m, row.OutstandingPrincipal);
        Assert.Equal(8_000_000m, row.UndrawnCommitment);
        Assert.False(row.ParEligible);
        var ngn = Assert.Single((await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None))).ByCurrency);
        Assert.Equal(8_000_000m, ngn.ApprovedLimit);
        Assert.Equal(0m, ngn.DrawnPrincipal);
        Assert.Equal(8_000_000m, ngn.UndrawnCommitment);
    }

    [Fact]
    public async Task PORT_004_and_EXP_004_a_partly_disbursed_facility_shows_what_was_drawn_and_what_is_still_undrawn()
    {
        var h = new PortfolioHarness(nameof(PORT_004_and_EXP_004_a_partly_disbursed_facility_shows_what_was_drawn_and_what_is_still_undrawn));
        var f = h.Facility("RHSHF-0004", 10_000_000m, 6_000_000m);
        h.Balance(f, 6_000_000m, drawn: 6_000_000m);

        var row = h.Row((await h.SnapshotAsync()).Id, f);

        Assert.Equal(6_000_000m, row.DrawnPrincipal);
        Assert.Equal(4_000_000m, row.UndrawnCommitment);
        Assert.Equal(10_000_000m, row.ApprovedLimit);
    }

    [Fact]
    public async Task PORT_005_PORT_006_PORT_007_and_DOD_06_exposure_falls_only_on_a_confirmed_repayment_and_is_restored_by_its_reversal()
    {
        var h = new PortfolioHarness(nameof(PORT_005_PORT_006_PORT_007_and_DOD_06_exposure_falls_only_on_a_confirmed_repayment_and_is_restored_by_its_reversal));
        var f = h.Facility("RHSHF-0005", 10_000_000m, 10_000_000m);
        h.Disbursement(f, 10_000_000m, new DateOnly(2026, 9, 1));
        h.Balance(f, 10_000_000m, readAt: Now.AddDays(-3));

        // PORT-006: a repayment reserved but not posted is pending: core banking's balance, and so the exposure, is unchanged.
        h.Db.RepaymentReservations.Add(RepaymentReservation.Make(f.Id, ReservationChannel.Cash, "src-1", 1_000_000m, "NGN", "FirstToReserve", 0, "FullOutstanding",
            10_000_000m, 0m, Now.AddDays(-3)));
        h.Db.SaveChanges();
        var before = h.Row((await h.SnapshotAsync(Today.AddDays(-3))).Id, f);
        Assert.Equal(10_000_000m, before.OutstandingPrincipal);
        Assert.Equal(1_000_000m, h.Recovery(before.PortfolioSnapshotId, f).PendingAmount);
        Assert.Equal(0m, h.Recovery(before.PortfolioSnapshotId, f).NetRecovered);

        // PORT-005: core banking posts it; its balance falls and the exposure with it.
        var paid = h.Repayment(f, 1_000_000m, Today.AddDays(-2), RepaymentChannel.Teller);
        h.Balance(f, 9_000_000m, readAt: Now.AddDays(-2));
        var after = h.Row((await h.SnapshotAsync(Today.AddDays(-2))).Id, f);
        Assert.Equal(9_000_000m, after.OutstandingPrincipal);

        // PORT-007: core banking reverses it; the balance is restored and the reversal shows as reversed.
        h.Reverse(paid, Now.AddDays(-1));
        h.Balance(f, 10_000_000m, readAt: Now.AddHours(-2), reversed: 1_000_000m);
        var restored = await h.SnapshotAsync();
        Assert.Equal(10_000_000m, h.Row(restored.Id, f).OutstandingPrincipal);
        var rec = h.Recovery(restored.Id, f);
        Assert.Equal(1_000_000m, rec.ReversedRecoveries);
        Assert.Equal(0m, rec.NetRecovered);
    }

    [Fact]
    public async Task PORT_017_PORT_018_and_DOD_07_a_certified_historical_loan_counts_from_its_opening_and_an_uncertified_one_is_held_out()
    {
        var h = new PortfolioHarness(nameof(PORT_017_PORT_018_and_DOD_07_a_certified_historical_loan_counts_from_its_opening_and_an_uncertified_one_is_held_out));
        var certified = h.Facility("WET-0001", 3_000_000m, 3_000_000m);
        var uncertified = h.Facility("WET-0002", 2_000_000m, 2_000_000m);
        h.Balance(certified, 1_200_000m);
        h.Balance(uncertified, 900_000m);
        h.Opening.Status[certified.Id] = PortfolioOpeningStatus.Certified;
        h.Opening.Status[uncertified.Id] = PortfolioOpeningStatus.Uncertified;

        var s = await h.SnapshotAsync();
        var summary = await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None));

        Assert.Equal(PortfolioExposureStatus.Included, h.Row(s.Id, certified).ExposureStatus);
        Assert.Equal(PortfolioExposureStatus.HeldUncertified, h.Row(s.Id, uncertified).ExposureStatus);
        Assert.Equal(1_200_000m, summary.ByCurrency.Single().OutstandingPrincipal);
        Assert.Equal(1, summary.HeldUncertifiedFacilities);
        Assert.Contains(summary.Provenance.Warnings, w => w.Contains("held out"));
        Assert.Contains(summary.Checks, c => c.Name == "Historical opening balances" && c.Actual == "1");
    }

    [Fact]
    public async Task PORT_018_a_loan_linked_from_core_banking_is_held_until_certified_by_default()
    {
        var h = new PortfolioHarness(nameof(PORT_018_a_loan_linked_from_core_banking_is_held_until_certified_by_default),
            opening: null);
        var linked = h.Facility("WET-0003", 2_000_000m, null);
        linked.LinkExistingLoan(555, "000555", null, 2_000_000m, 2_000_000m, new DateOnly(2025, 6, 1), CreditFacilityStatus.Active, Admin, "Admin", Now.AddDays(-10));
        await h.Db.SaveChangesAsync();
        h.Balance(linked, 1_000_000m);
        var snapshots = new PortfolioSnapshotService(h.Repo, h.Access,
            new CRMS.Application.Servicing.ServicingPolicyService(new CRMS.Infrastructure.Persistence.Repositories.ServicingPolicyRepository(h.Db),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<CRMS.Application.Servicing.ServicingPolicyService>.Instance),
            new CRMS.Infrastructure.Persistence.Repositories.Servicing.HistoricalOpeningCertificationReader(h.Db), Microsoft.Extensions.Logging.Abstractions.NullLogger<PortfolioSnapshotService>.Instance);

        var s = await h.Ok(snapshots.BuildAsync(null, PortfolioSnapshotTrigger.Manual, Risk, "Risk"));

        Assert.Equal(PortfolioExposureStatus.HeldUncertified, h.Row(s.Id, linked).ExposureStatus);
        Assert.Equal(1, s.Held);
    }

    [Fact]
    public async Task P_ATTR_PORT_019_PORT_020_and_DOD_08_each_exposure_is_on_its_legal_borrower_and_grain_creates_none()
    {
        var h = new PortfolioHarness(nameof(P_ATTR_PORT_019_PORT_020_and_DOD_08_each_exposure_is_on_its_legal_borrower_and_grain_creates_none));
        var fac = h.Facility("RHSHF-0010", 5_000_000m, 5_000_000m, type: FacilityBorrowerType.Fac, borrowerId: "FAC-77", season: "2026-DRY");
        var esp = h.Facility("NAPEIFP-0001", 9_000_000m, 9_000_000m, programme: "NAPEIFP", track: FacilityTrack.Corporate, type: FacilityBorrowerType.Esp,
            borrowerId: "ESP-3", borrowerName: "Sunline Energy Services");
        var coop = h.Facility("CPF-0001", 2_000_000m, 2_000_000m, programme: "CPF", track: FacilityTrack.Corporate, type: FacilityBorrowerType.Cooperative,
            borrowerId: "COOP-12", borrowerName: "Kano Onion Growers Cooperative");
        h.Balance(fac, 5_000_000m);
        h.Balance(esp, 9_000_000m);
        h.Balance(coop, 2_000_000m);
        // A GMP debt offset reserved on the loan but not posted by core banking: no exposure change and no recovery, only pending.
        h.Db.RepaymentReservations.Add(RepaymentReservation.Make(fac.Id, ReservationChannel.Grain, "gmp-1", 400_000m, "NGN", "FirstToReserve", 0, "FullOutstanding", 5_000_000m, 0m, Now.AddHours(-5)));
        h.Db.SaveChanges();

        var s = await h.SnapshotAsync();

        var espRow = h.Row(s.Id, esp);
        Assert.Equal("NAPEIFP", espRow.Programme);
        Assert.Equal("Sunline Energy Services", espRow.BorrowerName);       // PORT-019: the ESP is the legal borrower
        Assert.StartsWith("ESP", espRow.LegalBorrowerBasis);
        var coopRow = h.Row(s.Id, coop);
        Assert.Equal("CPF", coopRow.Programme);
        Assert.Equal("COOP-12", coopRow.BorrowerPartyId);                   // PORT-020: the cooperative, no member inferred
        Assert.StartsWith("Cooperative", coopRow.LegalBorrowerBasis);
        Assert.Equal(3, h.Rows(s.Id).Count);                                // one row per booked facility, never per member or farmer
        var facRow = h.Row(s.Id, fac);
        Assert.Equal(5_000_000m, facRow.OutstandingPrincipal);              // the grain allocation changed nothing
        Assert.Equal("2026-DRY", facRow.Season);
        Assert.Equal(0m, h.Recovery(s.Id, fac).GrainRecovered);
        Assert.Equal(400_000m, h.Recovery(s.Id, fac).PendingAmount);
    }

    [Fact]
    public async Task PORT_021_the_RH_SHF_season_filter_selects_only_that_season()
    {
        var h = new PortfolioHarness(nameof(PORT_021_the_RH_SHF_season_filter_selects_only_that_season));
        var dry = h.Facility("RHSHF-0020", 5_000_000m, 5_000_000m, season: "2026-DRY");
        var wet = h.Facility("RHSHF-0021", 3_000_000m, 3_000_000m, season: "2026-WET");
        h.Balance(dry, 5_000_000m);
        h.Balance(wet, 3_000_000m);
        await h.SnapshotAsync();

        var page = await h.Ok(h.Queries.GetFacilitiesAsync(Risk, "Risk", new PortfolioFilterInput(Programme: "RH-SHF", Season: "2026-DRY"), 1, 50, null));
        var summary = await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", new PortfolioFilterInput(Season: "2026-WET")));

        Assert.Equal(["RHSHF-0020"], page.Rows.Select(r => r.FacilityReference));
        Assert.Equal(3_000_000m, summary.ByCurrency.Single().OutstandingPrincipal);
    }

    [Fact]
    public async Task PORT_022_two_currencies_are_never_added_together()
    {
        var h = new PortfolioHarness(nameof(PORT_022_two_currencies_are_never_added_together));
        var ngn = h.Facility("CORP-0001", 50_000_000m, 50_000_000m, programme: "CORPORATE", track: FacilityTrack.Corporate, type: FacilityBorrowerType.Corporate);
        var usd = h.Facility("CORP-0002", 100_000m, 100_000m, programme: "CORPORATE", track: FacilityTrack.Corporate, type: FacilityBorrowerType.Corporate,
            currency: "USD");
        h.Balance(ngn, 40_000_000m);
        h.Balance(usd, 80_000m);

        var s = await h.SnapshotAsync();
        var summary = await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None));

        Assert.Equal(["NGN", "USD"], summary.ByCurrency.Select(c => c.Currency));
        Assert.Equal(40_000_000m, summary.ByCurrency[0].OutstandingPrincipal);
        Assert.Equal(80_000m, summary.ByCurrency[1].OutstandingPrincipal);
        Assert.Equal(2, h.Db.PortfolioSnapshotTotals.Count(t => t.PortfolioSnapshotId == s.Id));
        var concentration = await h.Ok(h.Queries.GetConcentrationAsync(Risk, "Risk", PortfolioFilterInput.None));
        Assert.All(concentration.TopShares, t => Assert.Equal(100m, t.Top10Share));   // each currency's share of itself only
    }

    [Fact]
    public async Task EXP_008_unassigned_programme_financing_from_the_portal_is_reported_apart_and_never_drawn()
    {
        var h = new PortfolioHarness(nameof(EXP_008_unassigned_programme_financing_from_the_portal_is_reported_apart_and_never_drawn));
        var f = h.Facility("RHSHF-0030", 5_000_000m, 5_000_000m);
        h.Balance(f, 5_000_000m);
        await h.Ok(h.Feed.ReceiveAsync(new PortfolioAttributeMessage("msg-1", 1, f.Id, null, "FAC-30", "RH-SHF", "2026-DRY", "Kano", "Bichi", ["Rice"], ["EOP-1"],
            7_000_000m, 5_500_000m, "NGN", Now.AddDays(-1)), "sha"));

        var s = await h.SnapshotAsync();
        var row = h.Row(s.Id, f);
        var summary = (await h.Ok(h.Queries.GetSummaryAsync(Risk, "Risk", PortfolioFilterInput.None))).ByCurrency.Single();

        Assert.Equal(1_500_000m, row.ContingentUnassigned);
        Assert.Equal(5_000_000m, row.DrawnPrincipal);
        Assert.Equal(1_500_000m, summary.ContingentUnassigned);
        Assert.Equal(5_000_000m, summary.DrawnPrincipal);
    }

    [Fact]
    public async Task EXP_006_amount_due_is_what_fell_due_by_the_as_of_date_and_is_unpaid()
    {
        var h = new PortfolioHarness(nameof(EXP_006_amount_due_is_what_fell_due_by_the_as_of_date_and_is_unpaid));
        var f = h.Facility("RHSHF-0040", 3_000_000m, 3_000_000m);
        h.Balance(f, 3_000_000m, schedule:
        [
            Line(1, Today.AddDays(-40), 1_000_000m, paid: 1_000_000m),
            Line(2, Today, 1_000_000m, paid: 250_000m),
            Line(3, Today.AddDays(30), 1_000_000m),
        ]);

        var row = h.Row((await h.SnapshotAsync()).Id, f);

        Assert.Equal(750_000m, row.AmountDue);
        Assert.Equal(0m, row.AmountOverdue);   // due today is not yet overdue
        Assert.Equal(0, row.DaysPastDue);
    }

    [Fact]
    public async Task P_MOD_C_geography_groups_by_the_FAC_registered_state_and_region()
    {
        var h = new PortfolioHarness(nameof(P_MOD_C_geography_groups_by_the_FAC_registered_state_and_region));
        var head = CRMS.Domain.Aggregates.Location.Location.CreateHeadOffice("HQ", "Bank Of Agriculture HQ").Value;
        var region = CRMS.Domain.Aggregates.Location.Location.CreateRegion("NW", "North West", head.Id).Value;
        var zone = CRMS.Domain.Aggregates.Location.Location.CreateZone("KZ", "Kano Zone", region.Id).Value;
        var branch = CRMS.Domain.Aggregates.Location.Location.Create("KN1", "Kano Main", CRMS.Domain.Aggregates.Location.LocationType.Branch, zone.Id).Value;
        h.Db.Locations.AddRange(head, region, zone, branch);
        var profile = CRMS.Infrastructure.Tests.Servicing.FacilityTestCases.RhshfAtDisbursement();
        FacilityTestCases.Set(profile, "ResolvedBranchId", (Guid?)branch.Id);
        h.Db.RhshfCreditProfiles.Add(profile);
        h.Db.SaveChanges();
        var f = CreditFacility.Create(CRMS.Application.Servicing.FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, 4_000_000m, null, null)).Value;
        f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: 9001, Principal: 4_000_000m,
            DisbursedOn: new DateOnly(2026, 9, 1)));
        h.Db.CreditFacilities.Add(f);
        h.Db.SaveChanges();
        h.Balance(f, 4_000_000m);

        var s = await h.SnapshotAsync();
        var row = h.Row(s.Id, f);
        var byState = await h.Ok(h.Queries.GetBreakdownAsync(Risk, "Risk", "state", PortfolioFilterInput.None));
        var byRegion = await h.Ok(h.Queries.GetBreakdownAsync(Risk, "Risk", "region", PortfolioFilterInput.None));

        Assert.Equal(profile.State, row.State);
        Assert.Equal("Kano Main", row.BranchName);
        Assert.Equal("North West", row.Region);
        Assert.Equal(4_000_000m, byState.Groups.Single(g => g.Key == profile.State).Figures.OutstandingPrincipal);
        Assert.Equal(4_000_000m, byRegion.Groups.Single(g => g.Key == "North West").Figures.OutstandingPrincipal);
    }

    [Fact]
    public async Task P_MOD_F_concentration_ranks_borrowers_by_legal_id_and_gives_their_share()
    {
        var h = new PortfolioHarness(nameof(P_MOD_F_concentration_ranks_borrowers_by_legal_id_and_gives_their_share));
        var a1 = h.Facility("C-1", 6_000_000m, 6_000_000m, borrowerId: "FAC-A", borrowerName: "Same Name Ltd");
        var a2 = h.Facility("C-2", 2_000_000m, 2_000_000m, borrowerId: "FAC-A", borrowerName: "Same Name Ltd");
        var b = h.Facility("C-3", 2_000_000m, 2_000_000m, borrowerId: "FAC-B", borrowerName: "Same Name Ltd");
        h.Balance(a1, 6_000_000m);
        h.Balance(a2, 2_000_000m);
        h.Balance(b, 2_000_000m);
        await h.SnapshotAsync();

        var c = await h.Ok(h.Queries.GetConcentrationAsync(Risk, "Risk", PortfolioFilterInput.None));

        Assert.Equal(2, c.Borrowers.Count);                  // two legal borrowers with one name are never merged
        Assert.Equal(8_000_000m, c.Borrowers[0].OutstandingPrincipal);
        Assert.Equal(80m, c.Borrowers[0].SharePercent);
        Assert.Equal(2, c.Borrowers[0].Facilities);
        Assert.Equal("C-1", c.Facilities[0].Key);
    }

    [Fact]
    public async Task P_MOD_H_reconciliation_exceptions_come_live_from_the_one_register_with_the_snapshot_checks()
    {
        var h = new PortfolioHarness(nameof(P_MOD_H_reconciliation_exceptions_come_live_from_the_one_register_with_the_snapshot_checks));
        var f = h.Facility("RHSHF-0050", 5_000_000m, 5_000_000m);
        h.Balance(f, 5_000_000m, status: ServicingReconciliationStatus.Mismatch, openExceptions: 1);
        h.Db.ServicingReconciliationExceptions.Add(ServicingReconciliationException.Open(f.Id, f.FacilityReference, ServicingExceptionType.OutstandingPrincipalMismatch,
            ServicingExceptionSeverity.High, "5,000,000.00", "4,900,000.00", "Outstanding differs.", null, Now.AddHours(-3)));
        h.Db.SaveChanges();
        await h.SnapshotAsync();

        var x = await h.Ok(h.Queries.GetExceptionsAsync(Risk, "Risk", PortfolioFilterInput.None));

        var e = Assert.Single(x.Exceptions);
        Assert.Equal("OutstandingPrincipalMismatch", e.Type);
        Assert.Equal("RHSHF", e.Programme);
        Assert.NotEmpty(x.SnapshotChecks);
        Assert.Equal("Mismatch", x.Provenance!.ReconciliationStatus);
    }
}
