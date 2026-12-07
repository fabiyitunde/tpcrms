using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Commodity;

// ── Staff reads ─────────────────────────────────────────────────────────────────────────────────

public sealed record GetWarehouseReceiptsQuery(Guid UserId, string? OwnerPartyId, ReceiptVerificationStatus? Status, int Take = 200)
    : IRequest<ApplicationResult<List<WarehouseReceiptDto>>>;

public class GetWarehouseReceiptsHandler : IRequestHandler<GetWarehouseReceiptsQuery, ApplicationResult<List<WarehouseReceiptDto>>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;

    public GetWarehouseReceiptsHandler(ICommodityRepository repo, IRoleRepository roles)
    {
        _repo = repo;
        _roles = roles;
    }

    public async Task<ApplicationResult<List<WarehouseReceiptDto>>> Handle(GetWarehouseReceiptsQuery q, CancellationToken ct = default)
    {
        if (!CommodityRoles.Holds(await CommodityAccess.RolesAsync(_roles, q.UserId, ct), CommodityRoles.Viewers))
            return ApplicationResult<List<WarehouseReceiptDto>>.Failure(CommodityAccess.NotAllowed);
        var list = await _repo.GetReceiptsAsync(q.OwnerPartyId, q.Status, Math.Clamp(q.Take, 1, 1000), ct);
        return ApplicationResult<List<WarehouseReceiptDto>>.Success(list.Select(WarehouseReceiptDto.From).ToList());
    }
}

public sealed record GetCommodityPricesQuery(Guid UserId, string? Programme, string? Commodity) : IRequest<ApplicationResult<List<CommodityPriceDto>>>;

public class GetCommodityPricesHandler : IRequestHandler<GetCommodityPricesQuery, ApplicationResult<List<CommodityPriceDto>>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;

    public GetCommodityPricesHandler(ICommodityRepository repo, IRoleRepository roles)
    {
        _repo = repo;
        _roles = roles;
    }

    public async Task<ApplicationResult<List<CommodityPriceDto>>> Handle(GetCommodityPricesQuery q, CancellationToken ct = default)
    {
        if (!CommodityRoles.Holds(await CommodityAccess.RolesAsync(_roles, q.UserId, ct), CommodityRoles.Viewers))
            return ApplicationResult<List<CommodityPriceDto>>.Failure(CommodityAccess.NotAllowed);
        var programme = q.Programme is null ? null : CommodityGate.ProgrammeOf(q.Programme);
        var list = await _repo.GetPricesAsync(programme, q.Commodity is null ? null : CommodityMath.Normalise(q.Commodity), ct);
        return ApplicationResult<List<CommodityPriceDto>>.Success(list.Select(CommodityPriceDto.From).ToList());
    }
}

public sealed record GetReceiptHistoryQuery(Guid ReceiptId, Guid UserId) : IRequest<ApplicationResult<ReceiptHistoryDto>>;

