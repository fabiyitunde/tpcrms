using System.Net.Http.Json;
using System.Text.Json;
using CRMS.Domain.Common;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CRMS.Infrastructure.ExternalServices.SmartComply;

public partial class SmartComplyProvider : ISmartComplyProvider
{
    private readonly HttpClient _httpClient;
    private readonly SmartComplySettings _settings;
    private readonly ILogger<SmartComplyProvider> _logger;
    private readonly JsonSerializerOptions _jsonOptions;

    public SmartComplyProvider(
        HttpClient httpClient,
        IOptions<SmartComplySettings> settings,
        ILogger<SmartComplyProvider> logger)
    {
        _httpClient = httpClient;
        _settings = settings.Value;
        _logger = logger;
        
        _httpClient.BaseAddress = new Uri(_settings.BaseUrl);
        _httpClient.DefaultRequestHeaders.Add("x-access-token", _settings.ApiKey);
        _httpClient.Timeout = TimeSpan.FromSeconds(_settings.TimeoutSeconds);
        
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters =
            {
                new FlexibleDecimalConverter(),
                new FlexibleNullableDecimalConverter(),
                new FlexibleIntConverter(),
                new FlexibleDateTimeConverter(),
                new FlexibleNullableDateTimeConverter(),
                new FlexibleStringConverter(),
                new FlexibleCacCountryReferenceConverter(),
                new FlexibleCacAffiliateTypeReferenceConverter(),
                // Blanket safety net for every other value type (bool, long, double, Guid, …) and
                // their nullable forms — parses leniently and never throws. Keep last.
                new TolerantPrimitiveConverterFactory()
            }
        };
    }

    #region Individual Credit Reports

    public async Task<Result<SmartComplyIndividualCreditReport>> GetFirstCentralSummaryAsync(string bvn, CancellationToken ct = default)
    {
        return await GetIndividualCreditReportAsync(SmartComplyEndpoints.Individual.FirstCentralSummary, bvn, "FirstCentralSummary", ct);
    }

    public async Task<Result<SmartComplyIndividualCreditReport>> GetFirstCentralFullAsync(string bvn, CancellationToken ct = default)
    {
        return await GetIndividualCreditReportAsync(SmartComplyEndpoints.Individual.FirstCentralFull, bvn, "FirstCentralFull", ct);
    }

    public async Task<Result<SmartComplyCreditScore>> GetFirstCentralScoreAsync(string bvn, CancellationToken ct = default)
    {
        return await GetCreditScoreAsync(SmartComplyEndpoints.Individual.FirstCentralScore, bvn, "FirstCentral", ct);
    }

    public async Task<Result<SmartComplyIndividualCreditReport>> GetCreditRegistrySummaryAsync(string bvn, CancellationToken ct = default)
    {
        return await GetIndividualCreditReportAsync(SmartComplyEndpoints.Individual.CreditRegistrySummary, bvn, "CreditRegistrySummary", ct);
    }

    public async Task<Result<SmartComplyIndividualCreditReport>> GetCreditRegistryFullAsync(string bvn, CancellationToken ct = default)
    {
        return await GetIndividualCreditReportAsync(SmartComplyEndpoints.Individual.CreditRegistryFull, bvn, "CreditRegistryFull", ct);
    }

    public async Task<Result<SmartComplyIndividualCreditReport>> GetCreditRegistryAdvancedAsync(string bvn, CancellationToken ct = default)
    {
        return await GetIndividualCreditReportAsync(SmartComplyEndpoints.Individual.CreditRegistryAdvanced, bvn, "CreditRegistryAdvanced", ct);
    }

    public async Task<Result<SmartComplyCreditScore>> GetCRCScoreAsync(string bvn, CancellationToken ct = default)
    {
        return await GetCreditScoreAsync(SmartComplyEndpoints.Individual.CRCScore, bvn, "CRC", ct);
    }

    public async Task<Result<SmartComplyIndividualCreditReport>> GetCRCHistoryAsync(string bvn, CancellationToken ct = default)
    {
        return await GetIndividualCreditReportAsync(SmartComplyEndpoints.Individual.CRCHistory, bvn, "CRCHistory", ct);
    }

    public async Task<Result<SmartComplyIndividualCreditReport>> GetCRCFullAsync(string bvn, CancellationToken ct = default)
    {
        return await GetIndividualCreditReportAsync(SmartComplyEndpoints.Individual.CRCFull, bvn, "CRCFull", ct);
    }

    public async Task<Result<SmartComplyIndividualCreditReport>> GetCreditPremiumAsync(string bvn, CancellationToken ct = default)
    {
        return await GetIndividualCreditReportAsync(SmartComplyEndpoints.Individual.CreditPremium, bvn, "CreditPremium", ct);
    }

    private async Task<Result<SmartComplyIndividualCreditReport>> GetIndividualCreditReportAsync(
        string endpoint, string bvn, string reportType, CancellationToken ct)
    {
        try
        {
            _logger.LogInformation("Requesting {ReportType} for BVN {BvnMasked}", reportType, MaskBvn(bvn));

            var request = new { bvn };
            var response = await _httpClient.PostAsJsonAsync(endpoint, request, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("{ReportType} request failed: {StatusCode} - {Error}", 
                    reportType, response.StatusCode, errorContent);
                
                // Normalize to "not found" for consistent detection in the handler.
                // SmartComply uses 404 for identity not found, but 400 for "No credit data available"
                // — both mean the same thing: no bureau record exists for this person.
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound ||
                    errorContent.Contains("No credit data available", StringComparison.OrdinalIgnoreCase))
                    return Result.Failure<SmartComplyIndividualCreditReport>("Subject not found in credit bureau");

                return Result.Failure<SmartComplyIndividualCreditReport>(FormatApiError(response.StatusCode, errorContent));
            }

            var rawBody = await response.Content.ReadAsStringAsync(ct);
            return ParseIndividualReport(rawBody, reportType);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP error during {ReportType} request", reportType);
            return Result.Failure<SmartComplyIndividualCreditReport>($"Connection error: {ex.Message}");
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // True HTTP timeout (not app cancellation)
            _logger.LogError(ex, "Timeout during {ReportType} request", reportType);
            return Result.Failure<SmartComplyIndividualCreditReport>("Request timed out");
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate real cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during {ReportType} request", reportType);
            return Result.Failure<SmartComplyIndividualCreditReport>($"Unexpected error: {ex.Message}");
        }
    }

    private async Task<Result<SmartComplyCreditScore>> GetCreditScoreAsync(
        string endpoint, string bvn, string provider, CancellationToken ct)
    {
        try
        {
            _logger.LogInformation("Requesting {Provider} credit score for BVN {BvnMasked}", provider, MaskBvn(bvn));

            var request = new { bvn };
            var response = await _httpClient.PostAsJsonAsync(endpoint, request, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                return Result.Failure<SmartComplyCreditScore>(FormatApiError(response.StatusCode, errorContent));
            }

            // Read raw body first so we can log it on failure and avoid losing the stream
            var rawBody = await response.Content.ReadAsStringAsync(ct);
            return ParseCreditScore(rawBody, provider);
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during {Provider} credit score request", provider);
            return Result.Failure<SmartComplyCreditScore>($"Error: {ex.Message}");
        }
    }

    /// <summary>Reads an individual credit report body. Shared by the loan checks and the
    /// Diagnostics probe, so the probe shows exactly what a loan check would store.</summary>
    internal Result<SmartComplyIndividualCreditReport> ParseIndividualReport(string rawBody, string reportType)
    {
        SmartComplyResponse<IndividualCreditReportData>? result;
        try
        {
            result = JsonSerializer.Deserialize<SmartComplyResponse<IndividualCreditReportData>>(rawBody, _jsonOptions);
        }
        catch (JsonException jex)
        {
            _logger.LogError(jex, "{ReportType} deserialization failed", reportType);
            return Result.Failure<SmartComplyIndividualCreditReport>($"Report response parse error: {jex.Message}");
        }

        if (result == null || result.Data == null)
        {
            return Result.Failure<SmartComplyIndividualCreditReport>(result?.Message ?? "No data returned");
        }

        // A 200 "success" can still mean "no file on this person" — see ParseBusinessReport.
        if (result.Data.HasCreditHistory == false)
        {
            _logger.LogInformation("{ReportType}: bureau holds no credit history ({Message})", reportType, result.Data.Message);
            return Result.Failure<SmartComplyIndividualCreditReport>(
                $"Subject not found in credit bureau{(string.IsNullOrWhiteSpace(result.Data.Message) ? "" : $": {result.Data.Message}")}");
        }

        // SmartComply sometimes omits the success boolean and uses status string instead
        if (!result.IsSuccessful)
        {
            _logger.LogWarning("{ReportType} response has non-success status but data is present; status: {Status}, message: {Message}",
                reportType, result.Status, result.Message);
        }

        return Result.Success(MapToIndividualCreditReport(result.Data));
    }

    internal Result<SmartComplyCreditScore> ParseCreditScore(string rawBody, string provider)
    {
        _logger.LogDebug("{Provider} credit score raw response: {Body}",
            provider, rawBody.Length > 3000 ? rawBody[..3000] : rawBody);

        SmartComplyResponse<CreditScoreOnlyData>? result;
        try
        {
            result = JsonSerializer.Deserialize<SmartComplyResponse<CreditScoreOnlyData>>(rawBody, _jsonOptions);
        }
        catch (JsonException jex)
        {
            _logger.LogError(jex, "{Provider} credit score deserialization failed. Raw body: {Body}",
                provider, rawBody.Length > 3000 ? rawBody[..3000] : rawBody);
            return Result.Failure<SmartComplyCreditScore>($"Score response parse error: {jex.Message}");
        }

        if (result == null || result.Data?.Score == null)
        {
            _logger.LogWarning("{Provider} credit score returned null data or null score. success={Success}, status={Status}, message={Message}",
                provider, result?.Success, result?.Status, result?.Message);
            return Result.Failure<SmartComplyCreditScore>(result?.Message ?? "No score data returned");
        }

        var scoreDetail = result.Data.Score;

        // credit_scores_crc returns score under data.score.ficoScore.score (int) and ficoScore.rating (string)
        if (scoreDetail.FicoScore is { Score: > 0 } fico)
        {
            _logger.LogInformation("{Provider} FICO score found: {Score} ({Rating})", provider, fico.Score, fico.Rating);
            return Result.Success(new SmartComplyCreditScore(
                fico.Score,
                fico.Rating ?? "UNKNOWN",
                provider,
                result.Data.SearchedDate ?? DateTime.UtcNow
            ));
        }

        // Fall back to totalConsumerScore string (used by some other score endpoints)
        var parsedScore = scoreDetail.ParsedScore;
        _logger.LogInformation("{Provider} score — ficoScore={FicoPresent}, ficoScore.score={FicoScore}, totalConsumerScore={TotalConsumerScore}",
            provider,
            scoreDetail.FicoScore != null,
            scoreDetail.FicoScore?.Score,
            scoreDetail.TotalConsumerScore);

        return Result.Success(new SmartComplyCreditScore(
            parsedScore ?? 0,
            string.IsNullOrWhiteSpace(scoreDetail.Description) && parsedScore == null
                ? "NO SCORE"
                : scoreDetail.Description ?? "NO SCORE",
            provider,
            result.Data.SearchedDate ?? DateTime.UtcNow
        ));
    }

    public async Task<Result<SmartComplyIndividualCreditProbe>> ProbeIndividualCreditAsync(
        string bureau, string kind, string bvn, CancellationToken ct = default)
    {
        var key = (bureau.Trim().ToLowerInvariant(), kind.Trim().ToLowerInvariant());
        var (endpoint, label) = key switch
        {
            ("crc", "report") => (SmartComplyEndpoints.Individual.CRCFull, "CRC"),
            ("crc", "score") => (SmartComplyEndpoints.Individual.CRCScore, "CRC"),
            ("first_central", "report") => (SmartComplyEndpoints.Individual.FirstCentralFull, "FirstCentral"),
            ("first_central", "score") => (SmartComplyEndpoints.Individual.FirstCentralScore, "FirstCentral"),
            ("credit_registry", "report") => (SmartComplyEndpoints.Individual.CreditRegistryFull, "CreditRegistry"),
            ("premium", "report") => (SmartComplyEndpoints.Individual.CreditPremium, "CreditPremium"),
            _ => ((string?)null, "")
        };
        if (endpoint is null)
            return Result.Failure<SmartComplyIndividualCreditProbe>(
                $"Unsupported bureau/kind '{bureau}'/'{kind}'. Reports: crc, first_central, credit_registry, premium. Scores: crc, first_central.");

        try
        {
            _logger.LogInformation("Diagnostics: individual {Kind} from {Bureau} for BVN {BvnMasked}", key.Item2, label, MaskBvn(bvn));
            var response = await _httpClient.PostAsJsonAsync(endpoint, new { bvn }, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return Result.Failure<SmartComplyIndividualCreditProbe>($"SmartComply returned {(int)response.StatusCode}: {raw}");

            if (key.Item2 == "score")
            {
                var score = ParseCreditScore(raw, label);
                return Result.Success(new SmartComplyIndividualCreditProbe(
                    label, "score", raw, null, score.IsSuccess ? score.Value : null, score.IsSuccess ? null : score.Error,
                    JsonFieldAudit.Unread(raw, typeof(SmartComplyResponse<CreditScoreOnlyData>))));
            }

            var report = ParseIndividualReport(raw, label);
            return Result.Success(new SmartComplyIndividualCreditProbe(
                label, "report", raw, report.IsSuccess ? report.Value : null, null, report.IsSuccess ? null : report.Error,
                JsonFieldAudit.Unread(raw, typeof(SmartComplyResponse<IndividualCreditReportData>))));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Diagnostics: error fetching individual {Kind} from {Bureau}", kind, bureau);
            return Result.Failure<SmartComplyIndividualCreditProbe>($"Error: {ex.Message}");
        }
    }

    #endregion

    #region Business Credit Reports

    public async Task<Result<SmartComplyBusinessCreditReport>> GetCRCBusinessHistoryAsync(string rcNumber, CancellationToken ct = default)
    {
        return await GetBusinessCreditReportAsync(SmartComplyEndpoints.Business.CRCHistory, rcNumber, "CRCBusinessHistory", ct);
    }

    public async Task<Result<SmartComplyBusinessCreditReport>> GetFirstCentralBusinessAsync(string rcNumber, CancellationToken ct = default)
    {
        return await GetBusinessCreditReportAsync(SmartComplyEndpoints.Business.FirstCentral, rcNumber, "FirstCentralBusiness", ct);
    }

    public async Task<Result<SmartComplyBusinessCreditReport>> GetPremiumBusinessAsync(string rcNumber, CancellationToken ct = default)
    {
        return await GetBusinessCreditReportAsync(SmartComplyEndpoints.Business.Premium, rcNumber, "PremiumBusiness", ct);
    }

    public async Task<Result<string>> GetBusinessCreditRawJsonAsync(string bureau, string rcNumber, CancellationToken ct = default)
    {
        var endpoint = bureau.ToLowerInvariant() switch
        {
            "crc" => SmartComplyEndpoints.Business.CRCHistory,
            "first_central" => SmartComplyEndpoints.Business.FirstCentral,
            "premium" => SmartComplyEndpoints.Business.Premium,
            _ => null
        };
        if (endpoint is null)
            return Result.Failure<string>($"Unknown bureau '{bureau}'. Valid values: crc, first_central, premium.");

        var normalizedRc = BureauRegistrationNumber(rcNumber);

        try
        {
            _logger.LogInformation("Diagnostics: business credit raw JSON for {Bureau}, RC {Rc}", bureau, normalizedRc);
            var response = await _httpClient.PostAsJsonAsync(endpoint, new { registration_number = normalizedRc }, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);
            return response.IsSuccessStatusCode
                ? Result.Success(raw)
                : Result.Failure<string>($"SmartComply returned {(int)response.StatusCode}: {raw}");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Diagnostics: error fetching business credit raw JSON for {Bureau}", bureau);
            return Result.Failure<string>($"Error: {ex.Message}");
        }
    }

    private async Task<Result<SmartComplyBusinessCreditReport>> GetBusinessCreditReportAsync(
        string endpoint, string rcNumber, string reportType, CancellationToken ct)
    {
        try
        {
            var normalizedRc = BureauRegistrationNumber(rcNumber);

            _logger.LogInformation("Requesting {ReportType} for RC {RcNumber}", reportType, normalizedRc);

            var request = new { registration_number = normalizedRc };
            var response = await _httpClient.PostAsJsonAsync(endpoint, request, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("{ReportType} request failed: {StatusCode} - {Error}", 
                    reportType, response.StatusCode, errorContent);
                
                // Normalize to "not found" for consistent detection in the handler.
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound ||
                    errorContent.Contains("No credit data available", StringComparison.OrdinalIgnoreCase))
                    return Result.Failure<SmartComplyBusinessCreditReport>("Business not found in credit bureau");

                return Result.Failure<SmartComplyBusinessCreditReport>(FormatApiError(response.StatusCode, errorContent));
            }

            var rawBody = await response.Content.ReadAsStringAsync(ct);
            return ParseBusinessReport(rawBody, reportType);
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during {ReportType} request", reportType);
            return Result.Failure<SmartComplyBusinessCreditReport>($"Error: {ex.Message}");
        }
    }

    internal Result<SmartComplyBusinessCreditReport> ParseBusinessReport(string rawBody, string reportType)
    {
        SmartComplyResponse<BusinessCreditReportData>? result;
        try
        {
            result = JsonSerializer.Deserialize<SmartComplyResponse<BusinessCreditReportData>>(rawBody, _jsonOptions);
        }
        catch (JsonException jex)
        {
            _logger.LogError(jex, "{ReportType} deserialization failed", reportType);
            return Result.Failure<SmartComplyBusinessCreditReport>($"Report response parse error: {jex.Message}");
        }

        if (result == null || result.Data == null)
        {
            return Result.Failure<SmartComplyBusinessCreditReport>(result?.Message ?? "No data returned");
        }

        // CRC and First Central both answer HTTP 200 "success" for a company they hold no file on;
        // only has_credit_history says so. Without this the empty answer reads as a clean report.
        if (result.Data.HasCreditHistory == false)
        {
            _logger.LogInformation("{ReportType}: bureau holds no credit history ({Message})", reportType, result.Data.Message);
            return Result.Failure<SmartComplyBusinessCreditReport>(
                $"Business not found in credit bureau{(string.IsNullOrWhiteSpace(result.Data.Message) ? "" : $": {result.Data.Message}")}");
        }

        return Result.Success(MapToBusinessCreditReport(result.Data));
    }

    #endregion

    #region Loan Fraud Check

    public async Task<Result<SmartComplyLoanFraudResult>> CheckIndividualLoanFraudAsync(
        SmartComplyIndividualLoanRequest request, CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Checking individual loan fraud for {Name}", $"{request.FirstName} {request.LastName}");

            // multipart/form-data with the documented field names (identifier + identifier_type, not bvn).
            using var form = SmartComplyFraudForm.Individual(request);
            var response = await _httpClient.PostAsync(SmartComplyEndpoints.LoanFraud.FraudCheck, form, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return Result.Failure<SmartComplyLoanFraudResult>("Applicant not found for fraud check");
                    
                return Result.Failure<SmartComplyLoanFraudResult>(FormatApiError(response.StatusCode, errorContent));
            }

            var result = await response.Content.ReadFromJsonAsync<SmartComplyResponse<LoanFraudCheckData>>(_jsonOptions, ct);
            
            if (result == null || result.Data == null)
            {
                return Result.Failure<SmartComplyLoanFraudResult>(result?.Message ?? "No data returned");
            }

            return Result.Success(MapToLoanFraudResult(result.Data));
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during individual loan fraud check");
            return Result.Failure<SmartComplyLoanFraudResult>($"Error: {ex.Message}");
        }
    }

    public async Task<Result<SmartComplyLoanFraudResult>> CheckBusinessLoanFraudAsync(
        SmartComplyBusinessLoanRequest request, CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Checking business loan fraud for {Name}", request.BusinessName);

            using var form = SmartComplyFraudForm.Business(request);
            var response = await _httpClient.PostAsync(SmartComplyEndpoints.LoanFraud.FraudCheck, form, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return Result.Failure<SmartComplyLoanFraudResult>("Business not found for fraud check");
                    
                return Result.Failure<SmartComplyLoanFraudResult>(FormatApiError(response.StatusCode, errorContent));
            }

            var result = await response.Content.ReadFromJsonAsync<SmartComplyResponse<LoanFraudCheckData>>(_jsonOptions, ct);
            
            if (result == null || result.Data == null)
            {
                return Result.Failure<SmartComplyLoanFraudResult>(result?.Message ?? "No data returned");
            }

            return Result.Success(MapToLoanFraudResult(result.Data));
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during business loan fraud check");
            return Result.Failure<SmartComplyLoanFraudResult>($"Error: {ex.Message}");
        }
    }

    #endregion

    #region KYC/Identity Verification

    public async Task<Result<SmartComplyBvnResult>> VerifyBvnAsync(string bvn, CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Verifying BVN {BvnMasked}", MaskBvn(bvn));

            var request = new BvnVerificationRequest { Bvn = bvn };
            var response = await _httpClient.PostAsJsonAsync(SmartComplyEndpoints.KycNigeria.BVN, request, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                return Result.Failure<SmartComplyBvnResult>(FormatApiError(response.StatusCode, errorContent));
            }

            var result = await response.Content.ReadFromJsonAsync<SmartComplyResponse<BvnVerificationData>>(_jsonOptions, ct);
            
            if (result == null || result.Data == null)
            {
                return Result.Failure<SmartComplyBvnResult>(result?.Message ?? "Verification failed");
            }

            return Result.Success(new SmartComplyBvnResult(
                result.Data.FirstName,
                result.Data.MiddleName,
                result.Data.LastName,
                result.Data.DateOfBirth,
                result.Data.PhoneNumber1
            ));
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during BVN verification");
            return Result.Failure<SmartComplyBvnResult>($"Error: {ex.Message}");
        }
    }

    public async Task<Result<SmartComplyBvnAdvancedResult>> VerifyBvnAdvancedAsync(string bvn, string? dateOfBirth = null, CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Verifying BVN Advanced {BvnMasked}", MaskBvn(bvn));

            var request = new BvnAdvancedVerificationRequest { Bvn = bvn, DateOfBirth = string.IsNullOrWhiteSpace(dateOfBirth) ? null : dateOfBirth.Trim() };
            var response = await _httpClient.PostAsJsonAsync(SmartComplyEndpoints.KycNigeria.BVNAdvanced, request, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                return Result.Failure<SmartComplyBvnAdvancedResult>(FormatApiError(response.StatusCode, errorContent));
            }

            var result = await response.Content.ReadFromJsonAsync<SmartComplyResponse<BvnAdvancedData>>(_jsonOptions, ct);
            
            if (result == null || result.Data == null)
            {
                return Result.Failure<SmartComplyBvnAdvancedResult>(result?.Message ?? "Verification failed");
            }

            var data = result.Data;
            return Result.Success(new SmartComplyBvnAdvancedResult(
                data.Bvn, data.Image, data.Title, data.Gender,
                data.FirstName, data.MiddleName, data.LastName,
                data.DateOfBirth, data.PhoneNumber1, data.PhoneNumber2,
                data.MaritalStatus, data.StateOfOrigin, data.LgaOfOrigin,
                data.StateOfResidence, data.LgaOfResidence, data.ResidentialAddress,
                data.EnrollmentBank, data.EnrollmentBranch, data.RegistrationDate,
                data.LevelOfAccount, data.WatchListed
            ));
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during BVN Advanced verification");
            return Result.Failure<SmartComplyBvnAdvancedResult>($"Error: {ex.Message}");
        }
    }

    public async Task<Result<SmartComplyNinResult>> VerifyNinAsync(string nin, CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Verifying NIN");

            var request = new NinVerificationRequest { Nin = nin };
            var response = await _httpClient.PostAsJsonAsync(SmartComplyEndpoints.KycNigeria.NIN, request, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                return Result.Failure<SmartComplyNinResult>(FormatApiError(response.StatusCode, errorContent));
            }

            var result = await response.Content.ReadFromJsonAsync<SmartComplyResponse<NinVerificationData>>(_jsonOptions, ct);
            
            if (result == null || result.Data == null)
            {
                return Result.Failure<SmartComplyNinResult>(result?.Message ?? "Verification failed");
            }

            var data = result.Data;
            return Result.Success(new SmartComplyNinResult(
                data.Nin, data.FirstName, data.MiddleName, data.LastName,
                data.DateOfBirth, data.Gender, data.TelephoneNumber, data.Photo
            ));
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during NIN verification");
            return Result.Failure<SmartComplyNinResult>($"Error: {ex.Message}");
        }
    }

    public async Task<Result<SmartComplyTinResult>> VerifyTinAsync(string tin, CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Verifying TIN");

            var request = new TinVerificationRequest { TaxIdentificationNumber = tin };
            var response = await _httpClient.PostAsJsonAsync(SmartComplyEndpoints.KycNigeria.TIN, request, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                return Result.Failure<SmartComplyTinResult>(FormatApiError(response.StatusCode, errorContent));
            }

            var result = await response.Content.ReadFromJsonAsync<SmartComplyResponse<TinVerificationData>>(_jsonOptions, ct);
            
            if (result == null || result.Data == null)
            {
                return Result.Failure<SmartComplyTinResult>(result?.Message ?? "Verification failed");
            }

            var data = result.Data;
            return Result.Success(new SmartComplyTinResult(
                data.Search, data.TaxpayerName, data.CacRegNumber,
                data.TaxOffice, data.PhoneNumber, data.Email
            ));
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during TIN verification");
            return Result.Failure<SmartComplyTinResult>($"Error: {ex.Message}");
        }
    }

    public async Task<Result<SmartComplyCacResult>> VerifyCacAsync(string rcNumber, string companyName, string companyType = "RC", CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Verifying CAC (basic) for RC {RcNumber}", rcNumber);

            var request = new CacVerificationRequest
            {
                RegistrationNumber = NormalizeRegistrationNumber(rcNumber),
                CompanyName = companyName?.Trim() ?? "",
                CompanyType = string.IsNullOrWhiteSpace(companyType) ? "RC" : companyType.Trim().ToUpperInvariant(),
            };
            var response = await _httpClient.PostAsJsonAsync(SmartComplyEndpoints.KycNigeria.CAC, request, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("CAC (basic) lookup for RC {RcNumber} failed: {Status} {Body}", rcNumber, (int)response.StatusCode, errorContent);
                return Result.Failure<SmartComplyCacResult>(CacFailureText(response.StatusCode, errorContent, rcNumber));
            }

            var result = await response.Content.ReadFromJsonAsync<SmartComplyResponse<CacVerificationData>>(_jsonOptions, ct);

            if (result == null || result.Data == null)
                return Result.Failure<SmartComplyCacResult>(CacFailureText(response.StatusCode, result?.Message, rcNumber));

            var d = result.Data;
            return Result.Success(new SmartComplyCacResult(
                CompanyName: d.CompanyName,
                RcNumber: d.RcNumber,
                CompanyType: d.CompanyType,
                RegistrationDate: d.RegistrationDate,
                Address: d.Address,
                City: d.City,
                State: d.State,
                Email: d.Email,
                Status: d.Status,
                NatureOfBusiness: d.NatureOfBusiness,
                ShareCapital: d.ShareCapital,
                CompanyId: null,
                Directors: d.Directors?.Select(dir => new SmartComplyCacDirector(
                    Id: null,
                    Surname: null,
                    FirstName: null,
                    OtherName: null,
                    FullName: dir.Name,
                    Gender: null,
                    DateOfBirth: null,
                    Nationality: null,
                    Occupation: null,
                    Email: null,
                    PhoneNumber: null,
                    Address: null,
                    City: null,
                    State: null,
                    Lga: null,
                    Status: null,
                    IsChairman: null,
                    IsCorporate: null,
                    DateOfAppointment: dir.DateOfAppointment,
                    AffiliateType: dir.Designation,
                    TypeOfShares: null,
                    NumSharesAlloted: null,
                    IdentityNumber: null,
                    Country: null
                )).ToList() ?? []
            ));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during CAC (basic) verification");
            return Result.Failure<SmartComplyCacResult>(CacUnreachableText(ex));
        }
    }

    public async Task<Result<SmartComplyCacResult>> VerifyCacAdvancedAsync(string rcNumber, string companyName, string companyType = "RC", CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("Verifying CAC (advanced) for RC {RcNumber}", rcNumber);

            var request = new CacAdvancedVerificationRequest
            {
                RegistrationNumber = NormalizeRegistrationNumber(rcNumber),
                CompanyName = companyName,
                CompanyType = companyType
            };
            var response = await _httpClient.PostAsJsonAsync(SmartComplyEndpoints.KycNigeria.CACAdvanced, request, ct);

            var rawJson = await response.Content.ReadAsStringAsync(ct);

            if (_settings.DumpCacResponseToFile)
            {
                var path = Path.Combine(Path.GetTempPath(), $"smartcomply_cac_{rcNumber}_{DateTime.UtcNow:yyyyMMddHHmmss}.json");
                await File.WriteAllTextAsync(path, rawJson, ct);
                _logger.LogInformation("CAC raw response dumped to {Path}", path);
            }

            if (!response.IsSuccessStatusCode)
            {
                // The full answer goes to the log for us; the case sees plain words with no vendor in them.
                _logger.LogWarning("CAC (advanced) lookup for RC {RcNumber} failed: {Status} {Body}", rcNumber, (int)response.StatusCode, rawJson);
                return Result.Failure<SmartComplyCacResult>(CacFailureText(response.StatusCode, rawJson, rcNumber));
            }

            var result = System.Text.Json.JsonSerializer.Deserialize<SmartComplyResponse<CacAdvancedData>>(rawJson, _jsonOptions);

            if (result == null || result.Data == null)
                return Result.Failure<SmartComplyCacResult>(CacFailureText(response.StatusCode, rawJson, rcNumber));

            // Advanced endpoint returns status:"success" at top level (not a bool Success field)
            if (!string.IsNullOrEmpty(result.Status) && result.Status.ToLower() != "success" && !result.Success)
                return Result.Failure<SmartComplyCacResult>(CacFailureText(response.StatusCode, rawJson, rcNumber));

            var d = result.Data;
            return Result.Success(MapCacAdvancedToResult(d));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during CAC (advanced) verification");
            return Result.Failure<SmartComplyCacResult>(CacUnreachableText(ex));
        }
    }

    public async Task<Result<string>> GetCacAdvancedRawJsonAsync(string rcNumber, string companyName, string companyType = "RC", CancellationToken ct = default)
    {
        try
        {
            var request = new CacAdvancedVerificationRequest
            {
                RegistrationNumber = NormalizeRegistrationNumber(rcNumber),
                CompanyName = companyName,
                CompanyType = companyType
            };
            var response = await _httpClient.PostAsJsonAsync(SmartComplyEndpoints.KycNigeria.CACAdvanced, request, ct);
            var rawJson = await response.Content.ReadAsStringAsync(ct);

            return response.IsSuccessStatusCode
                ? Result.Success(rawJson)
                : Result.Failure<string>(FormatApiError(response.StatusCode, rawJson));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching raw CAC response for RC {RcNumber}", rcNumber);
            return Result.Failure<string>($"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// The business credit endpoints take the number with its entity prefix — they reject a bare
    /// number with "Expected format: RC12345, BN12345, or IT12345 (1-8 digits)" (verified live
    /// 2026-11-18). Keep a BN/IT/RC prefix as given (upper-cased, separators dropped) and only
    /// assume RC for a bare number, as stored RC numbers often are.
    /// </summary>
    internal static string BureauRegistrationNumber(string rcNumber)
    {
        var trimmed = rcNumber.Trim();
        foreach (var prefix in new[] { "RC", "BN", "IT" })
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return prefix + trimmed[prefix.Length..].TrimStart(' ', '-', '/', '.', ':');
        }
        return "RC" + trimmed;
    }

    /// <summary>
    /// SmartComply's CAC endpoints expect the bare registration number — the entity-type prefix
    /// (RC / BN / IT) is conveyed separately via company_type. Strip a leading prefix (and any
    /// separator) if a caller included one, e.g. "RC654321" or "RC-654321" -> "654321".
    /// </summary>
    private static string NormalizeRegistrationNumber(string rcNumber)
    {
        if (string.IsNullOrWhiteSpace(rcNumber)) return rcNumber;

        var trimmed = rcNumber.Trim();
        foreach (var prefix in new[] { "RC", "BN", "IT" })
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return trimmed[prefix.Length..].TrimStart(' ', '-', '/', '.', ':');
        }
        return trimmed;
    }

    internal static SmartComplyCacResult MapCacAdvancedToResult(CacAdvancedData d)
    {
        // The CAC Advanced `directors` array lists each person once per affiliate type (DIRECTOR,
        // SHAREHOLDER, PSC, …). In practice the affiliate type is often blank or unreliable, so:
        //   1. keep ACTIVE rows;
        //   2. prefer rows that clearly say DIRECTOR (collapses the duplicate rows when the data is
        //      complete) — but fall back to ALL active rows when no director marker is present, so
        //      sparse responses still return the people;
        //   3. dedupe by person so a complete response doesn't list the same person multiple times.
        var active = (d.Directors ?? [])
            .Where(r => string.Equals(r.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Resolve affiliate type from either field name (responses vary)
        static string? AffiliateTypeName(CacAdvancedDirectorData r) =>
            r.AffiliateTypeFk?.Name ?? r.AffiliateType?.Name;

        static bool IsDirectorOrShareholder(string? role) =>
            !string.IsNullOrWhiteSpace(role) && (
                role.Contains("DIRECTOR", StringComparison.OrdinalIgnoreCase) ||
                role.Contains("SHAREHOLDER", StringComparison.OrdinalIgnoreCase));

        var relevant = active.Where(r => IsDirectorOrShareholder(AffiliateTypeName(r))).ToList();

        // Fall back to all active rows for sparse payloads where no role label is set
        var directors = (relevant.Count > 0 ? relevant : active)
            .GroupBy(DirectorPersonKey)
            .Select(g => g.First())
            .Select(MapCacAdvancedDirector)
            .ToList();

        // Everyone active at the registry, whatever their role, so a case can show the whole picture
        // (secretaries and persons with significant control included). Same per-person dedupe.
        var affiliates = active
            .GroupBy(DirectorPersonKey)
            .Select(g => g.First())
            .Select(MapCacAdvancedDirector)
            .ToList();

        var headOffice = FirstNonBlank(d.CompanyAddress, d.Address, d.ResidenceAddress, d.ResidentialAddress);
        return new SmartComplyCacResult(
            CompanyName: d.CompanyName,
            RcNumber: d.RcNumber,
            CompanyType: !string.IsNullOrWhiteSpace(d.EntityType) ? d.EntityType : d.CompanyTypeRaw,
            RegistrationDate: d.RegistrationDate ?? d.RegistrationDateLegacy,
            Address: headOffice,
            City: d.City,
            State: d.State,
            Email: d.EmailAddress,
            Status: d.CompanyStatus,
            NatureOfBusiness: null,
            ShareCapital: null,
            CompanyId: d.CompanyId,
            Directors: directors,
            Lga: d.Lga,
            BranchAddress: string.IsNullOrWhiteSpace(d.BranchAddress) || string.Equals(d.BranchAddress?.Trim(), headOffice?.Trim(), StringComparison.OrdinalIgnoreCase) ? null : d.BranchAddress,
            RegistrationNumberRaw: string.IsNullOrWhiteSpace(d.Number) ? null : d.Number,
            SearchScore: d.SearchScore,
            Affiliates: affiliates
        );
    }

    /// <summary>A nested registry object (PSC information, residential address) flattened to one line
    /// of "key: value" pairs, or the scalar itself. Null when absent or empty.</summary>
    private static string? FlattenJson(System.Text.Json.JsonElement? element)
    {
        if (element is not { } e || e.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined)
            return null;
        if (e.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            var parts = e.EnumerateObject()
                .Where(p => p.Value.ValueKind is not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Object or System.Text.Json.JsonValueKind.Array))
                .Select(p => $"{p.Name}: {p.Value}")
                .Where(s => !s.EndsWith(": ", StringComparison.Ordinal))
                .ToList();
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }
        if (e.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var items = e.EnumerateArray().Select(x => FlattenJson(x)).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            return items.Count == 0 ? null : string.Join(" | ", items);
        }
        var text = e.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    // Stable per-person key for deduping the affiliate-row list. The row `id` is per-affiliate, not
    // per-person, so dedupe on the name; fall back to the row id only when the name is entirely blank.
    private static string DirectorPersonKey(CacAdvancedDirectorData r)
    {
        var name = string.Join(" ", new[] { r.Firstname, r.OtherName, r.Surname }
            .Where(s => !string.IsNullOrWhiteSpace(s))).Trim().ToUpperInvariant();
        return string.IsNullOrWhiteSpace(name) ? $"id:{r.Id}" : name;
    }

    private static SmartComplyCacDirector MapCacAdvancedDirector(CacAdvancedDirectorData dir)
    {
        var parts = new[] { dir.Firstname, dir.OtherName, dir.Surname }
            .Where(s => !string.IsNullOrWhiteSpace(s));
        var fullName = string.Join(" ", parts);

        return new SmartComplyCacDirector(
            Id: dir.Id,
            Surname: dir.Surname,
            FirstName: dir.Firstname,
            OtherName: string.IsNullOrWhiteSpace(dir.OtherName) ? null : dir.OtherName,
            FullName: string.IsNullOrWhiteSpace(fullName) ? null : fullName,
            Gender: dir.Gender,
            DateOfBirth: dir.DateOfBirth,
            Nationality: dir.Nationality,
            Occupation: dir.Occupation,
            Email: dir.Email,
            PhoneNumber: dir.PhoneNumber,
            Address: dir.Address,
            City: dir.City,
            State: dir.State,
            Lga: dir.Lga,
            Status: dir.Status,
            IsChairman: dir.IsChairman,
            IsCorporate: dir.IsCorporate,
            DateOfAppointment: dir.DateOfAppointment,
            AffiliateType: dir.AffiliateTypeFk?.Name ?? dir.AffiliateType?.Name,
            TypeOfShares: string.IsNullOrWhiteSpace(dir.TypeOfShares) ? null : dir.TypeOfShares,
            NumSharesAlloted: dir.NumSharesAlloted,
            IdentityNumber: string.IsNullOrWhiteSpace(dir.IdentityNumber) ? null : dir.IdentityNumber,
            Country: dir.CountryFk?.Name ?? dir.AffiliateCountry?.Name,
            IsDesignated: dir.IsDesignated,
            FormerName: Blank(dir.FormerName),
            FormerSurname: Blank(dir.FormerSurname),
            FormerFirstName: Blank(dir.FormerFirstName),
            FormerNationality: Blank(dir.FormerNationality),
            CorporationName: Blank(dir.CorporationName),
            CorporateRcNumber: Blank(dir.RcNumber),
            Postcode: Blank(dir.Postcode),
            StreetNumber: Blank(dir.StreetNumber),
            OtherDirectorshipDetails: Blank(dir.OtherDirectorshipDetails),
            PscInformation: FlattenJson(dir.AffiliatesPscInformation),
            FormType: Blank(dir.FormType)
        );

        static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    #endregion

    #region Mapping Helpers

    private static SmartComplyIndividualCreditReport MapToIndividualCreditReport(IndividualCreditReportData data)
    {
        var score = data.Score;
        
        return new SmartComplyIndividualCreditReport(
            data.Id,
            data.Bvn,
            data.Name,
            data.Phone,
            data.Gender,
            data.DateOfBirth,
            data.Address,
            data.Email,
            // CRC names first; First Central's names fill in only where CRC's are absent (a CRC
            // payload never carries them). An account in arrears or in bad condition is delinquent.
            new SmartComplyCreditSummary(
                Or(score?.TotalNoOfLoans, score?.FcTotalAccounts),
                score?.TotalNoOfInstitutions ?? 0,
                score?.TotalNoOfActiveLoans ?? 0,
                score?.TotalNoOfClosedLoans ?? 0,
                Or(score?.TotalNoOfPerformingLoans, score?.FcAccountsGoodCondition),
                Or(score?.TotalNoOfDelinquentFacilities,
                    Math.Max(score?.FcAccountsBadCondition ?? 0, score?.FcAccountsInArrears ?? 0)),
                score?.HighestLoanAmount ?? 0,
                Or(score?.TotalMonthlyInstallment, score?.FcMonthlyInstalment),
                score?.TotalBorrowed ?? 0,
                Or(score?.TotalOutstanding, score?.FcOutstandingDebt),
                Or(score?.TotalOverdue, score?.FcAmountInArrears),
                score?.MaxNoOfDays ?? 0,
                score?.CrcReportOrderNumber
            ),
            score?.Creditors?.Select(c => new SmartComplyCreditor(c.SubscriberId, c.Name, c.Phone, c.Address)).ToList() ?? [],
            score?.CreditEnquiries?.Select(e => new SmartComplyCreditEnquiry(e.LoanProvider, e.Reason, e.Date, e.ContactPhone)).ToList() ?? [],
            MapLoanPerformance(score?.LoanPerformance),
            MapLoanHistory(score?.LoanHistory),
            data.SearchedDate
        );
    }

    private static List<SmartComplyLoanPerformance> MapLoanPerformance(List<LoanPerformanceData>? rows) =>
        rows?.Select(p => new SmartComplyLoanPerformance(
            p.LoanProvider, p.AccountNumber, p.LoanAmount, p.OutstandingBalance,
            p.Status, p.PerformanceStatus, p.OverdueAmount, p.Type,
            p.LoanDuration, p.RepaymentFrequency, p.RepaymentBehavior,
            p.PaymentProfile, p.DateAccountOpened, p.LastUpdatedAt
        )).ToList() ?? [];

    private static List<SmartComplyLoanHistory> MapLoanHistory(List<LoanHistoryData>? rows) =>
        rows?.Select(h => new SmartComplyLoanHistory(
            h.LoanProvider, h.LoanProviderAddress, h.AccountNumber, h.Type,
            h.LoanAmount, h.InstallmentAmount, h.OverdueAmount, h.LastPaymentDate,
            h.LoanDuration, h.DisbursedDate, h.MaturityDate, h.PerformanceStatus,
            h.Status ?? h.LoanStatus, h.OutstandingBalance, h.Collateral, h.CollateralValue,
            h.PaymentHistory, h.LastUpdatedAt
        )).ToList() ?? [];

    private static int Or(int? crc, int? firstCentral) => crc is > 0 ? crc.Value : firstCentral ?? 0;
    private static decimal Or(decimal? crc, decimal? firstCentral) => crc is > 0 ? crc.Value : firstCentral ?? 0;

    private static SmartComplyBusinessCreditReport MapToBusinessCreditReport(BusinessCreditReportData data)
    {
        var score = data.Score;
        
        return new SmartComplyBusinessCreditReport(
            data.Id,
            data.BusinessRegNo,
            data.Name,
            data.Phone,
            data.DateOfRegistration,
            data.Address,
            data.Website,
            data.TaxIdentificationNumber,
            data.NoOfDirectors,
            data.Industry,
            data.BusinessType,
            data.Email,
            new SmartComplyBusinessCreditSummary(
                score?.TotalNoOfLoans ?? 0,
                score?.TotalNoOfActiveLoans ?? 0,
                score?.TotalNoOfClosedLoans ?? 0,
                score?.TotalNoOfInstitutions ?? 0,
                score?.TotalOverdue ?? 0,
                score?.TotalBorrowed ?? 0,
                score?.HighestLoanAmount ?? 0,
                score?.TotalOutstanding ?? 0,
                score?.TotalMonthlyInstallment ?? 0,
                score?.TotalNoOfOverdueAccounts ?? 0,
                score?.TotalNoOfPerformingLoans ?? 0,
                score?.TotalNoOfDelinquentFacilities ?? 0,
                score?.LastReportedDate,
                score?.CrcReportOrderNumber ?? score?.FirstCentralEnquiryResultID,
                score?.MaxNoOfDays ?? 0
            ),
            data.SearchedDate,
            MapLoanPerformance(score?.LoanPerformance),
            MapLoanHistory(score?.LoanHistory)
        );
    }

    private static SmartComplyLoanFraudResult MapToLoanFraudResult(LoanFraudCheckData data)
    {
        var applicantName = data.IsIndividual 
            ? $"{data.FirstName} {data.LastName}".Trim()
            : data.BusinessName;
        
        var applicantId = data.IsIndividual ? data.Bvn : data.RcNumber;

        SmartComplyFinancialAnalysis? financialAnalysis = null;
        if (data.KeyFinancialAnalysis != null)
        {
            var kfa = data.KeyFinancialAnalysis;
            financialAnalysis = new SmartComplyFinancialAnalysis(
                kfa.IncomeStability != null ? new SmartComplyRiskItem(kfa.IncomeStability.RiskScore, kfa.IncomeStability.Observation) : null,
                kfa.RepaymentDuration != null ? new SmartComplyRiskItem(kfa.RepaymentDuration.RiskScore, kfa.RepaymentDuration.Observation) : null,
                kfa.CollateralCoverage != null ? new SmartComplyRiskItem(kfa.CollateralCoverage.RiskScore, kfa.CollateralCoverage.Observation) : null,
                kfa.DebtServiceability != null ? new SmartComplyRiskItem(kfa.DebtServiceability.RiskScore, kfa.DebtServiceability.Observation) : null,
                kfa.DebtToIncomeRatio != null ? new SmartComplyRiskItem(kfa.DebtToIncomeRatio.RiskScore, kfa.DebtToIncomeRatio.Observation) : null
            );
        }

        SmartComplyLoanFraudHistory? history = null;
        if (data.History != null)
        {
            var h = data.History;
            history = new SmartComplyLoanFraudHistory(
                h.TotalNoOfLoans, h.TotalNoOfInstitutions, h.TotalNoOfActiveLoans,
                h.TotalNoOfClosedLoans, h.TotalNoOfPerformingLoans, h.TotalNoOfDelinquentFacilities,
                h.HighestLoanAmount, h.TotalBorrowed, h.TotalOutstanding, h.TotalOverdue
            );
        }

        return new SmartComplyLoanFraudResult(
            data.Id,
            applicantName,
            applicantId,
            data.IsIndividual,
            data.IsBusiness,
            data.FraudRiskScore,
            data.Recommendation,
            data.Status,
            financialAnalysis,
            history,
            data.DateCreated
        );
    }

    private static string? FirstNonBlank(params string?[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v;
        return null;
    }

    private static string MaskBvn(string bvn)
    {
        if (string.IsNullOrEmpty(bvn) || bvn.Length < 6)
            return "****";
        return $"****{bvn[^4..]}";
    }

    /// <summary>SmartComply answers a bad key with HTTP 400 and this text, not with 401.</summary>
    private const string AuthorizationFailedText = "Authorization Failed";

    private static bool IsKeyRejected(System.Net.HttpStatusCode statusCode, string? errorContent) =>
        statusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
        || (errorContent?.Contains(AuthorizationFailedText, StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// What a case officer reads when a CAC lookup fails: the vendor's own message, word for word,
    /// with only the JSON wrapper and the vendor's name removed. Their error code, when they send
    /// one, follows in square brackets. Keeping their exact wording is what makes a failure easy to
    /// identify and to raise with them; bank staff do not need to know which vendor it is. The raw
    /// body is logged for us as well.
    /// </summary>
    internal static string CacFailureText(System.Net.HttpStatusCode? statusCode, string? body, string rcNumber)
    {
        var text = (body ?? "").Trim();
        string? message = null, code = null;
        if (text.StartsWith('{'))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String)
                    message = m.GetString();
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object
                    && data.TryGetProperty("error_code", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.String)
                    code = c.GetString();
            }
            catch (System.Text.Json.JsonException) { }
        }
        else if (text.Length > 0 && !text.StartsWith('<'))
            message = text;   // a bare message; an HTML error page is not worth showing

        message = WithoutVendorName(message);
        if (string.IsNullOrWhiteSpace(message))
            return statusCode is { } s
                ? $"CAC lookup failed (HTTP {(int)s} {s})."
                : "CAC lookup failed.";
        var suffix = string.IsNullOrWhiteSpace(code) || message.Contains(code, StringComparison.OrdinalIgnoreCase) ? "" : $" [{code.Trim()}]";
        return message + suffix;
    }

    /// <summary>The lookup never got an answer: the .NET message, with the vendor's name (which
    /// appears in its host name) taken out.</summary>
    internal static string CacUnreachableText(Exception ex) =>
        "CAC lookup could not be completed: " + (WithoutVendorName(ex.Message) ?? "no response from the registry service.");

    /// <summary>Removes the vendor's name from a sentence and tidies the spaces it leaves behind.</summary>
    internal static string? WithoutVendorName(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var plain = System.Text.RegularExpressions.Regex.Replace(text, @"\s*\bSmartComply(?:'s)?\b\s*", " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        plain = System.Text.RegularExpressions.Regex.Replace(plain, @"\s+([,.;:!?])", "$1");
        plain = System.Text.RegularExpressions.Regex.Replace(plain, @"\s{2,}", " ").Trim();
        return plain.Length == 0 ? null : plain;
    }

    private static string FormatApiError(System.Net.HttpStatusCode statusCode, string? errorContent)
    {
        // A rejected key is a configuration fault on one host, not a problem with the subject. Name
        // it, and the host, so that two hosts with different keys cannot hide behind a generic message.
        if (IsKeyRejected(statusCode, errorContent))
            return $"API request failed: SmartComply rejected this server's API key ({AuthorizationFailedText} on host {Environment.MachineName}). Check SmartComply:ApiKey in that host's settings.";

        return string.IsNullOrWhiteSpace(errorContent) 
            ? $"API request failed: {statusCode}"
            : $"API request failed: {statusCode} - {errorContent}";
    }

    public async Task<SmartComplyAccessCheck> CheckAccessAsync(CancellationToken ct = default)
    {
        var host = Environment.MachineName;
        var hint = SmartComplyAccessCheck.HintFor(_settings.ApiKey);
        try
        {
            // No BVN: SmartComply validates the key first and the body second, so an accepted key
            // answers "bvn is required" and nothing is billed. On the consolidated path that is the
            // documented 400 bvn_required (confirmed live 2026-11-30); on the older path it is
            // crc_summary's "BVN is required.", where the behaviour was first confirmed.
            var endpoint = _settings.ConsolidatedCredit ? SmartComplyEndpoints.CreditV2.IndividualFull : SmartComplyEndpoints.Individual.CRCHistory;
            var response = await _httpClient.PostAsJsonAsync(endpoint, new { }, ct);
            var content = await response.Content.ReadAsStringAsync(ct);
            var message = TryReadMessage(content) ?? content.Trim();
            var code = TryReadErrorCode(content);

            if (IsKeyRejected(response.StatusCode, content) || code is "invalid_api_key" or "missing_api_key" or "api_key_disabled")
                return new SmartComplyAccessCheck(false, $"SmartComply rejected this host's API key: {message}", host, _settings.BaseUrl, hint);
            if (code == "bvn_required" || message.Contains("required", StringComparison.OrdinalIgnoreCase))
                return new SmartComplyAccessCheck(true, "SmartComply accepts this host's API key.", host, _settings.BaseUrl, hint);
            return new SmartComplyAccessCheck(false, $"Unexpected answer from SmartComply (HTTP {(int)response.StatusCode}): {Truncate(message, 300)}", host, _settings.BaseUrl, hint);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) // an HttpClient timeout is a TaskCanceledException too
        {
            return new SmartComplyAccessCheck(false, $"SmartComply could not be reached: {ex.Message}", host, _settings.BaseUrl, hint);
        }
    }

    private static string? TryReadMessage(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            return doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? TryReadErrorCode(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error_code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    #endregion
}
