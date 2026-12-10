# Loan repayment waves A to E: checks on the TEST environment

The real-MySQL tests (`tests/CRMS.Infrastructure.Tests/RealDb`) need Docker, which cannot run on the
development laptop. They stay in the code, compile, and skip unless `CRMS_REALDB_TESTS=1` is set. The
guards they would prove are checked here instead, on TEST, after each deploy of the
`loan-repayment` work. Checks M to S (Wave B) also cover what only a real browser, real MySQL and the
core banking sandbox can show: the new switches, every two-person approval, postings read back from
core banking, a reschedule, a drawdown, a booking and the portal updates.

Every SQL statement below is **read-only** (`SELECT` / `SHOW`). Run them against the TEST database
only. The one exception, creating the booking index by hand in check A, is marked and is additive.
Clicks that change core banking (checks O, P, Q, R) are made only on TEST loans in the TEST core banking,
with small amounts, never on a production copy.

Covers CRMSQA#7, #9, #24 (CRMS-LR-001..020): FIX-02, FIX-03, BK-06, BK-07, INV-01, INV-03, INV-04,
SEC-06, CP-13, AC-07, AC-12, and the switch two-person rule (CRMS-LR-020 UAT-033); Wave B: CRMSQA#6,
#7, #8, #10, #16, #17 (LR-002, LR-003, LR-004, LR-006, LR-012, LR-013) in checks H to S; Wave C: CRMSQA#11 to #15 (LR-007 to LR-011) in checks MX, T to X, GMP, GRAINPOST, CASH, EWR, and Y to AA. All of Wave C
is merged on `loan-repayment` (migrations up to `LoanRepaymentWaveC3`; LR-009 needed none), so every step below can
be run on TEST. Wave D: CRMSQA#18 to #21 (LR-014 to LR-017) in checks REV, HIST and FAC (written by the builders) and AB
to AG (added at the Wave D register update): the migration `LoanRepaymentWaveD1`, switches, settings and roles (AB), a
reversal approved by four people and read back (AC), the double-reversal race (AD), a historical loan certified with no
one approving their own work (AE), statement and export downloads and masking (AF), and the portfolio pages against core
banking (AG). Clicks that change core banking in AC, AD and AG are made only on TEST loans.
Wave E: CRMSQA#22 to #24 (LR-018 to LR-020) in checks INT18, CPF, NAP, AH and AI (written by the builders) and AJ to AP
(added at the Wave E register update): the migration `LoanRepaymentWaveE1`, the switches, settings and approval rules (AJ),
CRMSQA #1 to #4 with the repayment contract off and on (AK), a CPF cooperative and a member booked by two people (AL), a
NAPEIFP ESP facility with its assets and the REA subsidy kept apart (AM), virtual-account attribution (AN), gates G1 to G8
and the G8 guard refusing a production switch (AO), and shadow mode posting nothing (AP). Run AJ first after the deploy.
Clicks that change core banking in AL, AM, AN and AP are made only on TEST loans; none of them authorises real money, and
AO's production guard is tried on a developer machine against a copy of the TEST database, never on production.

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
WHERE MigrationId LIKE '%LoanRepaymentWave%'
ORDER BY MigrationId;
```

Expected: `20261205054146_LoanRepaymentWaveA1`, `20261205063056_LoanRepaymentWaveA2`,
`20261207002504_LoanRepaymentWaveA3`, `20261207010717_LoanRepaymentWaveA4`,
`20261207061452_LoanRepaymentWaveB1`, `20261207074118_LoanRepaymentWaveB2`,
`20261207134547_LoanRepaymentWaveC2` and `20261207161355_LoanRepaymentWaveC3` (there is no C1), as far as the
deployed build carries them. One row each. In the start-up log of the deploy, an "Applying migration"
line for each new one; the exit code alone proves nothing.

```sql
SELECT Name, COUNT(*) AS Copies FROM FinancialSwitches GROUP BY Name HAVING COUNT(*) > 1;
SELECT COUNT(*) AS Switches FROM FinancialSwitches;
```

Expected: no rows from the first (the intranet and the API seed the switches together at start-up;
a duplicate insert is refused and dropped), and 24 switches with the Wave A build or 43 with the
Wave B build (check M lists them), or 49 with the Wave C build (check T). Fewer means the start-up seeding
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

---

# Wave B checks (M to S)

**Logins for M to S.** Give TEST logins one role each in **Administration > Users**, and keep a SystemAdmin
login that holds none of the others:

| Login | Role | Used in |
|---|---|---|
| Admin A, Admin B | SystemAdmin (one may be RiskManager instead) | switches, matrix, acting assignments, product versions (M, N) |
| Officer | DisbursementOfficer | booking, drawdown (N, Q, R) |
| GM | GMFinance | booking and drawdown checker, schedule checker (N, P, Q, R) |
| Credit | CreditOfficer | schedule maker (P) |
| Risk | RiskManager | schedule checker, differences and rebuilds (N, P) |
| ICM, ICC | InternalControlMaker, InternalControlChecker | money approvals (N, O) |
| FCM, FCC | FinancialControlMaker, FinancialControlChecker | money approvals, mappings, postings (N, O) |

Turn each switch on for the RH-SHF programme only, where Financial Controls offers a scope. Every switch is
turned on by one person (**Request a change**, **Send for approval**) and approved by another (**Approve**).
Turn them all back off the same way at the end and record it in the QA issue.

## M. Wave B switches: registered, off, two-person (CRMS-LR-020 SW-*, LR-002 AC-13, LR-003 FR-019, AC-17)

**Click-through.** Admin A opens **Administration > Financial Controls**, tab **Switches**. Under the headings
Money approvals, Product configuration, Schedules, Portal contract and webhook security, Loan booking and Core
banking posting, every switch reads Off. The environment-wide ones (Previews marked Indicative / Not booked, the
four portal and webhook security switches, RH-SHF: approved amount may be below the EOP total, Booking
reconciliation dashboard, Booking: readiness checked before booking) offer no programme or product field. A programme
scope is stored as RHSHF, NAMP or CORPORATE whatever is typed (asking for "RH-SHF-DRY-2026" stores RHSHF). With
`FacilityBookingMakerChecker` scoped to RHSHF, **Book Disbursement** on an RH-SHF case whose booking request is not
yet approved is refused both before and after the request has recorded the facility.

**SQL**

```sql
SELECT Name, IsOn, Environment, ProgrammeScope, ProductScope, PendingIsOn
FROM FinancialSwitches
WHERE Name IN ('ApprovalEngineEnabled','ProductVersioningEnabled','ScheduleVersionsEnabled','IndicativePreviewMarking',
  'ServicingPortalBalanceTotals','ServicingPortalLifecycleUpdates','ServicingPortalRefreshRequests',
  'PortalInboundRequestSigning','PortalInboundLimits','WebhookSigningKeyRotation','WebhookV1SignatureRetired',
  'FacilityBookingMakerChecker','FacilityBookingReadinessGate','FacilityPartialDrawdowns',
  'FacilityBookingReconciliation','FacilityBookingEvents','RhshfOfferBelowEop',
  'PostingOrchestratorEnabled','GlReconciliationEnabled')
ORDER BY Name;

SELECT Version, Status, EffectiveFrom, MakerName, CheckerName,
       RulesJson LIKE '%FacilityBooking%' AS HasBooking,
       RulesJson LIKE '%FacilityDrawdown%' AS HasDrawdown,
       RulesJson LIKE '%HistoricalFacilityLink%' AS HasLink
FROM ApprovalMatrixVersions ORDER BY Version;
```

Expected: 19 rows, every `IsOn = 0` and `PendingIsOn` NULL on first deploy. Exactly one matrix version `Active`,
with all three `Has...` columns 1. If an earlier build seeded version 1 without them, version 1 stays the only
version, unchanged (the system never writes a matrix version once one exists), and on **Admin > Approval Matrix** the
three booking actions show in the version in force marked "Default, not yet in an approved version"; a booking request
is still routed (FC checker, GM Finance). In Financial Controls, tab **Servicing policy**:
the approval escalation threshold and the four IC/FC approval limits read as not set.

## N. Two-person approvals: the maker never decides, an administrator has no way round it (LR-002 CP-03, LR-003 BK-05, FR-006, FR-008, LR-004 GOV, LR-005 SL-T17, AC-10, LR-006 INT-020, DOD-08, LR-012 SOD-001, SOD-007, MC-020, LR-013 CBS-023)

For each flow: the maker raises it, then **the same login tries to decide it** (expected: refused, or no decide
button), then **an administrator who does not hold the checker role tries to decide it** (expected: refused, for
example "A system administrator cannot act as ..." or "You do not hold ..."), then the named checker decides it.
Flows 1 to 3 use the control roles, where SystemAdmin is a valid second person but never on their own request.

| Flow | Switch(es) on | Maker does | Checker |
|---|---|---|---|
| 1. Approval matrix version | none | Admin A: Admin > Approval Matrix, **Propose a new version** (the current rules, effective tomorrow), **Send for approval** | Admin B: **Approve** |
| 2. Acting assignment | `ApprovalEngineEnabled` | Admin A: Admin > Acting Assignments, FCC stands in for ICC for one day | Admin B |
| 3. Product version | `ProductVersioningEnabled` (scope: one TEST product code) | Admin A: Admin > Product Versions, **Propose and send for approval** | Admin B |
| 4. Posting account mapping | none | FCM: Admin > Posting Account Mappings, **Propose** (Cash repayment, RHSHF; payment type and GL ids from BOA Finance) | FCC: **Approve** |
| 5. Money request | `ApprovalEngineEnabled` | Officer: My approvals, Raise a request (Adjustment, ₦1,000), **Save draft**, upload a file, **Submit for approval** | ICM Recommend, ICC Approve, FCM Recommend, FCC Approve. ICM then tries the ICC step: refused |
| 6. Booking request | `ApprovalEngineEnabled`, `FacilityBookingMakerChecker`, `FacilityBookingReconciliation` | Officer: Admin > Booking Reconciliation, **Raise booking request** on an RH-SHF case at Disbursement | GM: My approvals, approve the booking |
| 7. Schedule change | `ScheduleVersionsEnabled` | Credit: case > Repayments, schedule panel, **Ask for a change**, **Ask for approval** | Risk: **Approve** (check P carries it through) |
| 8. Close a reconciliation difference | `ServicingReadBackEnabled`, `ServicingReconciliationEnabled` | Risk: Admin > Servicing Reconciliation, an open difference, Resolve | GM: Confirm |
| 9. Balance rebuild | as 8 | Risk: Admin > Servicing Reconciliation, Rebuild a balance | GM: approve the rebuild |

**SQL** (each must return no rows)

```sql
-- A maker never decided their own item.
SELECT 'matrix' AS Flow, CAST(Version AS CHAR) AS Item FROM ApprovalMatrixVersions WHERE CheckerUserId = MakerUserId
UNION ALL SELECT 'delegation', Id FROM ApprovalDelegations WHERE ApprovedByUserId = RequestedByUserId
UNION ALL SELECT 'product', Id FROM LoanProductVersions WHERE CheckerUserId = MakerUserId
UNION ALL SELECT 'mapping', Id FROM PostingAccountMappings WHERE DecidedByUserId = RequestedByUserId
UNION ALL SELECT 'booking', Id FROM FacilityBookingRequests WHERE CheckerUserId = RequestedByUserId
UNION ALL SELECT 'drawdown', Id FROM FacilityDrawdowns WHERE DecidedByUserId = RequestedByUserId
UNION ALL SELECT 'schedule', Id FROM ScheduleAmendmentRequests WHERE DecidedByUserId = RequestedByUserId
UNION ALL SELECT 'difference', Id FROM ServicingReconciliationExceptions WHERE ResolvedByUserId = ResolutionRequestedByUserId
UNION ALL SELECT 'rebuild', Id FROM ServicingProjectionRebuilds WHERE DecidedByUserId = RequestedByUserId;

-- No one decided two stages of one version of a money request, and the requester decided none.
SELECT ApprovalRequestId, RequestVersion, DeciderUserId, COUNT(*) AS Stages
FROM ApprovalDecisions
GROUP BY ApprovalRequestId, RequestVersion, DeciderUserId
HAVING COUNT(*) > 1;
SELECT r.Reference FROM ApprovalRequests r JOIN ApprovalDecisions d ON d.ApprovalRequestId = r.Id
WHERE d.DeciderUserId = r.RequestedByUserId;
```

Expected: no rows, and on screen each refusal above. Record which login was refused where.

## O. A posting against the core banking sandbox, confirmed by reading it back (LR-013 FT-002, CBS-001, CBS-002, CBS-018, PT-PENDING, REC4; LR-012 STG-7, MC-009; LR-001 INV-08)

Needs flow 4 of check N approved (a Cash repayment mapping for RHSHF with BOA Finance's TEST payment type and GL
ids), and on for RH-SHF: `ApprovalEngineEnabled`, `LoanRepaymentEngineEnabled`, `CashRepaymentPostingEnabled`,
`PostingOrchestratorEnabled`, `ServicingReadBackEnabled`; for the GL step also `ServicingReconciliationEnabled` and
`GlReconciliationEnabled`; for the portal step `ServicingPortalEventsEnabled`. Use a booked RH-SHF TEST loan with
something owing.

1. Officer: My approvals, Raise a request, action manual collection match, the loan, ₦1,000, a description; carry it
   through ICM, ICC, FCM and FCC as in check N flow 5.
2. FCM: **Posting queue**, **Raise**, choose the approval, tick Send now. The posting page shows Sending, then
   Confirmed with a core banking reference, then Reconciled once the GL journal is read.
3. In core banking (Loans > the loan > Transactions): one repayment of ₦1,000 whose external id is the posting's
   `CRMS-PI-...` reference.
4. On the posting page press **Read back from core banking** twice. Nothing new is posted; the status stays.
5. Try to raise a second posting from the same approval. Expected: refused, the approval is already used.
6. Next morning, after the nightly run: Admin > Servicing Reconciliation shows the run and no GL difference for the loan.

**SQL**

```sql
SELECT i.Reference, i.Status, i.ReconciliationStatus, i.GlStatus, i.ExternalTransactionReference, i.AttemptCount,
       c.CbsReference, c.ConfirmedAmount, c.Source
FROM FinancialPostingInstructions i
LEFT JOIN FinancialPostingConfirmations c ON c.InstructionId = i.Id
ORDER BY i.CreatedAt DESC LIMIT 3;

-- The CRMS mirror holds the same transaction, under the posting's reference, once.
SELECT CbsTransactionId, ExternalId, EventType, Amount, PrincipalPortion, InterestPortion, Revision
FROM LoanFinancialEvents WHERE ExternalId LIKE 'CRMS-PI-%' ORDER BY FirstSeenAt DESC LIMIT 3;

-- The GL journal checked.
SELECT CbsTransactionId, Kind, Status, ExpectedAmount, ActualDebit, ActualCredit, GlJournalReference
FROM GlPostingReconciliations ORDER BY CreatedAt DESC LIMIT 5;

-- The portal told, confirmed only once Reconciled.
SELECT EventType, Family, FamilyVersion, OccurredAt FROM ServicingPortalEvents
WHERE Family = 'Posting' ORDER BY OccurredAt DESC LIMIT 5;
```

Expected: `Confirmed` then `Reconciled`, one attempt, a confirmation from the read-back; one mirror row with
`Revision = 0`; GL `Matched` with debit = credit = 1000; posting updates in order. A posting left `Unknown` is
**not** resent: press **Read back from core banking**, and if core banking has no such transaction, two people
resolve it as never posted.

## P. A reschedule carried out by core banking after two people approve it (LR-004 GOV, AM-023, AM-024, DB-REQ; LR-016 FAC-R008, OB-1, DOD-04)

Needs `ScheduleVersionsEnabled` on for RH-SHF and a reschedule reason code in TEST core banking matching
`Servicing:RescheduleReasonCodeId` (default 1). Use a booked RH-SHF TEST loan.

1. Credit: case > **Repayments**, schedule panel, **Read schedule from core banking**. Version 1, Active, with
   opening and closing principal per line (**Lines**).
2. Credit: **Ask for a change**, kind Reschedule (for example one extra instalment from the last due date),
   a reason, **Ask for approval**. The active schedule is unchanged.
3. Credit tries **Approve** on their own request: refused. An administrator without a checker role tries: refused.
4. Risk: **Approve**. The request goes Approved, CreatedInCoreBanking, Applied. If it stops at
   CreatedInCoreBanking or OutcomeUnknown, press **Finish in core banking**; it never creates a second request.
5. In core banking: Loans > the loan > Reschedule requests shows exactly one request, approved, whose comment
   carries the CRMS reference. The loan's schedule shows the change.
6. Optional: change the loan's schedule directly in core banking, then **Read schedule from core banking**.
   Expected: a Held version, the active one unchanged, and **Ask to adopt held version N** for two people.

```sql
SELECT Reference, Kind, Status, RequestedByName, DecidedByName, CbsRescheduleRequestId, LastError
FROM ScheduleAmendmentRequests ORDER BY RequestedAt DESC LIMIT 3;

SELECT s.Sequence, s.Action, s.ActorName, s.OccurredAt, s.Note
FROM ScheduleAmendmentSteps s JOIN ScheduleAmendmentRequests a ON a.Id = s.ScheduleAmendmentRequestId
WHERE a.Reference = '...' ORDER BY s.Sequence;

SELECT FacilityReference, VersionNumber, Status, Source, InstalmentCount, TotalPrincipal, MaturityDate
FROM ScheduleVersions WHERE FacilityReference = '...-C1' ORDER BY VersionNumber;
```

Expected: the change `Applied` with one core banking request id; versions 1 `Superseded`, 2 `Active` (a held one
`Held`); `TotalPrincipal` the same on both, since a reschedule moves dates, not principal. With
`ServicingPortalLifecycleUpdates` and `ServicingPortalEventsEnabled` also on, `ServicingPortalEvents` holds one
`ScheduleSuperseded` and one `ScheduleActivated` for the loan.

## Q. A drawdown on a progressive RH-SHF facility (LR-003 FR-004, BK-13, BK-15, BI-02, BI-03, BI-05, BI-06, BD-04; LR-001 FC5; LR-005 SL-SCN-B)

Needs BOA's core banking team to have set the TEST RH-SHF loan product to allow several disbursements (tranches),
and on for RH-SHF: `ApprovalEngineEnabled`, `FacilityBookingMakerChecker`, `FacilityPartialDrawdowns`,
`FacilityBookingReconciliation`. Drawdowns have no button on the case page; use the API reference at `/scalar/v1`
on the TEST API, signed in with `POST api/v1/Auth/login` as Officer (and as GM for the decision). The API takes the
track and basis as numbers: RH-SHF is `2`, Progressive is `1`.

1. Officer: `POST api/crms/facility-booking-requests` with `{"track": 2, "sourceId": "<case id>", "drawdownBasis": 1,
   "note": "TEST progressive"}`. GM approves it on My approvals.
2. Officer: on the case, **Book Disbursement**. Core banking approves the loan for the limit and disburses nothing;
   the facility's drawn principal is 0.
3. Officer: `POST api/crms/facilities/{facilityId}/drawdowns` with `{"amount": 1000, "utilisationReference": "TEST-1"}`.
   Officer then tries `POST .../drawdowns/{drawdownId}/decision` with `{"approve": true}`: refused, own drawdown.
4. GM: approves it (My approvals, or the decision call). Officer: `POST .../drawdowns/{drawdownId}/send`.
5. Officer: `POST .../drawdowns/{drawdownId}/send` again. Expected: nothing new is sent. If an answer was lost,
   `POST .../drawdowns/{drawdownId}/resolve` reads it back. A drawdown core banking answered with a server or gateway
   error, or with "externalId must be unique", shows `PendingReconciliation`, never `Failed`. A read-back that does not
   find it leaves it pending; only `POST .../drawdowns/{drawdownId}/conclude-not-disbursed` by an FC checker or GM, naming
   a "Resolving an unknown posting" request two other people approved with the drawdown's id as its subject, and only
   after `Posting:UnknownSettleMinutes`, marks it `Failed`. Signed in as a Loan Officer, `resolve` is refused (403).
6. Repeat 3 and 4 for a second ₦1,000. Then ask for one above the undrawn limit: refused.
7. Core banking's own maker-checker (BI-06 follow-up, CRMSQA#7). Needs BOA's core banking team to switch on maker-checker
   for loan disbursement on TEST for a while, and the CRMS's core banking user to hold READ_AUDIT. Send a third ₦1,000
   drawdown: it shows `AwaitingCoreBankingApproval`, and Admin > Booking Reconciliation lists it with a Waiting time.
   In core banking, reject the held command (Checker Inbox). On the CRMS, `POST .../drawdowns/{drawdownId}/resolve`
   (or wait for the nightly servicing reconciliation): it is `Failed`, its ₦1,000 is undrawn again, and the audit log has
   a row for it. Repeat with a fourth drawdown, deleting the held command instead: also `Failed`. Repeat with a fifth,
   approving it in core banking: the read-back counts it `Confirmed`. If `resolve` says the approval queue could not be
   read, the user lacks READ_AUDIT and nothing was concluded; fix the permission and read it back again.

```sql
SELECT FacilityReference, Status, ApprovedAmount, FacilityLimit, BookedPrincipal, DrawnPrincipal
FROM CreditFacilities WHERE FacilityReference = '...-C1';

