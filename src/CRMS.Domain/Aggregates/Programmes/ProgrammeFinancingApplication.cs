using System.Security.Cryptography;
using System.Text;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;

namespace CRMS.Domain.Aggregates.Programmes;

/// <summary>A member the application asks financing for, as the source sent it.</summary>
public sealed record ProgrammeMemberRequest(string MemberSourceId, decimal RequestedAmount);

/// <summary>A guarantee reference the source sent with the application.</summary>
public sealed record ProgrammeGuaranteeRequest(ProgrammeGuaranteeKind Kind, string Reference, string? GuarantorName, decimal? Amount, string? EvidenceHash);

/// <summary>An application as the programme source sent it.</summary>
public sealed record ProgrammeApplicationDetails(
    string ProgrammeCode,
    ProgrammeAdapterType AdapterType,
    string SourceSystem,
    string SourceApplicationId,
    int SourceVersion,
    string PolicyCode,
    decimal RequestedAmount,
    string Currency,
    string? Season,
    string? Commodity,
    IReadOnlyList<ProgrammeMemberRequest> Members,
    IReadOnlyList<ProgrammeGuaranteeRequest> Guarantees,
    string? CorrelationId);

/// <summary>A credit officer's proposal for the approval engine: the amount, the borrower structure and each member's sub-limit.</summary>
public sealed record ProgrammeCreditProposal(
    decimal ApprovedAmount,
    ProgrammeBorrowerModel BorrowerModel,
    IReadOnlyList<(Guid MemberParticipantId, decimal SubLimit)> SubLimits,
    Guid? CreditApplicationId,
    string? CreditAssessmentReference,
    string Note);