/// <summary>
/// Everything about one receipt, in order (Retrieve verification and valuation history): every history line
/// with the quantities as they stood, every allocation with its frozen valuation, every pledge and notice, and
/// Qa = Qc + Ql + Qu worked out from the allocations themselves against the receipt's own total (EWR-025).
/// </summary>
public class GetReceiptHistoryHandler : IRequestHandler<GetReceiptHistoryQuery, ApplicationResult<ReceiptHistoryDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;

    public GetReceiptHistoryHandler(ICommodityRepository repo, IRoleRepository roles)
    {
        _repo = repo;
        _roles = roles;
    }

    public async Task<ApplicationResult<ReceiptHistoryDto>> Handle(GetReceiptHistoryQuery q, CancellationToken ct = default)
    {
        if (!CommodityRoles.Holds(await CommodityAccess.RolesAsync(_roles, q.UserId, ct), CommodityRoles.Viewers))
            return ApplicationResult<ReceiptHistoryDto>.Failure(CommodityAccess.NotAllowed);
        var r = await _repo.GetReceiptAsync(q.ReceiptId, ct);
        if (r is null) return ApplicationResult<ReceiptHistoryDto>.Failure("There is no such receipt.");
        var valuations = await _repo.GetValuationsForReceiptAsync(r.Id, ct);
        var pledges = await _repo.GetPledgesForReceiptAsync(r.Id, ct);
        var notices = await _repo.GetNoticesAsync(r.ReceiptKey, ct);
        return ApplicationResult<ReceiptHistoryDto>.Success(new ReceiptHistoryDto(
            WarehouseReceiptDto.From(r),
            r.History.OrderBy(h => h.Sequence).Select(h => new ReceiptHistoryLineDto(h.Sequence, h.Action.ToString(), h.FromStatus?.ToString(),
                h.ToStatus.ToString(), h.ActorName, h.Detail, h.AcceptedTonnes, h.ValuedTonnes, h.EvidenceSha256, h.EvidenceVersion,
                h.OccurredAt)).ToList(),
            valuations.OrderBy(a => a.RaisedAt).Select(CommodityValuationDto.From).ToList(),
            pledges.OrderBy(p => p.RequestedAt).Select(ReceiptPledgeDto.From).ToList(),
            notices.OrderBy(n => n.Sequence).Select(n => new ReceiptNoticeDto(n.Source, n.EventId, n.ReceiptKey, n.Sequence, n.OccurredAt,
                n.RegistryStatus?.ToString(), n.EncumbranceStatus?.ToString(), n.Outcome.ToString(), n.Detail, n.ReceivedAt)).ToList(),
            CommodityQuantities.Reconcile(r, valuations)));
    }
}

/// <summary>The quantity identity of one receipt (§8, QCONS), worked out from its allocations.</summary>
public static class CommodityQuantities
{
    public static ReceiptQuantityReconciliationDto Reconcile(WarehouseReceiptVerification r, IReadOnlyList<CommodityValuation> valuations)
    {
        var holding = valuations.Where(a => a.HoldsQuantity).ToList();
        var qc = holding.Where(a => a.Route == CommodityRoute.OrdinarySale).Sum(a => a.Tonnes);
        var ql = holding.Where(a => a.Route == CommodityRoute.LoanOffset).Sum(a => a.Tonnes);
        var qa = r.AcceptedTonnes ?? 0;
        var qu = qa - qc - ql;
        return new(qa, qc, ql, qu, r.ValuedTonnes, qu >= 0 && qc >= 0 && ql >= 0 && qc + ql == r.ValuedTonnes);
    }
}

public sealed record ReconcileCommodityReceiptsCommand(Guid UserId) : IRequest<ApplicationResult<int>>;

/// <summary>
/// Checks every receipt's quantity identity against its allocations and raises a reconciliation mismatch for each
/// that does not hold; changes no quantity. Returns how many differ.
/// </summary>
public class ReconcileCommodityReceiptsHandler : IRequestHandler<ReconcileCommodityReceiptsCommand, ApplicationResult<int>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly TimeProvider _clock;

    public ReconcileCommodityReceiptsHandler(ICommodityRepository repo, IRoleRepository roles, CommodityExceptionWriter exceptions, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _exceptions = exceptions;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<int>> Handle(ReconcileCommodityReceiptsCommand c, CancellationToken ct = default)
    {
        if (!CommodityRoles.Holds(await CommodityAccess.RolesAsync(_roles, c.UserId, ct), CommodityRoles.Viewers))
            return ApplicationResult<int>.Failure(CommodityAccess.NotAllowed);
        var now = _clock.GetUtcNow().UtcDateTime;
        var differ = 0;
        foreach (var r in await _repo.GetReceiptsAsync(null, null, 1000, ct))
        {
            var q = CommodityQuantities.Reconcile(r, await _repo.GetValuationsForReceiptAsync(r.Id, ct));
            if (q.Reconciles) continue;
            differ++;
            var tracked = await _repo.GetReceiptAsync(r.Id, ct);
            await _exceptions.RaiseAsync(tracked!, ServicingExceptionType.CommodityReconciliationMismatch,
                $"Qa {q.Accepted:0.###} = Qc {q.OrdinarySale:0.###} + Ql {q.LoanOffset:0.###} + Qu {q.Unallocated:0.###}",
                $"{q.RecordedAllocated:0.###} MT recorded as allocated",
                "The receipt's allocated total does not match its allocations, or they pass the accepted quantity.", now, ct);
        }
        await _repo.TrySaveAsync(ct);
        return ApplicationResult<int>.Success(differ);
    }
}

