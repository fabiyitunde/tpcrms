using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using AD = CRMS.Domain.Aggregates.Advisory;
using AU = CRMS.Domain.Aggregates.Audit;
using CF = CRMS.Domain.Aggregates.Configuration;
using CL = CRMS.Domain.Aggregates.Collateral;
using CM = CRMS.Domain.Aggregates.Committee;
using CN = CRMS.Domain.Aggregates.Consent;
using FS = CRMS.Domain.Aggregates.FinancialStatement;
using GR = CRMS.Domain.Aggregates.Guarantor;
using LA = CRMS.Domain.Aggregates.LoanApplication;
using LO = CRMS.Domain.Aggregates.Location;
using LP = CRMS.Domain.Aggregates.LoanPack;
using NA = CRMS.Domain.Aggregates.Namp;
using NF = CRMS.Domain.Aggregates.Notification;
using SA = CRMS.Domain.Aggregates.StatementAnalysis;
using SV = CRMS.Domain.Aggregates.Servicing;
using OL = CRMS.Domain.Aggregates.OfferLetter;
using PE = CRMS.Domain.Aggregates.PartyExposure;
using RH = CRMS.Domain.Aggregates.Rhshf;
using WF = CRMS.Domain.Aggregates.Workflow;

namespace CRMS.Infrastructure.Persistence;

public class CRMSDbContext : DbContext, IUnitOfWork, Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.IDataProtectionKeyContext
{
    public CRMSDbContext(DbContextOptions<CRMSDbContext> options) : base(options)
    {
    }

    // The ASP.NET data-protection key ring both hosts share, so links they sign (documents, portal downloads) and their
    // antiforgery tokens survive a restart or deploy. See DependencyInjection.AddCrmsDataProtection.
    public DbSet<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey> DataProtectionKeys =>
        Set<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey>();

    // ProductCatalog
    public DbSet<LoanProduct> LoanProducts => Set<LoanProduct>();
    public DbSet<PricingTier> PricingTiers => Set<PricingTier>();
    public DbSet<EligibilityRule> EligibilityRules => Set<EligibilityRule>();
    public DbSet<DocumentRequirement> DocumentRequirements => Set<DocumentRequirement>();
    public DbSet<DisbursementChecklistTemplate> DisbursementChecklistTemplates => Set<DisbursementChecklistTemplate>();

    // Identity
    public DbSet<ApplicationUser> Users => Set<ApplicationUser>();
    public DbSet<ApplicationRole> Roles => Set<ApplicationRole>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<ApplicationUserRole> UserRoles => Set<ApplicationUserRole>();
    public DbSet<ApplicationRolePermission> RolePermissions => Set<ApplicationRolePermission>();

    // LoanApplication
    public DbSet<LA.LoanApplication> LoanApplications => Set<LA.LoanApplication>();
    public DbSet<LA.LoanApplicationDocument> LoanApplicationDocuments => Set<LA.LoanApplicationDocument>();
    public DbSet<LA.LoanApplicationParty> LoanApplicationParties => Set<LA.LoanApplicationParty>();
    public DbSet<LA.LoanApplicationComment> LoanApplicationComments => Set<LA.LoanApplicationComment>();
    public DbSet<LA.LoanApplicationStatusHistory> LoanApplicationStatusHistory => Set<LA.LoanApplicationStatusHistory>();
    public DbSet<LA.DisbursementChecklistItem> DisbursementChecklistItems => Set<LA.DisbursementChecklistItem>();
    public DbSet<LA.ApprovalOverrideRecord> ApprovalOverrideRecords => Set<LA.ApprovalOverrideRecord>();
    public DbSet<LA.SecurityPerfectionDocument> SecurityPerfectionDocuments => Set<LA.SecurityPerfectionDocument>();

    // StatementAnalysis
    public DbSet<SA.BankStatement> BankStatements => Set<SA.BankStatement>();
    public DbSet<SA.StatementTransaction> StatementTransactions => Set<SA.StatementTransaction>();

    // CreditBureau
    public DbSet<BureauReport> BureauReports => Set<BureauReport>();
    public DbSet<BureauAccount> BureauAccounts => Set<BureauAccount>();
    public DbSet<BureauScoreFactor> BureauScoreFactors => Set<BureauScoreFactor>();
    public DbSet<BureauReportSection> BureauReportSections => Set<BureauReportSection>();

    // Collateral
    public DbSet<CL.Collateral> Collaterals => Set<CL.Collateral>();
    public DbSet<CL.CollateralValuation> CollateralValuations => Set<CL.CollateralValuation>();
    public DbSet<CL.CollateralDocument> CollateralDocuments => Set<CL.CollateralDocument>();
    public DbSet<CL.CollateralTypeConfig> CollateralTypeConfigs => Set<CL.CollateralTypeConfig>();

    // Guarantor
    public DbSet<GR.Guarantor> Guarantors => Set<GR.Guarantor>();
    public DbSet<GR.GuarantorDocument> GuarantorDocuments => Set<GR.GuarantorDocument>();

    // FinancialStatement
    public DbSet<FS.FinancialStatement> FinancialStatements => Set<FS.FinancialStatement>();
    public DbSet<FS.BalanceSheet> BalanceSheets => Set<FS.BalanceSheet>();
    public DbSet<FS.IncomeStatement> IncomeStatements => Set<FS.IncomeStatement>();
    public DbSet<FS.CashFlowStatement> CashFlowStatements => Set<FS.CashFlowStatement>();

    // Advisory
    public DbSet<AD.CreditAdvisory> CreditAdvisories => Set<AD.CreditAdvisory>();

    // Configuration
    public DbSet<CF.ScoringParameter> ScoringParameters => Set<CF.ScoringParameter>();
    public DbSet<CF.ScoringParameterHistory> ScoringParameterHistory => Set<CF.ScoringParameterHistory>();

    // Workflow
    public DbSet<WF.WorkflowDefinition> WorkflowDefinitions => Set<WF.WorkflowDefinition>();
    public DbSet<WF.WorkflowStage> WorkflowStages => Set<WF.WorkflowStage>();
    public DbSet<WF.WorkflowTransition> WorkflowTransitions => Set<WF.WorkflowTransition>();
    public DbSet<WF.WorkflowInstance> WorkflowInstances => Set<WF.WorkflowInstance>();
    public DbSet<WF.WorkflowTransitionLog> WorkflowTransitionLogs => Set<WF.WorkflowTransitionLog>();

