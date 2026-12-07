using CRMS.Domain.Aggregates.Commodity;

namespace CRMS.Domain.Tests.Aggregates.Commodity;

/// <summary>The valuation arithmetic of CRMS-LR-008 (VAL-004, VAL-005, VAL-008, VAL-009) and the receipt identity (§3).</summary>
public class CommodityMathTests
{
    [Theory]
    [InlineData("20", "400000", "8000000.00")]
    [InlineData("10", "420000", "4200000.00")]
    [InlineData("28.001", "400000", "11200400.00")]
    [InlineData("0.003", "5", "0.02")]   // 0.015 rounds half to even, up to 0.02
    [InlineData("0.001", "5", "0.00")]   // 0.005 rounds half to even, down to 0.00
    public void VAL_005_and_VAL_009_gross_is_tonnes_times_price_in_decimal_rounded_once_half_to_even(string t, string p, string gross) =>
        Assert.Equal(decimal.Parse(gross), CommodityMath.Gross(decimal.Parse(t), decimal.Parse(p)));

    [Theory]
    [InlineData("30", true)]
    [InlineData("28.001", true)]
    [InlineData("28.0005", false)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    public void VAL_004_quantities_are_tonnes_to_the_kilogram(string t, bool ok) => Assert.Equal(ok, CommodityMath.IsTonnes(decimal.Parse(t)));

    [Fact]
    public void VAL_008_net_is_gross_less_adjustments_less_deductions_and_never_below_zero()
    {
        var f = CommodityValuationFigures.Calculate(20m, 400_000m,
        [
            new(CommodityValuationItemKind.Adjustment, "MOIST", "Moisture", 50_000m),
            new(CommodityValuationItemKind.Deduction, "STORE", "Storage", 25_000.50m),
        ]).Value;
        Assert.Equal((8_000_000m, 50_000m, 25_000.50m, 7_924_999.50m), (f.Gross, f.Adjustments, f.Deductions, f.Net));
        Assert.True(CommodityValuationFigures.Calculate(1m, 100m, [new(CommodityValuationItemKind.Deduction, "X", "Too much", 100.01m)]).IsFailure);
    }

    [Fact]
    public void Receipt_numbers_are_unique_within_their_exchange_not_across_exchanges()
    {
        Assert.Equal("AFEX:EWR-1", CommodityMath.ReceiptKey(" afex ", " ewr-1 "));
        Assert.NotEqual(CommodityMath.ReceiptKey("AFEX", "EWR-1"), CommodityMath.ReceiptKey("NCX", "EWR-1"));
    }
}
