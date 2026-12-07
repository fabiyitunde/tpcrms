# CRMS-LR-006: the RH-SHF servicing contract (CRMS side)

CRMSQA#10. This is the CRMS's half of the bilateral contract: the updates the CRMS sends on the existing
signed webhook, the reads the portal may make, how both are versioned and secured, and what each switch
turns on. Core banking stays the official ledger, schedule engine and GL; every figure below is core
banking's, or added up from the transactions it posted. The portal shows them as given and never works a
balance out for itself.

Every behaviour here is behind a two-person financial switch (Admin > Financial Controls), off until two
people turn it on. With every switch off the portal sees exactly what it saw before Wave B.

## 1. Switches

| Switch | Scope | What it turns on |
|---|---|---|
| `ServicingReadBackEnabled` (Wave A) | programme/product | The read endpoints in section 4. |
| `ServicingPortalEventsEnabled` (Wave A) | programme/product | `FACILITY_BOOKED`, `REPAYMENT_*`, `BALANCE_UPDATED`, `FACILITY_SETTLED`. |
| `ServicingPortalBalanceTotals` | programme/product | The `totals` block on the balance read and on `BALANCE_UPDATED`. |
| `ServicingPortalLifecycleUpdates` | programme/product | `FACILITY_AMENDED`, `FACILITY_CLOSED`, `SCHEDULE_ISSUED`, `SCHEDULE_AMENDED`; booking status, offer and EOPs on `FACILITY_BOOKED`; the booking check (section 3.2); schedule terms on the schedule read. |
| `ServicingPortalRefreshRequests` | programme/product | `POST .../facility/refresh` (RequestAuthoritativeRefresh). |
| `PortalInboundRequestSigning` | environment | Signed, replay-proof calls from the portal (section 5.2). |
| `PortalInboundLimits` | environment | Body size limit and per-consumer rate limits on the portal's calls (section 5.3). |
| `WebhookSigningKeyRotation` | environment | Key ids and two active keys on updates to the portal (section 5.1). |
| `WebhookV1SignatureRetired` | environment | The end of the V1 signature after the dual-signing period (section 5.1). |

## 2. Updates (webhook)

One endpoint, the portal's existing CRMS webhook, one outbox (`RhshfCallbackAttempt`), one signature scheme.
Servicing updates are frozen when raised: a retry sends exactly the same body under the same `eventId`.

### 2.1 Envelope (all servicing updates)

| Field | Meaning |
|---|---|
| `eventId` | Unique per update; the same on every retry. The portal deduplicates on it. |
| `eventType` | One of the names in 2.2. |
| `schemaVersion` | `1`. Additive fields do not change it. A breaking change raises it; **the portal holds any update with a version above the one it knows, unapplied, and asks the CRMS** rather than guessing. |
| `family`, `familyVersion` | `REPAYMENT`, `BALANCE`, `FACILITY` or `SCHEDULE`, and a counter per facility per family, from 1 with no gaps. A gap means an update is still on its way; a lower number than one already applied is a replay. There is no global counter across families. |
| `occurredAt` | UTC. |
| `programme`, `participantType`, `season` | Programme code, `FAC` (later `COOPERATIVE_MEMBER`, `ESP`), season code. |
| `caseReference`, `cycle`, `facId`, `facilityId`, `facilityReference` | The keys the portal matches on. `facilityReference` is `{caseReference}-C{cycle}`, also the loan's externalId in core banking. Names are never keys and are not sent. |
| `loanAccountNumber`, `currency`, `correlationId` | `correlationId` is the CRMS read (nightly run, staff refresh, portal refresh) that raised the update; every update of one read shares it. |

Exactly one detail block is set per event type.

### 2.2 Event types

