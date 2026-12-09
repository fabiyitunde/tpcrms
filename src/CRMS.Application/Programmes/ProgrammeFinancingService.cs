using CRMS.Application.Approvals;
using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Programmes;

/// <summary>
/// The programme adapters' work (CRMS-LR-019), shared by every programme and specialised by its adapter: the programme source's
/// participants and applications taken in once each, participants verified by two people, product policies approved by two people, the
/// credit decision raised to the LR-012 engine and applied only once it approved, the approved decision mapped to one facility per legal
/// borrower and booked through LR-003, the schedule previewed from core banking, repayments attributed to members, and the programme
/// reconciled against its facilities and core banking. Nothing here posts money or keeps a balance.
/// <para>
/// Every action needs the programme's adapter switch on for the programme (CPF: CpfRepaymentAdapterEnabled, off by default); with it off
/// nothing is taken in, raised or booked, and no existing track behaves differently.
/// </para>
/// </summary>
public class ProgrammeFinancingService
{
    public static readonly string[] VerificationRoles = [Roles.CreditOfficer, Roles.RiskManager];
    public static readonly string[] CreditRaiserRoles = [Roles.CreditOfficer];
    public static readonly string[] AttributionRoles = [Roles.FinancialControlMaker, Roles.InternalControlMaker, Roles.CreditOfficer];
    public const string PortalActor = "Programme source";

    private readonly IProgrammeRepository _repo;
    private readonly IProgrammeAdapterRegistry _registry;
    private readonly IFinancialSwitches _switches;
    private readonly IRoleRepository _roles;
    private readonly ILoanProductRepository _products;
    private readonly IFineractDirectService _cbs;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanServicingRepository _servicing;
    private readonly IApprovalRepository _approvals;
    private readonly IApprovalRouting _routing;
    private readonly IApprovalGate _gate;
    private readonly SubmitApprovalRequestHandler _submit;
    private readonly DecideApprovalHandler _decide;
    private readonly IServicingPolicy _policy;
    private readonly ProgrammePortalEvents _events;
    private readonly ProgrammeExceptions _exceptions;
    private readonly ILoanApplicationRepository _creditApplications;
    private readonly ICashRepaymentRepository _cash;
    private readonly ILogger<ProgrammeFinancingService> _logger;
    private readonly TimeProvider _clock;

