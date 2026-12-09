using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Application.Programmes;

// The programme financing adapter contract (CRMS-LR-019 §3, §14, A19-IFACE, DOD-02). One financial engine, many programmes: an adapter
// says who a programme's participants and legal borrowers are, which product policy it lends under, how an approved decision maps to
// facilities, what a booking sends, where its updates go and what it refuses. It never posts, never keeps a ledger and never decides
// money: booking is the shared LR-003 booking with the LR-012 engine's approval, repayments the shared cash routes and the LR-013 posting
// orchestrator, corrections LR-014, balances core banking's. See docs/loan-repayment/lr-019-adapters.md.

/// <summary>
/// What a programme is (A19-IFACE identity): its canonical code, the track its facilities carry, the switch that gates it, who may apply
/// and who may be a legal borrower, and whether a portal hears its updates.
/// </summary>
/// <param name="RoutesThroughAdapter">True when the shared booking, readiness and origin code reach this programme through its adapter.
/// False for RH-SHF, which keeps its own paths unchanged and is only described by its adapter.</param>
public sealed record ProgrammeAdapterIdentity(
    string ProgrammeCode,
    ProgrammeAdapterType? AdapterType,
    FacilityTrack Track,
    string Label,
    string SwitchName,
    IReadOnlyList<ProgrammeParticipantType> ApplicantTypes,
    IReadOnlyList<FacilityBorrowerType> LegalBorrowerTypes,
    bool PortalEvents,
    string SourceSystem,
    bool RoutesThroughAdapter);

/// <summary>The legal borrower a facility is booked for (A19-COOP: the portal sends a participant; the CRMS resolves the borrower).</summary>
public sealed record ProgrammeLegalBorrower(
    Guid ParticipantId,
    string ParticipantSourceId,
    FacilityBorrowerType BorrowerType,
    string Name,
    string? BoaAccountNumber,
    long? CbsClientId,
    bool Verified);

/// <summary>What the shared booking sends core banking for a programme facility. The rate is never here: core banking's product holds it.</summary>
public sealed record ProgrammeBookingTerms(
    long CbsClientId,
    int CbsProductId,
    int TenorMonths,
    decimal Principal,
    string RepaymentAccountNumber,
    string ExternalId,
    Guid PolicyId,
    int PolicyVersion);

/// <summary>Resolves who is legally liable (CPF-003, NAP-002, DOD-03). Membership or beneficiary status never makes a borrower.</summary>
public interface IProgrammeBorrowerResolver
{
    /// <summary>The borrower type a participant would carry under a borrower structure, or a refusal when it may not borrow at all
    /// (a farmer beneficiary, say, or a member under the cooperative structure).</summary>
    Result<FacilityBorrowerType> LegalBorrowerType(ProgrammeParticipant participant, ProgrammeBorrowerModel model);

    /// <summary>The legal borrower of the facility a mapping (the facility's source) books.</summary>
    Task<Result<ProgrammeLegalBorrower>> ResolveLegalBorrowerAsync(Guid sourceId, CancellationToken ct = default);
}

/// <summary>Finds the product policy a programme lends under (A19-POLICY, ADP-019, ADP-020).</summary>
public interface IProgrammeProductPolicyProvider
{
    /// <summary>The approved version in force on the date, or a refusal saying whether there is none or it is not approved.</summary>
    Task<Result<ProgrammeProductPolicy>> PolicyInForceAsync(string programme, string policyCode, DateOnly on, CancellationToken ct = default);
}

/// <summary>Maps an approved decision to facilities and the facilities to the shared booking (CPF-005, A19-TBL, DOD-04).</summary>
public interface IProgrammeFacilityMapper
{
    /// <summary>One mapping per legal borrower, from the approved application. Pure: the caller saves.</summary>
    Result<IReadOnlyList<ProgrammeFacilityMapping>> MapApproved(ProgrammeFinancingApplication application, ProgrammeParticipant applicant,
        IReadOnlyDictionary<Guid, ProgrammeParticipant> members, DateTime nowUtc);

    /// <summary>The shared facility record's origin for a facility whose source is the mapping.</summary>
    Task<Result<CreditFacilityOrigin>> BuildOriginAsync(Guid sourceId, CancellationToken ct = default);

    /// <summary>The LR-003 readiness conditions for the mapping's booking.</summary>
    Task<Result<FacilityBookingReadinessDto>> ReadinessAsync(Guid sourceId, decimal? amount, bool extended, CancellationToken ct = default);

