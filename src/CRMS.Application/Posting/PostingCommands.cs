using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Posting;

/// <summary>
/// Who may do what with postings (CRMS-LR-013 §16, PERM-POST). Read from the database at the moment of the action.
/// A system administrator role gives nothing here: no Super Administrator bypass.
/// </summary>
public static class PostingPermissions
{
    public static readonly string[] View =
    [
        Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.InternalControlMaker, Roles.InternalControlChecker,
        Roles.GMFinance, Roles.RiskManager, Roles.Auditor, Roles.DisbursementOfficer,
    ];
    /// <summary>Raise a posting from a completed approval, and ask for it to be sent or read back.</summary>
    public static readonly string[] Submit = [Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.GMFinance, Roles.DisbursementOfficer];
    /// <summary>Settle an unknown outcome (with its own two-person approval) or retry under the same reference.</summary>
    public static readonly string[] Resolve = [Roles.FinancialControlChecker, Roles.GMFinance];
    public static readonly string[] ViewAudit = [.. View];

    public static bool Has(IEnumerable<string> roles, string[] allowed) => roles.Any(r => allowed.Contains(r, StringComparer.Ordinal));
}

// ── DTOs ─────────────────────────────────────────────────────────────────────────────────────────

public sealed record PostingInstructionDto(
    Guid Id, string Reference, string TransactionType, string TransactionTypeCode, string? Component, string? GroupReference,
    string SourceSystem, string SourceTransactionId, Guid FacilityId, string FacilityReference, string Programme, string? BorrowerId,
    decimal Amount, string Currency, DateOnly ValueDate, DateOnly? PostingDate, Guid? ApprovalRequestId, int? ApprovalVersion,
    int? ApprovalPolicyVersion, int? AccountMappingVersion, string IdempotencyKey, string CorrelationId, string Status, string Stage,
    string ApprovalStatus, string GlStatus, string ReconciliationStatus, string? CbsReference, string? GlReference, long? ReversesCbsTransactionId,
    Guid? ReversedByInstructionId, string? StatusReason, string CreatedByName, DateTime CreatedAt, DateTime? LastAttemptAt, int AttemptCount,
    DateTime? ConfirmedAt, DateTime? ReconciledAt, int RowVersion)
{
    public static PostingInstructionDto From(FinancialPostingInstruction i) => new(
        i.Id, i.Reference, i.TransactionType.ToString(), i.Rule.Code, i.Component?.ToString(), i.GroupReference, i.SourceSystem.ToString(),
        i.SourceTransactionId, i.FacilityId, i.FacilityReference, i.Programme, i.BorrowerId, i.Amount, i.Currency, i.ValueDate, i.PostingDate,
        i.ApprovalRequestId, i.ApprovalVersion, i.ApprovalPolicyVersion, i.AccountMappingVersion, i.IdempotencyKey, i.CorrelationId,
        i.Status.ToString(), i.LifecycleStage().ToString(), i.ApprovalStatus.ToString(), i.GlStatus.ToString(), i.ReconciliationStatus.ToString(),
        i.ExternalTransactionReference, i.GlJournalReference, i.ReversesCbsTransactionId, i.ReversedByInstructionId, i.StatusReason,
        i.CreatedByName, i.CreatedAt, i.LastAttemptAt, i.AttemptCount, i.ConfirmedAt, i.ReconciledAt, i.Version);
}

public sealed record PostingAttemptDto(int AttemptNumber, string Operation, string RequestCorrelationId, string? RequestBody, string? IdempotencyKeySent,
    int? ResponseStatus, string? ResponseBody, string Outcome, string? ExternalReference, string? Error, DateTime StartedAt, DateTime CompletedAt, long DurationMs);

public sealed record PostingConfirmationDto(string CbsReference, long CbsLoanId, decimal ConfirmedAmount, string Currency, DateOnly ValueDate,
    DateOnly? PostingDate, string ConfirmationStatus, string Source, DateTime ConfirmedAt);

public sealed record PostingAuditDto(int Sequence, string Action, string? OldValue, string? NewValue, string Actor, DateTime At, string CorrelationId, string? Note);

public sealed record GlReconciliationDto(long CbsLoanId, long CbsTransactionId, string Kind, string GlJournalReference, decimal ExpectedDebit,
    decimal ExpectedCredit, decimal ActualDebit, decimal ActualCredit, int EntryCount, string Status, string? Detail, DateTime FirstCheckedAt,
    DateTime LastCheckedAt, DateTime? ReconciledAt, int CheckCount);

