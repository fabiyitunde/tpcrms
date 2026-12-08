# CRMS-LR-014: reversals, cancellations and exception management

Deliverables A to D of CRMSQA#18 for the CRMS half. The portal's half (RH-SHF payment ledgers, the FAC panel) is the
portal team's assessment on the issue. Core banking stays the ledger, the schedule engine and the GL; the CRMS approves,
orchestrates, reconciles and reports.

## A. What existed, and what was reused, extended or added

| Need | Existing in the CRMS | Verdict |
|---|---|---|
| Approval before any correction (REV-R003) | LR-012 approval engine: `ApprovalRequest`, the versioned matrix, `IApprovalGate.VerifyAsync` with an execution key, one claim per approval | Reused. Reversal, Adjustment and SettlementCorrection already route to all four stages. One new action, `CorrectionCancellation` (FC maker and FC checker, moves no money, so a reconciliation difference does not hold it). |
| The reversal posting (REV-R002) | LR-013 orchestrator: FT-007 (core banking's undo), read back by the original marked reversed, GL checked from core banking's journal | Reused for whole reversals. Extended for partial ones: the same FT-007 instruction carries what stays on the loan, sent as core banking's adjust (below). |
| No double reversal (REV-R005) | An application check in the orchestrator (`FindReversalOfAsync`) and a non-unique index | Extended: a unique `ReversalSlot` on the instruction ("loan:transaction") while a reversal is live, cleared on refusal; and a unique `ActiveSlotKey` on the correction ("loan:original:revision"). |
| Transaction belongs to the loan (BELONGS) | `UndoLoanTransactionAsync` reads the loan first and refuses a transaction not on it | Reused, and the CRMS now also refuses a transaction its own record (the mirror) does not hold for the facility. |
| Compensating the subledger once (REV-R008) | `LoanFinancialEvent` mirror: a reversal appends a compensating row, unique per transaction and revision | Reused unchanged. |
| Cancellation before posting (RC-001) | Per-channel: grain allocations, cash receipts and mixed reservations each let go of their own reservation when their approval is rejected or cancelled; the orchestrator stops a posting whose reservation was let go | Reused: an approved cancellation stops the instruction (`Block`) or voids the approval (`VoidByCorrection`), and the channel's own lifecycle releases its reservation. |
| Unknown outcome (RC-002, REV-007) | The orchestrator's Unknown state, read back only, resolved by two people | Reused. A correction with an unknown reversal stays with its one instruction and is read back; nothing is raised under a new identity. |
| Grain reversed and held (REV-R011) | `GrainOffsetService` marks a reversed offset Reversed and holds its tonnes; release only by `ReversedGrainRelease` | Reused, plus a follow-up for an offset already reconciled (the worker no longer looks at it). |
| Cash chargebacks | `CollectionRouteService.RequestReversalAsync` for a receipt's own posting | Reused, plus the Wave C gap: a returned credit whose suspense allocation or mixed posting already stood now has a reversal action through the correction workflow. |
| Exception register (X1) | `ServicingReconciliationException`: one row per difference, two-person resolution, append-only steps | Extended into the one register: reference, category, stage, owner, money at stake, source transaction, linked duplicate, correction and approval references, closure evidence, reopen; plus `FinancialExceptionEvidence` (SHA-256, never removed). |
| Correction case | None | New: `FinancialCorrectionRequest` with `FinancialCorrectionAudit`. |
| Portal events (Stage I) | REPAYMENT_REVERSED and REPAYMENT_CONFIRMED from the read-back, versioned per family | Reused, with an optional `correction` block (schemaVersion 1). |

### What core banking (the Fineract fork) supports

| Capability | Core banking | How the CRMS uses it |
|---|---|---|
| Cancel an unposted transaction | Nothing to cancel: an unsent instruction exists only in the CRMS | The CRMS stops its own instruction or approval. |
| Full reversal | `POST /loans/{id}/transactions/{txn}?command=undo` | FT-007. No double-reverse guard and no belongs-to-loan guard: the CRMS enforces both before the call. |
| Partial reversal | `POST /loans/{id}/transactions/{txn}` with no command ("adjust"): the transaction is reversed and the new amount posted as a new repayment with the given externalId, in one step | FT-007 with `ReplacementAmount`. Read back by the original marked reversed and the replacement under the instruction's externalId. Needs TEST check. |
| Reversal status inquiry | None by the CRMS's reference; `GET /loans/{id}?associations=transactions` shows `manuallyReversed` | The read-back is the inquiry. |
| Compensating adjustment | `goodwillCredit` (carries an externalId) | FT-008 for interest and charge corrections. `waiveinterest` and charge waivers carry no externalId, so they could not be read back by key and are not used. |
| Reversal of a reversal | Not supported: an undone transaction stays undone | A reversal that should not have happened is put right by a new repayment under its own approval. |
| Value-dated correction | Adjust keeps the original's date; undo has no value date of its own | The replacement keeps the original's date and payment type. Backdating stays off (LR-011 default). |

## B. Correction policy matrix (defaults until BOA decides)

| Correction | When | Approval (default) | Core banking | Accounting |
|---|---|---|---|---|
| Cancellation (RC-001) | Draft, Approved or Queued instruction; or an approval not yet used | FC maker, FC checker | Nothing sent | None |
| Unknown outcome (RC-002) | Sending, Sent or Unknown | Not cancellable; resolved by read-back or two people (UnknownPostingResolution) | Read back | As found |
| Whole reversal (RC-003) | Confirmed repayment (FT-002, FT-003, FT-004, FT-010) | All four stages (Reversal) | undo | Core banking reverses the journal |
| Partial reversal (RC-004) | As above, amount below what is left; never for grain (tonnes cannot be split) | All four stages (Reversal) | adjust | Original journal reversed, replacement journalled |
| Suspected duplicate (RC-005) | Raised in the register | Investigation; any reversal is its own request | None until a reversal | None until a reversal |
| Reconciliation exception (RC-006) | Any open difference | Two people (proposer and a different confirmer); evidence when money is at stake | None | None |
| Metadata correction (RC-007) | Any | Recorded by FC or GM Finance; no money approval | Nothing sent | None |
| Interest or charge correction | Confirmed interest posting (FT-005) or charge (FT-006) | All four stages (Adjustment) | goodwillCredit | Core banking's goodwill credit rule; needs TEST check |
| Reversal after settlement | Settled facility | As the reversal | undo or adjust | Facility reopened once core banking holds the loan active |

Every money correction needs evidence attached by the requester, who can decide no stage; an administrator role gives nothing.
Everything is behind `FinancialReversalEnabled` (off).

## C. Workflows

Cancellation (§5): request with reason and evidence, eligibility (genuinely unposted), approval, the instruction stopped or the
approval voided through its own lifecycle (its reservation let go), audit. While two people decide, the orchestrator holds the
posting (`IPostingHolds`). A posting that reached core banking first puts the cancellation on hold; it is reversed instead if it posted.

Reversal (§6): request, eligibility against core banking now (A = O - R - P), approval, one durable FT-007 under the correction's
reference, send, read-back (confirmed, refused or unknown), compensation through the mirror, GL and four-way reconciliation, the
portal told through the read-back's REPAYMENT_REVERSED with the correction block. Downstream: grain held, excess cases reassessed,
a settled facility reopened, the exception moved to reconciliation pending.

Exception (§13): Open, Assigned, UnderInvestigation, AwaitingExternalConfirmation, PendingCorrectionApproval, CorrectionInProgress,
ReconciliationPending, Resolved (two people), Closed (on evidence kept with it), Reopened. Ageing against an SLA by severity
(`ExceptionSlaHours`, 24/72/168 hours).

## D. Technical design

New tables: `FinancialCorrectionRequests`, `FinancialCorrectionAudits`, `FinancialExceptionEvidence`. New columns:
`FinancialPostingInstructions.ReplacementAmount`, `ReversalSlot` (unique); the register's columns on
`ServicingReconciliationExceptions` (see the build notes in the traceability register). Services:
`FinancialCorrectionService` (the issue's FinancialCorrectionOrchestrator and FinancialReversalService),
`ReversalEligibilityService`, `CancellationEligibilityService`, `FinancialExceptionService`, `CorrectionQueries`,
`CorrectionPostingHolds`, `CorrectionEventEnricher`, and `CorrectionWorkerBackgroundService`. Staff API:
`/api/crms/corrections`, `/api/crms/financial-exceptions`.

## Open decisions (defaults built)

- X1: one register in the CRMS (default built). RH-SHF's own lists stay on the portal.
- X2: reversed grain is reallocated only by a separate two-person release (existing `ReversedGrainRelease`).
- X3: partial reversal of RH-SHF payment ledgers is the portal's.
- Partial reversal of a grain offset: refused by default (tonnes cannot be split).
