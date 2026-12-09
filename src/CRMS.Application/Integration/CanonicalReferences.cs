using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Integration;

/// <summary>
/// The identifiers a facility can be found by (CRMS-LR-018 §5). Deliberately no display name, phone number, email or contact
/// person: a borrower is never identified by those, so there is no way to ask for one.
/// </summary>
public enum CanonicalIdentifierKind
{
    /// <summary>The CRMS facility id.</summary>
    FacilityId,
    /// <summary>The CRMS facility reference (FAC-..., NAMP-..., CORP-...).</summary>
    FacilityReference,
    /// <summary>The case reference (RH-SHF) or application number (corporate, NAMP).</summary>
    CaseReference,
    /// <summary>The CRMS credit application id: the RH-SHF credit profile, the NAMP or the corporate application.</summary>
    CreditApplicationId,
    /// <summary>The approved offer the facility was booked on.</summary>
    OfferId,
    /// <summary>Core banking's loan id.</summary>
    CbsLoanId,
    /// <summary>Core banking's loan account number.</summary>
    CbsLoanAccountNumber,
    /// <summary>Core banking's client id: every facility of that legal borrower.</summary>
    CbsClientId,
    /// <summary>The programme participant id in its source system (the portal's FAC id, the corporate customer number).</summary>
    ParticipantId,
    /// <summary>The RH-SHF portal's submission id for the case.</summary>
    PortalSubmissionId,
    /// <summary>A mirrored core banking transaction (LoanFinancialEvent id).</summary>
    FinancialEventId,
    /// <summary>A repayment schedule version.</summary>
    ScheduleVersionId,
    /// <summary>A repayment transaction reference: core banking's transaction id or the external id the CRMS posted under.</summary>
    RepaymentTransactionReference,
}

/// <summary>
/// One facility with every canonical identifier the integration keys on (CRMS-LR-018 §5). The display name is carried for
/// people to read and is never a key.
/// </summary>
public record CanonicalReference(
    Guid FacilityId,
    string FacilityReference,
    string Track,
    /// <summary>The programme's canonical switch code (RHSHF, NAMP, CORPORATE, CPF, ...).</summary>
    string Programme,
    /// <summary>The programme as the case carries it (RH-SHF-DRY-2026), when it has one.</summary>
    string? ProgrammeCode,
    string? Season,
    /// <summary>The canonical borrower key: source system and participant id, "RHSHF_PORTAL:{fac id}". Null when the track has no
    /// participant id of its own (NAMP before its adapter names one).</summary>
    string? BorrowerKey,
    string SourceSystem,
    string? ParticipantId,
    string LegalBorrowerType,
    string BorrowerDisplayName,
    /// <summary>The cross-reference row that ties the participant to its core banking client, when one is recorded.</summary>
    Guid? BorrowerLinkId,
    Guid CreditApplicationId,
    string CaseReference,
    int Cycle,
    Guid? OfferId,
    int? OfferVersion,
    Guid? ProductId,
    string? ProductCode,
    int? ProductVersion,
    long? CbsLoanId,
    string? CbsLoanAccountNumber,
    long? CbsClientId,
    Guid? PortalSubmissionId,
    Guid? ActiveScheduleVersionId,
    string FacilityStatus,
    /// <summary>The logical lifecycle stage the facility is at (CRMS-LR-018 §6).</summary>
    string LifecycleStage);

/// <summary>What an identifier resolved to. More than one match is reported as it is, never merged into one borrower.</summary>
public record CanonicalResolution(CanonicalIdentifierKind Kind, string Value, IReadOnlyList<CanonicalReference> Matches)
{
    public bool Found => Matches.Count > 0;
    /// <summary>More than one legal borrower matched: the caller must choose, nothing is merged.</summary>
    public bool SpansBorrowers => Matches.Select(m => m.BorrowerKey ?? m.FacilityId.ToString()).Distinct().Count() > 1;
}

/// <summary>Resolves any canonical identifier to the facilities it names, with all their identifiers (CRMS-LR-018 §5). Read-only.</summary>
public interface ICanonicalReferenceResolver
{
    Task<CanonicalResolution> ResolveAsync(CanonicalIdentifierKind kind, string value, CancellationToken ct = default);
}

public enum BorrowerLinkOutcome
{
    /// <summary>CanonicalBorrowerLinks is off for the facility's programme and product: nothing written.</summary>
    SwitchedOff,
    /// <summary>The facility has no participant id or no core banking client yet.</summary>
    NothingToLink,
    Linked,
    AlreadyLinked,
    /// <summary>The participant is already tied to another client, or the client to another participant: raised, not linked.</summary>
    Conflict,
}

