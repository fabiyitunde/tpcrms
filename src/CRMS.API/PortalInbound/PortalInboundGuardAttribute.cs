using System.Text;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace CRMS.API.PortalInbound;

/// <summary>Per-consumer, per-endpoint-group limits on the RH-SHF portal's calls, in one-minute windows. Its
/// own instance, so its counts never mix with the party-exposure or customer-check limits.</summary>
public class PortalInboundRateLimiter : PartyExposure.PartyExposureRateLimiter
{
    public PortalInboundRateLimiter(TimeProvider? clock = null) : base(clock) { }
}

/// <summary>
/// Guards the RH-SHF portal's calls to the CRMS (CRMS-LR-006 section 9): the case submission, token and status
/// endpoints and the servicing reads. Runs before the body is bound, so nothing is parsed from a request it
/// refuses. Each protection is behind its own environment-wide switch, off by default, so with both off the
/// endpoints behave exactly as before:
/// <list type="bullet">
/// <item>PortalInboundLimits: a body over <see cref="RhshfSettings.InboundMaxBodyBytes"/> is 413, and a consumer over
/// its per-minute allowance for the group is 429 with Retry-After. The consumer is the portal key id the call
/// names, or the portal itself.</item>
/// <item>PortalInboundRequestSigning: the call must carry a <see cref="PortalRequestSignatureV2"/> signature with a
/// timestamp inside the replay window and an unused nonce, or it is 401.</item>
/// </list>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class PortalInboundGuardAttribute : Attribute, IAsyncResourceFilter
{
    public const string Submissions = "submissions";
    public const string Servicing = "servicing";

    public PortalInboundGuardAttribute(string group) => Group = group;

    public string Group { get; }

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        var switches = services.GetService<IFinancialSwitches>();
        var ct = http.RequestAborted;
        var limits = await switches.SwitchedOnAsync(FinancialSwitchNames.PortalInboundLimits, ct);
        var signing = await switches.SwitchedOnAsync(FinancialSwitchNames.PortalInboundRequestSigning, ct);
        if (!limits && !signing)
        {
            await next();
            return;
        }

        var settings = services.GetRequiredService<IOptions<RhshfSettings>>().Value;
        var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var logger = services.GetRequiredService<ILogger<PortalInboundGuardAttribute>>();
        var keyId = http.Request.Headers[PortalRequestSignatureV2.KeyIdHeader].ToString();
        var consumer = string.IsNullOrWhiteSpace(keyId) ? "rhshf-portal" : $"key:{keyId.Trim()}";
        var max = Math.Max(1024, settings.InboundMaxBodyBytes);

        if (limits)
        {
            if (http.Request.ContentLength > max)
            {
                context.Result = TooLarge(max);
                return;
            }
            var perMinute = Group == Submissions ? settings.InboundSubmissionsPerMinute : settings.InboundServicingReadsPerMinute;
            var limiter = services.GetRequiredService<PortalInboundRateLimiter>();
            if (limiter.TryAcquire($"{Group}:{consumer}", Math.Max(1, perMinute), int.MaxValue) is { } retryAfter)
            {
                logger.LogWarning("RH-SHF portal over its {Group} allowance ({Consumer})", Group, consumer);
                http.Response.Headers.RetryAfter = retryAfter.ToString();
                context.Result = new ObjectResult(new { error = "rate_limited", message = $"Too many requests. Try again in {retryAfter} seconds." })
                {
                    StatusCode = StatusCodes.Status429TooManyRequests,
                };
                return;
            }
        }

        // The body is read once here, within the limit, and rewound for the action.
        var (body, tooLarge) = await ReadBodyAsync(http.Request, limits ? max : int.MaxValue, ct);
        if (tooLarge)
        {
            context.Result = TooLarge(max);
            return;
        }

        if (signing)
        {
            var keys = RhshfSettings.ActiveKeys(settings.InboundSigningKeys, null, settings.CallbackSigningSecret, clock.GetUtcNow().UtcDateTime);
            var problem = PortalRequestSignatureV2.Verify(
                keyId, http.Request.Headers[PortalRequestSignatureV2.TimestampHeader].ToString(),
                http.Request.Headers[PortalRequestSignatureV2.NonceHeader].ToString(),
                http.Request.Headers[PortalRequestSignatureV2.SignatureHeader].ToString(),
                http.Request.Method, $"{http.Request.Path}{http.Request.QueryString}", body, keys,
                settings.InboundReplayWindowMinutes, clock.GetUtcNow(), services.GetRequiredService<IPortalNonceStore>());
            if (problem is not null)
            {
                logger.LogWarning("RH-SHF portal call refused from {RemoteIp}: {Reason}", http.Connection.RemoteIpAddress, problem);
                context.Result = new UnauthorizedObjectResult(new { error = "invalid_signature", message = problem });
                return;
            }
        }

        await next();
    }

    private static ObjectResult TooLarge(int max) =>
        new(new { error = "payload_too_large", message = $"The request body is larger than {max} bytes." })
        {
            StatusCode = StatusCodes.Status413PayloadTooLarge,
        };

    private static async Task<(string Body, bool TooLarge)> ReadBodyAsync(HttpRequest request, int max, CancellationToken ct)
    {
        if (HttpMethods.IsGet(request.Method) || request.ContentLength == 0)
            return ("", false);
        request.EnableBuffering();
        request.Body.Position = 0;
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > max)
            {
                request.Body.Position = 0;
                return ("", true);
            }
        }
        request.Body.Position = 0;
        return (Encoding.UTF8.GetString(buffer.ToArray()), false);
    }
}
