using System.Globalization;
using System.Text.Json;
using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.ExternalServices.FineractDirect;

// Servicing read-back (CRMS-LR-005, LR-010): what core banking holds for a booked loan. Reads only.
public partial class FineractDirectService
{
    // Core banking pages the run history and journal; one page this size covers a loan's lifetime.
    private const int PageLimit = 500;

    public async Task<Result<FineractLoanWithTransactions>> GetLoanWithTransactionsAsync(long loanId, CancellationToken ct = default)
    {
        try
        {
            var url = $"loans/{loanId}?associations=transactions,repaymentSchedule";
            _logger.LogInformation("Fineract: GET {Url}", url);
            var response = await _httpClient.GetAsync(url, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Fineract loan transactions failed ({Status}): {Body}", response.StatusCode, body);
                return Result.Failure<FineractLoanWithTransactions>(CoreBankingErrorText.Describe(response.StatusCode, body));
            }
            return FineractServicingMapper.MapLoanWithTransactions(body, DateTime.UtcNow, _jsonOptions);
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract loan transactions error for loanId={LoanId}", loanId);
            return Result.Failure<FineractLoanWithTransactions>($"Core banking error: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<FineractStandingInstructionRun>>> GetStandingInstructionHistoryAsync(
        StandingInstructionHistoryQuery query, CancellationToken ct = default)
    {
        try
        {
            var parts = new List<string> { $"limit={PageLimit}" };
            if (query.ClientId is { } clientId) parts.Add($"clientId={clientId}");
            if (query.FromAccountId is { } fromAccount)
            {
                parts.Add($"fromAccountId={fromAccount}");
                parts.Add("fromAccountType=2");
            }
            if (query.FromDate is not null || query.ToDate is not null)
            {
                parts.Add("dateFormat=yyyy-MM-dd");
                parts.Add("locale=en");
                if (query.FromDate is { } from) parts.Add($"fromDate={from:yyyy-MM-dd}");
                if (query.ToDate is { } to) parts.Add($"toDate={to:yyyy-MM-dd}");
            }
            var url = "standinginstructionrunhistory?" + string.Join('&', parts);
            _logger.LogInformation("Fineract: GET {Url}", url);
            var response = await _httpClient.GetAsync(url, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Fineract standing-instruction history failed ({Status}): {Body}", response.StatusCode, body);
                return Result.Failure<IReadOnlyList<FineractStandingInstructionRun>>(CoreBankingErrorText.Describe(response.StatusCode, body));
            }
            return Result.Success(FineractServicingMapper.MapStandingInstructionHistory(body));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract standing-instruction history error");
            return Result.Failure<IReadOnlyList<FineractStandingInstructionRun>>($"Core banking error: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<FineractJournalEntry>>> GetJournalEntriesForTransactionAsync(
        long loanId, long transactionId, CancellationToken ct = default)
    {
        try
        {
            var url = $"journalentries?loanId={loanId}&transactionId=L{transactionId}&limit={PageLimit}";
            _logger.LogInformation("Fineract: GET {Url}", url);
            var response = await _httpClient.GetAsync(url, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Fineract journal entries failed ({Status}): {Body}", response.StatusCode, body);
                return Result.Failure<IReadOnlyList<FineractJournalEntry>>(CoreBankingErrorText.Describe(response.StatusCode, body));
            }
            return Result.Success(FineractServicingMapper.MapJournalEntries(body));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract journal entries error for loanId={LoanId}, transaction {TransactionId}", loanId, transactionId);
            return Result.Failure<IReadOnlyList<FineractJournalEntry>>($"Core banking error: {ex.Message}");
        }
    }
}

/// <summary>
/// Reads core banking's servicing answers into the CRMS's records. Lenient on shape, strict on money:
/// a date may come as [y, m, d] or as text, a page may be wrapped or bare, but a transaction without an
/// id or a date is refused rather than guessed. Public so the mapping is tested against captured
/// responses.
/// </summary>
public static class FineractServicingMapper
{
    public static Result<FineractLoanWithTransactions> MapLoanWithTransactions(string json, DateTime readAtUtc, JsonSerializerOptions? options = null)
    {
        var typed = JsonSerializer.Deserialize<FineractLoanDetailResponse>(json, options ?? new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (typed is null)
            return Result.Failure<FineractLoanWithTransactions>("Empty response from core banking");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var currency = Str(Obj(root, "currency"), "code");

        var transactions = new List<FineractLoanTransaction>();
        if (root.TryGetProperty("transactions", out var txs) && txs.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in txs.EnumerateArray())
            {
                var mapped = MapTransaction(t, currency);
                if (mapped is null)
                    return Result.Failure<FineractLoanWithTransactions>(
                        "Core banking returned a loan transaction without an id, type or date; the loan was not read.");
                transactions.Add(mapped);
            }
        }

        return Result.Success(new FineractLoanWithTransactions(
            Loan: FineractDirectService.MapLoanDetail(typed),
            ExternalId: Str(root, "externalId"),
            ClientId: Long(root, "clientId"),
            LinkedAccountId: Long(Obj(root, "linkedAccount"), "id"),
            CurrencyCode: currency,
            TotalOverpaid: Dec(root, "totalOverpaid") ?? Dec(Obj(root, "summary"), "totalOverpaid") ?? 0m,
            Transactions: transactions.OrderBy(t => t.Id).ToList(),
            ReadAtUtc: readAtUtc));
    }

    private static FineractLoanTransaction? MapTransaction(JsonElement t, string? loanCurrency)
    {
        var id = Long(t, "id");
        var type = Obj(t, "type");
        var typeId = (int?)Long(type, "id");
        var date = Date(t, "date");
        if (id is null || typeId is null || date is null)
            return null;

        var payment = Obj(t, "paymentDetailData");
        var paymentType = Obj(payment, "paymentType");
        var transfer = Obj(t, "transfer");
        return new FineractLoanTransaction(
            Id: id.Value,
            TypeId: typeId.Value,
            TypeCode: Str(type, "code"),
            TypeValue: Str(type, "value"),
            Date: date.Value,
            SubmittedOn: Date(t, "submittedOnDate"),
            Amount: Dec(t, "amount") ?? 0m,
            PrincipalPortion: Dec(t, "principalPortion") ?? 0m,
            InterestPortion: Dec(t, "interestPortion") ?? 0m,
            FeeChargesPortion: Dec(t, "feeChargesPortion") ?? 0m,
            PenaltyChargesPortion: Dec(t, "penaltyChargesPortion") ?? 0m,
            OverpaymentPortion: Dec(t, "overpaymentPortion") ?? 0m,
            OutstandingLoanBalance: Dec(t, "outstandingLoanBalance"),
            ExternalId: Str(t, "externalId"),
            ManuallyReversed: Bool(t, "manuallyReversed") ?? false,
            PaymentTypeId: Long(paymentType, "id"),
            PaymentTypeName: Str(paymentType, "name"),
            PaymentTypeIsCash: Bool(paymentType, "isCashPayment"),
            ReceiptNumber: Str(payment, "receiptNumber"),
            TransferId: Long(transfer, "id"),
            TransferDescription: Str(transfer, "transferDescription"),
            CurrencyCode: Str(Obj(t, "currency"), "code") ?? loanCurrency);
    }

    public static IReadOnlyList<FineractStandingInstructionRun> MapStandingInstructionHistory(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var runs = new List<FineractStandingInstructionRun>();
        foreach (var r in Items(doc.RootElement))
        {
            var instructionId = Long(r, "standingInstructionId");
            if (instructionId is null)
                continue;
            var from = Obj(r, "fromAccount");
            var to = Obj(r, "toAccount");
            runs.Add(new FineractStandingInstructionRun(
                StandingInstructionId: instructionId.Value,
                Name: Str(r, "name"),
                FromAccountId: Long(from, "id"),
                FromAccountNo: Str(from, "accountNo"),
                ToAccountTypeId: (int?)Long(Obj(r, "toAccountType"), "id"),
                ToAccountId: Long(to, "id"),
                ToAccountNo: Str(to, "accountNo"),
                ClientId: Long(Obj(r, "fromClient"), "id"),
                Amount: Dec(r, "amount") ?? 0m,
                Status: Str(r, "status") ?? "",
                ExecutionDate: Date(r, "executionTime"),
                ErrorLog: Str(r, "errorLog")));
        }
        return runs;
    }

    public static IReadOnlyList<FineractJournalEntry> MapJournalEntries(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var entries = new List<FineractJournalEntry>();
        foreach (var e in Items(doc.RootElement))
        {
            var id = Long(e, "id");
            if (id is null)
                continue;
            entries.Add(new FineractJournalEntry(
                Id: id.Value,
                GlAccountId: Long(e, "glAccountId") ?? 0,
                GlAccountName: Str(e, "glAccountName"),
                GlAccountCode: Str(e, "glAccountCode"),
                GlAccountType: Str(Obj(e, "glAccountType"), "value"),
                TransactionDate: Date(e, "transactionDate"),
                EntryType: Str(Obj(e, "entryType"), "value") ?? "",
                Amount: Dec(e, "amount") ?? 0m,
                TransactionId: Str(e, "transactionId"),
                EntityId: Long(e, "entityId"),
                Reversed: Bool(e, "reversed") ?? false));
        }
        return entries;
    }

    // ── Lenient readers ──────────────────────────────────────────────────────────────────────────

    private static IEnumerable<JsonElement> Items(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array ? root.EnumerateArray()
        : root.ValueKind == JsonValueKind.Object && root.TryGetProperty("pageItems", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray()
            : [];

    private static JsonElement? Obj(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static JsonElement? Prop(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    private static string? Str(JsonElement? e, string name) => Prop(e, name) is { } v
        ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()
        : null;

    private static long? Long(JsonElement? e, string name) => Prop(e, name) is { } v
        ? v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n
          : v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s
          : null
        : null;

    private static decimal? Dec(JsonElement? e, string name) => Prop(e, name) is { } v
        ? v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var n) ? n
          : v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var s) ? s
          : null
        : null;

    private static bool? Bool(JsonElement? e, string name) => Prop(e, name) is { } v
        ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null }
        : null;

    /// <summary>Core banking writes a date as [year, month, day], or as text when a date format was asked for.</summary>
    private static DateOnly? Date(JsonElement? e, string name)
    {
        if (Prop(e, name) is not { } v)
            return null;
        if (v.ValueKind == JsonValueKind.Array)
        {
            var parts = v.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Number).Select(p => p.GetInt32()).ToList();
            if (parts.Count < 3) return null;
            try { return new DateOnly(parts[0], parts[1], parts[2]); } catch (ArgumentOutOfRangeException) { return null; }
        }
        if (v.ValueKind == JsonValueKind.String)
        {
            var text = v.GetString();
            if (DateOnly.TryParseExact(text, ["yyyy-MM-dd", "dd MMMM yyyy", "d MMMM yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return DateOnly.FromDateTime(dt);
        }
        return null;
    }
}
