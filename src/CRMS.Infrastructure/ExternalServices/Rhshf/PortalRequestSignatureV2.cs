using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace CRMS.Infrastructure.ExternalServices.Rhshf;

/// <summary>
/// The signature every call from the RH-SHF portal carries while the PortalInboundRequestSigning switch is on
/// (CRMS-LR-006 section 9). Unlike the older scheme (<see cref="PortalRequestSignature"/>, body only), it binds
/// the method and the path with its query, so a signed read of one case cannot be replayed against another,
/// and a nonce, so the same request cannot be sent twice inside the window:
/// <code>
/// X-Portal-Key-Id:       the id of the portal key used (two may be active during a rotation)
/// X-Portal-Timestamp:    unix seconds; refused when further than the replay window from the CRMS's clock
/// X-Portal-Nonce:        8 to 64 characters, letters, digits, '-' or '_'; never reused within the window
/// X-Portal-Signature-V2: sha256=hex(HMAC-SHA256(key, "{timestamp}.{nonce}.{METHOD}.{path and query}.{raw body}"))
/// </code>
/// Compared in constant time. A GET signs an empty body.
/// </summary>
public static class PortalRequestSignatureV2
{
    public const string KeyIdHeader = "X-Portal-Key-Id";
    public const string TimestampHeader = "X-Portal-Timestamp";
    public const string NonceHeader = "X-Portal-Nonce";
    public const string SignatureHeader = "X-Portal-Signature-V2";

    public static string Material(string timestamp, string nonce, string method, string pathAndQuery, string rawBody) =>
        $"{timestamp}.{nonce}.{method.ToUpperInvariant()}.{pathAndQuery}.{rawBody}";

    public static string Sign(string secret, string timestamp, string nonce, string method, string pathAndQuery, string rawBody) =>
        RhshfCallbackService.ComputeSignature(Material(timestamp, nonce, method, pathAndQuery, rawBody), secret);

    /// <returns>Null when the request is genuine and fresh; otherwise why not, which never includes the body.
    /// The nonce is recorded only for a request that passes every other check, so a forged request cannot
    /// burn a nonce the portal is about to use.</returns>
    public static string? Verify(
        string? keyId, string? timestamp, string? nonce, string? signature, string method, string pathAndQuery, string rawBody,
        IReadOnlyList<SigningKey> keys, int windowMinutes, DateTimeOffset now, IPortalNonceStore nonces)
    {
        if (keys.Count == 0)
            return "The CRMS has no portal signing key configured.";
        if (string.IsNullOrWhiteSpace(timestamp) || !long.TryParse(timestamp, out var seconds))
            return $"{TimestampHeader} is missing or not a number.";
        var window = TimeSpan.FromMinutes(Math.Max(1, windowMinutes));
        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > window.TotalSeconds)
            return $"{TimestampHeader} is outside the {(int)window.TotalMinutes}-minute replay window.";
        if (string.IsNullOrWhiteSpace(nonce) || nonce.Length is < 8 or > 64 || !nonce.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return $"{NonceHeader} is missing or not 8 to 64 letters, digits, '-' or '_'.";
        if (string.IsNullOrWhiteSpace(signature) || !signature.StartsWith("sha256=", StringComparison.Ordinal))
            return $"{SignatureHeader} is missing or not in the form sha256=<hex>.";

        // A named key must be one of the active ones; with no id, any active key may have signed it.
        var candidates = string.IsNullOrWhiteSpace(keyId) ? keys : keys.Where(k => string.Equals(k.KeyId, keyId.Trim(), StringComparison.Ordinal)).ToList();
        if (candidates.Count == 0)
            return $"{KeyIdHeader} names no active key.";

        var given = Encoding.UTF8.GetBytes(signature["sha256=".Length..].Trim().ToLowerInvariant());
        var matched = candidates.FirstOrDefault(k => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(Sign(k.Secret, timestamp, nonce, method, pathAndQuery, rawBody)), given));
        if (matched is null)
            return "The signature does not match the request.";

        // Kept for twice the window: a timestamp may be up to one window either side of now.
        if (!nonces.TryUse($"{matched.KeyId}:{nonce}", now, now.Add(window * 2)))
            return $"{NonceHeader} has been used already: the request is a replay.";
        return null;
    }
}

/// <summary>The nonces seen inside the replay window. The API runs as one instance, so memory is enough; a
/// restart forgets them, and the timestamp window still refuses anything older.</summary>
public interface IPortalNonceStore
{
    /// <returns>False when the nonce was already used and has not expired.</returns>
    bool TryUse(string nonce, DateTimeOffset now, DateTimeOffset expiresAt);
}

public class InMemoryPortalNonceStore : IPortalNonceStore
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    public bool TryUse(string nonce, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        if (_seen.Count > 50_000)
            foreach (var old in _seen.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList())
                _seen.TryRemove(old, out _);

        while (true)
        {
            if (_seen.TryAdd(nonce, expiresAt))
                return true;
            if (!_seen.TryGetValue(nonce, out var until))
                continue;
            if (until >= now)
                return false;
            // Expired: take it over, unless another request just did.
            if (_seen.TryUpdate(nonce, expiresAt, until))
                return true;
        }
    }
}
