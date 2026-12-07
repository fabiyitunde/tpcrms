using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Commodity;

/// <summary>
/// The e-WR evidence a grain offset rests on: the verification and the approved valuation, each with its id and
/// fingerprint. The LR-007 allocation keeps these (GrainAllocation.LinkEvidence); the LR-009 check before posting asks
/// <see cref="CommodityOffsetEvidence.RecheckAsync"/> whether they still hold.
/// </summary>
public sealed record CommodityEvidence(Guid VerificationId, string VerificationFingerprint, Guid ValuationId, string ValuationFingerprint,
    decimal NetValue, decimal Tonnes, string ReceiptKey);

/// <summary>
/// What the grain offset (CRMS-LR-007 intake, CRMS-LR-009 posting) asks of the e-WR side before money moves. The
/// valuation for the allocation must be approved, a loan offset on that loan, its receipt still verified, fresh
/// (WR-009) and not pledged, and the amount its approved net value within the agreed tolerance; otherwise the offset is
/// refused, and a valuation discrepancy is raised in the exception register. None of this moves money or reduces a
/// loan (VAL-010): the reservation and the LR-013 orchestrator do, and only core banking's confirmed posting counts.
/// While <see cref="FinancialSwitchNames.CommodityValuationEnabled"/> is off for the programme, the e-WR side asks
/// nothing (<see cref="EvidenceOutcome.NotRequired"/>), so the grain offset works as before.
/// </summary>
public class CommodityOffsetEvidence
{
    private readonly ICommodityRepository _repo;
    private readonly IFinancialSwitches _switches;
    private readonly IServicingPolicy _policy;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly TimeProvider _clock;

    public CommodityOffsetEvidence(ICommodityRepository repo, IFinancialSwitches switches, IServicingPolicy policy, CommodityExceptionWriter exceptions,
        TimeProvider? clock = null)
    {
        _repo = repo;
        _switches = switches;
        _policy = policy;
        _clock = clock ?? TimeProvider.System;
        _exceptions = exceptions;
    }

    public enum EvidenceOutcome
    {
        /// <summary>The valuation switch is off for the programme: the e-WR side asks nothing.</summary>
        NotRequired,
        Confirmed,
        Refused,
    }

    public sealed record EvidenceAnswer(EvidenceOutcome Outcome, CommodityEvidence? Evidence, string? Message);

