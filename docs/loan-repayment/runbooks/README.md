# Loan repayment runbooks

These are the steps staff follow when the loan repayment module is switched on, changed, or goes wrong. They are written
for the person on duty, not for developers. CRMS-LR-020 (CRMSQA#24) gate G7 needs every one of them tried at least once on
TEST before production activation.

Three rules hold in every runbook:

1. **Core banking is the ledger.** The CRMS never "fixes" a balance by changing its own figures. If the CRMS and core banking
   disagree, the CRMS holds and asks a person; it never posts something to make the numbers meet.
2. **Never send twice.** A posting whose outcome is not known is read back from core banking. It is never sent again under a
   new reference, and nobody posts it by hand in core banking while the CRMS still has it open.
3. **Two people for money.** Every step that moves money, or decides that money did not move, needs a maker and a different
   checker. A system administrator cannot stand in for either.

| Runbook | Use it when | Covers the issue's runbook |
|---|---|---|
| [activation.md](activation.md) | Turning a posting switch on in production, phase by phase | Feature switch controls, activation plan |
| [switch-change.md](switch-change.md) | Any request to turn a switch on, off, or change its scope | Feature deactivation |
| [rollback.md](rollback.md) | A release or a switch has to be taken back | Migration recovery, feature deactivation |
| [unknown-posting.md](unknown-posting.md) | A posting timed out, or its outcome is Unknown | Posting timeout recovery, unknown core banking outcome |
| [reconciliation-break.md](reconciliation-break.md) | The nightly reconciliation or the GL check raises a difference | Duplicate payment investigation, bank reconciliation mismatch, grain settlement conflict, historical opening-balance discrepancy, financial reconciliation after service recovery |
| [reversal.md](reversal.md) | A confirmed repayment has to be reversed, or a reversal failed | Reversal failure |
| [incident.md](incident.md) | Something is wrong with money and you are not sure what | Incident escalation |

Where the screens are:

- **Admin > Financial Controls**: the switches, their phase and scope, and servicing policy.
- **Certification > Release gates / Evidence register / Shadow comparison**: gates G1 to G8 and their evidence.
- **Posting queue** (`/servicing/postings`): every posting instruction, its attempts and its read-back.
- **Exception register** (`/servicing/exceptions`) and **Reversals and cancellations** (`/servicing/corrections`).
- **Approvals**: every request waiting for an IC or FC decision.
- **Admin > Servicing Reconciliation**: the nightly run and its results.
