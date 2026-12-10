# Runbook: activating the loan repayment module

Use this to take a programme from "everything off" to live posting in production. Nothing here happens on its own: every
step is a request by one person and an approval by another, and the CRMS never moves a switch forward by itself.

## Before you start

1. Check the release guard is active on the production host. Each app writes a line at startup beginning "Release guard ACTIVE:
   this is a production host" (CloudWatch, or the app's log); **Admin > Financial Controls** says "The release guard is active
   on this host", and the API's `GET /api/health/connectivity` answers `releaseGuard` with the same sentence. The guard is on
   unless configuration turns it off, and nothing in configuration can turn it off on a production host (ASP.NET Production
   with no `Servicing:EnvironmentName` of TEST, UAT, QA, SIT, STAGING, DEV, DEVELOPMENT or LOCAL). If the line does not say "this
   is a production host", stop: the production settings name the host as a test environment. Ask the technical lead to correct
   `Servicing:EnvironmentName` and restart both apps.
2. Check every posting switch reads **Off** for production (phase 0, Disabled).
3. Check the migrations went in (see [rollback.md](rollback.md), "Check the migrations").

## The phases

| Phase | What it means | What must be true first |
|---|---|---|
| 0 Disabled | Off. Nothing is posted. | Nothing. |
| 1 Shadow | The CRMS works out what it would post and records it, but posts nothing. The shadow comparison checks each record against core banking. | Gates G1 to G7 signed is recommended; G8 is not needed because nothing is posted. |
| 2 Pilot | Posting is on, but only for the programmes, products, branches or named facilities BOA approved, and within the limits (largest single posting, postings a day). | **G8 signed for the programme.** At least one week of shadow with no unexplained differences. |
| 3 Controlled expansion | A wider scope, still with limits if BOA wants them. | The pilot's reconciliation checkpoints passed and BOA approved the expansion in writing. |
| 4 General | On for the approved programme and product scope. | All gates pass for the scope. |
| 5 Post-activation monitoring | As General, during BOA's stabilisation period. | BOA names the period. |

In production a switch can only move forward **one phase at a time**. Going back, or straight to Off, is always allowed.

## Step by step

1. **Open the gates.** Certification > Release gates. Choose the programme and press "Open the gates for this programme".
2. **Assess G1 to G7.** For each criterion, link the evidence: an evidence-register line (`EV-...`), a test run (`RUN-...`) or
   a document in `docs/loan-repayment/`. A criterion with no evidence cannot be marked Met. If one does not apply, mark it
   Not applicable and say why.
3. **Put each gate forward.** The CRMS seals what the gate holds and raises a sign-off request in Approvals. By default an IC
   checker and an FC checker sign G1 to G7; neither can be the person who put it forward. When both have signed, open the
   gate again and press "Record the sign-off". If anything on the gate changed after it was put forward, the sign-off is
   refused and the gate must be put forward again.
4. **G8.** Record each of the six BOA sign-offs (Technical Lead, Credit Risk, Internal Control, Financial Control, Programme
   Owner, Release Authority) with the memo or minute it is in. Put G8 forward; all four IC and FC stages sign it. Record the
   sign-off.
5. **Shadow.** In Admin > Financial Controls, request the posting switches for the programme in phase 1 Shadow, with the
   programme named. A second person approves. Watch Certification > Shadow comparison every day:
   - Matched: core banking holds what the CRMS would have posted. Good.
   - Differs or Not in core banking: open an incident ([incident.md](incident.md)) and explain each one before going on.
6. **Pilot.** Request phase 2 Pilot for the same switches, limited to the pilot facilities (their references), with the
   largest single posting and postings a day BOA set. A second person approves. The CRMS refuses any posting outside the
   pilot list or above the limits, and a posting raised before the scope was narrowed waits instead of being sent.
7. **Reconciliation checkpoints during the pilot.** Every morning: the nightly reconciliation has no open difference for a
   pilot facility; the posting queue has nothing Unknown older than one hour; the GL check is clean. Record each day's check
   in the evidence register as a UAT line.
8. **Expand.** Only after BOA approves in writing, request phase 3 with the wider scope. Then phase 4, then phase 5.

## If something goes wrong

Turn the switch off (see [switch-change.md](switch-change.md)). Anything already sent to core banking is read back and
reconciled, never sent again. If G8 needs to be withdrawn, a risk manager or IC or FC checker revokes it on the gate page;
from that moment no new activation can be approved for the programme, and switches already on must be turned off by request.
