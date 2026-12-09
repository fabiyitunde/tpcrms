using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing;

/// <summary>One difference found between the CRMS's record and core banking's.</summary>
/// <param name="SubjectKey">The one thing the finding is about, when its type holds one exception per
/// thing rather than one per facility (a debit's history key). Null for facility-wide findings.</param>
public sealed record ServicingFinding(
    ServicingExceptionType Type,
    ServicingExceptionSeverity Severity,
    string Expected,
    string Actual,
    string Detail,
    string? SubjectKey = null);

/// <summary>
/// The comparisons a reconciliation makes for one facility (CRMS-LR-005 SL-R09, SL-INV, SL-X5; LR-006
/// L6-RECDET). Expected is the CRMS's side, actual core banking's. Each finding is held as an exception;
/// none changes either record.
/// </summary>
public static class ServicingReconciliationRules
{
    // Core banking status codes (LoanStatus): 100 submitted, 200 approved, 300 active, 600 closed with
    // obligations met, 700 overpaid.
    public const int CbsActive = 300;
    public const int CbsClosed = 600;
    public const int CbsOverpaid = 700;

    /// <summary>Types worked out afresh on every read: when a later read no longer finds one, its open
    /// exception is marked cleared. The others are about history and wait for a person.</summary>
    public static bool ClearsItself(ServicingExceptionType type) =>
        type is not (ServicingExceptionType.TransactionMissingFromCoreBanking or ServicingExceptionType.ReversalWithdrawn
            // A debit is read from the standing-instruction history once, from the last day read on: a
            // later read not seeing it again says nothing about whether it was put right.
            or ServicingExceptionType.DebitWithoutLoanPosting
            // A held schedule stays held when the next read finds it again unchanged; only two people adopting
            // it, or resolving the exception, closes it.
            or ServicingExceptionType.ScheduleChangedOutsideCrms or ServicingExceptionType.ScheduleInvariantFailed
            or ServicingExceptionType.ScheduleProductMismatch
            // The booking checked against its case (FacilityBookingCheck) is not looked at by the read-back, so
            // a read not finding it again proves nothing either.
            or ServicingExceptionType.FacilityBorrowerMismatch or ServicingExceptionType.FacilityProgrammeMismatch
            or ServicingExceptionType.FacilitySeasonMismatch or ServicingExceptionType.FacilityEopMismatch
            or ServicingExceptionType.FacilityAmountMismatch or ServicingExceptionType.FacilityOfferVersionMismatch)
        // The posting checks (CRMS-LR-013) are the posting orchestrator's and its GL check's, not the read-back's: they clear
        // only when that check finds the posting right, or a person resolves them.
        && !IsPostingCheck(type)
        // The mixed-repayment checks (CRMS-LR-011 MX-H) are the coordination's: the read-back never looks at reservations,
        // so its not finding one again proves nothing. They clear when the coordination finds the condition cured, or a
        // person resolves them.
        && !IsMixedRepaymentCheck(type)
        // A GMP allocation's differences (CRMS-LR-007) are found by the grain intake and its worker, never by the read-back:
        // a read not finding one again proves nothing. The grain offset service clears them itself, or a person resolves them.
        && !ServicingExceptionScopes.QuantityScoped(type)
        // The warehouse receipt and valuation checks (CRMS-LR-008) are about grain, not the loan read back.
        && !IsCommodityCheck(type)
        // The cash checks (CRMS-LR-010) are the collection-account reconciliation's: they clear only when it finds the receipt right.
        && !IsCashCheck(type)
        // The correction register's own exceptions (CRMS-LR-014: a suspected duplicate, one a person raised) are never re-detected by the
        // read-back: they close only through the register's two-person resolution with evidence.
        && !IsCorrectionCheck(type)
        // The historical onboarding checks (CRMS-LR-015) are the reconstruction's: the nightly read never looks for them.
        && !IsHistoricalCheck(type)
        // The canonical identity check (CRMS-LR-018) is the borrower linker's: the nightly read never looks at borrower links.
        && !IsIdentityCheck(type)
        // The programme adapters' checks (CRMS-LR-019 A19-EXC) are the adapters' intake, mapping and reconciliation: never re-detected
        // by the nightly read, so a read not finding one proves nothing.
        && !IsProgrammeCheck(type);

