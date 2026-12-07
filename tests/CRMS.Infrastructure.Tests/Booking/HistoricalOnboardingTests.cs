using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 FR-016, BK-16, BI-11, AC-10 (BD-07): a Wet Season loan core banking already holds is found by the
/// case's customer, linked to the case's facility by two people, recorded as core banking has it, and never
/// booked or posted again. Against the core banking simulator.
/// </summary>
public class HistoricalOnboardingTests
{
    private const decimal WetSeason = 30_000_000m;

    private static async Task<(BookingHarness H, SimLoan Loan)> WithWetSeasonLoanAsync(string name)
    {
        var h = new BookingHarness(name);
        await h.SeedAsync();
        h.On(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled);
        var day = new DateOnly(2026, 6, 1);
        var loan = h.Sim.CreateLoan(h.Client.Id, BookingHarness.CbsProductId, WetSeason, 1, 9, 12.5m, day, day, "WET-2026-0042", null, false).Value!;
        h.Sim.Approve(loan.Id, day, null);
        h.Sim.Disburse(loan.Id, day, null, toSavings: false);
        return (h, loan);
    }

    private static async Task<ApplicationResult<List<CoreBankingLoanCandidate>>> SearchAsync(BookingHarness h)
    {
        await using var db = h.Ctx();
        return await new SearchCoreBankingLoansForLinkHandler(h.Origins(db), h.Cbs(), new CreditFacilityRepository(db), h.Switches)
            .Handle(new SearchCoreBankingLoansForLinkQuery(FacilityTrack.Rhshf, h.ProfileId));
    }

    private static async Task<ApplicationResult<CreateApprovalRequestResult>> AskAsync(BookingHarness h, long loanId, Guid? by = null)
    {
        await using var db = h.Ctx();
        var who = by ?? BookingHarness.Officer;
        return await new RequestHistoricalFacilityLinkHandler(h.Origins(db), new CreditFacilityRepository(db), h.Cbs(), h.CreateApproval(db),
                h.SubmitApproval(db), h.Switches, h.RoleRepo(), db)
            .Handle(new RequestHistoricalFacilityLinkCommand(FacilityTrack.Rhshf, h.ProfileId, 1, loanId,
                "Wet Season 2026 loan booked in core banking before the CRMS.", who, BookingHarness.Name(who)));
    }

    private static async Task<ApplicationResult<FacilityLinkResultDto>> DecideAsync(BookingHarness h, Guid approvalId, Guid? by = null, bool approve = true)
    {
        await using var db = h.Ctx();
        var who = by ?? BookingHarness.FcChecker;
        return await new DecideHistoricalFacilityLinkHandler(new ApprovalRepository(db), h.DecideApproval(db), h.ApprovalGate(db),
                new CreditFacilityRepository(db), h.Cbs(), h.Switches, db)
            .Handle(new DecideHistoricalFacilityLinkCommand(approvalId, approve, approve ? null : "Not this case's loan.", who, BookingHarness.Name(who)));
    }

    [Fact]
    public async Task FR_016_The_case_customers_loans_are_found_in_core_banking_and_a_linked_one_is_marked()
    {
        var (h, loan) = await WithWetSeasonLoanAsync(nameof(FR_016_The_case_customers_loans_are_found_in_core_banking_and_a_linked_one_is_marked));

        var before = await SearchAsync(h);
        var asked = await AskAsync(h, loan.Id);
        await DecideAsync(h, asked.Data!.Id);
        var after = await SearchAsync(h);

        Assert.True(before.IsSuccess, before.Error);
        var found = Assert.Single(before.Data!);
        Assert.Equal(loan.Id, found.LoanId);
        Assert.Equal("WET-2026-0042", found.ExternalId);
        Assert.Null(found.LinkedFacilityReference);
        Assert.Equal(h.FacilityReference, after.Data!.Single().LinkedFacilityReference);
    }

