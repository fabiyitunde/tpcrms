using System.Reflection;
using CRMS.API.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CRMS.API.Tests;

/// <summary>
/// CRMS-LR-003 BI-13: the RH-SHF portal cannot change a booked principal. Its servicing endpoints only read, and the
/// one write it has (asking for a read-back from core banking) takes no amount and posts nothing; no portal
/// endpoint reaches the booking, drawdown or link handlers.
/// </summary>
public class PortalCannotChangePrincipalTests
{
    private static IEnumerable<(MethodInfo Action, HttpMethodAttribute Verb)> Actions(Type controller) =>
        controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>().Select(v => (m, v)));

    [Fact]
    public void BI_13_The_portals_servicing_endpoints_only_read_and_its_refresh_takes_no_amount()
    {
        var writes = Actions(typeof(RhshfServicingController)).Where(a => !a.Verb.HttpMethods.Contains("GET")).ToList();

        var refresh = Assert.Single(writes);
        Assert.Equal("refresh", refresh.Verb.Template);
        // Its body names only the FAC, a cycle and a request id: nothing that could carry an amount.
        var body = refresh.Action.GetParameters().Select(p => p.ParameterType).Where(t => t.IsClass && t != typeof(string)).ToList();
        Assert.All(body.SelectMany(t => t.GetProperties()), p => Assert.True(p.PropertyType == typeof(string) || p.PropertyType == typeof(int?),
            $"{p.DeclaringType!.Name}.{p.Name} could carry more than an identifier"));
        Assert.DoesNotContain(refresh.Action.GetParameters(), p => p.ParameterType == typeof(decimal) || p.ParameterType == typeof(decimal?));
    }

    [Fact]
    public void BI_13_Booking_drawdowns_and_links_are_staff_only_and_never_open_to_the_portals_key()
    {
        var controller = typeof(FacilityBookingController);
        Assert.NotNull(controller.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>());
        Assert.DoesNotContain(controller.GetMethods(), m => m.GetCustomAttributes().Any(a => a.GetType().Name == "ApiKeyAuthAttribute"));
        Assert.DoesNotContain(controller.GetMethods(), m => m.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>() is not null);
    }
}
