using CRMS.Application.CreditBureau;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CRMS.Infrastructure.Tests;

/// <summary>A fixed pair of bureau-check settings for tests.</summary>
public sealed record FixedBureauOptions(bool ConsolidatedCredit, int StaleReportDays = 30, int ConsolidatedRetryAttempts = 1, int ConsolidatedRetryDelaySeconds = 0) : ICreditBureauOptions;

/// <summary>
/// The one place every track's bureau check goes through. With the switch on it makes one
/// consolidated SmartComply call and never touches the older endpoints; with it off it runs the older
/// CRC-first chain and the separate score call exactly as the handlers used to, so the fallback
/// path is still the old behaviour.
/// </summary>
public class BureauCheckRunnerTests
{
    private const string Bvn = "22200000001";

    private static BureauReport Individual() =>
        BureauReport.Create(CreditBureauProvider.SmartComply, SubjectType.Individual, "TEST PERSON", Bvn, Guid.NewGuid(), Guid.NewGuid()).Value;

    private static BureauReport Business() =>
        BureauReport.Create(CreditBureauProvider.SmartComply, SubjectType.Business, "TEST COMPANY LTD", null, Guid.NewGuid(), Guid.NewGuid(), taxId: "RC123456").Value;

    private static BureauCheckRunner Runner(Mock<ISmartComplyProvider> sc, bool consolidated) =>
        new(sc.Object, new FixedBureauOptions(consolidated), NullLogger<BureauCheckRunner>.Instance);

    private static SmartComplyBureauSection Section(CreditBureauProvider bureau, string name, SmartComplyBureauStatus status, int? delinquent = 0, int? overdueAccounts = 0, SmartComplyBureauScore? score = null, int loans = 2) =>
        new(bureau, name, status, status == SmartComplyBureauStatus.Ok ? "full" : null, DateTime.UtcNow, status == SmartComplyBureauStatus.Ok && loans > 0,
            null, status == SmartComplyBureauStatus.Ok ? new SmartComplyBureauTotals(loans, null, Math.Min(loans, 1), Math.Min(loans, 1), loans, delinquent, overdueAccounts, null,
                new SmartComplyMoney(loans == 0 ? 0 : 1000, "NGN"), new SmartComplyMoney(delinquent > 0 ? 500 : 0, "NGN"), null, null, null, 0, null, null, 0, null, null, "0") : null,
            null, [], [], [], [], [], [], score, [], [], [], [], [], [], null, "{}");

    private static SmartComplyCreditPull Pull(SmartComplyCreditProduct product, params SmartComplyBureauSection[] sections) =>
        new(product, 200, new SmartComplyConsolidatedCreditReport("rid", product, 1, "complete", true, DateTime.UtcNow, null, [],
            new SmartComplyReportSubject(Bvn, "RC123456", "TEST PERSON", "male", new DateOnly(1990, 1, 1), null, null, null, null, null, "08000000000", null, "1 TEST STREET"),
            sections), null, null, "{}", 100, "req");

    private static SmartComplyIndividualCreditReport LegacyIndividual() => new(
        "legacy-1", Bvn, "TEST PERSON", "08000000000", "Male", "01/01/1990", "1 TEST STREET", null,
        new SmartComplyCreditSummary(3, 2, 1, 2, 3, 0, 500_000, 0, 600_000, 100_000, 0, 0, "ORD-1"),
        [], [], [new SmartComplyLoanPerformance("BANK A", "0001", 500_000, 100_000, "Open", "Performing", 0, "Term", "24", "Monthly", null, "000", DateTime.UtcNow, DateTime.UtcNow)],
        [], DateTime.UtcNow);

    // ── Consolidated ──────────────────────────────────────────────────────────────────────────────

    private static SmartComplyCreditPull Unavailable(SmartComplyCreditProduct product) =>
        new(product, 503, null, "bureau_unavailable", "The credit bureaus could not be reached through SmartComply (bureau_unavailable): try again shortly.", "{}", 42000, "req-503");

