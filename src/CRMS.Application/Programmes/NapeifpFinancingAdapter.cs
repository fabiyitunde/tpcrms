using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Programmes;

/// <summary>
/// The NAPEIFP energy financing adapter (CRMS-LR-019 slice B, NAP-001 to NAP-010): solar irrigation kits, electric cargo tricycles and other
/// approved energy assets financed through Energy Service Providers. A new track (<see cref="FacilityTrack.Napeifp"/>): NAMP is not reused.
/// <list type="bullet">
/// <item>The applicant is the ESP, mapped to its accreditation record (NAP-001), and the ESP is the only legal borrower (NAP-002, the
/// bank's NapeifpBorrower setting, default and only value Esp).</item>
/// <item>Farmers are beneficiaries with their eligibility and lease-to-own arrangement kept as programme records; a farmer is never a BOA
/// borrower and never has a BOA facility (NAP-003, ADP-009).</item>
/// <item>The ESP's credit decision is the shared LR-012 programme credit approval, kept apart from farmer eligibility (NAP-005); the facility
/// is the one shared CreditFacility booked through LR-003 and core banking (NAP-006); the schedule is core banking's product's, recorded through
/// LR-004 (NAP-007).</item>
/// <item>Repayment is by bank transfer or virtual account (NAP-010); grain is never offered. Assets, installation evidence and the REA subsidy
/// are tracked by <see cref="NapeifpProgrammeService"/>, apart from the loan (NAP-004, NAP-008, NAP-009).</item>
/// </list>
/// Under decision N1 (default: ESPs and farmers do not use the RH-SHF portal) NAPEIFP's intake is staff-side; its updates carry programme
/// NAPEIFP and participant type ESP, and go only to a callback an ESP registered, while ServicingPortalEventsEnabled is on for NAPEIFP.
/// </summary>
public class NapeifpFinancingAdapter : IProgrammeFinancingAdapter
{
    /// <summary>The CRMS itself: staff record ESPs, farmers and applications from the programme's own records (N1).</summary>
    public const string StaffSourceSystem = "CRMS_STAFF";

    private readonly IProgrammeRepository _programmes;
    private readonly ICreditFacilityRepository _facilities;
    private readonly ILoanProductRepository _products;
    private readonly ILoanServicingRepository? _servicing;

    public NapeifpFinancingAdapter(IProgrammeRepository programmes, ICreditFacilityRepository facilities, ILoanProductRepository products,
        ILoanServicingRepository? servicing = null)
    {
        _programmes = programmes;
        _facilities = facilities;
        _products = products;
        _servicing = servicing;
    }

    public static readonly ProgrammeAdapterIdentity NapeifpIdentity = new(
        ProgrammeCode: SwitchProgrammes.Napeifp,
        AdapterType: ProgrammeAdapterType.Napeifp,
        Track: FacilityTrack.Napeifp,
        Label: "NAPEIFP",
        SwitchName: FinancialSwitchNames.NapeifpRepaymentAdapterEnabled,
        ApplicantTypes: [ProgrammeParticipantType.Esp],
        LegalBorrowerTypes: [FacilityBorrowerType.Esp],
        PortalEvents: true,
        SourceSystem: StaffSourceSystem,
        RoutesThroughAdapter: true);

    public ProgrammeAdapterIdentity Identity => NapeifpIdentity;

    /// <summary>The repayment channels NAPEIFP supports (A19-CHAN): the ESP's bank transfer and the virtual accounts of the shared cash route.</summary>
    public static readonly IReadOnlyList<string> Channels = [ProgrammeChannels.BankTransfer, ProgrammeChannels.VirtualAccount];

    // ── Validation ─────────────────────────────────────────────────────────────────────────

    public Result ValidateProgramme(string? programme) =>
        SwitchProgrammes.Canonical(programme) == SwitchProgrammes.Napeifp
            ? Result.Success()
            : Result.Failure($"Programme {programme ?? "(none)"} is not NAPEIFP. A NAPEIFP record cannot name another programme.");

    public Result ValidateParticipantType(ProgrammeParticipantType type, bool asApplicant) =>
        asApplicant
            ? type == ProgrammeParticipantType.Esp
                ? Result.Success()
                : Result.Failure($"A NAPEIFP application is made by an Energy Service Provider (participant type ESP), not {type}.")
            : type is ProgrammeParticipantType.Esp or ProgrammeParticipantType.Farmer
                ? Result.Success()
                : Result.Failure($"NAPEIFP has ESPs and their farmer beneficiaries only, not {type}.");

