using CRMS.Application.Identity.Interfaces;
using CRMS.Application.Namp.Interfaces;
using CRMS.Application.Notification.Interfaces;
using CRMS.Application.Notification.Services;
using CRMS.Domain.Aggregates.Committee;
using CRMS.Domain.Aggregates.Configuration;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Aggregates.LoanApplication;
using CRMS.Domain.Aggregates.Notification;
using CRMS.Domain.Aggregates.Workflow;
using CRMS.Domain.Common;
using CRMS.Domain.Configuration;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Infrastructure.BackgroundServices;
using CRMS.Application.Advisory.Interfaces;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Infrastructure.Events;
using CRMS.Infrastructure.Events.Handlers;
using CRMS.Infrastructure.ExternalServices;
using CRMS.Infrastructure.ExternalServices.Namp;
using CRMS.Infrastructure.ExternalServices.AI;
using CRMS.Infrastructure.ExternalServices.AIServices;
using CRMS.Infrastructure.ExternalServices.CoreBanking;
using CRMS.Infrastructure.ExternalServices.CreditBureau;
using CRMS.Infrastructure.ExternalServices.FineractDirect;
using CRMS.Infrastructure.ExternalServices.SmartComply;
using CRMS.Infrastructure.ExternalServices.Notifications;
using CRMS.Application.Configuration.Commands;
using CRMS.Application.Configuration.Queries;
using CRMS.Application.Reporting.Interfaces;
using CRMS.Infrastructure.Services;
using CRMS.Infrastructure.Identity;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Namp;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Polly;
using Polly.Extensions.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure;

public static class DependencyInjection
{
    /// <summary>The application name both hosts share for data protection, so one key ring serves them both.</summary>
    public const string DataProtectionApplicationName = "CRMS";

