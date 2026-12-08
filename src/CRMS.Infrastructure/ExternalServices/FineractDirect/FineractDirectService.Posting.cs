using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.ExternalServices.FineractDirect;

// Postings (CRMS-LR-013). The only money writes after booking, called by the posting orchestrator alone. Every
// answer is classified rather than thrown, because what matters is whether core banking may have applied it:
// a lost answer, a server error and the generic data-integrity error all leave that open (Unknown), and only a
// read of the loan settles it.
public partial class FineractDirectService
{
    public Task<FineractWriteResult> PostLoanTransactionAsync(FineractLoanTransactionRequest request, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["dateFormat"] = "dd MMMM yyyy",
            ["locale"] = "en",
            ["transactionDate"] = PostingDay(request.TransactionDate),
            ["transactionAmount"] = request.Amount,
            ["externalId"] = request.ExternalId,
            ["note"] = request.Note,
        };
        if (request.PaymentTypeId is { } pt) body["paymentTypeId"] = pt;
        return SendPostingAsync($"loans/{request.LoanId}/transactions?command={request.Command}", body, request.IdempotencyKey ?? request.ExternalId,
            request.Command, ct);
    }

    public async Task<FineractWriteResult> UndoLoanTransactionAsync(long loanId, long transactionId, DateOnly transactionDate, string? note,
        CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        // Core banking finds the transaction by id alone and undoes one already undone again (posting its GL reversal
        // twice), so the CRMS reads the loan first and refuses both itself.
        var loan = await GetLoanWithTransactionsAsync(loanId, ct);
        if (loan.IsFailure)
            return new FineractWriteResult(FineractWriteOutcome.Blocked, null, null, null, null,
                $"The loan could not be read before the reversal, so nothing was sent: {loan.Error}", started, DateTime.UtcNow, "undo");
        var tx = loan.Value.Transactions.FirstOrDefault(t => t.Id == transactionId);
        if (tx is null)
            return new FineractWriteResult(FineractWriteOutcome.Blocked, null, null, null, null,
                $"Transaction {transactionId} is not on loan {loanId}; nothing was sent.", started, DateTime.UtcNow, "undo");
        if (tx.ManuallyReversed)
            return new FineractWriteResult(FineractWriteOutcome.AlreadyApplied, transactionId, null, null, null,
                $"Transaction {transactionId} is already reversed; nothing was sent.", started, DateTime.UtcNow, "undo");

        var body = new Dictionary<string, object?>
        {
            ["dateFormat"] = "dd MMMM yyyy",
            ["locale"] = "en",
            ["transactionDate"] = PostingDay(transactionDate),
            ["transactionAmount"] = 0,
            ["note"] = note,
        };
        return await SendPostingAsync($"loans/{loanId}/transactions/{transactionId}?command=undo", body, null, "undo", ct);
    }

    public async Task<FineractWriteResult> AdjustLoanTransactionAsync(FineractAdjustRequest request, CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        // As with undo: core banking finds the transaction by id alone and adjusts one already reversed, so the CRMS reads the
        // loan first and refuses both itself (CRMS-LR-014 BELONGS, REV-005).
        var loan = await GetLoanWithTransactionsAsync(request.LoanId, ct);
        if (loan.IsFailure)
            return new FineractWriteResult(FineractWriteOutcome.Blocked, null, null, null, null,
                $"The loan could not be read before the partial reversal, so nothing was sent: {loan.Error}", started, DateTime.UtcNow, "adjust");
        var tx = loan.Value.Transactions.FirstOrDefault(t => t.Id == request.TransactionId);
        if (tx is null)
            return new FineractWriteResult(FineractWriteOutcome.Blocked, null, null, null, null,
                $"Transaction {request.TransactionId} is not on loan {request.LoanId}; nothing was sent.", started, DateTime.UtcNow, "adjust");
        if (tx.ManuallyReversed)
        {
            var replacement = loan.Value.Transactions.FirstOrDefault(t => t.ExternalId == request.ExternalId && !t.ManuallyReversed);
            return replacement is not null
                ? new FineractWriteResult(FineractWriteOutcome.AlreadyApplied, replacement.Id, null, null, null,
                    $"Transaction {request.TransactionId} is already adjusted to {replacement.Id}; nothing was sent.", started, DateTime.UtcNow, "adjust")
                : new FineractWriteResult(FineractWriteOutcome.Blocked, null, null, null, null,
                    $"Transaction {request.TransactionId} is already reversed by something else; nothing was sent.", started, DateTime.UtcNow, "adjust");
        }
        if (request.RemainingAmount <= 0 || request.RemainingAmount >= tx.Amount)
            return new FineractWriteResult(FineractWriteOutcome.Blocked, null, null, null, null,
                $"What stays on the loan ({request.RemainingAmount:N2}) must be more than zero and less than the transaction's {tx.Amount:N2}; nothing was sent.",
                started, DateTime.UtcNow, "adjust");

        // The replacement stands in for the original: same date and payment type, so the loan's schedule and channel stay as they were.
        var body = new Dictionary<string, object?>
        {
            ["dateFormat"] = "dd MMMM yyyy",
            ["locale"] = "en",
            ["transactionDate"] = PostingDay(tx.Date),
            ["transactionAmount"] = request.RemainingAmount,
            ["externalId"] = request.ExternalId,
            ["note"] = request.Note,
        };
        if ((request.PaymentTypeId ?? tx.PaymentTypeId) is { } pt) body["paymentTypeId"] = pt;
        return await SendPostingAsync($"loans/{request.LoanId}/transactions/{request.TransactionId}", body, request.ExternalId, "adjust", ct);
    }

    public Task<FineractWriteResult> AddLoanChargeAsync(FineractLoanChargeRequest request, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["dateFormat"] = "dd MMMM yyyy",
            ["locale"] = "en",
            ["chargeId"] = request.ChargeId,
            ["amount"] = request.Amount,
            ["dueDate"] = PostingDay(request.DueDate),
            ["externalId"] = request.ExternalId,
        };
        return SendPostingAsync($"loans/{request.LoanId}/charges", body, request.IdempotencyKey ?? request.ExternalId, "charge", ct);
    }

    public async Task<Result<IReadOnlyList<FineractLoanCharge>>> GetLoanChargesAsync(long loanId, CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync($"loans/{loanId}/charges", ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return Result.Failure<IReadOnlyList<FineractLoanCharge>>(CoreBankingErrorText.Describe(response.StatusCode, text));
            return Result.Success(FineractPostingMapper.MapCharges(text));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract loan charges read error for loanId={LoanId}", loanId);
            return Result.Failure<IReadOnlyList<FineractLoanCharge>>($"Core banking error: {ex.Message}");
        }
    }

    private async Task<FineractWriteResult> SendPostingAsync(string url, Dictionary<string, object?> body, string? idempotencyKey, string operation,
        CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(body);
        var started = DateTime.UtcNow;
        var watch = Stopwatch.StartNew();
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            // Core banking ignores it (the CRMS's own records are the duplicate guard); sent so an attempt shows what went.
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
                message.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            _logger.LogInformation("Fineract: POST {Url} ({Operation})", url, operation);
            var response = await _httpClient.SendAsync(message, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            var completed = started + watch.Elapsed;
            var (outcome, resourceId, error) = FineractPostingMapper.Classify(response.StatusCode, text);
            if (outcome != FineractWriteOutcome.Committed)
                _logger.LogWarning("Fineract posting {Operation} answered {Status} ({Outcome}): {Body}", operation, (int)response.StatusCode, outcome, text);
            return new FineractWriteResult(outcome, resourceId, (int)response.StatusCode, json, text, error, started, completed, operation);
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A timeout or a dropped connection after the request left: core banking may have committed it.
            _logger.LogError(ex, "Fineract posting {Operation} got no answer", operation);
            return new FineractWriteResult(FineractWriteOutcome.Unknown, null, null, json, null,
                $"Core banking did not answer ({ex.GetType().Name}: {ex.Message}); it may or may not have applied the posting.",
                started, started + watch.Elapsed, operation);
        }
    }

    private static string PostingDay(DateOnly d) => d.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture);
}

