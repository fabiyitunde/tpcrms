using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>A mortgaged property's valuation, as the credit paper states it: Global Auxiliary's
/// Ikoyi property, open market ₦3.15B, forced sale ₦2.205B, 80% of it = ₦1.764B.</summary>
public class RhshfCollateralValuationTests
{
    private static readonly Guid Officer = Guid.NewGuid();

    private static RhshfCollateral Mortgage() => RhshfCollateral.Create(
        Guid.NewGuid(), 1, RhshfCollateralType.LegalMortgage, Guid.NewGuid(), null, null, null, null,
        null, null, null, null, "Plot 6 Block A7, Ikoyi Park View Extension", 3_150_000_000m, "54/54/1999c", null).Value;

    private static RhshfCollateral BankGuarantee() => RhshfCollateral.Create(
        Guid.NewGuid(), 1, RhshfCollateralType.BankGuarantee, Guid.NewGuid(), null, null, null, null,
        "Lotus Bank", 2_554_524_000m, true, null, null, null, null, null).Value;

    [Fact]
    public void The_accepted_value_is_the_accepted_share_of_the_forced_sale_value()
    {
        var c = Mortgage();

        var result = c.RecordValuation(Officer, 3_150_000_000m, 2_205_000_000m, 80m,
            "Felix Abayomi Alao", "Third party", "Valuer & Co", new DateTime(2026, 11, 1));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : null);
        Assert.Equal(1_764_000_000m, c.AcceptedValue);
        Assert.Equal(Officer, c.ValuationRecordedByUserId);
        Assert.NotNull(c.ValuationRecordedAt);
        // The FAC's declared figure is left as it declared it.
        Assert.Equal(3_150_000_000m, c.PropertyValue);
    }

    [Fact]
    public void Only_a_legal_mortgage_is_valued()
    {
        var result = BankGuarantee().RecordValuation(Officer, 100m, 80m, 80m, "Owner", null, null, null);

        Assert.True(result.IsFailure);
    }

    [Theory]
    [InlineData(0, 80, 80)]          // no open market value
    [InlineData(100, 0, 80)]         // no forced sale value
    [InlineData(100, 120, 80)]       // forced sale above open market
    [InlineData(100, 80, 0)]         // nothing accepted
    [InlineData(100, 80, 100.01)]    // more than all of it
    public void Values_that_cannot_be_right_are_refused(decimal omv, decimal fsv, decimal pct)
    {
        var result = Mortgage().RecordValuation(Officer, omv, fsv, pct, "Owner", null, null, null);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void The_registered_owner_is_required()
    {
        var result = Mortgage().RecordValuation(Officer, 100m, 80m, 80m, " ", null, null, null);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void A_valuation_cannot_be_dated_in_the_future()
    {
        var result = Mortgage().RecordValuation(Officer, 100m, 80m, 80m, "Owner", null, null, DateTime.UtcNow.AddDays(2));

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Recording_again_replaces_the_figures()
    {
        var c = Mortgage();
        c.RecordValuation(Officer, 100m, 80m, 80m, "Owner", "Director", "First valuer", null);

        c.RecordValuation(Officer, 200m, 150m, 70m, "Owner", null, null, null);

        Assert.Equal(105m, c.AcceptedValue);
        Assert.Null(c.RegisteredOwnerRelationship);
        Assert.Null(c.ValuerName);
    }

    [Fact]
    public void The_valuation_carries_into_a_new_review_cycle()
    {
        var c = Mortgage();
        c.RecordValuation(Officer, 3_150_000_000m, 2_205_000_000m, 80m, "Felix Abayomi Alao", "Third party", null, null);

        var copy = c.CopyToCycle(2);

        Assert.Equal(2, copy.CycleNumber);
        Assert.Equal(1_764_000_000m, copy.AcceptedValue);
        Assert.Equal("Felix Abayomi Alao", copy.RegisteredOwnerName);
        Assert.Equal(Officer, copy.ValuationRecordedByUserId);
    }
}
