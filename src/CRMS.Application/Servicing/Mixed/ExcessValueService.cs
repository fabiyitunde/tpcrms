using CRMS.Application.Approvals;
using CRMS.Application.Posting;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Mixed;

/// <summary>
/// Excess value (CRMS-LR-011 Stage G, §8, §9; MX-XCASH, MX-XGRAIN, MX-OVERPAID). Excess found at reservation is recorded
/// by <see cref="RepaymentReservationService"/> against its source; this service finds the excess core banking itself
/// holds (an OVERPAID loan: a teller or the nightly debit paid after the loan was cleared, Dec 2), and carries every
/// excess through a treatment proposed by one person and approved through the LR-012 matrix (refund, suspense,
/// unapplied, advance: all four stages, Dec 3). Nothing is refunded automatically, and a refund goes to core banking only
/// through the posting orchestrator as FT-009, never for more than core banking holds over (MIX-023, MIX-008).
/// </summary>
public class ExcessValueService
{
    public const string Actor = "Excess value";
    public const string RefundFailedAction = "RefundFailed";

    private readonly IRepaymentReservationRepository _repo;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialSwitches _switches;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalGate _gate;
    private readonly IRoleRepository _roles;
    private readonly CreateApprovalRequestHandler _raise;
    private readonly IFinancialPostingRepository _postings;
    private readonly MixedRepaymentEvents _events;
    private readonly TimeProvider _clock;
    private readonly ILogger<ExcessValueService> _logger;