public sealed record PostingExceptionDto(Guid Id, string ExceptionType, string Severity, string Owner, string Status, string Expected, string Actual,
    string Detail, DateTime FirstSeenAt, DateTime LastSeenAt);

public sealed record PostingInstructionDetailDto(
    PostingInstructionDto Instruction,
    string? RepaymentAccountMasked,
    IReadOnlyList<PostingAttemptDto> Attempts,
    IReadOnlyList<PostingConfirmationDto> Confirmations,
    IReadOnlyList<GlReconciliationDto> GlChecks,
    IReadOnlyList<PostingExceptionDto> Exceptions,
    IReadOnlyList<PostingAuditDto> Audit);

public sealed record PostingAccountMappingDto(Guid Id, string TransactionType, string TransactionTypeCode, string Programme, int Version, string Currency,
    long? CbsPaymentTypeId, long? CbsChargeId, long? DebitGlAccountId, string CreditGlAccountIds, string Description, string Status,
    string RequestedByName, DateTime RequestedAt, string? DecidedByName, DateTime? DecidedAt, string? DecisionNote, int RowVersion)
{
    public static PostingAccountMappingDto From(PostingAccountMapping m) => new(m.Id, m.TransactionType.ToString(), FinancialTransactionTypes.Code(m.TransactionType),
        m.Programme, m.Version, m.Currency, m.CbsPaymentTypeId, m.CbsChargeId, m.DebitGlAccountId, m.CreditGlAccountIds, m.Description, m.Status.ToString(),
        m.RequestedByName, m.RequestedAt, m.DecidedByName, m.DecidedAt, m.DecisionNote, m.RowVersion);
}

// ── Submit, send, read back, resolve, retry ──────────────────────────────────────────────────────

/// <summary>Stage A: raise a posting from a completed LR-012 approval. <paramref name="SendNow"/> sends it straight away.</summary>
public sealed record SubmitPostingInstructionCommand(
    FinancialTransactionType Type, Guid FacilityId, decimal Amount, string Currency, DateOnly ValueDate, Guid ApprovalRequestId, int ApprovalVersion,
    string SourceTransactionId, Guid UserId, string UserName, PostingSourceSystem SourceSystem = PostingSourceSystem.Crms, string? Programme = null,
    string? BorrowerId = null, PostingComponent? Component = null, string? GroupReference = null, Guid? ReversesInstructionId = null,
    long? ReversesCbsTransactionId = null, string? Narrative = null, string? CorrelationId = null, bool SendNow = false,
    bool CallerIsSystem = false) : IRequest<ApplicationResult<PostingInstructionDto>>;

public class SubmitPostingInstructionHandler : IRequestHandler<SubmitPostingInstructionCommand, ApplicationResult<PostingInstructionDto>>
{
    private readonly FinancialPostingOrchestrator _orchestrator;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialPostingRepository _postings;
    private readonly IRoleRepository _roles;

    public SubmitPostingInstructionHandler(FinancialPostingOrchestrator orchestrator, ICreditFacilityRepository facilities,
        IFinancialPostingRepository postings, IRoleRepository roles)
    {
        _orchestrator = orchestrator;
        _facilities = facilities;
        _postings = postings;
        _roles = roles;
    }

