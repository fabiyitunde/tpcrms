using CRMS.Application.Rhshf.Queries;
using CRMS.Application.Rhshf.Services;
using CRMS.Application.Rhshf.Webhooks;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Tests.Rhshf;

/// <summary>
/// A recommendation below the EOP reaches the documents and the portal: the offer letter's plan and
/// the disbursement form print the recommended lines, and the portal is told each EOP's and line's
/// recommended figures once there is an offer.
/// <para>
/// One EOP of ten farmers: NPK and seed per farmer, an extension service priced for the whole EOP,
/// insurance 4% and working capital 5% of the per-farmer inputs, and a 4,000-a-farmer technology fee.
/// The recommendation cuts it to eight farmers and leaves the extension service out.
/// </para>
/// </summary>
public class RhshfRecommendedDocumentsTests
{
    private const decimal Eop = 1_230_000m;
    private const decimal Recommended = 89_600m + 710_400m + 32_000m + 40_000m + 32_000m; // 904,000

    private static readonly Guid EopId = Guid.NewGuid();

    private static RhshfCreditProfile MakeProfile()
    {
        var lines = new List<RhshfFinancingLineInput>
        {
            new(EopId, "Maize", "NPK Fertilizer", "Inputs", "NPK 20:10:10", "Example Supplier Ltd", 10m, "Kg", 1_120m, "perFarmer", 10, 112_000m, 0m, true,
                new RhshfFinancingLineDetail(LineId: Guid.NewGuid())),
            new(EopId, "Maize", "Maize seed", "Inputs", null, "Seed Co", 25m, "Kg", 3_552m, "perFarmer", 10, 888_000m, 0m, true,
                new RhshfFinancingLineDetail(LineId: Guid.NewGuid())),
            new(EopId, "Maize", "Extension Services", "Services", null, null, null, null, null, "wholeEop", 10, 100_000m, 0m, true,
                new RhshfFinancingLineDetail(LineId: Guid.NewGuid())),
        };
        var charges = new List<RhshfFinancingChargeInput>
        {
            new("insurance", "Insurance", 4m, "…", 40_000m, true),
            new("workingCapital", "Working capital", 5m, "…", 50_000m, true),
            new("techServicesFee", "Technology services fee", 4_000m, "…", 40_000m, true),
        };
        var eops = new List<RhshfFinancingEopInput>
        {
            new(EopId, "Maize", "Kano", 10, 1_100_000m, 0m, 40_000m, 50_000m, 40_000m, Eop, Eop, EopReference: "EOP-7E3B"),
        };
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Gote Agricultural Holdings", rcNumber: "RC123456", tin: "01234567-0001",
            boaAccountNumber: "0123456789", contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: Eop, currency: "NGN", farmerCount: 50,
            callbackUrl: "https://portal.example.gov.ng/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: DateTime.UtcNow, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null,
            financing: new RhshfFinancingInput(lines, charges, 1_100_000m, 0m, 130_000m, Eop, Eop, 0m, eops));
        Assert.True(profile.IsSuccess, profile.Error);
        var p = profile.Value;
        foreach (var stage in new[]
        {
            RhshfProfilingStage.CompanyVerification, RhshfProfilingStage.CreditBureauCheck,
            RhshfProfilingStage.EopReview, RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit,
        })
        {
            p.AdvanceStageForTest(stage);
        }
        return p;
    }

    /// <summary>Eight farmers, extension service left out — saved and taken as the case's amount.</summary>
    private static RhshfLoanRecommendation Recommend(RhshfCreditProfile profile)
    {
        var basis = RhshfRecommendationBasis.From(profile);
        var eop = basis.Eops.Single();
        var extension = eop.Lines.Single(l => !l.PerFarmer);
        var recommendation = RhshfLoanRecommendation.Create(
            profile.Id, profile.CurrentCycleNumber, 1, Guid.NewGuid(), basis,
            new RhshfRecommendationAdjustments(
                [new RhshfEopAdjustment(eop.Key, 8, false, "Two farmers failed verification")],
                [new RhshfLineAdjustment(extension.LineId, null, true, "FAC has its own extension officers")]),
            "Reduced after the field visit.").Value;
        Assert.True(profile.RecordLoanRecommendation(recommendation.RecommendedLoanAmount).IsSuccess);
        return recommendation;
    }

    [Fact]
    public void TheRecommendationComesToTheExpectedAmount()
    {
        var profile = MakeProfile();

        Assert.Equal(Recommended, Recommend(profile).RecommendedLoanAmount);
    }

    [Fact]
    public void ThePlan_PrintsTheRecommendedLinesAndCharges_AndFootsToTheRecommendation()
    {
        var profile = MakeProfile();
        var figures = RhshfRecommendedFigures.For(profile, Recommend(profile));

        var rows = RhshfOfferDocumentDataBuilder.BuildPlanRows(profile, Recommended, figures);

        Assert.Equal(Recommended, rows.Sum(r => r.Amount));
        Assert.DoesNotContain(rows, r => r.Description == "Extension Services");
        Assert.Equal(89_600m, rows.Single(r => r.Description == "NPK 20:10:10").Amount);
        Assert.Equal(32_000m, rows.Single(r => r.Description == "Insurance").Amount);
        Assert.Equal(40_000m, rows.Single(r => r.Description == "Working capital").Amount);
        Assert.Equal(32_000m, rows.Single(r => r.Description == "Technology services fee").Amount);
    }

    [Fact]
    public void ScheduleA_ShowsTheRecommendedFarmersLinesAndSubtotals()
    {
        var profile = MakeProfile();
        var figures = RhshfRecommendedFigures.For(profile, Recommend(profile));

        var schedule = Assert.Single(RhshfOfferDocumentDataBuilder.BuildSchedules(profile, figures));

        Assert.Equal(8, schedule.Farmers);
        Assert.Contains("8 farmers", schedule.Title);
        Assert.Equal(2, schedule.Rows.Count);
        var npk = schedule.Rows.Single(r => r.Input == "NPK Fertilizer");
        Assert.Equal(89_600m, npk.Amount);
        Assert.Equal(8, npk.Farmers);
        Assert.Equal("80 Kg", npk.TotalQuantity);
        Assert.Equal(Recommended, schedule.Total);
        Assert.Equal(Recommended, schedule.Subtotals.Sum(s => s.Amount));
        Assert.Equal("8 farmers × NGN 113,000.00 per farmer = NGN 904,000.00", schedule.Basis);
    }

    [Fact]
    public void ScheduleB_FootsToTheRecommendation()
    {
        var profile = MakeProfile();
        var figures = RhshfRecommendedFigures.For(profile, Recommend(profile));

        var summary = RhshfOfferDocumentDataBuilder.BuildSummary(profile, Recommended, figures);

        Assert.Equal(Recommended, summary.Sum(s => s.Amount));
        Assert.DoesNotContain(summary, s => s.Label == "Services");
        Assert.Contains("for 8 farmers", summary.Single(s => s.Label == "Insurance").Basis);
    }

    [Fact]
    public void WithoutARecommendation_ThePlanIsThePortalsAsSent()
    {
        var profile = MakeProfile();

        var rows = RhshfOfferDocumentDataBuilder.BuildPlanRows(profile, Eop, RhshfRecommendedFigures.For(profile, null));

        Assert.Equal(Eop, rows.Sum(r => r.Amount));
        Assert.Contains(rows, r => r.Description == "Extension Services");
    }

    [Fact]
    public void ARecommendationThatConfirmsTheEop_LeavesThePlanAsSent()
    {
        var profile = MakeProfile();
        var asSent = RhshfLoanRecommendation.Create(profile.Id, profile.CurrentCycleNumber, 1, Guid.NewGuid(),
            RhshfRecommendationBasis.From(profile), RhshfRecommendationAdjustments.None, null).Value;

        Assert.Null(RhshfRecommendedFigures.For(profile, asSent));
    }

    [Fact]
    public void TheFiguresGiveTheRecommendedFarmers()
    {
        var profile = MakeProfile();

        var figures = RhshfRecommendedFigures.For(profile, Recommend(profile))!;

        Assert.Equal(8, figures.FinancedFarmers);
        Assert.Contains("NGN 904,000.00", figures.Note("NGN"));
    }

    [Fact]
    public async Task TheDisbursementForm_ShowsTheRecommendedPlan()
    {
        var profile = MakeProfile();
        var recommendation = Recommend(profile);
        var handler = new GetRhshfDisbursementPlanHandler(new FakeProfiles(profile), new FakeRecommendations(recommendation));

        var result = await handler.Handle(new GetRhshfDisbursementPlanQuery(profile.Reference));

        Assert.True(result.IsSuccess);
        Assert.DoesNotContain(result.Data!, r => r.Description == "Extension Services");
        Assert.Equal(89_600m, result.Data!.Single(r => r.Description == "NPK 20:10:10").Amount);
    }

    [Fact]
    public void ThePortal_IsToldTheRecommendation_OnlyOnceThereIsAnOffer()
    {
        var profile = MakeProfile();
        var recommendation = Recommend(profile);

        Assert.Null(RhshfWebhookPayloadBuilder.BuildRecommendation(profile, currentOffer: null, recommendation));

        var offer = RhshfOffer.Create(profile.Id, profile.CurrentCycleNumber, "offers/x.pdf").Value;
        var payload = RhshfWebhookPayloadBuilder.BuildRecommendation(profile, offer, recommendation);

        Assert.NotNull(payload);
        Assert.Equal(Eop, payload!.EopLoanAmount);
        Assert.Equal(Recommended, payload.RecommendedLoanAmount);
        Assert.Equal(8, payload.FarmersFinanced);
        var eop = Assert.Single(payload.Eops);
        Assert.Equal(EopId, eop.EopId);
        Assert.Equal(10, eop.OriginalFarmers);
        Assert.Equal(8, eop.Farmers);
        Assert.Equal(3, eop.Lines.Count);
        var extension = eop.Lines.Single(l => l.Item == "Extension Services");
        Assert.True(extension.Excluded);
        Assert.NotNull(extension.LineId);
        Assert.Equal(0m, extension.Amount);
    }

    [Fact]
    public void ThePortalsFigures_FootFromLinesAndCharges_ToTheRecommendation()
    {
        var profile = MakeProfile();
        var recommendation = Recommend(profile);
        var offer = RhshfOffer.Create(profile.Id, profile.CurrentCycleNumber, "offers/x.pdf").Value;

        var payload = RhshfWebhookPayloadBuilder.BuildRecommendation(profile, offer, recommendation)!;

        var eop = Assert.Single(payload.Eops);
        Assert.NotNull(eop.Charges);
        Assert.Equal(["insurance", "workingCapital", "techServicesFee"], eop.Charges!.Select(c => c.Code));
        Assert.Equal([32_000m, 40_000m, 32_000m], eop.Charges!.Select(c => c.Amount));
        Assert.All(eop.Lines, l => Assert.True(l.InLoan));
        Assert.False(eop.Lines.Single(l => l.Item == "Extension Services").PerFarmer);
        Assert.Equal("Kg", eop.Lines.Single(l => l.Item == "NPK Fertilizer").Unit);
        Assert.Equal(eop.LoanAmount,
            eop.Lines.Where(l => l.InLoan).Sum(l => l.Amount) + eop.Charges!.Where(c => c.InLoan).Sum(c => c.Amount));
        Assert.Equal(eop.OriginalLoanAmount,
            eop.Lines.Where(l => l.InLoan).Sum(l => l.OriginalAmount) + eop.Charges!.Where(c => c.InLoan).Sum(c => c.OriginalAmount));
        Assert.Equal(0m, payload.UnallocatedAmount);
        Assert.Equal(payload.RecommendedLoanAmount, payload.Eops.Sum(e => e.LoanAmount) + payload.UnallocatedAmount);
    }

    [Fact]
    public async Task TheStatusCheck_CarriesTheSameRecommendation_OnceThereIsAnOffer()
    {
        var profile = MakeProfile();
        var recommendation = Recommend(profile);
        var offer = RhshfOffer.Create(profile.Id, profile.CurrentCycleNumber, "offers/x.pdf").Value;

        var before = await new GetRhshfCaseStatusHandler(new FakeProfiles(profile), new FakeOffers(null),
            new FakeRhshfPublicUrlProvider(), new FakeUpdates(), new FakeRecommendations(recommendation))
            .Handle(new GetRhshfCaseStatusQuery(profile.Reference));
        Assert.Null(before.Data!.Recommendation);

        var after = await new GetRhshfCaseStatusHandler(new FakeProfiles(profile), new FakeOffers(offer),
            new FakeRhshfPublicUrlProvider(), new FakeUpdates(), new FakeRecommendations(recommendation))
            .Handle(new GetRhshfCaseStatusQuery(profile.Reference));
        Assert.NotNull(after.Data!.Recommendation);
        Assert.Equal(Recommended, after.Data.Recommendation!.RecommendedLoanAmount);
    }

    private class FakeOffers(RhshfOffer? offer) : IRhshfOfferRepository
    {
        public Task<RhshfOffer?> GetByProfileAndCycleAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default)
            => Task.FromResult(offer);
        public Task AddAsync(RhshfOffer o, CancellationToken ct = default) => Task.CompletedTask;
        public Task<RhshfOfferDocument?> GetDocumentByIdAsync(Guid documentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RhshfOffer>> GetAllByProfileAsync(Guid rhshfCreditProfileId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RhshfOffer>>([]);
    }

    private class FakeUpdates : IRhshfCallbackAttemptRepository
    {
        public Task<IReadOnlyList<RhshfCallbackAttempt>> GetDueAsync(DateTime asOf, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RhshfCallbackAttempt>>([]);
        public Task<IReadOnlyList<RhshfCallbackAttempt>> GetByProfileAsync(Guid rhshfCreditProfileId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RhshfCallbackAttempt>>([]);
        public Task AddAsync(RhshfCallbackAttempt attempt, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> FacilityBookedRaisedAsync(Guid rhshfCreditProfileId, Guid creditFacilityId, DateTime since, CancellationToken ct = default)
            => Task.FromResult(false);
    }

    private class FakeRecommendations(RhshfLoanRecommendation recommendation) : IRhshfLoanRecommendationRepository
    {
        public Task<RhshfLoanRecommendation?> GetLatestAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default)
            => Task.FromResult<RhshfLoanRecommendation?>(recommendation);
        public Task<IReadOnlyList<RhshfLoanRecommendation>> GetHistoryAsync(Guid rhshfCreditProfileId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RhshfLoanRecommendation>>([recommendation]);
        public Task AddAsync(RhshfLoanRecommendation r, CancellationToken ct = default) => Task.CompletedTask;
    }

    private class FakeProfiles(RhshfCreditProfile profile) : IRhshfCreditProfileRepository
    {
        public Task<RhshfCreditProfile?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<RhshfCreditProfile?>(profile);
        public Task<RhshfCreditProfile?> GetByReferenceAsync(string reference, CancellationToken ct = default)
            => Task.FromResult(profile.Reference == reference ? profile : null);
        public Task<RhshfCreditProfile?> GetBySubmissionIdAsync(Guid submissionId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(RhshfCreditProfile p, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RhshfCreditProfile>> GetAllForListAsync(Guid? branchId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RhshfCreditProfile>> GetQueueAsync(RhshfInternalStage stage, Guid? branchId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RhshfReusableDocument>> GetReusableDocumentsForFacAsync(Guid facId, Guid excludeProfileId, RhshfDocumentCategory category, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RhshfSupportingDocument?> GetSupportingDocumentByIdAsync(Guid documentId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
