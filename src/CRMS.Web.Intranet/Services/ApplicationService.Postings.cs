using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>What the posting queue shows: the postings, the approvals one can be raised from, and whether sending is on.</summary>
public sealed record PostingQueueView(bool OrchestratorOn, IReadOnlyList<PostingInstructionDto> Postings, IReadOnlyList<PostableApprovalDto> Postable);

/// <summary>
/// Postings to core banking (CRMS-LR-013): the posting queue, a posting's page and the account mappings. Every call runs
/// in its own scope, one after another, never together. The rules (switches, roles, two people) are the handlers'; the
/// pages only show what they allow. The signed-in user is passed by id; the server reads their roles itself.
/// </summary>
public partial class ApplicationService
{
    public async Task<ApiResponse<PostingQueueView>> GetPostingQueueAsync(IReadOnlyCollection<PostingStatus>? statuses)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<PostingQueueView>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var sp = scope.ServiceProvider;
            var on = await sp.GetRequiredService<IFinancialSwitches>().IsOnAsync(FinancialSwitchNames.PostingOrchestratorEnabled);
            var queue = await sp.GetRequiredService<GetPostingQueueHandler>().Handle(new GetPostingQueueQuery(user.Id, statuses));
            if (!queue.IsSuccess) return ApiResponse<PostingQueueView>.Fail(queue.Error ?? "The postings could not be loaded.");
            var postable = await sp.GetRequiredService<GetPostableApprovalsHandler>().Handle(new GetPostableApprovalsQuery(user.Id));
            return ApiResponse<PostingQueueView>.Ok(new PostingQueueView(on, queue.Data!, postable.Data ?? []));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the posting queue");
            return ApiResponse<PostingQueueView>.Fail("The postings could not be loaded.");
        }
    }

    public async Task<ApiResponse<PostingInstructionDetailDto>> GetPostingAsync(Guid id)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<PostingInstructionDetailDto>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<GetPostingDetailHandler>().Handle(new GetPostingDetailQuery(id, user.Id));
            return r.IsSuccess ? ApiResponse<PostingInstructionDetailDto>.Ok(r.Data!) : ApiResponse<PostingInstructionDetailDto>.Fail(r.Error ?? "Not found.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading posting {Id}", id);
            return ApiResponse<PostingInstructionDetailDto>.Fail("The posting could not be loaded.");
        }
    }

    public async Task<ApiResponse<PostingInstructionDto>> RaisePostingAsync(PostableApprovalDto approval, FinancialTransactionType type, DateOnly valueDate,
        PostingComponent? component, string? groupReference, long? reversesCbsTransactionId, bool sendNow)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<PostingInstructionDto>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<SubmitPostingInstructionHandler>().Handle(new SubmitPostingInstructionCommand(
                type, approval.FacilityId, approval.Amount, approval.Currency, valueDate, approval.Id, approval.Version,
                approval.SourceTransactionId ?? approval.Reference, user.Id, user.FullName, Component: component, GroupReference: groupReference,
                ReversesCbsTransactionId: reversesCbsTransactionId, SendNow: sendNow));
            return r.IsSuccess ? ApiResponse<PostingInstructionDto>.Ok(r.Data!) : ApiResponse<PostingInstructionDto>.Fail(r.Error ?? "The posting could not be raised.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error raising a posting from approval {Id}", approval.Id);
            return ApiResponse<PostingInstructionDto>.Fail("The posting could not be raised.");
        }
    }

    public async Task<ApiResponse<PostingInstructionDto>> ActOnPostingAsync(Guid id, PostingAction action, string? reason = null,
        Guid? resolutionApprovalId = null, int? resolutionVersion = null)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<PostingInstructionDto>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<ActOnPostingHandler>().Handle(new ActOnPostingCommand(id, action, user.Id, user.FullName,
                reason, resolutionApprovalId, resolutionVersion));
            return r.IsSuccess ? ApiResponse<PostingInstructionDto>.Ok(r.Data!) : ApiResponse<PostingInstructionDto>.Fail(r.Error ?? "Nothing was done.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error acting on posting {Id} ({Action})", id, action);
            return ApiResponse<PostingInstructionDto>.Fail("Nothing was done; the posting is as it was.");
        }
    }

    public async Task<IReadOnlyList<PostingAccountMappingDto>> GetPostingMappingsAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            return (await scope.ServiceProvider.GetRequiredService<GetPostingAccountMappingsHandler>().Handle(new GetPostingAccountMappingsQuery())).Data ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the posting account mappings");
            return [];
        }
    }

    public async Task<ApiResponse> ProposePostingMappingAsync(FinancialTransactionType type, string? programme, string currency, long? paymentTypeId,
        long? chargeId, long? debitGl, IReadOnlyList<long>? creditGls, string description)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<ProposePostingAccountMappingHandler>().Handle(new ProposePostingAccountMappingCommand(
                type, programme, currency, paymentTypeId, chargeId, debitGl, creditGls, description, user.Id, user.FullName));
            return r.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(r.Error ?? "The mapping could not be proposed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error proposing a posting account mapping");
            return ApiResponse.Fail("The mapping could not be proposed.");
        }
    }

    public async Task<ApiResponse> DecidePostingMappingAsync(Guid id, bool approve, string? note, int rowVersion)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await scope.ServiceProvider.GetRequiredService<DecidePostingAccountMappingHandler>().Handle(new DecidePostingAccountMappingCommand(
                id, approve, user.Id, user.FullName, note, rowVersion));
            return r.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(r.Error ?? "Nothing was decided.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deciding posting account mapping {Id}", id);
            return ApiResponse.Fail("Nothing was decided.");
        }
    }
}
