# Loan repayment wave A: checks on the TEST environment

The real-MySQL tests (`tests/CRMS.Infrastructure.Tests/RealDb`) need Docker, which cannot run on the
development laptop. They stay in the code, compile, and skip unless `CRMS_REALDB_TESTS=1` is set. The
guards they would prove are checked here instead, on TEST, after each deploy of the
`loan-repayment` work.

Every SQL statement below is **read-only** (`SELECT` / `SHOW`). Run them against the TEST database
only. The one exception, creating the booking index by hand in check A, is marked and is additive.

Covers CRMSQA#7, #9, #24 (CRMS-LR-001..020): FIX-02, FIX-03, BK-06, BK-07, INV-01, INV-03, INV-04,
SEC-06, CP-13, AC-07, AC-12, and the switch two-person rule (CRMS-LR-020 UAT-033).

## Before you start

- Two staff logins with the **DisbursementOfficer** role (or one DisbursementOfficer and one
  SystemAdmin), two logins that can approve financial controls (SystemAdmin or RiskManager, different
  people), and a corporate Loan Officer / Operations login.
- Two different browsers (or one normal and one private window) so the two people have separate
  sessions.
- Click through the menu. Do not paste page addresses: a pasted address on a signed-in page lands
  on the dashboard.
- Switches in **Administration > Financial Controls** that some checks need, all off by default and
  each turned on by one person and approved by another. These used to be `.env` settings; a
  `Servicing__...` line in `/opt/crms/.env` no longer has any effect.
  `CorporateConditionsPrecedentGate` (check F), `ClaimStageBeforeBooking` (check F, booking half),
  `ServicingReadBackEnabled` (check C, Repayments tab and Run now), `ServicingReconciliationEnabled`
  (check C, Run now),
  `ServicingPortalEventsEnabled` (check D).
  `FacilityExposureCheckAtBooking` (Farmer 360 lookup before each booking) is needed by no check
  here; leave it off unless the bank asks for the lookup. The former `.env` switches and this one
  apply to the whole environment: Financial Controls shows no programme or product fields for them,
  and a request that names a programme or product is refused.

Record the result of each check (pass / fail, date, who) in the QA issue it belongs to.

---

## A. The migrations ran, and whether the booking index exists

**SQL**

```sql
SELECT MigrationId, ProductVersion
FROM __EFMigrationsHistory
WHERE MigrationId LIKE '%LoanRepaymentWaveA%'
ORDER BY MigrationId;
```

Expected: `20261205054146_LoanRepaymentWaveA1`, `20261205063056_LoanRepaymentWaveA2`,
`20261207002504_LoanRepaymentWaveA3` and `20261207010717_LoanRepaymentWaveA4`, as far as the
deployed build carries them. One row each.

```sql
SELECT Name, COUNT(*) AS Copies FROM FinancialSwitches GROUP BY Name HAVING COUNT(*) > 1;
SELECT COUNT(*) AS Switches FROM FinancialSwitches;
```

Expected: no rows from the first (the intranet and the API seed the switches together at start-up;
a duplicate insert is refused and dropped), and 24 switches. Fewer means the start-up seeding
failed: look in the start-up log for `Servicing controls could not be seeded`. Start-up carries on
regardless, and a switch with no row reads off.

```sql
SHOW INDEX FROM RhshfDisbursements WHERE Key_name = 'IX_RhshfDisbursements_Profile_BookedCycle';
```

Expected: two rows (`RhshfCreditProfileId` seq 1, `BookedCycleNumber` seq 2), `Non_unique = 0`.

**If the index is missing**, the migration found cases that already hold two Booked rows for one
cycle and left the index out rather than fail the deploy or change the data. Find them:

```sql
SELECT d.RhshfCreditProfileId, p.Reference, d.CycleNumber, COUNT(*) AS BookedRows,
       GROUP_CONCAT(d.FineractLoanAccountNumber ORDER BY d.BookedAt) AS LoanAccounts,
       GROUP_CONCAT(d.Id ORDER BY d.BookedAt) AS DisbursementIds
FROM RhshfDisbursements d
LEFT JOIN RhshfCreditProfiles p ON p.Id = d.RhshfCreditProfileId
WHERE d.Status = 'Booked'
GROUP BY d.RhshfCreditProfileId, p.Reference, d.CycleNumber
HAVING COUNT(*) > 1;
```