    [Fact]
    public async Task BK_16_BI_11_AC_10_A_linked_loan_is_recorded_as_core_banking_has_it_and_never_booked_again()
    {
        var (h, loan) = await WithWetSeasonLoanAsync(nameof(BK_16_BI_11_AC_10_A_linked_loan_is_recorded_as_core_banking_has_it_and_never_booked_again));
        var postsBefore = h.Sim.Calls.Count(c => c.Method == "POST");

        var asked = await AskAsync(h, loan.Id);
        var linked = await DecideAsync(h, asked.Data!.Id);

        Assert.True(asked.IsSuccess, asked.Error);
        Assert.True(linked.IsSuccess, linked.Error);
        var f = (await h.FacilityAsync())!;
        Assert.Equal(loan.Id, f.CbsLoanId);
        Assert.Equal(loan.AccountNo, f.CbsLoanAccountNumber);
        Assert.Equal(WetSeason, f.BookedPrincipal);
        Assert.Equal(WetSeason, f.DrawnPrincipal);
        Assert.Equal(CreditFacilityStatus.Active, f.Status);
        Assert.Equal(FacilityBookingOutcome.Linked, f.Attempts.Single().Outcome);
        // Nothing was posted to core banking: no create, no approve, no disburse, no repost.
        Assert.Equal(postsBefore, h.Sim.Calls.Count(c => c.Method == "POST"));

        // And the case is never booked on top of it, with every booking switch off.
        var booked = await h.BookAsync();
        Assert.False(booked.IsSuccess);
        Assert.Contains("never booked again", booked.Error);
        Assert.Equal(0, h.LoanCreates);
        Assert.Single(h.Sim.LoansOfClient(h.Client.Id));
    }

    [Fact]
    public async Task FR_016_A_link_needs_a_second_person_and_the_right_roles()
    {
        var (h, loan) = await WithWetSeasonLoanAsync(nameof(FR_016_A_link_needs_a_second_person_and_the_right_roles));
        h.Roles[BookingHarness.Officer] = [Domain.Constants.Roles.DisbursementOfficer, Domain.Constants.Roles.FinancialControlChecker];

        var byLoanOfficer = await AskAsync(h, loan.Id, by: BookingHarness.LoanOfficer);
        var asked = await AskAsync(h, loan.Id);
        var self = await DecideAsync(h, asked.Data!.Id, by: BookingHarness.Officer);
        var admin = await DecideAsync(h, asked.Data.Id, by: BookingHarness.Admin);

        Assert.False(byLoanOfficer.IsSuccess);
        Assert.False(self.IsSuccess);
        Assert.False(admin.IsSuccess);
        Assert.Null((await h.FacilityAsync())!.CbsLoanId);
    }

    [Fact]
    public async Task BI_11_Another_customers_loan_or_a_loan_already_linked_cannot_be_linked()
    {
        var (h, loan) = await WithWetSeasonLoanAsync(nameof(BI_11_Another_customers_loan_or_a_loan_already_linked_cannot_be_linked));
        var stranger = h.Sim.AddClient("Someone Else Ltd");
        var day = new DateOnly(2026, 6, 1);
        var theirs = h.Sim.CreateLoan(stranger.Id, BookingHarness.CbsProductId, 5_000_000m, 1, 9, 12.5m, day, day, "WET-OTHER", null, false).Value!;

        var other = await AskAsync(h, theirs.Id);
        var asked = await AskAsync(h, loan.Id);
        await DecideAsync(h, asked.Data!.Id);
        var twice = await AskAsync(h, loan.Id);

        Assert.False(other.IsSuccess);
        Assert.Contains("does not belong", other.Error);
        Assert.False(twice.IsSuccess);
        Assert.Contains("already held", twice.Error);
    }

    [Fact]
    public async Task FR_016_With_onboarding_off_nothing_is_searched_or_linked()
    {
        var (h, loan) = await WithWetSeasonLoanAsync(nameof(FR_016_With_onboarding_off_nothing_is_searched_or_linked));
        h.Off(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled);

        Assert.False((await SearchAsync(h)).IsSuccess);
        Assert.False((await AskAsync(h, loan.Id)).IsSuccess);
        Assert.Null(await h.FacilityAsync());
    }
}
