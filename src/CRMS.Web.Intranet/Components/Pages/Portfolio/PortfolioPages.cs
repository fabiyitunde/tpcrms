using System.Globalization;

namespace CRMS.Web.Intranet.Components;

/// <summary>Shared bits of the portfolio pages (CRMS-LR-017): who may open them, and how figures are written. Which programmes and identifiers
/// each person sees is decided by the server, never by the page.</summary>
public static class PortfolioPages
{
    public const string Roles = "MdCeo,RiskManager,GMFinance,InternalControlMaker,InternalControlChecker,FinancialControlMaker,FinancialControlChecker,Auditor,ProgrammeManager,RecoveryOfficer,SystemAdmin";

    /// <summary>A money figure; a figure core banking could not give shows as "not available", never as zero.</summary>
    public static string Money(decimal? v) => v is { } d ? d.ToString("N2", CultureInfo.InvariantCulture) : "not available";

    public static string Pct(decimal? v) => v is { } d ? d.ToString("0.##", CultureInfo.InvariantCulture) + "%" : "n/a";

    public static string Day(DateOnly? d) => d?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";

    public static string When(DateTime? t) => t is { } v ? v.AddHours(1).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + " WAT" : "";
}
