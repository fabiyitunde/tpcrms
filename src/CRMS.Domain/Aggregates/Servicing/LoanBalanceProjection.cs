using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// The balance figures core banking gave for a facility at one read (CRMS-LR-005 SL-BAL, LR-006 L6-BAL),
/// with whether the CRMS's own record agreed. Every figure is core banking's; the CRMS keeps no
/// balance of its own.
/// <para>
/// Versioned: a read whose figures, schedule or reconciliation status differ from the facility's
/// latest snapshot adds a new version; a read that finds the same just moves the latest one's
/// <see cref="AsOf"/> on. Earlier versions are never edited, so the schedule a FAC was shown last
/// month can still be produced.
/// </para>
/// <para>
/// When core banking cannot be read the snapshot is <see cref="ServicingReconciliationStatus.Unavailable"/>
/// and every figure is null. Nothing ever writes a zero in place of a figure it does not have.
/// </para>
/// </summary>
public class LoanBalanceProjection : AggregateRoot
{
    public Guid FacilityId { get; private set; }
    public int ProjectionVersion { get; private set; }
    /// <summary>When core banking last confirmed these figures.</summary>
    public DateTime AsOf { get; private set; }
    public ServicingReconciliationStatus ReconciliationStatus { get; private set; }
    public int OpenExceptionCount { get; private set; }
    public string? UnavailableReason { get; private set; }
    /// <summary>The highest core banking transaction id the CRMS had read when this was taken.</summary>
    public long? LastCbsTransactionId { get; private set; }
    public string? CorrelationId { get; private set; }

    public string Currency { get; private set; } = "NGN";
    public long? CbsLoanId { get; private set; }
    public int? CbsStatusCode { get; private set; }
    public string? CbsStatus { get; private set; }

    public decimal? ApprovedPrincipal { get; private set; }
    public decimal? DrawnPrincipal { get; private set; }
    public decimal? OutstandingPrincipal { get; private set; }
    public decimal? OutstandingInterest { get; private set; }
    public decimal? OutstandingFees { get; private set; }
    public decimal? OutstandingPenalties { get; private set; }
    public decimal? TotalOutstanding { get; private set; }
    /// <summary>Due on or before the as-of day and unpaid, overdue included.</summary>
    public decimal? DueNow { get; private set; }
    public decimal? Overdue { get; private set; }
    public int? DaysInArrears { get; private set; }
    public bool? InArrears { get; private set; }
    /// <summary>Paid beyond what is owed, held by core banking as a credit on the loan.</summary>
    public decimal? OverpaidCredit { get; private set; }
    /// <summary>Repayments core banking has posted and not reversed.</summary>
    public decimal? ConfirmedRepaymentsTotal { get; private set; }
    public DateOnly? NextDueDate { get; private set; }
    public decimal? NextDueAmount { get; private set; }
    public DateOnly? MaturityDate { get; private set; }

    /// <summary>Interest core banking has accrued (its accrual transactions) beyond what has fallen due: earned,
    /// not yet charged to an instalment. Null when core banking posts no accruals for the loan (a product
    /// on cash accounting), never zero in place of an unknown.</summary>
    public decimal? AccruedUnpostedInterest { get; private set; }
    /// <summary>Interest on instalments already due, not yet paid.</summary>
    public decimal? PostedUnpaidInterest { get; private set; }
    /// <summary>Repayments core banking has reversed, at the amounts they were posted.</summary>
    public decimal? ReversedRepaymentsTotal { get; private set; }
    /// <summary>The terms core banking built the schedule on (method, rate, frequency, tenor, grace), as JSON.</summary>
    public string? ScheduleTermsJson { get; private set; }

    /// <summary>The schedule as core banking held it, as JSON, and its SHA-256: a new hash is a new
    /// schedule version.</summary>
    public string? ScheduleJson { get; private set; }
    public string? ScheduleHash { get; private set; }

    private LoanBalanceProjection() { }

    public bool IsAvailable => ReconciliationStatus != ServicingReconciliationStatus.Unavailable;