    public static bool IsIdentityCheck(ServicingExceptionType type) =>
        type is ServicingExceptionType.BorrowerIdentityConflict or ServicingExceptionType.BorrowerTypeDiffers;

    public static bool IsProgrammeCheck(ServicingExceptionType type) =>
        type.ToString().StartsWith("Programme", StringComparison.Ordinal);

    public static bool IsCorrectionCheck(ServicingExceptionType type) =>
        type.ToString().StartsWith("Correction", StringComparison.Ordinal);

    public static bool IsHistoricalCheck(ServicingExceptionType type) =>
        type.ToString().StartsWith("Historical", StringComparison.Ordinal);

    /// <summary>
    /// A reminder about a historical facility's certified opening (CRMS-LR-015): a late arrival, a later reversal of an item
    /// in it, or a changed snapshot. None is a disagreement between the CRMS's record of the loan and core banking's, so none
    /// makes the loan's reconciliation status a mismatch or holds its money; each waits in the register for a person.
    /// </summary>
    public static bool IsHistoricalReminder(ServicingExceptionType type) =>
        type is ServicingExceptionType.HistoricalLateArrival or ServicingExceptionType.HistoricalReversalMismatch
            or ServicingExceptionType.HistoricalSnapshotChanged;

    public static bool IsCashCheck(ServicingExceptionType type) =>
        type.ToString().StartsWith("Cash", StringComparison.Ordinal);

    public static bool IsPostingCheck(ServicingExceptionType type) =>
        type.ToString().StartsWith("Posting", StringComparison.Ordinal);

    /// <summary>
    /// Whether an open exception of this type holds the loan's money (the approval gate's reconciliation hold, MC-024, and
    /// new repayment reservations). Every difference between the CRMS's record and core banking's does. A reservation left
    /// unposted past its alert time (MixedReservationStale) does not: it is the CRMS's own reminder, nothing disagrees with
    /// core banking, and holding on it would hold the very posting (or release) that cures it. It stays in the register,
    /// and the open reservation still holds settlement.
    /// <para>
    /// A bank credit not yet on the loan past its grace days (CashBankCreditNotPosted) does not hold either, for the same
    /// reason: core banking holds nothing the CRMS disagrees with, the money is simply not posted yet, and what cures it is
    /// that receipt's own reservation, approval and FT-002 posting. Holding on it would hold the cure, and every other
    /// posting on the loan with it. It stays in the register and clears when the receipt reconciles.
    /// </para>
    /// </summary>
    public static bool HoldsMoney(ServicingExceptionType type) =>
        type is not (ServicingExceptionType.MixedReservationStale or ServicingExceptionType.CashBankCreditNotPosted
            // A late arrival or a later reversal of an item in a certified opening balance (CRMS-LR-015) is about history: the
            // transaction itself is core banking's and is processed once as a new event (DOD-12). Holding new repayments on
            // it would hold what keeps the loan current. A changed snapshot is cured by reconstructing and certifying again,
            // which the onboarding checks itself; it never holds the loan's other money.
            or ServicingExceptionType.HistoricalLateArrival or ServicingExceptionType.HistoricalReversalMismatch
            or ServicingExceptionType.HistoricalSnapshotChanged
            // The same borrower and client booked as another kind of legal borrower: a label for a person to settle, no one else's money
            // (CRMS-LR-018). A participant tied to a second client, or a client to a second participant, does hold (BorrowerIdentityConflict).
            or ServicingExceptionType.BorrowerTypeDiffers);