    public async Task<ApplicationResult<PostingInstructionDto>> Handle(SubmitPostingInstructionCommand c, CancellationToken ct = default)
    {
        if (!c.CallerIsSystem && !PostingPermissions.Has((await _roles.GetUserRolesAsync(c.UserId, ct)).Select(r => r.Name), PostingPermissions.Submit))
            return ApplicationResult<PostingInstructionDto>.Failure("Only Financial Control, GM Finance or a disbursement officer can raise a posting.");
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (facility is null)
            return ApplicationResult<PostingInstructionDto>.Failure("There is no facility with that id.");

        var reversesTx = c.ReversesCbsTransactionId;
        if (c.ReversesInstructionId is { } originalId)
        {
            var original = await _postings.GetAsync(originalId, ct);
            if (original is null || original.FacilityId != c.FacilityId)
                return ApplicationResult<PostingInstructionDto>.Failure("The posting to reverse is not on this facility.");
            // What stands on the loan now: its own transaction, or the replacement a partial reversal left (CRMS-LR-014 RC-004).
            if (original.CbsTransactionOnLoan is not { } tx)
                return ApplicationResult<PostingInstructionDto>.Failure($"Posting {original.Reference} has no confirmed core banking transaction to reverse.");
            if (reversesTx is { } given && given != tx)
                return ApplicationResult<PostingInstructionDto>.Failure($"Posting {original.Reference} is core banking transaction {tx}, not {given}.");
            reversesTx = tx;
        }

        var draft = new PostingInstructionDraft(c.Type, c.SourceSystem, c.SourceTransactionId, facility.Id, facility.FacilityReference,
            c.Programme ?? ApprovalProgrammes.Of(facility), c.BorrowerId, c.Amount, c.Currency, c.ValueDate, c.ApprovalRequestId, c.ApprovalVersion,
            c.Component, c.GroupReference, c.ReversesInstructionId, reversesTx, c.Narrative);
        var submitted = await _orchestrator.SubmitAsync(draft, c.UserId, c.UserName, c.CorrelationId, ct);
        if (submitted.IsFailure)
            return ApplicationResult<PostingInstructionDto>.Failure(submitted.Error);
        var i = submitted.Value;
        if (c.SendNow && i.Status == PostingStatus.Queued)
        {
            var sent = await _orchestrator.SendAsync(i.Id, ct);
            if (sent.IsSuccess) i = sent.Value;
            else i = await _postings.GetAsync(i.Id, ct) ?? i;
        }
        return ApplicationResult<PostingInstructionDto>.Success(PostingInstructionDto.From(i));
    }
}

/// <summary>What a person can ask of an instruction: send it now, read core banking back now, retry, or resolve an unknown.</summary>
public enum PostingAction
{
    Send,
    ReadBack,
    Retry,
    ResolveUnknownAsNotPosted,
}

public sealed record ActOnPostingCommand(Guid InstructionId, PostingAction Action, Guid UserId, string UserName, string? Reason = null,
    Guid? ResolutionApprovalId = null, int? ResolutionApprovalVersion = null) : IRequest<ApplicationResult<PostingInstructionDto>>;

public class ActOnPostingHandler : IRequestHandler<ActOnPostingCommand, ApplicationResult<PostingInstructionDto>>
{
    private readonly FinancialPostingOrchestrator _orchestrator;
    private readonly IFinancialPostingRepository _postings;
    private readonly IRoleRepository _roles;

    public ActOnPostingHandler(FinancialPostingOrchestrator orchestrator, IFinancialPostingRepository postings, IRoleRepository roles)
    {
        _orchestrator = orchestrator;
        _postings = postings;
        _roles = roles;
    }

    public async Task<ApplicationResult<PostingInstructionDto>> Handle(ActOnPostingCommand c, CancellationToken ct = default)
    {
        var roles = (await _roles.GetUserRolesAsync(c.UserId, ct)).Select(r => r.Name).ToList();
        var needed = c.Action is PostingAction.Retry or PostingAction.ResolveUnknownAsNotPosted ? PostingPermissions.Resolve : PostingPermissions.Submit;
        if (!PostingPermissions.Has(roles, needed))
            return ApplicationResult<PostingInstructionDto>.Failure(c.Action is PostingAction.Retry or PostingAction.ResolveUnknownAsNotPosted
                ? "Only a Financial Control checker or GM Finance can retry a posting or resolve an unknown one."
                : "Only Financial Control, GM Finance or a disbursement officer can send a posting or read it back.");

        var r = c.Action switch
        {
            PostingAction.Send => await _orchestrator.SendAsync(c.InstructionId, ct),
            PostingAction.ReadBack => await ReadBackAsync(c.InstructionId, ct),
            PostingAction.Retry => await _orchestrator.RetryAsync(c.InstructionId, c.UserName, c.Reason ?? string.Empty, ct),
            _ => c.ResolutionApprovalId is { } aid && c.ResolutionApprovalVersion is { } v
                ? await _orchestrator.ResolveUnknownAsNotPostedAsync(c.InstructionId, aid, v, c.UserName, ct)
                : Domain.Common.Result.Failure<FinancialPostingInstruction>("Name the approved request (and its version) that resolves the unknown posting."),
        };
        if (r.IsFailure)
        {
            // A refusal still leaves the instruction as it now stands; the caller sees why.
            return ApplicationResult<PostingInstructionDto>.Failure(r.Error);
        }
        return ApplicationResult<PostingInstructionDto>.Success(PostingInstructionDto.From(r.Value));
    }

