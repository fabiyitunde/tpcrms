namespace CRMS.Domain.Aggregates.Portfolio;

// Portfolio exposure, arrears and recovery reporting (CRMS-LR-017, CRMSQA#21). Every enum here is persisted by name:
// never rename a member, only add.

/// <summary>Where a portfolio snapshot stands. A complete snapshot is never edited; a later restatement supersedes it.</summary>
public enum PortfolioSnapshotStatus
{
    Building,
    Complete,
    /// <summary>A restatement for the same as-of date replaced it. Its rows stay, unchanged.</summary>
    Superseded,
    Failed,
}

/// <summary>Whether a snapshot's figures reconciled with the repayment module's (LR-005) and the postings (LR-013).</summary>
public enum PortfolioReconciliationStatus
{
    Clean,
    /// <summary>A facility's figures disagree with core banking, or a portfolio check failed.</summary>
    Mismatch,
    /// <summary>Some facilities' figures were older than the freshness limit when the snapshot was taken.</summary>
    Stale,
    /// <summary>Core banking could not be read for some facilities: they have no figures and are counted apart.</summary>
    Partial,
}

/// <summary>How a facility counts in a snapshot.</summary>
public enum PortfolioExposureStatus
{
    /// <summary>Drawn, with core banking's figures: in every total.</summary>
    Included,
    /// <summary>Approved or booked, nothing disbursed: an approved limit and undrawn commitment, never drawn (PORT-003).</summary>
    NotDrawn,
    /// <summary>Settled in core banking: nothing outstanding, still counted for recoveries.</summary>
    Closed,
    /// <summary>A historical loan whose opening position is not certified (LR-015): held out of every total (PORT-018).</summary>
    HeldUncertified,
    /// <summary>Core banking could not be read: no figures, never zeros.</summary>
    Unavailable,
}

/// <summary>Whether a facility came into the CRMS as a historical loan, and if so whether its opening position is certified.</summary>
public enum PortfolioOpeningStatus
{
    NotHistorical,
    Certified,
    Uncertified,
}

public enum PortfolioCheckStatus
{
    Passed,
    Failed,
    NotChecked,
}

/// <summary>How a snapshot came to be taken.</summary>
public enum PortfolioSnapshotTrigger
{
    Scheduled,
    Manual,
    Restatement,
}

/// <summary>The repayment channel a confirmed recovery came by.</summary>
public enum PortfolioRecoveryChannel
{
    /// <summary>Paid at a teller, through the collection account or the API.</summary>
    Cash,
    /// <summary>Core banking's standing-instruction debit of the borrower's account.</summary>
    Debit,
    /// <summary>A GMP debt offset core banking posted.</summary>
    Grain,
    /// <summary>Core banking gave no payment type the CRMS can attribute.</summary>
    Unattributed,
}

/// <summary>How the issue's due-date rule treats a due date on a weekend (P-DPD).</summary>
public enum PortfolioDueDateRule
{
    /// <summary>Calendar days, as the issue sets unless BOA says otherwise.</summary>
    Calendar,
    /// <summary>A due date on a Saturday or Sunday falls due the following Monday.</summary>
    NextBusinessDay,
}

public enum RecoveryCaseStatus
{
    Open,
    InProgress,
    Escalated,
    Closed,
}

public enum RecoveryPriority
{
    Low,
    Medium,
    High,
    Critical,
}

public enum RecoveryCaseActionType
{
    Opened,
    Assigned,
    ActionLogged,
    Escalated,
    Closed,
}

/// <summary>What a portfolio reporting audit row records (PORT-030).</summary>
public enum PortfolioAuditAction
{
    Viewed,
    ExportRequested,
    ExportGenerated,
    ExportDownloaded,
    SnapshotBuilt,
    SnapshotRestated,
    SnapshotFailed,
    ReplayChecked,
    AccessDenied,
    FeedReceived,
    CaseChanged,
    GrantChanged,
}

public enum PortfolioExportKind
{
    Portfolio,
    Arrears,
    Recovery,
}

public enum PortfolioExportFormat
{
    Csv,
    Excel,
}

public enum PortfolioExportStatus
{
    Pending,
    Ready,
    Failed,
}

/// <summary>What happened to one attribute message from the portal.</summary>
public enum PortfolioFeedOutcome
{
    Applied,
    /// <summary>Older than the facility's newest applied message: kept, never applied over it.</summary>
    OutOfOrder,
    /// <summary>No facility carries the CRMS facility id or reference the portal sent.</summary>
    UnknownFacility,
}
