using System.Net.Http.Json;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.CoreBanking;
using CRMS.Infrastructure.ExternalServices.FineractDirect;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// Live integration tests for the Core Banking API.
/// These tests call the REAL CBS API endpoints.
/// 
/// Configuration (in order of priority):
///   1. Environment variables (CBS_BASE_URL, CBS_CLIENT_ID, etc.)
///   2. appsettings.test.json file in the test project
/// 
/// Required settings:
///   - CoreBanking:BaseUrl - Base URL of the core banking API
///   - CoreBanking:ClientId - OAuth2 client ID
///   - CoreBanking:ClientSecret - OAuth2 client secret
///   - CoreBanking:TestNuban - A valid NUBAN for testing (corporate account)
/// 
/// Tests are skipped if BaseUrl is not configured.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Category", "LiveAPI")]
public class CoreBankingServiceLiveIntegrationTests : IAsyncLifetime
{
    private readonly ITestOutputHelper _output;
    private readonly CoreBankingSettings _settings;
    private readonly string _testNuban;
    private readonly string _testIndividualNuban;
    private ICoreBankingService? _service;

    // Fineract Direct
    private readonly FineractDirectSettings _fineractSettings;
    private readonly long _fineractTestClientId;
    private readonly string _fineractTestClientExternalId;
    private readonly int _fineractTestProductId;
    private readonly decimal _fineractTestPrincipal;
    private readonly int _fineractTestTenorMonths;
    private readonly decimal _fineractTestInterestRatePerAnnum;
    private readonly string _fineractTestRepaymentAccount;
    private readonly long _fineractTestLoanId;
    private IFineractDirectService? _fineractService;
    private HttpClient? _fineractHttpClient;

    public CoreBankingServiceLiveIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        
        // Build configuration from appsettings.test.json + environment variables
        var configuration = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.test.json", optional: true, reloadOnChange: false)
            .AddEnvironmentVariables() // Environment variables override JSON settings
            .Build();

        var cbsSection = configuration.GetSection("CoreBanking");
        
        _settings = new CoreBankingSettings
        {
            BaseUrl = cbsSection["BaseUrl"] ?? "",
            ClientId = cbsSection["ClientId"] ?? "",
            ClientSecret = cbsSection["ClientSecret"] ?? "",
            TokenEndpoint = cbsSection["TokenEndpoint"] ?? "/oauth/token",
            TimeoutSeconds = int.TryParse(cbsSection["TimeoutSeconds"], out var timeout) ? timeout : 30,
            UseMock = false
        };
        
        _testNuban = cbsSection["TestNuban"] ?? "";
        _testIndividualNuban = cbsSection["TestIndividualNuban"] ?? "";

        // Fineract Direct settings
        var fineractSection = configuration.GetSection("FineractDirect");
        _fineractSettings = new FineractDirectSettings
        {
            BaseUrl        = fineractSection["BaseUrl"] ?? "",
            Username       = fineractSection["Username"] ?? "",
            Password       = fineractSection["Password"] ?? "",
            TenantId       = fineractSection["TenantId"] ?? "bankofagriculture",
            TimeoutSeconds = int.TryParse(fineractSection["TimeoutSeconds"], out var fts) ? fts : 60,
            UseMock        = false
        };

