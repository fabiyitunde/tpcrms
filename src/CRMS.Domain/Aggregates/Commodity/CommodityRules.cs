using CRMS.Domain.Constants;

namespace CRMS.Domain.Aggregates.Commodity;

/// <summary>
/// Who may do what with receipts, prices, valuations and pledges (CRMS-LR-008 §14). Every two-person step is
/// checked on the user id, so no role, an administrator's included, lets one person make and check the same
/// decision; and a system administrator holds none of these roles by being one.
/// </summary>
public static class CommodityRoles
{
    /// <summary>Records a manual verification, asks for a reversal, raises a pledge.</summary>
    public static readonly string[] VerificationMakers = [Roles.InternalControlMaker];
    /// <summary>Confirms or rejects what a verification maker recorded.</summary>
    public static readonly string[] VerificationCheckers = [Roles.InternalControlChecker];
    /// <summary>Proposes a price version, raises an allocation with its valuation.</summary>
    public static readonly string[] ValuationMakers = [Roles.FinancialControlMaker];
    /// <summary>Approves a price version or an allocation's valuation.</summary>
    public static readonly string[] ValuationCheckers = [Roles.FinancialControlChecker];
    /// <summary>May read receipts, prices, valuations, eligibility, exceptions and the audit.</summary>
    public static readonly string[] Viewers =
    [
        Roles.InternalControlMaker, Roles.InternalControlChecker, Roles.FinancialControlMaker, Roles.FinancialControlChecker,
        Roles.RiskManager, Roles.GMFinance, Roles.Auditor,
    ];

    public static bool Holds(IEnumerable<string> roles, string[] allowed) => roles.Any(r => allowed.Contains(r, StringComparer.Ordinal));
}

/// <summary>The arithmetic every valuation uses (VAL-004, VAL-005, VAL-008, VAL-009).</summary>
public static class CommodityMath
{
    /// <summary>The only currency a valuation may be in until BOA approves another.</summary>
    public const string Currency = "NGN";
    /// <summary>The canonical quantity unit. Tonnes are held to three places, so one kilogram is exact.</summary>
    public const string Unit = "MT";

    /// <summary>True when the tonnes are positive and need no more than three places (whole kilograms).</summary>
    public static bool IsTonnes(decimal tonnes) => tonnes > 0 && decimal.Round(tonnes, 3) == tonnes;

    /// <summary>Money to two places, half to even, the bank-wide rule (LR-004 Rule 2).</summary>
    public static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.ToEven);

    /// <summary>Gross = quantity × price, in decimal throughout and rounded once.</summary>
    public static decimal Gross(decimal tonnes, decimal pricePerTonne) => Money(tonnes * pricePerTonne);

    /// <summary>The receipt's identity within its issuing registry: receipt numbers are not unique across exchanges (§3).</summary>
    public static string ReceiptKey(string exchangeCode, string receiptNumber) =>
        $"{Normalise(exchangeCode)}:{receiptNumber.Trim().ToUpperInvariant()}";

    /// <summary>Codes (exchange, warehouse, commodity, grade) compare upper-case with no surrounding spaces.</summary>
    public static string Normalise(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();
}
