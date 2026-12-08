using Microsoft.AspNetCore.DataProtection;

namespace CRMS.API.PortalInbound;

/// <summary>
/// Signed, time-limited download addresses for the FAC documents the portal fetches (CRMS-LR-016 §10), the API host's
/// counterpart of the intranet's <c>DocumentLinks</c>: the same scheme (a data-protection token bound to the exact path,
/// expiring after <see cref="Lifetime"/>), with keys local to this host. A download needs the portal's X-Api-Key, the
/// FAC's own facility and a token issued for exactly that path, so a guessed, edited or expired address is refused.
/// </summary>
public class PortalDocumentLinks
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(4);
    public const string TokenParameter = "t";

    private readonly ITimeLimitedDataProtector _protector;
    private readonly TimeProvider _clock;

    public PortalDocumentLinks(IDataProtectionProvider provider, TimeProvider? clock = null)
    {
        _protector = provider.CreateProtector("CRMS.PortalDocumentLinks").ToTimeLimitedDataProtector();
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The path with a token valid for that path only, and when it stops working.</summary>
    public (string Url, DateTime ExpiresAt) Sign(string path)
    {
        var expires = _clock.GetUtcNow().Add(Lifetime);
        return ($"{path}?{TokenParameter}={Uri.EscapeDataString(_protector.Protect(Normalise(path), expires))}", expires.UtcDateTime);
    }

    /// <summary>True when the token is unexpired and was issued for exactly this path.</summary>
    public bool IsValid(string path, string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        try
        {
            return _protector.Unprotect(token) == Normalise(path);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false; // expired, tampered with, or signed with keys this host no longer holds
        }
    }

    private static string Normalise(string path) => path.TrimEnd('/').ToLowerInvariant();
}