    public Result ValidateChannel(ProgrammeProductPolicy policy, string channel)
    {
        var code = (channel ?? "").Trim().ToUpperInvariant();
        if (code == ProgrammeChannels.GrainOffset)
            return Result.Failure("Grain repayment is not a NAPEIFP repayment route: an ESP repays by bank transfer or virtual account.");
        if (!Channels.Contains(code))
            return Result.Failure($"NAPEIFP collections come by bank transfer or virtual account, not {code}.");
        return policy.AllowsChannel(code)
            ? Result.Success()
            : Result.Failure($"Policy {policy.PolicyCode} does not allow repayment by {code}.");
    }

    // ── Borrower ───────────────────────────────────────────────────────────────────────────

    public Result<FacilityBorrowerType> LegalBorrowerType(ProgrammeParticipant participant, ProgrammeBorrowerModel model) => participant.ParticipantType switch
    {
        ProgrammeParticipantType.Esp when model == ProgrammeBorrowerModel.Esp => Result.Success(FacilityBorrowerType.Esp),
        ProgrammeParticipantType.Esp => Result.Failure<FacilityBorrowerType>($"NAPEIFP lends to the ESP; the {model} structure is not NAPEIFP's."),
        ProgrammeParticipantType.Farmer => Result.Failure<FacilityBorrowerType>(
            "A farmer beneficiary is never a BOA borrower: the farmer's lease-to-own arrangement is with the ESP, and BOA lends to the ESP only."),
        _ => Result.Failure<FacilityBorrowerType>($"A {participant.ParticipantType} is never a NAPEIFP borrower."),
    };

    public async Task<Result<ProgrammeLegalBorrower>> ResolveLegalBorrowerAsync(Guid sourceId, CancellationToken ct = default)
    {
        var mapping = await _programmes.GetMappingAsync(sourceId, ct);
        if (mapping is null || mapping.AdapterType != ProgrammeAdapterType.Napeifp)
            return Result.Failure<ProgrammeLegalBorrower>("No NAPEIFP facility mapping with that id.");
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
        var versions = (await _programmes.GetPolicyVersionsAsync(programme, policyCode, ct)).Where(v => v.AdapterType == ProgrammeAdapterType.Napeifp).ToList();
        if (versions.Count == 0)
            return Result.Failure<ProgrammeProductPolicy>($"There is no product policy {policyCode.Trim().ToUpperInvariant()} for {programme}.");
        if (versions.FirstOrDefault(v => v.IsInForce(on)) is { } inForce)
            return Result.Success(inForce);
        return Result.Failure<ProgrammeProductPolicy>(versions.Any(v => v.Status == ProgrammePolicyStatus.PendingApproval)
            ? $"Product policy {policyCode.Trim().ToUpperInvariant()} is waiting for its second-person approval and is not in force."
            : $"Product policy {policyCode.Trim().ToUpperInvariant()} has no approved version in force on {on:dd MMM yyyy}.");
    }

    // ── Mapping ────────────────────────────────────────────────────────────────────────────

    /// <summary>One mapping: the ESP, for the whole approved amount (NAP-002). Farmers listed on the application are beneficiaries and never
    /// get a mapping of their own, whatever figures are attached to them (ADP-009).</summary>
    public Result<IReadOnlyList<ProgrammeFacilityMapping>> MapApproved(ProgrammeFinancingApplication application, ProgrammeParticipant applicant,
        IReadOnlyDictionary<Guid, ProgrammeParticipant> members, DateTime nowUtc)
    {
        if (application.Status != ProgrammeApplicationStatus.Approved || application.ApprovedAmount is not { } approved || application.BorrowerModel is not { } model)
            return Result.Failure<IReadOnlyList<ProgrammeFacilityMapping>>("Only an approved application is mapped to facilities.");
        var type = LegalBorrowerType(applicant, model);
        if (type.IsFailure) return Result.Failure<IReadOnlyList<ProgrammeFacilityMapping>>(type.Error);
        return Result.Success<IReadOnlyList<ProgrammeFacilityMapping>>(
            [ProgrammeFacilityMapping.Create(application, applicant, type.Value, null, null, approved, umbrella: false, nowUtc)]);
    }

    private async Task<(ProgrammeFacilityMapping? Mapping, ProgrammeFinancingApplication? Application, ProgrammeParticipant? Borrower,
        ProgrammeProductPolicy? Policy)> LoadAsync(Guid sourceId, CancellationToken ct)
    {
        var mapping = await _programmes.GetMappingAsync(sourceId, ct);
        if (mapping is null || mapping.AdapterType != ProgrammeAdapterType.Napeifp)
            return (null, null, null, null);
        var application = await _programmes.GetApplicationAsync(mapping.ApplicationId, ct);
        var borrower = await _programmes.GetParticipantAsync(mapping.ParticipantId, ct);
        var policy = application is null ? null : await _programmes.GetPolicyAsync(application.PolicyId, ct);
        return (mapping, application, borrower, policy);
    }

