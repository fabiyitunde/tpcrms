using CRMS.Domain.Aggregates.Location;
using CRMS.Domain.Aggregates.ProductCatalog;
using CRMS.Domain.Common;
using CRMS.Domain.Constants;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.ValueObjects;
using CRMS.Application.Identity.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using InterestRateType = CRMS.Domain.ValueObjects.InterestRateType;

namespace CRMS.Infrastructure.Persistence;

/// <summary>
/// Provides seed data for initial system setup.
/// </summary>
public static class SeedData
{
    // Depth → LocationType mapping for Bank of Agriculture.
    // BOA's Fineract hierarchy has no Region level, so Zones sit directly under HO.
    // Adjust this map when deploying for institutions with different hierarchies.
    private static readonly Dictionary<int, LocationType> BoaDepthMap = new()
    {
        [1] = LocationType.HeadOffice,
        [2] = LocationType.Zone,
        [3] = LocationType.Branch,
    };

    public static async Task SeedAsync(CRMSDbContext context, ILogger logger, IPasswordHasher? passwordHasher = null, bool isDevelopment = false)
    {
        await SeedLocationsAsync(context, logger);
        await SeedRolesAsync(context, logger);
        await SeedSecurityEmailTemplatesAsync(context, logger);
        await SeedNampWorkflowEmailTemplatesAsync(context, logger);
        await SeedStaffHandoffEmailTemplatesAsync(context, logger);
        await SeedRhshfFacEmailTemplatesAsync(context, logger);

        // NAMP workflow stage config, routing bands, and pre-deployment checklist templates.
        // System-generated and required in every environment — idempotent (skips if already seeded).
        await NampWorkflowSeeder.SeedAsync(context, logger);

        // RH-SHF committee routing bands — same idempotent, every-environment pattern as NAMP above.
        await RhshfWorkflowSeeder.SeedAsync(context, logger);

        await SeedFeatureAccessRulesAsync(context, logger);

        // Loan repayment module (CRMS-LR-020): financial switches, all off, and servicing policy defaults.
        // Failure-tolerant: a missing table (AutoMigrate off, migration not yet applied) must not stop the
        // rest of start-up. Every switch then reads off, which is what an unregistered switch reads anyway.
        try
        {
            await ServicingControlsSeeder.SeedAsync(context, logger);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Servicing controls could not be seeded; start-up continues and every financial switch reads off until they are.");
            context.ChangeTracker.Clear();
        }

        // Money approvals (CRMS-LR-012): the starting approval matrix, once. Same failure tolerance: with
        // no matrix nothing can be routed, which is what the engine does while its switch is off anyway.
        try
        {
            await ApprovalMatrixSeeder.SeedAsync(context, logger);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The approval matrix could not be seeded; start-up continues and no money action can be routed until it is.");
            context.ChangeTracker.Clear();
        }

        // Loan products and committees are configured by the admin via the UI in production.
        // In development they are seeded with mock data for testing convenience.
        if (isDevelopment)
        {
            await SeedLoanProductsAsync(context, logger);
            await SeedStandingCommitteesAsync(context, logger);
        }

        if (passwordHasher != null)
        {
            await SeedBootstrapAdminAsync(context, logger, passwordHasher);
            if (isDevelopment)
                await SeedTestUsersAsync(context, logger, passwordHasher);
        }

        // Last, and failure-tolerant: a facility for every loan already disbursed before facilities existed.
        await CreditFacilityBackfill.RunAsync(context, logger);
    }

    /// <summary>
    /// One row per configurable feature, added when missing and never changed afterwards: the
    /// roles on it are the administrator's choice. A new row carries its feature's default roles
    /// (<see cref="Domain.Aggregates.Access.FeatureKeys.DefaultRoles"/>) — none for most features, so
    /// they start with system administrators only until someone ticks a role in Admin &gt; Feature Access.
    /// </summary>
    public static async Task SeedFeatureAccessRulesAsync(CRMSDbContext context, ILogger logger)
    {
        var existing = await context.FeatureAccessRules.Select(r => r.FeatureKey).ToListAsync();
        var missing = Domain.Aggregates.Access.FeatureKeys.All.Where(k => !existing.Contains(k)).ToList();
        if (missing.Count == 0)
            return;

        foreach (var key in missing)
        {
            var rule = Domain.Aggregates.Access.FeatureAccessRule.Create(key, Domain.Aggregates.Access.FeatureKeys.DefaultRoles(key));
            rule.SetAuditInfo("System Seeder", isNew: true);
            context.FeatureAccessRules.Add(rule);
        }
        await context.SaveChangesAsync();
        logger.LogInformation("Seeded feature access rule(s): {Keys}.", string.Join(", ", missing));
    }

    private static async Task SeedLocationsAsync(CRMSDbContext context, ILogger logger)
    {
        await FineractOfficeSeeder.SeedAsync(
            context,
            logger,
            embeddedResourceName: "boaoffices.json",
            depthMap: BoaDepthMap);
    }

    private static async Task SeedRolesAsync(CRMSDbContext context, ILogger logger)
    {
        var existingRoleNames = await context.Roles.Select(r => r.Name).ToListAsync();
        var missingRoles = Roles.AllRoles.Where(r => !existingRoleNames.Contains(r)).ToList();

        if (missingRoles.Count == 0)
        {
            logger.LogInformation("Roles already seeded, skipping");
            return;
        }

        logger.LogInformation("Seeding {Count} missing role(s): {Roles}", missingRoles.Count, string.Join(", ", missingRoles));

        foreach (var roleName in missingRoles)
        {
            var description = Roles.RoleDescriptions.GetValueOrDefault(roleName, roleName);
            var role = ApplicationRole.Create(roleName, description, RoleType.System);
            await context.Roles.AddAsync(role);
        }

        await context.SaveChangesAsync();
        logger.LogInformation("Roles seeded successfully");
    }

