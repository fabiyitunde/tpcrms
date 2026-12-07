using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Grain;

/// <summary>
/// REPAYMENT_CONFIRMED and REPAYMENT_REVERSED for a grain offset name its allocation (CRMS-LR-009 §12, GR-028). The
/// read-back raises them once per core banking transaction, as for every repayment (LR-006): only once core banking holds
/// the repayment and the loan reconciles, with the split. When the transaction is a grain offset, found by its
/// allocation-derived externalId or by core banking's transaction id, the update also carries the allocation block, with
/// <c>confirmed</c> true only on REPAYMENT_CONFIRMED, so the portal closes the right allocation and nothing else.
/// </summary>
public class GrainRepaymentEventEnricher : IServicingPortalEventEnricher
{
    private readonly IGrainAllocationRepository _repo;

    public GrainRepaymentEventEnricher(IGrainAllocationRepository repo) => _repo = repo;

    public async Task<ServicingPortalEnvelope> EnrichAsync(CreditFacility facility, RhshfCallbackEventType type, ServicingPortalEnvelope envelope,
        CancellationToken ct)
    {
        if (envelope.GrainAllocation is not null) return envelope;
        long? txn;
        string? externalId = null;
        switch (type)
        {
            case RhshfCallbackEventType.RepaymentConfirmed when envelope.Repayment is { } r:
                txn = r.CbsTransactionId;
                externalId = r.ExternalId;
                break;
            case RhshfCallbackEventType.RepaymentReversed when envelope.Reversal is { } rv:
                txn = rv.OriginalCbsTransactionId;
                break;
            default:
                return envelope;
        }
        var byKey = GrainAllocation.AllocationIdFromExternalId(externalId);
        var txnRef = txn.ToString();
        var a = (await _repo.GetForFacilityAsync(facility.Id, ct))
            .FirstOrDefault(x => x.Route == GmpSettlementRoute.DebtOffset && (x.Id == byKey || x.CbsTransactionReference == txnRef));
        if (a is null) return envelope;
        var confirmed = type == RhshfCallbackEventType.RepaymentConfirmed;
        var word = confirmed ? "CONFIRMED" : "REVERSED";
        return envelope with
        {
            GrainAllocation = new PortalGrainAllocationPayload(a.PortalAllocationId, a.Reference, a.LatestRevision, GrainVocabulary.Classification(a.Route),
                word, word, null, null, a.BatchReference, a.ExchangeOperator, a.WarehouseReceiptNumber, a.RequestedQuantityMt,
                confirmed ? a.AppliedQuantityMt : 0m, confirmed ? a.HeldQuantityMt : a.HeldQuantityMt + a.AppliedQuantityMt, a.NetValue,
                confirmed ? a.AppliedAmount : 0m, a.HeldAmount, a.MaximumAmountAtCheck, a.OutstandingAtCheck, a.CapCheckedAt, a.PostingReference,
                txnRef, Confirmed: confirmed),
        };
    }
}
