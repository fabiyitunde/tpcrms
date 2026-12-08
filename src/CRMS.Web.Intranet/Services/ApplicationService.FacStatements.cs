using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Statements;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// The FAC dashboard and statements panel on the Repayments tab (CRMS-LR-016, staff view). Each call runs in its own
/// scope, one after another. The rules (switch, reconciliation checks, masking, logging) are the services'; the page only
/// shows what they give.
/// </summary>
public partial class ApplicationService
{
    public async Task<FacStatementsPanelDto?> GetFacStatementsPanelAsync(Guid facilityId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<FacStatementStaffService>().GetPanelAsync(facilityId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the FAC statements panel of facility {FacilityId}", facilityId);
            return null;
        }
    }

    public async Task<(ApiResponse Response, FacStatementDto? Statement)> IssueFacStatementAsync(Guid facilityId, DateOnly from, DateOnly to)
    {
        FacStatementDto? statement = null;
        var response = await Run("Producing the statement", async (sp, user) =>
        {
            var r = await sp.GetRequiredService<FacStatementStaffService>().IssueStatementAsync(facilityId, from, to, user.Id, user.FullName);
            statement = r.Data;
            if (r.Data is null) return ApiResponse.Fail(r.Message ?? "The statement could not be produced.");
            return r.Data.Outcome == FacStatementBuilder.Issued
                ? ApiResponse.Ok($"Statement {r.Data.Reference} issued.")
                : ApiResponse.Fail($"Statement {r.Data.Reference} withheld ({r.Data.WithheldCode}): {r.Data.WithheldReason}");
        });
        return (response, statement);
    }

    public async Task<(ApiResponse Response, FacScheduleDocumentDto? Schedule)> IssueFacScheduleAsync(Guid facilityId)
    {
        FacScheduleDocumentDto? schedule = null;
        var response = await Run("Producing the schedule document", async (sp, user) =>
        {
            var r = await sp.GetRequiredService<FacStatementStaffService>().IssueScheduleAsync(facilityId, user.Id, user.FullName);
            schedule = r.Data;
            if (r.Data is null) return ApiResponse.Fail(r.Message ?? "The schedule document could not be produced.");
            return r.Data.Available
                ? ApiResponse.Ok($"Schedule document {r.Data.Reference} produced ({r.Data.BasisLabel}).")
                : ApiResponse.Fail(r.Data.Message ?? "Core banking's schedule has not been read yet.");
        });
        return (response, schedule);
    }

    public async Task<FacStatementDto?> ReplayFacStatementAsync(string reference)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return null;
            using var scope = _sp.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<FacStatementStaffService>().ReplayAsync(reference, user.Id, user.FullName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading statement {Reference} again", reference);
            return null;
        }
    }
}
