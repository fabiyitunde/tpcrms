using CRMS.Application.Cash;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Cash repayments on the collection-account route (CRMS-LR-010): statement imports, the match queue and the suspense
/// queue. Every call runs in its own scope, one after another, never together. The rules (switch, roles, two people, the
/// shared reservation) are the services'; the pages only show what they allow. The signed-in user is passed by id; the
/// server reads their roles itself.
/// </summary>
public partial class ApplicationService
{
    private async Task<ApiResponse<T>> CashAsync<T>(string what, Func<IServiceProvider, Guid, string, Task<ApplicationResult<T>>> call)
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
            _logger.LogError(ex, "Cash repayments: {What} failed", what);
            return ApiResponse<T>.Fail($"{what} failed. Try again; nothing was changed if it did not finish.");
        }
    }

    public Task<ApiResponse<CashOverviewDto>> GetCashOverviewAsync() =>
        CashAsync("Loading the cash route", (sp, id, _) => sp.GetRequiredService<CashQueryService>().OverviewAsync(id));

    public Task<ApiResponse<CashImportDetailDto>> GetCashImportAsync(Guid importId) =>
        CashAsync("Loading the import", (sp, id, _) => sp.GetRequiredService<CashQueryService>().ImportAsync(importId, id));

    public Task<ApiResponse<CashMatchQueueDto>> GetCashMatchQueueAsync() =>
        CashAsync("Loading the match queue", (sp, id, _) => sp.GetRequiredService<CashQueryService>().MatchQueueAsync(id));

    public Task<ApiResponse<IReadOnlyList<CashSuspenseItemDto>>> GetCashSuspenseAsync(bool openOnly) =>
        CashAsync("Loading the suspense queue", (sp, id, _) => sp.GetRequiredService<CashQueryService>().SuspenseAsync(openOnly, id));

    public Task<ApiResponse<CashLineDetailDto>> GetCashLineAsync(Guid lineId) =>
        CashAsync("Loading the receipt", (sp, id, _) => sp.GetRequiredService<CashQueryService>().LineAsync(lineId, id));

    public Task<ApiResponse<CashStatementImportDto>> ImportCashStatementAsync(Guid accountId, string fileName, byte[] content) =>
        CashAsync("Importing the statement", (sp, id, name) => sp.GetRequiredService<CollectionRouteService>().ImportAsync(accountId, fileName, content, id, name));

    public Task<ApiResponse<CashCollectionAccountDto>> ProposeCashAccountAsync(CashCollectionAccountKind kind, string bankCode, string accountNumber,
        string accountName, string currency, string? programme, string? parent, string? facilityReference, string description) =>
        CashAsync("Proposing the account", (sp, id, name) => sp.GetRequiredService<CashAccountService>().ProposeAsync(kind, bankCode, accountNumber, accountName,
            currency, programme, parent, facilityReference, description, id, name));

    public Task<ApiResponse<CashCollectionAccountDto>> DecideCashAccountAsync(Guid accountId, bool approve, string? note) =>
        CashAsync("Deciding the account", (sp, id, name) => sp.GetRequiredService<CashAccountService>().DecideAsync(accountId, approve, note, id, name));

    public Task<ApiResponse<CashCollectionAccountDto>> RetireCashAccountAsync(Guid accountId, string reason) =>
        CashAsync("Retiring the account", (sp, id, name) => sp.GetRequiredService<CashAccountService>().RetireAsync(accountId, reason, id, name));

    public Task<ApiResponse<CashLineDto>> PutCashReceiptForwardAsync(Guid lineId) =>
        CashAsync("Putting the receipt forward", (sp, id, name) => sp.GetRequiredService<CollectionRouteService>().PutForwardAsync(lineId, id, name));

    public Task<ApiResponse<CashLineDto>> RequestCashReversalAsync(Guid lineId, string note) =>
        CashAsync("Asking for the reversal", (sp, id, name) => sp.GetRequiredService<CollectionRouteService>().RequestReversalAsync(lineId, note, id, name));

    public Task<ApiResponse<CashSuspenseItemDto>> RequestCashAllocationAsync(Guid itemId, string facilityReference, decimal amount, bool manualMatch, string note) =>
        CashAsync("Asking for the allocation", (sp, id, name) => sp.GetRequiredService<CollectionRouteService>()
            .RequestAllocationAsync(itemId, facilityReference, amount, manualMatch, note, id, name));

    public Task<ApiResponse<CashSuspenseItemDto>> RequestCashReleaseAsync(Guid itemId, decimal amount, string note) =>
        CashAsync("Asking for the release", (sp, id, name) => sp.GetRequiredService<CollectionRouteService>().RequestReleaseAsync(itemId, amount, note, id, name));

    public Task<ApiResponse<CashSuspenseItemDto>> DecideCashReleaseAsync(Guid itemId, bool confirm, string? bankReference, string? note) =>
        CashAsync("Deciding the release", (sp, id, name) => sp.GetRequiredService<CollectionRouteService>()
            .DecideReleaseAsync(itemId, confirm, bankReference, note, id, name));

    public Task<ApiResponse<CashSuspenseItemDto>> AssignCashSuspenseOwnerAsync(Guid itemId, string owner) =>
        CashAsync("Assigning the item", (sp, id, name) => sp.GetRequiredService<CollectionRouteService>().AssignOwnerAsync(itemId, owner, id, name));

    public Task<ApiResponse<CashReconciliationRunDto>> RunCashReconciliationAsync(Guid? accountId) =>
        CashAsync("Running the reconciliation", (sp, id, name) => sp.GetRequiredService<CashReconciliationService>().RunAsync(accountId, null, null, id, name));
}
