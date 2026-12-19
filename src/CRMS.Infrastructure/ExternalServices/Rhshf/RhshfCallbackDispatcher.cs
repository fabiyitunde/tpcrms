using CRMS.Application.Rhshf.Interfaces;
using CRMS.Application.Rhshf.Webhooks;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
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
    private readonly IFinancialSwitches? _switches;
    private readonly Application.Programmes.IProgrammeAdapterRegistry? _programmes;
    private readonly IRhshfLoanRecommendationRepository? _recommendations;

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
        IFinancialSwitches? switches = null,
        Application.Programmes.IProgrammeAdapterRegistry? programmes = null,
        IRhshfLoanRecommendationRepository? recommendations = null)
    {
        _programmes = programmes;
        _recommendations = recommendations;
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

    /// <returns>How many due attempts were sent or given up on; one held by its switch is not counted.</returns>
    public async Task<int> ProcessDueAttemptsAsync(CancellationToken ct = default)
    {
        var due = await _attemptRepo.GetDueAsync(DateTime.UtcNow, ct);
        var processed = 0;
        foreach (var attempt in due)
            if (await ProcessAttemptAsync(attempt.Id, ct))
                processed++;

        return processed;
    }

    /// <returns>False when the attempt was held back (its switch is off) or no longer exists.</returns>
    public async Task<bool> ProcessAttemptAsync(Guid attemptId, CancellationToken ct = default)
    {
        var attempt = await _db.RhshfCallbackAttempts.FindAsync([attemptId], ct);
        if (attempt is null)
            return false;

        // A servicing update is sent only while ServicingPortalEventsEnabled is on now, not just when it
        // was raised: switched off since, it waits untouched, keeps its place and its attempt count, and
        // goes when the switch is on again (CRMS-LR-006). Case-status updates are never held.
        if (attempt.IsServicingUpdate && !await PortalEventsOnAsync(attempt, ct))
        {
            _logger.LogDebug("RH-SHF callback {EventId} ({EventType}) held: servicing portal events are switched off",
                attempt.EventId, attempt.EventType);
            return false;
        }

        // LR-006 L6-BOOKVAL: while the facility's booking does not match its case, nothing about it goes, its
        // FACILITY_BOOKED included. Only while ServicingPortalLifecycleUpdates is on.
        if (attempt.IsServicingUpdate && await BookingHeldAsync(attempt, ct))
        {
            _logger.LogInformation("RH-SHF callback {EventId} ({EventType}) held: the facility's booking does not match its case",
                attempt.EventId, attempt.EventType);
            return false;
        }

        // L6-ORDER at send time too: a repayment, balance or settlement update waits while the case's
        // FACILITY_BOOKED is still waiting to go (or to be retried), so the portal hears of the loan first.
        if (attempt.ServicingPortalEventId is not null
            && await _db.RhshfCallbackAttempts.AsNoTracking().AnyAsync(x =>
                x.RhshfCreditProfileId == attempt.RhshfCreditProfileId
                && x.EventType == RhshfCallbackEventType.FacilityBooked
                && !x.Succeeded && x.NextRetryAt != null, ct))
        {
            _logger.LogDebug("RH-SHF callback {EventId} ({EventType}) held: FACILITY_BOOKED for the case has not gone yet",
                attempt.EventId, attempt.EventType);
            return false;
        }

        var profile = await _profileRepo.GetByIdAsync(attempt.RhshfCreditProfileId, ct);
        // A programme's update (CRMS-LR-019: a CPF application or facility) has no RH-SHF case: it goes to the callback its programme
        // source registered for the participant. An RH-SHF case is found first, so nothing about RH-SHF sends changes.
        var target = profile is null && attempt.ServicingPortalEventId is not null && _programmes is not null
            ? await _programmes.PortalTargetAsync(attempt.RhshfCreditProfileId, ct)
            : null;
        if (profile is null && target?.CallbackUrl is null)
        {
            _logger.LogWarning(
                "RH-SHF callback attempt {AttemptId}: profile {ProfileId} not found — cannot build payload",
                attemptId, attempt.RhshfCreditProfileId);
            attempt.RecordResult(succeeded: false, responseStatusCode: null);
            await _uow.SaveChangesAsync(ct);
            return true;
        }
        var callbackUrl = profile?.CallbackUrl ?? target!.CallbackUrl!;
        var label = profile?.Reference ?? $"{target!.Programme} {attempt.RhshfCreditProfileId:N}";

        var payload = attempt.ServicingPortalEventId is { } servicingEventId
            ? await ServicingPayloadAsync(servicingEventId, ct)
            : await CaseStatusPayloadAsync(attempt, profile!, ct);
        if (payload is null)
        {
            _logger.LogError("RH-SHF callback attempt {AttemptId}: servicing event {ServicingEventId} not found — nothing to send",
                attemptId, attempt.ServicingPortalEventId);
            attempt.RecordResult(succeeded: false, responseStatusCode: null);
            await _uow.SaveChangesAsync(ct);
            return true;
        }
        var result = await _callbackService.SendAsync(callbackUrl, payload, ct);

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
                    attempt.EventId, attempt.AttemptNumber, label, delay);
            }
            else
            {
                _logger.LogError(
                    "RH-SHF callback {EventId} for {Reference} exhausted all {MaxAttempts} attempts — manual reconciliation required. Last error: {Error}",
                    attempt.EventId, label, MaxAttempts, result.ErrorMessage ?? $"HTTP {result.StatusCode}");
            }
        }

        await _uow.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>The facility a servicing update is about: the stored event's, or for FACILITY_BOOKED the one
    /// its event id names, else the case's current cycle. An attempt raised before the id named the
    /// facility carries a random id that names no facility, so it falls through to the cycle, read
    /// from the case when <paramref name="currentCycle"/> is not given.</summary>
    private async Task<CreditFacility?> FacilityOfAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt attempt, int? currentCycle, CancellationToken ct)
    {
        if (_facilities is null)
            return null;
        if (attempt.ServicingPortalEventId is { } servicingEventId)
        {
            var facilityId = await _db.ServicingPortalEvents.AsNoTracking()
                .Where(e => e.Id == servicingEventId).Select(e => (Guid?)e.FacilityId).FirstOrDefaultAsync(ct);
            return facilityId is { } id ? await _facilities.GetByIdAsync(id, ct) : null;
        }
        if (attempt.FacilityBookedFacilityId is { } named && await _facilities.GetByIdAsync(named, ct) is { } facility)
            return facility;
        currentCycle ??= (await _profileRepo.GetByIdAsync(attempt.RhshfCreditProfileId, ct))?.CurrentCycleNumber;
        return currentCycle is { } cycle
            ? await _facilities.GetBySourceAsync(FacilityTrack.Rhshf, attempt.RhshfCreditProfileId, cycle, ct)
            : null;
    }

    private async Task<bool> LifecycleOnAsync(Domain.Aggregates.Servicing.CreditFacility? facility, CancellationToken ct) =>
        facility is not null && _switches is not null
        && await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalLifecycleUpdates, SwitchProgrammes.Of(facility), facility.ProductCode, ct);

    private async Task<bool> BookingHeldAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt attempt, CancellationToken ct)
    {
        var facility = await FacilityOfAsync(attempt, null, ct);
        if (!await LifecycleOnAsync(facility, ct))
            return false;
        var open = await _db.ServicingReconciliationExceptions.AsNoTracking()
            .Where(x => x.FacilityId == facility!.Id && x.Status == ServicingExceptionStatus.Open)
            .Select(x => x.ExceptionType).ToListAsync(ct);
        return open.Any(FacilityBookingCheck.IsCheckType);
    }

    /// <summary>The LR-006 booking status of a facility as it stands now.</summary>
    private async Task<string> BookingStatusAsync(Domain.Aggregates.Servicing.CreditFacility facility, CancellationToken ct)
    {
        var lastReconciled = await _db.LoanBalanceProjections.AsNoTracking()
            .Where(p => p.FacilityId == facility.Id && p.ReconciliationStatus == ServicingReconciliationStatus.Clean)
            .MaxAsync(p => (DateTime?)p.AsOf, ct);
        var open = await _db.ServicingReconciliationExceptions.AsNoTracking()
            .Where(x => x.FacilityId == facility.Id && x.Status == ServicingExceptionStatus.Open)
            .Select(x => x.ExceptionType).ToListAsync(ct);
        return FacilityBookingStatus.Of(facility, lastReconciled, open.Any(FacilityBookingStatus.BookingTypes.Contains));
    }

    private async Task<bool> PortalEventsOnAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt attempt, CancellationToken ct)
    {
        if (_switches is null)
            return false;
        // A FACILITY_BOOKED from before its id named the facility finds the facility through the case's
        // cycle, so a switch turned on for that programme or product reaches it and it is not held for ever.
        var facility = await FacilityOfAsync(attempt, null, ct);
        // A programme update about an application has no facility yet: the programme it is for scopes the switch (CRMS-LR-019).
        var programme = SwitchProgrammes.Of(facility);
        if (programme is null && attempt.ServicingPortalEventId is not null && _programmes is not null
            && await _profileRepo.GetByIdAsync(attempt.RhshfCreditProfileId, ct) is null)
            programme = (await _programmes.PortalTargetAsync(attempt.RhshfCreditProfileId, ct))?.Programme;
        return await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, programme, facility?.ProductCode, ct);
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

    /// <summary>The case-status update for an attempt, built from the case as it stands now. Public for the TEST-only
    /// test sender (CRMSQA#25), which sends what a real update would carry and then alters it.</summary>
    public async Task<Application.Rhshf.Webhooks.RhshfWebhookPayload> CaseStatusPayloadAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt attempt,
        Domain.Aggregates.Rhshf.RhshfCreditProfile profile, CancellationToken ct)
    {
        // URLs resolved here rather than in the builder: the public host is Infrastructure
        // configuration, and the builder lives in Application.
        var offer = await _offerRepo.GetByProfileAndCycleAsync(profile.Id, profile.CurrentCycleNumber, ct);

        // The facility rides on FACILITY_BOOKED, which is only ever sent while the switch is on, and gives
        // the final outcome its loan number while the switch is on for it now.
        Domain.Aggregates.Servicing.CreditFacility? facility = null;
        var loanDetails = false;
        if (_facilities is not null && attempt.EventType == RhshfCallbackEventType.FacilityBooked)
        {
            facility = await FacilityOfAsync(attempt, profile.CurrentCycleNumber, ct);
            loanDetails = true;
        }
        else if (_facilities is not null && _switches is not null && attempt.EventType == RhshfCallbackEventType.Decided)
        {
            var current = await _facilities.GetBySourceAsync(FacilityTrack.Rhshf, profile.Id, profile.CurrentCycleNumber, ct);
            loanDetails = await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(current), current?.ProductCode, ct);
            facility = loanDetails ? current : null;
        }

        var bookingStatus = attempt.EventType == RhshfCallbackEventType.FacilityBooked && facility is not null && await LifecycleOnAsync(facility, ct)
            ? await BookingStatusAsync(facility, ct)
            : null;

        return RhshfWebhookPayloadBuilder.Build(
            profile, attempt.EventType, attempt.EventId, attempt.EventOccurredAt, offer,
            offerUrl: _urls.OfferUrl(profile.Reference), profilingUrl: _urls.ProfilingUrl(profile.Reference),
            facility: facility, includeLoanDetails: loanDetails, bookingStatus: bookingStatus,
            recommendation: _recommendations is not null && profile.CurrentRecommendedAmount is not null
                ? await _recommendations.GetLatestAsync(profile.Id, profile.CurrentCycleNumber, ct)
                : null);
    }
}