The same cases appear in the startup log (`Duplicate RH-SHF bookings found; ...` with the profile
ids) and at the top of **Administration > Financial Controls** in a red box. Which record stands is
for the bank to decide against Core Banking; no deploy changes those rows. Once the query above
returns no rows, create the index by hand (additive, the only non-read statement in this document):

```sql
CREATE UNIQUE INDEX `IX_RhshfDisbursements_Profile_BookedCycle`
    ON `RhshfDisbursements` (`RhshfCreditProfileId`, `BookedCycleNumber`);
```

Then restart the intranet: the warning on Financial Controls goes away.

**Which steps ran, if a migration stopped partway.** MySQL cannot roll back table changes, so a
stopped migration leaves the steps it reached. These show what is there:

```sql
SELECT TABLE_NAME FROM information_schema.TABLES
WHERE TABLE_SCHEMA = DATABASE()
  AND TABLE_NAME IN ('CreditFacilities','FinancialSwitches','FinancialSwitchChanges','ServicingPolicyVersions',
                     'FacilityBookingAttempts','LoanBalanceProjections','LoanFinancialEvents','ServicingDebitFailures',
                     'ServicingPortalEvents','ServicingReconciliationExceptions','ServicingReconciliationRuns');

SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE()
  AND ((TABLE_NAME = 'RhshfDisbursements' AND COLUMN_NAME IN ('CoreBankingDisbursedOn','BookedCycleNumber'))
    OR (TABLE_NAME = 'OfferLetters' AND COLUMN_NAME IN ('KfsStoragePath','ScheduleStoragePath'))
    OR (TABLE_NAME = 'LoanApplications' AND COLUMN_NAME IN ('CoreBankingBookingClaimedAt','CoreBankingBookingClaimedByUserId'))
    OR (TABLE_NAME = 'RhshfCallbackAttempts' AND COLUMN_NAME = 'ServicingPortalEventId')
    OR (TABLE_NAME = 'ServicingReconciliationExceptions' AND COLUMN_NAME = 'SubjectKey'));
```

Expected after a complete deploy: all 11 tables and all 9 columns (`SubjectKey` comes with WaveA4). If some are missing and the
history row is too, the migration stopped partway: finish the missing steps from the migration file
by hand, then add its `__EFMigrationsHistory` row. Never drop a table that holds rows.

---

## B. Two officers booking one RH-SHF case together: one booking (FIX-02, BK-06, BK-07)

**Set-up.** An RH-SHF case at the Disbursement stage, with the **Book Disbursement** button showing.
Note its reference (e.g. `RHSHF-...`).

**Click-through**

1. Officer 1, browser 1: **RH-SHF** in the menu, open the case, click **Book Disbursement**. The
   modal opens. Do not confirm yet.
2. Officer 2, browser 2: open the same case the same way and click **Book Disbursement**. Do not
   confirm yet.
3. Click **Book Disbursement** in the modal footer in both browsers as close together as you can
   (one person with a hand on each mouse, or count down together).

**Expected on screen.** Both officers see success (the second is told about the booking the first
made, since Core Banking hands both the same loan), or the second sees an error saying the case is
already booked. Neither sees two loans. After a refresh, the Disbursement tab shows one Booked row
for this cycle.

**SQL**

```sql
SELECT d.CycleNumber, d.Status, d.FineractLoanId, d.FineractLoanAccountNumber, d.BookedAt
FROM RhshfDisbursements d
JOIN RhshfCreditProfiles p ON p.Id = d.RhshfCreditProfileId
WHERE p.Reference = '<the case reference>'
ORDER BY d.BookedAt;
```

Expected: exactly one `Booked` row for the current cycle (any `Failed` rows are attempts and may
repeat).

```sql
SELECT FacilityReference, Track, SourceId, Cycle, CbsLoanId, Status
FROM CreditFacilities
WHERE SourceReference = '<the case reference>';
```

