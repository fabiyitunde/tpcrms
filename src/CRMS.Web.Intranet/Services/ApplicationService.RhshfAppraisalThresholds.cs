using CRMS.Application.Rhshf.Commands;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>Admin > RH-SHF Appraisal Thresholds. The handler repeats the SystemAdmin check.</summary>
public partial class ApplicationService
{
    public async Task<RhshfAppraisalThresholdsAdminDto?> GetRhshfAppraisalThresholdsAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<GetRhshfAppraisalThresholdsHandler>();
            var result = await handler.Handle(new GetRhshfAppraisalThresholdsQuery(), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the RH-SHF appraisal thresholds");
            return null;
        }
    }

    public async Task<ApiResponse> UpdateRhshfAppraisalThresholdsAsync(UpdateRhshfAppraisalThresholdsCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<UpdateRhshfAppraisalThresholdsHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Could not save the thresholds.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the RH-SHF appraisal thresholds");
            return ApiResponse.Fail("Could not save the thresholds. Try again.");
        }
    }
}
