using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Constants;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Certification;

/// <summary>Who may work on release certification (CRMS-LR-020). Roles are always read from the database.</summary>
public static class CertificationRoles
{
    /// <summary>May open gates, assess criteria, record evidence and put a gate forward.</summary>
    public static readonly string[] Recorders =
    [
        Roles.SystemAdmin, Roles.RiskManager, Roles.InternalControlMaker, Roles.InternalControlChecker,
        Roles.FinancialControlMaker, Roles.FinancialControlChecker,
    ];

    /// <summary>May review evidence recorded by someone else. A system administrator is not a reviewer.</summary>
    public static readonly string[] Reviewers =
    [
        Roles.RiskManager, Roles.InternalControlMaker, Roles.InternalControlChecker, Roles.FinancialControlMaker, Roles.FinancialControlChecker,
    ];

    /// <summary>May revoke a gate's sign-off: the stricter direction.</summary>
    public static readonly string[] Revokers =
    [
        Roles.SystemAdmin, Roles.RiskManager, Roles.InternalControlChecker, Roles.FinancialControlChecker,
    ];

    /// <summary>May read the certification pages.</summary>
    public static readonly string[] Viewers = [.. Recorders, Roles.Auditor, Roles.GMFinance];

    public static bool Any(IEnumerable<string> held, IEnumerable<string> allowed) => held.Any(r => allowed.Contains(r, StringComparer.Ordinal));
}

/// <summary>
/// The production activation guard (CRMS-LR-020 DOD-16, DOD-18, G8): in a production environment, a production financial
/// switch (<see cref="FinancialSwitchNames.ProductionGuardedNames"/>) cannot be asked for, or approved, on in any phase
/// that can post until gate G8 is signed for every programme it would cover. Shadow posts nothing and is allowed before
/// G8. Turning a switch off is never refused.
/// <para>
/// It fails safe (<see cref="ReleaseControlSettings.Active"/>): on unless configuration explicitly turns it off, and never off on a
/// production host. The TEST server runs with ASPNETCORE_ENVIRONMENT=Production too, so it names itself with
/// Servicing:EnvironmentName=TEST and turns the guard off with Servicing:ReleaseControls:Production=false. Each host logs at startup
/// whether the guard is active, and Admin &gt; Financial Controls and the API's connectivity probe show it.
/// </para>
/// </summary>
public interface IReleaseActivationGuard
{
    /// <summary>Whether the release controls apply on this host.</summary>
    bool ProductionControls { get; }

    Task<Result> CheckAsync(string switchName, bool turnOn, ActivationPhase? phase, string? programmeScope, string environment,
        CancellationToken ct = default);
}

/// <summary>
/// Configuration section Servicing:ReleaseControls, and whether the release guard is active on this host. The guard fails safe: it is
/// on unless explicitly turned off, and a production host cannot turn it off at all. Production is published by hand with a git-ignored
/// settings file, so a missing key must never be what disables the guard.
/// </summary>
public sealed class ReleaseControlSettings
{
    public const string SectionName = "Servicing:ReleaseControls";

    /// <summary>
    /// Servicing:ReleaseControls:Production. Not set, or true: the G8 activation guard and the one-phase-at-a-time rule are on. False
    /// turns them off, but only on a host that is not production (<see cref="HostIsProduction"/>).
    /// </summary>
    public bool? Production { get; set; }

    /// <summary>Set at startup: this host is production, so the guard is on whatever the configuration says.</summary>
    public bool HostIsProduction { get; set; }

    /// <summary>Whether the G8 activation guard and the one-phase-at-a-time rule apply on this host.</summary>
    public bool Active => HostIsProduction || Production != false;

    /// <summary>Servicing environment names that mark a host running as ASP.NET Production as a non-production environment.</summary>
    public static readonly string[] NonProductionNames = ["TEST", "UAT", "QA", "SIT", "STAGING", "DEV", "DEVELOPMENT", "LOCAL"];

    /// <summary>
    /// Whether a host is production for the release guard: ASP.NET says Production, and its servicing environment name
    /// (Servicing:EnvironmentName) does not say it is a test environment. TEST runs as ASP.NET Production too, so it names itself TEST.
    /// </summary>
    public static bool IsProductionHost(bool aspNetProduction, string servicingEnvironment) =>
        aspNetProduction && !NonProductionNames.Contains((servicingEnvironment ?? "").Trim().ToUpperInvariant());

    /// <summary>The startup line and the health output.</summary>
    public string Describe() => Active
        ? HostIsProduction
            ? "Release guard ACTIVE: this is a production host, so no production posting switch goes beyond shadow until gate G8 is signed, and a switch moves one phase at a time."
            : "Release guard ACTIVE (Servicing:ReleaseControls:Production is not set to false): no production posting switch goes beyond shadow until gate G8 is signed, and a switch moves one phase at a time."
        : "Release guard OFF: this host is not production and Servicing:ReleaseControls:Production is false. Switches may go beyond shadow without gate G8.";
}

public class ReleaseActivationGuard : IReleaseActivationGuard
{
    private readonly IReleaseCertificationRepository _repo;
    private readonly ReleaseControlSettings _settings;

    public ReleaseActivationGuard(IReleaseCertificationRepository repo, ReleaseControlSettings settings)
    {
        _repo = repo;
        _settings = settings;
    }

    public bool ProductionControls => _settings.Active;

    public async Task<Result> CheckAsync(string switchName, bool turnOn, ActivationPhase? phase, string? programmeScope, string environment,
        CancellationToken ct = default)
    {
        if (!turnOn || !_settings.Active || !FinancialSwitchNames.IsProductionGuarded(switchName))
            return Result.Success();
        if (phase == ActivationPhase.Shadow)
            return Result.Success();

        var env = environment.Trim();
        if (await _repo.IsSignedAsync(ReleaseGateCode.G8, ReleaseGateCatalogue.AllProgrammes, env, ct))
            return Result.Success();

        var programmes = FinancialSwitch.NormaliseProgrammeScope(programmeScope)?.Split(',') ?? [];
        if (programmes.Length == 0)
            return Result.Failure(FinancialSwitchNames.IsEnvironmentWide(switchName)
                ? "Production activation is not signed: this switch covers every programme, so gate G8 must be signed for ALL programmes in this environment first."
                : "Production activation is signed per programme (gate G8). Name the programmes this switch is for; each must have G8 signed.");

        var missing = new List<string>();
        // Sequential: one DbContext. A specific programme (CPF-ONION-2027, NAPEIFP-SOLAR-2027) is covered by its family's
        // gate (CPF, NAPEIFP), which is the code a gate is recorded under (ReleaseGateCatalogue canonicalises it).
        foreach (var p in programmes)
            if (!await _repo.IsSignedAsync(ReleaseGateCode.G8, SwitchProgrammes.Canonical(p) ?? p, env, ct))
                missing.Add(p);
        return missing.Count == 0
            ? Result.Success()
            : Result.Failure($"Production activation is not signed for {string.Join(", ", missing)}: gate G8 must be signed in {env} " +
                             "before this switch can be turned on beyond shadow (Certification > Release gates).");
    }
}