Expected: one row for the cycle (the facility record, CRMS-LR-003).

Also check the RH-SHF portal callback log (Diagnostics or `RhshfCallbackAttempts`) shows one
booked notice for the case, not two.

If check A found the index missing, this race can still record twice: that is what the warning on
Financial Controls says. Run check B only after the index exists.

---

## C. Refresh from core banking and Run now together: no duplicate events (INV-03, INV-04, AC-07, AC-12)

**Set-up.** A booked facility (corporate, NAMP or RH-SHF) with at least one repayment in Core
Banking. `ServicingReadBackEnabled` and `ServicingReconciliationEnabled` on.

**Click-through**

1. Browser 1: open the case, click the **Repayments** tab. Keep the **Refresh from core banking**
   button in view.
2. Browser 2 (an approver login): **Servicing Reconciliation** in the menu. Keep **Run now** in view.
3. Click **Refresh from core banking** and **Run now** at the same moment.
4. When both finish, click **Refresh from core banking** once more on its own.

**Expected on screen.** The Repayments tab lists each Core Banking transaction once. The run shows
as Completed on Servicing Reconciliation (or one of the two reports it was already running).

**SQL**

```sql
SELECT FacilityId, CbsTransactionId, Revision, COUNT(*) AS Copies
FROM LoanFinancialEvents
GROUP BY FacilityId, CbsTransactionId, Revision
HAVING COUNT(*) > 1;
```

Expected: no rows.

```sql
SELECT FacilityId, ProjectionVersion, COUNT(*) AS Copies
FROM LoanBalanceProjections
GROUP BY FacilityId, ProjectionVersion
HAVING COUNT(*) > 1;

SELECT HistoryKey, COUNT(*) AS Copies
FROM ServicingDebitFailures
GROUP BY HistoryKey
HAVING COUNT(*) > 1;

SELECT ScheduledFor, COUNT(*) AS Runs
FROM ServicingReconciliationRuns
WHERE ScheduledFor IS NOT NULL
GROUP BY ScheduledFor
HAVING COUNT(*) > 1;

SELECT FacilityId, SubjectKey, COUNT(*) AS Copies
FROM ServicingReconciliationExceptions
WHERE ExceptionType = 'DebitWithoutLoanPosting' AND SubjectKey IS NOT NULL
GROUP BY FacilityId, SubjectKey
HAVING COUNT(*) > 1;
```

Expected: no rows from any of them. The last one: each nightly debit that never reached the loan is
one difference of its own, named by the debit, and a resolved one is not raised again.

```sql
SHOW INDEX FROM LoanFinancialEvents WHERE Key_name = 'IX_LoanFinancialEvents_FacilityId_CbsTransactionId_Revision';
```

Expected: three rows, `Non_unique = 0`.

---

## D. Portal servicing events: no duplicates

**Set-up.** `ServicingPortalEventsEnabled` on; after check C has run on an RH-SHF facility.

**SQL**

```sql
SELECT DedupKey, COUNT(*) AS Copies
FROM ServicingPortalEvents
GROUP BY DedupKey
HAVING COUNT(*) > 1;

SELECT FacilityId, Family, FamilyVersion, COUNT(*) AS Copies
FROM ServicingPortalEvents
GROUP BY FacilityId, Family, FamilyVersion
HAVING COUNT(*) > 1;
```

Expected: no rows from either.

```sql
SHOW INDEX FROM ServicingPortalEvents
WHERE Key_name IN ('IX_ServicingPortalEvents_DedupKey', 'IX_ServicingPortalEvents_FacilityId_Family_FamilyVersion');
```

Expected: both indexes, `Non_unique = 0`.

---

## E. One facility per track, source and cycle (SEC-06, INV-01, CP-13)

**SQL**

```sql
SELECT Track, SourceId, Cycle, COUNT(*) AS Copies
FROM CreditFacilities
GROUP BY Track, SourceId, Cycle
HAVING COUNT(*) > 1;

SELECT FacilityReference, COUNT(*) AS Copies
FROM CreditFacilities
GROUP BY FacilityReference
HAVING COUNT(*) > 1;

SELECT CbsLoanId, COUNT(*) AS Copies
FROM CreditFacilities
WHERE CbsLoanId IS NOT NULL
GROUP BY CbsLoanId
HAVING COUNT(*) > 1;
```

