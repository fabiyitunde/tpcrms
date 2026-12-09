namespace CRMS.Domain.Aggregates.Programmes;

// Programme financing adapters (CRMS-LR-019). Persisted by name, like every other enum: add members, never rename them.

/// <summary>Which programme adapter a record belongs to. NAPEIFP is slice B and plugs into the same contract.</summary>
public enum ProgrammeAdapterType
{
    Cpf,
    Napeifp,
}

/// <summary>
/// What a programme participant is (A19-COOP). Never a borrower by being one: a participant becomes a legal borrower only on a
/// facility mapping the credit decision approved (A19-NOLOAN). The portal's participant type COOPERATIVE is <see cref="Cooperative"/>.
/// </summary>
public enum ProgrammeParticipantType
{
    Cooperative,
    CooperativeMember,
    /// <summary>A NAPEIFP Energy Service Provider (slice B).</summary>
    Esp,
    /// <summary>A NAPEIFP farmer beneficiary (slice B): never a BOA borrower.</summary>
    Farmer,
}

/// <summary>Whether the CRMS has checked the participant against its authoritative registration record (CPF-001). Verified needs two
/// people: one records the check, a different one confirms it.</summary>
public enum ProgrammeVerificationStatus
{
    Unverified,
    PendingConfirmation,
    Verified,
    Rejected,
}

/// <summary>A member's programme eligibility as the programme source recorded it (CPF-002). Eligibility is never a loan.</summary>
public enum ProgrammeEligibilityStatus
{
    Pending,
    Eligible,
    NotEligible,
}

/// <summary>A product policy version's own two-person life (A19-POLICY).</summary>
public enum ProgrammePolicyStatus
{
    PendingApproval,
    Active,
    Superseded,
    Rejected,
    Retired,
}

/// <summary>
/// Who the legal borrower is under the approved CPF structure (C19-1). Cooperative: one facility in the cooperative's name, member
/// allocations are attribution only. Member: one facility per allocated member in the member's own name, each linked to the cooperative's
/// approved line, which is never booked itself. Both: the cooperative borrows what is not allocated to members, each member borrows its own
/// sub-limit. Never more than the approved amount in all.
/// </summary>
public enum ProgrammeBorrowerModel
{
    Cooperative,
    Member,
    Both,
}

/// <summary>How the principal is repaid over the tenor (CPF-CFG principal allocation). Core banking's product generates the schedule;
/// this is what the CRMS checks the product's schedule against.</summary>
public enum ProgrammePrincipalAllocation
{
    /// <summary>Everything after the grace period, in the last instalment(s): the harvest-aligned shape.</summary>
    Balloon,
    /// <summary>Principal only in the harvest window.</summary>
    Seasonal,
    /// <summary>Equal instalments after any grace.</summary>
    EqualInstalments,
}

public enum ProgrammeRepaymentFrequency
{
    Monthly,
    Quarterly,
    Seasonal,
    Bullet,
}

/// <summary>Where a programme application stands in the CRMS. A received application owes nothing; only a booked, disbursed facility
/// does (LR-003 BD-01).</summary>
public enum ProgrammeApplicationStatus
{
    Received,
    CreditPendingApproval,
    Approved,
    Declined,
    Withdrawn,
}

/// <summary>One mapping from a programme application to one legal borrower's facility (A19-TBL ProgrammeFacilityMapping).</summary>
public enum ProgrammeFacilityMappingStatus
{
    /// <summary>The cooperative's approved line under the member structure: the limit its members' facilities sit within. Never booked.</summary>
    Umbrella,
    /// <summary>Approved for booking; no facility yet.</summary>
    Approved,
    /// <summary>A facility record exists and booking is under way.</summary>
    BookingRequested,
    Booked,
    Cancelled,
}

public enum ProgrammeMemberAllocationStatus
{
    Proposed,
    Approved,
    Cancelled,
}

/// <summary>A guarantee reference kept as credit evidence (CPF-009). Never a loan, never a facility.</summary>
public enum ProgrammeGuaranteeKind
{
    CooperativeGuarantee,
    LeadershipGuarantee,
    CrossGuarantee,
    Other,
}

/// <summary>What happened to one integration message or action (A19-TBL ProgrammeIntegrationAudit).</summary>
public enum ProgrammeAuditStatus
{
    Accepted,
    Duplicate,
    Rejected,
    Recorded,
}

/// <summary>How a repayment was attributed to a member (CPF-008, CPF-010). The attribution is the CRMS's record of whose money it was;
/// the repayment itself is core banking's, posted once to the facility through the shared cash routes.</summary>
public enum ProgrammeAttributionMethod
{
    PayerAccount,
    PaymentReference,
    Manual,
}
