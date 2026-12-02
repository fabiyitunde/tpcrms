using System.Text.Json;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.CreditBureau;

/// <summary>Who the bureaus say the subject is, for the fraud check that follows a bureau pull.
/// Dates are text because the older bureau endpoints send them in their own formats.</summary>
public sealed record BureauCheckSubject(string? Name, string? Gender, string? DateOfBirth, string? Phone, string? Email, string? Address)
{
    public static readonly BureauCheckSubject Empty = new(null, null, null, null, null, null);
}

/// <summary>What a bureau check left on the report, for the handler that asked for it.</summary>
public sealed record BureauCheckOutcome(BureauReportStatus Status, string? Error, bool HasCreditIssues, BureauCheckSubject Subject)
{
    public bool Succeeded => Status == BureauReportStatus.Completed;
    public bool NotFound => Status == BureauReportStatus.NotFound;
}

/// <summary>
/// Runs one bureau check on a <see cref="BureauReport"/> and leaves it Completed, NotFound or
/// Failed. Every loan track, the staff request and the RH-SHF stage check go through here, so the
/// choice between SmartComply's consolidated call (one call, every bureau, billed per call) and the
/// older per-bureau chain is made in one place, by <see cref="ICreditBureauOptions.ConsolidatedCredit"/>.
/// On the consolidated path the report derives its own headline from the bureau sections; on the
/// older path this class does what the handlers used to do each for themselves: pull, score,
/// complete, and add the account rows.
/// </summary>
public sealed class BureauCheckRunner
{
    private readonly ISmartComplyProvider _smartComply;
    private readonly ICreditBureauOptions _options;
    private readonly ILogger<BureauCheckRunner> _logger;

    public BureauCheckRunner(ISmartComplyProvider smartComply, ICreditBureauOptions options, ILogger<BureauCheckRunner> logger)
    {
        _smartComply = smartComply;
        _options = options;
        _logger = logger;
    }

    public async Task<BureauCheckOutcome> RunIndividualAsync(BureauReport report, string bvn, CancellationToken ct)
    {
        if (_options.ConsolidatedCredit)
        {
            var tried = await ConsolidatedPullRetry.RunAsync(
                token => _smartComply.GetConsolidatedIndividualFullAsync(bvn, token), _options, _logger, "individual full report", ct);
            report.ApplyConsolidatedPull(tried.Final);
            report.NoteEarlierAttempts(tried.EarlierErrors);
            return Outcome(report, Subject(tried.Final.Report?.Subject), IndividualIssues(report));
        }

        var legacy = await BureauFallback.GetIndividualReportAsync(_smartComply, bvn, ct);
        if (legacy.Result.IsFailure)
        {
            MarkLegacyFailure(report, legacy.Result.Error);
            return Outcome(report, BureauCheckSubject.Empty, false);
        }

        var r = legacy.Result.Value;
        var s = r.Summary;
        report.RecordProvider(legacy.Bureau);

        // The bureau's own score, from the bureau that answered. When it cannot be had, the score
        // is left empty and the reason kept on the report: the CRMS does not estimate one, and the
        // next run of the checks fetches it again.
        int? creditScore = null;
        string scoreGrade;
        string? scoreUnavailable = null;
        var score = await BureauFallback.GetScoreAsync(_smartComply, legacy.Bureau, bvn, ct);
        if (score.IsSuccess && score.Value.Score > 0)
        {
            creditScore = score.Value.Score;
            scoreGrade = score.Value.Grade ?? GradeFor(score.Value.Score);
        }
        else
        {
            scoreGrade = BureauReport.ScoreUnavailableGrade;
            scoreUnavailable = score.IsFailure
                ? $"{BureauFallback.Label(legacy.Bureau)} score unavailable: {score.Error}"
                : $"{BureauFallback.Label(legacy.Bureau)} returned no credit score for this person (score 0).";
            _logger.LogWarning("No {Bureau} score for BVN {BvnSuffix}: {Reason}",
                BureauFallback.Label(legacy.Bureau), bvn.Length >= 4 ? $"****{bvn[^4..]}" : "****", scoreUnavailable);
        }

        report.CompleteWithData(
            r.Id ?? bvn, creditScore, scoreGrade, r.SearchedDate ?? DateTime.UtcNow, JsonSerializer.Serialize(r), null,
            s.TotalNoOfLoans, s.TotalNoOfActiveLoans, s.TotalNoOfPerformingLoans, s.TotalNoOfDelinquentFacilities,
            s.TotalNoOfClosedLoans, s.TotalOutstanding, s.TotalOverdue, s.HighestLoanAmount, s.MaxNoOfDays, false);
        if (scoreUnavailable is not null)
            report.NoteScoreUnavailable(scoreUnavailable);
        AddLegacyAccounts(report, r.LoanPerformance);

        return Outcome(report, new BureauCheckSubject(r.Name, r.Gender, r.DateOfBirth, r.Phone, r.Email, r.Address), IndividualIssues(report));
    }

