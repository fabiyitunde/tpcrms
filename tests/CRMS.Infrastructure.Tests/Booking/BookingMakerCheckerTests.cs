using System.Text.Json;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 FR-005, FR-006, FR-018, BK-04, BK-05, BK-06, BK-25, BK-28, BK-29, BK-30, BI-08, AC-05: the booking
/// request, its independent approval through the approval engine, and the booking that only that approval lets
/// through, end to end on the RH-SHF track against the core banking simulator.
/// </summary>
public class BookingMakerCheckerTests
{
    private static async Task<BookingHarness> OnAsync(string name)
    {
        var h = new BookingHarness(name);
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);
        return h;
    }

    [Fact]
    public async Task BK_25_A_switch_scoped_to_RHSHF_holds_once_the_facility_carries_the_portal_programme_code()
    {
        // As Financial Controls offers it: the booking switch limited to the RHSHF programme. The facility the raise
        // records carries the portal's programme code (RH-SHF-DRY-2026); the switch must read the same for it.
        var h = new BookingHarness(nameof(BK_25_A_switch_scoped_to_RHSHF_holds_once_the_facility_carries_the_portal_programme_code));
        await h.SeedAsync();
        h.Switches.On[FinancialSwitchNames.FacilityBookingMakerChecker] = [SwitchProgrammes.Rhshf];

        var raised = await h.RaiseAsync();
        Assert.True(raised.IsSuccess, raised.Error);
        Assert.Equal("RH-SHF-DRY-2026", (await h.FacilityAsync())!.Programme);

        var booked = await h.BookAsync();

        Assert.False(booked.IsSuccess);
        Assert.Contains("independent approval", booked.Error);
        Assert.Equal(0, h.LoanCreates);
    }

    [Fact]
    public async Task BK_25_A_switch_scoped_to_the_product_holds_a_first_booking_before_any_facility_exists()
    {
        var h = new BookingHarness(nameof(BK_25_A_switch_scoped_to_the_product_holds_a_first_booking_before_any_facility_exists));
        await h.SeedAsync();
        h.Switches.On[FinancialSwitchNames.FacilityBookingMakerChecker] = [SwitchProgrammes.Rhshf];
        h.Switches.Products[FinancialSwitchNames.FacilityBookingMakerChecker] = [Servicing.FacilityTestCases.RhshfProduct(BookingHarness.CbsProductId).Code];
        Assert.Null(await h.FacilityAsync());

        var booked = await h.BookAsync();

        Assert.False(booked.IsSuccess);
        Assert.Contains("approved by a second person", booked.Error);
        Assert.Equal(0, h.LoanCreates);
    }

    [Fact]
    public async Task BK_25_A_switch_scoped_to_another_programme_or_product_lets_the_old_booking_run()
    {
        var h = new BookingHarness(nameof(BK_25_A_switch_scoped_to_another_programme_or_product_lets_the_old_booking_run));
        await h.SeedAsync();
        h.Switches.On[FinancialSwitchNames.FacilityBookingMakerChecker] = [SwitchProgrammes.Rhshf];
        h.Switches.Products[FinancialSwitchNames.FacilityBookingMakerChecker] = ["SOME-OTHER-PRODUCT"];

        var booked = await h.BookAsync();

        Assert.True(booked.IsSuccess, booked.Error);
        Assert.Equal(1, h.LoanCreates);
    }

    [Fact]
    public async Task FR_005_FR_018_A_booking_request_carries_its_offer_amount_evidence_correlation_and_key()
    {
        var h = await OnAsync(nameof(FR_005_FR_018_A_booking_request_carries_its_offer_amount_evidence_correlation_and_key));

        var raised = await h.RaiseAsync(key: "BOOK-KEY-1");

        Assert.True(raised.IsSuccess, raised.Error);
        var r = raised.Data!;
        Assert.Equal(FacilityBookingRequestStatus.AwaitingApproval, r.Status);
        Assert.Equal(h.FacilityReference, r.FacilityReference);
        Assert.Equal("Alliedsoft Limited", r.BorrowerPartyName);
        Assert.NotNull(r.BorrowerPartyId);
        Assert.Equal("RH-SHF-DRY-2026", r.Programme);
        Assert.NotNull(r.OfferId);
        Assert.NotNull(r.OfferVersion);
        Assert.NotNull(r.ProductId);
        Assert.Equal(Servicing.FacilityTestCases.RhshfAmount, r.Amount);
        Assert.Equal(Servicing.FacilityTestCases.RhshfAmount, r.ApprovedAmount);
        Assert.Equal(new DateOnly(2026, 12, 7), r.RequiredBookingDate);
        Assert.Equal(FacilityDrawdownBasis.FullAtBooking, r.DrawdownBasis);
        Assert.Equal("corr-booking-1", r.CorrelationId);
        Assert.Equal("BOOK-KEY-1", r.IdempotencyKey);
        Assert.Equal($"{h.FacilityReference}-BOOK", r.InstructionReference);
        Assert.NotNull(r.ApprovalRequestId);
        // The readiness as the maker saw it is sealed on the request, with its fingerprint (FR-018).
        var conditions = JsonDocument.Parse(r.ConditionsEvidenceJson).RootElement;
        Assert.True(conditions.GetArrayLength() >= 8);
        Assert.All(conditions.EnumerateArray(), c => Assert.True(c.GetProperty("passed").GetBoolean()));
        Assert.Equal(FacilityBookingRequest.Sha256(r.ConditionsEvidenceJson), r.EvidenceSha256);
        Assert.Single(r.Events);

        var approval = await h.ApprovalAsync(r.ApprovalRequestId!.Value);
        Assert.Equal(ApprovalActionType.FacilityBooking, approval!.ActionType);
        Assert.Equal(ApprovalRequestStatus.Submitted, approval.Status);
        Assert.Equal(ApprovalStage.FinancialControlChecker, approval.CurrentStage);
        Assert.Equal(r.Amount, approval.Amount);
    }

    [Fact]
    public async Task BK_05_The_maker_cannot_approve_their_own_booking()
    {
        var h = await OnAsync(nameof(BK_05_The_maker_cannot_approve_their_own_booking));
        // The maker also holds GM Finance: the separate-people rule is all that stops them.
        h.Roles[BookingHarness.Officer] = [Domain.Constants.Roles.DisbursementOfficer, Domain.Constants.Roles.GMFinance];
        var raised = await h.RaiseAsync();

        var self = await h.DecideAsync(raised.Data!.Id, approve: true, by: BookingHarness.Officer);

        Assert.False(self.IsSuccess);
        Assert.Contains("second person", self.Error);
        Assert.Equal(FacilityBookingRequestStatus.AwaitingApproval, (await h.RequestAsync(raised.Data.Id))!.Status);
    }

    [Fact]
    public async Task FR_006_No_administrator_bypass_and_the_checker_is_GM_Finance_by_default()
    {
        var h = await OnAsync(nameof(FR_006_No_administrator_bypass_and_the_checker_is_GM_Finance_by_default));
        var raised = await h.RaiseAsync();

        var admin = await h.DecideAsync(raised.Data!.Id, approve: true, by: BookingHarness.Admin);
        var fcChecker = await h.DecideAsync(raised.Data.Id, approve: true, by: BookingHarness.FcChecker);
        var gm = await h.DecideAsync(raised.Data.Id, approve: true, by: BookingHarness.Gm);

        Assert.False(admin.IsSuccess);
        Assert.Contains("system administrator", admin.Error);
        Assert.False(fcChecker.IsSuccess);
        Assert.True(gm.IsSuccess, gm.Error);
        var r = gm.Data!;
        Assert.Equal(FacilityBookingRequestStatus.Approved, r.Status);
        Assert.Equal(BookingHarness.Name(BookingHarness.Gm), r.CheckerName);
        Assert.NotNull(r.DecidedAt);
        Assert.Equal(ApprovalRoles.RoleFor(ApprovalStage.FinancialControlChecker, ApprovalActionType.FacilityBooking), Domain.Constants.Roles.GMFinance);
    }

    [Fact]
    public async Task BK_04_AC_05_A_valid_offer_with_its_approval_books_once_on_the_approved_instruction()
    {
        var h = await OnAsync(nameof(BK_04_AC_05_A_valid_offer_with_its_approval_books_once_on_the_approved_instruction));
        var approved = await h.ApprovedRequestAsync();

        var booked = await h.BookAsync();

        Assert.True(booked.IsSuccess, booked.Error);
        Assert.Equal(1, h.LoanCreates);
        var facility = (await h.FacilityAsync())!;
        Assert.Equal(CreditFacilityStatus.Active, facility.Status);
        Assert.Equal(Servicing.FacilityTestCases.RhshfAmount, facility.BookedPrincipal);
        var request = (await h.RequestAsync(approved.Id))!;
        Assert.Equal(FacilityBookingRequestStatus.Booked, request.Status);
        Assert.Equal(facility.CbsLoanId, request.CbsLoanId);
        Assert.NotNull(request.ConfirmedAt);
        Assert.Null(request.OpenSlot);
        // The approval was used once, under the request's own instruction reference.
        var approval = (await h.ApprovalAsync(approved.ApprovalRequestId!.Value))!;
        Assert.Equal(request.InstructionReference, approval.ExecutionClaimKey);
        // Every move is in the request's history (FR-018).
        Assert.Equal(
            [FacilityBookingRequestStatus.AwaitingApproval, FacilityBookingRequestStatus.Approved, FacilityBookingRequestStatus.Submitted, FacilityBookingRequestStatus.Booked],
            request.Events.OrderBy(e => e.Sequence).Select(e => e.ToStatus).ToArray());
    }

    [Fact]
    public async Task BI_08_With_maker_checker_on_a_booking_without_an_approved_request_sends_nothing_to_core_banking()
    {
        var h = await OnAsync(nameof(BI_08_With_maker_checker_on_a_booking_without_an_approved_request_sends_nothing_to_core_banking));

        var none = await h.BookAsync();
        var raised = await h.RaiseAsync();
        var awaiting = await h.BookAsync();

        Assert.False(none.IsSuccess);
        Assert.Contains("approved by a second person", none.Error);
        Assert.False(awaiting.IsSuccess);
        Assert.Contains(raised.Data!.Reference, awaiting.Error);
        Assert.Empty(h.Sim.Calls.Where(c => c.Method == "POST"));
        Assert.Empty((await h.ProfileAsync()).Disbursements);
    }

    [Fact]
    public async Task BK_30_Only_the_booking_role_raises_or_books_and_it_is_checked_on_the_server()
    {
        var h = await OnAsync(nameof(BK_30_Only_the_booking_role_raises_or_books_and_it_is_checked_on_the_server));

        var byLoanOfficer = await h.RaiseAsync(by: BookingHarness.LoanOfficer);
        var byAdmin = await h.RaiseAsync(by: BookingHarness.Admin);
        await h.ApprovedRequestAsync();
        var bookedByAdmin = await h.BookAsync(by: BookingHarness.Admin);
        var bookedByGm = await h.BookAsync(by: BookingHarness.Gm);

        Assert.False(byLoanOfficer.IsSuccess);
        Assert.False(byAdmin.IsSuccess);
        Assert.Contains(Domain.Constants.Roles.DisbursementOfficer, byAdmin.Error);
        Assert.False(bookedByAdmin.IsSuccess);
        Assert.False(bookedByGm.IsSuccess);
        Assert.Equal(0, h.LoanCreates);
    }

    [Fact]
    public async Task BK_25_With_the_switch_off_the_booking_request_path_is_refused_and_booking_runs_as_before()
    {
        var h = new BookingHarness(nameof(BK_25_With_the_switch_off_the_booking_request_path_is_refused_and_booking_runs_as_before));
        await h.SeedAsync();

        var raised = await h.RaiseAsync();
        var booked = await h.BookAsync();

        Assert.False(raised.IsSuccess);
        Assert.Contains("switched off", raised.Error);
        Assert.True(booked.IsSuccess, booked.Error);
        Assert.Equal(1, h.LoanCreates);
    }

    [Fact]
    public async Task BK_06_BK_28_The_same_key_gives_the_first_request_back_and_a_second_open_request_is_refused()
    {
        var h = await OnAsync(nameof(BK_06_BK_28_The_same_key_gives_the_first_request_back_and_a_second_open_request_is_refused));

        var first = await h.RaiseAsync(key: "BOOK-REPLAY");
        // A replay after a restart: a new context, the same key.
        var replay = await h.RaiseAsync(key: "BOOK-REPLAY");
        var another = await h.RaiseAsync(by: BookingHarness.Officer2, key: "BOOK-OTHER");

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(replay.IsSuccess, replay.Error);
        Assert.Equal(first.Data!.Id, replay.Data!.Id);
        Assert.True(replay.Data.AlreadyExisted);
        Assert.False(another.IsSuccess);
        Assert.Contains(first.Data.Reference, another.Error);
    }

    [Fact]
    public async Task BK_29_A_booking_above_the_approved_authority_is_refused()
    {
        var h = await OnAsync(nameof(BK_29_A_booking_above_the_approved_authority_is_refused));

        var above = await h.RaiseAsync(amount: Servicing.FacilityTestCases.RhshfAmount + 1m);
        var belowInFull = await h.RaiseAsync(amount: Servicing.FacilityTestCases.RhshfAmount - 1m);

        Assert.False(above.IsSuccess);
        Assert.Contains("above the approved", above.Error);
        Assert.False(belowInFull.IsSuccess);
        Assert.Contains("progressive", belowInFull.Error);
    }

    [Fact]
    public async Task BK_05_A_rejected_request_never_books_and_frees_the_loan_for_a_new_request()
    {
        var h = await OnAsync(nameof(BK_05_A_rejected_request_never_books_and_frees_the_loan_for_a_new_request));
        var raised = await h.RaiseAsync();

        var rejected = await h.DecideAsync(raised.Data!.Id, approve: false, reason: "Collateral file incomplete.");
        var booked = await h.BookAsync();
        var again = await h.RaiseAsync(key: "BOOK-SECOND");

        Assert.True(rejected.IsSuccess, rejected.Error);
        Assert.Equal(FacilityBookingRequestStatus.Rejected, rejected.Data!.Status);
        Assert.Equal("Collateral file incomplete.", rejected.Data.DecisionReason);
        Assert.False(booked.IsSuccess);
        Assert.True(again.IsSuccess, again.Error);
        Assert.Equal(0, h.LoanCreates);
    }
}

