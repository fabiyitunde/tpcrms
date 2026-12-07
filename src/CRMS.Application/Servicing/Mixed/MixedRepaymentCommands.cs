using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Mixed;

/// <summary>What a reservation request was answered with.</summary>
public sealed record ReservationOutcomeDto(
    string Decision, Guid? ReservationId, string? Source, string SourceKey, decimal Requested, decimal Reserved, decimal Excess, int? Sequence,
    string? PriorityRule, int? PriorityRuleVersion, decimal? OutstandingAtReserve, string? ExcessCaseReference, string? ExcessStatus, string Message)
{
    public static ReservationOutcomeDto From(ReservationOutcome o, string sourceKey, decimal requested) => new(
        o.Decision.ToString().ToUpperInvariant(), o.Reservation?.Id, o.Reservation is { } r ? MixedRepaymentEvents.Source(r.Channel) : null, sourceKey,
        requested, o.ReservedAmount, o.ExcessAmount, o.Reservation?.Sequence, o.Reservation?.PriorityRule, o.Reservation?.PriorityRuleVersion,
        o.Reservation?.OutstandingAtReserve, o.Excess?.Reference, o.Excess?.Status.ToString().ToUpperInvariant(), o.Message);
}

/// <summary>
/// The portal asks the CRMS to reserve a grain offset on a loan before it fixes the offset's quantity (CRMS-LR-011 M1).
/// Keyed on the portal's allocation id: the same id again reserves nothing new and answers with the first reservation.
/// </summary>
/// <param name="VerificationReference">The portal's verified grain facts the offset rests on (Stage B): the e-WR, the
/// batch and its approved valuation, as the portal references them.</param>
public sealed record PortalGrainReservationRequest(
    string FacId, string AllocationId, decimal Amount, string? Currency, string? VerificationReference, string? BatchReference = null,
    string? GroupReference = null, int? Cycle = null);

public sealed record ReservePortalGrainCommand(string Reference, PortalGrainReservationRequest Body) : IRequest<PortalServicingResult<ReservationOutcomeDto>>;

/// <remarks>
/// When commodity valuation is on for the programme (CRMS-LR-008), a new grain reservation also needs the CRMS's own
/// approved valuation of that allocation against a freshly verified, unpledged receipt, for the amount asked (within the
/// agreed tolerance): otherwise nothing is reserved and the answer is HELD with the reason. A repeat of an allocation
/// already reserved is answered by the reservation as before. Off, nothing changes.
/// </remarks>
public class ReservePortalGrainHandler : IRequestHandler<ReservePortalGrainCommand, PortalServicingResult<ReservationOutcomeDto>>
{
    private readonly PortalFacilityResolver _resolver;
    private readonly RepaymentReservationService _reservations;
    private readonly IRepaymentReservationRepository? _reservationRepo;
    private readonly Commodity.CommodityOffsetEvidence? _evidence;

    public ReservePortalGrainHandler(PortalFacilityResolver resolver, RepaymentReservationService reservations,
        IRepaymentReservationRepository? reservationRepo = null, Commodity.CommodityOffsetEvidence? evidence = null)
    {
        _resolver = resolver;
        _reservations = reservations;
        _reservationRepo = reservationRepo;
        _evidence = evidence;
    }

    public async Task<PortalServicingResult<ReservationOutcomeDto>> Handle(ReservePortalGrainCommand c, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(new PortalServicingRequest(c.Reference, c.Body.FacId, c.Body.Cycle), ct);
        if (f is null) return PortalServicingResult<ReservationOutcomeDto>.No(refusal!.Value, message!);
        if (!await _resolver.SwitchOnAsync(FinancialSwitchNames.MixedRepaymentEnabled, f, ct))
            return PortalServicingResult<ReservationOutcomeDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);
        var key = c.Body.AllocationId?.Trim() ?? "";
        var verification = c.Body.VerificationReference;
        if (_evidence is not null && _reservationRepo is not null && key.Length > 0
            && await _reservationRepo.FindReservationAsync(ReservationChannel.Grain, key, ct) is null)
        {
            var e = await _evidence.CheckPortalOffsetAsync(key, f.Id, SwitchProgrammes.Of(f.Track, f.Programme), c.Body.Amount, ct);
            if (e.Outcome == Commodity.CommodityOffsetEvidence.EvidenceOutcome.Refused)
                return PortalServicingResult<ReservationOutcomeDto>.Ok(ReservationOutcomeDto.From(
                    ReservationOutcome.No(ReservationDecision.Held, $"{e.Message} Nothing was reserved."), key, c.Body.Amount));
            if (e.Evidence is { } ev)
                verification = $"EWR {ev.ReceiptKey} verification {ev.VerificationFingerprint[..12]}; valuation {ev.ValuationId} {ev.ValuationFingerprint[..12]}"
                               + (string.IsNullOrWhiteSpace(verification) ? "" : $"; portal {verification.Trim()}");
        }
        var o = await _reservations.ReserveAsync(new ReservationRequest(ReservationChannel.Grain, key, f.Id, f.FacilityReference, c.Body.FacId,
            c.Body.Amount, c.Body.Currency ?? f.Currency, c.Body.BatchReference, verification, AllowPartial: true,
            c.Body.GroupReference), ct);
        return PortalServicingResult<ReservationOutcomeDto>.Ok(ReservationOutcomeDto.From(o, key, c.Body.Amount));
    }
}

/// <summary>
/// A verified cash source registered by staff for a loan: a real bank credit on the collection route (CRMS-LR-010), named
/// by its matched bank statement line's id as <c>SourceKey</c>. It is refused unless the line is matched to this loan, not
/// reserved by anything yet, carries the bank reference given and is reserved whole. It is reserved on the loan like any
/// other source, keyed on the line, so one bank credit backs one reservation (unique in the database), before the
/// component's approval and posting.
/// </summary>
public sealed record ReserveCashSourceCommand(Guid FacilityId, string SourceKey, decimal Amount, string Currency, string BankReference,
    string? BorrowerId, Guid UserId, string UserName) : IRequest<ApplicationResult<ReservationOutcomeDto>>;

public class ReserveCashSourceHandler : IRequestHandler<ReserveCashSourceCommand, ApplicationResult<ReservationOutcomeDto>>
{
    private static readonly string[] Allowed =
        [Domain.Constants.Roles.InternalControlMaker, Domain.Constants.Roles.FinancialControlMaker, Domain.Constants.Roles.DisbursementOfficer];

    private readonly CRMS.Application.Cash.CollectionRouteService _route;
    private readonly IRoleRepository _roles;

    public ReserveCashSourceHandler(CRMS.Application.Cash.CollectionRouteService route, IRoleRepository roles)
    {
        _route = route;
        _roles = roles;
    }

    public async Task<ApplicationResult<ReservationOutcomeDto>> Handle(ReserveCashSourceCommand c, CancellationToken ct = default)
    {
        if (!MixedRepaymentPermissions.Has((await _roles.GetUserRolesAsync(c.UserId, ct)).Select(r => r.Name), Allowed))
            return ApplicationResult<ReservationOutcomeDto>.Failure("You cannot register repayment sources.");
        if (string.IsNullOrWhiteSpace(c.BankReference))
            return ApplicationResult<ReservationOutcomeDto>.Failure("Give the bank credit's reference: a cash source is reserved only once the money is seen.");
        return await _route.ReserveForMixedAsync(c.FacilityId, c.SourceKey, c.Amount, c.Currency, c.BankReference, c.BorrowerId, c.UserId, c.UserName, ct);
    }
}