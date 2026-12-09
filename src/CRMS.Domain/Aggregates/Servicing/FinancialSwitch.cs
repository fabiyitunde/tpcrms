using CRMS.Domain.Common;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// One financial feature switch of the loan repayment module (CRMS-LR-020 §activation, CRMS-LR-018 §20).
/// Every switch starts off. Turning one on, widening its scope or turning it off is always two steps:
/// one person asks, and a different person holding <see cref="FinancialControlRoles.Checkers"/>
/// approves. Nothing about a switch changes without a <see cref="FinancialSwitchChange"/> row saying who
/// asked, who approved and why.
/// <para>
/// A switch applies only in the environment it was approved for. A database copied from production
/// into a test environment therefore arrives with every switch reading as off there, until someone
/// approves it again for that environment.
/// </para>
/// </summary>
public class FinancialSwitch : AggregateRoot
{
    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;

    public bool IsOn { get; private set; }
    /// <summary>The environment the current state was approved for (e.g. "UAT", "Production").</summary>
    public string? Environment { get; private set; }
    /// <summary>Comma-separated programme codes the switch is limited to; null means every programme.</summary>
    public string? ProgrammeScope { get; private set; }
    /// <summary>Comma-separated product codes the switch is limited to; null means every product.</summary>
    public string? ProductScope { get; private set; }
    /// <summary>The bank's approval for the current state: a memo, ticket or release-authority reference.</summary>
    public string? ApprovalReference { get; private set; }
    /// <summary>What to do, step by step, to turn this off safely: the runbook entry an operator follows.</summary>
    public string DeactivationProcedure { get; private set; } = string.Empty;

    public DateTime? ActivatedAt { get; private set; }
    public Guid? ActivatedByUserId { get; private set; }
    public string? ActivatedByName { get; private set; }
    public DateTime? DeactivatedAt { get; private set; }
    public Guid? DeactivatedByUserId { get; private set; }
    public string? DeactivatedByName { get; private set; }

    // ── Activation phase (CRMS-LR-020 §11): null on a switch turned on before phases existed, which reads as General ──
    /// <summary>The phase the current state was approved as; null for a plain on or off.</summary>
    public ActivationPhase? Phase { get; private set; }
    /// <summary>Comma-separated branch ids or names a pilot is limited to; null for no branch limit.</summary>
    public string? BranchScope { get; private set; }
    /// <summary>Comma-separated facility references a pilot is limited to; null for no facility list.</summary>
    public string? FacilityScope { get; private set; }
    /// <summary>The largest single posting a pilot may send; null for no limit.</summary>
    public decimal? MaxAmountPerPosting { get; private set; }
    /// <summary>How many postings needing this switch may be raised in one day; null for no limit.</summary>
    public int? MaxPostingsPerDay { get; private set; }

    // The change waiting for a second person.
    public bool? PendingIsOn { get; private set; }
    public string? PendingEnvironment { get; private set; }
    public string? PendingProgrammeScope { get; private set; }
    public string? PendingProductScope { get; private set; }
    public string? PendingApprovalReference { get; private set; }
    public string? PendingReason { get; private set; }
    public Guid? PendingRequestedByUserId { get; private set; }
    public string? PendingRequestedByName { get; private set; }
    public DateTime? PendingRequestedAt { get; private set; }
    public ActivationPhase? PendingPhase { get; private set; }
    public string? PendingBranchScope { get; private set; }
    public string? PendingFacilityScope { get; private set; }
    public decimal? PendingMaxAmountPerPosting { get; private set; }
    public int? PendingMaxPostingsPerDay { get; private set; }

    /// <summary>
    /// Goes up by one on every change and is the row's concurrency token: two people approving the
    /// same request at the same moment both read revision N, and only the first save that still finds
    /// N in the database lands. It is also what an approver confirms they saw, so a request withdrawn
    /// and replaced while the page was open is not approved by mistake.
    /// </summary>
    public int Revision { get; private set; }

    private readonly List<FinancialSwitchChange> _changes = [];
    public IReadOnlyCollection<FinancialSwitchChange> Changes => _changes.AsReadOnly();

    public bool HasPendingChange => PendingIsOn.HasValue;

    private FinancialSwitch() { }

