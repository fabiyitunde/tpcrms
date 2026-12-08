using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect;

namespace CRMS.Infrastructure.Tests.Posting;

/// <summary>
/// The CRMS's real core banking client over the simulator, with the posting calls scriptable: a request lost before
/// it reaches core banking, a success answered for something core banking never made, a posting core banking makes
/// for a different amount, or a read-back that is down.
/// </summary>
internal sealed class ScriptedCoreBanking(FineractDirectService inner) : IFineractDirectService
{
    public Func<FineractLoanTransactionRequest, Task<FineractWriteResult>>? OnPost { get; set; }
    public bool ReadsDown { get; set; }
    public int Posts { get; private set; }

    public Task<FineractWriteResult> PostLoanTransactionAsync(FineractLoanTransactionRequest request, CancellationToken ct = default)
    {
        Posts++;
        return OnPost is { } script ? script(request) : inner.PostLoanTransactionAsync(request, ct);
    }

    public Task<FineractWriteResult> UndoLoanTransactionAsync(long loanId, long transactionId, DateOnly transactionDate, string? note, CancellationToken ct = default) =>
        inner.UndoLoanTransactionAsync(loanId, transactionId, transactionDate, note, ct);
    public Task<FineractWriteResult> AdjustLoanTransactionAsync(FineractAdjustRequest request, CancellationToken ct = default) => inner.AdjustLoanTransactionAsync(request, ct);
    public Task<FineractWriteResult> AddLoanChargeAsync(FineractLoanChargeRequest request, CancellationToken ct = default) => inner.AddLoanChargeAsync(request, ct);
    public Task<Result<IReadOnlyList<FineractLoanCharge>>> GetLoanChargesAsync(long loanId, CancellationToken ct = default) => inner.GetLoanChargesAsync(loanId, ct);

    /// <summary>Runs once a read has been answered, before the caller sees it: something that happens in between.</summary>
    public Func<Task>? AfterRead { get; set; }

    public async Task<Result<FineractLoanWithTransactions>> GetLoanWithTransactionsAsync(long loanId, CancellationToken ct = default)
    {
        if (ReadsDown) return Result.Failure<FineractLoanWithTransactions>("Core banking did not answer in time.");
        var read = await inner.GetLoanWithTransactionsAsync(loanId, ct);
        if (AfterRead is { } then) await then();
        return read;
    }
    public Task<Result<IReadOnlyList<FineractJournalEntry>>> GetJournalEntriesForTransactionAsync(long loanId, long transactionId, CancellationToken ct = default) =>
        inner.GetJournalEntriesForTransactionAsync(loanId, transactionId, ct);
    public Task<Result<IReadOnlyList<FineractStandingInstructionRun>>> GetStandingInstructionHistoryAsync(StandingInstructionHistoryQuery q, CancellationToken ct = default) =>
        inner.GetStandingInstructionHistoryAsync(q, ct);

    public Task<Result<ProposedRepaymentSchedule>> CalculateRepaymentScheduleAsync(ScheduleCalculationRequest r, CancellationToken ct = default) => inner.CalculateRepaymentScheduleAsync(r, ct);
    public Task<Result<ClientAccountSummary>> GetClientAccountsAsync(long clientId, CancellationToken ct = default) => inner.GetClientAccountsAsync(clientId, ct);
    public Task<Result<FineractLoanDetail>> GetLoanDetailAsync(long loanId, CancellationToken ct = default) => inner.GetLoanDetailAsync(loanId, ct);
    public Task<Result<CustomerExposure>> GetCustomerExposureAsync(long c, string a, string n, CancellationToken ct = default) => inner.GetCustomerExposureAsync(c, a, n, ct);
    public Task<Result<IReadOnlyList<FineractLoanProduct>>> GetLoanProductsAsync(bool activeOnly = true, CancellationToken ct = default) => inner.GetLoanProductsAsync(activeOnly, ct);
    public Task<Result<FineractClientInfo>> GetClientByIdAsync(long clientId, CancellationToken ct = default) => inner.GetClientByIdAsync(clientId, ct);
    public Task<Result<FineractBookingResult>> BookApprovedLoanAsync(FineractLoanBookingRequest r, CancellationToken ct = default) => inner.BookApprovedLoanAsync(r, ct);
    public Task<Result<NampBoaAccountInfo>> GetNampBoaAccountAsync(string a, CancellationToken ct = default) => inner.GetNampBoaAccountAsync(a, ct);
    public Task<Result<IReadOnlyList<FineractClientMatch>>> FindClientsAsync(FineractClientSearch s, bool includeAccounts = true, CancellationToken ct = default) => inner.FindClientsAsync(s, includeAccounts, ct);

    public static FineractWriteResult Lost(FineractLoanTransactionRequest r) =>
        new(FineractWriteOutcome.Unknown, null, null, "{}", null, "Core banking did not answer (TaskCanceledException).", DateTime.UtcNow, DateTime.UtcNow, r.Command);

    public static FineractWriteResult SaidCommitted(FineractLoanTransactionRequest r) =>
        new(FineractWriteOutcome.Committed, 999_999, 200, "{}", "{\"resourceId\":999999}", null, DateTime.UtcNow, DateTime.UtcNow, r.Command);
}
