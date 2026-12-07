using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Rhshf;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using LA = CRMS.Domain.Aggregates.LoanApplication;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 FR-002, FR-003, FR-010, BK-01, BK-21, AC-02, AC-03 (and LR-001 FC1, INV-01, LR-002 CP-12, LR-004 BR-003):
/// the lifecycle's statuses kept apart, the facility's identity, the offer against the EOP, amendments that never
/// recalculate a booked facility, and a cancellation racing a booking.
/// </summary>
public class BookingLifecycleTests
{
    private static async Task<FacilityLifecycleDto> LifecycleAsync(BookingHarness h)
    {
        await using var db = h.Ctx();
        return (await new GetFacilityLifecycleHandler(h.Readiness(db), new CreditFacilityRepository(db), new FacilityBookingRequestRepository(db))
            .Handle(new GetFacilityLifecycleQuery(FacilityTrack.Rhshf, h.ProfileId))).Data!;
    }

    [Fact]
    public async Task FR_002_Approval_offer_configuration_booking_drawdown_and_repayment_statuses_stay_apart()
    {
        var h = new BookingHarness(nameof(FR_002_Approval_offer_configuration_booking_drawdown_and_repayment_statuses_stay_apart));
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);

        var ready = await LifecycleAsync(h);
        var raised = await h.RaiseAsync();
        var requested = await LifecycleAsync(h);
        await h.DecideAsync(raised.Data!.Id, approve: true);
        await h.BookAsync();
        var active = await LifecycleAsync(h);

