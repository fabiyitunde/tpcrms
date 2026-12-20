using CRMS.Application.Rhshf.Webhooks;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Tests.Servicing;
using CRMS.Application.Servicing;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Rhshf;

/// <summary>
/// The TEST-only sender for the recommendation block's joint test with the portal (CRMSQA#25): wrong totals,
/// the correct block again, or no block, each newer than the last, and never in Production.
/// </summary>
public class RhshfTestPortalUpdateSenderTests
{
    private sealed class CapturingCallbacks : IRhshfCallbackService
    {
        public List<RhshfWebhookPayload> Sent { get; } = [];
        public Task<RhshfCallbackSendResult> SendAsync(string callbackUrl, object payload, CancellationToken ct = default)
        {
            Sent.Add((RhshfWebhookPayload)payload);
            return Task.FromResult(new RhshfCallbackSendResult(true, 200, null));
        }
    }

    private sealed class Env(string name) : IServicingEnvironment
    {
        public string Name => name;
    }

    /// <summary>A whole-case EOP recommended at 1,000 of its 1,200 farmers, ratified at that amount, with an offer.</summary>
    private static (RhshfCreditProfile Profile, RhshfLoanRecommendation Recommendation) ReducedAndOffered()
    {
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Alliedsoft Limited", rcNumber: "RC123456", tin: "01234567-0001",
            boaAccountNumber: "0123456789", contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: 12_000_000m, currency: "NGN", farmerCount: 1200,
            callbackUrl: "https://portal.example.gov.ng/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: DateTime.UtcNow, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null).Value;
        foreach (var stage in new[]
        {
            RhshfProfilingStage.CompanyVerification, RhshfProfilingStage.CreditBureauCheck,
            RhshfProfilingStage.EopReview, RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit,
        })
            profile.AdvanceStageForTest(stage);

        var recommendation = RhshfLoanRecommendation.Create(
            profile.Id, profile.CurrentCycleNumber, 1, Guid.NewGuid(), RhshfRecommendationBasis.From(profile),
            new RhshfRecommendationAdjustments([new RhshfEopAdjustment(Guid.Empty, 1000, false, "200 farmers not verified")], []),
            "Reduced after the field visit.").Value;
        Assert.True(profile.RecordLoanRecommendation(recommendation.RecommendedLoanAmount).IsSuccess);
        profile.AppraiseWithFinancials(Guid.NewGuid(), RhshfAppraisalOutcome.Proceed, null);
        profile.ClearLegalForTest();
        profile.ReviewRisk(Guid.NewGuid(), RhshfRiskReviewOutcome.Cleared, null);
        profile.AdvanceToRatification();
        Assert.True(profile.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, recommendation.RecommendedLoanAmount, null, null, []).IsSuccess);
        return (profile, recommendation);
    }

    private static async Task<(RhshfTestPortalUpdateSender Sender, CapturingCallbacks Callbacks, CRMSDbContext Db)> Harness(
        RhshfCreditProfile profile, RhshfLoanRecommendation? recommendation, string environment = "TEST")
    {
        var db = FacilityTestCases.NewDb("TestPortalUpdate");
        db.RhshfCreditProfiles.Add(profile);
        db.RhshfOffers.Add(RhshfOffer.Create(profile.Id, profile.CurrentCycleNumber, "path/offer.pdf").Value);
        if (recommendation is not null)
            await new RhshfLoanRecommendationRepository(db).AddAsync(recommendation);
        await db.SaveChangesAsync();

        var callbacks = new CapturingCallbacks();
        var profiles = new RhshfCreditProfileRepository(db);
        var attempts = new RhshfCallbackAttemptRepository(db);
        var dispatcher = new RhshfCallbackDispatcher(db, profiles, attempts, new RhshfOfferRepository(db), callbacks, db,
            new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance,
            recommendations: new RhshfLoanRecommendationRepository(db));
        var sender = new RhshfTestPortalUpdateSender(profiles, attempts, dispatcher, callbacks, db, new Env(environment),
            NullLogger<RhshfTestPortalUpdateSender>.Instance);
        return (sender, callbacks, db);
    }

    [Fact]
    public async Task WrongTotals_ThenCorrect_ThenNoBlock_EachNewerThanTheLast()
    {
        var (profile, recommendation) = ReducedAndOffered();
        var (sender, callbacks, db) = await Harness(profile, recommendation);
        await using var _ = db;
        var before = profile.StatusHistory.Count;

        var wrong = await sender.SendAsync(profile.Reference, Guid.NewGuid(), RhshfTestPortalUpdateMode.WrongTotals);
        var correct = await sender.SendAsync(profile.Reference, Guid.NewGuid(), RhshfTestPortalUpdateMode.Correct);
        var none = await sender.SendAsync(profile.Reference, Guid.NewGuid(), RhshfTestPortalUpdateMode.WithoutRecommendation);

        Assert.True(wrong.IsSuccess, wrong.Error);
        Assert.True(correct.IsSuccess, correct.Error);
        Assert.True(none.IsSuccess, none.Error);
        Assert.Equal(3, callbacks.Sent.Count);

        var (w, c, n) = (callbacks.Sent[0], callbacks.Sent[1], callbacks.Sent[2]);
        Assert.Equal(recommendation.RecommendedLoanAmount + 1m, w.Recommendation!.RecommendedLoanAmount);
        Assert.NotEqual(w.Recommendation.RecommendedLoanAmount, w.Recommendation.Eops.Sum(e => e.LoanAmount) + w.Recommendation.UnallocatedAmount);
        Assert.Equal(recommendation.RecommendedLoanAmount, c.Recommendation!.RecommendedLoanAmount);
        Assert.Equal(c.Recommendation.RecommendedLoanAmount, c.Recommendation.Eops.Sum(e => e.LoanAmount) + c.Recommendation.UnallocatedAmount);
        Assert.Null(n.Recommendation);

        Assert.True(w.StateVersion > before);
        Assert.True(c.StateVersion > w.StateVersion);
        Assert.True(n.StateVersion > c.StateVersion);
        Assert.Equal(3, profile.StatusHistory.Count(h => h.Action.StartsWith("Test update sent to the portal")));
        Assert.Contains("stateVersion", wrong.Value);
        // Nothing about the case itself changed.
        Assert.Equal(recommendation.RecommendedLoanAmount, profile.ApprovedAmount);
    }

    [Theory]
    [InlineData("TEST", true)]
    [InlineData("test", true)]
    [InlineData("UAT", true)]
    [InlineData("Production", false)]
    [InlineData("PROD", false)]
    [InlineData("", false)]
    public void OnlyNamedTestEnvironments_MaySend(string environment, bool allowed) =>
        Assert.Equal(allowed, RhshfTestPortalUpdateSender.AllowedIn(environment));

    [Fact]
    public async Task InProduction_NothingIsSent()
    {
        var (profile, recommendation) = ReducedAndOffered();
        var (sender, callbacks, db) = await Harness(profile, recommendation, "Production");
        await using var _ = db;
        var before = profile.StatusHistory.Count;

        var result = await sender.SendAsync(profile.Reference, Guid.NewGuid(), RhshfTestPortalUpdateMode.WrongTotals);

        Assert.False(sender.IsAvailable);
        Assert.True(result.IsFailure);
        Assert.Contains("only be sent from a test environment", result.Error);
        Assert.Empty(callbacks.Sent);
        Assert.Equal(before, profile.StatusHistory.Count);
    }

    [Fact]
    public async Task WithoutARecommendationBlock_TheBlockModesAreRefused_AndNothingIsRecorded()
    {
        var (profile, _) = ReducedAndOffered();
        var (sender, callbacks, db) = await Harness(profile, recommendation: null);
        await using var _ = db;
        var before = profile.StatusHistory.Count;

        var result = await sender.SendAsync(profile.Reference, Guid.NewGuid(), RhshfTestPortalUpdateMode.WrongTotals);

        Assert.True(result.IsFailure);
        Assert.Contains("no recommendation block", result.Error);
        Assert.Empty(callbacks.Sent);
        Assert.Equal(before, profile.StatusHistory.Count);
    }
}
