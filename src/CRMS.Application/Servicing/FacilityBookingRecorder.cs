using CRMS.Application.PartyExposure;
using CRMS.Domain.Aggregates.PartyExposure;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing;

/// <summary>The identifiers the exposure lookup searches on. None is stored on the facility.</summary>
public record FacilityBorrowerIdentifiers(string? Bvn, string? Nin, IReadOnlyList<string> Nubans);

/// <summary>
/// Keeps the facility record in step with the three booking paths (CRMS-LR-003). Each path calls
/// <see cref="CheckExposureAsync"/> just before it books (a lookup made only while the
/// FacilityExposureCheckAtBooking switch is on), and <see cref="RecordAsync"/> once it knows
/// what core banking said.
/// <para>
/// Neither call can stop or fail a booking. The case's own record of the booking is saved first, by
/// the path itself, exactly as before; the facility is saved after it, separately, and a failure there
/// is logged and left for the startup back-fill to repair: it adds the facility of a disbursed loan
/// that has none, and completes one left holding no loan (recorded as failed, say) once the case shows
/// the loan disbursed. Money that moved is never reported as a
/// failure because the CRMS's new record of it could not be written.
/// </para>
/// </summary>
public interface IFacilityBookingRecorder
{
    /// <summary>The Farmer 360 lookup before a booking, or null when the FacilityExposureCheckAtBooking
    /// switch is off and no lookup is made.</summary>
    Task<FacilityExposureResult?> CheckExposureAsync(
        CreditFacilityOrigin origin, FacilityBorrowerIdentifiers identifiers, Guid? userId, CancellationToken ct = default);

    /// <summary>Finds the facility for the case and cycle, or creates it, records the attempt and saves.
    /// Returns null when it could not.</summary>
    Task<CreditFacility?> RecordAsync(
        CreditFacilityOrigin origin, FacilityBookingAttemptDetails attempt, CancellationToken ct = default);
}

public class FacilityBookingRecorder : IFacilityBookingRecorder
{
    /// <summary>The purpose written to the exposure lookup log. Internal to the CRMS, so not one of the
    /// purposes the portal may send.</summary>
    public const string ExposurePurpose = "FACILITY_BOOKING_CHECK";

    private readonly ICreditFacilityRepository _facilities;
    private readonly IPartyExposureService? _exposure;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<FacilityBookingRecorder> _logger;
    private readonly IFineractDirectService? _cbs;
    private readonly IFinancialSwitches? _switches;
    private readonly IFacilityBookingRequestRepository? _requests;
    private readonly Booking.IFacilityBookingEvents? _events;

    public FacilityBookingRecorder(
        ICreditFacilityRepository facilities, IUnitOfWork uow, ILogger<FacilityBookingRecorder> logger,
        IPartyExposureService? exposure = null, IFineractDirectService? cbs = null, IFinancialSwitches? switches = null,
        IFacilityBookingRequestRepository? requests = null, Booking.IFacilityBookingEvents? events = null)
    {
        _facilities = facilities;
        _uow = uow;
        _logger = logger;
        _exposure = exposure;
        _cbs = cbs;
        _switches = switches;
        _requests = requests;
        _events = events;
    }

