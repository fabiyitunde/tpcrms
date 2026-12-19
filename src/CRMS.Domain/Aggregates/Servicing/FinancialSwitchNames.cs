namespace CRMS.Domain.Aggregates.Servicing;

/// <summary>
/// The financial switches of the loan repayment module, the one switch mechanism the module uses. The
/// first nine are the names CRMS-LR-020 proposes; the servicing three gate the foundations (core banking
/// read-back, portal events, reconciliation) that the others build on; the booking, estimate and core
/// banking fact corrections (CRMSQA#6-#9) were configuration flags before and are switches now, so every
/// change to what officers, borrowers or the portal see is asked for by one person and approved by
/// another. Every one is registered off and stays off until two people turn it on (see
/// <see cref="FinancialSwitch"/>).
/// </summary>
public static class FinancialSwitchNames
{
    public const string LoanRepaymentEngineEnabled = nameof(LoanRepaymentEngineEnabled);
    public const string CashRepaymentPostingEnabled = nameof(CashRepaymentPostingEnabled);
    public const string GrainRepaymentPostingEnabled = nameof(GrainRepaymentPostingEnabled);
    public const string MixedRepaymentEnabled = nameof(MixedRepaymentEnabled);
    public const string HistoricalFacilityOnboardingEnabled = nameof(HistoricalFacilityOnboardingEnabled);
    public const string FinancialReversalEnabled = nameof(FinancialReversalEnabled);
    public const string CpfRepaymentAdapterEnabled = nameof(CpfRepaymentAdapterEnabled);
    public const string NapeifpRepaymentAdapterEnabled = nameof(NapeifpRepaymentAdapterEnabled);
    public const string PortfolioFinancialReportingEnabled = nameof(PortfolioFinancialReportingEnabled);
    public const string ServicingReadBackEnabled = nameof(ServicingReadBackEnabled);
    public const string ServicingPortalEventsEnabled = nameof(ServicingPortalEventsEnabled);
    public const string ServicingReconciliationEnabled = nameof(ServicingReconciliationEnabled);

    // Booking corrections (CRMSQA#6, #7).
    public const string RhshfBookOnAcceptedOfferTerms = nameof(RhshfBookOnAcceptedOfferTerms);
    public const string CorporateConditionsPrecedentGate = nameof(CorporateConditionsPrecedentGate);
    public const string ClaimStageBeforeBooking = nameof(ClaimStageBeforeBooking);
    public const string FacilityExposureCheckAtBooking = nameof(FacilityExposureCheckAtBooking);

    // Estimate corrections (CRMSQA#8).
    public const string PerPeriodEstimateRate = nameof(PerPeriodEstimateRate);
    public const string CoreBankingScheduleDownload = nameof(CoreBankingScheduleDownload);
    public const string StoredKfsDownload = nameof(StoredKfsDownload);
    public const string NampPortalInstalmentAsLetter = nameof(NampPortalInstalmentAsLetter);
    public const string NampRequireInterestRate = nameof(NampRequireInterestRate);
    public const string ProductMethodWording = nameof(ProductMethodWording);

    // Core banking facts (CRMSQA#9).
    public const string ExposureOverdueFromCoreBanking = nameof(ExposureOverdueFromCoreBanking);
    public const string RhshfCoreBankingDisbursementDate = nameof(RhshfCoreBankingDisbursementDate);

    // Money approvals (CRMSQA#16).
    public const string ApprovalEngineEnabled = nameof(ApprovalEngineEnabled);
    // Product configuration (CRMSQA#6).
    public const string ProductVersioningEnabled = nameof(ProductVersioningEnabled);
    // Schedules (CRMSQA#8, CRMS-LR-004).
    public const string ScheduleVersionsEnabled = nameof(ScheduleVersionsEnabled);
    public const string IndicativePreviewMarking = nameof(IndicativePreviewMarking);
    // The rest of the RH-SHF servicing contract (CRMSQA#10, CRMS-LR-006) and its webhook security.
    public const string ServicingPortalBalanceTotals = nameof(ServicingPortalBalanceTotals);
    public const string ServicingPortalLifecycleUpdates = nameof(ServicingPortalLifecycleUpdates);
    public const string ServicingPortalRefreshRequests = nameof(ServicingPortalRefreshRequests);
    public const string PortalInboundRequestSigning = nameof(PortalInboundRequestSigning);
    public const string PortalInboundLimits = nameof(PortalInboundLimits);
    public const string WebhookSigningKeyRotation = nameof(WebhookSigningKeyRotation);
    public const string WebhookV1SignatureRetired = nameof(WebhookV1SignatureRetired);
    // Loan booking (CRMSQA#7, CRMS-LR-003).
    public const string FacilityBookingMakerChecker = nameof(FacilityBookingMakerChecker);
    public const string FacilityBookingReadinessGate = nameof(FacilityBookingReadinessGate);
    public const string FacilityPartialDrawdowns = nameof(FacilityPartialDrawdowns);
    public const string FacilityBookingReconciliation = nameof(FacilityBookingReconciliation);
    public const string FacilityBookingEvents = nameof(FacilityBookingEvents);
    public const string RhshfOfferBelowEop = nameof(RhshfOfferBelowEop);
    public const string RhshfLoanRecommendations = nameof(RhshfLoanRecommendations);

