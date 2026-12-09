# CRMS-LR-018 (CRMSQA#22): integration of the loan repayment module with CRMSQA #1 to #4

This is the CRMS half of LR-018: Deliverables A to G of §23, the reuse matrix, the canonical identifiers, the compatibility
design, the evidence, the staging UAT matrix and the API contract inventory. The portal team's RH-SHF half is their comment of
17 Nov on #22; it is referred to where the two meet, never restated as ours.

**The rule behind every line.** Core banking (the Fineract fork) stays the official ledger, schedule engine and GL. The CRMS
mirrors, approves, orchestrates, reconciles and reports. Nothing here, or anywhere in LR-001 to LR-020, gives the CRMS a second
balance, a second borrower record, a second facility register or a second approval engine.

**How this document stays true.** The API inventory at the end is generated from the controllers by
`tests/CRMS.API.Tests/ApiInventoryTests.cs`; the build fails when a route, its sign-in or its roles change and this document
does not (regenerate with `LR018_WRITE=1`). The #1 to #4 contracts are frozen field by field in
`tests/CRMS.API.Tests/Contracts/lr018-frozen-contracts.json`. The lifecycle and event mappings are code
(`src/CRMS.Application/Integration/IntegrationMaps.cs`) with tests that fail when a new state appears unmapped.

---

## A. CRMSQA #1 to #4: what exists in the CRMS (§2)

None of the four is closed, and none is treated as complete because of its label. Status is from the code on `loan-repayment`
(Waves A to D merged, on TEST) and the issue threads.

### #1 RH-SHF ↔ CRMS status synchronisation, credit decision notifications and FAC communication

| Item | CRMS evidence |
|---|---|
| Issue | adeoluwagbemiga/CRMSQA#1, open, `status:ready-for-qa` |
| Objective | The portal knows where its case is in the CRMS (credit status, version, deadline, reason) and the FAC is told by email. |
| Modules | `Application/Rhshf/Webhooks` (`RhshfWebhookPayloadBuilder`, `RhshfPortalStateBuilder`), `Infrastructure/ExternalServices/Rhshf` (`RhshfCallbackService`, `RhshfCallbackDispatcher`), `RhshfCallbackBackgroundService`, `RhshfSubmissionController.Status`, the FAC emails |
| Entities and tables | `RhshfCreditProfiles`, `RhshfStatusHistories` (the state version is its row count), `RhshfCallbackAttempts` (outbox: one row per attempt, the event id kept across retries), `RhshfReasonCodes` |
| Migrations | `AddRhshfCallbackAttempts` (2026-09-02), `AddRhshfStatusHistory` (2026-09-22), `AddRhshfReasonCodes` (2026-11-04) |
| APIs | Inbound `GET v1/credit-profiles/{reference}/status`, `POST v1/credit-profiles/{reference}/token` (X-Api-Key). Outbound webhook to the case's `callbackUrl` |
| Events | `SUBMITTED_FOR_REVIEW`, `CORRECTION_REQUIRED`, `CORRECTION_SUBMITTED`, `OFFER_READY`, `OFFER_ACCEPTED`, `DECIDED`; `schemaVersion` 1, `stateVersion`, `creditStatus`, `actionDeadline`, `statusReasonCode` |
| Security | V1 `X-CRMS-Signature` (HMAC of the body) and V2 `X-CRMS-Signature-V2` (HMAC of `{timestamp}.{body}`) with `X-CRMS-Timestamp`; key rotation and V1 retirement behind switches (LR-006) |
| Permissions | Partner key for the inbound calls; staff resend from Workflow > Portal updates |
| Known defects | 23 Nov: a second copy of the CRMS on the staging data sent DECIDED with a placeholder secret (401 BadSignature). Fixed 27 Nov: only Production hosts send (`RhshfCallbackSenderEnvironmentTests`) |
| Tests | `RhshfWebhookPayloadBuilderTests`, `RhshfCallbackDispatcherTests`, `RhshfCallbackServiceTests`, `GetRhshfCaseStatusHandlerTests`, `RhshfPortalV1FieldNamesTests`, `RhshfReasonCodeTests`; LR-018 `Lr018ContractRegressionTests.INT_001_*` |
| Deployment | Production and TEST. The portal's handling of the new status contract (`CrmsUseCreditStatusContract`) is **off** in production (portal, 17 Nov) |
| Reuse for LR | The webhook, outbox, signer, event-id and state-version rules carry every LR-006 event family (L18-RISK2: new types at schema version 1) |
| Changes for LR | None to existing messages. DECIDED (APPROVED) gains `loanNumber` and `disbursementDate` only while `ServicingPortalEventsEnabled` is on |

### #2 RH-SHF credit offer, itemised EOP financing and supplier fulfilment authorisation

