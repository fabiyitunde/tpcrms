using CRMS.Domain.Aggregates.Posting;

namespace CRMS.Domain.Aggregates.Cash;

/// <summary>
/// Works the issue's payment status (§4, CS-STATUS) out of what is stored: the receipt's own status, its posting
/// instruction's status and its last reconciliation. A receipt can be bank-confirmed and not posted, or posted and not
/// yet reconciled, and the stage says which.
/// </summary>
public static class CashPaymentStages
{
    private static readonly HashSet<CashReconciliationState> Held =
    [
        CashReconciliationState.AmountMismatch, CashReconciliationState.FacilityMismatch, CashReconciliationState.DuplicateSuspected,
        CashReconciliationState.ReversalMismatch, CashReconciliationState.ManualReviewRequired,
    ];

    public static bool IsHeld(CashReconciliationState state) => Held.Contains(state);

    public static CashPaymentStage Of(CashStatementLine line, PostingStatus? posting)
    {
        switch (line.Status)
        {
            case CashLineStatus.Received:
                return CashPaymentStage.BankConfirmed;
            case CashLineStatus.Matched:
            case CashLineStatus.AwaitingApproval:
                return CashPaymentStage.MatchedPendingAllocation;
            case CashLineStatus.Suspense:
                return CashPaymentStage.Suspense;
            case CashLineStatus.Returned:
                return posting is PostingStatus.Confirmed ? CashPaymentStage.ReversalPending : CashPaymentStage.Reversed;
            case CashLineStatus.ReservedForMixed when posting is null:
                return CashPaymentStage.MatchedPendingAllocation;
            case CashLineStatus.PostingRaised:
            case CashLineStatus.ReservedForMixed:
                return posting switch
                {
                    PostingStatus.Unknown => CashPaymentStage.PostingUnknown,
                    PostingStatus.Rejected or PostingStatus.Failed => CashPaymentStage.Rejected,
                    PostingStatus.Reversed => CashPaymentStage.Reversed,
                    PostingStatus.Confirmed when line.ReconciliationState == CashReconciliationState.Reconciled => CashPaymentStage.Reconciled,
                    PostingStatus.Confirmed when IsHeld(line.ReconciliationState) => CashPaymentStage.ReconciliationHold,
                    PostingStatus.Confirmed => CashPaymentStage.PostingConfirmed,
                    _ => CashPaymentStage.PendingPosting,
                };
            default:
                return CashPaymentStage.BankConfirmed;
        }
    }

    public static CashPaymentStage Of(CashPaymentNotice notice) => CashPaymentStage.NotificationReceived;
}
