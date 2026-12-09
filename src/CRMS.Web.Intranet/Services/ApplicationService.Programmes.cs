using CRMS.Application.Common;
using CRMS.Application.Programmes;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Programme financing (CRMS-LR-019): Cooperative Production Financing's cooperatives, members, product policies, applications, credit
/// decisions, facility bookings, schedule previews, attribution and reconciliation. Every call runs in its own scope, one after another,
/// never together. The rules (switches, roles, two people, the shared booking and approval engine) are the services'; the pages only show
/// what they allow. The signed-in user is passed by id; the server reads their roles itself.
/// </summary>
public partial class ApplicationService
{
    private async Task<ApiResponse<T>> ProgrammeAsync<T>(string what, Func<IServiceProvider, Guid, string, Task<ApplicationResult<T>>> call)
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
            _logger.LogError(ex, "Programme financing: {What} failed", what);
            return ApiResponse<T>.Fail($"{what} failed. Try again; nothing was changed if it did not finish.");
        }
    }

    private static ProgrammeFinancingService Programmes(IServiceProvider sp) => sp.GetRequiredService<ProgrammeFinancingService>();
    private static ProgrammeFacilityBooking ProgrammeBooking(IServiceProvider sp) => sp.GetRequiredService<ProgrammeFacilityBooking>();

    public Task<ApiResponse<IReadOnlyList<ProgrammeApplicationDto>>> GetProgrammeApplicationsAsync(string programme) =>
        ProgrammeAsync("Loading the applications", (sp, _, _) => Programmes(sp).ApplicationsAsync(programme));

    public Task<ApiResponse<ProgrammeApplicationDto>> GetProgrammeApplicationAsync(Guid id) =>
        ProgrammeAsync("Loading the application", (sp, _, _) => Programmes(sp).ApplicationAsync(id));

    public Task<ApiResponse<IReadOnlyList<ProgrammeParticipantDto>>> GetProgrammeParticipantsAsync(string programme, string? type) =>
        ProgrammeAsync("Loading the participants", (sp, _, _) => Programmes(sp).ParticipantsAsync(programme, type, null));

    public Task<ApiResponse<IReadOnlyList<ProgrammePolicyDto>>> GetProgrammePoliciesAsync(string programme) =>
        ProgrammeAsync("Loading the policies", (sp, _, _) => Programmes(sp).PoliciesAsync(programme));

    public Task<ApiResponse<IReadOnlyList<ProgrammeAuditDto>>> GetProgrammeAuditAsync(Guid applicationId) =>
        ProgrammeAsync("Loading the history", (sp, _, _) => Programmes(sp).AuditTrailAsync(applicationId));

    public Task<ApiResponse<ProgrammeParticipantDto>> RecordProgrammeVerificationAsync(Guid participantId, string note) =>
        ProgrammeAsync("Recording the verification", (sp, id, name) => Programmes(sp).RecordVerificationAsync(participantId, note, id, name));

    public Task<ApiResponse<ProgrammeParticipantDto>> ConfirmProgrammeVerificationAsync(Guid participantId, bool confirm, string? reason) =>
        ProgrammeAsync("Confirming the verification", (sp, id, name) => Programmes(sp).ConfirmVerificationAsync(participantId, confirm, reason, id, name));

    public Task<ApiResponse<ProgrammePolicyDto>> ProposeProgrammePolicyAsync(ProgrammePolicyProposalRequest request) =>
        ProgrammeAsync("Proposing the policy", (sp, id, name) => Programmes(sp).ProposePolicyAsync(request, id, name));

    public Task<ApiResponse<ProgrammePolicyDto>> DecideProgrammePolicyAsync(Guid policyId, bool approve, string? reason) =>
        ProgrammeAsync("Deciding the policy", (sp, id, name) => Programmes(sp).DecidePolicyAsync(policyId, approve, reason, id, name));

    public Task<ApiResponse<ProgrammeApplicationDto>> RaiseProgrammeCreditAsync(Guid applicationId, ProgrammeCreditProposalRequest request) =>
        ProgrammeAsync("Raising the credit decision", (sp, id, name) => Programmes(sp).RaiseCreditApprovalAsync(applicationId, request, id, name));

    public Task<ApiResponse<ProgrammeApplicationDto>> DecideProgrammeCreditAsync(Guid applicationId, bool approve, string? reason) =>
        ProgrammeAsync("Deciding the credit decision", (sp, id, name) => Programmes(sp).DecideCreditAsync(applicationId, approve, reason, id, name));

    public Task<ApiResponse<ProgrammeApplicationDto>> SyncProgrammeCreditAsync(Guid applicationId) =>
        ProgrammeAsync("Following the credit decision", (sp, id, name) => Programmes(sp).SyncCreditDecisionAsync(applicationId, id, name));

    public Task<ApiResponse<ProgrammeSchedulePreviewDto>> PreviewProgrammeScheduleAsync(Guid mappingId) =>
        ProgrammeAsync("Previewing the schedule", (sp, _, _) => Programmes(sp).PreviewScheduleAsync(mappingId));

    public Task<ApiResponse<ProgrammeReconciliationDto>> ReconcileProgrammeApplicationAsync(Guid applicationId) =>
        ProgrammeAsync("Reconciling the application", (sp, id, name) => Programmes(sp).ReconcileAsync(applicationId, id, name));

    public Task<ApiResponse<ProgrammeAttributionDto>> AttributeProgrammeRepaymentAsync(Guid facilityId, string sourceKind, string sourceKey, Guid memberId,
        string? note) =>
        ProgrammeAsync("Attributing the repayment", (sp, id, name) => Programmes(sp).AttributeRepaymentAsync(facilityId, sourceKind, sourceKey, memberId, note, id, name));

    public Task<ApiResponse<IReadOnlyList<ProgrammeAttributionDto>>> GetProgrammeAttributionsAsync(Guid facilityId) =>
        ProgrammeAsync("Loading the attributions", (sp, _, _) => Programmes(sp).AttributionsAsync(facilityId));

    public Task<ApiResponse<ProgrammeBookingResultDto>> RaiseProgrammeBookingAsync(Guid mappingId) =>
        ProgrammeAsync("Raising the booking request", (sp, id, name) => ProgrammeBooking(sp).RaiseBookingRequestAsync(mappingId, id, name));

    public Task<ApiResponse<ProgrammeBookingResultDto>> DecideProgrammeBookingAsync(Guid mappingId, Guid requestId, bool approve, string? reason) =>
        ProgrammeAsync("Deciding the booking request", (sp, id, name) => ProgrammeBooking(sp).DecideBookingRequestAsync(mappingId, requestId, approve, reason, id, name));

    public Task<ApiResponse<ProgrammeBookingResultDto>> BookProgrammeFacilityAsync(Guid mappingId) =>
        ProgrammeAsync("Booking the facility", (sp, id, name) => ProgrammeBooking(sp).BookAsync(mappingId, id, name));

    public Task<ApiResponse<ProgrammeBookingResultDto>> ReadBackProgrammeFacilityAsync(Guid mappingId) =>
        ProgrammeAsync("Reading the booking back", (sp, id, name) => ProgrammeBooking(sp).ReadBackAsync(mappingId, id, name));
}
