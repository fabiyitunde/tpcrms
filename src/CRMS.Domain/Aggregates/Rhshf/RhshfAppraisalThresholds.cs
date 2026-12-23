using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// Admin-configurable PASS/FAIL thresholds for the viability framework.
///
/// NAMP hard-codes its equivalents as literals inside Detail.razor (15% hurdle, 5-year window,
/// equity 25%/15%, tenor 36/60, fallback rate 9%) — while the on-screen footnote claims equity is
/// "locked to the NAMP loan product", which it is not. Credit policy parameters belong in data the
/// bank can change, not in a view file.
///
/// Single active row, edited in place from Admin > RH-SHF Appraisal Thresholds. Each appraisal
/// snapshots the values it was measured against, so an older report still reads back against the
/// policy of its own time.
/// </summary>
public class RhshfAppraisalThresholds : AggregateRoot
{
    // Defaults from BOA's credit appraisal calculator (2026-11-30), as the bank confirmed them on
    // 2026-11-30 (DSCR above 1.0, bank charges 0.3% for all cases). Used by the
    // seeder for a new environment and to back-fill an existing row, never to overwrite a value.
    public const decimal DefaultMinDscr = 1.0m;
    public const decimal DefaultMinBorrowerEquityPercent = 20m;
    public const decimal DefaultMaxLoanToPeakTurnoverPercent = 200m;
    public const decimal DefaultObligorLimit = 10_000_000_000m;
    public const decimal DefaultMinBcr = 1.0m;
    public const decimal DefaultBankChargesPercent = 0.3m;

    /// <summary>Minimum debt service coverage ratio. Cash available at harvest ÷ amount due.</summary>
    public decimal MinDscr { get; private set; }

    /// <summary>Discount rate for NPV. Also the bar the IRR is shown against.</summary>
    public decimal HurdleRatePercent { get; private set; }

    /// <summary>Borrower equity (field costs and overheads) as a minimum share of total project cost.</summary>
    public decimal MinBorrowerEquityPercent { get; private set; }

    /// <summary>The loan as a maximum percentage of the FAC's highest annual turnover.</summary>
    public decimal MaxLoanToPeakTurnoverPercent { get; private set; }

    /// <summary>Single obligor exposure cap, in naira.</summary>
    public decimal ObligorLimit { get; private set; }

    /// <summary>Minimum benefit-cost ratio.</summary>
    public decimal MinBcr { get; private set; }

    /// <summary>Bank charges on sales proceeds, as a percentage of gross revenue. An assumption of
    /// the model rather than a pass mark, but policy all the same.</summary>
    public decimal BankChargesPercent { get; private set; }

    // ── Supporting figures, shown on the appraisal but no longer pass marks ──
    // The bank's calculator replaced these as acceptance criteria. Kept because older appraisals
    // were measured against them and the screen still shows how far each sits from them.
    public decimal MinGrossMarginPercent { get; private set; }
    public decimal MinYieldHeadroomPercent { get; private set; }
    public decimal MinPriceHeadroomPercent { get; private set; }

    // ── Audited accounts pass marks (December 2026) ──
    // Flags beside each year on the Financial Analysis tab, never an automatic decline. Null means
    // the default, so rows from before these existed need no back-fill and a changed default reaches
    // every environment nobody has customised.
    public const decimal DefaultMinCurrentRatio = 1.0m;
    public const decimal DefaultMinQuickRatio = 0.8m;
    public const decimal DefaultMinNetMarginPercent = 0m;
    public const decimal DefaultMaxGearing = 2.0m;

    public decimal? MinCurrentRatio { get; private set; }
    public decimal? MinQuickRatio { get; private set; }
    /// <summary>Net margin must be above this; at the default of 0, the FAC must be profitable.</summary>
    public decimal? MinNetMarginPercent { get; private set; }
    /// <summary>Total debt ÷ net worth may be at most this.</summary>
    public decimal? MaxGearing { get; private set; }

    public RhshfAccountsPassMarks AccountsPassMarks => new(
        MinCurrentRatio ?? DefaultMinCurrentRatio, MinQuickRatio ?? DefaultMinQuickRatio,
        MinNetMarginPercent ?? DefaultMinNetMarginPercent, MaxGearing ?? DefaultMaxGearing);

    public Result SetAccountsPassMarks(decimal minCurrentRatio, decimal minQuickRatio, decimal minNetMarginPercent, decimal maxGearing)
    {
        if (minCurrentRatio < 0 || minQuickRatio < 0)
            return Result.Failure("The liquidity pass marks cannot be negative.");
        if (minNetMarginPercent is <= -100 or >= 100)
            return Result.Failure("The net margin pass mark must be between -100% and 100%.");
        if (maxGearing <= 0)
            return Result.Failure("The gearing limit must be greater than zero.");

        MinCurrentRatio = minCurrentRatio == DefaultMinCurrentRatio ? null : minCurrentRatio;
        MinQuickRatio = minQuickRatio == DefaultMinQuickRatio ? null : minQuickRatio;
        MinNetMarginPercent = minNetMarginPercent == DefaultMinNetMarginPercent ? null : minNetMarginPercent;
        MaxGearing = maxGearing == DefaultMaxGearing ? null : maxGearing;
        return Result.Success();
    }

