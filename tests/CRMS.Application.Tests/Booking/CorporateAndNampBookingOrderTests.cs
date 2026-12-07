using CRMS.Application.Common;
using CRMS.Application.LoanApplication.Commands;
using CRMS.Application.Namp.Authorization;
using CRMS.Application.Namp.Commands;
using CRMS.Domain.Aggregates.Committee;
using CRMS.Domain.Aggregates.LoanApplication;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using CRMS.Application.Servicing;
using CRMS.Application.Tests.Common;
using CRMS.Domain.Aggregates.Servicing;
using App = CRMS.Domain.Aggregates.LoanApplication.LoanApplication;

namespace CRMS.Application.Tests.Booking;

/// <summary>
/// The booking corrections promised on CRMSQA#7 for the corporate and NAMP tracks: conditions
/// precedent on the Loan Officer's acceptance path and again at booking, and the stage confirmed (and,
/// for corporate, held) before core banking is asked to book rather than after. Each is behind a
/// financial switch, so every test states which way the switch is set.
/// </summary>
public partial class CorporateAndNampBookingOrderTests
{
    private static readonly Guid Officer = Guid.NewGuid();

    private static IFinancialSwitches Switches(bool conditionsGate = false, bool claimStage = false)
    {
        var on = new List<string>();
        if (conditionsGate) on.Add(FinancialSwitchNames.CorporateConditionsPrecedentGate);
        if (claimStage) on.Add(FinancialSwitchNames.ClaimStageBeforeBooking);
        return new TestFinancialSwitches([.. on]);
    }

    // ── Corporate: conditions precedent on the Loan Officer's acceptance path ─────────────────────

    [Fact]
    public async Task CorporateAcceptance_GateOn_OpenConditionPrecedent_IsRefused()
    {
        var app = CorporateAtOfferGenerated(withOpenCondition: true);
        var handler = new RecordCorporateOfferAcceptanceHandler(new FakeLoanApps(app), new CountingUnitOfWork(), Switches(conditionsGate: true));

        var result = await handler.Handle(Accept(app));

        Assert.False(result.IsSuccess);
        Assert.Contains("Board resolution", result.Error);
        Assert.Equal(LoanApplicationStatus.OfferGenerated, app.Status);
    }

    [Fact]
    public async Task CorporateAcceptance_GateOn_ConditionSatisfied_IsAccepted()
    {
        var app = CorporateAtOfferGenerated(withOpenCondition: true);
        Assert.True(app.ChecklistItems.Single().Satisfy(Officer, null).IsSuccess);
        var handler = new RecordCorporateOfferAcceptanceHandler(new FakeLoanApps(app), new CountingUnitOfWork(), Switches(conditionsGate: true));

        var result = await handler.Handle(Accept(app));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(LoanApplicationStatus.OfferAccepted, app.Status);
    }

    [Fact]
    public async Task CorporateAcceptance_GateOff_OpenConditionPrecedent_IsAcceptedAsBefore()
    {
        var app = CorporateAtOfferGenerated(withOpenCondition: true);
        var handler = new RecordCorporateOfferAcceptanceHandler(new FakeLoanApps(app), new CountingUnitOfWork(), Switches());

        var result = await handler.Handle(Accept(app));

        Assert.True(result.IsSuccess);
        Assert.Equal(LoanApplicationStatus.OfferAccepted, app.Status);
    }

    [Fact]
    public async Task CorporateBooking_GateOn_ConditionStillOpen_NothingGoesToCoreBanking()
    {
        // Accepted while the switch was off (or before it existed), condition still open at booking.
        var app = CorporateAtDisbursement(withOpenCondition: true);
        var fineract = new FakeFineract();

        var result = await DisbursementHandler(app, fineract, Switches(conditionsGate: true)).Handle(new(app.Id, Officer));

        Assert.False(result.IsSuccess);
        Assert.Contains("Board resolution", result.Error);
        Assert.Contains("Nothing has been sent", result.Error);
        Assert.Null(fineract.LastBookingRequest);
    }

    // ── Corporate: hold the stage before booking ────────────────────────────────────────────────