    /// <summary>At reservation: the offset of <paramref name="amount"/> for the allocation on the loan, against its approved valuation.</summary>
    public async Task<EvidenceAnswer> CheckOffsetAsync(Guid grainAllocationId, Guid facilityId, string programme, decimal amount,
        CancellationToken ct = default)
    {
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, SwitchProgrammes.Canonical(programme), null, ct))
            return new(EvidenceOutcome.NotRequired, null, null);
        return await CheckAsync(await _repo.GetLiveValuationForAllocationAsync(grainAllocationId, ct), facilityId, amount, ct);
    }

    /// <summary>The same check for the allocation as the portal names it (its allocation id), as the portal's grain reservation does.</summary>
    public async Task<EvidenceAnswer> CheckPortalOffsetAsync(string portalAllocationId, Guid facilityId, string programme, decimal amount,
        CancellationToken ct = default)
    {
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, SwitchProgrammes.Canonical(programme), null, ct))
            return new(EvidenceOutcome.NotRequired, null, null);
        return await CheckAsync(await _repo.GetLiveValuationByPortalAllocationIdAsync(portalAllocationId.Trim(), ct), facilityId, amount, ct);
    }

    private async Task<EvidenceAnswer> CheckAsync(CommodityValuation? v, Guid facilityId, decimal amount, CancellationToken ct)
    {
        if (v is null)
            return new(EvidenceOutcome.Refused, null, "The allocation has no CRMS valuation. FC must value it against its verified receipt first.");
        if (v.Route != CommodityRoute.LoanOffset || v.FacilityId != facilityId)
            return new(EvidenceOutcome.Refused, null, "The allocation's valuation is not a loan offset on this loan.");
        if (v.Status != CommodityValuationStatus.Approved)
            return new(EvidenceOutcome.Refused, null, $"The allocation's valuation is {v.Status}, not approved.");
        var r = await _repo.GetReceiptAsync(v.ReceiptId, ct);
        var refusal = await ReceiptRefusalAsync(r, ct);
        if (refusal is not null) return new(EvidenceOutcome.Refused, null, refusal);
        var tolerance = await _policy.GetAsync<decimal>(ServicingPolicyKeys.CommodityValuationTolerance, ct);
        if (Math.Abs(amount - v.NetValue) > tolerance)
        {
            var detail = $"The offset of {amount:N2} differs from allocation {v.PortalAllocationId}'s approved valuation of {v.NetValue:N2} by more than {tolerance:N2}.";
            await _exceptions.RaiseAsync(r!, ServicingExceptionType.CommodityValuationDiscrepancy, $"{v.NetValue:N2}", $"{amount:N2}", detail,
                _clock.GetUtcNow().UtcDateTime, ct);
            await _repo.TrySaveAsync(ct);
            return new(EvidenceOutcome.Refused, null, detail);
        }
        return new(EvidenceOutcome.Confirmed,
            new CommodityEvidence(r!.Id, r.VerificationFingerprint!, v.Id, v.Fingerprint!, v.NetValue, v.Tonnes, r.ReceiptKey), null);
    }

    /// <summary>Whether the e-WR side asks for evidence for this programme (CommodityValuationEnabled).</summary>
    public Task<bool> RequiredAsync(string programme, CancellationToken ct = default) =>
        _switches.IsOnAsync(FinancialSwitchNames.CommodityValuationEnabled, SwitchProgrammes.Canonical(programme), null, ct);

    /// <summary>
    /// The CRMS-LR-009 check just before a grain offset is posted: <see cref="RecheckAsync"/>, and the valuation not yet used.
    /// A valuation already settled was used by a confirmed settlement; the same grain value is never applied twice.
    /// </summary>
    public async Task<Result> RecheckForPostingAsync(Guid verificationId, string verificationFingerprint, Guid valuationId, string valuationFingerprint,
        CancellationToken ct = default)
    {
        var still = await RecheckAsync(verificationId, verificationFingerprint, valuationId, valuationFingerprint, ct);
        if (still.IsFailure) return still;
        var v = await _repo.GetValuationAsync(valuationId, ct);
        return v!.Status == CommodityValuationStatus.Settled
            ? Result.Failure($"The valuation the offset rests on was already used by settlement {v.SettlementReference}.")
            : Result.Success();
    }

    /// <summary>
    /// Just before posting: the evidence the offset was reserved on is unchanged. A receipt re-verified, reversed, held
    /// or pledged since, a verification gone stale, or a valuation released or changed stops the posting.
    /// </summary>
    public async Task<Result> RecheckAsync(Guid verificationId, string verificationFingerprint, Guid valuationId, string valuationFingerprint,
        CancellationToken ct = default)
    {
        var v = await _repo.GetValuationAsync(valuationId, ct);
        if (v is null || v.ReceiptId != verificationId)
            return Result.Failure("The valuation the offset rests on is missing or for another receipt.");
        if (v.Status is not (CommodityValuationStatus.Approved or CommodityValuationStatus.Settled))
            return Result.Failure($"The valuation the offset rests on is now {v.Status}.");
        if (!string.Equals(v.Fingerprint, valuationFingerprint, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(v.ComputeFingerprint(), valuationFingerprint, StringComparison.OrdinalIgnoreCase))
            return Result.Failure("The valuation the offset rests on has changed since it was reserved.");
        var r = await _repo.GetReceiptAsync(verificationId, ct);
        if (await ReceiptRefusalAsync(r, ct) is { } refusal) return Result.Failure(refusal);
        if (!string.Equals(r!.VerificationFingerprint, verificationFingerprint, StringComparison.OrdinalIgnoreCase))
            return Result.Failure("The receipt's verification has changed since the offset was reserved. Check it again before posting.");
        return Result.Success();
    }

    /// <summary>Marks the valuation settled once its settlement is confirmed (core banking's transaction for an offset, read back).</summary>
    public async Task<Result> MarkSettledAsync(Guid grainAllocationId, string settlementReference, CancellationToken ct = default)
    {
        var v = await _repo.GetLiveValuationForAllocationAsync(grainAllocationId, ct);
        if (v is null) return Result.Failure("The allocation has no live valuation.");
        var now = _clock.GetUtcNow().UtcDateTime;
        var wasSettled = v.Status == CommodityValuationStatus.Settled;
        var settled = v.MarkSettled(settlementReference, now);
        if (settled.IsFailure) return settled;
        if (!wasSettled && await _repo.GetReceiptAsync(v.ReceiptId, ct) is { } r)
            r.NoteSettled(v.Tonnes, v.Id, settlementReference, now);
        return await _repo.TrySaveAsync(ct) ? Result.Success() : Result.Failure("The valuation changed meanwhile. Try again.");
    }

    private async Task<string?> ReceiptRefusalAsync(WarehouseReceiptVerification? r, CancellationToken ct)
    {
        if (r is null) return "The receipt the valuation rests on is missing.";
        var hours = await _policy.GetAsync<int>(ServicingPolicyKeys.ReceiptVerificationFreshnessHours, ct);
        if (!r.IsFresh(_clock.GetUtcNow().UtcDateTime, hours))
            return r.Status == ReceiptVerificationStatus.Verified
                ? $"The receipt was last verified more than {hours} hours ago. Verify it again before the offset goes ahead."
                : $"The receipt is now {r.Status}; the offset cannot go ahead.";
        if (await _repo.GetLivePledgeAsync(r.ReceiptKey, ct) is not null)
            return "The receipt is pledged as security; the offset cannot go ahead.";
        return null;
    }
}
