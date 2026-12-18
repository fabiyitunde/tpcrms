# RH-SHF: the bank can now lend less than the EOP (brief for the Farmers Portal team)

Status: built on the CRMS side and on TEST. Not yet on production.
This brief explains the change, the new callback data, and what the portal needs to build.
It is written so it can be fed straight to Claude Code as context.

## 1. What changed in the CRMS

Until now the RH-SHF loan the bank assessed and approved was always the EOP total the portal sent.
Now a Credit Officer can recommend a **lower** loan during the bank's appraisal. They can:

- finance **fewer farmers** on an EOP;
- finance **less quantity per farmer** on a per-farmer input line;
- **leave out a line** entirely;
- **leave out a whole EOP** entirely.

Rules:

- **Reductions only.** The recommendation can never exceed what the portal sent. Any increase still has to come
  through the portal as an EOP amendment, exactly as today.
- **Unit prices never change.** They are the supplier prices from the portal.
- Every change carries a reason, and a reduced loan carries an overall rationale.
- The recommended amount is the amount that then goes through credit appraisal, committee and final approval.
  The offer letter, repayment schedule and disbursement plan are built on it.
- The final approver ratifies the recommended amount **exactly**. It has already been vetted and voted on, so it
  cannot be altered at ratification; a different amount means returning the case for a new recommendation.
  So when the block is present, `approvedAmount` always equals `recommendedLoanAmount`; when it is absent,
  `approvedAmount` equals the EOP total. (The old option for the final approver to approve below the EOP, the
  "approved amount may be below the EOP total" switch from CRMS-LR-003 BK-01, has been retired.)