    // Committee
    public DbSet<CM.CommitteeReview> CommitteeReviews => Set<CM.CommitteeReview>();
    public DbSet<CM.CommitteeMember> CommitteeMembers => Set<CM.CommitteeMember>();
    public DbSet<CM.CommitteeComment> CommitteeComments => Set<CM.CommitteeComment>();
    public DbSet<CM.StandingCommittee> StandingCommittees => Set<CM.StandingCommittee>();
    public DbSet<CM.StandingCommitteeMember> StandingCommitteeMembers => Set<CM.StandingCommitteeMember>();
    public DbSet<CM.CommitteeDocument> CommitteeDocuments => Set<CM.CommitteeDocument>();

    // Audit
    public DbSet<AU.AuditLog> AuditLogs => Set<AU.AuditLog>();
    public DbSet<AU.DataAccessLog> DataAccessLogs => Set<AU.DataAccessLog>();

    // LoanPack
    public DbSet<LP.LoanPack> LoanPacks => Set<LP.LoanPack>();

    // OfferLetter
    public DbSet<OL.OfferLetter> OfferLetters => Set<OL.OfferLetter>();

    // Notification
    public DbSet<NF.Notification> Notifications => Set<NF.Notification>();
    public DbSet<NF.NotificationTemplate> NotificationTemplates => Set<NF.NotificationTemplate>();

    // Consent
    public DbSet<CN.ConsentRecord> ConsentRecords => Set<CN.ConsentRecord>();

    // Location
    public DbSet<LO.Location> Locations => Set<LO.Location>();

    // NAMP
    public DbSet<NA.NampStagingRecord> NampStagingRecords => Set<NA.NampStagingRecord>();
    public DbSet<NA.NampRoutingConfig> NampRoutingConfigs => Set<NA.NampRoutingConfig>();
    public DbSet<NA.NampApplication> NampApplications => Set<NA.NampApplication>();
    public DbSet<NA.NampDocument> NampDocuments => Set<NA.NampDocument>();
    public DbSet<NA.NampStatusHistory> NampStatusHistory => Set<NA.NampStatusHistory>();
    public DbSet<NA.NampWorkflowConfig> NampWorkflowConfigs => Set<NA.NampWorkflowConfig>();
    public DbSet<NA.NampWorkflowInstance> NampWorkflowInstances => Set<NA.NampWorkflowInstance>();
    public DbSet<NA.NampGuarantor> NampGuarantors => Set<NA.NampGuarantor>();
    public DbSet<NA.NampDirector> NampDirectors => Set<NA.NampDirector>();
    public DbSet<NA.NampCollateral> NampCollaterals => Set<NA.NampCollateral>();
    public DbSet<NA.NampFinancialStatement> NampFinancialStatements => Set<NA.NampFinancialStatement>();
    public DbSet<NA.NampFinancialAppraisalReport> NampFinancialAppraisalReports => Set<NA.NampFinancialAppraisalReport>();
    public DbSet<NA.NampPreDeploymentChecklistTemplate> NampPreDeploymentChecklistTemplates => Set<NA.NampPreDeploymentChecklistTemplate>();
    public DbSet<NA.NampPreDeploymentChecklistItem> NampPreDeploymentChecklistItems => Set<NA.NampPreDeploymentChecklistItem>();
    public DbSet<NA.NampAdvisory> NampAdvisories => Set<NA.NampAdvisory>();
    public DbSet<NA.NampDocumentTemplate> NampDocumentTemplates => Set<NA.NampDocumentTemplate>();

    // Outbox
    public DbSet<CreditCheckOutboxEntry> CreditCheckOutbox => Set<CreditCheckOutboxEntry>();

    // RH-SHF — own loan track, independent of NAMP
    public DbSet<RH.RhshfCreditProfile> RhshfCreditProfiles => Set<RH.RhshfCreditProfile>();
    public DbSet<RH.RhshfEopLine> RhshfEopLines => Set<RH.RhshfEopLine>();
    public DbSet<RH.RhshfIssuedToken> RhshfIssuedTokens => Set<RH.RhshfIssuedToken>();
    public DbSet<RH.RhshfSupportingDocument> RhshfSupportingDocuments => Set<RH.RhshfSupportingDocument>();
    public DbSet<RH.RhshfAppraisal> RhshfAppraisals => Set<RH.RhshfAppraisal>();
    public DbSet<RH.RhshfRiskReview> RhshfRiskReviews => Set<RH.RhshfRiskReview>();
    public DbSet<RH.RhshfCommitteeReview> RhshfCommitteeReviews => Set<RH.RhshfCommitteeReview>();
    public DbSet<RH.RhshfCommitteeVote> RhshfCommitteeVotes => Set<RH.RhshfCommitteeVote>();
    public DbSet<RH.RhshfRatification> RhshfRatifications => Set<RH.RhshfRatification>();
    public DbSet<RH.RhshfOffer> RhshfOffers => Set<RH.RhshfOffer>();
    public DbSet<RH.RhshfOfferDocument> RhshfOfferDocuments => Set<RH.RhshfOfferDocument>();
    public DbSet<RH.RhshfLegalClearance> RhshfLegalClearances => Set<RH.RhshfLegalClearance>();
    public DbSet<RH.RhshfDisbursement> RhshfDisbursements => Set<RH.RhshfDisbursement>();
    public DbSet<RH.RhshfCallbackAttempt> RhshfCallbackAttempts => Set<RH.RhshfCallbackAttempt>();
    public DbSet<RH.RhshfCollateral> RhshfCollaterals => Set<RH.RhshfCollateral>();
    public DbSet<RH.RhshfCreditPaper> RhshfCreditPapers => Set<RH.RhshfCreditPaper>();
    public DbSet<RH.RhshfComment> RhshfComments => Set<RH.RhshfComment>();
    public DbSet<RH.RhshfGuarantor> RhshfGuarantors => Set<RH.RhshfGuarantor>();
    public DbSet<RH.RhshfFinancialStatement> RhshfFinancialStatements => Set<RH.RhshfFinancialStatement>();
    public DbSet<RH.RhshfLoanRecommendation> RhshfLoanRecommendations => Set<RH.RhshfLoanRecommendation>();
    public DbSet<RH.RhshfCollateralDocument> RhshfCollateralDocuments => Set<RH.RhshfCollateralDocument>();
    public DbSet<RH.RhshfDirectorCrossCheck> RhshfDirectorCrossChecks => Set<RH.RhshfDirectorCrossCheck>();
    public DbSet<RH.RhshfRoutingConfig> RhshfRoutingConfigs => Set<RH.RhshfRoutingConfig>();
    public DbSet<RH.RhshfPreDeploymentChecklistTemplate> RhshfPreDeploymentChecklistTemplates => Set<RH.RhshfPreDeploymentChecklistTemplate>();
    public DbSet<RH.RhshfPreDeploymentChecklistItem> RhshfPreDeploymentChecklistItems => Set<RH.RhshfPreDeploymentChecklistItem>();
    public DbSet<RH.RhshfAdvisory> RhshfAdvisories => Set<RH.RhshfAdvisory>();
    public DbSet<RH.RhshfDirector> RhshfDirectors => Set<RH.RhshfDirector>();
    public DbSet<RH.RhshfManagementStaff> RhshfManagementStaff => Set<RH.RhshfManagementStaff>();
    public DbSet<RH.RhshfProfilingFieldRequirement> RhshfProfilingFieldRequirements => Set<RH.RhshfProfilingFieldRequirement>();
    public DbSet<RH.RhshfFarmPlan> RhshfFarmPlans => Set<RH.RhshfFarmPlan>();
    public DbSet<RH.RhshfFinancialAppraisalReport> RhshfFinancialAppraisalReports => Set<RH.RhshfFinancialAppraisalReport>();
    public DbSet<RH.RhshfAppraisalThresholds> RhshfAppraisalThresholds => Set<RH.RhshfAppraisalThresholds>();
    public DbSet<RH.RhshfDocumentRequirement> RhshfDocumentRequirements => Set<RH.RhshfDocumentRequirement>();
    public DbSet<RH.RhshfStageConfirmation> RhshfStageConfirmations => Set<RH.RhshfStageConfirmation>();
    public DbSet<RH.RhshfStatusHistory> RhshfStatusHistory => Set<RH.RhshfStatusHistory>();
    public DbSet<RH.RhshfFinancingEop> RhshfFinancingEops => Set<RH.RhshfFinancingEop>();
    public DbSet<RH.RhshfScheduleFarmer> RhshfScheduleFarmers => Set<RH.RhshfScheduleFarmer>();
    public DbSet<RH.RhshfReasonCode> RhshfReasonCodes => Set<RH.RhshfReasonCode>();

