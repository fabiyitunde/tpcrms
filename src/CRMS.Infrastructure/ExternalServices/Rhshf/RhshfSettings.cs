namespace CRMS.Infrastructure.ExternalServices.Rhshf;

/// <summary>
/// Configuration for the RH-SHF integration. Own config section — never shares Namp's.
/// </summary>
public class RhshfSettings
{
    public const string SectionName = "Rhshf";

    /// <summary>Inbound auth for the portal's calls to CRMS (§4.1/§4.5/§4.6) — X-Api-Key header.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>HMAC secret for signing the §4.2 reference token. Independent of staff JwtSettings.</summary>
    public string TokenSigningSecret { get; set; } = string.Empty;

    public int TokenExpiryMinutes { get; set; } = 20;

    /// <summary>
    /// Scheme + host CRMS is reachable at from the FAC's browser, e.g. "https://crms.boa.gov.ng".
    /// No path — the routes below are CRMS's own and get appended to it.
    ///
    /// One host setting rather than one full URL per page: the portal asked for an actionUrl beside
    /// actionRequired precisely so it need not hardcode our route shape, and two independently
    /// configured base URLs that must agree on a host will eventually disagree in exactly one
    /// environment.
    /// </summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    /// <summary>Legacy full-path base for the profiling form. Superseded by PublicBaseUrl, still
    /// read as a fallback so an environment configured the old way keeps working until migrated.</summary>
    public string ProfilingBaseUrl { get; set; } = string.Empty;

    /// <summary>The RH-SHF portal's address, printed in the emails CRMS sends the FAC so they know
    /// where to sign in. The emails carry no CRMS link: CRMS's FAC pages need a one-time token the
    /// portal mints on "Continue on CRMS", and a link that expired before the email was read would
    /// strand the FAC. Empty prints the instruction without an address.</summary>
    public string PortalUrl { get; set; } = string.Empty;

    /// <summary>CRMS-owned route shapes. They live here, not in the portal's code, so that we stay
    /// free to change them.</summary>
    public const string ProfilingRoute = "/rhshf/profiling";
    public const string OfferRoute = "/rhshf/offer";

    /// <summary>
    /// Absolute URL of the FAC-facing profiling form for a case, without a token — callers append
    /// one. Falls back to the legacy ProfilingBaseUrl, and returns null when neither is configured
    /// so a placeholder host is never handed to the portal as though it were real.
    /// </summary>
    public string? BuildProfilingUrl(string reference) =>
        !string.IsNullOrWhiteSpace(PublicBaseUrl)
            ? $"{PublicBaseUrl.TrimEnd('/')}{ProfilingRoute}/{reference}"
            : !string.IsNullOrWhiteSpace(ProfilingBaseUrl)
                ? $"{ProfilingBaseUrl.TrimEnd('/')}/{reference}"
                : null;

    /// <summary>Absolute URL of the FAC-facing offer acceptance page for a case, without a token.
    /// Null when PublicBaseUrl is unconfigured — there is no legacy setting to fall back to.</summary>
    public string? BuildOfferUrl(string reference) =>
        !string.IsNullOrWhiteSpace(PublicBaseUrl)
            ? $"{PublicBaseUrl.TrimEnd('/')}{OfferRoute}/{reference}"
            : null;

    /// <summary>Single flat committee for v1 (design doc §6 #11) — no value-based tiers like NAMP's
    /// Branch/Zonal/Regional/HO ladder. Quorum/majority thresholds for every RH-SHF committee vote.</summary>
    public int CommitteeRequiredVotes { get; set; } = 3;
    public int CommitteeMinimumApprovalVotes { get; set; } = 2;

    /// <summary>HMAC secret for signing the §4.4 outcome webhook. Independent of TokenSigningSecret
    /// above — a different purpose, exchanged with the portal out-of-band, same as the brief's own
    /// security summary treats them as separate concerns.</summary>
    public string CallbackSigningSecret { get; set; } = string.Empty;

