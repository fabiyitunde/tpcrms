using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

// The rest of the CRMS-LR-006 contract (CRMSQA#10): the FACILITY_* and SCHEDULE_* update families, the
// logical booking status the portal keys its facility on, and the check that a booking still matches its
// case before the portal is told about it. Everything here is raised only while ServicingPortalEventsEnabled
// and ServicingPortalLifecycleUpdates are both on, through the same outbox as every other update.

/// <summary>
/// The booking status the portal shows (CRMS-LR-006 section 5, L6-BOOK), from the facility and whether its
/// booking has been reconciled with core banking. An approved offer with no facility is not a booking at
/// all: there is no status for it, and the portal reads have no facility to show (INT-002).
/// </summary>
public static class FacilityBookingStatus
{
    public const string BookingRequested = "BOOKING_REQUESTED";
    public const string BookingPending = "BOOKING_PENDING";
    public const string BookingUnknown = "BOOKING_UNKNOWN";
    public const string BookedPendingReconciliation = "BOOKED_PENDING_RECONCILIATION";
    public const string BookedReconciled = "BOOKED_RECONCILED";
    public const string BookingRejected = "BOOKING_REJECTED";

    /// <summary>Differences that say the booking itself does not agree with core banking or with its case.
    /// While one is open, a booked facility is not reconciled.</summary>
    public static readonly IReadOnlySet<ServicingExceptionType> BookingTypes = new HashSet<ServicingExceptionType>
    {
        ServicingExceptionType.LoanReferenceMismatch, ServicingExceptionType.BookedPrincipalMismatch,
        ServicingExceptionType.DrawnPrincipalMismatch, ServicingExceptionType.FacilityStatusMismatch,
        ServicingExceptionType.FacilityBorrowerMismatch, ServicingExceptionType.FacilityProgrammeMismatch,
        ServicingExceptionType.FacilitySeasonMismatch, ServicingExceptionType.FacilityEopMismatch,
        ServicingExceptionType.FacilityAmountMismatch, ServicingExceptionType.FacilityOfferVersionMismatch,
    };

    /// <param name="lastReconciledAt">When the facility's record last agreed with core banking; null if never.</param>
    /// <param name="openBookingException">Whether a difference about the booking is still open.</param>
    public static string Of(CreditFacility facility, DateTime? lastReconciledAt, bool openBookingException) => facility.Status switch
    {
        CreditFacilityStatus.BookingRequested => BookingRequested,
        // Core banking holds the loan, approved or not, but no money has moved.
        CreditFacilityStatus.BookingPending or CreditFacilityStatus.Booked => BookingPending,
        CreditFacilityStatus.PendingReconciliation => BookingUnknown,
        CreditFacilityStatus.BookingFailed or CreditFacilityStatus.Cancelled => BookingRejected,
        _ => lastReconciledAt is not null && !openBookingException ? BookedReconciled : BookedPendingReconciliation,
    };
}

