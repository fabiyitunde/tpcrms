using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Domain.Tests.Aggregates.CreditBureau;

/// <summary>
/// The headline a bureau report derives from a consolidated SmartComply call: which bureau's
/// figures lead, how a default seen by any bureau counts, where the score comes from, and when the
/// report is Completed, NotFound or Failed. Every page, gate and PDF reads the headline, so the
/// rule is pinned here rather than left to each caller.
/// </summary>
public class BureauReportConsolidatedTests
{
    private static readonly DateTime Retrieved = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);

    private static BureauReport NewReport(SubjectType type = SubjectType.Individual) =>
        BureauReport.Create(CreditBureauProvider.SmartComply, type, "TEST PERSON", type == SubjectType.Individual ? "22200000001" : null,
            Guid.NewGuid(), loanApplicationId: Guid.NewGuid(), taxId: type == SubjectType.Business ? "RC123456" : null).Value;

    private static SmartComplyMoney N(decimal amount, string currency = "NGN") => new(amount, currency);

    private static SmartComplyBureauTotals Totals(int? loans = null, int? active = null, int? closed = null, int? performing = null,
        int? delinquent = null, decimal? outstanding = null, decimal? overdue = null, decimal? highest = null, int? maxDays = null,
        int? judgements = null, int? dishonoured = null, string? rating = null) =>
        new(loans, null, active, closed, performing, delinquent, null, null, outstanding is null ? null : N(outstanding.Value),
            overdue is null ? null : N(overdue.Value), highest is null ? null : N(highest.Value), null, maxDays, judgements,
            null, null, dishonoured, null, null, rating);

    private static SmartComplyBureauLoan Loan(string lender, decimal amount, decimal outstanding = 0, decimal overdue = 0, string status = "open",
        string performance = "Performing", int? daysOverdue = null, string currency = "NGN", string? profile = null, params string[] codes) =>
        new(lender, null, "0001", "Term loan", N(amount, currency), N(outstanding, currency), N(overdue, currency), null, null, status, performance,
            daysOverdue, new DateOnly(2025, 1, 1), new DateOnly(2027, 1, 1), null, null, new DateOnly(2026, 11, 1), "24", "Monthly",
            null, null, null, null, null, null, codes.Select((c, i) => new SmartComplyPaymentMonth(i + 1, $"2026-{12 - i:D2}", c)).ToList(), profile);

    private static SmartComplyBureauScore Score(int value, string model, string rating = "LOW RISK") =>
        new(value, model, rating, new DateOnly(2026, 12, 1), null, [new("repayment_history", 190, 192), new("length_of_credit_history", 20, 83)]);

    private static SmartComplyBureauSection Section(CreditBureauProvider bureau, SmartComplyBureauStatus status, string? detail = "full",
        SmartComplyBureauTotals? totals = null, IReadOnlyList<SmartComplyBureauLoan>? loans = null, SmartComplyBureauScore? score = null,
        DateOnly? lastReported = null) =>
        new(bureau, bureau switch { CreditBureauProvider.CRC => "CRC", CreditBureauProvider.FirstCentral => "FIRST_CENTRAL", _ => "CREDIT_REGISTRY" },
            status, status == SmartComplyBureauStatus.Ok ? detail : null, status == SmartComplyBureauStatus.Unavailable ? null : Retrieved,
            status switch { SmartComplyBureauStatus.Ok => true, SmartComplyBureauStatus.NoRecord => false, _ => null }, lastReported,
            totals, null, loans ?? [], [], [], [], [], [], score, [], [], [], [], [], [], null, $$$"""{"bureau":"{{{bureau}}}"}""");

    private static SmartComplyCreditPull Pull(SmartComplyCreditProduct product, DateTime? searchedAt, params SmartComplyBureauSection[] sections) =>
        new(product, 200,
            new SmartComplyConsolidatedCreditReport("rid-1", product, 1, sections.Any(s => s.Status == SmartComplyBureauStatus.Unavailable) ? "partial" : "complete",
                sections.Any(s => s.Status == SmartComplyBureauStatus.Ok), Retrieved, searchedAt,
                sections.Where(s => s.Status == SmartComplyBureauStatus.Unavailable).Select(s => $"{s.BureauName} did not return data for this report.").ToList(),
                new SmartComplyReportSubject("22200000001", null, "TEST PERSON", "male", null, null, null, null, null, null, null, null, null),
                sections),
            null, null, """{"status":"success"}""", 1234, "req-9");

    [Fact]
    public void Headline_comes_from_CRC_first_and_the_worst_default_from_any_bureau()
    {
        var report = NewReport();
        var pull = Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, "loans",
                Totals(loans: 3, active: 2, closed: 1, performing: 3, delinquent: 0, outstanding: 500_000, overdue: 0, highest: 2_000_000, maxDays: 0),
                [Loan("BANK A", 2_000_000, 500_000), Loan("BANK B", 300_000, status: "closed")]),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, "full",
                Totals(loans: 2, performing: 1, delinquent: 1, outstanding: 450_000, overdue: 120_000, maxDays: 95, judgements: 1),
                [Loan("BANK C", 1_000_000, 450_000, 120_000, performance: "Non-performing", daysOverdue: 95)],
                Score(802, "FIRST_CENTRAL")),
            Section(CreditBureauProvider.CreditRegistry, SmartComplyBureauStatus.Unavailable));

        report.ApplyConsolidatedPull(pull);

        Assert.Equal(BureauReportStatus.Completed, report.Status);
        Assert.Equal(CreditBureauProvider.CRC, report.Provider);
        Assert.Equal(3, report.TotalAccounts);
        Assert.Equal(2, report.ActiveLoans);
        Assert.Equal(1, report.ClosedAccounts);
        Assert.Equal(500_000m, report.TotalOutstandingBalance);
        Assert.Equal(2_000_000m, report.TotalCreditLimit);
        // The default First Central saw counts even though CRC leads.
        Assert.Equal(1, report.DelinquentFacilities);
        Assert.Equal(120_000m, report.TotalOverdue);
        Assert.Equal(95, report.MaxDelinquencyDays);
        Assert.True(report.HasLegalActions);
        // CRC gave no score, so First Central's is the headline, with its rating as the grade.
        Assert.Equal(802, report.CreditScore);
        Assert.Equal("LOW RISK", report.ScoreGrade);
        Assert.Equal(2, report.ScoreFactors.Count);
        Assert.Contains("length_of_credit_history", report.ScoreFactors.Select(f => f.FactorCode));

        Assert.Equal(3, report.Sections.Count);
        Assert.Equal([SmartComplyBureauStatus.Ok, SmartComplyBureauStatus.Ok, SmartComplyBureauStatus.Unavailable], report.Sections.Select(s => s.Status));
        var fc = report.Sections.Single(s => s.Bureau == CreditBureauProvider.FirstCentral);
        Assert.Equal(802, fc.ScoreValue);
        Assert.Equal("FIRST_CENTRAL", fc.ScoreModel);
        Assert.Equal(1, fc.LoanRows);
        Assert.Equal("NGN", fc.Currency);

        // Every answering bureau's loans become account rows, tagged with their section.
        Assert.Equal(3, report.Accounts.Count);
        var bankC = report.Accounts.Single(a => a.CreditorName == "BANK C");
        Assert.Equal(fc.Id, bankC.BureauReportSectionId);
        Assert.Equal(CreditBureauProvider.FirstCentral, bankC.Bureau);
        Assert.Equal(AccountStatus.NonPerforming, bankC.Status);
        Assert.Equal(DelinquencyLevel.Days91To120, bankC.DelinquencyLevel);
        Assert.Equal(95, bankC.DaysOverdue);
        Assert.Equal(AccountStatus.Closed, report.Accounts.Single(a => a.CreditorName == "BANK B").Status);

        // The call itself is on the report.
        Assert.Equal(SmartComplyCreditProduct.IndividualFull, report.Product);
        Assert.Equal("rid-1", report.SmartComplyReportId);
        Assert.Equal("partial", report.ReportStatus);
        Assert.Equal(200, report.HttpStatus);
        Assert.Equal(1234, report.DurationMs);
        Assert.Equal("req-9", report.RequestId);
        Assert.Equal(Environment.MachineName, report.CalledFromHost);
        Assert.Contains("CREDIT_REGISTRY did not return data", report.Warnings);
        Assert.Equal("""{"status":"success"}""", report.RawResponseJson);
    }

    [Fact]
    public void CRC_score_leads_when_both_bureaus_give_one()
    {
        var report = NewReport();
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, totals: Totals(loans: 1), score: Score(640, "CRC", "FAIR")),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, totals: Totals(loans: 1), score: Score(810, "FIRST_CENTRAL"))));

        Assert.Equal(640, report.CreditScore);
        Assert.Equal("FAIR", report.ScoreGrade);
        Assert.Equal(810, report.Sections.Single(s => s.Bureau == CreditBureauProvider.FirstCentral).ScoreValue);
    }

    [Fact]
    public void No_score_from_any_bureau_leaves_the_score_empty_and_says_so()
    {
        var report = NewReport();
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualSummary, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Unavailable),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, "totals", Totals(loans: 2, performing: 2, delinquent: 0, outstanding: 0)),
            Section(CreditBureauProvider.CreditRegistry, SmartComplyBureauStatus.Unavailable)));

        Assert.Equal(BureauReportStatus.Completed, report.Status);
        Assert.Equal(CreditBureauProvider.FirstCentral, report.Provider);
        Assert.Null(report.CreditScore);
        // The bureaus' final word, not a failed call: the checks must not run (and bill) again for it.
        Assert.Equal(BureauReport.NoBureauScoreGrade, report.ScoreGrade);
        Assert.True(report.HasNoBureauScore);
        Assert.False(report.IsScoreMissing);
        Assert.Contains("First Central returned no credit score", report.ErrorMessage);
        Assert.Empty(report.Accounts);
    }

    [Fact]
    public void Every_bureau_saying_no_record_is_not_found()
    {
        var report = NewReport();
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.NoRecord),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.NoRecord),
            Section(CreditBureauProvider.CreditRegistry, SmartComplyBureauStatus.NoRecord)));

        Assert.Equal(BureauReportStatus.NotFound, report.Status);
        Assert.Contains("not found", report.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CRC, First Central, Credit Registry", report.ErrorMessage);
        Assert.Equal(3, report.Sections.Count);
        Assert.Equal("rid-1", report.SmartComplyReportId);
    }

    // Every bureau that answered holds no file: that is "not found" for the case, with the bureaus
    // that did not answer named in the message and kept as a warning. Until 3 December 2026 this was
    // a failure, which had officers re-run (and pay again for) a call whose answer could not change.
    [Fact]
    public void No_record_at_every_bureau_that_answered_is_not_found_and_names_the_silent_ones()
    {
        var report = NewReport();
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Unavailable),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.NoRecord),
            Section(CreditBureauProvider.CreditRegistry, SmartComplyBureauStatus.Unavailable)));

        Assert.Equal(BureauReportStatus.NotFound, report.Status);
        Assert.Equal("Subject not found in credit bureau (First Central); CRC and Credit Registry did not answer", report.ErrorMessage);
        // SmartComply's own warnings stay first; the case's caveat follows them.
        Assert.EndsWith("CRC and Credit Registry did not answer, so the no-record finding rests on First Central alone.", report.Warnings);
        Assert.Equal(3, report.Sections.Count);
    }

    [Fact]
    public void No_bureau_answering_at_all_is_a_failure_not_a_clean_no_record()
    {
        var report = NewReport();
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Unavailable),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Unavailable),
            Section(CreditBureauProvider.CreditRegistry, SmartComplyBureauStatus.Unavailable)));

        Assert.Equal(BureauReportStatus.Failed, report.Status);
        Assert.DoesNotContain("not found", report.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("No bureau delivered a file. CRC, First Central, Credit Registry did not answer.", report.ErrorMessage);
    }

    [Fact]
    public void A_404_is_not_found_and_a_failed_call_is_failed_both_keeping_the_call_details()
    {
        var notFound = NewReport();
        notFound.ApplyConsolidatedPull(new SmartComplyCreditPull(SmartComplyCreditProduct.IndividualFull, 404, null, "bvn_not_found",
            "Subject not found in credit bureau: No record exists for this BVN", """{"status":"failed"}""", 300, "req-404"));
        Assert.Equal(BureauReportStatus.NotFound, notFound.Status);
        Assert.Equal("bvn_not_found", notFound.ErrorCode);
        Assert.Equal(404, notFound.HttpStatus);
        Assert.Empty(notFound.Sections);

        var failed = NewReport();
        failed.ApplyConsolidatedPull(new SmartComplyCreditPull(SmartComplyCreditProduct.IndividualFull, 503, null, "lookup_in_progress",
            "SmartComply is still finishing an earlier lookup for this subject; run the check again in a minute.", null, 45000, "req-503"));
        Assert.Equal(BureauReportStatus.Failed, failed.Status);
        Assert.Equal("lookup_in_progress", failed.ErrorCode);
        Assert.Contains("run the check again", failed.ErrorMessage);
        Assert.Null(failed.Product is null ? null : failed.SmartComplyReportId);
    }

    [Fact]
    public void Report_date_and_staleness_follow_the_bureau_enquiry_date()
    {
        var searched = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var dated = NewReport();
        dated.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, searched,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, totals: Totals(loans: 1))));
        Assert.Equal(searched, dated.ReportDate);
        Assert.Equal(searched, dated.BureauEnquiryDate);
        Assert.True(dated.IsStale(30, new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc)));
        Assert.False(dated.IsStale(90, new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc)));

        // No enquiry date from SmartComply: the latest "last reported" among answering bureaus stands in.
        var lastReported = NewReport();
        lastReported.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, totals: Totals(loans: 1), lastReported: new DateOnly(2026, 9, 30)),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, totals: Totals(loans: 1), lastReported: new DateOnly(2026, 11, 15))));
        Assert.Equal(Retrieved, lastReported.ReportDate);
        Assert.Equal(new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc), lastReported.BureauEnquiryDate);

        // Nothing known: not stale, not fresh, just unknown.
        var unknown = NewReport();
        unknown.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, totals: Totals(loans: 1))));
        Assert.Null(unknown.BureauEnquiryDate);
        Assert.False(unknown.IsStale(1, DateTime.UtcNow));
    }

    [Fact]
    public void Missing_totals_are_derived_from_naira_loans_only()
    {
        var report = NewReport();
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, "loans", totals: null, loans:
            [
                Loan("BANK A", 1_000_000, 400_000),
                Loan("BANK B", 98_500.50m, 98_500.50m, currency: "USD"),
                Loan("BANK C", 250_000, status: "closed"),
            ])));

        Assert.Equal(3, report.TotalAccounts);
        Assert.Equal(2, report.ActiveLoans);
        Assert.Equal(1, report.ClosedAccounts);
        Assert.Equal(400_000m, report.TotalOutstandingBalance);   // the USD loan is not added to naira
        Assert.Equal(1_000_000m, report.TotalCreditLimit);
        Assert.Equal("USD", report.Accounts.Single(a => a.CreditorName == "BANK B").Currency);
    }

    [Fact]
    public void A_company_report_takes_no_score_and_no_unavailable_grade()
    {
        var report = NewReport(SubjectType.Business);
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.Business, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Unavailable),
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, totals: Totals(loans: 3, performing: 3, delinquent: 0, outstanding: 2_512_842))));

        Assert.Equal(BureauReportStatus.Completed, report.Status);
        Assert.Null(report.CreditScore);
        Assert.Null(report.ScoreGrade);
        Assert.False(report.IsScoreMissing);
        Assert.Null(report.ErrorMessage);
        Assert.Equal(2_512_842m, report.TotalOutstandingBalance);
    }

    [Fact]
    public void Payment_history_becomes_the_account_payment_profile()
    {
        var report = NewReport();
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.FirstCentral, SmartComplyBureauStatus.Ok, totals: Totals(loans: 2), loans:
            [
                Loan("BANK A", 100, codes: ["#", "0", "0", "1"]),
                Loan("BANK B", 100, profile: "000N"),
            ])));

        Assert.Equal("#001", report.Accounts.Single(a => a.CreditorName == "BANK A").PaymentProfile);
        Assert.Equal("000N", report.Accounts.Single(a => a.CreditorName == "BANK B").PaymentProfile);
    }

    [Fact]
    public void Sections_and_accounts_carry_a_pre_assigned_key_so_the_tracking_flip_is_safe()
    {
        var report = NewReport();
        report.ApplyConsolidatedPull(Pull(SmartComplyCreditProduct.IndividualFull, null,
            Section(CreditBureauProvider.CRC, SmartComplyBureauStatus.Ok, totals: Totals(loans: 1), loans: [Loan("BANK A", 100)])));

        Assert.All(report.Sections, s => Assert.NotEqual(Guid.Empty, s.Id));
        Assert.All(report.Accounts, a => Assert.NotEqual(Guid.Empty, a.Id));
        Assert.All(report.Sections, s => Assert.Equal(report.Id, s.BureauReportId));
    }
}
