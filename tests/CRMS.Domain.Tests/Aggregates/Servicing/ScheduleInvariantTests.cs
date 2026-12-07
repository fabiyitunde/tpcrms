using System.Globalization;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Servicing;

/// <summary>
/// CRMS-LR-004 section 6.9 invariants on a schedule (INV-1 to INV-5), decimal precision (BR-006) and
/// deterministic fingerprints (BR-005). Expected values are worked by hand, never by calling the code twice.
/// </summary>
public class ScheduleInvariantTests
{
    // 300,000 over three months, equal principal at 1% a month.
    private static List<ScheduleLineValues> Good() =>
    [
        new(1, new DateOnly(2026, 6, 1), new DateOnly(2026, 7, 1), 300_000m, 100_000m, 3_000m, 0m, 0m, 103_000m, 200_000m),
        new(2, new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 1), 200_000m, 100_000m, 2_000m, 0m, 0m, 102_000m, 100_000m),
        new(3, new DateOnly(2026, 8, 1), new DateOnly(2026, 9, 1), 100_000m, 100_000m, 1_000m, 0m, 0m, 101_000m, 0m),
    ];

    [Fact]
    public void A_schedule_that_adds_up_passes_every_invariant() =>
        Assert.Empty(ScheduleInvariants.Check(Good(), 300_000m));

    [Fact]
    public void INV_1_Principal_due_must_add_up_to_the_principal_scheduled()
    {
        var failures = ScheduleInvariants.Check(Good(), 300_000.01m);
        Assert.Contains(failures, f => f.StartsWith("INV-1"));
    }

    [Fact]
    public void INV_2_The_last_line_must_leave_nothing_outstanding()
    {
        var lines = Good();
        lines[2] = lines[2] with { PrincipalDue = 99_999.99m, TotalDue = 100_999.99m, ClosingPrincipal = 0.01m };
        Assert.Contains(ScheduleInvariants.Check(lines, 300_000m), f => f.StartsWith("INV-2"));
    }

    [Fact]
    public void INV_2_A_balloon_carries_its_residual_in_the_last_line_and_passes()
    {
        List<ScheduleLineValues> balloon =
        [
            new(1, new DateOnly(2026, 6, 1), new DateOnly(2026, 7, 1), 1_000_000m, 100_000m, 10_000m, 0m, 0m, 110_000m, 900_000m),
            new(2, new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 1), 900_000m, 900_000m, 9_000m, 0m, 0m, 909_000m, 0m),
        ];
        Assert.Empty(ScheduleInvariants.Check(balloon, 1_000_000m));
    }

    [Fact]
    public void INV_3_Opening_less_principal_due_must_be_the_closing()
    {
        var lines = Good();
        lines[1] = lines[1] with { ClosingPrincipal = 100_000.01m };
        Assert.Contains(ScheduleInvariants.Check(lines, 300_000m), f => f.StartsWith("INV-3"));
    }

    [Fact]
    public void INV_4_Total_due_must_be_principal_interest_and_charges()
    {
        var lines = Good();
        lines[0] = lines[0] with { FeesDue = 500m };
        Assert.Contains(ScheduleInvariants.Check(lines, 300_000m), f => f.StartsWith("INV-4"));
        lines[0] = lines[0] with { TotalDue = 103_500m };
        Assert.Empty(ScheduleInvariants.Check(lines, 300_000m));
    }

    [Fact]
    public void INV_5_Principal_may_not_grow_nor_be_repaid_negatively()
    {
        List<ScheduleLineValues> negative =
        [
            new(1, new DateOnly(2026, 6, 1), new DateOnly(2026, 7, 1), 100_000m, -5_000m, 1_000m, 0m, 0m, -4_000m, 105_000m),
            new(2, new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 1), 105_000m, 105_000m, 1_050m, 0m, 0m, 106_050m, 0m),
        ];
        Assert.Contains(ScheduleInvariants.Check(negative, 100_000m), f => f.StartsWith("INV-5"));
    }

    [Fact]
    public void BR_005_The_fingerprint_does_not_depend_on_the_servers_culture_or_time_zone()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
            var gb = ScheduleFingerprint.Of("productId=77", Good());
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR"); // decimal comma, different date order
            var fr = ScheduleFingerprint.Of("productId=77", Good());
            Assert.Equal(gb, fr);
            Assert.Equal(64, gb.Length);
            Assert.Contains("1,2026-06-01,2026-07-01,300000.00,100000.00,3000.00,0.00,0.00,103000.00,200000.00",
                ScheduleFingerprint.CanonicalLines(Good()));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void BR_005_Line_order_given_does_not_change_the_fingerprint()
    {
        var shuffled = Good().AsEnumerable().Reverse().ToList();
        Assert.Equal(ScheduleFingerprint.OfLines(Good()), ScheduleFingerprint.OfLines(shuffled));
    }

    [Fact]
    public void BR_006_Money_is_decimal_and_kobo_exact_with_no_floating_point_drift()
    {
        // 0.1 + 0.2 is exactly 0.3 in decimal; in binary floating point it is not.
        Assert.Equal(0.3m, 0.1m + 0.2m);
        Assert.NotEqual(0.3, 0.1 + 0.2);
        Assert.All(typeof(ScheduleLineValues).GetProperties().Where(p => p.Name.EndsWith("Due") || p.Name.EndsWith("Principal")),
            p => Assert.Equal(typeof(decimal), p.PropertyType));
        Assert.All(typeof(ScheduleVersion).GetProperties().Where(p => p.Name.StartsWith("Total") || p.Name == "PrincipalBasis"),
            p => Assert.Equal(typeof(decimal), p.PropertyType));
    }
}
