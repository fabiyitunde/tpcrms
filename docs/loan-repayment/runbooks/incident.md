# Runbook: money incident and escalation

Use this when something about money looks wrong and you are not sure why: a balance a borrower disputes, a posting nobody
recognises, a shadow difference, a break nobody can explain.

## Severity

| Severity | Examples | What happens |
|---|---|---|
| **P0** (release blocker) | Duplicate posting; wrong loan balance; a posting that does not reconcile; maker-checker bypassed; one borrower seeing another's money; grain settled twice; wrong opening balance; a reversal nobody approved; a core banking outcome nobody can settle | Stop the feature (switch off). Tell the technical lead and Financial Control within the hour. No activation, expansion or gate sign-off while a P0 is open for that scope. |
| **P1** | A dashboard shows the wrong layout but the right money; a report is late; a screen is hard to use | Fix in the next release. |

## Steps

1. **Contain.** For a P0, turn the feature's switch off for the programme ([switch-change.md](switch-change.md)). This stops
   new postings; it does not undo anything.
2. **Record.** Open an exception (or use the one the CRMS raised) and write what you saw, when, on which loans, with
   screenshots. If the incident affects activation, revoke the relevant gate's sign-off with the reason.
3. **Tell.** Technical lead, Financial Control, Internal Control and the programme owner. For anything the portal shows,
   tell the portal team as well.
4. **Find the cause** with the other runbooks: [unknown-posting.md](unknown-posting.md),
   [reconciliation-break.md](reconciliation-break.md), [reversal.md](reversal.md).
5. **Put it right** only through the normal two-person routes (reversal, refund, resolution). Never by editing data.
6. **Close.** The exception is closed by a second person, on evidence. Add the incident to the evidence register as a UAT
   line if it happened during UAT or a pilot, so the gate assessments see it.

## Who owns what

- Core banking ledger, GL rules, payment types: core banking operations.
- CRMS postings, approvals, reconciliation, this module's code: the CRMS technical lead.
- Grain facts, portal display: the RH-SHF portal team.
- The decision to activate, expand or stop: BOA's release authority, on the gates.
