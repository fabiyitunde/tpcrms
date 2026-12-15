using System.Text.Json;
using System.Text.Json.Serialization;
using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Application.Rhshf.DTOs;

/// <summary>Response shape for POST /v1/credit-profiles, matching brief §4.1 exactly.</summary>
public record SubmitConsolidatedEopResultDto(
    string Reference,
    string Token,
    string ProfilingUrl,
    DateTime TokenExpiresAt,
    string Status);

/// <summary>Response shape for POST /v1/credit-profiles/{reference}/token, matching brief §4.6.</summary>
public record RhshfTokenRefreshResultDto(string Token, DateTime TokenExpiresAt);

/// <summary>Internal result of verifying+consuming a profiling token — not part of the brief's wire
/// contract; consumed by Phase 3's Razor Pages front door, not the portal.</summary>
public record RhshfTokenVerificationResultDto(string Reference, string Status, string? CurrentStage);

/// <summary>
/// One EOP line on the wire from the portal.
/// <para>
/// Supplier, Product and UnitOfMeasurement are optional so the portal can begin sending them
/// independently of this deployment: a payload without them is accepted exactly as before. The
/// offer letter's implementation plan names the supplier per line where one is sent, and states the
/// quantity in the unit given rather than assuming kilogrammes — a line can be counted in bags or
/// visits.
/// </para>
/// </summary>
public record RhshfEopLineDto(
    string Commodity,
    decimal QuantityKg,
    decimal UnitPricePerKg,
    decimal LineValue,
    string? Supplier = null,
    string? Product = null,
    string? UnitOfMeasurement = null)
{
    /// <summary>Quantity with its unit — mirrors RhshfEopLine.QuantityDisplay, so the staff-side
    /// tables and the generated documents word it identically. Falls back to kilogrammes for lines
    /// recorded before the portal sent a unit.</summary>
    public string QuantityDisplay =>
        $"{QuantityKg:N0} {(string.IsNullOrWhiteSpace(UnitOfMeasurement) ? "kg" : UnitOfMeasurement.Trim())}";

    /// <summary>The product where one was sent, otherwise the commodity.</summary>
    public string ItemDescription =>
        string.IsNullOrWhiteSpace(Product) ? Commodity : Product.Trim();
}

public record RhshfProgrammeDto(string Code, string Name);

public record RhshfSessionDto(string Code, string Name);

public record RhshfFacContactDto(string? Email, string? Phone);

public record RhshfFacDto(
    Guid FacId,
    string CompanyName,
    string RcNumber,
    string? Tin,
    string BoaAccountNumber,
    RhshfFacContactDto? Contact,
    string? State,
    string? Lga);

/// <summary>Request shape for POST /v1/credit-profiles, matching brief §4.1 exactly.</summary>
public record SubmitConsolidatedEopRequest(
    Guid SubmissionId,
    RhshfProgrammeDto Programme,
    RhshfSessionDto Session,
    RhshfFacDto Fac,
    decimal TotalEopValue,
    string Currency,
    int? FarmerCount,
    List<RhshfEopLineDto>? EopLines,
    string CallbackUrl,
    Dictionary<string, string>? Metadata,
    /// <summary>
    /// The itemised financing breakdown (portal interface change, 14 Oct 2026). Optional: a
    /// submission without it behaves exactly as before, which is what lets the portal roll it out
    /// independently of this deployment.
    /// </summary>
    RhshfFinancingDto? Financing = null,
    /// <summary>
    /// The farmers behind the case, one entry per farmer per EOP (CRMSQA#4). Optional. Kept so the
    /// party-exposure lookup can find a farmer as a beneficiary of a FAC's facility; it changes no
    /// amount and no decision. Taken once: a repeat of the submission adds it to a case that has none,
    /// and never replaces one already held.
    /// </summary>
    List<RhshfScheduleFarmerDto>? FarmerSchedule = null,
    /// <summary>
    /// Set when this submission amends the EOPs of an existing case (CRMSQA#3): that case's
    /// reference. The submission carries its own new submissionId and every EOP of the case, changed
    /// ones with a higher revision. The case takes the amended breakdown and is reviewed again.
    /// </summary>
    string? AmendsReference = null,
    /// <summary>The portal's own count of the farmers the case finances, shown to staff as stated.</summary>
    int? FinancedFarmerCount = null,
    /// <summary>How FinancedFarmerCount was counted — "aggregate-sum" adds each EOP's farmers.</summary>
    string? FinancedFarmerCountBasis = null,
    /// <summary>Farmers counted once however many EOPs they are on. Null until the portal has it.</summary>
    int? DistinctFinancedFarmerCount = null)
{
    [JsonIgnore]
    public RhshfPortalFarmerCounts FarmerCounts =>
        new(FinancedFarmerCount, FinancedFarmerCountBasis, DistinctFinancedFarmerCount);
}

