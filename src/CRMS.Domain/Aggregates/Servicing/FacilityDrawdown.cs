using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// One drawdown on a booked facility's limit (CRMS-LR-003 FR-004, FR-008, BD-04): one core banking
/// disbursement under its own reference, approved by a second person before it is sent and read back
/// after. Child of <see cref="CreditFacility"/>. Never deleted; its amount, reference and requester never
/// change, only where it stands. Changed only through the facility, so the facility's version moves with it.
/// </summary>
public class FacilityDrawdown : Entity
{
    public Guid CreditFacilityId { get; private set; }
    public int Sequence { get; private set; }
    /// <summary>The disbursement's externalId in core banking: unique there and here.</summary>
    public string ExternalId { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    /// <summary>The bank day the disbursement is to carry.</summary>
    public DateOnly ValueDate { get; private set; }
    /// <summary>The portal's utilisation reference (#75 supplier authorisation or #78 financing line) this
    /// drawdown finances, when there is one. Evidence only: it never moves principal by itself.</summary>
    public string? UtilisationReference { get; private set; }

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }

    public Guid? ApprovalRequestId { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public string? DecidedByName { get; private set; }
    public DateTime? DecidedAt { get; private set; }

    public FacilityDrawdownStatus Status { get; private set; }
    public DateTime? SubmittedAt { get; private set; }
    public Guid? SubmittedByUserId { get; private set; }
    public long? CbsTransactionId { get; private set; }
    public DateOnly? DisbursedOn { get; private set; }
    public decimal? DisbursedAmount { get; private set; }
    public DateTime? ConfirmedAt { get; private set; }
    public string? Note { get; private set; }

    public bool IsOpen => Status is FacilityDrawdownStatus.AwaitingApproval or FacilityDrawdownStatus.Approved
        or FacilityDrawdownStatus.Submitted or FacilityDrawdownStatus.PendingReconciliation or FacilityDrawdownStatus.AwaitingCoreBankingApproval;

    /// <summary>Sent, and core banking's answer not settled: read it back; it is never sent again.</summary>
    public bool AwaitsCoreBanking => Status is FacilityDrawdownStatus.Submitted or FacilityDrawdownStatus.PendingReconciliation
        or FacilityDrawdownStatus.AwaitingCoreBankingApproval;

    private FacilityDrawdown() { }

    internal FacilityDrawdown(Guid facilityId, int sequence, string externalId, decimal amount, DateOnly valueDate,
        string? utilisationReference, Guid requestedByUserId, string requestedByName, DateTime nowUtc)
    {
        CreditFacilityId = facilityId;
        Sequence = sequence;
        ExternalId = externalId;
        Amount = amount;
        ValueDate = valueDate;
        UtilisationReference = utilisationReference;
        RequestedByUserId = requestedByUserId;
        RequestedByName = requestedByName;
        RequestedAt = nowUtc;
        Status = FacilityDrawdownStatus.AwaitingApproval;
    }

    public Result AttachApproval(Guid approvalRequestId)
    {
        if (ApprovalRequestId is { } held && held != approvalRequestId)
            return Result.Failure("This drawdown already has its approval request.");
        ApprovalRequestId = approvalRequestId;
        return Result.Success();
    }

    public Result Approve(Guid checkerUserId, string checkerName, DateTime nowUtc)
    {
        if (Status != FacilityDrawdownStatus.AwaitingApproval)
            return Result.Failure($"A drawdown that is {Status} cannot be approved.");
        if (checkerUserId == RequestedByUserId)
            return Result.Failure("The person who asked for a drawdown cannot approve it.");
        Status = FacilityDrawdownStatus.Approved;
        DecidedByUserId = checkerUserId;
        DecidedByName = checkerName;
        DecidedAt = nowUtc;
        return Result.Success();
    }

    public Result Reject(Guid checkerUserId, string checkerName, string reason, DateTime nowUtc)
    {
        if (Status != FacilityDrawdownStatus.AwaitingApproval)
            return Result.Failure($"A drawdown that is {Status} cannot be rejected.");
        Status = FacilityDrawdownStatus.Rejected;
        DecidedByUserId = checkerUserId;
        DecidedByName = checkerName;
        DecidedAt = nowUtc;
        Note = reason;
        return Result.Success();
    }

    public Result Cancel(Guid userId, string reason)
    {
        if (Status is not (FacilityDrawdownStatus.AwaitingApproval or FacilityDrawdownStatus.Approved))
            return Result.Failure("Only a drawdown not yet sent to core banking can be cancelled.");
        if (userId != RequestedByUserId)
            return Result.Failure("Only the person who asked for the drawdown can cancel it.");
        Status = FacilityDrawdownStatus.Cancelled;
        Note = reason;
        return Result.Success();
    }

    /// <summary>Sent to core banking, or sent again after an unclear answer (the same reference each time).</summary>
    public Result MarkSubmitted(Guid userId, DateTime nowUtc)
    {
        if (Status is not (FacilityDrawdownStatus.Approved or FacilityDrawdownStatus.Failed))
            return Result.Failure($"A drawdown that is {Status} cannot be sent to core banking.");
        Status = FacilityDrawdownStatus.Submitted;
        SubmittedAt = nowUtc;
        SubmittedByUserId = userId;
        return Result.Success();
    }

    public Result MarkUnconfirmed(string note)
    {
        if (Status != FacilityDrawdownStatus.Submitted)
            return Result.Failure($"A drawdown that is {Status} was not waiting on core banking.");
        Status = FacilityDrawdownStatus.PendingReconciliation;
        Note = note;
        return Result.Success();
    }

    /// <summary>Core banking parked the disbursement for a second user there (its own maker-checker): it may still
    /// be disbursed, so it is never concluded as not disbursed while it waits.</summary>
    public Result MarkAwaitingCoreBankingApproval(string note)
    {
        if (Status != FacilityDrawdownStatus.Submitted)
            return Result.Failure($"A drawdown that is {Status} was not waiting on core banking.");
        Status = FacilityDrawdownStatus.AwaitingCoreBankingApproval;
        Note = note;
        return Result.Success();
    }

    /// <summary>
    /// Core banking's command log shows the disbursement held for its own checker: a drawdown whose answer was unclear
    /// turns out to be parked there, so it waits for that checker rather than for a two-person conclusion. A drawdown
    /// already waiting only has its note brought up to date.
    /// </summary>
    public Result NoteHeldInCoreBanking(string note)
    {
        if (Status is not (FacilityDrawdownStatus.PendingReconciliation or FacilityDrawdownStatus.AwaitingCoreBankingApproval))
            return Result.Failure($"A drawdown that is {Status} is not waiting on core banking.");
        Status = FacilityDrawdownStatus.AwaitingCoreBankingApproval;
        Note = note;
        return Result.Success();
    }

    /// <summary>
    /// Core banking's own checker rejected the held disbursement, or deleted it (its command log no longer holds it),
    /// and the loan read back does not show it: it never ran, so the drawdown has failed and its share of the limit is
    /// free again. It may be sent again under the same reference, after a fresh read-back. A drawdown whose answer was
    /// unclear (pending reconciliation) comes here only when the log shows its command rejected, never because the log
    /// holds nothing: an unclear answer with no logged command still needs two people to conclude it was not disbursed.
    /// </summary>
    public Result MarkRefusedInCoreBanking(string note)
    {
        if (Status is not (FacilityDrawdownStatus.AwaitingCoreBankingApproval or FacilityDrawdownStatus.PendingReconciliation))
            return Result.Failure($"A drawdown that is {Status} was not held for core banking's own approval.");
        Status = FacilityDrawdownStatus.Failed;
        Note = note;
        return Result.Success();
    }

    /// <summary>Core banking refused the send outright (a clear validation or business-rule refusal): nothing moved.</summary>
    public Result MarkFailed(string note)
    {
        if (Status != FacilityDrawdownStatus.Submitted)
            return Result.Failure($"A drawdown that is {Status} was not just sent to core banking.");
        Status = FacilityDrawdownStatus.Failed;
        Note = note;
        return Result.Success();
    }

    /// <summary>
    /// Two people concluded, under the named approval and after a read-back that still did not show it, that a
    /// drawdown whose answer was unclear never reached the loan. Only a drawdown pending reconciliation; never one
    /// core banking holds for its own approval.
    /// </summary>
    public Result ConcludeNotDisbursed(Guid resolutionApprovalId, string note)
    {
        if (Status != FacilityDrawdownStatus.PendingReconciliation)
            return Result.Failure(Status == FacilityDrawdownStatus.AwaitingCoreBankingApproval
                ? "Core banking holds this drawdown for approval by a second user there, so it may still be disbursed. Approve or reject it in core banking, then read it back."
                : $"A drawdown that is {Status} is not pending reconciliation.");
        Status = FacilityDrawdownStatus.Failed;
        Note = $"{note} (resolution approval {resolutionApprovalId})";
        return Result.Success();
    }

    internal void Confirm(long cbsTransactionId, DateOnly disbursedOn, decimal disbursedAmount, DateTime nowUtc)
    {
        Status = FacilityDrawdownStatus.Confirmed;
        CbsTransactionId = cbsTransactionId;
        DisbursedOn = disbursedOn;
        DisbursedAmount = disbursedAmount;
        ConfirmedAt = nowUtc;
    }
}
