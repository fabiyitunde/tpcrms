using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using LA = CRMS.Domain.Aggregates.LoanApplication;
using OL = CRMS.Domain.Aggregates.OfferLetter;

namespace CRMS.Application.Servicing;

/// <summary>
/// How each track's case becomes a facility. The booking paths and the startup back-fill both build
/// through here, so a facility looks the same whichever of them created it.
/// </summary>
public static class FacilityOrigins
{
    public const string NampProgramme = "NAMP";

    /// <summary>The RH-SHF facility reference, which is also the externalId the loan carries in core
    /// banking. A case books one loan per review cycle, so the cycle is part of it.</summary>
    public static string RhshfReference(string caseReference, int cycle) => $"{caseReference}-C{cycle}";

    /// <param name="approvedAmount">The amount approved for that cycle: the case's ratified amount at
    /// booking, or the amount recorded on the disbursement for an older cycle.</param>
    /// <param name="offer">The offer for that cycle, when there is one.</param>
    public static CreditFacilityOrigin ForRhshf(
        RhshfCreditProfile profile, int cycle, decimal approvedAmount, RhshfOffer? offer, LoanProduct? product) => new(
        Track: FacilityTrack.Rhshf,
        SourceId: profile.Id,
        Cycle: cycle,
        FacilityReference: RhshfReference(profile.Reference, cycle),
        SourceReference: profile.Reference,
        BorrowerPartyName: profile.CompanyName,
        BorrowerPartyId: profile.FacId == Guid.Empty ? null : profile.FacId.ToString(),
        BorrowerType: FacilityBorrowerType.Fac,
        Programme: Blank(profile.ProgrammeCode),
        Season: Blank(profile.SessionCode),
        OfferId: offer?.Id,
        // The case counts offers across its life, not per cycle, so the count is only this cycle's
        // version while this is the current cycle.
        OfferVersion: offer is not null && cycle == profile.CurrentCycleNumber ? profile.OfferVersion : null,
        ProductId: product?.Id,
        CbsProductId: product?.FineractProductId,
        ProductCode: Blank(product?.Code),
        Currency: string.IsNullOrWhiteSpace(profile.Currency) ? "NGN" : profile.Currency,
        ApprovedAmount: approvedAmount,
        FacilityLimit: approvedAmount,
        RepaymentAccountNumber: Blank(profile.BoaAccountNumber),
        // BK-01, FR-004: the EOP total BOA approved is kept beside the offer, never in its place. Only the
        // current cycle's figure is the case's own.
        ApprovedEopAmount: cycle == profile.CurrentCycleNumber && profile.TotalEopValue > 0 ? profile.TotalEopValue : null,
        RequestedAmount: cycle == profile.CurrentCycleNumber && profile.TotalEopValue > 0 ? profile.TotalEopValue : null);

    /// <summary>
    /// NAMP keeps its offer on the application itself (generated at ratification), so the offer's id is the
    /// application's and its version is the number of times it was generated.
    /// </summary>
    public static CreditFacilityOrigin ForNamp(NampApplication app, LoanProduct? product)
    {
        var company = app.ApplicantCategory == NampApplicantCategory.AgroServiceCompany;
        var amount = app.LoanAmount ?? 0m;
        var offered = app.OfferGeneratedAt is not null;
        var versions = app.StatusHistory.Count(h => h.Status == nameof(NampApplicationStatus.OfferGenerated));
        return new CreditFacilityOrigin(
            Track: FacilityTrack.Namp,
            SourceId: app.Id,
            Cycle: CreditFacility.SingleCycle,
            FacilityReference: app.ApplicationNumber,
            SourceReference: app.ApplicationNumber,
            BorrowerPartyName: company ? app.CompanyName ?? app.ApplicantName : app.ApplicantName,
            BorrowerPartyId: null,
            BorrowerType: company ? FacilityBorrowerType.Corporate : FacilityBorrowerType.Individual,
            Programme: NampProgramme,
            Season: null,
            OfferId: offered ? app.Id : null,
            OfferVersion: offered ? Math.Max(1, versions) : null,
            ProductId: app.LoanProductId == Guid.Empty ? null : app.LoanProductId,
            CbsProductId: app.FineractProductId ?? product?.FineractProductId,
            ProductCode: Blank(product?.Code),
            Currency: "NGN",
            ApprovedAmount: amount,
            FacilityLimit: amount,
            RepaymentAccountNumber: Blank(app.BoaAccountNumber),
            RequestedAmount: amount > 0 ? amount : null);
    }

    /// <param name="offer">The offer letter the facility is booked on: the latest issued one. Its id and version
    /// are the facility's offer identity.</param>
    public static CreditFacilityOrigin ForCorporate(LA.LoanApplication app, LoanProduct? product, OL.OfferLetter? offer = null)
    {
        var amount = app.ApprovedAmount?.Amount ?? 0m;
        return new CreditFacilityOrigin(
            Track: FacilityTrack.Corporate,
            SourceId: app.Id,
            Cycle: CreditFacility.SingleCycle,
            FacilityReference: app.ApplicationNumber,
            SourceReference: app.ApplicationNumber,
            BorrowerPartyName: app.CustomerName,
            BorrowerPartyId: Blank(app.CustomerId),
            BorrowerType: app.Type == LoanApplicationType.Retail ? FacilityBorrowerType.Individual : FacilityBorrowerType.Corporate,
            Programme: null,
            Season: null,
            OfferId: offer?.Id,
            OfferVersion: offer?.Version,
            ProductId: app.LoanProductId == Guid.Empty ? null : app.LoanProductId,
            CbsProductId: product?.FineractProductId,
            ProductCode: Blank(app.ProductCode) ?? Blank(product?.Code),
            Currency: app.ApprovedAmount?.Currency ?? app.RequestedAmount?.Currency ?? "NGN",
            ApprovedAmount: amount,
            FacilityLimit: amount,
            RepaymentAccountNumber: Blank(app.AccountNumber),
            RequestedAmount: app.RequestedAmount?.Amount is > 0 ? app.RequestedAmount.Amount : null);
    }

    /// <summary>The offer letter a corporate booking stands on: the newest that was generated and not failed.</summary>
    public static OL.OfferLetter? CurrentCorporateOffer(IEnumerable<OL.OfferLetter> letters) =>
        letters.Where(l => l.Status is OL.OfferLetterStatus.Generated or OL.OfferLetterStatus.Archived)
            .OrderByDescending(l => l.Version).FirstOrDefault();

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
