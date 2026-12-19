using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Queries;

public record GetRhshfLoanRecommendationQuery(string Reference) : IRequest<ApplicationResult<RhshfLoanRecommendationViewDto>>;

/// <summary>The Loan Recommendation tab: the EOPs as the portal approved them, the recommendation in
/// force for this cycle, and every earlier one. <c>IsAtAppraisal</c> is the only time it can change;
/// <c>Basis</c> lets the tab preview a change before saving; <c>AsSent</c> is the EOPs with nothing changed.</summary>
public record RhshfLoanRecommendationViewDto(
    string Currency,
    int CycleNumber,
    bool IsAtAppraisal,
    RhshfRecommendationBasis Basis,
    RhshfRecommendationBreakdown? AsSent,
    RhshfLoanRecommendationDto? Current,
    IReadOnlyList<RhshfLoanRecommendationDto> History,
    /// <summary>Whether a recommendation may go below the EOP here (switch RhshfLoanRecommendations, CRMSQA#25).</summary>
    bool ReductionsEnabled = true)
{
    /// <summary>The amount carried forward: the recommendation in force, else the EOP as sent.</summary>
    public decimal EffectiveAmount => Current?.RecommendedLoanAmount ?? Basis.OriginalLoanAmount;
}

public record RhshfLoanRecommendationDto(
    Guid Id, int CycleNumber, int Version, DateTime RecommendedAt, string RecommendedByName,
    decimal OriginalLoanAmount, decimal RecommendedLoanAmount, string? Rationale,
    RhshfRecommendationAdjustments Adjustments, RhshfRecommendationBreakdown Breakdown)
{
    public bool IsReduced => RecommendedLoanAmount < OriginalLoanAmount;
}

public class GetRhshfLoanRecommendationHandler : IRequestHandler<GetRhshfLoanRecommendationQuery, ApplicationResult<RhshfLoanRecommendationViewDto>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfLoanRecommendationRepository _recommendations;
    private readonly IUserNameResolver _names;
    private readonly IFinancialSwitches? _switches;

    public GetRhshfLoanRecommendationHandler(
        IRhshfCreditProfileRepository repo, IRhshfLoanRecommendationRepository recommendations, IUserNameResolver names,
        IFinancialSwitches? switches = null)
    {
        _repo = repo;
        _recommendations = recommendations;
        _names = names;
        _switches = switches;
    }

    public async Task<ApplicationResult<RhshfLoanRecommendationViewDto>> Handle(GetRhshfLoanRecommendationQuery request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<RhshfLoanRecommendationViewDto>.Failure("Case not found.");

        var basis = RhshfRecommendationBasis.From(profile);
        var asSent = RhshfLoanRecommendationCalculator.Compute(basis, RhshfRecommendationAdjustments.None);

        var history = await _recommendations.GetHistoryAsync(profile.Id, ct);
        var names = await _names.ResolveManyAsync(history.Select(r => r.RecommendedByUserId).Distinct(), ct);
        var dtos = history.Select(r => new RhshfLoanRecommendationDto(
                r.Id, r.CycleNumber, r.Version, r.RecommendedAt,
                names.TryGetValue(r.RecommendedByUserId, out var n) ? n : "Unknown user",
                r.OriginalLoanAmount, r.RecommendedLoanAmount, r.Rationale, r.Adjustments, r.Breakdown))
            .ToList();

        return ApplicationResult<RhshfLoanRecommendationViewDto>.Success(new RhshfLoanRecommendationViewDto(
            profile.Currency, profile.CurrentCycleNumber,
            profile.Status == RhshfCaseStatus.UnderReview && profile.InternalStage == RhshfInternalStage.Appraisal,
            basis, asSent.IsSuccess ? asSent.Value : null,
            dtos.FirstOrDefault(d => d.CycleNumber == profile.CurrentCycleNumber),
            dtos,
            await _switches.SwitchedOnAsync(Domain.Aggregates.Servicing.FinancialSwitchNames.RhshfLoanRecommendations, ct)));
    }
}