/// <summary>Reads core banking's answers to postings. Public so the classification is tested against captured answers.</summary>
public static class FineractPostingMapper
{
    /// <summary>
    /// Committed only on success naming a resource; awaiting approval on success naming only a command (core banking's
    /// own maker-checker); Rejected only on a refusal that applies nothing (validation, a business rule, not found,
    /// not authorised); Unknown on a server error, a timeout, a conflict, core banking's generic data-integrity error,
    /// or its "externalId must be unique" validation error (<see cref="IsDuplicateReference"/>), the last two being how it
    /// refuses a second transaction with the same externalId, and so may mean the first one landed.
    /// </summary>
    public static (FineractWriteOutcome Outcome, long? ResourceId, string? Error) Classify(HttpStatusCode status, string? body)
    {
        var code = (int)status;
        if (code is >= 200 and < 300)
        {
            long? resource = null, command = null;
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                resource = FineractServicingMapper.ResourceId(doc.RootElement);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("commandId", out var c) && c.TryGetInt64(out var cv))
                    command = cv;
            }
            catch (JsonException)
            {
            }
            if (resource is { } r) return (FineractWriteOutcome.Committed, r, null);
            if (command is not null)
                return (FineractWriteOutcome.AwaitingCoreBankingApproval, null, "Core banking is holding the posting for approval by a second user there.");
            return (FineractWriteOutcome.Unknown, null, "Core banking answered success without naming what it posted.");
        }

        var text = CoreBankingErrorText.Describe(status, body);
        if (IsDuplicateReference(body))
            return (FineractWriteOutcome.Unknown, null,
                "Core banking says it already holds a transaction under this reference, so an earlier attempt may have landed: " + text);
        if (IsIntegrityError(body))
            return (FineractWriteOutcome.Unknown, null,
                "Core banking refused it with its generic data-integrity error, which is also how it refuses a reference it already holds: " + text);
        if (code >= 500 || status is HttpStatusCode.RequestTimeout or HttpStatusCode.Conflict or HttpStatusCode.GatewayTimeout)
            return (FineractWriteOutcome.Unknown, null, text);
        return (FineractWriteOutcome.Rejected, null, text);
    }

    /// <summary>
    /// Core banking's refusal of a loan transaction whose externalId it already holds. In the core banking source
    /// (LoanWritePlatformServiceJpaRepositoryImpl and LoanAccountDomainServiceJpa, saveAndFlush...WithDataIntegrityViolationChecks)
    /// the unique key external_id_UNIQUE on m_loan_transaction is turned into a 400 validation error with the code
    /// validation.msg.loan.transaction.externalId.value.must.be.unique. It reads like a plain validation refusal, but it
    /// means a transaction under that reference is already on core banking, so it is never a definite refusal.
    /// </summary>
    public static bool IsDuplicateReference(string? body) =>
        body is not null && body.Contains("value.must.be.unique", StringComparison.OrdinalIgnoreCase)
                         && body.Contains("externalId", StringComparison.OrdinalIgnoreCase);

    public static bool IsIntegrityError(string? body) =>
        body is not null && (body.Contains("data.integrity", StringComparison.OrdinalIgnoreCase)
            || body.Contains("Data integrity", StringComparison.OrdinalIgnoreCase)
            || body.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<FineractLoanCharge> MapCharges(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root
            : root.ValueKind == JsonValueKind.Object && root.TryGetProperty("pageItems", out var page) ? page : default;
        var charges = new List<FineractLoanCharge>();
        if (items.ValueKind != JsonValueKind.Array) return charges;
        foreach (var c in items.EnumerateArray())
        {
            if (!c.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var id)) continue;
            var chargeId = c.TryGetProperty("chargeId", out var ch) && ch.TryGetInt64(out var chv) ? chv : 0;
            var amount = c.TryGetProperty("amount", out var am) && am.TryGetDecimal(out var amv) ? amv : 0m;
            DateOnly? due = null;
            if (c.TryGetProperty("dueDate", out var dd) && dd.ValueKind == JsonValueKind.Array && dd.GetArrayLength() == 3)
                due = new DateOnly(dd[0].GetInt32(), dd[1].GetInt32(), dd[2].GetInt32());
            var external = c.TryGetProperty("externalId", out var ex) && ex.ValueKind == JsonValueKind.String ? ex.GetString() : null;
            var name = c.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String ? nm.GetString() : null;
            var currency = c.TryGetProperty("currency", out var cur) && cur.ValueKind == JsonValueKind.Object
                && cur.TryGetProperty("code", out var cc) ? cc.GetString() : null;
            charges.Add(new FineractLoanCharge(id, chargeId, name, amount, due, external, currency));
        }
        return charges;
    }
}
