using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Posting;

/// <summary>Everything an instruction is raised with (CRMS-LR-013 §7). Checked by the orchestrator first.</summary>
public sealed record PostingInstructionDraft(
    FinancialTransactionType Type,
    PostingSourceSystem SourceSystem,
    string SourceTransactionId,
    Guid FacilityId,
    string FacilityReference,
    string Programme,
    string? BorrowerId,
    decimal Amount,
    string Currency,
    DateOnly ValueDate,
    Guid? ApprovalRequestId,
    int? ApprovalVersion,
    PostingComponent? Component = null,
    string? GroupReference = null,
    Guid? ReversesInstructionId = null,
    long? ReversesCbsTransactionId = null,
    string? Narrative = null,
    string? ExternalId = null,
    decimal? ReplacementAmount = null);

/// <summary>
/// One money posting the CRMS asks core banking to make, or one core banking made itself that the CRMS consumes
/// (CRMS-LR-013, CRMSQA#17). Core banking stays the ledger and the GL: this is the CRMS's record of what was
/// authorised, what was sent, what core banking answered and what the read-back confirmed.
/// <para>
/// <see cref="IdempotencyKey"/> is the CRMS-generated externalId core banking stores on the transaction. It is
/// fixed when the instruction is created and stored before anything is sent, and every send of this instruction
/// carries the same one: core banking refuses a second transaction with it, which is the only duplicate guard
/// core banking gives (it ignores an Idempotency-Key header). The database refuses a second instruction for the
/// same key, source transaction or approval.
/// </para>
/// <para>
/// The business fields never change after creation; only the statuses move, by the transitions below, each
/// recorded in the audit trail. A confirmed instruction is never deleted and never goes back.
/// </para>
/// </summary>
public class FinancialPostingInstruction : AggregateRoot
{
    public const int MaxKeyLength = 60;

    public string Reference { get; private set; } = string.Empty;
    public FinancialTransactionType TransactionType { get; private set; }
    public PostingComponent? Component { get; private set; }
    /// <summary>The mixed repayment the component belongs to (FT-004).</summary>
    public string? GroupReference { get; private set; }
    public PostingSourceSystem SourceSystem { get; private set; }
    public string SourceTransactionId { get; private set; } = string.Empty;

    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string? BorrowerId { get; private set; }
    public long? CbsLoanId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateOnly ValueDate { get; private set; }
    /// <summary>The bank day it was sent, or core banking's submitted-on day once confirmed.</summary>
    public DateOnly? PostingDate { get; private set; }
    public string? Narrative { get; private set; }

    public Guid? ApprovalRequestId { get; private set; }
    public int? ApprovalVersion { get; private set; }
    /// <summary>The approval matrix version the approval was routed by (ApprovalPolicyVersion).</summary>
    public int? ApprovalPolicyVersion { get; private set; }
    public Guid? ApprovalFinalDecisionId { get; private set; }

    public Guid? AccountMappingId { get; private set; }
    public int? AccountMappingVersion { get; private set; }
    public long? CbsPaymentTypeId { get; private set; }
    public long? CbsChargeId { get; private set; }

    public Guid? ReversesInstructionId { get; private set; }
    public long? ReversesCbsTransactionId { get; private set; }
    public Guid? ReversedByInstructionId { get; private set; }
    /// <summary>
    /// A partial reversal (CRMS-LR-014 RC-004): what stays on the loan in place of the transaction undone. Core banking's adjust
    /// command undoes the transaction and posts this amount again as a new repayment carrying this instruction's externalId, in
    /// one step. Null for a whole reversal (undo).
    /// </summary>
    public decimal? ReplacementAmount { get; private set; }
    /// <summary>
    /// The database's one-live-reversal-per-transaction guard (CRMS-LR-014 REV-005): "{loan}:{transaction}" from the moment a
    /// reversal is approved for sending until it is refused or stopped, when it is cleared so a controlled retry or a new
    /// request can take it. Core banking would undo the same transaction twice; this unique column is what stops it.
    /// </summary>
    public string? ReversalSlot { get; private set; }
    /// <summary>The replacement transaction a partial reversal left on the loan, once core banking confirmed it.</summary>
    public long? ReplacementCbsTransactionId =>
        _confirmations.LastOrDefault(c => c.ConfirmationStatus == ReplacementStatus) is { } r && long.TryParse(r.CbsReference, out var id) ? id : null;

    public const string ReplacementStatus = "Replacement";

    /// <summary>
    /// What of this posting still stands on the loan after a partial reversal (CRMS-LR-014 RC-004): the replacement core banking
    /// posted in its place. Null while nothing of it was partially reversed. The posting stays Confirmed, because part of it still
    /// stands; it becomes Reversed only when what stands is reversed too.
    /// </summary>
    public decimal? StandingAmount { get; private set; }
    /// <summary>The core banking transaction that now carries <see cref="StandingAmount"/> (the latest partial reversal's replacement).</summary>
    public long? StandingCbsTransactionId { get; private set; }

    /// <summary>Partly undone: confirmed, with a partial reversal's replacement standing in its place.</summary>
    public bool IsPartiallyReversed => Status == PostingStatus.Confirmed && StandingAmount is not null;

