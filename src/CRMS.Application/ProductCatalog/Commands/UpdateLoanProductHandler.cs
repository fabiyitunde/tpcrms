using CRMS.Application.Common;
using CRMS.Application.ProductCatalog.DTOs;
using CRMS.Application.ProductCatalog.Mappings;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;

namespace CRMS.Application.ProductCatalog.Commands;

public class UpdateLoanProductHandler : IRequestHandler<UpdateLoanProductCommand, ApplicationResult<LoanProductDto>>
{
    private readonly ILoanProductRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CRMS.Application.Servicing.IFinancialSwitches? _switches;

    public UpdateLoanProductHandler(ILoanProductRepository repository, IUnitOfWork unitOfWork, CRMS.Application.Servicing.IFinancialSwitches? switches = null)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
        _switches = switches;
    }

    public async Task<ApplicationResult<LoanProductDto>> Handle(UpdateLoanProductCommand request, CancellationToken ct = default)
    {
        var product = await _repository.GetByIdAsync(request.Id, ct);
        if (product == null)
            return ApplicationResult<LoanProductDto>.Failure("Product not found");

        // CRMS-LR-002: under product versioning the terms change only through a version a second person approves.
        if (await Versions.ProductDirectEdits.ClosedAsync(_switches, product.Code, ct))
            return ApplicationResult<LoanProductDto>.Failure(Versions.ProductDirectEdits.Refusal);

        var minAmount = Money.Create(request.MinAmount, request.Currency);
        var maxAmount = Money.Create(request.MaxAmount, request.Currency);

        var result = product.Update(
            request.Name,
            request.Description,
            minAmount,
            maxAmount,
            request.MinTenorMonths,
            request.MaxTenorMonths,
            request.BaseInterestRate,
            request.FineractProductId
        );

        if (result.IsFailure)
            return ApplicationResult<LoanProductDto>.Failure(result.Error);

        var segmentResult = product.ChangeSegment(request.Type);
        if (segmentResult.IsFailure)
            return ApplicationResult<LoanProductDto>.Failure(segmentResult.Error);

        var validityResult = product.SetOfferValidityDays(request.OfferValidityDays);
        if (validityResult.IsFailure)
            return ApplicationResult<LoanProductDto>.Failure(validityResult.Error);

        var restartResult = product.SetAmendmentRestartStage(request.AmendmentRestartStage);
        if (restartResult.IsFailure)
            return ApplicationResult<LoanProductDto>.Failure(restartResult.Error);

        // Left as they are when the caller sent none, so a caller that does not know about seasons
        // cannot reset them.
        if (request.SeasonTerms is { } season)
        {
            var seasonResult = product.SetRhshfSeasonTerms(
                season.DryTenorMonths, season.DryGraceMonths, season.WetTenorMonths, season.WetGraceMonths);
            if (seasonResult.IsFailure)
                return ApplicationResult<LoanProductDto>.Failure(seasonResult.Error);
        }

        await _repository.UpdateAsync(product, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult<LoanProductDto>.Success(product.ToDto());
    }
}
