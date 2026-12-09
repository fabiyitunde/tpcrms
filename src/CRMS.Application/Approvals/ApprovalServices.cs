using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Approvals;

/// <summary>
/// Reads the approval matrix in force and the escalation threshold, and says which stages an action
/// needs (CRMS-LR-012 A1: the one matrix, which the portal reads too).
/// </summary>
public interface IApprovalRouting
{
    Task<Result<ApprovalRoute>> RouteAsync(ApprovalActionType action, string? programme, decimal amount, CancellationToken ct = default);
    /// <summary>Every stage's amount limit; null where BOA has set none.</summary>
    Task<IReadOnlyDictionary<ApprovalStage, decimal?>> LimitsAsync(CancellationToken ct = default);
}

public class ApprovalRouting : IApprovalRouting
{
    private readonly IApprovalRepository _repo;
    private readonly IServicingPolicy _policy;
    private readonly TimeProvider _clock;

    public ApprovalRouting(IApprovalRepository repo, IServicingPolicy policy, TimeProvider? clock = null)
    {
        _repo = repo;
        _policy = policy;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<Result<ApprovalRoute>> RouteAsync(ApprovalActionType action, string? programme, decimal amount, CancellationToken ct = default)
    {
        var matrix = await _repo.GetMatrixInForceAsync(_clock.GetUtcNow().UtcDateTime, ct);
        if (matrix is null)
            return Result.Failure<ApprovalRoute>("No approval matrix is in force, so nothing can be routed. An administrator must have one approved.");
        // An action the version in force does not name at all is routed by its seeded default rule, read here and
        // never written as a version; any version an administrator proposes and a second person approves replaces it.
        var (rule, _) = matrix.FindOrDefault(action, programme, amount);
        if (rule is null)
            return Result.Failure<ApprovalRoute>($"The approval matrix v{matrix.Version} has no rule for {ApprovalRoles.Label(action)} at this amount.");

        var threshold = await _policy.GetAsync<decimal?>(ServicingPolicyKeys.ApprovalEscalationThreshold, ct);
        var stages = rule.Stages;
        var escalated = false;
        // Unset means no escalation by amount: BOA has not chosen the figure yet.
        if (threshold is { } limit && stages.Count > 0 && stages.Count < ApprovalRoles.AllStages.Count && amount > limit)
        {
            stages = ApprovalRoles.AllStages;
            escalated = true;
        }
        return Result.Success(new ApprovalRoute(stages, matrix.Version, escalated, threshold, rule.EvidenceRequired));
    }

    public async Task<IReadOnlyDictionary<ApprovalStage, decimal?>> LimitsAsync(CancellationToken ct = default)
    {
        var limits = new Dictionary<ApprovalStage, decimal?>();
        // Sequential: one DbContext.
        foreach (var stage in ApprovalRoles.AllStages)
            limits[stage] = await _policy.GetAsync<decimal?>(ServicingPolicyKeys.ApprovalLimitKey(stage), ct);
        return limits;
    }
}

/// <summary>Who someone is for the approval engine, read from the database at the moment it matters.</summary>
public interface IApprovalAuthorityReader
{
    Task<ApprovalAuthority> ReadAsync(Guid userId, string userName, CancellationToken ct = default);
}

public class ApprovalAuthorityReader : IApprovalAuthorityReader
{
    private readonly IRoleRepository _roles;
    private readonly IApprovalRepository _repo;
    private readonly IApprovalRouting _routing;

    public ApprovalAuthorityReader(IRoleRepository roles, IApprovalRepository repo, IApprovalRouting routing)
    {
        _roles = roles;
        _repo = repo;
        _routing = routing;
    }

