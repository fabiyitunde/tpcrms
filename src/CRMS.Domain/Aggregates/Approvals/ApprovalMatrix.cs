using System.Text.Json;
using System.Text.Json.Serialization;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Aggregates.Approvals;

/// <summary>The role each approval stage needs, and plain names for them.</summary>
public static class ApprovalRoles
{
    public static readonly IReadOnlyList<ApprovalStage> AllStages =
    [
        ApprovalStage.InternalControlMaker,
        ApprovalStage.InternalControlChecker,
        ApprovalStage.FinancialControlMaker,
        ApprovalStage.FinancialControlChecker,
    ];

    public static readonly IReadOnlyList<string> All =
    [
        Roles.InternalControlMaker, Roles.InternalControlChecker, Roles.FinancialControlMaker, Roles.FinancialControlChecker,
    ];

    /// <summary>
    /// The role a stage needs for this action. Every action uses the IC/FC roles, except booking and
    /// drawdowns (CRMS-LR-003 BD-02), whose checker is GM Finance: the booking request's maker is the
    /// officer who raises it, so a single FC checker stage, held by GM Finance, is the independent check.
    /// A matrix that adds stages to a booking adds them with their usual roles.
    /// </summary>
    public static string RoleFor(ApprovalStage stage, ApprovalActionType action) =>
        action is ApprovalActionType.FacilityBooking or ApprovalActionType.FacilityDrawdown
            && stage == ApprovalStage.FinancialControlChecker
            ? Roles.GMFinance
            : RoleFor(stage);

    /// <summary>Every stage some action lets a holder of these roles decide.</summary>
    public static IReadOnlyList<ApprovalStage> StagesHeldForAnyAction(IEnumerable<string> roles)
    {
        var held = roles.ToHashSet(StringComparer.Ordinal);
        return AllStages.Where(s => Enum.GetValues<ApprovalActionType>().Any(a => held.Contains(RoleFor(s, a)))).ToList();
    }