    public static bool IsMixedRepaymentCheck(ServicingExceptionType type) =>
        type is ServicingExceptionType.MixedReservationStale or ServicingExceptionType.MixedReservationMismatch
            or ServicingExceptionType.MixedReservationOverCap;

    public static bool IsCommodityCheck(ServicingExceptionType type) =>
        type.ToString() is var n && (n.StartsWith("Receipt", StringComparison.Ordinal) || n.StartsWith("Commodity", StringComparison.Ordinal)
                                     || n.StartsWith("Exchange", StringComparison.Ordinal));

    /// <param name="successfulDebits">The nightly debits core banking's standing-instruction history
    /// shows as taken for this loan in the days just read (CRMS-LR-010 CS-RECON3); none when the history
    /// was not read.</param>
    public static List<ServicingFinding> Compare(
        CreditFacility facility, FineractLoanWithTransactions read, IReadOnlyList<LoanFinancialEvent> events, LoanEventLedgerChanges ledger,
        IReadOnlyList<FineractStandingInstructionRun>? successfulDebits = null)
    {
        var findings = new List<ServicingFinding>();
        var loan = read.Loan;
        var s = loan.Summary;

        // A loan core banking held before the CRMS (linked, CRMS-LR-003 FR-016 / LR-015) keeps the externalId it was booked
        // under there; only a loan the CRMS booked carries the facility's reference.
        if (facility.BookedThroughCrms && !string.IsNullOrWhiteSpace(read.ExternalId)
            && !string.Equals(read.ExternalId.Trim(), facility.FacilityReference, StringComparison.OrdinalIgnoreCase))
            findings.Add(new(ServicingExceptionType.LoanReferenceMismatch, ServicingExceptionSeverity.High,
                facility.FacilityReference, read.ExternalId,
                $"Core banking loan {loan.Id} carries a different reference from the facility it is recorded against."));

        if (facility.BookedPrincipal is { } booked && loan.Principal > 0 && booked != loan.Principal)
            findings.Add(new(ServicingExceptionType.BookedPrincipalMismatch, ServicingExceptionSeverity.Medium,
                Money(booked), Money(loan.Principal), "The principal the CRMS recorded at booking differs from the loan's principal in core banking."));

        // Without a summary core banking has not said what it disbursed: that figure is unknown, not zero,
        // so the CRMS's drawn principal is not compared with anything. The status comparison below still
        // catches a loan the CRMS records as disbursed that core banking has not disbursed.
        if (loan.SummaryReported)
        {
            var disbursedInCbs = s.PrincipalDisbursed;
            if (facility.DrawnPrincipal is { } drawn && drawn != disbursedInCbs)
                findings.Add(new(ServicingExceptionType.DrawnPrincipalMismatch, ServicingExceptionSeverity.High,
                    Money(drawn), Money(disbursedInCbs), "The principal the CRMS recorded as drawn differs from what core banking disbursed."));
            else if (facility.DrawnPrincipal is null && disbursedInCbs > 0)
                findings.Add(new(ServicingExceptionType.DrawnPrincipalMismatch, ServicingExceptionSeverity.High,
                    "nothing drawn", Money(disbursedInCbs), "Core banking has disbursed a loan the CRMS records as not drawn."));
        }

        var statusFinding = CompareStatus(facility, loan.StatusCode, loan.Status);
        if (statusFinding is not null)
            findings.Add(statusFinding);

        if (loan.SummaryReported)
        {
            var paid = PaidByComponent(events);
            Component(findings, ServicingExceptionType.PrincipalRepaidMismatch, "principal repaid", paid.Principal, s.PrincipalPaid);
            Component(findings, ServicingExceptionType.InterestRepaidMismatch, "interest repaid", paid.Interest, s.InterestPaid);
            Component(findings, ServicingExceptionType.FeesRepaidMismatch, "fees repaid", paid.Fees, s.FeeChargesPaid);
            Component(findings, ServicingExceptionType.PenaltiesRepaidMismatch, "penalties repaid", paid.Penalties, s.PenaltyChargesPaid);

            // SL-INV: outstanding principal = confirmed drawn - net principal repaid or written off.
            var outstanding = OutstandingPrincipal(events);
            if (outstanding != s.PrincipalOutstanding)
                findings.Add(new(ServicingExceptionType.OutstandingPrincipalMismatch, ServicingExceptionSeverity.High,
                    Money(outstanding), Money(s.PrincipalOutstanding),
                    "Principal drawn less principal repaid, from the transactions the CRMS holds, differs from core banking's outstanding principal."));
        }

        if (read.TotalOverpaid > 0 || loan.StatusCode == CbsOverpaid)
            findings.Add(new(ServicingExceptionType.LoanOverpaid, ServicingExceptionSeverity.Medium,
                Money(0), Money(read.TotalOverpaid),
                "Core banking holds more than the loan owed. It may be the overdue sweep and the nightly debit both collecting; a refund needs two people."));

        foreach (var id in ledger.MissingFromCoreBanking)
            findings.Add(new(ServicingExceptionType.TransactionMissingFromCoreBanking, ServicingExceptionSeverity.High,
                $"transaction {id}", "not listed",
                $"Core banking no longer lists transaction {id}, which the CRMS recorded. Nothing was removed from the CRMS's record."));
        foreach (var id in ledger.ReversalWithdrawn)
            findings.Add(new(ServicingExceptionType.ReversalWithdrawn, ServicingExceptionSeverity.High,
                $"transaction {id} reversed", "not reversed",
                $"Core banking shows transaction {id} as live, but the CRMS recorded it as reversed. The reversal was kept."));

        if (successfulDebits is { Count: > 0 })
            findings.AddRange(DebitsWithoutLoanPosting(successfulDebits, events));

        return findings;
    }