    /// <summary>What of it core banking holds on the loan now: nothing once reversed, the replacement once partially reversed,
    /// otherwise the amount itself. Meaningful once confirmed.</summary>
    public decimal AmountOnLoan => Status == PostingStatus.Reversed ? 0m : StandingAmount ?? Amount;

    /// <summary>The core banking transaction that carries it on the loan now: the standing replacement after a partial reversal,
    /// otherwise its own transaction.</summary>
    public long? CbsTransactionOnLoan => StandingCbsTransactionId ?? (long.TryParse(ExternalTransactionReference, out var t) ? t : null);

    public string IdempotencyKey { get; private set; } = string.Empty;
    public string CorrelationId { get; private set; } = string.Empty;

    public PostingStatus Status { get; private set; }
    public PostingApprovalStatus ApprovalStatus { get; private set; }
    public PostingGlStatus GlStatus { get; private set; }
    public PostingReconciliationStatus ReconciliationStatus { get; private set; }
    /// <summary>Core banking's transaction id (or charge id) once confirmed: the authoritative reference.</summary>
    public string? ExternalTransactionReference { get; private set; }
    public string? GlJournalReference { get; private set; }
    /// <summary>Why it is held, refused, rejected or failed, in words.</summary>
    public string? StatusReason { get; private set; }

