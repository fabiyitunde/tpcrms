using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CRMS.Infrastructure.ExternalServices.Rhshf;

public class RhshfCallbackService : IRhshfCallbackService
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public const string TimestampHeader = "X-CRMS-Timestamp";
    public const string V1Header = "X-CRMS-Signature";
    public const string V2Header = "X-CRMS-Signature-V2";
    public const string KeyIdHeader = "X-CRMS-Key-Id";
    public const string SignatureSetHeader = "X-CRMS-Signature-Set";

    private readonly HttpClient _httpClient;
    private readonly RhshfSettings _settings;
    private readonly ILogger<RhshfCallbackService> _logger;
    private readonly IFinancialSwitches? _switches;
    private readonly TimeProvider _clock;

    public RhshfCallbackService(HttpClient httpClient, IOptions<RhshfSettings> settings, ILogger<RhshfCallbackService> logger,
        IFinancialSwitches? switches = null, TimeProvider? clock = null)
    {
        _httpClient = httpClient;
        _settings = settings.Value;
        _logger = logger;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<RhshfCallbackSendResult> SendAsync(string callbackUrl, object payload, CancellationToken ct = default)
    {
        var rawBody = JsonSerializer.Serialize(payload, JsonOptions);
        var now = _clock.GetUtcNow();
        var timestamp = now.ToUnixTimeSeconds().ToString();

        using var request = new HttpRequestMessage(HttpMethod.Post, callbackUrl)
        {
            Content = new StringContent(rawBody, Encoding.UTF8, "application/json"),
        };

        var rotation = await _switches.SwitchedOnAsync(FinancialSwitchNames.WebhookSigningKeyRotation, ct);
        var v1Retired = await _switches.SwitchedOnAsync(FinancialSwitchNames.WebhookV1SignatureRetired, ct);
        foreach (var (name, value) in SignatureHeaders(rawBody, timestamp, _settings, rotation, v1Retired, now.UtcDateTime))
            request.Headers.Add(name, value);

        try
        {
            var response = await _httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("RH-SHF callback to {Url} returned {StatusCode}", callbackUrl, response.StatusCode);
            }
            return new RhshfCallbackSendResult(response.IsSuccessStatusCode, (int)response.StatusCode, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "RH-SHF callback POST to {Url} failed", callbackUrl);
            return new RhshfCallbackSendResult(false, null, ex.Message);
        }
    }

    /// <summary>
    /// The signature headers on one update (CRMS-LR-006 L6-WEBHOOK; the plan is docs/loan-repayment/lr-006-contract.md).
    /// <para>
    /// With both switches off, exactly as before: X-CRMS-Signature (V1) keeps its meaning, a signature of the
    /// body alone, because the portal's receiver verified it first; X-CRMS-Signature-V2 covers
    /// "{timestamp}.{body}", so a receiver that checks the timestamp window can refuse a replay.
    /// </para>
    /// <para>
    /// WebhookSigningKeyRotation: V2 is made with the primary key and X-CRMS-Key-Id names it, and
    /// X-CRMS-Signature-Set carries a V2 signature from every active key ("kid=sha256=hex", comma separated),
    /// so the portal can check with whichever of the two keys it holds while a key is being replaced. V1 stays
    /// on the shared secret the portal has always had.
    /// </para>
    /// <para>
    /// WebhookV1SignatureRetired: V1 is no longer sent once <see cref="RhshfSettings.V1DualSignUntilUtc"/> has
    /// passed (at once when no date is set). Until both teams agree, the switch stays off and V1 goes on.
    /// </para>
    /// </summary>
    public static IReadOnlyList<(string Name, string Value)> SignatureHeaders(
        string rawBody, string timestamp, RhshfSettings settings, bool rotation, bool v1Retired, DateTime nowUtc)
    {
        var headers = new List<(string, string)> { (TimestampHeader, timestamp) };
        var sendV1 = !v1Retired || (settings.V1DualSignUntilUtc is { } until && nowUtc < until);
        if (sendV1)
            headers.Add((V1Header, $"sha256={ComputeSignature(rawBody, settings.CallbackSigningSecret)}"));

        var keys = rotation
            ? RhshfSettings.ActiveKeys(settings.CallbackSigningKeys, settings.CallbackPrimaryKeyId, settings.CallbackSigningSecret, nowUtc)
            : Array.Empty<SigningKey>();
        if (keys.Count == 0)
        {
            headers.Add((V2Header, $"sha256={ComputeTimestampedSignature(timestamp, rawBody, settings.CallbackSigningSecret)}"));
            return headers;
        }
        headers.Add((KeyIdHeader, keys[0].KeyId));
        headers.Add((V2Header, $"sha256={ComputeTimestampedSignature(timestamp, rawBody, keys[0].Secret)}"));
        headers.Add((SignatureSetHeader, string.Join(",",
            keys.Select(k => $"{k.KeyId}=sha256={ComputeTimestampedSignature(timestamp, rawBody, k.Secret)}"))));
        return headers;
    }

    /// <summary>
    /// Signs "{timestamp}.{rawBody}" — the V2 scheme. Binding the timestamp into the signature is
    /// the whole point: a receiver can then reject anything outside a tolerance window and know the
    /// timestamp was not tampered with. The separator keeps the two fields unambiguous, so a body
    /// beginning with digits cannot be confused for part of the timestamp.
    /// </summary>
    public static string ComputeTimestampedSignature(string timestamp, string rawBody, string secret)
        => ComputeSignature($"{timestamp}.{rawBody}", secret);

    /// <summary>Public + static so it's directly verifiable in tests against a known secret/body,
    /// without needing an HTTP round-trip.</summary>
    public static string ComputeSignature(string rawBody, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(rawBody));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
