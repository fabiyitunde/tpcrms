using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Commodity;

// ── Prices (VAL-001 to VAL-003) ─────────────────────────────────────────────────────────────────

public sealed record ProposeCommodityPriceCommand(string? Programme, string Commodity, string Grade, CommodityRoute Route, string Currency,
    decimal PricePerTonne, string PriceSource, string? SourceReference, DateOnly PriceDate, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
    string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult<CommodityPriceDto>>;

/// <summary>An FC maker proposes the next version of a price line. Nothing values grain until a second FC officer approves it.</summary>
public class ProposeCommodityPriceHandler : IRequestHandler<ProposeCommodityPriceCommand, ApplicationResult<CommodityPriceDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public ProposeCommodityPriceHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityPriceDto>> Handle(ProposeCommodityPriceCommand c, CancellationToken ct = default)
    {
        var programme = CommodityGate.ProgrammeOf(c.Programme);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, programme, null, ct))
            return ApplicationResult<CommodityPriceDto>.Failure(CommodityGate.ValuationOff);
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var line = await _repo.GetPriceLineAsync(programme, CommodityMath.Normalise(c.Commodity), CommodityMath.Normalise(c.Grade), c.Route, ct);
        if (line.Any(p => p.Status == CommodityPriceStatus.PendingApproval))
            return ApplicationResult<CommodityPriceDto>.Failure("A price for this commodity, grade and route is already waiting for approval. Have it decided first.");
        var version = line.Count == 0 ? 1 : line.Max(p => p.Version) + 1;
        var p = CommodityPriceVersion.Propose(programme, c.Commodity, c.Grade, c.Route, version, c.Currency, c.PricePerTonne, c.PriceSource,
            c.SourceReference, c.PriceDate, c.EffectiveFrom, c.EffectiveTo, c.Reason, c.UserId, c.UserName, roles, _clock.GetUtcNow().UtcDateTime);
        if (p.IsFailure) return ApplicationResult<CommodityPriceDto>.Failure(p.Error);
        await _repo.AddPriceAsync(p.Value, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityPriceDto>.Success(CommodityPriceDto.From(p.Value))
            : ApplicationResult<CommodityPriceDto>.Failure("Someone proposed the same version at the same moment. Reload and try again.");
    }
}

