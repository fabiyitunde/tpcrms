using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

// ── Farm plans ─────────────────────────────────────────────────────────────

public record AddRhshfFarmPlanCommand(
    string Reference, string Crop, decimal Hectares, decimal ExpectedYieldKgPerHectare,
    decimal ExpectedPricePerKg, Guid UserId) : IRequest<ApplicationResult>;

public class AddRhshfFarmPlanHandler : IRequestHandler<AddRhshfFarmPlanCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;

    public AddRhshfFarmPlanHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow)
    {
        _repo = repo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(AddRhshfFarmPlanCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var planResult = RhshfFarmPlan.Create(
            profile.Id, profile.CurrentCycleNumber, request.Crop,
            request.Hectares, request.ExpectedYieldKgPerHectare, request.ExpectedPricePerKg, request.UserId);
        if (planResult.IsFailure)
            return ApplicationResult.Failure(planResult.Error);

        var addResult = profile.AddFarmPlan(planResult.Value);
        if (addResult.IsFailure)
            return ApplicationResult.Failure(addResult.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}

public record UpdateRhshfFarmPlanCommand(
    string Reference, Guid PlanId, decimal Hectares, decimal ExpectedYieldKgPerHectare,
    decimal ExpectedPricePerKg, Guid UserId) : IRequest<ApplicationResult>;

public class UpdateRhshfFarmPlanHandler : IRequestHandler<UpdateRhshfFarmPlanCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;

    public UpdateRhshfFarmPlanHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow)
    {
        _repo = repo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(UpdateRhshfFarmPlanCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var result = profile.UpdateFarmPlan(
            request.PlanId, request.Hectares, request.ExpectedYieldKgPerHectare, request.ExpectedPricePerKg);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}

public record RemoveRhshfFarmPlanCommand(string Reference, Guid PlanId, Guid UserId) : IRequest<ApplicationResult>;

public class RemoveRhshfFarmPlanHandler : IRequestHandler<RemoveRhshfFarmPlanCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;

    public RemoveRhshfFarmPlanHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow)
    {
        _repo = repo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(RemoveRhshfFarmPlanCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var result = profile.RemoveFarmPlan(request.PlanId);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}

// ── Financial appraisal ────────────────────────────────────────────────────

/// <summary>Saves (or re-saves) the cycle's financial appraisal. Every computed figure is derived
/// inside the domain from these inputs — the caller supplies assumptions only.
/// <para>
/// Tenor and interest rate are not among them. They are the loan's terms, not assumptions: the tenor
/// is the case's season's and the rate is read from the core banking product at save time. The
/// officer cannot type a different figure, so
/// the appraisal, the offer letter and the booked loan all use the same ones. Nor are peak turnover
/// and the upfront fees: they come from the FAC's statements and the product's charges.
/// </para></summary>
public record SaveRhshfFinancialAppraisalCommand(
    string Reference, Guid UserId,
    decimal FieldOpCostPerHectare, decimal ManagementOverheads, decimal AggregationLossPercent,
    string? AssumptionBasisNote, string Recommendation, string? SummaryNotes, string? OverrideJustification)
    : IRequest<ApplicationResult>;

public class SaveRhshfFinancialAppraisalHandler : IRequestHandler<SaveRhshfFinancialAppraisalCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfAppraisalThresholdsRepository _thresholdsRepo;
    private readonly IRhshfFinancialStatementRepository _statements;
    private readonly Services.RhshfProductTermsResolver _terms;
    private readonly IUnitOfWork _uow;

    public SaveRhshfFinancialAppraisalHandler(
        IRhshfCreditProfileRepository repo, IRhshfAppraisalThresholdsRepository thresholdsRepo,
        IRhshfFinancialStatementRepository statements, Services.RhshfProductTermsResolver terms, IUnitOfWork uow)
    {
        _repo = repo;
        _thresholdsRepo = thresholdsRepo;
        _statements = statements;
        _terms = terms;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(SaveRhshfFinancialAppraisalCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        if (!Enum.TryParse<RhshfCreditRecommendation>(request.Recommendation, ignoreCase: true, out var recommendation))
            return ApplicationResult.Failure($"Unknown recommendation: '{request.Recommendation}'.");

        // Deliberately not falling back to hard-coded defaults — if credit policy is unconfigured,
        // that is a blocking error, not something to paper over with numbers invented here.
        var thresholds = await _thresholdsRepo.GetActiveAsync(ct);
        if (thresholds is null)
            return ApplicationResult.Failure(
                "No active appraisal thresholds are configured. Set them in Admin > RH-SHF Appraisal Thresholds first.");

        // No fallback: an appraisal on terms core banking will not book is worse than none.
        var terms = await _terms.ResolveAsync(profile.Season, ct);
        if (terms.IsFailure)
            return ApplicationResult.Failure(
                $"The appraisal needs the loan's tenor and interest rate from core banking. {terms.Error}");

        var peak = Services.RhshfAppraisalFacts.PeakTurnover(await _statements.GetByProfileIdAsync(profile.Id, ct));
        var fees = Services.RhshfAppraisalFacts.UpfrontFees(
            terms.Value.Charges, Services.RhshfFinancedChargeMatcher.FinancedBy(profile), profile.AmountUnderReview);

        var result = profile.SaveFinancialAppraisal(
            request.UserId,
            new RhshfAppraisalAssumptions(
                request.FieldOpCostPerHectare, request.ManagementOverheads, request.AggregationLossPercent,
                terms.Value.TenorMonths, terms.Value.AnnualRatePercent,
                peak?.Amount, peak?.Year, fees, request.AssumptionBasisNote, terms.Value.GraceMonths,
                terms.Value.EstimatedInterest(profile.AmountUnderReview)),
            thresholds, recommendation, request.SummaryNotes, request.OverrideJustification);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
