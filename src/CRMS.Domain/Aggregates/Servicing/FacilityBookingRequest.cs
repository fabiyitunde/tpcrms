using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>Everything a booking request is raised with (CRMS-LR-003 FR-005).</summary>
/// <param name="ConditionsEvidenceJson">The readiness check as it stood when the request was raised: every
/// condition and its detail. Sealed with the request and fingerprinted, so the checker and the audit see
/// exactly what the maker saw.</param>
public sealed record FacilityBookingRequestDraft(
    CreditFacility Facility,
    decimal Amount,
    DateOnly RequiredBookingDate,
    FacilityDrawdownBasis DrawdownBasis,
    decimal? InitialDrawdownAmount,
    string ConditionsEvidenceJson,
    string CorrelationId,
    string IdempotencyKey,
    Guid RequestedByUserId,
    string RequestedByName,
    string? Note);

/// <summary>
/// One request to book a facility's loan in core banking (CRMS-LR-003 FR-005, FR-006, FR-007, FR-018): raised
/// by the booking maker, approved by an independent checker through the approval engine, then carried out by
/// the track's own booking, which sends the one booking instruction. Its content (who, what, how much, on
/// which offer, with what evidence) never changes once raised; only where it stands moves, and every move is
/// appended to <see cref="Events"/>.
/// <para>
/// One open request per facility: <see cref="OpenSlot"/> holds the facility id while the request is open and
/// is cleared when it closes, and the database holds it unique (FR-011, BI-04). Two makers raising at once
/// both pass the code's check; the second insert is then refused there.
/// </para>
/// </summary>
public class FacilityBookingRequest : AggregateRoot
{
    public string Reference { get; private set; } = string.Empty;
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public FacilityTrack Track { get; private set; }
    public Guid SourceId { get; private set; }
    public int Cycle { get; private set; }
    public string SourceReference { get; private set; } = string.Empty;

    public string BorrowerPartyName { get; private set; } = string.Empty;
    public string? BorrowerPartyId { get; private set; }
    public string? Programme { get; private set; }
    public Guid? ProductId { get; private set; }
    public string? ProductCode { get; private set; }
    public Guid? ProductVersionId { get; private set; }
    public Guid? OfferId { get; private set; }
    public int? OfferVersion { get; private set; }

    public string Currency { get; private set; } = "NGN";
    /// <summary>The credit authority when the request was raised.</summary>
    public decimal ApprovedAmount { get; private set; }
    /// <summary>The amount (or limit) to book. Never above <see cref="ApprovedAmount"/> (BK-29).</summary>
    public decimal Amount { get; private set; }
    public DateOnly RequiredBookingDate { get; private set; }
    public FacilityDrawdownBasis DrawdownBasis { get; private set; }
    public decimal? InitialDrawdownAmount { get; private set; }

    public string ConditionsEvidenceJson { get; private set; } = "[]";
    public string EvidenceSha256 { get; private set; } = string.Empty;
    public string? Note { get; private set; }

    public string CorrelationId { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    /// <summary>The booking instruction's own reference: the key the approval is used under, once.</summary>
    public string InstructionReference { get; private set; } = string.Empty;

    public Guid? ApprovalRequestId { get; private set; }
    public string? ApprovalReference { get; private set; }

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }

    public Guid? CheckerUserId { get; private set; }
    public string? CheckerName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? DecisionReason { get; private set; }

    public Guid? SubmittedByUserId { get; private set; }
    public DateTime? SubmittedAt { get; private set; }
    public long? CbsLoanId { get; private set; }
    public string? CbsLoanAccountNumber { get; private set; }
    public DateTime? ConfirmedAt { get; private set; }
    public string? LastOutcomeText { get; private set; }

    public Guid? InvestigationOwnerUserId { get; private set; }
    public string? InvestigationOwnerName { get; private set; }
    public string? InvestigationReason { get; private set; }

    public FacilityBookingRequestStatus Status { get; private set; }
    /// <summary>The facility id while the request is open, null once it is closed: unique in the database.</summary>
    public Guid? OpenSlot { get; private set; }
    public int Version { get; private set; }

    private readonly List<FacilityBookingRequestEvent> _events = [];
    public IReadOnlyList<FacilityBookingRequestEvent> Events => _events.AsReadOnly();

    public bool IsOpen => Status is not (FacilityBookingRequestStatus.Rejected or FacilityBookingRequestStatus.Cancelled
        or FacilityBookingRequestStatus.Booked);

    /// <summary>The checker approved it and core banking has not confirmed it yet: the booking may run (or run again).</summary>
    public bool MayBook => Status is FacilityBookingRequestStatus.Approved or FacilityBookingRequestStatus.Submitted
        or FacilityBookingRequestStatus.Failed or FacilityBookingRequestStatus.PendingReconciliation
        or FacilityBookingRequestStatus.UnderInvestigation;

