using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// A collateral instrument (RSHSF_Programme_Details.docx S/N 16) — recorded by the Legal Officer as
/// part of Legal Clearance. Own aggregate root, own table, mirroring NampCollateral's "one flexible
/// entity, nullable fields per type" shape rather than the generic Collateral aggregate (hard-tied
/// to LoanApplicationId, not reusable). A case may carry more than one instrument (e.g. a Bank
/// Guarantee and a mortgage together), so this is append-only per cycle, not a singleton.
/// </summary>
public class RhshfCollateral : AggregateRoot
{
    public Guid RhshfCreditProfileId { get; private set; }
    public int CycleNumber { get; private set; }
    public RhshfCollateralType Type { get; private set; }
    public string? ReferenceNumber { get; private set; }
    public DateTime? IssuedDate { get; private set; }
    public DateTime? ExpiryDate { get; private set; }
    public Guid RecordedBy { get; private set; }
    public DateTime RecordedAt { get; private set; }
    public string? Notes { get; private set; }

    // ── Bank Guarantee ────────────────────────────────────────────────────
    public string? GuarantorBankName { get; private set; }
    public decimal? GuaranteeAmount { get; private set; }
    public bool? IsUnconditional { get; private set; }

    // ── NIRSAL CRG ────────────────────────────────────────────────────────
    public decimal? CrgCoveragePercentage { get; private set; }

    // ── Legal Mortgage ────────────────────────────────────────────────────
    public string? PropertyDescription { get; private set; }
    public decimal? PropertyValue { get; private set; }
    public string? TitleReferenceNumber { get; private set; }
    public string? RegistrationAuthority { get; private set; }

    // ── Valuation (Legal Mortgage) ────────────────────────────────────────
    // The figures the credit paper states for a mortgaged property: "Open Market ₦3.15B, Forced Sale
    // ₦2.205B, 80% = ₦1.764B". Recorded by an officer from the valuation report, never by the FAC,
    // and kept apart from PropertyValue, which is the FAC's own declared figure.
    public decimal? OpenMarketValue { get; private set; }
    public decimal? ForcedSaleValue { get; private set; }
    /// <summary>The share of the forced sale value the bank counts as security, e.g. 80.</summary>
    public decimal? AcceptedPercentOfForcedSale { get; private set; }
    public string? RegisteredOwnerName { get; private set; }
    /// <summary>Who the owner is to the FAC — a director, a shareholder, a third party.</summary>
    public string? RegisteredOwnerRelationship { get; private set; }
    public string? ValuerName { get; private set; }
    public DateTime? ValuationDate { get; private set; }
    public Guid? ValuationRecordedByUserId { get; private set; }
    public DateTime? ValuationRecordedAt { get; private set; }

    /// <summary>The forced sale value at the accepted percentage: the amount the bank counts.</summary>
    public decimal? AcceptedValue => ForcedSaleValue is { } fsv && AcceptedPercentOfForcedSale is { } pct
        ? Math.Round(fsv * pct / 100m, 2, MidpointRounding.AwayFromZero)
        : null;

    // ── Perfection ────────────────────────────────────────────────────────
    // Deliberately NOT settable at creation: whoever declares an instrument (the FAC on the profiling
    // form, or an officer) must not be able to assert that it is perfected. Only the Legal Officer
    // does that, at legal clearance, via AssertPerfection — and the committee now votes on the result,
    // so the assertion carries who made it and when.
    public RhshfCollateralPerfectionStatus? PerfectionStatus { get; private set; }
    public Guid? PerfectedByUserId { get; private set; }
    public DateTime? PerfectedAt { get; private set; }

    /// <summary>The Legal Officer's own note on THIS instrument — what they sighted, what they could
    /// not, any caveat. Kept separate from Notes, which belongs to the FAC that declared the
    /// instrument: an officer must never overwrite what the applicant said.</summary>
    public string? PerfectionNote { get; private set; }

    private readonly List<RhshfCollateralDocument> _documents = [];
    public IReadOnlyCollection<RhshfCollateralDocument> Documents => _documents.AsReadOnly();

    protected RhshfCollateral() { }

