using System.Text.Json;
using CRMS.Application.Advisory.Interfaces;
using CRMS.Application.Common;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Aggregates.FinancialStatement;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Generates an AI advisory for a RH-SHF case, using the product-agnostic IAIAdvisoryService that
/// Corporate and NAMP already share (rule-based scoring plus an optional LLM narrative).
///
/// The request is assembled from the case's real data: one BureauDataInput per checked subject
/// (company + directors, Phase B), and a FinancialDataInput derived from the saved crop-economics
/// appraisal (Phase C). Both were previously stubbed — a single synthesised bureau input with no
/// score, and an empty financial list — which meant the advisory's credit-history and
/// repayment-capacity scores were computed from nothing.
///
/// Generation is deliberately not gated on the appraisal existing: an officer may reasonably want
/// the advisory before modelling the case. Where data is genuinely absent the request says so
/// explicitly rather than passing zeros that read as good news.
/// </summary>
public record GenerateRhshfAdvisoryCommand(string Reference, Guid GeneratedByUserId) : IRequest<ApplicationResult<RhshfAdvisoryDto>>;

public class GenerateRhshfAdvisoryHandler : IRequestHandler<GenerateRhshfAdvisoryCommand, ApplicationResult<RhshfAdvisoryDto>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfAdvisoryRepository _advisoryRepo;
    private readonly IRhshfCollateralRepository _collateralRepo;
    private readonly IRhshfFinancialStatementRepository _financialRepo;
    private readonly IRhshfGuarantorRepository _guarantorRepo;
    private readonly IBureauReportRepository _bureauRepo;
    private readonly IAIAdvisoryService _aiService;
    private readonly IUnitOfWork _uow;

    public GenerateRhshfAdvisoryHandler(
        IRhshfCreditProfileRepository repo, IRhshfAdvisoryRepository advisoryRepo,
        IRhshfCollateralRepository collateralRepo,
        IRhshfFinancialStatementRepository financialRepo,
        IRhshfGuarantorRepository guarantorRepo,
        IBureauReportRepository bureauRepo,
        IAIAdvisoryService aiService, IUnitOfWork uow)
    {
        _repo = repo;
        _advisoryRepo = advisoryRepo;
        _collateralRepo = collateralRepo;
        _financialRepo = financialRepo;
        _guarantorRepo = guarantorRepo;
        _bureauRepo = bureauRepo;
        _aiService = aiService;
        _uow = uow;
    }

    public async Task<ApplicationResult<RhshfAdvisoryDto>> Handle(GenerateRhshfAdvisoryCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<RhshfAdvisoryDto>.Failure("Case not found.");

        if (profile.BureauCheckOutcome == RhshfBureauOutcome.NotRun)
            return ApplicationResult<RhshfAdvisoryDto>.Failure("The credit bureau check must run before generating an advisory.");

        var collateral = await _collateralRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        var bureauReports = await _bureauRepo.GetByRhshfCreditProfileIdAsync(profile.Id, ct);
        var appraisal = profile.GetCurrentCycleFinancialAppraisal();
        var farmPlans = profile.GetCurrentCycleFarmPlans();
        // Institutional financials: the full per-year accounts (fed one input per year so the model
        // sees the trajectory, not a lump) plus the summed turnover for the loan-to-turnover signal.
        var financials = await _financialRepo.GetByProfileIdAsync(profile.Id, ct);
        var threeYearTurnover = financials.Sum(s => s.Revenue ?? 0);
        var guarantors = await _guarantorRepo.GetByProfileIdAsync(profile.Id, ct);

        var advisoryResult = RhshfAdvisory.Create(profile.Id, request.GeneratedByUserId, _aiService.GetModelVersion());
        if (advisoryResult.IsFailure)
            return ApplicationResult<RhshfAdvisoryDto>.Failure(advisoryResult.Error);

        var advisory = advisoryResult.Value;
        advisory.StartProcessing();

        try
        {
            var aiRequest = BuildAIRequest(profile, bureauReports, appraisal, farmPlans, collateral, financials, guarantors, threeYearTurnover);
            var aiResponse = await _aiService.GenerateAdvisoryAsync(aiRequest, ct);

            if (!aiResponse.Success)
            {
                advisory.MarkFailed(aiResponse.ErrorMessage ?? "AI service failed");
                advisory.SetAuditInfo(request.GeneratedByUserId.ToString(), isNew: true);
                await _advisoryRepo.AddAsync(advisory, ct);
                await _uow.SaveChangesAsync(ct);
                return ApplicationResult<RhshfAdvisoryDto>.Failure(aiResponse.ErrorMessage ?? "Advisory generation failed");
            }

            var allScores = aiResponse.RiskScores.ToList();
            var totalWeight = allScores.Sum(s => s.Weight);
            var overallScore = totalWeight > 0 ? Math.Round(allScores.Sum(s => s.Score * s.Weight) / totalWeight, 2) : 0m;
            var overallRating = RhshfAdvisory.DetermineRating(overallScore);

            var allRedFlags = aiResponse.RedFlags.ToList();
            var hasCriticalRedFlags = allRedFlags.Count >= 3
                || allScores.Any(s => RhshfAdvisory.DetermineRating(s.Score) == RiskRating.VeryHigh);

            if (Enum.TryParse<AdvisoryRecommendation>(aiResponse.Recommendation, out var recommendation))
                advisory.SetRecommendation(recommendation, aiResponse.RecommendedAmount);

            advisory.SetAnalysisContent(
                aiResponse.ExecutiveSummary, aiResponse.StrengthsAnalysis, aiResponse.WeaknessesAnalysis,
                aiResponse.MitigatingFactors, aiResponse.KeyRisks);

            var jsonOpts = new JsonSerializerOptions { PropertyNamingPolicy = null };
            var riskScoresJson = JsonSerializer.Serialize(allScores.Select(s => new
            {
                s.Category,
                s.Score,
                s.Weight,
                WeightedScore = s.Score * s.Weight / Math.Max(1, totalWeight),
                Rating = RhshfAdvisory.DetermineRating(s.Score).ToString(),
                s.Rationale,
                s.RedFlags,
                s.PositiveIndicators,
            }), jsonOpts);

            advisory.SetPersistedData(
                overallScore, overallRating, hasCriticalRedFlags,
                riskScoresJson, JsonSerializer.Serialize(allRedFlags, jsonOpts),
                JsonSerializer.Serialize(aiResponse.Conditions, jsonOpts), JsonSerializer.Serialize(aiResponse.Covenants, jsonOpts));
        }
        catch (Exception ex)
        {
            advisory.MarkFailed($"Error generating advisory: {ex.Message}");
        }

        // Each generation is a new, append-only row — regenerating keeps prior advisories around as
        // an audit trail; reads always take the most recent (GetByRhshfCreditProfileIdAsync orders
        // by GeneratedAt descending).
        advisory.SetAuditInfo(request.GeneratedByUserId.ToString(), isNew: true);
        await _advisoryRepo.AddAsync(advisory, ct);
        await _uow.SaveChangesAsync(ct);

        return ApplicationResult<RhshfAdvisoryDto>.Success(MapToDto(advisory));
    }

    private static AIAdvisoryRequest BuildAIRequest(
        RhshfCreditProfile profile,
        IReadOnlyList<BureauReport> bureauReports,
        RhshfFinancialAppraisalReport? appraisal,
        IReadOnlyList<RhshfFarmPlan> farmPlans,
        IReadOnlyList<RhshfCollateral> collateral,
        IReadOnlyList<RhshfFinancialStatement> financials,
        IReadOnlyList<RhshfGuarantor> guarantors,
        decimal threeYearTurnover)
    {
        var completedReports = bureauReports.Where(r => r.Status == BureauReportStatus.Completed).ToList();

        // Historical company accounts (one input per captured year, oldest first → the model reads the
        // trend) followed by the single crop-cycle appraisal. The two answer different questions —
        // "is the company financially sound over time?" vs "does this season repay this loan?" — and
        // the YearType field keeps them distinct.
        var financialInputs = BuildHistoricalFinancialInputs(financials);
        financialInputs.AddRange(BuildFinancialInputs(appraisal));

        return new AIAdvisoryRequest(
            LoanApplicationId: profile.Id,
            RequestedAmount: profile.AmountUnderReview,
            // The facility is repaid in one bullet at harvest, so the crop cycle *is* the tenor.
            // Previously hard-coded to 0, which told the model the loan had no term at all.
            RequestedTenorMonths: appraisal?.CycleMonths ?? 6,
            ProductType: "RH-SHF Dry Season Input Financing",
            Industry: "Agriculture",
            BureauReports: BuildBureauInputs(profile, completedReports),
            FinancialStatements: financialInputs,
            CashflowAnalysis: null, // no bank-statement analysis in RH-SHF
            CollateralSummary: BuildCollateralInput(profile, collateral),
            Guarantors: BuildGuarantorInputs(guarantors),
            ExistingExposure: completedReports.Sum(r => r.TotalOutstandingBalance),
            ExistingFacilitiesCount: completedReports.Sum(r => r.ActiveLoans),
            AdditionalContext: BuildApplicationContext(profile, appraisal, farmPlans, threeYearTurnover),
            // Propose the DSCR the appraisal was checked against, not the corporate 1.25x.
            MinDscrCovenant: appraisal?.ThresholdMinDscr);
    }

    /// <summary>
    /// One input per captured financial year — the FAC's full historical accounts restated through the
    /// same shared FinancialRatios engine the Financial Analysis tab uses, so the figures and ratios
    /// match exactly. Rejected years are excluded; years not yet verified are flagged IsUnverified so
    /// the model can discount them. Feeding each year (rather than one summed turnover number) lets the
    /// model read the FAC's financial trajectory — growth, margin trend, leverage drift.
    /// </summary>
    private static List<FinancialDataInput> BuildHistoricalFinancialInputs(IReadOnlyList<RhshfFinancialStatement> statements)
    {
        return statements
            .Where(s => s.Status != RhshfFinancialStatementStatus.Rejected)
            .OrderBy(s => s.FinancialYear)
            .Select(s =>
            {
                var inc = IncomeStatement.Create(s.Id,
                    s.Revenue ?? 0, s.OtherOperatingIncome ?? 0, s.CostOfSales ?? 0, s.SellingExpenses ?? 0,
                    s.AdministrativeExpenses ?? 0, s.DepreciationAmortization ?? 0, s.OtherOperatingExpenses ?? 0,
                    s.InterestIncome ?? 0, s.InterestExpense ?? 0, s.OtherFinanceCosts ?? 0, s.IncomeTaxExpense ?? 0,
                    s.DividendsDeclared ?? 0);
                var bs = BalanceSheet.Create(s.Id,
                    s.CashAndCashEquivalents ?? 0, s.TradeReceivables ?? 0, s.Inventory ?? 0, s.PrepaidExpenses ?? 0,
                    s.OtherCurrentAssets ?? 0, s.PropertyPlantEquipment ?? 0, s.IntangibleAssets ?? 0, s.LongTermInvestments ?? 0,
                    s.DeferredTaxAssets ?? 0, s.OtherNonCurrentAssets ?? 0, s.TradePayables ?? 0, s.ShortTermBorrowings ?? 0,
                    s.CurrentPortionLongTermDebt ?? 0, s.AccruedExpenses ?? 0, s.TaxPayable ?? 0, s.OtherCurrentLiabilities ?? 0,
                    s.LongTermDebt ?? 0, s.DeferredTaxLiabilities ?? 0, s.Provisions ?? 0, s.OtherNonCurrentLiabilities ?? 0,
                    s.ShareCapital ?? 0, s.SharePremium ?? 0, s.RetainedEarnings ?? 0, s.OtherReserves ?? 0);
                var cf = CashFlowStatement.Create(s.Id,
                    s.CfProfitBeforeTax ?? 0, s.CfDepreciationAmortization ?? 0, s.CfInterestExpenseAddBack ?? 0,
                    s.CfChangesInWorkingCapital ?? 0, s.CfTaxPaid ?? 0, s.CfOtherOperatingAdjustments ?? 0,
                    s.CfPurchaseOfPpe ?? 0, s.CfSaleOfPpe ?? 0, s.CfPurchaseOfInvestments ?? 0, s.CfSaleOfInvestments ?? 0,
                    s.CfInterestReceived ?? 0, s.CfDividendsReceived ?? 0, s.CfOtherInvestingActivities ?? 0,
                    s.CfProceedsFromBorrowings ?? 0, s.CfRepaymentOfBorrowings ?? 0, s.CfInterestPaid ?? 0,
                    s.CfDividendsPaid ?? 0, s.CfProceedsFromShareIssue ?? 0, s.CfOtherFinancingActivities ?? 0,
                    s.CfOpeningCashBalance ?? 0);
                var r = FinancialRatios.Calculate(bs, inc, cf);

                return new FinancialDataInput(
                    StatementId: s.Id,
                    Year: s.FinancialYear,
                    YearType: s.YearType.ToString(),
                    TotalAssets: bs.TotalAssets,
                    TotalLiabilities: bs.TotalLiabilities,
                    TotalEquity: bs.TotalEquity,
                    Revenue: inc.TotalRevenue,
                    NetProfit: inc.NetProfit,
                    EBITDA: inc.EBITDA,
                    CurrentRatio: r.CurrentRatio,
                    QuickRatio: r.QuickRatio,
                    DebtToEquityRatio: r.DebtToEquityRatio,
                    InterestCoverageRatio: r.InterestCoverageRatio,
                    DebtServiceCoverageRatio: r.DebtServiceCoverageRatio,
                    NetProfitMarginPercent: r.NetProfitMarginPercent,
                    ReturnOnEquity: r.ReturnOnEquity,
                    LiquidityAssessment: r.GetLiquidityAssessment(),
                    LeverageAssessment: r.GetLeverageAssessment(),
                    ProfitabilityAssessment: r.GetProfitabilityAssessment(),
                    OverallAssessment: r.GetOverallAssessment(),
                    IsUnverified: s.Status != RhshfFinancialStatementStatus.Verified);
            })
            .ToList();
    }

    /// <summary>
    /// Guarantors the FAC declared. RH-SHF does not independently credit-check guarantors (the bureau
    /// runs on the company + directors), so each is passed with no score and HasBureauReport=false —
    /// the model sees the guarantee cover exists but is not credit-verified. Net worth is not captured,
    /// so it is zero; the guarantee amount is the meaningful figure.
    /// </summary>
    private static List<GuarantorDataInput> BuildGuarantorInputs(IReadOnlyList<RhshfGuarantor> guarantors)
        => guarantors.Select(g => new GuarantorDataInput(
            GuarantorId: g.Id,
            Name: g.FullName,
            Type: g.GuarantorType.ToString(),
            NetWorth: 0,
            GuaranteeAmount: g.GuaranteeAmount ?? 0,
            CreditScore: null,
            CreditStatus: "Not independently credit-checked",
            HasBureauReport: false)).ToList();

    /// <summary>
    /// One input per bureau subject — the company plus every director checked — mirroring how NAMP
    /// feeds the same service. Before Phase B this was a single synthesised input carrying the
    /// profile's flat summary fields: no score, no delinquency depth, no fraud signal. The model
    /// was scoring credit history it could not actually see.
    /// </summary>
    private static List<BureauDataInput> BuildBureauInputs(
        RhshfCreditProfile profile, List<BureauReport> completed)
    {
        if (completed.Count == 0)
        {
            // Checks ran but returned nothing usable (NotFound / Failed). Flag it as a placeholder
            // rather than passing zeros, which read as a clean credit history.
            return
            [
                new BureauDataInput(
                    ReportId: Guid.NewGuid(),
                    SubjectName: profile.CompanyName,
                    SubjectType: "Corporate",
                    CreditScore: null,
                    ActiveLoansCount: 0,
                    TotalOutstandingDebt: 0,
                    PerformingLoansCount: 0,
                    DelinquentLoansCount: 0,
                    DefaultedLoansCount: 0,
                    WorstStatus: null,
                    ReportDate: profile.BureauCheckedAt ?? profile.ReceivedAt,
                    IsPlaceholder: true),
            ];
        }

        return completed.Select(r => new BureauDataInput(
            ReportId: r.Id,
            SubjectName: r.SubjectName,
            SubjectType: r.PartyType ?? "Corporate",
            CreditScore: r.CreditScore,
            ActiveLoansCount: r.ActiveLoans,
            TotalOutstandingDebt: r.TotalOutstandingBalance,
            PerformingLoansCount: r.PerformingAccounts,
            DelinquentLoansCount: r.DelinquentFacilities,
            // Only facilities delinquent past 90 days count as defaulted — the same rule NAMP
            // applies, so both products' advisories score off one definition.
            DefaultedLoansCount: r.MaxDelinquencyDays >= 90 ? r.DelinquentFacilities : 0,
            WorstStatus: r.MaxDelinquencyDays switch
            {
                0 => r.DelinquentFacilities > 0 ? "Non-Performing" : "Performing",
                < 30 => "Overdue",
                < 90 => "Watch",
                _ => "Non-Performing",
            },
            ReportDate: r.ReportDate ?? r.CompletedAt ?? r.RequestedAt,
            MaxDelinquencyDays: r.MaxDelinquencyDays,
            HasLegalActions: r.HasLegalActions,
            TotalOverdue: r.TotalOverdue,
            FraudRiskScore: r.FraudRiskScore,
            FraudRecommendation: r.FraudRecommendation)).ToList();
    }

    /// <summary>
    /// The crop cycle restated in the generic financial shape. RH-SHF has no balance sheet, so the
    /// balance-sheet fields stay zero and the assessment strings say why — the alternative, which
    /// this replaces, was an empty list that left the model scoring repayment capacity on nothing.
    ///
    /// Nothing here is recomputed: every figure is read off the saved appraisal, which derived it
    /// server-side in RhshfViabilityCalculator. A second implementation of the same arithmetic is
    /// exactly how the two would drift apart.
    /// </summary>
    private static List<FinancialDataInput> BuildFinancialInputs(RhshfFinancialAppraisalReport? appraisal)
    {
        if (appraisal is null)
            return [];

        return
        [
            new FinancialDataInput(
                StatementId: appraisal.Id,
                Year: appraisal.SavedAt.Year,
                YearType: "Crop cycle",
                TotalAssets: 0,
                TotalLiabilities: 0,
                TotalEquity: 0,
                Revenue: appraisal.GrossRevenue,
                NetProfit: appraisal.NetReturnToFarmer,
                // The cycle's operating surplus before financing cost — the closest honest analogue
                // to EBITDA for a single-season crop budget.
                EBITDA: appraisal.GrossRevenue - appraisal.OwnCashCosts - appraisal.FinancedInputCost,
                CurrentRatio: 0,
                QuickRatio: 0,
                DebtToEquityRatio: 0,
                InterestCoverageRatio: appraisal.InterestCharge > 0
                    ? appraisal.CashAvailableForDebtService / appraisal.InterestCharge : 0,
                DebtServiceCoverageRatio: appraisal.Dscr,
                NetProfitMarginPercent: appraisal.GrossRevenue > 0
                    ? (appraisal.NetReturnToFarmer / appraisal.GrossRevenue) * 100 : 0,
                ReturnOnEquity: 0,
                LiquidityAssessment: "N/A — single-cycle input financing, no balance sheet",
                LeverageAssessment: "N/A — single-cycle input financing, no balance sheet",
                ProfitabilityAssessment: appraisal.RepaymentCapacityRating.ToString(),
                OverallAssessment: appraisal.AllGatesPass
                    ? $"All {appraisal.GateCount} viability gates passed."
                    : $"{appraisal.GatesPassed} of {appraisal.GateCount} viability gates passed. Failing: {FailedGates(appraisal)}.",
                IsUnverified: false),
        ];
    }

    private static CollateralDataInput? BuildCollateralInput(
        RhshfCreditProfile profile, IReadOnlyList<RhshfCollateral> collateral)
    {
        if (collateral.Count == 0)
            return null;

        var marketValue = collateral.Sum(c => c.GuaranteeAmount ?? c.PropertyValue ?? 0);

        return new CollateralDataInput(
            TotalCollateralCount: collateral.Count,
            TotalMarketValue: marketValue,
            // RH-SHF security is guarantees and charges, not realisable property carrying a
            // valuation — a forced-sale figure here would be invented, so it stays zero.
            TotalForcedSaleValue: 0,
            AverageLTV: marketValue > 0 ? (profile.AmountUnderReview / marketValue) * 100 : 0,
            CollateralTypes: collateral.Select(c => c.Type.ToString()).Distinct().ToList(),
            HasPerfectedLiens: collateral.Any(c => c.PerfectionStatus == RhshfCollateralPerfectionStatus.Perfected));
    }

    /// <summary>Delegates to the aggregate so the advisory narrative and the save-time refusal state
    /// the same thing. It also fixes what this used to print: Irr is stored as a fraction, so
    /// "{a.Irr:N1}%" reported an 18% IRR as "0.2%".</summary>
    private static string FailedGates(RhshfFinancialAppraisalReport a) =>
        string.Join("; ", a.FailedGateDescriptions());

    private static string BuildApplicationContext(
        RhshfCreditProfile profile,
        RhshfFinancialAppraisalReport? appraisal,
        IReadOnlyList<RhshfFarmPlan> farmPlans,
        decimal threeYearTurnover)
    {
        var lines = new List<string>
        {
            $"Programme: {profile.ProgrammeName} ({profile.SessionName}).",
            $"Farmers financed: {(profile.FinancedFarmerCount ?? profile.FarmerCount)?.ToString("N0") ?? "not recorded"}.",
            // Quantity and unit price were 0 on every line the portal sent before it began sending a
            // unit per line. Stating "0kg @ 0.00/kg" to the model is worse than saying nothing: it
            // reads as a real measurement of zero. Where a quantity IS present it is stated in the
            // unit the portal gave, never assumed to be kilogrammes — a line can be counted in bags.
            $"EOP commodities: {string.Join(", ", profile.EopLines.Select(l =>
                l.QuantityKg > 0 && l.UnitPricePerKg > 0
                    ? $"{l.ItemDescription} ({l.QuantityDisplay} @ {l.UnitPricePerKg:N2}/unit, {l.LineValue:N0})"
                    : $"{l.ItemDescription} ({l.LineValue:N0}; per-commodity quantity not recorded by the portal)"))}.",
            $"Total EOP value: {profile.Currency} {profile.TotalEopValue:N2}.",
            profile.CurrentRecommendedAmount is { } recommended
                ? $"The Credit Officer recommends a lower loan of {profile.Currency} {recommended:N2}; that is the facility under assessment."
                : "The facility under assessment is the full EOP value.",
        };

        // The agronomic basis. Without it the model sees a loan amount with no productive activity
        // behind it — which, for input financing, is the entire credit case.
        lines.Add(farmPlans.Count > 0
            ? $"Farm plan: {string.Join(", ", farmPlans.Select(p => $"{p.Crop} on {p.Hectares:N1}ha at {p.ExpectedYieldKgPerHectare:N0}kg/ha, sold at {p.ExpectedPricePerKg:N2}/kg"))}."
            : "No farm plan has been recorded — the production assumptions behind this facility are unstated.");

        if (appraisal is not null)
        {
            lines.Add(
                $"Viability appraisal over a {appraisal.CycleMonths}-month cycle at {appraisal.InterestRatePercent:N1}% interest: " +
                $"gross revenue {profile.Currency} {appraisal.GrossRevenue:N0}, amount due at harvest {profile.Currency} {appraisal.AmountDueAtHarvest:N0}, " +
                $"DSCR {appraisal.Dscr:N2}, gross margin {appraisal.GrossMarginPercent:N1}%, " +
                $"IRR {(appraisal.Irr is null ? "not computable" : $"{appraisal.Irr.Value * 100m:N1}%")}, " +
                $"NPV {profile.Currency} {appraisal.NetPresentValue:N0}, " +
                $"net return to the farmer {profile.Currency} {appraisal.NetReturnToFarmer:N0}.");

            // Break-even headroom is the part a general-purpose model cannot infer from the ratios
            // above, and it is the sensitivity that actually decides a season.
            if (appraisal.YieldHeadroomPercent is not null || appraisal.PriceHeadroomPercent is not null)
            {
                lines.Add(
                    $"Break-even sensitivity: yield can fall {appraisal.YieldHeadroomPercent:N1}% " +
                    $"(to {appraisal.BreakEvenYieldKgPerHectare:N0}kg/ha) and price {appraisal.PriceHeadroomPercent:N1}% " +
                    $"(to {profile.Currency} {appraisal.BreakEvenPricePerKg:N2}/kg) before the facility stops covering itself.");
            }

            if (appraisal.IsBankModel)
            {
                // The bank's own acceptance figures, so the model weighs the case on the criteria the
                // committee will.
                lines.Add(
                    $"Bank appraisal model: net project profit {profile.Currency} {appraisal.GrossMargin:N0}, " +
                    $"benefit-cost ratio {appraisal.Bcr:N2}, sales covering the repayment {appraisal.RevenueCoverage:N1} times, " +
                    $"borrower equity {appraisal.EquityPercent:N1}% of project cost, " +
                    (appraisal.LoanToTurnoverPercent is { } ltt
                        ? $"loan {ltt:N0}% of peak annual turnover. "
                        : "no turnover on file to measure the loan against. ") +
                    $"Suggested outcome: {appraisal.SuggestedVerdict}.");
            }

            lines.Add(appraisal.AllGatesPass
                ? $"All {appraisal.GateCount} viability gates passed."
                : $"Viability gates failed: {FailedGates(appraisal)}.");

            lines.Add($"Credit Officer recommendation: {appraisal.CreditOfficerRecommendation}.");

            // An override is the single most decision-relevant fact on the appraisal: a human
            // knowingly recommended a facility the numbers reject.
            if (!string.IsNullOrWhiteSpace(appraisal.OverrideJustification))
                lines.Add($"The officer overrode the failing gates, justified as: {appraisal.OverrideJustification}");

            if (!string.IsNullOrWhiteSpace(appraisal.AssumptionBasisNote))
                lines.Add($"Basis for the assumptions: {appraisal.AssumptionBasisNote}");
        }
        else
        {
            lines.Add("No credit appraisal has been saved for this cycle — repayment capacity is unassessed.");
        }

        if (profile.Directors.Count > 0)
        {
            var withoutBvn = profile.Directors.Count(d => string.IsNullOrWhiteSpace(d.Bvn));
            lines.Add($"Directors on record: {profile.Directors.Count}" +
                (withoutBvn > 0
                    ? $", of which {withoutBvn} have no BVN and were therefore not credit-checked."
                    : ", all credit-checked."));
        }

        if (threeYearTurnover > 0)
        {
            var coverage = profile.AmountUnderReview / threeYearTurnover;
            lines.Add($"Institutional financials: {profile.Currency} {threeYearTurnover:N0} total turnover across the FAC's captured " +
                $"financial-statement years; the requested facility is {coverage:N2}x that turnover.");
        }
        else
        {
            lines.Add("No financial statements have been captured for the FAC, so the facility cannot be weighed against turnover.");
        }

        return string.Join(" ", lines);
    }

    internal static RhshfAdvisoryDto MapToDto(RhshfAdvisory advisory)
    {
        var jsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        List<RhshfAdvisoryRiskScoreDto> riskScores = [];
        if (!string.IsNullOrEmpty(advisory.RiskScoresJson))
        {
            try
            {
                var raw = JsonSerializer.Deserialize<List<JsonElement>>(advisory.RiskScoresJson, jsonOpts);
                if (raw != null)
                {
                    riskScores = raw.Select(e => new RhshfAdvisoryRiskScoreDto(
                        e.TryGetProperty("Category", out var cat) ? cat.GetString() ?? "" : "",
                        e.TryGetProperty("Score", out var sc) ? sc.GetDecimal() : 0,
                        e.TryGetProperty("Weight", out var wt) ? wt.GetDecimal() : 0,
                        e.TryGetProperty("WeightedScore", out var ws) ? ws.GetDecimal() : 0,
                        e.TryGetProperty("Rating", out var rt) ? rt.GetString() ?? "" : "",
                        e.TryGetProperty("Rationale", out var ra) ? ra.GetString() ?? "" : "",
                        e.TryGetProperty("RedFlags", out var rf) ? rf.Deserialize<List<string>>(jsonOpts) ?? [] : [],
                        e.TryGetProperty("PositiveIndicators", out var pi) ? pi.Deserialize<List<string>>(jsonOpts) ?? [] : []
                    )).ToList();
                }
            }
            catch { /* deserialization error — return empty list */ }
        }

        return new RhshfAdvisoryDto(
            advisory.Id,
            advisory.RhshfCreditProfileId,
            advisory.Status.ToString(),
            advisory.OverallScore,
            advisory.OverallRating.ToString(),
            advisory.Recommendation.ToString(),
            advisory.RecommendedAmount,
            advisory.ExecutiveSummary,
            advisory.StrengthsAnalysis,
            advisory.WeaknessesAnalysis,
            advisory.MitigatingFactors,
            advisory.KeyRisks,
            advisory.HasCriticalRedFlags,
            advisory.ModelVersion,
            advisory.GeneratedAt,
            advisory.ErrorMessage,
            riskScores,
            DeserializeList(advisory.RedFlagsJson, jsonOpts),
            DeserializeList(advisory.ConditionsJson, jsonOpts),
            DeserializeList(advisory.CovenantsJson, jsonOpts)
        );
    }

    private static List<string> DeserializeList(string? json, JsonSerializerOptions opts)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json, opts) ?? []; }
        catch { return []; }
    }
}
