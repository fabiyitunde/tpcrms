using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.ValueObjects;

namespace CRMS.Domain.Aggregates.LoanApplication;

public class LoanApplication : AggregateRoot
{
    public string ApplicationNumber { get; private set; } = string.Empty;
    public LoanApplicationType Type { get; private set; }
    public LoanApplicationStatus Status { get; private set; }
    
    // Product Reference
    public Guid LoanProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    
    // Customer/Corporate Reference
    public string AccountNumber { get; private set; } = string.Empty;
    public string CustomerId { get; private set; } = string.Empty;
    public string CustomerName { get; private set; } = string.Empty;
    public string? RegistrationNumber { get; private set; } // RC number for corporate loans
    
    // Loan Details
    public Money RequestedAmount { get; private set; } = null!;
    public int RequestedTenorMonths { get; private set; }
    public decimal InterestRatePerAnnum { get; private set; }
    public InterestRateType InterestRateType { get; private set; }
    public string? Purpose { get; private set; }
    
    // Approved Details (filled after approval)
    public Money? ApprovedAmount { get; private set; }
    public int? ApprovedTenorMonths { get; private set; }
    public decimal? ApprovedInterestRate { get; private set; }
    
    // Branch Info
    public Guid? BranchId { get; private set; }
    public Guid InitiatedByUserId { get; private set; }
    
    // Workflow
    public DateTime? SubmittedAt { get; private set; }
    public DateTime? BranchApprovedAt { get; private set; }
    public Guid? BranchApprovedByUserId { get; private set; }
    public DateTime? FinalApprovedAt { get; private set; }
    public Guid? FinalApprovedByUserId { get; private set; }
    public DateTime? DisbursedAt { get; private set; }
    
    // Corporate Details
    public DateTime? IncorporationDate { get; private set; }
    public string? IndustrySector { get; private set; }

    // CAC company profile (SmartComply). Set from the new-application wizard's lookup, which the
    // officer already paid for, or by "Fetch from CAC" on the case. Mirrors NampApplication.
    public string? CacStatus { get; private set; }
    public string? CacEntityType { get; private set; }
    public string? CacRegistrationDate { get; private set; }
    public string? CacNatureOfBusiness { get; private set; }
    public decimal? CacShareCapital { get; private set; }
    public long? CacCompanyId { get; private set; }
    public string? CacAddress { get; private set; }
    public string? CacCity { get; private set; }
    public string? CacState { get; private set; }
    public DateTime? CacFetchedAt { get; private set; }
    /// <summary>The whole CAC answer as received (serialised SmartComplyCacResult), so the case can
    /// show every field and affiliate the registry sent, not only the columns beside it.</summary>
    public string? CacRawJson { get; private set; }

    // Core Banking Reference
    public string? CoreBankingLoanId { get; private set; }
    public long? FineractLoanId { get; private set; }

    /// <summary>
    /// When an officer started booking this application in core banking, null when no booking is
    /// under way. Set before anything is sent and cleared once the disbursement is recorded (or core
    /// banking refused without creating a loan), so a loan core banking creates always finds the
    /// application still at Disbursement. Only set with the ClaimStageBeforeBooking financial switch on.
    /// </summary>
    public DateTime? CoreBankingBookingClaimedAt { get; private set; }
    public Guid? CoreBankingBookingClaimedByUserId { get; private set; }

    // Disbursement Memo
    public string? DisbursementMemoStoragePath { get; private set; }

    // Streamlined credit & legal parallel review (CreditReview stage)
    public DateTimeOffset? LegalReviewCompletedAt { get; private set; }
    public string? LegalReviewNote { get; private set; }
    public string? CreditReviewNote { get; private set; }

    // Credit Appraisal (formal credit officer write-up at CreditReview stage)
    public decimal? CreditAppraisalDscr { get; private set; }
    public decimal? CreditAppraisalLeverage { get; private set; }
    public decimal? CreditAppraisalCurrentRatio { get; private set; }
    public decimal? CreditAppraisalLtv { get; private set; }
    public string? CreditAppraisalCapacityRating { get; private set; }
    public string? CreditAppraisalRecommendation { get; private set; }
    public string? CreditAppraisalNotes { get; private set; }
    public string? CreditAppraisalMemoPath { get; private set; }
    public string? CreditAppraisalMemoFileName { get; private set; }
    public DateTimeOffset? CreditAppraisalSavedAt { get; private set; }
    public Guid? CreditAppraisalSavedByUserId { get; private set; }

    // Credit Check Tracking
    public int TotalCreditChecksRequired { get; private set; }
    public int CreditChecksCompleted { get; private set; }
    public bool AllCreditChecksCompleted => TotalCreditChecksRequired > 0 && CreditChecksCompleted >= TotalCreditChecksRequired;
    public DateTime? CreditCheckStartedAt { get; private set; }
    public DateTime? CreditCheckCompletedAt { get; private set; }

    // Concurrency control
    public byte[] RowVersion { get; private set; } = [];

    // Offer lifecycle audit
    public DateTime? OfferIssuedAt { get; private set; }
    public Guid? OfferIssuedByUserId { get; private set; }
    public DateTime? OfferAcceptedAt { get; private set; }
    public Guid? OfferAcceptedByUserId { get; private set; }
    public DateTime? CustomerSignedAt { get; private set; }
    public OfferAcceptanceMethod? AcceptanceMethod { get; private set; }
    public bool KfsAcknowledged { get; private set; }

    // Related Entities
    private readonly List<LoanApplicationDocument> _documents = [];
    private readonly List<LoanApplicationParty> _parties = [];
    private readonly List<LoanApplicationComment> _comments = [];
    private readonly List<LoanApplicationStatusHistory> _statusHistory = [];
    private readonly List<DisbursementChecklistItem> _checklistItems = [];
    private readonly List<ApprovalOverrideRecord> _overrideRecords = [];

