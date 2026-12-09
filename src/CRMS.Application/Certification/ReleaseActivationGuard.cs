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
/// G8. Turning a switch off is never refused. Outside production nothing is checked, so test environments behave as before.
/// </summary>
public interface IReleaseActivationGuard
{
    Task<Result> CheckAsync(string switchName, bool turnOn, ActivationPhase? phase, string? programmeScope, string environment,
        CancellationToken ct = default);
}

public class ReleaseActivationGuard : IReleaseActivationGuard
{
    private readonly IReleaseCertificationRepository _repo;

    public ReleaseActivationGuard(IReleaseCertificationRepository repo) => _repo = repo;

    public async Task<Result> CheckAsync(string switchName, bool turnOn, ActivationPhase? phase, string? programmeScope, string environment,
        CancellationToken ct = default)
    {
        if (!turnOn || !ReleaseEnvironments.IsProduction(environment) || !FinancialSwitchNames.IsProductionGuarded(switchName))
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
        // Sequential: one DbContext.
        foreach (var p in programmes)
            if (!await _repo.IsSignedAsync(ReleaseGateCode.G8, p, env, ct))
                missing.Add(p);
        return missing.Count == 0
            ? Result.Success()
            : Result.Failure($"Production activation is not signed for {string.Join(", ", missing)}: gate G8 must be signed in {env} " +
                             "before this switch can be turned on beyond shadow (Certification > Release gates).");
    }
}
