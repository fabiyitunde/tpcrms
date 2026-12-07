using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.ProductCatalog.Versions;

/// <summary>
/// What an offer or a booking asks of the product configuration (CRMS-LR-002). Name the product by id,
/// or, for RH-SHF which books on the one active RH-SHF product, by <paramref name="Segment"/>.
/// </summary>
public sealed record ProductGateRequest(
    Guid? ProductId,
    string? ProgrammeCode,
    FacilityBorrowerType BorrowerType,
    decimal Amount,
    int? TenorMonths,
    DateOnly OnDate,
    string Purpose,
    LoanProductType? Segment = null,
    /// <summary>The version the accepted offer was made on, for a booking: refused when the version in
    /// force now books different core banking terms (AP-04, CP-07).</summary>
    Guid? OfferedOnVersionId = null);

public sealed record ProductGateResult(bool Applies, bool Allowed, LoanProductVersion? Version, string? Refusal)
{
    /// <summary>ProductVersioningEnabled is off for this product, or the product is unknown: the caller
    /// carries on exactly as before.</summary>
    public static readonly ProductGateResult NotApplicable = new(false, true, null, null);
    public static ProductGateResult Allow(LoanProductVersion v) => new(true, true, v, null);
    public static ProductGateResult Refuse(string why) => new(true, false, null, why);
}

/// <summary>
/// The product version check every offer and booking goes through while ProductVersioningEnabled is on
/// (CRMS-LR-002 AP-07, CP-08, CP-16, and the core banking difference rule). With the switch off it
/// answers "not applicable" without reading anything, so the callers behave exactly as before (CP-25).
/// </summary>
public interface IProductVersionGate
{
    Task<ProductGateResult> CheckAsync(ProductGateRequest request, CancellationToken ct = default);
}

public class ProductVersionGate : IProductVersionGate
{
    private readonly ILoanProductRepository _products;
    private readonly IProductConfigurationRepository _config;
    private readonly IFineractDirectService _fineract;
    private readonly IFinancialSwitches _switches;
    private readonly ILogger<ProductVersionGate> _logger;

    public ProductVersionGate(ILoanProductRepository products, IProductConfigurationRepository config,
        IFineractDirectService fineract, IFinancialSwitches switches, ILogger<ProductVersionGate> logger)
    {
        _products = products;
        _config = config;
        _fineract = fineract;
        _switches = switches;
        _logger = logger;
    }

