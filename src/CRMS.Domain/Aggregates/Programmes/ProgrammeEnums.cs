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
    /// <summary>NAPEIFP (slice B, NAP-002): the Energy Service Provider is the one legal borrower for the whole approved amount. Its
    /// farmer beneficiaries are never borrowers; any per-farmer figures are attribution only (NAP-003, ADP-009).</summary>
    Esp,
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
    /// <summary>NAPEIFP (NAP-010, ADP-014): the receipt came in on the virtual account the asset was given, so the asset, its beneficiary
    /// and the ESP's facility follow from the account alone.</summary>
    VirtualAccount,
}

// ── NAPEIFP (slice B): energy assets, installation evidence and the REA subsidy ─────────────────────────────

/// <summary>What an energy asset financed through an ESP is (NAP-004, ADP-010, ADP-011).</summary>
public enum ProgrammeAssetType
{
    SolarIrrigationKit,
    ElectricCargoTricycle,
    /// <summary>Another energy asset BOA approved; its description is required.</summary>
    Other,
}

/// <summary>Where one asset stands. Recorded: the ESP's reference is held. InstallationRecorded: one person recorded the installation
/// evidence. Installed: a different person verified it (NAP-009). Retired: no longer in service (kept, never deleted).</summary>
public enum ProgrammeAssetStatus
{
    Recorded,
    InstallationRecorded,
    Installed,
    InstallationRejected,
    Retired,
}

/// <summary>The farmer's lease-to-own relationship with the ESP for one asset (NAP-003). The farmer owes the ESP, never BOA: this is a
/// programme record for reporting, never a BOA facility.</summary>
public enum ProgrammeLeaseStatus
{
    None,
    Active,
    OwnershipTransferred,
    Terminated,
}

/// <summary>
/// How a confirmed REA subsidy receipt may treat the ESP's loan principal (NAP-008, ADP-013, DOD-08): the approved accounting and
/// financing rule a product policy carries. Hold separately is the default: the subsidy is tracked on its own ledger and never touches the
/// core banking balance. Applying a confirmed receipt to principal needs this rule on the policy, then an approval and a posting.
/// </summary>
public enum ProgrammeSubsidyTreatment
{
    HoldSeparately,
    ApplyConfirmedReceiptToPrincipal,
}

/// <summary>Where one asset's REA subsidy stands (NAP-SUBSIDY): each step separately, and approval is never cash.</summary>
public enum ProgrammeSubsidyStatus
{
    /// <summary>The entitlement is recorded by one person and waits for a second.</summary>
    EntitlementPending,
    /// <summary>The entitlement is approved (REA's approval reference, confirmed by two people). No money: nothing is received yet.</summary>
    Entitled,
    /// <summary>The KPI completion was recorded and waits for a second person.</summary>
    KpiPending,
    /// <summary>The KPI completion is verified by two people.</summary>
    KpiVerified,
    /// <summary>The claim was lodged with REA. Still no money.</summary>
    Claimed,
    /// <summary>A receipt was recorded by one person and waits for a second (never cash until confirmed).</summary>
    ReceiptPending,
    /// <summary>Received in full or in part, confirmed by two people. Held on the subsidy ledger, apart from the loan.</summary>
    Received,
    Rejected,
}

/// <summary>One row of the subsidy's own ledger (NAP-SUBSIDY): its buckets move only by these rows, never by the loan.</summary>
public enum ProgrammeSubsidyEntryType
{
    EntitlementRecorded,
    EntitlementApproved,
    EntitlementRejected,
    KpiRecorded,
    KpiVerified,
    KpiRejected,
    Claimed,
    ReceiptRecorded,
    ReceiptConfirmed,
    ReceiptRejected,
    TreatmentRequested,
    TreatmentApplied,
    TreatmentFailed,
}
