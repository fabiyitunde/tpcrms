using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Programmes;

/// <summary>
/// The Cooperative Production Financing adapter (CRMS-LR-019 slice A, CPF-001 to CPF-010). The applicant is the cooperative the portal
/// registered; the legal borrower is whatever the approved structure says (the cooperative by default, with member-level booking
/// available, C19-1); members are participants and never borrowers by membership; guarantees are evidence only. Every facility is the one
/// shared CreditFacility, sourced from its programme mapping and booked through LR-003 and core banking, and its schedule is core banking's
/// product's (harvest-aligned by configuration, CPF-ONION).
/// </summary>
public class CpfFinancingAdapter : IProgrammeFinancingAdapter
{
    public const string PortalSourceSystem = "RHSHF_PORTAL";

    private readonly IProgrammeRepository _programmes;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanProductRepository _products;
    private readonly ILoanServicingRepository? _servicing;

    public CpfFinancingAdapter(IProgrammeRepository programmes, ICreditFacilityRepository facilities, ILoanProductRepository products,
        ILoanServicingRepository? servicing = null)
    {
        _programmes = programmes;
        _facilities = facilities;
        _products = products;
        _servicing = servicing;
    }

    public static readonly ProgrammeAdapterIdentity CpfIdentity = new(
        ProgrammeCode: SwitchProgrammes.Cpf,
        AdapterType: ProgrammeAdapterType.Cpf,
        Track: FacilityTrack.Cpf,
        Label: "CPF",
        SwitchName: FinancialSwitchNames.CpfRepaymentAdapterEnabled,
        ApplicantTypes: [ProgrammeParticipantType.Cooperative],
        LegalBorrowerTypes: [FacilityBorrowerType.Cooperative, FacilityBorrowerType.CooperativeMember],
        PortalEvents: true,
        SourceSystem: PortalSourceSystem,
        RoutesThroughAdapter: true);

    public ProgrammeAdapterIdentity Identity => CpfIdentity;

    // ── Validation ─────────────────────────────────────────────────────────────────────────

    public Result ValidateProgramme(string? programme) =>
        SwitchProgrammes.Canonical(programme) == SwitchProgrammes.Cpf
            ? Result.Success()
            : Result.Failure($"Programme {programme ?? "(none)"} is not Cooperative Production Financing. A CPF message cannot name another programme.");

    public Result ValidateParticipantType(ProgrammeParticipantType type, bool asApplicant) =>
        asApplicant
            ? type == ProgrammeParticipantType.Cooperative
                ? Result.Success()
                : Result.Failure($"A CPF application is made by a cooperative (participant type COOPERATIVE), not {type}.")
            : type is ProgrammeParticipantType.Cooperative or ProgrammeParticipantType.CooperativeMember
                ? Result.Success()
                : Result.Failure($"CPF has cooperatives and their members only, not {type}.");

    public Result ValidateChannel(ProgrammeProductPolicy policy, string channel)
    {
        var code = (channel ?? "").Trim().ToUpperInvariant();
        if (code == ProgrammeChannels.GrainOffset && !policy.GrainEnabled)
            return Result.Failure($"Grain repayment is not enabled for policy {policy.PolicyCode}. It needs explicit product eligibility and the GMP controls.");
        return policy.AllowsChannel(code)
            ? Result.Success()
            : Result.Failure($"Policy {policy.PolicyCode} does not allow repayment by {code}.");
    }

    // ── Borrower ───────────────────────────────────────────────────────────────────────────

    public Result<FacilityBorrowerType> LegalBorrowerType(ProgrammeParticipant participant, ProgrammeBorrowerModel model) => participant.ParticipantType switch
    {
        ProgrammeParticipantType.Cooperative when model is ProgrammeBorrowerModel.Cooperative or ProgrammeBorrowerModel.Both
            => Result.Success(FacilityBorrowerType.Cooperative),
        ProgrammeParticipantType.Cooperative
            => Result.Failure<FacilityBorrowerType>("Under the member structure the cooperative's line is never booked in its own name."),
        ProgrammeParticipantType.CooperativeMember when model is ProgrammeBorrowerModel.Member or ProgrammeBorrowerModel.Both
            => Result.Success(FacilityBorrowerType.CooperativeMember),
        ProgrammeParticipantType.CooperativeMember
            => Result.Failure<FacilityBorrowerType>("Under the cooperative structure a member is never a borrower: membership creates no loan."),
        _ => Result.Failure<FacilityBorrowerType>($"A {participant.ParticipantType} is never a CPF borrower."),
    };

