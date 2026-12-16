using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Persistence;

/// <summary>Seeds RH-SHF workflow configuration — mirrors NampWorkflowSeeder's pattern (idempotent,
/// called from SeedData.SeedAsync at startup, not a dev-only endpoint — see the NAMP seeder's own
/// history of the "dev-only endpoint → empty prod" bug this avoids).</summary>
public static class RhshfWorkflowSeeder
{
    public static async Task SeedAsync(CRMSDbContext context, ILogger logger)
    {
        await SeedRoutingConfigAsync(context, logger);
        await SeedPreDeploymentChecklistAsync(context, logger);
        await BackfillPreDeploymentKindsAsync(context, logger);
        await BackfillRepaymentAccountWordingAsync(context, logger);
        await SeedAppraisalThresholdsAsync(context, logger);
        await SeedDocumentRequirementsAsync(context, logger);
        await BackfillDocumentFormatRulesAsync(context, logger);
        await SeedProfilingFieldRequirementsAsync(context, logger);
        await BackfillGuarantorRelationshipsAsync(context, logger);
        await BackfillStoredFinancingAsync(context, logger);
        await BackfillFinancingEopsAsync(context, logger);
        await BackfillFinancingPortalDetailAsync(context, logger);
        await SeedReasonCodesAsync(context, logger);
        await BackfillCollateralCarryForwardAsync(context, logger);
        await BackfillSeasonAsync(context, logger);
    }

    /// <summary>
    /// Idempotent: reads the season of cases received before it was recorded from their session code
    /// ("2026-DRY-S5" is dry). Only cases still Unknown are read, and never one whose season someone
    /// set by hand; a code naming neither season is left Unknown for an officer to settle.
    /// </summary>
    private static async Task BackfillSeasonAsync(CRMSDbContext context, ILogger logger)
    {
        var profiles = await context.RhshfCreditProfiles
            .Where(p => p.Season == RhshfSeason.Unknown && !p.SeasonSetManually)
            .ToListAsync();

        var filled = 0;
        foreach (var profile in profiles)
        {
            if (profile.BackfillSeasonFromSession())
                filled++;
            else
                logger.LogWarning("RH-SHF {Reference}: session code \"{SessionCode}\" names neither the dry nor the wet season; "
                    + "the case's season needs setting by hand.", profile.Reference, profile.SessionCode);
        }

        if (filled > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation("RH-SHF: season read from the session code on {Count} case(s).", filled);
        }
    }

    /// <summary>
    /// Cases already back with the FAC when the carry-forward was added had their profiling form open
    /// with no security declared. Gives each one the collateral of the cycle it was returned from,
    /// documents included, unless the FAC has already declared something for the next cycle. Runs
    /// every startup and only fills what is missing.
    /// </summary>
    private static async Task BackfillCollateralCarryForwardAsync(CRMSDbContext context, ILogger logger)
    {
        var returned = await context.RhshfCreditProfiles
            .Where(p => p.Status == RhshfCaseStatus.ProfilingInProgress && p.CurrentCycleNumber > 0)
            .Select(p => new { p.Id, p.Reference, p.CurrentCycleNumber })
            .ToListAsync();

        var carried = 0;
        foreach (var profile in returned)
        {
            var next = profile.CurrentCycleNumber + 1;
            if (await context.RhshfCollaterals.AnyAsync(c => c.RhshfCreditProfileId == profile.Id && c.CycleNumber == next))
                continue;

            var held = await context.RhshfCollaterals.Include(c => c.Documents)
                .Where(c => c.RhshfCreditProfileId == profile.Id && c.CycleNumber == profile.CurrentCycleNumber)
                .ToListAsync();
            if (held.Count == 0)
                continue;

            await context.RhshfCollaterals.AddRangeAsync(held.Select(c => c.CopyToCycle(next)));
            carried++;
            logger.LogInformation("RH-SHF {Reference}: collateral carried into cycle {Cycle} for the FAC's resubmission.", profile.Reference, next);
        }

        if (carried > 0)
            await context.SaveChangesAsync();
    }