public class BookingApprovedOnMyApprovalsTests
{
    [Fact]
    public async Task FR_006_A_booking_approved_on_the_approval_engines_own_page_books_and_the_request_follows_it()
    {
        var h = new BookingHarness(nameof(FR_006_A_booking_approved_on_the_approval_engines_own_page_books_and_the_request_follows_it));
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);
        var raised = (await h.RaiseAsync()).Data!;

        // GM Finance decides on My Approvals: the engine's own decision, not the booking request's.
        await using (var db = h.Ctx())
        {
            var decided = await h.DecideApproval(db).Handle(new Application.Approvals.DecideApprovalCommand(raised.ApprovalRequestId!.Value,
                ApprovalStage.FinancialControlChecker, ApprovalDecisionOutcome.Approve, 1, "Fine.", BookingHarness.Gm, "Gbenga GM Finance"));
            Assert.True(decided.IsSuccess, decided.Error);
        }
        var booked = await h.BookAsync();

        Assert.True(booked.IsSuccess, booked.Error);
        var request = (await h.RequestAsync(raised.Id))!;
        Assert.Equal(FacilityBookingRequestStatus.Booked, request.Status);
        Assert.Equal(BookingHarness.Gm, request.CheckerUserId);
        Assert.Equal(1, h.LoanCreates);
    }
}
