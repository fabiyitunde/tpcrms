using System.Globalization;

namespace CRMS.Web.Intranet.Components.Pages.Cpf;

/// <summary>Shared by the Cooperative Production Financing pages (CRMS-LR-019 slice A).</summary>
public static class CpfPages
{
    /// <summary>Who may open the CPF pages. What each may do is the services' to decide: verification (credit officer, risk manager),
    /// policies (risk manager, system administrator, two people), the credit decision (credit officer raises; Financial Control decides),
    /// booking (disbursement officer raises; GM Finance approves), attribution (FC or IC maker, credit officer).</summary>
    public const string Roles = "CreditOfficer,RiskManager,FinancialControlMaker,FinancialControlChecker,InternalControlMaker,InternalControlChecker," +
                                "DisbursementOfficer,GMFinance,Auditor,SystemAdmin";

    public const string Programme = "CPF";

    /// <summary>A money figure; one core banking could not give shows as "not available", never as zero.</summary>
    public static string Money(decimal? v) => v is { } d ? d.ToString("N2", CultureInfo.InvariantCulture) : "not available";
}
