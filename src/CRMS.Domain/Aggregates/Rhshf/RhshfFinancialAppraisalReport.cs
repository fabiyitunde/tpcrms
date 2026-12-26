using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// The Credit Officer's structured financial appraisal for one cycle. Replaces the free-text note
/// that was previously the entire appraisal record (RhshfAppraisal carried an outcome enum and a
/// nullable string — nothing else).
///
/// Two deliberate departures from NampFinancialAppraisalReport:
///
/// 1. Keyed per CYCLE, not one-per-case. NAMP's unique index on NampApplicationId means a case
///    returned to the applicant and re-appraised silently overwrites its prior appraisal. RH-SHF
///    cases round-trip to the FAC by design, so each cycle keeps its own record.
///
/// 2. Computed figures are derived here from the captured inputs, never accepted from the caller.
///    NAMP's handler stores whatever the browser posts, so a tampered or stale client can persist
///    metrics that don't follow from the inputs beside them.
///
/// Two models have been used. <see cref="ModelVersion"/> 1 was the CRMS's own crop-economics
/// framework (five gates: DSCR, gross margin, IRR, yield and price headroom). Version 2, from
/// 2026-11-30, is BOA's credit appraisal calculator (RhshfViabilityCalculator.ComputeBankModel)
/// with its six acceptance criteria. Every save now produces version 2; version 1 reports are read
/// back as they were saved and never recomputed.
/// </summary>
public class RhshfFinancialAppraisalReport : Entity
{
    public const int CrmsModel = 1;
    public const int BankModel = 2;

    public Guid RhshfCreditProfileId { get; private set; }
    public int CycleNumber { get; private set; }
    public Guid PreparedByUserId { get; private set; }
    public DateTime SavedAt { get; private set; }
    public int ModelVersion { get; private set; } = CrmsModel;

    // ── Officer-captured assumptions ──────────────────────────────────────
    /// <summary>Version 1 only. Version 2 captures field costs per hectare instead.</summary>
    public decimal OwnProductionCost { get; private set; }
    /// <summary>Version 1 only. Version 2 captures management overheads instead.</summary>
    public decimal HarvestAndLogisticsCost { get; private set; }
    public int CycleMonths { get; private set; }
    /// <summary>The grace period the season gave the loan when this was saved. Null on appraisals
    /// saved before the season set the terms, which were repaid in one payment at the end.</summary>
    public int? GraceMonths { get; private set; }
    public decimal InterestRatePercent { get; private set; }

    /// <summary>How the loan this appraisal was saved on is repaid.</summary>
    public RhshfRepaymentPlan RepaymentPlanStated() => GraceMonths is { } grace
        ? new RhshfRepaymentPlan(RhshfSeason.Unknown, CycleMonths, grace)
        : RhshfRepaymentPlan.SinglePayment(RhshfSeason.Unknown, CycleMonths);

    /// <summary>Basis for the yield/price assumptions — off-take agreement, prior season, extension advice.</summary>
    public string? AssumptionBasisNote { get; private set; }

    // Version 2 inputs
    public decimal? FieldOpCostPerHectare { get; private set; }
    public decimal? ManagementOverheads { get; private set; }
    public decimal? AggregationLossPercent { get; private set; }
    public decimal? BankChargesPercent { get; private set; }
    /// <summary>The FAC's highest annual revenue on its captured financial statements, when the
    /// appraisal was saved. Null when none had been captured.</summary>
    public decimal? PeakTurnover { get; private set; }
    public int? PeakTurnoverYear { get; private set; }
    /// <summary>The core banking product's upfront charges on this loan amount, for information.</summary>
    public decimal? UpfrontFees { get; private set; }

    // ── Computed (server-side, from the captured inputs + farm plans) ─────
    public decimal GrossRevenue { get; private set; }
    public decimal FinancedInputCost { get; private set; }
    /// <summary>Costs the borrower funds itself. Version 2: field costs + overheads + bank charges.</summary>
    public decimal OwnCashCosts { get; private set; }
    public decimal InterestCharge { get; private set; }
    public decimal TotalCost { get; private set; }
    public decimal AmountDueAtHarvest { get; private set; }
    public decimal CashAvailableForDebtService { get; private set; }
    /// <summary>Version 2: net project profit.</summary>
    public decimal GrossMargin { get; private set; }
    public decimal GrossMarginPercent { get; private set; }
    public decimal Dscr { get; private set; }
    public decimal NetReturnToFarmer { get; private set; }
    public decimal? Irr { get; private set; }
    public decimal NetPresentValue { get; private set; }

