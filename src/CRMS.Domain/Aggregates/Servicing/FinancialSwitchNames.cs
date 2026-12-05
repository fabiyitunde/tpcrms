namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// The financial switches of the loan repayment module. The first nine are the names CRMS-LR-020
/// proposes; the last three gate the servicing foundations (core banking read-back, portal events,
/// reconciliation) that the others build on. Every one is registered off and stays off until two
/// people turn it on (see <see cref="FinancialSwitch"/>).
/// </summary>
public static class FinancialSwitchNames
{
    public const string LoanRepaymentEngineEnabled = nameof(LoanRepaymentEngineEnabled);
    public const string CashRepaymentPostingEnabled = nameof(CashRepaymentPostingEnabled);
    public const string GrainRepaymentPostingEnabled = nameof(GrainRepaymentPostingEnabled);
    public const string MixedRepaymentEnabled = nameof(MixedRepaymentEnabled);
    public const string HistoricalFacilityOnboardingEnabled = nameof(HistoricalFacilityOnboardingEnabled);
    public const string FinancialReversalEnabled = nameof(FinancialReversalEnabled);
    public const string CpfRepaymentAdapterEnabled = nameof(CpfRepaymentAdapterEnabled);
    public const string NapeifpRepaymentAdapterEnabled = nameof(NapeifpRepaymentAdapterEnabled);
    public const string PortfolioFinancialReportingEnabled = nameof(PortfolioFinancialReportingEnabled);
    public const string ServicingReadBackEnabled = nameof(ServicingReadBackEnabled);
    public const string ServicingPortalEventsEnabled = nameof(ServicingPortalEventsEnabled);
    public const string ServicingReconciliationEnabled = nameof(ServicingReconciliationEnabled);

    public sealed record Definition(string Name, string Label, string Description, string DeactivationProcedure);

    private const string StandardDeactivation =
        "1. Request the switch off here and have a second person approve it. " +
        "2. Confirm in Admin > Financial Controls that it reads Off for this environment. " +
        "3. Check nothing is left half-done: any instruction already sent to core banking is reconciled, never resent. " +
        "4. Record the incident or change reference in the request.";

    public static readonly IReadOnlyList<Definition> All =
    [
        new(LoanRepaymentEngineEnabled, "Loan repayment engine",
            "Master switch for the repayment module. While off, the CRMS records no repayment of its own and every loan behaves as it does today.",
            StandardDeactivation + " Turning this off stops every other repayment switch from having any effect."),
        new(CashRepaymentPostingEnabled, "Cash repayment posting",
            "The CRMS may post cash repayments to core banking on a borrower's loan.",
            StandardDeactivation + " Payments received while off are held for posting, not lost."),
        new(GrainRepaymentPostingEnabled, "Grain repayment posting",
            "The CRMS may post grain (commodity) offsets confirmed by the portal to core banking as loan repayments.",
            StandardDeactivation + " Grain already reserved stays reserved; nothing is posted until the switch is on again."),
        new(MixedRepaymentEnabled, "Mixed cash and grain repayment",
            "One instalment may be settled partly in cash and partly in grain.",
            StandardDeactivation + " Each source is then handled on its own; nothing already allocated is undone."),
        new(HistoricalFacilityOnboardingEnabled, "Historical facility onboarding",
            "Loans booked before the cut-over may be brought into the CRMS with a certified opening balance.",
            StandardDeactivation + " Onboarding cases in progress stay where they are until the switch is on again."),
        new(FinancialReversalEnabled, "Financial reversals",
            "Approved reversals of posted repayments may be sent to core banking.",
            StandardDeactivation + " Approved reversals not yet sent wait; none is sent twice."),
        new(CpfRepaymentAdapterEnabled, "CPF repayment adapter",
            "Repayments for Cooperative Production Financing facilities go through the shared repayment engine.",
            StandardDeactivation),
        new(NapeifpRepaymentAdapterEnabled, "NAPEIFP repayment adapter",
            "Repayments for NAPEIFP energy-service facilities go through the shared repayment engine.",
            StandardDeactivation),
        new(PortfolioFinancialReportingEnabled, "Portfolio financial reporting",
            "Portfolio dashboards and reports built from the repayment module's figures are shown.",
            StandardDeactivation + " Reports fall back to what they showed before."),
        new(ServicingReadBackEnabled, "Core banking read-back",
            "The CRMS reads loans, transactions and schedules back from core banking to keep its mirror current.",
            StandardDeactivation + " The mirror then keeps the figures from the last read, marked with their age."),
        new(ServicingPortalEventsEnabled, "Servicing events to the portal",
            "Repayment and balance events are sent to the Farmers Portal.",
            StandardDeactivation + " Events raised while off stay in the outbox and are sent in order once it is on again."),
        new(ServicingReconciliationEnabled, "Servicing reconciliation",
            "The CRMS compares its records with core banking and its general ledger and raises exceptions for differences.",
            StandardDeactivation),
    ];

    public static Definition? Find(string name) =>
        All.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));
}
