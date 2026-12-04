using CRMS.Domain.Enums;
using CRMS.Domain.ValueObjects;
using App = CRMS.Domain.Aggregates.LoanApplication.LoanApplication;
using Xunit;

namespace CRMS.Domain.Tests.Aggregates.LoanApplication;

/// <summary>
/// A corporate case keeps what the CAC registry said about the company (the same Cac* set NAMP has),
/// set either from the wizard's lookup at creation or by "Fetch from CAC" on the case. Informational,
/// so it can be set at any stage and a later answer replaces the earlier one.
/// </summary>
public class LoanApplicationCacCompanyProfileTests
{
    private static App Corporate() => App.CreateCorporate(
        loanProductId: Guid.NewGuid(), productCode: "CORP-TERM", accountNumber: "0123456789",
        customerId: "CUST-001", customerName: "TEST COMPANY LTD", requestedAmount: Money.Create(5_000_000m),
        requestedTenorMonths: 12, interestRatePerAnnum: 21.5m, interestRateType: InterestRateType.Reducing,
        initiatedByUserId: Guid.NewGuid(), branchId: Guid.NewGuid(), registrationNumber: "RC1234567").Value;

    [Fact]
    public void A_new_case_has_no_cac_profile()
    {
        var app = Corporate();

        Assert.Null(app.CacFetchedAt);
        Assert.Null(app.CacStatus);
        Assert.Null(app.CacRawJson);
        Assert.Equal("RC1234567", app.RegistrationNumber);
    }

    [Fact]
    public void Setting_the_profile_fills_every_field_and_stamps_the_time()
    {
        var app = Corporate();
        var before = DateTime.UtcNow.AddSeconds(-1);

        app.SetCacCompanyProfile("ACTIVE", "PRIVATE_COMPANY_LIMITED_BY_SHARES", "2015-07-24", null, null,
            123456, "1 TEST STREET", "LAGOS", "LAGOS", """{"CompanyName":"TEST COMPANY LTD"}""");

        Assert.Equal("ACTIVE", app.CacStatus);
        Assert.Equal("PRIVATE_COMPANY_LIMITED_BY_SHARES", app.CacEntityType);
        Assert.Equal("2015-07-24", app.CacRegistrationDate);
        Assert.Null(app.CacNatureOfBusiness);         // the advanced lookup never supplies these two
        Assert.Null(app.CacShareCapital);
        Assert.Equal(123456, app.CacCompanyId);
        Assert.Equal("1 TEST STREET", app.CacAddress);
        Assert.Equal("LAGOS", app.CacCity);
        Assert.Equal("LAGOS", app.CacState);
        Assert.Contains("TEST COMPANY LTD", app.CacRawJson);
        Assert.NotNull(app.CacFetchedAt);
        Assert.True(app.CacFetchedAt >= before);
    }

    [Fact]
    public void A_later_answer_replaces_the_earlier_one_whatever_the_stage()
    {
        var app = Corporate();
        app.SetCacCompanyProfile("ACTIVE", "RC", "2015-07-24", null, null, 1, "OLD ADDRESS", null, null, "{}");
        app.Submit(Guid.NewGuid());   // informational data, so a submitted case can still be refreshed

        app.SetCacCompanyProfile("INACTIVE", "BN", "2016-01-01", "Farming", 10_000_000m, 2, "NEW ADDRESS", "KANO", "KANO", """{"v":2}""");

        Assert.Equal("INACTIVE", app.CacStatus);
        Assert.Equal("BN", app.CacEntityType);
        Assert.Equal("Farming", app.CacNatureOfBusiness);
        Assert.Equal(10_000_000m, app.CacShareCapital);
        Assert.Equal(2, app.CacCompanyId);
        Assert.Equal("NEW ADDRESS", app.CacAddress);
        Assert.Equal("""{"v":2}""", app.CacRawJson);
    }
}
