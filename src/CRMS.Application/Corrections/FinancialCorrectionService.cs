using System.Security.Cryptography;
using System.Text;
using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Grain;
using CRMS.Application.Posting;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Corrections;

/// <summary>What one worker pass did.</summary>
public sealed record CorrectionWorkCounts(int Approved, int Refused, int Cancelled, int Raised, int Confirmed, int Completed, int Failed, int Held);

/// <summary>
/// The correction orchestrator (CRMS-LR-014, CRMSQA#18). It never posts and never changes an original: a cancellation stops a
/// money action that has not reached core banking through that action's own lifecycle; a reversal or an interest or charge
/// correction is a new, approved, compensating posting carried out by the LR-013 posting orchestrator, confirmed only by
/// reading core banking back, and reconciled against core banking's GL and the CRMS's record.
/// <list type="number">
/// <item>Stage A/B (<see cref="RequestReversalAsync"/>, <see cref="RequestCancellationAsync"/>): who asks, why, on what evidence,
/// and whether the original is eligible, checked against core banking now. The request holds its slot in the database (one live
/// reversal per original and revision; one live cancellation per thing cancelled) before anything else.</item>
/// <item>Stage C: the LR-012 approval, raised and submitted for the requester, decided by the stages the matrix names (reversal,
/// adjustment and settlement correction: all four by default); the requester can decide none.</item>
/// <item>Stage D to H (<see cref="StepAsync"/>): the durable reversal instruction raised once under the correction's reference,
/// sent, resolved and reconciled by the orchestrator; an unknown outcome is read back, never raised again under a new identity;
/// once confirmed, the downstream records follow (grain held, excess reassessed, a settled facility reopened, the exception
/// moved on), each once.</item>
/// </list>
/// Everything is behind FinancialReversalEnabled, off by default.
/// </summary>
public class FinancialCorrectionService
{
    public const string Actor = "Correction workflow";
    public const string EvidenceContainer = "correction-evidence";
    public const long MaxEvidenceBytes = 20 * 1024 * 1024;

    private readonly IFinancialCorrectionRepository _corrections;
    private readonly IFinancialPostingRepository _postings;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalGate _gate;
    private readonly IFinancialSwitches _switches;
    private readonly ILoanServicingRepository _servicing;
    private readonly IFineractDirectService _cbs;
    private readonly IRoleRepository _roles;
    private readonly FinancialPostingOrchestrator _orchestrator;
    private readonly ReversalEligibilityService _reversalEligibility;
    private readonly CancellationEligibilityService _cancellationEligibility;
    private readonly CreateApprovalRequestHandler _create;
    private readonly AddApprovalEvidenceHandler _evidence;
    private readonly SubmitApprovalRequestHandler _submit;
    private readonly ILogger<FinancialCorrectionService> _logger;
    private readonly TimeProvider _clock;
    private readonly IRepaymentReservationRepository? _reservationRepo;
    private readonly RepaymentReservationService? _reservations;
    private readonly GrainOffsetService? _grain;
    private readonly ExcessValueService? _excess;

