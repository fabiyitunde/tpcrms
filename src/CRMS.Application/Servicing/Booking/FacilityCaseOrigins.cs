using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Booking;

/// <summary>The roles the booking work needs (CRMS-LR-003 BD-02 defaults). The checker's role sits in the
/// approval engine (<see cref="Domain.Aggregates.Approvals.ApprovalRoles.RoleFor(Domain.Aggregates.Approvals.ApprovalStage, Domain.Aggregates.Approvals.ApprovalActionType)"/>).</summary>
public static class BookingRoles
{
    /// <summary>The booking maker on each track: the officer who books today. A system administrator is not one
    /// by being an administrator (FR-006: no Super Admin bypass).</summary>
    public static string MakerRole(FacilityTrack track) => track == FacilityTrack.Namp ? Roles.DeploymentOfficer : Roles.DisbursementOfficer;

    /// <summary>Who may ask for an existing core banking loan to be linked to a facility.</summary>
    public static readonly IReadOnlyList<string> LinkMakerRoles = [Roles.DisbursementOfficer, Roles.DeploymentOfficer, Roles.FinancialControlMaker];

    public static async Task<bool> HoldsAsync(IRoleRepository roles, Guid userId, IEnumerable<string> wanted, CancellationToken ct)
    {
        if (userId == Guid.Empty)
            return false;
        var held = (await roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        return wanted.Any(held.Contains);
    }

    public static string TrackLabel(FacilityTrack track) => track switch
    {
        FacilityTrack.Rhshf => "RH-SHF",
        FacilityTrack.Namp => "NAMP",
        FacilityTrack.Cpf => "CPF",
        FacilityTrack.Napeifp => "NAPEIFP",
        _ => "corporate",
    };
}

/// <summary>Builds the facility origin of a case on any track, from what the CRMS holds now.</summary>
public interface IFacilityCaseOrigins
{
    /// <param name="cycle">RH-SHF only: the cycle; the current one when null.</param>
    /// <param name="approvedAmountOverride">For a loan linked from core banking whose cycle the CRMS never
    /// ratified: the principal core banking holds stands in as the approved amount.</param>
    Task<Result<CreditFacilityOrigin>> BuildAsync(FacilityTrack track, Guid sourceId, int? cycle = null,
        decimal? approvedAmountOverride = null, CancellationToken ct = default);

    /// <summary>The BOA account the case's borrower repays from: how core banking's client is found.</summary>
    Task<string?> RepaymentAccountAsync(FacilityTrack track, Guid sourceId, CancellationToken ct = default);
}

public class FacilityCaseOrigins : IFacilityCaseOrigins
{
    private readonly IRhshfCreditProfileRepository _rhshf;
    private readonly IRhshfOfferRepository _offers;
    private readonly INampApplicationRepository _namp;
    private readonly ILoanApplicationRepository _corporate;
    private readonly ILoanProductRepository _products;
    private readonly IOfferLetterRepository? _offerLetters;
    private readonly Programmes.IProgrammeAdapterRegistry? _programmes;

    public FacilityCaseOrigins(IRhshfCreditProfileRepository rhshf, IRhshfOfferRepository offers, INampApplicationRepository namp,
        ILoanApplicationRepository corporate, ILoanProductRepository products, IOfferLetterRepository? offerLetters = null,
        Programmes.IProgrammeAdapterRegistry? programmes = null)
    {
        _programmes = programmes;
        _rhshf = rhshf;
        _offers = offers;
        _namp = namp;
        _corporate = corporate;
        _products = products;
        _offerLetters = offerLetters;
    }

    public async Task<Result<CreditFacilityOrigin>> BuildAsync(FacilityTrack track, Guid sourceId, int? cycle = null,
        decimal? approvedAmountOverride = null, CancellationToken ct = default)
    {
        switch (track)
        {
            case FacilityTrack.Rhshf:
            {
                var profile = await _rhshf.GetByIdAsync(sourceId, ct);
                if (profile is null)
                    return Result.Failure<CreditFacilityOrigin>("Case not found.");
                var c = cycle ?? profile.CurrentCycleNumber;
                if (c < 1)
                    return Result.Failure<CreditFacilityOrigin>("A cycle starts at 1.");
                var offer = await _offers.GetByProfileAndCycleAsync(profile.Id, c, ct);
                var product = await _products.GetActiveRhshfProductAsync(ct);
                var approved = approvedAmountOverride
                    ?? (c == profile.CurrentCycleNumber ? profile.ApprovedAmount : null)
                    ?? profile.Disbursements.Where(d => d.CycleNumber == c && d.Status == RhshfDisbursementStatus.Booked)
                        .Select(d => (decimal?)d.DisbursedAmount).FirstOrDefault();
                if (approved is not > 0)
                    return Result.Failure<CreditFacilityOrigin>("This cycle has no approved amount.");
                return Result.Success(FacilityOrigins.ForRhshf(profile, c, approved.Value, offer, product));
            }
            case FacilityTrack.Namp:
            {
                var app = await _namp.GetByIdWithDetailsAsync(sourceId, ct);
                if (app is null)
                    return Result.Failure<CreditFacilityOrigin>("NAMP application not found.");
                var product = app.LoanProductId == Guid.Empty ? null : await _products.GetByIdAsync(app.LoanProductId, ct);
                var origin = FacilityOrigins.ForNamp(app, product);
                if (approvedAmountOverride is { } over && origin.ApprovedAmount <= 0)
                    origin = origin with { ApprovedAmount = over, FacilityLimit = over };
                return origin.ApprovedAmount > 0 ? Result.Success(origin) : Result.Failure<CreditFacilityOrigin>("The application has no loan amount.");
            }
            case FacilityTrack.Corporate:
            {
                var app = await _corporate.GetByIdAsync(sourceId, ct);
                if (app is null)
                    return Result.Failure<CreditFacilityOrigin>("Loan application not found.");
                var product = app.LoanProductId == Guid.Empty ? null : await _products.GetByIdAsync(app.LoanProductId, ct);
                var offer = _offerLetters is null ? null
                    : FacilityOrigins.CurrentCorporateOffer(await _offerLetters.GetAllByLoanApplicationIdAsync(app.Id, ct));
                var origin = FacilityOrigins.ForCorporate(app, product, offer);
                if (approvedAmountOverride is { } over && origin.ApprovedAmount <= 0)
                    origin = origin with { ApprovedAmount = over, FacilityLimit = over };
                return origin.ApprovedAmount > 0 ? Result.Success(origin) : Result.Failure<CreditFacilityOrigin>("The application has no approved amount.");
            }
            default:
                // A programme track (CRMS-LR-019): its adapter builds the origin from the programme mapping the facility is sourced from.
                return _programmes?.ForTrack(track) is { } adapter
                    ? await adapter.BuildOriginAsync(sourceId, ct)
                    : Result.Failure<CreditFacilityOrigin>("Unknown loan track.");
        }
    }

    public async Task<string?> RepaymentAccountAsync(FacilityTrack track, Guid sourceId, CancellationToken ct = default) => track switch
    {
        FacilityTrack.Rhshf => (await _rhshf.GetByIdAsync(sourceId, ct))?.BoaAccountNumber,
        FacilityTrack.Namp => (await _namp.GetByIdAsync(sourceId, ct))?.BoaAccountNumber,
        FacilityTrack.Corporate => (await _corporate.GetByIdAsync(sourceId, ct))?.AccountNumber,
        _ => _programmes?.ForTrack(track) is { } adapter ? await adapter.RepaymentAccountAsync(sourceId, ct) : null,
    };
}