    /// <summary>
    /// The default reasons staff pick from when they return or decline a case (CRMSQA#1). STARTING
    /// VALUES: BOA changes them in Admin > RH-SHF Reason Codes. Add-missing, matched on the code, so a
    /// deploy adds a new default without touching an administrator's wording, order or switch-off.
    /// The decline reasons follow the product paper's eligibility list.
    /// </summary>
    public static readonly (string Code, RhshfReasonCodeType Type, string Label)[] DefaultReasonCodes =
    [
        ("DOCUMENT_MISSING", RhshfReasonCodeType.Correction, "A required document is missing"),
        ("DOCUMENT_UNREADABLE", RhshfReasonCodeType.Correction, "A document cannot be read or opened"),
        ("DOCUMENT_INVALID", RhshfReasonCodeType.Correction, "A document is the wrong one, expired or unrelated"),
        ("COMPANY_DETAILS_MISMATCH", RhshfReasonCodeType.Correction, "Company details differ from CAC or the bank's records"),
        ("DIRECTOR_DETAILS_INCOMPLETE", RhshfReasonCodeType.Correction, "Director details are incomplete or incorrect"),
        ("GUARANTOR_DETAILS_INCOMPLETE", RhshfReasonCodeType.Correction, "Guarantor details are incomplete or incorrect"),
        ("COLLATERAL_DETAILS_INCOMPLETE", RhshfReasonCodeType.Correction, "Collateral details are incomplete or incorrect"),
        ("FINANCIAL_INFORMATION_INCOMPLETE", RhshfReasonCodeType.Correction, "Financial information is incomplete or inconsistent"),
        ("EOP_INFORMATION_INCONSISTENT", RhshfReasonCodeType.Correction, "The farm plan or EOP information is inconsistent"),
        (RhshfReasonCode.Other, RhshfReasonCodeType.Correction, "Other: see the officer's note"),
        ("ELIGIBILITY_NOT_MET", RhshfReasonCodeType.Decline, "Does not meet the programme's eligibility criteria"),
        ("ADVERSE_CREDIT_HISTORY", RhshfReasonCodeType.Decline, "The credit bureau report is adverse"),
        ("NON_PERFORMING_OBLIGATIONS", RhshfReasonCodeType.Decline, "Has non-performing obligations with a financial institution"),
        ("KYC_VERIFICATION_FAILED", RhshfReasonCodeType.Decline, "Identity, CAC or account verification failed"),
        ("INSUFFICIENT_SECURITY", RhshfReasonCodeType.Decline, "The security offered is not acceptable"),
        ("INSUFFICIENT_CAPACITY", RhshfReasonCodeType.Decline, "Insufficient capacity to deliver and repay"),
        ("INCOMPLETE_APPLICATION", RhshfReasonCodeType.Decline, "The application was not completed"),
        ("POLICY_EXCLUSION", RhshfReasonCodeType.Decline, "Outside the Bank's lending policy"),
    ];

    private static async Task SeedReasonCodesAsync(CRMSDbContext context, ILogger logger)
    {
        var existing = await context.RhshfReasonCodes.Select(x => x.Code).ToListAsync();
        var added = 0;
        var order = 0;
        foreach (var (code, type, label) in DefaultReasonCodes)
        {
            order += 10;
            // OTHER is one code shared by both lists; it is created once, as a correction reason, and
            // staff can pick it for a decline too.
            if (existing.Contains(code))
                continue;
            var created = RhshfReasonCode.Create(code, type, label, code == RhshfReasonCode.Other ? 1000 : order);
            created.Value.SetAuditInfo("System Seeder", isNew: true);
            await context.RhshfReasonCodes.AddAsync(created.Value);
            existing.Add(code);
            added++;
        }

        if (added == 0)
            return;
        await context.SaveChangesAsync();
        logger.LogInformation("Seeded {Count} default RH-SHF reason code(s).", added);
    }

    /// <summary>
    /// One-time, idempotent: stores the portal's per-EOP summary on cases whose breakdown arrived
    /// before CRMS kept it (CRMSQA#2). Read from the submission exactly as the portal sent it, so
    /// nothing is reconstructed. A case that already has the summary is skipped, and one whose summary
    /// does not reconcile with its lines is left without it and logged — the letter then prints the
    /// lines without per-EOP subtotals rather than figures that disagree with them.
    /// </summary>
    private static async Task BackfillFinancingEopsAsync(CRMSDbContext context, ILogger logger)
    {
        var profiles = await context.RhshfCreditProfiles
            .Where(p => p.FinancingLines.Any() && !p.FinancingEops.Any())
            .Include(p => p.FinancingLines)
            .Include(p => p.FinancingCharges)
            .Include(p => p.FinancingEops)
            .AsSplitQuery()
            .ToListAsync();

        if (profiles.Count == 0)
            return;

        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var filled = 0;
        foreach (var profile in profiles)
        {
            List<RhshfFinancingEopInput>? eops;
            try
            {
                var payload = System.Text.Json.JsonSerializer.Deserialize<CRMS.Application.Rhshf.DTOs.SubmitConsolidatedEopRequest>(
                    profile.RawSubmissionPayload, json);
                eops = payload?.Financing is { } financing
                    ? CRMS.Application.Rhshf.Commands.SubmitConsolidatedEopHandler.MapEops(financing.Eops, financing)
                    : null;
            }
            catch (System.Text.Json.JsonException ex)
            {
                logger.LogWarning(ex, "RH-SHF {Reference}: stored submission could not be read for the per-EOP back-fill.", profile.Reference);
                continue;
            }

            if (eops is not { Count: > 0 })
                continue;

            var result = profile.BackfillFinancingEops(eops);
            if (result.IsSuccess)
                filled++;
            else
                logger.LogWarning("RH-SHF {Reference}: per-EOP summary not back-filled — {Reason}", profile.Reference, result.Error);
        }

        if (filled == 0)
            return;

        await context.SaveChangesAsync();
        logger.LogInformation("Back-filled the per-EOP financing summary on {Count} RH-SHF case(s).", filled);
    }

