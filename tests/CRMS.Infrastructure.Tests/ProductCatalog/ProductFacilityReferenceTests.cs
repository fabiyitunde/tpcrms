using System.Text.Json;
using CRMS.Application.Rhshf.Webhooks;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Infrastructure.Tests.Servicing;

namespace CRMS.Infrastructure.Tests.ProductCatalog;

/// <summary>
/// CRMS-LR-002 CP-24: the portal gets the product and the version a loan was booked on, and only for a
/// loan booked while product versions were on; for any other loan the message is exactly as before.
/// </summary>
public class ProductFacilityReferenceTests
{
    private static (Domain.Aggregates.Rhshf.RhshfCreditProfile Profile, CreditFacility Facility) Booked(Guid? versionId, int? versionNumber)
    {
        var profile = FacilityTestCases.RhshfAtDisbursement();
        var origin = FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, 51_500_000m, null, null)
            with { ProductCode = "RHSHF-DRY", ProductVersionId = versionId, ProductVersionNumber = versionNumber };
        return (profile, CreditFacility.Create(origin).Value);
    }

    [Fact]
    public void CP_24_FACILITY_BOOKED_carries_the_product_and_version_the_loan_was_booked_on()
    {
        var (profile, facility) = Booked(Guid.NewGuid(), 3);

        var payload = RhshfWebhookPayloadBuilder.Build(profile, RhshfCallbackEventType.FacilityBooked, "evt-1", DateTime.UtcNow, facility: facility);
        var json = JsonSerializer.Serialize(payload, RhshfCallbackService.JsonOptions);

        Assert.Equal("RHSHF-DRY", payload.Facility!.ProductCode);
        Assert.Equal(3, payload.Facility.ProductVersion);
        Assert.Contains("\"productVersion\":3", json);
        Assert.Contains("\"productCode\":\"RHSHF-DRY\"", json);
        Assert.Contains($"\"facilityReference\":\"{facility.FacilityReference}\"", json);
    }

    [Fact]
    public void CP_24_CP_20_A_loan_booked_without_versions_sends_the_portal_the_same_message_as_before()
    {
        var (profile, facility) = Booked(null, null);

        var payload = RhshfWebhookPayloadBuilder.Build(profile, RhshfCallbackEventType.FacilityBooked, "evt-1", DateTime.UtcNow, facility: facility);
        var json = JsonSerializer.Serialize(payload, RhshfCallbackService.JsonOptions);

        Assert.Null(payload.Facility!.ProductCode);
        Assert.DoesNotContain("productVersion", json);
        Assert.DoesNotContain("productCode", json);
    }

    [Fact]
    public void CP_24_The_portal_facility_read_omits_the_product_reference_until_one_was_recorded()
    {
        var without = new PortalFacilityDto(Guid.NewGuid(), "R-C1", "R", 1, "P", "S", "fac", "FAC", "Active", 1, "NGN", 1m, 1m, 1m, 1m,
            "LN-1", "******6789", null, null);
        var with = without with { ProductCode = "RHSHF-DRY", ProductVersion = 2 };
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        Assert.DoesNotContain("product", JsonSerializer.Serialize(without, web), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"productVersion\":2", JsonSerializer.Serialize(with, web));
    }

    [Fact]
    public void AP_06_The_booked_facility_message_carries_no_supply_instruction()
    {
        var (profile, facility) = Booked(Guid.NewGuid(), 3);

        var json = JsonSerializer.Serialize(
            RhshfWebhookPayloadBuilder.Build(profile, RhshfCallbackEventType.FacilityBooked, "evt-1", DateTime.UtcNow, facility: facility).Facility,
            RhshfCallbackService.JsonOptions);

        // Supplier authorisation stays the portal's: the facility block reports the loan, never tells anyone to supply.
        foreach (var word in new[] { "supplier", "supply", "authori", "release", "instruction" })
            Assert.DoesNotContain(word, json, StringComparison.OrdinalIgnoreCase);
    }
}
