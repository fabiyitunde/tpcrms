using System.Text.Json;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.CreditBureau;

/// <summary>What a loan track would record from a bureau answer: the report status it would end
/// on, the message it would show, and any warning it would keep alongside.</summary>
public sealed record BureauVerdict(BureauReportStatus Status, string? Message, string? Warnings);

/// <summary>A business credit answer as Admin &gt; Diagnostics hands it over: the body to download
/// and, when the strict switch is on, the verdict the loan checks would reach on it.</summary>
public sealed record BusinessCreditDownload(byte[] Json, BureauVerdict? Verdict);

/// <summary>
/// Reads a business credit answer the way the loan tracks do, so Diagnostics can show the verdict
/// next to the raw body instead of calling every body with a status code a success. The loan tracks
/// run the consolidated answer through <see cref="BureauReport.ApplyConsolidatedPull"/>; this does
/// the same on a throwaway report, so the two can never drift apart.
/// </summary>
public static class BusinessCreditVerdict
{
    public static BureauVerdict OfConsolidated(SmartComplyCreditPull pull, string rcNumber)
    {
        var report = BureauReport.Create(CreditBureauProvider.SmartComply, SubjectType.Business, "Diagnostics", null, Guid.Empty, taxId: rcNumber).Value;
        if (BureauFallback.InvalidRegistrationNumber(rcNumber) is { } invalid)
            report.MarkFailed(invalid);
        else
            report.ApplyConsolidatedPull(pull);
        return new(report.Status, report.ErrorMessage, report.Warnings);
    }

    /// <summary>
    /// One of the older per-bureau endpoints, read as the CRC-first chain reads a single bureau's
    /// answer: a body without data fails, has_credit_history false is "no file at this bureau" (the
    /// chain would move on to the next bureau), anything else is a report.
    /// </summary>
    public static BureauVerdict OfLegacyBody(string rawJson, string bureauLabel)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            var status = root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            var message = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                || (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 0)
                || !string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
                return new(BureauReportStatus.Failed, $"{bureauLabel}: {message ?? "No data returned"}", null);
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("has_credit_history", out var h) && h.ValueKind == JsonValueKind.False)
                return new(BureauReportStatus.NotFound, $"Business not found in credit bureau ({bureauLabel} holds no file). The loan checks would ask the next bureau in the chain.", null);
            return new(BureauReportStatus.Completed, null, null);
        }
        catch (JsonException ex)
        {
            return new(BureauReportStatus.Failed, $"{bureauLabel}: the answer could not be read as JSON: {ex.Message}", null);
        }
    }
}
