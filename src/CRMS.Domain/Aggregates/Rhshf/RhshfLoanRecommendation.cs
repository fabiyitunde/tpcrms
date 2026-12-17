using System.Text.Json;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// The Credit Officer's recommended loan for one review cycle: the portal's approved EOPs with the
/// farmers, quantities and lines the bank is prepared to finance. The amount it arrives at is the one
/// carried on to the later stages for approval, in place of the EOP total.
/// <para>
/// Append-only: every save is a new row with the next <see cref="Version"/>, so the history of what was
/// recommended, by whom and why is never overwritten. The cycle's latest row is the recommendation in
/// force. The portal's EOP rows are never touched; <see cref="Breakdown"/> holds both the original and the
/// recommended figure for every line.
/// </para>
/// <para>
/// A recommendation may only reduce. Nothing above the EOP the portal approved can be recommended
/// here; an increase goes back through the portal as an EOP amendment.
/// </para>
/// </summary>
public class RhshfLoanRecommendation : AggregateRoot
{
    public const int MaxRationaleLength = 2000;
    public const int MaxReasonLength = 500;

    public Guid RhshfCreditProfileId { get; private set; }
    public int CycleNumber { get; private set; }

    /// <summary>1 for the cycle's first save, then one more for each save after it.</summary>
    public int Version { get; private set; }

    public Guid RecommendedByUserId { get; private set; }
    public DateTime RecommendedAt { get; private set; }

    /// <summary>The loan amount the portal sent for the EOPs.</summary>
    public decimal OriginalLoanAmount { get; private set; }

    /// <summary>The loan amount the officer recommends.</summary>
    public decimal RecommendedLoanAmount { get; private set; }

    /// <summary>Why the officer recommends this amount, for the committee. Required when it is below
    /// the EOP.</summary>
    public string? Rationale { get; private set; }

    /// <summary>What the officer changed, as JSON, read through <see cref="Adjustments"/>.</summary>
    public string AdjustmentsJson { get; private set; } = "{}";

    /// <summary>Every EOP, line and charge with its original and recommended figure, as JSON, read
    /// through <see cref="Breakdown"/>. Kept rather than recomputed, so later documents print exactly
    /// what was recommended.</summary>
    public string BreakdownJson { get; private set; } = "{}";

    private RhshfLoanRecommendation() { }

    public bool IsReduced => RecommendedLoanAmount < OriginalLoanAmount;

    public RhshfRecommendationAdjustments Adjustments =>
        JsonSerializer.Deserialize<RhshfRecommendationAdjustments>(AdjustmentsJson) ?? RhshfRecommendationAdjustments.None;

    public RhshfRecommendationBreakdown Breakdown =>
        JsonSerializer.Deserialize<RhshfRecommendationBreakdown>(BreakdownJson)
        ?? new RhshfRecommendationBreakdown([], 0m, OriginalLoanAmount, RecommendedLoanAmount);

    public static Result<RhshfLoanRecommendation> Create(
        Guid profileId, int cycleNumber, int version, Guid recommendedByUserId,
        RhshfRecommendationBasis basis, RhshfRecommendationAdjustments adjustments, string? rationale)
    {
        if (profileId == Guid.Empty)
            return Result.Failure<RhshfLoanRecommendation>("RH-SHF credit profile ID is required.");

        var computed = RhshfLoanRecommendationCalculator.Compute(basis, adjustments);
        if (computed.IsFailure)
            return Result.Failure<RhshfLoanRecommendation>(computed.Error);
        var breakdown = computed.Value;

        var note = string.IsNullOrWhiteSpace(rationale) ? null : rationale.Trim();
        if (breakdown.IsReduced && note is null)
            return Result.Failure<RhshfLoanRecommendation>("Say why you recommend less than the EOP, for the committee.");
        if (note is { Length: > MaxRationaleLength })
            return Result.Failure<RhshfLoanRecommendation>($"Keep the explanation to {MaxRationaleLength} characters.");

        return Result.Success(new RhshfLoanRecommendation
        {
            RhshfCreditProfileId = profileId,
            CycleNumber = cycleNumber,
            Version = version,
            RecommendedByUserId = recommendedByUserId,
            RecommendedAt = DateTime.UtcNow,
            OriginalLoanAmount = breakdown.OriginalLoanAmount,
            RecommendedLoanAmount = breakdown.RecommendedLoanAmount,
            Rationale = note,
            AdjustmentsJson = JsonSerializer.Serialize(adjustments.Normalised()),
            BreakdownJson = JsonSerializer.Serialize(breakdown),
        });
    }
}

