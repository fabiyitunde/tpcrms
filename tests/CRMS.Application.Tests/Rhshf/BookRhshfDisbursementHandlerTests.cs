using CRMS.Application.Rhshf.Commands;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;

namespace CRMS.Application.Tests.Rhshf;

public class BookRhshfDisbursementHandlerTests
{
    private const decimal TotalEopValue = 51_500_000.00m;

    /// <summary>A case at disbursement with its accepted offer. The offer records no terms unless
    /// <paramref name="offerTerms"/> is given, so booking falls back to the season's plan.</summary>
    private static (RhshfCreditProfile Profile, FakeOfferRepository Offers) MakeCase(
        string sessionCode = "2026-DRY", Action<RhshfOffer>? offerTerms = null)
    {
        var (profile, offer) = MakeProfileAtDisbursement(sessionCode);
        offerTerms?.Invoke(offer);
        return (profile, new FakeOfferRepository(offer));
    }

    private static (RhshfCreditProfile Profile, RhshfOffer Offer) MakeProfileAtDisbursement(string sessionCode)
    {
        var result = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: sessionCode, sessionName: "Season 2026", facId: Guid.NewGuid(),
            companyName: "Alliedsoft Limited", rcNumber: "RC123456", tin: "01234567-0001",
            boaAccountNumber: "0123456789", contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: TotalEopValue, currency: "NGN", farmerCount: 1200,
            callbackUrl: "https://portal.example.gov.ng/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: DateTime.UtcNow, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null);
        var profile = result.Value;

        foreach (var stage in new[]
        {
            RhshfProfilingStage.CompanyVerification, RhshfProfilingStage.CreditBureauCheck,
            RhshfProfilingStage.EopReview, RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit,
        })
        {
            profile.AdvanceStageForTest(stage);
        }

        profile.AppraiseWithFinancials(Guid.NewGuid(), RhshfAppraisalOutcome.Proceed, null);
        profile.ClearLegalForTest();
        profile.ReviewRisk(Guid.NewGuid(), RhshfRiskReviewOutcome.Cleared, null);
        profile.AdvanceToRatification();
        profile.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, TotalEopValue, null, null, []);

        var offer = RhshfOffer.Create(profile.Id, profile.CurrentCycleNumber, "path/offer-cycle1.pdf").Value;
        offer.AddDocument("signed.pdf", "application/pdf", "path/signed.pdf", 1024);
        offer.Accept(null);
        profile.AdvanceToPreDeploymentFromOffer(); // offer accepted -> PreDeploymentVerification
        var template = RhshfPreDeploymentChecklistTemplate.Create("Gate Item", null, isMandatory: true, sortOrder: 10).Value;
        profile.SeedPreDeploymentChecklist([template]);
        var item = profile.PreDeploymentChecklist.Single(i => i.CycleNumber == profile.CurrentCycleNumber);
        profile.ConfirmPreDeploymentChecklistItem(item.Id, Guid.NewGuid(), true, null);
        profile.CompletePreDeploymentVerification(Guid.NewGuid(), null);

