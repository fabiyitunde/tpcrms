using CRMS.Application.Rhshf.Interfaces;
using CRMS.Application.Rhshf.Webhooks;
using CRMS.Application.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.ExternalServices.Rhshf;

/// <summary>
/// Owns the actual "send one due attempt, schedule a retry or give up" logic (design doc §4.4,
/// Phase 10) — extracted out of RhshfCallbackBackgroundService so it's directly unit-testable
/// against an in-memory DbContext + a fake IRhshfCallbackService, without needing to drive a
/// BackgroundService's infinite ExecuteAsync loop. The background service is a thin poll-loop
/// wrapper around this class.
/// </summary>
public class RhshfCallbackDispatcher
{
    public const int MaxAttempts = 5;

    // Attempt 1->2, 2->3, 3->4, 4->5 — sums to ~26 minutes, matching the brief's "~5 attempts over
    // ~30 minutes" without needing a formula that could overshoot on a slow attempt.
    public static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(3),
        TimeSpan.FromMinutes(7),
        TimeSpan.FromMinutes(15),
    ];

    private readonly CRMSDbContext _db;
    private readonly IRhshfCreditProfileRepository _profileRepo;
    private readonly IRhshfCallbackAttemptRepository _attemptRepo;
    private readonly IRhshfOfferRepository _offerRepo;
    private readonly IRhshfCallbackService _callbackService;
    private readonly IUnitOfWork _uow;
    private readonly IRhshfPublicUrlProvider _urls;
    private readonly ILogger<RhshfCallbackDispatcher> _logger;
    private readonly ICreditFacilityRepository? _facilities;
    private readonly IServicingSwitches? _switches;

    public RhshfCallbackDispatcher(
        CRMSDbContext db,
        IRhshfCreditProfileRepository profileRepo,
        IRhshfCallbackAttemptRepository attemptRepo,
        IRhshfOfferRepository offerRepo,
        IRhshfCallbackService callbackService,
        IUnitOfWork uow,
        IRhshfPublicUrlProvider urls,
        ILogger<RhshfCallbackDispatcher> logger,
        ICreditFacilityRepository? facilities = null,
        IServicingSwitches? switches = null)
    {
        _facilities = facilities;
        _switches = switches;
        _db = db;
        _profileRepo = profileRepo;
        _attemptRepo = attemptRepo;
        _offerRepo = offerRepo;
        _callbackService = callbackService;
        _uow = uow;
        _urls = urls;
        _logger = logger;
    }

    public async Task<int> ProcessDueAttemptsAsync(CancellationToken ct = default)
    {
        var due = await _attemptRepo.GetDueAsync(DateTime.UtcNow, ct);
        foreach (var attempt in due)
            await ProcessAttemptAsync(attempt.Id, ct);

        return due.Count;
    }

    public async Task ProcessAttemptAsync(Guid attemptId, CancellationToken ct = default)
    {
        var attempt = await _db.RhshfCallbackAttempts.FindAsync([attemptId], ct);
        if (attempt is null)
            return;

        var profile = await _profileRepo.GetByIdAsync(attempt.RhshfCreditProfileId, ct);
        if (profile is null)
        {
            _logger.LogWarning(
                "RH-SHF callback attempt {AttemptId}: profile {ProfileId} not found — cannot build payload",
                attemptId, attempt.RhshfCreditProfileId);
            attempt.RecordResult(succeeded: false, responseStatusCode: null);
            await _uow.SaveChangesAsync(ct);
            return;
        }

        var payload = attempt.ServicingPortalEventId is { } servicingEventId
            ? await ServicingPayloadAsync(servicingEventId, ct)
            : await CaseStatusPayloadAsync(attempt, profile, ct);
        if (payload is null)
        {
            _logger.LogError("RH-SHF callback attempt {AttemptId}: servicing event {ServicingEventId} not found — nothing to send",
                attemptId, attempt.ServicingPortalEventId);
            attempt.RecordResult(succeeded: false, responseStatusCode: null);
            await _uow.SaveChangesAsync(ct);
            return;
        }
        var result = await _callbackService.SendAsync(profile.CallbackUrl, payload, ct);

        attempt.RecordResult(result.Succeeded, result.StatusCode);

        if (!result.Succeeded)
        {
            if (attempt.AttemptNumber < MaxAttempts)
            {
                var delay = RetryDelays[Math.Min(attempt.AttemptNumber - 1, RetryDelays.Length - 1)];
                var retry = attempt.CreateRetry(DateTime.UtcNow.Add(delay));
                await _attemptRepo.AddAsync(retry, ct);

                _logger.LogWarning(
                    "RH-SHF callback {EventId} attempt {AttemptNumber} failed for {Reference} — retrying in {Delay}",
                    attempt.EventId, attempt.AttemptNumber, profile.Reference, delay);
            }
            else
            {
                _logger.LogError(
                    "RH-SHF callback {EventId} for {Reference} exhausted all {MaxAttempts} attempts — manual reconciliation required. Last error: {Error}",
                    attempt.EventId, profile.Reference, MaxAttempts, result.ErrorMessage ?? $"HTTP {result.StatusCode}");
            }
        }

        await _uow.SaveChangesAsync(ct);
    }

    /// <summary>A servicing update (repayment, balance, settlement) sends exactly what was raised: it
    /// reports a moment, so a retry must not restate it from today's figures.</summary>
    private async Task<object?> ServicingPayloadAsync(Guid servicingEventId, CancellationToken ct)
    {
        var stored = await _db.ServicingPortalEvents.AsNoTracking().FirstOrDefaultAsync(e => e.Id == servicingEventId, ct);
        if (stored is null)
            return null;
        using var doc = System.Text.Json.JsonDocument.Parse(stored.PayloadJson);
        return doc.RootElement.Clone();
    }

    private async Task<object> CaseStatusPayloadAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt attempt,
        Domain.Aggregates.Rhshf.RhshfCreditProfile profile, CancellationToken ct)
    {
        // URLs resolved here rather than in the builder: the public host is Infrastructure
        // configuration, and the builder lives in Application.
        var offer = await _offerRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);

        // The facility rides on FACILITY_BOOKED, which is only ever queued while the switch was on, and
        // gives the final outcome its loan number while the switch is on now.
        var loanDetails = _switches?.PortalEventsEnabled == true;
        var facility = _facilities is not null
                       && (attempt.EventType == RhshfCallbackEventType.FacilityBooked
                           || (loanDetails && attempt.EventType == RhshfCallbackEventType.Decided))
            ? await _facilities.GetBySourceAsync(FacilityTrack.Rhshf, profile.Id, profile.CurrentCycleNumber, ct)
            : null;

        return RhshfWebhookPayloadBuilder.Build(
            profile, attempt.EventType, attempt.EventId, attempt.EventOccurredAt, offer,
            offerUrl: _urls.OfferUrl(profile.Reference), profilingUrl: _urls.ProfilingUrl(profile.Reference),
            facility: facility, includeLoanDetails: loanDetails);
    }
}