    public decimal TotalHectares { get; private set; }
    public decimal BlendedYieldKgPerHectare { get; private set; }
    public decimal BlendedPricePerKg { get; private set; }
    public decimal? BreakEvenYieldKgPerHectare { get; private set; }
    public decimal? BreakEvenPricePerKg { get; private set; }
    public decimal? YieldHeadroomPercent { get; private set; }
    public decimal? PriceHeadroomPercent { get; private set; }

    // Version 2 figures
    public decimal? GrossOutputKg { get; private set; }
    public decimal? NetMarketableKg { get; private set; }
    public decimal? FieldCosts { get; private set; }
    public decimal? DirectProjectCost { get; private set; }
    public decimal? BankCharges { get; private set; }
    public decimal? RevenueCoverage { get; private set; }
    public decimal? Bcr { get; private set; }
    public decimal? LoanToTurnoverPercent { get; private set; }
    public decimal? BorrowerEquity { get; private set; }
    public decimal? EquityPercent { get; private set; }
    public RhshfAppraisalVerdict? SuggestedVerdict { get; private set; }

    // ── Thresholds in force when this appraisal was taken ─────────────────
    // Snapshotted so a historical report can be read back against the policy of its own time.
    public decimal ThresholdMinDscr { get; private set; }
    public decimal ThresholdMinGrossMarginPercent { get; private set; }
    public decimal ThresholdHurdleRatePercent { get; private set; }
    public decimal ThresholdMinYieldHeadroomPercent { get; private set; }
    public decimal ThresholdMinPriceHeadroomPercent { get; private set; }
    public decimal? ThresholdMinBorrowerEquityPercent { get; private set; }
    public decimal? ThresholdMaxLoanToPeakTurnoverPercent { get; private set; }
    public decimal? ThresholdObligorLimit { get; private set; }
    public decimal? ThresholdMinBcr { get; private set; }

    // ── Gate outcomes ─────────────────────────────────────────────────────
    public bool DscrPass { get; private set; }
    // Version 1 gates; version 2 still records them, as supporting figures.
    public bool GrossMarginPass { get; private set; }
    public bool IrrPass { get; private set; }
    public bool YieldHeadroomPass { get; private set; }
    public bool PriceHeadroomPass { get; private set; }
    // Version 2 gates
    public bool? EquityPass { get; private set; }
    public bool? TurnoverCapPass { get; private set; }
    public bool? ObligorPass { get; private set; }
    public bool? NpvPass { get; private set; }
    public bool? BcrPass { get; private set; }

    public bool IsBankModel => ModelVersion >= BankModel;

    /// <summary>The acceptance criteria this report was measured against, in order, each with the
    /// figure reached and the bar it had to clear.</summary>
    public IReadOnlyList<RhshfAppraisalGate> Gates(string currency = "NGN") => IsBankModel
        ? RhshfAppraisalGate.BankGates(
            EquityPercent ?? 0m, 100m - (EquityPercent ?? 0m), LoanToTurnoverPercent, FinancedInputCost,
            NetPresentValue, Bcr ?? 0m, Dscr,
            EquityPass == true, TurnoverCapPass == true, ObligorPass == true, NpvPass == true, BcrPass == true, DscrPass,
            ThresholdMinBorrowerEquityPercent ?? 0m, ThresholdMaxLoanToPeakTurnoverPercent ?? 0m,
            ThresholdObligorLimit ?? 0m, ThresholdMinBcr ?? 0m, ThresholdMinDscr, ThresholdHurdleRatePercent, currency)
        : CrmsModelGates();

    /// <summary>The bank's limits as they stood when this report was saved. Null on a version 1
    /// report, which was not measured against them.</summary>
    public RhshfBankModelLimits? SnapshotLimits() => IsBankModel
        ? new RhshfBankModelLimits(
            ThresholdMinBorrowerEquityPercent ?? 0m, ThresholdMaxLoanToPeakTurnoverPercent ?? 0m,
            ThresholdObligorLimit ?? 0m, ThresholdMinBcr ?? 0m, ThresholdMinDscr, ThresholdHurdleRatePercent,
            BankChargesPercent ?? 0m)
        : null;

