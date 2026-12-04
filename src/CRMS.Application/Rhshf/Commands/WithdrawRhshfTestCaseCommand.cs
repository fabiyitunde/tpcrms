using CRMS.Application.Common;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>An administrator withdraws a case that was only test data. No email, staff notice or portal
/// update goes out (see RhshfCreditProfile.WithdrawAsTestData). The page offers it to SystemAdmin only.</summary>
public record WithdrawRhshfTestCaseCommand(string Reference, Guid UserId, string Reason) : IRequest<ApplicationResult>;

public class WithdrawRhshfTestCaseHandler : IRequestHandler<WithdrawRhshfTestCaseCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUnitOfWork _uow;

    public WithdrawRhshfTestCaseHandler(IRhshfCreditProfileRepository repo, IUnitOfWork uow)
    {
        _repo = repo;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(WithdrawRhshfTestCaseCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var result = profile.WithdrawAsTestData(request.UserId, request.Reason);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