    /// <summary>A new switch, off, with no scope. Used by the seeder.</summary>
    public static FinancialSwitch Register(string name, string description, string deactivationProcedure)
    {
        var sw = new FinancialSwitch
        {
            Name = name.Trim(),
            Description = description.Trim(),
            DeactivationProcedure = deactivationProcedure.Trim(),
            IsOn = false,
            Revision = 1,
        };
        sw._changes.Add(FinancialSwitchChange.Record(sw, FinancialSwitchChangeAction.Registered,
            isOnBefore: false, isOnAfter: false, environment: null, programmeScope: null, productScope: null,
            approvalReference: null, reason: "Registered off by the system.", actorUserId: null, actorName: "System Seeder",
            requestedByUserId: null));
        return sw;
    }

    /// <summary>
    /// The maker step: asks for the switch to be on or off, in <paramref name="environment"/>, for the
    /// given programmes and products (blank for all). Turning on needs the bank's approval reference.
    /// <paramref name="activation"/> asks for an activation phase (CRMS-LR-020 §11); <paramref name="productionControls"/> is true
    /// on a host configured as production (Servicing:ReleaseControls:Production), where a phased switch moves one phase at a time.
    /// </summary>
    public Result RequestChange(
        bool turnOn,
        string environment,
        string? programmeScope,
        string? productScope,
        string? approvalReference,
        string reason,
        Guid requestedByUserId,
        string requestedByName,
        IEnumerable<string> requesterRoles,
        ActivationSettings? activation = null,
        bool productionControls = false)
    {
        if (HasPendingChange)
            return Result.Failure("A change to this switch is already waiting for approval. Approve, reject or withdraw it first.");
        if (requestedByUserId == Guid.Empty)
            return Result.Failure("Sign in again to request a change.");
        if (!FinancialControlRoles.CanControl(requesterRoles))
            return Result.Failure("Only a system administrator or a risk manager can request a change to a financial switch.");
        if (string.IsNullOrWhiteSpace(environment))
            return Result.Failure("The environment is required.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for the change; it is kept in the switch's history.");
        if (turnOn && string.IsNullOrWhiteSpace(approvalReference))
            return Result.Failure("Turning a financial switch on needs the bank's approval reference.");

        var programmes = NormaliseProgrammeScope(programmeScope);
        var products = NormaliseScope(productScope);
        var env = environment.Trim();

        var phaseCheck = CheckActivation(turnOn, env, programmes, products, activation, productionControls);
        if (phaseCheck.IsFailure)
            return phaseCheck;
        var phase = turnOn ? activation?.Phase : null;
        var branches = turnOn ? NormaliseScope(activation?.BranchScope) : null;
        var facilities = turnOn ? NormaliseScope(activation?.FacilityScope) : null;
        var maxAmount = turnOn ? activation?.MaxAmountPerPosting : null;
        var maxPerDay = turnOn ? activation?.MaxPostingsPerDay : null;

        var unchanged = turnOn == IsOn
            && (!turnOn || (string.Equals(env, Environment, StringComparison.OrdinalIgnoreCase)
                && programmes == ProgrammeScope && products == ProductScope
                && phase == Phase && branches == BranchScope && facilities == FacilityScope
                && maxAmount == MaxAmountPerPosting && maxPerDay == MaxPostingsPerDay));
        if (unchanged)
            return Result.Failure(IsOn ? "The switch is already on with that scope." : "The switch is already off.");

        PendingIsOn = turnOn;
        PendingEnvironment = env;
        PendingProgrammeScope = turnOn ? programmes : null;
        PendingProductScope = turnOn ? products : null;
        PendingApprovalReference = string.IsNullOrWhiteSpace(approvalReference) ? null : approvalReference.Trim();
        PendingReason = reason.Trim();
        PendingRequestedByUserId = requestedByUserId;
        PendingRequestedByName = requestedByName;
        PendingRequestedAt = DateTime.UtcNow;
        PendingPhase = phase;
        PendingBranchScope = branches;
        PendingFacilityScope = facilities;
        PendingMaxAmountPerPosting = maxAmount;
        PendingMaxPostingsPerDay = maxPerDay;
        Revision++;

        _changes.Add(FinancialSwitchChange.Record(this, FinancialSwitchChangeAction.Requested,
            IsOn, turnOn, PendingEnvironment, PendingProgrammeScope, PendingProductScope, PendingApprovalReference,
            PendingReason, requestedByUserId, requestedByName, requestedByUserId, PendingActivation()));
        return Result.Success();
    }