    public ExcessValueService(IRepaymentReservationRepository repo, ICreditFacilityRepository facilities, ILoanServicingRepository servicing,
        IFineractDirectService cbs, IFinancialSwitches switches, IApprovalRepository approvals, IApprovalGate gate, IRoleRepository roles,
        CreateApprovalRequestHandler raise, IFinancialPostingRepository postings, MixedRepaymentEvents events, ILogger<ExcessValueService> logger,
        TimeProvider? clock = null)
    {
        _repo = repo;
        _facilities = facilities;
        _servicing = servicing;
        _cbs = cbs;
        _switches = switches;
        _approvals = approvals;
        _gate = gate;
        _roles = roles;
        _raise = raise;
        _postings = postings;
        _events = events;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private Task<bool> EnabledAsync(CreditFacility f, CancellationToken ct) =>
        _switches.IsOnOrShadowAsync(FinancialSwitchNames.MixedRepaymentEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);

    public static ApprovalActionType ActionFor(ExcessTreatment treatment) =>
        treatment == ExcessTreatment.Refund ? ApprovalActionType.Refund : ApprovalActionType.ExcessValueResolution;

    // ── Finding the overpayment core banking holds (MIX-007, MX-OVERPAID, Dec 2) ─────────────────

    /// <summary>
    /// One pass over a loan's excess: an OVERPAID loan opens (or follows) its overpayment case and the facility becomes
    /// Overpaid; a case whose approval was decided moves on; a refund whose posting core banking confirmed is resolved.
    /// The caller saves. Returns how many cases moved.
    /// </summary>
    public async Task<int> CoordinateAsync(CreditFacility facility, CancellationToken ct = default)
    {
        if (!await EnabledAsync(facility, ct) || facility.CbsLoanId is not { } loanId) return 0;
        var now = Now;
        var moved = 0;
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        var cases = (await _repo.GetExcessCasesAsync(facility.Id, ct)).ToList();
        if (read.IsSuccess)
            moved += await FollowOverpaymentAsync(facility, read.Value, cases, now, ct);

        foreach (var c in cases.Where(c => c.Status is ExcessCaseStatus.TreatmentProposed or ExcessCaseStatus.Executing))
        {
            if (c.Status == ExcessCaseStatus.TreatmentProposed && c.ApprovalRequestId is { } aid && await _approvals.ReadRequestAsync(aid, ct) is { } a)
            {
                if (a.Status == ApprovalRequestStatus.Approved)
                {
                    c.MarkApproved(a.Version, now);
                    await AuditAsync(c, "Approved", ExcessCaseStatus.TreatmentProposed, null, null, now, $"Approval {a.Reference} v{a.Version} approved by every stage.", ct);
                    moved++;
                }
                else if (a.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Cancelled)
                {
                    c.Withdraw($"Approval {a.Reference} was {a.Status}.", now);
                    await AuditAsync(c, "Withdrawn", ExcessCaseStatus.TreatmentProposed, null, null, now, c.ResolutionNote, ct);
                    moved++;
                }
            }
            else if (c.Status == ExcessCaseStatus.Executing && c.PostingInstructionId is { } pid && await _postings.GetAsync(pid, ct) is { } i)
                moved += await FollowRefundAsync(facility, c, i, now, ct) ? 1 : 0;
        }
        return moved;
    }

    private async Task<int> FollowOverpaymentAsync(CreditFacility facility, FineractLoanWithTransactions loan, List<ExcessValueCase> cases, DateTime now,
        CancellationToken ct)
    {
        var overpaid = loan.TotalOverpaid;
        var open = cases.FirstOrDefault(c => c.ExcessType == ExcessValueType.Overpayment && c.IsOpen);
        if (overpaid <= 0)
        {
            var lapsed = 0;
            // Core banking no longer holds it and nothing was sent for it (a reversal took it off): closed with the reason.
            if (open is { Status: ExcessCaseStatus.Open or ExcessCaseStatus.TreatmentProposed } && open.PostingInstructionId is null)
            {
                var was = open.Status;
                open.Lapse("Core banking no longer holds an overpayment on the loan; nothing was refunded.", now);
                await AuditAsync(open, "Lapsed", was, null, null, now, open.ResolutionNote, ct);
                lapsed = 1;
            }
            // Core banking holds the loan active again (the borrower owes money once more): the facility follows it back.
            if (loan.Loan.StatusCode == ServicingReconciliationRules.CbsActive && facility.MarkActiveFromCoreBanking())
            {
                _logger.LogInformation("Facility {Reference} is no longer overpaid in core banking; back to Active", facility.FacilityReference);
                return lapsed + 1;
            }
            return lapsed;
        }

        // Dec 2: the excess is the repayment(s) that took the loan over, newest first, by their channel.
        var events = await _servicing.GetEventsAsync(facility.Id, ct);
        var payments = events.Where(e => e.Revision == 0 && !e.IsReversed && FineractLoanTransaction.IsPaymentType(e.CbsTypeId))
            .OrderByDescending(e => e.CbsTransactionId).ToList();
        var over = payments.Where(e => e.OverpaymentPortion > 0).ToList();
        var sources = (over.Count > 0 ? over : payments.Take(1)).ToList();
        var sourceText = sources.Count == 0
            ? "core banking's overpayment (no repayment in the CRMS record yet)"
            : string.Join(", ", sources.Select(e => $"{e.Channel} {e.CbsTransactionId} ({(e.OverpaymentPortion > 0 ? e.OverpaymentPortion : e.Amount):N2})"));
        var exception = (await _servicing.GetExceptionsAsync(facility.Id, ct))
            .FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open && x.ExceptionType == ServicingExceptionType.LoanOverpaid);

        var moved = 0;
        if (facility.MarkOverpaidFromCoreBanking())
        {
            moved++;
            _logger.LogInformation("Facility {Reference} is overpaid by {Amount}; refund case follows", facility.FacilityReference, overpaid);
        }
        if (open is not null)
        {
            if (exception is not null) open.LinkException(exception.Id);
            if (open.Status == ExcessCaseStatus.Open && (open.Amount != overpaid || open.SourceTransactionReference != sourceText))
            {
                open.Reassess(overpaid, sourceText, now);
                await AuditAsync(open, "Reassessed", ExcessCaseStatus.Open, null, overpaid, now, $"Core banking now holds {overpaid:N2} over: {sourceText}.", ct);
                moved++;
            }
            return moved;
        }

        var key = OverpaymentDedupKey(facility.Id, sources.FirstOrDefault()?.CbsTransactionId, overpaid);
        if (await _repo.FindExcessCaseAsync(key, ct) is not null) return moved;
        var detected = ExcessValueCase.Detect(facility.Id, facility.FacilityReference, ExcessValueType.Overpayment, key, overpaid, facility.Currency, now,
            sourceKey: sources.FirstOrDefault() is { } s ? $"{s.Channel}:{s.CbsTransactionId}" : null, sourceTransactionReference: sourceText,
            exceptionId: exception?.Id);
        if (detected.IsFailure) return moved;
        var c = detected.Value;
        await _repo.AddExcessCaseAsync(c, ct);
        cases.Add(c);
        await AuditAsync(c, "Detected", null, null, overpaid, now,
            $"Core banking holds {overpaid:N2} more than loan {facility.FacilityReference} owed: {sourceText}. Held as a refundable credit; " +
            "the loan is not settled until the refund is done.", ct);
        await _events.ExcessAsync(facility, c, false, now, ct);
        return moved + 1;
    }

