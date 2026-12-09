# Runbook: a posting timed out or its outcome is Unknown

Core banking does not honour an idempotency key and has no "did you get this?" lookup. A posting that timed out may still
have gone through. The CRMS therefore stores its own reference (the externalId) on the loan transaction before it sends,
and decides the outcome only by reading the loan back and looking for that reference.

## What you see

In the posting queue the instruction shows **Unknown**, or **Sending** for longer than a few minutes. The portal shows the
repayment as pending, never as confirmed.

## What the CRMS does on its own

The posting worker reads the loan back on every pass (and after a restart, every Sending posting is read back, never sent).
- If core banking holds a transaction with the CRMS's reference, the posting becomes **Confirmed** and goes on to the GL
  check and reconciliation.
- If core banking answers "externalId must be unique" to a send, that means it is **already posted**: the CRMS reads it back.
- Otherwise it stays Unknown. It is never sent again under a new reference.

## What you do

1. Open the posting. Press "Read back from core banking". Most Unknowns settle here.
2. Still Unknown after an hour: check core banking yourself for the loan, around the value date, for a transaction with the
   CRMS reference shown on the posting. Do not post anything.
3. If core banking **has** it but the read-back cannot see it (for example a reference typed differently), raise an incident
   ([incident.md](incident.md)). Do not resolve it as "not posted".
4. If you are sure core banking **does not have it** (the loan's full transaction list has been checked, by two people):
   - An FC maker raises "Resolving an unknown posting" in Approvals for that loan, with the loan's transaction list as evidence.
   - An FC checker (a different person) approves it.
   - On the posting, press "Resolve as never posted" and give the approval's id. The posting is closed as not posted and its
     reservation is released.
   - If the money must still be posted, a **new** posting is raised from the source with a new approval. The old reference
     is never reused.
5. Record what happened in the exception register entry the CRMS raised for the Unknown.

## Never

- Never post the same repayment by hand in core banking while the CRMS posting is Unknown. That is how money is posted twice.
- Never press Retry on an Unknown. Retry is only offered on a posting core banking refused outright.