    public Guid CreatedByUserId { get; private set; }
    public string CreatedByName { get; private set; } = string.Empty;
    public DateTime? LastAttemptAt { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime? ConfirmedAt { get; private set; }
    public DateTime? ReconciledAt { get; private set; }
    /// <summary>The as-of time of the newest read-back applied: an older read never overwrites a newer one.</summary>
    public DateTime? LastReadBackAt { get; private set; }
    /// <summary>When the outcome first became unknown, for the settle time before it is raised as an exception.</summary>
    public DateTime? UnknownSince { get; private set; }

    /// <summary>Concurrency token, raised on every change: of two workers acting on the same state, only one lands.</summary>
    public int Version { get; private set; }

    private readonly List<FinancialPostingAttempt> _attempts = [];
    private readonly List<FinancialPostingConfirmation> _confirmations = [];
    private readonly List<FinancialPostingAudit> _audit = [];
    public IReadOnlyList<FinancialPostingAttempt> Attempts => _attempts.AsReadOnly();
    public IReadOnlyList<FinancialPostingConfirmation> Confirmations => _confirmations.AsReadOnly();
    public IReadOnlyList<FinancialPostingAudit> AuditTrail => _audit.AsReadOnly();

    private FinancialPostingInstruction() { }

    public FinancialTransactionTypeRule Rule => FinancialTransactionTypes.Of(TransactionType);

    /// <summary>The CRMS's externalId for an instruction: short, unique, and only letters, digits and dashes.</summary>
    public static string NewKey(Guid id) => $"CRMS-PI-{id:N}";

    /// <summary>
    /// An externalId the source fixes itself from its own durable identity (a grain offset's allocation, CRMS-LR-009 §8):
    /// "CRMS-", then letters, digits and hyphens, at most <see cref="MaxKeyLength"/> characters. The same source can then
    /// never reach core banking under two identities, even if its instruction row were lost.
    /// </summary>
    public static bool IsValidExternalId(string? key) =>
        key is { Length: > 5 and <= MaxKeyLength } && key.StartsWith("CRMS-", StringComparison.Ordinal)
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public static Result<FinancialPostingInstruction> Create(PostingInstructionDraft d, Guid userId, string userName, DateTime nowUtc,
        string? correlationId = null)
    {
        var rule = FinancialTransactionTypes.Of(d.Type);
        if (d.FacilityId == Guid.Empty)
            return Result.Failure<FinancialPostingInstruction>("A posting needs the facility it is for.");
        if (string.IsNullOrWhiteSpace(d.SourceTransactionId))
            return Result.Failure<FinancialPostingInstruction>("A posting needs the id of the transaction it comes from.");
        if (d.SourceTransactionId.Trim().Length > 120)
            return Result.Failure<FinancialPostingInstruction>("The source transaction id is longer than 120 characters.");
        if (d.Amount <= 0)
            return Result.Failure<FinancialPostingInstruction>("A posting's amount must be more than zero.");
        if (decimal.Round(d.Amount, 2) != d.Amount)
            return Result.Failure<FinancialPostingInstruction>("A posting's amount has at most two decimal places.");
        if (string.IsNullOrWhiteSpace(d.Currency) || d.Currency.Trim().Length != 3)
            return Result.Failure<FinancialPostingInstruction>("A posting needs a three-letter currency.");
        if (rule.IsConsumed)
            return Result.Failure<FinancialPostingInstruction>($"{rule.Code} is posted by core banking itself; the CRMS only consumes it.");
        if (d.ApprovalRequestId is null || d.ApprovalVersion is null)
            return Result.Failure<FinancialPostingInstruction>($"{rule.Code} needs a completed approval (CRMS-LR-012) and its version.");
        if (d.Type == FinancialTransactionType.MixedRepayment && (d.Component is null || string.IsNullOrWhiteSpace(d.GroupReference)))
            return Result.Failure<FinancialPostingInstruction>("A mixed repayment component names whether it is cash or grain and the mixed repayment it belongs to.");
        if (d.Type != FinancialTransactionType.MixedRepayment && d.Component is not null)
            return Result.Failure<FinancialPostingInstruction>("Only a mixed repayment carries a cash or grain component.");
        if (d.Type == FinancialTransactionType.RepaymentReversal && d.ReversesCbsTransactionId is null)
            return Result.Failure<FinancialPostingInstruction>("A reversal names the core banking transaction it undoes.");
        if (d.Type != FinancialTransactionType.RepaymentReversal && (d.ReversesCbsTransactionId is not null || d.ReversesInstructionId is not null))
            return Result.Failure<FinancialPostingInstruction>("Only a reversal names a transaction it undoes.");
        if (d.ReplacementAmount is not null && d.Type != FinancialTransactionType.RepaymentReversal)
            return Result.Failure<FinancialPostingInstruction>("Only a partial reversal leaves an amount in place of what it undoes.");
        if (d.ReplacementAmount is { } rest && (rest <= 0 || decimal.Round(rest, 2) != rest))
            return Result.Failure<FinancialPostingInstruction>("What a partial reversal leaves on the loan is more than zero, with at most two decimal places.");
        if (d.ExternalId is not null && !IsValidExternalId(d.ExternalId))
            return Result.Failure<FinancialPostingInstruction>(
                $"An externalId starts with CRMS-, holds only letters, digits and hyphens, and is at most {MaxKeyLength} characters.");

        var i = new FinancialPostingInstruction();
        i.Fill(d, rule, userId, userName, nowUtc, correlationId);
        i.Status = PostingStatus.Draft;
        i.ApprovalStatus = PostingApprovalStatus.Pending;
        i.Log("Created", null, PostingStatus.Draft.ToString(), userName, nowUtc,
            $"{rule.Code} {rule.Label} for {d.Amount:N2} {i.Currency} on {d.FacilityReference}, from {d.SourceSystem} {d.SourceTransactionId}.");
        return Result.Success(i);
    }

    /// <summary>
    /// FT-001 and FT-005: a transaction core banking posted itself (a disbursement, an interest posting), recorded
    /// from the read-back so it has its own GL check and audit. No approval and nothing sent.
    /// </summary>
    public static Result<FinancialPostingInstruction> Consume(FinancialTransactionType type, Guid facilityId, string facilityReference,
        string programme, string? borrowerId, long cbsLoanId, long cbsTransactionId, decimal amount, string currency, DateOnly valueDate,
        DateOnly? postingDate, DateTime readAtUtc, string? correlationId)
    {
        var rule = FinancialTransactionTypes.Of(type);
        if (!rule.IsConsumed)
            return Result.Failure<FinancialPostingInstruction>($"{rule.Code} is sent by the CRMS, not consumed.");
        if (amount <= 0)
            return Result.Failure<FinancialPostingInstruction>("A consumed posting has an amount above zero.");
        var source = $"CBS:{cbsLoanId}:{cbsTransactionId}";
        var i = new FinancialPostingInstruction();
        i.Fill(new PostingInstructionDraft(type, PostingSourceSystem.CoreBanking, source, facilityId, facilityReference, programme,
            borrowerId, amount, currency, valueDate, null, null), rule, Guid.Empty, "Core banking", readAtUtc, correlationId);
        i.CbsLoanId = cbsLoanId;
        i.ApprovalStatus = PostingApprovalStatus.NotRequired;
        i.Status = PostingStatus.Draft;
        i.Log("Created", null, PostingStatus.Draft.ToString(), "Core banking", readAtUtc,
            $"{rule.Code} {rule.Label} of {amount:N2} {i.Currency} posted by core banking as transaction {cbsTransactionId}; consumed, not sent.");
        i.Confirm(new FinancialPostingConfirmation(i.Id, cbsTransactionId.ToString(), cbsLoanId, amount, i.Currency, valueDate, postingDate,
            "Posted", "Loan read-back", readAtUtc), readAtUtc, "Core banking read-back");
        return Result.Success(i);
    }

    private void Fill(PostingInstructionDraft d, FinancialTransactionTypeRule rule, Guid userId, string userName, DateTime nowUtc, string? correlationId)
    {
        Reference = $"PI-{nowUtc:yyyyMMdd}-{Id.ToString("N")[..8].ToUpperInvariant()}";
        TransactionType = d.Type;
        Component = d.Component;
        GroupReference = string.IsNullOrWhiteSpace(d.GroupReference) ? null : d.GroupReference.Trim();
        SourceSystem = d.SourceSystem;
        SourceTransactionId = d.SourceTransactionId.Trim();
        FacilityId = d.FacilityId;
        FacilityReference = d.FacilityReference;
        Programme = d.Programme;
        BorrowerId = string.IsNullOrWhiteSpace(d.BorrowerId) ? null : d.BorrowerId.Trim();
        Amount = d.Amount;
        Currency = d.Currency.Trim().ToUpperInvariant();
        ValueDate = d.ValueDate;
        Narrative = string.IsNullOrWhiteSpace(d.Narrative) ? null : d.Narrative.Trim();
        ApprovalRequestId = d.ApprovalRequestId;
        ApprovalVersion = d.ApprovalVersion;
        ReversesInstructionId = d.ReversesInstructionId;
        ReversesCbsTransactionId = d.ReversesCbsTransactionId;
        ReplacementAmount = d.ReplacementAmount;
        IdempotencyKey = d.ExternalId ?? NewKey(Id);
        CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("N") : correlationId.Trim();
        CreatedByUserId = userId;
        CreatedByName = userName;
        GlStatus = PostingGlStatus.NotChecked;
        ReconciliationStatus = PostingReconciliationStatus.NotReconciled;
        Version = 1;
        CreatedAt = nowUtc;
        CreatedBy = userName;
    }

    // ── Stage B and C: approval verified, readiness passed ───────────────────────────────────────

    /// <summary>The approval gate found the approval complete for this amount, loan and version, and the
    /// mapping in force was fixed to the instruction.</summary>
    public Result MarkApproved(int matrixVersion, Guid? finalDecisionId, PostingAccountMapping mapping, long cbsLoanId, string actor, DateTime at)
    {
        if (Status != PostingStatus.Draft)
            return Result.Failure($"Only a draft can be approved for posting; this one is {Status}.");
        if (mapping.TransactionType != FinancialTransactionTypes.MappingTypeFor(TransactionType, Component)
            || mapping.Status != PostingAccountMappingStatus.Active)
            return Result.Failure("The account mapping is not the active one for this transaction type.");
        ApprovalStatus = PostingApprovalStatus.Verified;
        ApprovalPolicyVersion = matrixVersion;
        ApprovalFinalDecisionId = finalDecisionId;
        AccountMappingId = mapping.Id;
        AccountMappingVersion = mapping.Version;
        CbsPaymentTypeId = mapping.CbsPaymentTypeId;
        CbsChargeId = mapping.CbsChargeId;
        CbsLoanId = cbsLoanId;
        if (TransactionType == FinancialTransactionType.RepaymentReversal)
            ReversalSlot = SlotOf(cbsLoanId, ReversesCbsTransactionId!.Value);
        return Move(PostingStatus.Approved, actor, at, $"Approval {ApprovalRequestId} v{ApprovalVersion} verified (matrix v{matrixVersion}); " +
            $"account mapping v{mapping.Version}.");
    }

    public Result Queue(string actor, DateTime at)
    {
        if (Status != PostingStatus.Approved)
            return Result.Failure($"Only an approved instruction can be queued; this one is {Status}.");
        return Move(PostingStatus.Queued, actor, at, "Ready for posting.");
    }

    /// <summary>
    /// A controlled retry of an instruction core banking refused, or one two people found never reached core banking:
    /// queued again under the same externalId, so if anything did land, core banking refuses the repeat and the
    /// read-back finds the original.
    /// </summary>
    public Result Retry(string actor, DateTime at, string reason)
    {
        if (Status is not (PostingStatus.Rejected or PostingStatus.Failed))
            return Result.Failure($"Only a rejected or failed instruction can be retried; this one is {Status}.");
        if (ApprovalStatus != PostingApprovalStatus.Verified)
            return Result.Failure("Only an instruction whose approval was verified can be retried.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say why it is being retried.");
        StatusReason = null;
        return Move(PostingStatus.Queued, actor, at, $"Retried under the same reference {IdempotencyKey}: {reason.Trim()}");
    }

    /// <summary>Stopped before the call: the last checks failed, or a switch is off. Nothing was sent.</summary>
    public Result Block(string reason, string actor, DateTime at, bool approvalRefused = false)
    {
        if (Status is not (PostingStatus.Draft or PostingStatus.Approved or PostingStatus.Queued or PostingStatus.Sending))
            return Result.Failure($"An instruction that is {Status} cannot be stopped before sending.");
        if (Status == PostingStatus.Sending && _attempts.Count(a => a.AttemptNumber == AttemptCount) > 0)
            return Result.Failure("This instruction already reached core banking; it is resolved by reading the loan back.");
        if (approvalRefused) ApprovalStatus = PostingApprovalStatus.Refused;
        StatusReason = Cut(reason, 2000);
        return Move(PostingStatus.Failed, actor, at, StatusReason);
    }

    // ── Stage D and E: durable before the call, then the call's answer ───────────────────────────

    /// <summary>Persisted before the call goes out: a crash after this leaves the instruction Sending, which the
    /// recovery treats as unknown and resolves by reading the loan back, never by sending again.</summary>
    public Result BeginSend(DateTime at)
    {
        if (Status != PostingStatus.Queued)
            return Result.Failure($"Only a queued instruction can be sent; this one is {Status}.");
        AttemptCount++;
        LastAttemptAt = at;
        PostingDate ??= Servicing.CreditFacility.BankDate(at);
        return Move(PostingStatus.Sending, "Posting orchestrator", at, $"Attempt {AttemptCount} sent to core banking as {IdempotencyKey}.");
    }

    public Result RecordAttempt(FinancialPostingAttempt attempt, DateTime at)
    {
        if (Status != PostingStatus.Sending)
            return Result.Failure($"An attempt is recorded only while sending; this instruction is {Status}.");
        if (_attempts.Any(a => a.AttemptNumber == attempt.AttemptNumber))
            return Result.Failure($"Attempt {attempt.AttemptNumber} is already recorded.");
        _attempts.Add(attempt);
        return attempt.Outcome switch
        {
            PostingAttemptOutcome.Committed or PostingAttemptOutcome.AwaitingCoreBankingApproval or PostingAttemptOutcome.AlreadyApplied =>
                Move(PostingStatus.Sent, "Posting orchestrator", at,
                    attempt.Outcome == PostingAttemptOutcome.AwaitingCoreBankingApproval
                        ? "Core banking accepted it for approval by a second user there; nothing moves until then."
                        : $"Core banking answered {attempt.ResponseStatus}; waiting for the read-back to confirm."),
            PostingAttemptOutcome.Rejected => RejectInner(attempt.Error ?? "Core banking refused the posting.", at),
            PostingAttemptOutcome.Blocked => BlockAfterAttempt(attempt.Error ?? "The CRMS's guard stopped the call.", at),
            _ => MarkUnknown(attempt.Error ?? "Core banking's answer was lost.", at),
        };
    }

    private Result RejectInner(string reason, DateTime at)
    {
        StatusReason = Cut(reason, 2000);
        return Move(PostingStatus.Rejected, "Posting orchestrator", at, $"Core banking refused it: {StatusReason}");
    }

    private Result BlockAfterAttempt(string reason, DateTime at)
    {
        StatusReason = Cut(reason, 2000);
        return Move(PostingStatus.Failed, "Posting orchestrator", at, StatusReason);
    }

    /// <summary>The answer is lost or ambiguous. Only a read-back resolves it.</summary>
    public Result MarkUnknown(string reason, DateTime at)
    {
        if (Status is not (PostingStatus.Sending or PostingStatus.Sent))
            return Result.Failure($"Only an instruction being sent can become unknown; this one is {Status}.");
        StatusReason = Cut(reason, 2000);
        UnknownSince ??= at;
        return Move(PostingStatus.Unknown, "Posting orchestrator", at, $"Outcome unknown: {StatusReason}");
    }

    // ── Stage F: the read-back ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Takes a read-back taken at <paramref name="readAtUtc"/> into account only if it is newer than the last one
    /// applied (CBS-022): a late answer from an older read never overwrites a newer state.
    /// </summary>
    public bool TakeReadBack(DateTime readAtUtc)
    {
        if (LastReadBackAt is { } last && readAtUtc <= last)
            return false;
        LastReadBackAt = readAtUtc;
        Version++;
        return true;
    }

    public bool IsAwaitingReadBack => Status is PostingStatus.Sending or PostingStatus.Sent or PostingStatus.Unknown;

    /// <summary>
    /// Core banking holds it: the authoritative confirmation (CBS-001). The same confirmation again changes
    /// nothing (CBS-011). Found after being recorded as rejected or not posted, it is still confirmed (the read-back
    /// wins) and the caller raises the difference.
    /// </summary>
    public Result<bool> Confirm(FinancialPostingConfirmation confirmation, DateTime at, string actor)
    {
        if (_confirmations.Any(c => c.CbsReference == confirmation.CbsReference && c.ConfirmationStatus == confirmation.ConfirmationStatus))
            return Result.Success(false);
        if (Status is PostingStatus.Confirmed or PostingStatus.Reversed)
            return Result.Failure<bool>($"The instruction is already {Status} as {ExternalTransactionReference}; a second core banking transaction is a duplicate.");
        if (Status is not (PostingStatus.Draft or PostingStatus.Sending or PostingStatus.Sent or PostingStatus.Unknown
            or PostingStatus.Rejected or PostingStatus.Failed))
            return Result.Failure<bool>($"An instruction that is {Status} cannot be confirmed.");
        if (Status == PostingStatus.Draft && SourceSystem != PostingSourceSystem.CoreBanking)
            return Result.Failure<bool>("A draft the CRMS has not sent cannot be confirmed.");
        var was = Status;
        _confirmations.Add(confirmation);
        ExternalTransactionReference = confirmation.CbsReference;
        CbsLoanId ??= confirmation.CbsLoanId;
        if (confirmation.PostingDate is { } pd) PostingDate = pd;
        ConfirmedAt = at;
        UnknownSince = null;
        StatusReason = was is PostingStatus.Rejected or PostingStatus.Failed
            ? $"Found in core banking after being recorded as {was}: the read-back is what counts."
            : null;
        GlStatus = PostingGlStatus.NotChecked;
        var moved = Move(PostingStatus.Confirmed, actor, at,
            $"Core banking holds it as {confirmation.CbsReference}: {confirmation.ConfirmedAmount:N2} {confirmation.Currency}, value {confirmation.ValueDate:yyyy-MM-dd}.");
        return moved.IsSuccess ? Result.Success(true) : Result.Failure<bool>(moved.Error);
    }

    /// <summary>
    /// The read-back did not find it. Core banking answered a definite refusal: the instruction stays Rejected.
    /// Otherwise it stays (or becomes) Unknown: nothing is resent.
    /// </summary>
    public Result NotFoundOnReadBack(DateTime at)
    {
        if (Status is PostingStatus.Sending)
            return MarkUnknown("The call never finished and the loan does not show the posting yet.", at);
        if (Status is PostingStatus.Sent or PostingStatus.Unknown)
        {
            UnknownSince ??= at;
            Log("ReadBack", Status.ToString(), Status.ToString(), "Posting orchestrator", at, "The loan read back does not show the posting yet.");
            return Result.Success();
        }
        return Result.Success();
    }

    /// <summary>
    /// An unknown outcome two people resolved as never posted (ApprovalActionType.UnknownPostingResolution), after a
    /// fresh read-back found nothing. The instruction is Failed; a retry, if any, goes under the same externalId.
    /// </summary>
    public Result ResolveAsNotPosted(Guid resolutionApprovalId, string actor, DateTime at)
    {
        // Never one still being sent (Sending): only a settled unknown, or a send the loan read back without.
        if (Status is not (PostingStatus.Unknown or PostingStatus.Sent) || UnknownSince is null)
            return Result.Failure($"Only an unknown outcome is resolved this way; this instruction is {Status}.");
        StatusReason = $"Resolved as not posted by approval {resolutionApprovalId}, after the loan read back without it.";
        UnknownSince = null;
        return Move(PostingStatus.Failed, actor, at, StatusReason);
    }

    // ── Stage G: GL, and the four-way reconciliation ─────────────────────────────────────────────

    public Result RecordGl(PostingGlStatus gl, string? journalReference, string? reason, DateTime at)
    {
        if (Status is not (PostingStatus.Confirmed or PostingStatus.Reversed))
            return Result.Failure("GL is checked only for a posting core banking confirmed.");
        if (gl == GlStatus && journalReference == GlJournalReference)
            return Result.Success();
        var was = GlStatus;
        GlStatus = gl;
        GlJournalReference = journalReference ?? GlJournalReference;
        if (gl == PostingGlStatus.Hold)
        {
            ReconciliationStatus = PostingReconciliationStatus.Hold;
            StatusReason = Cut(reason, 2000);
        }
        Version++;
        Log("GlChecked", was.ToString(), gl.ToString(), "GL reconciliation", at, reason);
        return Result.Success();
    }

    /// <summary>
    /// Reconciled only when core banking confirmed it, the GL journal matched (or core banking writes none for this
    /// type) and the CRMS mirror holds the transaction (CBS-009). Anything less is a hold or still pending.
    /// </summary>
    public Result Reconcile(bool mirrorHoldsIt, string? holdReason, DateTime at)
    {
        if (Status is not (PostingStatus.Confirmed or PostingStatus.Reversed))
            return Result.Failure("Only a confirmed posting can be reconciled.");
        var was = ReconciliationStatus;
        if (holdReason is not null)
        {
            ReconciliationStatus = PostingReconciliationStatus.Hold;
            StatusReason = Cut(holdReason, 2000);
        }
        else if (GlStatus is PostingGlStatus.Confirmed or PostingGlStatus.NotApplicable && mirrorHoldsIt)
        {
            ReconciliationStatus = PostingReconciliationStatus.Reconciled;
            ReconciledAt ??= at;
            StatusReason = null;
        }
        else
        {
            ReconciliationStatus = PostingReconciliationStatus.NotReconciled;
        }
        if (was != ReconciliationStatus)
        {
            Version++;
            Log("Reconciliation", was.ToString(), ReconciliationStatus.ToString(), "GL reconciliation", at, holdReason);
        }
        return Result.Success();
    }

    // ── Reversal ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>A confirmed reversal undid this posting. The original row stays, marked reversed.</summary>
    public Result MarkReversed(Guid reversalInstructionId, string actor, DateTime at)
    {
        if (Status == PostingStatus.Reversed && ReversedByInstructionId == reversalInstructionId)
            return Result.Success();
        if (Status != PostingStatus.Confirmed)
            return Result.Failure($"Only a confirmed posting can be reversed; this one is {Status}.");
        ReversedByInstructionId = reversalInstructionId;
        return Move(PostingStatus.Reversed, actor, at, $"Reversed by instruction {reversalInstructionId}.");
    }

    /// <summary>
    /// A confirmed partial reversal undid this posting and core banking posted <paramref name="standingAmount"/> again in its place
    /// as <paramref name="standingCbsTransactionId"/> (CRMS-LR-014 RC-004). The posting stays Confirmed, as part of it still stands;
    /// a later partial reversal of the replacement moves what stands on again.
    /// </summary>
    public Result MarkPartiallyReversed(Guid reversalInstructionId, decimal standingAmount, long? standingCbsTransactionId, string actor, DateTime at)
    {
        if (Status == PostingStatus.Confirmed && ReversedByInstructionId == reversalInstructionId && StandingAmount == standingAmount)
            return Result.Success();
        if (Status != PostingStatus.Confirmed)
            return Result.Failure($"Only a confirmed posting can be partially reversed; this one is {Status}.");
        if (standingAmount <= 0 || standingAmount >= (StandingAmount ?? Amount))
            return Result.Failure($"What stands after a partial reversal is more than nothing and less than the {StandingAmount ?? Amount:N2} that stood.");
        var before = StandingAmount ?? Amount;
        ReversedByInstructionId = reversalInstructionId;
        StandingAmount = standingAmount;
        StandingCbsTransactionId = standingCbsTransactionId;
        Version++;
        ModifiedAt = at;
        ModifiedBy = actor;
        Log("PartiallyReversed", before.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            standingAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), actor, at,
            $"Partially reversed by instruction {reversalInstructionId}: {standingAmount:N2} stands as transaction {standingCbsTransactionId}.");
        return Result.Success();
    }