    public int CallbackTimeoutSeconds { get; set; } = 30;

    /// <summary>True in local/dev environments without a reachable portal callbackUrl — logs
    /// instead of making a real HTTP call, mirroring every other external-service mock in this
    /// codebase (Fineract, CoreBanking, NAMP's own callback).</summary>
    public bool CallbackUseMock { get; set; } = true;

    // ── Webhook and request security (CRMS-LR-006 section 9, L6-WEBHOOK; docs/loan-repayment/lr-006-contract.md) ──

    /// <summary>
    /// The keys updates to the portal are signed with while the WebhookSigningKeyRotation switch is on, each
    /// named by its key id. At most two are active at once: the current one and, during a rotation, the next
    /// (or the last). Empty means the one <see cref="CallbackSigningSecret"/>, under key id "default".
    /// </summary>
    public List<SigningKey> CallbackSigningKeys { get; set; } = [];

    /// <summary>The key id X-CRMS-Key-Id names and X-CRMS-Signature-V2 is made with. Empty: the first active key.</summary>
    public string? CallbackPrimaryKeyId { get; set; }

    /// <summary>
    /// The end of the dual-signing period: until then the older body-only V1 signature is still sent even when
    /// the WebhookV1SignatureRetired switch is on, so the retirement can be approved ahead of the agreed date.
    /// Empty means no period: once the switch is on, V1 stops with the next update.
    /// </summary>
    public DateTime? V1DualSignUntilUtc { get; set; }

    /// <summary>The portal's keys for signing its calls to the CRMS (PortalInboundRequestSigning). Empty means
    /// the shared <see cref="CallbackSigningSecret"/> under key id "default".</summary>
    public List<SigningKey> InboundSigningKeys { get; set; } = [];

    /// <summary>How old a signed call's timestamp may be, either way, before it is refused as a replay.</summary>
    public int InboundReplayWindowMinutes { get; set; } = 5;

    /// <summary>The largest body the portal may send (PortalInboundLimits). A case submission carries EOPs and
    /// lines but no documents, so 2 MB is generous.</summary>
    public int InboundMaxBodyBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>Per-minute allowances for the portal, by endpoint group (PortalInboundLimits).</summary>
    public int InboundSubmissionsPerMinute { get; set; } = 60;
    public int InboundServicingReadsPerMinute { get; set; } = 600;

    /// <summary>The active keys at <paramref name="now"/>, the primary first; at most two.</summary>
    public static IReadOnlyList<SigningKey> ActiveKeys(IReadOnlyList<SigningKey> keys, string? primaryKeyId, string fallbackSecret, DateTime now)
    {
        var active = keys.Where(k => !string.IsNullOrWhiteSpace(k.KeyId) && !string.IsNullOrWhiteSpace(k.Secret)
                                     && (k.ActiveFromUtc is null || k.ActiveFromUtc <= now) && (k.ActiveUntilUtc is null || now < k.ActiveUntilUtc))
            .OrderByDescending(k => string.Equals(k.KeyId, primaryKeyId, StringComparison.Ordinal))
            .ThenByDescending(k => k.ActiveFromUtc ?? DateTime.MinValue)
            .Take(2)
            .ToList();
        if (active.Count == 0 && !string.IsNullOrWhiteSpace(fallbackSecret))
            active.Add(new SigningKey { KeyId = SigningKey.DefaultKeyId, Secret = fallbackSecret });
        return active;
    }
}

/// <summary>One HMAC key with its id and when it may be used. Exchanged with the portal out of band; the id
/// travels with each signature so either side can hold two at once during a rotation.</summary>
public class SigningKey
{
    public const string DefaultKeyId = "default";

    public string KeyId { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty;
    public DateTime? ActiveFromUtc { get; set; }
    public DateTime? ActiveUntilUtc { get; set; }
}
