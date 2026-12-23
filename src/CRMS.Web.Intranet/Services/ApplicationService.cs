using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CRMS.Application.Advisory.Commands;
using CRMS.Application.Advisory.DTOs;
using CRMS.Application.Advisory.Queries;
using CRMS.Application.Audit.DTOs;
using CRMS.Application.Audit.Queries;
using CRMS.Application.Collateral.Commands;
using CRMS.Application.Collateral.DTOs;
using CRMS.Application.Collateral.Queries;
using CRMS.Application.Committee.Commands;
using CRMS.Application.Committee.DTOs;
using CRMS.Application.Committee.Queries;
using CRMS.Application.Common;
using CRMS.Application.FinancialAnalysis.Commands;
using CRMS.Application.FinancialAnalysis.DTOs;
using CRMS.Application.FinancialAnalysis.Queries;
using CRMS.Application.Guarantor.Commands;
using CRMS.Application.Guarantor.DTOs;
using CRMS.Application.Guarantor.Queries;
using CRMS.Application.Identity.DTOs;
using CRMS.Application.Identity.Queries;
using CRMS.Application.LoanApplication.Commands;
using CRMS.Application.LoanApplication.DTOs;
using CRMS.Application.LoanApplication.Queries;
using CRMS.Application.LoanPack.Commands;
using CRMS.Application.OfferAcceptance.Commands;
using CRMS.Application.OfferAcceptance.Queries;
using CRMS.Application.ProductCatalog.DTOs;
using CRMS.Application.ProductCatalog.Queries;
using CRMS.Application.Reporting.DTOs;
using CRMS.Application.Reporting.Interfaces;
using CRMS.Application.Workflow.Commands;
using CRMS.Application.Workflow.DTOs;
using CRMS.Application.Workflow.Queries;
using CRMS.Domain.Aggregates.Collateral;
using CRMS.Domain.Aggregates.FinancialStatement;
using CRMS.Domain.Aggregates.Guarantor;
using CRMS.Domain.Aggregates.LoanApplication;
using CRMS.Domain.Common;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Interfaces;
using CRMS.Domain.ValueObjects;
using CRMS.Web.Intranet.Components.Pages.Applications.Modals;
using CRMS.Web.Intranet.Models;
using CRMS.Application.CreditBureau.DTOs;
using CRMS.Application.CreditBureau.Queries;
using CRMS.Application.Configuration.Commands;
using CRMS.Application.Configuration.DTOs;
using CRMS.Application.Configuration.Queries;
using CRMS.Web.Intranet.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CRMS.Web.Intranet.Services;

public partial class ApplicationService
{
    private readonly IServiceProvider _sp;

    private readonly IReportingService _reporting;

    private readonly ILogger<ApplicationService> _logger;

    private readonly BankSettings _bankSettings;

    public async Task<List<BureauReportInfo>> GetBureauReportsAsync(Guid loanApplicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<GetBureauReportsByLoanApplicationHandler>();
            var result = await handler.Handle(new GetBureauReportsByLoanApplicationQuery(loanApplicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<BureauReportInfo>();
            }
            return result.Data.Select(r => new BureauReportInfo
            {
                Id = r.Id,
                SubjectName = r.SubjectName,
                SubjectType = r.SubjectType,
                Provider = r.Provider,
                Status = r.Status,
                CreditScore = r.CreditScore,
                Rating = GetScoreGrade(r.CreditScore),
                IsScoreDerived = r.ScoreGrade == CRMS.Domain.Aggregates.CreditBureau.BureauReport.LegacyDerivedGrade,
                IsScoreUnavailable = r.ScoreGrade is CRMS.Domain.Aggregates.CreditBureau.BureauReport.ScoreUnavailableGrade
                    or CRMS.Domain.Aggregates.CreditBureau.BureauReport.NoBureauScoreGrade,
                HasNoBureauScore = r.ScoreGrade == CRMS.Domain.Aggregates.CreditBureau.BureauReport.NoBureauScoreGrade,
                Call = r.Call,
                TotalLoans = r.TotalAccounts,
                ActiveLoans = r.ActiveLoans,
                PerformingLoans = r.PerformingAccounts,
                ClosedLoans = r.ClosedAccounts,
                TotalExposure = r.TotalOutstandingBalance,
                HighestFacility = r.TotalCreditLimit,
                TotalOverdue = r.TotalOverdue,
                MaxDelinquencyDays = r.MaxDelinquencyDays,
                HasLegalIssues = r.HasLegalActions,
                ReportDate = r.CompletedAt ?? r.RequestedAt,
                FraudRiskScore = r.FraudRiskScore,
                FraudRecommendation = r.FraudRecommendation,
                PartyId = r.PartyId,
                PartyType = r.PartyType,
                ErrorMessage = r.ErrorMessage
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching bureau reports for application {Id}", loanApplicationId);
            return new List<BureauReportInfo>();
        }
    }

    /// <summary>What a run of the bureau checks came to, in one line for the case page.</summary>
    public static string BureauRunSummary(int completed, int notFound, int failed)
    {
        var parts = new List<string>();
        if (completed > 0) parts.Add($"{completed} with a report");
        if (notFound > 0) parts.Add($"{notFound} with no bureau file");
        if (failed > 0) parts.Add($"{failed} failed");
        return parts.Count == 0
            ? "Credit checks ran, but there was nothing to check."
            : $"Credit checks done: {string.Join(", ", parts)}." + (failed > 0 ? " Each failed card shows the bureau's message." : "");
    }

    public async Task<ApiResponse> RequestBureauChecksAsync(Guid applicationId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CreditBureau.Commands.ProcessLoanCreditChecksHandler>();
            var result = await handler.Handle(new CRMS.Application.CreditBureau.Commands.ProcessLoanCreditChecksCommand(applicationId, userId), CancellationToken.None);
            return result.IsSuccess && result.Data is { } run
                ? ApiResponse.Ok(BureauRunSummary(run.Successful, run.NotFound, run.Failed))
                : ApiResponse.Fail(result.Error ?? "Failed to run credit checks");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running credit checks for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to run credit checks: " + ex.Message);
        }
    }

    public async Task<ApiResponse> ForceRerunCreditChecksAsync(Guid applicationId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CreditBureau.Commands.ProcessLoanCreditChecksHandler>();
            var result = await handler.Handle(
                new CRMS.Application.CreditBureau.Commands.ProcessLoanCreditChecksCommand(applicationId, userId, ForceRefresh: true),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to force re-run credit checks");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error force-rerunning credit checks for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to force re-run credit checks: " + ex.Message);
        }
    }

    private static string GetScoreGrade(int? score)
    {
        if (!score.HasValue) return "N/A";
        return score.Value switch
        {
            >= 750 => "Excellent",
            >= 700 => "Good",
            >= 650 => "Fair",
            _ => "Poor"
        };
    }

    private static string MaskBvn(string? bvn)
    {
        if (string.IsNullOrWhiteSpace(bvn)) return "N/A";
        if (bvn.Length <= 4) return new string('*', bvn.Length);
        return $"*******{bvn[^4..]}";
    }

    public async Task<List<BankStatementInfo>> GetBankStatementsAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.StatementAnalysis.Queries.GetStatementsByLoanApplicationHandler>();
            var result = await handler.Handle(new CRMS.Application.StatementAnalysis.Queries.GetStatementsByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return new List<BankStatementInfo>();

            return result.Data.Select(s => new BankStatementInfo
            {
                Id = s.Id,
                AccountNumber = s.AccountNumber,
                AccountName = s.AccountName,
                BankName = s.BankName,
                PeriodStart = s.PeriodStart,
                PeriodEnd = s.PeriodEnd,
                MonthsCovered = s.MonthsCovered,
                OpeningBalance = s.OpeningBalance,
                ClosingBalance = s.ClosingBalance,
                Source = s.Source,
                IsInternal = s.IsInternal,
                TrustWeight = s.TrustWeight,
                AnalysisStatus = s.AnalysisStatus,
                VerificationStatus = s.VerificationStatus,
                TransactionCount = s.TransactionCount,
                OriginalFileName = s.OriginalFileName,
                TotalCredits = s.CashflowSummary?.TotalCredits,
                TotalDebits = s.CashflowSummary?.TotalDebits,
                AverageMonthlyBalance = s.CashflowSummary?.AverageMonthlyBalance,
                NetMonthlyCashflow = s.CashflowSummary?.NetCashflow,
                BouncedTransactions = s.CashflowSummary?.BouncedTransactionCount,
                GamblingTransactions = s.CashflowSummary?.GamblingTransactionCount,
                VerificationNotes = s.VerificationNotes
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching bank statements for application {Id}", applicationId);
            return new List<BankStatementInfo>();
        }
    }

    public async Task<ApiResponse<StatementUploadResult>> UploadExternalStatementAsync(Guid applicationId, UploadExternalStatementRequest request, Guid userId)
    {
        try
        {
            string? filePath = null;
            string? originalFileName = null;
            byte[]? fileBytes = null;

            if (request.File != null)
            {
                // Read into memory once — used for both storage upload and parsing
                const long maxSize = 10 * 1024 * 1024; // 10 MB
                using var ms = new System.IO.MemoryStream();
                using (var readStream = request.File.OpenReadStream(maxAllowedSize: maxSize))
                    await readStream.CopyToAsync(ms);
                fileBytes = ms.ToArray();

                var fileStorage = _sp.GetRequiredService<IFileStorageService>();
                var containerName = $"applications/{applicationId}/statements";
                using var uploadStream = new System.IO.MemoryStream(fileBytes);
                filePath = await fileStorage.UploadAsync(containerName, request.File.Name, uploadStream, request.File.ContentType);
                originalFileName = request.File.Name;
            }

            var fileFormat = request.File?.Name != null
                ? Path.GetExtension(request.File.Name).ToLowerInvariant() switch
                {
                    ".xlsx" or ".xls" => CRMS.Domain.Enums.StatementFormat.Excel,
                    ".csv"            => CRMS.Domain.Enums.StatementFormat.CSV,
                    _                 => CRMS.Domain.Enums.StatementFormat.PDF
                }
                : CRMS.Domain.Enums.StatementFormat.PDF;

            // Parse first so we can detect the real period and compute closing balance
            StatementParseResult? parseResult = null;
            if (fileBytes != null && request.File != null && fileFormat != CRMS.Domain.Enums.StatementFormat.PDF)
            {
                var parser = _sp.GetRequiredService<StatementFileParserService>();
                using var parseStream = new System.IO.MemoryStream(fileBytes);
                parseResult = parser.Parse(parseStream, request.File.Name, request.PeriodFrom, request.PeriodTo, request.OpeningBalance);
            }

            // Auto-detect period from actual transaction dates
            var periodFrom = request.PeriodFrom;
            var periodTo = request.PeriodTo;
            if (parseResult?.Transactions?.Count > 0)
            {
                periodFrom = parseResult.Transactions.Min(t => t.Date);
                periodTo = parseResult.Transactions.Max(t => t.Date);
                if (periodTo <= periodFrom) periodTo = periodFrom.AddDays(1);
            }

            // Auto-compute closing balance: opening + credits − debits
            var closingBalance = request.ClosingBalance;
            if (parseResult?.Transactions?.Count > 0)
            {
                var totalCredits = parseResult.Transactions.Sum(t => t.CreditAmount ?? 0m);
                var totalDebits  = parseResult.Transactions.Sum(t => t.DebitAmount  ?? 0m);
                closingBalance = request.OpeningBalance + totalCredits - totalDebits;
            }

            var handler = _sp.GetRequiredService<CRMS.Application.StatementAnalysis.Commands.UploadStatementHandler>();
            var command = new CRMS.Application.StatementAnalysis.Commands.UploadStatementCommand(
                request.AccountNumber,
                request.AccountName,
                request.BankName,
                periodFrom,
                periodTo,
                request.OpeningBalance,
                closingBalance,
                fileFormat,
                CRMS.Domain.Enums.StatementSource.ManualUpload,
                userId,
                originalFileName,
                filePath,
                applicationId
            );
            var result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess)
                return ApiResponse<StatementUploadResult>.Fail(result.Error ?? "Failed to upload statement");

            var uploadResult = new StatementUploadResult { StatementId = result.Data!.Id };

            if (parseResult != null)
            {
                uploadResult.ParsedTransactions = parseResult.Transactions;
                uploadResult.ParseMessage = parseResult.Success && parseResult.Transactions.Any()
                    ? $"{parseResult.Transactions.Count} transactions parsed from {parseResult.DetectedFormat}" +
                      (parseResult.SkippedRows > 0 ? $" ({parseResult.SkippedRows} rows skipped)" : "")
                    : parseResult.Error ?? "File saved — no transactions could be extracted automatically. Enter them manually.";
            }

            return ApiResponse<StatementUploadResult>.Ok(uploadResult);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading external statement for application {Id}", applicationId);
            return ApiResponse<StatementUploadResult>.Fail("Failed to upload statement");
        }
    }

    public async Task<ApiResponse> AddStatementTransactionsAsync(Guid statementId, List<StatementTransactionRow> rows)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.StatementAnalysis.Commands.AddTransactionsHandler>();
            var transactions = rows.Select(r =>
            {
                bool isDebit = (r.DebitAmount ?? 0m) > 0;
                return new CRMS.Application.StatementAnalysis.Commands.TransactionInput(
                    r.Date,
                    r.Description,
                    isDebit ? r.DebitAmount!.Value : r.CreditAmount!.Value,
                    isDebit ? CRMS.Domain.Enums.StatementTransactionType.Debit : CRMS.Domain.Enums.StatementTransactionType.Credit,
                    r.RunningBalance,
                    r.Reference
                );
            }).ToList();

            var command = new CRMS.Application.StatementAnalysis.Commands.AddTransactionsCommand(statementId, transactions);
            var result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess)
                return ApiResponse.Fail(result.Error ?? "Failed to add transactions");

            var savedCount = result.Data;
            var skipped = transactions.Count - savedCount;
            return skipped > 0
                ? ApiResponse.Ok($"{savedCount} transaction(s) saved; {skipped} were skipped because their dates fall outside the statement period.")
                : ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding transactions to statement {Id}", statementId);
            return ApiResponse.Fail("Failed to add transactions");
        }
    }

    public async Task<ApiResponse> VerifyStatementAsync(Guid statementId, Guid userId, string? notes = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.StatementAnalysis.Commands.VerifyStatementHandler>();
            var result = await handler.Handle(new CRMS.Application.StatementAnalysis.Commands.VerifyStatementCommand(statementId, userId, notes), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to verify statement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error verifying statement {Id}", statementId);
            return ApiResponse.Fail("Failed to verify statement");
        }
    }

    public async Task<ApiResponse> RejectStatementAsync(Guid statementId, Guid userId, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.StatementAnalysis.Commands.RejectStatementHandler>();
            var result = await handler.Handle(new CRMS.Application.StatementAnalysis.Commands.RejectStatementCommand(statementId, userId, reason), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to reject statement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rejecting statement {Id}", statementId);
            return ApiResponse.Fail("Failed to reject statement");
        }
    }

    public async Task<ApiResponse> AnalyzeStatementAsync(Guid statementId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.StatementAnalysis.Commands.AnalyzeStatementHandler>();
            var result = await handler.Handle(new CRMS.Application.StatementAnalysis.Commands.AnalyzeStatementCommand(statementId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to analyze statement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error analyzing statement {Id}", statementId);
            return ApiResponse.Fail("Failed to analyze statement");
        }
    }

    public async Task<ApiResponse> RefetchInternalBankStatementAsync(Guid applicationId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.StatementAnalysis.Commands.RefetchInternalBankStatementHandler>();
            var result = await handler.Handle(new CRMS.Application.StatementAnalysis.Commands.RefetchInternalBankStatementCommand(applicationId, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to re-fetch statement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error re-fetching internal bank statement for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to re-fetch statement");
        }
    }

    public async Task<ApiResponse> DeleteExternalStatementAsync(Guid statementId)
    {
        try
        {
            var repository = _sp.GetRequiredService<CRMS.Domain.Interfaces.IBankStatementRepository>();
            var unitOfWork = _sp.GetRequiredService<CRMS.Domain.Interfaces.IUnitOfWork>();
            var statement = await repository.GetByIdAsync(statementId);
            if (statement == null)
                return ApiResponse.Fail("Statement not found");
            if (statement.IsInternal)
                return ApiResponse.Fail("The own-bank statement cannot be deleted");
            repository.Delete(statement);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting bank statement {Id}", statementId);
            return ApiResponse.Fail("Failed to delete statement");
        }
    }

    public async Task<List<StatementTransactionInfo>> GetStatementTransactionsAsync(Guid statementId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.StatementAnalysis.Queries.GetStatementTransactionsHandler>();
            var result = await handler.Handle(new CRMS.Application.StatementAnalysis.Queries.GetStatementTransactionsQuery(statementId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return new List<StatementTransactionInfo>();

            return result.Data.Select(t => new StatementTransactionInfo
            {
                Id = t.Id,
                Date = t.Date,
                Description = t.Description,
                Amount = t.Amount,
                Type = t.Type,
                RunningBalance = t.RunningBalance,
                Reference = t.Reference,
                Category = t.Category,
                CategoryConfidence = t.CategoryConfidence,
                IsRecurring = t.IsRecurring
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching transactions for statement {Id}", statementId);
            return new List<StatementTransactionInfo>();
        }
    }

    public async Task<ApiResponse<CRMS.Web.Intranet.Models.CustomerInfo>> FetchCorporateDataAsync(string accountNumber)
    {
        try
        {
            var coreBanking = _sp.GetRequiredService<CRMS.Domain.Interfaces.ICoreBankingService>();
            var customerResult = await coreBanking.GetCustomerByAccountNumberAsync(accountNumber);
            if (customerResult.IsFailure)
                return ApiResponse<CRMS.Web.Intranet.Models.CustomerInfo>.Fail(customerResult.Error ?? "Account not found");

            var customer = customerResult.Value;
            if (customer.CustomerType != CRMS.Domain.Interfaces.CustomerType.Corporate)
                return ApiResponse<CRMS.Web.Intranet.Models.CustomerInfo>.Fail("Account is not a corporate account");

            // Fetch signatories from core banking (directors now come from SmartComply CAC)
            var signatoriesResult = await coreBanking.GetSignatoriesAsync(accountNumber);
            var signatories = signatoriesResult.IsSuccess
                ? signatoriesResult.Value.Select(s => new CRMS.Web.Intranet.Models.SignatoryInput
                  {
                      SignatoryId = s.SignatoryId,
                      FullName = s.FullName,
                      BVN = s.BVN,
                      Email = s.Email,
                      PhoneNumber = s.PhoneNumber,
                      Designation = s.Designation,
                      MandateType = s.MandateType
                  }).ToList()
                : new List<CRMS.Web.Intranet.Models.SignatoryInput>();

            // Fetch directors from core banking (for discrepancy comparison against SmartComply CAC)
            var directorsResult = await coreBanking.GetDirectorsAsync(customer.CustomerId);
            var cbsDirectors = directorsResult.IsSuccess
                ? directorsResult.Value.Select(d => new CRMS.Web.Intranet.Models.CbsDirectorInfo
                  {
                      FullName = d.FullName,
                      BVN = d.BVN,
                      Email = d.Email,
                      PhoneNumber = d.PhoneNumber,
                      DateOfBirth = d.DateOfBirth?.ToString("dd-MM-yyyy"),
                      Address = d.Address
                  }).ToList()
                : new List<CRMS.Web.Intranet.Models.CbsDirectorInfo>();

            var info = new CRMS.Web.Intranet.Models.CustomerInfo
            {
                AccountNumber = accountNumber,
                CompanyName = customer.FullName,
                // RC number intentionally left blank — user enters it for SmartComply lookup
                RegistrationNumber = string.Empty,
                Industry = string.Empty,
                IncorporationDate = null,
                Address = customer.Address ?? string.Empty,
                Email = customer.Email ?? string.Empty,
                Phone = customer.PhoneNumber ?? string.Empty,
                Signatories = signatories,
                CbsDirectors = cbsDirectors
            };
            return ApiResponse<CRMS.Web.Intranet.Models.CustomerInfo>.Ok(info);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching corporate data for {AccountNumber}", accountNumber);
            return ApiResponse<CRMS.Web.Intranet.Models.CustomerInfo>.Fail("Failed to fetch customer data");
        }
    }

    /// <summary>The signed-in user, for billing rows written by calls made straight from this facade.</summary>
    private Guid? AuthUserId()
    {
        try { return _sp.GetService<AuthService>()?.CurrentUser?.Id; }
        catch { return null; }
    }

    /// <summary>Whether SmartComply accepts this host's API key. Bills nothing.</summary>
    public async Task<ApiResponse<CRMS.Domain.Interfaces.SmartComplyAccessCheck>> CheckSmartComplyAccessAsync()
    {
        try
        {
            var provider = _sp.GetRequiredService<CRMS.Domain.Interfaces.ISmartComplyProvider>();
            return ApiResponse<CRMS.Domain.Interfaces.SmartComplyAccessCheck>.Ok(await provider.CheckAccessAsync());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking SmartComply access");
            return ApiResponse<CRMS.Domain.Interfaces.SmartComplyAccessCheck>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<byte[]>> DownloadCoreBankingAccountAsync(string accountNumber)
    {
        try
        {
            var cbs = _sp.GetRequiredService<CRMS.Domain.Interfaces.ICoreBankingService>();
            var result = await cbs.GetAccountRawJsonAsync(accountNumber.Trim());
            if (result.IsFailure)
                return ApiResponse<byte[]>.Fail(result.Error ?? "Core banking fetch failed");
            return ApiResponse<byte[]>.Ok(System.Text.Encoding.UTF8.GetBytes(result.Value));
        }
        catch (Exception ex)
        {
            return ApiResponse<byte[]>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<byte[]>> DownloadCacRawResponseAsync(string rcNumber, string companyName, string companyType = "RC")
    {
        try
        {
            using var _billing = CRMS.Application.Billing.BillingContext.Begin(CRMS.Domain.Aggregates.Billing.BillingFlow.Diagnostics, null, null, "Company", AuthUserId());
            var smartComply = _sp.GetRequiredService<CRMS.Domain.Interfaces.ISmartComplyProvider>();
            var result = await smartComply.GetCacAdvancedRawJsonAsync(rcNumber.Trim(), companyName, companyType);
            if (result.IsFailure)
                return ApiResponse<byte[]>.Fail(result.Error ?? "CAC fetch failed");
            return ApiResponse<byte[]>.Ok(System.Text.Encoding.UTF8.GetBytes(result.Value));
        }
        catch (Exception ex)
        {
            return ApiResponse<byte[]>.Fail(ex.Message);
        }
    }

    /// <summary>
    /// The raw body of one business credit call, to download. Any body with a status code counts as
    /// fetched, including a 404 or 503, because the point of the download is to see exactly what
    /// SmartComply sent. With <paramref name="strict"/> on, the answer is also read the way the loan
    /// checks read it, and that verdict (Completed, NotFound or Failed) comes back beside the body.
    /// </summary>
    public async Task<ApiResponse<CRMS.Application.CreditBureau.BusinessCreditDownload>> DownloadBusinessCreditRawAsync(string bureau, string rcNumber, bool strict = false)
    {
        try
        {
            using var _billing = CRMS.Application.Billing.BillingContext.Begin(CRMS.Domain.Aggregates.Billing.BillingFlow.Diagnostics, null, null, "Company", AuthUserId());
            var smartComply = _sp.GetRequiredService<CRMS.Domain.Interfaces.ISmartComplyProvider>();
            var rc = rcNumber.Trim();
            if (string.Equals(bureau, "consolidated", StringComparison.OrdinalIgnoreCase))
            {
                var pull = await smartComply.GetConsolidatedBusinessReportAsync(rc);
                if (string.IsNullOrEmpty(pull.RawJson))
                    return ApiResponse<CRMS.Application.CreditBureau.BusinessCreditDownload>.Fail(pull.ErrorMessage ?? "Business credit fetch failed");
                return ApiResponse<CRMS.Application.CreditBureau.BusinessCreditDownload>.Ok(new(
                    System.Text.Encoding.UTF8.GetBytes(pull.RawJson),
                    strict ? CRMS.Application.CreditBureau.BusinessCreditVerdict.OfConsolidated(pull, rc) : null));
            }
            var result = await smartComply.GetBusinessCreditRawJsonAsync(bureau, rc);
            if (result.IsFailure)
                return ApiResponse<CRMS.Application.CreditBureau.BusinessCreditDownload>.Fail(result.Error ?? "Business credit fetch failed");
            var label = bureau switch { "crc" => "CRC", "first_central" => "First Central", "premium" => "Premium", _ => bureau };
            return ApiResponse<CRMS.Application.CreditBureau.BusinessCreditDownload>.Ok(new(
                System.Text.Encoding.UTF8.GetBytes(result.Value),
                strict ? CRMS.Application.CreditBureau.BusinessCreditVerdict.OfLegacyBody(result.Value, label) : null));
        }
        catch (Exception ex)
        {
            return ApiResponse<CRMS.Application.CreditBureau.BusinessCreditDownload>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<CRMS.Domain.Interfaces.SmartComplyIndividualCreditProbe>> ProbeIndividualCreditAsync(string bureau, string kind, string bvn)
    {
        try
        {
            using var _billing = CRMS.Application.Billing.BillingContext.Begin(CRMS.Domain.Aggregates.Billing.BillingFlow.Diagnostics, null, null, "Individual", AuthUserId());
            var smartComply = _sp.GetRequiredService<CRMS.Domain.Interfaces.ISmartComplyProvider>();
            if (string.Equals(bureau, "consolidated", StringComparison.OrdinalIgnoreCase))
            {
                // One call, every bureau. Shown as the loan checks read it: the headline bureau's
                // figures in the older shape, with the raw body of the whole call to download.
                var pull = kind == "summary"
                    ? await smartComply.GetConsolidatedIndividualSummaryAsync(bvn.Trim())
                    : await smartComply.GetConsolidatedIndividualFullAsync(bvn.Trim());
                if (pull.Report is not { } report)
                    return ApiResponse<CRMS.Domain.Interfaces.SmartComplyIndividualCreditProbe>.Fail(pull.ErrorMessage ?? "Individual credit fetch failed");
                var headline = CRMS.Application.CreditBureau.ConsolidatedReportAdapter.Headline(report, preferScored: true);
                var answered = string.Join(", ", report.Answered.Select(s => s.BureauName));
                return ApiResponse<CRMS.Domain.Interfaces.SmartComplyIndividualCreditProbe>.Ok(new CRMS.Domain.Interfaces.SmartComplyIndividualCreditProbe(
                    "Consolidated", kind, pull.RawJson ?? "{}",
                    headline is null ? null : CRMS.Application.CreditBureau.ConsolidatedReportAdapter.ToIndividual(report, headline),
                    CRMS.Application.CreditBureau.ConsolidatedReportAdapter.ToScore(headline),
                    headline is null
                        ? $"No bureau answered with a file ({report.ReportStatus}). {string.Join(" ", report.Warnings)}"
                        : report.Partial ? $"Partial report: {string.Join(" ", report.Warnings)} Figures shown are {headline.BureauName}'s; bureaus with a file: {answered}." : null,
                    []));
            }
            var result = await smartComply.ProbeIndividualCreditAsync(bureau, kind, bvn.Trim());
            if (result.IsFailure)
                return ApiResponse<CRMS.Domain.Interfaces.SmartComplyIndividualCreditProbe>.Fail(result.Error ?? "Individual credit fetch failed");
            return ApiResponse<CRMS.Domain.Interfaces.SmartComplyIndividualCreditProbe>.Ok(result.Value);
        }
        catch (Exception ex)
        {
            return ApiResponse<CRMS.Domain.Interfaces.SmartComplyIndividualCreditProbe>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<CRMS.Web.Intranet.Models.CacLookupResult>> FetchCacDirectorsAsync(string rcNumber, string companyName, string companyType = "RC")
    {
        try
        {
            // From the new-application form, before the application exists; the flow is known, the case is not.
            using var _billing = CRMS.Application.Billing.BillingContext.Begin(CRMS.Domain.Aggregates.Billing.BillingFlow.Corporate, null, null, "Company", AuthUserId());
            var smartComply = _sp.GetRequiredService<CRMS.Domain.Interfaces.ISmartComplyProvider>();
            var result = await smartComply.VerifyCacAdvancedAsync(rcNumber.Trim(), companyName, companyType);
            if (result.IsFailure)
                return ApiResponse<CRMS.Web.Intranet.Models.CacLookupResult>.Fail(result.Error ?? "CAC lookup failed");

            var cac = result.Value;
            var lookupResult = new CRMS.Web.Intranet.Models.CacLookupResult
            {
                CompanyName = cac.CompanyName,
                RcNumber = cac.RcNumber,
                Status = cac.Status,
                RegistrationDate = cac.RegistrationDate,
                EntityType = cac.CompanyType,
                Address = cac.Address,
                City = cac.City,
                State = cac.State,
                CompanyId = cac.CompanyId,
                NatureOfBusiness = cac.NatureOfBusiness,
                ShareCapital = cac.ShareCapital,
                // The whole answer, kept on the case at creation so the paid-for lookup is not repeated.
                Profile = cac,
                RawJson = System.Text.Json.JsonSerializer.Serialize(cac),
                Directors = cac.Directors.Select(d => new CRMS.Web.Intranet.Models.CacDirectorEntry
                {
                    Id = d.Id,
                    FullName = d.FullName ?? $"{d.FirstName} {d.Surname}".Trim(),
                    Surname = d.Surname,
                    FirstName = d.FirstName,
                    OtherName = d.OtherName,
                    Gender = d.Gender,
                    DateOfBirth = d.DateOfBirth,
                    Occupation = d.Occupation,
                    Nationality = d.Nationality,
                    Email = d.Email,
                    PhoneNumber = d.PhoneNumber,
                    Address = d.Address,
                    City = d.City,
                    State = d.State,
                    IsChairman = d.IsChairman,
                    AffiliateType = d.AffiliateType,
                    TypeOfShares = d.TypeOfShares,
                    NumSharesAlloted = d.NumSharesAlloted,
                    DateOfAppointment = d.DateOfAppointment,
                    BvnInput = string.Empty
                }).ToList()
            };
            return ApiResponse<CRMS.Web.Intranet.Models.CacLookupResult>.Ok(lookupResult);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching CAC directors for RC {RcNumber}", rcNumber);
            return ApiResponse<CRMS.Web.Intranet.Models.CacLookupResult>.Fail("Failed to fetch directors from CAC");
        }
    }

    /// <summary>"Fetch from CAC" / "Refresh from CAC" on a corporate case. Billed; the handler
    /// refuses to charge again for a case that already has a profile unless forceRefresh is set.</summary>
    public async Task<ApiResponse> FetchCorporateCacDetailsAsync(Guid applicationId, Guid userId, bool forceRefresh = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.LoanApplication.Commands.FetchCorporateCacDetailsHandler>();
            var result = await handler.Handle(
                new CRMS.Application.LoanApplication.Commands.FetchCorporateCacDetailsCommand(applicationId, userId, forceRefresh), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "CAC lookup failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching CAC details for corporate application {ApplicationId}", applicationId);
            return ApiResponse.Fail("CAC lookup failed");
        }
    }

    public async Task<ApiResponse> UpdatePartyInfoAsync(Guid applicationId, Guid partyId, string? bvn, decimal? shareholdingPercent, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.LoanApplication.Commands.UpdatePartyInfoHandler>();
            var result = await handler.Handle(new CRMS.Application.LoanApplication.Commands.UpdatePartyInfoCommand(applicationId, partyId, bvn, shareholdingPercent, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update party info");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating party info for party {PartyId}", partyId);
            return ApiResponse.Fail("Failed to update party info");
        }
    }

    public async Task<CollateralDetailDto?> GetCollateralDetailAsync(Guid collateralId)
    {
        try
        {
            GetCollateralByIdHandler handler = _sp.GetRequiredService<GetCollateralByIdHandler>();
            ApplicationResult<CollateralDto> result = await handler.Handle(new GetCollateralByIdQuery(collateralId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return null;
            }
            CollateralDto c = result.Data;
            return new CollateralDetailDto
            {
                Id = c.Id,
                CollateralReference = c.CollateralReference,
                Type = c.Type,
                Status = c.Status,
                PerfectionStatus = c.PerfectionStatus,
                Description = c.Description,
                AssetIdentifier = c.AssetIdentifier,
                Location = c.Location,
                OwnerName = c.OwnerName,
                OwnershipType = c.OwnershipType,
                IndicativeValue = c.IndicativeValue,
                MarketValue = c.MarketValue,
                ForcedSaleValue = c.ForcedSaleValue,
                AcceptableValue = c.AcceptableValue,
                ValuerAcceptableValue = c.ValuerAcceptableValue,
                HaircutPercentage = c.HaircutPercentage,
                ValuationBasis = c.ValuationBasis,
                ValuerName = c.ValuerName,
                ValuerCompany = c.ValuerCompany,
                ValuationReportPath = c.ValuationReportPath,
                Currency = c.Currency,
                CollateralTypeConfigId = c.CollateralTypeConfigId,
                LastValuationDate = c.LastValuationDate,
                LienType = c.LienType,
                LienReference = c.LienReference,
                LienRegistrationDate = c.LienRegistrationDate,
                IsInsured = c.IsInsured,
                InsurancePolicyNumber = c.InsurancePolicyNumber,
                InsuredValue = c.InsuredValue,
                InsuranceExpiryDate = c.InsuranceExpiryDate,
                CreatedAt = c.CreatedAt,
                ApprovedAt = c.ApprovedAt,
                RejectionReason = c.RejectionReason,
                Documents = c.Documents.Select(d => new CollateralDocumentInfo
                {
                    Id = d.Id,
                    DocumentType = d.DocumentType,
                    FileName = d.FileName,
                    FileSizeBytes = d.FileSizeBytes,
                    IsVerified = d.IsVerified,
                    UploadedAt = d.UploadedAt,
                    Description = d.Description
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching collateral detail for {CollateralId}", collateralId);
            return null;
        }
    }

    public async Task<ApiResponse> UpdateCollateralAsync(Guid collateralId, UpdateCollateralRequest request)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Collateral.Commands.UpdateCollateralHandler>();
            var command = new Application.Collateral.Commands.UpdateCollateralCommand(
                collateralId,
                Enum.Parse<CollateralType>(request.Type, ignoreCase: true),
                request.Description,
                request.AssetIdentifier,
                request.Location,
                request.OwnerName,
                request.OwnershipType);
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update collateral");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating collateral {CollateralId}", collateralId);
            return ApiResponse.Fail("Failed to update collateral");
        }
    }

    public async Task<GuarantorDetailDto?> GetGuarantorDetailAsync(Guid guarantorId)
    {
        try
        {
            GetGuarantorByIdHandler handler = _sp.GetRequiredService<GetGuarantorByIdHandler>();
            ApplicationResult<GuarantorDto> result = await handler.Handle(new GetGuarantorByIdQuery(guarantorId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return null;
            }
            GuarantorDto g = result.Data;
            return new GuarantorDetailDto
            {
                Id = g.Id,
                GuarantorReference = g.GuarantorReference,
                Type = g.Type,
                Status = g.Status,
                GuaranteeType = g.GuaranteeType,
                FullName = g.FullName,
                BVN = g.BVN,
                Email = g.Email,
                Phone = g.Phone,
                Address = g.Address,
                RelationshipToApplicant = g.RelationshipToApplicant,
                IsDirector = g.IsDirector,
                IsShareholder = g.IsShareholder,
                ShareholdingPercentage = g.ShareholdingPercentage,
                Occupation = g.Occupation,
                EmployerName = g.EmployerName,
                MonthlyIncome = g.MonthlyIncome,
                DeclaredNetWorth = g.DeclaredNetWorth,
                VerifiedNetWorth = g.VerifiedNetWorth,
                GuaranteeLimit = g.GuaranteeLimit,
                IsUnlimited = g.IsUnlimited,
                GuaranteeStartDate = g.GuaranteeStartDate,
                GuaranteeEndDate = g.GuaranteeEndDate,
                CreditScore = g.CreditScore,
                CreditScoreGrade = g.CreditScoreGrade,
                CreditCheckDate = g.CreditCheckDate,
                HasCreditIssues = g.HasCreditIssues,
                CreditIssuesSummary = g.CreditIssuesSummary,
                ExistingGuaranteeCount = g.ExistingGuaranteeCount,
                TotalExistingGuarantees = g.TotalExistingGuarantees,
                HasSignedGuaranteeAgreement = g.HasSignedGuaranteeAgreement,
                AgreementSignedDate = g.AgreementSignedDate,
                CreatedAt = g.CreatedAt,
                ApprovedAt = g.ApprovedAt,
                RejectionReason = g.RejectionReason
            };
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching guarantor detail for {GuarantorId}", guarantorId);
            return null;
        }
    }

    public async Task<ApiResponse> UpdateGuarantorAsync(Guid guarantorId, UpdateGuarantorRequest request)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Guarantor.Commands.UpdateGuarantorHandler>();
            var command = new Application.Guarantor.Commands.UpdateGuarantorCommand(
                guarantorId,
                Enum.Parse<GuaranteeType>(request.GuaranteeType, ignoreCase: true),
                request.FullName,
                request.BVN,
                request.Email,
                request.Phone,
                request.Address,
                request.Relationship,
                request.IsDirector,
                request.IsShareholder,
                request.ShareholdingPercentage,
                request.Occupation,
                request.EmployerName,
                request.MonthlyIncome,
                request.DeclaredNetWorth,
                request.GuaranteeLimit);
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update guarantor");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating guarantor {GuarantorId}", guarantorId);
            return ApiResponse.Fail("Failed to update guarantor");
        }
    }

    public ApplicationService(IServiceProvider sp, IReportingService reporting, ILogger<ApplicationService> logger, IOptions<BankSettings> bankSettings)
    {
        _sp = sp;
        _reporting = reporting;
        _logger = logger;
        _bankSettings = bankSettings.Value;
    }

    public async Task<DashboardSummary> GetDashboardSummaryAsync()
    {
        try
        {
            DashboardSummaryDto data = await _reporting.GetDashboardSummaryAsync();
            
            // Get applications by status breakdown
            var applicationsByStatus = new List<ApplicationByStatus>();
            // LoanFunnel.Submitted is already the total of all applications in the window.
            var total = data.LoanFunnel.Submitted;
            if (total > 0)
            {
                if (data.LoanFunnel.InReview > 0)
                    applicationsByStatus.Add(new ApplicationByStatus { Status = "In Progress", Count = data.LoanFunnel.InReview, Percentage = Math.Round((decimal)data.LoanFunnel.InReview / total * 100, 0) });
                if (data.PendingActions.PendingApplications > 0)
                    applicationsByStatus.Add(new ApplicationByStatus { Status = "Pending Review", Count = data.PendingActions.PendingApplications, Percentage = Math.Round((decimal)data.PendingActions.PendingApplications / total * 100, 0) });
                if (data.LoanFunnel.Approved + data.LoanFunnel.Disbursed > 0)
                    applicationsByStatus.Add(new ApplicationByStatus { Status = "Approved", Count = data.LoanFunnel.Approved + data.LoanFunnel.Disbursed, Percentage = Math.Round((decimal)(data.LoanFunnel.Approved + data.LoanFunnel.Disbursed) / total * 100, 0) });
                if (data.LoanFunnel.Rejected > 0)
                    applicationsByStatus.Add(new ApplicationByStatus { Status = "Rejected", Count = data.LoanFunnel.Rejected, Percentage = Math.Round((decimal)data.LoanFunnel.Rejected / total * 100, 0) });
            }
            
            // Get recent activity from workflow transition logs
            var recentActivities = new List<RecentActivity>();
            try
            {
                var auditLogs = await GetAuditLogsAsync(null, DateTime.UtcNow.AddDays(-7), DateTime.UtcNow);
                recentActivities = auditLogs
                    .Where(l => l.EntityType == "LoanApplication" || l.EntityType == "Workflow")
                    .Take(6)
                    .Select(l => new RecentActivity
                    {
                        ApplicationId = Guid.TryParse(l.EntityId, out var id) ? id : Guid.Empty,
                        ApplicationNumber = l.EntityId ?? "",
                        Action = l.Action.ToLower().Replace("_", " "),
                        PerformedBy = l.UserName,
                        Timestamp = l.Timestamp
                    })
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not fetch recent activities for dashboard");
            }
            
            return new DashboardSummary
            {
                // LoanFunnel.Submitted is already the total count of applications in the window;
                // adding InReview/Approved would double-count the same records.
                TotalApplications = data.LoanFunnel.Submitted,
                PendingApplications = data.PendingActions.PendingApplications,
                ApprovedThisMonth = data.LoanFunnel.Approved,
                RejectedThisMonth = data.LoanFunnel.Rejected,
                TotalDisbursedAmount = data.LoanFunnel.DisbursedAmount,
                AverageProcessingDays = data.Performance.AverageProcessingTimeDays,
                MyPendingTasks = data.PendingActions.PendingApplications,
                OverdueApplications = data.PendingActions.OverdueSLAs,
                ApplicationsGrowthPercent = (int)data.Performance.MonthOverMonthGrowth,
                ApprovalRateChange = 0, // Would need historical data to calculate
                ApplicationsByStatus = applicationsByStatus,
                RecentActivities = recentActivities
            };
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching dashboard summary");
            return new DashboardSummary();
        }
    }

    public async Task<NampDashboardSummary> GetNampDashboardSummaryAsync()
    {
        try
        {
            NampDashboardSummaryDto data = await _reporting.GetNampDashboardSummaryAsync();
            return new NampDashboardSummary
            {
                TotalApplications = data.TotalApplications,
                InPipeline = data.InPipeline,
                Approved = data.Approved,
                Declined = data.Declined,
                ActiveLoans = data.ActiveLoans,
                ActiveLoanValue = data.ActiveLoanValue,
                NewThisMonth = data.NewThisMonth,
                ApplicationsGrowthPercent = (int)data.MonthOverMonthGrowth,
                ByStatus = data.ByStatus
                    .Select(s => new ApplicationByStatus
                    {
                        Status = HumanizeStatus(s.Status),
                        Count = s.Count,
                        Percentage = s.Percentage
                    })
                    .ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching NAMP dashboard summary");
            return new NampDashboardSummary();
        }
    }

    private static string HumanizeStatus(string status)
        => System.Text.RegularExpressions.Regex.Replace(status, "(?<=[a-z])(?=[A-Z])", " ");

    public async Task<List<PendingTask>> GetMyPendingTasksAsync(Guid userId)
    {
        try
        {
            GetMyWorkflowQueueHandler handler = _sp.GetRequiredService<GetMyWorkflowQueueHandler>();
            ApplicationResult<List<WorkflowInstanceSummaryDto>> result = await handler.Handle(new GetMyWorkflowQueueQuery(userId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<PendingTask>();
            }

            var loanRepo = _sp.GetRequiredService<ILoanApplicationRepository>();
            var tasks = new List<PendingTask>();
            foreach (var t in result.Data)
            {
                var loan = await loanRepo.GetByIdAsync(t.LoanApplicationId);
                tasks.Add(new PendingTask
                {
                    ApplicationId = t.LoanApplicationId,
                    ApplicationNumber = t.ApplicationNumber,
                    CustomerName = t.CustomerName,
                    Stage = t.CurrentStatus,
                    RequiredAction = t.CurrentStageDisplayName,
                    DueDate = (t.SLADueAt ?? DateTime.UtcNow.AddDays(3.0)),
                    Amount = loan?.RequestedAmount.Amount ?? 0m,
                    ProductName = loan?.ProductCode ?? ""
                });
            }
            return tasks;
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching pending tasks");
            return new List<PendingTask>();
        }
    }

    public async Task<List<LoanApplicationSummary>> GetAllVisibleApplicationsAsync(
        Guid? userLocationId, string? userRole, Guid? userId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<GetAllVisibleApplicationsHandler>();
            var result = await handler.Handle(
                new GetAllVisibleApplicationsQuery(userLocationId, userRole, userId),
                CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return [];
            return result.Data.Select(a => new LoanApplicationSummary
            {
                Id = a.Id,
                ApplicationNumber = a.ApplicationNumber,
                CustomerName = a.CustomerName,
                ProductName = a.ProductCode,
                RequestedAmount = a.RequestedAmount,
                Status = a.Status,
                CreatedAt = a.CreatedAt
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching all visible applications");
            return [];
        }
    }

    public Task<(List<LoanApplicationSummary> Items, int TotalCount)> GetApplicationsByStatusAsync(string? status)
        => GetApplicationsByStatusAsync(status, null, null, null);

    public async Task<(List<LoanApplicationSummary> Items, int TotalCount)> GetApplicationsByStatusAsync(
        string? status, Guid? userLocationId, string? userRole, Guid? userId)
    {
        try
        {
            if (string.IsNullOrEmpty(status))
            {
                return (Items: new List<LoanApplicationSummary>(), TotalCount: 0);
            }
            LoanApplicationStatus statusEnum = Enum.Parse<LoanApplicationStatus>(status, ignoreCase: true);
            GetLoanApplicationsByStatusHandler handler = _sp.GetRequiredService<GetLoanApplicationsByStatusHandler>();
            ApplicationResult<List<LoanApplicationSummaryDto>> result = await handler.Handle(
                new GetLoanApplicationsByStatusQuery(statusEnum, userLocationId, userRole, userId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return (Items: new List<LoanApplicationSummary>(), TotalCount: 0);
            }
            List<LoanApplicationSummary> items = result.Data.Select((LoanApplicationSummaryDto a) => new LoanApplicationSummary
            {
                Id = a.Id,
                ApplicationNumber = a.ApplicationNumber,
                CustomerName = a.CustomerName,
                ProductName = a.ProductCode,
                RequestedAmount = a.RequestedAmount,
                Status = a.Status,
                CreatedAt = a.CreatedAt
            }).ToList();
            return (Items: items, TotalCount: items.Count);
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching applications by status");
            return (Items: new List<LoanApplicationSummary>(), TotalCount: 0);
        }
    }

    public async Task<List<LoanApplicationSummary>> GetMyApplicationsAsync(Guid userId)
    {
        try
        {
            GetMyLoanApplicationsHandler handler = _sp.GetRequiredService<GetMyLoanApplicationsHandler>();
            ApplicationResult<List<LoanApplicationSummaryDto>> result = await handler.Handle(new GetMyLoanApplicationsQuery(userId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<LoanApplicationSummary>();
            }
            return result.Data.Select((LoanApplicationSummaryDto a) => new LoanApplicationSummary
            {
                Id = a.Id,
                ApplicationNumber = a.ApplicationNumber,
                CustomerName = a.CustomerName,
                ProductName = a.ProductCode,
                RequestedAmount = a.RequestedAmount,
                Status = a.Status,
                CreatedAt = a.CreatedAt
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching my applications");
            return new List<LoanApplicationSummary>();
        }
    }

    public async Task<List<LoanApplicationSummary>> GetApplicationsForCommitteeMemberAsync(Guid userId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var committeeRepo = scope.ServiceProvider.GetRequiredService<ICommitteeReviewRepository>();
            var loanRepo = scope.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();

            var reviews = await committeeRepo.GetByMemberUserIdAsync(userId);
            if (!reviews.Any()) return [];

            var loanAppIds = reviews.Select(r => r.LoanApplicationId).Distinct().ToList();
            var result = new List<LoanApplicationSummary>();
            foreach (var loanAppId in loanAppIds)
            {
                var app = await loanRepo.GetByIdAsync(loanAppId);
                if (app == null) continue;
                result.Add(new LoanApplicationSummary
                {
                    Id = app.Id,
                    ApplicationNumber = app.ApplicationNumber,
                    CustomerName = app.CustomerName,
                    ProductName = app.ProductCode,
                    RequestedAmount = app.RequestedAmount.Amount,
                    Status = app.Status.ToString(),
                    CreatedAt = app.CreatedAt
                });
            }
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching committee member applications for user {UserId}", userId);
            return [];
        }
    }

    public async Task<LoanApplicationDetail?> GetApplicationDetailAsync(Guid id)
    {
        try
        {
            GetLoanApplicationByIdHandler handler = _sp.GetRequiredService<GetLoanApplicationByIdHandler>();
            ApplicationResult<LoanApplicationDto> result = await handler.Handle(new GetLoanApplicationByIdQuery(id), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return null;
            }
            LoanApplicationDto app = result.Data;
            LoanApplicationDetail loanApplicationDetail = new LoanApplicationDetail
            {
                Id = app.Id,
                ApplicationNumber = app.ApplicationNumber,
                Status = app.Status,
                Customer = new CRMS.Web.Intranet.Models.CustomerInfo
                {
                    AccountNumber = app.AccountNumber,
                    CompanyName = app.CustomerName,
                    RegistrationNumber = app.RegistrationNumber ?? string.Empty,
                    IncorporationDate = app.IncorporationDate
                },
                Cac = app.CacFetchedAt.HasValue
                    ? new CRMS.Web.Intranet.Models.CacCompanyInfo
                    {
                        Status = app.CacStatus,
                        EntityType = app.CacEntityType,
                        RegistrationDate = app.CacRegistrationDate,
                        NatureOfBusiness = app.CacNatureOfBusiness,
                        ShareCapital = app.CacShareCapital,
                        CompanyId = app.CacCompanyId,
                        Address = app.CacAddress,
                        City = app.CacCity,
                        State = app.CacState,
                        FetchedAt = app.CacFetchedAt,
                        Profile = app.CacProfile
                    }
                    : null,
                Loan = new CRMS.Web.Intranet.Models.LoanInfo
                {
                    ProductId = app.LoanProductId,
                    ProductName = app.ProductCode,
                    RequestedAmount = app.RequestedAmount,
                    ApprovedAmount = app.ApprovedAmount,
                    InterestRate = app.InterestRatePerAnnum,
                    InterestRateType = app.InterestRateType,
                    TenorMonths = app.RequestedTenorMonths,
                    ApprovedTenorMonths = app.ApprovedTenorMonths,
                    ApprovedInterestRate = app.ApprovedInterestRate,
                    Purpose = (app.Purpose ?? "")
                },
                Directors = (from p in app.Parties
                             where p.PartyType == "Director"
                             select new PartyInfo
                             {
                                 Id = p.Id,
                                 Name = p.FullName,
                                 RawBVN = p.BVN,
                                 BvnMasked = MaskBvn(p.BVN),
                                 Position = (p.Designation ?? ""),
                                 PartyType = p.PartyType,
                                 ShareholdingPercentage = p.ShareholdingPercent
                             }).ToList(),
                Signatories = (from p in app.Parties
                               where p.PartyType == "Signatory"
                               select new PartyInfo
                               {
                                   Id = p.Id,
                                   Name = p.FullName,
                                   RawBVN = p.BVN,
                                   BvnMasked = MaskBvn(p.BVN),
                                   Position = (p.Designation ?? ""),
                                   PartyType = p.PartyType,
                                   MandateType = p.Designation
                               }).ToList(),
                Documents = app.Documents.Select((LoanApplicationDocumentDto d) => new DocumentInfo
                {
                    Id = d.Id,
                    Name = d.FileName,
                    Category = d.Category,
                    Status = d.Status,
                    UploadedAt = d.UploadedAt,
                    SizeBytes = d.FileSize,
                    RejectionReason = d.RejectionReason
                }).ToList()
            };
            LoanApplicationDetail loanApplicationDetail2 = loanApplicationDetail;
            loanApplicationDetail2.Collaterals = await GetCollateralsForApplicationAsync(id, app.RequestedAmount);
            LoanApplicationDetail loanApplicationDetail3 = loanApplicationDetail;
            loanApplicationDetail3.Guarantors = await GetGuarantorsForApplicationAsync(id);
            LoanApplicationDetail loanApplicationDetail4 = loanApplicationDetail;
            loanApplicationDetail4.FinancialStatements = await GetFinancialStatementsForApplicationAsync(id);
            loanApplicationDetail.CreatedAt = app.CreatedAt;
            loanApplicationDetail.LastUpdatedAt = app.ModifiedAt;
            loanApplicationDetail.DisbursementMemoStoragePath = app.DisbursementMemoStoragePath;
            loanApplicationDetail.LegalReviewCompletedAt = app.LegalReviewCompletedAt;
            loanApplicationDetail.CoreBankingLoanId = app.FineractLoanId;
            loanApplicationDetail.CoreBankingDisbursedOn = app.DisbursedAt;
            if (app.CreditAppraisalSavedAt.HasValue)
            {
                loanApplicationDetail.CreditAppraisal = new CreditAppraisalInfo
                {
                    Dscr = app.CreditAppraisalDscr,
                    Leverage = app.CreditAppraisalLeverage,
                    CurrentRatio = app.CreditAppraisalCurrentRatio,
                    Ltv = app.CreditAppraisalLtv,
                    CapacityRating = app.CreditAppraisalCapacityRating,
                    Recommendation = app.CreditAppraisalRecommendation,
                    Notes = app.CreditAppraisalNotes,
                    MemoPath = app.CreditAppraisalMemoPath,
                    MemoFileName = app.CreditAppraisalMemoFileName,
                    SavedAt = app.CreditAppraisalSavedAt,
                    SavedByUserId = app.CreditAppraisalSavedByUserId
                };
            }
            loanApplicationDetail.WorkflowHistory = await GetWorkflowHistoryForApplicationAsync(id);
            loanApplicationDetail.Advisory = await GetAdvisoryForApplicationAsync(id);
            loanApplicationDetail.Committee = await GetCommitteeForApplicationAsync(id);
            loanApplicationDetail.Comments = await GetCommentsForApplicationAsync(id);
            return loanApplicationDetail;
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching application detail for {Id}", id);
            return null;
        }
    }

    private async Task<List<CollateralInfo>> GetCollateralsForApplicationAsync(Guid applicationId, decimal loanAmount = 0m)
    {
        try
        {
            var summaryHandler = _sp.GetRequiredService<GetCollateralByLoanApplicationHandler>();
            var summaryResult = await summaryHandler.Handle(new GetCollateralByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!summaryResult.IsSuccess || summaryResult.Data == null)
                return new List<CollateralInfo>();

            var detailHandler = _sp.GetRequiredService<Application.Collateral.Queries.GetCollateralByIdHandler>();
            var items = new List<CollateralInfo>();
            foreach (var summary in summaryResult.Data)
            {
                var detailResult = await detailHandler.Handle(new Application.Collateral.Queries.GetCollateralByIdQuery(summary.Id), CancellationToken.None);
                if (detailResult.IsSuccess && detailResult.Data != null)
                {
                    var c = detailResult.Data;
                    var acceptableValue = c.AcceptableValue.GetValueOrDefault();
                    var ltv = loanAmount > 0 && acceptableValue > 0
                        ? Math.Round((loanAmount / acceptableValue) * 100, 2)
                        : 0m;
                    items.Add(new CollateralInfo
                    {
                        Id = c.Id,
                        Type = c.Type,
                        Description = c.Description,
                        IndicativeValue = c.IndicativeValue,
                        MarketValue = c.MarketValue.GetValueOrDefault(),
                        ForcedSaleValue = c.ForcedSaleValue.GetValueOrDefault(),
                        LoanToValue = ltv,
                        Status = c.Status,
                        LastValuationDate = c.LastValuationDate,
                        RejectionReason = c.RejectionReason,
                        IsLegalCleared = c.IsLegalCleared,
                        LegalClearedAt = c.LegalClearedAt,
                        LegalClearanceNotes = c.LegalClearanceNotes
                    });
                }
                else
                {
                    // Fall back to summary data if detail fetch fails
                    items.Add(new CollateralInfo
                    {
                        Id = summary.Id,
                        Type = summary.Type,
                        Description = summary.Description,
                        MarketValue = summary.AcceptableValue.GetValueOrDefault(),
                        ForcedSaleValue = summary.AcceptableValue.GetValueOrDefault(),
                        LoanToValue = 0m,
                        Status = summary.Status,
                        LastValuationDate = summary.CreatedAt
                    });
                }
            }
            return items;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching collaterals for application {Id}", applicationId);
            return new List<CollateralInfo>();
        }
    }

    private async Task<List<GuarantorInfo>> GetGuarantorsForApplicationAsync(Guid applicationId)
    {
        try
        {
            GetGuarantorsByLoanApplicationHandler handler = _sp.GetRequiredService<GetGuarantorsByLoanApplicationHandler>();
            ApplicationResult<List<GuarantorSummaryDto>> result = await handler.Handle(new GetGuarantorsByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<GuarantorInfo>();
            }
            return result.Data.Select((GuarantorSummaryDto g) => new GuarantorInfo
            {
                Id = g.Id,
                Name = g.FullName,
                Relationship = g.Type,
                GuaranteeAmount = g.GuaranteeLimit.GetValueOrDefault(),
                Status = g.Status,
                HasBureauReport = g.CreditScore.HasValue,
                RejectionReason = g.RejectionReason
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching guarantors for application {Id}", applicationId);
            return new List<GuarantorInfo>();
        }
    }

    private async Task<List<FinancialStatementInfo>> GetFinancialStatementsForApplicationAsync(Guid applicationId)
    {
        try
        {
            GetFinancialStatementsByLoanApplicationHandler handler = _sp.GetRequiredService<GetFinancialStatementsByLoanApplicationHandler>();
            ApplicationResult<List<FinancialStatementSummaryDto>> result = await handler.Handle(new GetFinancialStatementsByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<FinancialStatementInfo>();
            }
            return result.Data.Select((FinancialStatementSummaryDto fs) => new FinancialStatementInfo
            {
                Id = fs.Id,
                Year = fs.FinancialYear,
                YearEndDate = fs.SubmittedAt,
                YearType = fs.YearType,
                Status = fs.Status,
                TotalAssets = fs.TotalAssets.GetValueOrDefault(),
                Revenue = fs.TotalRevenue.GetValueOrDefault(),
                NetProfit = fs.NetProfit.GetValueOrDefault(),
                RejectionReason = fs.RejectionReason
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching financial statements for application {Id}", applicationId);
            return new List<FinancialStatementInfo>();
        }
    }

    private async Task<List<WorkflowHistoryItem>> GetWorkflowHistoryForApplicationAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<GetWorkflowByLoanApplicationHandler>();
            var result = await handler.Handle(new GetWorkflowByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return [];

            return result.Data.RecentHistory.Select(t => new WorkflowHistoryItem
            {
                FromStage = t.FromStatus ?? "",
                ToStage = t.ToStatus,
                Action = t.Action,
                PerformedBy = t.PerformedByUserId == SystemConstants.SystemUserId ? "System Process" : t.PerformedByUserId.ToString(),
                Timestamp = t.PerformedAt,
                Comments = t.Comment
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching workflow history for application {Id}", applicationId);
            return [];
        }
    }

    private async Task<AdvisoryInfo?> GetAdvisoryForApplicationAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<GetLatestAdvisoryByLoanApplicationHandler>();
            var result = await handler.Handle(new GetLatestAdvisoryByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return null;

            var adv = result.Data;
            return new AdvisoryInfo
            {
                OverallScore = adv.OverallScore,
                RiskRating = adv.OverallRating ?? "",
                Recommendation = adv.Recommendation ?? "",
                GeneratedAt = adv.GeneratedAt,
                ModelVersion = adv.ModelVersion ?? "",
                HasCriticalRedFlags = adv.HasCriticalRedFlags,
                RedFlags = adv.RedFlags.ToList(),
                ExecutiveSummary = adv.ExecutiveSummary,
                StrengthsAnalysis = adv.StrengthsAnalysis,
                WeaknessesAnalysis = adv.WeaknessesAnalysis,
                MitigatingFactors = adv.MitigatingFactors,
                KeyRisks = adv.KeyRisks,
                Conditions = adv.Conditions.ToList(),
                Covenants = adv.Covenants.ToList(),
                RecommendedAmount = adv.RecommendedAmount,
                RecommendedTenorMonths = adv.RecommendedTenorMonths,
                RecommendedInterestRate = adv.RecommendedInterestRate,
                ScoreBreakdown = adv.RiskScores.Select(c => new ScoreCategory
                {
                    Category = c.Category,
                    Score = c.Score,
                    MaxScore = 100,
                    Weight = c.Weight,
                    Rating = c.Rating ?? "",
                    Rationale = c.Rationale ?? ""
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching advisory for application {Id}", applicationId);
            return null;
        }
    }

    private async Task<CommitteeInfo?> GetCommitteeForApplicationAsync(Guid applicationId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<GetCommitteeReviewByLoanApplicationHandler>();
            var result = await handler.Handle(new GetCommitteeReviewByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return null;

            var review = result.Data;
            return new CommitteeInfo
            {
                ReviewId = review.Id,
                CommitteeType = review.CommitteeType,
                Status = review.Status,
                CirculatedAt = review.CirculatedAt,
                DeadlineAt = review.DeadlineAt,
                RecommendedAmount = review.RecommendedAmount,
                RecommendedTenorMonths = review.RecommendedTenorMonths,
                RecommendedInterestRate = review.RecommendedInterestRate,
                RecommendedConditions = review.RecommendedConditions,
                RequiredVotes = review.RequiredVotes,
                MinimumApprovalVotes = review.MinimumApprovalVotes,
                ApprovalVotes = review.ApprovalVotes,
                RejectionVotes = review.RejectionVotes,
                AbstainVotes = review.AbstainVotes,
                PendingVotes = review.PendingVotes,
                HasQuorum = review.HasQuorum,
                HasMajorityApproval = review.HasMajorityApproval,
                IsOverdue = review.IsOverdue,
                Decision = review.FinalDecision,
                DecisionComments = review.DecisionRationale,
                DecisionDate = review.DecisionAt,
                ApprovedAmount = review.ApprovedAmount,
                ApprovedTenorMonths = review.ApprovedTenorMonths,
                ApprovedInterestRate = review.ApprovedInterestRate,
                ApprovalConditions = review.ApprovalConditions,
                Members = review.Members.Select(m => new CommitteeMemberVote
                {
                    UserId = m.UserId,
                    Name = m.UserName,
                    Role = m.Role,
                    IsChairperson = m.IsChairperson,
                    Vote = m.Vote,
                    VotedAt = m.VotedAt,
                    Comments = m.VoteComment
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching committee review for application {Id}", applicationId);
            return null;
        }
    }

    private async Task<List<CommentInfo>> GetCommentsForApplicationAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<GetCommitteeReviewByLoanApplicationHandler>();
            var result = await handler.Handle(new GetCommitteeReviewByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data?.RecentComments == null)
                return [];

            return result.Data.RecentComments.Select(c => new CommentInfo
            {
                Id = c.Id,
                Author = c.UserName,
                Content = c.Content,
                CreatedAt = c.CreatedAt,
                IsInternal = c.Visibility == "Internal"
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching comments for application {Id}", applicationId);
            return [];
        }
    }

    public async Task<ApiResponse> AddCommentAsync(Guid applicationId, string content, Guid userId)
    {
        try
        {
            var reviewHandler = _sp.GetRequiredService<GetCommitteeReviewByLoanApplicationHandler>();
            var reviewResult = await reviewHandler.Handle(new GetCommitteeReviewByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!reviewResult.IsSuccess || reviewResult.Data == null)
                return ApiResponse.Fail("No committee review found for this application");

            var handler = _sp.GetRequiredService<AddCommitteeCommentHandler>();
            var result = await handler.Handle(
                new AddCommitteeCommentCommand(reviewResult.Data.Id, userId, content, Domain.Enums.CommentVisibility.Committee),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to add comment");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding comment to application {Id}", applicationId);
            return ApiResponse.Fail("Failed to add comment");
        }
    }

    public async Task<ApiResponse<Guid>> CreateCommitteeReviewAsync(
        Guid loanApplicationId, string applicationNumber, string committeeType,
        int requiredVotes, int minimumApprovalVotes, int deadlineHours, Guid userId,
        decimal? recommendedAmount = null, int? recommendedTenorMonths = null,
        decimal? recommendedInterestRate = null, string? recommendedConditions = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CreateCommitteeReviewHandler>();
            var ctEnum = Enum.Parse<CommitteeType>(committeeType, ignoreCase: true);
            var result = await handler.Handle(
                new CreateCommitteeReviewCommand(loanApplicationId, applicationNumber, ctEnum, userId,
                    requiredVotes, minimumApprovalVotes, deadlineHours,
                    recommendedAmount, recommendedTenorMonths, recommendedInterestRate, recommendedConditions),
                CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return ApiResponse<Guid>.Fail(result.Error ?? "Failed to create committee review");
            return ApiResponse<Guid>.Ok(result.Data.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating committee review for {LoanApplicationId}", loanApplicationId);
            return ApiResponse<Guid>.Fail("Failed to create committee review");
        }
    }

    public async Task<ApiResponse> AddCommitteeMemberAsync(Guid reviewId, Guid memberId, string memberName, string role, bool isChairperson)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<AddCommitteeMemberHandler>();
            var result = await handler.Handle(
                new AddCommitteeMemberCommand(reviewId, memberId, memberName, role, isChairperson),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to add member");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding committee member to review {ReviewId}", reviewId);
            return ApiResponse.Fail("Failed to add committee member");
        }
    }

    public async Task<ApiResponse> RemoveCommitteeMemberAsync(Guid reviewId, Guid userId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<RemoveCommitteeMemberHandler>();
            var result = await handler.Handle(
                new RemoveCommitteeMemberCommand(reviewId, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to remove member");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing committee member from review {ReviewId}", reviewId);
            return ApiResponse.Fail("Failed to remove committee member");
        }
    }

    public async Task<ApiResponse> ReplaceCommitteeMemberAsync(
        Guid reviewId, Guid oldMemberUserId, Guid newMemberUserId,
        string newMemberName, string reason, Guid performedByUserId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<ReplaceCommitteeMemberHandler>();
            var result = await handler.Handle(
                new ReplaceCommitteeMemberCommand(reviewId, oldMemberUserId, newMemberUserId, newMemberName, reason, performedByUserId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to replace member");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error replacing committee member in review {ReviewId}", reviewId);
            return ApiResponse.Fail("Failed to replace committee member");
        }
    }

    public async Task<ApiResponse> ConfirmCommitteeDecisionAsync(
        Guid reviewId, string decision, string rationale,
        decimal? approvedAmount, int? approvedTenorMonths, decimal? approvedInterestRate,
        string? conditions, Guid userId)
    {
        try
        {
            // Record the committee's formal decision on the CommitteeReview aggregate.
            // CommitteeDecisionWorkflowHandler (domain event handler) fires after the save and
            // handles all subsequent transitions: CommitteeCirculation → CommitteeApproved →
            // Ratification (approved) or CommitteeRejected (rejected).
            using var decisionScope = _sp.CreateScope();
            var decisionHandler = decisionScope.ServiceProvider.GetRequiredService<RecordCommitteeDecisionHandler>();
            var decisionEnum = Enum.Parse<CommitteeDecision>(decision, ignoreCase: true);
            var decisionResult = await decisionHandler.Handle(
                new RecordCommitteeDecisionCommand(reviewId, userId, decisionEnum, rationale,
                    approvedAmount, approvedTenorMonths, approvedInterestRate, conditions),
                CancellationToken.None);

            if (!decisionResult.IsSuccess)
                return ApiResponse.Fail(decisionResult.Error ?? "Failed to confirm decision");

            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error confirming committee decision for review {ReviewId}", reviewId);
            return ApiResponse.Fail("Failed to confirm committee decision");
        }
    }

    public async Task<ApiResponse> StartVotingAsync(Guid reviewId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<StartVotingHandler>();
            var result = await handler.Handle(
                new StartVotingCommand(reviewId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to start voting");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting voting for review {ReviewId}", reviewId);
            return ApiResponse.Fail("Failed to start voting");
        }
    }

    public async Task<List<UserSummary>> GetCommitteeMemberUsersAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<GetAllUsersHandler>();
            var result = await handler.Handle(new GetAllUsersQuery(), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null) return [];

            return result.Data
                .Where(u => u.Status == "Active" && u.Roles.Contains("CommitteeMember"))
                .Select(u =>
                {
                    var parts = u.FullName.Split(' ', 2);
                    return new UserSummary
                    {
                        Id = u.Id,
                        FirstName = parts.Length > 0 ? parts[0] : "",
                        LastName = parts.Length > 1 ? parts[1] : "",
                        Email = u.Email,
                        Roles = ["CommitteeMember"],
                        IsActive = true
                    };
                }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching committee member users");
            return [];
        }
    }

    // Standing Committee Management
    public async Task<List<StandingCommitteeInfo>> GetStandingCommitteesAsync(bool includeInactive = false)
    {
        try
        {
            // Own scope, like the member add/remove calls that change this list: those save through
            // a fresh DbContext, and the circuit's context keeps its tracked committees, so a member
            // removed there stayed in the reloaded list.
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<Application.Committee.Queries.GetAllStandingCommitteesHandler>();
            var result = await handler.Handle(new Application.Committee.Queries.GetAllStandingCommitteesQuery(includeInactive), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null) return [];

            return result.Data.Select(c => new StandingCommitteeInfo
            {
                Id = c.Id,
                Name = c.Name,
                CommitteeType = c.CommitteeType,
                LocationId = c.LocationId,
                RequiredVotes = c.RequiredVotes,
                MinimumApprovalVotes = c.MinimumApprovalVotes,
                DefaultDeadlineHours = c.DefaultDeadlineHours,
                MinAmountThreshold = c.MinAmountThreshold,
                MaxAmountThreshold = c.MaxAmountThreshold,
                IsActive = c.IsActive,
                Members = c.Members.Select(m => new StandingMemberInfo
                {
                    Id = m.Id,
                    UserId = m.UserId,
                    UserName = m.UserName,
                    Role = m.Role,
                    IsChairperson = m.IsChairperson
                }).ToList()
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching standing committees");
            return [];
        }
    }

    public async Task<ApiResponse<Guid>> CreateStandingCommitteeAsync(
        string name, string committeeType, int requiredVotes, int minimumApprovalVotes,
        int deadlineHours, decimal minAmount, decimal? maxAmount, Guid? locationId = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Committee.Commands.CreateStandingCommitteeHandler>();
            var ctEnum = Enum.Parse<CommitteeType>(committeeType, ignoreCase: true);
            var result = await handler.Handle(
                new Application.Committee.Commands.CreateStandingCommitteeCommand(
                    name, ctEnum, requiredVotes, minimumApprovalVotes, deadlineHours, minAmount, maxAmount, locationId),
                CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return ApiResponse<Guid>.Fail(result.Error ?? "Failed to create committee");
            return ApiResponse<Guid>.Ok(result.Data.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating standing committee");
            return ApiResponse<Guid>.Fail("Failed to create standing committee");
        }
    }

    public async Task<ApiResponse> UpdateStandingCommitteeAsync(
        Guid id, string name, int requiredVotes, int minimumApprovalVotes,
        int deadlineHours, decimal minAmount, decimal? maxAmount)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Committee.Commands.UpdateStandingCommitteeHandler>();
            var result = await handler.Handle(
                new Application.Committee.Commands.UpdateStandingCommitteeCommand(
                    id, name, requiredVotes, minimumApprovalVotes, deadlineHours, minAmount, maxAmount),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating standing committee {Id}", id);
            return ApiResponse.Fail("Failed to update standing committee");
        }
    }

    public async Task<ApiResponse> ToggleStandingCommitteeAsync(Guid id, bool activate)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Committee.Commands.ToggleStandingCommitteeHandler>();
            var result = await handler.Handle(
                new Application.Committee.Commands.ToggleStandingCommitteeCommand(id, activate),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling standing committee {Id}", id);
            return ApiResponse.Fail("Failed to toggle standing committee status");
        }
    }

    public async Task<ApiResponse> AddStandingCommitteeMemberAsync(Guid committeeId, Guid userId, string userName, string role, bool isChairperson)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<Application.Committee.Commands.AddStandingCommitteeMemberHandler>();
            var result = await handler.Handle(
                new Application.Committee.Commands.AddStandingCommitteeMemberCommand(committeeId, userId, userName, role, isChairperson),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to add member");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding member to standing committee {Id}", committeeId);
            return ApiResponse.Fail("Failed to add member");
        }
    }

    public async Task<ApiResponse> RemoveStandingCommitteeMemberAsync(Guid committeeId, Guid userId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<Application.Committee.Commands.RemoveStandingCommitteeMemberHandler>();
            var result = await handler.Handle(
                new Application.Committee.Commands.RemoveStandingCommitteeMemberCommand(committeeId, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to remove member");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing member from standing committee {Id}", committeeId);
            return ApiResponse.Fail("Failed to remove member");
        }
    }

    public async Task<StandingCommitteeInfo?> GetStandingCommitteeForAmountAsync(decimal amount)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Committee.Queries.GetStandingCommitteeForAmountHandler>();
            var result = await handler.Handle(new Application.Committee.Queries.GetStandingCommitteeForAmountQuery(amount), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null) return null;

            var c = result.Data;
            return new StandingCommitteeInfo
            {
                Id = c.Id,
                Name = c.Name,
                CommitteeType = c.CommitteeType,
                LocationId = c.LocationId,
                RequiredVotes = c.RequiredVotes,
                MinimumApprovalVotes = c.MinimumApprovalVotes,
                DefaultDeadlineHours = c.DefaultDeadlineHours,
                MinAmountThreshold = c.MinAmountThreshold,
                MaxAmountThreshold = c.MaxAmountThreshold,
                IsActive = c.IsActive,
                Members = c.Members.Select(m => new StandingMemberInfo
                {
                    Id = m.Id,
                    UserId = m.UserId,
                    UserName = m.UserName,
                    Role = m.Role,
                    IsChairperson = m.IsChairperson
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching standing committee for amount {Amount}", amount);
            return null;
        }
    }

    public async Task<StandingCommitteeInfo?> GetStandingCommitteeByTypeAsync(string committeeType, Guid? locationId = null)
    {
        try
        {
            var repo = _sp.GetRequiredService<IStandingCommitteeRepository>();
            var ctEnum = Enum.Parse<CommitteeType>(committeeType, ignoreCase: true);
            var c = await repo.GetByCommitteeTypeAndLocationAsync(ctEnum, locationId);
            if (c == null) return null;

            return new StandingCommitteeInfo
            {
                Id = c.Id,
                Name = c.Name,
                CommitteeType = c.CommitteeType.ToString(),
                LocationId = c.LocationId,
                RequiredVotes = c.RequiredVotes,
                MinimumApprovalVotes = c.MinimumApprovalVotes,
                DefaultDeadlineHours = c.DefaultDeadlineHours,
                MinAmountThreshold = c.MinAmountThreshold,
                MaxAmountThreshold = c.MaxAmountThreshold,
                IsActive = c.IsActive,
                Members = c.Members.Select(m => new StandingMemberInfo
                {
                    Id = m.Id,
                    UserId = m.UserId,
                    UserName = m.UserName,
                    Role = m.Role,
                    IsChairperson = m.IsChairperson
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching standing committee for type {Type}", committeeType);
            return null;
        }
    }

    public async Task<ApiResponse<Guid>> CreateApplicationAsync(CreateApplicationRequest request, Guid productId, string productCode, Guid userId, Guid? userLocationId = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<InitiateCorporateLoanHandler>();
            Enum.TryParse<InterestRateType>(request.InterestRateType, ignoreCase: true, out var rt);

            var directors = request.Directors.Count > 0
                ? request.Directors.Select(d => new CRMS.Application.LoanApplication.Commands.DirectorInput(
                    FullName: d.FullName,
                    BVN: string.IsNullOrWhiteSpace(d.BVN) ? null : d.BVN,
                    Email: d.Email,
                    PhoneNumber: d.PhoneNumber,
                    ShareholdingPercent: null,
                    IsChairman: d.IsChairman,
                    Designation: d.AffiliateType,
                    DateOfAppointment: d.DateOfAppointment
                  )).ToList()
                : null;

            var signatories = request.Signatories.Count > 0
                ? request.Signatories.Select(s => new CRMS.Application.LoanApplication.Commands.SignatoryInput(
                    FullName: s.FullName,
                    BVN: string.IsNullOrWhiteSpace(s.BVN) ? null : s.BVN,
                    Email: s.Email,
                    PhoneNumber: s.PhoneNumber,
                    Designation: s.Designation,
                    MandateType: s.MandateType ?? "Class A"
                  )).ToList()
                : null;

            var command = new InitiateCorporateLoanCommand(
                LoanProductId: productId,
                ProductCode: productCode,
                AccountNumber: request.AccountNumber,
                RequestedAmount: request.RequestedAmount,
                Currency: "NGN",
                RequestedTenorMonths: request.TenorMonths,
                InterestRatePerAnnum: request.InterestRate,
                InterestRateType: rt == default ? InterestRateType.Flat : rt,
                InitiatedByUserId: userId,
                BranchId: userLocationId,
                Purpose: request.Purpose,
                RegistrationNumberOverride: request.RegistrationNumberOverride,
                IncorporationDateOverride: request.IncorporationDateOverride,
                IndustrySector: request.IndustrySector,
                Directors: directors,
                Signatories: signatories,
                CacCompany: request.CacCompany is { } cc
                    ? new CRMS.Application.LoanApplication.Commands.CacCompanyInput(
                        cc.Status, cc.EntityType, cc.RegistrationDate, cc.NatureOfBusiness, cc.ShareCapital,
                        cc.CompanyId, cc.Address, cc.City, cc.State, cc.RawJson)
                    : null
            );

            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<Guid>.Ok(result.Data.Id)
                : ApiResponse<Guid>.Fail(result.Error ?? "Failed to create application");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating application");
            return ApiResponse<Guid>.Fail("Failed to create application");
        }
    }

    public async Task<ApiResponse> SubmitApplicationAsync(Guid id, Guid userId)
    {
        try
        {
            // Use a fresh scope so the handler gets a clean DbContext, isolated from
            // the long-lived Blazor circuit DbContext that may have accumulated tracked entities.
            using var scope = _sp.CreateScope();
            SubmitLoanApplicationHandler handler = scope.ServiceProvider.GetRequiredService<SubmitLoanApplicationHandler>();
            ApplicationResult result = await handler.Handle(new SubmitLoanApplicationCommand(id, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to submit");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error submitting application {ApplicationId}", id);
            return ApiResponse.Fail($"Submit failed ({ex.GetType().Name}): {ex.Message}");
        }
    }

    public async Task<ApiResponse> TransitionWorkflowAsync(Guid workflowInstanceId, LoanApplicationStatus toStatus, WorkflowAction action, string? comments, Guid userId, string userRole)
    {
        try
        {
            using var scope = _sp.CreateScope();
            TransitionWorkflowHandler handler = scope.ServiceProvider.GetRequiredService<TransitionWorkflowHandler>();
            TransitionWorkflowCommand command = new TransitionWorkflowCommand(workflowInstanceId, toStatus, action, userId, userRole, comments);
            ApplicationResult<WorkflowInstanceDto> result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Transition failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error transitioning workflow");
            return ApiResponse.Fail("Workflow transition failed");
        }
    }

    public async Task<List<LoanProduct>> GetLoanProductsAsync()
    {
        try
        {
            GetActiveLoanProductsByTypeHandler handler = _sp.GetRequiredService<GetActiveLoanProductsByTypeHandler>();
            ApplicationResult<List<LoanProductSummaryDto>> result = await handler.Handle(new GetActiveLoanProductsByTypeQuery(LoanProductType.Corporate), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<LoanProduct>();
            }
            return result.Data.Select((LoanProductSummaryDto p) => new LoanProduct
            {
                Id = p.Id,
                Name = p.Name,
                Code = p.Code,
                MinAmount = p.MinAmount,
                MaxAmount = p.MaxAmount,
                MinTenorMonths = p.MinTenorMonths,
                MaxTenorMonths = p.MaxTenorMonths,
                BaseInterestRate = p.BaseInterestRate,
                IsActive = (p.Status == "Active")
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching loan products");
            return new List<LoanProduct>();
        }
    }

    public async Task<ApiResponse> GenerateAdvisoryAsync(Guid applicationId, Guid userId)
    {
        try
        {
            GenerateCreditAdvisoryHandler handler = _sp.GetRequiredService<GenerateCreditAdvisoryHandler>();
            GenerateCreditAdvisoryCommand command = new GenerateCreditAdvisoryCommand(applicationId, userId);
            ApplicationResult<CreditAdvisoryDto> result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Advisory generation failed");
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error generating advisory");
            return ApiResponse.Fail("Failed to generate advisory");
        }
    }

    public async Task<ApiResponse<LoanPackResult>> GenerateLoanPackAsync(Guid applicationId, Guid userId, string userName)
    {
        try
        {
            GenerateLoanPackHandler handler = _sp.GetRequiredService<GenerateLoanPackHandler>();
            GenerateLoanPackCommand command = new GenerateLoanPackCommand(applicationId, userId, userName);
            ApplicationResult<LoanPackResultDto> result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return ApiResponse<LoanPackResult>.Fail(result.Error ?? "Loan pack generation failed");
            }
            return ApiResponse<LoanPackResult>.Ok(new LoanPackResult
            {
                LoanPackId = result.Data.LoanPackId,
                FileName = result.Data.FileName,
                StoragePath = result.Data.StoragePath
            });
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error generating loan pack");
            return ApiResponse<LoanPackResult>.Fail("Failed to generate loan pack");
        }
    }

    public async Task<ApiResponse<OfferLetterResult>> GenerateOfferLetterAsync(Guid applicationId, Guid userId, string userName)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<CRMS.Application.OfferLetter.Commands.GenerateOfferLetterHandler>();
            var command = new CRMS.Application.OfferLetter.Commands.GenerateOfferLetterCommand(applicationId, userId, userName, _bankSettings.BankName, _bankSettings.BranchName);
            var result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return ApiResponse<OfferLetterResult>.Fail(result.Error ?? "Offer letter generation failed");
            return ApiResponse<OfferLetterResult>.Ok(new OfferLetterResult
            {
                OfferLetterId = result.Data.OfferLetterId,
                FileName = result.Data.FileName,
                StoragePath = result.Data.StoragePath
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating offer letter");
            return ApiResponse<OfferLetterResult>.Fail("Failed to generate offer letter");
        }
    }

    public async Task<List<OfferLetterInfo>> GetOfferLettersByApplicationAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.OfferLetter.Queries.GetOfferLettersByApplicationHandler>();
            var result = await handler.Handle(
                new CRMS.Application.OfferLetter.Queries.GetOfferLettersByApplicationQuery(applicationId),
                CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return [];
            return result.Data.Select(l => new OfferLetterInfo
            {
                Id = l.Id,
                Version = l.Version,
                FileName = l.FileName,
                FileSizeBytes = l.FileSizeBytes,
                Status = l.Status,
                GeneratedByUserName = l.GeneratedByUserName,
                GeneratedAt = l.GeneratedAt,
                StoragePath = l.StoragePath
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching offer letters for application {Id}", applicationId);
            return [];
        }
    }

    public async Task<(byte[]? Bytes, string? FileName)> DownloadOfferLetterAsync(Guid offerLetterId)
    {
        try
        {
            var repo = _sp.GetRequiredService<IOfferLetterRepository>();
            var letter = await repo.GetByIdAsync(offerLetterId);
            if (letter == null || string.IsNullOrEmpty(letter.StoragePath))
                return (null, null);
            var fileStorage = _sp.GetRequiredService<IFileStorageService>();
            var bytes = await fileStorage.DownloadAsync(letter.StoragePath);
            return (bytes, letter.FileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading offer letter {Id}", offerLetterId);
            return (null, null);
        }
    }

    public async Task<(byte[]? Bytes, string? FileName)> DownloadAmortisationScheduleAsync(Guid offerLetterId)
    {
        try
        {
            // CRMSQA#8: the schedule issued with the letter, or core banking's, labelled honestly.
            if (await _sp.GetRequiredService<CRMS.Application.Servicing.IFinancialSwitches>()
                    .IsOnAsync(CRMS.Domain.Aggregates.Servicing.FinancialSwitchNames.CoreBankingScheduleDownload))
            {
                var handler = _sp.GetRequiredService<CRMS.Application.OfferLetter.Queries.DownloadOfferScheduleHandler>();
                var result = await handler.Handle(new CRMS.Application.OfferLetter.Queries.DownloadOfferScheduleQuery(
                    offerLetterId, _bankSettings.BankName, _bankSettings.BranchName));
                if (!result.IsSuccess || result.Data is null)
                {
                    _logger.LogWarning("Amortisation schedule for offer letter {Id} unavailable: {Error}", offerLetterId, result.Error);
                    return (null, null);
                }
                return (result.Data.Bytes, result.Data.FileName);
            }

            var repo = _sp.GetRequiredService<IOfferLetterRepository>();
            var letter = await repo.GetByIdAsync(offerLetterId);
            if (letter == null) return (null, null);

            var fineractService = _sp.GetRequiredService<IFineractDirectService>();
            var scheduleRequest = new ScheduleCalculationRequest(
                ProductId: 0,
                Principal: letter.ApprovedAmount,
                NumberOfRepayments: letter.ApprovedTenorMonths,
                RepaymentEvery: 1,
                RepaymentFrequencyType: 2,
                InterestRatePerPeriod: letter.ApprovedInterestRate,
                InterestRateFrequencyType: 3,
                AmortizationType: 1,
                InterestType: 0,
                InterestCalculationPeriodType: 1,
                ExpectedDisbursementDate: letter.ExpectedDisbursementDate ?? DateTime.Today.AddDays(14));

            var scheduleResult = await fineractService.CalculateRepaymentScheduleAsync(scheduleRequest);
            if (scheduleResult.IsFailure) return (null, null);

            var schedule = scheduleResult.Value;
            var monthlyInstallment = schedule.Installments.Any() ? schedule.Installments.Average(i => i.TotalDue) : 0;

            var data = new CRMS.Application.OfferLetter.Interfaces.OfferLetterData(
                ApplicationNumber: letter.ApplicationNumber,
                GeneratedDate: DateTime.UtcNow,
                CustomerName: letter.CustomerName,
                CustomerAddress: "",
                ProductName: letter.ProductName,
                ApprovedAmount: letter.ApprovedAmount,
                Currency: "NGN",
                TenorMonths: letter.ApprovedTenorMonths,
                InterestRatePerAnnum: letter.ApprovedInterestRate,
                RepaymentFrequency: "Monthly",
                AmortizationMethod: "Equal Installments (EMI)",
                RepaymentSchedule: schedule.Installments.Select(i => new CRMS.Application.OfferLetter.Interfaces.ScheduleInstallmentData(
                    InstallmentNumber: i.PeriodNumber,
                    DueDate: i.DueDate,
                    Principal: i.PrincipalDue,
                    Interest: i.InterestDue,
                    TotalPayment: i.TotalDue,
                    OutstandingBalance: i.OutstandingBalance
                )).ToList(),
                TotalPrincipal: schedule.TotalPrincipal,
                TotalInterest: schedule.TotalInterest,
                TotalRepayment: schedule.TotalRepayment,
                MonthlyInstallment: Math.Round(monthlyInstallment, 2),
                Conditions: [],
                BankName: _bankSettings.BankName,
                BranchName: _bankSettings.BranchName,
                ScheduleSource: letter.ScheduleSource,
                Version: letter.Version);

            var generator = _sp.GetRequiredService<CRMS.Application.OfferLetter.Interfaces.IAmortisationSchedulePdfGenerator>();
            var bytes = await generator.GenerateAsync(data);
            var fileName = $"AmortisationSchedule_{letter.ApplicationNumber}_v{letter.Version}.pdf";
            return (bytes, fileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating amortisation schedule for offer letter {Id}", offerLetterId);
            return (null, null);
        }
    }

    public async Task<(byte[]? Bytes, string? FileName)> DownloadKfsAsync(Guid offerLetterId)
    {
        try
        {
            // CRMSQA#8: the KFS issued with the offer, never a rebuilt one.
            if (await _sp.GetRequiredService<CRMS.Application.Servicing.IFinancialSwitches>()
                    .IsOnAsync(CRMS.Domain.Aggregates.Servicing.FinancialSwitchNames.StoredKfsDownload))
            {
                var handler = _sp.GetRequiredService<CRMS.Application.OfferLetter.Queries.DownloadOfferKfsHandler>();
                var result = await handler.Handle(new CRMS.Application.OfferLetter.Queries.DownloadOfferKfsQuery(offerLetterId));
                if (!result.IsSuccess || result.Data is null)
                {
                    _logger.LogWarning("KFS for offer letter {Id} unavailable: {Error}", offerLetterId, result.Error);
                    return (null, null);
                }
                return (result.Data.Bytes, result.Data.FileName);
            }

            var repo = _sp.GetRequiredService<IOfferLetterRepository>();
            var letter = await repo.GetByIdAsync(offerLetterId);
            if (letter == null) return (null, null);

            var monthlyRate = letter.ApprovedInterestRate / 100m / 12m;
            var ear = Math.Round((decimal)(Math.Pow((double)(1 + monthlyRate), 12) - 1) * 100m, 2);

            var data = new CRMS.Application.OfferLetter.Interfaces.KfsData(
                ApplicationNumber: letter.ApplicationNumber,
                GeneratedDate: DateTime.UtcNow,
                CustomerName: letter.CustomerName,
                ProductName: letter.ProductName,
                LoanAmount: letter.ApprovedAmount,
                Currency: "NGN",
                TenorMonths: letter.ApprovedTenorMonths,
                NominalRatePerAnnum: letter.ApprovedInterestRate,
                EffectiveAnnualRate: ear,
                MonthlyInstallment: letter.MonthlyInstallment,
                TotalInterest: letter.TotalInterest,
                TotalRepayment: letter.TotalRepayment,
                ProcessingFeeAmount: 0,
                ManagementFeeAmount: 0,
                TotalCostOfCredit: letter.TotalInterest,
                LatePaymentPenalty: "2% per month on the overdue installment amount",
                EarlyRepaymentTerms: "Permitted with 30 days prior written notice. No early repayment penalty applies.",
                SecurityRequired: "As specified in the Offer Letter",
                BankName: _bankSettings.BankName,
                BranchName: _bankSettings.BranchName,
                ComplaintChannel: $"customercare@{_bankSettings.BankName.ToLower().Replace(" ", "")}.ng | 0800-BANK-NG");

            var generator = _sp.GetRequiredService<CRMS.Application.OfferLetter.Interfaces.IKfsPdfGenerator>();
            var bytes = await generator.GenerateAsync(data);
            var fileName = $"KeyFactsStatement_{letter.ApplicationNumber}_v{letter.Version}.pdf";
            return (bytes, fileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating KFS for offer letter {Id}", offerLetterId);
            return (null, null);
        }
    }

    public async Task<(byte[]? Bytes, string? FileName)> DownloadDisbursementMemoAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<GetLoanApplicationByIdHandler>();
            var result = await handler.Handle(new GetLoanApplicationByIdQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return (null, null);

            var fileStorage = _sp.GetRequiredService<IFileStorageService>();
            var appNumber = result.Data.ApplicationNumber;

            // Use saved path if available (all new acceptances)
            var storagePath = result.Data.DisbursementMemoStoragePath;

            // Fallback for legacy data: scan the container for a file containing the application number
            if (string.IsNullOrEmpty(storagePath))
            {
                var files = await fileStorage.ListFilesAsync("disbursementmemos", ct: CancellationToken.None);
                storagePath = files.FirstOrDefault(f => f.Contains(appNumber));
            }

            if (string.IsNullOrEmpty(storagePath))
                return (null, null);

            var bytes = await fileStorage.DownloadAsync(storagePath);
            var fileName = $"DisbursementMemo_{appNumber}.pdf";
            return (bytes, fileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading disbursement memo for application {Id}", applicationId);
            return (null, null);
        }
    }

    public async Task<byte[]?> DownloadGeneratedFileAsync(string storagePath)
    {
        try
        {
            var fileStorage = _sp.GetRequiredService<IFileStorageService>();
            return await fileStorage.DownloadAsync(storagePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading generated file {Path}", storagePath);
            return null;
        }
    }

    public async Task<ApiResponse> CastVoteAsync(Guid reviewId, string vote, string? comments, Guid userId)
    {
        try
        {
            CommitteeVote voteValue = Enum.Parse<CommitteeVote>(vote, ignoreCase: true);
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<CastVoteHandler>();
            CastVoteCommand command = new CastVoteCommand(reviewId, userId, voteValue, comments);
            ApplicationResult<CommitteeReviewDto> result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess)
                _logger.LogWarning("CastVote failed for review {ReviewId} user {UserId}: {Error}", reviewId, userId, result.Error);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Vote failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error casting vote for review {ReviewId} user {UserId}", reviewId, userId);
            return ApiResponse.Fail("Failed to cast vote");
        }
    }

    /// <summary>
    /// What a committee review row needs but the review itself does not hold: the applicant, the
    /// amount, and the page the row should open.
    /// </summary>
    private sealed record CommitteeReviewSubject(
        Guid ApplicationId,
        string CustomerName,
        decimal Amount,
        bool IsNamp,
        string? DetailUrl);

    /// <summary>
    /// Resolves the case behind each committee review, keyed by review id.
    /// <para>
    /// NAMP circulates its committee reviews with a LoanApplicationId of Guid.Empty, because a NAMP
    /// application is not a LoanApplication - the application number is the only link back. Reading
    /// those rows through the loan repository returned nothing, so a NAMP review listed with a blank
    /// applicant, a zero amount, and a link to /applications/{Guid.Empty} that lands on "Application
    /// not found". That hit the admin review list and, worse, a committee member voting queue.
    /// </para>
    /// <para>
    /// NAMP rows are resolved in one batched read rather than one read per row.
    /// </para>
    /// </summary>
    private async Task<Dictionary<Guid, CommitteeReviewSubject>> ResolveCommitteeReviewSubjectsAsync(
        IReadOnlyList<CommitteeReviewSummaryDto> reviews)
    {
        var subjects = new Dictionary<Guid, CommitteeReviewSubject>();
        if (reviews.Count == 0)
        {
            return subjects;
        }

        var nampNumbers = reviews
            .Where(r => r.LoanApplicationId == Guid.Empty)
            .Select(r => r.ApplicationNumber)
            .Distinct()
            .ToList();

        Dictionary<string, NampApplication> nampByNumber = new();
        if (nampNumbers.Count > 0)
        {
            var nampRepo = _sp.GetRequiredService<INampApplicationRepository>();
            var nampApps = await nampRepo.GetByApplicationNumbersAsync(nampNumbers, CancellationToken.None);
            nampByNumber = nampApps.ToDictionary(a => a.ApplicationNumber, a => a);
        }

        var loanRepo = _sp.GetRequiredService<ILoanApplicationRepository>();

        foreach (var r in reviews)
        {
            if (r.LoanApplicationId == Guid.Empty)
            {
                if (nampByNumber.TryGetValue(r.ApplicationNumber, out var namp))
                {
                    // The company is the borrower for an agro-service company; the applicant is the
                    // borrower for every other category.
                    var name = !string.IsNullOrWhiteSpace(namp.CompanyName)
                        ? namp.CompanyName!
                        : namp.ApplicantName;

                    subjects[r.Id] = new CommitteeReviewSubject(
                        namp.Id,
                        name,
                        namp.LoanAmount ?? namp.EquipmentValue,
                        IsNamp: true,
                        DetailUrl: $"/namp/{namp.Id}");
                }
                else
                {
                    // A NAMP review whose application cannot be found. Still listed, but not
                    // clickable - better than sending the user to a not-found page.
                    subjects[r.Id] = new CommitteeReviewSubject(
                        Guid.Empty, string.Empty, 0m, IsNamp: true, DetailUrl: null);
                }

                continue;
            }

            var loan = await loanRepo.GetByIdAsync(r.LoanApplicationId, CancellationToken.None);
            subjects[r.Id] = new CommitteeReviewSubject(
                r.LoanApplicationId,
                loan?.CustomerName ?? string.Empty,
                loan?.RequestedAmount.Amount ?? 0m,
                IsNamp: false,
                DetailUrl: loan is null ? null : $"/applications/{r.LoanApplicationId}");
        }

        return subjects;
    }

    public async Task<List<CommitteeReviewSummary>> GetMyPendingVotesAsync(Guid userId)
    {
        try
        {
            GetMyPendingVotesHandler handler = _sp.GetRequiredService<GetMyPendingVotesHandler>();
            ApplicationResult<List<CommitteeReviewSummaryDto>> result = await handler.Handle(new GetMyPendingVotesQuery(userId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<CommitteeReviewSummary>();
            }
            
            var subjects = await ResolveCommitteeReviewSubjectsAsync(result.Data);
            var summaries = new List<CommitteeReviewSummary>();

            foreach (var r in result.Data)
            {
                var subject = subjects[r.Id];
                var votesCast = r.ApprovalVotes + r.RejectionVotes;
                var totalMembers = votesCast + r.PendingVotes;

                summaries.Add(new CommitteeReviewSummary
                {
                    ReviewId = r.Id,
                    ApplicationId = subject.ApplicationId,
                    ApplicationNumber = r.ApplicationNumber,
                    CustomerName = subject.CustomerName,
                    CommitteeType = r.CommitteeType,
                    Status = r.Status,
                    DueDate = r.DeadlineAt ?? DateTime.UtcNow.AddDays(7.0),
                    RequestedAmount = subject.Amount,
                    Amount = subject.Amount,
                    VotesCast = votesCast,
                    TotalMembers = totalMembers,
                    HasVoted = r.HasUserVoted,
                    MyVote = r.UserVote,
                    CirculatedAt = r.CirculatedAt,
                    IsNamp = subject.IsNamp,
                    DetailUrl = subject.DetailUrl
                });
            }
            
            return summaries;
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching pending votes");
            return new List<CommitteeReviewSummary>();
        }
    }

    public async Task<List<WorkflowQueueSummary>> GetQueueSummaryAsync()
    {
        try
        {
            GetQueueSummaryHandler handler = _sp.GetRequiredService<GetQueueSummaryHandler>();
            ApplicationResult<List<WorkflowQueueSummaryDto>> result = await handler.Handle(new GetQueueSummaryQuery(), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<WorkflowQueueSummary>();
            }
            return result.Data.Select((WorkflowQueueSummaryDto q) => new WorkflowQueueSummary
            {
                Stage = q.Role,
                Count = q.TotalCount,
                OverdueCount = q.OverdueCount
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching queue summary");
            return new List<WorkflowQueueSummary>();
        }
    }

    public async Task<List<WorkflowQueueItem>> GetQueueByRoleAsync(string role)
    {
        try
        {
            GetWorkflowQueueByRoleHandler handler = _sp.GetRequiredService<GetWorkflowQueueByRoleHandler>();
            ApplicationResult<List<WorkflowInstanceSummaryDto>> result = await handler.Handle(new GetWorkflowQueueByRoleQuery(role), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<WorkflowQueueItem>();
            }
            return result.Data.Select((WorkflowInstanceSummaryDto t) => new WorkflowQueueItem
            {
                ApplicationId = t.LoanApplicationId,
                ApplicationNumber = t.ApplicationNumber,
                CustomerName = t.CustomerName,
                Stage = t.CurrentStatus,
                IsOverdue = t.IsOverdue,
                AssignedTo = t.AssignedToUserId?.ToString()
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching queue by role");
            return new List<WorkflowQueueItem>();
        }
    }

    public async Task<List<OverdueWorkflowItem>> GetOverdueWorkflowsAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<GetOverdueWorkflowsHandler>();
            var result = await handler.Handle(new GetOverdueWorkflowsQuery(), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<OverdueWorkflowItem>();
            }
            return result.Data
                .Where(t => t.SLADueAt.HasValue)
                .Select(t => new OverdueWorkflowItem
                {
                    ApplicationId = t.LoanApplicationId,
                    ApplicationNumber = t.ApplicationNumber,
                    CustomerName = t.CustomerName,
                    Stage = t.CurrentStageDisplayName ?? t.CurrentStatus,
                    AssignedTo = t.AssignedRole ?? "",
                    SLABreachedAt = t.SLADueAt!.Value
                }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching overdue workflows");
            return new List<OverdueWorkflowItem>();
        }
    }

    public async Task<int> GetOverdueCountAsync()
    {
        try
        {
            var overdueItems = await GetOverdueWorkflowsAsync();
            return overdueItems.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching overdue count");
            return 0;
        }
    }

    public async Task<int> GetMyQueueCountAsync(Guid userId)
    {
        try
        {
            var tasks = await GetMyPendingTasksAsync(userId);
            return tasks.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching my queue count");
            return 0;
        }
    }

    // ── The bell ────────────────────────────────────────────────────────────────
    // Each call takes its own scope. The layout's timer fires while a page may be loading on the
    // circuit's shared DbContext, and two queries on one context at once return silently empty.

    public async Task<CRMS.Application.Notification.InApp.InAppNotificationPageDto> GetMyNotificationsAsync(Guid userId, bool unreadOnly = false, int page = 1, int pageSize = 10)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<CRMS.Application.Notification.InApp.GetMyInAppNotificationsHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.InApp.GetMyInAppNotificationsQuery(userId, unreadOnly, page, pageSize), CancellationToken.None);
            return result.IsSuccess && result.Data is not null ? result.Data : new([], 0, 0);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading notifications for user {UserId}", userId);
            return new([], 0, 0);
        }
    }

    public async Task<ApiResponse> MarkNotificationReadAsync(Guid notificationId, Guid userId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<CRMS.Application.Notification.InApp.MarkInAppNotificationReadHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.InApp.MarkInAppNotificationReadCommand(notificationId, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Could not mark the notification read");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking notification {Id} read", notificationId);
            return ApiResponse.Fail("Could not mark the notification read");
        }
    }

    public async Task<int> MarkAllNotificationsReadAsync(Guid userId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<CRMS.Application.Notification.InApp.MarkAllInAppNotificationsReadHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.InApp.MarkAllInAppNotificationsReadCommand(userId), CancellationToken.None);
            return result.IsSuccess ? result.Data : 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking all notifications read for user {UserId}", userId);
            return 0;
        }
    }

    public async Task<int> GetMyPendingVotesCountAsync(Guid userId)
    {
        try
        {
            var votes = await GetMyPendingVotesAsync(userId);
            return votes.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching pending votes count");
            return 0;
        }
    }

    public async Task<List<CommitteeReviewSummary>> GetCommitteeReviewsByStatusAsync(string? status)
    {
        try
        {
            // No status asked for means every status. It used to mean InProgress, so a list captioned
            // "All Statuses" quietly hid every decided and closed review.
            CommitteeReviewStatus? reviewStatus = null;
            if (!string.IsNullOrEmpty(status))
            {
                // Parse, never throw. An unknown status used to blow up into the catch below and come
                // back as an empty list, so a filter whose value did not match the enum looked exactly
                // like "no reviews at this status".
                if (!Enum.TryParse<CommitteeReviewStatus>(status, ignoreCase: true, out var parsed))
                {
                    _logger.LogWarning("Unknown committee review status filter {Status}", status);
                    return new List<CommitteeReviewSummary>();
                }

                reviewStatus = parsed;
            }

            var handler = _sp.GetRequiredService<GetCommitteeReviewsByStatusHandler>();
            var result = await handler.Handle(new GetCommitteeReviewsByStatusQuery(reviewStatus), CancellationToken.None);
            
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<CommitteeReviewSummary>();
            }
            
            var subjects = await ResolveCommitteeReviewSubjectsAsync(result.Data);
            var summaries = new List<CommitteeReviewSummary>();

            foreach (var r in result.Data)
            {
                var subject = subjects[r.Id];
                var votesCast = r.ApprovalVotes + r.RejectionVotes;
                var totalMembers = votesCast + r.PendingVotes;

                summaries.Add(new CommitteeReviewSummary
                {
                    ReviewId = r.Id,
                    ApplicationId = subject.ApplicationId,
                    ApplicationNumber = r.ApplicationNumber,
                    CustomerName = subject.CustomerName,
                    CommitteeType = r.CommitteeType,
                    Status = r.Status,
                    DueDate = r.DeadlineAt ?? DateTime.UtcNow.AddDays(7.0),
                    RequestedAmount = subject.Amount,
                    Amount = subject.Amount,
                    VotesCast = votesCast,
                    TotalMembers = totalMembers > 0 ? totalMembers : 1,
                    FinalDecision = r.FinalDecision,
                    IsNamp = subject.IsNamp,
                    DetailUrl = subject.DetailUrl
                });
            }
            
            return summaries;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching committee reviews by status");
            return new List<CommitteeReviewSummary>();
        }
    }

    public async Task<ReportingMetrics> GetReportingMetricsAsync()
    {
        try
        {
            DashboardSummaryDto dashboard = await _reporting.GetDashboardSummaryAsync();
            LoanFunnelDto funnel = await _reporting.GetLoanFunnelAsync(null, null);
            await _reporting.GetPortfolioSummaryAsync();
            return new ReportingMetrics
            {
                ApplicationsReceived = funnel.Submitted,
                Approved = funnel.Approved,
                ApprovalRate = (int)funnel.ApprovalRate,
                AvgProcessingDays = dashboard.Performance.AverageProcessingTimeDays,
                DisbursedAmount = funnel.DisbursedAmount
            };
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching reporting metrics");
            return new ReportingMetrics();
        }
    }

    public async Task<EnhancedReportingData> GetEnhancedReportingDataAsync(int periodDays)
    {
        try
        {
            var toDate = DateTime.UtcNow;
            var fromDate = toDate.AddDays(-periodDays);
            var prevFrom = fromDate.AddDays(-periodDays);
            var prevTo = fromDate;
            
            var funnel = await _reporting.GetLoanFunnelAsync(fromDate, toDate);
            var prevFunnel = await _reporting.GetLoanFunnelAsync(prevFrom, prevTo);
            var portfolio = await _reporting.GetPortfolioSummaryAsync();
            var slaReport = await _reporting.GetSLAReportAsync(fromDate, toDate);
            var performance = await _reporting.GetPerformanceMetricsAsync(fromDate, toDate);
            
            // Calculate growth
            var applicationsGrowth = prevFunnel.Submitted > 0 
                ? (int)Math.Round((decimal)(funnel.Submitted - prevFunnel.Submitted) / prevFunnel.Submitted * 100)
                : 0;
            var disbursementGrowth = prevFunnel.DisbursedAmount > 0
                ? (int)Math.Round((funnel.DisbursedAmount - prevFunnel.DisbursedAmount) / prevFunnel.DisbursedAmount * 100)
                : 0;
            
            // Build funnel data
            var funnelStages = new List<FunnelStageData>();
            var total = funnel.Submitted > 0 ? funnel.Submitted : 1;
            funnelStages.Add(new FunnelStageData { Stage = "Received", Count = funnel.Submitted, Percentage = 100 });
            funnelStages.Add(new FunnelStageData { Stage = "In Review", Count = funnel.InReview, Percentage = (int)Math.Round((decimal)funnel.InReview / total * 100) });
            funnelStages.Add(new FunnelStageData { Stage = "Approved", Count = funnel.Approved, Percentage = (int)Math.Round((decimal)funnel.Approved / total * 100) });
            funnelStages.Add(new FunnelStageData { Stage = "Disbursed", Count = funnel.Disbursed, Percentage = (int)Math.Round((decimal)funnel.Disbursed / total * 100) });
            funnelStages.Add(new FunnelStageData { Stage = "Rejected", Count = funnel.Rejected, Percentage = (int)Math.Round((decimal)funnel.Rejected / total * 100) });
            
            // Build portfolio data
            var portfolioData = portfolio.LoansByProduct.Select(kvp => new ProductPortfolioData
            {
                ProductName = kvp.Key,
                Count = kvp.Value,
                Amount = portfolio.OutstandingByProduct.GetValueOrDefault(kvp.Key, 0)
            }).ToList();
            
            return new EnhancedReportingData
            {
                ApplicationsReceived = funnel.Submitted,
                ApplicationsGrowth = applicationsGrowth,
                Approved = funnel.Approved,
                ApprovalRate = (int)funnel.ApprovalRate,
                AvgProcessingDays = performance.AverageProcessingTimeDays,
                ProcessingImprovement = (int)(5 - performance.AverageProcessingTimeDays), // Target is 5 days
                DisbursedAmount = funnel.DisbursedAmount,
                DisbursementGrowth = disbursementGrowth,
                Rejected = funnel.Rejected,
                InReview = funnel.InReview,
                FunnelStages = funnelStages,
                PortfolioByProduct = portfolioData,
                SlaCompliance = (int)slaReport.OverallCompliance,
                WithinSla = slaReport.OnTime,
                BreachedSla = slaReport.Breached
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching enhanced reporting data");
            return new EnhancedReportingData();
        }
    }

    public async Task<List<AuditLogSummary>> GetAuditLogsAsync(string? action = null, DateTime? from = null, DateTime? to = null)
    {
        try
        {
            GetRecentAuditLogsHandler handler = _sp.GetRequiredService<GetRecentAuditLogsHandler>();
            ApplicationResult<List<AuditLogSummaryDto>> result = await handler.Handle(new GetRecentAuditLogsQuery(), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<AuditLogSummary>();
            }
            return result.Data.Select((AuditLogSummaryDto l) => new AuditLogSummary
            {
                Id = l.Id,
                Timestamp = l.Timestamp,
                UserName = (l.UserName ?? "System"),
                Action = l.Action,
                EntityType = l.EntityType,
                EntityId = (l.EntityReference ?? ""),
                Details = l.Description,
                IpAddress = ""
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching audit logs");
            return new List<AuditLogSummary>();
        }
    }

    public async Task<(List<AuditLogSummary> Items, int TotalCount, int TotalPages)> SearchAuditLogsAsync(
        string? actionFilter = null,
        DateTime? from = null,
        DateTime? to = null,
        int pageNumber = 1,
        int pageSize = 20,
        string? searchTerm = null)
    {
        try
        {
            CRMS.Domain.Enums.AuditAction? auditAction = null;
            if (!string.IsNullOrEmpty(actionFilter) &&
                Enum.TryParse<CRMS.Domain.Enums.AuditAction>(actionFilter, true, out var parsed))
            {
                auditAction = parsed;
            }

            var handler = _sp.GetRequiredService<Application.Audit.Queries.SearchAuditLogsHandler>();
            var query = new Application.Audit.Queries.SearchAuditLogsQuery(
                Action: auditAction,
                From: from,
                To: to,
                PageNumber: pageNumber,
                PageSize: pageSize,
                SearchTerm: string.IsNullOrWhiteSpace(searchTerm) ? null : searchTerm
            );
            var result = await handler.Handle(query, CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return ([], 0, 0);

            var items = result.Data.Items.Select(l => new AuditLogSummary
            {
                Id = l.Id,
                Timestamp = l.Timestamp,
                UserName = l.UserName ?? "System",
                Action = l.Action,
                EntityType = l.EntityType,
                EntityId = l.EntityReference ?? "",
                Details = l.Description,
                IpAddress = ""
            }).ToList();

            return (items, result.Data.TotalCount, result.Data.TotalPages);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching audit logs");
            return ([], 0, 0);
        }
    }

    public async Task<List<UserSummary>> GetUsersAsync()
    {
        try
        {
            GetAllUsersHandler handler = _sp.GetRequiredService<GetAllUsersHandler>();
            ApplicationResult<List<UserSummaryDto>> result = await handler.Handle(new GetAllUsersQuery(), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<UserSummary>();
            }
            return result.Data.Select(delegate (UserSummaryDto u)
            {
                string[] array = u.FullName.Split(' ', 2);
                return new UserSummary
                {
                    Id = u.Id,
                    FirstName = ((array.Length != 0) ? array[0] : ""),
                    LastName = ((array.Length > 1) ? array[1] : ""),
                    Email = u.Email,
                    Roles = u.Roles,
                    IsActive = (u.Status == "Active"),
                    LocationId = u.LocationId
                };
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching users");
            return new List<UserSummary>();
        }
    }

    public async Task<ApiResponse> CreateUserAsync(string email, string firstName, string lastName, string? phoneNumber, Guid? locationId, List<string> roles)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Identity.Commands.RegisterUserHandler>();
            var userName = email.Split('@')[0];
            var result = await handler.Handle(new CRMS.Application.Identity.Commands.RegisterUserCommand(
                email, userName, "Welcome@1234", firstName, lastName,
                CRMS.Domain.Entities.Identity.UserType.Staff, phoneNumber, locationId, roles
            ), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to create user");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating user");
            return ApiResponse.Fail("Failed to create user");
        }
    }

    public async Task<ApiResponse> UpdateUserAsync(Guid userId, string firstName, string lastName, string? phoneNumber, Guid? locationId, List<string> roles)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Identity.Commands.UpdateUserHandler>();
            var result = await handler.Handle(new CRMS.Application.Identity.Commands.UpdateUserCommand(
                userId, firstName, lastName, phoneNumber, locationId, roles
            ), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update user");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating user {Id}", userId);
            return ApiResponse.Fail("Failed to update user");
        }
    }

    public async Task<ApiResponse> ToggleUserStatusAsync(Guid userId, bool currentlyActive)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Identity.Commands.ToggleUserStatusHandler>();
            var result = await handler.Handle(new CRMS.Application.Identity.Commands.ToggleUserStatusCommand(userId, currentlyActive), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update user status");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling user status {Id}", userId);
            return ApiResponse.Fail("Failed to update user status");
        }
    }

    // ========== Location Management ==========

    public async Task<List<LocationInfo>> GetAllLocationsAsync(bool includeInactive = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Location.Queries.GetAllLocationsHandler>();
            var result = await handler.Handle(new CRMS.Application.Location.Queries.GetAllLocationsQuery(includeInactive), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return [];
            return result.Data.Select(l => new LocationInfo
            {
                Id = l.Id,
                Code = l.Code,
                Name = l.Name,
                Type = l.Type,
                ParentLocationId = l.ParentLocationId,
                ParentLocationName = l.ParentLocationName,
                IsActive = l.IsActive,
                Address = l.Address,
                ManagerName = l.ManagerName,
                ContactPhone = l.ContactPhone,
                ContactEmail = l.ContactEmail,
                SortOrder = l.SortOrder
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching locations");
            return [];
        }
    }

    public async Task<LocationTreeNode?> GetLocationTreeAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Location.Queries.GetLocationTreeHandler>();
            var result = await handler.Handle(new CRMS.Application.Location.Queries.GetLocationTreeQuery(), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return null;
            return MapTreeNode(result.Data);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching location tree");
            return null;
        }
    }

    private static LocationTreeNode MapTreeNode(CRMS.Application.Location.DTOs.LocationTreeNodeDto dto)
    {
        return new LocationTreeNode
        {
            Id = dto.Id,
            Code = dto.Code,
            Name = dto.Name,
            Type = dto.Type,
            IsActive = dto.IsActive,
            ManagerName = dto.ManagerName,
            SortOrder = dto.SortOrder,
            Children = dto.Children.Select(MapTreeNode).ToList()
        };
    }

    public async Task<ApiResponse<Guid>> CreateLocationAsync(string code, string name, string type, Guid? parentId, string? address, string? managerName, string? contactPhone, string? contactEmail, int sortOrder)
    {
        try
        {
            if (!Enum.TryParse<CRMS.Domain.Aggregates.Location.LocationType>(type, out var locationType))
                return ApiResponse<Guid>.Fail($"Invalid location type: {type}");

            var handler = _sp.GetRequiredService<CRMS.Application.Location.Commands.CreateLocationHandler>();
            var result = await handler.Handle(new CRMS.Application.Location.Commands.CreateLocationCommand(
                code, name, locationType, parentId, address, managerName, contactPhone, contactEmail, sortOrder
            ), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<Guid>.Ok(result.Data!.Id)
                : ApiResponse<Guid>.Fail(result.Error ?? "Failed to create location");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating location");
            return ApiResponse<Guid>.Fail("Failed to create location");
        }
    }

    public async Task<ApiResponse> UpdateLocationAsync(Guid id, string name, string? address, string? managerName, string? contactPhone, string? contactEmail, int sortOrder)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Location.Commands.UpdateLocationHandler>();
            var result = await handler.Handle(new CRMS.Application.Location.Commands.UpdateLocationCommand(
                id, name, address, managerName, contactPhone, contactEmail, sortOrder
            ), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update location");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating location {Id}", id);
            return ApiResponse.Fail("Failed to update location");
        }
    }

    public async Task<ApiResponse> ToggleLocationStatusAsync(Guid id, bool currentlyActive)
    {
        try
        {
            if (currentlyActive)
            {
                var handler = _sp.GetRequiredService<CRMS.Application.Location.Commands.DeactivateLocationHandler>();
                var result = await handler.Handle(new CRMS.Application.Location.Commands.DeactivateLocationCommand(id), CancellationToken.None);
                return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to deactivate location");
            }
            else
            {
                var handler = _sp.GetRequiredService<CRMS.Application.Location.Commands.ActivateLocationHandler>();
                var result = await handler.Handle(new CRMS.Application.Location.Commands.ActivateLocationCommand(id), CancellationToken.None);
                return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to activate location");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling location status {Id}", id);
            return ApiResponse.Fail("Failed to update location status");
        }
    }

    public async Task<List<LocationInfo>> GetLocationsByTypeAsync(string type)
    {
        try
        {
            if (!Enum.TryParse<CRMS.Domain.Aggregates.Location.LocationType>(type, out var locationType))
                return [];

            var handler = _sp.GetRequiredService<CRMS.Application.Location.Queries.GetLocationsByTypeHandler>();
            var result = await handler.Handle(new CRMS.Application.Location.Queries.GetLocationsByTypeQuery(locationType), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return [];
            return result.Data.Select(l => new LocationInfo
            {
                Id = l.Id,
                Code = l.Code,
                Name = l.Name,
                Type = l.Type,
                IsActive = l.IsActive
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching locations by type {Type}", type);
            return [];
        }
    }

    public async Task<List<LocationInfo>> GetBranchesAsync()
    {
        return await GetLocationsByTypeAsync("Branch");
    }

    public async Task<List<LocationInfo>> GetAllActiveLocationsForPickerAsync()
    {
        var locations = await GetAllLocationsAsync(false);
        return locations.OrderBy(l => l.Type).ThenBy(l => l.Name).ToList();
    }

    // ========== End Location Management ==========

    public async Task<List<LoanProduct>> GetAllLoanProductsAsync()
    {
        try
        {
            GetAllLoanProductsHandler handler = _sp.GetRequiredService<GetAllLoanProductsHandler>();
            ApplicationResult<List<LoanProductSummaryDto>> result = await handler.Handle(new GetAllLoanProductsQuery(), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return new List<LoanProduct>();
            }
            return result.Data.Select((LoanProductSummaryDto p) => new LoanProduct
            {
                Id = p.Id,
                Name = p.Name,
                Code = p.Code,
                MinAmount = p.MinAmount,
                MaxAmount = p.MaxAmount,
                MinTenorMonths = p.MinTenorMonths,
                MaxTenorMonths = p.MaxTenorMonths,
                BaseInterestRate = p.BaseInterestRate,
                IsActive = (p.Status == "Active"),
                FineractProductId = p.FineractProductId,
                Segment = p.Type,
                OfferValidityDays = p.OfferValidityDays,
                AmendmentRestartStage = p.AmendmentRestartStage,
                SeasonTerms = p.SeasonTerms
            }).ToList();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching all loan products");
            return new List<LoanProduct>();
        }
    }

    public async Task<List<FineractProductInfo>> GetFineractLoanProductsAsync()
    {
        try
        {
            var fineract = _sp.GetRequiredService<IFineractDirectService>();
            var result = await fineract.GetLoanProductsAsync(activeOnly: false);
            if (!result.IsSuccess || result.Value == null)
                return [];
            return result.Value.Select(p => new FineractProductInfo
            {
                Id = p.Id,
                Name = p.Name,
                ShortName = p.ShortName,
                Description = p.Description,
                AnnualInterestRate = p.AnnualInterestRate,
                MinPrincipal = p.MinPrincipal,
                MaxPrincipal = p.MaxPrincipal,
                RepaymentFrequencyType = p.RepaymentFrequencyType,
                DefaultNumberOfRepayments = p.DefaultNumberOfRepayments,
                MinNumberOfRepayments = p.MinNumberOfRepayments,
                MaxNumberOfRepayments = p.MaxNumberOfRepayments
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching Fineract loan products");
            return [];
        }
    }

    public async Task<ApiResponse> CreateLoanProductAsync(string code, string name, string description, decimal minAmount, decimal maxAmount, int minTenorMonths, int maxTenorMonths, decimal baseInterestRate = 0m, string segment = "Corporate", int? fineractProductId = null, int? offerValidityDays = null, string? amendmentRestartStage = null, CRMS.Application.ProductCatalog.DTOs.RhshfSeasonTermsDto? seasonTerms = null)
    {
        try
        {
            var segmentType = Enum.TryParse<CRMS.Domain.Enums.LoanProductType>(segment, ignoreCase: true, out var st)
                ? st : CRMS.Domain.Enums.LoanProductType.Corporate;
            var handler = _sp.GetRequiredService<CRMS.Application.ProductCatalog.Commands.CreateLoanProductHandler>();
            var result = await handler.Handle(new CRMS.Application.ProductCatalog.Commands.CreateLoanProductCommand(
                code, name, description, segmentType,
                minAmount, maxAmount, "NGN", minTenorMonths, maxTenorMonths, baseInterestRate, fineractProductId,
                segmentType == CRMS.Domain.Enums.LoanProductType.Rhshf ? offerValidityDays : null,
                segmentType == CRMS.Domain.Enums.LoanProductType.Rhshf ? ParseRestartStage(amendmentRestartStage) : null,
                segmentType == CRMS.Domain.Enums.LoanProductType.Rhshf ? seasonTerms : null
            ), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to create product");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating loan product");
            return ApiResponse.Fail("Failed to create product");
        }
    }

    public async Task<ApiResponse> UpdateLoanProductAsync(Guid id, string name, string? description, decimal minAmount, decimal maxAmount, int minTenorMonths, int maxTenorMonths, decimal baseInterestRate = 0m, int? fineractProductId = null, string segment = "Corporate", int? offerValidityDays = null, string? amendmentRestartStage = null, CRMS.Application.ProductCatalog.DTOs.RhshfSeasonTermsDto? seasonTerms = null)
    {
        try
        {
            var segmentType = Enum.TryParse<CRMS.Domain.Enums.LoanProductType>(segment, ignoreCase: true, out var st)
                ? st : CRMS.Domain.Enums.LoanProductType.Corporate;
            var handler = _sp.GetRequiredService<CRMS.Application.ProductCatalog.Commands.UpdateLoanProductHandler>();
            var result = await handler.Handle(new CRMS.Application.ProductCatalog.Commands.UpdateLoanProductCommand(
                id, name, description ?? string.Empty, segmentType, minAmount, maxAmount, "NGN", minTenorMonths, maxTenorMonths, baseInterestRate, fineractProductId,
                segmentType == CRMS.Domain.Enums.LoanProductType.Rhshf ? offerValidityDays : null,
                segmentType == CRMS.Domain.Enums.LoanProductType.Rhshf ? ParseRestartStage(amendmentRestartStage) : null,
                segmentType == CRMS.Domain.Enums.LoanProductType.Rhshf ? seasonTerms : null
            ), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update product");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating loan product {Id}", id);
            return ApiResponse.Fail("Failed to update product");
        }
    }

    private static CRMS.Domain.Enums.RhshfInternalStage? ParseRestartStage(string? stage)
        => Enum.TryParse<CRMS.Domain.Enums.RhshfInternalStage>(stage, out var parsed) ? parsed : null;

    public async Task<ApiResponse> ToggleLoanProductAsync(Guid id, bool currentlyActive)
    {
        try
        {
            if (currentlyActive)
            {
                var handler = _sp.GetRequiredService<CRMS.Application.ProductCatalog.Commands.SuspendLoanProductHandler>();
                var result = await handler.Handle(new CRMS.Application.ProductCatalog.Commands.SuspendLoanProductCommand(id), CancellationToken.None);
                return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to suspend product");
            }
            else
            {
                var handler = _sp.GetRequiredService<CRMS.Application.ProductCatalog.Commands.ActivateLoanProductHandler>();
                var result = await handler.Handle(new CRMS.Application.ProductCatalog.Commands.ActivateLoanProductCommand(id), CancellationToken.None);
                return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to activate product");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling loan product {Id}", id);
            return ApiResponse.Fail("Failed to update product status");
        }
    }

    public async Task<ApiResponse<CollateralResult>> AddCollateralAsync(CRMS.Web.Intranet.Services.AddCollateralRequest request, Guid userId)
    {
        try
        {
            AddCollateralHandler handler = _sp.GetRequiredService<AddCollateralHandler>();
            AddCollateralCommand command = new AddCollateralCommand(
                Type: Enum.Parse<CollateralType>(request.Type, ignoreCase: true),
                LoanApplicationId: request.LoanApplicationId,
                Description: request.Description,
                CreatedByUserId: userId,
                AssetIdentifier: request.AssetIdentifier,
                Location: request.Location,
                OwnerName: request.OwnerName,
                OwnershipType: request.OwnershipType,
                CollateralTypeConfigId: request.CollateralTypeConfigId,
                IndicativeValue: request.IndicativeValue,
                Currency: request.Currency);
            ApplicationResult<CollateralDto> result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return ApiResponse<CollateralResult>.Fail(result.Error ?? "Failed to add collateral");
            }
            return ApiResponse<CollateralResult>.Ok(new CollateralResult
            {
                Id = result.Data.Id,
                Reference = result.Data.CollateralReference,
                Status = result.Data.Status
            });
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error adding collateral");
            return ApiResponse<CollateralResult>.Fail("Failed to add collateral");
        }
    }

    public async Task<ApiResponse> SetCollateralValuationAsync(Guid collateralId, SetCollateralValuationRequest request)
    {
        try
        {
            SetCollateralValuationHandler handler = _sp.GetRequiredService<SetCollateralValuationHandler>();
            SetCollateralValuationCommand command = new SetCollateralValuationCommand(
                collateralId,
                request.MarketValue,
                request.ForcedSaleValue,
                request.Currency,
                request.HaircutPercentage,
                request.ValuationBasis,
                request.ValuerAcceptableValue,
                request.ValuerName,
                request.ValuerCompany,
                request.ValuationReportPath);
            ApplicationResult<CollateralDto> result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to set valuation");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting collateral valuation");
            return ApiResponse.Fail("Failed to set collateral valuation");
        }
    }

    public async Task<ApiResponse<List<CollateralTypeConfigItem>>> GetCollateralTypeConfigsAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<GetCollateralTypeConfigsHandler>();
            var result = await handler.Handle(new GetCollateralTypeConfigsQuery(ActiveOnly: true), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return ApiResponse<List<CollateralTypeConfigItem>>.Fail(result.Error ?? "Failed to load collateral types");

            return ApiResponse<List<CollateralTypeConfigItem>>.Ok(result.Data.Select(c => new CollateralTypeConfigItem
            {
                Id = c.Id,
                Name = c.Name,
                Code = c.Code,
                HaircutRate = c.HaircutRate,
                ValuationBasis = c.ValuationBasis
            }).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading collateral type configurations");
            return ApiResponse<List<CollateralTypeConfigItem>>.Fail("Failed to load collateral types");
        }
    }

    public async Task<ApiResponse<List<CollateralTypeConfigDto>>> GetCollateralTypeConfigsAllAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<GetCollateralTypeConfigsHandler>();
            var result = await handler.Handle(new GetCollateralTypeConfigsQuery(ActiveOnly: false), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return ApiResponse<List<CollateralTypeConfigDto>>.Fail(result.Error ?? "Failed to load collateral types");
            return ApiResponse<List<CollateralTypeConfigDto>>.Ok(result.Data);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading all collateral type configurations");
            return ApiResponse<List<CollateralTypeConfigDto>>.Fail("Failed to load collateral types");
        }
    }

    // ── API consumers (customer credit check, docs/Customer_Credit_Check.md) ───────────────────────────────────

    public async Task<ApiResponse<List<CRMS.Application.CustomerCheck.DTOs.ApiConsumerDto>>> GetApiConsumersAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Queries.GetApiConsumersHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Queries.GetApiConsumersQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<List<CRMS.Application.CustomerCheck.DTOs.ApiConsumerDto>>.Ok(result.Data)
                : ApiResponse<List<CRMS.Application.CustomerCheck.DTOs.ApiConsumerDto>>.Fail(result.Error ?? "Failed to load API consumers");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading API consumers");
            return ApiResponse<List<CRMS.Application.CustomerCheck.DTOs.ApiConsumerDto>>.Fail("Failed to load API consumers");
        }
    }

    public async Task<ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>> CreateApiConsumerAsync(
        string name, string? notes, List<string> allowedSections, int perMinuteLimit, bool reuseBureauReports, int bureauReuseMaxAgeDays, Guid userId,
        CRMS.Application.CustomerCheck.Commands.ApiConsumerCallbackSettings? callback = null, string? contactEmail = null, bool allowCompanyChecks = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Commands.CreateApiConsumerHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Commands.CreateApiConsumerCommand(
                name, notes, allowedSections, perMinuteLimit, reuseBureauReports, bureauReuseMaxAgeDays, userId, callback, contactEmail, allowCompanyChecks), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Fail(result.Error ?? "Failed to create API consumer");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating API consumer");
            return ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Fail("Failed to create API consumer");
        }
    }

    public async Task<ApiResponse> UpdateApiConsumerAsync(
        Guid id, string name, string? notes, List<string> allowedSections, int perMinuteLimit, bool reuseBureauReports, int bureauReuseMaxAgeDays, Guid userId,
        CRMS.Application.CustomerCheck.Commands.ApiConsumerCallbackSettings? callback = null, string? contactEmail = null, bool? allowCompanyChecks = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Commands.UpdateApiConsumerHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Commands.UpdateApiConsumerCommand(
                id, name, notes, allowedSections, perMinuteLimit, reuseBureauReports, bureauReuseMaxAgeDays, userId, callback, contactEmail, allowCompanyChecks), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update API consumer");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating API consumer");
            return ApiResponse.Fail("Failed to update API consumer");
        }
    }

    public async Task<ApiResponse> SetApiConsumerActiveAsync(Guid id, bool isActive, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Commands.SetApiConsumerActiveHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Commands.SetApiConsumerActiveCommand(id, isActive, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update API consumer");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling API consumer");
            return ApiResponse.Fail("Failed to update API consumer");
        }
    }

    public async Task<ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>> RotateApiConsumerKeyAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Commands.RotateApiConsumerKeyHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Commands.RotateApiConsumerKeyCommand(id, userId), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Fail(result.Error ?? "Failed to rotate key");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rotating API consumer key");
            return ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Fail("Failed to rotate key");
        }
    }

    public async Task<ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>> RotateApiConsumerCallbackSecretAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Commands.RotateApiConsumerCallbackSecretHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Commands.RotateApiConsumerCallbackSecretCommand(id, userId), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Fail(result.Error ?? "Failed to rotate callback secret");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rotating API consumer callback secret");
            return ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerKeyIssuedDto>.Fail("Failed to rotate callback secret");
        }
    }

    /// <summary>Emails the consumer's contact a one-time link that issues the chosen credentials
    /// when it is opened. <paramref name="siteBaseUrl"/> is this site's public address.</summary>
    public async Task<ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerSetupLinkDto>> SendApiConsumerSetupLinkAsync(
        Guid id, bool issueKey, bool issueSecret, string siteBaseUrl, Guid userId, string userName)
    {
        try
        {
            var hours = _sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CRMS.Application.CustomerCheck.CustomerCheckSettings>>().Value.SetupLinkHours;
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Commands.SendApiConsumerSetupLinkHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Commands.SendApiConsumerSetupLinkCommand(
                id, issueKey, issueSecret, siteBaseUrl, hours, userId, userName), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerSetupLinkDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerSetupLinkDto>.Fail(result.Error ?? "Failed to send the setup link");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending API consumer setup link");
            return ApiResponse<CRMS.Application.CustomerCheck.DTOs.ApiConsumerSetupLinkDto>.Fail("Failed to send the setup link");
        }
    }

    public async Task<ApiResponse<List<CRMS.Application.CustomerCheck.DTOs.ApiConsumerSetupLinkDto>>> GetApiConsumerSetupLinksAsync(Guid id)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Commands.GetApiConsumerSetupLinksHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Commands.GetApiConsumerSetupLinksQuery(id), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<List<CRMS.Application.CustomerCheck.DTOs.ApiConsumerSetupLinkDto>>.Ok(result.Data)
                : ApiResponse<List<CRMS.Application.CustomerCheck.DTOs.ApiConsumerSetupLinkDto>>.Fail(result.Error ?? "Failed to load setup links");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading API consumer setup links");
            return ApiResponse<List<CRMS.Application.CustomerCheck.DTOs.ApiConsumerSetupLinkDto>>.Fail("Failed to load setup links");
        }
    }

    /// <summary>The consumer's current callback signing secret, for an administrator settling a
    /// dispute. Each call is written to the audit trail before anything is returned.</summary>
    public async Task<ApiResponse<string>> RevealApiConsumerCallbackSecretAsync(Guid id, Guid userId, string userName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Commands.RevealApiConsumerCallbackSecretHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Commands.RevealApiConsumerCallbackSecretCommand(id, userId, userName), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<string>.Ok(result.Data)
                : ApiResponse<string>.Fail(result.Error ?? "Failed to read the signing secret");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error revealing API consumer callback secret");
            return ApiResponse<string>.Fail("Failed to read the signing secret");
        }
    }

    // ── Partner API dashboard, checks and pricing (Admin > Partner API) ─────────────────────────

    public async Task<ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckOverviewDto>> GetCustomerCheckOverviewAsync(DateTime fromUtc, DateTime toUtc, Guid? consumerId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Reporting.GetCustomerCheckOverviewHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Reporting.GetCustomerCheckOverviewQuery(fromUtc, toUtc, consumerId), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckOverviewDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckOverviewDto>.Fail(result.Error ?? "Failed to load the partner API overview");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the partner API overview");
            return ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckOverviewDto>.Fail("Failed to load the partner API overview");
        }
    }

    public async Task<ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckStatementFile>> ExportCustomerCheckStatementAsync(Guid consumerId, DateTime fromUtc, DateTime toUtc)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Reporting.ExportCustomerCheckStatementHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Reporting.ExportCustomerCheckStatementQuery(consumerId, fromUtc, toUtc), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckStatementFile>.Ok(result.Data)
                : ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckStatementFile>.Fail(result.Error ?? "Failed to build the statement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error building a customer credit check statement");
            return ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckStatementFile>.Fail("Failed to build the statement");
        }
    }

    public async Task<ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckJobPageDto>> SearchCustomerCheckJobsAsync(
        Guid? consumerId, DateTime? fromUtc, DateTime? toUtc, string? status, string? requestId, int page, int pageSize)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Reporting.SearchCustomerCheckJobsHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Reporting.SearchCustomerCheckJobsQuery(consumerId, fromUtc, toUtc, status, requestId, page, pageSize), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckJobPageDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckJobPageDto>.Fail(result.Error ?? "Failed to load checks");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading customer credit checks");
            return ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckJobPageDto>.Fail("Failed to load checks");
        }
    }

    public async Task<ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckJobDetailDto>> GetCustomerCheckJobDetailAsync(Guid jobId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Reporting.GetCustomerCheckJobDetailHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Reporting.GetCustomerCheckJobDetailQuery(jobId), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckJobDetailDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckJobDetailDto>.Fail(result.Error ?? "Check not found");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading a customer credit check");
            return ApiResponse<CRMS.Application.CustomerCheck.Reporting.CustomerCheckJobDetailDto>.Fail("Failed to load the check");
        }
    }

    public async Task<ApiResponse> ResendCustomerCheckCallbackAsync(Guid jobId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Reporting.ResendCustomerCheckCallbackHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Reporting.ResendCustomerCheckCallbackCommand(jobId, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to queue the callback");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error re-sending a customer credit check callback");
            return ApiResponse.Fail("Failed to queue the callback");
        }
    }

    public async Task<ApiResponse<List<CRMS.Application.CustomerCheck.Reporting.CustomerCheckPriceDto>>> GetCustomerCheckPricesAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Reporting.GetCustomerCheckPricesHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Reporting.GetCustomerCheckPricesQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<List<CRMS.Application.CustomerCheck.Reporting.CustomerCheckPriceDto>>.Ok(result.Data)
                : ApiResponse<List<CRMS.Application.CustomerCheck.Reporting.CustomerCheckPriceDto>>.Fail(result.Error ?? "Failed to load prices");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading customer credit check prices");
            return ApiResponse<List<CRMS.Application.CustomerCheck.Reporting.CustomerCheckPriceDto>>.Fail("Failed to load prices");
        }
    }

    public async Task<ApiResponse> SetCustomerCheckPriceAsync(string item, decimal unitPrice, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CustomerCheck.Reporting.SetCustomerCheckPriceHandler>();
            var result = await handler.Handle(new CRMS.Application.CustomerCheck.Reporting.SetCustomerCheckPriceCommand(item, unitPrice, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to save the price");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving a customer credit check price");
            return ApiResponse.Fail("Failed to save the price");
        }
    }

    public async Task<ApiResponse> CreateCollateralTypeConfigAsync(CreateCollateralTypeConfigRequest request, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CreateCollateralTypeConfigHandler>();
            var result = await handler.Handle(new CreateCollateralTypeConfigCommand(
                request.Name, request.Code, request.HaircutRate, request.ValuationBasis, userId,
                request.Description, request.SortOrder), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to create collateral type");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating collateral type configuration");
            return ApiResponse.Fail("Failed to create collateral type");
        }
    }

    public async Task<ApiResponse> UpdateCollateralTypeConfigAsync(Guid id, UpdateCollateralTypeConfigRequest request, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<UpdateCollateralTypeConfigHandler>();
            var result = await handler.Handle(new UpdateCollateralTypeConfigCommand(
                id, request.Name, request.HaircutRate, request.ValuationBasis, userId,
                request.Description, request.SortOrder), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update collateral type");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating collateral type configuration {Id}", id);
            return ApiResponse.Fail("Failed to update collateral type");
        }
    }

    public async Task<ApiResponse> ToggleCollateralTypeConfigAsync(Guid id, bool activate, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<ToggleCollateralTypeConfigHandler>();
            var result = await handler.Handle(new ToggleCollateralTypeConfigCommand(id, activate, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update collateral type status");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling collateral type configuration {Id}", id);
            return ApiResponse.Fail("Failed to update collateral type status");
        }
    }

    public async Task<ApiResponse> RecordLegalClearanceAsync(Guid collateralId, Guid userId, string? notes)
    {
        try
        {
            var handler = _sp.GetRequiredService<RecordLegalClearanceHandler>();
            var result = await handler.Handle(new RecordLegalClearanceCommand(collateralId, userId, notes), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to record legal clearance");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording legal clearance for collateral {CollateralId}", collateralId);
            return ApiResponse.Fail("Failed to record legal clearance");
        }
    }

    public async Task<ApiResponse> ApproveCollateralAsync(Guid collateralId, Guid approvedByUserId)
    {
        try
        {
            var handler = _sp.GetRequiredService<ApproveCollateralHandler>();
            var command = new ApproveCollateralCommand(collateralId, approvedByUserId);
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to approve collateral");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error approving collateral");
            return ApiResponse.Fail("Failed to approve collateral");
        }
    }

    public async Task<ApiResponse<CollateralDocumentResult>> UploadCollateralDocumentAsync(UploadCollateralDocumentRequest request, Guid userId)
    {
        try
        {
            var fileStorage = _sp.GetRequiredService<IFileStorageService>();
            var containerName = $"collateral/{request.CollateralId}/documents";
            var filePath = await fileStorage.UploadAsync(containerName, request.FileName, request.FileContent, request.ContentType);

            var handler = _sp.GetRequiredService<UploadCollateralDocumentHandler>();
            var command = new UploadCollateralDocumentCommand(
                request.CollateralId,
                request.DocumentType,
                request.FileName,
                filePath,
                request.FileSize,
                request.ContentType,
                userId,
                request.Description
            );

            var result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return ApiResponse<CollateralDocumentResult>.Fail(result.Error ?? "Failed to upload collateral document");
            }

            return ApiResponse<CollateralDocumentResult>.Ok(new CollateralDocumentResult
            {
                Id = result.Data.Id,
                FileName = result.Data.FileName,
                DocumentType = result.Data.DocumentType
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading collateral document");
            return ApiResponse<CollateralDocumentResult>.Fail("Failed to upload collateral document");
        }
    }

    public async Task<ApiResponse> DeleteCollateralDocumentAsync(Guid collateralId, Guid documentId)
    {
        try
        {
            // Also delete the file from storage
            var repository = _sp.GetRequiredService<ICollateralRepository>();
            var collateral = await repository.GetByIdWithDetailsAsync(collateralId, CancellationToken.None);
            if (collateral == null)
                return ApiResponse.Fail("Collateral not found");

            var document = collateral.Documents.FirstOrDefault(d => d.Id == documentId);
            if (document != null && !string.IsNullOrEmpty(document.StoragePath))
            {
                var fileStorage = _sp.GetRequiredService<IFileStorageService>();
                await fileStorage.DeleteAsync(document.StoragePath);
            }

            var handler = _sp.GetRequiredService<DeleteCollateralDocumentHandler>();
            var command = new DeleteCollateralDocumentCommand(collateralId, documentId);
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to delete document");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting collateral document");
            return ApiResponse.Fail("Failed to delete collateral document");
        }
    }

    public async Task<ApiResponse> DeleteCollateralAsync(Guid collateralId)
    {
        try
        {
            ICollateralRepository repository = _sp.GetRequiredService<ICollateralRepository>();
            ILoanApplicationRepository loanRepository = _sp.GetRequiredService<ILoanApplicationRepository>();
            IUnitOfWork unitOfWork = _sp.GetRequiredService<IUnitOfWork>();
            Collateral collateral = await repository.GetByIdAsync(collateralId, CancellationToken.None);
            if (collateral == null)
            {
                return ApiResponse.Fail("Collateral not found");
            }
            // Application must be in Draft — the LoanOfficer's exclusive edit window
            LoanApplication application = await loanRepository.GetByIdAsync(collateral.LoanApplicationId, CancellationToken.None);
            if (application == null || application.Status != LoanApplicationStatus.Draft)
            {
                return ApiResponse.Fail("Collateral can only be deleted while the application is in Draft status");
            }
            repository.Delete(collateral);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error deleting collateral {CollateralId}", collateralId);
            return ApiResponse.Fail("Failed to delete collateral");
        }
    }

    public async Task<ApiResponse<GuarantorResult>> AddGuarantorAsync(AddGuarantorRequest request, Guid userId)
    {
        try
        {
            AddIndividualGuarantorHandler handler = _sp.GetRequiredService<AddIndividualGuarantorHandler>();
            AddIndividualGuarantorCommand command = new AddIndividualGuarantorCommand(GuaranteeType: Enum.Parse<GuaranteeType>(request.GuaranteeType, ignoreCase: true), LoanApplicationId: request.LoanApplicationId, FullName: request.FullName, BVN: request.BVN, CreatedByUserId: userId, RelationshipToApplicant: request.Relationship, Email: request.Email, Phone: request.Phone, Address: request.Address, GuaranteeLimit: request.GuaranteeLimit, Currency: "NGN", IsDirector: request.IsDirector, IsShareholder: request.IsShareholder, ShareholdingPercentage: request.ShareholdingPercentage, DeclaredNetWorth: request.DeclaredNetWorth, Occupation: request.Occupation, EmployerName: request.EmployerName, MonthlyIncome: request.MonthlyIncome);
            ApplicationResult<GuarantorDto> result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return ApiResponse<GuarantorResult>.Fail(result.Error ?? "Failed to add guarantor");
            }
            return ApiResponse<GuarantorResult>.Ok(new GuarantorResult
            {
                Id = result.Data.Id,
                Reference = result.Data.GuarantorReference,
                Status = result.Data.Status
            });
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error adding guarantor");
            return ApiResponse<GuarantorResult>.Fail("Failed to add guarantor");
        }
    }

    public async Task<ApiResponse> DeleteGuarantorAsync(Guid guarantorId)
    {
        try
        {
            IGuarantorRepository repository = _sp.GetRequiredService<IGuarantorRepository>();
            ILoanApplicationRepository loanRepository = _sp.GetRequiredService<ILoanApplicationRepository>();
            IUnitOfWork unitOfWork = _sp.GetRequiredService<IUnitOfWork>();
            Guarantor guarantor = await repository.GetByIdAsync(guarantorId, CancellationToken.None);
            if (guarantor == null)
            {
                return ApiResponse.Fail("Guarantor not found");
            }
            // Application must be in Draft — the LoanOfficer's exclusive edit window
            LoanApplication application = await loanRepository.GetByIdAsync(guarantor.LoanApplicationId, CancellationToken.None);
            if (application == null || application.Status != LoanApplicationStatus.Draft)
            {
                return ApiResponse.Fail("Guarantors can only be deleted while the application is in Draft status");
            }
            repository.Delete(guarantor);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error deleting guarantor {GuarantorId}", guarantorId);
            return ApiResponse.Fail("Failed to delete guarantor");
        }
    }

    public async Task<ApiResponse> ApproveGuarantorAsync(Guid guarantorId, Guid approvedByUserId)
    {
        try
        {
            var handler = _sp.GetRequiredService<ApproveGuarantorHandler>();
            var command = new ApproveGuarantorCommand(guarantorId, approvedByUserId);
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to approve guarantor");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error approving guarantor {GuarantorId}", guarantorId);
            return ApiResponse.Fail("Failed to approve guarantor");
        }
    }

    public async Task<ApiResponse> RejectGuarantorAsync(Guid guarantorId, Guid rejectedByUserId, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<RejectGuarantorHandler>();
            var command = new RejectGuarantorCommand(guarantorId, rejectedByUserId, reason);
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to reject guarantor");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rejecting guarantor {GuarantorId}", guarantorId);
            return ApiResponse.Fail("Failed to reject guarantor");
        }
    }

    public async Task<ApiResponse<DocumentResult>> UploadDocumentAsync(UploadDocumentRequest request, Guid userId)
    {
        try
        {
            IFileStorageService fileStorage = _sp.GetRequiredService<IFileStorageService>();
            string containerName = $"applications/{request.ApplicationId}/documents";
            string filePath = await fileStorage.UploadAsync(containerName, request.FileName, request.FileContent, request.ContentType);
            UploadDocumentHandler handler = _sp.GetRequiredService<UploadDocumentHandler>();
            UploadDocumentCommand command = new UploadDocumentCommand(Category: Enum.Parse<DocumentCategory>(request.Category, ignoreCase: true), ApplicationId: request.ApplicationId, FileName: request.FileName, FilePath: filePath, FileSize: request.FileSize, ContentType: request.ContentType, UploadedByUserId: userId, Description: request.Description);
            ApplicationResult<LoanApplicationDocumentDto> result = await handler.Handle(command, CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return ApiResponse<DocumentResult>.Fail(result.Error ?? "Failed to upload document");
            }

            // Auto-satisfy any CP items linked to this document category
            try
            {
                using var autoScope = _sp.CreateScope();
                var autoRepo = autoScope.ServiceProvider.GetRequiredService<CRMS.Domain.Interfaces.ILoanApplicationRepository>();
                var autoUow = autoScope.ServiceProvider.GetRequiredService<CRMS.Domain.Interfaces.IUnitOfWork>();
                var loanApp = await autoRepo.GetByIdWithChecklistAsync(request.ApplicationId, CancellationToken.None);
                if (loanApp != null)
                {
                    var satisfied = loanApp.AutoSatisfyChecklistItemsForDocument(
                        command.Category, result.Data.Id, userId);
                    if (satisfied > 0)
                    {
                        autoRepo.Update(loanApp);
                        await autoUow.SaveChangesAsync(CancellationToken.None);
                        _logger.LogInformation(
                            "Auto-satisfied {Count} CP item(s) for application {AppId} after {Category} upload",
                            satisfied, request.ApplicationId, command.Category);
                    }
                }
            }
            catch (Exception autoEx)
            {
                _logger.LogError(autoEx, "Auto-satisfy CP items failed after document upload (non-fatal)");
            }

            return ApiResponse<DocumentResult>.Ok(new DocumentResult
            {
                Id = result.Data.Id,
                FileName = result.Data.FileName,
                Status = result.Data.Status
            });
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error uploading document");
            return ApiResponse<DocumentResult>.Fail("Failed to upload document");
        }
    }

    public async Task<ApiResponse> VerifyDocumentAsync(Guid applicationId, Guid documentId, Guid userId)
    {
        try
        {
            VerifyDocumentHandler handler = _sp.GetRequiredService<VerifyDocumentHandler>();
            VerifyDocumentCommand command = new VerifyDocumentCommand(applicationId, documentId, userId);
            ApplicationResult result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to verify document");
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error verifying document");
            return ApiResponse.Fail("Failed to verify document");
        }
    }

    public async Task<ApiResponse> RejectDocumentAsync(Guid applicationId, Guid documentId, Guid userId, string reason)
    {
        try
        {
            RejectDocumentHandler handler = _sp.GetRequiredService<RejectDocumentHandler>();
            RejectDocumentCommand command = new RejectDocumentCommand(applicationId, documentId, userId, reason);
            ApplicationResult result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to reject document");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rejecting document");
            return ApiResponse.Fail("Failed to reject document");
        }
    }

    public async Task<ApiResponse> DeleteDocumentAsync(Guid applicationId, Guid documentId)
    {
        try
        {
            var handler = _sp.GetRequiredService<DeleteDocumentHandler>();
            var result = await handler.Handle(new DeleteDocumentCommand(applicationId, documentId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to delete document");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting document");
            return ApiResponse.Fail("Failed to delete document");
        }
    }

    public async Task<byte[]?> DownloadDocumentAsync(Guid applicationId, Guid documentId)
    {
        try
        {
            var repo = _sp.GetRequiredService<ILoanApplicationRepository>();
            var app = await repo.GetByIdAsync(applicationId);
            if (app == null) return null;

            var doc = app.Documents.FirstOrDefault(d => d.Id == documentId);
            if (doc == null || string.IsNullOrEmpty(doc.FilePath)) return null;

            var fileStorage = _sp.GetRequiredService<IFileStorageService>();
            return await fileStorage.DownloadAsync(doc.FilePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading document {DocumentId} for application {ApplicationId}", documentId, applicationId);
            return null;
        }
    }

    public async Task<ApiResponse<Guid>> CreateFinancialStatementAsync(Guid applicationId, int financialYear, DateTime yearEndDate, string yearType, string currency, string? auditorName, string? auditorFirm, DateTime? auditDate, string? auditOpinion, FinancialStatementModal.BalanceSheetInput bs, FinancialStatementModal.IncomeStatementInput inc, FinancialStatementModal.CashFlowInput cf, Guid userId)
    {
        try
        {
            CreateFinancialStatementHandler createHandler = _sp.GetRequiredService<CreateFinancialStatementHandler>();
            FinancialYearType yearTypeEnum = Enum.Parse<FinancialYearType>(yearType, ignoreCase: true);
            CreateFinancialStatementCommand createCommand = new CreateFinancialStatementCommand(applicationId, financialYear, yearEndDate, yearTypeEnum, InputMethod.ManualEntry, userId, currency, auditorName, auditorFirm, auditDate, auditOpinion);
            ApplicationResult<FinancialStatementDto> createResult = await createHandler.Handle(createCommand, CancellationToken.None);
            if (!createResult.IsSuccess || createResult.Data == null)
            {
                return ApiResponse<Guid>.Fail(createResult.Error ?? "Failed to create financial statement");
            }
            Guid statementId = createResult.Data.Id;
            SetBalanceSheetHandler bsHandler = _sp.GetRequiredService<SetBalanceSheetHandler>();
            SubmitBalanceSheetRequest bsRequest = new SubmitBalanceSheetRequest(bs.CashAndCashEquivalents * 1000m, bs.TradeReceivables * 1000m, bs.Inventory * 1000m, bs.PrepaidExpenses * 1000m, bs.OtherCurrentAssets * 1000m, bs.PropertyPlantEquipment * 1000m, bs.IntangibleAssets * 1000m, bs.LongTermInvestments * 1000m, bs.DeferredTaxAssets * 1000m, bs.OtherNonCurrentAssets * 1000m, bs.TradePayables * 1000m, bs.ShortTermBorrowings * 1000m, bs.CurrentPortionLongTermDebt * 1000m, bs.AccruedExpenses * 1000m, bs.TaxPayable * 1000m, bs.OtherCurrentLiabilities * 1000m, bs.LongTermDebt * 1000m, bs.DeferredTaxLiabilities * 1000m, bs.Provisions * 1000m, bs.OtherNonCurrentLiabilities * 1000m, bs.ShareCapital * 1000m, bs.SharePremium * 1000m, bs.RetainedEarnings * 1000m, bs.OtherReserves * 1000m);
            ApplicationResult<FinancialStatementDto> bsResult = await bsHandler.Handle(new SetBalanceSheetCommand(statementId, bsRequest), CancellationToken.None);
            if (!bsResult.IsSuccess)
            {
                return ApiResponse<Guid>.Fail(bsResult.Error ?? "Failed to save balance sheet");
            }
            SetIncomeStatementHandler incHandler = _sp.GetRequiredService<SetIncomeStatementHandler>();
            SubmitIncomeStatementRequest incRequest = new SubmitIncomeStatementRequest(inc.Revenue * 1000m, inc.OtherOperatingIncome * 1000m, inc.CostOfSales * 1000m, inc.SellingExpenses * 1000m, inc.AdministrativeExpenses * 1000m, inc.DepreciationAmortization * 1000m, inc.OtherOperatingExpenses * 1000m, inc.InterestIncome * 1000m, inc.InterestExpense * 1000m, inc.OtherFinanceCosts * 1000m, inc.IncomeTaxExpense * 1000m, inc.DividendsDeclared * 1000m);
            ApplicationResult<FinancialStatementDto> incResult = await incHandler.Handle(new SetIncomeStatementCommand(statementId, incRequest), CancellationToken.None);
            if (!incResult.IsSuccess)
            {
                return ApiResponse<Guid>.Fail(incResult.Error ?? "Failed to save income statement");
            }
            SetCashFlowStatementHandler cfHandler = _sp.GetRequiredService<SetCashFlowStatementHandler>();
            SubmitCashFlowStatementRequest cfRequest = new SubmitCashFlowStatementRequest(cf.ProfitBeforeTax * 1000m, cf.DepreciationAmortization * 1000m, cf.InterestExpenseAddBack * 1000m, cf.ChangesInWorkingCapital * 1000m, cf.TaxPaid * 1000m, cf.OtherOperatingAdjustments * 1000m, cf.PurchaseOfPPE * 1000m, cf.SaleOfPPE * 1000m, cf.PurchaseOfInvestments * 1000m, cf.SaleOfInvestments * 1000m, cf.InterestReceived * 1000m, cf.DividendsReceived * 1000m, 0m, cf.ProceedsFromBorrowings * 1000m, cf.RepaymentOfBorrowings * 1000m, cf.InterestPaid * 1000m, cf.DividendsPaid * 1000m, cf.ProceedsFromShareIssue * 1000m, 0m, cf.OpeningCashBalance * 1000m);
            ApplicationResult<FinancialStatementDto> cfResult = await cfHandler.Handle(new SetCashFlowStatementCommand(statementId, cfRequest), CancellationToken.None);
            if (!cfResult.IsSuccess)
            {
                return ApiResponse<Guid>.Fail(cfResult.Error ?? "Failed to save cash flow statement");
            }
            SubmitFinancialStatementHandler submitHandler = _sp.GetRequiredService<SubmitFinancialStatementHandler>();
            ApplicationResult<FinancialStatementDto> submitResult = await submitHandler.Handle(new SubmitFinancialStatementCommand(statementId), CancellationToken.None);
            if (!submitResult.IsSuccess)
            {
                return ApiResponse<Guid>.Fail(submitResult.Error ?? "Failed to submit financial statement");
            }
            return ApiResponse<Guid>.Ok(statementId);
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error creating financial statement");
            return ApiResponse<Guid>.Fail("Failed to create financial statement: " + ex2.Message);
        }
    }

    public async Task<ApiResponse> IssueOfferLetterAsync(Guid applicationId, Guid userId, string userRole, string? comments)
    {
        try
        {
            // 1. Transition the workflow to OfferGenerated
            var workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found for this application");

            // If the workflow is already at OfferGenerated (a previous partial attempt transitioned
            // the WorkflowInstance but failed before updating LoanApplication), skip the transition
            // and fall through to the domain handler to complete the remaining work.
            ApiResponse workflowResult;
            bool alreadyAtTarget = workflowInstance.CurrentStatus == LoanApplicationStatus.OfferGenerated.ToString();

            if (alreadyAtTarget)
            {
                workflowResult = ApiResponse.Ok();
            }
            else
            {
                workflowResult = await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.OfferGenerated,
                    WorkflowAction.MoveToNextStage, comments, userId, userRole);

                if (!workflowResult.Success)
                    return workflowResult;
            }

            // 2. Update LoanApplication status and seed the disbursement checklist from the product template.
            // Use a fresh scope to avoid stale entity state from the long-lived Blazor circuit DbContext.
            using var issueScope = _sp.CreateScope();
            var issueHandler = issueScope.ServiceProvider.GetRequiredService<Application.OfferAcceptance.Commands.IssueOfferLetterHandler>();
            var issueResult = await issueHandler.Handle(
                new Application.OfferAcceptance.Commands.IssueOfferLetterCommand(applicationId, userId),
                CancellationToken.None);

            if (!issueResult.IsSuccess)
                _logger.LogWarning("Checklist seeding failed for application {Id}: {Error}", applicationId, issueResult.Error);

            return workflowResult;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error issuing offer letter for application {Id}", applicationId);
            return ApiResponse.Fail($"Failed to issue offer letter: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public async Task<ApiResponse> RecordOfferAcceptanceAsync(Guid applicationId, Guid userId, string userRole, string userName, string? comments,
        DateTime customerSignedAt, OfferAcceptanceMethod acceptanceMethod, bool kfsAcknowledged)
    {
        try
        {
            // 1. Confirm offer acceptance (validates CP gate, generates Disbursement Memo PDF)
            var confirmHandler = _sp.GetRequiredService<Application.OfferAcceptance.Commands.ConfirmOfferAcceptanceHandler>();
            var confirmResult = await confirmHandler.Handle(
                new Application.OfferAcceptance.Commands.ConfirmOfferAcceptanceCommand(
                    applicationId,
                    userId,
                    userRole,
                    userName,
                    _bankSettings.BankName,
                    customerSignedAt,
                    acceptanceMethod,
                    kfsAcknowledged),
                CancellationToken.None);

            if (!confirmResult.IsSuccess)
                return ApiResponse.Fail(confirmResult.Error ?? "Offer acceptance failed");

            // 2. Transition workflow to OfferAccepted
            var workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found for this application");

            var acceptResult = await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.OfferAccepted,
                WorkflowAction.MoveToNextStage, comments, userId, userRole);
            if (!acceptResult.Success)
                return acceptResult;

            // 3. Automatically advance to SecurityPerfection (system-triggered, same pattern as BranchApproved→CreditAnalysis)
            using var secScope = _sp.CreateScope();
            var secHandler = secScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.MoveToSecurityPerfectionHandler>();
            var secResult = await secHandler.Handle(new Application.LoanApplication.Commands.MoveToSecurityPerfectionCommand(applicationId, userId), CancellationToken.None);
            if (!secResult.IsSuccess)
                return ApiResponse.Fail(secResult.Error ?? "Failed to advance to security perfection");

            // 4. Reload workflow and transition to SecurityPerfection
            workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found after offer acceptance");

            return await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.SecurityPerfection,
                WorkflowAction.MoveToNextStage, null, userId, Roles.SystemAdmin);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording offer acceptance for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to record offer acceptance");
        }
    }

    public async Task<ApiResponse> DisburseApplicationAsync(Guid applicationId, Guid userId, string userRole, string coreBankingLoanId, string? comments)
    {
        try
        {
            var workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found for this application");

            string currentStatus = workflowInstance.CurrentStatus;

            if (currentStatus == "Disbursement")
            {
                // New streamlined flow: Operations disburse directly from Disbursement status
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.CompleteCorporateDisbursementHandler>();
                var domainResult = await h.Handle(
                    new Application.LoanApplication.Commands.CompleteCorporateDisbursementCommand(applicationId, userId),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Disbursement completion failed");
            }
            else
            {
                // Old flow: GMFinance HQ approval from DisbursementHQApproval
                using var domainScope = _sp.CreateScope();
                var hqHandler = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.ApproveDisbursementHQHandler>();
                var domainResult = await hqHandler.Handle(
                    new Application.LoanApplication.Commands.ApproveDisbursementHQCommand(applicationId, userId, coreBankingLoanId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "HQ disbursement approval failed");
            }

            // Reload workflow instance after domain update
            workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found for this application");

            return await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.Disbursed,
                WorkflowAction.Complete, comments, userId, userRole);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error disbursing application {Id}", applicationId);
            return ApiResponse.Fail("Failed to disburse application");
        }
    }

    public async Task<ApiResponse> ApproveApplicationAsync(Guid applicationId, string? comments, Guid userId, string userRole)
    {
        try
        {
            WorkflowInstanceInfo workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found for this application");

            string currentStatus = workflowInstance.CurrentStatus;

            LoanApplicationStatus targetStatus = currentStatus switch
            {
                "BranchReview"               => LoanApplicationStatus.BranchApproved,
                "CreditAnalysis"             => LoanApplicationStatus.HOReview,
                "CreditReview"               => LoanApplicationStatus.CommitteeCirculation,
                "HOReview"                   => LoanApplicationStatus.LegalReview,
                "LegalReview"                => LoanApplicationStatus.LegalApproval,
                "LegalApproval"              => LoanApplicationStatus.CommitteeCirculation,
                "FinalApproval"              => LoanApplicationStatus.Approved,
                "OfferAccepted"              => LoanApplicationStatus.SecurityPerfection,
                "SecurityPerfection"         => LoanApplicationStatus.Disbursement,
                "SecurityApproval"           => LoanApplicationStatus.DisbursementPending,
                "DisbursementPending"        => LoanApplicationStatus.DisbursementHQApproval,
                _                            => LoanApplicationStatus.Approved,
            };

            // Update the LoanApplication domain status for stages that have an explicit domain command.
            // This must run before the workflow transition so credit checks are queued correctly.
            if (currentStatus == "BranchReview")
            {
                using var domainScope = _sp.CreateScope();
                var approveBranchHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.ApproveBranchHandler>();
                var domainResult = await approveBranchHandler.Handle(
                    new Application.LoanApplication.Commands.ApproveBranchCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Branch approval failed");
            }
            else if (currentStatus == "CreditAnalysis")
            {
                using var domainScope = _sp.CreateScope();
                var approveCreditAnalysisHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.ApproveCreditAnalysisHandler>();
                var domainResult = await approveCreditAnalysisHandler.Handle(
                    new Application.LoanApplication.Commands.ApproveCreditAnalysisCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Credit analysis approval failed");
            }
            else if (currentStatus == "HOReview")
            {
                using var domainScope = _sp.CreateScope();
                var moveToLegalHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.MoveToLegalReviewHandler>();
                var domainResult = await moveToLegalHandler.Handle(
                    new Application.LoanApplication.Commands.MoveToLegalReviewCommand(applicationId, userId),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Move to legal review failed");
            }
            else if (currentStatus == "LegalReview")
            {
                using var domainScope = _sp.CreateScope();
                var submitOpinionHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.SubmitLegalOpinionHandler>();
                var domainResult = await submitOpinionHandler.Handle(
                    new Application.LoanApplication.Commands.SubmitLegalOpinionCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Submit legal opinion failed");
            }
            else if (currentStatus == "LegalApproval")
            {
                using var domainScope = _sp.CreateScope();
                var approveLegalHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.ApproveLegalReviewHandler>();
                var domainResult = await approveLegalHandler.Handle(
                    new Application.LoanApplication.Commands.ApproveLegalReviewCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Legal approval failed");
            }
            else if (currentStatus == "FinalApproval")
            {
                using var domainScope = _sp.CreateScope();
                var finalApproveHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.FinalApproveHandler>();
                var domainResult = await finalApproveHandler.Handle(
                    new Application.LoanApplication.Commands.FinalApproveCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Final approval failed");
            }
            else if (currentStatus == "OfferAccepted")
            {
                using var domainScope = _sp.CreateScope();
                var loanRepo = domainScope.ServiceProvider.GetRequiredService<Domain.Interfaces.ILoanApplicationRepository>();
                var domainApp = await loanRepo.GetByIdNoTrackingAsync(applicationId);

                if (domainApp?.Status == Domain.Enums.LoanApplicationStatus.SecurityPerfection)
                {
                    // Desync recovery: domain already at SecurityPerfection but workflow is stuck at OfferAccepted.
                    // Step 1 — force-transition the workflow instance to SecurityPerfection (bypass role/action validation).
                    var wfRepo = domainScope.ServiceProvider.GetRequiredService<Domain.Interfaces.IWorkflowInstanceRepository>();
                    var uow1 = domainScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                    var stuckInstance = await wfRepo.GetByIdAsync(workflowInstance.Id, CancellationToken.None);
                    if (stuckInstance != null)
                    {
                        stuckInstance.Transition(
                            Domain.Enums.LoanApplicationStatus.SecurityPerfection,
                            Domain.Enums.WorkflowAction.MoveToNextStage,
                            "Security Perfection", "LegalOfficer", 72, userId,
                            "Workflow catch-up: recovering from domain/workflow desync", false);
                        wfRepo.Update(stuckInstance);
                        await uow1.SaveChangesAsync(CancellationToken.None);
                    }

                    // Step 2 — run domain CompleteSecurityPerfection (SecurityPerfection → Disbursement).
                    using var spScope = _sp.CreateScope();
                    var spHandler = spScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.CompleteSecurityPerfectionNewHandler>();
                    var spResult = await spHandler.Handle(
                        new Application.LoanApplication.Commands.CompleteSecurityPerfectionNewCommand(applicationId, userId, comments),
                        CancellationToken.None);
                    if (!spResult.IsSuccess)
                        return ApiResponse.Fail(spResult.Error ?? "Complete security perfection failed");

                    // Step 3 — transition workflow SecurityPerfection → Disbursement (proper validated transition).
                    using var finalScope = _sp.CreateScope();
                    var finalHandler = finalScope.ServiceProvider.GetRequiredService<TransitionWorkflowHandler>();
                    var finalCmd = new TransitionWorkflowCommand(
                        workflowInstance.Id, Domain.Enums.LoanApplicationStatus.Disbursement,
                        Domain.Enums.WorkflowAction.Approve, userId, userRole, comments);
                    var finalResult = await finalHandler.Handle(finalCmd, CancellationToken.None);
                    return finalResult.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(finalResult.Error ?? "Disbursement transition failed");
                }

                // Normal flow: domain is at OfferAccepted — advance it to SecurityPerfection.
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.MoveToSecurityPerfectionHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.MoveToSecurityPerfectionCommand(applicationId, userId), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Move to security perfection failed");
                // Falls through to TransitionWorkflowAsync below with MoveToNextStage action.
            }
            else if (currentStatus == "CreditReview")
            {
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.ApproveCreditReviewHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.ApproveCreditReviewCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Credit review approval failed");
            }
            else if (currentStatus == "SecurityPerfection")
            {
                // New streamlined flow: SecurityPerfection → Disbursement (no HeadOfLegal countersign)
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.CompleteSecurityPerfectionNewHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.CompleteSecurityPerfectionNewCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Complete security perfection failed");
            }
            else if (currentStatus == "SecurityApproval")
            {
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.ApproveSecurityPerfectionHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.ApproveSecurityPerfectionCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Security perfection approval failed");
            }
            else if (currentStatus == "DisbursementPending")
            {
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.PrepareDisbursementMemoHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.PrepareDisbursementMemoCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Prepare disbursement memo failed");
            }
            // Transition the workflow instance to reflect the new stage.
            // OfferAccepted→SecurityPerfection is seeded as MoveToNextStage; all other Approve paths use Approve.
            var transitionAction = currentStatus == "OfferAccepted" ? WorkflowAction.MoveToNextStage : WorkflowAction.Approve;
            using var transitionScope = _sp.CreateScope();
            var handler = transitionScope.ServiceProvider.GetRequiredService<TransitionWorkflowHandler>();
            var command = new TransitionWorkflowCommand(workflowInstance.Id, targetStatus, transitionAction, userId, userRole, comments);
            ApplicationResult<WorkflowInstanceDto> result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Approval failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error approving application");
            return ApiResponse.Fail("Failed to approve application");
        }
    }

    public async Task<ApiResponse> ReturnApplicationAsync(Guid applicationId, string comments, Guid userId, string userRole)
    {
        try
        {
            WorkflowInstanceInfo workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
            {
                return ApiResponse.Fail("Workflow instance not found for this application");
            }
            string currentStatus = workflowInstance.CurrentStatus;

            LoanApplicationStatus targetStatus = currentStatus switch
            {
                "BranchReview"               => LoanApplicationStatus.BranchReturned,
                "CreditAnalysis"             => LoanApplicationStatus.BranchReview,
                "CreditReview"               => LoanApplicationStatus.Draft,
                "HOReview"                   => LoanApplicationStatus.CreditAnalysis,
                "LegalReview"                => LoanApplicationStatus.HOReview,
                "LegalApproval"              => LoanApplicationStatus.LegalReview,
                "CommitteeCirculation"       => LoanApplicationStatus.HOReview,
                "SecurityPerfection"         => LoanApplicationStatus.OfferAccepted,
                "SecurityApproval"           => LoanApplicationStatus.SecurityPerfection,
                "DisbursementPending"        => LoanApplicationStatus.SecurityPerfection,
                "Disbursement"               => LoanApplicationStatus.SecurityPerfection,
                _                            => LoanApplicationStatus.BranchReturned,
            };

            // Sync LoanApplication domain status for stages that need it.
            if (currentStatus == "BranchReview")
            {
                using var domainScope = _sp.CreateScope();
                var returnHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.ReturnFromBranchHandler>();
                var domainResult = await returnHandler.Handle(
                    new Application.LoanApplication.Commands.ReturnFromBranchCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from branch failed");
            }
            else if (currentStatus == "CreditAnalysis")
            {
                using var domainScope = _sp.CreateScope();
                var returnHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.ReturnFromCreditAnalysisHandler>();
                var domainResult = await returnHandler.Handle(
                    new Application.LoanApplication.Commands.ReturnFromCreditAnalysisCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from credit analysis failed");
            }
            else if (currentStatus == "HOReview")
            {
                using var domainScope = _sp.CreateScope();
                var returnHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.ReturnFromHOReviewHandler>();
                var domainResult = await returnHandler.Handle(
                    new Application.LoanApplication.Commands.ReturnFromHOReviewCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from HO Review failed");
            }
            else if (currentStatus == "LegalReview")
            {
                using var domainScope = _sp.CreateScope();
                var returnHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.ReturnFromLegalReviewHandler>();
                var domainResult = await returnHandler.Handle(
                    new Application.LoanApplication.Commands.ReturnFromLegalReviewCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from legal review failed");
            }
            else if (currentStatus == "LegalApproval")
            {
                using var domainScope = _sp.CreateScope();
                var returnHandler = domainScope.ServiceProvider
                    .GetRequiredService<Application.LoanApplication.Commands.ReturnFromLegalApprovalHandler>();
                var domainResult = await returnHandler.Handle(
                    new Application.LoanApplication.Commands.ReturnFromLegalApprovalCommand(applicationId, userId, comments),
                    CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from legal approval failed");
            }
            else if (currentStatus == "SecurityPerfection")
            {
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.ReturnFromSecurityPerfectionHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.ReturnFromSecurityPerfectionCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from security perfection failed");
            }
            else if (currentStatus == "SecurityApproval")
            {
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.ReturnFromSecurityApprovalHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.ReturnFromSecurityApprovalCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from security approval failed");
            }
            else if (currentStatus == "CreditReview")
            {
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.ReturnFromCreditReviewHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.ReturnFromCreditReviewCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from credit review failed");
            }
            else if (currentStatus == "DisbursementPending")
            {
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.ReturnFromDisbursementPendingHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.ReturnFromDisbursementPendingCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from disbursement pending failed");
            }
            else if (currentStatus == "Disbursement")
            {
                using var domainScope = _sp.CreateScope();
                var h = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.ReturnFromDisbursementNewHandler>();
                var domainResult = await h.Handle(new Application.LoanApplication.Commands.ReturnFromDisbursementNewCommand(applicationId, userId, comments), CancellationToken.None);
                if (!domainResult.IsSuccess)
                    return ApiResponse.Fail(domainResult.Error ?? "Return from disbursement failed");
            }
            using var transitionScope = _sp.CreateScope();
            var handler = transitionScope.ServiceProvider.GetRequiredService<TransitionWorkflowHandler>();
            var command = new TransitionWorkflowCommand(workflowInstance.Id, targetStatus, WorkflowAction.Return, userId, userRole, comments);
            ApplicationResult<WorkflowInstanceDto> result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Return failed");
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error returning application");
            return ApiResponse.Fail("Failed to return application");
        }
    }

    public async Task<ApiResponse> RejectApplicationAsync(Guid applicationId, string comments, Guid userId, string userRole)
    {
        try
        {
            WorkflowInstanceInfo workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
            {
                return ApiResponse.Fail("Workflow instance not found for this application");
            }
            using var transitionScope = _sp.CreateScope();
            TransitionWorkflowHandler handler = transitionScope.ServiceProvider.GetRequiredService<TransitionWorkflowHandler>();
            TransitionWorkflowCommand command = new TransitionWorkflowCommand(workflowInstance.Id, LoanApplicationStatus.Rejected, WorkflowAction.Reject, userId, userRole, comments);
            ApplicationResult<WorkflowInstanceDto> result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Rejection failed");
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error rejecting application");
            return ApiResponse.Fail("Failed to reject application");
        }
    }

    // ── Streamlined corporate loan flow methods ──────────────────────────────

    public async Task<ApiResponse> SaveCreditAppraisalAsync(
        Guid applicationId,
        SaveCreditAppraisalArgs args,
        Guid userId)
    {
        try
        {
            string? memoPath = null;
            string? memoFileName = null;
            if (args.MemoFile != null)
            {
                const long maxSize = 20 * 1024 * 1024;
                using var ms = new System.IO.MemoryStream();
                using (var readStream = args.MemoFile.OpenReadStream(maxAllowedSize: maxSize))
                    await readStream.CopyToAsync(ms);
                var fileStorage = _sp.GetRequiredService<IFileStorageService>();
                var container = $"applications/{applicationId}/credit-appraisal";
                using var uploadStream = new System.IO.MemoryStream(ms.ToArray());
                memoPath = await fileStorage.UploadAsync(container, args.MemoFile.Name, uploadStream, args.MemoFile.ContentType);
                memoFileName = args.MemoFile.Name;
            }

            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.SaveCreditAppraisalHandler>();
            var result = await handler.Handle(
                new Application.LoanApplication.Commands.SaveCreditAppraisalCommand(
                    applicationId, userId,
                    args.Dscr, args.Leverage, args.CurrentRatio, args.Ltv,
                    args.CapacityRating, args.Recommendation, args.Notes,
                    memoPath, memoFileName, args.ClearMemo),
                CancellationToken.None);

            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to save credit appraisal");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving credit appraisal for {ApplicationId}", applicationId);
            return ApiResponse.Fail("Failed to save credit appraisal");
        }
    }

    public async Task<ApiResponse> CompleteLegalReviewAsync(Guid applicationId, Guid userId, string note)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.CompleteLegalReviewHandler>();
            var result = await handler.Handle(
                new Application.LoanApplication.Commands.CompleteLegalReviewCommand(applicationId, userId, note),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to complete legal review");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error completing legal review for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to complete legal review");
        }
    }

    public async Task<ApiResponse> RatifyCorporateLoanAsync(
        Guid applicationId, Guid userId, string userRole, string userName, string? note)
    {
        try
        {
            // 1. Record ratification data on domain entity (stays at Ratification status)
            using var domainScope = _sp.CreateScope();
            var handler = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.RatifyCorporateLoanHandler>();
            var domainResult = await handler.Handle(
                new Application.LoanApplication.Commands.RatifyCorporateLoanCommand(
                    applicationId, userId, null, null, null, note),
                CancellationToken.None);
            if (!domainResult.IsSuccess)
                return ApiResponse.Fail(domainResult.Error ?? "Ratification failed");

            // 2. Transition workflow: Ratification → OfferGenerated
            var workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found");

            var wfResult = await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.OfferGenerated,
                WorkflowAction.Approve, note, userId, userRole);
            if (!wfResult.Success) return wfResult;

            // 3. Advance domain status to OfferGenerated + seed checklist
            using var issueScope = _sp.CreateScope();
            var issueHandler = issueScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.IssueRatifiedOfferLetterHandler>();
            var issueResult = await issueHandler.Handle(
                new Application.LoanApplication.Commands.IssueRatifiedOfferLetterCommand(applicationId, userId),
                CancellationToken.None);
            if (!issueResult.IsSuccess)
                _logger.LogWarning("Domain OfferGenerated update failed during ratification for {Id}: {Error}", applicationId, issueResult.Error);

            // 4. Generate offer letter PDF now that domain is at OfferGenerated (best-effort)
            var pdfResult = await GenerateOfferLetterAsync(applicationId, userId, userName);
            if (!pdfResult.Success)
                _logger.LogWarning("Offer letter PDF generation failed during ratification for {Id}: {Error}", applicationId, pdfResult.Error);

            return wfResult;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ratifying corporate loan for application {Id}", applicationId);
            return ApiResponse.Fail("Ratification failed");
        }
    }

    public async Task<ApiResponse> DeclineRatificationAsync(
        Guid applicationId, Guid userId, string userRole, string reason)
    {
        try
        {
            using var domainScope = _sp.CreateScope();
            var handler = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.DeclineRatificationHandler>();
            var domainResult = await handler.Handle(
                new Application.LoanApplication.Commands.DeclineRatificationCommand(applicationId, userId, reason),
                CancellationToken.None);
            if (!domainResult.IsSuccess)
                return ApiResponse.Fail(domainResult.Error ?? "Decline failed");

            var workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found");

            return await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.RatificationDeclined,
                WorkflowAction.Reject, reason, userId, userRole);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error declining ratification for application {Id}", applicationId);
            return ApiResponse.Fail("Decline failed");
        }
    }

    public async Task<ApiResponse> IssueRatifiedOfferLetterAsync(Guid applicationId, Guid userId, string userRole)
    {
        try
        {
            var workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found");

            // Transition workflow: Ratification → OfferGenerated
            var wfResult = await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.OfferGenerated,
                WorkflowAction.Approve, null, userId, userRole);
            if (!wfResult.Success)
                return wfResult;

            // Update domain: Ratification → OfferGenerated + seed checklist
            using var issueScope = _sp.CreateScope();
            var handler = issueScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.IssueRatifiedOfferLetterHandler>();
            var result = await handler.Handle(
                new Application.LoanApplication.Commands.IssueRatifiedOfferLetterCommand(applicationId, userId),
                CancellationToken.None);
            if (!result.IsSuccess)
                _logger.LogWarning("Ratified offer letter domain update failed for {Id}: {Error}", applicationId, result.Error);

            return wfResult;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error issuing ratified offer letter for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to issue offer letter");
        }
    }

    public async Task<ApiResponse> RecordCorporateOfferAcceptanceAsync(
        Guid applicationId, Guid userId, string userRole,
        DateTime customerSignedAt, OfferAcceptanceMethod acceptanceMethod, bool kfsAcknowledged)
    {
        try
        {
            // Step 1: Record acceptance on domain object
            using var domainScope = _sp.CreateScope();
            var handler = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.RecordCorporateOfferAcceptanceHandler>();
            var domainResult = await handler.Handle(
                new Application.LoanApplication.Commands.RecordCorporateOfferAcceptanceCommand(
                    applicationId, userId, customerSignedAt, acceptanceMethod, kfsAcknowledged),
                CancellationToken.None);
            if (!domainResult.IsSuccess)
                return ApiResponse.Fail(domainResult.Error ?? "Offer acceptance failed");

            // Step 2: Generate and store Disbursement Memo PDF
            try
            {
                using var memoScope = _sp.CreateScope();
                var repo = memoScope.ServiceProvider.GetRequiredService<CRMS.Domain.Interfaces.ILoanApplicationRepository>();
                var pdfGen = memoScope.ServiceProvider.GetRequiredService<Application.OfferAcceptance.Interfaces.IDisbursementMemoPdfGenerator>();
                var fileStorage = memoScope.ServiceProvider.GetRequiredService<CRMS.Domain.Interfaces.IFileStorageService>();
                var uow = memoScope.ServiceProvider.GetRequiredService<CRMS.Domain.Interfaces.IUnitOfWork>();

                var loanApp = await repo.GetByIdWithChecklistAsync(applicationId, CancellationToken.None);
                if (loanApp != null)
                {
                    var memoRequest = new Application.OfferAcceptance.Interfaces.DisbursementMemoRequest(
                        ApplicationNumber: loanApp.ApplicationNumber,
                        CustomerName: loanApp.CustomerName,
                        ApprovedAmount: loanApp.ApprovedAmount?.Amount ?? loanApp.RequestedAmount.Amount,
                        ApprovedTenorMonths: loanApp.ApprovedTenorMonths ?? loanApp.RequestedTenorMonths,
                        ApprovedInterestRate: loanApp.ApprovedInterestRate ?? loanApp.InterestRatePerAnnum,
                        OfferIssuedAt: loanApp.OfferIssuedAt ?? DateTime.UtcNow,
                        OfferAcceptedAt: loanApp.OfferAcceptedAt ?? DateTime.UtcNow,
                        AcceptedByUserName: userRole,
                        BankName: _bankSettings.BankName,
                        ChecklistItems: loanApp.ChecklistItems.OrderBy(i => i.SortOrder).Select(i =>
                            new Application.OfferAcceptance.Interfaces.DisbursementChecklistItemDto(
                                ItemName: i.ItemName,
                                ConditionType: i.ConditionType.ToString(),
                                IsMandatory: i.IsMandatory,
                                Status: i.Status.ToString(),
                                SatisfiedByUserName: null,
                                SatisfiedAt: i.SatisfiedAt,
                                WaiverProposedByUserName: null,
                                WaiverReason: i.WaiverReason,
                                WaiverApprovedByUserName: null,
                                WaiverRatifiedAt: i.WaiverRatifiedAt,
                                DueDate: i.DueDate
                            )).ToList()
                    );

                    var pdfBytes = await pdfGen.GenerateAsync(memoRequest, CancellationToken.None);
                    var fileName = $"DisbursementMemo_{loanApp.ApplicationNumber}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.pdf";
                    var storagePath = await fileStorage.UploadAsync(
                        containerName: "disbursementmemos",
                        fileName: $"{loanApp.ApplicationNumber}/{fileName}",
                        content: pdfBytes,
                        contentType: "application/pdf",
                        ct: CancellationToken.None);

                    loanApp.SetDisbursementMemoPath(storagePath);
                    repo.Update(loanApp);
                    await uow.SaveChangesAsync(CancellationToken.None);
                }
            }
            catch (Exception memoEx)
            {
                // Log but don't fail acceptance — memo can be regenerated
                _logger.LogError(memoEx, "Disbursement memo generation failed for application {Id}; acceptance still recorded", applicationId);
            }

            // Step 3: Transition workflow to OfferAccepted
            var workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found");

            return await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.OfferAccepted,
                WorkflowAction.MoveToNextStage, null, userId, userRole);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording corporate offer acceptance for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to record offer acceptance");
        }
    }

    public async Task<ApiResponse> RegenerateDisbursementMemoAsync(Guid applicationId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<CRMS.Domain.Interfaces.ILoanApplicationRepository>();
            var pdfGen = scope.ServiceProvider.GetRequiredService<Application.OfferAcceptance.Interfaces.IDisbursementMemoPdfGenerator>();
            var fileStorage = scope.ServiceProvider.GetRequiredService<CRMS.Domain.Interfaces.IFileStorageService>();
            var uow = scope.ServiceProvider.GetRequiredService<CRMS.Domain.Interfaces.IUnitOfWork>();

            var loanApp = await repo.GetByIdWithChecklistAsync(applicationId, CancellationToken.None);
            if (loanApp == null)
                return ApiResponse.Fail("Loan application not found");

            var memoRequest = new Application.OfferAcceptance.Interfaces.DisbursementMemoRequest(
                ApplicationNumber: loanApp.ApplicationNumber,
                CustomerName: loanApp.CustomerName,
                ApprovedAmount: loanApp.ApprovedAmount?.Amount ?? loanApp.RequestedAmount.Amount,
                ApprovedTenorMonths: loanApp.ApprovedTenorMonths ?? loanApp.RequestedTenorMonths,
                ApprovedInterestRate: loanApp.ApprovedInterestRate ?? loanApp.InterestRatePerAnnum,
                OfferIssuedAt: loanApp.OfferIssuedAt ?? DateTime.UtcNow,
                OfferAcceptedAt: loanApp.OfferAcceptedAt ?? DateTime.UtcNow,
                AcceptedByUserName: loanApp.CustomerName,
                BankName: _bankSettings.BankName,
                ChecklistItems: loanApp.ChecklistItems.OrderBy(i => i.SortOrder).Select(i =>
                    new Application.OfferAcceptance.Interfaces.DisbursementChecklistItemDto(
                        ItemName: i.ItemName,
                        ConditionType: i.ConditionType.ToString(),
                        IsMandatory: i.IsMandatory,
                        Status: i.Status.ToString(),
                        SatisfiedByUserName: null,
                        SatisfiedAt: i.SatisfiedAt,
                        WaiverProposedByUserName: null,
                        WaiverReason: i.WaiverReason,
                        WaiverApprovedByUserName: null,
                        WaiverRatifiedAt: i.WaiverRatifiedAt,
                        DueDate: i.DueDate
                    )).ToList()
            );

            var pdfBytes = await pdfGen.GenerateAsync(memoRequest, CancellationToken.None);
            var fileName = $"DisbursementMemo_{loanApp.ApplicationNumber}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.pdf";
            var storagePath = await fileStorage.UploadAsync(
                containerName: "disbursementmemos",
                fileName: $"{loanApp.ApplicationNumber}/{fileName}",
                content: pdfBytes,
                contentType: "application/pdf",
                ct: CancellationToken.None);

            loanApp.SetDisbursementMemoPath(storagePath);
            repo.Update(loanApp);
            await uow.SaveChangesAsync(CancellationToken.None);

            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error regenerating disbursement memo for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to generate disbursement memo");
        }
    }

    public async Task<ApiResponse> AdvanceToSecurityPerfectionAsync(Guid applicationId, Guid userId, string userRole)
    {
        try
        {
            using var domainScope = _sp.CreateScope();
            var handler = domainScope.ServiceProvider.GetRequiredService<Application.LoanApplication.Commands.MoveToSecurityPerfectionHandler>();
            var domainResult = await handler.Handle(
                new Application.LoanApplication.Commands.MoveToSecurityPerfectionCommand(applicationId, userId),
                CancellationToken.None);
            if (!domainResult.IsSuccess)
                return ApiResponse.Fail(domainResult.Error ?? "Failed to advance to security perfection");

            var workflowInstance = await GetWorkflowInstanceByApplicationIdAsync(applicationId);
            if (workflowInstance == null)
                return ApiResponse.Fail("Workflow instance not found");

            return await TransitionWorkflowAsync(workflowInstance.Id, LoanApplicationStatus.SecurityPerfection,
                WorkflowAction.MoveToNextStage, null, userId, userRole);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error advancing to security perfection for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to advance to security perfection");
        }
    }

    private async Task<WorkflowInstanceInfo?> GetWorkflowInstanceByApplicationIdAsync(Guid applicationId)
    {
        try
        {
            using var scope = _sp.CreateScope();
            GetWorkflowByLoanApplicationHandler handler = scope.ServiceProvider.GetRequiredService<GetWorkflowByLoanApplicationHandler>();
            ApplicationResult<WorkflowInstanceDto> result = await handler.Handle(new GetWorkflowByLoanApplicationQuery(applicationId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return null;
            }
            return new WorkflowInstanceInfo
            {
                Id = result.Data.Id,
                CurrentStatus = result.Data.CurrentStatus
            };
        }
        catch
        {
            return null;
        }
    }

    public async Task<ApiResponse<Guid>> CreateFinancialStatementFromExcelAsync(Guid applicationId, CreateFinancialStatementFromExcelRequest request, Guid userId)
    {
        try
        {
            IFinancialStatementRepository repository = _sp.GetRequiredService<IFinancialStatementRepository>();
            IUnitOfWork unitOfWork = _sp.GetRequiredService<IUnitOfWork>();
            string yearType = request.YearType;
            if (1 == 0)
            {
            }
            string text = yearType;
            FinancialYearType financialYearType = ((text == "ManagementAccounts") ? FinancialYearType.ManagementAccounts : ((text == "Projected") ? FinancialYearType.Projected : FinancialYearType.Audited));
            if (1 == 0)
            {
            }
            FinancialYearType yearType2 = financialYearType;
            Result<FinancialStatement> createResult = FinancialStatement.Create(applicationId, request.Year, new DateTime(request.Year, 12, 31), yearType2, InputMethod.ExcelUpload, (userId != Guid.Empty) ? userId : Guid.NewGuid());
            if (createResult.IsFailure)
            {
                return ApiResponse<Guid>.Fail(createResult.Error);
            }
            FinancialStatement statement = createResult.Value;
            BalanceSheetData bs = request.BalanceSheet;
            BalanceSheet balanceSheet = BalanceSheet.Create(statement.Id, bs.CashAndCashEquivalents * 1000m, bs.TradeReceivables * 1000m, bs.Inventory * 1000m, bs.PrepaidExpenses * 1000m, bs.OtherCurrentAssets * 1000m, bs.PropertyPlantEquipment * 1000m, bs.IntangibleAssets * 1000m, bs.LongTermInvestments * 1000m, bs.DeferredTaxAssets * 1000m, bs.OtherNonCurrentAssets * 1000m, bs.TradePayables * 1000m, bs.ShortTermBorrowings * 1000m, bs.CurrentPortionLongTermDebt * 1000m, bs.AccruedExpenses * 1000m, bs.TaxPayable * 1000m, bs.OtherCurrentLiabilities * 1000m, bs.LongTermDebt * 1000m, bs.DeferredTaxLiabilities * 1000m, bs.Provisions * 1000m, bs.OtherNonCurrentLiabilities * 1000m, bs.ShareCapital * 1000m, bs.SharePremium * 1000m, bs.RetainedEarnings * 1000m, bs.OtherReserves * 1000m);
            Result bsResult = statement.SetBalanceSheet(balanceSheet);
            if (bsResult.IsFailure)
            {
                return ApiResponse<Guid>.Fail("Failed to set balance sheet: " + bsResult.Error);
            }
            IncomeStatementData inc = request.IncomeStatement;
            IncomeStatement incomeStatement = IncomeStatement.Create(statement.Id, inc.Revenue * 1000m, inc.OtherOperatingIncome * 1000m, inc.CostOfSales * 1000m, inc.SellingExpenses * 1000m, inc.AdministrativeExpenses * 1000m, inc.DepreciationAmortization * 1000m, inc.OtherOperatingExpenses * 1000m, inc.InterestIncome * 1000m, inc.InterestExpense * 1000m, inc.OtherFinanceCosts * 1000m, inc.IncomeTaxExpense * 1000m, inc.DividendsDeclared * 1000m);
            Result isResult = statement.SetIncomeStatement(incomeStatement);
            if (isResult.IsFailure)
            {
                return ApiResponse<Guid>.Fail("Failed to set income statement: " + isResult.Error);
            }
            if (request.CashFlow != null)
            {
                CashFlowData cf = request.CashFlow;
                CashFlowStatement cashFlowStatement = CashFlowStatement.Create(statement.Id, cf.ProfitBeforeTax * 1000m, cf.DepreciationAmortization * 1000m, cf.InterestExpenseAddBack * 1000m, cf.ChangesInWorkingCapital * 1000m, cf.TaxPaid * 1000m, cf.OtherOperatingAdjustments * 1000m, cf.PurchaseOfPPE * 1000m, cf.SaleOfPPE * 1000m, cf.PurchaseOfInvestments * 1000m, cf.SaleOfInvestments * 1000m, cf.InterestReceived * 1000m, cf.DividendsReceived * 1000m, cf.OtherInvestingActivities * 1000m, cf.ProceedsFromBorrowings * 1000m, cf.RepaymentOfBorrowings * 1000m, cf.InterestPaid * 1000m, cf.DividendsPaid * 1000m, cf.ProceedsFromShareIssue * 1000m, cf.OtherFinancingActivities * 1000m, cf.OpeningCashBalance * 1000m);
                Result cfResult = statement.SetCashFlowStatement(cashFlowStatement);
                if (cfResult.IsFailure)
                {
                    _logger.LogWarning("Failed to set cash flow: {Error}", cfResult.Error);
                }
            }
            await repository.AddAsync(statement, CancellationToken.None);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            _logger.LogInformation("Created financial statement {Id} for application {AppId}, Year {Year} with BS TotalAssets={TotalAssets}", statement.Id, applicationId, request.Year, statement.BalanceSheet?.TotalAssets ?? 0m);
            return ApiResponse<Guid>.Ok(statement.Id);
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error creating financial statement from Excel for application {ApplicationId}", applicationId);
            return ApiResponse<Guid>.Fail("Error: " + ex2.Message);
        }
    }

    public async Task<FinancialStatementDetailDto?> GetFinancialStatementByIdAsync(Guid statementId)
    {
        try
        {
            IFinancialStatementRepository repository = _sp.GetRequiredService<IFinancialStatementRepository>();
            FinancialStatement statement = await repository.GetByIdWithDetailsAsync(statementId, CancellationToken.None);
            if (statement == null)
            {
                return null;
            }
            return new FinancialStatementDetailDto
            {
                Id = statement.Id,
                Year = statement.FinancialYear,
                YearEndDate = statement.YearEndDate,
                YearType = statement.YearType.ToString(),
                Status = statement.Status.ToString(),
                BalanceSheet = ((statement.BalanceSheet != null) ? new BalanceSheetDetailDto
                {
                    CashAndCashEquivalents = statement.BalanceSheet.CashAndCashEquivalents,
                    TradeReceivables = statement.BalanceSheet.TradeReceivables,
                    Inventory = statement.BalanceSheet.Inventory,
                    PrepaidExpenses = statement.BalanceSheet.PrepaidExpenses,
                    OtherCurrentAssets = statement.BalanceSheet.OtherCurrentAssets,
                    PropertyPlantEquipment = statement.BalanceSheet.PropertyPlantEquipment,
                    IntangibleAssets = statement.BalanceSheet.IntangibleAssets,
                    LongTermInvestments = statement.BalanceSheet.LongTermInvestments,
                    DeferredTaxAssets = statement.BalanceSheet.DeferredTaxAssets,
                    OtherNonCurrentAssets = statement.BalanceSheet.OtherNonCurrentAssets,
                    TradePayables = statement.BalanceSheet.TradePayables,
                    ShortTermBorrowings = statement.BalanceSheet.ShortTermBorrowings,
                    CurrentPortionLongTermDebt = statement.BalanceSheet.CurrentPortionLongTermDebt,
                    AccruedExpenses = statement.BalanceSheet.AccruedExpenses,
                    TaxPayable = statement.BalanceSheet.TaxPayable,
                    OtherCurrentLiabilities = statement.BalanceSheet.OtherCurrentLiabilities,
                    LongTermDebt = statement.BalanceSheet.LongTermDebt,
                    DeferredTaxLiabilities = statement.BalanceSheet.DeferredTaxLiabilities,
                    Provisions = statement.BalanceSheet.Provisions,
                    OtherNonCurrentLiabilities = statement.BalanceSheet.OtherNonCurrentLiabilities,
                    ShareCapital = statement.BalanceSheet.ShareCapital,
                    SharePremium = statement.BalanceSheet.SharePremium,
                    RetainedEarnings = statement.BalanceSheet.RetainedEarnings,
                    OtherReserves = statement.BalanceSheet.OtherReserves
                } : null),
                IncomeStatement = ((statement.IncomeStatement != null) ? new IncomeStatementDetailDto
                {
                    Revenue = statement.IncomeStatement.Revenue,
                    OtherOperatingIncome = statement.IncomeStatement.OtherOperatingIncome,
                    CostOfSales = statement.IncomeStatement.CostOfSales,
                    SellingExpenses = statement.IncomeStatement.SellingExpenses,
                    AdministrativeExpenses = statement.IncomeStatement.AdministrativeExpenses,
                    DepreciationAmortization = statement.IncomeStatement.DepreciationAmortization,
                    OtherOperatingExpenses = statement.IncomeStatement.OtherOperatingExpenses,
                    InterestIncome = statement.IncomeStatement.InterestIncome,
                    InterestExpense = statement.IncomeStatement.InterestExpense,
                    OtherFinanceCosts = statement.IncomeStatement.OtherFinanceCosts,
                    IncomeTaxExpense = statement.IncomeStatement.IncomeTaxExpense,
                    DividendsDeclared = statement.IncomeStatement.DividendsDeclared
                } : null),
                CashFlow = ((statement.CashFlowStatement != null) ? new CashFlowDetailDto
                {
                    ProfitBeforeTax = statement.CashFlowStatement.ProfitBeforeTax,
                    DepreciationAmortization = statement.CashFlowStatement.DepreciationAmortization,
                    InterestExpenseAddBack = statement.CashFlowStatement.InterestExpenseAddBack,
                    ChangesInWorkingCapital = statement.CashFlowStatement.ChangesInWorkingCapital,
                    TaxPaid = statement.CashFlowStatement.TaxPaid,
                    OtherOperatingAdjustments = statement.CashFlowStatement.OtherOperatingAdjustments,
                    PurchaseOfPPE = statement.CashFlowStatement.PurchaseOfPPE,
                    SaleOfPPE = statement.CashFlowStatement.SaleOfPPE,
                    PurchaseOfInvestments = statement.CashFlowStatement.PurchaseOfInvestments,
                    SaleOfInvestments = statement.CashFlowStatement.SaleOfInvestments,
                    InterestReceived = statement.CashFlowStatement.InterestReceived,
                    DividendsReceived = statement.CashFlowStatement.DividendsReceived,
                    ProceedsFromBorrowings = statement.CashFlowStatement.ProceedsFromBorrowings,
                    RepaymentOfBorrowings = statement.CashFlowStatement.RepaymentOfBorrowings,
                    InterestPaid = statement.CashFlowStatement.InterestPaid,
                    DividendsPaid = statement.CashFlowStatement.DividendsPaid,
                    ProceedsFromShareIssue = statement.CashFlowStatement.ProceedsFromShareIssue,
                    OpeningCashBalance = statement.CashFlowStatement.OpeningCashBalance
                } : null)
            };
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error fetching financial statement {Id}", statementId);
            return null;
        }
    }

    public async Task<ApiResponse<Guid>> UpdateFinancialStatementAsync(Guid statementId, int financialYear, DateTime yearEndDate, string yearType, string currency, string? auditorName, string? auditorFirm, DateTime? auditDate, string? auditOpinion, BalanceSheetInputDto bsInput, IncomeStatementInputDto incInput, CashFlowInputDto cfInput, Guid userId)
    {
        try
        {
            IFinancialStatementRepository repository = _sp.GetRequiredService<IFinancialStatementRepository>();
            IUnitOfWork unitOfWork = _sp.GetRequiredService<IUnitOfWork>();
            FinancialStatement statement = await repository.GetByIdWithDetailsAsync(statementId, CancellationToken.None);
            if (statement == null)
            {
                return ApiResponse<Guid>.Fail("Financial statement not found");
            }
            if (statement.Status != FinancialStatementStatus.Draft)
            {
                return ApiResponse<Guid>.Fail("Only draft statements can be edited");
            }
            BalanceSheet balanceSheet = BalanceSheet.Create(statement.Id, bsInput.CashAndCashEquivalents * 1000m, bsInput.TradeReceivables * 1000m, bsInput.Inventory * 1000m, bsInput.PrepaidExpenses * 1000m, bsInput.OtherCurrentAssets * 1000m, bsInput.PropertyPlantEquipment * 1000m, bsInput.IntangibleAssets * 1000m, bsInput.LongTermInvestments * 1000m, bsInput.DeferredTaxAssets * 1000m, bsInput.OtherNonCurrentAssets * 1000m, bsInput.TradePayables * 1000m, bsInput.ShortTermBorrowings * 1000m, bsInput.CurrentPortionLongTermDebt * 1000m, bsInput.AccruedExpenses * 1000m, bsInput.TaxPayable * 1000m, bsInput.OtherCurrentLiabilities * 1000m, bsInput.LongTermDebt * 1000m, bsInput.DeferredTaxLiabilities * 1000m, bsInput.Provisions * 1000m, bsInput.OtherNonCurrentLiabilities * 1000m, bsInput.ShareCapital * 1000m, bsInput.SharePremium * 1000m, bsInput.RetainedEarnings * 1000m, bsInput.OtherReserves * 1000m);
            if (!balanceSheet.IsBalanced())
            {
                return ApiResponse<Guid>.Fail("Balance Sheet does not balance. Total Assets must equal Total Liabilities + Equity.");
            }
            IncomeStatement incomeStatement = IncomeStatement.Create(statement.Id, incInput.Revenue * 1000m, incInput.OtherOperatingIncome * 1000m, incInput.CostOfSales * 1000m, incInput.SellingExpenses * 1000m, incInput.AdministrativeExpenses * 1000m, incInput.DepreciationAmortization * 1000m, incInput.OtherOperatingExpenses * 1000m, incInput.InterestIncome * 1000m, incInput.InterestExpense * 1000m, incInput.OtherFinanceCosts * 1000m, incInput.IncomeTaxExpense * 1000m, incInput.DividendsDeclared * 1000m);
            CashFlowStatement cashFlowStatement = CashFlowStatement.Create(statement.Id, cfInput.ProfitBeforeTax * 1000m, cfInput.DepreciationAmortization * 1000m, cfInput.InterestExpenseAddBack * 1000m, cfInput.ChangesInWorkingCapital * 1000m, cfInput.TaxPaid * 1000m, cfInput.OtherOperatingAdjustments * 1000m, cfInput.PurchaseOfPPE * 1000m, cfInput.SaleOfPPE * 1000m, cfInput.PurchaseOfInvestments * 1000m, cfInput.SaleOfInvestments * 1000m, cfInput.InterestReceived * 1000m, cfInput.DividendsReceived * 1000m, 0m, cfInput.ProceedsFromBorrowings * 1000m, cfInput.RepaymentOfBorrowings * 1000m, cfInput.InterestPaid * 1000m, cfInput.DividendsPaid * 1000m, cfInput.ProceedsFromShareIssue * 1000m, 0m, cfInput.OpeningCashBalance * 1000m);
            Result bsResult = statement.SetBalanceSheet(balanceSheet);
            if (bsResult.IsFailure)
            {
                return ApiResponse<Guid>.Fail("Failed to update balance sheet: " + bsResult.Error);
            }
            Result isResult = statement.SetIncomeStatement(incomeStatement);
            if (isResult.IsFailure)
            {
                return ApiResponse<Guid>.Fail("Failed to update income statement: " + isResult.Error);
            }
            Result cfResult = statement.SetCashFlowStatement(cashFlowStatement);
            if (cfResult.IsFailure)
            {
                _logger.LogWarning("Failed to update cash flow: {Error}", cfResult.Error);
            }
            repository.Update(statement);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            _logger.LogInformation("Updated financial statement {Id}", statementId);
            return ApiResponse<Guid>.Ok(statementId);
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error updating financial statement {Id}", statementId);
            return ApiResponse<Guid>.Fail("Error: " + ex2.Message);
        }
    }

    public async Task<ApiResponse> DeleteFinancialStatementAsync(Guid statementId)
    {
        try
        {
            IFinancialStatementRepository repository = _sp.GetRequiredService<IFinancialStatementRepository>();
            IUnitOfWork unitOfWork = _sp.GetRequiredService<IUnitOfWork>();
            FinancialStatement statement = await repository.GetByIdAsync(statementId, CancellationToken.None);
            if (statement == null)
            {
                return ApiResponse.Fail("Financial statement not found");
            }
            if (statement.Status != FinancialStatementStatus.Draft)
            {
                return ApiResponse.Fail("Only draft statements can be deleted. This statement has already been submitted for review.");
            }
            repository.Delete(statement);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            _logger.LogInformation("Deleted financial statement {Id}", statementId);
            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error deleting financial statement {Id}", statementId);
            return ApiResponse.Fail("Error: " + ex2.Message);
        }
    }

    public async Task<ApiResponse> DeleteAllFinancialStatementsAsync(Guid applicationId)
    {
        try
        {
            IFinancialStatementRepository repository = _sp.GetRequiredService<IFinancialStatementRepository>();
            IUnitOfWork unitOfWork = _sp.GetRequiredService<IUnitOfWork>();
            IReadOnlyList<FinancialStatement> statements = await repository.GetByLoanApplicationIdAsync(applicationId, CancellationToken.None);
            List<FinancialStatement> nonDraftStatements = statements.Where((FinancialStatement s) => s.Status != FinancialStatementStatus.Draft).ToList();
            if (nonDraftStatements.Any())
            {
                return ApiResponse.Fail($"Cannot delete all statements. {nonDraftStatements.Count} statement(s) have already been submitted for review.");
            }
            foreach (FinancialStatement statement in statements)
            {
                repository.Delete(statement);
            }
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
            _logger.LogInformation("Deleted {Count} financial statements for application {AppId}", statements.Count, applicationId);
            return ApiResponse.Ok();
        }
        catch (Exception ex)
        {
            Exception ex2 = ex;
            _logger.LogError(ex2, "Error deleting financial statements for application {AppId}", applicationId);
            return ApiResponse.Fail("Error: " + ex2.Message);
        }
    }

    // ── Scoring Configuration ────────────────────────────────────────────────

    public async Task<ApiResponse<List<ScoringParameterDto>>> GetAllScoringParametersAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<GetAllScoringParametersHandler>();
            var result = await handler.Handle(new GetAllScoringParametersQuery(), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<List<ScoringParameterDto>>.Ok(result.Data!)
                : ApiResponse<List<ScoringParameterDto>>.Fail(result.Error ?? "Failed to load scoring parameters");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading scoring parameters");
            return ApiResponse<List<ScoringParameterDto>>.Fail("Failed to load scoring parameters");
        }
    }

    public async Task<ApiResponse<int>> SeedDefaultScoringParametersAsync(Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<SeedDefaultParametersHandler>();
            var result = await handler.Handle(new SeedDefaultParametersCommand(userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<int>.Ok(result.Data)
                : ApiResponse<int>.Fail(result.Error ?? "Failed to seed parameters");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error seeding scoring parameters");
            return ApiResponse<int>.Fail("Failed to seed scoring parameters");
        }
    }

    public async Task<ApiResponse> RequestParameterChangeAsync(Guid parameterId, decimal newValue, string reason, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<RequestParameterChangeHandler>();
            var result = await handler.Handle(new RequestParameterChangeCommand(parameterId, newValue, reason, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to submit change request");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error requesting parameter change {ParameterId}", parameterId);
            return ApiResponse.Fail("Failed to submit change request");
        }
    }

    public async Task<ApiResponse> ApproveParameterChangeAsync(Guid parameterId, Guid userId, string? notes)
    {
        try
        {
            var handler = _sp.GetRequiredService<ApproveParameterChangeHandler>();
            var result = await handler.Handle(new ApproveParameterChangeCommand(parameterId, userId, notes), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to approve change");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error approving parameter change {ParameterId}", parameterId);
            return ApiResponse.Fail("Failed to approve change");
        }
    }

    public async Task<ApiResponse> RejectParameterChangeAsync(Guid parameterId, Guid userId, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<RejectParameterChangeHandler>();
            var result = await handler.Handle(new RejectParameterChangeCommand(parameterId, userId, reason), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to reject change");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rejecting parameter change {ParameterId}", parameterId);
            return ApiResponse.Fail("Failed to reject change");
        }
    }

    public async Task<ApiResponse> CancelParameterChangeAsync(Guid parameterId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CancelParameterChangeHandler>();
            var result = await handler.Handle(new CancelParameterChangeCommand(parameterId, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to cancel change");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error cancelling parameter change {ParameterId}", parameterId);
            return ApiResponse.Fail("Failed to cancel change request");
        }
    }

    public async Task<PerformanceReportData> GetPerformanceReportDataAsync(int periodDays)
    {
        try
        {
            var toDate = DateTime.UtcNow;
            var fromDate = toDate.AddDays(-periodDays);
            var prevFrom = fromDate.AddDays(-periodDays);
            var prevTo = fromDate;

            var report = await _reporting.GetPerformanceReportAsync(fromDate, toDate);
            var slaReport = await _reporting.GetSLAReportAsync(fromDate, toDate);
            var prevPerf = await _reporting.GetPerformanceMetricsAsync(prevFrom, prevTo);

            return new PerformanceReportData
            {
                AvgProcessingTimeDays = report.Overall.AverageProcessingTimeDays,
                PrevAvgProcessingTimeDays = prevPerf.AverageProcessingTimeDays,
                SlaComplianceRate = slaReport.OverallCompliance,
                PrevSlaComplianceRate = prevPerf.SLAComplianceRate,
                ApplicationsProcessed = report.Overall.TotalApplicationsThisMonth,
                PrevApplicationsProcessed = prevPerf.TotalApplicationsThisMonth,
                SlaBreaches = slaReport.Breached,
                StagePerformance = slaReport.ByStage.Select(s => new StagePerformanceData
                {
                    Name = s.Stage,
                    TargetHours = s.SLATargetHours,
                    ActualHours = s.AverageTimeHours
                }).ToList(),
                TopPerformers = report.ByUser.Select(u => new PerformerData
                {
                    Name = u.UserName,
                    Initials = GetInitials(u.UserName),
                    ProcessedCount = u.ApplicationsProcessed,
                    AvgHours = u.AverageProcessingTime,
                    SlaCompliance = (int)u.SLACompliance
                }).ToList(),
                TeamPerformance = report.ByStage.Select(s => new TeamPerformanceData
                {
                    Name = s.Stage,
                    TotalProcessed = s.Count,
                    AvgHours = s.AverageTime,
                    SlaCompliance = (int)s.SLACompliance,
                    TrendUp = s.SLACompliance >= 80
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching performance report data");
            return new PerformanceReportData();
        }
    }

    public async Task<CommitteeReportData> GetCommitteeReportDataAsync(int periodDays)
    {
        try
        {
            var toDate = DateTime.UtcNow;
            var fromDate = toDate.AddDays(-periodDays);

            var report = await _reporting.GetCommitteeReportAsync(fromDate, toDate);

            return new CommitteeReportData
            {
                TotalReviews = report.TotalReviews,
                Approved = report.Approved,
                Rejected = report.Rejected,
                ApprovalRate = report.ApprovalRate,
                AvgReviewDays = report.AverageReviewDays,
                ByCommitteeType = report.ByCommitteeType.Select(c => new CommitteeTypeData
                {
                    Name = c.CommitteeType,
                    Reviews = c.Reviews,
                    Approved = c.Approved,
                    Rejected = c.Rejected,
                    ApprovalRate = c.ApprovalRate,
                    AvgReviewDays = c.AverageReviewDays
                }).ToList(),
                MemberStats = report.MemberStats.Select(m => new CommitteeMemberData
                {
                    Name = m.UserName,
                    Initials = GetInitials(m.UserName),
                    VotesCast = m.VotesCast,
                    ApproveVotes = m.ApproveVotes,
                    RejectVotes = m.RejectVotes,
                    ParticipationRate = m.ParticipationRate
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching committee report data");
            return new CommitteeReportData();
        }
    }

    private static string GetInitials(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "??";
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2
            ? $"{parts[0][0]}{parts[^1][0]}".ToUpper()
            : name[..Math.Min(2, name.Length)].ToUpper();
    }

    // ==================== Bureau Report Detail ====================

    public async Task<(BureauReportInfo? Report, List<BureauAccountInfo> Accounts)> GetBureauReportDetailAsync(Guid reportId)
    {
        try
        {
            var handler = _sp.GetRequiredService<GetBureauReportByIdHandler>();
            var result = await handler.Handle(new GetBureauReportByIdQuery(reportId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
            {
                return (null, new List<BureauAccountInfo>());
            }

            var r = result.Data;
            var report = new BureauReportInfo
            {
                Id = r.Id,
                SubjectName = r.SubjectName,
                SubjectType = r.SubjectType,
                Provider = r.Provider,
                Status = r.Status,
                CreditScore = r.CreditScore,
                Rating = GetScoreGrade(r.CreditScore),
                IsScoreDerived = r.ScoreGrade == CRMS.Domain.Aggregates.CreditBureau.BureauReport.LegacyDerivedGrade,
                IsScoreUnavailable = r.ScoreGrade is CRMS.Domain.Aggregates.CreditBureau.BureauReport.ScoreUnavailableGrade
                    or CRMS.Domain.Aggregates.CreditBureau.BureauReport.NoBureauScoreGrade,
                HasNoBureauScore = r.ScoreGrade == CRMS.Domain.Aggregates.CreditBureau.BureauReport.NoBureauScoreGrade,
                Call = r.Call,
                TotalLoans = r.TotalAccounts,
                ActiveLoans = r.ActiveLoans,
                PerformingLoans = r.PerformingAccounts,
                ClosedLoans = r.ClosedAccounts,
                TotalExposure = r.TotalOutstandingBalance,
                HighestFacility = r.TotalCreditLimit,
                TotalOverdue = r.TotalOverdue,
                MaxDelinquencyDays = r.MaxDelinquencyDays,
                HasLegalIssues = r.HasLegalActions,
                ReportDate = r.CompletedAt ?? r.RequestedAt,
                FraudRiskScore = r.FraudRiskScore,
                FraudRecommendation = r.FraudRecommendation,
                PartyId = r.PartyId,
                PartyType = r.PartyType
            };

            var accounts = r.Accounts.Select(a => new BureauAccountInfo
            {
                Id = a.Id,
                AccountNumber = a.AccountNumber,
                CreditorName = a.CreditorName,
                AccountType = a.AccountType,
                Status = a.Status,
                DelinquencyLevel = a.DelinquencyLevel,
                CreditLimit = a.CreditLimit,
                Balance = a.Balance,
                DateOpened = a.DateOpened,
                LastPaymentDate = a.LastPaymentDate
            }).ToList();

            return (report, accounts);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching bureau report detail {Id}", reportId);
            return (null, new List<BureauAccountInfo>());
        }
    }

    // ==================== Notification Templates ====================

    public async Task<List<NotificationTemplateInfo>> GetNotificationTemplatesAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Notification.Queries.GetAllNotificationTemplatesHandler>();
            var result = await handler.Handle(new Application.Notification.Queries.GetAllNotificationTemplatesQuery(true), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return new List<NotificationTemplateInfo>();

            return result.Data.Select(t => new NotificationTemplateInfo
            {
                Id = t.Id,
                Code = t.Code,
                Name = t.Name,
                Description = t.Description,
                Type = t.Type,
                Channel = t.Channel,
                Language = t.Language,
                Subject = t.Subject,
                BodyTemplate = t.BodyTemplate,
                BodyHtmlTemplate = t.BodyHtmlTemplate,
                IsActive = t.IsActive,
                Version = t.Version
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching notification templates");
            return new List<NotificationTemplateInfo>();
        }
    }

    public async Task<ApiResponse> CreateNotificationTemplateAsync(CreateTemplateRequest request, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Notification.Commands.CreateNotificationTemplateHandler>();
            var result = await handler.Handle(new Application.Notification.Commands.CreateNotificationTemplateCommand(
                request.Code,
                request.Name,
                request.Description ?? "",
                request.Type,
                request.Channel,
                request.BodyTemplate,
                userId,
                request.Subject,
                request.BodyHtmlTemplate,
                null,
                "en"
            ), CancellationToken.None);

            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to create template");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating notification template");
            return ApiResponse.Fail("An error occurred while creating the template");
        }
    }

    public async Task<ApiResponse> UpdateNotificationTemplateAsync(Guid id, UpdateTemplateRequest request, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Notification.Commands.UpdateNotificationTemplateHandler>();
            var result = await handler.Handle(new Application.Notification.Commands.UpdateNotificationTemplateCommand(
                id,
                request.Name,
                request.Description ?? "",
                request.BodyTemplate,
                userId,
                request.Subject,
                request.BodyHtmlTemplate,
                null
            ), CancellationToken.None);

            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to update template");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating notification template {Id}", id);
            return ApiResponse.Fail("An error occurred while updating the template");
        }
    }

    public async Task<ApiResponse> ToggleNotificationTemplateAsync(Guid id, bool activate)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Notification.Commands.ToggleNotificationTemplateHandler>();
            var result = await handler.Handle(new Application.Notification.Commands.ToggleNotificationTemplateCommand(id, activate), CancellationToken.None);

            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to toggle template status");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling notification template {Id}", id);
            return ApiResponse.Fail("An error occurred while updating template status");
        }
    }

    // -------------------------------------------------------------------------
    // Disbursement Checklist — OfferAcceptance stage
    // -------------------------------------------------------------------------

    public async Task<ApiResponse<DisbursementChecklistModel>> GetDisbursementChecklistAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.OfferAcceptance.Queries.GetDisbursementChecklistHandler>();
            var result = await handler.Handle(
                new Application.OfferAcceptance.Queries.GetDisbursementChecklistQuery(applicationId),
                CancellationToken.None);

            if (!result.IsSuccess || result.Data == null)
                return ApiResponse<DisbursementChecklistModel>.Fail(result.Error ?? "Failed to load checklist");

            var dto = result.Data;

            // Build a name lookup for any waiver proposers — avoids N+1 calls
            var waiverProposerIds = dto.Items
                .Where(i => i.WaiverProposedByUserId.HasValue)
                .Select(i => i.WaiverProposedByUserId!.Value)
                .Distinct()
                .ToHashSet();
            var userNameLookup = new Dictionary<Guid, string>();
            if (waiverProposerIds.Count > 0)
            {
                var users = await GetUsersAsync();
                userNameLookup = users
                    .Where(u => waiverProposerIds.Contains(u.Id))
                    .ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim());
            }

            return ApiResponse<DisbursementChecklistModel>.Ok(new DisbursementChecklistModel
            {
                LoanApplicationId = dto.LoanApplicationId,
                AllPrecedentResolved = dto.AllPrecedentResolved,
                Items = dto.Items.Select(i => new ChecklistItemModel
                {
                    Id = i.Id,
                    TemplateItemId = i.TemplateItemId,
                    ItemName = i.ItemName,
                    Description = i.Description,
                    IsMandatory = i.IsMandatory,
                    ConditionType = i.ConditionType,
                    SubsequentDueDays = i.SubsequentDueDays,
                    RequiresDocumentUpload = i.RequiresDocumentUpload,
                    RequiresLegalRatification = i.RequiresLegalRatification,
                    CanBeWaived = i.CanBeWaived,
                    SortOrder = i.SortOrder,
                    Status = i.Status,
                    IsResolved = i.IsResolved,
                    BlocksDisbursement = i.BlocksDisbursement,
                    SatisfiedByUserId = i.SatisfiedByUserId,
                    SatisfiedAt = i.SatisfiedAt,
                    EvidenceDocumentId = i.EvidenceDocumentId,
                    SatisfactionNotes = i.SatisfactionNotes,
                    LegalRatifiedByUserId = i.LegalRatifiedByUserId,
                    LegalRatifiedAt = i.LegalRatifiedAt,
                    LegalReturnReason = i.LegalReturnReason,
                    WaiverProposedByUserId = i.WaiverProposedByUserId,
                    WaiverProposedByUserName = i.WaiverProposedByUserId.HasValue && userNameLookup.TryGetValue(i.WaiverProposedByUserId.Value, out var pName) ? pName : null,
                    WaiverProposedAt = i.WaiverProposedAt,
                    WaiverReason = i.WaiverReason,
                    WaiverRatifiedByUserId = i.WaiverRatifiedByUserId,
                    WaiverRatifiedAt = i.WaiverRatifiedAt,
                    WaiverRejectionReason = i.WaiverRejectionReason,
                    DueDate = i.DueDate,
                    OriginalDueDate = i.OriginalDueDate,
                    ExtensionReason = i.ExtensionReason
                }).ToList()
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading disbursement checklist for application {Id}", applicationId);
            return ApiResponse<DisbursementChecklistModel>.Fail("Failed to load disbursement checklist");
        }
    }

    public async Task<ApiResponse> SatisfyChecklistItemAsync(
        Guid applicationId, Guid itemId, Guid userId, string userRole, Guid? evidenceDocumentId, string? notes = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.OfferAcceptance.Commands.SatisfyChecklistItemHandler>();
            var result = await handler.Handle(
                new Application.OfferAcceptance.Commands.SatisfyChecklistItemCommand(
                    applicationId, itemId, userId, userRole, evidenceDocumentId, notes),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error satisfying checklist item {ItemId}", itemId);
            return ApiResponse.Fail("Failed to satisfy checklist item");
        }
    }

    public async Task<ApiResponse> SubmitForLegalReviewAsync(
        Guid applicationId, Guid itemId, Guid userId, string userRole, Guid evidenceDocumentId, string? notes = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.OfferAcceptance.Commands.SubmitForLegalReviewHandler>();
            var result = await handler.Handle(
                new Application.OfferAcceptance.Commands.SubmitForLegalReviewCommand(
                    applicationId, itemId, userId, userRole, evidenceDocumentId, notes),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error submitting checklist item {ItemId} for legal review", itemId);
            return ApiResponse.Fail("Failed to submit for legal review");
        }
    }

    public async Task<ApiResponse> RatifyLegalItemAsync(
        Guid applicationId, Guid itemId, Guid legalOfficerUserId, bool isApproved, string? rejectionReason)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.OfferAcceptance.Commands.RatifyLegalItemHandler>();
            var result = await handler.Handle(
                new Application.OfferAcceptance.Commands.RatifyLegalItemCommand(
                    applicationId, itemId, legalOfficerUserId, isApproved, rejectionReason),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ratifying legal item {ItemId}", itemId);
            return ApiResponse.Fail("Failed to ratify legal item");
        }
    }

    public async Task<ApiResponse> ProposeWaiverAsync(
        Guid applicationId, Guid itemId, Guid userId, string userRole, string waiverReason)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.OfferAcceptance.Commands.ProposeWaiverHandler>();
            var result = await handler.Handle(
                new Application.OfferAcceptance.Commands.ProposeWaiverCommand(
                    applicationId, itemId, userId, userRole, waiverReason),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error proposing waiver for checklist item {ItemId}", itemId);
            return ApiResponse.Fail("Failed to propose waiver");
        }
    }

    public async Task<ApiResponse> RatifyWaiverAsync(
        Guid applicationId, Guid itemId, Guid riskManagerUserId, bool isApproved, string? rejectionReason)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.OfferAcceptance.Commands.RatifyWaiverHandler>();
            var result = await handler.Handle(
                new Application.OfferAcceptance.Commands.RatifyWaiverCommand(
                    applicationId, itemId, riskManagerUserId, isApproved, rejectionReason),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ratifying waiver for checklist item {ItemId}", itemId);
            return ApiResponse.Fail("Failed to ratify waiver");
        }
    }

    public async Task<ApiResponse> RequestCsExtensionAsync(
        Guid applicationId, Guid itemId, Guid userId, string userRole, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.OfferAcceptance.Commands.RequestCsExtensionHandler>();
            var result = await handler.Handle(
                new Application.OfferAcceptance.Commands.RequestCsExtensionCommand(
                    applicationId, itemId, userId, userRole, reason),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error requesting extension for checklist item {ItemId}", itemId);
            return ApiResponse.Fail("Failed to request extension");
        }
    }

    public async Task<ApiResponse> RatifyExtensionAsync(
        Guid applicationId, Guid itemId, Guid riskManagerUserId, bool isApproved, int additionalDays)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.OfferAcceptance.Commands.RatifyExtensionHandler>();
            var result = await handler.Handle(
                new Application.OfferAcceptance.Commands.RatifyExtensionCommand(
                    applicationId, itemId, riskManagerUserId, isApproved, additionalDays),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ratifying extension for checklist item {ItemId}", itemId);
            return ApiResponse.Fail("Failed to ratify extension");
        }
    }

    // ========== Product Checklist Templates ==========

    public async Task<List<ChecklistTemplateItemModel>> GetChecklistTemplateItemsAsync(Guid productId)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.ProductCatalog.Queries.GetLoanProductByIdHandler>();
            var result = await handler.Handle(new Application.ProductCatalog.Queries.GetLoanProductByIdQuery(productId), CancellationToken.None);
            if (!result.IsSuccess || result.Data == null)
                return [];
            return result.Data.DisbursementChecklist.Select(c => new ChecklistTemplateItemModel
            {
                Id = c.Id,
                LoanProductId = c.LoanProductId,
                ItemName = c.ItemName,
                Description = c.Description,
                IsMandatory = c.IsMandatory,
                ConditionType = c.ConditionType,
                SubsequentDueDays = c.SubsequentDueDays,
                RequiresDocumentUpload = c.RequiresDocumentUpload,
                RequiresLegalRatification = c.RequiresLegalRatification,
                CanBeWaived = c.CanBeWaived,
                LinkedDocumentCategory = c.LinkedDocumentCategory,
                SortOrder = c.SortOrder,
                IsActive = c.IsActive
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading checklist templates for product {ProductId}", productId);
            return [];
        }
    }

    public async Task<ApiResponse> AddChecklistTemplateItemAsync(Guid productId, string userRole, ChecklistTemplateItemModel model)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.ProductCatalog.Commands.AddChecklistTemplateItemHandler>();
            var result = await handler.Handle(new Application.ProductCatalog.Commands.AddChecklistTemplateItemCommand(
                productId, userRole, model.ItemName, model.Description, model.IsMandatory,
                model.ConditionType, model.SubsequentDueDays, model.RequiresDocumentUpload,
                model.RequiresLegalRatification, model.CanBeWaived, model.SortOrder,
                model.LinkedDocumentCategory),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding checklist template item to product {ProductId}", productId);
            return ApiResponse.Fail("Failed to add checklist item");
        }
    }

    public async Task<ApiResponse> UpdateChecklistTemplateItemAsync(Guid productId, string userRole, ChecklistTemplateItemModel model)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.ProductCatalog.Commands.UpdateChecklistTemplateItemHandler>();
            var result = await handler.Handle(new Application.ProductCatalog.Commands.UpdateChecklistTemplateItemCommand(
                productId, model.Id, userRole, model.ItemName, model.Description, model.IsMandatory,
                model.ConditionType, model.SubsequentDueDays, model.RequiresDocumentUpload,
                model.RequiresLegalRatification, model.CanBeWaived, model.SortOrder,
                model.LinkedDocumentCategory),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating checklist template item {ItemId}", model.Id);
            return ApiResponse.Fail("Failed to update checklist item");
        }
    }

    public async Task<ApiResponse> RemoveChecklistTemplateItemAsync(Guid productId, Guid itemId, string userRole)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.ProductCatalog.Commands.RemoveChecklistTemplateItemHandler>();
            var result = await handler.Handle(
                new Application.ProductCatalog.Commands.RemoveChecklistTemplateItemCommand(productId, itemId, userRole),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing checklist template item {ItemId}", itemId);
            return ApiResponse.Fail("Failed to remove checklist item");
        }
    }

    // ─── Financial Statement Verification ────────────────────────────────────────

    public async Task<ApiResponse> VerifyFinancialStatementAsync(Guid statementId, Guid userId, string? notes)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.FinancialAnalysis.Commands.VerifyFinancialStatementHandler>();
            var result = await handler.Handle(
                new Application.FinancialAnalysis.Commands.VerifyFinancialStatementCommand(statementId, userId, notes),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error verifying financial statement {Id}", statementId);
            return ApiResponse.Fail("Failed to verify financial statement");
        }
    }

    public async Task<ApiResponse> RejectFinancialStatementAsync(Guid statementId, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.FinancialAnalysis.Commands.RejectFinancialStatementHandler>();
            var result = await handler.Handle(
                new Application.FinancialAnalysis.Commands.RejectFinancialStatementCommand(statementId, reason),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rejecting financial statement {Id}", statementId);
            return ApiResponse.Fail("Failed to reject financial statement");
        }
    }

    // ─── Approval Gate ────────────────────────────────────────────────────────────

    public async Task<ApprovalGateResultModel?> CheckApprovalGateAsync(Guid applicationId, string stage)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Workflow.Queries.CheckApprovalGateHandler>();
            var result = await handler.Handle(
                new Application.Workflow.Queries.CheckApprovalGateQuery(applicationId, stage),
                CancellationToken.None);
            if (!result.IsSuccess || result.Data == null) return null;

            return new ApprovalGateResultModel
            {
                IsStrict = result.Data.IsStrict,
                RejectedItems = result.Data.RejectedItems.Select(x => new GateItemModel
                {
                    ItemId = x.ItemId,
                    ItemType = x.ItemType,
                    ItemLabel = x.ItemLabel,
                    State = x.State,
                    RejectionReason = x.RejectionReason
                }).ToList(),
                PendingItems = result.Data.PendingItems.Select(x => new GateItemModel
                {
                    ItemId = x.ItemId,
                    ItemType = x.ItemType,
                    ItemLabel = x.ItemLabel,
                    State = x.State,
                    RejectionReason = x.RejectionReason
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking approval gate for application {Id}", applicationId);
            return null;
        }
    }

    public async Task<ApiResponse> SaveApprovalOverrideAsync(Guid applicationId, string stage, Guid actorId, string actorName, string noteText)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Workflow.Commands.SaveApprovalOverrideHandler>();
            var result = await handler.Handle(
                new Application.Workflow.Commands.SaveApprovalOverrideCommand(applicationId, stage, actorId, actorName, noteText),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving approval override for application {Id}", applicationId);
            return ApiResponse.Fail("Failed to save approval override note");
        }
    }

    public async Task<List<ApprovalOverrideInfo>> GetApprovalOverridesAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.Workflow.Commands.GetApprovalOverridesHandler>();
            var result = await handler.Handle(
                new Application.Workflow.Commands.GetApprovalOverridesQuery(applicationId),
                CancellationToken.None);
            if (!result.IsSuccess || result.Data == null) return [];

            return result.Data.Select(r => new ApprovalOverrideInfo
            {
                Id = r.Id,
                Stage = r.Stage,
                ActorName = r.ActorName,
                NoteText = r.NoteText,
                IsResolved = r.IsResolved,
                ResolvedAt = r.ResolvedAt,
                ResolvedByName = r.ResolvedByName,
                CreatedAt = r.CreatedAt
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading approval overrides for application {Id}", applicationId);
            return [];
        }
    }

    // ── Security Perfection Documents ────────────────────────────────────────

    public async Task<List<SecurityPerfectionDocumentInfo>> GetSecurityPerfectionDocumentsAsync(Guid applicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.SecurityPerfection.GetSecurityPerfectionDocumentsHandler>();
            var docs = await handler.Handle(
                new Application.SecurityPerfection.GetSecurityPerfectionDocumentsQuery(applicationId),
                CancellationToken.None);

            var allUsers = await GetUsersAsync();
            var userLookup = allUsers.ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim());

            return docs.Select(d => new SecurityPerfectionDocumentInfo
            {
                Id = d.Id,
                Category = d.Category,
                CollateralId = d.CollateralId,
                CollateralDescription = d.CollateralDescription,
                DocumentType = d.DocumentType,
                Description = d.Description,
                FileName = d.FileName,
                StoragePath = d.StoragePath,
                FileSizeBytes = d.FileSizeBytes,
                UploadedAt = d.UploadedAt,
                UploadedByName = userLookup.TryGetValue(d.UploadedByUserId, out var name) ? name : "Unknown"
            }).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading security perfection documents for application {Id}", applicationId);
            return [];
        }
    }

    public async Task<ApiResponse<SecurityPerfectionDocumentInfo>> UploadLoanLevelSecurityDocumentAsync(
        Guid applicationId, string documentType, string description,
        string fileName, Stream fileContent, long fileSize, string contentType, Guid userId)
    {
        try
        {
            var fileStorage = _sp.GetRequiredService<IFileStorageService>();
            string container = $"applications/{applicationId}/security-perfection";
            string storagePath = await fileStorage.UploadAsync(container, fileName, fileContent, contentType);

            var handler = _sp.GetRequiredService<Application.SecurityPerfection.UploadLoanLevelSecurityDocumentHandler>();
            var result = await handler.Handle(new Application.SecurityPerfection.UploadLoanLevelSecurityDocumentCommand(
                applicationId, documentType, description, fileName, storagePath, fileSize, contentType, userId),
                CancellationToken.None);

            if (!result.IsSuccess || result.Data == null)
                return ApiResponse<SecurityPerfectionDocumentInfo>.Fail(result.Error ?? "Upload failed");

            return ApiResponse<SecurityPerfectionDocumentInfo>.Ok(new SecurityPerfectionDocumentInfo
            {
                Id = result.Data.Id,
                Category = result.Data.Category,
                DocumentType = result.Data.DocumentType,
                Description = result.Data.Description,
                FileName = result.Data.FileName,
                StoragePath = result.Data.StoragePath,
                FileSizeBytes = result.Data.FileSizeBytes,
                UploadedAt = result.Data.UploadedAt,
                UploadedByName = "Unknown"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading loan-level security document for application {Id}", applicationId);
            return ApiResponse<SecurityPerfectionDocumentInfo>.Fail("Upload failed");
        }
    }

    public async Task<ApiResponse<SecurityPerfectionDocumentInfo>> UploadCollateralSecurityDocumentAsync(
        Guid applicationId, Guid collateralId, string collateralDescription,
        string documentType, string description,
        string fileName, Stream fileContent, long fileSize, string contentType, Guid userId)
    {
        try
        {
            var fileStorage = _sp.GetRequiredService<IFileStorageService>();
            string container = $"applications/{applicationId}/security-perfection";
            string storagePath = await fileStorage.UploadAsync(container, fileName, fileContent, contentType);

            var handler = _sp.GetRequiredService<Application.SecurityPerfection.UploadCollateralSecurityDocumentHandler>();
            var result = await handler.Handle(new Application.SecurityPerfection.UploadCollateralSecurityDocumentCommand(
                applicationId, collateralId, collateralDescription,
                documentType, description, fileName, storagePath, fileSize, contentType, userId),
                CancellationToken.None);

            if (!result.IsSuccess || result.Data == null)
                return ApiResponse<SecurityPerfectionDocumentInfo>.Fail(result.Error ?? "Upload failed");

            return ApiResponse<SecurityPerfectionDocumentInfo>.Ok(new SecurityPerfectionDocumentInfo
            {
                Id = result.Data.Id,
                Category = result.Data.Category,
                CollateralId = result.Data.CollateralId,
                CollateralDescription = result.Data.CollateralDescription,
                DocumentType = result.Data.DocumentType,
                Description = result.Data.Description,
                FileName = result.Data.FileName,
                StoragePath = result.Data.StoragePath,
                FileSizeBytes = result.Data.FileSizeBytes,
                UploadedAt = result.Data.UploadedAt,
                UploadedByName = "Unknown"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading collateral security document for application {Id}", applicationId);
            return ApiResponse<SecurityPerfectionDocumentInfo>.Fail("Upload failed");
        }
    }

    public async Task<ApiResponse> DeleteSecurityPerfectionDocumentAsync(Guid documentId)
    {
        try
        {
            var handler = _sp.GetRequiredService<Application.SecurityPerfection.DeleteSecurityPerfectionDocumentHandler>();
            var result = await handler.Handle(
                new Application.SecurityPerfection.DeleteSecurityPerfectionDocumentCommand(documentId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Delete failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting security perfection document {Id}", documentId);
            return ApiResponse.Fail("Delete failed");
        }
    }

    public async Task<byte[]?> DownloadSecurityPerfectionDocumentAsync(string storagePath)
    {
        try
        {
            var fileStorage = _sp.GetRequiredService<IFileStorageService>();
            return await fileStorage.DownloadAsync(storagePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading security perfection document {Path}", storagePath);
            return null;
        }
    }

    // ── NAMP Queue & Applications ─────────────────────────────────────────

    public async Task<List<CRMS.Application.Namp.DTOs.NampStagingRecordSummaryDto>> GetNampStagingQueueAsync(Guid? branchId = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampStagingQueueHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampStagingQueueQuery(branchId), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP staging queue");
            return [];
        }
    }

    public async Task<List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>> GetAllNampApplicationsAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetAllNampApplicationsHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetAllNampApplicationsQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading all NAMP applications");
            return [];
        }
    }

    public async Task<List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>> GetNampApplicationsByStatusAsync(string status, Guid? branchId = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampApplicationsByStatusHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampApplicationsByStatusQuery(status, branchId), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP applications by status {Status}", status);
            return [];
        }
    }

    public async Task<List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>> GetNampApplicationsByStatusAndTierAsync(string status, string tier, Guid? branchId = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampApplicationsByStatusAndTierHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampApplicationsByStatusAndTierQuery(status, tier, branchId), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP applications by status {Status} tier {Tier}", status, tier);
            return [];
        }
    }

    /// <summary>
    /// The branch ids a user may see, from their assigned location.
    /// <para>
    /// A branch resolves to itself; a zone or region resolves to the branches beneath it, so a zonal
    /// officer sees every branch in their zone. An empty list means no restriction, which is what
    /// head-office staff get — including anyone with no location assigned, per the bank's rule.
    /// </para>
    /// </summary>
    public async Task<List<Guid>> GetVisibleBranchIdsAsync(Guid? locationId, bool isHeadOffice)
    {
        if (isHeadOffice || locationId is null)
            return [];

        try
        {
            var locations = _sp.GetRequiredService<CRMS.Domain.Interfaces.ILocationRepository>();
            var descendants = await locations.GetDescendantBranchIdsAsync(locationId.Value);

            // A branch has no descendant branches, so it resolves to itself. Returning an empty list
            // there would silently mean "every branch" — the opposite of the intent.
            return descendants.Count > 0 ? descendants.ToList() : [locationId.Value];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resolving visible branches for location {LocationId}", locationId);

            // Fall back to the user's own location rather than to no restriction: a failure here must
            // not widen what someone can see.
            return [locationId.Value];
        }
    }

    /// <summary>
    /// Applications at the given statuses, scoped by tier and branch. A null tier means every tier
    /// (head office); an empty branch list means every branch.
    /// </summary>
    public async Task<List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>> GetNampApplicationsScopedAsync(
        IEnumerable<string> statuses, string? tier, IReadOnlyList<Guid>? branchIds)
    {
        var results = new List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>();
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampApplicationsScopedHandler>();
            foreach (var status in statuses)
            {
                var result = await handler.Handle(
                    new CRMS.Application.Namp.Queries.GetNampApplicationsScopedQuery(status, tier, branchIds),
                    CancellationToken.None);
                if (result.IsSuccess && result.Data is not null)
                    results.AddRange(result.Data);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading scoped NAMP applications");
        }
        return results.OrderByDescending(a => a.CreatedAt).ToList();
    }

    public async Task<List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>> GetNampApplicationsByStatusesAsync(IEnumerable<string> statuses, Guid? branchId = null)
    {
        var results = new List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>();
        foreach (var s in statuses)
            results.AddRange(await GetNampApplicationsByStatusAsync(s, branchId));
        return results.OrderByDescending(a => a.CreatedAt).ToList();
    }

    public async Task<List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>> GetNampApplicationsByCommitteeMembershipAsync(Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampApplicationsByCommitteeMembershipHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampApplicationsByCommitteeMembershipQuery(userId), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP applications by committee membership for user {UserId}", userId);
            return [];
        }
    }

    public async Task<List<CRMS.Application.Namp.DTOs.NampApplicationSummaryDto>> GetMyNampApplicationsAsync(Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampApplicationsByParticipationHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampApplicationsByParticipationQuery(userId), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP applications by participation for user {UserId}", userId);
            return [];
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampCommitteeReviewDto>> CastNampCommitteeVoteAsync(
        Guid committeeReviewId, Guid userId, string vote, string? comment)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.CastNampCommitteeVoteHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.CastNampCommitteeVoteCommand(committeeReviewId, userId, vote, comment),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampCommitteeReviewDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampCommitteeReviewDto>.Fail(result.Error ?? "Failed to cast vote");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error casting NAMP committee vote for review {ReviewId}", committeeReviewId);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampCommitteeReviewDto>.Fail("An error occurred casting the vote");
        }
    }

    /// <summary>Every committee round for an application, newest first — the live one and any
    /// superseded by a return for rework.</summary>
    public async Task<List<CRMS.Application.Namp.DTOs.NampCommitteeReviewDto>> GetNampCommitteeRoundsAsync(
        string applicationNumber, Guid? currentReviewId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampCommitteeRoundsHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Queries.GetNampCommitteeRoundsQuery(applicationNumber, currentReviewId),
                CancellationToken.None);
            return result.IsSuccess ? result.Data! : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP committee rounds for {ApplicationNumber}", applicationNumber);
            return [];
        }
    }

    public async Task<CRMS.Application.Namp.DTOs.NampCommitteeReviewDto?> GetNampCommitteeReviewAsync(Guid committeeReviewId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampCommitteeReviewHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampCommitteeReviewQuery(committeeReviewId), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP committee review {ReviewId}", committeeReviewId);
            return null;
        }
    }

    public async Task<CRMS.Application.Namp.DTOs.NampApplicationDto?> GetNampApplicationByIdAsync(Guid id)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampApplicationByIdHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampApplicationByIdQuery(id), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP application {Id}", id);
            return null;
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> RecallNampApplicationAsync(Guid stagingId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.RecallNampApplicationHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.RecallNampApplicationCommand(stagingId, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Recall failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recalling NAMP staging record {Id}", stagingId);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to recall application: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> SubmitNampApplicationAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.SubmitNampApplicationHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.SubmitNampApplicationCommand(id, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Submit failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error submitting NAMP application {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to submit application: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> SubmitNampFinancialAppraisalAsync(Guid id, Guid userId, bool isApproved, string? note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.SubmitNampFinancialAppraisalHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.SubmitNampFinancialAppraisalCommand(id, userId, isApproved, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Financial appraisal failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error submitting NAMP financial appraisal {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to submit financial appraisal: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> ReturnNampFinancialAppraisalAsync(Guid id, Guid userId, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ReturnNampFinancialAppraisalHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.ReturnNampFinancialAppraisalCommand(id, userId, reason), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Return failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error returning NAMP financial appraisal {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to return application: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> ApproveNampRiskReviewAsync(Guid id, Guid userId, string? note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ApproveNampRiskReviewHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.ApproveNampRiskReviewCommand(id, userId, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Risk review approval failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error approving NAMP risk review {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to approve risk review: {ex.Message}");
        }
    }

    /// <summary>
    /// Returns a circulating committee case for rework. <paramref name="target"/> is the enum name —
    /// "LoanOfficer", "CreditOfficer" or "RiskOfficer" — parsed here rather than bound in the page,
    /// so an unrecognised value is refused instead of silently defaulting to the first member.
    /// </summary>
    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> ReturnNampFromCommitteeAsync(
        Guid id, Guid userId, string target, string reason)
    {
        try
        {
            if (!Enum.TryParse<CRMS.Domain.Enums.NampCommitteeReturnTarget>(target, ignoreCase: true, out var parsed))
                return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Unknown return target '{target}'.");

            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ReturnNampFromCommitteeHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.ReturnNampFromCommitteeCommand(id, userId, parsed, reason),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Return failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error returning NAMP application {Id} from committee", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail("An error occurred while returning the application.");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> ReturnNampRiskReviewAsync(Guid id, Guid userId, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ReturnNampRiskReviewHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.ReturnNampRiskReviewCommand(id, userId, reason), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Return failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error returning NAMP risk review {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to return risk review: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> DeclineNampRiskReviewAsync(Guid id, Guid userId, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.DeclineNampRiskReviewHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.DeclineNampRiskReviewCommand(id, userId, reason), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Decline failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error declining NAMP risk review {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to decline risk review: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> CirculateNampToCommitteeAsync(
        Guid id, Guid userId,
        List<CRMS.Application.Namp.Commands.NampCommitteeMemberInput> members,
        int requiredVotes, int minApprovalVotes, int deadlineHours)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.CirculateNampToCommitteeHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.CirculateNampToCommitteeCommand(id, userId, members, requiredVotes, minApprovalVotes, deadlineHours),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Committee circulation failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error circulating NAMP application {Id} to committee", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to circulate to committee: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> RatifyNampDecisionAsync(Guid id, Guid userId, string? note = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.RatifyNampDecisionHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.RatifyNampDecisionCommand(
                id, userId, _bankSettings.BankName, _bankSettings.BranchName, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Ratification failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ratifying NAMP decision {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to ratify decision: {ex.Message}");
        }
    }

    public async Task<ApiResponse<byte[]>> GenerateNampLoanPackAsync(Guid id, Guid userId, string userName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.GenerateNampLoanPackHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.GenerateNampLoanPackCommand(
                id, userId, userName, _bankSettings.BankName, _bankSettings.BranchName), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<byte[]>.Ok(result.Data!)
                : ApiResponse<byte[]>.Fail(result.Error ?? "Loan pack generation failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating NAMP loan pack {Id}", id);
            return ApiResponse<byte[]>.Fail($"Failed to generate loan pack: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> DeclineNampRatificationAsync(Guid id, Guid userId, string? note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.DeclineNampRatificationHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.DeclineNampRatificationCommand(id, userId, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Ratification decline failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error declining NAMP ratification {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to decline ratification: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> RecordNampOfferAcceptanceAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.RecordNampOfferAcceptanceHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.RecordNampOfferAcceptanceCommand(id, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to record offer acceptance");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording NAMP offer acceptance {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to record offer acceptance: {ex.Message}");
        }
    }

    /// <summary>Queues the offer documents to the applicant's email; returns the address they go to.</summary>
    public async Task<ApiResponse<string>> EmailNampOfferDocumentsAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.EmailNampOfferDocumentsHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.EmailNampOfferDocumentsCommand(id, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<string>.Ok(result.Data!)
                : ApiResponse<string>.Fail(result.Error ?? "Failed to email the offer documents");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error emailing NAMP offer documents {Id}", id);
            return ApiResponse<string>.Fail($"Failed to email the offer documents: {ex.Message}");
        }
    }

    public async Task<List<CRMS.Application.Namp.Commands.NampOfferDocumentEmailDto>> GetNampOfferDocumentEmailsAsync(string applicationNumber)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.GetNampOfferDocumentEmailsHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.GetNampOfferDocumentEmailsQuery(applicationNumber), CancellationToken.None);
            return result.IsSuccess ? result.Data!.ToList() : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP offer document emails {Number}", applicationNumber);
            return [];
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> LapseNampOfferAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.LapseNampOfferHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.LapseNampOfferCommand(id, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to lapse offer");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error lapsing NAMP offer {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to lapse offer: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> BeginNampPreDeploymentVerificationAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.BeginNampPreDeploymentVerificationHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.BeginNampPreDeploymentVerificationCommand(id, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to begin pre-deployment verification");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error beginning NAMP pre-deployment verification {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to begin pre-deployment verification: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> GrantNampLegalClearanceAsync(Guid id, Guid userId, string? note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.GrantNampLegalClearanceHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.GrantNampLegalClearanceCommand(id, userId, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to grant legal clearance");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error granting NAMP legal clearance {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to grant legal clearance: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> ReturnFromNampLegalAsync(Guid id, Guid userId, string note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ReturnFromNampLegalHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.ReturnFromNampLegalCommand(id, userId, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to return from legal");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error returning NAMP application from legal {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to return from legal: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> ResubmitToNampLegalAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ResubmitToNampLegalHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.ResubmitToNampLegalCommand(id, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to resubmit to legal");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resubmitting NAMP application to legal {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to resubmit to legal: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> DeclineNampLegalAsync(Guid id, Guid userId, string note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.DeclineNampLegalHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.DeclineNampLegalCommand(id, userId, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to decline legal");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error declining NAMP application at legal {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to decline legal: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> ConfirmNampChecklistItemAsync(
        Guid nampApplicationId, Guid checklistItemId, Guid userId, bool? isConfirmed, string? notes)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ConfirmNampChecklistItemHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.ConfirmNampChecklistItemCommand(
                nampApplicationId, checklistItemId, userId, isConfirmed, notes), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to save checklist item");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error confirming NAMP checklist item {ItemId}", checklistItemId);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(ex.Message);
        }
    }

    public async Task<List<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>> GetNampChecklistTemplatesAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampPreDeploymentChecklistTemplatesHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampPreDeploymentChecklistTemplatesQuery(), CancellationToken.None);
            return result.IsSuccess ? result.Data! : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching NAMP checklist templates");
            return [];
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>> AddNampChecklistTemplateItemAsync(
        string title, string? description, bool requiresDocumentUpload, string? documentCategory, bool isMandatory, int sortOrder)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.AddNampChecklistTemplateItemHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.AddNampChecklistTemplateItemCommand(
                title, description, requiresDocumentUpload, documentCategory, isMandatory, sortOrder), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>.Fail(result.Error ?? "Failed to add template item");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding NAMP checklist template item");
            return ApiResponse<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>> UpdateNampChecklistTemplateItemAsync(
        Guid id, string title, string? description, bool requiresDocumentUpload, string? documentCategory, bool isMandatory, int sortOrder, bool isActive)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.UpdateNampChecklistTemplateItemHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.UpdateNampChecklistTemplateItemCommand(
                id, title, description, requiresDocumentUpload, documentCategory, isMandatory, sortOrder, isActive), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>.Fail(result.Error ?? "Failed to update template item");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating NAMP checklist template item {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampPreDeploymentChecklistTemplateDto>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> CompleteNampPreDeploymentVerificationAsync(Guid id, Guid userId, string? note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.CompleteNampPreDeploymentVerificationHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.CompleteNampPreDeploymentVerificationCommand(id, userId, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to complete pre-deployment verification");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error completing NAMP pre-deployment verification {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to complete pre-deployment verification: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> ConfirmNampDeploymentAsync(Guid id, Guid userId, bool gpsActivated, string? note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ConfirmNampDeploymentHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.ConfirmNampDeploymentCommand(id, userId, gpsActivated, note), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to confirm deployment");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error confirming NAMP deployment {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to confirm deployment: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> MarkNampClosedAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.MarkNampClosedHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.MarkNampClosedCommand(id, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to mark application as closed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking NAMP application {Id} as closed", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to mark as closed: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampLoanAccountDto>> GetNampLoanAccountAsync(Guid id)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampLoanAccountHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampLoanAccountQuery(id), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampLoanAccountDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampLoanAccountDto>.Fail(result.Error ?? "Failed to load loan account");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP loan account for {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampLoanAccountDto>.Fail($"Failed to load loan account: {ex.Message}");
        }
    }

    // ── Corporate Loan Account ────────────────────────────────────────────

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampLoanAccountDto>> GetCorporateLoanAccountAsync(Guid id)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.LoanApplication.Commands.GetCorporateLoanAccountHandler>();
            var result = await handler.Handle(new CRMS.Application.LoanApplication.Commands.GetCorporateLoanAccountQuery(id), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampLoanAccountDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampLoanAccountDto>.Fail(result.Error ?? "Failed to load loan account");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading corporate loan account for {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampLoanAccountDto>.Fail($"Failed to load loan account: {ex.Message}");
        }
    }

    public async Task<ApiResponse> MarkCorporateClosedAsync(Guid id, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.LoanApplication.Commands.MarkCorporateClosedHandler>();
            var result = await handler.Handle(new CRMS.Application.LoanApplication.Commands.MarkCorporateClosedCommand(id, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse.Ok()
                : ApiResponse.Fail(result.Error ?? "Failed to mark corporate loan as closed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking corporate loan {Id} as closed", id);
            return ApiResponse.Fail($"Failed to mark as closed: {ex.Message}");
        }
    }

    // ── NAMP Admin ────────────────────────────────────────────────────────

    public async Task<List<CRMS.Application.Namp.DTOs.NampRoutingConfigDto>> GetNampRoutingConfigsAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampRoutingConfigsHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampRoutingConfigsQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP routing configs");
            return [];
        }
    }

    public async Task<ApiResponse> CreateNampRoutingConfigAsync(string applicantCategory, string committeeTier, decimal minValue, decimal maxValue, int priority, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.CreateNampRoutingConfigHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.CreateNampRoutingConfigCommand(applicantCategory, committeeTier, minValue, maxValue, priority, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to create routing config");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating NAMP routing config");
            return ApiResponse.Fail("Failed to create routing config");
        }
    }

    public async Task<ApiResponse> UpdateNampRoutingConfigAsync(Guid id, decimal minValue, decimal maxValue, int priority, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.UpdateNampRoutingConfigHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.UpdateNampRoutingConfigCommand(id, minValue, maxValue, priority, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update routing config");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating NAMP routing config {Id}", id);
            return ApiResponse.Fail("Failed to update routing config");
        }
    }

    public async Task<ApiResponse> ToggleNampRoutingConfigAsync(Guid id, bool activate, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.ToggleNampRoutingConfigHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.ToggleNampRoutingConfigCommand(id, activate, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to toggle routing config");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling NAMP routing config {Id}", id);
            return ApiResponse.Fail("Failed to update routing config status");
        }
    }

    // ── RH-SHF Admin ──────────────────────────────────────────────────────

    public async Task<List<CRMS.Application.Rhshf.DTOs.RhshfRoutingConfigDto>> GetRhshfRoutingConfigsAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfRoutingConfigsHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfRoutingConfigsQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF routing configs");
            return [];
        }
    }

    public async Task<ApiResponse> CreateRhshfRoutingConfigAsync(string tier, decimal minValue, decimal maxValue, int priority, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.CreateRhshfRoutingConfigHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.CreateRhshfRoutingConfigCommand(tier, minValue, maxValue, priority, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to create routing config");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating RH-SHF routing config");
            return ApiResponse.Fail("Failed to create routing config");
        }
    }

    public async Task<ApiResponse> UpdateRhshfRoutingConfigAsync(Guid id, decimal minValue, decimal maxValue, int priority, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.UpdateRhshfRoutingConfigHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.UpdateRhshfRoutingConfigCommand(id, minValue, maxValue, priority, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update routing config");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating RH-SHF routing config {Id}", id);
            return ApiResponse.Fail("Failed to update routing config");
        }
    }

    public async Task<ApiResponse> ToggleRhshfRoutingConfigAsync(Guid id, bool activate, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ToggleRhshfRoutingConfigHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.ToggleRhshfRoutingConfigCommand(id, activate, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to toggle routing config");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling RH-SHF routing config {Id}", id);
            return ApiResponse.Fail("Failed to update routing config status");
        }
    }

    public async Task<List<CRMS.Application.Namp.DTOs.NampWorkflowConfigDto>> GetNampWorkflowConfigsAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampWorkflowConfigsHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Queries.GetNampWorkflowConfigsQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading NAMP workflow configs");
            return [];
        }
    }

    public async Task<ApiResponse> UpdateNampWorkflowConfigAsync(Guid id, string assignedRole, int slaHours, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.UpdateNampWorkflowConfigHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.UpdateNampWorkflowConfigCommand(id, assignedRole, slaHours, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update workflow stage");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating NAMP workflow config {Id}", id);
            return ApiResponse.Fail("Failed to update workflow stage");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> FetchNampCacDetailsAsync(Guid id, Guid userId, bool forceRefresh)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.FetchNampCacDetailsHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.FetchNampCacDetailsCommand(id, userId, forceRefresh), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to fetch CAC details");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching CAC details for NAMP application {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to fetch CAC details: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> AddNampDirectorAsync(
        Guid id, Guid userId, string fullName, string? bvn, decimal? shareholdingPercent, bool isChairman, string? email, string? phoneNumber)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.AddNampDirectorHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.AddNampDirectorCommand(
                id, userId, fullName, bvn, shareholdingPercent, isChairman, email, phoneNumber), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to add director");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding director to NAMP application {Id}", id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to add director: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> UpdateNampDirectorAsync(
        Guid id, Guid directorId, Guid userId, string? bvn, decimal? shareholdingPercent)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.UpdateNampDirectorHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.UpdateNampDirectorCommand(
                id, directorId, userId, bvn, shareholdingPercent), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to update director");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating director {DirectorId} on NAMP application {Id}", directorId, id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to update director: {ex.Message}");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> RemoveNampDirectorAsync(Guid id, Guid directorId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.RemoveNampDirectorHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.RemoveNampDirectorCommand(id, directorId, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Failed to remove director");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing director {DirectorId} from NAMP application {Id}", directorId, id);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail($"Failed to remove director: {ex.Message}");
        }
    }

    public async Task<ApiResponse> UpdateNampDocumentAsync(Guid documentId, Guid userId, string category, string? description)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.UpdateNampDocumentHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.UpdateNampDocumentCommand(documentId, userId, category, description), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Update failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating NAMP document {DocId}", documentId);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> DeleteNampDocumentAsync(Guid nampApplicationId, Guid documentId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.DeleteNampDocumentHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.DeleteNampDocumentCommand(nampApplicationId, documentId, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Delete failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting NAMP document {DocId}", documentId);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> UploadNampDocumentAsync(
        Guid nampApplicationId, Guid userId, string stage, string fileName, string contentType,
        long fileSize, Stream fileContent, string category = "General", string? description = null)
    {
        try
        {
            var fileStorage = _sp.GetRequiredService<CRMS.Domain.Interfaces.IFileStorageService>();
            string containerName = $"namp/{nampApplicationId}/documents";
            string storagePath = await fileStorage.UploadAsync(containerName, fileName, fileContent, contentType);

            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.UploadNampDocumentHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.UploadNampDocumentCommand(
                nampApplicationId, userId, stage, fileName, contentType, fileSize, storagePath, category, description),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Upload failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading NAMP document for application {Id}", nampApplicationId);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampFinancialAppraisalReportDto>> SaveNampFinancialAppraisalReportAsync(
        Guid nampApplicationId, Guid userId,
        decimal? monthlyDisposableIncome, decimal? debtServiceCoverageRatio, decimal? loanToValueRatio,
        string repaymentCapacityRating, string? equityAssessmentNote, string? creditBureauSummary,
        string creditOfficerRecommendation, string? summaryNotes,
        string repaymentSource = "PrimaryIncome", decimal? projectedMonthlyRentalRevenue = null,
        decimal? utilisationRateAssumption = null, string? demandEvidenceNote = null,
        decimal? hectaresPerMonth = null, decimal? ratePerHectare = null,
        decimal? monthlyFuelCost = null, decimal? monthlyMaintenanceCost = null, decimal? monthlyOperatorWage = null,
        decimal? netPresentValue = null, decimal? benefitCostRatio = null,
        decimal? internalRateOfReturn = null, decimal? profitabilityIndex = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.SaveNampFinancialAppraisalReportHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.SaveNampFinancialAppraisalReportCommand(
                nampApplicationId, userId, monthlyDisposableIncome, debtServiceCoverageRatio, loanToValueRatio,
                repaymentCapacityRating, equityAssessmentNote, creditBureauSummary,
                creditOfficerRecommendation, summaryNotes,
                repaymentSource, projectedMonthlyRentalRevenue,
                utilisationRateAssumption, demandEvidenceNote,
                hectaresPerMonth, ratePerHectare,
                monthlyFuelCost, monthlyMaintenanceCost, monthlyOperatorWage,
                netPresentValue, benefitCostRatio, internalRateOfReturn, profitabilityIndex),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampFinancialAppraisalReportDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampFinancialAppraisalReportDto>.Fail(result.Error ?? "Save failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving NAMP financial appraisal report for application {Id}", nampApplicationId);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampFinancialAppraisalReportDto>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<string>> RetryNampDocumentImportAsync(Guid nampApplicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.RetryNampDocumentImportHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.RetryNampDocumentImportCommand(nampApplicationId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<string>.Ok(result.Data!)
                : ApiResponse<string>.Fail(result.Error ?? "Retry failed");
        }
        catch (Exception ex)
        {
            return ApiResponse<string>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>> RetryNampFineractBookingAsync(Guid nampApplicationId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.RetryNampFineractBookingHandler>();
            var result = await handler.Handle(new CRMS.Application.Namp.Commands.RetryNampFineractBookingCommand(nampApplicationId, userId), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(result.Error ?? "Retry failed");
        }
        catch (Exception ex)
        {
            return ApiResponse<CRMS.Application.Namp.DTOs.NampApplicationDto>.Fail(ex.Message);
        }
    }

    // ── NAMP Credit Bureau ─────────────────────────────────────────────────

    public async Task<ApiResponse> RunNampCreditChecksAsync(Guid nampApplicationId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CreditBureau.Commands.ProcessNampCreditChecksHandler>();
            var result = await handler.Handle(
                new CRMS.Application.CreditBureau.Commands.ProcessNampCreditChecksCommand(nampApplicationId, userId, ForceRefresh: false),
                CancellationToken.None);
            if (!result.IsSuccess || result.Data is not { } run)
                return ApiResponse.Fail(result.Error ?? "Credit check failed");
            var notFound = run.Results.Count(r => !r.Success && r.ErrorMessage?.Contains("not found", StringComparison.OrdinalIgnoreCase) == true);
            return ApiResponse.Ok(BureauRunSummary(run.Successful, notFound, run.Failed - notFound));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running NAMP credit checks for application {Id}", nampApplicationId);
            return ApiResponse.Fail("Failed to run credit bureau checks");
        }
    }

    // ── NAMP Advisory ──────────────────────────────────────────────────────

    public async Task<ApiResponse> GenerateNampAdvisoryAsync(Guid nampApplicationId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.GenerateNampAdvisoryHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.GenerateNampAdvisoryCommand(nampApplicationId, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Advisory generation failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating NAMP advisory for application {Id}", nampApplicationId);
            return ApiResponse.Fail("Failed to generate NAMP advisory");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.DTOs.NampAdvisoryDto>> GetNampAdvisoryAsync(Guid nampApplicationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Queries.GetNampAdvisoryHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Queries.GetNampAdvisoryQuery(nampApplicationId),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.DTOs.NampAdvisoryDto>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Namp.DTOs.NampAdvisoryDto>.Fail(result.Error ?? "Not found");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching NAMP advisory for application {Id}", nampApplicationId);
            return ApiResponse<CRMS.Application.Namp.DTOs.NampAdvisoryDto>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<CRMS.Application.Namp.Commands.NampDocumentTemplateDto?>> GetNampDocumentTemplateAsync(
        CRMS.Domain.Enums.NampDocumentType documentType)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.GetNampDocumentTemplateHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.GetNampDocumentTemplateQuery(documentType),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Namp.Commands.NampDocumentTemplateDto?>.Ok(result.Data)
                : ApiResponse<CRMS.Application.Namp.Commands.NampDocumentTemplateDto?>.Fail(result.Error ?? "Not found");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching NAMP document template for type {Type}", documentType);
            return ApiResponse<CRMS.Application.Namp.Commands.NampDocumentTemplateDto?>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse<List<CRMS.Application.Namp.Commands.NampDocumentTemplateDto>>> GetAllNampDocumentTemplatesAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.GetAllNampDocumentTemplatesHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.GetAllNampDocumentTemplatesQuery(),
                CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<List<CRMS.Application.Namp.Commands.NampDocumentTemplateDto>>.Ok(result.Data!)
                : ApiResponse<List<CRMS.Application.Namp.Commands.NampDocumentTemplateDto>>.Fail(result.Error ?? "Failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching all NAMP document templates");
            return ApiResponse<List<CRMS.Application.Namp.Commands.NampDocumentTemplateDto>>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> UpsertNampDocumentTemplateAsync(
        CRMS.Domain.Enums.NampDocumentType documentType,
        string title,
        string bodyContent,
        Guid userId,
        string? conditionsContent = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Namp.Commands.UpsertNampDocumentTemplateHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Namp.Commands.UpsertNampDocumentTemplateCommand(
                    documentType, title, bodyContent, userId, conditionsContent),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to save template");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error upserting NAMP document template for type {Type}", documentType);
            return ApiResponse.Fail(ex.Message);
        }
    }

    // ── RH-SHF Staff Queues & Decisions (Phase 4 — Appraisal + Risk Review) ────
    // Own loan track, independent of NAMP — see docs/rhshf resources/.

    public async Task<List<CRMS.Application.Rhshf.DTOs.RhshfQueueItemDto>> GetRhshfStaffQueueAsync(
        CRMS.Domain.Enums.RhshfInternalStage stage, Guid? branchId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfStaffQueueHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfStaffQueueQuery(stage, branchId), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF staff queue for stage {Stage}", stage);
            return [];
        }
    }

    /// <summary>Admin/HO view of every RH-SHF case regardless of status/stage (branch-scoped).</summary>
    public async Task<List<CRMS.Application.Rhshf.DTOs.RhshfQueueItemDto>> GetRhshfAllCasesAsync(Guid? branchId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfAllCasesHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfAllCasesQuery(branchId), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading all RH-SHF cases");
            return [];
        }
    }

    public async Task<CRMS.Application.Rhshf.DTOs.RhshfCaseWorkspaceDto?> GetRhshfCaseWorkspaceAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfCaseWorkspaceHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfCaseWorkspaceQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF case workspace for {Reference}", reference);
            return null;
        }
    }

    public async Task<CRMS.Application.Rhshf.Queries.CoreBankingAccountLookupDto?> LookupCoreBankingAccountAsync(string accountNumber)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.LookupCoreBankingAccountHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.LookupCoreBankingAccountQuery(accountNumber), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error looking up Core Banking account {AccountNumber}", accountNumber);
            return new CRMS.Application.Rhshf.Queries.CoreBankingAccountLookupDto(accountNumber, null, null, null, false, "Lookup failed.");
        }
    }

    public async Task<CRMS.Application.Rhshf.Queries.RhshfBoaAccountSnapshotDto?> GetRhshfBoaAccountSnapshotAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfBoaAccountSnapshotHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfBoaAccountSnapshotQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF BOA account snapshot for {Reference}", reference);
            return null;
        }
    }

    // ── RH-SHF reason codes (CRMSQA#1) ─────────────────────────────────────

    /// <summary>All codes for the admin page, or the active ones staff can pick for a return or a
    /// decline when <paramref name="pickFor"/> is given.</summary>
    public async Task<List<CRMS.Application.Rhshf.Commands.RhshfReasonCodeDto>> GetRhshfReasonCodesAsync(
        CRMS.Domain.Enums.RhshfReasonCodeType? pickFor = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.GetRhshfReasonCodesHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.GetRhshfReasonCodesQuery(pickFor), CancellationToken.None);
            return result.IsSuccess && result.Data is not null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF reason codes");
            return [];
        }
    }

    public async Task<ApiResponse> SaveRhshfReasonCodeAsync(
        string code, CRMS.Domain.Enums.RhshfReasonCodeType type, string label, int sortOrder, bool isActive, string actorName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.SaveRhshfReasonCodeHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.SaveRhshfReasonCodeCommand(code, type, label, sortOrder, isActive, actorName),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Could not save the reason code");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving RH-SHF reason code {Code}", code);
            return ApiResponse.Fail("Could not save the reason code");
        }
    }

    public async Task<ApiResponse> AppraiseRhshfCaseAsync(
        string reference, Guid creditOfficerId, CRMS.Domain.Enums.RhshfAppraisalOutcome outcome, string? notes,
        CRMS.Domain.Enums.RhshfProfilingStage? returnToStage, string? reasonCode = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.AppraiseRhshfCaseHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.AppraiseRhshfCaseCommand(reference, creditOfficerId, outcome, notes, returnToStage, reasonCode),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Appraisal failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error appraising RH-SHF case {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> ReviewRhshfRiskAsync(
        string reference, Guid riskOfficerId, CRMS.Domain.Enums.RhshfRiskReviewOutcome outcome, string? notes,
        CRMS.Domain.Enums.RhshfProfilingStage? returnToStage, string? reasonCode = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ReviewRhshfRiskHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.ReviewRhshfRiskCommand(reference, riskOfficerId, outcome, notes, returnToStage, reasonCode),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Risk review failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording RH-SHF risk review for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    // ── RH-SHF Committee Voting (Phase 5) ──────────────────────────────────

    public async Task<CRMS.Application.Rhshf.Queries.RhshfCommitteeReviewDto?> GetRhshfCommitteeReviewAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfCommitteeReviewHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfCommitteeReviewQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF committee review for {Reference}", reference);
            return null;
        }
    }

    public async Task<ApiResponse> CastRhshfCommitteeVoteAsync(
        string reference, Guid userId, CRMS.Domain.Enums.RhshfCommitteeVoteChoice vote, string? comment,
        CRMS.Domain.Enums.RhshfPerfectionDisposition? perfectionDisposition = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.CastRhshfCommitteeVoteHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.CastRhshfCommitteeVoteCommand(reference, userId, vote, comment, perfectionDisposition),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Vote failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error casting RH-SHF committee vote for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> ReturnRhshfCommitteeToFacAsync(
        string reference, Guid userId, string? notes, CRMS.Domain.Enums.RhshfProfilingStage? returnToStage,
        string? reasonCode = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ReturnRhshfCommitteeToFacHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.ReturnRhshfCommitteeToFacCommand(reference, userId, notes, returnToStage, reasonCode),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Return to FAC failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error returning RH-SHF committee case to FAC for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    // ── RH-SHF Ratification + Offer (Phase 6) ──────────────────────────────

    public async Task<ApiResponse> RatifyRhshfCaseAsync(
        string reference, Guid finalApproverId, CRMS.Domain.Enums.RhshfRatificationOutcome outcome, decimal? approvedAmount,
        string? notes, CRMS.Domain.Enums.RhshfProfilingStage? returnToStage, string? overrideOfferGapsReason = null,
        string? reasonCode = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RatifyRhshfCaseHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.RatifyRhshfCaseCommand(reference, finalApproverId, outcome, approvedAmount, notes, returnToStage,
                    OverrideOfferGaps: overrideOfferGapsReason is not null, OverrideReason: overrideOfferGapsReason,
                    ReasonCode: reasonCode),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Ratification failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ratifying RH-SHF case {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<CRMS.Application.Rhshf.Queries.RhshfOfferDto?> GetRhshfOfferAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfOfferHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfOfferQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF offer for {Reference}", reference);
            return null;
        }
    }

    /// <summary>Every email queued for the FAC on the case, newest first, with its delivery status.</summary>
    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfFacEmailDto>> GetRhshfFacEmailsAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfFacEmailsHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfFacEmailsQuery(reference), CancellationToken.None);
            return result.IsSuccess && result.Data is not null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF FAC emails for {Reference}", reference);
            return [];
        }
    }

    /// <summary>Queues a copy of an email to the FAC, sent exactly as first written.</summary>
    // ── Admin > Diagnostics > Email ─────────────────────────────────────────────────────────

    public async Task<ApiResponse<CRMS.Application.Notification.Commands.EmailDiagnosticsDto>> GetEmailDiagnosticsAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Notification.Commands.GetEmailDiagnosticsHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.Commands.GetEmailDiagnosticsQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.Notification.Commands.EmailDiagnosticsDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.Notification.Commands.EmailDiagnosticsDto>.Fail(result.Error ?? "Failed to load the email diagnostics");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading email diagnostics");
            return ApiResponse<CRMS.Application.Notification.Commands.EmailDiagnosticsDto>.Fail("Failed to load the email diagnostics");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Notification.Commands.DiagnosticEmailResultDto>> SendDiagnosticEmailAsync(string toAddress, string templateCode, Guid userId, string userName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Notification.Commands.SendDiagnosticEmailHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.Commands.SendDiagnosticEmailCommand(toAddress, templateCode, userId, userName), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.Notification.Commands.DiagnosticEmailResultDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.Notification.Commands.DiagnosticEmailResultDto>.Fail(result.Error ?? "The test email could not be sent");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending diagnostic email ({Template})", templateCode);
            return ApiResponse<CRMS.Application.Notification.Commands.DiagnosticEmailResultDto>.Fail("The test email could not be sent: " + ex.Message);
        }
    }

    // ── Admin > Outbound Email ──────────────────────────────────────────────────────────────

    public async Task<ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailSummaryDto>> GetOutboundEmailSummaryAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Notification.Queries.GetOutboundEmailSummaryHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.Queries.GetOutboundEmailSummaryQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailSummaryDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailSummaryDto>.Fail(result.Error ?? "Failed to load the email summary");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the outbound email summary");
            return ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailSummaryDto>.Fail("Failed to load the email summary");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailPageDto>> SearchOutboundEmailsAsync(
        string? status, string? templateCode, string? recipient, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Notification.Queries.SearchOutboundEmailsHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.Queries.SearchOutboundEmailsQuery(status, templateCode, recipient, fromUtc, toUtc, page, pageSize), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailPageDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailPageDto>.Fail(result.Error ?? "Failed to load the emails");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching outbound emails");
            return ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailPageDto>.Fail("Failed to load the emails");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailDetailDto>> GetOutboundEmailAsync(Guid id)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Notification.Queries.GetOutboundEmailHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.Queries.GetOutboundEmailQuery(id), CancellationToken.None);
            return result.IsSuccess && result.Data != null
                ? ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailDetailDto>.Ok(result.Data)
                : ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailDetailDto>.Fail(result.Error ?? "Failed to load the email");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading outbound email {NotificationId}", id);
            return ApiResponse<CRMS.Application.Notification.Queries.OutboundEmailDetailDto>.Fail("Failed to load the email");
        }
    }

    public async Task<ApiResponse<Guid>> ResendOutboundEmailAsync(Guid id, Guid userId, string userName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Notification.Commands.ResendOutboundEmailHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.Commands.ResendOutboundEmailCommand(id, userId, userName), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<Guid>.Ok(result.Data)
                : ApiResponse<Guid>.Fail(result.Error ?? "Could not send the email again");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error re-sending outbound email {NotificationId}", id);
            return ApiResponse<Guid>.Fail("Could not send the email again");
        }
    }

    public async Task<ApiResponse> ReleaseStuckOutboundEmailAsync(Guid id, Guid userId, string userName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Notification.Commands.ReleaseStuckOutboundEmailHandler>();
            var result = await handler.Handle(new CRMS.Application.Notification.Commands.ReleaseStuckOutboundEmailCommand(id, userId, userName), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Could not release the email");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error releasing stuck outbound email {NotificationId}", id);
            return ApiResponse.Fail("Could not release the email");
        }
    }

    public async Task<ApiResponse> ResendRhshfFacEmailAsync(string reference, Guid notificationId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ResendRhshfFacEmailHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.ResendRhshfFacEmailCommand(reference, notificationId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Could not send the email again");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error re-sending RH-SHF FAC email {NotificationId} for {Reference}", notificationId, reference);
            return ApiResponse.Fail("Could not send the email again");
        }
    }

    /// <summary>Every offer issued on the case, newest first, superseded ones included.</summary>
    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfOfferHistoryItemDto>> GetRhshfOfferHistoryAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfOfferHistoryHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfOfferHistoryQuery(reference), CancellationToken.None);
            return result.IsSuccess && result.Data is not null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF offer history for {Reference}", reference);
            return [];
        }
    }

    // ── RH-SHF Legal Clearance (Phase 8) ───────────────────────────────────

    public async Task<ApiResponse> ClearRhshfLegalAsync(
        string reference, Guid legalOfficerId, CRMS.Domain.Enums.RhshfLegalClearanceOutcome outcome, string? comments,
        CRMS.Domain.Enums.RhshfProfilingStage? returnToStage = null, string? reasonCode = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ClearRhshfLegalHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.ClearRhshfLegalCommand(reference, legalOfficerId, outcome, comments, returnToStage, reasonCode),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Legal clearance failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording RH-SHF legal clearance for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfLegalClearanceDto>> GetRhshfLegalClearanceHistoryAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfLegalClearanceHistoryHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfLegalClearanceHistoryQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data ?? [] : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF legal clearance history for {Reference}", reference);
            return [];
        }
    }

    // ── RH-SHF Disbursement (Phase 9) ──────────────────────────────────────

    public async Task<List<CRMS.Application.Rhshf.Interfaces.RhshfOfferPlanRow>> GetRhshfDisbursementPlanAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfDisbursementPlanHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfDisbursementPlanQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data! : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the RH-SHF disbursement plan for {Reference}", reference);
            return [];
        }
    }

    public async Task<ApiResponse> BookRhshfDisbursementAsync(string reference, Guid disbursementOfficerId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.BookRhshfDisbursementHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.BookRhshfDisbursementCommand(reference, disbursementOfficerId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Disbursement booking failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error booking RH-SHF disbursement for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfDisbursementDto>> GetRhshfDisbursementHistoryAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfDisbursementHistoryHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfDisbursementHistoryQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data ?? [] : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF disbursement history for {Reference}", reference);
            return [];
        }
    }

    // ── RH-SHF Full-page Detail view (RSHSF_Programme_Details.docx S/N 15-16) ──────────────────

    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfCommentDto>> GetRhshfCommentsAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfCommentsHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfCommentsQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data ?? [] : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF comments for {Reference}", reference);
            return [];
        }
    }

    public async Task<ApiResponse> AddRhshfCommentAsync(string reference, Guid authorUserId, string content)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.AddRhshfCommentHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.AddRhshfCommentCommand(reference, authorUserId, content),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to add comment");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding RH-SHF comment for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    // ── RH-SHF Financial Statements (3-year financial analysis) ──────────────
    public async Task<CRMS.Application.Rhshf.Queries.RhshfFinancialAnalysisDto?> GetRhshfFinancialAnalysisAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfFinancialAnalysisHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfFinancialAnalysisQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF financial analysis for {Reference}", reference);
            return null;
        }
    }

    public async Task<ApiResponse> SaveRhshfFinancialStatementAsync(CRMS.Application.Rhshf.Commands.SaveRhshfFinancialStatementCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.SaveRhshfFinancialStatementHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to save financial statement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving RH-SHF financial statement for {Reference}", command.Reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<CRMS.Application.Rhshf.Queries.RhshfLoanRecommendationViewDto?> GetRhshfLoanRecommendationAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfLoanRecommendationHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfLoanRecommendationQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the RH-SHF loan recommendation for {Reference}", reference);
            return null;
        }
    }

    public async Task<ApiResponse> SaveRhshfLoanRecommendationAsync(CRMS.Application.Rhshf.Commands.SaveRhshfLoanRecommendationCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.SaveRhshfLoanRecommendationHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to save the recommendation");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the RH-SHF loan recommendation for {Reference}", command.Reference);
            return ApiResponse.Fail("Failed to save the recommendation");
        }
    }

    public async Task<ApiResponse> SaveRhshfAuditedYearAsync(CRMS.Application.Rhshf.Commands.SaveRhshfAuditedYearCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.SaveRhshfAuditedYearHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to save the audited year");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving an RH-SHF audited year for {Reference}", command.Reference);
            return ApiResponse.Fail("Failed to save the audited year");
        }
    }

    public async Task<ApiResponse<CRMS.Application.Rhshf.Commands.RhshfFinancialStatementsReplaced>> ReplaceRhshfFinancialStatementsAsync(
        CRMS.Application.Rhshf.Commands.ReplaceRhshfFinancialStatementsCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ReplaceRhshfFinancialStatementsHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<CRMS.Application.Rhshf.Commands.RhshfFinancialStatementsReplaced>.Ok(result.Data!)
                : ApiResponse<CRMS.Application.Rhshf.Commands.RhshfFinancialStatementsReplaced>.Fail(result.Error ?? "Failed to import the financial statements");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing RH-SHF financial statements for {Reference}", command.Reference);
            return ApiResponse<CRMS.Application.Rhshf.Commands.RhshfFinancialStatementsReplaced>.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> SubmitRhshfFinancialStatementAsync(Guid statementId)
        => await RunRhshfStatementLifecycle(h => h.Handle(new CRMS.Application.Rhshf.Commands.SubmitRhshfFinancialStatementCommand(statementId), CancellationToken.None), statementId);

    public async Task<ApiResponse> VerifyRhshfFinancialStatementAsync(Guid statementId, Guid actorUserId, string? notes)
        => await RunRhshfStatementLifecycle(h => h.Handle(new CRMS.Application.Rhshf.Commands.VerifyRhshfFinancialStatementCommand(statementId, actorUserId, notes), CancellationToken.None), statementId);

    public async Task<ApiResponse> RejectRhshfFinancialStatementAsync(Guid statementId, string reason)
        => await RunRhshfStatementLifecycle(h => h.Handle(new CRMS.Application.Rhshf.Commands.RejectRhshfFinancialStatementCommand(statementId, reason), CancellationToken.None), statementId);

    public async Task<ApiResponse> RevertRhshfFinancialStatementAsync(Guid statementId)
        => await RunRhshfStatementLifecycle(h => h.Handle(new CRMS.Application.Rhshf.Commands.RevertRhshfFinancialStatementCommand(statementId), CancellationToken.None), statementId);

    public async Task<ApiResponse> DeleteRhshfFinancialStatementAsync(Guid statementId)
        => await RunRhshfStatementLifecycle(h => h.Handle(new CRMS.Application.Rhshf.Commands.DeleteRhshfFinancialStatementCommand(statementId), CancellationToken.None), statementId);

    private async Task<ApiResponse> RunRhshfStatementLifecycle(
        Func<CRMS.Application.Rhshf.Commands.RhshfFinancialStatementLifecycleHandler, Task<CRMS.Application.Common.ApplicationResult>> action, Guid statementId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RhshfFinancialStatementLifecycleHandler>();
            var result = await action(handler);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Operation failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in RH-SHF financial statement lifecycle for {Id}", statementId);
            return ApiResponse.Fail(ex.Message);
        }
    }

    // Pulls the FAC's BOA operational-account statement from core banking (mirrors how Corporate's
    // Bank Statements tab pulls the customer's transactions). Returns the error so the tab can show
    // why a pull failed (no account on file, CBS unreachable) rather than a blank table.
    public async Task<(CRMS.Application.CoreBanking.DTOs.AccountStatementDto? Statement, string? Error)> GetRhshfBankStatementAsync(
        string accountNumber, DateTime fromDate, DateTime toDate)
    {
        if (string.IsNullOrWhiteSpace(accountNumber))
            return (null, "No BOA account number is on file for this FAC.");
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.CoreBanking.Queries.GetAccountStatementHandler>();
            var result = await handler.Handle(
                new CRMS.Application.CoreBanking.Queries.GetAccountStatementQuery(accountNumber, fromDate, toDate),
                CancellationToken.None);
            return result.IsSuccess ? (result.Data, null) : (null, result.Error ?? "Could not retrieve the account statement.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF BOA statement for account {Account}", accountNumber);
            return (null, ex.Message);
        }
    }

    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfGuarantorDto>> GetRhshfGuarantorsAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfGuarantorsHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfGuarantorsQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data ?? [] : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF guarantors for {Reference}", reference);
            return [];
        }
    }

    public async Task<ApiResponse> AddRhshfGuarantorAsync(CRMS.Application.Rhshf.Commands.AddRhshfGuarantorCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.AddRhshfGuarantorHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to add guarantor");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding RH-SHF guarantor for {Reference}", command.Reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> UpdateRhshfGuarantorAsync(CRMS.Application.Rhshf.Commands.UpdateRhshfGuarantorCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.UpdateRhshfGuarantorHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update guarantor");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating RH-SHF guarantor {Id}", command.GuarantorId);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> RemoveRhshfGuarantorAsync(Guid guarantorId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RemoveRhshfGuarantorHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.RemoveRhshfGuarantorCommand(guarantorId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to remove guarantor");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing RH-SHF guarantor {Id}", guarantorId);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfCollateralDto>> GetRhshfCollateralAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfCollateralHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfCollateralQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data ?? [] : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF collateral for {Reference}", reference);
            return [];
        }
    }

    public async Task<ApiResponse> RecordRhshfCollateralAsync(CRMS.Application.Rhshf.Commands.RecordRhshfCollateralCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RecordRhshfCollateralHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Recording collateral failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording RH-SHF collateral for {Reference}", command.Reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> AssertRhshfCollateralPerfectionAsync(
        string reference, Guid collateralId, Guid legalOfficerId,
        CRMS.Domain.Enums.RhshfCollateralPerfectionStatus status,
        string? titleReferenceNumber = null, string? registrationAuthority = null, string? perfectionNote = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.AssertRhshfCollateralPerfectionHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.AssertRhshfCollateralPerfectionCommand(
                    reference, collateralId, legalOfficerId, status, titleReferenceNumber, registrationAuthority, perfectionNote),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Recording perfection failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording RH-SHF collateral perfection for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<CRMS.Application.Rhshf.Queries.RhshfCreditPaperViewDto?> GetRhshfCreditPaperAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfCreditPaperHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfCreditPaperQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF credit paper for {Reference}", reference);
            return null;
        }
    }

    public async Task<CRMS.Application.Rhshf.Queries.RhshfCreditPaperDto?> GetRhshfCreditPaperVersionAsync(string reference, Guid paperId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfCreditPaperVersionHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Queries.GetRhshfCreditPaperVersionQuery(reference, paperId), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF credit paper {PaperId} for {Reference}", paperId, reference);
            return null;
        }
    }

    public async Task<ApiResponse<byte[]>> GenerateRhshfCreditPaperPdfAsync(string reference, Guid? paperId, string userName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.GenerateRhshfCreditPaperPdfHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.GenerateRhshfCreditPaperPdfCommand(
                reference, paperId, userName, _bankSettings.BankName), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<byte[]>.Ok(result.Data!)
                : ApiResponse<byte[]>.Fail(result.Error ?? "The credit paper could not be printed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error printing RH-SHF credit paper for {Reference}", reference);
            return ApiResponse<byte[]>.Fail($"The credit paper could not be printed: {ex.Message}");
        }
    }

    public async Task<ApiResponse> StartRhshfCreditPaperAsync(string reference, Guid userId, bool startFresh = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.StartRhshfCreditPaperHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.StartRhshfCreditPaperCommand(reference, userId, startFresh), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Starting the credit paper failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting RH-SHF credit paper for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> SaveRhshfCreditPaperAsync(
        string reference, Guid userId, CRMS.Domain.Aggregates.Rhshf.RhshfCreditPaperContent content, int expectedRevision)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.SaveRhshfCreditPaperHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.SaveRhshfCreditPaperCommand(reference, userId, content, expectedRevision),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Saving the credit paper failed");
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        {
            return ApiResponse.Fail(
                "The credit paper was saved from another window at the same moment. Reload it to see those changes before saving.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving RH-SHF credit paper for {Reference}", reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> RecordRhshfCollateralValuationAsync(
        CRMS.Application.Rhshf.Commands.RecordRhshfCollateralValuationCommand command)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RecordRhshfCollateralValuationHandler>();
            var result = await handler.Handle(command, CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Recording the valuation failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error recording RH-SHF collateral valuation for {Reference}", command.Reference);
            return ApiResponse.Fail(ex.Message);
        }
    }

    public async Task<ApiResponse> AddRhshfCollateralDocumentAsync(Guid collateralId, string fileName, string contentType, byte[] content)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.AddRhshfCollateralDocumentHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.AddRhshfCollateralDocumentCommand(collateralId, fileName, contentType, content),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Upload failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading RH-SHF collateral document for collateral {CollateralId}", collateralId);
            return ApiResponse.Fail(ex.Message);
        }
    }

    /// <summary>Who is asking matters: a director's or manager's CV or ID needs the personal-documents
    /// feature, and every view and download is written to the data-access log.</summary>
    public async Task<CRMS.Application.Rhshf.Queries.RhshfDownloadedFileDto?> DownloadRhshfSupportingDocumentAsync(Guid documentId, bool isView = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.DownloadRhshfSupportingDocumentHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.DownloadRhshfSupportingDocumentQuery(
                documentId, AuthUserId() ?? Guid.Empty, isView), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading RH-SHF supporting document {DocumentId}", documentId);
            return null;
        }
    }

    public async Task<CRMS.Application.Rhshf.Queries.RhshfDownloadedFileDto?> DownloadRhshfOfferDocumentAsync(Guid documentId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.DownloadRhshfOfferDocumentHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.DownloadRhshfOfferDocumentQuery(documentId), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading RH-SHF offer document {DocumentId}", documentId);
            return null;
        }
    }

    public async Task<CRMS.Application.Rhshf.Queries.RhshfDownloadedFileDto?> DownloadRhshfCollateralDocumentAsync(Guid documentId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.DownloadRhshfCollateralDocumentHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.DownloadRhshfCollateralDocumentQuery(documentId), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading RH-SHF collateral document {DocumentId}", documentId);
            return null;
        }
    }

    // ── RH-SHF Pre-Deployment Verification ──────────────────────────────────

    public async Task<List<CRMS.Application.Rhshf.DTOs.RhshfPreDeploymentChecklistItemDto>> GetRhshfPreDeploymentChecklistAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfPreDeploymentChecklistHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfPreDeploymentChecklistQuery(reference), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF pre-deployment checklist for {Reference}", reference);
            return [];
        }
    }

    public async Task<ApiResponse> ConfirmRhshfChecklistItemAsync(string reference, Guid itemId, Guid userId, bool? isConfirmed, string? notes)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ConfirmRhshfChecklistItemHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.ConfirmRhshfChecklistItemCommand(reference, itemId, userId, isConfirmed, notes),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to confirm checklist item");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error confirming RH-SHF checklist item {ItemId}", itemId);
            return ApiResponse.Fail("Failed to confirm checklist item");
        }
    }

    public async Task<ApiResponse> CompleteRhshfPreDeploymentVerificationAsync(string reference, Guid userId, string? note)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.CompleteRhshfPreDeploymentVerificationHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.CompleteRhshfPreDeploymentVerificationCommand(reference, userId, note),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to complete verification");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error completing RH-SHF pre-deployment verification for {Reference}", reference);
            return ApiResponse.Fail("Failed to complete verification");
        }
    }

    public async Task<List<CRMS.Application.Rhshf.DTOs.RhshfPreDeploymentChecklistTemplateDto>> GetRhshfPreDeployTemplatesAsync()
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfPreDeployTemplatesHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfPreDeployTemplatesQuery(), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF pre-deployment checklist templates");
            return [];
        }
    }

    public async Task<ApiResponse> CreateRhshfPreDeployTemplateAsync(string title, string? description, bool isMandatory, int sortOrder,
        CRMS.Domain.Enums.RhshfPreDeploymentVerificationKind kind = CRMS.Domain.Enums.RhshfPreDeploymentVerificationKind.Manual)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.CreateRhshfPreDeployTemplateHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.CreateRhshfPreDeployTemplateCommand(title, description, isMandatory, sortOrder, kind),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to create checklist template");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating RH-SHF checklist template");
            return ApiResponse.Fail("Failed to create checklist template");
        }
    }

    public async Task<ApiResponse> UpdateRhshfPreDeployTemplateAsync(Guid id, string title, string? description, bool isMandatory, int sortOrder,
        CRMS.Domain.Enums.RhshfPreDeploymentVerificationKind kind = CRMS.Domain.Enums.RhshfPreDeploymentVerificationKind.Manual)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.UpdateRhshfPreDeployTemplateHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.UpdateRhshfPreDeployTemplateCommand(id, title, description, isMandatory, sortOrder, kind),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update checklist template");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating RH-SHF checklist template {Id}", id);
            return ApiResponse.Fail("Failed to update checklist template");
        }
    }

    public async Task<ApiResponse> ToggleRhshfPreDeployTemplateAsync(Guid id, bool activate)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ToggleRhshfPreDeployTemplateHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.ToggleRhshfPreDeployTemplateCommand(id, activate),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to toggle checklist template");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling RH-SHF checklist template {Id}", id);
            return ApiResponse.Fail("Failed to update checklist template status");
        }
    }

    // ── RH-SHF FAC required-document rules (Phase D) ────────────────────────

    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfStatusHistoryDto>> GetRhshfStatusHistoryAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfStatusHistoryHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfStatusHistoryQuery(reference), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF status history for {Reference}", reference);
            return [];
        }
    }

    public async Task<List<CRMS.Application.Rhshf.DTOs.RhshfDocumentRequirementDto>> GetRhshfDocumentRequirementsAsync(bool activeOnly = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfDocumentRequirementsHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfDocumentRequirementsQuery(activeOnly), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF document requirements");
            return [];
        }
    }

    public async Task<ApiResponse> CreateRhshfDocumentRequirementAsync(
        CRMS.Domain.Enums.RhshfDocumentCategory category, string title, string? description, bool isMandatory, int sortOrder,
        IReadOnlyList<CRMS.Domain.Enums.RhshfDocumentFormat>? allowedFormats = null, bool mustMatchFinancialTemplate = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.CreateRhshfDocumentRequirementHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.CreateRhshfDocumentRequirementCommand(
                    category, title, description, isMandatory, sortOrder, allowedFormats, mustMatchFinancialTemplate),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to create document requirement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating RH-SHF document requirement");
            return ApiResponse.Fail("Failed to create document requirement");
        }
    }

    public async Task<ApiResponse> UpdateRhshfDocumentRequirementAsync(
        Guid id, string title, string? description, bool isMandatory, int sortOrder,
        IReadOnlyList<CRMS.Domain.Enums.RhshfDocumentFormat>? allowedFormats = null, bool mustMatchFinancialTemplate = false,
        int? yearsRequired = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.UpdateRhshfDocumentRequirementHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.UpdateRhshfDocumentRequirementCommand(
                    id, title, description, isMandatory, sortOrder, allowedFormats, mustMatchFinancialTemplate, yearsRequired),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update document requirement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating RH-SHF document requirement {Id}", id);
            return ApiResponse.Fail("Failed to update document requirement");
        }
    }

    public async Task<ApiResponse> ToggleRhshfDocumentRequirementAsync(Guid id, bool activate)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ToggleRhshfDocumentRequirementHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.ToggleRhshfDocumentRequirementCommand(id, activate),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to toggle document requirement");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling RH-SHF document requirement {Id}", id);
            return ApiResponse.Fail("Failed to update document requirement status");
        }
    }

    // ── RH-SHF Post-Disbursement Monitoring ─────────────────────────────────

    public async Task<CRMS.Application.Rhshf.DTOs.RhshfLoanAccountDto?> GetRhshfLoanAccountAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfLoanAccountHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfLoanAccountQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF loan account for {Reference}", reference);
            return null;
        }
    }

    public async Task<ApiResponse> MarkRhshfClosedAsync(string reference, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.MarkRhshfClosedHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.MarkRhshfClosedCommand(reference, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to mark case as closed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking RH-SHF case {Reference} as closed", reference);
            return ApiResponse.Fail("Failed to mark case as closed");
        }
    }

    public async Task<ApiResponse> WithdrawRhshfTestCaseAsync(string reference, Guid userId, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.WithdrawRhshfTestCaseHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.WithdrawRhshfTestCaseCommand(reference, userId, reason), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to withdraw the case as test data");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error withdrawing RH-SHF case {Reference} as test data", reference);
            return ApiResponse.Fail("Failed to withdraw the case as test data");
        }
    }

    public async Task<ApiResponse> SetRhshfSeasonAsync(string reference, Guid userId, CRMS.Domain.Enums.RhshfSeason season, string reason)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.SetRhshfSeasonHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.SetRhshfSeasonCommand(reference, userId, season, reason), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to set the season");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting the season on RH-SHF case {Reference}", reference);
            return ApiResponse.Fail("Failed to set the season");
        }
    }

    // ── RH-SHF AI Advisory ───────────────────────────────────────────────────

    public async Task<CRMS.Application.Rhshf.DTOs.RhshfAdvisoryDto?> GetRhshfAdvisoryAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfAdvisoryHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfAdvisoryQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF advisory for {Reference}", reference);
            return null;
        }
    }

    public async Task<ApiResponse> GenerateRhshfAdvisoryAsync(string reference, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.GenerateRhshfAdvisoryHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.GenerateRhshfAdvisoryCommand(reference, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to generate advisory");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating RH-SHF advisory for {Reference}", reference);
            return ApiResponse.Fail("Failed to generate advisory");
        }
    }

    // ── RH-SHF Directors & per-subject Bureau (Phase B) ──────────────────────

    public async Task<CRMS.Application.Rhshf.Queries.RhshfDirectorsDto?> GetRhshfDirectorsAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfDirectorsHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfDirectorsQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF directors for {Reference}", reference);
            return null;
        }
    }

    /// <summary>Regenerates the offer letter PDF (recovery) — only before the FAC accepts/rejects.</summary>
    public async Task<ApiResponse> RegenerateRhshfOfferLetterAsync(string reference, Guid actorUserId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RegenerateRhshfOfferLetterHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.RegenerateRhshfOfferLetterCommand(reference, actorUserId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Regeneration failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error regenerating RH-SHF offer letter for {Reference}", reference);
            return ApiResponse.Fail("Regeneration failed");
        }
    }

    /// <summary>Replaces an accepted offer that was wrong with a corrected one the FAC must accept again.</summary>
    public async Task<ApiResponse> IssueCorrectedRhshfOfferAsync(string reference, Guid actorUserId, string reason, Guid? expectedOfferId = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.IssueCorrectedRhshfOfferHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.IssueCorrectedRhshfOfferCommand(reference, actorUserId, reason, expectedOfferId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Could not issue the corrected offer");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error issuing a corrected RH-SHF offer for {Reference}", reference);
            return ApiResponse.Fail("Could not issue the corrected offer");
        }
    }

    public async Task<ApiResponse<byte[]>> GenerateRhshfLoanPackAsync(string reference, Guid userId, string userName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.GenerateRhshfLoanPackHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.GenerateRhshfLoanPackCommand(
                reference, userId, userName, _bankSettings.BankName), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<byte[]>.Ok(result.Data!)
                : ApiResponse<byte[]>.Fail(result.Error ?? "Loan pack generation failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating RH-SHF loan pack for {Reference}", reference);
            return ApiResponse<byte[]>.Fail($"Failed to generate loan pack: {ex.Message}");
        }
    }

    public async Task<ApiResponse<byte[]>> GenerateRhshfFinancialAnalysisReportAsync(string reference, string userName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.GenerateRhshfFinancialAnalysisReportHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.GenerateRhshfFinancialAnalysisReportCommand(
                reference, userName, _bankSettings.BankName), CancellationToken.None);
            return result.IsSuccess
                ? ApiResponse<byte[]>.Ok(result.Data!)
                : ApiResponse<byte[]>.Fail(result.Error ?? "The financial analysis could not be generated");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating the RH-SHF financial analysis report for {Reference}", reference);
            return ApiResponse<byte[]>.Fail("The financial analysis could not be generated");
        }
    }

    /// <summary>Testing helper: builds the full FAC offer-acceptance link (base URL + a freshly minted
    /// token). Token minting is additive — it does not invalidate any link the FAC already holds.</summary>
    public async Task<(string? Url, string? Error)> GetRhshfOfferAcceptanceLinkAsync(string reference)
    {
        try
        {
            var provider = _sp.GetRequiredService<CRMS.Application.Rhshf.Interfaces.IRhshfPublicUrlProvider>();
            var baseUrl = provider.OfferUrl(reference);
            if (string.IsNullOrEmpty(baseUrl))
                return (null, "No public base URL is configured (Rhshf:PublicBaseUrl), so an offer link can't be built.");

            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RefreshRhshfTokenHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.RefreshRhshfTokenCommand(reference), CancellationToken.None);
            if (!result.IsSuccess || result.Data is null)
                return (null, result.Error ?? "Could not mint a token for this case.");

            var sep = baseUrl.Contains('?') ? "&" : "?";
            return ($"{baseUrl}{sep}token={result.Data.Token}", null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error building RH-SHF offer acceptance link for {Reference}", reference);
            return (null, "Could not build the offer link.");
        }
    }

    /// <summary>Manually re-enqueues the OfferReady portal callback (for a failed/interrupted delivery).</summary>
    public async Task<ApiResponse> ResendRhshfOfferReadyCallbackAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ResendRhshfOfferReadyCallbackHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.ResendRhshfOfferReadyCallbackCommand(reference), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Re-send failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error re-sending RH-SHF offer-ready callback for {Reference}", reference);
            return ApiResponse.Fail("Re-send failed");
        }
    }

    /// <summary>TEST only (CRMSQA#25): sends the portal a hand-made update for the recommendation block's joint test.</summary>
    public async Task<ApiResponse<string>> SendRhshfTestPortalUpdateAsync(
        string reference, Guid userId, CRMS.Infrastructure.ExternalServices.Rhshf.RhshfTestPortalUpdateMode mode)
    {
        try
        {
            var sender = _sp.GetRequiredService<CRMS.Infrastructure.ExternalServices.Rhshf.RhshfTestPortalUpdateSender>();
            var result = await sender.SendAsync(reference, userId, mode, CancellationToken.None);
            return result.IsSuccess ? ApiResponse<string>.Ok(result.Value) : ApiResponse<string>.Fail(result.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending RH-SHF test portal update for {Reference}", reference);
            return ApiResponse<string>.Fail($"Test update failed: {ex.Message}");
        }
    }

    /// <summary>Every update sent (or being sent) to the portal for a case, newest first.</summary>
    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfPortalUpdateDto>> GetRhshfPortalUpdatesAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfPortalUpdatesHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfPortalUpdatesQuery(reference), CancellationToken.None);
            return result.IsSuccess && result.Data is not null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF portal updates for {Reference}", reference);
            return [];
        }
    }

    /// <summary>Re-queues one portal update by its event id.</summary>
    public async Task<ApiResponse> ResendRhshfPortalUpdateAsync(string reference, string eventId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ResendRhshfPortalUpdateHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.ResendRhshfPortalUpdateCommand(reference, eventId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Re-send failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error re-sending RH-SHF portal update {EventId} for {Reference}", eventId, reference);
            return ApiResponse.Fail("Re-send failed");
        }
    }

    /// <summary>Previews the committee a case will route to on risk clearance (tier + standing roster), no writes.</summary>
    public async Task<CRMS.Application.Rhshf.Queries.RhshfCommitteeRoutingPreviewDto?> GetRhshfCommitteeRoutingPreviewAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfCommitteeRoutingPreviewHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfCommitteeRoutingPreviewQuery(reference), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error previewing RH-SHF committee routing for {Reference}", reference);
            return null;
        }
    }

    /// <summary>Reads the saved cross-check snapshot — free, never calls CAC/CBS. Null data = never run.</summary>
    public async Task<(CRMS.Application.Rhshf.Queries.RhshfDirectorCrossCheckDto? Data, string? Error)> GetRhshfDirectorCrossCheckAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfDirectorCrossCheckHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfDirectorCrossCheckQuery(reference), CancellationToken.None);
            return result.IsSuccess ? (result.Data, null) : (null, result.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading RH-SHF director cross-check for {Reference}", reference);
            return (null, "Could not load the cross-check.");
        }
    }

    /// <summary>Runs/re-runs the cross-check (calls the billed CAC lookup + CBS) and saves the snapshot.</summary>
    public async Task<(CRMS.Application.Rhshf.Queries.RhshfDirectorCrossCheckDto? Data, string? Error)> RunRhshfDirectorCrossCheckAsync(string reference, Guid actorUserId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RunRhshfDirectorCrossCheckHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.RunRhshfDirectorCrossCheckCommand(reference, actorUserId), CancellationToken.None);
            return result.IsSuccess ? (result.Data, null) : (null, result.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running RH-SHF director cross-check for {Reference}", reference);
            return (null, "Cross-check failed.");
        }
    }

    public async Task<ApiResponse> FetchRhshfCacDetailsAsync(string reference, Guid userId, bool forceRefresh = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.FetchRhshfCacDetailsHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.FetchRhshfCacDetailsCommand(reference, userId, forceRefresh), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "CAC lookup failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching CAC details for RH-SHF case {Reference}", reference);
            return ApiResponse.Fail("CAC lookup failed");
        }
    }

    public async Task<ApiResponse> AddRhshfDirectorAsync(
        string reference, string fullName, string? bvn, decimal? shareholdingPercent,
        bool isChairman, string? email, string? phoneNumber, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.AddRhshfDirectorHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.AddRhshfDirectorCommand(
                    reference, fullName, bvn, shareholdingPercent, isChairman, email, phoneNumber, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to add director");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding RH-SHF director on {Reference}", reference);
            return ApiResponse.Fail("Failed to add director");
        }
    }

    public async Task<ApiResponse> UpdateRhshfDirectorAsync(
        string reference, Guid directorId, string? bvn, decimal? shareholdingPercent, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.UpdateRhshfDirectorHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.UpdateRhshfDirectorCommand(reference, directorId, bvn, shareholdingPercent, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update director");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating RH-SHF director {DirectorId}", directorId);
            return ApiResponse.Fail("Failed to update director");
        }
    }

    public async Task<ApiResponse> RemoveRhshfDirectorAsync(string reference, Guid directorId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RemoveRhshfDirectorHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.RemoveRhshfDirectorCommand(reference, directorId, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to remove director");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing RH-SHF director {DirectorId}", directorId);
            return ApiResponse.Fail("Failed to remove director");
        }
    }

    public async Task<List<CRMS.Application.Rhshf.Queries.RhshfBureauReportDto>> GetRhshfBureauReportsAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfBureauReportsHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfBureauReportsQuery(reference), CancellationToken.None);
            return result.IsSuccess && result.Data != null ? result.Data : [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF bureau reports for {Reference}", reference);
            return [];
        }
    }

    public async Task<ApiResponse> RunRhshfCreditChecksAsync(string reference, Guid userId, bool forceRefresh = false)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.ProcessRhshfCreditChecksHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.ProcessRhshfCreditChecksCommand(reference, userId, forceRefresh), CancellationToken.None);
            if (!result.IsSuccess || result.Data is not { } run)
                return ApiResponse.Fail(result.Error ?? "Credit checks failed");
            if (run.Requested == 0)
                return ApiResponse.Ok("Nothing to check: the case has no RC number and no director or guarantor with a BVN.");
            var parts = new List<string>();
            if (run.Successful > 0) parts.Add($"{run.Successful} with a new report");
            if (run.Failed > 0) parts.Add($"{run.Failed} failed or with no bureau file");
            if (run.Skipped > 0) parts.Add($"{run.Skipped} already done and kept");
            return ApiResponse.Ok($"Credit checks done: {string.Join(", ", parts)}." + (run.Failed > 0 ? " Each card shows the bureau's message." : ""));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running RH-SHF credit checks for {Reference}", reference);
            return ApiResponse.Fail("Credit checks failed");
        }
    }

    // ── RH-SHF Financial Appraisal (Phase C) ────────────────────────────────

    public async Task<(CRMS.Application.Rhshf.Queries.RhshfFinancialAppraisalDto? Data, string? Error)> GetRhshfFinancialAppraisalAsync(string reference)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Queries.GetRhshfFinancialAppraisalHandler>();
            var result = await handler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfFinancialAppraisalQuery(reference), CancellationToken.None);
            // The error is surfaced rather than swallowed — "no thresholds configured" is a real
            // condition the officer needs told, not an empty tab.
            return result.IsSuccess ? (result.Data, null) : (null, result.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading RH-SHF financial appraisal for {Reference}", reference);
            return (null, "Failed to load the financial appraisal");
        }
    }

    public async Task<ApiResponse> AddRhshfFarmPlanAsync(
        string reference, string crop, decimal hectares, decimal yieldPerHa, decimal pricePerKg, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.AddRhshfFarmPlanHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.AddRhshfFarmPlanCommand(reference, crop, hectares, yieldPerHa, pricePerKg, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to add crop");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding RH-SHF farm plan on {Reference}", reference);
            return ApiResponse.Fail("Failed to add crop");
        }
    }

    public async Task<ApiResponse> UpdateRhshfFarmPlanAsync(
        string reference, Guid planId, decimal hectares, decimal yieldPerHa, decimal pricePerKg, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.UpdateRhshfFarmPlanHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.UpdateRhshfFarmPlanCommand(reference, planId, hectares, yieldPerHa, pricePerKg, userId),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to update crop");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating RH-SHF farm plan {PlanId}", planId);
            return ApiResponse.Fail("Failed to update crop");
        }
    }

    public async Task<ApiResponse> RemoveRhshfFarmPlanAsync(string reference, Guid planId, Guid userId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.RemoveRhshfFarmPlanHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.RemoveRhshfFarmPlanCommand(reference, planId, userId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to remove crop");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing RH-SHF farm plan {PlanId}", planId);
            return ApiResponse.Fail("Failed to remove crop");
        }
    }

    /// <summary>The terms a case in <paramref name="season"/> gets — the season's tenor and grace, the
    /// product's rate from core banking — for the appraisal screen to show. Null data with an error
    /// when the season is not known or core banking cannot be read.</summary>
    public async Task<ApiResponse<CRMS.Application.Rhshf.Services.RhshfProductTerms>> GetRhshfProductTermsAsync(
        CRMS.Domain.Enums.RhshfSeason season)
    {
        try
        {
            var resolver = _sp.GetRequiredService<CRMS.Application.Rhshf.Services.RhshfProductTermsResolver>();
            var terms = await resolver.ResolveAsync(season, CancellationToken.None);
            return terms.IsSuccess
                ? ApiResponse<CRMS.Application.Rhshf.Services.RhshfProductTerms>.Ok(terms.Value)
                : ApiResponse<CRMS.Application.Rhshf.Services.RhshfProductTerms>.Fail(terms.Error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the RH-SHF product terms from core banking");
            return ApiResponse<CRMS.Application.Rhshf.Services.RhshfProductTerms>.Fail("Could not read the RH-SHF product from core banking.");
        }
    }

    public async Task<ApiResponse> SaveRhshfFinancialAppraisalAsync(
        string reference, Guid userId, decimal fieldOpCostPerHectare, decimal managementOverheads, decimal aggregationLossPercent,
        string? assumptionBasisNote, string recommendation, string? summaryNotes, string? overrideJustification)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Rhshf.Commands.SaveRhshfFinancialAppraisalHandler>();
            var result = await handler.Handle(
                new CRMS.Application.Rhshf.Commands.SaveRhshfFinancialAppraisalCommand(
                    reference, userId, fieldOpCostPerHectare, managementOverheads, aggregationLossPercent,
                    assumptionBasisNote, recommendation, summaryNotes, overrideJustification),
                CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "Failed to save the appraisal");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving RH-SHF financial appraisal for {Reference}", reference);
            return ApiResponse.Fail("Failed to save the appraisal");
        }
    }


    // ========== Billing (what the bank owes the vendor) ==========

    private async Task<ApiResponse<T>> Billing<T>(string what, Func<Task<CRMS.Application.Common.ApplicationResult<T>>> call)
    {
        // The first page after sign-in loads while the sidebar is still counting queues on the same
        // circuit-scoped DbContext, and EF refuses the overlap. A short retry rides it out.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = await call();
                return result.IsSuccess && result.Data is not null
                    ? ApiResponse<T>.Ok(result.Data)
                    : ApiResponse<T>.Fail(result.Error ?? $"Failed to {what}");
            }
            catch (InvalidOperationException ex) when (attempt < 4 && ex.Message.Contains("second operation", StringComparison.Ordinal))
            {
                await Task.Delay(250 * attempt);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Billing: failed to {What}", what);
                return ApiResponse<T>.Fail($"Failed to {what}");
            }
        }
    }

    public Task<ApiResponse<CRMS.Application.Billing.Queries.BillingDashboardDto>> GetBillingDashboardAsync(DateTime month, CRMS.Domain.Aggregates.Billing.BillingFlow? flow, bool includeCost)
        => Billing("load the billing dashboard", () => _sp.GetRequiredService<CRMS.Application.Billing.Queries.GetBillingDashboardHandler>()
            .Handle(new CRMS.Application.Billing.Queries.GetBillingDashboardQuery(month, flow, includeCost), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Queries.BillingUsagePageDto>> SearchBillingUsageAsync(CRMS.Domain.Interfaces.BillingUsageSearch search, bool includeCost)
        => Billing("load the charges", () => _sp.GetRequiredService<CRMS.Application.Billing.Queries.SearchBillingUsageHandler>()
            .Handle(new CRMS.Application.Billing.Queries.SearchBillingUsageQuery(search, includeCost), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Queries.BillingLoanPageDto>> GetBillingLoansAsync(
        DateTime? month, CRMS.Domain.Aggregates.Billing.BillingFlow? flow, CRMS.Domain.Aggregates.Billing.BillingLoanOutcome? outcome, string? search, int page, int pageSize, bool includeCost)
        => Billing("load the loans", () => _sp.GetRequiredService<CRMS.Application.Billing.Queries.GetBillingLoansHandler>()
            .Handle(new CRMS.Application.Billing.Queries.GetBillingLoansQuery(month, flow, outcome, search, page, pageSize, includeCost), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Queries.BillingRateSheetDto>> GetBillingRatesAsync(bool includeCost)
        => Billing("load the price list", () => _sp.GetRequiredService<CRMS.Application.Billing.Queries.GetBillingRatesHandler>()
            .Handle(new CRMS.Application.Billing.Queries.GetBillingRatesQuery(includeCost), CancellationToken.None));

    public async Task<ApiResponse> SetBillingRateAsync(string item, CRMS.Domain.Aggregates.Billing.BillingFlow? flow, DateTime effectiveFromMonth, decimal unitPrice, decimal unitCost, string? note, Guid actorUserId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Billing.Commands.SetBillingRateHandler>();
            var result = await handler.Handle(new CRMS.Application.Billing.Commands.SetBillingRateCommand(item, flow, effectiveFromMonth, unitPrice, unitCost, note, actorUserId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The price could not be saved.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Billing: failed to set the rate for {Item}", item);
            return ApiResponse.Fail("The price could not be saved.");
        }
    }

    public Task<ApiResponse<(IReadOnlyList<CRMS.Application.Billing.Queries.BillingManagerDto> Managers, CRMS.Application.Billing.Queries.BillingLedgerStatusDto Ledger)>> GetBillingAccessAsync()
        => Billing("load billing access", () => _sp.GetRequiredService<CRMS.Application.Billing.Queries.GetBillingAccessHandler>()
            .Handle(new CRMS.Application.Billing.Queries.GetBillingAccessQuery(), CancellationToken.None));

    public Task<ApiResponse<string>> AddBillingManagerAsync(string email, string firstName, string lastName, string resetUrlBase, Guid actorUserId)
        => Billing("add the Billing Manager", () => _sp.GetRequiredService<CRMS.Application.Billing.Commands.AddBillingManagerHandler>()
            .Handle(new CRMS.Application.Billing.Commands.AddBillingManagerCommand(email, firstName, lastName, resetUrlBase, actorUserId), CancellationToken.None));

    public Task<ApiResponse<string>> RemoveBillingManagerAsync(Guid userId, Guid actorUserId)
        => Billing("remove the Billing Manager", () => _sp.GetRequiredService<CRMS.Application.Billing.Commands.RemoveBillingManagerHandler>()
            .Handle(new CRMS.Application.Billing.Commands.RemoveBillingManagerCommand(userId, actorUserId), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Commands.BillingSyncResultDto>> SyncBillingLoanEventsAsync()
        => Billing("refresh the loan events", () => _sp.GetRequiredService<CRMS.Application.Billing.Commands.SyncBillingLoanEventsHandler>()
            .Handle(new CRMS.Application.Billing.Commands.SyncBillingLoanEventsCommand(), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Commands.BillingBackfillResultDto>> RunBillingBackfillAsync(bool dryRun, Guid actorUserId)
        => Billing("rebuild history", () => _sp.GetRequiredService<CRMS.Application.Billing.Commands.RunBillingBackfillHandler>()
            .Handle(new CRMS.Application.Billing.Commands.RunBillingBackfillCommand(dryRun, actorUserId), CancellationToken.None));


    // ── Billing statements ──

    public Task<ApiResponse<CRMS.Application.Billing.Statements.BillingStatementPreviewDto>> PreviewBillingStatementAsync(DateTime month, bool includeCost)
        => Billing("preview the statement", () => _sp.GetRequiredService<CRMS.Application.Billing.Statements.PreviewBillingStatementHandler>()
            .Handle(new CRMS.Application.Billing.Statements.PreviewBillingStatementQuery(month, includeCost), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Statements.BillingStatementDto>> IssueBillingStatementAsync(DateTime month, string? notes, Guid actorUserId, string actorName)
        => Billing("issue the statement", () => _sp.GetRequiredService<CRMS.Application.Billing.Statements.IssueBillingStatementHandler>()
            .Handle(new CRMS.Application.Billing.Statements.IssueBillingStatementCommand(month, notes, actorUserId, actorName), CancellationToken.None));

    public Task<ApiResponse<IReadOnlyList<CRMS.Application.Billing.Statements.BillingStatementSummaryDto>>> GetBillingStatementsAsync()
        => Billing("load the statements", () => _sp.GetRequiredService<CRMS.Application.Billing.Statements.GetBillingStatementsHandler>()
            .Handle(new CRMS.Application.Billing.Statements.GetBillingStatementsQuery(), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Statements.BillingStatementDto>> GetBillingStatementAsync(Guid id, bool includeCost)
        => Billing("load the statement", () => _sp.GetRequiredService<CRMS.Application.Billing.Statements.GetBillingStatementHandler>()
            .Handle(new CRMS.Application.Billing.Statements.GetBillingStatementQuery(id, includeCost), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Statements.BillingStatementFile>> ExportBillingStatementAsync(Guid id, string format)
        => Billing("export the statement", () => _sp.GetRequiredService<CRMS.Application.Billing.Statements.ExportBillingStatementHandler>()
            .Handle(new CRMS.Application.Billing.Statements.ExportBillingStatementQuery(id, format), CancellationToken.None));

    public async Task<ApiResponse> MarkBillingStatementPaidAsync(Guid id, DateTime paidOn, string? reference, string? note, Guid actorUserId, string actorName)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Billing.Statements.MarkBillingStatementPaidHandler>();
            var result = await handler.Handle(new CRMS.Application.Billing.Statements.MarkBillingStatementPaidCommand(id, paidOn, reference, note, actorUserId, actorName), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The statement could not be marked paid.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Billing: failed to mark statement {Id} paid", id);
            return ApiResponse.Fail("The statement could not be marked paid.");
        }
    }

    public Task<ApiResponse<string>> VoidBillingStatementAsync(Guid id, string reason, Guid actorUserId, string actorName)
        => Billing("void the statement", () => _sp.GetRequiredService<CRMS.Application.Billing.Statements.VoidBillingStatementHandler>()
            .Handle(new CRMS.Application.Billing.Statements.VoidBillingStatementCommand(id, reason, actorUserId, actorName), CancellationToken.None));


    // ── Billing alerts ──

    public Task<ApiResponse<IReadOnlyList<CRMS.Application.Billing.Alerts.BillingAlertDto>>> GetBillingAlertsAsync(bool includeHistory)
        => Billing("load the alerts", () => _sp.GetRequiredService<CRMS.Application.Billing.Alerts.GetBillingAlertsHandler>()
            .Handle(new CRMS.Application.Billing.Alerts.GetBillingAlertsQuery(includeHistory), CancellationToken.None));

    public Task<ApiResponse<CRMS.Application.Billing.Alerts.BillingAlertRunResultDto>> RunBillingAlertChecksAsync(Guid actorUserId)
        => Billing("run the billing checks", () => _sp.GetRequiredService<CRMS.Application.Billing.Alerts.RunBillingAlertChecksHandler>()
            .Handle(new CRMS.Application.Billing.Alerts.RunBillingAlertChecksCommand(actorUserId), CancellationToken.None));

    public async Task<ApiResponse> ActOnBillingAlertAsync(Guid id, string action, Guid actorUserId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Billing.Alerts.ActOnBillingAlertHandler>();
            var result = await handler.Handle(new CRMS.Application.Billing.Alerts.ActOnBillingAlertCommand(id, action, actorUserId), CancellationToken.None);
            return result.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(result.Error ?? "The alert could not be updated.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Billing: failed to {Action} alert {Id}", action, id);
            return ApiResponse.Fail("The alert could not be updated.");
        }
    }

    // ── Loan servicing (CRMS-LR-003): the facility a case booked, and whether it may be booked ──────

    /// <summary>The case's facility (latest cycle unless one is given); null when none is recorded.</summary>
    public async Task<CRMS.Application.Servicing.CreditFacilityDto?> GetCreditFacilityAsync(
        CRMS.Domain.Enums.FacilityTrack track, Guid sourceId, int? cycle = null)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Servicing.GetFacilityByTrackSourceHandler>();
            var result = await handler.Handle(new CRMS.Application.Servicing.GetFacilityByTrackSourceQuery(track, sourceId, cycle), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading the {Track} facility for {SourceId}", track, sourceId);
            return null;
        }
    }

    public async Task<CRMS.Application.Servicing.FacilityBookingReadinessDto?> GetFacilityBookingReadinessAsync(
        CRMS.Domain.Enums.FacilityTrack track, Guid sourceId)
    {
        try
        {
            var handler = _sp.GetRequiredService<CRMS.Application.Servicing.GetFacilityBookingReadinessHandler>();
            var result = await handler.Handle(new CRMS.Application.Servicing.GetFacilityBookingReadinessQuery(track, sourceId), CancellationToken.None);
            return result.IsSuccess ? result.Data : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking booking readiness for {Track} {SourceId}", track, sourceId);
            return null;
        }
    }
}
