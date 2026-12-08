using CRMS.Domain.Aggregates.Corrections;

namespace CRMS.Application.Corrections;

// The correction workflow's inputs and outputs (CRMS-LR-014 §15). Every mutation names the person, from the signed-in session,
// and an idempotency key: the same key again gives the first request back.

/// <summary>A file kept with a correction as its evidence: fingerprinted on upload, then attached to its approval.</summary>
public sealed record CorrectionEvidenceFile(string FileName, string ContentType, byte[] Content, string? EvidenceType = null);

/// <summary>A reversal (whole, or partial when <see cref="Amount"/> is less than what is left of the original).</summary>
public sealed record RequestReversalCommand(
    Guid FacilityId,
    Guid? OriginalInstructionId,
    long? CbsTransactionId,
    decimal Amount,
    CorrectionReasonCode ReasonCode,
    string Reason,
    IReadOnlyList<CorrectionEvidenceFile> Evidence,
    Guid UserId,
    string UserName,
    string? IdempotencyKey = null,
    string? BorrowerId = null,
    string? Programme = null,
    Guid? SubjectExceptionId = null,
    string SourceKind = "Posting",
    string? SourceReference = null,
    string? CorrelationId = null);

/// <summary>A cancellation of a posting or approval that has not reached core banking.</summary>
public sealed record RequestCancellationCommand(
    Guid? InstructionId,
    Guid? ApprovalRequestId,
    CorrectionReasonCode ReasonCode,
    string Reason,
    IReadOnlyList<CorrectionEvidenceFile> Evidence,
    Guid UserId,
    string UserName,
    string? IdempotencyKey = null,
    Guid? SubjectExceptionId = null);

/// <summary>An interest or charge correction (§11): an approved adjustment compensating it, the original left as it was.</summary>
public sealed record RequestAdjustmentCorrectionCommand(
    Guid FacilityId,
    CorrectionKind Kind,
    string OriginalReference,
    decimal Amount,
    CorrectionReasonCode ReasonCode,
    string Reason,
    IReadOnlyList<CorrectionEvidenceFile> Evidence,
    Guid UserId,
    string UserName,
    string? IdempotencyKey = null,
    Guid? SubjectExceptionId = null);

/// <summary>A metadata correction (RC-007): recorded with its reason, never posted.</summary>
public sealed record RecordAdministrativeCorrectionCommand(
    Guid FacilityId,
    string OriginalReference,
    string Field,
    string? PreviousValue,
    string NewValue,
    string Reason,
    Guid UserId,
    string UserName,
    string? IdempotencyKey = null);

public sealed record CorrectionDto(
    Guid Id,
    string Reference,
    string Kind,
    string Classification,
    string ReasonCode,
    string Reason,
    Guid FacilityId,
    string FacilityReference,
    string Programme,
    string Currency,
    string OriginalReference,
    string OriginalTransactionType,
    Guid? OriginalInstructionId,
    Guid? OriginalApprovalRequestId,
    long? RootCbsTransactionId,
    long? TargetCbsTransactionId,
    decimal OriginalAmount,
    decimal AlreadyReversedAmount,
    decimal PendingAmount,
    decimal RequestedAmount,
    decimal? ReplacementAmount,
    int Revision,
    string Status,
    string? StatusReason,
    string RequestedBy,
    DateTime RequestedAt,
    Guid? ApprovalRequestId,
    string? ApprovalReference,
    Guid? PostingInstructionId,
    string? PostingReference,
    string? ConfirmedCbsReference,
    long? ReplacementCbsTransactionId,
    DateTime? ConfirmedAt,
    DateTime? CompletedAt,
    Guid? SubjectExceptionId,
    string SourceKind,
    string? SourceReference,
    string? EvidenceFingerprint)
{
    public static CorrectionDto From(FinancialCorrectionRequest c) => new(c.Id, c.Reference, c.Kind.ToString(), c.Classification.ToString(),
        c.ReasonCode.ToString(), c.Reason, c.FacilityId, c.FacilityReference, c.Programme, c.Currency, c.OriginalReference, c.OriginalTransactionType,
        c.OriginalInstructionId, c.OriginalApprovalRequestId, c.RootCbsTransactionId, c.TargetCbsTransactionId, c.OriginalAmount,
        c.AlreadyReversedAmount, c.PendingAmount, c.RequestedAmount, c.ReplacementAmount, c.Revision, c.Status.ToString(), c.StatusReason,
        c.RequestedByName, c.RequestedAt, c.ApprovalRequestId, c.ApprovalReference, c.PostingInstructionId, c.PostingReference,
        c.ConfirmedCbsReference, c.ReplacementCbsTransactionId, c.ConfirmedAt, c.CompletedAt, c.SubjectExceptionId, c.SourceKind,
        c.SourceReference, c.EvidenceFingerprint);
}

public sealed record CorrectionAuditDto(int Sequence, string Action, string? PreviousValue, string? NewValue, string Actor, DateTime At,
    string CorrelationId, string? Note);

/// <summary>Where the correction's reversal stands with core banking, its GL and the CRMS's record (§6 Stage F to H).</summary>
public sealed record CorrectionPostingStatusDto(Guid InstructionId, string Reference, string Stage, string PostingStatus, string ApprovalStatus,
    string GlStatus, string ReconciliationStatus, string? CbsReference, string? GlJournalReference, string? StatusReason);

public sealed record CorrectionDetailDto(CorrectionDto Correction, IReadOnlyList<CorrectionAuditDto> Audit, string? ApprovalStatus,
    CorrectionPostingStatusDto? Posting, IReadOnlyList<CorrectionDto> SameOriginal);

/// <summary>
/// One repayment and its corrections as the repayment history shows them (PM-NET): the original as core banking first held it,
/// each confirmed reversal as its own line linked to it, and what is left. Never an edited original.
/// </summary>
public sealed record CorrectedRepaymentDto(long OriginalCbsTransactionId, string OriginalReference, decimal OriginalAmount,
    IReadOnlyList<CorrectionLineDto> Reversals, decimal ReversedTotal, decimal Net, string Currency, bool HasPending);

public sealed record CorrectionLineDto(Guid CorrectionId, string CorrectionReference, string Status, decimal Amount, string ReasonCode, DateTime RequestedAt,
    DateTime? ConfirmedAt, long? ReplacementCbsTransactionId);
