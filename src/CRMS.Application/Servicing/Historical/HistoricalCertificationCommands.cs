using System.Globalization;
using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Servicing.Historical;

// Steps 4 to 9 of CRMS-LR-015 H-FLOW and certification stages A to H (H-CERT): reconstruct, find the differences, IC maker, IC
// checker, FC maker, FC checker, activate, reconcile. The four stages run in the one money approval engine (CRMS-LR-012);
// activation links the loan to its CreditFacility and posts nothing to core banking.

public static class HistoricalCertificationSteps
{
    /// <summary>A certification put forward on a snapshot that no longer holds is ended; the onboarding goes back for a new
    /// reconstruction and certification (H-MC "material change requires recertification", HIST-023).</summary>
    public static async Task SupersedeAsync(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, HistoricalFacilityOnboarding o,
        string reason, Guid? userId, string userName, CancellationToken ct)
    {
        if (o.CurrentCertificationId is { } id && await repo.GetCertificationAsync(id, ct) is { } cert && cert.Status is
                OpeningBalanceCertificationStatus.Pending or OpeningBalanceCertificationStatus.Certified)
        {
            cert.End(OpeningBalanceCertificationStatus.Superseded, reason, svc.Now);
            await svc.AuditAsync(o, "CertificationSuperseded", $"{cert.Reference}: {reason}", userId, userName, ct);
        }
        o.NeedsRecertification(reason, svc.Now);
    }

    public static string ProgrammeOf(HistoricalFacilityOnboarding o) => SwitchProgrammes.Of(o.Track, o.Programme);
}

/// <summary>
/// Reconstructs the opening balance at the cutover and reconciles it to core banking and its GL (H-FLOW steps 4 and 5, stages
/// B and C). The cutover date is the bank's two-person policy setting; nothing is reconstructed until it is set (H1). A
/// reconstruction that finds exactly what the last one found writes nothing new (HIST-029); one that finds anything different
/// is a new snapshot version, and any certification on the old one must be made again (HIST-023). Each difference is held in
/// the exception register and stops certification until the reconstruction no longer finds it or two people resolve it.
/// </summary>
public record ReconstructHistoricalOpeningBalanceCommand(Guid OnboardingId, Guid UserId, string UserName) : IRequest<ApplicationResult<HistoricalOnboardingDetailDto>>;

