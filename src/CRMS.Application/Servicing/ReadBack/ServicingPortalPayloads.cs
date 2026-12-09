using System.Text.Json;
using System.Text.Json.Serialization;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

/// <summary>
/// A servicing update to the RH-SHF portal (CRMS-LR-006, LR-010): new event types at schemaVersion 1,
/// sent on the same signed webhook as the case updates. Each carries the identifiers the portal keys on
/// (programme, participant type, case, cycle, FAC, facility) and never the FAC's name, and a version
/// counted per family so the portal can tell a gap or a replay in each stream. Exactly one of the
/// detail blocks is set, by event type.
/// </summary>
public record ServicingPortalEnvelope(
    string EventId,
    string EventType,
    int SchemaVersion,
    string Family,
    int FamilyVersion,
    DateTime OccurredAt,
    string? Programme,
    string ParticipantType,
    string? Season,
    string CaseReference,
    int Cycle,
    string? FacId,
    Guid FacilityId,
    string FacilityReference,
    string? LoanAccountNumber,
    string Currency,
    string? CorrelationId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalRepaymentPayload? Repayment = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalRepaymentReversalPayload? Reversal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalDebitFailurePayload? DebitFailure = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalBalancePayload? Balance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalSettlementPayload? Settlement = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalFacilitySnapshot? Facility = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalFacilityClosure? Closure = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalSchedulePayload? Schedule = null,
    /// <summary>SCHEDULE_ACTIVATED (CRMS-LR-004 EVT-SCH): the recorded schedule version. Named apart from
    /// <c>schedule</c>, which SCHEDULE_ISSUED and SCHEDULE_AMENDED carry (CRMS-LR-006).</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalScheduleVersionPayload? ActiveSchedule = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalScheduleSupersededPayload? ScheduleSuperseded = null,
    /// <summary>The booking lifecycle and drawdowns (CRMS-LR-003 EVT-BK).</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalBookingPayload? Booking = null,
    /// <summary>POSTING_STATUS_CHANGED (CRMS-LR-013 Stage I).</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalPostingPayload? Posting = null,
    /// <summary>REPAYMENT_RESERVED (CRMS-LR-011 Stage D): the room a repayment source was given on the loan.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalReservationPayload? Reservation = null,
    /// <summary>REPAYMENT_EXCESS_DETECTED and REPAYMENT_EXCESS_RESOLVED (CRMS-LR-011 Stage G).</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalExcessPayload? Excess = null,
    /// <summary>REPAYMENT_RECEIVED, REPAYMENT_HELD and REPAYMENT_REJECTED (CRMS-LR-007): a grain allocation's standing.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Grain.PortalGrainAllocationPayload? GrainAllocation = null,
    /// <summary>REPAYMENT_REVERSED and REPAYMENT_CONFIRMED raised by a CRMS correction (CRMS-LR-014 REV-R010, PT-REVVER, PM-NET): the
    /// correction, the original it corrects, what was reversed in all and what is left, and the correction's revision so the portal
    /// shows a reversal as its own line linked to the original and never as an edited repayment. Optional; schemaVersion 1.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Corrections.PortalCorrectionPayload? Correction = null,
    /// <summary>FACILITY_OPENING_BALANCE_CERTIFIED (CRMS-LR-015 H-PANEL): a historical facility's certified opening position.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalOpeningBalancePayload? OpeningBalance = null,
    /// <summary>The PROGRAMME_* updates (CRMS-LR-019 A19-EVT): the canonical programme contract the update is about. Optional; schemaVersion 1.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalProgrammePayload? ProgrammeDetail = null);

/// <summary>
/// The canonical programme contract on a PROGRAMME_* update (CRMS-LR-019 §8, A19-CANON): every identifier by id, never by name. The
/// participant is the programme source's own id; the legal borrower is the CRMS's resolution of it (A19-COOP); the approved offer is the
/// credit approval; the facility and core banking reference are present once booked. <c>status</c> is the subject's own status.
/// </summary>
public record PortalProgrammePayload(
    string ProgrammeId,
    string ParticipantType,
    string? ParticipantId,
    string? ApplicantId,
    string? LegalBorrowerId,
    string? LegalBorrowerType,
    string? SourceApplicationId,
    int? SourceApplicationVersion,
    Guid? ApplicationId,
    string? ApplicationReference,
    string Status,
    decimal? RequestedAmount,
    decimal? ApprovedAmount,
    string? BorrowerStructure,
    string? PolicyCode,
    int? PolicyVersion,
    Guid? CreditApplicationId,
    Guid? ApprovedOfferId,
    string? ApprovedOfferReference,
    Guid? MappingId,
    Guid? FacilityId,
    string? FacilityReference,
    string? CbsReference,
    string? ExceptionType,
    string? ExceptionReference,
    string? Reason,
    IReadOnlyList<PortalProgrammeMember>? Members = null);

/// <summary>A member on a PROGRAMME_* update: the source's member id, what was asked, the sub-limit approved, and the member's own
/// facility when the structure books members. A member with no facility owes nothing.</summary>
public record PortalProgrammeMember(string MemberId, decimal Requested, decimal? SubLimit, string Status, string? FacilityReference);

/// <summary>
/// A historical facility's opening position, certified by IC and FC on the hashed snapshot and activated (CRMS-LR-015). Every
/// figure is as at the cutover and is core banking's, reconstructed and reconciled; nothing was posted. <c>status</c> is
/// CERTIFIED; the portal may show "opening balance certified on {certifiedOn}".
/// </summary>
public record PortalOpeningBalancePayload(
    string Status,
    DateOnly CertifiedOn,
    DateOnly CutoverDate,
    string CertificationReference,
    int CertificationVersion,
    string SnapshotHash,
    decimal OpeningPrincipal,
    decimal PostedInterest,
    decimal? AccruedInterest,
    decimal Charges,
    decimal OpeningTotal,
    decimal Due,
    decimal Overdue,
    decimal UnappliedCash);


/// <summary>
/// A repayment source's reservation on the loan (CRMS-LR-011): what it asked for, what the loan could take, in which order
/// and by which priority rule. Pending, never paid: only REPAYMENT_CONFIRMED is a repayment (MIX-R005).
/// </summary>
public record PortalReservationPayload(
    Guid ReservationId,
    string Source,
    string SourceKey,
    string? SourceReference,
    decimal Requested,
    decimal Reserved,
    decimal Cut,
    string Status,
    int Sequence,
    string PriorityRule,
    int PriorityRuleVersion,
    decimal OutstandingAtReserve,
    decimal ReservedBefore,
    DateTime ReservedAt,
    string? Reason);

/// <summary>
/// Value above what the loan could take (CRMS-LR-011 Stage G): its source, amount and what is done with it. Never a
/// negative balance; nothing is refunded without every approval (Dec 3).
/// </summary>
public record PortalExcessPayload(
    Guid CaseId,
    string CaseReference,
    string ExcessType,
    string? Source,
    string? SourceKey,
    string? SourceTransactionReference,
    decimal Amount,
    string Status,
    string? Treatment,
    DateTime DetectedAt,
    DateTime? ResolvedAt);

/// <summary>
/// A booking or drawdown update (CRMS-LR-003 EVT-BK): which request, which offer, how much, where it stands, and
/// the facility's state version. Never authority to book or pay anything: the portal records it.
/// </summary>
public record PortalBookingPayload(
    string SourceSystem,
    string? BookingRequestReference,
    string? InstructionReference,
    Guid? OfferId,
    int? OfferVersion,
    string Status,
    decimal ApprovedAmount,
    decimal FacilityLimit,
    decimal? BookedPrincipal,
    decimal? DrawnPrincipal,
    decimal UndrawnAmount,
    int StateVersion,
    string? DrawdownReference = null,
    decimal? DrawdownAmount = null,
    DateOnly? DrawdownDate = null,
    string? Reason = null);

/// <summary>
/// SCHEDULE_ACTIVATED (CRMS-LR-004 EVT-SCH): the schedule core banking now holds for the loan, as the CRMS
/// recorded it, with opening and closing principal per line. The portal shows it as given and never works a
/// schedule out itself.
/// </summary>
public record PortalScheduleVersionPayload(
    int ScheduleVersion,
    string Fingerprint,
    string Source,
    DateTime AsOf,
    int? SupersedesVersion,
    decimal PrincipalBasis,
    decimal TotalPrincipal,
    decimal TotalInterest,
    decimal TotalFees,
    decimal TotalPenalties,
    decimal TotalDue,
    DateOnly? MaturityDate,
    IReadOnlyList<PortalScheduleVersionLinePayload> Periods)
{
    public static PortalScheduleVersionPayload From(ScheduleVersion v, int? supersedes) => new(
        v.VersionNumber, v.Fingerprint, ScheduleVersionVocabulary.Source(v.Source), v.AsOf, supersedes, v.PrincipalBasis,
        v.TotalPrincipal, v.TotalInterest, v.TotalFees, v.TotalPenalties, v.TotalDue, v.MaturityDate,
        v.Lines.OrderBy(l => l.Period).Select(l => new PortalScheduleVersionLinePayload(l.Period, l.FromDate, l.DueDate,
            l.OpeningPrincipal, l.PrincipalDue, l.InterestDue, l.FeesDue, l.PenaltiesDue, l.TotalDue, l.ClosingPrincipal)).ToList());
}

public record PortalScheduleVersionLinePayload(
    int Period,
    DateOnly FromDate,
    DateOnly DueDate,
    decimal OpeningPrincipal,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal FeesDue,
    decimal PenaltiesDue,
    decimal TotalDue,
    decimal ClosingPrincipal);

/// <summary>SCHEDULE_SUPERSEDED: a version the portal was shown is now history only.</summary>
public record PortalScheduleSupersededPayload(int ScheduleVersion, string Fingerprint, int SupersededByVersion, DateTime SupersededAt);

public static class ScheduleVersionVocabulary
{
    public static string Source(ScheduleVersionSource source) => source switch
    {
        ScheduleVersionSource.Booking => "BOOKING",
        ScheduleVersionSource.Reschedule => "RESCHEDULE",
        ScheduleVersionSource.Adoption => "ADOPTED",
        _ => "CORE_BANKING_READ",
    };

    public static string Status(ScheduleVersionStatus status) => status switch
    {
        ScheduleVersionStatus.Active => "ACTIVE",
        ScheduleVersionStatus.Superseded => "SUPERSEDED",
        _ => "HELD",
    };
}

/// <summary>
/// A repayment core banking has posted, after the CRMS reconciled the loan. Received is what came in,
/// applied what reduced the loan, unapplied what core banking holds as overpayment; received always
/// equals applied plus unapplied.
/// </summary>
public record PortalRepaymentPayload(
    long CbsTransactionId,
    string? ExternalId,
    DateOnly ValueDate,
    DateOnly? PostingDate,
    string PostingStatus,
    decimal Received,
    decimal Applied,
    decimal Unapplied,
    decimal Principal,
    decimal Interest,
    decimal Fees,
    decimal Penalties,
    string Source,
    string Channel,
    string? PaymentType,
    decimal? OutstandingPrincipalAfter);

/// <summary>A repayment core banking has reversed. Names the repayment it undoes, which stays in the
/// history; the amounts are what the reversal takes back.</summary>
public record PortalRepaymentReversalPayload(
    long OriginalCbsTransactionId,
    string? OriginalEventId,
    DateOnly OriginalValueDate,
    decimal ReversedAmount,
    decimal Principal,
    decimal Interest,
    decimal Fees,
    decimal Penalties,
    decimal Unapplied,
    DateTime DetectedAt);

/// <summary>A nightly debit core banking tried and did not take. It changes no balance.</summary>
public record PortalDebitFailurePayload(
    DateOnly ExecutionDate,
    decimal AmountDue,
    string? Reason,
    string? RepaymentAccountMasked);

/// <summary>The balance as core banking gave it, with its as-of time, version and whether it reconciled.</summary>
public record PortalBalancePayload(
    DateTime AsOf,
    int ProjectionVersion,
    long? Watermark,
    string ReconciliationStatus,
    decimal? ApprovedPrincipal,
    decimal? DrawnPrincipal,
    decimal? OutstandingPrincipal,
    decimal? OutstandingInterest,
    decimal? OutstandingFees,
    decimal? OutstandingPenalties,
    decimal? TotalOutstanding,
    decimal? DueNow,
    decimal? Overdue,
    int? DaysInArrears,
    decimal? OverpaidCredit,
    decimal? ConfirmedRepaymentsTotal,
    DateOnly? NextDueDate,
    decimal? NextDueAmount,
    DateOnly? MaturityDate,
    string? ScheduleHash,
    /// <summary>The full set of totals (CRMS-LR-006 §7, LR-005 SL-BAL); sent only while the
    /// ServicingPortalBalanceTotals switch is on, and omitted otherwise.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PortalBalanceTotals? Totals = null);

/// <summary>
/// The rest of the balance a FAC's statement shows (CRMS-LR-006 §7, D3; LR-005 SL-BAL, SL-R10). Every
/// figure is core banking's, or added up from the transactions it posted; a figure that cannot be given
/// is null, never zero.
/// </summary>
/// <param name="FacilityLimit">The CRMS's approved limit for the facility.</param>
/// <param name="Undrawn">Core banking's approved principal less what it has disbursed.</param>
/// <param name="AccruedUnpostedInterest">Interest core banking has accrued and not yet charged to an
/// instalment; null when the product accounts for interest only when due.</param>
/// <param name="PostedUnpaidInterest">Interest on instalments already due, still unpaid.</param>
/// <param name="UnpaidCharges">Fees and penalties outstanding.</param>
/// <param name="UnappliedFunds">Money core banking holds on the loan beyond what is owed (overpayment). It
/// is never a reduction of the balance and never shown as credit applied.</param>
/// <param name="ReversedRepaymentsTotal">Repayments core banking reversed, at their posted amounts.</param>
/// <param name="NotYetDue">What is outstanding and not yet due: the projected part of the balance.</param>
/// <param name="SettlementStatus">NOT_SETTLED, SETTLED (core banking closed the loan and it reconciled),
/// OVERPAID_REFUND_PENDING or CANCELLED.</param>
/// <param name="LastReconciledAt">When the CRMS's record last agreed with core banking.</param>
/// <param name="OpenExceptions">Differences with core banking still open on the loan.</param>
public record PortalBalanceTotals(
    decimal FacilityLimit,
    decimal? Undrawn,
    decimal? AccruedUnpostedInterest,
    decimal? PostedUnpaidInterest,
    decimal? UnpaidCharges,
    decimal? UnappliedFunds,
    decimal? ReversedRepaymentsTotal,
    decimal? NotYetDue,
    string SettlementStatus,
    DateTime? LastReconciledAt,
    int OpenExceptions);

/// <summary>Core banking closed the loan with its obligations met, and the CRMS's record of it reconciled
/// with nothing left open.</summary>
public record PortalSettlementPayload(
    DateTime SettledAt,
    int ProjectionVersion,
    decimal? ConfirmedRepaymentsTotal,
    decimal? OverpaidCredit);

public static class ServicingPortalVocabulary
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string Family(ServicingPortalEventFamily family) => family switch
    {
        ServicingPortalEventFamily.Repayment => "REPAYMENT",
        ServicingPortalEventFamily.Balance => "BALANCE",
        ServicingPortalEventFamily.Facility => "FACILITY",
        ServicingPortalEventFamily.Schedule => "SCHEDULE",
        ServicingPortalEventFamily.Booking => "BOOKING",
        ServicingPortalEventFamily.Posting => "POSTING",
        ServicingPortalEventFamily.Programme => "PROGRAMME",
        _ => family.ToString().ToUpperInvariant(),
    };

    public static string Channel(RepaymentChannel channel) => channel switch
    {
        RepaymentChannel.StandingInstruction => "STANDING_INSTRUCTION",
        RepaymentChannel.Teller => "TELLER",
        RepaymentChannel.GrainOffset => "GRAIN_OFFSET",
        RepaymentChannel.Api => "API",
        _ => "UNKNOWN",
    };

    /// <summary>Cash or grain: what the portal keeps apart (CRMS-LR-010 CT-14).</summary>
    public static string Source(RepaymentChannel channel) => channel == RepaymentChannel.GrainOffset ? "GRAIN" : channel == RepaymentChannel.Unknown ? "UNKNOWN" : "CASH";

    public static string Status(ServicingReconciliationStatus status) => status switch
    {
        ServicingReconciliationStatus.Clean => "CLEAN",
        ServicingReconciliationStatus.Mismatch => "MISMATCH",
        ServicingReconciliationStatus.Stale => "STALE",
        _ => "UNAVAILABLE",
    };

    public static string ParticipantType(FacilityBorrowerType type) => type switch
    {
        FacilityBorrowerType.Fac => "FAC",
        FacilityBorrowerType.CooperativeMember => "COOPERATIVE_MEMBER",
        FacilityBorrowerType.Esp => "ESP",
        FacilityBorrowerType.Individual => "INDIVIDUAL",
        FacilityBorrowerType.Cooperative => "COOPERATIVE",
        _ => "CORPORATE",
    };

    public static PortalBalancePayload Balance(LoanBalanceProjection p, ServicingReconciliationStatus? shownStatus = null,
        PortalBalanceTotals? totals = null) => new(
        p.AsOf, p.ProjectionVersion, p.LastCbsTransactionId, Status(shownStatus ?? p.ReconciliationStatus),
        p.ApprovedPrincipal, p.DrawnPrincipal, p.OutstandingPrincipal, p.OutstandingInterest, p.OutstandingFees,
        p.OutstandingPenalties, p.TotalOutstanding, p.DueNow, p.Overdue, p.DaysInArrears, p.OverpaidCredit,
        p.ConfirmedRepaymentsTotal, p.NextDueDate, p.NextDueAmount, p.MaturityDate, p.ScheduleHash, totals);

    /// <summary>
    /// Whether the loan is settled, for the FAC's statement. Settled only when the facility is (core banking
    /// closed the loan and the CRMS's record reconciled with nothing open); a loan core banking holds as
    /// overpaid is waiting on a refund, never settled.
    /// </summary>
    public static string SettlementStatus(CreditFacility facility, LoanBalanceProjection? latest) => facility.Status switch
    {
        CreditFacilityStatus.Settled => "SETTLED",
        CreditFacilityStatus.Cancelled => "CANCELLED",
        CreditFacilityStatus.Overpaid => "OVERPAID_REFUND_PENDING",
        _ when latest?.CbsStatusCode == ServicingReconciliationRules.CbsOverpaid
               || latest?.OverpaidCredit > 0 => "OVERPAID_REFUND_PENDING",
        _ => "NOT_SETTLED",
    };

    /// <summary>The totals block from a snapshot. A snapshot without figures gives a block with no figures.</summary>
    public static PortalBalanceTotals Totals(CreditFacility facility, LoanBalanceProjection? p, DateTime? lastReconciledAt)
    {
        var has = p is { IsAvailable: true };
        return new PortalBalanceTotals(
            FacilityLimit: facility.FacilityLimit,
            Undrawn: has && p!.ApprovedPrincipal is { } approved && p.DrawnPrincipal is { } drawn ? approved - drawn : null,
            AccruedUnpostedInterest: has ? p!.AccruedUnpostedInterest : null,
            PostedUnpaidInterest: has ? p!.PostedUnpaidInterest : null,
            UnpaidCharges: has && p!.OutstandingFees is { } fees && p.OutstandingPenalties is { } penalties ? fees + penalties : null,
            UnappliedFunds: has ? p!.OverpaidCredit : null,
            ReversedRepaymentsTotal: has ? p!.ReversedRepaymentsTotal : null,
            NotYetDue: has && p!.TotalOutstanding is { } total && p.DueNow is { } due ? Math.Max(0m, total - due) : null,
            SettlementStatus: SettlementStatus(facility, p),
            LastReconciledAt: lastReconciledAt,
            OpenExceptions: p?.OpenExceptionCount ?? 0);
    }
}

/// <summary>
/// Adds what a source knows to a servicing update before it is frozen (schema version 1, optional blocks only): the
/// grain offset (CRMS-LR-009) names its allocation on REPAYMENT_CONFIRMED and REPAYMENT_REVERSED, so the portal closes the
/// right allocation (GR-028). Returns the envelope unchanged when it has nothing to add.
/// </summary>
public interface IServicingPortalEventEnricher
{
    Task<ServicingPortalEnvelope> EnrichAsync(CreditFacility facility, RhshfCallbackEventType type, ServicingPortalEnvelope envelope, CancellationToken ct);
}

/// <summary>
/// Raises servicing updates for the RH-SHF portal: one stored event per update, deduplicated, with its
/// family version, and the outbox row that sends it. Saving is the caller's, in the same unit of work as
/// whatever the update reports, so an update is never raised for something that was not recorded.
/// </summary>
public class ServicingPortalEventWriter
{
    private readonly ILoanServicingRepository _repo;
    private readonly IRhshfCallbackAttemptRepository _outbox;
    private readonly IServicingPortalEventEnricher? _enricher;

    public ServicingPortalEventWriter(ILoanServicingRepository repo, IRhshfCallbackAttemptRepository outbox, IServicingPortalEventEnricher? enricher = null)
    {
        _repo = repo;
        _outbox = outbox;
        _enricher = enricher;
    }

    public static string RepaymentConfirmedKey(Guid facilityId, long cbsTransactionId) => $"RC:{facilityId:N}:{cbsTransactionId}";
    public static string RepaymentReversedKey(Guid facilityId, long cbsTransactionId) => $"RR:{facilityId:N}:{cbsTransactionId}";
    public static string DebitFailedKey(string historyKey) => $"DF:{historyKey}";
    public static string BalanceUpdatedKey(Guid facilityId, int projectionVersion) => $"BU:{facilityId:N}:{projectionVersion}";
    public static string FacilitySettledKey(Guid facilityId) => $"FS:{facilityId:N}";
    /// <summary>Held in the caller's known keys once FACILITY_BOOKED is known to be raised for the facility,
    /// so one read asks the outbox once.</summary>
    public static string FacilityBookedKey(Guid facilityId) => $"FB:{facilityId:N}";

    /// <summary>Raises the update unless one with the same key exists. Returns the event, or null when it
    /// was already raised.</summary>
    public async Task<ServicingPortalEvent?> RaiseAsync(
        CreditFacility facility, RhshfCallbackEventType type, string dedupKey, DateTime occurredAt, string? correlationId,
        ISet<string> knownKeys, Func<ServicingPortalEnvelope, ServicingPortalEnvelope> detail, CancellationToken ct)
    {
        if (!Programmes.ServicingPortalTracks.Sends(facility.Track) || knownKeys.Contains(dedupKey) || await _repo.PortalEventExistsAsync(dedupKey, ct))
            return null;

        // L6-ORDER: the portal hears that a facility exists before anything about its repayments.
        await EnsureFacilityBookedAsync(facility, occurredAt, knownKeys, ct);

        var family = ServicingPortalEvent.FamilyOf(type);
        var version = await _repo.GetLatestPortalFamilyVersionAsync(facility.Id, family, ct) + 1;
        var eventId = ServicingPortalEvent.NewEventId();
        var envelope = detail(new ServicingPortalEnvelope(
            EventId: eventId,
            EventType: type.ToExternalEventType(),
            SchemaVersion: ServicingPortalEvent.SchemaVersion,
            Family: ServicingPortalVocabulary.Family(family),
            FamilyVersion: version,
            OccurredAt: occurredAt,
            Programme: facility.Programme,
            ParticipantType: ServicingPortalVocabulary.ParticipantType(facility.BorrowerType),
            Season: facility.Season,
            CaseReference: facility.SourceReference,
            Cycle: facility.Cycle,
            FacId: facility.BorrowerPartyId,
            FacilityId: facility.Id,
            FacilityReference: facility.FacilityReference,
            LoanAccountNumber: facility.CbsLoanAccountNumber,
            Currency: facility.Currency,
            CorrelationId: correlationId));
        if (_enricher is not null)
            envelope = await _enricher.EnrichAsync(facility, type, envelope, ct);

        var stored = ServicingPortalEvent.Raise(facility.Id, facility.SourceId, family, version, type, dedupKey, eventId,
            JsonSerializer.Serialize(envelope, ServicingPortalVocabulary.Json), occurredAt);
        await _repo.AddPortalEventAsync(stored, ct);
        await _outbox.AddAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt.CreateForServicingEvent(
            facility.SourceId, type, occurredAt, stored.Id, eventId), ct);
        knownKeys.Add(dedupKey);
        return stored;
    }

    /// <summary>
    /// Raises a booking or drawdown update (CRMS-LR-003 EVT-BK) unless one with the same key exists. Unlike the
    /// servicing updates, these can come before the loan exists, so FACILITY_BOOKED is not put first. The caller
    /// checks the switches and saves.
    /// </summary>
    public async Task<ServicingPortalEvent?> RaiseBookingAsync(
        CreditFacility facility, RhshfCallbackEventType type, string dedupKey, DateTime occurredAt, string? correlationId,
        PortalBookingPayload payload, CancellationToken ct)
    {
        if (!Programmes.ServicingPortalTracks.Sends(facility.Track) || await _repo.PortalEventExistsAsync(dedupKey, ct))
            return null;
        var family = ServicingPortalEvent.FamilyOf(type);
        var version = await _repo.GetLatestPortalFamilyVersionAsync(facility.Id, family, ct) + 1;
        var eventId = ServicingPortalEvent.NewEventId();
        var envelope = new ServicingPortalEnvelope(
            EventId: eventId,
            EventType: type.ToExternalEventType(),
            SchemaVersion: ServicingPortalEvent.SchemaVersion,
            Family: ServicingPortalVocabulary.Family(family),
            FamilyVersion: version,
            OccurredAt: occurredAt,
            Programme: facility.Programme,
            ParticipantType: ServicingPortalVocabulary.ParticipantType(facility.BorrowerType),
            Season: facility.Season,
            CaseReference: facility.SourceReference,
            Cycle: facility.Cycle,
            FacId: facility.BorrowerPartyId,
            FacilityId: facility.Id,
            FacilityReference: facility.FacilityReference,
            LoanAccountNumber: facility.CbsLoanAccountNumber,
            Currency: facility.Currency,
            CorrelationId: correlationId,
            Booking: payload);
        var stored = ServicingPortalEvent.Raise(facility.Id, facility.SourceId, family, version, type, dedupKey, eventId,
            JsonSerializer.Serialize(envelope, ServicingPortalVocabulary.Json), occurredAt);
        await _repo.AddPortalEventAsync(stored, ct);
        await _outbox.AddAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt.CreateForServicingEvent(
            facility.SourceId, type, occurredAt, stored.Id, eventId), ct);
        return stored;
    }

    /// <summary>
    /// Raises FACILITY_BOOKED for the facility unless it already was (CRMS-LR-006 L6-ORDER). A loan booked
    /// while the switch was on had it raised at booking; one the back-fill brought in, or one booked while
    /// the switch was off, gets it here, once, just before its first servicing update. Called only while
    /// ServicingPortalEventsEnabled is on, as every servicing update is.
    /// </summary>
    public async Task EnsureFacilityBookedAsync(CreditFacility facility, DateTime occurredAt, ISet<string> knownKeys, CancellationToken ct)
    {
        var key = FacilityBookedKey(facility.Id);
        if (knownKeys.Contains(key))
            return;
        if (facility.Track is FacilityTrack.Cpf or FacilityTrack.Napeifp)
        {
            // A programme facility's first update is PROGRAMME_FACILITY_BOOKED, a stored update like the rest (CRMS-LR-019).
            await RaiseProgrammeAsync(facility.Id, facility.SourceId, facility.Programme ?? SwitchProgrammes.Of(facility.Track),
                ServicingPortalVocabulary.ParticipantType(facility.BorrowerType), facility.SourceReference, facility.BorrowerPartyId,
                facility.FacilityReference, facility.CbsLoanAccountNumber, facility.Currency, facility.Season,
                RhshfCallbackEventType.ProgrammeBooked, ProgrammeBookedKey(facility.Id), occurredAt, null,
                ProgrammeBookedPayload(facility, null), ct);
            knownKeys.Add(key);
            return;
        }
        if (facility.Track != FacilityTrack.Rhshf)
            return;

        // Before the event id named the facility, a FACILITY_BOOKED is recognised as this facility's by
        // its case and date: raised no earlier than the day before the loan was booked.
        var bookedOn = facility.BookingDate ?? facility.DisbursementDate;
        var since = bookedOn is { } d ? d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(-1) : DateTime.MinValue;
        if (!await _outbox.FacilityBookedRaisedAsync(facility.SourceId, facility.Id, since, ct))
            await _outbox.AddAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt.CreateFacilityBooked(facility.SourceId, facility.Id, occurredAt), ct);
        knownKeys.Add(key);
    }

    /// <summary>PROGRAMME_FACILITY_BOOKED for a facility: once per facility.</summary>
    public static string ProgrammeBookedKey(Guid facilityId) => $"PB:{facilityId:N}";

    /// <summary>The booked facility as the programme contract tells it, with the mapping's ids when the caller has them.</summary>
    public static PortalProgrammePayload ProgrammeBookedPayload(CreditFacility facility, PortalProgrammePayload? mapping) =>
        (mapping ?? new PortalProgrammePayload(SwitchProgrammes.Specific(facility.Programme) ?? SwitchProgrammes.Of(facility.Track),
            ServicingPortalVocabulary.ParticipantType(facility.BorrowerType), facility.BorrowerPartyId, null, facility.BorrowerPartyId,
            facility.BorrowerType.ToString(), null, null, null, facility.SourceReference, "", facility.RequestedAmount, facility.ApprovedAmount,
            null, null, null, null, facility.OfferId, null, facility.SourceId, null, null, null, null, null, null))
        with
        {
            Status = facility.Status.ToString(),
            FacilityId = facility.Id,
            FacilityReference = facility.FacilityReference,
            CbsReference = facility.CbsLoanAccountNumber,
        };

    /// <summary>
    /// Raises a PROGRAMME_* update (CRMS-LR-019 A19-EVT) unless one with the same key exists: stored with its family version like every
    /// servicing update, at schemaVersion 1, carrying the programme and participant type, and queued on the same outbox. The subject is
    /// the application before a facility exists (its id stands in the facility id slot, which no facility ever has), or the facility.
    /// The caller checks ServicingPortalEventsEnabled for the programme and saves.
    /// </summary>
    public async Task<ServicingPortalEvent?> RaiseProgrammeAsync(Guid subjectId, Guid sourceId, string programme, string participantType,
        string caseReference, string? participantId, string reference, string? loanAccountNumber, string currency, string? season,
        RhshfCallbackEventType type, string dedupKey, DateTime occurredAt, string? correlationId, PortalProgrammePayload payload, CancellationToken ct)
    {
        if (await _repo.PortalEventExistsAsync(dedupKey, ct))
            return null;
        var family = ServicingPortalEvent.FamilyOf(type);
        var version = await _repo.GetLatestPortalFamilyVersionAsync(subjectId, family, ct) + 1;
        var eventId = ServicingPortalEvent.NewEventId();
        var envelope = new ServicingPortalEnvelope(
            EventId: eventId,
            EventType: type.ToExternalEventType(),
            SchemaVersion: ServicingPortalEvent.SchemaVersion,
            Family: ServicingPortalVocabulary.Family(family),
            FamilyVersion: version,
            OccurredAt: occurredAt,
            Programme: programme,
            ParticipantType: participantType,
            Season: season,
            CaseReference: caseReference,
            Cycle: CreditFacility.SingleCycle,
            FacId: participantId,
            FacilityId: subjectId,
            FacilityReference: reference,
            LoanAccountNumber: loanAccountNumber,
            Currency: currency,
            CorrelationId: correlationId,
            ProgrammeDetail: payload);
        var stored = ServicingPortalEvent.Raise(subjectId, sourceId, family, version, type, dedupKey, eventId,
            JsonSerializer.Serialize(envelope, ServicingPortalVocabulary.Json), occurredAt);
        await _repo.AddPortalEventAsync(stored, ct);
        await _outbox.AddAsync(Domain.Aggregates.Rhshf.RhshfCallbackAttempt.CreateForServicingEvent(sourceId, type, occurredAt, stored.Id, eventId), ct);
        return stored;
    }
}

/// <summary>
/// A posting the CRMS made on the loan (CRMS-LR-013 Stage I, PT-PENDING, PT-REFS). The approval, core banking, GL and
/// reconciliation statuses are sent apart; <c>confirmed</c> is true only once the posting is reconciled (core banking
/// and its GL both confirmed it and the CRMS's record holds it). Anything else, including a posting core banking holds
/// whose GL is still pending, is to be shown as pending with BOA. <c>sourceTransactionId</c> is what the originating
/// programme sent (for a grain offset, the portal's allocation id).
/// </summary>
public record PortalPostingPayload(
    Guid InstructionId,
    string InstructionReference,
    string TransactionType,
    string TransactionTypeCode,
    string SourceSystem,
    string SourceTransactionId,
    decimal Amount,
    string Currency,
    DateOnly ValueDate,
    DateOnly? PostingDate,
    string Stage,
    string PostingStatus,
    string ApprovalStatus,
    string GlStatus,
    string ReconciliationStatus,
    bool Confirmed,
    string? CbsReference,
    string? GlReference,
    string? ReversesCbsReference,
    DateTime? ReconciledAt);
