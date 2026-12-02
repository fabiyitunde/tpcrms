using CRMS.Application.Common;
using CRMS.Application.Billing;
using CRMS.Domain.Aggregates.Billing;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Text.Json;

namespace CRMS.Application.CreditBureau.Commands;

/// <summary>
/// Processes all credit checks for a loan application after branch approval.
/// Uses SmartComply API for:
/// - Individual credit checks (directors, signatories, guarantors) via CRC Full report
/// - Business credit check (corporate entity) via CRC Business History
/// - Either falls back to First Central when CRC has no record or fails (see BureauFallback)
/// - Fraud checks for both individuals and business
/// </summary>
public record ProcessLoanCreditChecksCommand(
    Guid LoanApplicationId,
    Guid SystemUserId,
    bool ForceRefresh = false
) : IRequest<ApplicationResult<CreditCheckBatchResultDto>>;

public record CreditCheckBatchResultDto(
    Guid LoanApplicationId,
    int TotalChecks,
    int Successful,
    int Failed,
    int NotFound,
    List<IndividualCreditCheckResultDto> IndividualResults,
    BusinessCreditCheckResultDto? BusinessResult
);

public enum CreditCheckFailureReason
{
    None,
    NotFound,       // Subject not found in credit bureau
    Failed,         // API error, timeout, etc.
    InternalError   // Unexpected error
}

public record IndividualCreditCheckResultDto(
    Guid PartyId,
    string PartyName,
    string PartyType,
    string? BVN,
    bool Success,
    Guid? BureauReportId,
    int? CreditScore,
    string? ScoreGrade,
    bool HasCreditIssues,
    int? FraudRiskScore,
    string? FraudRecommendation,
    string? ErrorMessage,
    CreditCheckFailureReason FailureReason = CreditCheckFailureReason.None
);

public record BusinessCreditCheckResultDto(
    string? RegistrationNumber,
    string BusinessName,
    bool Success,
    Guid? BureauReportId,
    int TotalLoans,
    int ActiveLoans,
    int DelinquentFacilities,
    decimal TotalOutstanding,
    decimal TotalOverdue,
    bool HasCreditIssues,
    int? FraudRiskScore,
    string? FraudRecommendation,
    string? ErrorMessage,
    CreditCheckFailureReason FailureReason = CreditCheckFailureReason.None,
    bool WasSkipped = false,
    string? SkipReason = null
);

