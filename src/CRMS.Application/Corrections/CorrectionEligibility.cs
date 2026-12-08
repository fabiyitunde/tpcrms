using CRMS.Application.Approvals;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Corrections;

/// <summary>
/// Who may do what with corrections (CRMS-LR-014 §17, PERM-COR). Read from the database at the moment of the action. A system
/// administrator role gives nothing here: no Super Administrator bypass. Approving a cancellation, reversal or correction is
/// the LR-012 approval of its request, by the stages the matrix names, never the requester.
/// </summary>
public static class CorrectionPermissions
{
    public static readonly string[] View =
    [
        Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.InternalControlMaker, Roles.InternalControlChecker,
        Roles.GMFinance, Roles.RiskManager, Roles.Auditor, Roles.DisbursementOfficer,
    ];
    public static readonly string[] RequestCancellation = [Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.GMFinance, Roles.DisbursementOfficer];
    public static readonly string[] RequestReversal = [Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.GMFinance, Roles.DisbursementOfficer];
    public static readonly string[] RequestCorrection = [Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.GMFinance];
    public static readonly string[] ViewAudit = [.. View];

    public static bool Has(IEnumerable<string> roles, string[] allowed) => roles.Any(r => allowed.Contains(r, StringComparer.Ordinal));
}

/// <summary>What a reversal request names: the facility, and the original as a CRMS posting or a core banking transaction.</summary>
public sealed record ReversalQuery(
    Guid FacilityId,
    Guid? OriginalInstructionId,
    long? CbsTransactionId,
    decimal? RequestedAmount = null,
    string? BorrowerId = null,
    string? Programme = null);

/// <summary>
/// Reversal eligibility (CRMS-LR-014 §6 Stage B, §7): whether the original exists, is confirmed by core banking, belongs to this
/// loan and borrower (read back from core banking now), is held in the CRMS's record, and how much of it can still be reversed.
/// A = O - R - P: O the original confirmed amount, R the reversals of it core banking confirmed, P those still pending.
/// </summary>
public sealed record ReversalEligibility(
    bool Eligible,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Notes,
    CorrectionClassification Classification,
    Guid FacilityId,
    string FacilityReference,
    string Programme,
    string? BorrowerId,
    string Currency,
    long? CbsLoanId,
    long? RootCbsTransactionId,
    long? TargetCbsTransactionId,
    decimal TargetAmount,
    Guid? OriginalInstructionId,
    Guid? TargetInstructionId,
    string OriginalTransactionType,
    string OriginalReference,
    decimal OriginalAmount,
    decimal ConfirmedReversed,
    decimal PendingReversed,
    decimal Available,
    int Revision,
    decimal? RequestedAmount,
    decimal? ReplacementAmount,
    bool IsGrain,
    bool FacilitySettled,
    string? PendingCorrectionReference)
{
    public static ReversalEligibility Refused(Guid facilityId, string problem, CorrectionClassification classification = CorrectionClassification.ConfirmedReversal) =>
        new(false, [problem], [], classification, facilityId, "", "", null, "NGN", null, null, null, 0, null, null, "", "", 0, 0, 0, 0, 0, null, null,
            false, false, null);
}

public class ReversalEligibilityService
{
    private readonly IFinancialPostingRepository _postings;
    private readonly IFinancialCorrectionRepository _corrections;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialSwitches _switches;

    public ReversalEligibilityService(IFinancialPostingRepository postings, IFinancialCorrectionRepository corrections, ICreditFacilityRepository facilities,
        ILoanServicingRepository servicing, IFineractDirectService cbs, IFinancialSwitches switches)
    {
        _postings = postings;
        _corrections = corrections;
        _facilities = facilities;
        _servicing = servicing;
        _cbs = cbs;
        _switches = switches;
    }

    /// <summary>The transaction types a reversal undoes: repayments the borrower made, in any channel.</summary>
    public static bool IsReversibleType(FinancialTransactionType t) => t is FinancialTransactionType.CashRepayment or FinancialTransactionType.GrainOffset
        or FinancialTransactionType.MixedRepayment or FinancialTransactionType.FinalSettlement;