    // Party-exposure lookup (CRMSQA#4): audit of every lookup, and batch progress
    public DbSet<PE.PartyExposureLookupLog> PartyExposureLookupLogs => Set<PE.PartyExposureLookupLog>();
    public DbSet<PE.PartyExposureBatch> PartyExposureBatches => Set<PE.PartyExposureBatch>();

    // Customer credit check (docs/Customer_Credit_Check.md): third-party consumers, their audit log, stored bureau reports.
    public DbSet<Domain.Aggregates.CustomerCheck.ApiConsumer> ApiConsumers => Set<Domain.Aggregates.CustomerCheck.ApiConsumer>();
    public DbSet<Domain.Aggregates.CustomerCheck.ApiConsumerSetupLink> ApiConsumerSetupLinks => Set<Domain.Aggregates.CustomerCheck.ApiConsumerSetupLink>();
    public DbSet<Domain.Aggregates.CustomerCheck.CustomerCheckLog> CustomerCheckLogs => Set<Domain.Aggregates.CustomerCheck.CustomerCheckLog>();
    public DbSet<Domain.Aggregates.CustomerCheck.CustomerBureauReport> CustomerBureauReports => Set<Domain.Aggregates.CustomerCheck.CustomerBureauReport>();
    public DbSet<Domain.Aggregates.CustomerCheck.CustomerCheckJob> CustomerCheckJobs => Set<Domain.Aggregates.CustomerCheck.CustomerCheckJob>();
    public DbSet<Domain.Aggregates.CustomerCheck.CustomerCheckPrice> CustomerCheckPrices => Set<Domain.Aggregates.CustomerCheck.CustomerCheckPrice>();

    // Credit checks staff run from the intranet (individual and company), kept apart from the partner jobs above,
    // and which roles may use a feature (Admin > Feature Access).
    public DbSet<Domain.Aggregates.CreditCheck.StaffCreditCheck> StaffCreditChecks => Set<Domain.Aggregates.CreditCheck.StaffCreditCheck>();
    public DbSet<Domain.Aggregates.Access.FeatureAccessRule> FeatureAccessRules => Set<Domain.Aggregates.Access.FeatureAccessRule>();

    // Vendor billing: every billable event (third-party call, partner check, loan milestone) and the dated rate card.
    public DbSet<Domain.Aggregates.Billing.BillingUsage> BillingUsages => Set<Domain.Aggregates.Billing.BillingUsage>();
    public DbSet<Domain.Aggregates.Billing.BillingRate> BillingRates => Set<Domain.Aggregates.Billing.BillingRate>();
    public DbSet<Domain.Aggregates.Billing.BillingStatement> BillingStatements => Set<Domain.Aggregates.Billing.BillingStatement>();
    public DbSet<Domain.Aggregates.Billing.BillingAlert> BillingAlerts => Set<Domain.Aggregates.Billing.BillingAlert>();

    // Loan repayment module controls (CRMS-LR-020): financial switches with their history, and versioned servicing policy.
    public DbSet<SV.FinancialSwitch> FinancialSwitches => Set<SV.FinancialSwitch>();
    public DbSet<SV.FinancialSwitchChange> FinancialSwitchChanges => Set<SV.FinancialSwitchChange>();
    public DbSet<SV.ServicingPolicyVersion> ServicingPolicyVersions => Set<SV.ServicingPolicyVersion>();

    // Loan servicing (CRMS-LR-003): the CRMS's record of each booked loan, one per case and cycle, and every booking attempt.
    public DbSet<SV.CreditFacility> CreditFacilities => Set<SV.CreditFacility>();
    public DbSet<SV.FacilityBookingAttempt> FacilityBookingAttempts => Set<SV.FacilityBookingAttempt>();
    // Canonical borrower cross-reference (CRMS-LR-018): identifiers only, added through its own set and never changed.
    public DbSet<SV.BorrowerPartyLink> BorrowerPartyLinks => Set<SV.BorrowerPartyLink>();
    // Booking requests and drawdowns (CRMS-LR-003): the maker-checker booking request with its append-only
    // history, and each drawdown on a facility's limit.
    public DbSet<SV.FacilityBookingRequest> FacilityBookingRequests => Set<SV.FacilityBookingRequest>();
    public DbSet<SV.FacilityBookingRequestEvent> FacilityBookingRequestEvents => Set<SV.FacilityBookingRequestEvent>();
    public DbSet<SV.FacilityDrawdown> FacilityDrawdowns => Set<SV.FacilityDrawdown>();

