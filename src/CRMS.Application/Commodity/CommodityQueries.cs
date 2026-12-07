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
        var allocations = await _repo.GetAllocationsForReceiptAsync(r.Id, ct);
        var pledges = await _repo.GetPledgesForReceiptAsync(r.Id, ct);
        var notices = await _repo.GetNoticesAsync(r.ReceiptKey, ct);
        return ApplicationResult<ReceiptHistoryDto>.Success(new ReceiptHistoryDto(
            WarehouseReceiptDto.From(r),
            r.History.OrderBy(h => h.Sequence).Select(h => new ReceiptHistoryLineDto(h.Sequence, h.Action.ToString(), h.FromStatus?.ToString(),
                h.ToStatus.ToString(), h.ActorName, h.Detail, h.AcceptedTonnes, h.AllocatedTonnes, h.EvidenceSha256, h.EvidenceVersion,
                h.OccurredAt)).ToList(),
            allocations.OrderBy(a => a.RaisedAt).Select(CommodityAllocationDto.From).ToList(),
            pledges.OrderBy(p => p.RequestedAt).Select(ReceiptPledgeDto.From).ToList(),
            notices.OrderBy(n => n.Sequence).Select(n => new ReceiptNoticeDto(n.Source, n.EventId, n.ReceiptKey, n.Sequence, n.OccurredAt,
                n.RegistryStatus?.ToString(), n.EncumbranceStatus?.ToString(), n.Outcome.ToString(), n.Detail, n.ReceivedAt)).ToList(),
            CommodityQuantities.Reconcile(r, allocations)));
    }
}

/// <summary>The quantity identity of one receipt (§8, QCONS), worked out from its allocations.</summary>
public static class CommodityQuantities
{
    public static ReceiptQuantityReconciliationDto Reconcile(WarehouseReceiptVerification r, IReadOnlyList<CommodityAllocation> allocations)
    {
        var holding = allocations.Where(a => a.HoldsQuantity).ToList();
        var qc = holding.Where(a => a.Route == CommodityRoute.OrdinarySale).Sum(a => a.Tonnes);
        var ql = holding.Where(a => a.Route == CommodityRoute.LoanOffset).Sum(a => a.Tonnes);
        var qa = r.AcceptedTonnes ?? 0;
        var qu = qa - qc - ql;
        return new(qa, qc, ql, qu, r.AllocatedTonnes, qu >= 0 && qc >= 0 && ql >= 0 && qc + ql == r.AllocatedTonnes);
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
            var q = CommodityQuantities.Reconcile(r, await _repo.GetAllocationsForReceiptAsync(r.Id, ct));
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
            r.VerifiedAt, r.VerifiedAt?.AddHours(hours), pledge is not null, r.AcceptedTonnes, r.AllocatedTonnes, r.AvailableTonnes,
            reasons.Count == 0, reasons));
    }
}

// ── The grain offset's evidence (for the CRMS-LR-007 intake) ────────────────────────────────────

/// <summary>
/// What the grain offset intake (CRMS-LR-007) asks before it raises an offset posting: the allocation it names is
/// approved, a loan offset on that facility, its receipt still verified and fresh and not pledged, and the amount
/// is its approved net value within the agreed tolerance; otherwise a valuation discrepancy is raised and the
/// offset refused. Once core banking has confirmed the posting, <see cref="MarkSettledAsync"/> marks the
/// allocation settled. Neither ever moves money: posting stays with the LR-013 orchestrator.
/// </summary>
public class CommodityOffsetEvidence
{
    private readonly ICommodityRepository _repo;
    private readonly IServicingPolicy _policy;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly TimeProvider _clock;

    public CommodityOffsetEvidence(ICommodityRepository repo, IServicingPolicy policy, CommodityExceptionWriter exceptions, TimeProvider? clock = null)
    {
        _repo = repo;
        _policy = policy;
        _exceptions = exceptions;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<Result<CommodityAllocation>> CheckOffsetAsync(Guid allocationId, Guid facilityId, decimal amount, CancellationToken ct = default)
    {
        var a = await _repo.GetAllocationAsync(allocationId, ct);
        if (a is null) return Result.Failure<CommodityAllocation>("There is no such grain allocation.");
        if (a.Route != CommodityRoute.LoanOffset || a.FacilityId != facilityId)
            return Result.Failure<CommodityAllocation>("The allocation is not a loan offset on this facility.");
        if (a.Status != CommodityAllocationStatus.Approved)
            return Result.Failure<CommodityAllocation>($"The allocation is {a.Status}, not approved.");
        var r = await _repo.GetReceiptAsync(a.ReceiptId, ct);
        var now = _clock.GetUtcNow().UtcDateTime;
        var hours = await _policy.GetAsync<int>(ServicingPolicyKeys.ReceiptVerificationFreshnessHours, ct);
        if (r is null || !r.IsFresh(now, hours))
            return Result.Failure<CommodityAllocation>("The receipt is no longer freshly verified; verify it again before the offset is posted.");
        if (await _repo.GetLivePledgeAsync(r.ReceiptKey, ct) is not null)
            return Result.Failure<CommodityAllocation>("The receipt is pledged as security; the offset cannot be posted.");
        var tolerance = await _policy.GetAsync<decimal>(ServicingPolicyKeys.CommodityValuationTolerance, ct);
        if (Math.Abs(amount - a.NetValue) > tolerance)
        {
            var detail = $"The offset of {amount:N2} differs from allocation {a.Id}'s approved valuation of {a.NetValue:N2} by more than {tolerance:N2}.";
            await _exceptions.RaiseAsync(r, ServicingExceptionType.CommodityValuationDiscrepancy, $"{a.NetValue:N2}", $"{amount:N2}", detail, now, ct);
            await _repo.TrySaveAsync(ct);
            return Result.Failure<CommodityAllocation>(detail);
        }
        return Result.Success(a);
    }

    /// <summary>Marks the allocation settled once its settlement is confirmed (the posting's core banking reference for an offset).</summary>
    public async Task<Result> MarkSettledAsync(Guid allocationId, string settlementReference, CancellationToken ct = default)
    {
        var a = await _repo.GetAllocationAsync(allocationId, ct);
        if (a is null) return Result.Failure("There is no such grain allocation.");
        var now = _clock.GetUtcNow().UtcDateTime;
        var wasSettled = a.Status == CommodityAllocationStatus.Settled;
        var settled = a.MarkSettled(settlementReference, now);
        if (settled.IsFailure) return settled;
        if (!wasSettled && await _repo.GetReceiptAsync(a.ReceiptId, ct) is { } r)
            r.NoteSettled(a.Tonnes, a.Id, settlementReference, now);
        return await _repo.TrySaveAsync(ct) ? Result.Success() : Result.Failure("The allocation changed meanwhile. Try again.");
    }
}
