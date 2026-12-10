# Loan repayment release certification (CRMS-LR-020, CRMSQA#24)

Compiling, passing unit tests or deploying to staging is never financial acceptance. This folder, with the certification
pages in the CRMS and the runbooks in `../runbooks/`, is how the release is certified and then switched on under control.

| Deliverable | Where it is |
|---|---|
| A. Traceability matrix | `../traceability.md` (every requirement, owner, wave, component, test, commit, status) |
| B. Golden-master workbook | The golden-master cases in `tests/.../Schedules/GoldenMasterCatalogue.cs` and the sandbox check `AmortisationGoldenMasterLiveIntegrationTests`; the workbook itself is BOA Finance's to sign (decision T1) |
| C. Real-MySQL concurrency evidence | The RealDb suites listed per suite in `test-suites.json`, run with `scripts/run-release-suites.ps1 -IncludeRealDb` on a machine with Docker, imported into the evidence register |
| D. Core banking / GL contract evidence | Suites TS-08 and TS-09 (the simulator ignores Idempotency-Key and refuses a repeated externalId, as the sandbox does), then UAT-014 to UAT-016 and UAT-037 on staging |
| E. Security and maker-checker evidence | Suite TS-07, then UAT-017, UAT-018, UAT-028, UAT-029 |
| F. Staging UAT report | `uat-script.md`, its results recorded in Certification > Evidence register |
| G. Production readiness assessment | `readiness.md` (gate G7) |
| H. Activation plan | `../runbooks/activation.md` |
| I. Final financial certification | Gate G8 for each programme: BOA's six sign-offs recorded, the residual risks (criterion G8-RISK) and the sign-off by all four IC/FC stages |

## The 13 test suites

`test-suites.json` maps each suite TS-01 to TS-13 to the test classes that prove it (`ReleaseSuiteManifestTests` fails if a
class it names disappears, or if a real-database test belongs to no suite). Run them with:

```powershell
pwsh scripts/run-release-suites.ps1                       # all 13, no Docker, no sandbox
pwsh scripts/run-release-suites.ps1 -Suite FinancialReversal -Environment UAT
pwsh scripts/run-release-suites.ps1 -IncludeRealDb         # adds the real-MySQL classes (Docker)
```

Each suite runs on its own and gives `summary.md` (one line per suite: passed, failed, skipped, the bundle's SHA-256) and a
`<Suite>.evidence.zip` holding `run.json` (suite, environment, commit, migration, the exact command), the TRX results and the
traceability register the run was made against.

## The evidence register

Certification > Evidence register. Import each suite's bundle: the CRMS stores the file, fingerprints it with SHA-256 from
the bytes received, and adds one line per requirement each test proves. Which requirement a test proves comes from the
register's Test column (in the bundle) and from the test's own name where it is named after IDs (`UAT_033_...` is UAT-033).
The same bundle imported twice is one run. UAT steps are recorded by hand, with their own evidence file.

Every line carries: issue, requirement, test, environment, build commit, migration version, expected result, actual result,
difference, pass or fail, evidence reference and fingerprint, reviewer and approval date. A second person reviews each run
(and with it its lines) or each hand-recorded line; the person who recorded it cannot. "Check fingerprint" reads the stored
file back and fingerprints it again, so a changed file is found. A run is reproducible from its `run.json`: check out the
commit and run the command it names.

## The gates

Certification > Release gates. Gates G1 to G8 are opened per programme (or ALL for every programme) in each environment, with
the criteria of CRMSQA#24 sections 3 to 10 (`ReleaseGateCatalogue`). Each criterion is Met only with an evidence reference,
or Not applicable with the reason.

Putting a gate forward seals its content (criteria, evidence, G8's signatories) as a fingerprint and raises a sign-off
request in the LR-012 approval engine, with the gate as its subject and the fingerprint as its reference. By default G1 to G7
are signed by the IC checker and the FC checker, and G8 by IC maker, IC checker, FC maker and FC checker; the matrix can
change that like any other action. The engine refuses the person who put it forward, a system administrator, and one person
on two stages. The sign-off is recorded only once the approval gate verifies the approval afresh, claims it for this gate,
and the gate still has the fingerprint the signers saw. Any change after putting forward sends the gate back to Open. A signed
gate changes only after its sign-off is revoked (with a reason; one person may revoke, as it is the stricter direction).

G8 is BOA's production activation for the programme and comes last: G1 to G7 signed first, and the six BOA stakeholders'
sign-offs recorded (Technical Lead, Credit Risk, Internal Control, Financial Control, Programme Owner, Release Authority).

## Production guard and activation phases

On every host unless explicitly turned off, and always on a production host: ASP.NET Production whose `Servicing:EnvironmentName`
is not a test name. `Servicing:ReleaseControls:Production = false` turns it off only on a host that is not production; TEST, which
also runs as ASPNETCORE_ENVIRONMENT=Production, names itself TEST and turns it off. Each app logs at startup whether it is active:

- A production financial switch (posting, grain settlement, reversals, historical onboarding, drawdowns, the
  collection-account route, the CPF and NAPEIFP adapters) cannot be asked for, or approved, on beyond shadow until G8 is
  signed for every programme it names (or for ALL, for a switch that covers the whole environment). The approval checks
  again, so a G8 revoked in between stops it.
- A posting switch moves forward one phase at a time: 0 Disabled, 1 Shadow, 2 Pilot, 3 Controlled expansion, 4 General,
  5 Post-activation monitoring. Nothing moves a phase on its own.

Everywhere: shadow reads off and the posting orchestrator records what it would have posted (Certification > Shadow
comparison checks each against core banking hourly); a pilot is limited by programme, product, branch and facility list,
with the largest single posting and postings a day, enforced by the orchestrator where money moves.

## Severity

P0 (release blocker): duplicate posting, wrong loan balance, unreconciled posting, maker-checker bypass, cross-borrower
exposure, commodity double settlement, wrong opening balance, uncontrolled reversal, unresolved core banking outcome. No P0
may be open in the activation scope: G8 criterion G8-P0. P1: presentation without financial impact, late reporting,
usability. See `../runbooks/incident.md`.

## Financial invariants and where they are tested

| Invariant | Tested by |
|---|---|
| Drawn principal less net principal repaid plus authorised adjustments equals outstanding principal | Lr005SubledgerTests, ProjectionRebuildTests (TS-03); core banking holds the figure, the CRMS mirrors it |
| Confirmed receipt equals applied plus unapplied | Lr005SubledgerTests, CashRepaymentSimTests (TS-03, TS-05) |
| Accepted quantity equals cash plus offset plus unallocated | Portal's own invariant; the CRMS side in GrainOffsetTests, CommodityValuationTests (TS-04) |
| Mixed allocation never above the eligible obligation | ReservationTests, ReservationRealDbTests (TS-06) |
| Cumulative reversal never above the reversible amount | ReversalTests, PartialReversalReaderTests, ReversalRealDbTests (TS-10) |
| GL debits equal credits | GlReadbackTests (TS-09): an unbalanced journal is an exception |
| Sum of scheduled principal equals the authorised principal | ScheduleInvariantTests, AmortisationGoldenMasterTests (TS-01) |

The real-database halves need a Docker machine or TEST; see `../test-environment-checks.md`.