    public static Result<RhshfCollateral> Create(
        Guid rhshfCreditProfileId, int cycleNumber, RhshfCollateralType type, Guid recordedBy, string? notes,
        string? referenceNumber, DateTime? issuedDate, DateTime? expiryDate,
        string? guarantorBankName, decimal? guaranteeAmount, bool? isUnconditional,
        decimal? crgCoveragePercentage,
        string? propertyDescription, decimal? propertyValue, string? titleReferenceNumber,
        string? registrationAuthority)
    {
        if (recordedBy == Guid.Empty)
            return Result.Failure<RhshfCollateral>("recordedBy is required.");

        switch (type)
        {
            case RhshfCollateralType.BankGuarantee when string.IsNullOrWhiteSpace(guarantorBankName) || guaranteeAmount is null or <= 0:
                return Result.Failure<RhshfCollateral>("A Bank Guarantee requires a guarantor bank name and a positive guarantee amount.");
            case RhshfCollateralType.NirsalCrg when crgCoveragePercentage is null or <= 0:
                return Result.Failure<RhshfCollateral>("A NIRSAL CRG requires a positive coverage percentage.");
            case RhshfCollateralType.LegalMortgage when string.IsNullOrWhiteSpace(propertyDescription) || propertyValue is null or <= 0:
                return Result.Failure<RhshfCollateral>("A Legal Mortgage requires a property description and a positive property value.");
        }

        return Result.Success(new RhshfCollateral
        {
            RhshfCreditProfileId = rhshfCreditProfileId,
            CycleNumber = cycleNumber,
            Type = type,
            ReferenceNumber = referenceNumber,
            IssuedDate = issuedDate,
            ExpiryDate = expiryDate,
            RecordedBy = recordedBy,
            RecordedAt = DateTime.UtcNow,
            Notes = notes,
            GuarantorBankName = guarantorBankName,
            GuaranteeAmount = guaranteeAmount,
            IsUnconditional = isUnconditional,
            CrgCoveragePercentage = crgCoveragePercentage,
            PropertyDescription = propertyDescription,
            PropertyValue = propertyValue,
            TitleReferenceNumber = titleReferenceNumber,
            RegistrationAuthority = registrationAuthority,
        });
    }

    /// <summary>
    /// This instrument as declared, with its documents, for a new review cycle — used when the portal
    /// amends the case's EOPs and the review starts again (CRMSQA#3). The security has not changed, so
    /// nobody re-declares it. Perfection is not carried: Legal asserts it afresh in the new cycle, as
    /// the committee votes on that cycle's legal view.
    /// </summary>
    public RhshfCollateral CopyToCycle(int cycleNumber)
    {
        var copy = new RhshfCollateral
        {
            RhshfCreditProfileId = RhshfCreditProfileId,
            CycleNumber = cycleNumber,
            Type = Type,
            ReferenceNumber = ReferenceNumber,
            IssuedDate = IssuedDate,
            ExpiryDate = ExpiryDate,
            RecordedBy = RecordedBy,
            RecordedAt = RecordedAt,
            Notes = Notes,
            GuarantorBankName = GuarantorBankName,
            GuaranteeAmount = GuaranteeAmount,
            IsUnconditional = IsUnconditional,
            CrgCoveragePercentage = CrgCoveragePercentage,
            PropertyDescription = PropertyDescription,
            PropertyValue = PropertyValue,
            TitleReferenceNumber = TitleReferenceNumber,
            RegistrationAuthority = RegistrationAuthority,
            // The valuation describes the property, not the cycle's review, so it carries over.
            OpenMarketValue = OpenMarketValue,
            ForcedSaleValue = ForcedSaleValue,
            AcceptedPercentOfForcedSale = AcceptedPercentOfForcedSale,
            RegisteredOwnerName = RegisteredOwnerName,
            RegisteredOwnerRelationship = RegisteredOwnerRelationship,
            ValuerName = ValuerName,
            ValuationDate = ValuationDate,
            ValuationRecordedByUserId = ValuationRecordedByUserId,
            ValuationRecordedAt = ValuationRecordedAt,
        };
        foreach (var document in _documents)
            copy.AddDocument(document.FileName, document.ContentType, document.StoragePath, document.SizeBytes);
        return copy;
    }

