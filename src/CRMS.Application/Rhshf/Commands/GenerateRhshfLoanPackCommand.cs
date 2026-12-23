using CRMS.Application.Common;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Application.Rhshf.Queries;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Assembles the RH-SHF Loan Pack by reusing the Detail page's own section query handlers (so the pack
/// and the on-screen tabs can never drift), then hands the composite to the PDF generator. Each section
/// is optional — a case at Risk Review has no committee/offer/disbursement yet — so missing sections are
/// simply omitted rather than failing the pack.
/// </summary>
public record GenerateRhshfLoanPackCommand(
    string Reference,
    Guid GeneratedByUserId,
    string GeneratedByUserName,
    string BankName) : IRequest<ApplicationResult<byte[]>>;

public class GenerateRhshfLoanPackHandler : IRequestHandler<GenerateRhshfLoanPackCommand, ApplicationResult<byte[]>>
{
    private readonly GetRhshfCaseWorkspaceHandler _workspace;
    private readonly GetRhshfDirectorsHandler _directors;
    private readonly GetRhshfBureauReportsHandler _bureau;
    private readonly GetRhshfFinancialAppraisalHandler _appraisal;
    private readonly GetRhshfCollateralHandler _collateral;
    private readonly GetRhshfGuarantorsHandler _guarantors;
    private readonly GetRhshfCommitteeReviewHandler _committee;
    private readonly GetRhshfOfferHandler _offer;
    private readonly GetRhshfDisbursementHistoryHandler _disbursements;
    private readonly GetRhshfAdvisoryHandler _advisory;
    private readonly GetRhshfStatusHistoryHandler _history;
    private readonly IRhshfLoanPackGenerator _generator;
    private readonly GetRhshfFinancialAnalysisHandler? _financialAnalysis;
    private readonly GetRhshfLoanRecommendationHandler? _recommendation;
    private readonly Services.RhshfCreditPaperPrintLoader? _creditPaper;

    public GenerateRhshfLoanPackHandler(
        GetRhshfCaseWorkspaceHandler workspace,
        GetRhshfDirectorsHandler directors,
        GetRhshfBureauReportsHandler bureau,
        GetRhshfFinancialAppraisalHandler appraisal,
        GetRhshfCollateralHandler collateral,
        GetRhshfGuarantorsHandler guarantors,
        GetRhshfCommitteeReviewHandler committee,
        GetRhshfOfferHandler offer,
        GetRhshfDisbursementHistoryHandler disbursements,
        GetRhshfAdvisoryHandler advisory,
        GetRhshfStatusHistoryHandler history,
        IRhshfLoanPackGenerator generator,
        GetRhshfFinancialAnalysisHandler? financialAnalysis = null,
        GetRhshfLoanRecommendationHandler? recommendation = null,
        Services.RhshfCreditPaperPrintLoader? creditPaper = null)
    {
        _creditPaper = creditPaper;
        _financialAnalysis = financialAnalysis;
        _recommendation = recommendation;
        _workspace = workspace;
        _directors = directors;
        _bureau = bureau;
        _appraisal = appraisal;
        _collateral = collateral;
        _guarantors = guarantors;
        _committee = committee;
        _offer = offer;
        _disbursements = disbursements;
        _advisory = advisory;
        _history = history;
        _generator = generator;
    }