    /// <summary>
    /// The checker step. The approver must be someone other than the requester and must hold a
    /// checker role; an administrator cannot approve their own request. <paramref name="expectedRevision"/>
    /// is the revision the approver was shown, when known.
    /// </summary>
    public Result Approve(Guid approvedByUserId, string approvedByName, IEnumerable<string> approverRoles,
        string? notes = null, int? expectedRevision = null)
    {
        if (!HasPendingChange)
            return Result.Failure("There is no change waiting for approval on this switch.");
        if (expectedRevision is { } expected && expected != Revision)
            return Result.Failure("The request has changed since you opened it. Reload and check it again before approving.");
        if (approvedByUserId == Guid.Empty)
            return Result.Failure("Sign in again to approve a change.");
        if (approvedByUserId == PendingRequestedByUserId)
            return Result.Failure("The person who asked for a change cannot approve it. A second person must approve it.");
        if (!FinancialControlRoles.CanControl(approverRoles))
            return Result.Failure("Only a system administrator or a risk manager can approve a change to a financial switch.");

        var wasOn = IsOn;
        var now = DateTime.UtcNow;
        var turnOn = PendingIsOn!.Value;

        IsOn = turnOn;
        Environment = PendingEnvironment;
        ProgrammeScope = PendingProgrammeScope;
        ProductScope = PendingProductScope;
        ApprovalReference = PendingApprovalReference;
        Phase = turnOn ? PendingPhase : null;
        BranchScope = turnOn ? PendingBranchScope : null;
        FacilityScope = turnOn ? PendingFacilityScope : null;
        MaxAmountPerPosting = turnOn ? PendingMaxAmountPerPosting : null;
        MaxPostingsPerDay = turnOn ? PendingMaxPostingsPerDay : null;
        if (turnOn)
        {
            ActivatedAt = now;
            ActivatedByUserId = approvedByUserId;
            ActivatedByName = approvedByName;
        }
        else
        {
            DeactivatedAt = now;
            DeactivatedByUserId = approvedByUserId;
            DeactivatedByName = approvedByName;
        }

        var requester = PendingRequestedByUserId;
        var reason = string.IsNullOrWhiteSpace(notes) ? PendingReason : $"{PendingReason} | Approver: {notes.Trim()}";
        ClearPending();
        Revision++;

        _changes.Add(FinancialSwitchChange.Record(this, FinancialSwitchChangeAction.Approved,
            wasOn, IsOn, Environment, ProgrammeScope, ProductScope, ApprovalReference, reason,
            approvedByUserId, approvedByName, requester, CurrentActivation()));
        return Result.Success();
    }

    /// <summary>A checker turns the request down. Same people rule as approving.</summary>
    public Result Reject(Guid rejectedByUserId, string rejectedByName, IEnumerable<string> rejecterRoles, string reason,
        int? expectedRevision = null)
    {
        if (!HasPendingChange)
            return Result.Failure("There is no change waiting for approval on this switch.");
        if (expectedRevision is { } expected && expected != Revision)
            return Result.Failure("The request has changed since you opened it. Reload and check it again.");
        if (rejectedByUserId == PendingRequestedByUserId)
            return Result.Failure("Withdraw your own request instead of rejecting it.");
        if (!FinancialControlRoles.CanControl(rejecterRoles))
            return Result.Failure("Only a system administrator or a risk manager can reject a change to a financial switch.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the change.");

        Revision++;
        _changes.Add(FinancialSwitchChange.Record(this, FinancialSwitchChangeAction.Rejected,
            IsOn, PendingIsOn!.Value, PendingEnvironment, PendingProgrammeScope, PendingProductScope, PendingApprovalReference,
            reason.Trim(), rejectedByUserId, rejectedByName, PendingRequestedByUserId, PendingActivation()));
        ClearPending();
        return Result.Success();
    }

    /// <summary>The requester takes their own request back.</summary>
    public Result Withdraw(Guid userId, string userName)
    {
        if (!HasPendingChange)
            return Result.Failure("There is no change waiting for approval on this switch.");
        if (userId != PendingRequestedByUserId)
            return Result.Failure("Only the person who asked for the change can withdraw it.");

        Revision++;
        _changes.Add(FinancialSwitchChange.Record(this, FinancialSwitchChangeAction.Withdrawn,
            IsOn, PendingIsOn!.Value, PendingEnvironment, PendingProgrammeScope, PendingProductScope, PendingApprovalReference,
            "Withdrawn by the requester.", userId, userName, userId, PendingActivation()));
        ClearPending();
        return Result.Success();
    }