    private FacilityBookingRequest() { }

    public static Result<FacilityBookingRequest> Raise(FacilityBookingRequestDraft d, DateTime nowUtc)
    {
        var f = d.Facility;
        if (d.RequestedByUserId == Guid.Empty)
            return Result.Failure<FacilityBookingRequest>("Sign in again to raise a booking request.");
        if (string.IsNullOrWhiteSpace(f.BorrowerPartyName))
            return Result.Failure<FacilityBookingRequest>("The facility names no legal borrower.");
        if (d.Amount <= 0 || decimal.Round(d.Amount, 2) != d.Amount)
            return Result.Failure<FacilityBookingRequest>("The amount to book must be positive, with at most two decimal places.");
        // BK-29, BI-01, BI-02: never above the credit authority.
        if (d.Amount > f.ApprovedAmount)
            return Result.Failure<FacilityBookingRequest>(
                $"{f.Currency} {d.Amount:N2} is above the approved amount of {f.Currency} {f.ApprovedAmount:N2}. Book within the authority, or amend the offer first.");
        if (d.DrawdownBasis == FacilityDrawdownBasis.FullAtBooking && d.Amount != f.ApprovedAmount)
            return Result.Failure<FacilityBookingRequest>(
                "A facility drawn in full at booking is booked for the approved amount. Book less only as a progressive facility.");
        if (d.DrawdownBasis == FacilityDrawdownBasis.Progressive && d.InitialDrawdownAmount is { } first && (first < 0 || first > d.Amount))
            return Result.Failure<FacilityBookingRequest>("The first drawdown must be between nothing and the amount booked.");
        if (string.IsNullOrWhiteSpace(d.IdempotencyKey))
            return Result.Failure<FacilityBookingRequest>("The request needs its idempotency key.");
        if (f.IsLive)
            return Result.Failure<FacilityBookingRequest>("This facility is already booked.");

        var r = new FacilityBookingRequest
        {
            FacilityId = f.Id,
            FacilityReference = f.FacilityReference,
            Track = f.Track,
            SourceId = f.SourceId,
            Cycle = f.Cycle,
            SourceReference = f.SourceReference,
            BorrowerPartyName = f.BorrowerPartyName,
            BorrowerPartyId = f.BorrowerPartyId,
            Programme = f.Programme,
            ProductId = f.ProductId,
            ProductCode = f.ProductCode,
            ProductVersionId = f.ProductVersionId,
            OfferId = f.OfferId,
            OfferVersion = f.OfferVersion,
            Currency = f.Currency,
            ApprovedAmount = f.ApprovedAmount,
            Amount = d.Amount,
            RequiredBookingDate = d.RequiredBookingDate,
            DrawdownBasis = d.DrawdownBasis,
            InitialDrawdownAmount = d.DrawdownBasis == FacilityDrawdownBasis.Progressive ? d.InitialDrawdownAmount : null,
            ConditionsEvidenceJson = string.IsNullOrWhiteSpace(d.ConditionsEvidenceJson) ? "[]" : d.ConditionsEvidenceJson,
            Note = string.IsNullOrWhiteSpace(d.Note) ? null : d.Note.Trim(),
            CorrelationId = string.IsNullOrWhiteSpace(d.CorrelationId) ? Guid.NewGuid().ToString("N") : d.CorrelationId.Trim(),
            IdempotencyKey = d.IdempotencyKey.Trim(),
            RequestedByUserId = d.RequestedByUserId,
            RequestedByName = d.RequestedByName,
            RequestedAt = nowUtc,
            Status = FacilityBookingRequestStatus.AwaitingApproval,
            OpenSlot = f.Id,
            Version = 1,
        };
        r.EvidenceSha256 = Sha256(r.ConditionsEvidenceJson);
        r.Reference = $"BKR-{nowUtc:yyyyMMdd}-{r.Id.ToString("N")[..8].ToUpperInvariant()}";
        r.InstructionReference = $"{f.FacilityReference}-BOOK";
        r.SetAuditInfo(d.RequestedByName, isNew: true);
        r.Record(null, d.RequestedByUserId, d.RequestedByName, nowUtc,
            $"Raised: {r.Currency} {r.Amount:N2} on {r.FacilityReference}, {r.DrawdownBasis}, booking date {r.RequiredBookingDate:dd MMM yyyy}.");
        return Result.Success(r);
    }

    /// <summary>True when an earlier raise with the same key asked for the same booking.</summary>
    public bool IsSameAs(FacilityBookingRequestDraft d) =>
        FacilityId == d.Facility.Id && Amount == d.Amount && DrawdownBasis == d.DrawdownBasis;

