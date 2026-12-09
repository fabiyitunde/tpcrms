# Runbook: reversing a repayment, and when a reversal fails

A confirmed repayment is never deleted. It is put right by a **reversal** in core banking (core banking's undo, or for a
partial reversal its adjust), raised by the CRMS once, after IC and FC approval. Financial reversals must be switched on for
the programme.

## Reversing

1. From the posting (or the loan's Repayments tab) open Reversals and cancellations, "Ask for a correction", and choose "Reverse it (whole or part)". Name the transaction (the CRMS only reverses a transaction it
   holds for that loan). Give the amount (the whole of it, or part for a partial reversal), the reason code, the reason and
   the evidence.
2. IC maker, IC checker, FC maker and FC checker decide it in Approvals, four different people, none of them the requester.
3. The CRMS raises the reversal posting once. A transaction is never reversed twice: a second request for the same
   transaction is refused.
4. The posting goes through the usual read-back, GL check and reconciliation. The loan's balance in the CRMS is restored from
   core banking's figures, and the portal is told.

## If the reversal fails

- **Refused by core banking** (for example the transaction is already reversed, or the loan is closed): the posting is
  Rejected with core banking's own words. Read the loan back. If it is already reversed, the CRMS records that; nothing is
  sent again. Otherwise close the correction with the reason and raise an incident if money is still wrong.
- **Unknown** (timeout): follow [unknown-posting.md](unknown-posting.md). Never send a second undo: the CRMS refuses one
  while the first is open.
- **Approved but not raised:** check Financial reversals is on for the programme. An approved correction waits while it is
  off and is raised when it is turned on.

## Cancelling instead

Something approved but not yet sent to core banking is **cancelled**, not reversed: Reversals and cancellations, "Ask for a correction",
"Cancel it (not yet in core banking)". The posting is stopped and its reservation released. No money moves.
