using CRMS.Application.Approvals;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Posting;

/// <summary>
/// Stage C of the orchestration (CRMS-LR-013 §6, ORCH-C; rules CBS-003 to CBS-006, CBS-015, CBS-016, CBS-024): the
/// facility, borrower, currency, programme, account mapping, source and approval action are checked when the
/// instruction is raised, and again with core banking's loan read back just before it is sent, with the amount
/// against what the loan can take. Each problem is said in words; any one stops the posting.
/// </summary>
public static class PostingReadiness
{
    public static List<string> Static(FinancialPostingInstruction i, CreditFacility? facility, ApprovalRequest? approval,
        PostingAccountMapping? mapping)
    {
        var problems = new List<string>();
        var rule = i.Rule;

        // CBS-003: the facility.
        if (facility is null)
        {
            problems.Add("There is no facility with that id.");
            return problems;
        }
        if (facility.CbsLoanId is null)
            problems.Add($"Facility {facility.FacilityReference} has no core banking loan to post to.");
        if (facility.Status is not (CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid or CreditFacilityStatus.Settled))
            problems.Add($"Facility {facility.FacilityReference} is {facility.Status}; postings go only to a booked, disbursed loan.");
        if (i.FacilityReference != facility.FacilityReference)
            problems.Add($"The instruction names facility {i.FacilityReference}, but the facility is {facility.FacilityReference}.");

        // CBS-024: programmes are kept apart.
        var programme = ApprovalProgrammes.Of(facility);
        if (!SwitchProgrammes.Covers(i.Programme, programme))
            problems.Add($"The instruction comes from programme {i.Programme}, but the facility belongs to {programme}.");
        if (i.SourceSystem == PostingSourceSystem.RhshfPortal && facility.Track != FacilityTrack.Rhshf)
            problems.Add("The RH-SHF portal can only send postings for RH-SHF facilities.");
        if (i.TransactionType is FinancialTransactionType.GrainOffset || i.Component == PostingComponent.Grain)
        {
            if (facility.Track == FacilityTrack.Corporate)
                problems.Add("A grain offset is not a repayment route for a corporate loan.");
            // CRMS-LR-019 A19-CHAN, ADP-021: grain is never a CPF repayment route unless a product policy enables it explicitly with the
            // GMP controls, which slice A does not build; a CPF loan is repaid in cash through the shared routes.
            if (facility.Track == FacilityTrack.Cpf)
                problems.Add("Grain repayment is not enabled for CPF facilities: it needs explicit product eligibility and the GMP controls.");
            // CRMS-LR-019 slice B: NAPEIFP's ESP repays by bank transfer or virtual account (NAP-010); grain is never offset against it.
            if (facility.Track == FacilityTrack.Napeifp)
                problems.Add("Grain repayment is not enabled for NAPEIFP facilities: an ESP repays by bank transfer or virtual account.");
        }

        // CBS-004: the legal borrower.
        if (i.BorrowerId is not null && !string.Equals(i.BorrowerId, facility.BorrowerPartyId, StringComparison.OrdinalIgnoreCase))
            problems.Add($"The instruction names borrower {i.BorrowerId}, but the facility's legal borrower is {facility.BorrowerPartyId ?? "unnamed"}.");

        // CBS-005: one currency throughout.
        if (!string.Equals(i.Currency, facility.Currency, StringComparison.OrdinalIgnoreCase))
            problems.Add($"The instruction is in {i.Currency}, but the facility is in {facility.Currency}.");

        // CBS-002: the approval, and that it is the kind this type may rest on.
        if (approval is null)
        {
            problems.Add("The approval the instruction names does not exist.");
        }
        else
        {
            var allowed = FinancialTransactionTypes.ApprovalActionsFor(i.TransactionType, i.Component);
            if (!allowed.Contains(approval.ActionType))
                problems.Add($"{rule.Code} cannot rest on an approval for {ApprovalRoles.Label(approval.ActionType)}.");
            if (approval.FacilityId != i.FacilityId)
                problems.Add("The approval is for a different loan.");
            if (approval.BorrowerId is { Length: > 0 } ab && !string.Equals(ab, facility.BorrowerPartyId, StringComparison.OrdinalIgnoreCase))
                problems.Add($"The approval names borrower {ab}, not the facility's legal borrower.");
            if (!string.Equals(approval.Currency, i.Currency, StringComparison.OrdinalIgnoreCase))
                problems.Add($"The approval is in {approval.Currency}, the instruction in {i.Currency}.");
            if (!SwitchProgrammes.Covers(approval.Programme, programme))
                problems.Add($"The approval was raised for programme {approval.Programme}, the facility belongs to {programme}.");
            if (approval.Amount < i.Amount)
                problems.Add($"The posting is for {i.Amount:N2}, more than the {approval.Amount:N2} approved.");
            if (approval.SourceTransactionId is { Length: > 0 } src && !string.Equals(src, i.SourceTransactionId, StringComparison.Ordinal))
                problems.Add($"The approval is for source transaction {src}, not {i.SourceTransactionId}.");
            if (i.ReversesCbsTransactionId is { } rev && approval.OriginalTransactionReference is { Length: > 0 } orig
                && !string.Equals(orig, rev.ToString(), StringComparison.Ordinal))
                problems.Add($"The approval reverses transaction {orig}, not {rev}.");
        }

        // CBS-015: the approved account mapping.
        if (mapping is null)
            problems.Add(FinancialTransactionTypes.MappingTypeFor(i.TransactionType, i.Component) is var mt && mt != i.TransactionType
                ? $"There is no approved account mapping for {FinancialTransactionTypes.Code(mt)} {FinancialTransactionTypes.Of(mt).Label} on programme {programme}, which a {rule.Code} grain component posts with. Finance must have one approved first."
                : $"There is no approved account mapping for {rule.Code} {rule.Label} on programme {programme}. Finance must have one approved first.");
        else
        {
            if (mapping.TransactionType != FinancialTransactionTypes.MappingTypeFor(i.TransactionType, i.Component)
                || mapping.Status != PostingAccountMappingStatus.Active)
                problems.Add("The account mapping is not the one in force for this transaction type.");
            if (!string.Equals(mapping.Currency, i.Currency, StringComparison.OrdinalIgnoreCase))
                problems.Add($"The account mapping is for {mapping.Currency}, the posting is in {i.Currency}.");
            if (rule.NeedsPaymentType && mapping.CbsPaymentTypeId is not > 0)
                problems.Add("The account mapping names no core banking payment type.");
            if (rule.Operation == CoreBankingPostingOperation.AddCharge && mapping.CbsChargeId is not > 0)
                problems.Add("The account mapping names no core banking charge.");
            if (i.AccountMappingId is { } recorded && (recorded != mapping.Id || i.AccountMappingVersion != mapping.Version))
                problems.Add($"The account mapping changed since the instruction was approved (v{i.AccountMappingVersion} then, v{mapping.Version} now).");
        }
        return problems;
    }

