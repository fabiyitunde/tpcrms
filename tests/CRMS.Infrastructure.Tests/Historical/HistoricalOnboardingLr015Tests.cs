using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Application.Servicing.Historical;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Tests.Booking;
using Microsoft.EntityFrameworkCore;
using T = CRMS.Domain.Aggregates.Servicing.HistoricalEvidenceRecordTypes;

namespace CRMS.Infrastructure.Tests.Historical;

/// <summary>
/// CRMS-LR-015 (CRMSQA#19): historical FAC onboarding and opening-balance certification, against the core banking simulator.
/// Each test is named after the issue's IDs it proves. Figures are checked against the simulator's own ledger, worked out here
/// independently of the reconstruction.
/// </summary>
public class HistoricalOnboardingLr015Tests
{
    private static (decimal Principal, decimal Interest, decimal Fees) PaidBy(CoreBankingSimulator sim, long loanId, DateOnly cutover)
    {
        var live = sim.TransactionsOf(loanId).Where(t => t.Type == SimTransactionType.Repayment && !t.Reversed && t.Date <= cutover).ToList();
        return (live.Sum(t => t.PrincipalPortion), live.Sum(t => t.InterestPortion), live.Sum(t => t.FeePortion));
    }

    private static decimal InterestDueBy(CoreBankingSimulator sim, long loanId, DateOnly cutover) =>
        sim.FindLoan(loanId)!.Schedule.Where(p => p.Due <= cutover).Sum(p => p.InterestDue);

    // ── Discovery and identity ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task HFC_001_and_HIST_001_and_H_ID_and_DOD_01_a_booked_loan_is_found_by_the_case_customers_account_and_mapped_to_its_case()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HFC_001_and_HIST_001_and_H_ID_and_DOD_01_a_booked_loan_is_found_by_the_case_customers_account_and_mapped_to_its_case));
        var loan = h.WetSeasonLoan();
        var writes = h.CbsWrites;

        var o = await h.DiscoveredAsync();
        var again = await h.DiscoveredAsync();