    /// <summary>
    /// Idempotent: gives a case the itemised breakdown its own submission carried but the CRMS never
    /// stored — two cases on TEST, received the day the portal started sending it, showed only the
    /// crop summary and had no itemised plan for their offer letter. Taken exactly as the portal sent
    /// it, through the same door as a breakdown the portal sends late: only while the case could take
    /// one (no breakdown held, offer not accepted, case open), only if it reconciles, and never when
    /// an EOP in it is already on another live case. Anything refused is logged and left as it is.
    /// </summary>
    private static async Task BackfillStoredFinancingAsync(CRMSDbContext context, ILogger logger)
    {
        var profiles = await context.RhshfCreditProfiles
            .Where(p => !p.FinancingLines.Any() && !p.FinancingCharges.Any()
                        && p.Status != RhshfCaseStatus.Approved && p.Status != RhshfCaseStatus.Declined
                        && p.Status != RhshfCaseStatus.Cancelled && p.Status != RhshfCaseStatus.Expired
                        && (p.RawSubmissionPayload.Contains("\"inputLines\"") || p.Amendments.Any()))
            .Include(p => p.FinancingLines)
            .Include(p => p.FinancingCharges)
            .Include(p => p.FinancingEops)
            .Include(p => p.Amendments)
            .AsSplitQuery()
            .ToListAsync();

        if (profiles.Count == 0)
            return;

        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var holders = new CRMS.Infrastructure.Persistence.Repositories.Rhshf.RhshfEopHolderLookup(context);
        var attached = 0;
        foreach (var profile in profiles)
        {
            if (!profile.CanTakeLateFinancing)
                continue;

            var raw = profile.Amendments.MaxBy(a => a.AmendedAt)?.RawPayload is { Length: > 0 } amended
                ? amended
                : profile.RawSubmissionPayload;
            CRMS.Application.Rhshf.DTOs.SubmitConsolidatedEopRequest? payload;
            try
            {
                payload = System.Text.Json.JsonSerializer.Deserialize<CRMS.Application.Rhshf.DTOs.SubmitConsolidatedEopRequest>(raw, json);
            }
            catch (System.Text.Json.JsonException ex)
            {
                logger.LogWarning(ex, "RH-SHF {Reference}: stored submission could not be read for the breakdown back-fill.", profile.Reference);
                continue;
            }

            if (payload?.Financing is not { InputLines.Count: > 0 } financing)
                continue;

            var eopIds = (financing.Eops ?? []).Select(e => e?.EopId)
                .Concat(financing.InputLines.Select(l => l?.EopId))
                .OfType<Guid>().Distinct().ToList();
            var elsewhere = (await holders.GetLiveHoldersAsync(eopIds))
                .Where(h => h.CaseReference != profile.Reference).ToList();
            if (elsewhere.Count > 0)
            {
                logger.LogWarning("RH-SHF {Reference}: stored breakdown not back-filled, its EOPs are on {Others}.",
                    profile.Reference, string.Join(", ", elsewhere.Select(h => h.CaseReference).Distinct()));
                continue;
            }

            var result = profile.AttachStoredFinancing(
                CRMS.Application.Rhshf.Commands.SubmitConsolidatedEopHandler.MapFinancing(financing, payload.FarmerCounts)!);
            if (result.IsSuccess)
            {
                attached++;
                logger.LogInformation("RH-SHF {Reference}: itemised breakdown taken from its stored submission.", profile.Reference);
            }
            else
                logger.LogWarning("RH-SHF {Reference}: stored breakdown not back-filled — {Reason}", profile.Reference, result.Error);
        }

        if (attached == 0)
            return;

        await context.SaveChangesAsync();
        logger.LogInformation("Back-filled the itemised breakdown on {Count} RH-SHF case(s) from their stored submissions.", attached);
    }

