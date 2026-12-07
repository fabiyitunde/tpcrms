using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;

namespace CRMS.Domain.Tests.Aggregates.ProductCatalog;

/// <summary>CRMS-LR-002 (CRMSQA#6): the product version, its rules and the core banking terms it records.</summary>
public class LoanProductVersionTests
{
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();
    private static readonly DateOnly Today = new(2027, 1, 10);
    private static readonly string[] AdminRoles = [Roles.SystemAdmin];
    private static readonly string[] RiskRoles = [Roles.RiskManager];

    private static LoanProduct Product() => LoanProduct.Create("RHSHF-DRY", "RH-SHF", "d", LoanProductType.Rhshf,
        Money.Create(100_000), Money.Create(100_000_000), 3, 9, 9.5m, 77).Value;

    private static FineractLoanProduct Cbs(decimal rate = 9.5m, IReadOnlyList<FineractLoanProductCharge>? charges = null) => new(
        77, "RHSHF", "RHSHF", null, "NGN", "N", 100_000, 1_000_000, 100_000_000, rate, null, null, rate, "Per year",
        1, null, null, 9, "Months", "Equal installments", "Declining Balance", 1, null, null, true, charges);

    private static ProductVersionTerms Terms(DateOnly? from = null, int grace = 0) => new(
        ProductCategory.InputFinancing, [FacilityBorrowerType.Fac], [RepaymentChannel.StandingInstruction],
        "NGN", 1_000_000m, 100_000_000m, 3, 9, grace, from ?? Today, null, "CC/2027/014");

    private static LoanProductVersion Draft(int number = 1, DateOnly? from = null, int? basedOn = null) =>
        LoanProductVersion.Draft(Product(), number, basedOn, Terms(from), ProductTermsSnapshot.From(Cbs()), DateTime.UtcNow,
            "Per paper", Maker, "Maker", AdminRoles, Today).Value;

    private static LoanProductVersion Approved(int number = 1, DateOnly? from = null)
    {
        var v = Draft(number, from);
        Assert.True(v.Submit(Maker).IsSuccess);
        Assert.True(v.Approve(Checker, "Checker", RiskRoles, Today).IsSuccess);
        return v;
    }

    [Fact]
    public void CP_02_CP_03_CP_04_A_version_activates_only_on_a_different_persons_approval_with_a_checker_role()
    {
        var v = Draft();
        Assert.False(v.Approve(Checker, "Checker", RiskRoles, Today).IsSuccess); // not yet submitted
        Assert.True(v.Submit(Maker).IsSuccess);
        Assert.False(v.Approve(Maker, "Maker", AdminRoles, Today).IsSuccess);
        Assert.False(v.Approve(Checker, "Officer", [Roles.CreditOfficer], Today).IsSuccess);
        Assert.False(v.Approve(Guid.Empty, "Nobody", AdminRoles, Today).IsSuccess);

        Assert.True(v.Approve(Checker, "Checker", RiskRoles, Today).IsSuccess);
        Assert.Equal(ProductVersionStatus.Active, v.Status);
        Assert.True(v.CoversDate(Today));
        Assert.False(v.CoversDate(Today.AddDays(-1)));
    }

    [Fact]
    public void CP_05_SEC_03_Overlap_rules_close_the_active_version_and_refuse_any_other_overlap()
    {
        var v1 = Approved(1);
        Assert.True(ProductVersionRules.CheckOverlap(Today.AddDays(1), null, [v1], Today).IsSuccess);
        Assert.False(ProductVersionRules.CheckOverlap(Today, null, [v1], Today).IsSuccess);

        Assert.True(v1.Supersede(2, Today.AddDays(30)).IsSuccess);
        Assert.Equal(Today.AddDays(29), v1.EffectiveTo);
        var v2 = Approved(2, Today.AddDays(30));
        Assert.False(ProductVersionRules.CheckOverlap(Today.AddDays(10), Today.AddDays(20), [v1, v2], Today).IsSuccess);

        // A future version not yet started may be replaced from the same day; the one it replaces then covers no day.
        var future = Approved(3, Today.AddDays(60));
        Assert.True(ProductVersionRules.CheckOverlap(Today.AddDays(60), null, [future], Today).IsSuccess);
        future.Supersede(4, Today.AddDays(60));
        Assert.False(future.CoversDate(Today.AddDays(60)));
    }

    [Fact]
    public void SEC_02_Two_versions_claiming_one_day_are_reported_never_resolved_by_picking_one()
    {
        var a = Approved(1);
        var b = Approved(2);
        var result = ProductVersionRules.InForce([a, b], Today);
        Assert.True(result.IsFailure);
        Assert.Contains("both claim", result.Error);
    }

    [Theory]
    [InlineData(3, 3, 9, "leaves no time to repay")]
    [InlineData(-1, 3, 9, "cannot be negative")]
    [InlineData(0, 9, 3, "cannot be less than the minimum tenor")]
    [InlineData(0, 0, 9, "at least one month")]
    [InlineData(0, 1, 6, "core banking product books 9 months")]
    public void CP_18_Tenor_and_grace_must_make_a_loan_that_can_be_repaid(int grace, int minTenor, int maxTenor, string expected)
    {
        var terms = Terms(grace: grace) with { MinTenorMonths = minTenor, MaxTenorMonths = maxTenor };
        var result = ProductVersionRules.ValidateTerms(terms, ProductTermsSnapshot.From(Cbs()), Today);
        Assert.True(result.IsFailure);
        Assert.Contains(expected, result.Error);
    }

