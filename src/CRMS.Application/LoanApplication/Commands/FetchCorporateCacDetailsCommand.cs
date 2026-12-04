using System.Text.Json;
using CRMS.Application.Billing;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Billing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.LoanApplication.Commands;

/// <summary>
/// Pulls the company's CAC registry profile from SmartComply onto a corporate case, for cases created
/// without the wizard's lookup or when an officer wants a fresh copy. Mirrors FetchNampCacDetailsCommand:
/// the lookup is billed, so a case that already has a profile is not charged again unless the caller
/// asks for a refresh. Only the company profile is saved; the case's director parties are left alone
/// (they are billable bureau subjects and were captured, with BVNs, when the case was created).
/// </summary>
public record FetchCorporateCacDetailsCommand(Guid LoanApplicationId, Guid UserId, bool ForceRefresh = false)
    : IRequest<ApplicationResult>;

public class FetchCorporateCacDetailsHandler : IRequestHandler<FetchCorporateCacDetailsCommand, ApplicationResult>
{
    private readonly ILoanApplicationRepository _repo;
    private readonly ISmartComplyProvider _smartComply;
    private readonly IUnitOfWork _uow;

    public FetchCorporateCacDetailsHandler(ILoanApplicationRepository repo, ISmartComplyProvider smartComply, IUnitOfWork uow)
    {
        _repo = repo;
        _smartComply = smartComply;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(FetchCorporateCacDetailsCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithPartiesAsync(request.LoanApplicationId, ct);
        if (app is null)
            return ApplicationResult.Failure("Loan application not found.");
        using var _billing = BillingContext.Begin(BillingFlow.Corporate, app.Id, app.ApplicationNumber, "Company", request.UserId);

        if (app.Type != LoanApplicationType.Corporate)
            return ApplicationResult.Failure("CAC lookup applies only to corporate applications.");

        var rc = app.RegistrationNumber?.Trim();
        if (string.IsNullOrWhiteSpace(rc))
            return ApplicationResult.Failure("An RC number is required to fetch CAC details. Add it to the case first.");

        // Cost guard: the lookup is billed, so an existing profile stands unless a refresh was asked for.
        if (app.CacFetchedAt.HasValue && !request.ForceRefresh)
            return ApplicationResult.Success();

        var result = await _smartComply.VerifyCacAdvancedAsync(rc, app.CustomerName, DeriveCompanyType(rc), ct);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error ?? "CAC lookup failed.");

        var cac = result.Value;
        app.SetCacCompanyProfile(
            cac.Status, cac.CompanyType, cac.RegistrationDate, cac.NatureOfBusiness, cac.ShareCapital,
            cac.CompanyId, cac.Address, cac.City, cac.State, JsonSerializer.Serialize(cac));

        // The aggregate is tracked; its scalar changes flush on SaveChanges without a repository Update.
        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }

    /// <summary>BN and IT registrations carry their prefix; everything else is an RC number.</summary>
    public static string DeriveCompanyType(string rcNumber)
    {
        var upper = rcNumber.Trim().ToUpperInvariant();
        if (upper.StartsWith("BN", StringComparison.Ordinal)) return "BN";
        if (upper.StartsWith("IT", StringComparison.Ordinal)) return "IT";
        return "RC";
    }
}