    public static string RoleFor(ApprovalStage stage) => stage switch
    {
        ApprovalStage.InternalControlMaker => Roles.InternalControlMaker,
        ApprovalStage.InternalControlChecker => Roles.InternalControlChecker,
        ApprovalStage.FinancialControlMaker => Roles.FinancialControlMaker,
        ApprovalStage.FinancialControlChecker => Roles.FinancialControlChecker,
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    public static ApprovalStage? StageFor(string role) => role switch
    {
        Roles.InternalControlMaker => ApprovalStage.InternalControlMaker,
        Roles.InternalControlChecker => ApprovalStage.InternalControlChecker,
        Roles.FinancialControlMaker => ApprovalStage.FinancialControlMaker,
        Roles.FinancialControlChecker => ApprovalStage.FinancialControlChecker,
        _ => null,
    };

    public static bool IsMaker(ApprovalStage stage) =>
        stage is ApprovalStage.InternalControlMaker or ApprovalStage.FinancialControlMaker;

    public static string Label(ApprovalStage stage) => stage switch
    {
        ApprovalStage.InternalControlMaker => "IC maker",
        ApprovalStage.InternalControlChecker => "IC checker",
        ApprovalStage.FinancialControlMaker => "FC maker",
        ApprovalStage.FinancialControlChecker => "FC checker",
        _ => stage.ToString(),
    };

    public static string Label(ApprovalActionType action) => action switch
    {
        ApprovalActionType.AutomaticCollection => "Automatic core banking collection",
        ApprovalActionType.GrainOffset => "Grain offset (money side)",
        ApprovalActionType.ManualCollectionMatch => "Manual matching of collection-account cash",
        ApprovalActionType.UnknownPostingResolution => "Resolving an unknown posting",
        ApprovalActionType.NoMoneyExceptionResolution => "Resolving an exception where no money moves",
        ApprovalActionType.SuspenseAllocation => "Suspense allocation",
        ApprovalActionType.Refund => "Refund",
        ApprovalActionType.Reversal => "Reversal",
        ApprovalActionType.Adjustment => "Adjustment",
        ApprovalActionType.SettlementCorrection => "Settlement correction",
        ApprovalActionType.ExcessValueResolution => "Excess-value resolution",
        ApprovalActionType.FacilityBooking => "Loan booking",
        ApprovalActionType.FacilityDrawdown => "Facility drawdown",
        ApprovalActionType.HistoricalFacilityLink => "Linking an existing core banking loan",
        ApprovalActionType.ReservationRelease => "Releasing a repayment reservation",
        ApprovalActionType.ReversedGrainRelease => "Releasing a reversed grain offset's tonnes",
        ApprovalActionType.CorrectionCancellation => "Cancelling an unposted money instruction",
        ApprovalActionType.HistoricalOpeningCertification => "Certifying a historical opening balance",
        ApprovalActionType.ProgrammeCreditApproval => "Approving programme financing (CPF, NAPEIFP)",
        ApprovalActionType.ProgrammeSubsidyTreatment => "Applying a confirmed REA subsidy to loan principal (NAPEIFP)",
        ApprovalActionType.ReleaseGateSignOff => "Signing off a release gate",
        ApprovalActionType.ProductionActivationSignOff => "Signing off production activation (gate G8)",
        _ => action.ToString(),
    };

    /// <summary>"FinancialControlMaker,FinancialControlChecker" for storage; always in stage order.</summary>
    public static string ToCsv(IEnumerable<ApprovalStage> stages) =>
        string.Join(",", stages.Distinct().OrderBy(s => s).Select(s => s.ToString()));

    public static IReadOnlyList<ApprovalStage> FromCsv(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Enum.Parse<ApprovalStage>).OrderBy(s => s).ToList();

    /// <summary>Upper-case, trimmed; blank is null (any programme).</summary>
    public static string? NormaliseProgramme(string? programme) =>
        string.IsNullOrWhiteSpace(programme) ? null : programme.Trim().ToUpperInvariant();
}

/// <summary>
/// One line of the approval matrix: for an action, in a programme (null for any), for an amount from
/// <see cref="MinAmount"/> (inclusive) up to <see cref="MaxAmount"/> (exclusive; null for no upper
/// bound), these stages, in stage order.
/// </summary>
public sealed record ApprovalMatrixRule(
    ApprovalActionType Action,
    string? Programme,
    decimal MinAmount,
    decimal? MaxAmount,
    IReadOnlyList<ApprovalStage> Stages,
    bool EvidenceRequired = true)
{
    public bool Covers(decimal amount) => amount >= MinAmount && (MaxAmount is null || amount < MaxAmount);
}

/// <summary>
/// One version of the single approval matrix (CRMS-LR-012 A1, A2, MATRIX). The whole table is one
/// version: an administrator proposes the next one, a different person approves it, and the version in
/// force is the highest approved one whose effective date has passed. Approved versions are never
/// edited, so every request can say which version it was routed by.
/// </summary>
public class ApprovalMatrixVersion : AggregateRoot
{
    public int Version { get; private set; }
    public DateTime EffectiveFrom { get; private set; }
    public ApprovalMatrixStatus Status { get; private set; }
    public string RulesJson { get; private set; } = "[]";
    public string? Reason { get; private set; }

    public Guid? MakerUserId { get; private set; }
    public string MakerName { get; private set; } = string.Empty;
    public DateTime? SubmittedAt { get; private set; }
    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? RejectionReason { get; private set; }
    public DateTime? SupersededAt { get; private set; }
    public int? SupersededByVersion { get; private set; }

    /// <summary>Concurrency token, up by one on every change.</summary>
    public int Revision { get; private set; }

    private ApprovalMatrixVersion() { }

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true,
    };

    public IReadOnlyList<ApprovalMatrixRule> Rules =>
        JsonSerializer.Deserialize<List<ApprovalMatrixRule>>(RulesJson, Json) ?? [];

    public static string Serialise(IEnumerable<ApprovalMatrixRule> rules) => JsonSerializer.Serialize(rules.ToList(), Json);