    /// <summary>
    /// Seeds/refreshes the identity/security email templates (account created, password changed,
    /// password reset) in every environment. Upserts on each startup so design changes propagate.
    /// </summary>
    private static async Task SeedSecurityEmailTemplatesAsync(CRMSDbContext context, ILogger logger)
    {
        var actorId = (await context.Users.FirstOrDefaultAsync(u => u.Email == "admin@crms.ng"))?.Id
            ?? Guid.Empty;

        var accountInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">An account has been created for you on the <strong>Bank of Agriculture Credit Risk Management System</strong>. Use the credentials below to sign in.</p>" +
            CredBox("Sign in with", "{{LoginEmail}}", "Temporary password", "{{TempPassword}}") +
            "<p style=\"margin:16px 0;\">For your security, please change your password immediately after your first sign-in.</p>" +
            "<p style=\"margin:16px 0 0;color:#6b7280;font-size:13px;\">If you did not expect this email, please contact your administrator.</p>";

        var changedInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">This confirms that the password for your <strong>Bank of Agriculture CRMS</strong> account was changed on <strong>{{ChangedAt}}</strong>.</p>" +
            "<p style=\"margin:16px 0 0;color:#6b7280;font-size:13px;\">If you did not make this change, contact your administrator immediately.</p>";

        var resetInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 8px;\">We received a request to reset your <strong>Bank of Agriculture CRMS</strong> password. Click the button below to choose a new one. This link is valid for {{ExpiryMinutes}} minutes.</p>" +
            Button("Reset Password", "{{ResetLink}}") +
            "<p style=\"margin:8px 0;color:#6b7280;font-size:12px;\">If the button doesn't work, copy and paste this link into your browser:<br/>" +
            "<a href=\"{{ResetLink}}\" style=\"color:#1f7a3d;word-break:break-all;\">{{ResetLink}}</a></p>" +
            "<p style=\"margin:16px 0 0;color:#6b7280;font-size:13px;\">If you did not request this, you can safely ignore this email — your password will not change.</p>";

        // API consumer setup link (Admin > API Consumers). The email carries the link only; the
        // key and signing secret are made when the link is opened and are shown on that page.
        var setupInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 8px;\">The Bank of Agriculture has prepared a new <strong>{{Issues}}</strong> for your use of its customer credit check API. For security it is not in this email. Open the link below to collect it.</p>" +
            Button("Collect credentials", "{{SetupLink}}") +
            "<p style=\"margin:8px 0;color:#6b7280;font-size:12px;\">If the button does not work, copy and paste this link into your browser:<br/>" +
            "<a href=\"{{SetupLink}}\" style=\"color:#1f7a3d;word-break:break-all;\">{{SetupLink}}</a></p>" +
            "<ul style=\"margin:16px 0;padding-left:20px;color:#1f2937;font-size:14px;line-height:1.7;\">" +
            "<li>The link works once and is valid for {{ExpiryHours}} hours, until {{ExpiresAt}} UTC.</li>" +
            "<li>The credentials are shown once. Have somewhere safe ready to store them before you open it.</li>" +
            "<li>What you use today keeps working until the link is opened. After that it stops working.</li>" +
            "</ul>" +
            "<p style=\"margin:16px 0 0;color:#6b7280;font-size:13px;\">If you were not expecting this email, do not open the link and tell your contact at the bank. If the page says the link has already been used and it was not you, tell the bank at once.</p>";

        var defs = new (string Code, string Name, NotificationType Type, string Subject, string Body, string Html)[]
        {
            (Services.ApiConsumerSetupMailer.TemplateCode, "API Consumer Setup Link", NotificationType.Custom,
                "Collect your Bank of Agriculture API credentials",
                "Dear {{RecipientName}},\n\nThe Bank of Agriculture has prepared a new {{Issues}} for your use of its customer credit check API. " +
                "For security it is not in this email. Open this link to collect it:\n{{SetupLink}}\n\n" +
                "The link works once and is valid for {{ExpiryHours}} hours, until {{ExpiresAt}} UTC.\n" +
                "The credentials are shown once. Have somewhere safe ready to store them before you open it.\n" +
                "What you use today keeps working until the link is opened. After that it stops working.\n\n" +
                "If you were not expecting this email, do not open the link and tell your contact at the bank. " +
                "If the page says the link has already been used and it was not you, tell the bank at once.\n\n" +
                "Regards,\nBank of Agriculture",
                Shell(setupInner)),

            ("ACCOUNT_CREATED", "Account Created", NotificationType.AccountCreated,
                "Your Bank of Agriculture CRMS account is ready",
                "Dear {{RecipientName}},\n\nAn account has been created for you on the Bank of Agriculture CRMS.\n\n" +
                "Sign in with: {{LoginEmail}}\nTemporary password: {{TempPassword}}\n\n" +
                "Please change your password immediately after your first sign-in.\n\n" +
                "If you did not expect this, contact your administrator.\n\nRegards,\nBank of Agriculture CRMS",
                Shell(accountInner)),

            ("PASSWORD_CHANGED", "Password Changed", NotificationType.PasswordChanged,
                "Your CRMS password was changed",
                "Dear {{RecipientName}},\n\nThis confirms that the password for your Bank of Agriculture CRMS account " +
                "was changed on {{ChangedAt}}.\n\nIf you did not make this change, contact your administrator immediately.\n\n" +
                "Regards,\nBank of Agriculture CRMS",
                Shell(changedInner)),

            // Billing > alerts: the vendor's Billing Managers hear about new findings from the billing checks.
            (Application.Billing.Alerts.BillingAlertNames.TemplateCode, "Billing Alert", NotificationType.SystemAlert,
                "CRMS billing: {{Count}} new alert{{Plural}}",
                "Dear {{RecipientName}},\n\nThe billing checks found {{Count}} new condition{{Plural}} worth a look:\n\n{{AlertListText}}\n\n" +
                "Open the billing dashboard: {{DashboardLink}}\n\nRegards,\nCRMS Billing",
                Shell(
                    "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
                    "<p style=\"margin:0 0 12px;\">The billing checks found <strong>{{Count}} new condition{{Plural}}</strong> worth a look.</p>" +
                    "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"border:1px solid #e5e7eb;border-radius:8px;border-collapse:separate;font-size:14px;\">{{AlertListHtml}}</table>" +
                    Button("Open billing dashboard", "{{DashboardLink}}") +
                    "<p style=\"margin:16px 0 0;color:#6b7280;font-size:13px;\">You receive this because you are a Billing Manager. Snooze or dismiss alerts on the dashboard.</p>")),

            ("PASSWORD_RESET", "Password Reset", NotificationType.PasswordReset,
                "Reset your CRMS password",
                "Dear {{RecipientName}},\n\nWe received a request to reset your Bank of Agriculture CRMS password.\n\n" +
                "Use this link to set a new password (valid for {{ExpiryMinutes}} minutes):\n{{ResetLink}}\n\n" +
                "If you did not request this, you can safely ignore this email — your password will not change.\n\n" +
                "Regards,\nBank of Agriculture CRMS",
                Shell(resetInner)),
        };

        var changes = 0;
        foreach (var d in defs)
        {
            var existing = await context.NotificationTemplates
                .FirstOrDefaultAsync(t => t.Code == d.Code && t.Channel == NotificationChannel.Email);

            if (existing is null)
            {
                var result = Domain.Aggregates.Notification.NotificationTemplate.Create(
                    d.Code, d.Name, $"Template for {d.Name}", d.Type, NotificationChannel.Email,
                    d.Body, actorId, subject: d.Subject, bodyHtmlTemplate: d.Html);
                if (result.IsSuccess)
                {
                    await context.NotificationTemplates.AddAsync(result.Value);
                    changes++;
                }
            }
            else if (existing.Subject != d.Subject || existing.BodyTemplate != d.Body || existing.BodyHtmlTemplate != d.Html)
            {
                existing.Update(d.Name, $"Template for {d.Name}", d.Body, actorId, subject: d.Subject, bodyHtmlTemplate: d.Html);
                context.NotificationTemplates.Update(existing);
                changes++;
            }
        }

        if (changes > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation("Seeded/updated {Count} security email template(s)", changes);
        }
    }

