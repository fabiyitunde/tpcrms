# CRMS-LR-001-A / D02 / D03: code and database inventory of the booking and balance path

CRMSQA#5. Written on 2026-12-07 from the `loan-repayment` branch at b128ff04 (Waves A and B merged, migrations up
to `20261207074118_LoanRepaymentWaveB2`). Every class, table and route below was read in the code, not taken from
earlier replies. Where something is described as "behind a switch" the switch is in
`src/CRMS.Domain/Aggregates/Servicing/FinancialSwitchNames.cs`, registered off, and turned on only by two people in
Admin > Financial Controls.

Classification used in the tables (the issue's own terms): **Existing and verified** (code and a passing test),
**Existing but incomplete**, **Requires modification**, **Missing**, **Pending BOA decision**.

## 1. Baseline

| Item | Value |
|---|---|
| Repository and branch | `tpcrms`, branch `loan-repayment` (merged from `lr/approvals`, `lr/products`, `lr/schedules`, `lr/contracts`, `lr/booking`, `lr/posting`) |
| Commit | b128ff04 |
| Runtime | .NET 9 (`net9.0` in every project), C# records and nullable reference types |
| Database | MySQL through EF Core 9.0.2 and Pomelo.EntityFrameworkCore.MySql 9.0.0; one `CRMSDbContext` (161 `DbSet`s) |
| Migrations | 129 in `src/CRMS.Infrastructure/Persistence/Migrations`. Loan repayment ones: `20261205054146_LoanRepaymentWaveA1`, `20261205063056_LoanRepaymentWaveA2`, `20261207002504_LoanRepaymentWaveA3`, `20261207010717_LoanRepaymentWaveA4`, `20261207061452_LoanRepaymentWaveB1`, `20261207074118_LoanRepaymentWaveB2`. All additive. Applied at startup while `Database:AutoMigrate` is true. |
| Hosts | `CRMS.API` (REST, Scalar reference at `/scalar/v1`) and `CRMS.Web.Intranet` (Blazor Server staff UI, Razor Pages for FACs and partners). `CRMS.Web.Portal` is an unused scaffold. |
| Deployment | TEST: push to `master` runs `.github/workflows/deploy.yml` (migration-safety scan, then docker compose on EC2). Production: published by hand. The `loan-repayment` branch is not yet deployed anywhere. |

## 2. Solution structure and module boundaries

Four layers, referenced in one direction only:

| Project | Holds | Loan repayment parts |
|---|---|---|
| `CRMS.Domain` | Aggregates, enums, interfaces of outside services | `Aggregates/Servicing` (facility, drawdown, booking request, mirror, projection, reconciliation, switches, policy, schedule versions), `Aggregates/Posting`, `Aggregates/Approvals`, `Aggregates/ProductCatalog` (versions and mappings), `Interfaces/IFineractDirectService.cs` |
| `CRMS.Application` | Hand-written request handlers (`IRequestHandler`, no MediatR), application services | `Servicing/` (booking, read-back, schedules, policy), `Posting/`, `Approvals/`, `ProductCatalog/Versions/` |
| `CRMS.Infrastructure` | EF Core, repositories, outside clients, background services, seeders | `Persistence/Configurations/Servicing/*`, `Persistence/Repositories/Servicing/*`, `ExternalServices/FineractDirect/*`, `ExternalServices/Rhshf/*`, `BackgroundServices/*` |
| `CRMS.API`, `CRMS.Web.Intranet` | Hosts | API controllers below; intranet pages in section 6 |

Every handler is registered by hand in `src/CRMS.Infrastructure/DependencyInjection.cs`; a missing registration
shows up as a swallowed exception in the intranet's `ApplicationService`, not at startup.

The three loan tracks share almost nothing before booking:

| Track | Case aggregate | Booking handler | Core banking call |
|---|---|---|---|
| Corporate | `LoanApplication` | `CompleteCorporateDisbursementHandler` (`Application/LoanApplication/Commands/CorporateLoanRestructureCommands.cs`) | `IFineractDirectService.BookApprovedLoanAsync` |
| NAMP | `NampApplication` | `ConfirmNampDeploymentHandler`, `RetryNampFineractBookingHandler` (`Application/Namp/Commands/NampWorkflowCommands.cs`) | same |
| RH-SHF | `RhshfCreditProfile` | `BookRhshfDisbursementHandler` (`Application/Rhshf/Commands/BookRhshfDisbursementCommand.cs`) | same |

From booking onwards they share one facility record (`CreditFacility`), built for all three by
`Application/Servicing/FacilityOrigins.cs`.

## 3. The booking path (credit decision to booked loan)

### 3.1 Components

| Step | Class and method | Table(s) | Classification |
|---|---|---|---|
| RH-SHF case received | `RhshfSubmissionController.Submit` (`POST v1/credit-profiles`) → `SubmitConsolidatedEopHandler` | `RhshfCreditProfiles`, `RhshfEopLines`, `RhshfFinancingEops` | Existing and verified (pre-A) |
| Credit decision | RH-SHF: committee and `RatifyRhshfCaseHandler`; NAMP: committee tiers and ratification; corporate: workflow and committee | `RhshfRatifications`, `CommitteeReviews` (NAMP rows have `LoanApplicationId = Guid.Empty`), `WorkflowInstances` | Existing and verified |
| Approved amount below the EOP total | `RatifyRhshfCaseHandler` while `RhshfOfferBelowEop` is on | `RhshfCreditProfiles.ApprovedAmount`, `CreditFacilities.ApprovedEopAmount` | Existing and verified (Wave B, switch off) |
| Offer | RH-SHF `RhshfOffer` (versioned, accepted by the FAC on the token-gated page); corporate `OfferLetter` (versioned); NAMP offer fields on `NampApplication` | `RhshfOffers` (now with `ProductVersionId`), `OfferLetters`, `NampApplications.OfferProductVersionId` | Existing and verified |
| Product version check | `ProductVersionGate.CheckAsync` (`ProductCatalog/Versions/ProductVersionGate.cs`) while `ProductVersioningEnabled` is on | `LoanProductVersions`, `ProgrammeProductMappings`, `ProductTermsExceptions` | Existing and verified (Wave B, switch off) |
| Booking readiness | `GetFacilityBookingReadinessHandler` (report always; a gate while `FacilityBookingReadinessGate` is on) | reads the case, offer, conditions, security, holds | Existing and verified (Wave B) |
| Booking request and approval | `RaiseFacilityBookingRequestHandler`, `DecideFacilityBookingRequestHandler`; approval through `IApprovalGate` (LR-012 engine, action `FacilityBooking`, checker GM Finance) while `FacilityBookingMakerChecker` is on | `FacilityBookingRequests`, `FacilityBookingRequestEvents`, `ApprovalRequests`, `ApprovalDecisions` | Existing and verified (Wave B, switch off) |
| Gate before core banking | `FacilityBookingGate.CheckAsync` (`Servicing/Booking/FacilityBookingGate.cs`), called by all four booking handlers | — | Existing and verified (Wave B) |
| Core banking booking | `FineractDirectService.BookApprovedLoanAsync` (`ExternalServices/FineractDirect/FineractDirectService.Booking.cs`): create the loan with `externalId`, approve, disburse; `ApproveOnly` for a progressive facility | core banking `m_loan` (external) | Existing and verified |
| Case's own record | RH-SHF `RhshfDisbursement` (`FineractLoanId`, `FineractLoanAccountNumber`, `CoreBankingDisbursedOn`); NAMP `NampApplication.FineractLoanId`; corporate `LoanApplication.FineractLoanId` | `RhshfDisbursements` (unique booked cycle), `NampApplications`, `LoanApplications` | Existing and verified (pre-A) |
| Facility record | `FacilityBookingRecorder.RecordAsync` → `CreditFacility` and `FacilityBookingAttempt` | `CreditFacilities` (unique `FacilityReference`; unique `(Track, SourceId, Cycle)`; unique `CbsLoanId`), `FacilityBookingAttempts` | Existing and verified (Wave A) |
| Unclear outcome | `ResolveFacilityBookingHandler` reads the loan back by reference (`FindLoanIdByExternalIdAsync`), never books again | `FacilityBookingRequests.Status = PendingReconciliation / UnderInvestigation` | Existing and verified (Wave B) |
| Drawdowns | `RequestFacilityDrawdownHandler`, `DecideFacilityDrawdownHandler`, `FacilityDrawdownExecution` → `DisburseTrancheAsync`, while `FacilityPartialDrawdowns` is on | `FacilityDrawdowns` (unique `ExternalId`, unique `CbsTransactionId`) | Existing and verified (Wave B, switch off; RH-SHF only) |
| Historical loans | `SearchCoreBankingLoansForLinkHandler`, `RequestHistoricalFacilityLinkHandler`, `DecideHistoricalFacilityLinkHandler`, `CreditFacility.LinkExistingLoan`, while `HistoricalFacilityOnboardingEnabled` is on | `CreditFacilities`, `ApprovalRequests` (action `HistoricalFacilityLink`) | Existing but incomplete: linking is built; opening-balance certification is LR-015 (Wave D) |
| Portal told | `FacilityBookedCallbackHandler` (FACILITY_BOOKED), `FacilityBookingEvents` (FACILITY_BOOKING_*), through `RhshfCallbackAttempt` outbox and `RhshfCallbackDispatcher` | `RhshfCallbackAttempts`, `ServicingPortalEvents` | Existing and verified (behind `ServicingPortalEventsEnabled`, `FacilityBookingEvents`) |
| Back-fill | `CreditFacilityBackfill` at startup: a facility for every disbursed loan that has none | `CreditFacilities` | Existing and verified (runs without a switch; accepted deviation, see LR-003 FR-019) |

### 3.2 Sequence: credit decision to booked loan (D03)

All three tracks follow the same shape from the offer onwards. The RH-SHF case is shown because it is the one the
portal sees. Steps in square brackets only happen while their switch is on.

```mermaid
sequenceDiagram
    autonumber
    participant P as RH-SHF portal
    participant C as CRMS
    participant DB as CRMS database
    participant A as Approval engine (LR-012)
    participant CBS as Core banking (Fineract)
    P->>C: POST v1/credit-profiles (FAC, programme, season, EOPs, financing)
    C->>DB: RhshfCreditProfile, EOP lines (raw body kept)
    C-->>P: 201 reference, token, profiling link
    Note over C: Profiling, appraisal, risk review, committee, legal clearance
    C->>DB: RhshfRatification (approved amount; [below the EOP total with RhshfOfferBelowEop])
    C->>DB: RhshfOffer v1..n ([product version recorded with ProductVersioningEnabled])
    C-->>P: OFFER_READY (outbox, signed)
    P->>C: FAC accepts on the token-gated offer page
    C-->>P: OFFER_ACCEPTED
    Note over C: Case at the Disbursement stage
    C->>C: [Booking readiness gate]
    C->>DB: [FacilityBookingRequest raised by the Disbursement Officer]
    C->>A: [ApprovalRequest FacilityBooking]
    A-->>C: [approved by GM Finance, a different person]
    C->>C: FacilityBookingGate: approval verified for this principal, booker holds the role, used once
    C->>CBS: create loan (externalId = {reference}-C{cycle}), approve, disburse [approve only for a progressive facility]
    alt answer received
        CBS-->>C: loan id, account, status
    else answer lost or unclear
        C->>CBS: look the loan up by externalId, read it back
        Note over C: never booked a second time
    end
    C->>DB: RhshfDisbursement, then CreditFacility + FacilityBookingAttempt
    C->>DB: [ScheduleVersion 1 from core banking's schedule]
    C-->>P: FACILITY_BOOKED, [FACILITY_BOOKING_* updates]
```

### 3.3 Sequence: the balance path (core banking to the portal)

```mermaid
sequenceDiagram
    autonumber
    participant J as Nightly run / staff refresh / portal refresh
    participant S as LoanServicingSync
    participant CBS as Core banking
    participant DB as CRMS database
    participant P as RH-SHF portal
    J->>S: SyncAsync(facility)
    S->>CBS: GET /loans/{id}?associations=transactions,repaymentSchedule
    S->>CBS: GET /standinginstructionrunhistory
    alt core banking unavailable
        S->>DB: LoanBalanceProjection status Unavailable, no figures
    else read
        S->>DB: LoanFinancialEvents (append-only; reversal = new row)
        S->>DB: ServicingDebitFailures
        S->>DB: LoanBalanceProjection (new version only when a figure changed)
        S->>DB: ServicingReconciliationExceptions for any difference (hold, never adjust)
        S->>DB: [ScheduleVersion when core banking's schedule changed]
        S->>DB: ServicingPortalEvents (per family, versioned, de-duplicated)
    end
    J->>CBS: [GET /journalentries per mirrored transaction (GlReconciliationEnabled)]
    J->>DB: [GlPostingReconciliations, GL exceptions]
    DB-->>P: RhshfCallbackAttempt outbox: REPAYMENT_*, BALANCE_UPDATED, FACILITY_*, SCHEDULE_*
    P->>J: GET v1/credit-profiles/{reference}/facility, /balance, /schedule, /repayments (read-only)
```

## 4. The balance and posting path

| Concern | Class | Table(s) | Source of truth | Classification |
|---|---|---|---|---|
| Transaction mirror | `LoanServicingSync` (`Servicing/ReadBack/LoanServicingSync.cs`), `LoanFinancialEvent` | `LoanFinancialEvents` (unique `(FacilityId, CbsTransactionId, Revision)`) | Core banking | Existing and verified |
| Balance | `LoanBalanceProjection` | `LoanBalanceProjections` (unique `(FacilityId, ProjectionVersion)`) | Core banking's figures, versioned on change | Existing and verified |
| Failed nightly debits | `ServicingDebitFailure` | `ServicingDebitFailures` (unique `HistoryKey`) | Core banking's standing-instruction history | Existing and verified |
| Reconciliation | `ServicingReconciliationJob`, `ServicingReconciliationRules`, `ServicingReconciliationBackgroundService` | `ServicingReconciliationRuns` (unique `ScheduledFor`), `ServicingReconciliationExceptions`, `ServicingExceptionResolutionSteps` | — | Existing and verified |
| Balance rebuild | `ProjectionRebuildRequest` (two people) | `ServicingProjectionRebuilds` | Stored events | Existing and verified |
| Schedule versions | `ScheduleVersionRecorder`, `ScheduleVersion`, `ScheduleAmendmentRequest` (reschedule through `CreateRescheduleRequestAsync` / `ApproveRescheduleRequestAsync`) | `ScheduleVersions` (unique `ActiveFacilityKey`, unique `(FacilityId, VersionNumber)`), `ScheduleVersionLines`, `ScheduleAmendmentRequests`, `ScheduleAmendmentSteps` | Core banking's schedule engine | Existing and verified (switch off) |
| Money approvals | `ApprovalRequest`, `ApprovalMatrixVersion`, `ApprovalGate` (`Application/Approvals/ApprovalServices.cs`) | `ApprovalRequests`, `ApprovalRequestVersions`, `ApprovalDecisions`, `ApprovalEvidence`, `ApprovalRequestEvents`, `ApprovalMatrixVersions`, `ApprovalDelegations` | — | Existing and verified (switch off) |
| Posting | `FinancialPostingOrchestrator`, `PostingWorkerBackgroundService`; core banking `PostLoanTransactionAsync`, `UndoLoanTransactionAsync`, `AddLoanChargeAsync` | `FinancialPostingInstructions` (unique `Reference`, `IdempotencyKey`, `(SourceSystem, SourceTransactionId, TransactionType)`, `ApprovalRequestId`), `FinancialPostingAttempts`, `FinancialPostingConfirmations`, `FinancialPostingAudits`, `PostingFacilityLocks` | Core banking (confirmed only by read-back) | Existing and verified (switch off) |
| GL check | `GlReconciliationService` (`Application/Posting/GlReconciliationService.cs`) | `GlPostingReconciliations` (unique `(CbsLoanId, CbsTransactionId, Kind)`), `PostingAccountMappings` | Core banking's accounting rules, `GET /journalentries` | Existing and verified (switch off); BOA's mappings not entered |
| Repayment intake (grain, cash, mixed) | — | — | — | Missing: LR-007 to LR-011 (Wave C) |
| Reversal case workflow | — (the reversal posting itself exists) | — | — | Missing: LR-014 (Wave D) |
| Statements, portfolio | — | — | — | Missing: LR-016, LR-017 (Wave D) |

## 5. API inventory (loan repayment)

| Controller | Routes | Auth |
|---|---|---|
| `RhshfSubmissionController` | `POST v1/credit-profiles`, `POST v1/credit-profiles/{reference}/token`, `GET v1/credit-profiles/{reference}/status` | `X-Api-Key` (constant-time), plus signature while `PortalInboundRequestSigning` is on |
| `RhshfServicingController` | `GET v1/credit-profiles/{reference}/facility`, `/facility/schedule`, `/facility/schedule/history`, `/facility/balance`, `/facility/repayments`, `GET .../repayments/{eventId}/allocation`, `GET .../reconciliation`, `POST .../facility/refresh` | as above |
| `ApprovalPolicyController` | `GET v1/approval-policy/stages` | as above |
| `FacilityBookingController` | `api/crms/credit-offers/{track}/{sourceId}/booking-readiness`, `/lifecycle`, `/core-banking-loans`; `api/crms/facility-booking-requests[/{id}[/approve, /reject, /cancel, /investigation]]`; `api/crms/facilities/{id}[/drawdowns[/{drawdownId}/decision, /send, /resolve], /reconciliation, /booking/resolve]`; `api/crms/facility-booking-exceptions`; `api/crms/facility-links[/{approvalRequestId}/decision]` | staff Bearer token |
| `PostingsController` | `api/crms/postings[/{id}[/cbs-confirmation, /gl, /reconciliation, /exceptions, /audit, /send, /read-back, /retry, /resolve-unknown, /reversal]]`; `api/crms/posting-mappings[/{id}/approve, /reject]` | staff Bearer token |
| `ScheduleVersionsController` | `api/crms/facilities/{facilityId}/amortisation/{preview, interest/preview, generate, active, versions, recalculation-requests}`; `api/crms/amortisation/schedules/{scheduleId}[/replay]`; `api/crms/amortisation/recalculation-requests/{requestId}/{approve, reject, withdraw, retry}` | staff Bearer token |

## 6. Background services

All of these are registered in `AddInfrastructure`, which both hosts call, so each runs in the API host and the
intranet host at the same time. That is why every guard below is a database constraint or a row lock, not an
in-process lock.

| Service | Does | Guard against running twice |
|---|---|---|
| `RhshfCallbackBackgroundService` → `RhshfCallbackDispatcher` | Sends due outbox rows to the portal; 5 attempts, retry after 1, 3, 7, 15 minutes | Row status and attempt numbers |
| `ServicingReconciliationBackgroundService` → `ServicingReconciliationJob` | Nightly read-back and reconciliation (3-minute start delay) | Unique `ServicingReconciliationRuns.ScheduledFor` |
| `PostingWorkerBackgroundService` → `FinancialPostingOrchestrator` | Sends queued postings, resolves unknown outcomes by read-back, runs the GL check | `PostingFacilityLocks`, `Version` tokens, unique keys |
| `NotificationProcessingService`, `CreditCheckBackgroundService` and others | Not part of the loan repayment path | — |

## 7. Staff pages (intranet)

My approvals (`/approvals`, `/approvals/{id}`), Approval Matrix (`/admin/approval-matrix`), Acting Assignments
(`/admin/approval-delegations`), Posting queue (`/servicing/postings`, `/servicing/postings/{id}`), Posting Account
Mappings (`/admin/posting-mappings`), Financial Controls (`/admin/financial-controls`), Product Versions
(`/admin/product-versions`), Servicing Reconciliation (`/admin/servicing-reconciliation`), Booking Reconciliation
(`/admin/booking-reconciliation`), and on each case's loan account page the Repayments tab
(`Components/Shared/RepaymentsTab.razor`) with the schedule versions panel (`ScheduleVersionsPanel.razor`). None of
these has been opened in a browser on TEST yet.

## 8. Outside dependencies

| Dependency | Client | Used for |
|---|---|---|
| Core banking (Fineract fork, `/core_banking/api/*`) | `FineractDirectService` (`IFineractDirectService`) | Products, clients, booking, read-back, journal entries, reschedule, postings |
| Core banking customer service (`/core/*`) | `ICoreBankingService` | Account and customer look-ups (not on the servicing path) |
| RH-SHF portal | `RhshfCallbackService` (signed webhook, V1 and V2 signatures, key ids) | All updates to the portal |
| NAMP partner | `NampCallbackService` | NAMP status updates (booking update retried, `FacilityBookingEvents`) |
| SmartComply | bureau and CAC clients | Not on the servicing path |

## 9. What this inventory found missing or risky

1. Repayment intake (grain, cash, mixed) does not exist yet; the posting orchestrator has nothing but manual matching
   and approved corrections to post until Wave C.
2. The real-MySQL guards (two officers at once, two workers at once) are proven only by unit tests and by the TEST
   checks; Docker cannot run on the development laptop.
3. None of the Wave B migrations or pages has been applied or opened on TEST.
4. Two hosts run the same workers. Every worker relies on database constraints; a new worker must do the same.
5. BOA has not entered the posting account mappings, the approval escalation threshold and limits, or the product
   versions. With no approved mapping a posting type cannot be sent; with no threshold nothing is escalated and with
   no limit no amount ceiling applies; with no version in force a booking is refused once `ProductVersioningEnabled`
   is on. These are entries BOA makes on TEST, not code.
