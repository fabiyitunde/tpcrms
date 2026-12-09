using CRMS.Application.Grain;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>What the grain intake queue shows: the allocations and whether grain repayments are on.</summary>
public sealed record GrainIntakeView(bool GrainOn, IReadOnlyList<GrainAllocationRowDto> Allocations);

/// <summary>
/// Grain allocations from the RH-SHF portal (CRMS-LR-007): the intake queue and an allocation's page. Every call runs in
/// its own scope, one after another, never together. The rules (switch, roles, two people) are the handlers'; the pages
/// only show what they allow. The signed-in user is passed by id; the server reads their roles itself.
/// </summary>
public partial class ApplicationService
{
    public async Task<ApiResponse<GrainIntakeView>> GetGrainIntakeQueueAsync(IReadOnlyCollection<GrainAllocationStatus>? statuses, string? search)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<GrainIntakeView>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var sp = scope.ServiceProvider;
            var on = await sp.GetRequiredService<IFinancialSwitches>().IsOnOrShadowAsync(FinancialSwitchNames.GrainRepaymentPostingEnabled, SwitchProgrammes.Rhshf);
            var queue = await sp.GetRequiredService<GetGrainIntakeQueueHandler>().Handle(new GetGrainIntakeQueueQuery(user.Id, statuses, search));
            return queue.IsSuccess
                ? ApiResponse<GrainIntakeView>.Ok(new GrainIntakeView(on, queue.Data!))
                : ApiResponse<GrainIntakeView>.Fail(queue.Error ?? "The grain allocations could not be loaded.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the grain intake queue");
            return ApiResponse<GrainIntakeView>.Fail("The grain allocations could not be loaded.");
        }
    }

    public async Task<ApiResponse<GrainAllocationDetailDto>> GetGrainAllocationAsync(Guid id)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<GrainAllocationDetailDto>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<GetGrainAllocationDetailHandler>().Handle(new GetGrainAllocationDetailQuery(id, user.Id));
            return r.IsSuccess ? ApiResponse<GrainAllocationDetailDto>.Ok(r.Data!) : ApiResponse<GrainAllocationDetailDto>.Fail(r.Error ?? "Not found.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading grain allocation {Id}", id);
            return ApiResponse<GrainAllocationDetailDto>.Fail("The allocation could not be loaded.");
        }
    }

    public async Task<ApiResponse<string>> ActOnGrainAllocationAsync(Guid id, GrainAllocationAction action)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<string>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<ActOnGrainAllocationHandler>()
                .Handle(new ActOnGrainAllocationCommand(id, action, user.Id, user.FullName));
            return r.IsSuccess ? ApiResponse<string>.Ok(r.Data!) : ApiResponse<string>.Fail(r.Error ?? "It could not be done.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error acting on grain allocation {Id}", id);
            return ApiResponse<string>.Fail("It could not be done.");
        }
    }
}
