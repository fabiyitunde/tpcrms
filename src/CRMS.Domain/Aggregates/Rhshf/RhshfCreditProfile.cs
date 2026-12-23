using System.Text.Json;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// The RH-SHF credit-profiling case — "the case" in the integration brief. Created when the portal
/// submits a BOA-certified consolidated EOP (§4.1). A separate loan track from NAMP: independent
/// aggregate, independent enums, independent tables. See docs/rhshf resources/ for the full design.
/// </summary>
public class RhshfCreditProfile : AggregateRoot
{
    // ── Identity ───────────────────────────────────────────────────────────
    public string Reference { get; private set; } = string.Empty;
    public Guid SubmissionId { get; private set; }

    // ── Programme / Session ───────────────────────────────────────────────
    public string ProgrammeCode { get; private set; } = string.Empty;
    public string ProgrammeName { get; private set; } = string.Empty;
    public string SessionCode { get; private set; } = string.Empty;
    public string SessionName { get; private set; } = string.Empty;

    /// <summary>The season this case finances, read from <see cref="SessionCode"/> on arrival. It
    /// decides the loan's tenor and grace period. Unknown blocks the appraisal, the offer and booking
    /// until someone sets it by hand (<see cref="SetSeason"/>).</summary>
    public RhshfSeason Season { get; private set; }

    /// <summary>True once someone set <see cref="Season"/> by hand. The startup back-fill never
    /// overwrites it.</summary>
    public bool SeasonSetManually { get; private set; }

    // ── FAC────────────────────────────────────────────────────────────────
    public Guid FacId { get; private set; }
    public string CompanyName { get; private set; } = string.Empty;
    public string RcNumber { get; private set; } = string.Empty;
    /// <summary>
    /// Optional. The RH-SHF portal has never captured a TIN, and BOA accepted that a case can be
    /// assessed without one rather than block every existing FAC behind a collection exercise. It is
    /// still worth having, so it is surfaced as explicitly missing rather than quietly blank.
    /// </summary>
    public string? Tin { get; private set; }
    public string BoaAccountNumber { get; private set; } = string.Empty;
    public string ContactEmail { get; private set; } = string.Empty;
    public string ContactPhone { get; private set; } = string.Empty;
    public string State { get; private set; } = string.Empty;
    public string Lga { get; private set; } = string.Empty;

    // ── EOP ────────────────────────────────────────────────────────────────
    public decimal TotalEopValue { get; private set; }
    public string Currency { get; private set; } = "NGN";
    public int? FarmerCount { get; private set; }

    // ── Itemised financing (portal interface change, 14 Oct 2026) ─────────
    // The rows the offer letter prints, as the portal computed them. Null/empty on cases submitted
    // before the portal sent the breakdown — the letter then falls back to the crop-level EopLines
    // and a single balancing row for whatever the lines do not account for.
    //
    // The appraisal and monitoring fees are deliberately absent: they are NOT financed. They sit on
    // the core banking loan product and are deducted at booking, so CRMS reads them from the product
    // rather than storing a copy that could drift from what is actually charged.
    private readonly List<RhshfFinancingLine> _financingLines = [];
    public IReadOnlyList<RhshfFinancingLine> FinancingLines => _financingLines.AsReadOnly();

    private readonly List<RhshfFinancingCharge> _financingCharges = [];
    public IReadOnlyList<RhshfFinancingCharge> FinancingCharges => _financingCharges.AsReadOnly();

    /// <summary>The portal's per-EOP summary — farmers and subtotals for each approved EOP. Empty on
    /// cases that predate it, until the startup back-fill reads it from the stored submission.</summary>
    private readonly List<RhshfFinancingEop> _financingEops = [];
    public IReadOnlyList<RhshfFinancingEop> FinancingEops => _financingEops.AsReadOnly();

    /// <summary>
    /// Farmers this facility actually finances: the sum of each approved EOP's own target. Null when
    /// the portal sent no breakdown, in which case nothing better than <see cref="FarmerCount"/> is
    /// known.
    /// <para>
    /// Not <see cref="FarmerCount"/>. The portal sends that as everyone registered under the FAC —
    /// for Grandbai 220, against the 30 its one approved EOP finances — and the offer letter printed
    /// it as the farmers covered. Where two EOPs share farmers this double-counts them; the portal
    /// would have to send a distinct count for that, and does not yet.
    /// </para>
    /// </summary>
    public int? FinancedFarmerCount =>
        _financingEops.Count > 0
            ? _financingEops.Sum(e => e.Farmers ?? 0)
            : _financingLines.Count > 0 && _financingLines.Any(l => l.Farmers is not null)
                ? _financingLines.GroupBy(l => l.EopId).Sum(g => g.Max(l => l.Farmers ?? 0))
                : null;

    /// <summary>Totals as the portal sent them, kept rather than recomputed so a mismatch between
    /// their arithmetic and ours stays visible instead of being silently papered over.</summary>
    public decimal? FinancingInputsTotal { get; private set; }
    public decimal? FinancingPackagingExcessTotal { get; private set; }
    public decimal? FinancingChargesTotal { get; private set; }
    public decimal? ApprovedEopTotal { get; private set; }
    public decimal? FinancedLoanAmount { get; private set; }

    /// <summary>Approved but not financed under programme policy. Zero today — but it exists, so
    /// nothing may assume the approved total equals the financed amount.</summary>
    public decimal? ExcludedFromLoan { get; private set; }

    /// <summary>The portal's own count of farmers financed, how it counted them, and its count of
    /// farmers counted once each — shown to staff beside <see cref="FinancedFarmerCount"/>, which is
    /// still taken from the EOPs. Null where the portal sent none.</summary>
    public int? PortalFinancedFarmerCount { get; private set; }
    public string? PortalFinancedFarmerCountBasis { get; private set; }
    public int? PortalDistinctFinancedFarmerCount { get; private set; }

    /// <summary>True once the portal has sent the itemised breakdown for this case.</summary>
    public bool HasItemisedFinancing => _financingLines.Count > 0 || _financingCharges.Count > 0;

    /// <summary>
    /// What the EOP total does not account for once the crop-level lines are taken off — the single
    /// balancing row the letter prints for a case with no itemised breakdown, so the plan still foots
    /// to the approved amount. Meaningless once <see cref="HasItemisedFinancing"/> is true, where the
    /// real rows are available and reconcile exactly.
    /// </summary>
    public decimal UnitemisedRemainder =>
        TotalEopValue - _eopLines.Sum(l => l.LineValue);

    // ── Portal integration ────────────────────────────────────────────────
    public string CallbackUrl { get; private set; } = string.Empty;
    public string? CertifiedByAdmin { get; private set; }
    public DateTime? CertifiedAt { get; private set; }

    // ── Branch resolution — resolved from BoaAccountNumber, own logic, not NampStagingRecord's ──
    public Guid? ResolvedBranchId { get; private set; }
    public Guid? ResolvedOfficeId { get; private set; }
    public string? BranchResolutionNote { get; private set; }

    // ── Workflow state ─────────────────────────────────────────────────────
    public RhshfCaseStatus Status { get; private set; }
    public RhshfProfilingStage? CurrentStage { get; private set; }

    // ── Post-profiling pipeline (design doc §3.6) ─────────────────────────
    // CurrentCycleNumber increments each time the case (re-)enters UnderReview — 1 on the first
    // pass, 2+ after any ReturnToFac round-trip (design doc §6 #8). InternalStage is null outside
    // UnderReview (during profiling, or once terminal).
    public int CurrentCycleNumber { get; private set; }

    /// <summary>
    /// The cycle that work being captured right now belongs to.
    ///
    /// During profiling the FAC is preparing the *next* review pass, and CurrentCycleNumber has not
    /// been incremented yet (it increments on submit). So anything the FAC records — farm plans,
    /// stage confirmations — must be filed against CurrentCycleNumber + 1, or the staff side will
    /// look for it under the wrong cycle after submission and find nothing. Once the case is under
    /// review the two are the same.
    /// </summary>
    public int ProfilingTargetCycleNumber =>
        Status is RhshfCaseStatus.ProfilingPending or RhshfCaseStatus.ProfilingInProgress
            ? CurrentCycleNumber + 1
            : CurrentCycleNumber;
    public RhshfInternalStage? InternalStage { get; private set; }

    // ── Decision (set from Phase 4-9's pipeline) ──────────────────────────
    public RhshfDecisionOutcome? DecisionOutcome { get; private set; }
    public decimal? ApprovedAmount { get; private set; }
    public DateTime? DecidedAt { get; private set; }

    // ── Recommended loan (December 2026) ──────────────────────────────────
    // A copy of the cycle's latest RhshfLoanRecommendation, kept here so every stage can read the
    // amount under review without loading the recommendation history. That table stays the record.

    /// <summary>The Credit Officer's recommended loan amount, for <see cref="RecommendedForCycle"/>.</summary>
    public decimal? RecommendedLoanAmount { get; private set; }
    public int? RecommendedForCycle { get; private set; }

    /// <summary>This cycle's recommended amount, or null if none was saved in this cycle. A
    /// recommendation belongs to the cycle it was made in: a new cycle (a return to the FAC, an EOP
    /// amendment) starts from the EOP again.</summary>
    public decimal? CurrentRecommendedAmount =>
        RecommendedForCycle == CurrentCycleNumber ? RecommendedLoanAmount : null;

    /// <summary>
    /// The loan amount the case is being assessed and approved on: this cycle's recommendation, else
    /// the EOP total. What the credit appraisal tests, the committee tier is chosen by and ratification
    /// approves — in place of <see cref="TotalEopValue"/>, which stays what the portal sent.
    /// </summary>
    public decimal AmountUnderReview => CurrentRecommendedAmount ?? TotalEopValue;