    public async Task<ApprovalAuthority> ReadAsync(Guid userId, string userName, CancellationToken ct = default)
    {
        var roles = (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();
        var delegations = await _repo.GetDelegationsForDelegateAsync(userId, ct);
        var limits = await _routing.LimitsAsync(ct);
        return new ApprovalAuthority(userId, userName, roles, delegations, limits);
    }
}

/// <summary>Which programme a loan belongs to, for routing and for keeping programmes apart.</summary>
public static class ApprovalProgrammes
{
    public static string Of(CreditFacility facility) =>
        // Its own programme code when it has one (RH-SHF-DRY-2026), else the track's canonical code; matched against
        // rules, mappings and delegations through SwitchProgrammes.LookupChain (own code, canonical, then all).
        SwitchProgrammes.Specific(facility.Programme) ?? SwitchProgrammes.Of(facility.Track);
}

// ── The approval gate: what posting asks before it moves money ─────────────────────────────────

public enum ApprovalGateOutcome
{
    /// <summary>Every required decision is there, on this version, by different people, for this amount and loan.</summary>
    Eligible,
    NotEnabled,
    NotFound,
    NotApproved,
    Mismatch,
    /// <summary>Approved, but the loan has an open reconciliation difference: hold the posting.</summary>
    ReconciliationHold,
    AlreadyExecuted,
}

public sealed record ApprovalGateResult(
    ApprovalGateOutcome Outcome,
    IReadOnlyList<string> Problems,
    Guid? RequestId = null,
    int? Version = null,
    int? MatrixVersion = null,
    Guid? FinalDecisionId = null)
{
    public bool IsEligible => Outcome == ApprovalGateOutcome.Eligible;
}

/// <summary>
/// The posting side's own check of an approval (CRMS-LR-012 §13, STG-6). The engine never posts; the
/// posting orchestrator calls this with what it is about to post and posts only on Eligible. It reads
/// the request afresh and checks every decision itself rather than trusting the request's status.
/// </summary>
public interface IApprovalGate
{
    Task<ApprovalGateResult> VerifyAsync(Guid requestId, int version, decimal amount, Guid facilityId,
        ApprovalActionType? action = null, CancellationToken ct = default, string? executionKey = null);

    /// <summary>
    /// After <see cref="VerifyAsync"/> passes, marks the approval as used by this posting, once. A second
    /// posting with another key is refused; the same key again is answered as already done.
    /// </summary>
    Task<Result> ClaimExecutionAsync(Guid requestId, int version, string executionKey, CancellationToken ct = default);
}

public class ApprovalGate : IApprovalGate
{
    private readonly IApprovalRepository _repo;
    private readonly IFinancialSwitches _switches;
    private readonly ILoanServicingRepository _servicing;
    private readonly TimeProvider _clock;

    public ApprovalGate(IApprovalRepository repo, IFinancialSwitches switches, ILoanServicingRepository servicing, TimeProvider? clock = null)
    {
        _repo = repo;
        _switches = switches;
        _servicing = servicing;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApprovalGateResult> VerifyAsync(Guid requestId, int version, decimal amount, Guid facilityId,
        ApprovalActionType? action = null, CancellationToken ct = default, string? executionKey = null)
    {
        var r = await _repo.ReadRequestAsync(requestId, ct);
        if (r is null)
            return new(ApprovalGateOutcome.NotFound, ["There is no approval request with that id."]);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.ApprovalEngineEnabled, r.Programme, null, ct))
            return new(ApprovalGateOutcome.NotEnabled, ["The money approval engine is off, so no approval can be relied on."], r.Id);

        var problems = new List<string>();
        if (r.Status != ApprovalRequestStatus.Approved)
            problems.Add($"The request is {r.Status.ToString().ToLowerInvariant()}, not approved.");
        if (r.Version != version)
            problems.Add($"The posting names version {version}, but the request is at version {r.Version}.");
        if (r.Amount != amount)
            problems.Add($"The posting is for {amount:N2}, but {r.Amount:N2} was approved.");
        if (r.FacilityId != facilityId)
            problems.Add("The posting is for a different loan from the one approved.");
        if (action is { } a && r.ActionType != a)
            problems.Add($"The approval is for {ApprovalRoles.Label(r.ActionType)}, not {ApprovalRoles.Label(a)}.");

        var sealedVersion = r.VersionRow(version);
        if (sealedVersion is null)
        {
            problems.Add($"Version {version} of the request was never submitted.");
        }
        else
        {
            // Every stage the version needs, decided positively on that version.
            var decisions = r.DecisionsOn(version);
            var signers = new List<Guid>();
            foreach (var stage in sealedVersion.RequiredStages)
            {
                var d = decisions.LastOrDefault(x => x.Stage == stage);
                if (d is null || !d.IsPositive)
                {
                    problems.Add($"The {ApprovalRoles.Label(stage)} decision is missing on version {version}.");
                    continue;
                }
                if (d.EvidenceFingerprint != sealedVersion.EvidenceFingerprint)
                    problems.Add($"The {ApprovalRoles.Label(stage)} decision was made on different evidence.");
                if (d.CarriedFromDecisionId is null && (d.Amount != sealedVersion.Amount || d.FacilityId != sealedVersion.FacilityId))
                    problems.Add($"The {ApprovalRoles.Label(stage)} decision was made on a different amount or loan.");
                if (d.MatrixVersion != sealedVersion.MatrixVersion)
                    problems.Add($"The {ApprovalRoles.Label(stage)} decision was routed by a different matrix version.");
                signers.Add(d.DeciderUserId);
                if (d.ActingForUserId is { } absent) signers.Add(absent);
            }
            if (signers.Contains(r.RequestedByUserId))
                problems.Add("The person who raised the request signed it.");
            if (signers.Distinct().Count() != signers.Count)
                problems.Add("The same person signed more than one stage.");
            if (sealedVersion.Amount != r.Amount || sealedVersion.FacilityId != r.FacilityId)
                problems.Add("The request no longer matches the version that was approved.");
        }

