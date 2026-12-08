using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Domain.Aggregates.Portfolio;

/// <summary>What was recovered on one facility over one period, from core banking's own transactions as the CRMS mirrors them.</summary>
/// <param name="MixedComponents">Of the confirmed amounts above, what came as a component of a mixed cash-and-grain repayment. Already
/// counted under its own channel; shown apart, never added again (PORT-015).</param>
/// <param name="Reversed">Confirmed repayments core banking later reversed, by the period the reversal was seen in.</param>
/// <param name="WrittenOff">Written off by core banking. Never a recovery and never cash (§8).</param>
public sealed record PortfolioRecoveryFigures(
    decimal Cash,
    decimal Debit,
    decimal Grain,
    decimal Unattributed,
    decimal MixedComponents,
    decimal Reversed,
    decimal WrittenOff,
    decimal Principal,
    decimal Interest,
    decimal Charges)
{
    public static readonly PortfolioRecoveryFigures Zero = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>Every confirmed repayment, before reversals.</summary>
    public decimal Gross => Cash + Debit + Grain + Unattributed;

    /// <summary>Confirmed and not reversed: the only figure that counts as recovered.</summary>
    public decimal Net => Gross - Reversed;

    public static PortfolioRecoveryFigures operator +(PortfolioRecoveryFigures a, PortfolioRecoveryFigures b) => new(
        a.Cash + b.Cash, a.Debit + b.Debit, a.Grain + b.Grain, a.Unattributed + b.Unattributed, a.MixedComponents + b.MixedComponents,
        a.Reversed + b.Reversed, a.WrittenOff + b.WrittenOff, a.Principal + b.Principal, a.Interest + b.Interest, a.Charges + b.Charges);

    public decimal ByChannel(PortfolioRecoveryChannel channel) => channel switch
    {
        PortfolioRecoveryChannel.Cash => Cash,
        PortfolioRecoveryChannel.Debit => Debit,
        PortfolioRecoveryChannel.Grain => Grain,
        _ => Unattributed,
    };
}

/// <summary>
/// Confirmed recoveries (CRMS-LR-017 §7, P-RECOV). Only what core banking posted counts: a reservation, a posting not yet confirmed,
/// a GMP allocation or cash not yet applied to a loan is pending or unapplied, never recovered (PORT-006). Each core banking transaction
/// is counted once, whatever channel it came by and however many times it was read (PORT-013, PORT-014, PORT-016); a mixed repayment's
/// components are each one transaction under their own channel (PORT-015); a reversal is its own row and is shown as reversed.
/// </summary>
public static class PortfolioRecovery
{
    public static PortfolioRecoveryChannel ChannelOf(RepaymentChannel channel) => channel switch
    {
        RepaymentChannel.StandingInstruction => PortfolioRecoveryChannel.Debit,
        RepaymentChannel.GrainOffset => PortfolioRecoveryChannel.Grain,
        RepaymentChannel.Teller or RepaymentChannel.Api => PortfolioRecoveryChannel.Cash,
        _ => PortfolioRecoveryChannel.Unattributed,
    };

    /// <summary>The bank day a mirrored row counts in: the value date of a payment, and for a reversal the day it was first seen,
    /// so a December reversal of a November payment lowers December, not a November already reported.</summary>
    public static DateOnly CountsOn(LoanFinancialEvent e) =>
        e.EventType == LoanFinancialEventType.Reversal ? CreditFacility.BankDate(e.FirstSeenAt) : e.ValueDate;

    /// <param name="events">The facility's mirror rows. Rows read after <paramref name="seenBy"/> are left out, so a snapshot can be
    /// taken again from the same rows.</param>
    /// <param name="mixedExternalIds">The CRMS references of postings that were components of a mixed repayment.</param>
    public static PortfolioRecoveryFigures Classify(IEnumerable<LoanFinancialEvent> events, DateOnly from, DateOnly to, DateTime seenBy,
        IReadOnlySet<string>? mixedExternalIds = null)
    {
        decimal cash = 0, debit = 0, grain = 0, unattributed = 0, mixed = 0, reversed = 0, writtenOff = 0, principal = 0, interest = 0, charges = 0;
        var seen = new HashSet<(long, int)>();
        foreach (var e in events.Where(e => e.FirstSeenAt <= seenBy))
        {
            if (!seen.Add((e.CbsTransactionId, e.Revision)))
                continue; // the same core banking row twice: counted once (PORT-016)
            var day = CountsOn(e);
            if (day < from || day > to)
                continue;

            if (e.CbsTypeId == FineractLoanTransaction.WriteOff)
            {
                writtenOff += e.Amount;
                continue;
            }
            if (!FineractLoanTransaction.IsPaymentType(e.CbsTypeId))
                continue;

            if (e.EventType == LoanFinancialEventType.Reversal)
            {
                reversed -= e.Amount; // the reversal row carries the amount negated
            }
            else
            {
                switch (ChannelOf(e.Channel))
                {
                    case PortfolioRecoveryChannel.Cash: cash += e.Amount; break;
                    case PortfolioRecoveryChannel.Debit: debit += e.Amount; break;
                    case PortfolioRecoveryChannel.Grain: grain += e.Amount; break;
                    default: unattributed += e.Amount; break;
                }
                if (e.ExternalId is { } ext && mixedExternalIds?.Contains(ext) == true)
                    mixed += e.Amount;
            }
            principal += e.PrincipalPortion;
            interest += e.InterestPortion;
            charges += e.FeePortion + e.PenaltyPortion;
        }
        return new(cash, debit, grain, unattributed, mixed, reversed, writtenOff, principal, interest, charges);
    }
}