    /// <summary>
    /// Seeds/refreshes the NAMP workflow notification email templates in every environment.
    /// Upserts on each startup (same pattern as the security templates) so design changes propagate.
    /// Three templates back the whole NAMP notification matrix:
    ///   NAMP_ACTION_REQUIRED — generic "your stage is ready" mail to the next responsible role;
    ///   NAMP_COMMITTEE_VOTE  — vote-required fan-out to each committee member;
    ///   NAMP_DECLINED        — decline notice to the loan officer.
    /// </summary>
    private static async Task SeedNampWorkflowEmailTemplatesAsync(CRMSDbContext context, ILogger logger)
    {
        var actorId = (await context.Users.FirstOrDefaultAsync(u => u.Email == "admin@crms.ng"))?.Id
            ?? Guid.Empty;

        var queueInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">A new NAMP application has arrived in your branch queue and is awaiting recall and review.</p>" +
            CredBox("Application", "{{ApplicationNumber}}", "Applicant", "{{ApplicantName}}") +
            Button("Open the NAMP queue", "{{ActionUrl}}") +
            "<p style=\"margin:8px 0 0;color:#6b7280;font-size:12px;\">If the button doesn't work, sign in to the CRMS and open the NAMP queue.</p>";

        var actionInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">A NAMP application has reached the <strong>{{StageName}}</strong> stage and is awaiting your action.</p>" +
            CredBox("Application", "{{ApplicationNumber}}", "Applicant", "{{ApplicantName}}") +
            "<p style=\"margin:16px 0 0;\">Please action it within <strong>{{Sla}}</strong>.</p>" +
            Button("Open application", "{{ActionUrl}}") +
            "<p style=\"margin:8px 0 0;color:#6b7280;font-size:12px;\">If the button doesn't work, sign in to the CRMS and open the application from your queue.</p>";

        var voteInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">You are a member of the <strong>{{CommitteeType}}</strong> reviewing the NAMP application below. Your vote is required.</p>" +
            CredBox("Application", "{{ApplicationNumber}}", "Applicant", "{{ApplicantName}}") +
            "<p style=\"margin:16px 0 0;\">Voting deadline: <strong>{{Deadline}}</strong>.</p>" +
            Button("Review &amp; vote", "{{ActionUrl}}");

        var declinedInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">The NAMP application below has been <strong>declined</strong> at the {{StageName}} stage.</p>" +
            CredBox("Application", "{{ApplicationNumber}}", "Applicant", "{{ApplicantName}}") +
            "<p style=\"margin:16px 0 8px;\"><strong>Reason</strong></p>" +
            "<p style=\"margin:0 0 16px;padding:12px 16px;background:#fdf2f2;border:1px solid #f5d0d0;border-radius:8px;color:#7a1f1f;\">{{Reason}}</p>" +
            "<p style=\"margin:16px 0 0;color:#6b7280;font-size:13px;\">No further action is required unless you intend to follow up with the applicant.</p>";

        // To the applicant, not staff: the applicant's name and the officer's details are free text, so
        // they go in through their *Html variables, escaped by the sender.
        var offerDocumentsInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientNameHtml}},</p>" +
            "<p style=\"margin:0 0 16px;\">Your NAMP loan application has been approved. Your offer letter, lease agreement and GPS consent form are attached to this email.</p>" +
            CredBox("Application", "{{ApplicationNumber}}", "Loan amount", "{{LoanAmount}}") +
            "<p style=\"margin:16px 0 8px;\"><strong>What to do next</strong></p>" +
            "<p style=\"margin:0 0 16px;\">Please read the three documents carefully, sign them, and return the signed copies to your Bank of Agriculture branch within <strong>{{Sla}}</strong>. The offer lapses if it is not accepted in time.</p>" +
            "<p style=\"margin:16px 0 0;color:#6b7280;font-size:13px;\">If you have any questions, contact {{OfficerHtml}}.</p>";

        var defs = new (string Code, string Name, NotificationType Type, string Subject, string Body, string Html)[]
        {
            ("NAMP_OFFER_DOCUMENTS", "NAMP Offer Documents (Applicant)", NotificationType.ApplicationApproved,
                "Your NAMP loan offer {{ApplicationNumber}}: documents to sign",
                "Dear {{RecipientName}},\n\nYour NAMP loan application has been approved. Your offer letter, lease agreement and GPS consent form are attached to this email.\n\n" +
                "Application: {{ApplicationNumber}}\nLoan amount: {{LoanAmount}}\n\n" +
                "Please read the three documents carefully, sign them, and return the signed copies to your Bank of Agriculture branch within {{Sla}}. " +
                "The offer lapses if it is not accepted in time.\n\n" +
                "If you have any questions, contact {{Officer}}.\n\nRegards,\nBank of Agriculture",
                Shell(offerDocumentsInner)),

            ("NAMP_NEW_IN_QUEUE", "NAMP New Application In Queue", NotificationType.WorkflowAssigned,
                "New NAMP application {{ApplicationNumber}} in your branch queue",
                "Dear {{RecipientName}},\n\nA new NAMP application has arrived in your branch queue and is awaiting recall and review.\n\n" +
                "Application: {{ApplicationNumber}}\nApplicant: {{ApplicantName}}\n\n" +
                "Open the NAMP queue here: {{ActionUrl}}\n\nRegards,\nBank of Agriculture CRMS",
                Shell(queueInner)),

            ("NAMP_ACTION_REQUIRED", "NAMP Action Required", NotificationType.WorkflowAssigned,
                "NAMP {{ApplicationNumber}} — {{StageName}} awaiting your action",
                "Dear {{RecipientName}},\n\nA NAMP application has reached the {{StageName}} stage and is awaiting your action.\n\n" +
                "Application: {{ApplicationNumber}}\nApplicant: {{ApplicantName}}\n\n" +
                "Please action it within {{Sla}}.\n\nOpen it here: {{ActionUrl}}\n\nRegards,\nBank of Agriculture CRMS",
                Shell(actionInner)),

            ("NAMP_COMMITTEE_VOTE", "NAMP Committee Vote Required", NotificationType.CommitteeVoteRequired,
                "NAMP {{ApplicationNumber}} — your committee vote is required",
                "Dear {{RecipientName}},\n\nYou are a member of the {{CommitteeType}} reviewing a NAMP application. Your vote is required.\n\n" +
                "Application: {{ApplicationNumber}}\nApplicant: {{ApplicantName}}\nVoting deadline: {{Deadline}}\n\n" +
                "Review and vote here: {{ActionUrl}}\n\nRegards,\nBank of Agriculture CRMS",
                Shell(voteInner)),

            ("NAMP_DECLINED", "NAMP Application Declined", NotificationType.ApplicationRejected,
                "NAMP {{ApplicationNumber}} — declined at {{StageName}}",
                "Dear {{RecipientName}},\n\nThe NAMP application below has been declined at the {{StageName}} stage.\n\n" +
                "Application: {{ApplicationNumber}}\nApplicant: {{ApplicantName}}\n\nReason: {{Reason}}\n\n" +
                "Regards,\nBank of Agriculture CRMS",
                Shell(declinedInner)),
        };

        var changes = 0;
        foreach (var d in defs)
        {
            var existing = await context.NotificationTemplates
                .FirstOrDefaultAsync(t => t.Code == d.Code && t.Channel == NotificationChannel.Email);

            if (existing is null)
            {
                var result = Domain.Aggregates.Notification.NotificationTemplate.Create(
                    d.Code, d.Name, $"Template for {d.Name}", d.Type, NotificationChannel.Email,
                    d.Body, actorId, subject: d.Subject, bodyHtmlTemplate: d.Html);
                if (result.IsSuccess)
                {
                    await context.NotificationTemplates.AddAsync(result.Value);
                    changes++;
                }
            }
            else if (existing.Subject != d.Subject || existing.BodyTemplate != d.Body || existing.BodyHtmlTemplate != d.Html)
            {
                existing.Update(d.Name, $"Template for {d.Name}", d.Body, actorId, subject: d.Subject, bodyHtmlTemplate: d.Html);
                context.NotificationTemplates.Update(existing);
                changes++;
            }
        }

        if (changes > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation("Seeded/updated {Count} NAMP workflow email template(s)", changes);
        }
    }

    /// <summary>
    /// Staff emails for corporate and RH-SHF handoffs, the counterparts of the NAMP set above:
    ///   CORPORATE_ACTION_REQUIRED / RHSHF_ACTION_REQUIRED — "your stage is ready" to the next role;
    ///   CORPORATE_CASE_UPDATE / RHSHF_CASE_UPDATE — returned, declined or disbursed, to the officers who followed it.
    /// Every one of them is mirrored on the intranet's bell for the same person.
    /// </summary>
    private static async Task SeedStaffHandoffEmailTemplatesAsync(CRMSDbContext context, ILogger logger)
    {
        var actorId = (await context.Users.FirstOrDefaultAsync(u => u.Email == "admin@crms.ng"))?.Id
            ?? Guid.Empty;

        var corpActionInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">A corporate loan application has reached the <strong>{{StageName}}</strong> stage and is awaiting your action.</p>" +
            CredBox("Application", "{{ApplicationNumber}}", "Customer", "{{CustomerName}}") +
            "<p style=\"margin:16px 0 0;\">Requested amount: <strong>{{Amount}}</strong>. Please action it within <strong>{{Sla}}</strong>.</p>" +
            Button("Open application", "{{ActionUrl}}") +
            "<p style=\"margin:8px 0 0;color:#6b7280;font-size:12px;\">If the button doesn't work, sign in to the CRMS and open the application from your queue.</p>";

        var corpUpdateInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">The corporate loan application below has been <strong>{{Outcome}}</strong> at the {{StageName}} stage.</p>" +
            CredBox("Application", "{{ApplicationNumber}}", "Customer", "{{CustomerName}}") +
            "<p style=\"margin:16px 0 8px;\"><strong>Note</strong></p>" +
            "<p style=\"margin:0 0 16px;padding:12px 16px;background:#f3f4f6;border:1px solid #e5e7eb;border-radius:8px;color:#374151;\">{{Reason}}</p>" +
            Button("Open application", "{{ActionUrl}}");

        var rhshfActionInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">An RH-SHF case has reached the <strong>{{StageName}}</strong> stage and is awaiting your action.</p>" +
            CredBox("Reference", "{{Reference}}", "FAC", "{{CompanyName}}") +
            "<p style=\"margin:16px 0 0;\">Total EOP value: <strong>{{Amount}}</strong>.</p>" +
            Button("Open case", "{{ActionUrl}}") +
            "<p style=\"margin:8px 0 0;color:#6b7280;font-size:12px;\">If the button doesn't work, sign in to the CRMS and open the case from the RH-SHF queue.</p>";

        var rhshfUpdateInner =
            "<p style=\"margin:0 0 16px;\">Dear {{RecipientName}},</p>" +
            "<p style=\"margin:0 0 16px;\">The RH-SHF case below has been <strong>{{Outcome}}</strong>.</p>" +
            CredBox("Reference", "{{Reference}}", "FAC", "{{CompanyName}}") +
            "<p style=\"margin:16px 0 8px;\"><strong>Note</strong></p>" +
            "<p style=\"margin:0 0 16px;padding:12px 16px;background:#f3f4f6;border:1px solid #e5e7eb;border-radius:8px;color:#374151;\">{{Reason}}</p>" +
            Button("Open case", "{{ActionUrl}}");

        var defs = new (string Code, string Name, NotificationType Type, string Subject, string Body, string Html)[]
        {
            ("CORPORATE_ACTION_REQUIRED", "Corporate Loan Action Required", NotificationType.WorkflowAssigned,
                "{{ApplicationNumber}} — {{StageName}} awaiting your action",
                "Dear {{RecipientName}},\n\nA corporate loan application has reached the {{StageName}} stage and is awaiting your action.\n\n" +
                "Application: {{ApplicationNumber}}\nCustomer: {{CustomerName}}\nRequested amount: {{Amount}}\n\n" +
                "Please action it within {{Sla}}.\n\nOpen it here: {{ActionUrl}}\n\nRegards,\nBank of Agriculture CRMS",
                Shell(corpActionInner)),

            ("CORPORATE_CASE_UPDATE", "Corporate Loan Case Update", NotificationType.ApplicationReturned,
                "{{ApplicationNumber}} — {{Outcome}}",
                "Dear {{RecipientName}},\n\nThe corporate loan application below has been {{Outcome}} at the {{StageName}} stage.\n\n" +
                "Application: {{ApplicationNumber}}\nCustomer: {{CustomerName}}\n\nNote: {{Reason}}\n\n" +
                "Open it here: {{ActionUrl}}\n\nRegards,\nBank of Agriculture CRMS",
                Shell(corpUpdateInner)),

            ("RHSHF_ACTION_REQUIRED", "RH-SHF Action Required", NotificationType.WorkflowAssigned,
                "RH-SHF {{Reference}} — {{StageName}} awaiting your action",
                "Dear {{RecipientName}},\n\nAn RH-SHF case has reached the {{StageName}} stage and is awaiting your action.\n\n" +
                "Reference: {{Reference}}\nFAC: {{CompanyName}}\nTotal EOP value: {{Amount}}\n\n" +
                "Open it here: {{ActionUrl}}\n\nRegards,\nBank of Agriculture CRMS",
                Shell(rhshfActionInner)),

            ("RHSHF_CASE_UPDATE", "RH-SHF Case Update", NotificationType.ApplicationReturned,
                "RH-SHF {{Reference}} — {{Outcome}}",
                "Dear {{RecipientName}},\n\nThe RH-SHF case below has been {{Outcome}}.\n\n" +
                "Reference: {{Reference}}\nFAC: {{CompanyName}}\n\nNote: {{Reason}}\n\n" +
                "Open it here: {{ActionUrl}}\n\nRegards,\nBank of Agriculture CRMS",
                Shell(rhshfUpdateInner)),
        };

        var changes = 0;
        foreach (var d in defs)
        {
            var existing = await context.NotificationTemplates
                .FirstOrDefaultAsync(t => t.Code == d.Code && t.Channel == NotificationChannel.Email);

            if (existing is null)
            {
                var result = Domain.Aggregates.Notification.NotificationTemplate.Create(
                    d.Code, d.Name, $"Template for {d.Name}", d.Type, NotificationChannel.Email,
                    d.Body, actorId, subject: d.Subject, bodyHtmlTemplate: d.Html);
                if (result.IsSuccess)
                {
                    await context.NotificationTemplates.AddAsync(result.Value);
                    changes++;
                }
            }
            else if (existing.Subject != d.Subject || existing.BodyTemplate != d.Body || existing.BodyHtmlTemplate != d.Html)
            {
                existing.Update(d.Name, $"Template for {d.Name}", d.Body, actorId, subject: d.Subject, bodyHtmlTemplate: d.Html);
                context.NotificationTemplates.Update(existing);
                changes++;
            }
        }

        if (changes > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation("Seeded/updated {Count} staff handoff email template(s)", changes);
        }
    }

    /// <summary>
    /// Emails to the FAC on an RH-SHF case (CRMSQA#2). CRMS sends them because the credit decisions
    /// are taken here. Deliberately no CRMS link: CRMS's FAC pages need a one-time token the portal
    /// mints on "Continue on CRMS", so the email sends the FAC to the portal ({{PortalInstruction}}).
    /// No credit findings, only what the FAC needs to act: reference, version, amount, deadline.
    /// Add-missing and kept in step like the NAMP templates, so a wording change ships with a deploy.
    /// </summary>
    private static async Task SeedRhshfFacEmailTemplatesAsync(CRMSDbContext context, ILogger logger)
    {
        var actorId = (await context.Users.FirstOrDefaultAsync(u => u.Email == "admin@crms.ng"))?.Id
            ?? Guid.Empty;

        // Free text (the FAC name, the officer's reason) goes into the HTML through its *Html variable,
        // escaped by the sender: the template engine substitutes values verbatim.
        const string greeting = "<p style=\"margin:0 0 16px;\">Dear {{RecipientNameHtml}},</p>";
        const string signOff = "<p style=\"margin:16px 0 0;color:#6b7280;font-size:13px;\">{{PortalInstruction}}</p>";
        const string notSupply = "<p style=\"margin:8px 0 0;color:#6b7280;font-size:12px;\">This email is not an authorisation for any supplier to deliver inputs. Deliveries go ahead only against the Bank's release for each supplier.</p>";

        var offerReadyInner = greeting +
            "<p style=\"margin:0 0 16px;\">An offer for your RH-SHF credit facility is ready for you to review and accept.</p>" +
            CredBox("Facility reference", "{{Reference}}", "Offer", "Version {{OfferVersion}}, {{ApprovedAmount}}") +
            "<p style=\"margin:16px 0 0;\">{{ReplacesNote}}Please accept it by <strong>{{Deadline}}</strong>. After that date the offer lapses.</p>" +
            signOff + notSupply;

        var correctionInner = greeting +
            "<p style=\"margin:0 0 16px;\">The Bank has returned your RH-SHF credit profile for correction before the assessment can continue.</p>" +
            CredBox("Facility reference", "{{Reference}}", "Section to correct", "{{Stage}}") +
            "<p style=\"margin:16px 0 8px;\"><strong>What needs correcting</strong></p>" +
            "<p style=\"margin:0 0 16px;padding:12px 16px;background:#fff8e6;border:1px solid #f5e0a8;border-radius:8px;\">{{ReasonHtml}}</p>" +
            signOff;

        var acceptedInner = greeting +
            "<p style=\"margin:0 0 16px;\">Thank you. The Bank has recorded your acceptance of the offer below.</p>" +
            CredBox("Facility reference", "{{Reference}}", "Offer accepted", "Version {{OfferVersion}}, {{ApprovedAmount}}") +
            "<p style=\"margin:16px 0 0;\">The Bank will now complete its checks before disbursement. You do not need to do anything further unless the Bank contacts you.</p>" +
            notSupply;

        var outcomeInner = greeting +
            "<p style=\"margin:0 0 16px;\">{{OutcomeText}}</p>" +
            CredBox("Facility reference", "{{Reference}}", "Outcome", "{{Outcome}}") +
            "{{ReasonBlock}}" + signOff;

        var reminderInner = greeting +
            "<p style=\"margin:0 0 16px;\">The offer for your RH-SHF credit facility has not yet been accepted.</p>" +
            CredBox("Facility reference", "{{Reference}}", "Offer", "Version {{OfferVersion}}, {{ApprovedAmount}}") +
            "<p style=\"margin:16px 0 0;\">It lapses on <strong>{{Deadline}}</strong>. Please review and accept it before then if you wish to go ahead.</p>" +
            signOff;

        // To staff, not the FAC: the portal amended a case's EOPs (CRMSQA#3).
        var amendedInner = greeting +
            "<p style=\"margin:0 0 16px;\">The Farmers Portal has amended the EOPs of an RH-SHF case. {{StageText}}</p>" +
            CredBox("Case", "{{Reference}}", "FAC", "{{CompanyNameHtml}}") +
            "<p style=\"margin:16px 0 8px;\"><strong>What changed</strong></p>" +
            "<p style=\"margin:0 0 16px;padding:12px 16px;background:#fff8e6;border:1px solid #f5e0a8;border-radius:8px;\">{{ChangesHtml}}</p>" +
            "<p style=\"margin:0;\"><a href=\"{{ActionUrl}}\">Open the case in the CRMS</a></p>";

        var defs = new (string Code, string Name, NotificationType Type, string Subject, string Body, string Html)[]
        {
            ("RHSHF_EOP_AMENDED", "RH-SHF EOP Amended (Staff)", NotificationType.WorkflowAssigned,
                "EOP amended by the portal: {{Reference}}",
                "Dear {{RecipientName}},\n\nThe Farmers Portal has amended the EOPs of an RH-SHF case. {{StageText}}\n\n" +
                "Case: {{Reference}}\nFAC: {{CompanyName}}\n\nWhat changed:\n{{Changes}}\n\n" +
                "Open the case: {{ActionUrl}}\n\nRegards,\nCRMS",
                Shell(amendedInner)),

            ("RHSHF_OFFER_READY", "RH-SHF Offer Ready (FAC)", NotificationType.Custom,
                "Your RH-SHF offer is ready: {{Reference}}, version {{OfferVersion}}",
                "Dear {{RecipientName}},\n\nAn offer for your RH-SHF credit facility is ready for you to review and accept.\n\n" +
                "Facility reference: {{Reference}}\nOffer: version {{OfferVersion}}, {{ApprovedAmount}}\n\n" +
                "{{ReplacesNote}}Please accept it by {{Deadline}}. After that date the offer lapses.\n\n{{PortalInstruction}}\n\n" +
                "This email is not an authorisation for any supplier to deliver inputs.\n\nRegards,\nBank of Agriculture",
                Shell(offerReadyInner)),

            ("RHSHF_CORRECTION_REQUIRED", "RH-SHF Returned for Correction (FAC)", NotificationType.ApplicationReturned,
                "Action required: correction to your RH-SHF credit profile {{Reference}}",
                "Dear {{RecipientName}},\n\nThe Bank has returned your RH-SHF credit profile for correction before the assessment can continue.\n\n" +
                "Facility reference: {{Reference}}\nSection to correct: {{Stage}}\n\nWhat needs correcting:\n{{Reason}}\n\n" +
                "{{PortalInstruction}}\n\nRegards,\nBank of Agriculture",
                Shell(correctionInner)),

            ("RHSHF_OFFER_ACCEPTED", "RH-SHF Offer Accepted (FAC)", NotificationType.Custom,
                "Offer accepted: {{Reference}}, version {{OfferVersion}}",
                "Dear {{RecipientName}},\n\nThank you. The Bank has recorded your acceptance of the offer below.\n\n" +
                "Facility reference: {{Reference}}\nOffer accepted: version {{OfferVersion}}, {{ApprovedAmount}}\n\n" +
                "The Bank will now complete its checks before disbursement.\n\n" +
                "This email is not an authorisation for any supplier to deliver inputs.\n\nRegards,\nBank of Agriculture",
                Shell(acceptedInner)),

            ("RHSHF_OUTCOME", "RH-SHF Final Outcome (FAC)", NotificationType.Custom,
                "Your RH-SHF credit facility {{Reference}}: {{Outcome}}",
                "Dear {{RecipientName}},\n\n{{OutcomeText}}\n\nFacility reference: {{Reference}}\nOutcome: {{Outcome}}\n\n{{ReasonText}}" +
                "{{PortalInstruction}}\n\nRegards,\nBank of Agriculture",
                Shell(outcomeInner)),

            ("RHSHF_OFFER_REMINDER", "RH-SHF Offer Expiry Reminder (FAC)", NotificationType.Reminder,
                "Reminder: your RH-SHF offer {{Reference}} lapses on {{Deadline}}",
                "Dear {{RecipientName}},\n\nThe offer for your RH-SHF credit facility has not yet been accepted.\n\n" +
                "Facility reference: {{Reference}}\nOffer: version {{OfferVersion}}, {{ApprovedAmount}}\n\n" +
                "It lapses on {{Deadline}}. Please review and accept it before then if you wish to go ahead.\n\n" +
                "{{PortalInstruction}}\n\nRegards,\nBank of Agriculture",
                Shell(reminderInner)),
        };

        var changes = 0;
        foreach (var d in defs)
        {
            var existing = await context.NotificationTemplates
                .FirstOrDefaultAsync(t => t.Code == d.Code && t.Channel == NotificationChannel.Email);

            if (existing is null)
            {
                var result = Domain.Aggregates.Notification.NotificationTemplate.Create(
                    d.Code, d.Name, $"Template for {d.Name}", d.Type, NotificationChannel.Email,
                    d.Body, actorId, subject: d.Subject, bodyHtmlTemplate: d.Html);
                if (result.IsSuccess)
                {
                    await context.NotificationTemplates.AddAsync(result.Value);
                    changes++;
                }
            }
            else if (existing.Subject != d.Subject || existing.BodyTemplate != d.Body || existing.BodyHtmlTemplate != d.Html)
            {
                existing.Update(d.Name, $"Template for {d.Name}", d.Body, actorId, subject: d.Subject, bodyHtmlTemplate: d.Html);
                context.NotificationTemplates.Update(existing);
                changes++;
            }
        }

        if (changes > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation("Seeded/updated {Count} RH-SHF FAC email template(s)", changes);
        }
    }

    // ── Branded email building blocks (Bank of Agriculture green theme) ──────

    private const string LogoUrl = "https://tpclientassets.s3.eu-central-1.amazonaws.com/bankofagriculture/logo.png";

    private static string Shell(string inner) =>
        "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head>" +
        "<body style=\"margin:0;padding:0;background:#f4f6f4;\">" +
        "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#f4f6f4;padding:24px 0;font-family:Arial,Helvetica,sans-serif;\"><tr><td align=\"center\">" +
        "<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" style=\"max-width:600px;width:100%;background:#ffffff;border-radius:10px;overflow:hidden;box-shadow:0 2px 6px rgba(0,0,0,0.08);\">" +
        // Header
        "<tr><td style=\"background:#14532d;padding:22px 32px;\">" +
        "<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\"><tr>" +
        "<td style=\"vertical-align:middle;\"><div style=\"background:#ffffff;border-radius:8px;padding:6px 8px;display:inline-block;\">" +
        "<img src=\"" + LogoUrl + "\" alt=\"Bank of Agriculture\" height=\"40\" style=\"display:block;height:40px;width:auto;border:0;\"/></div></td>" +
        "<td style=\"vertical-align:middle;padding-left:14px;\">" +
        "<div style=\"color:#ffffff;font-size:17px;font-weight:bold;letter-spacing:0.5px;\">BANK OF AGRICULTURE</div>" +
        "<div style=\"color:#a7d3b5;font-size:11px;letter-spacing:0.5px;\">Credit Risk Management System</div>" +
        "</td></tr></table></td></tr>" +
        // Body
        "<tr><td style=\"padding:32px;color:#1f2937;font-size:14px;line-height:1.6;\">" + inner + "</td></tr>" +
        // Footer
        "<tr><td style=\"background:#f0f4f1;padding:18px 32px;color:#8a948c;font-size:11px;line-height:1.5;border-top:1px solid #e3e9e4;\">" +
        "This is an automated message from the Bank of Agriculture CRMS — please do not reply. " +
        "If you did not expect this email, contact your administrator.</td></tr>" +
        "</table></td></tr></table></body></html>";

    private static string Button(string text, string url) =>
        "<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:24px 0;\"><tr>" +
        "<td style=\"background:#1f7a3d;border-radius:6px;\">" +
        "<a href=\"" + url + "\" style=\"display:inline-block;padding:13px 30px;color:#ffffff;font-size:14px;font-weight:bold;text-decoration:none;font-family:Arial,Helvetica,sans-serif;\">" + text + "</a>" +
        "</td></tr></table>";

    private static string CredBox(string label1, string value1, string label2, string value2) =>
        "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#f0f4f1;border:1px solid #e3e9e4;border-radius:8px;margin:8px 0;\"><tr>" +
        "<td style=\"padding:16px 20px;font-size:14px;color:#1f2937;line-height:1.8;\">" +
        "<span style=\"color:#6b7280;font-size:12px;text-transform:uppercase;letter-spacing:0.04em;\">" + label1 + "</span><br/><strong>" + value1 + "</strong><br/>" +
        "<span style=\"color:#6b7280;font-size:12px;text-transform:uppercase;letter-spacing:0.04em;\">" + label2 + "</span><br/><strong>" + value2 + "</strong>" +
        "</td></tr></table>";

    private static async Task SeedLoanProductsAsync(CRMSDbContext context, ILogger logger)
    {
        if (await context.LoanProducts.AnyAsync())
        {
            logger.LogInformation("Loan products already seeded, skipping");
            return;
        }

        logger.LogInformation("Seeding loan products...");

        // Corporate Loan Products
        var termLoan = LoanProduct.Create(
            "CORP-TERM-001",
            "Corporate Term Loan",
            "Standard corporate term loan for business expansion and capital expenditure",
            LoanProductType.Corporate,
            Money.Create(50_000_000m, "NGN"),
            Money.Create(5_000_000_000m, "NGN"),
            12, 84);

        var workingCapital = LoanProduct.Create(
            "CORP-WC-001",
            "Working Capital Finance",
            "Short-term facility for operational working capital needs",
            LoanProductType.Corporate,
            Money.Create(10_000_000m, "NGN"),
            Money.Create(500_000_000m, "NGN"),
            3, 12);

        var overdraft = LoanProduct.Create(
            "CORP-OD-001",
            "Corporate Overdraft",
            "Revolving overdraft facility for cash flow management",
            LoanProductType.Corporate,
            Money.Create(5_000_000m, "NGN"),
            Money.Create(200_000_000m, "NGN"),
            1, 12);

        var assetFinance = LoanProduct.Create(
            "CORP-AF-001",
            "Asset Finance",
            "Financing for acquisition of machinery, equipment, and vehicles",
            LoanProductType.Corporate,
            Money.Create(20_000_000m, "NGN"),
            Money.Create(1_000_000_000m, "NGN"),
            24, 60);

        var projectFinance = LoanProduct.Create(
            "CORP-PF-001",
            "Project Finance",
            "Long-term financing for large-scale infrastructure and development projects",
            LoanProductType.Corporate,
            Money.Create(500_000_000m, "NGN"),
            Money.Create(50_000_000_000m, "NGN"),
            36, 120);

        // Retail Loan Products (for Phase 2)
        var personalLoan = LoanProduct.Create(
            "RET-PL-001",
            "Personal Loan",
            "Unsecured personal loan for salaried employees",
            LoanProductType.Retail,
            Money.Create(100_000m, "NGN"),
            Money.Create(10_000_000m, "NGN"),
            3, 48);

        var salaryAdvance = LoanProduct.Create(
            "RET-SA-001",
            "Salary Advance",
            "Short-term advance against confirmed salary",
            LoanProductType.Retail,
            Money.Create(50_000m, "NGN"),
            Money.Create(2_000_000m, "NGN"),
            1, 3);

        var products = new[] { termLoan, workingCapital, overdraft, assetFinance, projectFinance, personalLoan, salaryAdvance };
        var seededCount = 0;

        foreach (var productResult in products)
        {
            if (productResult.IsSuccess)
            {
                // Add a default pricing tier
                productResult.Value.AddPricingTier(
                    "Standard",
                    16.5m, // Interest rate
                    InterestRateType.Reducing,
                    1.0m, // Processing fee %
                    null,
                    null, null);
                    
                await context.LoanProducts.AddAsync(productResult.Value);
                seededCount++;
            }
        }

        await context.SaveChangesAsync();
        logger.LogInformation("Loan products seeded successfully ({Count} products)", seededCount);
    }

    private static async Task SeedBootstrapAdminAsync(CRMSDbContext context, ILogger logger, IPasswordHasher passwordHasher)
    {
        const string adminEmail = "admin@crms.ng";
        const string adminUsername = "sysadmin";

        if (await context.Users.AnyAsync(u => u.Email == adminEmail))
        {
            logger.LogInformation("Bootstrap admin already exists, skipping");
            return;
        }

        // Look up by type, not code — the code varies per institution (e.g. "BOA-HQ-2")
        var ho = await context.Locations.FirstOrDefaultAsync(l => l.Type == LocationType.HeadOffice);
        var sysAdminRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == Roles.SystemAdmin);

        if (sysAdminRole is null)
        {
            logger.LogError("Cannot seed bootstrap admin — SystemAdmin role not found. Ensure roles are seeded first.");
            return;
        }

        if (ho is null)
        {
            logger.LogWarning("Bootstrap admin: no HeadOffice location found — location seeding may have failed. Admin will be created without a location once locations are seeded.");
            return;
        }

        var userResult = ApplicationUser.Create(
            adminEmail, adminUsername, "System", "Administrator",
            UserType.Staff, string.Empty, ho.Id);

        if (userResult.IsFailure)
        {
            logger.LogError("Failed to create bootstrap admin: {Error}", userResult.Error);
            return;
        }

        userResult.Value.SetPasswordHash(passwordHasher.HashPassword("Admin@CRMS2026!"));
        userResult.Value.AddRole(sysAdminRole);
        await context.Users.AddAsync(userResult.Value);
        await context.SaveChangesAsync();

        logger.LogInformation("Bootstrap admin seeded: {Email} — change password immediately after first login", adminEmail);
    }

    private static async Task SeedTestUsersAsync(CRMSDbContext context, ILogger logger, IPasswordHasher passwordHasher)
    {
        if (await context.Users.AnyAsync(u => u.Email != "admin@crms.ng"))
        {
            logger.LogInformation("Test users already seeded, skipping");
            return;
        }

        logger.LogInformation("Seeding test users...");

        // Get locations for assignment — pick by type rather than hardcoded codes
        // so the test seeder works regardless of which institution's offices are loaded
        var branches = await context.Locations
            .Where(l => l.Type == LocationType.Branch && l.IsActive)
            .OrderBy(l => l.SortOrder)
            .ToListAsync();
        var lagosMain = branches.FirstOrDefault();
        var abujaMain = branches.Skip(1).FirstOrDefault() ?? lagosMain;
        var ho = await context.Locations.FirstOrDefaultAsync(l => l.Type == LocationType.HeadOffice);

        // Get roles
        var loanOfficerRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == Roles.LoanOfficer);
        var branchApproverRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == Roles.BranchApprover);
        var creditOfficerRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == Roles.CreditOfficer);
        var hoReviewerRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == Roles.HOReviewer);
        var sysAdminRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == Roles.SystemAdmin);

        var seededCount = 0;
        var defaultPassword = passwordHasher.HashPassword("Test@123");

        // Test Loan Officer (Lagos Main Branch)
        if (lagosMain != null && loanOfficerRole != null)
        {
            var userResult = ApplicationUser.Create(
                "loanofficer@crms.test", "loanofficer", "Test", "LoanOfficer",
                UserType.Staff, "08011111111", lagosMain.Id);
            if (userResult.IsSuccess)
            {
                userResult.Value.SetPasswordHash(defaultPassword);
                userResult.Value.AddRole(loanOfficerRole);
                await context.Users.AddAsync(userResult.Value);
                seededCount++;
            }
        }

        // Test Branch Approver (Lagos Main Branch)
        if (lagosMain != null && branchApproverRole != null)
        {
            var userResult = ApplicationUser.Create(
                "branchapprover@crms.test", "branchapprover", "Test", "BranchApprover",
                UserType.Staff, "08022222222", lagosMain.Id);
            if (userResult.IsSuccess)
            {
                userResult.Value.SetPasswordHash(defaultPassword);
                userResult.Value.AddRole(branchApproverRole);
                await context.Users.AddAsync(userResult.Value);
                seededCount++;
            }
        }

        // Test Loan Officer (Abuja Main Branch - different location)
        if (abujaMain != null && loanOfficerRole != null)
        {
            var userResult = ApplicationUser.Create(
                "loanofficer.abuja@crms.test", "loanofficer_abuja", "Test", "LoanOfficerAbuja",
                UserType.Staff, "08033333333", abujaMain.Id);
            if (userResult.IsSuccess)
            {
                userResult.Value.SetPasswordHash(defaultPassword);
                userResult.Value.AddRole(loanOfficerRole);
                await context.Users.AddAsync(userResult.Value);
                seededCount++;
            }
        }

        // Test Credit Officer (Head Office - global visibility)
        if (ho != null && creditOfficerRole != null)
        {
            var userResult = ApplicationUser.Create(
                "creditofficer@crms.test", "creditofficer", "Test", "CreditOfficer",
                UserType.Staff, "08044444444", ho.Id);
            if (userResult.IsSuccess)
            {
                userResult.Value.SetPasswordHash(defaultPassword);
                userResult.Value.AddRole(creditOfficerRole);
                await context.Users.AddAsync(userResult.Value);
                seededCount++;
            }
        }

        // Test HO Reviewer (Head Office - global visibility)
        if (ho != null && hoReviewerRole != null)
        {
            var userResult = ApplicationUser.Create(
                "horeviewer@crms.test", "horeviewer", "Test", "HOReviewer",
                UserType.Staff, "08055555555", ho.Id);
            if (userResult.IsSuccess)
            {
                userResult.Value.SetPasswordHash(defaultPassword);
                userResult.Value.AddRole(hoReviewerRole);
                await context.Users.AddAsync(userResult.Value);
                seededCount++;
            }
        }

        // Test System Admin (Head Office - full access)
        if (ho != null && sysAdminRole != null)
        {
            var userResult = ApplicationUser.Create(
                "admin@crms.test", "admin", "System", "Administrator",
                UserType.Staff, "08066666666", ho.Id);
            if (userResult.IsSuccess)
            {
                userResult.Value.SetPasswordHash(defaultPassword);
                userResult.Value.AddRole(sysAdminRole);
                await context.Users.AddAsync(userResult.Value);
                seededCount++;
            }
        }

        await context.SaveChangesAsync();
        logger.LogInformation("Test users seeded successfully ({Count} users). Default password: Test@123", seededCount);
    }

    private static async Task SeedStandingCommitteesAsync(CRMSDbContext context, ILogger logger)
    {
        if (await context.StandingCommittees.AnyAsync())
        {
            logger.LogInformation("Standing committees already seeded, skipping");
            return;
        }

        logger.LogInformation("Seeding standing committees...");

        var committees = new[]
        {
            (Name: "Branch Credit Committee", Type: CommitteeType.BranchCredit,
             ReqVotes: 3, MinApproval: 2, Deadline: 48, Min: 0m, Max: (decimal?)50_000_000m),

            (Name: "Regional Credit Committee", Type: CommitteeType.RegionalCredit,
             ReqVotes: 3, MinApproval: 2, Deadline: 72, Min: 50_000_000m, Max: (decimal?)200_000_000m),

            (Name: "Head Office Credit Committee", Type: CommitteeType.HeadOfficeCredit,
             ReqVotes: 5, MinApproval: 3, Deadline: 72, Min: 200_000_000m, Max: (decimal?)500_000_000m),

            (Name: "Management Credit Committee", Type: CommitteeType.ManagementCredit,
             ReqVotes: 5, MinApproval: 4, Deadline: 120, Min: 500_000_000m, Max: (decimal?)2_000_000_000m),

            (Name: "Board Credit Committee", Type: CommitteeType.BoardCredit,
             ReqVotes: 7, MinApproval: 5, Deadline: 168, Min: 2_000_000_000m, Max: (decimal?)null),
        };

        foreach (var c in committees)
        {
            var result = Domain.Aggregates.Committee.StandingCommittee.Create(
                c.Name, c.Type, c.ReqVotes, c.MinApproval, c.Deadline, c.Min, c.Max);
            if (result.IsSuccess)
                await context.StandingCommittees.AddAsync(result.Value);
            else
                logger.LogWarning("Failed to create standing committee {Name}: {Error}", c.Name, result.Error);
        }

        await context.SaveChangesAsync();
        logger.LogInformation("Standing committees seeded successfully (5 committees)");
    }
}
