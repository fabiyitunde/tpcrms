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

// ── Valuation and allocation (§7 to §9) ─────────────────────────────────────────────────────────

public sealed record PreviewCommodityValuationQuery(Guid ReceiptId, CommodityRoute Route, decimal Tonnes,
    IReadOnlyList<CommodityValuationLineInput>? Lines, Guid? PriceVersionId, Guid UserId) : IRequest<ApplicationResult<CommodityValuationPreviewDto>>;

/// <summary>Works out what an allocation would be worth today, from the approved price in force. Stores and reserves nothing.</summary>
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

public sealed record RequestCommodityAllocationCommand(Guid ReceiptId, CommodityRoute Route, decimal Tonnes, Guid? FacilityId,
    IReadOnlyList<CommodityValuationLineInput>? Lines, Guid? PriceVersionId, string? ExternalAllocationId, string? CorrelationId,
    Guid UserId, string UserName) : IRequest<ApplicationResult<CommodityAllocationDto>>;

/// <summary>
/// An FC maker allocates tonnes of a verified receipt to a route, valued then and there at the approved price
/// in force (VAL-003). The tonnes are reserved at once (QCONS): the receipt's concurrency token means two
/// allocations raised together cannot both take the same tonnes (EWR-019). A loan offset must name an open
/// loan of the grain's own FAC (EWR-020, EWR-023), and its net value may not pass what core banking says the
/// loan owes now, less other unsettled offsets: a larger one is refused whole, with the maximum, and the excess
/// stays with the portal (EWR-021). Nothing here moves money (VAL-010).
/// </summary>
public class RequestCommodityAllocationHandler : IRequestHandler<RequestCommodityAllocationCommand, ApplicationResult<CommodityAllocationDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly CommodityOffsetCap _cap;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly TimeProvider _clock;

    public RequestCommodityAllocationHandler(ICommodityRepository repo, ICreditFacilityRepository facilities, IRoleRepository roles,
        IFinancialSwitches switches, IServicingPolicy policy, CommodityOffsetCap cap, CommodityExceptionWriter exceptions, TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _roles = roles;
        _switches = switches;
        _policy = policy;
        _cap = cap;
        _exceptions = exceptions;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityAllocationDto>> Handle(RequestCommodityAllocationCommand c, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(c.ExternalAllocationId)
            && await _repo.GetAllocationByExternalIdAsync(c.ExternalAllocationId.Trim(), ct) is { } repeat)
            return repeat.ReceiptId == c.ReceiptId && repeat.Route == c.Route && repeat.Tonnes == c.Tonnes
                ? ApplicationResult<CommodityAllocationDto>.Success(CommodityAllocationDto.From(repeat))
                : ApplicationResult<CommodityAllocationDto>.Failure($"Allocation id {c.ExternalAllocationId} was already used for another allocation.");

        var r = await _repo.GetReceiptAsync(c.ReceiptId, ct);
        if (r is null) return ApplicationResult<CommodityAllocationDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, r.Programme, null, ct)
            || !await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, r.Programme, null, ct))
            return ApplicationResult<CommodityAllocationDto>.Failure(CommodityGate.ValuationOff);
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        if (!CommodityRoles.Holds(roles, CommodityRoles.ValuationMakers))
            return ApplicationResult<CommodityAllocationDto>.Failure("Only an FC maker can allocate grain and value it.");

        var now = _clock.GetUtcNow().UtcDateTime;
        if (await _repo.GetLivePledgeAsync(r.ReceiptKey, ct) is { } pledge)
            return ApplicationResult<CommodityAllocationDto>.Failure(
                $"The receipt is pledged as security for {pledge.FacilityReference}. It is held until the pledge is released.");
        var freshness = await _policy.GetAsync<int>(ServicingPolicyKeys.ReceiptVerificationFreshnessHours, ct);
        if (r.Status != ReceiptVerificationStatus.Verified || r.Grade is null)
            return ApplicationResult<CommodityAllocationDto>.Failure($"The receipt is {r.Status}{(r.HoldReason is null ? "" : $": {r.HoldReason}")}. Only verified grain can be allocated.");
        if (!r.IsFresh(now, freshness))
            return ApplicationResult<CommodityAllocationDto>.Failure(
                $"The receipt was last verified on {r.VerifiedAt:dd MMM yyyy HH:mm} UTC, more than {freshness} hours ago. Verify it again first.");

        var today = DateOnly.FromDateTime(now);
        var price = CommodityPriceRules.InForce(await _repo.GetPriceLineAsync(r.Programme, r.Commodity, r.Grade, c.Route, ct), today,
            await _policy.GetAsync<int>(ServicingPolicyKeys.CommodityPriceMaxAgeDays, ct), c.PriceVersionId, $"{r.Commodity} grade {r.Grade} ({c.Route})");
        if (!price.Found)
        {
            await _exceptions.RaiseAsync(r, price.Problem!.Value, "An approved, current price", "None usable", price.Message!, now, ct);
            await _repo.TrySaveAsync(ct);
            return ApplicationResult<CommodityAllocationDto>.Failure(price.Message!);
        }

        CreditFacility? facility = null;
        if (c.Route == CommodityRoute.LoanOffset)
        {
            if (c.FacilityId is not { } fid) return ApplicationResult<CommodityAllocationDto>.Failure("Name the loan the offset repays.");
            facility = await _facilities.GetByIdAsync(fid, ct);
            if (CommodityFacilityRules.OffsetRefusal(facility, r) is { } refusal)
            {
                await _exceptions.RaiseAsync(r, ServicingExceptionType.CommodityWrongFacility, $"An open loan of {r.OwnerPartyId}",
                    facility?.FacilityReference ?? fid.ToString(), refusal, now, ct);
                await _repo.TrySaveAsync(ct);
                return ApplicationResult<CommodityAllocationDto>.Failure(refusal);
            }
        }

        var raised = CommodityAllocation.Raise(r, c.Route, c.Tonnes, price.Price!, c.Lines ?? [], facility?.Id, facility?.FacilityReference,
            c.ExternalAllocationId, c.CorrelationId ?? string.Empty, c.UserId, c.UserName, roles, now);
        if (raised.IsFailure) return ApplicationResult<CommodityAllocationDto>.Failure(raised.Error);
        var a = raised.Value;

        if (facility is not null)
        {
            var cap = await _cap.ReadAsync(facility, null, ct);
            if (cap.IsFailure) return ApplicationResult<CommodityAllocationDto>.Failure(cap.Error);
            if (a.NetValue > cap.Value.Maximum)
                return ApplicationResult<CommodityAllocationDto>.Failure(CapRefusal(a, cap.Value));
            a.RecordCapCheck(cap.Value.Outstanding, cap.Value.ReadAt);
        }

        var reserved = r.Reserve(c.Tonnes, a.Id, c.Route, c.UserId, c.UserName, now, freshness);
        if (reserved.IsFailure) return ApplicationResult<CommodityAllocationDto>.Failure(reserved.Error);
        await _repo.AddAllocationAsync(a, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityAllocationDto>.Success(CommodityAllocationDto.From(a))
            : ApplicationResult<CommodityAllocationDto>.Failure(
                "Someone else allocated from this receipt at the same moment, so nothing was reserved. Reload to see what is still free, and try again.");
    }

    internal static string CapRefusal(CommodityAllocation a, CommodityOffsetCapacity cap)
    {
        var netPerTonne = a.NetValue / a.Tonnes;
        var fit = netPerTonne <= 0 ? 0m : Math.Floor(cap.Maximum / netPerTonne * 1000m) / 1000m;
        return $"The offset of {a.NetValue:N2} is more than the loan can take. Core banking says it owes {cap.Outstanding:N2}" +
               (cap.ClaimedByOtherOffsets > 0 ? $", of which {cap.ClaimedByOtherOffsets:N2} is already claimed by other grain offsets" : "") +
               $", so the most this offset can be is {cap.Maximum:N2} (about {fit:0.###} MT at this valuation). The whole offset is refused; " +
               "the excess stays with the portal, unallocated or for a cash sale.";
    }
}

