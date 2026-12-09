using System.Globalization;

namespace CRMS.Web.Intranet.Components.Pages.Napeifp;

/// <summary>Shared by the NAPEIFP energy financing pages (CRMS-LR-019 slice B).</summary>
public static class NapeifpPages
{
    /// <summary>Who may open the NAPEIFP pages. What each may do is the services' to decide: ESPs, farmers, applications, assets and
    /// installation evidence (credit officer, risk manager, two people to verify), policies (risk manager, system administrator, two people),
    /// the credit decision (credit officer raises; Financial Control decides), booking (disbursement officer raises; GM Finance approves), the
    /// subsidy (Financial Control or credit officer records; Financial Control's checker or a risk manager confirms; receipts are Financial
    /// Control's maker and checker), attribution (FC or IC maker, credit officer).</summary>
    public const string Roles = "CreditOfficer,RiskManager,FinancialControlMaker,FinancialControlChecker,InternalControlMaker,InternalControlChecker," +
                                "DisbursementOfficer,GMFinance,Auditor,SystemAdmin";

    public const string Programme = "NAPEIFP";

    /// <summary>A money figure; one core banking could not give shows as "not available", never as zero.</summary>
    public static string Money(decimal? v) => v is { } d ? d.ToString("N2", CultureInfo.InvariantCulture) : "not available";

    public static string AssetLabel(string type) => type switch
    {
        "SolarIrrigationKit" => "Solar irrigation kit",
        "ElectricCargoTricycle" => "Electric cargo tricycle",
        _ => "Other energy asset",
    };
}