        if (problems.Count > 0)
        {
            var mismatch = r.Status == ApprovalRequestStatus.Approved;
            return new(mismatch ? ApprovalGateOutcome.Mismatch : ApprovalGateOutcome.NotApproved, problems, r.Id, r.Version, r.MatrixVersion);
        }

        // The posting that claimed the approval re-checks it before each send (CRMS-LR-013): its own claim is not a second use.
        if (r.ExecutionClaimKey is not null && r.ExecutionClaimKey != executionKey)
            return new(ApprovalGateOutcome.AlreadyExecuted, [$"This approval was already used by posting {r.ExecutionClaimKey}."],
                r.Id, r.Version, r.MatrixVersion, r.FinalDecisionId);

        // A loan whose CRMS record and core banking disagree is held, whatever the approval (MC-024),
        // except for the difference this request itself resolves.
        // Releasing an unposted repayment reservation moves no money and is how an over-cap difference is cured: never held.
        // Giving a reversed grain offset's tonnes back to the batch moves no money either (CRMS-LR-009).
        if (r.ActionType is not (ApprovalActionType.NoMoneyExceptionResolution or ApprovalActionType.ReservationRelease
            or ApprovalActionType.ReversedGrainRelease or ApprovalActionType.CorrectionCancellation))
        {
            var exceptions = (await _servicing.GetExceptionsAsync(r.FacilityId, ct)).ToList();
            // A NAPEIFP subsidy's own differences are filed on the subsidy, not the loan (they hold nothing else), but they do hold
            // the treatment that would apply that subsidy to the loan (CRMS-LR-019 NAP-SUBSIDY).
            if (r.ActionType == ApprovalActionType.ProgrammeSubsidyTreatment
                && Domain.Aggregates.Programmes.ProgrammeSubsidy.SubsidyIdOfTreatmentSource(r.SourceTransactionId) is { } subsidyId)
                exceptions.AddRange(await _servicing.GetExceptionsAsync(subsidyId, ct));
            var open = exceptions
                .Where(e => e.Status == ServicingExceptionStatus.Open && e.Id.ToString() != r.SubjectReference
                            && ServicingReconciliationRules.HoldsMoney(e.ExceptionType)
                            // A grain allocation's own differences hold its tonnes, not the loan (CRMS-LR-007).
                            && !ServicingExceptionScopes.QuantityScoped(e.ExceptionType))
                .ToList();
            if (open.Count > 0)
                return new(ApprovalGateOutcome.ReconciliationHold,
                    open.Select(e => $"The loan has an open reconciliation difference: {e.ExceptionType} ({e.Expected} against {e.Actual}).").ToList(),
                    r.Id, r.Version, r.MatrixVersion, r.FinalDecisionId);
        }

        return new(ApprovalGateOutcome.Eligible, [], r.Id, r.Version, r.MatrixVersion, r.FinalDecisionId);
    }

    public async Task<Result> ClaimExecutionAsync(Guid requestId, int version, string executionKey, CancellationToken ct = default)
    {
        var r = await _repo.GetRequestAsync(requestId, ct);
        if (r is null)
            return Result.Failure("There is no approval request with that id.");
        if (r.Version != version)
            return Result.Failure($"The request is at version {r.Version}, not {version}.");
        var claimed = r.ClaimExecution(executionKey, "Posting orchestrator", _clock.GetUtcNow().UtcDateTime);
        if (claimed.IsFailure)
            return claimed;
        return await _repo.TrySaveAsync(ct)
            ? Result.Success()
            : Result.Failure("Another posting claimed this approval at the same moment.");
    }
}
