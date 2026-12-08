using CRMS.Application.Common;
using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Portfolio exposure, arrears and recovery reporting (CRMS-LR-017). Every call runs in its own scope, one after another, never together. The
/// rules (switch, roles, programme grants, masking, audit) are the services'; the pages only show what they allow. The signed-in user is passed
/// by id; the server reads their roles and grants itself.
/// </summary>
public partial class ApplicationService
{
    private async Task<ApiResponse<T>> PortfolioAsync<T>(string what, Func<IServiceProvider, Guid, string, Task<ApplicationResult<T>>> call)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<T>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await call(scope.ServiceProvider, user.Id, string.IsNullOrWhiteSpace(user.FullName) ? "Staff" : user.FullName);
            return r.IsSuccess ? ApiResponse<T>.Ok(r.Data!) : ApiResponse<T>.Fail(r.Error ?? $"{what} failed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Portfolio: {What} failed", what);
            return ApiResponse<T>.Fail($"{what} failed. Try again.");
        }
    }

    private Task<ApiResponse<bool>> PortfolioActAsync(string what, Func<IServiceProvider, Guid, string, Task<ApplicationResult>> call) =>
        PortfolioAsync(what, async (sp, id, name) =>
        {
            var r = await call(sp, id, name);
            return r.IsSuccess ? ApplicationResult<bool>.Success(true) : ApplicationResult<bool>.Failure(r.Error ?? $"{what} failed.");
        });

    public Task<ApiResponse<PortfolioScopeDto>> GetPortfolioScopeAsync() =>
        PortfolioAsync("Loading your portfolio access", async (sp, id, _) =>
            ApplicationResult<PortfolioScopeDto>.Success(await sp.GetRequiredService<PortfolioAccessService>().DescribeAsync(id)));

    public Task<ApiResponse<PortfolioSummaryDto>> GetPortfolioSummaryAsync(PortfolioFilterInput filter) =>
        PortfolioAsync("Loading the portfolio overview", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetSummaryAsync(id, name, filter));

    public Task<ApiResponse<PortfolioBreakdownDto>> GetPortfolioBreakdownAsync(string dimension, PortfolioFilterInput filter) =>
        PortfolioAsync("Loading the breakdown", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetBreakdownAsync(id, name, dimension, filter));

    public Task<ApiResponse<PortfolioAgeingDto>> GetPortfolioAgeingAsync(PortfolioFilterInput filter, int approachingDays) =>
        PortfolioAsync("Loading arrears ageing", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetAgeingAsync(id, name, filter, approachingDays));

    public Task<ApiResponse<PortfolioRecoveryDto>> GetPortfolioRecoveryAsync(PortfolioFilterInput filter, string dimension) =>
        PortfolioAsync("Loading recovery performance", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetRecoveryAsync(id, name, dimension, filter));

    public Task<ApiResponse<PortfolioConcentrationDto>> GetPortfolioConcentrationAsync(PortfolioFilterInput filter, int top) =>
        PortfolioAsync("Loading concentration", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetConcentrationAsync(id, name, filter, top));

    public Task<ApiResponse<PortfolioFacilityPageDto>> GetPortfolioFacilitiesAsync(PortfolioFilterInput filter, int page, int pageSize, string? sort, int? minDpd) =>
        PortfolioAsync("Loading facilities", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetFacilitiesAsync(id, name, filter, page, pageSize, sort, minDpd));

    public Task<ApiResponse<PortfolioFacilityDetailDto>> GetPortfolioFacilityAsync(Guid facilityId) =>
        PortfolioAsync("Loading the facility", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetFacilityAsync(id, name, facilityId, null));

    public Task<ApiResponse<PortfolioExceptionsDto>> GetPortfolioExceptionsAsync(PortfolioFilterInput filter) =>
        PortfolioAsync("Loading reconciliation exceptions", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetExceptionsAsync(id, name, filter));

    public Task<ApiResponse<PortfolioTrendsDto>> GetPortfolioTrendsAsync(PortfolioFilterInput filter, int months) =>
        PortfolioAsync("Loading trends", (sp, id, name) => sp.GetRequiredService<PortfolioQueryService>().GetTrendsAsync(id, name, filter, months));

    public Task<ApiResponse<List<RecoveryCaseDto>>> GetRecoveryCasesAsync(bool openOnly) =>
        PortfolioAsync("Loading recovery cases", (sp, id, name) => sp.GetRequiredService<RecoveryCaseService>().GetCasesAsync(id, name, openOnly));

    public Task<ApiResponse<RecoveryCaseDto>> GetRecoveryCaseAsync(Guid caseId) =>
        PortfolioAsync("Loading the case", (sp, id, name) => sp.GetRequiredService<RecoveryCaseService>().GetCaseAsync(id, name, caseId));

    public Task<ApiResponse<RecoveryCaseDto>> OpenRecoveryCaseAsync(Guid facilityId, RecoveryPriority priority, DateOnly? next, string? nextAction) =>
        PortfolioAsync("Opening the case", (sp, id, name) => sp.GetRequiredService<RecoveryCaseService>().OpenAsync(facilityId, priority, next, nextAction, id, name));

    public Task<ApiResponse<bool>> AssignRecoveryCaseAsync(Guid caseId, Guid officerId) =>
        PortfolioActAsync("Assigning the case", (sp, id, name) => sp.GetRequiredService<RecoveryCaseService>().AssignAsync(caseId, officerId, id, name));

    public Task<ApiResponse<bool>> LogRecoveryActionAsync(Guid caseId, string note, DateOnly? next, string? nextAction) =>
        PortfolioActAsync("Recording the action", (sp, id, name) => sp.GetRequiredService<RecoveryCaseService>().LogActionAsync(caseId, note, next, nextAction, id, name));

    public Task<ApiResponse<bool>> EscalateRecoveryCaseAsync(Guid caseId, string reason) =>
        PortfolioActAsync("Escalating the case", (sp, id, name) => sp.GetRequiredService<RecoveryCaseService>().EscalateAsync(caseId, reason, id, name));

    public Task<ApiResponse<bool>> CloseRecoveryCaseAsync(Guid caseId, string reference, string note) =>
        PortfolioActAsync("Closing the case", (sp, id, name) => sp.GetRequiredService<RecoveryCaseService>().CloseAsync(caseId, reference, note, id, name));

    public Task<ApiResponse<List<PortfolioSnapshotDto>>> GetPortfolioSnapshotsAsync() =>
        PortfolioAsync("Loading snapshots", (sp, id, _) => sp.GetRequiredService<PortfolioSnapshotService>().GetSnapshotsAsync(id, 60));

    public Task<ApiResponse<PortfolioSnapshotDto>> TakePortfolioSnapshotAsync(DateOnly? asOf) =>
        PortfolioAsync("Taking the snapshot", (sp, id, name) => sp.GetRequiredService<PortfolioSnapshotService>().BuildAsync(asOf, PortfolioSnapshotTrigger.Manual, id, name));

    public Task<ApiResponse<PortfolioSnapshotDto>> RestatePortfolioAsync(DateOnly asOf, string reason) =>
        PortfolioAsync("Restating", (sp, id, name) => sp.GetRequiredService<PortfolioSnapshotService>().RestateAsync(asOf, reason, id, name));

    public Task<ApiResponse<PortfolioReplayDto>> ReplayPortfolioSnapshotAsync(Guid snapshotId) =>
        PortfolioAsync("Checking the replay", (sp, id, name) => sp.GetRequiredService<PortfolioSnapshotService>().ReplayAsync(snapshotId, id, name));

    public Task<ApiResponse<PortfolioExportDto>> RequestPortfolioExportAsync(PortfolioExportKind kind, PortfolioExportFormat format, PortfolioFilterInput filter) =>
        PortfolioAsync("Asking for the export", (sp, id, name) => sp.GetRequiredService<PortfolioExportService>().RequestAsync(kind, format, filter, id, name));

    public Task<ApiResponse<List<PortfolioExportDto>>> GetMyPortfolioExportsAsync() =>
        PortfolioAsync("Loading your exports", (sp, id, _) => sp.GetRequiredService<PortfolioExportService>().GetMyExportsAsync(id));

    public Task<ApiResponse<List<PortfolioAccessGrantDto>>> GetPortfolioGrantsAsync() =>
        PortfolioAsync("Loading programme grants", (sp, id, _) => sp.GetRequiredService<PortfolioAccessService>().GetGrantsAsync(id));

    public Task<ApiResponse<bool>> GrantPortfolioProgrammeAsync(Guid granteeId, string granteeName, string programme, string reason) =>
        PortfolioActAsync("Granting the programme", (sp, id, name) => sp.GetRequiredService<PortfolioAccessService>().GrantAsync(granteeId, granteeName, programme, reason, id, name));

    public Task<ApiResponse<bool>> RevokePortfolioGrantAsync(Guid grantId) =>
        PortfolioActAsync("Taking the grant away", (sp, id, name) => sp.GetRequiredService<PortfolioAccessService>().RevokeAsync(grantId, id, name));

    public Task<ApiResponse<List<PortfolioAuditDto>>> GetPortfolioAuditAsync(string? report) =>
        PortfolioAsync("Loading the reporting audit", (sp, id, _) => sp.GetRequiredService<PortfolioAccessService>().GetAuditAsync(id, report, 300));

    public Task<ApiResponse<List<PortfolioAttributeDto>>> GetPortfolioAttributesAsync() =>
        PortfolioAsync("Loading portal attributes", (sp, id, _) => sp.GetRequiredService<PortfolioFeedService>().GetAsync(id, null));

    /// <summary>The signed-in user's id, for signing their own export download links.</summary>
    public Guid? CurrentPortfolioUserId => _sp.GetService<AuthService>()?.CurrentUser?.Id;
}