/// <summary>Records the canonical borrower link for a facility (CRMS-LR-018 INT-005, INT-006), behind CanonicalBorrowerLinks.</summary>
public interface IBorrowerPartyLinker
{
    Task<BorrowerLinkOutcome> LinkAsync(CreditFacility facility, CancellationToken ct = default);

    /// <summary>Every facility with a core banking client, one at a time. Counts by outcome.</summary>
    Task<IReadOnlyDictionary<BorrowerLinkOutcome, int>> LinkAllAsync(CancellationToken ct = default);
}

// ── Staff: resolve an identifier ─────────────────────────────────────────────────────────────────

/// <summary>
/// Who may resolve an identifier to its facilities, borrower keys and core banking references (CRMS-LR-018 §5, INT-024): the people who
/// run the switches and the borrower links (system administrator, risk manager), the servicing controls that work the money (Internal
/// and Financial Control makers and checkers) and the auditor. Roles are read from the database at the moment of the call.
/// </summary>
public static class CanonicalReferenceRoles
{
    public static readonly string[] Readers =
    [
        Roles.SystemAdmin, Roles.RiskManager, Roles.InternalControlMaker, Roles.InternalControlChecker, Roles.FinancialControlMaker,
        Roles.FinancialControlChecker, Roles.Auditor,
    ];
}

public record ResolveCanonicalReferenceQuery(CanonicalIdentifierKind Kind, string Value, Guid UserId) : IRequest<ApplicationResult<CanonicalResolution>>;

public class ResolveCanonicalReferenceHandler : IRequestHandler<ResolveCanonicalReferenceQuery, ApplicationResult<CanonicalResolution>>
{
    public const string NotPermitted = "Only a system administrator, a risk manager, Internal or Financial Control, or an auditor can look up canonical references.";

    private readonly ICanonicalReferenceResolver _resolver;
    private readonly IRoleRepository _roles;

    public ResolveCanonicalReferenceHandler(ICanonicalReferenceResolver resolver, IRoleRepository roles)
    {
        _resolver = resolver;
        _roles = roles;
    }

    public async Task<ApplicationResult<CanonicalResolution>> Handle(ResolveCanonicalReferenceQuery request, CancellationToken ct = default)
    {
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        if (!roles.Any(r => CanonicalReferenceRoles.Readers.Contains(r, StringComparer.Ordinal)))
            return ApplicationResult<CanonicalResolution>.Failure(NotPermitted);
        if (string.IsNullOrWhiteSpace(request.Value))
            return ApplicationResult<CanonicalResolution>.Failure("Give the identifier to look up.");
        var found = await _resolver.ResolveAsync(request.Kind, request.Value.Trim(), ct);
        // Account numbers are shown masked, as everywhere else on staff screens; the lookup itself still takes a full number.
        return ApplicationResult<CanonicalResolution>.Success(found with
        {
            Matches = found.Matches.Select(m => m with { CbsLoanAccountNumber = CreditFacility.Mask(m.CbsLoanAccountNumber) }).ToList(),
        });
    }
}

// ── Staff: link every booked facility's borrower now (the back-fill) ─────────────────────────────

public record LinkBorrowerPartiesCommand(Guid UserId) : IRequest<ApplicationResult<IReadOnlyDictionary<BorrowerLinkOutcome, int>>>;

public class LinkBorrowerPartiesHandler : IRequestHandler<LinkBorrowerPartiesCommand, ApplicationResult<IReadOnlyDictionary<BorrowerLinkOutcome, int>>>
{
    private readonly IBorrowerPartyLinker _linker;
    private readonly IRoleRepository _roles;

    public LinkBorrowerPartiesHandler(IBorrowerPartyLinker linker, IRoleRepository roles)
    {
        _linker = linker;
        _roles = roles;
    }

    public async Task<ApplicationResult<IReadOnlyDictionary<BorrowerLinkOutcome, int>>> Handle(LinkBorrowerPartiesCommand request, CancellationToken ct = default)
    {
        // Roles from the database. It writes identifiers only, never a figure, so one person may run it.
        var roles = (await _roles.GetUserRolesAsync(request.UserId, ct)).Select(r => r.Name).ToList();
        if (!FinancialControlRoles.CanControl(roles))
            return ApplicationResult<IReadOnlyDictionary<BorrowerLinkOutcome, int>>.Failure(
                "Only a system administrator or a risk manager can link borrowers.");
        return ApplicationResult<IReadOnlyDictionary<BorrowerLinkOutcome, int>>.Success(await _linker.LinkAllAsync(ct));
    }
}