    /// <summary>
    /// The starting matrix proposed on CRMSQA#16 (A2), for BOA to confirm or change: automatic
    /// collections need no manual stage; grain offset and resolving an unknown posting or a no-money
    /// exception need the FC maker and FC checker; manual matching of collection-account cash needs the
    /// IC maker and IC checker; suspense allocation, refund, reversal, adjustment, settlement correction
    /// and excess-value resolution need all four in order; releasing an unposted repayment reservation (CRMS-LR-011) needs
    /// the FC maker and FC checker, as does releasing a reversed grain offset's held tonnes (CRMS-LR-009). Any amount, any
    /// programme.
    /// </summary>
    public static IReadOnlyList<ApprovalMatrixRule> StartingRules()
    {
        IReadOnlyList<ApprovalStage> fc = [ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker];
        IReadOnlyList<ApprovalStage> ic = [ApprovalStage.InternalControlMaker, ApprovalStage.InternalControlChecker];
        var all = ApprovalRoles.AllStages;
        return
        [
            new(ApprovalActionType.AutomaticCollection, null, 0m, null, [], EvidenceRequired: false),
            new(ApprovalActionType.GrainOffset, null, 0m, null, fc),
            new(ApprovalActionType.ManualCollectionMatch, null, 0m, null, ic),
            new(ApprovalActionType.UnknownPostingResolution, null, 0m, null, fc),
            new(ApprovalActionType.NoMoneyExceptionResolution, null, 0m, null, fc),
            new(ApprovalActionType.SuspenseAllocation, null, 0m, null, all),
            new(ApprovalActionType.Refund, null, 0m, null, all),
            new(ApprovalActionType.Reversal, null, 0m, null, all),
            new(ApprovalActionType.Adjustment, null, 0m, null, all),
            new(ApprovalActionType.SettlementCorrection, null, 0m, null, all),
            new(ApprovalActionType.ExcessValueResolution, null, 0m, null, all),
            // CRMS-LR-011: freeing the room an unposted repayment reservation holds. No money moves; Financial Control, who
            // post the reservations, release them, the requester never being one of the two (default until BOA confirms).
            new(ApprovalActionType.ReservationRelease, null, 0m, null, fc, EvidenceRequired: false),
            // CRMS-LR-009: a reversed grain offset's tonnes are held until Financial Control's maker and checker release them
            // for reallocation. No money moves (default until BOA confirms).
            new(ApprovalActionType.ReversedGrainRelease, null, 0m, null, fc, EvidenceRequired: false),
            // CRMS-LR-014 §5 Stage C: cancelling something that never reached core banking. No money moves; Financial Control's
            // maker and checker decide it, with the evidence of why (default until BOA confirms).
            new(ApprovalActionType.CorrectionCancellation, null, 0m, null, fc),
            // CRMS-LR-015 H-CERT: Internal Control then Financial Control, maker then checker, on the hashed snapshot. The snapshot,
            // its attributions and its core banking and GL reconciliation are the evidence, sealed by the CRMS (default until BOA
            // confirms).
            new(ApprovalActionType.HistoricalOpeningCertification, null, 0m, null, all, EvidenceRequired: false),
            // CRMS-LR-019 CPF-004, NAP-005: a programme application's financing (amount, legal borrower structure, member sub-limits).
            // The credit officer who raises it is never one of the two; Financial Control's maker checks it against the product policy
            // and the assessment, its checker approves. The adapter seals its own evidence on the request (default until BOA confirms).
            new(ApprovalActionType.ProgrammeCreditApproval, null, 0m, null, fc, EvidenceRequired: false),
            // CRMS-LR-019 NAP-008, ADP-013: a confirmed REA subsidy receipt applied to an ESP loan's principal reduces what the borrower owes, so
            // it takes all four stages, as an adjustment does. The subsidy ledger (entitlement, KPI, claim, two-person receipt) is the evidence the
            // adapter seals on the request (default until BOA confirms).
            new(ApprovalActionType.ProgrammeSubsidyTreatment, null, 0m, null, all, EvidenceRequired: false),
            // CRMS-LR-020: a release gate G1 to G7 is signed by the IC checker and the FC checker, two people neither of whom put
            // the gate forward; G8, production activation, by all four. The gate's criteria, evidence links and BOA signatories are
            // the evidence, sealed by the CRMS as the request's fingerprint (defaults until BOA confirms).
            new(ApprovalActionType.ReleaseGateSignOff, null, 0m, null,
                [ApprovalStage.InternalControlChecker, ApprovalStage.FinancialControlChecker], EvidenceRequired: false),
            new(ApprovalActionType.ProductionActivationSignOff, null, 0m, null, all, EvidenceRequired: false),
            .. BookingStartingRules(),
        ];
    }

    /// <summary>
    /// The booking actions' starting rules (CRMS-LR-003 BD-02; defaults until BOA confirms): the officer who
    /// raises a booking or a drawdown is its maker, and the one FC checker stage is GM Finance's
    /// (<see cref="ApprovalRoles.RoleFor(ApprovalStage, ApprovalActionType)"/>). Linking an existing loan is
    /// checked by Financial Control. The booking evidence is the readiness record the CRMS seals on the
    /// booking request itself, so no uploaded file is required.
    /// </summary>
    public static IReadOnlyList<ApprovalMatrixRule> BookingStartingRules()
    {
        IReadOnlyList<ApprovalStage> checker = [ApprovalStage.FinancialControlChecker];
        return
        [
            new(ApprovalActionType.FacilityBooking, null, 0m, null, checker, EvidenceRequired: false),
            new(ApprovalActionType.FacilityDrawdown, null, 0m, null, checker, EvidenceRequired: false),
            new(ApprovalActionType.HistoricalFacilityLink, null, 0m, null, checker, EvidenceRequired: false),
        ];
    }

