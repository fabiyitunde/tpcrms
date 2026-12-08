using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Posting;

/// <summary>
/// What the posting orchestrator asks the mixed-repayment coordination (CRMS-LR-011) just before it sends a repayment,
/// with the loan as core banking holds it now. Both answers are neutral while MixedRepaymentEnabled is off, so the
/// orchestrator behaves exactly as before.
/// </summary>
public interface IRepaymentCoordination
{
    /// <summary>
    /// What other repayments reserved ahead of this one on the loan and not yet in flight (first to reserve wins, M3): it is
    /// counted against what the loan owes as the in-flight postings are, so a later source cannot take room an earlier one
    /// was promised.
    /// </summary>
    Task<decimal> ReservedAheadAsync(FinancialPostingInstruction instruction, CreditFacility facility, CancellationToken ct = default);

    /// <summary>
    /// Why the posting must wait now without failing (LR-011 Dec 4: a grain offset during the RH-SHF nightly debit window
    /// on a loan with an instalment due), or null. A waiting posting stays queued and is sent on a later pass.
    /// </summary>
    Task<string?> WaitReasonAsync(FinancialPostingInstruction instruction, CreditFacility facility, FineractLoanWithTransactions loan,
        CancellationToken ct = default);

    /// <summary>
    /// Why the posting must never be sent (it is stopped before sending), or null: the reservation it was raised to carry was
    /// let go (the source cancelled or released) or is carried by another posting. Covers a cancellation that landed between
    /// the check before posting and the instruction being raised, so no posting outlives the room it was promised.
    /// </summary>
    Task<string?> StopReasonAsync(FinancialPostingInstruction instruction, CreditFacility facility, CancellationToken ct = default);
}

/// <summary>
/// What the posting orchestrator asks the correction workflow (CRMS-LR-014 §5) before it sends anything: a pending cancellation
/// of the instruction holds it (Stage B to D of the cancellation), so a posting is never sent while two people are deciding
/// whether to stop it. Neutral while FinancialReversalEnabled is off.
/// </summary>
public interface IPostingHolds
{
    /// <summary>Why the instruction must wait now without failing, or null.</summary>
    Task<string?> HoldReasonAsync(FinancialPostingInstruction instruction, CancellationToken ct = default);

    /// <summary>Why the instruction must never be sent (it is stopped before sending), or null: the correction that raised it
    /// was withdrawn, turned down or failed before it took the posting up.</summary>
    Task<string?> StopReasonAsync(FinancialPostingInstruction instruction, CancellationToken ct = default) => Task.FromResult<string?>(null);
}
