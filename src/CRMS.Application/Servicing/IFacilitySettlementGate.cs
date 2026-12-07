using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Application.Servicing;

/// <param name="Applies">Whether the mixed-repayment rules apply to the facility (MixedRepaymentEnabled is on for it).
/// When false the read-back settles as it always did and an overpaid loan stays Active.</param>
/// <param name="Blockers">What still stops the facility from being settled, in words. Empty when nothing does.</param>
public sealed record SettlementGateResult(bool Applies, IReadOnlyList<string> Blockers)
{
    public static readonly SettlementGateResult NotApplicable = new(false, []);
}

/// <summary>
/// The extra conditions a loan must meet before the CRMS calls it settled (CRMS-LR-011 MX-SETTLE): beyond core banking
/// closing it with the record reconciled and nothing open, no repayment reservation is still open, every posting the
/// CRMS made on it is reconciled, and no excess value is still unresolved (an overpaid loan is not settled until its
/// refund is done, MX-OVERPAID).
/// </summary>
public interface IFacilitySettlementGate
{
    Task<SettlementGateResult> CheckAsync(CreditFacility facility, CancellationToken ct = default);
}
