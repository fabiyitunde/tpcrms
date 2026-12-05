using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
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

    private static RhshfCreditProfile MakeProfileAtDisbursement()
    {
        var result = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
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

        return profile;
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

    private static FineractLoanProduct MakeFineractProduct(int id, decimal annualRate, int defaultRepayments, int repaymentEvery = 9) => new(
        Id: id, Name: "RHSHF", ShortName: "RHSHF", Description: null, CurrencyCode: "NGN", CurrencySymbol: "N",
        MinPrincipal: 100_000, DefaultPrincipal: 1_000_000, MaxPrincipal: 100_000_000,
        DefaultInterestRatePerPeriod: annualRate, MinInterestRatePerPeriod: null, MaxInterestRatePerPeriod: null,
        AnnualInterestRate: annualRate, InterestRateFrequencyType: "Per year",
        DefaultNumberOfRepayments: defaultRepayments, MinNumberOfRepayments: null, MaxNumberOfRepayments: null,
        RepaymentEvery: repaymentEvery, RepaymentFrequencyType: "Months", AmortizationType: "Equal installments",
        InterestType: "Declining Balance", TransactionProcessingStrategyId: 1,
        StartDate: null, CloseDate: null, IsActive: true);

    [Fact]
    public async Task Book_Succeeds_CompletesCase_UsesLiveFineractRateAndTenor()
    {
        var profile = MakeProfileAtDisbursement();
        var product = MakeRhshfProduct(77);
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(product), fineract, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.True(result.IsSuccess);
        Assert.Equal(RhshfInternalStage.Active, profile.InternalStage);
        Assert.Equal(RhshfCaseStatus.Approved, profile.Status);
        Assert.NotNull(fineract.LastBookingRequest);
        Assert.Equal(9.5m, fineract.LastBookingRequest!.InterestRatePerAnnum);
        // The tenor in months (one repayment every 9 months); booking splits it into repayments.
        Assert.Equal(9, fineract.LastBookingRequest.TenorMonths);
        Assert.False(fineract.LastBookingRequest.DisburseToSavings);
        Assert.Equal("0123456789", fineract.LastBookingRequest.RepaymentAccountNumber);
        Assert.Equal(TotalEopValue, fineract.LastBookingRequest.Principal);
    }

    [Fact]
    public async Task Book_SendsCaseReferenceAndCycleAsExternalId()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork());

        await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.Equal($"{profile.Reference}-C{profile.CurrentCycleNumber}", fineract.LastBookingRequest!.ExternalId);
    }

    [Fact]
    public async Task Book_CaseFinancingNoCharges_LeavesEveryProductFeeOnTheLoan()
    {
        var profile = MakeProfileAtDisbursement();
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
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork());

        await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.Empty(fineract.LastBookingRequest!.ExcludedChargeIds!);
    }

    [Fact]
    public async Task Book_LoanCreatedButNotDisbursed_RecordsFailedAttempt_StaysAtDisbursement_KeepsLoanId()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            // Core banking created and approved the loan, then the disburse step failed.
            BookingResult = new FineractBookingResult(9001, "", true, true, false, "Approved"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork());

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
    public async Task Book_ProductWithSeveralInstalments_Fails_DoesNotCallFineract()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 15m, 6, repaymentEvery: 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Contains("single payment", result.Error);
        Assert.Null(fineract.LastBookingRequest);
        Assert.Empty(profile.Disbursements);
        Assert.Equal(RhshfInternalStage.Disbursement, profile.InternalStage);
    }

    [Fact]
    public async Task Book_NoActiveRhshfProductConfigured_Fails_DoesNotCallFineract()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService { ClientId = 555 };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(null), fineract, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Null(fineract.LastBookingRequest);
        Assert.Empty(profile.Disbursements);
    }

    [Fact]
    public async Task Book_FineractBookingFails_RecordsFailedAttempt_StaysAtDisbursement_Retryable()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingFailureMessage = "Fineract unavailable",
        };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork());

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
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService { ClientResolutionFailureMessage = "Account not found" };
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork());

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Equal(RhshfInternalStage.Disbursement, profile.InternalStage);
        Assert.Single(profile.Disbursements);
        Assert.Equal(RhshfDisbursementStatus.Failed, profile.Disbursements.Single().Status);
    }

    // ── Facility record (CRMS-LR-003) ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Book_Disbursed_ChecksExposureFirst_ThenRecordsTheFacilityAfterTheCase()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingResult = new FineractBookingResult(9001, "LN-009001", true, true, true, "Active"),
        };
        var recorder = new FakeFacilityRecorder(fineract);
        var officer = Guid.NewGuid();
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork(), recorder);

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, officer));

        Assert.True(result.IsSuccess);
        Assert.Equal(["exposure", "book", "record"], recorder.Order);
        Assert.Equal(["0123456789"], recorder.ExposureIdentifiers!.Nubans);
        var (origin, attempt) = Assert.Single(recorder.Recorded);
        Assert.Equal($"{profile.Reference}-C{profile.CurrentCycleNumber}", origin.FacilityReference);
        Assert.Equal(FacilityTrack.Rhshf, origin.Track);
        Assert.Equal(profile.CurrentCycleNumber, origin.Cycle);
        Assert.Equal(TotalEopValue, origin.ApprovedAmount);
        Assert.Equal(77, origin.CbsProductId);
        Assert.Equal(FacilityBookingOutcome.Disbursed, attempt.Outcome);
        Assert.Equal(9001, attempt.CbsLoanId);
        Assert.Equal(officer, attempt.ActorUserId);
        Assert.Same(FakeFacilityRecorder.Found, attempt.Exposure);
    }

    [Fact]
    public async Task Book_CoreBankingUnconfirmed_RecordsPendingReconciliationOutcome()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingResult = new FineractBookingResult(9001, "", true, false, false, "Submitted and pending approval", OutcomeUnconfirmed: true),
        };
        var recorder = new FakeFacilityRecorder(fineract);
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork(), recorder);

        var result = await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        var (_, attempt) = Assert.Single(recorder.Recorded);
        Assert.Equal(FacilityBookingOutcome.OutcomeUnconfirmed, attempt.Outcome);
        Assert.Equal(9001, attempt.CbsLoanId);
    }

    [Fact]
    public async Task Book_CoreBankingRefuses_RecordsAFailedAttempt()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService
        {
            ClientId = 555,
            Products = [MakeFineractProduct(77, 9.5m, 1)],
            BookingFailureMessage = "Fineract unavailable",
        };
        var recorder = new FakeFacilityRecorder(fineract);
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(MakeRhshfProduct(77)), fineract, new FakeUnitOfWork(), recorder);

        await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        var (_, attempt) = Assert.Single(recorder.Recorded);
        Assert.Equal(FacilityBookingOutcome.Failed, attempt.Outcome);
        Assert.DoesNotContain("Fineract", attempt.ErrorText);
    }

    [Fact]
    public async Task Book_StoppedBeforeCoreBanking_RecordsNothing()
    {
        var profile = MakeProfileAtDisbursement();
        var fineract = new FakeFineractDirectService { ClientId = 555 };
        var recorder = new FakeFacilityRecorder(fineract);
        var handler = new BookRhshfDisbursementHandler(
            new FakeProfileRepository(profile), new FakeLoanProductRepository(null), fineract, new FakeUnitOfWork(), recorder);

        await handler.Handle(new BookRhshfDisbursementCommand(profile.Reference, Guid.NewGuid()));

        Assert.Empty(recorder.Recorded);
        Assert.Empty(recorder.Order);
    }

    private class FakeFacilityRecorder(FakeFineractDirectService fineract) : IFacilityBookingRecorder
    {
        public static readonly FacilityExposureResult Found = new("MATCH", 1, 0, 2_000_000m, null);
        public List<string> Order { get; } = [];
        public FacilityBorrowerIdentifiers? ExposureIdentifiers { get; private set; }
        public List<(CreditFacilityOrigin Origin, FacilityBookingAttemptDetails Attempt)> Recorded { get; } = [];

        public Task<FacilityExposureResult> CheckExposureAsync(
            CreditFacilityOrigin origin, FacilityBorrowerIdentifiers identifiers, Guid? userId, CancellationToken ct = default)
        {
            Order.Add("exposure");
            ExposureIdentifiers = identifiers;
            fineract.OnBook = () => Order.Add("book");
            return Task.FromResult(Found);
        }

        public Task<CreditFacility?> RecordAsync(CreditFacilityOrigin origin, FacilityBookingAttemptDetails attempt, CancellationToken ct = default)
        {
            Order.Add("record");
            Recorded.Add((origin, attempt));
            return Task.FromResult<CreditFacility?>(null);
        }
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
        public Action? OnBook { get; set; }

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
            OnBook?.Invoke();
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

    private class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }
}
