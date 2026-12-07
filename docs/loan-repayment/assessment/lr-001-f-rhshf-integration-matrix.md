# CRMS-LR-001-F / D07 / AC-06: RH-SHF field-level integration impact matrix

CRMSQA#5. Written on 2026-12-07 from the code on `loan-repayment` at b128ff04. It replaces the short #78 table in our
#9 reply (item 5). It is the CRMS's side: what the CRMS receives from the portal, what it sends back, who owns each
fact, and what happens when a message is lost, repeated or late. The portal team's own mapping (their M1/M2) is the
other half and is not evidenced in this repository.

Wire details of the servicing updates and reads are in `docs/loan-repayment/lr-006-contract.md`; this document does
not repeat them field by field, it places them in the whole integration.

## 1. Channels

| Direction | Channel | Code | Authentication | Failure handling |
|---|---|---|---|---|
| Portal → CRMS | `POST v1/credit-profiles` (case submission or amendment) | `RhshfSubmissionController.Submit` → `SubmitConsolidatedEopHandler` | `X-Api-Key`, constant-time compare; with `PortalInboundRequestSigning` on, a signature over method, path, body, timestamp and nonce | Validation errors are permanent (400 `validation_failed` / `eop_reconciliation_failed`, 409 `eop_changed` / `eop_on_another_case` / `amendment_refused`, 404 `case_not_found`); the same `submissionId` again is idempotent |
| Portal → CRMS | `POST v1/credit-profiles/{reference}/token`, `GET .../status` | same controller | same | 404 for an unknown case |
| Portal → CRMS | `GET v1/credit-profiles/{reference}/facility[/schedule, /schedule/history, /balance, /repayments]`, `GET .../repayments/{eventId}/allocation`, `GET .../reconciliation` | `RhshfServicingController` | same; the asking FAC is named by `facId` | Another FAC's case, an unknown case, another track and a case with no booked loan all answer the same 404; `404 not_enabled` while the reads are off; null, never zero, for a figure that cannot be given |
| Portal → CRMS | `POST .../facility/refresh` | `RhshfServicingController` | same | At most once per facility per configured interval (`Servicing:PortalRefreshMinIntervalMinutes`); reads only, posts nothing |
| Portal → CRMS | `GET v1/approval-policy/stages` | `ApprovalPolicyController` | same | Answers not enabled while `ApprovalEngineEnabled` is off |
| CRMS → portal | The portal's CRMS webhook (`callbackUrl` given at submission) | `RhshfCallbackService`, outbox `RhshfCallbackAttempts`, `RhshfCallbackDispatcher` | `X-CRMS-Signature` (V1, body), `X-CRMS-Signature-V2` (timestamp and body), with `WebhookSigningKeyRotation` on also `X-CRMS-Key-Id` and `X-CRMS-Signature-Set` | 5 attempts, retries after 1, 3, 7 and 15 minutes; the body is frozen when raised, so a retry is byte-identical under the same `eventId`; the portal de-duplicates on `eventId` |
| FAC (browser) → CRMS | Token-gated pages `Pages/Rhshf/Profiling`, `Pages/Rhshf/Offer` on the intranet host | Razor Pages, no Blazor circuit | One-time token from the submission or token refresh | Expired token → `SessionExpired` page |

## 2. Identifiers

| Identifier | Owner | Where the CRMS keeps it | Sent to the portal as | Notes |
|---|---|---|---|---|
| `submissionId` | Portal | `RhshfCreditProfiles.SubmissionId` | `submissionId` on case updates | Idempotency key of a submission |
| Case reference | CRMS | `RhshfCreditProfiles.Reference` | `reference` / `caseReference` | Returned on 201 |
| Cycle | CRMS | `RhshfCreditProfiles.CurrentCycleNumber`, `RhshfDisbursements.CycleNumber`, `CreditFacilities.Cycle` | `cycle` | A case books one loan per review cycle |
| Facility reference | CRMS | `CreditFacilities.FacilityReference` = `{reference}-C{cycle}` | `facilityReference` | Also the loan's `externalId` in core banking; the #78 match key |
| Facility id | CRMS | `CreditFacilities.Id` | `facilityId` | FACILITY_BOOKED event id is `evt_{facilityId}` |
| FAC id | Portal | `RhshfCreditProfiles.FacId`, `CreditFacilities.BorrowerPartyId` | `facId` | Reads are refused for any other FAC |
| Programme, season | Portal | `RhshfCreditProfiles.ProgrammeCode`, `SessionCode`; `CreditFacilities.Programme`, `Season` | `programme`, `season` | Checked against the booking while `ServicingPortalLifecycleUpdates` is on |
| EOP id, reference, revision, snapshot hash | Portal | `RhshfFinancingEops` | `facility.eops[]` (lifecycle updates on) | The EOPs must add up to the amount booked |
| Offer id and version | CRMS | `RhshfOffers.Id`, `RhshfCreditProfiles.OfferVersion`; `CreditFacilities.OfferId`, `OfferVersion` | `offer.version`, `facility.offerId`, `facility.offerVersion` | |
| Product code and version | CRMS (BOA config) | `CreditFacilities.ProductVersionId`, `ProductVersionNumber` | `facility.productCode`, `facility.productVersion` | Only once recorded (`ProductVersioningEnabled`) |
| Core banking loan id and account | Core banking | `CreditFacilities.CbsLoanId`, `LoanAccountNumber`; `RhshfDisbursements.FineractLoanId` | `cbsLoanId`, `loanAccountNumber`, `decision.loanNumber` | |
| Core banking transaction id | Core banking | `LoanFinancialEvents.CbsTransactionId` | `repayment.cbsTransactionId` and the allocation read | |
| BOA repayment account | FAC / portal | `RhshfCreditProfiles.BoaAccountNumber`, `CreditFacilities.RepaymentAccountNumber` | masked (`repaymentAccountMasked`) | Used only for repayment collection; the loan is disbursed to core banking's settlement account |
| Posting reference | CRMS | `FinancialPostingInstructions.Reference` (`CRMS-PI-...`, also the transaction `externalId`) | `POSTING_STATUS_CHANGED` | |
| Approval reference | CRMS | `ApprovalRequests.Reference` | in posting and booking updates | |