Expected: no rows from any of them.

```sql
SELECT FacilityReference, ApprovedAmount, FacilityLimit, BookedPrincipal, DrawnPrincipal
FROM CreditFacilities
ORDER BY CreatedAt DESC
LIMIT 20;
```

Expected (INV-01): the approved amount and the booked principal are separate columns; for RH-SHF
the booked principal is what Core Banking booked, not copied from the approved EOP value.

---

## F. Corporate: an unmet mandatory condition precedent refuses acceptance and booking (FIX-03)

**Set-up.** The `CorporateConditionsPrecedentGate` switch on under Financial Controls on TEST. A corporate application at
Offer Generated whose disbursement checklist has a mandatory **condition precedent** still pending
(neither satisfied nor waived).

**Click-through**

1. **Applications**, open the application, click **Record Customer Acceptance**, fill the form with
   the signed offer and KFS uploaded, click **Confirm Acceptance**.
   Expected: refused with "The following mandatory conditions precedent are unresolved: ..." naming
   the condition. The status stays Offer Generated.
2. Satisfy or waive the condition on the checklist, then repeat step 1. Expected: accepted.
3. For the booking half, take an application already at Disbursement, set one mandatory condition
   precedent back to pending if the checklist allows it (or use one accepted before the switch was
   on), click **Disburse Loan** and confirm.
   Expected: refused with "... unresolved: ... Nothing has been sent to Core Banking." and no new
   loan in Core Banking.

**SQL**

```sql
SELECT ApplicationNumber, Status, OfferAcceptedAt, CoreBankingBookingClaimedAt, CoreBankingBookingClaimedByUserId
FROM LoanApplications
WHERE ApplicationNumber = '<the application number>';
```

Expected after step 1: `OfferAcceptedAt` null. After step 3: `CoreBankingBookingClaimedAt` null
(nothing held) and no `CreditFacilities` row with `Track = 'Corporate'` for this application.

---

## G. Two people approving one switch change apply it once (CRMS-LR-020 UAT-033)

**Set-up.** Three approver logins: A (asks), B and C (approve). Pick a switch that has no effect on
TEST today, e.g. `MixedRepaymentEnabled`.

**Click-through**

1. A: **Administration > Financial Controls**, on the switch click **Request a change**, Turn on,
   give an approval reference and reason, **Send for approval**.
2. B and C, each in their own browser: open **Financial Controls**. Both see "Waiting for approval".
3. B and C click **Approve** at the same moment.

**Expected on screen.** One sees "Approved."; the other sees a message that the request was already
decided (or changed), and after the page re-reads, both see the switch On with one approver named.

**SQL**

```sql
SELECT s.Name, s.IsOn, s.Revision, s.ActivatedByName
FROM FinancialSwitches s
WHERE s.Name = 'MixedRepaymentEnabled';

SELECT c.Action, c.ActorName, c.Revision, c.OccurredAt
FROM FinancialSwitchChanges c
JOIN FinancialSwitches s ON s.Id = c.FinancialSwitchId
WHERE s.Name = 'MixedRepaymentEnabled'
ORDER BY c.OccurredAt DESC
LIMIT 5;

SELECT FinancialSwitchId, Revision, COUNT(*) AS Copies
FROM FinancialSwitchChanges
GROUP BY FinancialSwitchId, Revision
HAVING COUNT(*) > 1;
```

Expected: one `Approved` row after the `Requested` row, its revision equal to the switch's, and no
rows from the last query. Then turn the switch back off the same way (A asks, B approves).

The same applies to a servicing policy (**Servicing policy** tab): two makers proposing at the same
moment get versions that never collide:

```sql
SELECT `Key`, Version, COUNT(*) AS Copies
FROM ServicingPolicyVersions
GROUP BY `Key`, Version
HAVING COUNT(*) > 1;
```

Expected: no rows.

## H. Money approvals: one decision per stage, one request per key, one posting per approval (CRMS-LR-012 MC-018, MC-029, MC-030, DOD-11)