public sealed record DecideCommodityAllocationCommand(Guid AllocationId, bool Approve, string? Note, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<CommodityAllocationDto>>;

/// <summary>
/// A different FC officer approves or rejects an allocation and its valuation (EWR-022: never the maker). The
/// receipt must still be verified and fresh, not pledged, and an offset must still fit the loan read live.
/// Rejecting returns the tonnes. Approving moves no money and changes no loan (VAL-010).
/// </summary>
public class DecideCommodityAllocationHandler : IRequestHandler<DecideCommodityAllocationCommand, ApplicationResult<CommodityAllocationDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly CommodityOffsetCap _cap;
    private readonly TimeProvider _clock;

    public DecideCommodityAllocationHandler(ICommodityRepository repo, ICreditFacilityRepository facilities, IRoleRepository roles,
        IFinancialSwitches switches, IServicingPolicy policy, CommodityOffsetCap cap, TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _roles = roles;
        _switches = switches;
        _policy = policy;
        _cap = cap;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityAllocationDto>> Handle(DecideCommodityAllocationCommand c, CancellationToken ct = default)
    {
        var a = await _repo.GetAllocationAsync(c.AllocationId, ct);
        if (a is null) return ApplicationResult<CommodityAllocationDto>.Failure("There is no such allocation.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, a.Programme, null, ct))
            return ApplicationResult<CommodityAllocationDto>.Failure(CommodityGate.ValuationOff);
        var r = await _repo.GetReceiptAsync(a.ReceiptId, ct);
        if (r is null) return ApplicationResult<CommodityAllocationDto>.Failure("The allocation's receipt is missing.");
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var now = _clock.GetUtcNow().UtcDateTime;

        if (!c.Approve)
        {
            var rejected = a.Reject(c.UserId, c.UserName, roles, c.Note ?? string.Empty, now, c.RowVersion);
            if (rejected.IsFailure) return ApplicationResult<CommodityAllocationDto>.Failure(rejected.Error);
            r.Unreserve(a.Tonnes, a.Id, c.UserId, c.UserName, "rejected", now);
        }
        else
        {
            if (c.UserId == a.MakerUserId)
                return ApplicationResult<CommodityAllocationDto>.Failure("The person who raised the allocation cannot approve it. A second person must.");
            var freshness = await _policy.GetAsync<int>(ServicingPolicyKeys.ReceiptVerificationFreshnessHours, ct);
            if (!r.IsFresh(now, freshness))
                return ApplicationResult<CommodityAllocationDto>.Failure(r.Status == ReceiptVerificationStatus.Verified
                    ? $"The receipt was last verified on {r.VerifiedAt:dd MMM yyyy HH:mm} UTC, more than {freshness} hours ago. Verify it again before approving."
                    : $"The receipt is now {r.Status}{(r.HoldReason is null ? "" : $": {r.HoldReason}")}. The allocation cannot be approved.");
            if (await _repo.GetLivePledgeAsync(r.ReceiptKey, ct) is not null)
                return ApplicationResult<CommodityAllocationDto>.Failure("The receipt has been pledged as security since; the allocation cannot be approved.");
            if (a.Route == CommodityRoute.LoanOffset && a.FacilityId is { } fid)
            {
                var facility = await _facilities.GetByIdAsync(fid, ct);
                if (CommodityFacilityRules.OffsetRefusal(facility, r) is { } refusal)
                    return ApplicationResult<CommodityAllocationDto>.Failure(refusal);
                var cap = await _cap.ReadAsync(facility!, a.Id, ct);
                if (cap.IsFailure) return ApplicationResult<CommodityAllocationDto>.Failure(cap.Error);
                if (a.NetValue > cap.Value.Maximum)
                    return ApplicationResult<CommodityAllocationDto>.Failure(RequestCommodityAllocationHandler.CapRefusal(a, cap.Value)
                        + " Reject this allocation; a smaller one can be raised.");
                a.RecordCapCheck(cap.Value.Outstanding, cap.Value.ReadAt);
            }
            var approved = a.Approve(c.UserId, c.UserName, roles, c.Note, now, c.RowVersion);
            if (approved.IsFailure) return ApplicationResult<CommodityAllocationDto>.Failure(approved.Error);
        }
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityAllocationDto>.Success(CommodityAllocationDto.From(a))
            : ApplicationResult<CommodityAllocationDto>.Failure("The allocation or its receipt changed while you were deciding. Reload and check it again.");
    }
}

public sealed record RequestAllocationReleaseCommand(Guid AllocationId, string Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<CommodityAllocationDto>>;

public sealed record DecideAllocationReleaseCommand(Guid AllocationId, bool Confirm, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<CommodityAllocationDto>>;

/// <summary>An FC maker asks for an approved, unsettled allocation to be released; its tonnes stay reserved until a second person confirms.</summary>
public class RequestAllocationReleaseHandler : IRequestHandler<RequestAllocationReleaseCommand, ApplicationResult<CommodityAllocationDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public RequestAllocationReleaseHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityAllocationDto>> Handle(RequestAllocationReleaseCommand c, CancellationToken ct = default)
    {
        var a = await _repo.GetAllocationAsync(c.AllocationId, ct);
        if (a is null) return ApplicationResult<CommodityAllocationDto>.Failure("There is no such allocation.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, a.Programme, null, ct))
            return ApplicationResult<CommodityAllocationDto>.Failure(CommodityGate.ValuationOff);
        var asked = a.RequestRelease(c.UserId, c.UserName, await CommodityAccess.RolesAsync(_roles, c.UserId, ct), c.Reason, _clock.GetUtcNow().UtcDateTime);
        if (asked.IsFailure) return ApplicationResult<CommodityAllocationDto>.Failure(asked.Error);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityAllocationDto>.Success(CommodityAllocationDto.From(a))
            : ApplicationResult<CommodityAllocationDto>.Failure("The allocation changed meanwhile. Reload and try again.");
    }
}

/// <summary>A second FC officer confirms the release (the tonnes return to the receipt) or turns it down.</summary>
public class DecideAllocationReleaseHandler : IRequestHandler<DecideAllocationReleaseCommand, ApplicationResult<CommodityAllocationDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public DecideAllocationReleaseHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<CommodityAllocationDto>> Handle(DecideAllocationReleaseCommand c, CancellationToken ct = default)
    {
        var a = await _repo.GetAllocationAsync(c.AllocationId, ct);
        if (a is null) return ApplicationResult<CommodityAllocationDto>.Failure("There is no such allocation.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, a.Programme, null, ct))
            return ApplicationResult<CommodityAllocationDto>.Failure(CommodityGate.ValuationOff);
        var now = _clock.GetUtcNow().UtcDateTime;
        var decided = a.DecideRelease(c.Confirm, c.UserId, c.UserName, await CommodityAccess.RolesAsync(_roles, c.UserId, ct), now, c.RowVersion);
        if (decided.IsFailure) return ApplicationResult<CommodityAllocationDto>.Failure(decided.Error);
        if (c.Confirm)
        {
            var r = await _repo.GetReceiptAsync(a.ReceiptId, ct);
            r?.Unreserve(a.Tonnes, a.Id, c.UserId, c.UserName, $"released: {a.ReleaseReason}", now);
        }
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<CommodityAllocationDto>.Success(CommodityAllocationDto.From(a))
            : ApplicationResult<CommodityAllocationDto>.Failure("The allocation or its receipt changed meanwhile. Reload and check it again.");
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
    private readonly TimeProvider _clock;

    public RequestReceiptPledgeHandler(ICommodityRepository repo, ICreditFacilityRepository facilities, IRoleRepository roles,
        IFinancialSwitches switches, IServicingPolicy policy, TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _roles = roles;
        _switches = switches;
        _policy = policy;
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