// ── What the officer changes ──────────────────────────────────────────────────────────────────────

/// <summary>The officer's changes to the EOPs. Anything not listed stays as the portal sent it.</summary>
public record RhshfRecommendationAdjustments(
    IReadOnlyList<RhshfEopAdjustment> Eops, IReadOnlyList<RhshfLineAdjustment> Lines)
{
    public static RhshfRecommendationAdjustments None => new([], []);

    /// <summary>Drops entries that change nothing, so the stored record lists only real changes.</summary>
    public RhshfRecommendationAdjustments Normalised() => new(
        Eops.Where(e => e.Excluded || e.Farmers is not null).ToList(),
        Lines.Where(l => l.Excluded || l.QuantityPerFarmer is not null).ToList());
}

/// <summary>One EOP's change: fewer farmers, or left out altogether. <see cref="Key"/> is
/// <see cref="RhshfBasisEop.Key"/>.</summary>
public record RhshfEopAdjustment(Guid Key, int? Farmers, bool Excluded, string? Reason);

/// <summary>One line's change: less per farmer, or left out altogether. <see cref="LineId"/> is the
/// stored financing line's id.</summary>
public record RhshfLineAdjustment(Guid LineId, decimal? QuantityPerFarmer, bool Excluded, string? Reason);

// ── What the recommendation is worked out from ────────────────────────────────────────────────────

/// <summary>
/// The case's EOPs as the portal approved them, in the shape the calculator works on. Built from the
/// profile on the server; the tab also uses it to preview a change before it is saved.
/// </summary>
public record RhshfRecommendationBasis(decimal OriginalLoanAmount, IReadOnlyList<RhshfBasisEop> Eops, bool IsItemised)
{
    public static RhshfRecommendationBasis From(RhshfCreditProfile profile)
    {
        var originalLoan = profile.FinancedLoanAmount ?? profile.TotalEopValue;

        // A case submitted before the portal sent its EOPs one by one has only the total. The farmer
        // count is then the one thing that can be scaled.
        if (profile.FinancingEops.Count == 0)
        {
            var farmers = profile.FinancedFarmerCount ?? profile.FarmerCount;
            return new RhshfRecommendationBasis(originalLoan,
                [new RhshfBasisEop(Guid.Empty, "Whole case", farmers, [], [], originalLoan)], IsItemised: false);
        }

        var inLoanByCode = profile.FinancingCharges
            .GroupBy(c => c.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.All(c => c.InLoan), StringComparer.OrdinalIgnoreCase);
        bool ChargeInLoan(string code) => !inLoanByCode.TryGetValue(code, out var inLoan) || inLoan;
        string Label(string code, string fallback) =>
            profile.FinancingCharges.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase))?.Label ?? fallback;

        var eops = profile.FinancingEops.Select(e =>
        {
            var name = string.Join(" · ", new[] { e.DisplayReference, e.Crop, e.State }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var lines = profile.FinancingLines
                .Where(l => l.EopId == e.EopId)
                .Select(l => new RhshfBasisLine(
                    l.Id, l.Description, l.ResponsibleParty,
                    PerFarmer: !string.Equals(l.Basis, "wholeEop", StringComparison.OrdinalIgnoreCase),
                    l.QuantityPerFarmer, l.Unit, l.Amount, l.PackagingExcess, l.InLoan))
                .ToList();
            var charges = new List<RhshfBasisCharge>
            {
                new(RhshfBasisCharge.Insurance, Label(RhshfBasisCharge.Insurance, "Insurance"), e.Insurance, ChargeInLoan(RhshfBasisCharge.Insurance)),
                new(RhshfBasisCharge.WorkingCapital, Label(RhshfBasisCharge.WorkingCapital, "Working capital"), e.WorkingCapital, ChargeInLoan(RhshfBasisCharge.WorkingCapital)),
                new(RhshfBasisCharge.TechServicesFee, Label(RhshfBasisCharge.TechServicesFee, "Technology services fee"), e.TechServicesFee, ChargeInLoan(RhshfBasisCharge.TechServicesFee)),
            };
            return new RhshfBasisEop(e.Id, string.IsNullOrEmpty(name) ? "EOP" : name, e.Farmers, lines, charges, 0m);
        }).ToList();

        return new RhshfRecommendationBasis(originalLoan, eops, IsItemised: true);
    }
}