    /// <summary>
    /// The disbursement date core banking holds for a disbursed loan, read back (CRMSQA#9): the date its
    /// interest and schedule run from, which need not be the day the officer pressed the button. Null when
    /// it cannot be read; the money has moved by then, so a failed read never fails anything.
    /// </summary>
    public static async Task<DateOnly?> ReadCoreBankingDisbursedOnAsync(IFineractDirectService cbs, long loanId, CancellationToken ct)
    {
        try
        {
            var loan = await cbs.GetLoanDetailAsync(loanId, ct);
            return loan.IsSuccess && loan.Value.DisbursementDate is { } date ? DateOnly.FromDateTime(date) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public async Task<FacilityExposureResult?> CheckExposureAsync(
        CreditFacilityOrigin origin, FacilityBorrowerIdentifiers identifiers, Guid? userId, CancellationToken ct = default)
    {
        // The lookup reads live balances from core banking (up to 1.5 seconds) and writes a lookup-log row
        // before every booking, so it waits on its own two-person switch. Off, nothing is looked up and
        // the attempt carries no exposure; the facility record is still kept.
        bool on;
        try
        {
            on = await _switches.SwitchedOnAsync(FinancialSwitchNames.FacilityExposureCheckAtBooking, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Facility {Reference}: the exposure-check switch could not be read; no lookup is made.", origin.FacilityReference);
            on = false;
        }
        if (!on)
            return null;

        if (_exposure is null)
            return new FacilityExposureResult(MatchStatuses.Error, 0, 0, null, null, "Exposure lookup is not available.");

        var nubans = identifiers.Nubans.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct().ToList();
        var bvn = string.IsNullOrWhiteSpace(identifiers.Bvn) ? null : identifiers.Bvn.Trim();
        var nin = string.IsNullOrWhiteSpace(identifiers.Nin) ? null : identifiers.Nin.Trim();
        if (bvn is null && nin is null && nubans.Count == 0)
            return new FacilityExposureResult(MatchStatuses.NoMatch, 0, 0, null, null, "No identifier to look the borrower up by.");

        var requestId = $"booking-{origin.FacilityReference}-{Guid.NewGuid():N}";
        var started = DateTime.UtcNow;
        try
        {
            var response = await _exposure.LookupAsync(requestId,
                new ExposureQuery(bvn, nin, nubans, IncludeClosed: false, HistoryMonths: 0, FetchLiveBalances: true), ct);
            var result = Summarise(response, origin.SourceReference);

            // Best effort: the lookup log is the CRMSQA#4 audit, but it must not cost the booking.
            try
            {
                await _exposure.RecordLookupAsync(PartyExposureLookupLog.Record(
                    requestId, ExposurePurpose, userId?.ToString(), null, origin.FacilityReference, null,
                    bvn is null ? null : _exposure.HashIdentifier(bvn), nin is null ? null : _exposure.HashIdentifier(nin),
                    nubans.Select(_exposure.HashIdentifier).ToList(), response.MatchStatus, response.Relationships.Count,
                    response.Summary.DirectFacilities, response.Summary.IndirectFacilities, response.Truncated,
                    !response.IdentityConsistency.Consistent, (int)(DateTime.UtcNow - started).TotalMilliseconds, null), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Facility {Reference}: could not log the exposure lookup.", origin.FacilityReference);
            }

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Facility {Reference}: exposure lookup failed before booking; booking continues.", origin.FacilityReference);
            return new FacilityExposureResult(MatchStatuses.Error, 0, 0, null, null, "The exposure lookup could not be completed.");
        }
    }

    /// <summary>Counts the party's other open facilities, keeping borrower liability apart from every
    /// other role (FR-015). The case being booked turns up as the party's own application and is left out.</summary>
    public static FacilityExposureResult Summarise(PartyExposureResponse response, string ownCaseReference)
    {
        var others = response.Relationships
            .Where(r => !string.Equals(r.CaseReference, ownCaseReference, StringComparison.OrdinalIgnoreCase))
            .Where(r => !FacilityStatuses.IsEnded(r.Status))
            .ToList();
        var borrower = others.Count(r => r.RelationshipType is RelationshipTypes.Borrower or RelationshipTypes.CoBorrower);
        return new FacilityExposureResult(
            response.MatchStatus, borrower, others.Count - borrower,
            response.Summary.ActiveDirectOutstanding, response.Summary.ActiveContingentExposure,
            response.Summary.BalancesComplete ? null : "Some balances could not be read from Core Banking in time.");
    }

    public async Task<CreditFacility?> RecordAsync(
        CreditFacilityOrigin origin, FacilityBookingAttemptDetails attempt, CancellationToken ct = default)
    {
        CreditFacility? facility = null;
        try
        {
            facility = await _facilities.GetBySourceAsync(origin.Track, origin.SourceId, origin.Cycle, ct)
                       ?? await _facilities.GetByReferenceAsync(origin.FacilityReference, ct);
            if (facility is null)
            {
                if (!CreditFacility.NormaliseCurrency(origin.Currency).Valid)
                    _logger.LogWarning("Facility {Reference}: currency '{Currency}' is not a three-letter code; NGN is recorded.",
                        origin.FacilityReference, origin.Currency);
                var created = CreditFacility.Create(origin);
                if (created.IsFailure)
                {
                    _logger.LogWarning("Facility {Reference} not recorded: {Error}", origin.FacilityReference, created.Error);
                    return null;
                }
                facility = created.Value;
                await _facilities.AddAsync(facility, ct);
            }
            else if (facility.Track != origin.Track || facility.SourceId != origin.SourceId || facility.Cycle != origin.Cycle)
            {
                // The reference is taken by another case. Never write one case's booking onto another's facility.
                _logger.LogError(
                    "Facility reference {Reference} already belongs to {Track} {SourceId} cycle {Cycle}; booking for {OtherTrack} {OtherSource} not recorded.",
                    origin.FacilityReference, facility.Track, facility.SourceId, facility.Cycle, origin.Track, origin.SourceId);
                return null;
            }

            // The facility's disbursement date is core banking's. A path that did not read it back (corporate,
            // NAMP) has it read here, once, while the facility holds none.
            var disbursed = attempt.Outcome is FacilityBookingOutcome.Disbursed or FacilityBookingOutcome.BackFilled;
            if (disbursed && attempt.DisbursedOn is null && facility.DisbursementDate is null
                && attempt.CbsLoanId is { } loanId && _cbs is not null)
                attempt = attempt with { DisbursedOn = await ReadCoreBankingDisbursedOnAsync(_cbs, loanId, ct) };
            if (disbursed && attempt.DisbursedOn is null && facility.DisbursementDate is null && !facility.IsLive)
                _logger.LogWarning(
                    "Facility {Reference}: core banking gave no disbursement date for loan {LoanId}; the bank day of the booking is recorded instead (DisbursementDateFromCoreBanking = false).",
                    origin.FacilityReference, attempt.CbsLoanId);

            facility.RecordAttempt(attempt);
            await _uow.SaveChangesAsync(ct);
            await RecordRequestOutcomeAsync(facility, attempt, ct);
            return facility;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Facility {Reference}: booking attempt ({Outcome}, loan {LoanId}) could not be recorded. The case's own record stands; once the case shows the loan disbursed, the startup back-fill adds its facility, or completes one left holding no loan.",
                origin.FacilityReference, attempt.Outcome, attempt.CbsLoanId);
            if (facility is not null)
                _facilities.Forget(facility);
            return null;
        }
    }

    /// <summary>
    /// The booking request behind this booking (CRMS-LR-003 FR-007, FR-018), moved to what core banking said,
    /// with the update the portal hears. Only once the facility itself is saved, and it can never fail the booking.
    /// </summary>
    private async Task RecordRequestOutcomeAsync(CreditFacility facility, FacilityBookingAttemptDetails attempt, CancellationToken ct)
    {
        if (_requests is null)
            return;
        try
        {
            var request = await _requests.GetOpenForFacilityAsync(facility.Id, ct);
            if (request is null || !request.MayBook)
                return;
            var before = request.Status;
            var moved = request.RecordOutcome(facility, attempt.ErrorText, attempt.ActorUserId, attempt.ActorLabel ?? "Booking", DateTime.UtcNow);
            if (moved.IsFailure || request.Status == before)
                return;
            if (!await _requests.TrySaveAsync(ct))
                return;
            if (_events is null)
                return;
            var type = request.Status switch
            {
                FacilityBookingRequestStatus.Failed => RhshfCallbackEventType.FacilityBookingFailed,
                FacilityBookingRequestStatus.PendingReconciliation => RhshfCallbackEventType.FacilityBookingReconciliationRequired,
                _ => (RhshfCallbackEventType?)null,
            };
            if (type is { } t)
                await _events.RaiseAsync(facility, t, request, request.LastOutcomeText, ct: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Facility {Reference}: the booking request could not be moved on; the facility record stands.", facility.FacilityReference);
        }
    }
}

/// <summary>Turns what a booking path got back from core banking into an attempt to record.</summary>
public static class FacilityBookingAttemptFactory
{
    public static FacilityBookingAttemptDetails FromBooking(
        FineractBookingResult booking, decimal principal, Guid? userId, FacilityExposureResult? exposure,
        long? cbsClientId = null, string? errorText = null, DateOnly? disbursedOn = null)
    {
        var outcome = booking.Disbursed ? FacilityBookingOutcome.Disbursed
            : booking.AwaitingCoreBankingApproval ? FacilityBookingOutcome.AwaitingCoreBankingApproval
            : booking.OutcomeUnconfirmed ? FacilityBookingOutcome.OutcomeUnconfirmed
            : booking.LoanId > 0 ? FacilityBookingOutcome.CreatedNotDisbursed
            : FacilityBookingOutcome.Failed;

        return new FacilityBookingAttemptDetails(
            outcome, userId, null,
            CbsLoanId: booking.LoanId > 0 ? booking.LoanId : null,
            CbsLoanAccountNumber: string.IsNullOrWhiteSpace(booking.LoanAccountNumber) ? null : booking.LoanAccountNumber,
            CbsClientId: cbsClientId,
            Resumed: booking.Resumed,
            CoreBankingApproved: booking.Approved,
            Principal: principal,
            ErrorText: booking.Disbursed ? errorText : errorText ?? $"Not disbursed (status: {booking.Status}).",
            Exposure: exposure,
            // Core banking's disbursement date, when the path read it back; only a disbursed loan has one.
            DisbursedOn: booking.Disbursed ? disbursedOn : null);
    }

    public static FacilityBookingAttemptDetails FromFailure(
        string? error, Guid? userId, FacilityExposureResult? exposure, long? cbsClientId = null) =>
        new(FacilityBookingOutcome.Failed, userId, null, CbsClientId: cbsClientId,
            ErrorText: string.IsNullOrWhiteSpace(error) ? "Booking failed." : error, Exposure: exposure);
}
