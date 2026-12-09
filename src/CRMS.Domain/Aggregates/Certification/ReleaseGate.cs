using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Certification;

public enum ReleaseGateStatus
{
    /// <summary>Being assessed; criteria may change.</summary>
    Open,
    /// <summary>Put forward: an approval request is with the IC and FC signers.</summary>
    AwaitingSignOff,
    /// <summary>Signed through the approval engine on the content it was put forward with.</summary>
    Signed,
}

public enum ReleaseCriterionStatus
{
    NotAssessed,
    Met,
    NotMet,
    NotApplicable,
}

/// <summary>
/// One release gate (CRMS-LR-020 G1 to G8) for one programme in one environment: its criteria, the evidence each rests on,
/// for G8 the BOA stakeholders' sign-offs, and its own two-person sign-off through the LR-012 approval engine.
/// <para>
/// The person who puts the gate forward seals its content as a fingerprint; the approval request carries that fingerprint,
/// and the sign-off is recorded only while the gate still has the same content. Changing a criterion after it was put
/// forward sends the gate back to Open, so a sign-off can never be recorded on content the signers did not see. A signed
/// gate is changed only by revoking it first.
/// </para>
/// </summary>
public class ReleaseGate : AggregateRoot
{
    public ReleaseGateCode Code { get; private set; }
    /// <summary>The canonical programme (RHSHF, NAMP, CORPORATE, CPF, NAPEIFP) or ALL.</summary>
    public string Programme { get; private set; } = string.Empty;
    public string Environment { get; private set; } = string.Empty;
    /// <summary>"GATE-G8-RHSHF-PRODUCTION": what the approval request names as its subject.</summary>
    public string Reference { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public ReleaseGateStatus Status { get; private set; }

    /// <summary>How many times it has been put forward; part of the approval's key.</summary>
    public int SignOffAttempt { get; private set; }
    public string? SubmittedFingerprint { get; private set; }
    public Guid? SubmittedByUserId { get; private set; }
    public string? SubmittedByName { get; private set; }
    public DateTime? SubmittedAt { get; private set; }
    public Guid? ApprovalRequestId { get; private set; }
    public string? ApprovalReference { get; private set; }

    public DateTime? SignedAt { get; private set; }
    public string? SignedFingerprint { get; private set; }
    /// <summary>Who signed, as the approval engine recorded them: "IC checker: Ifa; FC checker: Funmi".</summary>
    public string? SignedBy { get; private set; }

    public int Revision { get; private set; }

    private readonly List<ReleaseGateCriterion> _criteria = [];
    public IReadOnlyCollection<ReleaseGateCriterion> Criteria => _criteria.AsReadOnly();
    private readonly List<ReleaseGateSignatory> _signatories = [];
    public IReadOnlyCollection<ReleaseGateSignatory> Signatories => _signatories.AsReadOnly();
    private readonly List<ReleaseGateEvent> _events = [];
    public IReadOnlyCollection<ReleaseGateEvent> Events => _events.AsReadOnly();

    private ReleaseGate() { }

    public static string ReferenceFor(ReleaseGateCode code, string programme, string environment) =>
        $"GATE-{code}-{programme}-{environment.Trim().ToUpperInvariant()}";

    public static Result<ReleaseGate> Open(ReleaseGateCode code, string? programme, string environment, Guid userId, string userName, DateTime nowUtc)
    {
        if (userId == Guid.Empty)
            return Result.Failure<ReleaseGate>("Sign in again.");
        if (string.IsNullOrWhiteSpace(environment))
            return Result.Failure<ReleaseGate>("The environment is required.");
        var def = ReleaseGateCatalogue.Of(code);
        var prog = ReleaseGateCatalogue.NormaliseProgramme(programme);
        var g = new ReleaseGate
        {
            Code = code,
            Programme = prog,
            Environment = environment.Trim(),
            Reference = ReferenceFor(code, prog, environment),
            Title = def.Title,
            Status = ReleaseGateStatus.Open,
            Revision = 1,
        };
        foreach (var (c, i) in def.Criteria.Select((c, i) => (c, i)))
            g._criteria.Add(ReleaseGateCriterion.Create(g.Id, c.Key, c.Text, i));
        g.SetAuditInfo(userName, isNew: true);
        g.Record("Opened", userId, userName, nowUtc, $"{def.Title}: {def.Criteria.Count} criteria for {prog} in {g.Environment}.");
        return Result.Success(g);
    }

    // ── Assessing ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Records a criterion's assessment. Met needs at least one evidence reference (an evidence-register record, a test run,
    /// a document); Not applicable and Not met need a note. A gate already put forward goes back to Open.
    /// </summary>
    public Result Assess(string key, ReleaseCriterionStatus status, string? evidenceReferences, string? note, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status == ReleaseGateStatus.Signed)
            return Result.Failure("The gate is signed. Revoke the sign-off before changing it.");
        var c = _criteria.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
        if (c is null)
            return Result.Failure($"Gate {Code} has no criterion {key}.");
        var refs = NormaliseRefs(evidenceReferences);
        if (status == ReleaseCriterionStatus.Met && refs is null)
            return Result.Failure("A criterion is met only on evidence. Link at least one evidence record, test run or document.");
        if (status is ReleaseCriterionStatus.NotApplicable or ReleaseCriterionStatus.NotMet && string.IsNullOrWhiteSpace(note))
            return Result.Failure("Say why the criterion is not met or does not apply.");
        c.Assess(status, refs, note?.Trim(), userId, userName, nowUtc);
        Revision++;
        var reopened = Status == ReleaseGateStatus.AwaitingSignOff;
        if (reopened)
            Status = ReleaseGateStatus.Open;
        Record("Assessed", userId, userName, nowUtc,
            $"{c.Key}: {status}{(refs is null ? "" : $" on {refs}")}." + (reopened ? " The gate had been put forward; it is open again and must be put forward afresh." : ""));
        return Result.Success();
    }

