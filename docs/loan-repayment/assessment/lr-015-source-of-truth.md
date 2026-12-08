# CRMS-LR-015: source-of-truth matrix for a historical opening balance

CRMSQA#19, Deliverables A and B (the CRMS half; the portal's half is its own comment on the issue, 17 Nov). For each part
of a historical facility's opening position, which record the CRMS takes it from, what checks it, and what never counts.
This is what `HistoricalReconstruction` (src/CRMS.Application/Servicing/Historical) implements.

Rule over every row: core banking is the ledger. The CRMS reads it (`GET /loans/{id}?associations=transactions` and
`GET /journalentries`) and never writes to it during onboarding. The portal is an evidence source: it corroborates, or a
record is held; it never moves a figure (portal comment §1: it cannot supply facility ids, interest, charges, repayments
or balances).

## Identity (H-ID)

| Part | Taken from | Never from |
|---|---|---|
| Borrower (FAC) | The CRMS case's FAC id; the core banking client found by the case's BOA account | Name, phone, narration |
| Facility | The case's one `CreditFacility` (one per case and cycle; one per core banking loan) | A second facility for the same loan |
| Programme, season | The CRMS case | The evidence pack (checked against the case; a record of another season or programme is rejected) |
| EOP | The portal pack's EOP reference | A liability: an EOP is never a facility (HFC-006) |
| Core banking reference | The loan core banking holds for the case's client | The portal's #78 booking reference (checked against the loan, held if it differs) |
| Cutover | `HistoricalCutoverDate`, the bank's two-person policy setting (no default; nothing is reconstructed until it is set) | |
| Watermark | The last core banking transaction id on or before the cutover, at the snapshot | |

## Figures (H-BAL, H-F1 to H-F3)

| Component | Source of truth | How it is worked out | Checked against | Never counts |
|---|---|---|---|---|
| Limit | Core banking approved principal | As held | | |
| Drawn principal | Core banking disbursement transactions (type 1), not reversed, dated on or before the cutover | Sum, each transaction once by its id | Core banking's `principalDisbursed` less disbursements after the cutover | A supplier, financing or tranche payment (H2); a portal disbursement with no core banking transaction (HIST-006) |
| Principal repaid | Core banking repayment transactions (types 2, 5, 8, 17), not reversed, on or before the cutover | Sum of their principal portions | Core banking's outstanding principal rolled back to the cutover | A portal repayment with no core banking transaction (H-REPAY); a reversed repayment (its net effect is nil, HIST-010) |
| Authorised adjustments | Core banking write-off, waivers and goodwill credit (types 4, 6, 9, 23) | Their principal portions, as a reduction | As above | Anything not posted in core banking |
| Opening principal | | Drawn − principal repaid + adjustments (H-F1) | Core banking's outstanding principal less disbursements and plus principal repaid after the cutover (HIST-019 blocks on a difference) | |
| Posted unpaid interest | Core banking's schedule: interest on instalments due on or before the cutover | Less interest paid and waived by the cutover | Core banking's interest paid rolled back to the cutover | Interest not yet due |
| Accrued unposted interest | Core banking accrual transactions (types 10, 19) on or before the cutover | Accrued less interest fallen due, never below zero | | Never added to the opening total (H-F3) |
| Charges | Core banking's schedule: fees and penalties due on or before the cutover | Less charges paid and waived | Core banking's fees and penalties paid rolled back | A charge not approved in core banking |
| Opening total | | Principal + posted unpaid interest + charges + other authorised (H-F2) | | Accrued interest |
| Due, overdue | Core banking's schedule as at the cutover | Unpaid amounts of instalments due on or before (due) and before (overdue) the cutover | | |
| Unapplied cash | Core banking overpayment portions less credit balance refunds | | | |
| Confirmed repayments, cash, grain | Core banking repayments; grain is the GMP offset payment type | | | Portal grain settlements (FAC-to-farmer payments are not loan repayments) |
| Confirmed reversals | Core banking repayments marked reversed | | | |
| Supplier financing | The portal's supplier, financing and tranche records | Kept as a separate figure (H-SUPP) | Claimed once across all facilities (HIST-013) | Drawn principal |

## Reconciliation and certification

| Check | Source | Effect |
|---|---|---|
| GL | Core banking's journal for every counted transaction (`GlJournalCheck`) | Missing, unbalanced, duplicated or wrong amount: `HistoricalGlDifference`, blocks certification (HIST-020) |
| Source used once | `HistoricalSourceClaims`, unique on (source system, source record id) | A record another facility counts is a duplicate (H-DUP) |
| Snapshot | `HistoricalFinancialSnapshots`, SHA-256 over identity, cutover, watermark, figures, pack hash and every attribution on or before the cutover | Anything on or before the cutover that changes gives a new hash and needs a new certification (HIST-023); events after the cutover never change it |
| Certification | The money approval engine, action `HistoricalOpeningCertification`, all four stages by default | IC maker, IC checker, FC maker, FC checker, four different people, none the preparer, no administrator bypass |
| Activation | The certified snapshot rebuilt and its hash compared; the approval verified and claimed once | Links the loan to its facility as core banking holds it; posts nothing |
