using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CRMS.Domain.Interfaces;

namespace CRMS.Domain.Aggregates.ProductCatalog;

/// <summary>
/// The financial terms core banking holds for a loan product, as read when a product version was
/// drafted (CRMS-LR-002). Core banking stays the schedule engine: the CRMS keeps this copy only to
/// prove which terms a version was approved against, and to notice when core banking's product has
/// moved away from them. Names, descriptions and dates that do not change a loan are left out, so
/// renaming the product in core banking is not a difference.
/// </summary>
public sealed record ProductTermsSnapshot(
    int CbsProductId,
    string Currency,
    decimal MinPrincipal,
    decimal MaxPrincipal,
    decimal AnnualInterestRate,
    decimal InterestRatePerPeriod,
    decimal? MinInterestRatePerPeriod,
    decimal? MaxInterestRatePerPeriod,
    string InterestRateFrequency,
    int DefaultNumberOfRepayments,
    int? MinNumberOfRepayments,
    int? MaxNumberOfRepayments,
    int RepaymentEvery,
    string RepaymentFrequency,
    string Amortization,
    string InterestType,
    int TransactionProcessingStrategyId,
    bool IsActive,
    IReadOnlyList<ProductTermsSnapshot.Charge> Charges)
{
    public sealed record Charge(int Id, string Name, decimal Amount, string CalculationType, int TimeTypeId);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static ProductTermsSnapshot From(FineractLoanProduct p) => new(
        p.Id,
        (p.CurrencyCode ?? string.Empty).Trim().ToUpperInvariant(),
        N(p.MinPrincipal),
        N(p.MaxPrincipal),
        N(p.AnnualInterestRate),
        N(p.DefaultInterestRatePerPeriod),
        N(p.MinInterestRatePerPeriod),
        N(p.MaxInterestRatePerPeriod),
        (p.InterestRateFrequencyType ?? string.Empty).Trim(),
        p.DefaultNumberOfRepayments,
        p.MinNumberOfRepayments,
        p.MaxNumberOfRepayments,
        p.RepaymentEvery,
        (p.RepaymentFrequencyType ?? string.Empty).Trim(),
        (p.AmortizationType ?? string.Empty).Trim(),
        (p.InterestType ?? string.Empty).Trim(),
        p.TransactionProcessingStrategyId,
        p.IsActive,
        p.ProductCharges
            .OrderBy(c => c.Id)
            .Select(c => new Charge(c.Id, (c.Name ?? string.Empty).Trim(), N(c.Amount), (c.CalculationType ?? string.Empty).Trim(), c.TimeTypeId))
            .ToList());

    // 9.5 and 9.50 are the same rate; without this they would serialise, and fingerprint, differently.
    private static decimal N(decimal value) => value / 1.0000000000000000000000000000m;
    private static decimal? N(decimal? value) => value is { } v ? N(v) : null;

    /// <summary>One canonical form, so the same terms always give the same fingerprint.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ProductTermsSnapshot? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ProductTermsSnapshot>(json, Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>SHA-256 of the canonical form, lower-case hex.</summary>
    public string Fingerprint() => FingerprintOf(ToJson());

    public static string FingerprintOf(string canonicalJson) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson))).ToLowerInvariant();

    /// <summary>The terms that differ, in words an officer can act on ("Annual interest rate: 9.5 in the
    /// version, 12 in core banking").</summary>
    public static IReadOnlyList<string> Differences(ProductTermsSnapshot version, ProductTermsSnapshot coreBanking)
    {
        var list = new List<string>();
        void Compare<T>(string label, T a, T b)
        {
            if (!EqualityComparer<T>.Default.Equals(a, b))
                list.Add($"{label}: {Show(a)} in the version, {Show(b)} in core banking");
        }

        Compare("Core banking product", version.CbsProductId, coreBanking.CbsProductId);
        Compare("Currency", version.Currency, coreBanking.Currency);
        Compare("Minimum principal", version.MinPrincipal, coreBanking.MinPrincipal);
        Compare("Maximum principal", version.MaxPrincipal, coreBanking.MaxPrincipal);
        Compare("Annual interest rate", version.AnnualInterestRate, coreBanking.AnnualInterestRate);
        Compare("Interest rate per period", version.InterestRatePerPeriod, coreBanking.InterestRatePerPeriod);
        Compare("Minimum rate per period", version.MinInterestRatePerPeriod, coreBanking.MinInterestRatePerPeriod);
        Compare("Maximum rate per period", version.MaxInterestRatePerPeriod, coreBanking.MaxInterestRatePerPeriod);
        Compare("Interest rate frequency", version.InterestRateFrequency, coreBanking.InterestRateFrequency);
        Compare("Number of repayments", version.DefaultNumberOfRepayments, coreBanking.DefaultNumberOfRepayments);
        Compare("Minimum repayments", version.MinNumberOfRepayments, coreBanking.MinNumberOfRepayments);
        Compare("Maximum repayments", version.MaxNumberOfRepayments, coreBanking.MaxNumberOfRepayments);
        Compare("Repayment every", version.RepaymentEvery, coreBanking.RepaymentEvery);
        Compare("Repayment frequency", version.RepaymentFrequency, coreBanking.RepaymentFrequency);
        Compare("Amortisation", version.Amortization, coreBanking.Amortization);
        Compare("Interest type", version.InterestType, coreBanking.InterestType);
        Compare("Repayment order (strategy)", version.TransactionProcessingStrategyId, coreBanking.TransactionProcessingStrategyId);
        Compare("Active in core banking", version.IsActive, coreBanking.IsActive);

        var a = string.Join("; ", version.Charges.Select(ChargeText));
        var b = string.Join("; ", coreBanking.Charges.Select(ChargeText));
        if (a != b)
            list.Add($"Charges: [{(a.Length == 0 ? "none" : a)}] in the version, [{(b.Length == 0 ? "none" : b)}] in core banking");
        return list;
    }

    private static string ChargeText(Charge c) =>
        $"{c.Name} {c.Amount.ToString(CultureInfo.InvariantCulture)} {c.CalculationType}";

    private static string Show<T>(T value) => value switch
    {
        null => "none",
        decimal d => d.ToString("0.######", CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "none",
    };
}
