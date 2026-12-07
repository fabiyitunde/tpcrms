using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;

namespace CRMS.Domain.Aggregates.Posting;

/// <summary>What the GL check of one core banking transaction found, before it is recorded.</summary>
public sealed record GlJournalFinding(
    GlReconciliationStatus Status,
    decimal ExpectedDebit,
    decimal ExpectedCredit,
    decimal ActualDebit,
    decimal ActualCredit,
    int EntryCount,
    string Detail);

/// <summary>
/// The GL check (CRMS-LR-013 §8, GL-BAL): core banking's accounting rules write the journal for a loan transaction
/// under "L{transaction id}"; the CRMS never posts GL, it reads the journal and checks it.
/// <list type="bullet">
/// <item>Debits equal credits, or it is unbalanced.</item>
/// <item>A live transaction: debits equal its amount. Twice (or more) its amount is a duplicated journal.</item>
/// <item>A reversed transaction: its original lines and their mirror image, so debits are twice its amount and every
/// account nets to nothing. Only the original lines means the reversal is not journalled yet.</item>
/// <item>Where the approved account mapping names accounts, the debit and credit lines hit only those.</item>
/// </list>
/// Read from the totals, not from core banking's "reversed" flag on a line, which differs between versions.
/// </summary>
public static class GlJournalCheck
{
    public static string JournalReference(long cbsTransactionId) => $"L{cbsTransactionId}";

    public static GlJournalFinding Evaluate(IReadOnlyList<FineractJournalEntry> entries, decimal amount, bool transactionReversed,
        long? debitAccountId = null, IReadOnlyCollection<long>? creditAccountIds = null)
    {
        var debit = entries.Where(IsDebit).Sum(e => e.Amount);
        var credit = entries.Where(e => !IsDebit(e)).Sum(e => e.Amount);
        var expected = transactionReversed ? amount * 2 : amount;
        GlJournalFinding F(GlReconciliationStatus s, string detail) => new(s, expected, expected, debit, credit, entries.Count, detail);

        if (entries.Count == 0)
            return F(GlReconciliationStatus.Missing, "Core banking has written no journal for the transaction yet.");
        if (debit != credit)
            return F(GlReconciliationStatus.Unbalanced, $"Debits {debit:N2} and credits {credit:N2} do not balance.");

        if (transactionReversed)
        {
            if (debit == amount)
                return F(GlReconciliationStatus.Missing, "The original journal is there; the reversal's is not yet.");
            var unnetted = entries.GroupBy(e => e.GlAccountId)
                .Where(g => g.Where(IsDebit).Sum(e => e.Amount) != g.Where(e => !IsDebit(e)).Sum(e => e.Amount))
                .Select(g => g.Key).ToList();
            if (debit != expected || unnetted.Count > 0)
                return F(GlReconciliationStatus.AmountMismatch,
                    $"The reversal does not undo the original: debits {debit:N2} against {expected:N2}" +
                    (unnetted.Count > 0 ? $", accounts {string.Join(", ", unnetted)} do not net to nothing." : "."));
            return F(GlReconciliationStatus.Matched, $"Original and reversal journalled: {amount:N2} each way.");
        }

        if (debit != amount)
        {
            if (amount > 0 && debit % amount == 0 && debit / amount >= 2)
                return F(GlReconciliationStatus.Duplicate, $"The journal holds the transaction {debit / amount:0} times ({debit:N2} against {amount:N2}).");
            return F(GlReconciliationStatus.AmountMismatch, $"The journal is for {debit:N2}; the transaction is for {amount:N2}.");
        }

        var wrong = new List<string>();
        if (debitAccountId is { } d)
            wrong.AddRange(entries.Where(IsDebit).Where(e => e.GlAccountId != d).Select(e => $"debit to {Name(e)}"));
        if (creditAccountIds is { Count: > 0 })
            wrong.AddRange(entries.Where(e => !IsDebit(e)).Where(e => !creditAccountIds.Contains(e.GlAccountId)).Select(e => $"credit to {Name(e)}"));
        if (wrong.Count > 0)
            return F(GlReconciliationStatus.AccountMismatch, "Lines outside the approved account mapping: " + string.Join("; ", wrong) + ".");

        return F(GlReconciliationStatus.Matched, $"Balanced journal of {amount:N2}.");
    }

