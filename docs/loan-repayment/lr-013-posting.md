# CRMS-LR-013 (CRMSQA#17): core banking / GL posting and confirmation

Built on `lr/posting` for Wave B. This is deliverables A to D of the issue; E is the commits and tests named in the
register, F (staging UAT) and G (release readiness) are BOA's, after the migration is on TEST.

## A. Architecture assessment

What the CRMS and core banking (BOA's Fineract fork, `tpbackend`) do today, read from the code.

| Area | What exists | Where |
|---|---|---|
| Core banking adapter | `IFineractDirectService` / `FineractDirectService` over `/fineract-provider/api/v1`; one authenticated `HttpClient`; base URL split from the `/core` services | `Infrastructure/ExternalServices/FineractDirect` |
| Loan booking | create, approve, disburse with the CRMS reference as the loan `externalId`; resumable; read back after disburse | `BookApprovedLoanAsync` (LR-003) |
| Repayment posting | none before this work: the CRMS posted no loan transaction | added here: `PostLoanTransactionAsync` |
| GL posting interface | none: core banking writes the GL from the product's accounting rules (cash or accrual based) when it posts a loan transaction; journal under `L{transaction id}` | `tpbackend` `accounting/journalentry`, `CashBasedAccountingProcessorForLoan` |
| Chart of accounts | held in core banking (`GET /glaccounts`); the product maps payment types and charges to GL accounts there | core banking configuration |
| Status inquiry | none by our reference: loan transaction `externalId` is unique (`m_loan_transaction.external_id`) but there is no lookup by it; the only way back is `GET /loans/{id}?associations=transactions` | `tpbackend` `LoanTransaction` |
| Idempotency | `Idempotency-Key` header ignored (verified on the sandbox, 14 Jun 2026, RH-SHF #17 comment); duplicate `externalId` refused with the generic `error.msg.unknown.data.integrity.issue` (HTTP 403), which does not say which column | simulator keeps both |
| Reversal interface | `POST /loans/{id}/transactions/{txnId}` (adjust to zero, `command=undo` accepted): found by transaction id alone, no check that it belongs to the loan, undoing an undone transaction is accepted and journals the reversal again | guarded in the CRMS here |
| Batch posting | standing instruction at booking: nightly all-or-nothing debit of the linked savings account; failures only in `/standinginstructionrunhistory` | mirrored since Wave A |
| CRMS subledger | `LoanFinancialEvent` mirror (append-only, revision rows for reversals and replays), `LoanBalanceProjection` | `LoanServicingSync` (LR-005) |
| Maker-checker | the LR-012 approval engine and its `IApprovalGate`; two-person switches and policy | LR-012, LR-020 |
| Reconciliation | nightly `ServicingReconciliationJob`: loan figures only; the GL was never compared | extended here (GlReconciliationEnabled) |
| Background jobs | hosted services on both hosts (intranet and API), each guarded by a database key | `BackgroundServices` |

### Ownership matrix (GL-ASSESS, DOD-01, DOD-02)

| Question | Owner |
|---|---|
| Facility | Core banking holds the loan; the CRMS holds the facility record (`CreditFacility`) and its identity |
| Financial posting | Core banking. The CRMS asks for it, through `FinancialPostingOrchestrator` only, after two people approved it |
| GL entries | Core banking's accounting rules. The CRMS never posts GL and never makes a balancing entry; it reads `GET /journalentries` |
| Confirmation of success | Core banking's loan as read back (the transaction under the CRMS's externalId), then its journal. Never the API answer or the approval |
| Accounting balance | Core banking and its GL |
| Operational projection | The CRMS (`LoanBalanceProjection`), built only from what core banking holds |
| Reversal authority | BOA through the LR-012 approval engine (Reversal action), carried out by core banking's undo |

Decisions G1 to G3 keep their defaults in the register: core banking generates the GL (no GL adapter); no
idempotency or status inquiry (CRMS database constraints plus read-back, unknowns resolved by two people); FT-001
feeds the portal through FACILITY_BOOKED behind its switch.

## B. Accounting mapping

`PostingAccountMapping`, one version per transaction type and programme (or `*` for every programme), proposed by a
Financial Control maker or GM Finance and approved by a different Financial Control checker or GM Finance. No
SystemAdmin bypass. Approval supersedes the version in force in the same save. Each holds:

- the core banking payment type id (repayment, goodwill credit, refund) or charge id (FT-006);
- optionally the GL account core banking's rule should debit and the accounts it may credit (core banking GL
  account ids, never numbers in code), which the GL check compares the journal against;
