# CRMS-LR-004 (CRMSQA#8): repayment schedules — how the CRMS records, checks and changes them

Wave B, branch `lr/schedules`. This is the design we committed to in our reply on #8, built: **core banking
stays the schedule engine.** It calculates every booked loan's schedule, holds it, and regenerates it when a
loan is rescheduled. The CRMS does not calculate a booked schedule. It records each schedule core banking
produces, checks it, ties it to the terms it was built from, changes it only through core banking's
reschedule after two people approved, and serves it to the portal.

Everything here is behind two financial switches, both registered **off**:

| Switch | Scope | What it turns on |
|---|---|---|
| `ScheduleVersionsEnabled` | per programme and product | Recording schedule versions at booking and on every read-back; schedule changes; the portal's schedule and schedule history served from versions (with opening and closing principal); SCHEDULE_ACTIVATED / SCHEDULE_SUPERSEDED to the RH-SHF portal (also needs `ServicingPortalEventsEnabled`); the panel on the Repayments tab. |
| `IndicativePreviewMarking` | environment-wide | "Indicative / Not booked" on every pre-booking schedule: corporate offer letter, its schedule and KFS, the corporate schedule download, the NAMP offer letter, the RH-SHF offer document, and `scheduleBasis: INDICATIVE_NOT_BOOKED` on the NAMP portal's offer figures. |

## 1. What a schedule version is

`ScheduleVersion` (table `ScheduleVersions`, lines in `ScheduleVersionLines`): one per change of a booked
loan's schedule, never edited.

- **Lines**: period, from date, due date, opening principal, principal, interest, fees, penalties, total,
  closing principal. Closing is core banking's `principalLoanBalanceOutstanding`; opening is the line
  before's closing (the scheduled principal for line 1).
- **Terms**: the loan's own copy of its product settings as core banking returns them on the loan (product,
  rate, frequency, method, amortisation, interest period, days in year and month, grace, fixed principal
  share, instalment rounding, disbursement date), stored as canonical JSON.
- **Source** (Booking, ReadBack, Reschedule, Adoption), **reason**, **as-of** (when core banking was read),
  **version number** (unique per loan), borrower and product from the facility record (BR-002), principal
  basis from the loan core banking holds (BR-003).
- **Fingerprint**: SHA-256 of the canonical terms and lines, culture-free (BR-005). A second fingerprint of
  the lines alone decides whether a read is a new version: paying an instalment is not, a changed date or
  amount is.
- **Status**: Active (one per loan: `ActiveFacilityKey` is unique), Superseded (history), Held (recorded but
  not trusted).

### Lifecycle (LIFE) mapped onto the CRMS

| Issue's state | In the CRMS |
|---|---|
| Preview | Never stored. `POST .../amortisation/preview` returns core banking's calculation marked Indicative / Not booked. |
| Generated | `POST .../amortisation/generate` (or the nightly read-back, or booking) reads core banking and records a version if the lines changed. |
| Pending Review / Pending Approval | `ScheduleAmendmentRequest` in `PendingApproval`. |
| Approved | Amendment `Approved`, then `CreatedInCoreBanking` once core banking holds the reschedule. |
| Active | `ScheduleVersion.Active`, read back from core banking after its approval. |
| Superseded | `ScheduleVersion.Superseded`, kept with its lines. |
| Rejected / Cancelled | Amendment `Rejected` / `Withdrawn`; nothing reaches core banking. |

A version is made **active** only when all hold, otherwise it is **held** and a reconciliation exception is
raised (`ScheduleChangedOutsideCrms`, `ScheduleInvariantFailed`, `ScheduleProductMismatch`,
`FacilityStatusMismatch`):

1. the facility is a confirmed booking (Booked, Active, Settled, Overpaid) — BR-001;
2. core banking names the product the schedule was calculated under, and it is the facility's (the approved
   calculation policy) — BR-004, AM-018;
3. INV-1 to INV-5 hold, exactly, in decimal;
4. the change has authority: it is the loan's first schedule, or core banking applied an amendment two
   people approved. A schedule changed directly in core banking is held until two people **adopt** it (an
   `AdoptCoreBankingSchedule` amendment, which sends nothing to core banking).

