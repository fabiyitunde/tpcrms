using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Queries;

public record GetRhshfFinancialAppraisalQuery(string Reference) : IRequest<ApplicationResult<RhshfFinancialAppraisalDto>>;

/// <summary>Farm plans, the saved appraisal (if any), and the thresholds in force — one round trip,
/// because the tab renders all three together.</summary>
public record RhshfFinancialAppraisalDto(
    List<RhshfFarmPlanDto> FarmPlans,
    RhshfAppraisalReportDto? Report,
    RhshfAppraisalThresholdsDto Thresholds,
    decimal TotalEopValue,
    string Currency)
{
    // What the live calculator needs besides the plans and thresholds. Read here so the screen and
    // the save use the same figures.
    public string CompanyName { get; init; } = string.Empty;
    public string RcNumber { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;
    public string Lga { get; init; } = string.Empty;
    public int? FarmerCount { get; init; }
    public decimal? PeakTurnover { get; init; }
    public int? PeakTurnoverYear { get; init; }
    /// <summary>Charges the EOP already finances, so the screen leaves them out of the upfront fees
    /// the same way the save does.</summary>
    public IReadOnlyList<(string Code, string Label)> FinancedCharges { get; init; } = [];
    /// <summary>The loan amount the appraisal tests: the Credit Officer's recommendation, else the EOP total.</summary>
    public decimal AmountUnderReview { get; init; }
    /// <summary>True when <see cref="AmountUnderReview"/> comes from a saved Loan Recommendation.</summary>
    public bool IsRecommendedAmount { get; init; }
    /// <summary>The saved appraisal tested a different amount from the one now under review.</summary>
    public bool IsOutOfDate { get; init; }
    /// <summary>Why the saved appraisal no longer tests the loan's current tenor and grace; null when it
    /// does. The interest is compared at Proceed and in the credit paper, where core banking is read.</summary>
    public string? TermsProblem { get; init; }
}

public record RhshfFarmPlanDto(
    Guid Id, string Crop, decimal Hectares, decimal ExpectedYieldKgPerHectare,
    decimal ExpectedPricePerKg, decimal ExpectedOutputKg, decimal ExpectedRevenue,
    Guid RecordedBy, string RecordedByName, DateTime RecordedAt);

public record RhshfAppraisalThresholdsDto(
    decimal MinDscr, decimal MinGrossMarginPercent, decimal HurdleRatePercent,
    decimal MinYieldHeadroomPercent, decimal MinPriceHeadroomPercent)
{
    public decimal MinBorrowerEquityPercent { get; init; } = RhshfAppraisalThresholds.DefaultMinBorrowerEquityPercent;
    public decimal MaxLoanToPeakTurnoverPercent { get; init; } = RhshfAppraisalThresholds.DefaultMaxLoanToPeakTurnoverPercent;
    public decimal ObligorLimit { get; init; } = RhshfAppraisalThresholds.DefaultObligorLimit;
    public decimal MinBcr { get; init; } = RhshfAppraisalThresholds.DefaultMinBcr;
    public decimal BankChargesPercent { get; init; } = RhshfAppraisalThresholds.DefaultBankChargesPercent;

    public decimal MinCurrentRatio { get; init; } = RhshfAppraisalThresholds.DefaultMinCurrentRatio;
    public decimal MinQuickRatio { get; init; } = RhshfAppraisalThresholds.DefaultMinQuickRatio;
    public decimal MinNetMarginPercent { get; init; } = RhshfAppraisalThresholds.DefaultMinNetMarginPercent;
    public decimal MaxGearing { get; init; } = RhshfAppraisalThresholds.DefaultMaxGearing;

    /// <summary>The credit paper prints the Minister's approval line from this loan amount; 0 always.</summary>
    public decimal MinisterApprovalThreshold { get; init; }

    public RhshfBankModelLimits ToLimits() => new(
        MinBorrowerEquityPercent, MaxLoanToPeakTurnoverPercent, ObligorLimit, MinBcr, MinDscr,
        HurdleRatePercent, BankChargesPercent);

    public static RhshfAppraisalThresholdsDto From(RhshfAppraisalThresholds t) =>
        new(t.MinDscr, t.MinGrossMarginPercent, t.HurdleRatePercent, t.MinYieldHeadroomPercent, t.MinPriceHeadroomPercent)
        {
            MinBorrowerEquityPercent = t.MinBorrowerEquityPercent,
            MaxLoanToPeakTurnoverPercent = t.MaxLoanToPeakTurnoverPercent,
            ObligorLimit = t.ObligorLimit,
            MinBcr = t.MinBcr,
            BankChargesPercent = t.BankChargesPercent,
            MinCurrentRatio = t.AccountsPassMarks.MinCurrentRatio,
            MinQuickRatio = t.AccountsPassMarks.MinQuickRatio,
            MinNetMarginPercent = t.AccountsPassMarks.MinNetMarginPercent,
            MaxGearing = t.AccountsPassMarks.MaxGearing,
            MinisterApprovalThreshold = t.MinisterApprovalThresholdOrDefault,
        };
}

public record RhshfAppraisalReportDto(
    Guid Id,
    int CycleNumber,
    Guid PreparedByUserId,
    string PreparedByName,
    DateTime SavedAt,
    // Captured
    decimal OwnProductionCost, decimal HarvestAndLogisticsCost, int CycleMonths, decimal InterestRatePercent,
    string? AssumptionBasisNote,
    // Computed
    decimal GrossRevenue, decimal FinancedInputCost, decimal OwnCashCosts, decimal InterestCharge,
    decimal TotalCost, decimal AmountDueAtHarvest, decimal CashAvailableForDebtService,
    decimal GrossMargin, decimal GrossMarginPercent, decimal Dscr, decimal NetReturnToFarmer,
    decimal? Irr, decimal NetPresentValue,
    decimal TotalHectares, decimal BlendedYieldKgPerHectare, decimal BlendedPricePerKg,
    decimal? BreakEvenYieldKgPerHectare, decimal? BreakEvenPricePerKg,
    decimal? YieldHeadroomPercent, decimal? PriceHeadroomPercent,
    // Gates
    bool DscrPass, bool GrossMarginPass, bool IrrPass, bool YieldHeadroomPass, bool PriceHeadroomPass,
    bool AllGatesPass, int GatesPassed,
    // Conclusion
    RhshfRepaymentCapacityRating RepaymentCapacityRating,
    RhshfCreditRecommendation CreditOfficerRecommendation,
    string? SummaryNotes,
    string? OverrideJustification)
{
    /// <summary>1 for the CRMS's original crop-economics model, 2 for the bank's calculator.</summary>
    public int ModelVersion { get; init; } = RhshfFinancialAppraisalReport.CrmsModel;
    /// <summary>The acceptance criteria this report was measured against, in order.</summary>
    public IReadOnlyList<RhshfAppraisalGate> Gates { get; init; } = [];
    public int GateCount => Gates.Count == 0 ? 5 : Gates.Count;
    /// <summary>The bank model's figures. Null on a version 1 report.</summary>
    public RhshfBankAppraisalDto? Bank { get; init; }

    /// <summary>Months at the start of the tenor with nothing to repay. Null on a report saved before
    /// the season set the terms (one payment at the end).</summary>
    public int? GraceMonths { get; init; }
    /// <summary>"6 months: no repayment for the first 4 months, then 2 monthly instalments (months 5
    /// and 6)".</summary>
    public string RepaymentTerms { get; init; } = string.Empty;

    /// <summary>The suggested outcome in words. Null on a version 1 report.</summary>
    public string? VerdictNarrative(string applicant, string currency) => Bank is not { } b ? null
        : RhshfAppraisalNarrative.For(
            b.Verdict, applicant, currency, FinancedInputCost, b.NetProfit, NetPresentValue, b.Bcr,
            b.RevenueCoverage, b.EquityPercent, b.LoanToTurnoverPercent, b.PeakTurnover,
            b.MaxFacilityAtTurnoverCap, b.MaxLoanToPeakTurnoverPercent,
            Gates.Where(g => !g.Pass).Select(g => g.Failure));
}

/// <summary>The figures only the bank's calculator produces, with the limits snapshotted on the report.</summary>
public record RhshfBankAppraisalDto(
    decimal FieldOpCostPerHectare, decimal ManagementOverheads, decimal AggregationLossPercent,
    decimal BankChargesPercent, decimal? PeakTurnover, int? PeakTurnoverYear, decimal UpfrontFees,
    decimal GrossOutputKg, decimal NetMarketableKg, decimal FieldCosts, decimal DirectProjectCost,
    decimal BankCharges, decimal NetProfit, decimal RevenueCoverage, decimal Bcr,
    decimal? LoanToTurnoverPercent, decimal BorrowerEquity, decimal EquityPercent, decimal CashAfterRepayment,
    RhshfAppraisalVerdict Verdict,
    decimal MinBorrowerEquityPercent, decimal MaxLoanToPeakTurnoverPercent, decimal ObligorLimit, decimal MinBcr,
    decimal HurdleRatePercent)
{
    public decimal DebtPercent => 100m - EquityPercent;
    public decimal ProjectCost => DirectProjectCost - FieldCosts + BorrowerEquity;
    /// <summary>Whether the cash left after repayment funds next season's field costs and overheads.
    /// Information only; see RhshfBankModelResult.CoversNextCycle.</summary>
    public bool CoversNextCycle => CashAfterRepayment >= BorrowerEquity;
    public decimal? MaxFacilityAtTurnoverCap =>
        PeakTurnover is > 0 ? Math.Round(PeakTurnover.Value * MaxLoanToPeakTurnoverPercent / 100m, 2) : null;
}

public class GetRhshfFinancialAppraisalHandler
    : IRequestHandler<GetRhshfFinancialAppraisalQuery, ApplicationResult<RhshfFinancialAppraisalDto>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfAppraisalThresholdsRepository _thresholdsRepo;
    private readonly IUserNameResolver _names;
    private readonly IRhshfFinancialStatementRepository _statements;
    private readonly ILoanProductRepository? _products;

    public GetRhshfFinancialAppraisalHandler(
        IRhshfCreditProfileRepository repo, IRhshfAppraisalThresholdsRepository thresholdsRepo, IUserNameResolver names,
        IRhshfFinancialStatementRepository statements, ILoanProductRepository? products = null)
    {
        _products = products;
        _repo = repo;
        _thresholdsRepo = thresholdsRepo;
        _names = names;
        _statements = statements;
    }

    public async Task<ApplicationResult<RhshfFinancialAppraisalDto>> Handle(
        GetRhshfFinancialAppraisalQuery request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<RhshfFinancialAppraisalDto>.Failure("Case not found.");

        var thresholds = await _thresholdsRepo.GetActiveAsync(ct);
        if (thresholds is null)
            return ApplicationResult<RhshfFinancialAppraisalDto>.Failure(
                "No active appraisal thresholds are configured. Set them in Admin > RH-SHF Appraisal Thresholds first.");

        var plans = profile.GetCurrentCycleFarmPlans();
        var report = profile.GetCurrentCycleFinancialAppraisal();

        var actorIds = plans.Select(p => p.RecordedBy).ToList();
        if (report is not null) actorIds.Add(report.PreparedByUserId);
        var names = await _names.ResolveManyAsync(actorIds, ct);
        string Name(Guid id) => names.TryGetValue(id, out var n) ? n : "—";

        var peak = Services.RhshfAppraisalFacts.PeakTurnover(await _statements.GetByProfileIdAsync(profile.Id, ct));

        var dto = new RhshfFinancialAppraisalDto(
            FarmPlans: plans.Select(p => new RhshfFarmPlanDto(
                p.Id, p.Crop, p.Hectares, p.ExpectedYieldKgPerHectare, p.ExpectedPricePerKg,
                p.ExpectedOutputKg, p.ExpectedRevenue, p.RecordedBy, Name(p.RecordedBy), p.RecordedAt)).ToList(),
            Report: report is null ? null : MapReport(report, Name(report.PreparedByUserId), profile.Currency),
            Thresholds: RhshfAppraisalThresholdsDto.From(thresholds),
            TotalEopValue: profile.TotalEopValue,
            Currency: profile.Currency)
        {
            CompanyName = profile.CompanyName,
            RcNumber = profile.RcNumber,
            State = profile.State,
            Lga = profile.Lga,
            FarmerCount = profile.FinancedFarmerCount ?? profile.FarmerCount,
            AmountUnderReview = profile.AmountUnderReview,
            IsRecommendedAmount = profile.CurrentRecommendedAmount is not null,
            IsOutOfDate = profile.IsFinancialAppraisalOutOfDate,
            TermsProblem = _products is null ? null
                : profile.FinancialAppraisalTermsProblem(
                    (await _products.GetActiveRhshfProductAsync(ct))?.RhshfRepaymentPlanFor(profile.Season), null),
            PeakTurnover = peak?.Amount,
            PeakTurnoverYear = peak?.Year,
            FinancedCharges = Services.RhshfFinancedChargeMatcher.FinancedBy(profile),
        };

        return ApplicationResult<RhshfFinancialAppraisalDto>.Success(dto);
    }

    private static RhshfAppraisalReportDto MapReport(RhshfFinancialAppraisalReport r, string preparedBy, string currency) =>
        new(r.Id, r.CycleNumber, r.PreparedByUserId, preparedBy, r.SavedAt,
            r.OwnProductionCost, r.HarvestAndLogisticsCost, r.CycleMonths, r.InterestRatePercent,
            r.AssumptionBasisNote,
            r.GrossRevenue, r.FinancedInputCost, r.OwnCashCosts, r.InterestCharge,
            r.TotalCost, r.AmountDueAtHarvest, r.CashAvailableForDebtService,
            r.GrossMargin, r.GrossMarginPercent, r.Dscr, r.NetReturnToFarmer,
            r.Irr, r.NetPresentValue,
            r.TotalHectares, r.BlendedYieldKgPerHectare, r.BlendedPricePerKg,
            r.BreakEvenYieldKgPerHectare, r.BreakEvenPricePerKg,
            r.YieldHeadroomPercent, r.PriceHeadroomPercent,
            r.DscrPass, r.GrossMarginPass, r.IrrPass, r.YieldHeadroomPass, r.PriceHeadroomPass,
            r.AllGatesPass, r.GatesPassed,
            r.RepaymentCapacityRating, r.CreditOfficerRecommendation,
            r.SummaryNotes, r.OverrideJustification)
        {
            ModelVersion = r.ModelVersion,
            Gates = r.Gates(currency),
            GraceMonths = r.GraceMonths,
            RepaymentTerms = r.RepaymentPlanStated().Describe(),
            Bank = !r.IsBankModel ? null : new RhshfBankAppraisalDto(
                r.FieldOpCostPerHectare ?? 0m, r.ManagementOverheads ?? 0m, r.AggregationLossPercent ?? 0m,
                r.BankChargesPercent ?? 0m, r.PeakTurnover, r.PeakTurnoverYear, r.UpfrontFees ?? 0m,
                r.GrossOutputKg ?? 0m, r.NetMarketableKg ?? 0m, r.FieldCosts ?? 0m, r.DirectProjectCost ?? 0m,
                r.BankCharges ?? 0m, r.GrossMargin, r.RevenueCoverage ?? 0m, r.Bcr ?? 0m,
                r.LoanToTurnoverPercent, r.BorrowerEquity ?? 0m, r.EquityPercent ?? 0m,
                r.CashAvailableForDebtService - r.AmountDueAtHarvest,
                r.SuggestedVerdict ?? RhshfAppraisalVerdict.NotRecommended,
                r.ThresholdMinBorrowerEquityPercent ?? 0m, r.ThresholdMaxLoanToPeakTurnoverPercent ?? 0m,
                r.ThresholdObligorLimit ?? 0m, r.ThresholdMinBcr ?? 0m, r.ThresholdHurdleRatePercent),
        };
}