    /// <summary>
    /// The starting rules for actions this version has no rule for at all: what an environment approved before
    /// those actions existed is missing. These are the defaults the engine routes by (<see cref="FindOrDefault"/>)
    /// until an approved version names the action; the system never writes them into a version itself.
    /// </summary>
    public IReadOnlyList<ApprovalMatrixRule> MissingStartingRules()
    {
        var have = Rules.Select(r => r.Action).ToHashSet();
        return StartingRules().Where(r => !have.Contains(r.Action)).ToList();
    }

    /// <summary>
    /// The rule for this action, programme and amount: this version's own, or, only for an action this version has
    /// no rule for at all, the seeded default for it (<see cref="MissingStartingRules"/>), read at the time and never
    /// written as a version. An action the version does name but not at this amount or programme has no rule.
    /// </summary>
    public (ApprovalMatrixRule? Rule, bool IsDefault) FindOrDefault(ApprovalActionType action, string? programme, decimal amount)
    {
        if (Rules.Any(r => r.Action == action))
            return (Find(action, programme, amount), false);
        var fallback = MissingStartingRules().Where(r => r.Action == action).FirstOrDefault(r => r.Covers(amount));
        return (fallback, fallback is not null);
    }

    /// <summary>Version 1, the starting matrix, put in by the system.</summary>
    public static ApprovalMatrixVersion SeedStarting(DateTime effectiveFrom)
    {
        var v = new ApprovalMatrixVersion
        {
            Version = 1,
            EffectiveFrom = effectiveFrom,
            Status = ApprovalMatrixStatus.Active,
            RulesJson = Serialise(StartingRules()),
            Reason = "Starting matrix proposed on CRMSQA#16 (A2), put in by the system for BOA to confirm or change.",
            MakerName = "System Seeder",
            CheckerName = "System Seeder",
            SubmittedAt = effectiveFrom,
            DecidedAt = effectiveFrom,
            Revision = 1,
        };
        v.SetAuditInfo("System Seeder", isNew: true);
        return v;
    }