    public FinancialCorrectionService(
        IFinancialCorrectionRepository corrections, IFinancialPostingRepository postings, ICreditFacilityRepository facilities, IApprovalRepository approvals,
        IApprovalGate gate, IFinancialSwitches switches, ILoanServicingRepository servicing, IFineractDirectService cbs, IRoleRepository roles,
        FinancialPostingOrchestrator orchestrator, ReversalEligibilityService reversalEligibility, CancellationEligibilityService cancellationEligibility,
        CreateApprovalRequestHandler create, AddApprovalEvidenceHandler evidence, SubmitApprovalRequestHandler submit,
        ILogger<FinancialCorrectionService> logger, TimeProvider? clock = null,
        IRepaymentReservationRepository? reservationRepo = null, RepaymentReservationService? reservations = null,
        GrainOffsetService? grain = null, ExcessValueService? excess = null)
    {
        _corrections = corrections;
        _postings = postings;
        _facilities = facilities;
        _approvals = approvals;
        _gate = gate;
        _switches = switches;
        _servicing = servicing;
        _cbs = cbs;
        _roles = roles;
        _orchestrator = orchestrator;
        _reversalEligibility = reversalEligibility;
        _cancellationEligibility = cancellationEligibility;
        _create = create;
        _evidence = evidence;
        _submit = submit;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _reservationRepo = reservationRepo;
        _reservations = reservations;
        _grain = grain;
        _excess = excess;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private async Task<IReadOnlyList<string>> RolesOf(Guid userId, CancellationToken ct) =>
        (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();

    private async Task<bool> SwitchOnAsync(CreditFacility f, CancellationToken ct) =>
        await _switches.IsOnAsync(FinancialSwitchNames.FinancialReversalEnabled, SwitchProgrammes.Of(f), f.ProductCode, ct);

    private const string SwitchOff = "Financial reversals and corrections are switched off for this programme (Admin > Financial Controls).";

    // ── Stage A, B, C: a reversal ────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<CorrectionDto>> RequestReversalAsync(RequestReversalCommand c, CancellationToken ct = default)
    {
        if (c.UserId == Guid.Empty) return Fail("Sign in again to ask for a reversal.");
        // REV-018: only the roles that may ask; an administrator role gives nothing.
        if (!CorrectionPermissions.Has(await RolesOf(c.UserId, ct), CorrectionPermissions.RequestReversal))
            return Fail("Only Financial Control, GM Finance or a disbursement officer can ask for a reversal.");
        if (string.IsNullOrWhiteSpace(c.Reason)) return Fail("Say why the reversal is needed; the reason is kept with it.");
        var evidenceCheck = CheckEvidence(c.Evidence);
        if (evidenceCheck is not null) return Fail(evidenceCheck);
        var key = string.IsNullOrWhiteSpace(c.IdempotencyKey) ? $"REV:{c.FacilityId:N}:{c.OriginalInstructionId?.ToString("N") ?? c.CbsTransactionId?.ToString()}:{Guid.NewGuid():N}" : c.IdempotencyKey.Trim();
        if (await _corrections.FindByKeyAsync(key, ct) is { } same)
            return ApplicationResult<CorrectionDto>.Success(CorrectionDto.From(same));

        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (facility is null) return Fail("There is no facility with that id.");
        if (!await SwitchOnAsync(facility, ct)) return Fail(SwitchOff);

        var e = await _reversalEligibility.CheckAsync(new ReversalQuery(c.FacilityId, c.OriginalInstructionId, c.CbsTransactionId, c.Amount,
            c.BorrowerId, c.Programme), ct);
        if (!e.Eligible) return Fail(string.Join(" ", e.Problems));
        var subject = await SubjectAsync(c.SubjectExceptionId, facility, ct);
        if (subject.Error is not null) return Fail(subject.Error);

        var created = FinancialCorrectionRequest.Create(new CorrectionDraft(CorrectionKind.Reversal, e.Classification, c.ReasonCode, c.Reason,
            facility.Id, facility.FacilityReference, e.Programme, e.BorrowerId, e.Currency, c.Amount, e.OriginalInstructionId, null, e.CbsLoanId,
            e.RootCbsTransactionId, e.TargetCbsTransactionId, e.OriginalTransactionType, e.OriginalReference, e.OriginalAmount, e.ConfirmedReversed,
            e.PendingReversed, e.ReplacementAmount, e.Revision, c.SubjectExceptionId, c.SourceKind, c.SourceReference, Fingerprint(c.Evidence), key,
            c.UserId, c.UserName, c.CorrelationId), Now);
        if (created.IsFailure) return Fail(created.Error);
        var correction = created.Value;
        foreach (var note in e.Notes) correction.Note("Eligibility", Actor, Now, note);
        return await RaiseAsync(correction, ApprovalActionType.Reversal, c.Amount, e.TargetCbsTransactionId!.Value.ToString(),
            $"Reverse {c.Amount:N2} {e.Currency} of {e.OriginalReference} (core banking {e.TargetCbsTransactionId}) on {facility.FacilityReference}" +
            (e.ReplacementAmount is { } rest ? $", leaving {rest:N2}" : "") + $". {c.ReasonCode}: {c.Reason.Trim()}", c.Evidence, c.UserId, c.UserName, subject.Exception, ct);
    }

    // ── Stage A, B, C: a cancellation ────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<CorrectionDto>> RequestCancellationAsync(RequestCancellationCommand c, CancellationToken ct = default)
    {
        if (c.UserId == Guid.Empty) return Fail("Sign in again to ask for a cancellation.");
        if (!CorrectionPermissions.Has(await RolesOf(c.UserId, ct), CorrectionPermissions.RequestCancellation))
            return Fail("Only Financial Control, GM Finance or a disbursement officer can ask for a cancellation.");
        if (string.IsNullOrWhiteSpace(c.Reason)) return Fail("Say why it is cancelled; the reason is kept with the original.");
        var evidenceCheck = CheckEvidence(c.Evidence);
        if (evidenceCheck is not null) return Fail(evidenceCheck);
        var key = string.IsNullOrWhiteSpace(c.IdempotencyKey) ? $"CANC:{c.InstructionId?.ToString("N") ?? c.ApprovalRequestId?.ToString("N")}:{Guid.NewGuid():N}" : c.IdempotencyKey.Trim();
        if (await _corrections.FindByKeyAsync(key, ct) is { } same)
            return ApplicationResult<CorrectionDto>.Success(CorrectionDto.From(same));

        var e = await _cancellationEligibility.CheckAsync(c.InstructionId, c.ApprovalRequestId, ct);
        if (!e.Eligible) return Fail(string.Join(" ", e.Problems));
        var facility = await _facilities.GetByIdAsync(e.FacilityId, ct);
        if (facility is null) return Fail("The facility was not found.");
        if (!await SwitchOnAsync(facility, ct)) return Fail(SwitchOff);
        var subject = await SubjectAsync(c.SubjectExceptionId, facility, ct);
        if (subject.Error is not null) return Fail(subject.Error);

        var created = FinancialCorrectionRequest.Create(new CorrectionDraft(CorrectionKind.Cancellation, e.Classification, c.ReasonCode, c.Reason,
            facility.Id, facility.FacilityReference, e.Programme, facility.BorrowerPartyId, e.Currency, e.Amount, e.InstructionId,
            e.InstructionId is null ? e.ApprovalRequestId : null, facility.CbsLoanId, null, null, e.OriginalTransactionType, e.OriginalReference,
            e.Amount, 0, 0, null, 0, c.SubjectExceptionId, e.InstructionId is null ? "Approval" : "Posting", e.OriginalReference, Fingerprint(c.Evidence),
            key, c.UserId, c.UserName), Now);
        if (created.IsFailure) return Fail(created.Error);
        var correction = created.Value;
        correction.Note("Eligibility", Actor, Now, $"{e.OriginalReference} is {e.CurrentStatus}: never sent to core banking.");
        return await RaiseAsync(correction, ApprovalActionType.CorrectionCancellation, e.Amount, e.OriginalReference,
            $"Cancel {e.OriginalTransactionType} {e.OriginalReference} of {e.Amount:N2} {e.Currency} on {facility.FacilityReference} before it reaches core banking. " +
            $"{c.ReasonCode}: {c.Reason.Trim()}", c.Evidence, c.UserId, c.UserName, subject.Exception, ct);
    }

    // ── Interest and charge corrections (§11) ────────────────────────────────────────────────────

    public async Task<ApplicationResult<CorrectionDto>> RequestAdjustmentAsync(RequestAdjustmentCorrectionCommand c, CancellationToken ct = default)
    {
        if (c.Kind is not (CorrectionKind.InterestCorrection or CorrectionKind.ChargeCorrection))
            return Fail("Only an interest or charge correction is made this way.");
        if (c.UserId == Guid.Empty) return Fail("Sign in again to ask for a correction.");
        if (!CorrectionPermissions.Has(await RolesOf(c.UserId, ct), CorrectionPermissions.RequestCorrection))
            return Fail("Only Financial Control or GM Finance can ask for an interest or charge correction.");
        if (string.IsNullOrWhiteSpace(c.Reason)) return Fail("Say what was wrong; the reason is kept with the correction.");
        var evidenceCheck = CheckEvidence(c.Evidence);
        if (evidenceCheck is not null) return Fail(evidenceCheck);
        var key = string.IsNullOrWhiteSpace(c.IdempotencyKey) ? $"ADJ:{c.FacilityId:N}:{c.OriginalReference}:{Guid.NewGuid():N}" : c.IdempotencyKey.Trim();
        if (await _corrections.FindByKeyAsync(key, ct) is { } same)
            return ApplicationResult<CorrectionDto>.Success(CorrectionDto.From(same));
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (facility is null) return Fail("There is no facility with that id.");
        if (!await SwitchOnAsync(facility, ct)) return Fail(SwitchOff);
        if (facility.CbsLoanId is null) return Fail($"Facility {facility.FacilityReference} has no core banking loan.");
        var original = await FindAdjustedOriginalAsync(facility, c.Kind, c.OriginalReference.Trim(), ct);
        if (original.Error is not null) return Fail(original.Error);
        var subject = await SubjectAsync(c.SubjectExceptionId, facility, ct);
        if (subject.Error is not null) return Fail(subject.Error);
        var live = (await _corrections.GetForFacilityAsync(facility.Id, ct))
            .FirstOrDefault(x => x.Kind == c.Kind && x.OriginalReference == original.Reference && x.Status is not (CorrectionStatus.Rejected
                or CorrectionStatus.Withdrawn or CorrectionStatus.Failed));
        if (live is not null) return Fail($"{original.Reference} already has correction {live.Reference} ({live.Status}); it is never compensated twice.");

        var created = FinancialCorrectionRequest.Create(new CorrectionDraft(c.Kind, CorrectionClassification.ConfirmedReversal, c.ReasonCode, c.Reason,
            facility.Id, facility.FacilityReference, ApprovalProgrammes.Of(facility), facility.BorrowerPartyId, facility.Currency, c.Amount, original.InstructionId,
            null, facility.CbsLoanId, original.CbsTransactionId, original.CbsTransactionId, original.Type, original.Reference, original.Amount, 0, 0, null, 0,
            c.SubjectExceptionId, c.Kind.ToString(), original.Reference, Fingerprint(c.Evidence), key, c.UserId, c.UserName), Now);
        if (created.IsFailure) return Fail(created.Error);
        return await RaiseAsync(created.Value, ApprovalActionType.Adjustment, c.Amount, original.Reference,
            $"{(c.Kind == CorrectionKind.InterestCorrection ? "Interest" : "Charge")} correction of {c.Amount:N2} {facility.Currency} on {facility.FacilityReference} " +
            $"for {original.Reference} ({original.Amount:N2}), as an adjustment; the original is not rewritten. {c.ReasonCode}: {c.Reason.Trim()}",
            c.Evidence, c.UserId, c.UserName, subject.Exception, ct);
    }

    private sealed record AdjustedOriginal(string? Error, string Reference, string Type, decimal Amount, Guid? InstructionId, long? CbsTransactionId);

    /// <summary>The interest posting or charge being corrected: a CRMS posting reference, or a core banking transaction or charge id.</summary>
    private async Task<AdjustedOriginal> FindAdjustedOriginalAsync(CreditFacility facility, CorrectionKind kind, string reference, CancellationToken ct)
    {
        var instructions = await _postings.GetForFacilityAsync(facility.Id, ct);
        var wanted = kind == CorrectionKind.InterestCorrection ? FinancialTransactionType.InterestPosting : FinancialTransactionType.Charge;
        if (instructions.FirstOrDefault(i => i.Reference == reference || i.Id.ToString() == reference || i.ExternalTransactionReference == reference) is { } i)
        {
            if (i.TransactionType != wanted)
                return new($"{i.Reference} is {i.Rule.Code} {i.Rule.Label}, not {FinancialTransactionTypes.Of(wanted).Label}.", "", "", 0, null, null);
            if (i.Status is not (PostingStatus.Confirmed or PostingStatus.Reversed))
                return new($"{i.Reference} is {i.Status}; only what core banking confirmed is corrected.", "", "", 0, null, null);
            return new(null, i.Reference, i.Rule.Code, i.Amount, i.Id, long.TryParse(i.ExternalTransactionReference, out var t) ? t : null);
        }
        if (!long.TryParse(reference, out var id))
            return new($"Nothing on {facility.FacilityReference} is called {reference}. Name the posting, or core banking's transaction or charge id.", "", "", 0, null, null);
        if (kind == CorrectionKind.InterestCorrection)
        {
            var ev = (await _servicing.GetEventsAsync(facility.Id, ct)).FirstOrDefault(e => e.CbsTransactionId == id && e.Revision == 0);
            if (ev is null)
                return new($"Transaction {id} is not in the CRMS's record of {facility.FacilityReference}.", "", "", 0, null, null);
            var interest = ev.InterestPortion > 0 ? ev.InterestPortion : ev.Amount;
            return new(null, $"CBS {id}", "CBS interest", interest, null, id);
        }
        var charges = await _cbs.GetLoanChargesAsync(facility.CbsLoanId!.Value, ct);
        if (charges.IsFailure) return new($"Core banking's charges could not be read: {charges.Error}", "", "", 0, null, null);
        var charge = charges.Value.FirstOrDefault(x => x.Id == id);
        return charge is null
            ? new($"Charge {id} is not on loan {facility.CbsLoanId}.", "", "", 0, null, null)
            : new(null, $"CBS charge {id}", "CBS charge", charge.Amount, null, null);
    }

    // ── RC-007: a metadata correction ────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<CorrectionDto>> RecordAdministrativeAsync(RecordAdministrativeCorrectionCommand c, CancellationToken ct = default)
    {
        if (c.UserId == Guid.Empty) return Fail("Sign in again to record a correction.");
        if (!CorrectionPermissions.Has(await RolesOf(c.UserId, ct), CorrectionPermissions.RequestCorrection))
            return Fail("Only Financial Control or GM Finance can record a correction.");
        if (string.IsNullOrWhiteSpace(c.Field) || string.IsNullOrWhiteSpace(c.NewValue) || string.IsNullOrWhiteSpace(c.Reason))
            return Fail("Name the field, the corrected value and the reason.");
        var key = string.IsNullOrWhiteSpace(c.IdempotencyKey) ? $"ADMIN:{c.FacilityId:N}:{Guid.NewGuid():N}" : c.IdempotencyKey.Trim();
        if (await _corrections.FindByKeyAsync(key, ct) is { } same)
            return ApplicationResult<CorrectionDto>.Success(CorrectionDto.From(same));
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (facility is null) return Fail("There is no facility with that id.");
        if (!await SwitchOnAsync(facility, ct)) return Fail(SwitchOff);
        var created = FinancialCorrectionRequest.Create(new CorrectionDraft(CorrectionKind.AdministrativeCorrection, CorrectionClassification.AdministrativeCorrection,
            CorrectionReasonCode.OperatorError, $"{c.Field.Trim()}: '{c.PreviousValue}' corrected to '{c.NewValue.Trim()}'. {c.Reason.Trim()}", facility.Id,
            facility.FacilityReference, ApprovalProgrammes.Of(facility), facility.BorrowerPartyId, facility.Currency, 0, null, null, facility.CbsLoanId, null, null,
            "Metadata", c.OriginalReference.Trim(), 0, 0, 0, null, 0, null, "Metadata", c.OriginalReference.Trim(), null, key, c.UserId, c.UserName), Now);
        if (created.IsFailure) return Fail(created.Error);
        created.Value.Note("NotPosted", c.UserName, Now, "A metadata correction: nothing is sent to core banking and no balance changes (RC-007).");
        await _corrections.AddAsync(created.Value, ct);
        return await _corrections.TrySaveAsync(ct)
            ? ApplicationResult<CorrectionDto>.Success(CorrectionDto.From(created.Value))
            : Fail("The correction could not be saved; try again.");
    }

    // ── The approval, for the requester ──────────────────────────────────────────────────────────

    private async Task<ApplicationResult<CorrectionDto>> RaiseAsync(FinancialCorrectionRequest correction, ApprovalActionType action, decimal amount,
        string originalReference, string description, IReadOnlyList<CorrectionEvidenceFile> evidence, Guid userId, string userName,
        ServicingReconciliationException? subject, CancellationToken ct)
    {
        // The slot first: of two requests for the same original and revision, the database lets one in (REV-005, REV-007).
        await _corrections.AddAsync(correction, ct);
        if (!await _corrections.TrySaveAsync(ct))
            return Fail(correction.Kind == CorrectionKind.Cancellation
                ? "Another cancellation of it was raised at the same moment; that one stands."
                : "Another correction of the same original was raised at the same moment; that one stands. Nothing more is reversed.");
        var correctionId = correction.Id;

        var created = await _create.Handle(new CreateApprovalRequestCommand(action, correction.FacilityId, null, amount, description, userId, userName, null,
            correction.Reference, originalReference, correction.SubjectExceptionId?.ToString() ?? correction.Reference, correction.CorrelationId,
            $"COR:{correction.Id:N}"), ct);
        Result<ApprovalRequest> raised;
        if (!created.IsSuccess) raised = Result.Failure<ApprovalRequest>(created.Error ?? "The approval could not be raised.");
        else
        {
            var request = await _approvals.GetRequestAsync(created.Data!.Id, ct);
            raised = request is null ? Result.Failure<ApprovalRequest>("The approval could not be read back.") : Result.Success(request);
            if (request is not null && request.Status == ApprovalRequestStatus.Draft)
            {
                foreach (var f in evidence)
                {
                    var added = await _evidence.Handle(new AddApprovalEvidenceCommand(request.Id, f.EvidenceType ?? "Correction evidence", f.FileName,
                        string.IsNullOrWhiteSpace(f.ContentType) ? "application/octet-stream" : f.ContentType, f.Content, null, userId, userName), ct);
                    if (!added.IsSuccess) { raised = Result.Failure<ApprovalRequest>(added.Error ?? "The evidence could not be attached."); break; }
                }
                if (raised.IsSuccess)
                {
                    var submitted = await _submit.Handle(new SubmitApprovalRequestCommand(request.Id, userId, userName), ct);
                    if (!submitted.IsSuccess) raised = Result.Failure<ApprovalRequest>(submitted.Error ?? "The approval could not be submitted.");
                    else raised = Result.Success((await _approvals.GetRequestAsync(request.Id, ct))!);
                }
            }
        }

        correction = (await _corrections.GetAsync(correctionId, ct))!;
        if (raised.IsFailure)
        {
            // Nothing was authorised: the request fails and lets its slot go, so it can be asked again.
            correction.Fail($"Its approval could not be raised: {raised.Error}", Actor, Now);
            await _corrections.TrySaveAsync(ct);
            return Fail(raised.Error);
        }
        var approval = raised.Value;
        correction.AttachApproval(approval.Id, approval.Reference, approval.Version, userName, Now);
        if (correction.SubjectExceptionId is { } xid && await _corrections.GetExceptionAsync(xid, ct) is { } x)
            x.LinkCorrection(correction.Id, correction.Reference, approval.Reference, userName, Now);
        if (!await _corrections.TrySaveAsync(ct))
            return Fail("Someone else changed the correction at the same moment; open it again.");
        _logger.LogInformation("Correction {Reference} ({Kind}) raised with approval {Approval}", correction.Reference, correction.Kind, approval.Reference);
        return ApplicationResult<CorrectionDto>.Success(CorrectionDto.From(correction));
    }

    /// <summary>The requester withdraws it before it is approved and carried out; its approval is cancelled with it.</summary>
    public async Task<ApplicationResult<CorrectionDto>> WithdrawAsync(Guid correctionId, Guid userId, string userName, string reason, CancellationToken ct = default)
    {
        var c = await _corrections.GetAsync(correctionId, ct);
        if (c is null) return Fail("There is no correction with that id.");
        // Once its posting is raised the correction is being carried out, whatever its status still says: it is no longer withdrawn.
        if (c.Kind is not (CorrectionKind.Cancellation or CorrectionKind.AdministrativeCorrection)
            && await _postings.FindBySourceAsync(PostingSourceSystem.Crms, c.Reference,
                c.Kind == CorrectionKind.Reversal ? FinancialTransactionType.RepaymentReversal : FinancialTransactionType.FinancialAdjustment, ct)
                is { Status: not (PostingStatus.Rejected or PostingStatus.Failed) } raised)
            return Fail($"Correction {c.Reference} already raised posting {raised.Reference} ({raised.Status}); it is being carried out and can no longer be withdrawn.");
        var w = c.Withdraw(userId, userName, reason, Now);
        if (w.IsFailure) return Fail(w.Error);
        if (c.ApprovalRequestId is { } aid && await _approvals.GetRequestAsync(aid, ct) is { IsOpen: true } a)
            a.Cancel(userId, userName, $"Correction {c.Reference} withdrawn: {reason.Trim()}", Now);
        return await _corrections.TrySaveAsync(ct)
            ? ApplicationResult<CorrectionDto>.Success(CorrectionDto.From(c))
            : Fail("Someone else changed the correction at the same moment; open it again.");
    }

    // ── Stage D to H: the worker ─────────────────────────────────────────────────────────────────

    public async Task<CorrectionWorkCounts> ProcessAsync(CancellationToken ct = default)
    {
        int approved = 0, refused = 0, cancelled = 0, raised = 0, confirmed = 0, completed = 0, failed = 0, held = 0;
        foreach (var id in await _corrections.GetIdsToWorkAsync(100, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var before = (await _corrections.GetAsync(id, ct))?.Status;
                var after = await StepAsync(id, ct);
                if (after is null || after == before) continue;
                switch (after)
                {
                    case CorrectionStatus.Approved: approved++; break;
                    case CorrectionStatus.Rejected: refused++; break;
                    case CorrectionStatus.Executing: raised++; break;
                    case CorrectionStatus.ReconciliationPending: confirmed++; break;
                    case CorrectionStatus.Completed when before is CorrectionStatus.Approved or CorrectionStatus.OnHold: cancelled++; break;
                    case CorrectionStatus.Completed: completed++; break;
                    case CorrectionStatus.Failed: failed++; break;
                    case CorrectionStatus.OnHold: held++; break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _corrections.Clear();
                _logger.LogError(ex, "Correction worker: correction {Id} could not be worked", id);
            }
        }
        return new(approved, refused, cancelled, raised, confirmed, completed, failed, held);
    }

    /// <summary>Moves one correction on as far as it can go now, and answers where it ended. Never sends anything twice.</summary>
    public async Task<CorrectionStatus?> StepAsync(Guid correctionId, CancellationToken ct = default)
    {
        var c = await _corrections.GetAsync(correctionId, ct);
        if (c is null) return null;
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (facility is null) return c.Status;

        if (c.Status == CorrectionStatus.AwaitingApproval && c.ApprovalRequestId is { } aid)
        {
            var a = await _approvals.GetRequestAsync(aid, ct);
            if (a?.Status == ApprovalRequestStatus.Approved) c.ApprovalGranted(a.Version, Actor, Now);
            else if (a?.Status is ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Cancelled)
            {
                // REV-009, §7: turned down, nothing changed; its pending amount is released with its slot.
                c.ApprovalRefused($"Approval {a.Reference} was {a.Status.ToString().ToLowerInvariant()}; nothing was changed.", Actor, Now);
                await MoveExceptionBackAsync(c, $"Correction {c.Reference} was turned down; the exception is open for another way.", ct);
            }
            if (!await _corrections.TrySaveAsync(ct)) return null;
            if (c.Status != CorrectionStatus.Approved) return c.Status;
            c = (await _corrections.GetAsync(correctionId, ct))!;
        }

        if (c.Status is CorrectionStatus.Approved or CorrectionStatus.OnHold)
        {
            if (!await SwitchOnAsync(facility, ct))
            {
                c.Hold("Waiting: " + SwitchOff, Actor, Now);
                return await _corrections.TrySaveAsync(ct) ? c.Status : null;
            }
            return c.Kind switch
            {
                CorrectionKind.Cancellation => await CancelAsync(c, facility, ct),
                CorrectionKind.Reversal or CorrectionKind.InterestCorrection or CorrectionKind.ChargeCorrection => await ExecuteAsync(c, facility, ct),
                _ => c.Status,
            };
        }

        if (c.Status is CorrectionStatus.Executing or CorrectionStatus.ReconciliationPending)
            return await FollowAsync(c.Id, ct);
        return c.Status;
    }

    /// <summary>A status inquiry (REV-008, §15 "resolve unknown outcome"): core banking is read back for the correction's posting
    /// now, and the correction follows what it finds. Never sends anything.</summary>
    public async Task<ApplicationResult<CorrectionDto>> ReadBackAsync(Guid correctionId, CancellationToken ct = default)
    {
        var c = await _corrections.GetAsync(correctionId, ct);
        if (c is null) return Fail("There is no correction with that id.");
        if (c.PostingInstructionId is { } pid)
        {
            var r = await _orchestrator.ResolveAsync(pid, ct);
            if (r.IsFailure) return Fail(r.Error);
        }
        await StepAsync(correctionId, ct);
        var after = await _corrections.GetAsync(correctionId, ct);
        return ApplicationResult<CorrectionDto>.Success(CorrectionDto.From(after!));
    }

    // ── Cancellation (§5 Stage D, E) ─────────────────────────────────────────────────────────────

    private async Task<CorrectionStatus?> CancelAsync(FinancialCorrectionRequest c, CreditFacility facility, CancellationToken ct)
    {
        var now = Now;
        FinancialPostingInstruction? i = c.OriginalInstructionId is { } iid ? await _postings.GetAsync(iid, ct) : null;
        var target = c.OriginalApprovalRequestId is { } taid ? await _approvals.GetRequestAsync(taid, ct) : null;
        // An approval used by a posting since the request was made is cancelled at its posting.
        if (i is null && target is not null && await _postings.FindByApprovalAsync(target.Id, ct) is { } usedBy) i = usedBy;

        if (i is not null)
        {
            switch (i.Status)
            {
                case PostingStatus.Sending or PostingStatus.Sent or PostingStatus.Unknown:
                    // RC-002, REV-002: it went to core banking first; it is not cancelled as though unposted.
                    c.Hold($"Posting {i.Reference} reached core banking before the cancellation could stop it ({i.Status}); it waits for core banking's " +
                           "answer to be established, then is reversed if it posted.", Actor, now);
                    return await _corrections.TrySaveAsync(ct) ? c.Status : null;
                case PostingStatus.Confirmed or PostingStatus.Reversed:
                    c.Fail($"Posting {i.Reference} is in core banking ({i.ExternalTransactionReference}); it is corrected by a reversal, not a cancellation.", Actor, now);
                    return await _corrections.TrySaveAsync(ct) ? c.Status : null;
                case PostingStatus.Rejected or PostingStatus.Failed:
                    c.Cancelled($"Posting {i.Reference} never reached core banking ({i.Status}); nothing more to stop.", Actor, now);
                    return await _corrections.TrySaveAsync(ct) ? c.Status : null;
            }
        }

        var approval = c.ApprovalRequestId is { } aid ? await _approvals.GetRequestAsync(aid, ct) : null;
        if (approval is null) return c.Status;
        var key = $"CANCEL:{c.Id:N}";
        var verdict = await _gate.VerifyAsync(approval.Id, approval.Version, approval.Amount, c.FacilityId, ApprovalActionType.CorrectionCancellation, ct, key);
        if (!verdict.IsEligible)
        {
            c.Hold($"Waiting: the cancellation's approval does not allow it yet ({verdict.Outcome}): {string.Join(" ", verdict.Problems)}", Actor, now);
            return await _corrections.TrySaveAsync(ct) ? c.Status : null;
        }
        var claimed = approval.ClaimExecution(key, Actor, now);
        if (claimed.IsFailure)
        {
            c.Hold("Waiting: " + claimed.Error, Actor, now);
            return await _corrections.TrySaveAsync(ct) ? c.Status : null;
        }

        var released = new List<string>();
        if (i is not null)
        {
            var blocked = i.Block($"Cancelled by {c.Reference} (approval {approval.Reference}): {c.Reason}", Actor, now);
            if (blocked.IsFailure)
            {
                c.Hold("Waiting: " + blocked.Error, Actor, now);
                return await _corrections.TrySaveAsync(ct) ? c.Status : null;
            }
            // Stage E: the operational reservation the posting carried is let go in the same save (MIX).
            if (_reservationRepo is not null && _reservations is not null && await _reservationRepo.FindReservationByPostingAsync(i.Id, ct) is { IsActive: true } r)
            {
                var rel = await _reservations.ReleaseAsync(r.Id, $"Posting {i.Reference} cancelled by {c.Reference}.", Actor, null, ct, save: false);
                if (rel.Ok) released.Add($"reservation #{r.Sequence} of {r.Amount:N2}");
            }
        }
        else if (target is not null)
        {
            // Stage D: the approval is voided; the workflow that raised it lets its own reservation go when it sees it cancelled.
            var voided = target.VoidByCorrection(c.Reference, approval.Reference, Actor, now);
            if (voided.IsFailure)
            {
                c.Hold("Waiting: " + voided.Error, Actor, now);
                return await _corrections.TrySaveAsync(ct) ? c.Status : null;
            }
            released.Add($"approval {target.Reference} voided");
        }
        c.Cancelled($"Cancelled {c.OriginalReference}; the original and its reason are kept." +
                    (released.Count > 0 ? " Released: " + string.Join(", ", released) + "." : " Nothing was reserved for it."), Actor, now);
        if (c.SubjectExceptionId is { } xid && await _corrections.GetExceptionAsync(xid, ct) is { } x)
            x.RecordResolutionAction($"Cancelled by {c.Reference} before reaching core banking.");
        if (!await _corrections.TrySaveAsync(ct)) return null;
        return CorrectionStatus.Completed;
    }

    // ── Reversal and adjustment (§6 Stage D to H) ────────────────────────────────────────────────

    private async Task<CorrectionStatus?> ExecuteAsync(FinancialCorrectionRequest c, CreditFacility facility, CancellationToken ct)
    {
        var now = Now;
        if (c.PostingInstructionId is null)
        {
            // The durable instruction, raised once under the correction's own reference: a second pass finds it again.
            var existing = await _postings.FindBySourceAsync(PostingSourceSystem.Crms, c.Reference,
                c.Kind == CorrectionKind.Reversal ? FinancialTransactionType.RepaymentReversal : FinancialTransactionType.FinancialAdjustment, ct);
            FinancialPostingInstruction instruction;
            if (existing is not null) instruction = existing;
            else
            {
                var draft = await DraftAsync(c, facility, ct);
                if (draft.IsFailure)
                {
                    c.Hold("Waiting: " + draft.Error, Actor, now);
                    return await _corrections.TrySaveAsync(ct) ? c.Status : null;
                }
                var submitted = await _orchestrator.SubmitAsync(draft.Value, c.RequestedByUserId, c.RequestedByName, c.CorrelationId, ct);
                if (submitted.IsFailure)
                {
                    c = (await _corrections.GetAsync(c.Id, ct))!;
                    c.Hold("Waiting: " + submitted.Error, Actor, Now);
                    return await _corrections.TrySaveAsync(ct) ? c.Status : null;
                }
                instruction = submitted.Value;
            }
            c = (await _corrections.GetAsync(c.Id, ct))!;
            var started = c.StartExecution(instruction.Id, instruction.Reference, Actor, Now);
            if (started.IsFailure)
            {
                // Withdrawn (or turned down) while the posting was being raised: the posting is stopped here, before anything is
                // sent. Should this save lose, the orchestrator stops it before sending (CorrectionPostingHolds.StopReasonAsync).
                if (instruction.Status is PostingStatus.Draft or PostingStatus.Approved or PostingStatus.Queued
                    && instruction.Block($"Correction {c.Reference} is {c.Status.ToString().ToLowerInvariant()}: {started.Error}", Actor, Now).IsSuccess)
                    await _postings.TrySaveAsync(ct);
                _logger.LogInformation("Correction {Reference}: posting {Posting} stopped: {Error}", c.Reference, instruction.Reference, started.Error);
                return c.Status;
            }
            if (c.SubjectExceptionId is { } xid && await _corrections.GetExceptionAsync(xid, ct) is { } x)
                x.CorrectionMoved(false, c.Reference, Actor, Now);
            if (!await _corrections.TrySaveAsync(ct)) return null;
            // Stage E at once; the posting worker would send it otherwise. Whatever core banking answers, the read-back decides.
            if (instruction.Status == PostingStatus.Queued)
            {
                var sent = await _orchestrator.SendAsync(instruction.Id, ct);
                if (sent.IsFailure) _logger.LogInformation("Correction {Reference}: posting {Posting} not sent yet: {Error}", c.Reference, instruction.Reference, sent.Error);
            }
        }
        return await FollowAsync(c.Id, ct);
    }

    private async Task<Result<PostingInstructionDraft>> DraftAsync(FinancialCorrectionRequest c, CreditFacility facility, CancellationToken ct)
    {
        if (c.ApprovalRequestId is null || c.ApprovalVersion is null)
            return Result.Failure<PostingInstructionDraft>("The correction's approval is not complete.");
        if (c.Kind != CorrectionKind.Reversal)
            return Result.Success(new PostingInstructionDraft(FinancialTransactionType.FinancialAdjustment, PostingSourceSystem.Crms, c.Reference, facility.Id,
                facility.FacilityReference, ApprovalProgrammes.Of(facility), null, c.RequestedAmount, c.Currency, CreditFacility.BankDate(Now),
                c.ApprovalRequestId, c.ApprovalVersion, Narrative: $"{c.Reference}: {c.Kind} of {c.OriginalReference} ({c.ReasonCode})"));

        // Eligibility again, against core banking now: the original may have moved since it was asked (REV-007, BELONGS).
        var e = await _reversalEligibility.CheckAsync(new ReversalQuery(c.FacilityId, null, c.TargetCbsTransactionId), ct);
        var blocking = e.Problems.Where(p => !p.Contains(c.Reference, StringComparison.Ordinal)).ToList();
        if (blocking.Count > 0) return Result.Failure<PostingInstructionDraft>(string.Join(" ", blocking));
        if (e.TargetCbsTransactionId != c.TargetCbsTransactionId)
            return Result.Failure<PostingInstructionDraft>($"The transaction on the loan for this repayment is now {e.TargetCbsTransactionId}, not {c.TargetCbsTransactionId}.");
        if (e.TargetAmount != c.RequestedAmount + (c.ReplacementAmount ?? 0m))
            return Result.Failure<PostingInstructionDraft>($"Core banking holds {e.TargetAmount:N2} on transaction {c.TargetCbsTransactionId}; the reversal was approved " +
                $"for {c.RequestedAmount:N2}{(c.ReplacementAmount is { } r ? $" leaving {r:N2}" : "")}.");
        return Result.Success(new PostingInstructionDraft(FinancialTransactionType.RepaymentReversal, PostingSourceSystem.Crms, c.Reference, facility.Id,
            facility.FacilityReference, ApprovalProgrammes.Of(facility), null, c.RequestedAmount, c.Currency, CreditFacility.BankDate(Now), c.ApprovalRequestId,
            c.ApprovalVersion, ReversesInstructionId: e.TargetInstructionId, ReversesCbsTransactionId: c.TargetCbsTransactionId,
            Narrative: $"{c.Reference}: {c.ReasonCode} reversal of {c.OriginalReference}", ReplacementAmount: c.ReplacementAmount));
    }

    /// <summary>Stage F to H: the correction follows its posting. Downstream records follow a confirmed reversal once.</summary>
    private async Task<CorrectionStatus?> FollowAsync(Guid correctionId, CancellationToken ct)
    {
        var c = (await _corrections.GetAsync(correctionId, ct))!;
        if (c.PostingInstructionId is not { } pid || await _postings.GetAsync(pid, ct) is not { } i) return c.Status;
        var now = Now;
        var newlyConfirmed = false;
        switch (i.Status)
        {
            case PostingStatus.Confirmed or PostingStatus.Reversed:
                if (c.ConfirmedAt is null)
                {
                    c.Confirmed(i.ExternalTransactionReference ?? "", i.ReplacementCbsTransactionId, Actor, now);
                    await FollowUpsAsync(c, i, ct);
                    newlyConfirmed = true;
                }
                if (i.ReconciliationStatus == PostingReconciliationStatus.Reconciled)
                    c.Reconciled(Actor, now, $"Core banking ({i.ExternalTransactionReference}), its GL ({i.GlJournalReference ?? "n/a"}) and the CRMS's record agree.");
                else if (i.ReconciliationStatus == PostingReconciliationStatus.Hold)
                    c.Note("ReconciliationHold", Actor, now, $"Held: {i.StatusReason}");
                break;
            case PostingStatus.Rejected or PostingStatus.Failed when !i.IsInFlight:
                // REV-009: refused or stopped, nothing applied; the original stands and the slot is let go.
                c.Fail($"Posting {i.Reference} was {i.Status.ToString().ToLowerInvariant()}: {i.StatusReason}. The original stands unchanged.", Actor, now);
                await MoveExceptionBackAsync(c, $"Correction {c.Reference} did not go through ({i.Status}); the exception stays open.", ct);
                break;
            case PostingStatus.Unknown:
                // REV-008: never raised again under a new identity; the read-back, or two people, settle it.
                if (c.AuditTrail.All(a => a.Action != "Unknown"))
                    c.Note("Unknown", Actor, now, $"Core banking's answer to {i.Reference} was lost; it is read back, never sent again.");
                break;
        }
        if (!await _corrections.TrySaveAsync(ct)) return null;
        var status = c.Status;
        // The grain allocation and the excess cases follow once, after the correction's own confirmation is saved.
        if (newlyConfirmed)
            try { await FollowDownstreamAsync(c.Id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Correction {Reference}: a downstream record did not follow yet", c.Reference);
            }
        return status;
    }

    /// <summary>The downstream effects of a confirmed reversal (REV-008, REV-010, REV-011, REV-029), each recorded on the correction.</summary>
    private async Task FollowUpsAsync(FinancialCorrectionRequest c, FinancialPostingInstruction reversal, CancellationToken ct)
    {
        var now = Now;
        var facility = await _facilities.GetByIdAsync(c.FacilityId, ct);
        if (c.SubjectExceptionId is { } xid && await _corrections.GetExceptionAsync(xid, ct) is { } x)
            x.CorrectionMoved(true, c.Reference, Actor, now);
        if (c.Kind != CorrectionKind.Reversal || facility is null) return;

        // REV-029: a reversal on a loan recorded as settled reopens it, once core banking holds it active again.
        if (facility.Status == CreditFacilityStatus.Settled && facility.CbsLoanId is { } loanId)
        {
            var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
            if (read.IsSuccess && facility.ReopenAfterReversal(read.Value.Loan.StatusCode == ServicingReconciliationRules.CbsActive))
                c.Note("FacilityReopened", Actor, now, $"{facility.FacilityReference} was settled; core banking holds it active again, so it is reopened.");
            else
                c.Note("FacilitySettled", Actor, now, $"{facility.FacilityReference} is still recorded as settled: core banking does not hold it active. Raised for a person.");
        }
        var original = c.OriginalInstructionId is { } oid ? await _postings.GetAsync(oid, ct) : null;
        // REV-011, REV-013: a reversed grain offset's tonnes are held, never released for cash settlement by the reversal.
        if (original is not null && (original.TransactionType == FinancialTransactionType.GrainOffset || original.Component == PostingComponent.Grain))
            c.Note("GrainHeld", Actor, now, "The grain allocation is marked reversed and its tonnes held; only a separate two-person release gives them back.");
        if (original?.TransactionType == FinancialTransactionType.MixedRepayment)
            c.Note("MixedComponent", Actor, now, $"Only the {original.Component} component of {original.GroupReference} was reversed; the other stays.");
        c.Note("Compensated", Actor, now, $"Core banking confirmed the reversal as {reversal.ExternalTransactionReference}; the CRMS's record of the loan takes " +
            "it through the read-back as a compensating row, once, and the original row stays.");
    }

    /// <summary>The grain and excess follow-ups, after the correction itself is saved (each saves on its own repository).</summary>
    public async Task<int> FollowDownstreamAsync(Guid correctionId, CancellationToken ct = default)
    {
        var c = await _corrections.GetAsync(correctionId, ct);
        if (c is null || c.ConfirmedAt is null || c.Kind != CorrectionKind.Reversal) return 0;
        var done = 0;
        if (_grain is not null && c.OriginalInstructionId is { } oid && await _grain.FollowCorrectionReversalAsync(oid, ct)) done++;
        if (_excess is not null && await _facilities.GetByIdAsync(c.FacilityId, ct) is { } f)
            done += await _excess.CoordinateAsync(f, ct);
        return done;
    }

    private async Task MoveExceptionBackAsync(FinancialCorrectionRequest c, string note, CancellationToken ct)
    {
        if (c.SubjectExceptionId is { } xid && await _corrections.GetExceptionAsync(xid, ct) is { } x)
            x.RecordResolutionAction(note);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────

    private async Task<(string? Error, ServicingReconciliationException? Exception)> SubjectAsync(Guid? exceptionId, CreditFacility facility, CancellationToken ct)
    {
        if (exceptionId is not { } id) return (null, null);
        var x = await _corrections.GetExceptionAsync(id, ct);
        if (x is null) return ("There is no exception with that id.", null);
        if (x.FacilityId != facility.Id) return ($"Exception {x.DisplayReference} is on {x.FacilityReference}, not {facility.FacilityReference}.", null);
        if (x.Status != ServicingExceptionStatus.Open) return ($"Exception {x.DisplayReference} is {x.Status}; a correction settles only an open one.", null);
        return (null, x);
    }

    private static string? CheckEvidence(IReadOnlyList<CorrectionEvidenceFile>? evidence)
    {
        if (evidence is null || evidence.Count == 0) return "Attach the evidence the correction rests on (a bank advice, a statement, a portal record).";
        if (evidence.Any(e => e.Content is null || e.Content.Length == 0)) return "An evidence file is empty.";
        if (evidence.Any(e => e.Content.Length > MaxEvidenceBytes)) return "An evidence file is larger than 20 MB.";
        return null;
    }

    /// <summary>One SHA-256 over the files' own SHA-256s, in order: what the request was raised on.</summary>
    public static string? Fingerprint(IReadOnlyList<CorrectionEvidenceFile>? evidence)
    {
        if (evidence is null || evidence.Count == 0) return null;
        var lines = evidence.Select(e => Convert.ToHexString(SHA256.HashData(e.Content)).ToLowerInvariant()).OrderBy(h => h, StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).ToLowerInvariant();
    }

    private static ApplicationResult<CorrectionDto> Fail(string message) => ApplicationResult<CorrectionDto>.Failure(message);
}

/// <summary>
/// The correction workflow's hold on the posting orchestrator (CRMS-LR-014 §5): a posting whose cancellation two people are
/// deciding is not sent from under them. Neutral while FinancialReversalEnabled is off.
/// </summary>
public class CorrectionPostingHolds : IPostingHolds
{
    private readonly IFinancialCorrectionRepository _corrections;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;

    public CorrectionPostingHolds(IFinancialCorrectionRepository corrections, ICreditFacilityRepository facilities, IFinancialSwitches switches)
    {
        _corrections = corrections;
        _facilities = facilities;
        _switches = switches;
    }

    public async Task<string?> HoldReasonAsync(FinancialPostingInstruction instruction, CancellationToken ct = default)
    {
        if (await NotTakenUpAsync(instruction, ct) is { } waiting) return waiting;
        var facility = await _facilities.GetByIdAsync(instruction.FacilityId, ct);
        if (facility is null || !await _switches.IsOnAsync(FinancialSwitchNames.FinancialReversalEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
            return null;
        var pending = (await _corrections.GetForInstructionAsync(instruction.Id, ct))
            .Concat(instruction.ApprovalRequestId is { } aid ? await _corrections.GetForApprovalTargetAsync(aid, ct) : [])
            .FirstOrDefault(c => c.Kind == CorrectionKind.Cancellation && c.Status is CorrectionStatus.Requested or CorrectionStatus.AwaitingApproval
                or CorrectionStatus.Approved or CorrectionStatus.OnHold);
        return pending is null ? null : $"cancellation {pending.Reference} of this posting is {pending.Status}; it is not sent while that is decided.";
    }

    /// <summary>
    /// A correction's own posting (a reversal or adjustment raised under the correction's reference) is sent only while that
    /// correction is being carried out. Raised and not yet taken up (the worker raises it, then moves the correction on): it waits.
    /// Regardless of FinancialReversalEnabled: a switch never releases what two people stopped.
    /// </summary>
    private async Task<FinancialCorrectionRequest?> OwnerAsync(FinancialPostingInstruction instruction, CancellationToken ct) =>
        instruction.SourceSystem == PostingSourceSystem.Crms
        && instruction.TransactionType is FinancialTransactionType.RepaymentReversal or FinancialTransactionType.FinancialAdjustment
        && await _corrections.GetByReferenceAsync(instruction.SourceTransactionId, ct) is { } c
        && c.Kind is CorrectionKind.Reversal or CorrectionKind.InterestCorrection or CorrectionKind.ChargeCorrection
            ? c
            : null;

    /// <summary>
    /// A correction withdrawn, turned down or failed before it took up the posting it raised (the requester withdrew it while the
    /// worker was raising the posting): the posting is never sent, and is stopped before it reaches core banking.
    /// </summary>
    public async Task<string?> StopReasonAsync(FinancialPostingInstruction instruction, CancellationToken ct = default)
    {
        var c = await OwnerAsync(instruction, ct);
        if (c is null || c.ConfirmedAt is not null) return null;
        return c.Status is CorrectionStatus.Withdrawn or CorrectionStatus.Rejected or CorrectionStatus.Failed
            ? $"Correction {c.Reference} is {c.Status.ToString().ToLowerInvariant()}; the posting it raised is never sent."
            : null;
    }

    private async Task<string?> NotTakenUpAsync(FinancialPostingInstruction instruction, CancellationToken ct)
    {
        var c = await OwnerAsync(instruction, ct);
        return c is { Status: CorrectionStatus.Requested or CorrectionStatus.AwaitingApproval or CorrectionStatus.Approved or CorrectionStatus.OnHold }
            ? $"correction {c.Reference} is {c.Status} and has not taken this posting up yet; it is sent once the correction is carried out."
            : null;
    }
}