| Family | Event | Block | When |
|---|---|---|---|
| FACILITY | `FACILITY_BOOKED` | case-status envelope with `facility` | Core banking holds and has disbursed the loan. Sent once per facility (event id `evt_{facilityId}`), before anything else about it. With lifecycle updates on, `facility` also carries `bookingStatus`, `offerId`, `offerVersion`, `participantType` and `eops[]` (EOP id, reference, revision, snapshot hash, loan amount). |
| FACILITY | `FACILITY_AMENDED` | `facility` (snapshot) | What the portal would see of the facility changed, first of all when its booking reconciles (`BOOKED_RECONCILED`). `facility.snapshotHash` changes with every such change. |
| FACILITY | `FACILITY_CLOSED` | `facility`, `closure` | Core banking closed the loan account (statuses 600 to 699). `closure.settlementFollows` says whether it reconciled with nothing open. **The portal shows a loan as settled only on `FACILITY_SETTLED`.** |
| FACILITY | `FACILITY_SETTLED` | `settlement` | Closed by core banking and reconciled with nothing open. Sent after `FACILITY_CLOSED`. |
| SCHEDULE | `SCHEDULE_ISSUED` | `schedule` | The first schedule version core banking holds. |
| SCHEDULE | `SCHEDULE_AMENDED` | `schedule` | A new schedule version (a change to dates or amounts due; payments are not a new version). `supersedesScheduleVersion` names the one it replaces; versions only go up. Versions that changed while the switch was off are not replayed; the history read has them. |
| REPAYMENT | `REPAYMENT_CONFIRMED` | `repayment` | A repayment core banking posted, once the loan reconciles. The only update that changes the confirmed balance. Carries received, applied, unapplied and the charges/interest/principal split; there is no separate allocation update. |
| REPAYMENT | `REPAYMENT_REVERSED` | `reversal` | Core banking reversed a repayment the portal was told about; names it by `originalEventId`. Both stay in the history. |
| REPAYMENT | `REPAYMENT_DEBIT_FAILED` | `debitFailure` | The nightly debit took nothing. Changes no balance. |
| BALANCE | `BALANCE_UPDATED` | `balance` | A new balance snapshot version. With `ServicingPortalBalanceTotals` on, `balance.totals` (section 4.3). |

`schedule` carries `scheduleVersion`, `supersedesScheduleVersion`, `scheduleHash`, `scheduleStatus` (`ACTIVE`),
`effectiveAt`, `projectionVersion`, `terms` (principal basis, interest method, amortisation, annual rate,
frequency and every, instalments, grace on principal and interest, first due date, maturity) and
`instalments[]` (number, from and due dates, principal, interest and charges due, total, and the scheduled
principal outstanding after it). All amounts are decimal, all contractual dates `yyyy-MM-dd`, all times UTC.

### 2.3 Booking statuses

`bookingStatus` keeps the issue's milestones apart. An approved offer is never a booking: a case with no
facility has no status and every read is 404.

| Status | CRMS facility state |
|---|---|
| `BOOKING_REQUESTED` | Booking asked for; nothing in core banking yet. |
| `BOOKING_PENDING` | Core banking holds the loan but has not disbursed it (created, or approved and waiting). |
| `BOOKING_UNKNOWN` | Core banking did not confirm a step; resolved by reading back, never by booking again. |
| `BOOKED_PENDING_RECONCILIATION` | Disbursed; not yet read back clean, or a booking difference is open. |
| `BOOKED_RECONCILED` | Disbursed and read back clean with no booking difference open. |
| `BOOKING_REJECTED` | Failed before any loan existed, or cancelled. |

None of these updates approves an EOP, supply, distribution or a payment (D1). `CREDIT_APPROVED` keeps its
meaning.

## 3. Reconciliation holds

### 3.1 Repayments

A repayment is confirmed to the portal only on a read where the loan reconciles. While anything about the
loan does not agree with core banking, its repayments wait (they are sent once it reconciles).

### 3.2 The booking against its case (lifecycle updates on)