    /// <summary>
    /// Idempotent: gives cases whose breakdown arrived before these were stored the portal's farmer
    /// counts and each line's read-only detail (line id, provider status, catalogue and registration
    /// references). Read from the submission the case's current breakdown came in — the latest
    /// amendment's where there is one — exactly as the portal sent it. Only cases holding none of it
    /// are read, only empty fields are filled, and a line that cannot be paired with a sent line is
    /// left as it is.
    /// </summary>
    private static async Task BackfillFinancingPortalDetailAsync(CRMSDbContext context, ILogger logger)
    {
        var profiles = await context.RhshfCreditProfiles
            .Where(p => p.FinancingLines.Any()
                        && p.PortalFinancedFarmerCount == null && p.PortalFinancedFarmerCountBasis == null
                        && p.PortalDistinctFinancedFarmerCount == null
                        && !p.FinancingLines.Any(l => l.LineId != null || l.ProviderStatus != null
                            || l.SupplierCatalogueReference != null || l.ProviderRegistrationReference != null))
            .Include(p => p.FinancingLines)
            .Include(p => p.Amendments)
            .AsSplitQuery()
            .ToListAsync();

        if (profiles.Count == 0)
            return;

        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var filled = 0;
        foreach (var profile in profiles)
        {
            var raw = profile.Amendments.MaxBy(a => a.AmendedAt)?.RawPayload is { Length: > 0 } amended
                ? amended
                : profile.RawSubmissionPayload;
            RhshfFinancingInput? sent;
            try
            {
                var payload = System.Text.Json.JsonSerializer.Deserialize<CRMS.Application.Rhshf.DTOs.SubmitConsolidatedEopRequest>(raw, json);
                sent = payload?.Financing is null
                    ? null
                    : CRMS.Application.Rhshf.Commands.SubmitConsolidatedEopHandler.MapFinancing(payload.Financing, payload.FarmerCounts);
            }
            catch (System.Text.Json.JsonException ex)
            {
                logger.LogWarning(ex, "RH-SHF {Reference}: stored submission could not be read for the portal-detail back-fill.", profile.Reference);
                continue;
            }

            if (sent is not null && profile.BackfillPortalDetail(sent))
                filled++;
        }

        if (filled == 0)
            return;

        await context.SaveChangesAsync();
        logger.LogInformation("Back-filled the portal's farmer counts and line detail on {Count} RH-SHF case(s).", filled);
    }

    /// <summary>
    /// One-time, idempotent: gives a relationship category to guarantors recorded before the
    /// categories existed, when the field was free text.
    /// <para>
    /// Text that matches a category is mapped to it; anything else becomes Other and keeps the
    /// original wording as its specification, so nothing staff typed is discarded. Rows that already
    /// carry a category are untouched, and a guarantor with no relationship recorded at all is left
    /// null — inventing one would be a fabrication, and the next edit will ask for it.
    /// </para>
    /// </summary>
    private static async Task BackfillGuarantorRelationshipsAsync(CRMSDbContext context, ILogger logger)
    {
        var uncategorised = await context.RhshfGuarantors
            .Where(g => g.RelationshipCategory == null && g.RelationshipOther != null)
            .ToListAsync();

        if (uncategorised.Count == 0)
            return;

        foreach (var guarantor in uncategorised)
        {
            var (category, other) = RhshfGuarantor.ClassifyLegacyRelationship(guarantor.RelationshipOther);
            guarantor.BackfillRelationship(category, other);
        }

        await context.SaveChangesAsync();
        logger.LogInformation(
            "Backfilled relationship category on {Count} RH-SHF guarantor(s) recorded before the categories existed.",
            uncategorised.Count);
    }

    /// <summary>One-time, idempotent: sets the verification kind on default pre-deployment templates that
    /// were seeded before kinds existed (the migration defaulted every row to Manual). Only touches
    /// recognised default titles still marked Manual — a renamed or admin-created item is left alone.</summary>
    private static async Task BackfillPreDeploymentKindsAsync(CRMSDbContext context, ILogger logger)
    {
        var map = new Dictionary<string, RhshfPreDeploymentVerificationKind>(StringComparer.OrdinalIgnoreCase)
        {
            ["Disbursement Account Verified"] = RhshfPreDeploymentVerificationKind.AccountConfirmation,
            ["BOA Disbursement Account Verified"] = RhshfPreDeploymentVerificationKind.AccountConfirmation,
            [RepaymentAccountTitle] = RhshfPreDeploymentVerificationKind.AccountConfirmation,
            ["Collateral Perfected"] = RhshfPreDeploymentVerificationKind.CollateralReview,
            ["Collateral Reviewed & Documents on File"] = RhshfPreDeploymentVerificationKind.CollateralReview,
            ["Signed Offer Letter Countersigned"] = RhshfPreDeploymentVerificationKind.OfferDocuments,
            ["Signed Offer Letter & KFS Received"] = RhshfPreDeploymentVerificationKind.OfferDocuments,
        };

        var manualTemplates = await context.RhshfPreDeploymentChecklistTemplates
            .Where(t => t.Kind == RhshfPreDeploymentVerificationKind.Manual)
            .ToListAsync();

        var changed = 0;
        foreach (var t in manualTemplates)
        {
            if (!map.TryGetValue(t.Title, out var kind)) continue;
            t.Update(t.Title, t.Description, t.IsMandatory, t.SortOrder, kind);
            t.SetAuditInfo("System Seeder", isNew: false);
            changed++;
        }

        // Also align already-seeded items for cases still sitting at the gate (completed cases are history —
        // leave them). Items snapshot Title, so match on that; only touch ones still at Manual.
        var inFlight = await context.RhshfCreditProfiles
            .Include(p => p.PreDeploymentChecklist)
            .Where(p => p.InternalStage == RhshfInternalStage.PreDeploymentVerification)
            .ToListAsync();

        var itemsChanged = 0;
        foreach (var profile in inFlight)
            foreach (var item in profile.PreDeploymentChecklist.Where(i => i.Kind == RhshfPreDeploymentVerificationKind.Manual))
                if (map.TryGetValue(item.Title, out var kind))
                {
                    item.ApplyKind(kind);
                    itemsChanged++;
                }

        if (changed > 0 || itemsChanged > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation(
                "Backfilled verification kind on {Templates} RH-SHF templates and {Items} in-flight items.",
                changed, itemsChanged);
        }
    }