    public ProgrammeFinancingService(IProgrammeRepository repo, IProgrammeAdapterRegistry registry, IFinancialSwitches switches, IRoleRepository roles,
        ILoanProductRepository products, IFineractDirectService cbs, ICreditFacilityRepository facilities, ILoanServicingRepository servicing,
        IApprovalRepository approvals, IApprovalRouting routing, IApprovalGate gate, SubmitApprovalRequestHandler submit, DecideApprovalHandler decide,
        IServicingPolicy policy, ProgrammePortalEvents events, ProgrammeExceptions exceptions, ILoanApplicationRepository creditApplications,
        ICashRepaymentRepository cash,
        ILogger<ProgrammeFinancingService> logger, TimeProvider? clock = null)
    {
        _repo = repo;
        _registry = registry;
        _switches = switches;
        _roles = roles;
        _products = products;
        _cbs = cbs;
        _facilities = facilities;
        _servicing = servicing;
        _approvals = approvals;
        _routing = routing;
        _gate = gate;
        _submit = submit;
        _decide = decide;
        _policy = policy;
        _events = events;
        _exceptions = exceptions;
        _creditApplications = creditApplications;
        _cash = cash;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;
    private DateOnly Today => CreditFacility.BankDate(Now);

    public const string NotEnabled = "This programme is switched off (Admin > Financial Controls). Nothing was taken in or changed.";

    private static ApplicationResult<T> Fail<T>(string e) => ApplicationResult<T>.Failure(e);

    /// <summary>The programme's adapter, if its switch is on for the programme.</summary>
    private async Task<(IProgrammeFinancingAdapter? Adapter, string? Error)> AdapterAsync(string? programme, CancellationToken ct)
    {
        var adapter = _registry.ForProgramme(programme);
        if (adapter is null || !adapter.Identity.RoutesThroughAdapter)
            return (null, $"Programme {programme ?? "(none)"} has no programme adapter. Nothing was taken in.");
        if (!await _switches.IsOnAsync(adapter.Identity.SwitchName, adapter.Identity.ProgrammeCode, null, ct))
            return (null, NotEnabled);
        return (adapter, null);
    }

    private async Task<bool> HoldsAsync(Guid userId, IEnumerable<string> roles, CancellationToken ct) =>
        await BookingRoles.HoldsAsync(_roles, userId, roles, ct);

    private async Task<IReadOnlyList<string>> RolesOfAsync(Guid userId, CancellationToken ct) =>
        userId == Guid.Empty ? [] : (await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name).ToList();

    private Task AuditAsync(string programme, string source, string entity, Guid? entityId, Guid? applicationId, string action, ProgrammeAuditStatus status,
        Guid? userId, string actor, string? correlation, string? detail, CancellationToken ct) =>
        _repo.AddAuditAsync(ProgrammeIntegrationAudit.Record(programme, source, entity, entityId, applicationId, action, status, userId, actor, Now,
            correlation, detail), ct);

    /// <summary>Records a refusal in the audit (ADP-030) and answers it.</summary>
    private async Task<ApplicationResult<T>> RefuseAsync<T>(string programme, string source, string entity, string action, string error,
        string? correlation, CancellationToken ct, Guid? applicationId = null)
    {
        await AuditAsync(programme, source, entity, null, applicationId, action, ProgrammeAuditStatus.Rejected, null, PortalActor, correlation, error, ct);
        await _repo.TrySaveAsync(ct);
        return Fail<T>(error);
    }

    public static ProgrammeParticipantType? ParseParticipantType(string? value) => (value ?? "").Trim().ToUpperInvariant() switch
    {
        "COOPERATIVE" => ProgrammeParticipantType.Cooperative,
        "COOPERATIVE_MEMBER" or "MEMBER" => ProgrammeParticipantType.CooperativeMember,
        "ESP" => ProgrammeParticipantType.Esp,
        "FARMER" => ProgrammeParticipantType.Farmer,
        _ => null,
    };

    /// <summary>The participants an application lists under its applicant: a cooperative's members (CPF), an ESP's farmers (NAPEIFP).</summary>
    public static ProgrammeParticipantType ChildTypeOf(IProgrammeFinancingAdapter adapter) =>
        adapter.Identity.AdapterType == ProgrammeAdapterType.Napeifp ? ProgrammeParticipantType.Farmer : ProgrammeParticipantType.CooperativeMember;

    /// <summary>The bank's legal borrower setting each programme is checked against (CPF: C19-1; NAPEIFP: Esp, NAP-002).</summary>
    public static string BorrowerSettingOf(IProgrammeFinancingAdapter adapter) =>
        adapter.Identity.AdapterType == ProgrammeAdapterType.Napeifp ? ServicingPolicyKeys.NapeifpBorrower : ServicingPolicyKeys.CpfBorrower;

    private static ProgrammeEligibilityStatus ParseEligibility(string? value) => (value ?? "").Trim().ToUpperInvariant() switch
    {
        "ELIGIBLE" => ProgrammeEligibilityStatus.Eligible,
        "NOT_ELIGIBLE" or "INELIGIBLE" => ProgrammeEligibilityStatus.NotEligible,
        _ => ProgrammeEligibilityStatus.Pending,
    };

    // ── Intake from the programme source ─────────────────────────────────────────────────────

    /// <summary>
    /// A participant from the programme source (CPF-001, CPF-002, A19-COOP): a cooperative mapped to its registration record, or a member
    /// with its eligibility. Taken in once per source id and version: the same again changes nothing (duplicate); an older version is kept
    /// out; a changed version must carry a higher number. A participant owes nothing and has no facility (A19-NOLOAN, ADP-002).
    /// </summary>
    public async Task<ApplicationResult<ProgrammeIntakeResultDto>> ReceiveParticipantAsync(ProgrammeParticipantMessage m, CancellationToken ct = default)
    {
        var source = $"participant:{m.ParticipantId}";
        var (adapter, off) = await AdapterAsync(m.Programme, ct);
        if (adapter is null)
            return Fail<ProgrammeIntakeResultDto>(off!);
        var programme = adapter.Identity.ProgrammeCode;
        if (adapter.ValidateProgramme(m.Programme) is { IsFailure: true } wrong)
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant", wrong.Error, null, ct);
        if (ParseParticipantType(m.ParticipantType) is not { } type)
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant",
                $"Participant type {m.ParticipantType} is not one this programme has (ADP-017).", null, ct);
        if (adapter.ValidateParticipantType(type, asApplicant: false) is { IsFailure: true } badType)
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant", badType.Error, null, ct);

        ProgrammeParticipant? parent = null;
        if (type == ProgrammeParticipantType.CooperativeMember)
        {
            if (string.IsNullOrWhiteSpace(m.CooperativeId))
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant",
                    "A member names its cooperative (cooperativeId).", null, ct);
            parent = await _repo.GetParticipantBySourceAsync(programme, ProgrammeParticipantType.Cooperative, m.CooperativeId, ct);
            if (parent is null)
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant",
                    $"Cooperative {m.CooperativeId} is not known to the CRMS. Send the cooperative first.", null, ct);
        }
        else if (type == ProgrammeParticipantType.Farmer)
        {
            // NAP-003: a farmer beneficiary is recorded under its ESP, with its eligibility; it is never a borrower.
            var espId = m.EspId ?? m.CooperativeId;
            if (string.IsNullOrWhiteSpace(espId))
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant",
                    "A farmer beneficiary names its ESP (espId).", null, ct);
            parent = await _repo.GetParticipantBySourceAsync(programme, ProgrammeParticipantType.Esp, espId, ct);
            if (parent is null)
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant",
                    $"ESP {espId} is not known to the CRMS. Record the ESP first.", null, ct);
        }

        var details = new ProgrammeParticipantDetails(programme, type, adapter.Identity.SourceSystem, m.ParticipantId, m.Version, m.Name,
            m.RegistrationNumber, m.RegistrationAuthority, m.State, m.Lga, m.BoaAccountNumber, m.CallbackUrl, m.SourceReference,
            ParseEligibility(m.Eligibility), m.EligibilityReason);
        var existing = await _repo.GetParticipantBySourceAsync(programme, type, m.ParticipantId, ct);
        if (existing is null)
        {
            // CPF-001: one cooperative per registration record, whatever id it is sent under.
            if (type == ProgrammeParticipantType.Cooperative && ProgrammeParticipant.NormaliseRegistration(m.RegistrationNumber) is { } reg
                && await _repo.GetCooperativeByRegistrationAsync(programme, reg, ct) is { } same)
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant",
                    $"Registration number {reg} is already mapped to cooperative {same.SourceParticipantId}. A cooperative is mapped once (ADP-016).", null, ct);
            // NAP-001: one ESP per accreditation record, whatever id it is recorded under.
            if (type == ProgrammeParticipantType.Esp && ProgrammeParticipant.NormaliseRegistration(m.RegistrationNumber) is { } accreditation
                && await _repo.GetParticipantByRegistrationAsync(programme, ProgrammeParticipantType.Esp, accreditation, ct) is { } sameEsp)
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant",
                    $"Accreditation number {accreditation} is already mapped to ESP {sameEsp.SourceParticipantId}. An ESP is mapped once (ADP-016).", null, ct);
            var created = ProgrammeParticipant.Register(details, parent, Now);
            if (created.IsFailure)
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant", created.Error, null, ct);
            await _repo.AddParticipantAsync(created.Value, ct);
            await AuditAsync(programme, source, "Participant", created.Value.Id, null, "ReceiveParticipant", ProgrammeAuditStatus.Accepted, null, PortalActor,
                null, $"{type} v{m.Version} registered; no loan and no facility.", ct);
            if (!await _repo.TrySaveAsync(ct))
            {
                // Two sends racing: the unique source id let one in. That one is the answer.
                var winner = await _repo.GetParticipantBySourceAsync(programme, type, m.ParticipantId, ct);
                return winner is null
                    ? Fail<ProgrammeIntakeResultDto>("The participant could not be saved. Send it again.")
                    : ApplicationResult<ProgrammeIntakeResultDto>.Success(new("Duplicate", winner.Id, winner.SourceParticipantId, winner.VerificationStatus.ToString(), true));
            }
            return ApplicationResult<ProgrammeIntakeResultDto>.Success(new("Created", created.Value.Id, created.Value.SourceParticipantId,
                created.Value.VerificationStatus.ToString(), false));
        }

        var applied = existing.ApplyUpdate(details, parent, Now);
        if (applied.IsFailure)
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Participant", "ReceiveParticipant", applied.Error, null, ct);
        var outcome = applied.Value ? "Updated" : m.Version < existing.SourceVersion ? "Stale" : "Duplicate";
        await AuditAsync(programme, source, "Participant", existing.Id, null, "ReceiveParticipant",
            applied.Value ? ProgrammeAuditStatus.Accepted : ProgrammeAuditStatus.Duplicate, null, PortalActor, null, $"{outcome} at v{m.Version}.", ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<ProgrammeIntakeResultDto>("The participant changed a moment ago. Send it again.");
        return ApplicationResult<ProgrammeIntakeResultDto>.Success(new(outcome, existing.Id, existing.SourceParticipantId,
            existing.VerificationStatus.ToString(), !applied.Value));
    }

    /// <summary>
    /// A credit application from the programme source (CPF-004, ADP-015). The applicant must be a cooperative the CRMS holds (participant
    /// type COOPERATIVE; the CRMS resolves the legal borrower later, A19-COOP), under an approved product policy in force (ADP-019,
    /// ADP-020). Keyed on the source's application id: the same version again is the same application (duplicate, nothing changes); a
    /// different content under the same version is refused and raised in the exception register (ADP-016). Nothing here is owed.
    /// </summary>
    public async Task<ApplicationResult<ProgrammeIntakeResultDto>> ReceiveApplicationAsync(ProgrammeApplicationMessage m, CancellationToken ct = default)
    {
        var source = $"application:{m.ApplicationId}";
        var (adapter, off) = await AdapterAsync(m.Programme, ct);
        if (adapter is null)
            return Fail<ProgrammeIntakeResultDto>(off!);
        var programme = adapter.Identity.ProgrammeCode;
        if (adapter.ValidateProgramme(m.Programme) is { IsFailure: true } wrong)
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Application", "ReceiveApplication", wrong.Error, m.CorrelationId, ct);
        if (ParseParticipantType(m.ParticipantType) is not { } type || adapter.ValidateParticipantType(type, asApplicant: true) is { IsFailure: true })
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Application", "ReceiveApplication",
                $"A {adapter.Identity.Label} application is made by a {string.Join(" or ", adapter.Identity.ApplicantTypes)}, not participant type {m.ParticipantType} (ADP-017).",
                m.CorrelationId, ct);

        var applicant = await _repo.GetParticipantBySourceAsync(programme, type, m.ParticipantId, ct);
        if (applicant is null)
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Application", "ReceiveApplication",
                $"Participant {m.ParticipantId} is not known to the CRMS. Send the participant first.", m.CorrelationId, ct);

        var policy = await adapter.PolicyInForceAsync(m.Programme, m.PolicyCode, Today, ct);
        if (policy.IsFailure)
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Application", "ReceiveApplication", policy.Error, m.CorrelationId, ct);

        var memberMessages = m.Members ?? [];
        var members = new Dictionary<string, ProgrammeParticipant>(StringComparer.Ordinal);
        // A CPF application lists its cooperative's members; a NAPEIFP application its ESP's farmer beneficiaries (never borrowers).
        var childType = ChildTypeOf(adapter);
        foreach (var mm in memberMessages)
        {
            var member = await _repo.GetParticipantBySourceAsync(programme, childType, mm.MemberId, ct);
            if (member is null)
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Application", "ReceiveApplication",
                    $"Member {mm.MemberId} is not known to the CRMS. Send the member first.", m.CorrelationId, ct);
            members[mm.MemberId.Trim()] = member;
        }
        var guarantees = new List<ProgrammeGuaranteeRequest>();
        foreach (var g in m.Guarantees ?? [])
        {
            if (!Enum.TryParse<ProgrammeGuaranteeKind>((g.Kind ?? "").Replace("_", ""), true, out var kind))
                kind = ProgrammeGuaranteeKind.Other;
            guarantees.Add(new ProgrammeGuaranteeRequest(kind, g.Reference ?? "", g.GuarantorName, g.Amount, g.EvidenceHash));
        }
        var details = new ProgrammeApplicationDetails(m.Programme, adapter.Identity.AdapterType!.Value, adapter.Identity.SourceSystem, m.ApplicationId,
            m.Version, m.PolicyCode, m.RequestedAmount, m.Currency ?? CreditFacility.DefaultCurrency, m.Season, m.Commodity,
            memberMessages.Select(x => new ProgrammeMemberRequest(x.MemberId.Trim(), x.RequestedAmount)).ToList(), guarantees, m.CorrelationId);

        var existing = await _repo.GetApplicationBySourceAsync(m.Programme, m.ApplicationId, ct);
        if (existing is null)
        {
            var received = ProgrammeFinancingApplication.Receive(details, applicant, members, policy.Value, Now);
            if (received.IsFailure)
                return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Application", "ReceiveApplication", received.Error, m.CorrelationId, ct);
            var a = received.Value;
            await _repo.AddApplicationAsync(a, ct);
            await AuditAsync(programme, source, "Application", a.Id, a.Id, "ReceiveApplication", ProgrammeAuditStatus.Accepted, null, PortalActor, a.CorrelationId,
                $"v{a.SourceVersion} received under policy {a.PolicyCode} v{a.PolicyVersion}; {a.Allocations.Count} member(s) asked for, {a.Guarantees.Count} guarantee reference(s) kept as evidence.",
                ct);
            await _events.ApplicationAsync(a, applicant, RhshfCallbackEventType.ProgrammeApplication, a.Status.ToString(), null, null, Now, ct);
            if (!await _repo.TrySaveAsync(ct))
            {
                var winner = await _repo.GetApplicationBySourceAsync(m.Programme, m.ApplicationId, ct);
                return winner is null
                    ? Fail<ProgrammeIntakeResultDto>("The application could not be saved. Send it again.")
                    : ApplicationResult<ProgrammeIntakeResultDto>.Success(new("Duplicate", winner.Id, winner.Reference, winner.Status.ToString(), true));
            }
            return ApplicationResult<ProgrammeIntakeResultDto>.Success(new("Created", a.Id, a.Reference, a.Status.ToString(), false));
        }

        var applied = existing.ApplyUpdate(details, applicant, members, policy.Value, Now);
        if (applied.IsFailure)
        {
            // The same id and version with something else in it: a duplicate mapping attempt, kept in the register for a person.
            if (m.Version == existing.SourceVersion)
            {
                var x = await _exceptions.OpenAsync(existing.Id, existing.Reference, ServicingExceptionType.ProgrammeDuplicateMapping,
                    ServicingExceptionSeverity.Medium, $"Version {existing.SourceVersion} as first received", "A different content under the same version",
                    applied.Error, $"PRG:DUP:{existing.SourceApplicationId}:{m.Version}", Now, ct);
                if (x is not null)
                    await _events.ExceptionAsync(existing, applicant, x, Now, ct);
            }
            return await RefuseAsync<ProgrammeIntakeResultDto>(programme, source, "Application", "ReceiveApplication", applied.Error, m.CorrelationId, ct, existing.Id);
        }
        var outcome = applied.Value ? "Updated" : m.Version < existing.SourceVersion ? "Stale" : "Duplicate";
        await AuditAsync(programme, source, "Application", existing.Id, existing.Id, "ReceiveApplication",
            applied.Value ? ProgrammeAuditStatus.Accepted : ProgrammeAuditStatus.Duplicate, null, PortalActor, existing.CorrelationId, $"{outcome} at v{m.Version}.", ct);
        if (applied.Value)
            await _events.ApplicationAsync(existing, applicant, RhshfCallbackEventType.ProgrammeApplication, existing.Status.ToString(), null, null, Now, ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<ProgrammeIntakeResultDto>("The application changed a moment ago. Send it again.");
        return ApplicationResult<ProgrammeIntakeResultDto>.Success(new(outcome, existing.Id, existing.Reference, existing.Status.ToString(), !applied.Value));
    }

    // ── Participants: two-person verification ───────────────────────────────────────────────

    /// <summary>The first person checks the registration record and resolves the BOA account to its core banking client (CPF-001).</summary>
    public async Task<ApplicationResult<ProgrammeParticipantDto>> RecordVerificationAsync(Guid participantId, string note, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var p = await _repo.GetParticipantAsync(participantId, ct);
        if (p is null) return Fail<ProgrammeParticipantDto>("Participant not found.");
        var (adapter, off) = await AdapterAsync(p.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammeParticipantDto>(off!);
        if (!await HoldsAsync(userId, VerificationRoles, ct))
            return Fail<ProgrammeParticipantDto>("Only a credit officer or a risk manager can verify a programme participant.");
        if (p.ParticipantType == ProgrammeParticipantType.Farmer)
            return Fail<ProgrammeParticipantDto>("A farmer beneficiary is never a BOA borrower and has no core banking client to verify (NAP-003).");
        if (string.IsNullOrWhiteSpace(p.BoaAccountNumber))
            return Fail<ProgrammeParticipantDto>("The participant has no BOA account to resolve its core banking client from.");
        var account = await _cbs.GetNampBoaAccountAsync(p.BoaAccountNumber, ct);
        if (account.IsFailure)
            return Fail<ProgrammeParticipantDto>($"Core banking could not resolve the BOA account: {account.Error}");
        var r = p.RecordVerification(account.Value.ClientId, note, userId, userName, Now);
        if (r.IsFailure) return Fail<ProgrammeParticipantDto>(r.Error);
        await AuditAsync(p.ProgrammeCode, $"participant:{p.SourceParticipantId}", "Participant", p.Id, null, "RecordVerification", ProgrammeAuditStatus.Recorded,
            userId, userName, null, note, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<ProgrammeParticipantDto>.Success(ProgrammeParticipantDto.From(p))
            : Fail<ProgrammeParticipantDto>("Someone else changed this participant a moment ago. Reload it.");
    }

    /// <summary>A different person confirms or rejects the verification.</summary>
    public async Task<ApplicationResult<ProgrammeParticipantDto>> ConfirmVerificationAsync(Guid participantId, bool confirm, string? reason, Guid userId,
        string userName, CancellationToken ct = default)
    {
        var p = await _repo.GetParticipantAsync(participantId, ct);
        if (p is null) return Fail<ProgrammeParticipantDto>("Participant not found.");
        var (adapter, off) = await AdapterAsync(p.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammeParticipantDto>(off!);
        if (!await HoldsAsync(userId, VerificationRoles, ct))
            return Fail<ProgrammeParticipantDto>("Only a credit officer or a risk manager can confirm a programme participant's verification.");
        var r = p.ConfirmVerification(confirm, reason, userId, userName, Now);
        if (r.IsFailure) return Fail<ProgrammeParticipantDto>(r.Error);
        await AuditAsync(p.ProgrammeCode, $"participant:{p.SourceParticipantId}", "Participant", p.Id, null, confirm ? "ConfirmVerification" : "RejectVerification",
            ProgrammeAuditStatus.Recorded, userId, userName, null, reason, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<ProgrammeParticipantDto>.Success(ProgrammeParticipantDto.From(p))
            : Fail<ProgrammeParticipantDto>("Someone else changed this participant a moment ago. Reload it.");
    }

    // ── Product policies: versioned, two people ─────────────────────────────────────────────

    public async Task<ApplicationResult<ProgrammePolicyDto>> ProposePolicyAsync(ProgrammePolicyProposalRequest r, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var (adapter, off) = await AdapterAsync(r.Programme, ct);
        if (adapter is null) return Fail<ProgrammePolicyDto>(off!);
        var product = await _products.GetByIdAsync(r.LoanProductId, ct);
        if (product is null) return Fail<ProgrammePolicyDto>("Loan product not found.");
        if (!Enum.TryParse<ProgrammeBorrowerModel>(r.BorrowerModel, true, out var model)
            || !Enum.TryParse<ProgrammeRepaymentFrequency>(r.RepaymentFrequency, true, out var frequency)
            || !Enum.TryParse<ProgrammePrincipalAllocation>(r.PrincipalAllocation, true, out var allocation))
            return Fail<ProgrammePolicyDto>("The borrower structure, repayment frequency or principal allocation is not one the CRMS knows.");
        var treatment = ProgrammeSubsidyTreatment.HoldSeparately;
        if (!string.IsNullOrWhiteSpace(r.SubsidyTreatment) && !Enum.TryParse(r.SubsidyTreatment, true, out treatment))
            return Fail<ProgrammePolicyDto>("The subsidy treatment rule is not one the CRMS knows.");
        // A19-CHAN: a programme's policy offers only the channels its adapter supports (NAPEIFP: bank transfer and virtual account).
        foreach (var channel in r.RepaymentChannels ?? [])
            if (adapter.Identity.AdapterType == ProgrammeAdapterType.Napeifp
                && !NapeifpFinancingAdapter.Channels.Contains((channel ?? "").Trim().ToUpperInvariant()))
                return Fail<ProgrammePolicyDto>($"NAPEIFP collections come by bank transfer or virtual account, not {channel}.");
        var versions = await _repo.GetPolicyVersionsAsync(r.Programme, r.PolicyCode, ct);
        if (versions.Any(v => v.Status == ProgrammePolicyStatus.PendingApproval))
            return Fail<ProgrammePolicyDto>($"A version of policy {r.PolicyCode.Trim().ToUpperInvariant()} is already waiting for approval.");
        var proposed = ProgrammeProductPolicy.Propose(new ProgrammePolicyTerms(r.Programme, adapter.Identity.AdapterType!.Value, r.PolicyCode, r.Name,
                product.Id, product.Code, product.FineractProductId ?? 0, null, model, r.Commodity, r.FarmingCycle, r.Season, r.TenorMonths,
                r.PrincipalGraceMonths, r.InterestGraceMonths, frequency, r.HarvestWindowFromMonth, r.HarvestWindowToMonth, allocation, r.ApprovedCharges,
                r.RepaymentChannels, r.GrainEnabled, r.GuaranteeReferencesRequired, r.MaxMemberSubLimit, r.SubsidyPolicy, r.ApprovalAuthority,
                r.EffectiveFrom, r.EffectiveTo, r.ApprovalReference, r.Reason, r.SubsidyMaxPercent, treatment),
            (versions.Count == 0 ? 0 : versions.Max(v => v.VersionNumber)) + 1, userId, userName, await RolesOfAsync(userId, ct), Today);
        if (proposed.IsFailure) return Fail<ProgrammePolicyDto>(proposed.Error);
        await _repo.AddPolicyAsync(proposed.Value, ct);
        await AuditAsync(proposed.Value.ProgrammeCode, $"policy:{proposed.Value.PolicyCode}", "Policy", proposed.Value.Id, null, "ProposePolicy",
            ProgrammeAuditStatus.Recorded, userId, userName, null, $"v{proposed.Value.VersionNumber}: {r.Reason}", ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<ProgrammePolicyDto>.Success(ProgrammePolicyDto.From(proposed.Value))
            : Fail<ProgrammePolicyDto>("Another version was proposed a moment ago. Reload the policies.");
    }

    public async Task<ApplicationResult<ProgrammePolicyDto>> DecidePolicyAsync(Guid policyId, bool approve, string? reason, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var p = await _repo.GetPolicyAsync(policyId, ct);
        if (p is null) return Fail<ProgrammePolicyDto>("Policy not found.");
        var (adapter, off) = await AdapterAsync(p.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammePolicyDto>(off!);
        var roles = await RolesOfAsync(userId, ct);
        var r = approve ? p.Approve(userId, userName, roles, Today, Now) : p.Reject(userId, userName, reason ?? "", roles, Now);
        if (r.IsFailure) return Fail<ProgrammePolicyDto>(r.Error);
        if (approve)
            foreach (var older in (await _repo.GetPolicyVersionsAsync(p.ProgrammeCode, p.PolicyCode, ct)).Where(v => v.Id != p.Id && v.Status == ProgrammePolicyStatus.Active))
                older.Supersede(p.EffectiveFrom);
        await AuditAsync(p.ProgrammeCode, $"policy:{p.PolicyCode}", "Policy", p.Id, null, approve ? "ApprovePolicy" : "RejectPolicy", ProgrammeAuditStatus.Recorded,
            userId, userName, null, reason, ct);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<ProgrammePolicyDto>.Success(ProgrammePolicyDto.From(p))
            : Fail<ProgrammePolicyDto>("Someone else changed this policy a moment ago. Reload it.");
    }

    // ── The credit decision through the LR-012 engine ───────────────────────────────────────

    /// <summary>
    /// A credit officer raises the credit decision (CPF-004, CPF-003, CPF-008): the approved amount, the borrower structure (the bank's
    /// CPF legal borrower setting and the policy's, which must agree) and each eligible member's sub-limit. It goes to the approval engine
    /// as a programme credit approval on the application; the officer is never one of its deciders (ADP-022). An existing CRMS credit
    /// application may be named for its assessment: it must be the same company, approved for at least this amount, and not booked on
    /// its own track (no second liability).
    /// </summary>
    public async Task<ApplicationResult<ProgrammeApplicationDto>> RaiseCreditApprovalAsync(Guid applicationId, ProgrammeCreditProposalRequest r, Guid userId,
        string userName, CancellationToken ct = default)
    {
        var a = await _repo.GetApplicationAsync(applicationId, ct);
        if (a is null) return Fail<ProgrammeApplicationDto>("Programme application not found.");
        var (adapter, off) = await AdapterAsync(a.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammeApplicationDto>(off!);
        if (!await ApprovalHandlerSteps.EngineOnAsync(_switches, ApprovalRoles.NormaliseProgramme(a.ProgrammeCode), ct))
            return Fail<ProgrammeApplicationDto>(ApprovalHandlerSteps.EngineOff);
        if (!await HoldsAsync(userId, CreditRaiserRoles, ct))
            return Fail<ProgrammeApplicationDto>("Only a credit officer can raise a programme credit decision.");
        var applicant = await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct);
        if (applicant is null || !applicant.IsVerified)
            return Fail<ProgrammeApplicationDto>(adapter.Identity.AdapterType == ProgrammeAdapterType.Napeifp
                ? "The ESP's accreditation and BOA account must be verified by two people first."
                : "The cooperative's registration and BOA account must be verified by two people first.");
        var policy = await _repo.GetPolicyAsync(a.PolicyId, ct);
        if (policy is null || policy.Status is not (ProgrammePolicyStatus.Active or ProgrammePolicyStatus.Superseded))
            return Fail<ProgrammeApplicationDto>($"The application's policy {a.PolicyCode} v{a.PolicyVersion} is not approved (ADP-020).");
        var setting = await _policy.GetAsync<string>(BorrowerSettingOf(adapter), ct);
        if (!Enum.TryParse<ProgrammeBorrowerModel>(setting, true, out var bankModel) || bankModel != policy.BorrowerModel)
            return Fail<ProgrammeApplicationDto>(
                $"The bank's {adapter.Identity.Label} legal borrower setting is {setting}, but policy {policy.PolicyCode} books the {policy.BorrowerModel} structure. " +
                (adapter.Identity.AdapterType == ProgrammeAdapterType.Napeifp ? "They must agree before any credit decision (NAP-002)." : "They must agree before any credit decision (C19-1)."));
        // NAP-005: the ESP's credit is assessed on the ESP. Farmer eligibility is checked on its own and never gives a farmer a sub-limit.
        if (adapter.Identity.AdapterType == ProgrammeAdapterType.Napeifp && r.SubLimits is { Count: > 0 })
            return Fail<ProgrammeApplicationDto>(
                "A NAPEIFP credit decision is the ESP's alone: farmers are beneficiaries with their own eligibility record, never sub-borrowers (NAP-005).");

        if (r.CreditApplicationId is { } creditId)
        {
            var credit = await _creditApplications.GetByIdAsync(creditId, ct);
            if (credit is null)
                return Fail<ProgrammeApplicationDto>("The named CRMS credit application does not exist.");
            // An ESP is held by its REA accreditation number, not its company registration: for NAPEIFP the same company is also recognised by
            // the BOA account the ESP repays from (NAP-005 reuses the ESP's CRMS credit assessment).
            var sameCompany = ProgrammeParticipant.NormaliseRegistration(credit.RegistrationNumber) == applicant.RegistrationNumber
                || (adapter.Identity.AdapterType == ProgrammeAdapterType.Napeifp && !string.IsNullOrWhiteSpace(applicant.BoaAccountNumber)
                    && string.Equals(credit.AccountNumber?.Trim(), applicant.BoaAccountNumber, StringComparison.Ordinal));
            if (!sameCompany)
                return Fail<ProgrammeApplicationDto>("The named credit application is for a different company (registration number).");
            if (credit.ApprovedAmount is not { Amount: > 0 } approvedCredit || approvedCredit.Amount < r.ApprovedAmount)
                return Fail<ProgrammeApplicationDto>("The named credit application has no approved amount covering this decision.");
            if (await _facilities.GetBySourceAsync(FacilityTrack.Corporate, creditId, CreditFacility.SingleCycle, ct) is { } corporate && corporate.Status != CreditFacilityStatus.BookingFailed)
                return Fail<ProgrammeApplicationDto>($"The named credit application already has facility {corporate.FacilityReference}. It cannot also be booked under {adapter.Identity.Label}.");
        }

        var memberIds = a.Allocations.Select(x => x.MemberParticipantId).ToList();
        var members = (await _repo.GetParticipantsByIdsAsync(memberIds, ct)).ToDictionary(p => p.Id);
        var subLimits = (r.SubLimits ?? []).Select(s => (s.MemberParticipantId, s.SubLimit)).ToList();
        var proposed = a.ProposeCredit(new ProgrammeCreditProposal(r.ApprovedAmount, policy.BorrowerModel, subLimits, r.CreditApplicationId,
            r.CreditAssessmentReference, r.Note), policy, members, userId, userName, Now);
        if (proposed.IsFailure) return Fail<ProgrammeApplicationDto>(proposed.Error);

        var programme = ApprovalRoles.NormaliseProgramme(a.ProgrammeCode)!;
        var route = await _routing.RouteAsync(ApprovalActionType.ProgrammeCreditApproval, programme, r.ApprovedAmount, ct);
        if (route.IsFailure) return Fail<ProgrammeApplicationDto>(route.Error);
        var draft = new ApprovalRequestDraft(ApprovalActionType.ProgrammeCreditApproval, programme, a.Id, a.Reference, applicant.SourceParticipantId,
            applicant.Name, a.Currency, r.ApprovedAmount, a.SourceApplicationId, null, a.Id.ToString(),
            $"{adapter.Identity.Label} financing for {applicant.Name}: {a.Currency} {r.ApprovedAmount:N2}, {policy.BorrowerModel} structure, " +
            $"{subLimits.Count} member sub-limit(s), policy {policy.PolicyCode} v{policy.VersionNumber}. {r.Note}",
            a.CorrelationId, $"PCA-{a.Id:N}-v{a.Version}", userId, userName);
        var created = ApprovalRequest.Create(draft, route.Value, Now);
        if (created.IsFailure) return Fail<ProgrammeApplicationDto>(created.Error);
        await _approvals.AddRequestAsync(created.Value, ct);
        if (!await _approvals.TrySaveAsync(ct))
            return Fail<ProgrammeApplicationDto>("The approval request could not be saved (it may have been raised a moment ago). Reload the application.");
        var submitted = await _submit.Handle(new SubmitApprovalRequestCommand(created.Value.Id, userId, userName), ct);
        if (!submitted.IsSuccess)
            return Fail<ProgrammeApplicationDto>(submitted.Error ?? "The approval request could not be submitted.");

        a.AttachCreditApproval(created.Value.Id, created.Value.Reference);
        await AuditAsync(a.ProgrammeCode, a.Reference, "Application", a.Id, a.Id, "RaiseCreditApproval", ProgrammeAuditStatus.Recorded, userId, userName,
            a.CorrelationId, $"{created.Value.Reference}: {a.Currency} {r.ApprovedAmount:N2}.", ct);
        if (!await _repo.TrySaveAsync(ct))
            return Fail<ProgrammeApplicationDto>("Someone else changed this application a moment ago. Reload it.");
        return ApplicationResult<ProgrammeApplicationDto>.Success(await DescribeAsync(a, ct));
    }

    /// <summary>
    /// A decider records their stage of the programme credit approval through the engine (it refuses the raiser, anyone without the
    /// stage's role and an administrator without it), then the application follows the engine's outcome.
    /// </summary>
    public async Task<ApplicationResult<ProgrammeApplicationDto>> DecideCreditAsync(Guid applicationId, bool approve, string? reason, Guid userId,
        string userName, CancellationToken ct = default)
    {
        var a = await _repo.GetApplicationAsync(applicationId, ct);
        if (a?.CreditApprovalRequestId is not { } approvalId)
            return Fail<ProgrammeApplicationDto>("There is no credit decision to decide on this application.");
        var (adapter, off) = await AdapterAsync(a.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammeApplicationDto>(off!);
        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        if (approval?.CurrentStage is not { } stage)
            return Fail<ProgrammeApplicationDto>("The credit decision is not waiting for anyone.");
        var outcome = approve
            ? ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Recommend : ApprovalDecisionOutcome.Approve
            : ApprovalRoles.IsMaker(stage) ? ApprovalDecisionOutcome.Return : ApprovalDecisionOutcome.Reject;
        var decided = await _decide.Handle(new DecideApprovalCommand(approvalId, stage, outcome, approval.Version, reason, userId, userName), ct);
        if (!decided.IsSuccess)
            return Fail<ProgrammeApplicationDto>(decided.Error ?? "The decision could not be recorded.");
        return await SyncCreditDecisionAsync(applicationId, userId, userName, ct);
    }

    /// <summary>
    /// The application follows the engine's final decision, however it was taken (here or on My Approvals). Approved: the approval is
    /// verified by the gate and used once, the application is approved for exactly what was proposed, and one facility mapping is made per
    /// legal borrower (CPF-003, ADP-003). Rejected or returned: nothing is approved. Running it again changes nothing.
    /// </summary>
    public async Task<ApplicationResult<ProgrammeApplicationDto>> SyncCreditDecisionAsync(Guid applicationId, Guid userId, string userName,
        CancellationToken ct = default)
    {
        var a = await _repo.GetApplicationAsync(applicationId, ct);
        if (a is null) return Fail<ProgrammeApplicationDto>("Programme application not found.");
        var (adapter, off) = await AdapterAsync(a.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammeApplicationDto>(off!);
        if (a.Status != ProgrammeApplicationStatus.CreditPendingApproval || a.CreditApprovalRequestId is not { } approvalId)
            return ApplicationResult<ProgrammeApplicationDto>.Success(await DescribeAsync(a, ct));
        var approval = await _approvals.ReadRequestAsync(approvalId, ct);
        if (approval is null) return Fail<ProgrammeApplicationDto>("The credit approval cannot be found.");
        var applicant = (await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct))!;

        switch (approval.Status)
        {
            case ApprovalRequestStatus.Approved:
            {
                var key = $"CREDIT-{a.Id:N}";
                var verified = await _gate.VerifyAsync(approvalId, approval.Version, a.ProposedAmount!.Value, a.Id, ApprovalActionType.ProgrammeCreditApproval, ct, key);
                if (!verified.IsEligible)
                    return Fail<ProgrammeApplicationDto>("The credit approval does not hold: " + string.Join(" ", verified.Problems));
                if (approval.ExecutionClaimKey != key)
                {
                    var claimed = await _gate.ClaimExecutionAsync(approvalId, approval.Version, key, ct);
                    if (claimed.IsFailure) return Fail<ProgrammeApplicationDto>(claimed.Error);
                }
                var applied = a.ApplyCreditApproval(approval.Decisions.OrderByDescending(d => d.DecidedAt).FirstOrDefault()?.Comment, Now);
                if (applied.IsFailure) return Fail<ProgrammeApplicationDto>(applied.Error);
                var members = (await _repo.GetParticipantsByIdsAsync(a.Allocations.Select(x => x.MemberParticipantId), ct)).ToDictionary(p => p.Id);
                var existing = await _repo.GetMappingsForApplicationAsync(a.Id, ct);
                var mapped = adapter.MapApproved(a, applicant, members, Now);
                if (mapped.IsFailure) return Fail<ProgrammeApplicationDto>(mapped.Error);
                foreach (var m in mapped.Value)
                {
                    // ADP-016: a borrower already mapped on the application is never mapped again.
                    if (existing.Any(e => e.ParticipantId == m.ParticipantId && e.IsUmbrella == m.IsUmbrella))
                        continue;
                    await _repo.AddMappingAsync(m, ct);
                }
                await AuditAsync(a.ProgrammeCode, a.Reference, "Application", a.Id, a.Id, "CreditApproved", ProgrammeAuditStatus.Recorded, userId, userName,
                    a.CorrelationId, $"{approval.Reference}: {a.Currency} {a.ApprovedAmount:N2}; {mapped.Value.Count(x => !x.IsUmbrella)} facility mapping(s).", ct);
                await _events.ApplicationAsync(a, applicant, RhshfCallbackEventType.ProgrammeCredit, "APPROVED", null, mapped.Value, Now, ct);
                break;
            }
            case ApprovalRequestStatus.Rejected or ApprovalRequestStatus.Returned or ApprovalRequestStatus.Cancelled:
            {
                var final = approval.Status != ApprovalRequestStatus.Returned;
                var note = approval.Decisions.OrderByDescending(d => d.DecidedAt).FirstOrDefault()?.Comment;
                var refused = a.ApplyCreditRefusal(final, note, Now);
                if (refused.IsFailure) return Fail<ProgrammeApplicationDto>(refused.Error);
                await AuditAsync(a.ProgrammeCode, a.Reference, "Application", a.Id, a.Id, final ? "CreditDeclined" : "CreditReturned", ProgrammeAuditStatus.Recorded,
                    userId, userName, a.CorrelationId, note, ct);
                if (final)
                    await _events.ApplicationAsync(a, applicant, RhshfCallbackEventType.ProgrammeCredit, "DECLINED", note, null, Now, ct);
                break;
            }
            default:
                return ApplicationResult<ProgrammeApplicationDto>.Success(await DescribeAsync(a, ct));
        }
        if (!await _repo.TrySaveAsync(ct))
            return Fail<ProgrammeApplicationDto>("Someone else changed this application a moment ago. Reload it.");
        return ApplicationResult<ProgrammeApplicationDto>.Success(await DescribeAsync(a, ct));
    }

    // ── Schedule preview (Indicative) ───────────────────────────────────────────────────────

    /// <summary>
    /// The schedule core banking would book for a mapping (CPF-006, CPF-007, CPF-ONION): its own product's calculation for the borrower,
    /// marked Indicative, and checked against the policy's harvest-aligned shape. Core banking generates the schedule; the CRMS only
    /// previews it and says whether its product matches the policy.
    /// </summary>
    public async Task<ApplicationResult<ProgrammeSchedulePreviewDto>> PreviewScheduleAsync(Guid mappingId, DateOnly? disbursementDate = null,
        CancellationToken ct = default)
    {
        var mapping = await _repo.GetMappingAsync(mappingId, ct);
        if (mapping is null) return Fail<ProgrammeSchedulePreviewDto>("Facility mapping not found.");
        var (adapter, off) = await AdapterAsync(mapping.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammeSchedulePreviewDto>(off!);
        var a = await _repo.GetApplicationAsync(mapping.ApplicationId, ct);
        var policy = a is null ? null : await _repo.GetPolicyAsync(a.PolicyId, ct);
        var borrower = await _repo.GetParticipantAsync(mapping.ParticipantId, ct);
        if (policy is null || borrower is null) return Fail<ProgrammeSchedulePreviewDto>("The mapping's policy or borrower is missing.");
        var product = await _cbs.GetLoanProductAsync(policy.CbsProductId, ct);
        if (product.IsFailure) return Fail<ProgrammeSchedulePreviewDto>($"The core banking product could not be read: {product.Error}");
        var date = disbursementDate ?? Today;
        var preview = await _cbs.PreviewBookingScheduleAsync(new LoanSchedulePreviewRequest(borrower.CbsClientId ?? 0, policy.CbsProductId, mapping.Amount,
            policy.TenorMonths, product.Value.AnnualInterestRate, date.ToDateTime(TimeOnly.MinValue)), ct);
        if (preview.IsFailure) return Fail<ProgrammeSchedulePreviewDto>($"The schedule could not be previewed: {preview.Error}");
        var lines = preview.Value.Installments.Select(i => new ProgrammeScheduleLineDto(i.PeriodNumber, DateOnly.FromDateTime(i.DueDate), i.PrincipalDue,
            i.InterestDue, i.FeesDue, i.TotalDue, i.OutstandingBalance)).ToList();
        var problems = ProgrammeScheduleShape.Check(policy, date, lines, mapping.Amount);
        return ApplicationResult<ProgrammeSchedulePreviewDto>.Success(new(mapping.FacilityReference, true, preview.Value.FromCoreBanking,
            preview.Value.FromCoreBanking ? "Indicative: core banking's calculation for this product; the booked schedule is core banking's own."
                : "Indicative: the CRMS's estimate, because core banking could not calculate it. Not the booked schedule.",
            policy.CbsProductId, policy.TenorMonths, policy.PrincipalGraceMonths, policy.InterestGraceMonths, policy.HarvestWindowFromMonth,
            policy.HarvestWindowToMonth, mapping.Amount, preview.Value.TotalInterest, preview.Value.TotalRepayment, lines, problems.Count == 0, problems));
    }

    // ── Repayment attribution (members) ─────────────────────────────────────────────────────

    /// <summary>
    /// Attributes a repayment on a programme facility to a member (CPF-008, CPF-010): a collection-account receipt matched to the facility
    /// through the shared cash route, or a core banking transaction the mirror holds. Moves no money and changes no balance; once per
    /// receipt or transaction (unique). Only a member of the facility's cooperative, and on a member's own facility only that member.
    /// </summary>
    public async Task<ApplicationResult<ProgrammeAttributionDto>> AttributeRepaymentAsync(Guid facilityId, string sourceKind, string sourceKey,
        Guid memberParticipantId, string? note, Guid userId, string userName, CancellationToken ct = default, Guid? assetId = null)
    {
        var facility = await _facilities.GetByIdAsync(facilityId, ct);
        var mapping = facility is null ? null : await _repo.GetMappingByFacilityAsync(facility.Id, ct);
        if (facility is null || mapping is null) return Fail<ProgrammeAttributionDto>("That is not a programme facility.");
        var (adapter, off) = await AdapterAsync(mapping.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammeAttributionDto>(off!);
        if (!await HoldsAsync(userId, AttributionRoles, ct))
            return Fail<ProgrammeAttributionDto>("Only a Financial Control or Internal Control maker, or a credit officer, can attribute a repayment.");
        if (await _repo.GetAttributionAsync(sourceKind, sourceKey.Trim(), ct) is { } done)
            return done.MemberParticipantId == memberParticipantId && done.FacilityId == facilityId
                ? ApplicationResult<ProgrammeAttributionDto>.Success(ProgrammeAttributionDto.From(done))
                : Fail<ProgrammeAttributionDto>($"That repayment is already attributed to member {done.MemberSourceId}.");
        var member = await _repo.GetParticipantAsync(memberParticipantId, ct);
        if (member is null) return Fail<ProgrammeAttributionDto>("Member not found.");
        ProgrammeAsset? asset = null;
        if (assetId is { } aid && (asset = await _repo.GetAssetAsync(aid, ct)) is null)
            return Fail<ProgrammeAttributionDto>("Asset not found.");

        decimal amount;
        var method = ProgrammeAttributionMethod.Manual;
        if (sourceKind == ProgrammeRepaymentAttribution.CashLine)
        {
            if (!Guid.TryParse(sourceKey, out var lineId) || await _cash.GetLineAsync(lineId, ct) is not { } line)
                return Fail<ProgrammeAttributionDto>("The receipt was not found.");
            if (line.FacilityId != facility.Id)
                return Fail<ProgrammeAttributionDto>("The receipt was not matched to this facility.");
            amount = line.AppliedAmount ?? line.Amount;
            if (!string.IsNullOrWhiteSpace(line.PayerAccountNumber) && line.PayerAccountNumber.Trim() == member.BoaAccountNumber)
                method = ProgrammeAttributionMethod.PayerAccount;
            else if (!string.IsNullOrWhiteSpace(line.PaymentReference) && line.PaymentReference.Contains(member.SourceParticipantId, StringComparison.OrdinalIgnoreCase))
                method = ProgrammeAttributionMethod.PaymentReference;
        }
        else if (sourceKind == ProgrammeRepaymentAttribution.CbsTransaction)
        {
            if (!long.TryParse(sourceKey, out var txnId))
                return Fail<ProgrammeAttributionDto>("Name the core banking transaction by its id.");
            var ev = (await _servicing.GetEventsAsync(facility.Id, ct)).FirstOrDefault(e => e.CbsTransactionId == txnId && e.Revision == 0);
            if (ev is null) return Fail<ProgrammeAttributionDto>("The CRMS's mirror holds no such transaction on this facility.");
            amount = ev.Amount;
        }
        else
            return Fail<ProgrammeAttributionDto>("Attribute a receipt (CASH_LINE) or a core banking transaction (CBS_TRANSACTION).");

        var made = ProgrammeRepaymentAttribution.Attribute(mapping, facility, member, sourceKind, sourceKey, amount, facility.Currency, method, note,
            userId, userName, Now, asset);
        if (made.IsFailure) return Fail<ProgrammeAttributionDto>(made.Error);
        await _repo.AddAttributionAsync(made.Value, ct);
        await AuditAsync(mapping.ProgrammeCode, facility.FacilityReference, "Attribution", made.Value.Id, mapping.ApplicationId, "AttributeRepayment",
            ProgrammeAuditStatus.Recorded, userId, userName, mapping.CorrelationId, $"{sourceKind} {sourceKey} {facility.Currency} {amount:N2} to member {member.SourceParticipantId} ({method}).", ct);
        if (!await _repo.TrySaveAsync(ct))
            return await _repo.GetAttributionAsync(sourceKind, sourceKey.Trim(), ct) is { } winner && winner.MemberParticipantId == memberParticipantId
                ? ApplicationResult<ProgrammeAttributionDto>.Success(ProgrammeAttributionDto.From(winner))
                : Fail<ProgrammeAttributionDto>("That repayment was attributed a moment ago. Reload it.");
        return ApplicationResult<ProgrammeAttributionDto>.Success(ProgrammeAttributionDto.From(made.Value));
    }

    // ── Reconciliation (CPF-010) ────────────────────────────────────────────────────────────

    /// <summary>
    /// Reconciles an application's financing with its facilities and core banking (CPF-010): each booked mapping against its facility
    /// (borrower, programme, amount, product) and the facility against the loan core banking holds (principal, client). Differences go to
    /// the one exception register (ProgrammeFacilityMismatch, ProgrammeCbsMismatch) and wait for a person; nothing is adjusted. The
    /// repayments themselves are reconciled by the shared nightly run and cash reconciliation, which hold every programme facility.
    /// </summary>
    public async Task<ApplicationResult<ProgrammeReconciliationDto>> ReconcileAsync(Guid applicationId, Guid userId, string userName, CancellationToken ct = default)
    {
        var a = await _repo.GetApplicationAsync(applicationId, ct);
        if (a is null) return Fail<ProgrammeReconciliationDto>("Programme application not found.");
        var (adapter, off) = await AdapterAsync(a.ProgrammeCode, ct);
        if (adapter is null) return Fail<ProgrammeReconciliationDto>(off!);
        var findings = new List<string>();
        var opened = 0;
        var mappings = await _repo.GetMappingsForApplicationAsync(a.Id, ct);
        var applicant = (await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct))!;
        foreach (var m in mappings.Where(m => !m.IsUmbrella && m.FacilityId is not null))
        {
            var f = await _facilities.GetByIdAsync(m.FacilityId!.Value, ct);
            if (f is null) continue;
            var borrower = await _repo.GetParticipantAsync(m.ParticipantId, ct);
            var policy = await _repo.GetPolicyAsync(m.PolicyId, ct);
            var diffs = new List<string>();
            if (f.BorrowerPartyId != borrower?.SourceParticipantId || f.BorrowerType != m.LegalBorrowerType) diffs.Add("borrower");
            if (SwitchProgrammes.Canonical(f.Programme) != SwitchProgrammes.Canonical(m.ProgrammeCode)) diffs.Add("programme");
            if (f.ApprovedAmount != m.Amount) diffs.Add($"approved amount {f.ApprovedAmount:N2} vs {m.Amount:N2}");
            if (policy is not null && f.CbsProductId is { } p && p != policy.CbsProductId) diffs.Add("product");
            if (diffs.Count > 0 && await _exceptions.OpenAsync(f.Id, f.FacilityReference, ServicingExceptionType.ProgrammeFacilityMismatch,
                    ServicingExceptionSeverity.High, $"The mapping's {string.Join(", ", diffs)}", "The facility differs", $"Facility {f.FacilityReference} differs from mapping: {string.Join(", ", diffs)}.",
                    $"PRG:FAC:{m.Id:N}", Now, ct) is { } x1)
            {
                opened++;
                await _events.ExceptionAsync(a, applicant, x1, Now, ct);
            }
            if (diffs.Count > 0) findings.Add($"{f.FacilityReference}: {string.Join(", ", diffs)}.");

            if (f.CbsLoanId is { } loanId)
            {
                var loan = await _cbs.GetLoanWithTransactionsAsync(loanId, ct);
                if (loan.IsFailure)
                {
                    findings.Add($"{f.FacilityReference}: core banking could not be read ({loan.Error}); nothing concluded.");
                    continue;
                }
                var cbsDiffs = new List<string>();
                if (loan.Value.Loan.ApprovedPrincipal != m.Amount) cbsDiffs.Add($"principal {loan.Value.Loan.ApprovedPrincipal:N2} vs approved {m.Amount:N2}");
                if (borrower?.CbsClientId is { } client && loan.Value.ClientId is { } loanClient && loanClient != client) cbsDiffs.Add("client");
                if (cbsDiffs.Count > 0 && await _exceptions.OpenAsync(f.Id, f.FacilityReference, ServicingExceptionType.ProgrammeCbsMismatch,
                        ServicingExceptionSeverity.High, $"Approved {m.Currency} {m.Amount:N2} for {borrower?.SourceParticipantId}", string.Join(", ", cbsDiffs),
                        $"Core banking loan {loanId} differs from mapping {m.FacilityReference}: {string.Join(", ", cbsDiffs)}.", $"PRG:CBS:{m.Id:N}", Now, ct) is { } x2)
                {
                    opened++;
                    await _events.ExceptionAsync(a, applicant, x2, Now, ct);
                }
                if (cbsDiffs.Count > 0) findings.Add($"{f.FacilityReference}: core banking {string.Join(", ", cbsDiffs)}.");
            }
        }
        await AuditAsync(a.ProgrammeCode, a.Reference, "Application", a.Id, a.Id, "Reconcile", ProgrammeAuditStatus.Recorded, userId, userName, a.CorrelationId,
            findings.Count == 0 ? "Facilities and core banking agree with the mappings." : string.Join(" ", findings), ct);
        await _repo.TrySaveAsync(ct);
        return ApplicationResult<ProgrammeReconciliationDto>.Success(new(a.Id, a.Reference, mappings.Count(m => !m.IsUmbrella), opened, findings));
    }

    // ── Reads ───────────────────────────────────────────────────────────────────────────────

    public async Task<ApplicationResult<IReadOnlyList<ProgrammeParticipantDto>>> ParticipantsAsync(string programme, string? type, Guid? parentId,
        CancellationToken ct = default) =>
        ApplicationResult<IReadOnlyList<ProgrammeParticipantDto>>.Success(
            (await _repo.GetParticipantsAsync(programme, ParseParticipantType(type), parentId, ct)).Select(ProgrammeParticipantDto.From).ToList());

    public async Task<ApplicationResult<IReadOnlyList<ProgrammePolicyDto>>> PoliciesAsync(string programme, CancellationToken ct = default) =>
        ApplicationResult<IReadOnlyList<ProgrammePolicyDto>>.Success((await _repo.GetPoliciesAsync(programme, ct)).Select(ProgrammePolicyDto.From).ToList());

    public async Task<ApplicationResult<IReadOnlyList<ProgrammeApplicationDto>>> ApplicationsAsync(string programme, CancellationToken ct = default)
    {
        var list = new List<ProgrammeApplicationDto>();
        foreach (var a in await _repo.GetApplicationsAsync(programme, null, ct))
            list.Add(await DescribeAsync(a, ct, light: true));
        return ApplicationResult<IReadOnlyList<ProgrammeApplicationDto>>.Success(list);
    }

    public async Task<ApplicationResult<ProgrammeApplicationDto>> ApplicationAsync(Guid applicationId, CancellationToken ct = default) =>
        await _repo.GetApplicationAsync(applicationId, ct) is { } a
            ? ApplicationResult<ProgrammeApplicationDto>.Success(await DescribeAsync(a, ct))
            : Fail<ProgrammeApplicationDto>("Programme application not found.");

    /// <summary>
    /// An application as its programme source may read it (A19-API "retrieve approved offer, facility, balance, repayment status,
    /// exceptions", A19-SEC): only the cooperative that applied, named by its source id, ever sees it; anyone else is answered not found
    /// (ADP-025).
    /// </summary>
    public async Task<ApplicationResult<ProgrammeApplicationDto>> ApplicationForSourceAsync(string programme, string sourceApplicationId,
        string participantId, CancellationToken ct = default)
    {
        var (adapter, off) = await AdapterAsync(programme, ct);
        if (adapter is null) return Fail<ProgrammeApplicationDto>(off!);
        var a = await _repo.GetApplicationBySourceAsync(programme, sourceApplicationId, ct);
        var applicant = a is null ? null : await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct);
        if (a is null || applicant is null || !string.Equals(applicant.SourceParticipantId, participantId?.Trim(), StringComparison.Ordinal))
            return Fail<ProgrammeApplicationDto>(NotFound);
        return ApplicationResult<ProgrammeApplicationDto>.Success(await DescribeAsync(a, ct));
    }

    public const string NotFound = "not_found";

    /// <summary>Whether a participant may apply, and who would be the legal borrower (A19-API validate applicant, resolve borrower).</summary>
    public async Task<ApplicationResult<ProgrammeApplicantValidationDto>> ValidateApplicantAsync(string programme, string participantType, string participantId,
        CancellationToken ct = default)
    {
        var (adapter, off) = await AdapterAsync(programme, ct);
        if (adapter is null) return Fail<ProgrammeApplicantValidationDto>(off!);
        var problems = new List<string>();
        if (adapter.ValidateProgramme(programme) is { IsFailure: true } wp) problems.Add(wp.Error);
        var type = ParseParticipantType(participantType);
        if (type is null) problems.Add($"Participant type {participantType} is not one this programme has.");
        else if (adapter.ValidateParticipantType(type.Value, asApplicant: true) is { IsFailure: true } wt) problems.Add(wt.Error);
        var p = type is null ? null : await _repo.GetParticipantBySourceAsync(adapter.Identity.ProgrammeCode, type.Value, participantId, ct);
        if (p is null) problems.Add($"Participant {participantId} is not known to the CRMS.");
        else if (!p.IsVerified) problems.Add("The participant's registration and BOA account are not yet verified by two people.");
        var setting = await _policy.GetAsync<string>(BorrowerSettingOf(adapter), ct);
        Enum.TryParse<ProgrammeBorrowerModel>(setting, true, out var model);
        var borrower = p is null ? null : adapter.LegalBorrowerType(p, model);
        return ApplicationResult<ProgrammeApplicantValidationDto>.Success(new(adapter.Identity.ProgrammeCode, participantType, participantId, p is not null,
            p?.IsVerified == true, problems.Count == 0, borrower is { IsSuccess: true } ? borrower.Value.ToString() : null, model.ToString(), problems));
    }

    public async Task<ApplicationResult<IReadOnlyList<ProgrammeAuditDto>>> AuditTrailAsync(Guid applicationId, CancellationToken ct = default)
    {
        var a = await _repo.GetApplicationAsync(applicationId, ct);
        if (a is null) return Fail<IReadOnlyList<ProgrammeAuditDto>>("Programme application not found.");
        // The application's own rows and its source's refusals (before it had an id), oldest first (ADP-030).
        var rows = (await _repo.GetAuditAsync(a.Id, null, 2000, ct))
            .Concat(await _repo.GetAuditAsync(null, $"application:{a.SourceApplicationId}", 2000, ct))
            .GroupBy(x => x.Id).Select(g => g.First()).OrderBy(x => x.OccurredAt).ToList();
        return ApplicationResult<IReadOnlyList<ProgrammeAuditDto>>.Success(rows.Select(x => new ProgrammeAuditDto(x.OccurredAt, x.Action, x.Status.ToString(),
            x.Actor, x.EntityType, x.EntityId, x.SourceReference, x.CorrelationId, x.Detail)).ToList());
    }

    public async Task<ApplicationResult<IReadOnlyList<ProgrammeAttributionDto>>> AttributionsAsync(Guid facilityId, CancellationToken ct = default) =>
        ApplicationResult<IReadOnlyList<ProgrammeAttributionDto>>.Success(
            (await _repo.GetAttributionsForFacilityAsync(facilityId, ct)).Select(ProgrammeAttributionDto.From).ToList());

    public async Task<ProgrammeApplicationDto> DescribeAsync(ProgrammeFinancingApplication a, CancellationToken ct, bool light = false)
    {
        var applicant = await _repo.GetParticipantAsync(a.ApplicantParticipantId, ct);
        var members = (await _repo.GetParticipantsByIdsAsync(a.Allocations.Select(x => x.MemberParticipantId), ct)).ToDictionary(p => p.Id);
        var mappings = new List<ProgrammeMappingDto>();
        var exceptions = new List<ProgrammeExceptionDto>();
        if (!light)
        {
            foreach (var m in await _repo.GetMappingsForApplicationAsync(a.Id, ct))
            {
                var borrower = m.ParticipantId == a.ApplicantParticipantId ? applicant : members.GetValueOrDefault(m.ParticipantId)
                                                                                     ?? await _repo.GetParticipantAsync(m.ParticipantId, ct);
                var f = m.FacilityId is { } fid ? await _facilities.GetByIdAsync(fid, ct) : null;
                var p = f is null ? null : await _servicing.GetLatestAvailableProjectionAsync(f.Id, ct);
                mappings.Add(new ProgrammeMappingDto(m.Id, m.FacilityReference, m.Status.ToString(), m.IsUmbrella, m.ParentMappingId, m.ParticipantId,
                    m.ParticipantSourceId, borrower?.Name, m.LegalBorrowerType.ToString(), m.Amount, m.Currency, f?.Id, f?.Status.ToString(),
                    CreditFacility.Mask(f?.CbsLoanAccountNumber), f?.BookedPrincipal, p?.TotalOutstanding, p?.AsOf, p?.ReconciliationStatus.ToString(),
                    m.ApprovedOfferId, m.ApprovedOfferReference, m.PolicyVersion));
                if (f is not null)
                    exceptions.AddRange((await _servicing.GetExceptionsAsync(f.Id, ct)).Where(x => x.Status == ServicingExceptionStatus.Open)
                        .Select(x => new ProgrammeExceptionDto(x.Id, x.DisplayReference, x.ExceptionType.ToString(), x.Severity.ToString(), x.Status.ToString(),
                            x.Detail, x.FirstSeenAt, x.FacilityReference)));
            }
            exceptions.AddRange((await _servicing.GetExceptionsAsync(a.Id, ct)).Where(x => x.Status == ServicingExceptionStatus.Open)
                .Select(x => new ProgrammeExceptionDto(x.Id, x.DisplayReference, x.ExceptionType.ToString(), x.Severity.ToString(), x.Status.ToString(),
                    x.Detail, x.FirstSeenAt, x.FacilityReference)));
        }
        return new ProgrammeApplicationDto(a.Id, a.Reference, a.ProgrammeCode, a.AdapterType.ToString(), a.SourceApplicationId, a.SourceVersion,
            a.ApplicantParticipantId, applicant?.SourceParticipantId ?? "", applicant?.Name, a.PolicyCode, a.PolicyVersion, a.PolicyId, a.Season, a.Commodity,
            a.RequestedAmount, a.ProposedAmount, a.ApprovedAmount, a.Currency, a.BorrowerModel?.ToString(), a.CreditApplicationId, a.CreditAssessmentReference,
            a.CreditNote, a.CreditApprovalRequestId, a.CreditApprovalReference, a.CreditRaisedBy, a.DecidedAt, a.DecisionNote, a.Status.ToString(), a.ReceivedAt,
            a.CorrelationId, a.Version,
            a.Allocations.OrderBy(x => x.Sequence).Select(x => new ProgrammeAllocationDto(x.Id, x.MemberParticipantId, x.MemberSourceId,
                members.GetValueOrDefault(x.MemberParticipantId)?.Name, x.Sequence, x.RequestedAmount, x.SubLimit, x.Status.ToString(),
                members.GetValueOrDefault(x.MemberParticipantId)?.Eligibility.ToString())).ToList(),
            a.Guarantees.Select(g => new ProgrammeGuaranteeDto(g.Kind.ToString(), g.Reference, g.GuarantorName, g.Amount, g.EvidenceHash, g.ReceivedAt)).ToList(),
            mappings, exceptions);
    }
}

/// <summary>
/// Whether a schedule core banking calculated has the policy's harvest-aligned shape (CPF-006, CPF-007, CPF-ONION). Reads core banking's
/// figures and never makes a schedule of its own: a product configured differently from its policy is reported, never corrected.
/// </summary>
public static class ProgrammeScheduleShape
{
    public static IReadOnlyList<string> Check(ProgrammeProductPolicy policy, DateOnly disbursed, IReadOnlyList<ProgrammeScheduleLineDto> lines, decimal principal)
    {
        var problems = new List<string>();
        if (lines.Count == 0)
        {
            problems.Add("Core banking gave no instalments.");
            return problems;
        }
        int MonthOf(DateOnly due) => (due.Year - disbursed.Year) * 12 + due.Month - disbursed.Month;
        var last = lines.Max(l => l.DueDate);
        if (MonthOf(last) > policy.TenorMonths)
            problems.Add($"The last instalment falls in month {MonthOf(last)}, after the {policy.TenorMonths}-month tenor.");
        var earlyPrincipal = lines.Where(l => MonthOf(l.DueDate) <= policy.PrincipalGraceMonths && l.Principal > 0).ToList();
        if (earlyPrincipal.Count > 0)
            problems.Add($"Principal falls due in month {MonthOf(earlyPrincipal[0].DueDate)}, inside the {policy.PrincipalGraceMonths}-month principal grace.");
        var earlyInterest = lines.Where(l => MonthOf(l.DueDate) <= policy.InterestGraceMonths && l.Interest > 0).ToList();
        if (earlyInterest.Count > 0)
            problems.Add($"Interest falls due in month {MonthOf(earlyInterest[0].DueDate)}, inside the {policy.InterestGraceMonths}-month interest grace.");
        if (policy.HarvestWindowFromMonth is { } from)
        {
            var firstPrincipal = lines.Where(l => l.Principal > 0).OrderBy(l => l.DueDate).FirstOrDefault();
            if (firstPrincipal is not null && MonthOf(firstPrincipal.DueDate) < from)
                problems.Add($"The first principal falls due in month {MonthOf(firstPrincipal.DueDate)}, before the harvest window opens in month {from}.");
        }
        var scheduled = lines.Sum(l => l.Principal);
        if (Math.Abs(scheduled - principal) > 1m)
            problems.Add($"The instalments repay {scheduled:N2} of principal, not {principal:N2}.");
        if (policy.PrincipalAllocation is ProgrammePrincipalAllocation.Balloon && lines.Count > 0
            && lines.OrderBy(l => l.DueDate).Last().Principal < lines.Max(l => l.Principal))
            problems.Add("The largest principal instalment is not the last, as the balloon allocation needs.");
        return problems;
    }
}
