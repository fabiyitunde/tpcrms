using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Portfolio;

/// <summary>
/// The Farmers Portal's attribute feed (CRMS-LR-017 P-FEED): one message per booked RH-SHF facility, keyed by the CRMS facility id, with the
/// FAC, programme, season, state, LGA, crops and EOPs the portal holds, and the EOP value approved but not yet assigned. The portal sends it
/// when a booking is confirmed and when a FAC's state or LGA changes, so the dashboard's geography and season filters work without the CRMS
/// reading the portal's database. Each message is applied once, by the portal's message id (held unique by the database); a message older
/// than the facility's newest applied one is kept but never applied over it. Nothing here is exposure: EOP values are programme figures
/// (EXP-008, PORT-003).
/// </summary>
public class PortfolioFeedService
{
    public const string UnknownFacility = "No CRMS facility carries that id or reference.";

    private readonly IPortfolioRepository _repo;
    private readonly PortfolioAccessService _access;

    public PortfolioFeedService(IPortfolioRepository repo, PortfolioAccessService access)
    {
        _repo = repo;
        _access = access;
    }

    public async Task<ApplicationResult<PortfolioAttributeResultDto>> ReceiveAsync(PortfolioAttributeMessage message, string bodySha256, CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct))
            return ApplicationResult<PortfolioAttributeResultDto>.Failure(PortfolioAccessService.NotEnabled);
        if (string.IsNullOrWhiteSpace(message.MessageId))
            return ApplicationResult<PortfolioAttributeResultDto>.Failure("messageId is required.");
        if (message.FacilityId is null && string.IsNullOrWhiteSpace(message.FacilityReference))
            return ApplicationResult<PortfolioAttributeResultDto>.Failure("facilityId or facilityReference is required.");
        if (message.ApprovedEopValue < 0 || message.AssignedEopValue < 0)
            return ApplicationResult<PortfolioAttributeResultDto>.Failure("EOP values cannot be negative.");

        var messageId = message.MessageId.Trim();
        // The same message again: the first answer, nothing changed.
        if (await _repo.FindAttributeAsync(PortfolioFacilityAttribute.PortalSource, messageId, ct) is { } seen)
            return ApplicationResult<PortfolioAttributeResultDto>.Success(new(seen.MessageId, true, seen.Outcome.ToString(), seen.FacilityReference, seen.ReceivedAt));

        var facility = await _repo.FindFacilityAsync(message.FacilityId, message.FacilityReference, ct);
        var outcome = PortfolioFeedOutcome.Applied;
        if (facility is null)
            outcome = PortfolioFeedOutcome.UnknownFacility;
        else if (await _repo.GetLatestAppliedSequenceAsync(facility.Id, ct) is { } latest && message.Sequence <= latest)
            outcome = PortfolioFeedOutcome.OutOfOrder;

        var now = _access.UtcNow;
        var row = PortfolioFacilityAttribute.Receive(messageId, message.Sequence, facility?.Id, facility?.FacilityReference ?? message.FacilityReference ?? "",
            message.FacId, message.Programme, message.Season, message.State, message.Lga, message.Crops, message.EopIds, message.ApprovedEopValue,
            message.AssignedEopValue, message.Currency, (message.OccurredAt ?? now).ToUniversalTime(), now, bodySha256, outcome);
        await _repo.AddAttributeAsync(row, ct);
        if (!await _repo.TrySaveAsync(ct))
        {
            // Another delivery of the same message won the race: answer as it was answered.
            var first = await _repo.FindAttributeAsync(PortfolioFacilityAttribute.PortalSource, messageId, ct);
            return first is null
                ? ApplicationResult<PortfolioAttributeResultDto>.Failure("The message could not be recorded. Send it again.")
                : ApplicationResult<PortfolioAttributeResultDto>.Success(new(first.MessageId, true, first.Outcome.ToString(), first.FacilityReference, first.ReceivedAt));
        }
        await _access.AuditAsync("Attribute feed", PortfolioAuditAction.FeedReceived, null, "Farmers Portal", new { messageId, message.Sequence }, null,
            outcome.ToString(), row.FacilityReference, ct: ct);
        return ApplicationResult<PortfolioAttributeResultDto>.Success(new(row.MessageId, false, outcome.ToString(), row.FacilityReference, now));
    }

    public async Task<ApplicationResult<List<PortfolioAttributeDto>>> GetAsync(Guid userId, Guid? facilityId, CancellationToken ct = default)
    {
        if (!await _access.EnabledAsync(ct)) return ApplicationResult<List<PortfolioAttributeDto>>.Failure(PortfolioAccessService.NotEnabled);
        var scope = await _access.ScopeAsync(userId, ct);
        if (!scope.CanView) return ApplicationResult<List<PortfolioAttributeDto>>.Failure(PortfolioAccess.NotAllowed);
        var rows = await _repo.GetAttributesAsync(facilityId, 200, ct);
        return ApplicationResult<List<PortfolioAttributeDto>>.Success(rows
            .Where(a => scope.AllProgrammes || scope.Allows(a.Programme ?? Domain.Aggregates.Servicing.SwitchProgrammes.Rhshf))
            .Select(a => new PortfolioAttributeDto(a.MessageId, a.Sequence, a.FacilityReference, scope.Show(a.FacId), a.Programme, a.Season, a.State, a.Lga,
                a.Crops, a.EopIds, a.ApprovedEopValue, a.AssignedEopValue, a.UnassignedEopValue, a.Outcome.ToString(), a.ReceivedAt)).ToList());
    }
}