        return (profile, offer);
    }

    private static LoanProduct MakeRhshfProduct(int fineractProductId)
    {
        var product = LoanProduct.Create(
            "RHSHF-DRY", "RH-SHF Dry Season Input Financing", "desc", LoanProductType.Rhshf,
            Money.Create(100_000), Money.Create(100_000_000), 3, 9, 12.5m).Value;
        product.ChangeSegment(LoanProductType.Rhshf);
        product.Update("RH-SHF Dry Season Input Financing", "desc", Money.Create(100_000), Money.Create(100_000_000), 3, 9, 12.5m, fineractProductId);
        product.Activate();
        return product;
    }

    // TEST's product: one repayment every 9 months, letting a loan set its own interval and grace.
    private static FineractLoanProduct MakeFineractProduct(int id, decimal annualRate, int defaultRepayments,
        int repaymentEvery = 9, bool allowsOverrides = true) => new(
        Id: id, Name: "RHSHF", ShortName: "RHSHF", Description: null, CurrencyCode: "NGN", CurrencySymbol: "N",
        MinPrincipal: 100_000, DefaultPrincipal: 1_000_000, MaxPrincipal: 100_000_000,
        DefaultInterestRatePerPeriod: annualRate, MinInterestRatePerPeriod: null, MaxInterestRatePerPeriod: null,
        AnnualInterestRate: annualRate, InterestRateFrequencyType: "Per year",
        DefaultNumberOfRepayments: defaultRepayments, MinNumberOfRepayments: null, MaxNumberOfRepayments: null,
        RepaymentEvery: repaymentEvery, RepaymentFrequencyType: "Months", AmortizationType: "Equal installments",
        InterestType: "Declining Balance", TransactionProcessingStrategyId: 1,
        StartDate: null, CloseDate: null, IsActive: true,
        AllowsRepaymentEveryOverride: allowsOverrides, AllowsGraceOverride: allowsOverrides);

    [Fact]
    public async Task Book_Succeeds_CompletesCase_UsesLiveFineractRateAndTenor()
    {
        var (profile, offers) = MakeCase();
        var product = MakeRhshfProduct(77);
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(product), fineract, offers, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.True(result.IsSuccess);
        Assert.Equal(RhshfInternalStage.Active, profile.InternalStage);
        Assert.Equal(RhshfCaseStatus.Approved, profile.Status);
        Assert.NotNull(fineract.LastBookingRequest);
        Assert.Equal(9.5m, fineract.LastBookingRequest!.InterestRatePerAnnum);
        // Dry season: 6 monthly periods, nothing collected in the first 4.
        Assert.Equal(6, fineract.LastBookingRequest.TenorMonths);
        Assert.Equal(4, fineract.LastBookingRequest.GraceMonths);
        Assert.False(fineract.LastBookingRequest.DisburseToSavings);
        Assert.Equal("0123456789", fineract.LastBookingRequest.RepaymentAccountNumber);
        Assert.Equal(TotalEopValue, fineract.LastBookingRequest.Principal);
    }

    [Fact]
    public async Task Book_SendsCaseReferenceAndCycleAsExternalId()
    {
        var (profile, offers) = MakeCase();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.Equal($"{profile.Reference}-C{profile.CurrentCycleNumber}", fineract.LastBookingRequest!.ExternalId);
    }

    [Fact]
    public async Task Book_CaseFinancingNoCharges_LeavesEveryProductFeeOnTheLoan()
    {
        var (profile, offers) = MakeCase();
        var product = MakeFineractProduct(77, 9.5m, 1) with
        {
            Charges = [new FineractLoanProductCharge(101, "Appraisal Fee", 1m, "% Approved Amount", "Disbursement", "NGN", TimeTypeId: 1)],
        };
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [product],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.Empty(fineract.LastBookingRequest!.ExcludedChargeIds!);
    }

    [Fact]
    public async Task Book_LoanCreatedButNotDisbursed_RecordsFailedAttempt_StaysAtDisbursement_KeepsLoanId()
    {
        var (profile, offers) = MakeCase();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            // Core banking created and approved the loan, then the disburse step failed.
            BookingResult = new FineractBookingResult(9001, "", true, true, false, "Approved"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Equal(RhshfInternalStage.Disbursement, profile.InternalStage);
        Assert.Equal(RhshfCaseStatus.UnderReview, profile.Status);
        var attempt = Assert.Single(profile.Disbursements);
        Assert.Equal(RhshfDisbursementStatus.Failed, attempt.Status);
        Assert.Equal(9001, attempt.FineractLoanId);
        Assert.Contains("did not disburse", attempt.FailureReason);
        Assert.DoesNotContain("ineract", attempt.FailureReason!);
    }

    [Fact]
    public async Task Book_WetSeason_BooksNineMonthsWithSixMonthsGrace()
    {
        var (profile, offers) = MakeCase(sessionCode: "2027-WET-S1");
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9m, 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        Assert.True((await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()))).IsSuccess);
        Assert.Equal(9, fineract.LastBookingRequest!.TenorMonths);
        Assert.Equal(6, fineract.LastBookingRequest.GraceMonths);
    }

    [Fact]
    public async Task Book_OfferIssuedBeforeSeasons_KeepsItsSinglePaymentTerms()
    {
        // A dry-season case whose offer said nine months, one payment, before the season set the terms.
        var (profile, offers) = MakeCase(offerTerms: o => o.RecordTerms(9, 9m, 600_000m));
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9m, 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        Assert.True((await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()))).IsSuccess);
        Assert.Equal(9, fineract.LastBookingRequest!.TenorMonths);
        Assert.Equal(8, fineract.LastBookingRequest.GraceMonths);
    }

    [Fact]
    public async Task Book_UsesTheTermsTheOfferStated_NotTheSeasonsCurrentOnes()
    {
        var (profile, offers) = MakeCase(offerTerms: o => o.RecordTerms(6, 9m, 300_000m, new RhshfRepaymentPlan(RhshfSeason.Dry, 6, 3)));
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9m, 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.Equal(3, fineract.LastBookingRequest!.GraceMonths);
    }

    [Fact]
    public async Task Book_SeasonNotKnown_Fails_DoesNotCallFineract()
    {
        var (profile, offers) = MakeCase(sessionCode: "2026-S5");
        var fineract = new FakeFineractDirectService { ClientId = 555, Products = [MakeFineractProduct(77, 9m, 1)] };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Contains("season", result.Error);
        Assert.Null(fineract.LastBookingRequest);
        Assert.Empty(profile.Disbursements);
    }

    [Fact]
    public async Task Book_ProductThatWouldIgnoreTheGracePeriod_Fails_DoesNotCallFineract()
    {
        // Core banking would book this as 6 repayments 9 months apart rather than refuse it.
        var (profile, offers) = MakeCase();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9m, 1, allowsOverrides: false)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Contains("repayment interval", result.Error);
        Assert.Null(fineract.LastBookingRequest);
        Assert.Empty(profile.Disbursements);
        Assert.Equal(RhshfInternalStage.Disbursement, profile.InternalStage);
    }

    [Fact]
    public async Task Book_NoActiveRhshfProductConfigured_Fails_DoesNotCallFineract()
    {
        var (profile, offers) = MakeCase();
        var fineract = new FakeFineractDirectService { ClientId = 555 };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(null), fineract, offers, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Null(fineract.LastBookingRequest);
        Assert.Empty(profile.Disbursements);
    }

    [Fact]
    public async Task Book_FineractBookingFails_RecordsFailedAttempt_StaysAtDisbursement_Retryable()
    {
        var (profile, offers) = MakeCase();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingFailureMessage = "Fineract unavailable",
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Equal(RhshfInternalStage.Disbursement, profile.InternalStage);
        Assert.Equal(RhshfCaseStatus.UnderReview, profile.Status);
        Assert.Single(profile.Disbursements);
        Assert.Equal(RhshfDisbursementStatus.Failed, profile.Disbursements.Single().Status);
    }

    [Fact]
    public async Task Book_ClientResolutionFails_RecordsFailedAttempt_Retryable()
    {
        var (profile, offers) = MakeCase();
        var fineract = new FakeFineractDirectService { ClientResolutionFailureMessage = "Account not found" };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, offers, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Equal(RhshfInternalStage.Disbursement, profile.InternalStage);
        Assert.Single(profile.Disbursements);
        Assert.Equal(RhshfDisbursementStatus.Failed, profile.Disbursements.Single().Status);
    }

    private class FakeProfileRepository : IRhshfCreditProfileRepository
    {
        private readonly RhshfCreditProfile? _profile;
        public FakeProfileRepository(RhshfCreditProfile? profile) => _profile = profile;
        public Task<RhshfCreditProfile?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_profile?.Id == id ? _profile : null);
        public Task<RhshfCreditProfile?> GetByReferenceAsync(string reference, CancellationToken ct = default)
            => Task.FromResult(_profile?.Reference == reference ? _profile : null);
        public Task<RhshfCreditProfile?> GetBySubmissionIdAsync(Guid submissionId, CancellationToken ct = default)
            => Task.FromResult(_profile?.SubmissionId == submissionId ? _profile : null);
        public Task AddAsync(RhshfCreditProfile profile, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<RhshfCreditProfile>> GetAllForListAsync(Guid? branchId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RhshfCreditProfile>>([]);
        public Task<IReadOnlyList<RhshfCreditProfile>> GetQueueAsync(RhshfInternalStage stage, Guid? branchId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RhshfCreditProfile>>(
                _profile is not null && _profile.InternalStage == stage ? [_profile] : []);
        public Task<IReadOnlyList<RhshfReusableDocument>> GetReusableDocumentsForFacAsync(Guid facId, Guid excludeProfileId, RhshfDocumentCategory category, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RhshfSupportingDocument?> GetSupportingDocumentByIdAsync(Guid documentId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private class FakeLoanProductRepository : ILoanProductRepository
    {
        private readonly LoanProduct? _product;
        public FakeLoanProductRepository(LoanProduct? product) => _product = product;
        public Task<LoanProduct?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_product?.Id == id ? _product : null);
        public Task<LoanProduct?> GetByCodeAsync(string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LoanProduct>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LoanProduct>> GetByStatusAsync(ProductStatus status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LoanProduct>> GetByTypeAsync(LoanProductType type, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LoanProduct>> GetActiveByTypeAsync(LoanProductType type, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LoanProduct?> GetActiveNampProductAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LoanProduct?> GetActiveRhshfProductAsync(CancellationToken ct = default) => Task.FromResult(_product);
        public Task<bool> ExistsAsync(string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(LoanProduct product, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(LoanProduct product, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddChecklistTemplateItemAsync(DisbursementChecklistTemplate item, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private class FakeFineractDirectService : IFineractDirectService
    {
        public long ClientId { get; set; }
        public IReadOnlyList<FineractLoanProduct> Products { get; set; } = [];
        public FineractBookingResult? BookingResult { get; set; }
        public string? BookingFailureMessage { get; set; }
        public string? ClientResolutionFailureMessage { get; set; }
        public FineractLoanBookingRequest? LastBookingRequest { get; private set; }

        public Task<Result<IReadOnlyList<FineractClientMatch>>> FindClientsAsync(FineractClientSearch search, bool includeAccounts = true, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<Result<NampBoaAccountInfo>> GetNampBoaAccountAsync(string boaAccountNumber, CancellationToken ct = default)
            => Task.FromResult(ClientResolutionFailureMessage is not null
                ? Result.Failure<NampBoaAccountInfo>(ClientResolutionFailureMessage)
                : Result.Success(new NampBoaAccountInfo(ClientId, "Active", 1, "SAV-001")));

        public Task<Result<IReadOnlyList<FineractLoanProduct>>> GetLoanProductsAsync(bool activeOnly = true, CancellationToken ct = default)
            => Task.FromResult(Result.Success(Products));

        public Task<Result<FineractBookingResult>> BookApprovedLoanAsync(FineractLoanBookingRequest request, CancellationToken ct = default)
        {
            LastBookingRequest = request;
            if (BookingFailureMessage is not null)
                return Task.FromResult(Result.Failure<FineractBookingResult>(BookingFailureMessage));
            return Task.FromResult(Result.Success(BookingResult!));
        }

        public Task<Result<ProposedRepaymentSchedule>> CalculateRepaymentScheduleAsync(ScheduleCalculationRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<Result<ClientAccountSummary>> GetClientAccountsAsync(long clientId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<FineractLoanDetail>> GetLoanDetailAsync(long loanId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<CustomerExposure>> GetCustomerExposureAsync(long clientId, string accountNumber, string customerName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<FineractClientInfo>> GetClientByIdAsync(long clientId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private class FakeOfferRepository : IRhshfOfferRepository
    {
        private readonly RhshfOffer? _offer;
        public FakeOfferRepository(RhshfOffer? offer = null) => _offer = offer;
        public Task<RhshfOffer?> GetByProfileAndCycleAsync(Guid rhshfCreditProfileId, int cycleNumber, CancellationToken ct = default)
            => Task.FromResult(_offer);
        public Task AddAsync(RhshfOffer offer, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RhshfOfferDocument?> GetDocumentByIdAsync(Guid documentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RhshfOffer>> GetAllByProfileAsync(Guid rhshfCreditProfileId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }
}