    /// <summary>A maker's proposal of the next version, sent straight for approval.</summary>
    public static Result<ApprovalMatrixVersion> Propose(int version, IReadOnlyList<ApprovalMatrixRule> rules, DateTime effectiveFrom,
        string reason, Guid makerUserId, string makerName, IEnumerable<string> makerRoles)
    {
        if (makerUserId == Guid.Empty)
            return Result.Failure<ApprovalMatrixVersion>("Sign in again to propose a change.");
        if (!FinancialControlRoles.CanControl(makerRoles))
            return Result.Failure<ApprovalMatrixVersion>("Only a system administrator or a risk manager can propose a change to the approval matrix.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ApprovalMatrixVersion>("Give the reason for the change; it is kept with the version.");
        var valid = Validate(rules);
        if (valid.IsFailure)
            return Result.Failure<ApprovalMatrixVersion>(valid.Error);

        var normalised = rules
            .Select(r => r with { Programme = ApprovalRoles.NormaliseProgramme(r.Programme), Stages = r.Stages.Distinct().OrderBy(s => s).ToList() })
            .OrderBy(r => r.Action).ThenBy(r => r.Programme ?? "").ThenBy(r => r.MinAmount)
            .ToList();

        var v = new ApprovalMatrixVersion
        {
            Version = version,
            EffectiveFrom = DateTime.SpecifyKind(effectiveFrom, DateTimeKind.Utc),
            Status = ApprovalMatrixStatus.PendingApproval,
            RulesJson = Serialise(normalised),
            Reason = reason.Trim(),
            MakerUserId = makerUserId,
            MakerName = makerName,
            SubmittedAt = DateTime.UtcNow,
            Revision = 1,
        };
        v.SetAuditInfo(makerName, isNew: true);
        return Result.Success(v);
    }

    /// <summary>
    /// A matrix the engine can always answer from: every action has rules covering every amount from
    /// zero up, without gaps or overlaps, for any programme and for each programme named; every manual
    /// action needs at least one stage; stages appear once each.
    /// </summary>
    public static Result Validate(IReadOnlyList<ApprovalMatrixRule> rules)
    {
        if (rules.Count == 0)
            return Result.Failure("The matrix needs at least one rule.");
        foreach (var r in rules)
        {
            var label = ApprovalRoles.Label(r.Action);
            if (r.MinAmount < 0)
                return Result.Failure($"{label}: an amount band cannot start below zero.");
            if (r.MaxAmount is { } max && max <= r.MinAmount)
                return Result.Failure($"{label}: each band must end above where it starts.");
            if (r.Stages.Distinct().Count() != r.Stages.Count)
                return Result.Failure($"{label}: a stage is listed twice.");
            if (r.Stages.Count == 0 && r.Action != ApprovalActionType.AutomaticCollection)
                return Result.Failure($"{label}: every manual action needs at least one approval stage.");
        }

        foreach (var action in Enum.GetValues<ApprovalActionType>())
        {
            var forAction = rules.Where(r => r.Action == action).ToList();
            if (!forAction.Any(r => ApprovalRoles.NormaliseProgramme(r.Programme) is null))
                return Result.Failure($"{ApprovalRoles.Label(action)}: the matrix needs a rule for any programme.");
            foreach (var group in forAction.GroupBy(r => ApprovalRoles.NormaliseProgramme(r.Programme)))
            {
                var bands = group.OrderBy(r => r.MinAmount).ToList();
                var where = group.Key is null ? "any programme" : group.Key;
                if (bands[0].MinAmount != 0m)
                    return Result.Failure($"{ApprovalRoles.Label(action)} ({where}): the bands must start at zero.");
                for (var i = 1; i < bands.Count; i++)
                {
                    if (bands[i - 1].MaxAmount != bands[i].MinAmount)
                        return Result.Failure($"{ApprovalRoles.Label(action)} ({where}): the bands must follow on from each other with no gap or overlap.");
                }
                if (bands[^1].MaxAmount is not null)
                    return Result.Failure($"{ApprovalRoles.Label(action)} ({where}): the last band must have no upper limit.");
            }
        }
        return Result.Success();
    }

    /// <summary>The rule for this action, programme and amount: the programme's own rules when it has any (its
    /// specific code first, such as RH-SHF-DRY-2026, then its canonical code, RHSHF), otherwise the rules for any
    /// programme. Null when none covers the amount.</summary>
    public ApprovalMatrixRule? Find(ApprovalActionType action, string? programme, decimal amount)
    {
        var rules = Rules.Where(r => r.Action == action).ToList();
        var pool = rules.Where(r => ApprovalRoles.NormaliseProgramme(r.Programme) is null).ToList();
        foreach (var code in Servicing.SwitchProgrammes.LookupChain(programme))
        {
            var own = rules.Where(r => Servicing.SwitchProgrammes.Specific(r.Programme) == code).ToList();
            if (own.Count == 0) continue;
            pool = own;
            break;
        }
        return pool.FirstOrDefault(r => r.Covers(amount));
    }

    public Result Approve(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, int? expectedRevision = null)
    {
        if (Status != ApprovalMatrixStatus.PendingApproval)
            return Result.Failure("Only a version waiting for approval can be approved.");
        if (expectedRevision is { } expected && expected != Revision)
            return Result.Failure("The version has changed since you opened it. Reload and check it again before approving.");
        if (checkerUserId == Guid.Empty)
            return Result.Failure("Sign in again to approve a change.");
        if (checkerUserId == MakerUserId)
            return Result.Failure("The person who proposed a change cannot approve it. A second person must approve it.");
        if (!FinancialControlRoles.CanControl(checkerRoles))
            return Result.Failure("Only a system administrator or a risk manager can approve a change to the approval matrix.");

        Status = ApprovalMatrixStatus.Active;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = DateTime.UtcNow;
        Revision++;
        return Result.Success();
    }

    public Result Reject(Guid checkerUserId, string checkerName, IEnumerable<string> checkerRoles, string reason)
    {
        if (Status != ApprovalMatrixStatus.PendingApproval)
            return Result.Failure("Only a version waiting for approval can be rejected.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the change.");
        if (checkerUserId != MakerUserId && !FinancialControlRoles.CanControl(checkerRoles))
            return Result.Failure("Only a system administrator or a risk manager can reject a change to the approval matrix.");

        Status = ApprovalMatrixStatus.Rejected;
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = DateTime.UtcNow;
        RejectionReason = reason.Trim();
        Revision++;
        return Result.Success();
    }

    public Result Supersede(int byVersion)
    {
        if (Status != ApprovalMatrixStatus.Active)
            return Result.Failure("Only the active version can be superseded.");
        if (byVersion <= Version)
            return Result.Failure("A version can only be superseded by a later one.");
        Status = ApprovalMatrixStatus.Superseded;
        SupersededAt = DateTime.UtcNow;
        SupersededByVersion = byVersion;
        Revision++;
        return Result.Success();
    }
}