    /// <summary>What this report was computed from, against the farm plans given, so the credit
    /// paper can re-run the same model (sensitivity) or lay its figures out again (cash flow, P&amp;L).
    /// Null on a version 1 report. Re-running gives this report's own figures only while the farm
    /// plans and the loan amount are the ones it was saved on.</summary>
    public RhshfBankModelInputs? ModelInputs(IReadOnlyList<RhshfFarmPlan> farmPlans) => IsBankModel
        ? new RhshfBankModelInputs(
            farmPlans.Select(p => new RhshfCropLine(p.Hectares, p.ExpectedYieldKgPerHectare, p.ExpectedPricePerKg)).ToList(),
            FinancedInputCost, FieldOpCostPerHectare ?? 0m, ManagementOverheads ?? 0m, AggregationLossPercent ?? 0m,
            InterestRatePercent, CycleMonths, PeakTurnover, UpfrontFees ?? 0m, InterestCharge)
        : null;

    public bool AllGatesPass => Gates().All(g => g.Pass);
    public int GatesPassed => Gates().Count(g => g.Pass);
    public int GateCount => Gates().Count;

    /// <summary>Each failed gate, named with the figure it reached and the figure it needed, measured
    /// against the thresholds snapshotted on this report. Empty when every gate passed.</summary>
    public IReadOnlyList<string> FailedGateDescriptions() =>
        Gates().Where(g => !g.Pass).Select(g => g.Failure).ToList();

    private IReadOnlyList<RhshfAppraisalGate> CrmsModelGates() =>
    [
        new("DSCR", $"{Dscr:N2}", $"At least {ThresholdMinDscr:N2}", DscrPass,
            $"DSCR is {Dscr:N2} against a minimum of {ThresholdMinDscr:N2}"),
        new("Gross margin", $"{GrossMarginPercent:N1}%", $"At least {ThresholdMinGrossMarginPercent:N1}%", GrossMarginPass,
            $"gross margin is {GrossMarginPercent:N1}% against a minimum of {ThresholdMinGrossMarginPercent:N1}%"),
        // IRR is stored as a fraction (0.18 for 18%) and scaled here for display.
        new("IRR", Irr is null ? "n/a" : $"{Irr.Value * 100m:N1}%", $"At least {ThresholdHurdleRatePercent:N1}%", IrrPass,
            Irr is null
                ? "IRR cannot be computed from the projected cash flows (the series never turns positive)"
                : $"IRR is {Irr.Value * 100m:N1}% against a hurdle of {ThresholdHurdleRatePercent:N1}%"),
        new("Yield headroom", YieldHeadroomPercent is null ? "n/a" : $"{YieldHeadroomPercent.Value:N1}%",
            $"At least {ThresholdMinYieldHeadroomPercent:N1}%", YieldHeadroomPass,
            YieldHeadroomPercent is null
                ? "yield headroom cannot be computed (no break-even yield from the farm plan)"
                : $"yield headroom is {YieldHeadroomPercent.Value:N1}% against a minimum of {ThresholdMinYieldHeadroomPercent:N1}%"),
        new("Price headroom", PriceHeadroomPercent is null ? "n/a" : $"{PriceHeadroomPercent.Value:N1}%",
            $"At least {ThresholdMinPriceHeadroomPercent:N1}%", PriceHeadroomPass,
            PriceHeadroomPercent is null
                ? "price headroom cannot be computed (no break-even price from the farm plan)"
                : $"price headroom is {PriceHeadroomPercent.Value:N1}% against a minimum of {ThresholdMinPriceHeadroomPercent:N1}%"),
    ];

    // ── Officer conclusion ────────────────────────────────────────────────
    public RhshfRepaymentCapacityRating RepaymentCapacityRating { get; private set; }
    public RhshfCreditRecommendation CreditOfficerRecommendation { get; private set; }
    public string? SummaryNotes { get; private set; }
    /// <summary>Why the officer recommended Pass despite one or more failing gates. Required in that
    /// case — an override must be justified in writing, not just clicked.</summary>
    public string? OverrideJustification { get; private set; }

    protected RhshfFinancialAppraisalReport() { }

    public static Result<RhshfFinancialAppraisalReport> Create(
        Guid rhshfCreditProfileId, int cycleNumber, Guid preparedByUserId,
        RhshfAppraisalAssumptions assumptions, IReadOnlyList<RhshfFarmPlan> farmPlans, decimal financedInputCost,
        RhshfAppraisalThresholds thresholds,
        RhshfCreditRecommendation recommendation, string? summaryNotes, string? overrideJustification)
    {
        var report = new RhshfFinancialAppraisalReport
        {
            RhshfCreditProfileId = rhshfCreditProfileId,
            CycleNumber = cycleNumber,
            PreparedByUserId = preparedByUserId,
        };

        var result = report.Populate(
            preparedByUserId, assumptions, farmPlans, financedInputCost, thresholds,
            recommendation, summaryNotes, overrideJustification);

        return result.IsFailure
            ? Result.Failure<RhshfFinancialAppraisalReport>(result.Error)
            : Result.Success(report);
    }

