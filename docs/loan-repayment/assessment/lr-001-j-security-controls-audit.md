# CRMS-LR-001-J / D11 / AC-11: security, financial controls and audit review

CRMSQA#5. Written on 2026-12-07 from the code on `loan-repayment` at b128ff04, with the test run of the same day
(`dotnet test CRMS.slnx --filter "FullyQualifiedName!~LiveIntegration&FullyQualifiedName!~RealDb"`: every test named
below passed). Section 1 is the control matrix (D11), section 2 the review of the issue's list, section 3 the review of
the 18 financial invariants (AC-11), section 4 the findings.

The one rule checked everywhere: **every money decision needs two different people, compared by user id, and a
SystemAdmin role gives no way round that.**

## 1. Security and financial control matrix (D11)

| Control | Who asks (maker) | Who decides (checker) | Same person refused | SystemAdmin | Code | Evidence (passing test) |
|---|---|---|---|---|---|---|
| Financial switch on/off | SystemAdmin or RiskManager | SystemAdmin or RiskManager, a different user | Yes | May act as maker or checker by role; cannot approve their own request | `FinancialSwitch`, `FinancialControlRoles` | `FinancialSwitchTests.Requester_cannot_approve_their_own_request_even_as_admin` |
| Servicing policy values (thresholds, limits, freshness) | SystemAdmin or RiskManager | as above | Yes | as above | `ServicingPolicyVersion` | `ServicingPolicyVersionTests.Maker_cannot_approve_and_checker_needs_the_role` |
| Product version, retirement, programme mapping | SystemAdmin or RiskManager | as above | Yes | as above; cannot approve own | `LoanProductVersion`, `ProgrammeProductMapping` | `ProductVersionTests.CP_03_SEC_05_The_maker_cannot_approve_their_own_version_even_as_system_administrator` |
| Money action (refund, reversal, adjustment, suspense allocation, settlement correction, manual match, grain offset, excess value, unknown posting, exception with no money) | Any staff requester | IC maker → IC checker → FC maker → FC checker, as the matrix version says | Yes, at every stage and across stages | No approval role from being an administrator | `ApprovalRequest`, `ApprovalMatrixVersion`, `ApprovalRoles` | `ApprovalEngineTests.SOD_001_*`, `SOD_002_*`, `MC_002_*`, `MC_006_*`, `MC_020_and_SOD_007_and_A3_super_admin_bypass_is_denied` |
| Acting assignment (delegation) | SystemAdmin or RiskManager | SystemAdmin or RiskManager, a different user | Yes; the stand-in is still bound by the separate-people rule | As for switches; an administrator gets no approval role by being one | `ApprovalDelegation` | `ApprovalEngineTests.SOD_006_and_DELEG_*`, `DELEG_a_stand_in_is_still_bound_by_the_separate_people_rule` |
| Approval matrix change | SystemAdmin or RiskManager (Admin > Approval Matrix, Propose a new version) | SystemAdmin or RiskManager, a different user | Yes | As for switches | `ApprovalMatrixVersion` (v1 seeded by `ApprovalMatrixSeeder`) | `ApprovalMatrixTests.MATRIX_and_DOD_02_a_new_version_needs_a_second_person_and_takes_effect_on_its_date` |
| Loan booking | Disbursement Officer (Deployment Officer for NAMP) | GM Finance (FC checker stage of `FacilityBooking`) | Yes | No bypass; the booker must hold the booking role, checked on the server | `FacilityBookingRequest`, `FacilityBookingGate` | `BookingMakerCheckerTests.BK_05_The_maker_cannot_approve_their_own_booking`, `FR_006_No_administrator_bypass_and_the_checker_is_GM_Finance_by_default`, `BK_30_*` |
| Drawdown | as booking | GM Finance | Yes | No | `FacilityDrawdown` | `DrawdownTests.FR_008_The_maker_cannot_approve_their_own_drawdown` |
| Link to an existing core banking loan | Booking roles | Approval engine (`HistoricalFacilityLink`) | Yes | No | `RequestHistoricalFacilityLinkHandler` | `HistoricalOnboardingTests.*` |
| Schedule change (reschedule, rate, tenor, due date) | CreditOfficer, RiskManager, GMFinance, FinalApprover | RiskManager, GMFinance, FinalApprover, a different user | Yes | No | `ScheduleAmendmentRoles` | `ScheduleVersionTests.GOV_The_person_who_asks_cannot_approve_and_an_administrator_has_no_bypass` |
| Posting account mapping | FinancialControlMaker or GMFinance | FinancialControlChecker or GMFinance, a different user | Yes | No | `PostingAccountMapping` | `PostingOrchestratorTests.CBS_023_a_maker_cannot_approve_their_own_mapping_or_their_own_money_request` |
| Raise or send a posting | FinancialControlMaker/Checker, GMFinance, DisbursementOfficer | rests on a completed money approval | — | Cannot raise one | `PostingPermissions.Submit` | `PostingControlsTests.PERM_POST_only_finance_roles_raise_a_posting_and_an_administrator_cannot` |
| Retry or resolve an unknown posting | FinancialControlChecker or GMFinance | its own two-person approval (`UnknownPostingResolution`) | Yes | No | `PostingPermissions.Resolve` | `PostingControlsTests.PERM_POST_retrying_or_resolving_needs_a_financial_control_checker_or_gm_finance` |
| Close a reconciliation difference | RiskManager or GMFinance | a second person | Yes | No | `ServicingExceptionRoles` | `ServicingReconciliationFixesTests.A_resolution_needs_a_second_person_and_then_the_next_read_is_clean` |
| Rebuild a balance from stored events | RiskManager or GMFinance | a second person | Yes | No | `ProjectionRebuildRequest` | `ProjectionRebuildTests.SL_API_and_INT_020_A_rebuild_that_changes_the_balance_needs_a_second_person_and_adds_a_version` |
| Release a booking that does not match its case | RiskManager or GMFinance | a second person | Yes | No | `FacilityBookingCheck` exceptions | `Lr006ContractTests.INT_006_*` |

