using System.Reflection;
using CRMS.API.Controllers;
using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CRMS.API.Tests;

/// <summary>CRMS-LR-017 P-API and P-ROLES over the API surface: every logical operation the issue names is published, staff calls need a
/// sign-in, the only writes are recovery cases, snapshots and export requests (none moves money), and the portal's feed carries the key and guard.</summary>
public class PortfolioApiTests
{
    private static List<(string Verb, string Route)> Actions() =>
        typeof(PortfolioController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>().SelectMany(h => h.HttpMethods.Select(v => (v, h.Template ?? ""))))
            .ToList();

    [Fact]
    public void P_API_summary_exposure_ageing_PAR_recovery_concentration_facility_risk_cases_exceptions_trends_and_exports_are_published()
    {
        var gets = Actions().Where(a => a.Verb == "GET").Select(a => a.Route).ToHashSet();
        string[] required = ["summary", "programmes", "ageing", "par", "recovery", "concentration", "facilities", "facilities/{facilityId:guid}", "cases",
            "exceptions", "trends", "exports", "exports/{exportId:guid}/file", "snapshots", "audit"];
        Assert.All(required, r => Assert.Contains(r, gets));
        Assert.Contains(("POST", "exports"), Actions());
    }

    [Fact]
    public void P_ROLES_staff_calls_need_a_sign_in_and_the_only_writes_are_cases_snapshots_and_export_requests()
    {
        Assert.NotNull(typeof(PortfolioController).GetCustomAttribute<AuthorizeAttribute>());
        var writes = Actions().Where(a => a.Verb != "GET").Select(a => a.Route).ToList();
        Assert.All(writes, r => Assert.True(r.StartsWith("cases") || r.StartsWith("snapshots") || r == "exports", $"Unexpected write: {r}"));
        Assert.DoesNotContain(Actions(), a => a.Verb is "PUT" or "PATCH" or "DELETE");
    }

    [Fact]
    public void P_FEED_the_portal_feed_carries_the_api_key_and_the_inbound_guard_and_documents_its_body()
    {
        var t = typeof(RhshfPortfolioFeedController);
        Assert.NotNull(t.GetCustomAttribute<ApiKeyAuthAttribute>());
        Assert.Equal(PortalInboundGuardAttribute.Servicing, t.GetCustomAttribute<PortalInboundGuardAttribute>()!.Group);
        var action = t.GetMethod(nameof(RhshfPortfolioFeedController.FacilityAttributes))!;
        Assert.Equal(typeof(PortalPortfolioAttributeRequest), action.GetCustomAttribute<RequestBodyDocAttribute>()!.Type);
        Assert.Equal(["POST"], action.GetCustomAttributes<HttpMethodAttribute>().SelectMany(h => h.HttpMethods));
        Assert.Equal(CrmsOpenApi.Groups.Partners, CrmsOpenApi.Tags["RhshfPortfolioFeed"].Group);
    }
}