    public async Task<ApplicationResult<byte[]>> Handle(GenerateRhshfLoanPackCommand request, CancellationToken ct = default)
    {
        // The workspace is the one required section — everything else is a best-effort add-on. Calls are
        // sequential on purpose: they share one scoped DbContext, so running them concurrently would break.
        var workspace = await _workspace.Handle(new GetRhshfCaseWorkspaceQuery(request.Reference), ct);
        if (!workspace.IsSuccess || workspace.Data is null)
            return ApplicationResult<byte[]>.Failure(workspace.Error ?? "Case not found.");

        var directors = (await _directors.Handle(new GetRhshfDirectorsQuery(request.Reference), ct)).Data;
        var bureau = (await _bureau.Handle(new GetRhshfBureauReportsQuery(request.Reference), ct)).Data ?? [];
        var appraisal = (await _appraisal.Handle(new GetRhshfFinancialAppraisalQuery(request.Reference), ct)).Data;
        var collateral = (await _collateral.Handle(new GetRhshfCollateralQuery(request.Reference), ct)).Data ?? [];
        var guarantors = (await _guarantors.Handle(new GetRhshfGuarantorsQuery(request.Reference), ct)).Data ?? [];
        var committee = (await _committee.Handle(new GetRhshfCommitteeReviewQuery(request.Reference), ct)).Data;
        var offer = (await _offer.Handle(new GetRhshfOfferQuery(request.Reference), ct)).Data;
        var disbursements = (await _disbursements.Handle(new GetRhshfDisbursementHistoryQuery(request.Reference), ct)).Data ?? [];
        var advisory = (await _advisory.Handle(new GetRhshfAdvisoryQuery(request.Reference), ct)).Data;
        var history = (await _history.Handle(new GetRhshfStatusHistoryQuery(request.Reference), ct)).Data ?? [];
        var accounts = _financialAnalysis is null ? null
            : (await _financialAnalysis.Handle(new GetRhshfFinancialAnalysisQuery(request.Reference), ct)).Data?.Accounts;
        var recommendation = _recommendation is null ? null
            : (await _recommendation.Handle(new GetRhshfLoanRecommendationQuery(request.Reference), ct)).Data?.Current;
        var creditPaper = _creditPaper is null ? null
            : await _creditPaper.LoadAsync(request.Reference, null, frozenOnly: true, request.GeneratedByUserName, request.BankName, ct);

        var data = new RhshfLoanPackData(
            BankName: request.BankName,
            GeneratedBy: request.GeneratedByUserName,
            GeneratedAt: DateTime.UtcNow,
            Workspace: workspace.Data,
            Directors: directors,
            BureauReports: bureau,
            FinancialAppraisal: appraisal,
            Collaterals: collateral,
            Guarantors: guarantors,
            CommitteeReview: committee,
            Offer: offer,
            Disbursements: disbursements,
            Advisory: advisory,
            StatusHistory: history,
            AuditedAccounts: accounts,
            LoanRecommendation: recommendation,
            CreditPaper: creditPaper);

        var bytes = await _generator.GenerateAsync(data, ct);
        return ApplicationResult<byte[]>.Success(bytes);
    }
}

/// <summary>The Financial Analysis tab as a PDF, built from the same query the tab reads.</summary>
public record GenerateRhshfFinancialAnalysisReportCommand(
    string Reference, string GeneratedByUserName, string BankName) : IRequest<ApplicationResult<byte[]>>;

public class GenerateRhshfFinancialAnalysisReportHandler
    : IRequestHandler<GenerateRhshfFinancialAnalysisReportCommand, ApplicationResult<byte[]>>
{
    private readonly GetRhshfCaseWorkspaceHandler _workspace;
    private readonly GetRhshfFinancialAnalysisHandler _analysis;
    private readonly IRhshfFinancialAnalysisPdfGenerator _generator;

    public GenerateRhshfFinancialAnalysisReportHandler(
        GetRhshfCaseWorkspaceHandler workspace, GetRhshfFinancialAnalysisHandler analysis,
        IRhshfFinancialAnalysisPdfGenerator generator)
    {
        _workspace = workspace;
        _analysis = analysis;
        _generator = generator;
    }

    public async Task<ApplicationResult<byte[]>> Handle(GenerateRhshfFinancialAnalysisReportCommand request, CancellationToken ct = default)
    {
        // Sequential: both share one scoped DbContext.
        var workspace = (await _workspace.Handle(new GetRhshfCaseWorkspaceQuery(request.Reference), ct)).Data;
        if (workspace is null)
            return ApplicationResult<byte[]>.Failure("Case not found.");
        var accounts = (await _analysis.Handle(new GetRhshfFinancialAnalysisQuery(request.Reference), ct)).Data?.Accounts;
        if (accounts is null)
            return ApplicationResult<byte[]>.Failure("The financial analysis could not be loaded.");

        var bytes = await _generator.GenerateAsync(new RhshfFinancialAnalysisReportData(
            request.BankName, workspace.Reference, workspace.CompanyName, workspace.RcNumber,
            workspace.ProgrammeName, workspace.SessionName, workspace.Currency,
            request.GeneratedByUserName, DateTime.UtcNow, accounts), ct);
        return ApplicationResult<byte[]>.Success(bytes);
    }
}