## 2. Review against the issue's list

| Area | What the code does | Classification |
|---|---|---|
| Role-based access | Staff roles in `Domain/Constants/Roles.cs` (incl. the IC/FC roles InternalControlMaker, InternalControlChecker, FinancialControlMaker, FinancialControlChecker, and GMFinance, DisbursementOfficer, DeploymentOfficer, Auditor); every handler checks roles on the server, never only in the page | Existing and verified |
| Sensitive financial permissions | Posting has separate view, submit and resolve sets (`PostingPermissions`); the audit view uses the same set as view | Existing but incomplete (no separate audit permission) |
| Maker-checker | Section 1 | Existing and verified |
| Booking authorisation | Section 1; behind `FacilityBookingMakerChecker` | Existing and verified (off until switched on) |
| Repayment posting approval | Only an approved, unexecuted approval can be posted, once (`ApprovalGate.VerifyAsync`, `ClaimExecutionAsync`) | Existing and verified; the intake that raises cash and grain approvals is Wave C |
| Refund and excess-value approval | Matrix actions `Refund`, `ExcessValueResolution`; a refund only up to what core banking shows overpaid | Existing and verified (`ApprovalGateTests.MC_023_*`, `PostingTransactionTypeTests.FT_009_*`) |
| Reversal approval | Matrix action `Reversal` needs all four stages; the CRMS guards core banking's undo (belongs to the loan, not already reversed) | Existing and verified (`ApprovalMatrixTests.COVER_every_action_has_a_route_and_DOD_09_reversals_and_adjustments_need_all_four`, `PostingTransactionTypeTests.FT_007_*`); the LR-014 reversal case is Wave D |
| Audit immutability | Append-only trails: `ApprovalRequestEvents`, `ApprovalDecisions`, `FinancialSwitchChanges`, `ProductConfigurationChanges`, `ScheduleAmendmentSteps`, `FacilityBookingRequestEvents`, `FinancialPostingAudits`, `ServicingExceptionResolutionSteps`; the mirror never edits a row (a reversal is a new row); approval evidence is fingerprinted (SHA-256) and a changed file voids the approval | Existing and verified in code (no update method exists); **not enforced by the database** (no triggers or revoked UPDATE grants) |
| Data access boundaries | Portal reads answer only the asking FAC; another track is never served; approvals and postings refuse another programme | Existing and verified (`Lr006ContractTests.INT_019_*`, `ApprovalEngineTests.MC_021_*`) |
| Encryption and identity handling | The repayment account is masked in every portal payload; servicing updates carry no names, BVN or NIN; document links are signed and time-limited | Existing and verified for the servicing path; encryption at rest is a MySQL/host setting not visible in this repository (not assessed) |
| API authentication | Staff: JWT Bearer (`CRMS.API`), cookie plus Blazor circuit (intranet); portal: `X-Api-Key` compared in constant time, plus request signatures while `PortalInboundRequestSigning` is on | Existing and verified (`PortalInboundSecurityTests.*`) |
| Service-to-service authorisation | Updates to the portal signed V1 and V2, with key ids and two active keys while `WebhookSigningKeyRotation` is on; core banking with the configured service account | Existing and verified |
| Replay and duplicate-request protection | Portal calls: timestamp window and single-use nonce; updates: `eventId` and per-family versions; money: unique keys on approvals, postings, booking requests and drawdowns | Existing and verified in memory; the real-MySQL races are TEST checks H, K and L |
| Transactional consistency | No distributed transaction is assumed. The CRMS stores its reference before calling core banking, confirms only by reading back, and never resends an unknown outcome; one save per aggregate change | Existing and verified (`PostingOrchestratorTests.CBS_021_*`, `BookingPendingReconciliationSimTests.*`) |
| Operational monitoring | Admin > Servicing Reconciliation shows runs, open differences and the outbox (waiting, oldest, given up, last sent); Booking Reconciliation dashboard; posting queue with held and unknown items; logs to the host | Existing but incomplete: no alerting and no p95 measurement (LR-006 L6-PERF) |