/// <summary>One farmer on the case's schedule. At least one identifier is required.</summary>
public record RhshfScheduleFarmerDto(
    Guid? EopId = null,
    /// <summary>The portal's own farmer id.</summary>
    string? FarmerRef = null,
    string? Bvn = null,
    string? Nin = null,
    string? Nuban = null);

/// <summary>
/// The approved EOP broken into the rows the offer letter prints, with the totals they reconcile to.
/// <para>
/// Every amount is used <b>exactly as sent</b>. The portal rounds unit prices of supplier-pack lines
/// down to the kobo, and rounds insurance and working capital per farmer before multiplying by the
/// farmer count, so recomputing from quantity × price or rate × base gives slightly different
/// figures. Two systems disagreeing by kobo on a document a borrower signs is the thing this whole
/// contract exists to prevent.
/// </para>
/// </summary>
public record RhshfFinancingDto(
    string? Currency = null,
    /// <summary>Every line of every approved EOP in the case, at input-item grain. This — not
    /// <c>eopLines</c>, which stays a crop-level summary with zero quantities — is what the offer
    /// letter's implementation plan is printed from.</summary>
    List<RhshfFinancingInputLineDto>? InputLines = null,
    /// <summary>The three programme charges financed inside the loan: insurance, working capital and
    /// the technology services fee. The appraisal and monitoring fees are deliberately not here —
    /// they are not financed, but configured on the core banking loan product and deducted at
    /// booking.</summary>
    List<RhshfFinancingChargeDto>? Charges = null,
    decimal? InputsTotal = null,
    decimal? PackagingExcessTotal = null,
    decimal? ChargesTotal = null,
    /// <summary>What BOA approved across the case's EOPs.</summary>
    decimal? ApprovedEopTotal = null,
    /// <summary>The amount to profile; equals the submission's TotalEopValue.</summary>
    decimal? LoanAmount = null,
    /// <summary>Approved but not financed under programme policy. Zero today, because the programme
    /// finances everything — but it exists, so the letter must never assume approved equals
    /// financed.</summary>
    decimal? ExcludedFromLoan = null,
    /// <summary>One summary per approved EOP. A case can carry several, each with its own farmer
    /// count and its own rates as they stood when it was approved.</summary>
    List<RhshfFinancingEopDto>? Eops = null);