    private async Task<Domain.Common.Result<FinancialPostingInstruction>> ReadBackAsync(Guid id, CancellationToken ct)
    {
        var i = await _postings.GetAsync(id, ct);
        if (i is null) return Domain.Common.Result.Failure<FinancialPostingInstruction>("There is no posting instruction with that id.");
        return i.Status is PostingStatus.Confirmed or PostingStatus.Reversed
            ? await _orchestrator.ReconcileAsync(id, ct)
            : await _orchestrator.ResolveAsync(id, ct);
    }
}

// ── Queries ──────────────────────────────────────────────────────────────────────────────────────

public sealed record GetPostingQueueQuery(Guid UserId, IReadOnlyCollection<PostingStatus>? Statuses = null, Guid? FacilityId = null, int Take = 200)
    : IRequest<ApplicationResult<IReadOnlyList<PostingInstructionDto>>>;

public class GetPostingQueueHandler : IRequestHandler<GetPostingQueueQuery, ApplicationResult<IReadOnlyList<PostingInstructionDto>>>
{
    private readonly IFinancialPostingRepository _postings;
    private readonly IRoleRepository _roles;

    public GetPostingQueueHandler(IFinancialPostingRepository postings, IRoleRepository roles)
    {
        _postings = postings;
        _roles = roles;
    }

    public async Task<ApplicationResult<IReadOnlyList<PostingInstructionDto>>> Handle(GetPostingQueueQuery q, CancellationToken ct = default)
    {
        if (!PostingPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), PostingPermissions.View))
            return ApplicationResult<IReadOnlyList<PostingInstructionDto>>.Failure("You do not have access to postings.");
        var rows = await _postings.GetQueueAsync(q.Statuses, q.FacilityId, q.Take, ct);
        return ApplicationResult<IReadOnlyList<PostingInstructionDto>>.Success(rows.Select(PostingInstructionDto.From).ToList());
    }
}

public sealed record GetPostingDetailQuery(Guid InstructionId, Guid UserId) : IRequest<ApplicationResult<PostingInstructionDetailDto>>;

public class GetPostingDetailHandler : IRequestHandler<GetPostingDetailQuery, ApplicationResult<PostingInstructionDetailDto>>
{
    private readonly IFinancialPostingRepository _postings;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _servicing;
    private readonly IRoleRepository _roles;

    public GetPostingDetailHandler(IFinancialPostingRepository postings, ICreditFacilityRepository facilities, ILoanServicingRepository servicing,
        IRoleRepository roles)
    {
        _postings = postings;
        _facilities = facilities;
        _servicing = servicing;
        _roles = roles;
    }

    public async Task<ApplicationResult<PostingInstructionDetailDto>> Handle(GetPostingDetailQuery q, CancellationToken ct = default)
    {
        if (!PostingPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), PostingPermissions.View))
            return ApplicationResult<PostingInstructionDetailDto>.Failure("You do not have access to postings.");
        var i = await _postings.GetAsync(q.InstructionId, ct);
        if (i is null)
            return ApplicationResult<PostingInstructionDetailDto>.Failure("There is no posting instruction with that id.");
        var facility = await _facilities.GetByIdAsync(i.FacilityId, ct);
        var gl = (await _postings.GetGlForFacilityAsync(i.FacilityId, ct))
            .Where(g => g.InstructionId == i.Id || (i.ExternalTransactionReference is { } r && g.CbsTransactionId.ToString() == r))
            .Select(g => new GlReconciliationDto(g.CbsLoanId, g.CbsTransactionId, g.Kind.ToString(), g.GlJournalReference, g.ExpectedDebit, g.ExpectedCredit,
                g.ActualDebit, g.ActualCredit, g.EntryCount, g.Status.ToString(), g.Detail, g.FirstCheckedAt, g.LastCheckedAt, g.ReconciledAt, g.CheckCount))
            .ToList();
        var exceptions = (await _servicing.GetExceptionsAsync(i.FacilityId, ct))
            .Where(x => x.SubjectKey?.StartsWith($"POST:{i.Id:N}:", StringComparison.Ordinal) == true
                        || (i.ExternalTransactionReference is { } r && facility?.CbsLoanId is { } l
                            && x.SubjectKey?.StartsWith($"GL:{l}:{r}:", StringComparison.Ordinal) == true))
            .Select(x => new PostingExceptionDto(x.Id, x.ExceptionType.ToString(), x.Severity.ToString(), x.Owner, x.Status.ToString(), x.Expected, x.Actual,
                x.Detail, x.FirstSeenAt, x.LastSeenAt))
            .ToList();
        return ApplicationResult<PostingInstructionDetailDto>.Success(new PostingInstructionDetailDto(
            PostingInstructionDto.From(i),
            facility?.RepaymentAccountNumberMasked,
            i.Attempts.OrderBy(a => a.AttemptNumber).Select(a => new PostingAttemptDto(a.AttemptNumber, a.Operation, a.RequestCorrelationId, a.RequestBody,
                a.IdempotencyKeySent, a.ResponseStatus, a.ResponseBody, a.Outcome.ToString(), a.ExternalReference, a.Error, a.StartedAt, a.CompletedAt,
                a.DurationMs)).ToList(),
            i.Confirmations.OrderBy(c => c.ConfirmedAt).Select(c => new PostingConfirmationDto(c.CbsReference, c.CbsLoanId, c.ConfirmedAmount, c.Currency,
                c.ValueDate, c.PostingDate, c.ConfirmationStatus, c.Source, c.ConfirmedAt)).ToList(),
            gl,
            exceptions,
            i.AuditTrail.OrderBy(a => a.Sequence).Select(a => new PostingAuditDto(a.Sequence, a.Action, a.OldValue, a.NewValue, a.Actor, a.At,
                a.CorrelationId, a.Note)).ToList()));
    }
}