public class ReconstructHistoricalOpeningBalanceHandler : IRequestHandler<ReconstructHistoricalOpeningBalanceCommand, ApplicationResult<HistoricalOnboardingDetailDto>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;

    public ReconstructHistoricalOpeningBalanceHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, ICreditFacilityRepository facilities,
        IFinancialSwitches switches, IRoleRepository roles)
    {
        _repo = repo;
        _svc = svc;
        _facilities = facilities;
        _switches = switches;
        _roles = roles;
    }

    public async Task<ApplicationResult<HistoricalOnboardingDetailDto>> Handle(ReconstructHistoricalOpeningBalanceCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<HistoricalOnboardingDetailDto> Fail(string e) => ApplicationResult<HistoricalOnboardingDetailDto>.Failure(e);
        var o = await _repo.GetAsync(c.OnboardingId, ct);
        if (o is null)
            return Fail("Historical onboarding not found.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, HistoricalCertificationSteps.ProgrammeOf(o), null, ct))
            return Fail(HistoricalOnboardingSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, c.UserId, HistoricalOnboardingSteps.PreparerRoles, ct))
            return Fail("Only a Disbursement Officer, Deployment Officer, or an IC or FC maker can reconstruct an opening balance.");
        if (o.Status == HistoricalOnboardingStatus.Activated)
            return Fail("This facility is activated; its certified opening balance is never rebuilt. Use the after-activation check.");
        if (o.Status == HistoricalOnboardingStatus.HistoryOnly)
            return Fail("This is programme history only (no booked loan): there is no opening balance to reconstruct (HFC-002, HFC-006).");
        if (o.Status == HistoricalOnboardingStatus.Blocked || o.SourceId is null || string.IsNullOrWhiteSpace(o.FacId))
            return Fail("The loan's borrower is not identified. Assign its CRMS case first (HIST-004).");
        var cutover = await _svc.CutoverAsync(ct);
        if (cutover is null)
            return Fail(HistoricalOnboardingSteps.NoCutover);

        if (o.CurrentPackId is null && o.Season is not null && o.Programme is not null
            && await _repo.GetLatestPackAsync(o.FacId, o.Season, o.Programme, ct) is { } waiting)
        {
            o.AttachPack(waiting.Id, waiting.Records.Select(r => r.EopReference).FirstOrDefault(e => e is not null), _svc.Now);
            waiting.LinkOnboarding(o.Id);
        }

        var run = await _svc.RunAsync(o, cutover.Value, _facilities, ct);
        if (run.IsFailure)
            return Fail(run.Error);
        var r = run.Value.Result;
        var now = _svc.Now;

        var exceptions = await _svc.SyncExceptionsAsync(o, r.Findings,
            t => HistoricalOnboardingSteps.FoundByReconstruction(t) || t == ServicingExceptionType.HistoricalSnapshotChanged, ct);
        var blocking = HistoricalOnboardingService.Blocking(exceptions);
        var reason = blocking.Count == 0 ? null : $"{blocking.Count} difference(s) to resolve before certification.";
        var latest = (await _repo.GetSnapshotsAsync(o.Id, ct)).LastOrDefault();
        var changed = latest is null || latest.SnapshotHash != r.Hash || latest.CutoverDate != cutover.Value;
        if (changed)
        {
            if (o.Status is HistoricalOnboardingStatus.CertificationPending or HistoricalOnboardingStatus.Certified)
                await HistoricalCertificationSteps.SupersedeAsync(_repo, _svc, o,
                    "Reconstructed again with different figures or evidence: the opening balance must be certified again.", c.UserId, c.UserName, ct);
            var snapshot = HistoricalFinancialSnapshot.Take(o.Id, (latest?.SnapshotVersion ?? 0) + 1, cutover.Value, r.Watermark, run.Value.ReadAtUtc,
                o.CbsLoanId, o.Currency, r.Figures, r.Findings.Count, run.Value.Pack?.Id, run.Value.Pack?.PackHash, r.Hash, r.Attributions,
                c.UserName, o.CorrelationId);
            await _repo.AddSnapshotAsync(snapshot, ct);
            o.RecordSnapshot(snapshot.Id, cutover.Value, blocking.Count > 0, reason, now);
            await _svc.AuditAsync(o, "Reconstructed",
                $"Snapshot {snapshot.SnapshotVersion} at cutover {cutover:yyyy-MM-dd}, watermark {r.Watermark?.ToString(CultureInfo.InvariantCulture) ?? "none"}: " +
                $"opening principal {HistoricalReconstruction.Money(r.Figures.OpeningPrincipal)}, total {HistoricalReconstruction.Money(r.Figures.OpeningTotal)}, " +
                $"{r.Findings.Count} difference(s); hash {r.Hash}.", c.UserId, c.UserName, ct);
            await ClaimAsync(o, r, now, ct);
        }
        else
        {
            if (o.Status is HistoricalOnboardingStatus.Discovered or HistoricalOnboardingStatus.Held or HistoricalOnboardingStatus.ReadyForCertification)
                o.RecordSnapshot(latest!.Id, cutover.Value, blocking.Count > 0, reason, now);
            await _svc.AuditAsync(o, "ReconstructedUnchanged", $"Reconstructed again: the same figures and evidence as snapshot {latest!.SnapshotVersion} (hash {r.Hash}).",
                c.UserId, c.UserName, ct);
        }
        o.Reclassify(r.Classification, o.Status, o.StatusReason, now);

        if (!await _repo.TrySaveAsync(ct))
        {
            _svc.ForgetPending();
            return Fail("The onboarding changed while it was reconstructed (or a source record was claimed by another facility a moment ago). Reconstruct it again.");
        }
        return ApplicationResult<HistoricalOnboardingDetailDto>.Success(await HistoricalOnboardingRead.DetailAsync(_repo, o, ct));
    }

    /// <summary>Each source record this facility counts or relies on is claimed for it (H-DUP): unique, so no other facility counts
    /// the same transaction, tranche or payment (HIST-013, HIST-026).</summary>
    private async Task ClaimAsync(HistoricalFacilityOnboarding o, HistoricalReconstructionResult r, DateTime now, CancellationToken ct)
    {
        var used = r.Attributions.Where(a => a.Status is HistoricalAttributionStatus.Counted or HistoricalAttributionStatus.InformationOnly
            or HistoricalAttributionStatus.Held).ToList();
        foreach (var group in used.GroupBy(a => a.SourceSystem))
        {
            var held = (await _repo.GetClaimsAsync(group.Key, group.Select(a => a.SourceRecordId).ToList(), ct)).Select(x => x.SourceRecordId).ToHashSet();
            foreach (var a in group.Where(a => !held.Contains(a.SourceRecordId)).DistinctBy(a => a.SourceRecordId))
                await _repo.AddClaimAsync(HistoricalSourceClaim.Claim(a.SourceSystem, a.SourceRecordId, o.Id, now), ct);
        }
    }
}

/// <summary>
/// Puts the current snapshot forward for certification (stage A, the preparer): IC maker, IC checker, FC maker and FC checker
/// then decide it in the approval engine, four different people, none of them the preparer (H-MC). Only a snapshot with
/// nothing left to resolve, at the cutover still in force, can be put forward. The facility the loan will be linked to is the
/// case's one CreditFacility, made now if it does not exist (as the Wave B link does), marked under certification so it is
/// never booked; the loan is linked to it only at activation. One certification is live at a time.
/// </summary>
public record SubmitOpeningBalanceCertificationCommand(Guid OnboardingId, Guid UserId, string UserName) : IRequest<ApplicationResult<OpeningBalanceCertificationDto>>;