    public async Task<Result<ProgrammeLegalBorrower>> ResolveLegalBorrowerAsync(Guid sourceId, CancellationToken ct = default)
    {
        var mapping = await _programmes.GetMappingAsync(sourceId, ct);
        if (mapping is null || mapping.AdapterType != ProgrammeAdapterType.Cpf)
            return Result.Failure<ProgrammeLegalBorrower>("No CPF facility mapping with that id.");
        var p = await _programmes.GetParticipantAsync(mapping.ParticipantId, ct);
        if (p is null)
            return Result.Failure<ProgrammeLegalBorrower>("The mapping's legal borrower is not recorded.");
        return Result.Success(new ProgrammeLegalBorrower(p.Id, p.SourceParticipantId, mapping.LegalBorrowerType, p.Name, p.BoaAccountNumber, p.CbsClientId,
            p.IsVerified));
    }

    // ── Policy ─────────────────────────────────────────────────────────────────────────────

    public async Task<Result<ProgrammeProductPolicy>> PolicyInForceAsync(string programme, string policyCode, DateOnly on, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(policyCode))
            return Result.Failure<ProgrammeProductPolicy>("No product policy was named.");
        var versions = await _programmes.GetPolicyVersionsAsync(programme, policyCode, ct);
        if (versions.Count == 0)
            return Result.Failure<ProgrammeProductPolicy>($"There is no product policy {policyCode.Trim().ToUpperInvariant()} for {programme}.");
        if (versions.FirstOrDefault(v => v.IsInForce(on)) is { } inForce)
            return Result.Success(inForce);
        return Result.Failure<ProgrammeProductPolicy>(versions.Any(v => v.Status == ProgrammePolicyStatus.PendingApproval)
            ? $"Product policy {policyCode.Trim().ToUpperInvariant()} is waiting for its second-person approval and is not in force."
            : $"Product policy {policyCode.Trim().ToUpperInvariant()} has no approved version in force on {on:dd MMM yyyy}.");
    }

    // ── Mapping ────────────────────────────────────────────────────────────────────────────

    public Result<IReadOnlyList<ProgrammeFacilityMapping>> MapApproved(ProgrammeFinancingApplication application, ProgrammeParticipant applicant,
        IReadOnlyDictionary<Guid, ProgrammeParticipant> members, DateTime nowUtc)
    {
        if (application.Status != ProgrammeApplicationStatus.Approved || application.ApprovedAmount is not { } approved || application.BorrowerModel is not { } model)
            return Result.Failure<IReadOnlyList<ProgrammeFacilityMapping>>("Only an approved application is mapped to facilities.");
        var financed = application.Allocations.Where(a => a.Status == ProgrammeMemberAllocationStatus.Approved && a.SubLimit is > 0).ToList();
        var memberTotal = financed.Sum(a => a.SubLimit!.Value);
        var list = new List<ProgrammeFacilityMapping>();

        if (model == ProgrammeBorrowerModel.Cooperative)
        {
            // Members' sub-limits, if any, are attribution only: one facility, the cooperative's, for the whole approved amount.
            var type = LegalBorrowerType(applicant, model);
            if (type.IsFailure) return Result.Failure<IReadOnlyList<ProgrammeFacilityMapping>>(type.Error);
            list.Add(ProgrammeFacilityMapping.Create(application, applicant, type.Value, null, null, approved, umbrella: false, nowUtc));
            return Result.Success<IReadOnlyList<ProgrammeFacilityMapping>>(list);
        }

        // Member or both: the cooperative's approved line is the umbrella every member facility links to.
        var cooperativeShare = approved - memberTotal;
        var umbrella = ProgrammeFacilityMapping.Create(application, applicant, FacilityBorrowerType.Cooperative, null, null, approved, umbrella: true, nowUtc);
        list.Add(umbrella);
        if (model == ProgrammeBorrowerModel.Both && cooperativeShare > 0)
        {
            // The cooperative borrows what is not allocated to members, under its own reference.
            list.Add(ProgrammeFacilityMapping.Create(application, applicant, FacilityBorrowerType.Cooperative, null, umbrella, cooperativeShare, umbrella: false, nowUtc));
        }
        foreach (var a in financed)
        {
            if (!members.TryGetValue(a.MemberParticipantId, out var member))
                return Result.Failure<IReadOnlyList<ProgrammeFacilityMapping>>($"Member {a.MemberSourceId} is not recorded.");
            var type = LegalBorrowerType(member, model);
            if (type.IsFailure) return Result.Failure<IReadOnlyList<ProgrammeFacilityMapping>>(type.Error);
            list.Add(ProgrammeFacilityMapping.Create(application, member, type.Value, a, umbrella, a.SubLimit!.Value, umbrella: false, nowUtc));
        }
        // Under Both, the umbrella also carries the cooperative's own facility as a child; the umbrella is the line, never a loan.
        return Result.Success<IReadOnlyList<ProgrammeFacilityMapping>>(list);
    }

    private async Task<(ProgrammeFacilityMapping? Mapping, ProgrammeFinancingApplication? Application, ProgrammeParticipant? Borrower,
        ProgrammeProductPolicy? Policy, ProgrammeMemberAllocation? Member)> LoadAsync(Guid sourceId, CancellationToken ct)
    {
        var mapping = await _programmes.GetMappingAsync(sourceId, ct);
        if (mapping is null || mapping.AdapterType != ProgrammeAdapterType.Cpf)
            return (null, null, null, null, null);
        var application = await _programmes.GetApplicationAsync(mapping.ApplicationId, ct);
        var borrower = await _programmes.GetParticipantAsync(mapping.ParticipantId, ct);
        var policy = application is null ? null : await _programmes.GetPolicyAsync(application.PolicyId, ct);
        var member = mapping.MemberAllocationId is { } m ? application?.Allocations.FirstOrDefault(a => a.Id == m) : null;
        return (mapping, application, borrower, policy, member);
    }

    public async Task<Result<CreditFacilityOrigin>> BuildOriginAsync(Guid sourceId, CancellationToken ct = default)
    {
        var (mapping, application, borrower, policy, member) = await LoadAsync(sourceId, ct);
        if (mapping is null)
            return Result.Failure<CreditFacilityOrigin>("No CPF facility mapping with that id.");
        if (mapping.Status == ProgrammeFacilityMappingStatus.Umbrella)
            return Result.Failure<CreditFacilityOrigin>("The cooperative's approved line under the member structure is never booked itself; book each member's facility.");
        if (application is null || borrower is null || policy is null)
            return Result.Failure<CreditFacilityOrigin>("The mapping's application, borrower or policy is missing.");
        return Result.Success(OriginOf(mapping, application, borrower, policy, member));
    }

    public static CreditFacilityOrigin OriginOf(ProgrammeFacilityMapping mapping, ProgrammeFinancingApplication application, ProgrammeParticipant borrower,
        ProgrammeProductPolicy policy, ProgrammeMemberAllocation? member) => new(
        Track: FacilityTrack.Cpf,
        SourceId: mapping.Id,
        Cycle: CreditFacility.SingleCycle,
        FacilityReference: mapping.FacilityReference,
        SourceReference: application.Reference,
        BorrowerPartyName: borrower.Name,
        BorrowerPartyId: borrower.SourceParticipantId,
        BorrowerType: mapping.LegalBorrowerType,
        Programme: application.ProgrammeCode,
        Season: application.Season,
        OfferId: application.CreditApprovalRequestId,
        OfferVersion: null,
        ProductId: policy.LoanProductId,
        CbsProductId: policy.CbsProductId,
        ProductCode: policy.ProductCode,
        Currency: application.Currency,
        ApprovedAmount: mapping.Amount,
        FacilityLimit: mapping.Amount,
        RepaymentAccountNumber: borrower.BoaAccountNumber,
        ProductVersionId: policy.ProductVersionId,
        RequestedAmount: member?.RequestedAmount ?? application.RequestedAmount);

    public async Task<Result<FacilityBookingReadinessDto>> ReadinessAsync(Guid sourceId, decimal? amount, bool extended, CancellationToken ct = default)
    {
        var (mapping, application, borrower, policy, member) = await LoadAsync(sourceId, ct);
        if (mapping is null || application is null || borrower is null || policy is null)
            return Result.Failure<FacilityBookingReadinessDto>("CPF facility mapping not found.");
        var product = await _products.GetByIdAsync(policy.LoanProductId, ct);
        var facility = await _facilities.GetBySourceAsync(FacilityTrack.Cpf, mapping.Id, CreditFacility.SingleCycle, ct);
        var open = _servicing is null ? [] : (await _servicing.GetExceptionsAsync(application.Id, ct))
            .Concat(facility is null ? [] : await _servicing.GetExceptionsAsync(facility.Id, ct))
            .Where(x => x.Status == ServicingExceptionStatus.Open).ToList();

        var approved = application.Status == ProgrammeApplicationStatus.Approved && application.CreditApprovalRequestId is not null && mapping.IsBookable;
        var guaranteesOk = !policy.GuaranteeReferencesRequired || application.Guarantees.Count > 0;
        var memberOk = member is null || member.Status == ProgrammeMemberAllocationStatus.Approved;
        var policyApproved = policy.Status is ProgrammePolicyStatus.Active or ProgrammePolicyStatus.Superseded;
        var conditions = new List<FacilityReadinessConditionDto>
        {
            new(ReadinessConditions.DecisionApproved, "The credit decision is approved", approved,
                approved ? $"Approved through {application.CreditApprovalReference}." : $"The application is {application.Status}; the mapping is {mapping.Status}."),
            // CPF has no separate offer acceptance in slice A: the approved credit decision is the offer the cooperative applied for.
            new(ReadinessConditions.OfferAccepted, "The approved offer stands", approved, approved ? null : "No approved credit decision."),
            new(ReadinessConditions.ConditionsMet, "Programme conditions are met (guarantee evidence, member financed)", guaranteesOk && memberOk,
                !guaranteesOk ? $"Policy {policy.PolicyCode} needs the cooperative's guarantee references." : !memberOk ? "The member's allocation is not approved." : null),
            new(ReadinessConditions.BorrowerVerified, "The legal borrower is verified and known to core banking",
                borrower.IsVerified && borrower.CbsClientId is > 0 && !string.IsNullOrWhiteSpace(borrower.BoaAccountNumber),
                borrower.IsVerified ? null : $"{borrower.Name}'s registration and BOA account have not been verified by two people."),
            new(ReadinessConditions.ProductValid, "An approved product policy linked to core banking", policyApproved && policy.CbsProductId > 0 && product?.FineractProductId is > 0,
                !policyApproved ? $"Policy {policy.PolicyCode} v{policy.VersionNumber} is {policy.Status}." : product is null ? "The loan product was not found." : null),
            new(ReadinessConditions.AmountAndCurrency, "The approved amount and currency are set", mapping.Amount > 0,
                $"{mapping.Currency} {mapping.Amount:N2}"),
            new(ReadinessConditions.NoHold, "Nothing holds the application", open.Count == 0,
                open.Count == 0 ? null : $"{open.Count} open exception(s): " + string.Join(", ", open.Select(x => x.ExceptionType).Distinct()) + "."),
            NotBooked(facility),
        };
        if (extended)
        {
            conditions.Add(new(ReadinessConditions.OfferCurrent, "The approved decision is the current one", approved && (facility?.OfferId is null || facility.OfferId == application.CreditApprovalRequestId),
                facility?.OfferId is { } o && o != application.CreditApprovalRequestId ? "The facility was recorded on a different decision." : null));
            conditions.Add(new(ReadinessConditions.SecurityVerified, "The guarantee evidence is recorded", guaranteesOk, guaranteesOk ? null : "No guarantee references."));
            var sameBorrower = facility is null || (facility.BorrowerPartyId == borrower.SourceParticipantId && facility.BorrowerType == mapping.LegalBorrowerType);
            var sameProgramme = facility is null || string.Equals(facility.Programme, application.ProgrammeCode, StringComparison.OrdinalIgnoreCase);
            conditions.Add(new(ReadinessConditions.ProgrammeAndBorrower, "The borrower and programme are correct", sameBorrower && sameProgramme,
                !sameBorrower ? $"The facility names {facility!.BorrowerPartyName}, not the mapping's borrower." : !sameProgramme ? "The facility is under another programme." : null));
            var booking = amount ?? mapping.Amount;
            conditions.Add(new(ReadinessConditions.WithinAuthority, "The amount is within the approved authority", booking > 0 && booking <= mapping.Amount,
                $"{mapping.Currency} {booking:N2} of {mapping.Currency} {mapping.Amount:N2} approved."));
        }
        return Result.Success(new FacilityBookingReadinessDto(FacilityTrack.Cpf, mapping.Id, application.Reference, CreditFacility.SingleCycle,
            mapping.FacilityReference, conditions.All(c => c.Passed), conditions));
    }

    private static FacilityReadinessConditionDto NotBooked(CreditFacility? facility)
    {
        var booked = facility?.IsLive == true;
        return new(ReadinessConditions.NotAlreadyBooked, "The loan has not already been booked", !booked,
            booked ? $"Already booked as loan {facility!.CbsLoanAccountNumber}." : facility?.CbsLoanId is { } id ? $"Core banking holds loan {id}; booking resumes it." : null);
    }

    public async Task<Result<ProgrammeBookingTerms>> BookingTermsAsync(Guid sourceId, CancellationToken ct = default)
    {
        var (mapping, application, borrower, policy, _) = await LoadAsync(sourceId, ct);
        if (mapping is null || application is null || borrower is null || policy is null)
            return Result.Failure<ProgrammeBookingTerms>("CPF facility mapping not found.");
        if (!mapping.IsBookable)
            return Result.Failure<ProgrammeBookingTerms>($"Mapping {mapping.FacilityReference} is {mapping.Status}; it is not booked.");
        if (!borrower.IsVerified || borrower.CbsClientId is not > 0 || string.IsNullOrWhiteSpace(borrower.BoaAccountNumber))
            return Result.Failure<ProgrammeBookingTerms>($"{borrower.Name} is not verified to a core banking client.");
        if (policy.Status is not (ProgrammePolicyStatus.Active or ProgrammePolicyStatus.Superseded))
            return Result.Failure<ProgrammeBookingTerms>($"Policy {policy.PolicyCode} v{policy.VersionNumber} is {policy.Status}; nothing is booked on it.");
        return Result.Success(new ProgrammeBookingTerms(borrower.CbsClientId.Value, policy.CbsProductId, policy.TenorMonths, mapping.Amount,
            borrower.BoaAccountNumber!, mapping.FacilityReference, policy.Id, policy.VersionNumber));
    }

    public async Task<string?> RepaymentAccountAsync(Guid sourceId, CancellationToken ct = default)
    {
        var mapping = await _programmes.GetMappingAsync(sourceId, ct);
        return mapping is null ? null : (await _programmes.GetParticipantAsync(mapping.ParticipantId, ct))?.BoaAccountNumber;
    }

    // ── Updates ────────────────────────────────────────────────────────────────────────────

    public string ParticipantTypeOf(CreditFacility facility) => ServicingPortalVocabulary.ParticipantType(facility.BorrowerType);

    public async Task<ProgrammePortalTarget?> PortalTargetAsync(Guid subjectId, CancellationToken ct = default)
    {
        // The subject is an application (updates before any facility), or a mapping (a facility's source).
        var application = await _programmes.GetApplicationAsync(subjectId, ct);
        if (application is null && await _programmes.GetMappingAsync(subjectId, ct) is { } mapping)
            application = await _programmes.GetApplicationAsync(mapping.ApplicationId, ct);
        if (application is null || application.AdapterType != ProgrammeAdapterType.Cpf)
            return null;
        var cooperative = await _programmes.GetParticipantAsync(application.ApplicantParticipantId, ct);
        return new ProgrammePortalTarget(SwitchProgrammes.Cpf, cooperative?.CallbackUrl);
    }
}