    // ── The issue's state machine, worked out ────────────────────────────────────────────────────

    public PostingLifecycleStage LifecycleStage(bool reversalInFlight = false) => Status switch
    {
        PostingStatus.Draft => ApprovalStatus == PostingApprovalStatus.Pending ? PostingLifecycleStage.PendingApproval : PostingLifecycleStage.Draft,
        PostingStatus.Approved => PostingLifecycleStage.ApprovedForPosting,
        PostingStatus.Queued => TransactionType == FinancialTransactionType.RepaymentReversal ? PostingLifecycleStage.ReversalRequested : PostingLifecycleStage.ReadyForPosting,
        PostingStatus.Sending => TransactionType == FinancialTransactionType.RepaymentReversal ? PostingLifecycleStage.ReversalPending : PostingLifecycleStage.PostingSubmitted,
        PostingStatus.Sent => TransactionType == FinancialTransactionType.RepaymentReversal ? PostingLifecycleStage.ReversalPending : PostingLifecycleStage.PostingPending,
        PostingStatus.Unknown => PostingLifecycleStage.PostingUnknown,
        PostingStatus.Rejected => PostingLifecycleStage.PostingRejected,
        PostingStatus.Failed => PostingLifecycleStage.NotPosted,
        PostingStatus.Reversed => PostingLifecycleStage.Reversed,
        PostingStatus.Confirmed when reversalInFlight => PostingLifecycleStage.ReversalPending,
        PostingStatus.Confirmed => ReconciliationStatus switch
        {
            PostingReconciliationStatus.Reconciled => PostingLifecycleStage.Reconciled,
            PostingReconciliationStatus.Hold => PostingLifecycleStage.ReconciliationHold,
            _ => GlStatus switch
            {
                PostingGlStatus.Confirmed or PostingGlStatus.NotApplicable => PostingLifecycleStage.GLConfirmed,
                PostingGlStatus.Pending => PostingLifecycleStage.GLPending,
                PostingGlStatus.Hold => PostingLifecycleStage.ReconciliationHold,
                _ => PostingLifecycleStage.CBSConfirmed,
            },
        },
        _ => PostingLifecycleStage.Draft,
    };

