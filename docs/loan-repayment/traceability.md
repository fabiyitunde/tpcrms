# Loan repayment: traceability register (CRMS-LR-001 to LR-020)

This is Deliverable A of CRMS-LR-020 (adeoluwagbemiga/CRMSQA#24). It lists every requirement, rule,
invariant, acceptance item and test ID raised on CRMSQA #5 to #24, and says who owns it, which wave
delivers it, which component carries it, which test proves it, and which commit built it. Rows of Wave E
stay **Not started**; Wave A to D rows carry the evidence found on 2026-12-08 (see the summary).

Sources: the issue bodies and comments on #5 to #24, the requirement inventories
`docs/loan-repayment/inventory/lr-001-005.md`, `lr-006-012.md` and `lr-013-020.md`, and the CRMS team's replies on each issue (the designs we
committed to). Where an issue left a list unnumbered (for example the 20 tests in LR-005 section 11 or the
15 cash tests we proposed on LR-010), this register numbers it and says so.

## Summary: Waves A, B, C and D

**Review fixes (later on 2026-12-08).** Eleven confirmed review findings on Wave D were fixed on `loan-repayment`, one
commit each: a partial reversal leaves the original Confirmed with what stands recorded on it, and every reader (cash
reconciliation, the portal's receipt, the reservation ledger, the reversal routes) takes what stands (ffb9af15); a
chained partial reversal names the root repayment, never an earlier reversal (537114b0); a withdrawn correction's posting
is never sent, and one whose posting is raised can no longer be withdrawn (4453d614); a pending cancellation holds its
posting whatever FinancialReversalEnabled says (eddd9056); facilities linked through the Wave B link before Wave D read
as under certification, with a back-fill in `LoanRepaymentWaveD1` (5d858dd5); a cleared exception is at the Resolved
stage, with a back-fill of old rows (43030d58); exception evidence is kept only as listed kinds and downloaded as an
attachment with the download logged (22bb7626); the data-protection key ring is in the database for both hosts
(6d341f1c); Admin > Users offers ProgrammeManager and RecoveryOfficer (76d4d76f); a failing scheduled portfolio
snapshot backs off (2bbc757d). LR-014 REV-025, DOD-12 and PERM-COR moved from Pass to Partial: the cross-programme refusal rests
on the caller's own word, as the correction roles have no per-user programme scope. LR-017 P-ROLES moved from Partial to
Pass. `LoanRepaymentWaveD1` (still undeployed) gained two nullable posting columns, the `DataProtectionKeys` table and
two back-fill UPDATEs that touch only rows with no value; check AB proves them on TEST. Run after the fixes:
`dotnet build CRMS.slnx` 0 errors; the default test filter gives Domain 555/555, Application 487/487, API 35/35,
Infrastructure 1,608 passed, 2 failed (the known `ComprehensiveDataSeederTests`), 1 skipped of 1,611;
`migrations has-pending-model-changes` reports no changes; the destructive-migration scanner passes.

Checked on 2026-12-08 against `loan-repayment` at 836ab3e6 (Waves A to D merged; migrations up to
`20261208151228_LoanRepaymentWaveD1`) plus the Wave D register commit, which changes documents only. Build:
`dotnet build CRMS.slnx` succeeded with 0 errors. Tests: `dotnet test CRMS.slnx --filter
"FullyQualifiedName!~LiveIntegration&FullyQualifiedName!~RealDb"`: Domain 552/552, Application 487/487, API 35/35,
Infrastructure 1,591 passed, 2 failed (the known `ComprehensiveDataSeederTests`), 1 skipped (`EmailTemplatePreviewTests`,
manual) of 1,594. No RealDb test ran (no Docker on the development laptop), and no test called the core banking
sandbox. Every test runs on a fixed clock.

How the statuses were checked this time: the run above was written as TRX results, and every `Class.Method` (or
`Class.Prefix_*`) named on every Pass row of Waves A to E was looked up in them. On the Wave D rows (including the rows
of earlier issues that Wave D owns), 175 names were checked and all ran and passed, after one name was corrected (LR-014
RC-007 named `CorrectionRequestTests.RC_001_and_RC_007_*`; the test is `RC_001_a_cancellation_names_what_it_stops_and_RC_007_*`).
The switch catalogue test named on LR-020 SW-1 to SW-9 was renamed again when the registry grew to 50
(`All_fifty_switches_...`) and is corrected. The RealDb tests named on Built, needs TEST check rows
(`ReversalRealDbTests`, `HistoricalOnboardingRealDbTests` and the Wave C ones) skip without Docker; the migration they
need now exists, so they can run on any machine with Docker.

**What this check changed in Wave D.** The register's rules were applied to every Wave D row:
- Core banking's own behaviour seen only through the CRMS's simulator is not Pass. LR-013 FT-007 and CBS-019 (core
  banking's undo) and FT-008 (the goodwill credit) moved from Pass to Built, needs TEST check (checks AC and REV). LR-013
  CBS-020 stays Pass: the CRMS sends no second undo, which is the CRMS's own guard; the race is check AD.
- A Both row is met only when both halves pass. LR-016 FAC-018 (the Excel statement) and LR-017 P-FEED (the portal's
  attribute feed) moved from Pass to Partial: the CRMS half passes; the portal half is not evidenced.
- A row waiting on a BOA decision is Partial. LR-017 P-METRICS ("Built; the bases are defaults awaiting BOA") is now
  Partial, as LR-015 H-CUT already was.
- LR-017 P-ROLES moved from Pass to Partial: while writing check AB it was found that **Admin > Users** does not offer the
  two new roles, ProgrammeManager and RecoveryOfficer (the seeder creates them; the screen's list is fixed in
  `Users.razor`). The role rules themselves pass.
- LR-017 DOD-13 (staging performance and UAT) was Not started in a wave that is now built; it is Not done, with why.
- LR-014 DOD-01 is Done (document) with its commit (75c9e995). Rows that said "no migration yet" or "needs the LR-014
  migration" (LR-014 REV-R005, CONC-COR, REV-007, DOD-13; LR-015 H-TBL; LR-017 P-TBL) now name `LoanRepaymentWaveD1`
  (8a4c2536) and stay Built, needs TEST check until it is applied (check AB).
- LR-020 SW-5, SW-6 and SW-9 now say what reads them since Wave D, with the tests that prove each switch gates its feature
  (`SW_5_*`, `FINANCIAL_REVERSAL_ENABLED_off_*`, the portfolio snapshot and feed tests).
- Rows that needed a TEST step now name the new checks AB to AG.

**Counting.** The Wave column is read as it stands. A row marked with two waves counts once, in the later one: "A, B"
and "B (A part)" in Wave B (as before), and "A, D", "B, D" and "C, D" (30 LR-016 rows whose CRMS half began in an
earlier wave and whose statement half is Wave D) in Wave D. Earlier summaries counted those 30 rows in both their first
wave and Wave D, so the Wave A, B and C totals below are smaller than before (Wave A 229 to 206, B 357 to 354, C 286 to
282) with no row added or removed. Statuses are counted by their first words; a Wave C row whose status reads "Pass"
or "Pass (CRMS half)" counts as Pass, "Portal half not evidenced; CRMS half ..." as Partial, and the Wave B rows reading
"Pass (test, simulator)" (LR-003 booking rows proven with the simulator standing in for core banking's answers; check R
repeats them) as Pass.

| Status | Wave A rows | Wave B rows | Wave C rows | Wave D rows |
|---|---|---|---|---|
| Pass (test) | 110 | 259 | 137 | 126 |
| Done (CRMSQA reply) | 31 | 2 | 1 | 0 |
| Done (document) | 11 | 6 | 0 | 2 |
| Built, needs TEST check | 15 | 56 | 92 | 93 |
| Partial | 37 | 31 | 52 | 90 |
| Not done | 2 | 0 | 0 | 1 |
| **Total** | **206** | **354** | **282** | **312** |

Wave C's former Not done row, LR-016 FAC-012, is Partial and marked "C, D", so it now counts in Wave D, with LR-016
OB-5, FAC-011 and DOD-05; the Wave C list below keeps them for history.

**Wave D by issue.** LR-014 (#18): 79 rows: 33 Pass, 36 Built, needs TEST check, 9 Partial (6 portal halves; REV-025, DOD-12 and PERM-COR, no per-user programme scope), 1 Done
(document). LR-015 (#19): 70 rows: 22 Pass, 36 Built, needs TEST check, 11 Partial (9 portal halves, H-CUT waiting for
BOA's cutover date, H-PROG waiting for the Wave E adapters), 1 Done (document). LR-016 (#20):
71 rows: 2 Pass, 3 Built, needs TEST check, 66 Partial (65 are pages and exports the portal shows, whose CRMS half
passes; OB-4 waits for a real certification on TEST). LR-017 (#21): 74 rows: 62 Pass, 8 Built, needs TEST check, 3
Partial (P-METRICS, P-PERF, P-FEED), 1 Not done (DOD-13). Wave D rows of other issues, 18: LR-001 INV-15,
LR-003 BI-15, LR-004 BR-009, LR-005 AC-06, LR-006 INV-05, LR-013 CBS-020 and DOD-09 Pass; LR-005 SL-REV, SL-T14, LR-010 CS-REV, DOD-09, LR-011 MX-REV, MIX-020, LR-013 FT-007, FT-008, REV-POST and
CBS-019 Built, needs TEST check; LR-011 MIX-021 Partial (portal half). Of the 90 Partial Wave D rows, 82 are the portal's
half not evidenced; the other eight are LR-014 REV-025, DOD-12 and PERM-COR, LR-015 H-CUT and H-PROG, LR-016 OB-4, and LR-017 P-METRICS and P-PERF.
Every one is listed with what is left under "Wave D rows that are not Pass".

**The Wave C check (earlier on 2026-12-08).** Checked against `loan-repayment` at db458f69 (Waves A, B and all of Wave C merged; migrations up to
`20261207161355_LoanRepaymentWaveC3`, LR-009 needed none) plus that check's register commit, which changed documents only. Build:
`dotnet build CRMS.slnx` succeeded with 0 errors. Tests: `dotnet test CRMS.slnx --filter
"FullyQualifiedName!~LiveIntegration&FullyQualifiedName!~RealDb"`: Domain 545/545, Application 487/487, API 24/24,
Infrastructure 1402 passed, 2 failed (the known `ComprehensiveDataSeederTests`), 1 skipped (`EmailTemplatePreviewTests`,
manual) of 1405. No RealDb test ran (no Docker on the development laptop), and no test called the core banking
sandbox.

**A date the tests depended on (db458f69).** The first run of this check, on 2026-12-08 at 1bccab43, failed 277 tests
besides the two known ones. The approval and booking test harnesses fix their clock at 2026-12-07 09:00 UTC, but the
approval matrix and servicing policy seeders dated version 1 from the machine's date, so from 2026-12-08 no matrix was
in force at the tests' time ("No approval matrix is in force"); and the RH-SHF booking handler dates a disbursement by
the real clock, so the booking harness's simulator refused every booking as disbursed in the future. Nothing in the
product was wrong. db458f69 lets both seeders take an optional clock (only tests pass one; startup still seeds from the
real date) and keeps the booking simulator's date no earlier than the machine's. The run above is after that fix; every
Wave A, B and C row's evidence is from it.

**Wave C on this branch.** Merged on 2026-12-07, in this order: the Wave B follow-ups (lr/followups), the #15 review
fixes (lr/mixedfix), LR-007 GMP batches (#11, lr/gmpbatch), LR-008 e-WR and valuation (#12, lr/ewr) and LR-010 cash
and the collection-account route (#14, lr/cash), after LR-011 mixed repayment (#15, lr/mixed). Their tables are in
`LoanRepaymentWaveC2` (#15) and `LoanRepaymentWaveC3` (#11, #12, #14); there is no C1. LR-009 (#13, grain posting,
lr/grainpost) was merged last, on 2026-12-08, with no conflicts and no schema change; it took 10 rows from Wave D and
from no wave into Wave C, so LR-009 now has 58 rows. See "Wave C integration" under the build notes for what the merge
joined up.

How the statuses were checked: the run above was written as TRX results, and every test named on every Pass row (Waves
A, B, C and the Wave D rows that pass) was looked up in them, a name ending in `*` as a prefix: each one ran and
passed. All 1,090 `Class.Method` names on the rows of Waves A to D exist in the test sources (471 of them on Wave C
rows); 18 LR-012 names that were used as prefixes now end in `*`. The one stale name found, the switch catalogue test named on LR-020 SW-1 to SW-9 (renamed
`All_forty_nine_switches_...` when the registry grew to 49), is corrected, and those rows now say what reads each
switch. The RealDb tests named on Built, needs TEST check rows
(`ReservationRealDbTests`, `GrainOffsetRealDbTests`, `CommodityRealDbTests`, `CollectionRouteRealDbTests`) skip without
Docker. Rows that are only proven by a database race, a browser or the sandbox are **Built, needs TEST check** even
where an in-memory test passes. On that rule LR-011 MIX-R003 (core banking's waterfall, so far seen only through the
simulator's port of it) moved from Pass to Built, needs TEST check, and so, after the #15 review, did MX-OVERPAID and
MIX-008 (core banking's OVERPAID status, its overpaid figure and creditBalanceRefund, so far seen only through the
simulator); the nightly-debit rows of LR-010 that rest on
the Wave A read-back (CH-C, CH-E, CS-FAILED, CT-01, CT-02, CT-10, CT-14) are Built, needs TEST check rather than Pass.

This check applied the same rules to every Wave C row. It moved 13 rows off Pass, and settled three LR-007 rows whose
status fitted no column: LR-011 MIX-001 (the split of a cash
repayment is core banking's waterfall, seen only through the simulator) and LR-008 WR-006, WR-008 and QCONS (the race
each one names is stopped by a unique index or concurrency token, proven only on MySQL, as EWR-006 and EWR-019 already
were) to Built, needs TEST check; LR-008 WR-001 to WR-005 and WR-007, whose own text said the portal half is not
evidenced, to Partial, with LR-008 DOD-02 to DOD-04, which pointed at them; and LR-007 API-GMP and GMP-019 ("Pass for
the CRMS half") and DOD-01 (a bare "Built") to Partial. LR-008 DOD-02 to DOD-06 said "see WR-001" and the like; they
now name the components and tests themselves.

At that check Wave C had 286 rows, not 224: the #11, #12 and #14 builders moved rows the CRMS now builds a half of from no wave
(—) to C. Changes at the integration: LR-001 INV-05 and LR-005 SL-T11 and SL-T12 moved to Pass, LR-005 SL-ROUTE-A to
Built, needs TEST check, and LR-005 SL-X7 and LR-016 OB-5, FAC-011 and DOD-05 to Partial, because the grain and cash
intakes they waited for are now merged. By issue: LR-007 has 23 Pass, 22 Built, needs TEST check and 3 Partial; LR-008
39 Pass, 9 Built, needs TEST check and 10 Partial; LR-009 15 Pass, 22 Built, needs TEST check and 21 Partial (the portal halves); LR-010 15 Pass, 24 Built, needs
TEST check, 4 Partial and 1 Done (CRMSQA reply); LR-011 30 Pass, 12 Built, needs TEST check and 11 Partial. The Wave C
rows of other issues: LR-001 (2 Pass, 1 Partial), LR-005 (4 Pass, 3 Built, needs TEST check, 1 Partial), LR-013 (9 Pass
for the posting side, 1 Partial) and LR-016 (3 Partial, 1 Not done).

Of the Partial rows, 45 in Wave A and 22 in Wave B are rows the CRMS shares with the portal where the CRMS half
passes its test and only the portal's half is unproven. In Wave C most Partial rows are the same (portal half not
evidenced). All of them are listed with what is missing.

Rows outside Waves A to D:

| Wave | Not started | Pass (test) | Partial | Done (CRMSQA reply) | Not done | Total |
|---|---|---|---|---|---|---|
| E | 281 | 2 | 0 | 0 | 3 | 286 |
| — | 26 | 0 | 33 | 1 | 1 | 61 |

The two Wave E rows that pass are LR-017 PORT-019 and PORT-020: the portfolio's attribution of CPF and NAPEIFP
facilities, whose facilities come from LR-019. The Partial rows with no CRMS wave are portal rows whose CRMS side is
tested: LR-004 BR-008, LR-006 INT-019, INT-021 to INT-024, LR-011 MIX-010 (the CRMS refuses a second reservation for an
allocation ID; the tonnes are the portal's) and the LR-007 rows that read "Portal half not evidenced; CRMS half ...". LR-011 MIX-009
(reclassifying excess grain tonnes) is Not done: portal-side. The "—" Not started rows are portal-only rows, such as
LR-014 PT-REVREF (the portal stores its own reversal bank reference), and BOA decisions.

Things a passing test here does not cover:
- No page has been opened in a browser: Financial Controls, My approvals, Approval Matrix, Acting Assignments, Product
  Versions, Posting queue, Posting Account Mappings, Booking Reconciliation, Servicing Reconciliation, the Repayments tab
  and its panels (schedule versions, corrected repayments, the FAC dashboard and statements card), Grain intake and the
  allocation page, the three cash screens, and Wave D's **Reversals and cancellations**, **Exception register** and the
  thirteen **Portfolio** pages. Mixed repayment, warehouse receipts, valuation and historical onboarding have no staff
  screen; staff use their APIs (`api/crms/facilities/{id}/mixed-repayment`, `api/crms/commodity`,
  `api/crms/historical-onboardings`).
- The nine loan repayment migrations (WaveA1 to A4, B1, B2, C2, C3 and D1) have been applied to no database by this
  branch. Waves A to C are on TEST; `LoanRepaymentWaveD1` is applied by the first deploy that carries it (check AB).
- No test builds the real dependency-injection container, so the Wave D services and the two new background services
  (corrections, portfolio reporting) are proven wired only by the app starting on TEST (check AB).
- The portal endpoints are tested through their handlers and the inbound guard, and the HTTP controllers through the
  OpenAPI document test.
- Every Wave B, C and D behaviour officers or the portal see is behind a switch that is registered off, and with every
  switch off the tests show the old behaviour runs unchanged. Wave D added one switch, `FacLoanStatementsEnabled`, and
  reads three registered in Wave A: `FinancialReversalEnabled` (LR-014), `HistoricalFacilityOnboardingEnabled` (LR-015)
  and `PortfolioFinancialReportingEnabled` (LR-017, for the whole environment). The exception is invisible bookkeeping
  that runs without a switch (the facility record and its back-fill, and the booking actions routed by their seeded
  default rules while the approval matrix in force does not name them; no matrix version is written by the system): an
  accepted deviation awaiting the user's confirmation (LR-003 FR-019, AC-17).
- **Admin > Users** now offers the two roles LR-017 added (ProgrammeManager, RecoveryOfficer), since 76d4d76f; see LR-017 P-ROLES.
- The written assessments are in `docs/loan-repayment/assessment/`: for LR-001 (code and database inventory with the
  sequence diagrams, RH-SHF integration matrix, multi-programme engine, security and controls review, risk register and
  test strategy; they describe the code at b128ff04), LR-014 (corrections, Deliverables A to D) and LR-015 (source of
  truth per financial component).

TEST checks are in `docs/loan-repayment/test-environment-checks.md`: A to S for Waves A and B (M to S were added for
Wave B: switches (M), every two-person approval (N), a posting read back from the sandbox (O), a reschedule (P), a
drawdown (Q), a booking with an unclear outcome and a historical link (R), and the portal updates (S)); MX for the
LR-011 races; for Wave C: switches (T), grain offset from the portal (U), grain posting (GRAINPOST), the
nightly debit (V), the collection-account route (CASH), GMP allocation intake (GMP), warehouse receipts (EWR), the mixed
reservation race through the real routes (W, now runnable: #11 and #14 reserve through the one ledger), a refund (X),
one grain offset from the e-WR to core banking with two people at every step (Y), cash suspense with the four-stage
allocation, the release to BOA operations and the non-binding payment notice (Z), and every kind of release:
reservation room, held tonnes, valuations and pledges (AA); and for Wave D: the builders' REV (reversals on the sandbox),
HIST (historical onboarding step by step) and FAC (statements against the sandbox), and, added with this check, the
migration, switches, settings and roles (AB), a reversal approved by four different people and read back from core
banking (AC), the double-reversal race and a transaction already reversed (AD), a historical loan certified with no one
approving their own work and what the Repayments tab, portal and portfolio show before and after (AE), statement and
export downloads through signed links and their masking (AF), and the portfolio pages against core banking, with
timings (AG).

### Wave A rows that are not Pass

**Done (CRMSQA reply).** Answered in writing on the issue; no code: LR-001-B, LR-001-C, LR-001-D, LR-001-E, LR-001-G, LR-001-H, LR-001-K, LR-001 D01, LR-001 D04, LR-001 D05, LR-001 D06, LR-001 D08, LR-001 D09, LR-001 D13, LR-001 D15, LR-001 AC-01, LR-001 AC-03, LR-001 AC-04, LR-001 AC-05, LR-001 AC-07, LR-001 AC-08, LR-001 AC-09, LR-001 AC-12, LR-001 AC-13, LR-001 AC-14, LR-001 AC-15, LR-005 SL-M78, LR-005 AC-01, LR-005 AC-02, LR-006 L6-OWN, LR-006 DOD-01.

**Done (document).** A written assessment or design in this repository, named in the row:

| Row | Document |
|---|---|
| LR-001-A | docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md (baseline, modules, booking and balance path, tables, APIs, workers, pages, dependencies, each classified) |
| LR-001-I | docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md (field-by-field: no FAC field in a shared rule; one RH-SHF-flavoured nullable column, ApprovedEopAmount, noted) |
| LR-001-J | docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md (control matrix, review of every area, six findings for BOA, incl. SystemAdmin as a second person on control changes and trails append-only in code only) |
| LR-001 D02 | docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md |
| LR-001 D03 | sequence diagrams in docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md sections 3.2 (credit decision to booked loan) and 3.3 (balance path) |
| LR-001 D10 | docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md (options A and B compared in section 5) |
| LR-001 D11 | docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md section 1 |
| LR-001 D12 | docs/loan-repayment/assessment/lr-001-risks-and-test-strategy.md, D12 |
| LR-001 D14 | docs/loan-repayment/assessment/lr-001-risks-and-test-strategy.md, D14 (layers, reconciliation testing, release gates) |
| LR-001 AC-10 | docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md section 4 (the adapters themselves are LR-019, Wave E) |
| LR-001 AC-11 | docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md (control matrix and the 18 invariants, each with its passing test or wave) |

**Built, needs TEST check.** The code and its unit tests are in; only real MySQL, a browser or the sandbox can prove the rest. The checks are in docs/loan-repayment/test-environment-checks.md.

| Row | What is left |
|---|---|
| LR-002 SEC-06 | check E in docs/loan-repayment/test-environment-checks.md |
| LR-002 CP-13 | check E in docs/loan-repayment/test-environment-checks.md |
| LR-003 FIX-02 | checks A and B |
| LR-005 SL-R08 | check C in docs/loan-repayment/test-environment-checks.md (sequential repeat passes; two reads at once need MySQL) |
| LR-005 SL-IDEM | check C in docs/loan-repayment/test-environment-checks.md |
| LR-005 SL-DB | check A in docs/loan-repayment/test-environment-checks.md (migrations not yet applied to any database) |
| LR-005 SL-T08 | check C in docs/loan-repayment/test-environment-checks.md |
| LR-005 SL-X3 | check C in docs/loan-repayment/test-environment-checks.md |
| LR-005 AC-03 | checks C and D in docs/loan-repayment/test-environment-checks.md |
| LR-005 AC-07 | checks C and G in docs/loan-repayment/test-environment-checks.md |
| LR-005 AC-12 | docs/loan-repayment/test-environment-checks.md A to G stand in for the RealDb suites; no read-back RealDb test was written |
| LR-006 INV-01 | check E in docs/loan-repayment/test-environment-checks.md |
| LR-006 INV-03 | check C in docs/loan-repayment/test-environment-checks.md |
| LR-006 INV-04 | check C in docs/loan-repayment/test-environment-checks.md |
| LR-006 DOD-11 | checks C and D in docs/loan-repayment/test-environment-checks.md; no RepaymentEventRealDbTests written |

**Partial, CRMS half passes, portal half not evidenced.** LR-001 D07 (docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md); LR-001 INV-17 (the CRMS sends only core banking's figures); LR-002 AP-06 (the FACILITY_BOOKED block carries no supply instruction; CREDIT_APPROVED unchanged); LR-002 XP-RHSHF (FAC borrower, offer link, the offer governs over the EOP, no farmer or supplier principal); LR-005 SL-Q2 (drawn principal comes only from core banking's disbursement; no CRMS path takes #75/#78 payments); LR-005 SL-Q3 (read-only reads of the FAC's own facilities); LR-005 SL-X6 (drawn principal is core banking's disbursement only); LR-006 L6-SUPPLY (no update carries a supply, distribution, invoice, payment-batch or season-policy field; CREDIT_APPROVED unchanged); LR-006 L6-SEC (own facilities only; corrections need two people); LR-006 L6-ORDER (per-family version streams with no gaps, schedule versions only go up, nothing goes before FACILITY_BOOKED); LR-006 INV-09 (no cross-FAC read); LR-006 INT-002 (portal read tested); LR-006 INT-009; LR-006 INT-012; LR-006 INT-013; LR-006 INT-014 (sent once; concurrent case is check D on TEST); LR-006 INT-015; LR-006 INT-016 (an unknown booking outcome is held with its repayments; since LR-013 an unknown posting outcome is held and never resent); LR-006 INT-018 (forced stale read tested); LR-006 INT-025 (replay from stored events); LR-006 DOD-05 (sequential repeat; concurrent case is check D on TEST); LR-006 DOD-06 (original kept, reversal linked); LR-006 DOD-07 (no cross-FAC read); LR-016 FAC-R003 (own facilities only); LR-016 FAC-R007 (only posted transactions count); LR-016 DISP (unavailable with no figures, never zero); LR-016 SEC16 (isolation, no notes, writes refused, per-consumer rate limit behind PortalInboundLimits); LR-016 FAC-004 (portal read tested); LR-016 FAC-005 (core banking's balance); LR-016 FAC-006 (forced stale read tested); LR-016 FAC-007 (never zero); LR-016 FAC-008 (active schedule served); LR-016 FAC-010 (recorded and sent once); LR-016 FAC-013 (failed debits kept apart from repayments); LR-016 FAC-014 (reversed repayment kept and marked); LR-016 FAC-020 (another FAC's case is 404); LR-016 FAC-021 (wrong or unknown id answered the same 404); LR-016 FAC-026 (sent once; check D on TEST); LR-016 FAC-027 (MISMATCH status served); LR-016 FAC-028 (a write is refused); LR-016 DOD-02 (portal read tested); LR-016 DOD-03 (core banking's figures only); LR-016 DOD-06 (pending kept apart); LR-016 DOD-09 (no cross-FAC read); LR-016 DOD-11 (as-of time sent, forced stale read tested).

**Partial, for another reason.**

| Row | What is missing |
|---|---|
| LR-001-F | CRMS half done (docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md: channels, identifiers, ten functional areas, statuses, events, failure handling); the portal team's own mapping (M1/M2) and portal issues #22, #38, #41, #48, #50, #73 not evidenced here |
| LR-001 AC-06 | CRMS half done (docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md); the portal's half is its own M1/M2, not evidenced |
| LR-003 FR-014 | read-back runs only for a facility with a core banking loan (test passes); the grain offset (LR-009) posts only to an active booked loan and holds an offset whose loan was settled since approval (GrainRepaymentTests.GR_REVAL_and_GR_004_a_loan_settled_after_approval_holds_the_offset_and_nothing_is_posted, 005e52f4); cash (LR-010) is merged; Partial until both are checked on TEST |
| LR-003 AC-17 | every behaviour change is behind a two-person switch, off (tests pass). Accepted deviation, awaiting the user's confirmation: the facility record and its startup back-fill run without a switch; and while the approval matrix in force does not name the three booking actions, they are routed by their seeded default rules, read at the time and shown on Approval Matrix as defaults (no version is written) |
| LR-005 SL-R04 | the split is mirrored as core banking applied it, and each approved product version records core banking's repayment strategy, a change to which needs a new version (tests pass for the rate; none changes the order itself); BOA has set no CRMS allocation policy |
| LR-005 SL-R10 | projected (not yet due), confirmed, due and overdue are separate (test passes); a disputed figure has no amount: open differences are counted, not valued, and since LR-014 a disputed figure is an exception in the one register with its money at stake (FinancialExposure), but the projection does not total it |
| LR-005 SL-EV | booked, disbursed, accrued, charged, confirmed (allocation inside it), reversed, adjusted and settled, each marked operational, confirmed or posted (test passes); reschedules are now recorded as schedule versions (LR-004) but the timeline does not list them as restructured events; indicative is only the CRMS estimate, which is not a loan event; the timeline is not yet shown on a screen |
| LR-005 SL-ALLOC | core banking's order is mirrored and versioned with each product version (LR-002); the priority, over- and prepayment and reversal treatment per version wait for BOA's allocation policy |
| LR-005 AC-04 | core banking's repayment strategy is part of each approved product version (LR-002); BOA has not set a CRMS allocation policy to version |
| LR-005 AC-11 | RH-SHF portal reads never serve another track (test passes); CPF and NAPEIFP do not exist yet (Wave E) (Wave E: now Pass with LR-019 slices A and B, lr/cpf and lr/napeifp) |
| LR-006 L6-SEM | Wave A sends only posted and reversed repayments, held back while the loan does not reconcile (tests pass); LR-011 adds REPAYMENT_RESERVED, kept apart from posted; REPAYMENT_RECEIVED/HELD/REJECTED come from the grain and cash intakes (#11, #14); a grain offset's REPAYMENT_CONFIRMED and REPAYMENT_REVERSED name the allocation and are raised once per transaction (GrainRepaymentTests.GR_028_and_DOD_02_*, GR_016_and_GR_021_and_GR_L5_and_DOD_07_*; 005e52f4); portal half not evidenced |
| LR-006 L6-WEBHOOK | CRMS half passes (four switches, all off); the portal's replay window and constant-time check, and the agreed V1 retirement date, are not evidenced |
| LR-006 L6-PERF | indexed, bounded, dead-lettered and watched (tests pass); no load test or p95 targets, which need measured staging workloads |
| LR-006 DOD-10 | with every switch off the old behaviour runs (tests pass); no before/after regression run on TEST; portal half not evidenced |

**Not done.**

| Row | Why |
|---|---|
| LR-018 L18-WEBHOOK | production delivery waits on the portal pointing at the production CRMS (#10 reply item 1) and a confirmed delivery; no CRMS code change |

### Wave B rows that are not Pass

**Done (CRMSQA reply).** Answered in writing on the issue; no code: LR-004 DOD-01, LR-012 DOD-01.

**Done (document).** A written assessment or design in this repository, named in the row:

| Row | Document |
|---|---|
| LR-002 AP-01 | no second product, borrower or facility model; versions and mappings are added beside `LoanProduct` (docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md section 2) |
| LR-002 AC-01 | see AP-01 |
| LR-004 DOD-02 | docs/loan-repayment/lr-004-schedules.md sections 3 to 5 |
| LR-013 GL-ASSESS | docs/loan-repayment/lr-013-posting.md part A |
| LR-013 DOD-01 | docs/loan-repayment/lr-013-posting.md part A |
| LR-013 DOD-02 | docs/loan-repayment/lr-013-posting.md ownership matrix |

**Built, needs TEST check.** The code and its unit tests are in; only real MySQL, a browser or the sandbox can prove the rest. The checks are in docs/loan-repayment/test-environment-checks.md.

| Row | What is left |
|---|---|
| LR-001 INV-10 | check L (in-memory and simulator tests pass; the race needs MySQL) |
| LR-002 SEC-01 | check I in docs/loan-repayment/test-environment-checks.md |
| LR-002 SEC-02 | check I |
| LR-002 SEC-09 | check I (in-memory tests pass) |
| LR-002 CP-15 | check I |
| LR-002 AC-11 | check I |
| LR-002 AC-13 | migration LoanRepaymentWaveB1 written (not yet applied); checks A, I and M and a browser pass of Admin > Product Versions |
| LR-003 FR-011 | check K |
| LR-003 FR-012 | check K |
| LR-003 BI-06 | check Q step 7: core banking's real command log (GET /audits) for a rejected, a deleted and an approved held drawdown; the CRMS's handling passes against the simulator (CoreBankingHoldTests) |
| LR-003 BI-04 | check K |
| LR-003 BI-05 | check K (unit test passes) |
| LR-003 BK-07 | checks B and K |
| LR-003 BK-21 | check K (sequential cases pass) |
| LR-003 BK-28 | check K (unit test passes) |
| LR-003 AC-06 | check K |
| LR-003 AC-07 | check K |
| LR-004 DB-REQ | J in docs/loan-repayment/test-environment-checks.md (model test passes; migration LoanRepaymentWaveB1 written, not yet applied) |
| LR-004 AM-021 | J (unique ActiveFacilityKey; the sequential case passes) |
| LR-004 DOD-09 | J |
| LR-004 AM-001 to AM-017, AM-M01 to AM-M07, SCOPE-1 to SCOPE-3, DOD-05, DOD-06 (29 rows) | passed only against the in-memory CoreBankingSimulator, which ports core banking's generator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run on BOA's test products (lr-004-schedules.md section 6), with the user's permission |
| LR-006 INV-02 | checks B, K and R (unit tests pass; the race needs MySQL) |
| LR-012 MC-018 | in-memory test passes; the real-MySQL test is skipped without Docker (check H) |
| LR-012 MC-030 | in-memory tests pass; the real-MySQL test is skipped without Docker (check H) |
| LR-012 DOD-11 | written, skipped without Docker; check H on TEST |
| LR-013 CBS-R007 | check L (in-memory tests pass; the database guard needs MySQL) |
| LR-013 IDEM-POST | check L (in-memory tests pass; cross-instance protection needs MySQL) |
| LR-013 CBS-007 | check L (in-memory tests pass; the race needs MySQL) |

**Partial, CRMS half passes, portal half not evidenced.** LR-001-FC5; LR-002 CP-20; LR-002 CP-24; LR-005 SL-SCN-C; LR-006 L6-BOOKVAL (a booking that does not match its case is held, two people release it); LR-006 L6-78; LR-006 INT-001; LR-006 INT-003 (held, nothing sent); LR-006 INT-004; LR-006 INT-005; LR-006 INT-006; LR-006 INT-007; LR-006 INT-008; LR-006 INT-010; LR-006 INT-011; LR-006 DOD-02; LR-012 MC-021; LR-012 MC-027; LR-013 PT-PENDING; LR-016 FAC-R008 (ScheduleVersionsEnabled); LR-016 FAC-009 (history marks each version ACTIVE or SUPERSEDED and never serves a held one, ScheduleVersionsEnabled); LR-016 DOD-04 (versions recorded from core banking, checked against independent references on the simulator; the sandbox golden master waits for BOA's test products).

**Partial, for another reason.**

| Row | What is missing |
|---|---|
| LR-002 CP-11 | a product serves several programmes by mapping and configuration creates no liability (test passes); farmer-level relationships across CPF and NAPEIFP wait for those borrowers (LR-019, Wave E) (Wave E: now Pass with LR-019 slices A and B, lr/cpf and lr/napeifp) |
| LR-003 FR-019 | every new booking write path is behind a two-person switch, off (tests pass). Accepted deviation, awaiting the user's confirmation: the facility record (now with offer id and version on corporate and NAMP) is written on every booking, and back-filled at startup, without a switch |
| LR-004 PERF | targets in docs/loan-repayment/lr-004-schedules.md section 9; no new job; not measured until TEST |
| LR-004 DOD-03 | verified on the simulator against independent references; the sandbox run waits for BOA's test products (doc section 6) |
| LR-004 DOD-12 | every default-filter LR-004 test passes; RealDb (check J) and the sandbox run wait |
| LR-005 SL-SEC | adjust, reverse, reconcile and resolve each need their own role and a second person (tests pass); the audit read uses the same role set as view, so there is no separate audit permission |
| LR-012 A1 | CRMS half passes; the portal's use not evidenced |
| LR-012 A2 | built and tested; BOA to confirm the matrix and set the threshold and limits |
| LR-013 FT-CFG | built and tested; BOA must enter and approve the real payment types, charge and GL accounts on TEST |
| LR-013 PROG-POST | the RH-SHF and GMP rules pass; the CPF and NAPEIFP borrower structures come with their adapters (LR-019, Wave E) (Wave E: now Pass with LR-019 slices A and B, lr/cpf and lr/napeifp) |
| LR-013 PT-78FEED | the CRMS half is the existing FACILITY_BOOKED; portal half not evidenced |
| LR-013 DOD-11 | written; they run only with CRMS_REALDB_TESTS=1 (no Docker on this machine); TEST check L covers the same guards |

### Wave C rows that are not Pass

Every Wave C row is listed here unless it passes or is Done. The text is the row's own status, so the row stays the
one place that says what is left. Pass rows are not listed.

**Built, needs TEST check** (92). Proven against the CRMS's own simulator or in memory; only TEST (core banking's
sandbox, MySQL, a browser or a real BOA statement) can prove them. The check named in each row is in
`docs/loan-repayment/test-environment-checks.md`.

| Row | What is left |
|---|---|
| LR-005 SL-ROUTE-A | a grain offset is credited to the facility it names, as one repayment, against the simulator; check GMP step 5 |
| LR-005 SL-T09 | check MX (in-memory tests pass; the race needs MySQL) |
| LR-005 SL-X4 | check MX (in-memory tests pass; the race needs MySQL) |
| LR-007 CL-E | cancellation before posting passes; a posted offset is reversed through the four-stage approval and the orchestrator against the simulator only (check GMP step 6) |
| LR-007 EX-008 | an unknown outcome is held, read back, never resent, and readable by allocation id (tests pass against the simulator); check GMP |
| LR-007 WF-F | confirmed only from core banking's read-back (simulator); check GMP step 5 |
| LR-007 DBINV | in-memory tests pass; the unique indexes and constraints hold only on MySQL (GrainOffsetRealDbTests.*, skipped without Docker; check GMP) |
| LR-007 OFFSET-CAP | the cap is read live from core banking; proven against the simulator only (check GMP step 4) |
| LR-007 ST-01 | in-memory test passes; the staging run is UAT (check GMP steps 1 and 2) |
| LR-007 ST-05 | success and refusal against the simulator only; check GMP |
| LR-007 ST-07 | built in Wave C on the grain path (a reconciled offset can also be reversed through the LR-014 correction workflow, CorrectionChannelTests.REV_013_*); simulator only, check GMP step 6 |
| LR-007 ST-09 | the engine and the grain flow pass in-memory; the staging run is UAT |
| LR-007 GMP-004 | in-memory tests pass; the unique indexes on MySQL are check GMP |
| LR-007 GMP-013 | one repayment under the GMP offset payment type against the simulator; check GMP step 5 on the sandbox |
| LR-007 GMP-015 | simulator only; check GMP |
| LR-007 GMP-017 | built in Wave C for grain; the compensating records hold against the simulator; check GMP step 6 |
| LR-007 GMP-018 | built in Wave C for grain; simulator only (core banking has no double-reverse guard of its own); check GMP |
| LR-007 GMP-021 | in-memory tests pass; the real race is GrainOffsetRealDbTests.GMP_021_* (skipped without Docker) and check GMP step 8 |
| LR-007 GMP-022 | in-memory test passes; the real-MySQL test is skipped without Docker (check GMP) |
| LR-007 GMP-023 | in-memory test passes; two hosts at once needs MySQL (check GMP) |
| LR-007 DOD-03 | in-memory tests pass; real MySQL skipped without Docker (check GMP) |
| LR-007 DOD-08 | reconciles against the simulator; check GMP step 7 |
| LR-007 DOD-09 | the grain reversal keeps its history (simulator); LR-014 reversals of other kinds are built (ReversalTests) |
| LR-007 DOD-10 | in-memory test passes; real MySQL skipped without Docker (check GMP step 8) |
| LR-007 DOD-11 | written, skipped here (no Docker on the development laptop); run with CRMS_REALDB_TESTS=1 after the integrator's migration |
| LR-008 WR-006 | encumbered receipts held; pledge register with two officers to pledge and release, never both security and settlement grain (tests pass in memory). "Pledged once" under a race rests on the unique live-pledge index, proven only on MySQL (CommodityRealDbTests.WR_006_*, check EWR) |
| LR-008 WR-008 | one record per (exchange, receipt) and tonnes valued once (tests pass in memory); the unique key under a race is proven only on MySQL (check EWR). The route exclusivity itself is LR-007's register |
| LR-008 QCONS | valuations never pass the accepted tonnes (tests pass in memory); "transactionally" rests on the receipt concurrency token, proven only on MySQL (CommodityRealDbTests.EWR_019_*, check EWR). The route claim itself is LR-007's register |
| LR-008 EWR-006 | in memory the handler refuses it (test passes); the unique index only on real MySQL (check EWR) |
| LR-008 EWR-011 | applied once in memory (tests pass); the unique index only on real MySQL (check EWR) |
| LR-008 EWR-019 | the in-memory concurrency token refuses the second save (test passes); real MySQL is check EWR |
| LR-008 DOD-08 | see EWR-006 |
| LR-008 DOD-09 | see EWR-019 |
| LR-008 DOD-12 | written, not run (no Docker here); check EWR repeats them on TEST |
| LR-009 GR-INSTR | proven against the simulator; core banking accepting the `CRMS-GO-` externalId and refusing a repeat is check GRAINPOST |
| LR-009 GR-CBS | simulator; check GRAINPOST |
| LR-009 GR-IDEM | in-memory tests pass; the RealDb tests need Docker (not run); check GRAINPOST |
| LR-009 GR-L5 | simulator; check GRAINPOST |
| LR-009 GR-RESOLVE | simulator; check GRAINPOST |
| LR-009 GR-012 | in-memory test passes; the RealDb test needs Docker (not run) |
| LR-009 GR-013 | in-memory test passes; the RealDb test needs Docker (not run) |
| LR-009 GR-014 | simulator; check GRAINPOST |
| LR-009 GR-015 | simulator; checks O and GRAINPOST |
| LR-009 GR-017 | simulator; check GRAINPOST step 5 |
| LR-009 GR-018 | simulator (core banking cannot be made to post a different amount on TEST on purpose) |
| LR-009 GR-019 | in-memory test passes; the RealDb test needs Docker (not run) |
| LR-009 GR-021 | simulator; no TxnReadbackRealDbTests exist |
| LR-009 GR-022 | simulator; check GRAINPOST step 7. The general reversal workflow (LR-014) is built: CorrectionChannelTests.REV_013_* |
| LR-009 GR-023 | simulator (core banking's undo has no double-reverse guard; the CRMS's is the only one) |
| LR-009 DOD-05 | in memory (real MySQL is check L and GRAINPOST) |
| LR-009 DOD-06 | simulator |
| LR-009 DOD-07 | simulator |
| LR-009 DOD-08 | simulator; check GRAINPOST |
| LR-009 DOD-09 | simulator; the general reversal workflow (LR-014) is built |
| LR-009 DOD-11 | in-memory test passes; the RealDb test needs Docker (not run) |
| LR-009 DOD-12 | written, not run (no Docker); check GRAINPOST |
| LR-010 CH-A | imported, matched, reserved, approved by two, posted and reconciled against the simulator (test passes); a real BOA statement and the sandbox posting are TEST's. Off until CashCollectionAccountRoute and the bank's setting are on |
| LR-010 CH-C | check V (a teller deposit is read back as its own channel against the simulator) |
| LR-010 CH-E | check V (tests pass against the simulator; only the sandbox shows the real run history) |
| LR-010 CH-F | CSV and MT940 read, file fingerprinted, nothing confirmed by import (tests pass); a real BOA statement file is TEST's |
| LR-010 CS-PARTIAL | a partial collection receipt or core banking repayment leaves the rest owing and the loan active (tests pass against the simulator) |
| LR-010 CS-OVER | on the collection route only what the loan owes is posted and the rest held in suspense, never a negative balance or a fee (tests pass against the simulator) |
| LR-010 CS-RECON3 | all three legs pass against the simulator, and the cash differences never clear on the nightly read-back (test runs a reconcile pass after raising one); the sandbox mirror is TEST's |
| LR-010 CS-IDEM | in-memory tests pass; the real-MySQL tests are written and skip without CRMS_REALDB_TESTS (Docker is not run here) |
| LR-010 CS-FAILED | check V (tests pass against the simulator; the sandbox run history and the Repayments tab in a browser) |
| LR-010 CT-01 | check V (simulator only) |
| LR-010 CT-02 | check V (the retry next night is core banking's; simulator only) |
| LR-010 CT-03 | check V (the simulator posts the part-payment as the sweep would; the sweep itself is core banking's and BOA's setting) |
| LR-010 CT-04 | check MX step 3 (the overpayment is held against the simulator; a real sweep needs the sandbox) |
| LR-010 CT-05 | check MX step 3 (simulator only) |
| LR-010 CT-06 | what is owed is posted, the excess held in suspense, received = applied + not applied (tests pass against the simulator) |
| LR-010 CT-07 | in-memory tests pass; the real-MySQL tests skip here |
| LR-010 CT-10 | check V (simulator only) |
| LR-010 CT-14 | the mirror tells grain from cash (test passes) and grain offsets now post as FT-003 (#11 merged); the Repayments tab has not been opened in a browser (check GMP step 5) |
| LR-010 DOD-02 | tests pass against the simulator; a real statement and run history are TEST's |
| LR-010 DOD-04 | as CT-07 |
| LR-010 DOD-05 | the split is core banking's own (simulator); the sandbox's waterfall is TEST's |
| LR-010 DOD-06 | as CS-PARTIAL and CS-OVER |
| LR-010 DOD-08 | as CS-RECON3 |
| LR-010 DOD-12 | five real-MySQL tests written; they skip without CRMS_REALDB_TESTS and Docker, which is not run here |
| LR-011 MIX-R003 | the CRMS carries core banking's split and computes none (test passes against the simulator's waterfall); only check O / MX on the sandbox shows core banking's own |
| LR-011 MIX-R004 | the in-memory tests pass (the loan total's concurrency token); the check constraint and a losing save writing nothing need real MySQL (check MX) |
| LR-011 MIX-R006 | in-memory test passes (one reservation and one posting per source); the unique index under two hosts is check MX |
| LR-011 MX-D | in-memory tests pass; the cross-host race is check MX |
| LR-011 MX-CONC | in-memory tests pass; real MySQL is check MX |
| LR-011 MX-OVERPAID | tests pass against the simulator only (core banking's OVERPAID status, its overpaid figure and creditBalanceRefund); since the #15 review a refused refund is retried under a fresh approval and posting, a later or grown overpayment gets its own case, an Overpaid loan goes back to Active when core banking does, and it still settles with the switch off. Check MX shows core banking's own on TEST |
| LR-011 MIX-001 | the CRMS reserves, posts once and records core banking's split (test passes against the simulator); the split itself is core banking's waterfall, proven only on the sandbox (check O) |
| LR-011 MIX-008 | the approved suspense treatment passes (CRMS only); the overpayment refund through creditBalanceRefund, and its retry after a refusal, are seen only against the simulator (check MX) |
| LR-011 MIX-011 | in-memory test passes; the unique index under two hosts is check MX |
| LR-011 MIX-012 | in-memory test passes; check MX on real MySQL |
| LR-011 MIX-013 | in-memory tests pass; check MX on real MySQL |
| LR-011 MIX-027 | in-memory test passes; a container restart is check MX; portal half not evidenced |

**Partial** (55 at the Wave C check; LR-016 OB-5, FAC-011 and DOD-05, marked "C, D", now count in Wave D, OB-5 as Pass).

| Row | What is missing |
|---|---|
| LR-001 INV-09 | the CRMS never values the same tonnes twice nor pledges valued grain (tests pass, lr/ewr); the route exclusivity is LR-007 (#11) |
| LR-005 SL-X7 | Portal half not evidenced; CRMS half Pass: tonnes claimed for a cash sale can never also offset the loan (in memory; the race is check GMP step 8) |
| LR-007 API-GMP | the CRMS endpoints pass (intake, status, reconcile, reverse by CANCELLED; OpenAPI document and FAC scoping tested). Eligibility, propose and approve are the portal's and not evidenced; the staff page has not been opened in a browser (check GMP); a correction is a cancellation and a new allocation (EX-007) |
| LR-007 GMP-019 | the CRMS half passes (test): a portal maker equal to its checker is refused, and the CRMS approval refuses its requester and an administrator. The portal's own screens are not evidenced |
| LR-007 DOD-01 | the CRMS side is described on GrainOffsetService and in API-GMP; the portal's architecture is not assessed here |
| LR-008 WR-001 | the CRMS half passes (test): exchange answer or two-officer manual verification with fingerprinted evidence; no exchange adapter exists (E1); the portal half is not evidenced |
| LR-008 WR-002 | the CRMS half passes (test): entitlement not confirmed holds the receipt; the portal half is not evidenced |
| LR-008 WR-003 | the CRMS half passes (test): grain in another warehouse than the batch went to is held; the portal half is not evidenced |
| LR-008 WR-004 | the CRMS half passes (test): only the accepted tonnes are valued; the portal half is not evidenced |
| LR-008 WR-005 | the CRMS half passes (test): grade recorded at verification; a grade with no approved price is refused (E4 grade list is BOA's); the portal half is not evidenced |
| LR-008 WR-007 | the CRMS half passes (test): cancelled/expired ineligible, suspended/disputed held; the portal half is not evidenced |
| LR-008 ACC-REC | declared, delivered, accepted, rejected, valued and available kept apart; weighed (QC) stays the portal's; portal half not evidenced |
| LR-008 DOD-02 | as WR-001; the CRMS half passes (test), the portal half is not evidenced |
| LR-008 DOD-03 | as WR-002 (CRMS half passes, portal half not evidenced) and WR-006 (the unique live pledge needs check EWR) |
| LR-008 DOD-04 | as WR-004; the CRMS half passes (test), the portal half is not evidenced |
| LR-009 GR-ELIG | the CRMS half passes (eligibility at intake and again just before posting); the portal half is not evidenced |
| LR-009 GR-PART | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-CAP | the CRMS half passes (cap at reservation and again against the live outstanding just before posting); the portal's handling of the excess is not evidenced |
| LR-009 GR-L7 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-L8 | the CRMS now rechecks the e-WR and valuation itself just before posting (tests pass); the portal's own recheck is not evidenced |
| LR-009 GR-002 | the CRMS blocks it while CommodityValuationEnabled is on (tests pass); the portal half is not evidenced |
| LR-009 GR-005 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-006 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-007 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-008 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-016 | the CRMS half passes (simulator); the portal's own dedup is not evidenced |
| LR-009 GR-020 | the CRMS half passes; the portal's ordering is not evidenced |
| LR-009 GR-024 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-025 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-026 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-027 | the CRMS half passes (simulator); the portal half is not evidenced |
| LR-009 GR-028 | the CRMS half passes; the portal half is not evidenced |
| LR-009 GR-030 | the CRMS half passes (simulator); the portal half is not evidenced |
| LR-009 DOD-01 | as GR-ELIG |
| LR-009 DOD-02 | the CRMS half passes; the portal half is not evidenced |
| LR-009 DOD-03 | the CRMS half passes; the portal half is not evidenced |
| LR-010 CH-B | a two-person-approved virtual account under a collection account matches its loan first (tests pass); BOA has not set up virtual accounts, and one that credits the borrower's own account is read as CH-E |
| LR-010 CS-XPROG | grain and cash are separate sources, and an account collecting for one programme never pays another's loan (tests pass); CPF and NAPEIFP are Wave E (Wave E: now Pass with LR-019 slices A and B, lr/cpf and lr/napeifp) |
| LR-010 CS-HOWPAY | the CRMS half passes (own account masked, approved virtual accounts while the route is on); portal half not evidenced |
| LR-010 DOD-11 | as CS-XPROG |
| LR-011 MIX-R007 | one reservation per allocation id passes; the tonnes' exclusivity is LR-007's quantity ledger (Build 1, #11) and the portal's |
| LR-011 MX-B | nothing unverified is reserved (test passes); the bank-statement match is LR-010's (Build 1, #14) and the grain facts the portal's |
| LR-011 MX-XGRAIN | the CRMS reserves only what fits, holds the rest by policy and tells the portal what to cut; cutting the tonnes is the portal's |
| LR-011 MIX-002 | CRMS half passes (since the #15 review the grain component posts with the GMP offset payment type and is mirrored and reported as grain, against the simulator; the payment type core banking holds is check MX); portal half not evidenced |
| LR-011 MIX-003 | CRMS half passes; portal half not evidenced |
| LR-011 MIX-005 | CRMS half passes; portal half not evidenced |
| LR-011 MIX-015 | CRMS half passes; portal half not evidenced |
| LR-011 MIX-024 | CRMS half passes; portal half not evidenced |
| LR-011 MIX-025 | CRMS half passes; portal half not evidenced |
| LR-011 MIX-028 | CRMS half passes; portal half not evidenced |
| LR-011 MIX-030 | CRMS half passes; portal half not evidenced |
| LR-013 PT-INPUT | CRMS half passes; a grain reservation is keyed on allocationId, made only by the LR-007 grain allocation intake and answered by it on the LR-011 portal route (MixedRepaymentRequestTests.M1_the_portals_mixed_route_reserves_no_grain_itself_and_answers_a_reservation_already_held_once_per_allocation_id), and the LR-009 posting carries the allocation id as source and an externalId derived from the allocation (GrainRepaymentTests.GR_IDEM_the_allocation_externalId_is_fixed_valid_and_maps_back_to_its_allocation, 005e52f4); portal half not evidenced |
| LR-016 OB-5 | the grain events name the allocation; since the Wave D merge (lr/statements) the statement line carries the batch, commodity, quantity and valuation reference and the row is Pass (test) |
| LR-016 FAC-011 | an offset is one repayment per allocation in core banking, in the mirror and (Wave D) as one statement line, never also pending; the portal's display is not evidenced |
| LR-016 DOD-05 | cash and grain are told apart in the mirror and (Wave D) on the statement; the portal's display is not evidenced |

**Not done** (1 at the Wave C check; LR-016 FAC-012 is marked "C, D" and since the Wave D check counts as Partial in Wave D).

| Row | Why |
|---|---|
| LR-016 FAC-012 | at the Wave D merge this moved to Partial: the statement shows both parts of a mixed repayment under one group with their total (test); the older mixed-repayment summary read still has no test of its own; portal half not evidenced |

### Wave D rows that are not Pass

Every Wave D row is listed here unless it passes (rows marked "A, D", "B, D" and "C, D" included). The text is the
row's own status, so the row stays the one place that says what is left. The checks named are in
`docs/loan-repayment/test-environment-checks.md`.

**Built, needs TEST check** (93).

| Row | What is left |
|---|---|
| LR-005 SL-REV | passes against the simulator (LR-014 check REV) |
| LR-005 SL-T14 | in-memory passes; the real-MySQL run is LR-014 check REV step 1 |
| LR-010 CS-REV | a bank return reverses nothing by itself; a receipt's own posting is reversed through the four-stage approval (Wave C); since LR-014 a suspense allocation or mixed posting confirmed before the return is reversed through the correction workflow naming its CashReversalMismatch, which then clears (CorrectionChannelTests.CS_REV_and_DOD_09_*, simulator; check REV) |
| LR-010 DOD-09 | as CS-REV |
| LR-011 MX-REV | the reservation and the picture pass (MixedHistoryTests); a component is reversed through the LR-014 correction workflow without touching the other (ReversalTests.REV_014_and_TYPE_MIXED_*, simulator) |
| LR-011 MIX-020 | as MX-REV |
| LR-013 FT-007 | the CRMS's guards pass (test: another loan's or an already reversed transaction is refused); core banking's undo and adjust are seen only through the simulator (checks REV and AC). Since LR-014 a reversal may be partial and the database holds one live reversal per transaction (ReversalSlot) |
| LR-013 FT-008 | the goodwill credit posts and reconciles against the simulator; BOA's accounting rule for it is check REV step 4. LR-014 interest and charge corrections use it (ReversalTests.REV_015_*, REV_016_*) |
| LR-013 REV-POST | the reversal posting passes (test); the LR-014 reversal case (reason codes, A = O - R - P, the compensation workflow) passes against the simulator (ReversalTests); check REV |
| LR-013 CBS-019 | simulator; core banking's undo on the sandbox is check AC |
| LR-014 RC-003 | passes against the simulator; core banking's undo on BOA's sandbox is check REV step 2 |
| LR-014 RC-004 | core banking supports it (adjust, read in the core banking source); the simulator passes; grain is refused by default (tonnes cannot be split) until BOA decides |
| LR-014 REV-R002 | simulator; core banking's own read-back is check AC |
| LR-014 REV-R005 | in-memory passes; the real-MySQL tests are written and the migration exists (`LoanRepaymentWaveD1`, 8a4c2536), but they need Docker and have not run (check REV step 1, check AD) |
| LR-014 REV-R007 | simulator (timeout after commit) |
| LR-014 REV-R008 | in-memory passes; real-MySQL test written |
| LR-014 REV-R009 | simulator's journals; core banking's accounting rules on TEST |
| LR-014 REV-WF | every stage passes against the simulator; checks REV and AC on TEST |
| LR-014 PARTIAL | rules pass (test); the concurrent case needs the real-MySQL run |
| LR-014 TYPE-CASH | simulator |
| LR-014 TYPE-MIXED | simulator |
| LR-014 TYPE-INT | simulator; BOA's goodwill-credit accounting on TEST. Waivers are not used (no externalId to read back) |
| LR-014 CONC-COR | in-memory passes; the real-MySQL tests are written and the migration exists (`LoanRepaymentWaveD1`, 8a4c2536), but they need Docker and have not run (check AD) |
| LR-014 PM-NET | the figures pass against the simulator; the Repayments tab in a browser on TEST |
| LR-014 REV-003 | simulator |
| LR-014 REV-004 | simulator (adjust) |
| LR-014 REV-006 | in-memory passes; real-MySQL run outstanding (check AD) |
| LR-014 REV-007 | real-MySQL test written, not run (no Docker here); the migration exists (`LoanRepaymentWaveD1`, 8a4c2536) (check AD) |
| LR-014 REV-008 | simulator |
| LR-014 REV-009 | simulator |
| LR-014 REV-010 | simulator |
| LR-014 REV-011 | simulator (late journal) |
| LR-014 REV-012 | simulator |
| LR-014 REV-014 | simulator |
| LR-014 REV-015 | simulator; goodwill-credit accounting on TEST |
| LR-014 REV-016 | simulator |
| LR-014 REV-023 | in-memory passes; real-MySQL run outstanding |
| LR-014 REV-027 | simulator |
| LR-014 REV-028 | simulator's journals |
| LR-014 REV-029 | simulator (core banking reopening a closed loan on undo) |
| LR-014 DOD-04 | rules pass (test); concurrent case needs the real-MySQL run |
| LR-014 DOD-05 | as REV-006 (check AD) |
| LR-014 DOD-06 | simulator |
| LR-014 DOD-08 | simulator |
| LR-014 DOD-09 | in-memory passes; real-MySQL run outstanding |
| LR-014 DOD-13 | written; not run here (no Docker); the migration exists (`LoanRepaymentWaveD1`, 8a4c2536); check REV step 1 |
| LR-015 HFC-001 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HFC-004 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 H-FLOW | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 H-BAL | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 H-F1 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 H-F2 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 H-F3 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 H-REPAY | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 H-DUP | the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| LR-015 H-ACT | activation links once and posts nothing against the simulator (test passes); the two-host race is MySQL's (check HIST steps 4 and 5) |
| LR-015 H-TBL | the tables are in `LoanRepaymentWaveD1` (8a4c2536) and pass in the in-memory model; not yet applied to any database (check AB) |
| LR-015 HIST-001 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-005 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-006 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-007 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-008 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-009 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-010 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-011 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-012 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-017 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-018 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-019 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-020 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-024 | the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| LR-015 HIST-025 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 HIST-027 | the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| LR-015 HIST-028 | the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| LR-015 DOD-03 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 DOD-04 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 DOD-06 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 DOD-07 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 DOD-09 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 DOD-11 | the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| LR-015 DOD-12 | proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| LR-015 DOD-13 | the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| LR-016 MOD-6 | the files are produced from the issued figures and logged (tests); their layout needs a person to open them (TEST checks FAC step 4 and AF) |
| LR-016 FAC-017 | produced from the issued figures and logged (test); the layout needs a person to open it (TEST checks FAC step 4 and AF) |
| LR-016 DOD-10 | the CRMS's files carry the issued figures (tests); a person opens them in TEST checks FAC step 4 and AF; the portal's own exports, if any, are not evidenced |
| LR-017 P-TBL | the tables are in `LoanRepaymentWaveD1` (8a4c2536); not yet applied to any database (check AB) |
| LR-017 PORT-005 | proven on balances written as the read-back holds them; a real core banking repayment is check AG step 4 |
| LR-017 PORT-007 | a real core banking undo is check AG step 4 |
| LR-017 PORT-011 | the allocation waterfall is core banking's; a partial payment on TEST is check AG step 4 |
| LR-017 PORT-017 | reads LR-015 through `HistoricalOpeningCertificationReader` (PORT_018 and H_PANEL_and_FAC_R009_* use it); a facility linked before LR-015 recorded a status stays held out as uncertified; a certified loan counted in a snapshot is TEST check AE step 6 |
| LR-017 PORT-027 | 1,500 facilities in process; timings on MySQL with staging data (check AG step 6) |
| LR-017 DOD-06 | a real core banking undo is check AG step 4 |
| LR-017 DOD-07 | as PORT-017 |

**Partial** (90).

| Row | What is missing |
|---|---|
| LR-011 MIX-021 | CRMS half passes (MixedHistoryTests.MIX_021_*, CorrectionChannelTests.REV_013_*, simulator); portal half (tonnes to Held) not evidenced |
| LR-014 REV-R010 | CRMS half passes (test); portal half not evidenced |
| LR-014 REV-R011 | CRMS half passes (test, simulator); portal half not evidenced |
| LR-014 TYPE-GRAIN | CRMS half passes (simulator); portal half not evidenced |
| LR-014 REV-013 | CRMS half passes (simulator); portal half not evidenced |
| LR-014 REV-024 | the CRMS half passes (test); the portal's ordering is not evidenced |
| LR-014 DOD-10 | CRMS half passes (simulator); portal half not evidenced |
| LR-014 REV-025 | a request naming another programme than the facility's is refused (test), but the programme is the caller's optional word; the correction roles are bank-wide and the CRMS holds no per-user programme scope for them (BOA to decide whether they should be programme-scoped) |
| LR-014 DOD-12 | as REV-025 |
| LR-014 PERM-COR | self-approval, evidence and no-deletion parts pass (test); programme scope as REV-025 |
| LR-015 HFC-003 | CRMS half passes (test); portal half not evidenced (the portal's HFC-003 pre-classification) |
| LR-015 HFC-006 | CRMS half passes (test); portal half not evidenced (the portal's HFC-006 pre-classification) |
| LR-015 H-CUT | the cutover date is a two-person setting and the watermark is taken at the snapshot (tests pass against the simulator); BOA has not set the date (H1), and late arrivals and reversals use the defaults (counted once as a new event, held for a person) |
| LR-015 H-SUPP | CRMS half passes (test); portal half not evidenced |
| LR-015 H-PROG | RH-SHF boundaries pass (test); CPF and NAPEIFP have no adapter yet (LR-019, Wave E), so no member or ESP liability can arise (Wave E: now Pass with LR-019 slices A and B, lr/cpf and lr/napeifp) |
| LR-015 H-PACK | CRMS half passes (test); portal half not evidenced (the pack itself) |
| LR-015 H-PANEL | CRMS half passes (test); portal half not evidenced (the FAC panel) |
| LR-015 HIST-013 | CRMS half passes (test); portal half not evidenced |
| LR-015 HIST-014 | CRMS half passes (test); portal half not evidenced |
| LR-015 HIST-023 | CRMS half passes (test); portal half not evidenced (the portal's changed pack) |
| LR-015 DOD-05 | CRMS half passes (test); portal half not evidenced |
| LR-016 J-A | CRMS half passes (the FAC's booked loans, per-currency totals, register); the page is the portal's, not evidenced |
| LR-016 J-B | CRMS half passes; portal half not evidenced |
| LR-016 J-C | CRMS half passes (instalment, due date, opening and closing principal, principal, interest, charges, total, status); portal half not evidenced |
| LR-016 J-D | CRMS half passes (each §6 figure under its own label, accrued-not-posted apart, as-of and last reconciliation time); portal half not evidenced |
| LR-016 J-E | CRMS half passes; portal half not evidenced |
| LR-016 J-F | CRMS half passes on the simulator; a statement against the sandbox's own transactions and the file opened by a person are TEST check FAC steps 3 and 4; portal half not evidenced |
| LR-016 FAC-R001 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-R002 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-R003 | CRMS half passes (own facilities and own statements only); portal half not evidenced |
| LR-016 FAC-R004 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-R005 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-R007 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-R008 | CRMS half passes (ScheduleVersionsEnabled); portal half not evidenced |
| LR-016 FAC-R009 | CRMS half passes; LR-015 serves the portal facility and balance reads (`PortalOpeningStatusDto`) and, through `HistoricalOpeningCertificationReader`, the statements and portfolio; portal display not evidenced |
| LR-016 FAC-R010 | CRMS half passes on the simulator (TEST check FAC step 3 against the sandbox); portal half not evidenced |
| LR-016 MOD-1 | CRMS half passes; the page is the portal's |
| LR-016 MOD-2 | CRMS half passes; the page is the portal's |
| LR-016 MOD-3 | CRMS half passes; the page is the portal's |
| LR-016 MOD-4 | CRMS half passes; the page is the portal's |
| LR-016 MOD-5 | CRMS half passes; the page is the portal's |
| LR-016 MOD-7 | CRMS half passes; portal half not evidenced |
| LR-016 DISP | CRMS half passes (the message itself is sent); portal half not evidenced |
| LR-016 EXPORT | CRMS half passes (money as numbers to two decimals, one date format, generated and data-as-of times, masking, guard on every text cell, every download logged, size bounded by the line limit and the file built in memory up to it); the signed links on the deployed host are TEST check FAC step 4; the portal's own exports, if it keeps them, are not evidenced |
| LR-016 SEC16 | CRMS half passes (isolation, no notes, writes refused, per-consumer rate limit behind PortalInboundLimits); portal half not evidenced |
| LR-016 RECON16 | CRMS half passes on the simulator (TEST check FAC steps 3 and 6); portal half not evidenced |
| LR-016 OB-4 | sent on the summary read; LR-015 serves it through `HistoricalOpeningCertificationReader` (H_PANEL_and_FAC_R009_*); a certified statement on a real certification needs TEST check FAC with HIST. No webhook event carries it (the portal reads it) |
| LR-016 FAC-001 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-002 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-003 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-004 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-005 | CRMS half passes (core banking's balance); portal half not evidenced |
| LR-016 FAC-006 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-007 | CRMS half passes (never zero, totals flagged incomplete, no statement); portal half not evidenced |
| LR-016 FAC-008 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-009 | CRMS half passes (history marks each version; the document is the active one; a held version is Indicative / Not booked for staff and never served to the portal); portal half not evidenced |
| LR-016 FAC-010 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-011 | CRMS half passes (one line, never also pending); portal half not evidenced |
| LR-016 FAC-012 | the statement shows both parts under one group and their total (test); the older mixed-repayment read still has no test of its own; portal half not evidenced |
| LR-016 FAC-013 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-014 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-015 | CRMS half passes (statement tests on a stand-in; the LR-015 reader is tested in H_PANEL_and_FAC_R009_*); portal half not evidenced |
| LR-016 FAC-016 | CRMS half passes (statement tests on a stand-in; the LR-015 reader is tested in H_PANEL_and_FAC_R009_*); portal half not evidenced |
| LR-016 FAC-018 | CRMS half passes (figures read back from the file equal the statement's, identifiers masked); a person opens it in TEST check AF; the portal serving it is not evidenced |
| LR-016 FAC-019 | CRMS half passes on the simulator (TEST check FAC step 3); portal half not evidenced |
| LR-016 FAC-020 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-021 | CRMS half passes (a made-up or another facility's statement reference is the same 404); portal half not evidenced |
| LR-016 FAC-022 | CRMS half passes (wrong facility, unknown or withheld document, and a token for another document or format are refused and logged); the deployed host is TEST check FAC step 4; portal half not evidenced |
| LR-016 FAC-023 | CRMS half passes (over the limit is refused with "choose a shorter period"; 270 lines produced as PDF and Excel well inside the time bound); portal half not evidenced |
| LR-016 FAC-024 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-025 | CRMS half passes (never added across currencies); portal half not evidenced |
| LR-016 FAC-026 | CRMS half passes (sent once; check D on TEST); portal half not evidenced |
| LR-016 FAC-027 | CRMS half passes; portal half not evidenced |
| LR-016 FAC-028 | CRMS half passes (a write is refused); portal half not evidenced |
| LR-016 FAC-029 | CRMS half passes (the same request id twice at once is TEST check FAC step 7, a unique index); portal half not evidenced |
| LR-016 FAC-030 | CRMS half passes (the portal must send `requestedBy`, its FAC user id); the portal's own audit of page views is not evidenced |
| LR-016 DOD-01 | CRMS half passes; portal half not evidenced |
| LR-016 DOD-02 | CRMS half passes; portal half not evidenced |
| LR-016 DOD-03 | CRMS half passes (core banking's figures only); portal half not evidenced |
| LR-016 DOD-04 | CRMS half passes (versions recorded from core banking, checked against independent references on the simulator; the sandbox golden master waits for BOA's test products); portal half not evidenced |
| LR-016 DOD-05 | cash and grain are told apart in the mirror and on the statement; the portal's display is not evidenced |
| LR-016 DOD-06 | CRMS half passes (pending kept apart); portal half not evidenced |
| LR-016 DOD-07 | CRMS half passes on the simulator (TEST check FAC step 3); portal half not evidenced |
| LR-016 DOD-08 | CRMS half passes; LR-015 implementation wired (`HistoricalOpeningCertificationReader`); portal half not evidenced |
| LR-016 DOD-09 | CRMS half passes (no cross-FAC read); portal half not evidenced |
| LR-016 DOD-11 | CRMS half passes (as-of time sent, stale read tested); portal half not evidenced |
| LR-016 DOD-12 | the automated tests pass; staging UAT (TEST check FAC and the portal's journeys on desktop and mobile) is not done yet |
| LR-017 P-METRICS | built and tested on the defaults (P_METRICS_*); the bases await BOA (P3): efficiency = paid against what fell due in the month ÷ what fell due; recovery rate = net recovered ÷ (overdue at month start + due in month) |
| LR-017 P-PERF | built and tested in process; the p95 targets must be measured on TEST with staging-sized data |
| LR-017 P-FEED | CRMS half passes (refused while the switch is off, one message per (Source, MessageId) in memory); the unique index on MySQL is check AG; the portal sending the feed is not evidenced |

**Done (document)** (2).

| Row | Document |
|---|---|
| LR-014 DOD-01 | docs/loan-repayment/assessment/lr-014-corrections-assessment.md (Deliverables A to D); BOA's review is outstanding |
| LR-015 H-SOT | docs/loan-repayment/assessment/lr-015-source-of-truth.md (12ad052e) |

**Not done** (1).

| Row | Why |
|---|---|
| LR-017 DOD-13 | needs staging-sized data on TEST, the p95 measurements and BOA's UAT; only the in-process 1,500-facility test exists (PORT-027). Check AG step 6 is the first measurement |

### Wave D build notes

#### Wave D: LR-014 reversals, cancellations and the exception register (lr/reversals)

Built behind `FinancialReversalEnabled` (off), which now also gates the register's new lifecycle actions. Assessment and
policy matrix: docs/loan-repayment/assessment/lr-014-corrections-assessment.md. TEST check: REV.

- **Schema (no migration in the branch; the integrator adds one, additive only).** New tables `FinancialCorrectionRequests`
  (unique `Reference`, `IdempotencyKey`, `ActiveSlotKey`, `ApprovalRequestId`, `PostingInstructionId`; FK to
  `CreditFacilities`), `FinancialCorrectionAudits` (unique `CorrectionId, Sequence`), `FinancialExceptionEvidence` (unique
  `ExceptionId, ContentHash`; FK to `ServicingReconciliationExceptions`). New columns on `FinancialPostingInstructions`:
  `ReplacementAmount` decimal(18,2) NULL, `ReversalSlot` varchar(60) NULL with a unique index. New columns on
  `ServicingReconciliationExceptions`: `Reference` (unique, NULL on old rows), `CategoryOverride`, `Stage` (NOT NULL, add with
  default `'Open'`), `AssignedToUserId`, `AssignedToName`, `AssignedAt`, `FinancialExposure` decimal(18,2), `SourceTransactionId`,
  `LinkedExceptionId`, `ResolutionAction`, `ApprovalReference`, `CorrectionRequestId`, `ClosedAt`, `ClosedByUserId`, `ClosedBy`,
  `ClosureEvidenceId`, `ClosureNote`, `ReopenCount` (int, default 0); indexes on `Stage, Status`, `AssignedToUserId`,
  `CorrectionRequestId`. New enum members stored by name: `ApprovalActionType.CorrectionCancellation`,
  `ServicingExceptionType.CorrectionDuplicateSuspected`, `CorrectionRaisedByStaff`, ten new `ServicingExceptionResolutionAction`
  members (all 20 characters or fewer, the column's width). New policy key `ExceptionSlaHours` ([24,72,168]), added by the seeder.
- **Core banking.** Partial reversal is core banking's adjust (`POST /loans/{id}/transactions/{txn}` with no command), read in
  the core banking source; the CRMS reads the loan first and refuses a transaction not on it or already reversed. The simulator
  does the same. Interest and charge corrections are goodwill credits (FT-008); waivers carry no externalId and are not used.
- **Defaults built.** Cancellation approval: FC maker and FC checker. Partial reversal of grain refused (tonnes cannot be
  split). Evidence required on every money correction. Close needs a confirmed resolution and evidence kept with the exception;
  a material one is never closed by its proposer.
- **Not built.** An "assign to someone else" picker on the screen (the API takes any user; the screen offers "Assign to me");
  SLA-breach notifications (the register shows the breach only); a combined "move to the right facility" action (a wrong-facility
  posting is reversed and posted again, each with its own approval).

#### Wave D integration (2026-12-08)

Merged into `loan-repayment` with `--no-ff`, in this order: lr/reversals (#18), lr/history (#19), lr/statements (#20),
lr/portfolio (#21). Schema: one additive migration, `LoanRepaymentWaveD1` (24 new tables; nullable columns on
`CreditFacilities`, `FinancialPostingInstructions` and `ServicingReconciliationExceptions`; the register's `Stage` column
added with default `Open` so existing rows read as open; the unique indexes on existing tables are on columns the migration
adds, so no existing row can clash). `scripts/check-destructive-migrations.sh` passes and EF reports no pending model change.

- **Conflicts resolved by keeping both sides:** `ApprovalActionType` (`CorrectionCancellation`, `HistoricalOpeningCertification`)
  with their matrix labels and starting rules; the end of `ServicingExceptionType` (Correction* then Historical*);
  `ServicingReconciliationRules.ClearsItself` (both `IsCorrectionCheck` and `IsHistoricalCheck` excluded); `ServicingPortalEnvelope`
  (`Correction` then `OpeningBalance`, both optional, schemaVersion 1); `CRMSDbContext` sets and the Modified-to-Added block
  (correction audits, exception evidence, historical audits and attributions, recovery-case actions, snapshot totals and checks);
  `DependencyInjection.cs`; the intranet's signed download routes (exception evidence, FAC documents, portfolio exports);
  the OpenAPI tags; `ServicingPolicyKeys` and its catalogue test; `test-environment-checks.md` (REV, HIST, FAC).
- **One model per concept.** The statements branch (`NoOpeningBalanceCertifications`) and the portfolio branch
  (`LinkedLoanOpeningCertification`) each carried a placeholder for "is this opening balance certified". Both are removed;
  `HistoricalOpeningCertificationReader` reads LR-015's own record (the facility's `OpeningBalanceStatus` and its activated
  `OpeningBalanceCertification`) and serves both `IOpeningBalanceCertifications` and `IPortfolioOpeningCertification`
  (3867576c). A facility linked before LR-015 recorded a status is still held out of portfolio totals as uncertified.
  `HistoricalOnboardingLr015Tests.H_PANEL_and_FAC_R009_*` now checks both views before and after certification.
- **Rows updated at the merge:** LR-016 FAC-R009, OB-4, FAC-015, FAC-016, DOD-08; LR-017 PORT-017, DOD-07; LR-004 BR-009
  (Wave D, owned by portfolio reporting, proven by PORT_008); and the Wave C notes on LR-016 OB-5, FAC-011, DOD-05, FAC-012.
- **Tests after the merge:** Domain 552/552, Application 487/487, API 35/35, Infrastructure 1,591 passed, 2 failed (the
  known `ComprehensiveDataSeederTests`), 1 skipped, of 1,594. No RealDb test ran and no test called the sandbox.
- **Wave D rows now:** 134 Pass (test), 91 Built, needs TEST check, 84 Partial (almost all the portal half), 2 Done
  (documents), 1 Not started (LR-017 DOD-13, staging performance and UAT). The Wave D register update that followed
  recounted them (128 Pass, 93 Built, needs TEST check, 88 Partial, 2 Done, 1 Not done) and folded Wave D into the
  summary at the top; see "What this check changed in Wave D" there.

### Wave C build notes

#### Wave C: LR-011 mixed repayment (lr/mixed), merged 2026-12-07

Built on lr/mixed (6aaa55e5 to 22d3fdd5), merged into loan-repayment as e97acc4e with no conflicts, and its tables
added by migration `20261207134547_LoanRepaymentWaveC2` (73c6ae15): RepaymentReservations, FacilityReservationLedgers,
ExcessValueCases and MixedRepaymentAudits, all new, with check constraints on the amounts and on the loan's reserved
total against its cap. One reservation ledger per loan holds every reservation through the CRMS (first to reserve wins,
M3; excess grain cut and held, M2; no grain offset in the RH-SHF nightly debit window on or after a due date); a
component posts only through the LR-013 orchestrator (FT-004); an overpaid loan is `Overpaid` until a refund approved
by all four stages has gone through core banking (FT-009); settlement waits for no open reservation, every posting
reconciled and no open excess case. Everything runs under `MixedRepaymentEnabled`, seeded off. Tests:
tests/CRMS.Infrastructure.Tests/Mixed (MixedRepaymentTests, ReservationTests, FinalSettlementTests,
MixedReconciliationTests, MixedHistoryTests, MixedRepaymentRequestTests) and
tests/CRMS.Domain.Tests/Aggregates/Servicing/MixedRepaymentDomainTests.cs; ReservationRealDbTests are written and skip
without Docker (TEST checks MX and W). Since closed: the grain and cash routes (#11, #14) reserve through
`RepaymentReservationService.ReserveAsync` (grain also ties its posting with `AttachPostingAsync`), and an FT-004 grain
component posts under the FT-003 grain offset mapping's payment type (lr/mixedfix, finding h). Still open: no staff
screen.

#### Wave C: Wave B follow-ups (lr/followups)

- LR-003 (BI-06, CRMSQA#7): a drawdown or booking core banking parks for its own checker is settled from core banking's
  command log. Core banking source (tpbackend, read only): `/makercheckers` lists only commands still waiting
  (`processing_result_enum` 2); a rejected one stays in `m_portfolio_command_source` with result 3 ("rejected"); a deleted
  one is removed. So the CRMS reads GET `/audits?entityName=LOAN&resourceId={loan}&includeJson=true` (every result, with
  the command body and so the externalId the CRMS sent) through `IFineractDirectService.GetLoanCommandLogAsync`. A
  drawdown not on the loan and rejected there, or parked (core banking answered with a commandId) and no longer in the
  log, is Failed: its share of the limit is free and an audit row records it; approved there, the loan read-back counts
  it; still held, it waits, and the booking reconciliation dashboard shows how long (new Waiting column). An unclear
  drawdown with nothing in the log is never concluded failed by the log (two people still conclude it). A booking whose
  approval or disbursement is held reads back as held with its age; rejected there, it is recorded as refused (audit
  row) and booking again continues the same loan. A loan whose creation is held is now answered as held, not failed
  (RH-SHF; Corporate and NAMP keep the failure they always got via `FineractBookingResult.NotBookedAsFailure`), the
  facility waits as pending, and booking again does not send a second create while the first is still parked. The
  nightly `ServicingReconciliationJob` settles these first, under FacilityBookingReconciliation and
  FacilityPartialDrawdowns, recording only what core banking's checker settled. Simulator: `HoldForChecker`,
  `CheckerApprove`, `CheckerReject`, `CheckerDelete`, GET /audits and /makercheckers. No schema change. TEST check
  Q step 7: the CRMS's core banking user needs READ_AUDIT; without it the log cannot be read and nothing is concluded.
- LR-013 (CRMSQA#17): posting account mappings, approval matrix rules, acting-assignment scopes and the posting
  readiness programme checks match a facility's programme as the switches do (`SwitchProgrammes.LookupChain`): its
  specific code if configured (RH-SHF-DRY-2026), then its canonical code (RHSHF), then all programmes. A mapping, rule or
  scope for another dry season (RH-SHF-DRY-2025) never applies. Mapping keys are stored through
  `SwitchProgrammes.Specific` (a mere spelling such as "rh-shf" is RHSHF). No schema change.

#### Wave C integration (loan-repayment, 2026-12-07)

Merged with `--no-ff`, in order: lr/followups, lr/mixedfix (the #15 review fixes a to i), lr/gmpbatch (#11), lr/ewr
(#12) and lr/cash (#14). One additive migration, `20261207161355_LoanRepaymentWaveC3`: 19 new tables (GrainAllocations,
GrainAllocationMessages, GrainAllocationAudits, GrainQuantityLedgers; WarehouseReceiptVerifications and their events,
CommodityPriceVersions, CommodityValuations and their items, WarehouseReceiptPledges, ReceiptStatusNotices;
CashCollectionAccounts, CashStatementImports, CashStatementLines, CashSuspenseItems, CashSuspenseActions,
CashPaymentNotices, CashAuditEntries, CashReconciliationRuns) and one nullable column, RepaymentReservations
.StatementLineId, with a unique index that existing rows (all null) cannot break. The destructive-migration scan passes
and `has-pending-model-changes` reports none. Joined up at the merge:

- **One reservation ledger.** Grain offsets, cash on the collection route and mixed repayment all reserve through
  `RepaymentReservationService`. The switch check now reads: a request that names its own switch (grain:
  GrainRepaymentPostingEnabled) needs that switch; otherwise a matched collection-route cash line needs
  CashCollectionAccountRoute; otherwise MixedRepaymentEnabled. The orchestrator's send-time checks (room reserved ahead,
  the debit window) apply while any of the three is on (`LedgerInUseAsync` over `LedgerOnAsync`).
- **One hold rule.** The approval gate and new reservations are held by an open difference only when it holds money
  (`HoldsMoney`, which leaves out MixedReservationStale, finding a) and is not scoped to one grain allocation
  (`QuantityScoped`, the 15 Gmp* types).
- **One allocation register.** The e-WR side reads GrainAllocation itself through `GrainAllocationRegisterLookup`
  (the stand-in that knew no allocation is gone); the allocation's valuation link is `CommodityValuationId` (the
  valuation's id, not a line's). Test: GrainOffsetTests.LR_008_seam_the_e_WR_side_reads_the_one_allocation_register.
- **One way to release a GMP reservation.** The #15 release (staff two-person or the portal's cancel) refuses a
  reservation a GMP allocation holds; it is released by cancelling the allocation, which also gives back its tonnes.
  Test: GrainOffsetTests.EX_007_and_MIX_026_a_GMP_reservation_is_released_only_by_cancelling_its_allocation.
- **Exceptions the nightly read-back does not detect never clear on it.** `ClearsItself` leaves out Posting*, Mixed*,
  Gmp*, Receipt*/Exchange*/Commodity* and Cash*, each with a test that runs a reconcile pass after raising one.
- Switches: 49 (FinancialSwitchTests). Policy keys: GrainPendingAlertHours, ReceiptVerificationFreshnessHours,
  CommodityPriceMaxAgeDays, CommodityValuationTolerance and CollectionExcessTreatment. New TEST check CASH.

Not on this branch at the time: LR-009 (#13, grain posting). It followed on lr/grainpost (see "Wave C: LR-009 grain
posting" below).

#### Wave C: LR-009 grain posting (lr/grainpost)

Commits 005e52f4 (the flow), 4b78bfa4 (tests), 4a07b9ac (staff API and page), on top of loan-repayment 3251da16. No
migration and no snapshot change: every new value is an enum member stored by name in an existing column
(GrainHoldReason.PostingGate, ServicingExceptionType.GmpPostingGateBlocked, ApprovalActionType.ReversedGrainRelease).

- **Stage A/B.** `SendForApprovalAsync` links the e-WR verification and approved valuation (when CommodityValuationEnabled
  is on) and attaches "Grain offset money facts" to the GrainOffset approval; its SHA-256 is sealed in the approved version.
- **Stage C.** `GrainOffsetPostingGate` runs before the orchestrator submit: switch, state, loan (open, the FAC's,
  currency), reservation (active, this allocation's, the approved amount, tied to no other posting), the batch register's
  offset tonnes, the allocation's own differences, the e-WR (`RecheckForPostingAsync`: valid, fresh, unpledged, unchanged,
  not already used), the signed money facts, `IApprovalGate.VerifyAsync` with the allocation's executionKey, core banking
  read now, the debit window, the loan-wide hold, and the cap against the live outstanding after what others reserved
  first. A passing problem waits; a material one holds the offset (PostingGate, GmpPostingGateBlocked, REPAYMENT_HELD)
  until **Send for a new approval** (refused while the cap or the loan still fails) or the portal cancels.
- **Posting.** FT-003 through the orchestrator, source = allocation id, externalId `CRMS-GO-{allocation id}` (new
  optional `PostingInstructionDraft.ExternalId`), so a restart picks up the same instruction and the approval's claim.
- **Confirmation.** The read-back's REPAYMENT_CONFIRMED and REPAYMENT_REVERSED carry the allocation block
  (`IServicingPortalEventEnricher`, optional on `ServicingPortalEventWriter`; schema version 1 unchanged). On
  reconciliation the valuation is marked settled (used once).
- **Reversed grain.** Held after reversal; `RequestReversedTonnesReleaseAsync` raises a ReversedGrainRelease approval
  (FC maker, FC checker by default: a new seeded starting rule; an approved matrix version is never rewritten, the engine
  routes the default until one names it) and `ReleaseReversedTonnesAsync` gives the tonnes back once, after the gate.
- Reads: `GrainRepaymentStates` (the section 5 states, worked out, never stored), `GET api/crms/grain-allocations/{id}`,
  `/posting-readiness`, `/history`, `POST /actions/{action}`.
- Not built: the portal halves; a Blazor history view (the API has it); production activation (BOA).

### Earlier runs

The first Wave A check, on 2026-12-07 at 96795ef: Domain 460/460, Application 462/462, API 9/9, Infrastructure 752
passed, 2 failed (the known ComprehensiveDataSeederTests), 1 skipped; 81 Pass of 235 Wave A rows. The review fixes the
same day (ff11c4c to 7bc888f, migration LoanRepaymentWaveA4) changed no status: one exception per unposted debit,
legacy FACILITY_BOOKED attempts, environment-wide switches, the Farmer 360 check at booking behind its own switch
(FacilityExposureCheckAtBooking, off), stale runs on the reconciliation page, the debit-history day on a refresh that
does not reconcile, the back-fill completing a facility left holding no loan, tolerant start-up seeding, and the
facility currency. BR-001 (LR-004) reads "B (A part)": its "Indicative / Not Booked" marking is Wave B.

### Wave B build notes

#### Wave B integration (loan-repayment, 2026-12-07)

lr/approvals, lr/products, lr/schedules and lr/contracts are merged into loan-repayment, in that order, with one
additive migration, LoanRepaymentWaveB1 (16 new tables; nullable columns on CreditFacilities, RhshfOffers,
NampApplications, LoanApplications and LoanBalanceProjections). TEST checks: H approvals (LR-012), I product versions
(LR-002), J schedule versions (LR-004). The SCHEDULE family has one stream per loan: SCHEDULE_ACTIVATED/SUPERSEDED
while ScheduleVersionsEnabled is on, SCHEDULE_ISSUED/AMENDED while it is off (Lr006ContractTests.L6_SCHED_*).
Schedule amendments keep their own two-person approval (not the LR-012 money matrix); see the LR-004 GOV row.
The counts are in the summary above.

lr/booking and lr/posting followed, in that order, with a second additive migration, LoanRepaymentWaveB2 (10 new
tables for booking requests, their events, drawdowns and the posting records; two nullable columns on
CreditFacilities). TEST checks: K booking requests (LR-003), L postings (LR-013; the posting branch called it K, now
renumbered). The two branches share the LR-012 approval engine: bookings and drawdowns are matrix actions decided on
My Approvals, and postings run only from approved money actions. The posting queue offers only actions that map to a
posting type, so a booking approval never appears there. The registry has 43 switches.

#### Code-review fixes (loan-repayment, 2026-12-07)

Findings from the review of Waves A and B, each fixed in its own commit with a test that failed before it.

- LR-004 (AM-023): an approved reschedule reaches core banking once. The send is claimed and saved before core
  banking is called; a lost claim sends nothing; a claimed send with no answer cannot be retried until
  `Servicing:RescheduleSendSettleMinutes` (10) has passed, and is then looked up by the CRMS reference first.
- LR-003 (BI-06, FR-008): a drawdown answer is sorted as postings are (`FineractPostingMapper.Classify`). Only a clear
  refusal marks it Failed; a 5xx, 502/504, 409, data-integrity error or duplicate reference leaves it pending
  reconciliation and the loan is read back. A Failed drawdown is sent again only after a read-back shows its money is
  not on the loan; if the read-back finds it, it is counted, not resent. Core banking source (tpbackend, read only):
  `m_loan_transaction.external_id` has the unique key `external_id_UNIQUE` across all loans, and a disbursement or
  repayment that repeats one is turned into **HTTP 400** `validation.msg.loan.transaction.externalId.value.must.be.unique`
  ("Failed data validation due to: value.must.be.unique.") by `saveAndFlushLoanWithDataIntegrityViolationChecks`
  (LoanWritePlatformServiceJpaRepositoryImpl) and `saveLoanTransactionWithDataIntegrityViolationChecks`
  (LoanAccountDomainServiceJpa). It reads like a validation refusal but means the reference is already on core banking,
  so it is now Unknown for postings as well as drawdowns. When the database's message does not name the key, the same
  code swallows the error and the request fails later with no clear code, which is also Unknown. The simulator now
  answers a duplicate disbursement the same way.
- LR-012 (MC-024): a booking retry and a drawdown resend pass their own claim key to the approval gate, as postings
  do, so a retry of the same instruction is not a second use but is still held while the loan has an open
  reconciliation difference.
- LR-003 (BI-06): reading an unclear drawdown back never concludes it failed, and needs the track's booking officer,
  Financial Control or GM Finance. Concluding that it was never disbursed is a separate step (`conclude-not-disbursed`)
  for an FC checker or GM Finance, naming a "Resolving an unknown posting" approval (FC maker and FC checker, neither the
  raiser) whose subject is the drawdown; it is refused before `Posting:UnknownSettleMinutes` has passed since the send,
  refused while core banking holds the drawdown for its own approval (new drawdown status
  `AwaitingCoreBankingApproval`, stored by name, no migration), and a fresh read-back that finds it counts it instead.
  Closed by the Wave B follow-up (lr/followups, bbc8f1f7 and 2f588aed): see "Wave C: Wave B follow-ups" below.
- LR-013 (CBS-008, CBS-R008): resolving an unknown posting as not posted is refused for an instruction still being
  sent, before `Posting:UnknownSettleMinutes` has passed since it became unsettled, when its own open difference
  (PostingOutcomeUnknown for a lost answer, PostingMissingFromCoreBanking for a send core banking said it committed) has
  not been raised, and when the resolution approval's subject is not that difference's id.
- LR-013 (CBS-009): a refused posting whose read-back failed kept its loan's posting lock, and the worker never looked
  at a Rejected instruction again, so the loan was blocked for good. The worker now reads back every Rejected
  instruction that still holds a lock; the read-back that does not find it releases the lock.
- LR-020 / LR-003 (BK-25): a switch's programme scope is now one canonical code on every track, RHSHF, NAMP or
  CORPORATE as Financial Controls shows them (`SwitchProgrammes`); a later programme such as CPF keeps its own code.
  Scopes are stored that way ("RH-SHF-DRY-2026" is stored as RHSHF) and every switch read through a facility passes
  `SwitchProgrammes.Of(facility)`, never the portal's programme code. Before, the booking switch read "RHSHF" before a
  facility existed and "RH-SHF-DRY-2026" after, so scoping it to RHSHF let an RH-SHF loan book without approval once a
  facility was recorded. A first booking (no facility yet) now reads the case's own programme and product, so a product
  scope holds too. The test switches honour the product argument with the production matching rule. Approval
  programmes (the matrix, delegations, posting account mappings) now follow too: see "Wave C: Wave B follow-ups" below.
- LR-012 (A2) / LR-003 (AC-17): the approval matrix seeder puts in version 1 only when the table is empty and never
  writes a version afterwards. Before, on a start with an existing matrix it wrote a "System Seeder" version for any
  action the version in force lacked and superseded the approved one, with no second person and colliding with an
  administrator's proposal. Now an action the version in force does not name at all is routed by its seeded default
  rule, read at the time (`ApprovalMatrixVersion.FindOrDefault`), and Approval Matrix shows it in the version in force
  as "Default, not yet in an approved version". No matrix row is deleted or changed; a version the old seeder already
  wrote stays as it is.

#### Wave B: LR-004 schedules (lr/schedules)

Built 2026-12-07 on `lr/schedules` (0da824a to 3da15ce); design and the golden-master reconciliation in
`docs/loan-repayment/lr-004-schedules.md`. Core banking stays the schedule engine: the CRMS records each schedule
as a never-edited version, holds a change nobody approved, changes a schedule only through core banking's
reschedule after two people approve, and serves the portal from the versions. Switches `ScheduleVersionsEnabled`
and `IndicativePreviewMarking`, both off. The Wave A Partial rows SCOPE-4, BR-001, BR-002, BR-003 and BR-006 of
LR-004 now pass. Not yet: the RealDb race (TEST check J) and the sandbox golden-master run (BOA's test products).

#### Wave B: LR-013 posting orchestrator (lr/posting)

Built 2026-12-07 on `lr/posting` (7084cff2 to the register commit); design in `docs/loan-repayment/lr-013-posting.md`.
The CRMS now sends approved postings (FT-002 to FT-004, FT-006 to FT-010) to core banking once, under an externalId
stored first, confirms them only from the loan read back and its GL journal, never resends an unknown outcome, and
consumes FT-001 and FT-005. The nightly run also checks the GL of every mirrored transaction (GlReconciliationEnabled),
closing the Wave A "GL never reconciled" gap. Switches PostingOrchestratorEnabled and GlReconciliationEnabled are new
and off. Rows changed outside LR-013: LR-012 STG-7, MC-009, MC-022, MC-023, MC-024 and DOD-08 now pass through the
orchestrator; the Wave A partial LR-013 FT-005 passes. Not yet: the real-MySQL tests (TEST check L), BOA's mappings,
staging UAT.

#### Wave B: the LR-006 contracts and the LR-005 rows above (branch lr/contracts)

Built on lr/contracts (0779fb6 to the register commit), every new behaviour behind a two-person switch, off:
ServicingPortalBalanceTotals, ServicingPortalLifecycleUpdates, ServicingPortalRefreshRequests,
PortalInboundRequestSigning, PortalInboundLimits, WebhookSigningKeyRotation, WebhookV1SignatureRetired. The CRMS
half of the contract is written down in docs/loan-repayment/lr-006-contract.md. Tests run on the branch:
Domain 473/473, Application 462/462, API 22/22, Infrastructure 824 passed, 2 failed (the known
ComprehensiveDataSeederTests), 1 skipped.

Wave A rows above that this changed, with the evidence now in their table rows:
- Now Pass (test): LR-005 SL-R02, SL-INV, SL-BAL, SL-API (browser check of the Rebuild card on TEST), SL-T04,
  SL-T05, SL-T16, SL-T19, SL-X1, SL-X2, AC-08; LR-006 L6-TECH, L6-RECDET.
- Still Partial, with the CRMS half now tested: LR-006 L6-SUPPLY, L6-WEBHOOK, L6-PERF (no load test or p95), INT-002,
  INT-016, INT-018, INT-025; LR-005 SL-R10 (no disputed amount), SL-EV (no restructured event yet).
- LR-016 FAC-028, SEC16 (write refusal and rate limits), FAC-006 and DOD-11 (forced stale read) now have tests
  (PortalInboundSecurityTests, Lr006ContractTests.INT_018_*); their LR-016 rows are left to the LR-016 work.
- Unchanged, outside this branch: LR-005 SL-R04, SL-ALLOC, AC-04 (versioned allocation policies, LR-002 and BOA),
  AC-11 (CPF and NAPEIFP, Wave E); LR-006 L6-SEM (received and verified states come with Wave C intake), DOD-10
  (before/after run on TEST).

## How to read the tables

**Architecture rule behind every row.** Core banking stays the official ledger, schedule engine and GL.
The CRMS mirrors, approves, orchestrates, reconciles and reports. Nothing in this register makes the
CRMS keep a second balance.

**Owner**

| Value | Meaning |
|---|---|
| CRMS | Built and tested in this repository. |
| Portal | Built by the RH-SHF portal team. Listed so nothing is dropped; the CRMS supplies only what the row says. |
| Both | Each side builds its half; the row is only met when both halves pass. |
| BOA | A BOA policy decision, sign-off or core banking configuration. See "Defaults used for open BOA decisions". |

**Wave**

| Wave | Content |
|---|---|
| A | Foundations (servicing switches), owed fixes, facility record, core banking transaction read-back, balance projection, nightly reconciliation, Repayments tab, LR-006 read endpoints, repayment and balance events. |
| B | LR-002 product versions; LR-003 booking maker-checker, drawdowns and booking dashboard; LR-004 schedule versions; LR-012 approval engine; LR-013 posting orchestrator; the rest of LR-006. |
| C | LR-007, LR-008 and LR-009 grain; LR-010 cash including the collection-account route; LR-011 mixed. |
| D | LR-014 reversals and exceptions; LR-015 historical onboarding; LR-016 statements; LR-017 portfolio. |
| E | LR-018 integration; LR-019 CPF and NAPEIFP; LR-020 certification. |
| — | No CRMS build (portal-only row, or a BOA decision). |

**Components.** On a Wave A, B or D row, and on a Wave C row that is not Not done, the Component column names the real classes, tables or switches that
carry the row. On later rows, and on Wave C rows that are Not done, it still holds the planned working name from the table below; those are
not existing classes. The LR-011 rows kept the planned names (`Reservation` stands for `RepaymentReservationService`, `FacilityReservationLedger` and `ExcessValueService`; `TxnReadback` for `MixedRepaymentCoordinator` and `LoanServicingSync`); their tests name the real classes.

| Component | What it is |
|---|---|
| `Assessment` | A written assessment or design answer; no code. |
| `Switches` | Servicing feature switches, all defaulting OFF (financial switch registry, or `Servicing:<Name>` options). |
| `Fixes` | The faults the CRMS replies on LR-002 to LR-005 promised to fix (booking-fixes, estimate-fixes, small-fixes). |
| `Facility` | The CRMS facility record: one row per booked loan (case reference + cycle, legal borrower, product, programme, season, approved amount, core banking loan id and account). |
| `TxnReadback` | Reads each loan's transactions from core banking (`GET /loans/{id}?associations=transactions`) and the standing-instruction run history, and keeps an append-only mirror. |
| `Projection` | The balance view built from core banking's figures and the mirror: drawn, outstanding by component, due, overdue, unapplied, with as-of time and reconciliation status. |
| `NightlyRecon` | Nightly reconciliation run and the reconciliation exception queue (hold, never adjust). |
| `RepaymentsTab` | Staff Repayments tab on the loan account pages (Corporate, NAMP, RH-SHF). |
| `ReadApi` | LR-006 read endpoints: facility, schedule, balance, repayment history, reconciliation status. |
| `Events` | `REPAYMENT_*` and `BALANCE_*` updates to the portal through the existing signed webhook and `RhshfCallbackAttempt` outbox. |
| `ProductVersions` | Product register with versions, effective dates, maker-checker and change history (LR-002). |
| `BookingMC` | Booking readiness, booking request maker-checker, booking attempt record, pending-reconciliation status (LR-003). |
| `Drawdowns` | Approved limit separate from drawdowns, partial drawdowns (LR-003). |
| `BookingDashboard` | Booking reconciliation dashboard and exception views (LR-003 FR-017). |
| `ScheduleVersions` | Record tying each core banking schedule to its approved terms and product version; approval of schedule changes (LR-004). |
| `ApprovalEngine` | The single approval matrix and IC/FC maker-checker engine (LR-012). |
| `PostingOrchestrator` | Posting instruction, attempts, confirmation, unknown-outcome resolution, GL read-back (LR-013). |
| `Lr006Rest` | `FACILITY_*` and `SCHEDULE_*` updates, correction and refresh requests, #78 matching support (rest of LR-006). |
| `GrainOffset` | Grain debt-offset instruction intake, cap, posting under the GMP-offset payment type, confirmation (LR-007/008/009). |
| `CashRepayment` | Cash repayments through the borrower's own account: nightly-debit results, failures, three-way reconciliation (LR-010). |
| `CollectionRoute` | Collection-account route: statement or feed intake, matching queue, suspense queue, two-person posting (LR-010). |
| `Reservation` | Per-loan repayment reservation, priority rule, excess cases, refunds, final settlement (LR-011). |
| `Corrections` | Cancellations, reversals, partial reversals and the financial exception register (LR-014). |
| `HistOnboarding` | Historical facility discovery, reconstruction, IC/FC certification and activation (LR-015). |
| `StatementFeed` | What the CRMS supplies for FAC statements and schedules (LR-016 CRMS obligations). |
| `Portfolio` | Portfolio exposure, arrears, PAR and recovery reporting with snapshots (LR-017). |
| `Lr018Integration` | Integration with CRMSQA #1 to #4, canonical identifiers, event mapping, regression (LR-018). |
| `ProgrammeAdapters` | CPF and NAPEIFP product adapters (LR-019). |
| `Certification` | Evidence register, release gates, activation gate and runbooks (LR-020). |
| `Portal` | RH-SHF portal work. |
| `BOA` | BOA decision, configuration or sign-off. |

**Test column.** On a Wave A, B or D row, and on a Wave C row that is not Not done, the real test class and method (`Class.Method`; `Class.Prefix_*` means
every test starting with that prefix), or "none" when no test covers the row. On later rows and Not done Wave C rows, the planned
test class (unit or integration in `tests/`), `RealDb` for a real-MySQL
concurrency test, `Sim` for a test against the core banking simulator, `LiveIntegration` for a check
against the core banking sandbox (never in the default filter), `UAT` for staging UAT, `Review` for a
document review, `Portal suite` for the portal team's tests, `Sign-off` for a BOA approval. No test calls
the live core banking sandbox unless its name carries `LiveIntegration`.

**Commit column.** The commit(s) on the `loan-repayment` branch that built the row, oldest first where it
matters. `pre-A (master)` means the code was already on master before Wave A. `—` means no commit
(a written answer, or a later wave). `register commit` means the commit that wrote the document the row names
(for LR-001's assessments, "Loan repayment: Wave B evidence in the traceability register").

**Status**

| Value | Meaning |
|---|---|
| Pass (test) | A test exists and passed in the run recorded in the summary. Text after it says what the test does not cover, or which TEST check repeats it on real MySQL or the sandbox. |
| Done (CRMSQA reply) | An assessment item answered in our reply on the issue; no code is involved. |
| Done (document) | A written assessment or design in this repository, named in the row (`docs/loan-repayment/assessment/`, `lr-004-schedules.md`, `lr-013-posting.md`); reviewed, no test applies. |
| Built, needs TEST check | The code is in and its unit tests pass, but only real MySQL, a browser or the core banking sandbox can prove it. The check to run is in `docs/loan-repayment/test-environment-checks.md`. |
| Partial: … | Part is built and tested; the text says what is missing. On a Both row, "portal half not evidenced" means the CRMS half passes and the portal's half has no evidence in this repository. |
| Not done: … | Nothing yet, with the reason. |
| Not started | A later wave. |

**Repeated IDs.** Several issues reuse one prefix for both rules and tests (LR-004 AM, LR-011 MIX, LR-013
CBS, LR-014 REV, LR-016 FAC). In those tables the rules carry an `R` (for example `CBS-R001`, which is the
issue's rule CBS-001) and the tests keep the issue's own ID. LR-006 and LR-018 both use INT-001 onward;
always quote them with the issue, for example "LR-018 INT-005". Decision codes are listed with their
issue in the last section, because codes such as BD-01 and G1 repeat across issues.

---

## LR-001 (#5): existing architecture and loan-servicing impact assessment

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| LR-001-A | Inventory of the existing application, code and database | CRMS | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md | register commit | Done (document): docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md (baseline, modules, booking and balance path, tables, APIs, workers, pages, dependencies, each classified) |
| LR-001-B | Trace credit decision, offer and booking end to end | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 1 (the loan is opened for the approved amount, not the EOP value); #7 reply traces booking |
| LR-001-C | Assess existing loan entities and ledger (table, keys, owner, source of truth) | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 1 and #9 item 2 |
| LR-001-D | Compare amortisation against BOA's workbook | CRMS | A | `Assessment` | CoreBankingServiceLiveIntegrationTests.WorkbookExample_ThroughCoreBankingCalculator, WorkbookExample_OnTheRhshfProduct (LiveIntegration, not run here) | pre-A (master) | Done (CRMSQA reply): #5 item 2 |
| LR-001-E | Trace repayment initiation to reconciliation | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 1, #9 item 2, #14 reply |
| LR-001-F | RH-SHF field-level integration impact | Both | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md | register commit | Partial: CRMS half done (docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md: channels, identifiers, ten functional areas, statuses, events, failure handling); the portal team's own mapping (M1/M2) and portal issues #22, #38, #41, #48, #50, #73 not evidenced here |
| LR-001-G | GMP, warehouse and e-WR integration gaps; two exclusive routes | Both | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 3; #11 and #12 replies |
| LR-001-H | Cash repayment and banking integration review | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 3; #14 reply |
| LR-001-I | Generic multi-programme engine; no FAC fields in core entities | CRMS | A | `Assessment`; `CreditFacility` (track, programme, borrower type; no FAC-only fields) | Review: docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md | 6abd33d, register commit | Done (document): docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md (field-by-field: no FAC field in a shared rule; one RH-SHF-flavoured nullable column, ApprovedEopAmount, noted) |
| LR-001-J | Security, financial controls and audit; no Super Admin bypass | CRMS | A | `Assessment`; `FinancialSwitch` | Review: docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md; FinancialSwitchTests.Requester_cannot_approve_their_own_request_even_as_admin; ApprovalEngineTests.MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied | 651b97d, 21c60b24, register commit | Done (document): docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md (control matrix, review of every area, six findings for BOA, incl. SystemAdmin as a second person on control changes and trails append-only in code only) |
| LR-001-K | Concurrency, idempotency and failure-recovery gaps | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #7 reply (two officers booking at once) and #9 reply (a repeated reversal) |
| LR-001-FC1 | Approved EOP is an operational request only | Both | A | `CreditFacility` (`ApprovedEopAmount`, `ApprovedAmount` kept apart from `BookedPrincipal`, `DrawnPrincipal`), `RhshfCreditProfile.Ratify` (switch RhshfOfferBelowEop), `BookRhshfDisbursementHandler` | CreditFacilityTests.Create_StartsRequested_MasksTheAccount_KeepsMeasuresApart; DrawdownTests.BK_01_AC_03_*; BookingLifecycleTests.BK_01_FC1_* | 6abd33d, 0dee04d, f9b0c18, 18ab112, 735ad50 | Pass (test): CRMS half. With RhshfOfferBelowEop on (off), an offer below the EOP total is ratified and booked on the offer (EOP 700m, offer 500m); portal half not evidenced |
| LR-001-FC2 | Final approved offer is the credit authority | CRMS | A | `BookRhshfDisbursementHandler`, `FacilityOrigins.ForRhshf` (offer id and version on the facility) | BookRhshfDisbursementHandlerTests.OfferTerms_On_BooksOnTheAcceptedOffersRateAndTenor, OfferTerms_On_NoAcceptedOffer_RefusesWithoutBooking | 5431a2a, 6abd33d | Pass (test). Behind switch RhshfBookOnAcceptedOfferTerms (off) |
| LR-001-FC3 | Supplier-assigned commitment is operational allocation | Portal | — | `Portal` | Portal suite | — | Not started |
| LR-001-FC4 | Supplier-authorised amount is fulfilment authority | Portal | — | `Portal` | Portal suite | — | Not started |
| LR-001-FC5 | Actual financed utilisation kept separate | Both | B | `CreditFacility.DrawnPrincipal` kept apart from `BookedPrincipal` and `ApprovedAmount`; `FacilityDrawdown` | DrawdownTests.BK_13_AC_04_FR_004_A_500m_limit_with_a_350m_drawdown_keeps_every_figure_apart, BK_15_BI_02_Partial_drawdowns_add_up_and_never_go_past_the_limit, BK_14_BI_09_BI_10_AC_11_Supplier_commitments_and_unassigned_inputs_create_no_principal | ace51c9, ebceeef, 18ab112 | Partial: CRMS half passes (drawn principal only from confirmed drawdowns; TEST check Q); the supplier-financed utilisation is the portal's (#75/#78), portal half not evidenced |
| LR-001-FC6 | Booked principal is the receivable (core banking) | CRMS | A | `CreditFacility.BookedPrincipal` | CreditFacilityTests.Disbursed_MakesItActive_RecordsLoanAndDates_RaisesBookedOnce | 6abd33d | Pass (test) |
| LR-001-FC7 | Outstanding balance read from core banking | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection` | LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change | 4d21518 | Pass (test) |
| D01 | Existing architecture report | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 and #9 replies describe the architecture as it stands |
| D02 | Codebase and database inventory | CRMS | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md | register commit | Done (document): docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md |
| D03 | Credit-to-booking sequence diagram | CRMS | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md section 3.2 | register commit | Done (document): sequence diagrams in docs/loan-repayment/assessment/lr-001-a-code-and-database-inventory.md sections 3.2 (credit decision to booked loan) and 3.3 (balance path) |
| D04 | Loan and repayment data model | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #9 item 2; the Wave A data model is `CreditFacility`, `LoanFinancialEvent`, `LoanBalanceProjection` (migrations LoanRepaymentWaveA1 to A3) |
| D05 | Amortisation gap analysis against the workbook | CRMS | A | `Assessment` | CoreBankingServiceLiveIntegrationTests.WorkbookExample_* (LiveIntegration, not run here) | pre-A (master) | Done (CRMSQA reply): #5 item 2 |
| D06 | Repayment processing architecture (grain, cash, mixed, posting) | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 3; #9, #11, #13, #14 and #15 replies |
| D07 | RH-SHF integration matrix | Both | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md | register commit | Partial: CRMS half done (docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md); portal half not evidenced |
| D08 | GMP/e-WR integration assessment | Both | A | `Assessment` | Review | — | Done (CRMSQA reply): #11 and #12 replies |
| D09 | Core banking/GL integration assessment | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #9 item 1 (core banking keeps each transaction with its accounting entries) |
| D10 | Multi-programme architecture | CRMS | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md | register commit | Done (document): docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md (options A and B compared in section 5) |
| D11 | Security and financial control matrix | CRMS | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md section 1 | register commit | Done (document): docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md section 1 |
| D12 | Risk and dependency register | CRMS | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-risks-and-test-strategy.md | register commit | Done (document): docs/loan-repayment/assessment/lr-001-risks-and-test-strategy.md, D12 |
| D13 | Sequenced implementation backlog | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): each reply's suggested order of work; the waves in this register |
| D14 | Test and release strategy | CRMS | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-risks-and-test-strategy.md | register commit | Done (document): docs/loan-repayment/assessment/lr-001-risks-and-test-strategy.md, D14 (layers, reconciliation testing, release gates) |
| D15 | Architecture decision register | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): decisions asked in each reply; defaults recorded at the end of this register |
| INV-01 | Approved EOP is not the booked amount | CRMS | A | `CreditFacility` (`ApprovedEopAmount` apart from `ApprovedAmount`, `BookedPrincipal`, `DrawnPrincipal`), `BookRhshfDisbursementHandler`, `FacilityBookingCheck` | DrawdownTests.BK_01_AC_03_*, BK_13_AC_04_FR_004_*; BookingLifecycleTests.INV_01_CP_12_BR_003_* | 6abd33d, 0dee04d, f9b0c18, 18ab112, 735ad50 | Pass (test) |
| INV-02 | Final offer is not proof of a receivable | CRMS | A | `CreditFacility` (Requested until core banking disburses), `GetFacilityBookingReadinessHandler` | CreditFacilityTests.Create_StartsRequested_MasksTheAccount_KeepsMeasuresApart; FacilityBookingReadinessTests.AFacilityWaitingOnCoreBanking_DoesNotCountAsBooked | 6abd33d, 7e5a252 | Pass (test) |
| INV-03 | Every facility has one legal borrower | CRMS | A | `CreditFacility` (one borrower name, id and type), `FacilityOrigins` | BookingLifecycleTests.FR_003_AC_02_A_facility_refuses_a_blank_borrower_and_a_limit_above_its_authority; LoanProductVersionTests.AP_02_A_facility_without_its_legal_borrower_is_refused; CreditFacilityBackfillTests.CreatesOneFacilityPerDisbursedLoan_OnEveryTrack_WithoutCoreBanking | 6abd33d, e8f0ad7, b205026, 735ad50 | Pass (test) |
| INV-04 | Every loan links to its programme and authority | CRMS | A | `FacilityOrigins` (programme, offer id and version on every track); `ApprovalProgrammes.Of` (corporate read as CORPORATE) | BookingLifecycleTests.FR_003_Corporate_and_NAMP_facilities_carry_their_offers_id_and_version; CreditFacilityBackfillTests.CreatesOneFacilityPerDisbursedLoan_OnEveryTrack_WithoutCoreBanking | 6abd33d, e8f0ad7, ace51c9, 735ad50 | Pass (test): corporate lending belongs to no programme, so its column stays empty and approvals and postings read it as CORPORATE |
| INV-05 | FAC grain collection does not repay BOA by itself | Both | C | `GrainOffset` | GrainOffsetTests.GMP_002_and_CL_B_and_WF_E_and_EX_005_and_GMP_012_a_valid_debt_offset_is_reserved_and_changes_nothing_before_core_banking, MixedRepaymentTests.MX_D_and_MIX_R005_a_reservation_is_durable_and_reduces_nothing_before_posting | 6096a7c3, c382bfdf, 9aba18b9 | Pass: a GMP debt offset the portal sends is reserved and changes nothing until core banking posts it; the posting itself is check GMP step 5 |
| INV-06 | Only verified accepted grain with valid e-WR is valued | Portal | — | `Portal` | Portal suite | — | Not started |
| INV-07 | GMP price controlled and versioned | Portal | — | `Portal` | Portal suite | — | Not started |
| INV-08 | Financial approval precedes posting | CRMS | B | `ApprovalGate.VerifyAsync`, `ClaimExecutionAsync`; `FinancialPostingOrchestrator` | ApprovalGateTests.MC_008_posting_before_approvals_is_blocked, MC_009_and_STG_6_posting_after_approvals_is_eligible_and_names_what_it_rests_on; PostingOrchestratorTests.CBS_001_* | 21c60b24, ce4f7ac4 | Pass (test) |
| INV-09 | One e-WR value cannot give both payout and repayment | Both | C | `WarehouseReceiptVerification.ClaimForValuation`, `WarehouseReceiptPledge` | CommodityValuationTests.EWR_018_*, EWR_019_*, ReceiptPledgeTests.WR_006_and_WR_008_* | edc83072, a761d0bb | Partial: the CRMS never values the same tonnes twice nor pledges valued grain (tests pass, lr/ewr); the route exclusivity is LR-007 (#11) |
| INV-10 | One repayment event cannot post twice | CRMS | B | unique source, approval and key indexes on `FinancialPostingInstructions`; externalId stored before sending; `PostingFacilityLock` | PostingOrchestratorTests.CBS_006_and_CBS_R007_the_same_instruction_twice_gives_one_effective_posting, CBS_007_*, CBS_008_*; PostingOrchestratorRealDbTests (skipped without Docker) | ce4f7ac4, 7979bee3 | Built, needs TEST check: check L (in-memory and simulator tests pass; the race needs MySQL) |
| INV-11 | Partial repayment supported | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection` | LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change; PortalServicingReadTests.Repayment_history_lists_posted_repayments_and_keeps_reversed_ones_marked | 4d21518, 9ca871b | Pass (test) |
| INV-12 | Excess value never creates a negative debt | CRMS | C | `RepaymentReservationService`, `FacilityReservationLedger` (cap), `PostingReadiness` | ReservationTests.MIX_R009_a_loan_is_never_reserved_below_zero, MixedRepaymentDomainTests.MX_CALC_*, PostingOrchestratorTests.CBS_R006_a_repayment_above_what_the_loan_owes_is_stopped_before_core_banking_could_make_it_overpaid | 6aaa55e5, fb1ab654, ce4f7ac4 | Pass (test) |
| INV-13 | Repayment follows the approved waterfall (core banking's) | CRMS | A | `FineractServicingMapper` (core banking's split read as given) | CoreBankingReadBackMappingTests.Loan_transactions_map_with_their_split_dates_channel_details_and_reversal_flag | 44587c2 | Pass (test) |
| INV-14 | Existing financial records never silently rewritten | CRMS | A | `LoanFinancialEvent`, `LoanEventLedger` | LoanServicingSyncTests.A_reversal_appends_a_compensating_row_and_never_edits_the_original | 4d21518 | Pass (test) |
| INV-15 | Corrections use compensating transactions with evidence | CRMS | D | `Corrections` | ReversalTests.REV_003_*, CancellationTests.CANC_WF_evidence_and_a_reason_are_required | a1e2e6b6, 4ec97494 | Pass (test) for the CRMS rule (evidence required, compensating posting); the posting itself against the simulator (LR-014 check REV) |
| INV-16 | CRMS and core banking/GL balances reconcile | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `ServicingReconciliationJob`; `GlReconciliationService` (GlReconciliationEnabled, off) | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch; ServicingReconciliationFixesTests; GlReadbackTests.REC4_the_nightly_run_now_checks_the_gl_of_every_mirrored_transaction_including_ones_the_crms_did_not_post, CBS_013_*, CBS_014_* | 4d21518, 4343339, ce4f7ac4, 7979bee3 | Pass (test): GL journals now compared for every mirrored transaction (behind GlReconciliationEnabled); sandbox GL is TEST check O |
| INV-17 | RH-SHF keeps no competing loan balance | Both | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | LoanServicingSyncTests.A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source | 4d21518 | Partial: CRMS half passes (the CRMS sends only core banking's figures); portal half not evidenced |
| INV-18 | Programmes share core rules with product configuration | CRMS | E | `ProgrammeAdapters` | ProgrammeAdapterTests | — | Not started |
| AC-01 | Actual CRMS architecture inspected and documented | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 1, #9 item 2 |
| AC-02 | #1 to #4 reviewed against implementation evidence | CRMS | A | `Assessment` | Review: docs/loan-repayment/lr-018-integration.md §A | ad5b3c32 | Done (document): the CRMS half of the #1 to #4 evidence, written under LR-018 (Wave E) |
| AC-03 | Booking ownership and authoritative balances identified | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 1 |
| AC-04 | Amortisation compared with BOA's workbook | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 2 |
| AC-05 | Repayment and posting workflows traced | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 1, #9 item 2 |
| AC-06 | RH-SHF dependencies mapped | Both | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md | register commit | Partial: CRMS half done (docs/loan-repayment/assessment/lr-001-f-rhshf-integration-matrix.md); the portal's half is its own M1/M2, not evidenced |
| AC-07 | GMP and e-WR gaps identified | Both | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 3; #11 and #12 replies |
| AC-08 | Cash and mixed requirements assessed | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 3; #14 and #15 replies |
| AC-09 | Core banking and GL ownership documented | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #9 item 1 |
| AC-10 | CPF and NAPEIFP reuse assessed | CRMS | A | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md section 4 | register commit | Done (document): docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md section 4 (the adapters themselves are LR-019, Wave E) |
| AC-11 | Financial invariants and maker-checker reviewed | CRMS | A | `Assessment`; `FinancialSwitch`, `ServicingPolicyVersion` | Review: docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md sections 1 and 3; FinancialSwitchTests; ServicingPolicyVersionTests.Maker_cannot_approve_and_checker_needs_the_role; ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission | 651b97d, 21c60b24, register commit | Done (document): docs/loan-repayment/assessment/lr-001-j-security-controls-audit.md (control matrix and the 18 invariants, each with its passing test or wave) |
| AC-12 | Concurrency, idempotency and recovery gaps identified | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #7 and #9 replies |
| AC-13 | Target architecture options compared | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 4, decision 2 (core banking balance or a separate CRMS record) |
| AC-14 | Implementation backlog and dependency register produced | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): each reply's order of work and dependencies; the waves in this register |
| AC-15 | Outstanding BOA decisions identified | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #5 item 4 and the decisions in each later reply |
| AC-16 | No unauthorised production or financial data change | CRMS | A | `FinancialSwitch`, `ServicingControlsSeeder` | ServicingControlsTests.Every_switch_reads_off_after_seeding_and_unknown_names_read_off; FinancialSwitchTests.Registered_switch_is_off_everywhere_and_has_a_history_row | 651b97d, bb56e87 | Pass (test) |

## LR-002 (#6): credit product, borrower and facility configuration

Section 5 of the issue (the facility and borrower entities) was posted as images only; its content is
covered by FR-001, the AP rules and the CP tests below.

Wave B (branch lr/products, 2026-12-07): product versions, programme mappings, retirement and the offer and booking check behind ProductVersioningEnabled (off). Wave A rows AP-02 and CP-07 move from Partial to Pass; AP-06 gains its CRMS test. Rows marked "Built, needs TEST check" wait for the LR-002 migration and check I.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| AP-01 | Reuse existing product, borrower and facility entities | CRMS | B | `LoanProduct` kept as the register; `LoanProductVersion`, `ProgrammeProductMapping` keyed to it; `CreditFacility` and `FacilityBorrowerType` reused | Review: docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md section 2 | 7f38173 | Done (document): no second product, borrower or facility model; versions and mappings are added beside `LoanProduct` (docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md section 2) |
| AP-02 | Each booked facility has one explicit legal borrower | CRMS | A | `CreditFacility`, `FacilityOrigins` | CreditFacilityBackfillTests.CreatesOneFacilityPerDisbursedLoan_OnEveryTrack_WithoutCoreBanking; LoanProductVersionTests.AP_02_A_facility_without_its_legal_borrower_is_refused | 6abd33d, e8f0ad7, b205026 | Pass (test) |
| AP-03 | Products reusable across programmes with configuration | CRMS | B | `ProgrammeProductMapping`, `ProductVersionGate` | ProductVersionTests.AP_03_CP_11_One_product_serves_two_programmes_by_mapping_without_creating_any_liability | 7f38173, b205026 | Pass (test) |
| AP-04 | Terms immutable once used by an approved facility | CRMS | B | `LoanProductVersion` (no setters; superseded, never edited), `ProductGateRequest.OfferedOnVersionId` | ProductVersionTests.CP_07_AC_09_AP_04_A_facility_keeps_its_version_and_a_booking_keeps_the_terms_it_was_offered_on | 7f38173, b205026 | Pass (test) |
| AP-05 | Configuration never creates a receivable | CRMS | B | `ProposeProductVersionHandler`, `ProposeProgrammeMappingHandler` | ProductVersionTests.CP_01_AP_05_A_draft_version_creates_no_booking_facility_or_financial_record | 7f38173 | Pass (test) |
| AP-06 | Credit offer never bypasses portal supplier authorisation | Both | A | `RhshfWebhookPayloadBuilder`, `FacilityBookedCallbackHandler` | ProductFacilityReferenceTests.AP_06_The_booked_facility_message_carries_no_supply_instruction | dbc98be, 7c034f7 | Partial: CRMS half passes (the FACILITY_BOOKED block carries no supply instruction; CREDIT_APPROVED unchanged); portal half not evidenced |
| AP-07 | Interest, tenor, grace and channels come from approved product rules | CRMS | B | `ProductVersionRules`, `ProductVersionGate` (amount, tenor, borrower type, core banking terms) | ProductVersionTests.AP_07_Amount_and_tenor_outside_the_version_are_refused; CP_17_*; CP_18_* | 7f38173, b205026 | Pass (test) |
| AP-08 | Sensitive configuration needs independent approval | CRMS | B | `LoanProductVersion.Approve`, `ProgrammeProductMapping.Approve`, `ApproveRetirement` | ProductVersionTests.CP_02_SEC_04_AP_08_Activation_without_a_checker_role_is_refused; CP_03_SEC_05_* | 7f38173 | Pass (test) |
| AP-09 | Product change never recalculates historical obligations | CRMS | B | `ProductVersionRules.ValidateTerms` (no backdating), `CreditFacility.ProductVersionId` | ProductVersionTests.SEC_10_AP_09_No_version_may_start_in_the_past_and_an_approved_version_cannot_be_edited; CP_07_* | 7f38173 | Pass (test) |
| AP-10 | Facility traceable to CRMS, core banking and GL | CRMS | A | `CreditFacility` (reference, `CbsLoanId`, loan account, product version); `GlPostingReconciliation` (GL journal reference per mirrored transaction) | CreditFacilityTests.Disbursed_MakesItActive_RecordsLoanAndDates_RaisesBookedOnce; GlReadbackTests.REC4_the_nightly_run_now_checks_the_gl_of_every_mirrored_transaction_including_ones_the_crms_did_not_post | 6abd33d, b205026, ce4f7ac4 | Pass (test): facility to core banking loan to each transaction to its GL journal (GlReconciliationEnabled, off) |
| FR-001 | Product register: code, category, borrower types, programmes, limits, policies, status, dates, approval ref | CRMS | B | `LoanProductVersion`, `ProgrammeProductMapping`, Admin > Product Versions | ProductVersionTests.FR_001_A_version_holds_every_register_field; LoanProductVersionTests.FR_001_* | 7f38173, f241edf | Pass (test) |
| XP-RHSHF | RH-SHF: FAC borrower; EOP is input; offer governs; no farmer loans | Both | A | `FacilityOrigins.ForRhshf` (borrower type FAC, offer) | BookRhshfDisbursementHandlerTests.Book_Disbursed_ChecksExposureFirst_ThenRecordsTheFacilityAfterTheCase; DrawdownTests.BK_01_AC_03_The_EOP_above_the_offer_the_offer_governs_the_booking, BK_14_BI_09_BI_10_AC_11_Supplier_commitments_and_unassigned_inputs_create_no_principal | 0dee04d, 6abd33d, ace51c9, 18ab112 | Partial: CRMS half passes (FAC borrower, offer link, the offer governs over the EOP, no farmer or supplier principal); portal half not evidenced |
| XP-CPF | CPF: member-level booking, cooperative guarantees, own terms | CRMS | E | `ProgrammeAdapters` | ProgrammeAdapterTests | — | Not started |
| XP-NAP | NAPEIFP: ESP borrower; subsidy, lease and virtual-account collections distinct | CRMS | E | `NapeifpFinancingAdapter`, `ProgrammeAsset` (lease-to-own), `ProgrammeSubsidy` (own ledger), `ProgrammeRepaymentAttribution` (virtual account) | NapeifpAdapterTests.ADP_008_*, ADP_009_*, NAP_SUBSIDY_*, ADP_014_* | a94426b9, e3425700 | Pass (test). The ESP is the only borrower; leases, the REA subsidy and virtual-account collections are each their own record, never the loan's balance |
| SEC-01 | No two products with the same code | CRMS | B | `LoanProductConfiguration` unique index on `Code` | ProductVersionTests.SEC_01_SEC_02_SEC_09_The_database_holds_one_code_one_active_version_and_one_open_change_per_product (model); ProductVersionRealDbTests.SEC_01_* | 7f38173, 7c034f7 | Built, needs TEST check: check I in docs/loan-repayment/test-environment-checks.md |
| SEC-02 | No conflicting active product versions | CRMS | B | `LoanProductVersion.ActiveMarker` unique index, `Revision` token | ProductVersionTests.CP_05_SEC_03_SEC_02_*; LoanProductVersionTests.SEC_02_*; ProductVersionRealDbTests.SEC_02_CP_15_* | 7f38173 | Built, needs TEST check: check I |
| SEC-03 | No overlapping effective dates | CRMS | B | `ProductVersionRules.CheckOverlap` | ProductVersionTests.CP_05_SEC_03_SEC_02_Overlapping_versions_are_refused_and_the_active_one_is_closed_the_day_before_the_next | 7f38173 | Pass (test) |
| SEC-04 | No unauthorised activation | CRMS | B | `LoanProductVersion.Approve` (checker role), `ActivateLoanProductHandler` refused under versioning | ProductVersionTests.CP_02_SEC_04_AP_08_*; Direct_edits_and_activation_of_a_versioned_product_are_refused_and_allowed_while_off | 7f38173, b205026 | Pass (test) |
| SEC-05 | No self-approval | CRMS | B | `LoanProductVersion.Approve`, `ApproveRetirement`, `ProgrammeProductMapping.Approve` (by user id, no admin exception) | ProductVersionTests.CP_03_SEC_05_The_maker_cannot_approve_their_own_version_even_as_system_administrator | 7f38173 | Pass (test) |
| SEC-06 | No duplicate facility identity | CRMS | A | `CreditFacilityConfiguration` unique indexes (reference; track, source, cycle; loan id) | CreditFacilityRecordingTests.TheDatabaseHoldsOneFacilityPerReference_PerCaseAndCycle_AndPerLoan (model only) | 6abd33d, 64f639d | Built, needs TEST check: check E in docs/loan-repayment/test-environment-checks.md |
| SEC-07 | No cross-programme borrower misclassification | CRMS | A | `FacilityOrigins` (track, programme, borrower type per track) | CreditFacilityBackfillTests.CreatesOneFacilityPerDisbursedLoan_OnEveryTrack_WithoutCoreBanking; PortalServicingReadTests.A_loan_on_another_track_is_never_served_to_the_portal | e8f0ad7, 9ca871b | Pass (test) |
| SEC-08 | No stale configuration approval | CRMS | B | `ApproveProductVersionHandler` (core banking re-read, based-on version, revision, start date) | ProductVersionTests.SEC_08_A_stale_approval_is_refused | 7f38173 | Pass (test) |
| SEC-09 | No concurrent conflicting amendments | CRMS | B | `OpenMarker` unique index, `Revision` token | ProductVersionTests.SEC_09_A_second_change_while_one_is_open_is_refused; SEC_09_CP_15_Two_checkers_approving_the_same_version_at_once_apply_it_once; ProductVersionRealDbTests.SEC_09_AC_11_* | 7f38173 | Built, needs TEST check: check I (in-memory tests pass) |
| SEC-10 | No silent change to historical facility terms | CRMS | B | `LoanProductVersion` (no setters), `CreditFacility.ProductVersionId` | ProductVersionTests.SEC_10_AP_09_*; CP_07_AC_09_AP_04_* | 7f38173, b205026 | Pass (test) |
| SEC-11 | No unauthorised access to borrower identity | CRMS | B | Product configuration holds no borrower data; `GET /api/v1/LoanProducts/{id}/versions` limited to SystemAdmin, RiskManager | ProductVersionTests.SEC_11_AC_05_The_product_configuration_carries_no_borrower_identity_and_no_programme_specific_fields; OpenApiDocumentTests.Loan_products_are_read_by_staff_and_changed_by_those_who_manage_them | f241edf, 7c034f7 | Pass (test) |
| FIX-01 | RH-SHF books on the product's terms of the day, not the accepted offer's; stop if they differ | CRMS | A | `BookRhshfDisbursementHandler` (switch RhshfBookOnAcceptedOfferTerms, off) | BookRhshfDisbursementHandlerTests.OfferTerms_On_* (5 tests), OfferTerms_Off_BooksOnTheProductsTermsAsBefore | a2373e4, 5431a2a | Pass (test) |
| CP-01 | Draft product creates no booking (passes today) | CRMS | B | `ProposeProductVersionHandler` | ProductVersionTests.CP_01_AP_05_A_draft_version_creates_no_booking_facility_or_financial_record | 7f38173 | Pass (test) |
| CP-02 | Activation without checker refused | CRMS | B | `LoanProductVersion.Approve` | ProductVersionTests.CP_02_SEC_04_AP_08_Activation_without_a_checker_role_is_refused; LoanProductVersionTests.CP_02_CP_03_CP_04_* | 7f38173 | Pass (test) |
| CP-03 | Maker self-approval refused | CRMS | B | `LoanProductVersion.Approve` | ProductVersionTests.CP_03_SEC_05_The_maker_cannot_approve_their_own_version_even_as_system_administrator | 7f38173 | Pass (test) |
| CP-04 | Approved version activates | CRMS | B | `ApproveProductVersionHandler` | ProductVersionTests.CP_04_AC_02_An_approved_version_is_active_and_in_force_from_its_date | 7f38173 | Pass (test) |
| CP-05 | Overlapping effective versions refused | CRMS | B | `ProductVersionRules.CheckOverlap` (policy: the active version closes the day before the next) | ProductVersionTests.CP_05_SEC_03_SEC_02_*; LoanProductVersionTests.CP_05_SEC_03_* | 7f38173 | Pass (test) |
| CP-06 | Amending active interest terms creates a new version | CRMS | B | `ProductVersionGate` (core banking difference refused), `ApproveProductVersionHandler` | ProductVersionTests.CP_06_Amending_interest_in_core_banking_needs_a_new_approved_version_and_the_old_one_is_kept | 7f38173 | Pass (test) |
| CP-07 | Existing facility keeps its terms after product change | CRMS | A, B | `BookRhshfDisbursementHandler`, `CreditFacility.ProductVersionId`, `ProductGateRequest.OfferedOnVersionId` | BookRhshfDisbursementHandlerTests.OfferTerms_On_ProductRateChangedSinceAcceptance_RefusesWithoutBooking; ProductVersionTests.CP_07_AC_09_AP_04_*; BookRhshfDisbursementHandlerTests.LR002_CP_07_* | 5431a2a, b205026 | Pass (test) |
| CP-08 | FAC eligible only for authorised products (borrower type checked) | CRMS | B | `ProductVersionGate` (borrower type) | ProductVersionTests.CP_08_A_FAC_is_eligible_only_for_a_product_version_that_lends_to_FACs | b205026 | Pass (test) |
| CP-09 | CPF member stays the individual borrower | CRMS | E | `ProgrammeAdapters` | ProgrammeAdapterTests | — | Not started |
| CP-10 | NAPEIFP ESP liability preserved | CRMS | E | `NapeifpFinancingAdapter.MapApproved` (one mapping, the ESP), `BookingTermsAsync` (ESP only) | NapeifpAdapterTests.ADP_008_NAP_001_NAP_002_BK_18_CP_10_* | a94426b9, e3425700 | Pass (test) |
| CP-11 | Farmer in several programmes: no duplicate liability | CRMS | B | `ProgrammeProductMapping` | ProductVersionTests.AP_03_CP_11_One_product_serves_two_programmes_by_mapping_without_creating_any_liability | 7f38173 | Pass (test): a product serves several programmes by mapping and configuration creates no liability; a CPF member is a participant, never a borrower by membership, and is booked only on its own approved mapping (ProgrammeAdapterTests.ADP_002_*, ADP_003_CPF_008_DOD_03_*); a NAPEIFP farmer is never a borrower at all, so no farmer liability arises in either programme (NapeifpAdapterTests.ADP_009_*, commit e3425700) |
| CP-12 | Facility follows the offer when EOP differs | Both | A | `CreditFacility` (`ApprovedEopAmount` apart from `ApprovedAmount`), `RhshfCreditProfile.Ratify` (switch RhshfOfferBelowEop), `FacilityBookingCheck` | DrawdownTests.BK_01_AC_03_*; BookingLifecycleTests.INV_01_CP_12_BR_003_* | 6abd33d, 0dee04d, f9b0c18, 18ab112, 735ad50 | Pass (test): CRMS half; portal half not evidenced |
| CP-13 | Duplicate facility reference refused | CRMS | A | `CreditFacilityConfiguration` unique index on the reference, `FacilityBookingRecorder` | CreditFacilityRecordingTests.AReferenceHeldByAnotherCase_IsNotWrittenOver | 0dee04d, 64f639d | Built, needs TEST check: check E in docs/loan-repayment/test-environment-checks.md |
| CP-14 | Unauthorised API access refused (passes today) | CRMS | B | Handler role checks; `[Authorize(Roles = "SystemAdmin,RiskManager")]` on the versions endpoint and on Admin > Product Versions | ProductVersionTests.CP_14_Staff_without_a_product_role_cannot_propose_approve_map_or_retire; OpenApiDocumentTests.Loan_products_are_read_by_staff_and_changed_by_those_who_manage_them | f241edf | Pass (test) |
| CP-15 | Concurrent amendments: no conflicting active config | CRMS | B | `Revision` token, `ActiveMarker` and `OpenMarker` unique indexes | ProductVersionTests.SEC_09_CP_15_* (in-memory); ProductVersionRealDbTests.SEC_02_CP_15_* | 7f38173 | Built, needs TEST check: check I |
| CP-16 | Retired product: existing facilities still serviceable | CRMS | B | `LoanProductVersion.ApproveRetirement`, `ProductVersionGate` | ProductVersionTests.CP_16_A_retired_product_takes_no_new_offers_or_bookings_and_its_facilities_are_untouched; LoanProductVersionTests.CP_16_* | 7f38173, b205026 | Pass (test) |
| CP-17 | Invalid repayment channel rejected | CRMS | B | `ProductVersionRules.PermittedChannels` | ProductVersionTests.CP_17_An_invalid_repayment_channel_is_refused; LoanProductVersionTests.CP_17_* | 7f38173 | Pass (test) |
| CP-18 | Invalid tenor/grace combination refused | CRMS | B | `ProductVersionRules.ValidateTerms` | ProductVersionTests.CP_18_An_invalid_tenor_and_grace_combination_is_refused; LoanProductVersionTests.CP_18_* | 7f38173 | Pass (test) |
| CP-19 | Duplicate approval request has no duplicate effect | CRMS | B | `ApproveProductVersionHandler` | ProductVersionTests.CP_19_A_repeated_approval_has_no_second_effect | 7f38173 | Pass (test) |
| CP-20 | Existing RH-SHF financing records unchanged | Both | B | Switch off: `ProductVersionGate` reads nothing | BookRhshfDisbursementHandlerTests.CP_20_CP_22_AC_12_With_versioning_off_the_booking_is_exactly_as_before; ProductFacilityReferenceTests.CP_24_CP_20_* | b205026, 913f82e | Partial: CRMS half passes; portal half not evidenced |
| CP-21 | Existing credit decisions unchanged | CRMS | B | Switch off: `ProductVersionGate` not applicable | CorporateAndNampBookingOrderTests.LR002_CP_21_A_corporate_booking_with_versioning_off_books_as_before; RatifyRhshfCaseHandlerTests.LR002_A_return_or_decline_is_never_held_up_by_the_product_check | b205026 | Pass (test) |
| CP-22 | Existing loan accounts unchanged | CRMS | B | Retries resuming a created loan are never re-checked; facilities keep their version | BookRhshfDisbursementHandlerTests.CP_20_CP_22_AC_12_*; LR002_A_retry_resuming_a_loan_core_banking_created_is_not_checked_again; ProductVersionTests.CP_16_* | b205026 | Pass (test) |
| CP-23 | Complete immutable configuration history | CRMS | B | `ProductConfigurationChange` (append-only), audit log | ProductVersionTests.CP_23_The_configuration_history_is_complete_and_in_order | 7f38173 | Pass (test) |
| CP-24 | Portal gets correct product and facility references | Both | B | `RhshfPortalFacilityPayload`, `PortalFacilityDto` (product code and version, omitted until recorded) | ProductFacilityReferenceTests.CP_24_* (3 tests) | 913f82e | Partial: CRMS half passes; portal half not evidenced |
| CP-25 | Switch off: no new configuration activation | CRMS | B | `ProductVersioningEnabled` (off, product-scopable) | ProductVersionTests.CP_25_With_the_switch_off_nothing_is_activated_and_offers_and_bookings_are_not_checked; CP_25_The_switch_is_registered_off_and_can_be_scoped_to_one_product | 7f38173 | Pass (test) |
| AC-01 | Existing entities assessed and reused | CRMS | B | `Assessment`: see AP-01 | Review: docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md section 2 | 7f38173 | Done (document): see AP-01 |
| AC-02 | Products configurable and versioned | CRMS | B | `LoanProductVersion`, Admin > Product Versions | ProductVersionTests.CP_04_AC_02_* | 7f38173, f241edf | Pass (test); page not yet opened in a browser |
| AC-03 | Borrower identities and roles modelled | CRMS | A | `CreditFacility` (`BorrowerType`: FAC, individual, corporate, cooperative member, ESP, cooperative), `FacilityOrigins` | CreditFacilityBackfillTests.CreatesOneFacilityPerDisbursedLoan_OnEveryTrack_WithoutCoreBanking; LoanProductVersionTests.AC_03_* | e8f0ad7, 7f38173 | Pass (test) |
| AC-04 | FAC, CPF member and ESP structures supported | CRMS | E | `CpfFinancingAdapter` (cooperative, member, both), `NapeifpFinancingAdapter` (ESP), `FacilityBorrowerType` | ProgrammeAdapterTests.ADP_003_*; NapeifpAdapterTests.ADP_008_*, ADP_009_* | 254e071f, a94426b9, e3425700 | Pass (test) |
| AC-05 | Programme rules kept out of the generic domain | CRMS | B | `ProductVersionRules`, `ProgrammeProductMapping` (programme codes are data) | ProductVersionTests.SEC_11_AC_05_* | 7f38173 | Pass (test) |
| AC-06 | Facility linked to authoritative credit approval | CRMS | A | `FacilityOrigins` (offer id and version) | BookingLifecycleTests.FR_003_Corporate_and_NAMP_facilities_carry_their_offers_id_and_version; BookRhshfDisbursementHandlerTests.Book_Disbursed_ChecksExposureFirst_ThenRecordsTheFacilityAfterTheCase; CreditFacilityBackfillTests | 0dee04d, e8f0ad7, ace51c9, 735ad50 | Pass (test): every track's facility carries its offer id and version |
| AC-07 | Approved limits and loan balances separate | CRMS | B | `CreditFacility` (`ApprovedAmount`, `FacilityLimit` apart from `BookedPrincipal`, `DrawnPrincipal`) | CreditFacilityTests.Create_StartsRequested_MasksTheAccount_KeepsMeasuresApart | 6abd33d | Pass (test); drawdowns against the limit are LR-003 (Wave B, `Drawdowns`) |
| AC-08 | Sensitive configuration needs maker-checker | CRMS | B | Versions, retirement and mappings: two people | ProductVersionTests.CP_02_*, CP_03_*, Programme_mappings_need_a_second_person_*, CP_16_* | 7f38173 | Pass (test) |
| AC-09 | Historical facility terms unchanged after updates | CRMS | B | `CreditFacility.ProductVersionId` | ProductVersionTests.CP_07_AC_09_AP_04_* | b205026 | Pass (test) |
| AC-10 | APIs enforce programme and borrower boundaries | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal | 9ca871b | Pass (test) |
| AC-11 | Concurrency and idempotency verified | CRMS | B | `Revision` tokens, unique indexes | ProductVersionTests.SEC_09_CP_15_*, CP_19_*; ProductVersionRealDbTests (3) | 7f38173, 7c034f7 | Built, needs TEST check: check I |
| AC-12 | No unintended booking or posting | CRMS | B | Switch off: nothing read | BookRhshfDisbursementHandlerTests.CP_20_CP_22_AC_12_*; ProductVersionTests.CP_01_AP_05_* | b205026 | Pass (test) |
| AC-13 | Staging tests and integrity checks pass | CRMS | B | `Certification` | UAT; test-environment-checks.md A, I, M | 36b99388 | Built, needs TEST check: migration LoanRepaymentWaveB1 written (not yet applied); checks A, I and M and a browser pass of Admin > Product Versions |
| AC-14 | BOA approves the policy decisions | BOA | — | `BOA` | Sign-off | — | Not started |

## LR-003 (#7): offer-to-booking lifecycle and facility booking

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| FR-001 | Booking readiness: approved, current, accepted, conditions met, borrower, product, amount, security, no hold, not booked | CRMS | B | `GetFacilityBookingReadinessHandler` (OFFER_CURRENT, SECURITY_VERIFIED, PROGRAMME_AND_BORROWER, WITHIN_AUTHORITY added while FacilityBookingReadinessGate is on), `FacilityBookingGate` | BookingReadinessTests.FR_001_AC_01_* | ebceeef, 735ad50 | Pass (test): a hard gate on all three tracks while FacilityBookingReadinessGate is on (off) |
| FR-002 | Offer-to-facility lifecycle with separate approval, acceptance, booking, drawdown and repayment statuses | CRMS | B | `FacilityBookingRequestStatus`, `CreditFacilityStatus`, `FacilityDrawdownStatus`, `GetFacilityLifecycleHandler` | BookingLifecycleTests.FR_002_* | ace51c9, 18ab112, 735ad50 | Pass (test) |
| FR-003 | Immutable facility identity (borrower, product version, programme, season, offer, CBS ref) | CRMS | A | `CreditFacility` (no setters; a different loan id is not taken; blank borrower and limit above authority refused), `FacilityOrigins` (corporate offer letter id and version, NAMP offer on the application) | CreditFacilityTests.ADifferentLoanId_IsNotTaken_AndSendsToReconciliation; CreditFacilityRecordingTests.RepeatedBooking_*; BookingLifecycleTests.FR_003_AC_02_*, FR_003_Corporate_and_NAMP_facilities_carry_their_offers_id_and_version | 6abd33d, 0dee04d, ace51c9, ebceeef, 735ad50 | Pass (test): product version recorded by LR-002 (ProductVersioningEnabled); corporate and NAMP facilities now carry their offer's id and version |
| FR-004 | Requested, EOP, offer, limit, drawdown, booked, outstanding kept as separate measures | CRMS | B | `CreditFacility` (`RequestedAmount`, `ApprovedEopAmount`, `ApprovedAmount`, `FacilityLimit`, `BookedPrincipal`, `DrawnPrincipal`, `UndrawnAmount`); outstanding from `LoanBalanceProjection` | DrawdownTests.BK_13_AC_04_FR_004_* | ace51c9, 18ab112 | Pass (test) |
| FR-005 | Booking request carries offer version, amount, evidence, correlation ID, idempotency key | CRMS | B | `FacilityBookingRequest`, `RaiseFacilityBookingRequestHandler` | BookingMakerCheckerTests.FR_005_FR_018_* | ace51c9, ebceeef, 18ab112 | Pass (test) |
| FR-006 | Booking maker and independent checker; no Super Admin bypass | CRMS | B | `ApprovalActionType.FacilityBooking` (matrix: FC checker stage held by GM Finance), `DecideFacilityBookingRequestHandler`, `FacilityBookingGate` | BookingMakerCheckerTests.FR_006_*, BK_05_*; BookingApprovedOnMyApprovalsTests.FR_006_* | d6d2784, ebceeef, 18ab112, c19cf77 | Pass (test) |
| FR-007 | Core banking booking: timeout is not failure; pending reconciliation; never resubmit under a new identity | CRMS | B | `FacilityBookingRequest` (PendingReconciliation, UnderInvestigation), `ResolveFacilityBookingHandler`, `IFineractDirectService.FindLoanIdByExternalIdAsync` | BookingPendingReconciliationSimTests.BK_10_FR_007_*, FR_007_* | 9079602, ebceeef, 18ab112 | Pass (test, simulator) |
| FR-008 | Drawdown and utilisation reconciliation against #75/#78 | Both | B | `FacilityDrawdown` (`UtilisationReference` evidence only), `FacilityDrawdownExecution` (read-back by externalId), `GetFacilityReconciliationHandler` | DrawdownTests.BK_14_*, BI_06_*, FR_008_*; BookingDashboardTests.FR_017_A_drawdown_* | ace51c9, ebceeef, 18ab112, ca99c66 | Pass (test): CRMS half; the portal's #75/#78 utilisation feed is the portal team's |
| FR-009 | Programme-specific booking triggers (RH-SHF, CPF member, NAPEIFP ESP) | CRMS | E | `ProgrammeFacilityBooking` (on the adapter's own track), `CpfFinancingAdapter`, `NapeifpFinancingAdapter` (an approved programme credit decision maps to facilities; each books through the LR-003 request, approval and gate) | ProgrammeAdapterTests.CPF_005_ADP_003_*, ADP_003_CPF_008_DOD_03_*; NapeifpAdapterTests.NAP_006_FR_009_* | 70742690, 254e071f, a94426b9, e3425700 | Pass (test). RH-SHF follows the approved booking rule (BD-01 default); CPF (cooperative and member) and the NAPEIFP ESP book through the shared request, approval and gate |
| FR-010 | Offer amendment keeps versions; no silent recalculation of a booked facility | CRMS | B | `FacilityBookingGate`, `DecideFacilityBookingRequestHandler` (amount or offer changed since the request: refused), `FacilityBookingCheck` | BookingLifecycleTests.FR_010_*; BookingReadinessTests.BK_08_* | ebceeef, 735ad50 | Pass (test) |
| FR-011 | Booking uniqueness on facility, offer version, source ref, instruction, CBS ref, key | CRMS | B | Unique indexes: `FacilityBookingRequests` (OpenSlot, IdempotencyKey, Reference), `FacilityDrawdowns` (ExternalId, CbsTransactionId), `CreditFacilities` (reference, source, CBS loan) | BookingRealDbTests.BK_28_FR_011_*; BookingMakerCheckerTests.BK_06_BK_28_* | ace51c9, 735ad50 | Built, needs TEST check: check K |
| FR-012 | Concurrent booking, amendment, withdrawal and callbacks revalidated inside one transaction | CRMS | B | `FacilityBookingRequest.Version` and `CreditFacility.Version` tokens, `FacilityBookingRequestRepository.TrySaveAsync`, readiness re-run at approval and at booking | BookingRealDbTests.BK_21_AC_07_FR_012_*; BookingLifecycleTests.BK_21_* | ace51c9, ebceeef, 735ad50 | Built, needs TEST check: check K |
| FR-013 | Booking-to-amortisation handoff of confirmed terms only | CRMS | B | `ScheduleVersionRecorder` (LR-004), `CreditFacility` (no booked principal until a drawdown is confirmed) | ScheduleVersionTests.SCOPE_8_BR_001_*, BR_001_A_loan_core_banking_created_but_never_confirmed_is_held; DrawdownTests.BK_13_* | d9bbfeb, 18ab112 | Pass (test) |
| FR-014 | Repayment only against a booked, serviceable facility | CRMS | A | `GetRepaymentsViewHandler`, `GetPortal*Handler` | RepaymentsViewTests.A_case_with_no_booked_loan_shows_no_facility | 05c6dfb | Partial: read-back runs only for a facility with a core banking loan (test passes); the grain offset (LR-009) posts only to an active booked loan and holds an offset whose loan was settled since approval (GrainRepaymentTests.GR_REVAL_and_GR_004_a_loan_settled_after_approval_holds_the_offset_and_nothing_is_posted, 005e52f4); cash (LR-010) is merged; Partial until both are checked on TEST |
| FR-015 | Exposure check at booking (Farmer 360), no auto-reject | CRMS | B | `FacilityBookingRecorder.CheckExposureAsync`, `Summarise` (switch FacilityExposureCheckAtBooking) | BookingReadinessTests.BK_19_FR_015_*; CreditFacilityRecordingTests.*Exposure* | 19377f5, 735ad50 | Pass (test) |
| FR-016 | Historical Wet Season facilities linked, not re-booked | CRMS | B | `SearchCoreBankingLoansForLinkHandler`, `RequestHistoricalFacilityLinkHandler`, `DecideHistoricalFacilityLinkHandler`, `CreditFacility.LinkExistingLoan` (switch HistoricalFacilityOnboardingEnabled) | HistoricalOnboardingTests.* | ace51c9, ebceeef, 735ad50 | Pass (test, simulator). Opening-balance certification is LR-015 |
| FR-017 | Booking reconciliation dashboard with owner, reason and next action | CRMS | B | `BookingReconciliationReader` (ten views), Admin > Booking Reconciliation, `GET /api/crms/facility-booking-exceptions` (switch FacilityBookingReconciliation) | BookingDashboardTests.FR_017_* | ebceeef, 735ad50, ca99c66, 9f1ab85 | Pass (test). Browser check on TEST still to do |
| FR-018 | Immutable booking evidence correlated across CRMS, portal and core banking | CRMS | B | `FacilityBookingRequestEvent` (append-only), sealed readiness evidence with SHA-256, correlation id on the request, the approval and the portal update; instruction reference and loan externalId | BookingMakerCheckerTests.FR_005_FR_018_*, BK_04_AC_05_* | ace51c9, ebceeef, 18ab112 | Pass (test) |
| FR-019 | Feature controls for every booking write path, off by default | CRMS | B | `FinancialSwitch` (RhshfBookOnAcceptedOfferTerms, CorporateConditionsPrecedentGate, ClaimStageBeforeBooking, FacilityExposureCheckAtBooking, FacilityBookingMakerChecker, FacilityBookingReadinessGate, FacilityPartialDrawdowns, FacilityBookingReconciliation, FacilityBookingEvents, RhshfOfferBelowEop, HistoricalFacilityOnboardingEnabled) | FinancialSwitchTests.*; ServicingControlsTests.Every_switch_reads_off_after_seeding_and_unknown_names_read_off; BookingMakerCheckerTests.BK_25_*; RegressionBeforeAfterTests.AC_17_* | bb56e87, 19377f5, fe8fedf, 735ad50 | Partial: every new booking write path is behind a two-person switch, off (tests pass). Accepted deviation, awaiting the user's confirmation: the facility record (now with offer id and version on corporate and NAMP) is written on every booking, and back-filled at startup, without a switch |
| API-BK | Booking readiness, requests, approve/reject, facility, drawdowns, reconciliation, exceptions endpoints | CRMS | B | `FacilityBookingController` | OpenApiDocumentTests.*; PortalCannotChangePrincipalTests.BI_13_Booking_drawdowns_and_links_are_staff_only_* | ca99c66, 8da3c21 | Pass (test) |
| EVT-BK | Offer, booking, drawdown and reconciliation events with event ID, schema and state version | CRMS | B | `FacilityBookingEvents`, `ServicingPortalEventWriter.RaiseBookingAsync` (FACILITY_BOOKING_REQUESTED, _APPROVED, _SUBMITTED, _FAILED, _RECONCILIATION_REQUIRED, FACILITY_DRAWDOWN_CONFIRMED, FACILITY_RECONCILED, stored as BookingRequested and the like; switch FacilityBookingEvents) | FacilityEventTests.EVT_BK_* | ebceeef, 735ad50 | Pass (test). OFFER_READY, OFFER_ACCEPTED and FACILITY_BOOKED were already sent; corporate and NAMP have no portal for these and keep the request history |
| BI-01 | Booked facility has valid credit authority | CRMS | B | `FacilityBookingGate` (readiness DECISION_APPROVED, approved request) | BookingReadinessTests.BI_01_AC_01_* | ebceeef, 735ad50 | Pass (test) |
| BI-02 | Limit not above authority without amendment | CRMS | B | `CreditFacility.Create`, `RequestDrawdown`, `FacilityBookingRequest.Raise`, readiness WITHIN_AUTHORITY | DrawdownTests.BK_15_BI_02_*; BookingReadinessTests.BK_29_BI_02_*; BookingLifecycleTests.FR_003_AC_02_* | ace51c9, 18ab112, 735ad50 | Pass (test) |
| BI-03 | Booked principal follows recognition rules | CRMS | B | `CreditFacility.ConfirmDrawdown` (BD-01: owed from core banking's confirmed disbursement) | DrawdownTests.BK_13_*, BI_03_BI_05_* | ace51c9, 18ab112 | Pass (test) |
| BI-04 | One offer cannot book two facilities | CRMS | B | Unique OpenSlot on `FacilityBookingRequests`; unique facility per case and cycle | BookingRealDbTests.BI_04_BK_07_AC_06_*; BookingMakerCheckerTests.BK_06_BK_28_* | ace51c9, 735ad50 | Built, needs TEST check: check K |
| BI-05 | Duplicate callback cannot duplicate principal | CRMS | B | `CreditFacility.ConfirmDrawdown` (once per drawdown and per CBS transaction), unique `CbsTransactionId` | DrawdownTests.BI_03_BI_05_*; BookingRealDbTests.BI_05_* | ace51c9, 18ab112, 735ad50 | Built, needs TEST check: check K (unit test passes) |
| BI-06 | Timeout never triggers a second booking | CRMS | B | `FacilityBookingGate` (retry continues the same instruction), `ResolveFacilityBookingHandler`, `FacilityDrawdownExecution`; core banking's own maker-checker read from its command log (`IFineractDirectService.GetLoanCommandLogAsync`, GET /audits; `CoreBankingHolds`) by the staff read-back and the nightly `ServicingReconciliationJob.SettleCoreBankingHoldsAsync` | BookingPendingReconciliationSimTests.BI_06_AC_09_*; DrawdownTests.BI_06_*; CoreBankingHoldTests.* (rejected or deleted there: drawdown Failed, limit freed, audit row; approved: counted by the loan read-back; still held: waits with its age on the booking reconciliation dashboard; a held loan creation is never "no loan" and is not sent twice); FineractBookingResumeTests.CreateHeldForAChecker_IsHeldWithoutRecordingALoan, CreateStillHeldForAChecker_IsNotSentASecondTime | ebceeef, 18ab112, bbc8f1f7, 2f588aed | Built, needs TEST check: the CRMS's handling passes against the simulator; core banking's real command log is proven by check Q step 7 (the CRMS's core banking user needs READ_AUDIT) |
| BI-07 | Withdrawn or superseded offer cannot book | CRMS | B | readiness OFFER_CURRENT | BookingReadinessTests.BK_09_BI_07_* | ebceeef, 735ad50 | Pass (test) |
| BI-08 | Booking cannot bypass maker-checker | CRMS | B | `FacilityBookingGate` on the RH-SHF, corporate and NAMP (deployment and retry) booking paths | BookingMakerCheckerTests.BI_08_*; CorporateAndNampBookingOrderTests.BK_30_BI_08_* | ebceeef, 18ab112, 735ad50 | Pass (test) |
| BI-09 | Supplier commitments are not drawdowns | Both | B | `FacilityDrawdown` (a supplier reference is evidence only) | DrawdownTests.BK_14_BI_09_BI_10_AC_11_* | ace51c9, 18ab112 | Pass (test): CRMS half; portal half not evidenced |
| BI-10 | Unassigned financed inputs create no principal | Both | B | as BI-09 | DrawdownTests.BK_14_BI_09_BI_10_AC_11_* | ace51c9, 18ab112 | Pass (test): CRMS half; portal half not evidenced |
| BI-11 | Historical loans not recreated | CRMS | B | `FacilityBookingGate` (a linked facility is never booked, every switch off), `CreditFacility.LinkExistingLoan` | HistoricalOnboardingTests.BK_16_BI_11_AC_10_*, BI_11_* | ace51c9, ebceeef, 735ad50 | Pass (test, simulator) |
| BI-12 | Balances reconcile with core banking | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `ServicingReconciliationJob` | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch, The_nightly_run_records_its_counts_and_runs_once_per_day | 4d21518, 4343339 | Pass (test) |
| BI-13 | RH-SHF cannot change booked principal | Both | A | `RhshfServicingController`, `GetPortal*Handler` (GET only; refresh takes no amount); `CreditFacility.BookedPrincipal` from core banking; booking endpoints staff only | PortalCannotChangePrincipalTests.BI_13_* | 9ca871b, 8da3c21 | Pass (test): CRMS half; portal half not evidenced |
| BI-14 | No schedule before booking confirmation | CRMS | B | `ScheduleVersionRecorder` (LR-004) | ScheduleVersionTests.BR_001_A_loan_core_banking_created_but_never_confirmed_is_held, AM_019_An_offer_never_booked_has_no_schedule_version | d9bbfeb | Pass (test) |
| BI-15 | Reversals keep the original booking history | CRMS | D | `Corrections` | ReversalTests.REV_R004_and_REV_R001_* | a1e2e6b6 | Pass (test): a reversal never edits the original; booking attempts, request history and drawdowns stay append-only |
| FIX-02 | Two officers booking one RH-SHF case at once could record twice and notify twice | CRMS | A | `BookRhshfDisbursementHandler`; booked-cycle unique index on `RhshfDisbursements`; `RhshfBookingGuardProbe` | BookRhshfDisbursementHandlerTests.SecondOfficer_* (3 tests); RhshfDisbursementUniqueBookingIndexTests; DuplicateKeyRefusalTests.Guard_probe_* | 5431a2a, cf2e585 | Built, needs TEST check: checks A and B |
| FIX-03 | Corporate offer-acceptance path skips conditions precedent before booking | CRMS | A | `LoanApplication` acceptance and booking gate (switch CorporateConditionsPrecedentGate, off) | CorporateAndNampBookingOrderTests.CorporateAcceptance_GateOn_OpenConditionPrecedent_IsRefused, CorporateBooking_GateOn_ConditionStillOpen_NothingGoesToCoreBanking | 9dcdfb4, bb56e87 | Pass (test). Browser check F on TEST still to do |
| FIX-04 | Corporate and NAMP check the stage after booking; check before | CRMS | A | Corporate and NAMP booking handlers (switch ClaimStageBeforeBooking, off) | CorporateAndNampBookingOrderTests.CorporateBooking_ClaimOn_*, NampDeployment_ClaimOn_*, NampRetry_ClaimOn_*; CorporateCoreBankingBookingStateTests.Claim_* | 9dcdfb4, 119dad4 | Pass (test) |
| BK-01 | EOP above offer: offer governs | CRMS | B | `RhshfCreditProfile.Ratify` (switch RhshfOfferBelowEop), `CreditFacility.ApprovedEopAmount`, `FacilityBookingCheck` (EOPs against the EOP total) | DrawdownTests.BK_01_AC_03_*, BD_04_*; BookingLifecycleTests.BK_01_FC1_*, INV_01_CP_12_BR_003_* | ace51c9, ebceeef, f9b0c18, 18ab112, 735ad50 | Pass (test): EOP 700m, offer 500m, booked 500m |
| BK-02 | Offer not accepted: booking refused | CRMS | B | readiness OFFER_ACCEPTED as a gate | BookingReadinessTests.BK_02_* | ebceeef, 735ad50 | Pass (test) |
| BK-03 | Conditions outstanding: blocked | CRMS | A | `LoanApplication` (switch CorporateConditionsPrecedentGate, off); readiness CONDITIONS_MET as a gate | CorporateAndNampBookingOrderTests.CorporateBooking_GateOn_ConditionStillOpen_NothingGoesToCoreBanking | 9dcdfb4 | Pass (test) |
| BK-04 | Valid offer and approvals: instruction permitted | CRMS | B | `FacilityBookingGate` | BookingMakerCheckerTests.BK_04_AC_05_* | ebceeef, 18ab112 | Pass (test) |
| BK-05 | Maker self-approval refused | CRMS | B | `ApprovalRequest.Decide`, `FacilityBookingRequest.MarkApproved`, `FacilityDrawdown.Approve` | BookingMakerCheckerTests.BK_05_*; DrawdownTests.FR_008_*; HistoricalOnboardingTests.FR_016_A_link_needs_* | d6d2784, ace51c9, 18ab112 | Pass (test) |
| BK-06 | Duplicate request: one booking | CRMS | A | `BookRhshfDisbursementHandler`, `FineractDirectService` (externalId resume), `FacilityBookingRecorder`; idempotent booking request | BookRhshfDisbursementHandlerTests.SecondOfficer_PressesBookAgainAfterBooking_*; FineractBookingResumeTests.Retry_*; BookingMakerCheckerTests.BK_06_BK_28_* | 5431a2a, 6a9edac, 0dee04d, 18ab112 | Pass (test) |
| BK-07 | Two simultaneous requests: no duplicate facility | CRMS | B | booked-cycle unique index; unique OpenSlot | BookRhshfDisbursementHandlerTests.SecondOfficer_LosesTheRaceAtSave_*; BookingRealDbTests.BI_04_BK_07_AC_06_* | 5431a2a, cf2e585, ace51c9 | Built, needs TEST check: checks B and K |
| BK-08 | Booking during amendment revalidates the offer | CRMS | B | readiness re-run at approval and at booking; request against facility offer and amount | BookingReadinessTests.BK_08_*; BookingLifecycleTests.FR_010_An_offer_amended_* | ebceeef, 735ad50 | Pass (test) |
| BK-09 | Withdrawn offer: refused | CRMS | B | readiness OFFER_CURRENT | BookingReadinessTests.BK_09_BI_07_* | ebceeef, 735ad50 | Pass (test) |
| BK-10 | Core banking timeout: pending reconciliation, no blind retry | CRMS | B | `FacilityBookingRequest` PendingReconciliation | BookingPendingReconciliationSimTests.BK_10_FR_007_* | ebceeef, 18ab112 | Pass (test, simulator) |
| BK-11 | Late confirmation after timeout resolves the existing booking | CRMS | B | `ResolveFacilityBookingHandler` | BookingPendingReconciliationSimTests.BK_11_AC_08_* | ebceeef, 18ab112 | Pass (test, simulator) |
| BK-12 | Duplicate core banking callback idempotent (core banking sends none today) | CRMS | B | read-back and portal-event dedup keys | BookingPendingReconciliationSimTests.BK_12_BK_22_*; FacilityEventTests.BK_12_* | ebceeef, 18ab112, 735ad50 | Pass (test) |
| BK-13 | ₦500m limit with ₦350m drawdown kept distinct | CRMS | B | `CreditFacility`, `FacilityDrawdown` | DrawdownTests.BK_13_AC_04_FR_004_* | ace51c9, 18ab112 | Pass (test, simulator) |
| BK-14 | Supplier assignment creates no principal | Both | B | `FacilityDrawdown` | DrawdownTests.BK_14_BI_09_BI_10_AC_11_* | ace51c9, 18ab112 | Pass (test): CRMS half |
| BK-15 | Partial drawdown gives correct utilised principal | CRMS | B | `FacilityDrawdownExecution` (switch FacilityPartialDrawdowns) | DrawdownTests.BK_15_BI_02_* | ebceeef, 18ab112 | Pass (test, simulator) |
| BK-16 | Existing historical facility not re-booked | CRMS | B | `FacilityBookingGate`, `CreditFacility.LinkExistingLoan` | HistoricalOnboardingTests.BK_16_BI_11_AC_10_* | ebceeef, 735ad50 | Pass (test, simulator) |
| BK-17 | CPF member booking: correct individual borrower | CRMS | E | `CpfFinancingAdapter.MapApproved` (member structure), `ProgrammeFacilityBooking` | ProgrammeAdapterTests.ADP_003_CPF_008_DOD_03_* | 254e071f | Pass (test): each member is booked on its own loan, to its own core banking client, linked to the cooperative's line. Member booking stays off until BOA decides C19-1 (setting CpfBorrower and a Member policy) |
| BK-18 | NAPEIFP: ESP stays legal borrower | CRMS | E | `NapeifpFinancingAdapter` | NapeifpAdapterTests.ADP_008_NAP_001_NAP_002_BK_18_* | a94426b9, e3425700 | Pass (test) |
| BK-19 | Farmer 360 exposure at booking with correct roles | CRMS | B | `FacilityBookingRecorder.Summarise` | BookingReadinessTests.BK_19_FR_015_* | 19377f5, 735ad50 | Pass (test) |
| BK-20 | Wrong programme or borrower refused | CRMS | B | readiness PROGRAMME_AND_BORROWER; `RaiseFacilityBookingRequestHandler` | BookingReadinessTests.BK_20_* | ebceeef, 735ad50 | Pass (test) |
| BK-21 | Concurrent booking and cancellation: consistent state | CRMS | B | `FacilityBookingRequest.Cancel` (refused once sent), version tokens | BookingLifecycleTests.BK_21_*; BookingRealDbTests.BK_21_AC_07_FR_012_* | ace51c9, 735ad50 | Built, needs TEST check: check K (sequential cases pass) |
| BK-22 | Repeated confirmation: no second schedule activation | CRMS | B | `ScheduleVersionRecorder` (LR-004), read-back idempotence | ScheduleVersionTests.AM_021_DOD_09_*, AM_022_Reading_the_same_schedule_again_records_nothing_new; BookingPendingReconciliationSimTests.BK_12_BK_22_* | d9bbfeb, 18ab112 | Pass (test) |
| BK-23 | Portal update failure: safe retry; NAMP partner update retried too | CRMS | B | RH-SHF outbox (`RhshfCallbackAttempt`, retried by the dispatcher); `NampCallbackService` bounded retry (switch FacilityBookingEvents) | FacilityEventTests.EVT_BK_AC_14_*, BK_23_* | ebceeef, 735ad50 | Pass (test) |
| BK-24 | Core banking/GL amount mismatch: exception and hold | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `GlReconciliationService`; `ApprovalGate` ReconciliationHold refuses a booking or posting while a difference is open | LoanServicingSyncTests.A_difference_from_core_banking_*, A_repayment_is_held_back_*; GlReadbackTests.CBS_013_*, CBS_014_and_GL_BAL_*, REC4_*; ApprovalGateTests.MC_024_reconciliation_mismatch_holds_the_posting; BookingLifecycleTests.FR_010_An_amendment_after_booking_* | 4d21518, ebceeef, ce4f7ac4, 7979bee3 | Pass (test): core banking and GL differences are exceptions and hold the loan (GL check behind GlReconciliationEnabled) |
| BK-25 | Switch off: new booking path refused | CRMS | B | `FinancialSwitch` (FacilityBookingMakerChecker and the booking corrections) | BookingMakerCheckerTests.BK_25_* (incl. a switch scoped to RHSHF or to the product, read the same before and after the facility exists); FinancialSwitchTests.A_programme_scope_matches_by_the_canonical_switch_code_however_the_case_spells_it; BookRhshfDisbursementHandlerTests.OfferTerms_Off_*; CorporateAndNampBookingOrderTests.*Off_* | bb56e87, 18ab112 | Pass (test) |
| BK-26 | Existing EOP and supplier records not mutated | Both | B | booking and drawdown handlers write only facility, request and approval rows | RegressionBeforeAfterTests.BK_26_BK_27_*; DrawdownTests.BK_14_* | 735ad50 | Pass (test): CRMS half |
| BK-27 | Before/after integrity of existing financial records | CRMS | B | as BK-26 | RegressionBeforeAfterTests.BK_26_BK_27_* | 735ad50 | Pass (test) |
| BK-28 | Replay after restart is idempotent | CRMS | B | unique `IdempotencyKey`; same key returns the first request | BookingMakerCheckerTests.BK_06_BK_28_*; BookingRealDbTests.BK_28_FR_011_* | ace51c9, 18ab112 | Built, needs TEST check: check K (unit test passes) |
| BK-29 | Booking above authority refused; CBS amount difference held | CRMS | B | `FacilityBookingRequest.Raise`, `FacilityBookingGate`, readiness WITHIN_AUTHORITY; `FacilityBookingCheck` FacilityAmountMismatch | BookingMakerCheckerTests.BK_29_*; BookingReadinessTests.BK_29_BI_02_* | ace51c9, ebceeef, 18ab112 | Pass (test) |
| BK-30 | Unauthorised officer denied, checked on the server for all three tracks | CRMS | B | `FacilityBookingGate`, `BookingRoles` (Disbursement Officer; Deployment Officer for NAMP; no administrator bypass) | BookingMakerCheckerTests.BK_30_*; CorporateAndNampBookingOrderTests.BK_30_BI_08_* | ebceeef, 18ab112, 735ad50 | Pass (test) |
| AC-01 | Offers validated before booking | CRMS | B | readiness as a hard gate | BookingReadinessTests.FR_001_AC_01_*, BI_01_AC_01_* | ebceeef, 735ad50 | Pass (test) |
| AC-02 | Borrower, programme and facility identities correct | CRMS | A | `FacilityOrigins`, `CreditFacility` | CreditFacilityBackfillTests.CreatesOneFacilityPerDisbursedLoan_*; BookingLifecycleTests.FR_003_AC_02_* | e8f0ad7, 0dee04d, 735ad50 | Pass (test) |
| AC-03 | EOP and offer values distinct | CRMS | B | as BK-01 | DrawdownTests.BK_01_AC_03_* | f9b0c18, 18ab112 | Pass (test) |
| AC-04 | Limit, drawdown and booked principal distinct | CRMS | B | `CreditFacility` | DrawdownTests.BK_13_AC_04_FR_004_* | ace51c9, 18ab112 | Pass (test) |
| AC-05 | Booking requires authorisation | CRMS | B | `FacilityBookingGate` | BookingMakerCheckerTests.BK_04_AC_05_*, BI_08_* | ebceeef, 18ab112 | Pass (test) |
| AC-06 | Duplicate requests cannot duplicate facilities | CRMS | B | as BI-04 | BookingRealDbTests.BI_04_BK_07_AC_06_* | ace51c9 | Built, needs TEST check: check K |
| AC-07 | Concurrent booking and amendment safe | CRMS | B | as FR-012 | BookingRealDbTests.BK_21_AC_07_FR_012_* | ace51c9 | Built, needs TEST check: check K |
| AC-08 | Core banking confirmation authoritative | CRMS | B | read-back by reference | BookingPendingReconciliationSimTests.BK_11_AC_08_* | ebceeef, 18ab112 | Pass (test, simulator) |
| AC-09 | Timeout and retry idempotent | CRMS | B | as BI-06 | BookingPendingReconciliationSimTests.BI_06_AC_09_* | ebceeef, 18ab112 | Pass (test, simulator) |
| AC-10 | Historical facilities not recreated | CRMS | B | as BI-11 | HistoricalOnboardingTests.BK_16_BI_11_AC_10_* | ebceeef, 735ad50 | Pass (test, simulator) |
| AC-11 | RH-SHF commitments reconciled without mutation | Both | B | as BI-09, BK-26 | DrawdownTests.BK_14_BI_09_BI_10_AC_11_*; RegressionBeforeAfterTests.BK_26_BK_27_* | 18ab112, 735ad50 | Pass (test): CRMS half |
| AC-12 | CPF member ownership preserved | CRMS | E | `ProgrammeFacilityMapping` (member, parent line), `ProgrammeRepaymentAttribution` | ProgrammeAdapterTests.ADP_003_CPF_008_DOD_03_*; CpfRepaymentAndEventTests.CPF_008_CPF_010_* | 254e071f, 4c34847a | Pass (test) |
| AC-13 | NAPEIFP ESP ownership preserved | CRMS | E | `NapeifpFinancingAdapter`, `ProgrammeAsset` (the ESP owns until a lease transfers ownership) | NapeifpAdapterTests.ADP_008_*, ADP_009_* | a94426b9, e3425700 | Pass (test) |
| AC-14 | Booking events versioned and auditable | CRMS | B | as EVT-BK; `FacilityBookingRequestEvent` | FacilityEventTests.EVT_BK_AC_14_* | ebceeef, 735ad50 | Pass (test) |
| AC-15 | Amortisation activation needs booking confirmation | CRMS | B | as BI-14 | ScheduleVersionTests.BR_001_A_loan_core_banking_created_but_never_confirmed_is_held | d9bbfeb | Pass (test) |
| AC-16 | Financial and GL reconciliation tests pass | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `GetFacilityReconciliationHandler`, `GlReconciliationService` | LoanServicingSyncTests; ServicingReconciliationFixesTests; BookingDashboardTests; GlReadbackTests | 4d21518, 4343339, ca99c66, ce4f7ac4, 7979bee3 | Pass (test): core banking, booking and GL reconciliation tests pass; sandbox GL is TEST check O |
| AC-17 | Production data unchanged until authorised | CRMS | A | `FinancialSwitch`; `CreditFacilityBackfill`; `ApprovalMatrixSeeder` (v1 only on an empty table; never writes a version afterwards), `ApprovalMatrixVersion.FindOrDefault` (an action the version in force does not name is routed by its seeded default, shown as a default) | ServicingControlsTests.Every_switch_reads_off_*; CreditFacilityBackfillTests.*; RegressionBeforeAfterTests.AC_17_*; BookingDashboardTests.BD_02_An_environment_approved_before_the_booking_actions_routes_them_by_their_default_and_writes_no_version | bb56e87, e8f0ad7, 19377f5, 7bc888f, d6d2784, 735ad50 | Partial: every behaviour change is behind a two-person switch, off (tests pass). Accepted deviation, awaiting the user's confirmation: the facility record and its startup back-fill run without a switch, and the approval matrix routes the three booking actions by their seeded defaults until a version names them |
| AC-18 | BOA Finance and Credit approve the rules | BOA | — | `BOA` | Sign-off | — | Not started: BOA's sign-off (BD-01 to BD-10) |
| AC-19 | Staging UAT and release evidence accepted | CRMS | E | `Certification` | UAT | — | Not started: LR-020 (Wave E) |

## LR-004 (#8): amortisation and interest calculation

Core banking already holds the calculation engine and produces every booked loan's official schedule.
The CRMS reply recommended no second engine: the CRMS records which approved terms and product version
each schedule came from, approves schedule changes through core banking's reschedule, and sends the
schedule to the portal. The AM golden-master tests therefore run through core banking's calculator on
test products (`LiveIntegration`, never in the default filter) plus the CRMS's recorded expectations.
The issue's methods are numbered AM-001 to AM-007 and its tests AM-001 to AM-030; the methods carry an
`M` here.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| SCOPE-1 | Support approved amortisation methods | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_M01_to_M07_every_method_has_a_golden_master and the AM_0xx tests | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission. On the simulator, which ports core banking's generator; the sandbox run (AmortisationGoldenMasterLiveIntegrationTests) waits for BOA's test products |
| SCOPE-2 | Interest by approved rate, day count, accrual, rounding, dates | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_010_*, AM_011_*, AM_012_*, AM_016_*, Rates_are_held_to_eight_significant_digits_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission. Rate, day count, accrual, rounding and dates are core banking's, pinned on the simulator |
| SCOPE-3 | Principal, interest-only and full grace with explicit accrued interest | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_007_*, AM_008_*, AM_009_*, AM_015_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| SCOPE-4 | Schedule lines: dates, opening, principal, interest, charges, total, closing | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` (`PortalScheduleRowDto`) | ScheduleVersionTests.SCOPE_4_Every_line_carries_opening_and_closing_principal | d9bbfeb | Pass (test): opening and closing principal per line on every version and in the portal schedule (ScheduleVersionsEnabled) |
| SCOPE-5 | Rules from versioned approved product settings | CRMS | B | `ScheduleVersion` (core banking product and terms), `LoanProductVersion` (approved terms, compared with core banking), `CreditFacility.ProductVersionId` | ScheduleVersionTests.AM_018_A_schedule_with_no_product_behind_it_is_held_not_activated; ProductVersionTests.CP_06_Amending_interest_in_core_banking_needs_a_new_approved_version_and_the_old_one_is_kept, CP_07_AC_09_AP_04_A_facility_keeps_its_version_and_a_booking_keeps_the_terms_it_was_offered_on | d9bbfeb, 7f38173 | Pass (test): with ProductVersioningEnabled and ScheduleVersionsEnabled on |
| SCOPE-6 | Original schedule kept; authorised revisions versioned | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_023_*, ScheduleVersionDomainTests.BR_007_* | f911534, d9bbfeb | Pass (test) |
| SCOPE-7 | Decimal, deterministic, no principal drift | CRMS | B | `ScheduleVersions` | ScheduleInvariantTests.INV_1_* to INV_5_*, BR_006_* | d9bbfeb, 2480aa4 | Pass (test) |
| SCOPE-8 | Schedules tied to confirmed facilities and exposed downstream | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.SCOPE_8_BR_001_*, FAC_009_* | d9bbfeb | Pass (test) |
| BR-001 | Final schedule only on a confirmed facility; previews marked Indicative / Not Booked | CRMS | B (A part) | `OfferScheduleWording`, `DownloadOfferScheduleHandler` | ScheduleVersionTests.SCOPE_8_BR_001_*, BR_001_A_loan_core_banking_created_but_never_confirmed_is_held; OfferDocumentDownloadTests.BR_001_*; NampOfferFiguresTests.BR_001_* | 71bf769, d9bbfeb, 91eb66f | Pass (test): only a confirmed booking gets an active schedule; previews say Indicative / Not booked with IndicativePreviewMarking on |
| BR-002 | Legal borrower from the facility record | CRMS | A | `CreditFacility` (borrower), `PortalFacilityDto` | ScheduleVersionTests.BR_002_The_borrower_on_a_version_is_the_facility_records | 6abd33d, d9bbfeb | Pass (test): booked schedules take the borrower from the facility record; an offer document is issued before any facility exists and is marked indicative |
| BR-003 | Principal from authorised terms, never EOP, supply or farmer counts | CRMS | A | `CreditFacility` (`ApprovedAmount` kept apart from `BookedPrincipal`, `DrawnPrincipal`), `BookRhshfDisbursementHandler` | ScheduleVersionTests.BR_003_*, AM_025_* | 6abd33d, d9bbfeb | Pass (test): the schedule's principal basis is core banking's booked principal, never the EOP; with RhshfOfferBelowEop on, an offer below the EOP is booked on the offer (DrawdownTests.BK_01_AC_03_*, BookingLifecycleTests.INV_01_CP_12_BR_003_*; f9b0c18, 18ab112) |
| BR-004 | Facility references an immutable product calculation version | CRMS | B | `CreditFacility.ProductVersionId`, `ProductVersionNumber`; `LoanProductVersion` (never edited once approved) | ProductVersionTests.CP_07_AC_09_AP_04_A_facility_keeps_its_version_and_a_booking_keeps_the_terms_it_was_offered_on; ScheduleVersionTests.AM_018_* | d9bbfeb, 7f38173, b205026 | Pass (test): with ProductVersioningEnabled on |
| BR-005 | Same inputs give the same result (no locale, timezone or float) | CRMS | B | `ScheduleVersions` | ScheduleInvariantTests.BR_005_* | 2480aa4 | Pass (test) |
| BR-006 | Decimal money with explicit precision and rounding | CRMS | A | `LoanServicingConfiguration`, `CreditFacilityConfiguration` (decimal with HasPrecision) | ScheduleDatabaseModelTests.BR_006_Every_servicing_money_column_has_explicit_precision; ScheduleInvariantTests.BR_006_* | 2480aa4 | Pass (test) |
| BR-007 | Activated schedule never overwritten; new version per change | CRMS | B | `ScheduleVersions` | ScheduleVersionDomainTests.BR_007_*; ScheduleVersionTests.AM_023_* | d9bbfeb | Pass (test) |
| BR-008 | No silent interest capitalisation | BOA | — | `BOA` | AmortisationGoldenMasterTests.AM_008_*, AM_009_* | 0da824a, 5c4fb82 | Partial: core banking's generator has no capitalising grace and the tests pin it; BOA rule 1 (grace interest) is open |
| BR-009 | Grace is not delinquency | CRMS | D | `PortfolioSnapshotService` (grace from `PortfolioGraceDays`: due, never overdue, no DPD, bucket 0) | PortfolioArrearsTests.PORT_008_and_DOD_03_a_facility_inside_its_grace_is_due_but_not_overdue | 26d54f23 | Pass (test): portfolio reporting; core banking's own arrears figure follows its product grace setting |
| BR-010 | Generating a schedule approves, books, posts nothing | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.BR_010_Recording_a_schedule_writes_nothing_to_core_banking | d9bbfeb | Pass (test) |
| AM-M01 | Method: equal principal | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_003_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-M02 | Method: equal instalment (annuity) | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_002_*, AM_002K_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-M03 | Method: flat / add-on interest | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_004_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-M04 | Method: bullet principal | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_005_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-M05 | Method: balloon | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_006_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-M06 | Method: interest-only period | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_007_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-M07 | Method: custom agricultural (harvest dates) by configuration | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_015_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission. RepaymentsStartingFromDate and grace by configuration; on a booked loan a DueDateChange amendment |
| INV-1 | Sum of principal repayments = authorised principal | CRMS | B | `ScheduleVersions` | ScheduleInvariantTests.INV_1_* | 2480aa4 | Pass (test) |
| INV-2 | Final scheduled principal balance = 0 (bullet/balloon: residual accounted) | CRMS | B | `ScheduleVersions` | ScheduleInvariantTests.INV_2_* | 2480aa4 | Pass (test) |
| INV-3 | Opening − principal due = closing, per instalment | CRMS | B | `ScheduleVersions` | ScheduleInvariantTests.INV_3_* | 2480aa4 | Pass (test) |
| INV-4 | Total due = principal + interest + approved charges | CRMS | B | `ScheduleVersions` | ScheduleInvariantTests.INV_4_* | 2480aa4 | Pass (test) |
| INV-5 | No negative amortisation unless the product allows it | CRMS | B | `ScheduleVersions` | ScheduleInvariantTests.INV_5_* | 2480aa4 | Pass (test) |
| DB-REQ | Unique schedule version per facility, one active schedule, FKs, concurrency token, no CBS balance stored as authority | CRMS | B | `ScheduleVersions` | ScheduleDatabaseModelTests.DB_REQ_* | d9bbfeb, 2480aa4, 36b99388 | Built, needs TEST check: J in docs/loan-repayment/test-environment-checks.md (model test passes; migration LoanRepaymentWaveB1 written, not yet applied) |
| API-REQ | Preview, active, versions, detail, recalculation request/approve; previews never activate | CRMS | B | `ScheduleVersions` | OpenApiDocumentTests; ScheduleVersionTests.API_REQ_A_preview_is_marked_indicative_and_stores_nothing | 83d8307 | Pass (test) |
| LIFE | Lifecycle Preview to Superseded; activation needs facility, approved policy, invariants, authority | CRMS | B | `ScheduleVersions` | ScheduleVersionDomainTests.LIFE_*; ScheduleVersionTests.AM_018_*, BR_001_* | d9bbfeb | Pass (test) |
| GOV | Maker-checker on schedule activation, amendment and policy change; no admin bypass | CRMS | B | `ApprovalEngine`, `ScheduleVersions` | ScheduleVersionTests.GOV_*; ScheduleVersionDomainTests.GOV_* | d9bbfeb, d0c9723 | Pass (test): ScheduleAmendmentApproval seam, maker-checker by user id, no administrator bypass |
| EVT-SCH | RepaymentScheduleGenerated/Activated/Superseded events through the outbox | CRMS | B | `Lr006Rest` | ScheduleVersionTests.EVT_SCH_Activations_and_supersessions_are_told_to_the_portal_once | d9bbfeb | Pass (test) |
| PERF | p95 targets; no unbounded calculation job on the shared queue | CRMS | B | `ScheduleVersions` | Review | d9bbfeb | Partial: targets in docs/loan-repayment/lr-004-schedules.md section 9; no new job; not measured until TEST |
| FIX-05 | Quarterly fallback estimate shows about a third of the interest | CRMS | A | `MockFineractDirectService` estimate (switch PerPeriodEstimateRate, off) | EstimateScheduleTests.Quarterly_FlatInterest_ChargesAFullYearOfInterest, Quarterly_DecliningBalance_FirstQuarterIsThreeMonthsInterest, Quarterly_WithTheSwitchOff_KeepsTheOldFigures | 7ecb74c, bb56e87 | Pass (test) |
| FIX-06 | Corporate schedule download always uses the CRMS estimate but can be labelled as core banking | CRMS | A | `DownloadOfferScheduleHandler` (switch CoreBankingScheduleDownload, off) | OfferDocumentDownloadTests.Schedule_* (5 tests) | 71bf769, bb56e87 | Pass (test) |
| FIX-07 | Corporate KFS download recalculates fees and rate, can differ from the saved KFS | CRMS | A | `DownloadOfferKfsHandler` (switch StoredKfsDownload, off) | OfferDocumentDownloadTests.Kfs_* (3 tests) | 71bf769, bb56e87 | Pass (test) |
| FIX-08 | NAMP: first instalment sent vs average shown; 9% assumed when no rate | CRMS | A | `NampOfferFigures` (switches NampPortalInstalmentAsLetter, NampRequireInterestRate, off) | NampOfferFiguresTests (6 tests) | f517457, bb56e87 | Pass (test) |
| FIX-09 | Offer letters say "equal instalments" whatever the method; RH-SHF says daily accrual | CRMS | A | `RepaymentMethodWording`, `OfferScheduleWording`, `RhshfOfferDocumentPdfGenerator` (switch ProductMethodWording, off) | OfferWordingTests (6 tests); RhshfOfferDocumentPdfTests.InterestWording_* | 71bf769, cab69e5 | Pass (test) |
| AM-001 | Zero-interest equal instalment | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_001_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-002 | Fixed-rate annuity (shown on test system) | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_002_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-003 | Equal principal, declining instalments | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_003_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-004 | Flat-rate interest on original principal | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_004_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-005 | Bullet principal at maturity | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_005_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-006 | Balloon residual | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_006_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-007 | Interest-only grace keeps principal unchanged | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_007_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-008 | Full-payment grace, approved deferral | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_008_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-009 | Capitalised-interest grace only if authorised | BOA | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_009_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission. No capitalisation exists in core banking's generator; BOA rule 1 open |
| AM-010 | Actual/365 | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_010_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-011 | Actual/360 | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_011_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-012 | Leap year | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_012_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission. Core banking counts 365 in leap years (26.05 above Actual/Actual on the case); BOA rule 3 open |
| AM-013 | Month-end repayment rule | BOA | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_013_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission. Core banking's month-end dates pinned (drift to the 28th in common years); BOA rule 5 open |
| AM-014 | Weekend/holiday due date | BOA | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_014_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission. Next working day and holiday moves; BOA to load the calendar (rule 5) |
| AM-015 | Irregular harvest dates | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_015_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-016 | Final instalment rounding, no residual (shown on test system) | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_016_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-017 | Negative rate rejected | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_017_*; ScheduleVersionDomainTests.AM_017_* | 0da824a, 5c4fb82, d9bbfeb | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| AM-018 | Missing policy version blocks activation | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_018_* | d9bbfeb | Pass (test) |
| AM-019 | Expired offer without facility: no schedule (passes today) | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_019_* | d9bbfeb | Pass (test) |
| AM-020 | Wrong borrower/facility refused | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found | 9ca871b | Pass (test) |
| AM-021 | Concurrent activation: one active schedule | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_021_DOD_09_*; ScheduleDatabaseModelTests.DB_REQ_* | d9bbfeb | Built, needs TEST check: J (unique ActiveFacilityKey; the sequential case passes) |
| AM-022 | Duplicate generate is idempotent (preview stores nothing today) | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_022_* | d9bbfeb | Pass (test) |
| AM-023 | Approved rate amendment: new version, old kept | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_023_*; ScheduleAmendmentSendOnceTests.AM_023_* (sent to core banking once: a lost claim sends nothing, a send in flight cannot be retried, a lost record is reconciled, never resent) | d9bbfeb | Pass (test) |
| AM-024 | Unapproved amendment leaves the active schedule | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_024_*, A_refusal_from_core_banking_changes_nothing | d9bbfeb | Pass (test) |
| AM-025 | Partial disbursement accrual basis | BOA | B | `ScheduleVersions` | ScheduleVersionTests.AM_025_* | d9bbfeb | Pass (test): core banking schedules the drawn principal; BOA decision 3 (LR-002) open |
| AM-026 | Prepayment recalculation per policy | BOA | B | `ScheduleVersions` | ScheduleVersionTests.AM_026_* | d9bbfeb | Pass (test): core banking applies a prepayment to the oldest instalments and the schedule does not change; BOA rule 4 open |
| AM-027 | Existing repayment postings unchanged | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_027_* | d9bbfeb | Pass (test) |
| AM-028 | Cross-programme isolation | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_028_* | d9bbfeb | Pass (test) |
| AM-029 | Core banking unavailable: no assumed posting | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection` | LoanServicingSyncTests.When_core_banking_cannot_be_read_the_projection_is_unavailable_and_never_zero | 4d21518 | Pass (test) |
| AM-030 | Audit replay reproduces any schedule from its approved terms | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_030_* | d9bbfeb | Pass (test) |
| DOD-01 | Existing architecture assessed | CRMS | B | `Assessment` | Review | — | Done (CRMSQA reply) |
| DOD-02 | Methods documented | CRMS | B | `Assessment` | Review | 3da15ce | Done (document): docs/loan-repayment/lr-004-schedules.md sections 3 to 5 |
| DOD-03 | Calculations independently verified | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests; AmortisationGoldenMasterLiveIntegrationTests | 0da824a, 5c4fb82 | Partial: verified on the simulator against independent references; the sandbox run waits for BOA's test products (doc section 6) |
| DOD-04 | Product rules versioned and approved | CRMS | B | `LoanProductVersion` (two-person approval, core banking terms snapshot) | ProductVersionTests.CP_03_SEC_05_The_maker_cannot_approve_their_own_version_even_as_system_administrator, CP_04_AC_02_An_approved_version_is_active_and_in_force_from_its_date, CP_06_* | 7f38173 | Pass (test) |
| DOD-05 | Grace behaviour correct | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_007_*, AM_008_*, AM_009_*, AM_015_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| DOD-06 | Rounding reconciles | CRMS | B | `ScheduleVersions` | AmortisationGoldenMasterTests.AM_016_* | 0da824a, 5c4fb82 | Built, needs TEST check: passes only against the in-memory CoreBankingSimulator; the sandbox golden-master (AmortisationGoldenMasterLiveIntegrationTests) must be run, with the user's permission |
| DOD-07 | Historical schedules immutable | CRMS | B | `ScheduleVersions` | ScheduleVersionDomainTests.BR_007_* | d9bbfeb | Pass (test) |
| DOD-08 | Maker-checker enforced | CRMS | B | `ApprovalEngine` | ScheduleVersionTests.GOV_* | d9bbfeb | Pass (test) |
| DOD-09 | Duplicate activation prevented | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_021_DOD_09_* | d9bbfeb | Built, needs TEST check: J |
| DOD-10 | Core banking authority preserved | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.BR_010_* | d9bbfeb | Pass (test): the CRMS never computes a booked schedule and writes to core banking only an approved reschedule |
| DOD-11 | Cross-programme boundaries kept | CRMS | B | `ScheduleVersions` | ScheduleVersionTests.AM_028_* | d9bbfeb | Pass (test) |
| DOD-12 | Mandatory tests pass | CRMS | B | `Certification` | All LR-004 suites | 3da15ce | Partial: every default-filter LR-004 test passes; RealDb (check J) and the sandbox run wait |
| DOD-13 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| DOD-14 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-005 (#9): loan subledger, allocation and balance projection

With core banking as the official record (CRMS reply on #9), "subledger" here means the CRMS mirror of
core banking's transactions plus the projection built from them; the CRMS never keeps a second balance.
Section 11 of the issue lists 20 tests without IDs; they are numbered SL-T01 to SL-T20 in issue order.
The PM's seven extra tests (comment of 18 Nov) are SL-X1 to SL-X7.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| SL-R01 | Only confirmed disbursements establish drawn principal | CRMS | A | `CreditFacility.DrawnPrincipal`, `LoanServicingSync`, `LoanBalanceProjection` | CreditFacilityTests.CreatedNotDisbursed_IsBookedOnlyOnceCoreBankingApproved, Unconfirmed_GoesToPendingReconciliation_ThenResumesToActive; LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change | 6abd33d, 4d21518 | Pass (test) |
| SL-R02 | Interest follows LR-004 rules and posting treatment | CRMS | A | `LoanFinancialEvent` (accrual rows), `BalanceProjectionBuilder` (accrued not yet due, interest due and unpaid) | Lr005SubledgerTests.SL_T04_*, SL_T05_* | 44587c2, 7068554 | Pass (test) |
| SL-R03 | Only confirmed receipts reduce obligations | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection`, `ServicingDebitFailure` | LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance | 4d21518 | Pass (test) |
| SL-R04 | Allocation follows a versioned approved waterfall (core banking's product order) | CRMS | A | `LoanFinancialEvent` (core banking's split); `LoanProductVersion.CbsTermsJson` (core banking's repayment strategy, compared with core banking) | CoreBankingReadBackMappingTests.Loan_transactions_map_with_their_split_dates_channel_details_and_reversal_flag; ProductVersionTests.CP_06_Amending_interest_in_core_banking_needs_a_new_approved_version_and_the_old_one_is_kept | 44587c2, 7f38173 | Partial: the split is mirrored as core banking applied it, and each approved product version records core banking's repayment strategy, a change to which needs a new version (tests pass for the rate; none changes the order itself); BOA has set no CRMS allocation policy |
| SL-R05 | Partial payment allocates only the confirmed amount | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` (received = applied + unapplied) | PortalServicingReadTests.Repayment_history_lists_posted_repayments_and_keeps_reversed_ones_marked | 9ca871b | Pass (test) |
| SL-R06 | Overpayment follows the approved policy | BOA | C | `ExcessValueService`, `MixedRepaymentCoordinator` (Overpaid until refunded), FT-009 | FinalSettlementTests.MX_OVERPAID_*, ReservationTests.MIX_R008_excess_follows_the_approved_policy_recorded_with_its_version, ReservationTests.MIX_023_* | 6aaa55e5, fb1ab654 | Pass (test): the agreed default (held as a refundable credit, refunded only through all four stages, its policy version recorded); BOA to confirm the policy; check MX repeats it on TEST |
| SL-R07 | Reversal appends a compensating event; nothing deleted | CRMS | A | `LoanFinancialEvent`, `LoanEventLedger` | LoanServicingSyncTests.A_reversal_appends_a_compensating_row_and_never_edits_the_original | 4d21518 | Pass (test) |
| SL-R08 | One external transaction posts or allocates once | CRMS | A | unique index (FacilityId, CbsTransactionId, Revision) on `LoanFinancialEvents` | LoanServicingSyncTests.Reading_twice_records_each_transaction_once (sequential) | 4d21518, 64f639d | Built, needs TEST check: check C in docs/loan-repayment/test-environment-checks.md (sequential repeat passes; two reads at once need MySQL) |
| SL-R09 | Core banking differences become exceptions, never adjustments | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException` | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch | 4d21518 | Pass (test) |
| SL-R10 | Projected, confirmed, due, overdue and disputed kept distinct | CRMS | A | `LoanBalanceProjection`, `PortalBalanceTotals` (not yet due, open differences) | Lr005SubledgerTests.SL_R10_Projected_due_overdue_and_confirmed_are_kept_apart | 4d21518, 7068554 | Partial: projected (not yet due), confirmed, due and overdue are separate (test passes); a disputed figure has no amount: open differences are counted, not valued, and since LR-014 a disputed figure is an exception in the one register with its money at stake (FinancialExposure), but the projection does not total it |
| SL-INV | Outstanding principal = confirmed drawn − net principal repaid + authorised adjustments | CRMS | A | `ServicingReconciliationRules` (OutstandingPrincipalMismatch) | Lr005SubledgerTests.SL_INV_A_mirror_whose_principal_does_not_add_up_to_core_bankings_is_held_as_a_mismatch | 4d21518, 7068554 | Pass (test) |
| SL-EV | Event categories (booked, disbursed, accrued, posted, charged, confirmed, allocated, reversed, adjusted, restructured, settled), each marked indicative/operational/confirmed/posted | CRMS | A | `LoanEventTimeline` (category and marking), `LoanFinancialEventType` | Lr006OperationsTests.SL_EV_Every_event_is_classified_and_marked_and_a_repayment_and_its_allocation_are_one | 44587c2, 46811f44 | Partial: booked, disbursed, accrued, charged, confirmed (allocation inside it), reversed, adjusted and settled, each marked operational, confirmed or posted (test passes); reschedules are now recorded as schedule versions (LR-004) but the timeline does not list them as restructured events; indicative is only the CRMS estimate, which is not a loan event; the timeline is not yet shown on a screen |
| SL-BAL | Balances: limit, undrawn, drawn, outstanding, accrued unposted, posted unpaid, charges, total, due, overdue, unapplied, repaid, reversed | CRMS | A | `LoanBalanceProjection` (accrued not yet due, interest due and unpaid, reversed), `PortalBalanceTotals` (switch ServicingPortalBalanceTotals, off) | Lr005SubledgerTests.SL_BAL_* | 4d21518, 9ca871b, 7068554 | Pass (test) |
| SL-ALLOC | Allocation policy per product version with priority, partial, over and prepayment, reversal treatment | BOA | A | `LoanFinancialEvent` (core banking's split); `LoanProductVersion` (`RepaymentPolicy`, core banking's strategy in `CbsTermsJson`) | CoreBankingReadBackMappingTests | 44587c2, 7f38173 | Partial: core banking's order is mirrored and versioned with each product version (LR-002); the priority, over- and prepayment and reversal treatment per version wait for BOA's allocation policy |
| SL-IDEM | Unique source references, durable keys, per-facility protection, out-of-order, restart recovery | CRMS | A | unique indexes on events, projections, debit failures, runs; `CreditFacility.Version`; `DebitHistoryReadThrough` watermark | LoanServicingSyncTests.Reading_twice_records_each_transaction_once; CreditFacilityRecordingTests.TwoWritersOnOneVersion_TheSecondIsRefused; ServicingReconciliationFixesTests.A_history_read_that_fails_does_not_move_the_watermark, A_refresh_that_does_not_reconcile_leaves_the_debit_history_day_where_it_was | 4d21518, 0dee04d, 4343339, ff11c4c | Built, needs TEST check: check C in docs/loan-repayment/test-environment-checks.md |
| SL-REV | Reversal references original, needs authority, reconciles with core banking | CRMS | D | `Corrections` | ReversalTests.REV_R004_*, REV_003_*, REV_027_* | a1e2e6b6 | Built, needs TEST check: passes against the simulator (LR-014 check REV) |
| SL-DB | Mirror and projection tables (event, allocation, projection, reversal, reconciliation run) | CRMS | A | `LoanFinancialEvents`, `LoanBalanceProjections`, `ServicingReconciliationRuns`, `ServicingReconciliationExceptions`, `ServicingExceptionResolutionSteps` (migrations WaveA1 to A3) | LoanServicingSyncTests (in-memory database) | 64f639d, 89e7f8d, 0d8ae36 | Built, needs TEST check: check A in docs/loan-repayment/test-environment-checks.md (migrations not yet applied to any database) |
| SL-API | Read events, projection, allocation; rebuild projection; run reconciliation; exceptions | CRMS | A | `RhshfServicingController`, `GetPortal*Handler`, `ServicingReconciliationLauncher`, exception resolution, `ProjectionReplay`, `Request/Confirm/RejectProjectionRebuildHandler`, Admin > Servicing Reconciliation (Rebuild a balance) | ProjectionRebuildTests.*; PortalServicingReadTests; ServicingReconciliationFixesTests | 9ca871b, 4343339, fe4f6ee, f54c2725 | Pass (test). The Rebuild a balance card needs a browser check on TEST |
| SL-SEC | Separate permissions for view, adjust, reverse, reconcile, resolve, audit; no self-approval | CRMS | B | `ApprovalRoles` (IC/FC per stage), `PostingPermissions` (View, Submit, Resolve, ViewAudit), `ServicingExceptionRoles`, `ProjectionRebuildRequest` | ApprovalEngineTests.ROLE_ICM_ICC_FCM_FCC_each_stage_needs_its_own_role, SOD_001_maker_cannot_approve_own_submission; PostingControlsTests.PERM_POST_*; ProjectionRebuildTests.SL_API_and_INT_020_* | 21c60b24, ce4f7ac4, f54c2725 | Partial: adjust, reverse, reconcile and resolve each need their own role and a second person (tests pass); the audit read uses the same role set as view, so there is no separate audit permission |
| SL-ROUTE-A | Route A: grain repayment credited to an identified facility | Both | C | `GrainOffset` | GrainOffsetTests.GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles, GrainOffsetTests.GMP_010_an_offset_naming_no_loan_or_the_wrong_facility_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: a grain offset is credited to the facility it names, as one repayment, against the simulator; check GMP step 5 |
| SL-ROUTE-B | Route B: ordinary GMP settlement, no loan effect | Portal | — | `Portal` | Portal suite | — | Not started |
| SL-ROUTE-C | Route C: settlement sweep, assessment only, off | BOA | — | `BOA` | Sign-off | — | Not started |
| SL-Q2 | #75/#78 payments never become PrincipalDisbursed | Both | A | `LoanServicingSync`, `LoanBalanceProjection` | LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change | 4d21518 | Partial: CRMS half passes (drawn principal comes only from core banking's disbursement; no CRMS path takes #75/#78 payments); portal half not evidenced |
| SL-SCN-A | Scenario A: fully disbursed; supplier payments add no principal | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection` | LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change | 4d21518 | Pass (test) |
| SL-SCN-B | Scenario B: progressive drawdown; undrawn stays undrawn | CRMS | B | `CreditFacility` (limit, booked, drawn apart), `FacilityDrawdown`, `FacilityDrawdownExecution` (FacilityPartialDrawdowns, off) | DrawdownTests.BK_13_AC_04_FR_004_*, BK_15_BI_02_*, BD_04_With_partial_drawdowns_off_no_drawdown_is_asked_and_progressive_booking_is_refused | ace51c9, ebceeef, 18ab112 | Pass (test): sandbox run is TEST check Q |
| SL-SCN-C | Scenario C: existing manual #78 booking matched, never duplicated | Both | B | FACILITY_BOOKED match keys (facility reference = case reference and cycle, core banking loan id); `FacilityBookingCheck` holds a mismatch | Lr006ContractTests.INT_001_A_valid_booking_links_the_FACs_facility_with_every_identifier, INT_003_*, INT_007_A_duplicate_booking_event_is_applied_once | dbc98be, f2a96c97 | Partial: CRMS half passes (every match key sent once, a mismatch held, never overwritten); the #78 match itself is the portal's, portal half not evidenced |
| SL-SCN-D | Scenario D: reversed supplier payment changes use-of-proceeds only | Portal | — | `Portal` | Portal suite | — | Not started |
| SL-M78 | #78-to-CRMS field mapping (case reference + cycle as match key) | Both | A | facility reference `{reference}-C{cycle}`; `FacilityBookedCallbackHandler` | BookRhshfDisbursementHandlerTests.Book_Disbursed_ChecksExposureFirst_ThenRecordsTheFacilityAfterTheCase; FacilityPortalEventTests.FacilityBookedPayload_CarriesTheFacility_WithTheAccountMasked | 0dee04d, dbc98be | Done (CRMSQA reply): #9 field table; the match key is tested |
| SL-Q3 | Detailed read-only FAC statement fields, own facilities only | Both | A | `RhshfServicingController`, `GetPortal*Handler` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal | 9ca871b | Partial: CRMS half passes (read-only reads of the FAC's own facilities); portal half not evidenced |
| FIX-10 | Farmer 360 computes overdue itself; take core banking's arrears figure | CRMS | A | `PartyExposureRules` (switch ExposureOverdueFromCoreBanking, off) | PartyExposureRulesTests.Core_banking_balance_takes_its_arrears_figures_not_the_schedule_sum, Core_banking_answer_without_a_summary_falls_back_to_the_schedule_and_says_so | ea3a8a5, bb56e87 | Pass (test) |
| FIX-11 | RH-SHF stores the officer's booking time, not core banking's disbursement date | CRMS | A | `BookRhshfDisbursementHandler`, `RhshfDisbursement` (switch RhshfCoreBankingDisbursementDate, off); `FacilityBookingRecorder` | BookRhshfDisbursementHandlerTests.Book_StoresCoreBankingsDisbursementDate_NotTheOfficersClock, History_ShowsCoreBankingsDate_OnlyWhenSwitchedOn; ServicingReconciliationFixesTests.A_date_the_booking_path_read_back_is_the_facilitys_disbursement_date | 5e7a677, 4343339 | Pass (test) |
| SL-T01 | Booked but undisbursed: drawn stays zero (passes today) | CRMS | A | `CreditFacility` | CreditFacilityTests.Create_StartsRequested_MasksTheAccount_KeepsMeasuresApart, CreatedNotDisbursed_IsBookedOnlyOnceCoreBankingApproved | 6abd33d | Pass (test) |
| SL-T02 | Confirmed disbursement increases drawn once (passes today) | CRMS | A | `CreditFacility` | CreditFacilityTests.Disbursed_MakesItActive_RecordsLoanAndDates_RaisesBookedOnce, RepeatedDisbursedAttempt_AddsHistoryOnly_NoSecondBookedEvent | 6abd33d | Pass (test) |
| SL-T03 | Duplicate disbursement callback: no duplicate principal (passes today) | CRMS | A | `CreditFacility`, `FineractDirectService` (externalId) | CreditFacilityTests.RepeatedDisbursedAttempt_AddsHistoryOnly_NoSecondBookedEvent; FineractBookingResumeTests.Retry_AlreadyActiveLoan_ReportsDisbursed_WithoutTouchingIt | 6abd33d, 6a9edac | Pass (test) |
| SL-T04 | Interest accrual projected correctly | CRMS | A | `LoanServicingSync`, `BalanceProjectionBuilder.AccruedUnposted`; simulator accruals | Lr005SubledgerTests.SL_T04_Interest_accrual_is_taken_from_core_bankings_accruals_beyond_what_has_fallen_due, SL_T04_A_loan_core_banking_posts_no_accruals_for_has_no_accrued_figure_not_zero | 7068554 | Pass (test) |
| SL-T05 | Interest posting state correct | CRMS | A | `LoanFinancialEvent`, `LoanBalanceProjection.PostedUnpaidInterest` | Lr005SubledgerTests.SL_T05_Interest_posting_state_due_unpaid_paid_and_restored_on_reversal | 7068554 | Pass (test) |
| SL-T06 | Partial repayment allocation and residual | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection` | LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change (₦1.5m against a larger loan); PortalServicingReadTests.Repayment_history_lists_posted_repayments_and_keeps_reversed_ones_marked | 4d21518, 9ca871b | Pass (test) |
| SL-T07 | Overpayment: approved treatment (core banking: overpaid) | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection`, `ServicingReconciliationRules` (LoanOverpaid) | LoanServicingSyncTests.An_overpaid_loan_is_held; CoreBankingSimulatorTests.Overpayment_is_accepted_and_the_loan_becomes_overpaid | 4d21518, bb6722d, fa11bbf | Pass (test) |
| SL-T08 | Duplicate repayment: one allocation | CRMS | A | unique index (FacilityId, CbsTransactionId, Revision) | LoanServicingSyncTests.Reading_twice_records_each_transaction_once (sequential) | 4d21518, 64f639d | Built, needs TEST check: check C in docs/loan-repayment/test-environment-checks.md |
| SL-T09 | Concurrent repayments: no over-allocation | CRMS | C | `FacilityReservationLedger` (concurrency token, CK_FacilityReservationLedgers_WithinCap) | ReservationTests.MIX_013_*; ReservationRealDbTests.* (skipped without CRMS_REALDB_TESTS=1) | 6aaa55e5, fb1ab654 | Built, needs TEST check: check MX (in-memory tests pass; the race needs MySQL) |
| SL-T10 | Out-of-order events: safe hold or replay | CRMS | A | `LoanServicingSync` (replays read as adjustments); outbox waits for FACILITY_BOOKED | LoanServicingSyncTests.A_replay_that_moves_a_later_repayments_split_is_recorded_as_an_adjustment, A_servicing_update_waits_while_the_cases_FACILITY_BOOKED_has_not_gone | 4d21518, 4343339 | Pass (test) |
| SL-T11 | Wrong borrower or facility rejected | CRMS | C | `RepaymentReservationService`, `PostingReadiness` | MixedRepaymentTests.MIX_018_*, PostingOrchestratorTests.CBS_004_and_CBS_R004_a_posting_naming_another_borrower_is_blocked, MixedRepaymentTests.MIX_017_*, PostingOrchestratorTests.CBS_003_and_CBS_R003_a_posting_for_the_wrong_facility_is_blocked, GrainOffsetTests.GMP_010_an_offset_naming_no_loan_or_the_wrong_facility_is_refused, CashPortalAndMixedSourceTests.MIX_cash_source_must_be_matched_to_this_loan_carry_its_bank_reference_and_be_reserved_whole, CollectionRouteTests.CS_XPROG_and_DOD_11_an_account_collecting_for_one_programme_never_pays_another_programmes_loan | fb1ab654, ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9, 2fabbe45 | Pass: the reservation, the posting, the grain intake and the cash route each refuse a wrong borrower or facility |
| SL-T12 | Wrong currency rejected | CRMS | C | `RepaymentReservationService`, `PostingReadiness` | MixedRepaymentTests.MIX_019_*, PostingOrchestratorTests.CBS_016_and_CBS_R005_a_posting_in_the_wrong_currency_is_blocked, CollectionRouteTests.CS_VERIFY_only_an_approved_accounts_statement_is_read_credits_in_another_currency_wait_and_debits_are_not_repayments | fb1ab654, ce4f7ac4, 2fabbe45 | Pass: the reservation (which the grain intake and the cash route both reserve through) and the posting refuse a wrong currency; a cash credit in another currency waits |
| SL-T13 | Reversal: compensating entries, original kept | CRMS | A | `LoanFinancialEvent`, `LoanEventLedger` | LoanServicingSyncTests.A_reversal_appends_a_compensating_row_and_never_edits_the_original (simulator) | 4d21518 | Pass (test) |
| SL-T14 | Duplicate reversal: no double reversal | CRMS | D | `Corrections` | ReversalTests.REV_006_*, ReversalRealDbTests.REV_006_* | a1e2e6b6, 55ec66ac | Built, needs TEST check: in-memory passes; the real-MySQL run is LR-014 check REV step 1 |
| SL-T15 | Core banking mismatch: reconciliation hold | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException` | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch, A_repayment_is_held_back_from_the_portal_while_the_loan_does_not_reconcile | 4d21518 | Pass (test) |
| SL-T16 | Projection rebuild gives the same balance from the same events | CRMS | A | `ProjectionReplay.Rebuild`, `RequestProjectionRebuildHandler` | ProjectionRebuildTests.SL_T16_and_AC_08_Rebuilding_from_the_same_events_gives_the_same_balance_and_changes_nothing | 4d21518, f54c2725 | Pass (test) |
| SL-T17 | Maker self-approval rejected | CRMS | B | `ApprovalRequest` (maker-checker by user id) | ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission, MC_002_IC_maker_self_approval_is_denied, MC_006_FC_maker_self_approval_is_denied | 21c60b24 | Pass (test) |
| SL-T18 | Cross-programme access denied | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal | 9ca871b | Pass (test) |
| SL-T19 | Historical replay reconstructs the audit | CRMS | A | `ProjectionReplay.Replay` (as known at a past moment) | ProjectionRebuildTests.SL_T19_and_INT_025_Historical_replay_reconstructs_what_the_CRMS_knew_at_each_read | 4d21518, f54c2725 | Pass (test) |
| SL-T20 | Settlement: zero obligations and reconciled closure | CRMS | C | `MixedRepaymentCoordinator` (`IFacilitySettlementGate`), `LoanServicingSync` | FinalSettlementTests.MIX_026_and_MX_SETTLE_*, FinalSettlementTests.MX_SETTLE_* | fb1ab654 | Pass (test) |
| SL-X1 | ₦15,000 receipt: principal untouched, ₦10,000 interest still due | CRMS | A | `LoanFinancialEvent` (core banking's split); simulator charges in the RH-SHF order | Lr005SubledgerTests.SL_X1_A_15000_receipt_pays_the_5000_charge_and_10000_interest_and_leaves_principal_untouched | 44587c2, 7068554 | Pass (test) |
| SL-X2 | Reversing ₦100,000 restores charges, interest, principal; original kept | CRMS | A | `LoanFinancialEvent`, `LoanEventLedger` | Lr005SubledgerTests.SL_X2_Reversing_100000_restores_charges_interest_and_principal_and_keeps_the_original | 4d21518, 7068554 | Pass (test) |
| SL-X3 | Duplicate receipt notification: no duplicate allocation | CRMS | A | unique index (FacilityId, CbsTransactionId, Revision) | LoanServicingSyncTests.Reading_twice_records_each_transaction_once (sequential) | 4d21518, 64f639d | Built, needs TEST check: check C in docs/loan-repayment/test-environment-checks.md |
| SL-X4 | Concurrent allocation stays within the amount available | CRMS | C | `FacilityReservationLedger` (concurrency token, CK_FacilityReservationLedgers_WithinCap) | ReservationTests.MIX_013_*; ReservationRealDbTests.* (skipped without CRMS_REALDB_TESTS=1) | 6aaa55e5, fb1ab654 | Built, needs TEST check: check MX (in-memory tests pass; the race needs MySQL) |
| SL-X5 | CRMS/core banking discrepancy visible, never a clean balance | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `LoanBalanceProjection.ReconciliationStatus` | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch, Without_the_reconciliation_switch_a_read_records_no_exception_but_still_shows_the_mismatch | 4d21518 | Pass (test) |
| SL-X6 | Supplier payments from drawn principal add no principal (holds today) | Both | A | `LoanServicingSync`, `LoanBalanceProjection` | LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change | 4d21518 | Partial: CRMS half passes (drawn principal is core banking's disbursement only); portal half not evidenced |
| SL-X7 | Same GMP quantity not both settled and applied to the loan | Both | C | `GrainOffset` | GrainOffsetTests.GMP_005_and_GMP_016_and_EX_001_and_EX_003_and_DOD_04_tonnes_sold_for_cash_can_never_also_offset_a_loan | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass: tonnes claimed for a cash sale can never also offset the loan (in memory; the race is check GMP step 8) |
| AC-01 | Existing architecture assessed | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #9 items 1 and 2 |
| AC-02 | Financial authority boundaries documented | CRMS | A | `Assessment` | Review | — | Done (CRMSQA reply): #9 item 1; #5 item 1 |
| AC-03 | Confirmed events idempotent | CRMS | A | unique indexes on events and portal events | LoanServicingSyncTests.Reading_twice_records_each_transaction_once, A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source | 4d21518 | Built, needs TEST check: checks C and D in docs/loan-repayment/test-environment-checks.md |
| AC-04 | Allocation policies versioned | BOA | A | `Assessment`; `LoanProductVersion` | Review; ProductVersionTests.CP_06_* | 7f38173 | Partial: core banking's repayment strategy is part of each approved product version (LR-002); BOA has not set a CRMS allocation policy to version |
| AC-05 | Outstanding balances reconcile | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `ServicingReconciliationJob` | LoanServicingSyncTests.The_nightly_run_records_its_counts_and_runs_once_per_day, A_loan_core_banking_closed_and_that_reconciles_is_settled | 4d21518 | Pass (test) |
| AC-06 | Reversals immutable and authorised | CRMS | D | `Corrections` | ReversalTests.INV_05_and_AC_06_*, REV_R004_and_REV_R001_* | a1e2e6b6 | Pass (test) |
| AC-07 | Concurrency tests pass | CRMS | A | unique indexes; `ServicingReconciliationLauncher` | ServicingReconciliationFixesTests.Run_now_returns_at_once_and_a_second_click_while_it_runs_starts_nothing; DuplicateKeyRefusalTests.Second_server_claiming_the_same_night_is_refused_and_forgotten; FinancialSwitchRealDbTests (not run, no Docker) | 4343339, cf2e585, db2624e | Built, needs TEST check: checks C and G in docs/loan-repayment/test-environment-checks.md |
| AC-08 | Projection rebuild deterministic | CRMS | A | `ProjectionReplay`, `LoanBalanceProjection` | ProjectionRebuildTests.SL_T16_and_AC_08_Rebuilding_from_the_same_events_gives_the_same_balance_and_changes_nothing | 4d21518, f54c2725 | Pass (test) |
| AC-09 | Core banking differences held and reported | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `ServicingReconciliation.razor` | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch; ServicingReconciliationFixesTests.The_reconciliation_read_lists_open_differences_without_staff_notes | 4d21518, c983957, 4343339 | Pass (test). The admin screen needs a browser check on TEST |
| AC-10 | Maker-checker enforced | CRMS | B | `ApprovalRequest`, `FacilityBookingRequest`, `ScheduleAmendmentRequest`, `ProjectionRebuildRequest` | ApprovalEngineTests.SOD_001_*, SOD_002_*, ROLE_ICM_ICC_FCM_FCC_*; BookingMakerCheckerTests.BK_05_The_maker_cannot_approve_their_own_booking; ScheduleVersionTests.GOV_The_person_who_asks_cannot_approve_and_an_administrator_has_no_bypass | 21c60b24, ebceeef, d9bbfeb | Pass (test): two-person flows on TEST are check N |
| AC-11 | RH-SHF, CPF and NAPEIFP isolated | CRMS | A | `RhshfServicingController`, `GetPortal*Handler`, programme adapters | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal; NapeifpAdapterTests.ADP_025_ADP_018_DOD_11_AC_11_* | 9ca871b, 254e071f, e3425700 | Pass (test): RH-SHF portal reads never serve another track; CPF reads are scoped to the cooperative that applied (ProgrammeAdapterTests.ADP_025_DOD_11_A19_SEC_*); NAPEIFP has no portal (N1) and a NAPEIFP application is not found under CPF |
| AC-12 | Real-database tests pass | CRMS | A | `tests/CRMS.Infrastructure.Tests/RealDb` (`MySqlRealDbFixture`, `FinancialSwitchRealDbTests`) | RealDb (skips without CRMS_REALDB_TESTS=1; not run here) | db2624e, 68a1b71 | Built, needs TEST check: docs/loan-repayment/test-environment-checks.md A to G stand in for the RealDb suites; no read-back RealDb test was written |
| AC-13 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| AC-14 | Production deployment separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-006 (#10): RH-SHF facility, schedule, balance and repayment contracts

Wave A delivers the read endpoints and the `REPAYMENT_*` and `BALANCE_*` updates. `FACILITY_*` and
`SCHEDULE_*` updates, correction and refresh requests, and #78 matching support follow in wave B.
Per the CRMS reply on #13, `REPAYMENT_CONFIRMED` carries the charges/interest/principal split and the
received, applied and unapplied amounts, and is the only update that changes the confirmed balance;
there is no separate `REPAYMENT_ALLOCATED`.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| L6-OWN | Ownership matrix: portal owns FAC/EOP/supply; CRMS credit and projection; core banking postings | Both | A | `Assessment` | Review | — | Done (CRMSQA reply): #10 reply items 3 and 4 |
| L6-IDS | Canonical identifiers on every record; never names as keys | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher`, `PortalFacilityDto` | FacilityPortalEventTests.FacilityBookedPayload_CarriesTheFacility_WithTheAccountMasked; Lr006ContractTests.L6_ORDER_and_L6_IDS_Every_update_is_schema_version_1_with_its_family_version_programme_and_participant_type, INT_001_A_valid_booking_links_the_FACs_facility_with_every_identifier | dbc98be, 4d21518, f2a96c97 | Pass (test) |
| L6-BOOK | Booking statuses OfferApproved to BookedReconciled; offer never shown as booked | CRMS | B | `FacilityBookingStatus`, `RhshfPortalFacilityPayload.BookingStatus`, FACILITY_AMENDED (switch ServicingPortalLifecycleUpdates, off) | Lr006ContractTests.L6_BOOK_Each_facility_state_maps_to_one_booking_status_and_an_offer_is_never_booked, INT_001_*, INT_002_* | f2a96c97 | Pass (test) |
| L6-BOOKVAL | Booking event validated (FAC, programme, season, EOP, borrower, amount, offer version); mismatch held | Both | B | `FacilityBookingCheck` (FAC, programme, season, EOPs, amount and currency, offer), held in `LoanServicingSync`, `FacilityBookedCallbackHandler`, `RhshfCallbackDispatcher` | Lr006ContractTests.INT_003_*, INT_004_*, INT_005_*, INT_006_* | f2a96c97 | Partial: CRMS half passes (a booking that does not match its case is held, two people release it); portal half not evidenced |
| L6-SCHED | Schedule contract fields, versions retrievable, no portal recalculation | CRMS | A | `RhshfServicingController`, `GetPortal*Handler`, SCHEDULE_ISSUED/AMENDED with terms and principal outstanding per instalment | PortalServicingReadTests.The_schedule_is_core_bankings_and_its_history_keeps_every_version, A_changed_schedule_is_a_new_version_and_the_old_one_is_kept; Lr006ContractTests.INT_009_*, INT_010_* | 9ca871b, f2a96c97 | Pass (test) |
| L6-BAL | Balance contract with as-of, projection version, watermark, reconciliation status, freshness | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` (`PortalBalanceDto`, `PortalBalanceTotals`) | PortalServicingReadTests.The_balance_carries_its_as_of_version_watermark_and_status; Lr005SubledgerTests.SL_BAL_*; Lr006ContractTests.INT_018_* | 9ca871b, 7068554 | Pass (test) |
| L6-REPAY | Repayment updates with event ID, amounts, dates, source, split, posting status, version | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | LoanServicingSyncTests.A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source | 4d21518 | Pass (test) |
| L6-REV | Reversal update references the original; both kept; applied once | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | LoanServicingSyncTests.A_reversal_is_sent_naming_the_repayment_it_undoes | 4d21518 | Pass (test) |
| L6-SUPPLY | CRMS updates never approve EOP, supply, distribution or payments (D1: #75 gate unchanged) | Both | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | Lr006ContractTests.INT_021_to_INT_024_and_L6_SUPPLY_No_CRMS_update_carries_a_supply_distribution_or_season_instruction | 4d21518, dbc98be, f2a96c97 | Partial: CRMS half passes (no update carries a supply, distribution, invoice, payment-batch or season-policy field; CREDIT_APPROVED unchanged); portal half not evidenced |
| L6-ARCH | One webhook, one inbound path, one read model; durable outbox | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher`, `RhshfCallbackAttempt` | LoanServicingSyncTests.The_outbox_sends_a_servicing_update_exactly_as_it_was_raised; RhshfCallbackDispatcherTests | 4d21518 | Pass (test) |
| L6-OP01 | GetFacilityByCreditApplication | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` (GET v1/credit-profiles/{reference}/facility) | PortalServicingReadTests.The_FAC_reads_its_facility | 9ca871b | Pass (test) |
| L6-OP02 | GetFacilityDetails | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` (GET v1/credit-profiles/{reference}/facility) | PortalServicingReadTests.The_FAC_reads_its_facility | 9ca871b | Pass (test) |
| L6-OP03 | GetActiveRepaymentSchedule | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` (GET .../facility/schedule) | PortalServicingReadTests.The_schedule_is_core_bankings_and_its_history_keeps_every_version | 9ca871b | Pass (test) |
| L6-OP04 | GetScheduleHistory | CRMS | B | `RhshfServicingController`, `GetPortalScheduleHistoryHandler` (GET .../facility/schedule/history) | PortalServicingReadTests.A_changed_schedule_is_a_new_version_and_the_old_one_is_kept; Lr006ContractTests.INT_010_* | 9ca871b, f2a96c97 | Pass (test) |
| L6-OP05 | GetLoanBalance | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` (GET .../facility/balance) | PortalServicingReadTests.The_balance_carries_its_as_of_version_watermark_and_status, A_balance_core_banking_could_not_give_is_not_available_with_no_figures | 9ca871b | Pass (test) |
| L6-OP06 | GetRepaymentHistory | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` (GET .../facility/repayments) | PortalServicingReadTests.Repayment_history_lists_posted_repayments_and_keeps_reversed_ones_marked | 9ca871b | Pass (test) |
| L6-OP07 | GetRepaymentAllocation | CRMS | A | `RhshfServicingController`, `GetPortalRepaymentAllocationHandler` (GET .../repayments/{eventId}/allocation) | ServicingReconciliationFixesTests.The_allocation_of_a_repayment_is_its_split_by_transaction_id_or_event_id, The_allocation_read_answers_not_found_as_the_other_reads_do | 4343339 | Pass (test) |
| L6-OP08 | GetReconciliationStatus | CRMS | A | `RhshfServicingController`, `GetPortalReconciliationHandler` (GET .../reconciliation) | ServicingReconciliationFixesTests.The_reconciliation_read_lists_open_differences_without_staff_notes | 4343339 | Pass (test) |
| L6-OP09 | ReceiveFacilityEvent (portal inbox) | Portal | — | `Portal` | Portal suite | — | Not started |
| L6-OP10 | ReceiveRepaymentEvent (portal inbox) | Portal | — | `Portal` | Portal suite | — | Not started |
| L6-OP11 | RequestAuthoritativeRefresh | CRMS | B | `RequestPortalRefreshHandler` (POST .../facility/refresh; switch ServicingPortalRefreshRequests, off) | PortalRefreshTests.L6_OP11_* | 12836426 | Pass (test) |
| L6-TECH | Typed DTOs, decimal, DateOnly, UTC, timeouts, retries only when safe, correlation IDs | CRMS | A | typed DTOs, decimal, DateOnly, UTC; `RhshfCallbackDispatcher` (timeouts retried with the same frozen event); correlation id per read | Lr006OperationsTests.L6_TECH_One_reads_updates_share_its_correlation_id_and_a_retry_sends_the_same_event; PortalServicingReadTests; LoanServicingSyncTests | 9ca871b, 4d21518, 46811f44 | Pass (test) |
| L6-SEC | FAC sees only its own facilities; corrections maker-checker; no admin overwrite | Both | A | `RhshfServicingController`, `GetPortal*Handler`, `Request/Confirm/RejectServicingExceptionResolveHandler` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal; ServicingReconciliationFixesTests.A_resolution_needs_a_second_person_and_then_the_next_read_is_clean | 9ca871b, 4343339 | Partial: CRMS half passes (own facilities only; corrections need two people); portal half not evidenced |
| L6-EXC | Reconciliation exception states with severity, owner, expected/actual, audit | CRMS | A | `ServicingReconciliationException` (type, severity, owner, expected, actual, resolution steps) | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch; ServicingReconciliationFixesTests.A_rejected_resolution_leaves_the_difference_open_with_the_reason_kept, A_second_unposted_debit_is_its_own_exception_and_leaves_the_first_and_its_proposed_resolution_alone, A_resolved_unposted_debit_read_again_beside_a_new_one_is_not_raised_again | 4d21518, 4343339, 0d8ae36, ff11c4c | Pass (test). One exception per debit without a loan posting (SubjectKey, migration WaveA4). The Resolve/Confirm/Reject screen needs a browser check on TEST |
| L6-SEM | PM correction: received, verified, confirmed, allocated, posted, reversed never conflated; no double add | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | LoanServicingSyncTests.A_repayment_is_held_back_from_the_portal_while_the_loan_does_not_reconcile, A_reversal_is_sent_naming_the_repayment_it_undoes | 4d21518 | Partial: Wave A sends only posted and reversed repayments, held back while the loan does not reconcile (tests pass); LR-011 adds REPAYMENT_RESERVED, kept apart from posted; REPAYMENT_RECEIVED/HELD/REJECTED come from the grain and cash intakes (#11, #14); a grain offset's REPAYMENT_CONFIRMED and REPAYMENT_REVERSED name the allocation and are raised once per transaction (GrainRepaymentTests.GR_028_and_DOD_02_*, GR_016_and_GR_021_and_GR_L5_and_DOD_07_*; 005e52f4); portal half not evidenced |
| L6-78 | Manual #78 booking linked or held, never overwritten or duplicated | Both | B | FACILITY_BOOKED match keys (case reference, cycle, facility reference, core banking loan id, EOPs with snapshot hashes) | Lr006ContractTests.INT_001_A_valid_booking_links_the_FACs_facility_with_every_identifier | f2a96c97 | Partial: CRMS half passes (every match key sent, booking held when it does not match its case); linking, confirming or superseding a manual #78 booking is the portal's; portal half not evidenced |
| L6-ORDER | Independent version streams per family; duplicates, gaps, replay, polling races handled | Both | A | `ServicingPortalEvent` (unique FacilityId, Family, FamilyVersion; families repayment, balance, facility, schedule), `RhshfCallbackDispatcher` | LoanServicingSyncTests.Each_family_counts_its_own_versions_and_a_failed_debit_is_announced; Lr006ContractTests.INT_008_*, INT_011_*, L6_ORDER_and_L6_IDS_* | 4d21518, 4343339, a7bdf7c, f2a96c97 | Partial: CRMS half passes (per-family version streams with no gaps, schedule versions only go up, nothing goes before FACILITY_BOOKED); portal half not evidenced |
| L6-RECDET | Detect missing/duplicate facility, mismatches, stale projection, CBS failure | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `RhshfBookingGuardProbe`, `ServicingReconciliationJob` (FacilityMissing) | LoanServicingSyncTests (mismatch, unavailable, overpaid); DuplicateKeyRefusalTests.Guard_probe_names_each_case_and_cycle_with_two_booked_rows; Lr006OperationsTests.L6_RECDET_* | 4d21518, cf2e585, 46811f44 | Pass (test) |
| L6-WEBHOOK | Signed webhook V2, replay window, constant-time check; V1 off only by agreement | Both | A | `RhshfCallbackService` (V2; key ids and two active keys; V1 retirement after the dual-signing period), `PortalRequestSignatureV2` (replay window, nonce, constant time), `PortalInboundGuardAttribute`; docs/loan-repayment/lr-006-contract.md section 5 | WebhookSecurityTests.*; PortalInboundSecurityTests.L6_WEBHOOK_*; RhshfCallbackServiceTests | pre-A (master), 12836426, 6ba0f729 | Partial: CRMS half passes (four switches, all off); the portal's replay window and constant-time check, and the agreed V1 retirement date, are not evidenced |
| L6-DATA | Portal read-model tables (CrmsFacilities and the rest) | Portal | — | `Portal` | Portal suite | — | Not started |
| L6-PERF | Bounded, indexed, no N+1, dead-letter, lag monitoring, p95 targets | CRMS | A | `LoanServicingConfiguration` indexes; outbox lag and give-ups (`GetServicingOutboxHealthHandler`, Admin > Servicing Reconciliation); refresh bounded per facility; per-consumer rate limits | Lr006OperationsTests.L6_PERF_The_outbox_shows_what_waits_since_when_and_what_was_given_up; PortalInboundSecurityTests.L6_WEBHOOK_A_consumer_over_its_allowance_is_refused_429_with_retry_after | 46811f44, 12836426 | Partial: indexed, bounded, dead-lettered and watched (tests pass); no load test or p95 targets, which need measured staging workloads |
| INV-01 | One facility per approved booking obligation | CRMS | A | `CreditFacilityConfiguration` unique indexes, `FacilityBookingRecorder` | CreditFacilityRecordingTests.RepeatedBooking_FindsTheSameFacility_AddsAnAttempt_NeverASecondFacility | 0dee04d, 64f639d | Built, needs TEST check: check E in docs/loan-repayment/test-environment-checks.md |
| INV-02 | No double facility booking | CRMS | B | unique `(Track, SourceId, Cycle)` and `CbsLoanId` on `CreditFacilities`; unique `OpenSlot` on `FacilityBookingRequests`; booked-cycle index on `RhshfDisbursements` | BookingMakerCheckerTests.BK_06_BK_28_The_same_key_gives_the_first_request_back_and_a_second_open_request_is_refused; BookRhshfDisbursementHandlerTests.SecondOfficer_LosesTheRaceAtSave_*; BookingRealDbTests (skipped without Docker) | 5431a2a, ace51c9, 735ad50 | Built, needs TEST check: checks B, K and R (unit tests pass; the race needs MySQL) |
| INV-03 | No double repayment application | CRMS | A | unique index (FacilityId, CbsTransactionId, Revision) | LoanServicingSyncTests.Reading_twice_records_each_transaction_once (sequential) | 4d21518, 64f639d | Built, needs TEST check: check C in docs/loan-repayment/test-environment-checks.md |
| INV-04 | No duplicate financial allocation | CRMS | A | unique index (FacilityId, CbsTransactionId, Revision) | LoanServicingSyncTests.Reading_twice_records_each_transaction_once (sequential) | 4d21518, 64f639d | Built, needs TEST check: check C in docs/loan-repayment/test-environment-checks.md |
| INV-05 | No unapproved principal adjustment | CRMS | D | `Corrections` | ReversalTests.INV_05_and_AC_06_* | a1e2e6b6 | Pass (test): no reversal or adjustment moves money without its four-stage approval |
| INV-06 | Pending transfers never reduce a balance | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection`, `ServicingDebitFailure` | LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance | 4d21518 | Pass (test) |
| INV-07 | No silent financial correction | CRMS | A | `ServicingReconciliationRules`, `ServicingReconciliationException`, `Request/Confirm/RejectServicingExceptionResolveHandler` | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch; ServicingReconciliationFixesTests.A_resolution_needs_a_second_person_and_then_the_next_read_is_clean | 4d21518, 4343339 | Pass (test) |
| INV-08 | No historical schedule overwrite | CRMS | B | `LoanBalanceProjection` versions, `PortalScheduleVersions`, SCHEDULE_* versions | Lr006ContractTests.INT_010_*, INT_011_*; PortalServicingReadTests.A_changed_schedule_is_a_new_version_and_the_old_one_is_kept | 9ca871b, f2a96c97 | Pass (test) |
| INV-09 | No cross-FAC exposure; no bypass of supply controls | Both | A | `RhshfServicingController`, `GetPortal*Handler` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal | 9ca871b | Partial: CRMS half passes (no cross-FAC read); portal half not evidenced |
| INT-001 | Valid booking event links the FAC's facility | Both | B | FACILITY_BOOKED with booking status and identifiers | Lr006ContractTests.INT_001_* | f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-002 | Offer approved, not booked: no booked facility shown | Both | A | `PortalFacilityResolver` (404 without a booked facility), `FacilityBookingStatus` | Lr006ContractTests.INT_002_An_approved_offer_not_yet_booked_shows_no_facility_to_the_portal; RepaymentsViewTests.A_case_with_no_booked_loan_shows_no_facility | 05c6dfb, 7e5a252, f2a96c97 | Partial: CRMS half passes (portal read tested); portal half not evidenced |
| INT-003 | Wrong FAC: reconciliation hold | Both | B | `FacilityBookingCheck` (FacilityBorrowerMismatch) | Lr006ContractTests.INT_003_* | f2a96c97 | Partial: CRMS half passes (held, nothing sent); portal half not evidenced |
| INT-004 | Wrong EOP: hold | Both | B | `FacilityBookingCheck` (FacilityEopMismatch) | Lr006ContractTests.INT_004_A_booking_whose_EOPs_no_longer_add_up_is_held | f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-005 | Wrong season: hold | Both | B | `FacilityBookingCheck` (FacilitySeasonMismatch) | Lr006ContractTests.INT_005_A_booking_for_another_season_is_held | f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-006 | Principal mismatch: no silent acceptance | Both | B | `FacilityBookingCheck` (FacilityAmountMismatch), two-person release | Lr006ContractTests.INT_006_A_principal_that_differs_from_the_approval_is_never_accepted_silently | f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-007 | Duplicate booking event applied once | Both | B | FACILITY_BOOKED once per facility (event id `evt_{facilityId}`) | Lr006ContractTests.INT_007_A_duplicate_booking_event_is_applied_once | dbc98be, f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-008 | Out-of-order facility event processed safely | Both | B | facility family versions; dispatcher holds updates until FACILITY_BOOKED has gone | Lr006ContractTests.INT_008_Facility_updates_go_in_one_ordered_stream_and_wait_for_FACILITY_BOOKED | 4343339, f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-009 | Valid schedule displayed correctly | Both | A | SCHEDULE_ISSUED, schedule read with terms | Lr006ContractTests.INT_009_A_valid_schedule_is_issued_with_core_bankings_instalments_and_terms; PortalServicingReadTests.The_schedule_is_core_bankings_and_its_history_keeps_every_version | 9ca871b, f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-010 | Schedule amendment: version updated, history kept | Both | B | SCHEDULE_AMENDED, schedule history | Lr006ContractTests.INT_010_A_schedule_amendment_is_a_new_version_and_the_old_one_is_kept | f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-011 | Stale schedule event cannot overwrite newer | Both | B | schedule versions only go up; each sent once | Lr006ContractTests.INT_011_An_older_schedule_can_never_be_sent_after_a_newer_one | f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-012 | Confirmed repayment updates the projection | Both | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | Lr006ContractTests.INT_012_A_confirmed_repayment_updates_the_projection_and_the_portal_once; LoanServicingSyncTests.A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source | 4d21518, 7068554 | Partial: CRMS half passes; portal half not evidenced |
| INT-013 | Pending repayment leaves the confirmed balance | Both | A | `LoanServicingSync`, `LoanBalanceProjection` | Lr006ContractTests.INT_013_A_pending_or_failed_debit_leaves_the_confirmed_balance_alone; LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance | 4d21518, f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| INT-014 | Duplicate repayment applied once | Both | A | unique DedupKey; one event id per repayment | Lr006ContractTests.INT_014_A_repayment_read_again_is_told_once_under_one_event_id | 4d21518, f2a96c97 | Partial: CRMS half passes (sent once; concurrent case is check D on TEST); portal half not evidenced |
| INT-015 | Repayment reversal restores the balance | Both | A | REPAYMENT_REVERSED naming the original; reversed total | Lr006ContractTests.INT_015_A_reversal_restores_the_balance_and_names_the_repayment_it_undoes | 4d21518, 7068554 | Partial: CRMS half passes; portal half not evidenced |
| INT-016 | Unknown repayment outcome held | Both | A | BOOKING_UNKNOWN; repayments held while the loan does not reconcile | Lr006ContractTests.INT_016_A_booking_whose_outcome_is_unknown_is_held_and_its_repayments_with_it; PostingOrchestratorTests.CBS_008_* | 4d21518, f2a96c97, ce4f7ac4 | Partial: CRMS half passes (an unknown booking outcome is held with its repayments; since LR-013 an unknown posting outcome is held and never resent); portal half not evidenced |
| INT-017 | Core banking unavailable: no assumed success, "not available", never zero | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` | Lr006ContractTests.INT_017_Core_banking_unavailable_assumes_no_success_and_sends_no_figures; PortalServicingReadTests.A_balance_core_banking_could_not_give_is_not_available_with_no_figures | 9ca871b, f2a96c97 | Pass (test) |
| INT-018 | Stale balance shows a freshness warning (24 h, D2) | Both | A | STALE status, BalanceFreshnessHours = 24 | Lr006ContractTests.INT_018_A_balance_older_than_the_freshness_limit_is_STALE_with_a_warning | 9ca871b, 651b97d, 7068554 | Partial: CRMS half passes (forced stale read tested); portal half not evidenced |
| INT-019 | Cross-FAC access denied (portal scopes by borrower) | Portal | — | `Portal`; CRMS refuses another FAC's case on every read | Lr006ContractTests.INT_019_Another_FACs_case_is_refused_on_every_read_the_same_way; Portal suite | f2a96c97 | Partial: the CRMS refuses (test passes); the portal's own scoping is its suite, not evidenced |
| INT-020 | Maker self-approval denied | CRMS | B | two people by user id, no administrator bypass: exception resolution, balance rebuild, booking-difference release | ProjectionRebuildTests.SL_API_and_INT_020_*; Lr006ContractTests.INT_006_*; ServicingReconciliationFixesTests.A_resolution_needs_a_second_person_and_then_the_next_read_is_clean; ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission | 4343339, f54c2725, 21c60b24 | Pass (test): self-approval refused on every LR-006 correction and in the LR-012 engine |
| INT-021 | Wet Season distribution exemption preserved | Portal | — | `Portal`; no CRMS update carries a season-policy instruction | Lr006ContractTests.INT_021_to_INT_024_and_L6_SUPPLY_*; Portal suite | f2a96c97 | Partial: CRMS half passes; portal suite not evidenced |
| INT-022 | Dry Season CRMS requirement preserved | Portal | — | `Portal`; no CRMS update carries a season-policy instruction | Lr006ContractTests.INT_021_to_INT_024_and_L6_SUPPLY_*; Portal suite | f2a96c97 | Partial: CRMS half passes; portal suite not evidenced |
| INT-023 | Supplier authorisation unchanged | Portal | — | `Portal`; no CRMS update carries a supply instruction | Lr006ContractTests.INT_021_to_INT_024_and_L6_SUPPLY_*; Portal suite | f2a96c97 | Partial: CRMS half passes; portal suite not evidenced |
| INT-024 | M&E distribution unchanged | Portal | — | `Portal`; no CRMS update carries a distribution instruction | Lr006ContractTests.INT_021_to_INT_024_and_L6_SUPPLY_*; Portal suite | f2a96c97 | Partial: CRMS half passes; portal suite not evidenced |
| INT-025 | Historical replay gives the same projection | Both | A | `ProjectionReplay` | ProjectionRebuildTests.SL_T19_and_INT_025_Historical_replay_reconstructs_what_the_CRMS_knew_at_each_read | 4d21518, f54c2725 | Partial: CRMS half passes (replay from stored events); portal half not evidenced |
| DOD-01 | Existing integration assessed | Both | A | `Assessment` | Review | — | Done (CRMSQA reply): #10 reply |
| DOD-02 | Facility identifiers reconcile | Both | B | `FacilityBookingCheck`, FACILITY_BOOKED and FACILITY_AMENDED identifiers | Lr006ContractTests.INT_001_*, INT_003_* to INT_006_* | f2a96c97 | Partial: CRMS half passes; portal half not evidenced |
| DOD-03 | Schedules retrieved accurately | CRMS | A | `RhshfServicingController`, `GetPortal*Handler` | PortalServicingReadTests.The_schedule_is_core_bankings_and_its_history_keeps_every_version | 9ca871b | Pass (test) |
| DOD-04 | Balances reflect authoritative events | CRMS | A | `LoanServicingSync`, `LoanBalanceProjection` | LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change | 4d21518 | Pass (test) |
| DOD-05 | Repayment events idempotent | Both | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` (unique DedupKey) | LoanServicingSyncTests.A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source | 4d21518 | Partial: CRMS half passes (sequential repeat; concurrent case is check D on TEST); portal half not evidenced |
| DOD-06 | Reversals keep history | Both | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | LoanServicingSyncTests.A_reversal_appends_a_compensating_row_and_never_edits_the_original, A_reversal_is_sent_naming_the_repayment_it_undoes | 4d21518 | Partial: CRMS half passes (original kept, reversal linked); portal half not evidenced |
| DOD-07 | Cross-FAC isolation enforced | Both | A | `RhshfServicingController`, `GetPortal*Handler` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal | 9ca871b | Partial: CRMS half passes (no cross-FAC read); portal half not evidenced |
| DOD-08 | Maker-checker controls pass | CRMS | B | `ApprovalRequest`; two-person corrections (exception resolution, rebuild, booking-difference release) | ApprovalEngineTests.SOD_001_*, MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied; ProjectionRebuildTests.SL_API_and_INT_020_*; Lr006ContractTests.INT_006_* | 21c60b24, f54c2725, f2a96c97 | Pass (test) |
| DOD-09 | Financial exceptions actionable | CRMS | A | `Request/Confirm/RejectServicingExceptionResolveHandler`, `ServicingReconciliation.razor` | ServicingReconciliationFixesTests.A_resolution_needs_a_second_person_and_then_the_next_read_is_clean, Only_a_risk_manager_or_GM_Finance_can_propose_and_a_note_is_needed | 4343339, c983957 | Pass (test). The screen needs a browser check on TEST |
| DOD-10 | Existing credit, supplier and distribution gates intact | Both | A | `FinancialSwitch` (every correction off) | Off-switch tests, e.g. BookRhshfDisbursementHandlerTests.OfferTerms_Off_BooksOnTheProductsTermsAsBefore; full suite passes | bb56e87 | Partial: with every switch off the old behaviour runs (tests pass); no before/after regression run on TEST; portal half not evidenced |
| DOD-11 | Real-database integration tests pass | CRMS | A | `tests/CRMS.Infrastructure.Tests/RealDb` | RealDb (not run, no Docker) | db2624e, 68a1b71 | Built, needs TEST check: checks C and D in docs/loan-repayment/test-environment-checks.md; no RepaymentEventRealDbTests written |
| DOD-12 | BOA accepts staging UAT | BOA | E | `Certification` | UAT | — | Not started |
| DOD-13 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-007 (#11): GMP batch classification and settlement exclusivity

Batches, receipts, quantities and FAC settlements live in the portal. The CRMS part is the debt-offset
route: take the portal's instruction (allocation ID as the reference), check, cap, post to core banking
and confirm back. Built on lr/gmpbatch (CRMSQA#11): `POST v1/grain-allocations` (X-Api-Key, PortalInboundGuard,
idempotent on allocation id and revision), `GrainAllocation` with its messages and audit, the exclusivity register
`GrainQuantityLedger`, the per-loan reservation through mixed repayment's `RepaymentReservationService` under
`GrainRepaymentPostingEnabled`, the FC maker / FC checker approval, the FT-003 posting through the orchestrator, the
staff Grain intake queue and allocation page. Portal-owned rows keep Owner Portal; where the CRMS also defends the rule
its half is named and tested. BR-GMP-007-01 (partial settlement across routes) and the offset cap were approved by
the PM on 16 Nov. The PM's ten mandatory staging tests for that rule are ST-01 to ST-10.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| CL-A | Classification A: ordinary GMP sale, no loan effect | Portal | — | `GrainOffsetService` (records the sale, claims its tonnes as cash) | GrainOffsetTests.GMP_001_and_CL_A_an_ordinary_sale_is_recorded_so_its_tonnes_can_never_repay_a_loan | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass: a sale is recorded, claims its tonnes as cash, reserves and posts nothing |
| CL-B | Classification B: loan repayment / debt offset through the CRMS | Both | C | `GrainOffsetService`, `GrainAllocation`, `GrainQuantityLedger` | GrainOffsetTests.GMP_002_and_CL_B_and_WF_E_and_EX_005_and_GMP_012_a_valid_debt_offset_is_reserved_and_changes_nothing_before_core_banking | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| CL-C | Classification C: unclassified, no settlement | Portal | — | `GrainOffsetService` (refuses UNCLASSIFIED) | GrainOffsetTests.GMP_003_and_CL_C_an_unclassified_allocation_is_refused_and_claims_nothing | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass: an unclassified allocation is refused and claims nothing |
| CL-D | Classification D: reconciliation hold, both routes blocked | Both | C | `GrainOffsetService`, `GrainAllocation`, `GrainQuantityLedger` | GrainOffsetTests.CL_D_a_reconciliation_hold_blocks_both_routes_and_lifting_it_carries_on | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| CL-E | Classification E: cancelled or reversed, history immutable | Both | C | `GrainOffsetService`, `GrainAllocation`, `GrainQuantityLedger` | GrainOffsetTests.CL_E_and_GMP_006_CRMS_half_a_cancelled_offset_gives_its_tonnes_and_its_room_back_and_keeps_its_history, GrainOffsetTests.GMP_017_and_CL_E_an_approved_reversal_is_compensated_in_core_banking_and_the_grain_is_held_never_reallocated | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: cancellation before posting passes; a posted offset is reversed through the four-stage approval and the orchestrator against the simulator only (check GMP step 6) |
| EX-001 | One economic quantity, one settlement route | Portal | — | `GrainQuantityLedger` (one claim per tonne, any route) | GrainOffsetTests.GMP_005_and_GMP_016_and_EX_001_and_EX_003_and_DOD_04_tonnes_sold_for_cash_can_never_also_offset_a_loan | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass (in-memory; the race is check GMP) |
| EX-002 | e-WR quantity cannot support incompatible claims | Portal | — | `GrainQuantityLedger` (unique batch, keyed by e-WR) | GrainOffsetTests.GMP_006_and_EX_002_one_warehouse_receipt_backs_one_batch_and_one_batch_one_receipt | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| EX-003 | No double financial benefit (sale and offset) | Both | C | `GrainQuantityLedger`; the LR-011 portal route reserves no grain itself (`ReservePortalGrainHandler`), so every grain offset passes the register | GrainOffsetTests.GMP_005_and_GMP_016_and_EX_001_and_EX_003_and_DOD_04_tonnes_sold_for_cash_can_never_also_offset_a_loan, GrainOffsetTests.EX_003_and_DOD_04_tonnes_sold_for_cash_cannot_offset_a_loan_through_the_mixed_repayment_route_either | 6096a7c3, c382bfdf, 9aba18b9 | Pass (CRMS half); until Wave C5 the mixed-repayment portal route reserved grain without the register, now refused with a pointer to v1/grain-allocations |
| EX-004 | Route approved before execution | Portal | — | `GrainIntakeValidation` (portal maker and checker required for an offset, two people) | GrainOffsetTests.GMP_019_and_SEC_GMP_and_ST_09_and_DOD_07_one_person_cannot_both_propose_and_approve_an_offset | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass: an offset without the portal maker and checker is refused, the same person twice is refused, and nothing is posted before the CRMS approval |
| EX-005 | Classifying as repayment posts nothing; only confirmed posting counts | Both | C | `GrainOffsetService`, `GrainAllocation`, `GrainQuantityLedger` | GrainOffsetTests.GMP_002_and_CL_B_and_WF_E_and_EX_005_and_GMP_012_a_valid_debt_offset_is_reserved_and_changes_nothing_before_core_banking | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| EX-006 | Classifying as sale releases no funds | Portal | — | `GrainOffsetService` | GrainOffsetTests.GMP_001_and_CL_A_an_ordinary_sale_is_recorded_so_its_tonnes_can_never_repay_a_loan | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass: the CRMS moves no money for a sale |
| EX-007 | No silent reclassification | Portal | — | `GrainOffsetService` (EX-007 refusal, GmpConflictingRoute) | GrainOffsetTests.EX_007_a_reserved_allocation_is_never_silently_reclassified | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass: a reserved allocation sent back with another route or quantity is refused and noted, never changed |
| EX-008 | Timeout: query the destination before any retry; status by allocation ID | Both | C | `FinancialPostingOrchestrator` (read-back only), `GetPortalGrainAllocationHandler` | PostingOrchestratorTests.CBS_008_and_CBS_R008_* (both), GrainOffsetTests.GMP_015_and_EX_008_an_unknown_outcome_is_held_read_back_by_allocation_id_and_never_sent_again | ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: an unknown outcome is held, read back, never resent, and readable by allocation id (tests pass against the simulator); check GMP |
| EX-009 | Allocations never exceed accepted quantity | Portal | — | `GrainQuantityLedger` (claim refused above unallocated; check constraint) | GrainOffsetTests.GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass (in-memory; the constraint is GrainOffsetRealDbTests.DOD_11_*, check GMP) |
| EX-010 | No cross-programme reuse; each allocation ID posts once | Both | C | `GrainOffsetService` (RH-SHF only), `RepaymentReservation` (unique Channel + SourceKey), `PostingReadiness` | GrainOffsetTests.EX_010_an_allocation_for_another_programme_is_refused, ReservationTests.MIX_012_*, PostingControlsTests.PROG_POST_and_DOD_10_the_rhshf_portal_posts_only_grain_offsets_on_its_own_facilities_and_corporate_loans_take_no_grain | 6aaa55e5, ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| WF-A | Stage A: batch eligibility | Portal | — | `Portal` | Portal suite | — | Not started |
| WF-B | Stage B: maker proposes route, quantity, value, facility | Portal | — | `Portal` | Portal suite | — | Not started |
| WF-C | Stage C: independent checker approval | Portal | — | `Portal` | Portal suite | — | Not started |
| WF-D | Stage D: exclusive quantity reservation | Portal | — | `GrainQuantityLedger` (the CRMS's own exclusive claim per allocation) | GrainOffsetTests.GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass: the CRMS claims each allocation's tonnes exclusively too |
| WF-E | Stage E: offset routed to the CRMS posting workflow | Both | C | `GrainOffsetService`, `GrainAllocation`, `GrainQuantityLedger`, `RepaymentReservationService`, `FinancialPostingOrchestrator` | GrainOffsetTests.GMP_002_and_CL_B_and_WF_E_and_EX_005_and_GMP_012_a_valid_debt_offset_is_reserved_and_changes_nothing_before_core_banking | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| WF-F | Stage F: confirmation only on the CRMS confirmed update | Both | C | `GrainOffsetService`, `GrainAllocation`, `GrainQuantityLedger`, `ServicingPortalEventWriter` | GrainOffsetTests.GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles, GrainOffsetTests.EVT_GMP_and_GMP_014_received_held_and_rejected_are_told_once_each_and_never_as_a_repayment | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: confirmed only from core banking's read-back (simulator); check GMP step 5 |
| WF-G | Stage G: batch reconciliation of quantities, values and references | Both | C | `GrainOffsetService.ReconcileBatchAsync`, `GetPortalGrainBatchHandler`, staff allocation page | GrainOffsetTests.GMP_024_and_WF_G_and_ST_10_a_batch_reconciles_from_its_allocations_and_its_history_can_be_rebuilt | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| QTY | Qu = Qa − Qr − Qs, never negative; reservations not counted twice | Portal | — | `GrainQuantityLedger` (Qu = Qa − claimed, never negative; check constraints) | GrainOffsetTests.GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass (in-memory; check GMP) |
| VALN | V = Q × P; N = V − D; offset is the confirmed amount, not gross value | Both | C | `GrainIntakeValidation` (V = Q × P, N = V − D), `GrainAllocation` | GrainOffsetTests.VALN_the_offset_is_the_net_value_after_deductions_and_the_confirmed_amount_not_the_gross, GrainOffsetTests.GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| DBINV | No overlapping claims, duplicate instruction or duplicate core banking repayment | Both | C | `GrainAllocation` (unique portal id, reservation, posting), `GrainAllocationMessage` (unique revision), `GrainQuantityLedger` (unique batch, check constraints, token), `RepaymentReservation`, `FinancialPostingInstruction` | GrainOffsetTests.DBINV_the_database_holds_one_allocation_per_portal_id_one_message_per_revision_and_the_quantity_invariant, GrainOffsetTests.GMP_004_and_GMP_023_and_DBINV_the_same_message_again_is_answered_as_before_and_settles_nothing_twice, GrainOffsetRealDbTests.* | 6096a7c3, c382bfdf, 9aba18b9, 9880d5e0 | Built, needs TEST check: in-memory tests pass; the unique indexes and constraints hold only on MySQL (GrainOffsetRealDbTests.*, skipped without Docker; check GMP) |
| API-GMP | Eligibility, propose, approve, reserve, instruct, status, reconcile, correct, reverse, audit | Both | C | `RhshfGrainRepaymentsController` (POST v1/grain-allocations, GET status by allocation id, GET batch), staff `GrainIntake` and `GrainAllocationDetail` pages | OpenApiDocumentTests, GrainOffsetTests.GMP_020_another_FAC_cannot_read_an_allocation_or_a_batch | 6096a7c3, c382bfdf, 9aba18b9, 2848d9f8 | Partial: the CRMS endpoints pass (intake, status, reconcile, reverse by CANCELLED; OpenAPI document and FAC scoping tested). Eligibility, propose and approve are the portal's and not evidenced; the staff page has not been opened in a browser (check GMP); a correction is a cancellation and a new allocation (EX-007) |
| EVT-GMP | Classification, reservation, confirmation, hold and reversal events; no success before confirmation | Both | C | `GrainOffsetService.RaiseEventAsync` (REPAYMENT_RECEIVED, REPAYMENT_HELD, REPAYMENT_REJECTED; schemaVersion 1) | GrainOffsetTests.EVT_GMP_and_GMP_014_received_held_and_rejected_are_told_once_each_and_never_as_a_repayment | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| SEC-GMP | Maker-checker on classification, correction and reversal; scope limits; no admin bypass | Both | C | `ApprovalRequest`, `ApprovalMatrixVersion` (GrainOffset: FC maker, FC checker; Reversal: all four), `GrainPermissions` | GrainOffsetTests.GMP_019_and_SEC_GMP_and_ST_09_and_DOD_07_one_person_cannot_both_propose_and_approve_an_offset, ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission, ApprovalEngineTests.MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied | 21c60b24, 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| EXC-GMP | Exceptions: duplicates, over-allocation, wrong party, price, pending, unknown, mismatch | Both | C | `GrainOffsetService` (Gmp* types in `ServicingReconciliationException`), `ServicingReconciliationRules.ClearsItself` | GrainOffsetTests.EXC_GMP_a_GMP_difference_is_not_cleared_by_the_nightly_read_back_that_never_looks_for_it, GrainOffsetTests.EXC_GMP_a_reserved_offset_waiting_too_long_is_raised_in_the_one_register, GrainOffsetTests.MC_024_a_GMP_allocations_own_difference_never_holds_the_whole_loan | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| BR-GMP-007-01 | One batch may split across cash and offset with quantity-level exclusivity | Both | C | `GrainQuantityLedger` | GrainOffsetTests.ST_01_and_BR_GMP_007_01_a_30_MT_batch_splits_20_MT_offset_and_10_MT_cash_with_quantity_exclusivity, GrainOffsetTests.EX_003_and_DOD_04_tonnes_sold_for_cash_cannot_offset_a_loan_through_the_mixed_repayment_route_either | 6096a7c3, c382bfdf, 9aba18b9 | Pass (CRMS half): the only grain route is the LR-007 intake (as EX-003) |
| OFFSET-CAP | Offset never exceeds the eligible outstanding obligation; excess held or routed to cash | Both | C | `RepaymentReservationService` (live outstanding, whole-kilogram fit, ExcessGrain cut-and-hold), `PostingReadiness` | GrainOffsetTests.OFFSET_CAP_and_M2_an_offset_worth_more_than_the_loan_owes_is_cut_to_whole_kilograms_and_the_rest_held, GrainOffsetTests.OFFSET_CAP_and_GMP_021_CRMS_half_two_offsets_for_the_last_of_the_loan_first_to_reserve_wins_and_the_second_is_cut, GrainOffsetTests.OFFSET_CAP_core_banking_out_of_reach_holds_the_offset_and_assumes_nothing, ReservationTests.MX_XGRAIN_* | 6aaa55e5, fb1ab654, ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: the cap is read live from core banking; proven against the simulator only (check GMP step 4) |
| ST-01 | 30 MT split 20 MT offset, 10 MT cash | Both | C | `GrainQuantityLedger`, `GrainOffsetService` | GrainOffsetTests.ST_01_and_BR_GMP_007_01_a_30_MT_batch_splits_20_MT_offset_and_10_MT_cash_with_quantity_exclusivity | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: in-memory test passes; the staging run is UAT (check GMP steps 1 and 2) |
| ST-02 | Several partial allocations in one route | Portal | — | `GrainQuantityLedger` | GrainOffsetTests.GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| ST-03 | Over-allocation rejected | Portal | — | `GrainQuantityLedger` | GrainOffsetTests.GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| ST-04 | Concurrent competing allocations | Portal | — | `GrainQuantityLedger` (concurrency token) | GrainOffsetTests.GMP_021_and_DOD_10_two_claims_on_the_same_tonnes_saved_at_once_one_lands_and_the_other_writes_nothing, GrainOffsetRealDbTests.GMP_021_* | 6096a7c3, c382bfdf, 9aba18b9, 9880d5e0 | Portal half not evidenced; CRMS half Built, needs TEST check (check GMP step 8) |
| ST-05 | Partial settlement success and failure | Both | C | `GrainOffsetService`, `GrainAllocation`, `GrainQuantityLedger` | GrainOffsetTests.ST_05_partial_settlement_one_offset_posts_and_one_refused_by_core_banking_frees_its_room_and_holds_its_tonnes | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: success and refusal against the simulator only; check GMP |
| ST-06 | Cancel an unsettled allocation | Portal | — | `GrainOffsetService` (CANCELLED gives the tonnes and the room back) | GrainOffsetTests.CL_E_and_GMP_006_CRMS_half_a_cancelled_offset_gives_its_tonnes_and_its_room_back_and_keeps_its_history | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| ST-07 | Reverse a confirmed allocation | Both | C | `GrainOffsetService` (reversal through the Reversal approval and the orchestrator) | GrainOffsetTests.GMP_017_and_CL_E_an_approved_reversal_is_compensated_in_core_banking_and_the_grain_is_held_never_reallocated | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: built in Wave C on the grain path (a reconciled offset can also be reversed through the LR-014 correction workflow, CorrectionChannelTests.REV_013_*); simulator only, check GMP step 6 |
| ST-08 | e-WR quantity reconciliation | Portal | — | `GrainQuantityLedger` (one receipt, one batch) | GrainOffsetTests.GMP_006_and_EX_002_one_warehouse_receipt_backs_one_batch_and_one_batch_one_receipt | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass; the e-WR quantity itself is #12 |
| ST-09 | Independent maker-checker | Both | C | `ApprovalRequest`, `ApprovalMatrixVersion` (GrainOffset: FC maker, FC checker) | GrainOffsetTests.GMP_019_and_SEC_GMP_and_ST_09_and_DOD_07_one_person_cannot_both_propose_and_approve_an_offset, ApprovalMatrixTests.MC_027_grain_offset_money_facts_go_FC_maker_then_FC_checker | 21c60b24, 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: the engine and the grain flow pass in-memory; the staging run is UAT |
| ST-10 | Final batch-level reconciliation | Both | C | `GrainOffsetService.ReconcileBatchAsync` | GrainOffsetTests.GMP_024_and_WF_G_and_ST_10_a_batch_reconciles_from_its_allocations_and_its_history_can_be_rebuilt | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| PT-1-12 | Portal's own tests 1 to 12 for the approved rule (comment of 16 Nov) | Portal | — | `Portal` | Portal suite | — | Not started |
| GMP-001 | Valid ordinary sale: cash route permitted | Portal | — | `GrainOffsetService` | GrainOffsetTests.GMP_001_and_CL_A_an_ordinary_sale_is_recorded_so_its_tonnes_can_never_repay_a_loan | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| GMP-002 | Valid debt offset: CRMS route permitted | CRMS | C | `GrainOffsetService`, `GrainAllocation`, `GrainQuantityLedger` | GrainOffsetTests.GMP_002_and_CL_B_and_WF_E_and_EX_005_and_GMP_012_a_valid_debt_offset_is_reserved_and_changes_nothing_before_core_banking | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| GMP-003 | Unclassified batch blocked | Portal | — | `GrainOffsetService` | GrainOffsetTests.GMP_003_and_CL_C_an_unclassified_allocation_is_refused_and_claims_nothing | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| GMP-004 | Duplicate classification: no duplicate obligation (allocation ID stops duplicate offset) | Both | C | `GrainAllocation` (unique portal id and revision), `RepaymentReservation` (unique Channel + SourceKey), posting source unique per type | GrainOffsetTests.GMP_004_and_GMP_023_and_DBINV_the_same_message_again_is_answered_as_before_and_settles_nothing_twice, ReservationTests.MIX_012_* | 6aaa55e5, ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: in-memory tests pass; the unique indexes on MySQL are check GMP |
| GMP-005 | Same batch for cash and offset refused | Portal | — | `GrainQuantityLedger` | GrainOffsetTests.GMP_005_and_GMP_016_and_EX_001_and_EX_003_and_DOD_04_tonnes_sold_for_cash_can_never_also_offset_a_loan | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| GMP-006 | Same e-WR reused blocked | Portal | — | `GrainQuantityLedger` | GrainOffsetTests.GMP_006_and_EX_002_one_warehouse_receipt_backs_one_batch_and_one_batch_one_receipt | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| GMP-007 | Partial allocation: only remainder available | Portal | — | `GrainQuantityLedger` | GrainOffsetTests.GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| GMP-008 | Over-allocation rejected | Portal | — | `GrainQuantityLedger`, `GrainIntakeValidation` | GrainOffsetTests.GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| GMP-009 | Wrong borrower rejected | CRMS | C | `GrainOffsetService.CheckFacilityAsync`, `RepaymentReservationService`, `PostingReadiness` | GrainOffsetTests.GMP_009_an_offset_against_another_FACs_loan_is_refused_as_not_found_and_noted_against_no_loan, MixedRepaymentTests.MIX_018_*, PostingOrchestratorTests.CBS_004_and_CBS_R004_a_posting_naming_another_borrower_is_blocked | fb1ab654, ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| GMP-010 | Wrong facility rejected | CRMS | C | `GrainOffsetService.CheckFacilityAsync`, `RepaymentReservationService`, `PostingReadiness` | GrainOffsetTests.GMP_010_an_offset_naming_no_loan_or_the_wrong_facility_is_refused, MixedRepaymentTests.MIX_017_*, PostingOrchestratorTests.CBS_003_and_CBS_R003_a_posting_for_the_wrong_facility_is_blocked | fb1ab654, ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| GMP-011 | Unapproved price held | Portal | — | `GrainOffsetService` (held, GmpUnapprovedPrice) | GrainOffsetTests.GMP_011_an_unapproved_price_is_held_and_a_later_revision_with_an_approved_price_is_reserved | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| GMP-012 | Pending offset leaves the balance | CRMS | C | `RepaymentReservation`, `LoanBalanceProjection` | GrainOffsetTests.GMP_002_and_CL_B_and_WF_E_and_EX_005_and_GMP_012_a_valid_debt_offset_is_reserved_and_changes_nothing_before_core_banking, MixedRepaymentTests.MX_D_and_MIX_R005_a_reservation_is_durable_and_reduces_nothing_before_posting | fb1ab654, 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| GMP-013 | Confirmed offset: one effective repayment | CRMS | C | FT-003 in `FinancialPostingOrchestrator`, `GrainOffsetService` | GrainOffsetTests.GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles, PostingTransactionTypeTests.FT_003_and_CBS_025_a_grain_offset_posts_with_the_gmp_payment_type_and_reconciles | ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: one repayment under the GMP offset payment type against the simulator; check GMP step 5 on the sandbox |
| GMP-014 | Duplicate callback applied once (same update ID on resend) | Both | C | `GrainOffsetService.RaiseEventAsync` (one event per allocation, type and state), `ServicingPortalEventWriter` | GrainOffsetTests.EVT_GMP_and_GMP_014_received_held_and_rejected_are_told_once_each_and_never_as_a_repayment | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| GMP-015 | Core banking timeout: unknown held | CRMS | C | `FinancialPostingOrchestrator`, `GrainOffsetService` (PostingUnknown, GmpUnknownPostingOutcome) | GrainOffsetTests.GMP_015_and_EX_008_an_unknown_outcome_is_held_read_back_by_allocation_id_and_never_sent_again, PostingOrchestratorTests.CBS_008_and_CBS_R008_* (both) | ce4f7ac4, 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: simulator only; check GMP |
| GMP-016 | Confirmed cash sale blocks offset of that quantity | Portal | — | `GrainQuantityLedger` | GrainOffsetTests.GMP_005_and_GMP_016_and_EX_001_and_EX_003_and_DOD_04_tonnes_sold_for_cash_can_never_also_offset_a_loan | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| GMP-017 | Approved reversal keeps compensating records | CRMS | C | `GrainOffsetService` (RaiseReversalAsync, FollowReversalAsync), `FinancialPostingOrchestrator` (RepaymentReversal) | GrainOffsetTests.GMP_017_and_CL_E_an_approved_reversal_is_compensated_in_core_banking_and_the_grain_is_held_never_reallocated | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: built in Wave C for grain; the compensating records hold against the simulator; check GMP step 6 |
| GMP-018 | Duplicate reversal refused | CRMS | C | `GrainOffsetService`, `FinancialPostingOrchestrator` (FindReversalOfAsync) | GrainOffsetTests.GMP_018_a_second_reversal_of_the_same_offset_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: built in Wave C for grain; simulator only (core banking has no double-reverse guard of its own); check GMP |
| GMP-019 | Maker self-approval denied (portal classification, CRMS reversal) | Both | C | `GrainIntakeValidation` (portal maker and checker), `ApprovalRequest`, `ApprovalMatrixVersion` (GrainOffset: FC maker, FC checker) | GrainOffsetTests.GMP_019_and_SEC_GMP_and_ST_09_and_DOD_07_one_person_cannot_both_propose_and_approve_an_offset, ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission, ApprovalEngineTests.MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied | 21c60b24, 6096a7c3, c382bfdf, 9aba18b9 | Partial: the CRMS half passes (test): a portal maker equal to its checker is refused, and the CRMS approval refuses its requester and an administrator. The portal's own screens are not evidenced |
| GMP-020 | Cross-FAC access denied | CRMS | C | `GetPortalGrainAllocationHandler`, `GetPortalGrainBatchHandler`, `GrainOffsetService` (another FAC's loan answered as not found) | GrainOffsetTests.GMP_020_another_FAC_cannot_read_an_allocation_or_a_batch, GrainOffsetTests.GMP_009_an_offset_against_another_FACs_loan_is_refused_as_not_found_and_noted_against_no_loan | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| GMP-021 | Concurrent cash and offset: exactly one wins (portal locks quantity, CRMS serialises per loan) | Both | C | `GrainQuantityLedger` (concurrency token, check constraint), `FacilityReservationLedger` (first to reserve wins) | GrainOffsetTests.GMP_021_and_DOD_10_two_claims_on_the_same_tonnes_saved_at_once_one_lands_and_the_other_writes_nothing, GrainOffsetTests.OFFSET_CAP_and_GMP_021_CRMS_half_two_offsets_for_the_last_of_the_loan_first_to_reserve_wins_and_the_second_is_cut, GrainOffsetRealDbTests.GMP_021_and_DOD_10_a_sale_and_an_offset_for_the_last_tonnes_sent_at_once_never_both_claim_them | 6096a7c3, c382bfdf, 9aba18b9, 9880d5e0 | Built, needs TEST check: in-memory tests pass; the real race is GrainOffsetRealDbTests.GMP_021_* (skipped without Docker) and check GMP step 8 |
| GMP-022 | Worker restart keeps the reservation | Both | C | `GrainOffsetService.ReserveHeldAsync` (finds its own reservation again), `RepaymentReservation` | GrainOffsetTests.GMP_022_a_restart_between_the_reservation_and_the_allocation_save_keeps_the_one_reservation, GrainOffsetRealDbTests.GMP_022_and_DOD_11_a_reservation_saved_before_a_restart_is_applied_once_by_the_next_worker | 6096a7c3, c382bfdf, 9aba18b9, 9880d5e0 | Built, needs TEST check: in-memory test passes; the real-MySQL test is skipped without Docker (check GMP) |
| GMP-023 | Event replay: no duplicate settlement | CRMS | C | `GrainAllocationMessage` (unique revision, the first answer replayed) | GrainOffsetTests.GMP_004_and_GMP_023_and_DBINV_the_same_message_again_is_answered_as_before_and_settles_nothing_twice, GrainOffsetRealDbTests.GMP_023_and_DOD_03_the_same_allocation_sent_by_two_hosts_at_once_is_one_allocation_one_message_one_reservation | 6096a7c3, c382bfdf, 9aba18b9, 9880d5e0 | Built, needs TEST check: in-memory test passes; two hosts at once needs MySQL (check GMP) |
| GMP-024 | Historical reconciliation reconstructable | Both | C | `GrainOffsetService.ReconcileBatchAsync`, `GrainAllocationMessage`, `GrainAllocationAudit` | GrainOffsetTests.GMP_024_and_WF_G_and_ST_10_a_batch_reconciles_from_its_allocations_and_its_history_can_be_rebuilt | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| GMP-025 | No EOP or supplier-payment change (passes today) | CRMS | C | `GrainOffsetService` (no EOP or savings call) | GrainOffsetTests.GMP_025_the_grain_flow_changes_no_EOP_and_no_supplier_payment | 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| DOD-01 | Existing GMP and CRMS architecture assessed | Both | C | Assessment (CRMS side in `GrainOffsetService`'s summary; the portal is the system of record for batches) | Review | 6096a7c3, c382bfdf, 9aba18b9 | Partial: the CRMS side is described on GrainOffsetService and in API-GMP; the portal's architecture is not assessed here |
| DOD-02 | Every eligible batch has a traceable classification | Portal | — | `GrainAllocationMessage` (every message kept with its classification) | GrainOffsetTests.GMP_024_and_WF_G_and_ST_10_a_batch_reconciles_from_its_allocations_and_its_history_can_be_rebuilt | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass: every allocation it was sent keeps its classification and history |
| DOD-03 | Same quantity cannot settle twice | Both | C | `GrainQuantityLedger`, `GrainAllocation` unique indexes | GrainOffsetRealDbTests.GMP_023_and_DOD_03_the_same_allocation_sent_by_two_hosts_at_once_is_one_allocation_one_message_one_reservation, GrainOffsetTests.GMP_005_and_GMP_016_and_EX_001_and_EX_003_and_DOD_04_tonnes_sold_for_cash_can_never_also_offset_a_loan | 6096a7c3, c382bfdf, 9aba18b9, 9880d5e0 | Built, needs TEST check: in-memory tests pass; real MySQL skipped without Docker (check GMP) |
| DOD-04 | Cash and offset mutually exclusive per quantity | Both | C | `GrainQuantityLedger`, `ReservePortalGrainHandler` | GrainOffsetTests.GMP_005_and_GMP_016_and_EX_001_and_EX_003_and_DOD_04_tonnes_sold_for_cash_can_never_also_offset_a_loan, GrainOffsetTests.EX_003_and_DOD_04_tonnes_sold_for_cash_cannot_offset_a_loan_through_the_mixed_repayment_route_either | 6096a7c3, c382bfdf, 9aba18b9 | Pass (CRMS half): as EX-003 |
| DOD-05 | Partial allocations controlled | Portal | — | `GrainQuantityLedger` | GrainOffsetTests.GMP_007_and_GMP_008_and_EX_009_and_ST_02_CRMS_half_partial_allocations_take_only_the_remainder_and_more_is_refused | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| DOD-06 | Receipt reuse prevented | Portal | — | `GrainQuantityLedger` | GrainOffsetTests.GMP_006_and_EX_002_one_warehouse_receipt_backs_one_batch_and_one_batch_one_receipt | 6096a7c3, c382bfdf, 9aba18b9 | Portal half not evidenced; CRMS half Pass |
| DOD-07 | Maker-checker enforced | Both | C | `ApprovalRequest`, `ApprovalMatrixVersion` (GrainOffset: FC maker, FC checker) | GrainOffsetTests.GMP_019_and_SEC_GMP_and_ST_09_and_DOD_07_one_person_cannot_both_propose_and_approve_an_offset, ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission | 21c60b24, 6096a7c3, c382bfdf, 9aba18b9 | Pass |
| DOD-08 | Confirmed repayments reconcile with LR-005 | CRMS | C | `GrainOffsetService`, `LoanServicingSync` (nightly reconciliation) | GrainOffsetTests.GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: reconciles against the simulator; check GMP step 7 |
| DOD-09 | Reversals keep immutable history | CRMS | C | `GrainAllocationAudit`, `GrainAllocationMessage` (append-only), reversal as a compensating posting | GrainOffsetTests.GMP_017_and_CL_E_an_approved_reversal_is_compensated_in_core_banking_and_the_grain_is_held_never_reallocated | 6096a7c3, c382bfdf, 9aba18b9 | Built, needs TEST check: the grain reversal keeps its history (simulator); LR-014 reversals of other kinds are built (ReversalTests) |
| DOD-10 | Concurrent attempts cannot double-allocate | Both | C | `GrainQuantityLedger` (concurrency token), `FacilityReservationLedger` | GrainOffsetTests.GMP_021_and_DOD_10_two_claims_on_the_same_tonnes_saved_at_once_one_lands_and_the_other_writes_nothing, GrainOffsetRealDbTests.GMP_021_and_DOD_10_a_sale_and_an_offset_for_the_last_tonnes_sent_at_once_never_both_claim_them | 6096a7c3, c382bfdf, 9aba18b9, 9880d5e0 | Built, needs TEST check: in-memory test passes; real MySQL skipped without Docker (check GMP step 8) |
| DOD-11 | Real-database tests pass | Both | C | `GrainOffsetRealDbTests` | GrainOffsetRealDbTests.* | 9880d5e0 | Built, needs TEST check: written, skipped here (no Docker on the development laptop); run with CRMS_REALDB_TESTS=1 after the integrator's migration |
| DOD-12 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| DOD-13 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-008 (#12): exchange and e-WR verification and commodity valuation

BOA approved building everything the issue specifies, so the CRMS now keeps its own record of each e-WR
(`WarehouseReceiptVerification`), two-person commodity prices (`CommodityPriceVersion`), the value of each LR-007
allocation (`CommodityValuation`, attached to `GrainAllocation` by id, never a second allocation register), and
warehouse receipt pledges (`WarehouseReceiptPledge`), behind three switches that are off
(`CommodityReceiptVerificationEnabled`, `CommodityValuationEnabled`, `WarehouseReceiptPledgesEnabled`). No exchange
offers a receipt interface yet (E1), so the only adapter is the manual one: one IC officer records what the receipt
shows with the evidence fingerprinted (SHA-256), a second confirms. Money is still capped and reserved only by
`RepaymentReservationService` and posted only by the LR-013 orchestrator. Where the portal also checks a rule, its
half has no evidence here. Tests: `tests/CRMS.Infrastructure.Tests/Commodity/` (ReceiptVerificationTests,
CommodityValuationTests, ReceiptPledgeTests), `tests/CRMS.Domain.Tests/Aggregates/Commodity/CommodityMathTests`,
real MySQL in `RealDb/CommodityRealDbTests` (check EWR). Commits on lr/ewr: 93aae158, faa66328, 8894b18b, 5413a18d,
a3c9e4cd, edc83072, a761d0bb.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| WR-001 | Receipt authenticity verified with the registry | Both | C | `WarehouseReceiptVerification`, `IExchangeReceiptVerifier` | ReceiptVerificationTests.EWR_001_and_WR_001_*, WR_001_an_exchange_answer_with_the_facts_* | faa66328, a3c9e4cd | Partial: the CRMS half passes (test): exchange answer or two-officer manual verification with fingerprinted evidence; no exchange adapter exists (E1); the portal half is not evidenced |
| WR-002 | Ownership and entitlement verified | Both | C | `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_003_and_WR_002_*, EWR_001_and_WR_002_* | a3c9e4cd | Partial: the CRMS half passes (test): entitlement not confirmed holds the receipt; the portal half is not evidenced |
| WR-003 | Warehouse custody verified | Both | C | `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_001_and_WR_002_WR_003_WR_005_* | a3c9e4cd | Partial: the CRMS half passes (test): grain in another warehouse than the batch went to is held; the portal half is not evidenced |
| WR-004 | Authoritative accepted quantity used | Both | C | `WarehouseReceiptVerification` | ReceiptVerificationTests.EWR_007_and_WR_004_and_ACC_REC_* | a3c9e4cd | Partial: the CRMS half passes (test): only the accepted tonnes are valued; the portal half is not evidenced |
| WR-005 | Grade and quality verified | Both | C | `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_009_and_WR_005_* | a3c9e4cd | Partial: the CRMS half passes (test): grade recorded at verification; a grade with no approved price is refused (E4 grade list is BOA's); the portal half is not evidenced |
| WR-006 | Encumbered receipt not free for settlement; CRMS records pledges only if BOA takes receipts as security | Both | C | `WarehouseReceiptPledge`, `WarehouseReceiptVerification.Evaluate` | ReceiptPledgeTests.WR_006_*, ReceiptVerificationTests.EWR_005_and_WR_006_*, CommodityRealDbTests.WR_006_* | faa66328, a761d0bb | Built, needs TEST check: encumbered receipts held; pledge register with two officers to pledge and release, never both security and settlement grain (tests pass in memory). "Pledged once" under a race rests on the unique live-pledge index, proven only on MySQL (CommodityRealDbTests.WR_006_*, check EWR) |
| WR-007 | Ineligible receipt status held or rejected | Both | C | `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_004_and_WR_007_*, WR_007_* | a3c9e4cd | Partial: the CRMS half passes (test): cancelled/expired ineligible, suspended/disputed held; the portal half is not evidenced |
| WR-008 | No duplicate use of receipt quantity | Both | C | `WarehouseReceiptVerification` (unique key, `ClaimForValuation`) | ReceiptVerificationTests.EWR_006_and_WR_008_*, ReceiptPledgeTests.WR_006_and_WR_008_* | a3c9e4cd, a761d0bb | Built, needs TEST check: one record per (exchange, receipt) and tonnes valued once (tests pass in memory); the unique key under a race is proven only on MySQL (check EWR). The route exclusivity itself is LR-007's register |
| WR-009 | Verification freshness revalidated before settlement | Both | C | `ReceiptVerificationFreshnessHours`, `CommodityOffsetEvidence` | ReceiptVerificationTests.EWR_013_and_WR_009_*, CommodityValuationTests.WR_009_* | edc83072 | Pass (test): default 24 hours (E5 is BOA's); stale blocks valuation, pledge, the grain offset's evidence at intake and the recheck before posting |
| WR-010 | Provider unavailable: pending, never approved | Both | C | `VerifyReceiptWithExchangeHandler` | ReceiptVerificationTests.EWR_010_and_WR_010_*, WR_010_* | a3c9e4cd | Pass (test): timeout and unreliable answers leave the receipt pending |
| ACC-REC | Declared, delivered, weighed, accepted, rejected, receipted, allocated, available kept distinct | Both | C | `WarehouseReceiptVerification` | ReceiptVerificationTests.EWR_007_and_WR_004_and_ACC_REC_*, ACC_REC_* | a3c9e4cd | Partial: declared, delivered, accepted, rejected, valued and available kept apart; weighed (QC) stays the portal's; portal half not evidenced |
| QCONS | Qa = Qc + Ql + Qu; reject Qc + Ql > Qa, transactionally | Both | C | `WarehouseReceiptVerification.Revision` (concurrency token), `CommodityQuantities` | CommodityValuationTests.EWR_017_and_QCONS_*, EWR_018_and_QCONS_*, EWR_019_*, CommodityRealDbTests.EWR_019_* | edc83072 | Built, needs TEST check: valuations never pass the accepted tonnes (tests pass in memory); "transactionally" rests on the receipt concurrency token, proven only on MySQL (CommodityRealDbTests.EWR_019_*, check EWR). The route claim itself is LR-007's register |
| VAL-001 | Approved price source, no hardcoded prices | Both | C | `CommodityPriceVersion`, `CommodityPriceRules` | CommodityValuationTests.EWR_014_and_VAL_001_* | edc83072 | Pass (test): no price is coded; nothing values without an approved version |
| VAL-002 | Route-specific prices where authorised | Both | C | `CommodityPriceVersion.Route` | CommodityValuationTests.EWR_016_and_VAL_002_* | edc83072 | Pass (test) |
| VAL-003 | Immutable price version on every valuation | Both | C | `CommodityPriceVersion`, `CommodityValuation` | CommodityValuationTests.EWR_015_and_VAL_003_*, VAL_003_* | edc83072 | Pass (test): two FC officers; a change is a new version; the value and its fingerprint never move |
| VAL-004 | Canonical quantity unit, no float conversion | Both | C | `CommodityMath` | CommodityMathTests.VAL_004_*, CommodityValuationTests.VAL_004_* | a761d0bb | Pass (test): tonnes decimal(18,3), whole kilograms |
| VAL-005 | Gross = quantity × price | Both | C | `CommodityMath.Gross` | CommodityMathTests.VAL_005_and_VAL_009_*, CommodityValuationTests.VAL_005_* | a761d0bb | Pass (test) |
| VAL-006 | Only approved grade adjustments | Both | C | `CommodityPriceVersion.Grade`, `CommodityValuationItem` | ReceiptVerificationTests.EWR_009_and_WR_005_*, CommodityValuationTests.VAL_005_VAL_006_* | edc83072 | Pass (test): a grade is its own approved price line; itemised adjustments approved with the valuation by a second FC officer |
| VAL-007 | Only authorised, itemised deductions | Both | C | `CommodityValuationItem` | CommodityValuationTests.VAL_005_VAL_006_VAL_007_VAL_008_* | edc83072 | Pass (test) |
| VAL-008 | Net = gross − adjustments − deductions | Both | C | `CommodityValuationFigures` | CommodityMathTests.VAL_008_*, CommodityValuationTests.VAL_005_* | a761d0bb | Pass (test) |
| VAL-009 | Approved currency and precision | Both | C | `CommodityPriceVersion`, `CommodityMath`, `RepaymentReservationService`, `PostingReadiness` | CommodityValuationTests.VAL_009_*, CommodityMathTests.VAL_005_and_VAL_009_*, MixedRepaymentTests.MIX_019_*, PostingOrchestratorTests.CBS_016_* | edc83072, fb1ab654, ce4f7ac4 | Pass (test): NGN only, money to the kobo, half to even |
| VAL-010 | Valuation never reduces a loan; only the confirmed posting does | CRMS | C | `CommodityValuation`, `RepaymentReservation`, `LoanBalanceProjection` | CommodityValuationTests.VAL_010_*, MixedRepaymentTests.MX_D_and_MIX_R005_* | edc83072, fb1ab654 | Pass (test) |
| EWR-001 | Valid receipt verified | Both | C | `WarehouseReceiptVerification` | ReceiptVerificationTests.EWR_001_* | a3c9e4cd | Pass (test) |
| EWR-002 | Unknown receipt rejected | Both | C | `VerifyReceiptWithExchangeHandler` | ReceiptVerificationTests.EWR_002_* | a3c9e4cd | Pass (test): against a scripted exchange; no real adapter exists (E1) |
| EWR-003 | Wrong owner held | Both | C | `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_003_and_WR_002_* | a3c9e4cd | Pass (test) |
| EWR-004 | Cancelled receipt ineligible | Both | C | `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_004_and_WR_007_* | a3c9e4cd | Pass (test) |
| EWR-005 | Pledged receipt held | Both | C | `WarehouseReceiptVerification.Evaluate`, `WarehouseReceiptPledge` | ReceiptVerificationTests.EWR_005_and_WR_006_*, ReceiptPledgeTests.WR_006_a_receipt_is_pledged_by_one_* | a3c9e4cd, a761d0bb | Pass (test) |
| EWR-006 | Duplicate receipt: no duplicate quantity | Both | C | unique `ReceiptKey` | ReceiptVerificationTests.EWR_006_and_WR_008_*, CommodityRealDbTests.EWR_006_* | a3c9e4cd, a761d0bb | Built, needs TEST check: in memory the handler refuses it (test passes); the unique index only on real MySQL (check EWR) |
| EWR-007 | Declared 30 MT, accepted 28 MT: only 28 eligible | Both | C | `WarehouseReceiptVerification` | ReceiptVerificationTests.EWR_007_* | a3c9e4cd | Pass (test) |
| EWR-008 | Wrong commodity rejected | Both | C | `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_008_* | a3c9e4cd | Pass (test) |
| EWR-009 | Wrong grade rejected or repriced | Both | C | `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_009_* | a3c9e4cd | Pass (test) |
| EWR-010 | Exchange timeout: pending | Both | C | `VerifyReceiptWithExchangeHandler` | ReceiptVerificationTests.EWR_010_and_WR_010_* | a3c9e4cd | Pass (test) |
| EWR-011 | Duplicate webhook applied once | Both | C | `ReceiptStatusNotice` (unique source, event id), `RhshfWarehouseReceiptsController` | ReceiptVerificationTests.EWR_011_*, CommodityRealDbTests.EWR_011_* | 8894b18b, a3c9e4cd | Built, needs TEST check: applied once in memory (tests pass); the unique index only on real MySQL (check EWR) |
| EWR-012 | Out-of-order webhook reconciled | Both | C | `WarehouseReceiptVerification.ApplyNotice` | ReceiptVerificationTests.EWR_012_* | a3c9e4cd | Pass (test) |
| EWR-013 | Stale verification needs reverification | Both | C | `ReceiptVerificationFreshnessHours` | ReceiptVerificationTests.EWR_013_and_WR_009_* | a3c9e4cd | Pass (test) |
| EWR-014 | Missing price blocks valuation | Both | C | `CommodityPriceRules` | CommodityValuationTests.EWR_014_* | edc83072 | Pass (test) |
| EWR-015 | Expired price version rejected | Both | C | `CommodityPriceRules`, `CommodityPriceMaxAgeDays` | CommodityValuationTests.EWR_015_* | edc83072 | Pass (test) |
| EWR-016 | Different sale/offset prices give route values | Both | C | `CommodityValuation` | CommodityValuationTests.EWR_016_* | edc83072 | Pass (test): 20 MT × ₦400,000 and 10 MT × ₦420,000 |
| EWR-017 | 20 MT offset + 10 MT cash against 30 MT | Both | C | `CommodityValuation`, `CommodityQuantities` | CommodityValuationTests.EWR_017_* | edc83072 | Pass (test) |
| EWR-018 | Allocations above accepted quantity rejected | Both | C | `WarehouseReceiptVerification.ClaimForValuation` | CommodityValuationTests.EWR_018_* | edc83072 | Pass (test) |
| EWR-019 | Concurrent allocations: no over-allocation | Both | C | receipt concurrency token, unique `LiveGrainAllocationId` | CommodityValuationTests.EWR_019_*, CommodityRealDbTests.EWR_019_* | edc83072, a761d0bb | Built, needs TEST check: the in-memory concurrency token refuses the second save (test passes); real MySQL is check EWR |
| EWR-020 | Wrong facility rejected (no open loan for that FAC) | CRMS | C | `CommodityFacilityRules`, `RepaymentReservationService`, `PostingReadiness` | CommodityValuationTests.EWR_020_*, MixedRepaymentTests.MIX_017_*, PostingOrchestratorTests.CBS_003_* | edc83072, fb1ab654, ce4f7ac4 | Pass (test) |
| EWR-021 | Offset above the debt: whole instruction refused with the maximum; portal holds excess | Both | C | `RepaymentReservationService` (ExcessGrain cut-and-hold, M2) | CommodityValuationTests.EWR_021_*, ReservationTests.MX_XGRAIN_* | edc83072, fb1ab654 | Pass (test): under the agreed default (M2) the valued offset is cut to what the loan owes and the excess held; nothing posted |
| EWR-022 | Maker self-approval denied | Both | C | `CommodityRoles`, every two-person step | ReceiptVerificationTests.EWR_022_*, CommodityValuationTests.EWR_022_*, VAL_003_and_EWR_022_*, ReceiptPledgeTests.WR_006_* | a3c9e4cd, edc83072 | Pass (test): by user id, no SystemAdmin way round |
| EWR-023 | Cross-FAC access denied (FAC must own the case) | CRMS | C | `RequestCommodityValuationHandler`, `GetReceiptEligibilityHandler`, `RhshfMixedRepaymentController` | CommodityValuationTests.EWR_023_*, ReceiptPledgeTests.EWR_023_*, MixedRepaymentRequestTests.M1_* | edc83072, a761d0bb, 9c59edeb | Pass (test) |
| EWR-024 | Verification reversal keeps history | Both | C | `WarehouseReceiptVerificationEvent` (append-only) | ReceiptVerificationTests.EWR_024_* | a3c9e4cd | Pass (test) |
| EWR-025 | Historical reconciliation reconstructable | Both | C | `GetReceiptHistoryHandler` | ReceiptVerificationTests.EWR_025_* | a3c9e4cd | Pass (test) |
| DOD-01 | Exchange integrations assessed | Portal | — | `Assessment` | Review | — | Done (CRMSQA reply): #12 replies; no exchange offers a receipt interface (E1) |
| DOD-02 | Receipt authenticity verified | Both | C | `WarehouseReceiptVerification`, `IExchangeReceiptVerifier` | ReceiptVerificationTests.EWR_001_and_WR_001_*, WR_001_an_exchange_answer_with_the_facts_* | faa66328 | Partial: as WR-001; the CRMS half passes (test), the portal half is not evidenced |
| DOD-03 | Ownership and encumbrances checked | Both | C | `WarehouseReceiptVerification.Evaluate`, `WarehouseReceiptPledge`, `WarehouseReceiptVerification.Evaluate` | ReceiptVerificationTests.EWR_003_and_WR_002_*, EWR_001_and_WR_002_*, ReceiptPledgeTests.WR_006_*, ReceiptVerificationTests.EWR_005_and_WR_006_*, CommodityRealDbTests.WR_006_* | a3c9e4cd | Partial: as WR-002 (CRMS half passes, portal half not evidenced) and WR-006 (the unique live pledge needs check EWR) |
| DOD-04 | Accepted quantities authoritative | Both | C | `WarehouseReceiptVerification` | ReceiptVerificationTests.EWR_007_and_WR_004_and_ACC_REC_* | a3c9e4cd | Partial: as WR-004; the CRMS half passes (test), the portal half is not evidenced |
| DOD-05 | Prices versioned | Both | C | `CommodityPriceVersion`, `CommodityValuation` | CommodityValuationTests.EWR_015_and_VAL_003_*, VAL_003_* | edc83072 | Pass (test): as VAL-003; a price change is a new version approved by two FC officers |
| DOD-06 | Route-specific valuations accurate | Both | C | `CommodityPriceVersion.Route`, `CommodityValuation` | CommodityValuationTests.EWR_016_and_VAL_002_*, CommodityValuationTests.EWR_016_* | edc83072 | Pass (test): as VAL-002 and EWR-016 |
| DOD-07 | Partial settlement supported | Both | C | `CommodityValuation` per LR-007 allocation | CommodityValuationTests.EWR_017_and_QCONS_and_DOD_07_*, DOD_07_* | edc83072 | Pass (test): the route split itself is LR-007's |
| DOD-08 | Duplicate receipt use prevented | Both | C | see WR-008, EWR-006 | see EWR-006 | a3c9e4cd | Built, needs TEST check: see EWR-006 |
| DOD-09 | Concurrent allocations within accepted quantity | Both | C | see EWR-019 | see EWR-019 | edc83072 | Built, needs TEST check: see EWR-019 |
| DOD-10 | Maker-checker enforced | Both | C | `CommodityRoles` | see EWR-022, ReceiptVerificationTests.DOD_10_* | a3c9e4cd | Pass (test) |
| DOD-11 | Verification evidence immutable | Both | C | `EvidenceSha256`, append-only history | ReceiptVerificationTests.EWR_024_and_DOD_11_* | a3c9e4cd | Pass (test) |
| DOD-12 | Real-database tests pass | Both | C | `CommodityRealDbTests` | CommodityRealDbTests | a761d0bb | Built, needs TEST check: written, not run (no Docker here); check EWR repeats them on TEST |
| DOD-13 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| DOD-14 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-009 (#13): grain repayment approval and posting orchestration

Two approvals (decision R1): the portal approves the grain facts, the CRMS approves the money facts. The
CRMS checker approves or rejects, never changes the amount. Since LR-012, the CRMS stages come from the
approval matrix (grain offset: FC maker and FC checker by default).

Built on lr/grainpost as a change to the LR-007 flow, not a second model: the approval carries the money facts
(`GrainOffsetMoneyFacts`: amount, tonnes, reservation, externalId, e-WR verification and valuation fingerprints);
`GrainOffsetPostingGate` checks everything again just before `FinancialPostingOrchestrator.SubmitAsync`; the posting's
externalId is `CRMS-GO-{allocation id}`; REPAYMENT_CONFIRMED and REPAYMENT_REVERSED name the allocation; a reversed
offset's tonnes are released only by a ReversedGrainRelease approval. Tests: GrainRepaymentTests (in memory, simulator)
and three GrainOffsetRealDbTests (MySQL, not run here). TEST check GRAINPOST.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| GR-ELIG | Eligibility: batch, accepted quantity, e-WR, no lien, reservation, valuation, borrower, open facility, within debt, not already posted | Both | C | `GrainOffsetService` (intake), `GrainOffsetPostingGate`, `CommodityOffsetEvidence.RecheckForPostingAsync` | GrainRepaymentTests.GR_001_and_GR_MAKER_and_GR_ELIG_and_DOD_01_a_valid_grain_repayment_gives_one_proposal_carrying_its_money_facts, GrainRepaymentTests.GR_REVAL_and_GR_004_a_loan_settled_after_approval_holds_the_offset_and_nothing_is_posted, GrainRepaymentTests.GR_011_and_GR_L8_and_GR_REVAL_and_GR_002_a_receipt_verification_that_changes_after_approval_holds_the_posting_until_a_new_approval | 005e52f4, 4b78bfa4 | Partial: the CRMS half passes (eligibility at intake and again just before posting); the portal half is not evidenced |
| GR-PART | Partial batch: each allocation keeps its own ID, value, route and statuses | Both | C | `GrainAllocation`, `GrainQuantityLedger` | GrainRepaymentTests.GR_007_and_GR_026_and_GR_PART_and_DOD_02_and_DOD_03_a_30_MT_batch_split_20_offset_10_cash_settles_each_on_its_own_route | 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-SM | States: received, refused, awaiting approval, approved, sent, awaiting CBS approval, unknown, posted, reconciled, refused by CBS, hold, reversal | CRMS | C | `GrainRepaymentStates` (worked out, never stored), `GrainAllocation` transitions and audit | GrainRepaymentTests.GR_SM_the_LR_009_states_follow_the_allocation_from_proposal_to_reconciled, GrainRepaymentTests.GR_014_and_GR_CBS_a_posting_timeout_is_unknown_never_blindly_retried_and_keeps_the_allocation_reserved, GrainRepaymentTests.GR_018_a_confirmed_amount_different_from_the_approved_one_is_held_for_reconciliation_never_shown_as_reconciled | 005e52f4, 4b78bfa4 | Pass (test) |
| GR-MAKER | Stage A: maker prepares the proposal | CRMS | C | `GrainOffsetService.SendForApprovalAsync`, `GrainOffsetMoneyFacts` | GrainRepaymentTests.GR_001_and_GR_MAKER_and_GR_ELIG_and_DOD_01_a_valid_grain_repayment_gives_one_proposal_carrying_its_money_facts | 005e52f4, 4b78bfa4 | Pass (test) |
| GR-CHECKER | Stage B: different checker approves or rejects | CRMS | C | `ApprovalRequest`, `ApprovalMatrixVersion` (GrainOffset: FC maker, FC checker) | GrainRepaymentTests.GR_CHECKER_and_GR_010_and_DOD_04_and_GR_SEC_the_maker_cannot_approve_their_own_offset_and_no_administrator_bypasses_it, GrainRepaymentTests.GR_SM_the_LR_009_states_follow_the_allocation_from_proposal_to_reconciled, ApprovalMatrixTests.MC_027_grain_offset_money_facts_go_FC_maker_then_FC_checker | 21c60b24, 4b78bfa4 | Pass (test) |
| GR-REVAL | Stage C: revalidate loan, balance, approval version and cancellation just before posting | CRMS | C | `GrainOffsetPostingGate` (before `FinancialPostingOrchestrator.SubmitAsync`) | GrainRepaymentTests.GR_REVAL_and_GR_004_a_loan_settled_after_approval_holds_the_offset_and_nothing_is_posted, GrainRepaymentTests.GR_REVAL_and_MX_WINDOW_an_approved_offset_waits_out_the_nightly_debit_window_of_a_due_loan, GrainRepaymentTests.GR_REVAL_a_loan_wide_reconciliation_hold_keeps_an_approved_offset_waiting, GrainRepaymentTests.GR_009_and_GR_CAP_an_offset_the_loan_can_no_longer_take_when_it_is_posted_is_held_never_posted_above_what_is_owed, GrainRepaymentTests.GR_READINESS_the_posting_readiness_names_every_check_and_moves_nothing | 005e52f4, 4b78bfa4 | Pass (test) |
| GR-CAP | O ≤ min(N, L); excess never posted silently | Both | C | `RepaymentReservationService`, `GrainOffsetPostingGate` (CAP), `PostingReadiness.AgainstLoan` | GrainRepaymentTests.GR_009_and_GR_CAP_an_offset_the_loan_can_no_longer_take_when_it_is_posted_is_held_never_posted_above_what_is_owed, ReservationTests.MX_XGRAIN_*, PostingOrchestratorTests.CBS_R006_a_repayment_above_what_the_loan_owes_is_stopped_before_core_banking_could_make_it_overpaid | 6aaa55e5, fb1ab654, ce4f7ac4, 005e52f4 | Partial: the CRMS half passes (cap at reservation and again against the live outstanding just before posting); the portal's handling of the excess is not evidenced |
| GR-INSTR | Durable instruction before the call; same identity on every retry | CRMS | C | `FinancialPostingInstruction` (externalId `CRMS-GO-{allocation id}` from `GrainAllocation.PostingExternalId`, stored before the call) | GrainRepaymentTests.GR_INSTR_and_GR_015_and_DOD_05_an_approved_offset_posts_once_as_a_GMP_offset_repayment_under_its_allocation_externalId_and_reconciles, GrainRepaymentTests.GR_IDEM_the_allocation_externalId_is_fixed_valid_and_maps_back_to_its_allocation, GrainRepaymentTests.GR_019_and_GR_IDEM_a_worker_cut_off_after_raising_the_posting_is_recovered_by_the_next_one_without_a_second_posting | 005e52f4, 4b78bfa4 | Built, needs TEST check: proven against the simulator; core banking accepting the `CRMS-GO-` externalId and refusing a repeat is check GRAINPOST |
| GR-CBS | Timeout: unknown, read back by allocation ID, never a second instruction, allocation not released | CRMS | C | `FinancialPostingOrchestrator.ResolveAsync`, `GrainOffsetService.FollowPostingAsync` | GrainRepaymentTests.GR_014_and_GR_CBS_a_posting_timeout_is_unknown_never_blindly_retried_and_keeps_the_allocation_reserved, GrainRepaymentTests.GR_029_and_GR_CBS_core_banking_unreadable_before_posting_assumes_nothing_and_posts_nothing | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator; check GRAINPOST |
| GR-IDEM | One posting per allocation; DB constraints; restart and out-of-order safe | CRMS | C | `FinancialPostingInstruction` unique source and key, `GrainAllocation.PostingInstructionId` unique, `RepaymentReservation` one per source | GrainRepaymentTests.GR_013_and_DOD_11_two_workers_posting_the_same_approved_offset_at_once_give_one_effective_posting, GrainRepaymentTests.GR_019_and_GR_IDEM_a_worker_cut_off_after_raising_the_posting_is_recovered_by_the_next_one_without_a_second_posting, GrainOffsetRealDbTests.GR_013_and_GR_IDEM_and_DOD_11_and_DOD_12_two_workers_posting_one_approved_offset_at_once_give_one_posting_and_one_audit | 4b78bfa4 | Built, needs TEST check: in-memory tests pass; the RealDb tests need Docker (not run); check GRAINPOST |
| GR-L5 | Confirmed posting read back with its split; projection updated once | CRMS | C | `ReconcileAsync` (mirror) | GrainRepaymentTests.GR_016_and_GR_021_and_GR_L5_and_DOD_07_a_confirmed_offset_is_one_subledger_event_and_one_REPAYMENT_CONFIRMED_however_often_it_is_read, PostingOrchestratorTests.CBS_010_a_confirmed_posting_is_mirrored_once_as_the_right_financial_event | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator; check GRAINPOST |
| GR-L7 | Allocation settled only on reconciliation; rejection or reversal never auto-releases | Both | C | `GrainOffsetService` (FollowPostingAsync, ReleaseReversedTonnesAsync), `ApprovalActionType.ReversedGrainRelease` | GrainRepaymentTests.GR_CANCEL_and_GR_L7_an_approved_offset_cancelled_before_posting_releases_its_reservation_and_its_approval_never_posts, GrainRepaymentTests.GR_CANCEL_a_portal_cancellation_that_races_the_raising_of_the_posting_leaves_nothing_that_is_ever_sent, GrainRepaymentTests.GR_L7_reversed_grain_is_never_reallocated_without_its_own_two_person_approval, GrainRepaymentTests.GR_017_a_posting_core_banking_rejects_credits_nothing_frees_the_room_and_keeps_the_tonnes_held | 005e52f4, 4b78bfa4 | Partial: the CRMS half passes, including a cancellation that races the raising of the posting (the orchestrator stops, before sending, any posting whose reservation was let go); the portal half is not evidenced |
| GR-L8 | Material verification change blocks posting (portal rechecks before sending) | Portal | C | `GrainOffsetPostingGate` (EWR_EVIDENCE, MONEY_FACTS), `CommodityOffsetEvidence.RecheckForPostingAsync` | GrainRepaymentTests.GR_011_and_GR_L8_and_GR_REVAL_and_GR_002_a_receipt_verification_that_changes_after_approval_holds_the_posting_until_a_new_approval, GrainRepaymentTests.GR_L8_and_GR_002_a_receipt_pledged_after_approval_stops_the_posting, GrainRepaymentTests.GR_L8_and_GR_SEC_a_held_gmp_offset_cannot_be_posted_as_a_mixed_component_with_its_unused_approval | 005e52f4, 4b78bfa4 | Partial: the CRMS now rechecks the e-WR and valuation itself just before posting, and a held GMP offset cannot be posted around that check as a mixed component (MixedRepaymentCoordinator refuses a reservation a GMP allocation owns) (tests pass); the portal's own recheck is not evidenced |
| GR-SEC | Checker cannot change the amount; posting cannot exceed it; no admin bypass | CRMS | C | `IApprovalGate`, `GrainOffsetMoneyFacts`, `PostingReadiness` | GrainRepaymentTests.GR_CHECKER_and_GR_010_and_DOD_04_and_GR_SEC_the_maker_cannot_approve_their_own_offset_and_no_administrator_bypasses_it, GrainRepaymentTests.GR_011_and_GR_L8_and_GR_REVAL_and_GR_002_a_receipt_verification_that_changes_after_approval_holds_the_posting_until_a_new_approval, ApprovalEngineTests.MC_010_and_SOD_009_amount_changed_after_approval_voids_the_approval, PostingOrchestratorTests.CBS_005_and_CBS_R006_a_posting_above_the_approved_amount_is_blocked, GrainRepaymentTests.GR_L8_and_GR_SEC_a_held_gmp_offset_cannot_be_posted_as_a_mixed_component_with_its_unused_approval | 21c60b24, ce4f7ac4, 4b78bfa4 | Pass (test): a GMP offset's approval is used only by its own FT-003 posting, never by a mixed FT-004 component |
| GR-EXC | Exceptions never hidden behind a success status | CRMS | C | `GmpPostingGateBlocked` (quantity scoped, excluded from `ClearsItself`) | GrainRepaymentTests.GR_EXC_the_check_before_posting_hold_is_never_cleared_by_the_nightly_read_back_and_never_shown_as_success | 005e52f4, 4b78bfa4 | Pass (test) |
| GR-RESOLVE | Unknown outcomes: job settles most; officer records, second person confirms | CRMS | C | `ResolveAsync`, `ResolveUnknownAsNotPostedAsync` | GrainRepaymentTests.GR_RESOLVE_and_DOD_06_an_unknown_outcome_core_banking_did_apply_is_settled_by_the_read_back_job_without_a_second_send, PostingOrchestratorTests.CBS_008_and_CBS_R008_an_unknown_outcome_is_never_resent_and_two_people_resolve_it_then_a_retry_keeps_the_reference | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator; check GRAINPOST |
| GR-001 | Valid grain repayment gives a correct proposal | CRMS | C | `GrainOffsetService.SendForApprovalAsync` | GrainRepaymentTests.GR_001_and_GR_MAKER_and_GR_ELIG_and_DOD_01_a_valid_grain_repayment_gives_one_proposal_carrying_its_money_facts | 4b78bfa4 | Pass (test) |
| GR-002 | Invalid warehouse receipt blocked | Portal | C | `CommodityOffsetEvidence` (at approval and before posting) | GrainRepaymentTests.GR_011_and_GR_L8_and_GR_REVAL_and_GR_002_a_receipt_verification_that_changes_after_approval_holds_the_posting_until_a_new_approval, GrainRepaymentTests.GR_L8_and_GR_002_a_receipt_pledged_after_approval_stops_the_posting | 4b78bfa4 | Partial: the CRMS blocks it while CommodityValuationEnabled is on (tests pass); the portal half is not evidenced |
| GR-003 | Wrong borrower blocked | CRMS | C | `GrainOffsetService` (intake), `GrainOffsetPostingGate` (FACILITY) | GrainRepaymentTests.GR_003_and_GR_024_and_DOD_10_an_offset_whose_loan_is_found_to_be_another_FACs_before_posting_is_held_and_never_posted, PostingOrchestratorTests.CBS_004_and_CBS_R004_a_posting_naming_another_borrower_is_blocked | ce4f7ac4, 4b78bfa4 | Pass (test) |
| GR-004 | Wrong facility blocked | CRMS | C | `GrainOffsetService` (intake), `GrainOffsetPostingGate` (FACILITY) | GrainRepaymentTests.GR_004_wrong_facility_is_refused_at_intake, GrainRepaymentTests.GR_REVAL_and_GR_004_a_loan_settled_after_approval_holds_the_offset_and_nothing_is_posted | 4b78bfa4 | Pass (test) |
| GR-005 | Accepted quantity mismatch blocked | Portal | C | `GrainOffsetService` (QuantityConflict hold) | GrainRepaymentTests.GR_005_and_GR_006_and_GR_008_CRMS_half_a_quantity_mismatch_an_unapproved_price_and_a_cash_offset_conflict_are_refused_or_held | 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-006 | Unapproved price blocked | Portal | C | `GrainOffsetService` (UnapprovedPrice hold) | GrainRepaymentTests.GR_005_and_GR_006_and_GR_008_CRMS_half_a_quantity_mismatch_an_unapproved_price_and_a_cash_offset_conflict_are_refused_or_held | 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-007 | Partial batch offset quantity correct | Portal | C | `GrainQuantityLedger` | GrainRepaymentTests.GR_007_and_GR_026_and_GR_PART_and_DOD_02_and_DOD_03_a_30_MT_batch_split_20_offset_10_cash_settles_each_on_its_own_route | 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-008 | Cash/offset conflict refused | Portal | C | `GrainQuantityLedger` (exclusivity) | GrainRepaymentTests.GR_005_and_GR_006_and_GR_008_CRMS_half_a_quantity_mismatch_an_unapproved_price_and_a_cash_offset_conflict_are_refused_or_held | 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-009 | Offset above debt refused with the maximum | CRMS | C | `RepaymentReservationService`, `GrainOffsetPostingGate` (CAP) | GrainRepaymentTests.GR_009_and_GR_CAP_an_offset_the_loan_can_no_longer_take_when_it_is_posted_is_held_never_posted_above_what_is_owed | 4b78bfa4 | Pass (test) |
| GR-010 | Maker self-approval denied | CRMS | C | `ApprovalRequest`, `ApprovalMatrixVersion` (GrainOffset: FC maker, FC checker) | GrainRepaymentTests.GR_CHECKER_and_GR_010_and_DOD_04_and_GR_SEC_the_maker_cannot_approve_their_own_offset_and_no_administrator_bypasses_it, ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission | 21c60b24, 4b78bfa4 | Pass (test) |
| GR-011 | Checker changes amount: new approval needed | CRMS | C | `GrainOffsetMoneyFacts` (signed on the approval), `GrainAllocation.RenewApproval`, `IApprovalGate` | GrainRepaymentTests.GR_011_and_GR_L8_and_GR_REVAL_and_GR_002_a_receipt_verification_that_changes_after_approval_holds_the_posting_until_a_new_approval, ApprovalEngineTests.MC_010_and_SOD_009_amount_changed_after_approval_voids_the_approval | 21c60b24, 005e52f4, 4b78bfa4 | Pass (test) |
| GR-012 | Duplicate proposal: no duplicate obligation | CRMS | C | approval key `GRAIN:{allocation id}`, unique source and reservation | GrainRepaymentTests.GR_012_a_duplicate_proposal_or_message_creates_no_second_economic_obligation, GrainOffsetRealDbTests.GR_012_and_DOD_12_the_same_offset_sent_for_approval_by_two_people_at_once_is_one_approval | 4b78bfa4 | Built, needs TEST check: in-memory test passes; the RealDb test needs Docker (not run) |
| GR-013 | Concurrent posting: one effective posting | CRMS | C | unique source, externalId and `PostingInstructionId`; allocation `Version` token | GrainRepaymentTests.GR_013_and_DOD_11_two_workers_posting_the_same_approved_offset_at_once_give_one_effective_posting, GrainOffsetRealDbTests.GR_013_and_GR_IDEM_and_DOD_11_and_DOD_12_two_workers_posting_one_approved_offset_at_once_give_one_posting_and_one_audit | 4b78bfa4 | Built, needs TEST check: in-memory test passes; the RealDb test needs Docker (not run) |
| GR-014 | Posting timeout: unknown, no blind retry | CRMS | C | `FinancialPostingOrchestrator` | GrainRepaymentTests.GR_014_and_GR_CBS_a_posting_timeout_is_unknown_never_blindly_retried_and_keeps_the_allocation_reserved | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator; check GRAINPOST |
| GR-015 | Core banking success starts reconciliation | CRMS | C | FT-003 in `FinancialPostingOrchestrator` | GrainRepaymentTests.GR_INSTR_and_GR_015_and_DOD_05_an_approved_offset_posts_once_as_a_GMP_offset_repayment_under_its_allocation_externalId_and_reconciles, PostingTransactionTypeTests.FT_003_and_CBS_025_a_grain_offset_posts_with_the_gmp_payment_type_and_reconciles | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator; checks O and GRAINPOST |
| GR-016 | Duplicate success callback applied once | Both | C | `ServicingPortalEventWriter` (dedup key per transaction), `GrainAllocation.Posted` (once) | GrainRepaymentTests.GR_016_and_GR_021_and_GR_L5_and_DOD_07_a_confirmed_offset_is_one_subledger_event_and_one_REPAYMENT_CONFIRMED_however_often_it_is_read | 4b78bfa4 | Partial: the CRMS half passes (simulator); the portal's own dedup is not evidenced |
| GR-017 | Posting rejected: nothing credited | CRMS | C | `FineractPostingMapper.Classify`, `ResolveAsync`, `GrainOffsetService.FollowPostingAsync` | GrainRepaymentTests.GR_017_a_posting_core_banking_rejects_credits_nothing_frees_the_room_and_keeps_the_tonnes_held, PostingOrchestratorTests.CBS_009_core_banking_rejects_the_posting_and_no_repayment_is_confirmed | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator; check GRAINPOST step 5 |
| GR-018 | Wrong confirmed amount: hold | CRMS | C | `ResolveAsync`, `ReconcileAsync`, `GmpPaymentOffsetMismatch` | GrainRepaymentTests.GR_018_a_confirmed_amount_different_from_the_approved_one_is_held_for_reconciliation_never_shown_as_reconciled | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator (core banking cannot be made to post a different amount on TEST on purpose) |
| GR-019 | Worker restart: safe recovery | CRMS | C | allocation-derived externalId and executionKey, `SubmitAsync` finding the source | GrainRepaymentTests.GR_019_and_GR_IDEM_a_worker_cut_off_after_raising_the_posting_is_recovered_by_the_next_one_without_a_second_posting, GrainOffsetRealDbTests.GR_019_and_DOD_12_an_instruction_raised_before_a_restart_is_picked_up_never_raised_again | 4b78bfa4 | Built, needs TEST check: in-memory test passes; the RealDb test needs Docker (not run) |
| GR-020 | Out-of-order callback: no stale overwrite (per-family counts) | Both | C | `ServicingPortalEvent` family versions; allocation moves forward only | GrainRepaymentTests.GR_022_and_GR_023_and_GR_020_and_DOD_09_a_reversal_keeps_the_original_is_never_doubled_and_an_old_update_never_overwrites_it | 4b78bfa4 | Partial: the CRMS half passes; the portal's ordering is not evidenced |
| GR-021 | Confirmed posting: one subledger event | CRMS | C | `ReconcileAsync` (mirror) | GrainRepaymentTests.GR_016_and_GR_021_and_GR_L5_and_DOD_07_a_confirmed_offset_is_one_subledger_event_and_one_REPAYMENT_CONFIRMED_however_often_it_is_read | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator; no TxnReadbackRealDbTests exist |
| GR-022 | Reversal keeps the original | CRMS | C | grain reversal (`RaiseReversalAsync`, FT-RepaymentReversal through the orchestrator) | GrainRepaymentTests.GR_022_and_GR_023_and_GR_020_and_DOD_09_a_reversal_keeps_the_original_is_never_doubled_and_an_old_update_never_overwrites_it, GrainOffsetTests.GMP_017_and_CL_E_an_approved_reversal_is_compensated_in_core_banking_and_the_grain_is_held_never_reallocated | 4b78bfa4 | Built, needs TEST check: simulator; check GRAINPOST step 7. The general reversal workflow (LR-014) is built: CorrectionChannelTests.REV_013_* |
| GR-023 | Duplicate reversal refused | CRMS | C | `SubmitAsync` (one reversal per transaction), `GrainAllocation` | GrainRepaymentTests.GR_022_and_GR_023_and_GR_020_and_DOD_09_a_reversal_keeps_the_original_is_never_doubled_and_an_old_update_never_overwrites_it, GrainOffsetTests.GMP_018_a_second_reversal_of_the_same_offset_is_refused | 4b78bfa4 | Built, needs TEST check: simulator (core banking's undo has no double-reverse guard; the CRMS's is the only one) |
| GR-024 | Cross-FAC access denied | Both | C | `GrainOffsetService` (intake), `GrainOffsetPostingGate` (FACILITY), `GetPortalGrainAllocationHandler`, `ApprovalEngine` | GrainRepaymentTests.GR_003_and_GR_024_and_DOD_10_an_offset_whose_loan_is_found_to_be_another_FACs_before_posting_is_held_and_never_posted, GrainOffsetTests.GMP_020_another_FAC_cannot_read_an_allocation_or_a_batch, ApprovalEngineTests.MC_021_and_DOD_10_cross_programme_access_is_denied | 21c60b24, 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-025 | Full audit reconstruction | Both | C | `GetGrainRepaymentHistoryHandler`, `GET api/crms/grain-allocations/{id}/history` | GrainRepaymentTests.GR_025_the_whole_grain_repayment_can_be_reconstructed_from_its_records | 005e52f4, 4b78bfa4, 4a07b9ac | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-026 | 30 MT split 20/10, independent routes | Portal | C | `GrainQuantityLedger`, `GrainAllocation` | GrainRepaymentTests.GR_007_and_GR_026_and_GR_PART_and_DOD_02_and_DOD_03_a_30_MT_batch_split_20_offset_10_cash_settles_each_on_its_own_route | 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-027 | Partial posting failure: no competing settlement | Both | C | `GrainOffsetService` (PostingRejected holds the tonnes) | GrainRepaymentTests.GR_027_a_partial_posting_failure_leaves_no_duplicate_or_competing_settlement_of_the_failed_tonnes | 4b78bfa4 | Partial: the CRMS half passes (simulator); the portal half is not evidenced |
| GR-028 | Portal shows the correct confirmed state | Both | C | `GrainRepaymentEventEnricher` (REPAYMENT_CONFIRMED / REPAYMENT_REVERSED name the allocation) | GrainRepaymentTests.GR_028_and_DOD_02_the_portal_hears_REPAYMENT_CONFIRMED_naming_the_allocation_only_once_core_banking_holds_it | 005e52f4, 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| GR-029 | Core banking unavailable: no assumed repayment | CRMS | C | `GrainOffsetPostingGate` (CORE_BANKING), `FinancialPostingOrchestrator`, `LoanServicingSync` | GrainRepaymentTests.GR_029_and_GR_CBS_core_banking_unreadable_before_posting_assumes_nothing_and_posts_nothing, Lr006ContractTests.INT_017_Core_banking_unavailable_assumes_no_success_and_sends_no_figures | f2a96c9, 4b78bfa4 | Pass (test) |
| GR-030 | Historical balance reconciliation, no unexplained difference | Both | C | `NightlyRecon`, `GrainOffsetService.ReconcileBatchAsync` | GrainRepaymentTests.GR_030_and_DOD_08_after_offsets_and_a_reversal_the_loan_and_the_batch_reconcile_with_no_unexplained_difference | 4b78bfa4 | Partial: the CRMS half passes (simulator); the portal half is not evidenced |
| DOD-01 | Eligibility authoritative | Both | C | as GR-ELIG | as GR-ELIG | 005e52f4, 4b78bfa4 | Partial: as GR-ELIG |
| DOD-02 | Partial settlement preserved | Both | C | as GR-PART | GrainRepaymentTests.GR_007_and_GR_026_and_GR_PART_and_DOD_02_and_DOD_03_a_30_MT_batch_split_20_offset_10_cash_settles_each_on_its_own_route | 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| DOD-03 | Cash and offset exclusive by quantity | Both | C | `GrainQuantityLedger` | GrainRepaymentTests.GR_007_and_GR_026_and_GR_PART_and_DOD_02_and_DOD_03_a_30_MT_batch_split_20_offset_10_cash_settles_each_on_its_own_route, GrainRepaymentTests.GR_027_a_partial_posting_failure_leaves_no_duplicate_or_competing_settlement_of_the_failed_tonnes | 4b78bfa4 | Partial: the CRMS half passes; the portal half is not evidenced |
| DOD-04 | Maker-checker enforced | CRMS | C | `ApprovalRequest`, `ApprovalMatrixVersion` (GrainOffset and ReversedGrainRelease: FC maker, FC checker) | GrainRepaymentTests.GR_CHECKER_and_GR_010_and_DOD_04_and_GR_SEC_the_maker_cannot_approve_their_own_offset_and_no_administrator_bypasses_it, GrainRepaymentTests.GR_L7_reversed_grain_is_never_reallocated_without_its_own_two_person_approval | 21c60b24, 4b78bfa4 | Pass (test) |
| DOD-05 | Posting instructions idempotent | CRMS | C | `FinancialPostingInstruction` unique indexes, allocation-derived externalId | GrainRepaymentTests.GR_INSTR_and_GR_015_and_DOD_05_an_approved_offset_posts_once_as_a_GMP_offset_repayment_under_its_allocation_externalId_and_reconciles, PostingOrchestratorTests.CBS_006_and_CBS_R007_the_same_instruction_twice_gives_one_effective_posting | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: in memory (real MySQL is check L and GRAINPOST) |
| DOD-06 | Unknown outcomes reconciled safely | CRMS | C | `ResolveAsync` | GrainRepaymentTests.GR_RESOLVE_and_DOD_06_an_unknown_outcome_core_banking_did_apply_is_settled_by_the_read_back_job_without_a_second_send, GrainRepaymentTests.GR_014_and_GR_CBS_a_posting_timeout_is_unknown_never_blindly_retried_and_keeps_the_allocation_reserved | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator |
| DOD-07 | Confirmed postings update the subledger once | CRMS | C | `ReconcileAsync` (mirror) | GrainRepaymentTests.GR_016_and_GR_021_and_GR_L5_and_DOD_07_a_confirmed_offset_is_one_subledger_event_and_one_REPAYMENT_CONFIRMED_however_often_it_is_read | ce4f7ac4, 4b78bfa4 | Built, needs TEST check: simulator |
| DOD-08 | Core banking balances reconcile | CRMS | C | `NightlyRecon` | GrainRepaymentTests.GR_030_and_DOD_08_after_offsets_and_a_reversal_the_loan_and_the_batch_reconcile_with_no_unexplained_difference, GrainOffsetTests.GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles | 4b78bfa4 | Built, needs TEST check: simulator; check GRAINPOST |
| DOD-09 | Reversals keep history | CRMS | C | grain reversal, append-only audits | GrainRepaymentTests.GR_022_and_GR_023_and_GR_020_and_DOD_09_a_reversal_keeps_the_original_is_never_doubled_and_an_old_update_never_overwrites_it | 4b78bfa4 | Built, needs TEST check: simulator; the general reversal workflow (LR-014) is built |
| DOD-10 | Cross-FAC access denied | CRMS | C | as GR-024 | GrainRepaymentTests.GR_003_and_GR_024_and_DOD_10_an_offset_whose_loan_is_found_to_be_another_FACs_before_posting_is_held_and_never_posted, ApprovalEngineTests.MC_021_and_DOD_10_cross_programme_access_is_denied | 21c60b24, 4b78bfa4 | Pass (test) for the CRMS; the portal half as GR-024 |
| DOD-11 | Concurrency tests pass | CRMS | C | as GR-013 | GrainRepaymentTests.GR_013_and_DOD_11_two_workers_posting_the_same_approved_offset_at_once_give_one_effective_posting, GrainOffsetRealDbTests.GR_013_and_GR_IDEM_and_DOD_11_and_DOD_12_two_workers_posting_one_approved_offset_at_once_give_one_posting_and_one_audit | 4b78bfa4 | Built, needs TEST check: in-memory test passes; the RealDb test needs Docker (not run) |
| DOD-12 | Real-database tests pass | CRMS | C | `GrainOffsetRealDbTests` (GR_013, GR_012, GR_019) | GrainOffsetRealDbTests.GR_013_and_GR_IDEM_and_DOD_11_and_DOD_12_two_workers_posting_one_approved_offset_at_once_give_one_posting_and_one_audit, GrainOffsetRealDbTests.GR_012_and_DOD_12_the_same_offset_sent_for_approval_by_two_people_at_once_is_one_approval, GrainOffsetRealDbTests.GR_019_and_DOD_12_an_instruction_raised_before_a_restart_is_picked_up_never_raised_again | 4b78bfa4 | Built, needs TEST check: written, not run (no Docker); check GRAINPOST |
| DOD-13 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| DOD-14 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-010 (#14): cash repayment and bank reconciliation

Every CRMS-booked loan is already repaid from the borrower's own BOA account: core banking's nightly
standing-instruction debit (all or nothing; failures in `GET /standinginstructionrunhistory`). The main
route is therefore reading and reconciling what core banking collected. The collection-account route
(channels A and F) is built behind its own switch and used only if BOA collects into its own accounts.
Section 19 of the issue had no tests; CT-01 to CT-15 are the list the CRMS proposed on #14.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| CH-A | Channel A: transfer to a BOA collection account | CRMS | C | `CollectionRouteService`, `CashStatementLine`, `CashCollectionAccount` | CollectionRouteTests.CH_A_and_CH_F_a_transfer_into_the_collection_account_is_imported_matched_approved_by_two_posted_once_and_reconciled | 8d9158a6, 2fabbe45, e1df0189 | Built, needs TEST check: imported, matched, reserved, approved by two, posted and reconciled against the simulator (test passes); a real BOA statement and the sandbox posting are TEST's. Off until CashCollectionAccountRoute and the bank's setting are on |
| CH-B | Channel B: virtual account (credits the borrower's account; nightly debit collects) | BOA | C | `CashCollectionAccount` (VirtualAccount), `CollectionRouteService` | CollectionRouteTests.CH_B_a_payment_into_a_facilitys_approved_virtual_account_matches_that_facility_first, CollectionRouteTests.CS_MATCH_and_DOD_03_* | 8d9158a6, 2fabbe45, e1df0189 | Partial: a two-person-approved virtual account under a collection account matches its loan first (tests pass); BOA has not set up virtual accounts, and one that credits the borrower's own account is read as CH-E |
| CH-C | Channel C: branch deposit into the borrower's account | CRMS | C | `LoanServicingSync` (teller channel read back) | LoanServicingSyncTests.Channels_tell_standing_instruction_teller_and_grain_apart | 4d21518 | Built, needs TEST check: check V (a teller deposit is read back as its own channel against the simulator) |
| CH-D | Channel D: payment gateway (none exists; not proposed) | BOA | — | `BOA` | Sign-off | — | Not started |
| CH-E | Channel E: debit from the borrower's own account (main route) | CRMS | C | `LoanServicingSync` (standing-instruction run history and loan transactions read back) | LoanServicingSyncTests.Channels_tell_standing_instruction_teller_and_grain_apart, LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance | 4d21518 | Built, needs TEST check: check V (tests pass against the simulator; only the sandbox shows the real run history) |
| CH-F | Channel F: bank statement import, never auto-confirming | CRMS | C | `CollectionRouteService.ImportAsync`, `CashStatementParsers` (CSV, MT940), `CashStatementImport` | CollectionRouteTests.CH_A_and_CH_F_*, CashStatementTests.CH_F_* | 8d9158a6, 2fabbe45, e1df0189, f866a0cc | Built, needs TEST check: CSV and MT940 read, file fingerprinted, nothing confirmed by import (tests pass); a real BOA statement file is TEST's |
| CS-STATUS | Status model: bank-confirmed, matched, posted, reconciled, suspense, unknown, reversed kept distinct | CRMS | C | `CashPaymentStages`, `CashLineStatus`, `CashReconciliationState` | CashStatementTests.CS_STATUS_the_payment_stage_keeps_bank_confirmed_posted_and_reconciled_apart, CollectionRouteTests.CS_STATUS_bank_confirmed_matched_pending_posted_and_reconciled_stay_distinct | 8d9158a6, 2fabbe45, e1df0189, f866a0cc | Pass (test) |
| CS-MATCH | Match by facility reference, payer account, then two-person manual; never name, amount or narration | CRMS | C | `CollectionRouteService.DecideMatchAsync` (virtual account, payment reference, payer account), manual match (ManualCollectionMatch) | CollectionRouteTests.CS_MATCH_and_DOD_03_*, CollectionRouteTests.CS_MATCH_two_loans_at_the_strongest_level_that_matched_are_ambiguous_and_held_in_suspense, CashStatementTests.CS_MATCH_* | 8d9158a6, 2fabbe45, e1df0189 | Pass (test) |
| CS-VERIFY | Verified by bank, approved account, positive, currency, not consumed, not disputed | CRMS | C | `CollectionRouteService` (approved active account, currency, eligibility), `CashStatementParsers`, `RepaymentReservationService` (not consumed) | CollectionRouteTests.CS_VERIFY_only_an_approved_accounts_statement_is_read_credits_in_another_currency_wait_and_debits_are_not_repayments, CashStatementTests.CS_VERIFY_* | 8d9158a6, 2fabbe45, e1df0189 | Pass (test) |
| CS-ALLOC | Confirmed = allocated + unapplied, per transaction and currency (PM invariant) | CRMS | C | `CashStatementLine` (Applied + Unapplied), `RepaymentReservation` (requested, reserved, cut), REPAYMENT_RESERVED | CashStatementTests.CS_ALLOC_*, CollectionRouteTests.CT_06_and_CS_OVER_and_CS_ALLOC_*, CashPortalEventTests.CS_ALLOC_and_PT_CASH_*, CashRepaymentSimTests.DOD_05_and_CS_ALLOC_* | 8d9158a6, 2fabbe45, e1df0189, f866a0cc, c4628fa9 | Pass (test) |
| CS-PARTIAL | Partial repayment keeps unpaid obligations; never marks settled | CRMS | C | `RepaymentReservationService`, `LoanServicingSync`, `CollectionRouteService` | MixedRepaymentTests.MIX_004_*, CollectionRouteTests.CS_PARTIAL_*, CashRepaymentSimTests.CT_03_and_CS_PARTIAL_* | fb1ab654, e1df0189, f866a0cc | Built, needs TEST check: a partial collection receipt or core banking repayment leaves the rest owing and the loan active (tests pass against the simulator) |
| CS-OVER | Excess follows BOA policy; no negative balance; no silent fees | CRMS | C | `MixedRepaymentCoordinator` (Overpaid), `ExcessValueService`, collection-route excess held in `CashSuspenseItem` (Excess, BOA Dec 4) | FinalSettlementTests.MX_OVERPAID_*, ReservationTests.MIX_023_*, CollectionRouteTests.CT_06_and_CS_OVER_and_CS_ALLOC_* | fb1ab654, 8d9158a6, 2fabbe45, e1df0189 | Built, needs TEST check: on the collection route only what the loan owes is posted and the rest held in suspense, never a negative balance or a fee (tests pass against the simulator) |
| CS-SUSP | Suspense queue for unidentified, ambiguous or disputed money; never posted by the CRMS without two people | CRMS | C | `CashSuspenseItem` (append-only steps), `CollectionRouteService` (manual match, suspense allocation, release), staff Cash suspense screen | CollectionRouteTests.CT_08_and_CS_SUSP_and_DOD_07_*, CollectionRouteTests.CS_SUSP_*, CashStatementTests.CS_SUSP_* | 8d9158a6, 2fabbe45, e1df0189, f866a0cc, 2e7f5371 | Pass (test) |
| CS-RECON3 | Three-way reconciliation: account debit or bank credit, loan posting, CRMS record | CRMS | C | `ServicingReconciliationRun` (account debit), `CashReconciliationService` (bank credit, posting, CRMS record), Cash* exception types | ServicingReconciliationFixesTests.A_nightly_debit_with_no_loan_repayment_in_core_banking_is_held, ServicingReconciliationFixesTests.A_nightly_debit_that_reached_the_loan_raises_nothing, CollectionRouteTests.CS_RECON3_*, CollectionRouteTests.CH_A_and_CH_F_* | 4343339, 8d9158a6, 2fabbe45, e1df0189 | Built, needs TEST check: all three legs pass against the simulator, and the cash differences never clear on the nightly read-back (test runs a reconcile pass after raising one); the sandbox mirror is TEST's |
| CS-REV | Reversals and chargebacks reference the original and compensate | CRMS | D | `CollectionRouteService.RequestReversalAsync` (Reversal, four stages, FT-007 against the original) | CollectionRouteTests.CS_REV_and_DOD_09_a_chargeback_is_never_reversed_by_itself_and_is_reversed_through_all_four_approvals_keeping_the_original, CollectionRouteTests.CS_REV_a_bank_return_stops_a_suspense_allocation_and_a_receipt_still_waiting_for_their_approvals, CollectionRouteTests.CS_REV_a_suspense_allocation_posted_before_the_bank_returned_the_credit_is_reported_not_reconciled, CashPortalAndMixedSourceTests.CS_REV_and_MIX_a_mixed_cash_component_the_bank_returned_before_it_was_posted_is_let_go_and_never_posted | 8d9158a6, 2fabbe45, e1df0189, 4a155b23 | Built, needs TEST check: a bank return reverses nothing by itself; a receipt's own posting is reversed through the four-stage approval (Wave C); since LR-014 a suspense allocation or mixed posting confirmed before the return is reversed through the correction workflow naming its CashReversalMismatch, which then clears (CorrectionChannelTests.CS_REV_and_DOD_09_*, simulator; check REV) |
| CS-IDEM | Unique bank reference, per-facility protection, restart and replay safe | CRMS | C | `CashStatementLine` unique (bank, account, reference, value date, amount), `CashStatementImport` unique fingerprint, `RepaymentReservation.StatementLineId` unique, orchestrator source dedupe | CollectionRouteTests.CT_07_and_CS_IDEM_and_DOD_04_*, CollectionRouteRealDbTests.CS_IDEM_and_DOD_12_* | 8d9158a6, 2fabbe45, e1df0189, f866a0cc | Built, needs TEST check: in-memory tests pass; the real-MySQL tests are written and skip without CRMS_REALDB_TESTS (Docker is not run here) |
| CS-FAILED | Nightly debit failures read, shown and sent as `REPAYMENT_DEBIT_FAILED`; never change a balance | CRMS | C | `LoanServicingSync`, `ServicingPortalEventWriter` (REPAYMENT_DEBIT_FAILED) | LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance, LoanServicingSyncTests.Each_family_counts_its_own_versions_and_a_failed_debit_is_announced, Lr006ContractTests.INT_013_A_pending_or_failed_debit_leaves_the_confirmed_balance_alone | 4d21518, f2a96c9 | Built, needs TEST check: check V (tests pass against the simulator; the sandbox run history and the Repayments tab in a browser) |
| CS-SEC | Permissions for import, matching, suspense, reversal, reconciliation; masking; no admin bypass | CRMS | C | `CashPermissions`, `ApprovalRequest`, `ApprovalMatrixVersion` (ManualCollectionMatch IC maker + IC checker, SuspenseAllocation and Reversal all four), payer accounts masked | ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission, ApprovalEngineTests.MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied, ApprovalMatrixTests.MC_028_cash_suspense_resolution_goes_through_all_four_stages_in_order, CollectionRouteTests.CS_SEC_and_DOD_10_*, CollectionRouteTests.CT_09_and_CS_SEC_*, CollectionRouteTests.CS_SEC_the_route_switched_off_* | 21c60b24, 8d9158a6, 2fabbe45, e1df0189 | Pass (test) |
| CS-XPROG | RH-SHF, CPF, NAPEIFP attribution; grain and cash kept as separate sources | CRMS | C | `LoanServicingSync` (channel), `PostingReadiness` (programme), `CashCollectionAccount.Programme` | LoanServicingSyncTests.Channels_tell_standing_instruction_teller_and_grain_apart, PostingControlsTests.PROG_POST_and_DOD_10_*, CollectionRouteTests.CS_XPROG_and_DOD_11_*, CollectionRouteTests.CS_XPROG_a_specific_programmes_account_never_pays_another_programme_of_the_same_family; NapeifpAdapterTests.ADP_014_NAP_010_CS_XPROG_* | 4d21518, ce4f7ac4, 8d9158a6, 2fabbe45, e1df0189, e3425700 | Pass (test): grain and cash are separate sources; an account collecting for one programme never pays another's loan; CPF cash goes through the same approval, posting and read-back (CpfRepaymentAndEventTests.ADP_006_DOD_09_*); a NAPEIFP virtual account reaches only the ESP's facility it names and its receipts are attributed to the asset and farmer |
| CS-HOWPAY | Portal shows the FAC's own BOA account as where to pay (C2) | Both | C | `CashPortalService.ReadAsync`, `RhshfCashController` (GET v1/credit-profiles/{reference}/cash), CashHowToPayOnPortal | CashPortalAndMixedSourceTests.CS_HOWPAY_* | f866a0cc, a95ac31b | Partial: the CRMS half passes (own account masked, approved virtual accounts while the route is on); portal half not evidenced |
| CT-01 | Full amount due debited and confirmed once | CRMS | C | `LoanServicingSync`, `ServicingReconciliationRun` | ServicingReconciliationFixesTests.A_nightly_debit_that_reached_the_loan_raises_nothing | 4343339 | Built, needs TEST check: check V (simulator only) |
| CT-02 | Account short: nothing taken, failure shown, retried next night | CRMS | C | `LoanServicingSync` | LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance | 4d21518 | Built, needs TEST check: check V (the retry next night is core banking's; simulator only) |
| CT-03 | Overdue sweep on, partial payment applied, rest still due | CRMS | C | `LoanServicingSync`, `LoanBalanceProjection` | CashRepaymentSimTests.CT_03_and_CS_PARTIAL_a_partial_repayment_core_banking_takes_is_applied_and_the_rest_stays_due | f866a0cc | Built, needs TEST check: check V (the simulator posts the part-payment as the sweep would; the sweep itself is core banking's and BOA's setting) |
| CT-04 | Sweep and nightly debit together: overpayment found and held | CRMS | C | `MixedRepaymentCoordinator` (Overpaid), `ExcessValueService` | FinalSettlementTests.MX_OVERPAID_* | fb1ab654 | Built, needs TEST check: check MX step 3 (the overpayment is held against the simulator; a real sweep needs the sandbox) |
| CT-05 | ₦500,000 against ₦450,000 through the borrower's own account | CRMS | C | `MixedRepaymentCoordinator` (Overpaid), `ExcessValueService`, FT-009 | FinalSettlementTests.MX_OVERPAID_*, PostingTransactionTypeTests.FT_009_an_overpaid_loan_is_refunded_no_more_than_core_banking_holds_over | fb1ab654, ce4f7ac4 | Built, needs TEST check: check MX step 3 (simulator only) |
| CT-06 | ₦500,000 against ₦450,000 through a collection account | CRMS | C | `CollectionRouteService`, `RepaymentReservationService`, `CashSuspenseItem` (Excess) | CollectionRouteTests.CT_06_and_CS_OVER_and_CS_ALLOC_*, CashPortalAndMixedSourceTests.CT_15_and_PT_CASH_* | 8d9158a6, 2fabbe45, e1df0189, f866a0cc | Built, needs TEST check: what is owed is posted, the excess held in suspense, received = applied + not applied (tests pass against the simulator) |
| CT-07 | Repeated bank reference posts once | CRMS | C | `CashStatementLine` unique, `CashStatementImport` fingerprint, reservation per line | CollectionRouteTests.CT_07_and_CS_IDEM_and_DOD_04_*, CollectionRouteRealDbTests.CT_07_and_DOD_04_* | 8d9158a6, 2fabbe45, e1df0189, f866a0cc | Built, needs TEST check: in-memory tests pass; the real-MySQL tests skip here |
| CT-08 | Unidentified money goes to suspense, never posted | CRMS | C | `CollectionRouteService`, `CashSuspenseItem` | CollectionRouteTests.CT_08_and_CS_SUSP_and_DOD_07_unidentified_money_goes_to_suspense_and_is_never_posted | 8d9158a6, 2fabbe45, e1df0189 | Pass (test) |
| CT-09 | Manual match needs two people; self-approval refused | CRMS | C | `ApprovalRequest` (ManualCollectionMatch), `CollectionRouteService.RequestAllocationAsync`, Cash match queue screen | ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission, CollectionRouteTests.CT_09_and_CS_SEC_a_manual_match_needs_two_people_self_approval_and_an_administrator_are_refused | 21c60b24, 8d9158a6, 2fabbe45, e1df0189, 2e7f5371 | Pass (test) |
| CT-10 | Teller posting straight to the loan is picked up | CRMS | C | `LoanServicingSync` | LoanServicingSyncTests.Channels_tell_standing_instruction_teller_and_grain_apart | 4d21518 | Built, needs TEST check: check V (simulator only) |
| CT-11 | Reversal keeps the original and is sent to the portal | CRMS | C | `LoanFinancialEvent` (compensating row), `ServicingPortalEventWriter` | LoanServicingSyncTests.A_reversal_appends_a_compensating_row_and_never_edits_the_original, LoanServicingSyncTests.A_reversal_is_sent_naming_the_repayment_it_undoes | 4d21518 | Pass (test) |
| CT-12 | Debit and loan posting disagree: held | CRMS | C | `ServicingReconciliationRun` (unposted debit exception) | ServicingReconciliationFixesTests.A_nightly_debit_with_no_loan_repayment_in_core_banking_is_held | 4343339 | Pass (test) |
| CT-13 | Core banking unavailable: no repayment assumed, stale warning | CRMS | C | `LoanBalanceProjection` (unavailable, never zero; STALE) | LoanServicingSyncTests.When_core_banking_cannot_be_read_the_projection_is_unavailable_and_never_zero, Lr006ContractTests.INT_017_Core_banking_unavailable_assumes_no_success_and_sends_no_figures, Lr006ContractTests.INT_018_A_balance_older_than_the_freshness_limit_is_STALE_with_a_warning | 4d21518, f2a96c9 | Pass (test) |
| CT-14 | Grain offsets and cash shown as separate sources | CRMS | C | `LoanServicingSync` (channel), Repayments tab | LoanServicingSyncTests.Channels_tell_standing_instruction_teller_and_grain_apart | 4d21518 | Built, needs TEST check: the mirror tells grain from cash (test passes) and grain offsets now post as FT-003 (#11 merged); the Repayments tab has not been opened in a browser (check GMP step 5) |
| CT-15 | Another FAC's repayments cannot be seen | CRMS | C | `RhshfServicingController`, `RhshfMixedRepaymentController` | MixedRepaymentRequestTests.M1_another_FACs_portal_request_and_one_while_switched_off_reserve_nothing, PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found | 9ca871b, 9c59edeb | Pass (test) |
| PT-CASH | Portal shows received, applied and not-applied; never negative; links reversals | Portal | — | `Portal` | Portal suite | — | Not started |
| DOD-01 | Existing banking integration assessed | CRMS | C | `Assessment` | Review | — | Done (CRMSQA reply): our reply on #14 (items 1 to 4) |
| DOD-02 | Payment verification works | CRMS | C | `CollectionRouteService` (approved account, currency, bank-confirmed), `LoanServicingSync` | CollectionRouteTests.CS_VERIFY_*, CashRepaymentSimTests.DOD_02_and_CS_FAILED_* | 8d9158a6, 2fabbe45, e1df0189, f866a0cc | Built, needs TEST check: tests pass against the simulator; a real statement and run history are TEST's |
| DOD-03 | Facility matching accurate | CRMS | C | `CollectionRouteService.DecideMatchAsync` | CollectionRouteTests.CS_MATCH_and_DOD_03_* | 8d9158a6, 2fabbe45, e1df0189 | Pass (test) |
| DOD-04 | Duplicate receipts prevented | CRMS | C | `CashStatementLine` unique, fingerprint, reservation per line | CollectionRouteTests.CT_07_and_CS_IDEM_and_DOD_04_*, CollectionRouteRealDbTests.CT_07_and_DOD_04_* | 8d9158a6, 2fabbe45, e1df0189, f866a0cc | Built, needs TEST check: as CT-07 |
| DOD-05 | Allocation correct | CRMS | C | core banking's waterfall read back (`LoanFinancialEvent` split) | CashRepaymentSimTests.DOD_05_and_CS_ALLOC_* | f866a0cc | Built, needs TEST check: the split is core banking's own (simulator); the sandbox's waterfall is TEST's |
| DOD-06 | Partial and excess follow approved rules | CRMS | C | `RepaymentReservationService`, `ExcessValueService`, `CashSuspenseItem` (Excess) | MixedRepaymentTests.MIX_004_*, FinalSettlementTests.MX_OVERPAID_*, CollectionRouteTests.CT_06_and_CS_OVER_and_CS_ALLOC_*, CollectionRouteTests.CS_PARTIAL_* | fb1ab654, 8d9158a6, 2fabbe45, e1df0189 | Built, needs TEST check: as CS-PARTIAL and CS-OVER |
| DOD-07 | Suspense controlled | CRMS | C | `CashSuspenseItem`, `CollectionRouteService` | CollectionRouteTests.CT_08_and_CS_SUSP_and_DOD_07_*, CollectionRouteTests.CS_SUSP_* | 8d9158a6, 2fabbe45, e1df0189 | Pass (test) |
| DOD-08 | Core banking postings reconcile | CRMS | C | `ServicingReconciliationRun`, `CashReconciliationService` | as CS-RECON3 | 4343339, 8d9158a6, 2fabbe45, e1df0189 | Built, needs TEST check: as CS-RECON3 |
| DOD-09 | Reversals keep history | CRMS | D | `CollectionRouteService.RequestReversalAsync`, `Corrections` | CollectionRouteTests.CS_REV_and_DOD_09_* | 8d9158a6, 2fabbe45, e1df0189, 4a155b23 | Built, needs TEST check: as CS-REV |
| DOD-10 | Maker-checker enforced | CRMS | C | `ApprovalRequest`, `ApprovalMatrixVersion`, `CashCollectionAccount.Decide`, `CashSuspenseItem.DecideRelease` | ApprovalEngineTests.SOD_001_*, ApprovalEngineTests.MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied, ApprovalMatrixTests.MC_028_*, CollectionRouteTests.CS_SEC_and_DOD_10_*, CollectionRouteTests.CT_09_and_CS_SEC_*, CollectionRouteTests.CS_SUSP_a_release_* | 21c60b24, 8d9158a6, 2fabbe45, e1df0189 | Pass (test) |
| DOD-11 | Cross-programme boundaries kept | CRMS | C | `LoanServicingSync`, `PostingReadiness`, `CashCollectionAccount.Programme` | as CS-XPROG | 4d21518, ce4f7ac4, 8d9158a6, 2fabbe45, e1df0189 | Partial: as CS-XPROG |
| DOD-12 | Real-database concurrency tests pass | CRMS | C | `CashStatementLine`, `RepaymentReservation.StatementLineId`, `CashPaymentNotice` unique indexes | CollectionRouteRealDbTests | f866a0cc | Built, needs TEST check: five real-MySQL tests written; they skip without CRMS_REALDB_TESTS and Docker, which is not run here |
| DOD-13 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| DOD-14 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-011 (#15): mixed cash and grain repayment

The CRMS provides the per-loan reservation (M1) for every repayment that goes through the CRMS. The
nightly debit and teller postings bypass it; for those the CRMS rechecks the live balance before posting
and catches the rest at reconciliation. The issue's rules are MIX-001 to MIX-010 and its tests MIX-001
to MIX-030; the rules carry an `R` here. The issue body ends at section 16, so it has no definition of
done.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| MIX-R001 | One authoritative facility balance; no channel keeps its own | CRMS | C | `Reservation` | MixedRepaymentTests.MIX_003_and_MIX_R001_mixed_cash_and_grain_end_in_one_reconciled_balance_core_banking_holds | 6aaa55e5, fb1ab654 | Pass (test) |
| MIX-R002 | Cash and grain keep separate source IDs and references | CRMS | C | `TxnReadback` | MixedHistoryTests.MIX_R002_cash_and_grain_keep_their_own_source_ids_verification_and_posting_references, MixedRepaymentTests.MIX_002_a_grain_component_posts_with_the_GMP_offset_payment_type_and_the_portal_is_told_grain | 6aaa55e5, fb1ab654, 7df14560 | Pass (test): each source keeps its own id and reference; since the #15 review a grain component also posts with the grain offset's (GMP offset) payment type, so the mirror and the portal no longer report it as cash |
| MIX-R003 | All confirmed repayments use the same waterfall (core banking's) | CRMS | C | `TxnReadback` | MixedRepaymentTests.MX_F_and_MIX_R003_a_consumed_reservation_carries_core_bankings_split | fb1ab654 | Built, needs TEST check: the CRMS carries core banking's split and computes none (test passes against the simulator's waterfall); only check O / MX on the sandbox shows core banking's own |
| MIX-R004 | Concurrent channels never over-allocate | CRMS | C | `Reservation` | ReservationTests.MIX_013_and_MIX_R004_*, ReservationTests.MIX_013_concurrent_*, ReservationTests.MIX_R004_a_posting_confirmed_between_the_live_read_and_the_ledger_read_*, ReservationRealDbTests.MIX_013_and_MIX_R004_* | 6aaa55e5, fb1ab654, d8a7e69f | Built, needs TEST check: the in-memory tests pass (the loan total's concurrency token); the check constraint and a losing save writing nothing need real MySQL (check MX) |
| MIX-R005 | Pending is not paid | CRMS | C | `Projection` | MixedRepaymentTests.MX_D_and_MIX_R005_a_reservation_is_durable_and_reduces_nothing_before_posting | fb1ab654 | Pass (test) |
| MIX-R006 | One source transaction, one effective repayment | CRMS | C | `Reservation` | ReservationTests.MIX_011_and_MIX_R006_*, ReservationRealDbTests.MIX_R006_* | 6aaa55e5, fb1ab654 | Built, needs TEST check: in-memory test passes (one reservation and one posting per source); the unique index under two hosts is check MX |
| MIX-R007 | Grain quantity exclusivity from LR-007 stays | Both | C | `GrainOffset` | ReservationTests.MIX_012_*, ReservationTests.MIX_010_CRMS_half_* | 6aaa55e5 | Partial: one reservation per allocation id passes; the tonnes' exclusivity is LR-007's quantity ledger (Build 1, #11) and the portal's |
| MIX-R008 | Excess follows an approved policy | BOA | C | `Reservation` | ReservationTests.MIX_R008_excess_follows_the_approved_policy_recorded_with_its_version | fb1ab654 | Pass (test): grain by the ExcessGrain setting in force (its version recorded); cash only by an approved treatment |
| MIX-R009 | No negative debt | CRMS | C | `Reservation` | ReservationTests.MIX_R009_a_loan_is_never_reserved_below_zero, MixedRepaymentDomainTests.MX_CALC_* | 6aaa55e5, fb1ab654 | Pass (test) |
| MIX-R010 | Repayments, allocations, reversals never silently overwritten | CRMS | C | `TxnReadback` | MixedHistoryTests.MIX_030_and_MIX_R010_*, MixedHistoryTests.MIX_028_* | 6aaa55e5, fb1ab654 | Pass (test) |
| MX-A | Stage A: register source transaction (cash or grain) | CRMS | C | `Reservation` | MixedRepaymentTests.MX_A_and_MX_B_a_source_is_registered_under_its_own_id_and_only_once_verified, MixedRepaymentRequestTests.* | fb1ab654, 9c59edeb | Pass (test) |
| MX-B | Stage B: verify (bank credit; grain via portal facts) | Both | C | `CashRepayment`, `GrainOffset` | MixedRepaymentTests.MX_A_and_MX_B_* | fb1ab654 | Partial: nothing unverified is reserved (test passes); the bank-statement match is LR-010's (Build 1, #14) and the grain facts the portal's |
| MX-C | Stage C: facility eligibility, currency, balance available, no hold, no duplicate | CRMS | C | `Reservation` | MixedRepaymentTests.MIX_017_*, MIX_018_*, MIX_019_*, MX_C_*; ReservationTests.MX_C_* | fb1ab654 | Pass (test) |
| MX-D | Stage D: durable per-loan reservation, recoverable, reduces nothing before posting | CRMS | C | `Reservation` | MixedRepaymentTests.MX_D_and_MIX_R005_*, MixedReconciliationTests.MIX_027_*, ReservationRealDbTests.* | 6aaa55e5, fb1ab654 | Built, needs TEST check: in-memory tests pass; the cross-host race is check MX |
| MX-E | Stage E: post through LR-009 or LR-010, never a second path | CRMS | C | `PostingOrchestrator` | MixedRepaymentTests.MX_E_a_component_reaches_core_banking_only_through_the_orchestrator_under_its_own_reference | fb1ab654 | Pass (test): FT-004 through the orchestrator; AttachPostingAsync ties a reservation to an LR-009 or LR-010 posting once those routes call it |
| MX-F | Stage F: confirmed posting consumed with its split | CRMS | C | `TxnReadback` | MixedRepaymentTests.MX_F_and_MIX_R003_* | fb1ab654 | Pass (test) |
| MX-G | Stage G: excess identified and handled | CRMS | C | `Reservation` | ReservationTests.MX_EX2_*, MIX_007_*, MIX_008_and_MX_XCASH_* | fb1ab654 | Pass (test) |
| MX-H | Stage H: reconcile source, posting, record and balance | CRMS | C | `NightlyRecon` | MixedReconciliationTests.MX_H_*, MIX_029_*; StaleReservationTests.MX_H_*; ReservationReleaseTests.* | fb1ab654, 812b99de, c1772e77, 154580d9 | Pass (test): the mixed differences survive the nightly read (only the coordination or a person clears them); a stale reminder never holds the posting or release that cures it and clears by itself; an unposted reservation is released by two people or by the portal's cancellation |
| MX-CALC | R = C + G; A = min(R, L); E = max(0, R − L); remaining = max(0, L − A) | CRMS | C | `Reservation` | ReservationTests.MX_CALC_*, MixedRepaymentDomainTests.MX_CALC_* | 6aaa55e5, fb1ab654 | Pass (test) |
| MX-EX1 | ₦4m cash + ₦6m grain against ₦10m: settles to zero | CRMS | C | `Reservation` | ReservationTests.MX_EX1_four_parts_cash_and_six_parts_grain_against_ten_settle_the_loan_to_zero | fb1ab654 | Pass (test) |
| MX-EX2 | ₦7m cash + ₦6m grain against ₦10m: ₦3m excess attributed to its source by reservation order | CRMS | C | `Reservation` | ReservationTests.MX_EX2_* (both orders) | fb1ab654 | Pass (test) |
| MX-XCASH | Excess cash: unapplied, suspense, advance or approved refund (two-person) | CRMS | C | `Reservation`, `ApprovalEngine` | ReservationTests.MIX_008_and_MX_XCASH_*, ReservationTests.MX_XCASH_*, MixedRepaymentDomainTests.MX_XCASH_* | fb1ab654 | Pass (test): treatments approved by all four stages; a cash refund or suspense move is paid by the LR-010 collection route and recorded here with its reference |
| MX-XGRAIN | Excess grain: cut the tonnes, hold the rest (M2) | Both | C | `GrainOffset` | ReservationTests.MX_XGRAIN_*, ReservationTests.MX_EX2_seven_cash_then_six_grain_* | fb1ab654, 9c59edeb | Partial: the CRMS reserves only what fits, holds the rest by policy and tells the portal what to cut; cutting the tonnes is the portal's |
| MX-PRIO | Cross-channel priority explicit, versioned, recorded on each reservation (M3) | CRMS | C | `Reservation` | ReservationTests.MX_PRIO_* | 6aaa55e5, fb1ab654 | Pass (test) |
| MX-CONC | Per-facility locking, durable IDs, replay, out-of-order, restart | CRMS | C | `Reservation` | ReservationTests.MIX_013_*, MixedReconciliationTests.MIX_027_*, MixedHistoryTests.MIX_028_*, ReservationRealDbTests.* | 6aaa55e5, fb1ab654 | Built, needs TEST check: in-memory tests pass; real MySQL is check MX |
| MX-WINDOW | No grain offset posts during the nightly debit run on or after the due date | CRMS | C | `Reservation` | ReservationTests.MX_WINDOW_* | fb1ab654 | Pass (test) |
| MX-SETTLE | Settled only when core banking closed it, all reconciled, no hold, no open reservation; `FACILITY_SETTLED` | CRMS | C | `Reservation`, `Events` | FinalSettlementTests.MIX_026_and_MX_SETTLE_*, FinalSettlementTests.MX_SETTLE_* | fb1ab654 | Pass (test) |
| MX-OVERPAID | "Overpaid" loan status; not settled until refund done | CRMS | C | `Reservation`, `Projection` | FinalSettlementTests.MX_OVERPAID_* | 6aaa55e5, fb1ab654, 1ba07a41, 06b731a7, 3bd01fba | Built, needs TEST check: tests pass against the simulator only (core banking's OVERPAID status, its overpaid figure and creditBalanceRefund); since the #15 review a refused refund is retried under a fresh approval and posting, a later or grown overpayment gets its own case, an Overpaid loan goes back to Active when core banking does, and it still settles with the switch off. Check MX shows core banking's own on TEST |
| MX-REV | Reversal of either component compensates only that component; no auto-release of grain | CRMS | D | `Corrections` | MixedHistoryTests.MIX_020_*, MixedHistoryTests.MIX_021_and_MX_REV_* | fb1ab654, a1e2e6b6 | Built, needs TEST check: the reservation and the picture pass (MixedHistoryTests); a component is reversed through the LR-014 correction workflow without touching the other (ReversalTests.REV_014_and_TYPE_MIXED_*, simulator) |
| MIX-001 | Cash-only repayment allocated correctly | CRMS | C | `CashRepayment` | MixedRepaymentTests.MIX_001_* | fb1ab654 | Built, needs TEST check: the CRMS reserves, posts once and records core banking's split (test passes against the simulator); the split itself is core banking's waterfall, proven only on the sandbox (check O) |
| MIX-002 | Grain-only repayment allocated correctly | Both | C | `GrainOffset` | MixedRepaymentTests.MIX_002_* | fb1ab654, 7df14560 | Partial: CRMS half passes (since the #15 review the grain component posts with the GMP offset payment type and is mirrored and reported as grain, against the simulator; the payment type core banking holds is check MX); portal half not evidenced |
| MIX-003 | Mixed cash + grain: one reconciled balance | Both | C | `Reservation` | MixedRepaymentTests.MIX_003_and_MIX_R001_* | fb1ab654 | Partial: CRMS half passes; portal half not evidenced |
| MIX-004 | Partial cash keeps residual | CRMS | C | `CashRepayment` | MixedRepaymentTests.MIX_004_* | fb1ab654 | Pass (test) |
| MIX-005 | Partial grain keeps residual | Both | C | `GrainOffset` | MixedRepaymentTests.MIX_005_* | fb1ab654 | Partial: CRMS half passes; portal half not evidenced |
| MIX-006 | Mixed equal to debt: settlement readiness | CRMS | C | `Reservation` | FinalSettlementTests.MIX_006_* | fb1ab654 | Pass (test) |
| MIX-007 | Mixed above debt: excess case created | CRMS | C | `Reservation` | ReservationTests.MIX_007_* | fb1ab654 | Pass (test) |
| MIX-008 | Excess cash: approved suspense or refund | CRMS | C | `Reservation` | ReservationTests.MIX_008_and_MX_XCASH_*, FinalSettlementTests.MX_OVERPAID_a_teller_payment_*, FinalSettlementTests.MX_OVERPAID_a_refund_core_banking_refused_* | fb1ab654, 3bd01fba | Built, needs TEST check: the approved suspense treatment passes (CRMS only); the overpayment refund through creditBalanceRefund, and its retry after a refusal, are seen only against the simulator (check MX) |
| MIX-009 | Excess grain: quantity-level reclassification | Portal | — | `Portal` | Portal suite | — | Not done: portal-side; the CRMS holds the excess value by policy and never posts it (ReservationTests.MX_XGRAIN_*) |
| MIX-010 | Same grain quantity used twice rejected | Portal | — | `Portal` | Portal suite; ReservationTests.MIX_010_CRMS_half_* | 6aaa55e5 | Partial: the CRMS refuses a second reservation for an allocation id; the quantity check is the portal's |
| MIX-011 | Duplicate bank callback applied once | CRMS | C | `CollectionRoute` | ReservationTests.MIX_011_and_MIX_R006_* | 6aaa55e5, fb1ab654 | Built, needs TEST check: in-memory test passes; the unique index under two hosts is check MX |
| MIX-012 | Duplicate grain posting applied once | CRMS | C | `GrainOffset` | ReservationTests.MIX_012_* | 6aaa55e5, fb1ab654 | Built, needs TEST check: in-memory test passes; check MX on real MySQL |
| MIX-013 | Concurrent cash and grain: no over-allocation | CRMS | C | `Reservation` | ReservationTests.MIX_013_*, MixedReconciliationTests.MIX_013_*, ReservationRealDbTests.MIX_013_and_MIX_R004_* | 6aaa55e5, fb1ab654 | Built, needs TEST check: in-memory tests pass; check MX on real MySQL |
| MIX-014 | Posting timeout: unknown held | CRMS | C | `PostingOrchestrator` | MixedRepaymentTests.MIX_014_*, ReservationReleaseTests.MIX_014_*, ReservationReleaseTests.MX_RELEASE_a_reservation_whose_posting_is_unknown_* | fb1ab654, 154580d9 | Pass (test): neither staff nor the portal can release a reservation whose posting is unknown |
| MIX-015 | Grain offset rejected: balance unchanged | Both | C | `GrainOffset` | MixedRepaymentTests.MIX_015_* | fb1ab654 | Partial: CRMS half passes; portal half not evidenced |
| MIX-016 | Cash pending: balance unchanged | CRMS | C | `Projection` | ReservationTests.MIX_016_* | fb1ab654 | Pass (test) |
| MIX-017 | Wrong facility rejected | CRMS | C | `Reservation` | MixedRepaymentTests.MIX_017_* | fb1ab654 | Pass (test) |
| MIX-018 | Wrong borrower rejected | CRMS | C | `Reservation` | MixedRepaymentTests.MIX_018_* | fb1ab654 | Pass (test) |
| MIX-019 | Wrong currency held (non-naira refused or held) | CRMS | C | `Reservation` | MixedRepaymentTests.MIX_019_* | fb1ab654 | Pass (test) |
| MIX-020 | Cash reversal compensates | CRMS | D | `Corrections` | MixedHistoryTests.MIX_020_* | fb1ab654, a1e2e6b6 | Built, needs TEST check: as MX-REV |
| MIX-021 | Grain offset reversal compensates | Both | D | `Corrections` | MixedHistoryTests.MIX_021_and_MX_REV_* | fb1ab654, 4a155b23 | Partial: CRMS half passes (MixedHistoryTests.MIX_021_*, CorrectionChannelTests.REV_013_*, simulator); portal half (tonnes to Held) not evidenced |
| MIX-022 | Maker self-approval denied | CRMS | B | `ApprovalRequest` (every money action) | ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission, ReservationTests.MIX_022_the_person_who_proposed_a_refund_cannot_approve_any_stage_of_it | 21c60b24, fb1ab654 | Pass (test): the mixed flow raises the request, and its proposer and an administrator are refused |
| MIX-023 | Refund without approval denied | CRMS | C | `Reservation`, `ApprovalEngine` | ReservationTests.MIX_023_* | fb1ab654 | Pass (test) |
| MIX-024 | Cross-programme access denied | Both | C | `ReadApi` | MixedRepaymentTests.MIX_024_*, MixedRepaymentRequestTests.M1_another_FACs_*, ReservationReleaseTests.MIX_024_* | bc78b0b7, 9c59edeb, 154580d9 | Partial: CRMS half passes; portal half not evidenced |
| MIX-025 | Historical replay gives the same projection | Both | C | `Projection` | MixedHistoryTests.MIX_025_* | fb1ab654 | Partial: CRMS half passes; portal half not evidenced |
| MIX-026 | Facility settlement: everything reconciled | CRMS | C | `Reservation` | FinalSettlementTests.MIX_026_and_MX_SETTLE_*, ReservationReleaseTests.MIX_026_*, ReservationReleaseTests.MX_RELEASE_two_people_*, ReservationReleaseTests.MX_RELEASE_a_collection_route_reservation_is_released_by_two_people_while_mixed_repayment_is_off | fb1ab654, 154580d9 | Pass (test): a reservation that will never post no longer blocks settlement for good: the portal's cancellation or a two-person release frees it, and a collection-route receipt's reservation can be released while mixed repayment is off (the route's own switch is enough) |
| MIX-027 | Worker restart: safe recovery | Both | C | `Reservation` | MixedReconciliationTests.MIX_027_* | fb1ab654 | Built, needs TEST check: in-memory test passes; a container restart is check MX; portal half not evidenced |
| MIX-028 | Out-of-order events: no stale overwrite | Both | C | `Events` | MixedHistoryTests.MIX_028_* | fb1ab654 | Partial: CRMS half passes; portal half not evidenced |
| MIX-029 | Core banking mismatch: hold | CRMS | C | `NightlyRecon` | MixedReconciliationTests.MIX_029_*, MixedReconciliationTests.MX_H_*, ReservationReleaseTests.MIX_029_* | fb1ab654, 812b99de, 154580d9 | Pass (test): the hold now survives the nightly read; the release that cures an over-cap difference is not held by it |
| MIX-030 | Full audit reconstruction | Both | C | `TxnReadback` | MixedHistoryTests.MIX_030_and_MIX_R010_* | 6aaa55e5, fb1ab654 | Partial: CRMS half passes; portal half not evidenced |

## LR-012 (#16): IC/FC maker-checker approval framework

One approval matrix, held in the CRMS, which the portal reads for its money steps (A1). The approval
engine never posts; the posting service checks the approval itself.

Built on branch `lr/approvals` (21c60b24 engine, 04c2e17a portal read, 4552e4eb screens), behind the
`ApprovalEngineEnabled` switch (off). Test classes: `ApprovalEngineTests`, `ApprovalMatrixTests`,
`ApprovalGateTests` (in-memory, all pass) and `ApprovalEngineRealDbTests` (real MySQL, skipped without
Docker; check H on TEST stands in). The seven new tables need the combined Wave B migration, and no page
has been opened in a browser yet. The posting orchestrator (LR-013) does not exist yet, so the rows
owned by `PostingOrchestrator` are proven through `IApprovalGate`, the check the orchestrator must call;
the orchestrator's own calling of it is LR-013's.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| ROLE-ICM | IC maker reviews evidence and recommends; cannot approve | CRMS | B | `ApprovalEngine` (`Roles.InternalControlMaker`, `ApprovalRequest.Decide`) | ApprovalEngineTests.ROLE_ICM_ICC_FCM_FCC_each_stage_needs_its_own_role, MC_002_IC_maker_self_approval_is_denied | 21c60b24 | Pass (test) |
| ROLE-ICC | IC checker independently approves, rejects or returns | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.ROLE_ICM_ICC_FCM_FCC_each_stage_needs_its_own_role, STG_3_IC_checker_may_reject_and_nothing_more_happens, MC_017 | 21c60b24 | Pass (test) |
| ROLE-FCM | FC maker checks amount, attribution, reconciliation, readiness | CRMS | B | `ApprovalEngine` (amount or loan change re-opens from the FC maker) | ApprovalEngineTests.MC_005_valid_FC_maker_review_is_submitted, MC_010, MC_011 | 21c60b24 | Pass (test) |
| ROLE-FCC | FC checker confirms limits and gives final approval | CRMS | B | `ApprovalEngine` (limit checked at decision) | ApprovalEngineTests.MC_007_valid_FC_checker_approval_is_financially_approved, MC_014_and_SOD_005 | 21c60b24 | Pass (test) |
| COVER | Policies for grain posting, matching, suspense, excess, refund, adjustment, reversal, settlement correction, exceptions | CRMS | B | `ApprovalMatrixVersion.StartingRules`, `ApprovalActionType` | ApprovalMatrixTests.COVER_every_action_has_a_route_and_DOD_09_reversals_and_adjustments_need_all_four | 21c60b24 | Pass (test); excess-value resolution put at all four stages pending BOA (A2) |
| ROUTINE | Automated core banking collections: no manual stage, reconciliation only | CRMS | B | `ApprovalMatrixVersion` (AutomaticCollection, no stages) | ApprovalMatrixTests.MC_026_and_ROUTINE_routine_automated_repayment_needs_no_manual_stage | 21c60b24 | Pass (test) |
| MATRIX | Versioned matrix (action, programme, amount band, stages, effective date), changed with maker-checker | CRMS | B | `ApprovalMatrixVersion` (a programme's rules: its specific code, then its canonical code, then any programme), `ProposeApprovalMatrixHandler`, `ApproveApprovalMatrixHandler`, Admin > Approval Matrix | ApprovalMatrixTests.MATRIX_and_DOD_02_a_new_version_needs_a_second_person_and_takes_effect_on_its_date, MATRIX_a_matrix_with_a_gap_an_overlap_or_a_manual_action_without_stages_is_refused; ProgrammeLookupTests.The_approval_matrix_*; ProgrammeMappingTests.An_RH_SHF_facility_is_routed_by_the_canonical_programme_rule_when_it_has_no_rule_of_its_own | 21c60b24, 4552e4eb, cdc0ce27 | Pass (test); page not opened in a browser |
| STG-1 | Stage 1: request created with type, source, borrower, facility, amount, evidence, policy version | CRMS | B | `ApprovalRequest.Create`, `CreateApprovalRequestHandler` | ApprovalEngineTests.STG_1_a_request_records_what_it_is_for_who_raised_it_and_the_matrix_version | 21c60b24 | Pass (test) |
| STG-2 | Stage 2: IC maker recommends, returns or escalates | CRMS | B | `ApprovalRequest.Decide` | ApprovalEngineTests.STG_2_IC_maker_may_return_or_escalate_instead_of_recommending, MC_001 | 21c60b24 | Pass (test) |
| STG-3 | Stage 3: IC checker; FC cannot start before IC completes | CRMS | B | `ApprovalRequest.Decide` | ApprovalEngineTests.MC_003*, MC_004_FC_maker_before_IC_approval_is_blocked | 21c60b24 | Pass (test) |
| STG-4 | Stage 4: FC maker recommendation | CRMS | B | `ApprovalRequest.Decide` | ApprovalEngineTests.MC_005_valid_FC_maker_review_is_submitted | 21c60b24 | Pass (test) |
| STG-5 | Stage 5: FC checker final decision | CRMS | B | `ApprovalRequest.Decide` | ApprovalEngineTests.MC_007_valid_FC_checker_approval_is_financially_approved | 21c60b24 | Pass (test) |
| STG-6 | Stage 6: posting readiness rechecks approvals, identities, amount, mapping, duplicates, holds | CRMS | B | `IApprovalGate.VerifyAsync`, `ClaimExecutionAsync`; `PostingReadiness`, `FinancialPostingOrchestrator` | ApprovalGateTests.MC_009_and_STG_6_*, MC_024_*, MC_030_*; PostingOrchestratorTests.CBS_003_*, CBS_005_*, CBS_006_*, CBS_015_*, CBS_R006_*; PostingControlsTests.ORCH_B_* | 21c60b24, ce4f7ac4 | Pass (test): the gate and, since LR-013, the orchestrator recheck source, duplicates, mapping and the loan read back before each send |
| STG-7 | Stage 7: the posting orchestrator executes; the engine never posts | CRMS | B | `FinancialPostingOrchestrator` (LR-013) | PostingOrchestratorTests.CBS_001_and_CBS_R001_*..., CBS_002_and_CBS_R002_... | 21c60b24, ce4f7ac4 | Pass (test). The engine still has no posting path; the orchestrator calls the gate at submission and before every send |
| DELEG | Acting delegation with dates, approved by a second person, expiry refused | CRMS | B | `ApprovalDelegation`, Admin > Acting Assignments | ApprovalEngineTests.SOD_006_and_DELEG_*..., MC_015_expired_delegation_is_denied, DELEG_a_stand_in_is_still_bound_by_the_separate_people_rule | 21c60b24, 4552e4eb | Pass (test) |
| EVID | Evidence fingerprinted on upload, never replaced; reviewers only | CRMS | B | `ApprovalEvidence`, `AddApprovalEvidenceHandler`, `GetApprovalEvidenceFileHandler`, `/api/approval-evidence` (signed) | ApprovalEngineTests.EVID_evidence_is_fingerprinted_on_upload_and_readable_only_by_reviewers, MC_012 | 21c60b24, 4552e4eb | Pass (test); the signed link not opened in a browser |
| SOD-001 | Maker cannot approve own submission | CRMS | B | `ApprovalRequest.CheckAuthority` | ApprovalEngineTests.SOD_001_maker_cannot_approve_own_submission | 21c60b24 | Pass (test) |
| SOD-002 | One user cannot be maker and checker for one stage | CRMS | B | `ApprovalRequest.CheckAuthority` | ApprovalEngineTests.SOD_002_one_user_cannot_be_maker_and_checker_for_one_stage | 21c60b24 | Pass (test) |
| SOD-003 | Originator cannot approve where policy forbids | CRMS | B | `ApprovalRequest.CheckAuthority` | ApprovalEngineTests.SOD_003_originator_cannot_approve_where_policy_forbids | 21c60b24 | Pass (test) |
| SOD-004 | Authority verified at decision time | CRMS | B | `ApprovalAuthorityReader` | ApprovalEngineTests.SOD_004_authority_is_verified_at_decision_time | 21c60b24 | Pass (test) |
| SOD-005 | Limits enforced server-side | CRMS | B | `ApprovalRouting.LimitsAsync`, policy `ApprovalLimit*` | ApprovalEngineTests.MC_014_and_SOD_005_*... | 21c60b24 | Pass (test); limits unset until BOA sets them |
| SOD-006 | Delegation explicit, time-bound, audited | CRMS | B | `ApprovalDelegation` | ApprovalEngineTests.SOD_006_and_DELEG_*... | 21c60b24 | Pass (test) |
| SOD-007 | No Super Administrator bypass (A3) | CRMS | B | `ApprovalRequest.CheckAuthority` | ApprovalEngineTests.MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied | 21c60b24 | Pass (test) |
| SOD-008 | Decisions reference an immutable request version | CRMS | B | `ApprovalRequestVersion`, `ApprovalDecision.RequestVersion` | ApprovalEngineTests.SOD_008_decisions_reference_an_immutable_request_version | 21c60b24 | Pass (test) |
| SOD-009 | Material change voids dependent approvals | CRMS | B | `ApprovalRequest.NewVersionAfterChange` | ApprovalEngineTests.MC_010_and_SOD_009_*..., MC_011, MC_012 | 21c60b24 | Pass (test) |
| SOD-010 | Cross-stage role combinations follow the matrix | CRMS | B | `ApprovalRouting` | ApprovalMatrixTests.SOD_010_cross_stage_role_combinations_follow_the_matrix | 21c60b24 | Pass (test) |
| MC-001 | Valid IC maker review submitted | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_001_valid_IC_maker_review_is_submitted | 21c60b24 | Pass (test) |
| MC-002 | IC maker self-approval denied | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_002_IC_maker_self_approval_is_denied | 21c60b24 | Pass (test) |
| MC-003 | Valid IC checker approval | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_003_valid_IC_checker_approval_completes_internal_control | 21c60b24 | Pass (test) |
| MC-004 | FC maker before IC approval blocked | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_004_FC_maker_before_IC_approval_is_blocked | 21c60b24 | Pass (test) |
| MC-005 | Valid FC maker review | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_005_valid_FC_maker_review_is_submitted | 21c60b24 | Pass (test) |
| MC-006 | FC maker self-approval denied | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_006_FC_maker_self_approval_is_denied | 21c60b24 | Pass (test) |
| MC-007 | Valid FC checker: financially approved | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_007_valid_FC_checker_approval_is_financially_approved | 21c60b24 | Pass (test) |
| MC-008 | Posting before approvals blocked | CRMS | B | `IApprovalGate` (for `PostingOrchestrator`) | ApprovalGateTests.MC_008_posting_before_approvals_is_blocked | 21c60b24 | Pass (test) at the gate; the orchestrator calling it is LR-013 |
| MC-009 | Posting after approvals eligible | CRMS | B | `IApprovalGate` | ApprovalGateTests.MC_009_and_STG_6_*... | 21c60b24 | Pass (test) at the gate and through the orchestrator (PostingOrchestratorTests.CBS_001_..., ce4f7ac4) |
| MC-010 | Amount changed after approval voids it | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_010_and_SOD_009_amount_changed_after_approval_voids_the_approval | 21c60b24 | Pass (test) |
| MC-011 | Facility changed after approval voids it | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_011_facility_changed_after_approval_voids_it | 21c60b24 | Pass (test) |
| MC-012 | Evidence replaced: reapproval | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_012_and_EVID_replaced_evidence_needs_approval_again_from_the_first_stage | 21c60b24 | Pass (test) |
| MC-013 | Checker without permission denied | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_013_checker_without_permission_is_denied | 21c60b24 | Pass (test) |
| MC-014 | Limit exceeded: denied or escalated | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_014_and_SOD_005_amount_above_the_limit_is_denied_and_above_the_threshold_is_escalated | 21c60b24 | Pass (test); threshold and limits unset until BOA sets them |
| MC-015 | Expired delegation denied | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_015_expired_delegation_is_denied | 21c60b24 | Pass (test) |
| MC-016 | Rejected request cannot post | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_016_rejected_request_cannot_post_or_change | 21c60b24 | Pass (test) |
| MC-017 | Returned request gets a new version | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_017_returned_request_gets_a_new_version_and_keeps_its_history | 21c60b24 | Pass (test) |
| MC-018 | Concurrent approvals: one valid transition | CRMS | B | `ApprovalEngine` (Revision token, unique decision per stage) | ApprovalEngineTests.MC_018_concurrent_approvals_make_one_valid_transition; ApprovalEngineRealDbTests.MC_018* | 21c60b24 | Built, needs TEST check: in-memory test passes; the real-MySQL test is skipped without Docker (check H) |
| MC-019 | Duplicate approval request idempotent | CRMS | B | `ApprovalEngine` (unique IdempotencyKey) | ApprovalEngineTests.MC_019_duplicate_approval_request_is_idempotent | 21c60b24 | Pass (test) |
| MC-020 | Super Admin bypass denied | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied | 21c60b24 | Pass (test) |
| MC-021 | Cross-programme access denied | Both | B | `ApprovalEngine` | ApprovalEngineTests.MC_021_and_DOD_10_cross_programme_access_is_denied | 21c60b24 | Partial: CRMS half passes; portal half not evidenced |
| MC-022 | Reversal without approval denied | CRMS | B | `IApprovalGate` | ApprovalGateTests.MC_022_reversal_without_approval_is_denied | 21c60b24 | Pass (test) at the gate; the orchestrator posts a reversal only on a Reversal approval (PostingTransactionTypeTests.FT_007_..., ce4f7ac4) |
| MC-023 | Refund without approval denied | CRMS | B | `IApprovalGate` | ApprovalGateTests.MC_023_refund_without_approval_is_denied | 21c60b24 | Pass (test) at the gate; the orchestrator posts a refund only on a Refund or excess-value approval (PostingTransactionTypeTests.FT_009_..., ce4f7ac4) |
| MC-024 | Reconciliation mismatch: posting hold | CRMS | B | `IApprovalGate` | ApprovalGateTests.MC_024_reconciliation_mismatch_holds_the_posting | 21c60b24 | Pass (test) at the gate; the orchestrator holds the send (PostingOrchestratorTests.CBS_017_..., ce4f7ac4); a booking retry and a drawdown resend are held too (BookingPendingReconciliationSimTests.MC_024_*, DrawdownTests.MC_024_*) |
| MC-025 | Historical approval replay: complete audit | CRMS | B | `ApprovalRequestEvent`, `GetApprovalRequestHandler` | ApprovalEngineTests.MC_025_historical_approval_replay_is_complete | 21c60b24 | Pass (test) |
| MC-026 | Routine automated repayment: policy-based control | CRMS | B | `ApprovalMatrixVersion` | ApprovalMatrixTests.MC_026_and_ROUTINE_*... | 21c60b24 | Pass (test) |
| MC-027 | Grain repayment approval stage sequence (portal grain facts, CRMS money facts) | Both | B | `ApprovalMatrixVersion`, `ApprovalPolicyController` | ApprovalMatrixTests.MC_027_grain_offset_money_facts_go_FC_maker_then_FC_checker, A1_the_portal_reads_the_stages_from_the_one_matrix | 21c60b24, 04c2e17a | Partial: CRMS half passes; portal half not evidenced |
| MC-028 | Cash suspense resolution stage sequence | CRMS | B | `ApprovalMatrixVersion` | ApprovalMatrixTests.MC_028_cash_suspense_resolution_goes_through_all_four_stages_in_order | 21c60b24 | Pass (test) |
| MC-029 | Worker restart keeps approval state | CRMS | B | `ApprovalEngine` (state in the database only) | ApprovalEngineTests.MC_029_restart_keeps_approval_state; ApprovalEngineRealDbTests.MC_029* | 21c60b24 | Pass (test); real-MySQL variant skipped (check H) |
| MC-030 | Real-database concurrency: no duplicate approval or execution | CRMS | B | `ApprovalEngine`, `IApprovalGate.ClaimExecutionAsync` | ApprovalGateTests.MC_030_*; ApprovalEngineRealDbTests.MC_030* | 21c60b24 | Built, needs TEST check: in-memory tests pass; the real-MySQL test is skipped without Docker (check H) |
| DOD-01 | Existing maker-checker components assessed | CRMS | B | `Assessment` | Review | — | Done (CRMSQA reply, comment of the #16 design, item 2) |
| DOD-02 | Policies configurable and versioned | CRMS | B | `ApprovalMatrixVersion` | ApprovalMatrixTests.MATRIX_and_DOD_02_*... | 21c60b24 | Pass (test) |
| DOD-03 | IC and FC roles enforced | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.ROLE_ICM_ICC_FCM_FCC_*..., MC_013 | 21c60b24 | Pass (test) |
| DOD-04 | Makers cannot approve their own requests | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.SOD_001*, MC_002, MC_006 | 21c60b24 | Pass (test) |
| DOD-05 | Limits enforced | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_014_and_SOD_005_*... | 21c60b24 | Pass (test) |
| DOD-06 | Evidence immutable and auditable | CRMS | B | `ApprovalEvidence` | ApprovalEngineTests.EVID_*..., MC_012 | 21c60b24 | Pass (test) |
| DOD-07 | Material amendments void approvals | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_010*, MC_011, MC_012 | 21c60b24 | Pass (test) |
| DOD-08 | Posting cannot bypass readiness | CRMS | B | `IApprovalGate` (for `PostingOrchestrator`) | ApprovalGateTests | 21c60b24 | Pass (test): the orchestrator checks the gate and readiness before every send (PostingControlsTests.ORCH_B_and_DOD_03_..., ce4f7ac4) |
| DOD-09 | Reversals and adjustments need authority | CRMS | B | `ApprovalMatrixVersion` | ApprovalMatrixTests.COVER_every_action_has_a_route_and_DOD_09_reversals_and_adjustments_need_all_four, ApprovalGateTests.MC_022_reversal_without_approval_is_denied | 21c60b24 | Pass (test) |
| DOD-10 | Cross-programme isolation | CRMS | B | `ApprovalEngine` | ApprovalEngineTests.MC_021_and_DOD_10_cross_programme_access_is_denied | 21c60b24 | Pass (test) |
| DOD-11 | Real-database concurrency tests pass | CRMS | B | `ApprovalEngine` | ApprovalEngineRealDbTests | 21c60b24 | Built, needs TEST check: written, skipped without Docker; check H on TEST |
| DOD-12 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| DOD-13 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |
| A1 | One matrix in the CRMS that the portal reads | Both | B | `GetPortalApprovalStagesHandler`, `GET v1/approval-policy/stages` | ApprovalMatrixTests.A1_the_portal_reads_the_stages_from_the_one_matrix | 04c2e17a | Partial: CRMS half passes; the portal's use not evidenced |
| A2 | Starting matrix; escalation threshold set by BOA | BOA | B | `ApprovalMatrixSeeder`, policy `ApprovalEscalationThreshold` | ApprovalMatrixTests.A2_the_starting_matrix_is_seeded_once_as_version_1, A2_with_no_escalation_threshold_set_nothing_is_escalated_and_the_page_says_not_yet_set | 21c60b24 | Partial: built and tested; BOA to confirm the matrix and set the threshold and limits |
| A3 | No administrator acting in an approval role they do not hold | CRMS | B | `ApprovalRequest.CheckAuthority` | ApprovalEngineTests.MC_020_and_SOD_007_and_A3_*... | 21c60b24 | Pass (test) |

## LR-013 (#17): core banking / GL posting and confirmation

Core banking facts this design rests on: transaction `externalId` is unique but cannot be looked up
directly (read back through `GET /loans/{id}?associations=transactions`); `Idempotency-Key` is ignored,
so every de-duplication is a CRMS database constraint; GL entries come from core banking's accounting
rules and are read through `GET /journalentries`. The issue's rules are CBS-001 to CBS-010 and its tests
CBS-001 to CBS-030; the rules carry an `R` here.

Built on `lr/posting` (7084cff2 to the register commit); design and deliverables A to D in
`docs/loan-repayment/lr-013-posting.md`. New switches `PostingOrchestratorEnabled` and `GlReconciliationEnabled`;
LoanRepaymentEngineEnabled, CashRepaymentPostingEnabled, GrainRepaymentPostingEnabled, MixedRepaymentEnabled and
FinancialReversalEnabled gate their types; all off. Test classes (tests/CRMS.Infrastructure.Tests/Posting unless
noted): PostingOrchestratorTests (PO), PostingTransactionTypeTests (PTT), GlReadbackTests (GL),
CoreBankingPostingContractTests (CBC), PostingControlsTests (PC), PostingStateTests (Domain.Tests, PS),
PostingOrchestratorRealDbTests (RealDb: runs with CRMS_REALDB_TESTS=1, else TEST check L).

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| FT-001 | Principal disbursement: consume core banking's confirmation | CRMS | A | `FineractDirectService` (read back after disburse), `CreditFacility`; `FinancialPostingOrchestrator.ConsumeCoreBankingPostingsAsync` | FineractBookingResumeTests.DisburseAnswered200_ButLoanReadsBackUndisbursed_IsNotRecordedAsDisbursed, DisburseGotNoAnswer_LoanReadsBackActive_IsRecordedAsDisbursed; CreditFacilityTests.Unconfirmed_GoesToPendingReconciliation_ThenResumesToActive; PTT.FT_001_core_bankings_disbursement_is_consumed_once_and_its_gl_reconciled | 6a9edac, 6abd33d, ce4f7ac4 | Pass (test) |
| FT-002 | Cash repayment | CRMS | C | `FinancialPostingOrchestrator` (repayment, cash payment type) | PTT.FT_002_and_CBS_026_a_cash_repayment_reconciles_with_core_banking_and_its_gl | ce4f7ac4, 7979bee3 | Pass (test) for the posting; the cash intake (LR-010, #14) is merged and posts through it (CollectionRouteTests.CH_A_and_CH_F_*, needs TEST check CASH) |
| FT-003 | Grain debt offset | CRMS | C | `FinancialPostingOrchestrator` (repayment, GMP payment type) | PTT.FT_003_and_CBS_025_a_grain_offset_posts_with_the_gmp_payment_type_and_reconciles | ce4f7ac4, 7979bee3 | Pass (test) for the posting; the grain allocation now posts through it as FT-003 under its own externalId (LR-009 GR-INSTR, GrainRepaymentTests.GR_INSTR_and_GR_015_and_DOD_05_*, 005e52f4) |
| FT-004 | Mixed repayment: components confirmed independently, no double posting | CRMS | C | `FinancialPostingOrchestrator` (component and group, one in flight per loan, obligation re-read before each send) | PTT.FT_004_and_CBS_027_mixed_components_are_confirmed_apart_and_cannot_over_settle | ce4f7ac4, 7979bee3 | Pass (test) for the posting; the LR-011 reservation that feeds it is built (MixedRepaymentTests.MX_E_*, fb1ab654) |
| FT-005 | Interest posting (core banking accrual, read back) | CRMS | A | `LoanFinancialEvent` (interest share, accrual type); consumed FT-005 instructions with their GL check | CoreBankingReadBackMappingTests.Loan_transactions_map_with_their_split_dates_channel_details_and_reversal_flag; PTT.FT_005_core_bankings_interest_postings_are_consumed_with_their_gl | 44587c2, ce4f7ac4 | Pass (test) |
| FT-006 | Approved charges | CRMS | B | `FinancialPostingOrchestrator` (`loans/{id}/charges` with externalId, read back from the loan's charges) | PTT.FT_006_an_approved_charge_is_added_once_under_the_crms_reference_and_found_again, FT_006_a_charge_whose_answer_was_lost_is_found_by_its_reference_not_added_twice | ce4f7ac4, 7979bee3 | Pass (test). A charge rests on an Adjustment approval: the matrix has no charge action |
| FT-007 | Repayment reversal | CRMS | D | `FinancialPostingOrchestrator` (undo after the CRMS's own guards), `FineractDirectService.UndoLoanTransactionAsync` | PTT.FT_007_and_CBS_019_an_approved_reversal_undoes_the_repayment_and_keeps_its_history, FT_007_the_crms_refuses_to_undo_a_transaction_on_another_loan_or_one_already_reversed | 7084cff2, ce4f7ac4, 7979bee3, 10d572cd | Built, needs TEST check: the CRMS's guards pass (test: another loan's or an already reversed transaction is refused); core banking's undo and adjust are seen only through the simulator (checks REV and AC). Since LR-014 a reversal may be partial and the database holds one live reversal per transaction (ReversalSlot) |
| FT-008 | Financial adjustment | CRMS | D | `FinancialPostingOrchestrator` (goodwill credit) | PTT.FT_008_an_approved_adjustment_posts_a_goodwill_credit_and_reconciles | ce4f7ac4, 7979bee3, af45a8a2 | Built, needs TEST check: the goodwill credit posts and reconciles against the simulator; BOA's accounting rule for it is check REV step 4. LR-014 interest and charge corrections use it (ReversalTests.REV_015_*, REV_016_*) |
| FT-009 | Refund / excess settlement | CRMS | C | `FinancialPostingOrchestrator` (credit balance refund, only up to core banking's overpayment) | PTT.FT_009_an_overpaid_loan_is_refunded_no_more_than_core_banking_holds_over | ce4f7ac4, 7979bee3 | Pass (test) for the posting; the LR-011 excess decision that raises it is built (FinalSettlementTests.MX_OVERPAID_*, fb1ab654) |
| FT-010 | Final loan settlement | CRMS | C | `FinancialPostingOrchestrator` (exactly what is owed; reconciled with the loan closed) | PTT.FT_010_and_CBS_029_a_final_settlement_must_be_exactly_what_is_owed_and_leaves_everything_reconciled | ce4f7ac4, 7979bee3 | Pass (test) |
| FT-CFG | Each type has an approved accounting configuration (payment type and GL account set by BOA) | BOA | B | `PostingAccountMapping` (versioned, two-person, no admin bypass), Admin > Posting Account Mappings | PS.FT_CFG_every_type_has_its_code_operation_approvals_and_switches; PS.PERM_POST_and_CBS_023_...; PO.CBS_015_... | d0203883, 7f2fa173 | Partial: built and tested; BOA must enter and approve the real payment types, charge and GL accounts on TEST |
| CBS-R001 | Only the authoritative system confirms a posting | CRMS | B | `FinancialPostingOrchestrator.ResolveAsync` | PO.CBS_001_and_CBS_R001_...; PO.CBS_R001_a_success_answer_core_banking_cannot_show_is_never_confirmed | ce4f7ac4 | Pass (test) |
| CBS-R002 | No posting before the LR-012 approval is complete | CRMS | B | `IApprovalGate` at submission and before every send | PO.CBS_002_and_CBS_R002_...; PC.ORCH_B_and_DOD_03_... | ce4f7ac4 | Pass (test) |
| CBS-R003 | Facility validated | CRMS | B | `PostingReadiness` | PO.CBS_003_and_CBS_R003_... | ce4f7ac4 | Pass (test) |
| CBS-R004 | Borrower matches the facility's legal borrower | CRMS | B | `PostingReadiness` (instruction, approval and core banking client) | PO.CBS_004_and_CBS_R004_... | ce4f7ac4 | Pass (test) |
| CBS-R005 | Currency validated | CRMS | B | `PostingReadiness` (instruction, facility, approval, mapping, loan) | PO.CBS_016_and_CBS_R005_... | ce4f7ac4 | Pass (test) |
| CBS-R006 | Amount within approval and eligible obligation | CRMS | B | `IApprovalGate`, `PostingReadiness.AgainstLoan` | PO.CBS_005_and_CBS_R006_...; PO.CBS_R006_a_repayment_above_what_the_loan_owes_... | ce4f7ac4 | Pass (test) |
| CBS-R007 | One effective posting per instruction (DB-enforced; core banking ignores Idempotency-Key) | CRMS | B | unique key, source and approval indexes; externalId fixed before sending | PO.CBS_006_and_CBS_R007_...; CBC.IDEM_POST_* ; RealDb.CBS_006_and_DOD_04_... | ce4f7ac4 | Built, needs TEST check: check L (in-memory tests pass; the database guard needs MySQL) |
| CBS-R008 | Timeout becomes Unknown; no retry under a new identity | CRMS | B | `FinancialPostingOrchestrator` (read-back only; retry keeps the externalId) | PO.CBS_008_and_CBS_R008_... (both) | ce4f7ac4 | Pass (test) |
| CBS-R009 | Not reconciled until core banking and GL both confirm | CRMS | B | `FinancialPostingInstruction.Reconcile`, `GlReconciliationService` | GL.CBS_018_and_CBS_R009_...; PS.CBS_R009_... | ce4f7ac4 | Pass (test) |
| CBS-R010 | Confirmed postings never overwritten or deleted | CRMS | B | `FinancialPostingInstruction` (forward-only), repository with no delete | PO.CBS_R010_... | d0203883 | Pass (test) |
| SM-POST | States Draft to Reconciled plus reversal states; approval, CBS and GL statuses held separately | CRMS | B | `PostingLifecycleStage` worked out from four stored statuses | PS.SM_POST_the_issues_states_are_worked_out_from_the_separate_statuses | d0203883 | Pass (test) |
| ORCH-A | Stage A: receive instruction | CRMS | B | `SubmitAsync`, `SubmitPostingInstructionHandler`, POST /api/crms/postings | PO.CBS_001_...; PC.PERM_POST_... | ce4f7ac4, 7b11539b | Pass (test) |
| ORCH-B | Stage B: verify LR-012 approval reference, version, authority | CRMS | B | `IApprovalGate.VerifyAsync` (accepts only the claiming posting) | PC.ORCH_B_and_DOD_03_...; PC.ORCH_B_the_gate_accepts_the_posting_that_claimed_the_approval_and_no_other | ce4f7ac4 | Pass (test) |
| ORCH-C | Stage C: validate facility, borrower, amount, currency, type, mapping, source, state, duplicates | CRMS | B | `PostingReadiness` | PO.CBS_003/004/005/015/016/024 | ce4f7ac4 | Pass (test) |
| ORCH-D | Stage D: persist instruction before submitting | CRMS | B | `BeginSend` saved with the lock before the call | PO.CBS_021_... (both) | ce4f7ac4 | Pass (test); the real-MySQL case is check L |
| ORCH-E | Stage E: submit through the existing core banking adapter (`IFineractDirectService`) | CRMS | B | `FineractDirectService.Posting` | CBC.ORCH_E_... | 7084cff2 | Pass (test) |
| ORCH-F | Stage F: resolve Confirmed / Rejected / Pending / Unknown by read-back | CRMS | B | `FineractPostingMapper.Classify`, `ResolveAsync` | CBC.ORCH_F_... (8 cases); PO.CBS_008, CBS_009 | 7084cff2, ce4f7ac4 | Pass (test) |
| ORCH-G | Stage G: confirm GL entries | CRMS | B | `GlReconciliationService`, `GlJournalCheck` | GL.* | ce4f7ac4 | Pass (test) |
| ORCH-H | Stage H: sync the mirror through the confirmed-event path | CRMS | B | `ReconcileAsync` calls `LoanServicingSync` | PO.CBS_010_...; PTT.CBS_028_... | ce4f7ac4 | Pass (test) |
| ORCH-I | Stage I: notify the originating programme | CRMS | B | POSTING_STATUS_CHANGED (family POSTING) through `ServicingPortalEventWriter` | PTT.CBS_030_and_PM_TRACE_...; PC.PT_PENDING_... (both) | ce4f7ac4 | Pass (test) |
| INSTR | Instruction contract fields; immutable after submission except status | CRMS | B | `FinancialPostingInstruction` | PS.INSTR_... (both) | d0203883 | Pass (test) |
| GL-ASSESS | Establish how GL entries arise (core banking accounting rules, `/journalentries`) | CRMS | B | `Assessment` | Review: lr-013-posting.md part A | register commit | Done (document): docs/loan-repayment/lr-013-posting.md part A |
| GL-FIELDS | Per transaction: event type, mapping, debit/credit, currency, amount, dates, references, status | CRMS | B | `GlPostingReconciliation`, mapping accounts | GL.GL_FIELDS_journal_lines_outside_the_approved_account_mapping_are_held; PTT.FT_002_... | d0203883, ce4f7ac4 | Pass (test) |
| GL-BAL | Total debits = total credits; no hardcoded account numbers | CRMS | B | `GlJournalCheck` | GL.CBS_014_and_GL_BAL_...; GL.GL_BAL_the_check_reads_the_totals_not_core_bankings_reversed_flag | d0203883 | Pass (test) |
| REC4 | Four-way match: instruction, core banking transaction, GL entries, CRMS mirror | CRMS | B | `ReconcileAsync`; the nightly `ServicingReconciliationJob` GL step | GL.REC4_the_nightly_run_now_checks_the_gl_of_every_mirrored_transaction_including_ones_the_crms_did_not_post; PO.CBS_001_... | ce4f7ac4 | Pass (test). Closes the Wave A "GL never reconciled" gap, behind GlReconciliationEnabled |
| EXC-POST | Exception types (missing/duplicate posting or journal, wrong party/amount/currency, unknown, delayed GL, unbalanced) with owners; no synthetic entries | CRMS | B | 14 `ServicingExceptionType.Posting*`, `PostingExceptions` (owners Loan Operations or Financial Control); never cleared by the read-back | GL.*; PO.CBS_017, CBS_R001, CBS_008 | d0203883, ce4f7ac4 | Pass (test) |
| IDEM-POST | Unique instruction, durable key, unique CBS reference, outbox/inbox, restart, out-of-order, cross-instance protection | CRMS | B | unique indexes, `PostingFacilityLock`, concurrency tokens, the portal outbox | PO.CBS_006/007/021/022; CBC.IDEM_POST_*; PS.IDEM_POST_...; RealDb.* | ce4f7ac4 | Built, needs TEST check: check L (in-memory tests pass; cross-instance protection needs MySQL) |
| REV-POST | Reversal: original reference, reason, maker-checker, own instruction ID, CBS and GL confirmation | CRMS | D | FT-007 in `FinancialPostingOrchestrator`, POST /postings/{id}/reversal | PTT.FT_007_and_CBS_019_...; PTT.CBS_020_... (both) | ce4f7ac4, 7b11539b, af45a8a2 | Built, needs TEST check: the reversal posting passes (test); the LR-014 reversal case (reason codes, A = O - R - P, the compensation workflow) passes against the simulator (ReversalTests); check REV |
| TBL-POST | Tables: instruction, attempt, confirmation, GL reconciliation, exception, audit | CRMS | B | 7 new tables; the exception register reused | PO.*; PTT.CBS_030_... | ce4f7ac4, 9b507af6 | Pass (test); migration LoanRepaymentWaveB2 written, not yet applied (check A) |
| API-POST | Submit, status, CBS confirmation, GL confirmation, reconciliation, resolve unknown, reversal, exceptions, audit | CRMS | B | `PostingsController` | OpenApiDocumentTests | 7b11539b | Pass (test). Approving a reversal is the LR-012 approval of its request |
| PERM-POST | Permissions incl. account mappings under maker-checker; credentials secured; account details masked | CRMS | B | `PostingPermissions`, `PostingAccountMapping` | PC.PERM_POST_... (both); PS.PERM_POST_and_CBS_023_... | ce4f7ac4, d0203883 | Pass (test) |
| PROG-POST | Programme rules: RH-SHF consumes outcomes only; GMP exclusive offsets; CPF structure; NAPEIFP ESP borrower | CRMS | B | `PostingReadiness` (programme, portal source, no grain on corporate, CPF or NAPEIFP loans) | PC.PROG_POST_and_DOD_10_...; PO.CBS_024_...; NapeifpAdapterTests.NAP_010_A19_CHAN_ADP_021_PROG_POST_* | ce4f7ac4, 70742690, 4c34847a, a94426b9, e3425700 | Pass (test): the RH-SHF and GMP rules pass; CPF and NAPEIFP postings carry the facility's programme and grain is refused on both; a NAPEIFP bank transfer posts once through the shared route |
| PT-INPUT | Portal offset instruction carries allocation ID as source ID and idempotency key | Both | C | `PostingSourceSystem.RhshfPortal`; source unique per type | PC.PROG_POST_and_DOD_10_... | ce4f7ac4 | Partial: CRMS half passes; a grain reservation is keyed on allocationId, made only by the LR-007 grain allocation intake and answered by it on the LR-011 portal route (MixedRepaymentRequestTests.M1_the_portals_mixed_route_reserves_no_grain_itself_and_answers_a_reservation_already_held_once_per_allocation_id), and the LR-009 posting carries the allocation id as source and an externalId derived from the allocation (GrainRepaymentTests.GR_IDEM_the_allocation_externalId_is_fixed_valid_and_maps_back_to_its_allocation, 005e52f4); portal half not evidenced |
| PT-PENDING | Portal shows confirmed only on Reconciled; other states "pending with BOA" | Both | B | POSTING_STATUS_CHANGED `confirmed` only when reconciled | PC.PT_PENDING_... (both); PTT.CBS_030_... | ce4f7ac4 | Partial: CRMS half passes; portal half not evidenced |
| PT-REFS | CRMS sends instruction ID, CBS reference, GL reference and the separate statuses | CRMS | B | `PortalPostingPayload` | PTT.CBS_030_and_PM_TRACE_... | ce4f7ac4 | Pass (test) |
| PT-78FEED | Optional feed of confirmed disbursements to #78 LoanBooking (G3) | Both | B | FACILITY_BOOKED (Wave A) on the core-banking-confirmed disbursement, behind ServicingPortalEventsEnabled | FacilityPortalEventTests | dbc98be | Partial: the CRMS half is the existing FACILITY_BOOKED; portal half not evidenced |
| CBS-001 | Valid posting gets core banking confirmation | CRMS | B | `FinancialPostingOrchestrator` | PO.CBS_001_and_CBS_R001_a_valid_authorised_posting_is_confirmed_by_core_banking_and_reconciled | ce4f7ac4 | Pass (test) |
| CBS-002 | Missing approval blocked | CRMS | B | `IApprovalGate` | PO.CBS_002_and_CBS_R002_a_posting_whose_approval_is_not_complete_is_blocked | ce4f7ac4 | Pass (test) |
| CBS-003 | Wrong facility blocked | CRMS | B | `PostingReadiness` | PO.CBS_003_and_CBS_R003_a_posting_for_the_wrong_facility_is_blocked | ce4f7ac4 | Pass (test) |
| CBS-004 | Wrong borrower blocked | CRMS | B | `PostingReadiness` | PO.CBS_004_and_CBS_R004_a_posting_naming_another_borrower_is_blocked | ce4f7ac4 | Pass (test) |
| CBS-005 | Amount over approval blocked | CRMS | B | `IApprovalGate`, `PostingReadiness` | PO.CBS_005_and_CBS_R006_a_posting_above_the_approved_amount_is_blocked | ce4f7ac4 | Pass (test) |
| CBS-006 | Duplicate instruction: one posting | CRMS | B | unique source, approval and key | PO.CBS_006_and_CBS_R007_the_same_instruction_twice_gives_one_effective_posting; RealDb.CBS_006_and_DOD_04_... | ce4f7ac4 | Pass (test); the real-MySQL repeat is check L |
| CBS-007 | Concurrent requests: no double posting | CRMS | B | concurrency tokens, `PostingFacilityLock` | PO.CBS_007_concurrent_sends_of_one_instruction_do_not_double_post, CBS_007_never_two_postings_in_flight_on_one_loan; RealDb.CBS_007_* | ce4f7ac4 | Built, needs TEST check: check L (in-memory tests pass; the race needs MySQL) |
| CBS-008 | Timeout: Unknown with safe read-back | CRMS | B | `ResolveAsync` | PO.CBS_008_and_CBS_R008_... (both); PO.CBS_008_an_unknown_posting_is_not_resolved_..., PO.CBS_008_a_posting_still_being_sent_...; CBC.CBS_008_... | ce4f7ac4 | Pass (test) |
| CBS-009 | Core banking rejects: no confirmed repayment | CRMS | B | `FineractPostingMapper.Classify`, `ResolveAsync` | PO.CBS_009_core_banking_rejects_the_posting_and_no_repayment_is_confirmed, PO.CBS_009_a_rejected_posting_whose_read_back_failed_does_not_hold_the_loan_for_ever | ce4f7ac4 | Pass (test) |
| CBS-010 | Core banking confirms: correct event | CRMS | B | `ReconcileAsync` (mirror) | PO.CBS_010_a_confirmed_posting_is_mirrored_once_as_the_right_financial_event | ce4f7ac4 | Pass (test) |
| CBS-011 | Duplicate callback applied once | CRMS | B | `Confirm` is idempotent; mirror rows unique | PO.CBS_011_reading_the_same_confirmation_twice_applies_it_once | ce4f7ac4 | Pass (test) |
| CBS-012 | Missing GL: hold | CRMS | B | `GlReconciliationService` | GL.CBS_012_a_gl_journal_still_missing_is_delayed_then_missing_and_holds_the_posting | ce4f7ac4 | Pass (test) |
| CBS-013 | Duplicate journal: exception | CRMS | B | `GlJournalCheck` | GL.CBS_013_a_duplicated_gl_journal_is_a_reconciliation_exception | ce4f7ac4 | Pass (test) |
| CBS-014 | Unbalanced journal: exception | CRMS | B | `GlJournalCheck` | GL.CBS_014_and_GL_BAL_an_unbalanced_gl_journal_is_a_reconciliation_exception | ce4f7ac4 | Pass (test) |
| CBS-015 | Wrong mapping blocked | CRMS | B | `PostingReadiness` (mapping in force, version recorded); `FinancialPostingRepository.GetActiveMappingAsync` looks up the facility's specific programme code, then its canonical code, then all programmes (`SwitchProgrammes.LookupChain`) | PO.CBS_015_a_posting_with_no_approved_account_mapping_or_a_changed_one_is_blocked; ProgrammeMappingTests.* (an RH-SHF facility with ProgrammeCode RH-SHF-DRY-2026); ProgrammeLookupTests.* | ce4f7ac4, cdc0ce27 | Pass (test) |
| CBS-016 | Wrong currency blocked | CRMS | B | `PostingReadiness` | PO.CBS_016_and_CBS_R005_a_posting_in_the_wrong_currency_is_blocked | ce4f7ac4 | Pass (test) |
| CBS-017 | Amount mismatch: hold | CRMS | B | `ResolveAsync`, `ReconcileAsync` | PO.CBS_017_core_banking_posting_a_different_amount_holds_the_reconciliation | ce4f7ac4 | Pass (test) |
| CBS-018 | GL delayed: pending, not reconciled | CRMS | B | `GlPostingReconciliation.Record` (grace) | GL.CBS_018_and_CBS_R009_a_late_gl_journal_is_pending_not_reconciled_until_it_appears | ce4f7ac4 | Pass (test) |
| CBS-019 | Reversal: compensating posting | CRMS | D | FT-007 | PTT.FT_007_and_CBS_019_an_approved_reversal_undoes_the_repayment_and_keeps_its_history | ce4f7ac4 | Built, needs TEST check: simulator; core banking's undo on the sandbox is check AC |
| CBS-020 | Duplicate reversal: none | CRMS | D | one reversal per transaction; undo guards | PTT.CBS_020_a_duplicate_reversal_reverses_nothing_twice, CBS_020_an_undo_whose_answer_was_lost_is_never_sent_again | 7084cff2, ce4f7ac4 | Pass (test): the CRMS sends no second undo, in sequence and after a lost answer; two at once on MySQL is check AD |
| CBS-021 | Worker restart: safe recovery | CRMS | B | `ProcessAsync` (a stale Sending is read back) | PO.CBS_021_... (both); RealDb.CBS_021_... | ce4f7ac4 | Pass (test); the real-MySQL restart is check L |
| CBS-022 | Out-of-order callback: no stale overwrite | CRMS | B | `TakeReadBack` | PO.CBS_022_an_older_read_back_arriving_late_never_overwrites_a_newer_state | d0203883 | Pass (test) |
| CBS-023 | Maker self-approval denied | CRMS | B | `ApprovalEngine`, `PostingAccountMapping` | PO.CBS_023_a_maker_cannot_approve_their_own_mapping_or_their_own_money_request; PS.PERM_POST_and_CBS_023_... | d0203883 | Pass (test) |
| CBS-024 | Cross-programme access denied | CRMS | B | `PostingReadiness` | PO.CBS_024_a_posting_across_programmes_is_denied | ce4f7ac4 | Pass (test) |
| CBS-025 | Grain: correct CBS/GL reconciliation | CRMS | C | FT-003 | PTT.FT_003_and_CBS_025_... | ce4f7ac4 | Pass (test) for the posting; the grain intake (#11) is merged and posts through it (GrainOffsetTests.GMP_013_*, needs TEST check GMP) |
| CBS-026 | Cash: correct CBS/GL reconciliation | CRMS | C | FT-002 | PTT.FT_002_and_CBS_026_... | ce4f7ac4 | Pass (test) for the posting; the cash intake (#14) is merged and posts through it (CollectionRouteTests.CH_A_and_CH_F_*, needs TEST check CASH) |
| CBS-027 | Mixed: no over-settlement | CRMS | C | FT-004 | PTT.FT_004_and_CBS_027_... | ce4f7ac4 | Pass (test) for the posting; the LR-011 reservation adds the same guard at intake (ReservationTests.MIX_013_*; real MySQL is check MX) |
| CBS-028 | Replay: same projection | CRMS | B | `LoanServicingSync` through `ReconcileAsync` | PTT.CBS_028_reading_core_banking_again_gives_the_same_mirror_and_projection | ce4f7ac4 | Pass (test) |
| CBS-029 | Final settlement: all reconciled | CRMS | C | FT-010 | PTT.FT_010_and_CBS_029_... | ce4f7ac4 | Pass (test) |
| CBS-030 | Audit: full trace from origin to programme | CRMS | B | `FinancialPostingAudit`, `GetPostingDetailHandler` | PTT.CBS_030_and_PM_TRACE_a_5_million_repayment_is_traced_from_origin_to_programme | ce4f7ac4 | Pass (test) |
| L13-UAT | Staging UAT: disbursement, cash, grain, mixed, interest, charges, duplicate, timeout, GL delay, mismatch, reversal, settlement | BOA | E | `Certification` | UAT | — | Not done: needs the migration on TEST, BOA's mappings and BOA's testers; TEST check L is the CRMS's part |
| PM-TRACE | ₦5m example traced origin → approvals → CBS ref → GL → mirror → programme | CRMS | B | posting page, GET /api/crms/postings/{id} | PTT.CBS_030_and_PM_TRACE_... | ce4f7ac4, 7f2fa173 | Pass (test) |
| DOD-01 | CBS/GL architecture assessed | CRMS | B | `Assessment` | Review: lr-013-posting.md part A | register commit | Done (document): docs/loan-repayment/lr-013-posting.md part A |
| DOD-02 | Posting ownership documented | CRMS | B | `Assessment` | Review: lr-013-posting.md ownership matrix | register commit | Done (document): docs/loan-repayment/lr-013-posting.md ownership matrix |
| DOD-03 | Approvals enforced | CRMS | B | `IApprovalGate` | PO.CBS_002_...; PC.ORCH_B_and_DOD_03_... | ce4f7ac4 | Pass (test) |
| DOD-04 | Duplicate posting prevented | CRMS | B | unique indexes, externalId | PO.CBS_006_...; RealDb.CBS_006_and_DOD_04_... | ce4f7ac4 | Pass (test) for a repeated instruction; the race is CBS-007 (check L) |
| DOD-05 | Unknown outcomes resolved safely | CRMS | B | `ResolveAsync`, `ResolveUnknownAsNotPostedAsync` | PO.CBS_008_and_CBS_R008_... (both) | ce4f7ac4 | Pass (test) |
| DOD-06 | CBS confirmation independently verified | CRMS | B | `ResolveAsync` | PO.CBS_R001_a_success_answer_core_banking_cannot_show_is_never_confirmed | ce4f7ac4 | Pass (test) |
| DOD-07 | GL entries reconcile | CRMS | B | `GlReconciliationService` | GL.* | ce4f7ac4 | Pass (test) |
| DOD-08 | Mirror reflects confirmed events once | CRMS | B | `ReconcileAsync` | PO.CBS_010_..., CBS_011_... | ce4f7ac4 | Pass (test) |
| DOD-09 | Reversals keep history | CRMS | D | FT-007 | PTT.FT_007_and_CBS_019_... | ce4f7ac4, a1e2e6b6 | Pass (test) for the posting and the LR-014 workflow (ReversalTests.REV_R004_and_REV_R001_*) |
| DOD-10 | Cross-programme boundaries intact | CRMS | B | `PostingReadiness` | PO.CBS_024_...; PC.PROG_POST_and_DOD_10_... | ce4f7ac4 | Pass (test) |
| DOD-11 | Real-database concurrency tests pass | CRMS | B | `PostingOrchestratorRealDbTests` | RealDb.* | 7979bee3 | Partial: written; they run only with CRMS_REALDB_TESTS=1 (no Docker on this machine); TEST check L covers the same guards |
| DOD-12 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not done: BOA's |
| DOD-13 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not done: BOA's; every switch stays off |

## LR-014 (#18): reversals, cancellations and exception management

Core banking has no double-reverse guard and no check that a transaction belongs to the loan named, so
the CRMS enforces both with its own constraints before any undo call. The issue's rules are REV-001 to
REV-012 and its tests REV-001 to REV-030; the rules carry an `R` here.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| RC-001 | Unposted cancellation keeps the instruction and reason | CRMS | D | `FinancialCorrectionService` (cancellation), `CancellationEligibilityService` | CancellationTests.REV_001_and_RC_001_and_CANC_WF_and_DOD_02_*, REV_001_an_approval_no_posting_has_used_yet_* | af45a8a2, 4ec97494 | Pass (test) |
| RC-002 | Submitted but unconfirmed: resolve the outcome first, never cancel | CRMS | D | `CancellationEligibilityService`, `CorrectionPostingHolds` | CancellationTests.REV_002_and_RC_002_*, REV_002_a_cancellation_whose_posting_went_out_first_*, CorrectionHoldTests.CANC_WF_turning_FinancialReversalEnabled_off_* | af45a8a2, 4ec97494, eddd9056 | Pass (test); since eddd9056 a pending cancellation holds its posting whatever FinancialReversalEnabled says |
| RC-003 | Confirmed: reversal or compensating transaction | CRMS | D | `FinancialCorrectionService`, FT-007 | ReversalTests.REV_003_and_RC_003_*, CancellationTests.RC_003_* | af45a8a2, a1e2e6b6 | Built, needs TEST check: passes against the simulator; core banking's undo on BOA's sandbox is check REV step 2 |
| RC-004 | Partial reversal only if core banking and policy allow | BOA | D | FT-007 with `ReplacementAmount` (core banking's adjust), `ReversalEligibilityService`; the original keeps `StandingAmount` and `StandingCbsTransactionId` | ReversalTests.REV_004_and_RC_004_*, REV_004_a_second_partial_*, REV_014_*, PartialReversalReaderTests.RC_004_* | 10d572cd, a1e2e6b6, ffb9af15 | Built, needs TEST check: core banking supports it (adjust, read in the core banking source); the simulator passes; grain is refused by default (tonnes cannot be split) until BOA decides. Since ffb9af15 a partly reversed original stays Confirmed with what stands recorded on it, and cash reconciliation, the portal's receipt, the reservation ledger and the reversal routes all take what stands |
| RC-005 | Duplicate: investigation workflow, never auto-reverse | CRMS | D | `FinancialExceptionService.RaiseAsync` (CorrectionDuplicateSuspected) | ExceptionRegisterTests.XFIELDS_and_RC_005_* | af45a8a2, 4ec97494 | Pass (test) |
| RC-006 | Reconciliation exception resolved on authoritative evidence | CRMS | D | `ServicingReconciliationException.ConfirmResolve` (evidence when money is at stake), `Close` | ExceptionRegisterTests.XLIFE_and_XEVID_and_RC_006_* | 10d572cd, 4ec97494 | Pass (test) |
| RC-007 | Metadata correction is not a financial reversal | CRMS | D | `FinancialCorrectionService.RecordAdministrativeAsync` | CancellationTests.RC_007_*, CorrectionRequestTests.RC_001_a_cancellation_names_what_it_stops_and_RC_007_* | af45a8a2, 4ec97494 | Pass (test) |
| REV-R001 | Original transaction immutable | CRMS | D | `FinancialCorrectionRequest` (never edits the original), mirror | ReversalTests.REV_R004_and_REV_R001_*, CorrectionRequestTests.REV_R001_* | 10d572cd, a1e2e6b6 | Pass (test) |
| REV-R002 | Core banking/GL confirms the reversal | CRMS | D | FT-007 read-back, `GlReconciliationService` | ReversalTests.REV_003_and_RC_003_and_REV_R002_* | a1e2e6b6 | Built, needs TEST check: simulator; core banking's own read-back is check AC |
| REV-R003 | LR-012 maker-checker before execution | CRMS | D | `Corrections`, `ApprovalEngine` (Reversal all four, CorrectionCancellation FC pair, Adjustment all four) | ReversalTests.REV_003_and_RC_003_and_REV_R002_and_REV_R003_*, INV_05_and_AC_06_* | af45a8a2, a1e2e6b6 | Pass (test). Four different people on TEST is check AC |
| REV-R004 | References the original and its core banking reference | CRMS | D | `FinancialCorrectionRequest` (OriginalReference, Root and Target CBS ids, ConfirmedCbsReference) | ReversalTests.REV_R004_and_REV_R001_* | 10d572cd, a1e2e6b6 | Pass (test) |
| REV-R005 | No duplicate reversal (CRMS unique constraint) | CRMS | D | unique `ActiveSlotKey` (correction), unique `ReversalSlot` (instruction) | ReversalTests.REV_006_and_REV_R005_*, ReversalRealDbTests.REV_006_and_REV_R005_*, CorrectionRequestTests.REV_R005_* | 10d572cd, 55ec66ac | Built, needs TEST check: in-memory passes; the real-MySQL tests are written and the migration exists (`LoanRepaymentWaveD1`, 8a4c2536), but they need Docker and have not run (check REV step 1, check AD) |
| REV-R006 | Cumulative reversal ≤ remaining reversible amount | CRMS | D | `FinancialCorrectionRequest.Create`, `ReversalEligibilityService` | ReversalTests.REV_005_and_REV_R006_and_REV_R012_*, CorrectionRequestTests.PARTIAL_and_REV_R006_* | 10d572cd, a1e2e6b6 | Pass (test) |
| REV-R007 | Timeout never triggers a second reversal under a new identity | CRMS | D | one FT-007 per correction (source = correction reference), read-back | ReversalTests.REV_008_and_REV_R007_and_DOD_06_* | a1e2e6b6 | Built, needs TEST check: simulator (timeout after commit) |
| REV-R008 | Mirror compensated exactly once | CRMS | D | `Corrections`, `TxnReadback` | ReversalTests.REV_010_and_REV_R008_and_DOD_09_*, ReversalRealDbTests.REV_023_and_DOD_09_* | a1e2e6b6, 55ec66ac | Built, needs TEST check: in-memory passes; real-MySQL test written |
| REV-R009 | GL reconciliation of the reversal | CRMS | D | `FinancialPostingOrchestrator.ReconcileAsync` (reversal and replacement journals) | ReversalTests.REV_028_and_REV_R009_* | 10d572cd, a1e2e6b6 | Built, needs TEST check: simulator's journals; core banking's accounting rules on TEST |
| REV-R010 | Programme records reflect the outcome and keep history | Both | D | `CorrectionEventEnricher` (correction block on REPAYMENT_REVERSED and the replacement's REPAYMENT_CONFIRMED) | ReversalTests.REV_024_and_PT_REVVER_* | a1e2e6b6 | Partial: CRMS half passes (test); portal half not evidenced |
| REV-R011 | Reversed grain offset does not auto-release quantity | Both | D | `GrainOffsetService.FollowCorrectionReversalAsync`, `ReversedGrainRelease` | CorrectionChannelTests.REV_013_and_TYPE_GRAIN_and_REV_R011_* | af45a8a2, 4a155b23 | Partial: CRMS half passes (test, simulator); portal half not evidenced |
| REV-R012 | No negative residual | CRMS | D | `FinancialCorrectionRequest.Create` | ReversalTests.REV_005_*, CorrectionRequestTests.REV_R012_* | 10d572cd, a1e2e6b6 | Pass (test) |
| CANC-WF | Cancellation A–E: request, eligibility, approval, cancel, audit (incl. released reservations) | CRMS | D | `FinancialCorrectionService` (CancelAsync), `CorrectionPostingHolds` | CancellationTests.REV_001_*, CANC_WF_*, CorrectionHoldTests.CANC_WF_turning_FinancialReversalEnabled_off_* | af45a8a2, 4ec97494, eddd9056 | Pass (test) |
| REV-WF | Reversal A–I: request, eligibility, MC, durable instruction, execute via LR-013, resolve, compensate, reconcile, notify | CRMS | D | `FinancialCorrectionService` (StepAsync, WithdrawAsync), `CorrectionPostingHolds.StopReasonAsync`, `CorrectionWorkerBackgroundService` | ReversalTests.REV_003_and_RC_003_and_REV_R002_and_REV_R003_and_REV_WF_*, CorrectionHoldTests.REV_WF_* | af45a8a2, a1e2e6b6, 4453d614 | Built, needs TEST check: every stage passes against the simulator; checks REV and AC on TEST. Since 4453d614 a withdrawal racing the worker leaves no posting that is sent, and a correction whose posting is raised can no longer be withdrawn |
| PARTIAL | A = O − R − P; A ≥ 0; proposed ≤ A; pending not confirmed; release only on rejection | CRMS | D | `FinancialCorrectionRequest.Reversible`, `ReversalEligibilityService`, `ActiveSlotKey` | CorrectionRequestTests.PARTIAL_and_REV_R006_*, ReversalTests.REV_004_*, REV_009_*, ReversalRealDbTests.REV_007_*, PartialReversalReaderTests.REV_004_a_second_partial_reversal_names_the_root_* | 10d572cd, a1e2e6b6, 55ec66ac, 537114b0 | Built, needs TEST check: rules pass (test); the concurrent case needs the real-MySQL run. Since 537114b0 every reversal in a chain names the root repayment, never an earlier reversal |
| BELONGS | Transaction must belong to the loan named before undo | CRMS | D | `ReversalEligibilityService` (read-back now, mirror), orchestrator (mirror guard), `AdjustLoanTransactionAsync` (read first) | ReversalTests.REV_020_and_BELONGS_* | 10d572cd, a1e2e6b6 | Pass (test) |
| TYPE-CASH | Cash reversal or chargeback: verify, compensate, restore obligation, keep bank refs | CRMS | D | `Corrections`, `CollectionRouteService.RequestReturnedCreditReversalAsync`, `CashReconciliationService` (partly reversed postings) | ReversalTests.REV_012_and_TYPE_CASH_*, CorrectionChannelTests.CS_REV_and_DOD_09_*, PartialReversalReaderTests.RC_004_and_CS_REV_* | af45a8a2, 4a155b23, ffb9af15, 537114b0 | Built, needs TEST check: simulator |
| TYPE-GRAIN | Grain offset reversal keeps exclusivity; quantity reuse only by separate decision | Both | D | `Corrections`, `GrainOffsetService` | CorrectionChannelTests.REV_013_and_TYPE_GRAIN_* | 4a155b23 | Partial: CRMS half passes (simulator); portal half not evidenced |
| TYPE-MIXED | Mixed: reverse only the affected component; reassess excess | CRMS | D | `Corrections` (one component's instruction), `ExcessValueService.CoordinateAsync` after confirmation | ReversalTests.REV_014_and_TYPE_MIXED_*, PartialReversalReaderTests.RC_004_and_MX_REV_* | a1e2e6b6, ffb9af15 | Built, needs TEST check: simulator. A partial reversal no longer marks the whole reservation reversed (ffb9af15) |
| TYPE-INT | Interest and charge corrections under LR-004 policy without rewriting history | CRMS | D | `FinancialCorrectionService.RequestAdjustmentAsync` (FT-008 goodwill credit) | ReversalTests.REV_015_and_TYPE_INT_*, REV_016_and_TYPE_INT_* | af45a8a2, a1e2e6b6 | Built, needs TEST check: simulator; BOA's goodwill-credit accounting on TEST. Waivers are not used (no externalId to read back) |
| XREG | Exception register categories (PostingUnknown to HistoricalDataConflict) | CRMS | D | `FinancialExceptionCategories`, `CorrectionRaisedByStaff` | ExceptionRegisterTests.XREG_* | 10d572cd, 4ec97494 | Pass (test) |
| XFIELDS | Exception fields: reference, source, severity, exposure, owner, evidence, resolution, approval, closure | CRMS | D | `ServicingReconciliationException` (register columns) | ExceptionRegisterTests.XFIELDS_and_RC_005_* | 10d572cd, 4ec97494 | Pass (test) |
| XLIFE | Lifecycle Open to Closed plus Reopened; closure needs evidence | CRMS | D | `ServicingReconciliationException` (Assign … Reopen; Clear sets the Resolved stage), `FinancialExceptionService`; `LoanRepaymentWaveD1` moves already resolved or cleared rows to Resolved | ExceptionRegisterTests.XLIFE_*, CorrectionRequestTests.XLIFE_and_XEVID_*, CorrectionRequestTests.XLIFE_the_stage_follows_the_status_* | 10d572cd, 4ec97494, 43030d58 | Pass (test); the migration's back-fill of old rows is check AB on TEST |
| XEVID | Evidence with content hash, uploader, time; never deleted | CRMS | D | `FinancialExceptionEvidence`, `ExceptionEvidenceTypes` (allowed kinds), the evidence download route (attachment, nosniff, access logged) | ExceptionRegisterTests.XEVID_*, ReversalRealDbTests.XEVID_* | 10d572cd, 4ec97494, 22bb7626 | Pass (test); the download headers are set by the route, seen in a browser on TEST (check AB step 7) |
| API-COR | Cancellation, reversal, eligibility, approve/reject, status, resolve, exceptions, assign, evidence, close, audit | CRMS | D | `CorrectionsController`, `FinancialExceptionsController` | OpenApiDocumentTests | cd64d471 | Pass (test). Approve and reject are the LR-012 approval of the correction's request |
| PERM-COR | Maker cannot self-approve; limits; evidence traced; no deletion; programme scope | CRMS | D | `CorrectionPermissions`, `FinancialExceptionRoles`, `ApprovalEngine` | ReversalTests.REV_017_*, REV_018_*, REV_025_*, ExceptionRegisterTests.PERM_COR_* | af45a8a2, a1e2e6b6, 4ec97494 | Partial: no self-approval, evidence tracing and no deletion pass (test); programme scope as REV-025 (the correction roles are bank-wide); stage limits are the LR-012 limits (unset until BOA decides) |
| CONC-COR | Unique correction and original refs, reservations, callbacks, restart, out-of-order, no duplicate compensation | CRMS | D | `ActiveSlotKey`, `ReversalSlot`, `IdempotencyKey`, concurrency tokens | ReversalTests.REV_023_*, REV_024_*, ReversalRealDbTests.* | 10d572cd, 55ec66ac | Built, needs TEST check: in-memory passes; the real-MySQL tests are written and the migration exists (`LoanRepaymentWaveD1`, 8a4c2536), but they need Docker and have not run (check AD) |
| PT-REVVER | Correction events versioned so the portal can order them | CRMS | D | Repayment family versions, correction `revision` | ReversalTests.REV_024_and_PT_REVVER_* | a1e2e6b6 | Pass (test) |
| PT-REVREF | Portal stores its own reversal bank reference (portal fix) | Portal | — | `Portal` | Portal suite | — | Not started (portal) |
| PM-NET | ₦1,000,000 with ₦400,000 reversed shown as original + linked reversal, net ₦600,000 | CRMS | D | `CorrectionQueries.CorrectedRepaymentsAsync`, `RepaymentsTab` | ReversalTests.REV_004_and_RC_004_and_PARTIAL_and_PM_NET_* | a1e2e6b6, c3d4de33 | Built, needs TEST check: the figures pass against the simulator; the Repayments tab in a browser on TEST |
| REV-001 | Unposted cancel controlled | CRMS | D | `Corrections` | CancellationTests.REV_001_* | 4ec97494 | Pass (test) |
| REV-002 | Unknown outcome: cancel blocked | CRMS | D | `Corrections` | CancellationTests.REV_002_* | 4ec97494 | Pass (test) |
| REV-003 | Confirmed: compensating posting | CRMS | D | `Corrections` | ReversalTests.REV_003_* | a1e2e6b6 | Built, needs TEST check: simulator |
| REV-004 | Partial: correct residual | CRMS | D | `Corrections` | ReversalTests.REV_004_*, PartialReversalReaderTests.REV_004_* | a1e2e6b6, 537114b0 | Built, needs TEST check: simulator (adjust) |
| REV-005 | Over original rejected | CRMS | D | `Corrections` | ReversalTests.REV_005_* | a1e2e6b6 | Pass (test) |
| REV-006 | Duplicate: once | CRMS | D | `Corrections` | ReversalTests.REV_006_*, ReversalRealDbTests.REV_006_* | a1e2e6b6, 55ec66ac | Built, needs TEST check: in-memory passes; real-MySQL run outstanding (check AD) |
| REV-007 | Concurrent: no over-reversal | CRMS | D | `Corrections` | ReversalRealDbTests.REV_007_* | 55ec66ac | Built, needs TEST check: real-MySQL test written, not run (no Docker here); the migration exists (`LoanRepaymentWaveD1`, 8a4c2536) (check AD) |
| REV-008 | Timeout: Unknown with read-back | CRMS | D | `Corrections` | ReversalTests.REV_008_* | a1e2e6b6 | Built, needs TEST check: simulator |
| REV-009 | Rejected: original kept | CRMS | D | `Corrections` | ReversalTests.REV_009_* | a1e2e6b6 | Built, needs TEST check: simulator |
| REV-010 | Confirmed: mirror compensated | CRMS | D | `Corrections` | ReversalTests.REV_010_* | a1e2e6b6 | Built, needs TEST check: simulator |
| REV-011 | GL missing: hold | CRMS | D | `Corrections` | ReversalTests.REV_011_* | a1e2e6b6 | Built, needs TEST check: simulator (late journal) |
| REV-012 | Cash: balance restored | CRMS | D | `Corrections` | ReversalTests.REV_012_* | a1e2e6b6 | Built, needs TEST check: simulator |
| REV-013 | Grain: exclusivity kept | Both | D | `Corrections` | CorrectionChannelTests.REV_013_* | 4a155b23 | Partial: CRMS half passes (simulator); portal half not evidenced |
| REV-014 | Mixed partial: only the affected source | CRMS | D | `Corrections` | ReversalTests.REV_014_* | a1e2e6b6 | Built, needs TEST check: simulator |
| REV-015 | Interest correction | CRMS | D | `Corrections` | ReversalTests.REV_015_* | a1e2e6b6 | Built, needs TEST check: simulator; goodwill-credit accounting on TEST |
| REV-016 | Charge correction | CRMS | D | `Corrections` | ReversalTests.REV_016_* | a1e2e6b6 | Built, needs TEST check: simulator |
| REV-017 | Self-approval denied | CRMS | D | `ApprovalEngine` | ReversalTests.REV_017_and_PERM_COR_* | a1e2e6b6 | Pass (test) |
| REV-018 | Unauthorised officer denied | CRMS | D | `ApprovalEngine`, `CorrectionPermissions` | ReversalTests.REV_018_and_PERM_COR_* | a1e2e6b6 | Pass (test) |
| REV-019 | Wrong borrower rejected | CRMS | D | `Corrections` | ReversalTests.REV_019_* | a1e2e6b6 | Pass (test) |
| REV-020 | Wrong facility rejected | CRMS | D | `Corrections` | ReversalTests.REV_020_and_BELONGS_* | a1e2e6b6 | Pass (test) |
| REV-021 | Duplicate exception deduplicated or linked | CRMS | D | `Corrections` | ExceptionRegisterTests.REV_021_* | 4ec97494 | Pass (test) |
| REV-022 | Close without evidence denied | CRMS | D | `Corrections` | ExceptionRegisterTests.REV_022_and_DOD_11_* | 4ec97494 | Pass (test) |
| REV-023 | Restart safe | CRMS | D | `Corrections` | ReversalTests.REV_023_*, ReversalRealDbTests.REV_023_* | a1e2e6b6, 55ec66ac | Built, needs TEST check: in-memory passes; real-MySQL run outstanding |
| REV-024 | Out-of-order: no stale overwrite | CRMS | D | `Corrections` (forward-only status), orchestrator `TakeReadBack`, family versions | ReversalTests.REV_024_and_PT_REVVER_* | a1e2e6b6 | Partial: the CRMS half passes (test); the portal's ordering is not evidenced |
| REV-025 | Cross-programme denied | CRMS | D | `Corrections` | ReversalTests.REV_025_and_DOD_12_* | a1e2e6b6 | Partial: a request naming another programme than the facility's is refused (test), but the programme is the caller's optional word. The correction roles (FC maker and checker, GM Finance, disbursement officer) are bank-wide: the CRMS holds no per-user programme scope for them to enforce (the portfolio's programme grants cover only ProgrammeManager and RecoveryOfficer). Needs BOA to say whether correction roles are programme-scoped |
| REV-026 | Replay: full reconstruction | CRMS | D | `CorrectionQueries.CorrectedRepaymentsAsync` (from stored records only) | ReversalTests.REV_026_and_REV_030_* | a1e2e6b6 | Pass (test) |
| REV-027 | CBS reconciliation: no differences | CRMS | D | `NightlyRecon` | ReversalTests.REV_027_and_DOD_08_* | a1e2e6b6 | Built, needs TEST check: simulator |
| REV-028 | GL balanced | CRMS | D | `Corrections` | ReversalTests.REV_028_and_REV_R009_* | a1e2e6b6 | Built, needs TEST check: simulator's journals |
| REV-029 | Reversal after settlement: controlled reopening | CRMS | D | `CreditFacility.ReopenAfterReversal` | ReversalTests.REV_029_* | 10d572cd, a1e2e6b6 | Built, needs TEST check: simulator (core banking reopening a closed loan on undo) |
| REV-030 | Audit: full trace | CRMS | D | `FinancialCorrectionAudit`, approval events, posting audit | ReversalTests.REV_026_and_REV_030_* | a1e2e6b6 | Pass (test) |
| DOD-01 | Existing reversal capabilities assessed | CRMS | D | `Assessment` | Review: docs/loan-repayment/assessment/lr-014-corrections-assessment.md | 75c9e995 | Done (document): docs/loan-repayment/assessment/lr-014-corrections-assessment.md (Deliverables A to D); BOA's review is outstanding |
| DOD-02 | Unposted cancellations controlled | CRMS | D | `Corrections` | CancellationTests | 4ec97494 | Pass (test) |
| DOD-03 | Confirmed postings need authorised reversal | CRMS | D | `Corrections` | ReversalTests.REV_003_*, CancellationTests.RC_003_* | a1e2e6b6 | Pass (test) |
| DOD-04 | Partial reversals within reversible amount | CRMS | D | `Corrections` | ReversalTests.REV_005_*, ReversalRealDbTests.REV_007_* | a1e2e6b6, 55ec66ac | Built, needs TEST check: rules pass (test); concurrent case needs the real-MySQL run |
| DOD-05 | Duplicate reversals prevented | CRMS | D | `Corrections` | ReversalTests.REV_006_*, ReversalRealDbTests.REV_006_* | a1e2e6b6, 55ec66ac | Built, needs TEST check: as REV-006 (check AD) |
| DOD-06 | Unknown outcomes resolved safely | CRMS | D | `Corrections` | ReversalTests.REV_008_* | a1e2e6b6 | Built, needs TEST check: simulator |
| DOD-07 | Maker-checker enforced | CRMS | D | `ApprovalEngine` | ReversalTests.REV_017_*, REV_018_*, ExceptionRegisterTests.PERM_COR_* | a1e2e6b6, 4ec97494 | Pass (test) |
| DOD-08 | CBS and GL reversal outcomes reconcile | CRMS | D | `Corrections` | ReversalTests.REV_027_*, REV_028_* | a1e2e6b6 | Built, needs TEST check: simulator |
| DOD-09 | Mirror compensation applied once | CRMS | D | `Corrections` | ReversalTests.REV_010_*, ReversalRealDbTests.REV_023_and_DOD_09_* | a1e2e6b6, 55ec66ac | Built, needs TEST check: in-memory passes; real-MySQL run outstanding |
| DOD-10 | Grain exclusivity intact | Both | D | `Corrections` | CorrectionChannelTests.REV_013_and_TYPE_GRAIN_and_REV_R011_and_DOD_10_* | 4a155b23 | Partial: CRMS half passes (simulator); portal half not evidenced |
| DOD-11 | Exceptions need evidence to close | CRMS | D | `Corrections` | ExceptionRegisterTests.REV_022_and_DOD_11_* | 4ec97494 | Pass (test) |
| DOD-12 | Cross-programme boundaries intact | CRMS | D | `Corrections` | ReversalTests.REV_025_and_DOD_12_* | a1e2e6b6 | Partial: as REV-025 |
| DOD-13 | Real-database concurrency tests pass | CRMS | D | `Corrections` | ReversalRealDbTests | 55ec66ac | Built, needs TEST check: written; not run here (no Docker); the migration exists (`LoanRepaymentWaveD1`, 8a4c2536); check REV step 1 |
| DOD-14 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| DOD-15 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-015 (#19): historical FAC onboarding and opening-balance certification

The portal holds no production loan data (17 Nov baseline), so every historical facility comes from
core banking and the CRMS; the portal supplies an EOP and credit-case evidence pack only.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| HFC-001 | Booked in core banking: link and reconcile | CRMS | D | `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding`, `ActivateHistoricalFacilityHandler`, `HistoricalLinkSteps.Link`, `CreditFacility.RecordCertifiedOpening` | HistoricalOnboardingLr015Tests.HFC_001_and_HIST_001_and_H_ID_and_DOD_01_*; HistoricalOnboardingLr015Tests.HIST_024_and_DOD_11_and_H_ACT_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HFC-002 | Credit approved, no booking: hold, no opening balance | CRMS | D | `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding` | HistoricalOnboardingLr015Tests.HFC_002_and_HIST_002_and_DOD_02_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HFC-003 | Financing evidence without attribution: reconciliation hold | Both | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` (HistoricalUnclassifiedFinancing) | HistoricalOnboardingLr015Tests.HIST_014_and_HFC_003_* | c3b27e66, ff3f98a7, 7fa98e35 | Partial: CRMS half passes (test); portal half not evidenced (the portal's HFC-003 pre-classification) |
| HFC-004 | Fully settled: keep history, certify zero | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot`, `ActivateHistoricalFacilityHandler`, `HistoricalLinkSteps.Link`, `CreditFacility.RecordCertifiedOpening` | HistoricalOnboardingLr015Tests.HIST_025_and_HFC_004_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HFC-005 | Duplicate or conflicting: investigate first | CRMS | D | `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding`, `AssignHistoricalLoanToCaseHandler` | HistoricalOnboardingLr015Tests.HFC_005_and_HIST_003_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HFC-006 | EOP with no financial authority: history only, no liability | Both | D | `ReceiveHistoricalEvidencePackHandler`, `HistoricalEvidencePack`, `AttachHistoricalEvidenceFileHandler`, `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding` | HistoricalOnboardingLr015Tests.HFC_006_and_H_PROG_and_H_PACK_* | c3b27e66, ff3f98a7, 7fa98e35 | Partial: CRMS half passes (test); portal half not evidenced (the portal's HFC-006 pre-classification) |
| H-FLOW | Nine steps: identify, discover, evidence, reconstruct, discrepancies, IC, FC, activate, reconcile | CRMS | D | `Servicing/Historical/*` (discover, evidence, reconstruct, certify, activate, after-activation check in the nightly run) | HistoricalOnboardingLr015Tests.HIST_030_and_H_FLOW_*; HistoricalOnboardingLr015Tests.HIST_017_HIST_018_H_CUT_DOD_07_DOD_12_* | c3b27e66, ff3f98a7, 7fa98e35, dae38789 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| H-SOT | Source-of-truth matrix per financial component | CRMS | D | `docs/loan-repayment/assessment/lr-015-source-of-truth.md` | Review | 12ad052e | Done (document) |
| H-ID | Identity per facility (FAC, borrower, programme, season, EOP, application, offer, facility, CBS ref, cutover); never by name, phone or narration | CRMS | D | `HistoricalFacilityOnboarding` (FAC, case, programme, season, EOP, offer, facility, loan, currency, cutover), `AssignHistoricalLoanToCaseHandler` | HistoricalOnboardingLr015Tests.HFC_001_and_HIST_001_and_H_ID_and_DOD_01_*; HistoricalOnboardingLr015Tests.HIST_004_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| H-BAL | Reconstruct limit, drawn, outstanding, accrued, posted interest, charges, due, overdue, unapplied, repaid, reversed | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_011_H_F1_H_F2_H_F3_H_BAL_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| H-F1 | Opening principal = confirmed drawn − confirmed principal repaid + authorised adjustments | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_011_H_F1_H_F2_H_F3_H_BAL_*; HistoricalOnboardingLr015Tests.HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| H-F2 | Opening total = principal + posted unpaid interest + approved charges + other authorised | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_011_H_F1_H_F2_H_F3_H_BAL_*; HistoricalOnboardingLr015Tests.HIST_012_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| H-F3 | Accrued interest held separately; never double-counted | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_011_H_F1_H_F2_H_F3_H_BAL_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| H-CUT | Cutover cutoffs, watermark, effective and activation dates; nothing counted twice | BOA | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot`, policy `HistoricalCutoverDate`, `CreditFacility.InCertifiedOpening`, `LoanServicingSync` | HistoricalOnboardingLr015Tests.HIST_017_HIST_018_H_CUT_DOD_07_DOD_12_*; HistoricalOnboardingLr015Tests.H1_* | c3b27e66, ff3f98a7, 7fa98e35 | Partial: the cutover date is a two-person setting and the watermark is taken at the snapshot (tests pass against the simulator); BOA has not set the date (H1), and late arrivals and reversals use the defaults (counted once as a new event, held for a person) |
| H-SUPP | Supplier financing figures kept separate; no tranche twice; payments not drawdowns | Both | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` (SupplierFinancingTotal, never drawn principal) | HistoricalOnboardingLr015Tests.HIST_013_and_DOD_05_and_H_SUPP_and_H_DUP_* | c3b27e66, ff3f98a7, 7fa98e35 | Partial: CRMS half passes (test); portal half not evidenced |
| H-REPAY | Cash, grain, mixed, partial, reversals reconciled; unverified repayments never reduce opening | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| H-DUP | Durable source references and unique (source system, source record ID) | CRMS | D | `HistoricalSourceClaim` unique (SourceSystem, SourceRecordId); one onboarding per loan and per case; one pack per (Source, PackId) | HistoricalOnboardingLr015Tests.H_TBL_and_H_DUP_and_DOD_13_*; HistoricalOnboardingLr015Tests.HIST_013_and_DOD_05_and_H_SUPP_and_H_DUP_*; HistoricalOnboardingRealDbTests.H_DUP_* | c3b27e66, ff3f98a7, 7fa98e35, 12ad052e | Built, needs TEST check: the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| H-CERT | Certification A–H: prepare, reconstruct, reconcile, IC maker, IC checker, FC maker, FC checker, activate | CRMS | D | `SubmitOpeningBalanceCertificationHandler`, `DecideOpeningBalanceCertificationHandler`, `OpeningBalanceCertification`, action `HistoricalOpeningCertification` | HistoricalOnboardingLr015Tests.H_CERT_and_H_REC_and_DOD_08_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test). Four different people on TEST is check AE |
| H-MC | No self-approval; immutable snapshot; material change needs recertification; every decision audited | CRMS | D | `SubmitOpeningBalanceCertificationHandler`, `DecideOpeningBalanceCertificationHandler`, `OpeningBalanceCertification`, action `HistoricalOpeningCertification`, `HistoricalCertificationSteps.SupersedeAsync` | HistoricalOnboardingLr015Tests.HIST_021_*; HistoricalOnboardingLr015Tests.HIST_022_*; HistoricalOnboardingLr015Tests.H_MC_*; HistoricalOnboardingLr015Tests.HIST_023_and_H_MC_and_DOD_10_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| H-REC | Certification record with snapshot hash, IC and FC references, version | CRMS | D | `OpeningBalanceCertification` (snapshot hash, IC and FC references, version, figures, cutover, watermark) | HistoricalOnboardingLr015Tests.H_CERT_and_H_REC_and_DOD_08_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| H-ACT | Activation: verify, prevent duplicates, create projection, publish event; no new CBS disbursement or GL posting | CRMS | D | `ActivateHistoricalFacilityHandler`, `HistoricalLinkSteps.Link`, `CreditFacility.RecordCertifiedOpening`, `LoanServicingSync` (projection), `ServicingPortalEventWriter` (OpeningCertified) | HistoricalOnboardingLr015Tests.HIST_024_and_DOD_11_and_H_ACT_*; HistoricalOnboardingRealDbTests.HIST_028_DOD_11_DOD_13_H_ACT_* | c3b27e66, ff3f98a7, 7fa98e35, 12ad052e | Built, needs TEST check: activation links once and posts nothing against the simulator (test passes); the two-host race is MySQL's (check HIST steps 4 and 5) |
| H-EXC | Exceptions (missing mapping, duplicates, mismatches, overlap, late arrival, GL difference) | CRMS | D | `ServicingExceptionType.Historical*` (20 types) in the one register, `HistoricalOnboardingService.SyncExceptionsAsync` | HistoricalOnboardingLr015Tests.H_EXC_*; HistoricalOnboardingLr015Tests.HIST_019_*; HistoricalOnboardingLr015Tests.HIST_020_* | c3b27e66, ff3f98a7, 7fa98e35, dae38789 | Pass (test) |
| H-TBL | Tables: onboarding, snapshot, source attribution, certification, exception, audit | CRMS | D | `HistoricalFacilityOnboardings`, `HistoricalFinancialSnapshots`, `HistoricalSourceAttributions`, `OpeningBalanceCertifications`, the one exception register, `HistoricalOnboardingAudits`; also `HistoricalSourceClaims`, `HistoricalEvidencePacks`, `HistoricalEvidenceRecords` | HistoricalOnboardingLr015Tests.H_TBL_and_H_DUP_and_DOD_13_* | c3b27e66, 8a4c2536 | Built, needs TEST check: the tables are in `LoanRepaymentWaveD1` (8a4c2536) and pass in the in-memory model; not yet applied to any database (check AB) |
| H-API | Discover, sources, preview, reconcile, exceptions, submit, IC/FC review, approve, activate, history, audit | CRMS | D | `HistoricalOnboardingController` (api/crms/historical-onboardings), `RhshfHistoricalController` (v1/historical) | OpenApiDocumentTests.* | b3a4747c | Pass (test) |
| H-PROG | Programme boundaries: portal records kept; no CPF member or NAPEIFP farmer liability inferred; borrowers never merged | CRMS | D | `ReceiveHistoricalEvidencePackHandler`, `HistoricalEvidencePack`, `AttachHistoricalEvidenceFileHandler`, `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot`; `NapeifpFinancingAdapter` | HistoricalOnboardingLr015Tests.HFC_006_and_H_PROG_and_H_PACK_*; HistoricalOnboardingLr015Tests.HIST_015_HIST_016_HIST_026_*; NapeifpAdapterTests.ADP_009_NAP_003_A19_NOLOAN_XP_NAP_AC_04_AC_13_H_PROG_* | c3b27e66, ff3f98a7, 7fa98e35, e3425700 | Pass (test): RH-SHF boundaries pass; no CPF member liability is ever inferred (ProgrammeAdapterTests.ADP_002_*); a NAPEIFP farmer is never a borrower, never verified to core banking and never mapped |
| H-PACK | Portal evidence pack per FAC and season with per-record and pack hash, cut at the watermark | Both | D | `ReceiveHistoricalEvidencePackHandler`, `HistoricalEvidencePack`, `AttachHistoricalEvidenceFileHandler` | HistoricalOnboardingLr015Tests.H_PACK_and_H_DUP_*; HistoricalOnboardingLr015Tests.HFC_006_and_H_PROG_and_H_PACK_* | c3b27e66, ff3f98a7, 7fa98e35, b3a4747c | Partial: CRMS half passes (test); portal half not evidenced (the pack itself) |
| H-PANEL | Portal shows "opening balance certified on <date>" after activation | Both | D | `RhshfCallbackEventType.OpeningCertified`, `PortalOpeningBalancePayload`, `GetPortalHistoricalOpeningsHandler`, `PortalOpeningStatusDto` | HistoricalOnboardingLr015Tests.H_PANEL_and_FAC_R009_*, WaveBLinkedFacilityTests.FR_016_and_H_PANEL_* | c3b27e66, ff3f98a7, 7fa98e35, 8346122e, 5d858dd5 | Partial: CRMS half passes (test); portal half not evidenced (the FAC panel) |
| HIST-001 | Booked facility mapped | CRMS | D | `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding` | HistoricalOnboardingLr015Tests.HFC_001_and_HIST_001_and_H_ID_and_DOD_01_*, WaveBLinkedFacilityTests.HIST_001_and_FR_016_* | c3b27e66, ff3f98a7, 7fa98e35, 5d858dd5 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST. Since 5d858dd5 a facility linked through the Wave B link before Wave D (no opening status) reads as under certification and is discovered and certified, not refused as booked by the CRMS; the migration's back-fill of those rows is check AB |
| HIST-002 | EOP without booking: no loan | CRMS | D | `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding` | HistoricalOnboardingLr015Tests.HFC_002_and_HIST_002_and_DOD_02_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-003 | Duplicates held | CRMS | D | `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding` | HistoricalOnboardingLr015Tests.HFC_005_and_HIST_003_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-004 | Missing borrower blocked | CRMS | D | `DiscoverHistoricalLoanHandler`, `AssignHistoricalLoanToCaseHandler` | HistoricalOnboardingLr015Tests.HIST_004_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-005 | Confirmed disbursement counted once | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_005_and_HIST_006_and_DOD_03_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-006 | Unconfirmed disbursement excluded | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_005_and_HIST_006_and_DOD_03_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-007 | Cash repayment deducted once | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-008 | Grain repayment deducted once | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-009 | Duplicate repayment: no double deduction | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-010 | Reversed repayment: net effect | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-011 | Interest opening correct | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_011_H_F1_H_F2_H_F3_H_BAL_*; HistoricalOnboardingLr015Tests.H_EXC_and_HIST_011_and_HIST_012_* | c3b27e66, ff3f98a7, 7fa98e35, dae38789 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-012 | Charges opening correct | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_012_*; HistoricalOnboardingLr015Tests.H_EXC_and_HIST_011_and_HIST_012_* | c3b27e66, ff3f98a7, 7fa98e35, dae38789 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-013 | Tranche already paid: no duplicate | Both | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot`, `HistoricalSourceClaim` | HistoricalOnboardingLr015Tests.HIST_013_and_DOD_05_and_H_SUPP_and_H_DUP_* | c3b27e66, ff3f98a7, 7fa98e35 | Partial: CRMS half passes (test); portal half not evidenced |
| HIST-014 | Unclassified financing held | Both | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_014_and_HFC_003_* | c3b27e66, ff3f98a7, 7fa98e35 | Partial: CRMS half passes (test); portal half not evidenced |
| HIST-015 | Wrong season rejected | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_015_HIST_016_HIST_026_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-016 | Wrong programme rejected | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_015_HIST_016_HIST_026_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-017 | Cutover overlap: no double count | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot`, `CreditFacility.InCertifiedOpening` | HistoricalOnboardingLr015Tests.HIST_017_HIST_018_H_CUT_DOD_07_DOD_12_*; HistoricalOnboardingLr015Tests.HIST_017_an_evidence_record_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-018 | Late arrival controlled | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot`, `CheckHistoricalFacilityAfterActivationHandler` | HistoricalOnboardingLr015Tests.HIST_017_HIST_018_H_CUT_DOD_07_DOD_12_* | c3b27e66, ff3f98a7, 7fa98e35, dae38789 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-019 | CBS principal mismatch blocks certification | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_019_and_DOD_06_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-020 | GL mismatch blocks certification | CRMS | D | `HistoricalOnboardingService` (GlJournalCheck on every counted transaction) | HistoricalOnboardingLr015Tests.HIST_020_and_DOD_09_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-021 | IC self-approval denied | CRMS | D | `ApprovalRequest.Decide` via `DecideOpeningBalanceCertificationHandler` | HistoricalOnboardingLr015Tests.HIST_021_IC_self_approval_is_denied | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-022 | FC self-approval denied | CRMS | D | `ApprovalRequest.Decide` via `DecideOpeningBalanceCertificationHandler` | HistoricalOnboardingLr015Tests.HIST_022_FC_self_approval_is_denied | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-023 | Snapshot changed after approval: recertify (pack hash) | Both | D | `ReceiveHistoricalEvidencePackHandler`, `HistoricalEvidencePack`, `AttachHistoricalEvidenceFileHandler`, `HistoricalCertificationSteps.SupersedeAsync` | HistoricalOnboardingLr015Tests.HIST_023_and_H_MC_and_DOD_10_*; HistoricalOnboardingLr015Tests.H1_* | c3b27e66, ff3f98a7, 7fa98e35 | Partial: CRMS half passes (test); portal half not evidenced (the portal's changed pack) |
| HIST-024 | Duplicate activation once | CRMS | D | `ActivateHistoricalFacilityHandler`, `HistoricalLinkSteps.Link`, `CreditFacility.RecordCertifiedOpening`, unique `OpeningBalanceCertification.LiveKey` and `CreditFacility.CbsLoanId` | HistoricalOnboardingLr015Tests.HIST_024_and_DOD_11_and_H_ACT_*; HistoricalOnboardingRealDbTests.H_DUP_and_HIST_024_*; HistoricalOnboardingRealDbTests.HIST_027_and_HIST_024_* | c3b27e66, ff3f98a7, 7fa98e35, 12ad052e | Built, needs TEST check: the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| HIST-025 | Settled: zero kept | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot`, `ActivateHistoricalFacilityHandler`, `HistoricalLinkSteps.Link`, `CreditFacility.RecordCertifiedOpening` | HistoricalOnboardingLr015Tests.HIST_025_and_HFC_004_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| HIST-026 | Cross-FAC denied | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot`, `GetByFacAsync` (FAC id only) | HistoricalOnboardingLr015Tests.HIST_015_HIST_016_HIST_026_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-027 | Restart safe | CRMS | D | every handler (idempotent, `TrySaveAsync`) | HistoricalOnboardingLr015Tests.HIST_027_*; HistoricalOnboardingRealDbTests.HIST_027_and_HIST_024_* | c3b27e66, ff3f98a7, 7fa98e35, 12ad052e | Built, needs TEST check: the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| HIST-028 | Concurrency: no duplicate opening balance | CRMS | D | `HistoricalFacilityOnboarding.Revision` concurrency token, the approval's execution claim | HistoricalOnboardingLr015Tests.HIST_028_*; HistoricalOnboardingRealDbTests.HIST_028_DOD_11_DOD_13_H_ACT_* | c3b27e66, ff3f98a7, 7fa98e35, 12ad052e | Built, needs TEST check: the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| HIST-029 | Replay gives the same result | CRMS | D | `HistoricalReconstruction` (pure); an unchanged snapshot is not written again | HistoricalOnboardingLr015Tests.HIST_029_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| HIST-030 | Audit | CRMS | D | `HistoricalOnboardingAudit` | HistoricalOnboardingLr015Tests.HIST_030_and_H_FLOW_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| DOD-01 | Historical facility identity authoritative | CRMS | D | `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding`, `AssignHistoricalLoanToCaseHandler` | HistoricalOnboardingLr015Tests.HFC_001_and_HIST_001_and_H_ID_and_DOD_01_*; HistoricalOnboardingLr015Tests.HIST_004_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| DOD-02 | No synthetic loan from EOP approval | CRMS | D | `DiscoverHistoricalFacilitiesHandler`, `HistoricalFacilityOnboarding` | HistoricalOnboardingLr015Tests.HFC_002_and_HIST_002_and_DOD_02_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| DOD-03 | Historical disbursements reconciled | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_005_and_HIST_006_and_DOD_03_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| DOD-04 | Historical repayments applied once | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_007_HIST_008_HIST_009_HIST_010_DOD_04_H_REPAY_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| DOD-05 | Supplier financing not double-counted | Both | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_013_and_DOD_05_and_H_SUPP_and_H_DUP_* | c3b27e66, ff3f98a7, 7fa98e35 | Partial: CRMS half passes (test); portal half not evidenced |
| DOD-06 | Opening principal and interest independently verified | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_019_and_DOD_06_*; HistoricalOnboardingLr015Tests.H_EXC_and_HIST_011_and_HIST_012_* | c3b27e66, ff3f98a7, 7fa98e35, dae38789 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| DOD-07 | Cutover overlap prevented | CRMS | D | `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_017_HIST_018_H_CUT_DOD_07_DOD_12_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| DOD-08 | IC/FC certification enforced | CRMS | D | `SubmitOpeningBalanceCertificationHandler`, `DecideOpeningBalanceCertificationHandler`, `OpeningBalanceCertification`, action `HistoricalOpeningCertification` | HistoricalOnboardingLr015Tests.H_CERT_and_H_REC_and_DOD_08_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| DOD-09 | CBS and GL reconciliation passes | CRMS | D | `HistoricalOnboardingService` (GL), `HistoricalReconstruction`, `ReconstructHistoricalOpeningBalanceHandler`, `HistoricalFinancialSnapshot` | HistoricalOnboardingLr015Tests.HIST_020_and_DOD_09_* | c3b27e66, ff3f98a7, 7fa98e35 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| DOD-10 | Certified snapshots immutable | CRMS | D | `HistoricalFinancialSnapshot` (no mutators; a change is a new version) | HistoricalOnboardingLr015Tests.HIST_023_and_H_MC_and_DOD_10_* | c3b27e66, ff3f98a7, 7fa98e35 | Pass (test) |
| DOD-11 | Duplicate activation prevented | CRMS | D | `ActivateHistoricalFacilityHandler`, `HistoricalLinkSteps.Link`, `CreditFacility.RecordCertifiedOpening` | HistoricalOnboardingLr015Tests.HIST_024_and_DOD_11_and_H_ACT_*; HistoricalOnboardingRealDbTests.HIST_028_DOD_11_DOD_13_H_ACT_* | c3b27e66, ff3f98a7, 7fa98e35, 12ad052e | Built, needs TEST check: the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| DOD-12 | Post-cutover repayments processed correctly | CRMS | D | `CreditFacility.InCertifiedOpening`, `LoanServicingSync`, `ServicingReconciliationJob` | HistoricalOnboardingLr015Tests.HIST_017_HIST_018_H_CUT_DOD_07_DOD_12_*; HistoricalOnboardingLr015Tests.H_EXC_and_DOD_12_* | c3b27e66, ff3f98a7, 7fa98e35, dae38789 | Built, needs TEST check: proven against the core banking simulator's ledger, summary and GL; check HIST on TEST |
| DOD-13 | Real-database concurrency tests pass | CRMS | D | unique indexes and concurrency tokens | HistoricalOnboardingLr015Tests.H_TBL_and_H_DUP_and_DOD_13_*; HistoricalOnboardingRealDbTests.* | c3b27e66, ff3f98a7, 7fa98e35, 12ad052e | Built, needs TEST check: the race is held by a unique index or concurrency token, proven only on MySQL (RealDb tests skip without Docker); check HIST step 5 |
| DOD-14 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started |
| DOD-15 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-016 (#20): FAC loan dashboard, schedules and statements

The pages are the portal's. The CRMS supplies the data (rows OB-1 to OB-6) through the LR-006 updates and read
endpoints and, since Wave D (lr/statements), the FAC dashboard feed: the portfolio and register
(`GET v1/fac-loans`), each facility's summary, balance and opening position (`.../facility/summary`), its pending and
held items (`.../facility/pending`), and loan statements and schedule documents produced for a period
(`POST .../facility/statements`, `POST .../facility/schedule-document`, `GET .../facility/statements/{ref}`) with PDF
and Excel files behind signed addresses (`GET .../facility/documents/{ref}/{pdf|xlsx}`). BOA asked for the PDF and Excel
statements, the masking, the formula guard and the download log to be built in the CRMS too, so the portal can serve
the CRMS's files and staff see the same on the Repayments tab; the portal's own exports remain its choice. All of it is
behind `FacLoanStatementsEnabled`, registered off. The issue's rules are FAC-001 to FAC-010 and its tests FAC-001 to
FAC-030; the rules carry an `R` here. Tests are `StatementFeedTests` (Infrastructure) unless another class is named;
each is named after the IDs it proves. A historical opening balance is read through `IOpeningBalanceCertifications`,
which LR-015 (#19) implements through `HistoricalOpeningCertificationReader` (wired at integration, 3867576c); the statement tests keep a stand-in, and the LR-015 test H_PANEL_and_FAC_R009_* checks the real reader.

Components: `FacLoanFeedService` (portfolio, summary, balance, pending, schedule document), `FacStatementBuilder` and
`FacStatementService` (statements, replay, files, access log), `FacStatementStaffService` and `FacStatementsPanel`
(staff), `FacDocumentRenderer` (QuestPDF with `BoaBrand`, ClosedXML), `FacExportSafety` (masking, formula guard),
`FacStatement` and `FacDocumentAccess` (tables `FacStatements`, `FacDocumentAccessLog`), `RhshfFacLoansController` and
`PortalDocumentLinks` (API), `/api/fac-documents/...` signed with `DocumentLinks` (intranet). Commits: 87158675
(feed, builder, documents), 49d531f2 (tests), 396f4915 (portal endpoints), fe9ecc2e (staff panel). TEST check: FAC.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| J-A | Journey A: My Loans & Repayments | Both | D | `FacLoanFeedService.PortfolioAsync`, `RhshfFacLoansController.Portfolio` | FAC_001_and_DOD_01_One_facility_gives_a_portfolio_of_one_with_core_bankings_figures, FAC_002_FAC_024_and_FAC_R004_Several_facilities_across_seasons_stay_separate | 87158675, 396f4915 | Partial: CRMS half passes (the FAC's booked loans, per-currency totals, register); the page is the portal's, not evidenced |
| J-B | Journey B: facility detail; never booked on offer approval | Both | D | `FacLoanFeedService.SummaryAsync` (terms from core banking's read) | FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms, FAC_004_and_DOD_02_An_approved_offer_not_yet_booked_is_never_listed_or_served_as_a_loan | 87158675, 49d531f2 | Partial: CRMS half passes; portal half not evidenced |
| J-C | Journey C: schedule lines from LR-004 | Both | D | `FacLoanFeedService.ScheduleOfAsync` (active `ScheduleVersion`, else core banking's last read) | FAC_008_J_C_and_DOD_04_The_schedule_document_is_the_active_version_with_opening_and_closing_principal | 87158675, 49d531f2 | Partial: CRMS half passes (instalment, due date, opening and closing principal, principal, interest, charges, total, status); portal half not evidenced |
| J-D | Journey D: balance with accrued interest labelled separately and last reconciliation time | Both | D | `FacLoanFeedService.Balance` | FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms, FAC_006_and_DOD_11_A_balance_older_than_the_freshness_limit_is_not_available_with_a_warning_and_no_figures | 87158675, 49d531f2 | Partial: CRMS half passes (each §6 figure under its own label, accrued-not-posted apart, as-of and last reconciliation time); portal half not evidenced |
| J-E | Journey E: history with channel, split, reversal status, posting ref; pending shown apart | Both | D | `FacStatementBuilder` lines, `FacLoanFeedService.PendingOfAsync` | FAC_014_and_J_E_A_reversed_repayment_keeps_its_line_marked_with_a_linked_reversal_line_and_the_statement_adds_up, FAC_010_A_confirmed_cash_repayment_is_one_line_with_its_split_channel_and_posting_reference, FAC_013_FAC_R007_MOD_7_and_DOD_06_Pending_and_held_items_are_listed_apart_and_change_no_figure | 87158675, 49d531f2 | Partial: CRMS half passes; portal half not evidenced |
| J-F | Journey F: statement with opening, movements, closing, reconciliation status, unique reference | Both | D | `FacStatementService.IssueStatementAsync`, `FacDocumentRenderer` | FAC_019_RECON16_FAC_R010_and_DOD_07_Opening_plus_movements_equals_closing_and_the_closing_agrees_with_core_banking, FAC_017_and_MOD_6_The_PDF_statement_is_rendered_from_the_issued_figures_and_logged, FAC_029_A_statement_read_again_after_the_loan_moved_on_gives_the_same_figures_and_fingerprint | 87158675, 49d531f2, 396f4915 | Partial: CRMS half passes on the simulator; a statement against the sandbox's own transactions and the file opened by a person are TEST check FAC steps 3 and 4; portal half not evidenced |
| FAC-R001 | Read-only; no edits to any financial figure | Both | D | `RhshfFacLoansController` (GET only, but the two document requests); the feed writes no figure | FacLoansApiTests.FAC_028_SEC16_and_FAC_R001_Every_FAC_loan_endpoint_is_a_read_but_the_two_document_requests; FAC_028_and_FAC_R001_Producing_statements_and_documents_writes_no_financial_figure | 87158675, 396f4915 | Partial: CRMS half passes; portal half not evidenced |
| FAC-R002 | Figures only from CRMS/core banking | Both | D | `FacLoanFeedService`, `FacStatementBuilder` (mirror and balance snapshots only) | FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms, FAC_019_RECON16_FAC_R010_and_DOD_07_Opening_plus_movements_equals_closing_and_the_closing_agrees_with_core_banking | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-R003 | Borrower isolation | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacLoanFeedService.ResolveAsync`, `FacStatementService.PortalFindAsync` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal; FAC_020_FAC_021_DOD_09_and_SEC16_Another_FACs_or_a_made_up_statement_is_not_found_and_the_refusal_is_logged | 9ca871b, 87158675 | Partial: CRMS half passes (own facilities and own statements only); portal half not evidenced |
| FAC-R004 | Multi-season facilities kept separate | Both | D | `FacLoanFeedService.PortfolioAsync` (one row per facility, season filter) | FAC_002_FAC_024_and_FAC_R004_Several_facilities_across_seasons_stay_separate | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-R005 | No synthetic loan | Both | D | `FacLoanFeedService.PortfolioAsync` (core banking loan id required), `ScheduleOfAsync` (no schedule without core banking's) | FAC_003_and_FAC_R005_A_FAC_with_no_booked_loan_gets_no_synthetic_facility, FAC_004_and_DOD_02_An_approved_offer_not_yet_booked_is_never_listed_or_served_as_a_loan | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-R006 | As-of date and reconciliation status on every balance | CRMS | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacBalanceDto` | PortalServicingReadTests.The_balance_carries_its_as_of_version_watermark_and_status; FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms | 9ca871b, 87158675 | Pass (test) |
| FAC-R007 | Pending never counted as confirmed | Both | A, D | `LoanServicingSync`, `LoanBalanceProjection`; `FacLoanFeedService.PendingOfAsync` (listed apart, in no figure) | LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance; FAC_013_FAC_R007_MOD_7_and_DOD_06_Pending_and_held_items_are_listed_apart_and_change_no_figure | 4d21518, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-R008 | Only the active schedule is current; history kept | Both | B, D | `ScheduleVersion` (Active, Superseded, Held), schedule history read; schedule document serves the active version only | ScheduleVersionTests.FAC_009_History_serves_active_and_superseded_versions_never_held_ones; Lr006ContractTests.L6_SCHED_With_schedule_versions_on_the_recorded_versions_own_the_schedule_family; FAC_009_and_FAC_R008_A_superseded_schedule_is_never_the_document_and_a_held_one_is_indicative_for_staff_only | d9bbfeb, f2a96c97, 87158675 | Partial: CRMS half passes (ScheduleVersionsEnabled); portal half not evidenced |
| FAC-R009 | Opening balances shown only when LR-015 certified | Both | D | `IOpeningBalanceCertifications` (LR-015 implements it), `FacLoanFeedService.Opening`, `FacStatementBuilder` (UNDER_CERTIFICATION withholds) | FAC_016_and_FAC_R009_An_opening_balance_under_certification_is_never_a_figure_and_withholds_every_statement, FAC_015_OB_4_and_DOD_08_A_certified_opening_balance_is_shown_and_must_agree_with_core_bankings_transactions , HistoricalOnboardingLr015Tests.H_PANEL_and_FAC_R009_* (portal reads and the reader) | 87158675, c3b27e66, ff3f98a7, 8346122e, 3867576c | Partial: CRMS half passes; LR-015 serves the portal facility and balance reads (`PortalOpeningStatusDto`) and, through `HistoricalOpeningCertificationReader`, the statements and portfolio; portal display not evidenced |
| FAC-R010 | Statements reconcile to events | Both | D | `FacStatementBuilder` (opening and closing each from the mirror; core banking agreement) | FAC_019_RECON16_FAC_R010_and_DOD_07_Opening_plus_movements_equals_closing_and_the_closing_agrees_with_core_banking | 87158675 | Partial: CRMS half passes on the simulator (TEST check FAC step 3 against the sandbox); portal half not evidenced |
| MOD-1 | Summary; no cross-currency sums | Both | D | `FacLoanFeedService.PortfolioAsync` (`totals` per currency, incomplete totals flagged) | FAC_025_and_MOD_1_Totals_are_per_currency_and_never_added_across_currencies, FAC_007_and_DISP_Core_banking_down_gives_no_figures_never_zero_and_no_statement | 87158675 | Partial: CRMS half passes; the page is the portal's |
| MOD-2 | Register with filters | Both | D | `FacLoanFeedService.PortfolioAsync` (programme, season, status, currency, product, search, paging) | FAC_002_FAC_024_and_FAC_R004_Several_facilities_across_seasons_stay_separate, FAC_025_and_MOD_1_Totals_are_per_currency_and_never_added_across_currencies | 87158675 | Partial: CRMS half passes; the page is the portal's |
| MOD-3 | Facility details | Both | D | `FacLoanFeedService.SummaryAsync` | FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms | 87158675 | Partial: CRMS half passes; the page is the portal's |
| MOD-4 | Schedule | Both | D | `FacLoanFeedService.ScheduleOfAsync`, `POST .../schedule-document` | FAC_008_J_C_and_DOD_04_The_schedule_document_is_the_active_version_with_opening_and_closing_principal | 87158675, 396f4915 | Partial: CRMS half passes; the page is the portal's |
| MOD-5 | Transactions (cash, grain, mixed) | Both | D | `FacStatementBuilder` lines (source, channel, GMP facts, mixed group) | FAC_010_A_confirmed_cash_repayment_is_one_line_with_its_split_channel_and_posting_reference, FAC_011_OB_5_and_DOD_05_A_confirmed_grain_repayment_is_one_line_with_batch_commodity_tonnes_and_valuation, FAC_012_A_mixed_repayment_shows_its_cash_and_grain_parts_under_one_group | 87158675 | Partial: CRMS half passes; the page is the portal's |
| MOD-6 | PDF and Excel statements | Both | D | `FacDocumentRenderer`, `GET .../documents/{ref}/{format}`, `/api/fac-documents/...` | FAC_017_and_MOD_6_The_PDF_statement_is_rendered_from_the_issued_figures_and_logged, FAC_018_EXPORT_The_Excel_statement_carries_the_same_figures_as_numbers_with_masked_identifiers | 87158675, 396f4915, fe9ecc2e | Built, needs TEST check: the files are produced from the issued figures and logged (tests); their layout needs a person to open them (TEST checks FAC step 4 and AF) |
| MOD-7 | Borrower-facing exceptions without internal notes | Both | D | `FacLoanFeedService.PendingOfAsync` (RECONCILIATION UNDER_REVIEW: type and date only) | FAC_027_and_MOD_7_A_mismatch_is_shown_withholds_the_statement_and_is_listed_without_internal_detail, FAC_013_FAC_R007_MOD_7_and_DOD_06_Pending_and_held_items_are_listed_apart_and_change_no_figure | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| DISP | Separate labels; missing data shows "Balance temporarily unavailable", never zero | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacLoanFeedService.Balance` (stale or unavailable: no figures, the message) | PortalServicingReadTests.A_balance_core_banking_could_not_give_is_not_available_with_no_figures; FAC_007_and_DISP_Core_banking_down_gives_no_figures_never_zero_and_no_statement, FAC_006_and_DOD_11_A_balance_older_than_the_freshness_limit_is_not_available_with_a_warning_and_no_figures | 9ca871b, 87158675 | Partial: CRMS half passes (the message itself is sent); portal half not evidenced |
| EXPORT | Exports: access, precision, timestamps, formula-injection guard, masking, logged, streamed | Both | D | `FacExportSafety`, `FacDocumentRenderer`, `FacDocumentAccess`, `PortalDocumentLinks`, `DocumentLinks` | EXPORT_Every_text_that_a_spreadsheet_could_read_as_a_formula_is_neutralised, EXPORT_A_borrower_name_written_as_a_formula_reaches_the_spreadsheet_as_text, FAC_018_EXPORT_The_Excel_statement_carries_the_same_figures_as_numbers_with_masked_identifiers, FAC_023_A_statement_longer_than_the_limit_is_refused_and_a_long_one_is_produced_in_bounded_time; FacLoansApiTests.FAC_022_A_download_token_opens_only_the_document_and_format_it_was_signed_for | 87158675, 49d531f2, 396f4915 | Partial: CRMS half passes (money as numbers to two decimals, one date format, generated and data-as-of times, masking, guard on every text cell, every download logged, size bounded by the line limit and the file built in memory up to it); the signed links on the deployed host are TEST check FAC step 4; the portal's own exports, if it keeps them, are not evidenced; since 6d341f1c both hosts keep the signing keys in the database (DataProtectionKeys), so a signed link survives a restart or deploy (DataProtectionKeyRingTests; check AB step 8) |
| SEC16 | Tenant isolation, IDOR protection, rate limiting, no writes, no internal notes | Both | A, D | `RhshfServicingController`, `GetPortal*Handler` (GET only; API rate limiter; no staff notes); `RhshfFacLoansController` under the same guard | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal; ServicingReconciliationFixesTests.The_reconciliation_read_lists_open_differences_without_staff_notes; PortalInboundSecurityTests.SEC16_and_L6_SEC_Every_servicing_endpoint_but_refresh_is_a_read, L6_WEBHOOK_A_consumer_over_its_allowance_is_refused_429_with_retry_after, FAC_028_and_BI_13_A_write_to_a_servicing_endpoint_is_refused; FAC_020_FAC_021_DOD_09_and_SEC16_Another_FACs_or_a_made_up_statement_is_not_found_and_the_refusal_is_logged; FacLoansApiTests.FAC_028_SEC16_and_FAC_R001_Every_FAC_loan_endpoint_is_a_read_but_the_two_document_requests | 9ca871b, 4343339, 12836426, 87158675, 396f4915 | Partial: CRMS half passes (isolation, no notes, writes refused, per-consumer rate limit behind PortalInboundLimits); portal half not evidenced |
| RECON16 | Opening + movements = closing, else statement withheld | Both | D | `FacStatementBuilder` (blocking checks; WITHHELD carries no figures) | FAC_019_RECON16_FAC_R010_and_DOD_07_Opening_plus_movements_equals_closing_and_the_closing_agrees_with_core_banking | 87158675 | Partial: CRMS half passes on the simulator (TEST check FAC steps 3 and 6); portal half not evidenced |
| OB-1 | Schedule versions sent | CRMS | B | SCHEDULE_ACTIVATED/SUPERSEDED (ScheduleVersionsEnabled) or SCHEDULE_ISSUED/AMENDED (ServicingPortalLifecycleUpdates) | ScheduleVersionTests.EVT_SCH_Activations_and_supersessions_are_told_to_the_portal_once; Lr006ContractTests.INT_010_*, INT_011_*, L6_SCHED_* | d9bbfeb, f2a96c97 | Pass (test): TEST check S |
| OB-2 | Per-transaction principal, interest and charge split | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher`, `RhshfServicingController`, `GetPortal*Handler` | LoanServicingSyncTests.A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source; PortalServicingReadTests.Repayment_history_lists_posted_repayments_and_keeps_reversed_ones_marked | 4d21518, 9ca871b | Pass (test) |
| OB-3 | As-of date and reconciliation status | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher`, `RhshfServicingController`, `GetPortal*Handler` | PortalServicingReadTests.The_balance_carries_its_as_of_version_watermark_and_status | 9ca871b | Pass (test) |
| OB-4 | Certified flag on opening balances | CRMS | D | `FacOpeningBalanceDto` on the summary read (NOT_HISTORICAL, UNDER_CERTIFICATION, CERTIFIED), statement `openingBasis` | FAC_015_OB_4_and_DOD_08_A_certified_opening_balance_is_shown_and_must_agree_with_core_bankings_transactions, FAC_016_and_FAC_R009_An_opening_balance_under_certification_is_never_a_figure_and_withholds_every_statement | 87158675, 3867576c | Partial: sent on the summary read; LR-015 serves it through `HistoricalOpeningCertificationReader` (H_PANEL_and_FAC_R009_*); a certified statement on a real certification needs TEST check FAC with HIST. No webhook event carries it (the portal reads it) |
| OB-5 | GMP batch, commodity, quantity and valuation reference for grain | CRMS | C, D | `GrainOffset`, `Events`; statement lines (`FacGrainDetailDto`) | GrainOffsetTests.EVT_GMP_and_GMP_014_received_held_and_rejected_are_told_once_each_and_never_as_a_repayment; FAC_011_OB_5_and_DOD_05_A_confirmed_grain_repayment_is_one_line_with_batch_commodity_tonnes_and_valuation | 6096a7c3, c382bfdf, 9aba18b9, 87158675 | Pass (test) |
| OB-6 | Linked reversal events | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | LoanServicingSyncTests.A_reversal_is_sent_naming_the_repayment_it_undoes | 4d21518 | Pass (test) |
| FAC-001 | One facility shown | Both | D | `FacLoanFeedService.PortfolioAsync` | FAC_001_and_DOD_01_One_facility_gives_a_portfolio_of_one_with_core_bankings_figures | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-002 | Several facilities shown | Both | D | `FacLoanFeedService.PortfolioAsync` | FAC_002_FAC_024_and_FAC_R004_Several_facilities_across_seasons_stay_separate | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-003 | No facility: no synthetic loan | Both | D | `FacLoanFeedService.PortfolioAsync` | FAC_003_and_FAC_R005_A_FAC_with_no_booked_loan_gets_no_synthetic_facility | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-004 | Offer without booking not shown as booked | Both | A, D | `RhshfServicingController`, `GetPortal*Handler` (404 without a booked facility); portfolio and summary | Lr006ContractTests.INT_002_An_approved_offer_not_yet_booked_shows_no_facility_to_the_portal; RepaymentsViewTests.A_case_with_no_booked_loan_shows_no_facility; FAC_004_and_DOD_02_An_approved_offer_not_yet_booked_is_never_listed_or_served_as_a_loan | 05c6dfb, f2a96c97, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-005 | Authoritative balance | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacLoanFeedService.Balance` | PortalServicingReadTests.The_balance_carries_its_as_of_version_watermark_and_status; FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms | 9ca871b, 87158675 | Partial: CRMS half passes (core banking's balance); portal half not evidenced |
| FAC-006 | Stale balance warning | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacLoanFeedService.Balance` (stale: not available, warning, no figures) | Lr006ContractTests.INT_018_A_balance_older_than_the_freshness_limit_is_STALE_with_a_warning; FAC_006_and_DOD_11_A_balance_older_than_the_freshness_limit_is_not_available_with_a_warning_and_no_figures | 9ca871b, f2a96c97, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-007 | Core banking down: never zero | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacLoanFeedService.Balance`; statement NOT_AVAILABLE | PortalServicingReadTests.A_balance_core_banking_could_not_give_is_not_available_with_no_figures; FAC_007_and_DISP_Core_banking_down_gives_no_figures_never_zero_and_no_statement | 9ca871b, 87158675 | Partial: CRMS half passes (never zero, totals flagged incomplete, no statement); portal half not evidenced |
| FAC-008 | Active schedule shown | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; schedule document | PortalServicingReadTests.The_schedule_is_core_bankings_and_its_history_keeps_every_version; FAC_008_J_C_and_DOD_04_The_schedule_document_is_the_active_version_with_opening_and_closing_principal | 9ca871b, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-009 | Superseded schedule in history only | Both | B, D | `ScheduleVersions`; schedule document | ScheduleVersionTests.FAC_009_History_serves_active_and_superseded_versions_never_held_ones; FAC_009_and_FAC_R008_A_superseded_schedule_is_never_the_document_and_a_held_one_is_indicative_for_staff_only | d9bbfeb, 87158675 | Partial: CRMS half passes (history marks each version; the document is the active one; a held version is Indicative / Not booked for staff and never served to the portal); portal half not evidenced |
| FAC-010 | Cash shown once | Both | A, D | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher`; statement lines | LoanServicingSyncTests.Reading_twice_records_each_transaction_once, A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source; FAC_010_A_confirmed_cash_repayment_is_one_line_with_its_split_channel_and_posting_reference | 4d21518, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-011 | Grain shown once | Both | C, D | `GrainOffset`, `Events`; statement lines with GMP facts | GrainOffsetTests.GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles, LoanServicingSyncTests.Channels_tell_standing_instruction_teller_and_grain_apart; FAC_011_OB_5_and_DOD_05_A_confirmed_grain_repayment_is_one_line_with_batch_commodity_tonnes_and_valuation | 6096a7c3, c382bfdf, 9aba18b9, 87158675 | Partial: CRMS half passes (one line, never also pending); portal half not evidenced |
| FAC-012 | Mixed shown combined | Both | C, D | `MixedRepaymentSummaryBuilder`, `RhshfMixedRepaymentController`; statement lines grouped by `MixedGroup` | FAC_012_A_mixed_repayment_shows_its_cash_and_grain_parts_under_one_group | bc78b0b7, 9c59edeb, 87158675 | Partial: the statement shows both parts under one group and their total (test); the older mixed-repayment read still has no test of its own; portal half not evidenced |
| FAC-013 | Pending shown separately | Both | A, D | `LoanServicingSync`, `LoanBalanceProjection`; `FacLoanFeedService.PendingOfAsync` | LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance; FAC_013_FAC_R007_MOD_7_and_DOD_06_Pending_and_held_items_are_listed_apart_and_change_no_figure | 4d21518, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-014 | Reversed: correct history | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; statement REVERSED and REVERSAL lines | PortalServicingReadTests.Repayment_history_lists_posted_repayments_and_keeps_reversed_ones_marked; FAC_014_and_J_E_A_reversed_repayment_keeps_its_line_marked_with_a_linked_reversal_line_and_the_statement_adds_up | 9ca871b, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-015 | Certified opening shown | Both | D | `FacLoanFeedService.Opening`, `FacStatementBuilder` (CERTIFIED_OPENING, checked against the mirror) | FAC_015_OB_4_and_DOD_08_A_certified_opening_balance_is_shown_and_must_agree_with_core_bankings_transactions | 87158675, 3867576c | Partial: CRMS half passes (statement tests on a stand-in; the LR-015 reader is tested in H_PANEL_and_FAC_R009_*); portal half not evidenced |
| FAC-016 | Uncertified opening not authoritative | Both | D | `FacLoanFeedService.Opening`, `FacStatementBuilder` (UNDER_CERTIFICATION withholds) | FAC_016_and_FAC_R009_An_opening_balance_under_certification_is_never_a_figure_and_withholds_every_statement | 87158675, 3867576c | Partial: CRMS half passes (statement tests on a stand-in; the LR-015 reader is tested in H_PANEL_and_FAC_R009_*); portal half not evidenced |
| FAC-017 | PDF statement | Both | D | `FacDocumentRenderer.StatementPdf` (QuestPDF, `BoaBrand`) | FAC_017_and_MOD_6_The_PDF_statement_is_rendered_from_the_issued_figures_and_logged | 87158675, 396f4915 | Built, needs TEST check: produced from the issued figures and logged (test); the layout needs a person to open it (TEST checks FAC step 4 and AF) |
| FAC-018 | Excel statement | Both | D | `FacDocumentRenderer.StatementExcel` (ClosedXML) | FAC_018_EXPORT_The_Excel_statement_carries_the_same_figures_as_numbers_with_masked_identifiers | 87158675, 396f4915 | Partial: CRMS half passes (figures read back from the file equal the statement's, identifiers masked); a person opens it in TEST check AF; the portal serving it is not evidenced |
| FAC-019 | Opening and closing reconciled | Both | D | `FacStatementBuilder` | FAC_019_RECON16_FAC_R010_and_DOD_07_Opening_plus_movements_equals_closing_and_the_closing_agrees_with_core_banking, FAC_019_A_statement_cannot_run_past_the_day_core_banking_was_last_read | 87158675 | Partial: CRMS half passes on the simulator (TEST check FAC step 3); portal half not evidenced |
| FAC-020 | Cross-FAC denied | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; FAC feed and documents | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal; FAC_020_FAC_021_DOD_09_and_SEC16_Another_FACs_or_a_made_up_statement_is_not_found_and_the_refusal_is_logged | 9ca871b, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-021 | Manipulated ID denied | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacStatementService.PortalFindAsync` | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found; FAC_020_FAC_021_DOD_09_and_SEC16_Another_FACs_or_a_made_up_statement_is_not_found_and_the_refusal_is_logged | 9ca871b, 87158675 | Partial: CRMS half passes (a made-up or another facility's statement reference is the same 404); portal half not evidenced |
| FAC-022 | Unauthorised export denied | Both | D | `FacStatementService.PortalFindAsync`, `RenderAsync`, `PortalDocumentLinks`, `DocumentLinks` | FAC_022_An_export_the_caller_may_not_have_is_refused_and_logged; FacLoansApiTests.FAC_022_A_download_token_opens_only_the_document_and_format_it_was_signed_for | 87158675, 396f4915 | Partial: CRMS half passes (wrong facility, unknown or withheld document, and a token for another document or format are refused and logged); the deployed host is TEST check FAC step 4; portal half not evidenced |
| FAC-023 | Large statement bounded | Both | D | `StatementMaxLines` policy (2000), `FacDocumentRenderer` (columns sized up front) | FAC_023_A_statement_longer_than_the_limit_is_refused_and_a_long_one_is_produced_in_bounded_time | 87158675, 49d531f2 | Partial: CRMS half passes (over the limit is refused with "choose a shorter period"; 270 lines produced as PDF and Excel well inside the time bound); portal half not evidenced |
| FAC-024 | Multi-season | Both | D | `FacLoanFeedService.PortfolioAsync` | FAC_002_FAC_024_and_FAC_R004_Several_facilities_across_seasons_stay_separate | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-025 | Multi-currency: no invalid sum | Both | D | `FacLoanFeedService.PortfolioAsync` (`totals` per currency) | FAC_025_and_MOD_1_Totals_are_per_currency_and_never_added_across_currencies | 87158675 | Partial: CRMS half passes (never added across currencies); portal half not evidenced |
| FAC-026 | Duplicate event: no duplicate display | Both | A, D | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` (unique DedupKey); statement from the unique mirror | LoanServicingSyncTests.A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source; FAC_026_A_transaction_read_again_and_again_is_still_one_line_with_the_same_fingerprint | 4d21518, 87158675 | Partial: CRMS half passes (sent once; check D on TEST); portal half not evidenced |
| FAC-027 | Mismatch status shown | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`, `ServicingReconciliationRules`, `ServicingReconciliationException`; summary MISMATCH, statement WITHHELD | LoanServicingSyncTests.A_difference_from_core_banking_is_held_as_an_exception_and_shown_as_a_mismatch; ServicingReconciliationFixesTests.The_reconciliation_read_lists_open_differences_without_staff_notes; FAC_027_and_MOD_7_A_mismatch_is_shown_withholds_the_statement_and_is_listed_without_internal_detail | 4d21518, 4343339, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| FAC-028 | Write attempt denied | Both | A, D | `RhshfServicingController`, `GetPortal*Handler` (GET only); `RhshfFacLoansController` | PortalInboundSecurityTests.FAC_028_and_BI_13_A_write_to_a_servicing_endpoint_is_refused; FacLoansApiTests.FAC_028_A_write_to_a_FAC_loan_endpoint_is_refused, FAC_028_SEC16_and_FAC_R001_Every_FAC_loan_endpoint_is_a_read_but_the_two_document_requests; FAC_028_and_FAC_R001_Producing_statements_and_documents_writes_no_financial_figure | 9ca871b, 12836426, 396f4915 | Partial: CRMS half passes (a write is refused); portal half not evidenced |
| FAC-029 | Replay gives the same snapshot | Both | D | `FacStatement` (snapshot cut-off, projection version, fingerprint), `FacStatementService.ReplayStatementAsync`; portal request id unique | FAC_029_A_statement_read_again_after_the_loan_moved_on_gives_the_same_figures_and_fingerprint, FAC_029_The_same_portal_request_id_for_another_period_is_refused | 87158675 | Partial: CRMS half passes (the same request id twice at once is TEST check FAC step 7, a unique index); portal half not evidenced |
| FAC-030 | Access audit | Both | D | `FacDocumentAccess` (every issue, replay, download and refusal with who, which document and snapshot) | FAC_030_Every_issue_replay_download_and_refusal_is_in_the_access_log_with_who_what_and_which_snapshot | 87158675, fe9ecc2e | Partial: CRMS half passes (the portal must send `requestedBy`, its FAC user id); the portal's own audit of page views is not evidenced |
| DOD-01 | FAC users see authorised facilities | Both | D | `FacLoanFeedService.PortfolioAsync` | FAC_001_and_DOD_01_One_facility_gives_a_portfolio_of_one_with_core_bankings_figures, FAC_020_FAC_021_DOD_09_and_SEC16_Another_FACs_or_a_made_up_statement_is_not_found_and_the_refusal_is_logged | 87158675 | Partial: CRMS half passes; portal half not evidenced |
| DOD-02 | Offers not shown as booked loans | Both | A, D | `RhshfServicingController`, `GetPortal*Handler` (404 without a booked facility); portfolio | Lr006ContractTests.INT_002_An_approved_offer_not_yet_booked_shows_no_facility_to_the_portal; RepaymentsViewTests.A_case_with_no_booked_loan_shows_no_facility; FAC_004_and_DOD_02_An_approved_offer_not_yet_booked_is_never_listed_or_served_as_a_loan | 05c6dfb, f2a96c97, 87158675 | Partial: CRMS half passes; portal half not evidenced |
| DOD-03 | Balances from authoritative sources | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacLoanFeedService.Balance` | PortalServicingReadTests.The_balance_carries_its_as_of_version_watermark_and_status; FAC_005_J_B_J_D_and_DOD_03_The_summary_is_core_bankings_figures_under_their_own_labels_with_terms | 9ca871b, 87158675 | Partial: CRMS half passes (core banking's figures only); portal half not evidenced |
| DOD-04 | Schedules accurate and versioned | Both | B, D | `ScheduleVersion`; schedule document | ScheduleVersionTests; AmortisationGoldenMasterTests; FAC_008_J_C_and_DOD_04_The_schedule_document_is_the_active_version_with_opening_and_closing_principal | d9bbfeb, 0da824a, 87158675 | Partial: CRMS half passes (versions recorded from core banking, checked against independent references on the simulator; the sandbox golden master waits for BOA's test products); portal half not evidenced |
| DOD-05 | Cash and grain displayed correctly | Both | C, D | `Events`; statement lines | LoanServicingSyncTests.Channels_tell_standing_instruction_teller_and_grain_apart, GrainOffsetTests.GMP_013_and_WF_F_and_DOD_08_a_confirmed_offset_is_one_repayment_in_core_banking_and_reconciles; FAC_011_OB_5_and_DOD_05_A_confirmed_grain_repayment_is_one_line_with_batch_commodity_tonnes_and_valuation | 4d21518, 6096a7c3, c382bfdf, 9aba18b9, 87158675 | Partial: cash and grain are told apart in the mirror and on the statement; the portal's display is not evidenced |
| DOD-06 | Pending distinct from confirmed | Both | A, D | `LoanServicingSync`, `LoanBalanceProjection`; `FacLoanFeedService.PendingOfAsync` | LoanServicingSyncTests.A_failed_nightly_debit_is_recorded_once_and_changes_no_balance; FAC_013_FAC_R007_MOD_7_and_DOD_06_Pending_and_held_items_are_listed_apart_and_change_no_figure | 4d21518, 87158675 | Partial: CRMS half passes (pending kept apart); portal half not evidenced |
| DOD-07 | Statements reconcile | Both | D | `FacStatementBuilder` | FAC_019_RECON16_FAC_R010_and_DOD_07_Opening_plus_movements_equals_closing_and_the_closing_agrees_with_core_banking | 87158675 | Partial: CRMS half passes on the simulator (TEST check FAC step 3); portal half not evidenced |
| DOD-08 | Opening balances certified | Both | D | `IOpeningBalanceCertifications` (LR-015), `FacStatementBuilder` | FAC_015_OB_4_and_DOD_08_A_certified_opening_balance_is_shown_and_must_agree_with_core_bankings_transactions | 87158675, 3867576c | Partial: CRMS half passes; LR-015 implementation wired (`HistoricalOpeningCertificationReader`); portal half not evidenced |
| DOD-09 | Cross-FAC isolation | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; FAC feed and documents | PortalServicingReadTests.Another_FACs_case_is_answered_as_not_found, A_loan_on_another_track_is_never_served_to_the_portal; FAC_020_FAC_021_DOD_09_and_SEC16_Another_FACs_or_a_made_up_statement_is_not_found_and_the_refusal_is_logged | 9ca871b, 87158675 | Partial: CRMS half passes (no cross-FAC read); portal half not evidenced |
| DOD-10 | PDF and Excel correct | Both | D | `FacDocumentRenderer` | FAC_017_and_MOD_6_The_PDF_statement_is_rendered_from_the_issued_figures_and_logged, FAC_018_EXPORT_The_Excel_statement_carries_the_same_figures_as_numbers_with_masked_identifiers | 87158675 | Built, needs TEST check: the CRMS's files carry the issued figures (tests); a person opens them in TEST checks FAC step 4 and AF; the portal's own exports, if any, are not evidenced |
| DOD-11 | Freshness visible | Both | A, D | `RhshfServicingController`, `GetPortal*Handler`; `FacBalanceDto` | Lr006ContractTests.INT_018_A_balance_older_than_the_freshness_limit_is_STALE_with_a_warning; PortalServicingReadTests.The_balance_carries_its_as_of_version_watermark_and_status; FAC_006_and_DOD_11_A_balance_older_than_the_freshness_limit_is_not_available_with_a_warning_and_no_figures | 9ca871b, f2a96c97, 87158675 | Partial: CRMS half passes (as-of time sent, stale read tested); portal half not evidenced |
| DOD-12 | Automated and staging tests pass | Both | D | `StatementFeed` | StatementFeedTests (34), FacLoansApiTests (8); UAT | 49d531f2, 396f4915 | Partial: the automated tests pass; staging UAT (TEST check FAC and the portal's journeys on desktop and mobile) is not done yet |
| DOD-13 | Production deployment separately authorised | BOA | E | `Certification` | Sign-off | — | Not started |

## LR-017 (#21): portfolio exposure, arrears and recovery dashboards

CRMS-owned. Release 1 per the PM: exposure, arrears (DPD ageing, PAR30/PAR90, approaching due dates)
and confirmed recovery. Recovery cases, advanced trends and forecasting come later. DPD and arrears
figures come from core banking's loan arrears data, not a second engine.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| EXP-001 | Approved limit | CRMS | D | `Portfolio` (`FacilityRiskSnapshot.ApprovedLimit`) | PortfolioExposureTests.EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_* | 49bc75f6, fde9048a | Pass (test) |
| EXP-002 | Drawn: confirmed disbursements ± principal movements | CRMS | D | `Portfolio` (core banking's principal disbursed, from the LR-005 projection) | PortfolioExposureTests.EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_*, PortfolioExposureTests.PORT_004_* | 49bc75f6, fde9048a | Pass (test) |
| EXP-003 | Outstanding principal | CRMS | D | `Portfolio` | PortfolioExposureTests.EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_* | 49bc75f6, fde9048a | Pass (test) |
| EXP-004 | Undrawn commitment | CRMS | D | `Portfolio` (limit less drawn while the facility can draw; zero once settled) | PortfolioExposureTests.PORT_003_and_EXP_004_*, PortfolioExposureTests.PORT_004_and_EXP_004_* | 49bc75f6 | Pass (test) |
| EXP-005 | Total obligation: principal + posted unpaid interest + approved charges | CRMS | D | `Portfolio` (accrued interest not yet due is not an obligation) | PortfolioExposureTests.EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_* | 49bc75f6 | Pass (test) |
| EXP-006 | Due as of date | CRMS | D | `Portfolio` (`PortfolioArrears.Assess` on core banking's schedule) | PortfolioExposureTests.EXP_006_* | 49bc75f6 | Pass (test) |
| EXP-007 | Overdue after grace | CRMS | D | `Portfolio` | PortfolioArrearsTests.PORT_009_and_EXP_007_*, PortfolioArrearsTests.PORT_008_and_DOD_03_* | 49bc75f6 | Pass (test) |
| EXP-008 | Contingent/unassigned financing separate; unassigned EOP never drawn | CRMS | D | `Portfolio` (portal feed's approved less assigned EOP value) | PortfolioExposureTests.EXP_008_* | 49bc75f6, 26d54f23 | Pass (test) |
| P-ATTR | Borrower attribution: RH-SHF FAC + season; CPF approved structure; NAPEIFP ESP; GMP creates no exposure | CRMS | D | `Portfolio` (`PortfolioSnapshotService.Attribute`), `PortfolioRepository.GetSourceAttributesAsync` (NAPEIFP case), `NapeifpProgrammeService.LeaseToOwnReportAsync` | PortfolioExposureTests.P_ATTR_PORT_019_PORT_020_and_DOD_08_*; NapeifpAdapterTests.DOD_07_PORT_019_P_ATTR_*, ADP_009_* | fde9048a, a94426b9, e3425700, fc755edb | Pass (test). NAPEIFP farmers' lease-to-own arrangements are reported in the lease-to-own report (/napeifp/lease-to-own) as programme records owed to the ESP, never BOA exposure; BOA's exposure is the ESP's facility |
| P-DPD | DPD = max(0, as-of − effective due), grace and business days respected; configurable buckets | CRMS | D | `Portfolio` (`PortfolioArrears`; settings ArrearsBuckets, PortfolioGraceDays, PortfolioDueDateRule) | PortfolioArrearsTests.P_DPD_* | 49bc75f6 | Pass (test). Business days are weekends only: the CRMS holds no public-holiday calendar. Grace 0 and calendar days until BOA approves its own |
| P-PAR | PARn = principal of facilities with DPD > n ÷ eligible outstanding principal × 100 | CRMS | D | `Portfolio` (`PortfolioPar`, `PortfolioTally`) | PortfolioArrearsTests.PORT_010_PORT_012_P_PAR_and_DOD_04_* | 49bc75f6 | Pass (test). Taken literally (DPD greater than n), so PAR1 counts from day 2; BOA to confirm under P3 |
| P-RECOV | Recovery: only confirmed counts; cash, grain, mixed, reversed, unapplied, pending distinct | CRMS | D | `Portfolio` (`PortfolioRecovery.Classify`) | PortfolioRecoveryTests.PORT_013_PORT_014_and_P_RECOV_*, PortfolioRecoveryTests.PORT_015_*, PortfolioExposureTests.PORT_005_PORT_006_PORT_007_and_DOD_06_* | 49bc75f6, fde9048a | Pass (test) |
| P-METRICS | Collection efficiency, recovery rate, cure rate, roll rate; write-offs separate | BOA | D | `Portfolio` (`PortfolioQueryService.GetRecoveryAsync`) | PortfolioRecoveryTests.P_METRICS_* | 26d54f23 | Partial: built and tested on the defaults (P_METRICS_*); the bases await BOA (P3): efficiency = paid against what fell due in the month ÷ what fell due; recovery rate = net recovered ÷ (overdue at month start + due in month) |
| P-MOD-A | Executive summary | CRMS | D | `Portfolio`, page /portfolio | PortfolioExposureTests.PORT_002_P_MOD_A_and_P_PHASE_1_* | 26d54f23, c0b8273e | Pass (test) for the figures; the page needs a browser check on TEST |
| P-MOD-B | Programme exposure | CRMS | D | `Portfolio`, page /portfolio/programmes | PortfolioExposureTests.PORT_002_P_MOD_A_and_P_PHASE_1_* | 26d54f23, c0b8273e | Pass (test) for the figures; page needs a browser check on TEST |
| P-MOD-C | Geography | CRMS | D | `Portfolio`, page /portfolio/geography | PortfolioExposureTests.P_MOD_C_* | 26d54f23, c0b8273e | Pass (test) for the figures; page needs a browser check on TEST |
| P-MOD-D | Ageing | CRMS | D | `Portfolio`, page /portfolio/ageing | PortfolioArrearsTests.P_MOD_D_and_P_PHASE_2_* | 26d54f23, c0b8273e | Pass (test) for the figures; page needs a browser check on TEST |
| P-MOD-E | Recovery trends | CRMS | D | `Portfolio`, page /portfolio/recovery | PortfolioRecoveryTests.P_METRICS_P_MOD_E_and_P_PHASE_3_* | 26d54f23, c0b8273e | Pass (test) for the figures; page needs a browser check on TEST |
| P-MOD-F | Concentration | CRMS | D | `Portfolio`, page /portfolio/concentration | PortfolioExposureTests.P_MOD_F_*, PortfolioExposureTests.PORT_022_* | 26d54f23, c0b8273e | Pass (test) for the figures; page needs a browser check on TEST |
| P-MOD-G | Recovery cases (later release) | CRMS | D | `Portfolio` (`RecoveryCase`, `RecoveryCaseService`), page /portfolio/cases | PortfolioRecoveryTests.P_MOD_G_PORT_029_* | 26d54f23, c0b8273e | Pass (test); page needs a browser check on TEST |
| P-MOD-H | Reconciliation exceptions | CRMS | D | `Portfolio`, `NightlyRecon` (read live from the one register), page /portfolio/exceptions | PortfolioExposureTests.P_MOD_H_* | 26d54f23, c0b8273e | Pass (test); page needs a browser check on TEST |
| P-MOD-I | Monthly and seasonal trends (later release) | CRMS | D | `Portfolio`, page /portfolio/trends | PortfolioRecoveryTests.P_MOD_I_* | 26d54f23, c0b8273e | Pass (test); page needs a browser check on TEST |
| P-FILTER | Filters, all resource-scoped | CRMS | D | `Portfolio` (`PortfolioRowFilter`, applied in the database with the reader's programmes) | PortfolioAuthorisationTests.P_FILTER_P_ROLES_and_DOD_11_*, PortfolioExposureTests.PORT_021_* | fde9048a, 26d54f23 | Pass (test) |
| P-SNAP | Reproducible snapshots with watermark, projection and policy version; changes only by restatement | CRMS | D | `Portfolio` (`PortfolioReportingSnapshot`, `PortfolioSnapshotService`) | PortfolioSnapshotTests.P_SNAP_* | fde9048a, 2bbc757d | Pass (test); a scheduled build that keeps failing backs off instead of leaving a Failed row every pass (2bbc757d); the unique index on (AsOfDate, RestatementVersion) settling two builders is check AG |
| P-RECON | Reconciled against LR-005/LR-013; current and stale never mixed | CRMS | D | `Portfolio` (snapshot checks: register count, drawn, outstanding, repayments, reversals vs the mirror; confirmed postings mirrored; historical openings) | PortfolioSnapshotTests.PORT_023_and_P_RECON_*, PortfolioSnapshotTests.P_RECON_* | fde9048a | Pass (test) |
| P-TBL | Tables: portfolio snapshot, facility risk snapshot, recovery snapshot, recovery case, audit | CRMS | D | `Portfolio` (+ totals, checks, case actions, exports, grants, portal attributes) | PortfolioSnapshotTests.P_SNAP_and_P_TBL_*, PortfolioSnapshotTests.P_TBL_* | 49bc75f6, 8a4c2536 | Built, needs TEST check: the tables are in `LoanRepaymentWaveD1` (8a4c2536); not yet applied to any database (check AB) |
| P-API | Summary, exposure, ageing, PAR, recovery, concentration, facility risk, cases, exceptions, trends, exports | CRMS | D | `PortfolioController` (api/crms/portfolio/*) | OpenApiDocumentTests, PortfolioApiTests.P_API_* | 7ae8705b | Pass (test) |
| P-ROLES | Programme-scoped roles, masking, controlled exports, no writes | CRMS | D | `PortfolioAccess` (roles ProgrammeManager and RecoveryOfficer, programme grants), `AdminAssignableRoles` (Admin > Users) | PortfolioAuthorisationTests.P_ROLES_*, PortfolioApiTests.P_ROLES_*, AdminAssignableRolesTests.P_ROLES_* | 49bc75f6, 26d54f23, 76d4d76f | Pass (test); since 76d4d76f Admin > Users offers ProgrammeManager and RecoveryOfficer (the gap found on 2026-12-08); giving one from the screen is check AB step 5 |
| P-PERF | Indexed, paginated, incremental snapshots, background exports, p95 from staging data | CRMS | D | `Portfolio` (paged build, indexes led by the snapshot, page cap 500, export worker) | PortfolioPerformanceTests.PORT_027_and_P_PERF_* | fde9048a, 26d54f23 | Partial: built and tested in process; the p95 targets must be measured on TEST with staging-sized data |
| P-FEED | Inbound portal attribute feed keyed by CRMS facility id (state, LGA, crops, EOPs) | Both | D | `RhshfPortfolioFeedController` POST v1/portfolio/facility-attributes, `PortfolioFeedService` | PortfolioFeedTests.P_FEED_*, PortfolioApiTests.P_FEED_* | 26d54f23, 7ae8705b | Partial: CRMS half passes (refused while the switch is off, one message per (Source, MessageId) in memory); the unique index on MySQL is check AG; the portal sending the feed is not evidenced |
| P-PHASE-1 | Release 1 step 1: exposure by programme | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_002_P_MOD_A_and_P_PHASE_1_* | 26d54f23 | Pass (test) |
| P-PHASE-2 | Release 1 step 2: arrears, PAR30/PAR90, approaching due dates | CRMS | D | `Portfolio` | PortfolioArrearsTests.P_MOD_D_and_P_PHASE_2_* | 26d54f23 | Pass (test) |
| P-PHASE-3 | Release 1 step 3: confirmed recovery and reconciliation exceptions | CRMS | D | `Portfolio` | PortfolioRecoveryTests.P_METRICS_P_MOD_E_and_P_PHASE_3_*, PortfolioExposureTests.P_MOD_H_* | 26d54f23 | Pass (test) |
| PORT-001 | One facility | CRMS | D | `Portfolio` | PortfolioExposureTests.EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_* | fde9048a | Pass (test) |
| PORT-002 | Aggregation | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_002_* | fde9048a | Pass (test) |
| PORT-003 | Approved but undisbursed: not drawn | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_003_* | fde9048a | Pass (test) |
| PORT-004 | Partial disbursement | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_004_* | fde9048a | Pass (test) |
| PORT-005 | Confirmed repayment reduces exposure | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_005_PORT_006_PORT_007_and_DOD_06_* | fde9048a | Built, needs TEST check: proven on balances written as the read-back holds them; a real core banking repayment is check AG step 4 |
| PORT-006 | Pending: unchanged | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_005_PORT_006_PORT_007_and_DOD_06_*, PortfolioExposureTests.P_ATTR_* | fde9048a | Pass (test) |
| PORT-007 | Reversed: restored | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_005_PORT_006_PORT_007_and_DOD_06_* | fde9048a | Built, needs TEST check: a real core banking undo is check AG step 4 |
| PORT-008 | Grace: not overdue | CRMS | D | `Portfolio` | PortfolioArrearsTests.PORT_008_and_DOD_03_* | 49bc75f6 | Pass (test) |
| PORT-009 | One-day DPD | CRMS | D | `Portfolio` | PortfolioArrearsTests.PORT_009_and_EXP_007_* | 49bc75f6 | Pass (test) |
| PORT-010 | 31 days: PAR30 | CRMS | D | `Portfolio` | PortfolioArrearsTests.PORT_010_PORT_012_P_PAR_and_DOD_04_* | 49bc75f6 | Pass (test) |
| PORT-011 | Partial overdue | CRMS | D | `Portfolio` | PortfolioArrearsTests.PORT_011_* | 49bc75f6 | Built, needs TEST check: the allocation waterfall is core banking's; a partial payment on TEST is check AG step 4 |
| PORT-012 | PAR numerator uses whole principal | CRMS | D | `Portfolio` | PortfolioArrearsTests.PORT_010_PORT_012_P_PAR_and_DOD_04_* | 49bc75f6 | Pass (test) |
| PORT-013 | Cash counted once | CRMS | D | `Portfolio` | PortfolioRecoveryTests.PORT_013_PORT_014_and_P_RECOV_* | 49bc75f6 | Pass (test) |
| PORT-014 | Grain counted once | CRMS | D | `Portfolio` | PortfolioRecoveryTests.PORT_013_PORT_014_and_P_RECOV_* | 49bc75f6 | Pass (test) |
| PORT-015 | Mixed: no double count | CRMS | D | `Portfolio` | PortfolioRecoveryTests.PORT_015_* | 49bc75f6 | Pass (test) |
| PORT-016 | Duplicate event: no duplicate recovery | CRMS | D | `Portfolio` | PortfolioRecoveryTests.PORT_016_and_DOD_05_* | 49bc75f6 | Pass (test) |
| PORT-017 | Certified opening included | CRMS | D | `Portfolio` (`IPortfolioOpeningCertification`) | PortfolioExposureTests.PORT_017_PORT_018_and_DOD_07_* | fde9048a, 3867576c | Built, needs TEST check: reads LR-015 through `HistoricalOpeningCertificationReader` (PORT_018 and H_PANEL_and_FAC_R009_* use it); a facility linked before LR-015 recorded a status stays held out as uncertified; a certified loan counted in a snapshot is TEST check AE step 6 |
| PORT-018 | Uncertified held or excluded | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_017_PORT_018_and_DOD_07_*, PortfolioExposureTests.PORT_018_* | fde9048a | Pass (test) |
| PORT-019 | NAPEIFP ESP attribution | CRMS | E | `Portfolio`, `PortfolioRepository.GetSourceAttributesAsync`, `NapeifpFinancingAdapter` | PortfolioExposureTests.P_ATTR_PORT_019_PORT_020_and_DOD_08_*; NapeifpAdapterTests.DOD_07_PORT_019_P_ATTR_* | fde9048a, a94426b9, e3425700 | Pass (test). A NAPEIFP facility is attributed to the ESP with the ESP's state and LGA and the application's asset class |
| PORT-020 | CPF attribution | CRMS | E | `Portfolio`, `ProgrammeAdapters` | PortfolioExposureTests.P_ATTR_PORT_019_PORT_020_and_DOD_08_* | fde9048a | Pass (test): a booked CPF facility is reported under CPF with its legal borrower and the cooperative's state, LGA, crop and season (ProgrammeAdapterTests.PORT_020_P_ATTR_*, commit b0c4495e) |
| PORT-021 | RH-SHF season filter | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_021_* | 26d54f23 | Pass (test) |
| PORT-022 | Multi-currency | CRMS | D | `Portfolio` (totals per currency) | PortfolioExposureTests.PORT_022_* | fde9048a | Pass (test) |
| PORT-023 | CBS mismatch: exception | CRMS | D | `Portfolio` | PortfolioSnapshotTests.PORT_023_and_P_RECON_* | fde9048a | Pass (test) |
| PORT-024 | Stale: warning | CRMS | D | `Portfolio` | PortfolioSnapshotTests.PORT_024_and_DOD_10_* | 26d54f23 | Pass (test) |
| PORT-025 | Cross-programme denied | CRMS | D | `Portfolio` | PortfolioAuthorisationTests.PORT_025_* | 26d54f23 | Pass (test) |
| PORT-026 | Unauthorised export denied | CRMS | D | `Portfolio` | PortfolioAuthorisationTests.PORT_026_* | 26d54f23 | Pass (test) |
| PORT-027 | Large portfolio | CRMS | D | `Portfolio` | PortfolioPerformanceTests.PORT_027_and_P_PERF_* | 26d54f23 | Built, needs TEST check: 1,500 facilities in process; timings on MySQL with staging data (check AG step 6) |
| PORT-028 | Snapshot replay | CRMS | D | `Portfolio` (`PortfolioSnapshotService.ReplayAsync`) | PortfolioSnapshotTests.PORT_028_and_DOD_09_* | fde9048a | Pass (test) |
| PORT-029 | Case drill-down | CRMS | D | `Portfolio` | PortfolioRecoveryTests.P_MOD_G_PORT_029_* | 26d54f23 | Pass (test) |
| PORT-030 | Audit | CRMS | D | `Portfolio` (`PortfolioReportingAudit`) | PortfolioAuthorisationTests.PORT_030_* | 26d54f23 | Pass (test) |
| DOD-01 | Exposure from authoritative data | CRMS | D | `Portfolio` | PortfolioExposureTests.EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_* | fde9048a | Pass (test) |
| DOD-02 | Approved, drawn, outstanding distinct | CRMS | D | `Portfolio` | PortfolioExposureTests.EXP_001_EXP_002_EXP_003_EXP_005_PORT_001_DOD_01_and_DOD_02_* | fde9048a | Pass (test) |
| DOD-03 | Arrears and DPD follow BOA rules | CRMS | D | `Portfolio` | PortfolioArrearsTests.PORT_008_and_DOD_03_* | 49bc75f6 | Pass (test) against the settings; BOA has not yet approved the values (P3) |
| DOD-04 | PAR mathematically correct | CRMS | D | `Portfolio` | PortfolioArrearsTests.PORT_010_PORT_012_P_PAR_and_DOD_04_* | 49bc75f6 | Pass (test) |
| DOD-05 | Recoveries not double-counted | CRMS | D | `Portfolio` | PortfolioRecoveryTests.PORT_016_and_DOD_05_*, PortfolioRecoveryTests.PORT_015_* | 49bc75f6 | Pass (test) |
| DOD-06 | Reversals reflected | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_005_PORT_006_PORT_007_and_DOD_06_*, PortfolioRecoveryTests.P_METRICS_write_offs_* | fde9048a | Built, needs TEST check: a real core banking undo is check AG step 4 |
| DOD-07 | Opening balances certified | CRMS | D | `Portfolio` | PortfolioExposureTests.PORT_017_PORT_018_and_DOD_07_* | fde9048a, 3867576c | Built, needs TEST check: as PORT-017 |
| DOD-08 | Programme and borrower attribution accurate | CRMS | D | `Portfolio` | PortfolioExposureTests.P_ATTR_PORT_019_PORT_020_and_DOD_08_* | fde9048a | Pass (test) |
| DOD-09 | Snapshots reproducible | CRMS | D | `Portfolio` | PortfolioSnapshotTests.PORT_028_and_DOD_09_* | fde9048a | Pass (test) |
| DOD-10 | Reconciliation status and freshness visible | CRMS | D | `Portfolio` | PortfolioSnapshotTests.PORT_024_and_DOD_10_* | 26d54f23, c0b8273e | Pass (test); the banner needs a browser check on TEST |
| DOD-11 | Role-based access enforced | CRMS | D | `Portfolio` | PortfolioAuthorisationTests.P_FILTER_P_ROLES_and_DOD_11_* | 26d54f23 | Pass (test) |
| DOD-12 | Reports export correctly | CRMS | D | `PortfolioExportService`, `PortfolioSpreadsheetWriter` | PortfolioExportTests.DOD_12_* | 26d54f23 | Pass (test); the signed download route needs a browser check on TEST |
| DOD-13 | Performance and staging UAT pass | CRMS | D | `Portfolio` | UAT | — | Not done: needs staging-sized data on TEST, the p95 measurements and BOA's UAT; only the in-process 1,500-facility test exists (PORT-027). Check AG step 6 is the first measurement |
| DOD-14 | Production deployment separately authorised | BOA | E | `Certification` | Sign-off | — | Not started: BOA's |

## LR-018 (#22): integration with CRMSQA #1 to #4

Its tests reuse INT-001 onward; quote them as "LR-018 INT-nnn" to tell them from LR-006's. The deliverables are
`docs/loan-repayment/lr-018-integration.md`; the tests are in `tests/CRMS.Infrastructure.Tests/Integration/` (`Lr018ContractRegressionTests`,
`Lr018IntegrationTests`, `Lr018DatabaseCompatibilityTests`), `tests/CRMS.Infrastructure.Tests/RealDb/IntegrationRealDbTests` and
`tests/CRMS.API.Tests/ApiInventoryTests`. "Contract off and on" means every financial switch off, then every one on except the
CRMSQA#6 to #9 corrections (`ContractSwitchRegister`).

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| L18-REPORT | Per #1 to #4: objective, modules, entities, APIs, events, permissions, migrations, defects, tests, deployment, reuse, changes | CRMS | E | `lr-018-integration.md` §A | Review | ad5b3c32 | Done (document) |
| L18-SHARED | Shared services: identity, application, assessment, offer, booking, schedules, mirror, posting, reconciliation, MC, audit, notifications | CRMS | E | `lr-018-integration.md` §B, §C | Review | ad5b3c32 | Done (document) |
| L18-POLICY | Programme-specific policies; no programme ledgers | CRMS | E | `IntegrationMaps`, `Lr018DatabaseCompatibilityTests` | Lr018DatabaseCompatibilityTests.L18_DB_one_table_each_* | 278499c9 | Partial: no programme ledger is proven; the CPF and NAPEIFP policies themselves are LR-019's (`ProgrammeAdapters`) |
| L18-BORROWER | Borrower model per programme; receipts never create borrowers | CRMS | E | `CreditFacility`, `BorrowerPartyLink` | Lr018IntegrationTests.INT_009_*, INT_012_*, INT_010_and_INT_011_* | 8a1a70a2 | Partial: RH-SHF (the FAC) and GMP (existing facility, no borrower from a receipt) pass; CPF and NAPEIFP booking is LR-019's, the shared layer it uses is tested |
| L18-IDS | Canonical IDs; never merge borrowers on phone or contact | CRMS | E | `CanonicalReferenceResolver`, `BorrowerPartyLink`, `BorrowerPartyLinker` | Lr018IntegrationTests.INT_005_*, INT_006_* | 3fd7a66f, 8a1a70a2 | Pass (test). The unique indexes on real MySQL: TEST check INT18 |
| L18-LIFE | Lifecycle mapped to actual CRMS states; offer ≠ booked; booked ≠ drawn | CRMS | E | `CreditLifecycleMap` | Lr018IntegrationTests.INT_007_*, INT_008_* | 3fd7a66f, 8a1a70a2 | Pass (test) |
| L18-S7 | §7 LR-003 integration: no second register | CRMS | E | `CreditFacility` | Review; Lr018DatabaseCompatibilityTests.L18_DB_and_DOD_03_* | ad5b3c32 | Done (document) |
| L18-S8 | §8 LR-004: generic engine, no programme calculators | CRMS | E | `ScheduleVersion` | Review | ad5b3c32 | Done (document) |
| L18-S9 | §9 LR-005: single projection | CRMS | E | `LoanBalanceProjection` | Review; Lr018DatabaseCompatibilityTests.L18_DB_one_table_each_* | ad5b3c32 | Done (document) |
| L18-S10 | §10 LR-006: portal owns EOP/farmer/supply, CRMS owns credit and finance | Both | E | `lr-018-integration.md` §C | Review | ad5b3c32 | Partial: CRMS half documented; portal half not evidenced |
| L18-S11 | §11 LR-007 to LR-009 | Both | E | `lr-018-integration.md` §B | Review; Lr018IntegrationTests.INT_012_*, INT_014_* | ad5b3c32 | Partial: CRMS half documented and tested; portal half not evidenced |
| L18-S12 | §12 LR-010 and LR-011 | CRMS | E | `lr-018-integration.md` §B | Review; Lr018IntegrationTests.INT_013_*, INT_015_* | ad5b3c32 | Done (document) |
| L18-S13 | §13 LR-012 to LR-014: one approval engine | CRMS | E | `lr-018-integration.md` §B | Review; Lr018IntegrationTests.INT_018_* | ad5b3c32 | Done (document) |
| L18-S14 | §14 LR-015 | CRMS | E | `lr-018-integration.md` §B | Review; Lr018IntegrationTests.INT_017_* | ad5b3c32 | Done (document) |
| L18-S15 | §15 LR-016 and LR-017 on the same read models | CRMS | E | `lr-018-integration.md` §B | Review | ad5b3c32 | Done (document) |
| L18-DB | Database: duplicates, conflicting IDs, legacy FKs, missing uniques; no drop or rename of financial tables | CRMS | E | `BorrowerPartyLinks` unique indexes | Lr018DatabaseCompatibilityTests | 278499c9 | Pass (test) |
| L18-API | API inventory, contract tests, deprecation policy, versioned breaking changes | CRMS | E | `ApiInventoryTests`, `lr018-frozen-contracts.json` | ApiInventoryTests.L18_API_*, INT_022_* | ad5b3c32 | Pass (test) |
| L18-EVT | Canonical events mapped to existing contracts; no per-programme duplicates | CRMS | E | `CanonicalEventMap` | Lr018IntegrationTests.L18_EVT_*, INT_016_* | register commit | Pass (test) |
| L18-SEC | No new user store | CRMS | E | `lr-018-integration.md` §D | Review; Lr018IntegrationTests.INT_023_* | ad5b3c32 | Done (document) |
| L18-SWITCH | Programme and product switches, per-environment rollout, legacy mode, pilot, rollback; never bypass authority | CRMS | E | `FinancialSwitch`, `CanonicalBorrowerLinks`, `ContractSwitchRegister` | Lr018IntegrationTests.INT_025_*, INT_026_*; Lr018ContractRegressionTests.INT_025_* | 3fd7a66f, 8a1a70a2 | Pass (test). LR-020's activation gate is its own row |
| L18-RISK1 | `CREDIT_APPROVED` releases supply; trigger move needs decision D1 | BOA | — | `BOA` | Sign-off | — | Not done: BOA decision D1. The default is in place and tested (`INT_002_the_offer_ready_*`): CREDIT_APPROVED only after booking, FACILITY_BOOKED added |
| L18-RISK2 | New event families as new types at schemaVersion 1 (portal holds > 1) | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | LoanServicingSyncTests.A_repayment_is_confirmed_to_the_portal_once_with_its_split_and_source (schemaVersion 1); Lr018ContractRegressionTests.INT_002_with_the_contract_on_* | 4d21518 | Pass (test) |
| L18-RISK3 | Portal wording changes to "booked" | Portal | — | `Portal` | Portal suite | — | Not started (portal) |
| L18-RISK4 | #2 end-to-end proof outstanding (test-case reference to portal) | Both | E | `Lr018Integration` | Lr018ContractRegressionTests.INT_002_and_L18_RISK4_*; UAT U18-06 | 1b56e8e2 | Partial: CRMS half proven (RHSHF-2026-211529 verified by the portal 27 Nov, and the automated replay); the portal's screen check of status and stored terms is outstanding |
| L18-WEBHOOK | Production has never received a CRMS webhook; delivery to be fixed before relying on new families | CRMS | A | `ServicingPortalEvent`, `ServicingPortalEventWriter`, `RhshfCallbackDispatcher` | RhshfCallbackDispatcherTests (outbox only) | — | Not done: production delivery waits on the portal pointing at the production CRMS (#10 reply item 1) and a confirmed delivery; no CRMS code change |
| INT-001 | #1 regression | CRMS | E | `Lr018Integration` | Lr018ContractRegressionTests.INT_001_* | 1b56e8e2 | Pass (test), contract off and on |
| INT-002 | #2 regression | CRMS | E | `Lr018Integration` | Lr018ContractRegressionTests.INT_002_* | 1b56e8e2 | Pass (test), contract off and on |
| INT-003 | #3 regression | Both | E | `Lr018Integration` | Lr018ContractRegressionTests.INT_003_* | 1b56e8e2 | Partial: CRMS half passes; portal half not evidenced |
| INT-004 | #4 regression | CRMS | E | `Lr018Integration` | Lr018ContractRegressionTests.INT_004_* | 1b56e8e2 | Pass (test), contract off and on |
| INT-005 | Identity reused | CRMS | E | `CanonicalReferenceResolver`, `BorrowerPartyLinker` | Lr018IntegrationTests.INT_005_* | 8a1a70a2 | Pass (test) |
| INT-006 | Duplicate borrower mapping prevented | CRMS | E | `BorrowerPartyLinks` unique indexes, `BorrowerIdentityConflict` | Lr018IntegrationTests.INT_006_*; IntegrationRealDbTests.INT_028_* | 8a1a70a2 | Pass (test). On real MySQL: TEST check INT18 |
| INT-007 | Offer ≠ booked | CRMS | E | `CreditLifecycleMap` | Lr018IntegrationTests.INT_007_* | 8a1a70a2 | Pass (test) |
| INT-008 | Undisbursed: drawn unchanged | CRMS | E | `CreditFacility` | Lr018IntegrationTests.INT_008_* | 8a1a70a2 | Pass (test) |
| INT-009 | RH-SHF: correct FAC | CRMS | E | `FacilityOrigins.ForRhshf` | Lr018IntegrationTests.INT_009_* | 8a1a70a2 | Pass (test) |
| INT-010 | CPF: correct borrower | CRMS | E | `ProgrammeAdapters` | Lr018IntegrationTests.INT_010_and_INT_011_* (shared layer); ProgrammeAdapterTests (LR-019) | 8a1a70a2 | Partial: the shared layer (participant type, programme scope, cooperative and member kept apart) passes; the CPF adapter's booking test is LR-019's |
| INT-011 | NAPEIFP: correct ESP | CRMS | E | `ProgrammeAdapters` | Lr018IntegrationTests.INT_010_and_INT_011_* (shared layer); ProgrammeAdapterTests (LR-019) | 8a1a70a2 | Partial: the shared layer (ESP participant type and programme scope) passes; the NAPEIFP adapter's booking test is LR-019's |
| INT-012 | GMP references an existing facility | CRMS | E | `GrainOffsetService` | Lr018IntegrationTests.INT_012_* | 8a1a70a2 | Pass (test) |
| INT-013 | Cash: mirror updated once | CRMS | E | `LoanServicingSync` | Lr018IntegrationTests.INT_013_* | 8a1a70a2 | Pass (test). Core banking's own sweep: TEST check V |
| INT-014 | Grain: mirror updated once | CRMS | E | `GrainOffsetService`, `FinancialPostingOrchestrator` | Lr018IntegrationTests.INT_014_* | 8a1a70a2 | Built, needs TEST check: against the simulator; the GMP-offset payment type on the sandbox is check Y |
| INT-015 | Mixed: no over-settlement | CRMS | E | `RepaymentReservationService` | Lr018IntegrationTests.INT_015_*; ReservationRealDbTests | 8a1a70a2 | Pass (test). The cap under concurrency on real MySQL: check W |
| INT-016 | Duplicate event idempotent | CRMS | E | `LoanFinancialEvent`, `ServicingPortalEventWriter` | Lr018IntegrationTests.INT_016_* | 8a1a70a2 | Pass (test) |
| INT-017 | Historical: no duplicate facility | CRMS | E | Historical onboarding | Lr018IntegrationTests.INT_017_* | 8a1a70a2 | Pass (test). On the sandbox: check AE |
| INT-018 | Self-approval denied | CRMS | E | Approval engine | Lr018IntegrationTests.INT_018_* | 8a1a70a2 | Pass (test) |
| INT-019 | Core banking timeout | CRMS | E | `FinancialPostingOrchestrator` | Lr018IntegrationTests.INT_019_* | 8a1a70a2 | Built, needs TEST check: the simulator's timeout; a real sandbox timeout cannot be forced, the read-back path is check AC |
| INT-020 | GL mismatch: exception | CRMS | E | `GlReconciliationService` | Lr018IntegrationTests.INT_020_* | 8a1a70a2 | Built, needs TEST check: the simulator's unbalanced journal; core banking's own journals are read on TEST (check AC) |
| INT-021 | Reversal immutable | CRMS | E | `FinancialCorrectionService` | Lr018IntegrationTests.INT_021_* | 8a1a70a2 | Built, needs TEST check: against the simulator; the sandbox's undo is check AC |
| INT-022 | API backward compatibility | CRMS | E | `ApiInventoryTests`, `lr018-frozen-contracts.json` | ApiInventoryTests.INT_022_* | ad5b3c32 | Pass (test) |
| INT-023 | Permissions preserved | CRMS | E | Roles, `ApiInventoryTests` | Lr018IntegrationTests.INT_023_*; ApiInventoryTests.INT_022_and_INT_023_* | 8a1a70a2, ad5b3c32 | Pass (test) |
| INT-024 | Cross-programme denied | CRMS | E | Orchestrator, switch scopes, linker | Lr018IntegrationTests.INT_024_* | 8a1a70a2 | Pass (test) |
| INT-025 | Switch off: legacy behaviour (contract off and on) | Both | E | `ContractSwitchRegister` | Lr018ContractRegressionTests.INT_001_and_INT_025_*, INT_004_and_INT_025_*, INT_025_*; Lr018IntegrationTests.INT_025_* | 1b56e8e2, 8a1a70a2 | Partial: CRMS half passes; the portal's run with `CrmsUseCreditStatusContract` off and on is not evidenced (TEST check INT18 steps 2 and 3) |
| INT-026 | Pilot scoping | CRMS | E | `FinancialSwitch` | Lr018IntegrationTests.INT_026_* | 8a1a70a2 | Pass (test) |
| INT-027 | Restart | CRMS | E | `BorrowerPartyLinker` | Lr018IntegrationTests.INT_027_*; IntegrationRealDbTests.INT_027_and_INT_028_* | 8a1a70a2, 278499c9 | Built, needs TEST check: the in-memory restart passes; the real-MySQL test is skipped without Docker (check INT18 step 4) |
| INT-028 | Concurrency | CRMS | E | `BorrowerPartyLinks` unique indexes | IntegrationRealDbTests.INT_028_* | 278499c9 | Built, needs TEST check: real-MySQL only (check INT18 step 4) |
| INT-029 | Replay | CRMS | E | `ProjectionReplay`, resolver | Lr018IntegrationTests.INT_029_* | 8a1a70a2 | Pass (test) |
| INT-030 | Audit | CRMS | E | Resolver, mirror, outbox | Lr018IntegrationTests.INT_030_* | 8a1a70a2 | Pass (test) |
| L18-UAT | UAT includes the original #1 to #4 acceptance tests | Both | E | `lr-018-integration.md` §F | UAT | ad5b3c32 | Partial: the matrix (U18-01 to U18-23, with #4's U1 to U12) is written; staging UAT is BOA's and the portal's to run |
| DOD-01 | #1 to #4 specifications inspected | CRMS | E | `lr-018-integration.md` §A | Review | ad5b3c32 | Done (document) |
| DOD-02 | Capabilities and ownership documented | CRMS | E | `lr-018-integration.md` §B, §C | Review | ad5b3c32 | Done (document) |
| DOD-03 | No duplicate borrower or facility authority | CRMS | E | `BorrowerPartyLinks`, `CreditFacilities` | Lr018IntegrationTests.INT_006_*; Lr018DatabaseCompatibilityTests.L18_DB_and_DOD_03_* | 8a1a70a2, 278499c9 | Pass (test) |
| DOD-04 | No competing repayment ledger | CRMS | E | `lr-018-integration.md` §C | Review; Lr018DatabaseCompatibilityTests.L18_DB_one_table_each_* | ad5b3c32 | Done (document) |
| DOD-05 | Existing credit workflows functional | CRMS | E | `Lr018Integration` | Lr018ContractRegressionTests (INT-001 to INT-004) | 1b56e8e2 | Pass (test) |
| DOD-06 | Programme borrower rules preserved | CRMS | E | `ProgrammeAdapters` | Lr018IntegrationTests.INT_009_*, INT_010_and_INT_011_* | 8a1a70a2 | Partial: RH-SHF passes; CPF and NAPEIFP rules are LR-019's |
| DOD-07 | Financial events idempotent | CRMS | E | `LoanFinancialEvent` | Lr018IntegrationTests.INT_016_* | 8a1a70a2 | Pass (test) |
| DOD-08 | CBS/GL integration authoritative | CRMS | E | `GlReconciliationService` | Lr018IntegrationTests.INT_020_* | 8a1a70a2 | Built, needs TEST check (as INT-020) |
| DOD-09 | Maker-checker enforced | CRMS | E | Approval engine | Lr018IntegrationTests.INT_018_* | 8a1a70a2 | Pass (test) |
| DOD-10 | API and database compatibility verified | CRMS | E | `ApiInventoryTests`, `Lr018DatabaseCompatibilityTests` | ApiInventoryTests; Lr018DatabaseCompatibilityTests | 278499c9, ad5b3c32 | Pass (test) |
| DOD-11 | Historical FAC integrity preserved | CRMS | E | Historical onboarding | Lr018IntegrationTests.INT_017_* | 8a1a70a2 | Pass (test) |
| DOD-12 | Cross-programme security tested | CRMS | E | `Lr018Integration` | Lr018IntegrationTests.INT_024_* | 8a1a70a2 | Pass (test) |
| DOD-13 | #1 to #4 regression tests pass | CRMS | E | `Lr018Integration` | Lr018ContractRegressionTests | 1b56e8e2 | Pass (test) |
| DOD-14 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not done: BOA's staging UAT |
| DOD-15 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not done: BOA's sign-off (G8) |

## LR-019 (#23): CPF and NAPEIFP product adapters

One financial engine, many products. Adapters never post and keep no ledger. Two slices with their own
activation and UAT: slice A CPF first, slice B NAPEIFP (CRMS only unless decision N1 says otherwise).

Slice B (NAPEIFP) was built on lr/napeifp over lr/cpf (commits a94426b9, e3425700, fc755edb, 2a8b0d1e, 8f8ecf1c): `NapeifpFinancingAdapter` on the
new `FacilityTrack.Napeifp` (NAMP not reused), `ProgrammeAsset`, `ProgrammeSubsidy` with its own ledger, the `ProgrammeSubsidyTreatment`
approval, `NapeifpProgrammeService`, staff screens under /napeifp and 23 `NapeifpAdapterTests` plus 2 `NapeifpRealDbTests` (skipped without
Docker). Design: docs/loan-repayment/lr-019-adapters.md section 9; TEST checks: test-environment-checks.md section NAP.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| A19-DIFF | CPF vs NAPEIFP differences (applicant, borrower, beneficiaries, repayment, grace, evidence, subsidy) | CRMS | E | `Assessment` | Review: docs/loan-repayment/lr-019-adapters.md sections 5 and 9 | register commit, 8f8ecf1c | Done (document): CPF is slice A (section 5); NAPEIFP is slice B as built (section 9): ESP borrower, farmers never borrowers, assets, installation evidence, REA subsidy tracked separately, bank and virtual-account channels, no portal under N1 |
| A19-IFACE | Adapter interface: identity, applicant, borrower, application, product, offer, booking, schedule, repayment, eligibility, reconciliation, notification | CRMS | E | `IProgrammeFinancingAdapter` (+ `IProgrammeBorrowerResolver`, `IProgrammeProductPolicyProvider`, `IProgrammeFacilityMapper`, `IProgrammeRepaymentContractMapper`, `IProgrammeIntegrationValidator`), `ProgrammeAdapterRegistry`, `CpfFinancingAdapter`, `NapeifpFinancingAdapter`, `RhshfFinancingAdapter` | ProgrammeAdapterTests.A19_IFACE_DOD_02_*; CpfRepaymentAndEventTests.ADP_026_DOD_12_*; NapeifpAdapterTests.ADP_026_DOD_12_* | 749fa568, 70742690, 254e071f, a94426b9, e3425700 | Pass (test). CPF and NAPEIFP route through the one contract on their own tracks; RH-SHF is described by it and never routed through it |
| A19-NOLOAN | Membership never creates a loan | CRMS | E | `ProgrammeParticipant`, `CpfFinancingAdapter.LegalBorrowerType`, `MapApproved` | ProgrammeAdapterTests.ADP_002_A19_NOLOAN_CPF_002_* | 70742690, 254e071f | Pass (test) |
| CPF-001 | Cooperative mapped to its registration record | CRMS | E | `ProgrammeParticipant` (unique programme+type+source id, unique programme+type+registration), `ProgrammeFinancingService.ReceiveParticipantAsync`, two-person verification | ProgrammeAdapterTests.ADP_001_CPF_001_A19_COOP_A19_CANON_*; ProgrammeAdapterRealDbTests.ADP_016_ADP_029_one_cooperative_per_registration_record_* | 749fa568, 70742690, 254e071f, d57796e5 | Pass (test) in memory; the unique registration index under a race is a real-MySQL check (TEST) |
| CPF-002 | Member participation and eligibility kept | Both | E | `ProgrammeParticipant` (CooperativeMember, `Eligibility`), `ProgrammeMemberAllocation` | ProgrammeAdapterTests.ADP_002_A19_NOLOAN_CPF_002_* | 70742690, 254e071f | Partial: the CRMS keeps each member, its cooperative and its eligibility as sent, and never makes a loan of it (test passes); the portal's member register (faceoi #106) is not evidenced |
| CPF-003 | Approved borrower structure; no liability from membership | CRMS | E | `ProgrammeBorrowerModel` (policy) checked against the `CpfBorrower` setting (C19-1), `CpfFinancingAdapter.MapApproved` | ProgrammeAdapterTests.ADP_003_CPF_008_DOD_03_*, ADP_003_CPF_003_under_both_structures_*, CPF_003_C19_1_*, CPF_005_ADP_003_* | 70742690, 254e071f | Pass (test). Default structure Cooperative (plan default; C19-1 still BOA's), member-level booking available by setting and policy |
| CPF-004 | Credit assessment reused | CRMS | E | `ProgrammeFinancingService.RaiseCreditApprovalAsync` (LR-012 `ProgrammeCreditApproval`, FC maker + FC checker; optional reused CRMS credit application of the same company, not booked on its own track) | ProgrammeAdapterTests.CPF_004_*, ADP_022_DOD_10_* | 749fa568, 70742690, 254e071f | Pass (test) |
| CPF-005 | Book only approved facilities via LR-003 and core banking | CRMS | E | `ProgrammeFacilityBooking` (shared `RaiseFacilityBookingRequestHandler`, `DecideFacilityBookingRequestHandler`, `FacilityBookingGate`, `FacilityBookingRecorder`; FacilityBookingMakerChecker required for CPF) | ProgrammeAdapterTests.CPF_005_ADP_003_*, SLICE_A_* | 70742690, 254e071f | Pass (test) against the simulator; the first CPF booking on the sandbox is a TEST check |
| CPF-006 | Harvest-aligned schedules via LR-004 | CRMS | E | Core banking product (grace, tenor), `ProgrammeFinancingService.PreviewScheduleAsync` (Indicative), `ProgrammeScheduleShape`, LR-004 `ScheduleVersionRecorder` for the booked schedule | ProgrammeAdapterTests.ADP_004_ADP_005_CPF_006_CPF_007_CPF_ONION_DOD_06_* | 70742690, 254e071f | Built, needs TEST check: the preview and shape check pass against the simulator's product; the onion product on the sandbox (golden master) is the TEST check |
| CPF-007 | Configurable principal and interest grace | CRMS | E | `ProgrammeProductPolicy.PrincipalGraceMonths`, `InterestGraceMonths`; the core banking product's grace; `ProgrammeScheduleShape` | ProgrammeAdapterTests.ADP_004_ADP_005_CPF_006_CPF_007_CPF_ONION_DOD_06_*, A19_POLICY_DOD_05_CPF_CFG_* | 749fa568, 254e071f | Pass (test) for the configuration and the check; the sandbox product's grace is a TEST check |
| CPF-008 | Member-level facilities if BOA approves | BOA | E | Member and Both structures: one `ProgrammeFacilityMapping` per member, linked to the cooperative's umbrella line; `ProgrammeRepaymentAttribution` | ProgrammeAdapterTests.ADP_003_CPF_008_DOD_03_*; CpfRepaymentAndEventTests.CPF_008_CPF_010_* | 70742690, 254e071f, 4c34847a | Pass (test) for the CRMS side; BOA's decision C19-1 is open (default Cooperative, member booking off until the setting and a policy say Member) |
| CPF-009 | Guarantee references are evidence only, never a loan | CRMS | E | `ProgrammeGuaranteeReference` | ProgrammeAdapterTests.ADP_007_CPF_009_* | 749fa568, 254e071f | Pass (test) |
| CPF-010 | Financing, disbursement and repayments reconciled to facilities | CRMS | E | `ProgrammeFinancingService.ReconcileAsync` (ProgrammeFacilityMismatch, ProgrammeCbsMismatch), the shared nightly LR-005 run for CPF facilities, `ProgrammeRepaymentAttribution` | ProgrammeAdapterTests.CPF_010_*; CpfRepaymentAndEventTests.CPF_008_CPF_010_* | 70742690, 254e071f, 4c34847a | Pass (test) |
| CPF-CFG | Product configuration: crop, cycle, season, tenor, grace, method, frequency, harvest window, channels, attribution | CRMS | E | `ProgrammeProductPolicy` (method and rate are the core banking product's) | ProgrammeAdapterTests.A19_POLICY_DOD_05_CPF_CFG_* | 749fa568, 254e071f | Pass (test) |
| CPF-ONION | Onions pilot (6-month tenor, 4-month grace, cash) represented by configuration only | BOA | E | Policy CPF-ONION + a core banking product with 6 monthly periods and 4 months' grace | ProgrammeAdapterTests.ADP_004_ADP_005_CPF_006_CPF_007_CPF_ONION_DOD_06_* | 254e071f | Built, needs TEST check: proven on the simulator's product; the sandbox product and BOA's approval of the pilot terms are outstanding |
| NAP-001 | ESP mapped to its accreditation record | CRMS | E | `ProgrammeParticipant` (type Esp, accreditation number required, unique per programme), `NapeifpProgrammeService.RecordEspAsync`, two-person verification | NapeifpAdapterTests.ADP_008_NAP_001_*, ADP_022_the_ESPs_verification_needs_a_second_person | a94426b9, e3425700 | Pass (test) in memory; the unique accreditation index under a race is a real-MySQL check (TEST) |
| NAP-002 | ESP is the legal borrower | CRMS | E | `NapeifpFinancingAdapter` (`ProgrammeBorrowerModel.Esp`, the bank's NapeifpBorrower setting), `MapApproved`, `BookingTermsAsync` | NapeifpAdapterTests.ADP_008_NAP_001_NAP_002_* | a94426b9, e3425700 | Pass (test) |
| NAP-003 | Farmer eligibility and lease-to-own kept; no BOA farmer facility | CRMS | E | `ProgrammeParticipant` (type Farmer under its ESP, eligibility), `ProgrammeAsset` (beneficiary, lease term, instalment, transfer), `NapeifpFinancingAdapter.LegalBorrowerType` (farmer refused) | NapeifpAdapterTests.ADP_009_NAP_003_* | a94426b9, e3425700 | Pass (test) |
| NAP-004 | Asset references (solar kits, e-tricycles, others) | CRMS | E | `ProgrammeAsset` (type, normalised serial unique per programme and type, deployment place and GPS, gross cost), booking readiness needs the assets recorded | NapeifpAdapterTests.ADP_010_NAP_004_*, ADP_011_NAP_004_*, NAP_006_*; NapeifpRealDbTests.ADP_029_NAP_004_* | a94426b9, e3425700, 2a8b0d1e | Pass (test) in memory; the race on real MySQL is a TEST check |
| NAP-005 | ESP assessment separate from farmer eligibility | CRMS | E | `ProgrammeFinancingService.RaiseCreditApprovalAsync` (shared `ProgrammeCreditApproval`; farmer sub-limits refused for NAPEIFP; a reused CRMS credit application of the same company by registration or BOA account) | NapeifpAdapterTests.NAP_005_ADP_022_DOD_10_* | a94426b9, e3425700 | Pass (test) |
| NAP-006 | Existing booking and core banking | CRMS | E | `ProgrammeFacilityBooking` (on the adapter's track; FacilityBookingMakerChecker required), the LR-003 request, approval and gate | NapeifpAdapterTests.NAP_006_FR_009_ADP_023_ADP_028_*, ADP_008_* | a94426b9, e3425700 | Pass (test) against the simulator; the first ESP booking on the sandbox is a TEST check (section NAP) |
| NAP-007 | ESP schedules via LR-004 | CRMS | E | Core banking product, `ProgrammeFinancingService.PreviewScheduleAsync` (Indicative), LR-004 `ScheduleVersionRecorder` for the booked schedule | NapeifpAdapterTests.NAP_007_* | e3425700 | Built, needs TEST check: the preview and shape check pass against the simulator's product; the ESP product on the sandbox is the TEST check |
| NAP-008 | REA subsidy never auto-reduces principal | CRMS | E | `ProgrammeSubsidy` (own ledger), `ProgrammeProductPolicy.SubsidyTreatment` (HoldSeparately default), `NapeifpProgrammeService.RequestTreatmentAsync` | NapeifpAdapterTests.ADP_012_NAP_008_*, NAP_SUBSIDY_NAP_009_* | a94426b9, e3425700 | Pass (test) |
| NAP-009 | Installation evidence referenced | CRMS | E | `ProgrammeAsset` (installation reference, date, evidence fingerprint; two people), `ClaimAsync` (refused without it), `ReconcileAsync` (ProgrammeMissingInstallationEvidence after NapeifpInstallationEvidenceDays, held on the asset) | NapeifpAdapterTests.NAP_SUBSIDY_NAP_009_*, NAP_009_* | a94426b9, e3425700 | Pass (test) |
| NAP-010 | ESP channels and correctly attributed farmer collections | CRMS | E | Policy channels BANK_TRANSFER and VIRTUAL_ACCOUNT only, `NapeifpFinancingAdapter.ValidateChannel`, the shared cash route (virtual account to the ESP facility), `AttributeVirtualAccountCollectionsAsync`, `ProgrammeRepaymentAttribution` (ESP or farmer, with the asset) | NapeifpAdapterTests.ADP_014_NAP_010_*, NAP_010_A19_CHAN_*, NAP_010_CPF_010_* | a94426b9, e3425700 | Pass (test) against the simulator and the shared route; a virtual-account statement on TEST is a TEST check |
| NAP-SUBSIDY | Gross cost, entitlement, conditions, KPI completion, claim, receipt and principal treatment tracked separately | CRMS | E | `ProgrammeSubsidy` + `ProgrammeSubsidyEntry` (gross cost, entitlement within the policy cap, conditions, KPI, claim, two-person receipt, treatment; one REA payment counts once), `Reconcile` | NapeifpAdapterTests.NAP_SUBSIDY_NAP_009_*, ADP_012_*, ADP_013_*, A19_EVT_NAP_SUBSIDY_*; NapeifpRealDbTests.ADP_029_NAP_SUBSIDY_* | a94426b9, e3425700, 2a8b0d1e | Pass (test) in memory; the receipt race on real MySQL is a TEST check |
| A19-CANON | Canonical contract IDs; names never keys | CRMS | E | `ProgrammeFacilityMapping` (programme, participant, applicant, legal borrower, credit application, approved offer, policy version, facility, core banking reference, correlation id), `PortalProgrammePayload` | ProgrammeAdapterTests.ADP_001_CPF_001_A19_COOP_A19_CANON_*, CPF_005_ADP_003_*; CpfRepaymentAndEventTests.A19_EVT_every_programme_update_* | 749fa568, 70742690, 254e071f, 4c34847a | Pass (test) |
| A19-CHAN | Channels: CPF cash for the onion pilot; NAPEIFP bank/virtual account; grain disabled unless enabled | CRMS | E | `ProgrammeChannels`, `ProgrammeProductPolicy.AllowsChannel`, `CpfFinancingAdapter.ValidateChannel`, `NapeifpFinancingAdapter.ValidateChannel`, `PostingReadiness.Static` (grain refused on CPF and NAPEIFP) | ProgrammeAdapterTests.ADP_021_A19_CHAN_*; CpfRepaymentAndEventTests.ADP_006_DOD_09_*; NapeifpAdapterTests.NAP_010_A19_CHAN_ADP_021_* | 749fa568, 70742690, 254e071f, 4c34847a, a94426b9, e3425700 | Pass (test) |
| A19-POLICY | Versioned, approved, effective-dated product policy; immutable once used; no hardcoded rates | CRMS | E | `ProgrammeProductPolicy` | ProgrammeAdapterTests.A19_POLICY_DOD_05_CPF_CFG_*, ADP_019_ADP_020_* | 749fa568, 70742690, 254e071f | Pass (test) |
| A19-TBL | Tables: adapter configuration, borrower mapping, facility mapping, repayment policy, audit | CRMS | E | ProgrammeParticipants, ProgrammeProductPolicies, ProgrammeFinancingApplications (+ MemberAllocations, GuaranteeReferences), ProgrammeFacilityMappings, ProgrammeIntegrationAudits, ProgrammeRepaymentAttributions; NAPEIFP: ProgrammeAssets, ProgrammeSubsidies, ProgrammeSubsidyEntries | ProgrammeAdapterTests.A19_TBL_DOD_04_*; NapeifpAdapterTests (all) | 749fa568, 254e071f, a94426b9 | Pass (test) for the model; the migration is the integrator's (none on lr/cpf or lr/napeifp) |
| A19-API | Validate applicant, resolve borrower, policy, mapping, offer, facility, schedule, balance, repayment status, exceptions, audit | CRMS | E | `CpfProgrammeController` (v1/programmes/cpf), `ProgrammeFinancingService` reads; NAPEIFP staff screens (/napeifp) | ProgrammeAdapterApiTests.A19_API_*; OpenApiDocumentTests (all) | 17a019de, fc755edb | Pass (test) for CPF. NAPEIFP has no portal under N1: the same reads are its staff screens (built, checked by hand), and no NAPEIFP endpoint was added |
| A19-EVT | Programme events, versioned, idempotent; every webhook carries `programme` and `participantType` | CRMS | E | `ProgrammePortalEvents` (applicant type COOPERATIVE or ESP; PROGRAMME_SUBSIDY_CONFIRMED), `ServicingPortalEventWriter.RaiseProgrammeAsync`, PROGRAMME_* types, `RhshfCallbackDispatcher` programme target | CpfRepaymentAndEventTests.A19_EVT_*; NapeifpAdapterTests.A19_EVT_* | 70742690, 4c34847a, a94426b9, e3425700 | Pass (test). NAPEIFP's updates carry programme NAPEIFP and participant type ESP; under N1 their switch stays off and no ESP has a callback |
| A19-EXC | Exceptions: missing participant, wrong type, duplicate mapping, policy, channel, subsidy, evidence, mismatch | CRMS | E | Programme* `ServicingExceptionType` in the one register (never cleared by the read-back), intake refusals answered and audited; NAPEIFP raises ProgrammeUnverifiedSubsidy and ProgrammeMissingInstallationEvidence on the subsidy or asset, never the loan | ProgrammeAdapterTests.ADP_016_A19_EXC_*, CPF_010_*, ADP_017_*, ADP_019_ADP_020_*, ADP_021_*; NapeifpAdapterTests.NAP_SUBSIDY_NAP_009_*, NAP_009_*, ADP_015_ADP_016_* | 749fa568, 70742690, 254e071f, a94426b9, e3425700 | Pass (test) |
| A19-SEC | Programme, borrower and facility scope; policy approval; service-to-service auth | CRMS | E | `ApplicationForSourceAsync` (scoped to the applying cooperative), X-Api-Key + PortalInboundGuard, two-person policy approval, roles read from the database | ProgrammeAdapterTests.ADP_025_DOD_11_A19_SEC_*, ADP_022_DOD_10_*; ProgrammeAdapterApiTests.A19_SEC_* | 70742690, 254e071f, 17a019de | Pass (test) |
| A19-COOP | Portal sends participant type `COOPERATIVE`; CRMS resolves the legal borrower | Both | E | `ProgrammeFinancingService.ReceiveParticipantAsync`, `ReceiveApplicationAsync`, `ValidateApplicantAsync` | ProgrammeAdapterTests.ADP_001_*, ADP_017_* | 70742690, 254e071f, 17a019de | Partial: the CRMS half passes (tests); the portal's sending of COOPERATIVE is not evidenced |
| ADP-001 | CPF cooperative mapping | CRMS | E | `ProgrammeParticipant` | ProgrammeAdapterTests.ADP_001_CPF_001_A19_COOP_A19_CANON_* | 254e071f | Pass (test) |
| ADP-002 | Member without facility: no loan | CRMS | E | `ProgrammeParticipant`, `MapApproved` | ProgrammeAdapterTests.ADP_002_A19_NOLOAN_CPF_002_* | 254e071f | Pass (test) |
| ADP-003 | Borrower structure | CRMS | E | `CpfFinancingAdapter` | ProgrammeAdapterTests.ADP_003_CPF_008_DOD_03_*, ADP_003_CPF_003_*, CPF_005_ADP_003_* | 254e071f | Pass (test) |
| ADP-004 | Six-month tenor | CRMS | E | Policy tenor, core banking product, `ProgrammeFacilityBooking` tenor check | ProgrammeAdapterTests.ADP_004_ADP_005_CPF_006_CPF_007_CPF_ONION_DOD_06_* | 254e071f | Built, needs TEST check: simulator product; the sandbox golden master is the check |
| ADP-005 | Grace | CRMS | E | Policy grace, core banking product grace, `ProgrammeScheduleShape` | ProgrammeAdapterTests.ADP_004_ADP_005_CPF_006_CPF_007_CPF_ONION_DOD_06_* | 254e071f | Built, needs TEST check: as ADP-004 |
| ADP-006 | Cash via the shared service | CRMS | E | The shared LR-012 approval, LR-013 posting orchestrator and read-back on a CPF facility | CpfRepaymentAndEventTests.ADP_006_DOD_09_* | 4c34847a | Pass (test) |
| ADP-007 | Guarantee: no loan | CRMS | E | `ProgrammeGuaranteeReference` | ProgrammeAdapterTests.ADP_007_CPF_009_* | 254e071f | Pass (test) |
| ADP-008 | ESP mapping | CRMS | E | `ProgrammeParticipant` (Esp), `NapeifpFinancingAdapter` | NapeifpAdapterTests.ADP_008_* | a94426b9, e3425700 | Pass (test) |
| ADP-009 | Farmer: no BOA loan | CRMS | E | `NapeifpFinancingAdapter.LegalBorrowerType`, `MapApproved`, farmer never verified | NapeifpAdapterTests.ADP_009_* | a94426b9, e3425700 | Pass (test) |
| ADP-010 | Solar asset | CRMS | E | `ProgrammeAsset` (SolarIrrigationKit) | NapeifpAdapterTests.ADP_010_* | a94426b9, e3425700 | Pass (test) |
| ADP-011 | E-tricycle asset | CRMS | E | `ProgrammeAsset` (ElectricCargoTricycle, Other with description) | NapeifpAdapterTests.ADP_011_* | a94426b9, e3425700 | Pass (test) |
| ADP-012 | Entitlement: no early principal reduction | CRMS | E | `ProgrammeSubsidy.RecordEntitlement` / `DecideEntitlement` (no money), receipt and treatment refused before a claim | NapeifpAdapterTests.ADP_012_NAP_008_* | a94426b9, e3425700 | Pass (test) |
| ADP-013 | Subsidy receipt: approved treatment | BOA | E | `ProgrammeProductPolicy.SubsidyTreatment`, `ApprovalActionType.ProgrammeSubsidyTreatment` (four stages), FT-008 through `FinancialPostingOrchestrator`, `SyncTreatmentAsync` | NapeifpAdapterTests.ADP_013_DOD_08_ADP_022_*, NAP_SUBSIDY_* (held apart under the default rule) | a94426b9, e3425700 | Pass (test) for the CRMS mechanism against the simulator; which rule applies is BOA's (DOD-08): the default holds the subsidy apart; a goodwill credit on the sandbox is a TEST check |
| ADP-014 | Virtual account: correct ESP facility | CRMS | E | `CashCollectionAccount` (virtual, programme NAPEIFP, the ESP facility), the shared `CollectionRouteService` match, `ProgrammeAsset.LinkVirtualAccount`, `AttributeVirtualAccountCollectionsAsync` | NapeifpAdapterTests.ADP_014_NAP_010_CS_XPROG_* | a94426b9, e3425700 | Pass (test) |
| ADP-015 | Duplicate application idempotent | CRMS | E | `ProgrammeFinancingApplication` (unique programme + source id), `ReceiveApplicationAsync`, `RecordApplicationAsync` | ProgrammeAdapterTests.ADP_015_*; ProgrammeAdapterRealDbTests.ADP_015_ADP_029_*; NapeifpAdapterTests.ADP_015_ADP_016_* | 254e071f, d57796e5, e3425700 | Pass (test) in memory; the race on real MySQL is a TEST check |
| ADP-016 | Duplicate mapping prevented | CRMS | E | `ProgrammeFacilityMapping` (unique application + participant + umbrella, unique facility reference and facility), ProgrammeDuplicateMapping; one ESP per accreditation | ProgrammeAdapterTests.ADP_016_A19_EXC_*; ProgrammeAdapterRealDbTests.ADP_016_ADP_029_*; NapeifpAdapterTests.ADP_015_ADP_016_*, ADP_008_* | 254e071f, d57796e5, e3425700 | Pass (test) in memory; the races on real MySQL are a TEST check |
| ADP-017 | Wrong borrower rejected | CRMS | E | `CpfFinancingAdapter.ValidateParticipantType` | ProgrammeAdapterTests.ADP_017_* | 254e071f | Pass (test) |
| ADP-018 | Wrong programme rejected | CRMS | E | `ValidateProgramme` (CPF and NAPEIFP), `CpfProgrammeController` (wrong_programme) | ProgrammeAdapterTests.ADP_018_*; NapeifpAdapterTests.ADP_025_ADP_018_* | 254e071f, 17a019de, e3425700 | Pass (test) |
| ADP-019 | Missing policy blocked | CRMS | E | `PolicyInForceAsync` | ProgrammeAdapterTests.ADP_019_ADP_020_* | 254e071f | Pass (test) |
| ADP-020 | Unapproved policy blocked | CRMS | E | `PolicyInForceAsync`, `RaiseCreditApprovalAsync`, `BookingTermsAsync` | ProgrammeAdapterTests.ADP_019_ADP_020_* | 254e071f | Pass (test) |
| ADP-021 | Grain not enabled: blocked | CRMS | E | `ProgrammeProductPolicy`, `ValidateChannel`, `PostingReadiness.Static` (CPF and NAPEIFP) | ProgrammeAdapterTests.ADP_021_A19_CHAN_*; NapeifpAdapterTests.NAP_010_A19_CHAN_ADP_021_* | 254e071f, a94426b9, e3425700 | Pass (test) |
| ADP-022 | Self-approval denied | CRMS | E | LR-012 engine (`ProgrammeCreditApproval`, `FacilityBooking`, `ProgrammeSubsidyTreatment`), two-person verification, policy, installation, entitlement, KPI and receipt | ProgrammeAdapterTests.ADP_022_DOD_10_*; NapeifpAdapterTests.ADP_022_*, NAP_005_ADP_022_*, ADP_013_DOD_08_ADP_022_*, ADP_012_*, NAP_SUBSIDY_* | 254e071f, e3425700 | Pass (test) |
| ADP-023 | Core banking timeout | CRMS | E | `ProgrammeFacilityBooking.BookAsync` / `ReadBackAsync` over the shared LR-003 read-back; the subsidy treatment's posting read back by the orchestrator | ProgrammeAdapterTests.ADP_023_ADP_028_*; NapeifpAdapterTests.NAP_006_FR_009_ADP_023_ADP_028_* | 254e071f, e3425700 | Built, needs TEST check: proven against the simulator's timeout for CPF and NAPEIFP; the sandbox is the check |
| ADP-024 | Reversal via the shared service | CRMS | E | `FinancialCorrectionService` on a CPF facility | CpfRepaymentAndEventTests.ADP_024_* | 4c34847a | Pass (test) for the routing through the shared service; core banking's undo is LR-014's TEST check |
| ADP-025 | Cross-programme denied | CRMS | E | Scoped reads, `SwitchProgrammes.Covers`, the approval gate, adapters refusing each other's programmes and participants | ProgrammeAdapterTests.ADP_025_DOD_11_A19_SEC_*; NapeifpAdapterTests.ADP_025_ADP_018_DOD_11_AC_11_* | 254e071f, e3425700 | Pass (test) |
| ADP-026 | RH-SHF regression | CRMS | E | `RhshfFinancingAdapter` (described, not routed), unchanged RH-SHF paths, the CPF suite run with NAPEIFP wired | CpfRepaymentAndEventTests.ADP_026_DOD_12_*; NapeifpAdapterTests.ADP_026_DOD_12_*; the full RH-SHF suites | 4c34847a, e3425700 | Pass (test) |
| ADP-027 | #1 to #4 regression | CRMS | E | `RhshfCallbackDispatcher` (RH-SHF case first) | CpfRepaymentAndEventTests.ADP_027_*; the full #1 to #4 suites | 4c34847a | Pass (test) |
| ADP-028 | Restart | CRMS | E | Stateless services over the database | ProgrammeAdapterTests.ADP_023_ADP_028_*; ProgrammeAdapterRealDbTests.ADP_028_* | 254e071f, d57796e5 | Pass (test) in memory; real MySQL is a TEST check |
| ADP-029 | Concurrency | CRMS | E | Unique indexes and concurrency tokens on the programme tables (NAPEIFP: asset serial, virtual account, one subsidy per asset, one receipt key); the LR-003 gate | ProgrammeAdapterRealDbTests.ADP_015_ADP_029_*, ADP_016_ADP_029_*, ADP_029_DOD_13_*; NapeifpRealDbTests.ADP_029_NAP_004_*, ADP_029_NAP_SUBSIDY_* | d57796e5, 2a8b0d1e | Built, needs TEST check: real-MySQL tests, skipped without CRMS_REALDB_TESTS=1 |
| ADP-030 | Audit | CRMS | E | `ProgrammeIntegrationAudit` (staff intake, assets, subsidy steps, treatment, attribution, reconciliation) | ProgrammeAdapterTests.ADP_030_*; NapeifpAdapterTests.ADP_030_* | 254e071f, e3425700 | Pass (test) |
| SLICE-A | CPF slice with its own activation and UAT | CRMS | E | `CpfRepaymentAdapterEnabled` (CPF scope) with FacilityBookingMakerChecker, ApprovalEngineEnabled and ServicingPortalEventsEnabled for CPF | ProgrammeAdapterTests.SLICE_A_* | 70742690, 254e071f | Partial: the slice's own activation is built and tested (off by default, CPF-scoped); its staging UAT is not run |
| SLICE-B | NAPEIFP slice with its own activation and UAT | CRMS | E | `NapeifpRepaymentAdapterEnabled` (NAPEIFP scope) with FacilityBookingMakerChecker, ApprovalEngineEnabled (and ServicingPortalEventsEnabled, off under N1) for NAPEIFP | NapeifpAdapterTests.SLICE_B_* | a94426b9, e3425700 | Partial: the slice's own activation is built and tested (off by default, NAPEIFP-scoped, CPF's switch never turns it on); its staging UAT is not run |
| DOD-01 | Existing architecture assessed | CRMS | E | `Assessment` | Review: docs/loan-repayment/assessment/lr-001-i-multi-programme-engine.md section 4; docs/loan-repayment/lr-019-adapters.md | register commit | Done (document) |
| DOD-02 | Reusable adapters for CPF and NAPEIFP | CRMS | E | `IProgrammeFinancingAdapter`, `ProgrammeAdapterRegistry`, `CpfFinancingAdapter`, `NapeifpFinancingAdapter` | ProgrammeAdapterTests.A19_IFACE_DOD_02_* | 70742690, a94426b9, e3425700 | Pass (test) |
| DOD-03 | Legal borrower correct | CRMS | E | `CpfFinancingAdapter`, `NapeifpFinancingAdapter` | ProgrammeAdapterTests.ADP_003_CPF_008_DOD_03_*; NapeifpAdapterTests.ADP_008_*_DOD_03_* | 254e071f, e3425700 | Pass (test) |
| DOD-04 | No duplicate facility or ledger | CRMS | E | The one `CreditFacility` sourced from the mapping; unique indexes | ProgrammeAdapterTests.A19_TBL_DOD_04_*, CPF_005_ADP_003_*; ProgrammeAdapterRealDbTests.ADP_016_ADP_029_DOD_04_* | 254e071f, d57796e5 | Pass (test) in memory; real MySQL is a TEST check |
| DOD-05 | Product policies versioned | CRMS | E | `ProgrammeProductPolicy` | ProgrammeAdapterTests.A19_POLICY_DOD_05_CPF_CFG_* | 254e071f | Pass (test) |
| DOD-06 | CPF agricultural schedules supported | CRMS | E | Core banking product, `PreviewScheduleAsync`, `ProgrammeScheduleShape` | ProgrammeAdapterTests.ADP_004_ADP_005_CPF_006_CPF_007_CPF_ONION_DOD_06_* | 254e071f | Built, needs TEST check: as CPF-006 |
| DOD-07 | NAPEIFP ESP financing attributed | CRMS | E | `PortfolioRepository.GetSourceAttributesAsync` (NAPEIFP), `ProgrammeRepaymentAttribution` (ESP, farmer, asset), the lease-to-own report | NapeifpAdapterTests.DOD_07_PORT_019_P_ATTR_*, ADP_014_*, NAP_010_CPF_010_*; PortfolioExposureTests.P_ATTR_PORT_019_PORT_020_and_DOD_08_* | fde9048a, a94426b9, e3425700 | Pass (test) |
| DOD-08 | Subsidy accounting follows approved rules | BOA | E | `ProgrammeProductPolicy.SubsidyTreatment` (two-person, versioned), `ProgrammeSubsidy`, `ProgrammeSubsidyTreatment` approval, FT-008 | NapeifpAdapterTests.ADP_013_DOD_08_ADP_022_*, NAP_SUBSIDY_* | a94426b9, e3425700 | Partial: the CRMS follows whichever rule the approved policy carries (tests pass for both); BOA's approval of the accounting rule and of the FT-008 account mapping (REA payment type and GL) is outstanding, so the default holds the subsidy apart |
| DOD-09 | Repayments reuse existing services | CRMS | E | Shared cash routes, posting orchestrator, correction service | CpfRepaymentAndEventTests.ADP_006_DOD_09_*, ADP_024_* | 4c34847a | Pass (test) |
| DOD-10 | Maker-checker enforced | CRMS | E | LR-012 engine | ProgrammeAdapterTests.ADP_022_DOD_10_* | 254e071f | Pass (test) |
| DOD-11 | Cross-programme isolation | CRMS | E | Scoped reads, switch programmes, approval gate | ProgrammeAdapterTests.ADP_025_DOD_11_A19_SEC_* | 254e071f | Pass (test) |
| DOD-12 | RH-SHF functionality intact | CRMS | E | `RhshfFinancingAdapter`, unchanged RH-SHF paths | CpfRepaymentAndEventTests.ADP_026_DOD_12_*; full suite | 4c34847a | Pass (test) |
| DOD-13 | Real-database concurrency tests pass | CRMS | E | `ProgrammeAdapterRealDbTests`, `NapeifpRealDbTests` | ProgrammeAdapterRealDbTests (all); NapeifpRealDbTests (all) | d57796e5, 2a8b0d1e | Built, needs TEST check: written and skipped without Docker; checked on TEST |
| DOD-14 | Staging UAT accepted | BOA | E | `Certification` | UAT | — | Not started: BOA's staging UAT |
| DOD-15 | Production activation separately authorised | BOA | E | `Certification` | Sign-off | — | Not started: BOA's sign-off (G8) |

## LR-020 (#24): release certification and controlled activation

Compilation, unit tests or a staging deploy are never financial acceptance. The release gates are
GATE-G1 to GATE-G8 here, so they are not confused with LR-013's decisions G1 to G3.

| ID | Meaning | Owner | Wave | Component | Test | Commit | Status |
|---|---|---|---|---|---|---|---|
| L20-TRACE | Traceability register for LR-001 to LR-019 (this document) with branch, commit, migration, contract, test, result, evidence, defect, decision | CRMS | E | `Certification` | Review | — | Not started |
| GATE-G1 | Architecture and traceability: every critical requirement maps to a component and a test; switches off by default | CRMS | E | `Certification` | Review | — | Not started |
| GATE-G2 | Calculations: golden master within rounding policy; schedule, receipt and principal invariants | Both | E | `Certification`, `ScheduleVersions` | GoldenMasterLiveIntegration | — | Not started |
| GATE-G3 | Real-MySQL concurrency: no duplicate booking, repayment, settlement, reversal or opening activation | CRMS | E | `Certification` | AllRealDbSuites | — | Not started |
| GATE-G4 | CBS/GL chain programme txn → instruction → CBS → GL → mirror → borrower view; unknowns held | CRMS | E | `Certification`, `PostingOrchestrator` | PostingAuditTraceTests | — | Not started |
| GATE-G5 | Security and maker-checker: IC/FC, limits, delegation, bypass, cross-borrower and cross-programme denials | CRMS | E | `Certification`, `ApprovalEngine` | MakerCheckerSecuritySuite | — | Not started |
| GATE-G6 | End-to-end UAT scenarios A to J | Both | E | `Certification` | UAT | — | Not started |
| GATE-G7 | Operational readiness: config inventory, secrets, monitoring, alerts, queues, backups, runbooks | CRMS | E | `Certification` | Review | — | Not started |
| GATE-G8 | BOA sign-off: Technical Lead, Credit Risk, IC, FC, Programme Owner, Release Authority | BOA | — | `BOA` | Sign-off | — | Not started |
| E2E-A | RH-SHF cash: facility → schedule → bank → CBS → GL → mirror → FAC dashboard | Both | E | `Certification` | UAT | — | Not started |
| E2E-B | GMP grain: batch → e-WR → valuation → allocation → MC → CBS → GL → balance | Both | E | `Certification` | UAT | — | Not started |
| E2E-C | Partial GMP: 30 MT, 20 MT to loan, 10 MT to cash | Both | E | `Certification` | UAT | — | Not started |
| E2E-D | Mixed: ₦10m due, ₦7m cash, ₦6m grain, ₦3m excess per source, no negative balance | Both | E | `Certification` | UAT | — | Not started |
| E2E-E | Historical: reconstruct → IC/FC → activate → new repayment | CRMS | E | `Certification` | UAT | — | Not started |
| E2E-F | CPF | CRMS | E | `Certification` | UAT | — | Not started |
| E2E-G | NAPEIFP (bank or virtual account) | CRMS | E | `Certification` | UAT | — | Not started (UAT). The CRMS side is built and passes against the simulator (NapeifpAdapterTests.ADP_014_*, NAP_010_*, commit e3425700); the staging run is test-environment-checks.md section NAP and BOA's UAT |
| E2E-H | Reversal → compensation → restoration → notification | Both | E | `Certification` | UAT | — | Not started |
| E2E-I | Timeout → Unknown → read-back → resolution | CRMS | E | `Certification` | UAT | — | Not started |
| E2E-J | Security denials, audited | Both | E | `Certification` | UAT | — | Not started |
| PHASES | Activation phases 0 disabled to 5 monitoring; read-only shadow first; no automatic expansion | CRMS | E | `Switches`, `Certification` | ActivationGateTests | — | Not started |
| SW-1 | LoanRepaymentEngineEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once | 651b97d, bb56e87 | Pass (test). Registered, off, two-person; every CRMS posting type needs it on, with PostingOrchestratorEnabled (FinancialTransactionTypes) |
| SW-2 | CashRepaymentPostingEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once | 651b97d, bb56e87 | Pass (test). Registered, off, two-person; the cash repayment posting type needs it on (FinancialTransactionTypes) and the cash overview shows it (CashQueryService, LR-010) |
| SW-3 | GrainRepaymentPostingEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once | 651b97d, bb56e87 | Pass (test). Registered, off, two-person; grain intake, the check before an offset is posted and the GMP offset posting type need it on (LR-007, LR-009) |
| SW-4 | MixedRepaymentEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once | 651b97d, bb56e87 | Pass (test). Registered, off, two-person; mixed repayment, the reservation ledger and the mixed posting type need it on (LR-011) |
| SW-5 | HistoricalFacilityOnboardingEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once; HistoricalOnboardingLr015Tests.SW_5_with_historical_onboarding_off_nothing_is_discovered_received_reconstructed_certified_or_activated | 651b97d, bb56e87, ff3f98a7 | Pass (test). Registered, off, two-person; the historical facility link (LR-003) and, since Wave D, the whole LR-015 onboarding (discover, evidence, reconstruct, certify, activate) need it on |
| SW-6 | FinancialReversalEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once; ReversalTests.FINANCIAL_REVERSAL_ENABLED_off_refuses_every_request_and_holds_an_approved_one | 651b97d, bb56e87, af45a8a2 | Pass (test). Registered, off, two-person; the reversal posting type and, since Wave D, every LR-014 correction and the register's lifecycle actions need it on; an approved correction waits while it is off |
| SW-7 | CpfRepaymentAdapterEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once | 651b97d, bb56e87 | Pass (test). Registered, off, two-person; nothing reads it yet because its feature is a later wave |
| SW-8 | NapeifpRepaymentAdapterEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder`, `NapeifpFinancingAdapter`, `NapeifpProgrammeService` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once; NapeifpAdapterTests.SLICE_B_* | 651b97d, bb56e87, a94426b9, e3425700 | Pass (test). Registered, off, two-person; it now gates everything NAPEIFP (slice B), and CPF's switch never turns it on |
| SW-9 | PortfolioFinancialReportingEnabled | CRMS | A | `FinancialSwitch`, `FinancialSwitchNames`, `ServicingControlsSeeder` | FinancialSwitchTests.All_fifty_switches_are_catalogued_with_a_label_description_and_deactivation_procedure; ServicingControlsTests.Seeder_registers_every_switch_off_and_every_policy_default_once, Two_people_turn_a_switch_on_and_it_takes_effect_at_once; PortfolioSnapshotTests.P_SNAP_the_scheduled_run_takes_one_snapshot_a_day_after_the_snapshot_hour_and_only_with_the_switch_on, PortfolioFeedTests.P_FEED_is_refused_while_the_switch_is_off_and_its_state_drives_geography_when_the_setting_says_so | 651b97d, bb56e87, fde9048a, 5d576227 | Pass (test). Registered, off, two-person; since Wave D it gates LR-017 portfolio reporting and the portal attribute feed, read for the whole environment |
| SW-AUDIT | Each switch records environment, programme, product, scope, approval ref, activated at/by, deactivation and audit | CRMS | E | `Switches`, `Certification` | ActivationGateTests | — | Not started |
| EVREG | Evidence register (issue, requirement, test, environment, commit, migration, expected, actual, result, reviewer, date), reproducible | CRMS | E | `Certification` | Review | — | Not started |
| SEVERITY | P0 blockers (duplicate posting, wrong balance, unreconciled, MC bypass, ...); no open P0 at activation | BOA | E | `Certification` | Sign-off | — | Not started |
| TS-01 | Suite FinancialCalculationGoldenMaster | CRMS | E | `Certification` | GoldenMasterLiveIntegration | — | Not started |
| TS-02 | Suite FacilityBookingIntegration | CRMS | E | `Certification` | BookingRealDbTests | — | Not started |
| TS-03 | Suite RepaymentAllocation | CRMS | E | `Certification` | TxnReadbackSimTests | — | Not started |
| TS-04 | Suite GrainSettlementExclusivity | Both | E | `Certification` | GrainOffsetRealDbTests | — | Not started |
| TS-05 | Suite CashRepaymentReconciliation | CRMS | E | `Certification` | CashRepaymentSimTests | — | Not started |
| TS-06 | Suite MixedRepaymentConcurrency | CRMS | E | `Certification` | ReservationRealDbTests | — | Not started |
| TS-07 | Suite MakerCheckerSecurity | CRMS | E | `Certification` | MakerCheckerSecuritySuite | — | Not started |
| TS-08 | Suite CoreBankingPostingContract (simulator ignores Idempotency-Key like the sandbox) | CRMS | E | `Certification` | PostingOrchestratorSimTests | — | Not started |
| TS-09 | Suite GeneralLedgerReconciliation | CRMS | E | `Certification` | GlReadbackTests | — | Not started |
| TS-10 | Suite FinancialReversal | CRMS | E | `Certification` | ReversalRealDbTests | — | Not started |
| TS-11 | Suite HistoricalOpeningBalance | CRMS | E | `Certification` | HistoricalOnboardingRealDbTests | — | Not started |
| TS-12 | Suite CrossProgrammeIntegration | CRMS | E | `Certification` | IntegrationRegressionTests | — | Not started |
| TS-13 | Suite FinancialActivationGate | CRMS | E | `Certification` | ActivationGateTests | — | Not started |
| MIGCTL | Migration controls: inventory, order, staging test, uniques, no history rewrite, no auto-activation, rollback/forward-fix | CRMS | E | `Certification` | MigrationSafetyTests | — | Not started |
| L20-INV | Invariants: principal; receipt = applied + unapplied; quantity = cash + offset + unallocated; mixed ≤ eligible; reversal ≤ reversible; debits = credits | Both | E | `Certification` | AllRealDbSuites | — | Not started |
| UAT-001 | Offer without booking: no facility | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-002 | Booking: one facility | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-003 | Duplicate booking prevented | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-004 | Amortisation golden master | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-005 | Grace | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-006 | Cash: one posting | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-007 | Duplicate bank callback once | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-008 | Grain: one posting | Both | E | `Certification` | UAT | — | Not started |
| UAT-009 | Duplicate e-WR quantity blocked | Portal | — | `Portal` | UAT | — | Not started |
| UAT-010 | Partial GMP exclusive | Both | E | `Certification` | UAT | — | Not started |
| UAT-011 | Mixed: no over-allocation | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-012 | Excess cash: approved treatment | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-013 | Excess grain: approved reclassification | Both | E | `Certification` | UAT | — | Not started |
| UAT-014 | Timeout held | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-015 | Duplicate CBS callback once | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-016 | Missing GL: hold | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-017 | Self-approval denied | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-018 | Unauthorised posting denied | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-019 | Reversal: compensation | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-020 | Duplicate reversal prevented | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-021 | Historical opening certified and reconciled | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-022 | Duplicate activation prevented | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-023 | CPF borrower | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-024 | NAPEIFP ESP | CRMS | E | `Certification` | UAT | — | Not started (UAT). The CRMS side is built and tested (NapeifpAdapterTests, commit e3425700); BOA's staging UAT |
| UAT-025 | RH-SHF sync status | Both | E | `Certification` | UAT | — | Not started |
| UAT-026 | FAC statement | Both | E | `Certification` | UAT | — | Not started |
| UAT-027 | PAR/arrears | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-028 | Cross-borrower denied | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-029 | Cross-programme denied | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-030 | Concurrent repayment: no over-settlement | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-031 | Restart | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-032 | Event replay | Both | E | `Certification` | UAT | — | Not started |
| UAT-033 | Switch off: no activation | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-034 | Scoped pilot | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-035 | Deactivation blocks posting | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-036 | Historical replay | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-037 | CBS/GL: no differences | CRMS | E | `Certification` | UAT | — | Not started |
| UAT-038 | Audit | CRMS | E | `Certification` | UAT | — | Not started |
| DLV-A | Traceability matrix | CRMS | E | `Certification` | Review | — | Not started |
| DLV-B | Golden-master workbook | Both | E | `Certification` | GoldenMasterLiveIntegration | — | Not started |
| DLV-C | Real-MySQL concurrency evidence | CRMS | E | `Certification` | AllRealDbSuites | — | Not started |
| DLV-D | CBS/GL contract evidence (simulator) | CRMS | E | `Certification` | PostingOrchestratorSimTests | — | Not started |
| DLV-E | Security/MC evidence | CRMS | E | `Certification` | MakerCheckerSecuritySuite | — | Not started |
| DLV-F | Staging UAT report | Both | E | `Certification` | UAT | — | Not started |
| DLV-G | Production readiness assessment | CRMS | E | `Certification` | Review | — | Not started |
| DLV-H | Activation plan | CRMS | E | `Certification` | Review | — | Not started |
| DLV-I | Final financial certification (scope, evidence, residual risks) | BOA | — | `BOA` | Sign-off | — | Not started |
| DOD-01 | Release-critical requirements traceable | CRMS | E | `Certification` | Review | — | Not started |
| DOD-02 | #1 to #4 regression tests pass | CRMS | E | `Lr018Integration` | Lr018ContractRegressionTests | 1b56e8e2 | Pass (test) |
| DOD-03 | Calculations independently certified | Both | E | `Certification` | GoldenMasterLiveIntegration | — | Not started |
| DOD-04 | Balances reconcile to core banking | CRMS | E | `NightlyRecon` | NightlyReconTests | — | Not started |
| DOD-05 | GL reconciliation passes | CRMS | E | `PostingOrchestrator` | GlReadbackTests | — | Not started |
| DOD-06 | Duplicate posting prevented | CRMS | E | `PostingOrchestrator` | PostingOrchestratorRealDbTests | — | Not started |
| DOD-07 | Cash, grain and mixed pass end-to-end UAT | Both | E | `Certification` | UAT | — | Not started |
| DOD-08 | Partial GMP settlement enforced | Both | E | `GrainOffset` | GrainOffsetTests | — | Not started |
| DOD-09 | Reversals and exception recovery pass | CRMS | E | `Corrections` | ReversalTests | — | Not started |
| DOD-10 | Historical openings certified | CRMS | E | `HistOnboarding` | HistoricalOnboardingTests | — | Not started |
| DOD-11 | Maker-checker and security pass | CRMS | E | `ApprovalEngine` | MakerCheckerSecuritySuite | — | Not started |
| DOD-12 | Real-database concurrency tests pass | CRMS | E | `Certification` | AllRealDbSuites | — | Not started |
| DOD-13 | Unknown outcomes handled safely | CRMS | E | `PostingOrchestrator` | PostingOrchestratorSimTests | — | Not started |
| DOD-14 | Runbooks and monitoring ready | CRMS | E | `Certification` | Review | — | Not started |
| DOD-15 | No open P0 in activation scope | CRMS | E | `Certification` | Review | — | Not started |
| DOD-16 | Production switches stay off until authorised | CRMS | E | `Switches` | ServicingSwitchTests | — | Not started |
| DOD-17 | BOA accepts staging UAT evidence | BOA | — | `BOA` | Sign-off | — | Not started |
| DOD-18 | Final production activation separately approved | BOA | — | `BOA` | Sign-off | — | Not started |

---

## Defaults used for open BOA decisions

Every decision below is still BOA's. Until BOA answers, the build uses the default shown, keeps it
configurable where the column says so, and keeps the behaviour behind a switch that defaults OFF. No
default changes production behaviour on its own. "Decided" marks a decision the PM has already given.

| Issue | Code | Question | Default used | Configurable |
|---|---|---|---|---|
| LR-001 | Dec 1 | RH-SHF schedule: one payment at 9 months (as booked) or 6 months' grace then 3 monthly | Mirror whatever schedule core banking holds for the loan; no CRMS schedule. The product change, if any, is BOA's in core banking | n/a (core banking product) |
| LR-001 | Dec 2 | Where the official balance lives | Core banking. The CRMS mirrors, approves, reconciles and reports; no second balance | No |
| LR-001 | Dec 3 | Who records and approves a cash repayment | Product & Segment records; IC and FC approve (as the draft minutes say), through the LR-012 matrix | Yes (matrix) |
| LR-001 | Dec 4 | When a grain repayment counts | Only when core banking has posted it and the CRMS has reconciled it; valuation date is the portal's | No |
| LR-001 | BD-01 | Facility authority | Final signed approval and accepted offer; booking source is core banking | No |
| LR-001 | BD-02 | Interest policy | Core banking product settings, unchanged | n/a |
| LR-001 | BD-03 | GMP valuation date | Portal's (warehouse acceptance proposed); the CRMS never values grain | n/a (portal) |
| LR-001 | BD-04 | Grain ownership transfer | Portal and BOA; no CRMS effect | n/a |
| LR-001 | BD-05 | Excess repayment | Never a negative balance; collection-route excess to suspense; refunds only two-person | Yes |
| LR-001 | BD-06 | Cash repayment responsibilities | As Dec 3 | Yes (matrix) |
| LR-001 | BD-07 | GMP conversion after dispatch | Not supported by the CRMS; portal allocation workflow only | n/a |
| LR-001 | BD-08 | Historical facilities | Certified through LR-015 from core banking records; no re-booking | No |
| LR-001 | BD-09 | Reversals | Compensating reversal only, LR-012 approval, one reversal per transaction | Yes (matrix) |
| LR-001 | BD-10 | Multi-programme boundaries | RH-SHF FAC now; CPF and NAPEIFP adapters off until decided | Yes (switches) |
| LR-002 | Dec 1 | Official terms and balance | Core banking (LR-001 Dec 2); CRMS keeps only approval, history, borrower types, programmes, facilities | No |
| LR-002 | Dec 2 | Who makes and approves product changes | System Admin or Risk Manager makes; a different person in either role approves | Yes (roles) |
| LR-002 | Dec 3 | Facilities with drawdowns for RH-SHF | No: one loan per approved case, fully disbursed; drawdowns built behind a switch, off | Yes (switch) |
| LR-002 | Dec 4 | Product categories and borrower types | Input, production, asset financing; FAC, cooperative member, individual, ESP | Yes (lookup) |
| LR-003 | BD-01 | When the loan counts as owed | At core banking's confirmed disbursement | No |
| LR-003 | BD-02 | Who authorises a booking | Disbursement Officer requests; GM Finance approves; never the same person | Yes (matrix) |
| LR-003 | BD-03 | Which system owns the loan account | Core banking (LR-001 Dec 2) | No |
| LR-003 | BD-04 | Partial drawdowns | Off (as LR-002 Dec 3) | Yes (switch) |
| LR-003 | BD-05 | Interest commencement | Core banking disbursement date, per product | n/a |
| LR-003 | BD-06 | Which supply evidence is a drawdown | None; only core banking disbursement | No |
| LR-003 | BD-07 | Wet Season opening balances | Core banking loan record certified through LR-015 | No |
| LR-003 | BD-08 | Borrower and guarantor exposure at booking | Shown to the checker; never auto-rejects | Yes |
| LR-003 | BD-09 | Uncertain booking outcome | Read back from core banking, continue the same loan, never book a new one; a named officer resolves the rest | No |
| LR-003 | BD-10 | Booking reconciliation sign-off | IC and FC checkers | Yes (matrix) |
| LR-004 | Rule 1 | Grace-period interest | Whatever the core banking product holds; capitalisation stays off | n/a |
| LR-004 | Rule 2 | Rounding | Core banking product setting; bank-wide half-to-even | n/a |
| LR-004 | Rule 3 | Interest basis | Core banking product setting | n/a |
| LR-004 | Rule 4 | Early repayment | Core banking product's reschedule strategy, unchanged | n/a |
| LR-004 | Rule 5 | Holidays and month-end | Core banking calendar as configured | n/a |
| LR-004 | Rule 6 | What the borrower sees | Full schedule and balance, own facilities only (LR-006 D3, decided) | No |
| LR-005 | Q1 | GMP settlement as a repayment source (Route C) | Decided: assessment only; no sweep built | No |
| LR-005 | Q2 | What establishes drawn principal | Core banking-confirmed disbursement only | No |
| LR-005 | Q3 | What the FAC may see | Decided: detailed read-only statement, own facilities | No |
| LR-005 | Dec 1 | Repayment order | Core banking product order (penalties, fees, interest, principal; oldest first) | n/a |
| LR-005 | Dec 2 | Overpayments | Core banking marks the loan overpaid; refund only by two-person request | Yes (matrix) |
| LR-005 | Dec 3 | Backdated payments | Not offered through the CRMS; value date = posting date | Yes (switch) |
| LR-005 | Dec 4 | Who requests and approves adjustments and reversals | Disbursement Officer requests; GM Finance approves, via the LR-012 matrix | Yes (matrix) |
| LR-005 | Dec 5 | Route C authority | Off | Yes (switch) |
| LR-006 | D1 | Supplier gate and `CREDIT_APPROVED` | Decided: #75 gate unchanged; `CREDIT_APPROVED` keeps its current meaning; new families have no supply effect | No |
| LR-006 | D2 | Balance freshness | Decided: 24 hours display threshold | Yes (setting) |
| LR-006 | D3 | FAC visibility | Decided: detailed read-only, own facilities | No |
| LR-007 | B1 | May GMP proceeds repay a loan | Decided (BR-GMP-007-01): yes, by quantity allocation | No |
| LR-007 | B2 | Offset share value | Superseded by LR-008 E3; the CRMS takes the authorised amount as sent | n/a (portal) |
| LR-007 | B3 | Partial split of a batch | Decided: allowed | No |
| LR-007 | B4 | Who makes and checks an allocation | Portal: IC maker, FC checker | n/a (portal) |
| LR-007 | Dec 1 | GMP-offset payment type and GL account | Payment type ID is a setting; offset posting refused until it is set | Yes (setting) |
| LR-007 | Dec 2 | Core banking recovery from savings deposits on? | Assume it may be on; reconciliation flags any repayment not traced to a CRMS instruction or standing instruction | n/a |
| LR-007 | Dec 3 | Offset cap basis | Full outstanding (principal, interest to date, charges) as core banking reports it | Yes (setting) |
| LR-007 | Dec 4 | CRMS approval of each offset | Yes (R1); stages from the LR-012 matrix | Yes (matrix) |
| LR-007 | Dec 5 | Offset value date | Posting date; no backdating | Yes (setting) |
| LR-007 | Cash reversal | Reversing a confirmed cash allocation | Portal's settlement-adjustment precedent; no CRMS effect | n/a (portal) |
| LR-008 | E1 | Exchange capabilities | Portal; manual two-person verification where an API is missing | n/a (portal) |
| LR-008 | E2 | FAC entitlement on BOA-held e-WR | Portal; no CRMS effect | n/a (portal) |
| LR-008 | E3 | Valuation basis | Portal; the CRMS posts the authorised amount only | n/a (portal) |
| LR-008 | E4 | Grade list and adjustments | Portal | n/a (portal) |
| LR-008 | E5 | Verification freshness | Portal | n/a (portal) |
| LR-008 | Dec 1 | Warehouse receipts as loan security | Not taken; the CRMS records no pledge | Yes (later) |
| LR-009 | R1 | One approval or two | Two: portal for grain facts, CRMS for money facts; CRMS stages from the LR-012 matrix | Yes (matrix) |
| LR-009 | Dec 2 | Core banking second approval of API repayments | Handled as state "awaiting core banking approval"; never shown as posted | n/a |
| LR-009 | Dec 3 | Unknown outcome resolution | Background read-back first; then FC maker records what core banking shows and FC checker confirms | Yes (matrix) |
| LR-010 | Dec 1 | Partial payments (overdue sweep) | Sweep state unchanged; the CRMS reads whatever core banking collects | n/a |
| LR-010 | Dec 2 | Is the sweep on in production | Assume unknown; reconciliation detects sweep-plus-debit overpayment | n/a |
| LR-010 | Dec 3 | Collection accounts | Borrower's own account only; collection-account route built behind a switch, off | Yes (switch) |
| LR-010 | Dec 4 | Excess on the collection route | Held in suspense pending BOA treatment | Yes (setting) |
| LR-010 | Dec 5 / C1 | Payment notices from the portal | No; if enabled, recorded unverified with no balance effect | Yes (switch) |
| LR-010 | C2 | Where to pay | The FAC's own BOA account, sent by the CRMS; no virtual accounts issued | No |
| LR-010 | C3 | Farmer 360 farmer-level loan fields | Blank unless a farmer-level facility exists | No |
| LR-010 | Repayment account | FAC programme account or a separate one | The account linked at booking, unchanged | n/a |
| LR-011 | M1 | Does the CRMS provide the reservation | Yes, for every repayment that goes through the CRMS | No |
| LR-011 | M2 | Excess grain | Cut the tonnes, hold the rest | n/a (portal) |
| LR-011 | M3 | Cross-channel priority | First to reserve wins; rule versioned on each reservation | Yes (setting) |
| LR-011 | Dec 2 | Teller postings bypassing the reservation | Accepted; caught at reconciliation, refund after the fact | n/a |
| LR-011 | Dec 3 | Refunds | Two-person via the LR-012 matrix (all four stages) | Yes (matrix) |
| LR-011 | Dec 4 | RH-SHF debit window | No offset posts during the nightly debit run on or after the due date | Yes (setting) |
| LR-012 | A1 | One matrix or one per system | One matrix in the CRMS; the portal reads it for money steps | No |
| LR-012 | A2 | The matrix itself | Automated collections: none; grain offset (CRMS): FC maker + FC checker; manual cash match: IC maker + IC checker; unknown or no-money exception: FC pair; suspense, refund, reversal, adjustment, settlement correction: all four; any two-stage item above the threshold: all four. Threshold default ₦0 (every two-stage item needs all four) until BOA sets it | Yes (matrix) |
| LR-012 | A3 | Admin acting in an approval role | No | No |
| LR-012 | Roles | Who holds IC/FC maker/checker | Four new roles, unassigned; GM Finance suggested for FC checker | Yes (roles) |
| LR-012 | Delegation | Is delegation needed | Built but no assignments exist until an administrator records one with a second approver | Yes |
| LR-013 | G1 | Does core banking generate GL entries | Yes, from its accounting rules; the CRMS reads `/journalentries` and never posts GL | No |
| LR-013 | G2 | Idempotency keys and status inquiry | Not honoured / not available: CRMS DB constraints plus read-back through the loan's transactions; unresolved unknowns go to manual resolution | No |
| LR-013 | G3 | Feed #78 bookings from core banking | Yes, through the facility booking update, behind a switch | Yes (switch) |
| LR-014 | X1 | One exception register or several | One register in the CRMS for CRMS-side exceptions; portal keeps its own lists | No |
| LR-014 | X2 | Reallocating reversed grain | Only by a separate portal maker-checker decision | n/a (portal) |
| LR-014 | X3 | Partial reversal of portal payments | Not supported by the CRMS | n/a |
| LR-015 | H1 | Cutover date and watermark | No default date; nothing activates until BOA sets it. Watermark = last core banking transaction ID read at snapshot | Yes (setting) |
| LR-015 | H2 | Supplier or financing payments as drawn principal | No; only core banking disbursement | No |
| LR-015 | H3 | Evidence pack by file or API | File upload with per-record and pack hash | Yes |
| LR-016 | D16-1 | Statement convention and wording | Running balance per core banking transaction; header and footer text as settings | Yes (setting) |
| LR-016 | D16-2 | FAC sub-users see My Loans | No | n/a (portal) |
| LR-016 | D16-3 | CRMS sends schedule versions and statement-grade splits | Yes | No |
| LR-017 | P1 | Portal programme view or CRMS dashboard | CRMS dashboard with a programme filter | No |
| LR-017 | P2 | Geography basis | FAC registered state | Yes (setting) |
| LR-017 | P3 | KPI catalogue | Release 1 set: exposure, DPD ageing, PAR30/PAR90, confirmed recovery; buckets Current, 1–30, 31–60, 61–90, 91–180, >180 | Yes (setting) |
| LR-018 | D1 (supply trigger) | Move supply release from `CREDIT_APPROVED` to booked/reconciled | Not moved; `CREDIT_APPROVED` unchanged; a separate booked update is added | n/a (BOA, portal) |
| LR-018 | Schema rule | New event families | New event types at schemaVersion 1 | No |
| LR-019 | C19-1 | CPF borrower: cooperative, members or both | The cooperative, with member-level booking available (agreed plan): setting CpfBorrower defaults to Cooperative and changes only by two people; Member and Both are built and need the setting and a matching product policy. The CPF pilot minutes' members-only reading is BOA's to confirm. Adapter off until confirmed | Yes (setting, switch) |
| LR-019 | C19-2 | Cooperatives separate from FACs | Separate | No |
| LR-019 | N1 | Do ESPs or farmers use the portal | No; NAPEIFP is CRMS only | Yes (switch) |
| LR-020 | T1 | Who owns the golden-master workbook | CRMS team prepares from core banking's calculator; BOA Finance signs it | n/a |
| LR-020 | T2 | First pilot scope | Read-only LR-006 and LR-016 display first, no grain offset | Yes (switches) |