- the currency and a description of the treatment.

An instruction records the mapping id and version it was approved under; if a different version is in force when it
is sent, it is stopped (CBS-015).

| FT | Type | Core banking call | Approval actions (LR-012) | Switches (all off) |
|---|---|---|---|---|
| FT-001 | Principal disbursement | none: consumed from the read-back | none | PostingOrchestratorEnabled |
| FT-002 | Cash repayment | `transactions?command=repayment` | ManualCollectionMatch, SuspenseAllocation | + LoanRepaymentEngineEnabled, CashRepaymentPostingEnabled |
| FT-003 | Grain offset | `transactions?command=repayment` (GMP payment type) | GrainOffset | + LoanRepaymentEngineEnabled, GrainRepaymentPostingEnabled |
| FT-004 | Mixed component | `transactions?command=repayment` | the component's own | + LoanRepaymentEngineEnabled, MixedRepaymentEnabled, the component's switch |
| FT-005 | Interest posting | none: consumed (accrual, income posting) | none | PostingOrchestratorEnabled |
| FT-006 | Charge | `loans/{id}/charges` with externalId | Adjustment (the matrix has no charge action) | + LoanRepaymentEngineEnabled |
| FT-007 | Reversal | `transactions/{txn}?command=undo`, after the CRMS's guards | Reversal | + LoanRepaymentEngineEnabled, FinancialReversalEnabled |
| FT-008 | Adjustment | `transactions?command=goodwillCredit` | Adjustment | + LoanRepaymentEngineEnabled |
| FT-009 | Refund / excess | `transactions?command=creditBalanceRefund` (only on an overpaid loan, up to the overpayment) | Refund, ExcessValueResolution | + LoanRepaymentEngineEnabled |
| FT-010 | Final settlement | `transactions?command=repayment` for exactly what is owed | the repayment actions, SettlementCorrection | + LoanRepaymentEngineEnabled |

## C. State machine

Stored statuses, held apart: `ApprovalStatus` (Pending, Verified, NotRequired, Refused), `Status` (Draft, Approved,
Queued, Sending, Sent, Unknown, Confirmed, Rejected, Failed, Reversed), `GlStatus` (NotChecked, Pending, Confirmed,
Hold, NotApplicable) and `ReconciliationStatus` (NotReconciled, Hold, Reconciled). The issue's sixteen states are
worked out from them (`FinancialPostingInstruction.LifecycleStage`), so nothing stores a second status that can
disagree:

| Issue state | Stored |
|---|---|
| Draft / PendingApproval | Draft, approval Pending |
| ApprovedForPosting | Approved |
| ReadyForPosting | Queued |
| PostingSubmitted | Sending |
| PostingPending | Sent (core banking answered, or is holding it for its own second user) |
| PostingUnknown | Unknown |
| PostingRejected | Rejected |
| CBSConfirmed | Confirmed, GL not checked |
| GLPending | Confirmed, GL Pending |
| GLConfirmed | Confirmed, GL Confirmed (or NotApplicable) |
| ReconciliationHold | Confirmed, reconciliation Hold |
| Reconciled | Confirmed, reconciliation Reconciled |
| ReversalRequested / ReversalPending | the reversal instruction Queued / Sending or Sent |
| Reversed | Reversed |
| (NotPosted) | Failed: stopped before the call, or an unknown resolved by two people as never posted |

Transitions only go forward. Unknown is left only by the read-back finding the posting (Confirmed) or by an approved
UnknownPostingResolution after a fresh read-back still finds nothing (Failed). A retry of Rejected or Failed goes back
to Queued under the same externalId. Confirmed never goes back and is never deleted.

