using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Portfolio;

/// <summary>
/// Recovery cases (CRMS-LR-017 Module G): who is working an overdue borrower, what was done and what comes next, with ageing and
/// escalation. A case moves no money and changes no balance. Risk managers and programme managers open, assign, escalate and close; a
/// recovery officer sees and works only the cases assigned to them (PORT-029). Every change is audited.
/// </summary>
public class RecoveryCaseService
{
    private readonly IPortfolioRepository _repo;
    private readonly PortfolioAccessService _access;
    private readonly IUserRepository _users;
    private readonly IRoleRepository _roles;

    public RecoveryCaseService(IPortfolioRepository repo, PortfolioAccessService access, IUserRepository users, IRoleRepository roles)
    {
        _repo = repo;
        _access = access;
        _users = users;
        _roles = roles;
    }

    public async Task<ApplicationResult<List<RecoveryCaseDto>>> GetCasesAsync(Guid userId, string userName, bool openOnly, CancellationToken ct = default)
    {
        var (scope, error) = await _access.ForReadAsync(userId, userName, "Cases", PortfolioFilterInput.None, ct);
        if (scope is null) return ApplicationResult<List<RecoveryCaseDto>>.Failure(error!);
        var cases = await _repo.GetCasesAsync(openOnly, scope.CasesOwnOnly ? userId : null, PortfolioAccessService.Allowed(scope), 500, ct);
        var dpd = await CurrentDpdAsync(cases.Select(c => c.FacilityId).ToList(), ct);
        await _access.AuditAsync("Cases", PortfolioAuditAction.Viewed, userId, userName, new { openOnly }, null, "Shown", rows: cases.Count, ct: ct);
        return ApplicationResult<List<RecoveryCaseDto>>.Success(cases.Select(c => ToDto(c, dpd.GetValueOrDefault(c.FacilityId), _access.UtcNow, false)).ToList());
    }

    public async Task<ApplicationResult<RecoveryCaseDto>> GetCaseAsync(Guid userId, string userName, Guid caseId, CancellationToken ct = default)
    {
        var (scope, error) = await _access.ForReadAsync(userId, userName, "Case", PortfolioFilterInput.None, ct);
        if (scope is null) return ApplicationResult<RecoveryCaseDto>.Failure(error!);
        var c = await _repo.GetCaseAsync(caseId, ct);
        if (c is null || !Visible(scope, c))
        {
            if (c is not null) await _access.DenyAsync("Case", userId, userName, new { caseId }, "Case outside the reader's scope.", ct);
            return ApplicationResult<RecoveryCaseDto>.Failure("Recovery case not found.");
        }
        var dpd = await CurrentDpdAsync([c.FacilityId], ct);
        return ApplicationResult<RecoveryCaseDto>.Success(ToDto(c, dpd.GetValueOrDefault(c.FacilityId), _access.UtcNow));
    }

    private static bool Visible(PortfolioScope scope, RecoveryCase c) =>
        scope.Allows(c.Programme) && (!scope.CasesOwnOnly || c.AssignedOfficerUserId == scope.UserId);

    /// <summary>Opens a case on a facility in the current snapshot. A facility has at most one open case.</summary>
    public async Task<ApplicationResult<RecoveryCaseDto>> OpenAsync(Guid facilityId, RecoveryPriority priority, DateOnly? nextActionDate, string? nextAction,
        Guid userId, string userName, CancellationToken ct = default)
    {
        var (scope, error) = await _access.ForReadAsync(userId, userName, "Cases", PortfolioFilterInput.None, ct);
        if (scope is null) return ApplicationResult<RecoveryCaseDto>.Failure(error!);
        if (!scope.CanManageCases) return ApplicationResult<RecoveryCaseDto>.Failure("Only a risk manager or programme manager opens recovery cases.");
        var snapshot = await _repo.GetCurrentSnapshotAsync(null, ct);
        var row = snapshot is null ? null
            : (await _repo.GetRiskRowsAsync(snapshot.Id, PortfolioRowFilter.All with { FacilityId = facilityId }, ct)).FirstOrDefault();
        if (row is null) return ApplicationResult<RecoveryCaseDto>.Failure("That facility is not in the current portfolio snapshot.");
        if (!scope.Allows(row.Programme)) return ApplicationResult<RecoveryCaseDto>.Failure(PortfolioAccess.ProgrammeNotAllowed);
        if (await _repo.GetOpenCaseForFacilityAsync(facilityId, ct) is not null)
            return ApplicationResult<RecoveryCaseDto>.Failure("This facility already has an open recovery case.");
        var opened = RecoveryCase.Open(facilityId, row.FacilityReference, row.Programme, row.BorrowerPartyId, row.BorrowerName, priority, row.DaysPastDue,
            nextActionDate, nextAction, userId, userName, _access.UtcNow);
        if (opened.IsFailure) return ApplicationResult<RecoveryCaseDto>.Failure(opened.Error);
        await _repo.AddCaseAsync(opened.Value, ct);
        if (!await _repo.TrySaveAsync(ct))
            return ApplicationResult<RecoveryCaseDto>.Failure("This facility already has an open recovery case.");
        await Audit(opened.Value, "Opened", userId, userName, ct);
        return ApplicationResult<RecoveryCaseDto>.Success(ToDto(opened.Value, row.DaysPastDue, _access.UtcNow));
    }