    /// <summary>The loan amount from which the credit paper prints the line for the Hon. Minister's
    /// approval. Null is the default of 0, so the line is always printed (as on both sample papers)
    /// until BOA gives the threshold.</summary>
    public decimal? MinisterApprovalThreshold { get; private set; }

    public decimal MinisterApprovalThresholdOrDefault => MinisterApprovalThreshold ?? 0m;

    public Result SetMinisterApprovalThreshold(decimal amount)
    {
        if (amount < 0)
            return Result.Failure("The Minister's approval threshold cannot be negative.");
        MinisterApprovalThreshold = amount == 0 ? null : amount;
        return Result.Success();
    }

    public bool IsActive { get; private set; }

    protected RhshfAppraisalThresholds() { }

    public static Result<RhshfAppraisalThresholds> Create(
        decimal minDscr, decimal minGrossMarginPercent, decimal hurdleRatePercent,
        decimal minYieldHeadroomPercent, decimal minPriceHeadroomPercent,
        decimal minBorrowerEquityPercent = DefaultMinBorrowerEquityPercent,
        decimal maxLoanToPeakTurnoverPercent = DefaultMaxLoanToPeakTurnoverPercent,
        decimal obligorLimit = DefaultObligorLimit,
        decimal minBcr = DefaultMinBcr,
        decimal bankChargesPercent = DefaultBankChargesPercent)
    {
        var thresholds = new RhshfAppraisalThresholds { IsActive = true };
        var result = thresholds.Update(
            minDscr, hurdleRatePercent, minBorrowerEquityPercent, maxLoanToPeakTurnoverPercent,
            obligorLimit, minBcr, bankChargesPercent,
            minGrossMarginPercent, minYieldHeadroomPercent, minPriceHeadroomPercent);

        return result.IsFailure
            ? Result.Failure<RhshfAppraisalThresholds>(result.Error)
            : Result.Success(thresholds);
    }

    public Result Update(
        decimal minDscr, decimal hurdleRatePercent, decimal minBorrowerEquityPercent,
        decimal maxLoanToPeakTurnoverPercent, decimal obligorLimit, decimal minBcr, decimal bankChargesPercent,
        decimal minGrossMarginPercent, decimal minYieldHeadroomPercent, decimal minPriceHeadroomPercent)
    {
        if (minDscr <= 0)
            return Result.Failure("Minimum DSCR must be greater than zero.");
        if (hurdleRatePercent < 0)
            return Result.Failure("The discount rate cannot be negative.");
        if (minBorrowerEquityPercent is < 0 or >= 100)
            return Result.Failure("Minimum borrower equity must be from 0% up to, but not including, 100%.");
        if (maxLoanToPeakTurnoverPercent <= 0)
            return Result.Failure("The loan-to-turnover cap must be greater than zero.");
        if (obligorLimit <= 0)
            return Result.Failure("The single obligor limit must be greater than zero.");
        if (minBcr < 0)
            return Result.Failure("Minimum BCR cannot be negative.");
        if (bankChargesPercent is < 0 or >= 100)
            return Result.Failure("Bank charges must be from 0% up to, but not including, 100% of revenue.");

        MinDscr = minDscr;
        HurdleRatePercent = hurdleRatePercent;
        MinBorrowerEquityPercent = minBorrowerEquityPercent;
        MaxLoanToPeakTurnoverPercent = maxLoanToPeakTurnoverPercent;
        ObligorLimit = obligorLimit;
        MinBcr = minBcr;
        BankChargesPercent = bankChargesPercent;
        MinGrossMarginPercent = minGrossMarginPercent;
        MinYieldHeadroomPercent = minYieldHeadroomPercent;
        MinPriceHeadroomPercent = minPriceHeadroomPercent;
        return Result.Success();
    }

    /// <summary>
    /// Fills the bank-model limits a row seeded before 2026-11-30 does not have, and moves the
    /// minimum DSCR from the original placeholder to the bank's figure — but only while it is still
    /// that placeholder on a row nobody has edited. Returns whether anything changed.
    /// </summary>
    public bool BackfillBankModelDefaults()
    {
        var changed = false;
        if (MinBorrowerEquityPercent == 0) { MinBorrowerEquityPercent = DefaultMinBorrowerEquityPercent; changed = true; }
        if (MaxLoanToPeakTurnoverPercent == 0) { MaxLoanToPeakTurnoverPercent = DefaultMaxLoanToPeakTurnoverPercent; changed = true; }
        if (ObligorLimit == 0) { ObligorLimit = DefaultObligorLimit; changed = true; }
        if (MinBcr == 0) { MinBcr = DefaultMinBcr; changed = true; }
        if (BankChargesPercent == 0) { BankChargesPercent = DefaultBankChargesPercent; changed = true; }
        if (MinDscr is 1.25m or 1.20m && ModifiedAt is null) { MinDscr = DefaultMinDscr; changed = true; }
        return changed;
    }

    public RhshfBankModelLimits ToBankModelLimits() => new(
        MinBorrowerEquityPercent, MaxLoanToPeakTurnoverPercent, ObligorLimit, MinBcr, MinDscr,
        HurdleRatePercent, BankChargesPercent);

    public void Deactivate() => IsActive = false;
}
