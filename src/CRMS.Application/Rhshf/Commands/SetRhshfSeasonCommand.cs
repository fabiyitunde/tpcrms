using CRMS.Application.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Sets a case's season by hand, for a session code that named neither (see
/// RhshfCreditProfile.SetSeason). The page offers it to SystemAdmin and Credit Officers.
/// <para>
/// Refused while an offer is open on the case: the offer states the old season's tenor and is booked
/// as it states, so changing the season under it would leave the case saying one thing and the loan
/// doing another.
/// </para>
/// </summary>
public record SetRhshfSeasonCommand(string Reference, Guid UserId, RhshfSeason Season, string Reason) : IRequest<ApplicationResult>;

public class SetRhshfSeasonHandler : IRequestHandler<SetRhshfSeasonCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfOfferRepository _offers;
    private readonly IUnitOfWork _uow;

    public SetRhshfSeasonHandler(IRhshfCreditProfileRepository repo, IRhshfOfferRepository offers, IUnitOfWork uow)
    {
        _repo = repo;
        _offers = offers;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(SetRhshfSeasonCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        var offer = await _offers.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);
        if (offer?.Status is RhshfOfferStatus.Generated or RhshfOfferStatus.AwaitingFacResponse or RhshfOfferStatus.Accepted)
            return ApplicationResult.Failure(
                "An offer stating the current season's tenor is open on this case, and the loan will be booked as it states. "
                + "The season can only be changed before an offer is issued.");

        var result = profile.SetSeason(request.Season, request.UserId, request.Reason);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
