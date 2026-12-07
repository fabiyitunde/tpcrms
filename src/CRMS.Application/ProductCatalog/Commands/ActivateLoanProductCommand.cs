using CRMS.Application.Common;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.ProductCatalog.Commands;

public record ActivateLoanProductCommand(Guid Id) : IRequest<ApplicationResult>;

public class ActivateLoanProductHandler : IRequestHandler<ActivateLoanProductCommand, ApplicationResult>
{
    private readonly ILoanProductRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CRMS.Application.Servicing.IFinancialSwitches? _switches;

    public ActivateLoanProductHandler(ILoanProductRepository repository, IUnitOfWork unitOfWork, CRMS.Application.Servicing.IFinancialSwitches? switches = null)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
        _switches = switches;
    }

    public async Task<ApplicationResult> Handle(ActivateLoanProductCommand request, CancellationToken ct = default)
    {
        var product = await _repository.GetByIdAsync(request.Id, ct);
        if (product == null)
            return ApplicationResult.Failure("Product not found");

        // CRMS-LR-002 SEC-04: under product versioning a product goes live only through an approved version.
        if (await Versions.ProductDirectEdits.ClosedAsync(_switches, product.Code, ct))
            return ApplicationResult.Failure(Versions.ProductDirectEdits.Refusal);

        var result = product.Activate();
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _repository.UpdateAsync(product, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult.Success();
    }
}