        Assert.Equal(nameof(HistoricalClassification.BookedInCoreBanking), o.Classification);
        Assert.Equal(nameof(HistoricalOnboardingStatus.Discovered), o.Status);
        Assert.Equal(loan.Id, o.CbsLoanId);
        Assert.Equal(loan.AccountNo, o.CbsLoanAccountNumber);
        Assert.Equal(await h.FacIdAsync(), o.FacId);
        Assert.Equal(h.ProfileId, o.SourceId);
        Assert.Equal("RH-SHF-DRY-2026", o.Programme);
        Assert.Equal("2026-DRY", o.Season);
        Assert.Equal(h.B.CaseReference, o.CaseReference);
        Assert.Equal("NGN", o.Currency);
        Assert.Equal(o.Id, again.Id);
        // Discovery reads only: no facility, no booking, nothing written to core banking.
        Assert.Null(await h.FacilityAsync());
        Assert.Equal(writes, h.CbsWrites);
    }

    [Fact]
    public async Task HFC_002_and_HIST_002_and_DOD_02_credit_approved_without_a_booking_is_history_only_and_creates_no_loan()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HFC_002_and_HIST_002_and_DOD_02_credit_approved_without_a_booking_is_history_only_and_creates_no_loan));

        var o = await h.DiscoveredAsync();
        var reconstruct = await h.ReconstructAsync(o.Id);
        var submit = await h.SubmitAsync(o.Id);

        Assert.Equal(nameof(HistoricalClassification.CreditApprovedNoBooking), o.Classification);
        Assert.Equal(nameof(HistoricalOnboardingStatus.HistoryOnly), o.Status);
        Assert.Null(o.CbsLoanId);
        Assert.False(reconstruct.IsSuccess);
        Assert.False(submit.IsSuccess);
        Assert.Null(await h.FacilityAsync());
        Assert.Equal(0, h.B.LoanCreates);
        var portal = Assert.Single(await h.PortalOpeningsAsync(await h.FacIdAsync()));
        Assert.Equal("HISTORY_ONLY", portal.Status);
        Assert.Null(portal.Opening);
    }

    [Fact]
    public async Task HFC_006_and_H_PROG_and_H_PACK_an_EOP_only_pack_is_programme_history_never_a_liability_and_never_merges_borrowers()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HFC_006_and_H_PROG_and_H_PACK_an_EOP_only_pack_is_programme_history_never_a_liability_and_never_merges_borrowers));
        var fac = await h.FacIdAsync();
        var (_, otherFac, _) = await h.SecondCaseAsync();

        var received = await h.ReceivePackAsync(HistoricalHarness.Pack("PK-EOP-1", fac,
            [HistoricalHarness.Record("EOP-1", T.Eop, 12_000_000m, classification: "HFC-006"), HistoricalHarness.Record("CASE-1", T.CreditCase, 0m)]));
        var o = await h.DiscoveredAsync();

        Assert.True(received.IsSuccess, received.Error);
        Assert.Equal(nameof(HistoricalOnboardingStatus.HistoryOnly), o.Status);
        Assert.Null(await h.FacilityAsync());
        // The pack stays the FAC's: another FAC's openings never see it, and nothing about a member is inferred.
        Assert.Empty(await h.PortalOpeningsAsync(otherFac));
        Assert.All(await h.PortalOpeningsAsync(fac), p => Assert.Null(p.Opening));
    }

    [Fact]
    public async Task HFC_005_and_HIST_003_two_loans_for_one_case_are_both_held_until_an_officer_assigns_one()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HFC_005_and_HIST_003_two_loans_for_one_case_are_both_held_until_an_officer_assigns_one));
        h.WetSeasonLoan(externalId: "WET-A");
        h.WetSeasonLoan(10_000_000m, externalId: "WET-B");

        var found = await h.DiscoverAsync();
        Assert.True(found.IsSuccess, found.Error);
        Assert.Equal(2, found.Data!.Count);
        Assert.All(found.Data, o =>
        {
            Assert.Equal(nameof(HistoricalClassification.DuplicateOrConflicting), o.Classification);
            Assert.Equal(nameof(HistoricalOnboardingStatus.Blocked), o.Status);
            Assert.Null(o.SourceId);
        });
        foreach (var blocked in found.Data)
            Assert.False((await h.ReconstructAsync(blocked.Id)).IsSuccess);
        Assert.Contains(await h.ExceptionsAsync(found.Data[0].Id), x => x.ExceptionType == ServicingExceptionType.HistoricalDuplicateFacility);

        var first = await h.AssignAsync(found.Data[0].Id);
        var second = await h.AssignAsync(found.Data[1].Id);

        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(h.ProfileId, first.Data!.SourceId);
        Assert.False(second.IsSuccess);
        Assert.Contains("already this case's", second.Error);
    }

    [Fact]
    public async Task HIST_004_a_loan_with_no_known_case_is_blocked_and_only_tied_to_its_own_borrower_never_by_name()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_004_a_loan_with_no_known_case_is_blocked_and_only_tied_to_its_own_borrower_never_by_name));
        // Same company name as the case's borrower, another core banking client: never matched.
        var namesake = h.Sim.AddClient("Alliedsoft Limited", externalId: "22200000777");
        var theirs = h.WetSeasonLoan(5_000_000m, "WET-NAMESAKE", namesake.Id);
        var ours = h.WetSeasonLoan();

        var blocked = await h.DiscoverLoanAsync(theirs.Id);
        var mine = await h.DiscoverLoanAsync(ours.Id);
        var reconstruct = await h.ReconstructAsync(blocked.Data!.Id);
        var wrong = await h.AssignAsync(blocked.Data.Id);
        var right = await h.AssignAsync(mine.Data!.Id);

        Assert.Equal(nameof(HistoricalOnboardingStatus.Blocked), blocked.Data.Status);
        Assert.Contains(await h.ExceptionsAsync(blocked.Data.Id), x => x.ExceptionType == ServicingExceptionType.HistoricalMissingBorrowerMapping
                                                                      && x.Status == ServicingExceptionStatus.Open);
        Assert.False(reconstruct.IsSuccess);
        Assert.False(wrong.IsSuccess);
        Assert.Contains("does not belong", wrong.Error);
        Assert.True(right.IsSuccess, right.Error);
        Assert.Equal(nameof(HistoricalOnboardingStatus.Discovered), right.Data!.Status);
    }

    // ── Reconstruction ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task HIST_005_and_HIST_006_and_DOD_03_a_confirmed_disbursement_counts_once_and_an_unconfirmed_one_never()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_005_and_HIST_006_and_DOD_03_a_confirmed_disbursement_counts_once_and_an_unconfirmed_one_never));
        var loan = h.WetSeasonLoan();
        var disbursement = h.Sim.TransactionsOf(loan.Id).Single(t => t.Type == SimTransactionType.Disbursement);
        var fac = await h.FacIdAsync();
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-D-1", fac,
        [
            HistoricalHarness.Record("DIS-1", T.Disbursement, HistoricalHarness.Principal, cbsRef: disbursement.Id.ToString()),
            HistoricalHarness.Record("DIS-2", T.Disbursement, 4_000_000m, cbsRef: "NO-SUCH"),
        ]));
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);

        Assert.Equal(HistoricalHarness.Principal, d.Snapshot!.Figures.DrawnPrincipal);
        Assert.Equal(HistoricalHarness.Principal, d.Snapshot.Figures.CbsDisbursedAtCutover);
        Assert.Equal(nameof(HistoricalAttributionStatus.Counted), d.Snapshot.Attributions.Single(a => a.SourceRecordId == disbursement.Id.ToString()).Status);
        Assert.Equal(nameof(HistoricalAttributionStatus.InformationOnly), d.Snapshot.Attributions.Single(a => a.SourceRecordId == "DIS-1").Status);
        Assert.Equal(nameof(HistoricalAttributionStatus.Excluded), d.Snapshot.Attributions.Single(a => a.SourceRecordId == "DIS-2").Status);
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalMissingDisbursement) && x.BlocksCertification);
        Assert.Equal(nameof(HistoricalOnboardingStatus.Held), d.Onboarding.Status);
        Assert.Contains(d.Differences, a => a.SourceRecordId == "DIS-2");
    }

    [Fact]
    public async Task HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_cash_and_grain_count_once_a_duplicate_never_twice_and_a_reversal_nets_out()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_cash_and_grain_count_once_a_duplicate_never_twice_and_a_reversal_nets_out));
        var loan = h.WetSeasonLoan();
        var cash = h.Repay(loan.Id, new DateOnly(2026, 7, 1), 1_000_000m, "TELLER-1");
        var grain = h.Repay(loan.Id, new DateOnly(2026, 8, 1), 500_000m, "GMP-1", SimPaymentType.GmpOffset);
        var reversed = h.Repay(loan.Id, new DateOnly(2026, 9, 1), 200_000m, "TELLER-2");
        h.Sim.Undo(loan.Id, reversed.Id);
        var fac = await h.FacIdAsync();
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-R-1", fac,
        [
            HistoricalHarness.Record("REP-1", T.Repayment, 1_000_000m, new DateOnly(2026, 7, 1), cash.Id.ToString()),
            HistoricalHarness.Record("REP-1-AGAIN", T.Repayment, 1_000_000m, new DateOnly(2026, 7, 1), "TELLER-1"),
            HistoricalHarness.Record("REP-REV", T.Repayment, 200_000m, new DateOnly(2026, 9, 1), reversed.Id.ToString()),
            HistoricalHarness.Record("REP-UNVERIFIED", T.Repayment, 750_000m, new DateOnly(2026, 10, 1)),
            HistoricalHarness.Record("GMP-SETTLE", T.GrainSettlement, 500_000m, new DateOnly(2026, 8, 1)),
        ]));
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);
        var f = d.Snapshot!.Figures;
        var paid = PaidBy(h.Sim, loan.Id, HistoricalHarness.Cutover);

        Assert.Equal(1_500_000m, f.ConfirmedRepayments);
        Assert.Equal(1_000_000m, f.CashRepaid);
        Assert.Equal(500_000m, f.GrainRepaid);
        Assert.Equal(200_000m, f.ConfirmedReversals);
        Assert.Equal(paid.Principal, f.PrincipalRepaid);
        Assert.Equal(HistoricalHarness.Principal - paid.Principal, f.OpeningPrincipal);
        Assert.Equal(f.OpeningPrincipal, f.CbsPrincipalAtCutover);
        Assert.Equal(nameof(HistoricalAttributionStatus.Excluded), d.Snapshot.Attributions.Single(a => a.SourceRecordId == reversed.Id.ToString()).Status);
        Assert.Equal(nameof(HistoricalAttributionStatus.InformationOnly), d.Snapshot.Attributions.Single(a => a.SourceRecordId == "REP-1").Status);
        Assert.Equal(nameof(HistoricalAttributionStatus.Duplicate), d.Snapshot.Attributions.Single(a => a.SourceRecordId == "REP-1-AGAIN").Status);
        Assert.Equal(nameof(HistoricalAttributionStatus.Excluded), d.Snapshot.Attributions.Single(a => a.SourceRecordId == "REP-REV").Status);
        Assert.Equal(nameof(HistoricalAttributionStatus.Excluded), d.Snapshot.Attributions.Single(a => a.SourceRecordId == "REP-UNVERIFIED").Status);
        Assert.Equal(nameof(HistoricalAttributionStatus.InformationOnly), d.Snapshot.Attributions.Single(a => a.SourceRecordId == "GMP-SETTLE").Status);
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalDuplicateRepayment));
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalMissingRepayment));
    }

    [Fact]
    public async Task HIST_011_H_F1_H_F2_H_F3_H_BAL_the_opening_is_principal_plus_posted_unpaid_interest_plus_charges_and_accrued_interest_is_held_apart()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_011_H_F1_H_F2_H_F3_H_BAL_the_opening_is_principal_plus_posted_unpaid_interest_plus_charges_and_accrued_interest_is_held_apart));
        var loan = h.WetSeasonLoan();
        h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        h.Sim.Accrue(loan.Id, new DateOnly(2026, 11, 29), 1_900_000m);
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);
        var f = d.Snapshot!.Figures;
        var paid = PaidBy(h.Sim, loan.Id, HistoricalHarness.Cutover);
        var interestDue = InterestDueBy(h.Sim, loan.Id, HistoricalHarness.Cutover);
        var principalDue = h.Sim.FindLoan(loan.Id)!.Schedule.Where(p => p.Due <= HistoricalHarness.Cutover).Sum(p => p.PrincipalDue);

        Assert.Equal(HistoricalHarness.Principal, f.ApprovedLimit);
        Assert.Equal(HistoricalHarness.Principal, f.DrawnPrincipal);
        Assert.Equal(HistoricalHarness.Principal - paid.Principal, f.OpeningPrincipal);
        Assert.Equal(Math.Round(interestDue - paid.Interest, 2), f.PostedUnpaidInterest);
        Assert.Equal(paid.Interest, f.InterestPaid);
        Assert.Equal(Math.Max(0m, 1_900_000m - interestDue), f.AccruedUnpostedInterest);
        // H-F2 and H-F3: accrued interest is never in the opening total.
        Assert.Equal(f.OpeningPrincipal + f.PostedUnpaidInterest + f.ChargesOutstanding + f.OtherAuthorised, f.OpeningTotal);
        Assert.Equal(Math.Round(principalDue - paid.Principal + interestDue - paid.Interest, 2), f.Due);
        Assert.True(f.Overdue > 0 && f.Overdue <= f.Due);
        Assert.Equal(0m, f.UnappliedCash);
        Assert.Equal(nameof(HistoricalOnboardingStatus.ReadyForCertification), d.Onboarding.Status);
        Assert.Equal(nameof(ServicingReconciliationStatus.Clean), d.Snapshot.ReconciliationStatus);
    }

    [Fact]
    public async Task HIST_012_the_charges_opening_is_the_approved_charges_due_and_unpaid()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_012_the_charges_opening_is_the_approved_charges_due_and_unpaid));
        var loan = h.WetSeasonLoan();
        h.Sim.AddCharge(loan.Id, new DateOnly(2026, 9, 1), 25_000m);
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);

        Assert.Equal(25_000m, d.Snapshot!.Figures.ChargesOutstanding);
        Assert.Equal(d.Snapshot.Figures.OpeningPrincipal + d.Snapshot.Figures.PostedUnpaidInterest + 25_000m, d.Snapshot.Figures.OpeningTotal);
        Assert.Equal(nameof(HistoricalOnboardingStatus.ReadyForCertification), d.Onboarding.Status);
    }

    [Fact]
    public async Task HIST_013_and_DOD_05_and_H_SUPP_and_H_DUP_a_tranche_counted_for_one_facility_is_never_counted_for_another_and_supplier_money_is_never_drawn_principal()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_013_and_DOD_05_and_H_SUPP_and_H_DUP_a_tranche_counted_for_one_facility_is_never_counted_for_another_and_supplier_money_is_never_drawn_principal));
        h.WetSeasonLoan();
        var (otherCase, otherFac, otherClient) = await h.SecondCaseAsync();
        h.WetSeasonLoan(8_000_000m, "WET-OTHER", otherClient.Id);
        var fac = await h.FacIdAsync();
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-A", fac,
            [HistoricalHarness.Record("TR-1", T.Tranche, 2_480_000m), HistoricalHarness.Record("SUP-1", T.SupplierPayment, 6_000_000m)]));
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-B", otherFac, [HistoricalHarness.Record("TR-1", T.Tranche, 2_480_000m)]));
        var mine = await h.DiscoveredAsync();
        var theirs = await h.DiscoveredAsync(otherCase);

        var a = await h.ReconstructedAsync(mine.Id);
        var b = await h.ReconstructedAsync(theirs.Id);

        // H2: supplier and tranche money is kept apart, never drawn principal.
        Assert.Equal(HistoricalHarness.Principal, a.Snapshot!.Figures.DrawnPrincipal);
        Assert.Equal(8_480_000m, a.Snapshot.Figures.SupplierFinancingTotal);
        Assert.Equal(nameof(HistoricalAttributionStatus.InformationOnly), a.Snapshot.Attributions.Single(x => x.SourceRecordId == "TR-1").Status);
        // The same tranche is never counted for a second facility.
        Assert.Equal(nameof(HistoricalAttributionStatus.Duplicate), b.Snapshot!.Attributions.Single(x => x.SourceRecordId == "TR-1").Status);
        Assert.Contains(b.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalLegacyTrancheDuplication) && x.BlocksCertification);
        await using var db = h.Ctx();
        Assert.Equal(mine.Id, (await db.HistoricalSourceClaims.SingleAsync(c => c.SourceRecordId == "TR-1")).OnboardingId);
    }

    [Fact]
    public async Task HIST_014_and_HFC_003_financing_without_a_known_purpose_is_a_reconciliation_hold()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_014_and_HFC_003_financing_without_a_known_purpose_is_a_reconciliation_hold));
        h.WetSeasonLoan();
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-U", await h.FacIdAsync(),
            [HistoricalHarness.Record("TR-2", T.Tranche, 1_000_000m, classification: "HFC-003", purpose: "UNKNOWN")]));
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);
        var submit = await h.SubmitAsync(o.Id);

        Assert.Equal(nameof(HistoricalClassification.FinancingWithoutAttribution), d.Onboarding.Classification);
        Assert.Equal(nameof(HistoricalOnboardingStatus.Held), d.Onboarding.Status);
        Assert.Equal(nameof(HistoricalAttributionStatus.Held), d.Snapshot!.Attributions.Single(a => a.SourceRecordId == "TR-2").Status);
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalUnclassifiedFinancing) && x.Owner == "Financial Control");
        Assert.False(submit.IsSuccess);
    }

    [Fact]
    public async Task HIST_015_HIST_016_HIST_026_another_seasons_programmes_or_FACs_records_are_refused()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_015_HIST_016_HIST_026_another_seasons_programmes_or_FACs_records_are_refused));
        h.WetSeasonLoan();
        var fac = await h.FacIdAsync();
        var (_, otherFac, _) = await h.SecondCaseAsync();
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-W", fac,
        [
            HistoricalHarness.Record("S-1", T.SupplierPayment, 100m, season: "2025-WET"),
            HistoricalHarness.Record("P-1", T.SupplierPayment, 100m, programme: "CPF-2026"),
            HistoricalHarness.Record("F-1", T.SupplierPayment, 100m, facId: otherFac),
        ]));
        // A pack for another FAC is never attached to this FAC's facility.
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-OTHER", otherFac, [HistoricalHarness.Record("X-1", T.SupplierPayment, 999m)]));
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);

        Assert.Equal("PK-W", d.EvidencePack!.PackId);
        Assert.Equal(3, d.Snapshot!.Attributions.Count(a => a.Status == nameof(HistoricalAttributionStatus.Rejected)));
        Assert.DoesNotContain(d.Snapshot.Attributions, a => a.SourceRecordId == "X-1");
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalWrongSeason));
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalWrongProgramme));
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalWrongBorrower));
        Assert.Equal(0m, d.Snapshot.Figures.SupplierFinancingTotal);
        Assert.Empty(await h.PortalOpeningsAsync(otherFac));
    }

    [Fact]
    public async Task HIST_019_and_DOD_06_a_core_banking_principal_mismatch_blocks_certification()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_019_and_DOD_06_a_core_banking_principal_mismatch_blocks_certification));
        var loan = h.WetSeasonLoan();
        h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        // Core banking's own summary no longer agrees with its transactions.
        h.Sim.FindLoan(loan.Id)!.Schedule[2].PrincipalPaid += 1_000m;
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);
        var submit = await h.SubmitAsync(o.Id);

        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalPrincipalMismatch) && x.BlocksCertification);
        Assert.Equal(nameof(HistoricalOnboardingStatus.Held), d.Onboarding.Status);
        Assert.Equal(nameof(ServicingReconciliationStatus.Mismatch), d.Snapshot!.ReconciliationStatus);
        Assert.False(submit.IsSuccess);
    }

    [Fact]
    public async Task HIST_020_and_DOD_09_a_GL_difference_blocks_certification()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_020_and_DOD_09_a_GL_difference_blocks_certification));
        var loan = h.WetSeasonLoan();
        h.Sim.UnbalancedJournalNext = 1;
        var repayment = h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);
        var submit = await h.SubmitAsync(o.Id);

        var gl = Assert.Single(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalGlDifference));
        Assert.EndsWith($"GL:{repayment.Id}", gl.SubjectKey);
        Assert.Equal("Financial Control", gl.Owner);
        Assert.False(submit.IsSuccess);
    }

    // ── Certification ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task H_CERT_and_H_REC_and_DOD_08_four_different_people_certify_the_hashed_snapshot_and_the_record_keeps_their_references()
    {
        var h = await HistoricalHarness.StartAsync(nameof(H_CERT_and_H_REC_and_DOD_08_four_different_people_certify_the_hashed_snapshot_and_the_record_keeps_their_references));
        var loan = h.WetSeasonLoan();
        h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        var o = await h.DiscoveredAsync();
        var d = await h.ReconstructedAsync(o.Id);

        var cert = await h.CertifyAsync(o.Id);

        Assert.Equal(1, cert.CertificationVersion);
        Assert.Equal(d.Snapshot!.SnapshotHash, cert.SnapshotHash);
        Assert.Equal(d.Snapshot.Figures.OpeningPrincipal, cert.OpeningPrincipal);
        Assert.Equal(d.Snapshot.Figures.OpeningTotal, cert.OpeningTotal);
        Assert.Equal(HistoricalHarness.Cutover, cert.CutoverDate);
        Assert.Equal(loan.Id, cert.CbsLoanId);
        Assert.StartsWith("IC-", cert.IcApprovalReference);
        Assert.StartsWith("FC-", cert.FcApprovalReference);
        Assert.Equal(nameof(HistoricalOnboardingStatus.Certified), (await h.DetailAsync(o.Id)).Onboarding.Status);
        var approval = (await h.B.ApprovalAsync(cert.ApprovalRequestId))!;
        Assert.Equal(ApprovalActionType.HistoricalOpeningCertification, approval.ActionType);
        Assert.Equal(ApprovalRoles.AllStages, approval.RequiredStages);
        Assert.Equal(4, approval.Decisions.Select(x => x.DeciderUserId).Distinct().Count());
        Assert.DoesNotContain(approval.Decisions, x => x.DeciderUserId == HistoricalHarness.Preparer);
        // The facility exists for the approval, under certification, and is never booked.
        var f = (await h.FacilityAsync())!;
        Assert.Equal(FacilityOpeningBalanceStatus.UnderCertification, f.OpeningBalanceStatus);
        Assert.Null(f.CbsLoanId);
        var book = await h.B.BookAsync();
        Assert.False(book.IsSuccess);
        Assert.Equal(0, h.B.LoanCreates);
    }

    [Fact]
    public async Task HIST_021_IC_self_approval_is_denied()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_021_IC_self_approval_is_denied));
        h.WetSeasonLoan();
        h.B.Roles[HistoricalHarness.IcMaker] = [Domain.Constants.Roles.InternalControlMaker, Domain.Constants.Roles.InternalControlChecker];
        h.B.Roles[HistoricalHarness.Preparer] = [Domain.Constants.Roles.DisbursementOfficer, Domain.Constants.Roles.InternalControlMaker];
        var o = await h.DiscoveredAsync();
        await h.ReconstructedAsync(o.Id);
        var cert = (await h.SubmitAsync(o.Id)).Data!;

        var preparerSigns = await h.DecideAsync(cert.Id, HistoricalHarness.Preparer);
        var maker = await h.DecideAsync(cert.Id, HistoricalHarness.IcMaker);
        var self = await h.DecideAsync(cert.Id, HistoricalHarness.IcMaker);
        var admin = await h.DecideAsync(cert.Id, BookingHarness.Admin);

        Assert.False(preparerSigns.IsSuccess);
        Assert.True(maker.IsSuccess, maker.Error);
        Assert.False(self.IsSuccess);
        Assert.False(admin.IsSuccess);
        Assert.Equal(nameof(OpeningBalanceCertificationStatus.Pending), (await h.DetailAsync(o.Id)).Certifications.Single().Status);
    }

    [Fact]
    public async Task HIST_022_FC_self_approval_is_denied()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_022_FC_self_approval_is_denied));
        h.WetSeasonLoan();
        h.B.Roles[HistoricalHarness.FcMaker] = [Domain.Constants.Roles.FinancialControlMaker, Domain.Constants.Roles.FinancialControlChecker];
        var o = await h.DiscoveredAsync();
        await h.ReconstructedAsync(o.Id);
        var cert = (await h.SubmitAsync(o.Id)).Data!;
        Assert.True((await h.DecideAsync(cert.Id, HistoricalHarness.IcMaker)).IsSuccess);
        Assert.True((await h.DecideAsync(cert.Id, HistoricalHarness.IcChecker)).IsSuccess);
        Assert.True((await h.DecideAsync(cert.Id, HistoricalHarness.FcMaker)).IsSuccess);

        var self = await h.DecideAsync(cert.Id, HistoricalHarness.FcMaker);
        var icAgain = await h.DecideAsync(cert.Id, HistoricalHarness.IcChecker);

        Assert.False(self.IsSuccess);
        Assert.False(icAgain.IsSuccess);
        Assert.Equal(nameof(HistoricalOnboardingStatus.CertificationPending), (await h.DetailAsync(o.Id)).Onboarding.Status);
    }

    [Fact]
    public async Task H_MC_a_refusal_at_any_stage_ends_the_certification_and_a_new_one_is_needed()
    {
        var h = await HistoricalHarness.StartAsync(nameof(H_MC_a_refusal_at_any_stage_ends_the_certification_and_a_new_one_is_needed));
        h.WetSeasonLoan();
        var o = await h.DiscoveredAsync();
        await h.ReconstructedAsync(o.Id);
        var cert = (await h.SubmitAsync(o.Id)).Data!;
        await h.DecideAsync(cert.Id, HistoricalHarness.IcMaker);

        var refused = await h.DecideAsync(cert.Id, HistoricalHarness.IcChecker, approve: false);
        var activate = await h.ActivateAsync(o.Id);

        Assert.True(refused.IsSuccess, refused.Error);
        Assert.Equal(nameof(OpeningBalanceCertificationStatus.Rejected), refused.Data!.Status);
        Assert.False(activate.IsSuccess);
        var detail = await h.DetailAsync(o.Id);
        Assert.Equal(nameof(HistoricalOnboardingStatus.Held), detail.Onboarding.Status);
    }

    [Fact]
    public async Task HIST_023_and_H_MC_and_DOD_10_a_changed_evidence_pack_after_approval_needs_recertification_and_the_certified_snapshot_is_never_changed()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_023_and_H_MC_and_DOD_10_a_changed_evidence_pack_after_approval_needs_recertification_and_the_certified_snapshot_is_never_changed));
        h.WetSeasonLoan();
        var fac = await h.FacIdAsync();
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-V1", fac, [HistoricalHarness.Record("SUP-1", T.SupplierPayment, 1_000_000m)]));
        var o = await h.DiscoveredAsync();
        var first = await h.ReconstructedAsync(o.Id);
        var cert = await h.CertifyAsync(o.Id);

        var changed = await h.ReceivePackAsync(HistoricalHarness.Pack("PK-V2", fac,
            [HistoricalHarness.Record("SUP-1", T.SupplierPayment, 1_000_000m), HistoricalHarness.Record("SUP-2", T.SupplierPayment, 500_000m)]));
        var refused = await h.ActivateAsync(o.Id);
        var second = await h.ReconstructedAsync(o.Id);
        var recert = await h.CertifyAsync(o.Id);
        var activated = await h.ActivateAsync(o.Id);

        Assert.True(changed.IsSuccess, changed.Error);
        Assert.Contains(o.Reference, changed.Data!.RecertificationNeeded);
        Assert.False(refused.IsSuccess);
        var certs = (await h.DetailAsync(o.Id)).Certifications;
        Assert.Equal(nameof(OpeningBalanceCertificationStatus.Superseded), certs.Single(c => c.Id == cert.Id).Status);
        Assert.Equal(2, second.Snapshot!.Version);
        Assert.NotEqual(first.Snapshot!.SnapshotHash, second.Snapshot.SnapshotHash);
        Assert.Equal(2, recert.CertificationVersion);
        Assert.True(activated.IsSuccess, activated.Error);
        // DOD-10: the first snapshot is kept exactly as it was certified.
        await using var db = h.Ctx();
        var kept = await db.HistoricalFinancialSnapshots.AsNoTracking().SingleAsync(s => s.Id == first.Snapshot.Id);
        Assert.Equal(first.Snapshot.SnapshotHash, kept.SnapshotHash);
        Assert.Equal(first.Snapshot.Attributions.Count, await db.HistoricalSourceAttributions.CountAsync(a => a.SnapshotId == kept.Id));
    }

    // ── Activation ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task HIST_024_and_DOD_11_and_H_ACT_activation_links_the_loan_once_posts_nothing_builds_the_projection_and_a_second_activation_finds_it_done()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_024_and_DOD_11_and_H_ACT_activation_links_the_loan_once_posts_nothing_builds_the_projection_and_a_second_activation_finds_it_done));
        var loan = h.WetSeasonLoan();
        h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        var o = await h.DiscoveredAsync();
        await h.ReconstructedAsync(o.Id);
        var cert = await h.CertifyAsync(o.Id);
        var writes = h.CbsWrites;

        var first = await h.ActivatedAsync(o.Id);
        var second = await h.ActivatedAsync(o.Id);

        Assert.False(first.AlreadyActivated);
        Assert.True(second.AlreadyActivated);
        Assert.True(first.ProjectionAvailable);
        Assert.Equal(writes, h.CbsWrites);
        var f = (await h.FacilityAsync())!;
        Assert.Equal(loan.Id, f.CbsLoanId);
        Assert.Equal(CreditFacilityStatus.Active, f.Status);
        Assert.Equal(FacilityOpeningBalanceStatus.Certified, f.OpeningBalanceStatus);
        Assert.Equal(cert.Id, f.OpeningBalanceCertificationId);
        Assert.Equal(HistoricalHarness.Cutover, f.OpeningBalanceCutoverDate);
        Assert.Equal(FacilityBookingOutcome.Linked, Assert.Single(f.Attempts).Outcome);
        Assert.Equal(HistoricalHarness.Principal, f.DrawnPrincipal);
        await using var db = h.Ctx();
        Assert.Equal(1, await db.CreditFacilities.CountAsync(x => x.CbsLoanId == loan.Id));
        Assert.Equal(2, await db.LoanFinancialEvents.CountAsync(e => e.FacilityId == f.Id && e.Revision == 0));
        Assert.NotNull(await db.LoanBalanceProjections.FirstOrDefaultAsync(p => p.FacilityId == f.Id));
        var approval = (await h.B.ApprovalAsync(cert.ApprovalRequestId))!;
        Assert.Equal(HistoricalOnboardingSteps.ActivationKey(o.Id), approval.ExecutionClaimKey);
        Assert.False((await h.B.BookAsync()).IsSuccess);
        Assert.Equal(0, h.B.LoanCreates);
    }

    [Fact]
    public async Task HIST_025_and_HFC_004_a_settled_loan_keeps_its_history_and_certifies_a_zero_position()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_025_and_HFC_004_a_settled_loan_keeps_its_history_and_certifies_a_zero_position));
        var loan = h.WetSeasonLoan(1_000_000m);
        h.Repay(loan.Id, new DateOnly(2026, 11, 1), h.Sim.FindLoan(loan.Id)!.TotalOutstanding);
        Assert.Equal(SimLoanStatus.Closed, h.Sim.FindLoan(loan.Id)!.Status);
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);
        var cert = await h.CertifyAsync(o.Id);
        var done = await h.ActivatedAsync(o.Id);

        Assert.Equal(nameof(HistoricalClassification.FullySettled), d.Onboarding.Classification);
        Assert.Equal(0m, d.Snapshot!.Figures.OpeningTotal);
        Assert.Equal(0m, d.Snapshot.Figures.OpeningPrincipal);
        Assert.Equal(1_000_000m, d.Snapshot.Figures.DrawnPrincipal);
        Assert.Contains(d.Snapshot.Attributions, a => a.SourceType == nameof(HistoricalSourceType.CoreBankingRepayment));
        Assert.Equal(0m, cert.OpeningTotal);
        Assert.Equal(nameof(CreditFacilityStatus.Settled), done.FacilityStatus);
    }

    [Fact]
    public async Task HIST_017_HIST_018_H_CUT_DOD_07_DOD_12_nothing_after_the_cutover_is_in_the_opening_nothing_in_the_opening_is_told_again_and_a_late_arrival_is_controlled()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_017_HIST_018_H_CUT_DOD_07_DOD_12_nothing_after_the_cutover_is_in_the_opening_nothing_in_the_opening_is_told_again_and_a_late_arrival_is_controlled));
        h.B.On(FinancialSwitchNames.ServicingPortalEventsEnabled, FinancialSwitchNames.ServicingReadBackEnabled);
        var loan = h.WetSeasonLoan();
        var before = h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m, "TELLER-BEFORE");
        var after = h.Repay(loan.Id, new DateOnly(2026, 12, 2), 1_000_000m, "TELLER-AFTER");
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);
        Assert.Equal(nameof(HistoricalAttributionStatus.AfterCutover), d.Snapshot!.Attributions.Single(a => a.SourceRecordId == after.Id.ToString()).Status);
        Assert.Equal(4_000_000m, d.Snapshot.Figures.ConfirmedRepayments);
        Assert.Equal(before.Id, d.Snapshot.Watermark);

        // Another repayment after the cutover changes nothing in the opening: no new snapshot.
        h.Repay(loan.Id, new DateOnly(2026, 12, 3), 500_000m, "TELLER-AFTER-2");
        var again = await h.ReconstructedAsync(o.Id);
        Assert.Equal(1, again.Snapshot!.Version);

        // A repayment dated before the cutover that arrives after the snapshot is a late arrival: certification again (HIST-018).
        await h.CertifyAsync(o.Id);
        var late = h.Repay(loan.Id, new DateOnly(2026, 11, 20), 300_000m, "TELLER-LATE");
        Assert.False((await h.ActivateAsync(o.Id)).IsSuccess);
        Assert.Contains(await h.ExceptionsAsync(o.Id), x => x.ExceptionType == ServicingExceptionType.HistoricalSnapshotChanged);
        var v2 = await h.ReconstructedAsync(o.Id);
        Assert.Equal(late.Id, v2.Snapshot!.Watermark);
        await h.CertifyAsync(o.Id);
        var activated = await h.ActivatedAsync(o.Id);

        // DOD-12: the portal hears of the opening once, of no repayment in it, and of each repayment after the cutover once.
        var events = await h.B.PortalEventsAsync();
        Assert.Single(events, e => e.EventType == RhshfCallbackEventType.OpeningCertified);
        var confirmed = events.Where(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed).Select(e => e.DedupKey).ToList();
        Assert.DoesNotContain(ServicingPortalEventWriter.RepaymentConfirmedKey(activated.FacilityId, before.Id), confirmed);
        Assert.DoesNotContain(ServicingPortalEventWriter.RepaymentConfirmedKey(activated.FacilityId, late.Id), confirmed);
        Assert.Contains(ServicingPortalEventWriter.RepaymentConfirmedKey(activated.FacilityId, after.Id), confirmed);

        // After activation, a late arrival is held for a person; the loan is not held for it, and it is told once, as new.
        var later = h.Repay(loan.Id, new DateOnly(2026, 11, 25), 100_000m, "TELLER-LATER");
        var check = await h.CheckAfterAsync(o.Id);
        Assert.True(check.IsSuccess, check.Error);
        var held = Assert.Single(check.Data!, x => x.Type == nameof(ServicingExceptionType.HistoricalLateArrival));
        Assert.False(held.BlocksCertification);
        Assert.False(ServicingReconciliationRules.HoldsMoney(ServicingExceptionType.HistoricalLateArrival));
        await h.ReadBackAsync(activated.FacilityId);
        Assert.Contains(await h.B.PortalEventsAsync(), e => e.DedupKey == ServicingPortalEventWriter.RepaymentConfirmedKey(activated.FacilityId, later.Id));
    }

    [Fact]
    public async Task HIST_017_an_evidence_record_marked_after_the_cutover_that_core_banking_counts_before_it_is_an_overlap()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_017_an_evidence_record_marked_after_the_cutover_that_core_banking_counts_before_it_is_an_overlap));
        var loan = h.WetSeasonLoan();
        var repaid = h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-O", await h.FacIdAsync(),
            [HistoricalHarness.Record("REP-O", T.Repayment, 4_000_000m, new DateOnly(2026, 12, 1), repaid.Id.ToString(), afterCutover: true)]));
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);

        Assert.Equal(4_000_000m, d.Snapshot!.Figures.ConfirmedRepayments);
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalCutoverOverlap));
    }

    [Fact]
    public async Task H_PANEL_and_FAC_R009_a_linked_loan_is_under_certification_never_final_and_the_portal_is_told_once_it_is_certified()
    {
        var h = await HistoricalHarness.StartAsync(nameof(H_PANEL_and_FAC_R009_a_linked_loan_is_under_certification_never_final_and_the_portal_is_told_once_it_is_certified));
        h.B.On(FinancialSwitchNames.ServicingPortalEventsEnabled, FinancialSwitchNames.ServicingReadBackEnabled);
        var loan = h.WetSeasonLoan();
        h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        // Linked first through the Wave B link (FR-016): the facility holds the loan but its opening is not certified.
        Guid facilityId;
        await using (var db = h.Ctx())
        {
            var asked = await new RequestHistoricalFacilityLinkHandler(h.B.Origins(db), new Persistence.Repositories.Servicing.CreditFacilityRepository(db), h.B.Cbs(),
                    h.B.CreateApproval(db), h.B.SubmitApproval(db), h.Switches, h.B.RoleRepo(), db)
                .Handle(new RequestHistoricalFacilityLinkCommand(FacilityTrack.Rhshf, h.ProfileId, 1, loan.Id, "Wet Season loan", BookingHarness.Officer, "Dayo"));
            Assert.True(asked.IsSuccess, asked.Error);
            var linked = await new DecideHistoricalFacilityLinkHandler(new ApprovalRepository(db), h.B.DecideApproval(db), h.B.ApprovalGate(db),
                    new Persistence.Repositories.Servicing.CreditFacilityRepository(db), h.B.Cbs(), h.Switches, db)
                .Handle(new DecideHistoricalFacilityLinkCommand(asked.Data!.Id, true, null, BookingHarness.FcChecker, "Funmi"));
            Assert.True(linked.IsSuccess, linked.Error);
            facilityId = linked.Data!.FacilityId;
        }
        await h.ReadBackAsync(facilityId);
        var fac = await h.FacIdAsync();

        var provisional = await h.PortalBalanceAsync(h.B.CaseReference, fac);
        // Staff see it too: the Repayments tab's facility says the opening balance is under certification.
        await using (var db = h.Ctx())
        {
            var staff = await new GetRepaymentsViewHandler(new Persistence.Repositories.Servicing.CreditFacilityRepository(db),
                new Persistence.Repositories.Servicing.LoanServicingRepository(db), h.Switches).Handle(new GetRepaymentsViewQuery(FacilityTrack.Rhshf, h.ProfileId));
            Assert.Equal(FacilityOpeningBalanceStatus.UnderCertification, staff.Data!.Facility!.OpeningBalanceStatus);
        }
        // The FAC statements (LR-016) and portfolio reporting (LR-017) read the same standing through the one reader.
        Application.Servicing.Statements.OpeningBalanceCertificationView? stmtBefore;
        Dictionary<Guid, Domain.Aggregates.Portfolio.PortfolioOpeningStatus> portBefore;
        await using (var db = h.Ctx())
        {
            var reader = new Persistence.Repositories.Servicing.HistoricalOpeningCertificationReader(db);
            stmtBefore = await reader.GetAsync(facilityId);
            portBefore = await reader.GetAsync([facilityId]);
        }
        var eventsBefore = await h.B.PortalEventsAsync();
        var o = await h.DiscoveredAsync();
        var underCert = Assert.Single(await h.PortalOpeningsAsync(fac));
        await h.ReconstructedAsync(o.Id);
        await h.CertifyAsync(o.Id);
        var activated = await h.ActivatedAsync(o.Id);
        var final = await h.PortalBalanceAsync(h.B.CaseReference, fac);
        Application.Servicing.Statements.OpeningBalanceCertificationView? stmtAfter;
        Dictionary<Guid, Domain.Aggregates.Portfolio.PortfolioOpeningStatus> portAfter;
        OpeningBalanceCertification certRow;
        await using (var db = h.Ctx())
        {
            var reader = new Persistence.Repositories.Servicing.HistoricalOpeningCertificationReader(db);
            stmtAfter = await reader.GetAsync(facilityId);
            portAfter = await reader.GetAsync([facilityId]);
            certRow = await db.OpeningBalanceCertifications.AsNoTracking().SingleAsync(c => c.FacilityId == facilityId);
        }
        Assert.Equal(Application.Servicing.Statements.OpeningBalanceCertificationState.UnderCertification, stmtBefore!.State);
        Assert.Null(stmtBefore.Principal);
        Assert.Equal(Domain.Aggregates.Portfolio.PortfolioOpeningStatus.Uncertified, portBefore[facilityId]);
        Assert.Equal(Application.Servicing.Statements.OpeningBalanceCertificationState.Certified, stmtAfter!.State);
        Assert.Equal(certRow.OpeningPrincipal, stmtAfter.Principal);
        Assert.Equal(certRow.CutoverDate, stmtAfter.OpeningDate);
        Assert.Equal(certRow.Reference, stmtAfter.Reference);
        Assert.Equal(Domain.Aggregates.Portfolio.PortfolioOpeningStatus.Certified, portAfter[facilityId]);
        var opened = Assert.Single(await h.PortalOpeningsAsync(fac));

        Assert.Equal("UNDER_CERTIFICATION", provisional.Data!.OpeningBalance!.Status);
        Assert.False(provisional.Data.OpeningBalance.Final);
        Assert.Equal(PortalOpeningStatusDto.UnderCertificationMessage, provisional.Data.Message);
        Assert.Empty(eventsBefore);
        Assert.Equal("UNDER_CERTIFICATION", underCert.Status);
        Assert.Null(underCert.Opening);
        // The Wave B link is reused: the same facility, never a second one.
        Assert.Equal(facilityId, activated.FacilityId);
        Assert.Equal("CERTIFIED", final.Data!.OpeningBalance!.Status);
        Assert.True(final.Data.OpeningBalance.Final);
        Assert.Equal(CreditFacility.BankDate(h.Clock.Now), final.Data.OpeningBalance.CertifiedOn);
        Assert.Equal("CERTIFIED", opened.Status);
        Assert.NotNull(opened.Opening);
        var ev = Assert.Single(await h.B.PortalEventsAsync(), e => e.EventType == RhshfCallbackEventType.OpeningCertified);
        Assert.Contains("FACILITY_OPENING_BALANCE_CERTIFIED", ev.PayloadJson);
        Assert.Contains("\"openingBalance\"", ev.PayloadJson);
    }

    // ── Evidence pack intake ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task H_PACK_and_H_DUP_a_pack_is_schema_checked_hashed_and_kept_once_on_source_and_pack_id_and_its_files_are_fingerprinted()
    {
        var h = await HistoricalHarness.StartAsync(nameof(H_PACK_and_H_DUP_a_pack_is_schema_checked_hashed_and_kept_once_on_source_and_pack_id_and_its_files_are_fingerprinted));
        var fac = await h.FacIdAsync();
        var good = HistoricalHarness.Pack("PK-1", fac, [HistoricalHarness.Record("SUP-1", T.SupplierPayment, 10m)]);

        var badHash = await h.ReceivePackAsync(good with { PackHash = new string('a', 64) });
        var badType = await h.ReceivePackAsync(HistoricalHarness.Pack("PK-2", fac, [HistoricalHarness.Record("X", "LOAN_BALANCE", 10m)]));
        var twice = await h.ReceivePackAsync(HistoricalHarness.Pack("PK-3", fac, [HistoricalHarness.Record("A", T.Eop, 1m), HistoricalHarness.Record("A", T.Eop, 1m)]));
        var sameHands = await h.ReceivePackAsync(HistoricalHarness.Pack("PK-4", fac,
            [HistoricalHarness.Record("B", T.Eop, 1m) with { Maker = "Ade", Checker = "ade" }]));
        var pennies = await h.ReceivePackAsync(HistoricalHarness.Pack("PK-5", fac, [HistoricalHarness.Record("C", T.Eop, 1.005m)]));
        var first = await h.ReceivePackAsync(good);
        var repeat = await h.ReceivePackAsync(good);
        var otherContent = await h.ReceivePackAsync(HistoricalHarness.Pack("PK-1", fac, [HistoricalHarness.Record("SUP-9", T.SupplierPayment, 99m)]), "different-body");
        var wrongFile = await h.AttachFileAsync("PK-1", "SUP-1", "not the evidence"u8.ToArray());
        var rightFile = await h.AttachFileAsync("PK-1", "SUP-1", System.Text.Encoding.UTF8.GetBytes("evidence SUP-1"));

        Assert.All(new[] { badHash, badType, twice, sameHands, pennies }, r => Assert.StartsWith(ReceiveHistoricalEvidencePackHandler.InvalidPrefix, r.Error));
        Assert.True(first.IsSuccess, first.Error);
        Assert.False(first.Data!.Duplicate);
        Assert.True(repeat.Data!.Duplicate);
        Assert.StartsWith(ReceiveHistoricalEvidencePackHandler.ConflictPrefix, otherContent.Error);
        Assert.False(wrongFile.IsSuccess);
        Assert.True(rightFile.IsSuccess, rightFile.Error);
        Assert.Equal(HistoricalHarness.Sha("evidence SUP-1"), rightFile.Data);
        await using var db = h.Ctx();
        Assert.Equal(1, await db.HistoricalEvidencePacks.CountAsync());
        Assert.NotNull((await db.HistoricalEvidenceRecords.SingleAsync()).FileStoragePath);
    }

    // ── Restart, replay, audit, switch ─────────────────────────────────────────────────────────

    [Fact]
    public async Task HIST_027_every_step_can_be_run_again_and_core_banking_being_down_writes_nothing()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_027_every_step_can_be_run_again_and_core_banking_being_down_writes_nothing));
        var loan = h.WetSeasonLoan();
        h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        var o = await h.DiscoveredAsync();
        h.Sim.RejectNext("read", System.Net.HttpStatusCode.ServiceUnavailable, "Core banking is down");

        var down = await h.ReconstructAsync(o.Id);
        Assert.False(down.IsSuccess);
        Assert.Empty((await h.DetailAsync(o.Id)).Certifications);
        Assert.Null((await h.DetailAsync(o.Id)).Snapshot);

        Assert.Equal(o.Id, (await h.DiscoveredAsync()).Id);
        await h.ReconstructedAsync(o.Id);
        await h.ReconstructedAsync(o.Id);
        await h.CertifyAsync(o.Id);
        await h.ActivatedAsync(o.Id);
        await h.ActivatedAsync(o.Id);
        Assert.False((await h.ReconstructAsync(o.Id)).IsSuccess);

        await using var db = h.Ctx();
        Assert.Equal(1, await db.HistoricalFacilityOnboardings.CountAsync());
        Assert.Equal(1, await db.HistoricalFinancialSnapshots.CountAsync());
        Assert.Equal(1, await db.OpeningBalanceCertifications.CountAsync());
        Assert.Equal(1, await db.CreditFacilities.CountAsync());
        Assert.Equal(await db.HistoricalSourceClaims.Select(c => c.SourceRecordId).Distinct().CountAsync(), await db.HistoricalSourceClaims.CountAsync());
    }

    [Fact]
    public async Task HIST_029_replaying_the_reconstruction_gives_the_same_figures_and_hash()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_029_replaying_the_reconstruction_gives_the_same_figures_and_hash));
        var loan = h.WetSeasonLoan();
        h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        h.Repay(loan.Id, new DateOnly(2026, 8, 1), 1_000_000m, type: SimPaymentType.GmpOffset);
        var read = (await h.B.Cbs().GetLoanWithTransactionsAsync(loan.Id)).Value;
        var identity = new HistoricalIdentity("FAC", "RH-SHF-DRY-2026", "2026-DRY", loan.Id, loan.AccountNo, "NGN");
        var none = new HashSet<(string, string)>();

        var a = HistoricalReconstruction.Reconstruct(identity, read, HistoricalHarness.Cutover, [], null, none, SimPaymentType.GmpOffset.Id);
        var b = HistoricalReconstruction.Reconstruct(identity, read with { Transactions = read.Transactions.Reverse().ToList() }, HistoricalHarness.Cutover, [],
            null, none, SimPaymentType.GmpOffset.Id);
        var o = await h.DiscoveredAsync();
        var first = await h.ReconstructedAsync(o.Id);
        var second = await h.ReconstructedAsync(o.Id);

        Assert.Equal(a.Hash, b.Hash);
        Assert.Equal(a.Figures, b.Figures);
        Assert.Equal(first.Snapshot!.SnapshotHash, second.Snapshot!.SnapshotHash);
        Assert.Equal(1, second.Snapshot.Version);
        Assert.Contains(await h.AuditAsync(o.Id), x => x.Action == "ReconstructedUnchanged");
    }

    [Fact]
    public async Task HIST_030_and_H_FLOW_every_step_of_the_nine_is_audited_in_order_by_whom()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_030_and_H_FLOW_every_step_of_the_nine_is_audited_in_order_by_whom));
        var loan = h.WetSeasonLoan();
        await h.ReceivePackAsync(HistoricalHarness.Pack("PK-A", await h.FacIdAsync(), [HistoricalHarness.Record("EOP-1", T.Eop, 1m)]));
        var (o, _) = await h.OnboardAsync();
        h.Repay(loan.Id, new DateOnly(2026, 11, 28), 10_000m);
        await h.CheckAfterAsync(o.Id);

        var audit = await h.AuditAsync(o.Id);

        Assert.Equal(["Discovered", "Reconstructed", "CertificationSubmitted", "CertificationStage", "CertificationStage", "CertificationStage", "Certified",
            "Activated", "CheckedAfterActivation"], audit.Select(a => a.Action).ToArray());
        Assert.Equal(Enumerable.Range(1, audit.Count), audit.Select(a => a.Sequence));
        Assert.Contains(audit, a => a.ActorName == HistoricalHarness.Name(HistoricalHarness.IcChecker));
        Assert.Contains(audit, a => a.Detail.Contains("Nothing was posted to core banking"));
    }

    [Fact]
    public async Task SW_5_with_historical_onboarding_off_nothing_is_discovered_received_reconstructed_certified_or_activated()
    {
        var h = await HistoricalHarness.StartAsync(nameof(SW_5_with_historical_onboarding_off_nothing_is_discovered_received_reconstructed_certified_or_activated));
        var loan = h.WetSeasonLoan();
        var o = await h.DiscoveredAsync();
        h.B.Off(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled);

        Assert.False((await h.DiscoverAsync()).IsSuccess);
        Assert.False((await h.DiscoverLoanAsync(loan.Id)).IsSuccess);
        Assert.False((await h.ReceivePackAsync(HistoricalHarness.Pack("PK-OFF", await h.FacIdAsync(), [HistoricalHarness.Record("E", T.Eop, 1m)]))).IsSuccess);
        Assert.False((await h.ReconstructAsync(o.Id)).IsSuccess);
        Assert.False((await h.SubmitAsync(o.Id)).IsSuccess);
        Assert.False((await h.ActivateAsync(o.Id)).IsSuccess);
        await using var db = h.Ctx();
        Assert.Equal(0, await db.HistoricalEvidencePacks.CountAsync());
        Assert.Equal(0, await db.HistoricalFinancialSnapshots.CountAsync());
    }

    [Fact]
    public async Task H1_nothing_is_reconstructed_until_the_bank_sets_the_cutover_and_a_changed_cutover_needs_recertification()
    {
        var h = await HistoricalHarness.StartAsync(nameof(H1_nothing_is_reconstructed_until_the_bank_sets_the_cutover_and_a_changed_cutover_needs_recertification),
            setCutover: false);
        h.WetSeasonLoan();
        var o = await h.DiscoveredAsync();

        var unset = await h.ReconstructAsync(o.Id);
        await h.SetCutoverAsync(HistoricalHarness.Cutover);
        await h.ReconstructedAsync(o.Id);
        await h.CertifyAsync(o.Id);
        await h.SetCutoverAsync(new DateOnly(2026, 10, 31));
        var moved = await h.ActivateAsync(o.Id);

        Assert.False(unset.IsSuccess);
        Assert.Equal(HistoricalOnboardingSteps.NoCutover, unset.Error);
        Assert.False(moved.IsSuccess);
        Assert.Equal(nameof(OpeningBalanceCertificationStatus.Superseded), (await h.DetailAsync(o.Id)).Certifications.Single().Status);
    }

    // ── The register and the tables ────────────────────────────────────────────────────────────

    [Fact]
    public void H_EXC_every_historical_exception_is_in_the_one_register_never_clears_itself_on_the_nightly_read_and_only_reminders_leave_the_loan_free()
    {
        var types = Enum.GetValues<ServicingExceptionType>().Where(ServicingReconciliationRules.IsHistoricalCheck).ToList();

        Assert.Equal(20, types.Count);
        Assert.All(types, t => Assert.False(ServicingReconciliationRules.ClearsItself(t), t.ToString()));
        var free = new[] { ServicingExceptionType.HistoricalLateArrival, ServicingExceptionType.HistoricalReversalMismatch, ServicingExceptionType.HistoricalSnapshotChanged };
        Assert.All(types, t => Assert.Equal(free.Contains(t), ServicingReconciliationRules.IsHistoricalReminder(t)));
        Assert.All(types, t => Assert.Equal(!free.Contains(t), ServicingReconciliationRules.HoldsMoney(t)));
        Assert.All(types, t => Assert.Equal(!free.Contains(t), HistoricalOnboardingSteps.BlocksCertification(t)));
    }

    [Fact]
    public async Task H_TBL_and_H_DUP_and_DOD_13_the_tables_hold_each_race_unique_in_the_database()
    {
        var h = await HistoricalHarness.StartAsync(nameof(H_TBL_and_H_DUP_and_DOD_13_the_tables_hold_each_race_unique_in_the_database));
        await using var db = h.Ctx();
        bool Unique<TEntity>(params string[] columns) => db.Model.FindEntityType(typeof(TEntity))!.GetIndexes()
            .Any(i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(columns));
        bool Token<TEntity>(string column) => db.Model.FindEntityType(typeof(TEntity))!.FindProperty(column)!.IsConcurrencyToken;

        Assert.True(Unique<HistoricalFacilityOnboarding>(nameof(HistoricalFacilityOnboarding.CbsLoanId)));
        Assert.True(Unique<HistoricalFacilityOnboarding>(nameof(HistoricalFacilityOnboarding.CaseKey)));
        Assert.True(Unique<HistoricalSourceClaim>(nameof(HistoricalSourceClaim.SourceSystem), nameof(HistoricalSourceClaim.SourceRecordId)));
        Assert.True(Unique<HistoricalEvidencePack>(nameof(HistoricalEvidencePack.Source), nameof(HistoricalEvidencePack.PackId)));
        Assert.True(Unique<HistoricalEvidenceRecord>(nameof(HistoricalEvidenceRecord.PackId), nameof(HistoricalEvidenceRecord.SourceRecordId)));
        Assert.True(Unique<HistoricalFinancialSnapshot>(nameof(HistoricalFinancialSnapshot.OnboardingId), nameof(HistoricalFinancialSnapshot.SnapshotVersion)));
        Assert.True(Unique<HistoricalSourceAttribution>(nameof(HistoricalSourceAttribution.SnapshotId), nameof(HistoricalSourceAttribution.SourceSystem),
            nameof(HistoricalSourceAttribution.SourceRecordId)));
        Assert.True(Unique<OpeningBalanceCertification>(nameof(OpeningBalanceCertification.LiveKey)));
        Assert.True(Unique<HistoricalOnboardingAudit>(nameof(HistoricalOnboardingAudit.OnboardingId), nameof(HistoricalOnboardingAudit.Sequence)));
        Assert.True(Unique<CreditFacility>(nameof(CreditFacility.CbsLoanId)));
        Assert.True(Token<HistoricalFacilityOnboarding>(nameof(HistoricalFacilityOnboarding.Revision)));
        Assert.True(Token<OpeningBalanceCertification>(nameof(OpeningBalanceCertification.Revision)));
        Assert.Equal(typeof(decimal), db.Model.FindEntityType(typeof(HistoricalFinancialSnapshot))!.FindProperty(nameof(HistoricalFinancialSnapshot.OpeningTotal))!.ClrType);
        Assert.Equal(2, db.Model.FindEntityType(typeof(HistoricalFinancialSnapshot))!.FindProperty(nameof(HistoricalFinancialSnapshot.OpeningTotal))!.GetScale());
    }

    [Fact]
    public async Task H_EXC_and_HIST_011_and_HIST_012_interest_and_charges_core_banking_does_not_agree_with_are_held()
    {
        var h = await HistoricalHarness.StartAsync(nameof(H_EXC_and_HIST_011_and_HIST_012_interest_and_charges_core_banking_does_not_agree_with_are_held));
        var loan = h.WetSeasonLoan();
        h.Sim.AddCharge(loan.Id, new DateOnly(2026, 7, 1), 10_000m);
        h.Repay(loan.Id, new DateOnly(2026, 7, 2), 400_000m);
        var schedule = h.Sim.FindLoan(loan.Id)!.Schedule;
        // Core banking's summary drifts from its own transactions: more interest and fees recorded as paid than they carry.
        schedule[3].InterestPaid += 50m;
        schedule[3].FeePaid += 25m;
        var o = await h.DiscoveredAsync();

        var d = await h.ReconstructedAsync(o.Id);

        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalInterestMismatch) && x.BlocksCertification);
        Assert.Contains(d.Exceptions, x => x.Type == nameof(ServicingExceptionType.HistoricalChargeMismatch) && x.BlocksCertification);
        Assert.False((await h.SubmitAsync(o.Id)).IsSuccess);
    }

    [Fact]
    public async Task H_EXC_and_DOD_12_a_counted_repayment_reversed_after_activation_is_found_by_the_nightly_run_held_for_a_person_and_never_holds_the_loan()
    {
        var h = await HistoricalHarness.StartAsync(nameof(H_EXC_and_DOD_12_a_counted_repayment_reversed_after_activation_is_found_by_the_nightly_run_held_for_a_person_and_never_holds_the_loan));
        h.B.On(FinancialSwitchNames.ServicingReadBackEnabled, FinancialSwitchNames.ServicingReconciliationEnabled);
        var loan = h.WetSeasonLoan();
        var counted = h.Repay(loan.Id, new DateOnly(2026, 7, 1), 4_000_000m);
        var (o, activation) = await h.OnboardAsync();
        h.Sim.Undo(loan.Id, counted.Id);

        await using (var db = h.Ctx())
        {
            var job = new ServicingReconciliationJob(new Persistence.Repositories.Servicing.LoanServicingRepository(db),
                new Persistence.Repositories.Servicing.CreditFacilityRepository(db), h.Sync(db), h.Switches, db,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ServicingReconciliationJob>.Instance,
                historical: new CheckHistoricalFacilityAfterActivationHandler(h.Repo(db), h.Svc(db), h.B.Cbs(), h.Switches), historicalRepo: h.Repo(db));
            Assert.NotNull(await job.RunAsync(ServicingReconciliationTrigger.Manual, null, "test"));
        }

        var held = Assert.Single(await h.ExceptionsAsync(o.Id), x => x.ExceptionType == ServicingExceptionType.HistoricalReversalMismatch);
        Assert.Equal(ServicingExceptionStatus.Open, held.Status);
        Assert.Equal(activation.FacilityId, held.FacilityId);
        Assert.False(ServicingReconciliationRules.HoldsMoney(held.ExceptionType));
        // The certified history is kept as certified; core banking's balance stands.
        Assert.Equal(nameof(OpeningBalanceCertificationStatus.Activated), (await h.DetailAsync(o.Id)).Certifications.Single().Status);
    }

    [Fact]
    public async Task HIST_028_two_activations_racing_on_two_contexts_land_once()
    {
        var h = await HistoricalHarness.StartAsync(nameof(HIST_028_two_activations_racing_on_two_contexts_land_once));
        h.WetSeasonLoan();
        var o = await h.DiscoveredAsync();
        await h.ReconstructedAsync(o.Id);
        await h.CertifyAsync(o.Id);

        // Both read the certified onboarding before either saves; the onboarding's revision lets one land.
        await using var a = h.Ctx();
        await using var b = h.Ctx();
        var oa = await a.HistoricalFacilityOnboardings.SingleAsync(x => x.Id == o.Id);
        var ob = await b.HistoricalFacilityOnboardings.SingleAsync(x => x.Id == o.Id);
        Assert.True(oa.Activate(h.Clock.Now).IsSuccess);
        Assert.True(ob.Activate(h.Clock.Now).IsSuccess);
        await a.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
    }
}