## 3. The 18 financial invariants (AC-11)

| # | Invariant | How the code holds it | Evidence | Verdict |
|---|---|---|---|---|
| 1 | Approved EOP is not the booked amount | `CreditFacility` keeps `ApprovedEopAmount`, `ApprovedAmount`, `BookedPrincipal`, `DrawnPrincipal` apart; booking sends the ratified amount | `DrawdownTests.BK_01_AC_03_*`, `BookingLifecycleTests.INV_01_CP_12_BR_003_*` | Holds |
| 2 | An offer is not a booked receivable | A case with no booked loan has no facility for the portal; `BOOKING_*` statuses keep the steps apart | `Lr006ContractTests.INT_002_*`, `L6_BOOK_*` | Holds |
| 3 | One legal borrower per facility | One borrower field set; blank refused | `BookingLifecycleTests.FR_003_AC_02_A_facility_refuses_a_blank_borrower_and_a_limit_above_its_authority` | Holds |
| 4 | Linked to programme and authority | Programme (corporate read as `CORPORATE`) and offer id/version on every track | `BookingLifecycleTests.FR_003_Corporate_and_NAMP_facilities_carry_their_offers_id_and_version` | Holds |
| 5 | Grain collection does not repay BOA by itself | No CRMS path turns a GMP record into a repayment; only an approved posting moves the loan | `DrawdownTests.BK_14_BI_09_BI_10_AC_11_*`; grain intake is Wave C | Holds today; Wave C must keep it |
| 6 | Only verified e-WR grain is valued | Not built (LR-008) | — | Wave C |
| 7 | GMP price controlled and versioned | Not built (LR-008) | — | Wave C |
| 8 | Approval before posting | `ApprovalGate.VerifyAsync` before every send; the approval is claimed by one posting | `ApprovalGateTests.MC_008_*`, `MC_009_and_STG_6_*`, `PostingOrchestratorTests.CBS_001_*` | Holds |
| 9 | One e-WR value cannot pay out and repay | Not built (LR-007) | — | Wave C |
| 10 | One repayment event posts once | Unique source and approval keys; externalId stored first; read-back before any retry | `PostingOrchestratorTests.CBS_006_*`, `CBS_008_*`; real-MySQL TEST check L | Holds in memory; TEST check L for races |
| 11 | Partial repayment supported | Core banking applies partial payments; the mirror and portal show received, applied, unapplied | `LoanServicingSyncTests.The_projection_takes_core_bankings_figures_and_versions_only_on_change` | Holds |
| 12 | Excess value never makes a negative debt | A repayment above what the loan owes is refused before sending; overpaid is shown, refunded only by approval | `PostingOrchestratorTests.CBS_R006_*`, `PostingTransactionTypeTests.FT_009_*` | Holds |
| 13 | Approved allocation waterfall | Core banking's product strategy applies it; each approved product version records that strategy and a change in core banking needs a new version | `ProductVersionTests.CP_06_*` (for the rate); no test changes the order itself | Partly: BOA has not set a CRMS allocation policy (LR-005 SL-ALLOC) |
| 14 | Records never silently rewritten | Append-only trails and mirror (section 2) | `LoanServicingSyncTests.A_reversal_appends_a_compensating_row_and_never_edits_the_original` | Holds in code; not enforced by the database |
| 15 | Corrections by compensating entries with evidence | Reversal posting through undo with an approval and evidence; adjustment and goodwill credit postings | `PostingTransactionTypeTests.FT_007_*`, `FT_008_*` | Holds for the posting; the LR-014 case workflow is Wave D |
| 16 | CRMS and core banking/GL reconcile | Nightly read-back compares loan figures; `GlReconciliationEnabled` adds the GL journal of every mirrored transaction | `LoanServicingSyncTests.A_difference_from_core_banking_*`, `GlReadbackTests.REC4_*`, `CBS_013_*`, `CBS_014_*` | Holds (switch off) |
| 17 | RH-SHF keeps no competing balance | The portal is sent core banking's figures; reads are read-only | `PortalInboundSecurityTests.FAC_028_and_BI_13_A_write_to_a_servicing_endpoint_is_refused` | CRMS half holds; portal half not evidenced |
| 18 | Same rules for every programme | Section 3 of `lr-001-i-multi-programme-engine.md` | `ApprovalEngineTests.MC_021_*`, `PostingControlsTests.PROG_POST_*` | Holds for the three tracks; CPF and NAPEIFP are Wave E |

## 4. Findings

1. **SystemAdmin is a configured maker and checker for switches, servicing policy, product versions, the approval
   matrix and acting assignments.** It cannot approve its
   own request, so separation of duties holds, but an administrator can be the second person on a control change.
   For money approvals, bookings, schedules, postings and mappings it holds no authority at all. BOA should decide
   whether to remove SystemAdmin from `FinancialControlRoles.Checkers` (a one-line change, behind no switch because
   it narrows access).
2. **Audit trails are append-only in code, not in the database.** A person with database write access could edit
   them. Recommendation: revoke UPDATE and DELETE on the trail tables for the application's MySQL user, or add
   triggers, as an infrastructure change agreed with BOA's DBA.
3. **No separate audit permission for postings.** The audit read uses the view role set. If Internal Audit needs
   read-only access without seeing the queue, add an `Auditor`-only set.
4. **Encryption at rest and key management** are host and database settings outside this repository and were not
   assessed.
5. **No alerting.** The outbox, reconciliation and posting queues are visible on staff pages but nothing pages a
   person when they back up.
6. **Concurrency guards are proven in memory only.** TEST checks H to L must be run after the Wave B deploy.
