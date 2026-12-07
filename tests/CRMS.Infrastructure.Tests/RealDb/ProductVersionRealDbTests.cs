using CRMS.Application.ProductCatalog.Versions;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Common;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Domain.ValueObjects;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Tests.ProductCatalog;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// CRMS-LR-002 (CRMSQA#6) guards only real MySQL can prove (SEC-01, SEC-02, SEC-09, CP-15, AC-11): unique
/// product codes, one Active version and one open change per product held by the database, and racing
/// makers and checkers landing once. Skipped unless CRMS_REALDB_TESTS=1 with Docker running; on TEST the
/// same guards are checked by hand (docs/loan-repayment/test-environment-checks.md, check H).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class ProductVersionRealDbTests
{
    private static readonly DateOnly Today = ProductVersionTests.Today;
    private readonly MySqlRealDbFixture _db;

    public ProductVersionRealDbTests(MySqlRealDbFixture db) => _db = db;

    private static IRoleRepository Roles()
    {
        var roles = new Mock<IRoleRepository>();
        roles.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([ApplicationRole.Create(Domain.Constants.Roles.SystemAdmin, null, RoleType.System)]);
        return roles.Object;
    }

    private static IFineractDirectService Fineract()
    {
        var f = new Mock<IFineractDirectService>();
        f.Setup(x => x.GetLoanProductAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(ProductVersionTests.CbsProduct(9.5m)));
        return f.Object;
    }

    private static AuditService Audit(CRMSDbContext db) => new(new AuditLogRepository(db), new DataAccessLogRepository(db), db);

    private async Task<Guid> ProductAsync()
    {
        await using var db = _db.CreateContext();
        var p = LoanProduct.Create("RV-" + Guid.NewGuid().ToString("N")[..8], "Real", "d", LoanProductType.Rhshf,
            Money.Create(100_000), Money.Create(100_000_000), 3, 9, 9.5m, ProductVersionTests.CbsId).Value;
        db.LoanProducts.Add(p);
        await db.SaveChangesAsync();
        return p.Id;
    }

    private static ProposeProductVersionCommand Proposal(Guid productId, Guid maker) => new(
        productId, ProductCategory.InputFinancing, [FacilityBorrowerType.Fac], [RepaymentChannel.StandingInstruction], "NGN",
        1_000_000m, 100_000_000m, 3, 9, 0, Today, null, "CC/1", "Paper", maker, "Maker");

    private Task<Application.Common.ApplicationResult<Guid>> ProposeAsync(CRMSDbContext db, Guid productId, Guid maker) =>
        new ProposeProductVersionHandler(new LoanProductRepository(db), new ProductConfigurationRepository(db), Fineract(), Roles(), Audit(db),
            new ProductVersionTests.FixedClock(Today)).Handle(Proposal(productId, maker));

    [SkippableFact]
    public async Task SEC_01_A_second_product_with_the_same_code_is_refused_by_the_database()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        await using var db = _db.CreateContext();
        var code = "DUP-" + Guid.NewGuid().ToString("N")[..8];
        db.LoanProducts.Add(LoanProduct.Create(code, "A", "d", LoanProductType.Corporate, Money.Create(1), Money.Create(2), 1, 2).Value);
        await db.SaveChangesAsync();

        await using var other = _db.CreateContext();
        other.LoanProducts.Add(LoanProduct.Create(code, "B", "d", LoanProductType.Corporate, Money.Create(1), Money.Create(2), 1, 2).Value);
        await Assert.ThrowsAsync<DbUpdateException>(() => other.SaveChangesAsync());
    }

    [SkippableFact]
    public async Task SEC_09_AC_11_Two_makers_proposing_at_once_leave_one_open_version()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var productId = await ProductAsync();
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();

        var results = await Task.WhenAll(ProposeAsync(a, productId, Guid.NewGuid()), ProposeAsync(b, productId, Guid.NewGuid()));

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.LoanProductVersions.CountAsync(v => v.LoanProductId == productId));
    }

    [SkippableFact]
    public async Task SEC_02_CP_15_Two_checkers_approving_at_once_apply_it_once_and_the_database_refuses_a_second_active_version()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var productId = await ProductAsync();
        await using (var db = _db.CreateContext())
            Assert.True((await ProposeAsync(db, productId, Guid.NewGuid())).IsSuccess);

        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        var ra = new ProductConfigurationRepository(a);
        var rb = new ProductConfigurationRepository(b);
        var va = await a.LoanProductVersions.SingleAsync(v => v.LoanProductId == productId);
        var vb = await b.LoanProductVersions.SingleAsync(v => v.LoanProductId == productId);
        Assert.True(va.Approve(Guid.NewGuid(), "A", [Domain.Constants.Roles.RiskManager], Today).IsSuccess);
        Assert.True(vb.Approve(Guid.NewGuid(), "B", [Domain.Constants.Roles.RiskManager], Today).IsSuccess);

        var saved = await Task.WhenAll(ra.TrySaveAsync(), rb.TrySaveAsync());
        Assert.Equal(1, saved.Count(s => s));

        // A second Active row, however it got there, is refused by the (product, ActiveMarker) index.
        await using var c = _db.CreateContext();
        var product = await c.LoanProducts.SingleAsync(p => p.Id == productId);
        var rogue = LoanProductVersion.Draft(product, 99, null,
            new ProductVersionTerms(ProductCategory.InputFinancing, [FacilityBorrowerType.Fac], [RepaymentChannel.StandingInstruction],
                "NGN", 1_000_000m, 100_000_000m, 3, 9, 0, Today.AddDays(400), null, "CC/2"),
            ProductTermsSnapshot.From(ProductVersionTests.CbsProduct(9.5m)), DateTime.UtcNow, "Rogue", Guid.NewGuid(), "Maker",
            [Domain.Constants.Roles.SystemAdmin], Today).Value;
        rogue.Submit(rogue.MakerUserId);
        rogue.Approve(Guid.NewGuid(), "Checker", [Domain.Constants.Roles.RiskManager], Today);
        c.LoanProductVersions.Add(rogue);
        Assert.False(await new ProductConfigurationRepository(c).TrySaveAsync());
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.LoanProductVersions.CountAsync(v => v.LoanProductId == productId && v.Status == ProductVersionStatus.Active));
    }
}