    public RhshfCollateralDocument AddDocument(string fileName, string contentType, string storagePath, long sizeBytes)
    {
        var document = new RhshfCollateralDocument(Id, fileName, contentType, storagePath, sizeBytes);
        _documents.Add(document);
        return document;
    }

    /// <summary>
    /// The valuation of a mortgaged property, from the valuer's report. Recording it again replaces
    /// the previous figures; who recorded it and when move with them.
    /// </summary>
    public Result RecordValuation(
        Guid recordedByUserId, decimal openMarketValue, decimal forcedSaleValue, decimal acceptedPercentOfForcedSale,
        string registeredOwnerName, string? registeredOwnerRelationship, string? valuerName, DateTime? valuationDate)
    {
        if (recordedByUserId == Guid.Empty)
            return Result.Failure("The recording officer is required.");
        if (Type != RhshfCollateralType.LegalMortgage)
            return Result.Failure("Only a legal mortgage carries a property valuation.");
        if (openMarketValue <= 0 || forcedSaleValue <= 0)
            return Result.Failure("The open market value and the forced sale value must both be greater than zero.");
        if (forcedSaleValue > openMarketValue)
            return Result.Failure("The forced sale value cannot be more than the open market value.");
        if (acceptedPercentOfForcedSale is <= 0 or > 100)
            return Result.Failure("The accepted percentage of the forced sale value must be more than 0 and at most 100.");
        if (string.IsNullOrWhiteSpace(registeredOwnerName))
            return Result.Failure("The registered owner of the property is required.");
        if (valuationDate is { } date && date.Date > DateTime.UtcNow.Date)
            return Result.Failure("The valuation date cannot be in the future.");

        OpenMarketValue = openMarketValue;
        ForcedSaleValue = forcedSaleValue;
        AcceptedPercentOfForcedSale = acceptedPercentOfForcedSale;
        RegisteredOwnerName = registeredOwnerName.Trim();
        RegisteredOwnerRelationship = string.IsNullOrWhiteSpace(registeredOwnerRelationship) ? null : registeredOwnerRelationship.Trim();
        ValuerName = string.IsNullOrWhiteSpace(valuerName) ? null : valuerName.Trim();
        ValuationDate = valuationDate;
        ValuationRecordedByUserId = recordedByUserId;
        ValuationRecordedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>
    /// The Legal Officer's assertion about this instrument, made at legal clearance before the case is
    /// circulated for voting. Perfected means Legal has sighted the instrument and (for a mortgage)
    /// the charge is registered — so it requires the evidence to actually be attached; a title
    /// reference and registration authority established during perfection can be recorded with it.
    /// Pending walks the assertion back and clears its audit trail.
    /// </summary>
    public Result AssertPerfection(
        Guid legalOfficerId, RhshfCollateralPerfectionStatus status,
        string? titleReferenceNumber = null, string? registrationAuthority = null, string? perfectionNote = null)
    {
        if (legalOfficerId == Guid.Empty)
            return Result.Failure("The asserting Legal Officer is required.");

        if (status == RhshfCollateralPerfectionStatus.Perfected && _documents.Count == 0)
            return Result.Failure(
                "This instrument has no document attached — the evidence must be on file before it can be marked perfected.");

        if (!string.IsNullOrWhiteSpace(titleReferenceNumber))
            TitleReferenceNumber = titleReferenceNumber;
        if (!string.IsNullOrWhiteSpace(registrationAuthority))
            RegistrationAuthority = registrationAuthority;
        if (!string.IsNullOrWhiteSpace(perfectionNote))
            PerfectionNote = perfectionNote;

        PerfectionStatus = status;
        if (status == RhshfCollateralPerfectionStatus.Perfected)
        {
            PerfectedByUserId = legalOfficerId;
            PerfectedAt = DateTime.UtcNow;
        }
        else
        {
            PerfectedByUserId = null;
            PerfectedAt = null;
        }

        return Result.Success();
    }
}
