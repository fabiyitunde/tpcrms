# CRMS-LR-001-I / D10 / AC-10: one loan engine for several programmes

CRMSQA#5. Written on 2026-12-07 from the code on `loan-repayment` at b128ff04. The question: can the loan servicing
built in Waves A and B serve RH-SHF, CPF, NAPEIFP and later programmes with the same financial rules, without FAC
fields in its core entities? This also answers LR-001 AC-10 (CPF and NAPEIFP reuse assessed). The CPF and NAPEIFP
adapters themselves are LR-019 (Wave E) and are not built.

## 1. The rule applied

Core banking is the ledger, schedule engine and GL for every programme. The CRMS's servicing records are keyed by
the facility, not by the programme or the borrower type. A programme differs only in four places:

1. how its cases become facilities (an origin, one per track, in `FacilityOrigins`);
2. its configuration rows (programme-product mapping, posting account mapping, switch scope, approval matrix rows);
3. which sources may raise money actions for it (`PostingReadiness`);
4. who is told, and in what words (portal events carry `programme` and `participantType`).

Everything else (mirror, projection, reconciliation, schedule versions, approvals, postings, GL check) is shared code
with no programme branch.

## 2. The core entities, field by field

`CreditFacility` (`Domain/Aggregates/Servicing/CreditFacility.cs`) is the one record per booked loan. Its fields and
whether any is FAC-specific:

