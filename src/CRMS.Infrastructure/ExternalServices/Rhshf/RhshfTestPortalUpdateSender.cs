using CRMS.Application.Rhshf.Webhooks;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Application.Servicing;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.ExternalServices.Rhshf;

/// <summary>What a test update to the portal carries.</summary>
public enum RhshfTestPortalUpdateMode
{
    /// <summary>The recommendation block with a recommended loan that no longer adds up to its EOPs.</summary>
    WrongTotals,
    /// <summary>The block exactly as a real update would carry it.</summary>
    Correct,
    /// <summary>No recommendation block at all.</summary>
    WithoutRecommendation,
}

/// <summary>
/// Sends the RH-SHF portal a hand-made update for the joint test of the recommendation block (CRMSQA#25):
/// wrong totals (the portal should hold the case), the correct block again (it should release the hold),
/// or no block (it should go back to the full EOP). The CRMS never sends the first or the last on its
/// own, so the test needs a way to.
/// <para>
/// Refused outside a test environment. Each send first adds a line to the case's history, which moves stateVersion on,
/// so every test update is newer than the one before and a real update afterwards is newer still. The
/// update is built exactly as a real one, signed the same way and posted to the case's callback address
/// once, with no retries: a retry would be rebuilt from the case and lose the alteration.
/// </para>
/// </summary>
public class RhshfTestPortalUpdateSender
{
    private readonly IRhshfCreditProfileRepository _profiles;
    private readonly IRhshfCallbackAttemptRepository _attempts;
    private readonly RhshfCallbackDispatcher _dispatcher;
    private readonly IRhshfCallbackService _callbacks;
    private readonly IUnitOfWork _uow;
    private readonly IServicingEnvironment _environment;
    private readonly ILogger<RhshfTestPortalUpdateSender> _logger;

    public RhshfTestPortalUpdateSender(
        IRhshfCreditProfileRepository profiles, IRhshfCallbackAttemptRepository attempts, RhshfCallbackDispatcher dispatcher,
        IRhshfCallbackService callbacks, IUnitOfWork uow, IServicingEnvironment environment, ILogger<RhshfTestPortalUpdateSender> logger)
    {
        _profiles = profiles;
        _attempts = attempts;
        _dispatcher = dispatcher;
        _callbacks = callbacks;
        _uow = uow;
        _environment = environment;
        _logger = logger;
    }

    /// <summary>
    /// The environments the test updates may be sent from, by the name switches are approved for
    /// (Servicing:EnvironmentName). Not the host environment: TEST runs as ASP.NET "Production" too, so that
    /// cannot tell the two apart. A host with no name of its own, or any other name, is treated as production.
    /// </summary>
    private static readonly HashSet<string> TestEnvironments = new(StringComparer.OrdinalIgnoreCase)
    {
        "TEST", "UAT", "Staging", "Development", "Local",
    };

    public static bool AllowedIn(string environmentName) => TestEnvironments.Contains(environmentName);

    public bool IsAvailable => AllowedIn(_environment.Name);

    /// <returns>What was sent and how the portal answered, in words for the officer.</returns>
    public async Task<Result<string>> SendAsync(string reference, Guid actorUserId, RhshfTestPortalUpdateMode mode, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return Result.Failure<string>($"Test updates to the portal can only be sent from a test environment, not {_environment.Name}.");

        var profile = await _profiles.GetByReferenceAsync(reference, ct);
        if (profile is null)
            return Result.Failure<string>("Case not found.");
        if (string.IsNullOrWhiteSpace(profile.CallbackUrl))
            return Result.Failure<string>("The case has no portal callback address.");

        // The test update stands in for the latest real one, so the portal handles it the same way.
        var last = (await _attempts.GetByProfileAsync(profile.Id, ct))
            .Where(a => a.ServicingPortalEventId is null)
            .OrderByDescending(a => a.EventOccurredAt)
            .FirstOrDefault();
        var eventType = last?.EventType ?? RhshfCallbackEventType.OfferReady;

        var built = await _dispatcher.CaseStatusPayloadAsync(
            RhshfCallbackAttempt.CreateFirst(profile.Id, eventType, DateTime.UtcNow), profile, ct);
        if (mode != RhshfTestPortalUpdateMode.WithoutRecommendation && built.Recommendation is null)
            return Result.Failure<string>(
                "The case carries no recommendation block to send: it needs a reduced recommendation and an offer or approval first.");

        var description = mode switch
        {
            RhshfTestPortalUpdateMode.WrongTotals => "recommendation block with wrong totals",
            RhshfTestPortalUpdateMode.Correct => "recommendation block as it stands",
            _ => "no recommendation block",
        };
        profile.RecordTestPortalUpdate(actorUserId, description);
        await _uow.SaveChangesAsync(ct);

        // Rebuilt after the history line, so it carries the new stateVersion.
        var payload = await _dispatcher.CaseStatusPayloadAsync(
            RhshfCallbackAttempt.CreateFirst(profile.Id, eventType, DateTime.UtcNow), profile, ct);
        payload = mode switch
        {
            RhshfTestPortalUpdateMode.WrongTotals => payload with
            {
                Recommendation = payload.Recommendation! with
                {
                    RecommendedLoanAmount = payload.Recommendation.RecommendedLoanAmount + 1m,
                },
            },
            RhshfTestPortalUpdateMode.WithoutRecommendation => payload with { Recommendation = null },
            _ => payload,
        };

        var result = await _callbacks.SendAsync(profile.CallbackUrl, payload, ct);
        _logger.LogInformation(
            "RH-SHF test portal update ({Mode}) for {Reference}, stateVersion {StateVersion}, event {EventId}: {Outcome}",
            mode, profile.Reference, payload.StateVersion, payload.EventId,
            result.Succeeded ? $"HTTP {result.StatusCode}" : result.ErrorMessage ?? $"HTTP {result.StatusCode}");

        var sent = $"Sent {description} as {eventType.ToExternalEventType()}, stateVersion {payload.StateVersion}.";
        return result.Succeeded
            ? Result.Success($"{sent} The portal answered {result.StatusCode}.")
            : Result.Failure<string>($"{sent} The portal did not accept it: {result.ErrorMessage ?? $"HTTP {result.StatusCode}"}.");
    }
}
