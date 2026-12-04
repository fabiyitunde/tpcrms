using System.Text.Json;
using CRMS.Application.Common;
using CRMS.Domain.Interfaces;
using Xunit;

namespace CRMS.Application.Tests.Common;

/// <summary>
/// The CAC answer a case stores (serialised SmartComplyCacResult) must read back whole, including
/// answers written before the record gained its later members, and unreadable text must read as null
/// rather than break a page.
/// </summary>
public class CacProfileJsonTests
{
    private static SmartComplyCacDirector Person(string name, string role, bool? chairman = null, string? corporation = null) => new(
        Id: 1, Surname: null, FirstName: null, OtherName: null, FullName: name, Gender: "MALE", DateOfBirth: "1980-01-01",
        Nationality: "NIGERIAN", Occupation: "FARMER", Email: null, PhoneNumber: null, Address: "1 TEST STREET", City: "KANO",
        State: "KANO", Lga: "NASSARAWA", Status: "ACTIVE", IsChairman: chairman, IsCorporate: corporation is not null,
        DateOfAppointment: "2016-01-01", AffiliateType: role, TypeOfShares: "ORDINARY", NumSharesAlloted: 1000,
        IdentityNumber: null, Country: "NIGERIA", IsDesignated: true, FormerSurname: "OLD", CorporationName: corporation,
        PscInformation: "Nature of control: ownership of shares 60%");

    [Fact]
    public void Round_trips_the_whole_answer_including_affiliates()
    {
        var director = Person("ADA TEST", "DIRECTOR", chairman: true);
        var secretary = Person("BOLA TEST", "SECRETARY");
        var original = new SmartComplyCacResult(
            "TEST COMPANY LTD", "RC1234567", "PRIVATE_COMPANY_LIMITED_BY_SHARES", "2015-07-24", "1 TEST STREET", "KANO", "KANO",
            "test@example.com", "ACTIVE", null, null, 987654, [director],
            Lga: "NASSARAWA", BranchAddress: "2 BRANCH ROAD", RegistrationNumberRaw: "1234567", SearchScore: 0.98,
            Affiliates: [director, secretary]);

        var read = CacProfileJson.Read(JsonSerializer.Serialize(original));

        // Records holding lists compare by reference, so empty both lists before comparing the scalars,
        // then compare the people element by element (SmartComplyCacDirector has value equality).
        Assert.NotNull(read);
        Assert.Equal(original with { Directors = null!, Affiliates = null }, read! with { Directors = null!, Affiliates = null });
        Assert.Equal(original.Directors.Single(), Assert.Single(read.Directors));
        Assert.Equal(original.Affiliates!, read.Affiliates!);
        Assert.Equal(2, CacProfileJson.People(read).Count);
        Assert.Equal("BOLA TEST", CacProfileJson.People(read)[1].FullName);
        Assert.True(read!.Affiliates![0].IsDesignated);
        Assert.Equal("OLD", read.Affiliates[0].FormerSurname);
        Assert.Equal("Nature of control: ownership of shares 60%", read.Affiliates[0].PscInformation);
    }

    [Fact]
    public void An_answer_stored_before_the_newer_members_existed_still_reads()
    {
        // Exactly the shape NAMP cases stored in 2026: no Lga, BranchAddress, Affiliates or the director's later fields.
        const string older = """
            {"CompanyName":"TEST COMPANY LTD","RcNumber":"RC1234567","CompanyType":"RC","RegistrationDate":"2015-07-24",
             "Address":"1 TEST STREET","City":"KANO","State":"KANO","Email":null,"Status":"ACTIVE","NatureOfBusiness":null,
             "ShareCapital":null,"CompanyId":5,
             "Directors":[{"Id":1,"Surname":"TEST","FirstName":"ADA","OtherName":null,"FullName":"ADA TEST","Gender":"FEMALE",
               "DateOfBirth":null,"Nationality":"NIGERIAN","Occupation":null,"Email":null,"PhoneNumber":null,"Address":null,
               "City":null,"State":null,"Lga":null,"Status":"ACTIVE","IsChairman":true,"IsCorporate":false,
               "DateOfAppointment":"2016-01-01","AffiliateType":"DIRECTOR","TypeOfShares":null,"NumSharesAlloted":null,
               "IdentityNumber":null,"Country":"NIGERIA"}]}
            """;

        var read = CacProfileJson.Read(older);

        Assert.NotNull(read);
        Assert.Equal("TEST COMPANY LTD", read!.CompanyName);
        Assert.Null(read.Lga);
        Assert.Null(read.Affiliates);
        var person = Assert.Single(CacProfileJson.People(read));   // falls back to Directors
        Assert.Equal("ADA TEST", person.FullName);
        Assert.Null(person.IsDesignated);
        Assert.Null(person.CorporationName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    public void Blank_or_unreadable_text_reads_as_null(string? raw) => Assert.Null(CacProfileJson.Read(raw));

    [Fact]
    public void Nobody_is_listed_for_a_missing_profile() => Assert.Empty(CacProfileJson.People(null));
}
