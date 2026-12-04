using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>Withdrawing a test case: Cancelled and flagged, with nothing sent to the FAC, staff or portal.</summary>
public class RhshfCreditProfileTestDataTests
{
    private static RhshfCreditProfile CreateProfileAtAppraisal()
    {
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Seventh Agrotect", rcNumber: "RC123456", tin: null,
            boaAccountNumber: "0123456789", contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: 163_112_784.00m, currency: "NGN", farmerCount: 100,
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

        profile.ClearDomainEvents();
        return profile;
    }

    [Fact]
    public void Withdrawing_a_case_at_appraisal_cancels_and_flags_it_without_any_event()
    {
        var profile = CreateProfileAtAppraisal();
        var admin = Guid.NewGuid();

        var result = profile.WithdrawAsTestData(admin, "  Portal test case  ");

        Assert.True(result.IsSuccess);
        Assert.Equal(RhshfCaseStatus.Cancelled, profile.Status);
        Assert.Null(profile.InternalStage);
        Assert.Null(profile.DecisionOutcome);
        Assert.True(profile.IsTestData);
        Assert.Equal("Portal test case", profile.DecisionNotes);
        Assert.Empty(profile.DomainEvents);

        var row = profile.StatusHistory.Last();
        Assert.Equal("Withdrawn as test data (was UnderReview, Appraisal)", row.Action);
        Assert.Equal(admin, row.ActorUserId);
    }

    [Fact]
    public void A_reason_is_required()
    {
        var profile = CreateProfileAtAppraisal();

        var result = profile.WithdrawAsTestData(Guid.NewGuid(), " ");

        Assert.True(result.IsFailure);
        Assert.False(profile.IsTestData);
        Assert.Equal(RhshfCaseStatus.UnderReview, profile.Status);
    }

    [Fact]
    public void A_closed_case_cannot_be_withdrawn()
    {
        var profile = CreateProfileAtAppraisal();
        profile.WithdrawAsTestData(Guid.NewGuid(), "Test case");

        var again = profile.WithdrawAsTestData(Guid.NewGuid(), "Test case");

        Assert.True(again.IsFailure);
    }
}