Every read, and the booking itself, checks the facility against its case: the FAC, programme, season, the
EOPs the case finances (they must add up to the amount booked, each with an EOP id), the principal and
currency approved, and the offer (the accepted offer of the cycle, at its current version). A difference is
an exception (`FACILITY_*_MISMATCH`) for a risk manager or GM Finance to propose closing and a second person
to confirm. Until then nothing about the facility goes to the portal, `FACILITY_BOOKED` included, even one
already queued. Nothing is corrected to make the two agree.

A case core banking holds a booked loan for with no facility record is a `FACILITY_MISSING` exception on
the nightly run, cleared once the record exists.

## 4. Reads

Authentication: `X-Api-Key`, plus the signature in 5.2 while `PortalInboundRequestSigning` is on. Every read
names the asking FAC (`facId`); another FAC's case, an unknown case, a case on another track and a case with
no booked loan all answer the same `404 not_found`. `404 not_enabled` while the bank has not switched the
reads on for the programme. A field that cannot be given is null, never zero.

| Operation | Path |
|---|---|
| GetFacilityByCreditApplication, GetFacilityDetails | `GET /v1/credit-profiles/{reference}/facility?facId=&cycle=` |
| GetActiveRepaymentSchedule | `GET .../facility/schedule` |
| GetScheduleHistory | `GET .../facility/schedule/history` |
| GetLoanBalance | `GET .../facility/balance` |
| GetRepaymentHistory | `GET .../facility/repayments` |
| GetRepaymentAllocation | `GET /v1/credit-profiles/{reference}/repayments/{eventId}/allocation` |
| GetReconciliationStatus | `GET /v1/credit-profiles/{reference}/reconciliation` |
| RequestAuthoritativeRefresh | `POST .../facility/refresh` with `{ facId, cycle?, requestId? }` |

Every servicing endpoint except refresh is GET only; any other method is `405`. Refresh reads core banking,
as the nightly run does, and posts nothing.

### 4.1 Freshness (D2)

`reconciliationStatus` is `CLEAN`, `MISMATCH`, `STALE` (the last read is older than the bank's freshness
limit, 24 hours by default, `BalanceFreshnessHours`) or `UNAVAILABLE` (core banking could not be read; no
figures). A stale balance is still shown, with `isStale` true and a message, never as current.

Refresh: the nightly run reads every booked loan at 02:00 Lagos time; staff can refresh one loan; the portal
may refresh one with `POST .../refresh`, at most once per facility every `Servicing:PortalRefreshMinIntervalMinutes`
(15). A refresh sooner answers `read: false` with `nextRefreshAfter`. Core banking calls time out and are not
retried within a read; the next read starts where the last good one stopped. Stale data escalates through the
Servicing Reconciliation page (open differences, outbox lag) and the portal's own warning.

### 4.2 Errors

`401 unauthorized` (API key), `401 invalid_signature` (5.2, with the reason), `404 not_found`,
`404 not_enabled`, `400 missing_field`, `405` (a write to a read), `413 payload_too_large`, `429 rate_limited`
with `Retry-After`.

### 4.3 Balance totals (`ServicingPortalBalanceTotals`)

