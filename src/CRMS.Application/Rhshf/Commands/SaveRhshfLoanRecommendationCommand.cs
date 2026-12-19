using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Saves the Credit Officer's recommended loan for the current review cycle, as a new version. Only
/// while the case is at Appraisal: once it has moved on, the amount it was appraised and routed on must
/// not change underneath the people approving it.
/// </summary>
public record SaveRhshfLoanRecommendationCommand(
    string Reference, Guid ActorUserId, RhshfRecommendationAdjustments Adjustments, string? Rationale)
    : IRequest<ApplicationResult<Guid>>;

public class SaveRhshfLoanRecommendationHandler : IRequestHandler<SaveRhshfLoanRecommendationCommand, ApplicationResult<Guid>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfLoanRecommendationRepository _recommendations;
    private readonly IUnitOfWork _uow;
    private readonly IFinancialSwitches? _switches;

    public SaveRhshfLoanRecommendationHandler(
        IRhshfCreditProfileRepository repo, IRhshfLoanRecommendationRepository recommendations, IUnitOfWork uow,
        IFinancialSwitches? switches = null)
    {
        _repo = repo;
        _recommendations = recommendations;
        _uow = uow;
        _switches = switches;
    }

    public async Task<ApplicationResult<Guid>> Handle(SaveRhshfLoanRecommendationCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<Guid>.Failure("Case not found.");
        if (profile.Status != RhshfCaseStatus.UnderReview || profile.InternalStage != RhshfInternalStage.Appraisal)
            return ApplicationResult<Guid>.Failure("The recommendation can only be changed while the case is at Appraisal.");

        var latest = await _recommendations.GetLatestAsync(profile.Id, profile.CurrentCycleNumber, ct);
        var created = RhshfLoanRecommendation.Create(
            profile.Id, profile.CurrentCycleNumber, (latest?.Version ?? 0) + 1, request.ActorUserId,
            RhshfRecommendationBasis.From(profile), request.Adjustments, request.Rationale);
        if (created.IsFailure)
            return ApplicationResult<Guid>.Failure(created.Error);

        var recommendation = created.Value;
        // Until the portal reads the recommendation block (CRMSQA#25), a reduced loan would reach a portal that
        // releases supply at the full EOP. Confirming the EOP stays open.
        if (recommendation.IsReduced
            && !await _switches.SwitchedOnAsync(Domain.Aggregates.Servicing.FinancialSwitchNames.RhshfLoanRecommendations, ct))
            return ApplicationResult<Guid>.Failure(
                "Loan recommendations below the EOP are not switched on in this environment yet, because the portal cannot read them. " +
                "The recommendation can only confirm the EOP for now.");

        // The case carries the amount every later stage reads; the recommendation row is the record.
        var recorded = profile.RecordLoanRecommendation(recommendation.RecommendedLoanAmount);
        if (recorded.IsFailure)
            return ApplicationResult<Guid>.Failure(recorded.Error);

        recommendation.SetAuditInfo(request.ActorUserId.ToString(), isNew: true);
        await _recommendations.AddAsync(recommendation, ct);
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult<Guid>.Success(recommendation.Id);
    }
}
