using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Common;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>
/// The Credit Officer's recommended loan: the portal's EOPs with fewer farmers, less per farmer, or
/// lines and EOPs left out. Figures are the portal's worked example (one EOP, ten farmers) plus a
/// service priced for the whole EOP.
/// </summary>
public class RhshfLoanRecommendationTests
{
    private static readonly Guid EopKey = Guid.NewGuid();
    private static readonly Guid Npk = Guid.NewGuid();
    private static readonly Guid Seeds = Guid.NewGuid();
    private static readonly Guid Extension = Guid.NewGuid();

    // Per-farmer inputs 44,220,000; insurance 4% and working capital 5% of them; tech fee 4,000 a farmer.
    private static RhshfBasisEop Eop(Guid? key = null, string name = "EOP-1 · Maize") => new(
        key ?? EopKey, name, 10,
        [
            new RhshfBasisLine(Npk, "NPK 20:10:10", "Example Supplier Ltd", true, 10m, "Kg", 112_000m, 0m, true),
            new RhshfBasisLine(Guid.NewGuid(), "Urea", "Example Supplier Ltd", true, 10m, "Kg", 108_000m, 0m, true),
            new RhshfBasisLine(Guid.NewGuid(), "Herbicide", null, true, 4m, "Litre", 3_200_000m, 0m, true),
            new RhshfBasisLine(Guid.NewGuid(), "Pesticide", null, true, 2m, "Litre", 800_000m, 0m, true),
            new RhshfBasisLine(Seeds, "Maize seed", null, true, 25m, "Kg", 40_000_000m, 0m, true),
            new RhshfBasisLine(Extension, "Extension services", "Agro Extension Ltd", false, null, null, 500_000m, 0m, true),
        ],
        [
            new RhshfBasisCharge(RhshfBasisCharge.Insurance, "Insurance", 1_768_800m, true),
            new RhshfBasisCharge(RhshfBasisCharge.WorkingCapital, "Working capital", 2_211_000m, true),
            new RhshfBasisCharge(RhshfBasisCharge.TechServicesFee, "Technology services fee", 40_000m, true),
        ],
        0m);

    private const decimal EopLoan = 44_220_000m + 500_000m + 1_768_800m + 2_211_000m + 40_000m;

    private static RhshfRecommendationBasis Basis(params RhshfBasisEop[] eops) =>
        new(eops.Length == 0 ? EopLoan : EopLoan * eops.Length, eops.Length == 0 ? [Eop()] : eops, IsItemised: true);

    private static RhshfRecommendationAdjustments Farmers(int farmers, string? reason = "Two farmers failed the field visit") =>
        new([new RhshfEopAdjustment(EopKey, farmers, false, reason)], []);

    private static RhshfRecommendationBreakdown Ok(Result<RhshfRecommendationBreakdown> result)
    {
        Assert.True(result.IsSuccess, result.Error);
        return result.Value;
    }

    [Fact]
    public void WithNothingChanged_RecommendsTheEopAsSent()
    {
        var b = Ok(RhshfLoanRecommendationCalculator.Compute(Basis(), RhshfRecommendationAdjustments.None));

        Assert.Equal(EopLoan, b.OriginalLoanAmount);
        Assert.Equal(EopLoan, b.RecommendedLoanAmount);
        Assert.False(b.IsReduced);
        Assert.Equal(0m, b.Unallocated);
        Assert.False(b.Eops[0].IsChanged);
    }