        long.TryParse(fineractSection["TestClientId"], out _fineractTestClientId);
        _fineractTestClientExternalId = fineractSection["TestClientExternalId"] ?? "";
        int.TryParse(fineractSection["TestProductId"], out _fineractTestProductId);
        decimal.TryParse(fineractSection["TestPrincipal"], out _fineractTestPrincipal);
        int.TryParse(fineractSection["TestTenorMonths"], out _fineractTestTenorMonths);
        decimal.TryParse(fineractSection["TestInterestRatePerAnnum"], out _fineractTestInterestRatePerAnnum);
        _fineractTestRepaymentAccount = fineractSection["TestRepaymentAccountNumber"] ?? "";
        long.TryParse(fineractSection["TestLoanId"], out _fineractTestLoanId);
    }

    public Task InitializeAsync()
    {
        // Initialise CoreBankingService if configured
        if (!string.IsNullOrEmpty(_settings.BaseUrl))
        {
            var authHandler = new CoreBankingAuthHandler(
                Options.Create(_settings),
                new Mock<ILogger<CoreBankingAuthHandler>>().Object)
            {
                InnerHandler = new HttpClientHandler()
            };

            var httpClient = new HttpClient(authHandler)
            {
                BaseAddress = new Uri(_settings.BaseUrl),
                Timeout     = TimeSpan.FromSeconds(_settings.TimeoutSeconds)
            };

            _service = new CoreBankingService(
                httpClient,
                Options.Create(_settings),
                new Mock<ILogger<CoreBankingService>>().Object);

            _output.WriteLine($"Initialized CoreBankingService with BaseUrl: {_settings.BaseUrl}");
        }
        else
        {
            _output.WriteLine("CBS_BASE_URL not configured - CoreBanking live tests will be skipped");
        }

        // Initialise FineractDirectService if configured (independent of CoreBanking)
        if (!string.IsNullOrEmpty(_fineractSettings.BaseUrl))
        {
            var fineractAuthHandler = new FineractDirectAuthHandler(
                Options.Create(_fineractSettings),
                new Mock<ILogger<FineractDirectAuthHandler>>().Object)
            {
                InnerHandler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, _, _, errors) =>
                        errors == System.Net.Security.SslPolicyErrors.None ||
                        errors == System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch
                }
            };

            var baseUrl = _fineractSettings.BaseUrl.TrimEnd('/') + "/";
            var fineractHttpClient = new HttpClient(fineractAuthHandler)
            {
                BaseAddress = new Uri(baseUrl),
                Timeout     = TimeSpan.FromSeconds(_fineractSettings.TimeoutSeconds)
            };

            _fineractHttpClient = fineractHttpClient;
            _fineractService = new FineractDirectService(
                fineractHttpClient,
                new Mock<ILogger<FineractDirectService>>().Object);

            _output.WriteLine($"Initialized FineractDirectService with BaseUrl: {_fineractSettings.BaseUrl}");
        }
        else
        {
            _output.WriteLine("FineractDirect:BaseUrl not configured - Fineract live tests will be skipped");
        }

        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private void SkipIfNotConfigured()
    {
        Skip.If(string.IsNullOrEmpty(_settings.BaseUrl), "CBS_BASE_URL not configured");
        Skip.If(string.IsNullOrEmpty(_testNuban), "CBS_TEST_NUBAN not configured");
    }

    #region Customer Operations

    [SkippableFact]
    public async Task GetCustomerByAccountNumberAsync_WithValidAccount_ReturnsCustomerInfo()
    {
        SkipIfNotConfigured();

        var result = await _service!.GetCustomerByAccountNumberAsync(_testNuban);

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");
        if (result.IsSuccess)
        {
            _output.WriteLine($"Customer: {result.Value?.FullName}, Type: {result.Value?.CustomerType}");
        }

        Assert.True(result.IsSuccess, $"Expected success but got: {result.Error}");
        Assert.NotNull(result.Value);
        Assert.NotEmpty(result.Value.FullName);
        Assert.NotEmpty(result.Value.CustomerId);
    }

    [SkippableFact]
    public async Task GetCustomerByAccountNumberAsync_WithInvalidAccount_ReturnsFailure()
    {
        SkipIfNotConfigured();

        var result = await _service!.GetCustomerByAccountNumberAsync("0000000000");

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");

        Assert.False(result.IsSuccess);
    }

    #endregion

    #region Corporate Operations

    [SkippableFact]
    public async Task GetCorporateInfoAsync_WithValidAccount_ReturnsCorporateInfo()
    {
        SkipIfNotConfigured();

        var result = await _service!.GetCorporateInfoAsync(_testNuban);

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");
        if (result.IsSuccess)
        {
            _output.WriteLine($"Company: {result.Value?.CompanyName}, RC: {result.Value?.RegistrationNumber}");
        }

        Assert.True(result.IsSuccess, $"Expected success but got: {result.Error}");
        Assert.NotNull(result.Value);
        Assert.NotEmpty(result.Value.CompanyName);
    }

    [SkippableFact]
    public async Task GetSignatoriesAsync_WithValidAccount_ReturnsSignatoryList()
    {
        SkipIfNotConfigured();

        var result = await _service!.GetSignatoriesAsync(_testNuban);

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");
        if (result.IsSuccess)
        {
            _output.WriteLine($"Signatories count: {result.Value?.Count}");
            foreach (var sig in result.Value ?? [])
            {
                _output.WriteLine($"  - {sig.FullName} (BVN: {sig.BVN?[..4]}***)");
            }
        }

        Assert.True(result.IsSuccess, $"Expected success but got: {result.Error}");
        Assert.NotNull(result.Value);
    }

    [SkippableFact]
    public async Task GetDirectorsAsync_AfterCustomerLookup_ReturnsDirectors()
    {
        SkipIfNotConfigured();

        // First get customer to populate cache
        var customerResult = await _service!.GetCustomerByAccountNumberAsync(_testNuban);
        Assert.True(customerResult.IsSuccess);

        var result = await _service.GetDirectorsAsync(customerResult.Value!.CustomerId);

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");
        if (result.IsSuccess)
        {
            _output.WriteLine($"Directors count: {result.Value?.Count}");
            foreach (var dir in result.Value ?? [])
            {
                _output.WriteLine($"  - {dir.FullName} (BVN: {dir.BVN?[..4] ?? "N/A"}***)");
            }
        }

        Assert.True(result.IsSuccess, $"Expected success but got: {result.Error}");
        Assert.NotNull(result.Value);
    }

    #endregion

    #region Account Operations

    [SkippableFact]
    public async Task GetAccountInfoAsync_WithValidAccount_ReturnsAccountInfo()
    {
        SkipIfNotConfigured();

        var result = await _service!.GetAccountInfoAsync(_testNuban);

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");
        if (result.IsSuccess)
        {
            _output.WriteLine($"Account: {result.Value?.AccountNumber}, Name: {result.Value?.AccountName}");
            _output.WriteLine($"Type: {result.Value?.AccountType}, Status: {result.Value?.Status}");
        }

        Assert.True(result.IsSuccess, $"Expected success but got: {result.Error}");
        Assert.NotNull(result.Value);
        Assert.Equal(_testNuban, result.Value.AccountNumber);
    }

    [SkippableFact]
    public async Task GetStatementAsync_WithValidAccount_ReturnsStatementWithTransactions()
    {
        SkipIfNotConfigured();

        var fromDate = DateTime.UtcNow.AddMonths(-3);
        var toDate = DateTime.UtcNow;

        var result = await _service!.GetStatementAsync(_testNuban, fromDate, toDate);

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");
        if (result.IsSuccess)
        {
            _output.WriteLine($"Statement: {result.Value?.AccountNumber}");
            _output.WriteLine($"Period: {result.Value?.FromDate:yyyy-MM-dd} to {result.Value?.ToDate:yyyy-MM-dd}");
            _output.WriteLine($"Transactions: {result.Value?.Transactions.Count}");
            _output.WriteLine($"Total Credits: {result.Value?.TotalCredits:N2}");
            _output.WriteLine($"Total Debits: {result.Value?.TotalDebits:N2}");
        }

        Assert.True(result.IsSuccess, $"Expected success but got: {result.Error}");
        Assert.NotNull(result.Value);
        Assert.Equal(_testNuban, result.Value.AccountNumber);
    }

    [SkippableFact]
    public async Task GetStatementAsync_TransactionsHaveCorrectStructure()
    {
        SkipIfNotConfigured();

        var fromDate = DateTime.UtcNow.AddMonths(-1);
        var toDate = DateTime.UtcNow;

        var result = await _service!.GetStatementAsync(_testNuban, fromDate, toDate);

        Assert.True(result.IsSuccess, $"Expected success but got: {result.Error}");
        
        if (result.Value!.Transactions.Any())
        {
            var tx = result.Value.Transactions.First();
            _output.WriteLine($"Sample transaction: ID={tx.TransactionId}, Date={tx.Date}, Amount={tx.Amount:N2}, Type={tx.Type}");
            
            Assert.NotNull(tx.TransactionId);
            Assert.True(tx.Amount > 0);
            Assert.True(tx.Type == TransactionType.Credit || tx.Type == TransactionType.Debit);
        }
        else
        {
            _output.WriteLine("No transactions found in the period");
        }
    }

    #endregion

    #region Error Handling

    [SkippableFact]
    public async Task GetCustomerByIdAsync_ReturnsNotSupported()
    {
        SkipIfNotConfigured();

        var result = await _service!.GetCustomerByIdAsync("12345");

        Assert.False(result.IsSuccess);
        Assert.Contains("not supported", result.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task GetAccountBalanceAsync_ReturnsNotSupported()
    {
        SkipIfNotConfigured();

        var result = await _service!.GetAccountBalanceAsync(_testNuban);

        Assert.False(result.IsSuccess);
        Assert.Contains("not supported", result.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task CreateLoanAsync_ReturnsManualProcess()
    {
        SkipIfNotConfigured();

        var request = new CreateLoanRequest(
            CustomerId: "1643",
            AccountNumber: _testNuban,
            ProductCode: "CORP001",
            PrincipalAmount: 10000000m,
            TenorMonths: 12,
            InterestRatePerAnnum: 15m,
            ExpectedDisbursementDate: DateTime.UtcNow.AddDays(7),
            RepaymentFrequency: "Monthly",
            IdempotencyKey: Guid.NewGuid().ToString()
        );

        var result = await _service!.CreateLoanAsync(request);

        Assert.False(result.IsSuccess);
        Assert.Contains("manually", result.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Fineract Loan Booking

    private void SkipIfFineractNotConfigured()
    {
        Skip.If(string.IsNullOrEmpty(_fineractSettings.BaseUrl),   "FineractDirect:BaseUrl not configured");
        Skip.If(string.IsNullOrEmpty(_fineractSettings.Username),  "FineractDirect:Username not configured");
        Skip.If(_fineractTestClientId <= 0,                        "FineractDirect:TestClientId not configured");
        Skip.If(_fineractTestProductId <= 0,                       "FineractDirect:TestProductId not configured");
        Skip.If(_fineractTestPrincipal <= 0,                       "FineractDirect:TestPrincipal not configured");
        Skip.If(_fineractTestTenorMonths <= 0,                     "FineractDirect:TestTenorMonths not configured");
        Skip.If(string.IsNullOrEmpty(_fineractTestRepaymentAccount),"FineractDirect:TestRepaymentAccountNumber not configured");
    }

    /// <summary>
    /// Live end-to-end test for BookApprovedLoanAsync.
    /// Creates, approves, and disburses a loan in the configured Fineract environment.
    ///
    /// ⚠️  THIS TEST WRITES DATA TO FINERACT. Run only against a sandbox/test tenant.
    ///
    /// Required in appsettings.test.json (or environment variables):
    ///   FineractDirect:BaseUrl                  — e.g. https://tpapi.bankofagriculture.com/core_banking/api/v1
    ///   FineractDirect:Username                 — Fineract username
    ///   FineractDirect:Password                 — Fineract password
    ///   FineractDirect:TenantId                 — e.g. bankofagriculture
    ///   FineractDirect:TestClientId             — existing Fineract client ID (long)
    ///   FineractDirect:TestProductId            — NAMP loan product ID (int)
    ///   FineractDirect:TestPrincipal            — loan amount, e.g. 500000
    ///   FineractDirect:TestTenorMonths          — e.g. 12
    ///   FineractDirect:TestInterestRatePerAnnum — e.g. 9
    ///   FineractDirect:TestRepaymentAccountNumber — BOA savings account number
    /// </summary>
    [SkippableFact]
    public async Task BookApprovedLoanAsync_WithValidRequest_BooksApprovesAndDisburses()
    {
        SkipIfFineractNotConfigured();

        var valueDate = DateTime.UtcNow.Date;
        var request = new FineractLoanBookingRequest(
            ClientId:                _fineractTestClientId,
            ProductId:               _fineractTestProductId,
            Principal:               _fineractTestPrincipal,
            TenorMonths:             _fineractTestTenorMonths,
            InterestRatePerAnnum:    _fineractTestInterestRatePerAnnum > 0 ? _fineractTestInterestRatePerAnnum : 9m,
            ValueDate:               valueDate,
            RepaymentAccountNumber:  _fineractTestRepaymentAccount,
            DisburseToSavings:       false
        );

        _output.WriteLine("=== Fineract Loan Booking ===");
        _output.WriteLine($"ClientId:            {request.ClientId}");
        _output.WriteLine($"ProductId:           {request.ProductId}");
        _output.WriteLine($"Principal:           {request.Principal:N2}");
        _output.WriteLine($"TenorMonths:         {request.TenorMonths}");
        _output.WriteLine($"InterestRate (p.a.): {request.InterestRatePerAnnum:N2}%");
        _output.WriteLine($"ValueDate:           {request.ValueDate:yyyy-MM-dd}");
        _output.WriteLine($"RepaymentAccount:    {request.RepaymentAccountNumber}");

        var result = await _fineractService!.BookApprovedLoanAsync(request);

        _output.WriteLine($"\nResult: IsSuccess={result.IsSuccess}, Error={result.Error}");

        if (result.IsSuccess)
        {
            _output.WriteLine($"LoanId:            {result.Value.LoanId}");
            _output.WriteLine($"LoanAccountNumber: {result.Value.LoanAccountNumber}");
            _output.WriteLine($"Booked:            {result.Value.Booked}");
            _output.WriteLine($"Approved:          {result.Value.Approved}");
            _output.WriteLine($"Disbursed:         {result.Value.Disbursed}");
            _output.WriteLine($"Status:            {result.Value.Status}");
        }

        Assert.True(result.IsSuccess, $"BookApprovedLoanAsync failed: {result.Error}");
        Assert.True(result.Value.LoanId > 0, "Expected a positive LoanId");
        Assert.False(string.IsNullOrWhiteSpace(result.Value.LoanAccountNumber), "Expected a non-empty LoanAccountNumber");
        Assert.True(result.Value.Booked,    "Expected Booked = true");
        Assert.True(result.Value.Approved,  "Expected Approved = true");
        Assert.True(result.Value.Disbursed, "Expected Disbursed = true");
    }

    /// <summary>
    /// Verifies that the product catalogue is reachable and the configured test product exists.
    /// A safe read-only check to run before attempting the destructive booking test.
    /// </summary>
    /// <summary>
    /// Read-only (calculateLoanSchedule computes and stores nothing). BOA's amortisation workbook example
    /// for CRMSQA#5, at one ten-thousandth of its ₦9bn: ₦900,000 at 9% a year, 9 months with 6 months' grace, grace interest paid with the first
    /// repayment, then equal monthly instalments, disbursed 1 June 2026. Runs it through core banking's
    /// calculator on each monthly product without charges, until one accepts it, and prints the schedule
    /// beside the product's day-count settings.
    /// </summary>
    [SkippableFact]
    public async Task WorkbookExample_ThroughCoreBankingCalculator()
    {
        Skip.If(_fineractHttpClient is null || _fineractTestClientId <= 0, "FineractDirect or TestClientId not configured");

        var catalogue = await _fineractService!.GetLoanProductsAsync(activeOnly: false);
        Assert.True(catalogue.IsSuccess, catalogue.Error);

        foreach (var listed in catalogue.Value.Where(p => p.RepaymentFrequencyType.StartsWith("Month", StringComparison.OrdinalIgnoreCase)))
        {
            var product = await _fineractService.GetLoanProductAsync(listed.Id);
            if (product.IsFailure || product.Value.ProductCharges.Count > 0)
                continue;
            var monthlyRate = product.Value.InterestRateFrequencyType.Contains("month", StringComparison.OrdinalIgnoreCase);

            var body = new Dictionary<string, object>
            {
                ["dateFormat"] = "dd MMMM yyyy", ["locale"] = "en",
                ["clientId"] = _fineractTestClientId, ["productId"] = listed.Id, ["loanType"] = "individual",
                ["principal"] = 900_000m, // ₦9bn is above every sandbox product's range; schedules scale with the amount
                ["loanTermFrequency"] = 9, ["loanTermFrequencyType"] = 2,
                ["numberOfRepayments"] = 9, ["repaymentEvery"] = 1, ["repaymentFrequencyType"] = 2,
                // 9% a year, in the frequency the product takes its rate in (as booking sends it).
                ["interestRatePerPeriod"] = monthlyRate ? 0.75m : 9m, ["interestRateFrequencyType"] = monthlyRate ? 2 : 3,
                ["amortizationType"] = 1, ["interestType"] = 0, ["interestCalculationPeriodType"] = 1,
                ["graceOnPrincipalPayment"] = 6, ["graceOnInterestPayment"] = 6,
                ["transactionProcessingStrategyId"] = listed.TransactionProcessingStrategyId,
                ["expectedDisbursementDate"] = "01 June 2026", ["submittedOnDate"] = "01 June 2026"
            };

            var response = await _fineractHttpClient!.PostAsJsonAsync("loans?command=calculateLoanSchedule", body);
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                var reasons = text;
                try
                {
                    using var error = System.Text.Json.JsonDocument.Parse(text);
                    if (error.RootElement.TryGetProperty("errors", out var errors))
                        reasons = string.Join(" | ", errors.EnumerateArray().Select(e => e.GetProperty("developerMessage").GetString()));
                }
                catch (System.Text.Json.JsonException) { }
                _output.WriteLine($"[{listed.Id}] {listed.Name}: refused ({(int)response.StatusCode}) {reasons}");
                continue;
            }

            var raw = await (await _fineractHttpClient.GetAsync($"loanproducts/{listed.Id}")).Content.ReadAsStringAsync();
            using var productJson = System.Text.Json.JsonDocument.Parse(raw);
            string Setting(string name) => productJson.RootElement.TryGetProperty(name, out var e)
                ? (e.ValueKind == System.Text.Json.JsonValueKind.Object && e.TryGetProperty("value", out var v) ? v.ToString() : e.ToString()) : "-";
            _output.WriteLine($"[{listed.Id}] {listed.Name}: daysInYear={Setting("daysInYearType")}, daysInMonth={Setting("daysInMonthType")}, " +
                $"strategy={Setting("transactionProcessingStrategyName")}, digits={(productJson.RootElement.TryGetProperty("currency", out var c) && c.TryGetProperty("decimalPlaces", out var d) ? d.ToString() : "-")}");

            using var schedule = System.Text.Json.JsonDocument.Parse(text);
            _output.WriteLine($"  totalInterest={schedule.RootElement.GetProperty("totalInterestCharged")} totalRepayment={schedule.RootElement.GetProperty("totalRepaymentExpected")}");
            foreach (var p in schedule.RootElement.GetProperty("periods").EnumerateArray())
            {
                if (!p.TryGetProperty("period", out var n) || n.ValueKind != System.Text.Json.JsonValueKind.Number) continue;
                var due = p.GetProperty("dueDate");
                _output.WriteLine($"  #{n} {due[0]}-{due[1]:D2}-{due[2]:D2} principal={p.GetProperty("principalDue")} " +
                    $"interest={p.GetProperty("interestDue")} total={p.GetProperty("totalDueForPeriod")} balance={p.GetProperty("principalLoanBalanceOutstanding")}");
            }
            return;
        }

        _output.WriteLine("No monthly product without charges accepted the workbook example.");
    }

    /// <summary>
    /// Read-only (calculateLoanSchedule computes and stores nothing). BOA's workbook example for CRMSQA#5,
    /// ₦9bn at 9% a year disbursed 1 June 2026, on the RH-SHF product (CRMS_RHSHF_PRODUCT_ID): first as the
    /// product is set up (one repayment after 9 months), then on the workbook's terms (9 monthly periods,
    /// 6 of them grace, grace interest paid with the first repayment).
    /// </summary>
    [SkippableFact]
    public async Task WorkbookExample_OnTheRhshfProduct()
    {
        var productId = int.TryParse(Environment.GetEnvironmentVariable("CRMS_RHSHF_PRODUCT_ID"), out var id) ? id : 0;
        Skip.If(_fineractHttpClient is null || _fineractTestClientId <= 0 || productId <= 0,
            "FineractDirect, TestClientId or CRMS_RHSHF_PRODUCT_ID not configured");

        var product = await _fineractService!.GetLoanProductAsync(productId);
        Assert.True(product.IsSuccess, product.Error);
        var monthlyRate = product.Value.InterestRateFrequencyType.Contains("month", StringComparison.OrdinalIgnoreCase);

        var raw = await (await _fineractHttpClient!.GetAsync($"loanproducts/{productId}")).Content.ReadAsStringAsync();
        using (var p = System.Text.Json.JsonDocument.Parse(raw))
        {
            string S(string name) => p.RootElement.TryGetProperty(name, out var e)
                ? (e.ValueKind == System.Text.Json.JsonValueKind.Object && e.TryGetProperty("value", out var v) ? v.ToString() : e.ToString()) : "-";
            _output.WriteLine($"[{productId}] {product.Value.Name}: daysInYear={S("daysInYearType")}, daysInMonth={S("daysInMonthType")}, " +
                $"interestCalculationPeriod={S("interestCalculationPeriodType")}, strategy={S("transactionProcessingStrategyName")}, " +
                $"recalculation={S("isInterestRecalculationEnabled")}, graceOnArrears={S("graceOnArrearsAgeing")}, " +
                $"repayments {S("minNumberOfRepayments")} to {S("maxNumberOfRepayments")}, overrides={S("allowAttributeOverrides")}");
        }

        async Task Run(string title, int repayments, int every, int? grace)
        {
            var body = new Dictionary<string, object>
            {
                ["dateFormat"] = "dd MMMM yyyy", ["locale"] = "en",
                ["clientId"] = _fineractTestClientId, ["productId"] = productId, ["loanType"] = "individual",
                ["principal"] = 9_000_000_000m,
                ["loanTermFrequency"] = 9, ["loanTermFrequencyType"] = 2,
                ["numberOfRepayments"] = repayments, ["repaymentEvery"] = every, ["repaymentFrequencyType"] = 2,
                ["interestRatePerPeriod"] = monthlyRate ? 0.75m : 9m, ["interestRateFrequencyType"] = monthlyRate ? 2 : 3,
                ["amortizationType"] = 1, ["interestType"] = 0, ["interestCalculationPeriodType"] = 1,
                ["transactionProcessingStrategyId"] = product.Value.TransactionProcessingStrategyId,
                ["expectedDisbursementDate"] = "01 June 2026", ["submittedOnDate"] = "01 June 2026"
            };
            if (grace is { } g)
            {
                body["graceOnPrincipalPayment"] = g;
                body["graceOnInterestPayment"] = g;
            }

            var response = await _fineractHttpClient!.PostAsJsonAsync("loans?command=calculateLoanSchedule", body);
            var text = await response.Content.ReadAsStringAsync();
            _output.WriteLine($"== {title}");
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            if (!response.IsSuccessStatusCode)
            {
                var reasons = doc.RootElement.TryGetProperty("errors", out var errors)
                    ? string.Join(" | ", errors.EnumerateArray().Select(e => e.GetProperty("developerMessage").GetString()))
                    : text;
                _output.WriteLine($"  refused ({(int)response.StatusCode}): {reasons}");
                return;
            }
            _output.WriteLine($"  totalInterest={doc.RootElement.GetProperty("totalInterestCharged")} totalRepayment={doc.RootElement.GetProperty("totalRepaymentExpected")}");
            foreach (var period in doc.RootElement.GetProperty("periods").EnumerateArray())
            {
                if (!period.TryGetProperty("period", out var n) || n.ValueKind != System.Text.Json.JsonValueKind.Number) continue;
                var due = period.GetProperty("dueDate");
                _output.WriteLine($"  #{n} {due[0]}-{due[1].GetInt32():D2}-{due[2].GetInt32():D2} days={period.GetProperty("daysInPeriod")} " +
                    $"principal={period.GetProperty("principalDue")} interest={period.GetProperty("interestDue")} " +
                    $"total={period.GetProperty("totalDueForPeriod")} balance={period.GetProperty("principalLoanBalanceOutstanding")}");
            }
        }

        await Run("As the product is set up: one repayment after 9 months", repayments: 1, every: 9, grace: null);
        await Run("Workbook terms: 9 monthly periods, 6 of them grace", repayments: 9, every: 1, grace: 6);
    }

    /// <summary>
    /// Read-only (calculateLoanSchedule computes and stores nothing). The PM's reference example for CRMSQA#8:
    /// ₦1,000,000 at 12% a year, 12 equal monthly instalments, declining balance, no grace or fees. Independently
    /// calculated as ₦88,848.79 a month with a final instalment of ₦88,848.76 and total interest ₦66,185.45.
    /// Runs it on each monthly product without charges until one accepts it, and prints the schedule beside the
    /// product's day-count settings, since those decide whether core banking reproduces the textbook figures.
    /// </summary>
    [SkippableFact]
    public async Task PmReferenceExample_ThroughCoreBankingCalculator()
    {
        Skip.If(_fineractHttpClient is null || _fineractTestClientId <= 0, "FineractDirect or TestClientId not configured");

        var catalogue = await _fineractService!.GetLoanProductsAsync(activeOnly: false);
        Assert.True(catalogue.IsSuccess, catalogue.Error);
        var accepted = 0;

        foreach (var listed in catalogue.Value.Where(p => p.RepaymentFrequencyType.StartsWith("Month", StringComparison.OrdinalIgnoreCase)))
        {
            var product = await _fineractService.GetLoanProductAsync(listed.Id);
            if (product.IsFailure || product.Value.ProductCharges.Count > 0)
                continue;
            var monthlyRate = product.Value.InterestRateFrequencyType.Contains("month", StringComparison.OrdinalIgnoreCase);

            var body = new Dictionary<string, object>
            {
                ["dateFormat"] = "dd MMMM yyyy", ["locale"] = "en",
                ["clientId"] = _fineractTestClientId, ["productId"] = listed.Id, ["loanType"] = "individual",
                ["principal"] = 1_000_000m,
                ["loanTermFrequency"] = 12, ["loanTermFrequencyType"] = 2,
                ["numberOfRepayments"] = 12, ["repaymentEvery"] = 1, ["repaymentFrequencyType"] = 2,
                ["interestRatePerPeriod"] = monthlyRate ? 1m : 12m, ["interestRateFrequencyType"] = monthlyRate ? 2 : 3,
                ["amortizationType"] = 1, ["interestType"] = 0, ["interestCalculationPeriodType"] = 1,
                ["transactionProcessingStrategyId"] = listed.TransactionProcessingStrategyId,
                ["expectedDisbursementDate"] = "01 June 2026", ["submittedOnDate"] = "01 June 2026"
            };

            var response = await _fineractHttpClient!.PostAsJsonAsync("loans?command=calculateLoanSchedule", body);
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                var reasons = text;
                try
                {
                    using var error = System.Text.Json.JsonDocument.Parse(text);
                    if (error.RootElement.TryGetProperty("errors", out var errors))
                        reasons = string.Join(" | ", errors.EnumerateArray().Select(e => e.GetProperty("developerMessage").GetString()));
                }
                catch (System.Text.Json.JsonException) { }
                _output.WriteLine($"[{listed.Id}] {listed.Name}: refused ({(int)response.StatusCode}) {reasons}");
                continue;
            }

            var raw = await (await _fineractHttpClient.GetAsync($"loanproducts/{listed.Id}")).Content.ReadAsStringAsync();
            using var productJson = System.Text.Json.JsonDocument.Parse(raw);
            string Setting(string name) => productJson.RootElement.TryGetProperty(name, out var e)
                ? (e.ValueKind == System.Text.Json.JsonValueKind.Object && e.TryGetProperty("value", out var v) ? v.ToString() : e.ToString()) : "-";
            _output.WriteLine($"[{listed.Id}] {listed.Name}: daysInYear={Setting("daysInYearType")}, daysInMonth={Setting("daysInMonthType")}, " +
                $"interestCalculationPeriod={Setting("interestCalculationPeriodType")}, recalculation={Setting("isInterestRecalculationEnabled")}, " +
                $"digits={(productJson.RootElement.TryGetProperty("currency", out var c) && c.TryGetProperty("decimalPlaces", out var d) ? d.ToString() : "-")}, " +
                $"inMultiplesOf={(productJson.RootElement.TryGetProperty("currency", out var c2) && c2.TryGetProperty("inMultiplesOf", out var m) ? m.ToString() : "-")}, " +
                $"installmentInMultiplesOf={Setting("installmentAmountInMultiplesOf")}");

            using var schedule = System.Text.Json.JsonDocument.Parse(text);
            _output.WriteLine($"  totalInterest={schedule.RootElement.GetProperty("totalInterestCharged")} totalRepayment={schedule.RootElement.GetProperty("totalRepaymentExpected")}");
            foreach (var p in schedule.RootElement.GetProperty("periods").EnumerateArray())
            {
                if (!p.TryGetProperty("period", out var n) || n.ValueKind != System.Text.Json.JsonValueKind.Number) continue;
                var due = p.GetProperty("dueDate");
                _output.WriteLine($"  #{n} {due[0]}-{due[1].GetInt32():D2}-{due[2].GetInt32():D2} days={p.GetProperty("daysInPeriod")} " +
                    $"principal={p.GetProperty("principalDue")} interest={p.GetProperty("interestDue")} " +
                    $"total={p.GetProperty("totalDueForPeriod")} balance={p.GetProperty("principalLoanBalanceOutstanding")}");
            }
            accepted++;
        }

        // Every product that accepts it, not just the first: instalment rounding is a product setting, and
        // only a product without it can reproduce the textbook figures to the kobo.
        if (accepted == 0)
            _output.WriteLine("No monthly product without charges accepted the PM's example.");
    }

    /// <summary>Read-only. Products shaped like RH-SHF's: one repayment, monthly interval of several months.</summary>
    [SkippableFact]
    public async Task ListSinglePaymentProducts()
    {
        Skip.If(_fineractService is null, "FineractDirect not configured");
        var catalogue = await _fineractService!.GetLoanProductsAsync(activeOnly: false);
        Assert.True(catalogue.IsSuccess, catalogue.Error);
        foreach (var p in catalogue.Value.Where(p => p.DefaultNumberOfRepayments == 1))
            _output.WriteLine($"  [{p.Id}] {p.Name}: 1 repayment every {p.RepaymentEvery} {p.RepaymentFrequencyType}, " +
                $"{p.AnnualInterestRate}% a year ({p.InterestType}, {p.AmortizationType}), principal {p.MinPrincipal:N0} to {p.MaxPrincipal:N0}, active={p.IsActive}");
    }

    /// <summary>Read-only. For each BOA account in CRMS_ACCOUNTS_TO_CHECK (comma-separated), whether core
    /// banking knows it and which office it belongs to — what branch resolution on submission needs.</summary>
    [SkippableFact]
    public async Task GetNampBoaAccountAsync_AccountsToCheck()
    {
        var accounts = (Environment.GetEnvironmentVariable("CRMS_ACCOUNTS_TO_CHECK") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Skip.If(string.IsNullOrEmpty(_fineractSettings.BaseUrl), "FineractDirect:BaseUrl not configured");
        Skip.If(accounts.Length == 0, "CRMS_ACCOUNTS_TO_CHECK not set");

        foreach (var account in accounts)
        {
            var found = await _fineractService!.GetNampBoaAccountAsync(account);
            if (found.IsFailure)
            {
                _output.WriteLine($"  {account}: NOT FOUND — {found.Error}");
                continue;
            }
            var client = await _fineractService.GetClientByIdAsync(found.Value.ClientId);
            _output.WriteLine($"  {account}: client {found.Value.ClientId}, office " +
                (client.IsSuccess ? $"'{client.Value.OfficeName}'" : $"unknown ({client.Error})"));
        }
    }

    /// <summary>Read-only. Every transaction type the gateway sends, and whether reading only "Deposit" as
    /// money in agrees with the running balance it sends beside each row.</summary>
    [SkippableFact]
    public async Task GetStatementAsync_CreditDebitAgreesWithRunningBalance()
    {
        Skip.If(_service is null, "CoreBanking not configured");
        Skip.If(string.IsNullOrEmpty(_testNuban), "CoreBanking test NUBAN not configured");

        var result = await _service!.GetStatementAsync(_testNuban, DateTime.UtcNow.AddMonths(-24), DateTime.UtcNow);
        Assert.True(result.IsSuccess, result.Error);

        var rows = result.Value.Transactions;
        _output.WriteLine($"{rows.Count} transactions on {_testNuban}");
        var disagreements = 0;
        for (var i = 1; i < rows.Count; i++)
        {
            var movement = rows[i].RunningBalance - rows[i - 1].RunningBalance;
            var expected = rows[i].Type == CRMS.Domain.Interfaces.TransactionType.Credit ? rows[i].Amount : -rows[i].Amount;
            if (movement != expected)
            {
                disagreements++;
                if (disagreements <= 10)
                    _output.WriteLine($"  row {i}: read as {rows[i].Type} {rows[i].Amount:N2}, balance moved {movement:N2} — \"{rows[i].Description}\"");
            }
        }
        _output.WriteLine($"Rows where credit/debit disagrees with the balance movement: {disagreements}");
    }

    /// <summary>Read-only. The test loan's arrears flag, overdue amount and per-instalment paid amounts
    /// come through under the names the CRMS reads.</summary>
    [SkippableFact]
    public async Task GetLoanDetailAsync_ReadsArrearsAndPaidAmounts()
    {
        Skip.If(string.IsNullOrEmpty(_fineractSettings.BaseUrl), "FineractDirect:BaseUrl not configured");
        Skip.If(_fineractTestLoanId <= 0, "FineractDirect:TestLoanId not configured");

        var result = await _fineractService!.GetLoanDetailAsync(_fineractTestLoanId);

        Assert.True(result.IsSuccess, result.Error);
        var loan = result.Value;
        _output.WriteLine($"Loan {loan.Id} {loan.Status}: inArrears={loan.InArrears}, totalOverdue={loan.Summary.TotalOverdue:N2}, " +
            $"overdueSince={loan.Summary.OverdueSince:dd MMM yyyy}, totalRepaid={loan.Summary.TotalRepayment:N2}");
        foreach (var p in loan.RepaymentSchedule.Take(4))
            _output.WriteLine($"  #{p.Period} {p.DueDate:dd MMM yyyy} due={p.TotalDue:N2} paid={p.TotalPaid:N2} " +
                $"(principal {p.PrincipalPaid:N2}, interest {p.InterestPaid:N2}) complete={p.Complete}");
    }

    /// <summary>Read-only (calculateLoanSchedule computes and stores nothing). The preview of the
    /// configured test loan comes from core banking, not the CRMS's estimate.</summary>
    [SkippableFact]
    public async Task PreviewBookingScheduleAsync_IsCalculatedByCoreBanking()
    {
        Skip.If(string.IsNullOrEmpty(_fineractSettings.BaseUrl), "FineractDirect:BaseUrl not configured");
        Skip.If(_fineractTestClientId <= 0 || _fineractTestProductId <= 0, "FineractDirect:TestClientId/TestProductId not configured");

        var result = await _fineractService!.PreviewBookingScheduleAsync(new LoanSchedulePreviewRequest(
            _fineractTestClientId, _fineractTestProductId, _fineractTestPrincipal, _fineractTestTenorMonths,
            _fineractTestInterestRatePerAnnum, DateTime.Today.AddDays(14)));

        Assert.True(result.IsSuccess, result.Error);
        _output.WriteLine($"FromCoreBanking={result.Value.FromCoreBanking}, interest={result.Value.TotalInterest:N2}, " +
            $"fees={result.Value.TotalFees:N2}, repayable={result.Value.TotalRepayment:N2}, instalments={result.Value.Installments.Count}");
        foreach (var i in result.Value.Installments.Take(3))
            _output.WriteLine($"  #{i.PeriodNumber} {i.DueDate:dd MMM yyyy} principal={i.PrincipalDue:N2} interest={i.InterestDue:N2} total={i.TotalDue:N2}");
        Assert.True(result.Value.FromCoreBanking, "the preview fell back to the CRMS estimate — see the log for core banking's reason");
    }

    /// <summary>Read-only. Lists every product's charges as the catalogue and the single-product read
    /// each give them: core banking only fills charges on the single read.</summary>
    [SkippableFact]
    public async Task GetLoanProductAsync_ReadsChargesTheCatalogueLeavesOut()
    {
        Skip.If(string.IsNullOrEmpty(_fineractSettings.BaseUrl), "FineractDirect:BaseUrl not configured");

        var catalogue = await _fineractService!.GetLoanProductsAsync(activeOnly: false);
        Assert.True(catalogue.IsSuccess, $"GetLoanProductsAsync failed: {catalogue.Error}");

        foreach (var listed in catalogue.Value)
        {
            var single = await _fineractService.GetLoanProductAsync(listed.Id);
            Assert.True(single.IsSuccess, $"GetLoanProductAsync({listed.Id}) failed: {single.Error}");
            _output.WriteLine($"  [{listed.Id}] {listed.Name}: list={listed.ProductCharges.Count} charges, single={single.Value.ProductCharges.Count} — " +
                string.Join("; ", single.Value.ProductCharges.Select(c => $"{c.Name} {c.Amount} {c.CalculationType} at {c.TimeType}")));
        }
    }

    [SkippableFact]
    public async Task GetLoanProductsAsync_ConfiguredProductExists()
    {
        Skip.If(string.IsNullOrEmpty(_fineractSettings.BaseUrl), "FineractDirect:BaseUrl not configured");
        Skip.If(_fineractTestProductId <= 0, "FineractDirect:TestProductId not configured");

        var result = await _fineractService!.GetLoanProductsAsync(activeOnly: false);

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");

        Assert.True(result.IsSuccess, $"GetLoanProductsAsync failed: {result.Error}");
        Assert.NotNull(result.Value);
        Assert.NotEmpty(result.Value);

        _output.WriteLine($"Total products returned: {result.Value.Count}");
        foreach (var p in result.Value)
            _output.WriteLine($"  [{p.Id}] {p.Name} — {p.AnnualInterestRate:N2}% p.a., active={p.IsActive}");

        var testProduct = result.Value.FirstOrDefault(p => p.Id == _fineractTestProductId);
        Assert.NotNull(testProduct);
        _output.WriteLine($"\nTest product found: [{testProduct!.Id}] {testProduct.Name} — {testProduct.AnnualInterestRate:N2}% p.a.");
    }

    /// <summary>
    /// Fetches full loan detail (repayment schedule + summary) for an existing Fineract loan.
    /// Read-only — does not modify any data.
    ///
    /// Required in appsettings.test.json (or environment variables):
    ///   FineractDirect:BaseUrl     — e.g. https://tpapi.bankofagriculture.com/core_banking/api/v1
    ///   FineractDirect:Username    — Fineract username
    ///   FineractDirect:Password    — Fineract password
    ///   FineractDirect:TenantId    — e.g. bankofagriculture
    ///   FineractDirect:TestLoanId  — ID of an existing loan (long), e.g. 42
    /// </summary>
    [SkippableFact]
    public async Task GetLoanDetailAsync_WithValidLoanId_ReturnsDetailWithSchedule()
    {
        Skip.If(string.IsNullOrEmpty(_fineractSettings.BaseUrl), "FineractDirect:BaseUrl not configured");
        Skip.If(string.IsNullOrEmpty(_fineractSettings.Username), "FineractDirect:Username not configured");
        Skip.If(_fineractTestLoanId <= 0, "FineractDirect:TestLoanId not configured");

        _output.WriteLine($"=== Get Loan Detail (LoanId: {_fineractTestLoanId}) ===");

        var result = await _fineractService!.GetLoanDetailAsync(_fineractTestLoanId);

        _output.WriteLine($"Result: IsSuccess={result.IsSuccess}, Error={result.Error}");

        Assert.True(result.IsSuccess, $"GetLoanDetailAsync failed: {result.Error}");
        Assert.NotNull(result.Value);

        var loan = result.Value;

        _output.WriteLine($"\n--- Loan Header ---");
        _output.WriteLine($"  Account No:        {loan.AccountNo}");
        _output.WriteLine($"  Product:           {loan.ProductName}");
        _output.WriteLine($"  Status:            {loan.Status} (code={loan.StatusCode})");
        _output.WriteLine($"  Principal:         ₦{loan.Principal:N2}");
        _output.WriteLine($"  Approved Principal:₦{loan.ApprovedPrincipal:N2}");
        _output.WriteLine($"  Interest Rate:     {loan.InterestRate:N2}% p.a.");
        _output.WriteLine($"  Repayments:        {loan.NumberOfRepayments}");
        _output.WriteLine($"  Disbursement Date: {loan.DisbursementDate:yyyy-MM-dd}");
        _output.WriteLine($"  Maturity Date:     {loan.MaturityDate:yyyy-MM-dd}");

        _output.WriteLine($"\n--- Summary ---");
        _output.WriteLine($"  Total Expected:    ₦{loan.Summary.TotalExpectedRepayment:N2}");
        _output.WriteLine($"  Total Repaid:      ₦{loan.Summary.TotalRepayment:N2}");
        _output.WriteLine($"  Total Outstanding: ₦{loan.Summary.TotalOutstanding:N2}");
        _output.WriteLine($"  Principal Paid:    ₦{loan.Summary.PrincipalPaid:N2}");
        _output.WriteLine($"  Principal Outstd:  ₦{loan.Summary.PrincipalOutstanding:N2}");
        _output.WriteLine($"  Interest Charged:  ₦{loan.Summary.InterestCharged:N2}");
        _output.WriteLine($"  Interest Paid:     ₦{loan.Summary.InterestPaid:N2}");
        _output.WriteLine($"  Interest Outstd:   ₦{loan.Summary.InterestOutstanding:N2}");
        if (loan.Summary.PenaltyChargesOutstanding > 0)
            _output.WriteLine($"  ⚠ Penalty Outstd: ₦{loan.Summary.PenaltyChargesOutstanding:N2}");

        _output.WriteLine($"\n--- Repayment Schedule ({loan.RepaymentSchedule.Count} rows) ---");
        foreach (var p in loan.RepaymentSchedule)
        {
            if (p.Period == 0) continue; // disbursement row, not a repayment
            var flag = p.Complete ? "✓" : p.DueDate < DateTime.UtcNow ? "⚠" : " ";
            _output.WriteLine(
                $"  [{flag}] #{p.Period:D2} {p.DueDate:yyyy-MM-dd}  " +
                $"Due=₦{p.TotalDue:N0}  Paid=₦{p.TotalPaid:N0}  Outstd=₦{p.TotalOutstanding:N0}");
        }

        // Structural assertions
        Assert.False(string.IsNullOrWhiteSpace(loan.AccountNo), "AccountNo should not be empty");
        Assert.False(string.IsNullOrWhiteSpace(loan.ProductName), "ProductName should not be empty");
        Assert.False(string.IsNullOrWhiteSpace(loan.Status), "Status should not be empty");
        Assert.True(loan.Principal > 0, "Principal should be positive");
        Assert.True(loan.NumberOfRepayments > 0, "NumberOfRepayments should be positive");

        // Summary sanity checks
        Assert.True(loan.Summary.PrincipalDisbursed >= 0);
        Assert.True(loan.Summary.TotalOutstanding >= 0);
        Assert.True(loan.Summary.TotalOutstanding <= loan.Summary.TotalExpectedRepayment,
            "Outstanding cannot exceed total expected repayment");

        // Schedule
        Assert.NotEmpty(loan.RepaymentSchedule);
        var repaymentRows = loan.RepaymentSchedule.Where(p => p.Period > 0).ToList();
        Assert.NotEmpty(repaymentRows);
        Assert.All(repaymentRows, p => Assert.True(p.TotalDue >= 0));
        Assert.All(repaymentRows, p => Assert.True(p.TotalPaid >= 0));
        Assert.All(repaymentRows, p => Assert.True(p.TotalOutstanding >= 0));
    }

    #endregion

    #region End-to-End Flow

    [SkippableFact]
    public async Task FullCorporateLookupFlow_ReturnsCompleteData()
    {
        SkipIfNotConfigured();

        _output.WriteLine("=== Full Corporate Lookup Flow ===");

        // Step 1: Get customer info
        _output.WriteLine("\n1. Getting customer info...");
        var customerResult = await _service!.GetCustomerByAccountNumberAsync(_testNuban);
        Assert.True(customerResult.IsSuccess, $"Customer lookup failed: {customerResult.Error}");
        _output.WriteLine($"   Customer: {customerResult.Value?.FullName} ({customerResult.Value?.CustomerType})");

        // Step 2: Get corporate info
        _output.WriteLine("\n2. Getting corporate info...");
        var corpResult = await _service.GetCorporateInfoAsync(_testNuban);
        Assert.True(corpResult.IsSuccess, $"Corporate lookup failed: {corpResult.Error}");
        _output.WriteLine($"   Company: {corpResult.Value?.CompanyName}");
        _output.WriteLine($"   RC Number: {corpResult.Value?.RegistrationNumber}");

        // Step 3: Get signatories
        _output.WriteLine("\n3. Getting signatories...");
        var sigResult = await _service.GetSignatoriesAsync(_testNuban);
        Assert.True(sigResult.IsSuccess, $"Signatories lookup failed: {sigResult.Error}");
        _output.WriteLine($"   Signatories: {sigResult.Value?.Count}");

        // Step 4: Get directors
        _output.WriteLine("\n4. Getting directors...");
        var dirResult = await _service.GetDirectorsAsync(customerResult.Value!.CustomerId);
        Assert.True(dirResult.IsSuccess, $"Directors lookup failed: {dirResult.Error}");
        _output.WriteLine($"   Directors: {dirResult.Value?.Count}");

        // Step 5: Get statement
        _output.WriteLine("\n5. Getting 3-month statement...");
        var stmtResult = await _service.GetStatementAsync(_testNuban, DateTime.UtcNow.AddMonths(-3), DateTime.UtcNow);
        Assert.True(stmtResult.IsSuccess, $"Statement lookup failed: {stmtResult.Error}");
        _output.WriteLine($"   Transactions: {stmtResult.Value?.Transactions.Count}");
        _output.WriteLine($"   Credits: {stmtResult.Value?.TotalCredits:N2}");
        _output.WriteLine($"   Debits: {stmtResult.Value?.TotalDebits:N2}");

        _output.WriteLine("\n=== Flow Complete ===");
    }

    #endregion

    #region FindClientsAsync (POST /tp/clients/find)

    [SkippableFact]
    public async Task FindClientsAsync_ByExternalId_ReturnsClientWithAccounts()
    {
        SkipIfFineractNotConfigured();
        Skip.If(string.IsNullOrEmpty(_fineractTestClientExternalId), "FineractDirect:TestClientExternalId not configured");

        var result = await _fineractService!.FindClientsAsync(new FineractClientSearch(ExternalId: _fineractTestClientExternalId));

        Assert.True(result.IsSuccess, $"Expected success but got: {result.Error}");
        var client = Assert.Single(result.Value!);
        _output.WriteLine($"Client {client.Id} {client.DisplayName} status={client.Status} active={client.Active} activated={client.ActivatedOn:yyyy-MM-dd} dob={client.DateOfBirth:yyyy-MM-dd} gender={client.Gender} type={client.ClientType} kyc={client.KycLevel} office={client.OfficeName} accounts={client.SavingsAccounts.Count}");
        Assert.Equal(_fineractTestClientExternalId, client.ExternalId);
        Assert.True(client.Id > 0);
        Assert.False(string.IsNullOrWhiteSpace(client.DisplayName));
        Assert.NotNull(client.ActivatedOn);
        Assert.NotEmpty(client.SavingsAccounts);
        foreach (var a in client.SavingsAccounts)
        {
            _output.WriteLine($"  account {a.Id} no={a.AccountNo} ext={a.ExternalId} product={a.ProductName} balance={a.AccountBalance:N2}");
            Assert.True(a.Id > 0);
            Assert.False(string.IsNullOrWhiteSpace(a.ExternalId));
        }

        // Without the accounts flag the same client comes back bare.
        var bare = await _fineractService.FindClientsAsync(new FineractClientSearch(ExternalId: _fineractTestClientExternalId), includeAccounts: false);
        Assert.True(bare.IsSuccess, bare.Error);
        Assert.Equal(client.Id, Assert.Single(bare.Value!).Id);
        Assert.Empty(bare.Value![0].SavingsAccounts);

        // The accounts the search named are among the ones the full client read lists.
        var full = await _fineractService.GetClientAccountsAsync(client.Id);
        Assert.True(full.IsSuccess, full.Error);
        _output.WriteLine($"Full read: {full.Value!.SavingsAccounts.Count} savings, {full.Value.LoanAccounts.Count} loans");
        foreach (var a in client.SavingsAccounts)
            Assert.Contains(full.Value.SavingsAccounts, s => s.Id == a.Id);
    }

    [SkippableFact]
    public async Task FindClientsAsync_UnknownExternalId_ReturnsEmptyList()
    {
        SkipIfFineractNotConfigured();

        var result = await _fineractService!.FindClientsAsync(new FineractClientSearch(ExternalId: "99999999999"));

        Assert.True(result.IsSuccess, $"Expected an empty success but got: {result.Error}");
        Assert.Empty(result.Value!);
    }

    #endregion
}