public sealed record DecideCommodityPriceCommand(Guid PriceId, bool Approve, string? Note, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<CommodityPriceDto>>;

/// <summary>A different FC officer approves or rejects a proposed price. Approving supersedes the version in force, in the same save.</summary>
public class DecideCommodityPriceHandler : IRequestHandler<DecideCommodityPriceCommand, ApplicationResult<CommodityPriceDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public DecideCommodityPriceHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityPriceDto>> Handle(DecideCommodityPriceCommand c, CancellationToken ct = default)
    {
        var p = await _repo.GetPriceAsync(c.PriceId, ct);
        if (p is null) return ApplicationResult<CommodityPriceDto>.Failure("There is no such price.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, p.Programme, null, ct))
            return ApplicationResult<CommodityPriceDto>.Failure(CommodityGate.ValuationOff);
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var now = _clock.GetUtcNow().UtcDateTime;
        if (!c.Approve)
        {
            var rejected = p.Reject(c.UserId, c.UserName, roles, c.Note ?? string.Empty, now);
            if (rejected.IsFailure) return ApplicationResult<CommodityPriceDto>.Failure(rejected.Error);
        }
        else
        {
            var approved = p.Approve(c.UserId, c.UserName, roles, now, c.RowVersion);
            if (approved.IsFailure) return ApplicationResult<CommodityPriceDto>.Failure(approved.Error);
            foreach (var current in (await _repo.GetPriceLineAsync(p.Programme, p.Commodity, p.Grade, p.Route, ct))
                     .Where(x => x.Id != p.Id && x.Status == CommodityPriceStatus.Active && x.Version < p.Version))
                current.Supersede(p);
        }
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityPriceDto>.Success(CommodityPriceDto.From(p))
            : ApplicationResult<CommodityPriceDto>.Failure("The price changed while you were deciding. Reload and check it again.");
    }
}

// ── Valuation of an LR-007 allocation (§7 to §9) ────────────────────────────────────────────────

public sealed record PreviewCommodityValuationQuery(Guid ReceiptId, CommodityRoute Route, decimal Tonnes,
    IReadOnlyList<CommodityValuationItemInput>? Lines, Guid? PriceVersionId, Guid UserId) : IRequest<ApplicationResult<CommodityValuationPreviewDto>>;

/// <summary>Works out what tonnes of a verified receipt would be worth today, from the approved price in force. Stores nothing.</summary>
public class PreviewCommodityValuationHandler : IRequestHandler<PreviewCommodityValuationQuery, ApplicationResult<CommodityValuationPreviewDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly TimeProvider _clock;

    public PreviewCommodityValuationHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, IServicingPolicy policy,
        TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _policy = policy;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityValuationPreviewDto>> Handle(PreviewCommodityValuationQuery q, CancellationToken ct = default)
    {
        var r = await _repo.GetReceiptAsync(q.ReceiptId, ct);
        if (r is null) return ApplicationResult<CommodityValuationPreviewDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, r.Programme, null, ct))
            return ApplicationResult<CommodityValuationPreviewDto>.Failure(CommodityGate.ValuationOff);
        if (!CommodityRoles.Holds(await CommodityAccess.RolesAsync(_roles, q.UserId, ct), CommodityRoles.Viewers))
            return ApplicationResult<CommodityValuationPreviewDto>.Failure(CommodityAccess.NotAllowed);
        if (r.Status != ReceiptVerificationStatus.Verified || r.Grade is null)
            return ApplicationResult<CommodityValuationPreviewDto>.Failure($"The receipt is {r.Status}; only verified grain is valued.");
        var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
        var price = CommodityPriceRules.InForce(await _repo.GetPriceLineAsync(r.Programme, r.Commodity, r.Grade, q.Route, ct), today,
            await _policy.GetAsync<int>(ServicingPolicyKeys.CommodityPriceMaxAgeDays, ct), q.PriceVersionId, $"{r.Commodity} grade {r.Grade} ({q.Route})");
        if (!price.Found) return ApplicationResult<CommodityValuationPreviewDto>.Failure(price.Message!);
        var f = CommodityValuationFigures.Calculate(q.Tonnes, price.Price!.PricePerTonne, q.Lines ?? []);
        if (f.IsFailure) return ApplicationResult<CommodityValuationPreviewDto>.Failure(f.Error);
        return ApplicationResult<CommodityValuationPreviewDto>.Success(new(r.ReceiptKey, q.Route.ToString(), q.Tonnes, r.Commodity, r.Grade,
            price.Price.Id, price.Price.Version, price.Price.PricePerTonne, price.Price.PriceDate, price.Price.Currency, f.Value.Gross,
            f.Value.Adjustments, f.Value.Deductions, f.Value.Net, r.AvailableTonnes));
    }
}

public sealed record RequestCommodityValuationCommand(Guid GrainAllocationId, Guid ReceiptId, IReadOnlyList<CommodityValuationItemInput>? Lines,
    Guid? PriceVersionId, string? CorrelationId, Guid UserId, string UserName) : IRequest<ApplicationResult<CommodityValuationDto>>;

