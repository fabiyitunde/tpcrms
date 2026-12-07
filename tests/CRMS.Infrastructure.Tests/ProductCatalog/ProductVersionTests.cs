using CRMS.Application.Common;
using CRMS.Application.ProductCatalog.Versions;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Domain.ValueObjects;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace CRMS.Infrastructure.Tests.ProductCatalog;

/// <summary>
/// CRMS-LR-002 (CRMSQA#6) product versions, programme mappings, retirement and the offer and booking check,
/// end to end through the handlers and the repository on the in-memory database, with core banking's
/// product served by a stand-in. Test names carry the register IDs. The database-only guards (unique
/// indexes under concurrency) are in RealDb/ProductVersionRealDbTests.
/// </summary>
public class ProductVersionTests
{
    internal static readonly Guid Admin = Guid.NewGuid();
    internal static readonly Guid Admin2 = Guid.NewGuid();
    internal static readonly Guid Risk = Guid.NewGuid();
    internal static readonly Guid Officer = Guid.NewGuid();
    internal static readonly DateOnly Today = new(2027, 1, 10);
    internal const int CbsId = 77;

    internal sealed class FixedClock(DateOnly day) : TimeProvider
    {
        public DateOnly Day { get; set; } = day;
        public override DateTimeOffset GetUtcNow() => new(Day.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
    }

    /// <summary>Switches on for the named products' codes only (or every product when none are named).</summary>
    internal sealed class Switches : IFinancialSwitches
    {
        public bool Versioning { get; set; } = true;
        public Task<bool> IsOnAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default) =>
            Task.FromResult(name == FinancialSwitchNames.ProductVersioningEnabled && Versioning);
    }

    internal sealed class Harness
    {
        public CRMSDbContext Db { get; }
        public ProductConfigurationRepository Config { get; }
        public LoanProductRepository Products { get; }
        public IRoleRepository Roles { get; }
        public AuditService Audit { get; }
        public FixedClock Clock { get; } = new(Today);
        public Switches Switch { get; } = new();
        public FineractLoanProduct Cbs { get; set; } = CbsProduct(9.5m);
        public int CbsReads { get; private set; }
        public IFineractDirectService Fineract { get; }
        public LoanProduct Product { get; }

        public Harness(string? databaseName = null, LoanProduct? product = null)
        {
            Db = NewContext(databaseName ?? "Products_" + Guid.NewGuid());
            Config = new ProductConfigurationRepository(Db);
            Products = new LoanProductRepository(Db);
            var roles = new Mock<IRoleRepository>();
            roles.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid id, CancellationToken _) =>
                    id == Admin || id == Admin2 ? [Role(Domain.Constants.Roles.SystemAdmin)]
                    : id == Risk ? [Role(Domain.Constants.Roles.RiskManager)]
                    : (IReadOnlyList<ApplicationRole>)[Role(Domain.Constants.Roles.CreditOfficer)]);
            Roles = roles.Object;
            Audit = new AuditService(new AuditLogRepository(Db), new DataAccessLogRepository(Db), Db);
            var fineract = new Mock<IFineractDirectService>();
            fineract.Setup(f => f.GetLoanProductAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((int id, CancellationToken _) =>
                {
                    CbsReads++;
                    return id == Cbs.Id ? Result.Success(Cbs) : Result.Failure<FineractLoanProduct>("not found");
                });
            fineract.Setup(f => f.GetLoanProductsAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Result.Success<IReadOnlyList<FineractLoanProduct>>([Cbs]));
            Fineract = fineract.Object;

            Product = product ?? Db.LoanProducts.FirstOrDefault() ?? AddProduct();
        }

        public static CRMSDbContext NewContext(string name) =>
            new(new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase(name).Options);

        private LoanProduct AddProduct()
        {
            var p = LoanProduct.Create("RHSHF-DRY", "RH-SHF Dry Season", "Input financing", LoanProductType.Rhshf,
                Money.Create(100_000), Money.Create(100_000_000), 3, 9, 9.5m, CbsId).Value;
            p.Activate();
            Db.LoanProducts.Add(p);
            Db.SaveChanges();
            return p;
        }

        private static ApplicationRole Role(string name) => ApplicationRole.Create(name, name, RoleType.System);

        public ProposeProductVersionCommand Proposal(Guid by, DateOnly? from = null, Action<ProposalShape>? shape = null)
        {
            var s = new ProposalShape { From = from ?? Today };
            shape?.Invoke(s);
            return new ProposeProductVersionCommand(Product.Id, s.Category, s.Borrowers, s.Channels, s.Currency, s.Min, s.Max,
                s.MinTenor, s.MaxTenor, s.Grace, s.From, s.To, s.ApprovalReference, "Per product paper", by, Name(by),
                InterestPolicy: "Core banking product 77", CollateralPolicy: "Guarantee by FAC directors");
        }

        public Task<ApplicationResult<Guid>> ProposeAsync(Guid by, DateOnly? from = null, Action<ProposalShape>? shape = null) =>
            new ProposeProductVersionHandler(Products, Config, Fineract, Roles, Audit, Clock).Handle(Proposal(by, from, shape));

        public Task<ApplicationResult> ApproveAsync(Guid id, Guid by, int? revision = null) =>
            new ApproveProductVersionHandler(Products, Config, Fineract, Roles, Switch, Audit, Clock)
                .Handle(new ApproveProductVersionCommand(id, by, Name(by), revision));