    /// <summary>
    /// One case per overpayment episode: the repayment that most recently took the loan over and what core banking holds over
    /// now. A later overpayment (another repayment), or what is left over after an earlier case's refund, is a new episode and
    /// gets its own case; the same episode read again finds the case it already has, whatever state that case is in.
    /// </summary>
    public static string OverpaymentDedupKey(Guid facilityId, long? latestOverpayingTransactionId, decimal overpaid) =>
        $"OVERPAID:{facilityId:N}:{latestOverpayingTransactionId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}:" +
        overpaid.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<bool> FollowRefundAsync(CreditFacility facility, ExcessValueCase c, FinancialPostingInstruction i, DateTime now, CancellationToken ct)
    {
        if (i.Status is PostingStatus.Confirmed && i.ExternalTransactionReference is { } cbsRef)
        {
            c.Resolve($"Refunded through core banking as transaction {cbsRef} (posting {i.Reference}).", now);
            await AuditAsync(c, "Resolved", ExcessCaseStatus.Executing, null, c.Amount, now, c.ResolutionNote, ct);
            await _events.ExcessAsync(facility, c, true, now, ct);
            return true;
        }
        if (i.Status is PostingStatus.Failed || i.Status == PostingStatus.Rejected && !i.IsInFlight)
        {
            c.ExecutionFailed($"Refund posting {i.Reference} is {i.Status}: {i.StatusReason}. Nothing was refunded; propose the refund again for a fresh approval and posting.", now);
            await AuditAsync(c, RefundFailedAction, ExcessCaseStatus.Executing, null, null, now, c.ResolutionNote, ct);
            return true;
        }
        return false;
    }

    // ── Proposing a treatment (maker) ────────────────────────────────────────────────────────────

