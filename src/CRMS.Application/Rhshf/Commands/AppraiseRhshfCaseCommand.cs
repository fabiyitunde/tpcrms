using CRMS.Application.Common;
using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>Credit Officer's appraisal (design doc §3.6, Phase 4). Role check (who may call this)
/// happens at the caller — see docs/rhshf resources/ Phase 4 for the confirmed role mapping.</summary>
public record AppraiseRhshfCaseCommand(
    string Reference, Guid CreditOfficerId, RhshfAppraisalOutcome Outcome, string? Notes, RhshfProfilingStage? ReturnToStage,
    /// <summary>The reason picked for a return or a decline (CRMSQA#1); OTHER when none is given.</summary>
    string? ReasonCode = null)
    : IRequest<ApplicationResult>;

public class AppraiseRhshfCaseHandler : IRequestHandler<AppraiseRhshfCaseCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;
    private readonly IRhshfReasonCodeRepository? _reasonCodes;
    private readonly IRhshfCollateralRepository? _collateral;
    private readonly IRhshfDocumentRequirementRepository? _documentRequirements;
    private readonly ILoanProductRepository? _products;
    private readonly RhshfProductTermsResolver? _terms;
    private readonly IRhshfCreditPaperRepository? _papers;
    private readonly RhshfCreditPaperSourceLoader? _paperSources;

    public AppraiseRhshfCaseHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow,
        IRhshfReasonCodeRepository? reasonCodes = null,
        IRhshfCollateralRepository? collateral = null,
        IRhshfDocumentRequirementRepository? documentRequirements = null,
        ILoanProductRepository? products = null,
        RhshfProductTermsResolver? terms = null,
        IRhshfCreditPaperRepository? papers = null,
        RhshfCreditPaperSourceLoader? paperSources = null)
    {
        _papers = papers;
        _paperSources = paperSources;
        _products = products;
        _terms = terms;
        _collateral = collateral;
        _documentRequirements = documentRequirements;
        _repo = repo;
        _uow = uow;
        _reasonCodes = reasonCodes;
    }

    public async Task<ApplicationResult> Handle(AppraiseRhshfCaseCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        string? reasonCode = null;
        if (request.Outcome is RhshfAppraisalOutcome.ReturnToFac or RhshfAppraisalOutcome.Decline)
        {
            var reason = await RhshfReasonCodeRules.ResolveAsync(_reasonCodes, request.ReasonCode,
                request.Outcome == RhshfAppraisalOutcome.Decline ? RhshfReasonCodeType.Decline : RhshfReasonCodeType.Correction, ct);
            if (reason.IsFailure)
                return ApplicationResult.Failure(reason.Error);
            reasonCode = reason.Value;
        }

        // Proceed is gated on the FAC's documents having been verified; which ones are mandatory is
        // the admin's setting.
        var documentRequirements = request.Outcome == RhshfAppraisalOutcome.Proceed && _documentRequirements is not null
            ? await _documentRequirements.GetActiveAsync(ct)
            : null;

        // Proceed also needs the credit appraisal to test the loan as it now stands: the season's tenor
        // and grace (from the product), and the schedule's interest when core banking answers. Core
        // banking being down must not stop a case whose appraisal is otherwise current, so a failed
        // read only skips the interest comparison.
        Domain.Aggregates.Rhshf.RhshfRepaymentPlan? currentPlan = null;
        decimal? scheduleInterest = null;
        if (request.Outcome == RhshfAppraisalOutcome.Proceed)
        {
            if (_products is not null)
                currentPlan = (await _products.GetActiveRhshfProductAsync(ct))?.RhshfRepaymentPlanFor(profile.Season);
            if (_terms is not null && await _terms.ResolveAsync(profile.Season, ct) is { IsSuccess: true } resolved)
                scheduleInterest = resolved.Value.EstimatedInterest(profile.AmountUnderReview);
        }

        // The credit paper: Proceed needs one that agrees with the case (checked against a fresh prefill),
        // and whichever way the case leaves appraisal, the paper is frozen in the same save.
        var paper = _papers is null ? null : await _papers.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        string? creditPaperProblem = null;
        if (request.Outcome == RhshfAppraisalOutcome.Proceed && _papers is not null)
        {
            var sources = paper?.Status == Domain.Aggregates.Rhshf.RhshfCreditPaperStatus.Draft && _paperSources is not null
                ? await _paperSources.LoadAsync(profile, ct)
                : null;
            creditPaperProblem = Domain.Aggregates.Rhshf.RhshfCreditPaper.ProceedProblem(
                paper, sources is null ? null : RhshfCreditPaperPrefill.Build(sources), sources?.TermsError);
        }

        var result = profile.Appraise(request.CreditOfficerId, request.Outcome, request.Notes, request.ReturnToStage, reasonCode,
            documentRequirements, currentPlan, scheduleInterest, creditPaperProblem);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        if (paper?.Status == Domain.Aggregates.Rhshf.RhshfCreditPaperStatus.Draft)
            paper.Freeze(request.CreditOfficerId);

        // Back with the FAC: the next review starts with the security already declared.
        await RhshfCollateralCarryForward.CarryIntoNextCycleAsync(_collateral, profile, ct);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