        public async Task<Guid> ApprovedVersionAsync(DateOnly? from = null, Action<ProposalShape>? shape = null)
        {
            var proposed = await ProposeAsync(Admin, from, shape);
            Assert.True(proposed.IsSuccess, proposed.Error);
            var approved = await ApproveAsync(proposed.Data, Risk);
            Assert.True(approved.IsSuccess, approved.Error);
            return proposed.Data;
        }

        public async Task<Guid> MapAsync(string programme, DateOnly? from = null, DateOnly? to = null, Guid? productId = null)
        {
            var proposed = await new ProposeProgrammeMappingHandler(Products, Config, Roles, Clock)
                .Handle(new ProposeProgrammeMappingCommand(programme, productId ?? Product.Id, from ?? Today, to, "PC/2027/01", "Programme uses it", Admin, "Admin"));
            Assert.True(proposed.IsSuccess, proposed.Error);
            var approved = await new DecideProgrammeMappingHandler(Config, Roles, Switch, Clock)
                .Handle(new DecideProgrammeMappingCommand(proposed.Data, true, null, Risk, "Risk"));
            Assert.True(approved.IsSuccess, approved.Error);
            return proposed.Data;
        }

        public ProductVersionGate Gate() =>
            new(Products, Config, Fineract, Switch, NullLogger<ProductVersionGate>.Instance);

        public Task<ProductGateResult> CheckAsync(string? programme = "RH-SHF-DRY-2026", FacilityBorrowerType borrower = FacilityBorrowerType.Fac,
            decimal amount = 51_500_000m, int? tenor = 9, DateOnly? on = null, Guid? offeredOn = null) =>
            Gate().CheckAsync(new ProductGateRequest(Product.Id, programme, borrower, amount, tenor, on ?? Today, "Booking",
                OfferedOnVersionId: offeredOn));

        public static string Name(Guid id) => id == Admin ? "Admin" : id == Admin2 ? "Admin Two" : id == Risk ? "Risk" : "Officer";