/// <summary>One approved EOP. On a case with no itemised breakdown there is a single "Whole case" entry
/// with no lines, whose <see cref="WholeCaseAmount"/> is the loan amount.</summary>
public record RhshfBasisEop(
    Guid Key, string Name, int? Farmers, IReadOnlyList<RhshfBasisLine> Lines, IReadOnlyList<RhshfBasisCharge> Charges,
    decimal WholeCaseAmount)
{
    public bool IsWholeCase => Key == Guid.Empty;
}

/// <summary>One input or service line. A per-farmer line scales with farmers and quantity; a line
/// priced for the whole EOP does not.</summary>
public record RhshfBasisLine(
    Guid LineId, string Description, string? Supplier, bool PerFarmer, decimal? QuantityPerFarmer, string? Unit,
    decimal Amount, decimal PackagingExcess, bool InLoan);

public record RhshfBasisCharge(string Code, string Label, decimal Amount, bool InLoan)
{
    public const string Insurance = "insurance";
    public const string WorkingCapital = "workingCapital";
    public const string TechServicesFee = "techServicesFee";
}

// ── What comes out ────────────────────────────────────────────────────────────────────────────────

/// <summary>Every EOP with its original and recommended figures. <see cref="Unallocated"/> is any part
/// of the loan the portal did not attribute to an EOP; it is carried unchanged.</summary>
public record RhshfRecommendationBreakdown(
    IReadOnlyList<RhshfRecommendedEop> Eops, decimal Unallocated, decimal OriginalLoanAmount, decimal RecommendedLoanAmount)
{
    public bool IsReduced => RecommendedLoanAmount < OriginalLoanAmount;
    public decimal Reduction => OriginalLoanAmount - RecommendedLoanAmount;
}

public record RhshfRecommendedEop(
    Guid Key, string Name, int? OriginalFarmers, int? Farmers, bool Excluded, string? Reason,
    IReadOnlyList<RhshfRecommendedLine> Lines, IReadOnlyList<RhshfRecommendedCharge> Charges,
    decimal OriginalLoan, decimal Loan)
{
    public bool IsChanged => Excluded || Farmers != OriginalFarmers || Lines.Any(l => l.IsChanged);
}

/// <summary>One line. Amounts include the line's packaging excess.</summary>
public record RhshfRecommendedLine(
    Guid LineId, string Description, string? Supplier, bool PerFarmer, string? Unit,
    decimal? OriginalQuantity, decimal? Quantity, bool Excluded, string? Reason,
    decimal OriginalAmount, decimal Amount, bool InLoan)
{
    public bool IsChanged => Excluded || Quantity != OriginalQuantity;
}

public record RhshfRecommendedCharge(string Code, string Label, decimal OriginalAmount, decimal Amount, bool InLoan);