    /// <summary>Re-saves the cycle's appraisal. A version 1 report becomes version 2.</summary>
    public Result Update(
        Guid preparedByUserId, RhshfAppraisalAssumptions assumptions,
        IReadOnlyList<RhshfFarmPlan> farmPlans, decimal financedInputCost,
        RhshfAppraisalThresholds thresholds,
        RhshfCreditRecommendation recommendation, string? summaryNotes, string? overrideJustification)
        => Populate(
            preparedByUserId, assumptions, farmPlans, financedInputCost, thresholds,
            recommendation, summaryNotes, overrideJustification);

    private Result Populate(
        Guid preparedByUserId, RhshfAppraisalAssumptions a,
        IReadOnlyList<RhshfFarmPlan> farmPlans, decimal financedInputCost,
        RhshfAppraisalThresholds thresholds,
        RhshfCreditRecommendation recommendation, string? summaryNotes, string? overrideJustification)
    {
        if (preparedByUserId == Guid.Empty)
            return Result.Failure("The preparing officer is required.");
        if (farmPlans.Count == 0)
            return Result.Failure("At least one farm plan (crop, hectares, yield, price) is required before appraising.");
        if (a.TenorMonths <= 0)
            return Result.Failure("The loan tenor in months must be greater than zero.");
        if (a.FieldOpCostPerHectare < 0 || a.ManagementOverheads < 0)
            return Result.Failure("Costs cannot be negative.");
        if (a.AggregationLossPercent is < 0 or >= 100)
            return Result.Failure("The aggregation loss allowance must be from 0% up to, but not including, 100%.");
        if (a.InterestRatePercent < 0)
            return Result.Failure("Interest rate cannot be negative.");

        var limits = thresholds.ToBankModelLimits();
        var r = RhshfViabilityCalculator.ComputeBankModel(
            new RhshfBankModelInputs(
                farmPlans.Select(p => new RhshfCropLine(p.Hectares, p.ExpectedYieldKgPerHectare, p.ExpectedPricePerKg)).ToList(),
                financedInputCost, a.FieldOpCostPerHectare, a.ManagementOverheads, a.AggregationLossPercent,
                a.InterestRatePercent, a.TenorMonths, a.PeakTurnover, a.UpfrontFees, a.EstimatedInterest),
            limits);

        // Thresholds are enforced, not decorative. NAMP lets an officer record Pass with every metric
        // failing; here an override is permitted but must carry a written justification naming the
        // figures it overrides.
        if (recommendation == RhshfCreditRecommendation.Pass && !r.AllGatesPass
            && string.IsNullOrWhiteSpace(overrideJustification))
        {
            var failed = r.Gates(limits, "NGN").Where(g => !g.Pass).Select(g => g.Failure).ToList();
            return Result.Failure(
                $"A Pass recommendation requires a written override justification, because "
                + $"{(failed.Count == 1 ? "this acceptance criterion failed" : $"these {failed.Count} acceptance criteria failed")}: "
                + string.Join("; ", failed) + ".");
        }

        ModelVersion = BankModel;
        PreparedByUserId = preparedByUserId;
        SavedAt = DateTime.UtcNow;

        OwnProductionCost = 0m;
        HarvestAndLogisticsCost = 0m;
        CycleMonths = a.TenorMonths;
        GraceMonths = a.GraceMonths;
        InterestRatePercent = a.InterestRatePercent;
        AssumptionBasisNote = a.AssumptionBasisNote;
        FieldOpCostPerHectare = a.FieldOpCostPerHectare;
        ManagementOverheads = a.ManagementOverheads;
        AggregationLossPercent = a.AggregationLossPercent;
        BankChargesPercent = limits.BankChargesPercent;
        PeakTurnover = a.PeakTurnover;
        PeakTurnoverYear = a.PeakTurnover.HasValue ? a.PeakTurnoverYear : null;
        UpfrontFees = r.UpfrontFees;

        GrossRevenue = r.GrossRevenue;
        FinancedInputCost = r.FinancedCost;
        OwnCashCosts = r.FieldCosts + r.Overheads + r.BankCharges;
        InterestCharge = r.Interest;
        TotalCost = r.DirectCost + r.Overheads + r.Interest + r.BankCharges;
        AmountDueAtHarvest = r.AmountDue;
        CashAvailableForDebtService = r.CashForDebtService;
        GrossMargin = r.NetProfit;
        GrossMarginPercent = r.GrossMarginPercent;
        Dscr = r.Dscr;
        NetReturnToFarmer = r.NetReturnToFarmer;
        Irr = r.Irr;
        NetPresentValue = r.Npv;

        TotalHectares = r.TotalHectares;
        BlendedYieldKgPerHectare = r.BlendedYieldKgPerHectare;
        BlendedPricePerKg = r.BlendedPricePerKg;
        BreakEvenYieldKgPerHectare = r.BreakEvenYieldKgPerHectare;
        BreakEvenPricePerKg = r.BreakEvenPricePerKg;
        YieldHeadroomPercent = r.YieldHeadroomPercent;
        PriceHeadroomPercent = r.PriceHeadroomPercent;

        GrossOutputKg = r.GrossOutputKg;
        NetMarketableKg = r.NetMarketableKg;
        FieldCosts = r.FieldCosts;
        DirectProjectCost = r.DirectCost;
        BankCharges = r.BankCharges;
        RevenueCoverage = r.RevenueCoverage;
        Bcr = r.Bcr;
        LoanToTurnoverPercent = r.LoanToTurnoverPercent;
        BorrowerEquity = r.BorrowerEquity;
        EquityPercent = r.EquityPercent;
        SuggestedVerdict = r.Verdict;

        ThresholdMinDscr = thresholds.MinDscr;
        ThresholdMinGrossMarginPercent = thresholds.MinGrossMarginPercent;
        ThresholdHurdleRatePercent = thresholds.HurdleRatePercent;
        ThresholdMinYieldHeadroomPercent = thresholds.MinYieldHeadroomPercent;
        ThresholdMinPriceHeadroomPercent = thresholds.MinPriceHeadroomPercent;
        ThresholdMinBorrowerEquityPercent = thresholds.MinBorrowerEquityPercent;
        ThresholdMaxLoanToPeakTurnoverPercent = thresholds.MaxLoanToPeakTurnoverPercent;
        ThresholdObligorLimit = thresholds.ObligorLimit;
        ThresholdMinBcr = thresholds.MinBcr;

        DscrPass = r.DscrPass;
        EquityPass = r.EquityPass;
        TurnoverCapPass = r.TurnoverCapPass;
        ObligorPass = r.ObligorPass;
        NpvPass = r.NpvPass;
        BcrPass = r.BcrPass;
        // Supporting figures against the old pass marks, recorded but no longer deciding.
        GrossMarginPass = r.GrossMarginPercent >= thresholds.MinGrossMarginPercent;
        IrrPass = r.Irr.HasValue && r.Irr.Value * 100m >= thresholds.HurdleRatePercent;
        YieldHeadroomPass = r.YieldHeadroomPercent is { } yh && yh >= thresholds.MinYieldHeadroomPercent;
        PriceHeadroomPass = r.PriceHeadroomPercent is { } ph && ph >= thresholds.MinPriceHeadroomPercent;

        RepaymentCapacityRating = RateCapacity(r.Dscr, thresholds.MinDscr);
        CreditOfficerRecommendation = recommendation;
        SummaryNotes = summaryNotes;
        OverrideJustification = r.AllGatesPass ? null : overrideJustification;

        return Result.Success();
    }

