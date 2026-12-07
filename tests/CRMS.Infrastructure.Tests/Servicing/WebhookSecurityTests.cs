using System.Net;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// Webhook and request security for the RH-SHF contract (CRMS-LR-006 section 9, L6-WEBHOOK): the V1 retirement
/// plan with its dual-signing period, two active keys named by a key id, and the portal's signed calls with a
/// replay window and a nonce that is never accepted twice. The plan is docs/loan-repayment/lr-006-contract.md.
/// </summary>
public class WebhookSecurityTests
{
    private const string Body = "{\"eventId\":\"evt_1\",\"eventType\":\"BALANCE_UPDATED\"}";
    private const string Ts = "1764900000";
    private static readonly DateTime Now = DateTimeOffset.FromUnixTimeSeconds(1764900000).UtcDateTime;

    private static RhshfSettings Settings() => new()
    {
        CallbackSigningSecret = "shared-secret",
        CallbackSigningKeys =
        [
            new SigningKey { KeyId = "k2026a", Secret = "old-key", ActiveUntilUtc = Now.AddDays(3) },
            new SigningKey { KeyId = "k2026b", Secret = "new-key", ActiveFromUtc = Now.AddDays(-1) },
            new SigningKey { KeyId = "k2025", Secret = "retired-key", ActiveUntilUtc = Now.AddDays(-30) },
        ],
        CallbackPrimaryKeyId = "k2026b",
    };

    private static Dictionary<string, string> Headers(RhshfSettings s, bool rotation, bool v1Retired, DateTime? now = null) =>
        RhshfCallbackService.SignatureHeaders(Body, Ts, s, rotation, v1Retired, now ?? Now).ToDictionary(h => h.Name, h => h.Value);

    [Fact]
    public void L6_WEBHOOK_With_both_switches_off_an_update_is_signed_exactly_as_before()
    {
        var h = Headers(Settings(), rotation: false, v1Retired: false);

        Assert.Equal([RhshfCallbackService.TimestampHeader, RhshfCallbackService.V1Header, RhshfCallbackService.V2Header], h.Keys);
        Assert.Equal($"sha256={RhshfCallbackService.ComputeSignature(Body, "shared-secret")}", h[RhshfCallbackService.V1Header]);
        Assert.Equal($"sha256={RhshfCallbackService.ComputeTimestampedSignature(Ts, Body, "shared-secret")}", h[RhshfCallbackService.V2Header]);
    }

    [Fact]
    public void L6_WEBHOOK_Rotation_names_the_primary_key_and_signs_with_both_active_keys_only()
    {
        var h = Headers(Settings(), rotation: true, v1Retired: false);

        Assert.Equal("k2026b", h[RhshfCallbackService.KeyIdHeader]);
        Assert.Equal($"sha256={RhshfCallbackService.ComputeTimestampedSignature(Ts, Body, "new-key")}", h[RhshfCallbackService.V2Header]);
        var set = h[RhshfCallbackService.SignatureSetHeader].Split(',');
        Assert.Equal(2, set.Length);
        Assert.Contains($"k2026a=sha256={RhshfCallbackService.ComputeTimestampedSignature(Ts, Body, "old-key")}", set);
        Assert.Contains($"k2026b=sha256={RhshfCallbackService.ComputeTimestampedSignature(Ts, Body, "new-key")}", set);
        Assert.DoesNotContain(set, s => s.StartsWith("k2025", StringComparison.Ordinal)); // expired keys never sign
        // V1 stays on the shared secret the portal has always held.
        Assert.Equal($"sha256={RhshfCallbackService.ComputeSignature(Body, "shared-secret")}", h[RhshfCallbackService.V1Header]);
    }

    [Fact]
    public void L6_WEBHOOK_After_the_old_key_expires_only_the_new_one_signs()
    {
        var h = Headers(Settings(), rotation: true, v1Retired: false, now: Now.AddDays(4));

        Assert.Equal("k2026b", h[RhshfCallbackService.KeyIdHeader]);
        Assert.Single(h[RhshfCallbackService.SignatureSetHeader].Split(','));
    }