    // Servicing read-back (CRMS-LR-005, LR-006, LR-010): core banking's transactions and balances as the CRMS
    // last read them, the nightly debit failures, reconciliation runs and their exceptions, and the servicing
    // updates raised for the portal. Each is its own aggregate added through its own set, never through a
    // collection, so none needs the Modified-to-Added flip below.
    public DbSet<SV.LoanFinancialEvent> LoanFinancialEvents => Set<SV.LoanFinancialEvent>();
    public DbSet<SV.LoanBalanceProjection> LoanBalanceProjections => Set<SV.LoanBalanceProjection>();
    public DbSet<SV.ServicingDebitFailure> ServicingDebitFailures => Set<SV.ServicingDebitFailure>();
    public DbSet<SV.ServicingReconciliationRun> ServicingReconciliationRuns => Set<SV.ServicingReconciliationRun>();
    public DbSet<SV.ServicingReconciliationException> ServicingReconciliationExceptions => Set<SV.ServicingReconciliationException>();
    public DbSet<SV.ServicingPortalEvent> ServicingPortalEvents => Set<SV.ServicingPortalEvent>();
    // A resolution step is appended to an exception already loaded, so it does need the flip below.
    public DbSet<SV.ServicingExceptionResolutionStep> ServicingExceptionResolutionSteps => Set<SV.ServicingExceptionResolutionStep>();
    // A balance snapshot rebuilt from what the CRMS holds, requested by one person and confirmed by another
    // (CRMS-LR-005 SL-API). Its own aggregate, added through its own set.
    public DbSet<SV.ProjectionRebuildRequest> ServicingProjectionRebuilds => Set<SV.ProjectionRebuildRequest>();
    // Reversals, cancellations and exception management (CRMS-LR-014): correction requests with their audit (appended to a
    // loaded request, so in the flip below), and the evidence kept with an exception (appended to a loaded exception, so in
    // the flip below too).
    public DbSet<Domain.Aggregates.Corrections.FinancialCorrectionRequest> FinancialCorrectionRequests => Set<Domain.Aggregates.Corrections.FinancialCorrectionRequest>();
    public DbSet<Domain.Aggregates.Corrections.FinancialCorrectionAudit> FinancialCorrectionAudits => Set<Domain.Aggregates.Corrections.FinancialCorrectionAudit>();
    public DbSet<SV.FinancialExceptionEvidence> FinancialExceptionEvidence => Set<SV.FinancialExceptionEvidence>();

    // Money approvals (CRMS-LR-012): requests with their sealed versions, decisions, evidence and trail
    // (all four appended to a loaded request, so all four are in the flip below), the versioned matrix,
    // and acting assignments.
    public DbSet<Domain.Aggregates.Approvals.ApprovalRequest> ApprovalRequests => Set<Domain.Aggregates.Approvals.ApprovalRequest>();
    public DbSet<Domain.Aggregates.Approvals.ApprovalRequestVersion> ApprovalRequestVersions => Set<Domain.Aggregates.Approvals.ApprovalRequestVersion>();
    public DbSet<Domain.Aggregates.Approvals.ApprovalDecision> ApprovalDecisions => Set<Domain.Aggregates.Approvals.ApprovalDecision>();
    public DbSet<Domain.Aggregates.Approvals.ApprovalEvidence> ApprovalEvidence => Set<Domain.Aggregates.Approvals.ApprovalEvidence>();
    public DbSet<Domain.Aggregates.Approvals.ApprovalRequestEvent> ApprovalRequestEvents => Set<Domain.Aggregates.Approvals.ApprovalRequestEvent>();
    public DbSet<Domain.Aggregates.Approvals.ApprovalMatrixVersion> ApprovalMatrixVersions => Set<Domain.Aggregates.Approvals.ApprovalMatrixVersion>();
    public DbSet<Domain.Aggregates.Approvals.ApprovalDelegation> ApprovalDelegations => Set<Domain.Aggregates.Approvals.ApprovalDelegation>();
    // Product versions and programme mappings (CRMS-LR-002). Each is its own aggregate added through its own
    // set, never through a collection, so none needs the Modified-to-Added flip below.
    public DbSet<Domain.Aggregates.ProductCatalog.LoanProductVersion> LoanProductVersions => Set<Domain.Aggregates.ProductCatalog.LoanProductVersion>();
    public DbSet<Domain.Aggregates.ProductCatalog.ProgrammeProductMapping> ProgrammeProductMappings => Set<Domain.Aggregates.ProductCatalog.ProgrammeProductMapping>();
    public DbSet<Domain.Aggregates.ProductCatalog.ProductConfigurationChange> ProductConfigurationChanges => Set<Domain.Aggregates.ProductCatalog.ProductConfigurationChange>();
    public DbSet<Domain.Aggregates.ProductCatalog.ProductTermsException> ProductTermsExceptions => Set<Domain.Aggregates.ProductCatalog.ProductTermsException>();
    // Schedule versions (CRMS-LR-004): core banking's schedule of each booked loan, one version per change, never
    // edited, with its lines; and the two-person requests that change a schedule, with their steps.
    public DbSet<SV.ScheduleVersion> ScheduleVersions => Set<SV.ScheduleVersion>();
    public DbSet<SV.ScheduleVersionLine> ScheduleVersionLines => Set<SV.ScheduleVersionLine>();
    public DbSet<SV.ScheduleAmendmentRequest> ScheduleAmendmentRequests => Set<SV.ScheduleAmendmentRequest>();
    public DbSet<SV.ScheduleAmendmentStep> ScheduleAmendmentSteps => Set<SV.ScheduleAmendmentStep>();

    // The posting orchestrator (CRMS-LR-013): instructions with their attempts, confirmations and audit (all three
    // appended to a loaded instruction, so all three are in the flip below), the GL checks, the approved account
    // mappings and the per-loan posting locks.
    public DbSet<Domain.Aggregates.Posting.FinancialPostingInstruction> FinancialPostingInstructions => Set<Domain.Aggregates.Posting.FinancialPostingInstruction>();
    public DbSet<Domain.Aggregates.Posting.FinancialPostingAttempt> FinancialPostingAttempts => Set<Domain.Aggregates.Posting.FinancialPostingAttempt>();
    public DbSet<Domain.Aggregates.Posting.FinancialPostingConfirmation> FinancialPostingConfirmations => Set<Domain.Aggregates.Posting.FinancialPostingConfirmation>();
    public DbSet<Domain.Aggregates.Posting.FinancialPostingAudit> FinancialPostingAudits => Set<Domain.Aggregates.Posting.FinancialPostingAudit>();
    public DbSet<Domain.Aggregates.Posting.GlPostingReconciliation> GlPostingReconciliations => Set<Domain.Aggregates.Posting.GlPostingReconciliation>();
    public DbSet<Domain.Aggregates.Posting.PostingAccountMapping> PostingAccountMappings => Set<Domain.Aggregates.Posting.PostingAccountMapping>();
    public DbSet<Domain.Aggregates.Posting.PostingFacilityLock> PostingFacilityLocks => Set<Domain.Aggregates.Posting.PostingFacilityLock>();