    public async Task<ProductGateResult> CheckAsync(ProductGateRequest request, CancellationToken ct = default)
    {
        var product = request.ProductId is { } id && id != Guid.Empty
            ? await _products.GetByIdAsync(id, ct)
            : request.Segment == LoanProductType.Rhshf ? await _products.GetActiveRhshfProductAsync(ct) : null;
        if (product is null)
            return ProductGateResult.NotApplicable;

        var programme = ProgrammeProductMapping.NormaliseProgramme(request.ProgrammeCode);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ProductVersioningEnabled,
                programme.Length == 0 ? null : programme, product.Code, ct))
            return ProductGateResult.NotApplicable;

        var date = request.OnDate;
        var versions = await _config.GetVersionsAsync(product.Id, ct);
        var inForce = ProductVersionRules.InForce(versions, date);
        if (inForce.IsFailure)
            return ProductGateResult.Refuse(inForce.Error);
        var version = inForce.Value;
        if (version is null)
        {
            var retired = versions.FirstOrDefault(v => v.Status == ProductVersionStatus.Retired && v.RetiredFrom <= date);
            return ProductGateResult.Refuse(retired is not null
                ? $"Product {product.Code} was retired from {retired.RetiredFrom:dd MMM yyyy}. It takes no new {request.Purpose.ToLowerInvariant()}s; loans already booked on it are not affected."
                : $"Product {product.Code} has no approved version in force on {date:dd MMM yyyy}. An administrator must propose one and a second person approve it.");
        }

        // AP-04, CP-07: a booking keeps the terms its offer was made on. A later version that books the
        // same core banking terms (a new borrower type, say) does not stop it; one that changes them does.
        if (request.OfferedOnVersionId is { } offeredId && offeredId != version.Id)
        {
            var offered = versions.FirstOrDefault(v => v.Id == offeredId);
            if (offered is null || offered.CbsTermsFingerprint != version.CbsTermsFingerprint)
                return ProductGateResult.Refuse(
                    $"The offer was made on version {offered?.VersionNumber.ToString() ?? "(unknown)"} of product {product.Code}, but version " +
                    $"{version.VersionNumber} is in force today with different terms. Nothing was booked. Issue a corrected offer for the borrower to accept.");
        }

        // AP-03: the programme must be allowed this product on the day.
        if (programme.Length > 0)
        {
            var mappings = await _config.GetMappingsAsync(programme, ct);
            if (!mappings.Any(m => m.LoanProductId == product.Id && m.CoversDate(date)))
                return ProductGateResult.Refuse(
                    $"Programme {programme} is not approved to use product {product.Code} on {date:dd MMM yyyy}. " +
                    "An administrator must map the programme to the product and a second person approve it.");
        }

        // CP-08: the borrower type must be one the version lends to.
        if (!version.BorrowerTypes.Contains(request.BorrowerType))
            return ProductGateResult.Refuse(
                $"Version {version.VersionNumber} of product {product.Code} does not lend to borrower type {request.BorrowerType} " +
                $"(it lends to {string.Join(", ", version.BorrowerTypes)}).");

        if (request.Amount < version.MinAmount || request.Amount > version.MaxAmount)
            return ProductGateResult.Refuse(
                $"{request.Amount:N2} is outside version {version.VersionNumber} of product {product.Code} " +
                $"({version.MinAmount:N2} to {version.MaxAmount:N2}).");
        if (request.TenorMonths is { } tenor && (tenor < version.MinTenorMonths || tenor > version.MaxTenorMonths))
            return ProductGateResult.Refuse(
                $"A tenor of {tenor} months is outside version {version.VersionNumber} of product {product.Code} " +
                $"({version.MinTenorMonths} to {version.MaxTenorMonths} months).");

        if (product.FineractProductId is { } cbsId && cbsId != version.CbsProductId)
            return ProductGateResult.Refuse(
                $"Product {product.Code} now points at core banking product {cbsId}, but version {version.VersionNumber} was approved " +
                $"against core banking product {version.CbsProductId}. Propose a new version for the new core banking product.");

        // The difference rule: core banking's product must still carry the version's terms. Read live.
        var read = await _fineract.GetLoanProductAsync(version.CbsProductId, ct);
        if (read.IsFailure)
            return ProductGateResult.Refuse(
                $"Core banking's product could not be read to check it against version {version.VersionNumber}, so nothing was done. Try again.");
        var actual = ProductTermsSnapshot.From(read.Value);
        if (actual.Fingerprint() != version.CbsTermsFingerprint)
        {
            var expected = version.CoreBankingTerms;
            var differences = expected is null ? ["The version's recorded terms could not be read."] : ProductTermsSnapshot.Differences(expected, actual);
            await ProductTermsDifferences.RecordAsync(_config, version, actual, differences, request.Purpose, _logger, ct);
            return ProductGateResult.Refuse(
                $"Core banking's product {version.CbsProductId} no longer matches version {version.VersionNumber} of {product.Code}: " +
                string.Join("; ", differences) + ". Nothing was done. A product terms exception has been opened; either put core banking " +
                "back, or propose and approve a new version carrying core banking's terms.");
        }

        return ProductGateResult.Allow(version);
    }
}

/// <summary>Opens, or counts again, the exception for a version whose core banking terms differ.</summary>
public static class ProductTermsDifferences
{
    public static async Task<bool> RecordAsync(IProductConfigurationRepository config, LoanProductVersion version,
        ProductTermsSnapshot actual, IReadOnlyList<string> differences, string during, ILogger logger, CancellationToken ct)
    {
        var fingerprint = actual.Fingerprint();
        var open = await config.FindOpenExceptionAsync(version.Id, fingerprint, ct);
        var opened = open is null;
        if (open is null)
        {
            await config.AddExceptionAsync(ProductTermsException.Open(version, actual, differences, during), ct);
            await config.AddChangeAsync(ProductConfigurationChange.Of(version, ProductConfigurationChangeAction.CoreBankingDifferenceFound,
                null, "System", string.Join("\n", differences)), ct);
        }
        else
        {
            open.SeenAgain();
        }

        if (!await config.TrySaveAsync(ct))
            logger.LogWarning("Product terms exception for {Code} v{Version} was recorded by another request at the same moment.",
                version.ProductCode, version.VersionNumber);
        logger.LogWarning("Core banking product {CbsId} differs from {Code} v{Version}: {Differences}",
            version.CbsProductId, version.ProductCode, version.VersionNumber, string.Join("; ", differences));
        return opened;
    }
}