SELECT d.Sequence, d.Status, d.Amount, d.DisbursedAmount, d.ExternalId, d.CbsTransactionId, d.RequestedByName, d.DecidedByName
FROM FacilityDrawdowns d JOIN CreditFacilities f ON f.Id = d.CreditFacilityId
WHERE f.FacilityReference = '...-C1' ORDER BY d.Sequence;
```

Expected: two drawdowns `Confirmed`, each with its own external id and core banking transaction id;
`DrawnPrincipal` 2000; `FacilityLimit` and `ApprovedAmount` unchanged; core banking shows two tranches on the loan.
The undrawn amount is never shown as owed.

## R. Booking with maker-checker, an unclear outcome, and a historical link (LR-003 FR-006, FR-007, FR-016, FR-017, BK-04, BK-10, BK-11, BK-16, BI-06, BI-08, BI-11, AC-08; LR-006 INV-02)

Needs on for RH-SHF: `ApprovalEngineEnabled`, `FacilityBookingMakerChecker`, `FacilityBookingReadinessGate`,
`FacilityBookingReconciliation`; for step 5 also `HistoricalFacilityOnboardingEnabled`.

1. With no approved request, Officer presses **Book Disbursement** on an RH-SHF case at Disbursement. Expected:
   refused with the reason; nothing reaches core banking.
2. Officer: Admin > Booking Reconciliation, **Raise booking request**; GM approves it; Officer presses
   **Book Disbursement**. Core banking holds one loan whose external id is `{reference}-C{cycle}`.
3. Admin > Booking Reconciliation: the case has moved from awaiting approval to booked.
4. Unclear outcome: if a booking on TEST stops at an unconfirmed outcome (a core banking timeout), press
   **Read back** on its row. Expected: the loan is found by its reference and the request reads Booked; no second
   loan is created. **Book Disbursement** again continues the same request; it never needs a second approval.
5. Historical link: for a loan booked in core banking without the CRMS, list it with
   `GET api/crms/credit-offers/2/{sourceId}/core-banking-loans`, ask with `POST api/crms/facility-links`, and have a
   second person decide it. **Book Disbursement** on that case is then refused: it is never booked again.

```sql
SELECT Reference, Status, RequestedByName, CheckerName, InstructionReference, CbsLoanId, LastOutcomeText
FROM FacilityBookingRequests ORDER BY RequestedAt DESC LIMIT 5;

SELECT e.Sequence, e.FromStatus, e.ToStatus, e.ActorName, e.OccurredAt
FROM FacilityBookingRequestEvents e JOIN FacilityBookingRequests r ON r.Id = e.FacilityBookingRequestId
WHERE r.Reference = '...' ORDER BY e.Sequence;

-- One facility per case and cycle, one per core banking loan.
SELECT Track, SourceId, Cycle, COUNT(*) FROM CreditFacilities GROUP BY Track, SourceId, Cycle HAVING COUNT(*) > 1;
SELECT CbsLoanId, COUNT(*) FROM CreditFacilities WHERE CbsLoanId IS NOT NULL GROUP BY CbsLoanId HAVING COUNT(*) > 1;
```

Expected: the trail AwaitingApproval, Approved, Submitted, Booked; no rows from the duplicate queries; in core
banking one loan per case reference and cycle.

## S. Portal updates of the Wave B families (LR-006 L6-ORDER, L6-SCHED, INT-001, INT-008, INT-010, INT-011; LR-003 EVT-BK; LR-013 PT-PENDING; LR-016 OB-1)

Agree a time with the portal team first. Needs `ServicingPortalEventsEnabled` and, per family,
`ServicingPortalLifecycleUpdates` (FACILITY_AMENDED/CLOSED, SCHEDULE_ISSUED/AMENDED), `ScheduleVersionsEnabled`
(SCHEDULE_ACTIVATED/SUPERSEDED in place of ISSUED/AMENDED), `FacilityBookingEvents` (FACILITY_BOOKING_*,
FACILITY_DRAWDOWN_CONFIRMED, FACILITY_RECONCILED) and `ServicingPortalBalanceTotals` (the totals block). Run it after
R, P and O on the same RH-SHF TEST case so each family has something to send.

```sql
-- Per facility and family, versions from 1 with no gaps and no duplicates.
SELECT FacilityId, Family, COUNT(*) AS Events, MIN(FamilyVersion) AS First, MAX(FamilyVersion) AS Last
FROM ServicingPortalEvents GROUP BY FacilityId, Family
HAVING MIN(FamilyVersion) <> 1 OR MAX(FamilyVersion) <> COUNT(*);

-- Each update sent once, under one event id, and how delivery went.
SELECT EventType, EventId, AttemptNumber, ResponseStatusCode, Succeeded, SentAt, NextRetryAt
FROM RhshfCallbackAttempts WHERE ServicingPortalEventId IS NOT NULL
ORDER BY CreatedAt DESC LIMIT 20;

-- One schedule stream per loan: never both pairs for one facility.
SELECT FacilityId FROM ServicingPortalEvents WHERE Family = 'Schedule'
GROUP BY FacilityId
HAVING SUM(EventType IN ('ScheduleIssued','ScheduleAmended')) > 0
   AND SUM(EventType IN ('ScheduleActivated','ScheduleSuperseded')) > 0;
```

Expected: no rows from the first and third queries; every attempt ends `Succeeded = 1` with a 2xx code, and Admin >
Servicing Reconciliation shows no updates waiting. The portal team confirms each update was accepted and
de-duplicated on `eventId`, and that nothing about the facility arrived before `FACILITY_BOOKED`. If the portal is to
see only one schedule pair, turn `ScheduleVersionsEnabled` on together with `ServicingPortalLifecycleUpdates`.

## MX. Mixed repayment: one reservation per source, never more than owed, settled only when all is reconciled (LR-011 MIX-R004, MIX-R006, MIX-011, MIX-012, MIX-013, MIX-026, MIX-027, MIX-029, MX-CONC, MX-SETTLE, MX-OVERPAID, DOD-12)

Needs the LR-011 tables (RepaymentReservations, FacilityReservationLedgers, ExcessValueCases, MixedRepaymentAudits)
migrated, the LR-013 setup of check L, approved account mappings for FT-004 and FT-009, and **Mixed cash and grain
repayment** (`MixedRepaymentEnabled`) plus **Cash repayment posting** and **Grain repayment posting** turned on for
RH-SHF on TEST by two people. Use one RH-SHF test loan in the TEST core banking only, and small amounts. Note what core
banking says the loan owes (L) before you start.

1. On two hosts at the same moment, reserve a cash credit for 70% of L
   (`POST /api/crms/facilities/{id}/mixed-repayment/reservations`, as an IC maker) and a grain offset for 60% of L
   (a GMP DEBT_OFFSET through `POST /v1/grain-allocations`, with the portal key, as in check GMP) on the same loan.
   Then send the same grain `allocationId` from both hosts at once. Grain has one route in: the same offset sent to
   `POST /v1/credit-profiles/{reference}/mixed-repayment/reservations` under a fresh `allocationId` is REFUSED, naming
   `v1/grain-allocations`, and reserves nothing.
2. Post both reservations, restarting the intranet container while one is being sent; wait for the posting and
   coordination workers on the other host. The cash one through
   `POST /api/crms/facilities/{id}/mixed-repayment/reservations/{rid}/post` from its completed approval; the grain one
   only through its allocation (approved by FC maker and FC checker, posted by the grain worker, as in check GRAINPOST).
   The same `/post` with the grain reservation and its approval is refused, naming the GMP allocation.
3. On a second test loan: post a grain offset (through its allocation), then pay the rest plus a little more at a branch in core banking.
   Run the loan's reconciliation, propose the refund, approve it through all four stages and carry it out. Run the
   reconciliation again.

```sql
-- Never more reserved than owed, and the running total agrees with the rows (MIX-R004, MIX-013).
SELECT l.FacilityId, l.ActiveTotal, l.CapAmount,
       (SELECT COALESCE(SUM(r.Amount), 0) FROM RepaymentReservations r
        WHERE r.FacilityId = l.FacilityId AND r.Status = 'Active') AS ActiveRows
FROM FacilityReservationLedgers l
WHERE l.ActiveTotal > l.CapAmount
   OR l.ActiveTotal <> (SELECT COALESCE(SUM(r.Amount), 0) FROM RepaymentReservations r
                        WHERE r.FacilityId = l.FacilityId AND r.Status = 'Active');

-- One reservation per source and channel, one per posting (MIX-R006, MIX-011, MIX-012).
SELECT Channel, SourceKey, COUNT(*) FROM RepaymentReservations GROUP BY Channel, SourceKey HAVING COUNT(*) > 1;
SELECT PostingInstructionId, COUNT(*) FROM RepaymentReservations
WHERE PostingInstructionId IS NOT NULL GROUP BY PostingInstructionId HAVING COUNT(*) > 1;

-- The database itself refuses a total above the cap (MX-CONC): the check constraints exist.
SELECT CONSTRAINT_NAME, CHECK_CLAUSE FROM information_schema.CHECK_CONSTRAINTS
WHERE CONSTRAINT_SCHEMA = DATABASE()
  AND CONSTRAINT_NAME IN ('CK_FacilityReservationLedgers_WithinCap','CK_FacilityReservationLedgers_NonNegative',
                          'CK_RepaymentReservations_Amount','CK_ExcessValueCases_Amount');

-- Reserved sources still open, and the overpaid loan's case and status (MX-SETTLE, MX-OVERPAID).
SELECT Channel, SourceKey, Amount, RequestedAmount, Status, Sequence, PriorityRule, PriorityRuleVersion, PostingInstructionId
FROM RepaymentReservations WHERE FacilityId = '<the test loan>' ORDER BY Sequence;
SELECT Reference, ExcessType, Amount, Status, Treatment, PostingInstructionId FROM ExcessValueCases
WHERE FacilityId = '<the second loan>';
SELECT Status FROM CreditFacilities WHERE Id = '<the second loan>';
```

Expected: no rows from the first three SELECTs and four constraints from the fourth; on the first loan the two reservations
add up to L at most (the later one cut, with an excess case naming it), each posted once, and core banking holds
one transaction for each. On the second loan the facility is `Overpaid` with an open Overpayment case until the
refund, then the case is `Resolved`, core banking shows one credit balance refund for the overpaid amount, the loan
is closed, the facility `Settled`, and the portal received FACILITY_SETTLED once.

---

# Wave C checks (T to X, GMP, GRAINPOST, CASH, EWR, Y to AA)

All of Wave C is on `loan-repayment`: LR-011 mixed repayment (migration LoanRepaymentWaveC2), LR-007 GMP batches,
LR-008 e-WR and valuation and LR-010 cash and the collection-account route (LoanRepaymentWaveC3), and LR-009 grain
posting (no migration), on top of the Wave A read-back and reconciliation, the LR-012 approval engine and the LR-013
posting orchestrator. Every channel reserves through the one per-loan ledger (`RepaymentReservations`), every money
step is approved on My approvals, and every posting goes through the posting queue. Checks T to X were written before
the last four builds were merged; where one of them says "waiting", the step it waited for is now in check GMP,
GRAINPOST, CASH, EWR or Y to AA, which it names.

Logins as for M to S, plus the portal's TEST API key for the RH-SHF portal endpoints. Use one RH-SHF test loan in the
TEST core banking only, with small amounts, and note what core banking says it owes (L) before each check. Turn every
switch below on for RH-SHF only, one person asking and another approving, and back off the same way at the end.

## T. Wave C switches and settings: registered, off, two-person (CRMS-LR-020 SW-*, LR-011, LR-009, LR-010)

**Click-through.** Admin A opens **Administration > Financial Controls**, tab **Switches**. Under Repayment module,
**Mixed cash and grain repayment**, **Cash repayment posting**, **Grain repayment posting** and **Loan repayment engine**
read Off. Admin A asks to turn **Mixed cash and grain repayment** on for RH-SHF; Admin A then tries to approve it
(expected: refused, or no button); Admin B approves it. Tab **Servicing policy**: the cap basis reads the live
outstanding from core banking, back-dating off, reservation priority first to reserve, excess grain cut and held, the
RH-SHF debit window on with its hours, reversed grain not reallocated without its own approval, the collection-account
route off, payment notices non-binding, and the reservation stale hours (72). **Admin > Approval Matrix**: the version
in force (or its seeded default) routes Grain offset to FC maker then FC checker, Manual collection match to IC maker
then IC checker, and Suspense allocation, Refund, Reversal, Adjustment and Settlement correction through all four stages.
Reservation release routes to FC maker then FC checker.

The other six Wave C switches read Off too: **Warehouse receipts: verification**, **Commodity prices and valuation**
and **Warehouse receipts as loan security** (group Warehouse receipts and commodity valuation, #12), and **Cash:
collection-account route**, **Cash: payment notices from the portal** and **Cash: where to pay, on the portal** (group
Cash repayments, #14). Servicing policy also lists the grain allocation pending alert (72 hours), receipt verification
freshness (24 hours), commodity price age limit (7 days), grain offset valuation tolerance (NGN 0) and collection
excess treatment (hold in suspense).

```sql
SELECT Name, IsOn, Environment, ProgrammeScope, ProductScope, PendingIsOn
FROM FinancialSwitches
WHERE Name IN ('MixedRepaymentEnabled','CashRepaymentPostingEnabled','GrainRepaymentPostingEnabled',
  'LoanRepaymentEngineEnabled','PostingOrchestratorEnabled','ApprovalEngineEnabled',
  'CommodityReceiptVerificationEnabled','CommodityValuationEnabled','WarehouseReceiptPledgesEnabled',
  'CashCollectionAccountRoute','CashPaymentNotices','CashHowToPayOnPortal')
ORDER BY Name;

-- The settings Wave C reads, latest version of each.
SELECT p.`Key`, p.Version, p.Status, p.ValueJson
FROM ServicingPolicyVersions p
WHERE p.`Key` IN ('CapBasis','BackdatingAllowed','ReservationPriority','RhshfDebitWindow','RhshfDebitWindowHours',
  'ExcessGrain','ReversedGrainReallocation','CollectionAccountRoute','PaymentNotices','ReservationStaleHours',
  'GrainPendingAlertHours','ReceiptVerificationFreshnessHours','CommodityPriceMaxAgeDays','CommodityValuationTolerance',
  'CollectionExcessTreatment')
ORDER BY p.`Key`, p.Version;

-- Who turned the switch on: two different people.
SELECT SwitchName, Action, IsOnAfter, ProgrammeScope, RequestedByUserId, ActorUserId, OccurredAt
FROM FinancialSwitchChanges
WHERE SwitchName = 'MixedRepaymentEnabled' ORDER BY OccurredAt DESC LIMIT 3;
```

Expected: every switch `IsOn = 0` on first deploy; one row per key with the defaults above; the approved change has
`ActorUserId` (who approved) different from `RequestedByUserId`. If a column name differs on TEST, read it with
`SHOW COLUMNS FROM FinancialSwitchChanges` (check G uses the same table).

## U. Grain: portal offset reserved, approved by two FC people, posted once and read back (LR-009 GR-*, LR-007 OFFSET-CAP, GMP-004, LR-011 MX-WINDOW, MIX-012, LR-013 FT-003, FT-004)

Needs check T's switches on for RH-SHF (with `PostingOrchestratorEnabled` and `ApprovalEngineEnabled`), and an approved
account mapping for Mixed repayment (FT-004) with BOA Finance's TEST "GMP offset" payment type (check N flow 4).

**Runnable now.**
1. With the portal key, send a GMP DEBT_OFFSET worth half of L through `POST /v1/grain-allocations` (check GMP) with a
   fresh `allocationId`. Send the same body again. Then send that `allocationId` to
   `POST /v1/credit-profiles/{reference}/mixed-repayment/reservations`, once with the same amount and once with another.
   Expected: one reservation; the mixed route answers it as DUPLICATE and refuses the changed amount. A fresh
   `allocationId` on the mixed route is REFUSED, naming `v1/grain-allocations`.
2. Send a second `allocationId` for more than what is left of L. Expected: only what fits is reserved, and the answer
   tells the portal how much to cut (excess grain cut and held, M2); an excess case is opened, nothing is posted for it.
3. FCM: **My approvals**, **Raise a request**, action Grain offset, the loan, the reserved amount, the allocation id as
   source; **Submit for approval**. FCM then tries to approve it (refused); an administrator without the FC checker
   role tries (refused); FCC approves.
4. FCM: `POST /api/crms/facilities/{id}/mixed-repayment/reservations/{rid}/post` with that approval. Expected: refused,
   naming the GMP allocation (a GMP offset is posted only by its allocation, after the check just before posting). Then
   let the grain worker post it: the posting reaches Confirmed once, then Reconciled once the GL journal is read.
5. On an instalment's due date, after the RH-SHF nightly debit window opens, try steps 1 and 4 for a new allocation.
   Expected: refused (no grain offset in the debit window), nothing sent to core banking.

**Now built (#11, #12, #13).** The GMP batch intake raising the allocation is check GMP; the e-WR verification and
valuation fingerprints carried on the approval, the recheck just before posting (receipt still valid, unpledged, used
once; valuation unchanged; loan not settled; the cap; no open reconciliation hold), cancellation releasing the
reservation, and the separate approval before reversed grain is reallocated are check GRAINPOST.

```sql
-- One reservation per allocation id; the reserved total never above the cap.
SELECT Channel, SourceKey, COUNT(*) FROM RepaymentReservations WHERE Channel = 'Grain'
GROUP BY Channel, SourceKey HAVING COUNT(*) > 1;
SELECT FacilityId, ActiveTotal, CapAmount FROM FacilityReservationLedgers WHERE ActiveTotal > CapAmount;

-- The grain offset approval: FC maker and FC checker, two people, neither the requester.
SELECT r.Reference, r.ActionType, r.Status, r.RequiredStagesCsv, d.Stage, d.DeciderUserId, r.RequestedByUserId
FROM ApprovalRequests r JOIN ApprovalDecisions d ON d.ApprovalRequestId = r.Id
WHERE r.ActionType = 'GrainOffset' ORDER BY r.RequestedAt DESC, d.DecidedAt LIMIT 6;

-- One posting per reservation and per approval, confirmed and read back once.
SELECT i.Reference, i.TransactionType, i.Status, i.ReconciliationStatus, i.SourceTransactionId, i.ApprovalRequestId
FROM FinancialPostingInstructions i
WHERE i.TransactionType IN ('GrainOffset','MixedRepayment') ORDER BY i.CreatedAt DESC LIMIT 5;
SELECT CbsTransactionId, ExternalId, Channel, PaymentType, Amount, PrincipalPortion, InterestPortion, Revision
FROM LoanFinancialEvents WHERE ExternalId LIKE 'CRMS-PI-%' ORDER BY FirstSeenAt DESC LIMIT 5;