These stand in for `ApprovalEngineRealDbTests` (CRMSQA#16).

**Set-up.** Turn on `ApprovalEngineEnabled` in **Administration > Financial Controls** (one person asks,
another approves), limited to the RH-SHF programme if you like. Give five TEST logins one role each in
**Administration > Users**: a requester (any staff role), IC Maker, two IC Checkers (B and C), FC Maker
and FC Checker. Use a booked RH-SHF loan's facility reference.

**Click-through**

1. Requester: **My approvals > Raise a request**, action Refund, the loan, an amount, a description,
   **Save draft**; on the request page upload a file and **Submit for approval**.
2. IC Maker: **My approvals**, open it, **Recommend**.
3. IC Checkers B and C, each in their own browser, open the request, then press **Approve** (B) and
   **Reject** (C, with a reason) at the same moment.
4. Restart the intranet container (`docker compose restart crms-intranet` on the box), sign in again as
   the FC Maker and carry on: the request is still waiting at the FC maker step (MC-029).
5. FC Maker **Recommend**, FC Checker **Approve**.

**Expected on screen.** In step 3 one of B and C sees their decision recorded; the other sees "Someone
else decided this request a moment ago". The request then shows one IC checker decision.

**SQL**

```sql
-- One decision per request, version and stage (MC-018, MC-030).
SELECT ApprovalRequestId, RequestVersion, Stage, COUNT(*) AS Copies
FROM ApprovalDecisions
GROUP BY ApprovalRequestId, RequestVersion, Stage
HAVING COUNT(*) > 1;

-- One request per originating key, and one posting per approval (MC-019, MC-030).
SELECT IdempotencyKey, COUNT(*) FROM ApprovalRequests GROUP BY IdempotencyKey HAVING COUNT(*) > 1;
SELECT ExecutionClaimKey, COUNT(*) FROM ApprovalRequests
WHERE ExecutionClaimKey IS NOT NULL GROUP BY ExecutionClaimKey HAVING COUNT(*) > 1;

-- The guards themselves.
SHOW INDEX FROM ApprovalDecisions WHERE Key_name LIKE '%RequestVersion_Stage%';
SHOW INDEX FROM ApprovalRequests WHERE Non_unique = 0;

-- The request's trail in order.
SELECT e.Sequence, e.EventType, e.FromStatus, e.ToStatus, e.RequestVersion, e.ActorName, e.Detail
FROM ApprovalRequestEvents e JOIN ApprovalRequests r ON r.Id = e.ApprovalRequestId
WHERE r.Reference = 'APR-...' ORDER BY e.Sequence;
```

Expected: no rows from the three duplicate queries; the unique indexes on
`(ApprovalRequestId, RequestVersion, Stage)`, `IdempotencyKey`, `ExecutionClaimKey` and `Reference`
are present; the trail reads Created, EvidenceAdded, Submitted, then one Decided per stage and Approved.
Turn `ApprovalEngineEnabled` back off afterwards the same way.

## I. Product versions: one code, one active version and one open change per product (CRMS-LR-002 SEC-01, SEC-02, SEC-09, CP-15, AC-11)

Needs the LR-002 migration (tables `LoanProductVersions`, `ProgrammeProductMappings`,
`ProductConfigurationChanges`, `ProductTermsExceptions`). The automated version is
`ProductVersionRealDbTests`, which runs only with `CRMS_REALDB_TESTS=1` and Docker.

1. Confirm the indexes exist:

```sql
SHOW INDEX FROM LoanProducts WHERE Key_name LIKE '%Code%';
SHOW INDEX FROM LoanProductVersions;
SHOW INDEX FROM ProgrammeProductMappings;
```

Expected: `LoanProducts.Code` unique; on `LoanProductVersions` unique indexes on
(`LoanProductId`, `VersionNumber`), (`LoanProductId`, `ActiveMarker`) and (`LoanProductId`, `OpenMarker`);
on `ProgrammeProductMappings` a unique index on (`ProgrammeCode`, `LoanProductId`, `OpenMarker`).

2. With the switch **Product versions and programme mappings** on for one test product (two people, Admin >
Financial Controls, scope the product code), two administrators open Admin > Product Versions in two
browsers and press **Propose and send for approval** on the same product at the same moment. Expected: one
succeeds, the other is told a version is already waiting.

3. Two checkers (neither the maker) press **Approve** on that version at the same moment. Expected: one
succeeds, the other is told the product was changed a moment ago. Then:

```sql
SELECT LoanProductId, COUNT(*) AS Active
FROM LoanProductVersions
WHERE Status = 'Active'
GROUP BY LoanProductId
HAVING COUNT(*) > 1;

SELECT SubjectId, Action, COUNT(*) AS Copies
FROM ProductConfigurationChanges
WHERE Action = 'VersionApproved'
GROUP BY SubjectId, Action
HAVING COUNT(*) > 1;
```

Expected: no rows from either query. Turn the switch back off afterwards (A asks, B approves).

## J. Schedule versions: one active version per loan, numbers never reused (CRMS-LR-004 DB-REQ, AM-021, DOD-09)

Needs the Wave B schedule migration applied and **Schedule versions** (`ScheduleVersionsEnabled`) turned on
for RH-SHF on TEST by two people. Pick a booked RH-SHF case whose loan core banking holds.

1. Officer A opens the case's **Repayments** tab and presses **Read schedule from core banking**; at the same
   moment, an administrator presses **Run now** on Admin > Servicing Reconciliation. Both read core banking
   and may both try to record the loan's schedule.
2. Repeat after a schedule change: officer A asks for one (for example one extra instalment from the last
   instalment), officer B approves it, and press **Run now** while B's approval is running.

```sql
-- At most one active version per loan: the unique index on ActiveFacilityKey.
SELECT FacilityId, COUNT(*) AS Active
FROM ScheduleVersions
WHERE Status = 'Active'
GROUP BY FacilityId
HAVING COUNT(*) > 1;

-- Version numbers are never reused for a loan.
SELECT FacilityId, VersionNumber, COUNT(*) AS Copies
FROM ScheduleVersions
GROUP BY FacilityId, VersionNumber
HAVING COUNT(*) > 1;

-- The same lines are never recorded twice for a loan.
SELECT FacilityId, LinesFingerprint, COUNT(*) AS Copies
FROM ScheduleVersions
GROUP BY FacilityId, LinesFingerprint
HAVING COUNT(*) > 1;

-- Core banking was asked to reschedule once per approved change.
SELECT a.Reference, a.Status, a.CbsRescheduleRequestId, COUNT(s.Id) AS Steps
FROM ScheduleAmendmentRequests a
JOIN ScheduleAmendmentSteps s ON s.ScheduleAmendmentRequestId = a.Id
GROUP BY a.Id
ORDER BY a.RequestedAt DESC
LIMIT 5;
```

Expected: no rows from the first three queries; the change shows `Applied` with one core banking request id,
and the loan's versions read 1 `Superseded`, 2 `Active`. In core banking (Loans > the loan > Reschedule
requests) there is exactly one request carrying the CRMS reference in its comment.