## D. Technical design

**Orchestration** (`Application/Posting/FinancialPostingOrchestrator`):

- A to C, `SubmitAsync`: one instruction per (source system, source transaction, type) and per approval; the gate
  checks the approval (every stage, this version, distinct people, requester not a signer, amount, loan, action,
  open reconciliation differences); `PostingReadiness.Static` checks facility, programme, borrower, currency,
  approval kind, source, mapping; the approval is claimed (`ExecutionClaimKey`) by the instruction in the same save.
- D and E, `SendAsync`: switches; the loan's posting lock; the gate again (it now accepts the posting that claimed the
  approval); readiness again with the loan read back (loan and client are the facility's, currency, what the loan
  still owes or holds overpaid, the original of a reversal); then the lock and Sending are saved together before the
  call, under concurrency tokens. The call goes through `IFineractDirectService` with the CRMS externalId
  `CRMS-PI-{instruction id}` and the payment type from the mapping. The answer is recorded as an attempt.
- F, `ResolveAsync`: reads the loan (or its charges) and finds the externalId; a reversal is confirmed by the original
  now marked reversed. A late read never overwrites a newer one. Not found: a refusal stays Rejected, anything else
  Unknown; after the settle time an exception is raised for a person.
- G to I, `ReconcileAsync`: the mirror is brought up through `LoanServicingSync`; `GlReconciliationService` reads the
  journal and checks balance, amount, duplicates and mapped accounts, with a grace period before delayed and a
  longer one before missing; Reconciled needs core banking, GL and mirror; RH-SHF hears POSTING_STATUS_CHANGED per
  stage (only Reconciled is `confirmed: true`).
- The worker (`PostingWorkerBackgroundService`, both hosts) recovers Sending cut off by a restart, resolves
  in-flight outcomes whatever the switches say, sends queued ones and reconciles confirmed ones.
- The nightly reconciliation records core banking's disbursements and interest postings as consumed instructions and,
  with GlReconciliationEnabled, checks the journal of every mirrored transaction.

**Exceptions** reuse the servicing exception register (owner, severity, two-person resolution, and the gate's hold on
further postings) with fourteen new types; the read-back never clears them itself.

**Tables** (no migration on this branch; see the integrator notes): `FinancialPostingInstructions` (unique
`Reference`, `IdempotencyKey`, `(SourceSystem, SourceTransactionId, TransactionType)`, `ApprovalRequestId`;
concurrency token `Version`), `FinancialPostingAttempts`, `FinancialPostingConfirmations`, `FinancialPostingAudits`
(all append-only), `GlPostingReconciliations` (unique `(CbsLoanId, CbsTransactionId, Kind)`), `PostingAccountMappings`
(unique `(TransactionType, Programme, Version)`), `PostingFacilityLocks` (key `FacilityId`, concurrency token).

**API** (`/api/crms/postings`, `/api/crms/posting-mappings`): submit, queue, status, CBS confirmation, GL, reconciliation,
exceptions, audit, send, read back, retry, resolve unknown, request reversal; mappings list, propose, approve, reject.
Approving a reversal is the LR-012 approval of the Reversal request.

**Security**: roles are read from the database on every call; SystemAdmin is in no posting role; maker-checker by
user id on approvals and mappings; core banking credentials stay in configuration; the repayment account is masked.

## What is not in this branch

- Cash intake and bank-feed matching (LR-010), grain allocation (LR-009) and the mixed-repayment reservation (LR-011)
  are Wave C. FT-002 to FT-004 and FT-009/010 post through the orchestrator once those produce approvals; the
  orchestrator's own checks (approval, readiness, obligation, no over-settlement) are built and tested.
- CPF and NAPEIFP borrower rules (LR-019, Wave E): programmes are kept apart generically; the ESP and cooperative
  structures arrive with their adapters.
- Staging UAT (L13-UAT, DOD-12) and production activation (DOD-13) are BOA's.
