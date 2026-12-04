using System.Net;
using System.Text.Json;

namespace CRMS.Infrastructure.ExternalServices;

/// <summary>
/// What a case officer reads when core banking refuses a request: the message core banking itself
/// sent, with the JSON wrapper removed. The gateway answers as {"error": ..., "detailedMessage": ...}
/// and Fineract as {"defaultUserMessage": ..., "errors": [{"defaultUserMessage": ...}]}; both carry a
/// sentence a person can read, and that sentence alone is what the case should show. The raw body is
/// still written to the log by every caller.
/// </summary>
internal static class CoreBankingErrorText
{
    public static string Describe(HttpStatusCode status, string? body)
    {
        var message = Message(body);
        return message ?? $"Core banking returned HTTP {(int)status} ({status}).";
    }

    /// <summary>The human sentence inside a core banking error body, or null when there is none.</summary>
    public static string? Message(string? body)
    {
        var text = (body ?? "").Trim();
        if (text.Length == 0) return null;
        if (!text.StartsWith('{') && !text.StartsWith('['))
            return text.StartsWith('<') ? null : text;   // plain text is shown; an HTML error page is not

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
                root = root.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object);
            if (root.ValueKind != JsonValueKind.Object) return null;

            // Fineract: one sentence per failed field, when it lists them.
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
            {
                var parts = errors.EnumerateArray()
                    .Select(e => Str(e, "defaultUserMessage") ?? Str(e, "developerMessage"))
                    .Where(s => s is not null)
                    .Select(s => s!.Trim())
                    .Distinct()
                    .ToList();
                if (parts.Count > 0) return string.Join(" ", parts.Select(p => p.EndsWith('.') ? p : p + "."));
            }

            return Str(root, "defaultUserMessage")
                ?? Str(root, "error")
                ?? Str(root, "message")
                ?? Str(root, "detailedMessage")
                ?? Str(root, "developerMessage")
                ?? Str(root, "detail");
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static string? Str(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return null;
        var s = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.ToString(),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(s)) return null;
        // The gateway's detailedMessage repeats the error behind a "Core Banking Exception:" label; drop the label.
        return s.Replace("Core Banking Exception: ", "", StringComparison.OrdinalIgnoreCase).Trim();
    }
}