    [Fact]
    public void FewerFarmers_ScalesThePerFarmerLinesAndEveryCharge_ButNotTheWholeEopService()
    {
        var b = Ok(RhshfLoanRecommendationCalculator.Compute(Basis(), Farmers(8)));
        var eop = b.Eops[0];

        Assert.Equal(8, eop.Farmers);
        Assert.Equal(89_600m, eop.Lines.Single(l => l.LineId == Npk).Amount);
        Assert.Equal(32_000_000m, eop.Lines.Single(l => l.LineId == Seeds).Amount);
        Assert.Equal(500_000m, eop.Lines.Single(l => l.LineId == Extension).Amount);
        Assert.Equal(1_415_040m, eop.Charges.Single(c => c.Code == RhshfBasisCharge.Insurance).Amount);
        Assert.Equal(1_768_800m, eop.Charges.Single(c => c.Code == RhshfBasisCharge.WorkingCapital).Amount);
        Assert.Equal(32_000m, eop.Charges.Single(c => c.Code == RhshfBasisCharge.TechServicesFee).Amount);
        Assert.Equal(35_376_000m + 500_000m + 1_415_040m + 1_768_800m + 32_000m, b.RecommendedLoanAmount);
        Assert.True(b.IsReduced);
    }

    [Fact]
    public void LessPerFarmer_ScalesThatLine_AndThePercentageCharges_ButNotTheTechFee()
    {
        var adjustments = new RhshfRecommendationAdjustments([], [new RhshfLineAdjustment(Npk, 5m, false, "Soil test shows less is needed")]);

        var eop = Ok(RhshfLoanRecommendationCalculator.Compute(Basis(), adjustments)).Eops[0];

        Assert.Equal(56_000m, eop.Lines.Single(l => l.LineId == Npk).Amount);
        var inputs = 44_220_000m - 56_000m;
        Assert.Equal(decimal.Round(1_768_800m * inputs / 44_220_000m, 2), eop.Charges.Single(c => c.Code == RhshfBasisCharge.Insurance).Amount);
        Assert.Equal(40_000m, eop.Charges.Single(c => c.Code == RhshfBasisCharge.TechServicesFee).Amount);
        Assert.True(eop.IsChanged);
    }

    [Fact]
    public void LeavingOutALine_RemovesIt_EvenAWholeEopService()
    {
        var adjustments = new RhshfRecommendationAdjustments([], [new RhshfLineAdjustment(Extension, null, true, "FAC has its own extension officers")]);

        var b = Ok(RhshfLoanRecommendationCalculator.Compute(Basis(), adjustments));

        Assert.Equal(0m, b.Eops[0].Lines.Single(l => l.LineId == Extension).Amount);
        Assert.Equal(EopLoan - 500_000m, b.RecommendedLoanAmount);
    }

    [Fact]
    public void LeavingOutAnEop_TakesItsLinesAndChargesOut_AndLeavesTheOthers()
    {
        var second = Guid.NewGuid();
        var basis = Basis(Eop(), Eop(second, "EOP-2 · Rice"));
        var adjustments = new RhshfRecommendationAdjustments([new RhshfEopAdjustment(second, null, true, "Site not ready this season")], []);

        var b = Ok(RhshfLoanRecommendationCalculator.Compute(basis, adjustments));

        Assert.Equal(0m, b.Eops.Single(e => e.Key == second).Loan);
        Assert.Equal(EopLoan, b.Eops.Single(e => e.Key == EopKey).Loan);
        Assert.Equal(EopLoan, b.RecommendedLoanAmount);
    }