public record RhshfFinancingInputLineDto(
    Guid? EopId = null,
    string? Crop = null,
    string? Item = null,
    string? Category = null,
    string? SpecificInput = null,
    string? Supplier = null,
    decimal? QuantityPerFarmer = null,
    string? Unit = null,
    decimal? UnitPrice = null,
    /// <summary>"perFarmer" — the amount is the per-farmer cost times the farmer count. "wholeEop" —
    /// a service priced for the whole EOP, not scaled by farmers.</summary>
    string? Basis = null,
    int? Farmers = null,
    /// <summary>The line's total for the whole EOP.</summary>
    decimal? Amount = null,
    /// <summary>What whole supplier packs cost beyond the per-farmer requirement — three bags bought
    /// where 2.4 are needed. Usually zero, and part of the amount financed when it is not.</summary>
    decimal? PackagingExcess = null,
    bool? InLoan = null,
    // ── Optional from the portal's Slice B (CRMSQA#3 items 1 and 2). Descriptive only: no amount is
    // computed or checked from them. The portal's frozen v1 contract (CRMSQA#3, 29 Oct) names some of
    // these differently from the earlier assessment the CRMS first read; both are accepted, v1 first.
    string? BaseUnit = null,
    decimal? PackSize = null,
    string? PackUnit = null,
    decimal? PackCount = null,
    decimal? PricePerPack = null,
    decimal? ProcurementQuantity = null,
    decimal? PackagingExcessQuantity = null,
    string? PriceVersionId = null,
    string? SupplierProductId = null,
    /// <summary>On a service line, the provider BOA approved for the EOP.</summary>
    RhshfServiceProviderDto? ServiceProvider = null,
    // v1 names.
    string? PackSizeUnit = null,
    decimal? NumberOfPacks = null,
    decimal? PackagingAdjustmentQuantity = null,
    /// <summary>The readable number of the price version (3), beside its id.</summary>
    int? PriceVersion = null,
    Guid? LineId = null,
    string? SupplierCatalogueReference = null,
    /// <summary>"ASSIGNED" or "UNASSIGNED" on a service line, null otherwise.</summary>
    string? ProviderStatus = null,
    /// <summary>The service input a service line delivers. Null until the portal's Slice 2; hashed in
    /// v2 as sent and never inferred.</summary>
    string? ServiceInputReference = null);

public record RhshfServiceProviderDto(
    string? ProviderId = null,
    string? RegisteredName = null,
    string? ServiceType = null,
    decimal? Rate = null,
    string? RateBasis = null,
    // v1 sends a number. Read as text either way: a number here used to fail the whole submission.
    [property: JsonConverter(typeof(StringOrNumberJsonConverter))] string? RateVersion = null,
    decimal? BillableQuantity = null,
    string? AssignmentId = null,
    // v1 names.
    /// <summary>The name on BOA's provider register. Not checked against CAC.</summary>
    string? LegalName = null,
    string? RegistrationReference = null,
    string? RateId = null,
    decimal? ApprovedRate = null,
    decimal? Quantity = null,
    string? AssignmentReference = null,
    string? AssignmentStatus = null);

/// <summary>Reads a JSON string or number as text; anything else as null.</summary>
public sealed class StringOrNumberJsonConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.Number:
                using (var doc = JsonDocument.ParseValue(ref reader))
                    return doc.RootElement.GetRawText();
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue();
        else writer.WriteStringValue(value);
    }
}

public record RhshfFinancingChargeDto(
    /// <summary>"insurance", "workingCapital" or "techServicesFee".</summary>
    string? Code = null,
    /// <summary>The text to print — the portal supplies the wording, so the letter cannot drift from
    /// what the programme calls it.</summary>
    string? Label = null,
    /// <summary>The percentage, or naira per farmer for the technology fee. <b>Null when the case's
    /// EOPs used different rates</b>, in which case the letter prints the amount alone rather than
    /// implying one rate applied throughout.</summary>
    decimal? Rate = null,
    string? RateBasis = null,
    decimal? Amount = null,
    bool? InLoan = null);

public record RhshfFinancingEopDto(
    Guid? EopId = null,
    string? Crop = null,
    string? State = null,
    int? Farmers = null,
    decimal? Inputs = null,
    decimal? PackagingExcess = null,
    decimal? Insurance = null,
    decimal? WorkingCapital = null,
    decimal? TechServicesFee = null,
    decimal? ApprovedTotal = null,
    decimal? LoanAmount = null,
    // ── Optional from the portal's Slice B (CRMSQA#3 item 3).
    string? EopReference = null,
    DateTime? ApprovedAt = null,
    int? Revision = null,
    string? SnapshotHash = null,
    // v1 names.
    DateTime? BoaApprovalDate = null,
    string? SnapshotHashScheme = null,
    /// <summary>The portal's second hash, which also covers provider assignment and rate (CRMSQA#3
    /// contract point 3). Sent beside the v1 hash.</summary>
    string? SnapshotHashV2 = null,
    string? SnapshotHashV2Scheme = null);