    /// <summary>
    /// One person proposes what to do with an excess. The approval request is raised in the LR-012 engine (a refund as
    /// Refund, anything else as Excess-value resolution; both need all four stages by the seeded matrix); the proposer can
    /// never sign it (MIX-022). An overpayment refund names the loan's open LoanOverpaid difference as its subject, so that
    /// difference alone does not hold its own approval.
    /// </summary>
    public async Task<Result<ExcessValueCase>> ProposeAsync(Guid caseId, ExcessTreatment treatment, string? note, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (!MixedRepaymentPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), MixedRepaymentPermissions.Request))
            return Result.Failure<ExcessValueCase>("You cannot propose what is done with excess value.");
        var c = await _repo.GetExcessCaseAsync(caseId, ct);
        if (c is null) return Result.Failure<ExcessValueCase>("There is no excess case with that id.");
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (facility is null || !await EnabledAsync(facility, ct))
            return Result.Failure<ExcessValueCase>("Mixed cash and grain repayment is not switched on for this loan's programme.");
        if (c.Status != ExcessCaseStatus.Open)
            return Result.Failure<ExcessValueCase>($"Case {c.Reference} is {c.Status}; a treatment is proposed only on an open case.");

        string? subject = c.Reference;
        if (c.ExcessType == ExcessValueType.Overpayment)
        {
            var exception = (await _servicing.GetExceptionsAsync(c.FacilityId, ct))
                .FirstOrDefault(x => x.Status == ServicingExceptionStatus.Open && x.ExceptionType == ServicingExceptionType.LoanOverpaid);
            if (exception is null)
                return Result.Failure<ExcessValueCase>("The overpayment is not yet in the reconciliation register. Run the loan's reconciliation first.");
            c.LinkException(exception.Id);
            subject = exception.Id.ToString();
        }
        // Check the treatment fits the case before anything is raised.
        var fits = c.CheckTreatment(treatment);
        if (fits.IsFailure) return Result.Failure<ExcessValueCase>(fits.Error);
        // A refund that failed before is retried under a fresh source, so its new approval carries a new posting.
        var source = c.Reference;
        if (treatment == ExcessTreatment.Refund && c.ExcessType == ExcessValueType.Overpayment)
        {
            var failed = (await _repo.GetAuditAsync(c.FacilityId, ct)).Count(a => a.EntityId == c.Id && a.Action == RefundFailedAction);
            source = c.RefundSourceKey(failed);
        }

        var raised =await _raise.Handle(new CreateApprovalRequestCommand(ActionFor(treatment), c.FacilityId, null, c.Amount,
            $"{treatment} of {c.ExcessType.ToString().ToLowerInvariant()} excess {c.Reference} ({c.Amount:N2} {c.Currency}). {note}".Trim(),
            userId, userName, null, source, null, subject, c.CorrelationId, $"XS-{c.Id:N}-{c.Version}"), ct);
        if (!raised.IsSuccess) return Result.Failure<ExcessValueCase>(raised.Error ?? "The approval request could not be raised.");

        // The approval handler saved its own row; read the case again in case that save reset what this context tracked.
        c = (await _repo.GetExcessCaseAsync(caseId, ct))!;
        var proposed = c.Propose(treatment, raised.Data!.Id, userId, userName, Now);
        if (proposed.IsFailure) return Result.Failure<ExcessValueCase>(proposed.Error);
        await AuditAsync(c, "Proposed", ExcessCaseStatus.Open, userName, c.Amount, Now,
            $"{treatment} proposed; approval {raised.Data.Reference} raised. {note}".Trim(), ct, userId);
        return await _repo.TrySaveAsync(ct)
            ? Result.Success(c)
            : Result.Failure<ExcessValueCase>("Someone else changed the case at the same moment; read it again.");
    }

    // ── Carrying out an approved treatment ───────────────────────────────────────────────────────

    /// <summary>
    /// Carries out the treatment once every stage approved it. A refund of an overpayment goes to core banking as FT-009
    /// through the posting orchestrator, which checks the approval itself (MIX-023), claims it once and never refunds more
    /// than core banking holds over; the case resolves when core banking confirms it. A treatment that moves no money
    /// (suspense, unapplied, advance) is recorded once the approval gate finds the approval complete and it is claimed.
    /// </summary>
    public async Task<Result<ExcessValueCase>> ExecuteAsync(FinancialPostingOrchestrator orchestrator, Guid caseId, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (!MixedRepaymentPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), MixedRepaymentPermissions.Execute))
            return Result.Failure<ExcessValueCase>("You cannot carry out excess treatments.");
        var c = await _repo.GetExcessCaseAsync(caseId, ct);
        if (c is null) return Result.Failure<ExcessValueCase>("There is no excess case with that id.");
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (facility is null || !await EnabledAsync(facility, ct))
            return Result.Failure<ExcessValueCase>("Mixed cash and grain repayment is not switched on for this loan's programme.");
        if (c.Status == ExcessCaseStatus.Resolved) return Result.Success(c);
        if (c.ApprovalRequestId is not { } approvalId || c.Treatment is not { } treatment)
            return Result.Failure<ExcessValueCase>($"Case {c.Reference} has no approved treatment. Nothing is done without one.");
        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        if (approval is null || approval.Status != ApprovalRequestStatus.Approved)
            return Result.Failure<ExcessValueCase>($"The treatment's approval is {approval?.Status.ToString().ToLowerInvariant() ?? "missing"}, not approved. Nothing was done.");
        if (c.Status == ExcessCaseStatus.TreatmentProposed)
            c.MarkApproved(approval.Version, Now);

        if (treatment == ExcessTreatment.Refund && c.ExcessType == ExcessValueType.Overpayment)
        {
            if (c.PostingInstructionId is { } existingId && await _postings.GetAsync(existingId, ct) is { } existing)
            {
                // Already with the orchestrator: follow it. A refund that failed for good reopens the case for a fresh try.
                if (c.Status == ExcessCaseStatus.Executing && await FollowRefundAsync(facility, c, existing, Now, ct))
                    await _repo.TrySaveAsync(ct);
                return c.Status == ExcessCaseStatus.Open
                    ? Result.Failure<ExcessValueCase>(c.ResolutionNote ?? $"Refund posting {existing.Reference} failed; propose the refund again.")
                    : Result.Success(c);
            }
            var draft = new PostingInstructionDraft(FinancialTransactionType.RefundOrExcess, PostingSourceSystem.Crms, approval.SourceTransactionId ?? c.Reference, facility.Id,
                facility.FacilityReference, ApprovalProgrammes.Of(facility), facility.BorrowerPartyId, c.Amount, c.Currency, CreditFacility.BankDate(Now),
                approvalId, approval.Version, Narrative: $"Refund of overpayment {c.Reference}");
            await _repo.TrySaveAsync(ct);
            var submitted = await orchestrator.SubmitAsync(draft, userId, userName, c.CorrelationId, ct);
            if (submitted.IsFailure) return Result.Failure<ExcessValueCase>(submitted.Error);
            c = (await _repo.GetExcessCaseAsync(caseId, ct))!;
            var started = c.StartExecution(submitted.Value.Id, Now);
            if (started.IsFailure) return Result.Failure<ExcessValueCase>(started.Error);
            await AuditAsync(c, "RefundSent", ExcessCaseStatus.Approved, userName, c.Amount, Now,
                $"Refund posting {submitted.Value.Reference} ({submitted.Value.Rule.Code}) raised from approval {approval.Reference} v{approval.Version}.", ct, userId);
            if (!await _repo.TrySaveAsync(ct))
                return Result.Failure<ExcessValueCase>("Someone else changed the case at the same moment; read it again.");

            var sent = await orchestrator.SendAsync(submitted.Value.Id, ct);
            c = (await _repo.GetExcessCaseAsync(caseId, ct))!;
            if (sent.IsSuccess && await _postings.GetAsync(submitted.Value.Id, ct) is { } i && await FollowRefundAsync(facility, c, i, Now, ct))
                await _repo.TrySaveAsync(ct);
            return Result.Success(c);
        }

        if (treatment == ExcessTreatment.Refund)
            return Result.Failure<ExcessValueCase>(
                "This cash never reached the loan: its refund is paid out of the collection route's suspense (CRMS-LR-010) under this approval, " +
                "and recorded here with that payment's reference.");

        // A treatment that moves no money: the gate checks the approval itself and it is used once.
        var key = $"EXCESS:{c.Id:N}";
        var verdict = await _gate.VerifyAsync(approvalId, approval.Version, c.Amount, c.FacilityId, ApprovalActionType.ExcessValueResolution, ct, key);
        if (!verdict.IsEligible)
            return Result.Failure<ExcessValueCase>($"The approval does not allow it ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}");
        var claimed = await _gate.ClaimExecutionAsync(approvalId, approval.Version, key, ct);
        if (claimed.IsFailure) return Result.Failure<ExcessValueCase>(claimed.Error);
        c = (await _repo.GetExcessCaseAsync(caseId, ct))!;
        if (c.Status == ExcessCaseStatus.TreatmentProposed) c.MarkApproved(approval.Version, Now);
        c.Resolve($"{treatment} under approval {approval.Reference} v{approval.Version}.", Now);
        await AuditAsync(c, "Resolved", ExcessCaseStatus.Approved, userName, c.Amount, Now, c.ResolutionNote, ct, userId);
        await _events.ExcessAsync(facility, c, true, Now, ct);
        return await _repo.TrySaveAsync(ct)
            ? Result.Success(c)
            : Result.Failure<ExcessValueCase>("Someone else changed the case at the same moment; read it again.");
    }

    /// <summary>
    /// An approved cash refund or suspense move carried out by the collection route (CRMS-LR-010), recorded here with its
    /// reference so the case, and with it the loan's settlement, can close.
    /// </summary>
    public async Task<Result<ExcessValueCase>> RecordCarriedOutAsync(Guid caseId, string reference, Guid userId, string userName, CancellationToken ct = default)
    {
        if (!MixedRepaymentPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), MixedRepaymentPermissions.Execute))
            return Result.Failure<ExcessValueCase>("You cannot carry out excess treatments.");
        if (string.IsNullOrWhiteSpace(reference)) return Result.Failure<ExcessValueCase>("Give the reference of the payment that carried it out.");
        var c = await _repo.GetExcessCaseAsync(caseId, ct);
        if (c is null) return Result.Failure<ExcessValueCase>("There is no excess case with that id.");
        if (c.ExcessType != ExcessValueType.Cash || c.Status != ExcessCaseStatus.Approved)
            return Result.Failure<ExcessValueCase>($"Case {c.Reference} is {c.ExcessType} and {c.Status}; only an approved cash case is closed this way.");
        if (c.ProposedByUserId == userId)
            return Result.Failure<ExcessValueCase>("The person who proposed the treatment cannot record it as done.");
        c.Resolve($"Carried out by the collection route: {reference.Trim()}.", Now);
        await AuditAsync(c, "Resolved", ExcessCaseStatus.Approved, userName, c.Amount, Now, c.ResolutionNote, ct, userId);
        if (await _facilities.GetByIdAsync(c.FacilityId, ct) is { } f) await _events.ExcessAsync(f, c, true, Now, ct);
        return await _repo.TrySaveAsync(ct) ? Result.Success(c) : Result.Failure<ExcessValueCase>("Someone else changed the case at the same moment.");
    }

    private Task AuditAsync(ExcessValueCase c, string action, ExcessCaseStatus? from, string? actor, decimal? amount, DateTime at, string? note,
        CancellationToken ct, Guid? userId = null) =>
        _repo.AddAuditAsync(new MixedRepaymentAudit(c.FacilityId, MixedRepaymentAudit.ExcessCaseEntity, c.Id, action, from?.ToString(), c.Status.ToString(),
            amount, actor ?? Actor, userId, at, c.CorrelationId, note), ct);
}