    /// <summary>
    /// Whether the switch is on for this environment, programme and product. A switch limited to some
    /// programmes (or products) is off for a caller that names none: a scoped pilot never leaks into
    /// work that cannot say which programme it belongs to.
    /// </summary>
    public bool AppliesTo(string environment, string? programme, string? product) =>
        IsOn
        // A switch in shadow reads off everywhere: shadow posts nothing (CRMS-LR-020 §11 phase 1).
        && Phase != ActivationPhase.Shadow
        && string.Equals(Environment, environment?.Trim(), StringComparison.OrdinalIgnoreCase)
        && ScopesAllow(ProgrammeScope, ProductScope, programme, product);

    /// <summary>Whether the switch is in shadow for this environment, programme and product: it reads off, and the posting
    /// orchestrator records what it would have posted instead.</summary>
    public bool IsShadowFor(string environment, string? programme, string? product) =>
        IsOn
        && Phase == ActivationPhase.Shadow
        && string.Equals(Environment, environment?.Trim(), StringComparison.OrdinalIgnoreCase)
        && ScopesAllow(ProgrammeScope, ProductScope, programme, product);

    /// <summary>The phase the switch is in now: Disabled when off, General for one turned on before phases existed.</summary>
    public ActivationPhase EffectivePhase => !IsOn ? ActivationPhase.Disabled : Phase ?? ActivationPhase.General;

    /// <summary>Whether the switch carries a pilot's facility list, branch list or limits that only the posting
    /// orchestrator can check.</summary>
    public bool HasPilotLimits =>
        IsOn && Phase is ActivationPhase.Pilot or ActivationPhase.ControlledExpansion
        && (BranchScope is not null || FacilityScope is not null || MaxAmountPerPosting is not null || MaxPostingsPerDay is not null);

    /// <summary>
    /// Why a posting falls outside this switch's pilot scope or limits, or null when it is inside (or the switch has no
    /// pilot limits). <paramref name="branch"/> is matched against the branch scope by id or by name; the facility by its
    /// reference; <paramref name="postingsToday"/> counts the postings already raised today that need this switch, or null
    /// when the daily limit is not being checked (a send re-checks scope, not the count it was raised under).
    /// </summary>
    public string? PilotRefusal(IEnumerable<string?> branch, string facilityReference, decimal amount, int? postingsToday)
    {
        if (!IsOn || Phase is not (ActivationPhase.Pilot or ActivationPhase.ControlledExpansion))
            return null;
        var label = FinancialSwitchNames.Find(Name)?.Label ?? Name;
        if (FacilityScope is not null && !SplitScope(FacilityScope).Contains(facilityReference.Trim().ToUpperInvariant()))
            return $"{facilityReference} is not in the {label} pilot's facility list.";
        if (BranchScope is not null)
        {
            var allowed = SplitScope(BranchScope);
            if (!branch.Where(b => !string.IsNullOrWhiteSpace(b)).Any(b => allowed.Contains(b!.Trim().ToUpperInvariant())))
                return $"{facilityReference}'s branch is not in the {label} pilot's branches.";
        }
        if (MaxAmountPerPosting is { } most && amount > most)
            return $"{amount:N2} is above the {label} pilot's limit of {most:N2} for one posting.";
        if (MaxPostingsPerDay is { } perDay && postingsToday is { } today && today >= perDay)
            return $"The {label} pilot's limit of {perDay} posting(s) a day is reached.";
        return null;
    }

