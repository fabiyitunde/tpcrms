using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

/// <summary>What one read of core banking's transactions changes in the CRMS's mirror.</summary>
public sealed class LoanEventLedgerChanges
{
    public List<LoanFinancialEvent> Added { get; } = [];
    public int NewTransactions { get; set; }
    public int Reversals { get; set; }
    public int Adjustments { get; set; }
    /// <summary>Transactions the CRMS holds that core banking no longer lists.</summary>
    public List<long> MissingFromCoreBanking { get; } = [];
    /// <summary>Transactions the CRMS holds as reversed that core banking now shows as live.</summary>
    public List<long> ReversalWithdrawn { get; } = [];
}

/// <summary>
/// Brings the CRMS's mirror of a loan's transactions up to what core banking holds (CRMS-LR-005
/// SL-R07, SL-R08, SL-IDEM). Idempotent: reading the same transactions twice adds nothing. Never edits
/// an amount: a reversal or a changed split is a new row, and a transaction that disappears or comes
/// back from reversed is reported, not corrected.
/// </summary>
public static class LoanEventLedger
{
    public static LoanEventLedgerChanges Apply(
        Guid facilityId,
        string facilityCurrency,
        IReadOnlyList<LoanFinancialEvent> existing,
        IReadOnlyList<FineractLoanTransaction> transactions,
        Func<FineractLoanTransaction, RepaymentChannel> channelOf,
        DateTime seenAt,
        string? correlationId)
    {
        var changes = new LoanEventLedgerChanges();
        var held = existing.GroupBy(e => e.CbsTransactionId).ToDictionary(g => g.Key, g => g.ToList());
        var reported = new HashSet<long>();

        foreach (var tx in transactions.OrderBy(t => t.Id))
        {
            if (!reported.Add(tx.Id))
                continue; // a transaction listed twice in one answer is still one transaction

            var split = SplitOf(tx);
            if (!held.TryGetValue(tx.Id, out var rows))
            {
                var original = LoanFinancialEvent.FromCoreBanking(
                    facilityId, tx.Id, tx.TypeId, tx.TypeCode, TypeOf(tx.TypeId), split.Amount, split.Principal, split.Interest,
                    split.Fees, split.Penalties, split.Overpayment, tx.OutstandingLoanBalance, tx.CurrencyCode ?? facilityCurrency,
                    tx.Date, tx.SubmittedOn, tx.ExternalId, tx.PaymentTypeName, tx.ReceiptNumber,
                    channelOf(tx), reversed: false, seenAt, correlationId);
                changes.Added.Add(original);
                changes.NewTransactions++;
                // First seen already reversed: the original and its reversal together, so the mirror
                // shows both and the transaction adds up to nothing.
                if (tx.ManuallyReversed)
                {
                    changes.Added.Add(original.AppendReversal(1, split, seenAt, correlationId));
                    changes.Reversals++;
                }
                continue;
            }

            var first = rows.FirstOrDefault(r => r.Revision == 0);
            if (first is null)
                continue;
            var net = Net(rows);
            var nextRevision = rows.Max(r => r.Revision) + 1;

            if (tx.ManuallyReversed && !first.IsReversed)
            {
                changes.Added.Add(first.AppendReversal(nextRevision, net, seenAt, correlationId));
                changes.Reversals++;
            }
            else if (!tx.ManuallyReversed && first.IsReversed)
            {
                changes.ReversalWithdrawn.Add(tx.Id);
            }
            else if (!tx.ManuallyReversed)
            {
                // Core banking replays a loan after a backdated payment or an undo, which can move later
                // repayments' split. The difference is a row of its own.
                var delta = split - net;
                if (!delta.IsZero)
                {
                    changes.Added.Add(first.AppendAdjustment(nextRevision, delta, tx.OutstandingLoanBalance, seenAt, correlationId));
                    changes.Adjustments++;
                }
            }
        }

        foreach (var id in held.Keys.Where(id => !reported.Contains(id)).OrderBy(id => id))
            changes.MissingFromCoreBanking.Add(id);

        return changes;
    }

