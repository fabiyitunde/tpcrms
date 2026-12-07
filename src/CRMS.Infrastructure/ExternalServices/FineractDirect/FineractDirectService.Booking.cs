using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.ExternalServices.FineractDirect;

// Booking reconciliation and drawdowns (CRMS-LR-003). The lookup reads only; the drawdown is the one write,
// sent only after two people approved it, and always read back afterwards.
public partial class FineractDirectService
{
    public async Task<Result<long?>> FindLoanIdByExternalIdAsync(string externalId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(externalId))
            return Result.Failure<long?>("No reference to look the loan up by.");
        try
        {
            var url = $"loans?externalId={Uri.EscapeDataString(externalId.Trim())}";
            _logger.LogInformation("Fineract: GET {Url}", url);
            var response = await _httpClient.GetAsync(url, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return Result.Success<long?>(null);
            if (!response.IsSuccessStatusCode)
                return Result.Failure<long?>(CoreBankingErrorText.Describe(response.StatusCode, body));
            if (string.IsNullOrWhiteSpace(body))
                return Result.Success<long?>(null);

            using var doc = JsonDocument.Parse(body);
            var element = doc.RootElement;
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("pageItems", out var items))
                element = items;
            if (element.ValueKind == JsonValueKind.Array)
            {
                // Core banking filters by the reference; take the one whose externalId is exactly ours.
                foreach (var item in element.EnumerateArray())
                {
                    if (item.TryGetProperty("externalId", out var ext) && ext.ValueKind == JsonValueKind.String
                        && !string.Equals(ext.GetString(), externalId.Trim(), StringComparison.Ordinal))
                        continue;
                    if (item.TryGetProperty("id", out var id) && id.TryGetInt64(out var loanId) && loanId > 0)
                        return Result.Success<long?>(loanId);
                }
                return Result.Success<long?>(null);
            }
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("id", out var single) && single.TryGetInt64(out var one) && one > 0)
                return Result.Success<long?>(one);
            return Result.Success<long?>(null);
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract: loan lookup by externalId '{ExternalId}' failed", externalId);
            return Result.Failure<long?>($"Core banking could not be asked: {ex.Message}");
        }
    }

    public async Task<Result<FineractTrancheResult>> DisburseTrancheAsync(FineractTrancheRequest request, CancellationToken ct = default)
    {
        var command = request.ToSavings ? "disburseToSavings" : "disburse";
        var body = new Dictionary<string, object>
        {
            ["dateFormat"] = "dd MMMM yyyy",
            ["locale"] = "en",
            ["actualDisbursementDate"] = request.DisbursedOn.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture),
            ["transactionAmount"] = request.Amount,
            ["externalId"] = request.ExternalId,
            ["note"] = $"Facility drawdown {request.ExternalId}, approved in the CRMS",
        };
        HttpResponseMessage response;
        try
        {
            _logger.LogInformation("Fineract: drawdown {ExternalId} of {Amount} on loan {LoanId}", request.ExternalId, request.Amount, request.LoanId);
            response = await _httpClient.PostAsJsonAsync($"loans/{request.LoanId}?command={command}", body, ct);
        }
        catch (Exception ex) when (IsNoAnswer(ex, ct))
        {
            _logger.LogError(ex, "Fineract: drawdown {ExternalId} got no answer; it must be read back, never resent blind.", request.ExternalId);
            return Result.Success(new FineractTrancheResult(false, true, false, "Core banking did not answer."));
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            // Sorted as postings are: only a clear refusal (validation, a business rule, not found, not authorised) is
            // definite. A server or gateway error, a timeout, a conflict, a data-integrity error or a duplicate
            // reference may mean the disbursement landed, so it is read back, never treated as refused.
            var (outcome, _, error) = FineractPostingMapper.Classify(response.StatusCode, text);
            _logger.LogWarning("Fineract: drawdown {ExternalId} answered {Status} ({Outcome}): {Body}",
                request.ExternalId, (int)response.StatusCode, outcome, text);
            return Result.Success(outcome == FineractWriteOutcome.Rejected
                ? new FineractTrancheResult(false, false, false, error)
                : new FineractTrancheResult(false, true, false, error));
        }
        if (PendingCommandId(text) is { } commandId)
            return Result.Success(new FineractTrancheResult(false, false, true,
                $"Core banking is holding the drawdown for approval by a second user there (request {commandId})."));
        return Result.Success(new FineractTrancheResult(true, false, false, null));
    }
}
