using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Cash;

/// <summary>What the staff screens show: the route's state, the statement imports, the match queue and the suspense queue.</summary>
public sealed record CashOverviewDto(bool RouteSwitchOn, bool RouteSettingOn, bool PostingSwitchOn, IReadOnlyList<CashCollectionAccountDto> Accounts,
    IReadOnlyList<CashStatementImportDto> Imports, IReadOnlyList<CashReconciliationRunDto> Runs);

/// <summary>One import with its lines.</summary>
public sealed record CashImportDetailDto(CashStatementImportDto Import, IReadOnlyList<CashLineDto> Lines);

/// <summary>
/// The read side of the cash work (CRMS-LR-010). Everyone with a cash viewing role sees the same thing; payers' accounts are
/// masked everywhere (CS-SEC). Stages are worked out from the receipt and its posting, never stored twice (CS-STATUS).
/// </summary>
public class CashQueryService
{
    private readonly ICashRepaymentRepository _cash;
    private readonly IFinancialPostingRepository _postings;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly IRoleRepository _roles;

    public CashQueryService(ICashRepaymentRepository cash, IFinancialPostingRepository postings, IFinancialSwitches switches, IServicingPolicy policy,
        IRoleRepository roles)
    {
        _cash = cash;
        _postings = postings;
        _switches = switches;
        _policy = policy;
        _roles = roles;
    }

    private async Task<bool> MayAsync(Guid userId, string[] allowed, CancellationToken ct) =>
        userId != Guid.Empty && CashPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), allowed);

    private const string NotAllowed = "You cannot see cash repayments.";

    public async Task<ApplicationResult<CashOverviewDto>> OverviewAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.View, ct)) return ApplicationResult<CashOverviewDto>.Failure(NotAllowed);
        var routeSwitch = await _switches.IsOnAsync(FinancialSwitchNames.CashCollectionAccountRoute, null, null, ct);
        var setting = string.Equals(await _policy.GetAsync<string>(ServicingPolicyKeys.CollectionAccountRoute, ct), "On", StringComparison.OrdinalIgnoreCase);
        var posting = await _switches.IsOnAsync(FinancialSwitchNames.CashRepaymentPostingEnabled, null, null, ct);
        return ApplicationResult<CashOverviewDto>.Success(new CashOverviewDto(routeSwitch, setting, posting,
            (await _cash.GetAccountsAsync(ct)).Select(CashCollectionAccountDto.From).ToList(),
            (await _cash.GetImportsAsync(100, ct)).Select(i => CashStatementImportDto.From(i)).ToList(),
            (await _cash.GetRunsAsync(20, ct)).Select(CashReconciliationRunDto.From).ToList()));
    }

    public async Task<ApplicationResult<CashImportDetailDto>> ImportAsync(Guid importId, Guid userId, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.View, ct)) return ApplicationResult<CashImportDetailDto>.Failure(NotAllowed);
        var import = await _cash.GetImportAsync(importId, ct);
        if (import is null) return ApplicationResult<CashImportDetailDto>.Failure("There is no import with that id.");
        var lines = await _cash.GetLinesOfImportAsync(importId, ct);
        return ApplicationResult<CashImportDetailDto>.Success(new CashImportDetailDto(CashStatementImportDto.From(import), await ToDtosAsync(lines, ct)));
    }

    /// <summary>The match queue: receipts matched and waiting on their reservation, two people or their posting, and the
    /// suspense money that still has to be identified (a manual match by IC maker and IC checker).</summary>
    public async Task<ApplicationResult<CashMatchQueueDto>> MatchQueueAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.View, ct)) return ApplicationResult<CashMatchQueueDto>.Failure(NotAllowed);
        var lines = await _cash.GetLinesByStatusAsync(
            [CashLineStatus.Received, CashLineStatus.Matched, CashLineStatus.AwaitingApproval, CashLineStatus.ReservedForMixed], 500, ct);
        var toIdentify = (await _cash.GetSuspenseItemsAsync(openOnly: true, 500, ct)).Where(s => s.NeedsIdentification).ToList();
        return ApplicationResult<CashMatchQueueDto>.Success(new CashMatchQueueDto(await ToDtosAsync(lines, ct),
            toIdentify.Select(s => CashSuspenseItemDto.From(s)).ToList()));
    }

    public async Task<ApplicationResult<IReadOnlyList<CashSuspenseItemDto>>> SuspenseAsync(bool openOnly, Guid userId, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.View, ct)) return ApplicationResult<IReadOnlyList<CashSuspenseItemDto>>.Failure(NotAllowed);
        var items = new List<CashSuspenseItemDto>();
        foreach (var s in await _cash.GetSuspenseItemsAsync(openOnly, 500, ct))
            items.Add(CashSuspenseItemDto.From(await _cash.GetSuspenseAsync(s.Id, ct) ?? s));
        return ApplicationResult<IReadOnlyList<CashSuspenseItemDto>>.Success(items);
    }

    public async Task<ApplicationResult<CashLineDetailDto>> LineAsync(Guid lineId, Guid userId, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.View, ct)) return ApplicationResult<CashLineDetailDto>.Failure(NotAllowed);
        var line = await _cash.GetLineAsync(lineId, ct);
        if (line is null) return ApplicationResult<CashLineDetailDto>.Failure("There is no receipt with that id.");
        var suspense = await _cash.GetSuspenseOfLineAsync(lineId, ct);
        var audit = new List<CashAuditDto>();
        foreach (var id in new[] { line.Id }.Concat(suspense.Select(s => s.Id)))
            audit.AddRange((await _cash.GetAuditAsync(id, ct)).Select(a => new CashAuditDto(a.EntityType, a.EntityId, a.Action, a.OldValue, a.NewValue,
                a.Actor, a.At, a.CorrelationId)));
        return ApplicationResult<CashLineDetailDto>.Success(new CashLineDetailDto((await ToDtosAsync([line], ct))[0],
            suspense.Select(s => CashSuspenseItemDto.From(s)).ToList(), audit.OrderBy(a => a.At).ToList()));
    }

    /// <summary>The collection-account receipts of one loan, for the loan's Repayments tab (cash and grain stay separate sources).</summary>
    public async Task<ApplicationResult<IReadOnlyList<CashLineDto>>> FacilityReceiptsAsync(Guid facilityId, Guid userId, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.View, ct)) return ApplicationResult<IReadOnlyList<CashLineDto>>.Failure(NotAllowed);
        return ApplicationResult<IReadOnlyList<CashLineDto>>.Success(await ToDtosAsync(await _cash.GetLinesOfFacilityAsync(facilityId, ct), ct));
    }

    public async Task<IReadOnlyList<CashLineDto>> ToDtosAsync(IReadOnlyList<CashStatementLine> lines, CancellationToken ct)
    {
        var list = new List<CashLineDto>(lines.Count);
        foreach (var l in lines)
        {
            PostingStatus? posting = l.PostingInstructionId is { } pid ? (await _postings.GetAsync(pid, ct))?.Status : null;
            list.Add(CashLineDto.From(l, posting));
        }
        return list;
    }
}
