using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.ValueObjects;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Tests.Rhshf;
using Microsoft.EntityFrameworkCore;
using LA = CRMS.Domain.Aggregates.LoanApplication;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>Cases on each track, at disbursement or already disbursed, for the facility tests. Nothing
/// here talks to core banking.</summary>
internal static class FacilityTestCases
{
    public const decimal RhshfAmount = 51_500_000.00m;

    public static CRMSDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase($"Facility_{name}_{Guid.NewGuid()}").Options);

    public static RhshfCreditProfile RhshfAtDisbursement(string account = "0123456789")
    {
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Alliedsoft Limited", rcNumber: "RC123456", tin: "01234567-0001",
            boaAccountNumber: account, contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: RhshfAmount, currency: "NGN", farmerCount: 1200,
            callbackUrl: "https://portal.example.gov.ng/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: DateTime.UtcNow, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null).Value;

        foreach (var stage in new[]
        {
            RhshfProfilingStage.CompanyVerification, RhshfProfilingStage.CreditBureauCheck,
            RhshfProfilingStage.EopReview, RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit,
        })
            profile.AdvanceStageForTest(stage);

        profile.AppraiseWithFinancials(Guid.NewGuid(), RhshfAppraisalOutcome.Proceed, null);
        profile.ClearLegalForTest();
        profile.ReviewRisk(Guid.NewGuid(), RhshfRiskReviewOutcome.Cleared, null);
        profile.AdvanceToRatification();
        profile.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, RhshfAmount, null, null, []);
        profile.AdvanceToPreDeploymentFromOffer();
        var template = RhshfPreDeploymentChecklistTemplate.Create("Gate Item", null, isMandatory: true, sortOrder: 10).Value;
        profile.SeedPreDeploymentChecklist([template]);
        var item = profile.PreDeploymentChecklist.Single(i => i.CycleNumber == profile.CurrentCycleNumber);
        profile.ConfirmPreDeploymentChecklistItem(item.Id, Guid.NewGuid(), true, null);
        profile.CompletePreDeploymentVerification(Guid.NewGuid(), null);
        return profile;
    }

    public static RhshfOffer AcceptedOffer(RhshfCreditProfile profile)
    {
        var offer = RhshfOffer.Create(profile.Id, profile.CurrentCycleNumber, "path/offer.pdf").Value;
        offer.AddDocument("signed.pdf", "application/pdf", "path/signed.pdf", 1024);
        offer.Accept(null);
        return offer;
    }

    public static LoanProduct RhshfProduct(int fineractProductId = 77)
    {
        var product = LoanProduct.Create(
            "RHSHF-DRY", "RH-SHF Dry Season Input Financing", "desc", LoanProductType.Rhshf,
            Money.Create(100_000), Money.Create(100_000_000), 3, 9, 12.5m).Value;
        product.ChangeSegment(LoanProductType.Rhshf);
        product.Update("RH-SHF Dry Season Input Financing", "desc", Money.Create(100_000), Money.Create(100_000_000), 3, 9, 12.5m, fineractProductId);
        product.Activate();
        return product;
    }

    public static RhshfCreditProfile RhshfDisbursed(long loanId, string loanAccount)
    {
        var profile = RhshfAtDisbursement();
        profile.RecordDisbursementAttempt(Guid.NewGuid(), RhshfAmount, RhshfDisbursementStatus.Booked, loanId, loanAccount, null);
        return profile;
    }

    public static NampApplication NampDisbursed(string number, long loanId, string loanAccount, decimal amount = 4_000_000m)
    {
        var app = NampApplication.Create(
            number, Guid.NewGuid(), "PAYS-" + number, "Amina Bello", "0987654321", NampApplicantCategory.WomenAgripreneur,
            "Tractor", amount + 1_000_000m, Guid.NewGuid(), NampCommitteeTier.Branch, Guid.NewGuid()).Value;
        app.SetLoanAmounts(20m, amount + 1_000_000m, 1_000_000m, amount);
        app.SetFineractClientId(42);
        app.SetFineractLoanResult(loanId, loanAccount);
        return app;
    }

    public static LA.LoanApplication CorporateDisbursed(long? loanId, string loanAccount, decimal amount = 25_000_000m)
    {
        var app = LA.LoanApplication.CreateCorporate(
            Guid.NewGuid(), "CORP-WC", "1122334455", "CUST-001", "Acme Farms Ltd", Money.Create(amount), 12, 18m,
            InterestRateType.Reducing, Guid.NewGuid(), null).Value;
        Set(app, nameof(LA.LoanApplication.ApprovedAmount), Money.Create(amount));
        Set(app, nameof(LA.LoanApplication.Status), LoanApplicationStatus.Disbursed);
        Set(app, nameof(LA.LoanApplication.DisbursedAt), new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc));
        Set(app, nameof(LA.LoanApplication.FineractLoanId), loanId);
        Set(app, nameof(LA.LoanApplication.CoreBankingLoanId), loanAccount);
        return app;
    }

    public static void Set(object target, string property, object? value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);
}