    [Theory]
    [InlineData(RepaymentChannel.Unknown)]
    [InlineData((RepaymentChannel)42)]
    public void CP_17_A_channel_the_bank_cannot_collect_through_is_refused(RepaymentChannel channel)
    {
        var terms = Terms() with { RepaymentChannels = [RepaymentChannel.Teller, channel] };
        Assert.True(ProductVersionRules.ValidateTerms(terms, ProductTermsSnapshot.From(Cbs()), Today).IsFailure);
    }

    [Fact]
    public void FR_001_Approval_reference_borrower_types_currency_and_limits_are_required_and_must_fit_core_banking()
    {
        var cbs = ProductTermsSnapshot.From(Cbs());
        Assert.Contains("approval reference", ProductVersionRules.ValidateTerms(Terms() with { ApprovalReference = " " }, cbs, Today).Error);
        Assert.Contains("borrower type", ProductVersionRules.ValidateTerms(Terms() with { EligibleBorrowerTypes = [] }, cbs, Today).Error);
        Assert.Contains("currency", ProductVersionRules.ValidateTerms(Terms() with { Currency = "USD" }, cbs, Today).Error);
        Assert.Contains("within what the core banking product books",
            ProductVersionRules.ValidateTerms(Terms() with { MaxAmount = 200_000_000m }, cbs, Today).Error);
        Assert.Contains("passed", ProductVersionRules.ValidateTerms(Terms(Today.AddDays(-1)), cbs, Today).Error);
        Assert.Contains("closed", ProductVersionRules.ValidateTerms(Terms(), ProductTermsSnapshot.From(Cbs() with { IsActive = false }), Today).Error);
    }

    [Fact]
    public void The_fingerprint_is_stable_ignores_names_and_scale_and_changes_with_any_financial_term()
    {
        var a = ProductTermsSnapshot.From(Cbs(9.5m));
        var b = ProductTermsSnapshot.From(Cbs(9.50m) with { Name = "Renamed", Description = "new words" });
        Assert.Equal(a.Fingerprint(), b.Fingerprint());
        Assert.Equal(a.Fingerprint(), ProductTermsSnapshot.FromJson(a.ToJson())!.Fingerprint());

        var fee = ProductTermsSnapshot.From(Cbs(9.5m, [new FineractLoanProductCharge(5, "Insurance", 1m, "% Approved Amount", "Disbursement", "NGN", 1)]));
        Assert.NotEqual(a.Fingerprint(), fee.Fingerprint());
        Assert.Contains(ProductTermsSnapshot.Differences(a, fee), d => d.StartsWith("Charges:"));
        Assert.Equal(["Annual interest rate: 9.5 in the version, 12 in core banking", "Interest rate per period: 9.5 in the version, 12 in core banking"],
            ProductTermsSnapshot.Differences(a, ProductTermsSnapshot.From(Cbs(12m))));
    }

    [Fact]
    public void CP_16_Retirement_needs_a_second_person_and_closes_the_version_the_day_before()
    {
        var v = Approved();
        Assert.False(v.RequestRetirement(Today.AddDays(-1), "x", Maker, "Maker", AdminRoles, Today).IsSuccess);
        Assert.True(v.RequestRetirement(Today.AddDays(5), "Season over", Maker, "Maker", AdminRoles, Today).IsSuccess);
        Assert.False(v.ApproveRetirement(Maker, "Maker", AdminRoles, Today).IsSuccess);
        Assert.True(v.ApproveRetirement(Checker, "Checker", RiskRoles, Today).IsSuccess);

        Assert.Equal(ProductVersionStatus.Retired, v.Status);
        Assert.Equal(Today.AddDays(5), v.RetiredFrom);
        Assert.True(v.CoversDate(Today.AddDays(4)));
        Assert.False(v.CoversDate(Today.AddDays(5)));
        Assert.Null(v.ActiveMarker);
    }

    [Fact]
    public void Mappings_need_a_second_person_and_end_only_on_approval()
    {
        var m = ProgrammeProductMapping.Propose(" rh-shf-dry ", Product(), Today, null, "PC/1", "Pilot", Maker, "Maker", AdminRoles, Today).Value;
        Assert.Equal("RH-SHF-DRY", m.ProgrammeCode);
        Assert.False(m.CoversDate(Today));
        Assert.False(m.Approve(Maker, "Maker", AdminRoles, Today).IsSuccess);
        Assert.True(m.Approve(Checker, "Checker", RiskRoles, Today).IsSuccess);
        Assert.True(m.CoversDate(Today));

        Assert.True(m.RequestEnd(Today.AddDays(3), "Done", Checker, "Checker", RiskRoles, Today).IsSuccess);
        Assert.False(m.Approve(Checker, "Checker", RiskRoles, Today).IsSuccess);
        Assert.True(m.Approve(Maker, "Maker", AdminRoles, Today).IsSuccess);
        Assert.Equal(ProgrammeProductMappingStatus.Ended, m.Status);
        Assert.False(m.CoversDate(Today.AddDays(4)));
    }

    [Fact]
    public void AP_02_A_facility_without_its_legal_borrower_is_refused()
    {
        var origin = new CreditFacilityOrigin(FacilityTrack.Rhshf, Guid.NewGuid(), 1, "R-C1", "R", "  ", null, FacilityBorrowerType.Fac,
            null, null, null, null, null, null, null, "NGN", 1_000m, 1_000m, null);
        var result = CreditFacility.Create(origin);
        Assert.True(result.IsFailure);
        Assert.Contains("legal borrower", result.Error);
    }

    [Fact]
    public void AC_03_Cooperative_is_a_borrower_type_and_the_portal_calls_it_COOPERATIVE()
    {
        Assert.True(Enum.IsDefined(FacilityBorrowerType.Cooperative));
        // Existing members keep their names: enums are stored by name.
        Assert.Equal(["Fac", "Corporate", "Individual", "CooperativeMember", "Esp", "Cooperative"], Enum.GetNames<FacilityBorrowerType>());
    }
}
