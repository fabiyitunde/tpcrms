using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Common;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Aggregates.Approvals;

/// <summary>What the matrix (and the escalation threshold) say a request's current content needs.</summary>
/// <param name="Stages">The stages, in order. Empty only for an action that needs no manual stage.</param>
/// <param name="MatrixVersion">The matrix version that answered.</param>
/// <param name="Escalated">True when the amount is above the escalation threshold and the rule's
/// stages were raised to all four.</param>
/// <param name="EscalationThreshold">The threshold in force when routed; null while BOA has not set one.</param>
public sealed record ApprovalRoute(
    IReadOnlyList<ApprovalStage> Stages,
    int MatrixVersion,
    bool Escalated,
    decimal? EscalationThreshold,
    bool EvidenceRequired);

/// <summary>
/// Who is deciding, as the server read them at the moment of the decision: their own roles, their
/// acting assignments, and the amount limit of each stage (null for no limit). A system administrator
/// role gives nothing here.
/// </summary>
public sealed record ApprovalAuthority(
    Guid UserId,
    string Name,
    IReadOnlyCollection<string> Roles,
    IReadOnlyList<ApprovalDelegation> Delegations,
    IReadOnlyDictionary<ApprovalStage, decimal?> Limits);

/// <summary>Everything a request is raised with (CRMS-LR-012 §5 stage 1).</summary>
public sealed record ApprovalRequestDraft(
    ApprovalActionType Action,
    string Programme,
    Guid FacilityId,
    string FacilityReference,
    string? BorrowerId,
    string? BorrowerName,
    string Currency,
    decimal Amount,
    string? SourceTransactionId,
    string? OriginalTransactionReference,
    string? SubjectReference,
    string Description,
    string CorrelationId,
    string IdempotencyKey,
    Guid RequestedByUserId,
    string RequestedByName);

