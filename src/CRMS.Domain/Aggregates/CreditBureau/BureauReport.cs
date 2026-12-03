using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Domain.Aggregates.CreditBureau;

public class BureauReport : AggregateRoot
{
    // One nullable FK per product track. RH-SHF joined these in Phase B of the NAMP-alignment work:
    // it previously kept a single flat bureau result on RhshfCreditProfile, which capped it at one
    // company-level subject and no score/grade/fraud data.
    public Guid? LoanApplicationId { get; private set; }
    public Guid? NampApplicationId { get; private set; }
    public Guid? RhshfCreditProfileId { get; private set; }
    public CreditBureauProvider Provider { get; private set; }
    public SubjectType SubjectType { get; private set; }
    public BureauReportStatus Status { get; private set; }

    // Subject Identifiers
    public string? BVN { get; private set; }
    public string? RegistryId { get; private set; }
    public string? TaxId { get; private set; }
    public string SubjectName { get; private set; } = string.Empty;
    
    // Party Reference (for linking back to director/signatory/guarantor)
    public Guid? PartyId { get; private set; }
    public string? PartyType { get; private set; }
    
    // Report Data
    public int? CreditScore { get; private set; }
    public string? ScoreGrade { get; private set; }
    public DateTime? ReportDate { get; private set; }
    public string? RawResponseJson { get; private set; }
    public string? PdfReportBase64 { get; private set; }
    
    // Summary Metrics
    public int TotalAccounts { get; private set; }
    public int ActiveLoans { get; private set; } // Currently open facilities (active, not closed)
    public int PerformingAccounts { get; private set; } // Open facilities with no delinquency
    public int DelinquentFacilities { get; private set; }
    public int ClosedAccounts { get; private set; }
    public decimal TotalOutstandingBalance { get; private set; }
    public decimal TotalOverdue { get; private set; }
    public decimal TotalCreditLimit { get; private set; }
    public int MaxDelinquencyDays { get; private set; }
    public bool HasLegalActions { get; private set; }
    
    // Fraud Check Results (from SmartComply Loan Fraud Check)
    public int? FraudRiskScore { get; private set; }
    public string? FraudRecommendation { get; private set; }
    public string? FraudCheckRawJson { get; private set; }
    
