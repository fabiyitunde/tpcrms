using CRMS.Application.Advisory.Interfaces;
using CRMS.Domain.Configuration;
using CRMS.Infrastructure.ExternalServices.AIServices;
using Xunit;

namespace CRMS.Infrastructure.Tests;

/// <summary>The advisory's DSCR covenant and marginal-DSCR red flag follow the product's own floor
/// where one is passed (RH-SHF: above 1.0, as BOA confirmed on 2026-11-30), and stay at the
/// corporate 1.25x otherwise.</summary>
public class ScoringEngineProductDscrTests
{
    private static readonly ScoringConfiguration Config = new();
    private readonly RuleBasedScoringEngine _engine = new();

    private static AIAdvisoryRequest Request(decimal dscr, decimal? productMinDscr) => new(
        Guid.NewGuid(), 10_000_000m, 9, "Test", "Agriculture",
        BureauReports: [],
        FinancialStatements:
        [
            new FinancialDataInput(Guid.NewGuid(), 2026, "Projected", 0m, 0m, 0m, 1_000_000m, -500_000m, 0m,
                0m, 0m, 0m, 0m, dscr, -50m, 0m, "Poor", "Poor", "Poor", "Poor"),
        ],
        CashflowAnalysis: null, CollateralSummary: null, Guarantors: [],
        ExistingExposure: 0m, ExistingFacilitiesCount: 0,
        MinDscrCovenant: productMinDscr);

    [Fact]
    public void WithoutAProductFloor_TheCovenantIsTheCorporate125()
    {
        var result = _engine.CalculateScores(Request(1.1m, null), Config);

        Assert.Contains("Maintain DSCR above 1.25x", result.Covenants);
        Assert.Contains(result.RedFlags, f => f.Contains("below recommended minimum of 1.25x"));
    }

    [Fact]
    public void WithTheRhshfFloor_TheCovenantFollowsIt_AndADscrAboveItIsNotFlagged()
    {
        var result = _engine.CalculateScores(Request(1.1m, 1.0m), Config);

        Assert.Contains("Maintain DSCR above 1.00x", result.Covenants);
        Assert.DoesNotContain(result.RedFlags, f => f.Contains("below recommended minimum"));
    }
}
