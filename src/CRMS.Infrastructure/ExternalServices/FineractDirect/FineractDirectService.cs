using System.Net.Http.Json;
using System.Text.Json;
using CRMS.Application.Common;
using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.ExternalServices.FineractDirect;

/// <summary>
/// Real Fineract direct API client. Uses Basic Auth + tenant header.
/// Hybrid approach: tries Fineract API first, falls back to in-house calculation.
/// Endpoints:
///   1. POST /loans?command=calculateLoanSchedule — schedule preview
///   2. GET /clients/{clientId}/accounts — all accounts for a client
///   3. GET /loans/{loanId}?associations=repaymentSchedule — loan detail
///   4. POST /tp/clients/find?accounts=true — clients by BVN (externalId), phone, email or NUBAN
/// </summary>
public partial class FineractDirectService : IFineractDirectService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<FineractDirectService> _logger;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly MockFineractDirectService _fallbackCalculator;

    private static readonly int[] ActiveLoanStatusCodes = [300]; // ACTIVE = 300

    public FineractDirectService(
        HttpClient httpClient,
        ILogger<FineractDirectService> logger,
        CRMS.Application.Servicing.IFinancialSwitches? switches = null)
    {
        _httpClient = httpClient;
        _logger = logger;
        _jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        _fallbackCalculator = new MockFineractDirectService(logger, switches);
    }

    public async Task<Result<ProposedRepaymentSchedule>> CalculateRepaymentScheduleAsync(
        ScheduleCalculationRequest request, CancellationToken ct = default)
    {
        // If no Fineract product ID, use in-house calculation directly
        if (request.ProductId <= 0)
        {
            _logger.LogInformation("Fineract: No ProductId provided, using in-house schedule calculation");
            return await _fallbackCalculator.CalculateRepaymentScheduleAsync(request, ct);
        }

        // Try Fineract API first
        var fineractResult = await CalculateViaFineractAsync(request, ct);
        if (fineractResult.IsSuccess)
            return fineractResult;

        // Fall back to in-house calculation
        _logger.LogWarning("Fineract API failed ({Error}), falling back to in-house schedule calculation", fineractResult.Error);
        return await _fallbackCalculator.CalculateRepaymentScheduleAsync(request, ct);
    }

    private async Task<Result<ProposedRepaymentSchedule>> CalculateViaFineractAsync(
        ScheduleCalculationRequest request, CancellationToken ct)
    {
        try
        {
            var loanTermFrequency = request.NumberOfRepayments * request.RepaymentEvery;

            var body = new Dictionary<string, object>
            {
                ["dateFormat"] = "dd MMMM yyyy",
                ["locale"] = "en",
                ["productId"] = request.ProductId,
                ["principal"] = request.Principal,
                ["loanTermFrequency"] = loanTermFrequency,
                ["loanTermFrequencyType"] = request.RepaymentFrequencyType,
                ["numberOfRepayments"] = request.NumberOfRepayments,
                ["repaymentEvery"] = request.RepaymentEvery,
                ["repaymentFrequencyType"] = request.RepaymentFrequencyType,
                ["interestRatePerPeriod"] = request.InterestRatePerPeriod,
                ["interestRateFrequencyType"] = request.InterestRateFrequencyType,
                ["amortizationType"] = request.AmortizationType,
                ["interestType"] = request.InterestType,
                ["interestCalculationPeriodType"] = request.InterestCalculationPeriodType,
                ["expectedDisbursementDate"] = request.ExpectedDisbursementDate.ToString("dd MMMM yyyy"),
                ["transactionProcessingStrategyId"] = request.TransactionProcessingStrategyId,
                ["loanType"] = request.LoanType
            };

            if (request.GraceOnPrincipalPayment.HasValue)
                body["graceOnPrincipalPayment"] = request.GraceOnPrincipalPayment.Value;
            if (request.GraceOnInterestPayment.HasValue)
                body["graceOnInterestPayment"] = request.GraceOnInterestPayment.Value;

            return await PostScheduleAsync(body, ct);
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract calculateLoanSchedule error");
            return Result.Failure<ProposedRepaymentSchedule>($"Core banking error: {ex.Message}");
        }
    }

    public async Task<Result<ProposedRepaymentSchedule>> PreviewBookingScheduleAsync(
        LoanSchedulePreviewRequest request, CancellationToken ct = default)
    {
        FineractLoanProduct? product = null;
        if (request.ProductId > 0)
        {
            var catalogue = await GetLoanProductsAsync(activeOnly: false, ct);
            product = catalogue.IsSuccess ? catalogue.Value.FirstOrDefault(p => p.Id == request.ProductId) : null;
        }

        var terms = product is null
            ? Result.Failure<Dictionary<string, object>>($"Loan product {request.ProductId} could not be read from core banking.")
            : LoanTermsFor(product, request.TenorMonths, request.InterestRatePerAnnum);

        if (terms.IsSuccess && request.ClientId > 0)
        {
            var expected = request.ExpectedDisbursementDate.Date;
            var submitted = expected < DateTime.Today ? expected : DateTime.Today;
            var body = new Dictionary<string, object>
            {
                ["dateFormat"] = "dd MMMM yyyy",
                ["locale"] = "en",
                ["clientId"] = request.ClientId,
                ["productId"] = request.ProductId,
                ["principal"] = request.Principal,
                ["expectedDisbursementDate"] = expected.ToString("dd MMMM yyyy"),
                ["submittedOnDate"] = submitted.ToString("dd MMMM yyyy"),
                ["loanType"] = "individual"
            };
            foreach (var (name, value) in terms.Value)
                body[name] = value;

            var fromCoreBanking = await PostScheduleAsync(body, ct);
            if (fromCoreBanking.IsSuccess)
                return fromCoreBanking;
            _logger.LogWarning("Fineract: schedule preview for product {ProductId}, client {ClientId} failed — using the CRMS estimate: {Error}",
                request.ProductId, request.ClientId, fromCoreBanking.Error);
        }
        else
        {
            _logger.LogInformation("Fineract: schedule preview for product {ProductId} uses the CRMS estimate: {Reason}",
                request.ProductId, terms.IsFailure ? terms.Error : "no core banking customer yet");
        }

        // The estimate follows the product's repayment pattern where it is known, so it is as close to the
        // booked loan as the CRMS can get on its own.
        var every = product is { RepaymentEvery: > 0 } ? product.RepaymentEvery : 1;
        var estimate = new ScheduleCalculationRequest(
            ProductId: 0,
            Principal: request.Principal,
            NumberOfRepayments: Math.Max(1, request.TenorMonths / every),
            RepaymentEvery: every,
            RepaymentFrequencyType: 2,
            InterestRatePerPeriod: request.InterestRatePerAnnum,
            InterestRateFrequencyType: 3,
            AmortizationType: product is null || IsEqualInstallments(product) ? 1 : 0,
            InterestType: product is not null && IsFlat(product) ? 1 : 0,
            InterestCalculationPeriodType: 1,
            ExpectedDisbursementDate: request.ExpectedDisbursementDate);
        return await _fallbackCalculator.CalculateRepaymentScheduleAsync(estimate, ct);
    }

    private async Task<Result<ProposedRepaymentSchedule>> PostScheduleAsync(Dictionary<string, object> body, CancellationToken ct)
    {
        try
        {
            _logger.LogInformation("Fineract: POST /loans?command=calculateLoanSchedule (principal={Principal}, repayments={Repayments})",
                body.GetValueOrDefault("principal"), body.GetValueOrDefault("numberOfRepayments"));

            var response = await _httpClient.PostAsJsonAsync("loans?command=calculateLoanSchedule", body, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract calculateLoanSchedule failed ({Status}): {Body}", response.StatusCode, errorBody);
                return Result.Failure<ProposedRepaymentSchedule>(CoreBankingErrorText.Describe(response.StatusCode, errorBody));
            }

            var scheduleResponse = await response.Content.ReadFromJsonAsync<FineractScheduleResponse>(_jsonOptions, ct);
            if (scheduleResponse == null)
                return Result.Failure<ProposedRepaymentSchedule>("Empty response from core banking");

            var installments = (scheduleResponse.Periods ?? [])
                .Where(p => p.Period.HasValue && p.Period.Value > 0) // Skip disbursement period (period=null or 0)
                .Select(p => new ProposedInstallment(
                    PeriodNumber: p.Period!.Value,
                    FromDate: ParseFineractDate(p.FromDate) ?? DateTime.MinValue,
                    DueDate: ParseFineractDate(p.DueDate) ?? DateTime.MinValue,
                    PrincipalDue: p.PrincipalDue,
                    InterestDue: p.InterestDue,
                    FeesDue: p.FeeChargesDue + p.PenaltyChargesDue,
                    TotalDue: p.TotalDueForPeriod,
                    OutstandingBalance: p.PrincipalLoanBalanceOutstanding
                ))
                .ToList();

            return Result.Success(new ProposedRepaymentSchedule(
                TotalPrincipal: scheduleResponse.TotalPrincipalExpected,
                TotalInterest: scheduleResponse.TotalInterestCharged,
                TotalFees: scheduleResponse.TotalFeeChargesCharged + scheduleResponse.TotalPenaltyChargesCharged,
                TotalRepayment: scheduleResponse.TotalRepaymentExpected,
                Installments: installments,
                FromCoreBanking: true
            ));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract calculateLoanSchedule error");
            return Result.Failure<ProposedRepaymentSchedule>($"Core banking error: {ex.Message}");
        }
    }

    public async Task<Result<ClientAccountSummary>> GetClientAccountsAsync(long clientId, CancellationToken ct = default)
    {
        try
        {
            var url = $"clients/{clientId}/accounts";
            _logger.LogInformation("Fineract: GET {Url}", url);

            var response = await _httpClient.GetAsync(url, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract client accounts failed ({Status}): {Body}", response.StatusCode, errorBody);
                return Result.Failure<ClientAccountSummary>(CoreBankingErrorText.Describe(response.StatusCode, errorBody));
            }

            var accountsResponse = await response.Content.ReadFromJsonAsync<FineractClientAccountsResponse>(_jsonOptions, ct);
            if (accountsResponse == null)
                return Result.Failure<ClientAccountSummary>("Empty response from core banking");

            var loanAccounts = (accountsResponse.LoanAccounts ?? [])
                .Select(la => new ClientLoanAccountSummary(
                    Id: la.Id,
                    AccountNo: la.AccountNo ?? "",
                    ProductName: la.ProductName ?? "",
                    ProductId: la.ProductId,
                    Status: la.Status?.Value ?? "",
                    StatusCode: la.Status?.Id ?? 0,
                    LoanType: la.LoanType?.Value ?? "",
                    ExternalId: la.ExternalId,
                    InArrears: la.InArrears,
                    DisbursedOn: ParseFineractDate(la.Timeline?.ActualDisbursementDate),
                    MaturityOn: ParseFineractDate(la.Timeline?.ExpectedMaturityDate)
                ))
                .ToList();

            var savingsAccounts = (accountsResponse.SavingsAccounts ?? [])
                .Select(sa => new ClientSavingsAccountSummary(
                    Id: sa.Id,
                    AccountNo: sa.AccountNo ?? "",
                    ProductName: sa.ProductName ?? "",
                    Status: sa.Status?.Value ?? "",
                    AccountBalance: sa.AccountBalance,
                    ExternalId: sa.ExternalId,
                    AccountType: sa.DepositType?.Value ?? sa.AccountType?.Value,
                    ActivatedOn: ParseFineractDate(sa.Timeline?.ActivatedOnDate),
                    LastActiveTransactionDate: ParseFineractDate(sa.LastActiveTransactionDate)
                ))
                .ToList();

            return Result.Success(new ClientAccountSummary(
                ClientId: clientId,
                LoanAccounts: loanAccounts,
                SavingsAccounts: savingsAccounts
            ));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract client accounts error for clientId={ClientId}", clientId);
            return Result.Failure<ClientAccountSummary>($"Core banking error: {ex.Message}");
        }
    }

    public async Task<Result<FineractLoanDetail>> GetLoanDetailAsync(long loanId, CancellationToken ct = default)
    {
        try
        {
            var url = $"loans/{loanId}?associations=repaymentSchedule";
            _logger.LogInformation("Fineract: GET {Url}", url);

            var response = await _httpClient.GetAsync(url, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract loan detail failed ({Status}): {Body}", response.StatusCode, errorBody);
                return Result.Failure<FineractLoanDetail>(CoreBankingErrorText.Describe(response.StatusCode, errorBody));
            }

            var loanResponse = await response.Content.ReadFromJsonAsync<FineractLoanDetailResponse>(_jsonOptions, ct);
            if (loanResponse == null)
                return Result.Failure<FineractLoanDetail>("Empty response from core banking");

            return Result.Success(MapLoanDetail(loanResponse));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract loan detail error for loanId={LoanId}", loanId);
            return Result.Failure<FineractLoanDetail>($"Core banking error: {ex.Message}");
        }
    }

    /// <summary>A loan as core banking answered it, in the CRMS's terms. Shared by the loan detail and the
    /// servicing read-back, so both read the summary and schedule the same way.</summary>
    internal static FineractLoanDetail MapLoanDetail(FineractLoanDetailResponse loanResponse)
    {
        var summary = loanResponse.Summary != null
            ? new FineractLoanSummary(
                TotalExpectedRepayment: loanResponse.Summary.TotalExpectedRepayment,
                TotalRepayment: loanResponse.Summary.TotalRepayment,
                TotalOutstanding: loanResponse.Summary.TotalOutstanding,
                PrincipalDisbursed: loanResponse.Summary.PrincipalDisbursed,
                PrincipalPaid: loanResponse.Summary.PrincipalPaid,
                PrincipalOutstanding: loanResponse.Summary.PrincipalOutstanding,
                InterestCharged: loanResponse.Summary.InterestCharged,
                InterestPaid: loanResponse.Summary.InterestPaid,
                InterestOutstanding: loanResponse.Summary.InterestOutstanding,
                FeeChargesCharged: loanResponse.Summary.FeeChargesCharged,
                FeeChargesPaid: loanResponse.Summary.FeeChargesPaid,
                FeeChargesOutstanding: loanResponse.Summary.FeeChargesOutstanding,
                PenaltyChargesCharged: loanResponse.Summary.PenaltyChargesCharged,
                PenaltyChargesPaid: loanResponse.Summary.PenaltyChargesPaid,
                PenaltyChargesOutstanding: loanResponse.Summary.PenaltyChargesOutstanding,
                TotalOverdue: loanResponse.Summary.TotalOverdue,
                OverdueSince: ParseFineractDate(loanResponse.Summary.OverdueSinceDate)
            )
            : new FineractLoanSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        var schedulePeriods = (loanResponse.RepaymentSchedule?.Periods ?? [])
            .Where(p => p.Period.HasValue && p.Period.Value > 0)
            .Select(p => new FineractSchedulePeriod(
                Period: p.Period!.Value,
                FromDate: ParseFineractDate(p.FromDate) ?? DateTime.MinValue,
                DueDate: ParseFineractDate(p.DueDate) ?? DateTime.MinValue,
                PrincipalDue: p.PrincipalDue,
                PrincipalPaid: p.PrincipalPaid,
                PrincipalOutstanding: p.PrincipalLoanBalanceOutstanding,
                InterestDue: p.InterestDue,
                InterestPaid: p.InterestPaid,
                InterestOutstanding: p.InterestOutstanding,
                FeeChargesDue: p.FeeChargesDue,
                PenaltyChargesDue: p.PenaltyChargesDue,
                TotalDue: p.TotalDueForPeriod,
                TotalPaid: p.TotalPaidForPeriod,
                TotalOutstanding: p.TotalOutstandingForPeriod,
                Complete: p.Complete
            ))
            .ToList();

        return new FineractLoanDetail(
            Id: loanResponse.Id,
            AccountNo: loanResponse.AccountNo ?? "",
            ProductName: loanResponse.ProductName ?? loanResponse.LoanProductName ?? "",
            Status: loanResponse.Status?.Value ?? "",
            StatusCode: loanResponse.Status?.Id ?? 0,
            Principal: loanResponse.Principal,
            ApprovedPrincipal: loanResponse.ApprovedPrincipal,
            InterestRate: loanResponse.AnnualInterestRate,
            NumberOfRepayments: loanResponse.NumberOfRepayments,
            DisbursementDate: ParseFineractDate(loanResponse.Timeline?.ActualDisbursementDate),
            MaturityDate: ParseFineractDate(loanResponse.Timeline?.ExpectedMaturityDate),
            Summary: summary,
            RepaymentSchedule: schedulePeriods,
            InArrears: loanResponse.InArrears,
            SummaryReported: loanResponse.Summary != null,
            InterestMethod: loanResponse.InterestType?.Value,
            AmortizationMethod: loanResponse.AmortizationType?.Value,
            RepaymentFrequency: loanResponse.RepaymentFrequencyType?.Value,
            RepaymentEvery: loanResponse.RepaymentEvery,
            GraceOnPrincipalPeriods: loanResponse.GraceOnPrincipalPayment,
            GraceOnInterestPeriods: loanResponse.GraceOnInterestPayment
        );
    }

    public async Task<Result<CustomerExposure>> GetCustomerExposureAsync(
        long clientId, string accountNumber, string customerName, CancellationToken ct = default)
    {
        var accountsResult = await GetClientAccountsAsync(clientId, ct);
        if (accountsResult.IsFailure)
            return Result.Failure<CustomerExposure>(accountsResult.Error);

        var activeLoanIds = accountsResult.Value.LoanAccounts
            .Where(la => ActiveLoanStatusCodes.Contains(la.StatusCode))
            .ToList();

        var facilities = new List<FacilitySummary>();
        decimal totalOutstanding = 0;
        decimal totalApprovedLimit = 0;

        foreach (var loanAccount in activeLoanIds)
        {
            var loanResult = await GetLoanDetailAsync(loanAccount.Id, ct);
            if (loanResult.IsFailure)
            {
                _logger.LogWarning("Fineract: Could not fetch loan {LoanId} for exposure — {Error}", loanAccount.Id, loanResult.Error);
                continue;
            }

            var loan = loanResult.Value;
            totalOutstanding += loan.Summary.TotalOutstanding;
            totalApprovedLimit += loan.ApprovedPrincipal;

            // Core banking's arrears flag and overdue amount, not penalties: a product with no penalty
            // charge would otherwise never show as overdue.
            var status = loan.InArrears || loan.Summary.TotalOverdue > 0
                ? "Overdue"
                : "Active";

            facilities.Add(new FacilitySummary(
                FacilityId: loan.AccountNo,
                ProductType: loan.ProductName,
                ApprovedAmount: loan.ApprovedPrincipal,
                OutstandingBalance: loan.Summary.TotalOutstanding,
                Status: status,
                MaturityDate: loan.MaturityDate
            ));
        }

        return Result.Success(new CustomerExposure(
            AccountNumber: accountNumber,
            CustomerName: customerName,
            ActiveFacilitiesCount: facilities.Count,
            TotalOutstandingBalance: totalOutstanding,
            TotalApprovedLimit: totalApprovedLimit,
            Facilities: facilities
        ));
    }

    public async Task<Result<FineractClientInfo>> GetClientByIdAsync(long clientId, CancellationToken ct = default)
    {
        try
        {
            var url = $"clients/{clientId}";
            _logger.LogInformation("Fineract: GET {Url}", url);

            var response = await _httpClient.GetAsync(url, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract client detail failed ({Status}): {Body}", response.StatusCode, errorBody);
                return Result.Failure<FineractClientInfo>(CoreBankingErrorText.Describe(response.StatusCode, errorBody));
            }

            var client = await response.Content.ReadFromJsonAsync<FineractClientDetailResponse>(_jsonOptions, ct);
            if (client == null)
                return Result.Failure<FineractClientInfo>("Empty response from Fineract.");

            if (string.IsNullOrWhiteSpace(client.OfficeName))
                return Result.Failure<FineractClientInfo>($"Client {clientId} has no office name in Fineract.");

            return Result.Success(new FineractClientInfo(
                client.Id,
                client.OfficeId,
                client.OfficeName,
                client.DisplayName ?? $"{client.Firstname} {client.Lastname}".Trim()));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract client detail error for clientId={ClientId}", clientId);
            return Result.Failure<FineractClientInfo>($"Core banking error: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<FineractClientMatch>>> FindClientsAsync(
        FineractClientSearch search, bool includeAccounts = true, CancellationToken ct = default)
    {
        var body = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(search.ExternalId)) body["externalId"] = search.ExternalId.Trim();
        if (!string.IsNullOrWhiteSpace(search.MobileNo)) body["mobileNo"] = search.MobileNo.Trim();
        if (!string.IsNullOrWhiteSpace(search.EmailAddress)) body["emailAddress"] = search.EmailAddress.Trim();
        if (!string.IsNullOrWhiteSpace(search.Nuban)) body["nuban"] = search.Nuban.Trim();
        if (body.Count == 0)
            return Result.Failure<IReadOnlyList<FineractClientMatch>>("A client search needs at least one criterion.");

        var url = includeAccounts ? "tp/clients/find?accounts=true" : "tp/clients/find";
        try
        {
            // The criteria are identifiers (BVN, phone); only their names are logged.
            _logger.LogInformation("Fineract: POST {Url} by {Criteria}", url, string.Join(",", body.Keys));

            var response = await _httpClient.PostAsJsonAsync(url, body, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return Result.Success<IReadOnlyList<FineractClientMatch>>([]);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract client search failed ({Status}): {Body}", response.StatusCode, errorBody);
                return Result.Failure<IReadOnlyList<FineractClientMatch>>(CoreBankingErrorText.Describe(response.StatusCode, errorBody));
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            var clients = ParseClientList(json)
                .Select(c => new FineractClientMatch(
                    Id: c.Id,
                    AccountNo: c.AccountNo,
                    ExternalId: c.ExternalId,
                    DisplayName: !string.IsNullOrWhiteSpace(c.DisplayName)
                        ? c.DisplayName
                        : string.Join(" ", new[] { c.Firstname, c.Middlename, c.Lastname }.Where(n => !string.IsNullOrWhiteSpace(n))),
                    Status: c.Status?.Value,
                    Active: c.Active,
                    ActivatedOn: ParseFineractDate(c.ActivationDate) ?? ParseFineractDate(c.Timeline?.ActivatedOnDate),
                    MobileNo: c.MobileNo,
                    EmailAddress: c.EmailAddress,
                    DateOfBirth: ParseFineractDate(c.DateOfBirth),
                    Gender: c.Gender?.Name,
                    ClientType: c.ClientType?.Name,
                    OfficeId: c.OfficeId,
                    OfficeName: c.OfficeName,
                    KycLevel: c.KycLevel,
                    SavingsAccounts: (c.Accounts ?? [])
                        .Select(a => new ClientSavingsAccountSummary(
                            Id: a.Id,
                            AccountNo: a.AccountNo ?? "",
                            ProductName: a.SavingsProductName ?? "",
                            Status: "",
                            AccountBalance: a.Summary?.AccountBalance ?? 0m,
                            ExternalId: a.ExternalId))
                        .ToList()))
                .ToList();

            return Result.Success<IReadOnlyList<FineractClientMatch>>(clients);
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract client search error ({Criteria})", string.Join(",", body.Keys));
            return Result.Failure<IReadOnlyList<FineractClientMatch>>($"Core banking error: {ex.Message}");
        }
    }

    /// <summary>The documented answer is a bare array. Fineract's own search shape (an object with
    /// pageItems) and a single client object are accepted as well.</summary>
    private List<FineractClientFindDto> ParseClientList(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
            return root.Deserialize<List<FineractClientFindDto>>(_jsonOptions) ?? [];
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("pageItems", out var items) && items.ValueKind == JsonValueKind.Array)
            return items.Deserialize<List<FineractClientFindDto>>(_jsonOptions) ?? [];
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("id", out _))
            return [root.Deserialize<FineractClientFindDto>(_jsonOptions)!];
        return [];
    }

    public async Task<Result<IReadOnlyList<FineractLoanProduct>>> GetLoanProductsAsync(
        bool activeOnly = true, CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Fineract: GET /loanproducts (activeOnly={ActiveOnly})", activeOnly);

            var response = await _httpClient.GetAsync("loanproducts", ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract loanproducts failed ({Status}): {Body}", response.StatusCode, errorBody);
                return Result.Failure<IReadOnlyList<FineractLoanProduct>>(CoreBankingErrorText.Describe(response.StatusCode, errorBody));
            }

            var dtos = await response.Content.ReadFromJsonAsync<List<FineractLoanProductDto>>(_jsonOptions, ct);
            if (dtos == null)
                return Result.Failure<IReadOnlyList<FineractLoanProduct>>("Empty response from core banking");

            var today = DateTime.UtcNow.Date;
            var products = dtos
                .Select(dto => MapLoanProduct(dto, today))
                .Where(p => !activeOnly || p.IsActive)
                .ToList();

            return Result.Success<IReadOnlyList<FineractLoanProduct>>(products);
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract loanproducts error");
            return Result.Failure<IReadOnlyList<FineractLoanProduct>>($"Core banking error: {ex.Message}");
        }
    }

    public async Task<Result<FineractLoanProduct>> GetLoanProductAsync(int productId, CancellationToken ct = default)
    {
        try
        {
            var url = $"loanproducts/{productId}";
            _logger.LogInformation("Fineract: GET {Url}", url);

            var response = await _httpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract loan product {ProductId} failed ({Status}): {Body}", productId, response.StatusCode, errorBody);
                return Result.Failure<FineractLoanProduct>(response.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? $"Loan product {productId} was not found in core banking."
                    : CoreBankingErrorText.Describe(response.StatusCode, errorBody));
            }

            var dto = await response.Content.ReadFromJsonAsync<FineractLoanProductDto>(_jsonOptions, ct);
            return dto is null
                ? Result.Failure<FineractLoanProduct>("Empty response from core banking")
                : Result.Success(MapLoanProduct(dto, DateTime.UtcNow.Date));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract loan product {ProductId} error", productId);
            return Result.Failure<FineractLoanProduct>($"Core banking error: {ex.Message}");
        }
    }

    /// <summary>Maps a product as either endpoint returns it. Only GET /loanproducts/{id} fills charges;
    /// in the list they are absent.</summary>
    private static FineractLoanProduct MapLoanProduct(FineractLoanProductDto dto, DateTime today)
    {
        var closeDate = ParseFineractDate(dto.CloseDate);
        var isActive = closeDate == null || closeDate.Value.Date >= today;
        return new FineractLoanProduct(
            Id: dto.Id,
            Name: dto.Name ?? "",
            ShortName: dto.ShortName ?? "",
            Description: dto.Description,
            CurrencyCode: dto.Currency?.Code ?? "",
            CurrencySymbol: dto.Currency?.DisplaySymbol ?? dto.Currency?.Code ?? "",
            MinPrincipal: dto.MinPrincipal,
            DefaultPrincipal: dto.Principal,
            MaxPrincipal: dto.MaxPrincipal,
            DefaultInterestRatePerPeriod: dto.InterestRatePerPeriod,
            MinInterestRatePerPeriod: dto.MinInterestRatePerPeriod,
            MaxInterestRatePerPeriod: dto.MaxInterestRatePerPeriod,
            AnnualInterestRate: dto.AnnualInterestRate,
            InterestRateFrequencyType: dto.InterestRateFrequencyType?.Value ?? "",
            DefaultNumberOfRepayments: dto.NumberOfRepayments,
            MinNumberOfRepayments: dto.MinNumberOfRepayments,
            MaxNumberOfRepayments: dto.MaxNumberOfRepayments,
            RepaymentEvery: dto.RepaymentEvery,
            RepaymentFrequencyType: dto.RepaymentFrequencyType?.Value ?? "",
            AmortizationType: dto.AmortizationType?.Value ?? "",
            InterestType: dto.InterestType?.Value ?? "",
            TransactionProcessingStrategyId: dto.TransactionProcessingStrategyId,
            StartDate: ParseFineractDate(dto.StartDate),
            CloseDate: closeDate,
            IsActive: isActive,
            // Previously dropped on the floor. Booking sends these as the loan's charges, so an
            // offer letter that states fees must read them from here rather than keep its own
            // copy — otherwise the letter and the deduction drift apart with nothing to catch it.
            Charges: (dto.Charges ?? [])
                .Select(c => new FineractLoanProductCharge(
                    Id: c.Id,
                    Name: c.Name ?? "",
                    Amount: c.Amount,
                    CalculationType: c.ChargeCalculationType?.Value ?? "",
                    TimeType: c.ChargeTimeType?.Value ?? "",
                    CurrencyCode: c.Currency?.Code,
                    TimeTypeId: c.ChargeTimeType?.Id ?? 0))
                .ToList(),
            GraceOnPrincipalPayment: dto.GraceOnPrincipalPayment,
            GraceOnInterestPayment: dto.GraceOnInterestPayment,
            AllowsRepaymentEveryOverride: dto.AllowAttributeOverrides?.RepaymentEvery,
            AllowsGraceOverride: dto.AllowAttributeOverrides?.GraceOnPrincipalAndInterestPayment
        );
    }

    public async Task<Result<FineractBookingResult>> BookApprovedLoanAsync(
        FineractLoanBookingRequest request, CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Fineract: Initiating automated booking for client {ClientId}, product {ProductId}, principal {Principal}, externalId {ExternalId}",
                request.ClientId, request.ProductId, request.Principal, request.ExternalId);

            // Step 0: Resume, never duplicate. If an earlier attempt already created a loan for this
            // CRMS reference (and then failed to approve or disburse it), carry on from the step that
            // failed. Probing first keeps the common retry quiet; the duplicate-externalId check on the
            // POST below is the real safety net, since core banking enforces uniqueness for us.
            if (!string.IsNullOrWhiteSpace(request.ExternalId))
            {
                var existing = await FindLoanByExternalIdAsync(request.ExternalId!, ct);
                if (existing is not null)
                {
                    _logger.LogWarning(
                        "Fineract: externalId '{ExternalId}' already belongs to loan {LoanId} (status {StatusCode} '{Status}') — resuming that loan instead of creating a second one.",
                        request.ExternalId, existing.LoanId, existing.StatusCode, existing.Status);
                    return await ResumeExistingLoanAsync(existing, request, ct);
                }

                // No loan under the reference, but its creation may still be parked for core banking's own checker
                // (CRMS-LR-003 BI-06): sending it again would park a second create. A log that cannot be read is not
                // "nothing held"; the POST below then goes ahead as before, and core banking's unique externalId
                // refuses a second loan.
                var held = await GetLoanCommandLogAsync(null, "CREATE", DateTime.UtcNow.AddDays(-90), ct);
                if (held.IsSuccess && FineractHeldCommands.Find(held.Value, request.ExternalId!).Outcome == FineractHeldCommandOutcome.StillHeld)
                {
                    _logger.LogWarning("Fineract: creation of the loan for externalId '{ExternalId}' is still held for core banking's checker; not sent again.",
                        request.ExternalId);
                    return Result.Success(CreationHeld());
                }
            }

            // Step 1: Fetch the product to map settings. The single-product read, not the catalogue:
            // only it carries the product's charges, which this loan must be booked with.
            var productResult = await GetLoanProductAsync(request.ProductId, ct);
            if (productResult.IsFailure)
            {
                return Result.Failure<FineractBookingResult>($"Failed to retrieve Fineract loan product {request.ProductId}: {productResult.Error}");
            }

            var fineractProduct = productResult.Value;

            // Step 2: Resolve the linked repayment savings account.
            // RepaymentAccountNumber is the BOA account (a Fineract external id), so resolve it via the
            // byexternalId lookup — that returns the savings account's internal id, which is what Fineract's
            // linkAccountId expects (NOT the accountNo). The linked account is required both for disburse-to-savings
            // and for the auto-debit repayment standing instruction.
            long? linkAccountId = null;
            if (!string.IsNullOrWhiteSpace(request.RepaymentAccountNumber))
            {
                var savingsResult = await GetNampBoaAccountAsync(request.RepaymentAccountNumber, ct);
                if (savingsResult.IsSuccess)
                {
                    var savings = savingsResult.Value;
                    if (savings.ClientId != request.ClientId)
                    {
                        _logger.LogWarning(
                            "Fineract: Repayment account '{Account}' resolved to client {ResolvedClient} but booking is for client {RequestClient}; not linking.",
                            request.RepaymentAccountNumber, savings.ClientId, request.ClientId);
                    }
                    else
                    {
                        linkAccountId = savings.SavingsAccountId;
                        _logger.LogInformation(
                            "Fineract: Resolved repayment savings account id {SavingsId} (accountNo {AccountNo}) for BOA externalId {ExternalId}",
                            linkAccountId, savings.SavingsAccountNo, request.RepaymentAccountNumber);
                    }
                }
                else
                {
                    _logger.LogWarning("Fineract: Could not resolve repayment savings account for BOA externalId '{ExternalId}': {Error}",
                        request.RepaymentAccountNumber, savingsResult.Error);
                }
            }

            // A linked savings account is mandatory for disburse-to-savings and for the repayment standing
            // instruction. If we cannot resolve it, fail the booking rather than disburse a loan that has no
            // working repayment-collection mechanism (audit-critical).
            if (linkAccountId == null && (request.DisburseToSavings || request.CreateRepaymentStandingInstruction))
            {
                var purpose = request.DisburseToSavings ? "disburse to savings" : "create the repayment standing instruction";
                return Result.Failure<FineractBookingResult>(
                    $"Cannot {purpose}: a linked savings account for BOA account '{request.RepaymentAccountNumber}' could not be resolved for client {request.ClientId}. " +
                    "Confirm the applicant's BOA savings account exists in Fineract and belongs to this client before booking.");
            }

            // Step 3: Map product settings to Fineract loan application payload — the same terms the
            // schedule preview sends, so the letter states the loan this books.
            var terms = LoanTermsFor(fineractProduct, request.TenorMonths, request.InterestRatePerAnnum, request.GraceMonths);
            if (terms.IsFailure)
                return Result.Failure<FineractBookingResult>(terms.Error);

            var formattedDate = request.ValueDate.ToString("dd MMMM yyyy");

            var loanBody = new Dictionary<string, object>
            {
                ["dateFormat"] = "dd MMMM yyyy",
                ["locale"] = "en",
                ["clientId"] = request.ClientId,
                ["productId"] = request.ProductId,
                ["principal"] = request.Principal,
                ["expectedDisbursementDate"] = formattedDate,
                ["submittedOnDate"] = formattedDate,
                ["loanType"] = "individual"
            };
            foreach (var (name, value) in terms.Value)
                loanBody[name] = value;

            // The CRMS reference core banking needs to tie this loan back to its origination record
            // (and the key the resume path above looks the loan up by).
            if (!string.IsNullOrWhiteSpace(request.ExternalId))
                loanBody["externalId"] = request.ExternalId!;

            // Core banking puts on a loan only the charges this request lists; it never copies the
            // product's own. Its web app sends them from the loan template, which is why loans booked
            // there carried the product fees and loans booked from here, before this, carried none.
            var charges = LoanChargesFor(fineractProduct, request, formattedDate);
            if (charges.Count > 0)
            {
                loanBody["charges"] = charges;
                _logger.LogInformation("Fineract: booking externalId {ExternalId} with product charges {ChargeIds}",
                    request.ExternalId, string.Join(", ", charges.Select(c => c["chargeId"])));
            }

            if (linkAccountId.HasValue)
            {
                loanBody["linkAccountId"] = linkAccountId.Value;

                // Ask Fineract to auto-create a savings -> loan repayment standing instruction at disbursement.
                // Fineract creates a DUES / AS_PER_DUES standing instruction (the scheduled EXECUTE_STANDING_INSTRUCTIONS
                // job then auto-debits the linked savings account for each due) — the same behaviour as ticking the
                // box in the Fineract UI. This fires for plain `disburse` (to vendor) too, not just disburseToSavings.
                if (request.CreateRepaymentStandingInstruction)
                {
                    loanBody["createStandingInstructionAtDisbursement"] = true;
                    _logger.LogInformation("Fineract: createStandingInstructionAtDisbursement=true with linked savings id {SavingsId}", linkAccountId.Value);
                }
            }

            // Step 4: Book the loan
            _logger.LogInformation("Fineract: Booking loan (POST /loans)");
            HttpResponseMessage bookResponse;
            try
            {
                bookResponse = await _httpClient.PostAsJsonAsync("loans", loanBody, ct);
            }
            catch (Exception ex) when (IsNoAnswer(ex, ct))
            {
                // Core banking may have created the loan before the answer was lost. Look for it by
                // reference rather than send the create again.
                _logger.LogError(ex, "Fineract: POST /loans got no answer for externalId '{ExternalId}' — looking the loan up by reference.",
                    request.ExternalId);
                var existing = string.IsNullOrWhiteSpace(request.ExternalId)
                    ? null
                    : await FindLoanByExternalIdAsync(request.ExternalId!, ct);
                if (existing is not null)
                    return await ResumeExistingLoanAsync(existing, request, ct);

                return Result.Failure<FineractBookingResult>(
                    "Core Banking did not answer the request to create the loan, and no loan with this reference is there yet. " +
                    "Retrying is safe: a loan already holding this reference is picked up, never created twice.");
            }

            if (!bookResponse.IsSuccessStatusCode)
            {
                var errorBody = await bookResponse.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract: Booking loan failed ({Status}): {Body}", bookResponse.StatusCode, errorBody);

                // A rejected create may be core banking refusing a reference an earlier attempt already
                // used. Its wording for that depends on how the database index is named, so don't rely on
                // the text: whenever a reference was sent, look for the loan before reporting a failure.
                if (!string.IsNullOrWhiteSpace(request.ExternalId))
                {
                    var existing = await FindLoanByExternalIdAsync(request.ExternalId!, ct);
                    if (existing is not null)
                    {
                        _logger.LogWarning(
                            "Fineract: POST /loans was rejected but externalId '{ExternalId}' already belongs to loan {LoanId} (status {StatusCode} '{Status}'); resuming it.",
                            request.ExternalId, existing.LoanId, existing.StatusCode, existing.Status);
                        return await ResumeExistingLoanAsync(existing, request, ct);
                    }

                    if (IsDuplicateExternalIdError(errorBody))
                        return Result.Failure<FineractBookingResult>(
                            $"Core banking reports a loan already exists for reference '{request.ExternalId}' but it could not be retrieved. " +
                            "Check the loan in core banking before retrying.");
                }

                return Result.Failure<FineractBookingResult>(
                    $"Core banking did not create the loan: {CoreBankingErrorText.Describe(bookResponse.StatusCode, errorBody)}");
            }

            var createBody = await bookResponse.Content.ReadAsStringAsync(ct);
            if (PendingCommandId(createBody) is { } createCommandId)
            {
                _logger.LogWarning(
                    "Fineract: POST /loans for externalId '{ExternalId}' is awaiting a checker in core banking (command {CommandId}); no loan exists yet.",
                    request.ExternalId, createCommandId);
                return Result.Success(CreationHeld());
            }

            var createResponse = string.IsNullOrWhiteSpace(createBody)
                ? null
                : JsonSerializer.Deserialize<FineractCreateLoanResponse>(createBody, _jsonOptions);
            if (createResponse == null || createResponse.LoanId <= 0)
            {
                return Result.Failure<FineractBookingResult>("Empty or invalid booking response from Fineract.");
            }

            var loanId = createResponse.LoanId;
            _logger.LogInformation("Fineract: Loan successfully booked with ID {LoanId}", loanId);

            // Steps 5-7: approve, disburse, then read back the generated loan account number.
            return await ApproveAndDisburseAsync(loanId, request, formattedDate, needsApproval: true, resumed: false, ct);
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract automated booking error");
            return Result.Failure<FineractBookingResult>($"Fineract automated booking error: {ex.Message}");
        }
    }

    // ── Booking helpers: approve/disburse, and resuming a partially booked loan ────────────────

    /// <summary>Fineract loan statuses that mean the money has already left the bank, so there is
    /// nothing left for a resume to do (active, closed, written off, rescheduled, overpaid).</summary>
    private static readonly int[] DisbursedLoanStatusCodes = [300, 600, 601, 602, 700];

    /// <summary>
    /// The externalId sent on the disbursement transaction: the loan's own CRMS reference (or its core
    /// banking id when it has none), "-DISB", and the attempt's UTC time to the millisecond. The time is
    /// there because core banking keeps a reversed transaction's externalId: once a disbursement is undone
    /// there, a fixed reference would make every later disbursement of that loan fail as a duplicate.
    /// It is not what stops a double disbursement; the loan's status check before disbursing is.
    /// </summary>
    public static string DisbursementExternalId(string? loanExternalId, long loanId, DateTime utcNow)
    {
        const int maxLength = 100; // core banking's external_id column
        var suffix = $"-DISB-{utcNow:yyyyMMddHHmmssfff}";
        var loanRef = string.IsNullOrWhiteSpace(loanExternalId) ? $"CRMS-LOAN-{loanId}" : loanExternalId.Trim();
        if (loanRef.Length > maxLength - suffix.Length)
            loanRef = loanRef[..(maxLength - suffix.Length)];
        return loanRef + suffix;
    }

    /// <summary>
    /// Approve (when still pending) and disburse a loan that already exists in Fineract, then read back
    /// the generated account number. A failure at either step returns Success with Disbursed=false and the
    /// loanId intact, so the caller can report "not disbursed" and a later retry can resume this same loan.
    /// </summary>
    private async Task<Result<FineractBookingResult>> ApproveAndDisburseAsync(
        long loanId, FineractLoanBookingRequest request, string formattedDate,
        bool needsApproval, bool resumed, CancellationToken ct)
    {
        if (needsApproval)
        {
            _logger.LogInformation("Fineract: Approving loan {LoanId} (POST /loans/{LoanId}?command=approve)", loanId, loanId);
            var approveBody = new Dictionary<string, object>
            {
                ["dateFormat"] = "dd MMMM yyyy",
                ["locale"] = "en",
                ["approvedOnDate"] = formattedDate,
                ["approvedLoanAmount"] = request.Principal,
                ["expectedDisbursementDate"] = formattedDate,
                ["note"] = "Approved automatically by CRMS booking workflow"
            };

            HttpResponseMessage approveResponse;
            try
            {
                approveResponse = await _httpClient.PostAsJsonAsync($"loans/{loanId}?command=approve", approveBody, ct);
            }
            catch (Exception ex) when (IsNoAnswer(ex, ct))
            {
                _logger.LogError(ex, "Fineract: approve of loan {LoanId} got no answer — reading the loan back.", loanId);
                return await ReadBackAfterNoAnswerAsync(loanId, request, formattedDate, resumed, afterApprove: true, ct);
            }

            if (!approveResponse.IsSuccessStatusCode)
            {
                var errorBody = await approveResponse.Content.ReadAsStringAsync(ct);
                _logger.LogError(
                    "Fineract: Loan {LoanId} was CREATED BUT NOT APPROVED ({Status}): {Body}. externalId '{ExternalId}' — a retry will resume this loan.",
                    loanId, approveResponse.StatusCode, errorBody, request.ExternalId);
                return Result.Success(new FineractBookingResult(
                    LoanId: loanId,
                    LoanAccountNumber: "",
                    Booked: true,
                    Approved: false,
                    Disbursed: false,
                    Status: "Submitted and pending approval",
                    Resumed: resumed
                ));
            }

            if (PendingCommandId(await approveResponse.Content.ReadAsStringAsync(ct)) is { } approveCommandId)
            {
                _logger.LogWarning(
                    "Fineract: approval of loan {LoanId} is awaiting a checker in core banking (command {CommandId}); not disbursing.",
                    loanId, approveCommandId);
                return Result.Success(new FineractBookingResult(
                    LoanId: loanId,
                    LoanAccountNumber: "",
                    Booked: true,
                    Approved: false,
                    Disbursed: false,
                    Status: AwaitingCheckerStatus,
                    Resumed: resumed,
                    AwaitingCoreBankingApproval: true
                ));
            }

            _logger.LogInformation("Fineract: Loan {LoanId} successfully approved", loanId);
        }

        // A progressive facility (CRMS-LR-003 BD-04) stops here: the loan is approved for the limit, and each
        // drawdown is its own disbursement later. Nothing is disbursed now.
        if (request.ApproveOnly)
        {
            var approvedDetail = await GetLoanDetailAsync(loanId, ct);
            _logger.LogInformation("Fineract: loan {LoanId} approved for the limit; not disbursed (progressive facility).", loanId);
            return Result.Success(new FineractBookingResult(
                LoanId: loanId,
                LoanAccountNumber: approvedDetail.IsSuccess ? approvedDetail.Value.AccountNo : "",
                Booked: true,
                Approved: true,
                Disbursed: false,
                Status: "Approved",
                Resumed: resumed));
        }

        var command = request.DisburseToSavings ? "disburseToSavings" : "disburse";
        _logger.LogInformation("Fineract: Disbursing loan {LoanId} using command {Command}", loanId, command);

        var disburseBody = new Dictionary<string, object>
        {
            ["dateFormat"] = "dd MMMM yyyy",
            ["locale"] = "en",
            ["actualDisbursementDate"] = formattedDate,
            ["transactionAmount"] = request.Principal,
            ["note"] = $"Disbursed automatically by CRMS booking workflow ({command})",
            // The disbursement is a loan transaction; without its own reference it could not be traced
            // back to the CRMS. Core banking holds transaction externalIds unique.
            ["externalId"] = DisbursementExternalId(request.ExternalId, loanId, DateTime.UtcNow)
        };

        HttpResponseMessage disburseResponse;
        try
        {
            disburseResponse = await _httpClient.PostAsJsonAsync($"loans/{loanId}?command={command}", disburseBody, ct);
        }
        catch (Exception ex) when (IsNoAnswer(ex, ct))
        {
            _logger.LogError(ex, "Fineract: {Command} of loan {LoanId} got no answer — reading the loan back.", command, loanId);
            return await ReadBackAfterNoAnswerAsync(loanId, request, formattedDate, resumed, afterApprove: false, ct);
        }

        if (!disburseResponse.IsSuccessStatusCode)
        {
            var errorBody = await disburseResponse.Content.ReadAsStringAsync(ct);
            _logger.LogError(
                "Fineract: Loan {LoanId} was APPROVED BUT NOT DISBURSED ({Status}): {Body}. externalId '{ExternalId}' — a retry will resume this loan.",
                loanId, disburseResponse.StatusCode, errorBody, request.ExternalId);
            return Result.Success(new FineractBookingResult(
                LoanId: loanId,
                LoanAccountNumber: "",
                Booked: true,
                Approved: true,
                Disbursed: false,
                Status: "Approved",
                Resumed: resumed
            ));
        }

        if (PendingCommandId(await disburseResponse.Content.ReadAsStringAsync(ct)) is { } disburseCommandId)
        {
            _logger.LogWarning(
                "Fineract: {Command} of loan {LoanId} is awaiting a checker in core banking (command {CommandId}); not recorded as disbursed.",
                command, loanId, disburseCommandId);
            return Result.Success(new FineractBookingResult(
                LoanId: loanId,
                LoanAccountNumber: "",
                Booked: true,
                Approved: true,
                Disbursed: false,
                Status: AwaitingCheckerStatus,
                Resumed: resumed,
                AwaitingCoreBankingApproval: true
            ));
        }

        _logger.LogInformation("Fineract: Loan {LoanId} disburse accepted; reading it back", loanId);

        // Read the loan back for its generated account number, and as the confirmation: the loan's own
        // status, not the 200, decides whether it counts as disbursed.
        var loanNo = "";
        var statusStr = "Active";
        var detailResult = await GetLoanDetailAsync(loanId, ct);
        if (detailResult.IsSuccess)
        {
            loanNo = detailResult.Value.AccountNo;
            statusStr = detailResult.Value.Status;

            if (detailResult.Value.StatusCode > 0 && !DisbursedLoanStatusCodes.Contains(detailResult.Value.StatusCode))
            {
                _logger.LogError(
                    "Fineract: {Command} of loan {LoanId} answered 200 but the loan reads back as '{Status}' ({StatusCode}); not recorded as disbursed.",
                    command, loanId, statusStr, detailResult.Value.StatusCode);
                return Result.Success(new FineractBookingResult(
                    LoanId: loanId,
                    LoanAccountNumber: "",
                    Booked: true,
                    Approved: true,
                    Disbursed: false,
                    Status: statusStr,
                    Resumed: resumed
                ));
            }
        }

        return Result.Success(new FineractBookingResult(
            LoanId: loanId,
            LoanAccountNumber: loanNo,
            Booked: true,
            Approved: true,
            Disbursed: true,
            Status: statusStr,
            Resumed: resumed
        ));
    }

    /// <summary>
    /// Continues a loan an earlier attempt already created for this CRMS reference, from whichever step
    /// it stalled at. A loan that can never be disbursed (withdrawn, rejected) is a hard failure needing
    /// a human in core banking — retrying cannot help, and a second loan must not be created for it.
    /// </summary>
    private async Task<Result<FineractBookingResult>> ResumeExistingLoanAsync(
        FineractExistingLoan existing, FineractLoanBookingRequest request, CancellationToken ct)
    {
        // The reference is ours, so a loan holding it should be this customer's. If it is someone
        // else's, picking it up would record another customer's loan against this case.
        if (existing.ClientId > 0 && existing.ClientId != request.ClientId)
        {
            _logger.LogError(
                "Fineract: externalId '{ExternalId}' belongs to loan {LoanId} of client {ExistingClient}, not client {RequestClient}; refusing to resume it.",
                request.ExternalId, existing.LoanId, existing.ClientId, request.ClientId);
            return Result.Failure<FineractBookingResult>(
                $"Core Banking already holds loan {existing.AccountNo} (id {existing.LoanId}) under reference '{request.ExternalId}', " +
                "but for a different customer. It must be resolved in Core Banking before this can be booked.");
        }

        if (existing.ProductId > 0 && existing.ProductId != request.ProductId)
        {
            // Money that has already moved is recorded as it stands; a loan not yet disbursed is not
            // carried on under a product other than the one this booking is for.
            if (!DisbursedLoanStatusCodes.Contains(existing.StatusCode))
            {
                _logger.LogError(
                    "Fineract: externalId '{ExternalId}' belongs to undisbursed loan {LoanId} on product {ExistingProduct}, not {RequestProduct}; refusing to resume it.",
                    request.ExternalId, existing.LoanId, existing.ProductId, request.ProductId);
                return Result.Failure<FineractBookingResult>(
                    $"Core Banking already holds loan {existing.AccountNo} (id {existing.LoanId}) under reference '{request.ExternalId}', " +
                    "but on a different loan product, and it has not been disbursed. It must be resolved in Core Banking before this can be booked.");
            }

            _logger.LogWarning(
                "Fineract: disbursed loan {LoanId} for externalId '{ExternalId}' is on product {ExistingProduct}, not {RequestProduct} — recording it as it stands.",
                existing.LoanId, request.ExternalId, existing.ProductId, request.ProductId);
        }

        if (existing.Principal > 0 && existing.Principal != request.Principal)
            _logger.LogWarning(
                "Fineract: resumed loan {LoanId} has principal {ExistingPrincipal} but this booking is for {RequestedPrincipal} — the existing loan's figures stand.",
                existing.LoanId, existing.Principal, request.Principal);

        var formattedDate = request.ValueDate.ToString("dd MMMM yyyy");

        if (DisbursedLoanStatusCodes.Contains(existing.StatusCode))
        {
            _logger.LogInformation(
                "Fineract: loan {LoanId} for externalId '{ExternalId}' is already disbursed (status '{Status}') — nothing to resume.",
                existing.LoanId, request.ExternalId, existing.Status);

            var loanNo = existing.AccountNo;
            if (string.IsNullOrWhiteSpace(loanNo))
            {
                var detailResult = await GetLoanDetailAsync(existing.LoanId, ct);
                if (detailResult.IsSuccess) loanNo = detailResult.Value.AccountNo;
            }

            return Result.Success(new FineractBookingResult(
                LoanId: existing.LoanId,
                LoanAccountNumber: loanNo ?? "",
                Booked: true,
                Approved: true,
                Disbursed: true,
                Status: existing.Status ?? "Active",
                Resumed: true
            ));
        }

        return existing.StatusCode switch
        {
            100 => await ApproveAndDisburseAsync(existing.LoanId, request, formattedDate, needsApproval: true, resumed: true, ct),
            200 => await ApproveAndDisburseAsync(existing.LoanId, request, formattedDate, needsApproval: false, resumed: true, ct),
            _ => Result.Failure<FineractBookingResult>(
                $"Core banking already holds loan {existing.AccountNo} (id {existing.LoanId}) for reference '{request.ExternalId}' " +
                $"with status '{existing.Status}', which cannot be disbursed. It must be resolved in core banking before this can be booked.")
        };
    }

    /// <summary>
    /// Looks a loan up by the CRMS reference sent as its externalId. Best-effort by design: "not found"
    /// and "the lookup itself failed" both return null, because core banking's uniqueness constraint —
    /// not this probe — is what actually stops a duplicate loan being created.
    /// </summary>
    private async Task<FineractExistingLoan?> FindLoanByExternalIdAsync(string externalId, CancellationToken ct)
    {
        try
        {
            var url = $"loans?externalId={Uri.EscapeDataString(externalId)}";
            _logger.LogInformation("Fineract: GET {Url}", url);

            var response = await _httpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
                {
                    var errorBody = await response.Content.ReadAsStringAsync(ct);
                    _logger.LogWarning("Fineract: externalId lookup for '{ExternalId}' failed ({Status}): {Body}",
                        externalId, response.StatusCode, errorBody);
                }
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(json)) return null;

            using var doc = JsonDocument.Parse(json);
            var element = doc.RootElement;

            // Tolerate all three shapes the endpoint can return: a paged envelope, a bare array, or a
            // single loan object.
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("pageItems", out var pageItems))
                element = pageItems;

            if (element.ValueKind == JsonValueKind.Array)
            {
                if (element.GetArrayLength() == 0) return null;
                element = element[0];
            }

            if (element.ValueKind != JsonValueKind.Object) return null;
            if (!element.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var loanId) || loanId <= 0)
                return null;

            var statusCode = 0;
            string? statusValue = null;
            if (element.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object)
            {
                if (status.TryGetProperty("id", out var statusId) && statusId.TryGetInt32(out var parsedStatusId))
                    statusCode = parsedStatusId;
                if (status.TryGetProperty("value", out var statusText))
                    statusValue = statusText.GetString();
            }

            var accountNo = element.TryGetProperty("accountNo", out var accountNoElement)
                ? accountNoElement.GetString()
                : null;

            decimal principal = 0;
            if (element.TryGetProperty("principal", out var principalElement) && principalElement.ValueKind == JsonValueKind.Number)
                principal = principalElement.GetDecimal();

            long clientId = 0;
            if (element.TryGetProperty("clientId", out var clientElement) && clientElement.ValueKind == JsonValueKind.Number)
                clientElement.TryGetInt64(out clientId);

            var productId = 0;
            if (element.TryGetProperty("loanProductId", out var productElement) && productElement.ValueKind == JsonValueKind.Number)
                productElement.TryGetInt32(out productId);

            return new FineractExistingLoan(loanId, accountNo, statusCode, statusValue, principal, clientId, productId);
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Fineract: externalId lookup for '{ExternalId}' errored", externalId);
            return null;
        }
    }

    /// <summary>Recognises Fineract's "this external id is taken" rejection of POST /loans.</summary>
    private static bool IsDuplicateExternalIdError(string? errorBody) =>
        !string.IsNullOrWhiteSpace(errorBody)
        && errorBody.Contains("external", StringComparison.OrdinalIgnoreCase)
        && (errorBody.Contains("duplicate", StringComparison.OrdinalIgnoreCase)
            || errorBody.Contains("already exists", StringComparison.OrdinalIgnoreCase)
            || errorBody.Contains("already in use", StringComparison.OrdinalIgnoreCase)
            || errorBody.Contains("must be unique", StringComparison.OrdinalIgnoreCase));

    private sealed record FineractExistingLoan(
        long LoanId, string? AccountNo, int StatusCode, string? Status, decimal Principal,
        long ClientId = 0, int ProductId = 0);

    private const string AwaitingCheckerStatus = "Awaiting approval in Core Banking";

    /// <summary>
    /// The loan's creation waits for core banking's own checker (CRMS-LR-003 BI-06): not a refusal, so it is answered as
    /// not booked and held, with no loan id. The facility then waits as pending (never "failed", which would invite a
    /// second create) and the nightly read of core banking's approval queue settles it. Callers that keep a loan id
    /// from every success go through <see cref="FineractBookingResult.NotBookedAsFailure"/>.
    /// </summary>
    private static FineractBookingResult CreationHeld() => new(
        LoanId: 0, LoanAccountNumber: "", Booked: false, Approved: false, Disbursed: false, Status: AwaitingCheckerStatus,
        Resumed: false, AwaitingCoreBankingApproval: true);

    private static bool IsEqualInstallments(FineractLoanProduct product) =>
        product.AmortizationType.Contains("installment", StringComparison.OrdinalIgnoreCase);

    private static bool IsFlat(FineractLoanProduct product) =>
        product.InterestType.Contains("flat", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The product's charges in the shape core banking's create-loan request takes, as its own loan
    /// template offers them: overdue-instalment penalties are left out (core banking raises those
    /// itself when an instalment falls overdue), and so is anything the caller excludes. A charge
    /// with no amount is skipped rather than sent, because core banking refuses the whole loan over
    /// it. Only a specified-due-date charge needs a date, and it falls due on the booking date.
    /// </summary>
    internal static List<Dictionary<string, object>> LoanChargesFor(
        FineractLoanProduct product, FineractLoanBookingRequest request, string formattedDate)
    {
        var excluded = request.ExcludedChargeIds ?? [];

        return product.ProductCharges
            .Where(c => c.TimeTypeId != FineractLoanProductCharge.OverdueInstallmentTimeType)
            .Where(c => !excluded.Contains(c.Id))
            .Where(c => c.Amount > 0)
            .Select(c =>
            {
                var charge = new Dictionary<string, object> { ["chargeId"] = c.Id, ["amount"] = c.Amount };
                if (c.TimeTypeId == FineractLoanProductCharge.SpecifiedDueDateTimeType)
                    charge["dueDate"] = formattedDate;
                return charge;
            })
            .ToList();
    }

    /// <summary>
    /// The repayment terms of a loan on <paramref name="product"/>, as both booking and the schedule
    /// preview send them: the repayment pattern, amortisation, interest type and processing strategy come
    /// from the product; the tenor and rate come from the CRMS. The tenor is in months and is split into
    /// repayments by the product's repayment interval, so a 12-month loan repaid every 3 months has 4.
    /// </summary>
    /// <para>
    /// With <paramref name="graceMonths"/>, the loan is instead repaid monthly and the first
    /// <paramref name="graceMonths"/> periods collect neither principal nor interest; the interest
    /// they run up is collected from the first instalment on.
    /// </para>
    private static Result<Dictionary<string, object>> LoanTermsFor(
        FineractLoanProduct product, int tenorMonths, decimal interestRatePerAnnum, int? graceMonths = null)
    {
        var frequency = product.RepaymentFrequencyType;
        if (frequency.Contains("week", StringComparison.OrdinalIgnoreCase) || frequency.Contains("day", StringComparison.OrdinalIgnoreCase))
            return Result.Failure<Dictionary<string, object>>(
                $"Core banking product \"{product.Name}\" is repaid every {product.RepaymentEvery} {frequency}; " +
                "the CRMS sets tenors in months, so it cannot book this product.");

        if (graceMonths is { } g && product.CannotBookMonthlyWithGrace(tenorMonths, g) is { } refusal)
            return Result.Failure<Dictionary<string, object>>(refusal);

        var every = graceMonths is not null ? 1 : product.RepaymentEvery > 0 ? product.RepaymentEvery : 1;
        if (tenorMonths <= 0 || tenorMonths % every != 0)
            return Result.Failure<Dictionary<string, object>>(
                $"A {tenorMonths}-month tenor does not divide into repayments every {every} months, " +
                $"as core banking product \"{product.Name}\" repays.");

        var isMonthlyInterest = product.InterestRateFrequencyType.Contains("month", StringComparison.OrdinalIgnoreCase);

        var terms = new Dictionary<string, object>
        {
            ["loanTermFrequency"] = tenorMonths,
            ["loanTermFrequencyType"] = 2,                          // Months
            ["numberOfRepayments"] = tenorMonths / every,
            ["repaymentEvery"] = every,
            ["repaymentFrequencyType"] = 2,                         // Months
            ["interestRatePerPeriod"] = isMonthlyInterest ? interestRatePerAnnum / 12m : interestRatePerAnnum,
            ["interestRateFrequencyType"] = isMonthlyInterest ? 2 : 3, // Per Month / Per Year
            ["amortizationType"] = IsEqualInstallments(product) ? 1 : 0, // Equal Installments / Equal Principal
            ["interestType"] = IsFlat(product) ? 1 : 0,             // Flat / Declining Balance
            ["interestCalculationPeriodType"] = 1,                  // Same as repayment period
            ["transactionProcessingStrategyId"] = product.TransactionProcessingStrategyId
        };

        if (graceMonths is { } grace)
        {
            terms["graceOnPrincipalPayment"] = grace;
            terms["graceOnInterestPayment"] = grace;
        }

        return Result.Success(terms);
    }

    /// <summary>
    /// The commandId of a command core banking has parked for a second user (maker-checker), or null if
    /// the command ran. A parked command answers 200 with only a commandId; any resourceId beside it
    /// belongs to a rolled-back row. A command that ran carries the loan it touched.
    /// </summary>
    private static long? PendingCommandId(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("commandId", out var command) || !command.TryGetInt64(out var commandId) || commandId <= 0)
                return null;
            if (root.TryGetProperty("loanId", out var loan) && loan.TryGetInt64(out var loanId) && loanId > 0)
                return null;
            return commandId;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>No answer from core banking: a timeout or a dropped connection, not a cancelled request.
    /// The step may or may not have taken effect.</summary>
    private static bool IsNoAnswer(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested);

    /// <summary>
    /// After approve or disburse got no answer, the loan itself says how far it got. Nothing is sent
    /// again blind: a loan that reads back approved after a lost approve goes on to disbursement, as a
    /// resume would; anything short of disbursed is reported as not disbursed, with the loan id kept.
    /// </summary>
    private async Task<Result<FineractBookingResult>> ReadBackAfterNoAnswerAsync(
        long loanId, FineractLoanBookingRequest request, string formattedDate, bool resumed, bool afterApprove,
        CancellationToken ct)
    {
        var detail = await GetLoanDetailAsync(loanId, ct);
        if (detail.IsFailure)
        {
            _logger.LogError("Fineract: loan {LoanId} could not be read back after a step got no answer: {Error}", loanId, detail.Error);
            return Result.Success(new FineractBookingResult(
                LoanId: loanId,
                LoanAccountNumber: "",
                Booked: true,
                Approved: !afterApprove,
                Disbursed: false,
                Status: "Not confirmed by Core Banking",
                Resumed: resumed,
                OutcomeUnconfirmed: true
            ));
        }

        var loan = detail.Value;
        if (DisbursedLoanStatusCodes.Contains(loan.StatusCode))
            return Result.Success(new FineractBookingResult(
                LoanId: loanId,
                LoanAccountNumber: loan.AccountNo,
                Booked: true,
                Approved: true,
                Disbursed: true,
                Status: loan.Status,
                Resumed: resumed
            ));

        if (afterApprove && loan.StatusCode == 200)
            return await ApproveAndDisburseAsync(loanId, request, formattedDate, needsApproval: false, resumed, ct);

        return Result.Success(new FineractBookingResult(
            LoanId: loanId,
            LoanAccountNumber: "",
            Booked: true,
            Approved: loan.StatusCode == 200,
            Disbursed: false,
            Status: loan.Status,
            Resumed: resumed
        ));
    }

    public async Task<Result<NampBoaAccountInfo>> GetNampBoaAccountAsync(string boaAccountNumber, CancellationToken ct = default)
    {
        try
        {
            var url = $"tp/savingsaccounts/byexternalId/{Uri.EscapeDataString(boaAccountNumber)}";
            _logger.LogInformation("Fineract NAMP: GET {Url}", url);

            var response = await _httpClient.GetAsync(url, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Fineract NAMP savings account lookup failed ({Status}): {Body}", response.StatusCode, errorBody);
                return Result.Failure<NampBoaAccountInfo>(CoreBankingErrorText.Describe(response.StatusCode, errorBody));
            }

            var result = await response.Content.ReadFromJsonAsync<NampSavingsAccountResponse>(_jsonOptions, ct);
            if (result == null)
                return Result.Failure<NampBoaAccountInfo>("Empty response from Fineract.");

            return Result.Success(new NampBoaAccountInfo(result.ClientId, result.Status?.Value ?? "Unknown", result.Id, result.AccountNo));
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fineract NAMP savings account lookup error for {Account}", boaAccountNumber);
            return Result.Failure<NampBoaAccountInfo>($"Core banking error: {ex.Message}");
        }
    }

    /// <summary>
    /// Fineract returns dates as [year, month, day] integer arrays.
    /// </summary>
    internal static DateTime? ParseFineractDate(List<int>? dateParts)
    {
        if (dateParts == null || dateParts.Count < 3)
            return null;
        try
        {
            return new DateTime(dateParts[0], dateParts[1], dateParts[2]);
        }
        catch
        {
            return null;
        }
    }
}