    [Fact]
    public async Task A_bureau_unavailable_answer_is_tried_once_more_and_the_second_answer_stands()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.SetupSequence(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Unavailable(SmartComplyCreditProduct.IndividualFull))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.IndividualFull,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Ok),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Ok),
                Section(CreditBureauProvider.CreditRegistry, "CREDIT_REGISTRY", SmartComplyBureauStatus.Ok)));
        var report = Individual();

        var outcome = await Runner(sc, consolidated: true).RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.True(outcome.Succeeded);
        Assert.Equal(BureauReportStatus.Completed, report.Status);
        Assert.Equal(3, report.Sections.Count);
        Assert.Equal(200, report.HttpStatus);
        Assert.StartsWith("Tried 2 times; earlier attempt answered: The credit bureaus could not be reached", report.Warnings);
        sc.Verify(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task When_every_attempt_is_unavailable_the_report_fails_and_says_how_many_times_it_tried()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Unavailable(SmartComplyCreditProduct.Business));
        var report = Business();

        var outcome = await Runner(sc, consolidated: true).RunBusinessAsync(report, "RC123456", CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.Equal(BureauReportStatus.Failed, report.Status);
        Assert.EndsWith("(tried 2 times)", report.ErrorMessage);
        Assert.Contains("earlier attempt answered", report.Warnings);
        sc.Verify(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task A_not_found_answer_is_final_and_never_retried()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SmartComplyCreditPull(SmartComplyCreditProduct.IndividualFull, 404, null, "bvn_not_found",
                "Subject not found in credit bureau: No record was found for this BVN.", "{}", 32000, "req-404"));
        var report = Individual();

        var outcome = await Runner(sc, consolidated: true).RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.True(outcome.NotFound);
        Assert.Null(report.Warnings);
        sc.Verify(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task With_retries_turned_off_one_unavailable_answer_fails_the_report_at_once()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Unavailable(SmartComplyCreditProduct.IndividualFull));
        var report = Individual();
        var runner = new BureauCheckRunner(sc.Object, new FixedBureauOptions(true, ConsolidatedRetryAttempts: 0), NullLogger<BureauCheckRunner>.Instance);

        await runner.RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.Equal(BureauReportStatus.Failed, report.Status);
        Assert.DoesNotContain("tried", report.ErrorMessage);
        sc.Verify(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task With_the_switch_on_one_consolidated_call_is_made_and_the_older_endpoints_are_never_touched()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.IndividualFull,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Ok, delinquent: 1,
                    score: new SmartComplyBureauScore(802, "FIRST_CENTRAL", "LOW RISK", null, null, []))));
        var report = Individual();

        var outcome = await Runner(sc, consolidated: true).RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.True(outcome.Succeeded);
        Assert.True(outcome.HasCreditIssues);
        Assert.Equal("1990-01-01", outcome.Subject.DateOfBirth);
        Assert.Equal("male", outcome.Subject.Gender);
        Assert.Equal(BureauReportStatus.Completed, report.Status);
        Assert.Equal(CreditBureauProvider.FirstCentral, report.Provider);
        Assert.Equal(802, report.CreditScore);
        Assert.Equal(SmartComplyCreditProduct.IndividualFull, report.Product);
        Assert.Equal(2, report.Sections.Count);
        sc.VerifyAll();
    }

    [Fact]
    public async Task A_consolidated_report_without_a_score_is_final_and_not_marked_for_retry()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.IndividualFull, Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Ok)));
        var report = Individual();

        var outcome = await Runner(sc, consolidated: true).RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.True(outcome.Succeeded);
        Assert.False(outcome.HasCreditIssues);
        Assert.Null(report.CreditScore);
        Assert.Equal(BureauReport.NoBureauScoreGrade, report.ScoreGrade);
        Assert.False(report.IsScoreMissing);
    }

    [Fact]
    public async Task A_404_on_the_consolidated_path_is_not_found()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedIndividualFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SmartComplyCreditPull(SmartComplyCreditProduct.IndividualFull, 404, null, "bvn_not_found",
                "Subject not found in credit bureau: No record exists for this BVN", "{}", 50, "req"));
        var report = Individual();

        var outcome = await Runner(sc, consolidated: true).RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.True(outcome.NotFound);
        Assert.False(outcome.Succeeded);
        Assert.Equal(BureauReportStatus.NotFound, report.Status);
        Assert.Contains("not found", outcome.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("bvn_not_found", report.ErrorCode);
    }

    [Fact]
    public async Task A_company_with_an_overdue_account_has_credit_issues()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.Business,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Ok, delinquent: 0, overdueAccounts: 2)));
        var report = Business();

        var outcome = await Runner(sc, consolidated: true).RunBusinessAsync(report, "RC123456", CancellationToken.None);

        Assert.True(outcome.Succeeded);
        Assert.True(outcome.HasCreditIssues);
        Assert.Equal("TEST PERSON", outcome.Subject.Name);
        Assert.Null(report.CreditScore);
        Assert.Null(report.ScoreGrade);
    }

    [Fact]
    public async Task A_number_no_bureau_accepts_is_refused_before_any_consolidated_call()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        var report = Business();

        var outcome = await Runner(sc, consolidated: true).RunBusinessAsync(report, "RC 123456789", CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.NotFound);
        Assert.Equal(BureauReportStatus.Failed, report.Status);
        Assert.StartsWith("Invalid registration number", report.ErrorMessage);
        sc.VerifyNoOtherCalls();
    }

    // The business product asks only CRC and First Central. Through late 2026 CRC answered
    // "unavailable" on every consolidated call, so a company with no file at First Central came back
    // as one bureau silent and one saying no record. Admin > Diagnostics showed that answer as a
    // success (it only checks that a body arrived); the loan tracks marked the report Failed and
    // billed every re-run. The two now agree: it is "not found", with the silent bureau named.
    [Fact]
    public async Task A_company_unknown_to_the_bureau_that_answered_is_not_found_and_the_silent_bureau_is_named()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.Business,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.NoRecord)));
        var report = Business();

        var outcome = await Runner(sc, consolidated: true).RunBusinessAsync(report, "RC123456", CancellationToken.None);

        Assert.True(outcome.NotFound);
        Assert.False(outcome.Succeeded);
        Assert.False(outcome.HasCreditIssues);
        Assert.Equal(BureauReportStatus.NotFound, report.Status);
        Assert.Equal("Subject not found in credit bureau (First Central); CRC did not answer", report.ErrorMessage);
        Assert.Equal("CRC did not answer, so the no-record finding rests on First Central alone.", report.Warnings);
        Assert.Equal(2, report.Sections.Count);                 // both bureaus' answers are kept on the report
        Assert.Equal(200, report.HttpStatus);                   // and the call was billed, as every 200 is
        sc.Verify(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_company_with_a_file_but_no_loans_is_a_completed_report_without_issues()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.Business,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Ok, loans: 0)));
        var report = Business();

        var outcome = await Runner(sc, consolidated: true).RunBusinessAsync(report, "RC123456", CancellationToken.None);

        Assert.True(outcome.Succeeded);
        Assert.False(outcome.HasCreditIssues);
        Assert.Equal(BureauReportStatus.Completed, report.Status);
        Assert.Equal(CreditBureauProvider.FirstCentral, report.Provider);
        Assert.Equal(0, report.TotalAccounts);
        Assert.Empty(report.Accounts);
    }

    [Fact]
    public async Task When_no_bureau_answers_inside_a_delivered_report_the_check_fails_and_is_not_a_no_record()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetConsolidatedBusinessReportAsync("RC123456", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(SmartComplyCreditProduct.Business,
                Section(CreditBureauProvider.CRC, "CRC", SmartComplyBureauStatus.Unavailable),
                Section(CreditBureauProvider.FirstCentral, "FIRST_CENTRAL", SmartComplyBureauStatus.Unavailable)));
        var report = Business();

        var outcome = await Runner(sc, consolidated: true).RunBusinessAsync(report, "RC123456", CancellationToken.None);

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.NotFound);
        Assert.Equal(BureauReportStatus.Failed, report.Status);
        Assert.Equal("No bureau delivered a file. CRC, First Central did not answer.", report.ErrorMessage);
        Assert.DoesNotContain("not found", report.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    // ── Older chain ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task With_the_switch_off_the_older_chain_and_score_call_run_as_before()
    {
        var sc = new Mock<ISmartComplyProvider>(MockBehavior.Strict);
        sc.Setup(s => s.GetCRCFullAsync(Bvn, It.IsAny<CancellationToken>())).ReturnsAsync(Result.Success(LegacyIndividual()));
        sc.Setup(s => s.GetCRCScoreAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(new SmartComplyCreditScore(712, null, "CRC", DateTime.UtcNow)));
        var report = Individual();

        var outcome = await Runner(sc, consolidated: false).RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.True(outcome.Succeeded);
        Assert.False(outcome.HasCreditIssues);
        Assert.Equal("01/01/1990", outcome.Subject.DateOfBirth);
        Assert.Equal(BureauReportStatus.Completed, report.Status);
        Assert.Equal(CreditBureauProvider.CRC, report.Provider);
        Assert.Equal(712, report.CreditScore);
        Assert.Equal("A", report.ScoreGrade);                  // banded here because the bureau sent no grade
        Assert.Equal(3, report.TotalAccounts);
        Assert.Equal(100_000m, report.TotalOutstandingBalance);
        Assert.Null(report.Product);                           // not a consolidated call
        Assert.Empty(report.Sections);
        Assert.Equal("BANK A", Assert.Single(report.Accounts).CreditorName);
        sc.VerifyAll();
    }

    [Fact]
    public async Task With_the_switch_off_a_missing_score_is_marked_for_retry_as_before()
    {
        var sc = new Mock<ISmartComplyProvider>();
        sc.Setup(s => s.GetCRCFullAsync(Bvn, It.IsAny<CancellationToken>())).ReturnsAsync(Result.Success(LegacyIndividual()));
        sc.Setup(s => s.GetCRCScoreAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<SmartComplyCreditScore>("Credit check service is temporarily unavailable"));
        var report = Individual();

        await Runner(sc, consolidated: false).RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.Equal(BureauReportStatus.Completed, report.Status);
        Assert.Null(report.CreditScore);
        Assert.Equal(BureauReport.ScoreUnavailableGrade, report.ScoreGrade);
        Assert.True(report.IsScoreMissing);
        Assert.Contains("CRC score unavailable", report.ErrorMessage);
    }

    [Fact]
    public async Task With_the_switch_off_every_bureau_saying_no_record_is_not_found()
    {
        var sc = new Mock<ISmartComplyProvider>();
        sc.Setup(s => s.GetCRCFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<SmartComplyIndividualCreditReport>("Subject not found in credit bureau"));
        sc.Setup(s => s.GetFirstCentralFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<SmartComplyIndividualCreditReport>("Subject not found in credit bureau"));
        sc.Setup(s => s.GetCreditRegistryFullAsync(Bvn, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure<SmartComplyIndividualCreditReport>("Subject not found in credit bureau"));
        var report = Individual();

        var outcome = await Runner(sc, consolidated: false).RunIndividualAsync(report, Bvn, CancellationToken.None);

        Assert.True(outcome.NotFound);
        Assert.Equal(BureauReportStatus.NotFound, report.Status);
        sc.Verify(s => s.GetConsolidatedIndividualFullAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
