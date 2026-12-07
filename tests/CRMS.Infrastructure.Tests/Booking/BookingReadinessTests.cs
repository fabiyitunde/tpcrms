using CRMS.Application.PartyExposure;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Servicing;

namespace CRMS.Infrastructure.Tests.Booking;

/// <summary>
/// CRMS-LR-003 FR-001, FR-015, AC-01, BI-01, BI-02, BI-07, BK-02, BK-08, BK-09, BK-19, BK-20, BK-29: the readiness
/// check, and with FacilityBookingReadinessGate on, its use as a hard gate on every booking. A refused booking
/// sends nothing to core banking.
/// </summary>
public class BookingReadinessTests
{
    private static async Task<BookingHarness> GateOnAsync(string name)
    {
        var h = new BookingHarness(name);
        await h.SeedAsync();
        h.On(FinancialSwitchNames.FacilityBookingReadinessGate);
        return h;
    }

    private static async Task<FacilityBookingReadinessDto> ReadyAsync(BookingHarness h, decimal? amount = null)
    {
        await using var db = h.Ctx();
        return (await h.Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Rhshf, h.ProfileId, amount))).Data!;
    }

    private static async Task ChangeOfferAsync(BookingHarness h, RhshfOfferStatus status)
    {
        await using var db = h.Ctx();
        var offer = (await new RhshfOfferRepository(db).GetByProfileAndCycleAsync(h.ProfileId, 1))!;
        FacilityTestCases.Set(offer, nameof(RhshfOffer.Status), status);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task FR_001_AC_01_The_gate_adds_the_offer_security_identity_and_authority_checks_and_a_ready_case_passes_them()
    {
        var off = new BookingHarness(nameof(FR_001_AC_01_The_gate_adds_the_offer_security_identity_and_authority_checks_and_a_ready_case_passes_them) + "off");
        await off.SeedAsync();
        var h = await GateOnAsync(nameof(FR_001_AC_01_The_gate_adds_the_offer_security_identity_and_authority_checks_and_a_ready_case_passes_them));

        var reportOnly = await ReadyAsync(off);
        var gated = await ReadyAsync(h);

        Assert.Equal(8, reportOnly.Conditions.Count);
        Assert.Equal(12, gated.Conditions.Count);
        Assert.True(gated.Ready, string.Join("; ", gated.Conditions.Where(c => !c.Passed).Select(c => $"{c.Code}: {c.Detail}")));
        Assert.Contains(gated.Conditions, c => c.Code == ReadinessConditions.OfferCurrent);
        Assert.Contains(gated.Conditions, c => c.Code == ReadinessConditions.SecurityVerified);
        Assert.Contains(gated.Conditions, c => c.Code == ReadinessConditions.ProgrammeAndBorrower);
        Assert.Contains(gated.Conditions, c => c.Code == ReadinessConditions.WithinAuthority);
        Assert.True((await h.BookAsync()).IsSuccess);
    }

    [Fact]
    public async Task BK_02_An_offer_not_accepted_refuses_the_booking()
    {
        var h = await GateOnAsync(nameof(BK_02_An_offer_not_accepted_refuses_the_booking));
        await ChangeOfferAsync(h, RhshfOfferStatus.AwaitingFacResponse);

        var booked = await h.BookAsync();

        Assert.False(booked.IsSuccess);
        Assert.Contains("not ready", booked.Error);
        Assert.Equal(0, h.LoanCreates);
    }

    [Theory]
    [InlineData(RhshfOfferStatus.Superseded)]
    [InlineData(RhshfOfferStatus.Expired)]
    [InlineData(RhshfOfferStatus.Rejected)]
    public async Task BK_09_BI_07_A_withdrawn_or_superseded_offer_cannot_book(RhshfOfferStatus status)
    {
        var h = await GateOnAsync(nameof(BK_09_BI_07_A_withdrawn_or_superseded_offer_cannot_book) + status);
        await ChangeOfferAsync(h, status);

        var dto = await ReadyAsync(h);
        var booked = await h.BookAsync();

        Assert.False(dto.Conditions.Single(c => c.Code == ReadinessConditions.OfferCurrent).Passed);
        Assert.False(booked.IsSuccess);
        Assert.Equal(0, h.LoanCreates);
    }

    [Fact]
    public async Task BK_08_An_offer_changed_after_the_request_was_raised_is_checked_again_and_not_approved()
    {
        var h = await GateOnAsync(nameof(BK_08_An_offer_changed_after_the_request_was_raised_is_checked_again_and_not_approved));
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);
        var raised = await h.RaiseAsync();
        // The offer is being amended: a corrected offer is out to the FAC, not yet accepted.
        await ChangeOfferAsync(h, RhshfOfferStatus.AwaitingFacResponse);

        var approved = await h.DecideAsync(raised.Data!.Id, approve: true);

        Assert.False(approved.IsSuccess);
        Assert.Contains("no longer ready", approved.Error);
        Assert.Equal(FacilityBookingRequestStatus.AwaitingApproval, (await h.RequestAsync(raised.Data.Id))!.Status);
    }

    [Fact]
    public async Task BK_20_A_facility_recorded_for_another_borrower_or_programme_is_refused()
    {
        var h = await GateOnAsync(nameof(BK_20_A_facility_recorded_for_another_borrower_or_programme_is_refused));
        h.On(FinancialSwitchNames.FacilityBookingMakerChecker);
        await using (var db = h.Ctx())
        {
            var profile = (await new RhshfCreditProfileRepository(db).GetByIdAsync(h.ProfileId))!;
            var origin = FacilityOrigins.ForRhshf(profile, 1, profile.ApprovedAmount!.Value, null, null) with { Programme = "CPF-2026" };
            db.CreditFacilities.Add(CreditFacility.Create(origin).Value);
            await db.SaveChangesAsync();
        }

        var dto = await ReadyAsync(h);
        var raised = await h.RaiseAsync();
        var booked = await h.BookAsync();

        Assert.False(dto.Conditions.Single(c => c.Code == ReadinessConditions.ProgrammeAndBorrower).Passed);
        Assert.False(raised.IsSuccess);
        Assert.False(booked.IsSuccess);
        Assert.Equal(0, h.LoanCreates);
    }

    [Fact]
    public async Task BK_29_BI_02_An_amount_above_the_authority_is_not_ready()
    {
        var h = await GateOnAsync(nameof(BK_29_BI_02_An_amount_above_the_authority_is_not_ready));

        var above = await ReadyAsync(h, FacilityTestCases.RhshfAmount + 0.01m);
        var within = await ReadyAsync(h, FacilityTestCases.RhshfAmount);

        Assert.False(above.Conditions.Single(c => c.Code == ReadinessConditions.WithinAuthority).Passed);
        Assert.True(within.Conditions.Single(c => c.Code == ReadinessConditions.WithinAuthority).Passed);
    }

    [Fact]
    public async Task BI_01_AC_01_A_case_whose_credit_authority_or_product_is_missing_cannot_book()
    {
        var h = await GateOnAsync(nameof(BI_01_AC_01_A_case_whose_credit_authority_or_product_is_missing_cannot_book));
        await using (var db = h.Ctx())
        {
            foreach (var p in db.LoanProducts) db.LoanProducts.Remove(p);
            await db.SaveChangesAsync();
        }

        var booked = await h.BookAsync();

        Assert.False(booked.IsSuccess);
        Assert.Equal(0, h.LoanCreates);
    }

    [Fact]
    public async Task BK_19_FR_015_The_exposure_at_booking_keeps_borrower_liability_apart_from_other_roles_and_never_rejects()
    {
        var response = new PartyExposureResponse("req-1", DateTime.UtcNow, "1", MatchStatuses.Match, [], new IdentityConsistency(true, []),
            new Dictionary<string, object>(), new ExposureSummary(2, 3, 1_000_000m, 4_000_000m, null, null, "NGN", true),
            [
                Relationship("RHS-OWN", RelationshipTypes.Borrower),
                Relationship("RHS-OTHER-1", RelationshipTypes.Borrower),
                Relationship("NAMP-9", RelationshipTypes.Guarantor),
                Relationship("CORP-3", RelationshipTypes.DirectorOrOwner),
                Relationship("CORP-4", RelationshipTypes.AccountSignatory),
                Relationship("CORP-5", RelationshipTypes.Guarantor, FacilityStatuses.Closed),
            ], false);

        var summary = FacilityBookingRecorder.Summarise(response, "RHS-OWN");

        // The case itself and an ended facility are left out; a borrower is never counted as a guarantor.
        Assert.Equal(1, summary.OtherBorrowerFacilities);
        Assert.Equal(3, summary.OtherRelationships);
        Assert.Equal(1_000_000m, summary.ActiveDirectOutstanding);
        Assert.Equal(4_000_000m, summary.ActiveContingentExposure);

        // And with the check on, a booking with exposure still goes ahead: the check informs, it never rejects.
        var h = await GateOnAsync(nameof(BK_19_FR_015_The_exposure_at_booking_keeps_borrower_liability_apart_from_other_roles_and_never_rejects));
        h.On(FinancialSwitchNames.FacilityExposureCheckAtBooking);
        Assert.True((await h.BookAsync()).IsSuccess);
    }

    private static ExposureRelationship Relationship(string caseReference, string type, string status = FacilityStatuses.Active) =>
        new(type, null, ["BVN"], "P1", "RHSHF", caseReference, null, null, "LOAN", new ExposureObligor("FAC", "Alliedsoft"), status, null,
            new ExposureAmounts(null, null, null, null), null, null, null, new ExposureDates(null, null, null, null, null),
            BalanceSources.NotRequested, null, DateTime.UtcNow, null);
}