-- The excess held, never posted.
SELECT Reference, ExcessType, Amount, Status, Treatment, PostingInstructionId FROM ExcessValueCases
WHERE FacilityId = '<the test loan>';
```

Expected: no rows from the first two queries; the approval shows two decisions by two different users, neither equal to
`RequestedByUserId`; one instruction per reservation, `Confirmed` then `Reconciled`; one mirror row with `Revision = 0`
and the GMP offset payment type (if it shows the cash payment type, the FT-004 mapping has no grain dimension yet: see
the LR-011 open item); the excess case held with no `PostingInstructionId`. In core banking the loan shows one repayment
per allocation, under its `CRMS-PI-...` external id. That is the #15 mixed route used here; an offset raised through
the GMP allocation route (checks GMP, GRAINPOST, Y) carries the allocation's own `CRMS-GO-...` external id instead, so
for those use `ExternalId LIKE 'CRMS-GO-%'`.

## GMP. GMP allocation intake: one claim per tonne, an offset only through two people and core banking (LR-007 CL-B, CL-D, CL-E, EX-003, EX-005, EX-008, EX-010, WF-E, WF-F, WF-G, OFFSET-CAP, GMP-002 to GMP-025, DOD-03, DOD-08, DOD-10, DOD-11)

Needs `GrainRepaymentPostingEnabled` and `ServicingPortalEventsEnabled` on for RH-SHF, `PostingOrchestratorEnabled` and
`ApprovalEngineEnabled` on, an approved Grain offset (FT-003) account mapping with BOA Finance's TEST "GMP offset" payment
type, and the LR-007 tables migrated. `MixedRepaymentEnabled` may stay off: grain uses the same per-loan ledger under its
own switch. Use a TEST loan with L left to pay.

1. With the portal key, `POST /v1/grain-allocations` a DEBT_OFFSET of 10 MT from a 30 MT batch, revision 1. Send it
   again unchanged, then revision 1 with 11 MT. Expected: ACCEPTED/RESERVED; the repeat answers the same
   (`replayed: true`); the changed revision 1 is 409. One reservation in `RepaymentReservations` under the allocation id.
2. Send an ORDINARY_SALE of 20 MT of the same batch, then a DEBT_OFFSET of 1 MT more. Expected: the sale ACCEPTED,
   the offset REJECTED `OVER_ALLOCATED`; `GrainQuantityLedgers` shows 10 MT offset, 20 MT cash, 0 unallocated.
3. Send a DEBT_OFFSET from another batch naming the same e-WR. Expected: REJECTED `RECEIPT_REUSED`.
4. Send an offset worth more than L from a new batch. Expected: cut to whole kilograms, `heldQuantityMt` > 0,
   `maximumAmount` = what core banking said was owed less what is reserved; an excess case held by policy.
5. Staff (DisbursementOfficer): **Grain intake**, open the first allocation, **Send for approval**. FCM recommends, FCC
   approves. Within five minutes the grain worker raises the FT-003 posting and the posting worker sends it. Expected:
   one repayment in core banking with the GMP offset payment type and the allocation's `CRMS-GO-...` external id; the allocation
   Posted then Reconciled; REPAYMENT_RECEIVED earlier, REPAYMENT_CONFIRMED only now.
6. Send revision 2 of that allocation as CANCELLED. Expected: REVERSAL_REQUESTED and a GmpReversalPending exception.
   **Raise the reversal**; four people approve it. Expected: core banking undoes the repayment once; the allocation is
   Reversed and its 10 MT held, not unallocated.
7. Run the nightly reconciliation. Expected: no GMP exception is cleared by it.
8. On two hosts at once, send a sale and an offset for the last tonnes of one batch. Expected: one is ACCEPTED, the other
   REJECTED `OVER_ALLOCATED` or answered 503 and then refused on a resend; the ledger never claims more than accepted.

```sql
-- One allocation per portal id and one message per revision.
SELECT PortalAllocationId, COUNT(*) FROM GrainAllocations GROUP BY PortalAllocationId HAVING COUNT(*) > 1;
SELECT GrainAllocationId, Revision, COUNT(*) FROM GrainAllocationMessages GROUP BY GrainAllocationId, Revision HAVING COUNT(*) > 1;
-- The quantity invariant, and the register against the allocations.
SELECT * FROM GrainQuantityLedgers WHERE CashMt + OffsetMt + HeldMt > AcceptedMt OR CashMt < 0 OR OffsetMt < 0 OR HeldMt < 0;
SELECT l.BatchReference, l.CashMt + l.OffsetMt + l.HeldMt AS Register, SUM(a.AppliedQuantityMt + a.HeldQuantityMt) AS Allocations
FROM GrainQuantityLedgers l JOIN GrainAllocations a ON a.EconomicQuantityKey = l.EconomicQuantityKey AND a.Status NOT IN ('Refused','Cancelled')
GROUP BY l.BatchReference, l.CashMt, l.OffsetMt, l.HeldMt HAVING Register <> Allocations;
-- One allocation per reservation and per posting.
SELECT ReservationId, COUNT(*) FROM GrainAllocations WHERE ReservationId IS NOT NULL GROUP BY ReservationId HAVING COUNT(*) > 1;
SELECT PostingInstructionId, COUNT(*) FROM GrainAllocations WHERE PostingInstructionId IS NOT NULL GROUP BY PostingInstructionId HAVING COUNT(*) > 1;
-- The exceptions it raised, still open after the nightly run.
SELECT ExceptionType, Status, SubjectKey FROM ServicingReconciliationExceptions WHERE SubjectKey LIKE 'GMP:%';
```

Expected: no rows from the first six queries (the second register query lists a batch only while a refused or
cancelled allocation's tonnes are still being given back). Record the ids in the register's GMP rows.

## GRAINPOST. Grain repayment posting: checked again just before posting, posted once under the allocation's own externalId, confirmed to the portal by allocation (LR-009 GR-INSTR, GR-CBS, GR-IDEM, GR-L5, GR-RESOLVE, GR-012 to GR-023, GR-028 to GR-030, DOD-05 to DOD-09, DOD-11, DOD-12)

Needs check GMP's set-up (GrainRepaymentPostingEnabled, PostingOrchestratorEnabled and ApprovalEngineEnabled on for
RH-SHF, the FT-003 GrainOffset mapping approved with BOA Finance's TEST "GMP offset" payment type) and, for steps 6 and 7,
check EWR's (CommodityValuationEnabled on, a verified receipt and an approved loan-offset valuation for the allocation).
Nothing here runs against production.

1. From the portal (or Postman with the portal key) send a DEBT_OFFSET allocation for 5 MT on the test loan. On
   **Servicing > Grain intake**, open it and **Send for approval** as the disbursement officer. Open the approval: it
   carries two files, the portal's messages and "Grain offset money facts". FCM recommends, FCC approves.
   Expected: the allocation page shows Repayment state PendingCheckerApproval, then (after the worker, up to a minute)
   PostingRequested and PostingConfirmedPendingReconciliation; the externalId shown is `CRMS-GO-` and 32 hex characters.
2. In core banking open the loan's transactions. Expected: one repayment with the GMP offset payment type, external id
   equal to the one on the allocation page. Run the worker again (wait a minute); still one.
3. `GET /api/crms/grain-allocations/{id}/posting-readiness` before step 1's approval and after. Expected: Hold (state
   and approval) before; after posting, Hold on STATE (it is no longer an approved offset waiting to post). `GET .../history` lists the portal message,
   the reservation, both approval decisions by name, the core banking attempt with the externalId, and Reconciled.
4. Send a second allocation, approve it, and before the worker runs mark the test loan Settled in the CRMS (or pay it
   down by a teller repayment to below the offset). Expected: the allocation stays Approved with Held for PostingGate,
   a GmpPostingGateBlocked exception is open, the portal receives REPAYMENT_HELD, and core banking shows nothing new.
   Put the loan back; **Send for a new approval** is refused while the loan cannot take it.
5. Approve a third offset and, before the worker runs, have core banking refuse it (for example close the posting
   date in TEST core banking). Expected: PostingRejected, the reservation Released, the 5 MT held in the batch register,
   REPAYMENT_REJECTED to the portal; a cash sale of those tonnes is refused.
6. With e-WR evidence on: approve an offset, then let the receipt verification go stale (or re-verify the receipt)
   before the worker runs. Expected: Held for PostingGate, nothing posted. Verify the receipt again, **Send for a new
   approval**, approve: it posts once and the valuation shows Settled after reconciliation.
7. Ask the portal to cancel the first (posted) allocation, raise and approve the reversal (four stages), and let the
   worker run. Expected: core banking shows the repayment reversed once; the allocation Reversed with its tonnes held;
   the portal receives REPAYMENT_REVERSED naming the allocation. A new allocation needing those tonnes is refused until
   **Ask to release the held tonnes** has been approved by FCM and FCC and **Release the tonnes** pressed.

```sql
-- One instruction per allocation, under the allocation's own externalId; never two for one source.
SELECT SourceTransactionId, COUNT(*) FROM FinancialPostingInstructions WHERE TransactionType = 'GrainOffset'
GROUP BY SourceTransactionId HAVING COUNT(*) > 1;
SELECT a.PortalAllocationId, a.Status, a.HoldReason, i.IdempotencyKey, i.Status, i.ReconciliationStatus, a.CbsTransactionReference
FROM GrainAllocations a LEFT JOIN FinancialPostingInstructions i ON i.Id = a.PostingInstructionId
WHERE a.Route = 'DebtOffset' ORDER BY a.LastChangedAt DESC LIMIT 10;

-- One mirror row and one REPAYMENT_CONFIRMED per core banking transaction, naming the allocation.
SELECT CbsTransactionId, ExternalId, PaymentType, Amount, Revision FROM LoanFinancialEvents WHERE ExternalId LIKE 'CRMS-GO-%';
SELECT EventType, DedupKey, FamilyVersion, PayloadJson LIKE '%grainAllocation%' AS NamesAllocation
FROM ServicingPortalEvents WHERE EventType IN ('RepaymentConfirmed','RepaymentReversed') ORDER BY OccurredAt DESC LIMIT 6;

-- The check before posting's holds, and the reversed tonnes' release approvals.
SELECT ExceptionType, Status, SubjectKey, Detail FROM ServicingReconciliationExceptions WHERE ExceptionType = 'GmpPostingGateBlocked';
SELECT Reference, ActionType, Status, RequiredStagesCsv, ExecutionClaimKey FROM ApprovalRequests
WHERE ActionType IN ('GrainOffset','ReversedGrainRelease') ORDER BY RequestedAt DESC LIMIT 6;
```

Expected: no rows from the first query; each posted offset has an `IdempotencyKey` of `CRMS-GO-...` equal to core
banking's external id; exactly one `Revision = 0` mirror row per transaction; one RepaymentConfirmed per transaction with
`NamesAllocation = 1`, and a RepaymentReversed with a higher family version for the reversed one; the release approval is
FinancialControlMaker,FinancialControlChecker with an `ExecutionClaimKey` once the tonnes were released. Record the ids in
the register's LR-009 rows. The RealDb tests GrainOffsetRealDbTests.GR_013_*, GR_012_* and GR_019_* prove the same races on
MySQL with `CRMS_REALDB_TESTS=1` and Docker.

## V. Cash: the nightly debit read back, and the bank statement import with two-person matching (LR-010 CH-E, CH-C, CS-FAILED, CT-01, CT-02, CT-10, CT-14, CH-F, CS-MATCH, CS-SUSP, CS-IDEM, CT-06 to CT-09)

Needs `ServicingReadBackEnabled`, `ServicingReconciliationEnabled` and `ServicingPortalEventsEnabled` on for RH-SHF.

**Runnable now (the main route, the borrower's own account).**
1. On a TEST loan with an instalment due, fund the borrower's account in core banking and let the nightly
   standing-instruction run take it. Next morning: the loan's **Repayments** tab shows the repayment as Standing
   instruction, once; Admin > Servicing Reconciliation shows no difference for it.
2. On a second loan, leave the account short on the due date. Next morning: the Repayments tab shows the failed debit
   apart from repayments, the balance unchanged; the portal received `REPAYMENT_DEBIT_FAILED` once.
3. Post a small teller repayment straight to the first loan in core banking, then press **Refresh from core banking**.
   Expected: it appears once, marked Teller, apart from any grain offset from check U.

**The collection-account route (#14, now built; check CASH walks it step by step).** Import a TEST bank statement twice
(expected: each line once, never posted by the import); a line naming the facility reference is matched; a line with no
reference goes to suspense and is never posted; a manual match needs an IC maker and a different IC checker (the maker,
and an administrator, refused); a match reserves its amount as a cash reservation before posting; a suspense allocation
needs all four stages.

```sql
-- Runnable now: debits and channels.
SELECT CbsTransactionId, Channel, EventType, Amount, Revision, ConfirmationStatus
FROM LoanFinancialEvents WHERE FacilityId IN ('<loan 1>','<loan 2>') ORDER BY FirstSeenAt DESC LIMIT 10;
SELECT FacilityId, HistoryKey, ExecutionDate, AmountDue, Reason, COUNT(*) AS Copies
FROM ServicingDebitFailures WHERE FacilityId = '<loan 2>'
GROUP BY FacilityId, HistoryKey, ExecutionDate, AmountDue, Reason;
SELECT EventType, Family, FamilyVersion, OccurredAt FROM ServicingPortalEvents
WHERE FacilityId = '<loan 2>' AND EventType = 'RepaymentDebitFailed';