    /// <summary>
    /// The phase rules (CRMS-LR-020 §11): a phase only on a switch that posts money; a pilot only with a scope; branch,
    /// facility and limits only in a pilot or controlled expansion; and in production a phased switch is turned on one phase
    /// forward at a time, never straight to general (no automatic or skipped expansion).
    /// </summary>
    private Result CheckActivation(bool turnOn, string environment, string? programmes, string? products, ActivationSettings? activation,
        bool productionControls)
    {
        if (!turnOn)
            return Result.Success();
        var phased = FinancialSwitchNames.IsActivationPhased(Name);
        if (activation is null)
        {
            if (phased && productionControls)
                return Result.Failure("In production this switch is turned on one activation phase at a time. Choose the phase.");
            return Result.Success();
        }
        if (!phased)
            return Result.Failure("Only a switch that lets money be posted has activation phases. Turn this one on without a phase.");
        if (activation.Phase == ActivationPhase.Disabled)
            return Result.Failure("Phase 0 is off. Ask for the switch to be turned off instead.");

        var limited = activation.Phase is ActivationPhase.Pilot or ActivationPhase.ControlledExpansion;
        var branches = NormaliseScope(activation.BranchScope);
        var facilities = NormaliseScope(activation.FacilityScope);
        if (!limited && (branches is not null || facilities is not null || activation.MaxAmountPerPosting is not null || activation.MaxPostingsPerDay is not null))
            return Result.Failure("Branches, facilities and limits belong to a pilot or a controlled expansion only.");
        if (activation.Phase == ActivationPhase.Pilot && programmes is null && products is null && branches is null && facilities is null)
            return Result.Failure("A pilot must be limited: name at least one programme, product, branch or facility.");
        if (activation.MaxAmountPerPosting is <= 0)
            return Result.Failure("The limit for one posting must be more than zero.");
        if (activation.MaxPostingsPerDay is <= 0)
            return Result.Failure("The limit of postings a day must be at least one.");

        if (productionControls)
        {
            var current = string.Equals(Environment, environment, StringComparison.OrdinalIgnoreCase) ? EffectivePhase : ActivationPhase.Disabled;
            if ((int)activation.Phase > (int)current + 1)
                return Result.Failure(
                    $"In production a switch moves forward one phase at a time. It is at {ReleaseEnvironments.Label(current)}; " +
                    $"the next step is {ReleaseEnvironments.Label(current + 1)}.");
        }
        return Result.Success();
    }

    private FinancialSwitchActivationRecord PendingActivation() =>
        new(PendingPhase, PendingBranchScope, PendingFacilityScope, PendingMaxAmountPerPosting, PendingMaxPostingsPerDay);

    private FinancialSwitchActivationRecord CurrentActivation() =>
        new(Phase, BranchScope, FacilityScope, MaxAmountPerPosting, MaxPostingsPerDay);

    /// <summary>
    /// Whether a switch limited to <paramref name="programmeScope"/> and <paramref name="productScope"/> (null for no
    /// limit) applies to this programme and product. Programmes are compared by their canonical switch code
    /// (<see cref="SwitchProgrammes.Canonical"/>), so a scope of RHSHF covers an RH-SHF case whose portal programme code
    /// is RH-SHF-DRY-2026. A limited scope is off for a caller that names no programme (or product).
    /// </summary>
    public static bool ScopesAllow(string? programmeScope, string? productScope, string? programme, string? product)
    {
        if (programmeScope is not null)
        {
            var wanted = SwitchProgrammes.Canonical(programme);
            if (wanted is null || !SplitScope(programmeScope).Any(s => SwitchProgrammes.Canonical(s) == wanted))
                return false;
        }
        return ScopeAllows(productScope, product);
    }

    public IReadOnlyList<string> ProgrammeScopeList => SplitScope(ProgrammeScope);
    public IReadOnlyList<string> ProductScopeList => SplitScope(ProductScope);

    private void ClearPending()
    {
        PendingIsOn = null;
        PendingEnvironment = null;
        PendingProgrammeScope = null;
        PendingProductScope = null;
        PendingApprovalReference = null;
        PendingReason = null;
        PendingRequestedByUserId = null;
        PendingRequestedByName = null;
        PendingRequestedAt = null;
        PendingPhase = null;
        PendingBranchScope = null;
        PendingFacilityScope = null;
        PendingMaxAmountPerPosting = null;
        PendingMaxPostingsPerDay = null;
    }

    private static bool ScopeAllows(string? scope, string? value)
    {
        if (scope is null) return true;
        if (string.IsNullOrWhiteSpace(value)) return false;
        return SplitScope(scope).Contains(value.Trim().ToUpperInvariant());
    }

    private static IReadOnlyList<string> SplitScope(string? scope) =>
        scope is null ? [] : scope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>"rhshf, CPF ,rhshf" becomes "CPF,RHSHF"; blank becomes null (no limit).</summary>
    public static string? NormaliseScope(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope)) return null;
        var codes = scope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        return codes.Count == 0 ? null : string.Join(",", codes);
    }

    /// <summary>As <see cref="NormaliseScope"/>, with each programme stored as its canonical switch code:
    /// "RH-SHF-DRY-2026, namp" becomes "NAMP,RHSHF".</summary>
    public static string? NormaliseProgrammeScope(string? scope) =>
        NormaliseScope(scope is null ? null : string.Join(",",
            scope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(SwitchProgrammes.Canonical)));
}