    public async Task<BureauCheckOutcome> RunBusinessAsync(BureauReport report, string rcNumber, CancellationToken ct)
    {
        if (_options.ConsolidatedCredit)
        {
            // A number no bureau will accept is refused here, before any call, with the reason in
            // plain words; the older chain does the same inside BureauFallback.
            if (BureauFallback.InvalidRegistrationNumber(rcNumber) is { } invalid)
            {
                report.MarkFailed(invalid);
                return Outcome(report, BureauCheckSubject.Empty, false);
            }
            var tried = await ConsolidatedPullRetry.RunAsync(
                token => _smartComply.GetConsolidatedBusinessReportAsync(rcNumber, token), _options, _logger, "business report", ct);
            report.ApplyConsolidatedPull(tried.Final);
            report.NoteEarlierAttempts(tried.EarlierErrors);
            var overdueAccounts = report.Sections.Where(x => x.Answered).Select(x => x.OverdueAccounts ?? 0).DefaultIfEmpty(0).Max();
            return Outcome(report, Subject(tried.Final.Report?.Subject), BusinessIssues(report, overdueAccounts));
        }

        var legacy = await BureauFallback.GetBusinessReportAsync(_smartComply, rcNumber, ct);
        if (legacy.Result.IsFailure)
        {
            MarkLegacyFailure(report, legacy.Result.Error);
            return Outcome(report, BureauCheckSubject.Empty, false);
        }

        var r = legacy.Result.Value;
        var s = r.Summary;
        report.RecordProvider(legacy.Bureau);
        report.CompleteWithData(
            r.Id ?? rcNumber, null, null, r.SearchedDate ?? DateTime.UtcNow, JsonSerializer.Serialize(r), null,
            s.TotalNoOfLoans, s.TotalNoOfActiveLoans, s.TotalNoOfPerformingLoans, s.TotalNoOfDelinquentFacilities,
            s.TotalNoOfClosedLoans, s.TotalOutstanding, s.TotalOverdue, s.HighestLoanAmount, s.MaxNoOfDays, false);
        // Per-account rows, as for individuals (CRC sends them on company reports too).
        AddLegacyAccounts(report, r.LoanPerformance ?? []);

        return Outcome(report, new BureauCheckSubject(r.Name, null, null, r.Phone, r.Email, r.Address),
            BusinessIssues(report, s.TotalNoOfOverdueAccounts));
    }

    // ── Shared rules ──────────────────────────────────────────────────────────────────────────────

    /// <summary>The "has credit issues" rule for a person, as the loan tracks have always read it.</summary>
    private static bool IndividualIssues(BureauReport report) =>
        report.Status == BureauReportStatus.Completed
        && (report.DelinquentFacilities > 0 || report.TotalOverdue > 0 || report.MaxDelinquencyDays > 60);

    private static bool BusinessIssues(BureauReport report, int overdueAccounts) =>
        report.Status == BureauReportStatus.Completed
        && (report.DelinquentFacilities > 0 || report.TotalOverdue > 0 || overdueAccounts > 0);

    private static BureauCheckOutcome Outcome(BureauReport report, BureauCheckSubject subject, bool issues) =>
        new(report.Status, report.Status == BureauReportStatus.Completed ? null : report.ErrorMessage, issues, subject);

