using CRMS.Application.Approvals;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Posting;

/// <summary>What one worker pass did.</summary>
public sealed record PostingWorkCounts(int Sent, int Confirmed, int Unknown, int Rejected, int Blocked, int Reconciled, int Held);

/// <summary>
/// The posting orchestrator (CRMS-LR-013, CRMSQA#17). Core banking stays the ledger and the GL; this sends an approved
/// money posting to core banking once, under a CRMS reference stored before the call, and confirms it only from what
/// core banking then holds.
/// <list type="number">
/// <item>Stage A/B/C (<see cref="SubmitAsync"/>): the instruction is received, its LR-012 approval verified by the approval
/// gate, its facility, borrower, currency, programme, mapping and source checked, and the approval claimed by it, all in
/// one save. One instruction per source transaction and per approval; the same source again gives the first back.</item>
/// <item>Stage D/E (<see cref="SendAsync"/>): the approval and readiness are checked again against the loan read back
/// now, the loan's posting lock taken, the instruction saved as Sending, then the call made. Never two in flight for one
/// loan; never sent while its switches are off.</item>
/// <item>Stage F (<see cref="ResolveAsync"/>): the outcome comes only from reading the loan back and finding the CRMS's
/// externalId on a transaction. A lost answer, a server error or core banking's generic integrity error is Unknown, and
/// stays so until the read-back finds the posting or two people resolve it as never posted; it is never sent again under
/// a new reference.</item>
/// <item>Stage G/H/I (<see cref="ReconcileAsync"/>): the GL journal is checked, the CRMS mirror brought up to core banking
/// through the existing read-back, and the RH-SHF portal told, with only Reconciled meaning confirmed.</item>
/// </list>
/// </summary>
public class FinancialPostingOrchestrator
{
    private const string Actor = "Posting orchestrator";

    private readonly IFinancialPostingRepository _postings;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalGate _gate;
    private readonly IFinancialSwitches _switches;
    private readonly IFineractDirectService _cbs;
    private readonly ILoanServicingRepository _servicing;
    private readonly GlReconciliationService _gl;
    private readonly PostingExceptions _exceptions;
    private readonly PostingSettings _settings;
    private readonly ILogger<FinancialPostingOrchestrator> _logger;
    private readonly TimeProvider _clock;
    private readonly ILoanServicingSync? _sync;
    private readonly ServicingPortalEventWriter? _portal;
    private readonly IRepaymentCoordination? _coordination;
    private readonly IPostingHolds? _holds;
    private readonly IActivationScope? _activation;

