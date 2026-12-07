# CRMS-LR-001 D12 and D14: risk and dependency register, test and release strategy

CRMSQA#5. Written on 2026-12-07 for the state of `loan-repayment` at b128ff04 (Waves A and B built, not yet deployed).
BOA policy decisions and the defaults used while they are open are listed in traceability.md, "Defaults used for open
BOA decisions"; this register lists them only where they are a delivery risk.

## D12. Risk and dependency register

| # | Risk or dependency | Kind | Likelihood / impact | Mitigation in place | Owner | Next step |
|---|---|---|---|---|---|---|
| R1 | Two officers or two workers act on one loan at once and a guard that passes in memory fails on MySQL | Technical | Medium / High | Unique indexes and version tokens on every money table; both hosts run the workers, so nothing relies on in-process locks; RealDb tests written | CRMS | TEST checks A to L after the Wave B deploy |
| R2 | Core banking answers a booking or posting with a timeout, a 500 or its generic integrity error, and the CRMS cannot tell whether it landed | Technical / financial | High / High | Reference stored first; outcome only from read-back by externalId; Unknown never resent; two people settle "never posted" | CRMS | Sandbox read-back check (TEST check O) |
| R3 | Core banking's `Idempotency-Key` is ignored and its undo has no double-reverse or belongs-to-loan guard | Technical | Certain / High | CRMS-side unique keys; reversal checked against the loan and the mirror before undo | CRMS | none |
| R4 | No GL accounting rule on a TEST or production product, so postings never reach Reconciled | Configuration | Medium / Medium | GL status Pending then Missing, exception, posting held; no resend | BOA Finance | Confirm accounting rules per product before switching posting on |
| R5 | Posting account mappings, approval threshold and limits, product versions not entered | Configuration | Certain until done / High | Postings are refused without a mapping; versions gate bookings only while switched on | BOA | Enter on TEST (checks N, O) |
| R6 | A switch turned on in production before its TEST check | Operational | Low / High | Every switch two-person; deactivation procedure on each | BOA / CRMS | Switch-on order in lr-006-contract.md and test-environment-checks.md |
| R7 | The portal misreads a new update family (BOOKING, POSTING, SCHEDULE_ACTIVATED) | Integration | Medium / Medium | Schema version 1, unknown versions held by the portal; families off until both teams agree | Portal | Portal team confirms its handling before `FacilityBookingEvents` and `ScheduleVersionsEnabled` |
| R8 | The portal keeps or derives its own balance | Integration / financial | Low / High | Every figure is core banking's; reads are read-only | Portal | Portal half of INV-17 evidence |
| R9 | The facility record and back-fill run without a switch | Governance | — / Low | Invisible bookkeeping; adds rows only for already-disbursed loans; fills only empty values | User | Confirm the accepted deviation (LR-003 FR-019, AC-17) |
| R10 | RH-SHF product in core banking is single-payment while BOA's workbook is grace plus three instalments | Business | Certain / Medium | Schedules always come from core banking; golden-master tests on the simulator | BOA | Decide the RH-SHF schedule (#5 decision 1); sandbox golden master |
| R11 | Progressive drawdowns need a multi-disbursement core banking product | Configuration | Medium / Medium | `FacilityPartialDrawdowns` off; RH-SHF only; a non-multi-disburse product is refused | BOA | BD-04 decision and product set-up |
| R12 | Grain, cash and mixed intake not built, so the posting engine has little to post | Delivery | Certain / Medium | Engine and approvals ready; manual matching and corrections can use them | CRMS | Wave C |
| R13 | Audit trails are append-only in code only | Security | Low / High | Domain has no update path | BOA DBA | Revoke UPDATE/DELETE on trail tables (lr-001-j finding 2) |
| R14 | SystemAdmin can be the second person on control changes | Security | Low / Medium | Cannot approve own request | BOA | Decide (lr-001-j finding 1) |
| R15 | A local run hits the live core banking sandbox (`appsettings.Development.json` does not mock it) | Operational | Medium / Medium | Tests use the simulator only; LiveIntegration and RealDb excluded by filter | CRMS | Keep the filter on every run |
| R16 | Docker cannot run on the development laptop | Delivery | Certain / Low | RealDb tests skip; TEST checks stand in | CRMS | none |
| D1 | CPF member list and booking trigger (portal #106) | Dependency | — | — | Portal / BOA | LR-019 |
| D2 | NAPEIFP lease-collection route | Dependency | — | — | BOA | LR-019 |
| D3 | Staging UAT and BOA sign-off of each wave | Dependency | — | — | BOA | LR-020 |

## D14. Test and release strategy

### Test layers

| Layer | Where | What it proves | Runs |
|---|---|---|---|
| Domain unit tests | `tests/CRMS.Domain.Tests` | Aggregate rules: state machines, maker-checker by user id, amounts | Every build |
| Application tests | `tests/CRMS.Application.Tests` | Handlers with fakes: booking gate on every track, offer and product checks | Every build |
| Infrastructure tests | `tests/CRMS.Infrastructure.Tests` | EF Core in-memory with the real configurations, repositories, the core banking **simulator** (`CoreBankingSimulator`, `SimulatedFineractHandler`) for booking, read-back, reschedule, postings, journals, faults (lost answers, duplicate and unbalanced journals) | Every build |
| API tests | `tests/CRMS.API.Tests` | The OpenAPI document (summary, response types, body docs), portal inbound security | Every build |
| RealDb tests | `tests/CRMS.Infrastructure.Tests/RealDb` | Unique indexes and races on real MySQL | Only with `CRMS_REALDB_TESTS=1` and Docker; on TEST, the by-hand checks in `test-environment-checks.md` |
| LiveIntegration tests | names containing `LiveIntegration` | Calls to the core banking sandbox (golden masters, workbook) | Never in the default filter; by hand, with care, since they hit the live sandbox |
| TEST environment checks | `docs/loan-repayment/test-environment-checks.md` A to S | Migrations, races, two-person flows, sandbox postings and read-back, reschedule, drawdown, portal updates | After each deploy of the loan repayment work |
| Staging UAT | LR-020 (Wave E) | BOA's business scenarios | Before production |

The default command, used for every register status:

```bash
dotnet test CRMS.slnx --filter "FullyQualifiedName!~LiveIntegration&FullyQualifiedName!~RealDb"
```

Only the 2 known `ComprehensiveDataSeederTests` may fail.

### Financial reconciliation testing

1. Unit and simulator: every posting type's GL journal is matched (`GlReadbackTests`), mismatches raise exceptions.
2. TEST: postings against the sandbox are read back and their journals checked (check O); the nightly run's GL
   check is switched on and its exceptions reviewed.
3. Staging: BOA Finance compares a day's CRMS postings with core banking's GL report.

### Release gates

1. **Build and default tests pass** on the merged branch (traceability.md summary).
2. **Migration safety**: `scripts/check-destructive-migrations.sh` passes; every migration additive; generated
   migrations reviewed by eye for `DropColumn`.
3. **TEST deploy**: "Applying migration" lines seen for every Wave A and B migration (check A).
4. **TEST checks** for the wave pass and are recorded in the QA issue they belong to.
5. **Switches stay off in production** until BOA's sign-off for that switch; each is turned on by two people, one
   programme at a time where it can be scoped, in the order the checks give.
6. **Production publish** is manual and separate from the TEST pipeline.
7. **Roll back** by switching off (two people), never by reverting a migration; data written while on is kept.