| Field(s) | Generic? | Notes |
|---|---|---|
| `FacilityReference`, `Track`, `SourceId`, `Cycle`, `SourceReference` | Yes | `Track` is the origination case type (Corporate, Namp, Rhshf), not a programme |
| `BorrowerPartyName`, `BorrowerPartyId`, `BorrowerType` | Yes | `FacilityBorrowerType`: Fac, Corporate, Individual, CooperativeMember, Esp, Cooperative. One legal borrower per facility; a blank borrower is refused (`CreditFacility.Create`) |
| `Programme`, `Season` | Yes | Free programme code and season code; corporate leaves `Programme` empty and is treated as `CORPORATE` by `ApprovalProgrammes.Of` |
| `OfferId`, `OfferVersion` | Yes | Set on all three tracks (RH-SHF offer, corporate offer letter, NAMP's offer on the application) |
| `ProductId`, `CbsProductId`, `ProductCode`, `ProductVersionId`, `ProductVersionNumber`, `Currency` | Yes | |
| `RequestedAmount`, `ApprovedAmount`, `FacilityLimit`, `BookedPrincipal`, `DrawnPrincipal` | Yes | The five measures kept apart (FC1 to FC7) |
| `ApprovedEopAmount` | **RH-SHF-flavoured** | Nullable; only RH-SHF sets it. The concept (an operational request total distinct from the credit authority) is general, but the name is RH-SHF's. A CPF or NAPEIFP origin leaves it null. Kept, because renaming a column is not additive; a later programme with its own request total should use `RequestedAmount`. |
| `CbsLoanId`, `CbsLoanAccountNumber`, `CbsClientId`, `RepaymentAccountNumberMasked`, `RepaymentAccountRef` | Yes | |
| `BookingDate`, `DisbursementDate`, `DisbursementDateFromCoreBanking`, `DebitHistoryReadThrough`, `Status`, `Version` | Yes | |

The child records (`FacilityBookingAttempt`, `FacilityDrawdown`, `FacilityBookingRequest`) and the servicing records
(`LoanFinancialEvent`, `LoanBalanceProjection`, `ScheduleVersion`, `ServicingReconciliationException`,
`FinancialPostingInstruction`, `GlPostingReconciliation`, `ApprovalRequest`) hold no FAC, EOP, farmer or season
field. EOPs, farmers and suppliers stay on the RH-SHF case (`RhshfCreditProfile`, `RhshfFinancingEop`,
`RhshfScheduleFarmer`) and reach the servicing side only as identifiers on the portal's `FACILITY_BOOKED` block.

Finding: the core is programme-neutral except the one nullable `ApprovedEopAmount` name. No FAC field is required by
any shared rule.

## 3. Where programmes plug in today

| Plug-in point | Code | RH-SHF | NAMP | Corporate | CPF | NAPEIFP |
|---|---|---|---|---|---|---|
| Origin (case → facility) | `FacilityOrigins.ForRhshf/ForNamp/ForCorporate` | Built | Built | Built | Missing (no CPF case aggregate) | Missing (no NAPEIFP case aggregate) |
| Booking handler | `BookRhshfDisbursementHandler`, NAMP and corporate handlers, all through `FacilityBookingGate` | Built | Built | Built | Missing | Missing |
| Borrower type | `FacilityBorrowerType` | Fac | Individual / Corporate | Individual / Corporate | CooperativeMember (and Cooperative) exist | Esp exists |
| Programme-product mapping | `ProgrammeProductMapping` (codes `CORPORATE`, `NAMP`, programme codes) | Built | Built | Built | Configuration only | Configuration only |
| Product version eligibility | `LoanProductVersion.EligibleBorrowerTypes`, `RepaymentChannels` | Built | Built | Built | Configuration only | Configuration only |
| Switch scope | `FinancialSwitch.ProgrammeScope`, `ProductScope` | Built | Built | Built | Built (`CpfRepaymentAdapterEnabled` registered, off) | Built (`NapeifpRepaymentAdapterEnabled` registered, off) |
| Approval matrix and delegations | `ApprovalMatrixVersion` rules, `ApprovalDelegation` programme, cross-programme refusal | Built | Built | Built | Configuration only | Configuration only |
| Posting account mapping | `PostingAccountMapping` per transaction type and programme | Built (BOA to enter) | Built (BOA to enter) | Built (BOA to enter) | Configuration only | Configuration only |
| Posting source rules | `PostingReadiness.Static`: portal source only on RH-SHF facilities; no grain on corporate loans; programme of instruction, approval and facility must agree | Built | Built | Built | Missing (member structure, LR-019) | Missing (ESP borrower, lease collections, LR-019) |
| Portal events | `programme`, `participantType` (`FAC`, `COOPERATIVE_MEMBER`, `ESP`, `INDIVIDUAL`, `COOPERATIVE`, `CORPORATE`) | Built | — (NAMP has its own partner callback) | — | Wire value ready | Wire value ready |

Tests that hold the separation: `ApprovalEngineTests.MC_021_and_DOD_10_cross_programme_access_is_denied`,
`PostingControlsTests.PROG_POST_and_DOD_10_*`, `PostingOrchestratorTests.CBS_024_*`,
`PortalServicingReadTests.A_loan_on_another_track_is_never_served_to_the_portal`,
`ProductVersionTests.AP_03_CP_11_One_product_serves_two_programmes_by_mapping_without_creating_any_liability`,
`ProductVersionTests.CP_08_A_FAC_is_eligible_only_for_a_product_version_that_lends_to_FACs`.

## 4. CPF and NAPEIFP: what each needs (AC-10)

| Need | CPF (cooperative members) | NAPEIFP (energy service providers) | Reuse | New in LR-019 |
|---|---|---|---|---|
| Legal borrower | Each member (`CooperativeMember`); the cooperative as guarantor or aggregator | The ESP (`Esp`) | `CreditFacility` borrower fields, one per facility | An origin that creates one facility per member under one cooperative case |
| Case and credit decision | Not in the CRMS today; depends on portal issue #106 | Not in the CRMS today | Committee, workflow, offer letters (corporate pattern) | A case aggregate or an intake that maps to an existing one; BOA to decide which |
| Booking | Member booking trigger (LR-003 FR-009, BK-17, AC-12) | ESP booking trigger (BK-18, AC-13) | `FacilityBookingGate`, booking requests, drawdowns, `BookApprovedLoanAsync` | The trigger and its readiness conditions |
| Guarantees | Cooperative guarantee per member | — | Guarantor records exist on each track's case, not on the facility | Linking the cooperative's guarantee to each member facility |
| Repayment channels | Cash (member or cooperative pays) | Farmer lease collections into a collection or virtual account, matched to the ESP's loan | LR-010 collection route (Wave C), matching queue, approval engine, posting orchestrator | The lease-collection matching rules and the virtual-account feed |
| Schedules | Core banking product per programme | Core banking product per programme | Schedule versions, reschedule | None |
| Portal | CPF portal (none in the CRMS yet) | NAPEIFP portal (none yet) | The servicing envelope already carries `programme` and `participantType`; the webhook outbox is per consumer (`RhshfCallbackAttempt` today) | A delivery target per programme portal, or confirmation that one portal serves all |
| Reporting | Portfolio by programme (LR-017) | same | — | LR-017 |

Assessment: the servicing core (facility, mirror, projection, reconciliation, schedules, approvals, postings, GL)
needs no change for CPF or NAPEIFP. What each needs is an origination path, a booking trigger and, for NAPEIFP, the
lease-collection matching on top of the Wave C collection route. None of those is started; all are LR-019 (Wave E)
and wait on BOA's decisions on the CPF pilot structure and on portal issue #106.

## 5. Options compared (LR-001 step 4)

| | Option A: extend the CRMS modules (chosen) | Option B: a separate loan-servicing service |
|---|---|---|
| Financial consistency | One database transaction for a facility and its records; DB constraints enforce once-only | Cross-service messages for every booking and posting; more places for duplicates |
| Integration risk | Reuses the one core banking client, the one portal outbox | A second core banking client and a second outbox to keep in step |
| Security | One staff identity and role model; maker-checker by user id across all approvals | Identity and roles shared across services |
| Delivery | Waves A and B built in this repository | Not started |
| Operational complexity | Two hosts already run the workers safely (DB guards) | A third deployable |

Option A was taken. It stays reversible: the servicing code talks to core banking and the portal only through
`IFineractDirectService` and the outbox, so it could be moved out later without changing its rules.

## 6. Open points for BOA

1. CPF: which entity is the borrower of record in the pilot (member or cooperative), and does #106 deliver the
   member list to the CRMS?
2. NAPEIFP: where farmer lease collections land (a virtual account per ESP, or one collection account with
   references), and who matches them.
3. Whether a later programme should get its own request-total field rather than reuse `RequestedAmount`.
