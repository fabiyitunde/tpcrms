using System.Net;
using CRMS.Application.Billing;
using CRMS.Application.CreditBureau;
using CRMS.Domain.Aggregates.Billing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.SmartComply;
using CRMS.Infrastructure.Services.Billing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// SmartComply's consolidated credit API, read through a stubbed HTTP handler. The report bodies
/// are real answers captured on 30 November 2026 (people and company replaced), so each test pins
/// the wire layout the mapper was written against. The error cases are SmartComply's documented
/// codes, five of them also captured live.
/// </summary>
public class SmartComplyConsolidatedCreditTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = "";
        public string? RequestId { get; set; } = "req-1";
        public Exception? Throw { get; set; }
        public List<string> Paths { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            if (Throw is not null) throw Throw;
            var response = new HttpResponseMessage(Status) { Content = new StringContent(Body, System.Text.Encoding.UTF8, "application/json") };
            if (RequestId is not null) response.Headers.Add("x-request-id", RequestId);
            return response;
        }
    }

    private static (SmartComplyProvider Provider, StubHandler Handler) Build()
    {
        var handler = new StubHandler();
        var settings = Options.Create(new SmartComplySettings { BaseUrl = "https://smartcomply.test", ApiKey = "k", UseMock = false, TimeoutSeconds = 7 });
        return (new SmartComplyProvider(new HttpClient(handler), settings, NullLogger<SmartComplyProvider>.Instance), handler);
    }

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SmartComply", name));

    // ── Reports ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Full_report_is_read_section_by_section()
    {
        var (provider, handler) = Build();
        handler.Body = Fixture("v2-individual-full.json");

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.Equal("/api/v2/credit/individual/full", Assert.Single(handler.Paths));
        Assert.Equal("""{"bvn":"22200000001"}""", Assert.Single(handler.Bodies));
        Assert.Equal(200, pull.HttpStatus);
        Assert.True(pull.Billed);
        Assert.True(pull.Delivered);
        Assert.Null(pull.ErrorMessage);
        Assert.Equal("req-1", pull.RequestId);
        Assert.Equal(handler.Body, pull.RawJson);

        var report = pull.Report!;
        Assert.Equal("c7133cf8-829e-4ade-94fa-123d079aed5a", report.ReportId);
        Assert.Equal(SmartComplyCreditProduct.IndividualFull, report.Product);
        Assert.True(report.Partial);
        Assert.True(report.HasCreditHistory);
        Assert.Equal(new DateTime(2026, 11, 30, 17, 34, 1, DateTimeKind.Utc), report.RetrievedAt, TimeSpan.FromSeconds(1));
        Assert.Null(report.SearchedAt);
        Assert.Equal(2, report.Warnings.Count);
        Assert.Equal(["CRC", "CREDIT_REGISTRY"], report.UnavailableBureaus);
        Assert.Equal("22200000001", report.Subject.Bvn);
        Assert.Equal("TEST PERSON SAMPLE", report.Subject.Name);
        Assert.Equal(new DateOnly(1990, 1, 1), report.Subject.DateOfBirth);

        Assert.Equal([CreditBureauProvider.CRC, CreditBureauProvider.FirstCentral, CreditBureauProvider.CreditRegistry], report.Sections.Select(s => s.Bureau));
        var crc = report.Section(CreditBureauProvider.CRC)!;
        Assert.Equal(SmartComplyBureauStatus.Unavailable, crc.Status);
        Assert.Null(crc.Totals);
        Assert.Empty(crc.Loans);

        var fc = Assert.Single(report.Answered);
        Assert.Equal(CreditBureauProvider.FirstCentral, fc.Bureau);
        Assert.Equal("full", fc.Detail);
        Assert.True(fc.HasCreditHistory);
        Assert.Equal(2, fc.Totals!.Loans);
        Assert.Equal(2, fc.Totals.PerformingLoans);
        Assert.Equal(0, fc.Totals.DelinquentFacilities);
        Assert.Equal(new SmartComplyMoney(0m, "NGN"), fc.Totals.Outstanding);
        Assert.Null(fc.Totals.Borrowed);
        Assert.Equal("0", fc.Totals.Rating);
        Assert.Equal(0, fc.Totals.Judgements);

        Assert.Equal(2, fc.Loans.Count);
        var loan = fc.Loans[0];
        Assert.Equal("Stanbic IBTC Bank PLC", loan.Lender);
        Assert.Equal(new SmartComplyMoney(4_000_000m, "NGN"), loan.Amount);
        Assert.Equal("closed", loan.Status);
        Assert.Equal("Performing", loan.PerformanceStatus);
        Assert.Equal(new DateOnly(2012, 9, 25), loan.DisbursedDate);
        Assert.Equal(24, loan.PaymentHistory.Count);
        Assert.Equal((1, "2026-11", "#"), (loan.PaymentHistory[0].Position, loan.PaymentHistory[0].Month, loan.PaymentHistory[0].Code));
        Assert.Null(loan.PaymentProfile);

        Assert.Equal(802, fc.Score!.Value);
        Assert.Equal("FIRST_CENTRAL", fc.Score.Model);
        Assert.Equal("LOW RISK", fc.Score.Rating);
        Assert.Equal(new DateOnly(2026, 11, 30), fc.Score.ScoreDate);
        Assert.Null(fc.Score.Reasons);
        Assert.Equal(5, fc.Score.Factors.Count);
        Assert.Equal(new SmartComplyScoreFactor("repayment_history", 192, 192), fc.Score.Factors[0]);

        Assert.Equal("CIVIL SERVANT", Assert.Single(fc.EmploymentHistory).Occupation);
        Assert.Equal(9, fc.AccountTypeCounts.Count);
        Assert.Equal(2, fc.AccountTypeCounts.Single(a => a.Type == "retail").Good);
        Assert.Equal(2, fc.AddressHistory.Count);
        Assert.Equal(3, fc.PhoneHistory.Count);
        Assert.Equal(2, fc.IdentificationHistory.Count);
        Assert.Empty(fc.Guarantors);
        Assert.Contains("\"FIRST_CENTRAL\"", fc.RawJson);
        Assert.DoesNotContain("CREDIT_REGISTRY", fc.RawJson);
    }

    [Fact]
    public async Task Summary_report_stops_at_totals()
    {
        var (provider, handler) = Build();
        handler.Body = Fixture("v2-individual-summary.json");

        var pull = await provider.GetConsolidatedIndividualSummaryAsync("22200000001");

        Assert.Equal("/api/v2/credit/individual/summary", Assert.Single(handler.Paths));
        var report = pull.Report!;
        Assert.Equal(SmartComplyCreditProduct.IndividualSummary, report.Product);
        var fc = Assert.Single(report.Answered);
        Assert.Equal("totals", fc.Detail);
        Assert.Equal(2, fc.Totals!.Loans);
        Assert.Empty(fc.Loans);
        Assert.Null(fc.Score);
        Assert.Empty(fc.EmploymentHistory);
    }

    [Fact]
    public async Task Business_report_adds_the_prefix_and_reads_the_company_fields()
    {
        var (provider, handler) = Build();
        handler.Body = Fixture("v2-business.json");

        var pull = await provider.GetConsolidatedBusinessReportAsync("123456");

        Assert.Equal("/api/v2/credit/business", Assert.Single(handler.Paths));
        Assert.Equal("""{"registration_number":"RC123456"}""", Assert.Single(handler.Bodies));
        var report = pull.Report!;
        Assert.Equal(SmartComplyCreditProduct.Business, report.Product);
        Assert.True(report.HasCreditHistory);
        Assert.Equal("RC123456", report.Subject.RegistrationNumber);
        Assert.Equal("TEST COMPANY LTD", report.Subject.Name);
        Assert.Equal(new DateOnly(2015, 7, 24), report.Subject.RegistrationDate);
        Assert.Equal("test@example.com", report.Subject.Email);

        Assert.Equal(2, report.Sections.Count);
        Assert.Equal(SmartComplyBureauStatus.Unavailable, report.Section(CreditBureauProvider.CRC)!.Status);
        var fc = report.Section(CreditBureauProvider.FirstCentral)!;
        Assert.Equal(SmartComplyBureauStatus.Ok, fc.Status);
        Assert.Equal("full", fc.Detail);
        Assert.Equal(3, fc.Totals!.Loans);              // the bureau's own count...
        Assert.Equal(4, fc.Loans.Count);                // ...and the rows it actually sent
        Assert.Equal(new SmartComplyMoney(2_512_842m, "NGN"), fc.Totals.Outstanding);
        Assert.Equal(new SmartComplyMoney(192.89m, "NGN"), fc.Loans[0].Amount);
        Assert.Equal("WEEKLY", fc.Loans[0].RepaymentFrequency);
        Assert.Equal(5, fc.AddressHistory.Count);
        Assert.Equal("0", fc.HighestDelinquencyRating);
        Assert.Empty(fc.Directors);
        Assert.Empty(fc.ProfileIndicators);
    }

    [Fact]
    public async Task A_report_in_which_every_bureau_says_no_record_is_delivered_and_billed()
    {
        var (provider, handler) = Build();
        handler.Body = Fixture("v2-individual-all-no-record.json");

        var pull = await provider.GetConsolidatedIndividualSummaryAsync("22200000001");

        Assert.True(pull.Billed);
        Assert.True(pull.Delivered);
        Assert.False(pull.NotFound);
        Assert.Null(pull.ErrorMessage);
        var report = pull.Report!;
        Assert.False(report.HasCreditHistory);
        Assert.True(report.NoneAnswered);
        // CRC and Credit Registry were unavailable, so "no bureau holds a file" is not proven.
        Assert.False(report.AllNoRecord);
        Assert.Equal(SmartComplyBureauStatus.NoRecord, report.Section(CreditBureauProvider.FirstCentral)!.Status);
        Assert.Null(report.Subject.Name);
    }

    [Fact]
    public async Task All_no_record_is_only_claimed_when_every_bureau_answered()
    {
        var (provider, handler) = Build();
        handler.Body = """
            {"status":"success","message":"ok","data":{"report_id":"r1","product":"individual_summary","schema_version":1,
             "report_status":"complete","has_credit_history":false,"retrieved_at":"2026-12-02T10:00:00Z","searched_at":null,"warnings":[],
             "subject":{"bvn":"22200000001"},
             "bureaus":[{"bureau":"CRC","status":"no_record"},{"bureau":"FIRST_CENTRAL","status":"no_record"},{"bureau":"CREDIT_REGISTRY","status":"no_record"}]}}
            """;

        var pull = await provider.GetConsolidatedIndividualSummaryAsync("22200000001");

        Assert.True(pull.Report!.AllNoRecord);
        Assert.False(pull.Report.Partial);
        Assert.True(pull.Billed);
    }

    [Fact]
    public async Task A_business_report_with_one_bureau_silent_and_the_other_saying_no_record_is_no_record_where_answered()
    {
        var (provider, handler) = Build();
        handler.Body = Fixture("v2-business-no-record.json");

        var pull = await provider.GetConsolidatedBusinessReportAsync("RC123456");

        Assert.True(pull.Billed);
        Assert.True(pull.Delivered);
        Assert.False(pull.NotFound);                       // only a 404 is "not found" at the call level
        var report = pull.Report!;
        Assert.True(report.Partial);
        Assert.False(report.HasCreditHistory);
        Assert.True(report.NoneAnswered);
        Assert.False(report.AllNoRecord);                  // CRC did not answer, so not every bureau said no
        Assert.True(report.NoRecordWhereAnswered);         // but every bureau that did answer said no
        Assert.Equal(["FIRST_CENTRAL"], report.NoRecordBureaus);
        Assert.Equal(["CRC"], report.UnavailableBureaus);
        Assert.Equal("RC123456", report.Subject.RegistrationNumber);
    }

    [Fact]
    public async Task Dates_amounts_and_reasons_in_other_shapes_do_not_sink_the_report()
    {
        var (provider, handler) = Build();
        handler.Body = """
            {"status":"success","data":{"report_id":"r2","product":"individual_full","report_status":"complete",
             "retrieved_at":"2026-12-02 10:00:00","searched_at":"2026-11-01","subject":{"bvn":"22200000001","date_of_birth":"not a date"},
             "bureaus":[{"bureau":"CRC","status":"ok","detail":"full","last_reported":"2026-11-30T00:00:00Z",
               "totals":{"loans":"3","outstanding":{"amount":"1,500.50","currency":"USD"},"rating":2},
               "loans":[{"lender":"X","amount":{"amount":"abc","currency":"NGN"},"payment_history":[{"month":"2026-11","code":"0"}]}],
               "score":{"value":"640","model":"CRC","reasons":["slow payer","young file"],"factors":[]}}]}}
            """;

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.True(pull.Delivered, pull.ErrorMessage);
        var report = pull.Report!;
        Assert.Equal(new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc), report.RetrievedAt);
        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), report.SearchedAt);
        Assert.Null(report.Subject.DateOfBirth);                       // not a date we can trust
        var crc = Assert.Single(report.Sections);
        Assert.Equal(new DateOnly(2026, 11, 30), crc.LastReported);
        Assert.Equal(3, crc.Totals!.Loans);
        Assert.Equal(new SmartComplyMoney(1500.50m, "USD"), crc.Totals.Outstanding);
        Assert.Equal("2", crc.Totals.Rating);
        Assert.Null(Assert.Single(crc.Loans).Amount);                  // unreadable amount, not zero
        Assert.Equal(1, Assert.Single(crc.Loans).PaymentHistory[0].Position);
        Assert.Equal(640, crc.Score!.Value);
        Assert.Equal("slow payer; young file", crc.Score.Reasons);
    }

    [Fact]
    public async Task A_200_without_a_readable_report_is_billed_but_not_delivered()
    {
        var (provider, handler) = Build();
        handler.Body = "<html>maintenance</html>";

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.Equal(200, pull.HttpStatus);
        Assert.True(pull.Billed);
        Assert.False(pull.Delivered);
        Assert.Equal("unreadable_response", pull.ErrorCode);
        Assert.Contains("HTTP 200", pull.ErrorMessage);
    }

    // ── Errors ────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("v2-error-bvn-required.json", HttpStatusCode.BadRequest, "bvn_required", "Invalid BVN: bvn is required.")]
    [InlineData("v2-error-invalid-api-key.json", HttpStatusCode.Unauthorized, "invalid_api_key", "rejected this server's API key")]
    [InlineData("v2-error-invalid-registration-number.json", HttpStatusCode.BadRequest, "invalid_registration_number", "Invalid registration number: registration_number must be RC, BN or IT")]
    public async Task Documented_errors_are_read_by_code_and_not_billed(string fixture, HttpStatusCode status, string code, string messageStart)
    {
        var (provider, handler) = Build();
        handler.Status = status;
        handler.Body = Fixture(fixture);

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.Equal((int)status, pull.HttpStatus);
        Assert.False(pull.Billed);
        Assert.False(pull.Delivered);
        Assert.Null(pull.Report);
        Assert.Equal(code, pull.ErrorCode);
        Assert.Contains(messageStart, pull.ErrorMessage);
        Assert.Equal(handler.Body, pull.RawJson);
    }

    [Fact]
    public async Task An_unknown_bvn_is_not_found_and_free()
    {
        var (provider, handler) = Build();
        handler.Status = HttpStatusCode.NotFound;
        handler.Body = """{"status":"failed","error_code":"bvn_not_found","message":"No record exists for this BVN","data":null}""";

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.True(pull.NotFound);
        Assert.False(pull.Billed);
        Assert.StartsWith("Subject not found in credit bureau", pull.ErrorMessage);
    }

    [Fact]
    public async Task An_unknown_company_is_not_found_and_free()
    {
        var (provider, handler) = Build();
        handler.Status = HttpStatusCode.NotFound;
        handler.Body = """{"status":"failed","error_code":"registration_number_not_found","message":"No record exists","data":null}""";

        var pull = await provider.GetConsolidatedBusinessReportAsync("RC1");

        Assert.True(pull.NotFound);
        Assert.StartsWith("Business not found in credit bureau", pull.ErrorMessage);
    }

    [Fact]
    public async Task A_wallet_shortfall_is_worded_so_the_alert_recognises_it()
    {
        var (provider, handler) = Build();
        handler.Status = HttpStatusCode.PaymentRequired;
        handler.Body = """{"status":"failed","error_code":"insufficient_funds","message":"Your wallet balance is too low for this request.","data":null}""";

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.True(pull.WalletShortfall);
        Assert.True(BureauErrors.IsWalletShortfall(pull.ErrorMessage));
        Assert.Contains("wallet balance is too low", pull.ErrorMessage);
    }

    [Fact]
    public async Task A_rejected_key_names_the_host_even_without_an_error_code()
    {
        var (provider, handler) = Build();
        handler.Status = HttpStatusCode.Forbidden;
        handler.Body = "forbidden";

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.True(pull.KeyRejected);
        Assert.Equal("key_rejected", pull.ErrorCode);
        Assert.Contains(Environment.MachineName, pull.ErrorMessage);
    }

    [Fact]
    public async Task Throttling_has_its_own_body_shape()
    {
        var (provider, handler) = Build();
        handler.Status = HttpStatusCode.TooManyRequests;
        handler.Body = """{"detail":"Request was throttled. Expected available in 12 seconds."}""";

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.Equal("throttled", pull.ErrorCode);
        Assert.True(pull.Retryable);
        Assert.Contains("Expected available in 12 seconds", pull.ErrorMessage);
    }

    [Fact]
    public async Task A_lookup_already_running_is_retryable()
    {
        var (provider, handler) = Build();
        handler.Status = HttpStatusCode.ServiceUnavailable;
        handler.Body = """{"status":"failed","error_code":"lookup_in_progress","message":"A lookup for this BVN is already running.","data":null}""";

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.True(pull.Retryable);
        Assert.False(pull.Billed);
        Assert.Contains("run the check again", pull.ErrorMessage);
    }

    [Fact]
    public async Task A_gateway_error_page_is_read_as_bureau_unavailable()
    {
        var (provider, handler) = Build();
        handler.Status = HttpStatusCode.BadGateway;
        handler.Body = "<html><body>502 Bad Gateway</body></html>";
        handler.RequestId = null;

        var pull = await provider.GetConsolidatedBusinessReportAsync("RC123456");

        Assert.Equal(502, pull.HttpStatus);
        Assert.Equal("bureau_unavailable", pull.ErrorCode);
        Assert.True(pull.Retryable);
        Assert.Null(pull.RequestId);
        Assert.Contains("502 Bad Gateway", pull.ErrorMessage);
    }

    [Fact]
    public async Task A_timeout_is_reported_not_thrown()
    {
        var (provider, handler) = Build();
        handler.Throw = new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout");

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.Null(pull.HttpStatus);
        Assert.Equal("timeout", pull.ErrorCode);
        Assert.False(pull.Billed);
        Assert.Contains("7 seconds", pull.ErrorMessage);
    }

    [Fact]
    public async Task A_connection_failure_is_reported_not_thrown()
    {
        var (provider, handler) = Build();
        handler.Throw = new HttpRequestException("No such host is known.");

        var pull = await provider.GetConsolidatedIndividualFullAsync("22200000001");

        Assert.Equal("connection_error", pull.ErrorCode);
        Assert.True(pull.Retryable);
        Assert.Contains("No such host", pull.ErrorMessage);
    }

    // ── Billing ───────────────────────────────────────────────────────────────────────────────────

    private sealed class RecordingLedger : IBillingLedger
    {
        public List<BillingUsageDraft> Rows { get; } = [];
        public Task RecordAsync(BillingUsageDraft draft, CancellationToken ct = default) { Rows.Add(draft); return Task.CompletedTask; }
    }

    private static SmartComplyCreditPull Pull(int? status, SmartComplyConsolidatedCreditReport? report, string? code = null, string? message = null) =>
        new(SmartComplyCreditProduct.IndividualFull, status, report, code, message, "{}", 10, "req");

    private static SmartComplyConsolidatedCreditReport Report(string reportId, string status, params SmartComplyBureauStatus[] bureaus) =>
        new(reportId, SmartComplyCreditProduct.IndividualFull, 1, status, bureaus.Any(b => b == SmartComplyBureauStatus.Ok), DateTime.UtcNow, null,
            status == "partial" ? ["CRC did not return data for this report."] : [],
            new SmartComplyReportSubject("22200000001", null, null, null, null, null, null, null, null, null, null, null, null),
            bureaus.Select((b, i) => new SmartComplyBureauSection(CreditBureauProvider.CRC, $"B{i}", b, null, null, null, null, null, null,
                [], [], [], [], [], [], null, [], [], [], [], [], [], null, "{}")).ToList());

    [Fact]
    public async Task Billing_follows_the_http_status_not_our_reading_of_the_answer()
    {
        var inner = new Mock<ISmartComplyProvider>();
        inner.Setup(p => p.GetConsolidatedIndividualFullAsync("22200000001", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(200, Report("rid-1", "complete", SmartComplyBureauStatus.NoRecord, SmartComplyBureauStatus.NoRecord, SmartComplyBureauStatus.NoRecord)));
        inner.Setup(p => p.GetConsolidatedIndividualFullAsync("22200000002", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(404, null, "bvn_not_found", "Subject not found in credit bureau: No record exists for this BVN"));
        inner.Setup(p => p.GetConsolidatedIndividualFullAsync("22200000003", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(200, Report("rid-3", "partial", SmartComplyBureauStatus.Unavailable, SmartComplyBureauStatus.Ok)));
        var ledger = new RecordingLedger();
        var billed = new BilledSmartComplyProvider(inner.Object, ledger);

        var noRecord = await billed.GetConsolidatedIndividualFullAsync("22200000001");
        var notFound = await billed.GetConsolidatedIndividualFullAsync("22200000002");
        var partial = await billed.GetConsolidatedIndividualFullAsync("22200000003");

        Assert.Equal(3, ledger.Rows.Count);

        // Every bureau said "no record": SmartComply still charges, so the row is a success.
        Assert.True(noRecord.Report!.AllNoRecord);
        Assert.True(ledger.Rows[0].Succeeded);
        Assert.Equal(BillingItems.ConsolidatedIndividualFull, ledger.Rows[0].Item);
        Assert.Null(ledger.Rows[0].Detail);
        Assert.Equal("smartcomply:rid-1", ledger.Rows[0].SourceKey);
        Assert.Equal("…0001", ledger.Rows[0].SubjectHint);

        // No bureau knows the BVN at all: a 404, free, so the row is not a success.
        Assert.True(notFound.NotFound);
        Assert.False(ledger.Rows[1].Succeeded);
        Assert.Contains("bvn_not_found", ledger.Rows[1].Detail);
        Assert.Null(ledger.Rows[1].SourceKey);

        // A partial report is charged in full; the warning is kept on the row.
        Assert.True(ledger.Rows[2].Succeeded);
        Assert.Contains("partial: CRC did not return data", ledger.Rows[2].Detail);
    }

    [Fact]
    public async Task The_three_products_bill_under_their_own_items()
    {
        var inner = new Mock<ISmartComplyProvider>();
        inner.Setup(p => p.GetConsolidatedIndividualSummaryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(Pull(200, Report("a", "complete", SmartComplyBureauStatus.Ok)));
        inner.Setup(p => p.GetConsolidatedIndividualFullAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(Pull(200, Report("b", "complete", SmartComplyBureauStatus.Ok)));
        inner.Setup(p => p.GetConsolidatedBusinessReportAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(Pull(200, Report("c", "complete", SmartComplyBureauStatus.Ok)));
        var ledger = new RecordingLedger();
        var billed = new BilledSmartComplyProvider(inner.Object, ledger);

        await billed.GetConsolidatedIndividualSummaryAsync("22200000001");
        await billed.GetConsolidatedIndividualFullAsync("22200000001");
        await billed.GetConsolidatedBusinessReportAsync("RC123456");

        Assert.Equal([BillingItems.ConsolidatedIndividualSummary, BillingItems.ConsolidatedIndividualFull, BillingItems.ConsolidatedBusiness],
            ledger.Rows.Select(r => r.Item));
        Assert.All(ledger.Rows, r => Assert.True(r.Succeeded));
        Assert.NotNull(BillingItems.Find(BillingItems.ConsolidatedBusiness));
        Assert.Equal(BillingCategory.BusinessBureau, BillingItems.CategoryOf(BillingItems.ConsolidatedBusiness));
        Assert.Equal(BillingCategory.CreditBureau, BillingItems.CategoryOf(BillingItems.ConsolidatedIndividualFull));
    }

    // ── Mock ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_mock_answers_in_the_same_shape()
    {
        var mock = new MockSmartComplyProvider(NullLogger<MockSmartComplyProvider>.Instance);

        var full = await mock.GetConsolidatedIndividualFullAsync("22234567891");
        var summary = await mock.GetConsolidatedIndividualSummaryAsync("22234567891");
        var business = await mock.GetConsolidatedBusinessReportAsync("123456");
        var bad = await mock.GetConsolidatedIndividualFullAsync("123");

        Assert.True(full.Billed && full.Delivered);
        Assert.Equal(3, full.Report!.Sections.Count);
        Assert.Equal(2, full.Report.Answered.Count);
        Assert.Equal(2, full.Report.Section(CreditBureauProvider.CRC)!.Totals!.DelinquentFacilities);
        Assert.NotNull(full.Report.Section(CreditBureauProvider.FirstCentral)!.Score);
        Assert.NotEmpty(full.Report.Section(CreditBureauProvider.CRC)!.Loans);

        Assert.Null(summary.Report!.Section(CreditBureauProvider.CRC)!.Score);
        Assert.Empty(summary.Report.Section(CreditBureauProvider.FirstCentral)!.Loans);

        Assert.Equal("RC123456", business.Report!.Subject.RegistrationNumber);
        Assert.Equal(2, business.Report.Sections.Count);
        Assert.Single(business.Report.Section(CreditBureauProvider.FirstCentral)!.Directors);

        Assert.Equal(400, bad.HttpStatus);
        Assert.Equal("invalid_bvn", bad.ErrorCode);
        Assert.False(bad.Billed);
    }
}
