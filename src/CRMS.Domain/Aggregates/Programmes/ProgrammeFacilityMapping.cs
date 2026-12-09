using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Programmes;

/// <summary>
/// The canonical programme contract for one legal borrower's facility (CRMS-LR-019 §8, A19-TBL ProgrammeFacilityMapping, A19-CANON):
/// programme, participant, applicant, legal borrower, credit application, approved offer (the credit approval), product policy version,
/// facility and core banking reference, each by id and never by name. Made only from an approved credit decision, one per legal borrower
/// (unique on application and participant, ADP-016), and the facility it is booked as is the one CreditFacility the shared LR-003 booking
/// makes, its source being this mapping: so there is never a second facility or a programme ledger (DOD-04).
/// <para>
/// Under the member structure the cooperative's row is the <see cref="ProgrammeFacilityMappingStatus.Umbrella"/> line its members'
/// facilities sit within and link to (<see cref="ParentMappingId"/>); it is never booked.
/// </para>
/// </summary>
public class ProgrammeFacilityMapping : AggregateRoot
{
    public string ProgrammeCode { get; private set; } = string.Empty;
    public ProgrammeAdapterType AdapterType { get; private set; }
    public Guid ApplicationId { get; private set; }
    public string ApplicationReference { get; private set; } = string.Empty;
    public string SourceApplicationId { get; private set; } = string.Empty;
    /// <summary>The applicant (the cooperative).</summary>
    public Guid ApplicantParticipantId { get; private set; }
    /// <summary>The legal borrower: the cooperative, or the member.</summary>
    public Guid ParticipantId { get; private set; }
    public string ParticipantSourceId { get; private set; } = string.Empty;
    public FacilityBorrowerType LegalBorrowerType { get; private set; }
    public Guid? ParentMappingId { get; private set; }
    /// <summary>The cooperative's approved line under the member structure (never booked). One per application and participant, with at most
    /// one booked mapping beside it (the cooperative's own share under the Both structure).</summary>
    public bool IsUmbrella { get; private set; }
    public Guid? MemberAllocationId { get; private set; }
    public Guid? CreditApplicationId { get; private set; }
    /// <summary>The approved offer: the credit approval the mapping was made from.</summary>
    public Guid ApprovedOfferId { get; private set; }
    public string ApprovedOfferReference { get; private set; } = string.Empty;
    public Guid PolicyId { get; private set; }
    public int PolicyVersion { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public string FacilityReference { get; private set; } = string.Empty;
    public Guid? FacilityId { get; private set; }
    public long? CbsLoanId { get; private set; }
    public string? CbsReference { get; private set; }
    public ProgrammeFacilityMappingStatus Status { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public DateTime UpdatedAt { get; private set; }
    public int Version { get; private set; }

    private ProgrammeFacilityMapping() { }

    public bool IsBookable => Status is ProgrammeFacilityMappingStatus.Approved or ProgrammeFacilityMappingStatus.BookingRequested;

    public static ProgrammeFacilityMapping Create(ProgrammeFinancingApplication application, ProgrammeParticipant borrower, FacilityBorrowerType type,
        ProgrammeMemberAllocation? member, ProgrammeFacilityMapping? parent, decimal amount, bool umbrella, DateTime nowUtc)
    {
        var m = new ProgrammeFacilityMapping
        {
            ProgrammeCode = application.ProgrammeCode,
            AdapterType = application.AdapterType,
            ApplicationId = application.Id,
            ApplicationReference = application.Reference,
            SourceApplicationId = application.SourceApplicationId,
            ApplicantParticipantId = application.ApplicantParticipantId,
            ParticipantId = borrower.Id,
            ParticipantSourceId = borrower.SourceParticipantId,
            LegalBorrowerType = type,
            ParentMappingId = parent?.Id,
            IsUmbrella = umbrella,
            MemberAllocationId = member?.Id,
            CreditApplicationId = application.CreditApplicationId,
            ApprovedOfferId = application.CreditApprovalRequestId ?? Guid.Empty,
            ApprovedOfferReference = application.CreditApprovalReference ?? string.Empty,
            PolicyId = application.PolicyId,
            PolicyVersion = application.PolicyVersion,
            Amount = amount,
            Currency = application.Currency,
            FacilityReference = umbrella ? $"{application.Reference}-LINE" : application.FacilityReferenceFor(member),
            Status = umbrella ? ProgrammeFacilityMappingStatus.Umbrella : ProgrammeFacilityMappingStatus.Approved,
            CorrelationId = application.CorrelationId,
            UpdatedAt = nowUtc,
            Version = 1,
        };
        m.SetAuditInfo("Programme adapter", isNew: true);
        return m;
    }

    /// <summary>The shared booking made (or found) the facility for this mapping.</summary>
    public Result LinkFacility(CreditFacility facility, DateTime nowUtc)
    {
        if (Status == ProgrammeFacilityMappingStatus.Umbrella)
            return Result.Failure("The cooperative's approved line under the member structure is never booked itself.");
        if (Status == ProgrammeFacilityMappingStatus.Cancelled)
            return Result.Failure("The mapping was cancelled.");
        if (FacilityId is { } held && held != facility.Id)
            return Result.Failure($"Mapping {FacilityReference} already names another facility. Nothing was linked.");
        if (facility.FacilityReference != FacilityReference || facility.SourceId != Id)
            return Result.Failure($"Facility {facility.FacilityReference} is not this mapping's.");
        FacilityId = facility.Id;
        if (Status == ProgrammeFacilityMappingStatus.Approved)
            Status = ProgrammeFacilityMappingStatus.BookingRequested;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Core banking holds the loan disbursed: the mapping records the core banking reference.</summary>
    public bool MarkBooked(CreditFacility facility, DateTime nowUtc)
    {
        if (facility.Id != FacilityId || !facility.IsLive || Status == ProgrammeFacilityMappingStatus.Booked)
            return false;
        CbsLoanId = facility.CbsLoanId;
        CbsReference = facility.CbsLoanAccountNumber;
        Status = ProgrammeFacilityMappingStatus.Booked;
        Touch(nowUtc);
        return true;
    }

    private void Touch(DateTime nowUtc)
    {
        UpdatedAt = nowUtc;
        Version++;
    }
}

/// <summary>
/// One immutable row of the programme integration audit (CRMS-LR-019 A19-TBL ProgrammeIntegrationAudit, ADP-030): every message
/// received, every refusal, every decision and every booking step, with who, when, the source reference and the correlation id, so an
/// application's whole history can be read back. Added through its own set, never edited or deleted.
/// </summary>
public class ProgrammeIntegrationAudit : Entity
{
    public string ProgrammeCode { get; private set; } = string.Empty;
    public string SourceReference { get; private set; } = string.Empty;
    public string EntityType { get; private set; } = string.Empty;
    public Guid? EntityId { get; private set; }
    public Guid? ApplicationId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public ProgrammeAuditStatus Status { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public DateTime OccurredAt { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public string? Detail { get; private set; }

    private ProgrammeIntegrationAudit() { }

    public static ProgrammeIntegrationAudit Record(string programme, string sourceReference, string entityType, Guid? entityId, Guid? applicationId,
        string action, ProgrammeAuditStatus status, Guid? actorUserId, string actor, DateTime at, string? correlationId, string? detail) => new()
    {
        ProgrammeCode = Cut(SwitchProgrammes.Specific(programme) ?? "UNKNOWN", 50),
        SourceReference = Cut(sourceReference, 120),
        EntityType = Cut(entityType, 60),
        EntityId = entityId,
        ApplicationId = applicationId,
        Action = Cut(action, 80),
        Status = status,
        ActorUserId = actorUserId,
        Actor = Cut(string.IsNullOrWhiteSpace(actor) ? "System" : actor, 200),
        OccurredAt = at,
        CorrelationId = Cut(correlationId ?? "", 100),
        Detail = detail is null ? null : Cut(detail, 2000),
        CreatedBy = Cut(string.IsNullOrWhiteSpace(actor) ? "System" : actor, 200),
        CreatedAt = at,
    };

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>
/// Whose money a repayment on a programme facility was (CRMS-LR-019 CPF-008, CPF-010, NAP-010): a cash receipt or core banking transaction
/// on the cooperative's facility attributed to one member. The CRMS's record only: the repayment itself went once through the shared cash
/// route and the posting orchestrator to core banking, the ledger; the attribution moves no money and changes no balance. One attribution
/// per source (unique).
/// </summary>
public class ProgrammeRepaymentAttribution : Entity
{
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public Guid MappingId { get; private set; }
    public Guid MemberParticipantId { get; private set; }
    public string MemberSourceId { get; private set; } = string.Empty;
    /// <summary>CASH_LINE or CBS_TRANSACTION.</summary>
    public string SourceKind { get; private set; } = string.Empty;
    public string SourceKey { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public ProgrammeAttributionMethod Method { get; private set; }
    public string? Note { get; private set; }
    public Guid? AttributedByUserId { get; private set; }
    public string AttributedBy { get; private set; } = string.Empty;
    public DateTime AttributedAt { get; private set; }
    /// <summary>NAPEIFP (NAP-010): the energy asset the collection was for, when it is known (its virtual account, or a person's choice).</summary>
    public Guid? AssetId { get; private set; }
    public string? AssetReference { get; private set; }

    public const string CashLine = "CASH_LINE";
    public const string CbsTransaction = "CBS_TRANSACTION";

    private ProgrammeRepaymentAttribution() { }

    public static Result<ProgrammeRepaymentAttribution> Attribute(ProgrammeFacilityMapping mapping, CreditFacility facility, ProgrammeParticipant member,
        string sourceKind, string sourceKey, decimal amount, string currency, ProgrammeAttributionMethod method, string? note, Guid? userId, string userName,
        DateTime nowUtc, ProgrammeAsset? asset = null, Guid? beneficiaryOnValueDate = null)
    {
        if (mapping.FacilityId != facility.Id)
            return Result.Failure<ProgrammeRepaymentAttribution>("The facility is not the mapping's.");
        if (mapping.AdapterType == ProgrammeAdapterType.Napeifp)
        {
            // NAP-010, ADP-014: a collection on the ESP's facility is the ESP's repayment, attributed to the ESP itself or to one of its farmer
            // beneficiaries, and to the asset it was for. The farmer owes the ESP, never BOA: the attribution moves no money (ADP-009).
            var isEsp = member.Id == mapping.ParticipantId && member.ParticipantType == ProgrammeParticipantType.Esp;
            var isFarmer = member.ParticipantType == ProgrammeParticipantType.Farmer && member.ParentParticipantId == mapping.ParticipantId;
            if (!isEsp && !isFarmer)
                return Result.Failure<ProgrammeRepaymentAttribution>("Only the facility's ESP or one of its farmer beneficiaries can be attributed a collection on it.");
            if (asset is not null)
            {
                if (asset.ApplicationId != mapping.ApplicationId || asset.EspParticipantId != mapping.ParticipantId)
                    return Result.Failure<ProgrammeRepaymentAttribution>($"Asset {asset.Reference} was not financed on this facility.");
                if (isFarmer && (beneficiaryOnValueDate ?? asset.BeneficiaryParticipantId) != member.Id)
                    return Result.Failure<ProgrammeRepaymentAttribution>($"Asset {asset.Reference} is not this farmer's.");
            }
        }
        else if (asset is not null)
            return Result.Failure<ProgrammeRepaymentAttribution>("Only a NAPEIFP collection names an energy asset.");
        else if (member.ParticipantType != ProgrammeParticipantType.CooperativeMember || member.ParentParticipantId != mapping.ApplicantParticipantId)
            return Result.Failure<ProgrammeRepaymentAttribution>("Only a member of the facility's cooperative can be attributed a repayment on it.");
        if (mapping.LegalBorrowerType == FacilityBorrowerType.CooperativeMember && mapping.ParticipantId != member.Id)
            return Result.Failure<ProgrammeRepaymentAttribution>("A member's own facility is repaid by that member only.");
        if (amount <= 0)
            return Result.Failure<ProgrammeRepaymentAttribution>("The amount must be above zero.");
        if (sourceKind is not (CashLine or CbsTransaction) || string.IsNullOrWhiteSpace(sourceKey))
            return Result.Failure<ProgrammeRepaymentAttribution>("Name the receipt or transaction attributed.");
        if (method == ProgrammeAttributionMethod.Manual && string.IsNullOrWhiteSpace(note))
            return Result.Failure<ProgrammeRepaymentAttribution>("Say why the repayment is this member's.");
        return Result.Success(new ProgrammeRepaymentAttribution
        {
            FacilityId = facility.Id,
            FacilityReference = facility.FacilityReference,
            MappingId = mapping.Id,
            MemberParticipantId = member.Id,
            MemberSourceId = member.SourceParticipantId,
            SourceKind = sourceKind,
            SourceKey = sourceKey.Trim(),
            Amount = amount,
            Currency = currency,
            Method = method,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            AttributedByUserId = userId,
            AttributedBy = userName,
            AttributedAt = nowUtc,
            AssetId = asset?.Id,
            AssetReference = asset?.Reference,
            CreatedAt = nowUtc,
            CreatedBy = userName,
        });
    }
}
