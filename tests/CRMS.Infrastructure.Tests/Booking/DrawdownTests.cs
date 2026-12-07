using CRMS.Application.Common;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Rhshf;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 FR-004, FR-008, BK-01, BK-13, BK-14, BK-15, BI-02, BI-03, BI-05, BI-06, BI-09, BI-10, AC-03, AC-04, AC-11
/// (BD-01, BD-04): the issue's own example. An approved EOP of 700m, a final offer of 500m, a progressive facility
/// approved in core banking for 500m, and a drawdown of 350m: four figures, each kept apart, the receivable only
/// what core banking disbursed. Against the core banking simulator, on a multi-disbursement product.
/// </summary>
public class DrawdownTests
{
    public const decimal Eop = 700_000_000m;
    public const decimal Offer = 500_000_000m;

    /// <summary>An RH-SHF case whose EOP total is 700m, ratified at 500m (RhshfOfferBelowEop's rule), at disbursement.</summary>
    public static RhshfCreditProfile CaseWithOfferBelowEop(decimal eop = Eop, decimal offer = Offer)
    {
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Alliedsoft Limited", rcNumber: "RC123456", tin: "01234567-0001",
            boaAccountNumber: BookingHarness.Account, contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: eop, currency: "NGN", farmerCount: 1200,
            callbackUrl: "https://portal.example.gov.ng/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: DateTime.UtcNow, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null).Value;
        foreach (var stage in new[]
                 {
                     RhshfProfilingStage.CompanyVerification, RhshfProfilingStage.CreditBureauCheck, RhshfProfilingStage.EopReview,
                     RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit,
                 })
            profile.AdvanceStageForTest(stage);
        profile.AppraiseWithFinancials(Guid.NewGuid(), RhshfAppraisalOutcome.Proceed, null);
        profile.ClearLegalForTest();
        profile.ReviewRisk(Guid.NewGuid(), RhshfRiskReviewOutcome.Cleared, null);
        profile.AdvanceToRatification();
        var ratified = profile.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, offer, null, null, [], offerMayBeBelowEop: true);
        Assert.True(ratified.IsSuccess, ratified.IsFailure ? ratified.Error : null);
        profile.AdvanceToPreDeploymentFromOffer();
        var template = RhshfPreDeploymentChecklistTemplate.Create("Gate Item", null, isMandatory: true, sortOrder: 10).Value;
        profile.SeedPreDeploymentChecklist([template]);
        var item = profile.PreDeploymentChecklist.Single(i => i.CycleNumber == profile.CurrentCycleNumber);
        profile.ConfirmPreDeploymentChecklistItem(item.Id, Guid.NewGuid(), true, null);
        profile.CompletePreDeploymentVerification(Guid.NewGuid(), null);
        return profile;
    }

    private static async Task<BookingHarness> ProgressiveBookedAsync(string name)
    {
        var h = new BookingHarness(name);
        await SeedBelowEopAsync(h);
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker, FinancialSwitchNames.FacilityPartialDrawdowns);
        await h.ApprovedRequestAsync(basis: FacilityDrawdownBasis.Progressive);
        var booked = await h.BookAsync();
        Assert.True(booked.IsSuccess, booked.Error);
        return h;
    }

    internal static async Task SeedBelowEopAsync(BookingHarness h)
    {
        await h.SeedAsync();
        await using var db = h.Ctx();
        // Replace the seeded case with the 700m / 500m one, keeping the harness's ids.
        var seeded = await new Persistence.Repositories.Rhshf.RhshfCreditProfileRepository(db).GetByIdAsync(h.ProfileId);
        var offer = await new Persistence.Repositories.Rhshf.RhshfOfferRepository(db).GetByProfileAndCycleAsync(h.ProfileId, 1);
        db.RhshfOffers.Remove(offer!);
        db.RhshfCreditProfiles.Remove(seeded!);
        await db.SaveChangesAsync();
        var profile = CaseWithOfferBelowEop();
        db.RhshfCreditProfiles.Add(profile);
        db.RhshfOffers.Add(Servicing.FacilityTestCases.AcceptedOffer(profile));
        await db.SaveChangesAsync();
        h.ProfileId = profile.Id;
        h.CaseReference = profile.Reference;
    }

    private static async Task<ApplicationResult<FacilityDrawdownDto>> AskAsync(BookingHarness h, Guid facilityId, decimal amount, string? utilisation = null, Guid? by = null)
    {
        await using var db = h.Ctx();
        var who = by ?? BookingHarness.Officer;
        return await new RequestFacilityDrawdownHandler(new CreditFacilityRepository(db), h.CreateApproval(db), h.SubmitApproval(db), h.Switches,
                h.RoleRepo(), db, h.Clock)
            .Handle(new RequestFacilityDrawdownCommand(facilityId, amount, null, utilisation, who, BookingHarness.Name(who)));
    }

    private static async Task<ApplicationResult<FacilityDrawdownDto>> DecideAsync(BookingHarness h, Guid facilityId, Guid drawdownId, bool approve, Guid? by = null)
    {
        await using var db = h.Ctx();
        var who = by ?? BookingHarness.Gm;
        return await new DecideFacilityDrawdownHandler(new CreditFacilityRepository(db), new ApprovalRepository(db), h.DecideApproval(db), h.Switches, db, h.Clock)
            .Handle(new DecideFacilityDrawdownCommand(facilityId, drawdownId, approve, approve ? null : "Not this season.", who, BookingHarness.Name(who)));
    }

    private static FacilityDrawdownExecution Execution(BookingHarness h, Persistence.CRMSDbContext db) => new(new CreditFacilityRepository(db),
        new ApprovalRepository(db), h.ApprovalGate(db), h.Cbs(), h.Switches, h.RoleRepo(), db, NullLogger<FacilityDrawdownExecution>.Instance, h.Events(db));

    private static async Task<ApplicationResult<FacilityDrawdownDto>> SendAsync(BookingHarness h, Guid facilityId, Guid drawdownId)
    {
        await using var db = h.Ctx();
        return await Execution(h, db).Handle(new ExecuteFacilityDrawdownCommand(facilityId, drawdownId, BookingHarness.Officer, "Dayo Disbursement"));
    }

    private static async Task<ApplicationResult<FacilityDrawdownDto>> ResolveAsync(BookingHarness h, Guid facilityId, Guid drawdownId)
    {
        await using var db = h.Ctx();
        return await Execution(h, db).Handle(new ResolveFacilityDrawdownCommand(facilityId, drawdownId, BookingHarness.Officer, "Dayo Disbursement"));
    }

    private static async Task<FacilityDrawdownDto> DrawAsync(BookingHarness h, Guid facilityId, decimal amount)
    {
        var asked = await AskAsync(h, facilityId, amount);
        Assert.True(asked.IsSuccess, asked.Error);
        var approved = await DecideAsync(h, facilityId, asked.Data!.Id, approve: true);
        Assert.True(approved.IsSuccess, approved.Error);
        var sent = await SendAsync(h, facilityId, asked.Data.Id);
        Assert.True(sent.IsSuccess, sent.Error);
        return sent.Data!;
    }

    [Fact]
    public async Task BK_01_AC_03_The_EOP_above_the_offer_the_offer_governs_the_booking()
    {
        var h = await ProgressiveBookedAsync(nameof(BK_01_AC_03_The_EOP_above_the_offer_the_offer_governs_the_booking));

        var f = (await h.FacilityAsync())!;
        var loan = h.Sim.LoansOfClient(h.Client.Id).Single();
        Assert.Equal(Eop, f.ApprovedEopAmount);
        Assert.Equal(Offer, f.ApprovedAmount);
        Assert.Equal(Offer, f.FacilityLimit);
        Assert.Equal(Offer, loan.ApprovedPrincipal);
        Assert.NotEqual(f.ApprovedEopAmount, f.ApprovedAmount);
    }

    [Fact]
    public async Task BK_13_AC_04_FR_004_A_500m_limit_with_a_350m_drawdown_keeps_every_figure_apart()
    {
        var h = await ProgressiveBookedAsync(nameof(BK_13_AC_04_FR_004_A_500m_limit_with_a_350m_drawdown_keeps_every_figure_apart));
        var before = (await h.FacilityAsync())!;

        // Booked for the limit, nothing drawn: core banking holds an approved loan and nothing is owed yet (BD-01).
        Assert.Equal(CreditFacilityStatus.Booked, before.Status);
        Assert.Null(before.BookedPrincipal);
        Assert.Null(before.DrawnPrincipal);
        Assert.Equal(SimLoanStatus.Approved, h.Sim.FindLoan(before.CbsLoanId!.Value)!.Status);

        var drawn = await DrawAsync(h, before.Id, 350_000_000m);

        var f = (await h.FacilityAsync())!;
        Assert.Equal(FacilityDrawdownStatus.Confirmed, drawn.Status);
        Assert.Equal(Eop, f.ApprovedEopAmount);
        Assert.Equal(Offer, f.ApprovedAmount);
        Assert.Equal(Offer, f.FacilityLimit);
        Assert.Equal(350_000_000m, f.DrawnPrincipal);
        Assert.Equal(350_000_000m, f.BookedPrincipal);
        Assert.Equal(150_000_000m, f.UndrawnAmount);
        Assert.Equal(CreditFacilityStatus.Active, f.Status);
        // Core banking agrees: the loan's principal is what was disbursed, not the limit.
        Assert.Equal(350_000_000m, h.Sim.FindLoan(f.CbsLoanId!.Value)!.Principal);
    }

    [Fact]
    public async Task BK_15_BI_02_Partial_drawdowns_add_up_and_never_go_past_the_limit()
    {
        var h = await ProgressiveBookedAsync(nameof(BK_15_BI_02_Partial_drawdowns_add_up_and_never_go_past_the_limit));
        var id = (await h.FacilityAsync())!.Id;

        await DrawAsync(h, id, 350_000_000m);
        await DrawAsync(h, id, 100_000_000m);
        var waiting = await AskAsync(h, id, 40_000_000m);
        var tooMuch = await AskAsync(h, id, 20_000_000m);

        var f = (await h.FacilityAsync())!;
        Assert.Equal(450_000_000m, f.DrawnPrincipal);
        Assert.True(waiting.IsSuccess, waiting.Error);
        // 50m left, 40m already asked for: 20m more would pass the limit.
        Assert.False(tooMuch.IsSuccess);
        Assert.Contains("more than is left to draw", tooMuch.Error);
        Assert.Equal(["-DD1", "-DD2", "-DD3"], f.Drawdowns.OrderBy(d => d.Sequence).Select(d => d.ExternalId[f.FacilityReference.Length..]).ToArray());
        Assert.Equal(2, h.Sim.TransactionsOf(f.CbsLoanId!.Value).Count(t => t.Type == SimTransactionType.Disbursement));
    }

    [Fact]
    public async Task BI_03_BI_05_A_drawdown_is_counted_once_however_often_it_is_confirmed()
    {
        var h = await ProgressiveBookedAsync(nameof(BI_03_BI_05_A_drawdown_is_counted_once_however_often_it_is_confirmed));
        var id = (await h.FacilityAsync())!.Id;
        var d = await DrawAsync(h, id, 350_000_000m);

        var again = await ResolveAsync(h, id, d.Id);
        var resend = await SendAsync(h, id, d.Id);
        await using (var db = h.Ctx())
        {
            var f = (await new CreditFacilityRepository(db).GetByIdAsync(id))!;
            Assert.False(f.ConfirmDrawdown(d.Id, d.CbsTransactionId!.Value, d.DisbursedOn!.Value, 350_000_000m, DateTime.UtcNow));
        }

        Assert.True(again.IsSuccess);
        Assert.True(resend.IsSuccess);
        Assert.Equal(350_000_000m, (await h.FacilityAsync())!.DrawnPrincipal);
        Assert.Single(h.Sim.TransactionsOf((await h.FacilityAsync())!.CbsLoanId!.Value), t => t.Type == SimTransactionType.Disbursement);
    }

    [Fact]
    public async Task BI_06_A_drawdown_whose_answer_was_lost_is_read_back_and_never_sent_twice()
    {
        var h = await ProgressiveBookedAsync(nameof(BI_06_A_drawdown_whose_answer_was_lost_is_read_back_and_never_sent_twice));
        var id = (await h.FacilityAsync())!.Id;
        var asked = await AskAsync(h, id, 350_000_000m);
        await DecideAsync(h, id, asked.Data!.Id, approve: true);
        h.Sim.TimeoutAfterCommit("disburse");
        for (var i = 0; i < 5; i++)
            h.Sim.RejectNext("read", System.Net.HttpStatusCode.ServiceUnavailable, "Core banking is unavailable.");

        var sent = await SendAsync(h, id, asked.Data.Id);
        var pending = (await h.FacilityAsync())!.FindDrawdown(asked.Data.Id)!;
        var sentAgain = await SendAsync(h, id, asked.Data.Id);
        h.Sim.ClearFaults();
        var resolved = await ResolveAsync(h, id, asked.Data.Id);

        Assert.False(sent.IsSuccess);
        Assert.Equal(FacilityDrawdownStatus.PendingReconciliation, pending.Status);
        Assert.Null(pending.ConfirmedAt);
        Assert.False(sentAgain.IsSuccess);
        Assert.Contains("never sent twice", sentAgain.Error);
        Assert.Equal(FacilityDrawdownStatus.Confirmed, resolved.Data!.Status);
        Assert.Equal(350_000_000m, (await h.FacilityAsync())!.DrawnPrincipal);
        Assert.Single(h.Sim.Calls, c => c.Method == "POST" && c.Path.Contains("command=disburse"));
    }

    [Theory]
    [InlineData(502)]
    [InlineData(504)]
    [InlineData(500)]
    [InlineData(409)]
    public async Task BI_06_A_server_or_gateway_error_is_not_a_refusal_the_drawdown_waits_for_a_read_back(int status)
    {
        var h = await ProgressiveBookedAsync($"{nameof(BI_06_A_server_or_gateway_error_is_not_a_refusal_the_drawdown_waits_for_a_read_back)}_{status}");
        var id = (await h.FacilityAsync())!.Id;
        var asked = await AskAsync(h, id, 350_000_000m);
        await DecideAsync(h, id, asked.Data!.Id, approve: true);
        h.Sim.RejectNext("disburse", (System.Net.HttpStatusCode)status, "Bad gateway.");

        var sent = await SendAsync(h, id, asked.Data.Id);
        var sentAgain = await SendAsync(h, id, asked.Data.Id);

        Assert.False(sent.IsSuccess);
        Assert.Equal(FacilityDrawdownStatus.PendingReconciliation, (await h.FacilityAsync())!.FindDrawdown(asked.Data.Id)!.Status);
        Assert.False(sentAgain.IsSuccess);
        Assert.Single(h.Sim.Calls, c => c.Method == "POST" && c.Path.Contains("command=disburse"));
    }

    [Fact]
    public async Task BI_06_A_failed_drawdown_is_read_back_before_it_is_sent_again_and_counted_if_it_landed()
    {
        var h = await ProgressiveBookedAsync(nameof(BI_06_A_failed_drawdown_is_read_back_before_it_is_sent_again_and_counted_if_it_landed));
        var f0 = (await h.FacilityAsync())!;
        var asked = await AskAsync(h, f0.Id, 350_000_000m);
        await DecideAsync(h, f0.Id, asked.Data!.Id, approve: true);
        h.Sim.RejectNext("disburse", System.Net.HttpStatusCode.BadRequest, "The parameter `transactionAmount` is mandatory.");
        var refused = await SendAsync(h, f0.Id, asked.Data.Id);
        Assert.False(refused.IsSuccess);
        Assert.Equal(FacilityDrawdownStatus.Failed, (await h.FacilityAsync())!.FindDrawdown(asked.Data.Id)!.Status);

        // Someone disbursed it in core banking under the drawdown's own reference meanwhile.
        var external = (await h.FacilityAsync())!.FindDrawdown(asked.Data.Id)!.ExternalId;
        Assert.True(h.Sim.Disburse(f0.CbsLoanId!.Value, new DateOnly(2026, 12, 5), 350_000_000m, false, external).IsSuccess);
        var postsBefore = h.Sim.Calls.Count(c => c.Method == "POST" && c.Path.Contains("command=disburse"));

        var again = await SendAsync(h, f0.Id, asked.Data.Id);

        Assert.True(again.IsSuccess, again.Error);
        Assert.Equal(FacilityDrawdownStatus.Confirmed, again.Data!.Status);
        Assert.Equal(postsBefore, h.Sim.Calls.Count(c => c.Method == "POST" && c.Path.Contains("command=disburse"))); // nothing sent
        Assert.Equal(350_000_000m, (await h.FacilityAsync())!.DrawnPrincipal);
        Assert.Single(h.Sim.TransactionsOf(f0.CbsLoanId!.Value), t => t.Type == SimTransactionType.Disbursement);
    }

    [Fact]
    public async Task BI_06_A_failed_drawdown_is_not_sent_again_while_core_banking_cannot_be_read()
    {
        var h = await ProgressiveBookedAsync(nameof(BI_06_A_failed_drawdown_is_not_sent_again_while_core_banking_cannot_be_read));
        var id = (await h.FacilityAsync())!.Id;
        var asked = await AskAsync(h, id, 350_000_000m);
        await DecideAsync(h, id, asked.Data!.Id, approve: true);
        h.Sim.RejectNext("disburse", System.Net.HttpStatusCode.BadRequest, "The parameter `transactionAmount` is mandatory.");
        await SendAsync(h, id, asked.Data.Id);
        h.Sim.RejectNext("read", System.Net.HttpStatusCode.ServiceUnavailable, "Core banking is unavailable.");

        var again = await SendAsync(h, id, asked.Data.Id);

        Assert.False(again.IsSuccess);
        Assert.Single(h.Sim.Calls, c => c.Method == "POST" && c.Path.Contains("command=disburse"));
    }

    [Fact]
    public async Task MC_024_Sending_a_failed_drawdown_again_is_held_while_the_loan_has_an_open_reconciliation_difference()
    {
        var h = await ProgressiveBookedAsync(nameof(MC_024_Sending_a_failed_drawdown_again_is_held_while_the_loan_has_an_open_reconciliation_difference));
        var f0 = (await h.FacilityAsync())!;
        var asked = await AskAsync(h, f0.Id, 350_000_000m);
        await DecideAsync(h, f0.Id, asked.Data!.Id, approve: true);
        h.Sim.RejectNext("disburse", System.Net.HttpStatusCode.BadRequest, "The parameter `transactionAmount` is mandatory.");
        await SendAsync(h, f0.Id, asked.Data.Id);
        await using (var db = h.Ctx())
        {
            db.ServicingReconciliationExceptions.Add(ServicingReconciliationException.Open(f0.Id, f0.FacilityReference,
                ServicingExceptionType.DrawnPrincipalMismatch, ServicingExceptionSeverity.High, "0", "1000", "Core banking shows money the CRMS does not.",
                null, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var again = await SendAsync(h, f0.Id, asked.Data.Id);

        Assert.False(again.IsSuccess);
        Assert.Contains("held", again.Error);
        Assert.Single(h.Sim.Calls, c => c.Method == "POST" && c.Path.Contains("command=disburse"));
    }

    [Fact]
    public async Task BK_14_BI_09_BI_10_AC_11_Supplier_commitments_and_unassigned_inputs_create_no_principal()
    {
        var h = await ProgressiveBookedAsync(nameof(BK_14_BI_09_BI_10_AC_11_Supplier_commitments_and_unassigned_inputs_create_no_principal));
        var id = (await h.FacilityAsync())!.Id;
        var profileBefore = await h.ProfileAsync();

        // A supplier assignment (#75) named as the reason for a drawdown is evidence only: asked, not approved, not sent.
        var asked = await AskAsync(h, id, 120_000_000m, utilisation: "SUP-75-0042");
        var rejected = await DecideAsync(h, id, asked.Data!.Id, approve: false);

        var f = (await h.FacilityAsync())!;
        Assert.Equal("SUP-75-0042", asked.Data.UtilisationReference);
        Assert.Equal(FacilityDrawdownStatus.Rejected, rejected.Data!.Status);
        Assert.Null(f.DrawnPrincipal);
        Assert.Null(f.BookedPrincipal);
        Assert.Equal(f.FacilityLimit, f.UndrawnAmount);
        Assert.DoesNotContain(h.Sim.Calls, c => c.Path.Contains("command=disburse"));
        // The case's own EOP and supplier records are left as they were (BK-26).
        var profileAfter = await h.ProfileAsync();
        Assert.Equal(profileBefore.TotalEopValue, profileAfter.TotalEopValue);
        Assert.Equal(profileBefore.FinancingLines.Count, profileAfter.FinancingLines.Count);
        Assert.Equal(profileBefore.EopLines.Count, profileAfter.EopLines.Count);
    }

    [Fact]
    public async Task BD_04_With_partial_drawdowns_off_no_drawdown_is_asked_and_progressive_booking_is_refused()
    {
        var h = new BookingHarness(nameof(BD_04_With_partial_drawdowns_off_no_drawdown_is_asked_and_progressive_booking_is_refused));
        await SeedBelowEopAsync(h);
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);

        var progressive = await h.RaiseAsync(basis: FacilityDrawdownBasis.Progressive);
        var full = await h.ApprovedRequestAsync();
        await h.BookAsync();
        var drawdown = await AskAsync(h, full.FacilityId, 1_000_000m);

        Assert.False(progressive.IsSuccess);
        Assert.Contains("switched off", progressive.Error);
        Assert.False(drawdown.IsSuccess);
        Assert.Contains("switched off", drawdown.Error);
        // Booked in full: the offer, never the EOP.
        Assert.Equal(Offer, (await h.FacilityAsync())!.DrawnPrincipal);
        Assert.Equal(Offer, h.Sim.LoansOfClient(h.Client.Id).Single().Principal);
    }

    [Fact]
    public async Task FR_008_The_maker_cannot_approve_their_own_drawdown()
    {
        var h = await ProgressiveBookedAsync(nameof(FR_008_The_maker_cannot_approve_their_own_drawdown));
        var id = (await h.FacilityAsync())!.Id;
        h.Roles[BookingHarness.Officer] = [Domain.Constants.Roles.DisbursementOfficer, Domain.Constants.Roles.GMFinance];
        var asked = await AskAsync(h, id, 10_000_000m);

        var self = await DecideAsync(h, id, asked.Data!.Id, approve: true, by: BookingHarness.Officer);
        var admin = await DecideAsync(h, id, asked.Data.Id, approve: true, by: BookingHarness.Admin);
        var notApproved = await SendAsync(h, id, asked.Data.Id);

        Assert.False(self.IsSuccess);
        Assert.False(admin.IsSuccess);
        Assert.False(notApproved.IsSuccess);
        Assert.DoesNotContain(h.Sim.Calls, c => c.Path.Contains("command=disburse"));
    }
}
