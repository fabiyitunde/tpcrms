using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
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
/// </summary>
public record BookRhshfDisbursementCommand(string Reference, Guid DisbursementOfficerId) : IRequest<ApplicationResult>;

public class BookRhshfDisbursementHandler : IRequestHandler<BookRhshfDisbursementCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly ILoanProductRepository _productRepo;
    private readonly IFineractDirectService _fineract;
    private readonly IUnitOfWork _uow;
    private readonly IFacilityBookingRecorder? _facilities;
    private readonly IRhshfOfferRepository? _offers;

    // The facility record is kept beside the booking, never instead of it; without a recorder (older
    // tests) the booking runs exactly as it always has.
    private CreditFacilityOrigin? _origin;
    private FacilityExposureResult? _exposure;

    public BookRhshfDisbursementHandler(
        IRhshfCreditProfileRepository repo, ILoanProductRepository productRepo, IFineractDirectService fineract, IUnitOfWork uow,
        IFacilityBookingRecorder? facilities = null, IRhshfOfferRepository? offers = null)
    {
        _repo = repo;
        _productRepo = productRepo;
        _fineract = fineract;
        _uow = uow;
        _facilities = facilities;
        _offers = offers;
    }

    public async Task<ApplicationResult> Handle(BookRhshfDisbursementCommand request, CancellationToken ct = default)
    {
        // The handler is scoped, so a Blazor circuit reuses it: nothing may carry over from the last call.
        _origin = null;
        _exposure = null;

        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");
        if (profile.InternalStage != RhshfInternalStage.Disbursement)
            return ApplicationResult.Failure("Case is not at the disbursement stage.");
        if (profile.ApprovedAmount is null or <= 0)
            return ApplicationResult.Failure("This case has no ratified approved amount to disburse.");

        var product = await _productRepo.GetActiveRhshfProductAsync(ct);
        if (product?.FineractProductId is null || product.FineractProductId <= 0)
            return ApplicationResult.Failure(
                "No active RH-SHF loan product with a linked Core Banking product is configured. Contact an administrator.");

        if (_facilities is not null)
        {
            var offer = _offers is null ? null : await _offers.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
            _origin = FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, profile.ApprovedAmount.Value, offer, product);
        }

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
        var terms = Services.RhshfProductTermsResolver.Build(fineractProduct);
        if (terms.IsFailure)
            return ApplicationResult.Failure(terms.Error);

        var bookingRequest = new FineractLoanBookingRequest(
            ClientId: accountResult.Value.ClientId,
            ProductId: product.FineractProductId.Value,
            Principal: profile.ApprovedAmount.Value,
            // In months; booking splits it by the product's repayment interval (9 months, one payment).
            TenorMonths: terms.Value.TenorMonths,
            InterestRatePerAnnum: fineractProduct.AnnualInterestRate,
            ValueDate: DateTime.UtcNow,
            RepaymentAccountNumber: profile.BoaAccountNumber,
            DisburseToSavings: false,
            // One loan per cycle, so the case reference alone would collide on a second cycle.
            ExternalId: BuildExternalId(profile),
            // A product charge for something the EOP already finances (insurance, working capital,
            // tech services fee) is borrowed inside the loan; deducting it again would charge the FAC
            // twice. The offer letter leaves the same charges off, so the loan matches what was accepted.
            ExcludedChargeIds: Services.RhshfFinancedChargeMatcher.FinancedChargeIds(
                fineractProduct.ProductCharges, Services.RhshfFinancedChargeMatcher.FinancedBy(profile)));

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
            return await RecordAndSaveAsync(profile, request, null, null, $"Booking did not complete (status: {booking.Status}).", ct, booking);

        // Core banking can create (and even approve) the loan and still fail to disburse it. That is a
        // failed disbursement: the money has not moved, so the case must not be recorded as disbursed.
        // The loan id is kept on the failed attempt, and a retry resumes that same loan via its externalId.
        if (!booking.Disbursed)
            return await RecordAndSaveAsync(
                profile, request, booking.LoanId, null,
                $"Core Banking created the loan (id {booking.LoanId}) but did not disburse it (status: {booking.Status}). " +
                booking.NotDisbursedAdvice,
                ct, booking);

        return await RecordAndSaveAsync(
            profile, request, booking.LoanId, booking.LoanAccountNumber, null, ct, booking);
    }

    /// <summary>The stable, unique reference core banking stores on the loan as its externalId. A case
    /// books one loan per review cycle, so the cycle number is part of the identity.</summary>
    private static string BuildExternalId(RhshfCreditProfile profile) =>
        $"{profile.Reference}-C{profile.CurrentCycleNumber}";

    private async Task<ApplicationResult> RecordAndSaveAsync(
        RhshfCreditProfile profile, BookRhshfDisbursementCommand request,
        long? fineractLoanId, string? fineractLoanAccountNumber, string? failureReason, CancellationToken ct,
        FineractBookingResult? booking = null)
    {
        // Never surface the core-banking vendor name to officers — sanitise raw service errors too.
        failureReason = Sanitize(failureReason);
        var status = failureReason is null ? RhshfDisbursementStatus.Booked : RhshfDisbursementStatus.Failed;
        var result = profile.RecordDisbursementAttempt(
            request.DisbursementOfficerId, profile.ApprovedAmount!.Value, status, fineractLoanId, fineractLoanAccountNumber, failureReason);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);

        // After the case is saved, and separately: see IFacilityBookingRecorder.
        if (_facilities is not null && _origin is not null)
            await _facilities.RecordAsync(_origin, booking is not null
                ? FacilityBookingAttemptFactory.FromBooking(
                    booking, profile.ApprovedAmount!.Value, request.DisbursementOfficerId, _exposure, errorText: failureReason)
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
