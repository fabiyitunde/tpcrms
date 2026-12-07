using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Posting;

/// <summary>
/// The posting exceptions (CRMS-LR-013 §10), held in the servicing exception register so they have an owner, a
/// two-person resolution, and hold every further posting on the loan through the approval gate. Each is keyed to
/// what it is about (an instruction, or a core banking transaction), so finding it again updates it rather than
/// raising a second, and a later check that finds the thing right clears it. Never a synthetic entry.
/// </summary>
public class PostingExceptions
{
    public const string OperationsOwner = "Loan Operations";
    public const string FinanceOwner = "Financial Control";

    private readonly ILoanServicingRepository _servicing;

    public PostingExceptions(ILoanServicingRepository servicing) => _servicing = servicing;

    public static string InstructionKey(Guid instructionId, ServicingExceptionType type) => $"POST:{instructionId:N}:{type}";
    public static string TransactionKey(long loanId, long txnId, GlEntryKind kind, ServicingExceptionType type) => $"GL:{loanId}:{txnId}:{kind}:{type}";

    public static string OwnerOf(ServicingExceptionType type) => type switch
    {
        ServicingExceptionType.PostingGlEntryMissing or ServicingExceptionType.PostingDuplicateGlJournal
            or ServicingExceptionType.PostingUnbalancedJournal or ServicingExceptionType.PostingInvalidAccountMapping
            or ServicingExceptionType.PostingGlDelayed => FinanceOwner,
        _ => OperationsOwner,
    };

    public async Task<ServicingReconciliationException> RaiseAsync(CreditFacility facility, string subjectKey, ServicingExceptionType type,
        ServicingExceptionSeverity severity, string expected, string actual, string detail, DateTime at, CancellationToken ct)
    {
        var open = (await _servicing.GetExceptionsAsync(facility.Id, ct))
            .FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey == subjectKey && x.ExceptionType == type);
        if (open is not null)
        {
            open.SeenAgain(expected, actual, detail, severity, null, at);
            return open;
        }
        var x = ServicingReconciliationException.Open(facility.Id, facility.FacilityReference, type, severity, expected, actual, detail,
            null, at, OwnerOf(type), subjectKey);
        await _servicing.AddExceptionAsync(x, ct);
        return x;
    }

    /// <summary>Clears the open exceptions whose key starts with <paramref name="keyPrefix"/>, except <paramref name="keep"/>.</summary>
    public async Task ClearAsync(Guid facilityId, string keyPrefix, DateTime at, CancellationToken ct, params ServicingExceptionType[] keep)
    {
        foreach (var x in (await _servicing.GetExceptionsAsync(facilityId, ct))
                     .Where(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey?.StartsWith(keyPrefix, StringComparison.Ordinal) == true
                                 && !keep.Contains(x.ExceptionType)))
            x.Clear(null, at);
    }
}

/// <summary>The outcome of one GL check, for the instruction it belongs to.</summary>
public sealed record GlCheckOutcome(GlReconciliationStatus Status, PostingGlStatus InstructionGlStatus, string JournalReference, string Detail,
    ServicingExceptionType? Raised);

/// <summary>
/// Reads core banking's GL journal for a loan transaction and checks it (CRMS-LR-013 Stage G, §9; ORCH-G, GL-BAL,
/// CBS-012 to CBS-014, CBS-018). Used for every confirmed posting, and by the nightly reconciliation for every
/// transaction the CRMS mirrors, whoever made it, which closes the Wave A gap where the GL was never compared.
/// The CRMS never posts GL: a difference is raised for a person, never evened out.
/// </summary>
public class GlReconciliationService
{
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialPostingRepository _postings;
    private readonly ILoanServicingRepository _servicing;
    private readonly PostingExceptions _exceptions;
    private readonly PostingSettings _settings;
    private readonly TimeProvider _clock;

    public GlReconciliationService(IFineractDirectService cbs, IFinancialPostingRepository postings, ILoanServicingRepository servicing,
        PostingSettings settings, TimeProvider? clock = null)
    {
        _cbs = cbs;
        _postings = postings;
        _servicing = servicing;
        _exceptions = new PostingExceptions(servicing);
        _settings = settings;
        _clock = clock ?? TimeProvider.System;
    }

