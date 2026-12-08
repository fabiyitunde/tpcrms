using CRMS.Domain.Enums;

namespace CRMS.Domain.Constants;

public static class Roles
{
    // ── Corporate loan roles ─────────────────────────────────────
    public const string SystemAdmin = "SystemAdmin";
    public const string LoanOfficer = "LoanOfficer";
    public const string CreditOfficer = "CreditOfficer";
    public const string RiskManager = "RiskManager";
    public const string BranchApprover = "BranchApprover";
    public const string HOReviewer = "HOReviewer";
    public const string CommitteeMember = "CommitteeMember";
    public const string FinalApprover = "FinalApprover";
    public const string DisbursementOfficer = "DisbursementOfficer";
    public const string GMFinance = "GMFinance";
    public const string LegalOfficer = "LegalOfficer";
    public const string HeadOfLegal = "HeadOfLegal";
    public const string Auditor = "Auditor";
    public const string Customer = "Customer";

    // ── NAMP-specific roles ──────────────────────────────────────
    public const string BranchManager = "BranchManager";                     // Ratifies Branch committee decision
    public const string ZonalManager = "ZonalManager";                       // Ratifies Zonal committee decision
    public const string RegionalManager = "RegionalManager";                 // Ratifies Regional committee decision
    public const string MdCeo = "MdCeo";                                     // Ratifies HO committee decision (MD/CEO)
    public const string BranchCommitteeMember = "BranchCommitteeMember";     // Votes in Branch Credit Committee
    public const string ZonalCommitteeMember = "ZonalCommitteeMember";       // Votes in Zonal Credit Committee
    public const string RegionalCommitteeMember = "RegionalCommitteeMember"; // Votes in Regional Credit Committee
    public const string HOCommitteeMember = "HOCommitteeMember";             // Votes in HO Credit Committee
    public const string DeploymentOfficer = "DeploymentOfficer";             // Pre-deployment verification and equipment deployment tracking

    // ── NAMP Risk Officers (tier-scoped) ─────────────────────────────────
    public const string BranchRiskOfficer   = "BranchRiskOfficer";           // Reviews Branch-tier NAMP applications before committee
    public const string ZonalRiskOfficer    = "ZonalRiskOfficer";            // Reviews Zonal-tier NAMP applications before committee
    public const string RegionalRiskOfficer = "RegionalRiskOfficer";         // Reviews Regional-tier NAMP applications before committee
    public const string HORiskOfficer       = "HORiskOfficer";               // Reviews HO-tier NAMP applications before committee

    // ── Money approvals (CRMS-LR-012) ────────────────────────────────────
    // The four stages of the approval matrix. A system administrator holds none of them by being one:
    // the approval engine checks these roles themselves, with no administrator exception.
    public const string InternalControlMaker    = "InternalControlMaker";    // Reviews evidence and recommends; cannot approve
    public const string InternalControlChecker  = "InternalControlChecker";  // Independently approves, rejects or returns the IC stage
    public const string FinancialControlMaker   = "FinancialControlMaker";   // Checks amount, loan, reconciliation and readiness
    public const string FinancialControlChecker = "FinancialControlChecker"; // Confirms limits and gives final financial approval

    // ── Portfolio reporting (CRMS-LR-017) ────────────────────────────────
    // Programme-scoped: each sees only the programmes an administrator granted them on Portfolio > Access.
    public const string ProgrammeManager = "ProgrammeManager";               // Reads and exports the portfolio of the programmes granted
    public const string RecoveryOfficer  = "RecoveryOfficer";                // Works the recovery cases assigned to them; no exports

    // ── Vendor roles ─────────────────────────────────────────────────────
    // Held by the platform vendor, not the bank. Never offered in Admin > Users and refused by the
    // user handlers if sent anyway; only a current holder can grant it, from Billing > Access.
    public const string BillingManager = "BillingManager";                   // Sets prices and reads what the bank owes the vendor

    public static readonly string[] AllRoles =
    [
        SystemAdmin,
        LoanOfficer,
        CreditOfficer,
        RiskManager,
        BranchApprover,
        HOReviewer,
        CommitteeMember,
        FinalApprover,
        DisbursementOfficer,
        GMFinance,
        LegalOfficer,
        HeadOfLegal,
        Auditor,
        Customer,
        // NAMP
        BranchManager,
        ZonalManager,
        RegionalManager,
        MdCeo,
        BranchCommitteeMember,
        ZonalCommitteeMember,
        RegionalCommitteeMember,
        HOCommitteeMember,
        DeploymentOfficer,
        BranchRiskOfficer,
        ZonalRiskOfficer,
        RegionalRiskOfficer,
        HORiskOfficer,
        InternalControlMaker,
        InternalControlChecker,
        FinancialControlMaker,
        FinancialControlChecker,
        ProgrammeManager,
        RecoveryOfficer,
        BillingManager,
    ];