// ── The arithmetic ────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Works out a recommended loan from the portal's EOPs and the officer's changes.
/// <para>
/// It scales the portal's own amounts rather than rebuilding them from unit prices. The portal rounds
/// supplier-pack prices down to the kobo and rounds charges per farmer, so a rebuild would drift from
/// its figures; scaling keeps an unchanged line exactly as sent and a changed one as close as the data
/// allows.
/// </para>
/// <list type="bullet">
/// <item>A per-farmer line scales by (farmers ÷ original farmers) × (quantity ÷ original quantity).</item>
/// <item>A line priced for the whole EOP stays as it is unless it is left out.</item>
/// <item>Insurance and working capital are a percentage of the EOP's per-farmer inputs, so they scale
/// with those inputs.</item>
/// <item>The technology services fee is per farmer, so it scales with farmers.</item>
/// </list>
/// </summary>
public static class RhshfLoanRecommendationCalculator
{
    public static Result<RhshfRecommendationBreakdown> Compute(RhshfRecommendationBasis basis, RhshfRecommendationAdjustments adjustments)
    {
        var eopAdjustments = new Dictionary<Guid, RhshfEopAdjustment>();
        foreach (var a in adjustments.Eops)
        {
            if (basis.Eops.All(e => e.Key != a.Key))
                return Fail("One of the EOPs changed is not on this case. Reload the page and try again.");
            if (!eopAdjustments.TryAdd(a.Key, a))
                return Fail("An EOP is listed twice in the changes.");
        }

        var lineAdjustments = new Dictionary<Guid, RhshfLineAdjustment>();
        foreach (var a in adjustments.Lines)
        {
            if (basis.Eops.SelectMany(e => e.Lines).All(l => l.LineId != a.LineId))
                return Fail("One of the lines changed is not on this case. Reload the page and try again.");
            if (!lineAdjustments.TryAdd(a.LineId, a))
                return Fail("A line is listed twice in the changes.");
        }

        var eops = new List<RhshfRecommendedEop>();
        foreach (var eop in basis.Eops)
        {
            eopAdjustments.TryGetValue(eop.Key, out var adj);
            var result = ComputeEop(eop, adj, lineAdjustments);
            if (result.IsFailure) return Fail(result.Error);
            eops.Add(result.Value);
        }

        var unallocated = basis.OriginalLoanAmount - eops.Sum(e => e.OriginalLoan);
        var recommended = eops.Sum(e => e.Loan) + unallocated;
        if (recommended <= 0m)
            return Fail("The recommendation leaves nothing to finance. Keep at least one EOP and line, or decline the case instead.");
        if (recommended > basis.OriginalLoanAmount)
            return Fail("A recommendation cannot be more than the EOP. An increase has to come through the portal as an EOP amendment.");

        return Result.Success(new RhshfRecommendationBreakdown(eops, unallocated, basis.OriginalLoanAmount, recommended));
    }