    public async Task<ReversalEligibility> CheckAsync(ReversalQuery q, CancellationToken ct = default)
    {
        var facility = await _facilities.GetByIdAsync(q.FacilityId, ct);
        if (facility is null) return ReversalEligibility.Refused(q.FacilityId, "There is no facility with that id.");
        var programme = ApprovalProgrammes.Of(facility);
        var problems = new List<string>();
        var notes = new List<string>();

        // REV-025: programmes are kept apart.
        if (!string.IsNullOrWhiteSpace(q.Programme) && !SwitchProgrammes.Covers(q.Programme.Trim(), programme))
            return ReversalEligibility.Refused(facility.Id, $"Facility {facility.FacilityReference} belongs to {programme}, not {q.Programme}; a correction never crosses programmes.");
        if (facility.CbsLoanId is not { } loanId)
            return ReversalEligibility.Refused(facility.Id, $"Facility {facility.FacilityReference} has no core banking loan.");
        // REV-019: the legal borrower.
        if (!string.IsNullOrWhiteSpace(q.BorrowerId) && !string.Equals(q.BorrowerId.Trim(), facility.BorrowerPartyId, StringComparison.OrdinalIgnoreCase))
            return ReversalEligibility.Refused(facility.Id, $"The request names borrower {q.BorrowerId}, but {facility.FacilityReference}'s legal borrower is {facility.BorrowerPartyId ?? "unnamed"}.");

        // The original: a CRMS posting, or a transaction core banking made itself that the CRMS mirrors.
        FinancialPostingInstruction? original = null;
        long? namedTxn = q.CbsTransactionId;
        if (q.OriginalInstructionId is { } oid)
        {
            original = await _postings.GetAsync(oid, ct);
            if (original is null) return ReversalEligibility.Refused(facility.Id, "There is no posting with that id.");
            // REV-020: the posting must be on this facility.
            if (original.FacilityId != facility.Id)
                return ReversalEligibility.Refused(facility.Id, $"Posting {original.Reference} is on {original.FacilityReference}, not {facility.FacilityReference}.");
            if (original.BorrowerId is { } ob && !string.Equals(ob, facility.BorrowerPartyId, StringComparison.OrdinalIgnoreCase))
                return ReversalEligibility.Refused(facility.Id, $"Posting {original.Reference} names borrower {ob}, not the facility's.");
            switch (original.Status)
            {
                case PostingStatus.Draft or PostingStatus.Approved or PostingStatus.Queued:
                    return ReversalEligibility.Refused(facility.Id, $"Posting {original.Reference} has not been sent to core banking: it is cancelled, not reversed (RC-001).",
                        CorrectionClassification.UnpostedCancellation);
                case PostingStatus.Sending or PostingStatus.Sent or PostingStatus.Unknown:
                    return ReversalEligibility.Refused(facility.Id, $"Posting {original.Reference} is {original.Status}: its outcome is not known yet. It is read back, or two people " +
                        "resolve it, before anything else is done (RC-002).", CorrectionClassification.SubmittedUnconfirmed);
                case PostingStatus.Rejected or PostingStatus.Failed:
                    return ReversalEligibility.Refused(facility.Id, $"Posting {original.Reference} never reached the loan ({original.Status}); there is nothing to reverse.");
            }
            if (!IsReversibleType(original.TransactionType))
                return ReversalEligibility.Refused(facility.Id,
                    $"Posting {original.Reference} is {original.Rule.Code} {original.Rule.Label}; only a repayment is reversed. Interest and charges are corrected by an adjustment.");
            if (!long.TryParse(original.ExternalTransactionReference, out var cbsRef))
                return ReversalEligibility.Refused(facility.Id, $"Posting {original.Reference} has no core banking reference yet.");
            if (namedTxn is { } n && n != cbsRef && original.StandingCbsTransactionId != n)
                return ReversalEligibility.Refused(facility.Id, $"Posting {original.Reference} is core banking transaction {cbsRef}, not {n}.");
            namedTxn ??= cbsRef;
        }
        if (namedTxn is not { } txn)
            return ReversalEligibility.Refused(facility.Id, "Name the posting or the core banking transaction to reverse (REV-004).");

        // The chain: a transaction a previous partial reversal left on the loan counts against the original it replaced.
        var events = await _servicing.GetEventsAsync(facility.Id, ct);
        var all = await _corrections.GetForFacilityAsync(facility.Id, ct);
        var rootTxn = all.FirstOrDefault(c => c.ReplacementCbsTransactionId == txn)?.RootCbsTransactionId ?? txn;
        var chain = all.Where(c => c.Kind == CorrectionKind.Reversal && c.CbsLoanId == loanId && c.RootCbsTransactionId == rootTxn).ToList();

        // The CRMS reverses only what it holds for this facility (BELONGS): the root and the target must be in its record.
        var rootEvent = events.FirstOrDefault(e => e.CbsTransactionId == rootTxn && e.Revision == 0);
        if (rootEvent is null)
            return ReversalEligibility.Refused(facility.Id,
                $"Transaction {rootTxn} is not in the CRMS's record of {facility.FacilityReference}; the CRMS never reverses a transaction it does not hold. Refresh the loan from core banking first.");
        original ??= (await _postings.GetForFacilityAsync(facility.Id, ct))
            .FirstOrDefault(i => i.ExternalTransactionReference == rootTxn.ToString() && i.TransactionType != FinancialTransactionType.RepaymentReversal);
        if (original is not null && !IsReversibleType(original.TransactionType))
            return ReversalEligibility.Refused(facility.Id, $"Transaction {rootTxn} is {original.Rule.Code} {original.Rule.Label}; only a repayment is reversed.");

        var confirmed = chain.Where(c => c.IsConfirmedReversal).ToList();
        var pending = chain.Where(c => c.IsPendingReversal).ToList();
        var O = chain.FirstOrDefault()?.OriginalAmount ?? rootEvent.Amount;
        var R = confirmed.Sum(c => c.RequestedAmount);
        var P = pending.Sum(c => c.RequestedAmount);
        var A = FinancialCorrectionRequest.Reversible(O, R, P);
        var revision = confirmed.Count;
        var target = confirmed.OrderBy(c => c.Revision).LastOrDefault()?.ReplacementCbsTransactionId ?? rootTxn;
        // The instruction a reversal names is always the root repayment the chain started from, never an earlier reversal of it: a
        // confirmed partial reversal moves what stands on the root (what is left, and the transaction that carries it), and a reversal
        // instruction is never itself marked reversed.
        var targetInstruction = original?.Id;
        if (revision > 0 && confirmed.OrderBy(c => c.Revision).Last().ReplacementCbsTransactionId is null)
            problems.Add($"Transaction {rootTxn} was already reversed in full ({confirmed.Last().Reference}); nothing of it is left to reverse.");
        if (txn != target && txn != rootTxn)
            problems.Add($"Transaction {txn} is no longer the one on the loan for this repayment; {target} is.");
        if (pending.Count > 0)
            problems.Add($"Reversal {pending[0].Reference} of it is still pending ({pending[0].Status}); a second is not raised until it is settled (REV-005).");

        // Reversals made outside the correction register (the grain and cash routes) count too: core banking holds only one.
        if (await _postings.FindReversalOfAsync(loanId, target, ct) is { } prior && prior.Status is not (PostingStatus.Rejected or PostingStatus.Failed)
            && chain.All(c => c.PostingInstructionId != prior.Id))
            problems.Add($"Transaction {target} already has reversal {prior.Reference} ({prior.Status}); it is never reversed twice.");

        // Stage B against core banking now (BELONGS, REV-019, REV-020): the loan, its client, the transaction on it and not reversed.
        decimal targetAmount = 0;
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
            problems.Add($"Core banking could not be read to check the transaction belongs to the loan: {read.Error}");
        else
        {
            var loan = read.Value;
            if (loan.Loan.Id != loanId)
                problems.Add($"Core banking answered for loan {loan.Loan.Id}, not {loanId}.");
            if (facility.CbsClientId is { } client && loan.ClientId is { } cbsClient && client != cbsClient)
                problems.Add($"Core banking holds the loan for client {cbsClient}, not the facility's borrower (client {client}).");
            var t = loan.Transactions.FirstOrDefault(x => x.Id == target);
            if (t is null)
                problems.Add($"Transaction {target} is not on loan {loanId} in core banking; nothing is reversed.");
            else
            {
                targetAmount = t.Amount;
                if (t.ManuallyReversed)
                    problems.Add($"Core banking already shows transaction {target} reversed.");
                if (!FineractLoanTransaction.IsPaymentType(t.TypeId))
                    problems.Add($"Transaction {target} is a {t.TypeValue ?? t.TypeId.ToString()}, not a repayment.");
                if (t.Amount != O - R && !t.ManuallyReversed)
                    problems.Add($"Core banking holds {t.Amount:N2} on transaction {target}, but the CRMS's record of the original ({O:N2}) less what was " +
                                 $"reversed ({R:N2}) is {O - R:N2}. Raise it in the exception register; nothing is reversed while they disagree.");
            }
            if (!string.IsNullOrWhiteSpace(loan.CurrencyCode) && !string.Equals(loan.CurrencyCode, facility.Currency, StringComparison.OrdinalIgnoreCase))
                problems.Add($"Core banking holds the loan in {loan.CurrencyCode}, the facility is in {facility.Currency}.");
        }

        var isGrain = original is not null && (original.TransactionType == FinancialTransactionType.GrainOffset || original.Component == PostingComponent.Grain)
                      || rootEvent.Channel == RepaymentChannel.GrainOffset;
        decimal? replacement = null;
        if (q.RequestedAmount is { } asked)
        {
            if (asked <= 0 || decimal.Round(asked, 2) != asked)
                problems.Add("A reversal's amount is more than zero, with at most two decimal places.");
            // REV-005, REV-006, REV-012: never more than is still reversible.
            else if (asked > A)
                problems.Add($"Only {Math.Max(0, A):N2} of the original {O:N2} can still be reversed ({R:N2} reversed, {P:N2} pending); {asked:N2} was asked.");
            else if (asked < O - R)
            {
                replacement = O - R - asked;
                // RC-004 policy (default until BOA decides): grain is reversed whole, as its tonnes cannot be split.
                if (isGrain)
                    problems.Add("A grain offset is reversed whole: its tonnes cannot be split between a reversal and what stays. Reverse all of it.");
            }
        }

        if (isGrain) notes.Add("The grain's tonnes stay held after the reversal; they are given back only by a separate two-person release (REV-011).");
        if (facility.Status == CreditFacilityStatus.Settled)
            notes.Add($"{facility.FacilityReference} is recorded as settled; once core banking confirms the reversal it is reopened (REV-029).");
        if (original?.TransactionType == FinancialTransactionType.MixedRepayment)
            notes.Add($"Only this {original.Component} component of mixed repayment {original.GroupReference} is reversed; the other stays as it is.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.FinancialReversalEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            problems.Add("Financial reversals are switched off for this programme.");

        var classification = q.RequestedAmount is { } a2 && a2 < O - R ? CorrectionClassification.PartialReversal : CorrectionClassification.ConfirmedReversal;
        return new ReversalEligibility(problems.Count == 0, problems, notes, classification, facility.Id, facility.FacilityReference, programme,
            facility.BorrowerPartyId, facility.Currency, loanId, rootTxn, target, targetAmount, original?.Id, targetInstruction,
            original is null ? $"CBS {rootEvent.CbsTypeCode ?? rootEvent.EventType.ToString()}" : original.Rule.Code,
            original?.Reference ?? $"CBS {rootTxn}", O, R, P, A, revision, q.RequestedAmount, replacement, isGrain,
            facility.Status == CreditFacilityStatus.Settled, pending.FirstOrDefault()?.Reference);
    }
}

/// <summary>Cancellation eligibility (CRMS-LR-014 §5 Stage B): whether the instruction or approval is genuinely unposted.</summary>
public sealed record CancellationEligibility(
    bool Eligible,
    IReadOnlyList<string> Problems,
    CorrectionClassification Classification,
    Guid FacilityId,
    string FacilityReference,
    string Programme,
    string Currency,
    decimal Amount,
    Guid? InstructionId,
    Guid? ApprovalRequestId,
    string OriginalTransactionType,
    string OriginalReference,
    string CurrentStatus,
    string? PendingCorrectionReference);

public class CancellationEligibilityService
{
    private readonly IFinancialPostingRepository _postings;
    private readonly IApprovalRepository _approvals;
    private readonly IFinancialCorrectionRepository _corrections;
    private readonly ICreditFacilityRepository _facilities;

