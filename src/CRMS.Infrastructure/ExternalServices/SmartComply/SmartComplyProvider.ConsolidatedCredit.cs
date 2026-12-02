using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using CRMS.Application.CreditBureau;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.ExternalServices.SmartComply;

/// <summary>
/// The consolidated credit calls (/api/v2/credit/...). One POST asks every bureau; the answer has a
/// section per bureau and a structured error code on failure, so nothing here matches on message
/// text. The older per-bureau methods in the main file stay as they are until SmartComply retires
/// those endpoints.
/// </summary>
public partial class SmartComplyProvider
{
    public Task<SmartComplyCreditPull> GetConsolidatedIndividualSummaryAsync(string bvn, CancellationToken ct = default) =>
        PullConsolidatedAsync(SmartComplyCreditProduct.IndividualSummary, SmartComplyEndpoints.CreditV2.IndividualSummary,
            new { bvn }, $"BVN {MaskBvn(bvn)}", ct);

    public Task<SmartComplyCreditPull> GetConsolidatedIndividualFullAsync(string bvn, CancellationToken ct = default) =>
        PullConsolidatedAsync(SmartComplyCreditProduct.IndividualFull, SmartComplyEndpoints.CreditV2.IndividualFull,
            new { bvn }, $"BVN {MaskBvn(bvn)}", ct);

    public Task<SmartComplyCreditPull> GetConsolidatedBusinessReportAsync(string rcNumber, CancellationToken ct = default)
    {
        // The bureaus want the prefix (RC, BN or IT); a bare number is sent as RC, as for the older calls.
        var registration_number = BureauRegistrationNumber(rcNumber);
        return PullConsolidatedAsync(SmartComplyCreditProduct.Business, SmartComplyEndpoints.CreditV2.Business,
            new { registration_number }, registration_number, ct);
    }

    private async Task<SmartComplyCreditPull> PullConsolidatedAsync(
        SmartComplyCreditProduct product, string endpoint, object body, string subject, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        int? status = null;
        string? raw = null;
        string? requestId = null;
        try
        {
            _logger.LogInformation("Requesting SmartComply consolidated {Product} for {Subject}", product, subject);
            using var response = await _httpClient.PostAsJsonAsync(endpoint, body, ct);
            status = (int)response.StatusCode;
            requestId = response.Headers.TryGetValues("x-request-id", out var ids) ? ids.FirstOrDefault() : null;
            raw = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();
            var ms = (int)sw.ElapsedMilliseconds;

            if (status == 200)
            {
                var pull = ReadConsolidatedReport(product, raw, requestId, ms);
                if (pull.Report is { } report)
                    _logger.LogInformation("SmartComply {Product} {ReportId} for {Subject}: {Status}, {Answered} of {Total} bureaus answered, {Ms} ms",
                        product, report.ReportId, subject, report.ReportStatus, report.Answered.Count, report.Sections.Count, ms);
                else
                    _logger.LogWarning("SmartComply {Product} for {Subject}: HTTP 200 but the report could not be read: {Error}", product, subject, pull.ErrorMessage);
                return pull;
            }

            var failed = ReadConsolidatedError(product, status.Value, raw, requestId, ms);
            _logger.LogWarning("SmartComply {Product} for {Subject} failed: HTTP {Status} {Code} - {Message} (x-request-id {RequestId})",
                product, subject, status, failed.ErrorCode, failed.ErrorMessage, requestId ?? "none");
            return failed;
        }
        catch (HttpRequestException ex)
        {
            sw.Stop();
            _logger.LogError(ex, "SmartComply {Product} for {Subject}: connection error", product, subject);
            return new SmartComplyCreditPull(product, status, null, "connection_error", $"Connection error: {ex.Message}", raw, (int)sw.ElapsedMilliseconds, requestId);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            _logger.LogError(ex, "SmartComply {Product} for {Subject}: timed out after {Seconds}s", product, subject, _settings.TimeoutSeconds);
            return new SmartComplyCreditPull(product, status, null, "timeout",
                $"SmartComply did not answer within {_settings.TimeoutSeconds} seconds.", raw, (int)sw.ElapsedMilliseconds, requestId);
        }
    }

    // ── Reading a 200 ─────────────────────────────────────────────────────────────────────────────

