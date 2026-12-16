using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Services;

/// <summary>
/// An RH-SHF loan's terms: rate, interest method and fees as the core banking product defines them,
/// and the tenor and grace period the case's season sets. One source for the appraisal, the offer
/// letter and the booking, so the letter the FAC signs describes the loan core banking actually books.
/// Grandbai's version 4 said six months (the officer's cycle length) while the product booked nine —
/// that is what this exists to prevent.
/// </summary>
public record RhshfProductTerms(
    int ProductId,
    string ProductName,
    decimal AnnualRatePercent,
    RhshfRepaymentPlan Plan,
    string InterestType,
    string AmortizationType,
    IReadOnlyList<FineractLoanProductCharge> Charges)
{
    public int TenorMonths => Plan.TenorMonths;
    public int GraceMonths => Plan.GraceMonths;
    public int NumberOfRepayments => Plan.InstalmentCount;

    public bool IsFlat => InterestType.Contains("flat", StringComparison.OrdinalIgnoreCase);
    public bool IsEqualInstalments => !AmortizationType.Contains("principal", StringComparison.OrdinalIgnoreCase);

    /// <summary>Each instalment as the CRMS estimates it. Core banking charges daily from the actual
    /// disbursement date, so the booked figures move by a few days' interest either way.</summary>
    public IReadOnlyList<RhshfInstalment> EstimatedSchedule(decimal principal)
        => Plan.Estimate(principal, AnnualRatePercent, IsFlat, IsEqualInstalments);

    /// <summary>What a loan of <paramref name="principal"/> costs in interest over the full tenor, as
    /// an estimate.</summary>
    public decimal EstimatedInterest(decimal principal) => EstimatedSchedule(principal).Sum(i => i.Interest);
}

public class RhshfProductTermsResolver
{
    private readonly ILoanProductRepository _loanProductRepo;
    private readonly IFineractDirectService _fineract;

    public RhshfProductTermsResolver(ILoanProductRepository loanProductRepo, IFineractDirectService fineract)
    {
        _loanProductRepo = loanProductRepo;
        _fineract = fineract;
    }

    /// <summary>
    /// The terms for a case in <paramref name="season"/>, read live from core banking. Fails — never
    /// guesses — when the season is not known, no product is configured, core banking does not
    /// answer, or the product cannot book the season's plan.
    /// </summary>
    public async Task<Result<RhshfProductTerms>> ResolveAsync(RhshfSeason season, CancellationToken ct = default)
    {
        var product = await _loanProductRepo.GetActiveRhshfProductAsync(ct);
        if (product?.FineractProductId is not { } productId || productId <= 0)
            return Result.Failure<RhshfProductTerms>(
                "No active RH-SHF loan product is linked to core banking. Set it up in Admin > Products first.");

        if (product.RhshfRepaymentPlanFor(season) is not { } plan)
            return Result.Failure<RhshfProductTerms>(SeasonUnknown);

        // The single-product read, not the catalogue: core banking leaves charges out of the list,
        // and the terms carry the fees the letter states.
        var match = await _fineract.GetLoanProductAsync(productId, ct);
        if (match.IsFailure)
            return Result.Failure<RhshfProductTerms>(
                $"Could not read the RH-SHF product from core banking: {match.Error}");

        return Build(match.Value, plan);
    }

    public const string SeasonUnknown =
        "This case's session code names neither the dry nor the wet season, so its tenor is not known. "
        + "Set the season on the case first.";

    /// <summary>Public so a caller holding the product already can reuse it without a second call.</summary>
    public static Result<RhshfProductTerms> Build(FineractLoanProduct product, RhshfRepaymentPlan plan)
    {
        if (!product.RepaymentFrequencyType.StartsWith("Month", StringComparison.OrdinalIgnoreCase))
            return Result.Failure<RhshfProductTerms>(
                $"The core banking product repays every {product.RepaymentEvery} {product.RepaymentFrequencyType}; "
                + "the CRMS expects a tenor counted in months.");

        // Checked here rather than left to booking: an offer must not promise a schedule the product
        // cannot book (CRMSQA#2, where the letter said one payment and the loan was booked in six).
        if (product.CannotBookMonthlyWithGrace(plan.TenorMonths, plan.GraceMonths) is { } refusal)
            return Result.Failure<RhshfProductTerms>(refusal);

        return Result.Success(new RhshfProductTerms(
            product.Id,
            product.Name,
            product.AnnualInterestRate,
            plan,
            product.InterestType,
            product.AmortizationType,
            product.ProductCharges));
    }
}
