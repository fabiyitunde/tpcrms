using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Application.Rhshf.Services;

/// <summary>
/// The portal's financing rows as the Credit Officer recommended them, for the documents that print
/// the plan: the offer letter's schedules and implementation plan, and the disbursement form. Each
/// portal line is looked up in the saved recommendation by its id, so the letter prints the farmers,
/// quantities and amounts the bank is lending rather than the EOP's.
/// <para>
/// Only built for a recommendation below the EOP made in the case's current cycle. Anything else —
/// no recommendation, one that confirms the EOP, an offer from before recommendations existed —
/// gets null, and the documents print the portal's figures exactly as they always have.
/// </para>
/// </summary>
public sealed class RhshfRecommendedFigures
{
    private readonly IReadOnlyDictionary<Guid, RhshfRecommendedLine> _lines;
    private readonly IReadOnlyDictionary<Guid, RhshfRecommendedEop> _eopsByKey;
    private readonly IReadOnlyDictionary<Guid, RhshfRecommendedEop> _eopsByPortalId;

    public RhshfRecommendationBreakdown Breakdown { get; }

    /// <summary>For a case with no itemised breakdown: recommended ÷ original, applied to its
    /// crop-level lines. 1 on an itemised case.</summary>
    public decimal WholeCaseRatio { get; }

    private RhshfRecommendedFigures(RhshfCreditProfile profile, RhshfRecommendationBreakdown breakdown)
    {
        Breakdown = breakdown;
        _lines = breakdown.Eops.SelectMany(e => e.Lines).GroupBy(l => l.LineId).ToDictionary(g => g.Key, g => g.First());
        _eopsByKey = breakdown.Eops.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First());
        _eopsByPortalId = profile.FinancingEops
            .Where(e => e.EopId is not null && _eopsByKey.ContainsKey(e.Id))
            .GroupBy(e => e.EopId!.Value)
            .ToDictionary(g => g.Key, g => _eopsByKey[g.First().Id]);
        WholeCaseRatio = profile.HasItemisedFinancing || breakdown.OriginalLoanAmount <= 0m
            ? 1m
            : breakdown.RecommendedLoanAmount / breakdown.OriginalLoanAmount;
    }

    public static RhshfRecommendedFigures? For(RhshfCreditProfile profile, RhshfLoanRecommendation? recommendation) =>
        recommendation is { IsReduced: true }
        && recommendation.RhshfCreditProfileId == profile.Id
        && recommendation.CycleNumber == profile.CurrentCycleNumber
            ? new RhshfRecommendedFigures(profile, recommendation.Breakdown)
            : null;

    /// <summary>Farmers financed across the EOPs kept in the recommendation.</summary>
    public int? FinancedFarmers =>
        Breakdown.Eops.Where(e => !e.Excluded).Select(e => e.Farmers).Aggregate((int?)0, (sum, f) => f is null ? sum : sum + f);

    public RhshfRecommendedEop? Eop(RhshfFinancingEop eop) => _eopsByKey.GetValueOrDefault(eop.Id);

    private RhshfRecommendedEop? EopOf(RhshfFinancingLine line) =>
        line.EopId is { } id ? _eopsByPortalId.GetValueOrDefault(id) : null;

    /// <summary>True when the line, or the whole EOP it belongs to, was left out.</summary>
    public bool Excludes(RhshfFinancingLine line) =>
        EopOf(line)?.Excluded == true || _lines.GetValueOrDefault(line.Id)?.Excluded == true;

    /// <summary>The line's recommended amount and packaging excess. The recommendation keeps the two
    /// as one figure, so it is split in the portal's own proportion. A line the recommendation does
    /// not know is carried as sent.</summary>
    public (decimal Amount, decimal PackagingExcess) Amounts(RhshfFinancingLine line)
    {
        if (_lines.GetValueOrDefault(line.Id) is not { } rec)
            return (line.Amount, line.PackagingExcess);
        if (Excludes(line) || rec.OriginalAmount == 0m)
            return (0m, 0m);
        var amount = decimal.Round(line.Amount * rec.Amount / rec.OriginalAmount, 2, MidpointRounding.AwayFromZero);
        return (amount, rec.Amount - amount);
    }

    /// <summary>True when the recommendation changed nothing about this line.</summary>
    public bool Unchanged(RhshfFinancingLine line) => Amounts(line) == (line.Amount, line.PackagingExcess);

    public decimal? QuantityPerFarmer(RhshfFinancingLine line) =>
        _lines.GetValueOrDefault(line.Id)?.Quantity ?? line.QuantityPerFarmer;

    public int? Farmers(RhshfFinancingLine line) => EopOf(line)?.Farmers ?? line.Farmers;

    /// <summary>A case-level charge as recommended: the portal's figure, less what the EOPs' own
    /// share of it came to, plus what that share comes to now.</summary>
    public decimal Charge(RhshfFinancingCharge charge)
    {
        var parts = Breakdown.Eops.SelectMany(e => e.Charges)
            .Where(c => string.Equals(c.Code, charge.Code, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return charge.Amount - parts.Sum(c => c.OriginalAmount) + parts.Sum(c => c.Amount);
    }

    /// <summary>One sentence for the offer letter, above the plan.</summary>
    public string Note(string currency) =>
        $"The bank has approved {currency} {Breakdown.RecommendedLoanAmount:N2} against the {currency} "
        + $"{Breakdown.OriginalLoanAmount:N2} in the approved EOP{(Breakdown.Eops.Count == 1 ? "" : "s")}, following its credit "
        + "assessment. The schedules below show the farmers, inputs and charges this facility finances, and govern "
        + "disbursement in place of the EOP figures.";
}
