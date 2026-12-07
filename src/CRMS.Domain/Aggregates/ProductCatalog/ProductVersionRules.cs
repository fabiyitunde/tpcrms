using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.ProductCatalog;

/// <summary>
/// The checks a product version must pass before anyone can approve it (CRMS-LR-002). Generic: nothing
/// here knows about RH-SHF, CPF or NAPEIFP (AC-05). Programme rules live in the programme mappings.
/// </summary>
public static class ProductVersionRules
{
    /// <summary>Channels a product may permit. <see cref="RepaymentChannel.Unknown"/> is what the
    /// read-back records when core banking does not say; it is never a channel a product offers.</summary>
    public static readonly IReadOnlySet<RepaymentChannel> PermittedChannels = new HashSet<RepaymentChannel>
    {
        RepaymentChannel.StandingInstruction, RepaymentChannel.Teller, RepaymentChannel.GrainOffset, RepaymentChannel.Api,
    };

    public static Result ValidateTerms(ProductVersionTerms terms, ProductTermsSnapshot coreBanking, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(terms.ApprovalReference))
            return Result.Failure("Give the approval reference (the committee or product approval this version carries out).");
        if (!Enum.IsDefined(terms.Category))
            return Result.Failure("Choose a product category.");
        if (terms.EligibleBorrowerTypes is null || terms.EligibleBorrowerTypes.Count == 0)
            return Result.Failure("Choose at least one borrower type the product may lend to.");
        if (terms.EligibleBorrowerTypes.Any(t => !Enum.IsDefined(t)))
            return Result.Failure("One of the borrower types is not recognised.");

        // CP-17: a channel the bank cannot collect through is refused, not stored.
        if (terms.RepaymentChannels is null || terms.RepaymentChannels.Count == 0)
            return Result.Failure("Choose at least one repayment channel.");
        var badChannel = terms.RepaymentChannels.FirstOrDefault(c => !PermittedChannels.Contains(c));
        if (terms.RepaymentChannels.Any(c => !PermittedChannels.Contains(c)))
            return Result.Failure($"\"{badChannel}\" is not a repayment channel a product can permit. " +
                $"Choose from: {string.Join(", ", PermittedChannels)}.");

        var currency = (terms.Currency ?? string.Empty).Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
            return Result.Failure("The currency must be a three-letter code such as NGN.");
        if (!string.Equals(currency, coreBanking.Currency, StringComparison.Ordinal))
            return Result.Failure($"The version's currency ({currency}) is not the core banking product's ({coreBanking.Currency}).");

        if (terms.MinAmount <= 0)
            return Result.Failure("The minimum amount must be more than zero.");
        if (terms.MaxAmount < terms.MinAmount)
            return Result.Failure("The maximum amount cannot be less than the minimum amount.");
        if (coreBanking.MaxPrincipal > 0 && (terms.MinAmount < coreBanking.MinPrincipal || terms.MaxAmount > coreBanking.MaxPrincipal))
            return Result.Failure(
                $"The amounts must lie within what the core banking product books ({coreBanking.MinPrincipal:N2} to {coreBanking.MaxPrincipal:N2}).");

        // CP-18: tenor and grace must make a loan that can be repaid.
        if (terms.MinTenorMonths <= 0)
            return Result.Failure("The minimum tenor must be at least one month.");
        if (terms.MaxTenorMonths < terms.MinTenorMonths)
            return Result.Failure("The maximum tenor cannot be less than the minimum tenor.");
        if (terms.GraceMonths < 0)
            return Result.Failure("The grace period cannot be negative.");
        if (terms.GraceMonths >= terms.MinTenorMonths)
            return Result.Failure(
                $"A grace period of {terms.GraceMonths} months leaves no time to repay within the minimum tenor of {terms.MinTenorMonths} months. " +
                "The grace period must be shorter than the minimum tenor.");
        var cbsTenor = CoreBankingTenorMonths(coreBanking);
        if (cbsTenor is { } fixedTenor && (fixedTenor < terms.MinTenorMonths || fixedTenor > terms.MaxTenorMonths))
            return Result.Failure(
                $"The core banking product books {fixedTenor} months, outside the version's tenor of {terms.MinTenorMonths} to {terms.MaxTenorMonths} months.");