    public FinancialPostingOrchestrator(
        IFinancialPostingRepository postings, ICreditFacilityRepository facilities, IApprovalRepository approvals, IApprovalGate gate,
        IFinancialSwitches switches, IFineractDirectService cbs, ILoanServicingRepository servicing, GlReconciliationService gl,
        PostingSettings settings, ILogger<FinancialPostingOrchestrator> logger, TimeProvider? clock = null,
        ILoanServicingSync? sync = null, ServicingPortalEventWriter? portal = null, IRepaymentCoordination? coordination = null,
        IPostingHolds? holds = null, IActivationScope? activation = null)
    {
        _activation = activation;
        _coordination = coordination;
        _holds = holds;
        _postings = postings;
        _facilities = facilities;
        _approvals = approvals;
        _gate = gate;
        _switches = switches;
        _cbs = cbs;
        _servicing = servicing;
        _gl = gl;
        _exceptions = new PostingExceptions(servicing);
        _settings = settings;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _sync = sync;
        _portal = portal;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    // ── Stage A, B, C ────────────────────────────────────────────────────────────────────────────

    public async Task<Result<FinancialPostingInstruction>> SubmitAsync(PostingInstructionDraft draft, Guid userId, string userName,
        string? correlationId = null, CancellationToken ct = default)
    {
        // CBS-006: the same source transaction again is the same instruction, never a second posting.
        var existing = await _postings.FindBySourceAsync(draft.SourceSystem, draft.SourceTransactionId.Trim(), draft.Type, ct);
        if (existing is not null)
            return Result.Success(existing);
        if (draft.ApprovalRequestId is { } aid && await _postings.FindByApprovalAsync(aid, ct) is { } used)
            return Result.Failure<FinancialPostingInstruction>($"Approval {aid} is already used by posting {used.Reference}; one approval posts once.");
        if (draft.Type == FinancialTransactionType.RepaymentReversal && draft.ReversesCbsTransactionId is { } revTx)
        {
            var facilityForReversal = await _facilities.GetByIdAsync(draft.FacilityId, ct);
            if (facilityForReversal?.CbsLoanId is { } rl && await _postings.FindReversalOfAsync(rl, revTx, ct) is { } prior
                && prior.Status is not (PostingStatus.Rejected or PostingStatus.Failed))
                return Result.Failure<FinancialPostingInstruction>($"Transaction {revTx} already has reversal {prior.Reference}; it is never reversed twice.");
        }

        var created = FinancialPostingInstruction.Create(draft, userId, userName, Now, correlationId);
        if (created.IsFailure)
            return created;
        var i = created.Value;

        var facility = await _facilities.GetByIdAsync(i.FacilityId, ct);
        var switchesOff = facility is null ? [] : await SwitchesOffAsync(i, facility, ct);
        // CRMS-LR-020 phase 1: a switch in shadow reads off. A posting that would otherwise pass every check below is recorded
        // as what the CRMS would post, and nothing is raised, claimed or sent.
        ActivationVerdict? shadow = null;
        if (switchesOff.Count > 0)
        {
            if (_activation is not null && await _activation.CheckAsync(i, facility!, countToday: false, ct) is { Kind: ActivationVerdictKind.Shadow } s)
                shadow = s;
            else
                return Result.Failure<FinancialPostingInstruction>($"{i.Rule.Code} cannot be raised while {string.Join(", ", switchesOff)} is off.");
        }
        // CRMS-LR-020 phase 2 and 3: a pilot's facilities, branches and limits. A programme adapter's switch (CPF, NAPEIFP) is not
        // one of the posting's own switches, so its shadow is only seen here: recorded, never sent.
        if (shadow is null && _activation is not null && facility is not null)
        {
            var phase = await _activation.CheckAsync(i, facility, countToday: true, ct);
            if (phase.Kind == ActivationVerdictKind.OutsidePilot)
                return Result.Failure<FinancialPostingInstruction>($"{i.Rule.Code} cannot be raised: {phase.Reason}");
            if (phase.Kind == ActivationVerdictKind.Shadow)
                shadow = phase;
        }

        var approval = await _approvals.GetRequestAsync(i.ApprovalRequestId!.Value, ct);
        var mapping = facility is null ? null : await _postings.GetActiveMappingAsync(FinancialTransactionTypes.MappingTypeFor(i.TransactionType, i.Component), ApprovalProgrammes.Of(facility), ct);
        var problems = PostingReadiness.Static(i, facility, approval, mapping);
        if (problems.Count > 0)
            return Result.Failure<FinancialPostingInstruction>(string.Join(" ", problems));

        // Stage B: the gate reads the approval afresh and checks every decision itself (CBS-002, CBS-005, CBS-023).
        var verdict = await _gate.VerifyAsync(approval!.Id, i.ApprovalVersion!.Value, i.Amount, i.FacilityId, approval.ActionType, ct);
        if (!verdict.IsEligible)
            return Result.Failure<FinancialPostingInstruction>($"The approval does not allow this posting ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}");

        if (shadow is not null)
        {
            var recorded = await _activation!.RecordShadowAsync(i, facility!, shadow.ShadowSwitches ?? [], userName, ct);
            return Result.Failure<FinancialPostingInstruction>(
                $"Shadow mode: {i.Rule.Code} for {i.Amount:N2} {i.Currency} on {i.FacilityReference} was recorded as what the CRMS would post " +
                $"({recorded.Status}); nothing was sent to core banking. {shadow.Reason}");
        }

        // CRMS-LR-020 §11: a pilot's daily limit is held by numbered slots the database lets only one raise take each, claimed here
        // before anything else is saved, so two postings raised at once can never both take the last one.
        if (_activation is not null && await _activation.ClaimDailySlotsAsync(i, facility!, userName, ct) is { } full)
            return Result.Failure<FinancialPostingInstruction>($"{i.Rule.Code} cannot be raised: {full}");

        var marked = i.MarkApproved(verdict.MatrixVersion ?? approval.MatrixVersion, verdict.FinalDecisionId, mapping!, facility!.CbsLoanId!.Value, userName, Now);
        if (marked.IsFailure) return Result.Failure<FinancialPostingInstruction>(marked.Error);
        i.Queue(userName, Now);

        // The approval is used by this instruction, in the same save: one approval, one posting.
        var claim = approval.ClaimExecution(i.IdempotencyKey, Actor, Now);
        if (claim.IsFailure)
            return Result.Failure<FinancialPostingInstruction>(claim.Error);
        await _postings.AddAsync(i, ct);
        if (!await _postings.TrySaveAsync(ct))
        {
            // A second request for the same source, approval or key landed first (CBS-007): that one stands.
            var winner = await _postings.FindBySourceAsync(draft.SourceSystem, draft.SourceTransactionId.Trim(), draft.Type, ct);
            if (winner is not null) return Result.Success(winner);
            // CRMS-LR-014 REV-005: the database's one-live-reversal-per-transaction slot refused a second reversal raised at the same moment.
            if (draft.Type == FinancialTransactionType.RepaymentReversal && facility?.CbsLoanId is { } l && draft.ReversesCbsTransactionId is { } t
                && await _postings.FindReversalOfAsync(l, t, ct) is { } other)
                return Result.Failure<FinancialPostingInstruction>($"Transaction {t} already has reversal {other.Reference}; it is never reversed twice.");
            return Result.Failure<FinancialPostingInstruction>("Another posting used the approval at the same moment; nothing was raised.");
        }
        _logger.LogInformation("Posting {Reference} ({Code}) queued for {Facility}: {Amount} {Currency}", i.Reference, i.Rule.Code,
            i.FacilityReference, i.Amount, i.Currency);
        return Result.Success(i);
    }

    // ── Stage D, E ───────────────────────────────────────────────────────────────────────────────

    public async Task<Result<FinancialPostingInstruction>> SendAsync(Guid instructionId, CancellationToken ct = default)
    {
        var i = await _postings.GetAsync(instructionId, ct);
        if (i is null) return Result.Failure<FinancialPostingInstruction>("There is no posting instruction with that id.");
        if (i.Status != PostingStatus.Queued)
            return Result.Failure<FinancialPostingInstruction>($"Posting {i.Reference} is {i.Status}, not queued.");
        var facility = await _facilities.GetByIdAsync(i.FacilityId, ct);
        if (facility?.CbsLoanId is not { } loanId)
            return await BlockAsync(i, facility, "The facility has no core banking loan.", ct);

        var off = await SwitchesOffAsync(i, facility, ct);
        if (off.Count > 0)
            return Result.Failure<FinancialPostingInstruction>($"Waiting: {string.Join(", ", off)} is off.");
        // A pilot narrowed after this was raised holds it, without failing it: it is sent if the scope covers it again.
        // So does one whose programme adapter's switch went back to shadow: nothing is sent while it is in shadow.
        if (_activation is not null
            && await _activation.CheckAsync(i, facility, countToday: false, ct) is { Kind: ActivationVerdictKind.OutsidePilot or ActivationVerdictKind.Shadow } outside)
            return Result.Failure<FinancialPostingInstruction>($"Waiting: {outside.Reason}");

        var held = await _postings.GetOrCreateLockAsync(facility.Id, ct);
        if (held.IsHeldByOther(i.Id))
            return Result.Failure<FinancialPostingInstruction>("Another posting on this loan is still in flight; this one waits.");

        // CRMS-LR-014: a posting raised by a correction that was withdrawn or turned down before it took the posting up is stopped.
        if (_holds is not null && await _holds.StopReasonAsync(i, ct) is { } stopped)
            return await BlockAsync(i, facility, stopped, ct);
        // CRMS-LR-014 §5: a cancellation two people are deciding holds the instruction; it is never sent from under them.
        if (_holds is not null && await _holds.HoldReasonAsync(i, ct) is { } hold)
        {
            i.Note("Held", Actor, Now, "Waiting: " + hold);
            await _postings.TrySaveAsync(ct);
            return Result.Failure<FinancialPostingInstruction>("Waiting: " + hold);
        }

        // Stage B again, before every send: the approval may have been changed, used or held since it was raised.
        var approval = await _approvals.GetRequestAsync(i.ApprovalRequestId!.Value, ct);
        var verdict = await _gate.VerifyAsync(i.ApprovalRequestId!.Value, i.ApprovalVersion!.Value, i.Amount, i.FacilityId,
            approval?.ActionType, ct, i.IdempotencyKey);
        if (verdict.Outcome == ApprovalGateOutcome.ReconciliationHold)
        {
            i.Note("Held", Actor, Now, "Waiting: " + string.Join(" ", verdict.Problems));
            await _postings.TrySaveAsync(ct);
            return Result.Failure<FinancialPostingInstruction>("Held: " + string.Join(" ", verdict.Problems));
        }
        if (!verdict.IsEligible)
            return await BlockAsync(i, facility, $"The approval no longer allows it ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}", ct, approvalRefused: true);

        var mapping = await _postings.GetActiveMappingAsync(FinancialTransactionTypes.MappingTypeFor(i.TransactionType, i.Component), ApprovalProgrammes.Of(facility), ct);
        var problems = PostingReadiness.Static(i, facility, approval, mapping);
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
            return Result.Failure<FinancialPostingInstruction>($"Waiting: core banking could not be read before sending ({read.Error}).");
        var others = (await _postings.GetForFacilityAsync(facility.Id, ct)).Where(o => o.Id != i.Id && o.IsInFlight && o.Rule.ReducesObligation)
            .Sum(o => o.Amount);
        if (_coordination is not null && i.Rule.ReducesObligation)
        {
            // A posting whose reservation was let go (a cancellation that raced the raising of it) is never sent.
            if (await _coordination.StopReasonAsync(i, facility, ct) is { } stop)
                return await BlockAsync(i, facility, stop, ct);
            // CRMS-LR-011: the RH-SHF debit window holds a grain offset back without failing it, and what other sources
            // reserved ahead of this one counts against the loan like a posting in flight (first to reserve wins).
            if (await _coordination.WaitReasonAsync(i, facility, read.Value, ct) is { } wait)
            {
                i.Note("Held", Actor, Now, "Waiting: " + wait);
                await _postings.TrySaveAsync(ct);
                return Result.Failure<FinancialPostingInstruction>("Waiting: " + wait);
            }
            others += await _coordination.ReservedAheadAsync(i, facility, ct);
        }
        problems.AddRange(PostingReadiness.AgainstLoan(i, facility, read.Value, others));
        // CRMS-LR-014: core banking would undo any transaction it is given; the CRMS undoes only one it mirrors for this facility.
        if (i.TransactionType == FinancialTransactionType.RepaymentReversal && i.ReversesCbsTransactionId is { } target
            && !(await _servicing.GetEventsAsync(facility.Id, ct)).Any(e => e.CbsTransactionId == target && e.Revision == 0))
            problems.Add($"Transaction {target} is not in the CRMS's record of {facility.FacilityReference}; the CRMS never reverses a transaction it does not hold.");
        if (problems.Count > 0)
            return await BlockAsync(i, facility, string.Join(" ", problems), ct);

        // Stage D: the lock and the Sending state land together, before the call. Of two workers, one wins.
        var now = Now;
        if (!held.TryTake(i.Id, now))
            return Result.Failure<FinancialPostingInstruction>("Another posting on this loan is still in flight; this one waits.");
        var begun = i.BeginSend(now);
        if (begun.IsFailure) return Result.Failure<FinancialPostingInstruction>(begun.Error);
        if (!await _postings.TrySaveAsync(ct))
            return Result.Failure<FinancialPostingInstruction>("Another worker took this posting or this loan at the same moment; nothing was sent.");

        // Stage E.
        var answer = await CallAsync(i, loanId, ct);
        var attempt = new FinancialPostingAttempt(i.Id, i.AttemptCount, i.CorrelationId + ":" + i.AttemptCount,
            string.IsNullOrEmpty(answer.Operation) ? i.Rule.Operation.ToString() : answer.Operation, answer.RequestBody,
            i.Rule.Operation == CoreBankingPostingOperation.Undo && i.ReplacementAmount is null ? null : i.IdempotencyKey, answer.HttpStatus, answer.ResponseBody,
            Map(answer.Outcome), answer.ResourceId?.ToString(), answer.Error, answer.StartedAtUtc, answer.CompletedAtUtc);
        i.RecordAttempt(attempt, Now);
        if (i.Status is PostingStatus.Rejected or PostingStatus.Failed && answer.Outcome == FineractWriteOutcome.Blocked)
            held.Release(i.Id);
        await _postings.TrySaveAsync(ct);

        // Stage F straight away: the read-back decides, whatever core banking answered.
        return await ResolveAsync(i.Id, ct);
    }

    private Task<FineractWriteResult> CallAsync(FinancialPostingInstruction i, long loanId, CancellationToken ct)
    {
        var note = $"{i.Rule.Code} {i.Reference} ({i.SourceSystem} {i.SourceTransactionId})";
        return i.Rule.Operation switch
        {
            CoreBankingPostingOperation.Repayment => _cbs.PostLoanTransactionAsync(new FineractLoanTransactionRequest(
                loanId, "repayment", i.ValueDate, i.Amount, i.IdempotencyKey, i.CbsPaymentTypeId, note, i.IdempotencyKey), ct),
            CoreBankingPostingOperation.GoodwillCredit => _cbs.PostLoanTransactionAsync(new FineractLoanTransactionRequest(
                loanId, "goodwillCredit", i.ValueDate, i.Amount, i.IdempotencyKey, i.CbsPaymentTypeId, note, i.IdempotencyKey), ct),
            CoreBankingPostingOperation.CreditBalanceRefund => _cbs.PostLoanTransactionAsync(new FineractLoanTransactionRequest(
                loanId, "creditBalanceRefund", i.ValueDate, i.Amount, i.IdempotencyKey, i.CbsPaymentTypeId, note, i.IdempotencyKey), ct),
            CoreBankingPostingOperation.AddCharge => _cbs.AddLoanChargeAsync(new FineractLoanChargeRequest(
                loanId, i.CbsChargeId!.Value, i.Amount, i.ValueDate, i.IdempotencyKey, i.IdempotencyKey), ct),
            // A partial reversal (CRMS-LR-014 RC-004) is core banking's adjust: the transaction undone and the rest posted again
            // under this instruction's externalId, in one step.
            CoreBankingPostingOperation.Undo when i.ReplacementAmount is { } rest => _cbs.AdjustLoanTransactionAsync(new FineractAdjustRequest(
                loanId, i.ReversesCbsTransactionId!.Value, rest, CreditFacility.BankDate(Now), i.IdempotencyKey, null, note), ct),
            CoreBankingPostingOperation.Undo => _cbs.UndoLoanTransactionAsync(loanId, i.ReversesCbsTransactionId!.Value,
                CreditFacility.BankDate(Now), note, ct),
            _ => Task.FromResult(FineractWriteResult.NotAvailable($"{i.Rule.Code} is not sent by the CRMS.")),
        };
    }

    private static PostingAttemptOutcome Map(FineractWriteOutcome o) => o switch
    {
        FineractWriteOutcome.Committed => PostingAttemptOutcome.Committed,
        FineractWriteOutcome.AwaitingCoreBankingApproval => PostingAttemptOutcome.AwaitingCoreBankingApproval,
        FineractWriteOutcome.Rejected => PostingAttemptOutcome.Rejected,
        FineractWriteOutcome.Blocked => PostingAttemptOutcome.Blocked,
        FineractWriteOutcome.AlreadyApplied => PostingAttemptOutcome.AlreadyApplied,
        _ => PostingAttemptOutcome.Unknown,
    };

    private async Task<Result<FinancialPostingInstruction>> BlockAsync(FinancialPostingInstruction i, CreditFacility? facility, string reason,
        CancellationToken ct, bool approvalRefused = false)
    {
        i.Block(reason, Actor, Now, approvalRefused);
        await _postings.TrySaveAsync(ct);
        if (facility is not null) await TellPortalAsync(i, facility, ct);
        return Result.Failure<FinancialPostingInstruction>(reason);
    }

    // ── Stage F ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Reads the loan back and settles the instruction from what core banking holds: found under the CRMS's
    /// externalId (or, for a reversal, the original now marked reversed) means Confirmed; not found leaves a refusal
    /// rejected and anything else unknown. Never sends.
    /// </summary>
    public async Task<Result<FinancialPostingInstruction>> ResolveAsync(Guid instructionId, CancellationToken ct = default)
    {
        var i = await _postings.GetAsync(instructionId, ct);
        if (i is null) return Result.Failure<FinancialPostingInstruction>("There is no posting instruction with that id.");
        var facility = await _facilities.GetByIdAsync(i.FacilityId, ct);
        if (facility?.CbsLoanId is not { } loanId)
            return Result.Failure<FinancialPostingInstruction>("The facility has no core banking loan.");
        if (!(i.IsAwaitingReadBack || i.Status == PostingStatus.Rejected))
            return Result.Success(i);

        var found = await FindInCoreBankingAsync(i, loanId, ct);
        if (found.IsFailure)
            return Result.Failure<FinancialPostingInstruction>($"Core banking could not be read: {found.Error}. The outcome stays as it was.");
        var look = found.Value;
        // CBS-022: an older read finishing after a newer one changes nothing.
        if (!i.TakeReadBack(look.ReadAtUtc))
            return Result.Success(i);

        var now = Now;
        var held = await _postings.GetOrCreateLockAsync(facility.Id, ct);
        if (look.Matches.Count > 0)
        {
            var m = look.Matches[0];
            var confirmed = i.Confirm(new FinancialPostingConfirmation(i.Id, m.Reference, loanId, m.Amount, m.Currency ?? i.Currency, m.ValueDate,
                m.PostingDate, m.Status, m.Source, look.ReadAtUtc), now, "Core banking read-back");
            if (confirmed.IsFailure)
                _logger.LogWarning("Posting {Reference}: {Error}", i.Reference, confirmed.Error);
            held.Release(i.Id);

            if (look.Matches.Count > 1)
                await _exceptions.RaiseAsync(facility, PostingExceptions.InstructionKey(i.Id, ServicingExceptionType.PostingDuplicateCbs),
                    ServicingExceptionType.PostingDuplicateCbs, ServicingExceptionSeverity.High, "one core banking transaction",
                    $"{look.Matches.Count}: {string.Join(", ", look.Matches.Select(x => x.Reference))}",
                    $"More than one core banking transaction carries {i.IdempotencyKey}.", now, ct);
            // A partial reversal's target was the reversed amount and what stays on the loan together; the replacement must be what stays.
            var expectedAmount = i.Amount + (i.ReplacementAmount ?? 0m);
            if (m.Amount != expectedAmount)
                await _exceptions.RaiseAsync(facility, PostingExceptions.InstructionKey(i.Id, ServicingExceptionType.PostingAmountMismatch),
                    ServicingExceptionType.PostingAmountMismatch, ServicingExceptionSeverity.High, $"{expectedAmount:N2}", $"{m.Amount:N2}",
                    $"Core banking holds {i.Reference} as {m.Reference} for {m.Amount:N2}; {expectedAmount:N2} was approved.", now, ct);
            else if (look.Replacement is { } rep && rep.Amount != i.ReplacementAmount)
                await _exceptions.RaiseAsync(facility, PostingExceptions.InstructionKey(i.Id, ServicingExceptionType.PostingAmountMismatch),
                    ServicingExceptionType.PostingAmountMismatch, ServicingExceptionSeverity.High, $"{i.ReplacementAmount:N2} left on the loan",
                    $"{rep.Amount:N2}", $"Core banking left {rep.Amount:N2} on the loan as {rep.Reference} after partial reversal {i.Reference}; " +
                    $"{i.ReplacementAmount:N2} was approved.", now, ct);
            if (look.Replacement is { } r2)
                i.RecordReplacement(new FinancialPostingConfirmation(i.Id, r2.Reference, loanId, r2.Amount, r2.Currency ?? i.Currency, r2.ValueDate,
                    r2.PostingDate, FinancialPostingInstruction.ReplacementStatus, r2.Source, look.ReadAtUtc));
            if (m.Currency is { Length: > 0 } cur && !string.Equals(cur, i.Currency, StringComparison.OrdinalIgnoreCase))
                await _exceptions.RaiseAsync(facility, PostingExceptions.InstructionKey(i.Id, ServicingExceptionType.PostingCurrencyMismatch),
                    ServicingExceptionType.PostingCurrencyMismatch, ServicingExceptionSeverity.High, i.Currency, cur,
                    $"Core banking holds {i.Reference} in {cur}.", now, ct);
            await _exceptions.ClearAsync(facility.Id, $"POST:{i.Id:N}:", now, ct,
                ServicingExceptionType.PostingDuplicateCbs, ServicingExceptionType.PostingAmountMismatch, ServicingExceptionType.PostingCurrencyMismatch);

            // The original repayment follows: reversed in full, or (a partial reversal, RC-004) still confirmed with the replacement
            // standing in its place. Only a repayment is ever marked; a reversal instruction is never itself marked reversed.
            if (i.TransactionType == FinancialTransactionType.RepaymentReversal && i.ReversesInstructionId is { } originalId
                && await _postings.GetAsync(originalId, ct) is { } original && original.TransactionType != FinancialTransactionType.RepaymentReversal)
            {
                var marked = i.ReplacementAmount is { } rest
                    ? original.MarkPartiallyReversed(i.Id, look.Replacement?.Amount ?? rest, i.ReplacementCbsTransactionId, "Core banking read-back", now)
                    : original.MarkReversed(i.Id, "Core banking read-back", now);
                if (marked.IsFailure)
                    _logger.LogWarning("Posting {Reference}: its original {Original} could not follow the reversal: {Error}", i.Reference, original.Reference, marked.Error);
            }
        }
        else
        {
            var wasUnknownSince = i.UnknownSince;
            i.NotFoundOnReadBack(now);
            if (i.Status == PostingStatus.Rejected)
                held.Release(i.Id);
            else if ((wasUnknownSince ?? i.UnknownSince) is { } since && now - since >= _settings.UnknownSettle)
            {
                var type = i.Status == PostingStatus.Sent && i.Attempts.LastOrDefault()?.Outcome == PostingAttemptOutcome.Committed
                    ? ServicingExceptionType.PostingMissingFromCoreBanking
                    : ServicingExceptionType.PostingOutcomeUnknown;
                await _exceptions.RaiseAsync(facility, PostingExceptions.InstructionKey(i.Id, type), type, ServicingExceptionSeverity.High,
                    $"{i.Reference} ({i.IdempotencyKey}) for {i.Amount:N2}", "not on the loan read back",
                    $"Sent {i.LastAttemptAt:yyyy-MM-dd HH:mm} UTC; core banking's answer did not settle it and the loan read back at " +
                    $"{look.ReadAtUtc:HH:mm} UTC does not show it. It is not sent again: two people resolve it (Resolve unknown posting).",
                    now, ct);
            }
        }
        await _postings.TrySaveAsync(ct);
        await TellPortalAsync(i, facility, ct);

        if (i.Status == PostingStatus.Confirmed)
            await ReconcileAsync(i.Id, ct);
        return Result.Success(i);
    }

    private sealed record CbsMatch(string Reference, decimal Amount, string? Currency, DateOnly ValueDate, DateOnly? PostingDate, string Status, string Source);
    private sealed record CbsLook(IReadOnlyList<CbsMatch> Matches, DateTime ReadAtUtc, CbsMatch? Replacement = null);

    private async Task<Result<CbsLook>> FindInCoreBankingAsync(FinancialPostingInstruction i, long loanId, CancellationToken ct)
    {
        if (i.TransactionType == FinancialTransactionType.Charge)
        {
            var readAt = Now;
            var charges = await _cbs.GetLoanChargesAsync(loanId, ct);
            if (charges.IsFailure) return Result.Failure<CbsLook>(charges.Error);
            return Result.Success(new CbsLook(charges.Value.Where(c => c.ExternalId == i.IdempotencyKey)
                .Select(c => new CbsMatch(c.Id.ToString(), c.Amount, c.CurrencyCode, c.DueDate ?? i.ValueDate, CreditFacility.BankDate(readAt),
                    "ChargeApplied", "Loan charges read-back")).ToList(), readAt));
        }

        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure) return Result.Failure<CbsLook>(read.Error);
        var loan = read.Value;
        if (i.TransactionType == FinancialTransactionType.RepaymentReversal)
        {
            // An undo carries no externalId of its own: it is the original, now marked reversed.
            var original = loan.Transactions.FirstOrDefault(t => t.Id == i.ReversesCbsTransactionId);
            if (i.ReplacementAmount is not null)
            {
                // A partial reversal (adjust) is done only when both halves are there: the original marked reversed and the
                // replacement under this instruction's externalId. Core banking makes both in one step.
                var replacement = loan.Transactions.FirstOrDefault(t => t.ExternalId == i.IdempotencyKey && !t.ManuallyReversed);
                return Result.Success(original is { ManuallyReversed: true } && replacement is not null
                    ? new CbsLook([new CbsMatch(original.Id.ToString(), original.Amount, original.CurrencyCode ?? loan.CurrencyCode, original.Date,
                            CreditFacility.BankDate(loan.ReadAtUtc), "Reversed", "Loan read-back")], loan.ReadAtUtc,
                        new CbsMatch(replacement.Id.ToString(), replacement.Amount, replacement.CurrencyCode ?? loan.CurrencyCode, replacement.Date,
                            replacement.SubmittedOn, FinancialPostingInstruction.ReplacementStatus, "Loan read-back"))
                    : new CbsLook([], loan.ReadAtUtc));
            }
            return Result.Success(new CbsLook(original is { ManuallyReversed: true }
                ? [new CbsMatch(original.Id.ToString(), original.Amount, original.CurrencyCode ?? loan.CurrencyCode, original.Date,
                    CreditFacility.BankDate(loan.ReadAtUtc), "Reversed", "Loan read-back")]
                : [], loan.ReadAtUtc));
        }
        var matches = loan.Transactions.Where(t => t.ExternalId == i.IdempotencyKey && !t.ManuallyReversed)
            .Select(t => new CbsMatch(t.Id.ToString(), t.Amount, t.CurrencyCode ?? loan.CurrencyCode, t.Date, t.SubmittedOn, "Posted", "Loan read-back"))
            .ToList();
        return Result.Success(new CbsLook(matches, loan.ReadAtUtc));
    }

