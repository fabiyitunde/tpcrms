using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;

namespace CRMS.Domain.Tests.Aggregates.Servicing;

/// <summary>Servicing policy versions: drafted by one person, approved by another, never edited once approved.</summary>
public class ServicingPolicyVersionTests
{
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();

    private static ServicingPolicyVersion Pending()
    {
        var draft = ServicingPolicyVersion.Draft(ServicingPolicyKeys.BalanceFreshnessHours, "12", 2, DateTime.UtcNow,
            "Fresher balances", Maker, "Maker", [Roles.SystemAdmin]).Value;
        Assert.True(draft.Submit(Maker).IsSuccess);
        return draft;
    }

    [Fact]
    public void Maker_cannot_approve_and_checker_needs_the_role()
    {
        var v = Pending();
        Assert.True(v.Approve(Maker, "Maker", [Roles.SystemAdmin]).IsFailure);
        Assert.True(v.Approve(Checker, "Checker", [Roles.CreditOfficer]).IsFailure);
        Assert.True(v.Approve(Checker, "Checker", [Roles.RiskManager]).IsSuccess);
        Assert.Equal(ServicingPolicyStatus.Active, v.Status);
        Assert.Equal(Checker, v.CheckerUserId);
    }

    [Fact]
    public void Draft_must_be_submitted_before_approval_and_only_by_its_maker()
    {
        var draft = ServicingPolicyVersion.Draft(ServicingPolicyKeys.CapBasis, "\"DueAndOverdue\"", 2, DateTime.UtcNow,
            "Why", Maker, "Maker", [Roles.RiskManager]).Value;
        Assert.True(draft.Approve(Checker, "Checker", [Roles.RiskManager]).IsFailure);
        Assert.True(draft.Submit(Checker).IsFailure);
        Assert.True(draft.Submit(Maker).IsSuccess);
        Assert.Equal(ServicingPolicyStatus.PendingApproval, draft.Status);
    }

    [Fact]
    public void Draft_needs_a_reason_and_a_checker_role()
    {
        Assert.True(ServicingPolicyVersion.Draft(ServicingPolicyKeys.CapBasis, "\"X\"", 2, DateTime.UtcNow, "", Maker, "M", [Roles.SystemAdmin]).IsFailure);
        Assert.True(ServicingPolicyVersion.Draft(ServicingPolicyKeys.CapBasis, "\"X\"", 2, DateTime.UtcNow, "Why", Maker, "M", [Roles.LoanOfficer]).IsFailure);
    }

    [Fact]
    public void Only_the_active_version_is_superseded_and_only_by_a_later_one()
    {
        var seeded = ServicingPolicyVersion.SeedDefault(ServicingPolicyKeys.BalanceFreshnessHours, "24", DateTime.UtcNow.Date);
        Assert.True(seeded.Supersede(1).IsFailure);
        Assert.True(seeded.Supersede(2).IsSuccess);
        Assert.Equal(ServicingPolicyStatus.Superseded, seeded.Status);
        Assert.True(seeded.Supersede(3).IsFailure);
        Assert.True(seeded.IsInForceCandidate(DateTime.UtcNow));
    }

    [Fact]
    public void Rejected_version_is_never_in_force()
    {
        var v = Pending();
        Assert.True(v.Reject(Checker, "Checker", [Roles.RiskManager], "No").IsSuccess);
        Assert.False(v.IsInForceCandidate(DateTime.UtcNow.AddYears(1)));
        Assert.True(v.Approve(Checker, "Checker", [Roles.RiskManager]).IsFailure);
    }

    [Fact]
    public void Future_dated_version_is_not_in_force_until_its_date()
    {
        var draft = ServicingPolicyVersion.Draft(ServicingPolicyKeys.BalanceFreshnessHours, "12", 2, DateTime.UtcNow.AddDays(5),
            "Later", Maker, "Maker", [Roles.SystemAdmin]).Value;
        draft.Submit(Maker);
        draft.Approve(Checker, "Checker", [Roles.RiskManager]);
        Assert.False(draft.IsInForceCandidate(DateTime.UtcNow));
        Assert.True(draft.IsInForceCandidate(DateTime.UtcNow.AddDays(6)));
    }

    [Fact]
    public void Every_agreed_default_is_catalogued()
    {
        string[] expected =
        [
            "CapBasis", "BackdatingAllowed", "ReservationPriority", "RhshfDebitWindow", "RhshfDebitWindowHours", "ExcessGrain", "BalanceFreshnessHours",
            "ArrearsBuckets", "ParThresholds", "UnknownOutcomeResolution", "ReversedGrainReallocation", "ExceptionRegister",
            "CollectionAccountRoute", "PaymentNotices", "CpfBorrower", "NapeifpBorrower",
            // CRMS-LR-019 NAP-009: days after disbursement for each financed asset's verified installation evidence.
            "NapeifpInstallationEvidenceDays", "HistoricalCutoverDate", "ReservationStaleHours",
            // CRMS-LR-014: the register's SLA by severity.
            "ExceptionSlaHours",
            "GrainPendingAlertHours",
            "ReceiptVerificationFreshnessHours", "CommodityPriceMaxAgeDays", "CommodityValuationTolerance",
            "ApprovalEscalationThreshold", "ApprovalLimitInternalControlMaker", "ApprovalLimitInternalControlChecker",
            "ApprovalLimitFinancialControlMaker", "ApprovalLimitFinancialControlChecker", "CollectionExcessTreatment",
            "StatementHeaderText", "StatementFooterText", "StatementMaxLines",
            "PortfolioGraceDays", "PortfolioDueDateRule", "PortfolioGeographyBasis", "PortfolioParEligibility", "PortfolioSnapshotHour",
        ];
        Assert.Equal(expected, ServicingPolicyKeys.All.Select(d => d.Key));
    }
}
