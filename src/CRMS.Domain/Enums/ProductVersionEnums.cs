namespace CRMS.Domain.Enums;

// Product versions and programme mappings (CRMS-LR-002, CRMSQA#6). Persisted by name: add members,
// never rename them.

/// <summary>Where a product version stands. Only Active, Superseded and Retired versions were ever
/// approved, and only they can be in force on a date.</summary>
public enum ProductVersionStatus
{
    Draft,
    PendingApproval,
    /// <summary>The latest approved version. Exactly one per product; it may start in the future, in
    /// which case the version it superseded stays in force until the day before.</summary>
    Active,
    /// <summary>Replaced by a later approved version; still the version in force for the dates it covered.</summary>
    Superseded,
    /// <summary>The product takes no new offers or bookings from the retirement date. Loans already booked
    /// on it are serviced as before.</summary>
    Retired,
    Rejected,
}

/// <summary>What a product finances (FR-001; LR-002 Dec 4 default list, extensible).</summary>
public enum ProductCategory
{
    InputFinancing,
    ProductionFinancing,
    AssetFinancing,
    WorkingCapital,
    CommodityFinancing,
    Other,
}

public enum ProgrammeProductMappingStatus
{
    PendingApproval,
    Active,
    Rejected,
    /// <summary>The mapping's end date was approved; it covered its dates and allows nothing after them.</summary>
    Ended,
}

/// <summary>One line of the product configuration history (CP-23).</summary>
public enum ProductConfigurationChangeAction
{
    VersionDrafted,
    VersionSubmitted,
    VersionApproved,
    VersionRejected,
    VersionSuperseded,
    RetirementRequested,
    RetirementApproved,
    RetirementRejected,
    MappingProposed,
    MappingApproved,
    MappingRejected,
    MappingEndRequested,
    MappingEnded,
    MappingEndRejected,
    CoreBankingDifferenceFound,
    CoreBankingDifferenceCleared,
}

public enum ProductTermsExceptionStatus
{
    Open,
    /// <summary>Core banking matches an approved version again (the product was put back, or a new
    /// version carrying core banking's terms was approved). The row stays as the record.</summary>
    Cleared,
}
