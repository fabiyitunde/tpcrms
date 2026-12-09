using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Programmes;

/// <summary>
/// RH-SHF expressed through the programme adapter contract (CRMS-LR-019 A19-IFACE, ADP-026, DOD-12). RH-SHF keeps every one of its own
/// paths: its identity says <see cref="ProgrammeAdapterIdentity.RoutesThroughAdapter"/> false, so the registry never routes the shared
/// booking, readiness or origin code through this class and nothing RH-SHF does changes. What it shows is that the contract fits RH-SHF
/// as it is: the FAC is both applicant and legal borrower, the product policy is the one active RH-SHF product, the facility origin is the
/// one the shared booking builds today, and updates go to the case's own portal callback.
/// </summary>
public class RhshfFinancingAdapter : IProgrammeFinancingAdapter
{
    private readonly IRhshfCreditProfileRepository _profiles;
    private readonly IRhshfOfferRepository _offers;
    private readonly ILoanProductRepository _products;

    public RhshfFinancingAdapter(IRhshfCreditProfileRepository profiles, IRhshfOfferRepository offers, ILoanProductRepository products)
    {
        _profiles = profiles;
        _offers = offers;
        _products = products;
    }

    public static readonly ProgrammeAdapterIdentity RhshfIdentity = new(
        ProgrammeCode: SwitchProgrammes.Rhshf,
        AdapterType: null,
        Track: FacilityTrack.Rhshf,
        Label: "RH-SHF",
        SwitchName: FinancialSwitchNames.LoanRepaymentEngineEnabled,
        ApplicantTypes: [],
        LegalBorrowerTypes: [FacilityBorrowerType.Fac],
        PortalEvents: true,
        SourceSystem: "RHSHF_PORTAL",
        RoutesThroughAdapter: false);

    public ProgrammeAdapterIdentity Identity => RhshfIdentity;

    private const string OwnPaths = "RH-SHF keeps its own case, offer and booking paths; it is described by the adapter contract, not routed through it.";

    public Result ValidateProgramme(string? programme) =>
        SwitchProgrammes.Canonical(programme) == SwitchProgrammes.Rhshf ? Result.Success() : Result.Failure($"Programme {programme} is not RH-SHF.");

    /// <summary>RH-SHF's applicant and borrower is a FAC, which is not a programme participant record: no participant type is RH-SHF's.</summary>
    public Result ValidateParticipantType(ProgrammeParticipantType type, bool asApplicant) =>
        Result.Failure($"RH-SHF's applicant and borrower is a FAC, never a {type}.");

    /// <summary>RH-SHF repays from the FAC's own account, and by grain only where the grain switches are on (checked on the posting).</summary>
    public Result ValidateChannel(ProgrammeProductPolicy policy, string channel) => Result.Failure(OwnPaths);

    public Result<FacilityBorrowerType> LegalBorrowerType(ProgrammeParticipant participant, ProgrammeBorrowerModel model) =>
        Result.Failure<FacilityBorrowerType>("An RH-SHF borrower is always the FAC on its case.");

    public async Task<Result<ProgrammeLegalBorrower>> ResolveLegalBorrowerAsync(Guid sourceId, CancellationToken ct = default)
    {
        var profile = await _profiles.GetByIdAsync(sourceId, ct);
        return profile is null
            ? Result.Failure<ProgrammeLegalBorrower>("Case not found.")
            : Result.Success(new ProgrammeLegalBorrower(profile.Id, profile.FacId == Guid.Empty ? "" : profile.FacId.ToString(), FacilityBorrowerType.Fac,
                profile.CompanyName, profile.BoaAccountNumber, null, !string.IsNullOrWhiteSpace(profile.BoaAccountNumber)));
    }

    public Task<Result<ProgrammeProductPolicy>> PolicyInForceAsync(string programme, string policyCode, DateOnly on, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<ProgrammeProductPolicy>("RH-SHF lends on the one active RH-SHF loan product and its product versions (CRMS-LR-002)."));

    public Result<IReadOnlyList<ProgrammeFacilityMapping>> MapApproved(ProgrammeFinancingApplication application, ProgrammeParticipant applicant,
        IReadOnlyDictionary<Guid, ProgrammeParticipant> members, DateTime nowUtc) =>
        Result.Failure<IReadOnlyList<ProgrammeFacilityMapping>>(OwnPaths);

    /// <summary>The facility origin the shared booking builds for an RH-SHF case today, for its current cycle.</summary>
    public async Task<Result<CreditFacilityOrigin>> BuildOriginAsync(Guid sourceId, CancellationToken ct = default)
    {
        var profile = await _profiles.GetByIdAsync(sourceId, ct);
        if (profile is null)
            return Result.Failure<CreditFacilityOrigin>("Case not found.");
        var cycle = profile.CurrentCycleNumber;
        if (profile.ApprovedAmount is not > 0)
            return Result.Failure<CreditFacilityOrigin>("This cycle has no approved amount.");
        var offer = await _offers.GetByProfileAndCycleAsync(profile.Id, cycle, ct);
        var product = await _products.GetActiveRhshfProductAsync(ct);
        return Result.Success(FacilityOrigins.ForRhshf(profile, cycle, profile.ApprovedAmount.Value, offer, product));
    }

    public Task<Result<FacilityBookingReadinessDto>> ReadinessAsync(Guid sourceId, decimal? amount, bool extended, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<FacilityBookingReadinessDto>(OwnPaths));

    public Task<Result<ProgrammeBookingTerms>> BookingTermsAsync(Guid sourceId, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<ProgrammeBookingTerms>(OwnPaths));

    public async Task<string?> RepaymentAccountAsync(Guid sourceId, CancellationToken ct = default) =>
        (await _profiles.GetByIdAsync(sourceId, ct))?.BoaAccountNumber;

    public string ParticipantTypeOf(CreditFacility facility) => ServicingPortalVocabulary.ParticipantType(facility.BorrowerType);

    public async Task<ProgrammePortalTarget?> PortalTargetAsync(Guid subjectId, CancellationToken ct = default) =>
        await _profiles.GetByIdAsync(subjectId, ct) is { } profile ? new ProgrammePortalTarget(SwitchProgrammes.Rhshf, profile.CallbackUrl) : null;
}
