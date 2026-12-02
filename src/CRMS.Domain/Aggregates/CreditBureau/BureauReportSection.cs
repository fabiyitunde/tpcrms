using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Domain.Aggregates.CreditBureau;

/// <summary>
/// What one bureau said inside a consolidated SmartComply call. A <see cref="BureauReport"/> is the
/// call; it has one of these per bureau SmartComply asked, whether that bureau answered with a file,
/// said it holds none, or did not answer. The headline figures on the report are derived from these,
/// so the assessment can always be traced back to the bureau that supplied each number. Append-only:
/// never updated after it is written, which is what lets CRMSDbContext flip a mis-tracked new row
/// back to Added.
/// </summary>
public class BureauReportSection : Entity
{
    public Guid BureauReportId { get; private set; }
    public CreditBureauProvider Bureau { get; private set; }
    /// <summary>The bureau exactly as SmartComply named it (CRC, FIRST_CENTRAL, CREDIT_REGISTRY).</summary>
    public string BureauName { get; private set; } = string.Empty;
    public SmartComplyBureauStatus Status { get; private set; }
    /// <summary>"totals", "loans" or "full": how much of the section SmartComply filled in.</summary>
    public string? Detail { get; private set; }
    public DateTime? RetrievedAt { get; private set; }
    public bool? HasCreditHistory { get; private set; }
    /// <summary>When the bureau last had new information on this subject, as the bureau reports it.</summary>
    public DateTime? LastReported { get; private set; }

    // Totals, as the bureau itself states them. Null means the bureau did not give the figure.
    public int? TotalLoans { get; private set; }
    public int? Institutions { get; private set; }
    public int? ActiveLoans { get; private set; }
    public int? ClosedLoans { get; private set; }
    public int? PerformingLoans { get; private set; }
    public int? DelinquentFacilities { get; private set; }
    public int? OverdueAccounts { get; private set; }
    public decimal? Borrowed { get; private set; }
    public decimal? Outstanding { get; private set; }
    public decimal? Overdue { get; private set; }
    public decimal? HighestLoan { get; private set; }
    public decimal? MonthlyInstalment { get; private set; }
    /// <summary>The currency of the money totals above, from the bureau's outstanding figure.</summary>
    public string? Currency { get; private set; }
    public int? MaxDaysOverdue { get; private set; }
    public int? Judgements { get; private set; }
    public decimal? JudgementAmount { get; private set; }
    public DateTime? LastJudgementDate { get; private set; }
    public int? DishonouredCheques { get; private set; }
    public decimal? DishonouredAmount { get; private set; }
    public DateTime? LastDishonouredDate { get; private set; }
    public string? Rating { get; private set; }

    public int? EnquiriesLast3Months { get; private set; }
    public int? EnquiriesLast12Months { get; private set; }
    public int? EnquiriesLast36Months { get; private set; }

    /// <summary>How many loan rows the bureau sent. Can differ from <see cref="TotalLoans"/>, which is
    /// the bureau's own count (First Central sent 4 rows against a count of 3 on 30 November 2026).</summary>
    public int LoanRows { get; private set; }

    public int? ScoreValue { get; private set; }
    /// <summary>The bureau's scoring model. Scores from different models are never compared.</summary>
    public string? ScoreModel { get; private set; }
    public string? ScoreRating { get; private set; }
    public DateTime? ScoreDate { get; private set; }
    public string? ScoreReasons { get; private set; }

    // Company sections only
    public string? HighestDelinquencyRating { get; private set; }
    public int DirectorCount { get; private set; }

    /// <summary>The section exactly as SmartComply sent it.</summary>
    public string RawJson { get; private set; } = "{}";

    private BureauReportSection() { }

    public static BureauReportSection From(Guid bureauReportId, SmartComplyBureauSection s)
    {
        var t = s.Totals;
        return new BureauReportSection
        {
            BureauReportId = bureauReportId,
            Bureau = s.Bureau,
            BureauName = Truncate(s.BureauName, 30),
            Status = s.Status,
            Detail = Truncate(s.Detail, 20),
            RetrievedAt = s.RetrievedAt,
            HasCreditHistory = s.HasCreditHistory,
            LastReported = Day(s.LastReported),
            TotalLoans = t?.Loans,
            Institutions = t?.Institutions,
            ActiveLoans = t?.ActiveLoans,
            ClosedLoans = t?.ClosedLoans,
            PerformingLoans = t?.PerformingLoans,
            DelinquentFacilities = t?.DelinquentFacilities,
            OverdueAccounts = t?.OverdueAccounts,
            Borrowed = t?.Borrowed?.Amount,
            Outstanding = t?.Outstanding?.Amount,
            Overdue = t?.Overdue?.Amount,
            HighestLoan = t?.HighestLoan?.Amount,
            MonthlyInstalment = t?.MonthlyInstalment?.Amount,
            Currency = Truncate(t?.Outstanding?.Currency ?? t?.Borrowed?.Currency ?? t?.Overdue?.Currency, 3),
            MaxDaysOverdue = t?.MaxDaysOverdue,
            Judgements = t?.Judgements,
            JudgementAmount = t?.JudgementAmount?.Amount,
            LastJudgementDate = Day(t?.LastJudgementDate),
            DishonouredCheques = t?.DishonouredCheques,
            DishonouredAmount = t?.DishonouredAmount?.Amount,
            LastDishonouredDate = Day(t?.LastDishonouredDate),
            Rating = Truncate(t?.Rating, 20),
            EnquiriesLast3Months = s.EnquiryCounts?.Last3Months,
            EnquiriesLast12Months = s.EnquiryCounts?.Last12Months,
            EnquiriesLast36Months = s.EnquiryCounts?.Last36Months,
            LoanRows = s.Loans.Count,
            ScoreValue = s.Score?.Value,
            ScoreModel = Truncate(s.Score?.Model, 50),
            ScoreRating = Truncate(s.Score?.Rating, 50),
            ScoreDate = Day(s.Score?.ScoreDate),
            ScoreReasons = Truncate(s.Score?.Reasons, 1000),
            HighestDelinquencyRating = Truncate(s.HighestDelinquencyRating, 20),
            DirectorCount = s.Directors.Count,
            RawJson = string.IsNullOrWhiteSpace(s.RawJson) ? "{}" : s.RawJson,
        };
    }

    /// <summary>The bureau answered with a file.</summary>
    public bool Answered => Status == SmartComplyBureauStatus.Ok;

    private static DateTime? Day(DateOnly? day) => day?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private static string? Truncate(string? text, int max) =>
        text is null ? null : text.Length <= max ? text : text[..max];
}