    public IReadOnlyCollection<LoanApplicationDocument> Documents => _documents.AsReadOnly();
    public IReadOnlyCollection<LoanApplicationParty> Parties => _parties.AsReadOnly();
    public IReadOnlyCollection<LoanApplicationComment> Comments => _comments.AsReadOnly();
    public IReadOnlyCollection<LoanApplicationStatusHistory> StatusHistory => _statusHistory.AsReadOnly();
    public IReadOnlyCollection<DisbursementChecklistItem> ChecklistItems => _checklistItems.AsReadOnly();
    public IReadOnlyCollection<ApprovalOverrideRecord> OverrideRecords => _overrideRecords.AsReadOnly();

    private LoanApplication() { }

    public static Result<LoanApplication> CreateCorporate(
        Guid loanProductId,
        string productCode,
        string accountNumber,
        string customerId,
        string customerName,
        Money requestedAmount,
        int requestedTenorMonths,
        decimal interestRatePerAnnum,
        InterestRateType interestRateType,
        Guid initiatedByUserId,
        Guid? branchId,
        string? purpose = null,
        string? registrationNumber = null,
        DateTime? incorporationDate = null,
        string? industrySector = null)
    {
        if (string.IsNullOrWhiteSpace(accountNumber))
            return Result.Failure<LoanApplication>("Account number is required");

        if (string.IsNullOrWhiteSpace(customerId))
            return Result.Failure<LoanApplication>("Customer ID is required");

        if (requestedAmount.Amount <= 0)
            return Result.Failure<LoanApplication>("Requested amount must be greater than zero");

        if (requestedTenorMonths <= 0)
            return Result.Failure<LoanApplication>("Tenor must be greater than zero");

        var application = new LoanApplication
        {
            ApplicationNumber = GenerateApplicationNumber(),
            Type = LoanApplicationType.Corporate,
            Status = LoanApplicationStatus.Draft,
            LoanProductId = loanProductId,
            ProductCode = productCode,
            AccountNumber = Identifiers.Digits(accountNumber) ?? accountNumber,
            CustomerId = customerId,
            CustomerName = customerName,
            RegistrationNumber = registrationNumber,
            IncorporationDate = incorporationDate,
            RequestedAmount = requestedAmount,
            RequestedTenorMonths = requestedTenorMonths,
            InterestRatePerAnnum = interestRatePerAnnum,
            InterestRateType = interestRateType,
            InitiatedByUserId = initiatedByUserId,
            BranchId = branchId,
            Purpose = purpose,
            IndustrySector = industrySector
        };

        application.AddStatusHistory(LoanApplicationStatus.Draft, initiatedByUserId, "Application created", notify: false);
        application.AddDomainEvent(new LoanApplicationCreatedEvent(application.Id, application.ApplicationNumber, application.Type));

        return Result.Success(application);
    }

    private static string GenerateApplicationNumber()
    {
        return $"LA{DateTime.UtcNow:yyyyMMdd}{Guid.NewGuid().ToString()[..6].ToUpper()}";
    }

    public Result Submit(Guid userId)
    {
        if (Status != LoanApplicationStatus.Draft && Status != LoanApplicationStatus.BranchReturned)
            return Result.Failure("Application can only be submitted from Draft or Returned status");

        // Bank statements are managed via the BankStatement aggregate (Statements tab),
        // not as LoanApplicationDocuments. Cross-aggregate validation is handled by the handler.

        Status = LoanApplicationStatus.Submitted;
        SubmittedAt = DateTime.UtcNow;
        AddStatusHistory(Status, userId, "Application submitted for review");
        AddDomainEvent(new LoanApplicationSubmittedEvent(Id, ApplicationNumber));

        return Result.Success();
    }

    /// <summary>
    /// Validates that statement requirements are met for credit analysis.
    /// Corporate loans require: 1 internal statement (mandatory) + external statements (recommended).
    /// </summary>
    public StatementRequirementResult ValidateStatementRequirements(
        bool hasInternalStatement, 
        bool hasExternalStatements,
        bool allExternalVerified,
        int totalMonthsCovered)
    {
        var warnings = new List<string>();
        var errors = new List<string>();

        // Internal statement is mandatory for corporate loans
        if (Type == LoanApplicationType.Corporate && !hasInternalStatement)
        {
            errors.Add("Internal bank statement (from our core banking) is required for corporate loan assessment");
        }

        // Check period coverage
        if (totalMonthsCovered < 6)
        {
            errors.Add($"Insufficient statement coverage: {totalMonthsCovered} months provided, minimum 6 months required");
        }
        else if (totalMonthsCovered < 12)
        {
            warnings.Add($"Statement coverage of {totalMonthsCovered} months is acceptable but 12 months is recommended for thorough analysis");
        }

        // External statement recommendations
        if (!hasExternalStatements)
        {
            warnings.Add("No external bank statements provided. For complete cashflow picture, consider adding statements from other banks where customer holds accounts");
        }
        else if (!allExternalVerified)
        {
            warnings.Add("Some external bank statements are pending verification");
        }

        return new StatementRequirementResult
        {
            MeetsMinimumRequirements = errors.Count == 0,
            HasInternalStatement = hasInternalStatement,
            HasExternalStatements = hasExternalStatements,
            AllExternalVerified = allExternalVerified,
            TotalMonthsCovered = totalMonthsCovered,
            Errors = errors,
            Warnings = warnings
        };
    }

    public Result StartDataGathering(Guid userId)
    {
        if (Status != LoanApplicationStatus.Submitted)
            return Result.Failure("Can only start data gathering from Submitted status");

        Status = LoanApplicationStatus.DataGathering;
        AddStatusHistory(Status, userId, "Data gathering initiated");

        return Result.Success();
    }

    public Result SubmitForBranchReview(Guid userId)
    {
        if (Status != LoanApplicationStatus.DataGathering && Status != LoanApplicationStatus.Draft && Status != LoanApplicationStatus.Submitted)
            return Result.Failure("Can only submit for branch review from DataGathering, Draft, or Submitted status");

        Status = LoanApplicationStatus.BranchReview;
        AddStatusHistory(Status, userId, "Submitted for branch review");

        return Result.Success();
    }