    // The account check shows the FAC's own BOA account, which is where repayments are collected
    // from. Its earlier wording called it the input supplier's or the disbursement account, but the
    // CRMS sends no destination when it disburses: the bank pays suppliers itself.
    internal const string RepaymentAccountTitle = "FAC Repayment Account Verified";
    internal const string RepaymentAccountDescription =
        "Confirm the FAC's BOA account pulled from core banking is active and in the FAC's name. " +
        "Loan repayments are collected from this account.";

    /// <summary>The account check's earlier default wordings. Only an exact match is replaced, so
    /// anything an administrator has reworded is left as it is.</summary>
    internal static readonly (string Title, string Description)[] OldAccountCheckWordings =
    [
        ("Disbursement Account Verified",
            "Confirm the input-supplier account number and name have been verified and match the offer."),
        ("BOA Disbursement Account Verified",
            "Review the BOA account details pulled from Core Banking and confirm the account name/number match the offer."),
    ];

    /// <summary>
    /// Idempotent: rewords the account check where it still carries an old default wording — the
    /// template, and the items of cases still at the pre-deployment gate. Completed cases are history
    /// and keep the wording they were checked against.
    /// </summary>
    internal static async Task BackfillRepaymentAccountWordingAsync(CRMSDbContext context, ILogger logger)
    {
        static bool IsOld(string title, string? description) =>
            OldAccountCheckWordings.Any(w => w.Title == title && w.Description == description);

        var templates = (await context.RhshfPreDeploymentChecklistTemplates.ToListAsync())
            .Where(t => IsOld(t.Title, t.Description))
            .ToList();
        foreach (var t in templates)
        {
            t.Update(RepaymentAccountTitle, RepaymentAccountDescription, t.IsMandatory, t.SortOrder, t.Kind);
            t.SetAuditInfo("System Seeder", isNew: false);
        }

        var inFlight = await context.RhshfCreditProfiles
            .Include(p => p.PreDeploymentChecklist)
            .Where(p => p.InternalStage == RhshfInternalStage.PreDeploymentVerification)
            .ToListAsync();
        var items = inFlight
            .SelectMany(p => p.PreDeploymentChecklist)
            .Where(i => IsOld(i.Title, i.Description))
            .ToList();
        foreach (var item in items)
            item.ApplyWording(RepaymentAccountTitle, RepaymentAccountDescription);

        if (templates.Count == 0 && items.Count == 0)
            return;

        await context.SaveChangesAsync();
        logger.LogInformation(
            "Reworded the RH-SHF account check on {Templates} template(s) and {Items} in-flight item(s).",
            templates.Count, items.Count);
    }

    // ── Required documents for FAC profiling ───────────────────────────────

