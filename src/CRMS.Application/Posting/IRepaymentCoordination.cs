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
