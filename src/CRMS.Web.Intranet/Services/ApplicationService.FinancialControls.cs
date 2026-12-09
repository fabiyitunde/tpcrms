using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Admin &gt; Financial Controls: the loan repayment module's financial switches and servicing policy.
/// Every call runs in its own scope, as Feature Access does, so a decision is saved on a fresh context
/// and a concurrency conflict cannot leave the circuit's context holding a half-applied change.
/// </summary>
public partial class ApplicationService
{
    /// <summary>Whether an environment-wide financial switch is on here. Off when it cannot be read, the
    /// behaviour before the switch.</summary>
    public async Task<bool> IsFinancialSwitchOnAsync(string name)
    {
        try
        {
            return await _sp.GetRequiredService<IFinancialSwitches>().IsOnAsync(name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading financial switch {Name}", name);
            return false;
        }
    }

    public async Task<FinancialSwitchesView?> GetFinancialSwitchesAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetFinancialSwitchesHandler>().Handle(new GetFinancialSwitchesQuery());
            return result.Data;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading financial switches");
            return null;
        }
    }

    /// <summary>The RH-SHF one-booking-per-cycle guard (CRMSQA#7); null when it could not be read.</summary>
    public async Task<RhshfBookingGuardStatus?> GetRhshfBookingGuardStatusAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetRhshfBookingGuardStatusHandler>().Handle(new GetRhshfBookingGuardStatusQuery());
            return result.Data;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking the RH-SHF booking guard");
            return null;
        }
    }

    public Task<ApiResponse> RequestFinancialSwitchChangeAsync(string name, bool turnOn, string? programmeScope, string? productScope,
        string? approvalReference, string reason, CRMS.Domain.Aggregates.Servicing.ActivationSettings? activation = null) =>
        RunControlAsync<RequestFinancialSwitchChangeHandler>("requesting a switch change", (handler, user) =>
            handler.Handle(new RequestFinancialSwitchChangeCommand(name, turnOn, programmeScope, productScope, approvalReference, reason, user.Id, user.FullName,
                Activation: activation)));

    public Task<ApiResponse> ApproveFinancialSwitchChangeAsync(string name, int expectedRevision, string? notes) =>
        RunControlAsync<ApproveFinancialSwitchChangeHandler>("approving a switch change", (handler, user) =>
            handler.Handle(new ApproveFinancialSwitchChangeCommand(name, user.Id, user.FullName, notes, expectedRevision)));

    public Task<ApiResponse> RejectFinancialSwitchChangeAsync(string name, int expectedRevision, string reason) =>
        RunControlAsync<RejectFinancialSwitchChangeHandler>("rejecting a switch change", (handler, user) =>
            handler.Handle(new RejectFinancialSwitchChangeCommand(name, user.Id, user.FullName, reason, expectedRevision)));

    public Task<ApiResponse> WithdrawFinancialSwitchChangeAsync(string name) =>
        RunControlAsync<WithdrawFinancialSwitchChangeHandler>("withdrawing a switch change", (handler, user) =>
            handler.Handle(new WithdrawFinancialSwitchChangeCommand(name, user.Id, user.FullName)));

    public async Task<List<ServicingPolicySettingDto>> GetServicingPoliciesAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<GetServicingPoliciesHandler>().Handle(new GetServicingPoliciesQuery());
            return result.Data ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading servicing policy");
            return [];
        }
    }

    public async Task<ApiResponse> ProposeServicingPolicyChangeAsync(string key, string valueJson, DateTime? effectiveFromUtc, string reason)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ProposeServicingPolicyChangeHandler>()
                .Handle(new ProposeServicingPolicyChangeCommand(key, valueJson, effectiveFromUtc, reason, user.Id, user.FullName));
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The change could not be proposed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error proposing servicing policy {Key}", key);
            return ApiResponse.Fail("The change could not be proposed.");
        }
    }

    public Task<ApiResponse> ApproveServicingPolicyVersionAsync(Guid versionId, int expectedRevision) =>
        RunControlAsync<ApproveServicingPolicyVersionHandler>("approving a servicing policy version", (handler, user) =>
            handler.Handle(new ApproveServicingPolicyVersionCommand(versionId, user.Id, user.FullName, expectedRevision)));

    public Task<ApiResponse> RejectServicingPolicyVersionAsync(Guid versionId, string reason) =>
        RunControlAsync<RejectServicingPolicyVersionHandler>("rejecting a servicing policy version", (handler, user) =>
            handler.Handle(new RejectServicingPolicyVersionCommand(versionId, user.Id, user.FullName, reason)));

    private async Task<ApiResponse> RunControlAsync<THandler>(string what, Func<THandler, UserInfo, Task<ApplicationResult>> run)
        where THandler : notnull
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var result = await run(scope.ServiceProvider.GetRequiredService<THandler>(), user);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The change could not be saved.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error {What}", what);
            return ApiResponse.Fail("The change could not be saved.");
        }
    }
}
