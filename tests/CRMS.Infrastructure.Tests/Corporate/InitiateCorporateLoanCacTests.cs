using CRMS.Application.LoanApplication.Commands;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;
using Moq;
using Xunit;
using App = CRMS.Domain.Aggregates.LoanApplication.LoanApplication;

namespace CRMS.Infrastructure.Tests.Corporate;

/// <summary>
/// The new-application wizard looks the company up at the CAC (billed) before the case exists. Creating
/// the case keeps that answer as the company profile without calling SmartComply again.
/// </summary>
public class InitiateCorporateLoanCacTests
{
    private static (InitiateCorporateLoanHandler Handler, Mock<ILoanApplicationRepository> Repo) Build()
    {
        var repo = new Mock<ILoanApplicationRepository>();
        var cbs = new Mock<ICoreBankingService>();
        cbs.Setup(c => c.GetCustomerByAccountNumberAsync("0123456789", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(new CustomerInfo("CUST-001", "TEST COMPANY LTD", CustomerType.Corporate, null, null, null, null, null)));
        cbs.Setup(c => c.GetCorporateInfoAsync("0123456789", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(new CorporateInfo("CUST-001", "TEST COMPANY LTD", "RC1234567", null, null, null, null)));
        cbs.Setup(c => c.GetSignatoriesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<IReadOnlyList<SignatoryInfo>>("none in this test"));
        cbs.Setup(c => c.GetStatementAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<AccountStatement>("none in this test"));
        var statements = new Mock<IBankStatementRepository>();
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        return (new InitiateCorporateLoanHandler(repo.Object, cbs.Object, statements.Object, uow.Object), repo);
    }

    private static InitiateCorporateLoanCommand Command(CacCompanyInput? cac) => new(
        LoanProductId: Guid.NewGuid(), ProductCode: "CORP-TERM", AccountNumber: "0123456789",
        RequestedAmount: 5_000_000m, Currency: "NGN", RequestedTenorMonths: 12, InterestRatePerAnnum: 21.5m,
        InterestRateType: InterestRateType.Reducing, InitiatedByUserId: Guid.NewGuid(), BranchId: Guid.NewGuid(),
        Purpose: "Working capital",
        Directors: [new DirectorInput("ADA TEST", "22200000001", null, null, null, true, "DIRECTOR", "2015-07-24")],
        CacCompany: cac);

    [Fact]
    public async Task The_wizards_cac_answer_is_kept_on_the_new_case()
    {
        var (handler, repo) = Build();
        App? saved = null;
        repo.Setup(r => r.AddAsync(It.IsAny<App>(), It.IsAny<CancellationToken>())).Callback<App, CancellationToken>((a, _) => saved = a).Returns(Task.CompletedTask);
        var cac = new CacCompanyInput("ACTIVE", "PRIVATE_COMPANY_LIMITED_BY_SHARES", "2015-07-24", null, null, 987654,
            "1 TEST STREET", "IKEJA", "LAGOS", """{"CompanyName":"TEST COMPANY LTD","Directors":[]}""");

        var result = await handler.Handle(Command(cac));

        Assert.True(result.IsSuccess, result.Error);
        Assert.NotNull(saved);
        Assert.Equal("ACTIVE", saved!.CacStatus);
        Assert.Equal("PRIVATE_COMPANY_LIMITED_BY_SHARES", saved.CacEntityType);
        Assert.Equal(987654, saved.CacCompanyId);
        Assert.Equal("IKEJA", saved.CacCity);
        Assert.NotNull(saved.CacFetchedAt);
        Assert.Contains("TEST COMPANY LTD", saved.CacRawJson);
        Assert.Equal("ACTIVE", result.Data.CacStatus);                     // and the DTO carries it straight back
        Assert.Equal("TEST COMPANY LTD", result.Data.CacProfile?.CompanyName);
        var director = Assert.Single(saved.Parties);
        Assert.Equal("ADA TEST", director.FullName);
    }

    [Fact]
    public async Task A_case_created_without_a_lookup_has_no_profile()
    {
        var (handler, repo) = Build();
        App? saved = null;
        repo.Setup(r => r.AddAsync(It.IsAny<App>(), It.IsAny<CancellationToken>())).Callback<App, CancellationToken>((a, _) => saved = a).Returns(Task.CompletedTask);

        var result = await handler.Handle(Command(cac: null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Null(saved!.CacFetchedAt);
        Assert.Null(result.Data.CacProfile);
    }
}
