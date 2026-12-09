# Runbook: changing a financial switch

Every financial switch starts **Off**. A change is always two people: one asks, a different one approves. Both must be a
system administrator or a risk manager. Nobody can approve their own request.

## Turning a switch on, or changing its scope

1. Admin > Financial Controls. Find the switch and press "Request a change".
2. Choose "Turn on". Name the programmes (RHSHF, NAMP, CORPORATE, CPF, NAPEIFP) and products it is for, or leave them blank
   for all. A switch that applies to the whole environment has no programme fields.
3. Give the bank's approval reference (a memo, a ticket, the release authority's minute). It is required.
4. For a posting switch, choose the phase. In production you must; outside production you may leave it blank, which works
   as before. For a pilot, add the facility references, branches and limits.
5. Write the reason and press "Send for approval".
6. The second person opens the same page, reads the request and presses Approve (or Reject with a reason).

The change takes effect at once on both apps. The switch's history keeps who asked, who approved, the environment,
programme, product, phase, pilot scope, limits, reference and reason.

In production, a posting switch cannot be asked for beyond shadow, and cannot be approved, until gate G8 is signed for
every programme it names. The approval checks this again, so a G8 revoked after the request was made stops the approval.

## Turning a switch off (deactivation)

1. Request "Turn off" with the incident or change reference in the reason. A second person approves.
2. Check the switch reads **Off** for this environment.
3. Check nothing is half done. In the posting queue, filter on Sending, Sent and Unknown. Each of those is read back from core
   banking by the worker; it is **never** sent again. Postings still Queued wait and are not sent while the switch is off.
4. Write down in the incident what was in flight and how each one ended.

Turning off is never refused, in any environment.

## What a switch never does

A switch never skips an approval. Turning on cash posting, for example, does not let a posting through without its IC/FC
approval, its account mapping, and the read-back of the loan.