// ── Eligibility (staff and portal) ──────────────────────────────────────────────────────────────

public sealed record GetReceiptEligibilityQuery(string ExchangeCode, string ReceiptNumber, string? OwnerPartyId, Guid? UserId)
    : IRequest<ApplicationResult<ReceiptEligibilityDto>>;

/// <summary>
/// Whether a receipt's grain may be allocated now: verified, verified within the freshness window (WR-009),
/// not pledged, and how much is free. The portal must name the FAC, and only that FAC's receipt is answered
/// (EWR-023); staff need a viewing role.
/// </summary>
public class GetReceiptEligibilityHandler : IRequestHandler<GetReceiptEligibilityQuery, ApplicationResult<ReceiptEligibilityDto>>
{
    public const string NotFound = "There is no such receipt for that FAC.";

    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly TimeProvider _clock;

    public GetReceiptEligibilityHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, IServicingPolicy policy,
        TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _policy = policy;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<ReceiptEligibilityDto>> Handle(GetReceiptEligibilityQuery q, CancellationToken ct = default)
    {
        if (q.UserId is { } staff)
        {
            if (!CommodityRoles.Holds(await CommodityAccess.RolesAsync(_roles, staff, ct), CommodityRoles.Viewers))
                return ApplicationResult<ReceiptEligibilityDto>.Failure(CommodityAccess.NotAllowed);
        }
        else if (string.IsNullOrWhiteSpace(q.OwnerPartyId))
            return ApplicationResult<ReceiptEligibilityDto>.Failure("facId is required.");

        if (string.IsNullOrWhiteSpace(q.ExchangeCode) || string.IsNullOrWhiteSpace(q.ReceiptNumber))
            return ApplicationResult<ReceiptEligibilityDto>.Failure(NotFound);
        var r = await _repo.GetReceiptByKeyAsync(CommodityMath.ReceiptKey(q.ExchangeCode, q.ReceiptNumber), ct);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, r?.Programme ?? SwitchProgrammes.Rhshf, null, ct))
            return ApplicationResult<ReceiptEligibilityDto>.Failure(CommodityGate.VerificationOff);
        if (r is null || (q.OwnerPartyId is { } fac && !string.Equals(fac.Trim(), r.OwnerPartyId, StringComparison.Ordinal)))
            return ApplicationResult<ReceiptEligibilityDto>.Failure(NotFound);

        var now = _clock.GetUtcNow().UtcDateTime;
        var hours = await _policy.GetAsync<int>(ServicingPolicyKeys.ReceiptVerificationFreshnessHours, ct);
        var pledge = await _repo.GetLivePledgeAsync(r.ReceiptKey, ct);
        var reasons = new List<string>();
        var verified = r.Status == ReceiptVerificationStatus.Verified;
        var fresh = r.IsFresh(now, hours);
        if (!verified) reasons.Add($"The receipt is {r.Status}{(r.HoldReason is null ? "" : $": {r.HoldReason}")}.");
        else if (!fresh) reasons.Add($"The verification is more than {hours} hours old; it must be verified again.");
        if (pledge is not null) reasons.Add($"The receipt is pledged as security for {pledge.FacilityReference}.");
        if (verified && r.AvailableTonnes <= 0) reasons.Add("All of the accepted quantity is already allocated.");
        return ApplicationResult<ReceiptEligibilityDto>.Success(new ReceiptEligibilityDto(r.ReceiptKey, r.Status.ToString(), verified, fresh,
            r.VerifiedAt, r.VerifiedAt?.AddHours(hours), pledge is not null, r.AcceptedTonnes, r.ValuedTonnes, r.AvailableTonnes,
            reasons.Count == 0, reasons));
    }
}