public class SubmitOpeningBalanceCertificationHandler : IRequestHandler<SubmitOpeningBalanceCertificationCommand, ApplicationResult<OpeningBalanceCertificationDto>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IFacilityCaseOrigins _origins;
    private readonly CreateApprovalRequestHandler _createApproval;
    private readonly SubmitApprovalRequestHandler _submitApproval;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;

    public SubmitOpeningBalanceCertificationHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, ICreditFacilityRepository facilities,
        IFacilityCaseOrigins origins, CreateApprovalRequestHandler createApproval, SubmitApprovalRequestHandler submitApproval, IFinancialSwitches switches,
        IRoleRepository roles, IUnitOfWork uow)
    {
        _repo = repo;
        _svc = svc;
        _facilities = facilities;
        _origins = origins;
        _createApproval = createApproval;
        _submitApproval = submitApproval;
        _switches = switches;
        _roles = roles;
        _uow = uow;
    }

    public async Task<ApplicationResult<OpeningBalanceCertificationDto>> Handle(SubmitOpeningBalanceCertificationCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<OpeningBalanceCertificationDto> Fail(string e) => ApplicationResult<OpeningBalanceCertificationDto>.Failure(e);
        var o = await _repo.GetAsync(c.OnboardingId, ct);
        if (o is null)
            return Fail("Historical onboarding not found.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, HistoricalCertificationSteps.ProgrammeOf(o), null, ct))
            return Fail(HistoricalOnboardingSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, c.UserId, HistoricalOnboardingSteps.PreparerRoles, ct))
            return Fail("Only a Disbursement Officer, Deployment Officer, or an IC or FC maker can put an opening balance forward for certification.");
        if (o.Status != HistoricalOnboardingStatus.ReadyForCertification || o.CurrentSnapshotId is not { } snapshotId)
            return Fail(o.Status == HistoricalOnboardingStatus.Held
                ? $"The opening balance has differences to resolve first: {o.StatusReason}"
                : $"An onboarding that is {o.Status} cannot be put forward for certification; reconstruct it first.");
        if (o.CbsLoanId is null || o.SourceId is not { } sourceId)
            return Fail("There is no booked loan to certify: an EOP or approval without a booking creates no liability (HIST-002).");
        var snapshot = await _repo.GetSnapshotAsync(snapshotId, ct);
        if (snapshot is null)
            return Fail("The snapshot cannot be found.");
        var cutover = await _svc.CutoverAsync(ct);
        if (cutover != snapshot.CutoverDate)
            return Fail("The cutover date changed since the snapshot was taken. Reconstruct the opening balance again.");
        var blocking = HistoricalOnboardingService.Blocking(await _repo.GetExceptionsAsync(o.Id, ct));
        if (blocking.Count > 0)
            return Fail($"{blocking.Count} difference(s) must be resolved first: " + string.Join("; ", blocking.Take(5).Select(x => x.ExceptionType)));

        var now = _svc.Now;
        var facility = o.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : await _facilities.GetBySourceAsync(o.Track, sourceId, o.Cycle, ct);
        if (facility is { CbsLoanId: { } held } && held != o.CbsLoanId)
            return Fail($"Facility {facility.FacilityReference} holds core banking loan {held}, not {o.CbsLoanId}. A facility holds one loan.");
        if (facility is { IsLive: true, OpeningBalanceStatus: null })
            return Fail($"Facility {facility.FacilityReference} was booked through the CRMS. It is not historical.");
        if (facility is null)
        {
            var origin = await _origins.BuildAsync(o.Track, sourceId, o.Cycle, ct: ct);
            if (origin.IsFailure)
                origin = await _origins.BuildAsync(o.Track, sourceId, o.Cycle, snapshot.ApprovedLimit > 0 ? snapshot.ApprovedLimit : snapshot.DrawnPrincipal, ct);
            if (origin.IsFailure)
                return Fail(origin.Error);
            var created = CreditFacility.Create(origin.Value);
            if (created.IsFailure)
                return Fail(created.Error);
            facility = created.Value;
            await _facilities.AddAsync(facility, ct);
        }
        facility.MarkOpeningUnderCertification();
        o.UseFacility(facility.Id, facility.FacilityReference, now);
        if (!await _repo.TrySaveAsync(ct))
            return Fail("The onboarding or its facility changed a moment ago. Reload and try again.");

        var version = (await _repo.GetCertificationsAsync(o.Id, ct)).Count + 1;
        var raised = await _createApproval.Handle(new CreateApprovalRequestCommand(
            ApprovalActionType.HistoricalOpeningCertification, facility.Id, null, snapshot.OpeningTotal,
            $"Certify the opening balance of historical loan {o.CbsLoanAccountNumber} ({o.Reference}) for FAC {o.FacId}, {o.Season}: " +
            $"principal {HistoricalReconstruction.Money(snapshot.PrincipalOutstanding)}, posted interest {HistoricalReconstruction.Money(snapshot.PostedInterestOutstanding)}, " +
            $"charges {HistoricalReconstruction.Money(snapshot.ChargesOutstanding)}, total {HistoricalReconstruction.Money(snapshot.OpeningTotal)} at {snapshot.CutoverDate:yyyy-MM-dd} " +
            $"(snapshot {snapshot.SnapshotVersion}, hash {snapshot.SnapshotHash}). Nothing is posted to core banking.",
            c.UserId, c.UserName, SourceTransactionId: snapshot.Id.ToString(), SubjectReference: $"HIST-SNAPSHOT:{snapshot.SnapshotHash}",
            CorrelationId: o.CorrelationId, IdempotencyKey: HistoricalOnboardingSteps.CertificationKey(o.Id, snapshot.SnapshotVersion, version)), ct);
        if (!raised.IsSuccess)
            return Fail(raised.Error ?? "The certification could not be raised.");
        if (!raised.Data!.AlreadyExisted)
        {
            var submitted = await _submitApproval.Handle(new SubmitApprovalRequestCommand(raised.Data.Id, c.UserId, c.UserName), ct);
            if (!submitted.IsSuccess)
                return Fail(submitted.Error ?? "The certification could not be sent for approval.");
        }

        o = (await _repo.GetAsync(c.OnboardingId, ct))!;
        var cert = OpeningBalanceCertification.Raise(o, snapshot, version, facility.Id, facility.FacilityReference, raised.Data.Id, raised.Data.Reference,
            c.UserId, c.UserName, now);
        await _repo.AddCertificationAsync(cert, ct);
        o.CertificationRaised(cert.Id, cert.Reference, now);
        await _svc.AuditAsync(o, "CertificationSubmitted",
            $"{cert.Reference} raised as approval {raised.Data.Reference} on snapshot {snapshot.SnapshotVersion} (hash {snapshot.SnapshotHash}), opening total " +
            $"{HistoricalReconstruction.Money(snapshot.OpeningTotal)}. IC maker, IC checker, FC maker and FC checker to decide.", c.UserId, c.UserName, ct);
        if (!await _repo.TrySaveAsync(ct))
        {
            _svc.ForgetPending();
            return Fail("Another certification of this opening balance is already in progress.");
        }
        return ApplicationResult<OpeningBalanceCertificationDto>.Success(OpeningBalanceCertificationDto.From(cert));
    }
}

