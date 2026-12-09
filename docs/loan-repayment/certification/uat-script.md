# Loan repayment staging UAT script (CRMS-LR-020 §8 and §18)

This is the script for gate G6. It is run on the staging (TEST) environment with synthetic data, never with a real
customer's loan, against the core banking sandbox. Each step is recorded in **Certification > Evidence register** with
"Record a UAT step by hand": the expected result below, the actual result, the difference (or "None"), the screenshot or
report as the evidence file, the environment, the build commit and the migration version. A second person reviews each line.

Before each session:

- Note the build commit (Admin > Diagnostics, or the deploy log) and the last loan repayment migration
  (`SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1`).
- Turn on, two-person, only the switches the step names, for programme RHSHF unless the step says otherwise. Turn them off
  again at the end of the session.
- Use two staff logins for every maker-checker step, and the IC and FC roles (InternalControlMaker, InternalControlChecker,
  FinancialControlMaker, FinancialControlChecker) on four different people.
- "Automated pre-check" names the test class (and suite) that proves the CRMS side without a database or the sandbox.
  It is not the UAT result: it is what should already be green before the step is tried.

Owner: CRMS unless the step says Both (the portal team runs its half) or Portal.

## End-to-end scenarios (G6 A to J)

| Scenario | Steps on staging | Expected result | UAT steps it covers |
|---|---|---|---|
| E2E-A RH-SHF cash | Book an RH-SHF facility; read its schedule; let the nightly debit collect (or post a teller repayment in the sandbox); run the read-back and reconciliation; open the FAC dashboard on the portal | One facility; the schedule as core banking holds it; the repayment mirrored once; GL journal found; reconciled; the portal shows Reconciled figures | 002, 004, 006, 025, 026, 037 |
| E2E-B GMP grain | Portal: batch, e-WR, valuation, debt-offset allocation; CRMS: FC maker and checker approve the money side; posting; read-back; GL | One GMP-offset posting under its payment type; balance down by the authorised amount; reconciled | 008, 010, 037 |
| E2E-C Partial GMP | A 30 MT batch: 20 MT to the loan, 10 MT to ordinary cash | Only the 20 MT's value posted to the loan; the 10 MT never touches it; quantities add up (accepted = cash + offset + unallocated) | 010 |
| E2E-D Mixed | N10m due; N7m cash and N6m grain arrive | The reservation lets N10m reach the loan; N3m excess is handled per source (cash excess to its approved treatment, grain excess back to the portal); no negative balance | 011, 012, 013, 030 |
| E2E-E Historical | Discover a Wet Season loan; reconstruct; IC maker, IC checker, FC maker, FC checker certify; activate; post a new repayment | One facility, linked not re-booked; no duplicate disbursement or repayment; the new repayment reconciles | 021, 022, 036 |
| E2E-F CPF | CPF borrower to facility to agricultural schedule to cash repayment to reconciliation | Attributed to the CPF legal borrower; reconciled | 023 |
| E2E-G NAPEIFP | ESP borrower to facility to schedule to bank or virtual-account collection to reconciliation | Attributed to the ESP; reconciled | 024 |
| E2E-H Reversal | Reverse a confirmed repayment with IC/FC approval | Core banking undo once; balance restored from core banking; portal told | 019, 020 |
| E2E-I Failure recovery | Make the sandbox time out on a repayment | Held as Unknown; read-back settles it; never sent twice | 014, 015, 031 |
| E2E-J Security | Try to view, approve or post another party's transaction | Every attempt denied and audited | 017, 018, 028, 029, 038 |

## The 38 UAT steps

