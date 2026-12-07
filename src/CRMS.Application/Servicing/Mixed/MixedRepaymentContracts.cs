using System.Globalization;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Mixed;

// Mixed cash and grain repayment (CRMS-LR-011, CRMSQA#15). Core banking stays the ledger: nothing here changes a
// balance. The CRMS reserves room on a loan for each repayment that goes through it, posts it only through the LR-013
// orchestrator, records any excess with its source and approved treatment, and settles the loan only when everything
// reconciles. Everything is off until MixedRepaymentEnabled is switched on by two people.

/// <summary>One repayment source asking for room on a loan (Stage A: registration; Stage D: reservation).</summary>
/// <param name="SourceKey">The source's own durable id: the portal's allocation id, the bank statement line's key. The same
/// key again is the same request (MIX-011, MIX-012).</param>
/// <param name="VerificationReference">What verified it (Stage B): the matched bank credit, the portal's verified grain
/// facts. Without it the source is pending, and pending is not paid (MIX-R005).</param>
/// <param name="AllowPartial">Whether less than asked may be reserved (grain is cut and the rest held, M2). When false and
/// the loan cannot take all of it, nothing is reserved.</param>
/// <param name="ArrivedAt">When the source arrived, for ordering sources that arrive together (M3).</param>
/// <param name="EnablingSwitch">The switch that lets this channel reserve (FinancialSwitchNames). MixedRepaymentEnabled when
/// not named; the GMP grain allocation intake (CRMS-LR-007) names GrainRepaymentPostingEnabled, so grain offsets share this
/// one ledger whether or not mixed repayment is on.</param>
/// <param name="Fit">The most of what is left on the loan this source can take in whole units: grain is cut to whole
/// kilograms (M2), so the reserved amount is exactly the value of the tonnes that go to the loan. Never more than given.</param>
public sealed record ReservationRequest(
    ReservationChannel Channel,
    string SourceKey,
    Guid FacilityId,
    string? FacilityReference,
    string? BorrowerId,
    decimal Amount,
    string Currency,
    string? SourceReference,
    string? VerificationReference,
    bool AllowPartial = true,
    string? GroupReference = null,
    DateTime? ArrivedAt = null,
    string? CorrelationId = null,
    string? EnablingSwitch = null,
    Func<decimal, decimal>? Fit = null,
    Guid? StatementLineId = null,
    bool RecordExcess = true);
// StatementLineId: for cash, the matched collection-account bank statement line the money is (CRMS-LR-010). Every cash
// source names one: one bank credit backs one reservation (unique in the database).
// RecordExcess: false when the caller holds the part that does not fit itself (the collection route holds it in its
// suspense queue, as BOA decided on Dec 4), so the same money is never in two queues.

/// <summary>Why nothing (or less) was reserved, for callers that act on the reason (the grain intake holds its tonnes by it).</summary>
public static class ReservationHoldCodes
{
    public const string DebitWindow = "DEBIT_WINDOW";
    public const string BalanceUnavailable = "BALANCE_UNAVAILABLE";
    public const string LoanOnHold = "LOAN_ON_HOLD";
    public const string NothingFits = "NOTHING_FITS";
    public const string NotVerified = "NOT_VERIFIED";
    public const string Currency = "CURRENCY";
    public const string NoSplit = "NO_SPLIT";
    public const string Race = "RACE";
}

public enum ReservationDecision
{
    /// <summary>All of it was reserved.</summary>
    Reserved,
    /// <summary>Part of it was reserved; the rest is excess attributed to this source.</summary>
    Partial,
    /// <summary>The same source was already registered: nothing new was reserved.</summary>
    Duplicate,
    /// <summary>Nothing reserved for now (pending, a hold, the debit window, nothing left owing, another currency).</summary>
    Held,
    /// <summary>Refused: wrong loan, wrong borrower, a loan that takes no repayments, or mixed repayment is off.</summary>
    Refused,
}

public sealed record ReservationOutcome(
    ReservationDecision Decision,
    RepaymentReservation? Reservation,
    ExcessValueCase? Excess,
    decimal ReservedAmount,
    decimal ExcessAmount,
    string Message,
    string? HoldCode = null)
{
    public bool Accepted => Decision is ReservationDecision.Reserved or ReservationDecision.Partial or ReservationDecision.Duplicate;

    public static ReservationOutcome No(ReservationDecision decision, string message, string? holdCode = null) =>
        new(decision, null, null, 0, 0, message, holdCode);
}

