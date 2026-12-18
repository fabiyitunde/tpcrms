using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>
/// The Credit Officer's recommended loan as the amount the case is assessed and approved on: the
/// credit appraisal tests it, a later change makes the appraisal out of date, and ratification may not
/// go above it.
/// </summary>
public class RhshfRecommendedAmountTests
{
    private const decimal Eop = 51_500_000.00m;
    private const decimal Recommended = 41_200_000.00m;

    private static RhshfCreditProfile AtAppraisal()
    {
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Alliedsoft Limited", rcNumber: "RC123456", tin: "01234567-0001",
            boaAccountNumber: "0123456789", contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: Eop, currency: "NGN", farmerCount: 1200,
            callbackUrl: "https://portal.example.gov.ng/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: DateTime.UtcNow, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null).Value;
        foreach (var stage in new[]
        {
            RhshfProfilingStage.CompanyVerification, RhshfProfilingStage.CreditBureauCheck,
            RhshfProfilingStage.EopReview, RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit,
        })
        {
            profile.AdvanceStageForTest(stage);
        }
        return profile;
    }

    private static RhshfCreditProfile AtRatification(decimal? recommended)
    {
        var profile = AtAppraisal();
        if (recommended is { } amount)
            Assert.True(profile.RecordLoanRecommendation(amount).IsSuccess);
        profile.AppraiseWithFinancials(Guid.NewGuid(), RhshfAppraisalOutcome.Proceed, null);
        profile.ClearLegalForTest();
        profile.ReviewRisk(Guid.NewGuid(), RhshfRiskReviewOutcome.Cleared, null);
        profile.AdvanceToRatification();
        Assert.Equal(RhshfInternalStage.Ratification, profile.InternalStage);
        return profile;
    }

    [Fact]
    public void WithoutARecommendation_TheCaseIsAssessedOnTheEop()
    {
        var profile = AtAppraisal();

        Assert.Null(profile.CurrentRecommendedAmount);
        Assert.Equal(Eop, profile.AmountUnderReview);
    }

    [Fact]
    public void ARecommendation_BecomesTheAmountUnderReview()
    {
        var profile = AtAppraisal();

        Assert.True(profile.RecordLoanRecommendation(Recommended).IsSuccess);

        Assert.Equal(Recommended, profile.CurrentRecommendedAmount);
        Assert.Equal(Recommended, profile.AmountUnderReview);
        Assert.Equal(Eop, profile.TotalEopValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51_500_000.01)]
    public void ARecommendationAboveTheEopOrOfNothing_IsRefused(decimal amount)
    {
        Assert.True(AtAppraisal().RecordLoanRecommendation(amount).IsFailure);
    }

    [Fact]
    public void TheCreditAppraisalTestsTheRecommendedAmount()
    {
        var profile = AtAppraisal();
        profile.RecordLoanRecommendation(Recommended);

        profile.SeedViableAppraisal(Guid.NewGuid());

        Assert.Equal(Recommended, profile.GetCurrentCycleFinancialAppraisal()!.FinancedInputCost);
        Assert.False(profile.IsFinancialAppraisalOutOfDate);
    }

    [Fact]
    public void ARecommendationAfterTheAppraisal_MakesItOutOfDate_AndBlocksProceed()
    {
        var profile = AtAppraisal();
        var officer = Guid.NewGuid();
        profile.SeedViableAppraisal(officer);
        Assert.Equal(Eop, profile.GetCurrentCycleFinancialAppraisal()!.FinancedInputCost);

        profile.RecordLoanRecommendation(Recommended);

        Assert.True(profile.IsFinancialAppraisalOutOfDate);
        var proceed = profile.Appraise(officer, RhshfAppraisalOutcome.Proceed, "ok");
        Assert.True(proceed.IsFailure);
        Assert.Contains("Revise the credit appraisal", proceed.Error);
    }

    [Fact]
    public void RevisingTheAppraisal_BringsItUpToDate()
    {
        var profile = AtAppraisal();
        var officer = Guid.NewGuid();
        profile.SeedViableAppraisal(officer);
        profile.RecordLoanRecommendation(Recommended);

        profile.SaveFinancialAppraisal(officer, RhshfAppraisalTestExtensions.ViableAssumptions(profile),
            RhshfAppraisalTestExtensions.DefaultThresholds(), RhshfCreditRecommendation.Pass, null, null);

        Assert.False(profile.IsFinancialAppraisalOutOfDate);
        Assert.Equal(Recommended, profile.GetCurrentCycleFinancialAppraisal()!.FinancedInputCost);
    }

    [Fact]
    public void AfterAppraisal_TheRecommendationCannotChange()
    {
        var profile = AtRatification(Recommended);

        Assert.True(profile.RecordLoanRecommendation(30_000_000m).IsFailure);
        Assert.Equal(Recommended, profile.AmountUnderReview);
    }

    [Fact]
    public void Ratification_ApprovesTheRecommendedAmount_NotTheEop()
    {
        var atEop = AtRatification(Recommended);
        var refused = atEop.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, Eop, null, null, []);
        Assert.True(refused.IsFailure);
        Assert.Contains("recommended loan amount", refused.Error);

        var profile = AtRatification(Recommended);
        var ratified = profile.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, Recommended, null, null, []);
        Assert.True(ratified.IsSuccess, ratified.Error);
        Assert.Equal(Recommended, profile.ApprovedAmount);
    }

    [Fact]
    public void TheFinalApprover_CannotAlterTheRecommendation_EitherWay()
    {
        var above = AtRatification(Recommended)
            .Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, Recommended + 1m, null, null, []);
        Assert.True(above.IsFailure);

        var below = AtRatification(Recommended)
            .Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, 40_000_000m, null, null, []);
        Assert.True(below.IsFailure);
        Assert.Contains("recommended loan amount", below.Error);
    }

    [Fact]
    public void WithoutARecommendation_TheFinalApprover_CannotApproveBelowTheEop()
    {
        var below = AtRatification(recommended: null)
            .Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, 40_000_000m, null, null, []);

        Assert.True(below.IsFailure);
        Assert.Contains("total EOP value", below.Error);
    }

    [Fact]
    public void WithoutARecommendation_RatificationStillApprovesTheEop()
    {
        var profile = AtRatification(recommended: null);

        Assert.True(profile.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, Eop, null, null, []).IsSuccess);
    }

    [Fact]
    public void ANewCycle_StartsFromTheEopAgain()
    {
        var profile = AtAppraisal();
        profile.RecordLoanRecommendation(Recommended);

        profile.AppraiseWithFinancials(Guid.NewGuid(), RhshfAppraisalOutcome.ReturnToFac, "Needs more", RhshfProfilingStage.SupportingDocuments);
        foreach (var stage in new[] { RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit })
            profile.AdvanceStage(stage);

        Assert.Equal(2, profile.CurrentCycleNumber);
        Assert.Null(profile.CurrentRecommendedAmount);
        Assert.Equal(Eop, profile.AmountUnderReview);
    }
}