    /// <summary>
    /// Takes a recommendation saved at Appraisal as the amount under review. Only at Appraisal: once
    /// the case has moved on, the amount it was appraised and routed on must not change.
    /// </summary>
    public Result RecordLoanRecommendation(decimal recommendedAmount)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.Appraisal)
            return Result.Failure("The recommendation can only be changed while the case is at Appraisal.");
        if (recommendedAmount <= 0m || recommendedAmount > TotalEopValue)
            return Result.Failure("The recommended amount must be more than zero and no more than the EOP total.");

        RecommendedLoanAmount = recommendedAmount;
        RecommendedForCycle = CurrentCycleNumber;
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>True when this cycle's credit appraisal was saved on a different amount from the one
    /// now under review — the recommendation changed after it — so it must be re-run.</summary>
    public bool IsFinancialAppraisalOutOfDate =>
        GetCurrentCycleFinancialAppraisal() is { } report && report.FinancedInputCost != AmountUnderReview;

    /// <summary>
    /// Why this cycle's credit appraisal no longer matches the loan's terms, or null when it does (or
    /// there is none). An appraisal saved before the season set the terms was worked on a single
    /// payment at the end of the product's tenor; one saved before the appraisal took the schedule's
    /// interest charged the whole amount for the whole tenor. Either way its interest, DSCR and profit
    /// are not the loan's, and the credit paper built on it would contradict its own schedule.
    /// </summary>
    /// <param name="currentPlan">The tenor and grace the case's season now gives. Null when not known.</param>
    /// <param name="scheduleInterest">The interest the loan's schedule charges on the amount under
    /// review. Null when core banking could not be read for it.</param>
    public string? FinancialAppraisalTermsProblem(RhshfRepaymentPlan? currentPlan, decimal? scheduleInterest)
    {
        if (GetCurrentCycleFinancialAppraisal() is not { IsBankModel: true } report)
            return null;

        if (currentPlan is not null)
        {
            var saved = report.RepaymentPlanStated();
            if (saved.TenorMonths != currentPlan.TenorMonths || saved.GraceMonths != currentPlan.GraceMonths)
                return $"The credit appraisal was saved on {saved.Describe()}; the loan's terms are now {currentPlan.Describe()}. "
                    + "Re-save the credit appraisal so it tests the current terms.";
        }

        // A few kobo apart is rounding; anything more is a different interest figure.
        if (scheduleInterest is { } interest && report.FinancedInputCost == AmountUnderReview
            && Math.Abs(report.InterestCharge - interest) > 1m)
            return $"The credit appraisal charges {Currency} {report.InterestCharge:N2} interest; the loan's repayment schedule gives "
                + $"{Currency} {interest:N2}. Re-save the credit appraisal so its figures match the schedule.";

        return null;
    }
    public string? DecidedBy { get; private set; }
    public string? DecisionNotes { get; private set; }
    /// <summary>The reason code behind a decline (an RhshfReasonCode). Null for any other outcome and
    /// for cases declined before codes existed.</summary>
    public string? DecisionReasonCode { get; private set; }

    /// <summary>Set when an administrator withdrew the case as test data (see
    /// <see cref="WithdrawAsTestData"/>). Such a case is kept, Cancelled, but left out of the case list
    /// and of every exposure lookup.</summary>
    public bool IsTestData { get; private set; }

    // ── CreditBureauCheck stage result (§4 stage 2) — informational for Phase 4+'s review, not an
    // automated gate. Singleton per case (not a collection) — v1 runs the check exactly once. ────
    public RhshfBureauOutcome BureauCheckOutcome { get; private set; } = RhshfBureauOutcome.NotRun;
    public DateTime? BureauCheckedAt { get; private set; }
    public int? BureauTotalLoans { get; private set; }
    public int? BureauActiveLoans { get; private set; }
    public int? BureauDelinquentFacilities { get; private set; }
    public decimal? BureauTotalOutstanding { get; private set; }
    public decimal? BureauTotalOverdue { get; private set; }
    public string? BureauRawJson { get; private set; }

    // ── CAC company profile (SmartComply lookup, Phase B) ─────────────────
    // Fetched on demand in CRMS, not supplied by the portal — the submit payload carries only
    // RC/TIN/BOA account. Populated alongside the directors list by FetchRhshfCacDetailsCommand.
    public string? CacStatus { get; private set; }
    public string? CacEntityType { get; private set; }
    public string? CacRegistrationDate { get; private set; }
    public string? CacNatureOfBusiness { get; private set; }
    public decimal? CacShareCapital { get; private set; }
    public long? CacCompanyId { get; private set; }
    public string? CacAddress { get; private set; }
    public string? CacCity { get; private set; }
    public string? CacState { get; private set; }
    public string? CacRawJson { get; private set; }
    public DateTime? CacFetchedAt { get; private set; }

    // ── Traceability ───────────────────────────────────────────────────────
    public string RawSubmissionPayload { get; private set; } = string.Empty;
    public DateTime ReceivedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    private readonly List<RhshfEopLine> _eopLines = [];
    public IReadOnlyCollection<RhshfEopLine> EopLines => _eopLines.AsReadOnly();

    /// <summary>Each time the portal amended this case's EOPs (CRMSQA#3), with what it replaced.</summary>
    private readonly List<RhshfEopAmendment> _amendments = [];
    public IReadOnlyList<RhshfEopAmendment> Amendments => _amendments.AsReadOnly();

    private readonly List<RhshfIssuedToken> _issuedTokens = [];
    public IReadOnlyCollection<RhshfIssuedToken> IssuedTokens => _issuedTokens.AsReadOnly();

    private readonly List<RhshfSupportingDocument> _supportingDocuments = [];
    public IReadOnlyCollection<RhshfSupportingDocument> SupportingDocuments => _supportingDocuments.AsReadOnly();

    private readonly List<RhshfAppraisal> _appraisals = [];
    public IReadOnlyCollection<RhshfAppraisal> Appraisals => _appraisals.AsReadOnly();

    private readonly List<RhshfRiskReview> _riskReviews = [];
    public IReadOnlyCollection<RhshfRiskReview> RiskReviews => _riskReviews.AsReadOnly();

    private readonly List<RhshfRatification> _ratifications = [];
    public IReadOnlyCollection<RhshfRatification> Ratifications => _ratifications.AsReadOnly();

    private readonly List<RhshfDisbursement> _disbursements = [];
    public IReadOnlyCollection<RhshfDisbursement> Disbursements => _disbursements.AsReadOnly();

    private readonly List<RhshfPreDeploymentChecklistItem> _preDeploymentChecklist = [];
    public IReadOnlyCollection<RhshfPreDeploymentChecklistItem> PreDeploymentChecklist => _preDeploymentChecklist.AsReadOnly();

    private readonly List<RhshfDirector> _directors = [];
    public IReadOnlyList<RhshfDirector> Directors => _directors.AsReadOnly();

    private readonly List<RhshfManagementStaff> _managementStaff = [];
    public IReadOnlyList<RhshfManagementStaff> ManagementStaff => _managementStaff.AsReadOnly();

    private readonly List<RhshfFarmPlan> _farmPlans = [];
    public IReadOnlyList<RhshfFarmPlan> FarmPlans => _farmPlans.AsReadOnly();

    private readonly List<RhshfStageConfirmation> _stageConfirmations = [];
    public IReadOnlyList<RhshfStageConfirmation> StageConfirmations => _stageConfirmations.AsReadOnly();

    private readonly List<RhshfStatusHistory> _statusHistory = [];
    public IReadOnlyList<RhshfStatusHistory> StatusHistory => _statusHistory.AsReadOnly();

    private readonly List<RhshfFinancialAppraisalReport> _financialAppraisals = [];
    public IReadOnlyList<RhshfFinancialAppraisalReport> FinancialAppraisals => _financialAppraisals.AsReadOnly();

    protected RhshfCreditProfile() { }

    public static Result<RhshfCreditProfile> Create(
        Guid submissionId,
        string programmeCode,
        string programmeName,
        string sessionCode,
        string sessionName,
        Guid facId,
        string companyName,
        string rcNumber,
        string? tin,
        string boaAccountNumber,
        string contactEmail,
        string contactPhone,
        string state,
        string lga,
        decimal totalEopValue,
        string currency,
        int? farmerCount,
        string callbackUrl,
        string? certifiedByAdmin,
        DateTime? certifiedAt,
        string rawSubmissionPayload,
        IEnumerable<RhshfEopLineInput>? eopLines,
        Guid? resolvedBranchId,
        Guid? resolvedOfficeId,
        RhshfFinancingInput? financing = null)
    {
        if (string.IsNullOrWhiteSpace(companyName))
            return Result.Failure<RhshfCreditProfile>("fac.companyName is required.");
        if (string.IsNullOrWhiteSpace(rcNumber))
            return Result.Failure<RhshfCreditProfile>("fac.rcNumber is required.");
        if (string.IsNullOrWhiteSpace(boaAccountNumber))
            return Result.Failure<RhshfCreditProfile>("fac.boaAccountNumber is required.");
        if (string.IsNullOrWhiteSpace(programmeCode))
            return Result.Failure<RhshfCreditProfile>("programme.code is required.");
        if (string.IsNullOrWhiteSpace(sessionCode))
            return Result.Failure<RhshfCreditProfile>("session.code is required.");
        if (string.IsNullOrWhiteSpace(callbackUrl) || !Uri.TryCreate(callbackUrl, UriKind.Absolute, out _))
            return Result.Failure<RhshfCreditProfile>("callbackUrl is required and must be an absolute URL.");
        if (totalEopValue <= 0)
            return Result.Failure<RhshfCreditProfile>("totalEopValue must be greater than zero.");
        if (string.IsNullOrWhiteSpace(currency))
            return Result.Failure<RhshfCreditProfile>("currency is required.");

        var now = DateTime.UtcNow;
        var profile = new RhshfCreditProfile
        {
            Reference = GenerateReference(),
            SubmissionId = submissionId,
            ProgrammeCode = programmeCode,
            ProgrammeName = programmeName,
            SessionCode = sessionCode,
            SessionName = sessionName,
            Season = RhshfSeasonReader.FromSessionCode(sessionCode),
            FacId = facId,
            CompanyName = companyName,
            RcNumber = rcNumber,
            Tin = tin,
            BoaAccountNumber = Identifiers.Digits(boaAccountNumber) ?? boaAccountNumber,
            ContactEmail = contactEmail,
            ContactPhone = contactPhone,
            State = state,
            Lga = lga,
            TotalEopValue = totalEopValue,
            Currency = currency,
            FarmerCount = farmerCount,
            CallbackUrl = callbackUrl,
            CertifiedByAdmin = certifiedByAdmin,
            CertifiedAt = certifiedAt,
            ResolvedBranchId = resolvedBranchId,
            ResolvedOfficeId = resolvedOfficeId,
            // Token minting happens in the same handler call that invokes Create() — by the time
            // this aggregate is persisted, a token has already been issued, so the case is already
            // past "Received" (see design doc §5).
            Status = RhshfCaseStatus.ProfilingPending,
            CurrentStage = RhshfProfilingStage.CompanyVerification,
            RawSubmissionPayload = rawSubmissionPayload,
            ReceivedAt = now,
            UpdatedAt = now,
        };

        foreach (var line in eopLines ?? [])
            profile._eopLines.Add(new RhshfEopLine(
                profile.Id, line.Commodity, line.QuantityKg, line.UnitPricePerKg, line.LineValue,
                line.Supplier, line.Product, line.UnitOfMeasurement));

        if (financing is not null)
        {
            var applied = profile.ApplyFinancing(financing);
            if (applied.IsFailure)
                return Result.Failure<RhshfCreditProfile>(applied.Error);
        }

        // The trail starts where the case does — otherwise the first entry a reader sees is the
        // FAC already midway through the form, with no record of the case arriving.
        profile.RecordTransition("Submission received from the portal", actorUserId: null, actorLabel: "Portal");

        return Result.Success(profile);
    }

    /// <summary>Records that a token was issued for this case (§4.2/§4.6) — does not change Status.</summary>
    public void IssueToken(string jti, DateTime issuedAt, DateTime expiresAt)
    {
        _issuedTokens.Add(new RhshfIssuedToken(Id, jti, issuedAt, expiresAt));
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Enforces single-use: the token authenticating the profiling form's first page load
    /// can be consumed exactly once (design doc §6 #5).</summary>
    public Result ConsumeToken(string jti)
    {
        var token = _issuedTokens.FirstOrDefault(t => t.Jti == jti);
        if (token is null)
            return Result.Failure("Token not recognised for this case.");

        return token.Consume();
    }

    public bool IsTerminal => Status is RhshfCaseStatus.Approved or RhshfCaseStatus.Declined
        or RhshfCaseStatus.Expired or RhshfCaseStatus.Cancelled;

    /// <summary>Records the automated business bureau pull at the CreditBureauCheck stage (§4.3).
    /// Idempotent by design at the Application layer — call only when BureauCheckOutcome is
    /// still NotRun. Does not advance the stage; that's a separate, explicit FAC action.</summary>
    public Result RecordBureauCheck(
        RhshfBureauOutcome outcome, int totalLoans, int activeLoans, int delinquentFacilities,
        decimal totalOutstanding, decimal totalOverdue, string? rawJson)
    {
        if (CurrentStage != RhshfProfilingStage.CreditBureauCheck)
            return Result.Failure("Case is not on the credit bureau check stage.");

        BureauCheckOutcome = outcome;
        BureauCheckedAt = DateTime.UtcNow;
        BureauTotalLoans = totalLoans;
        BureauActiveLoans = activeLoans;
        BureauDelinquentFacilities = delinquentFacilities;
        BureauTotalOutstanding = totalOutstanding;
        BureauTotalOverdue = totalOverdue;
        BureauRawJson = rawJson;
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Records a failed bureau pull — still lets the FAC proceed (informational, not a
    /// gate); Phase 4's credit officer sees "Failed" and can decide how to handle it.</summary>
    public Result RecordBureauCheckFailure()
    {
        if (CurrentStage != RhshfProfilingStage.CreditBureauCheck)
            return Result.Failure("Case is not on the credit bureau check stage.");

        BureauCheckOutcome = RhshfBureauOutcome.Failed;
        BureauCheckedAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Records that the bureaus answered but hold no file on the company — distinct from
    /// a failed pull (nothing to retry) and from Cleared (no history is not a clean history).</summary>
    public Result RecordBureauCheckNoRecord()
    {
        if (CurrentStage != RhshfProfilingStage.CreditBureauCheck)
            return Result.Failure("Case is not on the credit bureau check stage.");

        BureauCheckOutcome = RhshfBureauOutcome.NoRecord;
        BureauCheckedAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Added only while on the SupportingDocuments stage. Each requirement slot holds one
    /// file, so a new upload replaces whatever is already in that category: FACs re-upload a
    /// corrected file expecting it to take the old one's place, and leaving both had the officer
    /// reading the stale one. <see cref="RhshfDocumentCategory.Other"/> is the catch-all and keeps
    /// any number of files.</summary>
    /// <remarks>A per-person document (a director's CV or ID, a manager's CV) names its person, and
    /// replaces only that person's file in the category.
    /// <para>
    /// Audited accounts are the exception: the slot holds one file per financial year, or files
    /// covering several years each, up to <paramref name="maxFiles"/>. A new file replaces only the
    /// files whose years it overlaps, and any file from before years were asked for.
    /// </para></remarks>
    public Result<RhshfSupportingDocument> AddSupportingDocument(
        RhshfDocumentCategory category, string fileName, string contentType, string storagePath, long sizeBytes,
        Guid? directorId = null, Guid? managementStaffId = null,
        IReadOnlyCollection<int>? years = null, int? maxFiles = null)
    {
        if (CurrentStage != RhshfProfilingStage.SupportingDocuments)
            return Result.Failure<RhshfSupportingDocument>("Case is not on the supporting documents stage.");

        var appliesTo = RhshfDocumentRequirement.AppliesToFor(category);
        if (appliesTo == RhshfRequirementAppliesTo.ChiefPromoter)
            return Result.Failure<RhshfSupportingDocument>("Upload the Chief Promoter's CV on their own row.");
        if (appliesTo == RhshfRequirementAppliesTo.EachDirector
            && (managementStaffId.HasValue || directorId is null || _directors.All(d => d.Id != directorId)))
            return Result.Failure<RhshfSupportingDocument>("Choose which director this document belongs to.");
        if (appliesTo == RhshfRequirementAppliesTo.EachManagementStaff
            && (directorId.HasValue || managementStaffId is null || _managementStaff.All(m => m.Id != managementStaffId)))
            return Result.Failure<RhshfSupportingDocument>("Choose which member of management this document belongs to.");
        if (appliesTo == RhshfRequirementAppliesTo.Case && (directorId.HasValue || managementStaffId.HasValue))
            return Result.Failure<RhshfSupportingDocument>("This document belongs to the company, not to a person.");

        if (RhshfDocumentRequirement.IsYearTaggedCategory(category))
        {
            if (years is not { Count: > 0 })
                return Result.Failure<RhshfSupportingDocument>("Choose the financial year or years this file covers.");

            var replaced = _supportingDocuments
                .Where(d => d.Category == category && (!d.HasYears || d.Years.Intersect(years).Any()))
                .ToList();
            var kept = _supportingDocuments.Count(d => d.Category == category) - replaced.Count;
            if (maxFiles is { } max && kept + 1 > max)
                return Result.Failure<RhshfSupportingDocument>(
                    $"This slot takes up to {max} file{(max == 1 ? "" : "s")}. Remove one, or upload a file covering a year already attached to replace it.");

            foreach (var old in replaced)
                _supportingDocuments.Remove(old);
        }
        else if (category != RhshfDocumentCategory.Other)
            _supportingDocuments.RemoveAll(d => d.FillsSlot(category, directorId, managementStaffId));

        var document = new RhshfSupportingDocument(
            Id, category, fileName, contentType, storagePath, sizeBytes, directorId, managementStaffId);
        if (RhshfDocumentRequirement.IsYearTaggedCategory(category))
            document.SetYears(years);
        _supportingDocuments.Add(document);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success(document);
    }

    /// <summary>
    /// Attaches a copy of a document the same FAC supplied on an earlier session, so an unchanged
    /// document (a Credit Appraisal Memorandum, typically) need not be re-uploaded season after
    /// season. The caller copies the bytes first and passes the new storage path — this aggregate
    /// never shares a blob between two cases, so removing one case's copy cannot break the other's.
    /// </summary>
    public Result<RhshfSupportingDocument> AddReusedSupportingDocument(
        RhshfDocumentCategory category, string fileName, string contentType, string storagePath,
        long sizeBytes, Guid sourceDocumentId, string sourceReference, DateTime originalUploadedAt)
    {
        if (CurrentStage != RhshfProfilingStage.SupportingDocuments)
            return Result.Failure<RhshfSupportingDocument>("Case is not on the supporting documents stage.");

        // A CV or means of ID belongs to one person on this case, and a copy carried over without that
        // person would not count as personal, putting it outside the personal-documents access rule.
        if (RhshfDocumentRequirement.AppliesToFor(category) != RhshfRequirementAppliesTo.Case)
            return Result.Failure<RhshfSupportingDocument>(
                "CVs and means of ID can't be carried over from an earlier case. Upload them for each person instead.");

        // One carried-over copy per category is the whole point — a second adds nothing and would
        // leave the FAC unable to tell the duplicates apart.
        if (_supportingDocuments.Any(d => d.Category == category))
            return Result.Failure<RhshfSupportingDocument>(
                "This case already has a document in that category. Remove it first to carry a different one over.");

        var document = new RhshfSupportingDocument(Id, category, fileName, contentType, storagePath, sizeBytes);
        document.MarkReusedFrom(sourceDocumentId, sourceReference, originalUploadedAt);
        _supportingDocuments.Add(document);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success(document);
    }

    public Result RemoveSupportingDocument(Guid documentId)
    {
        if (CurrentStage != RhshfProfilingStage.SupportingDocuments)
            return Result.Failure("Documents can only be removed while the case is on the supporting documents stage.");

        var document = _supportingDocuments.FirstOrDefault(d => d.Id == documentId);
        if (document is null)
            return Result.Failure("Document not found.");

        _supportingDocuments.Remove(document);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Mandatory document slots that block submission — empty, or holding a file the
    /// reviewer rejected. Per-person slots count once per person, so one director's CV does not stand
    /// in for another's. Empty means the case can be submitted.</summary>
    public IReadOnlyList<RhshfReadinessItem> MissingMandatoryDocuments(IEnumerable<RhshfDocumentRequirement> requirements) =>
        RhshfProfilingReadiness.EvaluateDocuments(this, requirements).Where(i => i.BlocksSubmission).ToList();

    // ── Document verification (staff, at appraisal) ──────────────────────

    /// <summary>A reviewer's check of a FAC document. Only at Appraisal: that is where the Credit
    /// Officer reviews the file, and the Proceed decision is gated on it.</summary>
    public Result VerifySupportingDocument(Guid documentId, Guid userId) =>
        ReviewSupportingDocument(documentId, userId, d => d.Verify(userId), "Document verified");

    public Result RejectSupportingDocument(Guid documentId, Guid userId, string reason) =>
        ReviewSupportingDocument(documentId, userId, d => d.Reject(userId, reason), "Document rejected", reason);

    private Result ReviewSupportingDocument(
        Guid documentId, Guid userId, Func<RhshfSupportingDocument, Result> apply, string action, string? note = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.Appraisal)
            return Result.Failure("Documents can only be verified while the case is at appraisal.");

        var document = _supportingDocuments.FirstOrDefault(d => d.Id == documentId);
        if (document is null)
            return Result.Failure("Document not found on this case.");

        var result = apply(document);
        if (result.IsFailure)
            return result;

        RecordTransition($"{action}: {document.FileName}", userId, note: note);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    // ── Management staff & Chief Promoter (FAC, during profiling) ────────

    private bool IsProfiling => Status is RhshfCaseStatus.ProfilingPending or RhshfCaseStatus.ProfilingInProgress;

    public Result<RhshfManagementStaff> AddManagementStaff(string fullName, string position, string? phoneNumber, string? email)
    {
        if (!IsProfiling)
            return Result.Failure<RhshfManagementStaff>("Management staff can only be changed while the case is being profiled.");

        var created = RhshfManagementStaff.Create(Id, fullName, position, phoneNumber, email);
        if (created.IsFailure)
            return created;

        _managementStaff.Add(created.Value);
        UpdatedAt = DateTime.UtcNow;
        return created;
    }

    public Result UpdateManagementStaff(Guid staffId, string fullName, string position, string? phoneNumber, string? email)
    {
        if (!IsProfiling)
            return Result.Failure("Management staff can only be changed while the case is being profiled.");

        var staff = _managementStaff.FirstOrDefault(m => m.Id == staffId);
        if (staff is null)
            return Result.Failure("Management staff member not found on this case.");

        var result = staff.Update(fullName, position, phoneNumber, email);
        if (result.IsSuccess)
            UpdatedAt = DateTime.UtcNow;
        return result;
    }

    /// <summary>Takes the person's CV with them: a document for someone no longer on the case would
    /// otherwise linger, unreachable from any slot.</summary>
    public Result RemoveManagementStaff(Guid staffId)
    {
        if (!IsProfiling)
            return Result.Failure("Management staff can only be changed while the case is being profiled.");

        var staff = _managementStaff.FirstOrDefault(m => m.Id == staffId);
        if (staff is null)
            return Result.Failure("Management staff member not found on this case.");

        _managementStaff.Remove(staff);
        _supportingDocuments.RemoveAll(d => d.ManagementStaffId == staffId);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Names the Chief Promoter — a director or a member of management — and clears the flag
    /// from everyone else, so the case never has two. Null clears it.</summary>
    public Result SetChiefPromoter(Guid? personId)
    {
        if (!IsProfiling)
            return Result.Failure("The Chief Promoter can only be changed while the case is being profiled.");
        if (personId.HasValue
            && _directors.All(d => d.Id != personId) && _managementStaff.All(m => m.Id != personId))
            return Result.Failure("That person is not on this case.");

        foreach (var d in _directors) d.SetChiefPromoter(d.Id == personId);
        foreach (var m in _managementStaff) m.SetChiefPromoter(m.Id == personId);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    public string? ChiefPromoterName =>
        _directors.FirstOrDefault(d => d.IsChiefPromoter)?.FullName
        ?? _managementStaff.FirstOrDefault(m => m.IsChiefPromoter)?.FullName;

    /// <summary>Advances from one profiling stage to the next, or — from the final stage — completes
    /// profiling entirely (external status flips to UnderReview, §5). The single mechanism behind
    /// every "confirm and continue" action across all 5 stages; guards against skipping or replaying
    /// a stage via direct requests (Phase 3 test: "stage order is fixed and enforced server-side").</summary>
    public Result AdvanceStage(
        RhshfProfilingStage expectedCurrentStage,
        IEnumerable<RhshfDocumentRequirement>? documentRequirements = null,
        string? ipAddress = null,
        string? userAgent = null,
        IEnumerable<RhshfProfilingFieldRequirement>? fieldRequirements = null)
    {
        if (Status != RhshfCaseStatus.ProfilingPending && Status != RhshfCaseStatus.ProfilingInProgress)
            return Result.Failure("Profiling is not currently in progress for this case.");
        if (CurrentStage != expectedCurrentStage)
            return Result.Failure("Stage mismatch — cannot skip or replay a profiling stage.");

        // Directors' and management's details (NIN, phone, ID, Chief Promoter) are checked on leaving
        // the stage they are entered on, and again at submit for the same reason as documents below:
        // the FAC can walk back and change them. Which ones are mandatory is the admin's setting.
        if ((expectedCurrentStage == RhshfProfilingStage.CreditBureauCheck
             || expectedCurrentStage == RhshfProfilingStage.ReviewAndSubmit)
            && fieldRequirements is not null)
        {
            var gaps = RhshfProfilingReadiness.EvaluateFields(this, fieldRequirements, DateTime.UtcNow)
                .Where(i => i.BlocksSubmission)
                .ToList();
            if (gaps.Count > 0)
                return Result.Failure(
                    "Some director or management details are still needed (Credit bureau check step): " +
                    string.Join("; ", gaps.Select(DescribeGap)) + ".");
        }

        // Mandatory documents are re-checked both on leaving the documents stage AND at final submit.
        // The submit re-check matters now that the FAC can navigate back (GoToStage): a document
        // removed on a revisited stage must not slip through a forward jump straight to submit.
        // Enforced here rather than in the page so a direct POST can't walk straight past it.
        if ((expectedCurrentStage == RhshfProfilingStage.SupportingDocuments
             || expectedCurrentStage == RhshfProfilingStage.ReviewAndSubmit)
            && documentRequirements is not null)
        {
            var missing = MissingMandatoryDocuments(documentRequirements);
            if (missing.Count > 0)
            {
                // Named by the requirement's admin-editable Title, not the enum member. The two can
                // differ deliberately — the programme team renames documents (FarmerRegister is
                // titled "Farmers Register") and the FAC must be told the name it was shown on the
                // upload slot, not CRMS's internal identifier.
                var names = missing.Select(DescribeGap).ToList();
                return Result.Failure($"Required documents are missing: {string.Join(", ", names)}.");
            }
        }

        // A case cannot be submitted for credit review without the agronomic basis the appraisal
        // depends on — otherwise the Credit Officer inherits a case they cannot model.
        if (expectedCurrentStage == RhshfProfilingStage.ReviewAndSubmit
            && !_farmPlans.Any(p => p.CycleNumber == ProfilingTargetCycleNumber))
            return Result.Failure("At least one crop must be recorded in the farm plan before submitting.");

        // Every director must carry a BVN — the credit bureau is run per director, and one without a
        // BVN is a subject the bank cannot check. Blank is tolerated during data entry (above), but
        // not at the point the case leaves the FAC for credit review.
        if (expectedCurrentStage == RhshfProfilingStage.ReviewAndSubmit
            && _directors.Any(d => string.IsNullOrWhiteSpace(d.Bvn)))
            return Result.Failure("Every director must have a BVN before submitting — the bank runs a credit check on each one.");

        // Both human-driven paths already refuse a total over 100%, so this only catches what an
        // import brought in (the Bank of Agriculture register carries its own percentages). The
        // import is allowed to land — failing it halfway would strand the director list — and the
        // case is stopped here instead, where the FAC can see the figure and correct it.
        //
        // Deliberately NOT a check for exactly 100%: this screen is not a complete ownership
        // register. Non-director shareholders need not be listed and nothing attests that the list
        // is complete, so a FAC whose minority holders are absent would be blocked — and the
        // realistic response to that is inflating a director to 100%, which is worse data than an
        // honest 85%. An under-allocated total is surfaced as advice, not a gate.
        if (expectedCurrentStage == RhshfProfilingStage.ReviewAndSubmit && IsShareholdingOverAllocated)
            return Result.Failure(
                $"Declared shareholding totals {DeclaredShareholdingTotal:0.##}%, which is more than 100%. " +
                "Correct the directors' percentages before submitting.");

        // Captured before the status flip below, which would otherwise shift ProfilingTargetCycleNumber.
        var targetCycle = ProfilingTargetCycleNumber;

        if (Status == RhshfCaseStatus.ProfilingPending)
            Status = RhshfCaseStatus.ProfilingInProgress;

        // Each stage is now attested, not merely traversed. Idempotent per stage per cycle: when the
        // FAC navigates back and re-continues through an already-attested stage, the original
        // attestation stands rather than stacking duplicates.
        if (!_stageConfirmations.Any(c => c.CycleNumber == targetCycle && c.Stage == expectedCurrentStage))
            _stageConfirmations.Add(new RhshfStageConfirmation(
                Id, targetCycle, expectedCurrentStage, FacId, ipAddress, userAgent));

        if (expectedCurrentStage == RhshfProfilingStage.ReviewAndSubmit)
        {
            Status = RhshfCaseStatus.UnderReview;
            CurrentStage = null;
            // A fresh pass through the staff pipeline starts here — whether this is the case's
            // first submission or a resubmission after ReturnToFac, the maker-checker floor
            // (design doc §6 #2/#8) applies again from Appraisal.
            CurrentCycleNumber++;
            InternalStage = RhshfInternalStage.Appraisal;
            NotifyStage(actorUserId: null, note: null);
            AddDomainEvent(new RhshfPortalUpdateEvent(Id, CurrentCycleNumber == 1
                ? RhshfCallbackEventType.SubmittedForReview
                : RhshfCallbackEventType.CorrectionSubmitted));
        }
        else
        {
            CurrentStage = (RhshfProfilingStage)((int)expectedCurrentStage + 1);
        }

        RecordTransition(
            expectedCurrentStage == RhshfProfilingStage.ReviewAndSubmit
                ? "Submitted for credit review"
                : $"Profiling stage confirmed: {Humanise(expectedCurrentStage)}",
            actorUserId: null, actorLabel: "FAC");

        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    private static string DescribeGap(RhshfReadinessItem item) => item.Status switch
    {
        RhshfReadinessStatus.Rejected => $"{item.Label} (rejected by the bank — upload a replacement)",
        RhshfReadinessStatus.Invalid when item.Note is not null => $"{item.Label} ({item.Note.ToLowerInvariant()})",
        _ => item.Label,
    };

    /// <summary>The furthest profiling stage the FAC has legitimately reached this cycle — the
    /// high-water mark that bounds navigation. It is at least the current stage, and at least one
    /// past every stage already attested (a confirmation for stage N means N+1 was reached). Taking
    /// the max of both keeps it correct after a staff ReturnToFac, which can set CurrentStage forward
    /// without a confirmation in the new cycle. Null once profiling is complete.</summary>
    public RhshfProfilingStage? FurthestProfilingStageReached()
    {
        if (CurrentStage is null)
            return null;

        var frontier = (int)CurrentStage.Value;
        var cycle = ProfilingTargetCycleNumber;
        foreach (var c in _stageConfirmations.Where(c => c.CycleNumber == cycle))
        {
            var reached = c.Stage == RhshfProfilingStage.ReviewAndSubmit
                ? (int)RhshfProfilingStage.ReviewAndSubmit
                : (int)c.Stage + 1;
            if (reached > frontier)
                frontier = reached;
        }
        return (RhshfProfilingStage)frontier;
    }

    /// <summary>Backward/forward navigation within the stages the FAC has already reached, so they can
    /// revisit and correct a record set at an earlier stage. Distinct from AdvanceStage: it attests
    /// nothing and runs no gate, and it cannot cross the high-water mark — the frontier is only
    /// extended by confirming a stage (which does run that stage's gate). The staff ReturnToFac path
    /// is the equivalent after submission.</summary>
    public Result GoToStage(RhshfProfilingStage target)
    {
        if (Status != RhshfCaseStatus.ProfilingPending && Status != RhshfCaseStatus.ProfilingInProgress)
            return Result.Failure("Profiling is not currently in progress for this case.");

        var furthest = FurthestProfilingStageReached();
        if (furthest is null)
            return Result.Failure("Profiling is not currently in progress for this case.");

        if ((int)target < (int)RhshfProfilingStage.CompanyVerification || (int)target > (int)furthest.Value)
            return Result.Failure("Cannot navigate to a profiling stage you have not reached yet.");

        CurrentStage = target;
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Best-effort — a failed resolution does not block the case; it's just left unrouted
    /// (BranchResolutionNote explains why) until someone resolves it manually. Blocking submission
    /// on a live Fineract round-trip would put an external dependency in the portal's critical path.</summary>
    public void ResolveBranch(Guid? branchId, Guid? officeId, string? note)
    {
        ResolvedBranchId = branchId;
        ResolvedOfficeId = officeId;
        BranchResolutionNote = note;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Credit Officer's appraisal — first stage of the post-profiling pipeline (design doc
    /// §3.6). One per CycleNumber; a second call for the same cycle fails (no re-appraising).</summary>
    public Result Appraise(Guid creditOfficerId, RhshfAppraisalOutcome outcome, string? notes, RhshfProfilingStage? returnToStage = null,
        string? reasonCode = null, IEnumerable<RhshfDocumentRequirement>? documentRequirements = null,
        RhshfRepaymentPlan? currentPlan = null, decimal? scheduleInterest = null, string? creditPaperProblem = null)
    {
        if (Status != RhshfCaseStatus.UnderReview)
            return Result.Failure("Case is not under review.");
        if (InternalStage != RhshfInternalStage.Appraisal)
            return Result.Failure("Case is not at the appraisal stage.");
        if (_appraisals.Any(a => a.CycleNumber == CurrentCycleNumber))
            return Result.Failure("This cycle has already been appraised.");

        // A Proceed decision requires a saved financial appraisal behind it. NAMP declares exactly
        // this guard (FinDecisionBlocked) and never binds it to anything, so its stage decision can
        // be submitted with no appraisal report at all. Decline and ReturnToFac are unguarded — an
        // officer must always be able to reject or send back a case without first modelling it.
        if (outcome == RhshfAppraisalOutcome.Proceed && GetCurrentCycleFinancialAppraisal() is null)
            return Result.Failure("A credit appraisal must be completed before proceeding to legal clearance.");
        if (outcome == RhshfAppraisalOutcome.Proceed && IsFinancialAppraisalOutOfDate)
            return Result.Failure(
                $"The loan recommendation changed after the credit appraisal was saved. Revise the credit appraisal so it tests {Currency} {AmountUnderReview:N2} before proceeding.");
        if (outcome == RhshfAppraisalOutcome.Proceed && FinancialAppraisalTermsProblem(currentPlan, scheduleInterest) is { } termsProblem)
            return Result.Failure(termsProblem);

        // BOA's documents must be checked before the case moves on towards Credit Risk. A rejected
        // file goes back to the FAC through ReturnToFac, which this guard leaves open.
        if (outcome == RhshfAppraisalOutcome.Proceed)
        {
            var blockers = RhshfProfilingReadiness.AppraisalBlockers(this, documentRequirements);
            if (blockers.Count > 0)
                return Result.Failure(
                    "All mandatory documents must be verified before proceeding, and none may be rejected: " +
                    string.Join("; ", blockers) + ". Return the case to the FAC to replace a rejected document.");
        }

        // The credit paper is what the committee reads, so it must exist and agree with the case. The
        // paper is its own aggregate; the Application layer works out the problem (RhshfCreditPaper.ProceedProblem).
        if (outcome == RhshfAppraisalOutcome.Proceed && creditPaperProblem is not null)
            return Result.Failure(creditPaperProblem);

        _appraisals.Add(new RhshfAppraisal(Id, CurrentCycleNumber, creditOfficerId, outcome, notes));

        switch (outcome)
        {
            case RhshfAppraisalOutcome.Proceed:
                InternalStage = RhshfInternalStage.LegalClearance;
                RecordTransition("Appraisal completed — sent for legal clearance", creditOfficerId, note: notes);
                NotifyStage(creditOfficerId, notes);
                break;
            case RhshfAppraisalOutcome.ReturnToFac:
                ReturnToFac(returnToStage, "Returned to the FAC at appraisal", creditOfficerId, notes, reasonCode);
                break;
            case RhshfAppraisalOutcome.Decline:
                Decline("CRMS Appraisal", notes, "Declined at appraisal", creditOfficerId, reasonCode);
                break;
        }

        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Risk Officer's review — now the LAST internal look before the case is circulated to
    /// committee, so it runs after legal clearance rather than before it. Must differ from that cycle's
    /// appraising Credit Officer and from its Legal Officer; the InternalStage guard is what enforces
    /// that legal clearance has already happened (a case only reaches RiskReview through it).
    /// legalOfficerId is supplied by the Application layer from that cycle's RhshfLegalClearance, which
    /// is a separate aggregate this one cannot read.</summary>
    public Result ReviewRisk(Guid riskOfficerId, RhshfRiskReviewOutcome outcome, string? notes,
        RhshfProfilingStage? returnToStage = null, Guid? legalOfficerId = null, string? reasonCode = null)
    {
        if (Status != RhshfCaseStatus.UnderReview)
            return Result.Failure("Case is not under review.");
        if (InternalStage != RhshfInternalStage.RiskReview)
            return Result.Failure("Case is not at the risk review stage.");

        var appraisal = _appraisals.FirstOrDefault(a => a.CycleNumber == CurrentCycleNumber);
        if (appraisal is null || appraisal.Outcome != RhshfAppraisalOutcome.Proceed)
            return Result.Failure("This cycle has not been appraised with a Proceed outcome yet.");
        if (appraisal.CreditOfficerId == riskOfficerId)
            return Result.Failure("The Risk Officer must be a different person from the Credit Officer who appraised this case.");
        if (legalOfficerId == riskOfficerId)
            return Result.Failure("The Risk Officer must be a different person from the Legal Officer who cleared this case.");
        if (_riskReviews.Any(r => r.CycleNumber == CurrentCycleNumber))
            return Result.Failure("This cycle has already had a risk review.");

        _riskReviews.Add(new RhshfRiskReview(Id, CurrentCycleNumber, riskOfficerId, outcome, notes));

        switch (outcome)
        {
            case RhshfRiskReviewOutcome.Cleared:
                InternalStage = RhshfInternalStage.CommitteeVoting;
                RecordTransition("Risk review cleared — circulated to committee", riskOfficerId, note: notes);
                NotifyStage(riskOfficerId, notes);
                break;
            case RhshfRiskReviewOutcome.ReturnToFac:
                ReturnToFac(returnToStage, "Returned to the FAC at risk review", riskOfficerId, notes, reasonCode);
                break;
            case RhshfRiskReviewOutcome.Decline:
                Decline("CRMS Risk Review", notes, "Declined at risk review", riskOfficerId, reasonCode);
                break;
        }

        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Shared by every stage's ReturnToFac outcome (design doc §6 #7) — resets external
    /// status so the FAC re-enters the form; the next AdvanceStage(ReviewAndSubmit) opens a fresh
    /// cycle (§6 #8).
    ///
    /// The completed cycle's farm plan is copied into the new one. A return-to-FAC asks for a
    /// specific correction; it is not a reason to make the FAC retype crop economics nobody
    /// questioned — and submission is gated on a plan existing, so without this a case returned
    /// over (say) a missing document could not be resubmitted at all. The copy is independent:
    /// editing it during profiling leaves the appraised cycle's figures intact for the audit trail.</summary>
    private void ReturnToFac(RhshfProfilingStage? returnToStage, string action, Guid? actorUserId, string? note,
        string? reasonCode = null)
    {
        var completedCycle = CurrentCycleNumber;

        Status = RhshfCaseStatus.ProfilingInProgress;
        CurrentStage = returnToStage ?? RhshfProfilingStage.ReviewAndSubmit;
        InternalStage = null;

        CarryFarmPlanForward(completedCycle);
        RecordTransition(action, actorUserId, note: note, reasonCode: reasonCode);
        AddDomainEvent(new RhshfPortalUpdateEvent(Id, RhshfCallbackEventType.CorrectionRequired));
    }

    /// <summary>Every ReturnToFac caller's action text starts with this; it is how the history row
    /// that carries the officer's reason is told apart from the FAC's own profiling rows.</summary>
    private const string ReturnedToFacAction = "Returned to the FAC";

    /// <summary>The return the FAC has not yet answered by resubmitting — null when the case is not
    /// back with the FAC after a review. The officer's note is the reason shown to the FAC; the
    /// stage is where the form was reopened. Read from the audit trail rather than stored twice.</summary>
    public RhshfStatusHistory? GetOutstandingReturn()
    {
        if (Status != RhshfCaseStatus.ProfilingInProgress || CurrentCycleNumber == 0)
            return null;

        return _statusHistory
            .Where(h => h.Action.StartsWith(ReturnedToFacAction, StringComparison.Ordinal))
            .OrderByDescending(h => h.ChangedAt)
            .FirstOrDefault();
    }

    private void CarryFarmPlanForward(int completedCycle)
        => CopyFarmPlans(completedCycle, ProfilingTargetCycleNumber);

    private void CopyFarmPlans(int fromCycle, int toCycle)
    {
        if (_farmPlans.Any(p => p.CycleNumber == toCycle))
            return;

        foreach (var plan in _farmPlans.Where(p => p.CycleNumber == fromCycle).ToList())
        {
            var copy = RhshfFarmPlan.Create(
                Id, toCycle, plan.Crop, plan.Hectares,
                plan.ExpectedYieldKgPerHectare, plan.ExpectedPricePerKg, FacId);
            if (copy.IsSuccess)
                _farmPlans.Add(copy.Value);
        }
    }

    /// <summary>Shared by every stage's Decline outcome — terminal, fires the domain event Phase 10's
    /// webhook dispatcher listens for.</summary>
    private void Decline(string decidedBy, string? notes, string action, Guid? actorUserId, string? reasonCode)
        => Terminate(RhshfCaseStatus.Declined, RhshfDecisionOutcome.Declined, decidedBy, notes, action, actorUserId,
            reasonCode: reasonCode);

    /// <summary>Shared terminal-transition helper. DecisionOutcome is null for a terminal status
    /// that isn't actually a credit decision (design doc §6 #10) — e.g. a FAC withdrawing from
    /// their own offer (Cancelled) is a lapse, not an adjudication, unlike Declined.</summary>
    private void Terminate(
        RhshfCaseStatus status, RhshfDecisionOutcome? outcome, string decidedBy, string? notes,
        string action, Guid? actorUserId, string? actorLabel = null, string? reasonCode = null)
    {
        Status = status;
        DecisionOutcome = outcome;
        DecidedAt = DateTime.UtcNow;
        DecidedBy = decidedBy;
        DecisionNotes = notes;
        DecisionReasonCode = string.IsNullOrWhiteSpace(reasonCode) ? null : reasonCode.Trim().ToUpperInvariant();
        InternalStage = null;
        RecordTransition(action, actorUserId, actorLabel, notes, DecisionReasonCode);
        AddDomainEvent(new RhshfCaseDecidedEvent(Id));
    }

    /// <summary>That cycle's Credit Officer + Risk Officer — committee voters must be distinct from
    /// both (design doc Phase 5 §4). Used by the Application layer when casting a committee vote.</summary>
    public IReadOnlyCollection<Guid> GetCurrentCycleAppraisalAndRiskActorIds()
    {
        var ids = new List<Guid>();
        var appraisal = _appraisals.FirstOrDefault(a => a.CycleNumber == CurrentCycleNumber);
        if (appraisal is not null)
            ids.Add(appraisal.CreditOfficerId);
        var riskReview = _riskReviews.FirstOrDefault(r => r.CycleNumber == CurrentCycleNumber);
        if (riskReview is not null)
            ids.Add(riskReview.RiskOfficerId);
        return ids;
    }

    /// <summary>Committee voting reached Approved (design doc §3.6, Phase 5) — advances to
    /// Ratification (Phase 6). Called by the Application layer once RhshfCommitteeReview.CastVote
    /// returns a decision, since committee voting lives in its own aggregate.</summary>
    public Result AdvanceToRatification(Guid? decidingVoterId = null, string? note = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.CommitteeVoting)
            return Result.Failure("Case is not at the committee voting stage.");

        InternalStage = RhshfInternalStage.Ratification;
        RecordTransition("Committee approved — sent for ratification", decidingVoterId, "Committee", note);
        NotifyStage(decidingVoterId, note);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Committee voting reached Rejected — terminal.</summary>
    public Result DeclineAtCommittee(string? notes, Guid? decidingVoterId = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.CommitteeVoting)
            return Result.Failure("Case is not at the committee voting stage.");

        // The decision comes from the vote, which has no reason picker, so the reason is the
        // committee's notes.
        Terminate(RhshfCaseStatus.Declined, RhshfDecisionOutcome.Declined, "CRMS Committee", notes,
            "Committee rejected the application", decidingVoterId, "Committee", RhshfReasonCode.Other);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Committee sent the case back to the FAC before reaching a vote tally.</summary>
    public Result ReturnToFacFromCommittee(RhshfProfilingStage? returnToStage, Guid? actorUserId = null, string? notes = null,
        string? reasonCode = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.CommitteeVoting)
            return Result.Failure("Case is not at the committee voting stage.");

        ReturnToFac(returnToStage, "Returned to the FAC by the committee", actorUserId, notes, reasonCode);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Final Approver's ratification — fourth stage (design doc §3.6, Phase 6). Ratified
    /// requires approvedAmount == TotalEopValue exactly (design doc §6 #1) — no partial approval in
    /// v1. excludedActorIds is the union of that cycle's Appraisal/RiskReview actors and the
    /// committee members who voted Approve (computed by the Application layer, since committee
    /// voting lives in a separate aggregate this method has no access to). On Ratified, advances to
    /// AwaitingOfferAcceptance directly — offer generation itself is an Application-layer side
    /// effect (PDF rendering, file storage), not something a domain method can do.
    /// Note: unlike Appraise/ReviewRisk, there is no "already ratified this cycle" guard — Legal
    /// Clearance's Returned outcome (Phase 8) sends InternalStage back to Ratification within the
    /// SAME cycle so the Final Approver can re-ratify; the stage guard above is what actually gates
    /// re-entry (every other path out of Ratification sets InternalStage away from Ratification).</summary>
    public Result Ratify(
        Guid finalApproverId, RhshfRatificationOutcome outcome, decimal? approvedAmount, string? notes,
        RhshfProfilingStage? returnToStage, IReadOnlyCollection<Guid> excludedActorIds, string? reasonCode = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.Ratification)
            return Result.Failure("Case is not at the ratification stage.");
        if (excludedActorIds.Contains(finalApproverId))
            return Result.Failure("The Final Approver must be a different person from this cycle's appraiser, risk officer, and approving committee members.");
        // The amount under review (the Credit Officer's recommendation, or the EOP total without one) is
        // what was appraised, vetted and voted on, so the Final Approver ratifies it exactly. Lending
        // less than the EOP is done by a recommendation at Appraisal; a different amount here means
        // returning the case, not altering it. (This replaced CRMS-LR-003 BK-01's RhshfOfferBelowEop
        // switch, under which the Final Approver alone could approve below the EOP after the vote.)
        var ceiling = AmountUnderReview;
        var ceilingName = CurrentRecommendedAmount is null ? "the total EOP value" : "the recommended loan amount";
        if (outcome == RhshfRatificationOutcome.Ratified && approvedAmount != ceiling)
            return Result.Failure($"Approved amount must equal {ceilingName} exactly. To lend a different amount, return the case to Appraisal for a loan recommendation.");

        _ratifications.Add(new RhshfRatification(Id, CurrentCycleNumber, finalApproverId, outcome, approvedAmount, notes));

        switch (outcome)
        {
            case RhshfRatificationOutcome.Ratified:
                // Pre-Phase-9, nothing read this off the profile itself (only off the
                // RhshfRatification child record) — Disbursement (Phase 9) is the first stage that
                // needs the ratified amount available directly on the aggregate.
                ApprovedAmount = approvedAmount;
                InternalStage = RhshfInternalStage.AwaitingOfferAcceptance;
                RecordTransition("Ratified — offer issued, awaiting FAC acceptance", finalApproverId, note: notes);
                AddDomainEvent(new RhshfOfferReadyEvent(Id));
                break;
            case RhshfRatificationOutcome.ReturnToFac:
                ReturnToFac(returnToStage, "Returned to the FAC at ratification", finalApproverId, notes, reasonCode);
                break;
            case RhshfRatificationOutcome.Declined:
                Decline("CRMS Ratification", notes, "Declined at ratification", finalApproverId, reasonCode);
                break;
        }

        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>FAC accepted the offer (design doc §3.6, Phase 7) — advances straight to
    /// PreDeploymentVerification. Legal clearance already happened before the committee voted, so there
    /// is no legal stage left on this side of the decision; the gate's CollateralReview item is where
    /// the security is confirmed still valid. Called by the Application layer once RhshfOffer.Accept()
    /// succeeds, since the offer itself (and its signed-document precondition) lives in a separate
    /// aggregate — the same call site also seeds the pre-deployment checklist.</summary>
    public Result AdvanceToPreDeploymentFromOffer()
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.AwaitingOfferAcceptance)
            return Result.Failure("Case is not awaiting offer acceptance.");

        InternalStage = RhshfInternalStage.PreDeploymentVerification;
        RecordTransition("Offer accepted — pre-deployment verification opened", actorUserId: null, actorLabel: "FAC");
        NotifyStage(actorUserId: null, note: null);
        AddDomainEvent(new RhshfPortalUpdateEvent(Id, RhshfCallbackEventType.OfferAccepted));
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Every corrected-offer transition's action text starts with this; OfferVersion counts them.</summary>
    private const string CorrectedOfferAction = "Corrected offer issued";

    /// <summary>
    /// An issued offer was wrong and a corrected one is being issued in its place — whether the FAC
    /// has accepted it or not yet answered. Either way the case ends up awaiting the FAC's acceptance
    /// of the corrected version, and the wrong one can no longer be accepted. The credit decision —
    /// amount and terms as ratified — is unchanged, so this is not a fresh ratification. Only before
    /// disbursement: once the loan is booked, the accepted terms are what core banking holds, and a
    /// correction there is an amendment, not a reissue. Pre-deployment items already confirmed stay
    /// confirmed; seeding is idempotent per cycle, so re-acceptance does not duplicate them.
    /// </summary>
    public Result ReopenOfferForCorrection(Guid actorUserId, string reason)
    {
        if (Status != RhshfCaseStatus.UnderReview
            || InternalStage is not (RhshfInternalStage.AwaitingOfferAcceptance
                or RhshfInternalStage.PreDeploymentVerification or RhshfInternalStage.Disbursement))
            return Result.Failure("A corrected offer can only be issued once an offer exists and before disbursement.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say what was wrong with the accepted offer.");

        InternalStage = RhshfInternalStage.AwaitingOfferAcceptance;
        RecordTransition($"{CorrectedOfferAction} — awaiting FAC acceptance", actorUserId, note: reason.Trim());
        AddDomainEvent(new RhshfOfferReadyEvent(Id));
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>
    /// What the offer letter would be missing if this case were ratified now — the gaps that make a
    /// letter the borrower cannot reconcile to their EOP. Empty when the offer would be complete.
    /// <para>
    /// No itemised breakdown means a crop-level plan (CRMSQA#2). A service line with no provider means
    /// the letter names no one responsible for a financed service ("To be confirmed"): QA asked that a
    /// new offer not let that through silently.
    /// </para>
    /// </summary>
    public IReadOnlyList<string> OfferDataGaps()
    {
        if (!HasItemisedFinancing)
            return ["No itemised breakdown was received from the portal, so the plan can only be shown at crop level."];

        var gaps = _financingLines
            .Where(l => string.Equals(l.Category, "Services", StringComparison.OrdinalIgnoreCase)
                        && (l.Amount != 0m || l.PackagingExcess != 0m)
                        && string.IsNullOrWhiteSpace(l.ResponsibleParty))
            .Select(l => $"{l.Item} has no provider from the portal, so the letter would show it as \"To be confirmed\".")
            .ToList();

        // The decision is reported to the portal against the EOP's hash, so a hash that does not
        // describe what was received would tie the decision to content nobody here has seen.
        gaps.AddRange(_financingEops
            .Where(e => e.SnapshotHashCheck == RhshfSnapshotHashCheck.Mismatch)
            .Select(e => $"{e.DisplayReference ?? "An EOP"}: the portal's snapshot hash does not match the EOP content received."));

        return gaps;
    }

    /// <summary>
    /// Records that a Final Approver ratified a case despite <see cref="OfferDataGaps"/>, overriding
    /// the block on it. For cases the portal will not correct in time; the gaps and the reason are
    /// kept in the trail so the exception stays visible.
    /// </summary>
    public Result RecordRatificationOverride(Guid actorUserId, string reason)
    {
        var gaps = OfferDataGaps();
        if (gaps.Count == 0)
            return Result.Failure("The offer would be complete; no override is needed.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Give a reason for ratifying with the offer incomplete.");

        RecordTransition("Ratification with an incomplete offer authorised", actorUserId,
            note: $"{reason.Trim()} (Gaps: {string.Join(" ", gaps)})");
        return Result.Success();
    }

    /// <summary>Which offer the FAC is looking at: one per ratification that issued an offer, plus one
    /// per correction. Lets the portal tell a corrected offer from the one already accepted.</summary>
    public int OfferVersion =>
        _ratifications.Count(r => r.Outcome == RhshfRatificationOutcome.Ratified)
        + _statusHistory.Count(h => h.Action.StartsWith(CorrectedOfferAction, StringComparison.Ordinal));

    /// <summary>FAC rejected the offer — a withdrawal, not a bank decision (design doc §6 #10), so
    /// this maps to Cancelled rather than Declined and DecisionOutcome stays null.</summary>
    public Result CancelDueToOfferRejection(string? notes)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.AwaitingOfferAcceptance)
            return Result.Failure("Case is not awaiting offer acceptance.");

        Terminate(RhshfCaseStatus.Cancelled, outcome: null, decidedBy: "FAC", notes: notes,
            action: "Offer rejected by the FAC — case cancelled", actorUserId: null, actorLabel: "FAC");
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>
    /// An administrator takes a case that was only ever test data out of circulation (test cases
    /// submitted to production on 15 Oct 2026). Nothing is deleted: the case becomes Cancelled and is
    /// flagged, and the history row records where it stood, so it could be put back by hand.
    /// <para>
    /// Deliberately not <see cref="Terminate"/>: that raises <see cref="RhshfCaseDecidedEvent"/>, which
    /// emails the FAC, notifies staff and tells the portal. None of that is right for a test case.
    /// A booked loan is refused — core banking holds it, and withdrawing the case would not undo that.
    /// </para>
    /// </summary>
    public Result WithdrawAsTestData(Guid adminUserId, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say why this case is test data.");
        if (IsTestData)
            return Result.Failure("This case has already been withdrawn as test data.");
        if (IsTerminal)
            return Result.Failure($"This case is already closed ({Status}).");
        if (_disbursements.Any(d => d.FineractLoanId is not null))
            return Result.Failure("A loan has been booked in core banking for this case, so it cannot be withdrawn as test data.");

        var wasAt = InternalStage is { } stage ? $"{Status}, {stage}" : Status.ToString();
        Status = RhshfCaseStatus.Cancelled;
        InternalStage = null;
        DecisionOutcome = null;
        DecidedAt = DateTime.UtcNow;
        DecidedBy = "Administrator";
        DecisionNotes = reason.Trim();
        IsTestData = true;
        RecordTransition($"Withdrawn as test data (was {wasAt})", adminUserId, note: reason.Trim());
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>
    /// Sets the season by hand, for a case whose session code named none. Refused once a loan is
    /// booked, since the season has already decided its terms. The caller also refuses it while an
    /// offer is open, so the letter and the season cannot disagree.
    /// </summary>
    public Result SetSeason(RhshfSeason season, Guid userId, string reason)
    {
        if (season == RhshfSeason.Unknown)
            return Result.Failure("Choose the dry or the wet season.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Say how the season was confirmed.");
        if (season == Season)
            return Result.Failure($"This case is already marked {RhshfSeasonReader.Label(season).ToLowerInvariant()}.");
        if (_disbursements.Any(d => d.FineractLoanId is not null))
            return Result.Failure("A loan has been booked for this case, so its season can no longer change.");

        var was = Season;
        Season = season;
        SeasonSetManually = true;
        RecordTransition(
            $"Season set to {RhshfSeasonReader.Label(season).ToLowerInvariant()} by hand (was {RhshfSeasonReader.Label(was).ToLowerInvariant()})",
            userId, note: reason.Trim());
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Startup back-fill for cases received before the season was recorded. Fills an
    /// Unknown season from the session code; never touches one set by hand. Returns whether anything
    /// changed.</summary>
    public bool BackfillSeasonFromSession()
    {
        if (SeasonSetManually || Season != RhshfSeason.Unknown)
            return false;
        var read = RhshfSeasonReader.FromSessionCode(SessionCode);
        if (read == RhshfSeason.Unknown)
            return false;
        Season = read;
        return true;
    }

    /// <summary>That cycle's ratifying Final Approver, if any. A read accessor for the Application
    /// layer's maker-checker exclusion sets; it no longer gates legal clearance, which now runs before
    /// any ratification exists.</summary>
    public Guid? GetCurrentCycleFinalApproverId()
        => _ratifications.Where(r => r.CycleNumber == CurrentCycleNumber)
            .OrderByDescending(r => r.RatifiedAt).FirstOrDefault()?.FinalApproverId;

    /// <summary>Legal cleared the security — hands the case to Risk, the last internal review before
    /// circulation. Called by the Application layer once RhshfLegalClearance.Create() succeeds, since
    /// legal clearance lives in a separate aggregate. Covers both forward outcomes (a clean grant, and
    /// a grant with a documented caveat); the caveat itself rides on the clearance record, which Risk
    /// and then the committee read.</summary>
    public Result AdvanceToRiskReviewFromLegal(Guid? legalOfficerId = null, string? note = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.LegalClearance)
            return Result.Failure("Case is not at the legal clearance stage.");

        InternalStage = RhshfInternalStage.RiskReview;
        RecordTransition("Legal clearance completed — proceeding to risk review", legalOfficerId, note: note);
        NotifyStage(legalOfficerId, note);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Instantiates the active checklist templates onto this cycle — idempotent, skips if
    /// this cycle already has items (mirrors NAMP's seed-on-first-access pattern).</summary>
    public void SeedPreDeploymentChecklist(IEnumerable<RhshfPreDeploymentChecklistTemplate> templates)
    {
        if (_preDeploymentChecklist.Any(i => i.CycleNumber == CurrentCycleNumber))
            return;

        foreach (var template in templates)
            _preDeploymentChecklist.Add(RhshfPreDeploymentChecklistItem.FromTemplate(Id, CurrentCycleNumber, template));
    }

    /// <summary>
    /// The committee approved on the basis that the security would be perfected before disbursement,
    /// so that obligation becomes a mandatory gate item. Without this the deferral would be a note
    /// nobody enforced and the case would sail to disbursement unperfected. Idempotent per cycle, and
    /// safe to call before or after the templates are seeded.
    /// </summary>
    public void AddPerfectionConditionToPreDeploymentChecklist()
    {
        if (_preDeploymentChecklist.Any(i => i.CycleNumber == CurrentCycleNumber && i.Title == PerfectionConditionTitle))
            return;

        _preDeploymentChecklist.Add(RhshfPreDeploymentChecklistItem.FromCommitteeCondition(
            Id, CurrentCycleNumber, PerfectionConditionTitle,
            "The committee approved this facility on the basis that the security would be perfected before " +
            "disbursement. Confirm the instrument is perfected and the evidence is on file.",
            RhshfPreDeploymentVerificationKind.CollateralReview,
            sortOrder: 15));

        UpdatedAt = DateTime.UtcNow;
    }

    public const string PerfectionConditionTitle = "Collateral Perfection Completed (committee condition)";

    /// <summary>Disbursement Officer confirming (or unconfirming) one gate item — only while the case
    /// is actually at PreDeploymentVerification.</summary>
    public Result ConfirmPreDeploymentChecklistItem(Guid itemId, Guid userId, bool? isConfirmed, string? notes)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.PreDeploymentVerification)
            return Result.Failure("Case is not at the pre-deployment verification stage.");

        var item = _preDeploymentChecklist.FirstOrDefault(i => i.Id == itemId && i.CycleNumber == CurrentCycleNumber);
        if (item is null)
            return Result.Failure("Checklist item not found for this cycle.");
        if (!item.IsOfficerConfirmable)
            return Result.Failure("This item is verified automatically from the signed offer documents and can't be confirmed by hand.");

        item.SetConfirmation(userId, isConfirmed, notes);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Re-derives the auto (offer-documents) items for the current cycle from whether the signed
    /// offer package is on file. Called by the Application layer (which owns the offer aggregate) before
    /// completion and on display, so these items always reflect reality rather than a stale tick.</summary>
    public void SyncAutoOfferDocumentItems(bool offerDocumentsOnFile)
    {
        foreach (var item in _preDeploymentChecklist.Where(i =>
                     i.CycleNumber == CurrentCycleNumber && i.Kind == RhshfPreDeploymentVerificationKind.OfferDocuments))
            item.SetAutoSatisfaction(offerDocumentsOnFile);
    }

    /// <summary>Gate cleared — advances to Disbursement. Blocks if any mandatory item for this cycle
    /// is still unconfirmed (mirrors NAMP's CompletePreDeploymentVerification).</summary>
    public Result CompletePreDeploymentVerification(Guid userId, string? note)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.PreDeploymentVerification)
            return Result.Failure("Case is not at the pre-deployment verification stage.");

        var cycleItems = _preDeploymentChecklist.Where(i => i.CycleNumber == CurrentCycleNumber).ToList();
        if (cycleItems.Count == 0)
            return Result.Failure("No checklist items have been recorded for this cycle.");
        if (cycleItems.Any(i => i.BlocksCompletion))
            return Result.Failure("All mandatory checklist items must be confirmed before completing verification.");

        InternalStage = RhshfInternalStage.Disbursement;
        RecordTransition("Pre-deployment verification completed — cleared for disbursement", userId, note: note);
        NotifyStage(userId, note);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Legal Clearance Returned — goes back to the FAC to fix the security it declared.
    /// Legal now runs before the committee, so the old "return to Ratification" target no longer
    /// exists at this point in the flow: the defect is in what the FAC supplied, and the FAC is who
    /// can correct it. Reserved for fixable problems — falsification and the like are a Decline.</summary>
    public Result ReturnToFacFromLegal(RhshfProfilingStage? returnToStage = null, Guid? legalOfficerId = null, string? note = null,
        string? reasonCode = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.LegalClearance)
            return Result.Failure("Case is not at the legal clearance stage.");

        ReturnToFac(returnToStage, "Returned to the FAC at legal clearance", legalOfficerId, note, reasonCode);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Legal Clearance Declined — terminal, same as every other stage's Decline (design doc
    /// §6 #9's timing question applies the same way it does to Phase 7's offer rejection: a negative
    /// terminal outcome is reported immediately, unlike the deferred "Approved" signal).</summary>
    public Result DeclineAtLegalClearance(string? notes, Guid? legalOfficerId = null, string? reasonCode = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.LegalClearance)
            return Result.Failure("Case is not at the legal clearance stage.");

        Decline("CRMS Legal Clearance", notes, "Declined at legal clearance", legalOfficerId, reasonCode);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Disbursement Officer's booking attempt — sixth and final stage (design doc §3.6,
    /// Phase 9). disbursedAmount must equal the ratified ApprovedAmount — checked here regardless of
    /// outcome, since the Application layer always constructs the booking request off ApprovedAmount
    /// and a mismatch means something upstream is wrong, not a legitimate Fineract failure to record.
    /// On Booked: this is the ONLY point that maps external status to Approved (design doc §6 #9 —
    /// deliberately deferred past Ratification/LegalClearance/AwaitingOfferAcceptance, any of which
    /// could still have killed the case). On Failed: recorded for audit/retry, no state change — the
    /// case stays at Disbursement, not regressed to an earlier stage.</summary>
    public Result RecordDisbursementAttempt(
        Guid disbursementOfficerId, decimal disbursedAmount,
        RhshfDisbursementStatus status, long? fineractLoanId, string? fineractLoanAccountNumber, string? failureReason,
        DateOnly? coreBankingDisbursedOn = null)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.Disbursement)
            return Result.Failure("Case is not at the disbursement stage.");
        if (disbursedAmount != ApprovedAmount)
            return Result.Failure("Disbursed amount must equal the ratified approved amount.");

        _disbursements.Add(new RhshfDisbursement(
            Id, CurrentCycleNumber, disbursementOfficerId, disbursedAmount,
            status, fineractLoanId, fineractLoanAccountNumber, failureReason, coreBankingDisbursedOn));

        if (status == RhshfDisbursementStatus.Booked)
        {
            // Active, not the legacy Completed marker — the case now enters live post-disbursement
            // monitoring (Phase 3). Status flips to Approved here and stays there through
            // Active/Closed; that's the credit decision, permanent and unaffected by what happens to
            // InternalStage afterward.
            InternalStage = RhshfInternalStage.Active;
            Status = RhshfCaseStatus.Approved;
            DecisionOutcome = RhshfDecisionOutcome.Approved;
            DecidedAt = DateTime.UtcNow;
            DecidedBy = "CRMS Disbursement";
            DecisionNotes = fineractLoanAccountNumber is not null
                ? $"Booked as Core Banking loan {fineractLoanAccountNumber}."
                : null;
            RecordTransition("Disbursed and booked — loan now active", disbursementOfficerId, note: DecisionNotes);
            AddDomainEvent(new RhshfCaseDecidedEvent(Id));
        }
        else
        {
            // No state change, but a failed booking attempt is exactly the kind of thing someone
            // later asks "why did this sit at disbursement for a week" about.
            RecordTransition("Disbursement attempt failed — case remains at disbursement",
                disbursementOfficerId, note: failureReason);
        }

        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    // ── Directors / shareholders (Phase B) ────────────────────────────────

    /// <summary>Records the CAC company profile fetched from SmartComply.</summary>
    public void SetCacCompanyProfile(
        string? status, string? entityType, string? registrationDate, string? natureOfBusiness,
        decimal? shareCapital, long? companyId, string? address, string? city, string? state, string? rawJson)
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
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Finds an existing CAC-sourced director by CAC id (or, when CAC supplied no id, by name).
    /// Manually-added directors are never matched — a CAC refresh must not absorb or overwrite them.
    /// </summary>
    public RhshfDirector? FindCacDirector(long? cacDirectorId, string fullName) =>
        _directors.FirstOrDefault(d =>
            d.SourcedFromCac &&
            ((cacDirectorId.HasValue && d.CacDirectorId == cacDirectorId) ||
             (!cacDirectorId.HasValue && string.Equals(d.FullName, fullName, StringComparison.OrdinalIgnoreCase))));

    /// <summary>
    /// Takes on the portal's itemised breakdown and checks it reconciles. On failure every row and
    /// total it added is taken off again, so a rejected breakdown leaves the case exactly as it was —
    /// which matters when it arrives late, on a case already in review.
    /// </summary>
    private Result ApplyFinancing(RhshfFinancingInput financing)
    {
        foreach (var line in financing.InputLines)
            _financingLines.Add(new RhshfFinancingLine(
                Id, line.EopId, line.Crop, line.Item, line.Category, line.SpecificInput,
                line.Supplier, line.QuantityPerFarmer, line.Unit, line.UnitPrice, line.Basis,
                line.Farmers, line.Amount, line.PackagingExcess, line.InLoan, line.Detail));

        foreach (var charge in financing.Charges)
            _financingCharges.Add(new RhshfFinancingCharge(
                Id, charge.Code, charge.Label, charge.Rate, charge.RateBasis, charge.Amount, charge.InLoan));

        foreach (var eop in financing.Eops ?? [])
            _financingEops.Add(new RhshfFinancingEop(Id, eop));

        FinancingInputsTotal = financing.InputsTotal;
        FinancingPackagingExcessTotal = financing.PackagingExcessTotal;
        FinancingChargesTotal = financing.ChargesTotal;
        ApprovedEopTotal = financing.ApprovedEopTotal;
        FinancedLoanAmount = financing.LoanAmount;
        ExcludedFromLoan = financing.ExcludedFromLoan;
        SetPortalFarmerCounts(financing.FarmerCounts);

        var reconciliation = CheckFinancingReconciles(TotalEopValue);
        if (reconciliation.IsSuccess)
            return reconciliation;

        _financingLines.Clear();
        _financingCharges.Clear();
        _financingEops.Clear();
        FinancingInputsTotal = FinancingPackagingExcessTotal = FinancingChargesTotal = null;
        ApprovedEopTotal = FinancedLoanAmount = ExcludedFromLoan = null;
        SetPortalFarmerCounts(null);
        return reconciliation;
    }

    private void SetPortalFarmerCounts(RhshfPortalFarmerCounts? counts)
    {
        var basis = counts?.Basis?.Trim();
        PortalFinancedFarmerCount = counts?.Financed;
        PortalFinancedFarmerCountBasis = string.IsNullOrEmpty(basis) ? null : basis.Length > 50 ? basis[..50] : basis;
        PortalDistinctFinancedFarmerCount = counts?.Distinct;
    }

    /// <summary>
    /// Gives a case whose breakdown arrived before these were stored the portal's farmer counts and
    /// each line's read-only detail, from the submission the portal actually sent (kept verbatim).
    /// A stored line is paired with the sent line it is the same as; nothing already held is
    /// overwritten, and a line with no partner is left as it is. Returns whether anything changed.
    /// </summary>
    public bool BackfillPortalDetail(RhshfFinancingInput sent)
    {
        var changed = false;
        if (PortalFinancedFarmerCount is null && PortalFinancedFarmerCountBasis is null && PortalDistinctFinancedFarmerCount is null
            && sent.FarmerCounts is { IsEmpty: false } counts)
        {
            SetPortalFarmerCounts(counts);
            changed = true;
        }

        var unpaired = sent.InputLines
            .Select(l => (Line: new RhshfFinancingLine(
                Id, l.EopId, l.Crop, l.Item, l.Category, l.SpecificInput, l.Supplier, l.QuantityPerFarmer,
                l.Unit, l.UnitPrice, l.Basis, l.Farmers, l.Amount, l.PackagingExcess, l.InLoan), l.Detail))
            .Where(p => p.Detail is not null)
            .ToList();
        foreach (var held in _financingLines.Where(l => l.LacksReadOnlyDetail))
        {
            var match = unpaired.FindIndex(p => held.IsSameLineAs(p.Line));
            if (match < 0)
                continue;
            changed |= held.FillReadOnlyDetail(unpaired[match].Detail!);
            unpaired.RemoveAt(match);
        }

        return changed;
    }

    /// <summary>
    /// Takes a breakdown the portal sends after the case already exists. A repeat submission used to
    /// be answered with the existing case and its payload ignored, so a case created before the
    /// portal sent the breakdown could never get one — and since an offer is now refused without one,
    /// such a case would be stuck.
    /// <para>
    /// Only while no breakdown is on the case (one already received is never replaced: it may be the
    /// basis of an offer) and only until the FAC has accepted an offer, after which the terms are
    /// fixed and a different breakdown is an amendment, not a late arrival.
    /// </para>
    /// </summary>
    public Result AttachLateFinancing(RhshfFinancingInput financing) =>
        AttachFinancing(financing, "Itemised breakdown received from the portal", "Portal");

    /// <summary>
    /// Takes the breakdown that was in the portal's own submission but never stored on the case — two
    /// cases received the day the portal started sending it. Read from the stored submission exactly
    /// as sent, under the same conditions and reconciliation checks as a breakdown the portal sends
    /// late, and recorded in the case's history as taken from the stored submission.
    /// </summary>
    public Result AttachStoredFinancing(RhshfFinancingInput financing) =>
        AttachFinancing(financing, "Itemised breakdown taken from the portal's stored submission", "System");

    private Result AttachFinancing(RhshfFinancingInput financing, string action, string actorLabel)
    {
        if (!CanTakeLateFinancing)
            return Result.Failure("This case already has a breakdown, or its offer has been accepted or the case is closed.");

        var applied = ApplyFinancing(financing);
        if (applied.IsFailure)
            return applied;

        RecordTransition(action, actorUserId: null, actorLabel: actorLabel);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>
    /// The EOPs in a repeat submission that differ from the ones this case holds, judged by the
    /// portal's snapshot hash: v2 where both sides have it, otherwise v1. An EOP added or dropped
    /// counts as changed. Empty when the case holds no EOPs yet, or when neither side carries a hash to
    /// compare, since a change could not be told from a retry.
    /// <para>
    /// The CRMS never replaces a breakdown it holds, so without this an amended EOP sent for an
    /// existing case was silently ignored, and the portal could take the existing decision as covering
    /// it (CRMSQA#3 contract point 4).
    /// </para>
    /// </summary>
    public IReadOnlyList<string> ChangedEops(IReadOnlyList<RhshfFinancingEopInput> incoming)
    {
        if (_financingEops.Count == 0)
            return [];
        if (!incoming.Any(e => e.SnapshotHash is not null || e.SnapshotHashV2 is not null))
            return [];

        static string Name(Guid? id, string? reference) => reference ?? id?.ToString() ?? "An EOP without an id";

        var changed = new List<string>();
        foreach (var held in _financingEops)
        {
            var match = incoming.FirstOrDefault(e => e.EopId == held.EopId);
            if (match is null)
            {
                changed.Add(Name(held.EopId, held.EopReference));
                continue;
            }

            if (SameHash(held, match) == false)
                changed.Add(Name(held.EopId, held.EopReference));
        }

        changed.AddRange(incoming
            .Where(e => _financingEops.All(h => h.EopId != e.EopId))
            .Select(e => Name(e.EopId, e.EopReference)));
        return changed;
    }

    /// <summary>Whether an incoming EOP has the content of the one held, judged by the portal's hash: v2
    /// where both sides have it, otherwise v1. Null when the held EOP predates hashes, so there is
    /// nothing to compare against; false when the portal dropped a hash it sent before.</summary>
    private static bool? SameHash(RhshfFinancingEop held, RhshfFinancingEopInput match)
        => held.SnapshotHashV2 is not null && match.SnapshotHashV2 is not null
            ? string.Equals(held.SnapshotHashV2, match.SnapshotHashV2.Trim(), StringComparison.OrdinalIgnoreCase)
            : held.SnapshotHash is not null && match.SnapshotHash is not null
                ? string.Equals(held.SnapshotHash, match.SnapshotHash.Trim(), StringComparison.OrdinalIgnoreCase)
                : held.SnapshotHash is null && held.SnapshotHashV2 is null
                    ? null
                    : false;

    // ── EOP amendments (CRMSQA#3) ──────────────────────────────────────────

    private const string EopsAmendedAction = "EOP amended by the portal";

    /// <summary>Where an amended case's new review may start. Later stages need records of the new
    /// cycle that only these stages create.</summary>
    public static readonly IReadOnlyList<RhshfInternalStage> AmendmentRestartStages =
        [RhshfInternalStage.Appraisal, RhshfInternalStage.LegalClearance];

    /// <summary>The loan exists in core banking: the terms are what it holds, so the case can no
    /// longer be amended.</summary>
    public bool IsBooked =>
        _disbursements.Any(d => d.FineractLoanId is not null)
        || InternalStage is RhshfInternalStage.Completed or RhshfInternalStage.Active or RhshfInternalStage.Closed;

    public bool HasAmendment(Guid submissionId) => _amendments.Any(a => a.SubmissionId == submissionId);

    /// <summary>The amendment the current review cycle (or, with the FAC, the next one) is reviewing.</summary>
    public RhshfEopAmendment? CurrentCycleAmendment
    {
        get
        {
            var cycle = CurrentStage is not null ? ProfilingTargetCycleNumber : CurrentCycleNumber;
            return _amendments.Where(a => a.CycleNumber == cycle).MaxBy(a => a.AmendedAt);
        }
    }

    /// <summary>
    /// Checks an amendment's EOPs against the ones held and says which changed. Every EOP on the case
    /// must be listed with a hash. An unchanged one keeps its revision; a changed one needs a higher
    /// revision. An EOP not on the case is an addition. Refused when nothing differs.
    /// </summary>
    public Result<IReadOnlyList<RhshfEopRevisionChange>> CompareAmendedEops(IReadOnlyList<RhshfFinancingEopInput> incoming)
    {
        static string Name(Guid? id, string? reference) => reference ?? id?.ToString() ?? "An EOP without an id";
        var problems = new List<string>();
        var changes = new List<RhshfEopRevisionChange>();

        if (incoming.Any(e => e.EopId is null))
            problems.Add("Every EOP in an amendment needs its eopId.");
        foreach (var repeated in incoming.Where(e => e.EopId is not null).GroupBy(e => e.EopId).Where(g => g.Count() > 1))
            problems.Add($"{Name(repeated.Key, repeated.First().EopReference)} is listed more than once.");
        foreach (var unhashed in incoming.Where(e => string.IsNullOrWhiteSpace(e.SnapshotHash) && string.IsNullOrWhiteSpace(e.SnapshotHashV2)))
            problems.Add($"{Name(unhashed.EopId, unhashed.EopReference)} has no snapshot hash; an amendment needs one for every EOP.");

        foreach (var held in _financingEops.Where(h => h.EopId is not null))
        {
            var name = Name(held.EopId, held.EopReference);
            var match = incoming.FirstOrDefault(e => e.EopId == held.EopId);
            if (match is null)
            {
                problems.Add($"{name} is on the case but not in the amendment. Every EOP on the case must be listed.");
                continue;
            }

            var same = SameHash(held, match);
            var changed = same is { } sameContent
                ? !sameContent
                : match.EopRevision is not null && held.EopRevision is not null && match.EopRevision != held.EopRevision;
            if (same is null && (match.EopRevision is null || held.EopRevision is null))
                problems.Add($"{name} was received before hashes were sent, so it can only be compared by revision, and the revision is missing.");
            else if (changed is false && match.EopRevision != held.EopRevision)
                problems.Add($"{name} is unchanged, so it must keep revision {held.EopRevision?.ToString() ?? "(none)"}, not {match.EopRevision?.ToString() ?? "(none)"}.");
            else if (changed is true && (match.EopRevision is null || (held.EopRevision is not null && match.EopRevision <= held.EopRevision)))
                problems.Add($"{name} has changed, so its revision must be higher than {held.EopRevision?.ToString() ?? "the one held"}.");
            else if (changed is true)
                changes.Add(new RhshfEopRevisionChange(held.EopId!.Value, match.EopReference ?? held.EopReference, held.EopRevision, match.EopRevision, Added: false));
        }

        foreach (var added in incoming.Where(e => e.EopId is not null && _financingEops.All(h => h.EopId != e.EopId)))
            changes.Add(new RhshfEopRevisionChange(added.EopId!.Value, added.EopReference, null, added.EopRevision, Added: true));

        if (problems.Count == 0 && changes.Count == 0)
            problems.Add("No EOP in the amendment differs from the version the CRMS holds.");
        return problems.Count > 0
            ? Result.Failure<IReadOnlyList<RhshfEopRevisionChange>>(string.Join(" ", problems))
            : Result.Success<IReadOnlyList<RhshfEopRevisionChange>>(changes);
    }

    /// <summary>
    /// Takes the portal's amended EOPs in place of the ones held (CRMSQA#3). The replaced breakdown is
    /// kept on the amendment record, so anything decided earlier stays readable against it. A case in
    /// review starts a new review cycle at <paramref name="restartAt"/>, so every stage looks at the
    /// amended EOPs; its farm plan comes with it. A case with the FAC just takes the new breakdown and
    /// is reviewed when the FAC resubmits. Refused once the case is closed or the loan is booked.
    /// The caller supersedes any open offer and carries the collateral into the new cycle.
    /// </summary>
    public Result<RhshfEopAmendment> AmendEops(
        Guid submissionId, RhshfFinancingInput financing, decimal totalEopValue, int? farmerCount,
        IReadOnlyList<RhshfEopLineInput>? eopLines, RhshfInternalStage restartAt, string rawPayload)
    {
        if (IsTerminal)
            return Result.Failure<RhshfEopAmendment>(
                $"{Reference} is closed ({Status}), so it cannot be amended. Send a new submission without amendsReference.");
        if (IsBooked)
            return Result.Failure<RhshfEopAmendment>(
                $"The loan on {Reference} has been booked, so it cannot be amended. A change now needs a new facility.");
        if (!AmendmentRestartStages.Contains(restartAt))
            return Result.Failure<RhshfEopAmendment>($"An amended case cannot restart at {restartAt}.");
        if (financing.Eops is not { Count: > 0 } incomingEops)
            return Result.Failure<RhshfEopAmendment>("An amendment must carry the EOP summaries (financing.eops).");

        var compared = CompareAmendedEops(incomingEops);
        if (compared.IsFailure)
            return Result.Failure<RhshfEopAmendment>(compared.Error);

        var previousBreakdown = SnapshotBreakdown();
        var previousTotal = TotalEopValue;
        var previousFarmers = FarmerCount;
        List<RhshfFinancingLine> oldLines = [.. _financingLines];
        List<RhshfFinancingCharge> oldCharges = [.. _financingCharges];
        List<RhshfFinancingEop> oldEops = [.. _financingEops];
        var oldTotals = (FinancingInputsTotal, FinancingPackagingExcessTotal, FinancingChargesTotal,
            ApprovedEopTotal, FinancedLoanAmount, ExcludedFromLoan);
        var oldCounts = new RhshfPortalFarmerCounts(
            PortalFinancedFarmerCount, PortalFinancedFarmerCountBasis, PortalDistinctFinancedFarmerCount);

        _financingLines.Clear();
        _financingCharges.Clear();
        _financingEops.Clear();
        TotalEopValue = totalEopValue;
        FarmerCount = farmerCount;
        var applied = ApplyFinancing(financing);
        if (applied.IsFailure)
        {
            // Left exactly as it was: a refused amendment changes nothing.
            _financingLines.Clear(); _financingLines.AddRange(oldLines);
            _financingCharges.Clear(); _financingCharges.AddRange(oldCharges);
            _financingEops.Clear(); _financingEops.AddRange(oldEops);
            (FinancingInputsTotal, FinancingPackagingExcessTotal, FinancingChargesTotal,
                ApprovedEopTotal, FinancedLoanAmount, ExcludedFromLoan) = oldTotals;
            SetPortalFarmerCounts(oldCounts);
            TotalEopValue = previousTotal;
            FarmerCount = previousFarmers;
            return Result.Failure<RhshfEopAmendment>(applied.Error);
        }

        if (eopLines is { Count: > 0 })
        {
            _eopLines.Clear();
            foreach (var line in eopLines)
                _eopLines.Add(new RhshfEopLine(
                    Id, line.Commodity, line.QuantityKg, line.UnitPricePerKg, line.LineValue,
                    line.Supplier, line.Product, line.UnitOfMeasurement));
        }

        var replacedCycle = CurrentCycleNumber;
        var inReview = Status == RhshfCaseStatus.UnderReview;
        if (inReview)
        {
            CurrentCycleNumber++;
            InternalStage = restartAt;
            ApprovedAmount = null;
            CopyFarmPlans(replacedCycle, CurrentCycleNumber);
        }

        var amendment = new RhshfEopAmendment(
            Id, submissionId, inReview ? CurrentCycleNumber : ProfilingTargetCycleNumber, replacedCycle,
            previousTotal, totalEopValue, compared.Value, previousBreakdown, rawPayload);
        _amendments.Add(amendment);

        var note = string.Join("; ", compared.Value.Select(c => c.Describe()))
                   + (previousTotal != totalEopValue ? $". Total EOP value {previousTotal:N2} to {totalEopValue:N2}." : ".");
        RecordTransition(
            inReview
                ? $"{EopsAmendedAction}: new review from {(restartAt == RhshfInternalStage.Appraisal ? "appraisal" : "legal clearance")}"
                : $"{EopsAmendedAction} while the case is with the FAC",
            actorUserId: null, actorLabel: "Portal", note: note);

        // The portal hears of it as a resubmission; the update's amendment block says it was one.
        if (inReview)
            AddDomainEvent(new RhshfPortalUpdateEvent(Id, RhshfCallbackEventType.CorrectionSubmitted));
        AddDomainEvent(new RhshfEopsAmendedEvent(Id, amendment.Id));
        UpdatedAt = DateTime.UtcNow;
        return Result.Success(amendment);
    }

    /// <summary>The breakdown as held now, with the hashes and revisions anything decided on it was
    /// decided against.</summary>
    private string SnapshotBreakdown() => JsonSerializer.Serialize(new
    {
        cycleNumber = CurrentCycleNumber,
        totalEopValue = TotalEopValue,
        farmerCount = FarmerCount,
        approvedAmount = ApprovedAmount,
        inputsTotal = FinancingInputsTotal,
        packagingExcessTotal = FinancingPackagingExcessTotal,
        chargesTotal = FinancingChargesTotal,
        approvedEopTotal = ApprovedEopTotal,
        loanAmount = FinancedLoanAmount,
        excludedFromLoan = ExcludedFromLoan,
        eops = _financingEops.Select(e => new
        {
            e.EopId, e.EopReference, e.EopRevision, e.EopApprovedAt, e.Crop, e.State, e.Farmers,
            e.Inputs, e.PackagingExcess, e.Insurance, e.WorkingCapital, e.TechServicesFee, e.ApprovedTotal, e.LoanAmount,
            e.SnapshotHash, e.SnapshotHashScheme, e.SnapshotHashV2, e.SnapshotHashV2Scheme,
            SnapshotHashCheck = e.SnapshotHashCheck.ToString(),
        }),
        lines = _financingLines.Select(l => new
        {
            l.EopId, l.Crop, l.Item, l.Category, l.SpecificInput, l.Supplier, l.QuantityPerFarmer, l.Unit,
            l.UnitPrice, l.Basis, l.Farmers, l.Amount, l.PackagingExcess, l.InLoan,
            l.PriceVersionId, l.ProviderId, l.ProviderAssignmentId, l.ProviderRate, l.ProviderRateVersion,
        }),
        charges = _financingCharges.Select(c => new { c.Code, c.Label, c.Rate, c.RateBasis, c.Amount, c.InLoan }),
        eopLines = _eopLines.Select(l => new { l.Commodity, l.QuantityKg, l.UnitPricePerKg, l.LineValue }),
    });

    /// <summary>Whether <see cref="AttachLateFinancing"/> would consider a breakdown at all.</summary>
    public bool CanTakeLateFinancing =>
        !HasItemisedFinancing
        && Status is not (RhshfCaseStatus.Approved or RhshfCaseStatus.Declined or RhshfCaseStatus.Cancelled or RhshfCaseStatus.Expired)
        && InternalStage is not (RhshfInternalStage.PreDeploymentVerification or RhshfInternalStage.Disbursement
            or RhshfInternalStage.Active or RhshfInternalStage.Closed);

    /// <summary>
    /// Fills in the per-EOP summary for a case whose breakdown arrived before CRMS stored it. Read
    /// from the submission the portal actually sent (kept verbatim), so nothing is reconstructed or
    /// inferred. Only when none is held, and only if it reconciles — otherwise left empty, which the
    /// offer letter handles by printing the lines without per-EOP subtotals.
    /// </summary>
    public Result BackfillFinancingEops(IReadOnlyList<RhshfFinancingEopInput> eops)
    {
        if (_financingEops.Count > 0 || !HasItemisedFinancing || eops.Count == 0)
            return Result.Failure("Nothing to back-fill.");

        foreach (var eop in eops)
            _financingEops.Add(new RhshfFinancingEop(Id, eop));

        var reconciliation = CheckEopSummariesReconcile();
        if (reconciliation.IsFailure)
            _financingEops.Clear();
        return reconciliation;
    }

    /// <summary>
    /// Rule 4, ours rather than the portal's: each EOP's summary must agree with its own lines and
    /// add up, and the EOPs together must make the approved total. The letter prints a schedule per
    /// EOP from these figures; if they did not agree with the lines beneath them, the borrower would
    /// be signing a schedule whose subtotal is not the sum of its rows.
    /// </summary>
    private Result CheckEopSummariesReconcile()
    {
        const decimal tolerance = 0.01m;
        if (_financingEops.Count == 0)
            return Result.Success();

        foreach (var eop in _financingEops)
        {
            var label = $"EOP {eop.Crop ?? eop.EopId?.ToString() ?? "(unnamed)"}";
            var parts = eop.Inputs + eop.PackagingExcess + eop.Insurance + eop.WorkingCapital + eop.TechServicesFee;
            if (Math.Abs(parts - eop.ApprovedTotal) > tolerance)
                return Result.Failure(
                    $"Financing does not reconcile (rule 4): {label} components total {parts:N2}, but its " +
                    $"approved total is {eop.ApprovedTotal:N2}.");

            var lines = _financingLines.Where(l => l.EopId == eop.EopId).ToList();
            if (lines.Count > 0)
            {
                var lineInputs = lines.Sum(l => l.Amount);
                var lineExcess = lines.Sum(l => l.PackagingExcess);
                if (Math.Abs(lineInputs - eop.Inputs) > tolerance || Math.Abs(lineExcess - eop.PackagingExcess) > tolerance)
                    return Result.Failure(
                        $"Financing does not reconcile (rule 4): {label} states inputs {eop.Inputs:N2} and packaging " +
                        $"excess {eop.PackagingExcess:N2}, but its lines total {lineInputs:N2} and {lineExcess:N2}.");
            }
        }

        var eopTotal = _financingEops.Sum(e => e.ApprovedTotal);
        var approvedTotal = ApprovedEopTotal ?? TotalEopValue;
        if (Math.Abs(eopTotal - approvedTotal) > tolerance)
            return Result.Failure(
                $"Financing does not reconcile (rule 4): the EOPs total {eopTotal:N2}, but the approved EOP " +
                $"total is {approvedTotal:N2}.");

        return Result.Success();
    }

    /// <summary>
    /// The portal's reconciliation rules 1 to 3, re-checked here on receipt at its request.
    /// <para>
    /// The portal refuses to send a case that fails them, so this is a second pair of eyes rather
    /// than the only one — and that is the point: the approved EOP, this offer letter and the core
    /// banking booking have to describe one financing structure, with nothing financed also deducted
    /// as a charge. A breakdown that does not balance would put an implementation plan in front of a
    /// borrower that does not add up to the amount they are signing for.
    /// </para>
    /// <para>
    /// Tolerance is one kobo. The portal rounds supplier-pack unit prices down and rounds the
    /// per-farmer charges before multiplying out, so two systems will not always agree on the last
    /// kobo — but a naira apart is a real disagreement.
    /// </para>
    /// </summary>
    private Result CheckFinancingReconciles(decimal totalEopValue)
    {
        const decimal tolerance = 0.01m;

        // Rule 1: inputs + packaging excess + charges = approved EOP total. Summed from the rows
        // rather than trusting the portal's own totals — agreeing with itself is not the check.
        var lineAmounts = _financingLines.Sum(l => l.Amount);
        var packagingExcess = _financingLines.Sum(l => l.PackagingExcess);
        var chargeAmounts = _financingCharges.Sum(c => c.Amount);
        var breakdown = lineAmounts + packagingExcess + chargeAmounts;
        var approvedTotal = ApprovedEopTotal ?? totalEopValue;

        if (Math.Abs(approvedTotal - breakdown) > tolerance)
            return Result.Failure(
                $"Financing does not reconcile (rule 1): input lines {lineAmounts:N2} plus packaging excess " +
                $"{packagingExcess:N2} plus charges {chargeAmounts:N2} total {breakdown:N2}, but the approved " +
                $"EOP total is {approvedTotal:N2} (difference {Math.Abs(approvedTotal - breakdown):N2}).");

        // Rule 2: the rows flagged as financed sum to the loan amount. Everything is financed today,
        // so this is the rule that will catch the first case where it is not.
        var financed = _financingLines.Where(l => l.InLoan).Sum(l => l.Amount + l.PackagingExcess)
                       + _financingCharges.Where(c => c.InLoan).Sum(c => c.Amount);
        var loanAmount = FinancedLoanAmount ?? totalEopValue;

        if (Math.Abs(loanAmount - financed) > tolerance)
            return Result.Failure(
                $"Financing does not reconcile (rule 2): the rows marked as financed total {financed:N2}, " +
                $"but the loan amount is {loanAmount:N2} (difference {Math.Abs(loanAmount - financed):N2}).");

        // Rule 3: the loan amount is the figure CRMS profiles and approves. If these ever diverge,
        // the case would be approved for one amount and the letter printed from another.
        if (Math.Abs(loanAmount - totalEopValue) > tolerance)
            return Result.Failure(
                $"Financing does not reconcile (rule 3): the loan amount is {loanAmount:N2}, but the " +
                $"submitted EOP value is {totalEopValue:N2} (difference {Math.Abs(loanAmount - totalEopValue):N2}).");

        return CheckEopSummariesReconcile();
    }

    /// <summary>
    /// Total shareholding declared across every director/shareholder on the case. Nulls count as
    /// nothing — an unstated holding is unknown, not zero, which is exactly why this total is
    /// advisory below 100% (see <see cref="IsShareholdingOverAllocated"/>).
    /// </summary>
    public decimal DeclaredShareholdingTotal =>
        _directors.Sum(d => d.ShareholdingPercent ?? 0m);

    /// <summary>
    /// Headroom left before the declared total would exceed 100%, optionally ignoring one director —
    /// pass the id of the row being edited, or its own current holding counts against it and
    /// lowering 60% to 55% would be refused against itself. Never negative: an already
    /// over-allocated case (imported from core banking) reports no headroom rather than a negative.
    /// </summary>
    public decimal RemainingShareholding(Guid? excludingDirectorId = null)
    {
        var allocated = _directors
            .Where(d => excludingDirectorId is null || d.Id != excludingDirectorId)
            .Sum(d => d.ShareholdingPercent ?? 0m);
        return Math.Max(0m, 100m - allocated);
    }

    /// <summary>True when the declared total is already past 100% — only reachable through an
    /// import, since both human-driven paths refuse it. Blocks submission rather than the import
    /// itself.</summary>
    public bool IsShareholdingOverAllocated => DeclaredShareholdingTotal > 100m;

    /// <summary>
    /// Adds a director whose declared holding must fit inside what is left of 100%.
    /// <para>
    /// Deliberately NOT the path used by the CAC and core-banking imports — see
    /// <see cref="ImportDirector"/>. The cap belongs on the paths a person drives, where there is
    /// someone to correct the number; failing an import halfway would leave a partial director list
    /// and no way forward.
    /// </para>
    /// </summary>
    public Result AddDeclaredDirector(RhshfDirector director)
    {
        var check = CheckShareholdingFits(director.ShareholdingPercent, excludingDirectorId: null);
        if (check.IsFailure)
            return check;

        _directors.Add(director);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>
    /// Adds a director from an external record (CAC, or the Bank of Agriculture's own register).
    /// Uncapped on purpose: rejecting the bank's data at the door would strand the import, so an
    /// over-allocated total is allowed in and blocks submission instead, where the FAC can see the
    /// figure and fix it.
    /// </summary>
    public void ImportDirector(RhshfDirector director)
    {
        _directors.Add(director);
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Changes one director's declared holding, keeping the case's total within 100%. Lives on the
    /// aggregate because a single director cannot see its siblings' holdings — the whole reason the
    /// old per-director 0-100 check let 60% + 50% through.
    /// </summary>
    public Result UpdateDirectorShareholding(Guid directorId, decimal? shareholdingPercent)
    {
        var director = _directors.FirstOrDefault(d => d.Id == directorId);
        if (director is null)
            return Result.Failure("Director not found on this case.");

        var check = CheckShareholdingFits(shareholdingPercent, excludingDirectorId: directorId);
        if (check.IsFailure)
            return check;

        var result = director.UpdateShareholding(shareholdingPercent);
        if (result.IsFailure)
            return result;

        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>States the arithmetic in the failure: a bare "cannot exceed 100%" leaves the user
    /// guessing which of several directors to change and by how much.</summary>
    private Result CheckShareholdingFits(decimal? proposedPercent, Guid? excludingDirectorId)
    {
        if (!proposedPercent.HasValue)
            return Result.Success();

        var allocatedElsewhere = _directors
            .Where(d => excludingDirectorId is null || d.Id != excludingDirectorId)
            .Sum(d => d.ShareholdingPercent ?? 0m);

        if (allocatedElsewhere + proposedPercent.Value <= 100m)
            return Result.Success();

        return Result.Failure(
            $"Declared shareholding would total {allocatedElsewhere + proposedPercent.Value:0.##}%. " +
            $"The other directors already account for {allocatedElsewhere:0.##}%, so this one cannot exceed " +
            $"{Math.Max(0m, 100m - allocatedElsewhere):0.##}%.");
    }

    public Result RemoveDirector(Guid directorId)
    {
        var director = _directors.FirstOrDefault(d => d.Id == directorId);
        if (director is null)
            return Result.Failure("Director not found.");

        // Staff may not delete what the FAC declared — that would let an officer quietly remove a
        // submitted director (manipulation). Removable: CAC/stale rows left over from the old merging
        // behaviour, and the officer's own manual additions. FAC-declared rows are protected.
        if (director.DeclaredByFac)
            return Result.Failure("Directors declared by the FAC cannot be removed by staff.");

        _directors.Remove(director);
        _supportingDocuments.RemoveAll(d => d.DirectorId == directorId);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Drops CAC-sourced directors that a newer CAC response no longer lists, keeping every
    /// manually-added one. Mirrors FetchNampCacDetailsCommand's prune step.</summary>
    public void PruneCacDirectorsNotIn(IEnumerable<Guid> keepIds)
    {
        var keep = keepIds.ToHashSet();
        var pruned = _directors.Where(d => d.SourcedFromCac && !keep.Contains(d.Id)).Select(d => d.Id).ToHashSet();
        _directors.RemoveAll(d => pruned.Contains(d.Id));
        _supportingDocuments.RemoveAll(d => d.DirectorId.HasValue && pruned.Contains(d.DirectorId.Value));
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Directors with a usable BVN — the subject list for per-director bureau checks.
    /// A method, not a property: an IReadOnlyList&lt;RhshfDirector&gt; property reads to EF Core as a
    /// second navigation to the same entity and makes it invent a shadow FK column.</summary>
    public IReadOnlyList<RhshfDirector> GetDirectorsWithBvn() =>
        _directors.Where(d => !string.IsNullOrWhiteSpace(d.Bvn)).ToList();

    // ── Farm plans & financial appraisal (Phase C) ────────────────────────

    /// <summary>Farm plans for the cycle currently under review.</summary>
    public IReadOnlyList<RhshfFarmPlan> GetCurrentCycleFarmPlans() =>
        _farmPlans.Where(p => p.CycleNumber == CurrentCycleNumber).ToList();

    /// <summary>Farm plans for whichever cycle is currently being worked on — the in-flight
    /// profiling cycle when the FAC is filling the form, the review cycle once submitted.</summary>
    public IReadOnlyList<RhshfFarmPlan> GetTargetCycleFarmPlans() =>
        _farmPlans.Where(p => p.CycleNumber == ProfilingTargetCycleNumber).ToList();

    /// <summary>FAC-side farm plan capture during profiling, gated to the EOP Review stage where the
    /// production assumptions naturally sit alongside the input package they justify.</summary>
    public Result AddFarmPlanDuringProfiling(string crop, decimal hectares, decimal yieldPerHa, decimal pricePerKg)
    {
        if (CurrentStage != RhshfProfilingStage.EopReview)
            return Result.Failure("The farm plan can only be edited on the EOP review stage.");

        var planResult = RhshfFarmPlan.Create(
            Id, ProfilingTargetCycleNumber, crop, hectares, yieldPerHa, pricePerKg, FacId);
        if (planResult.IsFailure)
            return Result.Failure(planResult.Error);

        if (_farmPlans.Any(p => p.CycleNumber == ProfilingTargetCycleNumber
                                && string.Equals(p.Crop, crop.Trim(), StringComparison.OrdinalIgnoreCase)))
            return Result.Failure($"A farm plan for '{crop.Trim()}' already exists — edit it instead.");

        _farmPlans.Add(planResult.Value);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    public Result RemoveFarmPlanDuringProfiling(Guid planId)
    {
        if (CurrentStage != RhshfProfilingStage.EopReview)
            return Result.Failure("The farm plan can only be edited on the EOP review stage.");

        var plan = _farmPlans.FirstOrDefault(p => p.Id == planId && p.CycleNumber == ProfilingTargetCycleNumber);
        if (plan is null)
            return Result.Failure("Farm plan not found.");

        _farmPlans.Remove(plan);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>This cycle's financial appraisal, if one has been saved.</summary>
    public RhshfFinancialAppraisalReport? GetCurrentCycleFinancialAppraisal() =>
        _financialAppraisals.FirstOrDefault(r => r.CycleNumber == CurrentCycleNumber);

    public Result AddFarmPlan(RhshfFarmPlan plan)
    {
        if (_farmPlans.Any(p => p.CycleNumber == CurrentCycleNumber
                                && string.Equals(p.Crop, plan.Crop, StringComparison.OrdinalIgnoreCase)))
            return Result.Failure($"A farm plan for '{plan.Crop}' already exists in this cycle — edit it instead.");

        _farmPlans.Add(plan);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    public Result UpdateFarmPlan(Guid planId, decimal hectares, decimal expectedYieldKgPerHectare, decimal expectedPricePerKg)
    {
        var plan = _farmPlans.FirstOrDefault(p => p.Id == planId && p.CycleNumber == CurrentCycleNumber);
        if (plan is null)
            return Result.Failure("Farm plan not found for this cycle.");

        var result = plan.Update(hectares, expectedYieldKgPerHectare, expectedPricePerKg);
        if (result.IsFailure) return result;

        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    public Result RemoveFarmPlan(Guid planId)
    {
        var plan = _farmPlans.FirstOrDefault(p => p.Id == planId && p.CycleNumber == CurrentCycleNumber);
        if (plan is null)
            return Result.Failure("Farm plan not found for this cycle.");

        _farmPlans.Remove(plan);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>
    /// Saves (or re-saves) this cycle's financial appraisal. The financed input cost is always the
    /// amount under review (the recommended loan, else the EOP total) — it is not an officer-entered figure, so it cannot drift from the
    /// facility actually being approved.
    /// </summary>
    public Result SaveFinancialAppraisal(
        Guid preparedByUserId, RhshfAppraisalAssumptions assumptions,
        RhshfAppraisalThresholds thresholds, RhshfCreditRecommendation recommendation,
        string? summaryNotes, string? overrideJustification)
    {
        if (Status != RhshfCaseStatus.UnderReview || InternalStage != RhshfInternalStage.Appraisal)
            return Result.Failure("Case is not at the appraisal stage.");

        var plans = GetCurrentCycleFarmPlans();
        var existing = GetCurrentCycleFinancialAppraisal();

        if (existing is not null)
        {
            var updateResult = existing.Update(
                preparedByUserId, assumptions, plans, AmountUnderReview, thresholds,
                recommendation, summaryNotes, overrideJustification);
            if (updateResult.IsFailure) return updateResult;
        }
        else
        {
            var createResult = RhshfFinancialAppraisalReport.Create(
                Id, CurrentCycleNumber, preparedByUserId, assumptions, plans, AmountUnderReview,
                thresholds, recommendation, summaryNotes, overrideJustification);
            if (createResult.IsFailure) return Result.Failure(createResult.Error);

            _financialAppraisals.Add(createResult.Value);
        }

        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    /// <summary>Loan fully repaid — manual attestation by the Disbursement Officer once the core
    /// banking system reports the Fineract loan closed (mirrors NAMP's trivial Close(); no Fineract
    /// call here — this just records the CRMS-side lifecycle marker).</summary>
    public Result MarkClosed(Guid userId)
    {
        if (InternalStage != RhshfInternalStage.Active)
            return Result.Failure("Case must be Active to mark it closed.");

        InternalStage = RhshfInternalStage.Closed;
        RecordTransition("Loan closed — fully repaid", userId);
        UpdatedAt = DateTime.UtcNow;
        return Result.Success();
    }

    // ── Status history (Phase E) ──────────────────────────────────────────

    /// <summary>
    /// Writes one audit-trail row for the state the case has just moved into.
    ///
    /// Called *after* the mutation, so it snapshots the resulting state rather than restating what
    /// the caller intended — the two cannot drift. Every method that changes Status, InternalStage
    /// or CurrentStage ends in a call to this; RhshfStatusHistoryTests walks the whole lifecycle and
    /// asserts the trail matches the states actually visited, which is what keeps a future
    /// transition from being added without one.
    /// </summary>
    /// <summary>
    /// Tells the staff who act at the stage the case has just reached. Raised only where the case
    /// hands over to a different role; a stage re-entered after an EOP amendment is announced by
    /// <see cref="RhshfEopsAmendedEvent"/> instead, and the decided outcomes by <see cref="RhshfCaseDecidedEvent"/>.
    /// </summary>
    private void NotifyStage(Guid? actorUserId, string? note)
    {
        if (InternalStage is { } stage)
            AddDomainEvent(new RhshfInternalStageChangedEvent(Id, stage, actorUserId, note));
    }

    /// <summary>
    /// Marks a hand-sent test update to the portal in the case's history (CRMSQA#25, the joint test on TEST).
    /// The history row is what moves the portal's stateVersion on, so each test update is newer than the
    /// last and a real update after it is newer still. Only the test sender calls this, and it refuses in
    /// Production; nothing about the case itself changes.
    /// </summary>
    public void RecordTestPortalUpdate(Guid actorUserId, string description)
    {
        RecordTransition($"Test update sent to the portal (TEST only): {description}", actorUserId);
        UpdatedAt = DateTime.UtcNow;
    }

    private void RecordTransition(string action, Guid? actorUserId, string? actorLabel = null, string? note = null,
        string? reasonCode = null)
    {
        // Profiling rows belong to the cycle being assembled, not the last completed one — the same
        // reasoning as RhshfStageConfirmation, so the two line up when read side by side.
        var cycle = CurrentStage is not null ? ProfilingTargetCycleNumber : CurrentCycleNumber;

        _statusHistory.Add(new RhshfStatusHistory(
            Id, cycle, Status, InternalStage, CurrentStage, action, actorUserId, actorLabel, note, reasonCode));
    }

    /// <summary>"SupportingDocuments" → "Supporting Documents". The trail is read by people, and a
    /// PascalCase enum name in a sentence reads like a leaked identifier.</summary>
    private static string Humanise(RhshfProfilingStage stage) =>
        System.Text.RegularExpressions.Regex.Replace(stage.ToString(), "(?<!^)([A-Z])", " $1");

    private static string GenerateReference()
    {
        // Random 6-digit suffix rather than a true incrementing sequence — avoids a concurrency
        // hazard (concurrent submits racing for the "next" number) for cosmetic sequentiality the
        // brief doesn't actually require. Mirrors NAMP's own NampStagingRecord approach.
        var suffix = Random.Shared.Next(0, 1_000_000).ToString("D6");
        return $"RHSHF-{DateTime.UtcNow:yyyy}-{suffix}";
    }
}

/// <summary>Raised whenever a case reaches a terminal (or terminal-like) outcome — Approved,
/// Declined, or Cancelled (a FAC withdrawal, §6 #10, which isn't really "decided" but is still the
/// end of the case) — from any of the pipeline's several possible trigger points (design doc §6 #9).
/// Phase 10's webhook dispatcher listens for this — kept minimal (just the id) since the handler
/// re-loads the aggregate to build the actual webhook payload, rather than duplicating that shape
/// here.</summary>
public record RhshfCaseDecidedEvent(Guid RhshfCreditProfileId) : DomainEvent;

/// <summary>Raised when Ratify() reaches the Ratified outcome (design doc §3.6, Phase 6) — added
/// retroactively in Phase 10, since Phase 6 built Ratify() without it. Non-terminal: the case stays
/// UnderReview (§6 #9), but the portal needs a heads-up to send the FAC back to review the offer
/// (§6 #10's non-terminal actionRequired: "REVIEW_OFFER" signal). Fires once per Ratified outcome,
/// including a re-ratification after a Legal Clearance Returned within the same cycle (Phase 8) —
/// each is its own offer the FAC must separately act on.</summary>
public record RhshfOfferReadyEvent(Guid RhshfCreditProfileId) : DomainEvent;

/// <summary>Raised at the non-terminal points where the FAC's next step changes but nothing is
/// decided: submitted, returned for correction, resubmitted, offer accepted. Without these the
/// portal only heard about the offer and the final outcome, and a case returned to the FAC sat as
/// "under review" on the portal until someone phoned them.</summary>
public record RhshfPortalUpdateEvent(Guid RhshfCreditProfileId, RhshfCallbackEventType EventType) : DomainEvent;

/// <summary>Raised when the portal amends a case's EOPs (CRMSQA#3), so staff are told.</summary>
public record RhshfEopsAmendedEvent(Guid RhshfCreditProfileId, Guid AmendmentId) : DomainEvent;

/// <summary>Raised when a case reaches an internal stage where a different role has to act, so that
/// role can be told by email and on the intranet's bell. Carries the stage, not the whole case; the
/// handler reloads what it needs.</summary>
public record RhshfInternalStageChangedEvent(Guid RhshfCreditProfileId, RhshfInternalStage Stage, Guid? ActorUserId, string? Note) : DomainEvent;