    /// <summary>
    /// The three-way check, read side (CRMS-LR-010 CS-RECON3): each nightly debit core banking reports as
    /// taken from the borrower's account must have a live loan repayment in core banking for the same
    /// day and amount. Each repayment answers for one debit only. A debit with none is a finding: the
    /// money left the account but did not reach the loan. Each finding carries the debit's history key,
    /// so every unmatched debit is its own exception.
    /// </summary>
    public static List<ServicingFinding> DebitsWithoutLoanPosting(
        IEnumerable<FineractStandingInstructionRun> successfulDebits, IEnumerable<LoanFinancialEvent> events)
    {
        var unmatched = events
            .Where(e => e.Revision == 0 && !e.IsReversed && FineractLoanTransaction.IsPaymentType(e.CbsTypeId))
            .ToList();
        var findings = new List<ServicingFinding>();
        foreach (var run in successfulDebits.Where(r => r.Succeeded && r.ExecutionDate is not null)
                     .OrderBy(r => r.ExecutionDate).ThenBy(r => r.StandingInstructionId))
        {
            var match = unmatched.FirstOrDefault(e => e.ValueDate == run.ExecutionDate && e.Amount == run.Amount);
            if (match is not null)
            {
                unmatched.Remove(match);
                continue;
            }
            findings.Add(new(ServicingExceptionType.DebitWithoutLoanPosting, ServicingExceptionSeverity.High,
                $"loan repayment of {Money(run.Amount)} on {run.ExecutionDate:yyyy-MM-dd}", "no loan repayment",
                $"Standing instruction {run.StandingInstructionId} debited {Money(run.Amount)} from account {Last4(run.FromAccountNo)} " +
                $"on {run.ExecutionDate:dd MMM yyyy}, but core banking holds no live loan repayment for that day and amount.",
                run.HistoryKey));
        }
        return findings;
    }

    private static string Last4(string? account) =>
        string.IsNullOrWhiteSpace(account) ? "(not given)" : CreditFacility.Mask(account)!;

