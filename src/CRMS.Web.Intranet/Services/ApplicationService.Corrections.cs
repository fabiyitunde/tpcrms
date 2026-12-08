using CRMS.Application.Common;
using CRMS.Application.Corrections;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Reversals, cancellations and the exception register (CRMS-LR-014). Every call runs in its own scope, one after another, never
/// together. The rules (switch, roles, two people, eligibility against core banking) are the services'; the pages only show what
/// they allow. The signed-in user is passed by id; the server reads their roles itself.
/// </summary>
public partial class ApplicationService
{
    private async Task<ApiResponse<T>> CorrectionCallAsync<T>(string what, Func<IServiceProvider, (Guid Id, string Name), Task<ApplicationResult<T>>> call)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<T>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await call(scope.ServiceProvider, (user.Id, user.FullName));
            return r.IsSuccess ? ApiResponse<T>.Ok(r.Data!) : ApiResponse<T>.Fail(r.Error ?? $"The {what} could not be done.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Corrections: {What} failed", what);
            return ApiResponse<T>.Fail($"The {what} could not be done.");
        }
    }

    public Task<ApiResponse<IReadOnlyList<CorrectionDto>>> GetCorrectionsAsync(IReadOnlyCollection<CorrectionStatus>? statuses, Guid? facilityId = null) =>
        CorrectionCallAsync("correction list", (sp, u) => sp.GetRequiredService<CorrectionQueries>().ListAsync(statuses, facilityId, 200, u.Id));

    public Task<ApiResponse<CorrectionDetailDto>> GetCorrectionAsync(Guid id) =>
        CorrectionCallAsync("correction", (sp, u) => sp.GetRequiredService<CorrectionQueries>().DetailAsync(id, u.Id));

    public Task<ApiResponse<ReversalEligibility>> CheckReversalAsync(Guid facilityId, Guid? instructionId, long? cbsTransactionId, decimal? amount) =>
        CorrectionCallAsync("eligibility check", (sp, u) => sp.GetRequiredService<CorrectionQueries>()
            .ReversalEligibilityAsync(new ReversalQuery(facilityId, instructionId, cbsTransactionId, amount), u.Id));

    public Task<ApiResponse<CancellationEligibility>> CheckCancellationAsync(Guid? instructionId, Guid? approvalId) =>
        CorrectionCallAsync("eligibility check", (sp, u) => sp.GetRequiredService<CorrectionQueries>().CancellationEligibilityAsync(instructionId, approvalId, u.Id));

    public Task<ApiResponse<CorrectionDto>> RequestReversalAsync(Guid facilityId, Guid? instructionId, long? cbsTransactionId, decimal amount,
        CorrectionReasonCode reasonCode, string reason, IReadOnlyList<CorrectionEvidenceFile> evidence, Guid? subjectExceptionId = null) =>
        CorrectionCallAsync("reversal request", (sp, u) => sp.GetRequiredService<FinancialCorrectionService>().RequestReversalAsync(new RequestReversalCommand(
            facilityId, instructionId, cbsTransactionId, amount, reasonCode, reason, evidence, u.Id, u.Name, $"UI-REV:{Guid.NewGuid():N}",
            SubjectExceptionId: subjectExceptionId, SourceKind: subjectExceptionId is null ? "Posting" : "Exception")));

    public Task<ApiResponse<CorrectionDto>> RequestCancellationAsync(Guid? instructionId, Guid? approvalId, CorrectionReasonCode reasonCode, string reason,
        IReadOnlyList<CorrectionEvidenceFile> evidence) =>
        CorrectionCallAsync("cancellation request", (sp, u) => sp.GetRequiredService<FinancialCorrectionService>().RequestCancellationAsync(
            new RequestCancellationCommand(instructionId, approvalId, reasonCode, reason, evidence, u.Id, u.Name, $"UI-CANC:{Guid.NewGuid():N}")));

    public Task<ApiResponse<CorrectionDto>> RequestAdjustmentCorrectionAsync(Guid facilityId, CorrectionKind kind, string originalReference, decimal amount,
        CorrectionReasonCode reasonCode, string reason, IReadOnlyList<CorrectionEvidenceFile> evidence) =>
        CorrectionCallAsync("correction request", (sp, u) => sp.GetRequiredService<FinancialCorrectionService>().RequestAdjustmentAsync(
            new RequestAdjustmentCorrectionCommand(facilityId, kind, originalReference, amount, reasonCode, reason, evidence, u.Id, u.Name, $"UI-ADJ:{Guid.NewGuid():N}")));

    public Task<ApiResponse<CorrectionDto>> WithdrawCorrectionAsync(Guid id, string reason) =>
        CorrectionCallAsync("withdrawal", (sp, u) => sp.GetRequiredService<FinancialCorrectionService>().WithdrawAsync(id, u.Id, u.Name, reason));

    public Task<ApiResponse<CorrectionDto>> ReadBackCorrectionAsync(Guid id) =>
        CorrectionCallAsync("read-back", async (sp, u) =>
        {
            var view = await sp.GetRequiredService<CorrectionQueries>().DetailAsync(id, u.Id);
            if (!view.IsSuccess) return ApplicationResult<CorrectionDto>.Failure(view.Error ?? "Not found.");
            return await sp.GetRequiredService<FinancialCorrectionService>().ReadBackAsync(id);
        });

    public async Task<IReadOnlyList<CorrectedRepaymentDto>> GetCorrectedRepaymentsAsync(Guid facilityId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<CorrectionQueries>().CorrectedRepaymentsAsync(facilityId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Corrections: corrected repayments of {Facility} could not be read", facilityId);
            return [];
        }
    }

    // ── The exception register ───────────────────────────────────────────────────────────────────

    public Task<ApiResponse<IReadOnlyList<FinancialExceptionDto>>> GetFinancialExceptionsAsync(FinancialExceptionFilter filter, FinancialExceptionCategory? category,
        bool overdueOnly) =>
        CorrectionCallAsync("exception list", (sp, u) => sp.GetRequiredService<FinancialExceptionService>().ListAsync(filter, category, overdueOnly, u.Id));

    public Task<ApiResponse<FinancialExceptionDetailDto>> GetFinancialExceptionAsync(Guid id) =>
        CorrectionCallAsync("exception", (sp, u) => sp.GetRequiredService<FinancialExceptionService>().DetailAsync(id, u.Id));

    public Task<ApiResponse<RaisedExceptionDto>> RaiseFinancialExceptionAsync(Guid facilityId, FinancialExceptionCategory category,
        Domain.Enums.ServicingExceptionSeverity severity, string source, string? other, decimal? exposure, string detail) =>
        CorrectionCallAsync("exception", (sp, u) => sp.GetRequiredService<FinancialExceptionService>().RaiseAsync(new RaiseFinancialExceptionCommand(
            facilityId, category, severity, source, other, exposure, detail, u.Id, u.Name)));

    /// <summary>One step of an exception's lifecycle: assign, investigate, await-external, propose, confirm, reject, close, reopen.</summary>
    public Task<ApiResponse<FinancialExceptionDto>> ActOnFinancialExceptionAsync(Guid id, string action, string? note, Guid? assigneeId = null,
        string? assigneeName = null, Guid? evidenceId = null) =>
        CorrectionCallAsync("exception step", (sp, u) =>
        {
            var s = sp.GetRequiredService<FinancialExceptionService>();
            return action switch
            {
                "assign" => s.AssignAsync(id, assigneeId ?? u.Id, assigneeName ?? u.Name, u.Id, u.Name),
                "investigate" => s.StartInvestigationAsync(id, note, u.Id, u.Name),
                "await" => s.AwaitExternalAsync(id, note ?? "", u.Id, u.Name),
                "propose" => s.ProposeResolutionAsync(id, note ?? "", u.Id, u.Name),
                "confirm" => s.ConfirmResolutionAsync(id, note, u.Id, u.Name),
                "reject" => s.RejectResolutionAsync(id, note ?? "", u.Id, u.Name),
                "close" => s.CloseAsync(id, evidenceId ?? Guid.Empty, note ?? "", u.Id, u.Name),
                "reopen" => s.ReopenAsync(id, note ?? "", u.Id, u.Name),
                _ => Task.FromResult(ApplicationResult<FinancialExceptionDto>.Failure("Unknown step.")),
            };
        });

    public Task<ApiResponse<FinancialExceptionEvidenceDto>> AddFinancialExceptionEvidenceAsync(Guid id, string fileName, string contentType, byte[] content,
        string evidenceType, string? note) =>
        CorrectionCallAsync("evidence", (sp, u) => sp.GetRequiredService<FinancialExceptionService>().AddEvidenceAsync(id,
            new ExceptionEvidenceFile(fileName, contentType, content, evidenceType, note), u.Id, u.Name));
}