    // Core banking / GL posting and confirmation (CRMS-LR-013, CRMSQA#17).
    public const string PostingOrchestratorEnabled = nameof(PostingOrchestratorEnabled);
    public const string GlReconciliationEnabled = nameof(GlReconciliationEnabled);

    // Exchange and e-WR verification, commodity valuation and receipt pledges (CRMS-LR-008, CRMSQA#12).
    public const string CommodityReceiptVerificationEnabled = nameof(CommodityReceiptVerificationEnabled);
    public const string CommodityValuationEnabled = nameof(CommodityValuationEnabled);
    public const string WarehouseReceiptPledgesEnabled = nameof(WarehouseReceiptPledgesEnabled);
    // Cash repayment and bank reconciliation (CRMS-LR-010, CRMSQA#14).
    public const string CashCollectionAccountRoute = nameof(CashCollectionAccountRoute);
    public const string CashPaymentNotices = nameof(CashPaymentNotices);
    public const string CashHowToPayOnPortal = nameof(CashHowToPayOnPortal);
    // FAC loan dashboard, schedules and statements (CRMS-LR-016, CRMSQA#20).
    public const string FacLoanStatementsEnabled = nameof(FacLoanStatementsEnabled);

    // Integration with CRMSQA #1 to #4 and canonical identifiers (CRMS-LR-018, CRMSQA#22).
    public const string CanonicalBorrowerLinks = nameof(CanonicalBorrowerLinks);

    /// <summary>The headings Admin > Financial Controls lists the switches under.</summary>
    public static class Groups
    {
        public const string RepaymentModule = "Repayment module";
        public const string Servicing = "Servicing";
        public const string BookingCorrections = "Booking corrections";
        public const string EstimateCorrections = "Estimate corrections";
        public const string CoreBankingFacts = "Core banking facts";
        public const string MoneyApprovals = "Money approvals";
        public const string ProductConfiguration = "Product configuration";
        public const string Schedules = "Schedules";
        public const string PortalContract = "Portal contract and webhook security";
        public const string LoanBooking = "Loan booking";
        public const string Posting = "Core banking posting";
        public const string Commodity = "Warehouse receipts and commodity valuation";
        public const string CashRepayments = "Cash repayments";
        public const string FacStatements = "FAC dashboard and statements";
        public const string Integration = "Integration and canonical identifiers";
    }

    public sealed record Definition(string Name, string Label, string Description, string DeactivationProcedure,
        string Group = Groups.RepaymentModule)
    {
        /// <summary>Read for the whole environment, with no programme or product, so it cannot be limited to
        /// one: a scoped switch would show On and still read Off.</summary>
        public bool EnvironmentWide => EnvironmentWideNames.Contains(Name);
    }

    /// <summary>
    /// The switches the code reads with no programme or product: the former configuration flags, and the
    /// exposure check at booking. Admin > Financial Controls offers no scope for them, and a request to
    /// limit one to a programme or product is refused.
    /// </summary>
    public static readonly IReadOnlySet<string> EnvironmentWideNames = new HashSet<string>(StringComparer.Ordinal)
    {
        RhshfBookOnAcceptedOfferTerms, CorporateConditionsPrecedentGate, ClaimStageBeforeBooking, FacilityExposureCheckAtBooking,
        PerPeriodEstimateRate, CoreBankingScheduleDownload, StoredKfsDownload, NampPortalInstalmentAsLetter, NampRequireInterestRate,
        ProductMethodWording, ExposureOverdueFromCoreBanking, RhshfCoreBankingDisbursementDate, IndicativePreviewMarking,
        // Read per request or per delivery, before any facility is known.
        PortalInboundRequestSigning, PortalInboundLimits, WebhookSigningKeyRotation, WebhookV1SignatureRetired,
        // Read at ratification and on the staff dashboard, before or apart from any one facility.
        RhshfOfferBelowEop, RhshfLoanRecommendations, FacilityBookingReconciliation, FacilityBookingReadinessGate,
        // A statement is imported and matched before any one facility is known (CRMS-LR-010).
        CashCollectionAccountRoute,
        // Portfolio reporting reads the whole portfolio, and the portal's attribute feed arrives before any facility is checked (CRMS-LR-017).
        PortfolioFinancialReportingEnabled,
    };