    // Cash repayment and bank reconciliation (CRMS-LR-010): approved collection and virtual accounts, statement imports
    // and their lines, suspense items with their steps (appended to a loaded item, so in the flip below), payment
    // notices from the portal, the cash audit trail and the collection-account reconciliation runs.
    public DbSet<Domain.Aggregates.Cash.CashCollectionAccount> CashCollectionAccounts => Set<Domain.Aggregates.Cash.CashCollectionAccount>();
    public DbSet<Domain.Aggregates.Cash.CashStatementImport> CashStatementImports => Set<Domain.Aggregates.Cash.CashStatementImport>();
    public DbSet<Domain.Aggregates.Cash.CashStatementLine> CashStatementLines => Set<Domain.Aggregates.Cash.CashStatementLine>();
    public DbSet<Domain.Aggregates.Cash.CashSuspenseItem> CashSuspenseItems => Set<Domain.Aggregates.Cash.CashSuspenseItem>();
    public DbSet<Domain.Aggregates.Cash.CashSuspenseAction> CashSuspenseActions => Set<Domain.Aggregates.Cash.CashSuspenseAction>();
    public DbSet<Domain.Aggregates.Cash.CashPaymentNotice> CashPaymentNotices => Set<Domain.Aggregates.Cash.CashPaymentNotice>();
    public DbSet<Domain.Aggregates.Cash.CashAuditEntry> CashAuditEntries => Set<Domain.Aggregates.Cash.CashAuditEntry>();
    public DbSet<Domain.Aggregates.Cash.CashReconciliationRun> CashReconciliationRuns => Set<Domain.Aggregates.Cash.CashReconciliationRun>();

