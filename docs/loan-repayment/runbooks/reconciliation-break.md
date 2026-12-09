# Runbook: a reconciliation break

The nightly reconciliation compares, for every loan, what the CRMS holds with what core banking holds, and (with the GL check
on) core banking's GL journal for each transaction. A difference is raised in the exception register and **holds** further
money postings on that loan until it is resolved. The CRMS never adjusts a figure to make a difference go away.

## First steps for any break

1. Open the exception register and the exception. Note its type, the loan, the expected and actual figures, and its age.
2. Read the loan back (Repayments tab, or the posting's "Read back"). Many differences are timing: core banking posted
   something after the nightly run.
3. Find the cause before you act. Write it on the exception.
4. Resolve it through the exception's own steps: a maker records the resolution with evidence, a checker confirms it.

## By kind

**Duplicate payment.** Two repayments for one bank credit, or a teller posting next to a CRMS posting.
- Compare the CRMS references (externalId) of both transactions in core banking. One with no CRMS reference came from
  outside the CRMS (teller or standing instruction).
- The extra one is put right by a reversal ([reversal.md](reversal.md)) or a refund, each with its own IC/FC approval.
  Never by deleting the CRMS record.

**Bank reconciliation mismatch** (collection-account route). The bank line, the CRMS record and the core banking posting do
not agree.
- Check the statement line in Cash statement imports. Unidentified or ambiguous money waits in Cash suspense.
- Match it to the loan only by virtual account, payment reference or payer account, never by name or amount alone, and
  only with two people.

**Grain settlement conflict.** The tonnes the portal says were offset do not agree with the money core banking holds, or a
batch is allocated twice.
- The portal owns the grain facts; the CRMS owns the money facts. Compare the allocation's tonnes, price and amount with
  the posting.
- A reversed offset's tonnes are held and released back to the batch only by an FC maker and FC checker.

**Missing or wrong GL entry.** The GL check found no journal, an unbalanced journal, a duplicated one, or one for a different
amount.
- Core banking makes the GL from its accounting rules. Ask core banking operations to check the rule for that payment type.
- The CRMS never posts to the GL. The posting stays on hold for reconciliation until the journal is right.

**Historical opening-balance discrepancy.** A certified opening balance no longer matches core banking.
- Do not activate. Reconstruct the opening balance again; if the hash changes, the old certification is superseded and IC and
  FC certify the new one.

## After a service recovery (core banking or the CRMS was down)

1. Leave the switches as they are; the worker reads back every Sending and Unknown posting when it starts.
2. When core banking is back, run the reconciliation with "Run now" on Admin > Servicing Reconciliation for the affected programmes.
3. Check the posting queue has no Unknown older than the outage, and the exception register has no new break left
   unexplained. Record the check in the incident.
