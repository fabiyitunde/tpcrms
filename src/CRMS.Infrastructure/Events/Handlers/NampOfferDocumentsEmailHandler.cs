using CRMS.Application.Namp.Commands;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Events.Handlers;

/// <summary>
/// Emails the applicant the offer documents as soon as ratification generates them. Runs after the
/// status change is committed; a failure is logged and swallowed, so an email that could not be queued
/// never undoes the ratification. Staff can send it again from the Offer Letter tab.
/// </summary>
public class NampOfferDocumentsEmailHandler : IDomainEventHandler<NampStatusChangedEvent>
{
    private readonly EmailNampOfferDocumentsHandler _email;
    private readonly ILogger<NampOfferDocumentsEmailHandler> _logger;

    public NampOfferDocumentsEmailHandler(EmailNampOfferDocumentsHandler email, ILogger<NampOfferDocumentsEmailHandler> logger)
    {
        _email = email;
        _logger = logger;
    }

    public async Task HandleAsync(NampStatusChangedEvent domainEvent, CancellationToken ct = default)
    {
        if (domainEvent.NewStatus != NampApplicationStatus.OfferGenerated)
            return;

        try
        {
            var result = await _email.Handle(new EmailNampOfferDocumentsCommand(domainEvent.NampApplicationId, UserId: null), ct);
            if (result.IsSuccess)
                _logger.LogInformation("NAMP offer documents queued to the applicant at {Email} for application {Id}",
                    result.Data, domainEvent.NampApplicationId);
            else
                _logger.LogWarning("NAMP offer documents not emailed for application {Id}: {Reason}",
                    domainEvent.NampApplicationId, result.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "NAMP offer documents email could not be queued for application {Id}", domainEvent.NampApplicationId);
        }
    }
}
