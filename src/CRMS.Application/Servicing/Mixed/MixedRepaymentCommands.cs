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
/// The portal asked the CRMS to reserve a grain offset on a loan through the mixed-repayment route (CRMS-LR-011 M1). Grain
/// now has one route into the CRMS: the grain allocation intake, <c>POST v1/grain-allocations</c> (CRMS-LR-007), which
/// registers the allocation's tonnes in the batch's quantity register (so tonnes sold for cash, refused, unclassified or
/// already allocated can never also offset a loan), takes the portal's maker/checker, price and acceptance facts and the
/// e-WR evidence, and reserves through the same per-loan ledger. This request therefore never reserves anything new: an
/// allocation id that already holds a reservation on this loan is answered with it (DUPLICATE), and any other is refused
/// with a pointer to the intake.
/// </summary>
/// <param name="VerificationReference">The portal's verified grain facts the offset rests on (Stage B): the e-WR, the
/// batch and its approved valuation, as the portal references them.</param>
public sealed record PortalGrainReservationRequest(
    string FacId, string AllocationId, decimal Amount, string? Currency, string? VerificationReference, string? BatchReference = null,
    string? GroupReference = null, int? Cycle = null);

public sealed record ReservePortalGrainCommand(string Reference, PortalGrainReservationRequest Body) : IRequest<PortalServicingResult<ReservationOutcomeDto>>;

public class ReservePortalGrainHandler : IRequestHandler<ReservePortalGrainCommand, PortalServicingResult<ReservationOutcomeDto>>
{
    public const string UseGrainIntake =
        "Grain offsets are reserved only through the grain allocation intake (POST v1/grain-allocations), which checks that the batch's " +
        "tonnes are not sold for cash or claimed by another allocation before any room is taken on the loan. Send the allocation there. " +
        "Nothing was reserved.";

    private readonly PortalFacilityResolver _resolver;
    private readonly IRepaymentReservationRepository _reservations;

    public ReservePortalGrainHandler(PortalFacilityResolver resolver, IRepaymentReservationRepository reservations)
    {
        _resolver = resolver;
        _reservations = reservations;
    }

    public async Task<PortalServicingResult<ReservationOutcomeDto>> Handle(ReservePortalGrainCommand c, CancellationToken ct = default)
    {
        var (f, refusal, message) = await _resolver.ResolveAsync(new PortalServicingRequest(c.Reference, c.Body.FacId, c.Body.Cycle), ct);
        if (f is null) return PortalServicingResult<ReservationOutcomeDto>.No(refusal!.Value, message!);
        if (!await _resolver.SwitchOnOrShadowAsync(FinancialSwitchNames.MixedRepaymentEnabled, f, ct))
            return PortalServicingResult<ReservationOutcomeDto>.No(PortalServicingRefusal.NotEnabled, PortalFacilityResolver.NotEnabledMessage);
        var key = c.Body.AllocationId?.Trim() ?? "";

        // A repeat of an allocation already reserved on this loan is answered by its reservation, as before.
        if (key.Length > 0 && await _reservations.FindReservationAsync(ReservationChannel.Grain, key, ct) is { } existing && existing.FacilityId == f.Id)
        {
            if (existing.RequestedAmount != c.Body.Amount)
                return PortalServicingResult<ReservationOutcomeDto>.Ok(ReservationOutcomeDto.From(ReservationOutcome.No(ReservationDecision.Refused,
                    $"Allocation {key} was already reserved for {existing.RequestedAmount:N2}; it is not changed."), key, c.Body.Amount));
            var excess = await _reservations.FindExcessCaseAsync(RepaymentReservationService.ExcessDedupKey(ReservationChannel.Grain, key), ct);
            return PortalServicingResult<ReservationOutcomeDto>.Ok(ReservationOutcomeDto.From(new ReservationOutcome(ReservationDecision.Duplicate,
                existing, excess, existing.Amount, existing.CutAmount,
                $"Allocation {key} was already reserved ({existing.Amount:N2}, {existing.Status}). Nothing new was reserved."), key, c.Body.Amount));
        }
        return PortalServicingResult<ReservationOutcomeDto>.Ok(ReservationOutcomeDto.From(
            ReservationOutcome.No(ReservationDecision.Refused, UseGrainIntake), key, c.Body.Amount));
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