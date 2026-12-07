using System.Net;
using System.Reflection;
using System.Text;
using CRMS.API.Controllers;
using CRMS.API.PortalInbound;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CRMS.API.Tests;

/// <summary>Financial switches for the HTTP tests: on only when named.</summary>
public sealed class FixedSwitches(params string[] on) : IFinancialSwitches
{
    public HashSet<string> On { get; } = [.. on];
    public Task<bool> IsOnAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default) =>
        Task.FromResult(On.Contains(name));
}

/// <summary>A stand-in endpoint carrying the same guard as the portal's controllers, so the guard is tested
/// over HTTP without a database.</summary>
[ApiController]
[Route("test/guarded")]
[PortalInboundGuard(PortalInboundGuardAttribute.Servicing)]
public class GuardedTestController : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok(new { ok = true });

    [HttpPost]
    public IActionResult Post([FromBody] object? body) => Ok(new { ok = true });
}

/// <summary>
/// CRMS-LR-006 section 9 and LR-016 SEC16 over HTTP: the servicing endpoints refuse writes, and the guard on the
/// portal's calls enforces the size limit, the per-consumer rate limit and the signed, replay-proof request,
/// each only while its switch is on.
/// </summary>
public class PortalInboundSecurityTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private readonly FixedSwitches _switches = new();
    private readonly RhshfSettings _settings = new()
    {
        CallbackSigningSecret = "shared",
        InboundSigningKeys = [new SigningKey { KeyId = "p1", Secret = "portal-one" }, new SigningKey { KeyId = "p2", Secret = "portal-two" }],
        InboundMaxBodyBytes = 2048,
        InboundServicingReadsPerMinute = 3,
    };

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(RhshfServicingController).Assembly)
            .AddApplicationPart(typeof(GuardedTestController).Assembly);
        builder.Services.AddSingleton<IFinancialSwitches>(_switches);
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(_settings));
        builder.Services.AddSingleton<PortalInboundRateLimiter>();
        builder.Services.AddSingleton<IPortalNonceStore, InMemoryPortalNonceStore>();
        _app = builder.Build();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public void SEC16_and_L6_SEC_Every_servicing_endpoint_but_refresh_is_a_read()
    {
        var actions = typeof(RhshfServicingController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();

        Assert.NotEmpty(actions);
        foreach (var a in actions)
        {
            var methods = a.GetCustomAttributes<HttpMethodAttribute>().SelectMany(h => h.HttpMethods).ToList();
            if (a.Name == nameof(RhshfServicingController.Refresh))
                Assert.Equal(["POST"], methods); // reads core banking; posts nothing
            else
                Assert.Equal(["GET"], methods);
        }
    }

    [Theory]
    [InlineData("POST", "/v1/credit-profiles/RHSHF-2026-0001/facility/balance")]
    [InlineData("PUT", "/v1/credit-profiles/RHSHF-2026-0001/facility/balance")]
    [InlineData("PATCH", "/v1/credit-profiles/RHSHF-2026-0001/facility/repayments")]
    [InlineData("DELETE", "/v1/credit-profiles/RHSHF-2026-0001/facility")]
    [InlineData("POST", "/v1/credit-profiles/RHSHF-2026-0001/facility/schedule")]
    [InlineData("PUT", "/v1/credit-profiles/RHSHF-2026-0001/repayments/70001/allocation")]
    [InlineData("DELETE", "/v1/credit-profiles/RHSHF-2026-0001/reconciliation")]
    public async Task FAC_028_and_BI_13_A_write_to_a_servicing_endpoint_is_refused(string method, string path)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent("{\"outstandingPrincipal\":0}", Encoding.UTF8, "application/json"),
        });

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task L6_WEBHOOK_With_both_switches_off_an_unsigned_call_goes_through_as_before()
    {
        _switches.On.Clear();

        var response = await _client.GetAsync("/test/guarded");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task L6_WEBHOOK_A_body_over_the_limit_is_refused_413()
    {
        _switches.On.Add(FinancialSwitchNames.PortalInboundLimits);

        var response = await _client.PostAsync("/test/guarded", new StringContent(new string('x', 4096), Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task L6_WEBHOOK_A_consumer_over_its_allowance_is_refused_429_with_retry_after()
    {
        _switches.On.Add(FinancialSwitchNames.PortalInboundLimits);

        var codes = new List<HttpStatusCode>();
        HttpResponseMessage last = null!;
        for (var i = 0; i < 4; i++)
        {
            last = await _client.GetAsync("/test/guarded");
            codes.Add(last.StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, (HttpStatusCode)429], codes);
        Assert.NotNull(last.Headers.RetryAfter);
    }

    private HttpRequestMessage Signed(string method, string pathAndQuery, string body, string kid, string secret, string nonce, long? ts = null)
    {
        var timestamp = (ts ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
        var request = new HttpRequestMessage(new HttpMethod(method), pathAndQuery);
        if (method != "GET")
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add(PortalRequestSignatureV2.KeyIdHeader, kid);
        request.Headers.Add(PortalRequestSignatureV2.TimestampHeader, timestamp);
        request.Headers.Add(PortalRequestSignatureV2.NonceHeader, nonce);
        request.Headers.Add(PortalRequestSignatureV2.SignatureHeader,
            $"sha256={PortalRequestSignatureV2.Sign(secret, timestamp, nonce, method, pathAndQuery, body)}");
        return request;
    }

    [Fact]
    public async Task L6_WEBHOOK_Signed_calls_are_required_and_a_replay_is_refused()
    {
        _switches.On.Add(FinancialSwitchNames.PortalInboundRequestSigning);

        var unsigned = await _client.GetAsync("/test/guarded?facId=F1");
        var signed = await _client.SendAsync(Signed("GET", "/test/guarded?facId=F1", "", "p1", "portal-one", "nonce-aaaa-0001"));
        var replayed = await _client.SendAsync(Signed("GET", "/test/guarded?facId=F1", "", "p1", "portal-one", "nonce-aaaa-0001"));
        var secondKey = await _client.SendAsync(Signed("POST", "/test/guarded", "{\"a\":1}", "p2", "portal-two", "nonce-aaaa-0002"));
        var old = await _client.SendAsync(Signed("GET", "/test/guarded", "", "p1", "portal-one", "nonce-aaaa-0003",
            DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds()));

        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        Assert.Equal(HttpStatusCode.OK, signed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
        Assert.Contains("replay", await replayed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, secondKey.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
    }

    [Fact]
    public void The_guard_is_on_both_portal_controllers()
    {
        Assert.Equal(PortalInboundGuardAttribute.Servicing,
            typeof(RhshfServicingController).GetCustomAttribute<PortalInboundGuardAttribute>()!.Group);
        Assert.Equal(PortalInboundGuardAttribute.Submissions,
            typeof(RhshfSubmissionController).GetCustomAttribute<PortalInboundGuardAttribute>()!.Group);
    }
}
