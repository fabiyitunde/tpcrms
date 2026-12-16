using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Disbursement Officer's booking (design doc §3.6, Phase 9) — sixth and final stage. Resolves the
/// admin-configured RH-SHF Fineract product (own LoanProductType segment, mirroring NAMP's) and
/// books via the same generic IFineractDirectService NAMP uses, called independently — not through
/// NAMP's own booking command/handler classes. Interest rate and tenor are always pulled live from
/// the Fineract product at booking time, never entered manually here, so the figures actually
/// booked can never drift from what core banking has configured (no "approved rate" captured
/// earlier in this pipeline, unlike NAMP's ratification-time capture). The loan is disbursed with
/// no destination (DisburseToSavings=false): core banking credits the product's settlement account
/// and the bank pays each supplier from there itself, outside the CRMS. The FAC's BoaAccountNumber
/// is only ever used for repayment collection.
/// <para>
/// With the RhshfBookOnAcceptedOfferTerms financial switch on (CRMSQA#6, #7), the rate and tenor booked are the
/// ones recorded on the offer the FAC accepted, and the booking is refused when the product no longer
/// carries them. One booked loan per case and cycle is held by a unique index; an officer who loses
/// the race to book is shown the booking the other made.
/// </para>
/// </summary>
public record BookRhshfDisbursementCommand(string Reference, Guid DisbursementOfficerId) : IRequest<ApplicationResult>;

