using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;

namespace CRMS.Application.Servicing.Mixed;

/// <summary>
/// What the RH-SHF portal hears about mixed repayments (CRMS-LR-011 §13): REPAYMENT_RESERVED, REPAYMENT_EXCESS_DETECTED and
/// REPAYMENT_EXCESS_RESOLVED, through the existing signed webhook and RhshfCallbackAttempt outbox, each once (its key), in
/// the repayment family's order (schemaVersion 1, per-family versions, programme and participant type). Only for RH-SHF
/// loans, only while both MixedRepaymentEnabled and ServicingPortalEventsEnabled are on. The caller saves.
/// </summary>
public class MixedRepaymentEvents
{
    private readonly ServicingPortalEventWriter? _writer;
    private readonly IFinancialSwitches _switches;

    public MixedRepaymentEvents(IFinancialSwitches switches, ServicingPortalEventWriter? writer = null)
    {
        _switches = switches;
        _writer = writer;
    }

    public static string ReservedKey(RepaymentReservation r) => $"RSV:{r.Id:N}:{r.Status}";
    public static string ExcessKey(ExcessValueCase c, bool resolved) => $"XS:{c.Id:N}:{(resolved ? "Resolved" : "Detected")}";

    private async Task<bool> OnAsync(CreditFacility f, CancellationToken ct) =>
        _writer is not null && f.Track == FacilityTrack.Rhshf
        // Mixed repayment, or the collection-account route (CRMS-LR-010), whose receipts reserve through the same ledger: a cash
        // receipt's REPAYMENT_RESERVED carries what was received (requested), applied (reserved) and not applied (cut).
        // Strictly on: a switch in shadow (CRMS-LR-020 phase 1) tells the portal nothing, since nothing will be posted.
        && (await _switches.IsOnAsync(FinancialSwitchNames.MixedRepaymentEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct)
            || await _switches.IsOnAsync(FinancialSwitchNames.CashCollectionAccountRoute, null, null, ct))
        && await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);

    public async Task ReservedAsync(CreditFacility f, RepaymentReservation r, string? reason, DateTime at, CancellationToken ct)
    {
        if (!await OnAsync(f, ct)) return;
        await _writer!.RaiseAsync(f, RhshfCallbackEventType.RepaymentReserved, ReservedKey(r), at, r.CorrelationId,
            new HashSet<string>(StringComparer.Ordinal), e => e with
            {
                Reservation = new PortalReservationPayload(r.Id, Source(r.Channel), r.SourceKey, r.SourceReference, r.RequestedAmount, r.Amount,
                    r.CutAmount, r.Status.ToString().ToUpperInvariant(), r.Sequence, r.PriorityRule, r.PriorityRuleVersion, r.OutstandingAtReserve,
                    r.ReservedBeforeAtReserve, r.ReservedAt, reason),
            }, ct);
    }

    public async Task ExcessAsync(CreditFacility f, ExcessValueCase c, bool resolved, DateTime at, CancellationToken ct)
    {
        if (!await OnAsync(f, ct)) return;
        await _writer!.RaiseAsync(f, resolved ? RhshfCallbackEventType.ExcessValueResolved : RhshfCallbackEventType.ExcessValueDetected,
            ExcessKey(c, resolved), at, c.CorrelationId, new HashSet<string>(StringComparer.Ordinal), e => e with
            {
                Excess = new PortalExcessPayload(c.Id, c.Reference, c.ExcessType.ToString().ToUpperInvariant(),
                    c.SourceChannel is { } ch ? Source(ch) : null, c.SourceKey, c.SourceTransactionReference, c.Amount,
                    c.Status.ToString().ToUpperInvariant(), c.Treatment?.ToString().ToUpperInvariant(), c.DetectedAt, c.ResolvedAt),
            }, ct);
    }

    public static string Source(ReservationChannel channel) => channel == ReservationChannel.Grain ? "GRAIN" : "CASH";
}