// ── Account mappings, two-person (FT-CFG) ────────────────────────────────────────────────────────

public sealed record ProposePostingAccountMappingCommand(FinancialTransactionType Type, string? Programme, string Currency, long? CbsPaymentTypeId,
    long? CbsChargeId, long? DebitGlAccountId, IReadOnlyList<long>? CreditGlAccountIds, string Description, Guid UserId, string UserName)
    : IRequest<ApplicationResult<PostingAccountMappingDto>>;

public class ProposePostingAccountMappingHandler : IRequestHandler<ProposePostingAccountMappingCommand, ApplicationResult<PostingAccountMappingDto>>
{
    private readonly IFinancialPostingRepository _postings;
    private readonly IRoleRepository _roles;
    private readonly TimeProvider _clock;

    public ProposePostingAccountMappingHandler(IFinancialPostingRepository postings, IRoleRepository roles, TimeProvider? clock = null)
    {
        _postings = postings;
        _roles = roles;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<PostingAccountMappingDto>> Handle(ProposePostingAccountMappingCommand c, CancellationToken ct = default)
    {
        var roles = (await _roles.GetUserRolesAsync(c.UserId, ct)).Select(r => r.Name).ToList();
        var key = PostingAccountMapping.ProgrammeKey(c.Programme);
        var version = await _postings.GetLatestMappingVersionAsync(c.Type, key, ct) + 1;
        var m = PostingAccountMapping.Propose(c.Type, c.Programme, version, c.Currency, c.CbsPaymentTypeId, c.CbsChargeId, c.DebitGlAccountId,
            c.CreditGlAccountIds, c.Description, c.UserId, c.UserName, roles, _clock.GetUtcNow().UtcDateTime);
        if (m.IsFailure) return ApplicationResult<PostingAccountMappingDto>.Failure(m.Error);
        await _postings.AddMappingAsync(m.Value, ct);
        return await _postings.TrySaveAsync(ct)
            ? ApplicationResult<PostingAccountMappingDto>.Success(PostingAccountMappingDto.From(m.Value))
            : ApplicationResult<PostingAccountMappingDto>.Failure("Someone proposed the same version at the same moment; reload and try again.");
    }
}

public sealed record DecidePostingAccountMappingCommand(Guid MappingId, bool Approve, Guid UserId, string UserName, string? Note, int? RowVersion)
    : IRequest<ApplicationResult<PostingAccountMappingDto>>;

public class DecidePostingAccountMappingHandler : IRequestHandler<DecidePostingAccountMappingCommand, ApplicationResult<PostingAccountMappingDto>>
{
    private readonly IFinancialPostingRepository _postings;
    private readonly IRoleRepository _roles;
    private readonly TimeProvider _clock;