    [Fact]
    public async Task CorporateBooking_ClaimOn_NotAtDisbursement_NothingGoesToCoreBanking()
    {
        var app = CorporateAtSecurityPerfection();
        var fineract = new FakeFineract();

        var result = await DisbursementHandler(app, fineract, Switches(claimStage: true)).Handle(new(app.Id, Officer));

        Assert.False(result.IsSuccess);
        Assert.Contains("not Disbursement", result.Error);
        Assert.Null(fineract.LastBookingRequest);
    }

    [Fact]
    public async Task CorporateBooking_ClaimOff_NotAtDisbursement_StillBooksFirst_TheOldOrder()
    {
        // What the switch fixes: core banking is asked to book before the stage is looked at.
        var app = CorporateAtSecurityPerfection();
        var fineract = new FakeFineract();

        var result = await DisbursementHandler(app, fineract, Switches()).Handle(new(app.Id, Officer));

        Assert.False(result.IsSuccess);
        Assert.NotNull(fineract.LastBookingRequest);
    }

    [Fact]
    public async Task CorporateBooking_ClaimOn_TheClaimIsSavedBeforeCoreBankingIsAsked_AndClearedOnSuccess()
    {
        var app = CorporateAtDisbursement();
        var uow = new CountingUnitOfWork();
        DateTime? claimedWhenBooked = null;
        var savesWhenBooked = -1;
        var fineract = new FakeFineract
        {
            OnBook = () => { claimedWhenBooked = app.CoreBankingBookingClaimedAt; savesWhenBooked = uow.Saves; },
        };

        var result = await DisbursementHandler(app, fineract, Switches(claimStage: true), uow).Handle(new(app.Id, Officer));

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(claimedWhenBooked);
        Assert.Equal(1, savesWhenBooked);
        Assert.Equal(LoanApplicationStatus.Disbursed, app.Status);
        Assert.Null(app.CoreBankingBookingClaimedAt);
    }

    [Fact]
    public async Task CorporateBooking_ClaimOn_CoreBankingRefuses_ClaimIsReleased_ApplicationCanBeReturned()
    {
        var app = CorporateAtDisbursement();
        var fineract = new FakeFineract { BookingFailure = "Client is inactive" };

        var result = await DisbursementHandler(app, fineract, Switches(claimStage: true)).Handle(new(app.Id, Officer));

        Assert.False(result.IsSuccess);
        Assert.Null(app.CoreBankingBookingClaimedAt);
        Assert.True(app.ReturnFromDisbursement(Officer, "Account to be reactivated").IsSuccess);
    }

    [Fact]
    public async Task CorporateBooking_ClaimOn_LoanCreatedNotDisbursed_ClaimHolds_ApplicationCannotBeReturned()
    {
        var app = CorporateAtDisbursement();
        var fineract = new FakeFineract { Result = new FineractBookingResult(901, "", true, true, false, "Approved") };

        var result = await DisbursementHandler(app, fineract, Switches(claimStage: true)).Handle(new(app.Id, Officer));

        Assert.False(result.IsSuccess);
        Assert.NotNull(app.CoreBankingBookingClaimedAt);
        Assert.Equal(901, app.FineractLoanId);
        var returned = app.ReturnFromDisbursement(Officer, "Change of plan");
        Assert.False(returned.IsSuccess);
        Assert.Contains("loan id 901", returned.Error);
        Assert.Equal(LoanApplicationStatus.Disbursement, app.Status);
    }

    [Fact]
    public async Task CorporateBooking_ClaimOn_RetryAfterPartialBooking_ResumesAndCompletes()
    {
        var app = CorporateAtDisbursement();
        var fineract = new FakeFineract { Result = new FineractBookingResult(901, "", true, true, false, "Approved") };
        var handler = DisbursementHandler(app, fineract, Switches(claimStage: true));
        await handler.Handle(new(app.Id, Officer));

        fineract.Result = new FineractBookingResult(901, "LN-000901", true, true, true, "Active", Resumed: true);
        var retried = await handler.Handle(new(app.Id, Officer));

        Assert.True(retried.IsSuccess, retried.Error);
        Assert.Equal(LoanApplicationStatus.Disbursed, app.Status);
        Assert.Equal("LN-000901", app.CoreBankingLoanId);
        Assert.Null(app.CoreBankingBookingClaimedAt);
    }