    // Mixed cash and grain repayment (CRMS-LR-011): the per-loan repayment reservations every channel shares, with
    // their running total, the excess-value cases and one append-only audit for both. None is a child collection of a
    // loaded aggregate (each is added through its own set), so none needs the flip below.
    public DbSet<SV.RepaymentReservation> RepaymentReservations => Set<SV.RepaymentReservation>();
    public DbSet<SV.FacilityReservationLedger> FacilityReservationLedgers => Set<SV.FacilityReservationLedger>();
    public DbSet<SV.ExcessValueCase> ExcessValueCases => Set<SV.ExcessValueCase>();
    public DbSet<SV.MixedRepaymentAudit> MixedRepaymentAudits => Set<SV.MixedRepaymentAudit>();
    // GMP batch classification and settlement exclusivity (CRMS-LR-007): the portal's grain allocations with their
    // messages and audit (both appended to a loaded allocation, so both are in the flip below), the exclusivity register
    // per economic quantity. The per-loan reservations are mixed repayment's (above).
    public DbSet<Domain.Aggregates.Grain.GrainAllocation> GrainAllocations => Set<Domain.Aggregates.Grain.GrainAllocation>();
    public DbSet<Domain.Aggregates.Grain.GrainAllocationMessage> GrainAllocationMessages => Set<Domain.Aggregates.Grain.GrainAllocationMessage>();
    public DbSet<Domain.Aggregates.Grain.GrainAllocationAudit> GrainAllocationAudits => Set<Domain.Aggregates.Grain.GrainAllocationAudit>();
    public DbSet<Domain.Aggregates.Grain.GrainQuantityLedger> GrainQuantityLedgers => Set<Domain.Aggregates.Grain.GrainQuantityLedger>();
    // Warehouse receipts and commodity valuation (CRMS-LR-008): each receipt's verification record with its history
    // (history lines are appended to a loaded receipt, so they are in the flip below), the price versions, the route
    // allocations with their valuation lines (added with the allocation), the pledges and the relayed status notices.
    public DbSet<Domain.Aggregates.Commodity.WarehouseReceiptVerification> WarehouseReceiptVerifications => Set<Domain.Aggregates.Commodity.WarehouseReceiptVerification>();
    public DbSet<Domain.Aggregates.Commodity.WarehouseReceiptVerificationEvent> WarehouseReceiptVerificationEvents => Set<Domain.Aggregates.Commodity.WarehouseReceiptVerificationEvent>();
    public DbSet<Domain.Aggregates.Commodity.CommodityPriceVersion> CommodityPriceVersions => Set<Domain.Aggregates.Commodity.CommodityPriceVersion>();
    public DbSet<Domain.Aggregates.Commodity.CommodityValuation> CommodityValuations => Set<Domain.Aggregates.Commodity.CommodityValuation>();
    public DbSet<Domain.Aggregates.Commodity.CommodityValuationItem> CommodityValuationItems => Set<Domain.Aggregates.Commodity.CommodityValuationItem>();
    public DbSet<Domain.Aggregates.Commodity.WarehouseReceiptPledge> WarehouseReceiptPledges => Set<Domain.Aggregates.Commodity.WarehouseReceiptPledge>();
    public DbSet<Domain.Aggregates.Commodity.ReceiptStatusNotice> ReceiptStatusNotices => Set<Domain.Aggregates.Commodity.ReceiptStatusNotice>();
    // Historical FAC onboarding and opening-balance certification (CRMS-LR-015): the onboarding cases with their audit, the
    // reconstructed snapshots with their source attributions (written with the snapshot), the claims that keep each source
    // record to one facility, the certifications, and the portal's evidence packs with their records. Audit rows and
    // attributions are append-only and are in the flip below.
    public DbSet<SV.HistoricalFacilityOnboarding> HistoricalFacilityOnboardings => Set<SV.HistoricalFacilityOnboarding>();
    public DbSet<SV.HistoricalOnboardingAudit> HistoricalOnboardingAudits => Set<SV.HistoricalOnboardingAudit>();
    public DbSet<SV.HistoricalFinancialSnapshot> HistoricalFinancialSnapshots => Set<SV.HistoricalFinancialSnapshot>();
    public DbSet<SV.HistoricalSourceAttribution> HistoricalSourceAttributions => Set<SV.HistoricalSourceAttribution>();
    public DbSet<SV.HistoricalSourceClaim> HistoricalSourceClaims => Set<SV.HistoricalSourceClaim>();
    public DbSet<SV.OpeningBalanceCertification> OpeningBalanceCertifications => Set<SV.OpeningBalanceCertification>();
    public DbSet<SV.HistoricalEvidencePack> HistoricalEvidencePacks => Set<SV.HistoricalEvidencePack>();
    public DbSet<SV.HistoricalEvidenceRecord> HistoricalEvidenceRecords => Set<SV.HistoricalEvidenceRecord>();
    // FAC statements and schedule documents (CRMS-LR-016), and the log of every access to them. Each is its own aggregate
    // added through its own set, never through a collection, so neither needs the Modified-to-Added flip below.
    public DbSet<SV.FacStatement> FacStatements => Set<SV.FacStatement>();
    public DbSet<SV.FacDocumentAccess> FacDocumentAccessLog => Set<SV.FacDocumentAccess>();
    // Portfolio reporting (CRMS-LR-017): snapshots with their per-currency totals and checks (added with the snapshot as it
    // completes, so both are in the flip below), the facility risk and recovery rows (added through their own sets), recovery
    // cases with their actions (appended to a loaded case: in the flip), exports, programme grants, the portal's attribute
    // messages and the reporting audit.
    public DbSet<Domain.Aggregates.Portfolio.PortfolioReportingSnapshot> PortfolioReportingSnapshots => Set<Domain.Aggregates.Portfolio.PortfolioReportingSnapshot>();
    public DbSet<Domain.Aggregates.Portfolio.PortfolioSnapshotTotal> PortfolioSnapshotTotals => Set<Domain.Aggregates.Portfolio.PortfolioSnapshotTotal>();
    public DbSet<Domain.Aggregates.Portfolio.PortfolioSnapshotCheck> PortfolioSnapshotChecks => Set<Domain.Aggregates.Portfolio.PortfolioSnapshotCheck>();
    public DbSet<Domain.Aggregates.Portfolio.FacilityRiskSnapshot> FacilityRiskSnapshots => Set<Domain.Aggregates.Portfolio.FacilityRiskSnapshot>();
    public DbSet<Domain.Aggregates.Portfolio.PortfolioRecoverySnapshot> PortfolioRecoverySnapshots => Set<Domain.Aggregates.Portfolio.PortfolioRecoverySnapshot>();
    public DbSet<Domain.Aggregates.Portfolio.RecoveryCase> RecoveryCases => Set<Domain.Aggregates.Portfolio.RecoveryCase>();
    public DbSet<Domain.Aggregates.Portfolio.RecoveryCaseAction> RecoveryCaseActions => Set<Domain.Aggregates.Portfolio.RecoveryCaseAction>();
    public DbSet<Domain.Aggregates.Portfolio.PortfolioReportingAudit> PortfolioReportingAudits => Set<Domain.Aggregates.Portfolio.PortfolioReportingAudit>();
    public DbSet<Domain.Aggregates.Portfolio.PortfolioFacilityAttribute> PortfolioFacilityAttributes => Set<Domain.Aggregates.Portfolio.PortfolioFacilityAttribute>();
    public DbSet<Domain.Aggregates.Portfolio.PortfolioExport> PortfolioExports => Set<Domain.Aggregates.Portfolio.PortfolioExport>();
    public DbSet<Domain.Aggregates.Portfolio.PortfolioAccessGrant> PortfolioAccessGrants => Set<Domain.Aggregates.Portfolio.PortfolioAccessGrant>();
    // Programme financing adapters (CRMS-LR-019): participants, product policies, applications with their member allocations and
    // guarantee references (both appended to a loaded application: in the flip below), facility mappings, the integration audit and
    // repayment attributions (each added through its own set).
    public DbSet<Domain.Aggregates.Programmes.ProgrammeParticipant> ProgrammeParticipants => Set<Domain.Aggregates.Programmes.ProgrammeParticipant>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeProductPolicy> ProgrammeProductPolicies => Set<Domain.Aggregates.Programmes.ProgrammeProductPolicy>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeFinancingApplication> ProgrammeFinancingApplications => Set<Domain.Aggregates.Programmes.ProgrammeFinancingApplication>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeMemberAllocation> ProgrammeMemberAllocations => Set<Domain.Aggregates.Programmes.ProgrammeMemberAllocation>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeGuaranteeReference> ProgrammeGuaranteeReferences => Set<Domain.Aggregates.Programmes.ProgrammeGuaranteeReference>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeFacilityMapping> ProgrammeFacilityMappings => Set<Domain.Aggregates.Programmes.ProgrammeFacilityMapping>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeIntegrationAudit> ProgrammeIntegrationAudits => Set<Domain.Aggregates.Programmes.ProgrammeIntegrationAudit>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeRepaymentAttribution> ProgrammeRepaymentAttributions => Set<Domain.Aggregates.Programmes.ProgrammeRepaymentAttribution>();
    // NAPEIFP (CRMS-LR-019 slice B): energy assets with their installation evidence, and the REA subsidy with its own ledger rows. The
    // ledger rows are added through their own set (never a child collection of a loaded subsidy), so nothing here needs the flip below.
    public DbSet<Domain.Aggregates.Programmes.ProgrammeAsset> ProgrammeAssets => Set<Domain.Aggregates.Programmes.ProgrammeAsset>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeSubsidy> ProgrammeSubsidies => Set<Domain.Aggregates.Programmes.ProgrammeSubsidy>();
    public DbSet<Domain.Aggregates.Programmes.ProgrammeSubsidyEntry> ProgrammeSubsidyEntries => Set<Domain.Aggregates.Programmes.ProgrammeSubsidyEntry>();
    // Who an asset's collections belong to, by date (NAP-003, NAP-010): rows only added, through their own set.
    public DbSet<Domain.Aggregates.Programmes.ProgrammeAssetBeneficiaryPeriod> ProgrammeAssetBeneficiaryPeriods => Set<Domain.Aggregates.Programmes.ProgrammeAssetBeneficiaryPeriod>();

