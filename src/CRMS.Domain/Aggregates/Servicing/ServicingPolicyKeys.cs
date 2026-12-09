namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// The servicing policy settings, their value types and the defaults agreed in the CRMSQA#5-#24
/// designs. The seeder adds each missing key as version 1 with its default; after that only the
/// maker-checker flow on <see cref="ServicingPolicyVersion"/> changes them.
/// </summary>
public static class ServicingPolicyKeys
{
    public const string CapBasis = nameof(CapBasis);
    public const string BackdatingAllowed = nameof(BackdatingAllowed);
    public const string ReservationPriority = nameof(ReservationPriority);
    public const string RhshfDebitWindow = nameof(RhshfDebitWindow);
    public const string RhshfDebitWindowHours = nameof(RhshfDebitWindowHours);
    public const string GrainPendingAlertHours = nameof(GrainPendingAlertHours);
    public const string ExcessGrain = nameof(ExcessGrain);
    public const string BalanceFreshnessHours = nameof(BalanceFreshnessHours);
    public const string ArrearsBuckets = nameof(ArrearsBuckets);
    public const string ParThresholds = nameof(ParThresholds);
    public const string UnknownOutcomeResolution = nameof(UnknownOutcomeResolution);
    public const string ReversedGrainReallocation = nameof(ReversedGrainReallocation);
    public const string ExceptionRegister = nameof(ExceptionRegister);
    public const string CollectionAccountRoute = nameof(CollectionAccountRoute);
    public const string PaymentNotices = nameof(PaymentNotices);
    public const string CpfBorrower = nameof(CpfBorrower);
    public const string NapeifpBorrower = nameof(NapeifpBorrower);
    /// <summary>CRMS-LR-019 NAP-009: days after an ESP facility is disbursed by which each financed asset needs verified installation
    /// evidence, before the programme reconciliation raises it in the register.</summary>
    public const string NapeifpInstallationEvidenceDays = nameof(NapeifpInstallationEvidenceDays);
    public const string HistoricalCutoverDate = nameof(HistoricalCutoverDate);
    public const string ReservationStaleHours = nameof(ReservationStaleHours);
    /// <summary>CRMS-LR-014: how long an exception of each severity may stay open before it is past its SLA.</summary>
    public const string ExceptionSlaHours = nameof(ExceptionSlaHours);

    // Warehouse receipts and commodity valuation (CRMS-LR-008). Defaults until BOA answers E5.
    public const string ReceiptVerificationFreshnessHours = nameof(ReceiptVerificationFreshnessHours);
    public const string CommodityPriceMaxAgeDays = nameof(CommodityPriceMaxAgeDays);
    public const string CommodityValuationTolerance = nameof(CommodityValuationTolerance);

    // Money approvals (CRMS-LR-012). None has a default: BOA sets each one, and until then it is unset.
    public const string ApprovalEscalationThreshold = nameof(ApprovalEscalationThreshold);
    public const string ApprovalLimitInternalControlMaker = nameof(ApprovalLimitInternalControlMaker);
    public const string ApprovalLimitInternalControlChecker = nameof(ApprovalLimitInternalControlChecker);
    public const string ApprovalLimitFinancialControlMaker = nameof(ApprovalLimitFinancialControlMaker);
    public const string ApprovalLimitFinancialControlChecker = nameof(ApprovalLimitFinancialControlChecker);

    // Cash repayment (CRMS-LR-010).
    public const string CollectionExcessTreatment = nameof(CollectionExcessTreatment);

    // FAC statements (CRMS-LR-016 D16-1). Defaults until BOA approves its wording.
    public const string StatementHeaderText = nameof(StatementHeaderText);
    public const string StatementFooterText = nameof(StatementFooterText);
    public const string StatementMaxLines = nameof(StatementMaxLines);
    // Portfolio reporting (CRMS-LR-017). ArrearsBuckets and ParThresholds above are its bands and thresholds.
    public const string PortfolioGraceDays = nameof(PortfolioGraceDays);
    public const string PortfolioDueDateRule = nameof(PortfolioDueDateRule);
    public const string PortfolioGeographyBasis = nameof(PortfolioGeographyBasis);
    public const string PortfolioParEligibility = nameof(PortfolioParEligibility);
    public const string PortfolioSnapshotHour = nameof(PortfolioSnapshotHour);

    /// <param name="ValueType">The .NET type the JSON value reads as.</param>
    /// <param name="DefaultJson">The agreed default, as JSON.</param>
    /// <param name="AllowedValues">For a text setting, the values it may take; null when any non-blank text is allowed.</param>
    public sealed record Definition(
        string Key,
        string Label,
        string Description,
        Type ValueType,
        string DefaultJson,
        IReadOnlyList<string>? AllowedValues = null);