    public static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public Result AttachApproval(Guid approvalRequestId, string approvalReference)
    {
        if (ApprovalRequestId is { } held && held != approvalRequestId)
            return Result.Failure("This booking request already has its approval request.");
        ApprovalRequestId = approvalRequestId;
        ApprovalReference = approvalReference;
        Version++;
        return Result.Success();
    }

    /// <summary>The checker approved it in the approval engine. The engine has checked who they are.</summary>
    public Result MarkApproved(Guid checkerUserId, string checkerName, string? reason, DateTime nowUtc)
    {
        if (Status != FacilityBookingRequestStatus.AwaitingApproval)
            return Result.Failure($"A booking request that is {Describe(Status)} cannot be approved.");
        if (checkerUserId == RequestedByUserId)
            return Result.Failure("The person who raised a booking request cannot approve it. A second person must.");
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = nowUtc;
        DecisionReason = Blank(reason);
        return Move(FacilityBookingRequestStatus.Approved, checkerUserId, checkerName, nowUtc,
            $"Approved by {checkerName}{(DecisionReason is null ? "" : $": {DecisionReason}")}.");
    }

    public Result MarkRejected(Guid checkerUserId, string checkerName, string reason, DateTime nowUtc)
    {
        if (Status != FacilityBookingRequestStatus.AwaitingApproval)
            return Result.Failure($"A booking request that is {Describe(Status)} cannot be rejected.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the booking.");
        CheckerUserId = checkerUserId;
        CheckerName = checkerName;
        DecidedAt = nowUtc;
        DecisionReason = reason.Trim();
        return Move(FacilityBookingRequestStatus.Rejected, checkerUserId, checkerName, nowUtc, $"Rejected by {checkerName}: {DecisionReason}");
    }

    /// <summary>
    /// The maker withdraws it. Only before anything has gone to core banking (BK-21): once the instruction is
    /// sent, the loan may exist, and only reading it back can say.
    /// </summary>
    public Result Cancel(Guid userId, string userName, string reason, DateTime nowUtc)
    {
        if (Status is not (FacilityBookingRequestStatus.AwaitingApproval or FacilityBookingRequestStatus.Approved))
            return Result.Failure(Status is FacilityBookingRequestStatus.Submitted or FacilityBookingRequestStatus.PendingReconciliation
                or FacilityBookingRequestStatus.UnderInvestigation
                ? "The booking has already gone to core banking, so it cannot be cancelled here. Read the loan back first."
                : $"A booking request that is {Describe(Status)} cannot be cancelled.");
        if (userId != RequestedByUserId)
            return Result.Failure("Only the officer who raised the booking request can cancel it.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say why the booking request is cancelled.");
        return Move(FacilityBookingRequestStatus.Cancelled, userId, userName, nowUtc, $"Cancelled: {reason.Trim()}");
    }

    /// <summary>The booking instruction is going to core banking: first time, or a retry of the same instruction.</summary>
    public Result MarkSubmitted(Guid userId, string userName, DateTime nowUtc)
    {
        if (!MayBook)
            return Result.Failure($"A booking request that is {Describe(Status)} cannot be sent to core banking.");
        SubmittedByUserId = userId;
        SubmittedAt ??= nowUtc;
        var retry = Status != FacilityBookingRequestStatus.Approved;
        return Move(FacilityBookingRequestStatus.Submitted, userId, userName, nowUtc,
            retry ? $"Sent to core banking again under the same instruction {InstructionReference}." : $"Sent to core banking as instruction {InstructionReference}.");
    }

    /// <summary>
    /// What core banking's answer, as recorded on the facility, means for the request. Booked once the facility
    /// is live (or, for a progressive facility, once core banking holds the approved loan); pending
    /// reconciliation while the outcome is unknown; failed when core banking refused before any loan existed.
    /// Repeated outcomes change nothing (BK-12, BK-22).
    /// </summary>
    public Result RecordOutcome(CreditFacility facility, string? text, Guid? actorUserId, string actorName, DateTime nowUtc)
    {
        if (!MayBook)
            return Result.Success();
        if (facility.CbsLoanId is { } loanId)
        {
            CbsLoanId = loanId;
            CbsLoanAccountNumber = facility.CbsLoanAccountNumber ?? CbsLoanAccountNumber;
        }
        LastOutcomeText = Blank(text) is { } t && t.Length > 1000 ? t[..1000] : Blank(text);

        var booked = facility.IsLive
                     || (DrawdownBasis == FacilityDrawdownBasis.Progressive && facility.Status == CreditFacilityStatus.Booked);
        var target = booked ? FacilityBookingRequestStatus.Booked
            : facility.Status switch
            {
                CreditFacilityStatus.PendingReconciliation => FacilityBookingRequestStatus.PendingReconciliation,
                CreditFacilityStatus.BookingFailed => FacilityBookingRequestStatus.Failed,
                _ => FacilityBookingRequestStatus.Submitted,
            };
        if (target == FacilityBookingRequestStatus.Booked)
            ConfirmedAt ??= nowUtc;
        if (target == Status)
            return Result.Success();
        // An officer owns an unclear booking until it is settled one way or the other.
        if (Status == FacilityBookingRequestStatus.UnderInvestigation && target is FacilityBookingRequestStatus.PendingReconciliation
                or FacilityBookingRequestStatus.Submitted)
            return Result.Success();
        return Move(target, actorUserId, actorName, nowUtc, target switch
        {
            FacilityBookingRequestStatus.Booked => $"Core banking confirmed loan {CbsLoanAccountNumber ?? CbsLoanId?.ToString()}.",
            FacilityBookingRequestStatus.PendingReconciliation => "Core banking did not confirm the outcome. Read the loan back; do not book again.",
            FacilityBookingRequestStatus.Failed => $"Core banking did not book it: {LastOutcomeText ?? "no reason given"}.",
            _ => $"Waiting on core banking: {LastOutcomeText ?? "the loan is not yet disbursed"}.",
        });
    }