    /// <summary>G8 only: records one BOA stakeholder's sign-off (their name, the memo or minute it is in, and the date).
    /// A later record for the same role replaces the earlier one in the fingerprint; both stay in the history.</summary>
    public Result RecordSignatory(ReleaseSignatoryRole role, string signatoryName, string reference, DateOnly signedOn, Guid userId, string userName, DateTime nowUtc)
    {
        if (Code != ReleaseGateCode.G8)
            return Result.Failure("Only gate G8 records BOA's stakeholder sign-offs.");
        if (Status == ReleaseGateStatus.Signed)
            return Result.Failure("The gate is signed. Revoke the sign-off before changing it.");
        if (string.IsNullOrWhiteSpace(signatoryName) || string.IsNullOrWhiteSpace(reference))
            return Result.Failure("Give the signatory's name and the memo or minute their sign-off is in.");
        _signatories.Add(ReleaseGateSignatory.Create(Id, _signatories.Count + 1, role, signatoryName.Trim(), reference.Trim(), signedOn, userId, userName, nowUtc));
        Revision++;
        var reopened = Status == ReleaseGateStatus.AwaitingSignOff;
        if (reopened)
            Status = ReleaseGateStatus.Open;
        Record("SignatoryRecorded", userId, userName, nowUtc, $"{ReleaseGateCatalogue.Label(role)}: {signatoryName.Trim()} ({reference.Trim()}, {signedOn:yyyy-MM-dd})."
            + (reopened ? " The gate had been put forward; it is open again." : ""));
        return Result.Success();
    }

    /// <summary>The latest sign-off recorded for each BOA role.</summary>
    public IReadOnlyList<ReleaseGateSignatory> CurrentSignatories() =>
        _signatories.GroupBy(s => s.Role).Select(g => g.OrderBy(s => s.RecordedAt).ThenBy(s => s.Sequence).Last()).OrderBy(s => s.Role).ToList();

    // ── Putting forward and signing ────────────────────────────────────────────────────────────