    // ── NAMP: confirm the stage before booking ──────────────────────────────────────────────────

    [Fact]
    public async Task NampDeployment_ClaimOn_NotAtDeployment_NothingGoesToCoreBanking()
    {
        var app = NampAtRatification();
        var fineract = new FakeFineract();

        var result = await DeploymentHandler(app, fineract, Switches(claimStage: true))
            .Handle(new ConfirmNampDeploymentCommand(app.Id, Officer, GpsActivated: true, Note: null));

        Assert.False(result.IsSuccess);
        Assert.Contains("not Deployment", result.Error);
        Assert.Null(fineract.LastBookingRequest);
    }

    [Fact]
    public async Task NampDeployment_ClaimOff_NotAtDeployment_StillBooksFirst_TheOldOrder()
    {
        var app = NampAtRatification();
        var fineract = new FakeFineract();

        var result = await DeploymentHandler(app, fineract, Switches())
            .Handle(new ConfirmNampDeploymentCommand(app.Id, Officer, GpsActivated: true, Note: null));

        Assert.False(result.IsSuccess);
        Assert.NotNull(fineract.LastBookingRequest);
    }

    [Fact]
    public async Task NampDeployment_ClaimOn_AtDeployment_BooksAndDeploys()
    {
        var app = NampAtDeployment();
        var fineract = new FakeFineract();

        var result = await DeploymentHandler(app, fineract, Switches(claimStage: true))
            .Handle(new ConfirmNampDeploymentCommand(app.Id, Officer, GpsActivated: true, Note: null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(fineract.LastBookingRequest);
        Assert.Equal(NampApplicationStatus.Active, app.Status);
        Assert.Equal(9001, app.FineractLoanId);
    }

    // ── NAMP: the retry makes the same stage check (FIX-04) ─────────────────────────────────────

    [Fact]
    public async Task NampRetry_ClaimOn_NotAtDeployment_NothingGoesToCoreBanking()
    {
        var app = NampAtRatification();
        var fineract = new FakeFineract();

        var result = await RetryHandler(app, fineract, Switches(claimStage: true))
            .Handle(new RetryNampFineractBookingCommand(app.Id, Officer));

        Assert.False(result.IsSuccess);
        Assert.Contains("nothing has been sent", result.Error);
        Assert.Null(fineract.LastBookingRequest);
    }

    [Fact]
    public async Task NampRetry_ClaimOff_NotAtDeployment_StillBooks_TheOldBehaviour()
    {
        var app = NampAtRatification();
        var fineract = new FakeFineract();

        var result = await RetryHandler(app, fineract, Switches())
            .Handle(new RetryNampFineractBookingCommand(app.Id, Officer));

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(fineract.LastBookingRequest);
    }

    [Fact]
    public async Task NampRetry_ClaimOn_AtDeployment_Books()
    {
        var app = NampAtDeployment();
        var fineract = new FakeFineract();

        var result = await RetryHandler(app, fineract, Switches(claimStage: true))
            .Handle(new RetryNampFineractBookingCommand(app.Id, Officer));

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(fineract.LastBookingRequest);
        Assert.Equal(9001, app.FineractLoanId);
    }

    [Fact]
    public async Task NampRetry_ClaimOn_AlreadyActive_WithoutALoan_StillBooks()
    {
        // Deployed before booking was required: the Loan Account tab's retry is how its loan gets booked.
        var app = NampAtDeployment();
        Assert.True(app.ConfirmDeployment(Officer, gpsActivated: true, note: null).IsSuccess);
        var fineract = new FakeFineract();

        var result = await RetryHandler(app, fineract, Switches(claimStage: true))
            .Handle(new RetryNampFineractBookingCommand(app.Id, Officer));

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(fineract.LastBookingRequest);
    }

    // ── Builders ────────────────────────────────────────────────────────────────────────────────

    private static RecordCorporateOfferAcceptanceCommand Accept(App app)
        => new(app.Id, Officer, DateTime.UtcNow, OfferAcceptanceMethod.InBranchSigning, KfsAcknowledged: true);

    private static readonly LoanProduct CorporateProduct = MakeCorporateProduct();

    private static LoanProduct MakeCorporateProduct()
    {
        var product = LoanProduct.Create("CORP-TERM", "Corporate Term Loan", "desc", LoanProductType.Corporate,
            Money.Create(1_000_000m), Money.Create(500_000_000m), 6, 60, 21.5m, fineractProductId: 42).Value;
        product.AddChecklistTemplateItem("Board resolution", "Board resolution to borrow", isMandatory: true,
            ConditionType.Precedent, subsequentDueDays: null, requiresDocumentUpload: false,
            requiresLegalRatification: false, canBeWaived: true, sortOrder: 1);
        return product;
    }

    private static App CorporateAtOfferGenerated(bool withOpenCondition = false)
    {
        var app = App.CreateCorporate(
            loanProductId: CorporateProduct.Id, productCode: "CORP-TERM", accountNumber: "0123456789",
            customerId: "CUST-001", customerName: "Alliedsoft Limited", requestedAmount: Money.Create(50_000_000m),
            requestedTenorMonths: 24, interestRatePerAnnum: 21.5m, interestRateType: InterestRateType.Reducing,
            initiatedByUserId: Officer, branchId: Guid.NewGuid()).Value;

        app.SubmitForCreditReview(Officer);
        app.CompleteLegalReview(Officer, "Legal review complete.");
        app.SaveCreditAppraisal(Officer, 1.8m, 0.4m, 1.5m, 0.6m, "Strong", "Approve", null, null, null);
        app.ApproveCreditReview(Officer);
        app.ApproveCommittee(Officer, Money.Create(50_000_000m), 24, 21.5m);
        app.MoveToRatification(Officer);
        app.Ratify(Officer, Money.Create(50_000_000m), 24, 21.5m);
        app.IssueRatifiedOfferLetter(Officer);
        if (withOpenCondition)
            app.SeedChecklistItems(CorporateProduct.DisbursementChecklist);

        Assert.Equal(LoanApplicationStatus.OfferGenerated, app.Status);
        return app;
    }

    private static App CorporateAtSecurityPerfection(bool withOpenCondition = false)
    {
        var app = CorporateAtOfferGenerated(withOpenCondition);
        Assert.True(app.RecordCorporateOfferAcceptance(Officer, DateTime.UtcNow, OfferAcceptanceMethod.InBranchSigning, true).IsSuccess);
        Assert.True(app.MoveToSecurityPerfection(Officer).IsSuccess);
        return app;
    }

    private static App CorporateAtDisbursement(bool withOpenCondition = false)
    {
        var app = CorporateAtSecurityPerfection(withOpenCondition);
        Assert.True(app.CompleteSecurityPerfection(Officer).IsSuccess);
        Assert.Equal(LoanApplicationStatus.Disbursement, app.Status);
        return app;
    }

    private static CompleteCorporateDisbursementHandler DisbursementHandler(
        App app, FakeFineract fineract, IFinancialSwitches switches, CountingUnitOfWork? uow = null) => new(
            new FakeLoanApps(app), new FakeProducts(CorporateProduct), fineract, uow ?? new CountingUnitOfWork(),
            NullLogger<CompleteCorporateDisbursementHandler>.Instance, switches);

    private static NampApplication NampAtRatification()
    {
        var app = NampApplication.Create(
            applicationNumber: "NAMP-2026-BOOK0001", loanProductId: Guid.NewGuid(), applicationReference: "PORTAL-BOOK-1",
            applicantName: "Musa Danjuma", boaAccountNumber: "0123456789",
            applicantCategory: NampApplicantCategory.YouthAgripreneur, equipmentDescription: "Tractor",
            equipmentValue: 12_000_000m, branchId: Guid.NewGuid(), committeeTier: NampCommitteeTier.Branch,
            recalledByUserId: Officer).Value;
        app.SetFineractClientId(555);
        app.SetFineractProductDetails(77, "NAMP Lease", 18m);
        app.SetApprovedInterestRate(18m);
        app.SetResolvedTenor(36);
        app.SetLoanAmounts(10m, 12_000_000m, 1_200_000m, 10_800_000m);

        Assert.True(app.Submit(Officer).IsSuccess);
        Assert.True(app.SubmitFinancialAppraisal(Officer, isApproved: true, null).IsSuccess);
        Assert.True(app.ApproveRiskReview(Officer, null).IsSuccess);
        var review = CommitteeReview.Create(Guid.Empty, app.ApplicationNumber, CommitteeType.BranchCredit,
            Officer, requiredVotes: 2, minimumApprovalVotes: 2).Value;
        Assert.True(app.CirculateToCommittee(review.Id, Officer).IsSuccess);
        Assert.True(app.RecordCommitteeOutcome(Officer, isApproved: true, null).IsSuccess);
        Assert.Equal(NampApplicationStatus.Ratification, app.Status);
        return app;
    }

    private static NampApplication NampAtDeployment()
    {
        var app = NampAtRatification();
        Assert.True(app.Ratify(Officer).IsSuccess);
        Assert.True(app.RecordOfferAcceptance(Officer).IsSuccess);
        Assert.True(app.BeginPreDeploymentVerification(Officer).IsSuccess);
        Assert.True(app.CompletePreDeploymentVerification(Officer, null).IsSuccess);
        Assert.Equal(NampApplicationStatus.Deployment, app.Status);
        return app;
    }

    private static ConfirmNampDeploymentHandler DeploymentHandler(
        NampApplication app, FakeFineract fineract, IFinancialSwitches switches) => new(
            new FakeNampApps(app), new AllowAll(), new FakeProducts(null), fineract, new CountingUnitOfWork(),
            NullLogger<ConfirmNampDeploymentHandler>.Instance, switches);

    private static RetryNampFineractBookingHandler RetryHandler(
        NampApplication app, FakeFineract fineract, IFinancialSwitches switches) => new(
            new FakeNampApps(app), new AllowAll(), new FakeProducts(null), fineract, new CountingUnitOfWork(),
            NullLogger<RetryNampFineractBookingHandler>.Instance, facilities: null, switches: switches);

    // ── Fakes ───────────────────────────────────────────────────────────────────────────────────

    private class CountingUnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken ct = default) { Saves++; return Task.FromResult(1); }
    }

