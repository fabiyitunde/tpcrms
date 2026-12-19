using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Tests.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Tests.Rhshf;

/// <summary>The recommendation is saved as a new version each time, and only while the case is at
/// Appraisal: once it moves on, the amount it was appraised on must not change under the approvers.</summary>
public class SaveRhshfLoanRecommendationHandlerTests
{
    private static RhshfCreditProfile MakeProfileAtAppraisal()
    {
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Alliedsoft Limited", rcNumber: "RC123456", tin: "01234567-0001",
            boaAccountNumber: "0123456789", contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: 1_000_000m, currency: "NGN", farmerCount: 10,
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

    private static RhshfRecommendationAdjustments Farmers(int farmers) =>
        new([new RhshfEopAdjustment(Guid.Empty, farmers, false, "Not all farmers verified")], []);

    private static readonly TestFinancialSwitches On = new(FinancialSwitchNames.RhshfLoanRecommendations);

    [Fact]
    public async Task WithTheSwitchOff_AReductionIsRefused_ButConfirmingTheEopIsSaved()
    {
        var profile = MakeProfileAtAppraisal();
        var store = new FakeRecommendations();
        var handler = new SaveRhshfLoanRecommendationHandler(new FakeProfiles(profile), store, new FakeUnitOfWork(), new TestFinancialSwitches());

        var reduced = await handler.Handle(new SaveRhshfLoanRecommendationCommand(profile.Reference, Guid.NewGuid(), Farmers(8), "Two not verified"));
        Assert.False(reduced.IsSuccess);
        Assert.Contains("not switched on", reduced.Error);
        Assert.Empty(store.Saved);
        Assert.Null(profile.CurrentRecommendedAmount);

        var asTheEop = await handler.Handle(new SaveRhshfLoanRecommendationCommand(profile.Reference, Guid.NewGuid(), new([], []), null));
        Assert.True(asTheEop.IsSuccess, asTheEop.Error);
        Assert.Equal(1_000_000m, Assert.Single(store.Saved).RecommendedLoanAmount);
    }

    [Fact]
    public async Task AtAppraisal_EachSaveIsANewVersion_AndTheLatestIsTheAmount()
    {
        var profile = MakeProfileAtAppraisal();
        Assert.Equal(RhshfInternalStage.Appraisal, profile.InternalStage);
        var store = new FakeRecommendations();
        var handler = new SaveRhshfLoanRecommendationHandler(new FakeProfiles(profile), store, new FakeUnitOfWork(), On);

        var first = await handler.Handle(new SaveRhshfLoanRecommendationCommand(profile.Reference, Guid.NewGuid(), Farmers(8), "Two not verified"));
        var second = await handler.Handle(new SaveRhshfLoanRecommendationCommand(profile.Reference, Guid.NewGuid(), Farmers(9), "One not verified"));

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.Equal([1, 2], store.Saved.Select(r => r.Version));
        var latest = await store.GetLatestAsync(profile.Id, profile.CurrentCycleNumber);
        Assert.Equal(900_000m, latest!.RecommendedLoanAmount);
        Assert.Equal(1_000_000m, latest.OriginalLoanAmount);
        Assert.Equal(900_000m, profile.AmountUnderReview);
    }

    [Fact]
    public async Task AfterAppraisal_TheRecommendationCannotChange()
    {
        var profile = MakeProfileAtAppraisal();
        var officer = Guid.NewGuid();
        profile.SeedViableAppraisal(officer);
        Assert.True(profile.Appraise(officer, RhshfAppraisalOutcome.Proceed, "ok", null).IsSuccess);
        var store = new FakeRecommendations();
        var handler = new SaveRhshfLoanRecommendationHandler(new FakeProfiles(profile), store, new FakeUnitOfWork(), On);

        var result = await handler.Handle(new SaveRhshfLoanRecommendationCommand(profile.Reference, officer, Farmers(8), "Late change"));

        Assert.False(result.IsSuccess);
        Assert.Contains("Appraisal", result.Error);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task ARefusedRecommendation_IsNotSaved()
    {
        var profile = MakeProfileAtAppraisal();
        var store = new FakeRecommendations();
        var handler = new SaveRhshfLoanRecommendationHandler(new FakeProfiles(profile), store, new FakeUnitOfWork(), On);

        var result = await handler.Handle(new SaveRhshfLoanRecommendationCommand(profile.Reference, Guid.NewGuid(), Farmers(12), "More"));

        Assert.False(result.IsSuccess);
        Assert.Empty(store.Saved);
    }

    private class FakeRecommendations : IRhshfLoanRecommendationRepository
    {
        public List<RhshfLoanRecommendation> Saved { get; } = [];

        public Task<RhshfLoanRecommendation?> GetLatestAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default)
            => Task.FromResult(Saved.Where(r => r.RhshfCreditProfileId == rhshfCreditProfileId && r.CycleNumber == cycleNumber)
                .OrderByDescending(r => r.Version).FirstOrDefault());

        public Task<IReadOnlyList<RhshfLoanRecommendation>> GetHistoryAsync(Guid rhshfCreditProfileId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RhshfLoanRecommendation>>(Saved.Where(r => r.RhshfCreditProfileId == rhshfCreditProfileId).ToList());

        public Task AddAsync(RhshfLoanRecommendation recommendation, CancellationToken ct = default)
        {
            Saved.Add(recommendation);
            return Task.CompletedTask;
        }
    }

    private class FakeProfiles(RhshfCreditProfile profile) : IRhshfCreditProfileRepository
    {
        public Task<RhshfCreditProfile?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<RhshfCreditProfile?>(profile.Id == id ? profile : null);
        public Task<RhshfCreditProfile?> GetByReferenceAsync(string reference, CancellationToken ct = default) => Task.FromResult<RhshfCreditProfile?>(profile.Reference == reference ? profile : null);
        public Task<RhshfCreditProfile?> GetBySubmissionIdAsync(Guid submissionId, CancellationToken ct = default) => Task.FromResult<RhshfCreditProfile?>(null);
        public Task AddAsync(RhshfCreditProfile p, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<RhshfCreditProfile>> GetAllForListAsync(Guid? branchId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RhshfCreditProfile>>([]);
        public Task<IReadOnlyList<RhshfCreditProfile>> GetQueueAsync(RhshfInternalStage stage, Guid? branchId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RhshfCreditProfile>>([]);
        public Task<IReadOnlyList<RhshfReusableDocument>> GetReusableDocumentsForFacAsync(Guid facId, Guid excludeProfileId, RhshfDocumentCategory category, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RhshfSupportingDocument?> GetSupportingDocumentByIdAsync(Guid documentId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }
}
