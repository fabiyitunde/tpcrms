using CRMS.Application.Common;
using CRMS.Application.ProductCatalog.Versions;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Admin &gt; Product Versions (CRMS-LR-002): product versions, retirement, programme mappings and the core
/// banking check. Each call runs in its own scope, as Financial Controls does, so a refused decision cannot
/// leave the circuit's context holding a half-applied change.
/// </summary>
public partial class ApplicationService
{
    public async Task<ProductRegisterView?> GetProductRegisterAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetProductRegisterHandler>().Handle(new GetProductRegisterQuery());
            return result.Data;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the product register");
            return null;
        }
    }

    public async Task<ApiResponse> ProposeProductVersionAsync(Func<Guid, string, ProposeProductVersionCommand> build)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ProposeProductVersionHandler>().Handle(build(user.Id, user.FullName));
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The version could not be proposed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error proposing a product version");
            return ApiResponse.Fail("The version could not be proposed.");
        }
    }

    public Task<ApiResponse> SubmitProductVersionAsync(Guid versionId) =>
        RunControlAsync<SubmitProductVersionHandler>("submitting a product version", (h, u) =>
            h.Handle(new SubmitProductVersionCommand(versionId, u.Id, u.FullName)));

    public Task<ApiResponse> ApproveProductVersionAsync(Guid versionId, int expectedRevision) =>
        RunControlAsync<ApproveProductVersionHandler>("approving a product version", (h, u) =>
            h.Handle(new ApproveProductVersionCommand(versionId, u.Id, u.FullName, expectedRevision)));

    public Task<ApiResponse> RejectProductVersionAsync(Guid versionId, string reason) =>
        RunControlAsync<RejectProductVersionHandler>("rejecting a product version", (h, u) =>
            h.Handle(new RejectProductVersionCommand(versionId, u.Id, u.FullName, reason)));

    public Task<ApiResponse> RequestProductRetirementAsync(Guid productId, DateOnly retireFrom, string reason) =>
        RunControlAsync<RequestProductRetirementHandler>("requesting a product retirement", (h, u) =>
            h.Handle(new RequestProductRetirementCommand(productId, retireFrom, reason, u.Id, u.FullName)));

    public Task<ApiResponse> DecideProductRetirementAsync(Guid productId, bool approve, string? reason, int expectedRevision) =>
        RunControlAsync<DecideProductRetirementHandler>("deciding a product retirement", (h, u) =>
            h.Handle(new DecideProductRetirementCommand(productId, approve, reason, u.Id, u.FullName, expectedRevision)));

    public async Task<ApiResponse> ProposeProgrammeMappingAsync(string programme, Guid productId, DateOnly from, DateOnly? to,
        string approvalReference, string reason)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ProposeProgrammeMappingHandler>()
                .Handle(new ProposeProgrammeMappingCommand(programme, productId, from, to, approvalReference, reason, user.Id, user.FullName));
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The mapping could not be proposed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error proposing a programme mapping");
            return ApiResponse.Fail("The mapping could not be proposed.");
        }
    }

    public Task<ApiResponse> RequestProgrammeMappingEndAsync(Guid mappingId, DateOnly lastDay, string reason) =>
        RunControlAsync<RequestProgrammeMappingEndHandler>("asking to end a programme mapping", (h, u) =>
            h.Handle(new RequestProgrammeMappingEndCommand(mappingId, lastDay, reason, u.Id, u.FullName)));

    public Task<ApiResponse> DecideProgrammeMappingAsync(Guid mappingId, bool approve, string? reason, int expectedRevision) =>
        RunControlAsync<DecideProgrammeMappingHandler>("deciding a programme mapping", (h, u) =>
            h.Handle(new DecideProgrammeMappingCommand(mappingId, approve, reason, u.Id, u.FullName, expectedRevision)));

    public async Task<ProductTermsCheckResult?> CheckProductTermsAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<CheckProductTermsHandler>().Handle(new CheckProductTermsCommand());
            return result.Data;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking product terms against core banking");
            return null;
        }
    }
}