    /// <summary>A named officer takes ownership of a booking whose outcome reading back has not settled (BD-09).</summary>
    public Result PutUnderInvestigation(Guid ownerUserId, string ownerName, string reason, Guid actorUserId, string actorName, DateTime nowUtc)
    {
        if (Status is not (FacilityBookingRequestStatus.PendingReconciliation or FacilityBookingRequestStatus.Submitted
                or FacilityBookingRequestStatus.Failed or FacilityBookingRequestStatus.UnderInvestigation))
            return Result.Failure($"A booking request that is {Describe(Status)} has nothing to investigate.");
        if (ownerUserId == Guid.Empty || string.IsNullOrWhiteSpace(ownerName))
            return Result.Failure("Name the officer who owns the investigation.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say what is being investigated.");
        InvestigationOwnerUserId = ownerUserId;
        InvestigationOwnerName = ownerName.Trim();
        InvestigationReason = reason.Trim();
        if (Status == FacilityBookingRequestStatus.UnderInvestigation)
        {
            Version++;
            Record(Status, actorUserId, actorName, nowUtc, $"Investigation passed to {InvestigationOwnerName}: {InvestigationReason}");
            return Result.Success();
        }
        return Move(FacilityBookingRequestStatus.UnderInvestigation, actorUserId, actorName, nowUtc,
            $"Under investigation, owned by {InvestigationOwnerName}: {InvestigationReason}");
    }

    public static string Describe(FacilityBookingRequestStatus s) => s switch
    {
        FacilityBookingRequestStatus.AwaitingApproval => "awaiting approval",
        FacilityBookingRequestStatus.PendingReconciliation => "pending reconciliation",
        FacilityBookingRequestStatus.UnderInvestigation => "under investigation",
        _ => s.ToString().ToLowerInvariant(),
    };

    private Result Move(FacilityBookingRequestStatus to, Guid? actorUserId, string actorName, DateTime nowUtc, string detail)
    {
        var from = Status;
        Status = to;
        OpenSlot = IsOpen ? FacilityId : null;
        Version++;
        Record(from, actorUserId, actorName, nowUtc, detail);
        return Result.Success();
    }

    private void Record(FacilityBookingRequestStatus? from, Guid? actorUserId, string actorName, DateTime nowUtc, string detail) =>
        _events.Add(new FacilityBookingRequestEvent(Id, _events.Count + 1, from, Status, actorUserId, actorName, nowUtc, detail));

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>One move of a booking request: written once, never changed (FR-018).</summary>
public class FacilityBookingRequestEvent : Entity
{
    public Guid FacilityBookingRequestId { get; private set; }
    public int Sequence { get; private set; }
    public FacilityBookingRequestStatus? FromStatus { get; private set; }
    public FacilityBookingRequestStatus ToStatus { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    public DateTime OccurredAt { get; private set; }
    public string Detail { get; private set; } = string.Empty;

    private FacilityBookingRequestEvent() { }

    internal FacilityBookingRequestEvent(Guid requestId, int sequence, FacilityBookingRequestStatus? from, FacilityBookingRequestStatus to,
        Guid? actorUserId, string actorName, DateTime occurredAt, string detail)
    {
        FacilityBookingRequestId = requestId;
        Sequence = sequence;
        FromStatus = from;
        ToStatus = to;
        ActorUserId = actorUserId;
        ActorName = actorName.Length > 200 ? actorName[..200] : actorName;
        OccurredAt = occurredAt;
        Detail = detail.Length > 2000 ? detail[..2000] : detail;
    }
}