    [Fact]
    public void L6_WEBHOOK_V1_goes_on_through_the_dual_signing_period_and_stops_after_it()
    {
        var s = Settings();
        s.V1DualSignUntilUtc = Now.AddDays(7);

        var during = Headers(s, rotation: false, v1Retired: true);
        var after = Headers(s, rotation: false, v1Retired: true, now: Now.AddDays(8));
        var notRetired = Headers(s, rotation: false, v1Retired: false, now: Now.AddDays(8));

        Assert.True(during.ContainsKey(RhshfCallbackService.V1Header));
        Assert.False(after.ContainsKey(RhshfCallbackService.V1Header));
        Assert.True(after.ContainsKey(RhshfCallbackService.V2Header));
        Assert.True(notRetired.ContainsKey(RhshfCallbackService.V1Header)); // V1 stops only by the two-person switch
    }

    [Fact]
    public async Task L6_WEBHOOK_The_service_reads_both_switches_for_each_update()
    {
        var handler = new CaptureHandler();
        var switches = new TestSwitches(FinancialSwitchNames.WebhookSigningKeyRotation);
        var service = new RhshfCallbackService(new HttpClient(handler), Options.Create(Settings()),
            NullLogger<RhshfCallbackService>.Instance, switches);

        await service.SendAsync("https://portal.example/webhook", new { eventId = "evt_1" });

        Assert.Equal("k2026b", handler.Last!.Headers.GetValues(RhshfCallbackService.KeyIdHeader).Single());
        Assert.True(handler.Last.Headers.Contains(RhshfCallbackService.V1Header));
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    // ── The portal's calls to the CRMS ──────────────────────────────────────────────────────────

    private static readonly IReadOnlyList<SigningKey> PortalKeys =
    [
        new SigningKey { KeyId = "p1", Secret = "portal-one" },
        new SigningKey { KeyId = "p2", Secret = "portal-two" },
    ];

    private const string Path = "/v1/credit-profiles/RHSHF-2026-0001/facility/balance?facId=F1";

    private static string? Verify(IPortalNonceStore nonces, string kid = "p1", string secret = "portal-one", string nonce = "nonce-0001",
        long? ts = null, string path = Path, string signedPath = Path, string method = "GET")
    {
        var timestamp = (ts ?? 1764900000).ToString();
        var signature = $"sha256={PortalRequestSignatureV2.Sign(secret, timestamp, nonce, method, signedPath, "")}";
        return PortalRequestSignatureV2.Verify(kid, timestamp, nonce, signature, method, path, "", PortalKeys, 5,
            DateTimeOffset.FromUnixTimeSeconds(1764900000), nonces);
    }

    [Fact]
    public void L6_WEBHOOK_A_signed_call_with_a_fresh_nonce_is_accepted_under_either_active_key()
    {
        var nonces = new InMemoryPortalNonceStore();

        Assert.Null(Verify(nonces));
        Assert.Null(Verify(nonces, kid: "p2", secret: "portal-two", nonce: "nonce-0002"));
    }

    [Fact]
    public void L6_WEBHOOK_The_same_nonce_twice_is_a_replay_and_is_refused()
    {
        var nonces = new InMemoryPortalNonceStore();

        Assert.Null(Verify(nonces));
        Assert.Contains("replay", Verify(nonces));
    }

    [Fact]
    public void L6_WEBHOOK_A_timestamp_outside_the_window_is_refused()
    {
        var nonces = new InMemoryPortalNonceStore();

        Assert.Contains("replay window", Verify(nonces, ts: 1764900000 - 6 * 60));
        Assert.Contains("replay window", Verify(nonces, ts: 1764900000 + 6 * 60, nonce: "nonce-0003"));
        Assert.Null(Verify(nonces, ts: 1764900000 - 4 * 60, nonce: "nonce-0004"));
    }

    [Fact]
    public void L6_WEBHOOK_A_signature_for_another_case_or_key_is_refused_and_burns_no_nonce()
    {
        var nonces = new InMemoryPortalNonceStore();

        Assert.Contains("does not match", Verify(nonces, signedPath: "/v1/credit-profiles/RHSHF-2026-0002/facility/balance?facId=F1"));
        Assert.Contains("does not match", Verify(nonces, kid: "p1", secret: "portal-two"));
        Assert.Contains("no active key", Verify(nonces, kid: "p9"));
        Assert.Null(Verify(nonces)); // the forged attempts did not use the nonce up
    }
}