| ID | Scenario | Expected result | How to run it on staging | Automated pre-check (suite) |
|---|---|---|---|---|
| UAT-001 | Approved offer without booking | No synthetic facility | Approve and accept an RH-SHF offer; do not book it. Look for a facility on the case's Repayments tab and in the booking dashboard | CreditFacilityRecordingTests, BookingLifecycleTests (TS-02) |
| UAT-002 | Confirmed facility booking | One authoritative facility | Book the offer (FacilityBookingMakerChecker on: officer requests, GM Finance approves); read back | BookingLifecycleTests, BookingMakerCheckerTests (TS-02) |
| UAT-003 | Duplicate booking | Prevented | Press Book twice, and approve the same booking request in two browser tabs | BookingRealDbTests (TS-02, real MySQL), RhshfDisbursementUniqueBookingIndexTests |
| UAT-004 | Amortisation golden master | Correct schedule | Book the golden-master cases on the sandbox and compare each schedule with the workbook signed by BOA Finance (decision T1) | AmortisationGoldenMasterTests; AmortisationGoldenMasterLiveIntegrationTests against the sandbox (TS-01) |
| UAT-005 | Grace-period calculation | Correct interest and principal | As UAT-004 for the grace-period product | AmortisationGoldenMasterTests (TS-01) |
| UAT-006 | Confirmed cash repayment | One effective posting | Cash posting on; import a statement line; match (IC maker and checker); post | CashRepaymentSimTests, CollectionRouteTests (TS-05) |
| UAT-007 | Duplicate bank callback | Applied once | Import the same statement file twice; import an overlapping one | CollectionRouteTests, CollectionRouteRealDbTests (TS-05) |
| UAT-008 | Grain debt offset | One effective posting | Portal sends the offset instruction twice; FC pair approves | GrainOffsetTests, GrainOffsetRealDbTests (TS-04) |
| UAT-009 | Duplicate e-WR quantity | Blocked | Portal: allocate the same receipt's tonnes twice (Portal owner) | Portal suite; ReceiptVerificationTests for the CRMS's receipt register (TS-04) |
| UAT-010 | Partial GMP settlement | Quantity exclusivity preserved | E2E-C | GrainOffsetTests, CommodityValuationTests (TS-04) |
| UAT-011 | Mixed cash and grain | No over-allocation | E2E-D | MixedRepaymentTests, ReservationTests (TS-06) |
| UAT-012 | Excess cash | Approved treatment | E2E-D: decide the cash excess (refund or hold) with all four IC/FC stages | MixedRepaymentTests, FinalSettlementTests (TS-06) |
| UAT-013 | Excess grain | Approved reclassification | E2E-D: the grain excess goes back to the portal for reallocation, released by the FC pair | ReservationReleaseTests, GrainRepaymentTests (TS-06, TS-04) |
| UAT-014 | Core banking timeout | Unknown outcome held | E2E-I | CoreBankingPostingContractTests, PostingOrchestratorTests (TS-08) |
| UAT-015 | Duplicate core banking callback | Applied once | Read the same loan back twice after a posting; re-run the read-back job | LoanServicingSyncTests, CoreBankingPostingContractTests (TS-03, TS-08) |
| UAT-016 | Missing GL entry | Reconciliation hold | GL check on; use a payment type whose accounting rule posts no journal | GlReadbackTests (TS-09) |
| UAT-017 | Maker self-approval | Denied | Raise a request and try to decide it with the same login; try with a system administrator | ApprovalEngineTests (TS-07) |
| UAT-018 | Unauthorised posting | Denied | Try to post with an approval for another loan, amount or version; try with posting switches off | ApprovalGateTests, PostingOrchestratorTests (TS-07, TS-08) |
| UAT-019 | Confirmed reversal | Correct compensation | E2E-H | ReversalTests (TS-10) |
| UAT-020 | Duplicate reversal | Prevented | Ask for the same reversal twice; approve it in two tabs | ReversalTests, ReversalRealDbTests (TS-10) |
| UAT-021 | Historical opening balance | Certified and reconciled | E2E-E | HistoricalOnboardingLr015Tests (TS-11) |
| UAT-022 | Duplicate historical activation | Prevented | Press Activate twice; in two tabs | HistoricalOnboardingRealDbTests (TS-11) |
| UAT-023 | CPF legal borrower | Correct attribution | E2E-F (needs the LR-019 CPF adapter) | LR-019 adapter tests (Wave E) |
| UAT-024 | NAPEIFP ESP borrower | Correct attribution | E2E-G (needs the LR-019 NAPEIFP adapter) | LR-019 adapter tests (Wave E) |
| UAT-025 | RH-SHF facility sync | Correct status | Book, then check the portal's facility read and the FACILITY_* event | Lr006ContractTests, FacilityPortalEventTests (TS-12) |
| UAT-026 | FAC statement | Reconciled figures | Produce the FAC statement (PDF and Excel) for the E2E-A facility; opening plus movements equals closing; closing principal equals core banking | StatementFeedTests (TS-12) |
| UAT-027 | Portfolio PAR and arrears | Correct classification | Take a snapshot; compare DPD buckets and PAR30/PAR90 with core banking's arrears for the same loans | PortfolioArrearsTests, PortfolioExposureTests (TS-12) |
| UAT-028 | Cross-borrower access | Denied | Portal: one FAC asks for another FAC's facility; staff: open a loan outside your grant | PortalInboundSecurityTests, PortfolioAuthorisationTests (TS-07) |
| UAT-029 | Cross-programme access | Denied | Raise an approval naming another programme; read a portfolio outside your programme grant | ApprovalEngineTests, PortfolioAuthorisationTests (TS-07) |
| UAT-030 | Concurrent repayment attempts | No over-settlement | Send cash and grain for the same instalment at the same moment (two tabs, or the portal's race fixture) | ReservationRealDbTests (TS-06, real MySQL) |
| UAT-031 | Worker restart | Safe recovery | Restart the API container while a posting is Sending | PostingOrchestratorTests (restart read-back), PostingOrchestratorRealDbTests (TS-08) |
| UAT-032 | Event replay | No duplicate financial effect | Portal replays a signed LR-006 event (its event simulator); resend a CRMS event | Lr006OperationsTests, WebhookSecurityTests (TS-12, TS-07) |
| UAT-033 | Feature switch disabled | No financial activation | With cash posting off, try every way to post a cash repayment | ActivationGateTests.UAT_033_* (TS-13) |
| UAT-034 | Scoped pilot activation | Only the approved scope is active | Pilot phase limited to one facility, one branch, a limit; try a facility outside, a branch outside, an amount over the limit, one posting too many in a day | ActivationGateTests.UAT_034_* (TS-13) |
| UAT-035 | Deactivation | New posting blocked safely | Turn cash posting off with a posting queued; check it waits and is not sent; anything in flight is read back | ActivationGateTests.UAT_035_* (TS-13) |
| UAT-036 | Historical replay | Reproducible balances | Reconstruct a certified opening balance again; the hash is the same | HistoricalOnboardingLr015Tests (TS-11) |
| UAT-037 | Core banking and GL reconciliation | No unexplained differences | Run the nightly reconciliation with the GL check on for every UAT facility | ServicingReconciliationRunTests, GlReadbackTests (TS-09) |
| UAT-038 | Full audit reconstruction | Complete traceability | For one E2E-D repayment, follow source to approval to posting to core banking transaction to GL journal to mirror to portal event, from the CRMS's own records | PostingOrchestratorTests, MixedHistoryTests (TS-08, TS-06) |

## Shadow and pilot rehearsal

Before G8, rehearse phases 1 and 2 on staging: put cash posting in Shadow for RHSHF, post teller repayments in the sandbox
for UAT facilities, run Certification > Shadow comparison, and check every record is Matched or explained. Then a Pilot
limited to two facilities (UAT-034). Record both in the evidence register under PHASES.
