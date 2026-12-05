using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Namp;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>The booking readiness check (CRMS-LR-003 FR-001): every condition reported, pass or fail,
/// from the CRMS's records alone, and the facility lookup staff read.</summary>
public class FacilityBookingReadinessTests
{
    private static GetFacilityBookingReadinessHandler Readiness(CRMSDbContext db) => new(
        new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db), new NampApplicationRepository(db),
        new LoanApplicationRepository(db), new LoanProductRepository(db), new CreditFacilityRepository(db));

    private static Dictionary<string, bool> ByCode(FacilityBookingReadinessDto dto) =>
        dto.Conditions.ToDictionary(c => c.Code, c => c.Passed);

    [Fact]
    public async Task RhshfCaseAtDisbursement_WithAcceptedOfferAndProduct_IsReady()
    {
        var db = FacilityTestCases.NewDb(nameof(RhshfCaseAtDisbursement_WithAcceptedOfferAndProduct_IsReady));
        var profile = FacilityTestCases.RhshfAtDisbursement();
        db.RhshfCreditProfiles.Add(profile);
        db.RhshfOffers.Add(FacilityTestCases.AcceptedOffer(profile));
        db.LoanProducts.Add(FacilityTestCases.RhshfProduct());
        await db.SaveChangesAsync();

        var result = await Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Rhshf, profile.Id));

        Assert.True(result.IsSuccess, result.Error);
        var dto = result.Data!;
        Assert.True(dto.Ready, string.Join("; ", dto.Conditions.Where(c => !c.Passed).Select(c => $"{c.Code}: {c.Detail}")));
        Assert.Equal(8, dto.Conditions.Count);
        Assert.Equal($"{profile.Reference}-C{profile.CurrentCycleNumber}", dto.FacilityReference);
    }

    [Fact]
    public async Task RhshfCase_WithNoOfferOrProduct_ReportsEachFailure_NotJustTheFirst()
    {
        var db = FacilityTestCases.NewDb(nameof(RhshfCase_WithNoOfferOrProduct_ReportsEachFailure_NotJustTheFirst));
        var profile = FacilityTestCases.RhshfAtDisbursement();
        db.RhshfCreditProfiles.Add(profile);
        await db.SaveChangesAsync();

        var dto = (await Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Rhshf, profile.Id))).Data!;

        Assert.False(dto.Ready);
        var codes = ByCode(dto);
        Assert.False(codes[ReadinessConditions.OfferAccepted]);
        Assert.False(codes[ReadinessConditions.ProductValid]);
        Assert.True(codes[ReadinessConditions.DecisionApproved]);
        Assert.True(codes[ReadinessConditions.ConditionsMet]);
        Assert.True(codes[ReadinessConditions.NoHold]);
        Assert.True(codes[ReadinessConditions.NotAlreadyBooked]);
    }

    [Fact]
    public async Task RhshfCaseAlreadyDisbursed_IsNotReady_AlreadyBooked()
    {
        var db = FacilityTestCases.NewDb(nameof(RhshfCaseAlreadyDisbursed_IsNotReady_AlreadyBooked));
        var profile = FacilityTestCases.RhshfDisbursed(9001, "LN-009001");
        db.RhshfCreditProfiles.Add(profile);
        await db.SaveChangesAsync();

        var codes = ByCode((await Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Rhshf, profile.Id))).Data!);

        Assert.False(codes[ReadinessConditions.NotAlreadyBooked]);
        Assert.False(codes[ReadinessConditions.NoHold]);
    }

    [Fact]
    public async Task AFacilityWaitingOnCoreBanking_DoesNotCountAsBooked()
    {
        var db = FacilityTestCases.NewDb(nameof(AFacilityWaitingOnCoreBanking_DoesNotCountAsBooked));
        var profile = FacilityTestCases.RhshfAtDisbursement();
        db.RhshfCreditProfiles.Add(profile);
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, FacilityTestCases.RhshfAmount, null, null)).Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.OutcomeUnconfirmed, Guid.NewGuid(), null, CbsLoanId: 9001));
        db.CreditFacilities.Add(facility);
        await db.SaveChangesAsync();

        var dto = (await Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Rhshf, profile.Id))).Data!;

        var condition = dto.Conditions.Single(c => c.Code == ReadinessConditions.NotAlreadyBooked);
        Assert.True(condition.Passed);
        Assert.Contains("9001", condition.Detail);
    }

    [Fact]
    public async Task DisbursedNampAndCorporateCases_AreNotReady_AlreadyBooked()
    {
        var db = FacilityTestCases.NewDb(nameof(DisbursedNampAndCorporateCases_AreNotReady_AlreadyBooked));
        var namp = FacilityTestCases.NampDisbursed("NAMP-2026-0001", 9002, "LN-009002");
        var corporate = FacilityTestCases.CorporateDisbursed(9003, "LN-009003");
        db.NampApplications.Add(namp);
        db.LoanApplications.Add(corporate);
        await db.SaveChangesAsync();

        var nampDto = (await Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Namp, namp.Id))).Data!;
        var corpDto = (await Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Corporate, corporate.Id))).Data!;

        Assert.False(nampDto.Ready);
        Assert.False(ByCode(nampDto)[ReadinessConditions.NotAlreadyBooked]);
        Assert.False(ByCode(nampDto)[ReadinessConditions.DecisionApproved]);
        Assert.False(corpDto.Ready);
        Assert.False(ByCode(corpDto)[ReadinessConditions.NotAlreadyBooked]);
        Assert.True(ByCode(corpDto)[ReadinessConditions.AmountAndCurrency]);
    }

    [Fact]
    public async Task UnknownCase_IsAFailure()
    {
        var db = FacilityTestCases.NewDb(nameof(UnknownCase_IsAFailure));

        var result = await Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Namp, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task FacilityLookup_ReturnsTheLatestCycle_OrNullWhenNoneRecorded()
    {
        var db = FacilityTestCases.NewDb(nameof(FacilityLookup_ReturnsTheLatestCycle_OrNullWhenNoneRecorded));
        var profile = FacilityTestCases.RhshfAtDisbursement();
        db.RhshfCreditProfiles.Add(profile);
        foreach (var cycle in new[] { 1, 2 })
        {
            var f = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, cycle, FacilityTestCases.RhshfAmount, null, null)).Value;
            f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: 9000 + cycle));
            db.CreditFacilities.Add(f);
        }
        await db.SaveChangesAsync();
        var handler = new GetFacilityByTrackSourceHandler(new CreditFacilityRepository(db));

        var latest = (await handler.Handle(new GetFacilityByTrackSourceQuery(FacilityTrack.Rhshf, profile.Id))).Data;
        var first = (await handler.Handle(new GetFacilityByTrackSourceQuery(FacilityTrack.Rhshf, profile.Id, 1))).Data;
        var none = await handler.Handle(new GetFacilityByTrackSourceQuery(FacilityTrack.Namp, profile.Id));

        Assert.Equal(2, latest!.Cycle);
        Assert.Equal(9002, latest.CbsLoanId);
        Assert.Single(latest.Attempts);
        Assert.Equal(1, first!.Cycle);
        Assert.True(none.IsSuccess);
        Assert.Null(none.Data);
    }
}