/// <summary>
/// The one programme code a financial switch is scoped by, on every track: RHSHF, NAMP or CORPORATE, as Admin >
/// Financial Controls shows them (a later programme such as CPF keeps its own code). A switch is always read through
/// this, never through a programme code as a case or the portal spells it (an RH-SHF case carries the portal's
/// programme code, such as RH-SHF-DRY-2026), so a switch scoped before a facility exists reads the same after.
/// </summary>
public static class SwitchProgrammes
{
    public const string Rhshf = "RHSHF";
    public const string Namp = "NAMP";
    public const string Corporate = "CORPORATE";
    /// <summary>Cooperative Production Financing (CRMS-LR-019 slice A). A specific CPF programme (CPF-ONION-2027) falls under it.</summary>
    public const string Cpf = "CPF";
    /// <summary>The NAPEIFP energy-asset programme (CRMS-LR-019 slice B), in the same way.</summary>
    public const string Napeifp = "NAPEIFP";

    /// <summary>The canonical code for a programme as written anywhere; null for none.</summary>
    public static string? Canonical(string? programme)
    {
        if (string.IsNullOrWhiteSpace(programme)) return null;
        var code = programme.Trim().ToUpperInvariant();
        var compact = new string(code.Where(char.IsLetterOrDigit).ToArray());
        if (compact.StartsWith(Rhshf, StringComparison.Ordinal)) return Rhshf;
        if (compact.StartsWith(Namp, StringComparison.Ordinal)) return Namp;
        if (compact == Corporate) return Corporate;
        if (compact.StartsWith(Cpf, StringComparison.Ordinal)) return Cpf;
        if (compact.StartsWith(Napeifp, StringComparison.Ordinal)) return Napeifp;
        return code;
    }

    /// <summary>The track's own programme, for a case whose facility does not yet say otherwise.</summary>
    public static string Of(FacilityTrack track) => track switch
    {
        FacilityTrack.Rhshf => Rhshf,
        FacilityTrack.Namp => Namp,
        FacilityTrack.Cpf => Cpf,
        FacilityTrack.Napeifp => Napeifp,
        _ => Corporate,
    };

    /// <summary>The programme a case or facility of this track carries, as its canonical switch code.</summary>
    public static string Of(FacilityTrack track, string? programme) => Canonical(programme) ?? Of(track);

    /// <summary>A facility's canonical switch programme; null when there is no facility.</summary>
    public static string? Of(CreditFacility? facility) => facility is null ? null : Of(facility.Track, facility.Programme);

    // ── Per-programme settings (CRMS-LR-013): posting account mappings, approval matrix rules, delegation scopes ──

    /// <summary>
    /// A programme code as a per-programme setting is keyed: trimmed and upper-cased, and a mere spelling of a generic
    /// programme (rh-shf, Rh Shf, corporate) is its canonical code. A specific programme (RH-SHF-DRY-2026) keeps its own
    /// code. Null for none.
    /// </summary>
    public static string? Specific(string? programme)
    {
        if (string.IsNullOrWhiteSpace(programme)) return null;
        var code = programme.Trim().ToUpperInvariant();
        var compact = new string(code.Where(char.IsLetterOrDigit).ToArray());
        return compact is Rhshf or Namp or Corporate or Cpf or Napeifp ? compact : code;
    }

    /// <summary>
    /// The codes a per-programme setting is looked up under, most specific first: the programme's own code if it has
    /// one (RH-SHF-DRY-2026), then its canonical code (RHSHF). The caller falls back to its all-programmes setting
    /// after these. Empty for no programme.
    /// </summary>
    public static IReadOnlyList<string> LookupChain(string? programme)
    {
        var specific = Specific(programme);
        if (specific is null) return [];
        var canonical = Canonical(programme)!;
        return specific == canonical ? [canonical] : [specific, canonical];
    }