    [Fact]
    public void ALineNotFinanced_DoesNotCountTowardsTheLoan()
    {
        var eop = Eop() with
        {
            Lines = [new RhshfBasisLine(Npk, "NPK", null, true, 10m, "Kg", 1_000m, 0m, InLoan: false),
                     new RhshfBasisLine(Seeds, "Seed", null, true, 10m, "Kg", 9_000m, 0m, InLoan: true)],
            Charges = [],
        };
        var b = Ok(RhshfLoanRecommendationCalculator.Compute(new RhshfRecommendationBasis(9_000m, [eop], true), RhshfRecommendationAdjustments.None));

        Assert.Equal(9_000m, b.RecommendedLoanAmount);
        Assert.Equal(0m, b.Unallocated);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(0)]
    public void FarmersAboveTheEopOrBelowOne_AreRefused(int farmers)
    {
        var result = RhshfLoanRecommendationCalculator.Compute(Basis(), Farmers(farmers));

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void MorePerFarmerThanTheEop_IsRefused()
    {
        var adjustments = new RhshfRecommendationAdjustments([], [new RhshfLineAdjustment(Npk, 12m, false, "More")]);

        var result = RhshfLoanRecommendationCalculator.Compute(Basis(), adjustments);

        Assert.True(result.IsFailure);
        Assert.Contains("through the portal", result.Error);
    }

    [Fact]
    public void AQuantityOnAWholeEopService_IsRefused()
    {
        var adjustments = new RhshfRecommendationAdjustments([], [new RhshfLineAdjustment(Extension, 1m, false, "Fewer visits")]);

        Assert.True(RhshfLoanRecommendationCalculator.Compute(Basis(), adjustments).IsFailure);
    }

    [Fact]
    public void AChangeWithoutAReason_IsRefused()
    {
        Assert.True(RhshfLoanRecommendationCalculator.Compute(Basis(), Farmers(8, reason: "  ")).IsFailure);

        var line = new RhshfRecommendationAdjustments([], [new RhshfLineAdjustment(Npk, null, true, null)]);
        Assert.True(RhshfLoanRecommendationCalculator.Compute(Basis(), line).IsFailure);
    }

    [Fact]
    public void LeavingEverythingOut_IsRefused()
    {
        var adjustments = new RhshfRecommendationAdjustments([new RhshfEopAdjustment(EopKey, null, true, "None of it")], []);

        var result = RhshfLoanRecommendationCalculator.Compute(Basis(), adjustments);

        Assert.True(result.IsFailure);
        Assert.Contains("nothing to finance", result.Error);
    }

    [Fact]
    public void AnEopOrLineNotOnTheCase_IsRefused()
    {
        Assert.True(RhshfLoanRecommendationCalculator.Compute(Basis(),
            new RhshfRecommendationAdjustments([new RhshfEopAdjustment(Guid.NewGuid(), 5, false, "x")], [])).IsFailure);
        Assert.True(RhshfLoanRecommendationCalculator.Compute(Basis(),
            new RhshfRecommendationAdjustments([], [new RhshfLineAdjustment(Guid.NewGuid(), null, true, "x")])).IsFailure);
    }

    [Fact]
    public void AReducedRecommendation_NeedsAnExplanationForTheCommittee()
    {
        var withoutWhy = RhshfLoanRecommendation.Create(Guid.NewGuid(), 1, 1, Guid.NewGuid(), Basis(), Farmers(8), rationale: null);
        Assert.True(withoutWhy.IsFailure);

        var withWhy = RhshfLoanRecommendation.Create(Guid.NewGuid(), 1, 1, Guid.NewGuid(), Basis(), Farmers(8), "Two farmers dropped after the field visit.");
        Assert.True(withWhy.IsSuccess, withWhy.Error);
        var r = withWhy.Value;
        Assert.True(r.IsReduced);
        Assert.Equal(EopLoan, r.OriginalLoanAmount);
        Assert.Equal(r.Breakdown.RecommendedLoanAmount, r.RecommendedLoanAmount);
        Assert.Equal(8, r.Adjustments.Eops.Single().Farmers);
    }

    [Fact]
    public void ConfirmingTheEopAsSent_NeedsNoExplanation()
    {
        var result = RhshfLoanRecommendation.Create(Guid.NewGuid(), 1, 1, Guid.NewGuid(), Basis(), RhshfRecommendationAdjustments.None, null);

        Assert.True(result.IsSuccess, result.Error);
        Assert.False(result.Value.IsReduced);
    }

    [Fact]
    public void TheBreakdownIsStored_SoItReadsBackExactlyAsSaved()
    {
        var r = RhshfLoanRecommendation.Create(Guid.NewGuid(), 2, 3, Guid.NewGuid(), Basis(), Farmers(8), "Why").Value;

        var eop = r.Breakdown.Eops.Single();
        Assert.Equal(10, eop.OriginalFarmers);
        Assert.Equal(8, eop.Farmers);
        Assert.Equal("Two farmers failed the field visit", eop.Reason);
        Assert.Equal(89_600m, eop.Lines.Single(l => l.LineId == Npk).Amount);
    }

    // ── Built from the case ──

    [Fact]
    public void FromACase_TheLinesAreGroupedUnderTheirEop_WithItsCharges()
    {
        var eopId = Guid.NewGuid();
        var lines = new List<RhshfFinancingLineInput>
        {
            new(eopId, "Maize", "NPK Fertilizer", null, "NPK 20:10:10", "Example Supplier Ltd", 10m, "Kg", 1_120m, "perFarmer", 10, 112_000m, 0m, true),
            new(eopId, "Maize", "Extension Services", null, null, null, null, null, null, "wholeEop", 10, 8_000m, 0m, true),
        };
        var charges = new List<RhshfFinancingChargeInput>
        {
            new("insurance", "Insurance", 4m, "…", 4_480m, true),
            new("workingCapital", "Working capital", 5m, "…", 5_600m, true),
            new("techServicesFee", "Technology services fee", 4_000m, "…", 40_000m, true),
        };
        const decimal loan = 112_000m + 8_000m + 4_480m + 5_600m + 40_000m;
        var eops = new List<RhshfFinancingEopInput>
        {
            new(eopId, "Maize", "Yobe", 10, 120_000m, 0m, 4_480m, 5_600m, 40_000m, loan, loan, EopReference: "EOP-1A2B"),
        };
        var profile = Create(loan, new RhshfFinancingInput(lines, charges, 120_000m, 0m, 50_080m, loan, loan, 0m, eops)).Value;

        var basis = RhshfRecommendationBasis.From(profile);

        Assert.True(basis.IsItemised);
        Assert.Equal(loan, basis.OriginalLoanAmount);
        var eop = Assert.Single(basis.Eops);
        Assert.Equal(10, eop.Farmers);
        Assert.Contains("EOP-1A2B", eop.Name);
        Assert.Equal(2, eop.Lines.Count);
        Assert.True(eop.Lines.Single(l => l.Description == "NPK 20:10:10").PerFarmer);
        Assert.False(eop.Lines.Single(l => l.Description == "Extension Services").PerFarmer);
        Assert.Equal(3, eop.Charges.Count);
        Assert.Equal(loan, Ok(RhshfLoanRecommendationCalculator.Compute(basis, RhshfRecommendationAdjustments.None)).RecommendedLoanAmount);
    }

    [Fact]
    public void FromACaseWithoutItemisedEops_OnlyTheFarmersScaleTheWholeAmount()
    {
        var profile = Create(1_000_000m, financing: null).Value;

        var basis = RhshfRecommendationBasis.From(profile);

        Assert.False(basis.IsItemised);
        var whole = Assert.Single(basis.Eops);
        Assert.True(whole.IsWholeCase);
        Assert.Equal(10, whole.Farmers);

        var b = Ok(RhshfLoanRecommendationCalculator.Compute(basis,
            new RhshfRecommendationAdjustments([new RhshfEopAdjustment(Guid.Empty, 7, false, "Three farmers not verified")], [])));
        Assert.Equal(700_000m, b.RecommendedLoanAmount);

        Assert.True(RhshfLoanRecommendationCalculator.Compute(basis,
            new RhshfRecommendationAdjustments([new RhshfEopAdjustment(Guid.Empty, null, true, "All")], [])).IsFailure);
    }

    private static Result<RhshfCreditProfile> Create(decimal totalEopValue, RhshfFinancingInput? financing) =>
        RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Iveren Agro Limited", rcNumber: "RC771204", tin: null,
            boaAccountNumber: "0123456789", contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Yobe", lga: "Damaturu", totalEopValue: totalEopValue, currency: "NGN", farmerCount: 10,
            callbackUrl: "https://portal.example.gov.ng/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: DateTime.UtcNow, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null, financing: financing);
}
