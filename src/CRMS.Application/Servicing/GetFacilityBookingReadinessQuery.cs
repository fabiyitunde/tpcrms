using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

public static class ReadinessConditions
{
    public const string DecisionApproved = "DECISION_APPROVED";
    public const string OfferAccepted = "OFFER_ACCEPTED";
    public const string ConditionsMet = "CONDITIONS_MET";
    public const string BorrowerVerified = "BORROWER_VERIFIED";
    public const string ProductValid = "PRODUCT_VALID";
    public const string AmountAndCurrency = "AMOUNT_AND_CURRENCY";
    public const string NoHold = "NO_HOLD";
    public const string NotAlreadyBooked = "NOT_ALREADY_BOOKED";
}

public record FacilityReadinessConditionDto(string Code, string Description, bool Passed, string? Detail);

public record FacilityBookingReadinessDto(
    FacilityTrack Track,
    Guid SourceId,
    string SourceReference,
    int Cycle,
    string FacilityReference,
    bool Ready,
    IReadOnlyList<FacilityReadinessConditionDto> Conditions);

/// <summary>
/// Whether a case may be booked, condition by condition (CRMS-LR-003 FR-001), from what the CRMS holds.
/// Read-only and asks core banking nothing: the product's live terms are still checked at booking.
/// Every condition is reported, passed or not, so an officer sees all that is outstanding at once.
/// <para>
/// This reports; it does not yet gate. The booking paths keep their own checks until the bank settles
/// who authorises a booking (decision BD-02).
/// </para>
/// </summary>
public record GetFacilityBookingReadinessQuery(FacilityTrack Track, Guid SourceId)
    : IRequest<ApplicationResult<FacilityBookingReadinessDto>>;

