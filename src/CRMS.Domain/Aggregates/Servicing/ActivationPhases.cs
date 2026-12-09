namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// The activation phases of CRMS-LR-020 §11, as states of a financial switch. Persisted by name: never rename a member.
/// <list type="bullet">
/// <item><see cref="Disabled"/> (phase 0): off.</item>
/// <item><see cref="Shadow"/> (phase 1): the switch reads off everywhere, so nothing is posted; where a posting would have
/// been sent the posting orchestrator records what it would have posted, and the shadow comparison checks that record
/// against what core banking holds.</item>
/// <item><see cref="Pilot"/> (phase 2): on, but only inside a scope BOA approved (programmes, products, branches, a list
/// of facilities) and within limits (largest single posting, postings a day). The scope and limits are enforced where
/// money moves, at the posting orchestrator.</item>
/// <item><see cref="ControlledExpansion"/> (phase 3): on for a wider scope, still with optional limits.</item>
/// <item><see cref="General"/> (phase 4): on for the approved programme and product scope.</item>
/// <item><see cref="PostActivationMonitoring"/> (phase 5): as General, marked as in its stabilisation period.</item>
/// </list>
/// No phase ever moves on its own: every change is asked for by one person and approved by another, and in production a
/// phased switch moves forward one phase at a time (no automatic expansion).
/// </summary>
public enum ActivationPhase
{
    Disabled = 0,
    Shadow = 1,
    Pilot = 2,
    ControlledExpansion = 3,
    General = 4,
    PostActivationMonitoring = 5,
}

/// <summary>
/// What a switch change asks for beyond on or off: the phase, the pilot's branches and facilities, and its limits.
/// Blank scopes mean no limit of that kind.
/// </summary>
public sealed record ActivationSettings(
    ActivationPhase Phase,
    string? BranchScope = null,
    string? FacilityScope = null,
    decimal? MaxAmountPerPosting = null,
    int? MaxPostingsPerDay = null);

/// <summary>Which environment names count as production for the release controls (CRMS-LR-020 G8, DOD-16).</summary>
public static class ReleaseEnvironments
{
    private static readonly HashSet<string> ProductionNames = new(StringComparer.OrdinalIgnoreCase) { "Production", "Prod", "Live" };

    /// <summary>True for "Production", "Prod" or "Live", in any case.</summary>
    public static bool IsProduction(string? environment) =>
        !string.IsNullOrWhiteSpace(environment) && ProductionNames.Contains(environment.Trim());

    public static string Label(ActivationPhase phase) => phase switch
    {
        ActivationPhase.Disabled => "0 Disabled",
        ActivationPhase.Shadow => "1 Shadow (read-only comparison)",
        ActivationPhase.Pilot => "2 Pilot",
        ActivationPhase.ControlledExpansion => "3 Controlled expansion",
        ActivationPhase.General => "4 General",
        ActivationPhase.PostActivationMonitoring => "5 Post-activation monitoring",
        _ => phase.ToString(),
    };
}
