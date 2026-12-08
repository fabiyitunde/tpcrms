using System.Net;
using System.Reflection;
using System.Text;
using CRMS.API.Controllers;
using CRMS.API.PortalInbound;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CRMS.API.Tests;

/// <summary>
/// CRMS-LR-016 over HTTP: the FAC loan endpoints only read (the two document requests produce a document from figures
/// the CRMS already holds and change none), and a download needs a token signed for exactly that document and format.
/// </summary>
public class FacLoansApiTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(RhshfFacLoansController).Assembly);
        builder.Services.AddSingleton<CRMS.Application.Servicing.IFinancialSwitches>(new FixedSwitches());
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new RhshfSettings()));
        builder.Services.AddSingleton<PortalInboundRateLimiter>();
        _app = builder.Build();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public void FAC_028_SEC16_and_FAC_R001_Every_FAC_loan_endpoint_is_a_read_but_the_two_document_requests()
    {
        var actions = typeof(RhshfFacLoansController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();

        Assert.Equal(7, actions.Count);
        foreach (var a in actions)
        {
            var methods = a.GetCustomAttributes<HttpMethodAttribute>().SelectMany(h => h.HttpMethods).ToList();
            if (a.Name is nameof(RhshfFacLoansController.IssueStatement) or nameof(RhshfFacLoansController.IssueSchedule))
                Assert.Equal(["POST"], methods); // produces a document; writes no figure
            else
                Assert.Equal(["GET"], methods);
        }
    }

    [Theory]
    [InlineData("PUT", "/v1/credit-profiles/RHSHF-2026-0001/facility/summary")]
    [InlineData("POST", "/v1/credit-profiles/RHSHF-2026-0001/facility/summary")]
    [InlineData("DELETE", "/v1/credit-profiles/RHSHF-2026-0001/facility/pending")]
    [InlineData("PATCH", "/v1/credit-profiles/RHSHF-2026-0001/facility/statements/STM-20261205-ABCDEF0123")]
    [InlineData("DELETE", "/v1/credit-profiles/RHSHF-2026-0001/facility/documents/STM-20261205-ABCDEF0123/pdf")]
    [InlineData("PUT", "/v1/fac-loans")]
    public async Task FAC_028_A_write_to_a_FAC_loan_endpoint_is_refused(string method, string path)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent("{\"outstandingPrincipal\":0}", Encoding.UTF8, "application/json"),
        });

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public void FAC_022_A_download_token_opens_only_the_document_and_format_it_was_signed_for()
    {
        var links = new PortalDocumentLinks(new EphemeralDataProtectionProvider());
        const string pdf = "/v1/credit-profiles/RHSHF-2026-0001/facility/documents/STM-20261205-ABCDEF0123/pdf";
        var (url, expires) = links.Sign(pdf);
        var token = Uri.UnescapeDataString(url[(url.IndexOf("?t=", StringComparison.Ordinal) + 3)..]);

        Assert.True(links.IsValid(pdf, token));
        Assert.True(expires > DateTime.UtcNow.AddHours(3));
        Assert.False(links.IsValid(pdf.Replace("/pdf", "/xlsx"), token));
        Assert.False(links.IsValid(pdf.Replace("ABCDEF0123", "ABCDEF0124"), token));
        Assert.False(links.IsValid(pdf.Replace("RHSHF-2026-0001", "RHSHF-2026-0002"), token));
        Assert.False(links.IsValid(pdf, token[..^2] + "xx"));
        Assert.False(links.IsValid(pdf, null));
        // Another host's keys: a token minted elsewhere does not open anything here.
        Assert.False(new PortalDocumentLinks(new EphemeralDataProtectionProvider()).IsValid(pdf, token));
    }
}