`totals`: `facilityLimit`, `undrawn`, `accruedUnpostedInterest` (core banking's accruals beyond interest
already due; null for a product without accruals), `postedUnpaidInterest`, `unpaidCharges`, `unappliedFunds`
(core banking's overpayment credit; never a balance reduction), `reversedRepaymentsTotal`, `notYetDue`,
`settlementStatus` (`NOT_SETTLED`, `SETTLED`, `OVERPAID_REFUND_PENDING`, `CANCELLED`), `lastReconciledAt`,
`openExceptions`. Next to the balance's own drawn, outstanding by component, total, due now, overdue, days in
arrears, confirmed repayments, next due date and amount, maturity, `asOf`, `projectionVersion` and `watermark`.

## 5. Security

### 5.1 Updates to the portal

| Header | Meaning |
|---|---|
| `X-CRMS-Timestamp` | Unix seconds. |
| `X-CRMS-Signature` (V1) | `sha256=` HMAC of the body alone, shared secret. |
| `X-CRMS-Signature-V2` | `sha256=` HMAC of `{timestamp}.{body}`; with rotation on, made with the primary key. |
| `X-CRMS-Key-Id` | Rotation on: the primary key's id. |
| `X-CRMS-Signature-Set` | Rotation on: `kid=sha256=hex` for every active key, comma separated. |

**V1 retirement plan.**
1. Today: V1 and V2 on every update; the portal checks V2 first and still accepts V1 (`Crms:AllowV1Webhook`).
2. The portal confirms it rejects a V2 timestamp outside its window and checks V2 in constant time on every
   update, on TEST and then production.
3. Both teams agree a date. Set `Rhshf:V1DualSignUntilUtc` to it and turn `WebhookV1SignatureRetired` on
   (two people). V1 is still sent until that date: the dual-signing period.
4. After the date, updates carry V2 only. The portal then turns `Crms:AllowV1Webhook` off.
5. Back-out: turn `WebhookV1SignatureRetired` off; V1 is sent again from the next update.

**Key rotation.** Keys are `Rhshf:CallbackSigningKeys` (id, secret, active from, active until) with
`Rhshf:CallbackPrimaryKeyId`. At most two are active. To rotate: add the new key, active from now; give it to
the portal; make it primary; once the portal confirms, set the old key's active-until. Both sign
throughout, so there is no moment the portal cannot check an update.

### 5.2 Calls from the portal (`PortalInboundRequestSigning`)

| Header | Meaning |
|---|---|
| `X-Portal-Key-Id` | Which of the portal's active keys (`Rhshf:InboundSigningKeys`, two during a rotation). |
| `X-Portal-Timestamp` | Unix seconds; refused when further than `Rhshf:InboundReplayWindowMinutes` (5) from the CRMS's clock. |
| `X-Portal-Nonce` | 8 to 64 letters, digits, `-` or `_`; refused if seen inside the window. |
| `X-Portal-Signature-V2` | `sha256=` HMAC of `{timestamp}.{nonce}.{METHOD}.{path and query}.{body}`; a GET signs an empty body. |

Checked in constant time, before the body is bound. A forged call does not use up a nonce. Nonces are kept in
memory for twice the window (the API runs as one instance); a restart forgets them, and the timestamp window
still refuses anything older.

### 5.3 Limits (`PortalInboundLimits`)

Bodies over `Rhshf:InboundMaxBodyBytes` (2 MB) are `413`. Per consumer (the key id the call names, or the
portal) and per group, one-minute windows: case submission, token and status `Rhshf:InboundSubmissionsPerMinute`
(60), servicing reads and refresh `Rhshf:InboundServicingReadsPerMinute` (600); over it is `429` with
`Retry-After`. The host's address-based limit still applies on top.

## 6. Balance rebuild (staff)

Admin > Servicing Reconciliation, while `ServicingReconciliationEnabled` is on: "Check balance" replays a
facility's stored transactions; "Ask to rebuild" works its balance out again from them and core banking's last
read. Nothing changes when the result is the same. When it differs, a second person (risk manager or GM
Finance, never the one who asked) confirms, and the rebuilt figures become a new snapshot version (and a
`BALANCE_UPDATED`). A read of core banking in between supersedes the request.

One schedule stream per loan. `SCHEDULE_ISSUED` and `SCHEDULE_AMENDED` are sent only while `ScheduleVersionsEnabled` (CRMS-LR-004) is off for the loan's programme and product. While it is on, the recorded schedule versions own the SCHEDULE family: the CRMS sends `SCHEDULE_ACTIVATED` (block `activeSchedule`, every line with opening and closing principal) and `SCHEDULE_SUPERSEDED` (block `scheduleSuperseded`), and the schedule and schedule-history reads are numbered by those versions. The portal should accept both pairs; it never receives both for the same change.