## 2. Changing a schedule (GOV, AM-023, AM-024)

`ScheduleAmendmentRequest`: kinds Reschedule (grace), TenorChange (extra instalments), RateChange,
DueDateChange (harvest date), AdoptCoreBankingSchedule.

- **Maker**: credit officer, risk manager, GM Finance or final approver. Needs a reason and the bank's
  approval reference; refuses a negative rate (AM-017) or a start date that is not an instalment.
- **Checker**: a different person by user id, holding risk manager, GM Finance or final approver.
  A system administrator has no bypass. The request's row version must match what the checker saw.
- The rules sit behind `IScheduleAmendmentApproval` (implementation `ScheduleAmendmentApproval`). When the
  LR-012 approval engine is merged, it replaces that implementation; nothing else changes.
- **Carrying it out**: `POST /rescheduleloans` (create, with `rescheduleReasonId` from
  `Servicing:RescheduleReasonCodeId`, default 1, and the CRMS reference in `rescheduleReasonComment`), then
  `?command=approve`, then the loan is read back and the new schedule recorded as the next version; the old
  version is superseded and kept. Each step is saved as it happens, with an append-only step history.
- **Lost answers**: core banking ignores idempotency keys and has no external id on a reschedule request. An
  answer that never came back leaves the request `OutcomeUnknown`; **Finish in core banking** (retry) looks
  the request up by the CRMS reference in its comment and never creates a second one. If core banking holds
  it already approved, it is only read back.
- A refused request changes nothing (AM-024). Existing repayment postings are never touched (AM-027).

## 3. Methods (AM-M01 to AM-M07) and how core banking does each

| Method | Core banking setting | Golden master |
|---|---|---|
| M01 equal principal | `amortizationType` 0 | AM-003 |
| M02 equal instalment | `amortizationType` 1 | AM-002, AM-002K |
| M03 flat | `interestType` 1 | AM-004 |
| M04 bullet | principal grace n-1, or one repayment every n months | AM-005, AM-005S |
| M05 balloon | `fixedPrincipalPercentagePerInstallment`, the last line takes the rest | AM-006 |
| M06 interest-only | `graceOnPrincipalPayment` | AM-007 |
| M07 harvest dates | `repaymentsStartingFromDate`; on a booked loan, reschedule `adjustedDueDate`; grace by configuration | AM-015, AM-015P (onion pilot shape) |

## 4. Core banking's calculation, read from its source (tpbackend)

The simulator's schedule engine (`SimScheduleEngine`) ports these, so its figures are core banking's:

- Rates are divided in an 8-significant-digit context, half to even (`new MathContext(8, HALF_EVEN)`). The
  daily rate at 12% Actual/365 is 0.00032876712.
- Interest per period is balance × periodic rate, set to 2 places, half to even.
- The equal instalment is computed in binary floating point (`FinanicalFunctions.pmt`), rounded to the
  product's `installmentAmountInMultiplesOf` (nearest multiple, a tie going up), then to 2 places. The last
  instalment takes whatever principal is left, so the loan always clears to zero.
- "Actual" days in the year is **365 in the schedule generator, leap years included**.
- A monthly due date seeded on the 29th-31st keeps that day only when the month's clamped date is past the
  28th: a loan disbursed on 31 January in a common year falls due on 28 February, then the **28th** of every
  later month.
- Grace on interest payment defers interest to the first period after it; it is never added to principal.
  There is no capitalising grace in the generator (BR-008).
- A due date on a non-working day or holiday moves by the organisation's working-days rule and the holiday's
  own setting.

## 5. Golden-master reconciliation

Expected figures are independent: the textbook formula with per-period kobo rounding (worked outside the
CRMS and core banking) or the sandbox's own recorded answer. "Actual" is the simulator (core banking's
generator ported); the same requests run on the sandbox in `AmortisationGoldenMasterLiveIntegrationTests`.
All tests in `AmortisationGoldenMasterTests` pass.

