using CRMS.Application.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// The valuation of a mortgaged property: open market value, forced sale value, the share of it the
/// bank accepts, and whose property it is. The credit paper states these, so the Credit Officer
/// records them at appraisal; the Legal Officer can correct them at legal clearance, the last stage
/// before the case is circulated. Not after: the committee votes on the figures as they then stand.
/// </summary>
public record RecordRhshfCollateralValuationCommand(
    string Reference, Guid CollateralId, Guid UserId,
    decimal OpenMarketValue, decimal ForcedSaleValue, decimal AcceptedPercentOfForcedSale,
    string RegisteredOwnerName, string? RegisteredOwnerRelationship,
    string? ValuerName, DateTime? ValuationDate) : IRequest<ApplicationResult>;

public class RecordRhshfCollateralValuationHandler : IRequestHandler<RecordRhshfCollateralValuationCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfCollateralRepository _collateralRepo;
    private readonly IUnitOfWork _uow;

    public RecordRhshfCollateralValuationHandler(
        IRhshfCreditProfileRepository repo, IRhshfCollateralRepository collateralRepo, IUnitOfWork uow)
    {
        _repo = repo;
        _collateralRepo = collateralRepo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(RecordRhshfCollateralValuationCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        if (profile.Status != RhshfCaseStatus.UnderReview
            || profile.InternalStage is not (RhshfInternalStage.Appraisal or RhshfInternalStage.LegalClearance))
            return ApplicationResult.Failure("A valuation can only be recorded while the case is at appraisal or legal clearance.");

        var collateral = await _collateralRepo.GetByIdAsync(request.CollateralId, ct);
        if (collateral is null || collateral.RhshfCreditProfileId != profile.Id)
            return ApplicationResult.Failure("Security instrument not found on this case.");
        if (collateral.CycleNumber != profile.CurrentCycleNumber)
            return ApplicationResult.Failure("That instrument belongs to an earlier review cycle.");

        var result = collateral.RecordValuation(
            request.UserId, request.OpenMarketValue, request.ForcedSaleValue, request.AcceptedPercentOfForcedSale,
            request.RegisteredOwnerName, request.RegisteredOwnerRelationship, request.ValuerName, request.ValuationDate);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