/// <summary>
/// One money action waiting for, or holding, its approvals (CRMS-LR-012). The engine records decisions
/// and never posts: the posting service checks the approval for itself through the approval gate.
/// <para>
/// Every request has a version. Once submitted, a version's content (amount, loan, evidence, required
/// stages) never changes; a material change makes a new version, and each decision names the version
/// it was made on and the evidence it saw. Decisions on stages before the first stage a change affects
/// carry over to the new version as new rows that point back at the original; everything from that
/// stage on is decided again. Nothing is ever deleted or edited: versions, decisions, evidence and the
/// audit trail are all appended.
/// </para>
/// </summary>
public class ApprovalRequest : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    public ApprovalActionType ActionType { get; private set; }
    public string Programme { get; private set; } = string.Empty;
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string? BorrowerId { get; private set; }
    public string? BorrowerName { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public decimal Amount { get; private set; }
    public string? SourceTransactionId { get; private set; }
    /// <summary>For a reversal, adjustment or correction: the transaction it changes.</summary>
    public string? OriginalTransactionReference { get; private set; }
    /// <summary>What else it is about, such as the reconciliation exception it resolves.</summary>
    public string? SubjectReference { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public string CorrelationId { get; private set; } = string.Empty;
    /// <summary>The originating workflow's key: raising the same request twice gives the first one back.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }

    public int Version { get; private set; }
    public ApprovalRequestStatus Status { get; private set; }
    public ApprovalStage? CurrentStage { get; private set; }
    public string RequiredStagesCsv { get; private set; } = string.Empty;
    public int MatrixVersion { get; private set; }
    public bool Escalated { get; private set; }
    public decimal? EscalationThreshold { get; private set; }
    public bool EvidenceRequired { get; private set; }

    public DateTime? SubmittedAt { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public Guid? FinalDecisionId { get; private set; }
    public DateTime? ClosedAt { get; private set; }

    /// <summary>The posting that used this approval; set once, so an approval executes once.</summary>
    public string? ExecutionClaimKey { get; private set; }
    public DateTime? ExecutionClaimedAt { get; private set; }

    /// <summary>Concurrency token, up by one on every change: of two decisions made on the same state,
    /// only the first save lands.</summary>
    public int Revision { get; private set; }

    private readonly List<ApprovalRequestVersion> _versions = [];
    private readonly List<ApprovalDecision> _decisions = [];
    private readonly List<ApprovalEvidence> _evidence = [];
    private readonly List<ApprovalRequestEvent> _events = [];
    public IReadOnlyCollection<ApprovalRequestVersion> Versions => _versions.AsReadOnly();
    public IReadOnlyCollection<ApprovalDecision> Decisions => _decisions.AsReadOnly();
    public IReadOnlyCollection<ApprovalEvidence> Evidence => _evidence.AsReadOnly();
    public IReadOnlyCollection<ApprovalRequestEvent> Events => _events.AsReadOnly();

    public IReadOnlyList<ApprovalStage> RequiredStages => ApprovalRoles.FromCsv(RequiredStagesCsv);
    public bool IsOpen => Status is ApprovalRequestStatus.Draft or ApprovalRequestStatus.Submitted
        or ApprovalRequestStatus.Pending or ApprovalRequestStatus.Returned;
    public bool IsAwaitingDecision => Status is ApprovalRequestStatus.Submitted or ApprovalRequestStatus.Pending;
    /// <summary>Open, or approved but not yet used by a posting: a change then voids the approval (MC-010 to MC-012).</summary>
    public bool CanChange => IsOpen || (Status == ApprovalRequestStatus.Approved && ExecutionClaimKey is null);

    private ApprovalRequest() { }

    // ── Raising and submitting ──────────────────────────────────────────────────────────────────

    public static Result<ApprovalRequest> Create(ApprovalRequestDraft d, ApprovalRoute route, DateTime nowUtc)
    {
        if (d.RequestedByUserId == Guid.Empty)
            return Result.Failure<ApprovalRequest>("Sign in again to raise a request.");
        var programme = ApprovalRoles.NormaliseProgramme(d.Programme);
        if (programme is null)
            return Result.Failure<ApprovalRequest>("The programme is required.");
        if (d.FacilityId == Guid.Empty || string.IsNullOrWhiteSpace(d.FacilityReference))
            return Result.Failure<ApprovalRequest>("Choose the loan the request is for.");
        var amountCheck = CheckAmount(d.Action, d.Amount);
        if (amountCheck.IsFailure)
            return Result.Failure<ApprovalRequest>(amountCheck.Error);
        if (string.IsNullOrWhiteSpace(d.Currency))
            return Result.Failure<ApprovalRequest>("The currency is required.");
        if (string.IsNullOrWhiteSpace(d.Description))
            return Result.Failure<ApprovalRequest>("Say what the request is for.");
        if (string.IsNullOrWhiteSpace(d.IdempotencyKey))
            return Result.Failure<ApprovalRequest>("The request needs its originating key.");
        if (route.Stages.Count == 0)
            return Result.Failure<ApprovalRequest>(
                $"{ApprovalRoles.Label(d.Action)} needs no manual approval under the matrix in force; it is checked by reconciliation only.");
        if ((d.Action is ApprovalActionType.Reversal or ApprovalActionType.Adjustment or ApprovalActionType.SettlementCorrection)
            && string.IsNullOrWhiteSpace(d.OriginalTransactionReference))
            return Result.Failure<ApprovalRequest>("Name the original transaction this changes.");

        var r = new ApprovalRequest
        {
            ActionType = d.Action,
            Programme = programme,
            FacilityId = d.FacilityId,
            FacilityReference = d.FacilityReference.Trim(),
            BorrowerId = Blank(d.BorrowerId),
            BorrowerName = Blank(d.BorrowerName),
            Currency = d.Currency.Trim().ToUpperInvariant(),
            Amount = d.Amount,
            SourceTransactionId = Blank(d.SourceTransactionId),
            OriginalTransactionReference = Blank(d.OriginalTransactionReference),
            SubjectReference = Blank(d.SubjectReference),
            Description = d.Description.Trim(),
            CorrelationId = string.IsNullOrWhiteSpace(d.CorrelationId) ? Guid.NewGuid().ToString("N") : d.CorrelationId.Trim(),
            IdempotencyKey = d.IdempotencyKey.Trim(),
            RequestedByUserId = d.RequestedByUserId,
            RequestedByName = d.RequestedByName,
            RequestedAt = nowUtc,
            Version = 1,
            Status = ApprovalRequestStatus.Draft,
            Revision = 1,
        };
        r.Reference = $"APR-{nowUtc:yyyyMMdd}-{r.Id.ToString("N")[..8].ToUpperInvariant()}";
        r.ApplyRoute(route);
        r.SetAuditInfo(d.RequestedByName, isNew: true);
        r.Record(ApprovalRequestEventType.Created, ApprovalRequestStatus.Draft, d.RequestedByUserId, d.RequestedByName, nowUtc,
            $"{ApprovalRoles.Label(d.Action)} of {r.Currency} {d.Amount:N2} on {r.FacilityReference}.");
        return Result.Success(r);
    }

    /// <summary>True when an earlier raise with the same key asked for the same thing.</summary>
    public bool IsSameAs(ApprovalRequestDraft d) =>
        ActionType == d.Action
        && FacilityId == d.FacilityId
        && Amount == d.Amount
        && string.Equals(Programme, ApprovalRoles.NormaliseProgramme(d.Programme), StringComparison.Ordinal)
        && string.Equals(SourceTransactionId ?? "", d.SourceTransactionId?.Trim() ?? "", StringComparison.Ordinal);

    /// <summary>The requester sends a draft into its first stage.</summary>
    public Result Submit(Guid userId, string userName, ApprovalRoute route, DateTime nowUtc)
    {
        if (Status != ApprovalRequestStatus.Draft)
            return Result.Failure("Only a draft can be submitted.");
        if (userId != RequestedByUserId)
            return Result.Failure("Only the person who raised the request can submit it.");
        if (route.Stages.Count == 0)
            return Result.Failure($"{ApprovalRoles.Label(ActionType)} needs no manual approval under the matrix in force.");
        if (route.EvidenceRequired && ActiveEvidence().Count == 0)
            return Result.Failure("Attach the supporting evidence before submitting.");

        ApplyRoute(route);
        var from = Status;
        Status = ApprovalRequestStatus.Submitted;
        CurrentStage = RequiredStages[0];
        SubmittedAt = nowUtc;
        Seal("Submitted.", null, userId, userName, nowUtc);
        Revision++;
        Record(ApprovalRequestEventType.Submitted, from, userId, userName, nowUtc, $"Routed by matrix v{MatrixVersion}: {StagesText()}.");
        return Result.Success();
    }

    /// <summary>The requester sends a returned request back in, from its first stage.</summary>
    public Result Resubmit(Guid userId, string userName, ApprovalRoute route, DateTime nowUtc)
    {
        if (Status != ApprovalRequestStatus.Returned)
            return Result.Failure("Only a returned request can be resubmitted.");
        if (userId != RequestedByUserId)
            return Result.Failure("Only the person who raised the request can resubmit it.");
        if (route.Stages.Count == 0)
            return Result.Failure($"{ApprovalRoles.Label(ActionType)} needs no manual approval under the matrix in force.");
        if (route.EvidenceRequired && ActiveEvidence().Count == 0)
            return Result.Failure("Attach the supporting evidence before resubmitting.");

        // The returned version was sealed with the route of its day; a matrix or threshold change since
        // then gives the resubmission a version of its own.
        if (ApprovalRoles.ToCsv(route.Stages) != RequiredStagesCsv || route.MatrixVersion != MatrixVersion || route.Escalated != Escalated)
        {
            Version++;
            ApplyRoute(route);
            Seal("Routed again on resubmission.", null, userId, userName, nowUtc);
        }

        var from = Status;
        Status = ApprovalRequestStatus.Submitted;
        CurrentStage = RequiredStages[0];
        Revision++;
        Record(ApprovalRequestEventType.Resubmitted, from, userId, userName, nowUtc, $"Version {Version}: {StagesText()}.");
        return Result.Success();
    }

    // ── Changing the request ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The requester corrects the amount or the loan (§14). Before submission this edits the draft.
    /// After it, a new version is made: a change of amount or loan is first seen by the FC maker, so
    /// decisions before that stage carry over and everything from it on is decided again (where the
    /// request has no FC stage, every decision is voided).
    /// </summary>
    public Result Amend(decimal amount, Guid facilityId, string facilityReference, string? borrowerId, string? borrowerName,
        string currency, string reason, Guid userId, string userName, ApprovalRoute route, DateTime nowUtc)
    {
        if (!CanChange)
            return Result.Failure($"A request that is {Status.ToString().ToLowerInvariant()} cannot be changed.");
        if (userId != RequestedByUserId)
            return Result.Failure("Only the person who raised the request can change it.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say why the request is changing; it is kept with the new version.");
        var amountCheck = CheckAmount(ActionType, amount);
        if (amountCheck.IsFailure)
            return amountCheck;
        if (facilityId == Guid.Empty || string.IsNullOrWhiteSpace(facilityReference))
            return Result.Failure("Choose the loan the request is for.");
        if (route.Stages.Count == 0)
            return Result.Failure($"{ApprovalRoles.Label(ActionType)} needs no manual approval under the matrix in force.");

        var changes = new List<string>();
        if (amount != Amount) changes.Add($"amount {Amount:N2} to {amount:N2}");
        if (facilityId != FacilityId) changes.Add($"loan {FacilityReference} to {facilityReference.Trim()}");
        if (changes.Count == 0)
            return Result.Failure("Nothing has changed.");

        Amount = amount;
        FacilityId = facilityId;
        FacilityReference = facilityReference.Trim();
        BorrowerId = Blank(borrowerId);
        BorrowerName = Blank(borrowerName);
        Currency = currency.Trim().ToUpperInvariant();

        var detail = $"Changed {string.Join(" and ", changes)}: {reason.Trim()}";
        NewVersionAfterChange(ApprovalStage.FinancialControlMaker, route, detail, userId, userName, nowUtc);
        Record(ApprovalRequestEventType.Amended, null, userId, userName, nowUtc, detail);
        return Result.Success();
    }

    /// <summary>
    /// Adds a piece of evidence, fingerprinted by the caller with SHA-256 as it was uploaded. Nothing is
    /// ever replaced: a correction is a new file that names the one it supersedes. After submission
    /// every evidence change makes a new version and voids every decision, since the IC maker is the
    /// first to see the evidence.
    /// </summary>
    public Result<ApprovalEvidence> AddEvidence(string evidenceType, string fileName, string contentType, long sizeBytes,
        string storagePath, string sha256, Guid? supersedesEvidenceId, Guid userId, string userName, ApprovalRoute route, DateTime nowUtc)
    {
        if (!CanChange)
            return Result.Failure<ApprovalEvidence>($"Evidence cannot be added to a request that is {Status.ToString().ToLowerInvariant()}.");
        if (userId != RequestedByUserId)
            return Result.Failure<ApprovalEvidence>("Only the person who raised the request can add evidence to it.");
        if (string.IsNullOrWhiteSpace(sha256) || sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
            return Result.Failure<ApprovalEvidence>("The file's fingerprint is missing.");
        if (string.IsNullOrWhiteSpace(storagePath) || string.IsNullOrWhiteSpace(fileName))
            return Result.Failure<ApprovalEvidence>("The file was not stored.");
        if (supersedesEvidenceId is { } old)
        {
            if (_evidence.All(e => e.Id != old))
                return Result.Failure<ApprovalEvidence>("The file it replaces is not on this request.");
            if (_evidence.Any(e => e.SupersedesEvidenceId == old))
                return Result.Failure<ApprovalEvidence>("That file has already been replaced.");
        }

        var submitted = Status != ApprovalRequestStatus.Draft;
        var evidence = ApprovalEvidence.Record(Id, string.IsNullOrWhiteSpace(evidenceType) ? "Supporting document" : evidenceType.Trim(),
            fileName.Trim(), string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType, sizeBytes, storagePath,
            sha256.ToLowerInvariant(), supersedesEvidenceId, userId, userName, submitted ? Version + 1 : Version, nowUtc);
        _evidence.Add(evidence);

        var detail = supersedesEvidenceId is null
            ? $"Added {evidence.FileName} ({evidence.EvidenceType}), SHA-256 {evidence.Sha256}."
            : $"Added {evidence.FileName} in place of an earlier file, SHA-256 {evidence.Sha256}.";
        if (submitted)
            NewVersionAfterChange(ApprovalStage.InternalControlMaker, route, detail, userId, userName, nowUtc);
        else
            Revision++;
        Record(ApprovalRequestEventType.EvidenceAdded, null, userId, userName, nowUtc, detail);
        return Result.Success(evidence);
    }

    public Result Cancel(Guid userId, string userName, string reason, DateTime nowUtc)
    {
        if (!IsOpen)
            return Result.Failure($"A request that is {Status.ToString().ToLowerInvariant()} cannot be cancelled.");
        if (userId != RequestedByUserId)
            return Result.Failure("Only the person who raised the request can cancel it.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say why the request is cancelled.");
        var from = Status;
        Status = ApprovalRequestStatus.Cancelled;
        CurrentStage = null;
        ClosedAt = nowUtc;
        Revision++;
        Record(ApprovalRequestEventType.Cancelled, from, userId, userName, nowUtc, reason.Trim());
        return Result.Success();
    }

    /// <summary>
    /// Voided by an approved cancellation (CRMS-LR-014 RC-001, §5 Stage D): the money action is stopped before it ever reached
    /// core banking, on the authority of a separate two-person approval rather than the requester's say. Only a request still
    /// open, or approved and not yet used by a posting, can be voided; one already used is stopped at its instruction instead.
    /// </summary>
    public Result VoidByCorrection(string correctionReference, string cancellationApprovalReference, string actorName, DateTime nowUtc)
    {
        if (!CanChange)
            return Result.Failure(ExecutionClaimKey is not null
                ? $"Request {Reference} was already used by posting {ExecutionClaimKey}; the posting is stopped instead."
                : $"A request that is {Status.ToString().ToLowerInvariant()} cannot be voided.");
        var from = Status;
        Status = ApprovalRequestStatus.Cancelled;
        CurrentStage = null;
        ClosedAt = nowUtc;
        Revision++;
        Record(ApprovalRequestEventType.Cancelled, from, null, actorName, nowUtc,
            $"Voided by cancellation {correctionReference}, approved as {cancellationApprovalReference}.");
        return Result.Success();
    }

    // ── Deciding ────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One stage's decision (§5 stages 2 to 5, §6). Checked here, at the moment of deciding: the stage
    /// is the one the request is at; the version is the one the decider saw; the decider holds the
    /// stage's role themselves or through an acting assignment in force (a system administrator role
    /// counts for nothing); they are not the requester and have signed no other stage of this request;
    /// and the amount is within their limit for the stage.
    /// </summary>
    public Result<ApprovalDecision> Decide(ApprovalStage stage, ApprovalDecisionOutcome outcome, int expectedVersion,
        string? comment, ApprovalAuthority who, ApprovalRoute? escalationRoute, DateTime nowUtc)
    {
        if (!IsAwaitingDecision)
            return Result.Failure<ApprovalDecision>($"This request is {Status.ToString().ToLowerInvariant()}; there is nothing to decide.");
        if (expectedVersion != Version)
            return Result.Failure<ApprovalDecision>($"The request has changed since you opened it (it is now version {Version}). Reload and check it again.");
        if (CurrentStage is not { } current)
            return Result.Failure<ApprovalDecision>("The request is not waiting at any stage.");
        if (stage != current)
        {
            return Result.Failure<ApprovalDecision>(stage > current
                ? $"The {ApprovalRoles.Label(stage)} step cannot start before the {ApprovalRoles.Label(current)} step is done."
                : $"The {ApprovalRoles.Label(stage)} step is already done on this version.");
        }

        var allowed = ApprovalRoles.IsMaker(stage)
            ? new[] { ApprovalDecisionOutcome.Recommend, ApprovalDecisionOutcome.Return, ApprovalDecisionOutcome.Escalate }
            : new[] { ApprovalDecisionOutcome.Approve, ApprovalDecisionOutcome.Reject, ApprovalDecisionOutcome.Return };
        if (!allowed.Contains(outcome))
        {
            return Result.Failure<ApprovalDecision>(ApprovalRoles.IsMaker(stage)
                ? "A maker recommends, returns or escalates; only a checker can approve or reject."
                : "A checker approves, rejects or returns.");
        }
        if (outcome is ApprovalDecisionOutcome.Return or ApprovalDecisionOutcome.Reject or ApprovalDecisionOutcome.Escalate
            && string.IsNullOrWhiteSpace(comment))
            return Result.Failure<ApprovalDecision>("Give the reason; it is kept with the decision.");

        var authority = CheckAuthority(stage, who, nowUtc);
        if (authority.IsFailure)
            return Result.Failure<ApprovalDecision>(authority.Error);
        var (role, delegation) = authority.Value;

        if (outcome == ApprovalDecisionOutcome.Escalate)
        {
            if (RequiredStages.Count == ApprovalRoles.AllStages.Count)
                return Result.Failure<ApprovalDecision>("This request already needs all four stages.");
            if (escalationRoute is null)
                return Result.Failure<ApprovalDecision>("The matrix could not be read to escalate the request.");
        }

        var decision = ApprovalDecision.Record(this, stage, outcome, who.UserId, who.Name, role, delegation?.Id,
            delegation?.DelegatorUserId, comment, nowUtc, carriedFrom: null);
        _decisions.Add(decision);
        var from = Status;
        var text = $"{ApprovalRoles.Label(stage)}: {outcome} by {who.Name}" +
                   (delegation is null ? "" : $" acting for {delegation.DelegatorName}") +
                   (string.IsNullOrWhiteSpace(comment) ? "." : $": {comment.Trim()}");

        switch (outcome)
        {
            case ApprovalDecisionOutcome.Recommend:
            case ApprovalDecisionOutcome.Approve:
                var next = RequiredStages.FirstOrDefault(s => s > stage);
                if (next == default)
                {
                    Status = ApprovalRequestStatus.Approved;
                    CurrentStage = null;
                    ApprovedAt = nowUtc;
                    FinalDecisionId = decision.Id;
                    Revision++;
                    Record(ApprovalRequestEventType.Decided, from, who.UserId, who.Name, nowUtc, text);
                    Record(ApprovalRequestEventType.Approved, from, who.UserId, who.Name, nowUtc, $"Approved on version {Version}.");
                }
                else
                {
                    Status = ApprovalRequestStatus.Pending;
                    CurrentStage = next;
                    Revision++;
                    Record(ApprovalRequestEventType.Decided, from, who.UserId, who.Name, nowUtc, text);
                }
                break;

            case ApprovalDecisionOutcome.Reject:
                Status = ApprovalRequestStatus.Rejected;
                CurrentStage = null;
                ClosedAt = nowUtc;
                Revision++;
                Record(ApprovalRequestEventType.Rejected, from, who.UserId, who.Name, nowUtc, text);
                break;

            case ApprovalDecisionOutcome.Return:
                // A new version for the correction; this one's decisions stay in the history, and the
                // request starts again from its first stage once resubmitted.
                Version++;
                Status = ApprovalRequestStatus.Returned;
                CurrentStage = null;
                Seal($"Returned for correction by {who.Name} at the {ApprovalRoles.Label(stage)} step: {comment!.Trim()}", null, who.UserId, who.Name, nowUtc);
                Revision++;
                Record(ApprovalRequestEventType.Returned, from, who.UserId, who.Name, nowUtc, text);
                break;

            case ApprovalDecisionOutcome.Escalate:
                Version++;
                ApplyRoute(escalationRoute! with { Stages = ApprovalRoles.AllStages, Escalated = true });
                Status = ApprovalRequestStatus.Submitted;
                CurrentStage = RequiredStages[0];
                Seal($"Escalated to all four stages by {who.Name}: {comment!.Trim()}", ApprovalStage.InternalControlMaker, who.UserId, who.Name, nowUtc);
                Revision++;
                Record(ApprovalRequestEventType.Escalated, from, who.UserId, who.Name, nowUtc, text);
                break;
        }
        return Result.Success(decision);
    }

    /// <summary>
    /// The role the decider acts in for this stage, and the acting assignment that gave it if any. Also
    /// enforces the separate-people rule and the decider's limit.
    /// </summary>
    private Result<(string Role, ApprovalDelegation? Delegation)> CheckAuthority(ApprovalStage stage, ApprovalAuthority who, DateTime nowUtc)
    {
        if (who.UserId == Guid.Empty)
            return Result.Failure<(string, ApprovalDelegation?)>("Sign in again to decide.");

        // SOD-001, SOD-003: whoever raised the request never signs it.
        if (who.UserId == RequestedByUserId)
            return Result.Failure<(string, ApprovalDelegation?)>("You raised this request, so you cannot decide any stage of it.");

        // SOD-002: one person, one stage, across every version of the request.
        var otherStage = _decisions.FirstOrDefault(d => (d.DeciderUserId == who.UserId || d.ActingForUserId == who.UserId) && d.Stage != stage);
        if (otherStage is not null)
            return Result.Failure<(string, ApprovalDelegation?)>(
                $"You already decided the {ApprovalRoles.Label(otherStage.Stage)} step of this request. Every stage needs a different person.");

        var role = ApprovalRoles.RoleFor(stage, ActionType);
        ApprovalDelegation? acting = null;
        if (!who.Roles.Contains(role, StringComparer.Ordinal))
        {
            var forRole = who.Delegations.Where(d => d.DelegateUserId == who.UserId && d.Role == role
                && d.Status == ApprovalDelegationStatus.Active).ToList();
            acting = forRole.FirstOrDefault(d => d.IsActiveAt(nowUtc) && d.CoversProgramme(Programme));
            if (acting is null)
            {
                if (forRole.Any(d => d.IsActiveAt(nowUtc)))
                    return Result.Failure<(string, ApprovalDelegation?)>(
                        $"Your acting assignment as {ApprovalRoles.Label(stage)} does not cover the {Programme} programme.");
                if (forRole.FirstOrDefault(d => d.IsExpiredAt(nowUtc)) is { } expired)
                    return Result.Failure<(string, ApprovalDelegation?)>(
                        $"Your acting assignment as {ApprovalRoles.Label(stage)} ended on {expired.EndsAt.AddHours(1):dd MMM yyyy HH:mm}. It no longer gives you that role.");
                if (forRole.Any(d => nowUtc < d.StartsAt))
                    return Result.Failure<(string, ApprovalDelegation?)>(
                        $"Your acting assignment as {ApprovalRoles.Label(stage)} has not started yet.");
                // SOD-007 / A3: an administrator gets no approval role by being one.
                if (who.Roles.Contains(Roles.SystemAdmin, StringComparer.Ordinal))
                    return Result.Failure<(string, ApprovalDelegation?)>(
                        $"A system administrator cannot act as {ApprovalRoles.Label(stage)} without holding that role.");
                return Result.Failure<(string, ApprovalDelegation?)>(
                    $"You do not hold the {ApprovalRoles.Label(stage)} role, so you cannot decide this step.");
            }

            // The stand-in cannot carry the absent holder's signature onto a second stage.
            if (acting.DelegatorUserId == RequestedByUserId)
                return Result.Failure<(string, ApprovalDelegation?)>(
                    $"You are acting for {acting.DelegatorName}, who raised this request, so you cannot decide it.");
            if (_decisions.Any(d => (d.DeciderUserId == acting.DelegatorUserId || d.ActingForUserId == acting.DelegatorUserId) && d.Stage != stage))
                return Result.Failure<(string, ApprovalDelegation?)>(
                    $"You are acting for {acting.DelegatorName}, who already decided another stage of this request.");
        }

        // SOD-005: the limit is the server's, read at the moment of deciding.
        if (who.Limits.TryGetValue(stage, out var limit) && limit is { } max && Amount > max)
            return Result.Failure<(string, ApprovalDelegation?)>(
                $"{Currency} {Amount:N2} is above the {ApprovalRoles.Label(stage)} limit of {Currency} {max:N2}. Someone with a higher limit must decide, or the limit must be raised.");

        return Result.Success<(string, ApprovalDelegation?)>((role, acting));
    }

    /// <summary>
    /// Marks the approval as used by one posting. The posting orchestrator calls this after the gate
    /// passes; a second claim with a different key is refused, the same key is answered as already done.
    /// </summary>
    public Result ClaimExecution(string executionKey, string actorName, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(executionKey))
            return Result.Failure("The posting's key is required.");
        if (Status != ApprovalRequestStatus.Approved)
            return Result.Failure("Only an approved request can be executed.");
        if (ExecutionClaimKey is not null)
            return ExecutionClaimKey == executionKey.Trim()
                ? Result.Success()
                : Result.Failure("This approval has already been used by another posting.");
        ExecutionClaimKey = executionKey.Trim();
        ExecutionClaimedAt = nowUtc;
        Revision++;
        Record(ApprovalRequestEventType.ExecutionClaimed, Status, null, actorName, nowUtc, $"Used by posting {ExecutionClaimKey}.");
        return Result.Success();
    }

    // ── Reading ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>The evidence that makes up the current content: every file not since replaced.</summary>
    public IReadOnlyList<ApprovalEvidence> ActiveEvidence() =>
        _evidence.Where(e => _evidence.All(o => o.SupersedesEvidenceId != e.Id))
            .OrderBy(e => e.UploadedAt).ThenBy(e => e.Id).ToList();

    /// <summary>One SHA-256 over the current evidence set: what a decision records it saw.</summary>
    public string EvidenceFingerprint() => Fingerprint(ActiveEvidence());

    public static string Fingerprint(IEnumerable<ApprovalEvidence> evidence)
    {
        var lines = evidence.Select(e => $"{e.Id:N}:{e.Sha256}").OrderBy(l => l, StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).ToLowerInvariant();
    }

    public IReadOnlyList<ApprovalDecision> DecisionsOn(int version) =>
        _decisions.Where(d => d.RequestVersion == version).OrderBy(d => d.Stage).ThenBy(d => d.DecidedAt).ToList();

    public ApprovalRequestVersion? VersionRow(int version) => _versions.FirstOrDefault(v => v.Version == version);

    /// <summary>Everyone who may review this request and read its evidence: the requester, everyone who
    /// has decided on it, and holders (own role or acting assignment in force) of a stage it needs.</summary>
    public bool IsReviewer(Guid userId, IReadOnlyCollection<string> roles, IReadOnlyList<ApprovalDelegation> delegations, DateTime nowUtc)
    {
        if (userId == Guid.Empty) return false;
        if (userId == RequestedByUserId) return true;
        if (_decisions.Any(d => d.DeciderUserId == userId)) return true;
        var needed = RequiredStages.Select(s => ApprovalRoles.RoleFor(s, ActionType)).ToList();
        if (roles.Any(r => needed.Contains(r, StringComparer.Ordinal))) return true;
        return delegations.Any(d => d.DelegateUserId == userId && needed.Contains(d.Role, StringComparer.Ordinal)
            && d.IsActiveAt(nowUtc) && d.CoversProgramme(Programme));
    }

    public string StagesText() => string.Join(", ", RequiredStages.Select(ApprovalRoles.Label));

    // ── Internals ───────────────────────────────────────────────────────────────────────────────

    private void NewVersionAfterChange(ApprovalStage touched, ApprovalRoute route, string reason, Guid userId, string userName, DateTime nowUtc)
    {
        if (Status == ApprovalRequestStatus.Draft)
        {
            // Nothing has been decided on a draft and nothing is sealed: edit it in place.
            ApplyRoute(route);
            Revision++;
            return;
        }

        var previous = Version;
        var wasDeciding = IsAwaitingDecision || Status == ApprovalRequestStatus.Approved;
        if (Status == ApprovalRequestStatus.Approved)
        {
            // The approval was given on the old content and does not carry to the new.
            ApprovedAt = null;
            FinalDecisionId = null;
        }
        Version++;
        ApplyRoute(route);
        var stages = RequiredStages;

        // The first stage that sees what changed, among the stages this version needs; where none
        // of them comes at or after it, every stage is affected.
        var firstAffected = stages.FirstOrDefault(s => s >= touched);
        if (firstAffected == default) firstAffected = stages[0];

        var carried = new List<ApprovalStage>();
        if (wasDeciding)
        {
            foreach (var stage in stages.TakeWhile(s => s < firstAffected))
            {
                var earlier = _decisions.LastOrDefault(d => d.RequestVersion == previous && d.Stage == stage
                    && d.Outcome is ApprovalDecisionOutcome.Recommend or ApprovalDecisionOutcome.Approve);
                if (earlier is null) break;
                _decisions.Add(ApprovalDecision.Record(this, stage, earlier.Outcome, earlier.DeciderUserId, earlier.DeciderName,
                    earlier.RoleUsed, earlier.DelegationId, earlier.ActingForUserId, earlier.Comment, earlier.DecidedAt, carriedFrom: earlier));
                carried.Add(stage);
            }
            CurrentStage = stages.First(s => !carried.Contains(s));
            Status = carried.Count > 0 ? ApprovalRequestStatus.Pending : ApprovalRequestStatus.Submitted;
        }
        Seal(reason, firstAffected, userId, userName, nowUtc);
        Revision++;
    }

    private void ApplyRoute(ApprovalRoute route)
    {
        RequiredStagesCsv = ApprovalRoles.ToCsv(route.Stages);
        MatrixVersion = route.MatrixVersion;
        Escalated = route.Escalated;
        EscalationThreshold = route.EscalationThreshold;
        EvidenceRequired = route.EvidenceRequired;
    }

    private void Seal(string reason, ApprovalStage? firstAffected, Guid? userId, string userName, DateTime nowUtc) =>
        _versions.Add(ApprovalRequestVersion.Snapshot(this, reason, firstAffected, userId, userName, nowUtc));

    private void Record(ApprovalRequestEventType type, ApprovalRequestStatus? from, Guid? actorId, string actorName, DateTime nowUtc, string detail) =>
        _events.Add(ApprovalRequestEvent.Record(this, type, from ?? Status, actorId, actorName, nowUtc, detail));

    private static Result CheckAmount(ApprovalActionType action, decimal amount)
    {
        if (amount < 0)
            return Result.Failure("The amount cannot be negative.");
        // A settled historical loan certifies a zero opening position (CRMS-LR-015 HFC-004, HIST-025).
        if (amount == 0 && action is not (ApprovalActionType.NoMoneyExceptionResolution or ApprovalActionType.HistoricalOpeningCertification
                or ApprovalActionType.ReleaseGateSignOff or ApprovalActionType.ProductionActivationSignOff))
            return Result.Failure("The amount must be more than zero.");
        if (decimal.Round(amount, 2) != amount)
            return Result.Failure("The amount can have at most two decimal places.");
        return Result.Success();
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>A sealed version of a request: the content its decisions were made on. Written once.</summary>
public class ApprovalRequestVersion : Entity
{
    public Guid ApprovalRequestId { get; private set; }
    public int Version { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string? BorrowerId { get; private set; }
    public string RequiredStagesCsv { get; private set; } = string.Empty;
    public int MatrixVersion { get; private set; }
    public bool Escalated { get; private set; }
    public decimal? EscalationThreshold { get; private set; }
    public string EvidenceFingerprint { get; private set; } = string.Empty;
    public string EvidenceIdsCsv { get; private set; } = string.Empty;
    /// <summary>For a version made by a change: the first stage decided again.</summary>
    public ApprovalStage? FirstAffectedStage { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public Guid? CreatedByUserId { get; private set; }
    public string CreatedByName { get; private set; } = string.Empty;

    private ApprovalRequestVersion() { }

    internal static ApprovalRequestVersion Snapshot(ApprovalRequest r, string reason, ApprovalStage? firstAffected,
        Guid? userId, string userName, DateTime nowUtc)
    {
        var evidence = r.ActiveEvidence();
        var v = new ApprovalRequestVersion
        {
            ApprovalRequestId = r.Id,
            Version = r.Version,
            Amount = r.Amount,
            Currency = r.Currency,
            FacilityId = r.FacilityId,
            FacilityReference = r.FacilityReference,
            BorrowerId = r.BorrowerId,
            RequiredStagesCsv = r.RequiredStagesCsv,
            MatrixVersion = r.MatrixVersion,
            Escalated = r.Escalated,
            EscalationThreshold = r.EscalationThreshold,
            EvidenceFingerprint = ApprovalRequest.Fingerprint(evidence),
            EvidenceIdsCsv = string.Join(",", evidence.Select(e => e.Id.ToString("N"))),
            FirstAffectedStage = firstAffected,
            Reason = reason,
            CreatedByUserId = userId,
            CreatedByName = userName,
        };
        v.CreatedAt = nowUtc;
        v.SetAuditInfo(userName, isNew: true);
        v.CreatedAt = nowUtc;
        return v;
    }

    public IReadOnlyList<ApprovalStage> RequiredStages => ApprovalRoles.FromCsv(RequiredStagesCsv);
}

/// <summary>
/// One decision on one stage of one version (§10 FinancialApprovalDecision). Written once. A decision
/// carried over to a later version is a new row pointing at the original, with the original's decider,
/// time and evidence fingerprint.
/// </summary>
public class ApprovalDecision : Entity
{
    public Guid ApprovalRequestId { get; private set; }
    public int RequestVersion { get; private set; }
    public ApprovalStage Stage { get; private set; }
    public ApprovalDecisionOutcome Outcome { get; private set; }
    public Guid DeciderUserId { get; private set; }
    public string DeciderName { get; private set; } = string.Empty;
    /// <summary>The approval role the decider acted in.</summary>
    public string RoleUsed { get; private set; } = string.Empty;
    /// <summary>The acting assignment that gave the role, when the decider does not hold it.</summary>
    public Guid? DelegationId { get; private set; }
    public Guid? ActingForUserId { get; private set; }
    public string? Comment { get; private set; }
    public DateTime DecidedAt { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public Guid FacilityId { get; private set; }
    public int MatrixVersion { get; private set; }
    /// <summary>SHA-256 over the evidence set the decider saw (<see cref="ApprovalRequest.EvidenceFingerprint"/>).</summary>
    public string EvidenceFingerprint { get; private set; } = string.Empty;
    /// <summary>Each file's SHA-256, for reading the history without the files.</summary>
    public string EvidenceHashes { get; private set; } = string.Empty;
    public Guid? CarriedFromDecisionId { get; private set; }

    private ApprovalDecision() { }

    internal static ApprovalDecision Record(ApprovalRequest r, ApprovalStage stage, ApprovalDecisionOutcome outcome,
        Guid deciderUserId, string deciderName, string roleUsed, Guid? delegationId, Guid? actingForUserId, string? comment,
        DateTime decidedAt, ApprovalDecision? carriedFrom)
    {
        var evidence = r.ActiveEvidence();
        var d = new ApprovalDecision
        {
            ApprovalRequestId = r.Id,
            RequestVersion = r.Version,
            Stage = stage,
            Outcome = outcome,
            DeciderUserId = deciderUserId,
            DeciderName = deciderName,
            RoleUsed = roleUsed,
            DelegationId = delegationId,
            ActingForUserId = actingForUserId,
            Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
            DecidedAt = decidedAt,
            // A carried decision keeps what its decider actually saw.
            Amount = carriedFrom?.Amount ?? r.Amount,
            Currency = carriedFrom?.Currency ?? r.Currency,
            FacilityId = carriedFrom?.FacilityId ?? r.FacilityId,
            MatrixVersion = r.MatrixVersion,
            EvidenceFingerprint = carriedFrom?.EvidenceFingerprint ?? ApprovalRequest.Fingerprint(evidence),
            EvidenceHashes = carriedFrom?.EvidenceHashes ?? string.Join(",", evidence.Select(e => e.Sha256)),
            CarriedFromDecisionId = carriedFrom?.Id,
        };
        d.SetAuditInfo(deciderName, isNew: true);
        return d;
    }

    public bool IsPositive => Outcome is ApprovalDecisionOutcome.Recommend or ApprovalDecisionOutcome.Approve;
}

/// <summary>One uploaded file, fingerprinted on upload. Never replaced or deleted.</summary>
public class ApprovalEvidence : Entity
{
    public Guid ApprovalRequestId { get; private set; }
    public string EvidenceType { get; private set; } = string.Empty;
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string StoragePath { get; private set; } = string.Empty;
    /// <summary>SHA-256 of the bytes as uploaded, lower-case hex.</summary>
    public string Sha256 { get; private set; } = string.Empty;
    /// <summary>The file this one corrects; that one stays on the request, marked replaced.</summary>
    public Guid? SupersedesEvidenceId { get; private set; }
    public Guid UploadedByUserId { get; private set; }
    public string UploadedByName { get; private set; } = string.Empty;
    public DateTime UploadedAt { get; private set; }
    public int AddedInVersion { get; private set; }

    private ApprovalEvidence() { }

    internal static ApprovalEvidence Record(Guid requestId, string evidenceType, string fileName, string contentType, long sizeBytes,
        string storagePath, string sha256, Guid? supersedes, Guid userId, string userName, int version, DateTime nowUtc)
    {
        var e = new ApprovalEvidence
        {
            ApprovalRequestId = requestId,
            EvidenceType = evidenceType,
            FileName = fileName,
            ContentType = contentType,
            SizeBytes = sizeBytes,
            StoragePath = storagePath,
            Sha256 = sha256,
            SupersedesEvidenceId = supersedes,
            UploadedByUserId = userId,
            UploadedByName = userName,
            UploadedAt = nowUtc,
            AddedInVersion = version,
        };
        e.SetAuditInfo(userName, isNew: true);
        return e;
    }

    public static string HashOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
}

/// <summary>The request's own audit trail (§10 FinancialApprovalAudit). Written once.</summary>
public class ApprovalRequestEvent : Entity
{
    public Guid ApprovalRequestId { get; private set; }
    public ApprovalRequestEventType EventType { get; private set; }
    public ApprovalRequestStatus FromStatus { get; private set; }
    public ApprovalRequestStatus ToStatus { get; private set; }
    public int RequestVersion { get; private set; }
    public ApprovalStage? Stage { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    public DateTime OccurredAt { get; private set; }
    public string Detail { get; private set; } = string.Empty;
    public string CorrelationId { get; private set; } = string.Empty;
    /// <summary>Position in the request's trail, so the order is exact even within one moment.</summary>
    public int Sequence { get; private set; }

    private ApprovalRequestEvent() { }

    internal static ApprovalRequestEvent Record(ApprovalRequest r, ApprovalRequestEventType type, ApprovalRequestStatus from,
        Guid? actorId, string actorName, DateTime nowUtc, string detail)
    {
        var e = new ApprovalRequestEvent
        {
            ApprovalRequestId = r.Id,
            EventType = type,
            FromStatus = from,
            ToStatus = r.Status,
            RequestVersion = r.Version,
            Stage = r.CurrentStage,
            ActorUserId = actorId,
            ActorName = actorName,
            OccurredAt = nowUtc,
            Detail = detail.Length > 2000 ? detail[..2000] : detail,
            CorrelationId = r.CorrelationId,
            Sequence = r.Events.Count + 1,
        };
        e.SetAuditInfo(actorName, isNew: true);
        return e;
    }
}