    public async Task<Result<CreditFacilityOrigin>> BuildOriginAsync(Guid sourceId, CancellationToken ct = default)
    {
        var (mapping, application, borrower, policy) = await LoadAsync(sourceId, ct);
        if (mapping is null)
            return Result.Failure<CreditFacilityOrigin>("No NAPEIFP facility mapping with that id.");
        if (application is null || borrower is null || policy is null)
            return Result.Failure<CreditFacilityOrigin>("The mapping's application, ESP or policy is missing.");
        return Result.Success(OriginOf(mapping, application, borrower, policy));
    }

    public static CreditFacilityOrigin OriginOf(ProgrammeFacilityMapping mapping, ProgrammeFinancingApplication application, ProgrammeParticipant esp,
        ProgrammeProductPolicy policy) => new(
        Track: FacilityTrack.Napeifp,
        SourceId: mapping.Id,
        Cycle: CreditFacility.SingleCycle,
        FacilityReference: mapping.FacilityReference,
        SourceReference: application.Reference,
        BorrowerPartyName: esp.Name,
        BorrowerPartyId: esp.SourceParticipantId,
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
        RepaymentAccountNumber: esp.BoaAccountNumber,
        ProductVersionId: policy.ProductVersionId,
        RequestedAmount: application.RequestedAmount);

