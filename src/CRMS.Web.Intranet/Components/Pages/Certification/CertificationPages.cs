namespace CRMS.Web.Intranet.Components;

/// <summary>Who may open the certification pages (CRMS-LR-020). What each person may do there is decided by the server.</summary>
public static class CertificationPages
{
    public const string Roles = "SystemAdmin,RiskManager,InternalControlMaker,InternalControlChecker,FinancialControlMaker,FinancialControlChecker,Auditor,GMFinance";

    public static string When(DateTime? utc) => utc is { } d ? d.ToString("yyyy-MM-dd HH:mm") + " UTC" : "-";
}