public class ProcessLoanCreditChecksHandler : IRequestHandler<ProcessLoanCreditChecksCommand, ApplicationResult<CreditCheckBatchResultDto>>
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();

    private readonly ILoanApplicationRepository _loanAppRepository;
    private readonly IGuarantorRepository _guarantorRepository;
    private readonly ICollateralRepository _collateralRepository;
    private readonly IBureauReportRepository _bureauReportRepository;
    private readonly ISmartComplyProvider _smartComplyProvider;
    private readonly BureauCheckRunner _bureauChecks;
    private readonly IWorkflowInstanceRepository _workflowInstanceRepository;
    private readonly WorkflowService _workflowService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<ProcessLoanCreditChecksHandler> _logger;

    public ProcessLoanCreditChecksHandler(
        ILoanApplicationRepository loanAppRepository,
        IGuarantorRepository guarantorRepository,
        ICollateralRepository collateralRepository,
        IBureauReportRepository bureauReportRepository,
        ISmartComplyProvider smartComplyProvider,
        BureauCheckRunner bureauChecks,
        IWorkflowInstanceRepository workflowInstanceRepository,
        WorkflowService workflowService,
        IUnitOfWork unitOfWork,
        ILogger<ProcessLoanCreditChecksHandler> logger)
    {
        _loanAppRepository = loanAppRepository;
        _guarantorRepository = guarantorRepository;
        _collateralRepository = collateralRepository;
        _bureauReportRepository = bureauReportRepository;
        _smartComplyProvider = smartComplyProvider;
        _bureauChecks = bureauChecks;
        _workflowInstanceRepository = workflowInstanceRepository;
        _workflowService = workflowService;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task<ApplicationResult<CreditCheckBatchResultDto>> Handle(ProcessLoanCreditChecksCommand request, CancellationToken ct = default)
    {
        var semaphore = _locks.GetOrAdd(request.LoanApplicationId, _ => new SemaphoreSlim(1, 1));
        if (!await semaphore.WaitAsync(TimeSpan.Zero, ct))
            return ApplicationResult<CreditCheckBatchResultDto>.Failure("Credit checks are already being processed for this application");

        try
        {
            return await HandleInternal(request, ct);
        }
        finally
        {
            semaphore.Release();
            _locks.TryRemove(request.LoanApplicationId, out _);
        }
    }

    private async Task<ApplicationResult<CreditCheckBatchResultDto>> HandleInternal(ProcessLoanCreditChecksCommand request, CancellationToken ct)
    {
        var loanApp = await _loanAppRepository.GetByIdWithPartiesAsync(request.LoanApplicationId, ct);
        if (loanApp == null)
            return ApplicationResult<CreditCheckBatchResultDto>.Failure("Loan application not found");
        using var _billing = BillingContext.Begin(BillingFlow.Corporate, loanApp.Id, loanApp.ApplicationNumber, "Applicant", request.SystemUserId);

        if (loanApp.Status != LoanApplicationStatus.BranchApproved
            && loanApp.Status != LoanApplicationStatus.CreditAnalysis
            && loanApp.Status != LoanApplicationStatus.CreditReview)
            return ApplicationResult<CreditCheckBatchResultDto>.Failure($"Loan must be in BranchApproved, CreditAnalysis, or CreditReview status to run credit checks. Current: {loanApp.Status}");

        // Idempotency check: If all credit checks are already completed with no retryable or missing reports, return early.
        // Retryable = Failed, ConsentRequired, Completed without a bureau score (IsScoreMissing), or NotFound.
        // NotFound is retryable because the BVN may have been corrected since the last run.
        // Missing = a party with a BVN has no bureau report at all (e.g. skipped due to duplicate BVN on the original run,
        //           then BVN corrected in DB), or a business with an RC number has no business report.
        // ForceRefresh bypasses this entirely so all checks are re-run from scratch.
        if (!request.ForceRefresh && loanApp.AllCreditChecksCompleted)
        {
            var existingReports = await _bureauReportRepository.GetByLoanApplicationIdAsync(request.LoanApplicationId, ct);
            var hasRetryable = existingReports.Any(r =>
                r.Status == BureauReportStatus.Failed ||
                r.Status == BureauReportStatus.ConsentRequired ||
                r.Status == BureauReportStatus.NotFound ||
                IsStuck(r) ||
                r.IsScoreMissing);

            // Also detect parties whose bureau report is completely absent (no record at all in the DB).
            // This handles the case where a party was silently skipped on the original run (e.g. duplicate BVN)
            // and their BVN was subsequently corrected.
            var reportedBvns = existingReports
                .Where(r => !string.IsNullOrEmpty(r.BVN))
                .Select(r => r.BVN!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var uniquePartyBvns = loanApp.Parties
                .Where(p => !string.IsNullOrEmpty(p.BVN))
                .Select(p => p.BVN!)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            // Guarantors count too: one added after the first run, with no report yet, used to be
            // missed here, so the button returned at once and did nothing.
            var guarantorBvns = (await _guarantorRepository.GetByLoanApplicationIdAsync(request.LoanApplicationId, ct))
                .Where(gr => !string.IsNullOrEmpty(gr.BVN) && gr.Status != GuarantorStatus.Rejected)
                .Select(gr => gr.BVN!);
            var hasMissingIndividualReport = uniquePartyBvns.Concat(guarantorBvns).Any(bvn => !reportedBvns.Contains(bvn));
            var hasMissingBusinessReport = !string.IsNullOrEmpty(loanApp.RegistrationNumber) &&
                !existingReports.Any(r => r.SubjectType == SubjectType.Business);

            if (!hasRetryable && !hasMissingIndividualReport && !hasMissingBusinessReport)
            {
                return ApplicationResult<CreditCheckBatchResultDto>.Success(new CreditCheckBatchResultDto(
                request.LoanApplicationId,
                loanApp.TotalCreditChecksRequired,
                existingReports.Count(r => r.Status == BureauReportStatus.Completed),
                existingReports.Count(r => r.Status == BureauReportStatus.Failed),
                existingReports.Count(r => r.Status == BureauReportStatus.NotFound),
                existingReports.Where(r => r.SubjectType == SubjectType.Individual).Select(r => new IndividualCreditCheckResultDto(
                    r.PartyId ?? Guid.Empty, r.SubjectName, r.PartyType ?? "Unknown", r.BVN, r.Status == BureauReportStatus.Completed, r.Id,
                    r.CreditScore, r.ScoreGrade, r.DelinquentFacilities > 0, r.FraudRiskScore, r.FraudRecommendation, r.ErrorMessage
                )).ToList(),
                existingReports.Where(r => r.SubjectType == SubjectType.Business).Select(r => new BusinessCreditCheckResultDto(
                    r.TaxId, r.SubjectName, r.Status == BureauReportStatus.Completed, r.Id,
                    r.TotalAccounts, r.ActiveLoans, r.DelinquentFacilities, r.TotalOutstandingBalance, r.TotalOverdue,
                    r.DelinquentFacilities > 0, r.FraudRiskScore, r.FraudRecommendation, r.ErrorMessage
                )).FirstOrDefault()
                ));
            }
            // Has retryable or missing reports — fall through to process them below
        }

        // Get existing bureau reports to avoid duplicates.
        // Only Completed-with-real-score reports are terminal (kept and skipped).
        // Failed, ConsentRequired, NotFound, and Completed-without-a-score reports are retryable:
        //   we delete them before processing so the retry creates a fresh record without duplicates.
        //   RecordCreditCheckCompleted was already called for them in the original run, so we track
        //   their BVNs in alreadyCountedBvns to avoid double-incrementing on retry.
        var existingBureauReports = await _bureauReportRepository.GetByLoanApplicationIdAsync(request.LoanApplicationId, ct);

        bool creditChecksAlreadyFullyCounted;
        HashSet<string> alreadyCountedBvns;
        bool alreadyCountedBusiness;

        if (request.ForceRefresh)
        {
            // Delete ALL existing reports — wipe the slate completely
            foreach (var report in existingBureauReports)
                _bureauReportRepository.Delete(report);

            // Reset the counter so RecordCreditCheckCompleted tracks progress correctly in the new run
            loanApp.ResetCreditCheckProgress(request.SystemUserId);

            // Treat everything as unprocessed
            creditChecksAlreadyFullyCounted = false;
            alreadyCountedBvns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            alreadyCountedBusiness = false;
        }
        else
        {
            // Track BVNs/business whose retryable reports we are about to delete.
            // RecordCreditCheckCompleted was already called for all of them in the original run.
            // Only skip the re-increment if AllCreditChecksCompleted is already TRUE in the DB;
            // if it is false (e.g. a prior SaveChangesAsync failure left Completed=0), we must
            // still call RecordCreditCheckCompleted so the counter reaches TotalCreditChecksRequired.
            creditChecksAlreadyFullyCounted = loanApp.AllCreditChecksCompleted;
            alreadyCountedBvns = existingBureauReports
                .Where(r => !string.IsNullOrEmpty(r.BVN) && (
                    r.Status == BureauReportStatus.Failed ||
                    r.Status == BureauReportStatus.ConsentRequired ||
                    r.Status == BureauReportStatus.NotFound ||
                    IsStuck(r) ||
                    r.IsScoreMissing))
                .Select(r => r.BVN!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            alreadyCountedBusiness = existingBureauReports
                .Any(r => r.SubjectType == SubjectType.Business && (
                    r.Status == BureauReportStatus.Failed ||
                    r.Status == BureauReportStatus.ConsentRequired ||
                    r.Status == BureauReportStatus.NotFound ||
                    IsStuck(r) ||
                    r.IsScoreMissing));

            // Delete retryable reports: Failed, ConsentRequired, NotFound, and Completed without a bureau score.
            // NotFound is retryable — the party's BVN may have been corrected since the last run.
            // A missing score means the report was fetched but the score call failed or returned 0 on that run.
            // Completed reports with a real score are kept — no need to re-call the API.
            foreach (var retryableReport in existingBureauReports.Where(r =>
                r.Status == BureauReportStatus.Failed ||
                r.Status == BureauReportStatus.ConsentRequired ||
                r.Status == BureauReportStatus.NotFound ||
                IsStuck(r) ||
                r.IsScoreMissing))
                _bureauReportRepository.Delete(retryableReport);
        }

        // "Done" BVNs are only those with a real bureau score — these are kept and skipped.
        // NotFound reports are now retryable (deleted above) so their BVNs are NOT added to this skip set,
        // ensuring the party is re-processed with whatever BVN the guarantor record currently holds.
        var existingBvns = request.ForceRefresh
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : existingBureauReports
                .Where(r => !string.IsNullOrEmpty(r.BVN) &&
                            r.Status == BureauReportStatus.Completed && !r.IsScoreMissing)
                .Select(r => r.BVN!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasExistingBusinessReport = !request.ForceRefresh && existingBureauReports.Any(r =>
            r.SubjectType == SubjectType.Business &&
            r.Status == BureauReportStatus.Completed && !r.IsScoreMissing);

        // Get all parties (directors, signatories) from loan application.
        // Deduplicate by BVN — a person can appear as both Director and Signatory (same BVN),
        // but they only need one bureau check.
        var partiesWithBVN = loanApp.Parties
            .Where(p => !string.IsNullOrEmpty(p.BVN))
            .GroupBy(p => p.BVN!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        // Get guarantors for this loan
        var guarantors = await _guarantorRepository.GetByLoanApplicationIdAsync(request.LoanApplicationId, ct);
        var guarantorsWithBVN = guarantors
            .Where(g => !string.IsNullOrEmpty(g.BVN) && g.Status != GuarantorStatus.Rejected)
            .ToList();

        // Log guarantors who are excluded from credit checks so data issues can be diagnosed
        foreach (var skipped in guarantors.Where(g => string.IsNullOrEmpty(g.BVN) && g.Status != GuarantorStatus.Rejected))
            _logger.LogWarning("Guarantor {Name} (Id={Id}) has no BVN — skipping credit check", skipped.FullName, skipped.Id);
        foreach (var rejected in guarantors.Where(g => g.Status == GuarantorStatus.Rejected))
            _logger.LogInformation("Guarantor {Name} (Id={Id}) is Rejected — skipping credit check", rejected.FullName, rejected.Id);

        // Get collateral data for fraud checks (total value of approved collateral)
        var collaterals = await _collateralRepository.GetByLoanApplicationIdAsync(request.LoanApplicationId, ct);
        var approvedCollaterals = collaterals.Where(c => c.Status == CollateralStatus.Approved || c.Status == CollateralStatus.Valued).ToList();
        var hasCollateral = approvedCollaterals.Count > 0;
        var totalCollateralValue = approvedCollaterals.Sum(c => 
            (c.AcceptableValue?.Amount ?? c.ForcedSaleValue?.Amount ?? c.MarketValue?.Amount ?? 0));

        // Calculate total checks: individuals + business (if RC number exists)
        var hasBusinessCheck = !string.IsNullOrEmpty(loanApp.RegistrationNumber);
        var totalChecks = partiesWithBVN.Count + guarantorsWithBVN.Count + (hasBusinessCheck ? 1 : 0);

        if (totalChecks == 0)
            return ApplicationResult<CreditCheckBatchResultDto>.Failure("No parties with BVN found for credit checks");

        // Start credit analysis on loan application
        if (loanApp.Status == LoanApplicationStatus.BranchApproved)
        {
            var startResult = loanApp.StartCreditAnalysis(totalChecks, request.SystemUserId);
            if (startResult.IsFailure)
                return ApplicationResult<CreditCheckBatchResultDto>.Failure(startResult.Error);

            // Sync the workflow instance to CreditAnalysis so the auto-transition handler
            // can fire correctly when all checks complete.
            var workflowInstance = await _workflowInstanceRepository.GetByLoanApplicationIdAsync(loanApp.Id, ct);
            if (workflowInstance != null && workflowInstance.CurrentStatus == LoanApplicationStatus.BranchApproved)
            {
                var wfResult = await _workflowService.TransitionAsync(
                    workflowInstance.Id,
                    LoanApplicationStatus.CreditAnalysis,
                    WorkflowAction.MoveToNextStage,
                    SystemConstants.SystemUserId,
                    Roles.SystemAdmin,
                    "System: Credit analysis initiated",
                    ct);

                if (wfResult.IsFailure)
                    _logger.LogWarning("Could not sync workflow to CreditAnalysis for loan {LoanId}: {Error}",
                        loanApp.Id, wfResult.Error);
            }
        }
        else if (loanApp.Status == LoanApplicationStatus.CreditReview)
        {
            // New streamlined flow: already in CreditReview, initialize credit check counter
            // without changing status (stays in CreditReview while checks run)
            if (loanApp.TotalCreditChecksRequired == 0 || request.ForceRefresh)
            {
                var initResult = loanApp.InitializeCreditChecksForReview(totalChecks, request.SystemUserId);
                if (initResult.IsFailure)
                    return ApplicationResult<CreditCheckBatchResultDto>.Failure(initResult.Error);
            }
        }
        else if (loanApp.Status == LoanApplicationStatus.CreditAnalysis)
        {
            // Validate that we're not trying to process more checks than originally required
            // This prevents issues if parties/guarantors were added after credit analysis started
            if (totalChecks > loanApp.TotalCreditChecksRequired)
            {
                _logger.LogWarning(
                    "Credit check count mismatch for loan {LoanApplicationId}: current={CurrentCount}, original={OriginalCount}. " +
                    "Parties may have been added after credit analysis started.",
                    loanApp.Id, totalChecks, loanApp.TotalCreditChecksRequired);
                
                // Only process up to the original count to prevent double-triggering AllCreditChecksCompletedEvent
                // New parties added after credit analysis started will need manual handling
            }
        }

        var individualResults = new List<IndividualCreditCheckResultDto>();
        var successful = 0;
        var failed = 0;
        var notFound = 0;

        // Process loan application parties (directors, signatories)
        foreach (var party in partiesWithBVN)
        {
            // Skip if already processed (idempotency)
            if (existingBvns.Contains(party.BVN!))
            {
                var existing = existingBureauReports.First(r => r.BVN == party.BVN);
                var existingFailureReason = existing.Status switch
                {
                    BureauReportStatus.NotFound => CreditCheckFailureReason.NotFound,
                    BureauReportStatus.Failed => CreditCheckFailureReason.Failed,
                    _ => CreditCheckFailureReason.None
                };
                individualResults.Add(new IndividualCreditCheckResultDto(
                    party.Id, party.FullName, party.PartyType.ToString(), party.BVN,
                    existing.Status == BureauReportStatus.Completed, existing.Id,
                    existing.CreditScore, existing.ScoreGrade, existing.DelinquentFacilities > 0,
                    existing.FraudRiskScore, existing.FraudRecommendation, existing.ErrorMessage,
                    existingFailureReason
                ));
                if (existing.Status == BureauReportStatus.Completed) successful++;
                else if (existing.Status == BureauReportStatus.NotFound) notFound++;
                else failed++;
                continue; // Skip RecordCreditCheckCompleted - already counted
            }

            var result = await ProcessIndividualCreditCheck(
                loanApp,
                party.Id,
                party.FullName,
                party.PartyType.ToString(),
                party.BVN!,
                request.SystemUserId,
                hasCollateral,
                totalCollateralValue,
                ct
            );

            individualResults.Add(result);
            if (result.Success) successful++;
            else if (result.FailureReason == CreditCheckFailureReason.NotFound) notFound++;
            else failed++;

            if (!(creditChecksAlreadyFullyCounted && alreadyCountedBvns.Contains(party.BVN!)))
            {
                var recordResult = loanApp.RecordCreditCheckCompleted(request.SystemUserId);
                if (recordResult.IsFailure)
                    return ApplicationResult<CreditCheckBatchResultDto>.Failure($"Failed to record credit check completion: {recordResult.Error}");
            }
        }

        // Process guarantors
        foreach (var guarantor in guarantorsWithBVN)
        {
            // Skip if already processed (idempotency)
            if (existingBvns.Contains(guarantor.BVN!))
            {
                var existing = existingBureauReports.First(r => r.BVN == guarantor.BVN);
                var existingFailureReason = existing.Status switch
                {
                    BureauReportStatus.NotFound => CreditCheckFailureReason.NotFound,
                    BureauReportStatus.Failed => CreditCheckFailureReason.Failed,
                    _ => CreditCheckFailureReason.None
                };
                individualResults.Add(new IndividualCreditCheckResultDto(
                    guarantor.Id, guarantor.FullName, "Guarantor", guarantor.BVN,
                    existing.Status == BureauReportStatus.Completed, existing.Id,
                    existing.CreditScore, existing.ScoreGrade, existing.DelinquentFacilities > 0,
                    existing.FraudRiskScore, existing.FraudRecommendation, existing.ErrorMessage,
                    existingFailureReason
                ));
                if (existing.Status == BureauReportStatus.Completed) successful++;
                else if (existing.Status == BureauReportStatus.NotFound) notFound++;
                else failed++;
                continue; // Skip RecordCreditCheckCompleted - already counted
            }

            var result = await ProcessIndividualCreditCheck(
                loanApp,
                guarantor.Id,
                guarantor.FullName,
                "Guarantor",
                guarantor.BVN!,
                request.SystemUserId,
                hasCollateral,
                totalCollateralValue,
                ct,
                guarantor
            );

            individualResults.Add(result);
            if (result.Success) successful++;
            else if (result.FailureReason == CreditCheckFailureReason.NotFound) notFound++;
            else failed++;

            if (!(creditChecksAlreadyFullyCounted && alreadyCountedBvns.Contains(guarantor.BVN!)))
            {
                var recordResult = loanApp.RecordCreditCheckCompleted(request.SystemUserId);
                if (recordResult.IsFailure)
                    return ApplicationResult<CreditCheckBatchResultDto>.Failure($"Failed to record credit check completion: {recordResult.Error}");
            }
        }

        // Process business credit check if RC number exists
        BusinessCreditCheckResultDto? businessResult = null;
        if (!hasBusinessCheck)
        {
            // Create a skipped result to explain why no business check was performed
            businessResult = new BusinessCreditCheckResultDto(
                null, loanApp.CustomerName, false, null, 0, 0, 0, 0, 0, false, null, null, null,
                WasSkipped: true,
                SkipReason: "No RC (Registration) number available. Core banking did not return a registration number for this corporate customer."
            );
        }
        else
        {
            // Skip if already processed (idempotency)
            if (hasExistingBusinessReport)
            {
                var existing = existingBureauReports.First(r => r.SubjectType == SubjectType.Business);
                var existingFailureReason = existing.Status switch
                {
                    BureauReportStatus.NotFound => CreditCheckFailureReason.NotFound,
                    BureauReportStatus.Failed => CreditCheckFailureReason.Failed,
                    _ => CreditCheckFailureReason.None
                };
                businessResult = new BusinessCreditCheckResultDto(
                    existing.TaxId, existing.SubjectName, existing.Status == BureauReportStatus.Completed, existing.Id,
                    existing.TotalAccounts, existing.ActiveLoans, existing.DelinquentFacilities,
                    existing.TotalOutstandingBalance, existing.TotalOverdue, existing.DelinquentFacilities > 0,
                    existing.FraudRiskScore, existing.FraudRecommendation, existing.ErrorMessage,
                    existingFailureReason
                );
                if (existing.Status == BureauReportStatus.Completed) successful++;
                else if (existing.Status == BureauReportStatus.NotFound) notFound++;
                else failed++;
                // Skip RecordCreditCheckCompleted - already counted
            }
            else
            {
                businessResult = await ProcessBusinessCreditCheck(
                    loanApp,
                    request.SystemUserId,
                    hasCollateral,
                    totalCollateralValue,
                    ct
                );

                if (businessResult.Success) successful++;
                else if (businessResult.FailureReason == CreditCheckFailureReason.NotFound) notFound++;
                else failed++;

                if (!(creditChecksAlreadyFullyCounted && alreadyCountedBusiness))
                {
                    var recordResult = loanApp.RecordCreditCheckCompleted(request.SystemUserId);
                    if (recordResult.IsFailure)
                        return ApplicationResult<CreditCheckBatchResultDto>.Failure($"Failed to record credit check completion: {recordResult.Error}");
                }
            }
        }

        // Save all changes
        _loanAppRepository.Update(loanApp);
        await _unitOfWork.SaveChangesAsync(ct);

        return ApplicationResult<CreditCheckBatchResultDto>.Success(new CreditCheckBatchResultDto(
            request.LoanApplicationId,
            totalChecks,
            successful,
            failed,
            notFound,
            individualResults,
            businessResult
        ));
    }

    private async Task<IndividualCreditCheckResultDto> ProcessIndividualCreditCheck(
        Domain.Aggregates.LoanApplication.LoanApplication loanApp,
        Guid partyId,
        string partyName,
        string partyType,
        string bvn,
        Guid systemUserId,
        bool hasCollateral,
        decimal totalCollateralValue,
        CancellationToken ct,
        Domain.Aggregates.Guarantor.Guarantor? guarantor = null)
    {
        using var _subject = BillingContext.Subject(partyType);
        try
        {
            var bureauReportResult = BureauReport.Create(
                CreditBureauProvider.SmartComply,
                SubjectType.Individual,
                partyName,
                bvn,
                systemUserId,
                loanApp.Id,
                taxId: null,
                partyId: partyId,
                partyType: partyType
            );

            if (bureauReportResult.IsFailure)
            {
                return new IndividualCreditCheckResultDto(
                    partyId, partyName, partyType, bvn, false, null, null, null, false, null, null,
                    $"Failed to create report: {bureauReportResult.Error}",
                    CreditCheckFailureReason.InternalError
                );
            }

            var bureauReport = bureauReportResult.Value;
            bureauReport.MarkProcessing();

            // One bureau check: SmartComply's consolidated call (every bureau at once) or, with the
            // switch off, the older CRC-first chain. Either way the report comes back Completed, or
            // marked not found or failed, with the score and account rows already on it.
            var outcome = await _bureauChecks.RunIndividualAsync(bureauReport, bvn, ct);
            if (!outcome.Succeeded)
            {
                var failureReason = outcome.NotFound ? CreditCheckFailureReason.NotFound : CreditCheckFailureReason.Failed;
                var errorMessage = outcome.NotFound
                    ? "Subject not found in credit bureau"
                    : $"Credit report retrieval failed: {outcome.Error}";

                await _bureauReportRepository.AddAsync(bureauReport, ct);

                return new IndividualCreditCheckResultDto(
                    partyId, partyName, partyType, bvn, false, bureauReport.Id, null, null, false, null, null,
                    errorMessage, failureReason
                );
            }

            var report = outcome.Subject;
            var creditScore = bureauReport.CreditScore;
            var scoreGrade = bureauReport.ScoreGrade ?? BureauReport.ScoreUnavailableGrade;
            var hasCreditIssues = outcome.HasCreditIssues;

            // Run fraud check before persisting
            int? fraudRiskScore = null;
            string? fraudRecommendation = null;
            
            try
            {
                // Skip fraud check if DOB is not available (required by API, fake values would skew score)
                if (string.IsNullOrEmpty(report.DateOfBirth))
                {
                    _logger.LogWarning("Skipping individual fraud check for BVN {BvnSuffix}: Date of birth not available in credit report",
                        bvn.Length >= 4 ? $"****{bvn[^4..]}" : "****");
                }
                else
                {
                    var fraudRequest = new SmartComplyIndividualLoanRequest(
                        FirstName: GetFirstName(partyName),
                        LastName: GetLastName(partyName),
                        OtherName: GetOtherNames(partyName),
                        DateOfBirth: report.DateOfBirth,
                        Gender: report.Gender ?? "Male",
                        Country: "Nigeria",
                        City: null,
                        CurrentAddress: report.Address,
                        Bvn: bvn,
                        PhoneNumber: report.Phone,
                        EmailAddress: report.Email,
                        EmploymentType: null,
                        JobRole: null,
                        EmployerName: null,
                        AnnualIncome: 0, // Individual income not available from credit report
                        BankName: null,
                        AccountNumber: null, // Individual's personal account not available; don't use corporate account
                        LoanAmountRequested: loanApp.RequestedAmount.Amount,
                        PurposeOfLoan: loanApp.Purpose,
                        LoanRepaymentDurationType: "months",
                        LoanRepaymentDurationValue: loanApp.RequestedTenorMonths,
                        CollateralRequired: hasCollateral,
                        CollateralValue: hasCollateral ? totalCollateralValue : null,
                        RunAmlCheck: false
                    );

                    var fraudResult = await _smartComplyProvider.CheckIndividualLoanFraudAsync(fraudRequest, ct);
                    if (fraudResult.IsSuccess)
                    {
                        fraudRiskScore = fraudResult.Value.FraudRiskScore;
                        fraudRecommendation = fraudResult.Value.Recommendation;
                        
                        // Persist fraud check results to bureau report
                        bureauReport.RecordFraudCheckResults(
                            fraudRiskScore, 
                            fraudRecommendation,
                            JsonSerializer.Serialize(fraudResult.Value));
                    }
                    else
                    {
                        _logger.LogWarning("Individual fraud check failed for BVN {BvnSuffix}: {Error}", 
                            bvn.Length >= 4 ? $"****{bvn[^4..]}" : "****", fraudResult.Error);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw; // Propagate cancellation
            }
            catch (Exception ex)
            {
                // Fraud check is optional, don't fail the whole process - but log it
                _logger.LogError(ex, "Individual fraud check exception for BVN {BvnSuffix} on loan {LoanApplicationId}", 
                    bvn.Length >= 4 ? $"****{bvn[^4..]}" : "****", loanApp.Id);
            }

            // Now persist the bureau report with fraud results included
            await _bureauReportRepository.AddAsync(bureauReport, ct);

            // Update guarantor if applicable
            if (guarantor != null)
            {
                var issuesSummary = hasCreditIssues
                    ? $"Delinquent: {bureauReport.DelinquentFacilities}, Overdue: {bureauReport.TotalOverdue:N0}, Max Days: {bureauReport.MaxDelinquencyDays}"
                    : "No significant issues";

                var existingCount = await _guarantorRepository.GetActiveGuaranteeCountByBVNAsync(bvn, ct);
                var totalExisting = Domain.ValueObjects.Money.Create(bureauReport.TotalOutstandingBalance, "NGN");

                guarantor.RecordCreditCheck(
                    bureauReport.Id, creditScore, scoreGrade,
                    hasCreditIssues, issuesSummary, existingCount, totalExisting
                );
                _guarantorRepository.Update(guarantor);
            }

            return new IndividualCreditCheckResultDto(
                partyId, partyName, partyType, bvn, true, bureauReport.Id,
                creditScore, scoreGrade, hasCreditIssues, fraudRiskScore, fraudRecommendation, null
            );
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation to caller
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during individual credit check for BVN {BvnSuffix} on loan {LoanApplicationId}",
                bvn.Length >= 4 ? $"****{bvn[^4..]}" : "****", loanApp.Id);

            var errorMsg = $"Unexpected error: {ex.Message}";
            var auditReport = BureauReport.Create(
                CreditBureauProvider.SmartComply, SubjectType.Individual,
                partyName, bvn, systemUserId, loanApp.Id, taxId: null, partyId: partyId, partyType: partyType);
            Guid? auditReportId = null;
            if (auditReport.IsSuccess)
            {
                // Recorded as failed with the error, so the card says what happened and the next
                // run of the checks retries it (a report left Pending was never retried).
                auditReport.Value.MarkFailed(errorMsg);
                await _bureauReportRepository.AddAsync(auditReport.Value, ct);
                auditReportId = auditReport.Value.Id;
            }

            return new IndividualCreditCheckResultDto(
                partyId, partyName, partyType, bvn, false, auditReportId, null, null, false, null, null,
                errorMsg, CreditCheckFailureReason.InternalError
            );
        }
    }

    private async Task<BusinessCreditCheckResultDto> ProcessBusinessCreditCheck(
        Domain.Aggregates.LoanApplication.LoanApplication loanApp,
        Guid systemUserId,
        bool hasCollateral,
        decimal totalCollateralValue,
        CancellationToken ct)
    {
        var rcNumber = loanApp.RegistrationNumber!;
        var businessName = loanApp.CustomerName;
        using var _subject = BillingContext.Subject("Company");

        try
        {
            var bureauReportResult = BureauReport.Create(
                CreditBureauProvider.SmartComply,
                SubjectType.Business,
                businessName,
                null, // No BVN for business
                systemUserId,
                loanApp.Id,
                taxId: rcNumber,
                partyId: null,
                partyType: "Business"
            );

            if (bureauReportResult.IsFailure)
            {
                return new BusinessCreditCheckResultDto(
                    rcNumber, businessName, false, null, 0, 0, 0, 0, 0, false, null, null,
                    $"Failed to create business report: {bureauReportResult.Error}",
                    CreditCheckFailureReason.InternalError
                );
            }

            var bureauReport = bureauReportResult.Value;
            bureauReport.MarkProcessing();

            var outcome = await _bureauChecks.RunBusinessAsync(bureauReport, rcNumber, ct);
            if (!outcome.Succeeded)
            {
                var failureReason = outcome.NotFound ? CreditCheckFailureReason.NotFound : CreditCheckFailureReason.Failed;
                var errorMessage = outcome.NotFound
                    ? "Business not found in credit bureau"
                    : $"Business credit report retrieval failed: {outcome.Error}";

                await _bureauReportRepository.AddAsync(bureauReport, ct);

                return new BusinessCreditCheckResultDto(
                    rcNumber, businessName, false, bureauReport.Id, 0, 0, 0, 0, 0, false, null, null,
                    errorMessage, failureReason
                );
            }

            var report = outcome.Subject;
            var hasCreditIssues = outcome.HasCreditIssues;

            // Run business fraud check before persisting
            int? fraudRiskScore = null;
            string? fraudRecommendation = null;

            try
            {
                var fraudRequest = new SmartComplyBusinessLoanRequest(
                    BusinessName: businessName,
                    BusinessAddress: report.Address,
                    RcNumber: rcNumber,
                    City: null,
                    Country: "Nigeria",
                    PhoneNumber: report.Phone,
                    EmailAddress: report.Email,
                    AnnualRevenue: 0, // Business revenue not available from credit report; income=0 handled by mock
                    BankName: null,
                    AccountNumber: loanApp.AccountNumber,
                    LoanAmountRequested: loanApp.RequestedAmount.Amount,
                    PurposeOfLoan: loanApp.Purpose,
                    LoanRepaymentDurationType: "months",
                    LoanRepaymentDurationValue: loanApp.RequestedTenorMonths,
                    CollateralRequired: hasCollateral,
                    CollateralValue: hasCollateral ? totalCollateralValue : null,
                    RunAmlCheck: false
                );

                var fraudResult = await _smartComplyProvider.CheckBusinessLoanFraudAsync(fraudRequest, ct);
                if (fraudResult.IsSuccess)
                {
                    fraudRiskScore = fraudResult.Value.FraudRiskScore;
                    fraudRecommendation = fraudResult.Value.Recommendation;
                    
                    // Persist fraud check results to bureau report
                    bureauReport.RecordFraudCheckResults(
                        fraudRiskScore, 
                        fraudRecommendation,
                        JsonSerializer.Serialize(fraudResult.Value));
                }
                else
                {
                    _logger.LogWarning("Business fraud check failed for RC {RcNumber}: {Error}", rcNumber, fraudResult.Error);
                }
            }
            catch (OperationCanceledException)
            {
                throw; // Propagate cancellation
            }
            catch (Exception ex)
            {
                // Fraud check is optional, don't fail the whole process - but log it
                _logger.LogError(ex, "Business fraud check exception for RC {RcNumber} on loan {LoanApplicationId}", 
                    rcNumber, loanApp.Id);
            }

            // Now persist the bureau report with fraud results included
            await _bureauReportRepository.AddAsync(bureauReport, ct);

            return new BusinessCreditCheckResultDto(
                rcNumber,
                businessName,
                true,
                bureauReport.Id,
                bureauReport.TotalAccounts,
                bureauReport.ActiveLoans,
                bureauReport.DelinquentFacilities,
                bureauReport.TotalOutstandingBalance,
                bureauReport.TotalOverdue,
                hasCreditIssues,
                fraudRiskScore,
                fraudRecommendation,
                null
            );
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation to caller
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during business credit check for RC {RcNumber} on loan {LoanApplicationId}",
                rcNumber, loanApp.Id);

            var errorMsg = $"Unexpected error: {ex.Message}";
            var auditReport = BureauReport.Create(
                CreditBureauProvider.SmartComply, SubjectType.Business,
                businessName, null, systemUserId, loanApp.Id, taxId: rcNumber, partyId: null, partyType: "Business");
            Guid? auditReportId = null;
            if (auditReport.IsSuccess)
            {
                // Recorded as failed with the error, so the card says what happened and the next
                // run of the checks retries it (a report left Pending was never retried).
                auditReport.Value.MarkFailed(errorMsg);
                await _bureauReportRepository.AddAsync(auditReport.Value, ct);
                auditReportId = auditReport.Value.Id;
            }

            return new BusinessCreditCheckResultDto(
                rcNumber, businessName, false, auditReportId, 0, 0, 0, 0, 0, false, null, null,
                errorMsg, CreditCheckFailureReason.InternalError
            );
        }
    }

    /// <summary>A report left Pending or Processing for more than ten minutes: its run never finished.</summary>
    private static bool IsStuck(BureauReport r) =>
        r.Status is BureauReportStatus.Pending or BureauReportStatus.Processing && r.CreatedAt < DateTime.UtcNow.AddMinutes(-10);

    /// <summary>
    /// Extracts first name from full name. For single-token names, returns the name.
    /// </summary>
    private static string GetFirstName(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : fullName;
    }

    /// <summary>
    /// Extracts last name from full name.
    /// - Single token: returns the same name (APIs typically require non-empty last_name)
    /// - Two tokens: returns second token
    /// - Three+ tokens: returns last token (common Nigerian pattern: FIRSTNAME MIDDLENAME SURNAME)
    /// </summary>
    private static string GetLastName(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // For single-token names, return the same value to satisfy API validation
        // This is better than empty string which may fail validation
        return parts.Length > 1 ? parts[^1] : (parts.Length > 0 ? parts[0] : fullName);
    }

    /// <summary>
    /// Extracts middle/other names from full name (tokens between first and last).
    /// Returns null if fewer than 3 tokens.
    /// </summary>
    private static string? GetOtherNames(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2) return null;
        return string.Join(" ", parts.Skip(1).Take(parts.Length - 2));
    }
}