    public Result ApproveBranch(Guid userId, string? comment = null)
    {
        if (Status != LoanApplicationStatus.BranchReview)
            return Result.Failure("Application must be in BranchReview status");

        Status = LoanApplicationStatus.BranchApproved;
        BranchApprovedAt = DateTime.UtcNow;
        BranchApprovedByUserId = userId;
        AddStatusHistory(Status, userId, comment ?? "Branch approved for processing");
        AddDomainEvent(new LoanApplicationBranchApprovedEvent(Id, ApplicationNumber, userId));

        return Result.Success();
    }

    public Result ReturnFromCreditAnalysis(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.CreditAnalysis)
            return Result.Failure("Application must be in CreditAnalysis status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.BranchReview;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Credit Analysis Return");

        return Result.Success();
    }

    public Result ReturnFromHOReview(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.HOReview)
            return Result.Failure("Application must be in HOReview status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.CreditAnalysis;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "HO Review Return");

        return Result.Success();
    }

    public Result ReturnFromBranch(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.BranchReview)
            return Result.Failure("Application must be in BranchReview status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.BranchReturned;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Branch Return");

        return Result.Success();
    }

    public Result RejectBranch(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.BranchReview)
            return Result.Failure("Application must be in BranchReview status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Rejection reason is required");

        Status = LoanApplicationStatus.BranchRejected;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Branch Rejection");

        return Result.Success();
    }

    public Result StartCreditAnalysis(int totalChecksRequired, Guid userId)
    {
        if (Status != LoanApplicationStatus.BranchApproved)
            return Result.Failure("Application must be BranchApproved to start credit analysis");

        if (totalChecksRequired <= 0)
            return Result.Failure("At least one credit check is required");

        Status = LoanApplicationStatus.CreditAnalysis;
        TotalCreditChecksRequired = totalChecksRequired;
        CreditChecksCompleted = 0;
        CreditCheckStartedAt = DateTime.UtcNow;
        AddStatusHistory(Status, userId, $"Credit analysis started for {totalChecksRequired} parties");
        AddDomainEvent(new CreditAnalysisStartedEvent(Id, ApplicationNumber, totalChecksRequired));

        return Result.Success();
    }

    public Result RecordCreditCheckCompleted(Guid userId)
    {
        if (Status != LoanApplicationStatus.CreditAnalysis && Status != LoanApplicationStatus.CreditReview)
            return Result.Failure("Application must be in CreditAnalysis or CreditReview status");

        CreditChecksCompleted++;

        // Use == (not >=) so the event fires exactly once — when the counter first reaches the total.
        // Using >= would re-fire the event on subsequent over-increments (e.g. re-running a NotFound check
        // for a party whose BVN was corrected after the initial run).
        if (CreditChecksCompleted == TotalCreditChecksRequired)
        {
            CreditCheckCompletedAt = DateTime.UtcNow;
            AddStatusHistory(Status, userId, $"All {TotalCreditChecksRequired} credit checks completed");
            AddDomainEvent(new AllCreditChecksCompletedEvent(Id, ApplicationNumber));
        }

        return Result.Success();
    }

    /// <summary>
    /// Resets the credit check progress counter so all checks can be re-run from scratch.
    /// Used when a force-refresh is needed (e.g. to fix bad data from a previous run).
    /// Does NOT change Status or TotalCreditChecksRequired.
    /// </summary>
    public Result ResetCreditCheckProgress(Guid userId)
    {
        if (Status != LoanApplicationStatus.CreditAnalysis && Status != LoanApplicationStatus.CreditReview)
            return Result.Failure("Application must be in CreditAnalysis or CreditReview status to reset credit checks");

        CreditChecksCompleted = 0;
        CreditCheckCompletedAt = null;

        return Result.Success();
    }

    public Result MoveToHOReview(Guid userId)
    {
        if (Status != LoanApplicationStatus.CreditAnalysis)
            return Result.Failure("Application must be in CreditAnalysis status with all checks completed");

        if (!AllCreditChecksCompleted)
            return Result.Failure($"All credit checks must be completed. {CreditChecksCompleted}/{TotalCreditChecksRequired} done.");

        Status = LoanApplicationStatus.HOReview;
        AddStatusHistory(Status, userId, "Moved to Head Office review");

        return Result.Success();
    }

    public Result MoveToLegalReview(Guid userId)
    {
        if (Status != LoanApplicationStatus.HOReview)
            return Result.Failure("Application must be in HOReview status");

        Status = LoanApplicationStatus.LegalReview;
        AddStatusHistory(Status, userId, "Referred to Legal for opinion");

        return Result.Success();
    }

    public Result ReturnFromLegalReview(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.LegalReview)
            return Result.Failure("Application must be in LegalReview status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.HOReview;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Legal Return");

        return Result.Success();
    }

    public Result SubmitLegalOpinion(Guid userId, string? comment = null)
    {
        if (Status != LoanApplicationStatus.LegalReview)
            return Result.Failure("Application must be in LegalReview status");

        Status = LoanApplicationStatus.LegalApproval;
        AddStatusHistory(Status, userId, comment ?? "Legal opinion submitted — awaiting Head of Legal countersignature");

        return Result.Success();
    }

    public Result ApproveLegalReview(Guid userId, string? comment = null)
    {
        if (Status != LoanApplicationStatus.LegalApproval)
            return Result.Failure("Application must be in LegalApproval status");

        Status = LoanApplicationStatus.CommitteeCirculation;
        AddStatusHistory(Status, userId, comment ?? "Legal opinion countersigned — circulating to committee");

        return Result.Success();
    }

    public Result ReturnFromLegalApproval(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.LegalApproval)
            return Result.Failure("Application must be in LegalApproval status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.LegalReview;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Legal Return");

        return Result.Success();
    }

    public Result MoveToCommittee(Guid userId)
    {
        if (Status != LoanApplicationStatus.LegalApproval)
            return Result.Failure("Application must be in LegalApproval status");

        Status = LoanApplicationStatus.CommitteeCirculation;
        AddStatusHistory(Status, userId, "Circulated to committee");

        return Result.Success();
    }

    public Result ApproveCommittee(Guid userId, Money approvedAmount, int approvedTenor, decimal approvedRate, string? comment = null)
    {
        if (Status != LoanApplicationStatus.CommitteeCirculation)
            return Result.Failure("Application must be in CommitteeCirculation status");

        Status = LoanApplicationStatus.CommitteeApproved;
        ApprovedAmount = approvedAmount;
        ApprovedTenorMonths = approvedTenor;
        ApprovedInterestRate = approvedRate;
        AddStatusHistory(Status, userId, comment ?? "Committee approved");

        return Result.Success();
    }

    public Result RejectCommittee(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.CommitteeCirculation)
            return Result.Failure("Application must be in CommitteeCirculation status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Rejection reason is required");

        Status = LoanApplicationStatus.CommitteeRejected;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Committee Rejection");

        return Result.Success();
    }

    public Result DeferFromCommittee(Guid userId, string rationale)
    {
        if (Status != LoanApplicationStatus.CommitteeCirculation)
            return Result.Failure("Application must be in CommitteeCirculation status");

        Status = LoanApplicationStatus.HOReview;
        AddStatusHistory(Status, userId, $"Committee deferred: {rationale}");

        return Result.Success();
    }

    public Result MoveToFinalApproval(Guid userId)
    {
        if (Status != LoanApplicationStatus.CommitteeApproved)
            return Result.Failure("Application must be in CommitteeApproved status");

        Status = LoanApplicationStatus.FinalApproval;
        AddStatusHistory(Status, userId, "Moved to final approval — awaiting MD/CEO sign-off");

        return Result.Success();
    }

    public Result FinalApprove(Guid userId, string? comment = null)
    {
        if (Status != LoanApplicationStatus.FinalApproval)
            return Result.Failure("Application must be in FinalApproval status");

        Status = LoanApplicationStatus.Approved;
        FinalApprovedAt = DateTime.UtcNow;
        FinalApprovedByUserId = userId;
        AddStatusHistory(Status, userId, comment ?? "Final approval granted");
        AddDomainEvent(new LoanApplicationApprovedEvent(Id, ApplicationNumber, ApprovedAmount!.Amount));

        return Result.Success();
    }

    // -------------------------------------------------------------------------
    // Post-approval: offer issuance, checklist seeding, acceptance
    // -------------------------------------------------------------------------

    public Result IssueOfferLetter(Guid userId)
    {
        if (Status != LoanApplicationStatus.Approved)
            return Result.Failure("Offer letter can only be issued from Approved status");

        Status = LoanApplicationStatus.OfferGenerated;
        OfferIssuedAt = DateTime.UtcNow;
        OfferIssuedByUserId = userId;
        AddStatusHistory(Status, userId, "Offer letter issued to customer — awaiting signed acceptance");
        AddDomainEvent(new OfferLetterIssuedEvent(Id, ApplicationNumber));

        return Result.Success();
    }

    /// <summary>
    /// Seeds the disbursement checklist from the product template items.
    /// Called by IssueOfferLetterHandler immediately after IssueOfferLetter().
    /// Clears any previously seeded items so re-issuance produces a clean slate
    /// (only safe to call before any items are satisfied or waived).
    /// </summary>
    public void SeedChecklistItems(
        IEnumerable<ProductCatalog.DisbursementChecklistTemplate> templateItems)
    {
        // Only clear items that are still Pending — preserve any already actioned
        var actionableStatuses = new[]
        {
            Enums.ChecklistItemStatus.Satisfied,
            Enums.ChecklistItemStatus.Waived,
            Enums.ChecklistItemStatus.PendingLegalReview,
            Enums.ChecklistItemStatus.WaiverPending
        };
        var hasActionedItems = _checklistItems.Any(i => actionableStatuses.Contains(i.Status));

        if (!hasActionedItems)
            _checklistItems.Clear();

        var existingTemplateIds = _checklistItems.Select(i => i.TemplateItemId).ToHashSet();

        foreach (var template in templateItems.Where(t => t.IsActive).OrderBy(t => t.SortOrder))
        {
            if (existingTemplateIds.Contains(template.Id))
                continue; // Already seeded and actioned — do not duplicate

            _checklistItems.Add(DisbursementChecklistItem.FromTemplate(
                Id,
                template.Id,
                template.ItemName,
                template.Description,
                template.IsMandatory,
                template.ConditionType,
                template.SubsequentDueDays,
                template.RequiresDocumentUpload,
                template.RequiresLegalRatification,
                template.CanBeWaived,
                template.SortOrder,
                template.LinkedDocumentCategory));
        }
    }

    /// <summary>
    /// Called after a document is uploaded. Finds any Pending CP items linked to the given
    /// document category and auto-satisfies them with the uploaded document as evidence.
    /// Returns the count of items satisfied.
    /// </summary>
    public int AutoSatisfyChecklistItemsForDocument(
        Enums.DocumentCategory category, Guid documentId, Guid uploadedByUserId)
    {
        var matched = _checklistItems
            .Where(i => i.LinkedDocumentCategory == category
                     && i.Status is Enums.ChecklistItemStatus.Pending
                                 or Enums.ChecklistItemStatus.LegalReturned)
            .ToList();

        foreach (var item in matched)
            item.AutoSatisfyFromDocument(documentId, uploadedByUserId);

        return matched.Count;
    }

    public Result AcceptOffer(Guid userId, DateTime customerSignedAt, OfferAcceptanceMethod acceptanceMethod, bool kfsAcknowledged)
    {
        if (Status != LoanApplicationStatus.OfferGenerated)
            return Result.Failure("Offer can only be accepted from OfferGenerated status");

        if (!kfsAcknowledged)
            return Result.Failure("KFS acknowledgement is required before recording acceptance");

        // Validate all mandatory CP items are resolved
        var blockers = UnresolvedConditionsPrecedent();

        if (blockers.Count > 0)
            return Result.Failure(
                $"The following mandatory conditions precedent are unresolved: {string.Join(", ", blockers)}");

        Status = LoanApplicationStatus.OfferAccepted;
        OfferAcceptedAt = DateTime.UtcNow;
        OfferAcceptedByUserId = userId;
        CustomerSignedAt = customerSignedAt;
        AcceptanceMethod = acceptanceMethod;
        KfsAcknowledged = kfsAcknowledged;
        AddStatusHistory(Status, userId, $"Customer acceptance confirmed via {acceptanceMethod} — all conditions precedent resolved");
        AddDomainEvent(new OfferAcceptedEvent(Id, ApplicationNumber));

        return Result.Success();
    }

    // -------------------------------------------------------------------------
    // Security Perfection + Disbursement maker-checker chain
    // -------------------------------------------------------------------------

    public Result MoveToSecurityPerfection(Guid userId)
    {
        if (Status != LoanApplicationStatus.OfferAccepted)
            return Result.Failure("Application must be in OfferAccepted status");

        Status = LoanApplicationStatus.SecurityPerfection;
        AddStatusHistory(Status, userId, "Referred to Legal for security perfection");

        return Result.Success();
    }

    public Result SubmitSecurityDocuments(Guid userId, string? comment = null)
    {
        if (Status != LoanApplicationStatus.SecurityPerfection)
            return Result.Failure("Application must be in SecurityPerfection status");

        Status = LoanApplicationStatus.SecurityApproval;
        AddStatusHistory(Status, userId, comment ?? "Security documents submitted — awaiting Head of Legal countersignature");

        return Result.Success();
    }

    public Result ApproveSecurityPerfection(Guid userId, string? comment = null)
    {
        if (Status != LoanApplicationStatus.SecurityApproval)
            return Result.Failure("Application must be in SecurityApproval status");

        Status = LoanApplicationStatus.DisbursementPending;
        AddStatusHistory(Status, userId, comment ?? "Security perfection confirmed — referred to Operations for disbursement memo");

        return Result.Success();
    }

    public Result ReturnFromSecurityApproval(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.SecurityApproval)
            return Result.Failure("Application must be in SecurityApproval status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.SecurityPerfection;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Security Return");

        return Result.Success();
    }

    public Result ReturnFromSecurityPerfection(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.SecurityPerfection)
            return Result.Failure("Application must be in SecurityPerfection status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.OfferAccepted;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Security Return");

        return Result.Success();
    }

    public Result PrepareDisbursementMemo(Guid userId, string? comment = null)
    {
        if (Status != LoanApplicationStatus.DisbursementPending)
            return Result.Failure("Application must be in DisbursementPending status");

        Status = LoanApplicationStatus.DisbursementHQApproval;
        AddStatusHistory(Status, userId, comment ?? "Disbursement memo prepared — referred to GM Finance for final release");

        return Result.Success();
    }

    public Result ApproveDisbursementBranch(Guid userId, string? comment = null)
    {
        if (Status != LoanApplicationStatus.DisbursementBranchApproval)
            return Result.Failure("Application must be in DisbursementBranchApproval status");

        Status = LoanApplicationStatus.DisbursementHQApproval;
        AddStatusHistory(Status, userId, comment ?? "Branch authorisation granted — referred to GM Finance for final release");

        return Result.Success();
    }

    public Result ReturnFromDisbursementBranch(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.DisbursementBranchApproval)
            return Result.Failure("Application must be in DisbursementBranchApproval status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.DisbursementPending;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Disbursement Return");

        return Result.Success();
    }

    public Result ReturnFromDisbursementPending(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.DisbursementPending)
            return Result.Failure("Application must be in DisbursementPending status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.SecurityPerfection;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Disbursement Return");

        return Result.Success();
    }

    public void SetDisbursementMemoPath(string storagePath)
    {
        DisbursementMemoStoragePath = storagePath;
    }

    /// <summary>Records what the CAC registry said about the company. Informational, so it is allowed
    /// at any stage; a later call overwrites the earlier answer.</summary>
    public void SetCacCompanyProfile(
        string? status,
        string? entityType,
        string? registrationDate,
        string? natureOfBusiness,
        decimal? shareCapital,
        long? companyId,
        string? address,
        string? city,
        string? state,
        string? rawJson)
    {
        CacStatus = status;
        CacEntityType = entityType;
        CacRegistrationDate = registrationDate;
        CacNatureOfBusiness = natureOfBusiness;
        CacShareCapital = shareCapital;
        CacCompanyId = companyId;
        CacAddress = address;
        CacCity = city;
        CacState = state;
        CacRawJson = rawJson;
        CacFetchedAt = DateTime.UtcNow;
    }

    public Result RecordDisbursement(string coreBankingLoanId, Guid userId)
    {
        if (Status != LoanApplicationStatus.DisbursementHQApproval)
            return Result.Failure("Disbursement can only be recorded after GM Finance approval (DisbursementHQApproval status). The full security perfection and disbursement approval chain must be completed first.");

        Status = LoanApplicationStatus.Disbursed;
        CoreBankingLoanId = coreBankingLoanId;
        DisbursedAt = DateTime.UtcNow;

        // Set due dates on all Subsequent checklist items
        foreach (var item in _checklistItems.Where(i => i.ConditionType == Enums.ConditionType.Subsequent))
            item.SetDueDate(DisbursedAt.Value);

        AddStatusHistory(Status, userId, $"Loan disbursed. Core Banking ID: {coreBankingLoanId}");
        AddDomainEvent(new LoanApplicationDisbursedEvent(Id, ApplicationNumber, coreBankingLoanId));

        return Result.Success();
    }

    // =========================================================================
    // Streamlined corporate loan flow methods (new 8-stage flow)
    // =========================================================================

    public Result SubmitForCreditReview(Guid userId)
    {
        if (Status != LoanApplicationStatus.Draft)
            return Result.Failure("Application can only be submitted from Draft status");

        Status = LoanApplicationStatus.CreditReview;
        SubmittedAt = DateTime.UtcNow;
        LegalReviewCompletedAt = null;
        LegalReviewNote = null;
        CreditReviewNote = null;
        AddStatusHistory(Status, userId, "Submitted for credit and legal review");
        AddDomainEvent(new LoanApplicationSubmittedEvent(Id, ApplicationNumber));

        return Result.Success();
    }

    public Result InitializeCreditChecksForReview(int totalChecksRequired, Guid userId)
    {
        if (Status != LoanApplicationStatus.CreditReview)
            return Result.Failure("Application must be in CreditReview status");

        if (totalChecksRequired <= 0)
            return Result.Failure("At least one credit check is required");

        TotalCreditChecksRequired = totalChecksRequired;
        CreditChecksCompleted = 0;
        CreditCheckStartedAt = DateTime.UtcNow;
        CreditCheckCompletedAt = null;
        AddStatusHistory(Status, userId, $"Credit checks initiated for {totalChecksRequired} parties");
        AddDomainEvent(new CreditAnalysisStartedEvent(Id, ApplicationNumber, totalChecksRequired));

        return Result.Success();
    }

    public Result CompleteLegalReview(Guid userId, string note)
    {
        if (Status != LoanApplicationStatus.CreditReview)
            return Result.Failure("Legal review can only be completed when the application is in Credit Review");

        LegalReviewCompletedAt = DateTimeOffset.UtcNow;
        LegalReviewNote = note;
        AddStatusHistory(Status, userId, $"Legal review completed: {note}");

        return Result.Success();
    }

    public Result ReturnFromCreditReview(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.CreditReview)
            return Result.Failure("Application must be in CreditReview status");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Return reason is required");

        Status = LoanApplicationStatus.Draft;
        LegalReviewCompletedAt = null;
        LegalReviewNote = null;
        CreditReviewNote = null;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Returned to Loan Officer");

        return Result.Success();
    }

    public Result SaveCreditAppraisal(
        Guid userId,
        decimal? dscr,
        decimal? leverage,
        decimal? currentRatio,
        decimal? ltv,
        string? capacityRating,
        string? recommendation,
        string? notes,
        string? memoPath,
        string? memoFileName,
        bool clearMemo = false)
    {
        if (Status != LoanApplicationStatus.CreditReview)
            return Result.Failure("Credit appraisal can only be edited during Credit Review");

        CreditAppraisalDscr = dscr;
        CreditAppraisalLeverage = leverage;
        CreditAppraisalCurrentRatio = currentRatio;
        CreditAppraisalLtv = ltv;
        CreditAppraisalCapacityRating = capacityRating;
        CreditAppraisalRecommendation = recommendation;
        CreditAppraisalNotes = notes;
        if (clearMemo) { CreditAppraisalMemoPath = null; CreditAppraisalMemoFileName = null; }
        else if (memoPath != null) { CreditAppraisalMemoPath = memoPath; CreditAppraisalMemoFileName = memoFileName; }
        CreditAppraisalSavedAt = DateTimeOffset.UtcNow;
        CreditAppraisalSavedByUserId = userId;
        AddStatusHistory(Status, userId, "Credit appraisal saved");

        return Result.Success();
    }

    public Result ApproveCreditReview(Guid userId, string? note = null)
    {
        if (Status != LoanApplicationStatus.CreditReview)
            return Result.Failure("Application must be in CreditReview status");

        if (LegalReviewCompletedAt == null)
            return Result.Failure("Legal review must be completed before Credit Review can be approved");

        if (CreditAppraisalSavedAt == null)
            return Result.Failure("Credit appraisal must be completed before approving");

        Status = LoanApplicationStatus.CommitteeCirculation;
        CreditReviewNote = note;
        AddStatusHistory(Status, userId, note ?? "Credit and legal review approved — referred to committee");

        return Result.Success();
    }

    public Result MoveToRatification(Guid userId)
    {
        if (Status != LoanApplicationStatus.CommitteeApproved)
            return Result.Failure("Application must be in CommitteeApproved status");

        Status = LoanApplicationStatus.Ratification;
        AddStatusHistory(Status, userId, "Auto-advanced to ratification — awaiting FinalApprover sign-off");

        return Result.Success();
    }

    public Result Ratify(Guid userId, Money approvedAmount, int approvedTenor, decimal approvedRate, string? note = null)
    {
        if (Status != LoanApplicationStatus.Ratification)
            return Result.Failure("Application must be in Ratification status to ratify");

        // Status stays at Ratification — IssueRatifiedOfferLetter advances it to OfferGenerated
        ApprovedAmount = approvedAmount;
        ApprovedTenorMonths = approvedTenor;
        ApprovedInterestRate = approvedRate;
        FinalApprovedAt = DateTime.UtcNow;
        FinalApprovedByUserId = userId;
        AddStatusHistory(Status, userId, note ?? "Committee decision ratified — offer letter being generated");
        AddDomainEvent(new LoanApplicationApprovedEvent(Id, ApplicationNumber, approvedAmount.Amount));

        return Result.Success();
    }

    public Result DeclineRatification(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.Ratification)
            return Result.Failure("Application must be in Ratification status to decline");

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Decline reason is required");

        Status = LoanApplicationStatus.RatificationDeclined;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Ratification Declined");

        return Result.Success();
    }

    /// <summary>The product version in force on the day the offer letter was issued (CRMS-LR-002), recorded
    /// only while ProductVersioningEnabled is on.</summary>
    public Guid? OfferProductVersionId { get; private set; }
    public int? OfferProductVersionNumber { get; private set; }

    public void RecordOfferProductVersion(Guid versionId, int versionNumber)
    {
        OfferProductVersionId = versionId;
        OfferProductVersionNumber = versionNumber;
    }

    public Result IssueRatifiedOfferLetter(Guid userId)
    {
        if (Status != LoanApplicationStatus.Ratification)
            return Result.Failure("Offer letter can only be issued from Ratification status");

        Status = LoanApplicationStatus.OfferGenerated;
        OfferIssuedAt = DateTime.UtcNow;
        OfferIssuedByUserId = userId;
        AddStatusHistory(Status, userId, "Offer letter issued — awaiting customer acceptance");
        AddDomainEvent(new OfferLetterIssuedEvent(Id, ApplicationNumber));

        return Result.Success();
    }

    /// <summary>
    /// The Loan Officer's offer-acceptance step. <paramref name="requireConditionsPrecedent"/> makes it
    /// refuse while a mandatory condition precedent is unresolved, as <see cref="AcceptOffer"/> always
    /// has; it needs the checklist loaded. Off by default so the switch decides (CRMSQA#7).
    /// </summary>
    public Result RecordCorporateOfferAcceptance(Guid userId, DateTime customerSignedAt, OfferAcceptanceMethod acceptanceMethod, bool kfsAcknowledged,
        bool requireConditionsPrecedent = false)
    {
        if (Status != LoanApplicationStatus.OfferGenerated)
            return Result.Failure("Offer can only be accepted from OfferGenerated status");

        if (!kfsAcknowledged)
            return Result.Failure("KFS acknowledgement is required before recording acceptance");

        if (requireConditionsPrecedent)
        {
            var blockers = UnresolvedConditionsPrecedent();
            if (blockers.Count > 0)
                return Result.Failure(
                    $"The following mandatory conditions precedent are unresolved: {string.Join(", ", blockers)}");
        }

        Status = LoanApplicationStatus.OfferAccepted;
        OfferAcceptedAt = DateTime.UtcNow;
        OfferAcceptedByUserId = userId;
        CustomerSignedAt = customerSignedAt;
        AcceptanceMethod = acceptanceMethod;
        KfsAcknowledged = kfsAcknowledged;
        AddStatusHistory(Status, userId, $"Customer acceptance confirmed via {acceptanceMethod}");
        AddDomainEvent(new OfferAcceptedEvent(Id, ApplicationNumber));

        return Result.Success();
    }

    public Result CompleteSecurityPerfection(Guid userId, string? note = null)
    {
        if (Status != LoanApplicationStatus.SecurityPerfection)
            return Result.Failure("Application must be in SecurityPerfection status");

        Status = LoanApplicationStatus.Disbursement;
        AddStatusHistory(Status, userId, note ?? "Security perfection complete — referred to Operations for disbursement");

        return Result.Success();
    }

    /// <summary>
    /// Records a loan core banking created but did not disburse (the approve or disburse step failed).
    /// Keeps the loan id so staff can see it and the officer can resume, and deliberately changes nothing
    /// else: the application stays at Disbursement, CoreBankingLoanId and DisbursedAt stay unset, so
    /// nothing in CRMS claims money moved. A retry resumes this same loan via its externalId.
    /// </summary>
    /// <summary>The mandatory conditions precedent neither satisfied nor waived, by name. Reads the
    /// checklist, so the application must have been loaded with it.</summary>
    public IReadOnlyList<string> UnresolvedConditionsPrecedent() =>
        _checklistItems.Where(i => i.BlocksDisbursement).Select(i => i.ItemName).ToList();

    /// <summary>
    /// Holds the application at Disbursement for a core banking booking, before anything is sent. The
    /// check that used to come after booking (am I still at Disbursement?) comes first, and while the
    /// claim stands the application cannot be returned from Disbursement, so a loan core banking
    /// creates always has the application to land on. Claiming again resumes the same booking.
    /// </summary>
    public Result ClaimCoreBankingBooking(Guid userId)
    {
        if (Status != LoanApplicationStatus.Disbursement)
            return Result.Failure(
                $"The application is at {Status}, not Disbursement, so nothing has been sent to Core Banking.");
        if (DisbursedAt.HasValue)
            return Result.Failure("This loan has already been disbursed.");

        if (CoreBankingBookingClaimedAt is null)
        {
            CoreBankingBookingClaimedAt = DateTime.UtcNow;
            CoreBankingBookingClaimedByUserId = userId;
        }
        return Result.Success();
    }

    /// <summary>
    /// Lets go of a claim when core banking refused the booking and holds no loan for it. Kept while a
    /// loan exists (created, not disbursed): that loan still needs this application to finish on.
    /// </summary>
    public void ReleaseCoreBankingBookingClaim()
    {
        if (FineractLoanId is not null)
            return;
        CoreBankingBookingClaimedAt = null;
        CoreBankingBookingClaimedByUserId = null;
    }

    public Result RecordCoreBankingLoanCreatedNotDisbursed(long fineractLoanId)
    {
        if (Status != LoanApplicationStatus.Disbursement)
            return Result.Failure("A partial core banking booking can only be recorded from Disbursement status");

        FineractLoanId = fineractLoanId;
        return Result.Success();
    }

    public Result CompleteDisbursement(string coreBankingLoanId, Guid userId, long? fineractLoanId = null)
    {
        if (Status != LoanApplicationStatus.Disbursement)
            return Result.Failure("Disbursement can only be recorded from Disbursement status");

        if (string.IsNullOrWhiteSpace(coreBankingLoanId))
            return Result.Failure("Core Banking Loan ID is required");

        Status = LoanApplicationStatus.Disbursed;
        CoreBankingLoanId = coreBankingLoanId;
        FineractLoanId = fineractLoanId;
        DisbursedAt = DateTime.UtcNow;
        CoreBankingBookingClaimedAt = null;
        CoreBankingBookingClaimedByUserId = null;

        foreach (var item in _checklistItems.Where(i => i.ConditionType == Enums.ConditionType.Subsequent))
            item.SetDueDate(DisbursedAt.Value);

        AddStatusHistory(Status, userId, $"Loan disbursed. Core Banking ID: {coreBankingLoanId}");
        AddDomainEvent(new LoanApplicationDisbursedEvent(Id, ApplicationNumber, coreBankingLoanId));

        return Result.Success();
    }

    public Result MarkAsClosed(Guid userId)
    {
        if (Status != LoanApplicationStatus.Disbursed)
            return Result.Failure("Application must be in Disbursed status to mark as closed");

        Status = LoanApplicationStatus.Closed;
        AddStatusHistory(Status, userId, "Loan account marked as closed — all repayments completed");

        return Result.Success();
    }

    public Result ReturnFromDisbursement(Guid userId, string reason)
    {
        if (Status != LoanApplicationStatus.Disbursement)
            return Result.Failure("Application must be in Disbursement status to return");

        // Returning now would leave core banking's loan with no application at Disbursement to land on.
        if (CoreBankingBookingClaimedAt is not null)
            return Result.Failure(
                "A Core Banking booking has been started for this application" +
                (FineractLoanId is { } loanId ? $" (loan id {loanId})" : "") +
                ". Finish it with Disburse, which picks up the same loan, before returning the application.");

        Status = LoanApplicationStatus.SecurityPerfection;
        AddStatusHistory(Status, userId, reason);
        AddComment(userId, reason, "Returned to Security Perfection");

        return Result.Success();
    }

    public Result<LoanApplicationDocument> AddDocument(
        DocumentCategory category,
        string fileName,
        string filePath,
        long fileSize,
        string contentType,
        Guid uploadedByUserId,
        string? description = null)
    {
        var document = LoanApplicationDocument.Create(
            Id, category, fileName, filePath, fileSize, contentType, uploadedByUserId, description);

        if (document.IsFailure)
            return document;

        _documents.Add(document.Value);
        return document;
    }

    public Result RemoveDocument(Guid documentId)
    {
        var document = _documents.FirstOrDefault(d => d.Id == documentId);
        if (document == null)
            return Result.Failure("Document not found");

        if (document.Status == DocumentStatus.Verified)
            return Result.Failure("Cannot remove verified document");

        _documents.Remove(document);
        return Result.Success();
    }

    public Result<LoanApplicationParty> AddParty(
        PartyType partyType,
        string fullName,
        string? bvn,
        string? email,
        string? phoneNumber,
        string? designation,
        decimal? shareholdingPercent)
    {
        var party = LoanApplicationParty.Create(
            Id, partyType, fullName, bvn, email, phoneNumber, designation, shareholdingPercent);

        if (party.IsFailure)
            return party;

        _parties.Add(party.Value);
        return party;
    }

    public void AddComment(Guid userId, string content, string? category = null)
    {
        _comments.Add(new LoanApplicationComment(Id, userId, content, category));
    }

    /// <summary>
    /// Records the status change and, unless told otherwise, announces it so the staff who act at
    /// the new status are told by email and on the intranet's bell. Creation is the one silent
    /// change: a Draft nobody has submitted is not anyone else's work yet.
    /// </summary>
    private void AddStatusHistory(LoanApplicationStatus status, Guid userId, string? comment, bool notify = true)
    {
        _statusHistory.Add(new LoanApplicationStatusHistory(Id, status, userId, comment));
        if (notify)
            AddDomainEvent(new LoanApplicationStatusChangedEvent(Id, ApplicationNumber, status, userId, comment));
    }

    public Result UpdatePartyFields(Guid partyId, string? bvn, decimal? shareholdingPercent)
    {
        var party = _parties.FirstOrDefault(p => p.Id == partyId);
        if (party == null) return Result.Failure("Party not found");
        if (Status != LoanApplicationStatus.Draft)
            return Result.Failure("Party info can only be updated in Draft status");
        if (bvn != null) party.UpdateBVN(bvn);
        if (shareholdingPercent.HasValue) party.UpdateShareholdingPercent(shareholdingPercent.Value);
        return Result.Success();
    }

    public Result UpdateLoanDetails(Money requestedAmount, int requestedTenorMonths, decimal interestRate, string? purpose)
    {
        if (Status != LoanApplicationStatus.Draft && Status != LoanApplicationStatus.BranchReturned)
            return Result.Failure("Can only update details in Draft or Returned status");

        RequestedAmount = requestedAmount;
        RequestedTenorMonths = requestedTenorMonths;
        InterestRatePerAnnum = interestRate;
        Purpose = purpose;

        return Result.Success();
    }
}