## K. Booking requests: one open request per loan, one per key, one count per core banking transaction (CRMS-LR-003 FR-011, FR-012, BI-04, BI-05, BK-07, BK-21, BK-28, AC-06, AC-07)

Needs the Wave B booking migration (tables `FacilityBookingRequests`, `FacilityBookingRequestEvents`,
`FacilityDrawdowns`; columns `CreditFacilities.RequestedAmount` and `ApprovedEopAmount`). The automated
version is `BookingRealDbTests`, which runs only with `CRMS_REALDB_TESTS=1` and Docker.

1. Confirm the indexes exist:

```sql
SHOW INDEX FROM FacilityBookingRequests;
SHOW INDEX FROM FacilityDrawdowns;
```

Expected: on `FacilityBookingRequests` unique indexes on `OpenSlot`, `IdempotencyKey` and `Reference`; on
`FacilityDrawdowns` unique indexes on `ExternalId`, `CbsTransactionId` and (`CreditFacilityId`, `Sequence`).

2. With **Booking: request and independent approval** and the **Money approval engine** on for RH-SHF (two
people each), two Disbursement Officers press **Raise booking request** (or call `POST
/api/crms/facility-booking-requests`) on the same RH-SHF case at the same moment. Expected: one request; the
other officer is told one is already open.

