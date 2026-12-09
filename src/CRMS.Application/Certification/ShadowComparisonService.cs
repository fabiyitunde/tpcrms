using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Certification;

public record ShadowPostingDto(Guid Id, string FacilityReference, string Programme, string TypeCode, string TransactionType, decimal Amount,
    string Currency, DateOnly ValueDate, string SourceSystem, string SourceTransactionId, string ShadowSwitches, string Environment, DateTime RecordedAt,
    string Status, long? CbsTransactionId, decimal? CbsAmount, decimal? Difference, DateTime? ComparedAt, string? Note)
{
    public static ShadowPostingDto From(ShadowPostingRecord r) => new(r.Id, r.FacilityReference, r.Programme, r.TypeCode, r.TransactionType, r.Amount,
        r.Currency, r.ValueDate, r.SourceSystem, r.SourceTransactionId, r.ShadowSwitches, r.Environment, r.RecordedAt, r.Status.ToString(),
        r.CbsTransactionId, r.CbsAmount, r.Difference, r.ComparedAt, r.ComparisonNote);
}

public sealed record ShadowComparisonCounts(int Compared, int Matched, int Differs, int NotInCoreBanking, int StillPending);

/// <summary>
/// The shadow comparison (CRMS-LR-020 §11 phase 1): reads each loan with a shadow record from core banking, through the same
/// read-back the reconciliation uses, and records whether core banking holds what the CRMS would have posted: a
/// transaction of the same kind, for the same amount, dated from the value date to the end of the window (Matched); one in
/// the window for a different amount (Differs, with the difference); or nothing once the window has closed (Not in core
/// banking). It reads only: nothing is posted and no record is adjusted to hide a difference. The loan balances themselves
/// are compared by the nightly servicing reconciliation, as for every loan.
/// </summary>
public class ShadowComparisonService
{
    /// <summary>How long after its value date a shadow record waits for core banking before it counts as not there.</summary>
    public static readonly int WindowDays = 7;

    private readonly IReleaseCertificationRepository _repo;
    private readonly IFineractDirectService _cbs;
    private readonly ILogger<ShadowComparisonService>? _logger;
    private readonly TimeProvider _clock;

    public ShadowComparisonService(IReleaseCertificationRepository repo, IFineractDirectService cbs, ILogger<ShadowComparisonService>? logger = null,
        TimeProvider? clock = null)
    {
        _repo = repo;
        _cbs = cbs;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ShadowComparisonCounts> RunAsync(int take = 200, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        int compared = 0, matched = 0, differs = 0, missing = 0, pending = 0;
        var loans = new Dictionary<long, IReadOnlyList<FineractLoanTransaction>?>();
        // One core banking transaction answers one shadow record: those already matched, and those taken in this pass.
        var used = new Dictionary<long, HashSet<long>>();
        var work = new List<(ShadowPostingRecord Record, List<FineractLoanTransaction> InWindow, DateOnly Closes)>();
        foreach (var r in await _repo.GetPendingShadowAsync(take, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (r.CbsLoanId is not { } loanId)
            {
                r.Compared(ShadowComparisonStatus.NotInCoreBanking, null, null, "The facility has no core banking loan to compare with.", now);
                missing++; compared++;
                continue;
            }
            if (!loans.TryGetValue(loanId, out var txns))
            {
                var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
                txns = read.IsSuccess ? read.Value.Transactions : null;
                loans[loanId] = txns;
                used[loanId] = (await _repo.GetMatchedShadowTransactionsAsync(loanId, ct)).ToHashSet();
                if (read.IsFailure) _logger?.LogWarning("Shadow comparison: loan {Loan} could not be read: {Error}", loanId, read.Error);
            }
            if (txns is null) { pending++; continue; }
            var closes = r.ValueDate.AddDays(WindowDays);
            var kind = KindsFor(r.TransactionType);
            work.Add((r, txns.Where(t => !t.ManuallyReversed && kind.Contains(t.TypeId) && t.Date >= r.ValueDate && t.Date <= closes).ToList(), closes));
        }

        // Exact matches first, across every record, so a near amount never takes the transaction another record matches exactly.
        var left = new List<(ShadowPostingRecord Record, List<FineractLoanTransaction> InWindow, DateOnly Closes)>();
        foreach (var w in work)
        {
            var taken = used[w.Record.CbsLoanId!.Value];
            var exact = w.InWindow.FirstOrDefault(t => t.Amount == w.Record.Amount && !taken.Contains(t.Id));
            if (exact is null) { left.Add(w); continue; }
            taken.Add(exact.Id);
            w.Record.Compared(ShadowComparisonStatus.Matched, exact.Id, exact.Amount,
                $"Core banking holds transaction {exact.Id} for {exact.Amount:N2} on {exact.Date:yyyy-MM-dd}: what the CRMS would have posted.", now);
            matched++; compared++;
        }
        foreach (var (r, inWindow, closes) in left)
        {
            var taken = used[r.CbsLoanId!.Value];
            var nearest = inWindow.Where(t => !taken.Contains(t.Id)).OrderBy(t => Math.Abs(t.Amount - r.Amount)).FirstOrDefault();
            if (nearest is not null)
            {
                taken.Add(nearest.Id);
                r.Compared(ShadowComparisonStatus.Differs, nearest.Id, nearest.Amount,
                    $"Core banking holds {nearest.Amount:N2} on {nearest.Date:yyyy-MM-dd} (transaction {nearest.Id}); the CRMS would have posted {r.Amount:N2}.", now);
                differs++;
            }
            else if (today > closes)
            {
                r.Compared(ShadowComparisonStatus.NotInCoreBanking, null, null,
                    $"Nothing in core banking from {r.ValueDate:yyyy-MM-dd} to {closes:yyyy-MM-dd} matches what the CRMS would have posted.", now);
                missing++;
            }
            else { pending++; continue; }
            compared++;
        }
        if (compared > 0) await _repo.TrySaveAsync(ct);
        return new ShadowComparisonCounts(compared, matched, differs, missing, pending);
    }

    /// <summary>The core banking transaction types a posting of this kind would have shown up as.</summary>
    public static IReadOnlySet<int> KindsFor(string transactionType) =>
        Enum.TryParse<FinancialTransactionType>(transactionType, out var t)
            ? t switch
            {
                FinancialTransactionType.RefundOrExcess => new HashSet<int> { FineractLoanTransaction.CreditBalanceRefund, FineractLoanTransaction.Refund },
                FinancialTransactionType.Charge => new HashSet<int> { FineractLoanTransaction.ChargePayment },
                FinancialTransactionType.RepaymentReversal => new HashSet<int> { FineractLoanTransaction.Repayment },
                _ => new HashSet<int> { FineractLoanTransaction.Repayment, FineractLoanTransaction.RepaymentAtDisbursement, FineractLoanTransaction.RecoveryRepayment },
            }
            : new HashSet<int> { FineractLoanTransaction.Repayment };

    public async Task<List<ShadowPostingDto>> ListAsync(int take = 300, CancellationToken ct = default) =>
        (await _repo.ListShadowAsync(take, ct)).Select(ShadowPostingDto.From).ToList();
}