    /// <summary>What the shared booking sends core banking.</summary>
    Task<Result<ProgrammeBookingTerms>> BookingTermsAsync(Guid sourceId, CancellationToken ct = default);

    /// <summary>The BOA account the borrower repays from.</summary>
    Task<string?> RepaymentAccountAsync(Guid sourceId, CancellationToken ct = default);
}

/// <summary>How the programme's repayments and updates are described (A19-EVT, CPF-010, NAP-010).</summary>
public interface IProgrammeRepaymentContractMapper
{
    /// <summary>The participant type every update about the facility carries.</summary>
    string ParticipantTypeOf(CreditFacility facility);

    /// <summary>Where updates about a subject (an application, a mapping, or a facility's source) go, with the programme they carry.
    /// Null when the subject is not this programme's, or the programme has no portal.</summary>
    Task<ProgrammePortalTarget?> PortalTargetAsync(Guid subjectId, CancellationToken ct = default);
}

/// <summary>What the adapter refuses (A19-EXC, A19-SEC, ADP-017, ADP-018, ADP-021, ADP-025).</summary>
public interface IProgrammeIntegrationValidator
{
    /// <summary>The programme code is this adapter's (a specific programme of the family counts).</summary>
    Result ValidateProgramme(string? programme);

    /// <summary>The participant type may appear in this programme (as an applicant when <paramref name="asApplicant"/>).</summary>
    Result ValidateParticipantType(ProgrammeParticipantType type, bool asApplicant);

    /// <summary>The repayment channel is one the product policy allows; grain only where grain is enabled explicitly.</summary>
    Result ValidateChannel(ProgrammeProductPolicy policy, string channel);
}

/// <summary>One programme's adapter: the whole contract.</summary>
public interface IProgrammeFinancingAdapter
    : IProgrammeBorrowerResolver, IProgrammeProductPolicyProvider, IProgrammeFacilityMapper, IProgrammeRepaymentContractMapper, IProgrammeIntegrationValidator
{
    ProgrammeAdapterIdentity Identity { get; }
}

/// <summary>Where a programme subject's updates go.</summary>
public sealed record ProgrammePortalTarget(string Programme, string? CallbackUrl);

/// <summary>Every programme adapter the host knows, found by track or programme code.</summary>
public interface IProgrammeAdapterRegistry
{
    IReadOnlyList<IProgrammeFinancingAdapter> All { get; }

    /// <summary>The adapter the shared code routes a track through, or null for a track that keeps its own paths.</summary>
    IProgrammeFinancingAdapter? ForTrack(FacilityTrack track);

    /// <summary>The adapter for a programme code (a specific programme of the family counts), or null.</summary>
    IProgrammeFinancingAdapter? ForProgramme(string? programme);

    /// <summary>The first adapter that recognises the subject as its own, with its portal target.</summary>
    Task<ProgrammePortalTarget?> PortalTargetAsync(Guid subjectId, CancellationToken ct = default);
}

public class ProgrammeAdapterRegistry : IProgrammeAdapterRegistry
{
    public ProgrammeAdapterRegistry(IEnumerable<IProgrammeFinancingAdapter> adapters) => All = adapters.ToList();

    public IReadOnlyList<IProgrammeFinancingAdapter> All { get; }

    public IProgrammeFinancingAdapter? ForTrack(FacilityTrack track) =>
        All.FirstOrDefault(a => a.Identity.Track == track && a.Identity.RoutesThroughAdapter);

    public IProgrammeFinancingAdapter? ForProgramme(string? programme)
    {
        var code = SwitchProgrammes.Canonical(programme);
        return code is null ? null : All.FirstOrDefault(a => a.Identity.ProgrammeCode == code);
    }

    public async Task<ProgrammePortalTarget?> PortalTargetAsync(Guid subjectId, CancellationToken ct = default)
    {
        foreach (var adapter in All.Where(a => a.Identity.RoutesThroughAdapter))
            if (await adapter.PortalTargetAsync(subjectId, ct) is { } target)
                return target;
        return null;
    }
}

/// <summary>The tracks whose servicing updates go to a portal through the shared outbox: RH-SHF, and CPF, whose programme source is
/// the same portal. Corporate and NAMP have none. NAPEIFP's updates are raised (programme NAPEIFP) only while ServicingPortalEventsEnabled
/// is on for NAPEIFP, and go only to a callback its ESP registered: under N1 (no portal) the switch stays off and nothing is sent.</summary>
public static class ServicingPortalTracks
{
    public static bool Sends(FacilityTrack track) => track is FacilityTrack.Rhshf or FacilityTrack.Cpf or FacilityTrack.Napeifp;
}