/// <summary>
/// One certification stage (stages D to G): the IC maker recommends, the IC checker approves, the FC maker recommends, the FC
/// checker approves, each a different person by user id, none the preparer, and no administrator bypass (HIST-021, HIST-022).
/// The approval engine decides who may sign; this records each stage's decision as the IC and FC references (H-REC). Before
/// any stage is recorded the snapshot must still be the one put forward, with the same evidence pack: if anything changed,
/// the certification is superseded and must be made again (HIST-023). A refusal at any stage ends the certification.
/// </summary>
public record DecideOpeningBalanceCertificationCommand(Guid CertificationId, bool Approve, string? Reason, Guid UserId, string UserName)
    : IRequest<ApplicationResult<OpeningBalanceCertificationDto>>;

public class DecideOpeningBalanceCertificationHandler : IRequestHandler<DecideOpeningBalanceCertificationCommand, ApplicationResult<OpeningBalanceCertificationDto>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly IApprovalRepository _approvals;
    private readonly DecideApprovalHandler _decide;
    private readonly IFinancialSwitches _switches;

    public DecideOpeningBalanceCertificationHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, IApprovalRepository approvals,
        DecideApprovalHandler decide, IFinancialSwitches switches)
    {
        _repo = repo;
        _svc = svc;
        _approvals = approvals;
        _decide = decide;
        _switches = switches;
    }

    public async Task<ApplicationResult<OpeningBalanceCertificationDto>> Handle(DecideOpeningBalanceCertificationCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<OpeningBalanceCertificationDto> Fail(string e) => ApplicationResult<OpeningBalanceCertificationDto>.Failure(e);
        var cert = await _repo.GetCertificationAsync(c.CertificationId, ct);
        if (cert is null)
            return Fail("Certification not found.");
        var o = await _repo.GetAsync(cert.OnboardingId, ct);
        if (o is null)
            return Fail("Historical onboarding not found.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, HistoricalCertificationSteps.ProgrammeOf(o), null, ct))
            return Fail(HistoricalOnboardingSteps.Off);
        if (cert.Status != OpeningBalanceCertificationStatus.Pending)
            return Fail($"Certification {cert.Reference} is {cert.Status}; there is nothing to decide.");

        // HIST-023: the snapshot and its evidence pack must be the ones put forward.
        var snapshot = await _repo.GetSnapshotAsync(cert.SnapshotId, ct);
        var packHash = o.CurrentPackId is { } packId ? (await _repo.GetPackAsync(packId, ct))?.PackHash : null;
        if (o.CurrentSnapshotId != cert.SnapshotId || snapshot is null || snapshot.PackHash != packHash)
        {
            var why = "The snapshot or the portal's evidence pack changed after this certification was put forward. Reconstruct and certify again.";
            await HistoricalCertificationSteps.SupersedeAsync(_repo, _svc, o, why, c.UserId, c.UserName, ct);
            await _svc.SyncExceptionsAsync(o, [new(ServicingExceptionType.HistoricalSnapshotChanged, $"CERT:{cert.CertificationVersion}", snapshot?.PackHash ?? "",
                packHash ?? "", $"{cert.Reference}: {why}")], _ => false, ct);
            await _repo.TrySaveAsync(ct);
            return Fail(why);
        }

        var approval = await _approvals.ReadRequestAsync(cert.ApprovalRequestId, ct);
        if (approval?.CurrentStage is not { } stage)
            return Fail("The certification is not waiting for a decision in the approval engine.");
        var outcome = c.Approve
            ? ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Recommend : ApprovalDecisionOutcome.Approve
            : ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Return : ApprovalDecisionOutcome.Reject;
        var decided = await _decide.Handle(new DecideApprovalCommand(approval.Id, stage, outcome, approval.Version, c.Reason, c.UserId, c.UserName), ct);
        if (!decided.IsSuccess)
            return Fail(decided.Error ?? "The decision could not be recorded.");

        var after = await _approvals.ReadRequestAsync(approval.Id, ct);
        var decision = after?.Decisions.Where(d => d.Stage == stage && d.DeciderUserId == c.UserId).OrderBy(d => d.DecidedAt).LastOrDefault();
        cert = (await _repo.GetCertificationAsync(c.CertificationId, ct))!;
        o = (await _repo.GetAsync(cert.OnboardingId, ct))!;
        if (decision is not null)
            cert.RecordStage(stage, decision.Id);
        var now = _svc.Now;
        var label = ApprovalRoles.Label(stage);
        switch (after?.Status)
        {
            case ApprovalRequestStatus.Approved:
                cert.MarkCertified(now);
                o.CertificationEnded(true, null, now);
                await _svc.AuditAsync(o, "Certified", $"{cert.Reference} certified: IC {cert.IcApprovalReference}, FC {cert.FcApprovalReference}, " +
                                                      $"snapshot hash {cert.SnapshotHash}. {label} approved by {c.UserName}.", c.UserId, c.UserName, ct);
                break;
            case ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Returned:
                var why = $"{label} {(outcome == ApprovalDecisionOutcome.Return ? "returned" : "rejected")} it: {c.Reason?.Trim()}";
                cert.End(OpeningBalanceCertificationStatus.Rejected, why, now);
                o.CertificationEnded(false, why, now);
                await _svc.AuditAsync(o, "CertificationRefused", $"{cert.Reference}: {why}", c.UserId, c.UserName, ct);
                break;
            default:
                await _svc.AuditAsync(o, "CertificationStage", $"{cert.Reference}: {label} {outcome.ToString().ToLowerInvariant()} by {c.UserName}" +
                                                               (string.IsNullOrWhiteSpace(c.Reason) ? "." : $": {c.Reason.Trim()}"), c.UserId, c.UserName, ct);
                break;
        }
        if (!await _repo.TrySaveAsync(ct))
        {
            _svc.ForgetPending();
            return Fail("The certification changed a moment ago. Reload it.");
        }
        return ApplicationResult<OpeningBalanceCertificationDto>.Success(OpeningBalanceCertificationDto.From(cert));
    }
}