    public static LoanBalanceProjection Available(Guid facilityId, int version, DateTime asOf, LoanBalanceFigures figures,
        ServicingReconciliationStatus status, int openExceptions, long? watermark, string? correlationId)
    {
        if (status == ServicingReconciliationStatus.Unavailable)
            throw new ArgumentException("Use Unavailable for a snapshot without figures.", nameof(status));
        return new LoanBalanceProjection
        {
            FacilityId = facilityId,
            ProjectionVersion = version,
            AsOf = asOf,
            ReconciliationStatus = status,
            OpenExceptionCount = openExceptions,
            LastCbsTransactionId = watermark,
            CorrelationId = correlationId,
            Currency = figures.Currency,
            CbsLoanId = figures.CbsLoanId,
            CbsStatusCode = figures.CbsStatusCode,
            CbsStatus = figures.CbsStatus,
            ApprovedPrincipal = figures.ApprovedPrincipal,
            DrawnPrincipal = figures.DrawnPrincipal,
            OutstandingPrincipal = figures.OutstandingPrincipal,
            OutstandingInterest = figures.OutstandingInterest,
            OutstandingFees = figures.OutstandingFees,
            OutstandingPenalties = figures.OutstandingPenalties,
            TotalOutstanding = figures.TotalOutstanding,
            DueNow = figures.DueNow,
            Overdue = figures.Overdue,
            DaysInArrears = figures.DaysInArrears,
            InArrears = figures.InArrears,
            OverpaidCredit = figures.OverpaidCredit,
            ConfirmedRepaymentsTotal = figures.ConfirmedRepaymentsTotal,
            NextDueDate = figures.NextDueDate,
            NextDueAmount = figures.NextDueAmount,
            MaturityDate = figures.MaturityDate,
            AccruedUnpostedInterest = figures.AccruedUnpostedInterest,
            PostedUnpaidInterest = figures.PostedUnpaidInterest,
            ReversedRepaymentsTotal = figures.ReversedRepaymentsTotal,
            ScheduleTermsJson = figures.ScheduleTermsJson,
            ScheduleJson = figures.ScheduleJson,
            ScheduleHash = figures.ScheduleHash,
        };
    }

    /// <summary>Core banking could not be read: no figures at all, and the reason.</summary>
    public static LoanBalanceProjection Unavailable(Guid facilityId, int version, DateTime asOf, string reason,
        long? watermark, string? correlationId) => new()
    {
        FacilityId = facilityId,
        ProjectionVersion = version,
        AsOf = asOf,
        ReconciliationStatus = ServicingReconciliationStatus.Unavailable,
        UnavailableReason = reason.Length > 1000 ? reason[..1000] : reason,
        LastCbsTransactionId = watermark,
        CorrelationId = correlationId,
    };

    /// <summary>The figures this snapshot holds, or null when it has none.</summary>
    public LoanBalanceFigures? Figures => !IsAvailable ? null : new LoanBalanceFigures(
        Currency, CbsLoanId, CbsStatusCode, CbsStatus, ApprovedPrincipal, DrawnPrincipal, OutstandingPrincipal,
        OutstandingInterest, OutstandingFees, OutstandingPenalties, TotalOutstanding, DueNow, Overdue, DaysInArrears,
        InArrears, OverpaidCredit, ConfirmedRepaymentsTotal, NextDueDate, NextDueAmount, MaturityDate, ScheduleJson, ScheduleHash,
        AccruedUnpostedInterest, PostedUnpaidInterest, ReversedRepaymentsTotal, ScheduleTermsJson);

    /// <summary>
    /// Whether a new read says the same as this snapshot. Same means the same figures, schedule,
    /// reconciliation status and open-exception count; the read time and watermark do not count.
    /// </summary>
    public bool SameAs(LoanBalanceFigures? figures, ServicingReconciliationStatus status, int openExceptions) =>
        ReconciliationStatus == status
        && (status == ServicingReconciliationStatus.Unavailable || (OpenExceptionCount == openExceptions && Figures == figures));

    /// <summary>A read found nothing new: the figures still stand as of <paramref name="asOf"/>.</summary>
    public void Reconfirm(DateTime asOf, long? watermark, string? correlationId, string? unavailableReason = null)
    {
        if (asOf > AsOf)
            AsOf = asOf;
        if (watermark is not null)
            LastCbsTransactionId = watermark;
        CorrelationId = correlationId;
        if (!IsAvailable && unavailableReason is not null)
            UnavailableReason = unavailableReason.Length > 1000 ? unavailableReason[..1000] : unavailableReason;
    }
}

/// <summary>A balance as core banking reported it. Equality is by value, which is what decides whether a
/// read is a new projection version.</summary>
public sealed record LoanBalanceFigures(
    string Currency,
    long? CbsLoanId,
    int? CbsStatusCode,
    string? CbsStatus,
    decimal? ApprovedPrincipal,
    decimal? DrawnPrincipal,
    decimal? OutstandingPrincipal,
    decimal? OutstandingInterest,
    decimal? OutstandingFees,
    decimal? OutstandingPenalties,
    decimal? TotalOutstanding,
    decimal? DueNow,
    decimal? Overdue,
    int? DaysInArrears,
    bool? InArrears,
    decimal? OverpaidCredit,
    decimal? ConfirmedRepaymentsTotal,
    DateOnly? NextDueDate,
    decimal? NextDueAmount,
    DateOnly? MaturityDate,
    string? ScheduleJson,
    string? ScheduleHash,
    decimal? AccruedUnpostedInterest = null,
    decimal? PostedUnpaidInterest = null,
    decimal? ReversedRepaymentsTotal = null,
    string? ScheduleTermsJson = null);