public class BookRhshfDisbursementHandler : IRequestHandler<BookRhshfDisbursementCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly ILoanProductRepository _productRepo;
    private readonly IFineractDirectService _fineract;
    private readonly IUnitOfWork _uow;
    private readonly IRhshfOfferRepository _offerRepo;
    private readonly IRhshfDisbursementLookup _bookings;
    private readonly IFinancialSwitches _switches;
    private readonly IFacilityBookingRecorder? _facilities;
    private readonly ProductCatalog.Versions.IProductVersionGate? _productGate;
    private readonly Servicing.Booking.IFacilityBookingGate? _bookingGate;

    // The facility record is kept beside the booking, never instead of it; without a recorder (older
    // tests) the booking runs exactly as it always has.
    private CreditFacilityOrigin? _origin;
    private FacilityExposureResult? _exposure;

    public BookRhshfDisbursementHandler(
        IRhshfCreditProfileRepository repo, ILoanProductRepository productRepo, IFineractDirectService fineract, IUnitOfWork uow,
        IRhshfOfferRepository offerRepo, IRhshfDisbursementLookup bookings, IFinancialSwitches switches,
        IFacilityBookingRecorder? facilities = null, ProductCatalog.Versions.IProductVersionGate? productGate = null,
        Servicing.Booking.IFacilityBookingGate? bookingGate = null)
    {
        _repo = repo;
        _productRepo = productRepo;
        _fineract = fineract;
        _uow = uow;
        _offerRepo = offerRepo;
        _bookings = bookings;
        _switches = switches;
        _facilities = facilities;
        _productGate = productGate;
        _bookingGate = bookingGate;
    }

    public async Task<ApplicationResult> Handle(BookRhshfDisbursementCommand request, CancellationToken ct = default)
    {
        // The handler is scoped, so a Blazor circuit reuses it: nothing may carry over from the last call.
        _origin = null;
        _exposure = null;

        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        // Another officer may have booked this cycle since this copy of the case was loaded. Their
        // booking is the answer: show it, rather than "not at the disbursement stage" or a second
        // trip to core banking.
        if (await AlreadyBookedAsync(profile, ct))
            return ApplicationResult.Success();

        if (profile.InternalStage != RhshfInternalStage.Disbursement)
            return ApplicationResult.Failure("Case is not at the disbursement stage.");
        if (profile.ApprovedAmount is null or <= 0)
            return ApplicationResult.Failure("This case has no ratified approved amount to disburse.");

        var product = await _productRepo.GetActiveRhshfProductAsync(ct);
        if (product?.FineractProductId is null || product.FineractProductId <= 0)
            return ApplicationResult.Failure(
                "No active RH-SHF loan product with a linked Core Banking product is configured. Contact an administrator.");

        // The loan is booked as the accepted offer describes it, so an offer issued before the season
        // decided the terms (one payment at the end) keeps them. An offer that recorded no terms
        // falls back to the season's current plan. A setup problem, so nothing is recorded on the case.
        var currentOffer = await _offerRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        var plan = currentOffer?.RepaymentPlan(profile.Season) ?? product.RhshfRepaymentPlanFor(profile.Season);
        if (plan is null)
            return ApplicationResult.Failure(Services.RhshfProductTermsResolver.SeasonUnknown);

        if (_facilities is not null)
            _origin = FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, profile.ApprovedAmount.Value, currentOffer, product);

        var accountResult = await _fineract.GetNampBoaAccountAsync(profile.BoaAccountNumber, ct);
        if (accountResult.IsFailure)
            return await RecordAndSaveAsync(profile, request, null, null, $"Could not resolve BOA account: {accountResult.Error}", ct);

        var productResult = await _fineract.GetLoanProductAsync(product.FineractProductId.Value, ct);
        if (productResult.IsFailure)
            return await RecordAndSaveAsync(profile, request, null, null, $"Could not read the Core Banking product: {productResult.Error}", ct);

        var fineractProduct = productResult.Value;

        // The same check the appraisal and the letter go through, so a product changed after the
        // offer was accepted cannot book a loan on terms the FAC never saw. A setup problem, not a
        // booking attempt, so nothing is recorded on the case.
        var terms = Services.RhshfProductTermsResolver.Build(fineractProduct, plan);
        if (terms.IsFailure)
            return ApplicationResult.Failure(terms.Error);

        var tenorMonths = terms.Value.TenorMonths;
        var annualRate = fineractProduct.AnnualInterestRate;
        if (await _switches.IsOnAsync(FinancialSwitchNames.RhshfBookOnAcceptedOfferTerms, ct: ct))
        {
            // The accepted offer is the FAC's agreement; the product is only where core banking keeps
            // the terms. Book on the offer's, and refuse outright when the product has moved, rather
            // than book a loan the FAC never agreed to. A setup problem, so no attempt is recorded.
            var accepted = await AcceptedOfferTermsAsync(profile, terms.Value, ct);
            if (accepted.IsFailure)
                return ApplicationResult.Failure(accepted.Error);
            (tenorMonths, annualRate) = accepted.Value;
        }

        // Product versions (CRMS-LR-002), only while ProductVersioningEnabled is on: the version in force
        // today must allow this booking, and must book the terms the accepted offer was made on. A retry
        // that resumes a loan core banking already created is not a new booking and is not asked again.
        var resumesLoan = profile.Disbursements.Any(d => d.CycleNumber == profile.CurrentCycleNumber && d.FineractLoanId is not null);
        if (_productGate is not null && !resumesLoan)
        {
            var offer = await _offerRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
            var gate = await _productGate.CheckAsync(new ProductCatalog.Versions.ProductGateRequest(
                product.Id, profile.ProgrammeCode, FacilityBorrowerType.Fac, profile.ApprovedAmount.Value, tenorMonths,
                CreditFacility.BankDate(DateTime.UtcNow), "Booking", OfferedOnVersionId: offer?.ProductVersionId), ct);
            if (!gate.Allowed)
                return ApplicationResult.Failure(gate.Refusal!);
            if (gate.Version is { } version && _origin is not null)
                _origin = _origin with { ProductVersionId = version.Id, ProductVersionNumber = version.VersionNumber };
        }

        // CRMS-LR-003: readiness, the approved booking request and the booking role, when their switches are on;
        // and never a second loan for a facility linked to one core banking already held.
        var approveOnly = false;
        if (_bookingGate is not null)
        {
            var cleared = await _bookingGate.CheckAsync(new Servicing.Booking.FacilityBookingGateRequest(
                FacilityTrack.Rhshf, profile.Id, profile.CurrentCycleNumber, profile.ApprovedAmount.Value, request.DisbursementOfficerId), ct);
            if (!cleared.Allowed)
                return ApplicationResult.Failure(cleared.Refusal!);
            approveOnly = cleared.ApproveOnly;
        }

        var bookingRequest = new FineractLoanBookingRequest(
            ClientId: accountResult.Value.ClientId,
            ProductId: product.FineractProductId.Value,
            Principal: profile.ApprovedAmount.Value,
            // Monthly periods, the first GraceMonths of them with nothing collected.
            TenorMonths: tenorMonths,
            GraceMonths: terms.Value.GraceMonths,
            InterestRatePerAnnum: annualRate,
            ValueDate: DateTime.UtcNow,
            RepaymentAccountNumber: profile.BoaAccountNumber,
            DisburseToSavings: false,
            // One loan per cycle, so the case reference alone would collide on a second cycle.
            ExternalId: BuildExternalId(profile),
            // A product charge for something the EOP already finances (insurance, working capital,
            // tech services fee) is borrowed inside the loan; deducting it again would charge the FAC
            // twice. The offer letter leaves the same charges off, so the loan matches what was accepted.
            ExcludedChargeIds: Services.RhshfFinancedChargeMatcher.FinancedChargeIds(
                fineractProduct.ProductCharges, Services.RhshfFinancedChargeMatcher.FinancedBy(profile)),
            ApproveOnly: approveOnly);

        // Farmer 360 (FR-015): what else this FAC owes or stands behind, recorded on the attempt. It
        // informs; it does not stop the booking.
        if (_facilities is not null && _origin is not null)
            _exposure = await _facilities.CheckExposureAsync(
                _origin, new FacilityBorrowerIdentifiers(null, null, [profile.BoaAccountNumber]), request.DisbursementOfficerId, ct);

        var bookingResult = await _fineract.BookApprovedLoanAsync(bookingRequest, ct);
        if (bookingResult.IsFailure)
            return await RecordAndSaveAsync(profile, request, null, null, bookingResult.Error, ct);

        var booking = bookingResult.Value;
        if (!booking.Booked)
            return await RecordAndSaveAsync(profile, request, null, null,
                booking.AwaitingCoreBankingApproval
                    ? "Core Banking is holding the new loan for approval by a second user there, so nothing has been created yet. " +
                      "Once it is approved or rejected there, read it back from Booking Reconciliation; booking again sends nothing twice."
                    : $"Booking did not complete (status: {booking.Status}).", ct, booking);

        // A progressive facility (BD-04): core banking holds the loan approved for the limit, and each drawdown
        // is disbursed on its own later. Nothing has moved, so nothing is recorded on the case as disbursed.
        if (approveOnly && booking.Approved && !booking.Disbursed && !booking.AwaitingCoreBankingApproval && !booking.OutcomeUnconfirmed)
        {
            if (_facilities is not null && _origin is not null)
                await _facilities.RecordAsync(_origin, FacilityBookingAttemptFactory.FromBooking(
                    booking, profile.ApprovedAmount.Value, request.DisbursementOfficerId, _exposure,
                    errorText: "Approved for the limit in Core Banking; drawn in parts.") with { ApprovedLimitOnly = true }, ct);
            return ApplicationResult.Success();
        }

        // Core banking can create (and even approve) the loan and still fail to disburse it. That is a
        // failed disbursement: the money has not moved, so the case must not be recorded as disbursed.
        // The loan id is kept on the failed attempt, and a retry resumes that same loan via its externalId.
        if (!booking.Disbursed)
            return await RecordAndSaveAsync(
                profile, request, booking.LoanId, null,
                $"Core Banking created the loan (id {booking.LoanId}) but did not disburse it (status: {booking.Status}). " +
                booking.NotDisbursedAdvice,
                ct, booking);

        var disbursedOn = await CoreBankingDisbursementDateAsync(booking.LoanId, ct);
        return await RecordAndSaveAsync(
            profile, request, booking.LoanId, booking.LoanAccountNumber, null, ct, booking, disbursedOn);
    }

    /// <summary>The disbursement date core banking holds for the loan, read back once it has been
    /// disbursed (CRMSQA#9): the date its interest and schedule run from, which need not be the day
    /// the officer pressed the button. The money has moved by now, so a failed read never fails the
    /// booking; the date is simply left blank.</summary>
    private async Task<DateOnly?> CoreBankingDisbursementDateAsync(long loanId, CancellationToken ct)
    {
        try
        {
            var loan = await _fineract.GetLoanDetailAsync(loanId, ct);
            return loan.IsSuccess && loan.Value.DisbursementDate is { } date
                ? DateOnly.FromDateTime(date)
                : null;
        }
        catch (Exception)
        {
            // Including a timeout: recording the booked loan matters more than its date.
            return null;
        }
    }

    /// <summary>The stable, unique reference core banking stores on the loan as its externalId. A case
    /// books one loan per review cycle, so the cycle number is part of the identity.</summary>
    private static string BuildExternalId(RhshfCreditProfile profile) =>
        $"{profile.Reference}-C{profile.CurrentCycleNumber}";

    private async Task<bool> AlreadyBookedAsync(RhshfCreditProfile profile, CancellationToken ct) =>
        profile.Disbursements.Any(d => d.CycleNumber == profile.CurrentCycleNumber && d.Status == RhshfDisbursementStatus.Booked)
        || await _bookings.FindBookedAsync(profile.Id, profile.CurrentCycleNumber, ct) is not null;

    /// <summary>
    /// The tenor and rate of the offer the FAC accepted for this cycle, checked against what the core
    /// banking product would book. Fails when there is no accepted offer, when the offer predates the
    /// CRMS recording its terms (nothing to hold the booking to), or when the two differ.
    /// </summary>
    private async Task<Result<(int TenorMonths, decimal AnnualRate)>> AcceptedOfferTermsAsync(
        RhshfCreditProfile profile, Services.RhshfProductTerms product, CancellationToken ct)
    {
        var offer = await _offerRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        if (offer is null || offer.Status != RhshfOfferStatus.Accepted)
            return Result.Failure<(int, decimal)>(
                "There is no accepted offer for this cycle, so there are no agreed terms to book. The loan has not been booked.");
        if (offer.TenorMonths is not { } offerTenor || offer.InterestRatePercent is not { } offerRate)
            return Result.Failure<(int, decimal)>(
                "The accepted offer was issued before the CRMS recorded an offer's rate and tenor, so the booking cannot be " +
                "checked against what the FAC agreed. The loan has not been booked. Issue a corrected offer for the FAC to accept.");

        if (offerTenor != product.TenorMonths || offerRate != product.AnnualRatePercent)
            return Result.Failure<(int, decimal)>(
                $"The FAC accepted {offerRate:0.##}% a year over {offerTenor} months, but the RH-SHF product in Core Banking " +
                $"now gives {product.AnnualRatePercent:0.##}% over {product.TenorMonths} months. The loan has not been booked. " +
                "Put the product back to the accepted terms, or issue a corrected offer for the FAC to accept.");

        return Result.Success((offerTenor, offerRate));
    }

    private async Task<ApplicationResult> RecordAndSaveAsync(
        RhshfCreditProfile profile, BookRhshfDisbursementCommand request,
        long? fineractLoanId, string? fineractLoanAccountNumber, string? failureReason, CancellationToken ct,
        FineractBookingResult? booking = null, DateOnly? coreBankingDisbursedOn = null)
    {
        // Never surface the core-banking vendor name to officers — sanitise raw service errors too.
        failureReason = Sanitize(failureReason);
        var status = failureReason is null ? RhshfDisbursementStatus.Booked : RhshfDisbursementStatus.Failed;
        var result = profile.RecordDisbursementAttempt(
            request.DisbursementOfficerId, profile.ApprovedAmount!.Value, status, fineractLoanId, fineractLoanAccountNumber, failureReason,
            coreBankingDisbursedOn);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        try
        {
            await _uow.SaveChangesAsync(ct);
        }
        catch (Exception) when (status == RhshfDisbursementStatus.Booked && !ct.IsCancellationRequested)
        {
            // Most likely another officer booked this cycle a moment earlier: core banking handed both
            // of us the same loan, and the unique index on booked rows refused this second record. Drop
            // the refused change so it is not retried by the next save, then look: if the other booking
            // is there, it is this officer's answer too. Anything else is a real failure.
            _uow.DiscardChanges();
            if (await _bookings.FindBookedAsync(profile.Id, profile.CurrentCycleNumber, ct) is not null)
                return ApplicationResult.Success();
            throw;
        }

        // After the case is saved, and separately: see IFacilityBookingRecorder.
        if (_facilities is not null && _origin is not null)
            await _facilities.RecordAsync(_origin, booking is not null
                ? FacilityBookingAttemptFactory.FromBooking(
                    booking, profile.ApprovedAmount!.Value, request.DisbursementOfficerId, _exposure, errorText: failureReason,
                    disbursedOn: coreBankingDisbursedOn)
                : FacilityBookingAttemptFactory.FromFailure(failureReason, request.DisbursementOfficerId, _exposure), ct);

        return status == RhshfDisbursementStatus.Booked
            ? ApplicationResult.Success()
            : ApplicationResult.Failure(failureReason!);
    }

    /// <summary>Replaces the core-banking vendor name with the neutral "Core Banking" in any message that
    /// could reach an officer (raw service errors can carry it).</summary>
    private static string? Sanitize(string? message) => message is null
        ? null
        : System.Text.RegularExpressions.Regex.Replace(message, "fineract", "Core Banking",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