    public static readonly Dictionary<string, string> RoleDescriptions = new()
    {
        { SystemAdmin, "Full system access" },
        { LoanOfficer, "Initiates and manages corporate loan applications" },
        { CreditOfficer, "Reviews referred applications and makes credit decisions" },
        { RiskManager, "Senior staff with override authority and risk analysis" },
        { BranchApprover, "Branch-level approval authority for corporate loans" },
        { HOReviewer, "Head office review for corporate loans" },
        { CommitteeMember, "Committee voting and comments for corporate loans" },
        { FinalApprover, "Final loan approval authority" },
        { DisbursementOfficer, "Prepares disbursement memo and books loan in core banking (Corporate and Retail)" },
        { GMFinance, "GM Finance / HQ Treasury — final funds-release authoriser" },
        { LegalOfficer, "Prepares legal opinion and security documents" },
        { HeadOfLegal, "Countersigns legal opinion before committee circulation" },
        { Auditor, "Read-only audit access" },
        { Customer, "Self-service retail loan applicant" },
        // Tier managers — ratify both NAMP and Corporate loan committee decisions
        { BranchManager, "Ratifies Branch Credit Committee decisions (NAMP and Corporate)" },
        { ZonalManager, "Ratifies Zonal Credit Committee decisions (NAMP and Corporate)" },
        { RegionalManager, "Ratifies Regional Credit Committee decisions (NAMP and Corporate)" },
        { MdCeo, "Ratifies HO Credit Committee decisions — MD/CEO (NAMP and Corporate)" },
        { BranchCommitteeMember, "Votes in Branch Credit Committee" },
        { ZonalCommitteeMember, "Votes in Zonal Credit Committee" },
        { RegionalCommitteeMember, "Votes in Regional Credit Committee" },
        { HOCommitteeMember, "Votes in HO Credit Committee" },
        { DeploymentOfficer, "Pre-deployment verification and equipment/funds disbursement (NAMP and Corporate)" },
        { BranchRiskOfficer,   "Reviews Branch-tier NAMP applications before committee circulation" },
        { ZonalRiskOfficer,    "Reviews Zonal-tier NAMP applications before committee circulation" },
        { RegionalRiskOfficer, "Reviews Regional-tier NAMP applications before committee circulation" },
        { HORiskOfficer,       "Reviews HO-tier NAMP applications before committee circulation" },
        { InternalControlMaker,    "Money approvals: reviews evidence and recommends (Internal Control maker)" },
        { InternalControlChecker,  "Money approvals: approves, rejects or returns the Internal Control stage" },
        { FinancialControlMaker,   "Money approvals: checks amount, loan, reconciliation and readiness (Financial Control maker)" },
        { FinancialControlChecker, "Money approvals: gives final financial approval (Financial Control checker)" },
        { ProgrammeManager,    "Portfolio: reads and exports the portfolio of the programmes granted to them" },
        { RecoveryOfficer,     "Portfolio: works the recovery cases assigned to them, within the programmes granted" },
        { BillingManager,      "Vendor: sets billing prices and reads what is due from the bank" },
    };

    /// <summary>
    /// Defines what visibility scope each role has for viewing loan applications.
    /// Branch-level roles can only see applications in their branch.
    /// HO roles can see all applications globally.
    /// </summary>
    public static readonly Dictionary<string, VisibilityScope> RoleVisibilityScopes = new()
    {
        { SystemAdmin, VisibilityScope.Global },
        { LoanOfficer, VisibilityScope.Branch },
        { CreditOfficer, VisibilityScope.Branch },
        { RiskManager, VisibilityScope.Global },
        { BranchApprover, VisibilityScope.Branch },
        { HOReviewer, VisibilityScope.Global },
        { CommitteeMember, VisibilityScope.Global },
        { FinalApprover, VisibilityScope.Global },
        { DisbursementOfficer, VisibilityScope.Global },
        { GMFinance, VisibilityScope.Global },
        { LegalOfficer, VisibilityScope.Global },
        { HeadOfLegal, VisibilityScope.Global },
        { Auditor, VisibilityScope.Global },
        { Customer, VisibilityScope.Own },
        // NAMP
        { BranchManager, VisibilityScope.Branch },
        { ZonalManager, VisibilityScope.Global },
        { RegionalManager, VisibilityScope.Global },
        { MdCeo, VisibilityScope.Global },
        { BranchCommitteeMember, VisibilityScope.Branch },
        { ZonalCommitteeMember, VisibilityScope.Global },
        { RegionalCommitteeMember, VisibilityScope.Global },
        { HOCommitteeMember, VisibilityScope.Global },
        { DeploymentOfficer,    VisibilityScope.Global },
        { BranchRiskOfficer,    VisibilityScope.Branch },
        { ZonalRiskOfficer,     VisibilityScope.Global },
        { RegionalRiskOfficer,  VisibilityScope.Global },
        { HORiskOfficer,        VisibilityScope.Global },
        { InternalControlMaker,    VisibilityScope.Global },
        { InternalControlChecker,  VisibilityScope.Global },
        { FinancialControlMaker,   VisibilityScope.Global },
        { FinancialControlChecker, VisibilityScope.Global },
        { ProgrammeManager,     VisibilityScope.Branch }, // the portfolio is scoped by programme grant, not by this
        { RecoveryOfficer,      VisibilityScope.Branch },
        { BillingManager,       VisibilityScope.Global },
    };

