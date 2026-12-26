using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;

namespace CRMS.Application.Rhshf.Services;

/// <summary>
/// Gathers <see cref="RhshfCreditPaperSources"/> through the same query handlers the case tabs and the
/// Loan Pack use. Sequential on purpose: they share one scoped DbContext.
/// </summary>
public class RhshfCreditPaperSourceLoader
{
    private readonly GetRhshfCaseWorkspaceHandler _workspace;
    private readonly GetRhshfDirectorsHandler _directors;
    private readonly GetRhshfBureauReportsHandler _bureau;
    private readonly GetRhshfFinancialAppraisalHandler _appraisal;
    private readonly GetRhshfFinancialAnalysisHandler _financialAnalysis;
    private readonly GetRhshfLoanRecommendationHandler _recommendation;
    private readonly GetRhshfCollateralHandler _collateral;
    private readonly GetRhshfGuarantorsHandler _guarantors;
    private readonly GetRhshfAdvisoryHandler _advisory;
    private readonly RhshfProductTermsResolver _terms;

    public RhshfCreditPaperSourceLoader(
        GetRhshfCaseWorkspaceHandler workspace,
        GetRhshfDirectorsHandler directors,
        GetRhshfBureauReportsHandler bureau,
        GetRhshfFinancialAppraisalHandler appraisal,
        GetRhshfFinancialAnalysisHandler financialAnalysis,
        GetRhshfLoanRecommendationHandler recommendation,
        GetRhshfCollateralHandler collateral,
        GetRhshfGuarantorsHandler guarantors,
        GetRhshfAdvisoryHandler advisory,
        RhshfProductTermsResolver terms)
    {
        _workspace = workspace;
        _directors = directors;
        _bureau = bureau;
        _appraisal = appraisal;
        _financialAnalysis = financialAnalysis;
        _recommendation = recommendation;
        _collateral = collateral;
        _guarantors = guarantors;
        _advisory = advisory;
        _terms = terms;
    }

    /// <param name="profile">The case, already loaded by the caller, for the saved appraisal's own
    /// inputs and the season the loan's terms depend on.</param>
    public async Task<RhshfCreditPaperSources?> LoadAsync(RhshfCreditProfile profile, CancellationToken ct = default)
    {
        var reference = profile.Reference;
        var workspace = await _workspace.Handle(new GetRhshfCaseWorkspaceQuery(reference), ct);
        if (!workspace.IsSuccess || workspace.Data is null)
            return null;

        var directors = (await _directors.Handle(new GetRhshfDirectorsQuery(reference), ct)).Data;
        var bureau = (await _bureau.Handle(new GetRhshfBureauReportsQuery(reference), ct)).Data ?? [];
        var appraisal = (await _appraisal.Handle(new GetRhshfFinancialAppraisalQuery(reference), ct)).Data;
        var accounts = (await _financialAnalysis.Handle(new GetRhshfFinancialAnalysisQuery(reference), ct)).Data?.Accounts;
        var recommendation = (await _recommendation.Handle(new GetRhshfLoanRecommendationQuery(reference), ct)).Data;
        var collateral = (await _collateral.Handle(new GetRhshfCollateralQuery(reference), ct)).Data ?? [];
        var guarantors = (await _guarantors.Handle(new GetRhshfGuarantorsQuery(reference), ct)).Data ?? [];
        var advisory = (await _advisory.Handle(new GetRhshfAdvisoryQuery(reference), ct)).Data;

        // Read live from core banking, as the appraisal and the offer letter do. A failure leaves the
        // terms and the schedule for the officer, with the reason, rather than stopping the paper.
        var terms = await _terms.ResolveAsync(profile.Season, ct);

        var report = profile.GetCurrentCycleFinancialAppraisal();
        var plans = profile.GetCurrentCycleFarmPlans();
        var currentTerms = terms.IsSuccess ? terms.Value : null;

        var appraisalProblem = profile.IsFinancialAppraisalOutOfDate && report is not null
            ? $"It tested {profile.Currency} {report.FinancedInputCost:N2}; the loan now under review is {profile.Currency} {profile.AmountUnderReview:N2}. "
              + "Re-save the credit appraisal so it tests the current amount."
            : profile.FinancialAppraisalTermsProblem(currentTerms?.Plan, currentTerms?.EstimatedInterest(profile.AmountUnderReview));

        return new RhshfCreditPaperSources(
            workspace.Data, directors, bureau, appraisal,
            report?.ModelInputs(plans), report?.SnapshotLimits(),
            accounts, recommendation, collateral, guarantors, advisory,
            currentTerms, terms.IsFailure ? terms.Error : null, appraisalProblem);
    }
}