    public async Task<Result<FacilityBookingReadinessDto>> ReadinessAsync(Guid sourceId, decimal? amount, bool extended, CancellationToken ct = default)
    {
        var (mapping, application, esp, policy) = await LoadAsync(sourceId, ct);
        if (mapping is null || application is null || esp is null || policy is null)
            return Result.Failure<FacilityBookingReadinessDto>("NAPEIFP facility mapping not found.");
        var product = await _products.GetByIdAsync(policy.LoanProductId, ct);
        var facility = await _facilities.GetBySourceAsync(FacilityTrack.Napeifp, mapping.Id, CreditFacility.SingleCycle, ct);
        var assets = await _programmes.GetAssetsForApplicationAsync(application.Id, ct);
        var open = _servicing is null ? [] : (await _servicing.GetExceptionsAsync(application.Id, ct))
            .Concat(facility is null ? [] : await _servicing.GetExceptionsAsync(facility.Id, ct))
            .Where(x => x.Status == ServicingExceptionStatus.Open).ToList();

        var approved = application.Status == ProgrammeApplicationStatus.Approved && application.CreditApprovalRequestId is not null && mapping.IsBookable;
        var guaranteesOk = !policy.GuaranteeReferencesRequired || application.Guarantees.Count > 0;
        var financed = assets.Where(a => a.Status != ProgrammeAssetStatus.Retired).ToList();
        var assetsOk = financed.Count > 0;
        var policyApproved = policy.Status is ProgrammePolicyStatus.Active or ProgrammePolicyStatus.Superseded;
        var conditions = new List<FacilityReadinessConditionDto>
        {
            new(ReadinessConditions.DecisionApproved, "The ESP's credit decision is approved", approved,
                approved ? $"Approved through {application.CreditApprovalReference}." : $"The application is {application.Status}; the mapping is {mapping.Status}."),
            // NAPEIFP has no separate offer acceptance: the approved credit decision is the offer the ESP applied for.
            new(ReadinessConditions.OfferAccepted, "The approved offer stands", approved, approved ? null : "No approved credit decision."),
            new(ReadinessConditions.ConditionsMet, "Programme conditions are met (the financed energy assets are recorded; guarantee evidence)",
                guaranteesOk && assetsOk,
                !assetsOk ? "No energy asset is recorded on the application: record each solar kit, tricycle or other asset by its serial number (NAP-004)."
                : !guaranteesOk ? $"Policy {policy.PolicyCode} needs the ESP's guarantee references." : $"{financed.Count} asset(s) recorded."),
            new(ReadinessConditions.BorrowerVerified, "The ESP is verified and known to core banking",
                esp.IsVerified && esp.CbsClientId is > 0 && !string.IsNullOrWhiteSpace(esp.BoaAccountNumber),
                esp.IsVerified ? null : $"{esp.Name}'s accreditation and BOA account have not been verified by two people."),
            new(ReadinessConditions.ProductValid, "An approved product policy linked to core banking", policyApproved && policy.CbsProductId > 0 && product?.FineractProductId is > 0,
                !policyApproved ? $"Policy {policy.PolicyCode} v{policy.VersionNumber} is {policy.Status}." : product is null ? "The loan product was not found." : null),
            new(ReadinessConditions.AmountAndCurrency, "The approved amount and currency are set", mapping.Amount > 0, $"{mapping.Currency} {mapping.Amount:N2}"),
            new(ReadinessConditions.NoHold, "Nothing holds the application", open.Count == 0,
                open.Count == 0 ? null : $"{open.Count} open exception(s): " + string.Join(", ", open.Select(x => x.ExceptionType).Distinct()) + "."),
            NotBooked(facility),
        };
        if (extended)
        {
            conditions.Add(new(ReadinessConditions.OfferCurrent, "The approved decision is the current one",
                approved && (facility?.OfferId is null || facility.OfferId == application.CreditApprovalRequestId),
                facility?.OfferId is { } o && o != application.CreditApprovalRequestId ? "The facility was recorded on a different decision." : null));
            conditions.Add(new(ReadinessConditions.SecurityVerified, "The guarantee evidence is recorded", guaranteesOk, guaranteesOk ? null : "No guarantee references."));
            var sameBorrower = facility is null || (facility.BorrowerPartyId == esp.SourceParticipantId && facility.BorrowerType == FacilityBorrowerType.Esp);
            var sameProgramme = facility is null || string.Equals(facility.Programme, application.ProgrammeCode, StringComparison.OrdinalIgnoreCase);
            conditions.Add(new(ReadinessConditions.ProgrammeAndBorrower, "The ESP is the borrower and the programme is NAPEIFP", sameBorrower && sameProgramme,
                !sameBorrower ? $"The facility names {facility!.BorrowerPartyName}, not the ESP." : !sameProgramme ? "The facility is under another programme." : null));
            var booking = amount ?? mapping.Amount;
            conditions.Add(new(ReadinessConditions.WithinAuthority, "The amount is within the approved authority", booking > 0 && booking <= mapping.Amount,
                $"{mapping.Currency} {booking:N2} of {mapping.Currency} {mapping.Amount:N2} approved."));
        }
        return Result.Success(new FacilityBookingReadinessDto(FacilityTrack.Napeifp, mapping.Id, application.Reference, CreditFacility.SingleCycle,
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
        var (mapping, _, esp, policy) = await LoadAsync(sourceId, ct);
        if (mapping is null || esp is null || policy is null)
            return Result.Failure<ProgrammeBookingTerms>("NAPEIFP facility mapping not found.");
        if (!mapping.IsBookable)
            return Result.Failure<ProgrammeBookingTerms>($"Mapping {mapping.FacilityReference} is {mapping.Status}; it is not booked.");
        if (mapping.LegalBorrowerType != FacilityBorrowerType.Esp || esp.ParticipantType != ProgrammeParticipantType.Esp)
            return Result.Failure<ProgrammeBookingTerms>("A NAPEIFP facility is booked for the ESP only.");
        if (!esp.IsVerified || esp.CbsClientId is not > 0 || string.IsNullOrWhiteSpace(esp.BoaAccountNumber))
            return Result.Failure<ProgrammeBookingTerms>($"{esp.Name} is not verified to a core banking client.");
        if (policy.Status is not (ProgrammePolicyStatus.Active or ProgrammePolicyStatus.Superseded))
            return Result.Failure<ProgrammeBookingTerms>($"Policy {policy.PolicyCode} v{policy.VersionNumber} is {policy.Status}; nothing is booked on it.");
        return Result.Success(new ProgrammeBookingTerms(esp.CbsClientId.Value, policy.CbsProductId, policy.TenorMonths, mapping.Amount,
            esp.BoaAccountNumber!, mapping.FacilityReference, policy.Id, policy.VersionNumber));
    }

    public async Task<string?> RepaymentAccountAsync(Guid sourceId, CancellationToken ct = default)
    {
        var mapping = await _programmes.GetMappingAsync(sourceId, ct);
        return mapping is null || mapping.AdapterType != ProgrammeAdapterType.Napeifp
            ? null
            : (await _programmes.GetParticipantAsync(mapping.ParticipantId, ct))?.BoaAccountNumber;
    }

    // ── Updates ────────────────────────────────────────────────────────────────────────────

    public string ParticipantTypeOf(CreditFacility facility) => ServicingPortalVocabulary.ParticipantType(facility.BorrowerType);

    public async Task<ProgrammePortalTarget?> PortalTargetAsync(Guid subjectId, CancellationToken ct = default)
    {
        var application = await _programmes.GetApplicationAsync(subjectId, ct);
        if (application is null && await _programmes.GetMappingAsync(subjectId, ct) is { } mapping)
            application = await _programmes.GetApplicationAsync(mapping.ApplicationId, ct);
        if (application is null || application.AdapterType != ProgrammeAdapterType.Napeifp)
            return null;
        // Under N1 no ESP uses the portal: the ESP's own registered callback, if BOA ever gives one, is the only target.
        var esp = await _programmes.GetParticipantAsync(application.ApplicantParticipantId, ct);
        return new ProgrammePortalTarget(SwitchProgrammes.Napeifp, esp?.CallbackUrl);
    }
}