    public static ServicingFinding? CompareStatus(CreditFacility facility, int cbsStatusCode, string cbsStatus)
    {
        var notDisbursed = cbsStatusCode is > 0 and < CbsActive;
        var disbursed = cbsStatusCode >= CbsActive;
        return facility.Status switch
        {
            CreditFacilityStatus.Active or CreditFacilityStatus.Overpaid when notDisbursed => new(
                ServicingExceptionType.FacilityStatusMismatch, ServicingExceptionSeverity.High, facility.Status.ToString(), cbsStatus,
                "The CRMS records the loan as disbursed; core banking has not disbursed it."),
            CreditFacilityStatus.Booked or CreditFacilityStatus.BookingPending or CreditFacilityStatus.PendingReconciliation when disbursed => new(
                ServicingExceptionType.FacilityStatusMismatch, ServicingExceptionSeverity.Medium, facility.Status.ToString(), cbsStatus,
                "Core banking has disbursed a loan the CRMS has not recorded as disbursed. The booking needs to be resumed to record it."),
            _ => null,
        };
    }

    /// <summary>What the mirror says was paid toward each part of the loan, reversals and replays included.</summary>
    public static LoanFinancialEventSplit PaidByComponent(IEnumerable<LoanFinancialEvent> events) =>
        LoanEventLedger.Net(events.Where(e => FineractLoanTransaction.IsPaymentType(e.CbsTypeId)));

    /// <summary>Drawn principal less principal repaid or written off, from the mirror alone.</summary>
    public static decimal OutstandingPrincipal(IEnumerable<LoanFinancialEvent> events)
    {
        var list = events.ToList();
        var drawn = list.Where(e => e.CbsTypeId == FineractLoanTransaction.Disbursement).Sum(e => e.Amount);
        var reduced = list.Where(e => e.CbsTypeId != FineractLoanTransaction.Disbursement).Sum(e => e.PrincipalPortion);
        return drawn - reduced;
    }

    /// <summary>Repayments received and not reversed, from the mirror: core banking's posted repayments.</summary>
    public static decimal ConfirmedRepayments(IEnumerable<LoanFinancialEvent> events) =>
        events.Where(e => FineractLoanTransaction.IsPaymentType(e.CbsTypeId)).Sum(e => e.Amount);

    private static void Component(List<ServicingFinding> findings, ServicingExceptionType type, string what, decimal crms, decimal cbs)
    {
        if (crms != cbs)
            findings.Add(new(type, ServicingExceptionSeverity.Medium, Money(crms), Money(cbs),
                $"The {what}, added up from the transactions the CRMS holds, differs from core banking's figure."));
    }

    public static string Money(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);
}