    /// <summary>
    /// The checks that need the loan as core banking holds it now: the loan and client are the facility's, the currency
    /// matches, and the amount fits what the loan can take (CBS-006), counting what other unresolved postings claim.
    /// </summary>
    public static List<string> AgainstLoan(FinancialPostingInstruction i, CreditFacility facility, FineractLoanWithTransactions loan,
        decimal otherClaims)
    {
        var problems = new List<string>();
        if (facility.CbsLoanId != loan.Loan.Id)
            problems.Add($"Core banking answered for loan {loan.Loan.Id}, not the facility's loan {facility.CbsLoanId}.");
        if (facility.CbsClientId is { } client && loan.ClientId is { } cbsClient && client != cbsClient)
            problems.Add($"Core banking holds the loan for client {cbsClient}, not the facility's borrower (client {client}).");
        if (loan.CurrencyCode is { Length: > 0 } cur && !string.Equals(cur, i.Currency, StringComparison.OrdinalIgnoreCase))
            problems.Add($"Core banking holds the loan in {cur}, the posting is in {i.Currency}.");

        var outstanding = loan.Loan.Summary.TotalOutstanding;
        switch (i.TransactionType)
        {
            case FinancialTransactionType.CashRepayment or FinancialTransactionType.GrainOffset or FinancialTransactionType.MixedRepayment
                or FinancialTransactionType.FinancialAdjustment:
                if (!loan.Loan.SummaryReported)
                    problems.Add("Core banking gave no summary for the loan, so what it still owes is not known.");
                else if (i.Amount + otherClaims > outstanding)
                    problems.Add($"The posting of {i.Amount:N2}{(otherClaims > 0 ? $" with {otherClaims:N2} already on its way" : "")} is more than the {outstanding:N2} the loan still owes. " +
                                 "Value above what is owed is an excess-value decision, not a repayment.");
                break;
            case FinancialTransactionType.FinalSettlement:
                if (!loan.Loan.SummaryReported)
                    problems.Add("Core banking gave no summary for the loan, so what settles it is not known.");
                else if (otherClaims > 0)
                    problems.Add($"Another posting of {otherClaims:N2} is still on its way; settle once it is resolved.");
                else if (i.Amount != outstanding)
                    problems.Add($"A final settlement must be exactly what the loan owes: {outstanding:N2}, not {i.Amount:N2}.");
                break;
            case FinancialTransactionType.RefundOrExcess:
                if (i.Amount > loan.TotalOverpaid)
                    problems.Add($"Core banking holds {loan.TotalOverpaid:N2} overpaid on the loan; a refund of {i.Amount:N2} is more than that.");
                break;
            case FinancialTransactionType.RepaymentReversal:
                var original = loan.Transactions.FirstOrDefault(t => t.Id == i.ReversesCbsTransactionId);
                if (original is null)
                    problems.Add($"Transaction {i.ReversesCbsTransactionId} is not on loan {loan.Loan.Id}.");
                else
                {
                    if (original.ManuallyReversed)
                        problems.Add($"Transaction {original.Id} is already reversed.");
                    if (!FineractLoanTransaction.IsPaymentType(original.TypeId))
                        problems.Add($"Transaction {original.Id} is a {original.TypeValue ?? original.TypeId.ToString()}, not a repayment.");
                    // A whole reversal undoes all of it; a partial one (CRMS-LR-014 RC-004) undoes it and leaves the rest in its place.
                    if (original.Amount != i.Amount + (i.ReplacementAmount ?? 0m))
                        problems.Add(i.ReplacementAmount is { } rest
                            ? $"Transaction {original.Id} is for {original.Amount:N2}; the partial reversal of {i.Amount:N2} leaving {rest:N2} does not add up to it."
                            : $"Transaction {original.Id} is for {original.Amount:N2}; the reversal is for {i.Amount:N2}.");
                }
                break;
        }
        return problems;
    }
}
