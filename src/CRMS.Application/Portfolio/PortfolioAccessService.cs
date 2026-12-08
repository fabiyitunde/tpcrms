using System.Text.Json;
using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Portfolio;

/// <summary>
/// Who may see what in portfolio reporting (CRMS-LR-017 §16): each call resolves the person's roles from the database and their active
/// programme grants, never from what a page says. Also the reporting audit (PORT-030): every refusal is written down with what was asked.
/// Everything here is inert while the "Portfolio financial reporting" switch is off.
/// </summary>
public class PortfolioAccessService
{
    public const string NotEnabled = "Portfolio reporting is not switched on.";

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private readonly IPortfolioRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public PortfolioAccessService(IPortfolioRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;
    public DateOnly BankToday => CreditFacility.BankDate(UtcNow);

    public Task<bool> EnabledAsync(CancellationToken ct = default) =>
        _switches.SwitchedOnAsync(FinancialSwitchNames.PortfolioFinancialReportingEnabled, ct);

    public async Task<PortfolioScope> ScopeAsync(Guid userId, CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
            return PortfolioScope.None(userId);
        var roles = (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();
        var grants = await _repo.GetActiveGrantsAsync(userId, ct);
        return PortfolioAccess.Resolve(userId, roles, grants.Select(g => g.Programme));
    }

    public async Task<PortfolioScopeDto> DescribeAsync(Guid userId, CancellationToken ct = default)
    {
        var enabled = await EnabledAsync(ct);
        var s = await ScopeAsync(userId, ct);
        return new PortfolioScopeDto(enabled, s.CanView, s.AllProgrammes, s.Programmes.Order().ToList(), s.CanExport, s.Unmasked, s.CanManageSnapshots,
            s.CanRestate, s.CanManageCases, s.CanWorkCases, s.CanManageGrants);
    }

    /// <summary>
    /// The scope for a read with these filters, or why it is refused: switched off, no portfolio access, or a programme outside the
    /// person's grants (PORT-025). A refusal is audited.
    /// </summary>
    public async Task<(PortfolioScope? Scope, string? Error)> ForReadAsync(Guid userId, string userName, string report, PortfolioFilterInput filter,
        CancellationToken ct = default)
    {
        if (!await EnabledAsync(ct))
            return (null, NotEnabled);
        var scope = await ScopeAsync(userId, ct);
        if (!scope.CanView)
        {
            await DenyAsync(report, userId, userName, filter, PortfolioAccess.NotAllowed, ct);
            return (null, PortfolioAccess.NotAllowed);
        }
        if (!string.IsNullOrWhiteSpace(filter.Programme) && !scope.Allows(filter.Programme))
        {
            await DenyAsync(report, userId, userName, filter, PortfolioAccess.ProgrammeNotAllowed, ct);
            return (null, PortfolioAccess.ProgrammeNotAllowed);
        }
        return (scope, null);
    }

    /// <summary>The programmes a read is limited to: null for every programme.</summary>
    public static IReadOnlyCollection<string>? Allowed(PortfolioScope scope) => scope.AllProgrammes ? null : scope.Programmes.ToList();

    public async Task DenyAsync(string report, Guid userId, string userName, object? filter, string reason, CancellationToken ct = default)
    {
        await _repo.AddAuditAsync(PortfolioReportingAudit.Record(report, PortfolioAuditAction.AccessDenied, userId == Guid.Empty ? null : userId, userName,
            UtcNow, Filters(filter), null, "Denied", reason), ct);
        await _repo.TrySaveAsync(ct);
    }

    public async Task AuditAsync(string report, PortfolioAuditAction action, Guid? userId, string userName, object? filter, string? snapshotReference,
        string outcome, string? detail = null, int? rows = null, string? sha = null, CancellationToken ct = default)
    {
        await _repo.AddAuditAsync(PortfolioReportingAudit.Record(report, action, userId, userName, UtcNow, Filters(filter), snapshotReference, outcome,
            detail, rows, sha), ct);
        await _repo.TrySaveAsync(ct);
    }

    public static string? Filters(object? filter) => filter is null ? null : JsonSerializer.Serialize(filter, filter.GetType(), Json);

    // ── Programme grants (Portfolio > Access) ─────────────────────────────────────────────────

    public async Task<ApplicationResult<List<PortfolioAccessGrantDto>>> GetGrantsAsync(Guid userId, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(userId, ct);
        if (!scope.CanManageGrants)
            return ApplicationResult<List<PortfolioAccessGrantDto>>.Failure("Only a system administrator or risk manager manages portfolio access.");
        var grants = await _repo.GetGrantsAsync(false, ct);
        return ApplicationResult<List<PortfolioAccessGrantDto>>.Success(grants.Select(g => new PortfolioAccessGrantDto(g.Id, g.UserId, g.UserName, g.Programme,
            g.Reason, g.GrantedBy, g.GrantedAt, g.IsActive, g.RevokedBy, g.RevokedAt)).ToList());
    }

    public async Task<ApplicationResult> GrantAsync(Guid granteeId, string granteeName, string programme, string reason, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var scope = await ScopeAsync(userId, ct);
        if (!scope.CanManageGrants)
            return ApplicationResult.Failure("Only a system administrator or risk manager manages portfolio access.");
        var granteeRoles = (await _roles.GetUserRolesAsync(granteeId, ct)).Select(r => r.Name).ToList();
        if (!granteeRoles.Any(r => PortfolioAccess.ProgrammeScopedRoles.Contains(r)))
            return ApplicationResult.Failure("Give the person the Programme Manager or Recovery Officer role first; a programme grant only scopes those roles.");
        var grant = PortfolioAccessGrant.Grant(granteeId, granteeName, programme, reason, userId, userName, UtcNow);
        if (grant.IsFailure)
            return ApplicationResult.Failure(grant.Error);
        if ((await _repo.GetActiveGrantsAsync(granteeId, ct)).Any(g => g.Programme == grant.Value.Programme))
            return ApplicationResult.Failure("That person already holds this programme.");
        await _repo.AddGrantAsync(grant.Value, ct);
        if (!await _repo.TrySaveAsync(ct))
            return ApplicationResult.Failure("That person already holds this programme.");
        await AuditAsync("Access", PortfolioAuditAction.GrantChanged, userId, userName, new { granteeId, grant.Value.Programme }, null, "Granted", reason, ct: ct);
        return ApplicationResult.Success();
    }

    public async Task<ApplicationResult> RevokeAsync(Guid grantId, Guid userId, string userName, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(userId, ct);
        if (!scope.CanManageGrants)
            return ApplicationResult.Failure("Only a system administrator or risk manager manages portfolio access.");
        var grant = await _repo.GetGrantAsync(grantId, ct);
        if (grant is null)
            return ApplicationResult.Failure("Grant not found.");
        var r = grant.Revoke(userId, userName, UtcNow);
        if (r.IsFailure)
            return ApplicationResult.Failure(r.Error);
        if (!await _repo.TrySaveAsync(ct))
            return ApplicationResult.Failure("Someone changed this grant at the same moment. Reload and try again.");
        await AuditAsync("Access", PortfolioAuditAction.GrantChanged, userId, userName, new { grant.UserId, grant.Programme }, null, "Revoked", ct: ct);
        return ApplicationResult.Success();
    }

    public async Task<ApplicationResult<List<PortfolioAuditDto>>> GetAuditAsync(Guid userId, string? report, int take, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(userId, ct);
        if (!scope.CanView || !(scope.AllProgrammes || scope.CanManageGrants))
            return ApplicationResult<List<PortfolioAuditDto>>.Failure(PortfolioAccess.NotAllowed);
        var rows = await _repo.GetAuditAsync(report, null, Math.Clamp(take, 1, 1000), ct);
        return ApplicationResult<List<PortfolioAuditDto>>.Success(rows.Select(a => new PortfolioAuditDto(a.Timestamp, a.Action.ToString(), a.ReportReference,
            a.Actor, a.Outcome, a.Filters, a.SnapshotReference, a.RowCount, a.FileSha256, a.Detail)).ToList());
    }
}

/// <summary>
/// Whether a facility's opening position, brought in from a loan core banking already held, is certified (CRMS-LR-015). Portfolio
/// reporting holds an uncertified historical loan out of every total (PORT-018) and counts a certified one from its opening (PORT-017).
/// </summary>
public interface IPortfolioOpeningCertification
{
    Task<Dictionary<Guid, PortfolioOpeningStatus>> GetAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default);
}

/// <summary>
/// Until historical onboarding (LR-015) records its certification, every facility linked to a loan core banking already held is
/// uncertified and held out; facilities the CRMS booked itself are not historical. LR-015 replaces this registration with its own.
/// </summary>
public class LinkedLoanOpeningCertification : IPortfolioOpeningCertification
{
    private readonly IPortfolioRepository _repo;

    public LinkedLoanOpeningCertification(IPortfolioRepository repo) => _repo = repo;

    public async Task<Dictionary<Guid, PortfolioOpeningStatus>> GetAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default)
    {
        var linked = await _repo.GetLinkedFacilityIdsAsync(facilityIds, ct);
        return facilityIds.ToDictionary(id => id, id => linked.Contains(id) ? PortfolioOpeningStatus.Uncertified : PortfolioOpeningStatus.NotHistorical);
    }
}