/// <summary>
/// Builds a balance snapshot's figures from core banking's answer (CRMS-LR-005 SL-BAL, LR-006 L6-BAL).
/// Every figure is core banking's own, except the confirmed repayments total, which adds up the
/// repayments core banking posted. A loan core banking has not disbursed truly owes nothing; a
/// disbursed loan whose summary is missing has no figures at all, never zeros.
/// </summary>
public static class BalanceProjectionBuilder
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static LoanBalanceFigures Build(FineractLoanWithTransactions read, string facilityCurrency, IReadOnlyList<LoanFinancialEvent> events)
    {
        var loan = read.Loan;
        var s = loan.Summary;
        var today = CreditFacility.BankDate(read.ReadAtUtc);
        var periods = loan.RepaymentSchedule.OrderBy(p => p.Period).ToList();
        var (scheduleJson, scheduleHash) = Schedule(periods);
        var next = periods.FirstOrDefault(p => !p.Complete && p.TotalOutstanding > 0);
        var currency = read.CurrencyCode ?? facilityCurrency;

        if (!loan.SummaryReported)
        {
            // Not disbursed: nothing drawn and nothing owed (SL-T01). Disbursed without a summary: unknown.
            decimal? zero = loan.StatusCode is > 0 and < ServicingReconciliationRules.CbsActive ? 0m : null;
            return new LoanBalanceFigures(currency, loan.Id, loan.StatusCode, loan.Status, R(loan.ApprovedPrincipal), zero, zero,
                zero, zero, zero, zero, zero, zero, zero is null ? null : 0, loan.InArrears, R(read.TotalOverpaid), zero,
                Day(next?.DueDate), R(next?.TotalOutstanding), Day(loan.MaturityDate), scheduleJson, scheduleHash);
        }

        var dueNow = periods.Where(p => DateOnly.FromDateTime(p.DueDate) <= today).Sum(p => p.TotalOutstanding);
        return new LoanBalanceFigures(
            Currency: currency,
            CbsLoanId: loan.Id,
            CbsStatusCode: loan.StatusCode,
            CbsStatus: loan.Status,
            ApprovedPrincipal: R(loan.ApprovedPrincipal),
            DrawnPrincipal: R(s.PrincipalDisbursed),
            OutstandingPrincipal: R(s.PrincipalOutstanding),
            OutstandingInterest: R(s.InterestOutstanding),
            OutstandingFees: R(s.FeeChargesOutstanding),
            OutstandingPenalties: R(s.PenaltyChargesOutstanding),
            TotalOutstanding: R(s.TotalOutstanding),
            DueNow: R(dueNow),
            Overdue: R(s.TotalOverdue),
            DaysInArrears: s.DaysOverdue(today.ToDateTime(TimeOnly.MinValue)),
            InArrears: loan.InArrears,
            OverpaidCredit: R(read.TotalOverpaid),
            ConfirmedRepaymentsTotal: R(ServicingReconciliationRules.ConfirmedRepayments(events)),
            NextDueDate: Day(next?.DueDate),
            NextDueAmount: R(next?.TotalOutstanding),
            MaturityDate: Day(loan.MaturityDate),
            ScheduleJson: scheduleJson,
            ScheduleHash: scheduleHash,
            AccruedUnpostedInterest: AccruedUnposted(events, periods, today),
            PostedUnpaidInterest: R(periods.Where(p => DateOnly.FromDateTime(p.DueDate) <= today).Sum(p => p.InterestOutstanding)),
            ReversedRepaymentsTotal: R(ReversedRepayments(events)),
            ScheduleTermsJson: Terms(loan, periods));
    }

    /// <summary>The terms core banking built the schedule on (CRMS-LR-006 section 6), as JSON; null without a schedule.</summary>
    public static string? Terms(FineractLoanDetail loan, IReadOnlyList<FineractSchedulePeriod> periods)
    {
        if (periods.Count == 0)
            return null;
        var terms = new ServicingScheduleTerms(
            PrincipalBasis: R(periods.Sum(p => p.PrincipalDue)),
            InterestMethod: loan.InterestMethod,
            AmortizationMethod: loan.AmortizationMethod,
            AnnualInterestRate: loan.InterestRate,
            RepaymentFrequency: loan.RepaymentFrequency,
            RepaymentEvery: loan.RepaymentEvery,
            Instalments: periods.Count,
            GraceOnPrincipalPeriods: loan.GraceOnPrincipalPeriods,
            GraceOnInterestPeriods: loan.GraceOnInterestPeriods,
            FirstDueDate: Day(periods[0].DueDate),
            MaturityDate: Day(loan.MaturityDate) ?? Day(periods[^1].DueDate));
        return JsonSerializer.Serialize(terms, Json);
    }

    public static ServicingScheduleTerms? ReadTerms(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<ServicingScheduleTerms>(json, Json);

    /// <summary>
    /// Interest core banking has accrued beyond what has fallen due (CRMS-LR-005 SL-BAL, SL-T04): its accrual
    /// transactions, net of any it reversed, less the interest on instalments already due. Core banking's
    /// periodic accrual recognises each period's interest day by day, so the difference is what the current
    /// period has earned and not yet charged. Null when core banking has posted no accrual for the loan:
    /// the product accounts for interest only when due, and the CRMS does not work an accrual out itself.
    /// </summary>
    public static decimal? AccruedUnposted(IEnumerable<LoanFinancialEvent> events, IReadOnlyList<FineractSchedulePeriod> periods, DateOnly today)
    {
        var accruals = events.Where(e => e.CbsTypeId is FineractLoanTransaction.Accrual or FineractLoanTransaction.IncomePosting).ToList();
        if (accruals.Count == 0)
            return null;
        var accrued = accruals.Sum(e => e.InterestPortion);
        var dueSoFar = periods.Where(p => DateOnly.FromDateTime(p.DueDate) <= today).Sum(p => p.InterestDue);
        return R(Math.Max(0m, accrued - dueSoFar));
    }

    /// <summary>Repayments core banking has reversed, at the amounts they were first posted.</summary>
    public static decimal ReversedRepayments(IEnumerable<LoanFinancialEvent> events) =>
        events.Where(e => e.Revision == 0 && e.IsReversed && FineractLoanTransaction.IsPaymentType(e.CbsTypeId)).Sum(e => e.Amount);

    /// <summary>The schedule with what is paid so far, and a hash of its terms only (dates and amounts
    /// due), so paying an instalment is not a new schedule version but changing one is.</summary>
    public static (string? Json, string? Hash) Schedule(IReadOnlyList<FineractSchedulePeriod> periods)
    {
        if (periods.Count == 0)
            return (null, null);
        var rows = periods.Select(p => new ServicingScheduleRow(
            p.Period, DateOnly.FromDateTime(p.FromDate), DateOnly.FromDateTime(p.DueDate), R(p.PrincipalDue), R(p.InterestDue),
            R(p.FeeChargesDue), R(p.PenaltyChargesDue), R(p.TotalDue), R(p.TotalPaid), R(p.TotalOutstanding), p.Complete)).ToList();
        var terms = string.Join("|", rows.Select(r => string.Join(",",
            r.Period.ToString(CultureInfo.InvariantCulture), r.FromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            r.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), r.PrincipalDue.ToString("0.00", CultureInfo.InvariantCulture),
            r.InterestDue.ToString("0.00", CultureInfo.InvariantCulture), r.FeesDue.ToString("0.00", CultureInfo.InvariantCulture),
            r.PenaltiesDue.ToString("0.00", CultureInfo.InvariantCulture))));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(terms))).ToLowerInvariant();
        return (JsonSerializer.Serialize(rows, Json), hash);
    }

    public static IReadOnlyList<ServicingScheduleRow> ReadSchedule(string? json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<ServicingScheduleRow>>(json, Json) ?? [];

    private static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.ToEven);
    private static decimal? R(decimal? v) => v is { } d ? R(d) : null;
    private static DateOnly? Day(DateTime? d) => d is { } v && v != DateTime.MinValue ? DateOnly.FromDateTime(v) : null;
}

/// <summary>
/// The terms core banking built a schedule on (CRMS-LR-006 section 6): what principal it amortises, the interest
/// method and annual rate, how often and how many instalments, and any grace. Taken from core banking's loan as
/// read; the CRMS works none of it out. A term core banking left out is null.
/// </summary>
public sealed record ServicingScheduleTerms(
    decimal PrincipalBasis,
    string? InterestMethod,
    string? AmortizationMethod,
    decimal? AnnualInterestRate,
    string? RepaymentFrequency,
    int? RepaymentEvery,
    int Instalments,
    int? GraceOnPrincipalPeriods,
    int? GraceOnInterestPeriods,
    DateOnly? FirstDueDate,
    DateOnly? MaturityDate);

/// <summary>One instalment as core banking scheduled it, with what is paid so far.</summary>
public sealed record ServicingScheduleRow(
    int Period,
    DateOnly FromDate,
    DateOnly DueDate,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal FeesDue,
    decimal PenaltiesDue,
    decimal TotalDue,
    decimal TotalPaid,
    decimal TotalOutstanding,
    bool Complete);