    /// <summary>The amount and split core banking reports. A disbursement's principal is its amount.</summary>
    public static LoanFinancialEventSplit SplitOf(FineractLoanTransaction tx) =>
        tx.TypeId == FineractLoanTransaction.Disbursement
            ? new LoanFinancialEventSplit(tx.Amount, tx.Amount, 0, 0, 0, 0)
            : new LoanFinancialEventSplit(Round(tx.Amount), Round(tx.PrincipalPortion), Round(tx.InterestPortion),
                Round(tx.FeeChargesPortion), Round(tx.PenaltyChargesPortion), Round(tx.OverpaymentPortion));

    public static LoanFinancialEventSplit Net(IEnumerable<LoanFinancialEvent> rows) =>
        rows.Aggregate(LoanFinancialEventSplit.Zero, (acc, r) => acc + r.Split);

    public static LoanFinancialEventType TypeOf(int cbsTypeId) => cbsTypeId switch
    {
        FineractLoanTransaction.Disbursement => LoanFinancialEventType.Disbursement,
        FineractLoanTransaction.Repayment or FineractLoanTransaction.RepaymentAtDisbursement
            or FineractLoanTransaction.RecoveryRepayment => LoanFinancialEventType.Repayment,
        FineractLoanTransaction.ChargePayment => LoanFinancialEventType.Charge,
        FineractLoanTransaction.WaiveInterest or FineractLoanTransaction.WaiveCharges => LoanFinancialEventType.Waiver,
        FineractLoanTransaction.Accrual or FineractLoanTransaction.IncomePosting => LoanFinancialEventType.Accrual,
        FineractLoanTransaction.WriteOff => LoanFinancialEventType.Writeoff,
        FineractLoanTransaction.Refund or FineractLoanTransaction.RefundForActiveLoan
            or FineractLoanTransaction.CreditBalanceRefund => LoanFinancialEventType.Refund,
        _ => LoanFinancialEventType.Other,
    };

    private static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.ToEven);
}

/// <summary>
/// How money reached a loan, read from what core banking recorded on the transaction (CRMS-LR-010
/// CS-XPROG, CT-14). Grain and cash are always told apart; anything the record does not show is
/// Unknown rather than guessed.
/// </summary>
public static class RepaymentChannelRules
{
    public const string CrmsExternalIdPrefix = "CRMS-";

    public static RepaymentChannel Infer(FineractLoanTransaction tx, long? grainOffsetPaymentTypeId)
    {
        if (!FineractLoanTransaction.IsPaymentType(tx.TypeId))
            return RepaymentChannel.Unknown;
        if (tx.TransferDescription?.Contains("standing instruction", StringComparison.OrdinalIgnoreCase) == true)
            return RepaymentChannel.StandingInstruction;
        if ((grainOffsetPaymentTypeId is { } grain && tx.PaymentTypeId == grain)
            || Mentions(tx.PaymentTypeName, "GMP") || Mentions(tx.PaymentTypeName, "grain"))
            return RepaymentChannel.GrainOffset;
        if (tx.ExternalId?.StartsWith(CrmsExternalIdPrefix, StringComparison.OrdinalIgnoreCase) == true)
            return RepaymentChannel.Api;
        if (tx.PaymentTypeIsCash == true || tx.PaymentTypeId is not null || !string.IsNullOrWhiteSpace(tx.PaymentTypeName))
            return RepaymentChannel.Teller;
        return RepaymentChannel.Unknown;
    }

    /// <summary>A repayment with no channel of its own that matches a successful nightly debit for the
    /// loan on its value date and amount came from that debit.</summary>
    public static bool MatchesStandingInstruction(LoanFinancialEvent ev, IEnumerable<FineractStandingInstructionRun> successfulRuns) =>
        FineractLoanTransaction.IsPaymentType(ev.CbsTypeId)
        && ev.Channel == RepaymentChannel.Unknown
        && successfulRuns.Any(r => r.ExecutionDate == ev.ValueDate && r.Amount == ev.Amount);

    private static bool Mentions(string? text, string word) =>
        text is not null && text.Contains(word, StringComparison.OrdinalIgnoreCase);
}
