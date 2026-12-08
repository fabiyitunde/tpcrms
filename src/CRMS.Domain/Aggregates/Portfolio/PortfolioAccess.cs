using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Aggregates.Portfolio;

/// <summary>
/// What one person may see and do in portfolio reporting (CRMS-LR-017 §16, P-ROLES, P-FILTER), worked out from their roles as the
/// database holds them and the programmes granted to them. Every portfolio read and export passes through it; a programme outside it
/// is refused, never silently emptied (PORT-025, PORT-026).
/// </summary>
/// <param name="AllProgrammes">Executive Management, Credit Risk, Internal Control, Financial Control and audit see every programme.</param>
/// <param name="Programmes">The programmes granted, as canonical codes, for a programme-scoped role.</param>
/// <param name="Unmasked">Sees borrower identifiers and repayment accounts in full; everyone else sees the last four characters.</param>
/// <param name="CasesOwnOnly">A recovery officer sees only the recovery cases assigned to them.</param>
public sealed record PortfolioScope(
    Guid UserId,
    bool CanView,
    bool AllProgrammes,
    IReadOnlySet<string> Programmes,
    bool CanExport,
    bool Unmasked,
    bool CanManageSnapshots,
    bool CanRestate,
    bool CanManageCases,
    bool CanWorkCases,
    bool CasesOwnOnly,
    bool CanManageGrants)
{
    public static PortfolioScope None(Guid userId) =>
        new(userId, false, false, new HashSet<string>(), false, false, false, false, false, false, false, false);

    /// <summary>Whether a facility of this programme is inside the scope.</summary>
    public bool Allows(string? programme) =>
        CanView && (AllProgrammes || (programme is not null && Programmes.Contains(PortfolioAccess.ProgrammeKey(programme))));

    /// <summary>A borrower identifier as this person may see it.</summary>
    public string? Show(string? identifier) => Unmasked ? identifier : PortfolioAccess.Mask(identifier);
}

public static class PortfolioAccess
{
    /// <summary>See the whole portfolio, every programme.</summary>
    public static readonly string[] WholePortfolioRoles =
    [
        Roles.MdCeo, Roles.RiskManager, Roles.GMFinance,
        Roles.InternalControlMaker, Roles.InternalControlChecker, Roles.FinancialControlMaker, Roles.FinancialControlChecker,
        Roles.Auditor,
    ];

    /// <summary>See only the programmes granted to them.</summary>
    public static readonly string[] ProgrammeScopedRoles = [Roles.ProgrammeManager, Roles.RecoveryOfficer];

    /// <summary>May take a report out of the CRMS. A recovery officer works cases; their view is not for export.</summary>
    public static readonly string[] ExportRoles =
    [
        Roles.MdCeo, Roles.RiskManager, Roles.GMFinance,
        Roles.InternalControlMaker, Roles.InternalControlChecker, Roles.FinancialControlMaker, Roles.FinancialControlChecker,
        Roles.Auditor, Roles.ProgrammeManager,
    ];

    /// <summary>See borrower identifiers in full: the risk and control functions, and recovery officers who must reach the borrower.</summary>
    public static readonly string[] UnmaskedRoles =
    [
        Roles.RiskManager, Roles.GMFinance,
        Roles.InternalControlMaker, Roles.InternalControlChecker, Roles.FinancialControlMaker, Roles.FinancialControlChecker,
        Roles.RecoveryOfficer,
    ];

    /// <summary>Take a snapshot by hand or check one replays. A system administrator runs jobs, so may start one, but sees no figures.</summary>
    public static readonly string[] SnapshotRoles = [Roles.RiskManager, Roles.GMFinance, Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.SystemAdmin];

    /// <summary>Restate a reported as-of date: the risk and finance authorities only.</summary>
    public static readonly string[] RestatementRoles = [Roles.RiskManager, Roles.GMFinance, Roles.FinancialControlChecker];

    /// <summary>Open, assign, escalate and close recovery cases.</summary>
    public static readonly string[] CaseManagerRoles = [Roles.RiskManager, Roles.ProgrammeManager];

    /// <summary>Give or take away a programme grant. The grantor is never the grantee.</summary>
    public static readonly string[] GrantManagerRoles = [Roles.SystemAdmin, Roles.RiskManager];

    public const string NotAllowed = "You do not have access to portfolio reporting.";
    public const string ProgrammeNotAllowed = "You do not have access to that programme's portfolio.";
    public const string ExportNotAllowed = "You are not allowed to export portfolio reports.";

    public static PortfolioScope Resolve(Guid userId, IEnumerable<string> roles, IEnumerable<string> grantedProgrammes)
    {
        var r = roles.ToHashSet(StringComparer.Ordinal);
        bool Any(string[] set) => set.Any(r.Contains);
        var all = Any(WholePortfolioRoles);
        var scoped = Any(ProgrammeScopedRoles);
        var programmes = grantedProgrammes.Select(ProgrammeKey).Where(p => p.Length > 0).ToHashSet(StringComparer.Ordinal);
        var canView = all || (scoped && programmes.Count > 0);
        var recoveryOnly = r.Contains(Roles.RecoveryOfficer) && !all && !r.Contains(Roles.ProgrammeManager);
        return new PortfolioScope(
            userId,
            CanView: userId != Guid.Empty && canView,
            AllProgrammes: all,
            Programmes: programmes,
            CanExport: userId != Guid.Empty && canView && Any(ExportRoles),
            Unmasked: Any(UnmaskedRoles),
            CanManageSnapshots: userId != Guid.Empty && Any(SnapshotRoles),
            CanRestate: userId != Guid.Empty && Any(RestatementRoles),
            CanManageCases: canView && Any(CaseManagerRoles),
            CanWorkCases: canView && (Any(CaseManagerRoles) || r.Contains(Roles.RecoveryOfficer)),
            CasesOwnOnly: recoveryOnly,
            CanManageGrants: userId != Guid.Empty && Any(GrantManagerRoles));
    }

    /// <summary>The programme key a grant and a facility row are compared on: the canonical switch programme code.</summary>
    public static string ProgrammeKey(string? programme) => SwitchProgrammes.Canonical(programme) ?? "";

    /// <summary>The last four characters, the rest starred; null stays null.</summary>
    public static string? Mask(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)) return identifier;
        var v = identifier.Trim();
        return v.Length <= 4 ? new string('*', v.Length) : new string('*', v.Length - 4) + v[^4..];
    }
}