| Item | CRMS evidence |
|---|---|
| Issue | adeoluwagbemiga/CRMSQA#2, open, `status:needs-info` |
| Objective | An offer per EOP line, versioned and accepted by the FAC, booked once, with supplier release left to the portal and BOA. |
| Modules | `RhshfOffer`, the offer letter and KFS builders (`RhshfOfferDocumentDataBuilder`), `RatifyRhshfCaseCommand`, `BookRhshfDisbursementCommand`, the pre-deployment gate, `FacilityOrigins.ForRhshf` |
| Entities and tables | `RhshfOffers`, `RhshfOfferDocuments`, `RhshfFinancingEops`, `RhshfEopAmendments`, `RhshfDisbursements` (unique booking index), `CreditFacilities` (LR-003) |
| Migrations | `AddRhshfRatificationAndOffer`, `AddRhshfOfferDocuments`, `AddRhshfItemisedFinancing`, `AddRhshfFinancingEops`, `AddRhshfOfferTerms`, `AddRhshfOfferValidity`, `AddRhshfEopAmendments` |
| APIs | `POST v1/credit-profiles` (the itemised financing block); outbound `OFFER_READY`, `OFFER_ACCEPTED`, `DECIDED` |
| Events | `CREDIT_APPROVED` is sent only after booking and disbursement; no update authorises supply (#2 item 9) |
| Permissions | Ratification by a Final Approver; booking by the disbursement officers; a financed service with no provider blocks issue unless a Final Approver overrides with a reason |
| Known defects | Grandbai v5 booked on the wrong TEST product (30 Oct), fixed by the single-payment product check at appraisal and before booking |
| Tests | `OfferAcceptanceHandlerTests`, `RatifyRhshfCaseHandlerTests`, `BookRhshfDisbursementHandlerTests`, `RhshfOfferDocumentPdfTests`, `RhshfDisbursementUniqueBookingIndexTests`; LR-018 `Lr018ContractRegressionTests.INT_002_*` |
| Deployment | Production and TEST; `CrmsGateSupply` on in production (portal) |
| Reuse for LR | The facility (LR-003) is built from the accepted offer by `FacilityOrigins`; booking uses the accepted offer's terms (switch `RhshfBookOnAcceptedOfferTerms`) |
| Changes for LR | D1 default: `CREDIT_APPROVED` is unchanged and `FACILITY_BOOKED` is added. Moving the supply trigger (L18-RISK1) needs BOA's decision |

### #3 RH-SHF portal changes from #1 and #2

| Item | CRMS evidence |
|---|---|
| Issue | adeoluwagbemiga/CRMSQA#3, open, `status:portal-side` |
| Objective | The portal's half of #1 and #2: status display, payload additions, permanent refusals. |
| CRMS half | Accepts the additive payload fields (EOP reference, revision, approval date, snapshot hash, pack size, price version, provider); answers the documented permanent refusals `409 eop_on_another_case`, `409 eop_changed`, `409 amendment_refused`, `404 case_not_found` |
| Tables | `RhshfFinancingEops` (EOP id indexes), `RhshfEopAmendments`, `RhshfScheduleFarmers` |
| Migrations | `AddRhshfEopHashCheck`, `AddRhshfEopIdIndexes`, `AddRhshfLinePriceVersion`, `AddRhshfFinancingSliceBDetail`, `AddRhshfScheduleFarmers` |
| Tests | `RhshfEopOnAnotherCaseTests`, `RhshfEopAmendmentTests`, `RhshfEopSnapshotHashTests`, `SubmitConsolidatedEopIdempotencyTests`; LR-018 `INT_003_*` |
| Deployment | Production; the portal's Slice A switched off in production |
| Changes for LR | None. The submission path reads no financial switch, so no LR switch can change it (`INT_003_the_submission_path_reads_no_switch_*`) |

### #4 Farmer 360: party-exposure lookup by BVN, NIN and NUBAN

| Item | CRMS evidence |
|---|---|
| Issue | adeoluwagbemiga/CRMSQA#4, open, `status:needs-info` |
| Objective | A BOA-only view of a farmer's CRMS exposure as borrower, guarantor, signatory, director or schedule beneficiary. |
| Modules | `PartyExposureService`, `PartyExposureRules`, `PartyExposureController`, `PartyExposureBatchWorker`, `PartyExposureRateLimiter`; the customer credit check (`CustomerCheckService`) uses it for its exposure section |
| Tables | `PartyExposureLookupLogs` (hashed identifiers only), `PartyExposureBatches`; `CustomerChecks`, `ApiConsumers` |
| Migrations | `AddPartyExposureLookup` (2026-10-29), `AddCustomerCheck`, `AddCustomerCheckJobs`, `AddApiConsumerSetupLinks` |
| APIs | `POST api/v1/party-exposure/lookup`, `lookup-batch`, `GET lookup-batch/{batchId}`; `api/v1/customer-credit-check` (X-Api-Key, request signature) |
| Permissions | Portal key; the portal's Sensitive permission on its side; every lookup audited |
| Switches | Portal side `Crms:PartyExposureLookupEnabled` off. The CRMS corrections `ExposureOverdueFromCoreBanking` and `RhshfCoreBankingDisbursementDate` (CRMSQA#9) change the overdue amount and disbursement date on purpose |
| Tests | `PartyExposureServiceTests`, `PartyExposureRulesTests`, `CustomerCheckServiceTests`; LR-018 `INT_004_*` |
| Changes for LR | None. The lookup is not a facility register; booking uses it for the exposure check (`FacilityExposureCheckAtBooking`) |

---

## B. Reuse matrix (§3, §7 to §15)

| Capability | Existing | LR extension | Decision |
|---|---|---|---|
| Borrower identity | RH-SHF FAC id from the portal; corporate customer number; NAMP applicant | `BorrowerPartyLink` cross-reference of identifiers only; `CanonicalReferenceResolver` | Reuse; extend with identifiers only |
| Credit application, assessment, decision | `RhshfCreditProfile`, `LoanApplication`, `NampApplication` workflows | Mapped onto the logical lifecycle (`CreditLifecycleMap`) | Reuse unchanged |
| Approved offer | `RhshfOffer`, `OfferLetter`, the NAMP offer | The facility records the offer id and version | Reuse |
| Facility booking (§7) | RH-SHF disbursement, corporate and NAMP booking | `CreditFacility`, booking attempts, readiness, maker-checker request (LR-003) | Extend: one register |
| Schedules (§8) | Core banking's schedule | `ScheduleVersion` copies with fingerprints (LR-004); no programme calculator | Extend |
| Subledger and balance (§9) | Core banking | `LoanFinancialEvent` mirror and `LoanBalanceProjection` (LR-005), one per facility for every programme | New, single |
| Posting (§13) | Core banking booking calls | `FinancialPostingOrchestrator` (LR-013) makes every write to core banking | New, single |
| Repayment channels (§11, §12) | None | Cash routes (LR-010), grain (LR-007 to 009), mixed reservation (LR-011), all into the one orchestrator and mirror | New |
| Maker-checker (§13) | Committee, switch and scoring maker-checker | `ApprovalRequest` engine with IC/FC stages (LR-012), no administrator bypass | New, single |
| Corrections and exceptions (§13) | None | `FinancialCorrectionService` and the one `ServicingReconciliationException` register (LR-014) | New, single |
| Historical loans (§14) | None | Historical onboarding (LR-015) links existing core banking loans | New |
| Reporting (§15) | Dashboards | FAC statements (LR-016) and portfolio (LR-017) read the same projection | Extend |
| Webhook, outbox, poll (§10) | #1's signed webhook, `RhshfCallbackAttempts`, the status poll | New event families at schema version 1 on the same channel | Reuse |
| Party exposure | #4's lookup | The exposure check at booking | Reuse |
| Notifications and audit | Email, bell, `AuditService` | The same services | Reuse |
| Feature activation (§20) | Configuration flags | `FinancialSwitch` registry: per environment, programme and product, two people | New, single |

---

## C. Integration architecture (§3 to §6)

### Shared services and programme policies

Shared, one implementation each: the identity cross-reference, the credit workflows (per track, unchanged), the facility
register, schedule versions, the mirror and projection, the posting orchestrator, reconciliation and the one exception register,
the approval engine, audit, notifications and the switch registry. Programme-specific, as configuration only: product versions and
their programme mappings (LR-002), approval matrix rules per programme (LR-012), posting account mappings per programme (LR-013),
switch scopes and servicing policies. CPF and NAPEIFP slot in through `SwitchProgrammes.Canonical` and the adapters of LR-019.
There is no programme ledger: `Lr018DatabaseCompatibilityTests.L18_DB_one_table_each_*` fails if a table name joins a ledger
word to a programme name.

### Financial authority

| Fact | Authority | CRMS role |
|---|---|---|
| Loan balance, schedule, GL | Core banking | Mirrors and reconciles; holds differences as exceptions |
| Credit decision and offer | CRMS | Owns |
| Booking | Core banking books; the CRMS approves and records | `CreditFacility`, booking attempts |
| Repayment posting | Core banking posts; the CRMS approves and orchestrates | Orchestrator, read-back confirmation |
| EOP, farmer, supplier, distribution | RH-SHF portal | Receives snapshots; never edits them |

### Canonical identifiers (§5)

| Identifier | Where it lives | Uniqueness | Resolver kind |
|---|---|---|---|
| CRMS borrower id | `BorrowerPartyLink.Id`, borrower key `{source}:{participant}` | unique (SourceSystem, ExternalPartyId) and (SourceSystem, CbsClientId) | `ParticipantId`, `CbsClientId` |
| Legal borrower type | `CreditFacility.BorrowerType`, `BorrowerPartyLink.LegalBorrowerType` | stored by name | returned |
| Programme id | `CreditFacility.Programme`; canonical code `SwitchProgrammes.Of` | — | returned |
| Programme participant id | `CreditFacility.BorrowerPartyId` (FAC id, customer number) | per source system, above | `ParticipantId` |
| Credit application id | `CreditFacility.SourceId` (profile or application id), `SourceReference` | unique (Track, SourceId, Cycle) | `CreditApplicationId`, `CaseReference` |
| Approved offer id | `CreditFacility.OfferId`, `OfferVersion` | — | `OfferId` |
| Facility id | `CreditFacility.Id`, `FacilityReference` | unique reference | `FacilityId`, `FacilityReference` |
| Core banking reference | `CbsLoanId`, `CbsLoanAccountNumber`, `CbsClientId` | unique `CbsLoanId` | `CbsLoanId`, `CbsLoanAccountNumber`, `CbsClientId` |
| Repayment schedule id | `ScheduleVersion.Id` | one active per facility | `ScheduleVersionId` |
| Financial event id | `LoanFinancialEvent.Id`; core banking's transaction id | unique per core banking transaction and revision | `FinancialEventId` |
| Repayment transaction reference | `LoanFinancialEvent.ExternalId`, `FinancialPostingInstruction.Reference` | unique external id (core banking's rule) | `RepaymentTransactionReference` |
| Source system | `LoanFinancialEvent.SourceSystem`, `PostingSourceSystem`, `CanonicalSourceSystems` | — | returned |
| Correlation id | posting, projection, booking request, servicing event | — | carried |
| Portal ids | RH-SHF submission id, FAC id, EOP ids, event ids | the event id is kept across an attempt chain | `PortalSubmissionId`, `ParticipantId` |

`GET api/crms/canonical-references?kind=&value=` (staff) returns every facility an identifier names with all of the above.
There is no kind for a name, phone, email or contact person, so none can be used as a key; one identifier naming two borrowers
returns both, flagged `spansBorrowers`, never merged. The cross-reference is written by the nightly reconciliation (and by
`POST api/crms/canonical-references/link-borrowers`) behind `CanonicalBorrowerLinks`, seeded off. A facility that would map a
participant to a second client, or a client to a second participant, is raised as `BorrowerIdentityConflict` in the exception
register for a person, and the link already held stays.

### Borrower model per programme (§4)

| Programme | Legal borrower | CRMS record |
|---|---|---|
| RH-SHF | The FAC | `BorrowerType = Fac`, participant = the portal's FAC id, linked to its credit profile and facility (`INT_009_*`) |
| CPF | The cooperative, with member-level booking available (agreed default) | `Cooperative` or `CooperativeMember`, each its own participant and client; a member's liability is never inferred from membership (adapters: LR-019) |
| NAPEIFP | The ESP | `Esp`; farmer lease-to-own obligations are not CRMS facilities unless BOA books one (LR-019) |
| GMP | No new borrower | Offsets name an existing facility; a warehouse receipt never creates a borrower or a facility (`INT_012_*`) |

### Lifecycle mapped to the CRMS's states (§6)

`CreditLifecycleMap` maps every member of `RhshfCaseStatus` / `RhshfInternalStage`, `LoanApplicationStatus`,
`NampApplicationStatus` and `CreditFacilityStatus`; a new member fails `INT_007_*` until it is placed.

| Logical stage | RH-SHF | Corporate | NAMP | Facility |
|---|---|---|---|---|
| Programme application | Received | — | Received, RecallPending | — |
| Credit application | ProfilingPending, ProfilingInProgress, InfoRequired | Draft, Submitted, DataGathering | Draft, Submitted | — |
| Credit assessment | Appraisal, LegalClearance, RiskReview | BranchReview to CreditReview | FinancialAppraisal, RiskReview | — |
| Credit decision | CommitteeVoting, Ratification | committee states, FinalApproval, Approved, Ratification | committee tiers, Ratification | — |
| Approved offer | OfferGenerated, AwaitingOfferAcceptance, PreDeploymentVerification | OfferGenerated, OfferAccepted, SecurityPerfection, SecurityApproval | OfferGenerated, OfferAccepted, LegalClearance, LegalReturned, PreDeploymentVerification | — |
| Facility booking | Disbursement | DisbursementPending to Disbursement | Deployment | BookingRequested, BookingPending, PendingReconciliation; Booked or Active with no drawn principal |
| Confirmed disbursement | Active (status Approved) | Disbursed | — | drawn principal above zero |
| Repayment schedule | — | — | — | an active schedule version |
| Repayment processing | — | — | Active | a confirmed repayment mirrored |
| Loan settlement | Closed | Closed | Closed | Settled, Overpaid |
| Ended | Declined, Expired, Cancelled | rejections, Cancelled, RatificationDeclined | declines, OfferLapsed | Cancelled, BookingFailed |

An approved offer never becomes a booked facility (`INT_007_*`), and a booked, undisbursed facility has no drawn principal
(`INT_008_*`).

---

## D. Compatibility design (§16 to §20)

### Database (§16)

| Check | Finding |
|---|---|
| Duplicate borrower entities | None: no borrower table was added; `BorrowerPartyLinks` holds identifiers only |
| Duplicate credit applications | None: three tracks, three aggregates, one per case; RH-SHF refuses an EOP already on another case |
| Duplicate facility tables | None: `CreditFacilities` for every track (unique reference, (track, source, cycle), core banking loan id) |
| Duplicate financial events | None: `LoanFinancialEvents` unique on the core banking transaction and revision |
| Duplicate schedules | `ScheduleVersions` only; core banking stays the schedule engine |
| Duplicate permission stores | None: the CRMS's one Identity store of users and roles |
| Conflicting programme ids | The portal's codes (RH-SHF-DRY-2026) and the switch codes (RHSHF) are reconciled by `SwitchProgrammes.Canonical` |
| Legacy foreign keys | NAMP committee reviews keep `LoanApplicationId = Guid.Empty` (CLAUDE.md); nothing in LR reads that column |
| Missing unique constraints | Added: `BorrowerPartyLinks` (SourceSystem, ExternalPartyId) and (SourceSystem, CbsClientId) |
| Migrations | Additive only; `L18_DB_no_migration_drops_or_renames_a_financial_table_*` scans every migration |

### APIs (§17)

The inventory below lists every operation with its audience, sign-in, roles, version and shapes. The #1 to #4 routes are marked
in its last column and frozen in `lr018-frozen-contracts.json`.

**Deprecation policy.** A #1 to #4 field, operation or way of signing in is never removed or changed in place. A breaking change
ships as a new versioned route (`v2/...`) beside the old one; the old route keeps working until the portal confirms in writing
that it has moved and BOA approves its removal, with at least one full season's notice. Additive fields are allowed and are
optional to the consumer. Duplicate financial commands are refused by the database: the portal's ids (allocation id, bank line,
request id, event id) are unique keys.

### Events (§18)

| Canonical event | Existing contract | How it is told apart | Switch |
|---|---|---|---|
| CreditApplicationSubmitted | `POST v1/credit-profiles` (inbound) | the submission | always |
| CreditDecisionRecorded | `DECIDED` | `decision.outcome` DECLINED or INFO_REQUIRED | always |
| CreditOfferApproved | `OFFER_READY` | `creditStatus` OFFER_READY; never releases supply | always |
| FacilityBooked | `FACILITY_BOOKED` | the facility block | ServicingPortalEventsEnabled |
| DisbursementConfirmed | `DECIDED` (APPROVED); later drawdowns `FACILITY_DRAWDOWN_CONFIRMED` | `creditStatus` CREDIT_APPROVED | always |
| RepaymentScheduleActivated | `SCHEDULE_ACTIVATED` | the schedule block | ScheduleVersionsEnabled and ServicingPortalEventsEnabled |
| CashRepaymentConfirmed | `REPAYMENT_CONFIRMED` | repayment source CASH | ServicingPortalEventsEnabled |
| GrainDebtOffsetConfirmed | `REPAYMENT_CONFIRMED` | repayment source GRAIN | ServicingPortalEventsEnabled |
| FinancialPostingReversed | `REPAYMENT_REVERSED` | the reversal block | ServicingPortalEventsEnabled |
| FacilitySettled | `FACILITY_SETTLED` | the settlement block | ServicingPortalEventsEnabled |

Each is one event type for every programme; the programme and participant type are fields on it (`INT_016_*`). The map is
`CanonicalEventMap` in code.

### Security (§19)

No new user store, role store or identity system. Partners sign in with the existing `X-Api-Key` scheme and the portal guard;
staff with the existing bearer token, with roles read from the database at each call. Every money decision goes through the one
approval engine with different people at each stage and no administrator bypass (`INT_018_*`). Programme scope is enforced on
postings, corrections, switches and borrower links (`INT_024_*`).

### Feature activation (§20)

| Requirement | How |
|---|---|
| Programme and product switches | `FinancialSwitch` scopes by programme and product; a scoped switch is off for work that names none |
| Environment rollout | A switch applies only in the environment it was approved for |
| Legacy compatibility mode | Every switch is seeded off, and off is today's behaviour (`INT_001_*`, `INT_004_*`, `INT_025_*`) |
| Controlled pilot | Scope to one programme and product (`INT_026_*`) |
| Rollback and forward fix | Each switch carries its deactivation procedure; turning one off never undoes a posting already sent |
| Reconciliation checkpoints | The nightly reconciliation and the exception register; LR-020's gates |
| Never bypass authority | Two people, by user id, to change a switch; the checkers are system administrators or risk managers |

`ContractSwitchRegister` classes each switch: the CRMSQA#6 to #9 corrections, which change named #1 to #4 output on purpose, and
the rest (the repayment contract), which may only add. `INT_001_and_INT_025_*` and `INT_004_and_INT_025_*` turn the whole
repayment contract on and find #1 to #4 unchanged apart from the documented additions.

---

## E. Implementation evidence

| Row | Test |
|---|---|
| INT-001 | `Lr018ContractRegressionTests.INT_001_and_INT_025_a_case_status_update_is_the_same_*` (six event types), `INT_001_the_status_read_*` |
| INT-002, L18-RISK4 | `Lr018ContractRegressionTests.INT_002_and_L18_RISK4_*` (contract off and on), `INT_002_the_offer_ready_*`, `INT_002_with_the_contract_on_*`, `INT_002_only_production_hosts_send_*` |
| INT-003 | `Lr018ContractRegressionTests.INT_003_*`, and the original `RhshfEopOnAnotherCaseTests` run as part of it |
| INT-004 | `Lr018ContractRegressionTests.INT_004_*` |
| INT-005 to INT-030 | `Lr018IntegrationTests.INT_0nn_*` |
| INT-022, INT-023 | `ApiInventoryTests.INT_022_*`, `Lr018IntegrationTests.INT_023_*` |
| INT-027, INT-028 on real MySQL | `IntegrationRealDbTests` (skipped without Docker); TEST check INT18 in `test-environment-checks.md` |
| L18-DB | `Lr018DatabaseCompatibilityTests` |
| L18-API | `ApiInventoryTests.L18_API_*` |

### The #2 end-to-end proof (L18-RISK4)

What #2 still lacked (portal, 2 Nov and 17 Nov): proof on a live case that each offer and decision update arrives once, with
the same event id on retries and the state version only rising, and that the portal shows the CRMS's status after the offer,
after acceptance and after the decision.

Evidence from the TEST case RHSHF-2026-211529 (the thread on #2, 23 to 27 Nov):

| Update | Event id | Result |
|---|---|---|
| OFFER_READY | `evt_ee03e9981890468fbd0fd1af23a6f20d` | 200, verified (23 Nov 15:24:59 UTC) |
| OFFER_ACCEPTED | `evt_cc8cf011899841bea0f710669a52fd6f` | 200, verified (23 Nov 15:34:01) |
| DECIDED (CREDIT_APPROVED) | `evt_efc970efbedb4d45905e20d1f8a197fa` | Five attempts 401 BadSignature on 23 Nov, sent by a copy without the staging secret; resent 27 Nov 16:32:44, verified, recorded `AlreadyDecided`, the same 773-byte body (SHA-256 `f19176a8…c19f38a3b`) |

The automated proof, `Lr018ContractRegressionTests.INT_002_and_L18_RISK4_*`, replays that case through the CRMS's real outbox,
dispatcher and signer against a receiver built from the portal's stated rules: V2 over `{timestamp}.{body}` with no fall back to
V1, a 5-minute window checked after the signature, the body hash logged, the event id processed once, an older state version
Stale, CREDIT_APPROVED on a decided case AlreadyDecided. With the repayment contract off and on it shows: each update applied
once; the refused attempt and its retry carrying one event id and the same body bytes, with only the timestamp and signature
new; state versions rising across the case; the outbox recording every attempt; only Production hosts sending. With the
contract on, `FACILITY_BOOKED` arrives as a new type at schema version 1 and DECIDED adds the loan number.

Still open, and not the CRMS's to close: the portal's screen check of the status after each step and of the stored terms (the
portal reads through its older field set until `CrmsUseCreditStatusContract` is on), and the FAC inbox check (portal owner).

---

## F. Staging UAT matrix (§22)

The original #1 to #4 acceptance tests are included as they were written, not replaced.

| ID | Scenario | Source | Expected |
|---|---|---|---|
| U18-01 | Case status after submission, offer, acceptance and decision | #1 | `creditStatus` PROFILING_PENDING to OFFER_READY, OFFER_ACCEPTED, CREDIT_APPROVED; state version rising |
| U18-02 | Correction requested and resubmitted | #1 | CORRECTION_REQUIRED with reason code and message, then CORRECTION_SUBMITTED |
| U18-03 | FAC emails: offer ready, accepted, final decision, lapse reminder | #1, #2 item 3 | Delivered to the FAC inbox, listed under Emails to the FAC |
| U18-04 | Itemised offer per EOP line; version 2 supersedes 1 | #2 | The signed copy is stored against the version accepted |
| U18-05 | Approval never releases supply | #2 item 8, L18-RISK1 | Supply waits for the portal's release letter |
| U18-06 | The fresh-case webhook check (event id, state version) | #2, L18-RISK4 | As section E, read from both logs |
| U18-07 | Two EOPs on one case; an EOP on another case | #2 item 16, #3 | Two itemised schedules; `409 eop_on_another_case` |
| U18-08 | EOP amended after the offer | #3 | `409 eop_changed` or `amendment_refused`; the accepted offer unchanged |
| U18-09 | U1 to U12 of #4 (borrower, schedule beneficiary, guarantor, no record, identity conflict, closed, NIN unavailable, CRMS down, rate limit, batch of 500, no permission, log inspection) | #4 §9 | As #4 §9 |
| U18-10 | RH-SHF facility booked from the accepted offer | LR-003 | One facility; FACILITY_BOOKED with the contract on |
| U18-11 | CPF cooperative and member facilities | LR-019 | Separate borrowers |
| U18-12 | NAPEIFP ESP facility | LR-019 | The ESP is the borrower |
| U18-13 | GMP grain repayment | LR-007 to 009 | One repayment under the GMP-offset payment type |
| U18-14 | Cash repayment, own account and collection account | LR-010 | Mirrored once |
| U18-15 | Mixed repayment above the balance | LR-011 | No over-settlement; the excess held |
| U18-16 | Historical FAC loan onboarded | LR-015 | Linked once; nothing posted |
| U18-17 | Reversal | LR-014 | A compensating posting; the original kept |
| U18-18 | CBS/GL reconciliation difference | LR-013 | An exception in the one register |
| U18-19 | A maker approves their own request; an administrator approves | LR-012 | Refused |
| U18-20 | Cross-programme access | LR-018 | Refused |
| U18-21 | API backward compatibility: the portal's current build against TEST with the contract on | LR-018 | No portal change needed |
| U18-22 | A switch on for one programme, then off | LR-020 | Scoped; off restores today's behaviour |
| U18-23 | Canonical borrower links | LR-018 | Check INT18 |

## G. Release readiness

Deployment, gates, monitoring, rollback and BOA approval are LR-020's (CRMSQA#24). For LR-018: the combined migration adds
`BorrowerPartyLinks` only; `CanonicalBorrowerLinks` is seeded off; production posting switches stay off until G8 sign-off; no
production activation is authorised by this document.

---

## API contract inventory (§17)

Generated from the controllers. "#1-#4" marks the routes CRMSQA #1 to #4 own; they are frozen field by field.

<!-- api-inventory:start (generated by tests/CRMS.API.Tests/ApiInventoryTests.cs; do not edit by hand) -->
395 operations in 49 controllers.

#### Corporate loans (staff)

| Method | Route | Controller.Action | Auth | Version | Request | Response | #1-#4 |
|---|---|---|---|---|---|---|---|
| POST | `api/Committee` | Committee.Create | Bearer (CreditOfficer,RiskManager,SystemAdmin) | unversioned | CreateCommitteeReviewRequest | CommitteeReviewDto |  |
| GET | `api/Committee/by-loan-application/{loanApplicationId:guid}` | Committee.GetByLoanApplication | Bearer | unversioned |  | CommitteeReviewDto |  |
| GET | `api/Committee/by-status/{status}` | Committee.GetByStatus | Bearer (CreditOfficer,RiskManager,SystemAdmin) | unversioned |  | List&lt;CommitteeReviewSummaryDto&gt; |  |
| GET | `api/Committee/my-pending-votes` | Committee.GetMyPendingVotes | Bearer | unversioned |  | List&lt;CommitteeReviewSummaryDto&gt; |  |
| GET | `api/Committee/my-reviews` | Committee.GetMyReviews | Bearer | unversioned |  | List&lt;CommitteeReviewSummaryDto&gt; |  |
| GET | `api/Committee/overdue` | Committee.GetOverdue | Bearer (CreditOfficer,RiskManager,SystemAdmin) | unversioned |  | List&lt;CommitteeReviewSummaryDto&gt; |  |
| GET | `api/Committee/{id:guid}` | Committee.GetById | Bearer | unversioned |  | CommitteeReviewDto |  |
| POST | `api/Committee/{id:guid}/close` | Committee.Close | Bearer (CreditOfficer,RiskManager,SystemAdmin) | unversioned |  | CommitteeReviewDto |  |
| POST | `api/Committee/{id:guid}/comments` | Committee.AddComment | Bearer | unversioned | AddCommentRequest | CommitteeReviewDto |  |
| POST | `api/Committee/{id:guid}/decision` | Committee.RecordDecision | Bearer (CommitteeMember,CreditOfficer,RiskManager,SystemAdmin) | unversioned | RecordDecisionRequest | CommitteeReviewDto |  |
| POST | `api/Committee/{id:guid}/members` | Committee.AddMember | Bearer (CreditOfficer,RiskManager,SystemAdmin) | unversioned | AddCommitteeMemberRequest | CommitteeReviewDto |  |
| POST | `api/Committee/{id:guid}/start-voting` | Committee.StartVoting | Bearer (CreditOfficer,RiskManager,SystemAdmin) | unversioned |  | CommitteeReviewDto |  |
| POST | `api/Committee/{id:guid}/vote` | Committee.CastVote | Bearer (CommitteeMember,CreditOfficer,RiskManager,SystemAdmin) | unversioned | CastVoteRequest | CommitteeReviewDto |  |
| GET | `api/Committee/{id:guid}/voting-summary` | Committee.GetVotingSummary | Bearer | unversioned |  | VotingSummaryDto |  |
| GET | `api/LoanPack/download/{id:guid}` | LoanPack.Download | Bearer (CreditOfficer,HOReviewer,RiskManager,CommitteeMember,FinalApprover,SystemAdmin) | unversioned |  | FileContentResult |  |
| POST | `api/LoanPack/generate/{loanApplicationId:guid}` | LoanPack.Generate | Bearer (CreditOfficer,HOReviewer,RiskManager,SystemAdmin) | unversioned |  | LoanPackResultDto |  |
| GET | `api/LoanPack/latest/{loanApplicationId:guid}` | LoanPack.GetLatest | Bearer | unversioned |  | LoanPackDto |  |
| GET | `api/LoanPack/versions/{loanApplicationId:guid}` | LoanPack.GetVersions | Bearer | unversioned |  | List&lt;LoanPackSummaryDto&gt; |  |
| GET | `api/LoanPack/{id:guid}` | LoanPack.GetById | Bearer | unversioned |  | LoanPackDto |  |
| GET | `api/Workflow/by-loan-application/{loanApplicationId:guid}` | Workflow.GetByLoanApplication | Bearer | unversioned |  | WorkflowInstanceDto |  |
| GET | `api/Workflow/definition/{applicationType}` | Workflow.GetDefinition | Bearer | unversioned |  | WorkflowDefinitionDto |  |
| GET | `api/Workflow/my-queue` | Workflow.GetMyQueue | Bearer | unversioned |  | List&lt;WorkflowInstanceSummaryDto&gt; |  |
| GET | `api/Workflow/overdue` | Workflow.GetOverdue | Bearer (RiskManager,SystemAdmin) | unversioned |  | List&lt;WorkflowInstanceSummaryDto&gt; |  |
| GET | `api/Workflow/queue-summary` | Workflow.GetQueueSummary | Bearer (RiskManager,SystemAdmin) | unversioned |  | List&lt;WorkflowQueueSummaryDto&gt; |  |
| GET | `api/Workflow/queue/{role}` | Workflow.GetQueueByRole | Bearer | unversioned |  | List&lt;WorkflowInstanceSummaryDto&gt; |  |
| POST | `api/Workflow/seed-corporate-workflow` | Workflow.SeedCorporateWorkflow | Bearer (SystemAdmin) | unversioned |  | Object |  |
| GET | `api/Workflow/{id:guid}` | Workflow.GetById | Bearer | unversioned |  | WorkflowInstanceDto |  |
| POST | `api/Workflow/{id:guid}/assign` | Workflow.Assign | Bearer | unversioned | AssignWorkflowRequest | WorkflowInstanceDto |  |
| GET | `api/Workflow/{id:guid}/available-actions` | Workflow.GetAvailableActions | Bearer | unversioned |  | List&lt;AvailableActionDto&gt; |  |
| POST | `api/Workflow/{id:guid}/escalate` | Workflow.Escalate | Bearer | unversioned | String | WorkflowInstanceDto |  |
| POST | `api/Workflow/{id:guid}/transition` | Workflow.Transition | Bearer | unversioned | TransitionWorkflowRequest | WorkflowInstanceDto |  |
| POST | `api/Workflow/{id:guid}/unassign` | Workflow.Unassign | Bearer | unversioned |  | WorkflowInstanceDto |  |
| GET | `api/v1/LoanProducts` | LoanProducts.GetAll | Bearer | v1 |  | List&lt;LoanProductSummaryDto&gt; |  |
| POST | `api/v1/LoanProducts` | LoanProducts.Create | Bearer (SystemAdmin,RiskManager) | v1 | CreateLoanProductRequest | LoanProductDto |  |
| GET | `api/v1/LoanProducts/code/{code}` | LoanProducts.GetByCode | Bearer | v1 |  | LoanProductDto |  |
| GET | `api/v1/LoanProducts/type/{type}` | LoanProducts.GetByType | Bearer | v1 |  | List&lt;LoanProductSummaryDto&gt; |  |
| GET | `api/v1/LoanProducts/type/{type}/active` | LoanProducts.GetActiveByType | Bearer | v1 |  | List&lt;LoanProductSummaryDto&gt; |  |
| GET | `api/v1/LoanProducts/{id:guid}` | LoanProducts.GetById | Bearer | v1 |  | LoanProductDto |  |
| PUT | `api/v1/LoanProducts/{id:guid}` | LoanProducts.Update | Bearer (SystemAdmin,RiskManager) | v1 | UpdateLoanProductRequest | LoanProductDto |  |
| POST | `api/v1/LoanProducts/{id:guid}/activate` | LoanProducts.Activate | Bearer (SystemAdmin,RiskManager) | v1 |  | Void |  |
| POST | `api/v1/LoanProducts/{id:guid}/pricing-tiers` | LoanProducts.AddPricingTier | Bearer (SystemAdmin,RiskManager) | v1 | AddPricingTierRequest | PricingTierDto |  |
| GET | `api/v1/LoanProducts/{id:guid}/versions` | LoanProducts.GetVersions | Bearer (SystemAdmin,RiskManager) | v1 |  | ProductRegisterEntryDto |  |
| GET | `api/v1/advisory/by-loan-application/{loanApplicationId}/history` | Advisory.GetHistoryByLoanApplication | Bearer | v1 |  | List&lt;CreditAdvisorySummaryDto&gt; |  |
| GET | `api/v1/advisory/by-loan-application/{loanApplicationId}/latest` | Advisory.GetLatestByLoanApplication | Bearer | v1 |  | CreditAdvisoryDto |  |
| POST | `api/v1/advisory/generate` | Advisory.Generate | Bearer | v1 | GenerateAdvisoryRequest | CreditAdvisoryDto |  |
| GET | `api/v1/advisory/{id}` | Advisory.GetById | Bearer | v1 |  | CreditAdvisoryDto |  |
| GET | `api/v1/advisory/{id}/score-matrix` | Advisory.GetScoreMatrix | Bearer | v1 |  | ScoreMatrixDto |  |
| POST | `api/v1/collaterals` | Collateral.Add | Bearer | v1 | AddCollateralApiRequest | CollateralDto |  |
| GET | `api/v1/collaterals/by-loan-application/{loanApplicationId}` | Collateral.GetByLoanApplication | Bearer | v1 |  | List&lt;CollateralSummaryDto&gt; |  |
| GET | `api/v1/collaterals/ltv/{loanApplicationId}` | Collateral.CalculateLTV | Bearer | v1 |  | LTVCalculationDto |  |
| GET | `api/v1/collaterals/{id}` | Collateral.GetById | Bearer | v1 |  | CollateralDto |  |
| POST | `api/v1/collaterals/{id}/approve` | Collateral.Approve | Bearer | v1 | ApproveCollateralApiRequest | CollateralDto |  |
| POST | `api/v1/collaterals/{id}/perfection` | Collateral.RecordPerfection | Bearer | v1 | RecordPerfectionRequest | CollateralDto |  |
| PUT | `api/v1/collaterals/{id}/valuation` | Collateral.SetValuation | Bearer | v1 | SetCollateralValuationRequest | CollateralDto |  |
| GET | `api/v1/core-banking/accounts/{accountNumber}` | CoreBanking.GetAccountInfo | Bearer | v1 |  | AccountInfoDto |  |
| GET | `api/v1/core-banking/accounts/{accountNumber}/statement` | CoreBanking.GetAccountStatement | Bearer | v1 |  | AccountStatementDto |  |
| GET | `api/v1/core-banking/corporate/{accountNumber}` | CoreBanking.GetCorporateAccountData | Bearer | v1 |  | CorporateAccountDataDto |  |
| POST | `api/v1/credit-bureau/loan-applications/{loanApplicationId}/process` | CreditBureau.ProcessLoanCreditChecks | Bearer | v1 | ProcessCreditChecksRequest | CreditCheckBatchResultDto |  |
| POST | `api/v1/credit-bureau/loan-applications/{loanApplicationId}/queue` | CreditBureau.QueueLoanCreditChecks | Bearer | v1 | ProcessCreditChecksRequest | CreditChecksQueued |  |
| POST | `api/v1/credit-bureau/reports` | CreditBureau.RequestReport | Bearer | v1 | RequestBureauReportRequest | BureauReportDto |  |
| GET | `api/v1/credit-bureau/reports/by-loan-application/{loanApplicationId}` | CreditBureau.GetByLoanApplication | Bearer | v1 |  | List&lt;BureauReportSummaryDto&gt; |  |
| GET | `api/v1/credit-bureau/reports/{id}` | CreditBureau.GetById | Bearer | v1 |  | BureauReportDto |  |
| GET | `api/v1/credit-bureau/search` | CreditBureau.SearchByBVN | Bearer | v1 |  | BureauSearchResultDto |  |
| POST | `api/v1/financial-statements` | FinancialStatements.Create | Bearer | v1 | CreateFinancialStatementRequest | FinancialStatementDto |  |
| GET | `api/v1/financial-statements/by-loan-application/{loanApplicationId}` | FinancialStatements.GetByLoanApplication | Bearer | v1 |  | List&lt;FinancialStatementSummaryDto&gt; |  |
| GET | `api/v1/financial-statements/by-loan-application/{loanApplicationId}/trend` | FinancialStatements.GetRatiosTrend | Bearer | v1 |  | FinancialRatiosTrendDto |  |
| GET | `api/v1/financial-statements/{id}` | FinancialStatements.GetById | Bearer | v1 |  | FinancialStatementDto |  |
| PUT | `api/v1/financial-statements/{id}/balance-sheet` | FinancialStatements.SetBalanceSheet | Bearer | v1 | SubmitBalanceSheetRequest | FinancialStatementDto |  |
| PUT | `api/v1/financial-statements/{id}/cash-flow-statement` | FinancialStatements.SetCashFlowStatement | Bearer | v1 | SubmitCashFlowStatementRequest | FinancialStatementDto |  |
| PUT | `api/v1/financial-statements/{id}/income-statement` | FinancialStatements.SetIncomeStatement | Bearer | v1 | SubmitIncomeStatementRequest | FinancialStatementDto |  |
| POST | `api/v1/financial-statements/{id}/submit` | FinancialStatements.Submit | Bearer | v1 |  | FinancialStatementDto |  |
| POST | `api/v1/financial-statements/{id}/verify` | FinancialStatements.Verify | Bearer | v1 | VerifyFinancialStatementRequest | FinancialStatementDto |  |
| GET | `api/v1/guarantors/by-bvn/{bvn}` | Guarantors.GetByBVN | Bearer | v1 |  | List&lt;GuarantorSummaryDto&gt; |  |
| GET | `api/v1/guarantors/by-loan-application/{loanApplicationId}` | Guarantors.GetByLoanApplication | Bearer | v1 |  | List&lt;GuarantorSummaryDto&gt; |  |
| POST | `api/v1/guarantors/individual` | Guarantors.AddIndividual | Bearer | v1 | AddIndividualGuarantorRequest | GuarantorDto |  |
| GET | `api/v1/guarantors/{id}` | Guarantors.GetById | Bearer | v1 |  | GuarantorDto |  |
| POST | `api/v1/guarantors/{id}/approve` | Guarantors.Approve | Bearer | v1 | ApproveGuarantorApiRequest | GuarantorDto |  |
| POST | `api/v1/guarantors/{id}/credit-check` | Guarantors.RunCreditCheck | Bearer | v1 | CreditCheckApiRequest | GuarantorCreditCheckResultDto |  |
| POST | `api/v1/guarantors/{id}/reject` | Guarantors.Reject | Bearer | v1 | RejectGuarantorApiRequest | GuarantorDto |  |
| GET | `api/v1/loan-applications/by-number/{applicationNumber}` | LoanApplications.GetByNumber | Bearer | v1 |  | LoanApplicationDto |  |
| GET | `api/v1/loan-applications/by-status/{status}` | LoanApplications.GetByStatus | Bearer | v1 |  | List&lt;LoanApplicationSummaryDto&gt; |  |
| POST | `api/v1/loan-applications/corporate` | LoanApplications.InitiateCorporateLoan | Bearer | v1 | InitiateCorporateLoanRequest | LoanApplicationDto |  |
| GET | `api/v1/loan-applications/my-applications` | LoanApplications.GetMyApplications | Bearer | v1 |  | List&lt;LoanApplicationSummaryDto&gt; |  |
| GET | `api/v1/loan-applications/pending-branch-review` | LoanApplications.GetPendingBranchReview | Bearer | v1 |  | List&lt;LoanApplicationSummaryDto&gt; |  |
| GET | `api/v1/loan-applications/{id}` | LoanApplications.GetById | Bearer | v1 |  | LoanApplicationDto |  |
| POST | `api/v1/loan-applications/{id}/branch-approve` | LoanApplications.ApproveBranch | Bearer | v1 | BranchApprovalRequest | Void |  |
| POST | `api/v1/loan-applications/{id}/branch-return` | LoanApplications.ReturnFromBranch | Bearer | v1 | BranchReturnRequest | Void |  |
| POST | `api/v1/loan-applications/{id}/documents` | LoanApplications.UploadDocument | Bearer | v1 | UploadDocumentRequest | LoanApplicationDocumentDto |  |
| POST | `api/v1/loan-applications/{id}/documents/{documentId}/verify` | LoanApplications.VerifyDocument | Bearer | v1 | VerifyDocumentRequest | Void |  |
| POST | `api/v1/loan-applications/{id}/submit` | LoanApplications.Submit | Bearer | v1 | SubmitRequest | Void |  |
| POST | `api/v1/statements` | StatementAnalysis.UploadStatement | Bearer | v1 | UploadStatementRequest | BankStatementDto |  |
| GET | `api/v1/statements/by-loan-application/{loanApplicationId}` | StatementAnalysis.GetByLoanApplication | Bearer | v1 |  | List&lt;BankStatementSummaryDto&gt; |  |
| GET | `api/v1/statements/{id}` | StatementAnalysis.GetById | Bearer | v1 |  | BankStatementDto |  |
| POST | `api/v1/statements/{id}/analyze` | StatementAnalysis.AnalyzeStatement | Bearer | v1 |  | StatementAnalysisResultDto |  |
| GET | `api/v1/statements/{id}/transactions` | StatementAnalysis.GetTransactions | Bearer | v1 |  | List&lt;StatementTransactionDto&gt; |  |
| POST | `api/v1/statements/{id}/transactions` | StatementAnalysis.AddTransactions | Bearer | v1 | AddTransactionsRequest | TransactionsAdded |  |

#### NAMP (staff)

| Method | Route | Controller.Action | Auth | Version | Request | Response | #1-#4 |
|---|---|---|---|---|---|---|---|
| GET | `api/v1/namp/admin/routing-configs` | NampAdmin.GetRoutingConfigs | Bearer | v1 |  | List&lt;NampRoutingConfigDto&gt; |  |
| POST | `api/v1/namp/admin/routing-configs` | NampAdmin.Create | Bearer | v1 | CreateRoutingConfigRequest | NampRoutingConfigDto |  |
| PUT | `api/v1/namp/admin/routing-configs/{id:guid}` | NampAdmin.Update | Bearer | v1 | UpdateRoutingConfigRequest | NampRoutingConfigDto |  |
| POST | `api/v1/namp/admin/routing-configs/{id:guid}/toggle` | NampAdmin.Toggle | Bearer | v1 | ToggleRequest | NampRoutingConfigDto |  |
| GET | `api/v1/namp/applications` | NampApplications.GetByStatus | Bearer | v1 |  | List&lt;NampApplicationSummaryDto&gt; |  |
| POST | `api/v1/namp/applications/recall` | NampApplications.Recall | Bearer | v1 | RecallRequest | NampApplicationDto |  |
| GET | `api/v1/namp/applications/staging` | NampApplications.GetStagingQueue | Bearer | v1 |  | List&lt;NampStagingRecordSummaryDto&gt; |  |
| GET | `api/v1/namp/applications/staging/{id:guid}` | NampApplications.GetStagingRecordById | Bearer | v1 |  | NampStagingRecordDto |  |
| GET | `api/v1/namp/applications/{id:guid}` | NampApplications.GetById | Bearer | v1 |  | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/accept-offer` | NampApplications.AcceptOffer | Bearer | v1 |  | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/begin-pdv` | NampApplications.BeginPreDeploymentVerification | Bearer | v1 |  | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/circulate` | NampApplications.CirculateToCommittee | Bearer | v1 | CirculateRequest | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/complete-pdv` | NampApplications.CompletePreDeploymentVerification | Bearer | v1 | NoteRequest | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/confirm-deployment` | NampApplications.ConfirmDeployment | Bearer | v1 | DeploymentRequest | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/decline-ratification` | NampApplications.DeclineRatification | Bearer | v1 | NoteRequest | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/documents` | NampApplications.UploadDocument | Bearer | v1 | NampUploadDocumentRequest | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/financial-appraisal` | NampApplications.SubmitFinancialAppraisal | Bearer | v1 | AppraisalRequest | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/lapse-offer` | NampApplications.LapseOffer | Bearer | v1 |  | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/ratify` | NampApplications.Ratify | Bearer | v1 |  | NampApplicationDto |  |
| POST | `api/v1/namp/applications/{id:guid}/run-credit-checks` | NampApplications.RunCreditChecks | Bearer | v1 |  | NampCreditCheckBatchResultDto |  |
| POST | `api/v1/namp/applications/{id:guid}/submit` | NampApplications.Submit | Bearer | v1 |  | NampApplicationDto |  |

#### Partner integrations (API key)

| Method | Route | Controller.Action | Auth | Version | Request | Response | #1-#4 |
|---|---|---|---|---|---|---|---|
| POST | `api/v1/company-credit-check` | CompanyCheck.Submit | X-Api-Key | v1 | CompanyCheckRequest | CustomerCheckAccepted |  |
| POST | `api/v1/company-credit-check/history` | CompanyCheck.History | X-Api-Key | v1 | CompanyCheckHistoryRequest | CompanyCheckHistoryPage |  |
| GET | `api/v1/company-credit-check/{jobId}` | CompanyCheck.Get | X-Api-Key | v1 |  | CustomerCheckJobView |  |
| POST | `api/v1/customer-credit-check` | CustomerCheck.Submit | X-Api-Key | v1 | CustomerCheckRequest | CustomerCheckAccepted | #4 (uses) |
| POST | `api/v1/customer-credit-check/history` | CustomerCheck.History | X-Api-Key | v1 | CustomerCheckHistoryRequest | CustomerCheckHistoryPage | #4 (uses) |
| GET | `api/v1/customer-credit-check/{jobId}` | CustomerCheck.Get | X-Api-Key | v1 |  | CustomerCheckJobView | #4 (uses) |
| POST | `api/v1/namp/webhook/application` | NampWebhook.ReceiveApplication | X-Api-Key | v1 | NampWebhookPayload | NampWebhookAccepted |  |
| GET | `api/v1/namp/webhook/application/{crmsApplicationNumber}` | NampWebhook.GetApplicationStatus | X-Api-Key | v1 |  | NampPortalStatusResponse |  |
| POST | `api/v1/party-exposure/lookup` | PartyExposure.Lookup | X-Api-Key | v1 | PartyExposureLookupRequest | PartyExposureResponse | #4 |
| POST | `api/v1/party-exposure/lookup-batch` | PartyExposure.LookupBatch | X-Api-Key | v1 | PartyExposureBatchRequest | PartyExposureBatchAccepted | #4 |
| GET | `api/v1/party-exposure/lookup-batch/{batchId:guid}` | PartyExposure.GetBatch | X-Api-Key | v1 |  | PartyExposureBatchStatus | #4 |
| GET | `v1/approval-policy/stages` | ApprovalPolicy.Stages | X-Api-Key | v1 |  | PortalApprovalStagesDto |  |
| POST | `v1/credit-profiles` | RhshfSubmission.Submit | X-Api-Key + PortalInboundGuard(submissions) | v1 | SubmitConsolidatedEopRequest | SubmitConsolidatedEopResultDto | #1 #2 #3 |
| GET | `v1/credit-profiles/{reference}/cash` | RhshfCash.Read | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | PortalCashDto |  |
| POST | `v1/credit-profiles/{reference}/cash/payment-notices` | RhshfCash.Notice | X-Api-Key + PortalInboundGuard(servicing) | v1 | PortalPaymentNoticeRequest | PortalPaymentNoticeDto |  |
| GET | `v1/credit-profiles/{reference}/facility` | RhshfServicing.Facility | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | PortalFacilityDto |  |
| GET | `v1/credit-profiles/{reference}/facility/balance` | RhshfServicing.Balance | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | PortalBalanceDto |  |
| GET | `v1/credit-profiles/{reference}/facility/documents/{documentReference}/{format}` | RhshfFacLoans.Download | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | FileContentResult |  |
| GET | `v1/credit-profiles/{reference}/facility/pending` | RhshfFacLoans.Pending | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | FacPendingItemsDto |  |
| POST | `v1/credit-profiles/{reference}/facility/refresh` | RhshfServicing.Refresh | X-Api-Key + PortalInboundGuard(servicing) | v1 | PortalRefreshRequest | PortalRefreshDto |  |
| GET | `v1/credit-profiles/{reference}/facility/repayments` | RhshfServicing.Repayments | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | PortalRepaymentHistoryDto |  |
| GET | `v1/credit-profiles/{reference}/facility/schedule` | RhshfServicing.Schedule | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | PortalScheduleDto |  |
| POST | `v1/credit-profiles/{reference}/facility/schedule-document` | RhshfFacLoans.IssueSchedule | X-Api-Key + PortalInboundGuard(servicing) | v1 | FacScheduleDocumentRequest | FacScheduleDocumentDto |  |
| GET | `v1/credit-profiles/{reference}/facility/schedule/history` | RhshfServicing.ScheduleHistory | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | PortalScheduleHistoryDto |  |
| POST | `v1/credit-profiles/{reference}/facility/statements` | RhshfFacLoans.IssueStatement | X-Api-Key + PortalInboundGuard(servicing) | v1 | FacStatementRequest | FacStatementDto |  |
| GET | `v1/credit-profiles/{reference}/facility/statements/{statementReference}` | RhshfFacLoans.Statement | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | FacStatementDto |  |
| GET | `v1/credit-profiles/{reference}/facility/summary` | RhshfFacLoans.Summary | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | FacFacilitySummaryDto |  |
| GET | `v1/credit-profiles/{reference}/mixed-repayment` | RhshfMixedRepayment.Summary | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | MixedRepaymentSummaryDto |  |
| POST | `v1/credit-profiles/{reference}/mixed-repayment/reservations` | RhshfMixedRepayment.Reserve | X-Api-Key + PortalInboundGuard(servicing) | v1 | PortalGrainReservationRequest | ReservationOutcomeDto |  |
| POST | `v1/credit-profiles/{reference}/mixed-repayment/reservations/{allocationId}/cancel` | RhshfMixedRepayment.Cancel | X-Api-Key + PortalInboundGuard(servicing) | v1 | PortalGrainCancellationRequest | ReservationCancelDto |  |
| GET | `v1/credit-profiles/{reference}/reconciliation` | RhshfServicing.Reconciliation | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | PortalReconciliationDto |  |
| GET | `v1/credit-profiles/{reference}/repayments/{eventId}/allocation` | RhshfServicing.RepaymentAllocation | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | PortalRepaymentAllocationDto |  |
| GET | `v1/credit-profiles/{reference}/status` | RhshfSubmission.Status | X-Api-Key + PortalInboundGuard(submissions) | v1 |  | RhshfCaseStatusDto | #1 #3 |
| POST | `v1/credit-profiles/{reference}/token` | RhshfSubmission.Refresh | X-Api-Key + PortalInboundGuard(submissions) | v1 |  | RhshfTokenRefreshResultDto | #1 #3 |
| GET | `v1/fac-loans` | RhshfFacLoans.Portfolio | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | FacPortfolioDto |  |
| POST | `v1/grain-allocations` | RhshfGrainRepayments.Intake | X-Api-Key + PortalInboundGuard(submissions) | v1 | GrainAllocationIntakeRequest | GrainAllocationAnswerDto |  |
| GET | `v1/grain-allocations/{allocationId}` | RhshfGrainRepayments.Status | X-Api-Key + PortalInboundGuard(submissions) | v1 |  | GrainAllocationAnswerDto |  |
| GET | `v1/grain-batches/{batchReference}` | RhshfGrainRepayments.Batch | X-Api-Key + PortalInboundGuard(submissions) | v1 |  | GrainBatchReconciliationDto |  |
| POST | `v1/historical/evidence-packs` | RhshfHistorical.Pack | X-Api-Key + PortalInboundGuard(servicing) | v1 | HistoricalEvidencePackInput | HistoricalEvidencePackResultDto |  |
| POST | `v1/historical/evidence-packs/{source}/{packId}/records/{sourceRecordId}/file` | RhshfHistorical.File | X-Api-Key + PortalInboundGuard(servicing) | v1 | HistoricalEvidenceFileBody | HistoricalEvidenceFileResult |  |
| GET | `v1/historical/opening-balances` | RhshfHistorical.OpeningBalances | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | List&lt;PortalHistoricalOpeningDto&gt; |  |
| POST | `v1/portfolio/facility-attributes` | RhshfPortfolioFeed.FacilityAttributes | X-Api-Key + PortalInboundGuard(servicing) | v1 | PortalPortfolioAttributeRequest | PortfolioAttributeResultDto |  |
| POST | `v1/programmes/cpf/applications` | CpfProgramme.Application | X-Api-Key + PortalInboundGuard(servicing) | v1 | ProgrammeApplicationMessage | ProgrammeIntakeResultDto |  |
| GET | `v1/programmes/cpf/applications/{applicationId}` | CpfProgramme.ReadApplication | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | ProgrammeApplicationDto |  |
| GET | `v1/programmes/cpf/applications/{applicationId}/audit` | CpfProgramme.Audit | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | IReadOnlyList&lt;ProgrammeAuditDto&gt; |  |
| GET | `v1/programmes/cpf/applications/{applicationId}/facilities/{mappingId:guid}/schedule-preview` | CpfProgramme.Schedule | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | ProgrammeSchedulePreviewDto |  |
| POST | `v1/programmes/cpf/participants` | CpfProgramme.Participant | X-Api-Key + PortalInboundGuard(servicing) | v1 | ProgrammeParticipantMessage | ProgrammeIntakeResultDto |  |
| GET | `v1/programmes/cpf/participants/{participantId}/validation` | CpfProgramme.Validation | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | ProgrammeApplicantValidationDto |  |
| GET | `v1/warehouse-receipts/eligibility` | RhshfWarehouseReceipts.Eligibility | X-Api-Key + PortalInboundGuard(servicing) | v1 |  | ReceiptEligibilityDto |  |
| POST | `v1/warehouse-receipts/notices` | RhshfWarehouseReceipts.Notice | X-Api-Key + PortalInboundGuard(servicing) | v1 | PortalReceiptNoticeRequest | ReceiptNoticeResultDto |  |

#### Reporting and administration (staff)

| Method | Route | Controller.Action | Auth | Version | Request | Response | #1-#4 |
|---|---|---|---|---|---|---|---|
| GET | `api/Audit/by-entity/{entityType}/{entityId:guid}` | Audit.GetByEntity | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | List&lt;AuditLogSummaryDto&gt; |  |
| GET | `api/Audit/by-loan-application/{loanApplicationId:guid}` | Audit.GetByLoanApplication | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | List&lt;AuditLogSummaryDto&gt; |  |
| GET | `api/Audit/by-user/{userId:guid}` | Audit.GetByUser | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | List&lt;AuditLogSummaryDto&gt; |  |
| GET | `api/Audit/data-access/by-loan-application/{loanApplicationId:guid}` | Audit.GetDataAccessByLoanApplication | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | List&lt;DataAccessLogDto&gt; |  |
| GET | `api/Audit/data-access/by-user/{userId:guid}` | Audit.GetDataAccessByUser | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | List&lt;DataAccessLogDto&gt; |  |
| GET | `api/Audit/failed` | Audit.GetFailed | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | List&lt;AuditLogSummaryDto&gt; |  |
| GET | `api/Audit/recent` | Audit.GetRecent | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | List&lt;AuditLogSummaryDto&gt; |  |
| GET | `api/Audit/search` | Audit.Search | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | AuditSearchResultDto |  |
| GET | `api/Audit/{id:guid}` | Audit.GetById | Bearer (Auditor,RiskManager,SystemAdmin) | unversioned |  | AuditLogDto |  |
| GET | `api/Notification/loan-application/{loanApplicationId:guid}` | Notification.GetByLoanApplication | Bearer | unversioned |  |  |  |
| GET | `api/Notification/my` | Notification.GetMyNotifications | Bearer | unversioned |  |  |  |
| GET | `api/Notification/my/unread-count` | Notification.GetMyUnreadCount | Bearer | unversioned |  |  |  |
| POST | `api/Notification/send` | Notification.SendNotification | Bearer (SystemAdmin) | unversioned | SendNotificationRequest |  |  |
| GET | `api/Notification/templates` | Notification.GetAllTemplates | Bearer (SystemAdmin) | unversioned |  |  |  |
| POST | `api/Notification/templates` | Notification.CreateTemplate | Bearer (SystemAdmin) | unversioned | CreateNotificationTemplateRequest |  |  |
| GET | `api/Notification/templates/{id:guid}` | Notification.GetTemplateById | Bearer (SystemAdmin) | unversioned |  |  |  |
| PUT | `api/Notification/templates/{id:guid}` | Notification.UpdateTemplate | Bearer (SystemAdmin) | unversioned | UpdateNotificationTemplateRequest | Void |  |
| POST | `api/Notification/templates/{id:guid}/deactivate` | Notification.DeactivateTemplate | Bearer (SystemAdmin) | unversioned |  | Void |  |
| GET | `api/Notification/{id:guid}` | Notification.GetById | Bearer | unversioned |  |  |  |
| POST | `api/Notification/{id:guid}/mark-read` | Notification.MarkAsRead | Bearer | unversioned |  | Void |  |
| GET | `api/Reporting/committee` | Reporting.GetCommitteeReport | Bearer (RiskManager,Auditor,SystemAdmin) | unversioned |  |  |  |
| GET | `api/Reporting/dashboard` | Reporting.GetDashboardSummary | Bearer | unversioned |  |  |  |
| GET | `api/Reporting/decisions` | Reporting.GetDecisionDistribution | Bearer | unversioned |  |  |  |
| GET | `api/Reporting/funnel` | Reporting.GetLoanFunnel | Bearer | unversioned |  |  |  |
| GET | `api/Reporting/funnel/detailed` | Reporting.GetLoanFunnelReport | Bearer | unversioned |  |  |  |
| GET | `api/Reporting/performance` | Reporting.GetPerformanceMetrics | Bearer | unversioned |  |  |  |
| GET | `api/Reporting/performance/detailed` | Reporting.GetPerformanceReport | Bearer (RiskManager,SystemAdmin) | unversioned |  |  |  |
| GET | `api/Reporting/portfolio` | Reporting.GetPortfolioSummary | Bearer | unversioned |  |  |  |
| GET | `api/Reporting/portfolio/detailed` | Reporting.GetPortfolioReport | Bearer | unversioned |  |  |  |
| GET | `api/Reporting/sla` | Reporting.GetSLAReport | Bearer (RiskManager,Auditor,SystemAdmin) | unversioned |  |  |  |
| GET | `api/ScoringConfiguration` | ScoringConfiguration.GetAll | Bearer (SystemAdmin) | unversioned |  | List&lt;ScoringParameterDto&gt; |  |
| GET | `api/ScoringConfiguration/categories` | ScoringConfiguration.GetCategories | Bearer (SystemAdmin) | unversioned |  | List&lt;CategorySummaryDto&gt; |  |
| GET | `api/ScoringConfiguration/category/{category}` | ScoringConfiguration.GetByCategory | Bearer (SystemAdmin) | unversioned |  | List&lt;ScoringParameterDto&gt; |  |
| GET | `api/ScoringConfiguration/history` | ScoringConfiguration.GetRecentHistory | Bearer (SystemAdmin) | unversioned |  | List&lt;ScoringParameterHistoryDto&gt; |  |
| GET | `api/ScoringConfiguration/pending` | ScoringConfiguration.GetPendingChanges | Bearer (SystemAdmin) | unversioned |  | List&lt;PendingChangeDto&gt; |  |
| POST | `api/ScoringConfiguration/seed` | ScoringConfiguration.SeedDefaults | Bearer (SystemAdmin) | unversioned |  | Int32 |  |
| GET | `api/ScoringConfiguration/{id:guid}` | ScoringConfiguration.GetById | Bearer (SystemAdmin) | unversioned |  | ScoringParameterDto |  |
| POST | `api/ScoringConfiguration/{id:guid}/approve` | ScoringConfiguration.ApproveChange | Bearer (SystemAdmin) | unversioned | ApproveChangeRequest | ScoringParameterDto |  |
| POST | `api/ScoringConfiguration/{id:guid}/cancel` | ScoringConfiguration.CancelChange | Bearer (SystemAdmin) | unversioned |  | ScoringParameterDto |  |
| GET | `api/ScoringConfiguration/{id:guid}/history` | ScoringConfiguration.GetHistory | Bearer (SystemAdmin) | unversioned |  | List&lt;ScoringParameterHistoryDto&gt; |  |
| POST | `api/ScoringConfiguration/{id:guid}/reject` | ScoringConfiguration.RejectChange | Bearer (SystemAdmin) | unversioned | RejectChangeRequest | ScoringParameterDto |  |
| POST | `api/ScoringConfiguration/{id:guid}/request-change` | ScoringConfiguration.RequestChange | Bearer (SystemAdmin) | unversioned | RequestParameterChangeRequest | ScoringParameterDto |  |
| POST | `api/Seed/basic` | Seed.SeedBasicData | none + Development only | unversioned |  | DevSeedResult |  |
| POST | `api/Seed/comprehensive` | Seed.SeedComprehensiveData | none + Development only | unversioned |  | DevSeedResult |  |
| POST | `api/Seed/namp` | Seed.SeedNamp | none + Development only | unversioned |  | DevSeedResult |  |
| POST | `api/Seed/namp-cleanup-migration` | Seed.ApplyNampCleanupMigration | none + Development only | unversioned |  | DevSeedResult |  |
| POST | `api/Seed/namp-repair-checklist` | Seed.RepairNampChecklist | none + Development only | unversioned |  | DevSeedResult |  |
| POST | `api/Seed/reset-passwords` | Seed.ResetPasswords | none + Development only | unversioned |  | DevSeedResult |  |
| GET | `api/Seed/status` | Seed.GetSeedStatus | none + Development only | unversioned |  | SeedStatusReport |  |
| POST | `api/crms/amortisation/recalculation-requests/{requestId:guid}/approve` | ScheduleVersions.Approve | Bearer | unversioned | ScheduleDecisionApiRequest | ScheduleAmendmentDto |  |
| POST | `api/crms/amortisation/recalculation-requests/{requestId:guid}/reject` | ScheduleVersions.Reject | Bearer | unversioned | ScheduleDecisionApiRequest | ScheduleAmendmentDto |  |
| POST | `api/crms/amortisation/recalculation-requests/{requestId:guid}/retry` | ScheduleVersions.Retry | Bearer | unversioned |  | ScheduleAmendmentDto |  |
| POST | `api/crms/amortisation/recalculation-requests/{requestId:guid}/withdraw` | ScheduleVersions.Withdraw | Bearer | unversioned |  | ScheduleAmendmentDto |  |
| GET | `api/crms/amortisation/schedules/{scheduleId:guid}` | ScheduleVersions.Detail | Bearer | unversioned |  | ScheduleVersionDetailDto |  |
| POST | `api/crms/amortisation/schedules/{scheduleId:guid}/replay` | ScheduleVersions.Replay | Bearer | unversioned |  | ScheduleReplayDto |  |
| GET | `api/crms/canonical-references` | CanonicalReferences.Resolve | Bearer | unversioned |  | CanonicalResolution |  |
| POST | `api/crms/canonical-references/link-borrowers` | CanonicalReferences.LinkBorrowers | Bearer | unversioned |  | Dictionary&lt;BorrowerLinkOutcome, Int32&gt; |  |
| GET | `api/crms/cash` | CashRepayments.Overview | Bearer | unversioned |  | CashOverviewDto |  |
| POST | `api/crms/cash/accounts` | CashRepayments.ProposeAccount | Bearer | unversioned | CashAccountProposal | CashCollectionAccountDto |  |
| POST | `api/crms/cash/accounts/{accountId:guid}/decision` | CashRepayments.DecideAccount | Bearer | unversioned | CashDecision | CashCollectionAccountDto |  |
| POST | `api/crms/cash/accounts/{accountId:guid}/retire` | CashRepayments.RetireAccount | Bearer | unversioned | CashNote | CashCollectionAccountDto |  |
| POST | `api/crms/cash/imports` | CashRepayments.Import | Bearer | unversioned | CashStatementUpload | CashStatementImportDto |  |
| GET | `api/crms/cash/imports/{importId:guid}` | CashRepayments.ImportDetail | Bearer | unversioned |  | CashImportDetailDto |  |
| GET | `api/crms/cash/lines/{lineId:guid}` | CashRepayments.Line | Bearer | unversioned |  | CashLineDetailDto |  |
| POST | `api/crms/cash/lines/{lineId:guid}/put-forward` | CashRepayments.PutForward | Bearer | unversioned |  | CashLineDto |  |
| POST | `api/crms/cash/lines/{lineId:guid}/reversal` | CashRepayments.Reversal | Bearer | unversioned | CashNote | CashLineDto |  |
| GET | `api/crms/cash/match-queue` | CashRepayments.MatchQueue | Bearer | unversioned |  | CashMatchQueueDto |  |
| POST | `api/crms/cash/reconciliation` | CashRepayments.Reconcile | Bearer | unversioned | CashReconciliationRequest | CashReconciliationRunDto |  |
| GET | `api/crms/cash/suspense` | CashRepayments.Suspense | Bearer | unversioned |  | List&lt;CashSuspenseItemDto&gt; |  |
| POST | `api/crms/cash/suspense/{itemId:guid}/allocation` | CashRepayments.Allocate | Bearer | unversioned | CashAllocationRequest | CashSuspenseItemDto |  |
| POST | `api/crms/cash/suspense/{itemId:guid}/owner` | CashRepayments.Owner | Bearer | unversioned | CashNote | CashSuspenseItemDto |  |
| POST | `api/crms/cash/suspense/{itemId:guid}/release` | CashRepayments.Release | Bearer | unversioned | CashReleaseRequest | CashSuspenseItemDto |  |
| POST | `api/crms/cash/suspense/{itemId:guid}/release/decision` | CashRepayments.DecideRelease | Bearer | unversioned | CashReleaseDecision | CashSuspenseItemDto |  |
| POST | `api/crms/commodity/pledges/{id:guid}/decision` | Commodity.DecidePledge | Bearer | unversioned | CommodityApproveRequest | ReceiptPledgeDto |  |
| POST | `api/crms/commodity/pledges/{id:guid}/release` | Commodity.ReleasePledge | Bearer | unversioned | CommodityReasonRequest | ReceiptPledgeDto |  |
| POST | `api/crms/commodity/pledges/{id:guid}/release/decision` | Commodity.DecidePledgeRelease | Bearer | unversioned | CommodityConfirmRequest | ReceiptPledgeDto |  |
| GET | `api/crms/commodity/prices` | Commodity.Prices | Bearer | unversioned |  | List&lt;CommodityPriceDto&gt; |  |
| POST | `api/crms/commodity/prices` | Commodity.Propose | Bearer | unversioned | ProposePriceRequest | CommodityPriceDto |  |
| POST | `api/crms/commodity/prices/{id:guid}/decision` | Commodity.DecidePrice | Bearer | unversioned | CommodityApproveRequest | CommodityPriceDto |  |
| GET | `api/crms/commodity/receipts` | Commodity.Receipts | Bearer | unversioned |  | List&lt;WarehouseReceiptDto&gt; |  |
| POST | `api/crms/commodity/receipts` | Commodity.Register | Bearer | unversioned | RegisterReceiptRequest | WarehouseReceiptDto |  |
| GET | `api/crms/commodity/receipts/eligibility` | Commodity.Eligibility | Bearer | unversioned |  | ReceiptEligibilityDto |  |
| POST | `api/crms/commodity/receipts/reconcile` | Commodity.Reconcile | Bearer | unversioned |  | Int32 |  |
| GET | `api/crms/commodity/receipts/{id:guid}` | Commodity.History | Bearer | unversioned |  | ReceiptHistoryDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/manual-verification` | Commodity.RecordManual | Bearer | unversioned | ManualVerificationRequest | WarehouseReceiptDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/manual-verification/confirm` | Commodity.ConfirmManual | Bearer | unversioned | CommodityDecisionRequest | WarehouseReceiptDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/manual-verification/reject` | Commodity.RejectManual | Bearer | unversioned | CommodityDecisionRequest | WarehouseReceiptDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/pledges` | Commodity.Pledge | Bearer | unversioned | PledgeRequest | ReceiptPledgeDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/reversal` | Commodity.RequestReversal | Bearer | unversioned | CommodityReasonRequest | WarehouseReceiptDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/reversal/decision` | Commodity.DecideReversal | Bearer | unversioned | CommodityConfirmRequest | WarehouseReceiptDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/valuation-preview` | Commodity.Preview | Bearer | unversioned | ValuationRequest | CommodityValuationPreviewDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/valuations` | Commodity.Value | Bearer | unversioned | ValueAllocationRequest | CommodityValuationDto |  |
| POST | `api/crms/commodity/receipts/{id:guid}/verify` | Commodity.Verify | Bearer | unversioned |  | WarehouseReceiptDto |  |
| POST | `api/crms/commodity/valuations/{id:guid}/decision` | Commodity.DecideValuation | Bearer | unversioned | CommodityApproveRequest | CommodityValuationDto |  |
| POST | `api/crms/commodity/valuations/{id:guid}/release` | Commodity.Release | Bearer | unversioned | CommodityReasonRequest | CommodityValuationDto |  |
| POST | `api/crms/commodity/valuations/{id:guid}/release/decision` | Commodity.DecideRelease | Bearer | unversioned | CommodityConfirmRequest | CommodityValuationDto |  |
| GET | `api/crms/corrections` | Corrections.List | Bearer | unversioned |  | List&lt;CorrectionDto&gt; |  |
| POST | `api/crms/corrections/adjustments` | Corrections.RequestAdjustment | Bearer | unversioned | AdjustmentRequestBody | CorrectionDto |  |
| POST | `api/crms/corrections/administrative` | Corrections.RecordAdministrative | Bearer | unversioned | AdministrativeCorrectionBody | CorrectionDto |  |
| GET | `api/crms/corrections/cancellation-eligibility` | Corrections.CancellationEligibility | Bearer | unversioned |  | CancellationEligibility |  |
| POST | `api/crms/corrections/cancellations` | Corrections.RequestCancellation | Bearer | unversioned | CancellationRequestBody | CorrectionDto |  |
| GET | `api/crms/corrections/reversal-eligibility` | Corrections.ReversalEligibility | Bearer | unversioned |  | ReversalEligibility |  |
| POST | `api/crms/corrections/reversals` | Corrections.RequestReversal | Bearer | unversioned | ReversalRequestBody | CorrectionDto |  |
| GET | `api/crms/corrections/{id:guid}` | Corrections.Detail | Bearer | unversioned |  | CorrectionDetailDto |  |
| GET | `api/crms/corrections/{id:guid}/audit` | Corrections.Audit | Bearer | unversioned |  | List&lt;CorrectionAuditDto&gt; |  |
| POST | `api/crms/corrections/{id:guid}/read-back` | Corrections.ReadBack | Bearer | unversioned |  | CorrectionDto |  |
| POST | `api/crms/corrections/{id:guid}/withdraw` | Corrections.Withdraw | Bearer | unversioned | CorrectionReasonBody | CorrectionDto |  |
| GET | `api/crms/credit-offers/{track}/{sourceId:guid}/booking-readiness` | FacilityBooking.Readiness | Bearer | unversioned |  | FacilityBookingReadinessDto |  |
| GET | `api/crms/credit-offers/{track}/{sourceId:guid}/core-banking-loans` | FacilityBooking.CoreBankingLoans | Bearer | unversioned |  | List&lt;CoreBankingLoanCandidate&gt; |  |
| GET | `api/crms/credit-offers/{track}/{sourceId:guid}/lifecycle` | FacilityBooking.Lifecycle | Bearer | unversioned |  | FacilityLifecycleDto |  |
| GET | `api/crms/facilities/{facilityId:guid}/amortisation/active` | ScheduleVersions.Active | Bearer | unversioned |  | ScheduleVersionDetailDto |  |
| POST | `api/crms/facilities/{facilityId:guid}/amortisation/generate` | ScheduleVersions.Generate | Bearer | unversioned |  | ScheduleVersionSummaryDto |  |
| POST | `api/crms/facilities/{facilityId:guid}/amortisation/interest/preview` | ScheduleVersions.InterestPreview | Bearer | unversioned | SchedulePreviewRequest | SchedulePreviewDto |  |
| POST | `api/crms/facilities/{facilityId:guid}/amortisation/preview` | ScheduleVersions.Preview | Bearer | unversioned | SchedulePreviewRequest | SchedulePreviewDto |  |
| GET | `api/crms/facilities/{facilityId:guid}/amortisation/recalculation-requests` | ScheduleVersions.Amendments | Bearer | unversioned |  | List&lt;ScheduleAmendmentDto&gt; |  |
| POST | `api/crms/facilities/{facilityId:guid}/amortisation/recalculation-requests` | ScheduleVersions.RequestChange | Bearer | unversioned | ScheduleAmendmentApiRequest | ScheduleAmendmentDto |  |
| GET | `api/crms/facilities/{facilityId:guid}/amortisation/versions` | ScheduleVersions.Versions | Bearer | unversioned |  | List&lt;ScheduleVersionSummaryDto&gt; |  |
| GET | `api/crms/facilities/{facilityId:guid}/cash-receipts` | CashRepayments.FacilityReceipts | Bearer | unversioned |  | List&lt;CashLineDto&gt; |  |
| GET | `api/crms/facilities/{facilityId:guid}/mixed-repayment` | MixedRepayments.Summary | Bearer | unversioned |  | MixedRepaymentSummaryDto |  |
| GET | `api/crms/facilities/{facilityId:guid}/mixed-repayment/audit` | MixedRepayments.Audit | Bearer | unversioned |  | List&lt;MixedRepaymentAuditDto&gt; |  |
| POST | `api/crms/facilities/{facilityId:guid}/mixed-repayment/excess-cases/{caseId:guid}/execute` | MixedRepayments.Execute | Bearer | unversioned | ExcessExecutionRequest | ExcessValueCaseDto |  |
| POST | `api/crms/facilities/{facilityId:guid}/mixed-repayment/excess-cases/{caseId:guid}/propose` | MixedRepayments.Propose | Bearer | unversioned | ExcessTreatmentRequest | ExcessValueCaseDto |  |
| POST | `api/crms/facilities/{facilityId:guid}/mixed-repayment/reservations` | MixedRepayments.ReserveCash | Bearer | unversioned | CashReservationRequest | ReservationOutcomeDto |  |
| POST | `api/crms/facilities/{facilityId:guid}/mixed-repayment/reservations/{reservationId:guid}/post` | MixedRepayments.Post | Bearer | unversioned | MixedComponentRequest | PostingInstructionDto |  |
| POST | `api/crms/facilities/{facilityId:guid}/mixed-repayment/reservations/{reservationId:guid}/release` | MixedRepayments.Release | Bearer | unversioned | ReservationReleaseApproval | MixedRepaymentSourceDto |  |
| POST | `api/crms/facilities/{facilityId:guid}/mixed-repayment/reservations/{reservationId:guid}/release-request` | MixedRepayments.RequestRelease | Bearer | unversioned | ReservationReleaseRequest | ReservationReleaseRequestDto |  |
| GET | `api/crms/facilities/{id:guid}` | FacilityBooking.Facility | Bearer | unversioned |  | CreditFacilityDto |  |
| POST | `api/crms/facilities/{id:guid}/booking/resolve` | FacilityBooking.ResolveBooking | Bearer | unversioned |  | FacilityBookingResolutionDto |  |
| GET | `api/crms/facilities/{id:guid}/drawdowns` | FacilityBooking.Drawdowns | Bearer | unversioned |  | FacilityDrawdownsView |  |
| POST | `api/crms/facilities/{id:guid}/drawdowns` | FacilityBooking.RequestDrawdown | Bearer | unversioned | DrawdownBody | FacilityDrawdownDto |  |
| POST | `api/crms/facilities/{id:guid}/drawdowns/{drawdownId:guid}/conclude-not-disbursed` | FacilityBooking.ConcludeDrawdownNotDisbursed | Bearer (FinancialControlChecker,GMFinance) | unversioned | DrawdownResolutionBody | FacilityDrawdownDto |  |
| POST | `api/crms/facilities/{id:guid}/drawdowns/{drawdownId:guid}/decision` | FacilityBooking.DecideDrawdown | Bearer | unversioned | DrawdownDecisionBody | FacilityDrawdownDto |  |
| POST | `api/crms/facilities/{id:guid}/drawdowns/{drawdownId:guid}/resolve` | FacilityBooking.ResolveDrawdown | Bearer (DisbursementOfficer,DeploymentOfficer,FinancialControlMaker,FinancialControlChecker,GMFinance) | unversioned |  | FacilityDrawdownDto |  |
| POST | `api/crms/facilities/{id:guid}/drawdowns/{drawdownId:guid}/send` | FacilityBooking.SendDrawdown | Bearer | unversioned |  | FacilityDrawdownDto |  |
| GET | `api/crms/facilities/{id:guid}/reconciliation` | FacilityBooking.Reconciliation | Bearer | unversioned |  | FacilityReconciliationDto |  |
| GET | `api/crms/facility-booking-exceptions` | FacilityBooking.Exceptions | Bearer | unversioned |  | BookingReconciliationDashboard |  |
| POST | `api/crms/facility-booking-requests` | FacilityBooking.Raise | Bearer | unversioned | RaiseBookingRequestBody | FacilityBookingRequestDto |  |
| GET | `api/crms/facility-booking-requests/{id:guid}` | FacilityBooking.GetRequest | Bearer | unversioned |  | FacilityBookingRequestDto |  |
| POST | `api/crms/facility-booking-requests/{id:guid}/approve` | FacilityBooking.Approve | Bearer | unversioned | BookingDecisionBody | FacilityBookingRequestDto |  |
| POST | `api/crms/facility-booking-requests/{id:guid}/cancel` | FacilityBooking.Cancel | Bearer | unversioned | BookingDecisionBody | FacilityBookingRequestDto |  |
| POST | `api/crms/facility-booking-requests/{id:guid}/investigation` | FacilityBooking.Investigate | Bearer | unversioned | InvestigationBody | FacilityBookingRequestDto |  |
| POST | `api/crms/facility-booking-requests/{id:guid}/reject` | FacilityBooking.Reject | Bearer | unversioned | BookingDecisionBody | FacilityBookingRequestDto |  |
| POST | `api/crms/facility-links` | FacilityBooking.Link | Bearer | unversioned | LinkBody | CreateApprovalRequestResult |  |
| POST | `api/crms/facility-links/{approvalRequestId:guid}/decision` | FacilityBooking.DecideLink | Bearer | unversioned | DrawdownDecisionBody | FacilityLinkResultDto |  |
| GET | `api/crms/financial-exceptions` | FinancialExceptions.List | Bearer | unversioned |  | List&lt;FinancialExceptionDto&gt; |  |
| POST | `api/crms/financial-exceptions` | FinancialExceptions.Raise | Bearer | unversioned | RaiseExceptionBody | RaisedExceptionDto |  |
| GET | `api/crms/financial-exceptions/{id:guid}` | FinancialExceptions.Detail | Bearer | unversioned |  | FinancialExceptionDetailDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/assign` | FinancialExceptions.Assign | Bearer | unversioned | AssignExceptionBody | FinancialExceptionDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/await-external` | FinancialExceptions.AwaitExternal | Bearer | unversioned | ExceptionNoteBody | FinancialExceptionDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/close` | FinancialExceptions.Close | Bearer | unversioned | CloseExceptionBody | FinancialExceptionDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/confirm-resolution` | FinancialExceptions.Confirm | Bearer | unversioned | ExceptionNoteBody | FinancialExceptionDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/evidence` | FinancialExceptions.AddEvidence | Bearer | unversioned | ExceptionEvidenceBody | FinancialExceptionEvidenceDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/investigate` | FinancialExceptions.Investigate | Bearer | unversioned | ExceptionNoteBody | FinancialExceptionDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/propose-resolution` | FinancialExceptions.Propose | Bearer | unversioned | ExceptionNoteBody | FinancialExceptionDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/reject-resolution` | FinancialExceptions.Reject | Bearer | unversioned | ExceptionNoteBody | FinancialExceptionDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/reopen` | FinancialExceptions.Reopen | Bearer | unversioned | ExceptionNoteBody | FinancialExceptionDto |  |
| POST | `api/crms/financial-exceptions/{id:guid}/request-correction` | FinancialExceptions.RequestCorrection | Bearer | unversioned | ReversalRequestBody | CorrectionDto |  |
| GET | `api/crms/grain-allocations/{allocationId:guid}` | GrainRepayments.Detail | Bearer | unversioned |  | GrainAllocationDetailDto |  |
| POST | `api/crms/grain-allocations/{allocationId:guid}/actions/{action}` | GrainRepayments.Act | Bearer | unversioned |  | GrainActionResultDoc |  |
| GET | `api/crms/grain-allocations/{allocationId:guid}/history` | GrainRepayments.History | Bearer | unversioned |  | GrainRepaymentHistoryDto |  |
| GET | `api/crms/grain-allocations/{allocationId:guid}/posting-readiness` | GrainRepayments.Readiness | Bearer | unversioned |  | GrainPostingReadinessDto |  |
| GET | `api/crms/historical-onboardings` | HistoricalOnboarding.List | Bearer | unversioned |  | List&lt;HistoricalOnboardingSummaryDto&gt; |  |
| POST | `api/crms/historical-onboardings/certifications/{certificationId:guid}/decision` | HistoricalOnboarding.Decide | Bearer | unversioned | HistoricalDecisionBody | OpeningBalanceCertificationDto |  |
| POST | `api/crms/historical-onboardings/discover` | HistoricalOnboarding.Discover | Bearer | unversioned | HistoricalDiscoverBody | List&lt;HistoricalOnboardingSummaryDto&gt; |  |
| POST | `api/crms/historical-onboardings/discover-loan` | HistoricalOnboarding.DiscoverLoan | Bearer | unversioned | HistoricalDiscoverLoanBody | HistoricalOnboardingSummaryDto |  |
| POST | `api/crms/historical-onboardings/evidence-packs` | HistoricalOnboarding.UploadPack | Bearer | unversioned | HistoricalPackUploadBody | HistoricalEvidencePackResultDto |  |
| GET | `api/crms/historical-onboardings/{id:guid}` | HistoricalOnboarding.Get | Bearer | unversioned |  | HistoricalOnboardingDetailDto |  |
| POST | `api/crms/historical-onboardings/{id:guid}/activate` | HistoricalOnboarding.Activate | Bearer | unversioned |  | HistoricalActivationResultDto |  |
| POST | `api/crms/historical-onboardings/{id:guid}/after-activation-check` | HistoricalOnboarding.CheckAfterActivation | Bearer | unversioned |  | List&lt;HistoricalExceptionDto&gt; |  |
| GET | `api/crms/historical-onboardings/{id:guid}/audit` | HistoricalOnboarding.Audit | Bearer | unversioned |  | List&lt;HistoricalAuditDto&gt; |  |
| POST | `api/crms/historical-onboardings/{id:guid}/case` | HistoricalOnboarding.Assign | Bearer | unversioned | HistoricalAssignBody | HistoricalOnboardingSummaryDto |  |
| POST | `api/crms/historical-onboardings/{id:guid}/certification` | HistoricalOnboarding.Submit | Bearer | unversioned |  | OpeningBalanceCertificationDto |  |
| GET | `api/crms/historical-onboardings/{id:guid}/certifications` | HistoricalOnboarding.Certifications | Bearer | unversioned |  | List&lt;OpeningBalanceCertificationDto&gt; |  |
| GET | `api/crms/historical-onboardings/{id:guid}/exceptions` | HistoricalOnboarding.Exceptions | Bearer | unversioned |  | List&lt;HistoricalExceptionDto&gt; |  |
| POST | `api/crms/historical-onboardings/{id:guid}/reconstruct` | HistoricalOnboarding.Reconstruct | Bearer | unversioned |  | HistoricalOnboardingDetailDto |  |
| GET | `api/crms/portfolio/access` | Portfolio.Access | Bearer | unversioned |  | PortfolioScopeDto |  |
| GET | `api/crms/portfolio/ageing` | Portfolio.Ageing | Bearer | unversioned |  | PortfolioAgeingDto |  |
| GET | `api/crms/portfolio/attributes` | Portfolio.Attributes | Bearer | unversioned |  | List&lt;PortfolioAttributeDto&gt; |  |
| GET | `api/crms/portfolio/audit` | Portfolio.Audit | Bearer | unversioned |  | List&lt;PortfolioAuditDto&gt; |  |
| GET | `api/crms/portfolio/breakdown/{dimension}` | Portfolio.Breakdown | Bearer | unversioned |  | PortfolioBreakdownDto |  |
| GET | `api/crms/portfolio/cases` | Portfolio.Cases | Bearer | unversioned |  | List&lt;RecoveryCaseDto&gt; |  |
| POST | `api/crms/portfolio/cases` | Portfolio.OpenCase | Bearer | unversioned | OpenRecoveryCaseRequest | RecoveryCaseDto |  |
| GET | `api/crms/portfolio/cases/{caseId:guid}` | Portfolio.Case | Bearer | unversioned |  | RecoveryCaseDto |  |
| POST | `api/crms/portfolio/cases/{caseId:guid}/actions` | Portfolio.LogAction | Bearer | unversioned | RecoveryCaseActionRequest | Void |  |
| POST | `api/crms/portfolio/cases/{caseId:guid}/assign` | Portfolio.Assign | Bearer | unversioned | AssignRecoveryCaseRequest | Void |  |
| POST | `api/crms/portfolio/cases/{caseId:guid}/close` | Portfolio.Close | Bearer | unversioned | CloseRecoveryCaseRequest | Void |  |
| POST | `api/crms/portfolio/cases/{caseId:guid}/escalate` | Portfolio.Escalate | Bearer | unversioned | EscalateRecoveryCaseRequest | Void |  |
| GET | `api/crms/portfolio/concentration` | Portfolio.Concentration | Bearer | unversioned |  | PortfolioConcentrationDto |  |
| GET | `api/crms/portfolio/exceptions` | Portfolio.Exceptions | Bearer | unversioned |  | PortfolioExceptionsDto |  |
| GET | `api/crms/portfolio/exports` | Portfolio.MyExports | Bearer | unversioned |  | List&lt;PortfolioExportDto&gt; |  |
| POST | `api/crms/portfolio/exports` | Portfolio.RequestExport | Bearer | unversioned | PortfolioExportRequest | PortfolioExportDto |  |
| GET | `api/crms/portfolio/exports/{exportId:guid}/file` | Portfolio.Download | Bearer | unversioned |  | FileContentResult |  |
| GET | `api/crms/portfolio/facilities` | Portfolio.Facilities | Bearer | unversioned |  | PortfolioFacilityPageDto |  |
| GET | `api/crms/portfolio/facilities/{facilityId:guid}` | Portfolio.Facility | Bearer | unversioned |  | PortfolioFacilityDetailDto |  |
| GET | `api/crms/portfolio/par` | Portfolio.Par | Bearer | unversioned |  | List&lt;PortfolioParByCurrencyDto&gt; |  |
| GET | `api/crms/portfolio/programmes` | Portfolio.Programmes | Bearer | unversioned |  | PortfolioBreakdownDto |  |
| GET | `api/crms/portfolio/recovery` | Portfolio.Recovery | Bearer | unversioned |  | PortfolioRecoveryDto |  |
| GET | `api/crms/portfolio/snapshots` | Portfolio.Snapshots | Bearer | unversioned |  | List&lt;PortfolioSnapshotDto&gt; |  |
| POST | `api/crms/portfolio/snapshots` | Portfolio.TakeSnapshot | Bearer | unversioned | TakePortfolioSnapshotRequest | PortfolioSnapshotDto |  |
| POST | `api/crms/portfolio/snapshots/{asOf}/restatement` | Portfolio.Restate | Bearer | unversioned | RestatePortfolioRequest | PortfolioSnapshotDto |  |
| POST | `api/crms/portfolio/snapshots/{snapshotId:guid}/replay` | Portfolio.Replay | Bearer | unversioned |  | PortfolioReplayDto |  |
| GET | `api/crms/portfolio/summary` | Portfolio.Summary | Bearer | unversioned |  | PortfolioSummaryDto |  |
| GET | `api/crms/portfolio/trends` | Portfolio.Trends | Bearer | unversioned |  | PortfolioTrendsDto |  |
| GET | `api/crms/posting-mappings` | Postings.Mappings | Bearer | unversioned |  | List&lt;PostingAccountMappingDto&gt; |  |
| POST | `api/crms/posting-mappings` | Postings.ProposeMapping | Bearer | unversioned | PostingMappingRequest | PostingAccountMappingDto |  |
| POST | `api/crms/posting-mappings/{id:guid}/approve` | Postings.ApproveMapping | Bearer | unversioned | PostingMappingDecisionRequest | PostingAccountMappingDto |  |
| POST | `api/crms/posting-mappings/{id:guid}/reject` | Postings.RejectMapping | Bearer | unversioned | PostingMappingDecisionRequest | PostingAccountMappingDto |  |
| GET | `api/crms/postings` | Postings.Queue | Bearer | unversioned |  | List&lt;PostingInstructionDto&gt; |  |
| POST | `api/crms/postings` | Postings.Submit | Bearer | unversioned | SubmitPostingRequest | PostingInstructionDto |  |
| GET | `api/crms/postings/{id:guid}` | Postings.Detail | Bearer | unversioned |  | PostingInstructionDetailDto |  |
| GET | `api/crms/postings/{id:guid}/audit` | Postings.Audit | Bearer | unversioned |  | List&lt;PostingAuditDto&gt; |  |
| GET | `api/crms/postings/{id:guid}/cbs-confirmation` | Postings.Confirmation | Bearer | unversioned |  | List&lt;PostingConfirmationDto&gt; |  |
| GET | `api/crms/postings/{id:guid}/exceptions` | Postings.Exceptions | Bearer | unversioned |  | List&lt;PostingExceptionDto&gt; |  |
| GET | `api/crms/postings/{id:guid}/gl` | Postings.Gl | Bearer | unversioned |  | List&lt;GlReconciliationDto&gt; |  |
| POST | `api/crms/postings/{id:guid}/read-back` | Postings.ReadBack | Bearer | unversioned |  | PostingInstructionDto |  |
| GET | `api/crms/postings/{id:guid}/reconciliation` | Postings.Reconciliation | Bearer | unversioned |  | PostingReconciliationViewDto |  |
| POST | `api/crms/postings/{id:guid}/resolve-unknown` | Postings.ResolveUnknown | Bearer | unversioned | ResolveUnknownPostingRequest | PostingInstructionDto |  |
| POST | `api/crms/postings/{id:guid}/retry` | Postings.Retry | Bearer | unversioned | PostingReasonRequest | PostingInstructionDto |  |
| POST | `api/crms/postings/{id:guid}/reversal` | Postings.Reversal | Bearer | unversioned | PostingReversalRequest | PostingInstructionDto |  |
| POST | `api/crms/postings/{id:guid}/send` | Postings.Send | Bearer | unversioned |  | PostingInstructionDto |  |
| GET | `api/health/connectivity` | Health.CheckConnectivity | X-Api-Key | unversioned |  | ConnectivityReport |  |

#### Sign in

| Method | Route | Controller.Action | Auth | Version | Request | Response | #1-#4 |
|---|---|---|---|---|---|---|---|
| POST | `api/v1/Auth/change-password` | Auth.ChangePassword | Bearer | v1 | ChangePasswordRequest | Void |  |
| POST | `api/v1/Auth/login` | Auth.Login | none | v1 | LoginRequest | LoginResponse |  |
| POST | `api/v1/Auth/logout` | Auth.Logout | Bearer | v1 |  | Void |  |
| POST | `api/v1/Auth/refresh` | Auth.RefreshToken | none | v1 | RefreshTokenRequest | LoginResponse |  |
| GET | `api/v1/Users` | Users.GetAll | Bearer | v1 |  | List&lt;UserSummaryDto&gt; |  |
| POST | `api/v1/Users` | Users.Register | Bearer | v1 | RegisterUserApiRequest | UserDto |  |
| GET | `api/v1/Users/{id:guid}` | Users.GetById | Bearer | v1 |  | UserDto |  |
<!-- api-inventory:end -->
