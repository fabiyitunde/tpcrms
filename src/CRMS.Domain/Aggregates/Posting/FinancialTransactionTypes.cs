using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Domain.Aggregates.Posting;

/// <summary>What the orchestrator asks core banking to do for a transaction type.</summary>
public enum CoreBankingPostingOperation
{
    /// <summary>Nothing is sent: core banking posted it itself and the CRMS reads it back.</summary>
    Consume,
    /// <summary>POST /loans/{id}/transactions?command=repayment, with the CRMS's externalId and payment type.</summary>
    Repayment,
    /// <summary>POST /loans/{id}/charges, with the CRMS's externalId and core banking's charge id.</summary>
    AddCharge,
    /// <summary>POST /loans/{id}/transactions/{txnId}?command=undo, after the CRMS's own guards.</summary>
    Undo,
    /// <summary>POST /loans/{id}/transactions?command=goodwillCredit, with the CRMS's externalId.</summary>
    GoodwillCredit,
    /// <summary>POST /loans/{id}/transactions?command=creditBalanceRefund, with the CRMS's externalId.</summary>
    CreditBalanceRefund,
}

/// <summary>
/// One transaction type's rules (CRMS-LR-013 §3): its FT code, what core banking is asked to do, which LR-012
/// approval actions may authorise it, and which financial switches must be on before it is sent.
/// </summary>
public sealed record FinancialTransactionTypeRule(
    FinancialTransactionType Type,
    string Code,
    string Label,
    CoreBankingPostingOperation Operation,
    IReadOnlyList<ApprovalActionType> ApprovalActions,
    IReadOnlyList<string> Switches,
    bool ReducesObligation)
{
    /// <summary>Core banking posts it itself: no approval, no send, only a read-back.</summary>
    public bool IsConsumed => Operation == CoreBankingPostingOperation.Consume;

    /// <summary>Needs a core banking payment type from its account mapping.</summary>
    public bool NeedsPaymentType => Operation is CoreBankingPostingOperation.Repayment or CoreBankingPostingOperation.GoodwillCredit
        or CoreBankingPostingOperation.CreditBalanceRefund;
}

public static class FinancialTransactionTypes
{
    private static readonly ApprovalActionType[] CashApprovals = [ApprovalActionType.ManualCollectionMatch, ApprovalActionType.SuspenseAllocation];
    private static readonly string[] Writes = [FinancialSwitchNames.PostingOrchestratorEnabled, FinancialSwitchNames.LoanRepaymentEngineEnabled];

    public static readonly IReadOnlyList<FinancialTransactionTypeRule> All =
    [
        new(FinancialTransactionType.PrincipalDisbursement, "FT-001", "Loan principal disbursement", CoreBankingPostingOperation.Consume,
            [], [FinancialSwitchNames.PostingOrchestratorEnabled], ReducesObligation: false),
        new(FinancialTransactionType.CashRepayment, "FT-002", "Cash loan repayment", CoreBankingPostingOperation.Repayment,
            CashApprovals, [.. Writes, FinancialSwitchNames.CashRepaymentPostingEnabled], ReducesObligation: true),
        new(FinancialTransactionType.GrainOffset, "FT-003", "Grain debt-offset repayment", CoreBankingPostingOperation.Repayment,
            [ApprovalActionType.GrainOffset], [.. Writes, FinancialSwitchNames.GrainRepaymentPostingEnabled], ReducesObligation: true),
        // The component's own switch (cash or grain) is added by ComponentSwitch.
        new(FinancialTransactionType.MixedRepayment, "FT-004", "Mixed repayment component", CoreBankingPostingOperation.Repayment,
            [.. CashApprovals, ApprovalActionType.GrainOffset], [.. Writes, FinancialSwitchNames.MixedRepaymentEnabled], ReducesObligation: true),
        new(FinancialTransactionType.InterestPosting, "FT-005", "Interest posting", CoreBankingPostingOperation.Consume,
            [], [FinancialSwitchNames.PostingOrchestratorEnabled], ReducesObligation: false),
        // No charge action in the approval matrix: a charge raises what the borrower owes, which is an adjustment.
        new(FinancialTransactionType.Charge, "FT-006", "Approved charge", CoreBankingPostingOperation.AddCharge,
            [ApprovalActionType.Adjustment], Writes, ReducesObligation: false),
        new(FinancialTransactionType.RepaymentReversal, "FT-007", "Repayment reversal", CoreBankingPostingOperation.Undo,
            [ApprovalActionType.Reversal], [.. Writes, FinancialSwitchNames.FinancialReversalEnabled], ReducesObligation: false),
        new(FinancialTransactionType.FinancialAdjustment, "FT-008", "Financial adjustment", CoreBankingPostingOperation.GoodwillCredit,
            [ApprovalActionType.Adjustment, ApprovalActionType.ProgrammeSubsidyTreatment], Writes, ReducesObligation: true),
        new(FinancialTransactionType.RefundOrExcess, "FT-009", "Refund or excess settlement", CoreBankingPostingOperation.CreditBalanceRefund,
            [ApprovalActionType.Refund, ApprovalActionType.ExcessValueResolution], Writes, ReducesObligation: false),
        new(FinancialTransactionType.FinalSettlement, "FT-010", "Final loan settlement", CoreBankingPostingOperation.Repayment,
            [.. CashApprovals, ApprovalActionType.GrainOffset, ApprovalActionType.SettlementCorrection], Writes, ReducesObligation: true),
    ];

    public static FinancialTransactionTypeRule Of(FinancialTransactionType type) => All.Single(r => r.Type == type);

    public static string Code(FinancialTransactionType type) => Of(type).Code;

    /// <summary>The switches a send needs, with a mixed component's own cash or grain switch.</summary>
    public static IReadOnlyList<string> SwitchesFor(FinancialTransactionType type, PostingComponent? component)
    {
        var rule = Of(type);
        if (type != FinancialTransactionType.MixedRepayment || component is null)
            return rule.Switches;
        return [.. rule.Switches, component == PostingComponent.Grain
            ? FinancialSwitchNames.GrainRepaymentPostingEnabled
            : FinancialSwitchNames.CashRepaymentPostingEnabled];
    }

    /// <summary>The approval actions that may authorise a mixed component: grain or cash, not either.</summary>
    public static IReadOnlyList<ApprovalActionType> ApprovalActionsFor(FinancialTransactionType type, PostingComponent? component) =>
        type != FinancialTransactionType.MixedRepayment || component is null
            ? Of(type).ApprovalActions
            : component == PostingComponent.Grain ? [ApprovalActionType.GrainOffset] : CashApprovals;

    /// <summary>
    /// Whose approved account mapping a posting is sent with: its own type's, except a mixed component's grain part, which is
    /// a grain offset in core banking and posts with the grain offset's mapping (FT-003: the "GMP offset" payment type, and
    /// with it core banking's grain accounting rule), so the read-back and the portal see it as grain, never as cash. A
    /// mixed component's cash part keeps FT-004's own mapping.
    /// </summary>
    public static FinancialTransactionType MappingTypeFor(FinancialTransactionType type, PostingComponent? component) =>
        type == FinancialTransactionType.MixedRepayment && component == PostingComponent.Grain ? FinancialTransactionType.GrainOffset : type;
}