    public static bool IsEnvironmentWide(string name) => EnvironmentWideNames.Contains(name);

    /// <summary>
    /// The switches that let money be posted to core banking through the posting orchestrator (CRMS-LR-020 §11, §12): the
    /// only ones with activation phases (shadow, pilot, controlled expansion, general, monitoring). The orchestrator reads
    /// their phase, pilot scope and limits for every posting.
    /// </summary>
    public static readonly IReadOnlySet<string> ActivationPhasedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        LoanRepaymentEngineEnabled, PostingOrchestratorEnabled, CashRepaymentPostingEnabled, GrainRepaymentPostingEnabled,
        MixedRepaymentEnabled, FinancialReversalEnabled, CpfRepaymentAdapterEnabled, NapeifpRepaymentAdapterEnabled,
    };

    public static bool IsActivationPhased(string name) => ActivationPhasedNames.Contains(name);

    /// <summary>
    /// The production financial switches (CRMS-LR-020 §21, DOD-16, DOD-18): loan drawdowns, repayment posting, grain
    /// settlement, historical opening-balance onboarding, reversals and the collection-account route. In a production
    /// environment none of them can be asked for, or approved, on (beyond shadow) until gate G8, BOA's production activation
    /// sign-off, is signed for every programme the switch would cover.
    /// </summary>
    public static readonly IReadOnlySet<string> ProductionGuardedNames = new HashSet<string>(StringComparer.Ordinal)
    {
        LoanRepaymentEngineEnabled, PostingOrchestratorEnabled, CashRepaymentPostingEnabled, GrainRepaymentPostingEnabled,
        MixedRepaymentEnabled, FinancialReversalEnabled, CpfRepaymentAdapterEnabled, NapeifpRepaymentAdapterEnabled,
        HistoricalFacilityOnboardingEnabled, CashCollectionAccountRoute, FacilityPartialDrawdowns,
    };

    public static bool IsProductionGuarded(string name) => ProductionGuardedNames.Contains(name);

    private const string StandardDeactivation =
        "1. Request the switch off here and have a second person approve it. " +
        "2. Confirm in Admin > Financial Controls that it reads Off for this environment. " +
        "3. Check nothing is left half-done: any instruction already sent to core banking is reconciled, never resent. " +
        "4. Record the incident or change reference in the request.";

    public static readonly IReadOnlyList<Definition> All =
    [
        new(LoanRepaymentEngineEnabled, "Loan repayment engine",
            "Master switch for the repayment module. While off, the CRMS records no repayment of its own and every loan behaves as it does today.",
            StandardDeactivation + " Turning this off stops every other repayment switch from having any effect."),
        new(CashRepaymentPostingEnabled, "Cash repayment posting",
            "The CRMS may post cash repayments to core banking on a borrower's loan.",
            StandardDeactivation + " Payments received while off are held for posting, not lost."),
        new(GrainRepaymentPostingEnabled, "Grain repayment posting",
            "The CRMS may post grain (commodity) offsets confirmed by the portal to core banking as loan repayments.",
            StandardDeactivation + " Grain already reserved stays reserved; nothing is posted until the switch is on again."),
        new(MixedRepaymentEnabled, "Mixed cash and grain repayment",
            "One instalment may be settled partly in cash and partly in grain.",
            StandardDeactivation + " Each source is then handled on its own; nothing already allocated is undone."),
        new(HistoricalFacilityOnboardingEnabled, "Historical facility onboarding",
            "Loans booked before the cut-over may be brought into the CRMS with a certified opening balance.",
            StandardDeactivation + " Onboarding cases in progress stay where they are until the switch is on again."),
        new(FinancialReversalEnabled, "Financial reversals",
            "Approved reversals of posted repayments may be sent to core banking.",
            StandardDeactivation + " Approved reversals not yet sent wait; none is sent twice."),
        new(CpfRepaymentAdapterEnabled, "CPF repayment adapter",
            "Cooperative Production Financing (CRMS-LR-019 slice A): the portal's cooperatives, members and credit applications are taken in, credit decisions go to the approval engine, and facilities are booked through the shared two-person booking and repaid through the shared cash routes. Off, nothing CPF is taken in, decided or booked.",
            StandardDeactivation),
        new(NapeifpRepaymentAdapterEnabled, "NAPEIFP repayment adapter",
            "NAPEIFP energy-asset financing (CRMS-LR-019 slice B): ESPs and their farmer beneficiaries are recorded and verified, credit decisions go to the approval engine, the ESP's facility is booked through the shared two-person booking, assets, installation evidence and the REA subsidy are tracked apart from the loan, and collections (bank transfer, virtual account) go through the shared cash routes. Off, nothing NAPEIFP is taken in, decided or booked.",
            StandardDeactivation),
        new(PortfolioFinancialReportingEnabled, "Portfolio financial reporting",
            "Portfolio dashboards and reports built from the repayment module's figures are shown.",
            StandardDeactivation + " Reports fall back to what they showed before."),
        new(ServicingReadBackEnabled, "Core banking read-back",
            "The CRMS reads loans, transactions and schedules back from core banking to keep its mirror current.",
            StandardDeactivation + " The mirror then keeps the figures from the last read, marked with their age.",
            Groups.Servicing),
        new(ServicingPortalEventsEnabled, "Servicing events to the portal",
            "The RH-SHF portal is told when a loan is booked (FACILITY_BOOKED, and the loan number and disbursement date on the final-outcome update), " +
            "and about its repayments, reversals, failed debits, balances and settlement.",
            StandardDeactivation + " Events raised while off stay in the outbox and are sent in order once it is on again.",
            Groups.Servicing),
        new(ServicingReconciliationEnabled, "Servicing reconciliation",
            "The CRMS compares its records with core banking and its general ledger and raises exceptions for differences. " +
            "The nightly run also needs Core banking read-back on, since it reads core banking.",
            StandardDeactivation,
            Groups.Servicing),

        new(RhshfBookOnAcceptedOfferTerms, "RH-SHF: book on the accepted offer's terms",
            "An RH-SHF loan is booked on the rate and tenor of the offer the FAC accepted, and the booking is refused when the core banking product no longer carries them. " +
            "Off, it books on the product's terms of the day.",
            StandardDeactivation, Groups.BookingCorrections),
        new(CorporateConditionsPrecedentGate, "Corporate: conditions precedent before booking",
            "The Loan Officer's offer-acceptance step, and the booking after it, are refused while a mandatory condition precedent is neither satisfied nor waived.",
            StandardDeactivation, Groups.BookingCorrections),
        new(ClaimStageBeforeBooking, "Corporate and NAMP: hold the case before booking",
            "The case is confirmed and held at its booking stage before anything goes to core banking, on the first booking and on a retry, " +
            "so a loan core banking creates always has a case at the right stage to land on.",
            StandardDeactivation + " A case already held stays held until its booking finishes or is retried.",
            Groups.BookingCorrections),
        new(FacilityExposureCheckAtBooking, "Farmer 360 check at booking",
            "Before each loan is booked, the CRMS looks the borrower up in Farmer 360 (with live core banking balances, up to 1.5 seconds) " +
            "and keeps what it found on the facility record and in the lookup log. It never stops a booking. " +
            "Off, no lookup is made at booking; the facility record itself is still kept.",
            StandardDeactivation + " Bookings made while off carry no exposure check; nothing is looked up for them afterwards.",
            Groups.BookingCorrections),

        new(PerPeriodEstimateRate, "Estimate: interest for the whole repayment period",
            "Where core banking's schedule is not available, the CRMS's own estimate charges interest for the whole repayment period. " +
            "Off, it charges one month's interest per instalment whatever the interval.",
            StandardDeactivation, Groups.EstimateCorrections),
        new(CoreBankingScheduleDownload, "Corporate: schedule download from the offer or core banking",
            "The corporate schedule download serves the schedule saved with the offer letter, or asks core banking for it, and labels it by where it came from. " +
            "Off, it recalculates the CRMS estimate.",
            StandardDeactivation, Groups.EstimateCorrections),
        new(StoredKfsDownload, "Corporate: Key Facts Statement as issued",
            "The corporate Key Facts Statement download serves the KFS saved when the offer was made. Off, it rebuilds one, which can differ from the one issued.",
            StandardDeactivation, Groups.EstimateCorrections),
        new(NampPortalInstalmentAsLetter, "NAMP: portal instalment as on the letter",
            "The NAMP portal is sent the instalment the offer letter prints (the average of the schedule), not the first instalment.",
            StandardDeactivation, Groups.EstimateCorrections),
        new(NampRequireInterestRate, "NAMP: no assumed interest rate",
            "NAMP no longer assumes 9% a year when no rate has been read from core banking: the portal is told no figures are available, and the appraisal says the rate is missing.",
            StandardDeactivation, Groups.EstimateCorrections),
        new(ProductMethodWording, "Letters: the product's repayment method",
            "Letters describe the repayment frequency and method of the product core banking books, say interest is charged per repayment period, " +
            "and say plainly when a schedule is the CRMS's estimate.",
            StandardDeactivation, Groups.EstimateCorrections),

        new(ExposureOverdueFromCoreBanking, "Farmer 360: overdue figures from core banking",
            "Farmer 360 takes a loan's overdue amount and days past due from core banking's arrears figures instead of adding up the schedule itself, and says which each figure came from.",
            StandardDeactivation, Groups.CoreBankingFacts),
        new(RhshfCoreBankingDisbursementDate, "RH-SHF: core banking's disbursement date",
            "An RH-SHF loan's disbursement date shown is core banking's, not the moment the officer pressed the button. The date is captured either way.",
            StandardDeactivation, Groups.CoreBankingFacts),

        new(ApprovalEngineEnabled, "Money approval engine",
            "Money actions (refunds, reversals, adjustments, suspense allocation, settlement corrections, manual matching, grain offsets, exception resolution) " +
            "are raised and approved through the IC/FC approval matrix in the CRMS, the portal can read which stages an action needs, and a posting can " +
            "only use an approval this engine has completed. Off, no request can be raised or decided, the portal's read answers not enabled, and every " +
            "approval check fails, so nothing that depends on an approval can post.",
            StandardDeactivation + " Requests already raised stay as they are, with their decisions, until the switch is on again.",
            Groups.MoneyApprovals),
        new(ProductVersioningEnabled, "Product versions and programme mappings",
            "A product's terms come from its approved version in force on the day: an offer or a booking is refused when no version " +
            "is in force, the product is retired, the programme is not mapped to it, the borrower type is not allowed, the amount " +
            "or tenor is outside the version, or core banking's product no longer matches the version (which also opens a product " +
            "terms exception). The offer and the facility record the version they were made on, and the product's own terms can no " +
            "longer be edited directly. A version can be approved only while this is on. Off, products work as before. " +
            "Scope it to a product code or a programme to pilot it on one product first.",
            StandardDeactivation + " Versions, mappings and their history are kept; offers and facilities keep the version they recorded.",
            Groups.ProductConfiguration),
        new(ScheduleVersionsEnabled, "Schedule versions",
            "The CRMS records each booked loan's schedule from core banking as a version, at booking and whenever core banking changes it, " +
            "and serves the portal's schedule and schedule history from those versions with opening and closing principal per line. " +
            "Schedule changes (reschedule, tenor, rate, due date) are asked for by one person, approved by another, and carried out by core banking. " +
            "Off, nothing is recorded and the portal is served core banking's schedule from the balance snapshots, as before.",
            StandardDeactivation + " Versions already recorded are kept; amendments not yet sent wait, and none is sent twice.",
            Groups.Schedules),
        new(IndicativePreviewMarking, "Previews marked Indicative / Not booked",
            "Every schedule the CRMS shows before a loan is booked (offer letters, Key Facts Statements, schedule downloads and the portal's estimates) " +
            "is marked \"Indicative / Not booked\". Off, previews carry the wording they have today.",
            StandardDeactivation, Groups.Schedules),
        new(ServicingPortalBalanceTotals, "Portal: full balance totals",
            "The balance the RH-SHF portal reads, and BALANCE_UPDATED, carry a totals block: undrawn, accrued interest not yet due, interest due and unpaid, " +
            "unpaid charges, unapplied funds, reversed repayments, the amount not yet due, settlement status and when the loan last reconciled. " +
            "Off, the balance is sent as before, without the block.",
            StandardDeactivation + " Balance updates already sent keep their block; later ones are sent without it.",
            Groups.PortalContract),
        new(ServicingPortalLifecycleUpdates, "Portal: facility and schedule updates",
            "The RH-SHF portal is told when a booked facility changes (FACILITY_AMENDED), when core banking closes the loan (FACILITY_CLOSED), " +
            "and when a schedule is first issued or amended (SCHEDULE_ISSUED, SCHEDULE_AMENDED). FACILITY_BOOKED carries the booking status, offer and " +
            "borrower identifiers, and a booking that no longer matches its case is held for a person instead of being sent. " +
            "The schedule read carries the loan's terms and the principal left after each instalment. Needs Servicing events to the portal on.",
            StandardDeactivation + " Nothing is raised later for changes made while off; the next change raises the next update.",
            Groups.PortalContract),
        new(ServicingPortalRefreshRequests, "Portal: refresh from core banking on request",
            "The RH-SHF portal may ask the CRMS to read a FAC's loan back from core banking now (RequestAuthoritativeRefresh), at most once per facility " +
            "in the configured interval. Nothing is posted; the read is the one staff make with Refresh from core banking. Needs Core banking read-back on.",
            StandardDeactivation + " Requests made while off are answered 404 not_enabled and nothing is read.",
            Groups.PortalContract),
        new(PortalInboundRequestSigning, "Portal: signed requests only",
            "Every call the RH-SHF portal makes to the CRMS (case submission, token, status and the servicing reads) must carry a signature over its method, " +
            "path, body, a timestamp inside the replay window and a nonce not used before, made with one of the active portal keys named by its key id. " +
            "Off, the API key alone is checked, as before.",
            StandardDeactivation + " Agree the switch-on time with the portal team first: unsigned calls are refused from that moment.",
            Groups.PortalContract),
        new(PortalInboundLimits, "Portal: request size and rate limits",
            "Calls from the RH-SHF portal are refused when their body is larger than the configured limit (413) or when the portal goes over its own " +
            "per-minute allowance for the endpoint group (429 with Retry-After). Off, only the host's address-based limit applies, as before.",
            StandardDeactivation,
            Groups.PortalContract),
        new(WebhookSigningKeyRotation, "Webhooks: key ids and two active keys",
            "Every update to the RH-SHF portal names the key it was signed with (X-CRMS-Key-Id) and carries a signature from each active key " +
            "(X-CRMS-Signature-Set), so a key can be replaced without a moment when the portal cannot check an update. Off, updates are signed with the one secret, as before.",
            StandardDeactivation,
            Groups.PortalContract),
        new(WebhookV1SignatureRetired, "Webhooks: stop the V1 signature",
            "Updates to the RH-SHF portal stop carrying the older body-only signature (X-CRMS-Signature) once the configured dual-signing period has ended; " +
            "only the timestamped V2 signature is sent. Turn on only after both teams confirm the portal checks V2 on every update.",
            StandardDeactivation + " V1 is sent again from the next update.",
            Groups.PortalContract),
        new(RhshfLoanRecommendations, "RH-SHF: loan recommendations below the EOP",
            "The Credit Officer may recommend an RH-SHF loan below the EOP (fewer farmers, less per farmer, a line or an EOP left out), and the " +
            "offer, approval and the portal's updates then carry the reduced figures in the recommendation block. Turn on only once the portal " +
            "release that reads the block is live in this environment (CRMSQA#25): a portal that ignores it would release supply at the full EOP. " +
            "Off, a recommendation can only confirm the EOP, so no new case carries a recommendation block.",
            StandardDeactivation + " A case already recommended below the EOP keeps its reduced amount and keeps sending its block, since the portal " +
            "would otherwise read the loan as financed in full; no new recommendation can be saved below the EOP.",
            Groups.PortalContract),

        new(FacilityBookingMakerChecker, "Booking: request and independent approval",
            "No loan goes to core banking on any track until a booking request has been raised by the booking officer (Disbursement Officer; " +
            "Deployment Officer for NAMP) and approved by a different person (GM Finance by default) through the approval matrix. The amount " +
            "booked must be the amount approved, within the facility's approved authority, and the person who books must hold the booking role. " +
            "A retry after an unclear answer continues the same approved booking; it never needs a second approval and never books twice. " +
            "Needs the Money approval engine on. Off, officers book as before.",
            StandardDeactivation + " Booking requests already raised keep their decisions; approved ones not yet booked wait until the switch is on again.",
            Groups.LoanBooking),
        new(FacilityBookingReadinessGate, "Booking: readiness checked before booking",
            "Every booking first runs the booking readiness check (decision approved, current offer accepted and not withdrawn or superseded, " +
            "conditions met, borrower and programme correct, product valid, amount within the approved authority, security verified, no hold) and is refused " +
            "while any condition is outstanding. The readiness report then also shows the offer, security, programme and authority checks. Off, readiness is a report only.",
            StandardDeactivation, Groups.LoanBooking),
        new(FacilityPartialDrawdowns, "Facilities: partial and progressive drawdowns",
            "A booked facility's approved limit can be drawn in parts: each drawdown is requested by one person, approved by another, sent to core " +
            "banking as its own disbursement with its own reference, and read back. Drawn principal, booked principal and the approved amount are kept apart. " +
            "Off, a facility is drawn in full when it is booked, as before (BOA decision BD-04).",
            StandardDeactivation + " Drawdowns approved but not yet sent wait; a drawdown sent without an answer is read back, never sent twice.",
            Groups.LoanBooking),
        new(FacilityBookingReconciliation, "Booking reconciliation dashboard",
            "Staff see the booking reconciliation dashboard (offers awaiting booking, requests awaiting approval, bookings awaiting core banking, " +
            "booked facilities, undrawn amounts, utilisation to reconcile, duplicates, unmatched core banking loans, programme differences and unclear outcomes), " +
            "can resolve an unclear booking by reading the loan back from core banking, and can put one under investigation with a named owner. " +
            "Nothing is ever booked again from here.",
            StandardDeactivation, Groups.LoanBooking),
        new(FacilityBookingEvents, "Portal: booking and drawdown updates",
            "The RH-SHF portal is told as a booking request is raised, approved, sent to core banking, fails or needs reconciliation, and when a drawdown " +
            "is confirmed or a facility reconciles (FACILITY_BOOKING_REQUESTED, _APPROVED, _SUBMITTED, _FAILED, _RECONCILIATION_REQUIRED, " +
            "FACILITY_DRAWDOWN_CONFIRMED, FACILITY_RECONCILED). Each carries its event id, correlation id, schema version and the facility's version. " +
            "Needs Servicing events to the portal on.",
            StandardDeactivation + " Nothing is raised later for changes made while off.",
            Groups.LoanBooking),
        new(RhshfOfferBelowEop, "RH-SHF: approved amount may be below the EOP total (retired)",
            "Retired in December 2026 and no longer read: turning it on changes nothing. The Final Approver now always ratifies the amount " +
            "under review exactly. To lend less than the EOP, the Credit Officer records a loan recommendation at Appraisal, which risk and " +
            "the committee then assess and vote on. Kept in the list so its history stays readable.",
            StandardDeactivation + " Cases already ratified below the EOP keep their approved amount.",
            Groups.LoanBooking),
        new(PostingOrchestratorEnabled, "Posting to core banking",
            "The CRMS may send approved money postings (repayments, grain offsets, charges, adjustments, refunds, settlements and, with " +
            "Financial reversals on, reversals) to core banking, each once, under its own reference, and confirms each by reading the loan " +
            "and its GL journal back. Each type also needs the Loan repayment engine and, where it has one, its own switch (Cash repayment " +
            "posting, Grain repayment posting, Mixed cash and grain repayment, Financial reversals). It also records core banking's own " +
            "disbursements and interest postings against the loan for the GL check. Off, nothing is sent and the posting queue only shows what is there.",
            StandardDeactivation + " Instructions already queued wait; one whose outcome is unknown is still resolved by reading the loan back, never by sending it again.",
            Groups.Posting),
        new(GlReconciliationEnabled, "GL check in the nightly reconciliation",
            "The nightly reconciliation also reads core banking's GL journal for every loan transaction the CRMS mirrors and raises an " +
            "exception when the journal is missing, unbalanced, duplicated or for a different amount. Needs Servicing reconciliation on. " +
            "Off, the nightly run compares loan figures only, as before.",
            StandardDeactivation,
            Groups.Posting),

        new(CommodityReceiptVerificationEnabled, "Warehouse receipts: verification",
            "Staff may register electronic warehouse receipts (e-WR) and verify them: from the exchange where an adapter exists, otherwise " +
            "by one IC officer recording what was checked, with the evidence fingerprinted, and a second IC officer confirming it. The portal " +
            "may relay exchange status notices and read whether a receipt is verified, fresh, pledged and how much of it is free. " +
            "Nothing here moves money or changes a loan. Off, nothing can be registered, verified or relayed, and the portal's read answers not enabled.",
            StandardDeactivation + " Receipts, verifications and their history are kept; a verification waiting for its second officer waits.",
            Groups.Commodity),
        new(CommodityValuationEnabled, "Commodity prices and valuation",
            "FC officers may propose commodity prices per commodity, grade and route (ordinary sale, loan offset), approved by a second FC officer, " +
            "and allocate verified grain to a route with its valuation fixed at that moment (tonnes x the approved price, less itemised adjustments " +
            "and deductions), approved by a second FC officer. A loan offset is capped at what core banking says the loan owes. A valuation never " +
            "reduces a loan: only a confirmed posting does. Needs Warehouse receipts: verification on. Off, nothing can be priced, valued or allocated.",
            StandardDeactivation + " Prices and allocations already approved are kept, with their figures; none is worked out again.",
            Groups.Commodity),
        new(WarehouseReceiptPledgesEnabled, "Warehouse receipts as loan security",
            "A verified warehouse receipt may be recorded as security for a loan (the exchange, receipt number and pledged quantity), by one IC " +
            "officer and approved by a second, and released the same way. A pledged receipt cannot be allocated to a sale or an offset, and the " +
            "portal's eligibility read shows it as pledged. Off, no pledge can be recorded or released.",
            StandardDeactivation + " Pledges already recorded stay in force and keep blocking their receipts until released.",
            Groups.Commodity),
        new(CashCollectionAccountRoute, "Cash: collection-account route",
            "Repayments paid into a BOA collection account are brought in from the bank's statements (CSV or MT940) for approved collection " +
            "and virtual accounts, matched to a loan by virtual account, payment reference or the payer's account (never by name, amount or " +
            "narration), approved by two people, posted through the posting orchestrator, and reconciled three ways (bank credit, core banking " +
            "posting, CRMS record). Unidentified, ambiguous, excess or disputed money waits in the suspense queue. Also needs the bank's " +
            "Collection-account route setting at On (BOA decision Dec 3), the Money approval engine, and the posting switches to post. " +
            "Off, nothing can be imported, matched or released, and repayments come only through the borrower's own account, as before.",
            StandardDeactivation + " Receipts already imported, matched or in suspense stay as they are; nothing is posted for them until the switch is on again.",
            Groups.CashRepayments),
        new(CashPaymentNotices, "Cash: payment notices from the portal",
            "The RH-SHF portal may send a FAC's \"I paid\" notice. The CRMS records it as unverified: it never changes a balance, is never a " +
            "repayment and only helps staff find the bank line it names. Off, the portal's notices are answered not_enabled.",
            StandardDeactivation + " Notices already recorded are kept as they are.",
            Groups.CashRepayments),
        new(CashHowToPayOnPortal, "Cash: where to pay, on the portal",
            "The facility the RH-SHF portal reads says where the FAC repays: its own BOA account (masked), from which core banking's nightly debit " +
            "collects, and, while the collection-account route is on, any approved virtual account for the facility. The portal's cash-receipts read " +
            "shows collection-account receipts for the facility with their status (pending, in suspense, confirmed, reversed). Off, the facility read " +
            "is sent as before.",
            StandardDeactivation,
            Groups.CashRepayments),

        new(FacLoanStatementsEnabled, "FAC loan dashboard and statements",
            "The RH-SHF portal may read a FAC's loan portfolio (totals per currency, never added across currencies), each facility's summary " +
            "with its balance (shown only while fresher than the bank's freshness limit, otherwise \"not available\", never zero), its schedule " +
            "and its pending and held items, and may produce loan statements and schedule documents (PDF and Excel) for a period. A statement is " +
            "issued only when its opening position plus its movements equals its closing position and its closing principal agrees with core " +
            "banking; otherwise it is withheld with the reason. An opening balance still under certification is never shown as a figure. Staff " +
            "see the same on the Repayments tab. Every document produced and every download, allowed or refused, is logged. Nothing here " +
            "changes a figure. Needs Core banking read-back on. Off, the portal's dashboard reads answer not_enabled and the staff panel is hidden.",
            StandardDeactivation + " Statements already issued keep their record; nothing is deleted.",
            Groups.FacStatements),

        new(CanonicalBorrowerLinks, "Canonical borrower links",
            "When a facility's core banking client is known, the CRMS records which participant in which system (the portal's FAC, the " +
            "corporate customer number) that client belongs to. Identifiers only: no name or phone is kept, and nothing is ever matched on a " +
            "name or a phone number. A facility that would tie one participant to a second core banking client, or one client to a second " +
            "participant, is not linked: it is raised in the exception register for a person, and the link already held stays. Off, nothing " +
            "is recorded and every borrower is read as before.",
            StandardDeactivation + " Links already recorded stay; they are identifiers only and change no figure.",
            Groups.Integration),
    ];

    public static Definition? Find(string name) =>
        All.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));
}
