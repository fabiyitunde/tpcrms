using CRMS.Application.CustomerCheck;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.CreditBureau;

/// <summary>
/// Reads one bureau's section of a consolidated SmartComply report in the shape of the older
/// per-bureau records, so the partner API's mapping, its stored-report reuse and the Diagnostics
/// probe keep working unchanged while the client underneath moves to one call per check. Totals
/// come from the bureau's own figures; where the bureau gave none, they are derived from its loan
/// rows, adding only naira amounts so a foreign-currency loan never inflates a naira total.
/// </summary>
public static class ConsolidatedReportAdapter
{
    /// <summary>The bureau whose figures lead: the first in <see cref="BureauReport.HeadlineOrder"/>
    /// that answered with a file. With <paramref name="preferScored"/>, the first that also gave a
    /// score, falling back to the first with a file. Null when no bureau answered.</summary>
    public static SmartComplyBureauSection? Headline(SmartComplyConsolidatedCreditReport report, bool preferScored = false)
    {
        var answered = BureauReport.HeadlineOrder
            .Select(report.Section)
            .Where(s => s is { Status: SmartComplyBureauStatus.Ok })
            .Select(s => s!)
            .Concat(report.Answered.Where(s => !BureauReport.HeadlineOrder.Contains(s.Bureau)))
            .ToList();
        if (preferScored && answered.FirstOrDefault(s => s.Score is { Value: > 0 }) is { } scored)
            return scored;
        return answered.FirstOrDefault();
    }

    /// <summary>The partner API's name for a bureau, or null for one it does not know.</summary>
    public static string? PartnerBureauName(CreditBureauProvider bureau) => bureau switch
    {
        CreditBureauProvider.CRC => Bureaus.Crc,
        CreditBureauProvider.FirstCentral => Bureaus.FirstCentral,
        CreditBureauProvider.CreditRegistry => Bureaus.CreditRegistry,
        _ => null
    };

    public static SmartComplyIndividualCreditReport ToIndividual(SmartComplyConsolidatedCreditReport report, SmartComplyBureauSection section)
    {
        var subject = report.Subject;
        return new SmartComplyIndividualCreditReport(
            Id: report.ReportId,
            Bvn: subject.Bvn,
            Name: subject.Name,
            Phone: subject.Phone,
            Gender: subject.Gender,
            DateOfBirth: subject.DateOfBirth?.ToString("yyyy-MM-dd"),
            Address: subject.Address,
            Email: subject.Email,
            Summary: Summary(report, section),
            Creditors: section.Creditors.Select(c => new SmartComplyCreditor(c.SubscriberId, c.Name, c.Phone, c.Address)).ToList(),
            CreditEnquiries: section.Enquiries.Select(e => new SmartComplyCreditEnquiry(e.Lender, e.Reason, Day(e.EnquiryDate), e.ContactPhone)).ToList(),
            LoanPerformance: Performance(section),
            LoanHistory: History(section),
            SearchedDate: report.SearchedAt ?? report.RetrievedAt);
    }

    public static SmartComplyBusinessCreditReport ToBusiness(SmartComplyConsolidatedCreditReport report, SmartComplyBureauSection section)
    {
        var subject = report.Subject;
        var t = section.Totals;
        var loans = section.Loans;
        return new SmartComplyBusinessCreditReport(
            Id: report.ReportId,
            BusinessRegNo: subject.RegistrationNumber,
            Name: subject.Name,
            Phone: subject.Phone,
            DateOfRegistration: subject.RegistrationDate?.ToString("yyyy-MM-dd"),
            Address: subject.Address,
            Website: subject.Website,
            TaxIdentificationNumber: subject.TaxId,
            NoOfDirectors: section.Directors.Count,
            Industry: subject.Industry,
            BusinessType: subject.BusinessType,
            Email: subject.Email,
            Summary: new SmartComplyBusinessCreditSummary(
                TotalNoOfLoans: t?.Loans ?? loans.Count,
                TotalNoOfActiveLoans: t?.ActiveLoans ?? loans.Count(IsOpen),
                TotalNoOfClosedLoans: t?.ClosedLoans ?? loans.Count(l => !IsOpen(l)),
                TotalNoOfInstitutions: t?.Institutions ?? loans.Select(l => l.Lender).Where(l => l is not null).Distinct().Count(),
                TotalOverdue: t?.Overdue?.Amount ?? Naira(loans, l => l.Overdue),
                TotalBorrowed: t?.Borrowed?.Amount ?? Naira(loans, l => l.Amount),
                HighestLoanAmount: t?.HighestLoan?.Amount ?? MaxNaira(loans, l => l.Amount),
                TotalOutstanding: t?.Outstanding?.Amount ?? Naira(loans, l => l.Outstanding),
                TotalMonthlyInstallment: t?.MonthlyInstalment?.Amount ?? Naira(loans, l => l.Instalment),
                TotalNoOfOverdueAccounts: t?.OverdueAccounts ?? loans.Count(l => l.Overdue is { Amount: > 0 }),
                TotalNoOfPerformingLoans: t?.PerformingLoans ?? loans.Count(l => IsOpen(l) && !IsDelinquent(l)),
                TotalNoOfDelinquentFacilities: t?.DelinquentFacilities ?? loans.Count(IsDelinquent),
                LastReportedDate: section.LastReported?.ToString("yyyy-MM-dd"),
                ReportOrderNumber: report.ReportId,
                MaxNoOfDays: t?.MaxDaysOverdue ?? loans.Max(l => l.DaysOverdue) ?? 0),
            SearchedDate: report.SearchedAt ?? report.RetrievedAt,
            LoanPerformance: Performance(section),
            LoanHistory: History(section));
    }

