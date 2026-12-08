using System.Globalization;

namespace CRMS.Domain.Aggregates.Portfolio;

/// <summary>One instalment of core banking's schedule as the arrears rule reads it: when it fell due and what is still unpaid
/// on it after core banking's own allocation of every payment (its waterfall), so a partial payment has already reduced it.</summary>
public sealed record PortfolioInstalment(int Period, DateOnly DueDate, decimal TotalDue, decimal TotalPaid, decimal TotalOutstanding);

/// <summary>A days-past-due band: <see cref="MinDays"/> to <see cref="MaxDays"/> inclusive, open-ended when MaxDays is null.</summary>
public sealed record PortfolioArrearsBand(string Code, string Label, int MinDays, int? MaxDays)
{
    public bool Contains(int dpd) => dpd >= MinDays && (MaxDays is null || dpd <= MaxDays);
}

/// <summary>What the arrears rule found for one facility on the as-of date.</summary>
/// <param name="AmountDue">EXP-006: everything due on or before the as-of date and unpaid, overdue included.</param>
/// <param name="AmountOverdue">EXP-007: what is unpaid past its effective due date (grace and business days applied).</param>
/// <param name="InGrace">Something is past its contractual due date but still inside the approved grace: due, not overdue (PORT-008).</param>
public sealed record PortfolioArrearsResult(
    decimal AmountDue,
    decimal AmountOverdue,
    int DaysPastDue,
    DateOnly? OldestUnpaidDueDate,
    DateOnly? EffectiveDueDate,
    bool InGrace);

/// <summary>
/// Days past due, arrears and ageing bands (CRMS-LR-017 §5, P-DPD). The figures come from core banking's schedule, with each
/// payment already allocated by core banking's waterfall; the CRMS applies only the bank's delinquency policy to them (grace
/// days and the due-date rule), never a second balance engine.
/// <para>DPD = max(0, AsOfDate − EffectiveDueDate) for the oldest instalment still unpaid, in calendar days. The effective due date
/// is the contractual one moved to the next business day when the rule says so, plus the grace days.</para>
/// </summary>
public static class PortfolioArrears
{
    public const string CurrentCode = "0";

    /// <summary>The bands as the ArrearsBuckets setting lists them ("0", "1-30", ..., "181+"). An entry that does not read is
    /// skipped, and with nothing readable the agreed default stands.</summary>
    public static IReadOnlyList<PortfolioArrearsBand> ParseBands(IEnumerable<string>? configured)
    {
        var bands = new List<PortfolioArrearsBand>();
        foreach (var raw in configured ?? [])
        {
            var code = (raw ?? "").Trim();
            if (code.Length == 0) continue;
            if (code.EndsWith('+') && int.TryParse(code[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var open))
                bands.Add(new(code, $"Over {open - 1} days", open, null));
            else if (code.Split('-') is [var a, var b] && int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var lo)
                     && int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var hi) && hi >= lo)
                bands.Add(new(code, $"{lo}–{hi} days", lo, hi));
            else if (int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var single))
                bands.Add(new(code, single == 0 ? "Current" : $"{single} days", single, single));
        }
        return bands.Count > 0 ? bands.OrderBy(b => b.MinDays).ToList() : Default;
    }

    /// <summary>Current, 1–30, 31–60, 61–90, 91–180 and over 180 days (decision P3), until BOA approves its own.</summary>
    public static readonly IReadOnlyList<PortfolioArrearsBand> Default =
    [
        new("0", "Current", 0, 0),
        new("1-30", "1–30 days", 1, 30),
        new("31-60", "31–60 days", 31, 60),
        new("61-90", "61–90 days", 61, 90),
        new("91-180", "91–180 days", 91, 180),
        new("181+", "Over 180 days", 181, null),
    ];

    /// <summary>The band a DPD falls in; a DPD no band covers is put in the nearest band below it, so nothing is lost.</summary>
    public static PortfolioArrearsBand BandFor(int dpd, IReadOnlyList<PortfolioArrearsBand> bands) =>
        bands.FirstOrDefault(b => b.Contains(dpd)) ?? bands.LastOrDefault(b => b.MinDays <= dpd) ?? bands[0];

    /// <summary>The contractual due date moved by the due-date rule, then by the grace days.</summary>
    public static DateOnly EffectiveDueDate(DateOnly due, int graceDays, PortfolioDueDateRule rule)
    {
        var d = due;
        if (rule == PortfolioDueDateRule.NextBusinessDay)
            d = d.DayOfWeek switch
            {
                DayOfWeek.Saturday => d.AddDays(2),
                DayOfWeek.Sunday => d.AddDays(1),
                _ => d,
            };
        return d.AddDays(Math.Max(0, graceDays));
    }

    public static int DaysPastDue(DateOnly asOf, DateOnly effectiveDue) => Math.Max(0, asOf.DayNumber - effectiveDue.DayNumber);

    /// <summary>The arrears position on <paramref name="asOf"/> from core banking's schedule rows.</summary>
    public static PortfolioArrearsResult Assess(IEnumerable<PortfolioInstalment> schedule, DateOnly asOf, int graceDays, PortfolioDueDateRule rule)
    {
        var unpaid = schedule.Where(r => r.TotalOutstanding > 0).OrderBy(r => r.DueDate).ToList();
        var due = unpaid.Where(r => r.DueDate <= asOf).Sum(r => r.TotalOutstanding);
        var overdueRows = unpaid.Where(r => EffectiveDueDate(r.DueDate, graceDays, rule) < asOf).ToList();
        var overdue = overdueRows.Sum(r => r.TotalOutstanding);
        var oldest = unpaid.FirstOrDefault(r => r.DueDate < asOf);
        var effective = oldest is null ? (DateOnly?)null : EffectiveDueDate(oldest.DueDate, graceDays, rule);
        var dpd = effective is { } e ? DaysPastDue(asOf, e) : 0;
        var inGrace = oldest is not null && dpd == 0;
        return new PortfolioArrearsResult(R(due), R(overdue), dpd, oldest?.DueDate, effective, inGrace);
    }

    private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.ToEven);
}

/// <summary>One currency's portfolio-at-risk at one threshold.</summary>
public sealed record PortfolioParFigure(int Threshold, decimal Numerator, decimal Denominator, decimal? Ratio)
{
    public string Label => $"PAR{Threshold}";
}

/// <summary>
/// Portfolio at risk (CRMS-LR-017 §6, P-PAR). PARn = the whole outstanding principal of every eligible facility with DPD greater
/// than n, divided by the eligible portfolio's outstanding principal, times 100. The numerator is the facility's entire principal,
/// never only the overdue instalment (PORT-012). Worked out per currency: two currencies are never added (PORT-022).
/// </summary>
public static class PortfolioPar
{
    public static PortfolioParFigure Compute(IEnumerable<(decimal OutstandingPrincipal, int DaysPastDue)> eligible, int threshold)
    {
        var rows = eligible.ToList();
        var denominator = rows.Sum(r => r.OutstandingPrincipal);
        var numerator = rows.Where(r => r.DaysPastDue > threshold).Sum(r => r.OutstandingPrincipal);
        decimal? ratio = denominator > 0 ? Math.Round(numerator / denominator * 100m, 4, MidpointRounding.ToEven) : null;
        return new PortfolioParFigure(threshold, numerator, denominator, ratio);
    }
}