-- The collection-account route (#14, merged): the manual-match approval and its posting.
SELECT r.Reference, r.Status, d.Stage, d.DeciderUserId, r.RequestedByUserId
FROM ApprovalRequests r JOIN ApprovalDecisions d ON d.ApprovalRequestId = r.Id
WHERE r.ActionType IN ('ManualCollectionMatch','SuspenseAllocation') ORDER BY r.RequestedAt DESC LIMIT 8;
SELECT Channel, SourceKey, VerificationReference, Amount, Status, PostingInstructionId FROM RepaymentReservations
WHERE Channel = 'Cash' ORDER BY ReservedAt DESC LIMIT 5;
```

Expected: one row per core banking transaction with `Revision = 0` and the right channel; one failed-debit row
(`Copies = 1`) and one portal update for it; on the collection-account route, two different deciders per request and a cash reservation, keyed
on the statement line, for every matched line.

## CASH. The collection-account route: a BOA statement imported, matched, approved by two, posted once and reconciled three ways (LR-010 CH-A, CH-B, CH-F, CS-PARTIAL, CS-OVER, CS-RECON3, CS-IDEM, CT-03, CT-06, CT-07, DOD-02, DOD-04, DOD-05, DOD-06, DOD-08, DOD-12)

**Before.** `CashCollectionAccountRoute` (environment-wide) on with two admins (check G), and the Servicing policy
setting **Collection-account route** at On (both are needed; either off and nothing is imported or moved).
`ApprovalEngineEnabled`, `PostingOrchestratorEnabled` and `CashRepaymentPostingEnabled` on for RH-SHF, an approved cash
(FT-002) account mapping, and `ServicingPortalEventsEnabled` on. Two IC users (maker and checker), two more for the
four-stage suspense allocation, and a TEST loan with L left to pay.

**Real-database tests.** On a machine with Docker, `CRMS_REALDB_TESTS=1 dotnet test --filter
"FullyQualifiedName~CollectionRouteRealDbTests"` runs the five races against MySQL. Otherwise, on TEST:

1. **Staff > Cash statement imports**: an IC user registers the BOA collection account; a second IC user approves it.
   Import a real BOA TEST statement (CSV or MT940) with three credits: one naming the loan's facility reference
   (amount below L), one with no reference, and one for more than what is then left. Import the same file again.
   Expected: one import (the second refused as the same file), each line once, nothing posted by the import.
2. **Cash match queue**: the first line is Matched. **Put forward**; the IC maker records the match and a different IC
   checker approves it (the maker, and an administrator, refused). Within five minutes the posting worker sends it.
   Expected: one repayment in core banking with the `CRMS-PI-...` external id, the Repayments tab shows it once, and the
   line reads Reconciled (bank credit, core banking posting and CRMS record agree). CT-03 and CS-PARTIAL: the rest
   stays owing.
3. **Cash suspense**: the line with no reference waits there, never posted. Allocate it to the loan: it needs all four
   stages.
4. The third line: core banking takes what is owed; the rest is held in suspense as excess (BOA, Dec 4), never posted.
5. Import a second statement with a credit that names the loan but leave it unmatched past the grace period, then run
   the nightly reconciliation. Expected: a `Cash*` exception, still open after the next nightly read-back.
   Then put that line forward and approve it by two. Expected: the reservation is made and the posting is sent (a
   `CashBankCreditNotPosted` reminder never holds the loan or its own cure); after the next cash reconciliation the
   line is Reconciled and the reminder Cleared.
6. On two hosts at once, import the same line from two files and put the same matched line forward. Expected: one line,
   one reservation.

```sql
SELECT FileSha256, COUNT(*) FROM CashStatementImports GROUP BY FileSha256 HAVING COUNT(*) > 1;                 -- none
SELECT BankCode, AccountNumber, LineReference, ValueDate, Amount, COUNT(*) FROM CashStatementLines
  GROUP BY BankCode, AccountNumber, LineReference, ValueDate, Amount HAVING COUNT(*) > 1;                       -- none
SELECT StatementLineId, COUNT(*) FROM RepaymentReservations WHERE StatementLineId IS NOT NULL
  GROUP BY StatementLineId HAVING COUNT(*) > 1;                                                                 -- none
SELECT PostingInstructionId, COUNT(*) FROM CashStatementLines WHERE PostingInstructionId IS NOT NULL
  GROUP BY PostingInstructionId HAVING COUNT(*) > 1;                                                            -- none
SELECT ExceptionType, Status, SubjectKey FROM ServicingReconciliationExceptions
  WHERE ExceptionType LIKE 'Cash%' ORDER BY FirstSeenAt DESC LIMIT 10;                                          -- step 5 open
SHOW INDEX FROM RepaymentReservations WHERE Key_name = 'IX_RepaymentReservations_StatementLineId';             -- Non_unique = 0
```

Expected: no rows from the first four queries; step 5's exception open. Record the ids in the register's LR-010 rows.
The three cash screens have not yet been opened in a browser; this check is also their first click-through.

## W. Mixed reservation race through the real routes (LR-011 MIX-013, MIX-R004, MX-CONC, MX-PRIO; LR-005 SL-T09, SL-X4; LR-007 GMP-021)

Check MX already races the two LR-011 endpoints on two hosts. W repeats it through the routes that feed the same ledger,
now that #11 and #14 are merged and both reserve through `RepaymentReservationService`. Needs check GMP's and check
CASH's set-up on one loan. At the same moment, from two hosts: the portal sends `POST /v1/grain-allocations` with a
DEBT_OFFSET worth 60% of L, and an IC checker approves a matched statement line for 70% of L on **Cash match queue**
(put forward beforehand by an IC maker, check CASH step 2). Run it three times, swapping which is sent first.

```sql
SELECT r.Sequence, r.Channel, r.SourceKey, r.RequestedAmount, r.Amount, r.Status, r.PriorityRule, r.PriorityRuleVersion
FROM RepaymentReservations r WHERE r.FacilityId = '<the test loan>' ORDER BY r.Sequence;
SELECT FacilityId, ActiveTotal, CapAmount, LastSequence FROM FacilityReservationLedgers WHERE FacilityId = '<the test loan>';
SELECT Reference, ExcessType, Amount, SourceChannel, SourceKey, Status FROM ExcessValueCases WHERE FacilityId = '<the test loan>';
```

Expected: the first to reserve has its full amount; the second is cut to what is left (`Amount < RequestedAmount`)
with an excess case naming it (for grain, the tonnes above the cut are held, M2; for cash, the rest waits in suspense);
both rows record the same priority rule and version; `ActiveTotal <= CapAmount`. Then both post once each and core
banking's outstanding goes to zero, never below. The grain row's `SourceKey` is the CRMS allocation id and the cash
row has `StatementLineId` set; neither appears twice.

## X. A refund of an overpaid loan, approved by four people and carried out once (LR-011 MX-OVERPAID, MX-XCASH, MIX-008, MIX-023, MX-SETTLE; LR-005 SL-R06; LR-010 CS-OVER, CT-04, CT-05; LR-013 FT-009)

Needs check T's switches, `PostingOrchestratorEnabled`, and an approved Refund / excess settlement (FT-009) account
mapping. Use a TEST loan with a small amount left.

1. Pay the rest plus ₦1,000 at a branch (teller) in core banking. Press **Refresh from core banking** and wait for the
   reconciliation run. Expected: the facility reads Overpaid, an Overpayment excess case is open, and the loan is not
   Settled.
2. Officer: `POST /api/crms/facilities/{id}/mixed-repayment/excess-cases/{cid}/propose`, treatment Refund. FCM tries
   to carry it out at once (`.../execute`). Expected: refused, not approved.
3. In My approvals the Refund request goes ICM, ICC, FCM, FCC. The proposer tries one stage (refused); an administrator
   without the role tries (refused).
4. FCM: `.../execute`. Press it twice. Expected: one FT-009 posting, Confirmed then Reconciled; core banking shows one
   credit balance refund for ₦1,000 and closes the loan.
5. After the next reconciliation: the case is Resolved, the facility Settled, and the portal received FACILITY_SETTLED
   once.

```sql
SELECT Reference, ExcessType, Amount, Status, Treatment, ApprovalRequestId, PostingInstructionId, ProposedByUserId
FROM ExcessValueCases WHERE FacilityId = '<the test loan>';
SELECT r.Reference, r.ActionType, r.Status, d.Stage, d.DeciderUserId, r.RequestedByUserId
FROM ApprovalRequests r JOIN ApprovalDecisions d ON d.ApprovalRequestId = r.Id
WHERE r.ActionType = 'Refund' AND r.FacilityId = '<the test loan>' ORDER BY d.DecidedAt;
SELECT Reference, TransactionType, Amount, Status, ReconciliationStatus FROM FinancialPostingInstructions
WHERE FacilityId = '<the test loan>' AND TransactionType = 'RefundOrExcess';
SELECT Status FROM CreditFacilities WHERE Id = '<the test loan>';
SELECT EventType, COUNT(*) FROM ServicingPortalEvents
WHERE FacilityId = '<the test loan>' AND EventType = 'FacilitySettled' GROUP BY EventType;
```

Expected: four decisions by four different users, none of them the requester or the proposer; one `RefundOrExcess`
instruction for exactly the overpaid amount, `Reconciled`; the facility `Settled`; one FACILITY_SETTLED.

## EWR. Warehouse receipts: one record per receipt, one live pledge, one live valuation per allocation, notices once (LR-008 EWR-006, EWR-011, EWR-019, WR-006, WR-008, QCONS, DOD-08, DOD-09, DOD-12)

**Before.** The three switches under **Warehouse receipts and commodity valuation** read Off on first deploy
(`CommodityReceiptVerificationEnabled`, `CommodityValuationEnabled`, `WarehouseReceiptPledgesEnabled`). Turn the first
two on for RH-SHF with two admins (check G), and the settings **Receipt verification freshness (hours)** (24),
**Commodity price age limit (days)** (7) and **Grain offset valuation tolerance (NGN)** (0) are listed on **Servicing
policy**. Valuing and pledging read the LR-007 allocation register itself (`GrainAllocationRegisterLookup` over
`GrainAllocations` and `GrainQuantityLedgers`), so a valuation names a GMP allocation the portal sent (check GMP) by its
CRMS id.

**Real-database tests.** On a machine with Docker, `CRMS_REALDB_TESTS=1 dotnet test --filter "FullyQualifiedName~CommodityRealDbTests"`
runs the five races against MySQL. Otherwise, on TEST, through the API with two IC and two FC test users:

1. Register the same receipt (`POST /api/crms/commodity/receipts`, same `exchangeCode` and `receiptNumber`) from two
   sessions at once, one with another `ownerPartyId`. Expected: one row; the other answer refuses it as a duplicate.
2. Relay the same notice twice at once (`POST /v1/warehouse-receipts/notices` with the portal key, same `source` and
   `eventId`). Expected: one `ReceiptStatusNotices` row, one `StatusNoticeApplied` history line, the second answer
   `duplicate: true`.
3. With an approved price and a verified 30 MT receipt, value two allocations of 20 MT each from two sessions at once.
   Expected: one saves; the receipt's `ValuedTonnes` is 20.
4. Ask for two pledges of the same verified receipt at once. Expected: one live pledge.

```sql
SELECT ReceiptKey, COUNT(*) FROM WarehouseReceiptVerifications GROUP BY ReceiptKey HAVING COUNT(*) > 1;          -- none
SELECT LiveReceiptKey, COUNT(*) FROM WarehouseReceiptPledges WHERE LiveReceiptKey IS NOT NULL
  GROUP BY LiveReceiptKey HAVING COUNT(*) > 1;                                                                    -- none
SELECT LiveGrainAllocationId, COUNT(*) FROM CommodityValuations WHERE LiveGrainAllocationId IS NOT NULL
  GROUP BY LiveGrainAllocationId HAVING COUNT(*) > 1;                                                             -- none
SELECT Source, EventId, COUNT(*) FROM ReceiptStatusNotices GROUP BY Source, EventId HAVING COUNT(*) > 1;          -- none
SELECT r.ReceiptKey, r.AcceptedTonnes, r.ValuedTonnes,
       (SELECT COALESCE(SUM(v.Tonnes),0) FROM CommodityValuations v
         WHERE v.ReceiptId = r.Id AND v.Status IN ('PendingApproval','Approved','ReleasePending','Settled')) AS Live
FROM WarehouseReceiptVerifications r
WHERE r.ValuedTonnes > COALESCE(r.AcceptedTonnes,0) OR r.ValuedTonnes <>
      (SELECT COALESCE(SUM(v.Tonnes),0) FROM CommodityValuations v
        WHERE v.ReceiptId = r.Id AND v.Status IN ('PendingApproval','Approved','ReleasePending','Settled'));       -- none
SHOW INDEX FROM WarehouseReceiptVerifications WHERE Key_name LIKE '%ReceiptKey%';                                  -- Non_unique = 0
SHOW INDEX FROM WarehouseReceiptPledges WHERE Key_name LIKE '%LiveReceiptKey%';                                    -- Non_unique = 0
SHOW INDEX FROM CommodityValuations WHERE Key_name LIKE '%LiveGrainAllocationId%';                                 -- Non_unique = 0
SHOW INDEX FROM ReceiptStatusNotices WHERE Key_name LIKE '%Source%';                                               -- Non_unique = 0
```

**Click-through for two-person rules.** As IC maker, record a manual verification with a scan; as the same user try to
confirm it (refused); as an IC checker confirm it (Verified, the scan's SHA-256 on the receipt). As an admin, try any
confirm or approve (refused: an administrator holds none of these roles).

## Y. Grain from receipt to repayment, two people at every step (LR-008 WR-001, WR-004, WR-009, VAL-003, EWR-022, DOD-02 to DOD-06, DOD-10; LR-007 GMP-002, GMP-019, SEC-GMP, DOD-07; LR-009 GR-MAKER, GR-CHECKER, GR-L8, GR-REVAL, GR-010, DOD-04)

Checks EWR, GMP and GRAINPOST each test one stage. Y runs one 10 MT offset through all of them on one TEST loan, so the
links between the stages are seen once: the receipt the CRMS verified is the one the allocation names, the valuation
the offset was approved on is the one posted, and no step was done by one person alone.

**Before.** Check T's switches on for RH-SHF: `CommodityReceiptVerificationEnabled`, `CommodityValuationEnabled`,
`GrainRepaymentPostingEnabled`, `PostingOrchestratorEnabled`, `ApprovalEngineEnabled` and `ServicingPortalEventsEnabled`.
The FT-003 GrainOffset account mapping approved with BOA Finance's TEST "GMP offset" payment type. Six test users, each
a different person: IC maker, IC checker, FC maker, FC checker, a disbursement officer, and an administrator holding none
of these roles. A TEST loan with more than 10 MT's worth left to pay.

1. **Price.** FC maker: `POST /api/crms/commodity/prices` for the commodity and grade, route loan offset. FC maker tries
   `POST .../prices/{id}/decision` (refused); the administrator tries (refused); FC checker approves.
   Expected: one Approved price version.
2. **Receipt.** IC maker: `POST /api/crms/commodity/receipts` for a 30 MT e-WR owned by the test FAC, then
   `.../receipts/{id}/manual-verification` with a scan of the receipt. The same IC maker tries
   `.../manual-verification/confirm` (refused); IC checker confirms. Expected: the receipt reads Verified, 30 MT
   accepted, the scan's SHA-256 on it.
3. **Allocation.** With the portal key, `POST /v1/grain-allocations` a DEBT_OFFSET of 10 MT from that receipt's batch,
   naming the same exchange and receipt number, with a portal maker and a different portal checker. Send it once more
   with the portal checker equal to the maker. Expected: the first ACCEPTED/RESERVED; the second refused (GMP-019).
4. **Valuation.** FC maker: `POST /api/crms/commodity/receipts/{id}/valuations` for that allocation (loan offset, 10 MT).
   FC maker tries `.../valuations/{vid}/decision` (refused); FC checker approves. Expected: Approved, `ValuedTonnes` on
   the receipt 10.
5. **Offset approval.** Disbursement officer: **Grain intake**, open the allocation, **Send for approval**. Open the
   request on **My approvals**: it carries "Grain offset money facts" (amount, tonnes, reservation, the `CRMS-GO-`
   externalId, the receipt's and the valuation's fingerprints). The officer tries to decide it (refused); the
   administrator tries (refused); FC maker recommends; FC checker approves.
6. **Posting.** Within a minute the allocation reads Posted, then Reconciled after the GL read-back. Core banking shows
   one repayment with the GMP offset payment type and the allocation's `CRMS-GO-` external id. The valuation reads
   Settled. The portal received REPAYMENT_RECEIVED at step 3 and REPAYMENT_CONFIRMED, naming the allocation, only now.

```sql
-- The chain: allocation -> receipt and valuation -> approval -> posting, for the test loan.
SELECT a.PortalAllocationId, a.Status, a.AppliedQuantityMt, a.AppliedAmount, a.WarehouseReceiptNumber,
       w.ReceiptKey, w.Status AS ReceiptStatus, w.AcceptedTonnes, w.ValuedTonnes,
       v.Status AS ValuationStatus, v.Tonnes, v.NetValue, v.Fingerprint = a.CommodityValuationFingerprint AS SameValuation,
       a.ApprovalReference, i.IdempotencyKey, i.Status AS PostingStatus, i.ReconciliationStatus
FROM GrainAllocations a
LEFT JOIN WarehouseReceiptVerifications w ON w.Id = a.WarehouseReceiptVerificationId
LEFT JOIN CommodityValuations v ON v.Id = a.CommodityValuationId
LEFT JOIN FinancialPostingInstructions i ON i.Id = a.PostingInstructionId
WHERE a.FacilityId = '<the test loan>' ORDER BY a.ReceivedAt DESC LIMIT 3;

-- Two people at every step: maker and checker differ on the valuation and on any pledge (the receipt is below).
SELECT 'valuation' AS Step, MakerUserId, CheckerUserId FROM CommodityValuations WHERE FacilityId = '<the test loan>'
UNION ALL
SELECT 'pledge', MakerUserId, CheckerUserId FROM WarehouseReceiptPledges WHERE FacilityId = '<the test loan>';
SELECT r.Reference, r.ActionType, r.RequestedByUserId, d.Stage, d.DeciderUserId, d.Outcome
FROM ApprovalRequests r JOIN ApprovalDecisions d ON d.ApprovalRequestId = r.Id
WHERE r.ActionType = 'GrainOffset' AND r.FacilityId = '<the test loan>' ORDER BY d.DecidedAt;

-- The receipt's own history: registered, recorded by one officer, confirmed by another.
SELECT e.Sequence, e.Action, e.FromStatus, e.ToStatus, e.ActorUserId, e.OccurredAt
FROM WarehouseReceiptVerificationEvents e JOIN WarehouseReceiptVerifications w ON w.Id = e.ReceiptId
WHERE w.ReceiptKey = '<the receipt key>' ORDER BY e.Sequence;
```

Expected: one allocation Reconciled, its receipt Verified with `ValuedTonnes` = 10, its valuation Settled with
`SameValuation = 1`, its instruction keyed `CRMS-GO-` and Reconciled; `MakerUserId` <> `CheckerUserId` on every row;
the GrainOffset decisions by two different users, neither equal to `RequestedByUserId`; the receipt's history shows the
manual verification and its confirmation by two different users. If a column name differs on TEST, read it with
`SHOW COLUMNS FROM <table>`. Record the ids in the register's LR-008 DOD-02 to DOD-06 rows and LR-009 GR-MAKER and GR-CHECKER.

## Z. Cash suspense: an unidentified credit held, allocated by four people, or released to BOA operations by two (LR-010 CS-SUSP, CS-OVER, CT-08, CT-09, DOD-06, DOD-08, DOD-10; LR-005 SL-R06; LR-011 MX-XCASH; the agreed default that payment notices are non-binding)

Check CASH walks a statement through matching. Z follows what does not match: the suspense register, its four-stage
allocation, its release to BOA operations, and the portal's payment notice, which points at a bank line but never moves
money by itself.

**Before.** Check CASH's set-up (`CashCollectionAccountRoute` and the **Collection-account route** setting both on,
`CashRepaymentPostingEnabled`, `PostingOrchestratorEnabled`, `ApprovalEngineEnabled` on, an approved FT-002 cash
mapping), plus `CashPaymentNotices` on for RH-SHF. Four money users for the four stages (IC maker, IC checker, FC maker,
FC checker), a disbursement officer, and an administrator holding none of these roles. Two TEST loans of the same
FAC with something left to pay.

1. **Notice.** With the portal key, `POST /v1/credit-profiles/{reference}/cash/payment-notices` for loan 1 with a fresh
   `noticeId` and the bank reference the TEST statement will carry. Send it again; then the same `noticeId` with another
   amount. Expected: one notice, Received; the repeat answers with the first; the changed one is 409. Loan 1's balance
   on the Repayments tab does not move.
2. **Import.** **Cash statement imports**: import a TEST statement with three credits: (a) carrying the notice's bank
   reference but no facility reference, (b) with no reference at all, (c) naming loan 2 for more than it owes.
   Expected: the notice reads LinedUp at once, pointing at line (a), and nothing else changes; (a) and (b) go to **Cash
   suspense** as Unidentified, (a) showing the notice as a hint; (c) is Matched to loan 2 in the **Cash match queue**.
   Nothing is posted by the import.
3. **Manual match of (a).** On **Cash suspense**, open (a), enter loan 1's reference, **Ask for a manual match**. The
   asker tries to approve it on **My approvals** (refused); the administrator tries (refused); an IC checker approves
   (IC maker and IC checker, by default). Expected: one repayment in core banking for loan 1 with a `CRMS-PI-` external
   id, and the item Resolved. The notice alone never posted anything: until this step loan 1's balance did not move.
4. **Excess of (c), allocated by four people.** Put (c) forward and approve it as in check CASH step 2. Expected: core
   banking takes what loan 2 owed, and the rest is a new **Cash suspense** item with reason Excess, never posted. Open it,
   enter loan 1's reference and the amount, **Ask for a suspense allocation**. On **My approvals** the request goes IC
   maker, IC checker, FC maker, FC checker; the asker tries a stage (refused). Expected: after the fourth stage, one
   posting to loan 1 and the item Resolved, its `AllocatedAmount` equal to the excess.
5. **Release of (b) to BOA operations.** Open (b), **Ask to release to BOA operations** with a note (a return to the
   sender, paid by the bank outside the loan). The same user tries **Confirm release** (refused). An FC checker (or GM
   Finance) confirms with the bank's reference for the return. Expected: the item Resolved, `ReleasedAmount` equal to
   the line, nothing posted to any loan.
6. Run **Run reconciliation** on Cash suspense, then the nightly reconciliation. Expected: no Cash* exception for these
   lines; an item still Open past its grace period raises one, and the nightly read-back does not clear it.

```sql
-- The notice: one per portal id, linked to its bank line, never a repayment by itself.
SELECT PortalNoticeId, FacilityReference, Amount, BankReference, Status, LineId FROM CashPaymentNotices
WHERE FacilityReference = '<loan 1 reference>';
SELECT PortalNoticeId, COUNT(*) FROM CashPaymentNotices GROUP BY PortalNoticeId HAVING COUNT(*) > 1;            -- none

-- The three lines and where each went.
SELECT LineReference, Amount, Status, FacilityReference, MatchMethod, PaymentNoticeId, AppliedAmount, UnappliedAmount,
       SuspenseItemId, ExcessSuspenseItemId, PostingInstructionId, ReconciliationState
FROM CashStatementLines WHERE ImportId = '<the import>' ORDER BY Sequence;

-- The suspense items and every action on them, in order.
SELECT Reference, Reason, Amount, Status, AllocatedAmount, ReleasedAmount, PendingAmount, PendingApprovalReference,
       ReleaseRequestedByUserId, ResolutionReference
FROM CashSuspenseItems WHERE LineId IN (SELECT Id FROM CashStatementLines WHERE ImportId = '<the import>');
SELECT i.Reference, a.Sequence, a.Action, a.Amount, a.UserId, a.At
FROM CashSuspenseActions a JOIN CashSuspenseItems i ON i.Id = a.SuspenseItemId
WHERE i.LineId IN (SELECT Id FROM CashStatementLines WHERE ImportId = '<the import>') ORDER BY i.Reference, a.Sequence;
-- Money never leaves suspense twice: allocated + released + pending never above the item.
SELECT Reference, Amount, AllocatedAmount, ReleasedAmount, PendingAmount FROM CashSuspenseItems
WHERE AllocatedAmount + ReleasedAmount + PendingAmount > Amount;                                                -- none

-- The four stages of the suspense allocation, four different people, none the asker.
SELECT r.Reference, r.ActionType, r.RequestedByUserId, d.Stage, d.DeciderUserId
FROM ApprovalRequests r JOIN ApprovalDecisions d ON d.ApprovalRequestId = r.Id
WHERE r.ActionType IN ('ManualCollectionMatch','SuspenseAllocation') ORDER BY r.RequestedAt DESC, d.DecidedAt LIMIT 8;
```

Expected: the notice `LinedUp` with `LineId` set and no other effect; line (a) held as Unidentified, then posted once
after two people; line (b) released, never posted; line (c) posted for what loan 2 owed with `ExcessSuspenseItemId`
set, and that excess allocated through four stages; the ReleaseRequested and ReleaseConfirmed actions by two different
`UserId`s; the ManualCollectionMatch request with two decisions and the SuspenseAllocation request with four, each by
users other than the requester. Record the ids in the register's LR-010 rows.

## AA. Releases: room on a loan, tonnes, valuations and pledges are given back once, by two people, and never behind core banking's back (LR-011 MIX-026, MIX-R006, MX-REV; LR-007 EX-007, GMP-021; LR-009 GR-L7, GR-022, GR-023; LR-008 WR-006, VAL-003; LR-005 SL-T09)

Every channel reserves through one per-loan ledger (`RepaymentReservations` with `FacilityReservationLedgers`). AA
checks each way room, tonnes or a receipt is given back: only by the route that owns it, only after the right people
approved, and never once core banking has the money.

**Before.** `MixedRepaymentEnabled` and `GrainRepaymentPostingEnabled` on for RH-SHF, `CommodityValuationEnabled` and
`WarehouseReceiptPledgesEnabled` on, `PostingOrchestratorEnabled` and `ApprovalEngineEnabled` on. FC maker, FC checker,
IC maker, IC checker, a disbursement officer and an administrator holding none of these roles. One TEST loan with L left to pay.

1. **No grain reserved outside the grain intake.** With the portal key, `POST /v1/credit-profiles/{reference}/mixed-repayment/reservations`
   a grain offset for a fifth of L under a fresh `allocationId`, then `.../reservations/{allocationId}/cancel`.
   Expected: REFUSED, naming `v1/grain-allocations`, then NOT_FOUND; nothing was reserved. A grain offset's room is
   given back by cancelling its allocation (step 4).
2. **Staff release, two people.** Reserve a cash amount for another fifth of L, then pay that much at a teller in core
   banking and press **Refresh from core banking**, so the reservation no longer fits. Disbursement officer:
   `POST /api/crms/facilities/{id}/mixed-repayment/reservations/{rid}/release-request`. The officer tries to approve it
   on My approvals (refused); the administrator tries (refused); FC maker, then FC checker approve. FC maker:
   `.../reservations/{rid}/release`, twice. Expected: Released once; the second answer changes nothing.
3. **Not while core banking has it.** Reserve and approve a posting, and while it reads Posting (or PostingUnknown) ask
   for its release and send the portal cancel. Expected: both refused with NOT_RELEASED and the reason; nothing changes
   until core banking answers. Once it is posted, only a reversal undoes it.
4. **A GMP reservation only through its allocation.** Send a GMP DEBT_OFFSET through `POST /v1/grain-allocations` (check
   GMP). Ask for its reservation's release through step 2's route, and send step 1's cancel for its allocation id.
   Expected: both NOT_RELEASED, naming the allocation. Then send the allocation's next revision as CANCELLED: the
   reservation is Released and its tonnes go back to the batch register.
5. **Reversed tonnes.** For an offset reversed in check GRAINPOST step 7, a new allocation needing those tonnes is refused
   until **Ask to release the held tonnes** has been approved by FC maker and FC checker (the asker refused) and **Release
   the tonnes (approved)** pressed. Press it twice: the tonnes come back once.
6. **Valuation and pledge.** For the approved valuation of step 4's cancelled allocation (valued as in check Y step 4),
   FC maker: `POST /api/crms/commodity/valuations/{id}/release`; the same user tries `.../release/decision` (refused); FC
   checker confirms. Expected: Released and the receipt's `ValuedTonnes` down by its tonnes; a Settled valuation is
   refused. For an active pledge (check EWR step 4), IC maker: `.../pledges/{id}/release`; the same user tries
   `.../release/decision` (refused); IC checker confirms. Expected: Released, and the receipt free for settlement again.

```sql
-- The ledger always equals its active reservations.
SELECT l.FacilityId, l.ActiveTotal, l.ActiveCount, COALESCE(SUM(r.Amount),0) AS Active, COUNT(r.Id) AS Rows_
FROM FacilityReservationLedgers l
LEFT JOIN RepaymentReservations r ON r.FacilityId = l.FacilityId AND r.Status = 'Active'
GROUP BY l.FacilityId, l.ActiveTotal, l.ActiveCount
HAVING l.ActiveTotal <> COALESCE(SUM(r.Amount),0) OR l.ActiveCount <> COUNT(r.Id);                             -- none

-- Every reservation on the test loan, how it closed and why.
SELECT Sequence, Channel, SourceKey, Amount, Status, CloseReason, ClosedAt, PostingInstructionId
FROM RepaymentReservations WHERE FacilityId = '<the test loan>' ORDER BY Sequence;

-- A released reservation never carries a posting core banking took, and a GMP one is released only with its allocation.
SELECT r.SourceKey, r.Status, i.Status AS PostingStatus FROM RepaymentReservations r
JOIN FinancialPostingInstructions i ON i.Id = r.PostingInstructionId
WHERE r.Status = 'Released' AND i.Status IN ('Sending','Sent','Unknown','Confirmed');                                       -- none
SELECT a.PortalAllocationId, a.Status AS AllocationStatus, r.Status AS ReservationStatus, r.CloseReason
FROM GrainAllocations a JOIN RepaymentReservations r ON r.Id = a.ReservationId
WHERE r.Status = 'Released' AND a.Status IN ('Reserved','AwaitingApproval','Approved','Posting','PostingUnknown','Posted','Reconciled'); -- none

-- The release approvals: two people, neither the asker, used once.
SELECT r.Reference, r.ActionType, r.Status, r.RequestedByUserId, r.ExecutionClaimKey, d.Stage, d.DeciderUserId
FROM ApprovalRequests r JOIN ApprovalDecisions d ON d.ApprovalRequestId = r.Id
WHERE r.ActionType IN ('ReservationRelease','ReversedGrainRelease') ORDER BY r.RequestedAt DESC, d.DecidedAt LIMIT 8;

-- Valuations and pledges released by a second person.
SELECT Id, Status, ReleaseRequestedByUserId, CheckerUserId, ReleasedAt FROM CommodityValuations WHERE Status = 'Released';
SELECT Id, Status, LiveReceiptKey, ReleaseRequestedByUserId, ReleasedByUserId, ReleasedAt FROM WarehouseReceiptPledges
WHERE Status = 'Released';
```

Expected: no rows from the three "none" queries; the test loan's reservations show step 1's and step 2's as Released
with their reason, step 4's Released only after the allocation was cancelled; every release approval decided by FC maker
and FC checker, two users other than the requester, with an `ExecutionClaimKey` once carried out; a released pledge has
`LiveReceiptKey` NULL and `ReleasedByUserId` <> `ReleaseRequestedByUserId`, and a released valuation has `CheckerUserId`
<> `ReleaseRequestedByUserId`. Record the ids in the register's LR-011
release rows.

## REV. Reversals, cancellations and the exception register against BOA's core banking sandbox (LR-014 RC-003, RC-004, REV-R002, REV-R005, REV-R009, REV-WF, PARTIAL, TYPE-CASH, TYPE-INT, PM-NET, REV-003 to REV-016, REV-023, REV-027 to REV-029, DOD-04 to DOD-09, DOD-13)

Needs the LR-014 migration on TEST, the FT-007 and FT-008 account mappings approved, and Financial reversals switched on for
one test programme only (two people, Admin > Financial Controls). Use a test loan; never a borrower's.

1. Real database: run `CRMS_REALDB_TESTS=1 dotnet test --filter "FullyQualifiedName~ReversalRealDbTests"` on a machine with
   Docker (not the developer laptop). Expected: all four pass.
2. Whole reversal: post a cash repayment of NGN 1,000 on the test loan (two people), then on its posting page "Ask to correct it",
   reverse NGN 1,000 with a bank advice attached. Approve through all four stages with four other users. Within a few minutes the
   correction is Completed; core banking shows the transaction reversed once; the posting's GL is Confirmed.
3. Partial reversal (core banking's adjust): repeat with NGN 1,000 and reverse NGN 400. Expected: core banking shows the original
   reversed and a new repayment of NGN 600 with externalId CRMS-PI-..., dated as the original; the Repayments tab shows
   "Corrected repayments": 1,000.00, -400.00, net 600.00. Ask for a second reversal of 700: refused (only 600 left).
4. Interest correction: on a consumed interest posting (FT-005), ask for an interest correction of NGN 100. After four approvals,
   core banking holds a goodwill credit of 100 under the CRMS reference; check its journal against BOA's accounting rule.
5. Settled loan: on a test loan settled in core banking, reverse its last repayment. Expected: core banking reopens the loan; the
   facility goes back to Active and the correction's audit shows "FacilityReopened".
6. The register: raise a suspected duplicate on the test loan, assign it, add a PDF, propose (GM Finance), confirm (risk manager),
   close on the PDF (a third person). Download the PDF through its signed link.

```sql
-- One live reversal per original and revision, one per core banking transaction.
SELECT ActiveSlotKey, COUNT(*) FROM FinancialCorrectionRequests WHERE ActiveSlotKey IS NOT NULL GROUP BY ActiveSlotKey HAVING COUNT(*) > 1; -- none
SELECT ReversalSlot, COUNT(*) FROM FinancialPostingInstructions WHERE ReversalSlot IS NOT NULL GROUP BY ReversalSlot HAVING COUNT(*) > 1;   -- none
-- Every correction's trail, in order.
SELECT c.Reference, a.Sequence, a.Action, a.PreviousValue, a.NewValue, a.Actor, a.At FROM FinancialCorrectionRequests c
JOIN FinancialCorrectionAudits a ON a.CorrectionId = c.Id ORDER BY c.RequestedAt DESC, a.Sequence LIMIT 40;
```

Expected: no rows from the two "none" queries. Record the correction references in the register's LR-014 rows.

## HIST. Historical onboarding: discovered, reconstructed at the cutover, certified by four people, activated without posting (LR-015 HIST-001 to HIST-030, H-ACT, H-DUP, DOD-01 to DOD-13)

Needs on for RH-SHF: `ApprovalEngineEnabled`, `HistoricalFacilityOnboardingEnabled`; for step 7 also `ServicingPortalEventsEnabled`.
Needs the `HistoricalCutoverDate` servicing policy set by two people (Admin > Servicing Policy). Use a TEST loan booked in core
banking without the CRMS for an RH-SHF case's customer; no real historical financial posting is made (CRMSQA#19 §UAT).

1. `POST api/crms/historical-onboardings/discover` with the case's track and id. Expected: one onboarding,
   BookedInCoreBanking, Discovered, naming the loan; core banking's loan list unchanged.
2. `POST .../{id}/reconstruct`. Expected: snapshot 1 with the figures at the cutover; compare drawn, principal
   outstanding, interest and charges with the loan's transactions and summary in core banking; no exceptions, status
   ReadyForCertification. Reconstruct again: no snapshot 2.
3. `POST .../{id}/certification` as a Disbursement Officer, then `POST .../certifications/{certId}/decision` as IC maker,
   IC checker, FC maker and FC checker in turn. Try the IC maker again at the IC checker step: refused.
4. `POST .../{id}/activate`. Expected: the facility holds the loan, `OpeningBalanceStatus` Certified; core banking shows
   no new transaction and no new journal entry; activate again answers `alreadyActivated: true`.
5. Two hosts at once: run step 4's activate on two app instances against the same onboarding. Expected: one activation.
6. Post a repayment in core banking dated before the cutover, then `POST .../{id}/after-activation-check`. Expected: a
   HistoricalLateArrival exception that does not hold the loan.
7. `GET v1/historical/opening-balances?facId=...` with the portal key. Expected: CERTIFIED with the certified date; one
   FACILITY_OPENING_BALANCE_CERTIFIED callback.

```sql
SELECT Reference, Classification, Status, CbsLoanId, FacilityReference, CertificationReference, ActivatedAt
FROM HistoricalFacilityOnboardings ORDER BY UpdatedAt DESC LIMIT 5;

SELECT SnapshotVersion, CutoverDate, SourceWatermark, PrincipalOutstanding, PostedInterestOutstanding, ChargesOutstanding,
       OpeningTotal, ReconciliationStatus, SnapshotHash
FROM HistoricalFinancialSnapshots WHERE OnboardingId = '...' ORDER BY SnapshotVersion;

SELECT Reference, Status, IcApprovalReference, FcApprovalReference, LiveKey, CertifiedAt, ActivatedAt
FROM OpeningBalanceCertifications WHERE OnboardingId = '...';

-- Each loan, case, source record and live certification once.
SELECT CbsLoanId, COUNT(*) FROM HistoricalFacilityOnboardings WHERE CbsLoanId IS NOT NULL GROUP BY CbsLoanId HAVING COUNT(*) > 1;
SELECT SourceSystem, SourceRecordId, COUNT(*) FROM HistoricalSourceClaims GROUP BY SourceSystem, SourceRecordId HAVING COUNT(*) > 1;
SELECT LiveKey, COUNT(*) FROM OpeningBalanceCertifications WHERE LiveKey IS NOT NULL GROUP BY LiveKey HAVING COUNT(*) > 1;
```

Expected: no rows from the duplicate queries; the audit (`GET .../{id}/audit`) lists every step in order.

## FAC. FAC dashboard, statements and schedule documents: figures that add up, files that are masked and logged (LR-016 J-A to J-F, FAC-001 to FAC-030, MOD-1 to MOD-7, EXPORT, RECON16, SEC16, OB-4, OB-5, DOD-01 to DOD-12)

The tests prove the feed on the core banking simulator through the in-memory database. FAC checks the parts only TEST
can: the two new tables and the unique index on the portal's request id on real MySQL, a statement against the sandbox's
own transactions, the PDF and Excel files opened by a person, and the signed download links on the deployed API host.

**Before.** The Wave D migration applied (tables `FacStatements` and `FacDocumentAccessLog`, index
`IX_CreditFacilities_Track_BorrowerPartyId`). `ServicingReadBackEnabled` and `FacLoanStatementsEnabled` on for RH-SHF.
One booked TEST RH-SHF loan with at least one repayment, read back today (press **Refresh from core banking**).

1. **Switch off first.** With `FacLoanStatementsEnabled` still off: `GET /v1/fac-loans?facId=<FAC>` and
   `GET /v1/credit-profiles/{reference}/facility/summary?facId=<FAC>` answer 404 `not_enabled`; the Repayments tab shows
   no "FAC dashboard" card. Turn it on (two people).
2. **Portfolio and summary.** `GET /v1/fac-loans?facId=<FAC>`: one entry in `totals` per currency, the facility in
   `facilities`. `GET .../facility/summary?facId=<FAC>`: every balance figure equals core banking's loan summary for the
   loan; the loan account shows only its last four digits. Another FAC's id: 404.
3. **A statement from the sandbox.** `POST .../facility/statements` with `{ "facId", "requestId": "fac-uat-1", "from":
   "<disbursement date>", "to": "<today>", "requestedBy": "uat" }`. Expected: `outcome` ISSUED, every check passed,
   `closing.principal` equal to core banking's principal outstanding, one line per core banking transaction and per
   instalment due. Send the same body again: the same `reference` and `contentHash`. Send the same `requestId` with
   another `from`: 409.
4. **The files.** Open `downloads.pdf` and `downloads.xlsx` (with the X-Api-Key and `facId`). Expected: BOA heading and
   logo, borrower, facility, period, opening and closing positions, every line, reconciliation status, generated and
   data-as-of times; no full account number anywhere; in Excel, money as numbers and no cell evaluates as a formula.
   Edit one character of the `t` parameter, or swap `pdf` for `xlsx` in the address: 403. After four hours: 403.
5. **Logged.** On the Repayments tab, the Statements card lists the statement and its access log shows ISSUE, the two
   DOWNLOADs and the refused attempts, each with who asked.
6. **Withheld, never wrong.** On a loan with an open reconciliation exception (check C), produce a statement: WITHHELD,
   MISMATCH, no figures; its PDF link answers 400.
7. **The same request twice at once.** Send step 3's body with a new `requestId` twice in parallel (for example two
   `curl` in the background). Expected: one `FacStatements` row; both answers carry the same `reference`.
8. **Staff.** On the Repayments tab, produce a statement and a schedule document, open the PDF and Excel links (signed
   for the officer), and **Read again**: the same figures.

```sql
-- One statement per portal request id; every download logged.
SELECT PortalRequestId, COUNT(*) FROM FacStatements WHERE PortalRequestId IS NOT NULL GROUP BY PortalRequestId HAVING COUNT(*) > 1; -- none
SELECT Action, Outcome, Format, ActorId, StatementReference, Reason, At FROM FacDocumentAccessLog ORDER BY At DESC LIMIT 20;
```

## AB. Wave D on TEST: the migration, the switches and settings, the approval rules and the roles, the back-fills and the key ring (CRMS-LR-020 SW-5, SW-6, SW-9; LR-014 XLIFE, XEVID; LR-015 H-TBL, H1, HIST-001; LR-016 D16-1, EXPORT; LR-017 P-TBL, P-ROLES)

Run this first after the deploy that carries `LoanRepaymentWaveD1`. Every Wave D behaviour is behind a switch registered
off, so with nothing turned on the pages should behave exactly as before.

**Click-through.**
1. **Administration > Financial Controls**, tab **Switches**. **Historical facility onboarding**, **Financial reversals**,
   **Portfolio financial reporting** and **FAC loan dashboard and statements** read Off. Portfolio financial reporting
   offers no programme or product fields (it applies to the whole environment).
2. Admin A asks to turn **Financial reversals** on for RH-SHF; Admin A then tries to approve it (expected: refused, or no
   button); Admin B approves it. Turn it back off the same way at the end of check AD.
3. Tab **Servicing policy**: the exception SLA hours (24, 72, 168 by severity), the statement header ("Loan Statement"),
   footer and line limit (2,000), and the five portfolio settings (grace 0 days, due-date rule Calendar, geography basis,
   PAR eligibility, snapshot hour 06:00) each show version 1. `HistoricalCutoverDate` shows no value until two people set
   it (BOA decision H1).
4. **Admin > Approval Matrix**: the version in force (or the seeded default) routes Reversal, Adjustment and Historical
   opening certification through all four stages, and Correction cancellation to FC maker then FC checker.
5. **Admin > Users**, edit a test user. The role list offers **Programme Manager (portfolio)** and **Recovery Officer
   (portfolio)** (the gap found on 2026-12-08 is fixed: the list now comes from `AdminAssignableRoles`). Give a test user
   Programme Manager, save, open the user again and see it ticked; then take it off again (LR-017 P-ROLES).
6. The menu shows **Reversals and cancellations** and **Exception register** to posting
   roles, and the **Portfolio** section to its roles; with `FacLoanStatementsEnabled` off, the Repayments tab of an RH-SHF
   loan shows no FAC dashboard card.
7. With `FinancialReversalEnabled` on for RH-SHF (step 2), open an exception in the **Exception register**, add a PDF as
   evidence, then try an `.html` file (expected: refused, "Evidence is kept only as a PDF, PNG, JPEG, CSV, XLSX, DOCX or
   TXT file."). Click the PDF's link: the browser downloads it rather than showing it in the tab, and the response
   headers (browser developer tools, Network) carry `Content-Disposition: attachment` and `X-Content-Type-Options:
   nosniff`. The SQL below finds the access log row (LR-014 XEVID).
8. Signed links survive a restart (the key ring is in the database now). Open a loan's Repayments tab and copy a document
   link (or note a FAC document address the portal fetched); restart both containers (`docker compose restart`) and open
   the same link again within its 4 hours: it opens, not "link expired or invalid". `DataProtectionKeys` holds at least
   one row afterwards (SQL below).

**Before the deploy** (to prove the two back-fills in `LoanRepaymentWaveD1`), note these two counts:

```sql
-- Facilities linked to an existing core banking loan through the Wave B link. The column does not exist yet, so this
-- counts every linked facility; after the deploy the same facilities must read UnderCertification.
SELECT COUNT(DISTINCT f.Id) FROM CreditFacilities f
JOIN FacilityBookingAttempts a ON a.CreditFacilityId = f.Id AND a.Outcome = 'Linked';

-- Exceptions already resolved by two people or cleared by a read.
SELECT COUNT(*) FROM ServicingReconciliationExceptions WHERE Status IN ('Resolved','Cleared');
```

```sql
-- The migration ran (look for "Applying migration '20261208151228_LoanRepaymentWaveD1'" in the API log too).
SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '%LoanRepaymentWaveD1';

-- Back-fill 1 (LR-015, CRMSQA#19): every Linked facility is under certification; nothing else got a status.
SELECT f.OpeningBalanceStatus, COUNT(DISTINCT f.Id) FROM CreditFacilities f
JOIN FacilityBookingAttempts a ON a.CreditFacilityId = f.Id AND a.Outcome = 'Linked'
GROUP BY f.OpeningBalanceStatus;                                       -- one row: 'UnderCertification', the count noted before
SELECT COUNT(*) FROM CreditFacilities f WHERE f.OpeningBalanceStatus IS NOT NULL AND NOT EXISTS (
  SELECT 1 FROM FacilityBookingAttempts a WHERE a.CreditFacilityId = f.Id AND a.Outcome = 'Linked');   -- 0 at first

-- Back-fill 2 (LR-014 XLIFE): no resolved or cleared exception is left at the Open stage.
SELECT COUNT(*) FROM ServicingReconciliationExceptions WHERE Stage = 'Open' AND Status IN ('Resolved','Cleared');   -- 0
SELECT COUNT(*) FROM ServicingReconciliationExceptions WHERE Stage = 'Resolved';   -- the count noted before (at first)

-- The data-protection key ring (both hosts share it; one row or more once either host has signed anything).
SELECT Id, FriendlyName FROM DataProtectionKeys;

-- Exception evidence downloads are logged (after step 7).
SELECT UserName, EntityReference, AccessType, AccessedAt FROM DataAccessLogs
WHERE EntityType = 'FinancialExceptionEvidence' ORDER BY AccessedAt DESC LIMIT 5;

-- The 25 new tables exist (24 for Wave D, and DataProtectionKeys).
SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME IN (
  'FinancialCorrectionRequests','FinancialCorrectionAudits','FinancialExceptionEvidence',
  'HistoricalFacilityOnboardings','HistoricalOnboardingAudits','HistoricalFinancialSnapshots','HistoricalSourceAttributions',
  'HistoricalSourceClaims','OpeningBalanceCertifications','HistoricalEvidencePacks','HistoricalEvidenceRecords',
  'FacStatements','FacDocumentAccessLog',
  'PortfolioReportingSnapshots','PortfolioSnapshotTotals','PortfolioSnapshotChecks','FacilityRiskSnapshots',
  'PortfolioRecoverySnapshots','RecoveryCases','RecoveryCaseActions','PortfolioReportingAudits','PortfolioFacilityAttributes',
  'PortfolioExports','PortfolioAccessGrants','DataProtectionKeys') ORDER BY TABLE_NAME;            -- 25 rows

-- Existing register rows read as open unless already resolved or cleared (back-fill 2 above); no other new column holds a
-- value on an old row.
SELECT Stage, COUNT(*) FROM ServicingReconciliationExceptions GROUP BY Stage;     -- 'Open' and 'Resolved' only, at first
SELECT COUNT(*) FROM FinancialPostingInstructions WHERE ReversalSlot IS NOT NULL;               -- 0 at first
SELECT COUNT(*) FROM FinancialPostingInstructions WHERE StandingAmount IS NOT NULL;             -- 0 at first

-- Switches registered and off.
SELECT Name, IsOn, ProgrammeScope, ProductScope, PendingIsOn FROM FinancialSwitches
WHERE Name IN ('HistoricalFacilityOnboardingEnabled','FinancialReversalEnabled','PortfolioFinancialReportingEnabled',
               'FacLoanStatementsEnabled') ORDER BY Name;

-- The settings Wave D reads, latest version of each.
SELECT p.`Key`, p.Version, p.Status, p.ValueJson FROM ServicingPolicyVersions p
WHERE p.`Key` IN ('ExceptionSlaHours','HistoricalCutoverDate','StatementHeaderText','StatementFooterText','StatementMaxLines',
  'PortfolioGraceDays','PortfolioDueDateRule','PortfolioGeographyBasis','PortfolioParEligibility','PortfolioSnapshotHour')
ORDER BY p.`Key`, p.Version;

-- The two new roles.
SELECT Name FROM Roles WHERE Name IN ('ProgrammeManager','RecoveryOfficer');
```

Expected: one migration row; both back-fills as noted; 25 tables; the switches `IsOn = 0`; one version per key with the defaults above (no
`HistoricalCutoverDate` row until it is set); both roles. If a table or column name differs, read it with `SHOW COLUMNS`.
Two to three minutes after start-up the API log has no "Correction worker pass failed" or "Portfolio reporting pass failed"
line (the two new background services; each logs only when it does something or fails).

## AC. A reversal approved by four different people and read back from core banking (LR-014 REV-WF, REV-R002, REV-R003, REV-R004, RC-003, REV-003, REV-010, REV-027, REV-028, PERM-COR, DOD-03, DOD-07, DOD-08; LR-013 FT-007, CBS-019)

Needs check AB, `FinancialReversalEnabled` on for RH-SHF (two people), the posting switches on as in check O, and the
FT-007 account mapping approved (**Posting Account Mappings**). Use a TEST loan, never a borrower's. Six logins: the
officer who asks, four approvers holding one stage each (IC maker, IC checker, FC maker, FC checker), and an administrator.

1. Post a cash repayment of NGN 1,000 on the test loan as in check O and let it reach **Confirmed** on its posting page
   (**Posting queue**, open the posting).
2. On that posting page press **Ask to correct it**. Choose **Reverse it (whole or part)**, NGN 1,000, reason code
   **WrongAmount**, a reason, and attach a PDF. Press **Check against core banking** first: the page shows the original,
   pending (P) and what can still be reversed. Submit.
3. The asker opens **My approvals** and tries to approve their own request: refused, or no button. The administrator
   tries the same: refused, or no button (no administrator bypass).
4. The four approvers each open **My approvals** in their own browser and approve their stage, in order. One approver
   tries a second stage after deciding the first: refused.
5. Within a few minutes **Reversals and cancellations** shows the correction **Completed**. On its page press **Read back
   from core banking**: the original transaction reads reversed, once.
6. Read core banking yourself (read-only): `GET /loans/{loanId}?associations=transactions` on the sandbox. The repayment's
   transaction has `manuallyReversed: true`; there is no second reversal and no new transaction.
7. On the loan's **Repayments** tab the repayment shows under **Corrected repayments** as 1,000.00, -1,000.00, net 0.00,
   and the balance is back where it was before step 1. Press **Refresh from core banking**: no new reconciliation exception.

```sql
-- The correction, its approval and its posting.
SELECT Reference, Kind, Status, OriginalReference, RootCbsTransactionId, RequestedAmount, ApprovalReference,
       PostingReference, ConfirmedCbsReference, RequestedByUserId, CompletedAt
FROM FinancialCorrectionRequests ORDER BY RequestedAt DESC LIMIT 3;

-- Four decisions by four different people, none of them the requester.
SELECT d.Stage, d.Outcome, d.DeciderUserId, d.DeciderName, d.RoleUsed, d.DecidedAt, r.RequestedByUserId
FROM ApprovalDecisions d JOIN ApprovalRequests r ON r.Id = d.ApprovalRequestId
WHERE r.Reference = 'APR-...' ORDER BY d.DecidedAt;
SELECT COUNT(DISTINCT d.DeciderUserId) AS People, SUM(d.DeciderUserId = r.RequestedByUserId) AS SelfDecided
FROM ApprovalDecisions d JOIN ApprovalRequests r ON r.Id = d.ApprovalRequestId WHERE r.Reference = 'APR-...';

-- The reversal posting: confirmed by read-back, GL reconciled.
SELECT Reference, TransactionType, Status, ReconciliationStatus, ReversesCbsTransactionId, ReversalSlot, ExternalTransactionReference
FROM FinancialPostingInstructions WHERE Reference = '...';

-- The mirror keeps the original and marks it reversed once.
SELECT CbsTransactionId, TransactionType, Amount, IsReversed, FirstSeenAt FROM LoanFinancialEvents
WHERE CbsLoanId = ... ORDER BY CbsTransactionId DESC LIMIT 5;

-- The correction's trail in order.
SELECT a.Sequence, a.Action, a.PreviousValue, a.NewValue, a.Actor, a.At FROM FinancialCorrectionAudits a
JOIN FinancialCorrectionRequests c ON c.Id = a.CorrectionId WHERE c.Reference = '...' ORDER BY a.Sequence;
```

Expected: `People = 4`, `SelfDecided = 0`; the posting Confirmed and its GL reconciled; one mirror row for the original,
reversed; the audit runs Requested, approval, posting, Confirmed, Completed. Record the correction and approval references
in the LR-014 rows. If `IsReversed` or `FirstSeenAt` is named differently, read it with `SHOW COLUMNS FROM LoanFinancialEvents`.

## AD. Double reversal: two people at once, and a transaction already reversed (LR-014 REV-R005, REV-006, REV-007, CONC-COR, PARTIAL, BELONGS, REV-020, DOD-04, DOD-05, DOD-13; LR-013 CBS-020)

Core banking's undo has no double-reverse guard and does not check which loan a transaction belongs to; the CRMS's unique
keys are the only guard. This check proves them on real MySQL. Same set-up as check AC, on a new NGN 1,000 repayment.

1. **Two requests at once.** Two officers, each signed in to the API (Scalar, **Authorize** with their own token), prepare
   `POST /api/crms/corrections/reversals` for the same repayment (`facilityId`, `instructionId`, amount 600, reason code
   **DuplicatePosting**, evidence) with different `idempotencyKey` values, and send them together (two `curl` in the
   background, or two tabs pressed at the same moment). Expected: one is accepted; the other is refused because a
   reversal of that transaction is already open, or, if both fit (600 + 600 is more than 1,000, so they cannot), the second
   sees only 400 left. **Reversals and cancellations** lists one open reversal.
2. **The same key twice.** Send the accepted request again with its own `idempotencyKey`: the same correction comes back, no
   second row.
3. **Approve and run it.** Approve the open reversal through four people as in check AC. While it is between the last
   approval and **Completed**, restart the API container (`docker compose restart` on TEST). Expected after restart: one
   reversal in core banking (read back as in check AC step 6), the correction **Completed**, never a second undo.
4. **Already reversed.** Ask to reverse the remaining 400 of the transaction reversed in check AC: refused before anything
   is sent ("already reversed"). Ask to reverse a transaction id from another test loan against this facility
   (`cbsTransactionId` of the other loan): refused (it does not belong to this loan). Core banking shows no new transaction
   on either loan.
5. **Real-database tests.** On a machine with Docker (never the development laptop), run
   `CRMS_REALDB_TESTS=1 dotnet test CRMS.slnx --filter "FullyQualifiedName~ReversalRealDbTests"`. Expected: all four pass.

```sql
-- One live reversal per original transaction, one live reversal posting per core banking transaction.
SELECT ActiveSlotKey, COUNT(*) FROM FinancialCorrectionRequests WHERE ActiveSlotKey IS NOT NULL
GROUP BY ActiveSlotKey HAVING COUNT(*) > 1;                                                     -- none
SELECT ReversalSlot, COUNT(*) FROM FinancialPostingInstructions WHERE ReversalSlot IS NOT NULL
GROUP BY ReversalSlot HAVING COUNT(*) > 1;                                                       -- none
SELECT IdempotencyKey, COUNT(*) FROM FinancialCorrectionRequests GROUP BY IdempotencyKey HAVING COUNT(*) > 1; -- none

-- Never more reversed than the original, per transaction.
SELECT RootCbsTransactionId, MAX(OriginalAmount) AS Original, SUM(CASE WHEN Status = 'Completed' THEN RequestedAmount ELSE 0 END) AS Reversed
FROM FinancialCorrectionRequests WHERE Kind = 'Reversal' GROUP BY RootCbsTransactionId HAVING Reversed > Original; -- none

-- The guards themselves.
SHOW INDEX FROM FinancialCorrectionRequests WHERE Non_unique = 0;
SHOW INDEX FROM FinancialPostingInstructions WHERE Key_name LIKE '%ReversalSlot%';
```

Expected: no rows from the "none" queries; unique indexes on `Reference`, `IdempotencyKey`, `ActiveSlotKey`,
`ApprovalRequestId`, `PostingInstructionId` and `ReversalSlot`. Turn `FinancialReversalEnabled` off afterwards (two people).

## AE. A historical loan onboarded and certified, with no one approving their own work (LR-015 HFC-001, H-FLOW, H-CERT, H-MC, H-REC, H-ACT, HIST-001, HIST-021, HIST-022, HIST-024, DOD-08, DOD-11; LR-016 FAC-R009, FAC-015, FAC-016, OB-4; LR-017 PORT-017, DOD-07)

Check HIST walks every step through the API. This check is the people side: certification decided by different people,
then what the Repayments tab, the portal and the portfolio show before and after. There is no staff screen for onboarding;
the steps use `api/crms/historical-onboardings` in Scalar, each person with their own token.

**Before.** Check AB; `ApprovalEngineEnabled`, `HistoricalFacilityOnboardingEnabled`, `ServicingReadBackEnabled` and, for
steps 5 and 6, `FacLoanStatementsEnabled` and `PortfolioFinancialReportingEnabled` on (two people each).
`HistoricalCutoverDate` set by one administrator and approved by another (**Servicing policy**). A TEST loan booked in
core banking without the CRMS, for an RH-SHF case's customer.

1. Discover and reconstruct as in check HIST steps 1 and 2. On the loan's **Repayments** tab a banner says the opening
   balance is under certification; the portal's balance and facility reads carry `openingBalance` with `final: false`;
   a statement asked for now is WITHHELD with no figures.
2. A Disbursement Officer submits the certification (`POST .../{id}/certification`). The same officer then tries to decide
   it (`POST .../certifications/{certId}/decision`): refused. An administrator tries: refused.
3. Four other people decide it, one stage each: IC maker, IC checker, FC maker, FC checker. The IC maker tries the IC
   checker stage too: refused.
4. Activate (`POST .../{id}/activate`) as a fifth person. Activate again: `alreadyActivated: true`. Core banking shows no new
   transaction and no new journal entry for the loan (`GET /loans/{loanId}?associations=transactions`, `GET /journalentries?loanId=...`).
5. The **Repayments** tab banner now gives the date the opening balance was certified; the FAC dashboard card shows the certified
   opening; a statement from the cutover date to today is ISSUED and its opening equals the certified figures.
6. Take a portfolio snapshot (**Portfolio > Snapshots**, as a Risk Manager). Before step 4 the facility was held out as
   uncertified; after it, **Portfolio > Facilities** lists it with its outstanding principal equal to core banking's.

```sql
-- Requester, deciders and activator are all different people.
SELECT c.Reference, c.Status, c.RequestedByUserId, c.ApprovalReference, c.SnapshotHash, c.CutoverDate, c.OpeningTotal
FROM OpeningBalanceCertifications c ORDER BY c.CreatedAt DESC LIMIT 3;
SELECT d.Stage, d.Outcome, d.DeciderUserId, d.DeciderName, d.DecidedAt FROM ApprovalDecisions d
JOIN ApprovalRequests r ON r.Id = d.ApprovalRequestId WHERE r.Reference = 'APR-...' ORDER BY d.DecidedAt;
SELECT COUNT(DISTINCT d.DeciderUserId) AS People, SUM(d.DeciderUserId = r.RequestedByUserId) AS SelfDecided
FROM ApprovalDecisions d JOIN ApprovalRequests r ON r.Id = d.ApprovalRequestId WHERE r.Reference = 'APR-...';

-- The facility carries the certified opening once.
SELECT FacilityReference, CbsLoanId, OpeningBalanceStatus, OpeningBalanceCertifiedAt, OpeningBalanceCutoverDate, OpeningBalanceWatermark
FROM CreditFacilities WHERE CbsLoanId = ...;

-- The portfolio counted it only after certification.
SELECT s.AsOfDate, s.RestatementVersion, f.OpeningStatus, f.ExposureStatus, f.OutstandingPrincipal
FROM FacilityRiskSnapshots f JOIN PortfolioReportingSnapshots s ON s.Id = f.PortfolioSnapshotId
WHERE f.FacilityId = '...' ORDER BY s.AsOfDate, s.RestatementVersion;
```

Expected: `People = 4`, `SelfDecided = 0`, the requester and activator not among the deciders; `OpeningBalanceStatus`
Certified with the cutover and watermark; the snapshot after activation shows the facility certified and included.

## AF. FAC statement files: download through signed links, and masking (LR-016 MOD-6, FAC-017, FAC-018, FAC-022, FAC-030, EXPORT, SEC16, DOD-10; LR-017 DOD-12)

Check FAC step 4 opens the files once. This check is the full download and masking pass, for the portal's links and the
staff links, and for the portfolio export, which uses the same kind of signed link.

**Before.** Check FAC steps 1 to 3 done, so the test loan has one ISSUED statement. Note the loan's full core banking
account number, the borrower's BVN and phone number from the case (TEST data only).

1. **Portal link, PDF.** From the statement's `downloads.pdf` (with the X-Api-Key and `facId`), save the PDF. Open it:
   BOA heading and logo, period, opening and closing, every line, reconciliation status, generated and data-as-of times.
   Search the PDF text for the full account number, the BVN and the phone number: none found; the account shows as its
   last four characters behind stars.
2. **Portal link, Excel.** Save `downloads.xlsx` and open it. Money cells are numbers (right-aligned, they sum); dates
   are in one format; the same identifiers are masked. In a text cell whose value starts with `=`, `+`, `-` or `@` (for
   example a narration), the cell shows the text with a leading apostrophe and does not calculate.
3. **Tampered links.** Change one character of the `t` parameter: 403. Ask for `xlsx` with the PDF's token: 403. Use
   another FAC's `facId`: 404. Wait four hours and reuse the first link: 403. Restart the API container and reuse a fresh
   link: if it now answers 403, the data-protection keys are not kept across restarts; produce the document again and note
   it (the integrator's notes).
4. **Staff links.** On the loan's **Repayments** tab, card **Statements and schedule documents**, open **PDF** and
   **Excel** for the same statement: the same figures and the same masking. Copy the PDF link into a private window where
   no one is signed in: it still opens for four hours (the link is the credential), and its address names the officer.
   Change the user id in the address: 403.
5. **Logged.** Every download and every refusal above is in the access log with who asked.
6. **Portfolio export.** As a Risk Manager, **Portfolio > Exports**, request an Excel export of **Facilities**. When ready,
   download it through its link: borrower identifiers masked as above, money as numbers, no formula cells. The link opened
   with its user id changed in the address: refused.

```sql
SELECT Action, Outcome, Audience, Format, ActorId, ActorName, StatementReference, Reason, ByteCount, At
FROM FacDocumentAccessLog ORDER BY At DESC LIMIT 30;
SELECT Reference, Status, RequestedByUserId, RequestedAt FROM PortfolioExports ORDER BY RequestedAt DESC LIMIT 5;
SELECT ActorUserId, Action, ReportReference, Timestamp FROM PortfolioReportingAudits ORDER BY Timestamp DESC LIMIT 10;
```

Expected: one DOWNLOAD row per file opened and one refused row per tampered link; the export and its download in the
portfolio audit. Nothing in either file shows an identifier in full.

## AG. Portfolio dashboards against core banking (LR-017 EXP-001 to EXP-008, P-DPD, P-PAR, P-MOD-A to P-MOD-I, P-SNAP, P-RECON, P-FEED, P-ROLES, PORT-005, PORT-007, PORT-011, PORT-027, DOD-06, DOD-10, DOD-13; LR-004 BR-009)

The tests prove the arithmetic on figures written as the read-back holds them. This check compares the pages with core
banking itself, and times them.

**Before.** Check AB; `ServicingReadBackEnabled` and `PortfolioFinancialReportingEnabled` on (two people). At least three
booked TEST loans read back today (**Refresh from core banking** on each): one current, one with an instalment past due
(back-dated on the sandbox), one with a partial repayment. A Risk Manager login, a SystemAdmin, and, if the role can be
given (check AB step 5), a Programme Manager granted RH-SHF only (**Portfolio > Portfolio access**, granted by a Risk
Manager, never by themselves).

1. **A snapshot.** As the Risk Manager, **Portfolio > Snapshots**, take a snapshot. It completes with its checks passed
   (or lists which failed). Take another for the same day: refused or answered with the same snapshot; a restatement needs
   a reason and gets version 2.
2. **Exposure.** **Executive overview** and **Programme exposure**: for each test loan, **Facilities** shows outstanding
   principal, interest and charges equal to core banking's loan summary (`GET /loans/{loanId}` `summary`), and the totals
   equal the sum of the facilities, per currency. A figure core banking could not give reads "not available", never 0.00.
3. **Arrears.** **Arrears ageing**: the past-due loan's days past due equals core banking's `summary.daysInArrears` (or the
   schedule's oldest unpaid due date to today, with grace 0); it sits in the right bucket and counts in PAR (DPD greater
   than n). A loan inside its grace is due, not overdue (BR-009).
4. **Repayment and reversal.** Post a partial repayment on the past-due loan (check O), read it back, take a restatement:
   outstanding and DPD follow core banking's allocation (PORT-005, PORT-011). Reverse it (check AC), read back, restate:
   the figures return to what they were (PORT-007, DOD-06).
5. **Who sees what.** The Programme Manager, if one could be set up, sees RH-SHF only; the SystemAdmin sees the Portfolio menu but no figures, and
   cannot grant themselves access. **Reconciliation exceptions** lists the register's open items for the facilities in scope.
6. **Timing.** With the TEST data as it is, time **Executive overview**, **Arrears ageing** and **Facilities** (first load
   after sign-in, three times each). Record the times in #21 against DOD-13; staging-sized data and BOA's UAT are still
   needed before DOD-13 can pass.

```sql
-- Each facility once per snapshot, and the snapshot against the projection the CRMS read from core banking.
SELECT AsOfDate, RestatementVersion, COUNT(*) FROM PortfolioReportingSnapshots GROUP BY AsOfDate, RestatementVersion HAVING COUNT(*) > 1; -- none
SELECT f.FacilityReference, f.OutstandingPrincipal, p.OutstandingPrincipal AS FromCoreBanking, f.DaysPastDue, p.DaysInArrears,
       f.ArrearsBucket, f.InGrace, f.OpeningStatus, f.ExposureStatus
FROM FacilityRiskSnapshots f
JOIN PortfolioReportingSnapshots s ON s.Id = f.PortfolioSnapshotId
LEFT JOIN LoanBalanceProjections p ON p.FacilityId = f.FacilityId
WHERE s.Id = (SELECT Id FROM PortfolioReportingSnapshots ORDER BY ExtractedAt DESC LIMIT 1);

-- Totals per currency against the sum of the facilities.
SELECT t.Currency, t.* FROM PortfolioSnapshotTotals t
WHERE t.PortfolioSnapshotId = (SELECT Id FROM PortfolioReportingSnapshots ORDER BY ExtractedAt DESC LIMIT 1);
SELECT Currency, SUM(OutstandingPrincipal) FROM FacilityRiskSnapshots
WHERE PortfolioSnapshotId = (SELECT Id FROM PortfolioReportingSnapshots ORDER BY ExtractedAt DESC LIMIT 1) GROUP BY Currency;

-- The snapshot's own checks, and the portal attribute feed once per message.
SELECT Name, Against, Expected, Actual, Status, Detail FROM PortfolioSnapshotChecks
WHERE PortfolioSnapshotId = (SELECT Id FROM PortfolioReportingSnapshots ORDER BY ExtractedAt DESC LIMIT 1);
SELECT Source, MessageId, COUNT(*) FROM PortfolioFacilityAttributes GROUP BY Source, MessageId HAVING COUNT(*) > 1;           -- none
```

Expected: every snapshot figure equal to the projection's (which is core banking's) and to the sandbox's own summary
read in step 2; DPD within a day of `DaysInArrears` (a difference is the grace or business-day setting, recorded in #21);
totals equal the sums; every snapshot check `Passed`, or a failed one names what it compared.

## INT18. Canonical borrower links and the #1 to #4 contract on TEST (LR-018 INT-001 to INT-004, INT-006, INT-022, INT-025, INT-027, INT-028, L18-RISK4, L18-DB)

The real-MySQL tests `IntegrationRealDbTests` (INT-027, INT-028) do not run without Docker; this is the same check by hand.

1. **Migration.** After the combined migration, confirm the table and its two unique indexes:
   `SHOW INDEX FROM BorrowerPartyLinks;` lists unique `(SourceSystem, ExternalPartyId)` and unique `(SourceSystem, CbsClientId)`.
   `CanonicalBorrowerLinks` is listed under Admin > Financial Controls > Integration and canonical identifiers, **Off**.
2. **Contract off (as production runs).** With every financial switch off, take an RH-SHF case through offer, acceptance and
   booking on TEST, and record each update in Workflow > Portal updates: event id, type, state version, HTTP answer. Ask the
   portal team to read their staging inbound log for the same event ids (body SHA-256, verdict). Expected: each update once,
   the same event id on any retry, state versions rising, `verified` on every staging entry; DECIDED carries no `loanNumber`.
3. **Contract on.** Turn on the repayment contract switches for RH-SHF only (two people), repeat step 2 on a fresh case.
   Expected: the same updates with the same fields, plus `FACILITY_BOOKED` (schema version 1) and `decision.loanNumber` /
   `decision.disbursementDate` on DECIDED. Party-exposure lookups for the case's FAC account give the same answer as in step 2.
4. **Links.** Turn on `CanonicalBorrowerLinks` for RHSHF (two people). Run Admin > Servicing reconciliation, or
   `POST /api/crms/canonical-references/link-borrowers` as a risk manager. Then, in two sessions at once, run the same call
   twice. Expected: one `BorrowerPartyLinks` row per booked FAC, none twice.

```sql
SELECT SourceSystem, ExternalPartyId, COUNT(*) FROM BorrowerPartyLinks GROUP BY SourceSystem, ExternalPartyId HAVING COUNT(*) > 1; -- none
SELECT SourceSystem, CbsClientId, COUNT(*) FROM BorrowerPartyLinks GROUP BY SourceSystem, CbsClientId HAVING COUNT(*) > 1;         -- none
-- Facilities whose FAC and client disagree with the link: each must have an open BorrowerIdentityConflict.
SELECT f.FacilityReference, f.BorrowerPartyId, f.CbsClientId, l.CbsClientId AS LinkedClient, x.Status
FROM CreditFacilities f
JOIN BorrowerPartyLinks l ON l.SourceSystem = 'RHSHF_PORTAL' AND l.ExternalPartyId = LOWER(f.BorrowerPartyId)
LEFT JOIN ServicingReconciliationExceptions x ON x.FacilityId = f.Id AND x.ExceptionType = 'BorrowerIdentityConflict'
WHERE f.Track = 'Rhshf' AND f.CbsClientId <> l.CbsClientId;
```

5. **Turn it off again** (two people) and run the reconciliation once more: no new link or exception is written.

## CPF. Cooperative Production Financing on TEST: the onion product, one booking, the races (LR-019 CPF-005, CPF-006, CPF-007, CPF-ONION, ADP-004, ADP-005, ADP-015, ADP-016, ADP-023, ADP-028, ADP-029, A19-TBL, DOD-04, DOD-06, DOD-13)

Before: the migration that adds the `Programme*` tables is applied, and on TEST only, two people switch on for programme CPF:
CpfRepaymentAdapterEnabled, ApprovalEngineEnabled, FacilityBookingMakerChecker (and ServicingPortalEventsEnabled to see the updates).
Nothing here touches production; no real disbursement is authorised by this check.

1. **The onion product (CPF-ONION, ADP-004, ADP-005, CPF-006, CPF-007).** In the core banking sandbox, set up (or confirm) a loan product
   with 6 monthly repayments, grace on principal 4 and grace on interest 4. Link it to a CRMS loan product; propose policy `CPF-ONION`
   (tenor 6, grace 4/4, harvest months 4 to 6, balloon, CASH_OWN_ACCOUNT and CASH_COLLECTION_ACCOUNT) as one risk manager, approve as
   another. On an approved application, **Schedule** on the facility row must read "Indicative: core banking's calculation", show nothing
   due in months 1 to 4 and all principal in months 5 and 6, and say the product gives the policy's shape. Record the schedule in #23.
2. **One booking (CPF-005, DOD-04).** Send a test cooperative and application through `v1/programmes/cpf` (Scalar), verify the
   cooperative by two credit officers, raise and approve the credit decision (credit officer, FC maker, FC checker), raise the booking
   request (disbursement officer), approve it (GM Finance), **Book**. Expect one sandbox loan with externalId equal to the facility
   reference, the mapping Booked, and PROGRAMME_FACILITY_BOOKED queued for the test callback.
3. **Timeout (ADP-023, ADP-028).** Repeat 2 with the sandbox made slow for the disburse step (or the network cut after the call), then
   **Read back**: the same loan, never a second.
4. **The races (ADP-015, ADP-016, ADP-029, DOD-13).** With Docker available locally, run
   `CRMS_REALDB_TESTS=1 dotnet test tests/CRMS.Infrastructure.Tests --filter "FullyQualifiedName~ProgrammeAdapterRealDbTests"`; or on TEST
   send the same application twice at once (two Scalar tabs) and check:

```sql
SELECT ProgrammeCode, SourceApplicationId, COUNT(*) FROM ProgrammeFinancingApplications GROUP BY ProgrammeCode, SourceApplicationId HAVING COUNT(*) > 1; -- none
SELECT ProgrammeCode, RegistrationNumber, COUNT(*) FROM ProgrammeParticipants WHERE ParticipantType = 'Cooperative' GROUP BY ProgrammeCode, RegistrationNumber HAVING COUNT(*) > 1; -- none
SELECT ApplicationId, ParticipantId, IsUmbrella, COUNT(*) FROM ProgrammeFacilityMappings GROUP BY ApplicationId, ParticipantId, IsUmbrella HAVING COUNT(*) > 1; -- none
SELECT SourceId, COUNT(*) FROM CreditFacilities WHERE Track = 'Cpf' GROUP BY SourceId HAVING COUNT(*) > 1;                    -- none
```

## NAP. NAPEIFP energy financing on TEST: the ESP's booking, the subsidy treatment and the races (LR-019 NAP-006, NAP-007, NAP-008, NAP-010, ADP-013, ADP-014, ADP-023, ADP-029, SLICE-B, DOD-08, DOD-13)

Before: the migration that adds `ProgrammeAssets`, `ProgrammeSubsidies` and `ProgrammeSubsidyEntries` (and the new policy and attribution
columns) is applied, and on TEST only, two people switch on for programme NAPEIFP: NapeifpRepaymentAdapterEnabled, ApprovalEngineEnabled,
FacilityBookingMakerChecker. The setting NapeifpInstallationEvidenceDays is seeded at 90. Nothing here touches production; no real
disbursement or subsidy payment is authorised by this check (issue #23 section 19).

1. **The ESP product and one booking (NAP-006, NAP-007, ADP-008).** In the core banking sandbox, set up (or confirm) an asset financing
   product (for example 12 monthly repayments) and link it to a CRMS loan product. On NAPEIFP > Product policies propose a policy
   (structure Esp, channels BANK_TRANSFER and VIRTUAL_ACCOUNT, subsidy cap 60, rule "Hold apart from the loan") as one risk manager and
   approve it as another. On ESPs and farmers record a test ESP with an accreditation number and a sandbox BOA account; verify it by two
   credit officers; record two farmers. Record the ESP's application, raise and approve the credit decision (credit officer, FC maker,
   FC checker), record one solar kit by serial, raise the booking request (disbursement officer), approve it (GM Finance), **Book**.
   Expect one sandbox loan for the ESP's client with externalId equal to the facility reference and no loan for any farmer. **Schedule**
   must read "Indicative: core banking's calculation".
2. **Timeout (ADP-023).** Repeat the booking with the sandbox slowed for the disburse step, then **Read back**: the same loan, never a second.
3. **Virtual account (ADP-014, NAP-010).** Finance proposes and approves (two people) a virtual account under the test collection account,
   programme NAPEIFP, naming the ESP's facility; link it to the kit on the application page. Import a statement line paid into that virtual
   account (Cash > Statements). The line must match the ESP's facility by virtual account; **Attribute virtual-account collections** must
   attribute it once to the kit and its farmer.
4. **Subsidy held apart (NAP-008, ADP-012).** Record the kit's entitlement, KPI, installation, claim and a receipt, each confirmed by a second
   person. The ESP's loan balance in the sandbox must not change; **Ask to apply to principal** must be refused under the "hold apart" rule.
5. **Subsidy treatment (ADP-013, DOD-08), only if BOA has approved the rule for the pilot.** Approve a policy version with the rule "Confirmed
   receipts may be applied to principal", have Finance approve an FT-008 account mapping for NAPEIFP with BOA's REA payment type, and ask to
   apply part of a confirmed receipt. Four different people approve it (IC maker, IC checker, FC maker, FC checker; the requester none);
   **Follow the treatment** must post one goodwill credit for exactly that amount, read back as Confirmed, and the subsidy ledger shows it
   applied. Record the sandbox transaction in #23. Without BOA's approval of the rule this step is not run (DOD-08 stays BOA's).
6. **The races (ADP-029, DOD-13).** With Docker available locally, run
   `CRMS_REALDB_TESTS=1 dotnet test tests/CRMS.Infrastructure.Tests --filter "FullyQualifiedName~NapeifpRealDbTests"`; or on TEST record the
   same serial in two tabs at once and confirm two receipts with one bank reference at once, then check:

```sql
SELECT ProgrammeCode, AssetType, SerialNumber, COUNT(*) FROM ProgrammeAssets GROUP BY ProgrammeCode, AssetType, SerialNumber HAVING COUNT(*) > 1; -- none
SELECT VirtualAccountNumber, COUNT(*) FROM ProgrammeAssets WHERE VirtualAccountNumber IS NOT NULL GROUP BY VirtualAccountNumber HAVING COUNT(*) > 1; -- none
SELECT AssetId, COUNT(*) FROM ProgrammeSubsidies GROUP BY AssetId HAVING COUNT(*) > 1;                                                        -- none
SELECT ReceiptKey, COUNT(*) FROM ProgrammeSubsidyEntries WHERE ReceiptKey IS NOT NULL GROUP BY ReceiptKey HAVING COUNT(*) > 1;               -- none
SELECT SourceId, COUNT(*) FROM CreditFacilities WHERE Track = 'Napeifp' GROUP BY SourceId HAVING COUNT(*) > 1;                               -- none
SELECT COUNT(*) FROM CreditFacilities WHERE Track = 'Napeifp' AND BorrowerType <> 'Esp';                                                   -- 0
```

## AH. Release controls: activation phases, shadow, pilot and the G8 guard (LR-020 PHASES, SW-AUDIT, DOD-16, UAT-033 to UAT-035, MIGCTL)

**Before.** The Wave E migration applied (it adds `ReleaseGates`, `ReleaseGateCriteria`, `ReleaseGateSignatories`,
`ReleaseGateEvents`, `ReleaseTestRuns`, `ReleaseEvidenceRecords`, `ShadowPostingRecords`, and the phase, scope and limit
columns on `FinancialSwitches` and `FinancialSwitchChanges`, all nullable). TEST names itself TEST and turns the release guard
off (`Servicing__EnvironmentName=TEST` and `Servicing__ReleaseControls__Production=false` in `/opt/crms/.env`, written by the
deploy), so the G8 guard does not act there; each app logs "Release guard OFF" at startup (check AQ).

1. **Nothing changed with no phase.** Admin > Financial Controls: every switch reads as before; the switches that were on
   show phase General. `SELECT Name, IsOn, Phase FROM FinancialSwitches WHERE IsOn = 1;` gives `Phase` NULL for each.
2. **Shadow.** Turn `CashRepaymentPostingEnabled` on in phase 1 Shadow for RHSHF (two people), with the other posting
   switches on. Match and approve one collection-account receipt for a TEST loan. Expected: the posting is refused with
   "Shadow mode"; nothing in the posting queue; one row in `ShadowPostingRecords`; no call in the core banking sandbox.
   Post the same amount in the sandbox by teller, then Certification > Shadow comparison > Compare now: Matched.
3. **Pilot.** Phase 2 Pilot for RHSHF limited to one TEST facility reference, largest posting N150,000, one a day. A posting
   for another facility, one above the limit, and a second one the same day are each refused; the first one in scope posts.
4. **Deactivation.** With a posting queued, turn cash posting off: the posting stays Queued, nothing is sent (UAT-035).
5. **G8 guard on a production-like host.** On a developer machine pointed at a copy of the TEST database, leave
   `Servicing:ReleaseControls:Production` unset (the guard is on unless it is set to false): asking for cash posting in
   phase 2 is refused until G8 is signed for the programme; phase 1 is allowed; turning off is allowed.
6. **History.** `SELECT SwitchName, Action, Phase, BranchScope, FacilityScope, MaxAmountPerPosting, MaxPostingsPerDay, ActorName,
   RequestedByUserId FROM FinancialSwitchChanges ORDER BY OccurredAt DESC LIMIT 20;` shows each request and approval with its
   phase and scope (SW-AUDIT).

```sql
SELECT SourceSystem, SourceTransactionId, TransactionType, COUNT(*) FROM ShadowPostingRecords
GROUP BY SourceSystem, SourceTransactionId, TransactionType HAVING COUNT(*) > 1;     -- none
SHOW INDEX FROM ShadowPostingRecords;                                                  -- the unique source index
SHOW INDEX FROM ReleaseGates;                                                          -- unique Code, Programme, Environment
```

## AI. Certification pages: gates signed by two people, the evidence register (LR-020 GATE-G1 to G8, EVREG)

1. Certification > Release gates: open the gates for RHSHF. Eight gates, each Open with its criteria.
2. On G1, mark every criterion Met with an evidence reference (try one without: refused). Put it forward as a risk manager.
   In Approvals the request needs the IC checker and the FC checker; try deciding it as the risk manager and as a system
   administrator (both refused). Decide it as two other people, then press "Record the sign-off": Signed, with the signers.
3. Change a criterion on a gate that is awaiting sign-off: it goes back to Open, and its old approval cannot be recorded.
4. On a developer machine run `pwsh scripts/run-release-suites.ps1 -Suite FinancialActivationGate -Environment UAT`; import
   the bundle on Certification > Evidence register. Import it again: "already imported". Review it as a second person.
   "Check fingerprint" says the file still has its fingerprint.

```sql
SELECT ArtefactSha256, COUNT(*) FROM ReleaseTestRuns GROUP BY ArtefactSha256 HAVING COUNT(*) > 1;               -- none
SELECT Code, Programme, Environment, Status, SignedBy, SignedFingerprint FROM ReleaseGates ORDER BY Programme, Code;
```

## AJ. Wave E on TEST: the migration, the switches, the settings and the approval rules (LR-020 MIGCTL, SW-7, SW-8, DOD-16; LR-018 L18-DB, L18-SWITCH; LR-019 A19-TBL, CPF-CFG, SLICE-A, SLICE-B)

Run this first after the deploy that carries `20261209150359_LoanRepaymentWaveE1`. Every Wave E behaviour is behind a
switch registered off, so with nothing turned on every page, portal update and party-exposure answer must be what it was
before the deploy. The migration only adds: 19 new tables and 15 nullable columns on `FinancialSwitches` and
`FinancialSwitchChanges`, with no back-fill.

**Before the deploy**, note these counts (they must not change):

```sql
SELECT COUNT(*) FROM FinancialSwitches;                         -- 51 after the deploy if CanonicalBorrowerLinks is new to TEST
SELECT COUNT(*) FROM FinancialSwitches WHERE IsOn = 1;          -- the switches already on
SELECT COUNT(*) FROM FinancialSwitchChanges;
SELECT COUNT(*) FROM CreditFacilities;
SELECT COUNT(*) FROM ServicingPortalEvents;
```

**Click-through.**
1. **Administration > Financial Controls**, tab **Switches**. The group **Integration and canonical identifiers** lists
   **Canonical borrower links** Off. **CPF repayment adapter** and **NAPEIFP repayment adapter** read Off. Every switch
   that was on before the deploy is still on, with the same programme and product scope; its new phase column shows
   General (or nothing) and no pilot scope or limit.
2. Same page, tab **Servicing policy**: **CPF legal borrower** shows `Cooperative`, **NAPEIFP legal borrower** `Esp`, and
   `NapeifpInstallationEvidenceDays` 90, each version 1.
3. **Admin > Approval Matrix**: the version in force (or the seeded default) lists **Programme credit approval** (FC maker,
   FC checker), **Programme subsidy treatment** (all four stages), **Signing off a release gate** (IC checker, FC checker)
   and **Signing off production activation (gate G8)** (all four stages). No existing rule changed.
4. The menu shows the **CPF** section (CPF applications, Cooperatives and members, CPF product policies), the **NAPEIFP**
   section (NAPEIFP applications, ESPs and farmers, NAPEIFP product policies, Lease-to-own report) and **Release gates**,
   **Evidence register** and **Shadow comparison** to their roles. Each page opens and shows an empty list.
5. Admin > Financial Controls says whether the release guard is active on this host. TEST must show **no** "The release guard
   is active" note: the TEST server runs as ASPNETCORE_ENVIRONMENT=Production, so the deploy names it TEST and turns the guard
   off (check AQ step 2 reads the startup line).

```sql
-- The migration ran (and "Applying migration '20261209150359_LoanRepaymentWaveE1'" is in the API log).
SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '%LoanRepaymentWaveE1';

-- The 19 new tables.
SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME IN (
  'BorrowerPartyLinks',
  'ProgrammeParticipants','ProgrammeProductPolicies','ProgrammeFinancingApplications','ProgrammeMemberAllocations',
  'ProgrammeGuaranteeReferences','ProgrammeFacilityMappings','ProgrammeIntegrationAudits','ProgrammeRepaymentAttributions',
  'ProgrammeAssets','ProgrammeSubsidies','ProgrammeSubsidyEntries',
  'ReleaseGates','ReleaseGateCriteria','ReleaseGateSignatories','ReleaseGateEvents','ReleaseTestRuns',
  'ReleaseEvidenceRecords','ShadowPostingRecords') ORDER BY TABLE_NAME;                       -- 19 rows

-- The new columns are on existing rows and empty.
SELECT COUNT(*) FROM FinancialSwitches WHERE Phase IS NOT NULL OR BranchScope IS NOT NULL OR FacilityScope IS NOT NULL
  OR MaxAmountPerPosting IS NOT NULL OR MaxPostingsPerDay IS NOT NULL OR PendingPhase IS NOT NULL;         -- 0 at first
SELECT COUNT(*) FROM FinancialSwitchChanges WHERE Phase IS NOT NULL OR BranchScope IS NOT NULL OR FacilityScope IS NOT NULL
  OR MaxAmountPerPosting IS NOT NULL OR MaxPostingsPerDay IS NOT NULL;                                      -- 0 at first

-- The Wave E switches are registered and off.
SELECT Name, IsOn, ProgrammeScope, Phase, PendingIsOn FROM FinancialSwitches
WHERE Name IN ('CanonicalBorrowerLinks','CpfRepaymentAdapterEnabled','NapeifpRepaymentAdapterEnabled') ORDER BY Name;   -- IsOn 0

-- Nothing was written by the deploy into the new tables (the gates appear only when someone opens Release gates).
SELECT (SELECT COUNT(*) FROM BorrowerPartyLinks) AS links, (SELECT COUNT(*) FROM ProgrammeParticipants) AS participants,
       (SELECT COUNT(*) FROM ProgrammeFacilityMappings) AS mappings, (SELECT COUNT(*) FROM ShadowPostingRecords) AS shadow; -- 0, 0, 0, 0

-- No facility on the new tracks, and the counts noted before are unchanged.
SELECT Track, COUNT(*) FROM CreditFacilities GROUP BY Track;                                 -- no 'Cpf' or 'Napeifp' row
SELECT COUNT(*) FROM FinancialSwitches WHERE IsOn = 1;                                       -- as noted

-- The Wave E settings, latest version of each.
SELECT p.`Key`, p.Version, p.Status, p.ValueJson FROM ServicingPolicyVersions p
WHERE p.`Key` IN ('CpfBorrower','NapeifpBorrower','NapeifpInstallationEvidenceDays') ORDER BY p.`Key`, p.Version;

-- The new unique indexes are in place (spot check).
SHOW INDEX FROM BorrowerPartyLinks;           -- unique (SourceSystem, ExternalPartyId), unique (SourceSystem, CbsClientId)
SHOW INDEX FROM ProgrammeFacilityMappings;    -- unique (ApplicationId, ParticipantId, IsUmbrella), FacilityReference, FacilityId
SHOW INDEX FROM ProgrammeAssets;              -- unique (ProgrammeCode, AssetType, SerialNumber), VirtualAccountNumber
```

Expected: one migration row; 19 tables; the new columns empty on every old row; the three switches off; one version per
setting; nothing in the new tables. If a column name differs, read it with `SHOW COLUMNS`. Two to three minutes after
start-up the API log has no "Shadow comparison pass failed" line (the new background service logs only when it does
something or fails).

## AK. CRMSQA #1 to #4 after the Wave E deploy, with the repayment contract off and then on (LR-018 INT-001 to INT-004, INT-025, DOD-05, DOD-13, L18-RISK4, L18-UAT; LR-019 ADP-026, ADP-027, DOD-12; LR-020 DOD-02, UAT-025)

The automated regression (`Lr018ContractRegressionTests`, contract off and on) passes on the branch. This repeats it on TEST
with the real portal, because the portal's half (its staging inbound log and its `CrmsUseCreditStatusContract` setting)
can only be seen there. Check INT18 steps 2 and 3 hold the details of the event comparison; this check adds #1, #3 and #4
and runs the whole set once per contract state.

**Contract off (as production runs).** Every financial switch off on TEST (AJ step 1 shows it), and the portal's
`CrmsUseCreditStatusContract` off on staging.
1. **#1 status sync.** Take a fresh RH-SHF test case from submission to a credit decision. Workflow > Portal updates (or
   the SQL below) shows one update per status change, in order, each with the same event id on any retry. The FAC gets the
   decision email from the portal, not from the CRMS.
2. **#2 offer.** Issue the offer for that case, have the FAC accept it on the portal, and book it (Disbursement Officer asks,
   GM Finance approves). The offer's itemised EOP lines and the supplier fulfilment authorisation are what the portal shows;
   DECIDED carries no `loanNumber`; no `FACILITY_BOOKED` is sent.
3. **#3 portal changes.** On the portal, the case's status page shows each step from 1 and 2 and the stored offer terms.
   The portal team confirms each event id in their staging inbound log as `verified`.
4. **#4 Farmer 360.** As a partner key, `POST /api/v1/party-exposure/lookup` for the FAC's BVN and for its NUBAN. Note the
   answer (exposure, loans, status) for the same identifiers used before the deploy, if a note exists.

**Contract on.** Two people turn on the repayment contract switches for RHSHF only (ServicingPortalEventsEnabled and the
others `ContractSwitchRegister` lists as additive), and the portal team turns `CrmsUseCreditStatusContract` on on staging.

5. Repeat steps 1 to 4 with a second fresh case. Expected: the same updates with the same fields as before, plus
   `FACILITY_BOOKED` (schema version 1) after booking and `decision.loanNumber` and `decision.disbursementDate` on DECIDED.
   Every update carries `programme` RHSHF and `participantType` FAC. #4 answers for the first case exactly as in step 4;
   for the second case it adds the booked loan once.
6. Turn everything back off (two people each), and the portal its setting. Send one more status change on the first case:
   it goes out in the contract-off shape again.

```sql
-- Updates per case, in order (pick the two test cases' credit profile ids).
SELECT e.RhshfCreditProfileId, e.EventType, e.Family, e.FamilyVersion, e.EventId, e.OccurredAt,
       a.AttemptNumber, a.ResponseStatusCode, a.Succeeded
FROM ServicingPortalEvents e
LEFT JOIN RhshfCallbackAttempts a ON a.ServicingPortalEventId = e.Id
WHERE e.RhshfCreditProfileId IN ('<case 1 id>','<case 2 id>') ORDER BY e.RhshfCreditProfileId, e.OccurredAt, a.AttemptNumber;

-- No update was written twice for one change.
SELECT DedupKey, COUNT(*) FROM ServicingPortalEvents GROUP BY DedupKey HAVING COUNT(*) > 1;           -- none

-- Booked once, on the RH-SHF track.
SELECT FacilityReference, Track, Status, CbsLoanId, BorrowerType FROM CreditFacilities
WHERE SourceReference IN ('<case 1 reference>','<case 2 reference>');                                 -- one row each, Rhshf
```

Record in #22: both case references, the event ids per state, the portal's verdicts and the two #4 answers. A difference
other than the additions listed in step 5 fails this check (INT-025 and DOD-13).

## AL. A CPF cooperative and a member booked, each by two people (LR-019 CPF-001, CPF-003, CPF-005, CPF-008, ADP-001, ADP-003, ADP-022, DOD-03, DOD-10; LR-002 XP-CPF, CP-09; LR-003 FR-009, BK-17, AC-12; LR-018 INT-010; LR-020 UAT-023, E2E-F)

Check CPF covers the onion product, a timeout and the races. This one books both legal-borrower structures, so the
cooperative's loan and a member's loan are each seen in the sandbox with the right client. TEST only; no real money.

**Before.** On TEST, two people switch on for programme CPF: **CPF repayment adapter**, **Approval engine** and **Facility
booking maker-checker**. A CRMS loan product of type CPF is linked to a sandbox product (check CPF step 1).

1. **The cooperative (CPF-001, ADP-001).** Through `v1/programmes/cpf` (Scalar, partner key), send a cooperative with
   registration number, state and LGA, and two members under it. On **Cooperatives and members**, credit officer A records
   the verification and credit officer B confirms it. Try confirming as A: refused. Send the same cooperative again: the
   same record, nothing new.
2. **Cooperative structure (CPF-003, DOD-03).** With **CPF legal borrower** at Cooperative, propose a policy with borrower
   structure Cooperative (risk manager A), approve it (risk manager B). Send an application for the cooperative. On the
   application page, raise the credit decision (credit officer); FC maker and FC checker approve (two different people; the
   raiser can do neither). Raise the booking request (disbursement officer), approve it (GM Finance), **Book**.
   Expected: one sandbox loan for the cooperative's client, externalId = the facility reference; no loan for either member.
3. **Member structure (CPF-008, BK-17, CP-09).** Two people change **CPF legal borrower** to Member (Financial Controls >
   Servicing policy). Propose and approve a second policy with structure Member. Send a second application with a sub-limit
   for each member. After the credit decision (as step 2), each member has its own booking request. For member 1: the
   disbursement officer raises it and GM Finance approves it, **Book**. Expected: a sandbox loan for member 1's own client,
   linked on the application page to the cooperative's line; member 2 is not booked until its own request is approved.
4. **No one approves their own work (ADP-022, DOD-10).** Try approving a booking request as its maker, and as a system
   administrator who is not the maker: both refused.
5. Two people set **CPF legal borrower** back to Cooperative and turn the three switches off.

```sql
-- Who did what: the maker and the checker differ on every booking and every credit decision.
SELECT r.FacilityReference, r.Track, r.Status, r.RequestedByUserId, r.CheckerUserId, r.CbsLoanId
FROM FacilityBookingRequests r WHERE r.Track = 'Cpf' ORDER BY r.RequestedAt;          -- RequestedByUserId <> CheckerUserId
SELECT a.Reference, a.ActionType, a.RequestedByUserId, d.Stage, d.DeciderUserId, d.Outcome
FROM ApprovalRequests a JOIN ApprovalDecisions d ON d.ApprovalRequestId = a.Id
WHERE a.ActionType IN ('ProgrammeCreditApproval','FacilityBooking') AND a.Programme LIKE 'CPF%' ORDER BY a.Reference, d.DecidedAt;
-- (no DeciderUserId equals the request's RequestedByUserId; the two stages have different deciders)

-- The legal borrower of each mapping, and the facility it booked.
SELECT m.ApplicationReference, m.LegalBorrowerType, m.IsUmbrella, p.Name, p.ParticipantType, m.FacilityReference, m.Status,
       f.CbsClientId, f.CbsLoanId
FROM ProgrammeFacilityMappings m JOIN ProgrammeParticipants p ON p.Id = m.ParticipantId
LEFT JOIN CreditFacilities f ON f.Id = m.FacilityId WHERE m.ProgrammeCode LIKE 'CPF%' ORDER BY m.ApplicationReference;
-- step 2: one row, Cooperative; step 3: one row per member (Member) linked to the line, member 1 Booked, member 2 not

-- Verification by two people.
SELECT Name, ParticipantType, VerificationStatus, VerificationRecordedByUserId, VerifiedByUserId FROM ProgrammeParticipants
WHERE ProgrammeCode LIKE 'CPF%';                                                       -- the two user ids differ

-- One facility per mapping, never a loan for a member without its own approved mapping.
SELECT f.FacilityReference, f.BorrowerType, f.BorrowerPartyName FROM CreditFacilities f WHERE f.Track = 'Cpf';
```

Record in #23: both sandbox loan ids and their client ids. **C19-1 is still BOA's decision**; this check proves both
structures work, not which one BOA uses.

## AM. A NAPEIFP ESP facility with its asset references, and the REA subsidy kept apart from the loan (LR-019 NAP-001 to NAP-004, NAP-008, NAP-009, NAP-SUBSIDY, ADP-008 to ADP-012, DOD-03, DOD-07; LR-002 XP-NAP, CP-10, AC-04, AC-13; LR-003 BK-18; LR-018 INT-011; LR-020 UAT-024, E2E-G)

Check NAP covers the ESP product, a timeout, the subsidy treatment and the races. This one proves on TEST that the ESP is the
only borrower, that every asset is its own record, and that no subsidy step moves the loan's balance. TEST only.

**Before.** Two people switch on for programme NAPEIFP: **NAPEIFP repayment adapter**, **Approval engine**, **Facility booking
maker-checker**. A policy with structure Esp, subsidy cap 60 and the rule "Hold apart from the loan" is approved by two people.

1. **ESP and farmers (NAP-001, NAP-002, ADP-008, ADP-009).** On **ESPs and farmers**, record an ESP with accreditation number
   and BOA account; credit officer A records the verification, credit officer B confirms. Record two farmers under it. Try to
   verify a farmer: refused (a farmer is never a borrower). Record a second ESP with the same accreditation number: refused.
2. **Assets (NAP-004, ADP-010, ADP-011).** On the ESP's application, record a solar irrigation kit (serial, deployment state,
   LGA, GPS, gross cost) and an electric cargo tricycle, each leased to a farmer (term, instalment). Record the same kit
   serial again: refused. Book the ESP's facility as in check NAP step 1. Expected: one sandbox loan for the ESP's client.
3. **Lease-to-own (NAP-003, DOD-07).** **Lease-to-own report** lists both assets under the ESP, each with its farmer, term and
   instalment, as programme records owed to the ESP. The **Portfolio** pages show the ESP's facility only; no farmer appears
   as a BOA borrower.
4. **Subsidy kept apart (NAP-008, NAP-SUBSIDY, ADP-012).** Note the ESP loan's outstanding principal in the sandbox. For the
   kit, record the entitlement (within 60% of gross cost), then KPI completion, installation evidence, the claim and a REA
   receipt, each recorded by one person and confirmed by another. After every step, the sandbox principal is the number
   noted, and the CRMS's balance view for the facility is the same. **Ask to apply to principal** is refused under "Hold
   apart from the loan".
5. **Installation evidence (NAP-009).** Record an asset with no installation and (on TEST only) have two people set
   `NapeifpInstallationEvidenceDays` to 0; run **Reconcile** on the application. A ProgrammeMissingInstallationEvidence
   exception is raised on the asset, not the facility, and the facility's postings are not held by it. Set the days back
   to 90 (two people).

```sql
-- The ESP is the only legal borrower; farmers are participants with no facility.
SELECT f.FacilityReference, f.Track, f.BorrowerType, f.BorrowerPartyName, f.CbsClientId FROM CreditFacilities f
WHERE f.Track = 'Napeifp';                                                                       -- BorrowerType 'Esp' only
SELECT p.ParticipantType, COUNT(*) FROM ProgrammeParticipants p WHERE p.ProgrammeCode LIKE 'NAPEIFP%' GROUP BY p.ParticipantType;
SELECT COUNT(*) FROM ProgrammeFacilityMappings m JOIN ProgrammeParticipants p ON p.Id = m.ParticipantId
WHERE p.ParticipantType = 'Farmer';                                                               -- 0

-- Every asset is its own record, under the ESP, with its farmer.
SELECT a.AssetType, a.SerialNumber, a.Status, a.LeaseStatus, a.LeaseTermMonths, a.LeaseInstalment, a.GrossCost,
       a.InstallationReference, a.InstallationRecordedByUserId, a.InstallationVerifiedByUserId, b.Name AS Farmer
FROM ProgrammeAssets a LEFT JOIN ProgrammeParticipants b ON b.Id = a.BeneficiaryParticipantId
WHERE a.ProgrammeCode LIKE 'NAPEIFP%';                                       -- the two installation user ids differ

-- The subsidy has its own ledger; nothing was applied to principal under "hold apart".
SELECT s.AssetReference, s.Status, s.GrossCost, s.EntitlementPercent, s.EntitlementAmount, s.ClaimedAmount, s.ReceivedAmount,
       s.AppliedToPrincipal, s.TreatmentInstructionId FROM ProgrammeSubsidies s;                -- AppliedToPrincipal 0, no instruction
SELECT e.Sequence, e.EntryType, e.EntitlementDelta, e.ClaimedDelta, e.ReceivedDelta, e.AppliedDelta, e.Actor, e.OccurredAt
FROM ProgrammeSubsidyEntries e JOIN ProgrammeSubsidies s ON s.Id = e.SubsidyId ORDER BY s.AssetReference, e.Sequence;
SELECT COUNT(*) FROM FinancialPostingInstructions WHERE Programme LIKE 'NAPEIFP%' AND TransactionType = 'FinancialAdjustment';   -- 0 (no FT-008 sent)

-- The installation exception sits on the asset, never on the facility.
SELECT ExceptionType, SubjectKey, FacilityId, Status FROM ServicingReconciliationExceptions
WHERE ExceptionType IN ('ProgrammeMissingInstallationEvidence','ProgrammeUnverifiedSubsidy');   -- FacilityId empty
```

(FT-008, core banking's goodwill credit, is stored as `FinancialAdjustment`. Under "hold apart" there is none for NAPEIFP.)
Record in #23: the sandbox loan id, the asset serials, and the principal before and after step 4.

## AN. Virtual-account collections attributed to the ESP facility, its asset and its farmer (LR-019 NAP-010, ADP-014, A19-CHAN; LR-010 CS-XPROG; LR-013 PROG-POST; LR-017 PORT-019)

TEST only, after check AM (an ESP facility booked, a kit leased to a farmer). Uses the shared collection-account route
(check CASH), so CashRepaymentPostingEnabled and the posting switches must be on for NAPEIFP for the posting step.

1. **The virtual account.** Cash > Collection accounts: Finance user A proposes a virtual account under the TEST collection
   account, programme NAPEIFP, naming the ESP's facility; Finance user B approves it. On the NAPEIFP application page, link
   it to the kit. Try linking the same virtual account number to the tricycle: refused.
2. **A statement line paid into it.** Cash > Statements: import a statement with one credit whose virtual account number is
   the new one, and one credit to an RH-SHF facility's account. The NAPEIFP line matches the ESP's facility by virtual
   account (match method shown); the RH-SHF line matches its own loan, never the ESP's.
3. **Posting.** Approve the match through the matrix (two people), post: one repayment on the ESP's sandbox loan, read back
   Confirmed. A grain allocation for the ESP facility is refused ("grain is not a channel of this programme").
4. **Attribution.** On the application page, **Attribute virtual-account collections**: the receipt is attributed once to the
   kit and its farmer. Press it again: nothing new. The attribution moves no money (the sandbox shows only the one repayment).
5. **Another programme's account never pays.** Import a line paid into the NAPEIFP virtual account but carrying a CPF
   facility's reference in the narration: it still matches only the ESP facility, or goes to suspense; it never pays CPF.

```sql
-- The virtual account and its facility.
SELECT AccountNumber, Kind, Programme, FacilityReference, Status, RequestedByUserId, DecidedByUserId FROM CashCollectionAccounts
WHERE Programme LIKE 'NAPEIFP%';                                                       -- the two user ids differ
SELECT SerialNumber, VirtualAccountNumber FROM ProgrammeAssets WHERE VirtualAccountNumber IS NOT NULL;

-- The statement lines and what they matched.
SELECT LineReference, VirtualAccountNumber, Amount, FacilityReference, MatchMethod, Status, PostingInstructionId
FROM CashStatementLines WHERE VirtualAccountNumber IS NOT NULL ORDER BY ReceivedAt DESC LIMIT 10;

-- One posting, one attribution per receipt.
SELECT Reference, TransactionType, Programme, FacilityReference, Amount, Status, ExternalTransactionReference
FROM FinancialPostingInstructions WHERE Programme LIKE 'NAPEIFP%' ORDER BY CreatedAt DESC LIMIT 5;
SELECT FacilityReference, SourceKind, SourceKey, Amount, Method, AssetReference, MemberSourceId, AttributedBy
FROM ProgrammeRepaymentAttributions WHERE Method = 'VirtualAccount';
SELECT SourceKind, SourceKey, COUNT(*) FROM ProgrammeRepaymentAttributions GROUP BY SourceKind, SourceKey HAVING COUNT(*) > 1;  -- none
```

## AO. Release gates G1 to G8 signed by two people, and the G8 guard refusing a production switch (LR-020 GATE-G1 to GATE-G8, DOD-16, DOD-18, SW-AUDIT; LR-018 DOD-15; LR-019 DOD-15 and the "production activation separately authorised" rows of every issue)

Check AI tries one gate. This one takes one programme (RHSHF) through all eight on TEST, as a rehearsal, and then proves on
a production-configured host that the guard holds. **Gates signed on TEST say nothing about production**; production's
gates are signed in production by BOA's people.

**Before.** Gate sign-offs go through the approval engine, so two people turn **Approval engine** on for RHSHF on TEST
(the gates cannot be put forward while it is off: "the approval engine is off" is the expected answer if it is).

1. **G1 to G7.** Certification > Release gates, programme RHSHF. For each gate: mark each criterion Met with an evidence
   reference (an evidence-register line, a check letter from this file, or a document), put it forward as user A (a role
   that may record gates, as in check AI), and have two other people approve it in Approvals (the IC checker and the FC
   checker). "Record the sign-off": Signed. Expected refusals on the way: a criterion without evidence; A deciding their
   own gate; a system administrator deciding any gate; one person deciding both stages.
2. **G8.** Put G8 forward while one of G1 to G7 is unsigned: refused, "G8 comes last: ... must be signed for RHSHF in ...
   first." Record the six BOA stakeholders (Technical Lead, Credit Risk, Internal Control, Financial Control, Programme
   Owner, Release Authority), each with a name, reference and date; with one missing, G8 cannot be signed. Once all are in, it needs all four stages (IC maker, IC checker, FC maker, FC checker), four
   different people, none of them the person who put it forward.
3. **A change after signing.** Change one criterion's evidence on G3: the gate goes back to Open and G8's sign-off can no
   longer be recorded on the old fingerprint.
4. **The guard (DOD-16), on a host where it is active.** On a developer machine pointed at a copy of the TEST database,
   leave `Servicing:ReleaseControls:Production` unset (the guard is on unless set to false) and start the intranet. Its
   startup line says "Release guard ACTIVE" and Admin > Financial Controls says the release guard is active on this host.
   - For a programme with no signed G8 (for example CPF): ask to turn **Cash repayment posting** on in phase 2 Pilot for
     CPF. Refused: "Production activation is not signed for CPF: gate G8 must be signed in ... before this switch can be
     turned on beyond shadow (Certification > Release gates)."
   - The same request in phase 1 Shadow: allowed (two people).
   - **CPF repayment adapter** for `CPF-ONION-2027`: refused the same way; it is looked up under CPF's gate.
   - A switch with no programme (all programmes): refused until G8 is signed for every programme in the environment.
   - Turning any switch off: never refused.
   - For RHSHF, whose G8 was signed in step 2 in this copy: phase 2 is allowed; asking for phase 4 straight from phase 2 is
     refused (one phase at a time).
   Stop the developer instance and drop its database copy afterwards.

```sql
SELECT Code, Programme, Environment, Status, SubmittedByUserId, ApprovalReference, SignedAt, SignedBy, SignedFingerprint
FROM ReleaseGates WHERE Programme = 'RHSHF' ORDER BY Code;                         -- G1 to G8 Signed after step 2
SELECT g.Code, c.`Key`, c.Status, c.EvidenceReferences, c.AssessedByName FROM ReleaseGateCriteria c
JOIN ReleaseGates g ON g.Id = c.ReleaseGateId WHERE g.Programme = 'RHSHF' AND c.Status <> 'Met';      -- none once signed
SELECT Role, SignatoryName, Reference, SignedOn, RecordedByName FROM ReleaseGateSignatories s
JOIN ReleaseGates g ON g.Id = s.ReleaseGateId WHERE g.Code = 'G8' AND g.Programme = 'RHSHF';        -- six roles
-- Every decision on a gate sign-off by someone other than the person who put it forward, and no one twice.
SELECT a.Reference, a.ActionType, a.RequestedByUserId, d.Stage, d.DeciderUserId, d.RoleUsed FROM ApprovalRequests a
JOIN ApprovalDecisions d ON d.ApprovalRequestId = a.Id
WHERE a.ActionType IN ('ReleaseGateSignOff','ProductionActivationSignOff') ORDER BY a.Reference, d.DecidedAt;
SELECT a.Reference, d.DeciderUserId, COUNT(*) FROM ApprovalRequests a JOIN ApprovalDecisions d ON d.ApprovalRequestId = a.Id
WHERE a.ActionType IN ('ReleaseGateSignOff','ProductionActivationSignOff') GROUP BY a.Reference, d.DeciderUserId HAVING COUNT(*) > 1; -- none
-- On the developer copy (step 4): no switch went beyond shadow for a programme without a signed G8.
SELECT SwitchName, Action, ProgrammeScope, Phase, IsOnAfter, ActorName, OccurredAt FROM FinancialSwitchChanges
ORDER BY OccurredAt DESC LIMIT 20;
```

Record in #24 the gate references and the refusal texts seen in step 4. The sign-off of G8 for production is BOA's
(GATE-G8, DOD-17, DOD-18) and is not part of this check.

## AP. Shadow mode posts nothing, then compares with core banking (LR-020 PHASES, UAT-033, UAT-034; LR-013 L13-UAT; LR-018 L18-SWITCH)

Check AH step 2 tries shadow once for cash. This one runs every posting type the orchestrator sends in shadow for a day on
TEST, and proves that nothing reaches core banking and that the comparison finds what was posted by other means.

1. **Before.** Note the core banking sandbox transaction count for two TEST loans (one RH-SHF, one CPF if check AL booked one),
   and run the first SQL block below.
2. **Shadow on.** Two people turn on, in phase 1 Shadow for RHSHF: Cash repayment posting, Grain repayment posting, Mixed
   repayment and Financial reversals, with the engine and orchestrator switches they need. The switches page shows each as
   Shadow, and the history row names the phase.
3. **Try to post.** Approve one collection-account receipt, one grain offset from the portal (check U), one refund and one
   reversal request through the matrix (two to four people as each needs). Each is refused at posting with "Shadow mode";
   the posting queue is empty; one row per attempt in **Shadow comparison**, Pending. Approve the same receipt again: still
   one shadow row.
4. **Nothing reached core banking.** The sandbox shows the same transaction counts as in step 1. The RH-SHF portal received
   no REPAYMENT_* or BALANCE_* update for these attempts.
5. **Compare.** Post the cash receipt's amount in the sandbox by teller on the same loan. Certification > Shadow comparison >
   **Compare now** (or wait for the hourly run): the cash row reads Matched; the others read NotInCoreBanking. Post a
   different amount for the grain one by teller: Differs, with the difference shown.
6. **Switch off.** Two people turn the four switches off. Nothing queued is sent afterwards (UAT-033); the shadow rows stay
   as the record.

```sql
-- Step 1 and step 4: the same numbers.
SELECT COUNT(*) FROM FinancialPostingInstructions WHERE Status NOT IN ('Rejected','Cancelled');
SELECT COUNT(*) FROM FinancialPostingInstructions WHERE CreatedAt > NOW() - INTERVAL 1 DAY;   -- 0 during the shadow day
SELECT COUNT(*) FROM ServicingPortalEvents WHERE Family IN ('Repayment','Balance') AND OccurredAt > NOW() - INTERVAL 1 DAY;  -- 0

-- What shadow recorded: one row per source transaction and type, with what it would have posted.
SELECT SourceSystem, SourceTransactionId, TransactionType, FacilityReference, Programme, Amount, ValueDate, ShadowSwitches,
       Status, CbsTransactionId, CbsAmount, Difference, ComparedAt FROM ShadowPostingRecords ORDER BY RecordedAt DESC;
SELECT SourceSystem, SourceTransactionId, TransactionType, COUNT(*) FROM ShadowPostingRecords
GROUP BY SourceSystem, SourceTransactionId, TransactionType HAVING COUNT(*) > 1;                     -- none

-- The switches' history names the phase.
SELECT SwitchName, Action, Phase, ProgrammeScope, IsOnBefore, IsOnAfter, ActorName, RequestedByUserId, ActorUserId, OccurredAt
FROM FinancialSwitchChanges WHERE Phase = 'Shadow' ORDER BY OccurredAt;              -- RequestedByUserId <> ActorUserId on approvals
```

Since the Wave E review fixes (14629121) grain offsets and mixed repayments reach the orchestrator in shadow too: with
GrainRepaymentPostingEnabled or MixedRepaymentEnabled in shadow, the portal's allocation is taken in, reserved and approved as
usual, the orchestrator records it in `ShadowPostingRecords` and sends nothing, and the allocation waits approved (its room on
the loan and its tonnes reserved, not consumed). No REPAYMENT_* portal event is raised for it while the switch is in shadow. If
the grain offset in step 3 is refused at intake instead, that is a failure of this check.

---

## AQ. Wave E review fixes on TEST: the migration's switch columns, the release guard line, the canonical-reference lookup, the pilot's daily slots (LR-020 MIGCTL, DOD-16, PHASES, UAT-034; LR-018 INT-024; LR-019 NAP-010, NAP-SUBSIDY)

**Before.** The Wave E deploy with the review fixes (ecbd24b6 to 6ecc3148). `/opt/crms/.env` holds
`Servicing__EnvironmentName=TEST` and `Servicing__ReleaseControls__Production=false` (the deploy writes both).

1. **The migration applied cleanly (MIGCTL).** `LoanRepaymentWaveE1` adds four pilot scope columns to `FinancialSwitches` and two
   to `FinancialSwitchChanges`. As `varchar(1000)`/`varchar(4000)` they would have taken `FinancialSwitches` past MySQL's
   65,535-byte row limit (error 1118), and MySQL DDL is not transactional, so a half-applied migration would have stopped every
   later startup. They are `longtext`. Expected: the deploy log shows "Applying migration '20261209150359_LoanRepaymentWaveE1'"
   and no error 1118; both containers come up healthy.

   ```sql
   SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '%LoanRepaymentWaveE1';        -- one row
   SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS
   WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME IN ('FinancialSwitches','FinancialSwitchChanges')
     AND COLUMN_NAME IN ('BranchScope','FacilityScope','PendingBranchScope','PendingFacilityScope','Phase','PendingPhase')
   ORDER BY TABLE_NAME, COLUMN_NAME;            -- the four scope columns longtext on FinancialSwitches, two on Changes; Phase varchar
   SHOW TABLES LIKE 'ProgrammeAssetBeneficiaryPeriods';                                                  -- present
   SHOW INDEX FROM PilotDailySlots;            -- unique (SwitchName, Day, Slot) and unique (SwitchName, Day, SourceKey)
   ```

2. **The release guard says what it is at startup (DOD-16).** `docker logs crms-api 2>&1 | grep "Release guard"` and the same for
   `crms-intranet`. Expected on TEST: one warning line each, "Release guard OFF: this host is not production and
   Servicing:ReleaseControls:Production is false." `GET /api/health/connectivity` (with the NAMP API key) answers the same
   sentence in `releaseGuard`. Admin > Financial Controls shows no "The release guard is active" note. On production the line
   must read "Release guard ACTIVE: this is a production host" (activation runbook, step 1); remove the
   `Servicing__ReleaseControls__Production=false` line from a copy of TEST's `.env` on a developer machine and the line reads
   "Release guard ACTIVE (... is not set to false)".

3. **The canonical-reference lookup refuses an unrelated role (INT-024).** Sign in to the API as a user who holds only
   **LoanOfficer** (a NAMP loan officer) and call `GET /api/crms/canonical-references?kind=CbsLoanId&value=<a TEST loan id>` with
   that user's bearer token. Expected: 403 with "Only a system administrator, a risk manager, Internal or Financial Control, or
   an auditor can look up canonical references." The same for a **BillingManager**. As an **InternalControlMaker** (or
   RiskManager, Auditor): 200, the facility with its identifiers, and `cbsLoanAccountNumber` masked (only the last digits shown).

4. **The pilot's daily limit holds under a race (UAT-034, PHASES).** Put `CashRepaymentPostingEnabled` in phase 2 Pilot for one
   TEST facility with one posting a day. Approve two collection-account receipts for that facility, then let two posting
   workers raise them at the same moment (the API and the intranet both run the cash worker; or press **Raise posting** on both
   from two browsers). Expected: one instruction raised, the other refused "limit of 1 posting(s) a day is reached";
   `SELECT SwitchName, Day, Slot, SourceKey FROM PilotDailySlots;` shows one row. The race itself is settled by the unique
   index on (SwitchName, Day, Slot), which the in-memory tests cannot exercise.

5. **NAPEIFP collections by value date (NAP-010).** On a NAPEIFP ESP facility with a linked virtual account: name farmer A from
   one date, end the lease, name farmer B from a later date, then import a statement with one virtual-account receipt dated in
   each period and one after B's lease is ended. Run **Attribute collections**: the first receipt is A's, the second B's, the
   third is listed "had no beneficiary that day; attribute it by hand" and is not attributed.

   ```sql
   SELECT AssetId, ParticipantSourceId, EffectiveFrom, `Change` FROM ProgrammeAssetBeneficiaryPeriods ORDER BY AssetId, EffectiveFrom;
   ```

6. **A refused subsidy treatment is never netted twice (NAP-SUBSIDY).** On a NAPEIFP subsidy under the apply-to-principal rule,
   ask for a treatment, approve it in four stages, and have the sandbox refuse the FT-008 (or let the orchestrator refuse it).
   Expected: the amount is held apart again, and asking for a second treatment is refused "could still reach core banking";
   retrying the original posting and following the treatment applies it once.
