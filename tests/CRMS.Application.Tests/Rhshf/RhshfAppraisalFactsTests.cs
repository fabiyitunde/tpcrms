using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;

namespace CRMS.Application.Tests.Rhshf;

/// <summary>Peak turnover for the loan-to-turnover criterion. The bank accepts audited accounts
/// only, from the last three audited years.</summary>
public class RhshfAppraisalFactsTests
{
    private static RhshfFinancialStatementFigures Figures(decimal revenue)
    {
        var ctor = typeof(RhshfFinancialStatementFigures).GetConstructors().Single();
        var args = new object?[ctor.GetParameters().Length];
        args[0] = (decimal?)revenue;
        return (RhshfFinancialStatementFigures)ctor.Invoke(args);
    }

    private static RhshfFinancialStatement Year(int year, decimal revenue, RhshfFinancialYearType type = RhshfFinancialYearType.Audited)
    {
        var s = RhshfFinancialStatement.Create(Guid.NewGuid(), year, null, type,
            RhshfFinancialInputMethod.ManualEntry, Guid.NewGuid()).Value;
        s.SetFigures(Figures(revenue));
        return s;
    }

    [Fact]
    public void Peak_IsTheHighestAuditedYear()
    {
        var peak = RhshfAppraisalFacts.PeakTurnover([Year(2023, 400m), Year(2024, 900m), Year(2025, 700m)]);

        Assert.Equal((900m, 2024), peak);
    }

    [Theory]
    [InlineData(RhshfFinancialYearType.Management)]
    [InlineData(RhshfFinancialYearType.Draft)]
    [InlineData(RhshfFinancialYearType.Projected)]
    public void UnauditedYears_AreLeftOut(RhshfFinancialYearType type)
    {
        var peak = RhshfAppraisalFacts.PeakTurnover([Year(2024, 500m), Year(2025, 5_000m, type)]);

        Assert.Equal((500m, 2024), peak);
    }

    [Fact]
    public void OnlyUnauditedYears_GiveNoTurnover()
    {
        Assert.Null(RhshfAppraisalFacts.PeakTurnover([Year(2025, 5_000m, RhshfFinancialYearType.Management)]));
    }

    [Fact]
    public void OnlyTheLastThreeAuditedYears_Count()
    {
        var peak = RhshfAppraisalFacts.PeakTurnover(
            [Year(2021, 9_000m), Year(2022, 300m), Year(2023, 400m), Year(2024, 500m)]);

        Assert.Equal((500m, 2024), peak);
    }
}