    /// <summary>Bands are relative to the configured minimum rather than absolute, so tightening
    /// policy moves the ratings with it instead of leaving them anchored to stale numbers.</summary>
    private static RhshfRepaymentCapacityRating RateCapacity(decimal dscr, decimal minDscr) => dscr switch
    {
        _ when dscr >= minDscr * 1.5m => RhshfRepaymentCapacityRating.Strong,
        _ when dscr >= minDscr => RhshfRepaymentCapacityRating.Adequate,
        _ when dscr >= 1.0m => RhshfRepaymentCapacityRating.Marginal,
        _ => RhshfRepaymentCapacityRating.Insufficient,
    };
}

/// <summary>Everything an appraisal is computed from besides the farm plans and the loan amount: the
/// officer's three assumptions, the product's terms, and what the FAC's statements and the product's
/// charges say.</summary>
public record RhshfAppraisalAssumptions(
    decimal FieldOpCostPerHectare,
    decimal ManagementOverheads,
    decimal AggregationLossPercent,
    int TenorMonths,
    decimal InterestRatePercent,
    decimal? PeakTurnover,
    int? PeakTurnoverYear,
    decimal UpfrontFees,
    string? AssumptionBasisNote,
    int? GraceMonths = null,
    // The repayment schedule's interest on the loan (RhshfProductTerms.EstimatedInterest).
    decimal? EstimatedInterest = null);
