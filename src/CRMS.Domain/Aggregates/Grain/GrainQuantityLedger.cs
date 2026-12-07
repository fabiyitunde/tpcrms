using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Grain;

/// <summary>
/// The CRMS's settlement-exclusivity register for one economic quantity of grain (CRMS-LR-007 §7,
/// GMPSettlementExclusivityRegister): the reconciled e-WR of one GMP batch, keyed by the exchange operator and
/// receipt number (or by the batch when no receipt is named). It is not a commodity ledger: the portal stays the
/// system of record for batches, receipts and accepted tonnes. It counts the tonnes the allocations the CRMS has
/// been told about claim, by route, so the same tonne can never be both paid in cash and set against a loan, nor
/// claimed twice under any programme (EX-001, EX-003, EX-009, EX-010; BR-GMP-007-01).
/// <para>
/// Invariant: <c>CashMt + OffsetMt + HeldMt ≤ AcceptedMt</c>, every figure ≥ 0. A claim is made in the same save as
/// the allocation that makes it, and <see cref="Version"/> is a concurrency token: of two requests claiming the last
/// tonnes at the same moment, one save lands and the other is refused (GMP-021). The batch reference is unique in the
/// table, so one batch has one receipt and one receipt one batch (EX-002, GMP-006).
/// </para>
/// </summary>
public class GrainQuantityLedger
{
    public const int MaxKeyLength = 160;

    /// <summary>"EWR:{operator}:{receipt}" or "BATCH:{batch}".</summary>
    public string EconomicQuantityKey { get; private set; } = string.Empty;
    public string BatchReference { get; private set; } = string.Empty;
    public string? ExchangeOperator { get; private set; }
    public string? WarehouseReceiptNumber { get; private set; }
    public string FacId { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string? Commodity { get; private set; }
    public string? Season { get; private set; }

    public decimal AcceptedMt { get; private set; }
    public decimal CashMt { get; private set; }
    public decimal OffsetMt { get; private set; }
    /// <summary>Claimed but on no route yet: held allocations, the excess cut from an offset (M2), reversed grain.</summary>
    public decimal HeldMt { get; private set; }

    public DateTime FirstSeenAt { get; private set; }
    public DateTime LastChangedAt { get; private set; }
    public int Version { get; private set; }

    private GrainQuantityLedger() { }

    public static string KeyFor(string? exchangeOperator, string? receiptNumber, string batchReference) =>
        !string.IsNullOrWhiteSpace(receiptNumber)
            ? $"EWR:{(exchangeOperator ?? "").Trim().ToUpperInvariant()}:{receiptNumber.Trim().ToUpperInvariant()}"
            : $"BATCH:{batchReference.Trim().ToUpperInvariant()}";

    public static GrainQuantityLedger Open(string key, string batchReference, string? exchangeOperator, string? receiptNumber, string facId,
        string programme, string? commodity, string? season, decimal acceptedMt, DateTime at) => new()
    {
        EconomicQuantityKey = key,
        BatchReference = batchReference.Trim().ToUpperInvariant(),
        ExchangeOperator = string.IsNullOrWhiteSpace(exchangeOperator) ? null : exchangeOperator.Trim().ToUpperInvariant(),
        WarehouseReceiptNumber = string.IsNullOrWhiteSpace(receiptNumber) ? null : receiptNumber.Trim().ToUpperInvariant(),
        FacId = facId.Trim(),
        Programme = programme,
        Commodity = commodity?.Trim(),
        Season = season?.Trim(),
        AcceptedMt = acceptedMt,
        FirstSeenAt = at,
        LastChangedAt = at,
        Version = 1,
    };

    public decimal ClaimedMt => CashMt + OffsetMt + HeldMt;

    /// <summary>Qᵤ = Qₐ − everything claimed. Never negative.</summary>
    public decimal UnallocatedMt => AcceptedMt - ClaimedMt;

    /// <summary>Claims tonnes for a route. Refused when it would take more than is unallocated (GMP-007, GMP-008).</summary>
    public Result Claim(GmpSettlementRoute route, decimal quantityMt, DateTime at)
    {
        if (quantityMt <= 0)
            return Result.Failure("A claim must be for more than zero tonnes.");
        if (quantityMt > UnallocatedMt)
            return Result.Failure($"Only {UnallocatedMt:N3} MT of the {AcceptedMt:N3} MT accepted is unallocated; {quantityMt:N3} MT was asked for.");
        switch (route)
        {
            case GmpSettlementRoute.OrdinarySale: CashMt += quantityMt; break;
            case GmpSettlementRoute.DebtOffset: OffsetMt += quantityMt; break;
            default: HeldMt += quantityMt; break;
        }
        Touch(at);
        return Result.Success();
    }

    /// <summary>Gives tonnes back to unallocated (a cancellation the portal sent).</summary>
    public void Release(GmpSettlementRoute route, decimal quantityMt, DateTime at)
    {
        if (quantityMt <= 0) return;
        switch (route)
        {
            case GmpSettlementRoute.OrdinarySale: CashMt = Math.Max(0, CashMt - quantityMt); break;
            case GmpSettlementRoute.DebtOffset: OffsetMt = Math.Max(0, OffsetMt - quantityMt); break;
            default: HeldMt = Math.Max(0, HeldMt - quantityMt); break;
        }
        Touch(at);
    }

    /// <summary>Moves tonnes from a route to held (the excess of an offset, a reversed offset): still claimed, on no route.</summary>
    public void MoveToHeld(GmpSettlementRoute from, decimal quantityMt, DateTime at)
    {
        if (quantityMt <= 0) return;
        Release(from, quantityMt, at);
        HeldMt += quantityMt;
        Touch(at);
    }

    /// <summary>Moves held tonnes onto a route (a held allocation released into its reservation).</summary>
    public Result MoveFromHeld(GmpSettlementRoute to, decimal quantityMt, DateTime at)
    {
        if (quantityMt <= 0) return Result.Success();
        if (quantityMt > HeldMt)
            return Result.Failure($"Only {HeldMt:N3} MT is held.");
        HeldMt -= quantityMt;
        if (to == GmpSettlementRoute.OrdinarySale) CashMt += quantityMt;
        else if (to == GmpSettlementRoute.DebtOffset) OffsetMt += quantityMt;
        else HeldMt += quantityMt;
        Touch(at);
        return Result.Success();
    }

    private void Touch(DateTime at)
    {
        LastChangedAt = at;
        Version++;
    }
}
