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

    public async Task<Result<IReadOnlyList<FineractLoggedCommand>>> GetLoanCommandLogAsync(long? loanId, string? actionName = null,
        DateTime? madeFromUtc = null, CancellationToken ct = default)
    {
        // The audit log lists every processing result (waiting, run, rejected); /makercheckers lists only the waiting ones.
        // A command core banking's checker deleted is removed from the table, so it is not listed at all. Core banking
        // keeps made_on_date in the tenant's time zone (Lagos, UTC+1), so a day's margin is taken off the lower bound.
        var url = "audits?entityName=LOAN&includeJson=true"
                  + (loanId is { } id ? $"&resourceId={id}" : "")
                  + (string.IsNullOrWhiteSpace(actionName) ? "" : $"&actionName={Uri.EscapeDataString(actionName.Trim().ToUpperInvariant())}")
                  + (madeFromUtc is { } from
                      ? $"&makerDateTimeFrom={Uri.EscapeDataString(from.AddDays(-1).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))}"
                      : "");
        try
        {
            _logger.LogInformation("Fineract: GET {Url}", url);
            var response = await _httpClient.GetAsync(url, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return Result.Failure<IReadOnlyList<FineractLoggedCommand>>(CoreBankingErrorText.Describe(response.StatusCode, body));
            return Result.Success(ParseCommandLog(body));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract: command log of loan {LoanId} could not be read", loanId);
            return Result.Failure<IReadOnlyList<FineractLoggedCommand>>($"Core banking could not be asked: {ex.Message}");
        }
    }

    /// <summary>Core banking's audit rows (a plain array, or a page with pageItems) as the CRMS reads them.</summary>
    internal static IReadOnlyList<FineractLoggedCommand> ParseCommandLog(string? body)
    {
        var list = new List<FineractLoggedCommand>();
        if (string.IsNullOrWhiteSpace(body)) return list;
        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement;
        if (items.ValueKind == JsonValueKind.Object && items.TryGetProperty("pageItems", out var page))
            items = page;
        if (items.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in items.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt64(out var id)) continue;
            var result = Text(e, "processingResult");
            list.Add(new FineractLoggedCommand(id, Text(e, "actionName") ?? "", Text(e, "entityName") ?? "",
                e.TryGetProperty("resourceId", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetInt64(out var rid) ? rid : null,
                StateOf(result), result, When(e, "madeOnDate"), Text(e, "maker"), When(e, "checkedOnDate"), Text(e, "checker"),
                ExternalIdIn(Text(e, "commandAsJson"))));
        }
        return list;
    }

    /// <summary>
    /// Core banking's processing result, as its enum's message code ("awaiting.approval", "processed", "rejected") or
    /// its label ("Awaiting Approval", "Processed", "Rejected").
    /// </summary>
    internal static FineractCommandState StateOf(string? processingResult)
    {
        var p = (processingResult ?? "").Replace(".", "").Replace(" ", "").Replace("_", "").ToLowerInvariant();
        if (p.Contains("awaitingapproval") || p == "2") return FineractCommandState.AwaitingApproval;
        if (p.Contains("rejected") || p == "3") return FineractCommandState.Rejected;
        if (p.Contains("processed") || p == "1") return FineractCommandState.Processed;
        return FineractCommandState.Other;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    /// <summary>Core banking writes its times as epoch milliseconds; a string or a [y,m,d,h,m,s] array is read too.</summary>
    private static DateTime? When(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var ms))
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        if (v.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return parsed.UtcDateTime;
        if (v.ValueKind == JsonValueKind.Array)
        {
            var parts = v.EnumerateArray().Select(x => x.TryGetInt32(out var n) ? n : 0).ToArray();
            if (parts.Length >= 3)
                return new DateTime(parts[0], Math.Max(1, parts[1]), Math.Max(1, parts[2]), parts.ElementAtOrDefault(3),
                    parts.ElementAtOrDefault(4), parts.ElementAtOrDefault(5), DateTimeKind.Utc);
        }
        return null;
    }

    /// <summary>The externalId the command's own body carried, if any.</summary>
    private static string? ExternalIdIn(string? commandJson)
    {
        if (string.IsNullOrWhiteSpace(commandJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(commandJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("externalId", out var x)
                   && x.ValueKind == JsonValueKind.String
                ? x.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