    public DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Checks one transaction's journal. <paramref name="transactionReversed"/> means the journal should hold the original
    /// lines and their reversal. Exceptions are keyed to the instruction when there is one, else to the transaction.
    /// </summary>
    public async Task<GlCheckOutcome?> CheckAsync(CreditFacility facility, long loanId, long txnId, decimal amount, bool transactionReversed,
        FinancialPostingInstruction? instruction, PostingAccountMapping? mapping, DateTime now, CancellationToken ct)
    {
        var kind = transactionReversed ? GlEntryKind.Reversal : GlEntryKind.Original;
        var gl = await _postings.GetGlAsync(loanId, txnId, kind, ct);
        if (gl is null)
        {
            gl = GlPostingReconciliation.Start(facility.Id, instruction?.Id, loanId, txnId, kind, amount, now);
            await _postings.AddGlAsync(gl, ct);
        }
        if (instruction is not null) gl.LinkInstruction(instruction.Id);

        var entries = await _cbs.GetJournalEntriesForTransactionAsync(loanId, txnId, ct);
        if (entries.IsFailure)
            return null;

        // The mapping's accounts are checked on the posting as made, not on its reversal (which mirrors it).
        var finding = GlJournalCheck.Evaluate(entries.Value, amount, transactionReversed,
            transactionReversed ? null : mapping?.DebitGlAccountId, transactionReversed ? null : mapping?.CreditAccounts);
        var status = gl.Record(finding, now, _settings.GlGrace);

        string Key(ServicingExceptionType t) => instruction is not null
            ? PostingExceptions.InstructionKey(instruction.Id, t)
            : PostingExceptions.TransactionKey(loanId, txnId, kind, t);
        var prefix = instruction is not null ? $"POST:{instruction.Id:N}:" : $"GL:{loanId}:{txnId}:{kind}:";
        var journal = GlJournalCheck.JournalReference(txnId);
        var expected = $"{finding.ExpectedDebit:N2} debit = {finding.ExpectedCredit:N2} credit ({journal})";
        var actual = $"{finding.ActualDebit:N2} debit, {finding.ActualCredit:N2} credit in {finding.EntryCount} lines";

        ServicingExceptionType? raised = status switch
        {
            GlReconciliationStatus.Missing => now - gl.FirstCheckedAt >= _settings.GlMissingAfter
                ? ServicingExceptionType.PostingGlEntryMissing
                : ServicingExceptionType.PostingGlDelayed,
            GlReconciliationStatus.Unbalanced => ServicingExceptionType.PostingUnbalancedJournal,
            GlReconciliationStatus.Duplicate => ServicingExceptionType.PostingDuplicateGlJournal,
            GlReconciliationStatus.AmountMismatch => transactionReversed ? ServicingExceptionType.PostingReversalMismatch : ServicingExceptionType.PostingAmountMismatch,
            GlReconciliationStatus.AccountMismatch => ServicingExceptionType.PostingInvalidAccountMapping,
            _ => null,
        };

        var glTypes = new[]
        {
            ServicingExceptionType.PostingGlEntryMissing, ServicingExceptionType.PostingGlDelayed, ServicingExceptionType.PostingUnbalancedJournal,
            ServicingExceptionType.PostingDuplicateGlJournal, ServicingExceptionType.PostingInvalidAccountMapping,
        };
        if (raised is { } type)
        {
            var severity = type is ServicingExceptionType.PostingGlDelayed ? ServicingExceptionSeverity.Medium : ServicingExceptionSeverity.High;
            await _exceptions.RaiseAsync(facility, Key(type), type, severity, expected, actual,
                $"GL journal {journal} for core banking transaction {txnId} on loan {loanId}: {finding.Detail}", now, ct);
            // A delayed journal that has become missing is one exception, not two.
            if (type == ServicingExceptionType.PostingGlEntryMissing)
                await ClearTypesAsync(facility.Id, prefix, now, ct, ServicingExceptionType.PostingGlDelayed);
        }
        else if (status == GlReconciliationStatus.Matched)
        {
            await ClearTypesAsync(facility.Id, prefix, now, ct, glTypes);
        }

        var instructionStatus = status switch
        {
            GlReconciliationStatus.Matched => PostingGlStatus.Confirmed,
            GlReconciliationStatus.Pending => PostingGlStatus.Pending,
            GlReconciliationStatus.Missing when raised == ServicingExceptionType.PostingGlDelayed => PostingGlStatus.Pending,
            _ => PostingGlStatus.Hold,
        };
        return new GlCheckOutcome(status, instructionStatus, journal, finding.Detail, raised);
    }

    private async Task ClearTypesAsync(Guid facilityId, string prefix, DateTime at, CancellationToken ct, params ServicingExceptionType[] types)
    {
        foreach (var x in (await _servicing.GetExceptionsAsync(facilityId, ct))
                     .Where(x => x.Status == ServicingExceptionStatus.Open && types.Contains(x.ExceptionType)
                                 && x.SubjectKey?.StartsWith(prefix, StringComparison.Ordinal) == true))
            x.Clear(null, at);
    }

    /// <summary>
    /// The nightly GL comparison of every transaction the CRMS mirrors for the facility (GlReconciliationEnabled): a
    /// transaction already matched is not read again; a reversed one is checked for its reversal too.
    /// </summary>
    public async Task<int> CheckMirroredAsync(CreditFacility facility, DateTime now, CancellationToken ct)
    {
        if (facility.CbsLoanId is not { } loanId)
            return 0;
        var matched = (await _postings.GetGlForFacilityAsync(facility.Id, ct))
            .Where(g => g.IsMatched).Select(g => (g.CbsTransactionId, g.Kind)).ToHashSet();
        var instructions = (await _postings.GetForFacilityAsync(facility.Id, ct))
            .Where(i => i.ExternalTransactionReference is not null && i.TransactionType != FinancialTransactionType.Charge)
            .GroupBy(i => i.ExternalTransactionReference!).ToDictionary(g => g.Key, g => g.First());
        var differences = 0;
        foreach (var ev in (await _servicing.GetEventsAsync(facility.Id, ct)).Where(e => e.Revision == 0 && e.Amount > 0))
        {
            ct.ThrowIfCancellationRequested();
            instructions.TryGetValue(ev.CbsTransactionId.ToString(), out var instruction);
            if (!matched.Contains((ev.CbsTransactionId, GlEntryKind.Original)) && !ev.IsReversed)
            {
                var o = await CheckAsync(facility, loanId, ev.CbsTransactionId, ev.Amount, false, instruction, null, now, ct);
                if (o?.Raised is not null && o.Raised != ServicingExceptionType.PostingGlDelayed) differences++;
            }
            if (ev.IsReversed && !matched.Contains((ev.CbsTransactionId, GlEntryKind.Reversal)))
            {
                var o = await CheckAsync(facility, loanId, ev.CbsTransactionId, ev.Amount, true, null, null, now, ct);
                if (o?.Raised is not null && o.Raised != ServicingExceptionType.PostingGlDelayed) differences++;
            }
        }
        return differences;
    }
}