    public Task<ApplicationResult> AssignAsync(Guid caseId, Guid officerId, Guid userId, string userName, CancellationToken ct = default) =>
        ChangeAsync(caseId, userId, userName, true, "Assigned", async c =>
        {
            var officer = await _users.GetByIdAsync(officerId, ct);
            if (officer is null) return Domain.Common.Result.Failure("Officer not found.");
            var roles = (await _roles.GetUserRolesAsync(officerId, ct)).Select(r => r.Name).ToList();
            var grants = await _repo.GetActiveGrantsAsync(officerId, ct);
            var theirs = PortfolioAccess.Resolve(officerId, roles, grants.Select(g => g.Programme));
            if (!theirs.CanWorkCases || !theirs.Allows(c.Programme))
                return Domain.Common.Result.Failure("That person cannot work recovery cases in this programme. Give them the role and the programme first.");
            return c.Assign(officerId, officer.FullName, userId, userName, _access.UtcNow);
        }, ct);

    public Task<ApplicationResult> LogActionAsync(Guid caseId, string note, DateOnly? nextActionDate, string? nextAction, Guid userId, string userName,
        CancellationToken ct = default) =>
        ChangeAsync(caseId, userId, userName, false, "Action logged", c => Task.FromResult(c.LogAction(note, nextActionDate, nextAction, userId, userName, _access.UtcNow)), ct);

    public Task<ApplicationResult> EscalateAsync(Guid caseId, string reason, Guid userId, string userName, CancellationToken ct = default) =>
        ChangeAsync(caseId, userId, userName, false, "Escalated", c => Task.FromResult(c.Escalate(reason, userId, userName, _access.UtcNow)), ct);

    public Task<ApplicationResult> CloseAsync(Guid caseId, string closureReference, string note, Guid userId, string userName, CancellationToken ct = default) =>
        ChangeAsync(caseId, userId, userName, true, "Closed", c => Task.FromResult(c.Close(closureReference, note, userId, userName, _access.UtcNow)), ct);

    private async Task<ApplicationResult> ChangeAsync(Guid caseId, Guid userId, string userName, bool managersOnly, string what,
        Func<RecoveryCase, Task<Domain.Common.Result>> change, CancellationToken ct)
    {
        var (scope, error) = await _access.ForReadAsync(userId, userName, "Cases", PortfolioFilterInput.None, ct);
        if (scope is null) return ApplicationResult.Failure(error!);
        if (managersOnly ? !scope.CanManageCases : !scope.CanWorkCases)
            return ApplicationResult.Failure(managersOnly ? "Only a risk manager or programme manager can do that." : "You cannot work recovery cases.");
        var c = await _repo.GetCaseAsync(caseId, ct);
        if (c is null || !Visible(scope, c))
            return ApplicationResult.Failure("Recovery case not found.");
        var r = await change(c);
        if (r.IsFailure) return ApplicationResult.Failure(r.Error);
        if (!await _repo.TrySaveAsync(ct))
            return ApplicationResult.Failure("Someone changed this case at the same moment. Reload and try again.");
        await Audit(c, what, userId, userName, ct);
        return ApplicationResult.Success();
    }

    private Task Audit(RecoveryCase c, string what, Guid userId, string userName, CancellationToken ct) =>
        _access.AuditAsync(c.CaseReference, PortfolioAuditAction.CaseChanged, userId, userName, new { c.FacilityReference }, null, what,
            $"{c.CaseStatus}, priority {c.RecoveryPriority}", ct: ct);

    private async Task<Dictionary<Guid, int?>> CurrentDpdAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct)
    {
        var snapshot = await _repo.GetCurrentSnapshotAsync(null, ct);
        if (snapshot is null || facilityIds.Count == 0) return [];
        var result = new Dictionary<Guid, int?>();
        foreach (var id in facilityIds.Distinct())
        {
            var row = (await _repo.GetRiskRowsAsync(snapshot.Id, PortfolioRowFilter.All with { FacilityId = id }, ct)).FirstOrDefault();
            result[id] = row?.DaysPastDue;
        }
        return result;
    }

    public static RecoveryCaseDto ToDto(RecoveryCase c, int? dpdNow, DateTime now, bool withActions = true) => new(c.Id, c.CaseReference, c.FacilityId,
        c.FacilityReference, c.Programme, c.BorrowerName, c.BorrowerId, c.CaseStatus.ToString(), c.RecoveryPriority.ToString(), c.AssignedOfficer,
        c.AssignedOfficerUserId, c.OpenedAt, c.OpenedBy, c.LastActionAt, c.NextActionDate, c.NextAction,
        (int)Math.Max(0, ((c.ClosedAt ?? now) - c.OpenedAt).TotalDays), c.DaysPastDueAtOpening, dpdNow, c.EscalationReason, c.ClosureReference,
        withActions ? c.Actions.OrderBy(a => a.Sequence).Select(a => new RecoveryCaseActionDto(a.Sequence, a.ActionType.ToString(), a.Note, a.NextActionDate,
            a.Actor, a.At)).ToList() : []);
}
