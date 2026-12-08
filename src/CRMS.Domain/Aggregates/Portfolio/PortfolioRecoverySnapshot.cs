namespace CRMS.Domain.Aggregates.Portfolio;

/// <summary>
/// What was recovered on one facility over one reporting period, as at one snapshot (CRMS-LR-017 §13 PortfolioRecoverySnapshot,
/// §7, §8). Append-only: one row per snapshot, facility and period, held by a unique index. Only confirmed core banking repayments
/// are recovered; what is pending (reserved or sent, not yet confirmed) and what is unapplied (cash in suspense) are carried beside
/// them, never in them.
/// </summary>
public class PortfolioRecoverySnapshot
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid PortfolioSnapshotId { get; private set; }
    public DateOnly AsOfDate { get; private set; }
    public int RestatementVersion { get; private set; }
    public Guid FacilityId { get; private set; }
    public string FacilityReference { get; private set; } = string.Empty;
    public string Programme { get; private set; } = string.Empty;
    public string? ProductCode { get; private set; }
    public string? Season { get; private set; }
    public string? State { get; private set; }
    public string? BranchName { get; private set; }
    public string? Commodity { get; private set; }
    public string? BorrowerPartyId { get; private set; }
    public string BorrowerName { get; private set; } = string.Empty;
    public Guid? RecoveryOfficerUserId { get; private set; }
    public string? RecoveryOfficerName { get; private set; }
    public string Currency { get; private set; } = "NGN";

    /// <summary>yyyy-MM: the calendar month the as-of date falls in.</summary>
    public string ReportingPeriod { get; private set; } = string.Empty;
    public DateOnly PeriodStart { get; private set; }
    public DateOnly PeriodEnd { get; private set; }

    public decimal CashRecovered { get; private set; }
    public decimal DebitRecovered { get; private set; }
    public decimal GrainRecovered { get; private set; }
    public decimal UnattributedRecovered { get; private set; }
    /// <summary>Of the above, what came as a mixed repayment's components. Not added again.</summary>
    public decimal MixedComponentRecovered { get; private set; }
    public decimal ReversedRecoveries { get; private set; }
    public decimal NetRecovered { get; private set; }
    public decimal WrittenOff { get; private set; }
    public decimal PrincipalRecovered { get; private set; }
    public decimal InterestRecovered { get; private set; }
    public decimal ChargesRecovered { get; private set; }
    /// <summary>Net recovered since the facility began, as at the snapshot.</summary>
    public decimal LifetimeNetRecovered { get; private set; }
    /// <summary>Reserved or sent to core banking and not yet confirmed: not recovered (PORT-006).</summary>
    public decimal PendingAmount { get; private set; }
    /// <summary>Cash received for the facility and not yet applied to the loan (suspense).</summary>
    public decimal UnappliedAmount { get; private set; }
    /// <summary>What fell due in the period (core banking's schedule), and what of it core banking shows paid: collection efficiency.</summary>
    public decimal? DueInPeriod { get; private set; }
    public decimal? PaidAgainstDueInPeriod { get; private set; }

    private PortfolioRecoverySnapshot() { }

    public static PortfolioRecoverySnapshot Create(FacilityRiskSnapshot risk, DateOnly periodStart, DateOnly periodEnd,
        PortfolioRecoveryFigures period, decimal lifetimeNet, decimal pending, decimal unapplied, decimal? dueInPeriod, decimal? paidAgainstDue,
        Guid? officerId, string? officerName) => new()
    {
        PortfolioSnapshotId = risk.PortfolioSnapshotId,
        AsOfDate = risk.AsOfDate,
        RestatementVersion = risk.RestatementVersion,
        FacilityId = risk.FacilityId,
        FacilityReference = risk.FacilityReference,
        Programme = risk.Programme,
        ProductCode = risk.ProductCode,
        Season = risk.Season,
        State = risk.State,
        BranchName = risk.BranchName,
        Commodity = risk.Commodity,
        BorrowerPartyId = risk.BorrowerPartyId,
        BorrowerName = risk.BorrowerName,
        RecoveryOfficerUserId = officerId,
        RecoveryOfficerName = officerName,
        Currency = risk.Currency,
        ReportingPeriod = PeriodOf(periodEnd),
        PeriodStart = periodStart,
        PeriodEnd = periodEnd,
        CashRecovered = period.Cash,
        DebitRecovered = period.Debit,
        GrainRecovered = period.Grain,
        UnattributedRecovered = period.Unattributed,
        MixedComponentRecovered = period.MixedComponents,
        ReversedRecoveries = period.Reversed,
        NetRecovered = period.Net,
        WrittenOff = period.WrittenOff,
        PrincipalRecovered = period.Principal,
        InterestRecovered = period.Interest,
        ChargesRecovered = period.Charges,
        LifetimeNetRecovered = lifetimeNet,
        PendingAmount = pending,
        UnappliedAmount = unapplied,
        DueInPeriod = dueInPeriod,
        PaidAgainstDueInPeriod = paidAgainstDue,
    };

    public static string PeriodOf(DateOnly day) => $"{day.Year:D4}-{day.Month:D2}";
    public static DateOnly PeriodStartOf(DateOnly day) => new(day.Year, day.Month, 1);
}