/// <summary>Who may do what with mixed repayments (CRMS-LR-011 §14). An administrator role gives nothing here.</summary>
public static class MixedRepaymentPermissions
{
    public static readonly string[] View =
    [
        Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.InternalControlMaker, Roles.InternalControlChecker,
        Roles.GMFinance, Roles.RiskManager, Roles.Auditor, Roles.DisbursementOfficer,
    ];

    /// <summary>Propose what to do with an excess, or request a refund. The approval matrix then decides who approves.</summary>
    public static readonly string[] Request =
        [Roles.DisbursementOfficer, Roles.FinancialControlMaker, Roles.InternalControlMaker, Roles.GMFinance];

    /// <summary>Carry out an approved treatment (send the refund through the orchestrator).</summary>
    public static readonly string[] Execute =
        [Roles.FinancialControlMaker, Roles.FinancialControlChecker, Roles.GMFinance, Roles.DisbursementOfficer];

    public static bool Has(IEnumerable<string> roles, string[] allowed) => roles.Any(r => allowed.Contains(r, StringComparer.Ordinal));
}

/// <summary>
/// The RH-SHF nightly debit window (CRMS-LR-011 Dec 4): core banking's standing-instruction debit is all-or-nothing and
/// runs at night; on or after an instalment's due date it may be collecting it, so a grain offset then could pay the same
/// instalment twice. Lagos keeps UTC+1 all year.
/// </summary>
public static class RepaymentWindow
{
    public static readonly TimeSpan Lagos = TimeSpan.FromHours(1);

    /// <summary>Whether <paramref name="nowUtc"/> falls inside "HH:mm-HH:mm" Lagos time; the window may cross midnight.
    /// Text that does not read as a window counts as all day, the safe side.</summary>
    public static bool InWindow(DateTime nowUtc, string? hours)
    {
        var parts = (hours ?? "").Split('-', StringSplitOptions.TrimEntries);
        if (parts.Length != 2
            || !TimeOnly.TryParseExact(parts[0], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            || !TimeOnly.TryParseExact(parts[1], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
            return true;
        var local = TimeOnly.FromDateTime(nowUtc + Lagos);
        return from <= to ? local >= from && local < to : local >= from || local < to;
    }

    /// <summary>An instalment due today or earlier (Lagos) is still unpaid: the nightly debit may be collecting it.</summary>
    public static bool InstalmentDue(FineractLoanWithTransactions loan, DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(nowUtc + Lagos);
        return loan.Loan.Summary.TotalOverdue > 0
               || loan.Loan.RepaymentSchedule.Any(p => !p.Complete && p.TotalOutstanding > 0 && DateOnly.FromDateTime(p.DueDate) <= today);
    }

    /// <summary>What is due today or earlier and unpaid: the cap when the policy is DueAndOverdue.</summary>
    public static decimal DueAndOverdue(FineractLoanWithTransactions loan, DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(nowUtc + Lagos);
        return loan.Loan.RepaymentSchedule.Where(p => !p.Complete && DateOnly.FromDateTime(p.DueDate) <= today).Sum(p => p.TotalOutstanding);
    }
}

/// <summary>The priority rules (M3), as the ReservationPriority setting names them.</summary>
public static class ReservationPriorityRules
{
    public const string FirstToReserve = "FirstToReserve";
    public const string GrainFirst = "GrainFirst";
    public const string CashFirst = "CashFirst";

    /// <summary>
    /// The order sources that arrive together are reserved in. First to reserve wins favours neither channel: the earlier
    /// arrival first, then the source key, so the same set always comes out the same way. Grain first and cash first put
    /// their channel ahead and keep arrival order within it.
    /// </summary>
    public static IReadOnlyList<ReservationRequest> Order(IEnumerable<ReservationRequest> requests, string rule, DateTime now)
    {
        var list = requests.ToList();
        int ChannelRank(ReservationRequest r) => rule switch
        {
            GrainFirst => r.Channel == ReservationChannel.Grain ? 0 : 1,
            CashFirst => r.Channel == ReservationChannel.Cash ? 0 : 1,
            _ => 0,
        };
        return list.OrderBy(ChannelRank).ThenBy(r => r.ArrivedAt ?? now).ThenBy(r => r.SourceKey, StringComparer.Ordinal).ToList();
    }
}