/// <summary>
/// One programme credit application (CRMS-LR-019 A19-TBL, CPF-004, CPF-005): what a cooperative applied for through its programme
/// source, the product policy version it applies under, and the credit decision taken on it through the LR-012 approval engine. Keyed on
/// the source's application id (ADP-015: a resend is the same application; the database holds one row per programme and source id).
/// <para>
/// Nothing here is owed. An approved application maps to one facility per legal borrower (<see cref="ProgrammeFacilityMapping"/>), each
/// booked through LR-003 and core banking. Guarantee references are evidence only and never become a loan (CPF-009, ADP-007). Members
/// listed here are participants, not borrowers, unless the approved structure books them (ADP-002, A19-NOLOAN).
/// </para>
/// </summary>
public class ProgrammeFinancingApplication : AggregateRoot
{
    public string ProgrammeCode { get; private set; } = string.Empty;
    public ProgrammeAdapterType AdapterType { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public string SourceSystem { get; private set; } = string.Empty;
    public string SourceApplicationId { get; private set; } = string.Empty;
    public int SourceVersion { get; private set; }
    public string ContentHash { get; private set; } = string.Empty;
    public Guid ApplicantParticipantId { get; private set; }
    public ProgrammeParticipantType ApplicantType { get; private set; }
    public Guid PolicyId { get; private set; }
    public string PolicyCode { get; private set; } = string.Empty;
    public int PolicyVersion { get; private set; }
    public string? Season { get; private set; }
    public string? Commodity { get; private set; }
    public decimal RequestedAmount { get; private set; }
    public string Currency { get; private set; } = "NGN";

    public decimal? ProposedAmount { get; private set; }
    public decimal? ApprovedAmount { get; private set; }
    public ProgrammeBorrowerModel? BorrowerModel { get; private set; }
    /// <summary>The CRMS credit application (a corporate loan application) whose assessment this decision reuses, when there is one.</summary>
    public Guid? CreditApplicationId { get; private set; }
    public string? CreditAssessmentReference { get; private set; }
    public string? CreditNote { get; private set; }
    public Guid? CreditApprovalRequestId { get; private set; }
    public string? CreditApprovalReference { get; private set; }
    public Guid? CreditRaisedByUserId { get; private set; }
    public string? CreditRaisedBy { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }

    public ProgrammeApplicationStatus Status { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public DateTime ReceivedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public int Version { get; private set; }

    private readonly List<ProgrammeMemberAllocation> _allocations = [];
    public IReadOnlyList<ProgrammeMemberAllocation> Allocations => _allocations.AsReadOnly();
    private readonly List<ProgrammeGuaranteeReference> _guarantees = [];
    public IReadOnlyList<ProgrammeGuaranteeReference> Guarantees => _guarantees.AsReadOnly();

    private ProgrammeFinancingApplication() { }

    public bool IsOpen => Status is ProgrammeApplicationStatus.Received or ProgrammeApplicationStatus.CreditPendingApproval;

    public static string Fingerprint(ProgrammeApplicationDetails d, string applicantSourceId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|",
            SwitchProgrammes.Specific(d.ProgrammeCode), d.SourceApplicationId.Trim(), d.SourceVersion, applicantSourceId, d.PolicyCode.Trim().ToUpperInvariant(),
            d.RequestedAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), d.Currency.Trim().ToUpperInvariant(), d.Season?.Trim(),
            d.Commodity?.Trim(),
            string.Join(";", d.Members.OrderBy(m => m.MemberSourceId, StringComparer.Ordinal)
                .Select(m => $"{m.MemberSourceId.Trim()}={m.RequestedAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}")),
            string.Join(";", d.Guarantees.OrderBy(g => g.Reference, StringComparer.Ordinal).Select(g => $"{g.Kind}:{g.Reference.Trim()}:{g.Amount}:{g.EvidenceHash}"))))))
            .ToLowerInvariant();

    public static Result<ProgrammeFinancingApplication> Receive(ProgrammeApplicationDetails d, ProgrammeParticipant applicant,
        IReadOnlyDictionary<string, ProgrammeParticipant> members, ProgrammeProductPolicy policy, DateTime nowUtc)
    {
        var check = Check(d, applicant, members, policy);
        if (check.IsFailure)
            return Result.Failure<ProgrammeFinancingApplication>(check.Error);
        var a = new ProgrammeFinancingApplication
        {
            ProgrammeCode = SwitchProgrammes.Specific(d.ProgrammeCode)!,
            AdapterType = d.AdapterType,
            SourceSystem = d.SourceSystem.Trim(),
            SourceApplicationId = d.SourceApplicationId.Trim(),
            ApplicantParticipantId = applicant.Id,
            ApplicantType = applicant.ParticipantType,
            Status = ProgrammeApplicationStatus.Received,
            CorrelationId = string.IsNullOrWhiteSpace(d.CorrelationId) ? Guid.NewGuid().ToString("N") : d.CorrelationId.Trim(),
            ReceivedAt = nowUtc,
            Version = 1,
        };
        a.Reference = $"{SwitchProgrammes.Canonical(d.ProgrammeCode)}-{nowUtc:yyyyMMdd}-{a.Id.ToString("N")[..8].ToUpperInvariant()}";
        a.Apply(d, applicant, members, policy, nowUtc);
        a.SetAuditInfo(d.SourceSystem, isNew: true);
        return Result.Success(a);
    }

    private static Result Check(ProgrammeApplicationDetails d, ProgrammeParticipant applicant, IReadOnlyDictionary<string, ProgrammeParticipant> members,
        ProgrammeProductPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(d.SourceApplicationId) || d.SourceApplicationId.Trim().Length > 100)
            return Result.Failure("The application id is required (up to 100 characters).");
        if (d.SourceVersion < 1)
            return Result.Failure("The application's version starts at 1.");
        if (d.RequestedAmount <= 0)
            return Result.Failure("The requested amount must be above zero.");
        if (CreditFacility.NormaliseCurrency(d.Currency) is not { Valid: true })
            return Result.Failure("The currency must be a three-letter code.");
        if (applicant.ProgrammeCode != SwitchProgrammes.Canonical(d.ProgrammeCode))
            return Result.Failure($"The applicant belongs to programme {applicant.ProgrammeCode}, not {SwitchProgrammes.Canonical(d.ProgrammeCode)}.");
        if (policy.ProgrammeCode != SwitchProgrammes.Specific(d.ProgrammeCode) && policy.ProgrammeCode != SwitchProgrammes.Canonical(d.ProgrammeCode))
            return Result.Failure($"Policy {policy.PolicyCode} is for programme {policy.ProgrammeCode}.");
        if (d.Members.Select(m => m.MemberSourceId.Trim()).Distinct(StringComparer.Ordinal).Count() != d.Members.Count)
            return Result.Failure("A member is listed twice.");
        foreach (var m in d.Members)
        {
            if (!members.TryGetValue(m.MemberSourceId.Trim(), out var member))
                return Result.Failure($"Member {m.MemberSourceId} is not known to the CRMS. Send the member first.");
            if (member.ParentParticipantId != applicant.Id)
                return Result.Failure($"Member {m.MemberSourceId} is not a member of this cooperative.");
            if (m.RequestedAmount < 0)
                return Result.Failure($"Member {m.MemberSourceId}'s requested amount cannot be negative.");
        }
        if (d.Members.Sum(m => m.RequestedAmount) > d.RequestedAmount)
            return Result.Failure("The members' requested amounts add up to more than the application asks for.");
        if (policy.GuaranteeReferencesRequired && d.Guarantees.Count == 0)
            return Result.Failure($"Policy {policy.PolicyCode} needs the cooperative's guarantee references.");
        if (d.Guarantees.Any(g => string.IsNullOrWhiteSpace(g.Reference)))
            return Result.Failure("Every guarantee needs its reference.");
        return Result.Success();
    }

    private void Apply(ProgrammeApplicationDetails d, ProgrammeParticipant applicant, IReadOnlyDictionary<string, ProgrammeParticipant> members,
        ProgrammeProductPolicy policy, DateTime nowUtc)
    {
        SourceVersion = d.SourceVersion;
        PolicyId = policy.Id;
        PolicyCode = policy.PolicyCode;
        PolicyVersion = policy.VersionNumber;
        Season = Blank(d.Season);
        Commodity = Blank(d.Commodity);
        RequestedAmount = d.RequestedAmount;
        Currency = CreditFacility.NormaliseCurrency(d.Currency).Code;
        ContentHash = Fingerprint(d, applicant.SourceParticipantId);
        UpdatedAt = nowUtc;

        // Members asked for: added once each, never removed (a later version that drops one cancels its allocation).
        var sent = d.Members.ToDictionary(m => m.MemberSourceId.Trim(), StringComparer.Ordinal);
        foreach (var a in _allocations.Where(a => a.Status != ProgrammeMemberAllocationStatus.Cancelled && !sent.ContainsKey(a.MemberSourceId)))
            a.Cancel();
        foreach (var (sourceId, m) in sent)
        {
            var member = members[sourceId];
            var existing = _allocations.FirstOrDefault(a => a.MemberParticipantId == member.Id);
            if (existing is null)
                _allocations.Add(new ProgrammeMemberAllocation(Id, member.Id, sourceId, _allocations.Count + 1, m.RequestedAmount));
            else
                existing.Request(m.RequestedAmount);
        }
        foreach (var g in d.Guarantees)
            if (!_guarantees.Any(x => x.Kind == g.Kind && x.Reference == g.Reference.Trim()))
                _guarantees.Add(new ProgrammeGuaranteeReference(Id, g.Kind, g.Reference.Trim(), Blank(g.GuarantorName), g.Amount, Blank(g.EvidenceHash), nowUtc));
    }

    /// <summary>
    /// A later version of the application, while no credit decision is pending or taken on it. Older or equal versions change nothing
    /// (false); the same version with different content is refused.
    /// </summary>
    public Result<bool> ApplyUpdate(ProgrammeApplicationDetails d, ProgrammeParticipant applicant, IReadOnlyDictionary<string, ProgrammeParticipant> members,
        ProgrammeProductPolicy policy, DateTime nowUtc)
    {
        if (applicant.Id != ApplicantParticipantId)
            return Result.Failure<bool>($"Application {SourceApplicationId} was made by a different participant.");
        if (SwitchProgrammes.Specific(d.ProgrammeCode) != ProgrammeCode)
            return Result.Failure<bool>($"Application {SourceApplicationId} belongs to programme {ProgrammeCode}.");
        if (d.SourceVersion < SourceVersion)
            return Result.Success(false);
        var hash = Fingerprint(d, applicant.SourceParticipantId);
        if (d.SourceVersion == SourceVersion)
            return hash == ContentHash
                ? Result.Success(false)
                : Result.Failure<bool>($"Version {d.SourceVersion} of application {SourceApplicationId} was already received with different content. Send a new version.");
        if (Status != ProgrammeApplicationStatus.Received)
            return Result.Failure<bool>($"Application {SourceApplicationId} is {Status}; it can no longer be changed. Withdraw it and apply again.");
        var check = Check(d, applicant, members, policy);
        if (check.IsFailure)
            return Result.Failure<bool>(check.Error);
        Apply(d, applicant, members, policy, nowUtc);
        Version++;
        return Result.Success(true);
    }

    /// <summary>The credit officer's proposal, before it goes to the approval engine. Checked against the policy: the amount, the borrower
    /// structure, each member's eligibility and sub-limit cap, and that sub-limits never add up to more than the approved amount.</summary>
    public Result ProposeCredit(ProgrammeCreditProposal p, ProgrammeProductPolicy policy, IReadOnlyDictionary<Guid, ProgrammeParticipant> members,
        Guid userId, string userName, DateTime nowUtc)
    {
        if (Status != ProgrammeApplicationStatus.Received)
            return Result.Failure($"Application {Reference} is {Status}; a credit decision can be raised only on a received application.");
        if (policy.Id != PolicyId)
            return Result.Failure("The application is under a different policy version.");
        if (p.ApprovedAmount <= 0)
            return Result.Failure("The approved amount must be above zero.");
        if (p.ApprovedAmount > RequestedAmount)
            return Result.Failure("The approved amount cannot be above what was applied for.");
        if (p.BorrowerModel != policy.BorrowerModel)
            return Result.Failure($"Policy {policy.PolicyCode} books the {policy.BorrowerModel} structure, not {p.BorrowerModel}.");
        if (p.SubLimits.Select(s => s.MemberParticipantId).Distinct().Count() != p.SubLimits.Count)
            return Result.Failure("A member's sub-limit is given twice.");
        foreach (var (memberId, limit) in p.SubLimits)
        {
            if (_allocations.FirstOrDefault(a => a.MemberParticipantId == memberId && a.Status != ProgrammeMemberAllocationStatus.Cancelled) is null)
                return Result.Failure("A sub-limit names a member this application did not ask for.");
            if (!members.TryGetValue(memberId, out var m) || m.Eligibility != ProgrammeEligibilityStatus.Eligible)
                return Result.Failure($"Member {m?.SourceParticipantId ?? memberId.ToString()} is not recorded as eligible.");
            if (limit <= 0)
                return Result.Failure("A member's sub-limit must be above zero.");
            if (policy.MaxMemberSubLimit is { } cap && limit > cap)
                return Result.Failure($"A member's sub-limit is capped at {Currency} {cap:N2} by policy {policy.PolicyCode}.");
        }
        var allocated = p.SubLimits.Sum(s => s.SubLimit);
        if (allocated > p.ApprovedAmount)
            return Result.Failure("The members' sub-limits add up to more than the approved amount.");
        if (p.BorrowerModel == ProgrammeBorrowerModel.Member && (p.SubLimits.Count == 0 || allocated != p.ApprovedAmount))
            return Result.Failure("Under the member structure every naira approved is a member's sub-limit: they must add up to the approved amount.");
        if (string.IsNullOrWhiteSpace(p.Note))
            return Result.Failure("Say what the credit assessment found.");

        ProposedAmount = p.ApprovedAmount;
        BorrowerModel = p.BorrowerModel;
        CreditApplicationId = p.CreditApplicationId;
        CreditAssessmentReference = string.IsNullOrWhiteSpace(p.CreditAssessmentReference) ? null : p.CreditAssessmentReference.Trim();
        CreditNote = p.Note.Trim();
        CreditRaisedByUserId = userId;
        CreditRaisedBy = userName;
        foreach (var a in _allocations.Where(a => a.Status != ProgrammeMemberAllocationStatus.Cancelled))
        {
            var given = p.SubLimits.FirstOrDefault(s => s.MemberParticipantId == a.MemberParticipantId);
            a.Propose(given.MemberParticipantId == Guid.Empty ? null : given.SubLimit);
        }
        Status = ProgrammeApplicationStatus.CreditPendingApproval;
        Touch(nowUtc);
        return Result.Success();
    }

    public void AttachCreditApproval(Guid requestId, string reference)
    {
        CreditApprovalRequestId = requestId;
        CreditApprovalReference = reference;
        Version++;
    }

    /// <summary>The approval engine approved the proposal: the application is approved for exactly what was proposed.</summary>
    public Result ApplyCreditApproval(string? note, DateTime nowUtc)
    {
        if (Status != ProgrammeApplicationStatus.CreditPendingApproval || ProposedAmount is null)
            return Result.Failure($"Application {Reference} has no credit decision waiting.");
        ApprovedAmount = ProposedAmount;
        foreach (var a in _allocations.Where(a => a.Status == ProgrammeMemberAllocationStatus.Proposed))
            a.Approve();
        Status = ProgrammeApplicationStatus.Approved;
        DecidedAt = nowUtc;
        DecisionNote = note;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>The approval engine rejected or returned it: back to received, or declined for good.</summary>
    public Result ApplyCreditRefusal(bool final, string? note, DateTime nowUtc)
    {
        if (Status != ProgrammeApplicationStatus.CreditPendingApproval)
            return Result.Failure($"Application {Reference} has no credit decision waiting.");
        Status = final ? ProgrammeApplicationStatus.Declined : ProgrammeApplicationStatus.Received;
        ProposedAmount = null;
        CreditApprovalRequestId = final ? CreditApprovalRequestId : null;
        DecidedAt = final ? nowUtc : null;
        DecisionNote = note;
        Touch(nowUtc);
        return Result.Success();
    }

    public Result Withdraw(string reason, DateTime nowUtc)
    {
        if (!IsOpen)
            return Result.Failure($"Application {Reference} is {Status}; it cannot be withdrawn.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give the reason.");
        Status = ProgrammeApplicationStatus.Withdrawn;
        DecisionNote = reason.Trim();
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>The facility reference a legal borrower's facility on this application is booked under: the application's own for the
    /// cooperative, with the member's sequence for a member. Never a name (A19-CANON).</summary>
    public string FacilityReferenceFor(ProgrammeMemberAllocation? member) =>
        member is null ? Reference : $"{Reference}-M{member.Sequence:00}";

    private void Touch(DateTime nowUtc)
    {
        UpdatedAt = nowUtc;
        Version++;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>One member asked for on an application, with the sub-limit the credit decision gave it (CPF-008). Appended to a loaded
/// application, never deleted.</summary>
public class ProgrammeMemberAllocation : Entity
{
    public Guid ApplicationId { get; private set; }
    public Guid MemberParticipantId { get; private set; }
    public string MemberSourceId { get; private set; } = string.Empty;
    public int Sequence { get; private set; }
    public decimal RequestedAmount { get; private set; }
    public decimal? SubLimit { get; private set; }
    public ProgrammeMemberAllocationStatus Status { get; private set; }

    private ProgrammeMemberAllocation() { }

    internal ProgrammeMemberAllocation(Guid applicationId, Guid memberParticipantId, string memberSourceId, int sequence, decimal requested)
    {
        ApplicationId = applicationId;
        MemberParticipantId = memberParticipantId;
        MemberSourceId = memberSourceId;
        Sequence = sequence;
        RequestedAmount = requested;
        Status = ProgrammeMemberAllocationStatus.Proposed;
    }

    internal void Request(decimal amount)
    {
        RequestedAmount = amount;
        if (Status == ProgrammeMemberAllocationStatus.Cancelled)
            Status = ProgrammeMemberAllocationStatus.Proposed;
    }

    internal void Propose(decimal? subLimit) => SubLimit = subLimit;
    /// <summary>A member the decision gave no sub-limit is not financed: its allocation ends.</summary>
    internal void Approve() =>
        Status = SubLimit is > 0 ? ProgrammeMemberAllocationStatus.Approved : ProgrammeMemberAllocationStatus.Cancelled;
    internal void Cancel() => Status = ProgrammeMemberAllocationStatus.Cancelled;
}

/// <summary>A cooperative, leadership or cross-guarantee reference kept as credit evidence (CPF-009). Never a loan, never a facility,
/// never booked (ADP-007). Appended to a loaded application, never edited.</summary>
public class ProgrammeGuaranteeReference : Entity
{
    public Guid ApplicationId { get; private set; }
    public ProgrammeGuaranteeKind Kind { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public string? GuarantorName { get; private set; }
    public decimal? Amount { get; private set; }
    public string? EvidenceHash { get; private set; }
    public DateTime ReceivedAt { get; private set; }

    private ProgrammeGuaranteeReference() { }

    internal ProgrammeGuaranteeReference(Guid applicationId, ProgrammeGuaranteeKind kind, string reference, string? guarantorName, decimal? amount,
        string? evidenceHash, DateTime receivedAt)
    {
        ApplicationId = applicationId;
        Kind = kind;
        Reference = reference;
        GuarantorName = guarantorName;
        Amount = amount;
        EvidenceHash = evidenceHash;
        ReceivedAt = receivedAt;
    }
}
