using System.Text.Json;
using CRMS.Infrastructure.ExternalServices.SmartComply;
using Xunit;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// The advanced CAC answer is kept whole: every company-level field and every person at the registry
/// (Affiliates), with the director import list (Directors) still limited to directors and shareholders.
/// Placeholder data only.
/// </summary>
public class SmartComplyCacMappingTests
{
    private static JsonSerializerOptions Opts() => new()
    {
        PropertyNameCaseInsensitive = true,
        Converters =
        {
            new FlexibleDecimalConverter(), new FlexibleNullableDecimalConverter(), new FlexibleIntConverter(),
            new FlexibleDateTimeConverter(), new FlexibleNullableDateTimeConverter(), new FlexibleStringConverter(),
            new FlexibleCacCountryReferenceConverter(), new FlexibleCacAffiliateTypeReferenceConverter(),
            new TolerantPrimitiveConverterFactory(),
        }
    };

    private const string Payload = """
    {"status":"success","data":{
      "company_name":"TEST COMPANY LTD","rc_number":"RC1234567","number":"1234567","company_id":987654,
      "entity_type":"PRIVATE_COMPANY_LIMITED_BY_SHARES","company_type":"RC","company_status":"ACTIVE",
      "company_address":"1 TEST STREET, IKEJA","branchAddress":"2 BRANCH ROAD, KANO","email_address":"test@example.com",
      "registrationDate":"2015-07-24T00:00:00","city":"IKEJA","state":"LAGOS","lga":"IKEJA","searchScore":0.98,
      "directors":[
        {"id":1,"surname":"TEST","firstname":"ADA","otherName":"","gender":"FEMALE","status":"ACTIVE",
         "address":"5 TEST CLOSE","streetNumber":"5","city":"IKEJA","state":"LAGOS","lga":"IKEJA","postcode":"100001",
         "email":"ada@example.com","phoneNumber":"08000000001","occupation":"FARMER","nationality":"NIGERIAN",
         "identityNumber":"A00000000","dateOfBirth":"1980-01-01","isChairman":true,"isCorporate":false,"isDesignated":true,
         "typeOfShares":"ORDINARY","numSharesAlloted":600000,"dateOfAppointment":"2015-07-24",
         "formerName":"","formerSurname":"OLDNAME","formerFirstName":"","formerNationality":"GHANAIAN",
         "otherDirectorshipDetails":"DIRECTOR AT OTHER TEST LTD","formType":"CAC 7",
         "countryFk":{"id":566,"code":"NG","name":"NIGERIA"},"affiliateTypeFk":{"id":1,"name":"DIRECTOR"},
         "affiliatesPscInformation":{"natureOfControl":"OWNERSHIP OF SHARES","percentage":"60"},
         "affiliatesResidentialAddress":{}},
        {"id":2,"surname":"TEST","firstname":"BOLA","otherName":"","gender":"MALE","status":"ACTIVE",
         "address":"","city":"","state":"","lga":"","email":"","phoneNumber":"","occupation":"COMPANY SECRETARY",
         "nationality":"NIGERIAN","identityNumber":"","dateOfBirth":"","isChairman":false,"isCorporate":false,"isDesignated":false,
         "typeOfShares":"","numSharesAlloted":"","dateOfAppointment":"2018-02-01",
         "countryFk":{"id":566,"code":"NG","name":"NIGERIA"},"affiliateTypeFk":{"id":4,"name":"SECRETARY"},
         "affiliatesPscInformation":{},"affiliatesResidentialAddress":{}},
        {"id":3,"surname":"","firstname":"","otherName":"","gender":"","status":"ACTIVE",
         "address":"9 HOLDING WAY","city":"ABUJA","state":"FCT","lga":"","email":"","phoneNumber":"","occupation":"",
         "nationality":"","identityNumber":"","dateOfBirth":"","isChairman":false,"isCorporate":true,"isDesignated":false,
         "typeOfShares":"ORDINARY","numSharesAlloted":400000,"dateOfAppointment":"2016-09-12",
         "corporationName":"TEST HOLDINGS LTD","rcNumber":"RC7654321",
         "countryFk":{"id":566,"code":"NG","name":"NIGERIA"},"affiliateTypeFk":{"id":2,"name":"SHAREHOLDER"},
         "affiliatesPscInformation":{},"affiliatesResidentialAddress":{}},
        {"id":4,"surname":"GONE","firstname":"EX","status":"INACTIVE","affiliateTypeFk":{"id":1,"name":"DIRECTOR"}}
      ]},"message":"ok"}
    """;

