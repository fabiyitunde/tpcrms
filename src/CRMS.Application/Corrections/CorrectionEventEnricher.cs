using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Corrections;

/// <summary>
/// The correction block on a servicing update (CRMS-LR-014 REV-R010, PT-REVVER, PM-NET). schemaVersion 1, optional: a portal that
/// does not read it loses nothing. <paramref name="Revision"/> is the correction's place in the original's history (0 for the first
/// reversal of it), so a later correction is never overwritten by an earlier one arriving late.
/// </summary>
public sealed record PortalCorrectionPayload(
    string CorrectionReference,
    string Kind,
    string ReasonCode,
    long OriginalCbsTransactionId,
    string OriginalReference,
    decimal OriginalAmount,
    decimal ReversedAmount,
    decimal ReversedTotal,
    decimal NetAmount,
    long? ReplacementCbsTransactionId,
    int Revision,
    string Status);

/// <summary>
/// Adds the correction block to REPAYMENT_REVERSED (for the transaction a correction undid) and REPAYMENT_CONFIRMED (for the
/// replacement a partial reversal left), then hands the update to the next enricher (the grain allocation block). The read-back
/// still raises each update once per core banking transaction; this only says which correction it belongs to.
/// </summary>
public class CorrectionEventEnricher : IServicingPortalEventEnricher
{
    private readonly IFinancialCorrectionRepository _corrections;
    private readonly IServicingPortalEventEnricher? _next;

    public CorrectionEventEnricher(IFinancialCorrectionRepository corrections, IServicingPortalEventEnricher? next = null)
    {
        _corrections = corrections;
        _next = next;
    }

    public async Task<ServicingPortalEnvelope> EnrichAsync(CreditFacility facility, RhshfCallbackEventType type, ServicingPortalEnvelope envelope,
        CancellationToken ct)
    {
        if (_next is not null) envelope = await _next.EnrichAsync(facility, type, envelope, ct);
        if (envelope.Correction is not null) return envelope;
        // The read-back raises these as soon as core banking shows the reversal, which can be before the correction records its own
        // confirmation: a correction whose posting was raised is matched by the transaction it undid, or by its replacement's externalId
        // (the posting's own key, CRMS-PI-{id}).
        var reversals = (await _corrections.GetForFacilityAsync(facility.Id, ct))
            .Where(c => c.Kind == CorrectionKind.Reversal && c.PostingInstructionId is not null
                        && c.Status is not (CorrectionStatus.Failed or CorrectionStatus.Rejected or CorrectionStatus.Withdrawn)).ToList();
        if (reversals.Count == 0) return envelope;
        FinancialCorrectionRequest? match = type switch
        {
            RhshfCallbackEventType.RepaymentReversed when envelope.Reversal is { } rv => reversals.FirstOrDefault(c => c.TargetCbsTransactionId == rv.OriginalCbsTransactionId),
            RhshfCallbackEventType.RepaymentConfirmed when envelope.Repayment is { } r => reversals.FirstOrDefault(c =>
                c.ReplacementCbsTransactionId == r.CbsTransactionId
                || (c.ReplacementAmount is not null && r.ExternalId == Domain.Aggregates.Posting.FinancialPostingInstruction.NewKey(c.PostingInstructionId!.Value))),
            _ => null,
        };
        if (match is null) return envelope;
        var chain = reversals.Where(c => c.RootCbsTransactionId == match.RootCbsTransactionId && c.Revision <= match.Revision).ToList();
        var total = chain.Sum(c => c.RequestedAmount);
        return envelope with
        {
            Correction = new PortalCorrectionPayload(match.Reference, match.Kind.ToString().ToUpperInvariant(), match.ReasonCode.ToString(),
                match.RootCbsTransactionId!.Value, match.OriginalReference, match.OriginalAmount, match.RequestedAmount, total, match.OriginalAmount - total,
                match.ReplacementCbsTransactionId ?? (type == RhshfCallbackEventType.RepaymentConfirmed ? envelope.Repayment?.CbsTransactionId : null),
                match.Revision, "CONFIRMED"),
        };
    }
}