    private SmartComplyCreditPull ReadConsolidatedReport(SmartComplyCreditProduct product, string raw, string? requestId, int ms)
    {
        ConsolidatedEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<ConsolidatedEnvelope>(raw, _jsonOptions);
        }
        catch (JsonException ex)
        {
            return new SmartComplyCreditPull(product, 200, null, "unreadable_response",
                $"SmartComply answered HTTP 200 but the body is not a report we can read: {ex.Message}", raw, ms, requestId);
        }

        if (envelope?.Data is null)
            return new SmartComplyCreditPull(product, 200, null, "unreadable_response",
                $"SmartComply answered HTTP 200 without a report: {envelope?.Message ?? envelope?.ErrorCode ?? "empty body"}", raw, ms, requestId);

        var report = MapConsolidatedReport(product, envelope.Data, SectionRawTexts(raw));
        return new SmartComplyCreditPull(product, 200, report, null, null, raw, ms, requestId);
    }

    /// <summary>Each bureau section exactly as it arrived, so it can be stored without re-serialising.</summary>
    private static string[] SectionRawTexts(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("bureaus", out var bureaus)
                && bureaus.ValueKind == JsonValueKind.Array)
                return bureaus.EnumerateArray().Select(b => b.GetRawText()).ToArray();
        }
        catch (JsonException) { }
        return [];
    }

    internal static SmartComplyConsolidatedCreditReport MapConsolidatedReport(SmartComplyCreditProduct product, ConsolidatedReportData d, string[] sectionRaw)
    {
        var sections = (d.Bureaus ?? []).Select((s, i) => MapSection(s, i < sectionRaw.Length ? sectionRaw[i] : "{}")).ToList();
        var subject = d.Subject ?? new ConsolidatedSubject();
        return new SmartComplyConsolidatedCreditReport(
            ReportId: d.ReportId ?? string.Empty,
            Product: product,
            SchemaVersion: d.SchemaVersion ?? 1,
            ReportStatus: d.ReportStatus ?? (sections.Any(s => s.Status == SmartComplyBureauStatus.Unavailable) ? "partial" : "complete"),
            HasCreditHistory: d.HasCreditHistory,
            RetrievedAt: Stamp(d.RetrievedAt) ?? DateTime.UtcNow,
            SearchedAt: Stamp(d.SearchedAt),
            Warnings: d.Warnings ?? [],
            Subject: new SmartComplyReportSubject(
                Bvn: subject.Bvn, RegistrationNumber: subject.RegistrationNumber, Name: subject.Name, Gender: subject.Gender,
                DateOfBirth: Day(subject.DateOfBirth), RegistrationDate: Day(subject.RegistrationDate),
                BusinessType: subject.BusinessType, Industry: subject.Industry, TaxId: subject.TaxId, Website: subject.Website,
                Phone: subject.Phone, Email: subject.Email, Address: subject.Address),
            Sections: sections);
    }

    private static SmartComplyBureauSection MapSection(ConsolidatedSection s, string rawJson)
    {
        var name = s.Bureau ?? "UNKNOWN";
        return new SmartComplyBureauSection(
            Bureau: BureauOf(name),
            BureauName: name,
            Status: (s.Status ?? "").ToLowerInvariant() switch
            {
                "ok" => SmartComplyBureauStatus.Ok,
                "no_record" => SmartComplyBureauStatus.NoRecord,
                _ => SmartComplyBureauStatus.Unavailable
            },
            Detail: s.Detail,
            RetrievedAt: Stamp(s.RetrievedAt),
            HasCreditHistory: s.HasCreditHistory,
            LastReported: Day(s.LastReported),
            Totals: s.Totals is null ? null : new SmartComplyBureauTotals(
                s.Totals.Loans, s.Totals.Institutions, s.Totals.ActiveLoans, s.Totals.ClosedLoans, s.Totals.PerformingLoans,
                s.Totals.DelinquentFacilities, s.Totals.OverdueAccounts, Money(s.Totals.Borrowed), Money(s.Totals.Outstanding),
                Money(s.Totals.Overdue), Money(s.Totals.HighestLoan), Money(s.Totals.MonthlyInstalment), s.Totals.MaxDaysOverdue,
                s.Totals.Judgements, Money(s.Totals.JudgementAmount), Day(s.Totals.LastJudgementDate), s.Totals.DishonouredCheques,
                Money(s.Totals.DishonouredAmount), Day(s.Totals.LastDishonouredDate), s.Totals.Rating),
            EnquiryCounts: s.EnquiryCounts is null ? null : new SmartComplyEnquiryCounts(s.EnquiryCounts.Last3Months, s.EnquiryCounts.Last12Months, s.EnquiryCounts.Last36Months),
            Loans: (s.Loans ?? []).Select(l => new SmartComplyBureauLoan(
                l.Lender, l.LenderAddress, l.AccountNumber, l.Type, Money(l.Amount), Money(l.Outstanding), Money(l.Overdue),
                Money(l.Instalment), Money(l.WrittenOff), l.Status, l.PerformanceStatus, l.DaysOverdue, Day(l.DisbursedDate),
                Day(l.MaturityDate), Day(l.LastPaymentDate), Day(l.LastUpdated), Day(l.ReportedDate), l.Duration, l.RepaymentFrequency,
                l.Collateral, Money(l.CollateralValue), l.Guarantor, l.Purpose, l.Reason, l.Ranking,
                (l.PaymentHistory ?? []).Select((p, i) => new SmartComplyPaymentMonth(p.Position ?? i + 1, p.Month, p.Code)).ToList(),
                l.PaymentProfile)).ToList(),
            LoanPerformance: (s.LoanPerformance ?? []).Select(p => new SmartComplyBureauLoanPerformance(
                p.Lender, p.AccountNumber, p.Type, Money(p.Amount), Money(p.Outstanding), Money(p.Overdue), Money(p.MonthlyInstalment),
                p.Status, p.PerformanceStatus, Day(p.DateOpened), Day(p.LastUpdated), p.Duration, p.RepaymentFrequency,
                p.RepaymentBehaviour, p.PaymentProfile, p.LoanCount, p.PerformingCount, p.NonPerformingCount)).ToList(),
            Enquiries: (s.Enquiries ?? []).Select(e => new SmartComplyBureauEnquiry(e.Lender, e.Reason, e.LoanType, e.InstitutionType, Day(e.EnquiryDate), e.ContactPhone)).ToList(),
            Creditors: (s.Creditors ?? []).Select(c => new SmartComplyBureauCreditor(c.SubscriberId, c.Name, c.Phone, c.Address)).ToList(),
            EmploymentHistory: (s.EmploymentHistory ?? []).Select(e => new SmartComplyEmployment(e.Employer, e.Occupation, e.Address, Day(e.ReportedDate))).ToList(),
            AccountTypeCounts: (s.AccountTypeCounts ?? []).Select(a => new SmartComplyAccountTypeCount(a.Type ?? "unknown", a.Good, a.Bad)).ToList(),
            Score: s.Score is null ? null : new SmartComplyBureauScore(
                s.Score.Value, s.Score.Model ?? name, s.Score.Rating, Day(s.Score.ScoreDate), Reasons(s.Score.Reasons),
                (s.Score.Factors ?? []).Select(f => new SmartComplyScoreFactor(f.Name ?? "unknown", f.Score, f.OutOf)).ToList()),
            Guarantors: (s.Guarantors ?? []).Select(g => new SmartComplyGuarantor(g.Name, g.Gender, Day(g.DateOfBirth), g.Phone, g.Address)).ToList(),
            AddressHistory: (s.AddressHistory ?? []).Select(a => new SmartComplyAddressRecord(a.Address, a.Type, Day(a.UpdatedDate))).ToList(),
            PhoneHistory: (s.PhoneHistory ?? []).Select(p => new SmartComplyPhoneRecord(p.Number, p.Type, Day(p.UpdatedDate))).ToList(),
            IdentificationHistory: (s.IdentificationHistory ?? []).Select(i => new SmartComplyIdentityDocument(i.Number, i.Type, Day(i.UpdatedDate))).ToList(),
            Directors: (s.Directors ?? []).Select(x => new SmartComplyBureauDirector(x.Name, Day(x.DateOfBirth), Day(x.AppointedDate))).ToList(),
            ProfileIndicators: (s.ProfileIndicators ?? []).Select(p => new SmartComplyProfileIndicator(p.Code ?? "unknown", p.Description, p.Value)).ToList(),
            HighestDelinquencyRating: s.HighestDelinquencyRating,
            RawJson: rawJson);
    }

    private static CreditBureauProvider BureauOf(string name) => name.Trim().ToUpperInvariant() switch
    {
        "CRC" => CreditBureauProvider.CRC,
        "FIRST_CENTRAL" or "FIRSTCENTRAL" => CreditBureauProvider.FirstCentral,
        "CREDIT_REGISTRY" or "CREDITREGISTRY" => CreditBureauProvider.CreditRegistry,
        _ => CreditBureauProvider.SmartComply
    };

    private static SmartComplyMoney? Money(ConsolidatedMoney? m)
    {
        if (m is null || string.IsNullOrWhiteSpace(m.Amount))
            return null;
        return decimal.TryParse(m.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            ? new SmartComplyMoney(amount, string.IsNullOrWhiteSpace(m.Currency) ? "NGN" : m.Currency.Trim())
            : null;
    }

    private static DateOnly? Day(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return day;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stamp)
            ? DateOnly.FromDateTime(stamp.UtcDateTime)
            : null;
    }

    private static DateTime? Stamp(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stamp)
            ? stamp.UtcDateTime
            : null;

    private static string? Reasons(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Array => string.Join("; ", e.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.ToString())),
        JsonValueKind.Undefined or JsonValueKind.Null => null,
        _ => e.ToString()
    };

    // ── Reading a failure ─────────────────────────────────────────────────────────────────────────

    private SmartComplyCreditPull ReadConsolidatedError(SmartComplyCreditProduct product, int status, string raw, string? requestId, int ms)
    {
        string? code = null, message = null;
        try
        {
            var envelope = JsonSerializer.Deserialize<ConsolidatedEnvelope>(raw, _jsonOptions);
            code = envelope?.ErrorCode;
            message = envelope?.Message ?? envelope?.Detail;
        }
        catch (JsonException) { }

        code ??= status switch
        {
            429 => "throttled",
            401 or 403 => "key_rejected",
            502 or 503 or 504 => "bureau_unavailable",
            _ => $"http_{status}"
        };
        message = string.IsNullOrWhiteSpace(message) ? Truncate(raw.Trim(), 300) : message.Trim();
        return new SmartComplyCreditPull(product, status, null, code, DescribeConsolidatedError(status, code, message), raw, ms, requestId);
    }

    /// <summary>
    /// SmartComply's error, in words for the case. The phrases matter: handlers read "not found"
    /// as a clean no-record outcome, <see cref="BureauErrors"/> recognises the wallet and key texts,
    /// and a rejected key names the host, so two hosts with different keys cannot hide behind a
    /// generic message.
    /// </summary>
    internal static string DescribeConsolidatedError(int status, string code, string message)
    {
        var text = string.IsNullOrWhiteSpace(message) ? $"HTTP {status}" : message;
        return code switch
        {
            "bvn_not_found" => $"Subject not found in credit bureau: {text}",
            "registration_number_not_found" => $"Business not found in credit bureau: {text}",
            "invalid_api_key" or "missing_api_key" or "api_key_disabled" or "key_rejected" =>
                $"API request failed: SmartComply rejected this server's API key ({code} on host {Environment.MachineName}). Check SmartComply:ApiKey in that host's settings.",
            "insufficient_funds" => $"{BureauErrors.WalletShortfallText}: SmartComply refused the call ({text}).",
            "lookup_in_progress" => $"SmartComply is still finishing an earlier lookup for this subject; run the check again in a minute. ({text})",
            "throttled" => $"SmartComply rate limit reached: {text}",
            "bvn_required" or "invalid_bvn" => $"Invalid BVN: {text}",
            "registration_number_required" or "invalid_registration_number" => $"Invalid registration number: {text}",
            "invalid_request" => $"Invalid request: {text}",
            "bureau_error" or "bureau_unavailable" => $"The credit bureaus could not be reached through SmartComply ({code}): {text}",
            "not_configured" or "service_disabled" => $"SmartComply has not enabled this service for the bank's account ({code}): {text}",
            "internal_error" => $"SmartComply reported an internal error: {text}",
            _ => $"API request failed: HTTP {status} {code} - {text}"
        };
    }
}
