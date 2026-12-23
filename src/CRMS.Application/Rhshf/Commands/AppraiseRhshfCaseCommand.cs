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

    public AppraiseRhshfCaseHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow,
        IRhshfReasonCodeRepository? reasonCodes = null,
        IRhshfCollateralRepository? collateral = null,
        IRhshfDocumentRequirementRepository? documentRequirements = null,
        ILoanProductRepository? products = null,
        RhshfProductTermsResolver? terms = null)
    {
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

        var result = profile.Appraise(request.CreditOfficerId, request.Outcome, request.Notes, request.ReturnToStage, reasonCode,
            documentRequirements, currentPlan, scheduleInterest);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        // Back with the FAC: the next review starts with the security already declared.
        await RhshfCollateralCarryForward.CarryIntoNextCycleAsync(_collateral, profile, ct);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