    /// <summary>
    /// The role responsible for ratifying a committee decision at each NAMP tier:
    /// Branch Manager ratifies the Branch committee, Zonal Manager the Zonal committee, etc.
    /// Falls back to the generic FinalApprover if the tier is unrecognised.
    /// </summary>
    public static string RiskOfficerRoleForTier(NampCommitteeTier tier) => tier switch
    {
        NampCommitteeTier.Branch     => BranchRiskOfficer,
        NampCommitteeTier.Zonal      => ZonalRiskOfficer,
        NampCommitteeTier.Regional   => RegionalRiskOfficer,
        NampCommitteeTier.HeadOffice => HORiskOfficer,
        _                            => HORiskOfficer,
    };

    public static string RatifierRoleForTier(NampCommitteeTier tier) => tier switch
    {
        NampCommitteeTier.Branch     => BranchManager,
        NampCommitteeTier.Zonal      => ZonalManager,
        NampCommitteeTier.Regional   => RegionalManager,
        NampCommitteeTier.HeadOffice => MdCeo,
        _                            => FinalApprover,
    };

    /// <summary>
    /// Gets the visibility scope for a role. Defaults to Branch if role not found.
    /// </summary>
    public static VisibilityScope GetVisibilityScope(string role)
    {
        return RoleVisibilityScopes.GetValueOrDefault(role, VisibilityScope.Branch);
    }

    /// <summary>
    /// Checks if a role has global visibility (can see all applications).
    /// </summary>
    public static bool HasGlobalVisibility(string role)
    {
        return GetVisibilityScope(role) == VisibilityScope.Global;
    }
}

public static class VendorRoles
{
    /// <summary>Roles the bank's own administrators cannot grant, change or take away.</summary>
    public static readonly string[] All = [Roles.BillingManager];

    public static bool Contains(string role) => All.Contains(role, StringComparer.Ordinal);
    public static bool AnyIn(IEnumerable<string> roles) => roles.Any(Contains);
}

/// <summary>
/// The roles Admin > Users offers, with the label it shows. Every role in <see cref="Roles.AllRoles"/> is here except those
/// deliberately left off: <see cref="Roles.BranchApprover"/> and <see cref="Roles.HOReviewer"/> (the old corporate flow,
/// seeded but no longer given), <see cref="Roles.Customer"/> (not a staff role) and the vendor roles (<see cref="VendorRoles"/>,
/// granted only from Billing > Access). A role added to the catalogue must be added here too, or no one can be given it.
/// </summary>
public static class AdminAssignableRoles
{
    public static readonly string[] LeftOff = [Roles.BranchApprover, Roles.HOReviewer, Roles.Customer, .. VendorRoles.All];

    public static readonly (string Value, string Label)[] All =
    [
        (Roles.SystemAdmin,             "System Admin"),
        (Roles.LoanOfficer,             "Loan Officer"),
        (Roles.CreditOfficer,           "Credit Officer"),
        (Roles.LegalOfficer,            "Legal Officer"),
        (Roles.HeadOfLegal,             "Head of Legal"),
        (Roles.RiskManager,             "Risk Manager"),
        (Roles.BranchRiskOfficer,       "Branch Risk Officer"),
        (Roles.ZonalRiskOfficer,        "Zonal Risk Officer"),
        (Roles.RegionalRiskOfficer,     "Regional Risk Officer"),
        (Roles.HORiskOfficer,           "HO Risk Officer"),
        (Roles.FinalApprover,           "Final Approver"),
        (Roles.GMFinance,               "GM Finance"),
        (Roles.InternalControlMaker,    "IC Maker (money approvals)"),
        (Roles.InternalControlChecker,  "IC Checker (money approvals)"),
        (Roles.FinancialControlMaker,   "FC Maker (money approvals)"),
        (Roles.FinancialControlChecker, "FC Checker (money approvals)"),
        (Roles.DisbursementOfficer,     "Disbursement Officer"),
        (Roles.DeploymentOfficer,       "Deployment Officer"),
        (Roles.ProgrammeManager,        "Programme Manager (portfolio)"),
        (Roles.RecoveryOfficer,         "Recovery Officer (portfolio)"),
        (Roles.CommitteeMember,         "Committee Member"),
        (Roles.BranchCommitteeMember,   "Branch Committee Member"),
        (Roles.ZonalCommitteeMember,    "Zonal Committee Member"),
        (Roles.RegionalCommitteeMember, "Regional Committee Member"),
        (Roles.HOCommitteeMember,       "HO Committee Member"),
        (Roles.BranchManager,           "Branch Manager"),
        (Roles.ZonalManager,            "Zonal Manager"),
        (Roles.RegionalManager,         "Regional Manager"),
        (Roles.MdCeo,                   "MD / CEO"),
        (Roles.Auditor,                 "Auditor"),
    ];
}