    private static Result<RhshfRecommendedEop> ComputeEop(
        RhshfBasisEop eop, RhshfEopAdjustment? adj, IReadOnlyDictionary<Guid, RhshfLineAdjustment> lineAdjustments)
    {
        var excluded = adj?.Excluded ?? false;
        var farmers = adj?.Farmers ?? eop.Farmers;
        var reason = Reason(adj?.Reason);

        if (adj?.Farmers is { } f && f != eop.Farmers)
        {
            if (eop.Farmers is not { } original)
                return FailEop($"{eop.Name}: the portal sent no farmer count, so it cannot be changed.");
            if (f < 1)
                return FailEop($"{eop.Name}: keep at least one farmer, or leave the EOP out instead.");
            if (f > original)
                return FailEop($"{eop.Name}: {f:N0} farmers is more than the {original:N0} on the EOP. An increase has to come through the portal.");
        }
        if (excluded && eop.IsWholeCase)
            return FailEop("The whole case cannot be left out. Decline the case instead.");
        if ((excluded || farmers != eop.Farmers) && reason is null)
            return FailEop($"{eop.Name}: say why the farmers are changed or the EOP is left out.");
        if (reason is { Length: > RhshfLoanRecommendation.MaxReasonLength })
            return FailEop($"{eop.Name}: keep the reason to {RhshfLoanRecommendation.MaxReasonLength} characters.");

        var farmerRatio = eop.Farmers is > 0 && farmers is { } now ? (decimal)now / eop.Farmers.Value : 1m;

        if (eop.IsWholeCase)
        {
            var loan = Round(eop.WholeCaseAmount * farmerRatio);
            return Result.Success(new RhshfRecommendedEop(
                eop.Key, eop.Name, eop.Farmers, farmers, false, reason, [], [], eop.WholeCaseAmount, loan));
        }

        var lines = new List<RhshfRecommendedLine>();
        decimal perFarmerOriginal = 0m, perFarmerNow = 0m;
        decimal loanOriginal = 0m, loanNow = 0m;
        foreach (var line in eop.Lines)
        {
            lineAdjustments.TryGetValue(line.LineId, out var la);
            var lineExcluded = la?.Excluded ?? false;
            var quantity = la?.QuantityPerFarmer ?? line.QuantityPerFarmer;
            var lineReason = Reason(la?.Reason);

            if (la?.QuantityPerFarmer is { } q && q != line.QuantityPerFarmer)
            {
                if (!line.PerFarmer || line.QuantityPerFarmer is not > 0)
                    return FailEop($"{line.Description}: this line has no quantity per farmer to change. Leave it out instead.");
                if (q <= 0m)
                    return FailEop($"{line.Description}: the quantity must be more than zero, or leave the line out instead.");
                if (q > line.QuantityPerFarmer)
                    return FailEop($"{line.Description}: {q:0.###} is more than the {line.QuantityPerFarmer:0.###} on the EOP. An increase has to come through the portal.");
            }
            if ((lineExcluded || quantity != line.QuantityPerFarmer) && lineReason is null)
                return FailEop($"{line.Description}: say why the line is changed.");
            if (lineReason is { Length: > RhshfLoanRecommendation.MaxReasonLength })
                return FailEop($"{line.Description}: keep the reason to {RhshfLoanRecommendation.MaxReasonLength} characters.");

            var quantityRatio = line.PerFarmer && line.QuantityPerFarmer is > 0 && quantity is { } qn ? qn / line.QuantityPerFarmer.Value : 1m;
            var factor = excluded || lineExcluded ? 0m : line.PerFarmer ? farmerRatio * quantityRatio : 1m;
            var amount = Round(line.Amount * factor);
            var packaging = Round(line.PackagingExcess * factor);

            if (line.PerFarmer)
            {
                perFarmerOriginal += line.Amount;
                perFarmerNow += amount;
            }
            if (line.InLoan)
            {
                loanOriginal += line.Amount + line.PackagingExcess;
                loanNow += amount + packaging;
            }
            lines.Add(new RhshfRecommendedLine(
                line.LineId, line.Description, line.Supplier, line.PerFarmer, line.Unit,
                line.QuantityPerFarmer, quantity, lineExcluded, lineReason,
                line.Amount + line.PackagingExcess, amount + packaging, line.InLoan));
        }

        var inputRatio = perFarmerOriginal > 0m ? perFarmerNow / perFarmerOriginal : excluded ? 0m : 1m;
        var charges = new List<RhshfRecommendedCharge>();
        foreach (var charge in eop.Charges)
        {
            var ratio = excluded ? 0m
                : charge.Code == RhshfBasisCharge.TechServicesFee ? farmerRatio
                : inputRatio;
            var amount = Round(charge.Amount * ratio);
            if (charge.InLoan)
            {
                loanOriginal += charge.Amount;
                loanNow += amount;
            }
            charges.Add(new RhshfRecommendedCharge(charge.Code, charge.Label, charge.Amount, amount, charge.InLoan));
        }

        return Result.Success(new RhshfRecommendedEop(
            eop.Key, eop.Name, eop.Farmers, farmers, excluded, reason, lines, charges, loanOriginal, loanNow));
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string? Reason(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Result<RhshfRecommendationBreakdown> Fail(string error) => Result.Failure<RhshfRecommendationBreakdown>(error);
    private static Result<RhshfRecommendedEop> FailEop(string error) => Result.Failure<RhshfRecommendedEop>(error);
}