Names are never keys and are not sent on servicing updates.

## 3. Functional areas

Each row names what crosses between the two systems today, who owns the fact, and the impact of the loan repayment
work. "No CRMS interface" means the CRMS neither receives nor sends anything for that area; it is the portal's alone.

| Area | Portal → CRMS | CRMS → portal | Owner of the fact | Loan repayment impact |
|---|---|---|---|---|
| FAC registration and Original EOI approval | FAC block on submission: `facId`, `companyName`, `rcNumber`, `tin`, `boaAccountNumber`, contact, state, LGA | none | Portal | None. The CRMS takes the FAC as given and verifies the company itself (CAC). |
| Seasonal applications and farmer participation | `programme.code/name`, `session.code/name`, `farmerCount`, `farmerSchedule[]` (EOP id, farmer ref, BVN, NIN, NUBAN) | none | Portal | Farmers are never borrowers (XP-RHSHF); farmer identifiers feed Farmer 360 checks only. |
| EOP submission and BOA approval | `totalEopValue`, `currency`, `eopLines[]`, `financing` (input lines, charges, totals, approved EOP total, loan amount, financed EOPs), `amendsReference` for an amendment | 409 `eop_changed` with the EOPs that differ; `amendment` block on updates | Portal (EOP); CRMS (what it financed) | The approved EOP is an operational request, never the booked amount (FC1, BK-01). With `RhshfOfferBelowEop` on, the approved amount may be lower. |
| Credit profiling and final offer | Token refresh; status read | `DECIDED` (`decision.outcome`, `approvedAmount`, reasons), `OFFER_READY` (offer status, version, amount), `CORRECTION_REQUIRED`, `SUBMITTED_FOR_REVIEW`, `CORRECTION_SUBMITTED`, `OFFER_ACCEPTED`; `creditStatus`, `stateVersion` on each | CRMS | The offer (id, version) is the credit authority on the facility. `CREDIT_APPROVED` keeps its meaning; no servicing update approves anything (D1). |
| Supplier acceptance and authorisation (#75) | none | none | Portal | The CRMS does not see supplier assignment or authorisation. No CRMS update carries a supply, distribution or payment instruction (`Lr006ContractTests.INT_021_to_INT_024_and_L6_SUPPLY_*`). The #75 gate is unchanged. |
| M&E supplier-delivery acknowledgement | none | none | Portal | No CRMS interface. |
| Farmer input distribution | none | none | Portal | No CRMS interface. Distribution never creates principal (`DrawdownTests.BK_14_BI_09_BI_10_AC_11_*`). |
| Programme financing reconciliation and use of proceeds (#78 LoanBooking) | none today | `FACILITY_BOOKED` (booking status, offer, EOPs, loan id), `FACILITY_AMENDED`, `FACILITY_CLOSED`, `FACILITY_SETTLED`, `FACILITY_BOOKING_*`, `FACILITY_DRAWDOWN_CONFIRMED`, `FACILITY_RECONCILED` | CRMS (booking), core banking (loan), portal (use of proceeds) | The CRMS booking event feeds #78, matched on facility reference (case reference and cycle). A booking that no longer matches its case is held, never sent (`FacilityBookingCheck`). Supplier payments stay use-of-proceeds records and never touch the loan. |
| GMP grain aggregation | none yet | none yet | Portal (GMP), CRMS (money side) | Grain offset intake is LR-007 to LR-009 (Wave C). The approval stages the portal must collect come from `GET v1/approval-policy/stages` (one matrix, A1). |
| Loan repayment status and statements | servicing reads; refresh request | `REPAYMENT_CONFIRMED`, `REPAYMENT_REVERSED`, `REPAYMENT_DEBIT_FAILED`, `BALANCE_UPDATED`, `SCHEDULE_ISSUED/AMENDED` or `SCHEDULE_ACTIVATED/SUPERSEDED`, `POSTING_STATUS_CHANGED` | Core banking (figures), CRMS (mirror and status) | The portal keeps no competing balance (INV-17). Statements and the FAC dashboard are LR-016 (Wave D); the CRMS supplies the data. |
| Portal issues #22, #38, #41, #48, #50, #73 | — | — | Portal | The CRMS has no code that reads or writes anything these issues define; their content is in the portal's repository and was not available here. The portal team should confirm none of them depends on a CRMS field not listed above. |

## 4. Status values

| Set | Values on the wire | Owner | Code |
|---|---|---|---|
| Case status | `RECEIVED`, `PROFILING_PENDING`, `PROFILING_IN_PROGRESS`, `UNDER_REVIEW`, `APPROVED`, `DECLINED`, `INFO_REQUIRED`, `EXPIRED`, `CANCELLED` | CRMS | `RhshfExternalVocabulary` (`Domain/Enums`) |
| Decision outcome | `APPROVED`, `DECLINED`, `INFO_REQUIRED` | CRMS | same |
| Offer status | `AVAILABLE`, `ACCEPTED`, `REJECTED`, `EXPIRED`, `SUPERSEDED` | CRMS | same |
| Booking status | `BOOKING_REQUESTED`, `BOOKING_PENDING`, `BOOKING_UNKNOWN`, `BOOKED_PENDING_RECONCILIATION`, `BOOKED_RECONCILED`, `BOOKING_REJECTED` | CRMS | `ServicingPortalPayloads` (lr-006-contract section 2.3) |
| Reconciliation status (balance and updates) | `CLEAN`, `MISMATCH`, `STALE` (older than 24 hours, D2), `UNAVAILABLE` | CRMS | `ServicingPortalPayloads.Status` |
| Posting status | `POSTING_STATUS_CHANGED` with `confirmed` only when the posting is Reconciled | CRMS | `FinancialPostingOrchestrator` |

An unknown value must be held by the portal, not guessed (schema version 1; a higher `schemaVersion` is held
unapplied).

## 5. Events: order and duplicates

| Family | Events | Order rule | Duplicate rule |
|---|---|---|---|
| Case (pre-booking) | `DECIDED`, `OFFER_READY`, `CORRECTION_*`, `SUBMITTED_FOR_REVIEW`, `OFFER_ACCEPTED` | `stateVersion` only goes up | `eventId` |
| FACILITY | `FACILITY_BOOKED` first, then `FACILITY_AMENDED`, `FACILITY_CLOSED`, `FACILITY_SETTLED` | `familyVersion` per facility from 1 with no gaps; nothing about a facility goes before `FACILITY_BOOKED` | `eventId`; unique `(FacilityId, Family, FamilyVersion)` and `DedupKey` in `ServicingPortalEvents` |
| BOOKING | `FACILITY_BOOKING_*`, `FACILITY_DRAWDOWN_CONFIRMED`, `FACILITY_RECONCILED` | per facility version | same |
| SCHEDULE | one stream per loan: `SCHEDULE_ACTIVATED/SUPERSEDED` while `ScheduleVersionsEnabled` is on, else `SCHEDULE_ISSUED/AMENDED` | versions only go up | same |
| REPAYMENT, BALANCE | `REPAYMENT_*`, `BALANCE_UPDATED` | sent only on a read where the loan reconciles | same |
| POSTING | `POSTING_STATUS_CHANGED` | per instruction | same |

## 6. Failure handling summary

| Failure | CRMS behaviour | Evidence |
|---|---|---|
| Portal sends the same submission twice | Same case returned | `SubmitConsolidatedEopHandler` (pre-A) |
| Portal sends an EOP already on another live case | 409 `eop_on_another_case`, nothing created | same |
| Webhook delivery fails | Retried 5 times with backoff, same body, same `eventId` | `RhshfCallbackDispatcher.MaxAttempts`, `RetryDelays` |
| Booking answer lost | Loan looked up by `externalId`, never booked twice; `BOOKING_UNKNOWN` | `BookingPendingReconciliationSimTests`, `Lr006ContractTests.INT_016_*` |
| Booking does not match its case | Held; nothing about the facility is sent until two people close the difference | `Lr006ContractTests.INT_003_*` to `INT_006_*` |
| Core banking unavailable on a read | Status `UNAVAILABLE`, no figures, nothing assumed | `Lr006ContractTests.INT_017_*` |
| Portal reads another FAC's case | 404, same answer as an unknown case | `Lr006ContractTests.INT_019_*` |
| Posting outcome unknown | Held as Unknown, resolved only by read-back or by two people; never resent | `PostingOrchestratorTests.CBS_008_*` |

## 7. What is still open

1. The portal's half of this matrix (their M1/M2 mapping, and #78's use of `facilityReference` as its match key) is
   not evidenced here.
2. Grain offset intake and its fields (LR-007 to LR-009) and cash intake (LR-010) are Wave C, so their rows above say
   "none yet".
3. The six portal issues named in section 3 could not be read from this repository.