    private static async Task SeedDocumentRequirementsAsync(CRMSDbContext context, ILogger logger)
    {
        // Add-missing-by-category rather than all-or-nothing. The original "skip if any row exists"
        // meant a newly defined requirement never reached an already-seeded environment, so adding a
        // document to the programme needed a manual admin step on every deployment. Existing rows are
        // never touched: titles, mandatory flags, sort order and active/inactive state are
        // admin-owned once seeded, and a category deliberately deactivated stays deactivated.
        var existingCategories = await context.RhshfDocumentRequirements
            .Select(r => r.Category)
            .ToListAsync();

        // Mapped to the programme's own eligibility criteria (RSHSF_Programme_Details.docx S/N 15).
        // Mandatory flags are a starting position — tune via Admin > RH-SHF Document Requirements.
        // BOA relaxed the CAM, the off-take agreement and the account statement (2026-11-24).
        var defaults = new[]
        {
            Requirement(RhshfDocumentCategory.CacCertificate, "CAC Certificate of Incorporation",
                "Proof of full incorporation with the Corporate Affairs Commission.", isMandatory: true, sortOrder: 10),
            Requirement(RhshfDocumentCategory.AuditedFinancials, "Audited Financial Statements",
                "Your audited accounts for the last three financial years, signed by your auditor.", isMandatory: true, sortOrder: 20),
            Requirement(RhshfDocumentCategory.CreditAppraisalMemorandum, "Credit Appraisal Memorandum (CAM)",
                "The CAM prepared for this facility, if one is available.", isMandatory: false, sortOrder: 25),
            Requirement(RhshfDocumentCategory.OffTakeAgreement, "Off-Take / Market Linkage Agreement",
                "A legally binding agreement covering the produce being financed, if one is in place.", isMandatory: false, sortOrder: 30),
            Requirement(RhshfDocumentCategory.FarmerRegister, "Farmers Register",
                "Register of the smallholders under this aggregator, with biometric capture evidence.", isMandatory: true, sortOrder: 40),
            Requirement(RhshfDocumentCategory.BankStatement, "BOA Account Statement",
                "Statements for the operational Bank of Agriculture account, if available.", isMandatory: false, sortOrder: 50),
            Requirement(RhshfDocumentCategory.WarehousingEvidence, "Warehousing & Transport Evidence",
                "Evidence of adequate, secure storage and haulage capacity.", isMandatory: false, sortOrder: 60),
            Requirement(RhshfDocumentCategory.BoardResolution, "Board Resolution",
                "Resolution authorising the facility and naming the signatories.", isMandatory: false, sortOrder: 70),
            Requirement(RhshfDocumentCategory.LandDocumentation, "Land Documentation",
                "Title, lease or documented usage rights over the hectares under cultivation.", isMandatory: false, sortOrder: 80),
            // Raised by BOA for Credit Risk (2026-11-25), "subject to confirmation of their mandatory
            // status": seeded mandatory, each one relaxable from the admin screen without a deploy.
            Requirement(RhshfDocumentCategory.CompanyProfile, "Company Profile",
                "The FAC's company profile: history, operations, ownership and track record.", isMandatory: true, sortOrder: 90),
            Requirement(RhshfDocumentCategory.BusinessPlan, "Comprehensive Business Plan",
                "The business plan for the season being financed, covering production, market and repayment.", isMandatory: true, sortOrder: 100),
            Requirement(RhshfDocumentCategory.DirectorCv, "Director's CV",
                "A current CV for each director.", isMandatory: true, sortOrder: 110),
            Requirement(RhshfDocumentCategory.DirectorMeansOfId, "Director's Means of Identification",
                "A clear copy of a valid ID for each director: national ID card, international passport, driver's licence, voter's card or NIN slip.", isMandatory: true, sortOrder: 120),
            Requirement(RhshfDocumentCategory.ManagementCv, "Management Staff CV",
                "A current CV for each member of management staff.", isMandatory: true, sortOrder: 130),
            Requirement(RhshfDocumentCategory.ChiefPromoterCv, "CV of the Chief Promoter",
                "Met by the CV uploaded for whoever is named Chief Promoter.", isMandatory: true, sortOrder: 140),
        };

        var missing = defaults.Where(r => !existingCategories.Contains(r.Category)).ToList();
        if (missing.Count == 0)
        {
            logger.LogInformation("RH-SHF document requirements already cover every default category.");
            return;
        }

        await context.RhshfDocumentRequirements.AddRangeAsync(missing);
        await context.SaveChangesAsync();
        logger.LogInformation(
            "Seeded {Count} RH-SHF document requirement(s): {Categories}.",
            missing.Count, string.Join(", ", missing.Select(r => r.Category)));
    }

    /// <summary>
    /// The non-document items BOA asked for, one row per key. Add-missing, like the documents: an
    /// administrator's mandatory/optional choice is never overwritten by a deploy.
    /// </summary>
    public static readonly (RhshfProfilingFieldKey Key, string Title, string Description, int SortOrder)[] DefaultFieldRequirements =
    [
        (RhshfProfilingFieldKey.DirectorNin, "Director's NIN", "Each director's National Identification Number.", 10),
        (RhshfProfilingFieldKey.DirectorPhone, "Director's telephone", "A telephone number for each director.", 20),
        (RhshfProfilingFieldKey.DirectorMeansOfId, "Director's means of identification",
            "ID type, number and expiry date for each director. An expired ID is not accepted.", 30),
        (RhshfProfilingFieldKey.ManagementStaffRequired, "Management staff listed",
            "At least one member of management staff.", 40),
        (RhshfProfilingFieldKey.ManagementPhone, "Management staff telephone",
            "A telephone number for each member of management staff.", 50),
        (RhshfProfilingFieldKey.ChiefPromoterDesignated, "Chief Promoter named",
            "One director or member of management named as Chief Promoter.", 60),
    ];

    private static async Task SeedProfilingFieldRequirementsAsync(CRMSDbContext context, ILogger logger)
    {
        var existing = await context.RhshfProfilingFieldRequirements.Select(r => r.Key).ToListAsync();
        var missing = DefaultFieldRequirements
            .Where(d => !existing.Contains(d.Key))
            .Select(d =>
            {
                var row = RhshfProfilingFieldRequirement.Create(d.Key, d.Title, d.Description, isMandatory: true, d.SortOrder).Value;
                row.SetAuditInfo("System Seeder", isNew: true);
                return row;
            })
            .ToList();

        if (missing.Count == 0)
            return;

        await context.RhshfProfilingFieldRequirements.AddRangeAsync(missing);
        await context.SaveChangesAsync();
        logger.LogInformation(
            "Seeded {Count} RH-SHF profiling field requirement(s): {Keys}.",
            missing.Count, string.Join(", ", missing.Select(r => r.Key)));
    }

    private static RhshfDocumentRequirement Requirement(
        RhshfDocumentCategory category, string title, string description, bool isMandatory, int sortOrder)
    {
        var (formats, mustMatchTemplate) = FormatRule(category);
        var result = RhshfDocumentRequirement.Create(
            category, title, description, isMandatory, sortOrder, formats, mustMatchTemplate);
        result.Value.SetAuditInfo("System Seeder", isNew: true);
        return result.Value;
    }