/// <summary>
/// Activates a certified historical facility (stage H, H-ACT): checks again that the certification's approval holds (the
/// approval engine's gate, used once under this onboarding's key), that the cutover is the one certified, and that a fresh
/// reconstruction gives the certified hash (the identity and the watermark included); then links the loan to the case's
/// CreditFacility exactly as core banking holds it (the Wave B link step), records the certified opening, publishes
/// FACILITY_OPENING_BALANCE_CERTIFIED and builds the facility's mirror and balance projection from core banking. Nothing is
/// posted: no disbursement, no repayment, no GL entry. Activating again finds it done and changes nothing (HIST-024); two at
/// once, only one lands (HIST-028).
/// </summary>
public record ActivateHistoricalFacilityCommand(Guid OnboardingId, Guid UserId, string UserName) : IRequest<ApplicationResult<HistoricalActivationResultDto>>;

public class ActivateHistoricalFacilityHandler : IRequestHandler<ActivateHistoricalFacilityCommand, ApplicationResult<HistoricalActivationResultDto>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalGate _gate;
    private readonly ILoanServicingSync _sync;
    private readonly ILoanServicingRepository _servicing;
    private readonly ServicingPortalEventWriter _portal;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<ActivateHistoricalFacilityHandler> _logger;

    public ActivateHistoricalFacilityHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, ICreditFacilityRepository facilities,
        IApprovalRepository approvals, IApprovalGate gate, ILoanServicingSync sync, ILoanServicingRepository servicing, ServicingPortalEventWriter portal,
        IFinancialSwitches switches, IRoleRepository roles, IUnitOfWork uow, ILogger<ActivateHistoricalFacilityHandler> logger)
    {
        _repo = repo;
        _svc = svc;
        _facilities = facilities;
        _approvals = approvals;
        _gate = gate;
        _sync = sync;
        _servicing = servicing;
        _portal = portal;
        _switches = switches;
        _roles = roles;
        _uow = uow;
        _logger = logger;
    }

    public async Task<ApplicationResult<HistoricalActivationResultDto>> Handle(ActivateHistoricalFacilityCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<HistoricalActivationResultDto> Fail(string e) => ApplicationResult<HistoricalActivationResultDto>.Failure(e);
        var o = await _repo.GetAsync(c.OnboardingId, ct);
        if (o is null)
            return Fail("Historical onboarding not found.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, HistoricalCertificationSteps.ProgrammeOf(o), null, ct))
            return Fail(HistoricalOnboardingSteps.Off);
        if (!await BookingRoles.HoldsAsync(_roles, c.UserId, HistoricalOnboardingSteps.PreparerRoles, ct))
            return Fail("Only a Disbursement Officer, Deployment Officer, or an IC or FC maker can activate a certified facility.");
        if (o.Status == HistoricalOnboardingStatus.Activated)
            return await DoneAsync(o, alreadyActivated: true, ct);
        if (o.Status != HistoricalOnboardingStatus.Certified || o.CurrentCertificationId is not { } certId || o.CbsLoanId is not { } loanId)
            return Fail($"Only a certified opening balance can be activated; this one is {o.Status}.");
        var cert = await _repo.GetCertificationAsync(certId, ct);
        if (cert is not { Status: OpeningBalanceCertificationStatus.Certified })
            return Fail("The certification is not in force.");

        var cutover = await _svc.CutoverAsync(ct);
        if (cutover != cert.CutoverDate)
            return await SupersedeAsync(o, c, "The cutover date changed after the opening balance was certified.", ct);
        var run = await _svc.RunAsync(o, cert.CutoverDate, _facilities, ct);
        if (run.IsFailure)
            return Fail(run.Error);
        if (run.Value.Result.Hash != cert.SnapshotHash)
            return await SupersedeAsync(o, c,
                $"A fresh reconstruction gives hash {run.Value.Result.Hash}, not the certified {cert.SnapshotHash}: something on or before the cutover changed.", ct);
        var blocking = HistoricalOnboardingService.Blocking(await _repo.GetExceptionsAsync(o.Id, ct));
        if (blocking.Count > 0)
            return Fail($"{blocking.Count} difference(s) must be resolved first.");

        var facility = await _facilities.GetByIdAsync(cert.FacilityId, ct);
        if (facility is null)
            return Fail("The facility cannot be found.");
        if (facility.CbsLoanId is { } held && held != loanId)
            return Fail($"Facility {facility.FacilityReference} holds core banking loan {held}, not {loanId}.");
        if (await _facilities.GetByCbsLoanIdAsync(loanId, ct) is { } holder && holder.Id != facility.Id)
            return Fail($"Core banking loan {loanId} is already held by facility {holder.FacilityReference}.");

        var approval = await _approvals.ReadRequestAsync(cert.ApprovalRequestId, ct);
        if (approval is null)
            return Fail("The certification's approval cannot be found.");
        var key = HistoricalOnboardingSteps.ActivationKey(o.Id);
        var verified = await _gate.VerifyAsync(approval.Id, approval.Version, cert.OpeningTotal, facility.Id,
            ApprovalActionType.HistoricalOpeningCertification, ct, key);
        if (!verified.IsEligible)
            return Fail("The certification's approval does not hold: " + string.Join(" ", verified.Problems));

        var now = _svc.Now;
        if (facility.CbsLoanId is null)
        {
            var linked = HistoricalLinkSteps.Link(facility, loanId, run.Value.Loan!, c.UserId, c.UserName, now);
            if (linked.IsFailure)
                return Fail(linked.Error);
        }
        var recorded = facility.RecordCertifiedOpening(cert.Id, cert.CutoverDate, cert.SourceWatermark, now);
        if (recorded.IsFailure)
            return Fail(recorded.Error);
        var marked = cert.MarkActivated(now);
        if (marked.IsFailure)
            return Fail(marked.Error);
        var activated = o.Activate(now);
        if (activated.IsFailure)
            return Fail(activated.Error);
        var claimed = await _gate.ClaimExecutionAsync(approval.Id, approval.Version, key, ct);
        if (claimed.IsFailure)
            return Fail(claimed.Error);
        await _svc.AuditAsync(o, "Activated",
            $"Core banking loan {o.CbsLoanAccountNumber} linked to facility {facility.FacilityReference} with the opening balance certified in {cert.Reference} " +
            $"(total {HistoricalReconstruction.Money(cert.OpeningTotal)} at {cert.CutoverDate:yyyy-MM-dd}, watermark {cert.SourceWatermark}). Nothing was posted to core banking.",
            c.UserId, c.UserName, ct);
        if (!await _repo.TrySaveAsync(ct))
        {
            // Two activations at once: the onboarding's revision, the live certification and the loan's facility are unique, so
            // only one landed (HIST-028). Read which.
            _svc.ForgetPending();
            var again = await _repo.GetAsync(c.OnboardingId, ct);
            return again?.Status == HistoricalOnboardingStatus.Activated
                ? await DoneAsync(again, alreadyActivated: true, ct)
                : Fail("The onboarding changed while it was activated. Try again.");
        }

        if (facility.Track == FacilityTrack.Rhshf
            && await _switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct))
        {
            await _portal.RaiseAsync(facility, RhshfCallbackEventType.OpeningCertified, HistoricalOnboardingSteps.OpeningCertifiedKey(facility.Id), now,
                o.CorrelationId, new HashSet<string>(StringComparer.Ordinal), env => env with { OpeningBalance = Payload(cert, now) }, ct);
            await _uow.SaveChangesAsync(ct);
        }
        return await DoneAsync(o, alreadyActivated: false, ct);
    }

    public static PortalOpeningBalancePayload Payload(OpeningBalanceCertification cert, DateTime certifiedAt) => new("CERTIFIED",
        CreditFacility.BankDate(cert.ActivatedAt ?? certifiedAt), cert.CutoverDate, cert.Reference, cert.CertificationVersion, cert.SnapshotHash,
        cert.OpeningPrincipal, cert.PostedInterest, cert.AccruedInterest, cert.Charges, cert.OpeningTotal, cert.Due, cert.Overdue, cert.UnappliedCash);

    private async Task<ApplicationResult<HistoricalActivationResultDto>> SupersedeAsync(HistoricalFacilityOnboarding o, ActivateHistoricalFacilityCommand c,
        string why, CancellationToken ct)
    {
        await HistoricalCertificationSteps.SupersedeAsync(_repo, _svc, o, why, c.UserId, c.UserName, ct);
        await _svc.SyncExceptionsAsync(o, [new(ServicingExceptionType.HistoricalSnapshotChanged, "ACTIVATION", "the certified snapshot", "changed", why)], _ => false, ct);
        await _repo.TrySaveAsync(ct);
        return ApplicationResult<HistoricalActivationResultDto>.Failure(why + " Nothing was activated; reconstruct and certify again (HIST-023).");
    }

    /// <summary>The facility's mirror and balance projection are built from core banking once activation is saved, and again by a
    /// later call when the first could not read core banking (HIST-027). A failure to read leaves activation as it is.</summary>
    private async Task<ApplicationResult<HistoricalActivationResultDto>> DoneAsync(HistoricalFacilityOnboarding o, bool alreadyActivated, CancellationToken ct)
    {
        var facility = o.FacilityId is { } id ? await _facilities.GetByIdAsync(id, ct) : null;
        if (facility is null)
            return ApplicationResult<HistoricalActivationResultDto>.Failure("The facility cannot be found.");
        var projection = await _servicing.GetLatestProjectionAsync(facility.Id, ct);
        if (projection is not { IsAvailable: true })
        {
            try
            {
                var reconcile = await _switches.IsOnAsync(FinancialSwitchNames.ServicingReconciliationEnabled, SwitchProgrammes.Of(facility), facility.ProductCode, ct);
                await _sync.SyncAsync(facility, new ServicingSyncContext(null, o.CorrelationId, reconcile), ct);
                projection = await _servicing.GetLatestProjectionAsync(facility.Id, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Historical activation: the balance projection for {Facility} could not be built; it is built on the next activation call or read",
                    facility.FacilityReference);
            }
        }
        return ApplicationResult<HistoricalActivationResultDto>.Success(new(o.Id, o.Reference, facility.Id, facility.FacilityReference, facility.Status.ToString(),
            facility.OpeningBalanceStatus?.ToString(), facility.CbsLoanId, o.ActivatedAt, alreadyActivated, projection is { IsAvailable: true }));
    }
}