| Test | Inputs | Expected (reference) | Actual | Difference | Rounding / explanation |
|---|---|---|---|---|---|
| AM-001 | 1,000,000, 0%, 12 monthly, equal instalment | 83,333.33 x 11, last 83,333.37 | same | 0 | Last takes the 4 kobo. |
| AM-002 | 1,000,000, 12%, 12 monthly, instalment rounded to 100 | Sandbox, 27 Nov 2026: 88,800 x 11, last 89,418.75, interest 10,000.00 then 9,212.00, total 66,218.75 | same | 0 | Product's `installmentAmountInMultiplesOf` = 100. +33.30 interest against the unrounded annuity. |
| AM-002K | same, no instalment rounding | PM: 88,848.79 x 11, last 88,848.76, total interest 66,185.45 | same | 0 | Needs a sandbox product without rounding (section 6). |
| AM-003 | 1,200,000, 12%, 12, equal principal | 100,000 principal; interest 12,000 down to 1,000; total 78,000 | same | 0 | |
| AM-004 | 1,200,000, 12%, 12, flat | 12,000 interest and 100,000 principal each month; 144,000 | same | 0 | |
| AM-005 | 1,000,000, 12%, 6, principal grace 5 | 10,000 interest x 5; month 6: 1,000,000 + 10,000 | same | 0 | |
| AM-005S | 1,000,000, 12%, 1 repayment after 6 months | 60,000 interest, due 1 Dec 2026 | same | 0 | RH-SHF shape. |
| AM-006 | 1,000,000, 12%, 6, 10% principal a month | 100,000 x 5, 500,000 last; interest 10,000 ... 5,000 | same | 0 | |
| AM-007 | 1,000,000, 12%, 6, equal instalment, principal grace 2 | 10,000 x 2 then 256,281.09 x 3, last 256,281.11 | same | 0 | |
| AM-008 | 1,000,000, 12%, 6, principal and interest grace 2 | nothing due x 2; month 3 interest 30,000; then 7,500, 5,000, 2,500 | same | 0 | Deferred, not capitalised. |
| AM-009 | 1,000,000, 12%, 6, interest-free grace 2 | no interest x 2; then 10,000, 7,500, 5,000, 2,500 | same | 0 | No capitalising grace exists. |
| AM-010 | 1,000,000, 12%, 3, daily, Actual/365 | 9,863.01; 6,794.52; 3,397.26 | same | 0 | 8-digit daily rate. |
| AM-011 | same, Actual/360 | 10,000.00; 6,888.89; 3,444.44 | same | 0 | Core banking's rate gives 9,999.9999 for month 1, rounding to 10,000.00. |
| AM-012 | 1,000,000, 12%, February 2028 (29 days), daily, Actual | Actual/Actual 9,508.20 | 9,534.25 | +26.05 | Core banking counts 365 in leap years. BOA to confirm (rule 3). |
| AM-013 | disbursed 31 Jan 2027, monthly | a month-end rule: 28 Feb, 31 Mar, 30 Apr | 28 Feb, 28 Mar, 28 Apr | dates | Core banking's adjustDate (section 4); leap years recover. BOA to set the rule (rule 5). |
| AM-014 | Mon-Fri, next working day, 1 Oct 2026 a holiday | 1 Jul, 3 Aug, 1 Sep, 2 Oct | same | 0 | BOA to load the calendar (rule 5). |
| AM-015 | 1,000,000, 2 repayments every 2 months from 15 Oct 2026, daily 365 | due 15 Oct, 15 Dec; 44,712.33; 10,027.40 | same | 0 | |
| AM-015P | onion pilot: 6 months, 4 months' grace | nothing x 4; 50,000 + 500,000; 5,000 + 500,000 | same | 0 | Configuration only. |
| AM-016 | AM-002's last line | principal 88,533.42, interest 885.33, closes at 0 | same | 0 | No residual. |
| AM-017 | rate -1% | refused | refused (`interestRatePerPeriod`) | — | Also refused by the CRMS on an amendment. |

The rest of the 30 tests are the CRMS's own behaviour and are in `ScheduleVersionTests`,
`ScheduleVersionDomainTests`, `ScheduleInvariantTests` and `ScheduleDatabaseModelTests`: AM-018, 019, 021
(sequential; the real race is TEST check H), 022, 023, 024, 025, 026, 027, 028, 029 (also Wave A), 030.
AM-020 is Wave A's `PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found`.