    /// <summary>
    /// How closely a setting keyed <paramref name="configured"/> fits this chain: 0 for the most specific code, 1 for
    /// the canonical one; null when it is for another programme (or for all programmes, which the caller handles).
    /// </summary>
    public static int? Rank(string? configured, IReadOnlyList<string> chain)
    {
        var key = Specific(configured);
        if (key is null) return null;
        for (var i = 0; i < chain.Count; i++)
            if (chain[i] == key) return i;
        return null;
    }

    /// <summary>
    /// Whether something raised for <paramref name="named"/> (an instruction, an approval, a delegation scope) belongs to
    /// <paramref name="programme"/>: the same specific programme, or the generic programme it falls under. A different
    /// specific programme of the same family (RH-SHF-DRY-2025 for RH-SHF-DRY-2026) does not.
    /// </summary>
    public static bool Covers(string? named, string? programme) => Rank(named, LookupChain(programme)) is not null;
}

/// <summary>
/// One line of a switch's history. Written once, never changed: requests, approvals, rejections and
/// withdrawals all add a row.
/// </summary>
public class FinancialSwitchChange : Entity
{
    public Guid FinancialSwitchId { get; private set; }
    public string SwitchName { get; private set; } = string.Empty;
    public FinancialSwitchChangeAction Action { get; private set; }
    public bool IsOnBefore { get; private set; }
    /// <summary>For a request or rejection, the state that was asked for; for an approval, the new state.</summary>
    public bool IsOnAfter { get; private set; }
    public string? Environment { get; private set; }
    public string? ProgrammeScope { get; private set; }
    public string? ProductScope { get; private set; }
    public string? ApprovalReference { get; private set; }
    public string? Reason { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    /// <summary>Who made the request this row decides; the same as the actor on a request.</summary>
    public Guid? RequestedByUserId { get; private set; }
    public DateTime OccurredAt { get; private set; }
    /// <summary>The switch's revision once this change was applied.</summary>
    public int Revision { get; private set; }

    // The activation phase, pilot scope and limits asked for or approved (CRMS-LR-020 SW-AUDIT); null before phases existed.
    public ActivationPhase? Phase { get; private set; }
    public string? BranchScope { get; private set; }
    public string? FacilityScope { get; private set; }
    public decimal? MaxAmountPerPosting { get; private set; }
    public int? MaxPostingsPerDay { get; private set; }

    private FinancialSwitchChange() { }

    internal static FinancialSwitchChange Record(FinancialSwitch sw, FinancialSwitchChangeAction action,
        bool isOnBefore, bool isOnAfter, string? environment, string? programmeScope, string? productScope,
        string? approvalReference, string? reason, Guid? actorUserId, string actorName, Guid? requestedByUserId,
        FinancialSwitchActivationRecord? activation = null)
    {
        var row = new FinancialSwitchChange
        {
            FinancialSwitchId = sw.Id,
            SwitchName = sw.Name,
            Action = action,
            IsOnBefore = isOnBefore,
            IsOnAfter = isOnAfter,
            Environment = environment,
            ProgrammeScope = programmeScope,
            ProductScope = productScope,
            ApprovalReference = approvalReference,
            Reason = reason,
            ActorUserId = actorUserId,
            ActorName = actorName,
            RequestedByUserId = requestedByUserId,
            OccurredAt = DateTime.UtcNow,
            // Always recorded after the switch's revision has moved on: the revision this change produced.
            Revision = sw.Revision,
            Phase = activation?.Phase,
            BranchScope = activation?.BranchScope,
            FacilityScope = activation?.FacilityScope,
            MaxAmountPerPosting = activation?.MaxAmountPerPosting,
            MaxPostingsPerDay = activation?.MaxPostingsPerDay,
        };
        row.SetAuditInfo(actorName, isNew: true);
        return row;
    }
}

/// <summary>The phase, pilot scope and limits a history row records.</summary>
internal sealed record FinancialSwitchActivationRecord(
    ActivationPhase? Phase, string? BranchScope, string? FacilityScope, decimal? MaxAmountPerPosting, int? MaxPostingsPerDay);

public enum FinancialSwitchChangeAction
{
    Registered,
    Requested,
    Approved,
    Rejected,
    Withdrawn,
}

/// <summary>Who may ask for and approve changes to financial switches and servicing policy.</summary>
public static class FinancialControlRoles
{
    public static readonly string[] Checkers = [Roles.SystemAdmin, Roles.RiskManager];

    public static bool CanControl(IEnumerable<string> roles) =>
        roles.Any(r => Checkers.Contains(r, StringComparer.Ordinal));
}