/// <summary>
/// Step 9, ongoing reconciliation of an activated historical facility (H-CUT, HIST-018): a transaction dated on or before the
/// cutover that reached core banking after the certified watermark is a late arrival, and a repayment counted in the certified
/// opening that core banking has since reversed is a reversal mismatch. Both are held in the register for a person and do not
/// hold the loan's money: the transaction itself is processed once, as a new event, never also in the opening (DOD-12).
/// </summary>
public record CheckHistoricalFacilityAfterActivationCommand(Guid OnboardingId, Guid UserId, string UserName) : IRequest<ApplicationResult<List<HistoricalExceptionDto>>>;

public class CheckHistoricalFacilityAfterActivationHandler : IRequestHandler<CheckHistoricalFacilityAfterActivationCommand, ApplicationResult<List<HistoricalExceptionDto>>>
{
    private readonly IHistoricalOnboardingRepository _repo;
    private readonly HistoricalOnboardingService _svc;
    private readonly IFineractDirectService _cbs;
    private readonly IFinancialSwitches _switches;

    public CheckHistoricalFacilityAfterActivationHandler(IHistoricalOnboardingRepository repo, HistoricalOnboardingService svc, IFineractDirectService cbs,
        IFinancialSwitches switches)
    {
        _repo = repo;
        _svc = svc;
        _cbs = cbs;
        _switches = switches;
    }