    // Request Tracking
    public string? RequestReference { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public DateTime RequestedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public string? ErrorMessage { get; private set; }

    // The SmartComply call this report is, when it was made through the consolidated credit API
    // (one call, every bureau). Null on reports from the older per-bureau endpoints. These are what
    // let the call count be checked against SmartComply's invoice: one row with a Product is one
    // call, and SmartComply charges for every HTTP 200 whatever the bureaus said.
    public SmartComplyCreditProduct? Product { get; private set; }
    public string? SmartComplyReportId { get; private set; }
    /// <summary>"complete" or "partial" (at least one bureau did not answer).</summary>
    public string? ReportStatus { get; private set; }
    public bool? HasCreditHistory { get; private set; }
    public DateTime? RetrievedAt { get; private set; }
    /// <summary>The bureau's own enquiry date. SmartComply serves stored bureau results, not a fresh
    /// enquiry per call, so this says how old the information is. Null when the bureau gives none.</summary>
    public DateTime? BureauSearchedAt { get; private set; }
    public string? Warnings { get; private set; }
    public string? ErrorCode { get; private set; }
    public int? HttpStatus { get; private set; }
    public int? DurationMs { get; private set; }
    public string? CalledFromHost { get; private set; }
    /// <summary>SmartComply's x-request-id, which their support can trace.</summary>
    public string? RequestId { get; private set; }

    // Related Entities
    private readonly List<BureauAccount> _accounts = [];
    private readonly List<BureauScoreFactor> _scoreFactors = [];
    private readonly List<BureauReportSection> _sections = [];

    public IReadOnlyCollection<BureauAccount> Accounts => _accounts.AsReadOnly();
    public IReadOnlyCollection<BureauScoreFactor> ScoreFactors => _scoreFactors.AsReadOnly();
    /// <summary>One per bureau SmartComply asked on a consolidated call; empty on older reports.</summary>
    public IReadOnlyCollection<BureauReportSection> Sections => _sections.AsReadOnly();

    private BureauReport() { }

    public static Result<BureauReport> Create(
        CreditBureauProvider provider,
        SubjectType subjectType,
        string subjectName,
        string? bvn,
        Guid requestedByUserId,
        Guid? loanApplicationId = null,
        Guid? nampApplicationId = null,
        string? taxId = null,
        Guid? partyId = null,
        string? partyType = null,
        Guid? rhshfCreditProfileId = null)
    {
        if (string.IsNullOrWhiteSpace(subjectName))
            return Result.Failure<BureauReport>("Subject name is required");

        if (subjectType == SubjectType.Individual && string.IsNullOrWhiteSpace(bvn))
            return Result.Failure<BureauReport>("BVN is required for individual credit checks");

        var report = new BureauReport
        {
            Provider = provider,
            SubjectType = subjectType,
            SubjectName = subjectName,
            BVN = bvn,
            TaxId = taxId,
            Status = BureauReportStatus.Pending,
            RequestedByUserId = requestedByUserId,
            RequestedAt = DateTime.UtcNow,
            LoanApplicationId = loanApplicationId,
            NampApplicationId = nampApplicationId,
            RhshfCreditProfileId = rhshfCreditProfileId,
            RequestReference = GenerateRequestReference(),
            PartyId = partyId,
            PartyType = partyType
        };

        report.AddDomainEvent(new BureauReportRequestedEvent(report.Id, provider, subjectName, bvn));

        return Result.Success(report);
    }

    private static string GenerateRequestReference()
    {
        return $"BR{DateTime.UtcNow:yyyyMMddHHmmss}{Guid.NewGuid().ToString()[..6].ToUpper()}";
    }

    public void MarkProcessing()
    {
        Status = BureauReportStatus.Processing;
    }

    /// <summary>The bureau that actually answered, once known — a pull that starts at CRC may be
    /// answered by First Central instead.</summary>
    public void RecordProvider(CreditBureauProvider provider)
    {
        Provider = provider;
    }

    public void CompleteWithData(
        string registryId,
        int? creditScore,
        string? scoreGrade,
        DateTime reportDate,
        string? rawResponseJson,
        string? pdfReportBase64,
        int totalAccounts,
        int activeLoans,
        int performingAccounts,
        int delinquentFacilities,
        int closedAccounts,
        decimal totalOutstandingBalance,
        decimal totalOverdue,
        decimal totalCreditLimit,
        int maxDelinquencyDays,
        bool hasLegalActions)
    {
        RegistryId = registryId;
        CreditScore = creditScore;
        ScoreGrade = scoreGrade;
        ReportDate = reportDate;
        RawResponseJson = rawResponseJson;
        PdfReportBase64 = pdfReportBase64;
        TotalAccounts = totalAccounts;
        ActiveLoans = activeLoans;
        PerformingAccounts = performingAccounts;
        DelinquentFacilities = delinquentFacilities;
        ClosedAccounts = closedAccounts;
        TotalOutstandingBalance = totalOutstandingBalance;
        TotalOverdue = totalOverdue;
        TotalCreditLimit = totalCreditLimit;
        MaxDelinquencyDays = maxDelinquencyDays;
        HasLegalActions = hasLegalActions;
        Status = BureauReportStatus.Completed;
        CompletedAt = DateTime.UtcNow;

        AddDomainEvent(new BureauReportCompletedEvent(Id, Provider, SubjectName, creditScore));
    }

    /// <summary>The longest bureau answer kept, so an oversized reply (an HTML error page, say)
    /// cannot stop the report itself from being saved.</summary>
    public const int MaxErrorMessageLength = 4000;

    public void MarkFailed(string errorMessage)
    {
        Status = BureauReportStatus.Failed;
        ErrorMessage = Cap(errorMessage);
        CompletedAt = DateTime.UtcNow;
    }

    private static string? Cap(string? text) =>
        text is null || text.Length <= MaxErrorMessageLength ? text : text[..(MaxErrorMessageLength - 1)] + "…";

    /// <summary>No bureau holds a file. <paramref name="detail"/> keeps what the bureaus actually
    /// answered, so staff can tell a genuine "no record" from a check that only looked like one.</summary>
    public void MarkNotFound(string? detail = null)
    {
        Status = BureauReportStatus.NotFound;
        ErrorMessage = Cap(detail);
        CompletedAt = DateTime.UtcNow;
    }

    /// <summary>The grade written on a completed individual report whose bureau score could not be
    /// had. The score itself is left empty: the CRMS no longer makes one up.</summary>
    public const string ScoreUnavailableGrade = "UNAVAILABLE";

    /// <summary>The grade older reports carry, from when a missing score was replaced by an estimate.</summary>
    public const string LegacyDerivedGrade = "DERIVED";

    /// <summary>The grade on a consolidated report where every bureau that answered holds a file but
    /// none gave a score. Unlike <see cref="ScoreUnavailableGrade"/> this is the bureaus' final word,
    /// not a call that failed, so the checks do not run again for it: a re-run would be billed and
    /// answer the same.</summary>
    public const string NoBureauScoreGrade = "NO SCORE";

    /// <summary>A completed individual report whose bureaus hold no score for the person.</summary>
    public bool HasNoBureauScore => ScoreGrade == NoBureauScoreGrade;

    /// <summary>A completed individual report without a real bureau score: the report is kept, the
    /// score is fetched again on the next run of the checks.</summary>
    public bool IsScoreMissing =>
        Status == BureauReportStatus.Completed && SubjectType == SubjectType.Individual
        && ScoreGrade is ScoreUnavailableGrade or LegacyDerivedGrade;

    /// <summary>Why a completed report has no score, in the bureau's own words. Shown on the card.</summary>
    public void NoteScoreUnavailable(string reason)
    {
        ErrorMessage = Cap(reason);
    }

    /// <summary>Records that the pull had to be tried more than once: what the earlier attempts
    /// answered goes first on the warnings, and a report that still failed says how many times it
    /// was tried, so a failure after retries is not mistaken for a single bad call.</summary>
    public void NoteEarlierAttempts(IReadOnlyList<string> earlierErrors)
    {
        if (earlierErrors.Count == 0) return;
        var attempts = earlierErrors.Count + 1;
        var note = $"Tried {attempts} times; earlier attempt{(earlierErrors.Count == 1 ? "" : "s")} answered: {string.Join("; ", earlierErrors)}";
        Warnings = Trim(string.IsNullOrWhiteSpace(Warnings) ? note : note + " " + Warnings, 2000);
        if (Status == BureauReportStatus.Failed)
            ErrorMessage = Cap($"{ErrorMessage} (tried {attempts} times)");
    }

    public void AddAccount(BureauAccount account)
    {
        _accounts.Add(account);
    }

    /// <summary>The order the headline is taken in: CRC first, for continuity with the scores and
    /// figures already stored from the older CRC-first chain, then First Central, then Credit Registry.</summary>
    public static readonly IReadOnlyList<CreditBureauProvider> HeadlineOrder =
        [CreditBureauProvider.CRC, CreditBureauProvider.FirstCentral, CreditBureauProvider.CreditRegistry];

    /// <summary>
    /// Records a consolidated SmartComply call on this report: the call itself (status, timing,
    /// request id, raw body), one section per bureau, and the headline derived from the sections.
    /// The headline rule is fixed so every page, gate and PDF reads the same thing:
    /// <list type="bullet">
    /// <item><see cref="Provider"/> and the count and amount totals come from the first bureau in
    /// <see cref="HeadlineOrder"/> that answered with a file.</item>
    /// <item>Delinquent facilities, overdue and days overdue are the worst any answering bureau reported,
    /// since a default seen by one bureau is a default.</item>
    /// <item>The score comes from the first answering bureau that gave one, with its rating as the grade.</item>
    /// <item>Status is Completed when any bureau answered with a file; NotFound only when every bureau
    /// answered and none holds a file; otherwise Failed, with the warnings kept.</item>
    /// </list>
    /// </summary>
    public void ApplyConsolidatedPull(SmartComplyCreditPull pull)
    {
        Product = pull.Product;
        HttpStatus = pull.HttpStatus;
        DurationMs = pull.DurationMs;
        CalledFromHost = Environment.MachineName;
        RequestId = Trim(pull.RequestId, 100);
        ErrorCode = Trim(pull.ErrorCode, 60);
        RawResponseJson = pull.RawJson;

        if (pull.Report is not { } report)
        {
            if (pull.NotFound)
                MarkNotFound(pull.ErrorMessage);
            else
                MarkFailed(pull.ErrorMessage ?? "SmartComply did not deliver a report.");
            return;
        }

        SmartComplyReportId = Trim(report.ReportId, 100);
        ReportStatus = Trim(report.ReportStatus, 20);
        HasCreditHistory = report.HasCreditHistory;
        RetrievedAt = report.RetrievedAt;
        BureauSearchedAt = report.SearchedAt;
        Warnings = report.Warnings.Count == 0 ? null : Trim(string.Join(" ", report.Warnings), 2000);
        RegistryId = Trim(report.ReportId, 50);

        foreach (var section in report.Sections)
            _sections.Add(BureauReportSection.From(Id, section));

        var answered = HeadlineOrder
            .Select(report.Section)
            .Concat(report.Sections.Where(s => !HeadlineOrder.Contains(s.Bureau)))
            .Where(s => s is { Status: SmartComplyBureauStatus.Ok })
            .Select(s => s!)
            .ToList();

        if (answered.Count == 0)
        {
            var names = string.Join(", ", report.Sections.Select(s => BureauLabel(s.Bureau, s.BureauName)));
            if (report.AllNoRecord)
            {
                MarkNotFound($"Subject not found in credit bureau ({names})");
                return;
            }
            if (report.NoRecordWhereAnswered)
            {
                // Every bureau that was heard holds no file; the rest did not answer. That is "not
                // found" for the case, and the silent bureaus are named here and in the warnings so
                // the card still says the finding rests on fewer bureaus than were asked. Failing
                // the check instead only had officers re-run, and pay again for, the same answer.
                var noRecord = string.Join(" and ", report.Sections.Where(s => s.Status == SmartComplyBureauStatus.NoRecord).Select(s => BureauLabel(s.Bureau, s.BureauName)));
                var silent = string.Join(" and ", report.Sections.Where(s => s.Status != SmartComplyBureauStatus.NoRecord).Select(s => BureauLabel(s.Bureau, s.BureauName)));
                var caveat = $"{silent} did not answer, so the no-record finding rests on {noRecord} alone.";
                Warnings = Trim(string.IsNullOrWhiteSpace(Warnings) ? caveat : Warnings + " " + caveat, 2000);
                MarkNotFound($"Subject not found in credit bureau ({noRecord}); {silent} did not answer");
                return;
            }
            // No bureau answered at all, so nothing is known. The phrase "not found" stays out of the
            // message, or callers would file it as a clean no-record outcome.
            MarkFailed($"No bureau delivered a file. {names} did not answer.");
            return;
        }

        var primary = answered[0];
        Provider = primary.Bureau;
        var totals = primary.Totals;
        var scored = answered.FirstOrDefault(s => s.Score is { Value: > 0 });

        int? creditScore = scored?.Score!.Value;
        string? scoreGrade = scored is null
            ? (SubjectType == SubjectType.Individual ? NoBureauScoreGrade : null)
            : Trim(scored.Score!.Rating ?? scored.Score.Model, 50);

        var loans = primary.Loans;
        var nairaLoans = loans.Where(l => l.Amount is { Currency: "NGN" }).ToList();
        CompleteWithData(
            registryId: Trim(report.ReportId, 50) ?? report.ReportId,
            creditScore: creditScore,
            scoreGrade: scoreGrade,
            reportDate: report.SearchedAt ?? report.RetrievedAt,
            rawResponseJson: pull.RawJson,
            pdfReportBase64: null,
            totalAccounts: totals?.Loans ?? loans.Count,
            activeLoans: totals?.ActiveLoans ?? loans.Count(IsOpen),
            performingAccounts: totals?.PerformingLoans ?? loans.Count(l => IsOpen(l) && !IsDelinquent(l)),
            delinquentFacilities: answered.Max(s => s.Totals?.DelinquentFacilities ?? s.Loans.Count(IsDelinquent)),
            closedAccounts: totals?.ClosedLoans ?? loans.Count(l => !IsOpen(l)),
            totalOutstandingBalance: totals?.Outstanding?.Amount ?? nairaLoans.Sum(l => l.Outstanding?.Amount ?? 0),
            totalOverdue: answered.Max(s => s.Totals?.Overdue?.Amount ?? s.Loans.Where(l => l.Overdue is { Currency: "NGN" }).Sum(l => l.Overdue!.Amount)),
            totalCreditLimit: totals?.HighestLoan?.Amount ?? (nairaLoans.Count == 0 ? 0 : nairaLoans.Max(l => l.Amount!.Amount)),
            maxDelinquencyDays: answered.Max(s => Math.Max(s.Totals?.MaxDaysOverdue ?? 0, s.Loans.Max(l => l.DaysOverdue) ?? 0)),
            hasLegalActions: answered.Any(s => s.Totals is { Judgements: > 0 } or { DishonouredCheques: > 0 }));

        if (scored is null && SubjectType == SubjectType.Individual)
            NoteScoreUnavailable($"{string.Join(" and ", answered.Select(s => BureauLabel(s.Bureau, s.BureauName)))} returned no credit score for this person.");

        foreach (var section in answered)
        {
            var saved = _sections.First(x => x.BureauName == section.BureauName);
            foreach (var loan in section.Loans)
                _accounts.Add(BureauAccount.FromLoan(Id, saved, loan));
        }

        if (scored is not null)
            foreach (var (factor, i) in scored.Score!.Factors.Select((f, i) => (f, i)))
                _scoreFactors.Add(BureauScoreFactor.Create(Id, Trim(factor.Name, 50) ?? "factor",
                    $"{factor.Name}: {factor.Score?.ToString() ?? "-"} of {factor.OutOf?.ToString() ?? "-"} ({scored.Score.Model})",
                    factor.Score is { } sc && factor.OutOf is { } of && of > 0 ? (sc >= of ? "Positive" : sc * 2 >= of ? "Neutral" : "Negative") : "Unknown",
                    i + 1));
    }

    /// <summary>The date the bureau information is from: the bureau's enquiry date when SmartComply
    /// gives it, else the latest "last reported" date among the answering bureaus. Null when neither
    /// is known, which is not the same as fresh.</summary>
    public DateTime? BureauEnquiryDate =>
        BureauSearchedAt ?? _sections.Where(s => s.Answered).Select(s => s.LastReported).Max();

    /// <summary>True when the bureau information is known to be older than <paramref name="days"/>.</summary>
    public bool IsStale(int days, DateTime utcNow) => BureauEnquiryDate is { } d && d < utcNow.AddDays(-days);

    private static bool IsOpen(SmartComplyBureauLoan l) =>
        !(l.Status?.Contains("close", StringComparison.OrdinalIgnoreCase) ?? false)
        && !(l.Status?.Equals("c", StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool IsDelinquent(SmartComplyBureauLoan l) =>
        l.DaysOverdue > 0 || l.Overdue is { Amount: > 0 }
        || (l.PerformanceStatus?.Contains("non", StringComparison.OrdinalIgnoreCase) ?? false)
        || (l.PerformanceStatus?.Contains("default", StringComparison.OrdinalIgnoreCase) ?? false);

    private static string BureauLabel(CreditBureauProvider bureau, string name) => bureau switch
    {
        CreditBureauProvider.CRC => "CRC",
        CreditBureauProvider.FirstCentral => "First Central",
        CreditBureauProvider.CreditRegistry => "Credit Registry",
        _ => name
    };

    private static string? Trim(string? text, int max) =>
        text is null ? null : text.Length <= max ? text : text[..max];

    public void AddScoreFactor(BureauScoreFactor factor)
    {
        _scoreFactors.Add(factor);
    }

    /// <summary>
    /// Records fraud check results from SmartComply Loan Fraud Check API.
    /// Called after the main credit report is completed.
    /// </summary>
    public void RecordFraudCheckResults(int? fraudRiskScore, string? fraudRecommendation, string? rawJson = null)
    {
        FraudRiskScore = fraudRiskScore;
        FraudRecommendation = fraudRecommendation;
        FraudCheckRawJson = rawJson;
    }
}

// Domain Events
public record BureauReportRequestedEvent(Guid ReportId, CreditBureauProvider Provider, string SubjectName, string? BVN) : DomainEvent;
public record BureauReportCompletedEvent(Guid ReportId, CreditBureauProvider Provider, string SubjectName, int? CreditScore) : DomainEvent;