    // Release certification (CRMS-LR-020): gates with their criteria (created with the gate, then edited in place), BOA
    // signatories and history rows (appended to a loaded gate: in the flip below); imported test runs and evidence lines and
    // shadow postings, each added through its own set.
    public DbSet<Domain.Aggregates.Certification.ReleaseGate> ReleaseGates => Set<Domain.Aggregates.Certification.ReleaseGate>();
    public DbSet<Domain.Aggregates.Certification.ReleaseGateCriterion> ReleaseGateCriteria => Set<Domain.Aggregates.Certification.ReleaseGateCriterion>();
    public DbSet<Domain.Aggregates.Certification.ReleaseGateSignatory> ReleaseGateSignatories => Set<Domain.Aggregates.Certification.ReleaseGateSignatory>();
    public DbSet<Domain.Aggregates.Certification.ReleaseGateEvent> ReleaseGateEvents => Set<Domain.Aggregates.Certification.ReleaseGateEvent>();
    public DbSet<Domain.Aggregates.Certification.ReleaseTestRun> ReleaseTestRuns => Set<Domain.Aggregates.Certification.ReleaseTestRun>();
    public DbSet<Domain.Aggregates.Certification.ReleaseEvidenceRecord> ReleaseEvidenceRecords => Set<Domain.Aggregates.Certification.ReleaseEvidenceRecord>();
    public DbSet<Domain.Aggregates.Certification.ShadowPostingRecord> ShadowPostingRecords => Set<Domain.Aggregates.Certification.ShadowPostingRecord>();
    public DbSet<Domain.Aggregates.Certification.PilotDailySlot> PilotDailySlots => Set<Domain.Aggregates.Certification.PilotDailySlot>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CRMSDbContext).Assembly);
    }

    /// <inheritdoc />
    public void DiscardChanges() => ChangeTracker.Clear();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // EF Core attaches new entities discovered through collection navigations with non-default
        // GUID keys as Modified (not Added), generating UPDATE for non-existent rows.
        // These types are immutable (append-only), so Modified state always means a new record.
        // A grain allocation's messages and audit rows are appended to a loaded allocation and never edited (CRMS-LR-007),
        // except a message's answer, written in the same save as the message itself.
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Grain.GrainAllocationMessage>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await GrainAllocationMessages.AnyAsync(m => m.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Grain.GrainAllocationAudit>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // A release gate's BOA signatories and history rows are appended to a loaded gate and never edited (CRMS-LR-020).
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Certification.ReleaseGateSignatory>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Certification.ReleaseGateEvent>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // A historical onboarding's audit rows and a snapshot's source attributions are written once and never changed
        // (CRMS-LR-015 DOD-10, HIST-030).
        foreach (var entry in ChangeTracker.Entries<SV.HistoricalOnboardingAudit>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<SV.HistoricalSourceAttribution>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        // Portfolio reporting (CRMS-LR-017): a recovery case's actions are appended to a loaded case, and a snapshot's totals and
        // checks are added to the snapshot when it completes, after it was first saved as Building. All are written once.
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Portfolio.RecoveryCaseAction>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Portfolio.PortfolioSnapshotTotal>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Portfolio.PortfolioSnapshotCheck>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        foreach (var entry in ChangeTracker.Entries<NA.NampStatusHistory>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // The appraisal and risk pass records are append-only for the same reason as the status
        // history above, and hit the same trap: a new one added through the collection navigation is
        // tracked as Modified, so SaveChanges issues an UPDATE against a row that does not exist and
        // fails with "expected to affect 1 row(s), but actually affected 0".
        foreach (var entry in ChangeTracker.Entries<NA.NampFinancialAppraisalRecord>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<NA.NampRiskReviewRecord>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<ApplicationUserRole>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // A bureau report's children are written once and never changed. The NAMP and RH-SHF checks
        // save the report before the SmartComply call and add the sections, accounts and score
        // factors afterwards, which is exactly the navigation-discovery case above.
        foreach (var entry in ChangeTracker.Entries<BureauReportSection>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<BureauAccount>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<BureauScoreFactor>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<CM.CommitteeComment>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<CM.StandingCommitteeMember>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // RhshfIssuedToken is NOT append-only like the others here — Consume() legitimately
        // UPDATEs an existing row's ConsumedAt. A blanket Modified->Added flip (like the ones
        // above) would wrongly re-INSERT that already-existing row, causing a duplicate-key error
        // (confirmed live: "Duplicate entry ... for key 'rhshfissuedtokens.PRIMARY'"). An earlier
        // fix tried distinguishing the two cases via e.Properties.All(p => p.IsModified) — reasoning
        // that a genuinely new token mis-tracked via navigation-discovery has no real DB snapshot to
        // diff against, so EF would mark every property modified, while a genuinely EXISTING token
        // loaded then Consume()'d would only show the properties that really changed. That heuristic
        // turned out unreliable in practice (confirmed live: resubmitting the same submissionId in
        // SubmitConsolidatedEopHandler — which loads the existing profile with its existing token
        // already tracked, then calls IssueToken() to append a second, genuinely new token — threw
        // DbUpdateConcurrencyException, "0 rows affected", because EF still reported every property
        // on the new token as modified AND left it in the Modified state). Ask the database directly
        // instead — deterministic regardless of how EF's change tracker happens to snapshot the
        // entity, at the cost of one extra indexed lookup only for the (normally at most one)
        // ambiguous entry per SaveChanges call.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfIssuedToken>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await RhshfIssuedTokens.AnyAsync(t => t.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<RH.RhshfEopLine>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // RhshfSupportingDocument was append-only until reviewers could verify or reject one; that is
        // a real UPDATE, which the blanket flip would turn into a duplicate-key insert. Same database
        // existence check as RhshfDirector below.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfSupportingDocument>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await RhshfSupportingDocuments.AnyAsync(d => d.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }
        // RhshfManagementStaff is edited in place by the FAC, so it takes the existence check too.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfManagementStaff>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await RhshfManagementStaff.AnyAsync(m => m.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }
        // RhshfAppraisal/RhshfRiskReview ARE genuinely append-only (unlike RhshfIssuedToken above) —
        // never updated after creation, so the blanket flip is safe here.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfAppraisal>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<RH.RhshfRiskReview>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // RhshfCommitteeVote is genuinely append-only (never updated after being cast).
        // RhshfCommitteeReview itself is NOT in this list — it's an independent aggregate root
        // loaded/tracked via its own DbSet, not discovered through another aggregate's navigation,
        // so it never hits this mis-tracking bug in the first place (see RhshfIssuedToken's comment
        // above for the contrast: that one WAS a child entity of RhshfCreditProfile).
        foreach (var entry in ChangeTracker.Entries<RH.RhshfCommitteeVote>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // RhshfRatification is genuinely append-only (never updated after creation). RhshfOffer is
        // NOT in this list — own aggregate root, own DbSet, same reasoning as RhshfCommitteeReview.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfRatification>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // RhshfOfferDocument is genuinely append-only (never updated after creation).
        foreach (var entry in ChangeTracker.Entries<RH.RhshfOfferDocument>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // RhshfDisbursement is genuinely append-only (never updated after creation) — a retry
        // creates a NEW row, same reasoning as RhshfAppraisal/RhshfRiskReview above.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfDisbursement>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // RhshfCollateralDocument is genuinely append-only (never updated after creation) — same
        // navigation-discovery mis-tracking risk as RhshfOfferDocument when a document is added to
        // an already-loaded, already-tracked RhshfCollateral.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfCollateralDocument>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // RhshfPreDeploymentChecklistItem is NOT append-only — SeedPreDeploymentChecklist creates it,
        // then ConfirmPreDeploymentChecklistItem legitimately UPDATEs it one or more times afterward.
        // Same ambiguity as RhshfIssuedToken above, same fix: ask the database directly.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfPreDeploymentChecklistItem>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await RhshfPreDeploymentChecklistItems.AnyAsync(i => i.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }
        // RhshfDirector is likewise NOT append-only — RefreshCacFields/UpdateBvn/UpdateShareholding
        // legitimately UPDATE existing rows, so the same DB existence check applies rather than a
        // blanket Modified->Added flip.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfDirector>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await RhshfDirectors.AnyAsync(d => d.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }
        // Farm plans and appraisal reports are both edited in place (Update / re-save for the same
        // cycle), so they take the same DB existence check rather than a blanket Modified->Added flip.
        // RhshfStageConfirmation is genuinely append-only — a confirmation is never revised.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfStageConfirmation>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // Status history is append-only for the same reason, and more strongly: an audit
        // trail whose rows can be rewritten is not an audit trail.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfStatusHistory>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // The itemised breakdown is written once and never edited, but since CRMSQA#2 it can arrive
        // on an already-loaded case (a late breakdown, or the per-EOP back-fill), which is exactly
        // the append that gets mis-tracked as Modified. A line's amounts are never edited, but the
        // portal-detail back-fill fills its read-only fields in place, so lines take the database
        // existence check (one query for all of them) rather than a blanket flip.
        var modifiedLines = ChangeTracker.Entries<RH.RhshfFinancingLine>()
            .Where(e => e.State == EntityState.Modified).ToList();
        if (modifiedLines.Count > 0)
        {
            var ids = modifiedLines.Select(e => e.Entity.Id).ToList();
            var stored = await Set<RH.RhshfFinancingLine>().AsNoTracking()
                .Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(cancellationToken);
            foreach (var entry in modifiedLines.Where(e => !stored.Contains(e.Entity.Id)))
                entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<RH.RhshfFinancingCharge>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<RH.RhshfFinancingEop>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // An EOP amendment (CRMSQA#3): append-only, written once.
        foreach (var entry in ChangeTracker.Entries<RH.RhshfEopAmendment>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<RH.RhshfFarmPlan>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await RhshfFarmPlans.AnyAsync(p => p.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<RH.RhshfFinancialAppraisalReport>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await RhshfFinancialAppraisalReports.AnyAsync(r => r.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }

        // Statement lines are written once, after the statement row already exists, and never edited.
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Billing.BillingStatementLine>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        // An approval request's sealed versions, decisions, evidence and trail are appended to a loaded
        // request and never edited afterwards.
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Approvals.ApprovalRequestVersion>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Approvals.ApprovalDecision>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Approvals.ApprovalEvidence>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Approvals.ApprovalRequestEvent>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        // A financial switch's history: every request and decision adds a row to a switch already
        // loaded, and no row is ever changed afterwards.
        foreach (var entry in ChangeTracker.Entries<SV.FinancialSwitchChange>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        // Booking attempts are appended to a loaded facility and never edited afterwards.
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Servicing.FacilityBookingAttempt>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await FacilityBookingAttempts.AnyAsync(a => a.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }

        // A booking request's history is appended to a loaded request and never edited (CRMS-LR-003 FR-018).
        foreach (var entry in ChangeTracker.Entries<SV.FacilityBookingRequestEvent>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        // A drawdown is appended to a loaded facility, and then moves on (approved, sent, confirmed): ask the
        // database which case this is, as for the booking attempts above.
        foreach (var entry in ChangeTracker.Entries<SV.FacilityDrawdown>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await FacilityDrawdowns.AnyAsync(d => d.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }

        // A reconciliation exception's resolution steps are appended to a loaded exception and never
        // edited afterwards.
        foreach (var entry in ChangeTracker.Entries<SV.ServicingExceptionResolutionStep>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        // A schedule amendment's steps are appended to a loaded request and never edited afterwards.
        foreach (var entry in ChangeTracker.Entries<SV.ScheduleAmendmentStep>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // Schedule version lines are written with their version and never changed. A line is only ever new
        // when its version is, but it is listed here so a version built on a tracked graph is never updated.
        foreach (var entry in ChangeTracker.Entries<SV.ScheduleVersionLine>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await ScheduleVersionLines.AnyAsync(l => l.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }

        // A posting instruction's attempts, confirmations and audit rows are appended to a loaded instruction and
        // never edited afterwards (CRMS-LR-013).
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Posting.FinancialPostingAttempt>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Posting.FinancialPostingConfirmation>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Posting.FinancialPostingAudit>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // A warehouse receipt's history lines are appended to a loaded receipt and never edited (CRMS-LR-008 EWR-024).
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Commodity.WarehouseReceiptVerificationEvent>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // Valuation lines are written with their allocation and never edited; listed for the same reason.
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Commodity.CommodityValuationItem>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        // A suspense item's steps (CRMS-LR-010) are appended to a loaded item.
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Cash.CashSuspenseAction>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        // A correction's audit rows and an exception's evidence are appended to a loaded aggregate and never edited (CRMS-LR-014).
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Corrections.FinancialCorrectionAudit>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<SV.FinancialExceptionEvidence>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }

        // CRMS-LR-019: a programme application's guarantee references are appended to a loaded application and never edited. Its member
        // allocations are appended too but then move on (sub-limit, approval), so only one not yet in the database is new.
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Programmes.ProgrammeGuaranteeReference>()
            .Where(e => e.State == EntityState.Modified))
        {
            entry.State = EntityState.Added;
        }
        foreach (var entry in ChangeTracker.Entries<Domain.Aggregates.Programmes.ProgrammeMemberAllocation>()
            .Where(e => e.State == EntityState.Modified))
        {
            var existsInDb = await ProgrammeMemberAllocations.AnyAsync(a => a.Id == entry.Entity.Id, cancellationToken);
            if (!existsInDb)
                entry.State = EntityState.Added;
        }

        return await base.SaveChangesAsync(cancellationToken);
    }
}