    public static bool IsDebit(FineractJournalEntry e) => string.Equals(e.EntryType, "DEBIT", StringComparison.OrdinalIgnoreCase);

    private static string Name(FineractJournalEntry e) => e.GlAccountCode is { Length: > 0 } code ? $"{code} {e.GlAccountName}".Trim() : $"account {e.GlAccountId}";
}

/// <summary>
/// The GL check of one core banking loan transaction (CRMS-LR-013 §13 GLPostingReconciliation): the journal
/// reference, what was expected and what core banking's journal holds. One row per loan, transaction and kind
/// (original or reversal), whether the transaction came through the orchestrator or was only mirrored (a nightly
/// debit, a teller posting): the nightly run checks both. Updated as later reads find more.
/// </summary>
public class GlPostingReconciliation : AggregateRoot
{
    public Guid FacilityId { get; private set; }
    public Guid? InstructionId { get; private set; }
    public long CbsLoanId { get; private set; }
    public long CbsTransactionId { get; private set; }
    public GlEntryKind Kind { get; private set; }
    public string GlJournalReference { get; private set; } = string.Empty;
    public decimal ExpectedAmount { get; private set; }
    public decimal ExpectedDebit { get; private set; }
    public decimal ExpectedCredit { get; private set; }
    public decimal ActualDebit { get; private set; }
    public decimal ActualCredit { get; private set; }
    public int EntryCount { get; private set; }
    public GlReconciliationStatus Status { get; private set; }
    public string? Detail { get; private set; }
    public DateTime FirstCheckedAt { get; private set; }
    public DateTime LastCheckedAt { get; private set; }
    public DateTime? ReconciledAt { get; private set; }
    public int CheckCount { get; private set; }
    public int Version { get; private set; }

    private GlPostingReconciliation() { }

    public static GlPostingReconciliation Start(Guid facilityId, Guid? instructionId, long cbsLoanId, long cbsTransactionId, GlEntryKind kind,
        decimal expectedAmount, DateTime at) => new()
    {
        FacilityId = facilityId,
        InstructionId = instructionId,
        CbsLoanId = cbsLoanId,
        CbsTransactionId = cbsTransactionId,
        Kind = kind,
        GlJournalReference = GlJournalCheck.JournalReference(cbsTransactionId),
        ExpectedAmount = expectedAmount,
        Status = GlReconciliationStatus.Pending,
        FirstCheckedAt = at,
        LastCheckedAt = at,
        Version = 1,
    };

    public bool IsMatched => Status == GlReconciliationStatus.Matched;

    public void LinkInstruction(Guid instructionId)
    {
        if (InstructionId is null)
        {
            InstructionId = instructionId;
            Version++;
        }
    }

    /// <summary>
    /// Records a check. A missing journal is Pending inside <paramref name="grace"/> of the first check (CBS-018: pending,
    /// not reconciled) and Missing after it.
    /// </summary>
    public GlReconciliationStatus Record(GlJournalFinding finding, DateTime at, TimeSpan grace)
    {
        var status = finding.Status == GlReconciliationStatus.Missing && at - FirstCheckedAt < grace
            ? GlReconciliationStatus.Pending
            : finding.Status;
        Status = status;
        ExpectedDebit = finding.ExpectedDebit;
        ExpectedCredit = finding.ExpectedCredit;
        ActualDebit = finding.ActualDebit;
        ActualCredit = finding.ActualCredit;
        EntryCount = finding.EntryCount;
        Detail = finding.Detail.Length <= 1000 ? finding.Detail : finding.Detail[..1000];
        LastCheckedAt = at;
        CheckCount++;
        if (status == GlReconciliationStatus.Matched) ReconciledAt ??= at;
        Version++;
        return status;
    }
}