/// <summary>
/// The facility as an update tells the portal about it (FACILITY_AMENDED, FACILITY_CLOSED): its booking
/// status and every identifier and amount the portal matches the facility on. <see cref="SnapshotHash"/>
/// covers everything but the facility's internal version and status, so a change the portal would see
/// is a new hash, and a status change that does not alter the booking (active to settled) is not.
/// </summary>
public record PortalFacilitySnapshot(
    string BookingStatus,
    string FacilityStatus,
    int FacilityVersion,
    string? FacId,
    string? Programme,
    string? Season,
    Guid? OfferId,
    int? OfferVersion,
    string Currency,
    decimal ApprovedAmount,
    decimal FacilityLimit,
    decimal? BookedPrincipal,
    decimal? DrawnPrincipal,
    long? CbsLoanId,
    string? LoanAccountNumber,
    long? CbsClientId,
    string? RepaymentAccountMasked,
    DateOnly? BookingDate,
    DateOnly? DisbursementDate,
    string SnapshotHash)
{
    public static PortalFacilitySnapshot Of(CreditFacility f, string bookingStatus)
    {
        var material = string.Join("|",
            bookingStatus, f.BorrowerPartyId, f.Programme, f.Season, f.OfferId?.ToString("N"),
            f.OfferVersion?.ToString(CultureInfo.InvariantCulture), f.Currency, Money(f.ApprovedAmount), Money(f.FacilityLimit),
            Money(f.BookedPrincipal), Money(f.DrawnPrincipal), f.CbsLoanId?.ToString(CultureInfo.InvariantCulture),
            f.CbsLoanAccountNumber, f.CbsClientId?.ToString(CultureInfo.InvariantCulture), f.RepaymentAccountNumberMasked,
            f.BookingDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            f.DisbursementDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
        return new PortalFacilitySnapshot(bookingStatus, Rhshf.Webhooks.RhshfWebhookPayloadBuilder.ToExternalFacilityStatus(f.Status),
            f.Version, f.BorrowerPartyId, f.Programme, f.Season, f.OfferId, f.OfferVersion, f.Currency, f.ApprovedAmount, f.FacilityLimit,
            f.BookedPrincipal, f.DrawnPrincipal, f.CbsLoanId, f.CbsLoanAccountNumber, f.CbsClientId, f.RepaymentAccountNumberMasked,
            f.BookingDate, f.DisbursementDate, hash);
    }

    private static string Money(decimal? v) => v?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
}

/// <summary>Core banking closed the loan account (FACILITY_CLOSED). Settlement is a separate update:
/// <see cref="SettlementFollows"/> says whether this closure reconciled with nothing open, so
/// FACILITY_SETTLED follows; until then the portal must not show the loan as settled.</summary>
public record PortalFacilityClosure(int CbsStatusCode, string? CbsStatus, DateTime DetectedAt, string ReconciliationStatus, bool SettlementFollows);

/// <summary>One instalment of a schedule update, as core banking scheduled it. Show it as given.</summary>
/// <param name="OutstandingScheduledPrincipal">Principal still to be repaid after this instalment, by the schedule.</param>
public record PortalScheduleInstalment(
    int Number,
    DateOnly FromDate,
    DateOnly DueDate,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal ChargesDue,
    decimal TotalDue,
    decimal OutstandingScheduledPrincipal);

/// <summary>
/// A schedule version (SCHEDULE_ISSUED for the first, SCHEDULE_AMENDED for each later one). Versions only go
/// up; a later version supersedes every earlier one, which stays retrievable from the schedule history read.
/// </summary>
public record PortalSchedulePayload(
    int ScheduleVersion,
    int? SupersedesScheduleVersion,
    string ScheduleHash,
    string ScheduleStatus,
    DateTime EffectiveAt,
    int ProjectionVersion,
    ServicingScheduleTerms? Terms,
    IReadOnlyList<PortalScheduleInstalment> Instalments);

public static class PortalScheduleContract
{
    /// <summary>The instalments with the principal left after each, worked down from the schedule's own
    /// principal: the schedule's arithmetic, not a recalculation.</summary>
    public static IReadOnlyList<PortalScheduleInstalment> Instalments(IReadOnlyList<ServicingScheduleRow> rows)
    {
        var left = rows.Sum(r => r.PrincipalDue);
        var list = new List<PortalScheduleInstalment>(rows.Count);
        foreach (var r in rows.OrderBy(r => r.Period))
        {
            left -= r.PrincipalDue;
            list.Add(new PortalScheduleInstalment(r.Period, r.FromDate, r.DueDate, r.PrincipalDue, r.InterestDue,
                r.FeesDue + r.PenaltiesDue, r.TotalDue, left));
        }
        return list;
    }
}

/// <summary>
/// Checks that a booked facility still matches the case it was booked from (CRMS-LR-006 section 5,
/// L6-BOOKVAL; INT-003 to INT-006): the FAC, programme, season, the EOPs it finances, the amount and
/// currency approved, and the offer. A booking that does not match is a reconciliation hold: each
/// difference is an exception for a person, and nothing about the facility goes to the portal until it is
/// resolved. Nothing is corrected. Only while ServicingPortalLifecycleUpdates is on.
/// </summary>
public class FacilityBookingCheck
{
    private readonly ILoanServicingRepository _repo;
    private readonly IRhshfCreditProfileRepository _profiles;
    private readonly IRhshfOfferRepository _offers;
    private readonly IFinancialSwitches _switches;

    public FacilityBookingCheck(ILoanServicingRepository repo, IRhshfCreditProfileRepository profiles, IRhshfOfferRepository offers,
        IFinancialSwitches switches)
    {
        _repo = repo;
        _profiles = profiles;
        _offers = offers;
        _switches = switches;
    }

    public Task<bool> EnabledAsync(CreditFacility facility, CancellationToken ct) =>
        _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalLifecycleUpdates, SwitchProgrammes.Of(facility), facility.ProductCode, ct);

    /// <summary>The differences between the facility and its case. Empty for a facility on another track.</summary>
    public async Task<List<ServicingFinding>> FindingsAsync(CreditFacility facility, CancellationToken ct)
    {
        if (facility.Track != FacilityTrack.Rhshf)
            return [];
        var profile = await _profiles.GetByIdAsync(facility.SourceId, ct);
        if (profile is null)
            return [new(ServicingExceptionType.FacilityBorrowerMismatch, ServicingExceptionSeverity.High,
                facility.SourceReference, "no case", "The case this facility was booked from cannot be found.")];
        var offer = await _offers.GetByProfileAndCycleAsync(profile.Id, facility.Cycle, ct);
        return Compare(facility, profile, offer);
    }

    public static List<ServicingFinding> Compare(CreditFacility f, RhshfCreditProfile profile, RhshfOffer? offer)
    {
        var findings = new List<ServicingFinding>();
        var facId = profile.FacId == Guid.Empty ? null : profile.FacId.ToString();
        if (!Same(f.BorrowerPartyId, facId))
            findings.Add(new(ServicingExceptionType.FacilityBorrowerMismatch, ServicingExceptionSeverity.High,
                facId ?? "(none)", f.BorrowerPartyId ?? "(none)", "The facility names a different FAC from the case it was booked from."));
        if (!Same(f.Programme, profile.ProgrammeCode))
            findings.Add(new(ServicingExceptionType.FacilityProgrammeMismatch, ServicingExceptionSeverity.High,
                profile.ProgrammeCode, f.Programme ?? "(none)", "The facility's programme differs from the case's."));
        if (!Same(f.Season, profile.SessionCode))
            findings.Add(new(ServicingExceptionType.FacilitySeasonMismatch, ServicingExceptionSeverity.High,
                profile.SessionCode, f.Season ?? "(none)", "The facility's farming season differs from the case's."));

        // The EOPs the case finances must add up to what the facility was booked for, each with its EOP id.
        // A case that predates the EOP lines has none to check.
        var eops = profile.FinancingEops.ToList();
        if (eops.Count > 0)
        {
            var financed = eops.Sum(e => e.LoanAmount);
            var missingIds = eops.Count(e => e.EopId is null);
            // CRMS-LR-003 BK-01: where the offer was approved below the EOP, the EOPs are checked against the EOP
            // total the facility recorded, and the offer only has to stay within it.
            var eopBasis = f.ApprovedEopAmount is { } eopTotal && eopTotal != f.ApprovedAmount ? eopTotal : f.ApprovedAmount;
            if (financed != eopBasis || missingIds > 0)
                findings.Add(new(ServicingExceptionType.FacilityEopMismatch, ServicingExceptionSeverity.High,
                    ServicingReconciliationRules.Money(eopBasis),
                    $"{ServicingReconciliationRules.Money(financed)} over {eops.Count} EOPs{(missingIds > 0 ? $", {missingIds} without an EOP id" : "")}",
                    "The EOPs the case now finances do not match the amount the facility was booked for."));
        }
        if (f.ApprovedEopAmount is { } eop && f.ApprovedAmount > eop)
            findings.Add(new(ServicingExceptionType.FacilityEopMismatch, ServicingExceptionSeverity.High,
                ServicingReconciliationRules.Money(eop), ServicingReconciliationRules.Money(f.ApprovedAmount),
                "The facility's approved amount is above the EOP total BOA approved."));

        var approved = profile.ApprovedAmount;
        var booked = f.BookedPrincipal ?? f.DrawnPrincipal;
        // A facility drawn in parts (BD-04) books what was drawn so far: within the approval, not equal to it.
        if (f.Drawdowns.Count > 0 && approved is { } limit && booked is { } drawn)
        {
            if (drawn > limit)
                findings.Add(new(ServicingExceptionType.FacilityAmountMismatch, ServicingExceptionSeverity.High,
                    ServicingReconciliationRules.Money(limit), ServicingReconciliationRules.Money(drawn),
                    "More has been drawn than the case approved. It is not accepted silently."));
        }
        else if (approved is { } a && booked is { } b && a != b)
            findings.Add(new(ServicingExceptionType.FacilityAmountMismatch, ServicingExceptionSeverity.High,
                ServicingReconciliationRules.Money(a), ServicingReconciliationRules.Money(b),
                "The principal booked differs from the amount the case approved. It is not accepted silently."));
        if (!string.Equals(f.Currency, string.IsNullOrWhiteSpace(profile.Currency) ? "NGN" : profile.Currency.Trim(), StringComparison.OrdinalIgnoreCase))
            findings.Add(new(ServicingExceptionType.FacilityAmountMismatch, ServicingExceptionSeverity.High,
                profile.Currency, f.Currency, "The facility's currency differs from the case's."));

        if (offer is not null && (f.OfferId != offer.Id || offer.Status != RhshfOfferStatus.Accepted))
            findings.Add(new(ServicingExceptionType.FacilityOfferVersionMismatch, ServicingExceptionSeverity.High,
                $"accepted offer {offer.Id:N}", f.OfferId is { } id ? $"offer {id:N} ({offer.Status})" : "no offer",
                "The facility was not booked on the case's accepted offer for this cycle."));
        else if (offer is not null && f.Cycle == profile.CurrentCycleNumber && f.OfferVersion is { } v && v != profile.OfferVersion)
            findings.Add(new(ServicingExceptionType.FacilityOfferVersionMismatch, ServicingExceptionSeverity.High,
                $"version {profile.OfferVersion}", $"version {v}", "The facility was booked on an earlier version of the offer."));

        return findings;
    }

    /// <summary>
    /// Whether the facility's updates are held: checks the booking, records each difference not already open
    /// or resolved for the same figures, and answers true while any is open. The caller saves.
    /// </summary>
    public async Task<bool> HoldAsync(CreditFacility facility, Guid? runId, DateTime now, CancellationToken ct)
    {
        if (!await EnabledAsync(facility, ct))
            return false;
        var findings = await FindingsAsync(facility, ct);
        var exceptions = await _repo.GetExceptionsAsync(facility.Id, ct);
        foreach (var f in findings)
        {
            if (exceptions.Any(x => x.ExceptionType == f.Type && x.Status == ServicingExceptionStatus.Resolved && x.ResolvedFor(f.Expected, f.Actual)))
                continue;
            var open = exceptions.FirstOrDefault(x => x.ExceptionType == f.Type && x.Status == ServicingExceptionStatus.Open);
            if (open is not null)
                open.SeenAgain(f.Expected, f.Actual, f.Detail, f.Severity, runId, now);
            else
                await _repo.AddExceptionAsync(ServicingReconciliationException.Open(facility.Id, facility.FacilityReference, f.Type,
                    f.Severity, f.Expected, f.Actual, f.Detail, runId, now), ct);
        }
        var stillOpen = exceptions.Any(x => x.Status == ServicingExceptionStatus.Open && IsCheckType(x.ExceptionType));
        var unresolved = findings.Any(f => !exceptions.Any(x => x.ExceptionType == f.Type && x.Status == ServicingExceptionStatus.Resolved
                                                                 && x.ResolvedFor(f.Expected, f.Actual)));
        return stillOpen || unresolved;
    }

    public static bool IsCheckType(ServicingExceptionType t) => t is ServicingExceptionType.FacilityBorrowerMismatch
        or ServicingExceptionType.FacilityProgrammeMismatch or ServicingExceptionType.FacilitySeasonMismatch
        or ServicingExceptionType.FacilityEopMismatch or ServicingExceptionType.FacilityAmountMismatch
        or ServicingExceptionType.FacilityOfferVersionMismatch;

    private static bool Same(string? a, string? b) =>
        string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Raises the FACILITY_AMENDED, FACILITY_CLOSED and SCHEDULE_* updates for one read of a facility
/// (CRMS-LR-006 section 5, 6; L6-ORDER, INT-008, INT-010, INT-011). Each is raised once: an amendment per
/// new facility snapshot, a closure once, a schedule version once. Versions only go up, so an older
/// schedule can never be sent after a newer one.
/// </summary>
public class ServicingLifecycleUpdates
{
    private readonly ILoanServicingRepository _repo;
    private readonly ServicingPortalEventWriter _portal;
    private readonly IFinancialSwitches _switches;

    public ServicingLifecycleUpdates(ILoanServicingRepository repo, ServicingPortalEventWriter portal, IFinancialSwitches switches)
    {
        _repo = repo;
        _portal = portal;
        _switches = switches;
    }

    public Task<bool> EnabledAsync(CreditFacility facility, CancellationToken ct) =>
        _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalLifecycleUpdates, SwitchProgrammes.Of(facility), facility.ProductCode, ct);

    public static string FacilityAmendedKey(Guid facilityId, string snapshotHash) => $"FA:{facilityId:N}:{snapshotHash[..32]}";
    public static string FacilityClosedKey(Guid facilityId) => $"FC:{facilityId:N}";
    public static string ScheduleKey(Guid facilityId, int scheduleVersion) => $"SV:{facilityId:N}:{scheduleVersion}";

    /// <param name="projections">Every snapshot of the facility, the one this read added included.</param>
    /// <param name="cbsStatusCode">Core banking's loan status as just read.</param>
    public async Task RaiseAsync(
        CreditFacility facility, IReadOnlyList<ServicingPortalEvent> raised, IReadOnlyList<LoanBalanceProjection> projections,
        LoanBalanceProjection current, ServicingReconciliationStatus status, int cbsStatusCode, string? cbsStatus, bool settles,
        DateTime now, string? correlationId, ISet<string> known, CancellationToken ct)
    {
        // Facility: amended when what the portal would see of it changed since it was last told.
        var exceptions = await _repo.GetExceptionsAsync(facility.Id, ct);
        var lastReconciled = projections.Where(p => p.ReconciliationStatus == ServicingReconciliationStatus.Clean)
            .Select(p => (DateTime?)p.AsOf).DefaultIfEmpty().Max();
        var openBooking = exceptions.Any(x => x.Status == ServicingExceptionStatus.Open && FacilityBookingStatus.BookingTypes.Contains(x.ExceptionType));
        var snapshot = PortalFacilitySnapshot.Of(facility, FacilityBookingStatus.Of(facility, lastReconciled, openBooking));
        var lastTold = LastFacilitySnapshotHash(raised);
        // Before any lifecycle update, the portal knows the facility from FACILITY_BOOKED, which was sent
        // while the booking was still to be reconciled; only a facility that has moved on is news.
        var changed = lastTold is null
            ? snapshot.BookingStatus != FacilityBookingStatus.BookedPendingReconciliation
            : lastTold != snapshot.SnapshotHash;
        if (changed)
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.FacilityAmended, FacilityAmendedKey(facility.Id, snapshot.SnapshotHash),
                now, correlationId, known, env => env with { Facility = snapshot }, ct);

        // Closed: core banking closed the loan account. Settlement, which needs the record to reconcile, is
        // its own update (FACILITY_SETTLED) and follows only when it does.
        if (cbsStatusCode is >= ServicingReconciliationRules.CbsClosed and < ServicingReconciliationRules.CbsOverpaid)
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.FacilityClosed, FacilityClosedKey(facility.Id), now, correlationId, known,
                env => env with
                {
                    Facility = snapshot,
                    Closure = new PortalFacilityClosure(cbsStatusCode, cbsStatus, now, ServicingPortalVocabulary.Status(status), settles),
                }, ct);

        // Schedule: the latest version, once. Versions skipped while the switch was off are not replayed; the
        // history read has them.
        // While schedule versions are on (CRMS-LR-004), the recorded versions own the SCHEDULE family: the
        // recorder sends SCHEDULE_ACTIVATED and SCHEDULE_SUPERSEDED, and the portal's schedule reads are
        // numbered by those versions. Sending SCHEDULE_ISSUED/AMENDED as well would give the portal a second,
        // differently numbered schedule stream, so they are sent only while schedule versions are off.
        if (await _switches.IsOnAsync(FinancialSwitchNames.ScheduleVersionsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return;
        var versions = PortalScheduleVersions.Build(projections);
        if (versions.Count == 0)
            return;
        var latest = versions[^1];
        var basis = projections.Where(p => p.IsAvailable && p.ScheduleHash == latest.ScheduleHash)
            .OrderByDescending(p => p.ProjectionVersion).First();
        var type = latest.ScheduleVersion == 1 ? RhshfCallbackEventType.ScheduleIssued : RhshfCallbackEventType.ScheduleAmended;
        await _portal.RaiseAsync(facility, type, ScheduleKey(facility.Id, latest.ScheduleVersion), now, correlationId, known,
            env => env with
            {
                Schedule = new PortalSchedulePayload(latest.ScheduleVersion, latest.ScheduleVersion > 1 ? latest.ScheduleVersion - 1 : null,
                    latest.ScheduleHash, "ACTIVE", latest.FirstSeenAt, latest.FromProjectionVersion,
                    BalanceProjectionBuilder.ReadTerms(basis.ScheduleTermsJson),
                    PortalScheduleContract.Instalments(BalanceProjectionBuilder.ReadSchedule(basis.ScheduleJson))),
            }, ct);
    }

    /// <summary>The snapshot hash of the last facility update the portal was sent with a facility block.</summary>
    public static string? LastFacilitySnapshotHash(IEnumerable<ServicingPortalEvent> raised)
    {
        var last = raised.Where(e => e.Family == ServicingPortalEventFamily.Facility
                                     && e.EventType is RhshfCallbackEventType.FacilityAmended or RhshfCallbackEventType.FacilityClosed)
            .OrderByDescending(e => e.FamilyVersion).FirstOrDefault();
        if (last is null)
            return null;
        using var doc = System.Text.Json.JsonDocument.Parse(last.PayloadJson);
        return doc.RootElement.TryGetProperty("facility", out var f) && f.TryGetProperty("snapshotHash", out var h) ? h.GetString() : null;
    }
}