        Assert.Equal("Conditions Satisfied", ready.Stage);
        Assert.Equal("Not requested", ready.LoanBooking);
        Assert.Equal("Booking Requested", requested.Stage);
        Assert.Equal("awaiting approval", requested.LoanBooking);
        Assert.Equal("Approved", requested.CreditApproval);
        Assert.Equal("Accepted", requested.OfferAcceptance);
        Assert.Equal("Not serviceable", requested.Repayment);
        Assert.Equal("Active", active.Stage);
        Assert.Equal("booked", active.LoanBooking);
        Assert.StartsWith("Drawn", active.Drawdown);
        Assert.Equal("Being repaid", active.Repayment);
        // Six separate answers, none of them a single generic "Approved".
        Assert.Equal(6, new[] { active.CreditApproval, active.OfferAcceptance, active.FacilityConfiguration, active.LoanBooking, active.Drawdown, active.Repayment }.Distinct().Count());
    }

    [Fact]
    public async Task FR_010_An_amendment_after_booking_never_recalculates_the_booked_facility()
    {
        var h = new BookingHarness(nameof(FR_010_An_amendment_after_booking_never_recalculates_the_booked_facility));
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);
        await h.ApprovedRequestAsync();
        await h.BookAsync();
        var booked = (await h.FacilityAsync())!;

        // The case's approved amount is later changed (an amendment); the booked facility is not.
        await using (var db = h.Ctx())
        {
            var profile = (await new RhshfCreditProfileRepository(db).GetByIdAsync(h.ProfileId))!;
            FacilityTestCases.Set(profile, nameof(RhshfCreditProfile.ApprovedAmount), 60_000_000m);
            await db.SaveChangesAsync();
        }
        var rebook = await h.RaiseAsync(key: "BOOK-AFTER-AMENDMENT");

        var after = (await h.FacilityAsync())!;
        Assert.Equal(booked.ApprovedAmount, after.ApprovedAmount);
        Assert.Equal(booked.BookedPrincipal, after.BookedPrincipal);
        Assert.Equal(booked.Version, after.Version);
        Assert.False(rebook.IsSuccess);
        Assert.Equal(1, h.LoanCreates);
        // The reconciliation check sees the difference and holds it for a person; nothing is silently recalculated.
        var profileNow = await h.ProfileAsync();
        Assert.Contains(FacilityBookingCheck.Compare(after, profileNow, null), f => f.Type == ServicingExceptionType.FacilityAmountMismatch);
    }

    [Fact]
    public async Task FR_010_An_offer_amended_between_approval_and_booking_needs_a_new_request()
    {
        var h = new BookingHarness(nameof(FR_010_An_offer_amended_between_approval_and_booking_needs_a_new_request));
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);
        var approved = await h.ApprovedRequestAsync();
        await using (var db = h.Ctx())
        {
            var f = (await new CreditFacilityRepository(db).GetByIdAsync(approved.FacilityId))!;
            FacilityTestCases.Set(f, nameof(CreditFacility.OfferId), Guid.NewGuid());
            await db.SaveChangesAsync();
        }

        var booked = await h.BookAsync();

        Assert.False(booked.IsSuccess);
        Assert.Contains("changed since", booked.Error);
        Assert.Equal(0, h.LoanCreates);
    }

    [Fact]
    public async Task BK_21_A_cancellation_and_a_booking_leave_one_consistent_state()
    {
        var h = new BookingHarness(nameof(BK_21_A_cancellation_and_a_booking_leave_one_consistent_state));
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);

        // Cancelled first: the booking that follows has nothing approved to book on.
        var first = await h.ApprovedRequestAsync();
        var cancelled = await h.CancelAsync(first.Id);
        var bookAfterCancel = await h.BookAsync();
        Assert.True(cancelled.IsSuccess, cancelled.Error);
        Assert.False(bookAfterCancel.IsSuccess);
        Assert.Equal(ApprovalRequestStatus.Approved, (await h.ApprovalAsync(first.ApprovalRequestId!.Value))!.Status);
        Assert.Null((await h.ApprovalAsync(first.ApprovalRequestId.Value))!.ExecutionClaimKey);

        // Booked first: the cancellation that follows is refused, and the booking stands.
        var second = (await h.RaiseAsync(key: "BOOK-SECOND")).Data!;
        await h.DecideAsync(second.Id, approve: true);
        var booked = await h.BookAsync();
        var cancelAfterBook = await h.CancelAsync(second.Id);
        Assert.True(booked.IsSuccess, booked.Error);
        Assert.False(cancelAfterBook.IsSuccess);
        Assert.Equal(FacilityBookingRequestStatus.Booked, (await h.RequestAsync(second.Id))!.Status);
        Assert.Equal(FacilityBookingRequestStatus.Cancelled, (await h.RequestAsync(first.Id))!.Status);
        Assert.Equal(1, h.LoanCreates);
    }

    [Fact]
    public void BK_21_A_request_sent_to_core_banking_cannot_be_cancelled_by_its_maker()
    {
        var facility = CreditFacility.Create(new CreditFacilityOrigin(FacilityTrack.Rhshf, Guid.NewGuid(), 1, "RHS-1-C1", "RHS-1", "Alliedsoft",
            "FAC-1", FacilityBorrowerType.Fac, "RH-SHF", "2026-DRY", null, null, null, 77, "RHSHF", "NGN", 1_000m, 1_000m, null)).Value;
        var r = FacilityBookingRequest.Raise(new FacilityBookingRequestDraft(facility, 1_000m, new DateOnly(2026, 12, 7), FacilityDrawdownBasis.FullAtBooking,
            null, "[]", "c", "k", BookingHarness.Officer, "Dayo", null), DateTime.UtcNow).Value;
        r.MarkApproved(BookingHarness.Gm, "Gbenga", null, DateTime.UtcNow);
        r.MarkSubmitted(BookingHarness.Officer, "Dayo", DateTime.UtcNow);

        var cancelled = r.Cancel(BookingHarness.Officer, "Dayo", "Changed my mind", DateTime.UtcNow);

        Assert.True(cancelled.IsFailure);
        Assert.Contains("already gone to core banking", cancelled.Error);
        Assert.Equal(facility.Id, r.OpenSlot);
    }

    [Fact]
    public void BK_01_FC1_Ratification_below_the_EOP_is_refused_while_off_and_never_above_it_while_on()
    {
        static RhshfCreditProfile AtRatification()
        {
            var p = DrawdownTests.CaseWithOfferBelowEop();
            return p;
        }
        var atEop = DrawdownTests.CaseWithOfferBelowEop(offer: DrawdownTests.Eop);

        Assert.Equal(DrawdownTests.Eop, atEop.ApprovedAmount);
        Assert.Equal(DrawdownTests.Offer, AtRatification().ApprovedAmount);
        Assert.Equal(DrawdownTests.Eop, AtRatification().TotalEopValue);

        // The rule itself, at the ratification stage.
        var off = RatificationStage();
        var below = off.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, 1_000m, null, null, []);
        Assert.True(below.IsFailure);
        Assert.Contains("equal the total EOP value", below.Error);
        var on = RatificationStage();
        var above = on.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, on.TotalEopValue + 1m, null, null, [], offerMayBeBelowEop: true);
        var nothing = on.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, 0m, null, null, [], offerMayBeBelowEop: true);
        Assert.True(above.IsFailure);
        Assert.True(nothing.IsFailure);
        Assert.True(on.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, 1_000m, null, null, [], offerMayBeBelowEop: true).IsSuccess);
        Assert.Equal(1_000m, on.ApprovedAmount);
    }

    private static RhshfCreditProfile RatificationStage()
    {
        var p = RhshfCreditProfile.Create(Guid.NewGuid(), "RH-SHF-DRY-2026", "Renewed Hope", "2026-DRY", "Dry Season 2026", Guid.NewGuid(),
            "Alliedsoft Limited", "RC123456", "01234567-0001", BookingHarness.Account, "fac@company.com", "+2348012345678", "Kano", "Nassarawa",
            5_000_000m, "NGN", 10, "https://portal.example.gov.ng/hook", "admin@boa.gov.ng", DateTime.UtcNow, "{}", null, null, null).Value;
        foreach (var stage in new[]
                 {
                     RhshfProfilingStage.CompanyVerification, RhshfProfilingStage.CreditBureauCheck, RhshfProfilingStage.EopReview,
                     RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit,
                 })
            p.AdvanceStageForTest(stage);
        p.AppraiseWithFinancials(Guid.NewGuid(), RhshfAppraisalOutcome.Proceed, null);
        p.ClearLegalForTest();
        p.ReviewRisk(Guid.NewGuid(), RhshfRiskReviewOutcome.Cleared, null);
        p.AdvanceToRatification();
        return p;
    }

    [Fact]
    public void INV_01_CP_12_BR_003_The_EOP_check_compares_the_EOPs_with_the_EOP_total_and_the_offer_only_with_its_authority()
    {
        var profile = DrawdownTests.CaseWithOfferBelowEop();
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, 1, profile.ApprovedAmount!.Value, null, null)).Value;

        Assert.Equal(DrawdownTests.Eop, facility.ApprovedEopAmount);
        Assert.Equal(DrawdownTests.Offer, facility.ApprovedAmount);
        Assert.DoesNotContain(FacilityBookingCheck.Compare(facility, profile, null), f => f.Type == ServicingExceptionType.FacilityEopMismatch);
    }

    [Fact]
    public void FR_003_AC_02_A_facility_refuses_a_blank_borrower_and_a_limit_above_its_authority()
    {
        CreditFacilityOrigin Origin(string borrower, decimal limit) => new(FacilityTrack.Rhshf, Guid.NewGuid(), 1, "RHS-1-C1", "RHS-1", borrower,
            "FAC-1", FacilityBorrowerType.Fac, "RH-SHF", "2026-DRY", null, null, null, 77, "RHSHF", "NGN", 1_000m, limit, null);

        Assert.True(CreditFacility.Create(Origin("   ", 1_000m)).IsFailure);
        Assert.True(CreditFacility.Create(Origin("", 1_000m)).IsFailure);
        Assert.True(CreditFacility.Create(Origin("Alliedsoft", 1_001m)).IsFailure);
        Assert.Equal("Alliedsoft", CreditFacility.Create(Origin(" Alliedsoft ", 1_000m)).Value.BorrowerPartyName);
    }

    [Fact]
    public async Task FR_003_Corporate_and_NAMP_facilities_carry_their_offers_id_and_version()
    {
        await using var db = FacilityTestCases.NewDb(nameof(FR_003_Corporate_and_NAMP_facilities_carry_their_offers_id_and_version));
        var corporate = FacilityTestCases.CorporateDisbursed(9100, "LN-9100");
        var letter = Domain.Aggregates.OfferLetter.OfferLetter.Create(corporate.Id, corporate.ApplicationNumber, Guid.NewGuid(), "Officer",
            corporate.CustomerName, "Working capital", 25_000_000m, 12, 18m, version: 2).Value;
        var namp = FacilityTestCases.NampDisbursed("NAMP-2026-0077", 9101, "LN-9101");
        FacilityTestCases.Set(namp, nameof(Domain.Aggregates.Namp.NampApplication.OfferGeneratedAt), DateTime.UtcNow.AddDays(-3));

        var corpOrigin = FacilityOrigins.ForCorporate(corporate, null, letter);
        var nampOrigin = FacilityOrigins.ForNamp(namp, null);

        Assert.Equal(letter.Id, corpOrigin.OfferId);
        Assert.Equal(letter.Version, corpOrigin.OfferVersion);
        Assert.Equal(namp.Id, nampOrigin.OfferId);
        Assert.Equal(1, nampOrigin.OfferVersion);
        Assert.Equal(corporate.RequestedAmount.Amount, corpOrigin.RequestedAmount);
    }
}