How the CRMS derives the reduced amounts (it scales the portal's own amounts; it never rebuilds from unit price x qty):

| Portal item | How it is reduced |
|---|---|
| Per-farmer input line | amount x (farmers / original farmers) x (qty per farmer / original qty per farmer) |
| Line priced for the whole EOP (`basis = wholeEop`) | unchanged unless left out |
| Packaging excess on a line | scales with the line |
| Insurance, working capital | scale with the EOP's per-farmer inputs |
| Technology services fee | scales with farmers |
| Left-out line or EOP | 0 |

Amounts are rounded to 2 decimals, half away from zero.

## 2. The new `recommendation` block on the callback

The existing CRMS -> portal webhook (same endpoint, same signing, same envelope, `schemaVersion` still 1) gains one
optional top-level field: `recommendation`. It is purely additive. Nothing existing changes, and a portal that
ignores it keeps working exactly as before.

### When it is sent

It is present only when **all** of these hold:

1. the case has an offer for the current cycle, or the case is approved; and
2. the bank recommended **less** than the EOP in the current review cycle; and
3. that recommendation is still the amount the case carries.

So it appears from the offer callback (`creditStatus = OFFER_READY`) onward, and is repeated on every later callback
for that case (offer accepted, approved, facility booked, and so on) with the same content.

It is **omitted** when:

- the EOP is financed in full (the normal case: no block means "the full EOP");
- before an offer exists (working figures during appraisal are never sent);
- after an EOP amendment or a return starts a new review cycle, until that cycle reaches an offer with a reduction.

Important: absence of the block on a callback with a higher `stateVersion` means "no reduction applies now", even if an
earlier callback carried one. Always act on the latest `stateVersion`.

The same block, under the same rules, is also returned by the case status endpoint
(`GET /v1/credit-profiles/{reference}/status`, field `recommendation`), so a missed webhook can be reconciled by
polling. On the status endpoint it is `null` rather than absent when there is no reduction.

### Shape (JSON is camelCase)

```json
"recommendation": {
  "currency": "NGN",
  "eopLoanAmount": 1330000.00,
  "recommendedLoanAmount": 904000.00,
  "farmersFinanced": 8,
  "rationale": "Reduced after the field visit.",
  "unallocatedAmount": 0.00,
  "eops": [
    {
      "eopId": "6f1c...-guid",
      "eopReference": "EOP-7E3B",
      "excluded": false,
      "originalFarmers": 10,
      "farmers": 8,
      "originalLoanAmount": 1230000.00,
      "loanAmount": 904000.00,
      "reason": "Two farmers failed verification",
      "lines": [
        {
          "lineId": "a2b3...-guid", "item": "NPK Fertilizer", "supplier": "Example Supplier Ltd",
          "perFarmer": true, "unit": "Kg", "inLoan": true, "excluded": false,
          "originalQuantityPerFarmer": 10, "quantityPerFarmer": 10,
          "originalAmount": 112000.00, "amount": 89600.00, "reason": null
        },
        {
          "lineId": "c4d5...-guid", "item": "Maize seed", "supplier": "Seed Co",
          "perFarmer": true, "unit": "Kg", "inLoan": true, "excluded": false,
          "originalQuantityPerFarmer": 25, "quantityPerFarmer": 25,
          "originalAmount": 888000.00, "amount": 710400.00, "reason": null
        },
        {
          "lineId": "e6f7...-guid", "item": "Extension Services", "supplier": null,
          "perFarmer": false, "unit": null, "inLoan": true, "excluded": true,
          "originalQuantityPerFarmer": null, "quantityPerFarmer": null,
          "originalAmount": 100000.00, "amount": 0.00, "reason": "FAC has its own extension officers"
        }
      ],
      "charges": [
        { "code": "insurance", "label": "Insurance", "originalAmount": 40000.00, "amount": 32000.00, "inLoan": true },
        { "code": "workingCapital", "label": "Working capital", "originalAmount": 50000.00, "amount": 40000.00, "inLoan": true },
        { "code": "techServicesFee", "label": "Technology services fee", "originalAmount": 40000.00, "amount": 32000.00, "inLoan": true }
      ]
    },
    {
      "eopId": "9d0e...-guid",
      "eopReference": "EOP-0002",
      "excluded": true,
      "originalFarmers": 2,
      "farmers": 0,
      "originalLoanAmount": 100000.00,
      "loanAmount": 0.00,
      "reason": "Off-taker agreement not in place",
      "lines": [ "... every line, each with excluded: true and amount: 0 ..." ],
      "charges": [ "... every charge, each with amount: 0 ..." ]
    }
  ]
}
```

### Field notes

| Field | Meaning |
|---|---|
| `eopLoanAmount` | The loan the portal sent for the EOPs. |
| `recommendedLoanAmount` | The loan the bank recommended. |
| `farmersFinanced` | Sum of `farmers` over EOPs not excluded. Null if the portal sent no farmer counts. |
| `rationale` | The officer's overall reason for the reduction. |
| `unallocatedAmount` | Any part of the loan the portal sent that is not attributed to an EOP, carried unchanged. Normally 0. |
| `eops[]` | **Every** EOP on the case, changed or not. |
| `eops[].eopId`, `eopReference` | The portal's own EOP id and reference, as the portal sent them. |
| `eops[].excluded` | `true` = the bank finances none of this EOP. `farmers` is then 0. |
| `eops[].originalFarmers` / `farmers` | As sent / as financed. Null if the portal sent none. |
| `eops[].originalLoanAmount` / `loanAmount` | The EOP's loan as sent / as recommended, **including** its insurance, working capital and technology fee. |
| `eops[].reason` | Why this EOP was reduced or left out; null if unchanged. |
| `lines[]` | **Every** line of the EOP, changed or not. |
| `lines[].lineId` | The portal's own line id, as the portal sent it. |
| `lines[].item`, `supplier`, `unit` | As the portal sent them. |
| `lines[].perFarmer` | `true` for a per-farmer line; `false` for a line priced for the whole EOP (`basis = wholeEop`). |
| `lines[].inLoan` | `false` for a line the portal sent as outside the loan. It is listed, but not counted in `loanAmount`. |
| `lines[].excluded` | `true` if the line or its whole EOP is left out. |
| `lines[].originalQuantityPerFarmer` / `quantityPerFarmer` | As sent / as financed. Null for whole-EOP lines. |
| `lines[].originalAmount` / `amount` | As sent / as recommended, **including** the line's packaging excess. |
| `lines[].reason` | Why the line changed; null if unchanged. |
| `charges[]` | The EOP's charges, each with `code` (`insurance`, `workingCapital`, `techServicesFee`), `label`, `originalAmount`, `amount` and `inLoan`. |

How the figures foot (exactly, to the kobo):

- each EOP: `loanAmount` = sum of `lines[].amount` where `inLoan` + sum of `charges[].amount` where `inLoan`
  (the same holds for the `original...` figures);
- the case: `recommendedLoanAmount` = sum of `eops[].loanAmount` + `unallocatedAmount`
  (and `eopLoanAmount` = sum of `eops[].originalLoanAmount` + `unallocatedAmount`).

Things to be careful about:

- `decision.approvedAmount` and `offer.approvedAmount` equal `recommendedLoanAmount` whenever the block is present.
- An EOP the portal sent without an itemised breakdown appears as one entry with no lines and no charges; its
  `loanAmount` is scaled by farmers only.
- `eopId`/`lineId` can be null only for legacy cases created before the portal sent ids.
- `decisionBasis` (EOP id, revision and snapshot hash) is unchanged and still describes the EOPs **as the portal sent
  them**. The recommendation sits on top of that snapshot; it does not create a new EOP revision.
- The `facility` block on `FACILITY_BOOKED` still lists each EOP's original `loanAmount`; `approvedAmount` and
  `facilityLimit` there are the approved (reduced) figures.

## 3. What the portal needs to decide and build

These are open points we want to agree with you:

1. **Adjusting the EOP and supplier releases.** When the block is present, the portal should release inputs and pay
   suppliers against the recommended figures (farmers, quantity per farmer, lines left out), not the original EOP.
   How do you want to apply it: overlay the recommendation on the approved EOP, or create a reduced EOP revision on
   your side? Note that an EOP amendment sent back to the CRMS restarts the bank's review, so a portal-side revision
   should not be pushed to the CRMS as an amendment unless an actual re-review is intended.
2. **Which farmers drop off.** The CRMS only says *how many* farmers are financed per EOP, not which ones. Someone has
   to choose the farmers (we suggest the FAC on the portal, before inputs are released).
3. **What the FAC sees before accepting.** The offer letter the FAC accepts already shows the reduced amount and the
   recommended schedules. Should the portal also show the per-EOP/line reductions and reasons on the offer screen
   before acceptance?

Suggested handling on the portal side:

- Store the block per case keyed by `stateVersion`; replace it on each newer callback, and clear it when a newer
  callback arrives without it.
- Match EOPs and lines by `eopId` / `lineId`, never by name or position.
- Show `reason` and `rationale` to portal staff and, if agreed under point 3, to the FAC.
- Do not let the portal finance or release more than `loanAmount` per EOP or `amount` per line.

## 4. Testing on TEST

- CRMS TEST intranet: http://18.132.3.119:8981 (API :8980). Callbacks go to the TEST portal webhook already configured.
- The block is only sent once a case with a reduced recommendation is ratified and an offer issued. No TEST case has
  reached that point yet, so a live example needs a run-through with the CRMS team: submit a case from the portal, we
  reduce it at appraisal and take it through approval, and the offer callback will carry the block.