    public async Task<ApplicationResult<List<HistoricalExceptionDto>>> Handle(CheckHistoricalFacilityAfterActivationCommand c, CancellationToken ct = default)
    {
        static ApplicationResult<List<HistoricalExceptionDto>> Fail(string e) => ApplicationResult<List<HistoricalExceptionDto>>.Failure(e);
        var o = await _repo.GetAsync(c.OnboardingId, ct);
        if (o is null)
            return Fail("Historical onboarding not found.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.HistoricalFacilityOnboardingEnabled, HistoricalCertificationSteps.ProgrammeOf(o), null, ct))
            return Fail(HistoricalOnboardingSteps.Off);
        if (o.Status != HistoricalOnboardingStatus.Activated || o.CurrentCertificationId is not { } certId || o.CbsLoanId is not { } loanId)
            return Fail("Only an activated historical facility is checked after activation.");
        var cert = await _repo.GetCertificationAsync(certId, ct);
        var snapshot = cert is null ? null : await _repo.GetSnapshotAsync(cert.SnapshotId, ct);
        if (cert is null || snapshot is null)
            return Fail("The certified snapshot cannot be found.");
        var read = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
        if (read.IsFailure)
            return Fail($"Core banking loan {loanId} could not be read: {read.Error}");

        var inSnapshot = snapshot.Attributions.Where(a => a.SourceSystem == HistoricalSources.CoreBanking).Select(a => a.SourceRecordId).ToHashSet();
        var counted = snapshot.Attributions.Where(a => a.SourceSystem == HistoricalSources.CoreBanking && a.AttributionStatus == HistoricalAttributionStatus.Counted
                                                       && a.SourceType == HistoricalSourceType.CoreBankingRepayment).Select(a => a.SourceRecordId).ToHashSet();
        var findings = new List<HistoricalFinding>();
        foreach (var tx in read.Value.Transactions.OrderBy(t => t.Id))
        {
            var id = tx.Id.ToString(CultureInfo.InvariantCulture);
            if (tx.Date <= cert.CutoverDate && !inSnapshot.Contains(id))
                findings.Add(new(ServicingExceptionType.HistoricalLateArrival, $"LATE:{id}", $"in the opening up to transaction {cert.SourceWatermark}",
                    $"transaction {id} dated {tx.Date:yyyy-MM-dd}",
                    $"Core banking transaction {id} ({tx.TypeValue ?? tx.TypeCode}, {HistoricalReconstruction.Money(tx.Amount)}) is dated on or before the cutover " +
                    $"{cert.CutoverDate:yyyy-MM-dd} but reached core banking after the certified watermark. It is processed once, as a new event; it is not in " +
                    "the certified opening balance."));
            if (tx.ManuallyReversed && counted.Contains(id))
                findings.Add(new(ServicingExceptionType.HistoricalReversalMismatch, $"REV:{id}", "counted in the certified opening", "reversed in core banking",
                    $"Repayment {id} of {HistoricalReconstruction.Money(tx.Amount)} was counted in certified opening balance {cert.Reference}, and core banking has " +
                    "since reversed it. Core banking's balance stands; the certified history is kept as it was certified."));
        }
        var exceptions = await _svc.SyncExceptionsAsync(o, findings,
            t => t is ServicingExceptionType.HistoricalLateArrival or ServicingExceptionType.HistoricalReversalMismatch, ct);
        if (findings.Count > 0)
            await _svc.AuditAsync(o, "CheckedAfterActivation", $"{findings.Count} item(s) found after activation; held for a person, the loan is not held.",
                c.UserId, c.UserName, ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail("The onboarding changed a moment ago. Check again.");
        return ApplicationResult<List<HistoricalExceptionDto>>.Success(exceptions.Where(x => x.Status == ServicingExceptionStatus.Open)
            .Select(HistoricalExceptionDto.From).ToList());
    }
}