    private static BureauCheckSubject Subject(SmartComplyReportSubject? s) => s is null
        ? BureauCheckSubject.Empty
        : new BureauCheckSubject(s.Name, s.Gender, s.DateOfBirth?.ToString("yyyy-MM-dd"), s.Phone, s.Email, s.Address);

    /// <summary>"Not found" in the chain's answer means every bureau tried holds no file; anything
    /// else is a failed pull, kept in the bureaus' own words.</summary>
    private static void MarkLegacyFailure(BureauReport report, string? error)
    {
        if (error?.Contains("not found", StringComparison.OrdinalIgnoreCase) == true)
            report.MarkNotFound(error);
        else
            report.MarkFailed(error ?? "Unknown error");
    }

    /// <summary>Single source of truth for score banding when a bureau sends a score without a grade.</summary>
    public static string GradeFor(int score) => score switch
    {
        >= 750 => "A+",
        >= 700 => "A",
        >= 650 => "B",
        >= 600 => "C",
        >= 550 => "D",
        _ => "E"
    };

    // ── Older per-bureau reports: account rows ────────────────────────────────────────────────────

    /// <summary>Stores each bureau account as a BureauAccount row, which the report modal lists.</summary>
    private static void AddLegacyAccounts(BureauReport report, IEnumerable<SmartComplyLoanPerformance> loans)
    {
        foreach (var loan in loans)
        {
            report.AddAccount(BureauAccount.Create(
                report.Id,
                loan.AccountNumber ?? "N/A",
                loan.LoanProvider ?? "Unknown",
                loan.Type ?? "Term Loan",
                ParsePerformanceStatus(loan.PerformanceStatus),
                DeriveDelinquencyLevel(loan),
                loan.LoanAmount,
                loan.OutstandingBalance,
                0,
                loan.DateAccountOpened,
                null,
                null,
                0,
                loan.PaymentProfile,
                LegalStatus.None,
                null,
                "NGN",
                loan.LastUpdatedAt ?? DateTime.UtcNow));
        }
    }

    private static AccountStatus ParsePerformanceStatus(string? status) => status?.ToLowerInvariant() switch
    {
        "performing" => AccountStatus.Performing,
        "non-performing" or "nonperforming" or "delinquent" => AccountStatus.NonPerforming,
        "written off" or "writtenoff" => AccountStatus.WrittenOff,
        "closed" or "paid off (closed)" => AccountStatus.Closed,
        _ => AccountStatus.Unknown
    };

    /// <summary>Each account's own level, from its performance status, repayment behaviour and
    /// overdue amount, rather than the report's global maximum.</summary>
    private static DelinquencyLevel DeriveDelinquencyLevel(SmartComplyLoanPerformance loan)
    {
        var status = loan.PerformanceStatus?.ToLowerInvariant() ?? "";
        var behavior = loan.RepaymentBehavior?.ToLowerInvariant() ?? "";

        if (status == "performing" && loan.OverdueAmount == 0)
            return DelinquencyLevel.Current;

        if (behavior.Contains("over 360") || behavior.Contains("365"))
            return DelinquencyLevel.Over360Days;
        if (behavior.Contains("over 180") || behavior.Contains("181"))
            return DelinquencyLevel.Days181To360;
        if (behavior.Contains("over 150") || behavior.Contains("151"))
            return DelinquencyLevel.Days151To180;
        if (behavior.Contains("over 120") || behavior.Contains("121"))
            return DelinquencyLevel.Days121To150;
        if (behavior.Contains("over 90") || behavior.Contains("91"))
            return DelinquencyLevel.Days91To120;
        if (behavior.Contains("over 60") || behavior.Contains("61"))
            return DelinquencyLevel.Days61To90;
        if (behavior.Contains("over 30") || behavior.Contains("31"))
            return DelinquencyLevel.Days31To60;
        if (behavior.Contains("delinquent") || loan.OverdueAmount > 0)
            return DelinquencyLevel.Days1To30;

        if (status.Contains("closed") || status.Contains("paid off"))
            return DelinquencyLevel.Current;

        return status switch
        {
            "non-performing" or "nonperforming" => DelinquencyLevel.Days61To90,
            _ => DelinquencyLevel.Current
        };
    }
}