    /// <summary>The bureau's score in the older shape, or null when it gave none. The grade is the
    /// bureau's own rating and the provider its scoring model, so the two never get mixed up.</summary>
    public static SmartComplyCreditScore? ToScore(SmartComplyBureauSection? section) =>
        section?.Score is { Value: > 0 } s
            ? new SmartComplyCreditScore(s.Value.Value, s.Rating, s.Model, Day(s.ScoreDate) ?? section.RetrievedAt)
            : null;

    // ── Pieces ────────────────────────────────────────────────────────────────────────────────────

    private static SmartComplyCreditSummary Summary(SmartComplyConsolidatedCreditReport report, SmartComplyBureauSection section)
    {
        var t = section.Totals;
        var loans = section.Loans;
        return new SmartComplyCreditSummary(
            TotalNoOfLoans: t?.Loans ?? loans.Count,
            TotalNoOfInstitutions: t?.Institutions ?? loans.Select(l => l.Lender).Where(l => l is not null).Distinct().Count(),
            TotalNoOfActiveLoans: t?.ActiveLoans ?? loans.Count(IsOpen),
            TotalNoOfClosedLoans: t?.ClosedLoans ?? loans.Count(l => !IsOpen(l)),
            TotalNoOfPerformingLoans: t?.PerformingLoans ?? loans.Count(l => IsOpen(l) && !IsDelinquent(l)),
            TotalNoOfDelinquentFacilities: t?.DelinquentFacilities ?? loans.Count(IsDelinquent),
            HighestLoanAmount: t?.HighestLoan?.Amount ?? MaxNaira(loans, l => l.Amount),
            TotalMonthlyInstallment: t?.MonthlyInstalment?.Amount ?? Naira(loans, l => l.Instalment),
            TotalBorrowed: t?.Borrowed?.Amount ?? Naira(loans, l => l.Amount),
            TotalOutstanding: t?.Outstanding?.Amount ?? Naira(loans, l => l.Outstanding),
            TotalOverdue: t?.Overdue?.Amount ?? Naira(loans, l => l.Overdue),
            MaxNoOfDays: t?.MaxDaysOverdue ?? loans.Max(l => l.DaysOverdue) ?? 0,
            ReportOrderNumber: report.ReportId);
    }

    /// <summary>The bureau's own performance list when it sent one; otherwise one row per loan, so
    /// the status of each facility is still there to read.</summary>
    private static List<SmartComplyLoanPerformance> Performance(SmartComplyBureauSection section) =>
        section.LoanPerformance.Count > 0
            ? section.LoanPerformance.Select(p => new SmartComplyLoanPerformance(
                p.Lender, p.AccountNumber, Amount(p.Amount), Amount(p.Outstanding), p.Status, p.PerformanceStatus, Amount(p.Overdue),
                p.Type, p.Duration, p.RepaymentFrequency, p.RepaymentBehaviour, p.PaymentProfile, Day(p.DateOpened), Day(p.LastUpdated))).ToList()
            : section.Loans.Select(l => new SmartComplyLoanPerformance(
                l.Lender, l.AccountNumber, Amount(l.Amount), Amount(l.Outstanding), l.Status, l.PerformanceStatus, Amount(l.Overdue),
                l.Type, l.Duration, l.RepaymentFrequency, null, Profile(l), Day(l.DisbursedDate), Day(l.LastUpdated ?? l.ReportedDate))).ToList();

    private static List<SmartComplyLoanHistory> History(SmartComplyBureauSection section) =>
        section.Loans.Select(l => new SmartComplyLoanHistory(
            l.Lender, l.LenderAddress, l.AccountNumber, l.Type, Amount(l.Amount), l.Instalment?.Amount, Amount(l.Overdue),
            Day(l.LastPaymentDate), l.Duration, Day(l.DisbursedDate), Day(l.MaturityDate), l.PerformanceStatus, l.Status,
            Amount(l.Outstanding), l.Collateral, l.CollateralValue?.Amount ?? 0, Profile(l), Day(l.LastUpdated))).ToList();

    private static string? Profile(SmartComplyBureauLoan l) =>
        l.PaymentProfile ?? (l.PaymentHistory.Count == 0 ? null
            : string.Concat(l.PaymentHistory.OrderBy(p => p.Position).Select(p => p.Code is { Length: 1 } c ? c : "?")));

    private static bool IsOpen(SmartComplyBureauLoan l) =>
        !(l.Status?.Contains("close", StringComparison.OrdinalIgnoreCase) ?? false)
        && !(l.Status?.Equals("c", StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool IsDelinquent(SmartComplyBureauLoan l) =>
        l.DaysOverdue > 0 || l.Overdue is { Amount: > 0 }
        || (l.PerformanceStatus?.Contains("non", StringComparison.OrdinalIgnoreCase) ?? false)
        || (l.PerformanceStatus?.Contains("default", StringComparison.OrdinalIgnoreCase) ?? false);

    private static decimal Amount(SmartComplyMoney? m) => m?.Amount ?? 0;

    private static decimal Naira(IEnumerable<SmartComplyBureauLoan> loans, Func<SmartComplyBureauLoan, SmartComplyMoney?> pick) =>
        loans.Select(pick).Where(m => m is { Currency: "NGN" }).Sum(m => m!.Amount);

    private static decimal MaxNaira(IEnumerable<SmartComplyBureauLoan> loans, Func<SmartComplyBureauLoan, SmartComplyMoney?> pick) =>
        loans.Select(pick).Where(m => m is { Currency: "NGN" }).Select(m => m!.Amount).DefaultIfEmpty(0).Max();

    private static DateTime? Day(DateOnly? day) => day?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
}
