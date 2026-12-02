using CRMS.Domain.Aggregates.CreditBureau;

namespace CRMS.Application.CreditBureau.DTOs;

/// <summary>One bureau's part of a consolidated SmartComply call, for the report cards.</summary>
public record BureauSectionDto(
    string Bureau,
    string BureauName,
    /// <summary>Ok, NoRecord or Unavailable.</summary>
    string Status,
    string? Detail,
    DateTime? LastReported,
    int? TotalLoans,
    int LoanRows,
    int? ActiveLoans,
    int? ClosedLoans,
    int? PerformingLoans,
    int? DelinquentFacilities,
    int? OverdueAccounts,
    decimal? Outstanding,
    decimal? Overdue,
    decimal? HighestLoan,
    string? Currency,
    int? MaxDaysOverdue,
    int? Judgements,
    int? DishonouredCheques,
    string? Rating,
    int? ScoreValue,
    string? ScoreModel,
    string? ScoreRating,
    string? HighestDelinquencyRating);

/// <summary>
/// The consolidated SmartComply call behind a bureau report: which bureaus answered, how old the
/// bureau information is, and what each bureau said. Null on reports from the older per-bureau
/// endpoints, so a card that gets null simply shows nothing extra.
/// </summary>
public record BureauCallDto(
    string Product,
    string? ReportStatus,
    bool Partial,
    string? Warnings,
    /// <summary>The bureau's own enquiry date when known, else the latest "last reported" among the
    /// bureaus that answered. Null means unknown, which is not the same as fresh.</summary>
    DateTime? BureauEnquiryDate,
    DateTime? RetrievedAt,
    string? SmartComplyReportId,
    string? RequestId,
    int? DurationMs,
    List<BureauSectionDto> Sections)
{
    public static BureauCallDto? From(BureauReport r) => r.Product is null ? null : new(
        r.Product.ToString()!,
        r.ReportStatus,
        string.Equals(r.ReportStatus, "partial", StringComparison.OrdinalIgnoreCase),
        r.Warnings,
        r.BureauEnquiryDate,
        r.RetrievedAt,
        r.SmartComplyReportId,
        r.RequestId,
        r.DurationMs,
        r.Sections
            .OrderBy(s => BureauReport.HeadlineOrder.ToList().IndexOf(s.Bureau) is var i && i >= 0 ? i : int.MaxValue)
            .Select(s => new BureauSectionDto(
                s.Bureau.ToString(), s.BureauName, s.Status.ToString(), s.Detail, s.LastReported,
                s.TotalLoans, s.LoanRows, s.ActiveLoans, s.ClosedLoans, s.PerformingLoans, s.DelinquentFacilities, s.OverdueAccounts,
                s.Outstanding, s.Overdue, s.HighestLoan, s.Currency, s.MaxDaysOverdue, s.Judgements, s.DishonouredCheques, s.Rating,
                s.ScoreValue, s.ScoreModel, s.ScoreRating, s.HighestDelinquencyRating))
            .ToList());
}
