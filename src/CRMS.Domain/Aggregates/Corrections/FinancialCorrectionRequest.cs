using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Corrections;

/// <summary>What a correction request is raised with, already checked by the eligibility services.</summary>
public sealed record CorrectionDraft(
    CorrectionKind Kind,
    CorrectionClassification Classification,
    CorrectionReasonCode ReasonCode,
    string Reason,
    Guid FacilityId,
    string FacilityReference,
    string Programme,
    string? BorrowerId,
    string Currency,
    decimal RequestedAmount,
    Guid? OriginalInstructionId,
    Guid? OriginalApprovalRequestId,
    long? CbsLoanId,
    long? RootCbsTransactionId,
    long? TargetCbsTransactionId,
    string OriginalTransactionType,
    string OriginalReference,
    decimal OriginalAmount,
    decimal AlreadyReversedAmount,
    decimal PendingAmount,
    decimal? ReplacementAmount,
    int Revision,
    Guid? SubjectExceptionId,
    string SourceKind,
    string? SourceReference,
    string? EvidenceFingerprint,
    string IdempotencyKey,
    Guid RequestedByUserId,
    string RequestedByName,
    string? CorrelationId = null);

/// <summary>
/// One correction case (CRMS-LR-014 §14 FinancialCorrectionRequest): a cancellation of something not yet posted, or a
/// reversal (whole or partial) or adjustment of something core banking confirmed. It records why, who asked, the original
/// and its core banking reference (REV-004), the reversible amount when it was asked (A = O - R - P, §7), the LR-012
/// approval that authorises it and the LR-013 instruction that carries it out. It never posts anything itself, never
/// changes the original, and is never deleted (REV-001).
/// <para>
/// <see cref="ActiveSlotKey"/> is the database's duplicate guard core banking does not give: for a reversal it names the
/// loan, the original transaction and the revision (the number of reversals of that original already confirmed), so two
/// reversals of the same original at the same revision cannot both be live (REV-005, REV-007); for a cancellation it
/// names what is cancelled. It is set while the request is live and cleared when it is turned down, withdrawn or fails,
/// so a new request can be made; a completed reversal keeps it, and the next one is the next revision.
/// </para>
/// </summary>
public class FinancialCorrectionRequest : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    public CorrectionKind Kind { get; private set; }
    public CorrectionClassification Classification { get; private set; }
    public CorrectionReasonCode ReasonCode { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string? BorrowerId { get; private set; }
    public string Currency { get; private set; } = "NGN";

    /// <summary>The CRMS posting instruction being cancelled or reversed, when there is one.</summary>
    public Guid? OriginalInstructionId { get; private set; }
    /// <summary>The approval being cancelled (a cancellation before any instruction was raised).</summary>
    public Guid? OriginalApprovalRequestId { get; private set; }
    public long? CbsLoanId { get; private set; }
    /// <summary>The core banking transaction first posted: every partial reversal of it counts against it.</summary>
    public long? RootCbsTransactionId { get; private set; }
    /// <summary>The core banking transaction this request undoes or adjusts: the original, or what a previous partial
    /// reversal left in its place.</summary>
    public long? TargetCbsTransactionId { get; private set; }
    public string OriginalTransactionType { get; private set; } = string.Empty;
    public string OriginalReference { get; private set; } = string.Empty;
    /// <summary>O: the original confirmed amount.</summary>
    public decimal OriginalAmount { get; private set; }
    /// <summary>R when asked: reversals of the original already confirmed.</summary>
    public decimal AlreadyReversedAmount { get; private set; }
    /// <summary>P when asked: reversals of the original still pending.</summary>
    public decimal PendingAmount { get; private set; }
    /// <summary>The amount reversed, cancelled or adjusted by this request.</summary>
    public decimal RequestedAmount { get; private set; }
    /// <summary>A partial reversal only: what stays on the loan in place of the target (target - requested).</summary>
    public decimal? ReplacementAmount { get; private set; }
    /// <summary>How many reversals of the original were confirmed before this one.</summary>
    public int Revision { get; private set; }

    /// <summary>The exception in the register this request settles (its approval is then not held by it).</summary>
    public Guid? SubjectExceptionId { get; private set; }
    /// <summary>Where the request came from: Posting, CashReturn, GrainOffset, MixedComponent, MirroredTransaction, Exception.</summary>
    public string SourceKind { get; private set; } = string.Empty;
    public string? SourceReference { get; private set; }
    public string? EvidenceFingerprint { get; private set; }
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string CorrelationId { get; private set; } = string.Empty;

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }

    public Guid? ApprovalRequestId { get; private set; }
    public string? ApprovalReference { get; private set; }
    public int? ApprovalVersion { get; private set; }

    /// <summary>The LR-013 instruction carrying the reversal or adjustment (the durable reversal instruction, Stage D).</summary>
    public Guid? PostingInstructionId { get; private set; }
    public string? PostingReference { get; private set; }
    /// <summary>Core banking's reference for the confirmed reversal: the transaction it marked reversed.</summary>
    public string? ConfirmedCbsReference { get; private set; }
    /// <summary>A partial reversal: the core banking transaction that now carries what stays on the loan.</summary>
    public long? ReplacementCbsTransactionId { get; private set; }

    public CorrectionStatus Status { get; private set; }
    public string? StatusReason { get; private set; }
    public DateTime? ConfirmedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }

    /// <summary>The database's guard against a second live correction of the same thing (see the class remarks).</summary>
    public string? ActiveSlotKey { get; private set; }

    /// <summary>Concurrency token: of two workers acting on the same state, only one lands.</summary>
    public int Version { get; private set; }

    private readonly List<FinancialCorrectionAudit> _audit = [];
    public IReadOnlyList<FinancialCorrectionAudit> AuditTrail => _audit.AsReadOnly();

    private FinancialCorrectionRequest() { }

    public bool IsLive => Status is not (CorrectionStatus.Completed or CorrectionStatus.Rejected or CorrectionStatus.Withdrawn
        or CorrectionStatus.Failed);

    /// <summary>A reversal still counting against the original's reversible amount: raised and not settled either way (P).</summary>
    public bool IsPendingReversal => Kind == CorrectionKind.Reversal && Status is CorrectionStatus.Requested or CorrectionStatus.AwaitingApproval
        or CorrectionStatus.Approved or CorrectionStatus.OnHold or CorrectionStatus.Executing;

    /// <summary>A reversal core banking confirmed (R).</summary>
    public bool IsConfirmedReversal => Kind == CorrectionKind.Reversal && ConfirmedAt is not null
        && Status is CorrectionStatus.ReconciliationPending or CorrectionStatus.Completed;

    public static string SlotFor(long cbsLoanId, long rootTransactionId, int revision) => $"REV:{cbsLoanId}:{rootTransactionId}:{revision}";
    public static string CancellationSlotFor(Guid? instructionId, Guid? approvalId) =>
        instructionId is { } i ? $"CANC:PI:{i:N}" : $"CANC:AR:{approvalId:N}";

    /// <summary>A = O - R - P (§7). Never below zero: anything that would make it so is refused before this is reached.</summary>
    public static decimal Reversible(decimal original, decimal confirmedReversed, decimal pendingReversed) =>
        original - confirmedReversed - pendingReversed;

    public static Result<FinancialCorrectionRequest> Create(CorrectionDraft d, DateTime nowUtc)
    {
        if (d.RequestedByUserId == Guid.Empty)
            return Result.Failure<FinancialCorrectionRequest>("Sign in again to ask for a correction.");
        if (d.FacilityId == Guid.Empty)
            return Result.Failure<FinancialCorrectionRequest>("A correction names the facility it is on.");
        if (string.IsNullOrWhiteSpace(d.Reason))
            return Result.Failure<FinancialCorrectionRequest>("Say why the correction is needed; the reason is kept with it.");
        if (string.IsNullOrWhiteSpace(d.IdempotencyKey))
            return Result.Failure<FinancialCorrectionRequest>("A correction needs its request key.");
        if (d.RequestedAmount < 0 || decimal.Round(d.RequestedAmount, 2) != d.RequestedAmount)
            return Result.Failure<FinancialCorrectionRequest>("The amount is not negative and has at most two decimal places.");
        if (string.IsNullOrWhiteSpace(d.Currency) || d.Currency.Trim().Length != 3)
            return Result.Failure<FinancialCorrectionRequest>("A correction needs a three-letter currency.");

        string? slot = null;
        switch (d.Kind)
        {
            case CorrectionKind.Reversal:
                if (d.CbsLoanId is not { } loan || d.RootCbsTransactionId is not { } root || d.TargetCbsTransactionId is null)
                    return Result.Failure<FinancialCorrectionRequest>("A reversal names the core banking loan and the transaction it undoes (REV-004).");
                if (d.RequestedAmount <= 0)
                    return Result.Failure<FinancialCorrectionRequest>("A reversal's amount is more than zero.");
                // REV-006, REV-012, §7: never more than what is still reversible.
                var available = Reversible(d.OriginalAmount, d.AlreadyReversedAmount, d.PendingAmount);
                if (available < 0)
                    return Result.Failure<FinancialCorrectionRequest>("The original's reversals already add up to more than it; nothing more can be reversed.");
                if (d.RequestedAmount > available)
                    return Result.Failure<FinancialCorrectionRequest>(
                        $"Only {available:N2} of the original {d.OriginalAmount:N2} can still be reversed ({d.AlreadyReversedAmount:N2} reversed, " +
                        $"{d.PendingAmount:N2} pending); {d.RequestedAmount:N2} was asked.");
                if (d.ReplacementAmount is { } rest && (rest <= 0 || decimal.Round(rest, 2) != rest))
                    return Result.Failure<FinancialCorrectionRequest>("What stays on the loan after a partial reversal is more than zero.");
                if (d.Classification is not (CorrectionClassification.ConfirmedReversal or CorrectionClassification.PartialReversal))
                    return Result.Failure<FinancialCorrectionRequest>("A reversal is only ever of a posting core banking confirmed (RC-003, RC-004).");
                slot = SlotFor(loan, root, d.Revision);
                break;
            case CorrectionKind.Cancellation:
                if (d.OriginalInstructionId is null && d.OriginalApprovalRequestId is null)
                    return Result.Failure<FinancialCorrectionRequest>("A cancellation names the instruction or approval it stops.");
                if (d.Classification != CorrectionClassification.UnpostedCancellation)
                    return Result.Failure<FinancialCorrectionRequest>("Only something that never reached core banking can be cancelled (RC-001, RC-002).");
                slot = CancellationSlotFor(d.OriginalInstructionId, d.OriginalApprovalRequestId);
                break;
            case CorrectionKind.InterestCorrection or CorrectionKind.ChargeCorrection:
                if (d.RequestedAmount <= 0)
                    return Result.Failure<FinancialCorrectionRequest>("An interest or charge correction's amount is more than zero.");
                if (d.ReplacementAmount is not null)
                    return Result.Failure<FinancialCorrectionRequest>("Only a partial reversal leaves an amount in place.");
                if (d.RequestedAmount > d.OriginalAmount)
                    return Result.Failure<FinancialCorrectionRequest>($"A correction of {d.RequestedAmount:N2} is more than the {d.OriginalAmount:N2} it corrects.");
                // One correction per interest posting or charge: its compensation is never applied twice.
                slot = $"ADJ:{d.Kind}:{d.FacilityId:N}:{d.OriginalReference.Trim()}";
                if (slot.Length > 80) slot = slot[..80];
                break;
            case CorrectionKind.AdministrativeCorrection:
                if (d.RequestedAmount != 0)
                    return Result.Failure<FinancialCorrectionRequest>("A metadata correction moves no money (RC-007); its amount is zero.");
                if (d.Classification != CorrectionClassification.AdministrativeCorrection)
                    return Result.Failure<FinancialCorrectionRequest>("A metadata correction is classified RC-007.");
                break;
        }

        var c = new FinancialCorrectionRequest
        {
            Kind = d.Kind,
            Classification = d.Classification,
            ReasonCode = d.ReasonCode,
            Reason = Cut(d.Reason.Trim(), 2000)!,
            FacilityId = d.FacilityId,
            FacilityReference = d.FacilityReference,
            Programme = d.Programme,
            BorrowerId = string.IsNullOrWhiteSpace(d.BorrowerId) ? null : d.BorrowerId.Trim(),
            Currency = d.Currency.Trim().ToUpperInvariant(),
            RequestedAmount = d.RequestedAmount,
            OriginalInstructionId = d.OriginalInstructionId,
            OriginalApprovalRequestId = d.OriginalApprovalRequestId,
            CbsLoanId = d.CbsLoanId,
            RootCbsTransactionId = d.RootCbsTransactionId,
            TargetCbsTransactionId = d.TargetCbsTransactionId,
            OriginalTransactionType = d.OriginalTransactionType,
            OriginalReference = d.OriginalReference,
            OriginalAmount = d.OriginalAmount,
            AlreadyReversedAmount = d.AlreadyReversedAmount,
            PendingAmount = d.PendingAmount,
            ReplacementAmount = d.ReplacementAmount,
            Revision = d.Revision,
            SubjectExceptionId = d.SubjectExceptionId,
            SourceKind = d.SourceKind,
            SourceReference = d.SourceReference,
            EvidenceFingerprint = d.EvidenceFingerprint,
            IdempotencyKey = d.IdempotencyKey.Trim(),
            CorrelationId = string.IsNullOrWhiteSpace(d.CorrelationId) ? Guid.NewGuid().ToString("N") : d.CorrelationId.Trim(),
            RequestedByUserId = d.RequestedByUserId,
            RequestedByName = d.RequestedByName,
            RequestedAt = nowUtc,
            Status = d.Kind == CorrectionKind.AdministrativeCorrection ? CorrectionStatus.Completed : CorrectionStatus.Requested,
            CompletedAt = d.Kind == CorrectionKind.AdministrativeCorrection ? nowUtc : null,
            ActiveSlotKey = slot,
            Version = 1,
            CreatedAt = nowUtc,
            CreatedBy = d.RequestedByName,
        };
        c.Reference = $"COR-{nowUtc:yyyyMMdd}-{c.Id.ToString("N")[..8].ToUpperInvariant()}";
        c.Log("Requested", null, c.Status.ToString(), d.RequestedByUserId, d.RequestedByName, nowUtc,
            $"{d.Kind} ({d.Classification}, {d.ReasonCode}) of {d.RequestedAmount:N2} {c.Currency} on {d.FacilityReference}, original {d.OriginalReference} " +
            $"({d.OriginalTransactionType}, {d.OriginalAmount:N2}; reversed {d.AlreadyReversedAmount:N2}, pending {d.PendingAmount:N2}): {c.Reason}");
        return Result.Success(c);
    }

    // ── Approval (Stage C) ──────────────────────────────────────────────────────────────────────

    public Result AttachApproval(Guid approvalId, string approvalReference, int version, string actor, DateTime at)
    {
        if (ApprovalRequestId == approvalId) return Result.Success();
        if (Status != CorrectionStatus.Requested)
            return Result.Failure($"Correction {Reference} is {Status}; its approval is raised only once.");
        ApprovalRequestId = approvalId;
        ApprovalReference = approvalReference;
        ApprovalVersion = version;
        return Move(CorrectionStatus.AwaitingApproval, null, actor, at, $"Approval {approvalReference} v{version} raised and submitted.");
    }

    public Result ApprovalGranted(int version, string actor, DateTime at)
    {
        if (Status == CorrectionStatus.Approved && ApprovalVersion == version) return Result.Success();
        if (Status != CorrectionStatus.AwaitingApproval)
            return Result.Failure($"Correction {Reference} is {Status}, not waiting for its approval.");
        ApprovalVersion = version;
        return Move(CorrectionStatus.Approved, null, actor, at, $"Approval {ApprovalReference} v{version} complete.");
    }

    /// <summary>The approval was turned down or cancelled: nothing was changed, and the slot is let go (§7 release).</summary>
    public Result ApprovalRefused(string why, string actor, DateTime at)
    {
        if (Status is not (CorrectionStatus.AwaitingApproval or CorrectionStatus.Requested or CorrectionStatus.Approved or CorrectionStatus.OnHold))
            return Result.Failure($"Correction {Reference} is {Status}.");
        if (PostingInstructionId is not null)
            return Result.Failure($"Correction {Reference} is already with posting {PostingReference}; it is settled by core banking's answer.");
        ActiveSlotKey = null;
        return Move(CorrectionStatus.Rejected, why, actor, at, why);
    }

    /// <summary>The requester withdraws it before it is carried out.</summary>
    public Result Withdraw(Guid userId, string userName, string reason, DateTime at)
    {
        if (userId != RequestedByUserId)
            return Result.Failure("Only the person who asked for the correction can withdraw it.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say why it is withdrawn.");
        if (Status is not (CorrectionStatus.Requested or CorrectionStatus.AwaitingApproval or CorrectionStatus.OnHold))
            return Result.Failure($"Correction {Reference} is {Status}; it can be withdrawn only before it is approved and carried out.");
        ActiveSlotKey = null;
        return Move(CorrectionStatus.Withdrawn, reason.Trim(), userName, at, reason.Trim(), userId);
    }

    // ── Execution (Stages D to H) ───────────────────────────────────────────────────────────────

    /// <summary>Waiting, with nothing sent: the original's outcome is unknown (RC-002), or a switch is off.</summary>
    public Result Hold(string reason, string actor, DateTime at)
    {
        if (Status is not (CorrectionStatus.Approved or CorrectionStatus.OnHold or CorrectionStatus.AwaitingApproval or CorrectionStatus.Requested))
            return Result.Failure($"Correction {Reference} is {Status}.");
        if (Status == CorrectionStatus.OnHold && StatusReason == Cut(reason, 2000)) return Result.Success();
        // A hold before approval is only noted: the approval goes on, and the request comes back to wait once approved.
        if (Status is CorrectionStatus.AwaitingApproval or CorrectionStatus.Requested)
        {
            StatusReason = Cut(reason, 2000);
            Version++;
            Log("Held", Status.ToString(), Status.ToString(), null, actor, at, reason);
            return Result.Success();
        }
        return Move(CorrectionStatus.OnHold, reason, actor, at, reason);
    }

    public Result Resume(string actor, DateTime at)
    {
        if (Status != CorrectionStatus.OnHold) return Result.Success();
        return Move(ApprovalVersion is not null && ApprovalRequestId is not null ? CorrectionStatus.Approved : CorrectionStatus.AwaitingApproval,
            null, actor, at, "The hold no longer applies.");
    }

    /// <summary>Stage D: the durable reversal (or adjustment) instruction is raised with the posting orchestrator.</summary>
    public Result StartExecution(Guid instructionId, string instructionReference, string actor, DateTime at)
    {
        if (PostingInstructionId == instructionId) return Result.Success();
        if (Status is not (CorrectionStatus.Approved or CorrectionStatus.OnHold))
            return Result.Failure($"Correction {Reference} is {Status}; only an approved correction is carried out.");
        PostingInstructionId = instructionId;
        PostingReference = instructionReference;
        return Move(CorrectionStatus.Executing, null, actor, at, $"Posting {instructionReference} raised.");
    }

    /// <summary>Stage F: core banking holds the reversal (the read-back found the original marked reversed).</summary>
    public Result Confirmed(string cbsReference, long? replacementTransactionId, string actor, DateTime at)
    {
        if (ConfirmedAt is not null) return Result.Success();
        if (Status != CorrectionStatus.Executing)
            return Result.Failure($"Correction {Reference} is {Status}; it is confirmed only while with core banking.");
        ConfirmedCbsReference = cbsReference;
        ReplacementCbsTransactionId = replacementTransactionId;
        ConfirmedAt = at;
        return Move(CorrectionStatus.ReconciliationPending, null, actor, at,
            $"Core banking confirmed it as {cbsReference}" + (replacementTransactionId is { } r ? $"; {ReplacementAmount:N2} stays on the loan as transaction {r}." : "."));
    }

    /// <summary>Stage H: core banking, its GL and the CRMS's record agree.</summary>
    public Result Reconciled(string actor, DateTime at, string note)
    {
        if (Status == CorrectionStatus.Completed) return Result.Success();
        if (Status != CorrectionStatus.ReconciliationPending)
            return Result.Failure($"Correction {Reference} is {Status}; only a confirmed one is reconciled.");
        CompletedAt = at;
        return Move(CorrectionStatus.Completed, null, actor, at, note);
    }

    /// <summary>A cancellation carried out (Stage D/E of §5): what was cancelled and what was released.</summary>
    public Result Cancelled(string note, string actor, DateTime at)
    {
        if (Kind != CorrectionKind.Cancellation) return Result.Failure("Only a cancellation is carried out this way.");
        if (Status == CorrectionStatus.Completed) return Result.Success();
        if (Status is not (CorrectionStatus.Approved or CorrectionStatus.OnHold))
            return Result.Failure($"Correction {Reference} is {Status}; only an approved cancellation is carried out.");
        CompletedAt = at;
        return Move(CorrectionStatus.Completed, null, actor, at, note);
    }

    /// <summary>Core banking refused it, or the original moved on: the original stands untouched (REV-009).</summary>
    public Result Fail(string reason, string actor, DateTime at)
    {
        if (Status is CorrectionStatus.Failed) return Result.Success();
        if (!IsLive && Status != CorrectionStatus.Requested)
            return Result.Failure($"Correction {Reference} is {Status}.");
        if (ConfirmedAt is not null)
            return Result.Failure($"Correction {Reference} was confirmed by core banking; it cannot fail now.");
        ActiveSlotKey = null;
        return Move(CorrectionStatus.Failed, reason, actor, at, reason);
    }

    /// <summary>A note in the trail with no change of status (a recheck, a downstream effect).</summary>
    public void Note(string action, string actor, DateTime at, string note) =>
        Log(action, Status.ToString(), Status.ToString(), null, actor, at, note);

    private Result Move(CorrectionStatus to, string? reason, string actor, DateTime at, string? note, Guid? userId = null)
    {
        var from = Status;
        Status = to;
        StatusReason = Cut(reason, 2000);
        Version++;
        ModifiedAt = at;
        ModifiedBy = actor;
        Log("Status", from.ToString(), to.ToString(), userId, actor, at, note);
        return Result.Success();
    }

    private void Log(string action, string? from, string? to, Guid? userId, string actor, DateTime at, string? note) =>
        _audit.Add(new FinancialCorrectionAudit(Id, _audit.Count + 1, action, from, to, userId, actor, at, CorrelationId, Cut(note, 2000)));

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

/// <summary>One step in a correction's life (§14 FinancialCorrectionAudit). Written once, never changed.</summary>
public class FinancialCorrectionAudit
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid CorrectionId { get; private set; }
    public int Sequence { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string? PreviousValue { get; private set; }
    public string? NewValue { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public DateTime At { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public string? Note { get; private set; }

    private FinancialCorrectionAudit() { }

    public FinancialCorrectionAudit(Guid correctionId, int sequence, string action, string? previousValue, string? newValue, Guid? actorUserId,
        string actor, DateTime at, string correlationId, string? note)
    {
        CorrectionId = correctionId;
        Sequence = sequence;
        Action = action;
        PreviousValue = previousValue;
        NewValue = newValue;
        ActorUserId = actorUserId;
        Actor = actor.Length > 200 ? actor[..200] : actor;
        At = at;
        CorrelationId = correlationId;
        Note = note;
    }
}
