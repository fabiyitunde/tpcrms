using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>What the schedule panel on the Repayments tab shows (CRMS-LR-004).</summary>
public record SchedulePanelDto(
    bool Enabled,
    IReadOnlyList<ScheduleVersionSummaryDto> Versions,
    ScheduleVersionDetailDto? Active,
    IReadOnlyList<ScheduleAmendmentDto> Amendments);

/// <summary>
/// Schedule versions and two-person schedule changes on the Repayments tab (CRMS-LR-004). Each call runs in its
/// own scope and the calls are made one after another, never together. The rules (switch, roles, maker-checker)
/// are the handlers'; the page only shows what they allow.
/// </summary>
public partial class ApplicationService
{
    public async Task<SchedulePanelDto?> GetSchedulePanelAsync(Guid facilityId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var sp = scope.ServiceProvider;
            var facility = await sp.GetRequiredService<CRMS.Domain.Interfaces.ICreditFacilityRepository>().GetByIdAsync(facilityId);
            if (facility is null)
                return null;
            var on = await sp.GetRequiredService<IFinancialSwitches>()
                .IsOnAsync(FinancialSwitchNames.ScheduleVersionsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode);
            if (!on)
                return new SchedulePanelDto(false, [], null, []);
            var versions = (await sp.GetRequiredService<GetScheduleVersionsHandler>().Handle(new GetScheduleVersionsQuery(facilityId))).Data ?? [];
            var active = await sp.GetRequiredService<GetActiveScheduleVersionHandler>().Handle(new GetActiveScheduleVersionQuery(facilityId));
            var amendments = (await sp.GetRequiredService<GetScheduleAmendmentsHandler>().Handle(new GetScheduleAmendmentsQuery(facilityId))).Data ?? [];
            return new SchedulePanelDto(true, versions, active.IsSuccess ? active.Data : null, amendments);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the schedule versions of facility {FacilityId}", facilityId);
            return null;
        }
    }

    public async Task<ScheduleVersionDetailDto?> GetScheduleVersionAsync(Guid facilityId, Guid versionId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<GetScheduleVersionHandler>().Handle(new GetScheduleVersionQuery(versionId, facilityId));
            return r.IsSuccess ? r.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading schedule version {VersionId}", versionId);
            return null;
        }
    }

    public Task<ApiResponse> CaptureScheduleVersionAsync(Guid facilityId) => Run("Reading the schedule from core banking", async (sp, user) =>
    {
        var r = await sp.GetRequiredService<CaptureScheduleVersionHandler>().Handle(new CaptureScheduleVersionCommand(facilityId, user.Id, user.FullName));
        return r.IsSuccess
            ? ApiResponse.Ok($"Core banking's schedule is version {r.Data!.VersionNumber} ({r.Data.Status}).")
            : ApiResponse.Fail(r.Error ?? "The schedule could not be read.");
    });

    public Task<ApiResponse> RequestScheduleChangeAsync(Guid facilityId, ScheduleAmendmentKind kind, ScheduleAmendmentTerms terms, string reason,
        string approvalReference) => Run("Asking for the schedule change", async (sp, user) =>
    {
        var r = await sp.GetRequiredService<RequestScheduleAmendmentHandler>().Handle(
            new RequestScheduleAmendmentCommand(facilityId, kind, terms, reason, approvalReference, user.Id, user.FullName));
        return r.IsSuccess
            ? ApiResponse.Ok($"Schedule change {r.Data!.Reference} is waiting for a second person to approve it.")
            : ApiResponse.Fail(r.Error ?? "The request was not made.");
    });

    public Task<ApiResponse> ApproveScheduleChangeAsync(Guid requestId, int rowVersion, string? note) => Run("Approving the schedule change", async (sp, user) =>
    {
        var r = await sp.GetRequiredService<ApproveScheduleAmendmentHandler>().Handle(
            new ApproveScheduleAmendmentCommand(requestId, user.Id, user.FullName, note, rowVersion));
        return r.IsSuccess ? ApiResponse.Ok("Approved, and core banking's new schedule is recorded.") : ApiResponse.Fail(r.Error ?? "Not approved.");
    });

    public Task<ApiResponse> RejectScheduleChangeAsync(Guid requestId, int rowVersion, string reason) => Run("Rejecting the schedule change", async (sp, user) =>
    {
        var r = await sp.GetRequiredService<RejectScheduleAmendmentHandler>().Handle(
            new RejectScheduleAmendmentCommand(requestId, user.Id, user.FullName, reason, rowVersion));
        return r.IsSuccess ? ApiResponse.Ok("Rejected. The schedule is unchanged.") : ApiResponse.Fail(r.Error ?? "Not rejected.");
    });

    public Task<ApiResponse> WithdrawScheduleChangeAsync(Guid requestId) => Run("Withdrawing the schedule change", async (sp, user) =>
    {
        var r = await sp.GetRequiredService<WithdrawScheduleAmendmentHandler>().Handle(new WithdrawScheduleAmendmentCommand(requestId, user.Id, user.FullName));
        return r.IsSuccess ? ApiResponse.Ok("Withdrawn.") : ApiResponse.Fail(r.Error ?? "Not withdrawn.");
    });

    public Task<ApiResponse> RetryScheduleChangeAsync(Guid requestId) => Run("Finishing the schedule change", async (sp, user) =>
    {
        var r = await sp.GetRequiredService<RetryScheduleAmendmentHandler>().Handle(new RetryScheduleAmendmentCommand(requestId, user.Id, user.FullName));
        return r.IsSuccess ? ApiResponse.Ok("Core banking finished the change and the new schedule is recorded.") : ApiResponse.Fail(r.Error ?? "Not finished.");
    });

    private async Task<ApiResponse> Run(string what, Func<IServiceProvider, UserInfo, Task<ApiResponse>> action)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            return await action(scope.ServiceProvider, user);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error: {What}", what);
            return ApiResponse.Fail($"{what} failed. Nothing further was changed.");
        }
    }
}