        // AP-09, SEC-10: no backdating, which would change the terms of days already traded.
        if (terms.EffectiveFrom < today)
            return Result.Failure("A version cannot start on a date that has passed.");
        if (terms.EffectiveTo is { } to && to < terms.EffectiveFrom)
            return Result.Failure("The end date cannot be before the start date.");

        if (!coreBanking.IsActive)
            return Result.Failure("The core banking product is closed, so no version can be built on it.");
        return Result.Success();
    }

    /// <summary>The tenor the core banking product books by default, in months; null when its
    /// frequency is not in months or weeks (then core banking's own limits apply).</summary>
    public static int? CoreBankingTenorMonths(ProductTermsSnapshot cbs)
    {
        var every = Math.Max(cbs.RepaymentEvery, 1);
        var repayments = Math.Max(cbs.DefaultNumberOfRepayments, 1);
        var freq = cbs.RepaymentFrequency.Trim().ToLowerInvariant();
        if (freq.StartsWith("month")) return every * repayments;
        return null;
    }

    /// <summary>
    /// CP-05, SEC-02, SEC-03: a new version may not overlap any approved one, except that the Active
    /// version is closed the day before the new one starts (the explicit policy). It may not start on or
    /// before a version already in force, nor before the Active version when that one is still to start.
    /// </summary>
    public static Result CheckOverlap(DateOnly from, DateOnly? to, IEnumerable<LoanProductVersion> existing, DateOnly today)
    {
        var approved = existing.Where(v => v.IsApproved).ToList();
        var active = approved.FirstOrDefault(v => v.Status == ProductVersionStatus.Active);
        if (active is not null)
        {
            var activeStarted = active.EffectiveFrom <= today;
            if (activeStarted ? from <= active.EffectiveFrom : from < active.EffectiveFrom)
                return Result.Failure(
                    $"Version {active.VersionNumber} is in force from {active.EffectiveFrom:dd MMM yyyy}. A new version must start after it; " +
                    "it then takes over from its start date.");
        }

        foreach (var v in approved.Where(v => v.Status != ProductVersionStatus.Active))
        {
            if (v.EffectiveTo is { } vTo && vTo < v.EffectiveFrom)
                continue; // replaced before it ever started; covers no day
            var overlaps = from <= (v.EffectiveTo ?? DateOnly.MaxValue) && (to ?? DateOnly.MaxValue) >= v.EffectiveFrom;
            if (overlaps)
                return Result.Failure(
                    $"The dates overlap version {v.VersionNumber} ({v.EffectiveFrom:dd MMM yyyy} to " +
                    $"{(v.EffectiveTo is { } t ? t.ToString("dd MMM yyyy") : "open")}), which is {v.Status.ToString().ToLowerInvariant()}. " +
                    "Two versions can never govern the same day.");
        }
        return Result.Success();
    }

    /// <summary>The single approved version that governs <paramref name="date"/>, or null. More than one
    /// is a broken invariant, reported rather than resolved by picking one.</summary>
    public static Result<LoanProductVersion?> InForce(IEnumerable<LoanProductVersion> versions, DateOnly date)
    {
        var covering = versions.Where(v => v.CoversDate(date)).ToList();
        return covering.Count switch
        {
            0 => Result.Success<LoanProductVersion?>(null),
            1 => Result.Success<LoanProductVersion?>(covering[0]),
            _ => Result.Failure<LoanProductVersion?>(
                $"Versions {string.Join(" and ", covering.Select(v => v.VersionNumber))} both claim {date:dd MMM yyyy}. " +
                "Nothing can be offered or booked on this product until an administrator corrects it."),
        };
    }
}
