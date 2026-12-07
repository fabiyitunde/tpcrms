using CRMS.Application.Common;
using CRMS.Application.Namp.DTOs;
using CRMS.Application.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Application.LoanApplication.Commands;

// ─── Legal Officer: mark legal review complete (no status change) ─────────────

public record CompleteLegalReviewCommand(Guid ApplicationId, Guid UserId, string Note) : IRequest<ApplicationResult>;

public class CompleteLegalReviewHandler : IRequestHandler<CompleteLegalReviewCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public CompleteLegalReviewHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(CompleteLegalReviewCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        var result = application.CompleteLegalReview(request.UserId, request.Note);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Credit Officer: save credit appraisal ───────────────────────────────────

public record SaveCreditAppraisalCommand(
    Guid ApplicationId,
    Guid UserId,
    decimal? Dscr,
    decimal? Leverage,
    decimal? CurrentRatio,
    decimal? Ltv,
    string? CapacityRating,
    string? Recommendation,
    string? Notes,
    string? MemoPath,
    string? MemoFileName,
    bool ClearMemo = false
) : IRequest<ApplicationResult>;

public class SaveCreditAppraisalHandler : IRequestHandler<SaveCreditAppraisalCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public SaveCreditAppraisalHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(SaveCreditAppraisalCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        var result = application.SaveCreditAppraisal(
            request.UserId,
            request.Dscr,
            request.Leverage,
            request.CurrentRatio,
            request.Ltv,
            request.CapacityRating,
            request.Recommendation,
            request.Notes,
            request.MemoPath,
            request.MemoFileName,
            request.ClearMemo);

        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Credit Officer or Legal Officer: return application to LO ───────────────

public record ReturnFromCreditReviewCommand(Guid ApplicationId, Guid UserId, string Reason) : IRequest<ApplicationResult>;

public class ReturnFromCreditReviewHandler : IRequestHandler<ReturnFromCreditReviewCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public ReturnFromCreditReviewHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(ReturnFromCreditReviewCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        var result = application.ReturnFromCreditReview(request.UserId, request.Reason);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Credit Officer: approve → CommitteeCirculation (gated on legal flag) ────

public record ApproveCreditReviewCommand(Guid ApplicationId, Guid UserId, string? Note) : IRequest<ApplicationResult>;

public class ApproveCreditReviewHandler : IRequestHandler<ApproveCreditReviewCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public ApproveCreditReviewHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(ApproveCreditReviewCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        var result = application.ApproveCreditReview(request.UserId, request.Note);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Final Approver: ratify committee decision → Ratification ────────────────

public record RatifyCorporateLoanCommand(
    Guid ApplicationId,
    Guid UserId,
    decimal? ApprovedAmount,
    int? ApprovedTenorMonths,
    decimal? ApprovedInterestRate,
    string? Note
) : IRequest<ApplicationResult>;

public class RatifyCorporateLoanHandler : IRequestHandler<RatifyCorporateLoanCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public RatifyCorporateLoanHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(RatifyCorporateLoanCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        var amount = request.ApprovedAmount.HasValue
            ? Money.Create(request.ApprovedAmount.Value, application.RequestedAmount.Currency)
            : application.RequestedAmount;
        var tenor = request.ApprovedTenorMonths ?? application.ApprovedTenorMonths ?? application.RequestedTenorMonths;
        var rate = request.ApprovedInterestRate ?? application.ApprovedInterestRate ?? application.InterestRatePerAnnum;

        var result = application.Ratify(request.UserId, amount, tenor, rate, request.Note);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Issue offer letter from Ratification → OfferGenerated ───────────────────

public record IssueRatifiedOfferLetterCommand(Guid ApplicationId, Guid UserId) : IRequest<ApplicationResult>;

public class IssueRatifiedOfferLetterHandler : IRequestHandler<IssueRatifiedOfferLetterCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly ILoanProductRepository _productRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ProductCatalog.Versions.IProductVersionGate? _productGate;

    public IssueRatifiedOfferLetterHandler(
        ILoanApplicationRepository repository,
        ILoanProductRepository productRepository,
        IUnitOfWork unitOfWork,
        ProductCatalog.Versions.IProductVersionGate? productGate = null)
    {
        _repository = repository;
        _productRepository = productRepository;
        _unitOfWork = unitOfWork;
        _productGate = productGate;
    }

    public async Task<ApplicationResult> Handle(IssueRatifiedOfferLetterCommand request, CancellationToken ct = default)
    {
        var loanApp = await _repository.GetByIdWithChecklistAsync(request.ApplicationId, ct);
        if (loanApp == null)
            return ApplicationResult.Failure("Loan application not found");

        // Product versions (CRMS-LR-002), only while ProductVersioningEnabled is on: the offer is made on the
        // version in force today, or not at all. Asked before anything on the application changes.
        if (_productGate is not null && loanApp.ApprovedAmount is { } approved)
        {
            var gate = await _productGate.CheckAsync(new ProductCatalog.Versions.ProductGateRequest(
                loanApp.LoanProductId, Domain.Aggregates.ProductCatalog.ProgrammeProductMapping.CorporateProgramme,
                loanApp.Type == LoanApplicationType.Retail ? FacilityBorrowerType.Individual : FacilityBorrowerType.Corporate,
                approved.Amount, loanApp.ApprovedTenorMonths, CreditFacility.BankDate(DateTime.UtcNow), "Offer"), ct);
            if (!gate.Allowed)
                return ApplicationResult.Failure(gate.Refusal!);
            if (gate.Version is { } version)
                loanApp.RecordOfferProductVersion(version.Id, version.VersionNumber);
        }

        var issueResult = loanApp.IssueRatifiedOfferLetter(request.UserId);
        if (issueResult.IsFailure)
            return ApplicationResult.Failure(issueResult.Error);

        var product = await _productRepository.GetByIdAsync(loanApp.LoanProductId, ct);
        if (product != null && product.DisbursementChecklist.Any())
            loanApp.SeedChecklistItems(product.DisbursementChecklist);

        _repository.Update(loanApp);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Final Approver: decline ratification → RatificationDeclined ─────────────

public record DeclineRatificationCommand(Guid ApplicationId, Guid UserId, string Reason) : IRequest<ApplicationResult>;

public class DeclineRatificationHandler : IRequestHandler<DeclineRatificationCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public DeclineRatificationHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(DeclineRatificationCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        var result = application.DeclineRatification(request.UserId, request.Reason);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Loan Officer: record customer acceptance OfferGenerated → OfferAccepted ──

public record RecordCorporateOfferAcceptanceCommand(
    Guid ApplicationId,
    Guid UserId,
    DateTime CustomerSignedAt,
    OfferAcceptanceMethod AcceptanceMethod,
    bool KfsAcknowledged
) : IRequest<ApplicationResult>;

public class RecordCorporateOfferAcceptanceHandler : IRequestHandler<RecordCorporateOfferAcceptanceCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IFinancialSwitches _switches;

    public RecordCorporateOfferAcceptanceHandler(
        ILoanApplicationRepository repository, IUnitOfWork unitOfWork, IFinancialSwitches switches)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
        _switches = switches;
    }

    public async Task<ApplicationResult> Handle(RecordCorporateOfferAcceptanceCommand request, CancellationToken ct = default)
    {
        var loanApp = await _repository.GetByIdWithChecklistAsync(request.ApplicationId, ct);
        if (loanApp == null)
            return ApplicationResult.Failure("Loan application not found");

        // The older Operations path (ConfirmOfferAcceptance) has always refused while a mandatory
        // condition precedent was open; this Loan Officer path never did (CRMSQA#7).
        var result = loanApp.RecordCorporateOfferAcceptance(
            request.UserId,
            request.CustomerSignedAt,
            request.AcceptanceMethod,
            request.KfsAcknowledged,
            requireConditionsPrecedent: await _switches.IsOnAsync(FinancialSwitchNames.CorporateConditionsPrecedentGate, ct: ct));

        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(loanApp);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Legal Officer: complete security perfection → Disbursement ───────────────

public record CompleteSecurityPerfectionNewCommand(Guid ApplicationId, Guid UserId, string? Note) : IRequest<ApplicationResult>;

public class CompleteSecurityPerfectionNewHandler : IRequestHandler<CompleteSecurityPerfectionNewCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public CompleteSecurityPerfectionNewHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(CompleteSecurityPerfectionNewCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        var result = application.CompleteSecurityPerfection(request.UserId, request.Note);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── DeploymentOfficer: disburse → Disbursed (Fineract auto-booking) ────────

public record CompleteCorporateDisbursementCommand(
    Guid ApplicationId,
    Guid UserId
) : IRequest<ApplicationResult>;

public class CompleteCorporateDisbursementHandler : IRequestHandler<CompleteCorporateDisbursementCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly ILoanProductRepository _productRepo;
    private readonly IFineractDirectService _fineractService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<CompleteCorporateDisbursementHandler> _logger;
    private readonly IFinancialSwitches _switches;
    private readonly IFacilityBookingRecorder? _facilities;
    private readonly ProductCatalog.Versions.IProductVersionGate? _productGate;
    private readonly Servicing.Booking.IFacilityBookingGate? _bookingGate;
    private readonly IOfferLetterRepository? _offerLetters;

    public CompleteCorporateDisbursementHandler(
        ILoanApplicationRepository repository,
        ILoanProductRepository productRepo,
        IFineractDirectService fineractService,
        IUnitOfWork unitOfWork,
        ILogger<CompleteCorporateDisbursementHandler> logger,
        IFinancialSwitches switches,
        IFacilityBookingRecorder? facilities = null,
        ProductCatalog.Versions.IProductVersionGate? productGate = null,
        Servicing.Booking.IFacilityBookingGate? bookingGate = null,
        IOfferLetterRepository? offerLetters = null)
    {
        _repository = repository;
        _productRepo = productRepo;
        _fineractService = fineractService;
        _unitOfWork = unitOfWork;
        _logger = logger;
        _switches = switches;
        _facilities = facilities;
        _productGate = productGate;
        _bookingGate = bookingGate;
        _offerLetters = offerLetters;
    }

    public async Task<ApplicationResult> Handle(CompleteCorporateDisbursementCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        if (await _switches.IsOnAsync(FinancialSwitchNames.CorporateConditionsPrecedentGate, ct: ct))
        {
            // The conditions are re-read at booking, not trusted from whenever the offer was accepted.
            // Within one context this is the same tracked application, now with its checklist loaded.
            var withChecklist = await _repository.GetByIdWithChecklistAsync(request.ApplicationId, ct) ?? application;
            var openConditions = withChecklist.UnresolvedConditionsPrecedent();
            if (openConditions.Count > 0)
                return ApplicationResult.Failure(
                    $"The following mandatory conditions precedent are unresolved: {string.Join(", ", openConditions)}. " +
                    "Nothing has been sent to Core Banking.");
        }

        if (application.ApprovedAmount == null || application.ApprovedAmount.Amount <= 0)
            return ApplicationResult.Failure("Approved loan amount is not set — ratification must complete before disbursement.");
        if (application.ApprovedTenorMonths is null or <= 0)
            return ApplicationResult.Failure("Approved tenor is not set — ratification must complete before disbursement.");
        if (application.ApprovedInterestRate is null)
            return ApplicationResult.Failure("Approved interest rate is not set — ratification must complete before disbursement.");

        // Resolve Fineract clientId from the customer's BOA account number.
        var accountResult = await _fineractService.GetNampBoaAccountAsync(application.AccountNumber, ct);
        if (accountResult.IsFailure)
            return ApplicationResult.Failure($"Could not resolve customer Fineract account: {accountResult.Error}");

        // Resolve FineractProductId from the loan product.
        var product = await _productRepo.GetByIdAsync(application.LoanProductId, ct);
        if (product?.FineractProductId is null or <= 0)
            return ApplicationResult.Failure("Loan product is not mapped to a Fineract product — contact system admin.");

        // Product versions (CRMS-LR-002), only while ProductVersioningEnabled is on: the version in force today
        // must allow this booking. A retry resuming a loan core banking already created is not asked again.
        ProductCatalog.Versions.ProductGateResult? productGate = null;
        if (_productGate is not null && application.FineractLoanId is null)
        {
            productGate = await _productGate.CheckAsync(new ProductCatalog.Versions.ProductGateRequest(
                product.Id, Domain.Aggregates.ProductCatalog.ProgrammeProductMapping.CorporateProgramme,
                application.Type == LoanApplicationType.Retail ? FacilityBorrowerType.Individual : FacilityBorrowerType.Corporate,
                application.ApprovedAmount.Amount, application.ApprovedTenorMonths.Value, CreditFacility.BankDate(DateTime.UtcNow), "Booking",
                OfferedOnVersionId: application.OfferProductVersionId), ct);
            if (!productGate.Allowed)
                return ApplicationResult.Failure(productGate.Refusal!);
        }

        var bookingRequest = new FineractLoanBookingRequest(
            ClientId: accountResult.Value.ClientId,
            ProductId: product.FineractProductId.Value,
            Principal: application.ApprovedAmount.Amount,
            TenorMonths: application.ApprovedTenorMonths.Value,
            InterestRatePerAnnum: application.ApprovedInterestRate.Value,
            ValueDate: DateTime.UtcNow,
            RepaymentAccountNumber: application.AccountNumber,
            DisburseToSavings: true,
            CreateRepaymentStandingInstruction: true,
            ExternalId: application.ApplicationNumber);

        // CRMS-LR-003: readiness, the approved booking request and the booking role, when their switches are on;
        // and never a second loan for a facility linked to one core banking already held. Before the stage is claimed.
        if (_bookingGate is not null)
        {
            var cleared = await _bookingGate.CheckAsync(new Servicing.Booking.FacilityBookingGateRequest(
                FacilityTrack.Corporate, application.Id, CreditFacility.SingleCycle, application.ApprovedAmount.Amount, request.UserId), ct);
            if (!cleared.Allowed)
                return ApplicationResult.Failure(cleared.Refusal!);
        }

        // Confirm and hold the stage first, and save that, so a loan core banking creates can always be
        // recorded against an application still at Disbursement (CRMSQA#7). The old order checked the
        // stage only after core banking had booked.
        var claimed = await _switches.IsOnAsync(FinancialSwitchNames.ClaimStageBeforeBooking, ct: ct);
        if (claimed)
        {
            var claim = application.ClaimCoreBankingBooking(request.UserId);
            if (claim.IsFailure)
                return ApplicationResult.Failure(claim.Error);
            _repository.Update(application);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        // The facility record and the Farmer 360 check (CRMS-LR-003): recorded beside the booking, never
        // deciding it.
        var offerLetter = _facilities is null || _offerLetters is null ? null
            : FacilityOrigins.CurrentCorporateOffer(await _offerLetters.GetAllByLoanApplicationIdAsync(application.Id, ct));
        var origin = _facilities is null ? null : FacilityOrigins.ForCorporate(application, product, offerLetter);
        if (origin is not null && productGate?.Version is { } productVersion)
            origin = origin with { ProductVersionId = productVersion.Id, ProductVersionNumber = productVersion.VersionNumber };
        var exposure = origin is null ? null
            : await _facilities!.CheckExposureAsync(
                origin, new FacilityBorrowerIdentifiers(null, null, [application.AccountNumber]), request.UserId, ct);
        var clientId = accountResult.Value.ClientId;

        var bookingResult = FineractBookingResult.NotBookedAsFailure(await _fineractService.BookApprovedLoanAsync(bookingRequest, ct));
        if (bookingResult.IsFailure)
        {
            // Core banking refused, and the booking service has already looked for a loan under this
            // reference and found none, so there is nothing to hold the application for.
            if (claimed)
            {
                application.ReleaseCoreBankingBookingClaim();
                _repository.Update(application);
                await _unitOfWork.SaveChangesAsync(ct);
            }
            if (origin is not null)
                await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromFailure(
                    bookingResult.Error, request.UserId, exposure, clientId), ct);
            return ApplicationResult.Failure($"Fineract loan booking failed: {bookingResult.Error}");
        }

        var booking = bookingResult.Value;

        // Created but not disbursed is not a disbursement — don't complete it. Record the loan id so the
        // application shows it and the officer can resume, and leave the status at Disbursement. The loan
        // carries this application number as its externalId, so re-running this step resumes it instead
        // of creating a second loan for the same application.
        if (!booking.Disbursed)
        {
            _logger.LogError(
                "Corporate disbursement: Fineract loan {LoanId} for application {Id} was created but NOT disbursed (status {Status}).",
                booking.LoanId, application.Id, booking.Status);

            var partial = application.RecordCoreBankingLoanCreatedNotDisbursed(booking.LoanId);
            if (partial.IsSuccess)
            {
                _repository.Update(application);
                await _unitOfWork.SaveChangesAsync(ct);
                if (origin is not null)
                    await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(
                        booking, application.ApprovedAmount.Amount, request.UserId, exposure, clientId), ct);
            }

            return ApplicationResult.Failure(
                $"Core Banking created the loan (id {booking.LoanId}) but did not disburse it (status: {booking.Status}). " +
                "The disbursement has not been completed. " + booking.NotDisbursedAdvice);
        }

        _logger.LogInformation("Corporate disbursement: Fineract loan booked — LoanId={LoanId}, Account={Account}, Resumed={Resumed}",
            booking.LoanId, booking.LoanAccountNumber, booking.Resumed);

        var result = application.CompleteDisbursement(booking.LoanAccountNumber, request.UserId, booking.LoanId);
        if (result.IsFailure)
        {
            if (!claimed)
                return ApplicationResult.Failure(result.Error);

            // Should not happen while the claim holds the stage, but if it does the loan still exists
            // and must not be lost from view: keep its id on the application, and say so.
            _logger.LogError(
                "Corporate disbursement: Core Banking loan {LoanId} for application {Id} is disbursed but the application could not be moved: {Error}",
                booking.LoanId, application.Id, result.Error);
            application.RecordCoreBankingLoanCreatedNotDisbursed(booking.LoanId);
            _repository.Update(application);
            await _unitOfWork.SaveChangesAsync(ct);
            // The money has moved, so the facility follows core banking, not the application's stage.
            if (origin is not null)
                await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(
                    booking, application.ApprovedAmount.Amount, request.UserId, exposure, clientId), ct);
            return ApplicationResult.Failure(
                $"Core Banking booked and disbursed the loan (id {booking.LoanId}), but the application could not be moved on: {result.Error} " +
                "Retry Disburse: the same loan is picked up, not booked again.");
        }

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);
        if (origin is not null)
            await _facilities!.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(
                booking, application.ApprovedAmount.Amount, request.UserId, exposure, clientId), ct);
        return ApplicationResult.Success();
    }
}

// ─── Loan Account: get live Fineract loan details ─────────────────────────────

public record GetCorporateLoanAccountQuery(Guid ApplicationId)
    : IRequest<ApplicationResult<NampLoanAccountDto>>;

public class GetCorporateLoanAccountHandler
    : IRequestHandler<GetCorporateLoanAccountQuery, ApplicationResult<NampLoanAccountDto>>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IFineractDirectService _fineract;

    public GetCorporateLoanAccountHandler(ILoanApplicationRepository repository, IFineractDirectService fineract)
    {
        _repository = repository;
        _fineract = fineract;
    }

    public async Task<ApplicationResult<NampLoanAccountDto>> Handle(
        GetCorporateLoanAccountQuery request, CancellationToken ct = default)
    {
        var app = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (app is null)
            return ApplicationResult<NampLoanAccountDto>.Failure("Loan application not found.");

        long fineractLoanId;

        if (app.FineractLoanId.HasValue)
        {
            fineractLoanId = app.FineractLoanId.Value;
        }
        else if (!string.IsNullOrWhiteSpace(app.CoreBankingLoanId))
        {
            // Legacy path: FineractLoanId was not stored — resolve it via client account lookup.
            var accountResult = await _fineract.GetNampBoaAccountAsync(app.AccountNumber, ct);
            if (accountResult.IsFailure)
                return ApplicationResult<NampLoanAccountDto>.Failure($"Could not resolve customer Fineract account: {accountResult.Error}");

            var clientAccounts = await _fineract.GetClientAccountsAsync(accountResult.Value.ClientId, ct);
            if (clientAccounts.IsFailure)
                return ApplicationResult<NampLoanAccountDto>.Failure($"Could not fetch client loan accounts: {clientAccounts.Error}");

            var match = clientAccounts.Value.LoanAccounts
                .FirstOrDefault(l => l.AccountNo == app.CoreBankingLoanId);
            if (match is null)
                return ApplicationResult<NampLoanAccountDto>.Failure($"Loan account {app.CoreBankingLoanId} not found in the Core Banking System for this client.");

            fineractLoanId = match.Id;
        }
        else
        {
            return ApplicationResult<NampLoanAccountDto>.Failure("No Core Banking loan account is linked to this application.");
        }

        var result = await _fineract.GetLoanDetailAsync(fineractLoanId, ct);
        if (!result.IsSuccess)
            return ApplicationResult<NampLoanAccountDto>.Failure($"Could not load loan account from Fineract: {result.Error}");

        var loan = result.Value;
        var now = DateTime.UtcNow;

        var dto = new NampLoanAccountDto(
            LoanId: loan.Id,
            AccountNo: loan.AccountNo,
            ProductName: loan.ProductName,
            Status: loan.Status,
            DisbursementDate: loan.DisbursementDate,
            MaturityDate: loan.MaturityDate,
            TotalExpectedRepayment: loan.Summary.TotalExpectedRepayment,
            TotalRepayment: loan.Summary.TotalRepayment,
            TotalOutstanding: loan.Summary.TotalOutstanding,
            PrincipalDisbursed: loan.Summary.PrincipalDisbursed,
            PrincipalPaid: loan.Summary.PrincipalPaid,
            PrincipalOutstanding: loan.Summary.PrincipalOutstanding,
            InterestCharged: loan.Summary.InterestCharged,
            InterestPaid: loan.Summary.InterestPaid,
            InterestOutstanding: loan.Summary.InterestOutstanding,
            PenaltyChargesOutstanding: loan.Summary.PenaltyChargesOutstanding,
            Schedule: loan.RepaymentSchedule
                .Where(p => p.Period > 0)
                .Select(p => new NampLoanSchedulePeriodDto(
                    Period: p.Period,
                    DueDate: p.DueDate,
                    PrincipalDue: p.PrincipalDue,
                    PrincipalPaid: p.PrincipalPaid,
                    InterestDue: p.InterestDue,
                    InterestPaid: p.InterestPaid,
                    TotalDue: p.TotalDue,
                    TotalPaid: p.TotalPaid,
                    TotalOutstanding: p.TotalOutstanding,
                    Complete: p.Complete,
                    IsOverdue: !p.Complete && p.DueDate < now
                ))
                .ToList()
        );

        return ApplicationResult<NampLoanAccountDto>.Success(dto);
    }
}

// ─── Loan Account: mark loan as closed ───────────────────────────────────────

public record MarkCorporateClosedCommand(Guid ApplicationId, Guid UserId) : IRequest<ApplicationResult>;

public class MarkCorporateClosedHandler : IRequestHandler<MarkCorporateClosedCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public MarkCorporateClosedHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(MarkCorporateClosedCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application is null)
            return ApplicationResult.Failure("Loan application not found");

        var result = application.MarkAsClosed(request.UserId);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}

// ─── Operations: return from Disbursement → SecurityPerfection ───────────────

public record ReturnFromDisbursementNewCommand(Guid ApplicationId, Guid UserId, string Reason) : IRequest<ApplicationResult>;

public class ReturnFromDisbursementNewHandler : IRequestHandler<ReturnFromDisbursementNewCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public ReturnFromDisbursementNewHandler(ILoanApplicationRepository repository, IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult> Handle(ReturnFromDisbursementNewCommand request, CancellationToken ct = default)
    {
        var application = await _repository.GetByIdAsync(request.ApplicationId, ct);
        if (application == null)
            return ApplicationResult.Failure("Loan application not found");

        var result = application.ReturnFromDisbursement(request.UserId, request.Reason);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        _repository.Update(application);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}