    private class FakeFineract : IFineractDirectService
    {
        public FineractBookingResult Result { get; set; } = new(9001, "LN-009001", true, true, true, "Active");
        public string? BookingFailure { get; set; }
        public Action? OnBook { get; set; }
        public FineractLoanBookingRequest? LastBookingRequest { get; private set; }

        public Task<Result<FineractBookingResult>> BookApprovedLoanAsync(FineractLoanBookingRequest request, CancellationToken ct = default)
        {
            LastBookingRequest = request;
            OnBook?.Invoke();
            return Task.FromResult(BookingFailure is not null
                ? Domain.Common.Result.Failure<FineractBookingResult>(BookingFailure)
                : Domain.Common.Result.Success(Result));
        }

        public Task<Result<NampBoaAccountInfo>> GetNampBoaAccountAsync(string boaAccountNumber, CancellationToken ct = default)
            => Task.FromResult(Domain.Common.Result.Success(new NampBoaAccountInfo(555, "Active", 1, "SAV-001")));
        public Task<Result<IReadOnlyList<FineractClientMatch>>> FindClientsAsync(FineractClientSearch search, bool includeAccounts = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<IReadOnlyList<FineractLoanProduct>>> GetLoanProductsAsync(bool activeOnly = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<ProposedRepaymentSchedule>> CalculateRepaymentScheduleAsync(ScheduleCalculationRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<ClientAccountSummary>> GetClientAccountsAsync(long clientId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<FineractLoanDetail>> GetLoanDetailAsync(long loanId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<CustomerExposure>> GetCustomerExposureAsync(long clientId, string accountNumber, string customerName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<FineractClientInfo>> GetClientByIdAsync(long clientId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private class AllowAll : INampStageAuthorizer
    {
        public Task<Result> AuthoriseAsync(Guid userId, NampStageAction action, NampApplication application, CancellationToken ct = default)
            => Task.FromResult(Domain.Common.Result.Success());
    }

    private class FakeLoanApps : ILoanApplicationRepository
    {
        private readonly App _app;
        public FakeLoanApps(App app) => _app = app;
        public Task<App?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<App?>(_app.Id == id ? _app : null);
        public Task<App?> GetByIdWithChecklistAsync(Guid id, CancellationToken ct = default) => Task.FromResult<App?>(_app.Id == id ? _app : null);
        public void Update(App application) { }
        public Task<App?> GetByIdNoTrackingAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<App?> GetByIdWithPartiesAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<App?> GetByApplicationNumberAsync(string applicationNumber, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<App>> GetByStatusAsync(LoanApplicationStatus status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<App>> GetByStatusFilteredAsync(LoanApplicationStatus status, IReadOnlyList<Guid>? visibleBranchIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<App>> GetAllFilteredAsync(IReadOnlyList<Guid>? visibleBranchIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<App>> GetByInitiatorAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<App>> GetPendingBranchReviewAsync(Guid? branchId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<App>> GetPendingBranchReviewFilteredAsync(IReadOnlyList<Guid>? visibleBranchIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<App>> GetByAccountNumberAsync(string accountNumber, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(App application, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private class FakeProducts : ILoanProductRepository
    {
        private readonly LoanProduct? _product;
        public FakeProducts(LoanProduct? product) => _product = product;
        public Task<LoanProduct?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_product?.Id == id ? _product : null);
        public Task<LoanProduct?> GetByCodeAsync(string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LoanProduct>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LoanProduct>> GetByStatusAsync(ProductStatus status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LoanProduct>> GetByTypeAsync(LoanProductType type, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LoanProduct>> GetActiveByTypeAsync(LoanProductType type, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LoanProduct?> GetActiveNampProductAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LoanProduct?> GetActiveRhshfProductAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(LoanProduct product, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(LoanProduct product, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddChecklistTemplateItemAsync(DisbursementChecklistTemplate item, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private class FakeNampApps : INampApplicationRepository
    {
        private readonly NampApplication _app;
        public FakeNampApps(NampApplication app) => _app = app;
        public Task<NampApplication?> GetByIdWithDetailsAsync(Guid id, CancellationToken ct = default) => Task.FromResult<NampApplication?>(_app.Id == id ? _app : null);
        public void Update(NampApplication application) { }
        public Task<NampApplication?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<NampApplication?> GetByCommitteeReviewIdAsync(Guid committeeReviewId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<NampApplication?> GetByApplicationReferenceAsync(string applicationReference, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<NampApplication?> GetByApplicationReferenceWithHistoryAsync(string applicationReference, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<NampApplication?> GetByApplicationNumberWithHistoryAsync(string applicationNumber, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<NampApplication>> GetByApplicationNumbersAsync(IReadOnlyList<string> applicationNumbers, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<NampApplication>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<NampApplication>> GetByStatusAsync(NampApplicationStatus status, Guid? branchId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<NampApplication>> GetByStatusAndTierAsync(NampApplicationStatus status, NampCommitteeTier tier, Guid? branchId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<NampApplication>> GetByStatusScopedAsync(NampApplicationStatus status, NampCommitteeTier? tier, IReadOnlyList<Guid>? branchIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<NampApplication>> GetByBranchAsync(Guid branchId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<NampApplication>> GetByCommitteeMembershipAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<NampApplication>> GetByParticipationAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(NampApplication application, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddNampDocumentAsync(NampDocument document, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<NampDocument?> GetNampDocumentByIdAsync(Guid documentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddDirectorAsync(NampDirector director, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<NampDirector?> GetDirectorByIdAsync(Guid directorId, CancellationToken ct = default) => throw new NotSupportedException();
        public void RemoveDirector(NampDirector director) => throw new NotSupportedException();
        public Task<NampFinancialAppraisalReport?> GetFinancialAppraisalReportAsync(Guid nampApplicationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddFinancialAppraisalReportAsync(NampFinancialAppraisalReport report, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddPreDeploymentChecklistItemsAsync(IEnumerable<NampPreDeploymentChecklistItem> items, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
