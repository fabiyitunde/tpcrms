using CRMS.Domain.Common;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>What an amendment asks core banking to change (its reschedule request's fields).</summary>
public sealed record ScheduleAmendmentTerms(
    DateOnly? RescheduleFromDate,
    int? GraceOnPrincipal = null,
    int? GraceOnInterest = null,
    int? ExtraTerms = null,
    decimal? NewInterestRate = null,
    DateOnly? AdjustedDueDate = null,
    Guid? HeldVersionId = null);

/// <summary>
/// Who may ask for and decide a schedule amendment (CRMS-LR-004 GOV). Credit and finance roles, never
/// a system administrator by virtue of being one: an administrator holds no financial authority here
/// (no Super Administrator bypass).
/// </summary>
public static class ScheduleAmendmentRoles
{
    public static readonly string[] Makers = [Roles.CreditOfficer, Roles.RiskManager, Roles.GMFinance, Roles.FinalApprover];
    public static readonly string[] Checkers = [Roles.RiskManager, Roles.GMFinance, Roles.FinalApprover];

    public static bool CanRequest(IEnumerable<string> roles) => roles.Any(r => Makers.Contains(r, StringComparer.Ordinal));
    public static bool CanDecide(IEnumerable<string> roles) => roles.Any(r => Checkers.Contains(r, StringComparer.Ordinal));
}

/// <summary>
/// A request to change a booked loan's schedule: a reschedule, a tenor or rate change, a moved due date,
/// or adopting a schedule core banking changed on its own (CRMS-LR-004 GOV, AM-023, AM-024). One person
/// asks, with the reason and the bank's approval reference; a different person (by user id) with a checker
/// role approves or rejects. Only an approved request is sent to core banking, through its reschedule API;
/// the new schedule is then read back into a new <see cref="ScheduleVersion"/>, and the old one is kept.
/// A rejected or withdrawn request changes nothing.
/// <para>
/// Every step is an append-only <see cref="ScheduleAmendmentStep"/>; the decision fields are written once.
/// <see cref="RowVersion"/> is the concurrency token, so two approvals of one request apply once.
/// </para>
/// </summary>
public class ScheduleAmendmentRequest : AggregateRoot
{
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string Reference { get; private set; } = string.Empty;
    public ScheduleAmendmentKind Kind { get; private set; }
    public ScheduleAmendmentStatus Status { get; private set; }

    /// <summary>The active version the request was made against; approving fails if another took over since.</summary>
    public Guid? BasedOnVersionId { get; private set; }
    public int? BasedOnVersionNumber { get; private set; }

    public DateOnly? RescheduleFromDate { get; private set; }
    public int? GraceOnPrincipal { get; private set; }
    public int? GraceOnInterest { get; private set; }
    public int? ExtraTerms { get; private set; }
    public decimal? NewInterestRate { get; private set; }
    public DateOnly? AdjustedDueDate { get; private set; }
    public Guid? HeldVersionId { get; private set; }

    public string Reason { get; private set; } = string.Empty;
    public string ApprovalReference { get; private set; } = string.Empty;

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAt { get; private set; }

    public Guid? DecidedByUserId { get; private set; }
    public string? DecidedByName { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }

    public long? CbsRescheduleRequestId { get; private set; }
    public Guid? ResultVersionId { get; private set; }
    public string? LastError { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public int RowVersion { get; private set; }

    private readonly List<ScheduleAmendmentStep> _steps = [];
    public IReadOnlyList<ScheduleAmendmentStep> Steps => _steps.AsReadOnly();

    private ScheduleAmendmentRequest() { }

    public bool IsOpen => Status is ScheduleAmendmentStatus.PendingApproval or ScheduleAmendmentStatus.Approved
        or ScheduleAmendmentStatus.CreatedInCoreBanking or ScheduleAmendmentStatus.OutcomeUnknown;

    /// <summary>Core banking may hold this request, or have applied it, without the CRMS having read the result yet.</summary>
    public bool AwaitsReadBack => Status is ScheduleAmendmentStatus.Approved or ScheduleAmendmentStatus.CreatedInCoreBanking
        or ScheduleAmendmentStatus.OutcomeUnknown;

    /// <summary>
    /// When the CRMS claimed the send to core banking for an approved request that has no answer recorded yet
    /// (no core banking request id, no refusal, no lost answer). While this is set the request may be on its way
    /// to core banking, so nothing may send it again; once the settle time has passed with still no answer, the
    /// request is treated as one whose answer was lost, and looked up in core banking by its reference first.
    /// </summary>
    public DateTime? SendInFlightSince => Status == ScheduleAmendmentStatus.Approved && CbsRescheduleRequestId is null
        ? _steps.Where(s => s.Action == ScheduleAmendmentAction.SentToCoreBanking).Select(s => (DateTime?)s.OccurredAt).LastOrDefault()
        : null;

    public static Result<ScheduleAmendmentRequest> Request(
        CreditFacility facility, ScheduleVersion? active, ScheduleAmendmentKind kind, ScheduleAmendmentTerms terms,
        string reason, string approvalReference, Guid userId, string userName, IEnumerable<string> roles, DateTime now)
    {
        if (userId == Guid.Empty)
            return Result.Failure<ScheduleAmendmentRequest>("Sign in again to request a schedule change.");
        if (!ScheduleAmendmentRoles.CanRequest(roles))
            return Result.Failure<ScheduleAmendmentRequest>("Only a credit officer, risk manager, GM Finance or final approver can request a schedule change.");
        if (facility.CbsLoanId is null || !facility.IsLive || facility.Status is CreditFacilityStatus.Settled or CreditFacilityStatus.Cancelled)
            return Result.Failure<ScheduleAmendmentRequest>("Only a booked loan that is still being repaid can have its schedule changed.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure<ScheduleAmendmentRequest>("Give the reason for the schedule change; it is kept with the schedule's history.");
        if (string.IsNullOrWhiteSpace(approvalReference))
            return Result.Failure<ScheduleAmendmentRequest>("A schedule change is financially material: give the bank's approval reference.");

        if (kind == ScheduleAmendmentKind.AdoptCoreBankingSchedule)
        {
            if (terms.HeldVersionId is null)
                return Result.Failure<ScheduleAmendmentRequest>("Name the held schedule version to adopt.");
        }
        else
        {
            if (active is null)
                return Result.Failure<ScheduleAmendmentRequest>("The loan has no active schedule version to amend yet.");
            if (terms.RescheduleFromDate is not { } from)
                return Result.Failure<ScheduleAmendmentRequest>("Choose the instalment the change starts from.");
            if (!active.Lines.Any(l => l.DueDate == from))
                return Result.Failure<ScheduleAmendmentRequest>("The change must start from the due date of an instalment in the active schedule.");
            if (terms.NewInterestRate is < 0)
                return Result.Failure<ScheduleAmendmentRequest>("A negative interest rate is not allowed.");
            if (terms.GraceOnPrincipal is < 0 || terms.GraceOnInterest is < 0 || terms.ExtraTerms is < 0)
                return Result.Failure<ScheduleAmendmentRequest>("Grace and extra instalments cannot be negative.");
            if (terms.AdjustedDueDate is { } adjusted && adjusted < from)
                return Result.Failure<ScheduleAmendmentRequest>("The new due date cannot be before the instalment it moves.");
            var asks = kind switch
            {
                ScheduleAmendmentKind.RateChange => terms.NewInterestRate is not null,
                ScheduleAmendmentKind.TenorChange => terms.ExtraTerms is > 0,
                ScheduleAmendmentKind.DueDateChange => terms.AdjustedDueDate is not null,
                _ => terms.GraceOnPrincipal is > 0 || terms.GraceOnInterest is > 0 || terms.ExtraTerms is > 0
                     || terms.NewInterestRate is not null || terms.AdjustedDueDate is not null,
            };
            if (!asks)
                return Result.Failure<ScheduleAmendmentRequest>("Say what is to change: a new rate, extra instalments, grace, or a new due date.");
        }

        var request = new ScheduleAmendmentRequest
        {
            FacilityId = facility.Id,
            FacilityReference = facility.FacilityReference,
            Kind = kind,
            Status = ScheduleAmendmentStatus.PendingApproval,
            BasedOnVersionId = active?.Id,
            BasedOnVersionNumber = active?.VersionNumber,
            RescheduleFromDate = terms.RescheduleFromDate,
            GraceOnPrincipal = terms.GraceOnPrincipal,
            GraceOnInterest = terms.GraceOnInterest,
            ExtraTerms = terms.ExtraTerms,
            NewInterestRate = terms.NewInterestRate,
            AdjustedDueDate = terms.AdjustedDueDate,
            HeldVersionId = terms.HeldVersionId,
            Reason = reason.Trim(),
            ApprovalReference = approvalReference.Trim(),
            RequestedByUserId = userId,
            RequestedByName = userName,
            RequestedAt = now,
            UpdatedAt = now,
            RowVersion = 1,
        };
        request.Reference = $"SAR-{now:yyyyMMdd}-{request.Id.ToString("N")[..8].ToUpperInvariant()}";
        request.AddStep(ScheduleAmendmentAction.Requested, userId, userName, request.Reason, now);
        return Result.Success(request);
    }

    /// <summary>The checker step. A different person by user id, holding a checker role; no administrator bypass.</summary>
    public Result Approve(Guid userId, string userName, IEnumerable<string> roles, ScheduleVersion? currentActive, string? note, DateTime now,
        int? expectedRowVersion = null)
    {
        var check = CheckDecider(userId, roles, expectedRowVersion);
        if (check.IsFailure)
            return check;
        if (Kind != ScheduleAmendmentKind.AdoptCoreBankingSchedule && currentActive?.Id != BasedOnVersionId)
            return Result.Failure("The schedule has changed since this request was made. Reject it and ask again against the schedule as it is now.");

        Status = ScheduleAmendmentStatus.Approved;
        DecidedByUserId = userId;
        DecidedByName = userName;
        DecidedAt = now;
        DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        AddStep(ScheduleAmendmentAction.Approved, userId, userName, DecisionNote, now);
        return Result.Success();
    }

    public Result Reject(Guid userId, string userName, IEnumerable<string> roles, string reason, DateTime now, int? expectedRowVersion = null)
    {
        if (userId == RequestedByUserId)
            return Result.Failure("Withdraw your own request instead of rejecting it.");
        var check = CheckDecider(userId, roles, expectedRowVersion);
        if (check.IsFailure)
            return check;
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason for rejecting the change.");
        Status = ScheduleAmendmentStatus.Rejected;
        DecidedByUserId = userId;
        DecidedByName = userName;
        DecidedAt = now;
        DecisionNote = reason.Trim();
        AddStep(ScheduleAmendmentAction.Rejected, userId, userName, DecisionNote, now);
        return Result.Success();
    }

    public Result Withdraw(Guid userId, string userName, DateTime now)
    {
        if (Status != ScheduleAmendmentStatus.PendingApproval)
            return Result.Failure("Only a request still waiting for approval can be withdrawn.");
        if (userId != RequestedByUserId)
            return Result.Failure("Only the person who asked for the change can withdraw it.");
        Status = ScheduleAmendmentStatus.Withdrawn;
        AddStep(ScheduleAmendmentAction.Withdrawn, userId, userName, null, now);
        return Result.Success();
    }

    private Result CheckDecider(Guid userId, IEnumerable<string> roles, int? expectedRowVersion)
    {
        if (Status != ScheduleAmendmentStatus.PendingApproval)
            return Result.Failure("This request has already been decided.");
        if (expectedRowVersion is { } expected && expected != RowVersion)
            return Result.Failure("The request has changed since you opened it. Reload and check it again.");
        if (userId == Guid.Empty)
            return Result.Failure("Sign in again to decide on a schedule change.");
        if (userId == RequestedByUserId)
            return Result.Failure("The person who asked for a schedule change cannot approve it. A second person must decide.");
        if (!ScheduleAmendmentRoles.CanDecide(roles))
            return Result.Failure("Only a risk manager, GM Finance or final approver can decide a schedule change.");
        return Result.Success();
    }

    // ── Carrying it out through core banking ─────────────────────────────────────────────────────

    public void RecordSent(DateTime now) => AddStep(ScheduleAmendmentAction.SentToCoreBanking, null, "CRMS", null, now);

    public void RecordCreatedInCoreBanking(long cbsRequestId, DateTime now)
    {
        CbsRescheduleRequestId = cbsRequestId;
        Status = ScheduleAmendmentStatus.CreatedInCoreBanking;
        LastError = null;
        AddStep(ScheduleAmendmentAction.CreatedInCoreBanking, null, "CRMS", $"Core banking request {cbsRequestId}", now);
    }

    public void RecordApprovedInCoreBanking(DateTime now) =>
        AddStep(ScheduleAmendmentAction.ApprovedInCoreBanking, null, "CRMS", $"Core banking request {CbsRescheduleRequestId}", now);

    /// <summary>Core banking refused, so nothing changed on the loan: the active schedule stays (AM-024).</summary>
    public void RecordFailed(string error, DateTime now)
    {
        Status = CbsRescheduleRequestId is null ? ScheduleAmendmentStatus.Failed : ScheduleAmendmentStatus.CreatedInCoreBanking;
        LastError = error;
        AddStep(ScheduleAmendmentAction.Failed, null, "CRMS", error, now);
    }

    /// <summary>An answer was lost: core banking may or may not hold or have applied the request.</summary>
    public void RecordOutcomeUnknown(string error, DateTime now)
    {
        Status = ScheduleAmendmentStatus.OutcomeUnknown;
        LastError = error;
        AddStep(ScheduleAmendmentAction.OutcomeUnknown, null, "CRMS", error, now);
    }

    public Result RecordApplied(Guid versionId, DateTime now)
    {
        if (Status is ScheduleAmendmentStatus.Applied)
            return Result.Success();
        if (!AwaitsReadBack)
            return Result.Failure("Only an approved request can be applied.");
        Status = ScheduleAmendmentStatus.Applied;
        ResultVersionId = versionId;
        LastError = null;
        AddStep(ScheduleAmendmentAction.Applied, null, "CRMS", $"Schedule version {versionId}", now);
        return Result.Success();
    }

    /// <summary>The text core banking's request carries so a request whose answer was lost can be found again.</summary>
    public string CoreBankingComment => $"CRMS {Reference}: {Reason}".Length > 500 ? $"CRMS {Reference}" : $"CRMS {Reference}: {Reason}";

    private void AddStep(ScheduleAmendmentAction action, Guid? userId, string actor, string? note, DateTime now)
    {
        _steps.Add(new ScheduleAmendmentStep(Id, _steps.Count + 1, action, userId, actor, note, now));
        UpdatedAt = now;
        RowVersion++;
    }
}

/// <summary>One step of an amendment request: written once, never changed.</summary>
public class ScheduleAmendmentStep : Entity
{
    public Guid ScheduleAmendmentRequestId { get; private set; }
    public int Sequence { get; private set; }
    public ScheduleAmendmentAction Action { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string ActorName { get; private set; } = string.Empty;
    public string? Note { get; private set; }
    public DateTime OccurredAt { get; private set; }

    private ScheduleAmendmentStep() { }

    internal ScheduleAmendmentStep(Guid requestId, int sequence, ScheduleAmendmentAction action, Guid? userId, string actor, string? note, DateTime at)
    {
        ScheduleAmendmentRequestId = requestId;
        Sequence = sequence;
        Action = action;
        ActorUserId = userId;
        ActorName = actor;
        Note = note is { Length: > 1000 } ? note[..1000] : note;
        OccurredAt = at;
    }
}