    /// <summary>
    /// What a sign-off would be made on: the gate, every criterion's status and evidence, and (G8) the current stakeholder
    /// sign-offs, as a SHA-256 fingerprint.
    /// </summary>
    public string Fingerprint()
    {
        var sb = new StringBuilder();
        sb.Append(Code).Append('|').Append(Programme).Append('|').Append(Environment.ToUpperInvariant()).Append('\n');
        foreach (var c in _criteria.OrderBy(c => c.Key, StringComparer.Ordinal))
            sb.Append(c.Key).Append('|').Append(c.Status).Append('|').Append(c.EvidenceReferences ?? "").Append('|').Append(c.Note ?? "").Append('\n');
        foreach (var s in CurrentSignatories())
            sb.Append(s.Role).Append('|').Append(s.SignatoryName).Append('|').Append(s.Reference).Append('|').Append(s.SignedOn.ToString("yyyy-MM-dd")).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    /// <summary>What still stops the gate being put forward, apart from earlier gates (which the caller checks).</summary>
    public IReadOnlyList<string> ReadinessProblems()
    {
        var problems = new List<string>();
        foreach (var c in _criteria.OrderBy(c => c.Order))
            if (c.Status is not (ReleaseCriterionStatus.Met or ReleaseCriterionStatus.NotApplicable))
                problems.Add($"{c.Key} is {c.Status}.");
        if (Code == ReleaseGateCode.G8)
        {
            var have = CurrentSignatories().Select(s => s.Role).ToHashSet();
            foreach (var role in ReleaseGateCatalogue.G8Signatories.Where(r => !have.Contains(r)))
                problems.Add($"No sign-off recorded from the {ReleaseGateCatalogue.Label(role)}.");
        }
        return problems;
    }

    /// <summary>The maker puts the gate forward: every criterion met or not applicable, the content sealed.</summary>
    public Result<string> PutForward(Guid userId, string userName, DateTime nowUtc)
    {
        if (Status != ReleaseGateStatus.Open)
            return Result.Failure<string>($"The gate is {Status}, not open.");
        if (userId == Guid.Empty)
            return Result.Failure<string>("Sign in again.");
        var problems = ReadinessProblems();
        if (problems.Count > 0)
            return Result.Failure<string>("The gate is not ready: " + string.Join(" ", problems.Take(8)) + (problems.Count > 8 ? $" (and {problems.Count - 8} more)" : ""));
        SignOffAttempt++;
        SubmittedFingerprint = Fingerprint();
        SubmittedByUserId = userId;
        SubmittedByName = userName;
        SubmittedAt = nowUtc;
        ApprovalRequestId = null;
        ApprovalReference = null;
        Status = ReleaseGateStatus.AwaitingSignOff;
        Revision++;
        Record("PutForward", userId, userName, nowUtc, $"Attempt {SignOffAttempt}, fingerprint {SubmittedFingerprint}.");
        return Result.Success(SubmittedFingerprint);
    }

    /// <summary>The key of this attempt's approval request: one request per attempt.</summary>
    public string ApprovalKey => $"GATE:{Id:N}:{SignOffAttempt}";

    public void AttachApproval(Guid requestId, string reference, string actor, DateTime nowUtc)
    {
        ApprovalRequestId = requestId;
        ApprovalReference = reference;
        Revision++;
        Record("SentForSignOff", SubmittedByUserId, actor, nowUtc, $"Approval {reference}.");
    }

    /// <summary>
    /// Records the sign-off, once the approval engine's gate has verified the approval. The content must still be what was
    /// put forward.
    /// </summary>
    public Result Sign(string signedBy, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status != ReleaseGateStatus.AwaitingSignOff)
            return Result.Failure($"The gate is {Status}, not awaiting sign-off.");
        var now = Fingerprint();
        if (now != SubmittedFingerprint)
            return Result.Failure("The gate changed after it was put forward. Put it forward again.");
        Status = ReleaseGateStatus.Signed;
        SignedAt = nowUtc;
        SignedFingerprint = now;
        SignedBy = signedBy;
        Revision++;
        Record("Signed", userId, userName, nowUtc, $"Signed through {ApprovalReference} by {signedBy}; fingerprint {now}.");
        return Result.Success();
    }

    /// <summary>The signers turned it down or the request was withdrawn: back to Open.</summary>
    public Result ReturnToOpen(string why, Guid? userId, string userName, DateTime nowUtc)
    {
        if (Status != ReleaseGateStatus.AwaitingSignOff)
            return Result.Failure($"The gate is {Status}, not awaiting sign-off.");
        Status = ReleaseGateStatus.Open;
        Revision++;
        Record("Returned", userId, userName, nowUtc, why);
        return Result.Success();
    }