3. GM Finance approves it. The maker presses **Book** on the case while, in another browser, they press
**Cancel** on the request. Expected: exactly one lands. Either the loan is booked and the request reads
`Booked`, or the request reads `Cancelled` and nothing reached core banking.

```sql
SELECT FacilityId, COUNT(*) AS OpenRequests
FROM FacilityBookingRequests
WHERE OpenSlot IS NOT NULL
GROUP BY FacilityId
HAVING COUNT(*) > 1;

SELECT CbsTransactionId, COUNT(*) AS Copies
FROM FacilityDrawdowns
WHERE CbsTransactionId IS NOT NULL
GROUP BY CbsTransactionId
HAVING COUNT(*) > 1;
```

Expected: no rows from either query. In core banking, the case's reference holds one loan. Turn the
switches back off afterwards (A asks, B approves).

## L. Postings: one instruction per source and approval, one in flight per loan, never resent (CRMS-LR-013 CBS-006, CBS-007, CBS-021, IDEM-POST, DOD-04, DOD-11)

Needs the Wave B posting migration applied, an approved cash account mapping (Admin > Posting Account Mappings,
proposed by one Financial Control person and approved by another), and **Posting to core banking**
(`PostingOrchestratorEnabled`), **Loan repayment engine** and **Cash repayment posting** turned on for RH-SHF on TEST
by two people. Use a test loan in the TEST core banking only, and small amounts. Raise two manual-matching approvals
for the same loan and complete them in My approvals.

1. Officers A and B open the Posting queue in two browsers and both raise a posting from the first approval at the
   same moment, with **Send now** ticked.
2. Raise a posting from the second approval without sending it; on its page press **Send now** in both browsers at
   once.
3. Restart the intranet container while a posting is being sent (raise one with Send now and restart straight
   away), then wait two minutes for the worker on the other host.

```sql
-- One instruction per source transaction and per approval.
SELECT SourceSystem, SourceTransactionId, TransactionType, COUNT(*) AS Copies
FROM FinancialPostingInstructions
GROUP BY SourceSystem, SourceTransactionId, TransactionType
HAVING COUNT(*) > 1;
SELECT ApprovalRequestId, COUNT(*) FROM FinancialPostingInstructions
WHERE ApprovalRequestId IS NOT NULL GROUP BY ApprovalRequestId HAVING COUNT(*) > 1;

-- Never two in flight on one loan.
SELECT FacilityId, COUNT(*) AS InFlight
FROM FinancialPostingInstructions
WHERE Status IN ('Sending', 'Sent', 'Unknown')
GROUP BY FacilityId
HAVING COUNT(*) > 1;

-- One attempt per send, and what each came to.
SELECT i.Reference, i.Status, i.AttemptCount, a.AttemptNumber, a.Outcome, a.ResponseStatus, a.ExternalReference
FROM FinancialPostingInstructions i
LEFT JOIN FinancialPostingAttempts a ON a.InstructionId = i.Id
ORDER BY i.CreatedAt DESC
LIMIT 10;
```

Expected: no rows from the first three queries. Each posting shows one attempt (the restarted one may show none and an
audit step "Recovered"), and ends `Confirmed` with a core banking reference. In core banking (Loans > the loan >
Transactions) each posting appears once, with its `CRMS-PI-...` external id. Then:

```sql
-- The GL check of each posting.
SELECT i.Reference, i.GlStatus, i.ReconciliationStatus, g.GlJournalReference, g.Status, g.ActualDebit, g.ActualCredit
FROM FinancialPostingInstructions i
LEFT JOIN GlPostingReconciliations g ON g.InstructionId = i.Id
ORDER BY i.CreatedAt DESC
LIMIT 10;
```

Expected: `Matched` with debits equal to credits equal to the amount, and the posting `Reconciled`. A posting still
`Pending` on GL after 30 minutes means TEST's core banking has no accounting rule for the product: raise it with
Finance, do not post again.