    /// <summary>
    /// ASP.NET data protection with its key ring kept in the database (the DataProtectionKeys table), not in the container's file
    /// system. Without it every restart or deploy made a new key and every signed link already sent (a FAC document link, a
    /// portal download address, an evidence link) stopped working. Both hosts call this, under the same application name.
    /// </summary>
    public static IServiceCollection AddCrmsDataProtection(this IServiceCollection services)
    {
        services.AddDataProtection()
            .PersistKeysToDbContext<CRMSDbContext>()
            .SetApplicationName(DataProtectionApplicationName);
        return services;
    }

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString, IConfiguration configuration)
    {
        var serverVersion = ServerVersion.AutoDetect(connectionString);

        // Domain Event Infrastructure (registered before DbContext to break circular dependency)
        services.AddSingleton<DomainEventPublishingInterceptor>();
        services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();

        services.AddDbContext<CRMSDbContext>((serviceProvider, options) =>
        {
            var interceptor = serviceProvider.GetRequiredService<DomainEventPublishingInterceptor>();
            options.UseMySql(connectionString, serverVersion,
                        mySqlOptions => mySqlOptions.EnableRetryOnFailure(
                            maxRetryCount: 3,
                            maxRetryDelay: TimeSpan.FromSeconds(5),
                            errorNumbersToAdd: null))
                   .AddInterceptors(interceptor);
        });

        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<CRMSDbContext>());

        // Domain Event Handlers - Critical Flows to Audit
        services.AddScoped<IDomainEventHandler<WorkflowTransitionedEvent>, WorkflowTransitionAuditHandler>();
        services.AddScoped<IDomainEventHandler<CommitteeVoteCastEvent>, CommitteeVoteAuditHandler>();
        services.AddScoped<IDomainEventHandler<CommitteeDecisionRecordedEvent>, CommitteeDecisionAuditHandler>();
        services.AddScoped<IDomainEventHandler<ScoringParameterChangeApprovedEvent>, ScoringParameterChangeAuditHandler>();
        services.AddScoped<IDomainEventHandler<LoanApplicationCreatedEvent>, LoanApplicationCreatedAuditHandler>();
        services.AddScoped<IDomainEventHandler<LoanApplicationApprovedEvent>, LoanApplicationApprovedAuditHandler>();
        // Credit Bureau Audit Handlers (NDPA/CBN compliance)
        services.AddScoped<IDomainEventHandler<CreditAnalysisStartedEvent>, CreditAnalysisStartedAuditHandler>();
        services.AddScoped<IDomainEventHandler<BureauReportRequestedEvent>, BureauReportRequestedAuditHandler>();
        services.AddScoped<IDomainEventHandler<BureauReportCompletedEvent>, BureauReportCompletedAuditHandler>();
        
        // ProductCatalog
        services.AddScoped<ILoanProductRepository, LoanProductRepository>();
        
        // Identity
        services.AddScoped<IUserRepository, UserRepository>();
        // Scoped, not singleton — the lookup must refresh between requests so renamed users show
        // their current name (see UserNameResolver's class comment).
        services.AddScoped<Application.Common.IUserNameResolver, Services.UserNameResolver>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IPermissionRepository, PermissionRepository>();
        services.Configure<Identity.JwtSettings>(configuration.GetSection("JwtSettings"));
        // The loan-servicing corrections (CRMSQA#6-#9) are financial switches (FinancialSwitchNames), read
        // from the database where they are used, not configuration: two people turn each one on.
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IAuthService, AuthService>();

        // Reusable handler that logs every third-party HTTP call — method, URL, request + response
        // bodies, status, timing — at Information (secrets redacted, headers never logged).
        // Toggle with ThirdPartyApi:LogPayloads (default on).
        services.AddTransient<ThirdPartyApiLoggingHandler>();

        // Core Banking — real CBS API or mock based on config
        var cbsSection = configuration.GetSection(CoreBankingSettings.SectionName);
        if (cbsSection.Exists() && !cbsSection.GetValue<bool>("UseMock"))
        {
            services.Configure<CoreBankingSettings>(cbsSection);
            services.AddTransient<CoreBankingAuthHandler>();
            services.AddHttpClient<ICoreBankingService, CoreBankingService>(client =>
                {
                    client.BaseAddress = new Uri(cbsSection.GetValue<string>("BaseUrl") ?? "");
                    client.Timeout = TimeSpan.FromSeconds(cbsSection.GetValue<int>("TimeoutSeconds", 30));
                })
                .AddHttpMessageHandler<ThirdPartyApiLoggingHandler>()
                .AddHttpMessageHandler<CoreBankingAuthHandler>()
                .AddPolicyHandler(GetCoreBankingRetryPolicy());
        }
        else
        {
            services.AddScoped<ICoreBankingService, MockCoreBankingService>();
        }

        // Fineract Direct — direct Fineract API for schedule preview + customer exposure
        var fineractSection = configuration.GetSection(FineractDirectSettings.SectionName);
        if (configuration.GetValue<bool>("CoreBanking:UseSimulator"))
        {
            // The in-memory core banking (loans, transactions, GL, standing instructions) behind the real
            // client, so nothing reaches the sandbox. Off unless set; state lasts until the app restarts.
            services.AddSingleton(_ => new ExternalServices.FineractDirect.Simulator.CoreBankingSimulator().WithDemoData());
            services.AddHttpClient<IFineractDirectService, FineractDirectService>(client =>
                    client.BaseAddress = new Uri(ExternalServices.FineractDirect.Simulator.CoreBankingSimulator.BaseAddress))
                .ConfigurePrimaryHttpMessageHandler(sp => new ExternalServices.FineractDirect.Simulator.SimulatedFineractHandler(
                    sp.GetRequiredService<ExternalServices.FineractDirect.Simulator.CoreBankingSimulator>()));
        }
        else if (fineractSection.Exists() && !fineractSection.GetValue<bool>("UseMock"))
        {
            services.Configure<FineractDirectSettings>(fineractSection);
            services.AddTransient<FineractDirectAuthHandler>();
            services.AddHttpClient<IFineractDirectService, FineractDirectService>(client =>
                {
                    var baseUrl = fineractSection.GetValue<string>("BaseUrl") ?? "";
                    if (!baseUrl.EndsWith("/")) baseUrl += "/";
                    client.BaseAddress = new Uri(baseUrl);
                    client.Timeout = TimeSpan.FromSeconds(fineractSection.GetValue<int>("TimeoutSeconds", 30));
                })
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (message, cert, chain, errors) =>
                        errors == System.Net.Security.SslPolicyErrors.None ||
                        errors == System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch
                })
                .AddHttpMessageHandler<ThirdPartyApiLoggingHandler>()
                .AddHttpMessageHandler<FineractDirectAuthHandler>()
                .AddPolicyHandler(GetCoreBankingRetryPolicy());
        }
        else
        {
            services.AddScoped<IFineractDirectService, MockFineractDirectService>();
        }

        // LoanApplication
        services.AddScoped<ILoanApplicationRepository, LoanApplicationRepository>();
        services.AddScoped<ILoanApplicationDocumentRepository, LoanApplicationDocumentRepository>();

        // StatementAnalysis
        services.AddScoped<IBankStatementRepository, BankStatementRepository>();

        // CreditBureau - Legacy CreditRegistry Provider
        services.AddScoped<IBureauReportRepository, BureauReportRepository>();
        var creditRegistrySection = configuration.GetSection(CreditRegistrySettings.SectionName);
        if (creditRegistrySection.Exists() && !creditRegistrySection.GetValue<bool>("UseMock"))
        {
            services.Configure<CreditRegistrySettings>(creditRegistrySection);
            services.AddHttpClient<ICreditBureauProvider, CreditRegistryProvider>()
                .AddHttpMessageHandler<ThirdPartyApiLoggingHandler>();
        }
        else
        {
            services.AddScoped<ICreditBureauProvider, MockCreditBureauProvider>();
        }

        // SmartComply Provider (new comprehensive credit bureau integration). Registered by concrete
        // type and handed out behind the billing wrapper, so every call, real or mock, from either
        // host, leaves a usage row for Billing.
        var smartComplySection = configuration.GetSection(SmartComplySettings.SectionName);
        // Bound whether or not the mock is in use: the ConsolidatedCredit switch and the stale-report
        // threshold are read by the handlers and pages on either path.
        services.Configure<SmartComplySettings>(smartComplySection);
        services.AddSingleton<Application.CreditBureau.ICreditBureauOptions, SmartComplyCreditBureauOptions>();
        if (smartComplySection.Exists() && !smartComplySection.GetValue<bool>("UseMock"))
        {
            services.AddHttpClient<SmartComplyProvider>()
                .AddHttpMessageHandler<ThirdPartyApiLoggingHandler>()
                .AddPolicyHandler(GetSmartComplyRetryPolicy())
                .AddPolicyHandler(GetSmartComplyCircuitBreakerPolicy());
            services.AddSingleton<SmartComplyWalletAlert>();
            services.AddScoped<ISmartComplyProvider>(sp => new Services.Billing.BilledSmartComplyProvider(
                sp.GetRequiredService<SmartComplyProvider>(), sp.GetRequiredService<Application.Billing.IBillingLedger>(),
                sp.GetRequiredService<SmartComplyWalletAlert>()));
        }
        else
        {
            services.AddScoped<MockSmartComplyProvider>();
            services.AddScoped<ISmartComplyProvider>(sp => new Services.Billing.BilledSmartComplyProvider(
                sp.GetRequiredService<MockSmartComplyProvider>(), sp.GetRequiredService<Application.Billing.IBillingLedger>()));
        }

        // Collateral & Guarantor
        services.AddScoped<ICollateralRepository, CollateralRepository>();
        services.AddScoped<ICollateralTypeConfigRepository, CollateralTypeConfigRepository>();
        services.AddScoped<ICollateralDocumentRepository, CollateralDocumentRepository>();
        services.AddScoped<IGuarantorRepository, GuarantorRepository>();

        // Consent
        services.AddScoped<IConsentRecordRepository, ConsentRecordRepository>();

        // Location
        services.AddScoped<ILocationRepository, Persistence.Repositories.Location.LocationRepository>();
        services.AddScoped<VisibilityService>();

        // NAMP — Repositories
        services.AddScoped<INampStagingRepository, NampStagingRepository>();
        services.AddScoped<INampRoutingConfigRepository, NampRoutingConfigRepository>();
        services.AddScoped<INampApplicationRepository, NampApplicationRepository>();
        services.AddScoped<INampPreDeploymentChecklistTemplateRepository, NampPreDeploymentChecklistTemplateRepository>();
        services.AddScoped<INampWorkflowConfigRepository, NampWorkflowConfigRepository>();
        services.AddScoped<INampWorkflowInstanceRepository, NampWorkflowInstanceRepository>();
        services.AddScoped<INampAdvisoryRepository, NampAdvisoryRepository>();

        var nampSection = configuration.GetSection(NampSettings.SectionName);
        if (nampSection.Exists() && !nampSection.GetValue<bool>("UseMock"))
        {
            services.Configure<NampSettings>(nampSection);
            services.AddHttpClient<INampCallbackService, NampCallbackService>(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(nampSection.GetValue<int>("TimeoutSeconds", 30));
            })
            .AddHttpMessageHandler<ThirdPartyApiLoggingHandler>()
            .AddPolicyHandler(GetNampCallbackRetryPolicy());
        }
        else
        {
            services.Configure<NampSettings>(nampSection);
            services.AddScoped<INampCallbackService, MockNampCallbackService>();
        }

        // FinancialStatement
        services.AddScoped<IFinancialStatementRepository, FinancialStatementRepository>();

        // Approval Override
        services.AddScoped<IApprovalOverrideRepository, ApprovalOverrideRepository>();

        // Security Perfection
        services.AddScoped<ISecurityPerfectionDocumentRepository, SecurityPerfectionDocumentRepository>();

        // Advisory
        services.AddScoped<ICreditAdvisoryRepository, CreditAdvisoryRepository>();
        
        // AI Advisory Service — Hybrid (rule-based scoring + optional LLM narratives)
        services.Configure<AIAdvisorySettings>(configuration.GetSection(AIAdvisorySettings.SectionName));
        services.AddScoped<RuleBasedScoringEngine>();
        
        var aiAdvisorySection = configuration.GetSection(AIAdvisorySettings.SectionName);
        var useLLMNarrative = aiAdvisorySection.GetValue<bool>("UseLLMNarrative");
        
        if (useLLMNarrative)
        {
            // Register LLM narrative generator when LLM is enabled
            services.AddScoped<LLMNarrativeGenerator>();
            services.AddScoped<IAIAdvisoryService, HybridAIAdvisoryService>();
        }
        else
        {
            // LLM disabled — use hybrid service without narrative generator (rule-based only)
            services.AddScoped<IAIAdvisoryService>(sp => new HybridAIAdvisoryService(
                sp.GetRequiredService<ScoringConfigurationService>(),
                sp.GetRequiredService<RuleBasedScoringEngine>(),
                Microsoft.Extensions.Options.Options.Create(new AIAdvisorySettings { UseLLMNarrative = false }),
                sp.GetRequiredService<ILogger<HybridAIAdvisoryService>>(),
                narrativeGenerator: null
            ));
        }

        // Scoring Configuration (database-driven with maker-checker workflow)
        services.AddScoped<IScoringParameterRepository, ScoringParameterRepository>();
        services.AddScoped<ScoringConfigurationService>();

        // Scoring Configuration Handlers (queries + commands)
        services.AddScoped<GetAllScoringParametersHandler>();
        services.AddScoped<GetScoringParametersByCategoryHandler>();
        services.AddScoped<GetPendingChangesHandler>();
        services.AddScoped<RequestParameterChangeHandler>();
        services.AddScoped<ApproveParameterChangeHandler>();
        services.AddScoped<RejectParameterChangeHandler>();
        services.AddScoped<CancelParameterChangeHandler>();
        services.AddScoped<SeedDefaultParametersHandler>();

        // Workflow
        services.AddScoped<IWorkflowDefinitionRepository, WorkflowDefinitionRepository>();
        services.AddScoped<IWorkflowInstanceRepository, WorkflowInstanceRepository>();
        services.AddScoped<WorkflowService>();

        // Committee
        services.AddScoped<ICommitteeReviewRepository, CommitteeReviewRepository>();

        // Audit (with IAuditContextProvider for IP capture and sensitive data masking)
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IDataAccessLogRepository, DataAccessLogRepository>();
        services.AddScoped<IHttpContextService, HttpContextService>();
        services.AddScoped<IAuditContextProvider>(sp => sp.GetRequiredService<IHttpContextService>());
        services.AddScoped<AuditService>();

        // LoanPack
        services.AddScoped<ILoanPackRepository, LoanPackRepository>();
        services.AddScoped<Application.LoanPack.Interfaces.ILoanPackGenerator, Documents.LoanPackPdfGenerator>();
        services.AddScoped<Application.CreditAppraisal.ICreditAppraisalPdfGenerator, Documents.CreditAppraisalPdfGenerator>();

        // OfferLetter
        services.AddScoped<IOfferLetterRepository, OfferLetterRepository>();
        services.AddScoped<Application.OfferLetter.Interfaces.IOfferLetterPdfGenerator, Documents.OfferLetterPdfGenerator>();
        services.AddScoped<Application.OfferLetter.Interfaces.IAmortisationSchedulePdfGenerator, Documents.AmortisationSchedulePdfGenerator>();
        services.AddScoped<Application.OfferLetter.Interfaces.IKfsPdfGenerator, Documents.KfsPdfGenerator>();
        services.AddScoped<Application.Namp.Interfaces.INampOfferLetterPdfGenerator, Documents.NampOfferLetterPdfGenerator>();
        services.AddScoped<Application.Namp.Interfaces.INampLeaseAgreementPdfGenerator, Documents.NampLeaseAgreementPdfGenerator>();
        services.AddScoped<Application.Namp.Interfaces.INampGpsConsentFormPdfGenerator, Documents.NampGpsConsentFormPdfGenerator>();
        services.AddScoped<Application.Namp.Interfaces.INampLoanPackGenerator, Documents.NampLoanPackPdfGenerator>();
        services.AddScoped<Application.Namp.Commands.GenerateNampLoanPackHandler>();
        services.AddScoped<INampDocumentTemplateRepository, CRMS.Infrastructure.Persistence.Repositories.NampDocumentTemplateRepository>();
        services.AddScoped<Application.Namp.Commands.GetNampDocumentTemplateHandler>();
        services.AddScoped<Application.Namp.Commands.GetAllNampDocumentTemplatesHandler>();
        services.AddScoped<Application.Namp.Commands.UpsertNampDocumentTemplateHandler>();

        // File Storage (configurable: Local or S3)
        var storageProvider = configuration.GetValue<string>("FileStorage:Provider") ?? "Local";
        if (storageProvider.Equals("S3", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<IFileStorageService, Storage.S3FileStorageService>();
        }
        else
        {
            services.AddScoped<IFileStorageService, Storage.LocalFileStorageService>();
        }

        // NAMP portal S3 downloader — copies origination documents from the NAMP portal's
        // separate S3 bucket into CRMS storage at recall time.
        var nampPortalS3Section = configuration.GetSection("NampPortalS3");
        if (nampPortalS3Section.Exists() && !nampPortalS3Section.GetValue<bool>("UseMock"))
        {
            services.AddScoped<Application.Namp.Interfaces.INampPortalS3Downloader,
                Storage.NampPortalS3Downloader>();
        }
        else
        {
            services.AddScoped<Application.Namp.Interfaces.INampPortalS3Downloader,
                Storage.MockNampPortalS3Downloader>();
        }

        // Notification
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<INotificationTemplateRepository, NotificationTemplateRepository>();
        services.AddScoped<INotificationService, NotificationOrchestrator>();

        // Email channel: Mock when Email:UseMock (or section absent), otherwise the configured
        // provider — Email:Provider = "Ses" (default) or "Smtp".
        var emailSection = configuration.GetSection("Email");
        if (!emailSection.Exists() || emailSection.GetValue<bool>("UseMock"))
        {
            services.AddScoped<INotificationSender, MockEmailSender>();
        }
        else if ((emailSection["Provider"] ?? "Ses").Equals("Smtp", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<INotificationSender, ExternalServices.Notifications.SmtpEmailSender>();
        }
        else
        {
            services.AddScoped<INotificationSender, ExternalServices.Notifications.SesEmailSender>();
        }

        services.AddScoped<INotificationSender, MockSmsSender>();
        services.AddScoped<INotificationSender, MockWhatsAppSender>();
        services.AddHostedService<NotificationProcessingService>();
        
        // Reporting
        services.AddScoped<IReportingService, ReportingService>();

        // Party-exposure lookup for the portal's Farmer 360 (CRMSQA#4) — read-only, all three tracks
        services.Configure<Application.PartyExposure.PartyExposureSettings>(
            configuration.GetSection(Application.PartyExposure.PartyExposureSettings.SectionName));
        services.AddScoped<Application.PartyExposure.IPartyExposureService, PartyExposureService>();

        // Customer credit check for third-party consumers (docs/Customer_Credit_Check.md)
        services.Configure<Application.CustomerCheck.CustomerCheckSettings>(
            configuration.GetSection(Application.CustomerCheck.CustomerCheckSettings.SectionName));
        services.AddScoped<IApiConsumerRepository, ApiConsumerRepository>();
        services.AddScoped<ICustomerCheckRepository, CustomerCheckRepository>();
        services.AddScoped<ICustomerCheckJobRepository, CustomerCheckJobRepository>();
        services.AddScoped<ICustomerCheckPriceRepository, CustomerCheckPriceRepository>();
        services.AddScoped<Application.CustomerCheck.Reporting.ICustomerCheckReporting, CustomerCheckReportingService>();
        services.AddScoped<Application.CustomerCheck.Reporting.GetCustomerCheckOverviewHandler>();
        services.AddScoped<Application.CustomerCheck.Reporting.ExportCustomerCheckStatementHandler>();
        services.AddScoped<Application.CustomerCheck.Reporting.SearchCustomerCheckJobsHandler>();
        services.AddScoped<Application.CustomerCheck.Reporting.GetCustomerCheckJobDetailHandler>();
        services.AddScoped<Application.CustomerCheck.Reporting.ResendCustomerCheckCallbackHandler>();
        services.AddScoped<Application.CustomerCheck.Reporting.GetCustomerCheckPricesHandler>();
        services.AddScoped<Application.CustomerCheck.Reporting.SetCustomerCheckPriceHandler>();
        services.AddScoped<Application.CustomerCheck.ICustomerCheckService, CustomerCheckService>();
        services.AddSingleton<Application.CustomerCheck.ICustomerCheckCipher, CustomerCheckCipher>();
        services.AddScoped<Application.CustomerCheck.Commands.CreateApiConsumerHandler>();
        services.AddScoped<Application.CustomerCheck.Commands.UpdateApiConsumerHandler>();
        services.AddScoped<Application.CustomerCheck.Commands.SetApiConsumerActiveHandler>();
        services.AddScoped<Application.CustomerCheck.Commands.RotateApiConsumerKeyHandler>();
        services.AddScoped<Application.CustomerCheck.Commands.RotateApiConsumerCallbackSecretHandler>();
        services.AddScoped<Application.CustomerCheck.Queries.GetApiConsumersHandler>();
        // Setup links: credentials handed to a consumer by a one-time emailed link.
        services.AddScoped<IApiConsumerSetupLinkRepository, ApiConsumerSetupLinkRepository>();
        services.AddScoped<Application.CustomerCheck.Commands.IApiConsumerSetupMailer, ApiConsumerSetupMailer>();
        services.AddScoped<Application.CustomerCheck.Commands.IApiConsumerAudit, ApiConsumerAudit>();
        services.AddScoped<Application.CustomerCheck.Commands.SendApiConsumerSetupLinkHandler>();
        services.AddScoped<Application.CustomerCheck.Commands.PeekApiConsumerSetupLinkHandler>();
        services.AddScoped<Application.CustomerCheck.Commands.RedeemApiConsumerSetupLinkHandler>();
        services.AddScoped<Application.CustomerCheck.Commands.GetApiConsumerSetupLinksHandler>();
        services.AddScoped<Application.CustomerCheck.Commands.RevealApiConsumerCallbackSecretHandler>();
        // Jobs run in the background on the API host (CustomerCheckJobWorker is registered there);
        // the runner, dispatcher and signal are shared so the intranet can resend a callback.
        services.AddSingleton<CustomerCheckJobSignal>();
        services.AddSingleton<Application.CustomerCheck.ICustomerCheckJobSignal>(sp => sp.GetRequiredService<CustomerCheckJobSignal>());
        services.AddScoped<CustomerCheckJobRunner>();
        services.AddScoped<CustomerCheckCallbackDispatcher>();

        // Company credit check, and the credit checks staff run from the intranet. Staff checks run
        // on the intranet host (StaffCreditCheckWorker is registered there), never on the partner worker.
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Application.CustomerCheck.CustomerCheckSettings>>().Value);
        services.AddScoped<Application.CustomerCheck.ICompanyCheckService, CompanyCheckService>();
        services.AddScoped<IStaffCreditCheckRepository, StaffCreditCheckRepository>();
        services.AddScoped<IFeatureAccessRuleRepository, FeatureAccessRuleRepository>();
        services.AddScoped<Application.Access.IFeatureAccessService, Application.Access.FeatureAccessService>();
        services.AddScoped<Application.Access.GetFeatureAccessRulesHandler>();
        services.AddScoped<Application.Access.UpdateFeatureAccessRuleHandler>();

        // Loan repayment module controls (CRMS-LR-020): financial switches and versioned servicing policy,
        // both changed only by two people (Admin > Financial Controls).
        services.AddSingleton<Application.Servicing.IServicingEnvironment>(_ => new ServicingEnvironment(configuration));
        services.AddScoped<IFinancialSwitchRepository, FinancialSwitchRepository>();
        services.AddScoped<IServicingPolicyRepository, ServicingPolicyRepository>();
        services.AddScoped<Application.Servicing.IFinancialSwitches, Application.Servicing.FinancialSwitchService>();
        services.AddScoped<Application.Servicing.IServicingPolicy, Application.Servicing.ServicingPolicyService>();
        services.AddScoped<Application.Servicing.GetFinancialSwitchesHandler>();
        services.AddScoped<Application.Servicing.RequestFinancialSwitchChangeHandler>();
        services.AddScoped<Application.Servicing.ApproveFinancialSwitchChangeHandler>();
        services.AddScoped<Application.Servicing.RejectFinancialSwitchChangeHandler>();
        services.AddScoped<Application.Servicing.WithdrawFinancialSwitchChangeHandler>();
        services.AddScoped<Application.Servicing.GetServicingPoliciesHandler>();

        // Integration with CRMSQA #1 to #4 (CRMS-LR-018): canonical identifiers and the borrower cross-reference.
        services.AddScoped<Application.Integration.ICanonicalReferenceResolver, Services.Integration.CanonicalReferenceResolver>();
        services.AddScoped<Application.Integration.IBorrowerPartyLinker, Services.Integration.BorrowerPartyLinker>();
        services.AddScoped<Application.Integration.ResolveCanonicalReferenceHandler>();
        services.AddScoped<Application.Integration.LinkBorrowerPartiesHandler>();
        services.AddScoped<Application.Servicing.ProposeServicingPolicyChangeHandler>();
        services.AddScoped<Application.Servicing.SubmitServicingPolicyVersionHandler>();
        services.AddScoped<Application.Servicing.ApproveServicingPolicyVersionHandler>();
        services.AddScoped<Application.Servicing.RejectServicingPolicyVersionHandler>();
        // Product versions and programme mappings (CRMS-LR-002, CRMSQA#6): Admin > Product Versions, and the
        // check every offer and booking goes through while ProductVersioningEnabled is on.
        services.AddScoped<IProductConfigurationRepository, ProductConfigurationRepository>();
        services.AddScoped<Application.ProductCatalog.Versions.IProductVersionGate, Application.ProductCatalog.Versions.ProductVersionGate>();
        services.AddScoped<Application.ProductCatalog.Versions.GetProductRegisterHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.ProposeProductVersionHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.SubmitProductVersionHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.ApproveProductVersionHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.RejectProductVersionHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.RequestProductRetirementHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.DecideProductRetirementHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.ProposeProgrammeMappingHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.RequestProgrammeMappingEndHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.DecideProgrammeMappingHandler>();
        services.AddScoped<Application.ProductCatalog.Versions.CheckProductTermsHandler>();
        // Whether the one-booking-per-cycle index on RH-SHF bookings is in place (CRMSQA#7).
        services.AddScoped<Application.Servicing.IRhshfBookingGuardProbe, Persistence.Repositories.Servicing.RhshfBookingGuardProbe>();
        services.AddScoped<Application.Servicing.GetRhshfBookingGuardStatusHandler>();

        // Money approvals (CRMS-LR-012): the approval matrix, IC/FC maker-checker requests, acting
        // assignments, and the gate posting checks for itself. Behind ApprovalEngineEnabled (off).
        services.AddScoped<IApprovalRepository, ApprovalRepository>();
        services.AddScoped<Application.Approvals.IApprovalRouting, Application.Approvals.ApprovalRouting>();
        services.AddScoped<Application.Approvals.IApprovalAuthorityReader, Application.Approvals.ApprovalAuthorityReader>();
        services.AddScoped<Application.Approvals.IApprovalGate, Application.Approvals.ApprovalGate>();
        services.AddScoped<Application.Approvals.CreateApprovalRequestHandler>();
        services.AddScoped<Application.Approvals.SubmitApprovalRequestHandler>();
        services.AddScoped<Application.Approvals.AmendApprovalRequestHandler>();
        services.AddScoped<Application.Approvals.AddApprovalEvidenceHandler>();
        services.AddScoped<Application.Approvals.CancelApprovalRequestHandler>();
        services.AddScoped<Application.Approvals.DecideApprovalHandler>();
        services.AddScoped<Application.Approvals.GetMyApprovalsHandler>();
        services.AddScoped<Application.Approvals.GetApprovalRequestHandler>();
        services.AddScoped<Application.Approvals.GetApprovalEvidenceFileHandler>();
        services.AddScoped<Application.Approvals.GetPortalApprovalStagesHandler>();
        services.AddScoped<Application.Approvals.GetApprovalMatrixHandler>();
        services.AddScoped<Application.Approvals.ProposeApprovalMatrixHandler>();
        services.AddScoped<Application.Approvals.ApproveApprovalMatrixHandler>();
        services.AddScoped<Application.Approvals.RejectApprovalMatrixHandler>();
        services.AddScoped<Application.Approvals.GetApprovalDelegationsHandler>();
        services.AddScoped<Application.Approvals.RequestApprovalDelegationHandler>();
        services.AddScoped<Application.Approvals.DecideApprovalDelegationHandler>();
        services.AddScoped<Application.CreditCheck.QueueStaffCreditCheckHandler>();
        services.AddScoped<Application.CreditCheck.GetStaffCreditCheckHandler>();
        services.AddScoped<Application.CreditCheck.GetStaffCreditCheckStatusHandler>();
        services.AddScoped<Application.CreditCheck.ListStaffCreditChecksHandler>();
        services.AddScoped<Application.CreditCheck.GetStaffCreditCheckPdfHandler>();
        services.AddScoped<Application.CreditCheck.ICreditCheckPdfGenerator, Documents.CreditCheckPdfGenerator>();
        services.AddSingleton<StaffCreditCheckSignal>();
        services.AddSingleton<Application.CreditCheck.IStaffCreditCheckSignal>(sp => sp.GetRequiredService<StaffCreditCheckSignal>());
        services.AddScoped<StaffCreditCheckRunner>();
        services.AddHttpClient<Application.CustomerCheck.ICustomerCheckCallbackSender, ExternalServices.CustomerCheck.CustomerCheckCallbackSender>((sp, client) =>
        {
            var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Application.CustomerCheck.CustomerCheckSettings>>().Value;
            client.Timeout = TimeSpan.FromMilliseconds(Math.Max(1000, settings.CallbackTimeoutMs));
        });

        // Notification Event Handlers
        services.AddScoped<IDomainEventHandler<WorkflowSLABreachedEvent>, WorkflowSLABreachedNotificationHandler>();
        services.AddScoped<IDomainEventHandler<WorkflowEscalatedEvent>, WorkflowEscalatedNotificationHandler>();
        services.AddScoped<IDomainEventHandler<WorkflowAssignedEvent>, WorkflowAssignedNotificationHandler>();
        services.AddScoped<IDomainEventHandler<CommitteeVotingStartedEvent>, CommitteeVotingStartedNotificationHandler>();

        // Workflow Integration Event Handlers (auto-transitions based on domain events)
        services.AddScoped<IDomainEventHandler<CommitteeDecisionRecordedEvent>, CommitteeDecisionWorkflowHandler>();
        services.AddScoped<IDomainEventHandler<AllCreditChecksCompletedEvent>, AllCreditChecksCompletedWorkflowHandler>();
        // Background Services - Credit Check Outbox (persistent, transactional)
        // CreditCheckOutboxWriter adds entries to the DbContext without saving — the caller
        // (ApproveBranchHandler) commits the outbox entry atomically with the approval.
        services.AddScoped<Application.CreditBureau.Interfaces.ICreditCheckOutbox, CreditCheckOutboxWriter>();
        services.AddHostedService<CreditCheckBackgroundService>();
        
        // Credit Check Handlers
        services.AddScoped<Application.Common.IRequestHandler<
            Application.CreditBureau.Commands.ProcessLoanCreditChecksCommand,
            Application.Common.ApplicationResult<Application.CreditBureau.Commands.CreditCheckBatchResultDto>>,
            Application.CreditBureau.Commands.ProcessLoanCreditChecksHandler>();
        services.AddScoped<Application.CreditBureau.Commands.ProcessLoanCreditChecksHandler>();
        // One bureau check for every track: consolidated SmartComply call or the older chain.
        services.AddScoped<Application.CreditBureau.BureauCheckRunner>();
        
        // Ad-hoc bureau report requests (uses CreditRegistry provider)
        services.AddScoped<Application.Common.IRequestHandler<
            Application.CreditBureau.Commands.RequestBureauReportCommand,
            Application.Common.ApplicationResult<Application.CreditBureau.DTOs.BureauReportDto>>,
            Application.CreditBureau.Commands.RequestBureauReportHandler>();

        // Bureau Report Queries (UI fetch)
        services.AddScoped<Application.CreditBureau.Queries.GetBureauReportByIdHandler>();
        services.AddScoped<Application.CreditBureau.Queries.GetBureauReportsByLoanApplicationHandler>();

        // Consent Handlers (required before credit checks - NDPA compliance)
        services.AddScoped<Application.Common.IRequestHandler<
            Application.Consent.Commands.RecordConsentCommand,
            Application.Common.ApplicationResult<Application.Consent.Commands.ConsentRecordDto>>,
            Application.Consent.Commands.RecordConsentHandler>();
        
        services.AddScoped<Application.Common.IRequestHandler<
            Application.Consent.Commands.RecordBulkConsentCommand,
            Application.Common.ApplicationResult<Application.Consent.Commands.BulkConsentResultDto>>,
            Application.Consent.Commands.RecordBulkConsentHandler>();

        // AI/LLM Services
        var openAISection = configuration.GetSection(OpenAISettings.SectionName);
        if (openAISection.Exists() && !string.IsNullOrEmpty(openAISection["ApiKey"]))
        {
            services.Configure<OpenAISettings>(openAISection);
            services.AddHttpClient<ILLMService, OpenAIService>();
            services.AddScoped<LLMTransactionCategorizationService>();
        }
        else
        {
            services.AddScoped<ILLMService, NullLLMService>();
        }

        // Application Layer Command/Query Handlers
        // LoanApplication
        services.AddScoped<Application.LoanApplication.Commands.InitiateCorporateLoanHandler>();
        services.AddScoped<Application.LoanApplication.Commands.FetchCorporateCacDetailsHandler>();
        services.AddScoped<Application.LoanApplication.Commands.SubmitLoanApplicationHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ApproveBranchHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ApproveCreditAnalysisHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromCreditAnalysisHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromBranchHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromHOReviewHandler>();
        services.AddScoped<Application.LoanApplication.Commands.MoveToCommitteeHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ApproveCommitteeHandler>();
        services.AddScoped<Application.LoanApplication.Commands.RejectCommitteeHandler>();
        services.AddScoped<Application.LoanApplication.Commands.MoveToLegalReviewHandler>();
        services.AddScoped<Application.LoanApplication.Commands.SubmitLegalOpinionHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ApproveLegalReviewHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromLegalApprovalHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromLegalReviewHandler>();
        services.AddScoped<Application.LoanApplication.Commands.MoveToSecurityPerfectionHandler>();
        services.AddScoped<Application.LoanApplication.Commands.SubmitSecurityDocumentsHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ApproveSecurityPerfectionHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromSecurityPerfectionHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromSecurityApprovalHandler>();
        services.AddScoped<Application.LoanApplication.Commands.PrepareDisbursementMemoHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ApproveDisbursementBranchHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromDisbursementBranchHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromDisbursementPendingHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ApproveDisbursementHQHandler>();
        services.AddScoped<Application.LoanApplication.Commands.FinalApproveHandler>();
        // Streamlined corporate loan flow handlers
        services.AddScoped<Application.LoanApplication.Commands.SaveCreditAppraisalHandler>();
        services.AddScoped<Application.LoanApplication.Commands.CompleteLegalReviewHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromCreditReviewHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ApproveCreditReviewHandler>();
        services.AddScoped<Application.LoanApplication.Commands.RatifyCorporateLoanHandler>();
        services.AddScoped<Application.LoanApplication.Commands.IssueRatifiedOfferLetterHandler>();
        services.AddScoped<Application.LoanApplication.Commands.DeclineRatificationHandler>();
        services.AddScoped<Application.LoanApplication.Commands.RecordCorporateOfferAcceptanceHandler>();
        services.AddScoped<Application.LoanApplication.Commands.CompleteSecurityPerfectionNewHandler>();
        services.AddScoped<Application.SecurityPerfection.UploadLoanLevelSecurityDocumentHandler>();
        services.AddScoped<Application.SecurityPerfection.UploadCollateralSecurityDocumentHandler>();
        services.AddScoped<Application.SecurityPerfection.DeleteSecurityPerfectionDocumentHandler>();
        services.AddScoped<Application.SecurityPerfection.GetSecurityPerfectionDocumentsHandler>();
        services.AddScoped<Application.LoanApplication.Commands.CompleteCorporateDisbursementHandler>();
        services.AddScoped<Application.LoanApplication.Commands.ReturnFromDisbursementNewHandler>();
        services.AddScoped<Application.LoanApplication.Commands.GetCorporateLoanAccountHandler>();
        services.AddScoped<Application.LoanApplication.Commands.MarkCorporateClosedHandler>();
        services.AddScoped<Application.LoanApplication.Commands.UploadDocumentHandler>();
        services.AddScoped<Application.LoanApplication.Commands.VerifyDocumentHandler>();
        services.AddScoped<Application.LoanApplication.Commands.RejectDocumentHandler>();
        services.AddScoped<Application.LoanApplication.Commands.DeleteDocumentHandler>();
        services.AddScoped<Application.LoanApplication.Queries.GetLoanApplicationByIdHandler>();
        services.AddScoped<Application.LoanApplication.Queries.GetLoanApplicationsByStatusHandler>();
        services.AddScoped<Application.LoanApplication.Queries.GetAllVisibleApplicationsHandler>();
        services.AddScoped<Application.LoanApplication.Queries.GetMyLoanApplicationsHandler>();
        services.AddScoped<Application.LoanApplication.Queries.GetPendingBranchReviewHandler>();
        
        // ProductCatalog
        services.AddScoped<Application.ProductCatalog.Queries.GetActiveLoanProductsByTypeHandler>();
        services.AddScoped<Application.ProductCatalog.Queries.GetAllLoanProductsHandler>();
        services.AddScoped<Application.ProductCatalog.Queries.GetLoanProductByIdHandler>();
        services.AddScoped<Application.ProductCatalog.Queries.GetLoanProductByCodeHandler>();
        services.AddScoped<Application.ProductCatalog.Commands.CreateLoanProductHandler>();
        services.AddScoped<Application.ProductCatalog.Commands.UpdateLoanProductHandler>();
        services.AddScoped<Application.ProductCatalog.Commands.ActivateLoanProductHandler>();
        services.AddScoped<Application.ProductCatalog.Commands.SuspendLoanProductHandler>();
        
        // Workflow
        services.AddScoped<Application.Workflow.Commands.TransitionWorkflowHandler>();
        services.AddScoped<Application.Workflow.Queries.GetWorkflowByLoanApplicationHandler>();
        services.AddScoped<Application.Workflow.Queries.GetMyWorkflowQueueHandler>();
        services.AddScoped<Application.Workflow.Queries.GetWorkflowQueueByRoleHandler>();
        services.AddScoped<Application.Workflow.Queries.GetQueueSummaryHandler>();
        services.AddScoped<Application.Workflow.Queries.GetOverdueWorkflowsHandler>();
        
        // Committee
        services.AddScoped<Application.Committee.Commands.CastVoteHandler>();
        services.AddScoped<Application.Committee.Queries.GetMyPendingVotesHandler>();
        services.AddScoped<Application.Committee.Queries.GetCommitteeReviewsByStatusHandler>();
        
        // Advisory
        services.AddScoped<Application.Advisory.Commands.GenerateCreditAdvisoryHandler>();
        services.AddScoped<Application.Advisory.Queries.GetLatestAdvisoryByLoanApplicationHandler>();
        services.AddScoped<Application.Advisory.Queries.GetCreditAdvisoryByIdHandler>();

        // Committee (additional handlers)
        services.AddScoped<Application.Committee.Queries.GetCommitteeReviewByLoanApplicationHandler>();
        services.AddScoped<Application.Committee.Commands.AddCommitteeCommentHandler>();
        services.AddScoped<Application.Committee.Commands.CreateCommitteeReviewHandler>();
        services.AddScoped<Application.Committee.Commands.AddCommitteeMemberHandler>();
        services.AddScoped<Application.Committee.Commands.RemoveCommitteeMemberHandler>();
        services.AddScoped<Application.Committee.Commands.ReplaceCommitteeMemberHandler>();
        services.AddScoped<Application.Committee.Commands.StartVotingHandler>();
        services.AddScoped<Application.Committee.Commands.RecordCommitteeDecisionHandler>();

        // Standing Committee
        services.AddScoped<IStandingCommitteeRepository, Persistence.Repositories.Committee.StandingCommitteeRepository>();
        services.AddScoped<Application.Committee.Commands.CreateStandingCommitteeHandler>();
        services.AddScoped<Application.Committee.Commands.UpdateStandingCommitteeHandler>();
        services.AddScoped<Application.Committee.Commands.ToggleStandingCommitteeHandler>();
        services.AddScoped<Application.Committee.Commands.AddStandingCommitteeMemberHandler>();
        services.AddScoped<Application.Committee.Commands.RemoveStandingCommitteeMemberHandler>();
        services.AddScoped<Application.Committee.Queries.GetAllStandingCommitteesHandler>();
        services.AddScoped<Application.Committee.Queries.GetStandingCommitteeForAmountHandler>();
        
        // LoanPack
        services.AddScoped<Application.LoanPack.Commands.GenerateLoanPackHandler>();
        
        // OfferLetter
        services.AddScoped<Application.OfferLetter.Commands.GenerateOfferLetterHandler>();
        services.AddScoped<Application.OfferLetter.Queries.GetOfferLettersByApplicationHandler>();
        services.AddScoped<Application.OfferLetter.Queries.DownloadOfferScheduleHandler>();
        services.AddScoped<Application.OfferLetter.Queries.DownloadOfferKfsHandler>();

        // OfferAcceptance — Disbursement Checklist
        services.AddScoped<Application.OfferAcceptance.Interfaces.IDisbursementMemoPdfGenerator, Documents.DisbursementMemoPdfGenerator>();
        services.AddScoped<Application.OfferAcceptance.Commands.IssueOfferLetterHandler>();
        services.AddScoped<Application.OfferAcceptance.Commands.ConfirmOfferAcceptanceHandler>();
        services.AddScoped<Application.OfferAcceptance.Commands.SatisfyChecklistItemHandler>();
        services.AddScoped<Application.OfferAcceptance.Commands.SubmitForLegalReviewHandler>();
        services.AddScoped<Application.OfferAcceptance.Commands.RatifyLegalItemHandler>();
        services.AddScoped<Application.OfferAcceptance.Commands.ProposeWaiverHandler>();
        services.AddScoped<Application.OfferAcceptance.Commands.RatifyWaiverHandler>();
        services.AddScoped<Application.OfferAcceptance.Commands.RequestCsExtensionHandler>();
        services.AddScoped<Application.OfferAcceptance.Commands.RatifyExtensionHandler>();
        services.AddScoped<Application.OfferAcceptance.Queries.GetDisbursementChecklistHandler>();
        services.AddHostedService<CsMonitoringBackgroundService>();

        // ProductCatalog — Checklist Template Management
        services.AddScoped<Application.ProductCatalog.Commands.AddChecklistTemplateItemHandler>();
        services.AddScoped<Application.ProductCatalog.Commands.UpdateChecklistTemplateItemHandler>();
        services.AddScoped<Application.ProductCatalog.Commands.RemoveChecklistTemplateItemHandler>();
        
        // Collateral
        services.AddScoped<Application.Collateral.Commands.AddCollateralHandler>();
        services.AddScoped<Application.Collateral.Commands.UpdateCollateralHandler>();
        services.AddScoped<Application.Collateral.Commands.SetCollateralValuationHandler>();
        services.AddScoped<Application.Collateral.Commands.ApproveCollateralHandler>();
        services.AddScoped<Application.Collateral.Commands.UploadCollateralDocumentHandler>();
        services.AddScoped<Application.Collateral.Commands.DeleteCollateralDocumentHandler>();
        services.AddScoped<Application.Collateral.Commands.RecordPerfectionHandler>();
        services.AddScoped<Application.Collateral.Commands.RecordLegalClearanceHandler>();
        services.AddScoped<Application.Collateral.Commands.CreateCollateralTypeConfigHandler>();
        services.AddScoped<Application.Collateral.Commands.UpdateCollateralTypeConfigHandler>();
        services.AddScoped<Application.Collateral.Commands.ToggleCollateralTypeConfigHandler>();
        services.AddScoped<Application.Collateral.Queries.GetCollateralByIdHandler>();
        services.AddScoped<Application.Collateral.Queries.GetCollateralByLoanApplicationHandler>();
        services.AddScoped<Application.Collateral.Queries.GetCollateralTypeConfigsHandler>();
        
        // Guarantor
        services.AddScoped<Application.Guarantor.Commands.AddIndividualGuarantorHandler>();
        services.AddScoped<Application.Guarantor.Commands.UpdateGuarantorHandler>();
        services.AddScoped<Application.Guarantor.Commands.ApproveGuarantorHandler>();
        services.AddScoped<Application.Guarantor.Commands.RejectGuarantorHandler>();
        services.AddScoped<Application.Guarantor.Queries.GetGuarantorByIdHandler>();
        services.AddScoped<Application.Guarantor.Queries.GetGuarantorsByLoanApplicationHandler>();
        
        // Audit
        services.AddScoped<Application.Audit.Queries.GetRecentAuditLogsHandler>();
        services.AddScoped<Application.Audit.Queries.SearchAuditLogsHandler>();
        
        // Notification Templates
        services.AddScoped<Application.Notification.Queries.GetAllNotificationTemplatesHandler>();
        services.AddScoped<Application.Notification.Queries.GetNotificationTemplateByIdHandler>();
        services.AddScoped<Application.Notification.Commands.CreateNotificationTemplateHandler>();
        services.AddScoped<Application.Notification.Commands.UpdateNotificationTemplateHandler>();
        services.AddScoped<Application.Notification.Commands.ToggleNotificationTemplateHandler>();

        // Admin > Outbound Email: the queue, one email, the tiles, send again, release a stuck one.
        services.AddScoped<Application.Notification.Queries.SearchOutboundEmailsHandler>();
        services.AddScoped<Application.Notification.Queries.GetOutboundEmailHandler>();
        services.AddScoped<Application.Notification.Queries.GetOutboundEmailSummaryHandler>();
        services.AddScoped<Application.Notification.Commands.ResendOutboundEmailHandler>();
        services.AddScoped<Application.Notification.Commands.ReleaseStuckOutboundEmailHandler>();
        services.AddScoped<Application.Notification.Commands.IOutboundEmailAudit, Services.OutboundEmailAudit>();

        // The bell: a user's in-app notifications, mark read, mark all read, and the retention purge.
        services.AddScoped<Application.Notification.InApp.GetMyInAppNotificationsHandler>();
        services.AddScoped<Application.Notification.InApp.MarkInAppNotificationReadHandler>();
        services.AddScoped<Application.Notification.InApp.MarkAllInAppNotificationsReadHandler>();
        services.AddScoped<Application.Notification.InApp.PurgeReadInAppNotificationsHandler>();

        // Admin > Diagnostics > Email: send any template to an address and report the provider's answer.
        services.AddScoped<Application.Notification.Commands.GetEmailDiagnosticsHandler>();
        services.AddScoped<Application.Notification.Commands.SendDiagnosticEmailHandler>();
        services.AddScoped<Application.Notification.Commands.IEmailSenderInfo, Services.EmailSenderInfo>();

        // Billing: what the bank owes the vendor. The ledger is a singleton writing in its own scope,
        // so a usage row survives whatever the calling unit of work does afterwards.
        services.AddSingleton<Application.Billing.IBillingLedger, Services.Billing.BillingLedger>();
        services.AddScoped<IBillingUsageRepository, BillingUsageRepository>();
        services.AddScoped<IBillingRateRepository, BillingRateRepository>();
        services.AddScoped<Application.Billing.IBillingLoanSource, Services.Billing.BillingLoanSource>();
        services.AddScoped<Application.Billing.Commands.IBillingBackfillSource, Services.Billing.BillingBackfillSource>();
        services.AddScoped<Application.Billing.Queries.GetBillingDashboardHandler>();
        services.AddScoped<Application.Billing.Queries.SearchBillingUsageHandler>();
        services.AddScoped<Application.Billing.Queries.GetBillingLoansHandler>();
        services.AddScoped<Application.Billing.Queries.GetBillingRatesHandler>();
        services.AddScoped<Application.Billing.Queries.GetBillingAccessHandler>();
        services.AddScoped<Application.Billing.Commands.SetBillingRateHandler>();
        services.AddScoped<Application.Billing.Commands.AddBillingManagerHandler>();
        services.AddScoped<Application.Billing.Commands.RemoveBillingManagerHandler>();
        services.AddScoped<Application.Billing.Commands.SyncBillingLoanEventsHandler>();
        services.AddScoped<Application.Billing.Commands.RunBillingBackfillHandler>();
        services.AddHostedService<BackgroundServices.BillingLoanSyncService>();

        // Billing statements: closing a month, the bank's PDF and Excel copies, paid and void.
        services.AddSingleton(configuration.GetSection(Application.Billing.BillingSettings.SectionName).Get<Application.Billing.BillingSettings>() ?? new Application.Billing.BillingSettings());
        services.AddScoped<IBillingStatementRepository, BillingStatementRepository>();
        services.AddSingleton<Application.Billing.Statements.IBillingStatementExporter, Documents.BillingStatementExporter>();
        services.AddScoped<Application.Billing.Statements.PreviewBillingStatementHandler>();
        services.AddScoped<Application.Billing.Statements.IssueBillingStatementHandler>();
        services.AddScoped<Application.Billing.Statements.GetBillingStatementsHandler>();
        services.AddScoped<Application.Billing.Statements.GetBillingStatementHandler>();
        services.AddScoped<Application.Billing.Statements.ExportBillingStatementHandler>();
        services.AddScoped<Application.Billing.Statements.MarkBillingStatementPaidHandler>();
        services.AddScoped<Application.Billing.Statements.VoidBillingStatementHandler>();

        // Billing alerts: the checks, their alerts, and the job that runs them.
        services.AddScoped<IBillingAlertRepository, BillingAlertRepository>();
        services.AddScoped<Application.Billing.Alerts.BillingAlertChecks>();
        services.AddScoped<Application.Billing.Alerts.RunBillingAlertChecksHandler>();
        services.AddScoped<Application.Billing.Alerts.GetBillingAlertsHandler>();
        services.AddScoped<Application.Billing.Alerts.ActOnBillingAlertHandler>();
        services.AddHostedService<BackgroundServices.BillingAlertService>();
        
        // Identity
        services.AddScoped<Application.Identity.Queries.GetAllUsersHandler>();
        services.AddScoped<Application.Identity.Commands.RegisterUserHandler>();
        services.AddScoped<Application.Identity.Commands.UpdateUserHandler>();
        services.AddScoped<Application.Identity.Commands.ToggleUserStatusHandler>();
        
        // Location
        services.AddScoped<Application.Location.Commands.CreateLocationHandler>();
        services.AddScoped<Application.Location.Commands.UpdateLocationHandler>();
        services.AddScoped<Application.Location.Commands.ActivateLocationHandler>();
        services.AddScoped<Application.Location.Commands.DeactivateLocationHandler>();
        services.AddScoped<Application.Location.Queries.GetLocationByIdHandler>();
        services.AddScoped<Application.Location.Queries.GetAllLocationsHandler>();
        services.AddScoped<Application.Location.Queries.GetLocationsByTypeHandler>();
        services.AddScoped<Application.Location.Queries.GetLocationTreeHandler>();
        services.AddScoped<Application.Location.Queries.GetChildLocationsHandler>();
        
        // Statement Analysis domain services
        services.AddScoped<CRMS.Domain.Services.TransactionCategorizationService>();
        services.AddScoped<CRMS.Domain.Services.CashflowAnalysisService>();

        // Statement Analysis
        services.AddScoped<Application.StatementAnalysis.Commands.UploadStatementHandler>();
        services.AddScoped<Application.StatementAnalysis.Commands.AddTransactionsHandler>();
        services.AddScoped<Application.StatementAnalysis.Commands.AnalyzeStatementHandler>();
        services.AddScoped<Application.StatementAnalysis.Commands.RefetchInternalBankStatementHandler>();
        services.AddScoped<Application.StatementAnalysis.Commands.VerifyStatementHandler>();
        services.AddScoped<Application.StatementAnalysis.Commands.RejectStatementHandler>();
        services.AddScoped<Application.StatementAnalysis.Queries.GetStatementByIdHandler>();
        services.AddScoped<Application.StatementAnalysis.Queries.GetStatementsByLoanApplicationHandler>();
        services.AddScoped<Application.StatementAnalysis.Queries.GetStatementTransactionsHandler>();

        // Party Info Update
        services.AddScoped<Application.LoanApplication.Commands.UpdatePartyInfoHandler>();

        // Financial Statement
        services.AddScoped<Application.FinancialAnalysis.Commands.CreateFinancialStatementHandler>();
        services.AddScoped<Application.FinancialAnalysis.Commands.SetBalanceSheetHandler>();
        services.AddScoped<Application.FinancialAnalysis.Commands.SetIncomeStatementHandler>();
        services.AddScoped<Application.FinancialAnalysis.Commands.SetCashFlowStatementHandler>();
        services.AddScoped<Application.FinancialAnalysis.Commands.SubmitFinancialStatementHandler>();
        services.AddScoped<Application.FinancialAnalysis.Commands.VerifyFinancialStatementHandler>();
        services.AddScoped<Application.FinancialAnalysis.Commands.RejectFinancialStatementHandler>();
        services.AddScoped<Application.FinancialAnalysis.Queries.GetFinancialStatementByIdHandler>();
        services.AddScoped<Application.FinancialAnalysis.Queries.GetFinancialStatementsByLoanApplicationHandler>();
        services.AddScoped<Application.FinancialAnalysis.Queries.GetFinancialRatiosTrendHandler>();

        // NAMP — Domain Event Handler (workflow instance SLA tracking)
        services.AddScoped<IDomainEventHandler<NampStatusChangedEvent>, NampStatusChangedWorkflowHandler>();

        // NAMP — Domain Event Handler (outbound PAYS callback on terminal status)
        services.AddScoped<IDomainEventHandler<NampStatusChangedEvent>, NampCallbackEventHandler>();

        // NAMP — Domain Event Handler (actor email notifications) + recipient resolver
        services.AddScoped<INampNotificationRecipientResolver, NampNotificationRecipientResolver>();
        services.AddScoped<Application.Notification.Interfaces.IStaffRecipientResolver, NampNotificationRecipientResolver>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.LoanApplication.LoanApplicationStatusChangedEvent>, LoanApplicationStatusChangedNotificationHandler>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfInternalStageChangedEvent>, RhshfStageChangedNotificationHandler>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfCaseDecidedEvent>, RhshfCaseDecidedStaffNotificationHandler>();
        services.AddScoped<IDomainEventHandler<NampStatusChangedEvent>, NampStatusChangedNotificationHandler>();
        services.AddScoped<IDomainEventHandler<NampStatusChangedEvent>, NampOfferDocumentsEmailHandler>();

        // NAMP — Domain Event Handler (new-in-queue email when a record is staged from the webhook)
        services.AddScoped<IDomainEventHandler<NampStagingRecordReceivedEvent>, NampStagingReceivedNotificationHandler>();

        // NAMP — Application Handlers
        services.AddScoped<Application.Namp.Commands.RecallNampApplicationHandler>();
        services.AddScoped<Application.Namp.Commands.SubmitNampApplicationHandler>();
        services.AddScoped<Application.Namp.Commands.SubmitNampFinancialAppraisalHandler>();
        services.AddScoped<Application.Namp.Commands.ReturnNampFinancialAppraisalHandler>();
        services.AddScoped<Application.Namp.Commands.ApproveNampRiskReviewHandler>();
        services.AddScoped<Application.Namp.Commands.ReturnNampRiskReviewHandler>();
        services.AddScoped<Application.Namp.Authorization.INampStageAuthorizer, Application.Namp.Authorization.NampStageAuthorizer>();
        services.AddScoped<Application.Namp.Commands.ReturnNampFromCommitteeHandler>();
        services.AddScoped<Application.Namp.Commands.DeclineNampRiskReviewHandler>();
        services.AddScoped<Application.Namp.Commands.CirculateNampToCommitteeHandler>();
        services.AddScoped<Application.Namp.Commands.RatifyNampDecisionHandler>();
        services.AddScoped<Application.Namp.Commands.DeclineNampRatificationHandler>();
        services.AddScoped<Application.Namp.Commands.RecordNampOfferAcceptanceHandler>();
        services.AddScoped<Application.Namp.Commands.EmailNampOfferDocumentsHandler>();
        services.AddScoped<Application.Namp.Commands.GetNampOfferDocumentEmailsHandler>();
        services.AddScoped<Application.Namp.Commands.LapseNampOfferHandler>();
        services.AddScoped<Application.Namp.Commands.GrantNampLegalClearanceHandler>();
        services.AddScoped<Application.Namp.Commands.ReturnFromNampLegalHandler>();
        services.AddScoped<Application.Namp.Commands.ResubmitToNampLegalHandler>();
        services.AddScoped<Application.Namp.Commands.DeclineNampLegalHandler>();
        services.AddScoped<Application.Namp.Commands.BeginNampPreDeploymentVerificationHandler>();
        services.AddScoped<Application.Namp.Commands.ConfirmNampChecklistItemHandler>();
        services.AddScoped<Application.Namp.Commands.AddNampChecklistTemplateItemHandler>();
        services.AddScoped<Application.Namp.Commands.UpdateNampChecklistTemplateItemHandler>();
        services.AddScoped<Application.Namp.Commands.CompleteNampPreDeploymentVerificationHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampPreDeploymentChecklistTemplatesHandler>();
        services.AddScoped<Application.Namp.Commands.ConfirmNampDeploymentHandler>();
        services.AddScoped<Application.Namp.Commands.MarkNampClosedHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampLoanAccountHandler>();
        services.AddScoped<Application.Namp.Commands.UploadNampDocumentHandler>();
        services.AddScoped<Application.Namp.Commands.DeleteNampDocumentHandler>();
        services.AddScoped<Application.Namp.Commands.UpdateNampDocumentHandler>();
        services.AddScoped<Application.Namp.Commands.RetryNampDocumentImportHandler>();
        services.AddScoped<Application.Namp.Commands.RetryNampFineractBookingHandler>();
        services.AddScoped<Application.Namp.Commands.CreateNampRoutingConfigHandler>();
        services.AddScoped<Application.Namp.Commands.UpdateNampRoutingConfigHandler>();
        services.AddScoped<Application.Namp.Commands.ToggleNampRoutingConfigHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampStagingQueueHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampStagingRecordByIdHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampApplicationByIdHandler>();
        services.AddScoped<Application.Namp.Queries.GetAllNampApplicationsHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampApplicationsByStatusHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampApplicationsByStatusAndTierHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampApplicationsScopedHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampApplicationsByCommitteeMembershipHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampApplicationsByParticipationHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampCommitteeReviewHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampCommitteeRoundsHandler>();
        services.AddScoped<Application.Namp.Commands.CastNampCommitteeVoteHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampRoutingConfigsHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampWorkflowConfigsHandler>();
        services.AddScoped<Application.Namp.Commands.UpdateNampWorkflowConfigHandler>();
        services.AddScoped<Application.Namp.Commands.FetchNampCacDetailsHandler>();
        services.AddScoped<Application.Namp.Commands.AddNampDirectorHandler>();
        services.AddScoped<Application.Namp.Commands.UpdateNampDirectorHandler>();
        services.AddScoped<Application.Namp.Commands.RemoveNampDirectorHandler>();
        services.AddScoped<Application.Namp.Commands.SaveNampFinancialAppraisalReportHandler>();
        services.AddScoped<Application.CreditBureau.Commands.ProcessNampCreditChecksHandler>();

        // NAMP — Advisory
        services.AddScoped<Application.Namp.Commands.GenerateNampAdvisoryHandler>();
        services.AddScoped<Application.Namp.Queries.GetNampAdvisoryHandler>();

        // RH-SHF — own loan track, independent of NAMP (see docs/rhshf resources/)
        services.Configure<RhshfSettings>(configuration.GetSection(RhshfSettings.SectionName));
        services.AddScoped<IRhshfCreditProfileRepository, RhshfCreditProfileRepository>();
        services.AddScoped<IRhshfDisbursementLookup, RhshfDisbursementLookup>();
        services.AddScoped<IRhshfTokenService, RhshfTokenService>();
        services.AddScoped<Application.Rhshf.Interfaces.IRhshfPublicUrlProvider, ExternalServices.Rhshf.RhshfPublicUrlProvider>();
        services.AddScoped<Application.Rhshf.Commands.SubmitConsolidatedEopHandler>();
        services.AddScoped<Application.Rhshf.Commands.RefreshRhshfTokenHandler>();
        services.AddScoped<Application.Rhshf.Commands.VerifyRhshfProfilingTokenHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfProfilingSessionHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfFacDocumentFileHandler>();
        services.AddScoped<Application.Rhshf.Commands.EnsureRhshfBureauCheckHandler>();
        services.AddScoped<Application.Rhshf.Commands.AdvanceRhshfProfilingStageHandler>();
        services.AddScoped<Application.Rhshf.Commands.GoToRhshfProfilingStageHandler>();
        services.AddScoped<Application.Rhshf.Commands.UploadRhshfSupportingDocumentHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetReusableRhshfDocumentsHandler>();
        services.AddScoped<Application.Rhshf.Commands.ReuseRhshfSupportingDocumentHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfDirectorShareholdingHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfGuarantorFromProfilingHandler>();
        services.AddScoped<Application.Rhshf.Commands.AppraiseRhshfCaseHandler>();
        services.AddScoped<Application.Rhshf.Commands.ReviewRhshfRiskHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfStaffQueueHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfAllCasesHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfCaseWorkspaceHandler>();
        services.AddScoped<IRhshfCommitteeReviewRepository, RhshfCommitteeReviewRepository>();
        services.AddScoped<IRhshfRoutingConfigRepository, Persistence.Repositories.Rhshf.RhshfRoutingConfigRepository>();
        services.AddScoped<Application.Rhshf.Commands.CreateRhshfRoutingConfigHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfRoutingConfigHandler>();
        services.AddScoped<Application.Rhshf.Commands.ToggleRhshfRoutingConfigHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfRoutingConfigsHandler>();
        services.AddScoped<IRhshfPreDeploymentChecklistTemplateRepository, Persistence.Repositories.Rhshf.RhshfPreDeploymentChecklistTemplateRepository>();
        services.AddScoped<Application.Rhshf.Commands.ConfirmRhshfChecklistItemHandler>();
        services.AddScoped<Application.Rhshf.Commands.CompleteRhshfPreDeploymentVerificationHandler>();
        services.AddScoped<Application.Rhshf.Commands.CreateRhshfPreDeployTemplateHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfPreDeployTemplateHandler>();
        services.AddScoped<Application.Rhshf.Commands.ToggleRhshfPreDeployTemplateHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfPreDeploymentChecklistHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfPreDeployTemplatesHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfLoanAccountHandler>();
        services.AddScoped<Application.Rhshf.Commands.MarkRhshfClosedHandler>();
        services.AddScoped<Application.Rhshf.Commands.WithdrawRhshfTestCaseHandler>();
        services.AddScoped<Application.Rhshf.Commands.SetRhshfSeasonHandler>();
        // Directors + per-subject bureau (Phase B)
        services.AddScoped<Application.Rhshf.Commands.FetchRhshfCacDetailsHandler>();
        services.AddScoped<IRhshfDirectorCrossCheckRepository, RhshfDirectorCrossCheckRepository>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfDirectorCrossCheckHandler>();
        services.AddScoped<Application.Rhshf.Commands.RunRhshfDirectorCrossCheckHandler>();
        services.AddScoped<Application.Rhshf.Commands.AddRhshfDirectorHandler>();
        // BOA additional profiling requirements: directors' identity, management staff, Chief Promoter,
        // document verification, readiness, field settings and the audited BVN/NIN reveal.
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfDirectorIdentityHandler>();
        services.AddScoped<Application.Rhshf.Commands.AddRhshfManagementStaffHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfManagementStaffHandler>();
        services.AddScoped<Application.Rhshf.Commands.RemoveRhshfManagementStaffHandler>();
        services.AddScoped<Application.Rhshf.Commands.SetRhshfChiefPromoterHandler>();
        services.AddScoped<Application.Rhshf.Commands.ReviewRhshfSupportingDocumentHandler>();
        services.AddScoped<Application.Rhshf.Commands.GetRhshfReadinessHandler>();
        services.AddScoped<Application.Rhshf.Commands.GetRhshfProfilingFieldRequirementsHandler>();
        services.AddScoped<Application.Rhshf.Commands.SetRhshfProfilingFieldRequirementHandler>();
        services.AddScoped<Application.Rhshf.Commands.RevealRhshfDirectorIdentityHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfDirectorHandler>();
        services.AddScoped<Application.Rhshf.Commands.RemoveRhshfDirectorHandler>();
        services.AddScoped<Application.Rhshf.Commands.PullRhshfDirectorsFromCbsHandler>();
        services.AddScoped<Application.Rhshf.Commands.ProcessRhshfCreditChecksHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfDirectorsHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfBureauReportsHandler>();
        // Crop-economics financial appraisal (Phase C)
        services.AddScoped<IRhshfAppraisalThresholdsRepository, Persistence.Repositories.Rhshf.RhshfAppraisalThresholdsRepository>();
        services.AddScoped<Application.Rhshf.Commands.AddRhshfFarmPlanHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfFarmPlanHandler>();
        services.AddScoped<Application.Rhshf.Commands.RemoveRhshfFarmPlanHandler>();
        services.AddScoped<Application.Rhshf.Commands.SaveRhshfFinancialAppraisalHandler>();
        services.AddScoped<Application.Rhshf.Commands.GetRhshfAppraisalThresholdsHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfAppraisalThresholdsHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfFinancialAppraisalHandler>();
        // FAC profiling capture (Phase D)
        services.AddScoped<IRhshfDocumentRequirementRepository, Persistence.Repositories.Rhshf.RhshfDocumentRequirementRepository>();
        services.AddScoped<IRhshfProfilingFieldRequirementRepository, Persistence.Repositories.Rhshf.RhshfProfilingFieldRequirementRepository>();
        services.AddScoped<Application.Rhshf.Commands.CreateRhshfDocumentRequirementHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfDocumentRequirementHandler>();
        services.AddScoped<Application.Rhshf.Commands.ToggleRhshfDocumentRequirementHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfDocumentRequirementsHandler>();
        // Status history / workflow trail (Phase E)
        services.AddScoped<Application.Rhshf.Queries.GetRhshfStatusHistoryHandler>();
        services.AddScoped<Application.Rhshf.Commands.AddRhshfProfilingFarmPlanHandler>();
        services.AddScoped<Application.Rhshf.Commands.RemoveRhshfProfilingFarmPlanHandler>();
        services.AddScoped<Application.Rhshf.Commands.RemoveRhshfProfilingDocumentHandler>();
        services.AddScoped<IRhshfAdvisoryRepository, Persistence.Repositories.Rhshf.RhshfAdvisoryRepository>();
        services.AddScoped<Application.Rhshf.Commands.GenerateRhshfAdvisoryHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfAdvisoryHandler>();
        services.AddScoped<Application.Rhshf.Commands.CastRhshfCommitteeVoteHandler>();
        services.AddScoped<Application.Rhshf.Commands.ReturnRhshfCommitteeToFacHandler>();
        services.AddScoped<Application.Rhshf.Commands.GetRhshfReasonCodesHandler>();
        services.AddScoped<Application.Rhshf.Commands.SaveRhshfReasonCodeHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfCommitteeReviewHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfCommitteeRoutingPreviewHandler>();
        services.AddScoped<IRhshfOfferRepository, RhshfOfferRepository>();
        services.AddScoped<IRhshfScheduleFarmerRepository, RhshfScheduleFarmerRepository>();
        services.AddScoped<IRhshfReasonCodeRepository, RhshfReasonCodeRepository>();
        services.AddScoped<IRhshfEopHolderLookup, RhshfEopHolderLookup>();
        // The merged post-approval document. The old pair stay registered: offers already issued
        // still serve their stored offer letter and KFS, and the regenerate path uses them for a
        // cycle that was issued under the two-document arrangement.
        services.AddScoped<Application.Rhshf.Interfaces.IRhshfOfferDocumentGenerator, Documents.RhshfOfferDocumentPdfGenerator>();
        services.AddScoped<Application.Rhshf.Interfaces.IRhshfOfferLetterPdfGenerator, Documents.RhshfOfferLetterPdfGenerator>();
        services.AddScoped<Application.Rhshf.Interfaces.IRhshfKfsPdfGenerator, Documents.RhshfKfsPdfGenerator>();
        services.AddScoped<Application.Rhshf.Interfaces.IRhshfDocumentUploadValidator, Documents.RhshfDocumentUploadValidator>();
        services.AddScoped<Application.Rhshf.Services.RhshfOfferDocumentDataBuilder>();
        services.AddScoped<Application.Rhshf.Services.RhshfProductTermsResolver>();
        services.AddScoped<Application.Rhshf.Commands.RatifyRhshfCaseHandler>();
        services.AddScoped<Application.Rhshf.Commands.RegenerateRhshfOfferLetterHandler>();
        services.AddScoped<Application.Rhshf.Commands.IssueCorrectedRhshfOfferHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfOfferHistoryHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfFacEmailsHandler>();
        services.AddScoped<Application.Rhshf.Commands.ResendRhshfFacEmailHandler>();
        services.AddScoped<Application.Rhshf.Interfaces.IRhshfLoanPackGenerator, Documents.RhshfLoanPackPdfGenerator>();
        services.AddScoped<Application.Rhshf.Interfaces.IRhshfFinancialAnalysisPdfGenerator, Documents.RhshfFinancialAnalysisPdfGenerator>();
        services.AddScoped<Application.Rhshf.Commands.GenerateRhshfFinancialAnalysisReportHandler>();
        services.AddScoped<Application.Rhshf.Commands.GenerateRhshfLoanPackHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfBoaAccountSnapshotHandler>();
        services.AddScoped<Application.Rhshf.Queries.LookupCoreBankingAccountHandler>();
        services.AddScoped<Application.Rhshf.Commands.ResendRhshfOfferReadyCallbackHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfOfferHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfDisbursementPlanHandler>();
        services.AddScoped<Application.Rhshf.Commands.UploadSignedOfferHandler>();
        services.AddScoped<Application.Rhshf.Commands.RemoveSignedOfferDocumentHandler>();
        services.AddScoped<Application.Rhshf.Commands.AcceptRhshfOfferHandler>();
        services.AddScoped<Application.Rhshf.Commands.RejectRhshfOfferHandler>();
        services.AddScoped<IRhshfLegalClearanceRepository, RhshfLegalClearanceRepository>();
        services.AddScoped<Application.Rhshf.Commands.ClearRhshfLegalHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfLegalClearanceHistoryHandler>();
        services.AddScoped<Application.Rhshf.Commands.BookRhshfDisbursementHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfDisbursementHistoryHandler>();

        // RH-SHF — outcome webhook (Phase 10, design doc §4.4). Enqueue handlers write to the
        // persistent RhshfCallbackAttempt outbox; RhshfCallbackBackgroundService delivers/retries
        // off it — same shape as the Credit Check outbox above, not NAMP's in-process Polly policy,
        // because the brief's ~30-minute retry window must survive an app restart mid-window.
        services.AddScoped<IRhshfCallbackAttemptRepository, RhshfCallbackAttemptRepository>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfCaseDecidedEvent>, RhshfCaseDecidedCallbackHandler>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfOfferReadyEvent>, RhshfOfferReadyCallbackHandler>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfPortalUpdateEvent>, RhshfPortalUpdateCallbackHandler>();
        // Emails to the FAC (CRMSQA#2), beside the portal callbacks for the same events.
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfOfferReadyEvent>, RhshfFacEmailHandler>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfPortalUpdateEvent>, RhshfFacEmailHandler>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfCaseDecidedEvent>, RhshfFacEmailHandler>();
        // Staff told when the portal amends a case's EOPs (CRMSQA#3).
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Rhshf.RhshfEopsAmendedEvent>, RhshfEopAmendedStaffNotificationHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfPortalUpdatesHandler>();
        services.AddScoped<Application.Rhshf.Commands.ResendRhshfPortalUpdateHandler>();
        services.AddScoped<RhshfCallbackDispatcher>();
        services.AddScoped<RhshfTestPortalUpdateSender>();
        services.AddHostedService<RhshfCallbackBackgroundService>();

        services.AddScoped<Application.Rhshf.Queries.GetRhshfCaseStatusHandler>();

        // Loan servicing (CRMS-LR-003): the facility record every booking path keeps, its readiness
        // check, and FACILITY_BOOKED on the RH-SHF outbox, behind the ServicingPortalEventsEnabled switch.
        services.AddScoped<ICreditFacilityRepository, Persistence.Repositories.Servicing.CreditFacilityRepository>();
        services.AddScoped<Application.Servicing.IFacilityBookingRecorder, Application.Servicing.FacilityBookingRecorder>();
        services.AddScoped<Application.Servicing.GetFacilityByTrackSourceHandler>();
        services.AddScoped<Application.Servicing.GetFacilityBookingReadinessHandler>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Servicing.CreditFacilityBookedEvent>, FacilityBookedCallbackHandler>();

        // Booking requests, drawdowns, links and the booking reconciliation dashboard (CRMS-LR-003). Each is behind
        // its own two-person switch (FacilityBookingMakerChecker, FacilityBookingReadinessGate, FacilityPartialDrawdowns,
        // FacilityBookingReconciliation, FacilityBookingEvents, HistoricalFacilityOnboardingEnabled), all off.
        services.AddScoped<IFacilityBookingRequestRepository, Persistence.Repositories.Servicing.FacilityBookingRequestRepository>();
        services.AddScoped<Application.Servicing.Booking.IFacilityCaseOrigins, Application.Servicing.Booking.FacilityCaseOrigins>();
        services.AddScoped<Application.Servicing.Booking.IFacilityBookingEvents, Application.Servicing.Booking.FacilityBookingEvents>();
        services.AddScoped<Application.Servicing.Booking.IFacilityBookingGate, Application.Servicing.Booking.FacilityBookingGate>();
        services.AddScoped<Application.Servicing.Booking.IBookingReconciliationReader, Persistence.BookingReconciliationReader>();
        services.AddScoped<Application.Servicing.Booking.RaiseFacilityBookingRequestHandler>();
        services.AddScoped<Application.Servicing.Booking.DecideFacilityBookingRequestHandler>();
        services.AddScoped<Application.Servicing.Booking.CancelFacilityBookingRequestHandler>();
        services.AddScoped<Application.Servicing.Booking.ResolveFacilityBookingHandler>();
        services.AddScoped<Application.Servicing.Booking.InvestigateFacilityBookingHandler>();
        services.AddScoped<Application.Servicing.Booking.GetFacilityBookingRequestHandler>();
        services.AddScoped<Application.Servicing.Booking.GetFacilityBookingRequestsHandler>();
        services.AddScoped<Application.Servicing.Booking.GetFacilityDrawdownsHandler>();
        services.AddScoped<Application.Servicing.Booking.RequestFacilityDrawdownHandler>();
        services.AddScoped<Application.Servicing.Booking.DecideFacilityDrawdownHandler>();
        services.AddScoped<Application.Servicing.Booking.FacilityDrawdownExecution>();
        services.AddScoped<Application.Servicing.Booking.SearchCoreBankingLoansForLinkHandler>();
        services.AddScoped<Application.Servicing.Booking.RequestHistoricalFacilityLinkHandler>();
        services.AddScoped<Application.Servicing.Booking.DecideHistoricalFacilityLinkHandler>();
        // Historical FAC onboarding and opening-balance certification (CRMS-LR-015). Behind HistoricalFacilityOnboardingEnabled.
        services.AddScoped<IHistoricalOnboardingRepository, Persistence.Repositories.Servicing.HistoricalOnboardingRepository>();
        services.AddScoped<Application.Servicing.Historical.HistoricalOnboardingService>();
        services.AddScoped<Application.Servicing.Historical.DiscoverHistoricalFacilitiesHandler>();
        services.AddScoped<Application.Servicing.Historical.DiscoverHistoricalLoanHandler>();
        services.AddScoped<Application.Servicing.Historical.AssignHistoricalLoanToCaseHandler>();
        services.AddScoped<Application.Servicing.Historical.ReceiveHistoricalEvidencePackHandler>();
        services.AddScoped<Application.Servicing.Historical.AttachHistoricalEvidenceFileHandler>();
        services.AddScoped<Application.Servicing.Historical.ReconstructHistoricalOpeningBalanceHandler>();
        services.AddScoped<Application.Servicing.Historical.SubmitOpeningBalanceCertificationHandler>();
        services.AddScoped<Application.Servicing.Historical.DecideOpeningBalanceCertificationHandler>();
        services.AddScoped<Application.Servicing.Historical.ActivateHistoricalFacilityHandler>();
        services.AddScoped<Application.Servicing.Historical.CheckHistoricalFacilityAfterActivationHandler>();
        services.AddScoped<Application.Servicing.Historical.ListHistoricalOnboardingsHandler>();
        services.AddScoped<Application.Servicing.Historical.GetHistoricalOnboardingHandler>();
        services.AddScoped<Application.Servicing.Historical.GetHistoricalCertificationHistoryHandler>();
        services.AddScoped<Application.Servicing.Historical.GetHistoricalOnboardingAuditHandler>();
        services.AddScoped<Application.Servicing.Historical.GetPortalHistoricalOpeningsHandler>();
        services.AddScoped<Application.Servicing.Booking.GetBookingReconciliationDashboardHandler>();
        services.AddScoped<Application.Servicing.Booking.GetFacilityLifecycleHandler>();
        services.AddScoped<Application.Servicing.Booking.GetFacilityByIdHandler>();
        services.AddScoped<Application.Servicing.Booking.GetFacilityReconciliationHandler>();

        // Servicing read-back (CRMS-LR-005, LR-006, LR-010): core banking's transactions, balances and
        // nightly-debit failures mirrored per facility, the nightly reconciliation, the Repayments tab,
        // the portal's servicing reads and its REPAYMENT_* / BALANCE_* / FACILITY_SETTLED updates. Every
        // part is behind a financial switch (ServicingReadBackEnabled, ServicingReconciliationEnabled,
        // ServicingPortalEventsEnabled), all off until two people turn them on.
        services.AddSingleton(configuration.GetSection(Application.Servicing.ServicingReadBackSettings.SectionName)
            .Get<Application.Servicing.ServicingReadBackSettings>() ?? new Application.Servicing.ServicingReadBackSettings());
        services.AddScoped<ILoanServicingRepository, Persistence.Repositories.Servicing.LoanServicingRepository>();
        services.AddScoped<Application.Servicing.ServicingPortalEventWriter>();
        // The rest of LR-006 (CRMSQA#10): the booking checked against its case, and the FACILITY_* and
        // SCHEDULE_* updates, behind ServicingPortalLifecycleUpdates. Optional on the sync and the
        // FACILITY_BOOKED handler, so both are injected here.
        services.AddScoped<Application.Servicing.FacilityBookingCheck>();
        services.AddScoped<Application.Servicing.ServicingLifecycleUpdates>();
        services.AddScoped<Application.Servicing.ILoanServicingSync, Application.Servicing.LoanServicingSync>();
        services.AddScoped<Application.Servicing.ServicingReconciliationJob>();
        services.AddScoped<Application.Servicing.RunServicingReconciliationHandler>();
        // A manual run is handed to the background, one at a time per server (singleton guard).
        services.AddSingleton<Application.Servicing.IServicingReconciliationLauncher, BackgroundServices.ServicingReconciliationLauncher>();
        // Closing a reconciliation exception by hand: proposed by one person, confirmed or rejected by another.
        services.AddScoped<Application.Servicing.RequestServicingExceptionResolveHandler>();
        services.AddScoped<Application.Servicing.ConfirmServicingExceptionResolveHandler>();
        services.AddScoped<Application.Servicing.RejectServicingExceptionResolveHandler>();
        // Rebuilding a balance snapshot from the stored transactions: one person asks, another confirms (LR-005 SL-API).
        services.AddScoped<Application.Servicing.GetProjectionReplayHandler>();
        services.AddScoped<Application.Servicing.GetPendingProjectionRebuildsHandler>();
        services.AddScoped<Application.Servicing.RequestProjectionRebuildHandler>();
        services.AddScoped<Application.Servicing.ConfirmProjectionRebuildHandler>();
        services.AddScoped<Application.Servicing.RejectProjectionRebuildHandler>();
        services.AddScoped<Application.Servicing.GetRepaymentsViewHandler>();
        services.AddScoped<Application.Servicing.RefreshFacilityFromCoreBankingHandler>();
        services.AddScoped<Application.Servicing.GetServicingReconciliationOverviewHandler>();
        services.AddScoped<Application.Servicing.PortalFacilityResolver>();
        services.AddScoped<Application.Servicing.GetPortalFacilityHandler>();
        services.AddScoped<Application.Servicing.GetPortalScheduleHandler>();
        services.AddScoped<Application.Servicing.GetPortalScheduleHistoryHandler>();
        services.AddScoped<Application.Servicing.GetPortalBalanceHandler>();
        services.AddScoped<Application.Servicing.GetPortalRepaymentsHandler>();
        services.AddScoped<Application.Servicing.GetPortalRepaymentAllocationHandler>();
        services.AddScoped<Application.Servicing.GetPortalReconciliationHandler>();
        services.AddScoped<Application.Servicing.RequestPortalRefreshHandler>();
        services.AddScoped<Application.Servicing.GetServicingOutboxHealthHandler>();
        services.AddHostedService<BackgroundServices.ServicingReconciliationBackgroundService>();

        // Core banking / GL posting and confirmation (CRMS-LR-013, CRMSQA#17): the orchestrator, its GL check (also run
        // by the nightly reconciliation), the two-person account mappings, the staff and API handlers, and the worker.
        // Nothing is sent unless PostingOrchestratorEnabled and the type's own switches are on (all off).
        services.AddSingleton(configuration.GetSection(Application.Posting.PostingSettings.SectionName)
            .Get<Application.Posting.PostingSettings>() ?? new Application.Posting.PostingSettings());
        services.AddScoped<IFinancialPostingRepository, Persistence.Repositories.Servicing.FinancialPostingRepository>();
        services.AddScoped<Application.Posting.GlReconciliationService>();
        services.AddScoped<Application.Posting.FinancialPostingOrchestrator>();
        services.AddScoped<Application.Posting.SubmitPostingInstructionHandler>();
        services.AddScoped<Application.Posting.ActOnPostingHandler>();
        services.AddScoped<Application.Posting.GetPostingQueueHandler>();
        services.AddScoped<Application.Posting.GetPostingDetailHandler>();
        services.AddScoped<Application.Posting.ProposePostingAccountMappingHandler>();
        services.AddScoped<Application.Posting.DecidePostingAccountMappingHandler>();
        services.AddScoped<Application.Posting.GetPostingAccountMappingsHandler>();
        services.AddScoped<Application.Posting.GetPostableApprovalsHandler>();
        services.AddHostedService<BackgroundServices.PostingWorkerBackgroundService>();

        // Mixed cash and grain repayment (CRMS-LR-011, CRMSQA#15): the per-loan reservation every channel shares, the
        // coordination that follows each reservation through the orchestrator (also the orchestrator's last check before a
        // send and the read-back's settlement gate), excess value with two-person treatments and refunds, the staff and
        // portal reads, and the coordination worker. All inert until MixedRepaymentEnabled is on (off).
        services.AddScoped<IRepaymentReservationRepository, Persistence.Repositories.Servicing.RepaymentReservationRepository>();
        services.AddScoped<Application.Servicing.Mixed.MixedRepaymentEvents>();
        services.AddScoped<Application.Servicing.Mixed.RepaymentReservationService>();
        services.AddScoped<Application.Servicing.Mixed.MixedRepaymentCoordinator>();
        services.AddScoped<Application.Posting.IRepaymentCoordination>(sp => sp.GetRequiredService<Application.Servicing.Mixed.MixedRepaymentCoordinator>());
        services.AddScoped<Application.Servicing.IFacilitySettlementGate>(sp => sp.GetRequiredService<Application.Servicing.Mixed.MixedRepaymentCoordinator>());
        services.AddScoped<Application.Servicing.Mixed.ExcessValueService>();
        services.AddScoped<Application.Servicing.Mixed.MixedRepaymentSummaryBuilder>();
        services.AddScoped<Application.Servicing.Mixed.GetMixedRepaymentSummaryHandler>();
        services.AddScoped<Application.Servicing.Mixed.GetMixedRepaymentAuditHandler>();
        services.AddScoped<Application.Servicing.Mixed.ProposeExcessTreatmentHandler>();
        services.AddScoped<Application.Servicing.Mixed.ExecuteExcessTreatmentHandler>();
        services.AddScoped<Application.Servicing.Mixed.SubmitMixedComponentHandler>();
        services.AddScoped<Application.Servicing.Mixed.GetPortalMixedRepaymentHandler>();
        services.AddScoped<Application.Servicing.Mixed.ReservePortalGrainHandler>();
        services.AddScoped<Application.Servicing.Mixed.ReserveCashSourceHandler>();
        services.AddScoped<Application.Servicing.Mixed.ReservationReleaseService>();
        services.AddScoped<Application.Servicing.Mixed.RequestReservationReleaseHandler>();
        services.AddScoped<Application.Servicing.Mixed.ReleaseReservationHandler>();
        services.AddScoped<Application.Servicing.Mixed.CancelPortalGrainReservationHandler>();
        services.AddHostedService<BackgroundServices.MixedRepaymentBackgroundService>();
        // GMP batch classification and settlement exclusivity (CRMS-LR-007, CRMSQA#11): the portal's grain allocations,
        // the exclusivity register, the per-loan reservations, the staff and portal handlers, and the worker that takes an
        // approved offset to the posting orchestrator. Nothing is taken or posted unless GrainRepaymentPostingEnabled is on.
        services.AddScoped<IGrainAllocationRepository, Persistence.Repositories.Servicing.GrainAllocationRepository>();
        services.AddScoped<Application.Grain.GrainOffsetService>();
        services.AddScoped<Application.Grain.IntakeGrainAllocationHandler>();
        services.AddScoped<Application.Grain.GetPortalGrainAllocationHandler>();
        services.AddScoped<Application.Grain.GetPortalGrainBatchHandler>();
        services.AddScoped<Application.Grain.GetGrainIntakeQueueHandler>();
        services.AddScoped<Application.Grain.GetGrainAllocationDetailHandler>();
        services.AddScoped<Application.Grain.GetGrainBatchHandler>();
        services.AddScoped<Application.Grain.ActOnGrainAllocationHandler>();
        // Grain repayment approval and posting (CRMS-LR-009, CRMSQA#13): the check just before posting, the readiness and
        // history reads, and the allocation block on REPAYMENT_CONFIRMED / REPAYMENT_REVERSED (picked up by the portal writer).
        services.AddScoped<Application.Grain.GrainOffsetPostingGate>();
        services.AddScoped<Application.Grain.GetGrainPostingReadinessHandler>();
        services.AddScoped<Application.Grain.GetGrainRepaymentHistoryHandler>();
        // The grain allocation block, then (CRMS-LR-014) the correction block: one enricher chain for the portal writer.
        services.AddScoped<Application.Grain.GrainRepaymentEventEnricher>();
        services.AddScoped<Application.Servicing.IServicingPortalEventEnricher>(sp => new Application.Corrections.CorrectionEventEnricher(
            sp.GetRequiredService<IFinancialCorrectionRepository>(), sp.GetRequiredService<Application.Grain.GrainRepaymentEventEnricher>()));
        services.AddHostedService<BackgroundServices.GrainOffsetBackgroundService>();
        // Exchange and e-WR verification, commodity valuation and receipt pledges (CRMS-LR-008, CRMSQA#12). No exchange
        // offers a receipt interface yet, so the only adapter is the manual fallback; an exchange adapter is one more
        // IExchangeReceiptVerifier registration. Nothing works unless its switch is on (all three off).
        services.AddSingleton(configuration.GetSection(Application.Commodity.CommoditySettings.SectionName)
            .Get<Application.Commodity.CommoditySettings>() ?? new Application.Commodity.CommoditySettings());
        services.AddScoped<ICommodityRepository, Persistence.Repositories.Servicing.CommodityRepository>();
        // The LR-007 allocation register (GrainAllocation and its exclusivity ledger) as the e-WR side reads it: one
        // allocation register, read here, never copied.
        services.AddScoped<Application.Commodity.IGrainAllocationLookup, Application.Commodity.GrainAllocationRegisterLookup>();
        services.AddSingleton<Application.Commodity.IExchangeReceiptVerifier, Application.Commodity.ManualReceiptVerifier>();
        services.AddSingleton<Application.Commodity.IExchangeReceiptVerifiers, Application.Commodity.ExchangeReceiptVerifiers>();
        services.AddScoped<Application.Commodity.CommodityExceptionWriter>();
        services.AddScoped<Application.Commodity.CommodityOffsetEvidence>();
        services.AddScoped<Application.Commodity.RegisterWarehouseReceiptHandler>();
        services.AddScoped<Application.Commodity.VerifyReceiptWithExchangeHandler>();
        services.AddScoped<Application.Commodity.RecordManualReceiptVerificationHandler>();
        services.AddScoped<Application.Commodity.DecideManualReceiptVerificationHandler>();
        services.AddScoped<Application.Commodity.RequestReceiptReversalHandler>();
        services.AddScoped<Application.Commodity.DecideReceiptReversalHandler>();
        services.AddScoped<Application.Commodity.ApplyReceiptStatusNoticeHandler>();
        services.AddScoped<Application.Commodity.ProposeCommodityPriceHandler>();
        services.AddScoped<Application.Commodity.DecideCommodityPriceHandler>();
        services.AddScoped<Application.Commodity.PreviewCommodityValuationHandler>();
        services.AddScoped<Application.Commodity.RequestCommodityValuationHandler>();
        services.AddScoped<Application.Commodity.DecideCommodityValuationHandler>();
        services.AddScoped<Application.Commodity.RequestValuationReleaseHandler>();
        services.AddScoped<Application.Commodity.DecideValuationReleaseHandler>();
        services.AddScoped<Application.Commodity.RequestReceiptPledgeHandler>();
        services.AddScoped<Application.Commodity.ReceiptPledgeDecisionHandler>();
        services.AddScoped<Application.Commodity.GetWarehouseReceiptsHandler>();
        services.AddScoped<Application.Commodity.GetCommodityPricesHandler>();
        services.AddScoped<Application.Commodity.GetReceiptHistoryHandler>();
        services.AddScoped<Application.Commodity.ReconcileCommodityReceiptsHandler>();
        services.AddScoped<Application.Commodity.GetReceiptEligibilityHandler>();

        // Cash repayment and bank reconciliation (CRMS-LR-010, CRMSQA#14): approved collection and virtual accounts, statement
        // import and matching, the suspense queue, the two-person posting through the orchestrator (reserving through the
        // shared reservation ledger above), three-way reconciliation, and the portal's how-to-pay read and payment notices.
        // All inert until "Cash: collection-account route" (and, for the portal, its own switches) is on (off).
        services.AddSingleton(configuration.GetSection(Application.Cash.CashRepaymentSettings.SectionName)
            .Get<Application.Cash.CashRepaymentSettings>() ?? new Application.Cash.CashRepaymentSettings());
        services.AddScoped<ICashRepaymentRepository, Persistence.Repositories.Servicing.CashRepaymentRepository>();
        services.AddScoped<Application.Cash.CollectionRouteService>();
        services.AddScoped<Application.Cash.CashReconciliationService>();
        services.AddScoped<Application.Cash.CashAccountService>();
        services.AddScoped<Application.Cash.CashQueryService>();
        services.AddScoped<Application.Cash.CashPortalService>();
        services.AddHostedService<BackgroundServices.CashRepaymentBackgroundService>();

        // Reversals, cancellations and exception management (CRMS-LR-014, CRMSQA#18): the correction register with its eligibility
        // checks, the correction orchestrator (cancellations through the approved lifecycle; reversals and interest or charge
        // corrections through LR-012 and the LR-013 orchestrator), its hold on the posting orchestrator, the one exception register's
        // lifecycle, the reads, and the worker. Inert while FinancialReversalEnabled is off (off).
        services.AddScoped<IFinancialCorrectionRepository, Persistence.Repositories.Servicing.FinancialCorrectionRepository>();
        services.AddScoped<Application.Corrections.ReversalEligibilityService>();
        services.AddScoped<Application.Corrections.CancellationEligibilityService>();
        services.AddScoped<Application.Corrections.FinancialCorrectionService>();
        services.AddScoped<Application.Posting.IPostingHolds, Application.Corrections.CorrectionPostingHolds>();
        services.AddScoped<Application.Corrections.FinancialExceptionService>();
        services.AddScoped<Application.Corrections.CorrectionQueries>();
        services.AddHostedService<BackgroundServices.CorrectionWorkerBackgroundService>();
        // Portfolio exposure, arrears and recovery reporting (CRMS-LR-017, CRMSQA#21): daily snapshots built from the repayment
        // module's figures, the dashboard modules A to I, recovery cases, exports made in the background and downloaded through a
        // signed link, programme grants, the reporting audit and the portal's attribute feed. All inert until "Portfolio financial
        // reporting" is on (off). Opening-balance standing comes from LR-015 through HistoricalOpeningCertificationReader.
        services.AddScoped<IPortfolioRepository, Persistence.Repositories.Servicing.PortfolioRepository>();
        services.AddScoped<Persistence.Repositories.Servicing.HistoricalOpeningCertificationReader>();
        services.AddScoped<Application.Portfolio.IPortfolioOpeningCertification>(sp => sp.GetRequiredService<Persistence.Repositories.Servicing.HistoricalOpeningCertificationReader>());
        services.AddSingleton<Application.Portfolio.IPortfolioSpreadsheetWriter, Documents.PortfolioSpreadsheetWriter>();
        services.AddScoped<Application.Portfolio.PortfolioAccessService>();
        services.AddScoped<Application.Portfolio.PortfolioSnapshotService>();
        services.AddScoped<Application.Portfolio.PortfolioQueryService>();
        services.AddScoped<Application.Portfolio.RecoveryCaseService>();
        services.AddScoped<Application.Portfolio.PortfolioExportService>();
        services.AddScoped<Application.Portfolio.PortfolioFeedService>();
        services.AddHostedService<BackgroundServices.PortfolioReportingBackgroundService>();

        // Programme financing adapters (CRMS-LR-019): the adapter family and its registry, CPF (slice A) and RH-SHF described through
        // the contract (never routed through it). NAPEIFP (slice B) registers its adapter here beside CPF's. Everything is behind the
        // programme's own adapter switch (CpfRepaymentAdapterEnabled, off), and books only through the shared LR-003 booking.
        services.AddScoped<IProgrammeRepository, Persistence.Repositories.Programmes.ProgrammeRepository>();
        services.AddScoped<Application.Programmes.IProgrammeFinancingAdapter, Application.Programmes.CpfFinancingAdapter>();
        // NAPEIFP (CRMS-LR-019 slice B): a new track (NAMP is not reused), behind NapeifpRepaymentAdapterEnabled (off).
        services.AddScoped<Application.Programmes.IProgrammeFinancingAdapter, Application.Programmes.NapeifpFinancingAdapter>();
        services.AddScoped<Application.Programmes.IProgrammeFinancingAdapter, Application.Programmes.RhshfFinancingAdapter>();
        services.AddScoped<Application.Programmes.IProgrammeAdapterRegistry, Application.Programmes.ProgrammeAdapterRegistry>();
        services.AddScoped<Application.Programmes.ProgrammePortalEvents>();
        services.AddScoped<Application.Programmes.ProgrammeExceptions>();
        services.AddScoped<Application.Programmes.ProgrammeFinancingService>();
        services.AddScoped<Application.Programmes.ProgrammeFacilityBooking>();
        services.AddScoped<Application.Programmes.NapeifpProgrammeService>();

        // Schedule versions and amendments (CRMS-LR-004, CRMSQA#8). Core banking stays the schedule engine;
        // the CRMS records each schedule, approves changes by two people and has core banking reschedule.
        // Everything users or the portal see is behind ScheduleVersionsEnabled and IndicativePreviewMarking (off).
        services.AddScoped<IScheduleVersionRepository, Persistence.Repositories.Servicing.ScheduleVersionRepository>();
        services.AddScoped<Application.Servicing.IScheduleVersionRecorder, Application.Servicing.ScheduleVersionRecorder>();
        services.AddScoped<Application.Servicing.IScheduleAmendmentApproval, Application.Servicing.ScheduleAmendmentApproval>();
        services.AddScoped<Application.Servicing.ScheduleAmendmentExecutor>();
        services.AddScoped<Application.Servicing.GetScheduleVersionsHandler>();
        services.AddScoped<Application.Servicing.GetScheduleVersionHandler>();
        services.AddScoped<Application.Servicing.GetActiveScheduleVersionHandler>();
        services.AddScoped<Application.Servicing.CaptureScheduleVersionHandler>();
        services.AddScoped<Application.Servicing.PreviewFacilityScheduleHandler>();
        services.AddScoped<Application.Servicing.ReplayScheduleVersionHandler>();
        services.AddScoped<Application.Servicing.GetScheduleAmendmentsHandler>();
        services.AddScoped<Application.Servicing.RequestScheduleAmendmentHandler>();
        services.AddScoped<Application.Servicing.ApproveScheduleAmendmentHandler>();
        services.AddScoped<Application.Servicing.RejectScheduleAmendmentHandler>();
        services.AddScoped<Application.Servicing.WithdrawScheduleAmendmentHandler>();
        services.AddScoped<Application.Servicing.RetryScheduleAmendmentHandler>();
        services.AddScoped<IDomainEventHandler<Domain.Aggregates.Servicing.CreditFacilityBookedEvent>, Events.Handlers.ScheduleVersionAtBookingHandler>();

        // RH-SHF — Collateral (S/N 16), per RSHSF_Programme_Details.docx
        services.AddScoped<IRhshfCollateralRepository, RhshfCollateralRepository>();
        services.AddScoped<IRhshfCreditPaperRepository, RhshfCreditPaperRepository>();

        // RH-SHF — per-case comment thread (mirrors Corporate's Comments tab)
        services.AddScoped<IRhshfCommentRepository, RhshfCommentRepository>();
        services.AddScoped<Application.Rhshf.Commands.AddRhshfCommentHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfCommentsHandler>();

        // Core-banking account statement — reused by the RH-SHF Bank Statements tab to pull the
        // FAC's BOA account transactions (registered concretely so the Intranet AppService resolves it).
        services.AddScoped<Application.CoreBanking.Queries.GetAccountStatementHandler>();

        // RH-SHF — guarantors (staff-captured; bureau-checked via ProcessRhshfCreditChecks)
        services.AddScoped<IRhshfGuarantorRepository, RhshfGuarantorRepository>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfGuarantorsHandler>();
        services.AddScoped<Application.Rhshf.Commands.AddRhshfGuarantorHandler>();
        services.AddScoped<Application.Rhshf.Commands.UpdateRhshfGuarantorHandler>();
        services.AddScoped<Application.Rhshf.Commands.RemoveRhshfGuarantorHandler>();

        // RH-SHF — financial statements (3-year financial analysis)
        services.AddScoped<IRhshfFinancialStatementRepository, RhshfFinancialStatementRepository>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfFinancialAnalysisHandler>();
        services.AddScoped<Application.Rhshf.Commands.SaveRhshfFinancialStatementHandler>();
        services.AddScoped<Application.Rhshf.Commands.SaveRhshfAuditedYearHandler>();

        // RH-SHF — the Credit Officer's recommended loan (Loan Recommendation tab)
        services.AddScoped<IRhshfLoanRecommendationRepository, Persistence.Repositories.Rhshf.RhshfLoanRecommendationRepository>();
        services.AddScoped<Application.Rhshf.Commands.SaveRhshfLoanRecommendationHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfLoanRecommendationHandler>();

        services.AddScoped<Application.Rhshf.Commands.ReplaceRhshfFinancialStatementsHandler>();
        services.AddScoped<Application.Rhshf.Commands.RhshfFinancialStatementLifecycleHandler>();
        services.AddScoped<Application.Rhshf.Commands.RecordRhshfCollateralHandler>();
        services.AddScoped<Application.Rhshf.Commands.AssertRhshfCollateralPerfectionHandler>();
        services.AddScoped<Application.Rhshf.Commands.RecordRhshfCollateralValuationHandler>();
        services.AddScoped<Application.Rhshf.Services.RhshfCreditPaperSourceLoader>();
        services.AddScoped<Application.Rhshf.Commands.StartRhshfCreditPaperHandler>();
        services.AddScoped<Application.Rhshf.Commands.SaveRhshfCreditPaperHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfCreditPaperHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfCreditPaperVersionHandler>();
        services.AddScoped<Application.Rhshf.Services.RhshfCreditPaperPrintLoader>();
        services.AddScoped<Application.Rhshf.Interfaces.IRhshfCreditPaperPdfGenerator, Documents.RhshfCreditPaperPdfGenerator>();
        services.AddScoped<Application.Rhshf.Commands.GenerateRhshfCreditPaperPdfHandler>();
        services.AddScoped<Application.Rhshf.Commands.AddRhshfProfilingCollateralHandler>();
        services.AddScoped<Application.Rhshf.Commands.RemoveRhshfProfilingCollateralHandler>();
        services.AddScoped<Application.Rhshf.Commands.UploadRhshfProfilingCollateralDocumentHandler>();
        services.AddScoped<Application.Rhshf.Commands.AddRhshfCollateralDocumentHandler>();
        services.AddScoped<Application.Rhshf.Queries.GetRhshfCollateralHandler>();
        services.AddScoped<Application.Rhshf.Queries.DownloadRhshfSupportingDocumentHandler>();
        services.AddScoped<Application.Rhshf.Queries.DownloadRhshfOfferDocumentHandler>();
        services.AddScoped<Application.Rhshf.Queries.DownloadRhshfCollateralDocumentHandler>();

        var rhshfCallbackSection = configuration.GetSection(RhshfSettings.SectionName);
        if (rhshfCallbackSection.Exists() && !rhshfCallbackSection.GetValue<bool>("CallbackUseMock"))
        {
            services.AddHttpClient<IRhshfCallbackService, RhshfCallbackService>(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(rhshfCallbackSection.GetValue<int>("CallbackTimeoutSeconds", 30));
            })
            .AddHttpMessageHandler<ThirdPartyApiLoggingHandler>();
        }
        else
        {
            services.AddScoped<IRhshfCallbackService, MockRhshfCallbackService>();
        }

        // FAC loan dashboard, schedules and statements (CRMS-LR-016, CRMSQA#20): the feed the portal and the staff panel read,
        // the statement and schedule documents with their access log, and the PDF and Excel renderer. Opening-balance
        // certification is read from CRMS-LR-015; until that is in, no facility has one (replace this registration there).
        services.AddScoped<IFacStatementRepository, Persistence.Repositories.Servicing.FacStatementRepository>();
        // LR-015 is the one source of the opening-balance standing (registered with portfolio reporting above).
        services.AddScoped<Application.Servicing.Statements.IOpeningBalanceCertifications>(sp => sp.GetRequiredService<Persistence.Repositories.Servicing.HistoricalOpeningCertificationReader>());
        services.AddSingleton<Application.Servicing.Statements.IFacDocumentRenderer>(_ => new Documents.FacDocumentRenderer());
        services.AddScoped<Application.Servicing.Statements.FacLoanFeedService>();
        services.AddScoped<Application.Servicing.Statements.FacStatementService>();
        services.AddScoped<Application.Servicing.Statements.FacStatementStaffService>();

        // Release certification (CRMS-LR-020, CRMSQA#24): gates G1 to G8 signed through the approval engine, the production
        // activation guard the switch handlers consult (production environments only), the evidence register, the
        // activation scope the posting orchestrator reads (shadow and pilot phases; inert while no switch has a phase) and the
        // shadow comparison with its hourly worker.
        services.AddScoped<IReleaseCertificationRepository, Persistence.Repositories.Certification.ReleaseCertificationRepository>();
        // Fails safe: on unless Servicing:ReleaseControls:Production is explicitly false, and never off on a production host (ASP.NET
        // Production whose Servicing:EnvironmentName does not name a test environment). A host without IHostEnvironment counts as production.
        services.AddSingleton(sp => ReleaseControlSetup.Build(configuration, sp.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>(),
            sp.GetRequiredService<Application.Servicing.IServicingEnvironment>().Name));
        services.AddScoped<Application.Certification.IReleaseActivationGuard, Application.Certification.ReleaseActivationGuard>();
        services.AddScoped<Application.Certification.ReleaseGateService>();
        services.AddScoped<Application.Certification.ReleaseEvidenceService>();
        services.AddScoped<Application.Posting.IActivationScope, Application.Posting.ActivationScope>();
        services.AddScoped<Application.Certification.ShadowComparisonService>();
        services.AddHostedService<BackgroundServices.ShadowComparisonBackgroundService>();

        // Approval Gate
        services.Configure<WorkflowApprovalGateSettings>(configuration.GetSection(WorkflowApprovalGateSettings.SectionName));
        services.AddScoped<Application.Workflow.Interfaces.IApprovalGateConfig, Workflow.ApprovalGateConfig>();
        services.AddScoped<Application.Workflow.Queries.CheckApprovalGateHandler>();
        services.AddScoped<Application.Workflow.Commands.SaveApprovalOverrideHandler>();
        services.AddScoped<Application.Workflow.Commands.GetApprovalOverridesHandler>();

        return services;
    }

    /// <summary>
    /// Retry policy for Core Banking API: 2 retries with exponential backoff (1s, 2s), for reads only.
    /// Core banking honours no idempotency key, so a POST that timed out may already have been applied
    /// (a loan created, approved or disbursed); sending it again is the caller's decision, made after
    /// reading the loan back — never an automatic retry.
    /// </summary>
    private static Func<HttpRequestMessage, IAsyncPolicy<HttpResponseMessage>> GetCoreBankingRetryPolicy()
    {
        var retry = HttpPolicyExtensions
            .HandleTransientHttpError()
            .WaitAndRetryAsync(2, retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt - 1)));
        var noRetry = Policy.NoOpAsync<HttpResponseMessage>();
        return request => request.Method == HttpMethod.Get ? retry : noRetry;
    }

    /// <summary>
    /// Retry policy for SmartComply API: 3 retries with exponential backoff (2s, 4s, 8s).
    /// Handles transient HTTP errors (5xx, 408, network failures).
    /// </summary>
    private static IAsyncPolicy<HttpResponseMessage> GetSmartComplyRetryPolicy()
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .OrResult(msg => msg.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            .WaitAndRetryAsync(3, retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)));
    }

    /// <summary>
    /// Circuit breaker for SmartComply API: Opens after 5 consecutive failures, stays open for 30 seconds.
    /// Prevents cascading failures when the credit bureau is down.
    /// </summary>
    private static IAsyncPolicy<HttpResponseMessage> GetSmartComplyCircuitBreakerPolicy()
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .CircuitBreakerAsync(5, TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// Retry policy for NAMP callback: 3 retries with exponential backoff (2s, 4s, 8s).
    /// Callbacks are fire-and-forget from the domain perspective but we retry before giving up.
    /// </summary>
    private static IAsyncPolicy<HttpResponseMessage> GetNampCallbackRetryPolicy()
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .WaitAndRetryAsync(3, retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)));
    }
}
