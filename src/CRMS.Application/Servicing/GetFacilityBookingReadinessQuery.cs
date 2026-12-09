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
    // Shown, and gating, only while FacilityBookingReadinessGate is on (CRMS-LR-003 FR-001, BK-08, BK-09, BK-20, BK-29).
    public const string OfferCurrent = "OFFER_CURRENT";
    public const string SecurityVerified = "SECURITY_VERIFIED";
    public const string ProgrammeAndBorrower = "PROGRAMME_AND_BORROWER";
    public const string WithinAuthority = "WITHIN_AUTHORITY";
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
/// While FacilityBookingReadinessGate is on, four more conditions are reported (the offer is the current one
/// and was not withdrawn or superseded, the security is verified, the programme and borrower match the
/// facility, the amount is within the authority) and every booking path refuses to book while any condition
/// other than "not already booked" fails (<see cref="FacilityBookingGate"/>). Off, this only reports.
/// </para>
/// </summary>
/// <param name="Amount">The amount about to be booked, checked against the authority; the approved amount when null.</param>
public record GetFacilityBookingReadinessQuery(FacilityTrack Track, Guid SourceId, decimal? Amount = null)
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
    private readonly IFinancialSwitches? _switches;
    private readonly Programmes.IProgrammeAdapterRegistry? _programmes;

    // Per call: the handler is scoped and a Blazor circuit reuses it.
    private bool _extended;
    private decimal? _amount;

    public GetFacilityBookingReadinessHandler(
        IRhshfCreditProfileRepository rhshf, IRhshfOfferRepository rhshfOffers, INampApplicationRepository namp,
        ILoanApplicationRepository corporate, ILoanProductRepository products, ICreditFacilityRepository facilities,
        IFinancialSwitches? switches = null, Programmes.IProgrammeAdapterRegistry? programmes = null)
    {
        _programmes = programmes;
        _rhshf = rhshf;
        _rhshfOffers = rhshfOffers;
        _namp = namp;
        _corporate = corporate;
        _products = products;
        _facilities = facilities;
        _switches = switches;
    }

    public async Task<ApplicationResult<FacilityBookingReadinessDto>> Handle(GetFacilityBookingReadinessQuery request, CancellationToken ct = default)
    {
        _amount = request.Amount;
        _extended = _switches is not null && await _switches.SwitchedOnAsync(FinancialSwitchNames.FacilityBookingReadinessGate, ct);
        return request.Track switch
        {
            FacilityTrack.Rhshf => await RhshfAsync(request.SourceId, ct),
            FacilityTrack.Namp => await NampAsync(request.SourceId, ct),
            FacilityTrack.Corporate => await CorporateAsync(request.SourceId, ct),
            _ => await ProgrammeAsync(request.Track, request.SourceId, ct),
        };
    }

    /// <summary>A programme track (CRMS-LR-019): its adapter reports the same conditions from its programme mapping.</summary>
    private async Task<ApplicationResult<FacilityBookingReadinessDto>> ProgrammeAsync(FacilityTrack track, Guid sourceId, CancellationToken ct)
    {
        if (_programmes?.ForTrack(track) is not { } adapter)
            return ApplicationResult<FacilityBookingReadinessDto>.Failure("Unknown loan track.");
        var r = await adapter.ReadinessAsync(sourceId, _amount, _extended, ct);
        return r.IsSuccess
            ? ApplicationResult<FacilityBookingReadinessDto>.Success(r.Value)
            : ApplicationResult<FacilityBookingReadinessDto>.Failure(r.Error);
    }

    /// <summary>The amount checked against the authority: the one about to be booked, else the approved amount.</summary>
    private FacilityReadinessConditionDto Authority(decimal? approved, string currency, decimal? eop = null)
    {
        var amount = _amount ?? approved ?? 0m;
        var within = approved is > 0 && amount > 0 && amount <= approved && (eop is null || approved <= eop);
        string? detail = approved is not > 0 ? "No approved amount."
            : amount > approved ? $"{currency} {amount:N2} is above the approved {currency} {approved:N2}."
            : eop is { } e && approved > e ? $"The approved {currency} {approved:N2} is above the approved EOP total of {currency} {e:N2}."
            : $"{currency} {amount:N2} of {currency} {approved:N2} approved.";
        return new(ReadinessConditions.WithinAuthority, "The amount is within the approved authority", within, detail);
    }

    /// <summary>BK-20: a facility already recorded for the case must name the same borrower and programme.</summary>
    private static FacilityReadinessConditionDto Identity(CreditFacility? facility, string? borrowerId, string borrowerName, string? programme,
        bool identified)
    {
        if (!identified)
            return new(ReadinessConditions.ProgrammeAndBorrower, "The borrower and programme are correct", false, "The borrower or programme is not set on the case.");
        if (facility is null)
            return new(ReadinessConditions.ProgrammeAndBorrower, "The borrower and programme are correct", true, null);
        var sameBorrower = borrowerId is not null && facility.BorrowerPartyId is not null
            ? string.Equals(facility.BorrowerPartyId, borrowerId, StringComparison.OrdinalIgnoreCase)
            : string.Equals(facility.BorrowerPartyName.Trim(), borrowerName.Trim(), StringComparison.OrdinalIgnoreCase);
        var sameProgramme = string.Equals((facility.Programme ?? "").Trim(), (programme ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        return new(ReadinessConditions.ProgrammeAndBorrower, "The borrower and programme are correct", sameBorrower && sameProgramme,
            !sameBorrower ? $"The facility names {facility.BorrowerPartyName}, not the case's borrower."
            : !sameProgramme ? $"The facility is under programme {facility.Programme ?? "(none)"}, not {programme ?? "(none)"}." : null);
    }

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

        if (_extended)
        {
            // BK-08, BK-09: the offer booked on must be this cycle's current one, accepted, not superseded or
            // withdrawn, and the one the facility (if recorded) names.
            var current = offer is not null && offer.Status == RhshfOfferStatus.Accepted
                          && (facility?.OfferId is null || facility.OfferId == offer.Id)
                          && (facility?.OfferVersion is null || facility.OfferVersion == profile.OfferVersion);
            conditions.Add(new(ReadinessConditions.OfferCurrent, "The offer is the current one, not withdrawn or superseded", current,
                offer is null ? "No offer for this cycle."
                : offer.Status != RhshfOfferStatus.Accepted ? $"The offer is {offer.Status}."
                : current ? $"Offer version {profile.OfferVersion}." : "The facility was recorded on a different offer or version."));
            // The security is settled before the committee votes; at booking every pre-deployment item, the
            // collateral review included, must be confirmed.
            conditions.Add(new(ReadinessConditions.SecurityVerified, "The security and guarantees are verified",
                ratified && pastPreDeployment && outstanding.Count == 0,
                outstanding.Count > 0 ? "Still to confirm: " + string.Join(", ", outstanding) + "." : null));
            var facId = profile.FacId == Guid.Empty ? null : profile.FacId.ToString();
            conditions.Add(Identity(facility, facId, profile.CompanyName, profile.ProgrammeCode,
                facId is not null && !string.IsNullOrWhiteSpace(profile.ProgrammeCode)));
            conditions.Add(Authority(profile.ApprovedAmount, profile.Currency, profile.TotalEopValue > 0 ? profile.TotalEopValue : null));
        }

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

        if (_extended)
        {
            // A lapsed (withdrawn) offer cannot be booked; nor one regenerated after it was accepted.
            var current = app.OfferAcceptedAt is { } accepted && app.OfferLapsedAt is null
                          && (app.OfferGeneratedAt is null || app.OfferGeneratedAt <= accepted);
            conditions.Add(new(ReadinessConditions.OfferCurrent, "The offer is the current one, not withdrawn or superseded", current,
                app.OfferLapsedAt is not null ? "The offer lapsed."
                : app.OfferAcceptedAt is null ? "The offer has not been accepted."
                : current ? null : "The offer was issued again after it was accepted; the new one must be accepted."));
            conditions.Add(new(ReadinessConditions.SecurityVerified, "The security and guarantees are verified", pastVerification,
                pastVerification ? null : "Pre-deployment verification is not complete."));
            conditions.Add(Identity(facility, null, FacilityOrigins.ForNamp(app, null).BorrowerPartyName, FacilityOrigins.NampProgramme,
                app.FineractClientId is not null));
            conditions.Add(Authority(app.LoanAmount, "NGN"));
        }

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

        if (_extended)
        {
            // An offer issued again after acceptance is an amendment the customer has not accepted yet (BK-08).
            var current = app.OfferAcceptedAt is { } accepted && (app.OfferIssuedAt is null || app.OfferIssuedAt <= accepted);
            conditions.Add(new(ReadinessConditions.OfferCurrent, "The offer is the current one, not withdrawn or superseded", current,
                app.OfferAcceptedAt is null ? "The offer has not been accepted."
                : current ? null : "The offer was issued again after it was accepted; the new one must be accepted."));
            // Security perfection comes before the disbursement stage; nothing that blocks disbursement may be open.
            var perfected = blocking.Count == 0 && app.Status is LoanApplicationStatus.Disbursement or LoanApplicationStatus.Disbursed;
            conditions.Add(new(ReadinessConditions.SecurityVerified, "The security and guarantees are verified", perfected,
                perfected ? null : blocking.Count > 0 ? "Still outstanding: " + string.Join(", ", blocking) + "." : "Security perfection is not complete."));
            conditions.Add(Identity(facility, string.IsNullOrWhiteSpace(app.CustomerId) ? null : app.CustomerId, app.CustomerName, null,
                !string.IsNullOrWhiteSpace(app.CustomerId) || !string.IsNullOrWhiteSpace(app.CustomerName)));
            conditions.Add(Authority(app.ApprovedAmount?.Amount, app.ApprovedAmount?.Currency ?? "NGN"));
        }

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