    [Fact]
    public void Company_level_fields_are_all_kept()
    {
        var result = SmartComplyProvider.MapCacAdvancedToResult(Data());

        Assert.Equal("TEST COMPANY LTD", result.CompanyName);
        Assert.Equal("RC1234567", result.RcNumber);
        Assert.Equal("1234567", result.RegistrationNumberRaw);
        Assert.Equal(987654, result.CompanyId);
        Assert.Equal("PRIVATE_COMPANY_LIMITED_BY_SHARES", result.CompanyType);
        Assert.Equal("ACTIVE", result.Status);
        Assert.Equal("1 TEST STREET, IKEJA", result.Address);
        Assert.Equal("2 BRANCH ROAD, KANO", result.BranchAddress);
        Assert.Equal("IKEJA", result.Lga);
        Assert.Equal("LAGOS", result.State);
        Assert.Equal("test@example.com", result.Email);
        Assert.Equal(0.98, result.SearchScore);
    }

    [Fact]
    public void Directors_stay_directors_and_shareholders_while_affiliates_list_everyone_active()
    {
        var result = SmartComplyProvider.MapCacAdvancedToResult(Data());

        Assert.Equal(2, result.Directors.Count);                             // ADA (director) + TEST HOLDINGS (shareholder)
        Assert.DoesNotContain(result.Directors, d => d.AffiliateType == "SECRETARY");
        Assert.Equal(3, result.Affiliates!.Count);                           // + the secretary; the INACTIVE row is dropped
        Assert.Contains(result.Affiliates, d => d.AffiliateType == "SECRETARY" && d.FullName == "BOLA TEST");
        Assert.DoesNotContain(result.Affiliates, d => d.Status == "INACTIVE");
    }

    [Fact]
    public void Everything_the_registry_says_about_a_person_is_kept()
    {
        var result = SmartComplyProvider.MapCacAdvancedToResult(Data());
        var ada = Assert.Single(result.Directors, d => d.FullName == "ADA TEST");

        Assert.True(ada.IsChairman);
        Assert.True(ada.IsDesignated);
        Assert.Equal("OLDNAME", ada.FormerSurname);
        Assert.Null(ada.FormerName);                                          // blank strings read as null
        Assert.Equal("GHANAIAN", ada.FormerNationality);
        Assert.Equal("100001", ada.Postcode);
        Assert.Equal("5", ada.StreetNumber);
        Assert.Equal("DIRECTOR AT OTHER TEST LTD", ada.OtherDirectorshipDetails);
        Assert.Equal("CAC 7", ada.FormType);
        Assert.Equal("natureOfControl: OWNERSHIP OF SHARES; percentage: 60", ada.PscInformation);
        Assert.Equal("A00000000", ada.IdentityNumber);                        // kept on the record, never shown on a page
    }

    [Fact]
    public void A_corporate_shareholder_keeps_its_corporation_and_rc_number()
    {
        var result = SmartComplyProvider.MapCacAdvancedToResult(Data());
        var holding = Assert.Single(result.Directors, d => d.IsCorporate == true);

        Assert.Null(holding.FullName);                                        // no person name; the card falls back to the corporation
        Assert.Equal("TEST HOLDINGS LTD", holding.CorporationName);
        Assert.Equal("RC7654321", holding.CorporateRcNumber);
        Assert.Equal(400000, holding.NumSharesAlloted);
        Assert.Null(holding.PscInformation);                                  // an empty object reads as nothing
    }

    private static CacAdvancedData Data()
    {
        var response = JsonSerializer.Deserialize<SmartComplyResponse<CacAdvancedData>>(Payload, Opts());
        Assert.NotNull(response?.Data);
        return response!.Data!;
    }
}