/// <summary>
/// An FC maker values an allocation the portal sent (GrainAllocation, CRMS-LR-007) against the verified receipt it
/// draws on, at the approved price in force for its route (VAL-002, VAL-003). The route, tonnes, FAC and loan are the
/// allocation's own; the receipt must be the one it names, of the same FAC (EWR-023), verified, fresh (EWR-013) and not
/// pledged (EWR-005). The tonnes are claimed on the receipt at once, so the same tonnes are never valued twice (EWR-018,
/// EWR-019). A loan offset must be on an open loan of the grain's own FAC (EWR-020). Nothing here moves money or caps an
/// offset (VAL-010): the per-loan reservation does that when the offset is reserved, against core banking's live outstanding.
/// </summary>
public class RequestCommodityValuationHandler : IRequestHandler<RequestCommodityValuationCommand, ApplicationResult<CommodityValuationDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IGrainAllocationLookup _allocations;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly TimeProvider _clock;

    public RequestCommodityValuationHandler(ICommodityRepository repo, IGrainAllocationLookup allocations, ICreditFacilityRepository facilities,
        IRoleRepository roles, IFinancialSwitches switches, IServicingPolicy policy, CommodityExceptionWriter exceptions, TimeProvider? clock = null)
    {
        _repo = repo;
        _allocations = allocations;
        _facilities = facilities;
        _roles = roles;
        _switches = switches;
        _policy = policy;
        _exceptions = exceptions;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityValuationDto>> Handle(RequestCommodityValuationCommand c, CancellationToken ct = default)
    {
        var r = await _repo.GetReceiptAsync(c.ReceiptId, ct);
        if (r is null) return ApplicationResult<CommodityValuationDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, r.Programme, null, ct)
            || !await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, r.Programme, null, ct))
            return ApplicationResult<CommodityValuationDto>.Failure(CommodityGate.ValuationOff);
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        if (!CommodityRoles.Holds(roles, CommodityRoles.ValuationMakers))
            return ApplicationResult<CommodityValuationDto>.Failure("Only an FC maker can value grain.");

        // The same allocation again: the first valuation answers, and nothing is claimed twice.
        if (await _repo.GetLiveValuationForAllocationAsync(c.GrainAllocationId, ct) is { } live)
            return live.ReceiptId == c.ReceiptId
                ? ApplicationResult<CommodityValuationDto>.Success(CommodityValuationDto.From(live))
                : ApplicationResult<CommodityValuationDto>.Failure($"Allocation {live.PortalAllocationId} is already valued against receipt {live.ReceiptKey}.");

        if (!_allocations.Wired)
            return ApplicationResult<CommodityValuationDto>.Failure(
                "The GMP allocation register (CRMS-LR-007) is not connected in this environment, so no allocation can be valued.");
        var a = await _allocations.FindAsync(c.GrainAllocationId, ct);
        if (a is null) return ApplicationResult<CommodityValuationDto>.Failure("There is no such GMP allocation.");
        var now = _clock.GetUtcNow().UtcDateTime;

        var refusal = AllocationRefusal(a, r);
        if (refusal is { } rf)
        {
            await _exceptions.RaiseAsync(r, rf.Type, rf.Expected, rf.Actual, rf.Message, now, ct);
            await _repo.TrySaveAsync(ct);
            return ApplicationResult<CommodityValuationDto>.Failure(rf.Message);
        }
        if (await _repo.GetLivePledgeAsync(r.ReceiptKey, ct) is { } pledge)
            return ApplicationResult<CommodityValuationDto>.Failure(
                $"The receipt is pledged as security for {pledge.FacilityReference}. It is held until the pledge is released.");
        var freshness = await _policy.GetAsync<int>(ServicingPolicyKeys.ReceiptVerificationFreshnessHours, ct);
        if (r.Status != ReceiptVerificationStatus.Verified || r.Grade is null)
            return ApplicationResult<CommodityValuationDto>.Failure($"The receipt is {r.Status}{(r.HoldReason is null ? "" : $": {r.HoldReason}")}. Only verified grain can be valued.");
        if (!r.IsFresh(now, freshness))
            return ApplicationResult<CommodityValuationDto>.Failure(
                $"The receipt was last verified on {r.VerifiedAt:dd MMM yyyy HH:mm} UTC, more than {freshness} hours ago. Verify it again first.");

        var route = a.Route!.Value;
        var today = DateOnly.FromDateTime(now);
        var price = CommodityPriceRules.InForce(await _repo.GetPriceLineAsync(r.Programme, r.Commodity, r.Grade, route, ct), today,
            await _policy.GetAsync<int>(ServicingPolicyKeys.CommodityPriceMaxAgeDays, ct), c.PriceVersionId, $"{r.Commodity} grade {r.Grade} ({route})");
        if (!price.Found)
        {
            await _exceptions.RaiseAsync(r, price.Problem!.Value, "An approved, current price", "None usable", price.Message!, now, ct);
            await _repo.TrySaveAsync(ct);
            return ApplicationResult<CommodityValuationDto>.Failure(price.Message!);
        }

        CreditFacility? facility = null;
        if (route == CommodityRoute.LoanOffset)
        {
            facility = a.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
            if (CommodityFacilityRules.OffsetRefusal(facility, r) is { } wrong)
            {
                await _exceptions.RaiseAsync(r, ServicingExceptionType.CommodityWrongFacility, $"An open loan of {r.OwnerPartyId}",
                    facility?.FacilityReference ?? a.FacilityId?.ToString() ?? "none", wrong, now, ct);
                await _repo.TrySaveAsync(ct);
                return ApplicationResult<CommodityValuationDto>.Failure(wrong);
            }
        }

        var raised = CommodityValuation.Raise(r, a.Id, a.PortalAllocationId, route, a.QuantityMt, price.Price!, c.Lines ?? [], facility?.Id,
            facility?.FacilityReference, c.CorrelationId ?? string.Empty, c.UserId, c.UserName, roles, now);
        if (raised.IsFailure) return ApplicationResult<CommodityValuationDto>.Failure(raised.Error);
        var v = raised.Value;
        var claimed = r.ClaimForValuation(v.Tonnes, v.Id, route, c.UserId, c.UserName, now, freshness);
        if (claimed.IsFailure)
        {
            await _exceptions.RaiseAsync(r, ServicingExceptionType.CommoditySettlementQuantityConflict, $"{r.AvailableTonnes:0.###} MT free to value",
                $"{v.Tonnes:0.###} MT asked for by allocation {a.PortalAllocationId}", claimed.Error, now, ct);
            await _repo.TrySaveAsync(ct);
            return ApplicationResult<CommodityValuationDto>.Failure(claimed.Error);
        }
        await _repo.AddValuationAsync(v, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityValuationDto>.Success(CommodityValuationDto.From(v))
            : ApplicationResult<CommodityValuationDto>.Failure(
                "Someone else valued grain from this receipt, or this allocation, at the same moment, so nothing was claimed. Reload and try again.");
    }

    internal sealed record Refusal(ServicingExceptionType Type, string Expected, string Actual, string Message);

    /// <summary>The allocation and the receipt must describe the same grain of the same FAC (EWR-008, EWR-023, §15).</summary>
    internal static Refusal? AllocationRefusal(GrainAllocationView a, WarehouseReceiptVerification r)
    {
        if (a.Route is null)
            return new(ServicingExceptionType.CommodityReconciliationMismatch, "OrdinarySale or DebtOffset", "no settlement route",
                $"Allocation {a.PortalAllocationId} has no approved settlement route; only a sale or an offset is valued.");
        if (!string.Equals(a.FacId.Trim(), r.OwnerPartyId, StringComparison.Ordinal))
            return new(ServicingExceptionType.ReceiptWrongOwner, r.OwnerPartyId, a.FacId,
                $"Allocation {a.PortalAllocationId} is for FAC {a.FacId}, but receipt {r.ReceiptKey} is {r.OwnerPartyId}'s. One FAC's grain never values another's allocation.");
        if (string.IsNullOrWhiteSpace(a.WarehouseReceiptNumber)
            || CommodityMath.ReceiptKey(a.ExchangeOperator ?? string.Empty, a.WarehouseReceiptNumber) != r.ReceiptKey)
            return new(ServicingExceptionType.CommodityReconciliationMismatch, r.ReceiptKey, $"{a.ExchangeOperator}:{a.WarehouseReceiptNumber}",
                $"Allocation {a.PortalAllocationId} names receipt {a.ExchangeOperator}:{a.WarehouseReceiptNumber}, not {r.ReceiptKey}.");
        if (a.Commodity is { Length: > 0 } com && CommodityMath.Normalise(com) != r.Commodity)
            return new(ServicingExceptionType.ReceiptWrongCommodity, r.Commodity, com,
                $"Allocation {a.PortalAllocationId} is for {CommodityMath.Normalise(com)}, but the receipt holds {r.Commodity}.");
        if (!CommodityMath.IsTonnes(a.QuantityMt))
            return new(ServicingExceptionType.CommodityReconciliationMismatch, "Whole kilograms above zero", $"{a.QuantityMt}",
                $"Allocation {a.PortalAllocationId} is for {a.QuantityMt} MT, which is not a quantity that can be valued.");
        return null;
    }
}