        public async Task<LoanProductVersion> VersionAsync(Guid id) =>
            await Db.LoanProductVersions.AsNoTracking().SingleAsync(v => v.Id == id);
    }

    internal sealed class ProposalShape
    {
        public ProductCategory Category { get; set; } = ProductCategory.InputFinancing;
        public List<FacilityBorrowerType> Borrowers { get; set; } = [FacilityBorrowerType.Fac];
        public List<RepaymentChannel> Channels { get; set; } = [RepaymentChannel.StandingInstruction, RepaymentChannel.GrainOffset];
        public string Currency { get; set; } = "NGN";
        public decimal Min { get; set; } = 1_000_000m;
        public decimal Max { get; set; } = 100_000_000m;
        public int MinTenor { get; set; } = 3;
        public int MaxTenor { get; set; } = 9;
        public int Grace { get; set; }
        public DateOnly From { get; set; }
        public DateOnly? To { get; set; }
        public string ApprovalReference { get; set; } = "CC/2027/014";
    }

    internal static FineractLoanProduct CbsProduct(decimal annualRate, int id = CbsId) => new(
        Id: id, Name: "RHSHF", ShortName: "RHSHF", Description: null, CurrencyCode: "NGN", CurrencySymbol: "N",
        MinPrincipal: 100_000, DefaultPrincipal: 1_000_000, MaxPrincipal: 100_000_000,
        DefaultInterestRatePerPeriod: annualRate, MinInterestRatePerPeriod: null, MaxInterestRatePerPeriod: null,
        AnnualInterestRate: annualRate, InterestRateFrequencyType: "Per year",
        DefaultNumberOfRepayments: 1, MinNumberOfRepayments: null, MaxNumberOfRepayments: null,
        RepaymentEvery: 9, RepaymentFrequencyType: "Months", AmortizationType: "Equal installments",
        InterestType: "Declining Balance", TransactionProcessingStrategyId: 1,
        StartDate: null, CloseDate: null, IsActive: true);

    // ── Slice 1: versions and maker-checker ─────────────────────────────────────────────────────

    [Fact]
    public async Task CP_01_AP_05_A_draft_version_creates_no_booking_facility_or_financial_record()
    {
        var h = new Harness();
        var proposed = await h.ProposeAsync(Admin);

        Assert.True(proposed.IsSuccess, proposed.Error);
        var v = await h.VersionAsync(proposed.Data);
        Assert.Equal(ProductVersionStatus.PendingApproval, v.Status);
        Assert.Empty(await h.Db.CreditFacilities.ToListAsync());
        Assert.Empty(await h.Db.FacilityBookingAttempts.ToListAsync());
        Assert.Empty(await h.Db.LoanFinancialEvents.ToListAsync());
        // Not in force until approved, so an offer or booking on it is refused.
        Assert.False((await h.CheckAsync()).Allowed);
    }

    [Fact]
    public async Task CP_02_SEC_04_AP_08_Activation_without_a_checker_role_is_refused()
    {
        var h = new Harness();
        var proposed = await h.ProposeAsync(Admin);

        var byOfficer = await h.ApproveAsync(proposed.Data, Officer);

        Assert.False(byOfficer.IsSuccess);
        Assert.Contains("system administrator or a risk manager", byOfficer.Error);
        Assert.Equal(ProductVersionStatus.PendingApproval, (await h.VersionAsync(proposed.Data)).Status);
        // Nor can a credit officer be the maker.
        var makerOfficer = await h.ProposeAsync(Officer);
        Assert.False(makerOfficer.IsSuccess);
    }

    [Fact]
    public async Task CP_03_SEC_05_The_maker_cannot_approve_their_own_version_even_as_system_administrator()
    {
        var h = new Harness();
        var proposed = await h.ProposeAsync(Admin);

        var self = await h.ApproveAsync(proposed.Data, Admin);

        Assert.False(self.IsSuccess);
        Assert.Contains("cannot approve it", self.Error);
        Assert.Equal(ProductVersionStatus.PendingApproval, (await h.VersionAsync(proposed.Data)).Status);
        // A second administrator, a different person, can.
        Assert.True((await h.ApproveAsync(proposed.Data, Admin2)).IsSuccess);
    }

    [Fact]
    public async Task CP_04_AC_02_An_approved_version_is_active_and_in_force_from_its_date()
    {
        var h = new Harness();
        await h.MapAsync("RH-SHF-DRY-2026");
        var id = await h.ApprovedVersionAsync();

        var v = await h.VersionAsync(id);
        Assert.Equal(ProductVersionStatus.Active, v.Status);
        Assert.Equal((byte?)1, v.ActiveMarker);
        Assert.Null(v.OpenMarker);
        Assert.Equal(Risk, v.CheckerUserId);
        var gate = await h.CheckAsync();
        Assert.True(gate.Allowed, gate.Refusal);
        Assert.Equal(id, gate.Version!.Id);
        // Before its first day it governs nothing.
        Assert.False((await h.CheckAsync(on: Today.AddDays(-1))).Allowed);
    }

    [Fact]
    public async Task FR_001_A_version_holds_every_register_field()
    {
        var h = new Harness();
        var id = await h.ApprovedVersionAsync(shape: s => s.To = Today.AddYears(1));

        var dto = (await new GetProductRegisterHandler(h.Products, h.Config, h.Switch, h.Clock).Handle(new GetProductRegisterQuery()))
            .Data!.Products.Single().Versions.Single(v => v.Id == id);
        Assert.Equal("RHSHF-DRY", dto.ProductCode);
        Assert.Equal("InputFinancing", dto.Category);
        Assert.Equal(["Fac"], dto.EligibleBorrowerTypes);
        Assert.Equal(["StandingInstruction", "GrainOffset"], dto.RepaymentChannels);
        Assert.Equal("NGN", dto.Currency);
        Assert.Equal(1_000_000m, dto.MinAmount);
        Assert.Equal(100_000_000m, dto.MaxAmount);
        Assert.Equal("Core banking product 77", dto.InterestPolicy);
        Assert.Equal("Guarantee by FAC directors", dto.CollateralPolicy);
        Assert.Equal("Active", dto.Status);
        Assert.Equal(Today, dto.EffectiveFrom);
        Assert.Equal(Today.AddYears(1), dto.EffectiveTo);
        Assert.Equal("CC/2027/014", dto.ApprovalReference);
        Assert.Equal(CbsId, dto.CbsProductId);
        Assert.Equal(64, dto.CbsTermsFingerprint.Length);
        Assert.Contains(dto.CbsTerms, t => t.Contains("9.5% a year"));
    }

    [Fact]
    public async Task CP_05_SEC_03_SEC_02_Overlapping_versions_are_refused_and_the_active_one_is_closed_the_day_before_the_next()
    {
        var h = new Harness();
        var v1 = await h.ApprovedVersionAsync();

        // Starting on the same day as the version already in force would make two govern it.
        var sameDay = await h.ProposeAsync(Admin, Today);
        Assert.False(sameDay.IsSuccess);
        Assert.Contains("must start after it", sameDay.Error);

        var v2 = await h.ApprovedVersionAsync(Today.AddDays(30));
        var first = await h.VersionAsync(v1);
        Assert.Equal(ProductVersionStatus.Superseded, first.Status);
        Assert.Equal(Today.AddDays(29), first.EffectiveTo);
        Assert.Equal(1, await h.Db.LoanProductVersions.CountAsync(v => v.Status == ProductVersionStatus.Active));

        // Exactly one version governs each day.
        var all = await h.Db.LoanProductVersions.AsNoTracking().ToListAsync();
        Assert.Equal(v1, ProductVersionRules.InForce(all, Today.AddDays(29)).Value!.Id);
        Assert.Equal(v2, ProductVersionRules.InForce(all, Today.AddDays(30)).Value!.Id);

        // A version inside the superseded one's range is refused.
        h.Clock.Day = Today.AddDays(40);
        var back = await h.ProposeAsync(Admin, Today.AddDays(35));
        Assert.False(back.IsSuccess);
    }

    [Fact]
    public async Task CP_06_Amending_interest_in_core_banking_needs_a_new_approved_version_and_the_old_one_is_kept()
    {
        var h = new Harness();
        await h.MapAsync("RH-SHF-DRY-2026");
        var v1 = await h.ApprovedVersionAsync();

        // The bank changes the rate in core banking.
        h.Cbs = CbsProduct(12m);
        var refused = await h.CheckAsync();
        Assert.False(refused.Allowed);
        Assert.Contains("Annual interest rate: 9.5 in the version, 12 in core banking", refused.Refusal);
        Assert.Single(await h.Db.ProductTermsExceptions.Where(e => e.Status == ProductTermsExceptionStatus.Open).ToListAsync());

        // The change is made a new version, approved by a second person; it carries the new terms.
        h.Clock.Day = Today.AddDays(1);
        var v2 = await h.ApprovedVersionAsync(Today.AddDays(1));

        var old = await h.VersionAsync(v1);
        Assert.Equal(ProductVersionStatus.Superseded, old.Status);
        Assert.Contains("\"AnnualInterestRate\":9.5", old.CbsTermsJson);
        Assert.Contains("\"AnnualInterestRate\":12", (await h.VersionAsync(v2)).CbsTermsJson);
        Assert.Empty(await h.Db.ProductTermsExceptions.Where(e => e.Status == ProductTermsExceptionStatus.Open).ToListAsync());
        Assert.True((await h.CheckAsync(on: Today.AddDays(1))).Allowed);
    }

    [Fact]
    public async Task CP_07_AC_09_AP_04_A_facility_keeps_its_version_and_a_booking_keeps_the_terms_it_was_offered_on()
    {
        var h = new Harness();
        await h.MapAsync("RH-SHF-DRY-2026");
        var v1 = await h.ApprovedVersionAsync();
        var origin = new CreditFacilityOrigin(FacilityTrack.Rhshf, Guid.NewGuid(), 1, "RHSHF-001-C1", "RHSHF-001", "Alliedsoft Limited",
            "fac-1", FacilityBorrowerType.Fac, "RH-SHF-DRY-2026", "2026-DRY", null, null, h.Product.Id, CbsId, "RHSHF-DRY", "NGN",
            51_500_000m, 51_500_000m, "0123456789", v1, 1);
        h.Db.CreditFacilities.Add(CreditFacility.Create(origin).Value);
        await h.Db.SaveChangesAsync();

        h.Cbs = CbsProduct(12m);
        h.Clock.Day = Today.AddDays(1);
        await h.ApprovedVersionAsync(Today.AddDays(1));

        var facility = await h.Db.CreditFacilities.AsNoTracking().SingleAsync();
        Assert.Equal(v1, facility.ProductVersionId);
        Assert.Equal(1, facility.ProductVersionNumber);
        Assert.Equal(51_500_000m, facility.ApprovedAmount);

        // An offer made on version 1 cannot be booked on version 2's different terms.
        var booking = await h.CheckAsync(on: Today.AddDays(1), offeredOn: v1);
        Assert.False(booking.Allowed);
        Assert.Contains("Issue a corrected offer", booking.Refusal);
    }

    [Fact]
    public async Task CP_17_An_invalid_repayment_channel_is_refused()
    {
        var h = new Harness();
        var unknown = await h.ProposeAsync(Admin, shape: s => s.Channels = [RepaymentChannel.Unknown]);
        var none = await h.ProposeAsync(Admin, shape: s => s.Channels = []);
        var undefined = await h.ProposeAsync(Admin, shape: s => s.Channels = [(RepaymentChannel)99]);

        Assert.False(unknown.IsSuccess);
        Assert.Contains("is not a repayment channel", unknown.Error);
        Assert.False(none.IsSuccess);
        Assert.False(undefined.IsSuccess);
        Assert.Empty(await h.Db.LoanProductVersions.ToListAsync());
    }

    [Fact]
    public async Task CP_18_An_invalid_tenor_and_grace_combination_is_refused()
    {
        var h = new Harness();
        var graceTooLong = await h.ProposeAsync(Admin, shape: s => s.Grace = 3);
        var tenorBackwards = await h.ProposeAsync(Admin, shape: s => { s.MinTenor = 9; s.MaxTenor = 3; });
        var outsideCoreBanking = await h.ProposeAsync(Admin, shape: s => { s.MinTenor = 1; s.MaxTenor = 6; });
        var negativeGrace = await h.ProposeAsync(Admin, shape: s => s.Grace = -1);

        Assert.Contains("leaves no time to repay", graceTooLong.Error);
        Assert.False(tenorBackwards.IsSuccess);
        Assert.Contains("core banking product books 9 months", outsideCoreBanking.Error);
        Assert.False(negativeGrace.IsSuccess);
        Assert.True((await h.ProposeAsync(Admin, shape: s => s.Grace = 2)).IsSuccess);
    }

    [Fact]
    public async Task CP_19_A_repeated_approval_has_no_second_effect()
    {
        var h = new Harness();
        var proposed = await h.ProposeAsync(Admin);
        Assert.True((await h.ApproveAsync(proposed.Data, Risk)).IsSuccess);

        var again = await h.ApproveAsync(proposed.Data, Admin2);

        Assert.False(again.IsSuccess);
        Assert.Contains("already been approved", again.Error);
        var v = await h.VersionAsync(proposed.Data);
        Assert.Equal(Risk, v.CheckerUserId);
        Assert.Equal(1, await h.Db.ProductConfigurationChanges.CountAsync(c => c.Action == ProductConfigurationChangeAction.VersionApproved));
    }

    [Fact]
    public async Task SEC_08_A_stale_approval_is_refused()
    {
        var h = new Harness();
        var proposed = await h.ProposeAsync(Admin);
        var revision = (await h.VersionAsync(proposed.Data)).Revision;

        // Core banking moved after the draft read it.
        h.Cbs = CbsProduct(11m);
        var moved = await h.ApproveAsync(proposed.Data, Risk);
        Assert.False(moved.IsSuccess);
        Assert.Contains("has changed since this version was drafted", moved.Error);

        // The checker's page is out of date.
        h.Cbs = CbsProduct(9.5m);
        var outOfDate = await h.ApproveAsync(proposed.Data, Risk, revision - 1);
        Assert.False(outOfDate.IsSuccess);
        Assert.Contains("changed since you opened it", outOfDate.Error);

        // The start date has passed while it waited.
        h.Clock.Day = Today.AddDays(1);
        var late = await h.ApproveAsync(proposed.Data, Risk);
        Assert.False(late.IsSuccess);
        Assert.Contains("which has passed", late.Error);
    }

    [Fact]
    public async Task SEC_09_A_second_change_while_one_is_open_is_refused()
    {
        var h = new Harness();
        Assert.True((await h.ProposeAsync(Admin)).IsSuccess);

        var second = await h.ProposeAsync(Admin2, Today.AddDays(5));

        Assert.False(second.IsSuccess);
        Assert.Contains("already waiting", second.Error);
        Assert.Single(await h.Db.LoanProductVersions.ToListAsync());
    }

    [Fact]
    public async Task SEC_09_CP_15_Two_checkers_approving_the_same_version_at_once_apply_it_once()
    {
        var name = "Products_" + Guid.NewGuid();
        var h = new Harness(name);
        var proposed = await h.ProposeAsync(Admin);

        // Both read the version before either saves.
        var a = new Harness(name);
        var b = new Harness(name);
        var va = await a.Config.GetVersionAsync(proposed.Data);
        var vb = await b.Config.GetVersionAsync(proposed.Data);
        Assert.True(va!.Approve(Risk, "Risk", [Domain.Constants.Roles.RiskManager], Today).IsSuccess);
        Assert.True(vb!.Approve(Admin2, "Admin Two", [Domain.Constants.Roles.SystemAdmin], Today).IsSuccess);

        var first = await a.Config.TrySaveAsync();
        var second = await b.Config.TrySaveAsync();

        Assert.True(first);
        Assert.False(second);
        var stored = await new Harness(name).VersionAsync(proposed.Data);
        Assert.Equal(Risk, stored.CheckerUserId);
    }

    [Fact]
    public async Task SEC_10_AP_09_No_version_may_start_in_the_past_and_an_approved_version_cannot_be_edited()
    {
        var h = new Harness();
        var backdated = await h.ProposeAsync(Admin, Today.AddDays(-1));
        Assert.False(backdated.IsSuccess);
        Assert.Contains("passed", backdated.Error);

        // Nothing outside the class can write a version's terms.
        var writable = typeof(LoanProductVersion).GetProperties()
            .Where(p => p.SetMethod is { IsPublic: true } || p.SetMethod is { IsAssembly: true }).Select(p => p.Name).ToList();
        Assert.Empty(writable);
    }

    // ── Slice 2: borrower types and programmes ───────────────────────────────────────────────────

    [Fact]
    public async Task CP_08_A_FAC_is_eligible_only_for_a_product_version_that_lends_to_FACs()
    {
        var h = new Harness();
        await h.MapAsync("RH-SHF-DRY-2026");
        await h.ApprovedVersionAsync(shape: s => s.Borrowers = [FacilityBorrowerType.CooperativeMember]);

        var fac = await h.CheckAsync(borrower: FacilityBorrowerType.Fac);
        var member = await h.CheckAsync(borrower: FacilityBorrowerType.CooperativeMember);

        Assert.False(fac.Allowed);
        Assert.Contains("does not lend to borrower type Fac", fac.Refusal);
        Assert.True(member.Allowed, member.Refusal);
    }

    [Fact]
    public async Task AP_03_CP_11_One_product_serves_two_programmes_by_mapping_without_creating_any_liability()
    {
        var h = new Harness();
        await h.ApprovedVersionAsync(shape: s => s.Borrowers = [FacilityBorrowerType.Fac, FacilityBorrowerType.CooperativeMember]);
        await h.MapAsync("RH-SHF-DRY-2026");
        await h.MapAsync("CPF");

        Assert.True((await h.CheckAsync("RH-SHF-DRY-2026")).Allowed);
        Assert.True((await h.CheckAsync("CPF", FacilityBorrowerType.CooperativeMember)).Allowed);
        var unmapped = await h.CheckAsync("NAPEIFP");
        Assert.False(unmapped.Allowed);
        Assert.Contains("is not approved to use product", unmapped.Refusal);
        // Mapping a person's programmes is configuration only: nothing is owed by anyone.
        Assert.Empty(await h.Db.CreditFacilities.ToListAsync());
    }

    [Fact]
    public async Task Programme_mappings_need_a_second_person_and_cannot_overlap_and_end_on_an_approved_date()
    {
        var h = new Harness();
        var proposed = await new ProposeProgrammeMappingHandler(h.Products, h.Config, h.Roles, h.Clock)
            .Handle(new ProposeProgrammeMappingCommand("namp", h.Product.Id, Today, null, "PC/1", "Pilot", Admin, "Admin"));
        Assert.True(proposed.IsSuccess, proposed.Error);
        var decide = new DecideProgrammeMappingHandler(h.Config, h.Roles, h.Switch, h.Clock);

        Assert.False((await decide.Handle(new DecideProgrammeMappingCommand(proposed.Data, true, null, Admin, "Admin"))).IsSuccess);
        Assert.True((await decide.Handle(new DecideProgrammeMappingCommand(proposed.Data, true, null, Risk, "Risk"))).IsSuccess);
        var overlap = await new ProposeProgrammeMappingHandler(h.Products, h.Config, h.Roles, h.Clock)
            .Handle(new ProposeProgrammeMappingCommand("NAMP", h.Product.Id, Today.AddDays(3), null, "PC/2", "Again", Admin, "Admin"));
        Assert.False(overlap.IsSuccess);

        var end = await new RequestProgrammeMappingEndHandler(h.Config, h.Roles, h.Clock)
            .Handle(new RequestProgrammeMappingEndCommand(proposed.Data, Today.AddDays(10), "Pilot over", Risk, "Risk"));
        Assert.True(end.IsSuccess, end.Error);
        Assert.False((await decide.Handle(new DecideProgrammeMappingCommand(proposed.Data, true, null, Risk, "Risk"))).IsSuccess);
        Assert.True((await decide.Handle(new DecideProgrammeMappingCommand(proposed.Data, true, null, Admin2, "Admin Two"))).IsSuccess);

        var mapping = await h.Db.ProgrammeProductMappings.AsNoTracking().SingleAsync();
        Assert.Equal("NAMP", mapping.ProgrammeCode);
        Assert.Equal(ProgrammeProductMappingStatus.Ended, mapping.Status);
        Assert.Equal(Today.AddDays(10), mapping.EffectiveTo);
        Assert.True(mapping.CoversDate(Today.AddDays(10)));
        Assert.False(mapping.CoversDate(Today.AddDays(11)));
    }

    [Fact]
    public async Task AP_07_Amount_and_tenor_outside_the_version_are_refused()
    {
        var h = new Harness();
        await h.MapAsync("RH-SHF-DRY-2026");
        await h.ApprovedVersionAsync(shape: s => { s.Max = 50_000_000m; s.MinTenor = 9; });

        Assert.Contains("is outside version 1", (await h.CheckAsync(amount: 51_500_000m)).Refusal);
        Assert.Contains("A tenor of 6 months is outside", (await h.CheckAsync(amount: 40_000_000m, tenor: 6)).Refusal);
        Assert.True((await h.CheckAsync(amount: 40_000_000m, tenor: 9)).Allowed);
    }

    // ── Retirement ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CP_16_A_retired_product_takes_no_new_offers_or_bookings_and_its_facilities_are_untouched()
    {
        var h = new Harness();
        await h.MapAsync("RH-SHF-DRY-2026");
        var v1 = await h.ApprovedVersionAsync();
        var origin = new CreditFacilityOrigin(FacilityTrack.Rhshf, Guid.NewGuid(), 1, "RHSHF-002-C1", "RHSHF-002", "Kano Agro FAC",
            "fac-2", FacilityBorrowerType.Fac, "RH-SHF-DRY-2026", "2026-DRY", null, null, h.Product.Id, CbsId, "RHSHF-DRY", "NGN",
            20_000_000m, 20_000_000m, "0123456780", v1, 1);
        var facility = CreditFacility.Create(origin).Value;
        h.Db.CreditFacilities.Add(facility);
        await h.Db.SaveChangesAsync();
        var before = (facility.Status, facility.ApprovedAmount, facility.ProductVersionId, facility.Version);

        var request = await new RequestProductRetirementHandler(h.Config, h.Roles, h.Clock)
            .Handle(new RequestProductRetirementCommand(h.Product.Id, Today.AddDays(5), "Season over", Admin, "Admin"));
        Assert.True(request.IsSuccess, request.Error);
        var decide = new DecideProductRetirementHandler(h.Config, h.Roles, h.Switch, h.Audit, h.Clock);
        Assert.False((await decide.Handle(new DecideProductRetirementCommand(h.Product.Id, true, null, Admin, "Admin"))).IsSuccess);
        Assert.True((await decide.Handle(new DecideProductRetirementCommand(h.Product.Id, true, null, Risk, "Risk"))).IsSuccess);

        var retired = await h.CheckAsync(on: Today.AddDays(5));
        Assert.False(retired.Allowed);
        Assert.Contains("was retired from", retired.Refusal);
        Assert.Contains("loans already booked on it are not affected", retired.Refusal);
        Assert.True((await h.CheckAsync(on: Today.AddDays(4))).Allowed);

        var after = await h.Db.CreditFacilities.AsNoTracking().SingleAsync();
        Assert.Equal(before, (after.Status, after.ApprovedAmount, after.ProductVersionId, after.Version));
        // The product itself is left as it was: servicing and every screen that reads it carry on.
        Assert.Equal(ProductStatus.Active, (await h.Db.LoanProducts.AsNoTracking().SingleAsync()).Status);
    }

    // ── History, switch and access ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task CP_23_The_configuration_history_is_complete_and_in_order()
    {
        var h = new Harness();
        await h.MapAsync("RH-SHF-DRY-2026");
        var rejected = await h.ProposeAsync(Admin);
        await new RejectProductVersionHandler(h.Config, h.Roles).Handle(new RejectProductVersionCommand(rejected.Data, Risk, "Risk", "Wrong reference"));
        await h.ApprovedVersionAsync();
        h.Cbs = CbsProduct(12m);
        await h.CheckAsync();
        h.Clock.Day = Today.AddDays(1);
        await h.ApprovedVersionAsync(Today.AddDays(1));

        var history = await h.Db.ProductConfigurationChanges.AsNoTracking().OrderBy(c => c.OccurredAt).ToListAsync();
        Assert.Equal(
            [
                ProductConfigurationChangeAction.MappingProposed, ProductConfigurationChangeAction.MappingApproved,
                ProductConfigurationChangeAction.VersionDrafted, ProductConfigurationChangeAction.VersionSubmitted,
                ProductConfigurationChangeAction.VersionRejected,
                ProductConfigurationChangeAction.VersionDrafted, ProductConfigurationChangeAction.VersionSubmitted,
                ProductConfigurationChangeAction.VersionApproved,
                ProductConfigurationChangeAction.CoreBankingDifferenceFound,
                ProductConfigurationChangeAction.VersionDrafted, ProductConfigurationChangeAction.VersionSubmitted,
                ProductConfigurationChangeAction.VersionApproved, ProductConfigurationChangeAction.VersionSuperseded,
                ProductConfigurationChangeAction.CoreBankingDifferenceCleared,
            ],
            history.Select(c => c.Action).ToList());
        Assert.All(history, c => Assert.False(string.IsNullOrWhiteSpace(c.ActorName)));
        Assert.Equal("Risk", history.Single(c => c.Action == ProductConfigurationChangeAction.VersionRejected).ActorName);
        // The history has no update path: nothing outside the class can change a line.
        Assert.DoesNotContain(typeof(ProductConfigurationChange).GetProperties(), p => p.SetMethod is { IsPublic: true });
        Assert.NotEmpty(await h.Db.AuditLogs.Where(a => a.EntityType == nameof(LoanProductVersion)).ToListAsync());
    }

    [Fact]
    public async Task CP_25_With_the_switch_off_nothing_is_activated_and_offers_and_bookings_are_not_checked()
    {
        var h = new Harness();
        h.Switch.Versioning = false;
        var proposed = await h.ProposeAsync(Admin);
        var mapping = await new ProposeProgrammeMappingHandler(h.Products, h.Config, h.Roles, h.Clock)
            .Handle(new ProposeProgrammeMappingCommand("NAMP", h.Product.Id, Today, null, "PC/1", "Pilot", Admin, "Admin"));

        var approve = await h.ApproveAsync(proposed.Data, Risk);
        var approveMapping = await new DecideProgrammeMappingHandler(h.Config, h.Roles, h.Switch, h.Clock)
            .Handle(new DecideProgrammeMappingCommand(mapping.Data, true, null, Risk, "Risk"));
        var reads = h.CbsReads;
        var gate = await h.CheckAsync();

        Assert.False(approve.IsSuccess);
        Assert.Contains("Product versioning is off", approve.Error);
        Assert.False(approveMapping.IsSuccess);
        Assert.Equal(ProductVersionStatus.PendingApproval, (await h.VersionAsync(proposed.Data)).Status);
        Assert.False(gate.Applies);
        Assert.True(gate.Allowed);
        Assert.Equal(reads, h.CbsReads);
    }

    [Fact]
    public async Task CP_25_The_switch_is_registered_off_and_can_be_scoped_to_one_product()
    {
        await using var db = Harness.NewContext("Products_" + Guid.NewGuid());
        await ServicingControlsSeeder.SeedAsync(db, NullLogger.Instance);

        var sw = await db.FinancialSwitches.SingleAsync(s => s.Name == FinancialSwitchNames.ProductVersioningEnabled);
        Assert.False(sw.IsOn);
        Assert.False(FinancialSwitchNames.IsEnvironmentWide(FinancialSwitchNames.ProductVersioningEnabled));
        Assert.Equal(FinancialSwitchNames.Groups.ProductConfiguration, FinancialSwitchNames.Find(FinancialSwitchNames.ProductVersioningEnabled)!.Group);
    }

    [Fact]
    public async Task Direct_edits_and_activation_of_a_versioned_product_are_refused_and_allowed_while_off()
    {
        var h = new Harness();
        var update = new Application.ProductCatalog.Commands.UpdateLoanProductCommand(h.Product.Id, "Renamed", "d", LoanProductType.Rhshf,
            100_000, 100_000_000, "NGN", 3, 9, 15m, CbsId);
        var uow = new Mock<IUnitOfWork>().Object;

        var refused = await new Application.ProductCatalog.Commands.UpdateLoanProductHandler(h.Products, uow, h.Switch).Handle(update);
        var activate = await new Application.ProductCatalog.Commands.ActivateLoanProductHandler(h.Products, uow, h.Switch)
            .Handle(new Application.ProductCatalog.Commands.ActivateLoanProductCommand(h.Product.Id));
        h.Switch.Versioning = false;
        var allowed = await new Application.ProductCatalog.Commands.UpdateLoanProductHandler(h.Products, uow, h.Switch).Handle(update);

        Assert.False(refused.IsSuccess);
        Assert.Contains("under version control", refused.Error);
        Assert.False(activate.IsSuccess);
        Assert.True(allowed.IsSuccess, allowed.Error);
    }

    [Fact]
    public async Task CP_14_Staff_without_a_product_role_cannot_propose_approve_map_or_retire()
    {
        var h = new Harness();
        var id = await h.ApprovedVersionAsync();

        var propose = await h.ProposeAsync(Officer, Today.AddDays(2));
        var map = await new ProposeProgrammeMappingHandler(h.Products, h.Config, h.Roles, h.Clock)
            .Handle(new ProposeProgrammeMappingCommand("NAMP", h.Product.Id, Today, null, "PC/1", "x", Officer, "Officer"));
        var retire = await new RequestProductRetirementHandler(h.Config, h.Roles, h.Clock)
            .Handle(new RequestProductRetirementCommand(h.Product.Id, Today.AddDays(1), "x", Officer, "Officer"));

        Assert.False(propose.IsSuccess);
        Assert.False(map.IsSuccess);
        Assert.False(retire.IsSuccess);
        Assert.Equal(ProductVersionStatus.Active, (await h.VersionAsync(id)).Status);
    }

    [Fact]
    public void SEC_11_AC_05_The_product_configuration_carries_no_borrower_identity_and_no_programme_specific_fields()
    {
        // Whole PascalCase words, so "VersioningOn" is not read as holding a NIN.
        static IEnumerable<string> Words(string name) => System.Text.RegularExpressions.Regex.Matches(name, "[A-Z][a-z0-9]*").Select(m => m.Value);
        string[] identity = ["Bvn", "Nin", "AccountNumber", "BorrowerPartyName", "BorrowerPartyId", "FacId", "Phone", "Email", "CompanyName"];
        string[] programmeSpecific = ["Rhshf", "Eop", "Namp", "Cpf", "Napeifp", "Gmp"];
        var types = new[]
        {
            typeof(LoanProductVersion), typeof(ProgrammeProductMapping), typeof(ProductConfigurationChange), typeof(ProductTermsException),
            typeof(ProductVersionDto), typeof(ProgrammeMappingDto), typeof(ProductRegisterEntryDto), typeof(ProductConfigurationChangeDto),
        };
        foreach (var t in types)
            foreach (var p in t.GetProperties())
            {
                Assert.DoesNotContain(identity, i => i.Length <= 3 ? Words(p.Name).Contains(i) : p.Name.Contains(i, StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(programmeSpecific, i => p.Name.Contains(i, StringComparison.OrdinalIgnoreCase));
            }
    }

    [Fact]
    public void SEC_01_SEC_02_SEC_09_The_database_holds_one_code_one_active_version_and_one_open_change_per_product()
    {
        using var db = Harness.NewContext("Model_" + Guid.NewGuid());
        var product = db.Model.FindEntityType(typeof(LoanProduct))!;
        Assert.Contains(product.GetIndexes(), i => i.IsUnique && i.Properties.Single().Name == nameof(LoanProduct.Code));

        var version = db.Model.FindEntityType(typeof(LoanProductVersion))!;
        bool Unique(params string[] names) => version.GetIndexes().Any(i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(names));
        Assert.True(Unique(nameof(LoanProductVersion.LoanProductId), nameof(LoanProductVersion.VersionNumber)));
        Assert.True(Unique(nameof(LoanProductVersion.LoanProductId), nameof(LoanProductVersion.ActiveMarker)));
        Assert.True(Unique(nameof(LoanProductVersion.LoanProductId), nameof(LoanProductVersion.OpenMarker)));
        Assert.True(version.FindProperty(nameof(LoanProductVersion.Revision))!.IsConcurrencyToken);

        var mapping = db.Model.FindEntityType(typeof(ProgrammeProductMapping))!;
        Assert.Contains(mapping.GetIndexes(), i => i.IsUnique && i.Properties.Any(p => p.Name == nameof(ProgrammeProductMapping.OpenMarker)));
    }

    [Fact]
    public async Task A_core_banking_difference_is_counted_once_per_set_of_terms_and_cleared_when_core_banking_is_put_back()
    {
        var h = new Harness();
        await h.ApprovedVersionAsync();
        var check = new CheckProductTermsHandler(h.Config, h.Fineract, NullLogger<CheckProductTermsHandler>.Instance, h.Clock);

        h.Cbs = CbsProduct(12m);
        var first = (await check.Handle(new CheckProductTermsCommand())).Data!;
        await check.Handle(new CheckProductTermsCommand());
        var open = await h.Db.ProductTermsExceptions.AsNoTracking().SingleAsync();
        Assert.Equal(1, first.Different);
        Assert.Equal(2, open.Occurrences);

        h.Cbs = CbsProduct(9.5m);
        var back = (await check.Handle(new CheckProductTermsCommand())).Data!;
        Assert.Equal(1, back.Matching);
        Assert.Equal(ProductTermsExceptionStatus.Cleared, (await h.Db.ProductTermsExceptions.AsNoTracking().SingleAsync()).Status);

        // Seen again after clearing: a new exception, not a reopened one.
        h.Cbs = CbsProduct(12m);
        await check.Handle(new CheckProductTermsCommand());
        Assert.Equal(2, await h.Db.ProductTermsExceptions.CountAsync());
    }

    [Fact]
    public async Task A_product_pointed_at_another_core_banking_product_needs_a_new_version()
    {
        var h = new Harness();
        await h.MapAsync("RH-SHF-DRY-2026");
        await h.ApprovedVersionAsync();
        var p = await h.Db.LoanProducts.SingleAsync();
        p.Update(p.Name, p.Description, p.MinAmount, p.MaxAmount, p.MinTenorMonths, p.MaxTenorMonths, p.BaseInterestRate, 88);
        await h.Db.SaveChangesAsync();

        var gate = await h.CheckAsync();

        Assert.False(gate.Allowed);
        Assert.Contains("now points at core banking product 88", gate.Refusal);
    }
}