    // ── Stage G, H, I ────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The four-way match (CRMS-LR-013 §9, REC4; CBS-009): the instruction against core banking's transaction (already
    /// confirmed), its GL journal, and the CRMS mirror. Reconciled only when all agree.
    /// </summary>
    public async Task<Result<FinancialPostingInstruction>> ReconcileAsync(Guid instructionId, CancellationToken ct = default)
    {
        var i = await _postings.GetAsync(instructionId, ct);
        if (i is null) return Result.Failure<FinancialPostingInstruction>("There is no posting instruction with that id.");
        if (i.Status is not (PostingStatus.Confirmed or PostingStatus.Reversed) || i.ReconciliationStatus == PostingReconciliationStatus.Reconciled)
            return Result.Success(i);
        var facility = await _facilities.GetByIdAsync(i.FacilityId, ct);
        if (facility?.CbsLoanId is not { } loanId || i.ExternalTransactionReference is null)
            return Result.Failure<FinancialPostingInstruction>("The posting has no core banking reference yet.");
        var now = Now;

        // Stage H first: the mirror takes core banking's transaction through the existing read-back, once.
        if (_sync is not null && i.TransactionType != FinancialTransactionType.Charge)
        {
            try
            {
                await _sync.SyncAsync(facility, new ServicingSyncContext(null, i.CorrelationId, Reconcile: false), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Posting {Reference}: the mirror could not be brought up to core banking", i.Reference);
            }
        }

        // Stage G.
        string? hold = null;
        if (i.TransactionType == FinancialTransactionType.Charge)
        {
            // Core banking journals a charge when it is accrued or paid, not when it is added.
            i.RecordGl(PostingGlStatus.NotApplicable, null, "Core banking journals a charge when it is accrued or paid.", now);
        }
        else
        {
            var txnId = long.Parse(i.ExternalTransactionReference);
            var reversal = i.TransactionType == FinancialTransactionType.RepaymentReversal;
            var mapping = i.AccountMappingId is { } mid ? await _postings.GetMappingAsync(mid, ct) : null;
            // A partial reversal undid the whole target in core banking's journal and journalled what stays as a new repayment:
            // both are checked, the reversal for the target's full amount and the replacement for what was left (CRMS-LR-014 REV-028).
            var outcome = await _gl.CheckAsync(facility, loanId, txnId, i.Amount + (reversal ? i.ReplacementAmount ?? 0m : 0m), reversal, i,
                mapping, now, ct);
            if (outcome is null)
            {
                await _postings.TrySaveAsync(ct);
                return Result.Failure<FinancialPostingInstruction>("Core banking's journal could not be read; the GL check waits.");
            }
            var glStatus = outcome.InstructionGlStatus;
            var glDetail = outcome.Detail;
            if (reversal && i.ReplacementCbsTransactionId is { } replacementTxn && glStatus is PostingGlStatus.Confirmed)
            {
                var rest = await _gl.CheckAsync(facility, loanId, replacementTxn, i.ReplacementAmount!.Value, false, i, null, now, ct);
                if (rest is null)
                {
                    await _postings.TrySaveAsync(ct);
                    return Result.Failure<FinancialPostingInstruction>("Core banking's journal could not be read; the GL check waits.");
                }
                if (rest.InstructionGlStatus != PostingGlStatus.Confirmed)
                {
                    glStatus = rest.InstructionGlStatus;
                    glDetail = $"Replacement {replacementTxn}: {rest.Detail}";
                }
            }
            i.RecordGl(glStatus, outcome.JournalReference, glDetail, now);
            if (glStatus == PostingGlStatus.Hold)
                hold = glDetail;
        }

        // The other differences already raised against the instruction hold it too (an amount core banking posted
        // differently, a duplicate).
        var open = (await _servicing.GetExceptionsAsync(facility.Id, ct))
            .Where(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey?.StartsWith($"POST:{i.Id:N}:", StringComparison.Ordinal) == true
                        && x.ExceptionType != ServicingExceptionType.PostingGlDelayed)
            .ToList();
        hold ??= open.Count > 0 ? string.Join(" ", open.Select(x => x.Detail)) : null;

        var mirrorHolds = await MirrorHoldsAsync(i, facility, ct);
        if (!mirrorHolds && hold is null && i.ConfirmedAt is { } at && now - at >= _settings.GlGrace)
        {
            await _exceptions.RaiseAsync(facility, PostingExceptions.InstructionKey(i.Id, ServicingExceptionType.PostingStaleMirror),
                ServicingExceptionType.PostingStaleMirror, ServicingExceptionSeverity.Medium, $"transaction {i.ExternalTransactionReference} in the CRMS record",
                "not there", "Core banking holds the posting but the CRMS's record of the loan does not yet. Refresh the loan from core banking " +
                "(Core banking read-back must be on).", now, ct);
            hold = "The CRMS record of the loan does not hold the posting yet.";
        }
        else if (mirrorHolds)
        {
            await _exceptions.ClearAsync(facility.Id, PostingExceptions.InstructionKey(i.Id, ServicingExceptionType.PostingStaleMirror), now, ct);
        }

        i.Reconcile(mirrorHolds, hold, now);
        await _postings.TrySaveAsync(ct);
        await TellPortalAsync(i, facility, ct);
        return Result.Success(i);
    }

    private async Task<bool> MirrorHoldsAsync(FinancialPostingInstruction i, CreditFacility facility, CancellationToken ct)
    {
        if (i.TransactionType == FinancialTransactionType.Charge)
            return true;
        var txnId = long.Parse(i.ExternalTransactionReference!);
        var events = await _servicing.GetEventsAsync(facility.Id, ct);
        var original = events.FirstOrDefault(e => e.CbsTransactionId == txnId && e.Revision == 0);
        if (original is null) return false;
        if (i.TransactionType != FinancialTransactionType.RepaymentReversal) return true;
        // A partial reversal also needs its replacement in the CRMS's record.
        return original.IsReversed && (i.ReplacementCbsTransactionId is not { } rep || events.Any(e => e.CbsTransactionId == rep && e.Revision == 0));
    }

    /// <summary>
    /// Stage I: the RH-SHF portal hears each stage of a posting on its loan once, with the instruction id, core banking
    /// and GL references and the separate statuses; only Reconciled is sent as confirmed (PT-PENDING, PT-REFS). Needs
    /// ServicingPortalEventsEnabled; nothing is raised for the other tracks.
    /// </summary>
    private async Task TellPortalAsync(FinancialPostingInstruction i, CreditFacility facility, CancellationToken ct)
    {
        if (_portal is null || !Programmes.ServicingPortalTracks.Sends(facility.Track)
            || !await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return;
        var stage = i.LifecycleStage();
        if (stage is PostingLifecycleStage.Draft or PostingLifecycleStage.PendingApproval or PostingLifecycleStage.ApprovedForPosting)
            return;
        var key = $"PS:{i.Id:N}:{stage}";
        var raised = await _portal.RaiseAsync(facility, RhshfCallbackEventType.PostingStatusChanged, key, Now, i.CorrelationId,
            new HashSet<string>(StringComparer.Ordinal), e => e with
            {
                Posting = new PortalPostingPayload(i.Id, i.Reference, i.TransactionType.ToString(), i.Rule.Code, i.SourceSystem.ToString(),
                    i.SourceTransactionId, i.Amount, i.Currency, i.ValueDate, i.PostingDate, stage.ToString(), i.Status.ToString(),
                    i.ApprovalStatus.ToString(), i.GlStatus.ToString(), i.ReconciliationStatus.ToString(),
                    Confirmed: i.ReconciliationStatus == PostingReconciliationStatus.Reconciled, i.ExternalTransactionReference,
                    i.GlJournalReference, i.ReversesCbsTransactionId?.ToString(), i.ReconciledAt),
            }, ct);
        if (raised is not null)
            await _postings.TrySaveAsync(ct);
    }

    // ── Unknown outcomes and controlled retry ────────────────────────────────────────────────────

    /// <summary>
    /// Two people (an UnknownPostingResolution approval whose subject is the instruction's exception) found an unknown
    /// outcome never reached core banking. A fresh read-back must still not show it; then the instruction is Failed and
    /// the loan's lock released. If the read-back does show it, it is confirmed instead.
    /// </summary>
    public async Task<Result<FinancialPostingInstruction>> ResolveUnknownAsNotPostedAsync(Guid instructionId, Guid resolutionApprovalId,
        int resolutionVersion, string userName, CancellationToken ct = default)
    {
        var i = await _postings.GetAsync(instructionId, ct);
        if (i is null) return Result.Failure<FinancialPostingInstruction>("There is no posting instruction with that id.");
        // Never one still being sent. A lost answer (Unknown) carries PostingOutcomeUnknown; a send core banking said it
        // committed but the loan does not show (Sent) carries PostingMissingFromCoreBanking. Each is raised only by a
        // read-back after the settle time, and only that open difference can be resolved this way.
        var expected = i.Status switch
        {
            PostingStatus.Unknown => ServicingExceptionType.PostingOutcomeUnknown,
            PostingStatus.Sent => ServicingExceptionType.PostingMissingFromCoreBanking,
            _ => (ServicingExceptionType?)null,
        };
        if (expected is not { } type)
            return Result.Failure<FinancialPostingInstruction>($"Posting {i.Reference} is {i.Status}; only an unknown outcome is resolved this way.");
        if (i.UnknownSince is not { } since || Now - since < _settings.UnknownSettle)
            return Result.Failure<FinancialPostingInstruction>(
                $"Posting {i.Reference} has not been unsettled for {_settings.UnknownSettle.TotalMinutes:0} minutes yet; read it back again later.");
        var difference = (await _servicing.GetExceptionsAsync(i.FacilityId, ct))
            .FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open && x.SubjectKey == PostingExceptions.InstructionKey(i.Id, type));
        if (difference is null)
            return Result.Failure<FinancialPostingInstruction>(
                $"Posting {i.Reference} has no open {type} difference; a read-back after the settle time raises it first.");
        var approval = await _approvals.GetRequestAsync(resolutionApprovalId, ct);
        if (approval is null || approval.ActionType != ApprovalActionType.UnknownPostingResolution)
            return Result.Failure<FinancialPostingInstruction>("The resolution needs an approved request to resolve an unknown posting.");
        // The approval must be for this instruction: its subject is the instruction's own open difference.
        if (!string.Equals(approval.SubjectReference?.Trim(), difference.Id.ToString(), StringComparison.OrdinalIgnoreCase))
            return Result.Failure<FinancialPostingInstruction>(
                $"The resolution approval is for {approval.SubjectReference ?? "nothing named"}, not posting {i.Reference}'s difference {difference.Id}.");
        var verdict = await _gate.VerifyAsync(resolutionApprovalId, resolutionVersion, i.Amount, i.FacilityId,
            ApprovalActionType.UnknownPostingResolution, ct, $"RESOLVE:{i.Id:N}");
        if (!verdict.IsEligible)
            return Result.Failure<FinancialPostingInstruction>($"The resolution approval does not allow it ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}");

        var resolved = await ResolveAsync(i.Id, ct);
        if (resolved.IsFailure) return resolved;
        i = resolved.Value;
        if (i.Status == PostingStatus.Confirmed)
            return Result.Success(i);

        var facility = (await _facilities.GetByIdAsync(i.FacilityId, ct))!;
        var notPosted = i.ResolveAsNotPosted(resolutionApprovalId, userName, Now);
        if (notPosted.IsFailure) return Result.Failure<FinancialPostingInstruction>(notPosted.Error);
        (await _postings.GetOrCreateLockAsync(facility.Id, ct)).Release(i.Id);
        var claim = approval.ClaimExecution($"RESOLVE:{i.Id:N}", Actor, Now);
        if (claim.IsFailure) return Result.Failure<FinancialPostingInstruction>(claim.Error);
        await _exceptions.ClearAsync(facility.Id, PostingExceptions.InstructionKey(i.Id, ServicingExceptionType.PostingOutcomeUnknown), Now, ct);
        await _exceptions.ClearAsync(facility.Id, PostingExceptions.InstructionKey(i.Id, ServicingExceptionType.PostingMissingFromCoreBanking), Now, ct);
        if (!await _postings.TrySaveAsync(ct))
            return Result.Failure<FinancialPostingInstruction>("Someone else changed the posting at the same moment; read it again.");
        await TellPortalAsync(i, facility, ct);
        return Result.Success(i);
    }

    /// <summary>
    /// A controlled retry (§11): a rejected or not-posted instruction is queued again under its own externalId, so a send
    /// that did land is refused by core banking and found by the read-back rather than posted twice.
    /// </summary>
    public async Task<Result<FinancialPostingInstruction>> RetryAsync(Guid instructionId, string userName, string reason, CancellationToken ct = default)
    {
        var i = await _postings.GetAsync(instructionId, ct);
        if (i is null) return Result.Failure<FinancialPostingInstruction>("There is no posting instruction with that id.");
        var r = i.Retry(userName, Now, reason);
        if (r.IsFailure) return Result.Failure<FinancialPostingInstruction>(r.Error);
        return await _postings.TrySaveAsync(ct)
            ? Result.Success(i)
            : Result.Failure<FinancialPostingInstruction>("Someone else changed the posting at the same moment; read it again.");
    }

    // ── FT-001 and FT-005: what core banking posts itself ────────────────────────────────────────

    /// <summary>
    /// Records each disbursement and interest posting core banking holds for the loan as a consumed instruction (once,
    /// by its core banking id), so it has its own GL check and audit like the CRMS's own postings.
    /// </summary>
    public async Task<int> ConsumeCoreBankingPostingsAsync(CreditFacility facility, CancellationToken ct = default)
    {
        if (facility.CbsLoanId is not { } loanId
            || !await _switches.IsOnAsync(FinancialSwitchNames.PostingOrchestratorEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return 0;
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure) return 0;
        var added = 0;
        foreach (var t in read.Value.Transactions.Where(t => !t.ManuallyReversed && t.Amount > 0))
        {
            FinancialTransactionType? type = t.TypeId switch
            {
                FineractLoanTransaction.Disbursement => FinancialTransactionType.PrincipalDisbursement,
                FineractLoanTransaction.Accrual or FineractLoanTransaction.IncomePosting => FinancialTransactionType.InterestPosting,
                _ => null,
            };
            if (type is null) continue;
            if (await _postings.FindBySourceAsync(PostingSourceSystem.CoreBanking, $"CBS:{loanId}:{t.Id}", type.Value, ct) is not null)
                continue;
            var consumed = FinancialPostingInstruction.Consume(type.Value, facility.Id, facility.FacilityReference, ApprovalProgrammes.Of(facility),
                facility.BorrowerPartyId, loanId, t.Id, t.Amount, t.CurrencyCode ?? read.Value.CurrencyCode ?? facility.Currency, t.Date,
                t.SubmittedOn, read.Value.ReadAtUtc, null);
            if (consumed.IsFailure) continue;
            await _postings.AddAsync(consumed.Value, ct);
            if (await _postings.TrySaveAsync(ct)) added++;
        }
        return added;
    }

    // ── The worker ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One pass: recover sends cut off by a restart (CBS-021) and resolve in-flight outcomes by read-back (whatever the
    /// switches say: reading never moves money), send what is queued (only with the switches on), and reconcile what is
    /// confirmed.
    /// </summary>
    public async Task<PostingWorkCounts> ProcessAsync(CancellationToken ct = default)
    {
        int sent = 0, confirmed = 0, unknown = 0, rejected = 0, blocked = 0, reconciled = 0, held = 0;
        foreach (var id in await _postings.GetIdsToWorkAsync(_settings.BatchSize, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var i = await _postings.GetAsync(id, ct);
                if (i is null) continue;
                Result<FinancialPostingInstruction> r;
                if (i.Status == PostingStatus.Sending)
                {
                    if (i.LastAttemptAt is { } at && Now - at < _settings.StaleSending) continue;
                    i.Note("Recovered", Actor, Now, "Found still sending after a restart; reading the loan back, not sending again.");
                    r = await ResolveAsync(id, ct);
                }
                else if (i.Status is PostingStatus.Sent or PostingStatus.Unknown or PostingStatus.Rejected)
                    r = await ResolveAsync(id, ct); // Rejected: only one still holding its loan's lock is listed; the read-back frees it

                else if (i.Status == PostingStatus.Queued)
                {
                    r = await SendAsync(id, ct);
                    if (r.IsSuccess) sent++;
                }
                else
                    r = await ReconcileAsync(id, ct);

                if (r.IsSuccess)
                {
                    switch (r.Value.Status)
                    {
                        case PostingStatus.Confirmed when r.Value.ReconciliationStatus == PostingReconciliationStatus.Reconciled: reconciled++; break;
                        case PostingStatus.Confirmed when r.Value.ReconciliationStatus == PostingReconciliationStatus.Hold: held++; break;
                        case PostingStatus.Confirmed: confirmed++; break;
                        case PostingStatus.Unknown: unknown++; break;
                        case PostingStatus.Rejected: rejected++; break;
                    }
                }
                else if (i.Status == PostingStatus.Failed) blocked++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Posting worker: instruction {Id} could not be worked", id);
            }
        }
        return new PostingWorkCounts(sent, confirmed, unknown, rejected, blocked, reconciled, held);
    }

    private async Task<List<string>> SwitchesOffAsync(FinancialPostingInstruction i, CreditFacility facility, CancellationToken ct)
    {
        var off = new List<string>();
        foreach (var name in FinancialTransactionTypes.SwitchesFor(i.TransactionType, i.Component))
            if (!await _switches.IsOnAsync(name, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
                off.Add(FinancialSwitchNames.Find(name)?.Label ?? name);
        return off;
    }
}