    /// <summary>
    /// What each slot accepts, as a starting position — tune via Admin &gt; RH-SHF Document Rules.
    /// <para>
    /// Chosen from what FACs actually send, not from an ideal: bank statements and farmer registers
    /// arrive as workbooks as often as PDFs, and land and warehousing evidence are routinely
    /// photographed, so restricting those to PDF would make the form fight the people filling it.
    /// The formal instruments — certificate, resolution, agreement, memorandum — are PDFs.
    /// </para>
    /// </summary>
    private static (RhshfDocumentFormat[] Formats, bool MustMatchFinancialTemplate) FormatRule(
        RhshfDocumentCategory category) => category switch
    {
        // The audited accounts themselves, as the auditor signed them (December 2026). The filled-in
        // Excel template it replaced was often mangled, and proved nothing about who prepared the figures.
        RhshfDocumentCategory.AuditedFinancials =>
            ([RhshfDocumentFormat.Pdf], false),

        RhshfDocumentCategory.BankStatement or RhshfDocumentCategory.FarmerRegister =>
            ([RhshfDocumentFormat.Pdf, RhshfDocumentFormat.Spreadsheet], false),

        RhshfDocumentCategory.LandDocumentation or RhshfDocumentCategory.WarehousingEvidence =>
            ([RhshfDocumentFormat.Pdf, RhshfDocumentFormat.Image], false),

        RhshfDocumentCategory.CacCertificate or RhshfDocumentCategory.BoardResolution
            or RhshfDocumentCategory.OffTakeAgreement or RhshfDocumentCategory.CreditAppraisalMemorandum
            or RhshfDocumentCategory.CompanyProfile or RhshfDocumentCategory.BusinessPlan
            or RhshfDocumentCategory.DirectorCv or RhshfDocumentCategory.ManagementCv =>
            ([RhshfDocumentFormat.Pdf], false),

        // IDs are as often photographed as scanned.
        RhshfDocumentCategory.DirectorMeansOfId =>
            ([RhshfDocumentFormat.Pdf, RhshfDocumentFormat.Image], false),

        // Including Other: a catch-all slot cannot say what belongs in it.
        _ => ([], false),
    };

    /// <summary>
    /// One-time, idempotent: gives a format rule to requirements seeded before the rules existed.
    /// <para>
    /// Only rows with no rule at all are touched, so a rule an admin has set — including one
    /// deliberately cleared to accept anything — is never overwritten by a deployment.
    /// </para>
    /// </summary>
    private static async Task BackfillDocumentFormatRulesAsync(CRMSDbContext context, ILogger logger)
    {
        var unruled = await context.RhshfDocumentRequirements
            .Where(r => r.AllowedFormats == null)
            .ToListAsync();

        var updated = 0;
        foreach (var requirement in unruled)
        {
            var (formats, mustMatchTemplate) = FormatRule(requirement.Category);
            if (formats.Length == 0)
                continue;   // nothing to say about this category; leave it unrestricted

            requirement.SetFormatRules(formats, mustMatchTemplate);
            updated++;
        }

        // Audited accounts moved from the Excel template to the auditor's PDF (December 2026). Only a
        // slot still on the old seeded rule — Excel only, must be the template — is moved; anything an
        // admin has set, including TEST's PDF rule set by hand on 2026-12-04, is left alone.
        var onOldTemplateRule = await context.RhshfDocumentRequirements
            .Where(r => r.Category == RhshfDocumentCategory.AuditedFinancials
                        && r.AllowedFormats == nameof(RhshfDocumentFormat.Spreadsheet)
                        && r.MustMatchFinancialTemplate)
            .ToListAsync();
        foreach (var requirement in onOldTemplateRule)
        {
            requirement.SetFormatRules([RhshfDocumentFormat.Pdf], mustMatchFinancialTemplate: false);
            updated++;
        }

        if (updated == 0)
            return;

        await context.SaveChangesAsync();
        logger.LogInformation("Backfilled accepted-format rules on {Count} RH-SHF document requirement(s).", updated);
    }

    // ── Appraisal viability thresholds ─────────────────────────────────────