    /// <summary>Holds the loan for other postings: sent or being sent and not yet resolved.</summary>
    public bool IsInFlight => Status is PostingStatus.Sending or PostingStatus.Sent or PostingStatus.Unknown;

    /// <summary>Counts against what the loan still owes until it is resolved one way or the other.</summary>
    public bool IsOutstandingClaim => Rule.ReducesObligation && Status is PostingStatus.Approved or PostingStatus.Queued
        or PostingStatus.Sending or PostingStatus.Sent or PostingStatus.Unknown;

    // ── Internals ────────────────────────────────────────────────────────────────────────────────

    public static string SlotOf(long cbsLoanId, long cbsTransactionId) => $"{cbsLoanId}:{cbsTransactionId}";

    /// <summary>
    /// A partial reversal's replacement (CRMS-LR-014 RC-004), as the read-back found it: the new core banking transaction carrying
    /// this instruction's externalId and what stays on the loan. Written once, beside the reversal's own confirmation.
    /// </summary>
    public Result RecordReplacement(FinancialPostingConfirmation replacement)
    {
        if (ReplacementAmount is null)
            return Result.Failure("Only a partial reversal leaves a replacement.");
        if (_confirmations.Any(c => c.ConfirmationStatus == ReplacementStatus))
            return Result.Success();
        if (replacement.ConfirmationStatus != ReplacementStatus)
            return Result.Failure("A replacement is recorded as such.");
        _confirmations.Add(replacement);
        Version++;
        Log("Replacement", Status.ToString(), Status.ToString(), "Core banking read-back", replacement.ConfirmedAt,
            $"Core banking holds {replacement.ConfirmedAmount:N2} on the loan as transaction {replacement.CbsReference} in place of {ReversesCbsTransactionId}.");
        return Result.Success();
    }

