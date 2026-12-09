using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// The systems a borrower's identifier can come from (CRMS-LR-018 §5). A borrower lives in its own system of record: the
/// RH-SHF portal's FAC, the CRMS corporate customer (a core banking customer number), a NAMP portal applicant. The CRMS never
/// copies that borrower; it only records which identifier in which system the facility was booked for.
/// </summary>
public static class CanonicalSourceSystems
{
    /// <summary>The RH-SHF portal's FAC id (EOI submission participant).</summary>
    public const string RhshfPortal = "RHSHF_PORTAL";
    /// <summary>The corporate customer number the CRMS reads from core banking.</summary>
    public const string CoreBankingCustomer = "CBS_CUSTOMER";
    /// <summary>The NAMP portal's applicant id.</summary>
    public const string NampPortal = "NAMP_PORTAL";

    /// <summary>
    /// The system a facility's <see cref="CreditFacility.BorrowerPartyId"/> belongs to. A later track (CPF, NAPEIFP) has its own
    /// system named after the track until its adapter names one.
    /// </summary>
    public static string Of(FacilityTrack track) => track switch
    {
        FacilityTrack.Rhshf => RhshfPortal,
        FacilityTrack.Corporate => CoreBankingCustomer,
        FacilityTrack.Namp => NampPortal,
        _ => track.ToString().ToUpperInvariant() + "_PORTAL",
    };
}

/// <summary>
/// One row of the canonical borrower cross-reference (CRMS-LR-018 §5, INT-005, INT-006): this participant id, in this source
/// system, is the legal borrower core banking knows as this client. Identifiers only: no name, phone or address is kept, so no
/// second borrower record exists and nothing can ever be matched on a display name or a phone number.
/// <para>
/// The database holds the rule that stops two different legal borrowers being merged: one row per (source system, participant
/// id), and one per (source system, core banking client). A booking that would map a participant to a second client, or a client
/// to a second participant, cannot be written; it is raised in the exception register (BorrowerIdentityConflict) for a person,
/// and the link already there stays as it is. Rows are written once and never changed.
/// </para>
/// </summary>
public class BorrowerPartyLink : Entity
{
    public string SourceSystem { get; private set; } = string.Empty;
    /// <summary>The participant id in <see cref="SourceSystem"/> (the FAC id, the customer number).</summary>
    public string ExternalPartyId { get; private set; } = string.Empty;
    public FacilityBorrowerType LegalBorrowerType { get; private set; }
    /// <summary>The core banking client the participant was booked as.</summary>
    public long CbsClientId { get; private set; }
    /// <summary>The canonical programme (switch code) of the facility that first established the link.</summary>
    public string? Programme { get; private set; }
    /// <summary>The facility whose booking established the link.</summary>
    public Guid FirstFacilityId { get; private set; }
    public string FirstFacilityReference { get; private set; } = string.Empty;
    public DateTime LinkedAt { get; private set; }

    private BorrowerPartyLink() { }

    public static Result<BorrowerPartyLink> Create(string sourceSystem, string externalPartyId, FacilityBorrowerType type,
        long cbsClientId, string? programme, Guid facilityId, string facilityReference, DateTime linkedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(sourceSystem))
            return Result.Failure<BorrowerPartyLink>("A borrower link needs its source system.");
        if (string.IsNullOrWhiteSpace(externalPartyId))
            return Result.Failure<BorrowerPartyLink>("A borrower link needs the participant id from its source system.");
        if (cbsClientId <= 0)
            return Result.Failure<BorrowerPartyLink>("A borrower link needs the core banking client.");
        if (facilityId == Guid.Empty)
            return Result.Failure<BorrowerPartyLink>("A borrower link needs the facility that established it.");

        return Result.Success(new BorrowerPartyLink
        {
            SourceSystem = sourceSystem.Trim().ToUpperInvariant(),
            ExternalPartyId = NormaliseId(externalPartyId),
            LegalBorrowerType = type,
            CbsClientId = cbsClientId,
            Programme = programme,
            FirstFacilityId = facilityId,
            FirstFacilityReference = facilityReference,
            LinkedAt = linkedAtUtc,
            CreatedBy = "System",
        });
    }

    /// <summary>A participant id as the cross-reference keys it: trimmed, and a GUID in its one lower-case form.</summary>
    public static string NormaliseId(string id)
    {
        var trimmed = id.Trim();
        return Guid.TryParse(trimmed, out var g) ? g.ToString("D") : trimmed.ToUpperInvariant();
    }
}