// Domain Events
public record LoanApplicationCreatedEvent(Guid ApplicationId, string ApplicationNumber, LoanApplicationType Type) : DomainEvent;
public record LoanApplicationSubmittedEvent(Guid ApplicationId, string ApplicationNumber) : DomainEvent;
/// <summary>Every status change after creation. The notification handler decides who, if anyone, needs to hear.</summary>
public record LoanApplicationStatusChangedEvent(Guid ApplicationId, string ApplicationNumber, LoanApplicationStatus NewStatus, Guid ChangedByUserId, string? Comment) : DomainEvent;
public record LoanApplicationBranchApprovedEvent(Guid ApplicationId, string ApplicationNumber, Guid ApprovedByUserId) : DomainEvent;
public record CreditAnalysisStartedEvent(Guid ApplicationId, string ApplicationNumber, int TotalChecks) : DomainEvent;
public record AllCreditChecksCompletedEvent(Guid ApplicationId, string ApplicationNumber) : DomainEvent;
public record LoanApplicationApprovedEvent(Guid ApplicationId, string ApplicationNumber, decimal ApprovedAmount) : DomainEvent;
public record OfferLetterIssuedEvent(Guid ApplicationId, string ApplicationNumber) : DomainEvent;
public record OfferAcceptedEvent(Guid ApplicationId, string ApplicationNumber) : DomainEvent;
public record LoanApplicationDisbursedEvent(Guid ApplicationId, string ApplicationNumber, string CoreBankingLoanId) : DomainEvent;
