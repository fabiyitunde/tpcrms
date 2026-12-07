using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Money approvals (CRMS-LR-012): My approvals, a request's page, the approval matrix and acting
/// assignments. Every call runs in its own scope, like Financial Controls, so a decision is saved on a
/// fresh context and a lost race cannot leave the circuit's context holding a half-applied change. The
/// signed-in user is passed by id; the server reads their roles itself.
/// </summary>
public partial class ApplicationService
{
    public Task<MyApprovalsView?> GetMyApprovalsAsync() =>
        ReadApprovalsAsync<GetMyApprovalsHandler, MyApprovalsView>("loading My approvals",
            (h, u) => h.Handle(new GetMyApprovalsQuery(u.Id, u.FullName)));

    public async Task<ApiResponse<ApprovalRequestDetail>> GetApprovalRequestAsync(Guid id)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<ApprovalRequestDetail>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetApprovalRequestHandler>()
                .Handle(new GetApprovalRequestQuery(id, user.Id, user.FullName));
            return result.IsSuccess ? ApiResponse<ApprovalRequestDetail>.Ok(result.Data!) : ApiResponse<ApprovalRequestDetail>.Fail(result.Error ?? "Not found.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading approval request {Id}", id);
            return ApiResponse<ApprovalRequestDetail>.Fail("The request could not be loaded.");
        }
    }

    public async Task<ApiResponse<Guid>> CreateApprovalRequestAsync(ApprovalActionType action, string facilityReference, decimal amount,
        string description, string? sourceTransactionId, string? originalTransactionReference, string? subjectReference)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<Guid>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<CreateApprovalRequestHandler>()
                .Handle(new CreateApprovalRequestCommand(action, null, facilityReference, amount, description, user.Id, user.FullName,
                    SourceTransactionId: sourceTransactionId, OriginalTransactionReference: originalTransactionReference,
                    SubjectReference: subjectReference));
            return result.IsSuccess ? ApiResponse<Guid>.Ok(result.Data!.Id) : ApiResponse<Guid>.Fail(result.Error ?? "The request could not be raised.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error raising an approval request");
            return ApiResponse<Guid>.Fail("The request could not be raised.");
        }
    }

    public Task<ApiResponse> SubmitApprovalRequestAsync(Guid id) =>
        RunControlAsync<SubmitApprovalRequestHandler>("submitting an approval request", (h, u) =>
            h.Handle(new SubmitApprovalRequestCommand(id, u.Id, u.FullName)));

    public Task<ApiResponse> AmendApprovalRequestAsync(Guid id, decimal amount, string facilityReference, string reason) =>
        RunControlAsync<AmendApprovalRequestHandler>("changing an approval request", (h, u) =>
            h.Handle(new AmendApprovalRequestCommand(id, amount, facilityReference, reason, u.Id, u.FullName)));

    public Task<ApiResponse> CancelApprovalRequestAsync(Guid id, string reason) =>
        RunControlAsync<CancelApprovalRequestHandler>("cancelling an approval request", (h, u) =>
            h.Handle(new CancelApprovalRequestCommand(id, reason, u.Id, u.FullName)));

    public Task<ApiResponse> DecideApprovalAsync(Guid id, ApprovalStage stage, ApprovalDecisionOutcome outcome, int version, string? comment) =>
        RunControlAsync<DecideApprovalHandler>("deciding an approval", (h, u) =>
            h.Handle(new DecideApprovalCommand(id, stage, outcome, version, comment, u.Id, u.FullName)));

    public async Task<ApiResponse> AddApprovalEvidenceAsync(Guid id, string evidenceType, string fileName, string contentType, byte[] content,
        Guid? supersedes)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<AddApprovalEvidenceHandler>()
                .Handle(new AddApprovalEvidenceCommand(id, evidenceType, fileName, contentType, content, supersedes, user.Id, user.FullName));
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The file could not be added.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding approval evidence to {Id}", id);
            return ApiResponse.Fail("The file could not be added.");
        }
    }

    public Task<ApprovalMatrixView?> GetApprovalMatrixAsync() =>
        ReadApprovalsAsync<GetApprovalMatrixHandler, ApprovalMatrixView>("loading the approval matrix",
            (h, _) => h.Handle(new GetApprovalMatrixQuery()));

    public async Task<ApiResponse> ProposeApprovalMatrixAsync(IReadOnlyList<ApprovalMatrixRule> rules, DateTime? effectiveFromUtc, string reason)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ProposeApprovalMatrixHandler>()
                .Handle(new ProposeApprovalMatrixCommand(rules, effectiveFromUtc, reason, user.Id, user.FullName));
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The change could not be proposed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error proposing an approval matrix version");
            return ApiResponse.Fail("The change could not be proposed.");
        }
    }

    public Task<ApiResponse> ApproveApprovalMatrixAsync(Guid versionId, int expectedRevision) =>
        RunControlAsync<ApproveApprovalMatrixHandler>("approving an approval matrix version", (h, u) =>
            h.Handle(new ApproveApprovalMatrixCommand(versionId, expectedRevision, u.Id, u.FullName)));

    public Task<ApiResponse> RejectApprovalMatrixAsync(Guid versionId, string reason) =>
        RunControlAsync<RejectApprovalMatrixHandler>("rejecting an approval matrix version", (h, u) =>
            h.Handle(new RejectApprovalMatrixCommand(versionId, reason, u.Id, u.FullName)));

    public async Task<List<ApprovalDelegationDto>> GetApprovalDelegationsAsync() =>
        await ReadApprovalsAsync<GetApprovalDelegationsHandler, List<ApprovalDelegationDto>>("loading acting assignments",
            (h, _) => h.Handle(new GetApprovalDelegationsQuery())) ?? [];

    public async Task<ApiResponse> RequestApprovalDelegationAsync(Guid delegatorUserId, Guid delegateUserId, string role, string? programmes,
        DateTime startsAtUtc, DateTime endsAtUtc, string reason)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<RequestApprovalDelegationHandler>()
                .Handle(new RequestApprovalDelegationCommand(delegatorUserId, delegateUserId, role, programmes, startsAtUtc, endsAtUtc, reason,
                    user.Id, user.FullName));
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The assignment could not be recorded.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording an acting assignment");
            return ApiResponse.Fail("The assignment could not be recorded.");
        }
    }

    public Task<ApiResponse> DecideApprovalDelegationAsync(Guid id, ApprovalDelegationAction action, string? reason, int? expectedRevision) =>
        RunControlAsync<DecideApprovalDelegationHandler>("deciding an acting assignment", (h, u) =>
            h.Handle(new DecideApprovalDelegationCommand(id, action, reason, expectedRevision, u.Id, u.FullName)));

    private async Task<T?> ReadApprovalsAsync<THandler, T>(string what, Func<THandler, UserInfo, Task<ApplicationResult<T>>> read)
        where THandler : notnull where T : class
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return null;
            using var scope = _sp.CreateScope();
            var result = await read(scope.ServiceProvider.GetRequiredService<THandler>(), user);
            return result.Data;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error {What}", what);
            return null;
        }
    }
}