public class GetFacilityBookingReadinessHandler
    : IRequestHandler<GetFacilityBookingReadinessQuery, ApplicationResult<FacilityBookingReadinessDto>>
{
    private readonly IRhshfCreditProfileRepository _rhshf;
    private readonly IRhshfOfferRepository _rhshfOffers;
    private readonly INampApplicationRepository _namp;
    private readonly ILoanApplicationRepository _corporate;
    private readonly ILoanProductRepository _products;
    private readonly ICreditFacilityRepository _facilities;

    public GetFacilityBookingReadinessHandler(
        IRhshfCreditProfileRepository rhshf, IRhshfOfferRepository rhshfOffers, INampApplicationRepository namp,
        ILoanApplicationRepository corporate, ILoanProductRepository products, ICreditFacilityRepository facilities)
    {
        _rhshf = rhshf;
        _rhshfOffers = rhshfOffers;
        _namp = namp;
        _corporate = corporate;
        _products = products;
        _facilities = facilities;
    }

    public Task<ApplicationResult<FacilityBookingReadinessDto>> Handle(GetFacilityBookingReadinessQuery request, CancellationToken ct = default) =>
        request.Track switch
        {
            FacilityTrack.Rhshf => RhshfAsync(request.SourceId, ct),
            FacilityTrack.Namp => NampAsync(request.SourceId, ct),
            FacilityTrack.Corporate => CorporateAsync(request.SourceId, ct),
            _ => Task.FromResult(ApplicationResult<FacilityBookingReadinessDto>.Failure("Unknown loan track.")),
        };

    private async Task<ApplicationResult<FacilityBookingReadinessDto>> RhshfAsync(Guid id, CancellationToken ct)
    {
        var profile = await _rhshf.GetByIdAsync(id, ct);
        if (profile is null)
            return ApplicationResult<FacilityBookingReadinessDto>.Failure("Case not found.");

        var cycle = profile.CurrentCycleNumber;
        var offer = await _rhshfOffers.GetByProfileAndCycleAsync(profile.Id, cycle, ct);
        var product = await _products.GetActiveRhshfProductAsync(ct);
        var facility = await _facilities.GetBySourceAsync(FacilityTrack.Rhshf, profile.Id, cycle, ct);

        var ratified = profile.Ratifications.Any(r => r.CycleNumber == cycle && r.Outcome == RhshfRatificationOutcome.Ratified);
        var outstanding = profile.PreDeploymentChecklist
            .Where(i => i.CycleNumber == cycle && i.IsMandatory && i.IsConfirmed != true)
            .Select(i => i.Title)
            .ToList();
        var pastPreDeployment = profile.InternalStage is RhshfInternalStage.Disbursement or RhshfInternalStage.Active
            or RhshfInternalStage.Closed or RhshfInternalStage.Completed;
        var bookedOnCase = profile.Disbursements.Any(d => d.CycleNumber == cycle && d.Status == RhshfDisbursementStatus.Booked);

        var conditions = new List<FacilityReadinessConditionDto>
        {
            new(ReadinessConditions.DecisionApproved, "The credit decision is approved", ratified && profile.ApprovedAmount > 0,
                ratified ? null : "This cycle has not been ratified."),
            new(ReadinessConditions.OfferAccepted, "The current offer is accepted", offer?.Status == RhshfOfferStatus.Accepted,
                offer is null ? "No offer has been issued for this cycle." : $"The offer is {offer.Status}."),
            new(ReadinessConditions.ConditionsMet, "Conditions precedent are met", pastPreDeployment && outstanding.Count == 0,
                outstanding.Count > 0 ? "Still to confirm: " + string.Join(", ", outstanding) + "."
                : pastPreDeployment ? null : "Pre-deployment verification is not complete."),
            new(ReadinessConditions.BorrowerVerified, "The borrower is identified",
                !string.IsNullOrWhiteSpace(profile.BoaAccountNumber) && !string.IsNullOrWhiteSpace(profile.RcNumber),
                profile.CacFetchedAt is null ? "No CAC record is held for the company." : null),
            new(ReadinessConditions.ProductValid, "A loan product linked to core banking is configured",
                product?.FineractProductId is > 0,
                product is null ? "No active RH-SHF loan product." : product.FineractProductId is > 0 ? null : "The RH-SHF product is not linked to core banking."),
            new(ReadinessConditions.AmountAndCurrency, "The approved amount and currency are set",
                profile.ApprovedAmount > 0 && !string.IsNullOrWhiteSpace(profile.Currency),
                profile.ApprovedAmount is > 0 ? $"{profile.Currency} {profile.ApprovedAmount:N2}" : "No approved amount."),
            new(ReadinessConditions.NoHold, "The case is at disbursement with nothing holding it",
                profile.Status == RhshfCaseStatus.UnderReview && profile.InternalStage == RhshfInternalStage.Disbursement,
                $"Status {profile.Status}, stage {profile.InternalStage?.ToString() ?? "none"}."),
            NotBooked(facility, bookedOnCase),
        };

        return Build(FacilityTrack.Rhshf, profile.Id, profile.Reference, cycle,
            FacilityOrigins.RhshfReference(profile.Reference, cycle), conditions);
    }

    private async Task<ApplicationResult<FacilityBookingReadinessDto>> NampAsync(Guid id, CancellationToken ct)
    {
        var app = await _namp.GetByIdWithDetailsAsync(id, ct);
        if (app is null)
            return ApplicationResult<FacilityBookingReadinessDto>.Failure("NAMP application not found.");

        var productId = app.FineractProductId ?? 0;
        if (productId <= 0)
            productId = (await _products.GetByIdAsync(app.LoanProductId, ct))?.FineractProductId ?? 0;
        var facility = await _facilities.GetBySourceAsync(FacilityTrack.Namp, app.Id, CreditFacility.SingleCycle, ct);
        var pastVerification = app.Status is NampApplicationStatus.Deployment or NampApplicationStatus.Active or NampApplicationStatus.Closed;

        var conditions = new List<FacilityReadinessConditionDto>
        {
            new(ReadinessConditions.DecisionApproved, "The credit decision is approved", app.RatifiedAt is not null,
                app.RatifiedAt is null ? "The committee decision has not been ratified." : null),
            new(ReadinessConditions.OfferAccepted, "The offer is accepted", app.OfferAcceptedAt is not null,
                app.OfferAcceptedAt is null ? "The applicant has not accepted the offer." : null),
            new(ReadinessConditions.ConditionsMet, "Pre-deployment conditions are met", pastVerification,
                pastVerification ? null : "Pre-deployment verification is not complete."),
            new(ReadinessConditions.BorrowerVerified, "The borrower is identified in core banking",
                app.FineractClientId is not null && !string.IsNullOrWhiteSpace(app.BoaAccountNumber),
                app.FineractClientId is null ? "The core banking customer has not been resolved from the BOA account." : null),
            new(ReadinessConditions.ProductValid, "A loan product linked to core banking is configured", productId > 0,
                productId > 0 ? null : "The loan product is not linked to core banking."),
            new(ReadinessConditions.AmountAndCurrency, "The amount, rate and tenor are set",
                app.LoanAmount > 0 && app.ApprovedInterestRate is not null && app.RequestedTenorMonths > 0,
                app.LoanAmount is > 0 ? $"NGN {app.LoanAmount:N2}" : "No loan amount."),
            new(ReadinessConditions.NoHold, "The application is at deployment with nothing holding it",
                app.Status == NampApplicationStatus.Deployment, $"Status {app.Status}."),
            NotBooked(facility, app.FineractDisbursedOn is not null),
        };

        return Build(FacilityTrack.Namp, app.Id, app.ApplicationNumber, CreditFacility.SingleCycle, app.ApplicationNumber, conditions);
    }

    private async Task<ApplicationResult<FacilityBookingReadinessDto>> CorporateAsync(Guid id, CancellationToken ct)
    {
        var app = await _corporate.GetByIdWithChecklistAsync(id, ct);
        if (app is null)
            return ApplicationResult<FacilityBookingReadinessDto>.Failure("Loan application not found.");

        var product = await _products.GetByIdAsync(app.LoanProductId, ct);
        var facility = await _facilities.GetBySourceAsync(FacilityTrack.Corporate, app.Id, CreditFacility.SingleCycle, ct);
        var blocking = app.ChecklistItems.Where(i => i.BlocksDisbursement).Select(i => i.ItemName).ToList();
        var approved = app.ApprovedAmount is { Amount: > 0 } && app.ApprovedTenorMonths > 0 && app.ApprovedInterestRate is not null;

        var conditions = new List<FacilityReadinessConditionDto>
        {
            new(ReadinessConditions.DecisionApproved, "The credit decision is approved", approved,
                approved ? null : "The approved amount, tenor or rate is not set."),
            new(ReadinessConditions.OfferAccepted, "The offer is accepted", app.OfferAcceptedAt is not null,
                app.OfferAcceptedAt is null ? "The customer has not accepted the offer." : null),
            new(ReadinessConditions.ConditionsMet, "Conditions precedent are met", blocking.Count == 0,
                blocking.Count == 0 ? null : "Still outstanding: " + string.Join(", ", blocking) + "."),
            new(ReadinessConditions.BorrowerVerified, "The borrower's account is known",
                !string.IsNullOrWhiteSpace(app.AccountNumber), null),
            new(ReadinessConditions.ProductValid, "The loan product is linked to core banking", product?.FineractProductId is > 0,
                product is null ? "The loan product was not found." : product.FineractProductId is > 0 ? null : "The loan product is not linked to core banking."),
            new(ReadinessConditions.AmountAndCurrency, "The approved amount and currency are set",
                app.ApprovedAmount is { Amount: > 0 } && !string.IsNullOrWhiteSpace(app.ApprovedAmount.Currency),
                app.ApprovedAmount is { } m ? $"{m.Currency} {m.Amount:N2}" : "No approved amount."),
            new(ReadinessConditions.NoHold, "The application is at disbursement with nothing holding it",
                app.Status == LoanApplicationStatus.Disbursement, $"Status {app.Status}."),
            NotBooked(facility, app.DisbursedAt is not null),
        };

        return Build(FacilityTrack.Corporate, app.Id, app.ApplicationNumber, CreditFacility.SingleCycle, app.ApplicationNumber, conditions);
    }

    /// <summary>A facility waiting on core banking (pending, unconfirmed, created but not disbursed) is
    /// not booked: booking again resumes that same loan. Only a loan that disbursed counts.</summary>
    private static FacilityReadinessConditionDto NotBooked(CreditFacility? facility, bool disbursedOnCase)
    {
        var booked = disbursedOnCase || facility?.IsLive == true;
        string? detail = booked
            ? facility?.CbsLoanAccountNumber is { } account ? $"Already booked as loan {account}." : "Already booked."
            : facility is null ? null
            : facility.CbsLoanId is { } loanId ? $"Core banking holds loan {loanId} for this case ({facility.Status}); booking resumes it."
            : $"An earlier attempt ended {facility.Status}.";
        return new FacilityReadinessConditionDto(ReadinessConditions.NotAlreadyBooked, "The loan has not already been booked", !booked, detail);
    }

    private static ApplicationResult<FacilityBookingReadinessDto> Build(
        FacilityTrack track, Guid sourceId, string sourceReference, int cycle, string facilityReference,
        IReadOnlyList<FacilityReadinessConditionDto> conditions) =>
        ApplicationResult<FacilityBookingReadinessDto>.Success(new FacilityBookingReadinessDto(
            track, sourceId, sourceReference, cycle, facilityReference, conditions.All(c => c.Passed), conditions));
}
