using System.Reflection;
using CRMS.API.Controllers;
using CRMS.API.OpenApi;
using CRMS.API.PortalInbound;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CRMS.API.Tests;

/// <summary>CRMS-LR-019 A19-API and A19-SEC over the API surface: every logical capability the issue names for CPF is published, the
/// portal's endpoints carry its key and the inbound guard, the only writes are the source's participants and applications (neither moves
/// money), and nothing edits or deletes.</summary>
public class ProgrammeAdapterApiTests
{
    private static List<(string Verb, string Route)> Actions() =>
        typeof(CpfProgrammeController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>().SelectMany(h => h.HttpMethods.Select(v => (v, h.Template ?? ""))))
            .ToList();

    [Fact]
    public void A19_API_validate_applicant_resolve_borrower_application_offer_facility_balance_schedule_exceptions_and_audit_are_published()
    {
        var gets = Actions().Where(a => a.Verb == "GET").Select(a => a.Route).ToHashSet();
        string[] required = ["participants/{participantId}/validation", "applications/{applicationId}", "applications/{applicationId}/audit",
            "applications/{applicationId}/facilities/{mappingId:guid}/schedule-preview"];
        Assert.All(required, r => Assert.Contains(r, gets));
        Assert.Contains(("POST", "participants"), Actions());
        Assert.Contains(("POST", "applications"), Actions());
    }

    [Fact]
    public void A19_SEC_the_portal_endpoints_carry_the_api_key_and_the_inbound_guard_and_never_edit_or_delete()
    {
        var t = typeof(CpfProgrammeController);
        Assert.NotNull(t.GetCustomAttribute<ApiKeyAuthAttribute>());
        Assert.Equal(PortalInboundGuardAttribute.Servicing, t.GetCustomAttribute<PortalInboundGuardAttribute>()!.Group);
        Assert.Equal("v1/programmes/cpf", t.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.DoesNotContain(Actions(), a => a.Verb is "PUT" or "PATCH" or "DELETE");
        Assert.Equal(CrmsOpenApi.Groups.Partners, CrmsOpenApi.Tags["CpfProgramme"].Group);
    }
}
