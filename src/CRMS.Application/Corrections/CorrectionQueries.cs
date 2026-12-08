using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Corrections;

/// <summary>
/// The correction register's reads (CRMS-LR-014 §15): the list, one correction with its immutable audit and where its posting
/// stands, eligibility before anything is asked, and a facility's repayments with their corrections (PM-NET). Read-only;
/// visible to the money and control roles and Audit.
/// </summary>
public class CorrectionQueries
{
    private readonly IFinancialCorrectionRepository _corrections;
    private readonly IFinancialPostingRepository _postings;
    private readonly IApprovalRepository _approvals;
    private readonly ILoanServicingRepository _servicing;
    private readonly IRoleRepository _roles;
    private readonly ReversalEligibilityService _reversal;
    private readonly CancellationEligibilityService _cancellation;

    public CorrectionQueries(IFinancialCorrectionRepository corrections, IFinancialPostingRepository postings, IApprovalRepository approvals,
        ILoanServicingRepository servicing, IRoleRepository roles, ReversalEligibilityService reversal, CancellationEligibilityService cancellation)
    {
        _corrections = corrections;
        _postings = postings;
        _approvals = approvals;
        _servicing = servicing;
        _roles = roles;
        _reversal = reversal;
        _cancellation = cancellation;
    }

    private async Task<bool> MayViewAsync(Guid userId, CancellationToken ct) =>
        CorrectionPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), CorrectionPermissions.View);

    public async Task<ApplicationResult<IReadOnlyList<CorrectionDto>>> ListAsync(IReadOnlyCollection<CorrectionStatus>? statuses, Guid? facilityId, int take,
        Guid userId, CancellationToken ct = default)
    {
        if (!await MayViewAsync(userId, ct)) return ApplicationResult<IReadOnlyList<CorrectionDto>>.Failure("You cannot see corrections.");
        var rows = await _corrections.ListAsync(statuses, facilityId, take, ct);
        return ApplicationResult<IReadOnlyList<CorrectionDto>>.Success(rows.Select(CorrectionDto.From).ToList());
    }

    public async Task<ApplicationResult<CorrectionDetailDto>> DetailAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        if (!await MayViewAsync(userId, ct)) return ApplicationResult<CorrectionDetailDto>.Failure("That correction was not found.");
        var c = await _corrections.GetAsync(id, ct);
        if (c is null) return ApplicationResult<CorrectionDetailDto>.Failure("That correction was not found.");
        var approval = c.ApprovalRequestId is { } aid ? await _approvals.ReadRequestAsync(aid, ct) : null;
        var posting = c.PostingInstructionId is { } pid && await _postings.GetAsync(pid, ct) is { } i ? FinancialExceptionService.PostingStatus(i) : null;
        var same = c.CbsLoanId is { } loan && c.RootCbsTransactionId is { } root
            ? (await _corrections.GetForOriginalAsync(loan, root, ct)).Where(o => o.Id != c.Id).Select(CorrectionDto.From).ToList()
            : [];
        return ApplicationResult<CorrectionDetailDto>.Success(new(CorrectionDto.From(c),
            c.AuditTrail.OrderBy(a => a.Sequence).Select(a => new CorrectionAuditDto(a.Sequence, a.Action, a.PreviousValue, a.NewValue, a.Actor, a.At,
                a.CorrelationId, a.Note)).ToList(), approval?.Status.ToString(), posting, same));
    }

    public async Task<ApplicationResult<ReversalEligibility>> ReversalEligibilityAsync(ReversalQuery q, Guid userId, CancellationToken ct = default)
    {
        if (!await MayViewAsync(userId, ct)) return ApplicationResult<ReversalEligibility>.Failure("You cannot see corrections.");
        return ApplicationResult<ReversalEligibility>.Success(await _reversal.CheckAsync(q, ct));
    }

    public async Task<ApplicationResult<CancellationEligibility>> CancellationEligibilityAsync(Guid? instructionId, Guid? approvalId, Guid userId,
        CancellationToken ct = default)
    {
        if (!await MayViewAsync(userId, ct)) return ApplicationResult<CancellationEligibility>.Failure("You cannot see corrections.");
        return ApplicationResult<CancellationEligibility>.Success(await _cancellation.CheckAsync(instructionId, approvalId, ct));
    }

    /// <summary>
    /// A facility's corrected repayments (PM-NET, REV-026): each original as core banking first held it, every reversal of it as its
    /// own line linked to it, and what is left. Built from the stored correction records alone, so it can be replayed at any time.
    /// </summary>
    public async Task<IReadOnlyList<CorrectedRepaymentDto>> CorrectedRepaymentsAsync(Guid facilityId, CancellationToken ct = default)
    {
        var all = (await _corrections.GetForFacilityAsync(facilityId, ct)).Where(c => c.Kind == CorrectionKind.Reversal && c.RootCbsTransactionId is not null);
        return all.GroupBy(c => c.RootCbsTransactionId!.Value).Select(g =>
        {
            var first = g.OrderBy(c => c.RequestedAt).First();
            var lines = g.OrderBy(c => c.RequestedAt).Where(c => c.Status is not (CorrectionStatus.Rejected or CorrectionStatus.Withdrawn or CorrectionStatus.Failed))
                .Select(c => new CorrectionLineDto(c.Id, c.Reference, c.Status.ToString(), c.RequestedAmount, c.ReasonCode.ToString(), c.RequestedAt, c.ConfirmedAt,
                    c.ReplacementCbsTransactionId)).ToList();
            var reversed = g.Where(c => c.IsConfirmedReversal).Sum(c => c.RequestedAmount);
            return new CorrectedRepaymentDto(g.Key, first.OriginalReference, first.OriginalAmount, lines, reversed, first.OriginalAmount - reversed,
                first.Currency, g.Any(c => c.IsPendingReversal));
        }).OrderBy(r => r.OriginalCbsTransactionId).ToList();
    }

    public async Task<ApplicationResult<IReadOnlyList<CorrectionAuditDto>>> AuditAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        if (!CorrectionPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), CorrectionPermissions.ViewAudit))
            return ApplicationResult<IReadOnlyList<CorrectionAuditDto>>.Failure("That correction was not found.");
        var c = await _corrections.GetAsync(id, ct);
        if (c is null) return ApplicationResult<IReadOnlyList<CorrectionAuditDto>>.Failure("That correction was not found.");
        return ApplicationResult<IReadOnlyList<CorrectionAuditDto>>.Success(c.AuditTrail.OrderBy(a => a.Sequence)
            .Select(a => new CorrectionAuditDto(a.Sequence, a.Action, a.PreviousValue, a.NewValue, a.Actor, a.At, a.CorrelationId, a.Note)).ToList());
    }
}
