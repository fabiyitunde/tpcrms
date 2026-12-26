using System.Text.RegularExpressions;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// How an RH-SHF loan is repaid: a tenor, a grace period at its start, then monthly instalments for
/// the rest. The season decides it (the bank, December 2026): dry season 6 months with 4 months'
/// grace, so 2 instalments; wet season 9 months with 6 months' grace, so 3. Nothing is paid during
/// the grace period. Interest still runs on the whole amount and is collected with the instalments.
/// <para>
/// Offers issued before this was introduced were repaid in one payment at the end of the tenor. That
/// is the same shape with a grace period one month short of the tenor, which is how such an offer is
/// still booked on the terms the FAC accepted (<see cref="SinglePayment"/>).
/// </para>
/// </summary>
public sealed record RhshfRepaymentPlan(RhshfSeason Season, int TenorMonths, int GraceMonths)
{
    public const int MaxTenorMonths = 36;

    public int InstalmentCount => TenorMonths - GraceMonths;
    public int FirstInstalmentMonth => GraceMonths + 1;

    /// <summary>"6 months: no repayment for the first 4 months, then 2 monthly instalments (months 5
    /// and 6)". The sentence the offer letter, the KFS and the screens all use.</summary>
    public string Describe()
    {
        if (InstalmentCount == 1)
            return GraceMonths == 0
                ? $"{TenorMonths} month{S(TenorMonths)}, repaid in one payment"
                : $"{TenorMonths} months, repaid in one payment at the end of month {TenorMonths}";

        var months = InstalmentCount == 2
            ? $"months {FirstInstalmentMonth} and {TenorMonths}"
            : $"months {FirstInstalmentMonth} to {TenorMonths}";
        return GraceMonths == 0
            ? $"{TenorMonths} months, repaid in {InstalmentCount} monthly instalments ({months})"
            : $"{TenorMonths} months: no repayment for the first {GraceMonths} month{S(GraceMonths)}, "
              + $"then {InstalmentCount} monthly instalments ({months})";
    }

    /// <summary>
    /// The bank (2026-12-21): the instalments are the contract, but an FAC that repays everything in
    /// one payment within the tenor is fine. Null when the plan is already a single payment. Kept out
    /// of <see cref="Describe"/>, which the offer letter and KFS print, until it is settled whether the
    /// core banking product charges anything for paying early.
    /// </summary>
    public string? EarlyRepaymentNote() => InstalmentCount > 1
        ? $"The FAC may instead repay the whole amount in one payment at any time within the {TenorMonths}-month tenor."
        : null;

    public static Result Validate(int tenorMonths, int graceMonths)
    {
        if (tenorMonths is < 1 or > MaxTenorMonths)
            return Result.Failure($"The tenor must be from 1 to {MaxTenorMonths} months.");
        if (graceMonths < 0 || graceMonths >= tenorMonths)
            return Result.Failure("The grace period must be shorter than the tenor, so at least one instalment is left.");
        return Result.Success();
    }

    /// <summary>The shape every RH-SHF offer had before the season decided the terms: one payment
    /// at the end of the tenor.</summary>
    public static RhshfRepaymentPlan SinglePayment(RhshfSeason season, int tenorMonths) =>
        new(season, tenorMonths, Math.Max(0, tenorMonths - 1));

    /// <summary>
    /// The CRMS's estimate of each instalment, for the offer letter and the KFS. Core banking works
    /// the real schedule out at booking from the actual disbursement date and days in each month, so
    /// the figures can move by a few days' interest either way.
    /// <para>
    /// Interest for the grace months is charged but not collected until the first instalment, which
    /// is how core banking treats a grace period on interest payment. On a declining-balance product
    /// each instalment then carries interest on what is still owed; on a flat product every month
    /// carries interest on the full amount.
    /// </para>
    /// </summary>
    public IReadOnlyList<RhshfInstalment> Estimate(
        decimal principal, decimal annualRatePercent, bool flatInterest, bool equalInstalments)
    {
        var monthlyRate = annualRatePercent / 100m / 12m;
        var n = InstalmentCount;
        var instalments = new List<RhshfInstalment>(n);
        var graceInterest = principal * monthlyRate * GraceMonths;
        var balance = principal;

        // Equal instalments on a declining balance: the annuity over the repayment months.
        decimal? annuity = null;
        if (!flatInterest && equalInstalments && monthlyRate > 0m && n > 1)
        {
            var factor = (decimal)Math.Pow((double)(1m + monthlyRate), -n);
            annuity = principal * monthlyRate / (1m - factor);
        }

        for (var k = 1; k <= n; k++)
        {
            var interest = flatInterest ? principal * monthlyRate : balance * monthlyRate;
            // The last instalment clears whatever rounding left behind.
            var principalPart = k == n
                ? balance
                : Math.Round(annuity is { } a ? a - interest : principal / n, 2, MidpointRounding.AwayFromZero);

            if (k == 1) interest += graceInterest;
            instalments.Add(new RhshfInstalment(
                GraceMonths + k, principalPart, Math.Round(interest, 2, MidpointRounding.AwayFromZero)));
            balance -= principalPart;
        }

        return instalments;
    }

    private static string S(int count) => count == 1 ? "" : "s";
}

/// <summary>One estimated instalment: the month it falls due, counted from disbursement.</summary>
public sealed record RhshfInstalment(int Month, decimal Principal, decimal Interest)
{
    public decimal Total => Principal + Interest;
}

/// <summary>Reads the season from the portal's session code.</summary>
public static class RhshfSeasonReader
{
    private static readonly Regex Words = new("[A-Z]+", RegexOptions.Compiled);

    /// <summary>
    /// Dry or Wet when the code carries that word ("2026-DRY-S5"); Unknown when it carries neither,
    /// or both. A whole word only, so a code that merely contains the letters is not read as a season.
    /// The session name is not consulted: names on TEST include "FYP-YOKRI" and "Config Probe", while
    /// every code has carried the season, and the portal team confirmed it always will.
    /// </summary>
    public static RhshfSeason FromSessionCode(string? sessionCode)
    {
        if (string.IsNullOrWhiteSpace(sessionCode))
            return RhshfSeason.Unknown;

        var words = Words.Matches(sessionCode.ToUpperInvariant()).Select(m => m.Value).ToHashSet();
        var dry = words.Contains("DRY");
        var wet = words.Contains("WET");
        return dry == wet ? RhshfSeason.Unknown : dry ? RhshfSeason.Dry : RhshfSeason.Wet;
    }

    public static string Label(RhshfSeason season) => season switch
    {
        RhshfSeason.Dry => "Dry season",
        RhshfSeason.Wet => "Wet season",
        _ => "Season not known",
    };
}