## 6. For BOA's core banking team (sandbox set-up)

1. **A test product without instalment rounding** (`installmentAmountInMultiplesOf` empty), monthly, equal
   instalments, declining balance, interest per repayment period, no charges. Every product on the sandbox
   today rounds instalments to 100, so the PM's example cannot be matched to the kobo (AM-002K). With it, we
   rerun the example and expect 88,848.79 a month, last 88,848.76.
2. **One product per golden-master case** with the settings in section 5 (day count 360 and 365, daily
   interest, flat, equal principal), named to us so we can set `FineractDirect:GoldenMaster:<case id>` and
   run the live comparison.
3. **A reschedule reason code** (code `LoanRescheduleReason`) for changes approved in the CRMS, and its id,
   for `Servicing:RescheduleReasonCodeId`.
4. **The holiday calendar** and the non-working-day rule (AM-014), and the month-end rule (AM-013).
5. Confirmation of the day-count convention in leap years (AM-012).

## 7. API (API-REQ)

Staff bearer token, under `api/crms`; the rules are the handlers'.

| Route | |
|---|---|
| `POST facilities/{id}/amortisation/preview` | Indicative preview, stores nothing. |
| `POST facilities/{id}/amortisation/interest/preview` | The same preview's interest. |
| `POST facilities/{id}/amortisation/generate` | Read core banking now; record if changed. Idempotent. |
| `GET facilities/{id}/amortisation/active` | The active version with lines and terms. |
| `GET facilities/{id}/amortisation/versions` | Every version. |
| `GET amortisation/schedules/{scheduleId}` | One version. |
| `POST amortisation/schedules/{scheduleId}/replay` | AM-030: fingerprint check and recalculation by core banking. |
| `GET/POST facilities/{id}/amortisation/recalculation-requests` | List / ask for a change. |
| `POST amortisation/recalculation-requests/{id}/approve, reject, withdraw, retry` | Decide and carry out. |

Portal (`v1/credit-profiles/{reference}/facility/schedule` and `/schedule/history`): with
`ScheduleVersionsEnabled` on, served from the versions; rows carry `openingPrincipal` and `closingPrincipal`;
history entries carry `status` and `source`; held versions are never served.

## 8. Events (EVT-SCH)

`SCHEDULE_ACTIVATED` (the version with every line, in the envelope block `activeSchedule`) and `SCHEDULE_SUPERSEDED`, family `SCHEDULE`,
schemaVersion 1, through `ServicingPortalEvent` and the `RhshfCallbackAttempt` outbox, once each (dedup keys
`SA:`/`SS:` + facility + version), only while both switches are on. RepaymentScheduleGenerated is internal (the
version row and `ScheduleVersionActivatedEvent`); ScheduleAmendmentRejected is the amendment's step history and
the audit log. While these are on, the LR-006 `SCHEDULE_ISSUED`/`SCHEDULE_AMENDED` pair is not sent for the
loan (see lr-006-contract.md), so the portal gets one schedule stream.

## 9. Performance (PERF)

No new job: recording runs inside the existing nightly read-back, one facility at a time, and costs a hash and
at most one insert per loan whose schedule changed. Targets, to confirm on TEST: version reads p95 under 300 ms
(indexed by facility); preview p95 under 3 s (one core banking calculation); an approval p95 under 6 s (three
core banking calls and a read-back); the nightly run grows by under 5%.

## 10. Not done here, and why

- Real-MySQL proof of one active version under two writers (AM-021, DB-REQ, DOD-09): TEST check H; no Docker
  on the development machine.
- The live golden-master comparison: waits for the sandbox products in section 6.
- BR-009 (grace is not delinquency) is portfolio reporting (LR-017, Wave D); BOA-owned rules (AM-009, 013,
  014, 025, 026, BR-008) are pinned to core banking's behaviour and listed in section 6.
- DOD-13/14 (UAT acceptance, production authorisation) are BOA's.
