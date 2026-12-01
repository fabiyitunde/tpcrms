using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>The seeder's back-fill of the bank's limits onto a thresholds row saved before they
/// existed. A deploy fills what is empty and never overwrites an administrator's figure.</summary>
public class RhshfAppraisalThresholdsTests
{
    /// <summary>A row as the 2026-09 seeder left it: the placeholder DSCR and none of the bank's limits.</summary>
    private static RhshfAppraisalThresholds RowFromBeforeTheBankModel()
    {
        var t = RhshfAppraisalThresholds.Create(1.25m, 15m, 15m, 20m, 15m).Value;
        foreach (var name in new[]
        {
            nameof(RhshfAppraisalThresholds.MinBorrowerEquityPercent),
            nameof(RhshfAppraisalThresholds.MaxLoanToPeakTurnoverPercent),
            nameof(RhshfAppraisalThresholds.ObligorLimit),
            nameof(RhshfAppraisalThresholds.MinBcr),
            nameof(RhshfAppraisalThresholds.BankChargesPercent),
        })
        {
            typeof(RhshfAppraisalThresholds).GetProperty(name)!.SetValue(t, 0m);
        }
        return t;
    }

    [Fact]
    public void Backfill_FillsTheBankLimits_AndMovesThePlaceholderDscr()
    {
        var t = RowFromBeforeTheBankModel();

        Assert.True(t.BackfillBankModelDefaults());

        Assert.Equal(20m, t.MinBorrowerEquityPercent);
        Assert.Equal(200m, t.MaxLoanToPeakTurnoverPercent);
        Assert.Equal(10_000_000_000m, t.ObligorLimit);
        Assert.Equal(1m, t.MinBcr);
        Assert.Equal(0.3m, t.BankChargesPercent);
        Assert.Equal(1.0m, t.MinDscr);
    }

    [Fact]
    public void Backfill_LeavesAnEditedRowsDscrAlone()
    {
        // Someone set 1.25 on purpose: the row carries a modification stamp.
        var t = RowFromBeforeTheBankModel();
        t.SetAuditInfo("Risk Manager");

        t.BackfillBankModelDefaults();

        Assert.Equal(1.25m, t.MinDscr);
        Assert.Equal(20m, t.MinBorrowerEquityPercent);
    }

    [Fact]
    public void Backfill_OnACurrentRow_ChangesNothing()
    {
        var t = RhshfAppraisalThresholds.Create(1.4m, 15m, 15m, 20m, 15m, minBorrowerEquityPercent: 25m).Value;

        Assert.False(t.BackfillBankModelDefaults());
        Assert.Equal(1.4m, t.MinDscr);
        Assert.Equal(25m, t.MinBorrowerEquityPercent);
    }

    [Theory]
    [InlineData(-1, 200, 1)]
    [InlineData(100, 200, 1)]
    [InlineData(20, 0, 1)]
    [InlineData(20, 200, 100)]
    public void Update_RejectsOutOfRangeLimits(decimal equity, decimal turnoverCap, decimal bankCharges)
    {
        var t = RhshfAppraisalThresholds.Create(1.2m, 15m, 15m, 20m, 15m).Value;

        var result = t.Update(1.2m, 15m, equity, turnoverCap, 10_000_000_000m, 1m, bankCharges, 15m, 20m, 15m);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Backfill_MovesAnUneditedRowAtTheEarlier120_ToTheBanksFigure()
    {
        var t = RhshfAppraisalThresholds.Create(1.20m, 15m, 15m, 20m, 15m).Value;

        Assert.True(t.BackfillBankModelDefaults());
        Assert.Equal(1.0m, t.MinDscr);
    }
}