    /// <summary>
    /// Revokes a sign-off (or takes back a gate that was put forward). The stricter direction, so one person with authority
    /// may do it; the reason is kept. Revoking G8 stops any new production activation for the programme at once; switches
    /// already on are turned off through Admin &gt; Financial Controls (the rollback runbook).
    /// </summary>
    public Result Revoke(string reason, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status == ReleaseGateStatus.Open)
            return Result.Failure("The gate is open; there is nothing to revoke.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say why the sign-off is revoked.");
        var was = Status;
        Status = ReleaseGateStatus.Open;
        SignedAt = null;
        SignedFingerprint = null;
        SignedBy = null;
        Revision++;
        Record("Revoked", userId, userName, nowUtc, $"Was {was}. {reason.Trim()}");
        return Result.Success();
    }

    public bool IsSigned => Status == ReleaseGateStatus.Signed;

    private void Record(string action, Guid? userId, string userName, DateTime nowUtc, string detail) =>
        _events.Add(ReleaseGateEvent.Create(Id, _events.Count + 1, action, userId, userName, nowUtc, detail));

    private static string? NormaliseRefs(string? refs)
    {
        if (string.IsNullOrWhiteSpace(refs)) return null;
        var list = refs.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal).ToList();
        return list.Count == 0 ? null : string.Join(", ", list);
    }
}

/// <summary>One criterion of a gate. Created with the gate; its assessment changes while the gate is open.</summary>
public class ReleaseGateCriterion : Entity
{
    public Guid ReleaseGateId { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public string Text { get; private set; } = string.Empty;
    public int Order { get; private set; }
    public ReleaseCriterionStatus Status { get; private set; }
    /// <summary>Comma-separated evidence references: evidence-register ids, run references, document paths.</summary>
    public string? EvidenceReferences { get; private set; }
    public string? Note { get; private set; }
    public Guid? AssessedByUserId { get; private set; }
    public string? AssessedByName { get; private set; }
    public DateTime? AssessedAt { get; private set; }

    private ReleaseGateCriterion() { }

    internal static ReleaseGateCriterion Create(Guid gateId, string key, string text, int order) =>
        new() { ReleaseGateId = gateId, Key = key, Text = text, Order = order, Status = ReleaseCriterionStatus.NotAssessed };

    internal void Assess(ReleaseCriterionStatus status, string? refs, string? note, Guid userId, string userName, DateTime nowUtc)
    {
        Status = status;
        EvidenceReferences = refs;
        Note = string.IsNullOrWhiteSpace(note) ? null : note;
        AssessedByUserId = userId;
        AssessedByName = userName;
        AssessedAt = nowUtc;
    }
}

/// <summary>One BOA stakeholder's sign-off recorded on G8. Written once.</summary>
public class ReleaseGateSignatory : Entity
{
    public Guid ReleaseGateId { get; private set; }
    public ReleaseSignatoryRole Role { get; private set; }
    public string SignatoryName { get; private set; } = string.Empty;
    public string Reference { get; private set; } = string.Empty;
    public DateOnly SignedOn { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public string RecordedByName { get; private set; } = string.Empty;
    public DateTime RecordedAt { get; private set; }
    /// <summary>Orders two records made in the same instant.</summary>
    public int Sequence { get; private set; }



    private ReleaseGateSignatory() { }

    internal static ReleaseGateSignatory Create(Guid gateId, int sequence, ReleaseSignatoryRole role, string name, string reference, DateOnly signedOn,
        Guid userId, string userName, DateTime nowUtc) =>
        new()
        {
            ReleaseGateId = gateId, Role = role, SignatoryName = name, Reference = reference, SignedOn = signedOn,
            RecordedByUserId = userId, RecordedByName = userName, RecordedAt = nowUtc, Sequence = sequence,
        };
}

/// <summary>One line of a gate's history. Written once, never changed.</summary>
public class ReleaseGateEvent : Entity
{
    public Guid ReleaseGateId { get; private set; }
    public int Sequence { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    public DateTime OccurredAt { get; private set; }
    public string Detail { get; private set; } = string.Empty;

    private ReleaseGateEvent() { }

    internal static ReleaseGateEvent Create(Guid gateId, int sequence, string action, Guid? userId, string userName, DateTime nowUtc, string detail) =>
        new() { ReleaseGateId = gateId, Sequence = sequence, Action = action, ActorUserId = userId, ActorName = userName, OccurredAt = nowUtc, Detail = detail };
}