    private Result Move(PostingStatus to, string actor, DateTime at, string? note)
    {
        var from = Status;
        Status = to;
        // The reversal slot follows the instruction: let go when it is refused or stopped, taken again by a controlled retry.
        if (TransactionType == FinancialTransactionType.RepaymentReversal)
        {
            if (to is PostingStatus.Rejected or PostingStatus.Failed) ReversalSlot = null;
            else if (to == PostingStatus.Queued && CbsLoanId is { } loan && ReversesCbsTransactionId is { } txn) ReversalSlot = SlotOf(loan, txn);
        }
        Version++;
        ModifiedAt = at;
        ModifiedBy = actor;
        Log("Status", from.ToString(), to.ToString(), actor, at, note);
        return Result.Success();
    }

    private void Log(string action, string? oldValue, string? newValue, string actor, DateTime at, string? note) =>
        _audit.Add(new FinancialPostingAudit(Id, _audit.Count + 1, action, oldValue, newValue, actor, at, CorrelationId, Cut(note, 2000)));

    /// <summary>A note in the trail without a status change (a GL wait, a refused check).</summary>
    public void Note(string action, string actor, DateTime at, string note) => Log(action, Status.ToString(), Status.ToString(), actor, at, note);

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

/// <summary>
/// One send of an instruction to core banking (CRMS-LR-013 §13): what was asked, what came back, and how long it
/// took. Written once, after the answer (or its absence), and never changed. The instruction itself was saved as
/// Sending before the call, so a crash between the two leaves a Sending instruction with no attempt row.
/// </summary>
public class FinancialPostingAttempt
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid InstructionId { get; private set; }
    public int AttemptNumber { get; private set; }
    public string RequestCorrelationId { get; private set; } = string.Empty;
    public string Operation { get; private set; } = string.Empty;
    /// <summary>The request as sent, with no credentials.</summary>
    public string? RequestBody { get; private set; }
    /// <summary>The Idempotency-Key header sent. Core banking ignores it; it is kept to prove what was sent.</summary>
    public string? IdempotencyKeySent { get; private set; }
    public int? ResponseStatus { get; private set; }
    public string? ResponseBody { get; private set; }
    public PostingAttemptOutcome Outcome { get; private set; }
    /// <summary>Core banking's resource id from the answer, when it gave one.</summary>
    public string? ExternalReference { get; private set; }
    public string? Error { get; private set; }
    public DateTime StartedAt { get; private set; }
    public DateTime CompletedAt { get; private set; }
    public long DurationMs { get; private set; }