    public CancellationEligibilityService(IFinancialPostingRepository postings, IApprovalRepository approvals, IFinancialCorrectionRepository corrections,
        ICreditFacilityRepository facilities)
    {
        _postings = postings;
        _approvals = approvals;
        _corrections = corrections;
        _facilities = facilities;
    }

    public async Task<CancellationEligibility> CheckAsync(Guid? instructionId, Guid? approvalRequestId, CancellationToken ct = default)
    {
        FinancialPostingInstruction? i = null;
        ApprovalRequest? a = null;
        if (instructionId is { } iid) i = await _postings.GetAsync(iid, ct);
        else if (approvalRequestId is { } aid)
        {
            a = await _approvals.GetRequestAsync(aid, ct);
            // An approval already used by a posting is cancelled at the posting.
            if (a is not null && await _postings.FindByApprovalAsync(a.Id, ct) is { } used) i = used;
        }
        if (i is null && a is null)
            return Refused("Name the posting or the approval to cancel.");

        var facilityId = i?.FacilityId ?? a!.FacilityId;
        var facility = await _facilities.GetByIdAsync(facilityId, ct);
        var reference = i?.Reference ?? a!.Reference;
        var type = i is not null ? i.Rule.Code : ApprovalRoles.Label(a!.ActionType);
        var status = i?.Status.ToString() ?? a!.Status.ToString();
        var problems = new List<string>();
        var classification = CorrectionClassification.UnpostedCancellation;

        if (i is not null)
        {
            switch (i.Status)
            {
                case PostingStatus.Draft or PostingStatus.Approved or PostingStatus.Queued:
                    break;
                case PostingStatus.Sending or PostingStatus.Sent or PostingStatus.Unknown:
                    // RC-002: never cancelled as though it were unposted; it stays held until its outcome is known.
                    classification = CorrectionClassification.SubmittedUnconfirmed;
                    problems.Add($"Posting {i.Reference} was sent to core banking and its outcome is {(i.Status == PostingStatus.Unknown ? "unknown" : "not confirmed yet")}. " +
                                 "It is not cancelled: it stays on hold until core banking's answer is established (read it back, or two people resolve the unknown outcome).");
                    break;
                case PostingStatus.Confirmed or PostingStatus.Reversed:
                    classification = CorrectionClassification.ConfirmedReversal;
                    problems.Add($"Posting {i.Reference} is in core banking ({i.ExternalTransactionReference}); it is corrected by a reversal, not cancelled (RC-003).");
                    break;
                default:
                    problems.Add($"Posting {i.Reference} is {i.Status}: it never reached core banking and is already stopped. There is nothing to cancel.");
                    break;
            }
            if (i.Rule.IsConsumed)
                problems.Add($"{i.Rule.Code} is posted by core banking itself; the CRMS cancels only what it sends.");
            if (i.TransactionType == FinancialTransactionType.RepaymentReversal)
                problems.Add($"Posting {i.Reference} is a reversal; withdraw its correction instead.");
        }
        else if (a is not null)
        {
            if (a.ActionType == ApprovalActionType.CorrectionCancellation)
                problems.Add("A cancellation's own approval is cancelled by its requester, not by another cancellation.");
            else if (!a.CanChange)
                problems.Add($"Approval {a.Reference} is {a.Status}; there is nothing to cancel.");
        }

        var live = (i is not null ? await _corrections.GetForInstructionAsync(i.Id, ct) : [])
            .Concat(await _corrections.GetForApprovalTargetAsync(i?.ApprovalRequestId ?? a!.Id, ct))
            .FirstOrDefault(c => c.Kind == CorrectionKind.Cancellation && c.IsLive);
        if (live is not null)
            problems.Add($"Cancellation {live.Reference} of it is already {live.Status}.");

        return new CancellationEligibility(problems.Count == 0, problems, classification, facilityId, facility?.FacilityReference ?? i?.FacilityReference ?? a!.FacilityReference,
            facility is null ? (i?.Programme ?? a!.Programme) : ApprovalProgrammes.Of(facility), i?.Currency ?? a!.Currency, i?.Amount ?? a!.Amount,
            i?.Id, i is null ? a!.Id : i.ApprovalRequestId, type, reference, status, live?.Reference);
    }

    private static CancellationEligibility Refused(string problem) =>
        new(false, [problem], CorrectionClassification.UnpostedCancellation, Guid.Empty, "", "", "NGN", 0, null, null, "", "", "", null);
}