public sealed record DecideCommodityValuationCommand(Guid ValuationId, bool Approve, string? Note, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<CommodityValuationDto>>;

/// <summary>
/// A different FC officer approves or rejects a valuation (EWR-022: never the maker, by user id, with no role that
/// bypasses it). To approve, the receipt must still be verified, fresh and not pledged, and an offset still on an open
/// loan of the FAC. Rejecting returns the tonnes. Approving fixes the valuation's fingerprint; it moves no money (VAL-010).
/// </summary>
public class DecideCommodityValuationHandler : IRequestHandler<DecideCommodityValuationCommand, ApplicationResult<CommodityValuationDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly TimeProvider _clock;

    public DecideCommodityValuationHandler(ICommodityRepository repo, ICreditFacilityRepository facilities, IRoleRepository roles,
        IFinancialSwitches switches, IServicingPolicy policy, TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _roles = roles;
        _switches = switches;
        _policy = policy;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityValuationDto>> Handle(DecideCommodityValuationCommand c, CancellationToken ct = default)
    {
        var v = await _repo.GetValuationAsync(c.ValuationId, ct);
        if (v is null) return ApplicationResult<CommodityValuationDto>.Failure("There is no such valuation.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, v.Programme, null, ct))
            return ApplicationResult<CommodityValuationDto>.Failure(CommodityGate.ValuationOff);
        var r = await _repo.GetReceiptAsync(v.ReceiptId, ct);
        if (r is null) return ApplicationResult<CommodityValuationDto>.Failure("The valuation's receipt is missing.");
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var now = _clock.GetUtcNow().UtcDateTime;

        if (!c.Approve)
        {
            var rejected = v.Reject(c.UserId, c.UserName, roles, c.Note ?? string.Empty, now, c.RowVersion);
            if (rejected.IsFailure) return ApplicationResult<CommodityValuationDto>.Failure(rejected.Error);
            r.ReleaseValuation(v.Tonnes, v.Id, c.UserId, c.UserName, "rejected", now);
        }
        else
        {
            if (c.UserId == v.MakerUserId)
                return ApplicationResult<CommodityValuationDto>.Failure("The person who raised the valuation cannot approve it. A second person must.");
            var freshness = await _policy.GetAsync<int>(ServicingPolicyKeys.ReceiptVerificationFreshnessHours, ct);
            if (!r.IsFresh(now, freshness))
                return ApplicationResult<CommodityValuationDto>.Failure(r.Status == ReceiptVerificationStatus.Verified
                    ? $"The receipt was last verified on {r.VerifiedAt:dd MMM yyyy HH:mm} UTC, more than {freshness} hours ago. Verify it again before approving."
                    : $"The receipt is now {r.Status}{(r.HoldReason is null ? "" : $": {r.HoldReason}")}. The valuation cannot be approved.");
            if (await _repo.GetLivePledgeAsync(r.ReceiptKey, ct) is not null)
                return ApplicationResult<CommodityValuationDto>.Failure("The receipt has been pledged as security since; the valuation cannot be approved.");
            if (v.Route == CommodityRoute.LoanOffset && v.FacilityId is { } fid
                && CommodityFacilityRules.OffsetRefusal(await _facilities.GetByIdAsync(fid, ct), r) is { } refusal)
                return ApplicationResult<CommodityValuationDto>.Failure(refusal);
            var approved = v.Approve(c.UserId, c.UserName, roles, c.Note, now, c.RowVersion);
            if (approved.IsFailure) return ApplicationResult<CommodityValuationDto>.Failure(approved.Error);
        }
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityValuationDto>.Success(CommodityValuationDto.From(v))
            : ApplicationResult<CommodityValuationDto>.Failure("The valuation or its receipt changed while you were deciding. Reload and check it again.");
    }
}

public sealed record RequestValuationReleaseCommand(Guid ValuationId, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<CommodityValuationDto>>;

public sealed record DecideValuationReleaseCommand(Guid ValuationId, bool Confirm, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<CommodityValuationDto>>;

/// <summary>An FC maker asks for an approved, unsettled valuation to be released (its allocation was cancelled); its tonnes stay claimed until a second person confirms.</summary>
public class RequestValuationReleaseHandler : IRequestHandler<RequestValuationReleaseCommand, ApplicationResult<CommodityValuationDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public RequestValuationReleaseHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityValuationDto>> Handle(RequestValuationReleaseCommand c, CancellationToken ct = default)
    {
        var v = await _repo.GetValuationAsync(c.ValuationId, ct);
        if (v is null) return ApplicationResult<CommodityValuationDto>.Failure("There is no such valuation.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, v.Programme, null, ct))
            return ApplicationResult<CommodityValuationDto>.Failure(CommodityGate.ValuationOff);
        var asked = v.RequestRelease(c.UserId, c.UserName, await CommodityAccess.RolesAsync(_roles, c.UserId, ct), c.Reason, _clock.GetUtcNow().UtcDateTime);
        if (asked.IsFailure) return ApplicationResult<CommodityValuationDto>.Failure(asked.Error);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityValuationDto>.Success(CommodityValuationDto.From(v))
            : ApplicationResult<CommodityValuationDto>.Failure("The valuation changed meanwhile. Reload and try again.");
    }
}

/// <summary>A second FC officer confirms the release (the tonnes return to the receipt) or turns it down.</summary>
public class DecideValuationReleaseHandler : IRequestHandler<DecideValuationReleaseCommand, ApplicationResult<CommodityValuationDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public DecideValuationReleaseHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityValuationDto>> Handle(DecideValuationReleaseCommand c, CancellationToken ct = default)
    {
        var v = await _repo.GetValuationAsync(c.ValuationId, ct);
        if (v is null) return ApplicationResult<CommodityValuationDto>.Failure("There is no such valuation.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, v.Programme, null, ct))
            return ApplicationResult<CommodityValuationDto>.Failure(CommodityGate.ValuationOff);
        var now = _clock.GetUtcNow().UtcDateTime;
        var decided = v.DecideRelease(c.Confirm, c.UserId, c.UserName, await CommodityAccess.RolesAsync(_roles, c.UserId, ct), now, c.RowVersion);
        if (decided.IsFailure) return ApplicationResult<CommodityValuationDto>.Failure(decided.Error);
        if (c.Confirm)
        {
            var r = await _repo.GetReceiptAsync(v.ReceiptId, ct);
            r?.ReleaseValuation(v.Tonnes, v.Id, c.UserId, c.UserName, $"released: {v.ReleaseReason}", now);
        }
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityValuationDto>.Success(CommodityValuationDto.From(v))
            : ApplicationResult<CommodityValuationDto>.Failure("The valuation or its receipt changed meanwhile. Reload and check it again.");
    }
}

// ── Pledges (WR-006) ────────────────────────────────────────────────────────────────────────────

public sealed record RequestReceiptPledgeCommand(Guid ReceiptId, Guid FacilityId, decimal Tonnes, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<ReceiptPledgeDto>>;

/// <summary>
/// An IC maker records a verified receipt as security for its own FAC's loan. The receipt key is held unique
/// among live pledges, so a receipt is pledged once; a receipt with grain allocated cannot be pledged.
/// </summary>
public class RequestReceiptPledgeHandler : IRequestHandler<RequestReceiptPledgeCommand, ApplicationResult<ReceiptPledgeDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly IGrainAllocationLookup _allocations;
    private readonly TimeProvider _clock;

    public RequestReceiptPledgeHandler(ICommodityRepository repo, ICreditFacilityRepository facilities, IRoleRepository roles,
        IFinancialSwitches switches, IServicingPolicy policy, IGrainAllocationLookup allocations, TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _roles = roles;
        _switches = switches;
        _policy = policy;
        _allocations = allocations;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<ReceiptPledgeDto>> Handle(RequestReceiptPledgeCommand c, CancellationToken ct = default)
    {
        var r = await _repo.GetReceiptAsync(c.ReceiptId, ct);
        if (r is null) return ApplicationResult<ReceiptPledgeDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.WarehouseReceiptPledgesEnabled, r.Programme, null, ct))
            return ApplicationResult<ReceiptPledgeDto>.Failure(CommodityGate.PledgesOff);
        var now = _clock.GetUtcNow().UtcDateTime;
        var freshness = await _policy.GetAsync<int>(ServicingPolicyKeys.ReceiptVerificationFreshnessHours, ct);
        if (!r.IsFresh(now, freshness))
            return ApplicationResult<ReceiptPledgeDto>.Failure(r.Status == ReceiptVerificationStatus.Verified
                ? $"The receipt was last verified more than {freshness} hours ago. Verify it again before it is taken as security."
                : $"The receipt is {r.Status}; only a verified receipt can be taken as security.");
        if (await _repo.GetLivePledgeAsync(r.ReceiptKey, ct) is { } live)
            return ApplicationResult<ReceiptPledgeDto>.Failure($"The receipt is already pledged to {live.FacilityReference}. A receipt is pledged once.");
        // A receipt is pledged or used for settlement, never both: the LR-007 register must hold none of it.
        if (!_allocations.Wired)
            return ApplicationResult<ReceiptPledgeDto>.Failure("The GMP allocation register (CRMS-LR-007) is not connected, so it cannot be shown that none of this receipt is already allocated.");
        if (await _allocations.ClaimedTonnesAsync(r.ExchangeCode, r.ReceiptNumber, ct) is var claimed && claimed > 0)
            return ApplicationResult<ReceiptPledgeDto>.Failure($"{claimed:0.###} MT of the receipt is already allocated for settlement. A receipt is used once: as security or for settlement, not both.");
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (CommodityFacilityRules.PledgeRefusal(facility, r) is { } refusal)
            return ApplicationResult<ReceiptPledgeDto>.Failure(refusal);

        var p = WarehouseReceiptPledge.Request(r, facility!.Id, facility.FacilityReference, c.Tonnes, c.Reason, c.UserId, c.UserName,
            await CommodityAccess.RolesAsync(_roles, c.UserId, ct), now);
        if (p.IsFailure) return ApplicationResult<ReceiptPledgeDto>.Failure(p.Error);
        r.NotePledge(true, p.Value.Id, $"{c.Tonnes:0.###} MT asked for as security for {facility.FacilityReference}.", c.UserId, c.UserName, now);
        await _repo.AddPledgeAsync(p.Value, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<ReceiptPledgeDto>.Success(ReceiptPledgeDto.From(p.Value))
            : ApplicationResult<ReceiptPledgeDto>.Failure("The receipt was pledged or allocated by someone else at the same moment. Reload and check it.");
    }
}

public sealed record DecideReceiptPledgeCommand(Guid PledgeId, bool Approve, string? Note, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<ReceiptPledgeDto>>;

public sealed record RequestPledgeReleaseCommand(Guid PledgeId, string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult<ReceiptPledgeDto>>;

public sealed record DecidePledgeReleaseCommand(Guid PledgeId, bool Confirm, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<ReceiptPledgeDto>>;

/// <summary>The pledge's two-person steps after it is recorded: approve or reject it, ask for its release, decide the release.</summary>
public class ReceiptPledgeDecisionHandler :
    IRequestHandler<DecideReceiptPledgeCommand, ApplicationResult<ReceiptPledgeDto>>,
    IRequestHandler<RequestPledgeReleaseCommand, ApplicationResult<ReceiptPledgeDto>>,
    IRequestHandler<DecidePledgeReleaseCommand, ApplicationResult<ReceiptPledgeDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public ReceiptPledgeDecisionHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public Task<ApplicationResult<ReceiptPledgeDto>> Handle(DecideReceiptPledgeCommand c, CancellationToken ct = default) =>
        ActAsync(c.PledgeId, c.UserId, c.UserName, (p, roles, now) => p.Decide(c.Approve, c.UserId, c.UserName, roles, c.Note, now, c.RowVersion),
            p => p.Status == ReceiptPledgeStatus.Rejected ? $"Rejected: {c.Note}" : "Approved as security.", ct);

    public Task<ApplicationResult<ReceiptPledgeDto>> Handle(RequestPledgeReleaseCommand c, CancellationToken ct = default) =>
        ActAsync(c.PledgeId, c.UserId, c.UserName, (p, roles, now) => p.RequestRelease(c.UserId, c.UserName, roles, c.Reason, now), null, ct);

    public Task<ApplicationResult<ReceiptPledgeDto>> Handle(DecidePledgeReleaseCommand c, CancellationToken ct = default) =>
        ActAsync(c.PledgeId, c.UserId, c.UserName, (p, roles, now) => p.DecideRelease(c.Confirm, c.UserId, c.UserName, roles, now, c.RowVersion),
            p => p.Status == ReceiptPledgeStatus.Released ? $"Released: {p.ReleaseReason}" : null, ct);

    private async Task<ApplicationResult<ReceiptPledgeDto>> ActAsync(Guid pledgeId, Guid userId, string userName,
        Func<WarehouseReceiptPledge, IReadOnlyList<string>, DateTime, Domain.Common.Result> act, Func<WarehouseReceiptPledge, string?>? note,
        CancellationToken ct)
    {
        var p = await _repo.GetPledgeAsync(pledgeId, ct);
        if (p is null) return ApplicationResult<ReceiptPledgeDto>.Failure("There is no such pledge.");
        var r = await _repo.GetReceiptAsync(p.ReceiptId, ct);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.WarehouseReceiptPledgesEnabled, r?.Programme ?? SwitchProgrammes.Rhshf, null, ct))
            return ApplicationResult<ReceiptPledgeDto>.Failure(CommodityGate.PledgesOff);
        var now = _clock.GetUtcNow().UtcDateTime;
        var done = act(p, await CommodityAccess.RolesAsync(_roles, userId, ct), now);
        if (done.IsFailure) return ApplicationResult<ReceiptPledgeDto>.Failure(done.Error);
        if (note?.Invoke(p) is { } text && r is not null)
            r.NotePledge(p.IsLive, p.Id, text, userId, userName, now);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<ReceiptPledgeDto>.Success(ReceiptPledgeDto.From(p))
            : ApplicationResult<ReceiptPledgeDto>.Failure("The pledge changed meanwhile. Reload and check it again.");
    }
}
