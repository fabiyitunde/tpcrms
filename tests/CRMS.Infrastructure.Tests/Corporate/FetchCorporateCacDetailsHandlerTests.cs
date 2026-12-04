using CRMS.Application.Billing;
using CRMS.Application.LoanApplication.Commands;
using CRMS.Domain.Aggregates.Billing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;
using Moq;
using Xunit;
using App = CRMS.Domain.Aggregates.LoanApplication.LoanApplication;

namespace CRMS.Infrastructure.Tests.Corporate;

/// <summary>
/// "Fetch from CAC" on a corporate case: billed under the Corporate flow, refused without an RC number,
/// never charged twice for a case that already has a profile unless a refresh was asked for, and it
/// touches only the company profile, never the case's director parties.
/// </summary>
public class FetchCorporateCacDetailsHandlerTests
{
    private static App Corporate(string? rc = "RC1234567")
    {
        var app = App.CreateCorporate(
            loanProductId: Guid.NewGuid(), productCode: "CORP-TERM", accountNumber: "0123456789",
            customerId: "CUST-001", customerName: "TEST COMPANY LTD", requestedAmount: Money.Create(5_000_000m),
            requestedTenorMonths: 12, interestRatePerAnnum: 21.5m, interestRateType: InterestRateType.Reducing,
            initiatedByUserId: Guid.NewGuid(), branchId: Guid.NewGuid(), registrationNumber: rc).Value;
        app.AddParty(PartyType.Director, "ADA TEST", "22200000001", null, null, "DIRECTOR", 60m);
        return app;
    }

    private static SmartComplyCacResult Cac(string status = "ACTIVE") => new(
        "TEST COMPANY LTD", "RC1234567", "PRIVATE_COMPANY_LIMITED_BY_SHARES", "2015-07-24", "1 TEST STREET", "IKEJA", "LAGOS",
        null, status, null, null, 987654,
        [new SmartComplyCacDirector(1, "TEST", "ADA", null, "ADA TEST", null, null, null, null, null, null, null, null, null, null,
            "ACTIVE", true, false, "2015-07-24", "DIRECTOR", null, null, null, "NIGERIA"),
         new SmartComplyCacDirector(2, "TEST", "BOLA", null, "BOLA TEST", null, null, null, null, null, null, null, null, null, null,
            "ACTIVE", false, false, "2016-01-01", "DIRECTOR", null, null, null, "NIGERIA")],
        Lga: "IKEJA");

    private static (FetchCorporateCacDetailsHandler Handler, Mock<ISmartComplyProvider> SmartComply, Mock<IUnitOfWork> Uow) Build(App app)
    {
        var repo = new Mock<ILoanApplicationRepository>();
        repo.Setup(r => r.GetByIdWithPartiesAsync(app.Id, It.IsAny<CancellationToken>())).ReturnsAsync(app);
        var smartComply = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        return (new FetchCorporateCacDetailsHandler(repo.Object, smartComply.Object, uow.Object), smartComply, uow);
    }

    [Fact]
    public async Task A_case_without_an_rc_number_is_refused_before_any_billed_call()
    {
        var app = Corporate(rc: null);
        var (handler, smartComply, uow) = Build(app);

        var result = await handler.Handle(new FetchCorporateCacDetailsCommand(app.Id, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Contains("RC number", result.Error);
        smartComply.VerifyNoOtherCalls();
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_first_fetch_is_billed_to_the_corporate_flow_and_saves_the_whole_answer()
    {
        var app = Corporate();
        var (handler, smartComply, uow) = Build(app);
        BillingScope? seen = null;
        smartComply.Setup(s => s.VerifyCacAdvancedAsync("RC1234567", "TEST COMPANY LTD", "RC", It.IsAny<CancellationToken>()))
            .Callback(() => seen = BillingContext.Current)
            .ReturnsAsync(Result.Success(Cac()));
        var user = Guid.NewGuid();

        var result = await handler.Handle(new FetchCorporateCacDetailsCommand(app.Id, user));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("ACTIVE", app.CacStatus);
        Assert.Equal("PRIVATE_COMPANY_LIMITED_BY_SHARES", app.CacEntityType);
        Assert.Equal(987654, app.CacCompanyId);
        Assert.Equal("IKEJA", app.CacCity);
        Assert.NotNull(app.CacFetchedAt);
        Assert.Contains("BOLA TEST", app.CacRawJson);                         // every person the registry listed is kept
        Assert.Equal(BillingFlow.Corporate, seen!.Flow);
        Assert.Equal("Company", seen.SubjectType);
        Assert.Equal(app.Id, seen.CaseId);
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_case_that_already_has_a_profile_is_not_charged_again_without_an_explicit_refresh()
    {
        var app = Corporate();
        app.SetCacCompanyProfile("ACTIVE", "RC", "2015-07-24", null, null, 1, "OLD", null, null, "{}");
        var (handler, smartComply, uow) = Build(app);

        var result = await handler.Handle(new FetchCorporateCacDetailsCommand(app.Id, Guid.NewGuid(), ForceRefresh: false));

        Assert.True(result.IsSuccess);
        Assert.Equal("OLD", app.CacAddress);
        smartComply.VerifyNoOtherCalls();
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task An_explicit_refresh_makes_one_billed_call_and_replaces_the_profile()
    {
        var app = Corporate();
        app.SetCacCompanyProfile("ACTIVE", "RC", "2015-07-24", null, null, 1, "OLD", null, null, "{}");
        var (handler, smartComply, uow) = Build(app);
        smartComply.Setup(s => s.VerifyCacAdvancedAsync("RC1234567", "TEST COMPANY LTD", "RC", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(Cac(status: "INACTIVE")));

        var result = await handler.Handle(new FetchCorporateCacDetailsCommand(app.Id, Guid.NewGuid(), ForceRefresh: true));

        Assert.True(result.IsSuccess);
        Assert.Equal("INACTIVE", app.CacStatus);
        Assert.Equal("1 TEST STREET", app.CacAddress);
        smartComply.Verify(s => s.VerifyCacAdvancedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_failed_lookup_changes_nothing_and_saves_nothing()
    {
        var app = Corporate();
        var (handler, smartComply, uow) = Build(app);
        smartComply.Setup(s => s.VerifyCacAdvancedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<SmartComplyCacResult>("Company not found"));

        var result = await handler.Handle(new FetchCorporateCacDetailsCommand(app.Id, Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Equal("Company not found", result.Error);
        Assert.Null(app.CacFetchedAt);
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_director_parties_on_the_case_are_left_alone()
    {
        var app = Corporate();
        var (handler, smartComply, _) = Build(app);
        smartComply.Setup(s => s.VerifyCacAdvancedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(Cac()));      // the registry lists two directors; the case has one party

        await handler.Handle(new FetchCorporateCacDetailsCommand(app.Id, Guid.NewGuid()));

        var party = Assert.Single(app.Parties);
        Assert.Equal("ADA TEST", party.FullName);
        Assert.Equal("22200000001", party.BVN);
    }

    [Theory]
    [InlineData("RC1234567", "RC")]
    [InlineData("1234567", "RC")]
    [InlineData("BN123456", "BN")]
    [InlineData("it/10056", "IT")]
    public void The_company_type_follows_the_registration_prefix(string rc, string expected) =>
        Assert.Equal(expected, FetchCorporateCacDetailsHandler.DeriveCompanyType(rc));
}