    public static readonly IReadOnlyList<Definition> All =
    [
        new(CapBasis, "Repayment cap basis",
            "What a repayment is capped at: the loan's full outstanding balance, or only what is due and overdue.",
            typeof(string), "\"FullOutstanding\"", ["FullOutstanding", "DueAndOverdue"]),
        new(BackdatingAllowed, "Backdated repayments",
            "Whether a repayment may be posted with a value date earlier than the day it is posted.",
            typeof(bool), "false"),
        new(ReservationPriority, "Reservation priority",
            "How competing cash and grain repayments on one loan are ordered. First to reserve wins favours neither.",
            typeof(string), "\"FirstToReserve\"", ["FirstToReserve", "GrainFirst", "CashFirst"]),
        new(RhshfDebitWindow, "RH-SHF debit window",
            "Hold CRMS postings on RH-SHF loans while core banking's nightly standing-instruction debit runs.",
            typeof(bool), "true"),
        new(RhshfDebitWindowHours, "RH-SHF debit window hours (Lagos time)",
            "When core banking's nightly standing-instruction debit may run, as HH:mm-HH:mm Lagos time. While RH-SHF debit window is on, " +
            "no grain offset is reserved or posted on a loan with an instalment due today or earlier inside these hours (CRMS-LR-011 Dec 4).",
            typeof(string), "\"22:00-06:00\""),
        new(ExcessGrain, "Excess grain",
            "What happens to grain worth more than the loan can take: cut the quantity to fit and hold the rest.",
            typeof(string), "\"CutAndHold\"", ["CutAndHold"]),
        new(BalanceFreshnessHours, "Balance freshness (hours)",
            "How old a balance read from core banking may be before it is shown as stale and re-read before any posting.",
            typeof(int), "24"),
        new(ArrearsBuckets, "Arrears buckets",
            "Days-past-due bands used for arrears reporting.",
            typeof(string[]), "[\"0\",\"1-30\",\"31-60\",\"61-90\",\"91-180\",\"181+\"]"),
        new(ParThresholds, "PAR thresholds",
            "Days past due at which portfolio-at-risk is measured (PAR1, PAR30, ...).",
            typeof(int[]), "[1,30,60,90]"),
        new(UnknownOutcomeResolution, "Unknown core banking outcome",
            "How a posting whose result core banking never confirmed is resolved: by two people, after reading the loan back.",
            typeof(string), "\"TwoPerson\"", ["TwoPerson"]),
        new(ReversedGrainReallocation, "Reallocating reversed grain",
            "Whether grain released by a reversal can be allocated again only with its own approval.",
            typeof(string), "\"SeparateApproval\"", ["SeparateApproval"]),
        new(ExceptionRegister, "Exception register",
            "Which system holds the register of servicing exceptions.",
            typeof(string), "\"Crms\"", ["Crms"]),
        new(CollectionAccountRoute, "Collection-account route",
            "Whether repayments into a BOA collection account (statement import and matching) are used.",
            typeof(string), "\"Off\"", ["Off", "On"]),
        new(PaymentNotices, "Payment notices",
            "Whether a payment notice from the portal binds the CRMS to post, or only tells it a payment is expected.",
            typeof(string), "\"NonBinding\"", ["NonBinding", "Binding"]),
        new(CpfBorrower, "CPF legal borrower",
            "Who the legal borrower is on a Cooperative Production Financing facility.",
            typeof(string), "\"Cooperative\"", ["Cooperative", "Member", "Both"]),
        new(NapeifpBorrower, "NAPEIFP legal borrower",
            "Who the legal borrower is on a NAPEIFP facility.",
            typeof(string), "\"Esp\"", ["Esp"]),
        new(NapeifpInstallationEvidenceDays, "NAPEIFP installation evidence (days)",
            "How many days after an ESP facility is disbursed each financed energy asset may go without verified installation evidence before " +
            "the programme reconciliation raises it in the exception register (CRMS-LR-019 NAP-009).",
            typeof(int), "90"),
        new(HistoricalCutoverDate, "Historical cut-over date",
            "Loans booked before this date are onboarded as historical facilities. Not set until the bank decides it.",
            typeof(DateOnly?), "null"),
        new(ReservationStaleHours, "Repayment reservation alert (hours)",
            "A repayment reservation held on a loan for longer than this without reaching core banking is raised in the exception register " +
            "and holds the loan's settlement (CRMS-LR-011 MX-H).",
            typeof(int), "72"),
        new(ExceptionSlaHours, "Exception SLA (hours, by severity)",
            "How long an exception in the register may stay open before it is past its SLA, for High, Medium and Low severity in that order " +
            "(CRMS-LR-014 ageing). Past it, the register shows it as overdue; nothing else changes.",
            typeof(int[]), "[24,72,168]"),
        new(GrainPendingAlertHours, "Grain allocation pending alert (hours)",
            "A grain offset reserved but not posted, or an ordinary sale the portal has not confirmed paid, for longer than this is raised " +
            "in the exception register (CRMS-LR-007 §10).",
            typeof(int), "72"),
        new(ReceiptVerificationFreshnessHours, "Receipt verification freshness (hours)",
            "How long a warehouse receipt verification stays good for. An older one must be verified again before any of the receipt is allocated or pledged.",
            typeof(int), "24"),
        new(CommodityPriceMaxAgeDays, "Commodity price age limit (days)",
            "How many days after its quote date a commodity price may still value grain. An older price is stale and blocks the valuation.",
            typeof(int), "7"),
        new(CommodityValuationTolerance, "Grain offset valuation tolerance (NGN)",
            "How far a grain offset amount may differ from the approved valuation of the allocation it names before it is refused as a valuation discrepancy.",
            typeof(decimal), "0"),
        new(ApprovalEscalationThreshold, "Approval escalation threshold (NGN)",
            "Any money action the approval matrix gives fewer than four stages needs all four (IC maker, IC checker, FC maker, FC checker) when its amount is above this. " +
            "Not set until BOA decides it; while unset, nothing is escalated by amount.",
            typeof(decimal?), "null"),
        new(ApprovalLimitInternalControlMaker, "IC maker approval limit (NGN)",
            "The largest amount an IC maker may recommend. Not set until BOA decides it; while unset there is no limit.",
            typeof(decimal?), "null"),
        new(ApprovalLimitInternalControlChecker, "IC checker approval limit (NGN)",
            "The largest amount an IC checker may approve. Not set until BOA decides it; while unset there is no limit.",
            typeof(decimal?), "null"),
        new(ApprovalLimitFinancialControlMaker, "FC maker approval limit (NGN)",
            "The largest amount an FC maker may recommend. Not set until BOA decides it; while unset there is no limit.",
            typeof(decimal?), "null"),
        new(ApprovalLimitFinancialControlChecker, "FC checker approval limit (NGN)",
            "The largest amount an FC checker may approve. Not set until BOA decides it; while unset there is no limit.",
            typeof(decimal?), "null"),
        new(CollectionExcessTreatment, "Excess on the collection-account route",
            "What happens to the part of a collection-account receipt above what the loan owes (BOA decision Dec 4): held in suspense until BOA decides its treatment; it is never applied as a negative balance, a fee or interest.",
            typeof(string), "\"HoldInSuspense\"", ["HoldInSuspense"]),
        new(StatementHeaderText, "Loan statement header",
            "The heading printed under the Bank of Agriculture name on every FAC loan statement and schedule document (CRMS-LR-016 D16-1). " +
            "Until BOA approves its own wording, the default is used.",
            typeof(string), "\"Loan Statement\""),
        new(StatementFooterText, "Loan statement footer note",
            "The explanatory note printed at the foot of every FAC loan statement and schedule document (CRMS-LR-016 D16-1).",
            typeof(string),
            "\"Figures are those held by the Bank of Agriculture's core banking system as at the data-as-of time shown. Pending items are not " +
            "included in any balance. Interest and charges are shown when they fall due on the schedule. Queries: contact your BOA branch.\""),
        new(StatementMaxLines, "Loan statement line limit",
            "The most lines one statement may carry. A longer period is refused with a request to choose a shorter one, so a statement " +
            "is always produced in bounded time and memory (CRMS-LR-016 FAC-023).",
            typeof(int), "2000"),
        new(PortfolioGraceDays, "Portfolio arrears grace (days)",
            "Days after an instalment's due date during which it is due but not yet overdue, for days past due, arrears and PAR (CRMS-LR-017 P-DPD). " +
            "Calendar days. Zero until BOA approves a grace period.",
            typeof(int), "0"),
        new(PortfolioDueDateRule, "Portfolio due-date rule",
            "Whether a due date falling on a Saturday or Sunday is treated as due the next Monday when days past due are counted (CRMS-LR-017 P-DPD). " +
            "Calendar days until BOA says otherwise.",
            typeof(string), "\"Calendar\"", ["Calendar", "NextBusinessDay"]),
        new(PortfolioGeographyBasis, "Portfolio geography",
            "Which state a facility is reported under: the FAC's registered state (decision P2), or the state the Farmers Portal last sent for it.",
            typeof(string), "\"FacRegisteredState\"", ["FacRegisteredState", "PortalFeedState"]),
        new(PortfolioParEligibility, "PAR denominator",
            "Which facilities make up the portfolio PAR is measured against: drawn facilities with principal outstanding and figures from core banking. " +
            "Historical loans not yet certified and loans core banking could not be read are never in it.",
            typeof(string), "\"DrawnWithOutstandingPrincipal\"", ["DrawnWithOutstandingPrincipal"]),
        new(PortfolioSnapshotHour, "Portfolio snapshot hour (Lagos time)",
            "The hour of the day, Lagos time, after which the day's portfolio snapshot is taken, once the nightly reconciliation has run.",
            typeof(int), "6"),
    ];

    /// <summary>The limit setting for each approval stage.</summary>
    public static string ApprovalLimitKey(Approvals.ApprovalStage stage) => stage switch
    {
        Approvals.ApprovalStage.InternalControlMaker => ApprovalLimitInternalControlMaker,
        Approvals.ApprovalStage.InternalControlChecker => ApprovalLimitInternalControlChecker,
        Approvals.ApprovalStage.FinancialControlMaker => ApprovalLimitFinancialControlMaker,
        Approvals.ApprovalStage.FinancialControlChecker => ApprovalLimitFinancialControlChecker,
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    public static Definition? Find(string key) =>
        All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));
}