    private FinancialPostingAttempt() { }

    public FinancialPostingAttempt(Guid instructionId, int attemptNumber, string requestCorrelationId, string operation, string? requestBody,
        string? idempotencyKeySent, int? responseStatus, string? responseBody, PostingAttemptOutcome outcome, string? externalReference,
        string? error, DateTime startedAt, DateTime completedAt)
    {
        InstructionId = instructionId;
        AttemptNumber = attemptNumber;
        RequestCorrelationId = requestCorrelationId;
        Operation = operation;
        RequestBody = Cut(requestBody, 4000);
        IdempotencyKeySent = idempotencyKeySent;
        ResponseStatus = responseStatus;
        ResponseBody = Cut(responseBody, 4000);
        Outcome = outcome;
        ExternalReference = externalReference;
        Error = Cut(error, 2000);
        StartedAt = startedAt;
        CompletedAt = completedAt;
        DurationMs = (long)Math.Max(0, (completedAt - startedAt).TotalMilliseconds);
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

/// <summary>
/// What the read-back showed core banking holds for an instruction (CRMS-LR-013 §13): the authoritative reference,
/// amount, currency and dates. Written once per reference and status, never changed.
/// </summary>
public class FinancialPostingConfirmation
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid InstructionId { get; private set; }
    public string CbsReference { get; private set; } = string.Empty;
    public long CbsLoanId { get; private set; }
    public decimal ConfirmedAmount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public DateOnly ValueDate { get; private set; }
    public DateOnly? PostingDate { get; private set; }
    /// <summary>Posted, Reversed (a reversal's confirmation: the original now marked reversed), ChargeApplied or LoanClosed.</summary>
    public string ConfirmationStatus { get; private set; } = string.Empty;
    /// <summary>Which read showed it: the loan's transactions, its charges, or the journal.</summary>
    public string Source { get; private set; } = string.Empty;
    public DateTime ConfirmedAt { get; private set; }

    private FinancialPostingConfirmation() { }

    public FinancialPostingConfirmation(Guid instructionId, string cbsReference, long cbsLoanId, decimal confirmedAmount, string currency,
        DateOnly valueDate, DateOnly? postingDate, string confirmationStatus, string source, DateTime confirmedAt)
    {
        InstructionId = instructionId;
        CbsReference = cbsReference;
        CbsLoanId = cbsLoanId;
        ConfirmedAmount = confirmedAmount;
        Currency = string.IsNullOrWhiteSpace(currency) ? "NGN" : currency.Trim().ToUpperInvariant();
        ValueDate = valueDate;
        PostingDate = postingDate;
        ConfirmationStatus = confirmationStatus;
        Source = source;
        ConfirmedAt = confirmedAt;
    }
}

/// <summary>One step in an instruction's life (CRMS-LR-013 §13 FinancialPostingAudit). Append-only.</summary>
public class FinancialPostingAudit
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid InstructionId { get; private set; }
    public int Sequence { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string? OldValue { get; private set; }
    public string? NewValue { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public DateTime At { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public string? Note { get; private set; }

    private FinancialPostingAudit() { }

    public FinancialPostingAudit(Guid instructionId, int sequence, string action, string? oldValue, string? newValue, string actor,
        DateTime at, string correlationId, string? note)
    {
        InstructionId = instructionId;
        Sequence = sequence;
        Action = action;
        OldValue = oldValue;
        NewValue = newValue;
        Actor = actor;
        At = at;
        CorrelationId = correlationId;
        Note = note;
    }
}