    private static async Task SeedAppraisalThresholdsAsync(CRMSDbContext context, ILogger logger)
    {
        var existing = await context.RhshfAppraisalThresholds.ToListAsync();
        if (existing.Count > 0)
        {
            // Rows seeded before the bank's calculator was adopted (2026-11-30) lack its limits. Fill
            // only what is empty, so an administrator's figure is never overwritten by a deploy.
            var backfilled = existing.Count(t => t.BackfillBankModelDefaults());
            if (backfilled > 0)
            {
                await context.SaveChangesAsync();
                logger.LogInformation("Back-filled the bank appraisal limits on {Count} RH-SHF threshold row(s).", backfilled);
            }
            else
            {
                logger.LogInformation("RH-SHF appraisal thresholds already seeded, skipping.");
            }
            return;
        }

        logger.LogInformation("Seeding default RH-SHF appraisal thresholds...");

        // STARTING VALUES, not a credit policy decision — the bank tunes these via
        // Admin > RH-SHF Appraisal Thresholds. They exist as data precisely so they are not
        // hard-coded in a view file the way NAMP's are.
        var result = RhshfAppraisalThresholds.Create(
            minDscr: RhshfAppraisalThresholds.DefaultMinDscr, // the bank: DSCR above 1.0
            minGrossMarginPercent: 15m,      // supporting figures from here down; no longer pass marks
            hurdleRatePercent: 15m,          // NPV discount rate (the bank's 15%)
            minYieldHeadroomPercent: 20m,    // expected yield must sit 20% above break-even
            minPriceHeadroomPercent: 15m);   // expected farm-gate price 15% above break-even

        result.Value.SetAuditInfo("System Seeder", isNew: true);
        await context.RhshfAppraisalThresholds.AddAsync(result.Value);
        await context.SaveChangesAsync();
        logger.LogInformation("Seeded default RH-SHF appraisal thresholds (placeholder policy values).");
    }

    // ── Committee routing config (placeholder bands) ────────────────────────

    private static async Task SeedRoutingConfigAsync(CRMSDbContext context, ILogger logger)
    {
        if (await context.RhshfRoutingConfigs.AnyAsync())
        {
            logger.LogInformation("RH-SHF routing config already seeded, skipping.");
            return;
        }

        logger.LogInformation("Seeding default RH-SHF routing config...");

        // PLACEHOLDER bands (₦, against TotalEopValue) — input-financing tickets run much smaller
        // than NAMP's equipment loans, so these are deliberately narrower. Adjust via
        // Admin > RH-SHF Routing Config after seeding; these are a starting point, not a business
        // decision baked into code.
        var configs = new[]
        {
            Routing(CommitteeType.BranchCredit,     0m,            2_000_000m,           priority: 0),
            Routing(CommitteeType.ZonalCredit,      2_000_001m,    10_000_000m,          priority: 1),
            Routing(CommitteeType.RegionalCredit,   10_000_001m,   30_000_000m,          priority: 2),
            Routing(CommitteeType.HeadOfficeCredit, 30_000_001m,   999_999_999_999m,     priority: 3),
        };

        await context.RhshfRoutingConfigs.AddRangeAsync(configs);
        await context.SaveChangesAsync();
        logger.LogInformation("Seeded {Count} RH-SHF routing config rows (placeholder bands).", configs.Length);
    }

    private static RhshfRoutingConfig Routing(CommitteeType tier, decimal min, decimal max, int priority)
    {
        var result = RhshfRoutingConfig.Create(tier, min, max, priority);
        result.Value.SetAuditInfo("System Seeder", isNew: true);
        return result.Value;
    }

    // ── Pre-Deployment gate checklist (default templates) ───────────────────

    private static async Task SeedPreDeploymentChecklistAsync(CRMSDbContext context, ILogger logger)
    {
        if (await context.RhshfPreDeploymentChecklistTemplates.AnyAsync())
        {
            logger.LogInformation("RH-SHF pre-deployment checklist already seeded, skipping.");
            return;
        }

        logger.LogInformation("Seeding default RH-SHF pre-deployment checklist templates...");

        var items = new[]
        {
            Checklist(
                RepaymentAccountTitle, RepaymentAccountDescription,
                isMandatory: true, sortOrder: 10, kind: RhshfPreDeploymentVerificationKind.AccountConfirmation),
            Checklist(
                "Collateral Reviewed & Documents on File",
                "Review the collateral records and their uploaded documents, then confirm. Not applicable if no collateral was taken.",
                isMandatory: false, sortOrder: 20, kind: RhshfPreDeploymentVerificationKind.CollateralReview),
            Checklist(
                "Signed Offer Letter & KFS Received",
                "Auto-verified from the FAC's signed offer documents on the offer.",
                isMandatory: true, sortOrder: 30, kind: RhshfPreDeploymentVerificationKind.OfferDocuments),
            Checklist(
                "Compliance / AML Sign-Off",
                "Confirm compliance and AML checks for this disbursement are complete.",
                isMandatory: true, sortOrder: 40, kind: RhshfPreDeploymentVerificationKind.Manual),
        };

        await context.RhshfPreDeploymentChecklistTemplates.AddRangeAsync(items);
        await context.SaveChangesAsync();
        logger.LogInformation("Seeded {Count} RH-SHF pre-deployment checklist templates.", items.Length);
    }

    private static RhshfPreDeploymentChecklistTemplate Checklist(
        string title, string description, bool isMandatory, int sortOrder, RhshfPreDeploymentVerificationKind kind)
    {
        var result = RhshfPreDeploymentChecklistTemplate.Create(title, description, isMandatory, sortOrder, kind);
        result.Value.SetAuditInfo("System Seeder", isNew: true);
        return result.Value;
    }
}