    public DecidePostingAccountMappingHandler(IFinancialPostingRepository postings, IRoleRepository roles, TimeProvider? clock = null)
    {
        _postings = postings;
        _roles = roles;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<PostingAccountMappingDto>> Handle(DecidePostingAccountMappingCommand c, CancellationToken ct = default)
    {
        var m = await _postings.GetMappingAsync(c.MappingId, ct);
        if (m is null) return ApplicationResult<PostingAccountMappingDto>.Failure("There is no account mapping with that id.");
        var roles = (await _roles.GetUserRolesAsync(c.UserId, ct)).Select(r => r.Name).ToList();
        var now = _clock.GetUtcNow().UtcDateTime;
        if (!c.Approve)
        {
            var rejected = m.Reject(c.UserId, c.UserName, roles, c.Note ?? string.Empty, now);
            if (rejected.IsFailure) return ApplicationResult<PostingAccountMappingDto>.Failure(rejected.Error);
        }
        else
        {
            var approved = m.Approve(c.UserId, c.UserName, roles, now, c.RowVersion);
            if (approved.IsFailure) return ApplicationResult<PostingAccountMappingDto>.Failure(approved.Error);
            // The version in force for the same type and programme is superseded in the same save.
            var current = await _postings.GetActiveMappingExactAsync(m.TransactionType, m.Programme, ct);
            if (current is not null && current.Id != m.Id)
            {
                var superseded = current.Supersede(m.Version);
                if (superseded.IsFailure) return ApplicationResult<PostingAccountMappingDto>.Failure(superseded.Error);
            }
        }
        return await _postings.TrySaveAsync(ct)
            ? ApplicationResult<PostingAccountMappingDto>.Success(PostingAccountMappingDto.From(m))
            : ApplicationResult<PostingAccountMappingDto>.Failure("The mapping changed at the same moment; reload it before deciding.");
    }
}

public sealed record GetPostingAccountMappingsQuery : IRequest<ApplicationResult<IReadOnlyList<PostingAccountMappingDto>>>;

public class GetPostingAccountMappingsHandler : IRequestHandler<GetPostingAccountMappingsQuery, ApplicationResult<IReadOnlyList<PostingAccountMappingDto>>>
{
    private readonly IFinancialPostingRepository _postings;

    public GetPostingAccountMappingsHandler(IFinancialPostingRepository postings) => _postings = postings;

    public async Task<ApplicationResult<IReadOnlyList<PostingAccountMappingDto>>> Handle(GetPostingAccountMappingsQuery q, CancellationToken ct = default) =>
        ApplicationResult<IReadOnlyList<PostingAccountMappingDto>>.Success((await _postings.GetMappingsAsync(ct)).Select(PostingAccountMappingDto.From).ToList());
}

/// <summary>An approved request no posting has used yet, with the transaction types it can authorise.</summary>
public sealed record PostableApprovalDto(Guid Id, string Reference, int Version, string ActionType, Guid FacilityId, string FacilityReference,
    decimal Amount, string Currency, string? SourceTransactionId, string? OriginalTransactionReference, DateTime? ApprovedAt,
    IReadOnlyList<FinancialTransactionType> PostableAs);

public sealed record GetPostableApprovalsQuery(Guid UserId, int Take = 100) : IRequest<ApplicationResult<IReadOnlyList<PostableApprovalDto>>>;

public class GetPostableApprovalsHandler : IRequestHandler<GetPostableApprovalsQuery, ApplicationResult<IReadOnlyList<PostableApprovalDto>>>
{
    private readonly IApprovalRepository _approvals;
    private readonly IRoleRepository _roles;

    public GetPostableApprovalsHandler(IApprovalRepository approvals, IRoleRepository roles)
    {
        _approvals = approvals;
        _roles = roles;
    }

    public async Task<ApplicationResult<IReadOnlyList<PostableApprovalDto>>> Handle(GetPostableApprovalsQuery q, CancellationToken ct = default)
    {
        if (!PostingPermissions.Has((await _roles.GetUserRolesAsync(q.UserId, ct)).Select(r => r.Name), PostingPermissions.Submit))
            return ApplicationResult<IReadOnlyList<PostableApprovalDto>>.Success([]);
        var rows = await _approvals.GetApprovedUnexecutedAsync(q.Take, ct);
        return ApplicationResult<IReadOnlyList<PostableApprovalDto>>.Success(rows
            .Select(r => new PostableApprovalDto(r.Id, r.Reference, r.Version, r.ActionType.ToString(), r.FacilityId, r.FacilityReference, r.Amount,
                r.Currency, r.SourceTransactionId, r.OriginalTransactionReference, r.ApprovedAt,
                FinancialTransactionTypes.All.Where(t => t.ApprovalActions.Contains(r.ActionType)).Select(t => t.Type).ToList()))
            .Where(a => a.PostableAs.Count > 0)
            .ToList());
    }
}
