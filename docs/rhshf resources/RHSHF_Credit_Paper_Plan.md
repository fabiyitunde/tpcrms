# RH-SHF Credit Paper — Plan

Status: proposed, awaiting go-ahead. No code written.
Samples studied: `credit paper/GLOBAL AUXILARY.docx` (dry season, older memo) and
`credit paper/Tallstone_International_Credit_Paper.docx` (wet season, newer form), plus BOA's two
appraisal calculators in this folder.

## What we are building

A **Credit Paper** tab on the RH-SHF case. During Appraisal the Credit Officer opens it and finds a
complete draft of the MCC credit paper, prefilled with everything the CRMS already holds. The officer
edits any part of it in a rich-text editor and fills in what the CRMS does not have. The paper is
frozen when the case leaves Appraisal, and that frozen version is what Legal, Risk, the committee and
the Final Approver read and what goes into the Loan Pack. All editing happens in the CRMS, never in Word.

## Coverage of the request

| Requirement | Where it is handled |
|---|---|
| Paper prepared by the Credit Officer during Appraisal | Phase 3 (tab and permissions), Phase 4 (Proceed gate) |
| Prefilled from what the CRMS has | Phase 2 (prefill builder, section catalogue below) |
| Whole document editable, missing parts added | Phase 3 (rich-text narrative and editable tables, custom sections) |
| Editing in the CRMS, with a rich-text (WYSIWYG) editor | Phase 3 (Quill editor) |
| It is what goes to committees and stakeholders | Phase 5 (read-only view, PDF, Loan Pack) |
| Format: Tallstone layout + calculator financial section | Section catalogue |
| Works for dry and wet season | Phase 1 (schedule), Season handling |
| Wet season: 6 months' grace + 3 instalments, single early payment allowed | Phase 1, Season handling |
| Stale figures flagged, refresh per section | Phase 2 (source tracking), Phase 3 (flags and buttons) |
| Frozen when the case leaves Appraisal; new version if it comes back | Phase 4 |
| Collateral valuation captured on the collateral record | Phase 1 |
| Sign-off block from recorded workflow actors | Phase 5 |
| Minister's approval line, threshold unknown, not a blocker | Phase 5 (admin setting, default "always show") |

## Section catalogue (order of the paper)

Source key: **C** = CRMS data, prefilled. **D** = derived by the calculator, prefilled. **O** =
officer-written (a starter sentence is prefilled where one makes sense). Every section is editable.

| # | Section | Source |
|---|---|---|
| 0 | Cover block: doc no., customer, request type, line of credit, prepared / supervised / reviewed / recommended by | C (actors), O ("Supervised by") |
| 1 | Executive summary: amount, FAC, crops, farmers, hectares, state, season | C + O |
| 2 | Company information: CAC details, RC no., incorporation date, share capital, nature of business | C |
| 3 | Shareholding structure | C (directors' shareholding %) |
| 4 | Management profile | C (management staff, names and positions) + O (experience) |
| 5 | Chief promoter: name, BVN (masked), contact, shareholding | C |
| 6 | Credit bureau search: company and each director | C |
| 7 | Existing relationship with BOA | C (party-exposure lookup) + O |
| 8 | Facility terms and conditions: type, amount, purpose, tenor, grace, interest, fees, security, repayment source | C (product, core banking charges, collateral, season) |
| 9 | Collateral and guarantees, including valuation (OMV, FSV, discounted value, owner) | C (after Phase 1) |
| 10 | Bank statement summary: opening/closing balance, total debits/credits, period | C (live BOA account pull, stored in the paper) + O (other banks) |
| 11 | Audited financial statements, ratios, pro forma on the loan | C + D |
| 12 | Comments on audited financials | O (starter text from turnover growth and the ratio pass marks) |
| 13 | The project: description, location, production technology, production programme | C (state, LGA, farm plans) + O |
| 14 | Input suppliers and offtake arrangement | C (suppliers on financing lines) + O |
| 15 | Jobs created | C (farmers) + O |
| 16 | Economics of production / cost and financing plan (bank vs FAC contribution) | C (EOP lines, loan recommendation) + D |
| 17 | Revenue projection: hectares, yield, loss %, price, revenue | D |
| 18 | Repayment schedule, monthly | D |
| 19 | Cash flow projection | D |
| 20 | Projected profit and loss, with ROS, ROCE, ROE | D |
| 21 | Viability: NPV, BCR, IRR, DSCR, and the six risk acceptance criteria (COMPLIANT / BREACH) | D |
| 22 | Sensitivity analysis | D (Phase 1) |
| 23 | Key credit concerns | D (failed gates) + C (advisory red flags and weaknesses) + O |
| 24 | Risks and mitigants table | Default rows + C (advisory key risks and mitigants) + O |
| 25 | Environmental impact | O (starter text) |
| 26 | Benefits and justification | D (NPV, BCR, IRR) + O |
| 27 | Recommendation and proposed terms | C + D |
| 28 | Conditions precedent to drawdown | Default list + O |
| 29 | Sign-off and approvals | C (actors), rendered at print time (Phase 5) |

The fixed sections keep their order. The officer can add sections of their own and hide a section
that does not apply (shown as "Not applicable" in the PDF rather than silently dropped).

## Phase 1: fill the data gaps

1. **Collateral valuation** on `RhshfCollateral`, for legal mortgages: open market value, forced sale
   value, discount %, discounted value (computed), registered owner, owner's relationship to the FAC,
   valuer, valuation date. Nullable columns, additive migration. Entered on the Collateral tab, so Legal
   sees the same figures.
2. **Calculator outputs** in `RhshfViabilityCalculator`, as pure functions with unit tests:
   - Cash flow table: inflows (revenue, loan, FAC contribution) and outflows (inputs, field costs,
     overheads, bank charges, principal, interest), net cash balance.
   - P&L table with ROS = net profit ÷ revenue, ROCE = net profit ÷ total project cost,
     ROE = net profit ÷ FAC contribution.
   - Sensitivity: the same model re-run at base, −5% yield and price, −10% yield and price, and
     severe downside (80% yield, 85% price), matching Tallstone. Scenarios are defined in one list so
     BOA can change them later.
3. **Repayment schedule for both seasons.** Check that `RhshfRepaymentPlan.Estimate` gives dry
   (4 months' grace, 2 instalments) and wet (6 months' grace, 3 instalments in months 7 to 9) correctly,
   with grace interest settled on the first instalment as BOA's calculator does. Add tests for both. The
   paper adds the line "The FAC may repay in one payment at any time within the tenor."

## Phase 2: the paper and its prefill

- **New aggregate `RhshfCreditPaper`**, one per case cycle: profile id, cycle number, status
  (Draft / Frozen), version number, prepared by, last edited by and at, frozen at.
- **Content stored as JSON**, one entry per section:
  - narrative as a Quill Delta (structured JSON, not HTML, so there is nothing to sanitise and the PDF
    can render it directly);
  - zero or more tables, each cell holding the officer's value plus, for CRMS-sourced cells, a source
    key and the value it had when prefilled;
  - a hidden flag and any officer-added sections.
- **Prefill builder** (Application layer) reads the existing queries: case workspace, financial
  analysis, appraisal report, loan recommendation, financing lines, bureau, collateral, guarantors,
  directors, management staff, advisory, product terms, party exposure, BOA account statement.
- **Stale-figure check**: on opening, recompute every source key and compare it with the value it had
  at prefill. A mismatch is flagged on the cell ("CRMS now says ₦X; paper says ₦Y"). The officer's
  text is never overwritten automatically.
- Handlers registered by hand in `DependencyInjection.cs`; EF configuration with `AsSplitQuery()` if it
  gets collections; additive migration.

## Phase 3: the Credit Paper tab

- New tab, `Tabs/CreditPaperTab.razor`, visible during Appraisal. Edit rights for the Credit Officer
  only, computed in `Detail.razor` and passed in as a parameter, like the other tabs.
- **Rich-text editor: Quill 2** (BSD licence), loaded from cdnjs like the PDF and chart scripts already
  in `App.razor`, behind a small JS interop wrapper. Toolbar limited to what the PDF can print:
  paragraphs, headings, bold, italic, underline, bullet and numbered lists. Read-only Quill for viewers.
  - Why not a full HTML editor (TinyMCE, CKEditor): both are GPL or commercial, and free HTML cannot be
    tied back to CRMS figures, which the stale-figure check needs.
- **Tables** are edited as tables: editable cells, add and remove rows. CRMS-sourced cells show a marker
  and the stale flag where it applies.
- Per section: "Refresh from CRMS" (replaces that section's CRMS-sourced cells and starter text, after
  a confirm) and "Hide / Not applicable". A "Refresh all" at the top.
- **Saving**: explicit Save, plus a "last saved" indicator. Before Save, the tab re-reads the current
  draft so two open browser tabs cannot overwrite each other unnoticed (the case page loads once and is
  not told about changes).
- **Preview PDF** button, the same document committee members will get.

## Phase 4: gate and freeze

- `Appraise(Proceed)` fails unless the current cycle has a paper whose CRMS-sourced figures have no
  unresolved stale flags. This uses the same pattern as the existing `IsFinancialAppraisalOutOfDate`
  check. Decline and Return to FAC stay ungated.
- The check compares the paper with a fresh prefill. When core banking cannot give the loan's terms,
  Proceed goes ahead on the terms the paper already took from core banking, and everything else is
  still checked (as the appraisal's interest check is skipped in that case). A paper filled during an
  outage has no terms, so its Proceed waits for core banking.
- The draft is **frozen** whichever way the case leaves appraisal (Proceed, Return to FAC, Decline),
  in the same save as the decision. A case only enters appraisal at the start of a new cycle, so a
  frozen paper is never reopened.
- When a case comes back (returned to the FAC and resubmitted, or EOPs amended, which starts a new
  cycle), the new cycle's paper starts as a copy of the previous cycle's paper, and the tab flags every
  figure the case has moved past. The officer can choose to start from the CRMS alone instead.
  Earlier versions open read-only from a list on the tab.
- The case page saves the tab's unsaved edits before an appraisal decision and reloads the tab after.

## Phase 5: who reads it, the PDF, and sign-off

- **Read-only view** of the frozen paper on the Credit Paper tab for Legal, Risk, committee members,
  Final Approver and anyone else who can open the case. A download button gives the PDF.
- **PDF** (QuestPDF, BOA branding): renders the frozen sections in order, Delta narrative to formatted
  paragraphs and lists, tables as tables.
- **Loan Pack**: the latest frozen paper is printed whole, on its own pages, straight after the pack's
  overview (the pack had no credit memo section to replace). The rest of the pack is unchanged.
- The tab's Download PDF works for every viewer and for a draft too, marked DRAFT. A review with no
  paper of its own (EOPs amended from legal clearance) shows readers the latest earlier version.
- **Sign-off block**, filled at print time from the recorded actors, with names and dates:
  - Prepared by: Credit Officer (appraisal)
  - Supervised by: name typed by the officer on the cover block (no CRMS role exists for it)
  - Legal clearance: Legal Officer
  - Reviewed by: Risk Manager
  - Committee decision: tier, each member's vote and date
  - Ratified by: Final Approver
  - Approved by Hon. Minister, FMAFS: blank signature line, shown when the amount is at or above an admin
    setting. Default is 0 (always shown, as in both samples) until BOA gives the threshold.
  Stages not yet reached print as blank lines.

## Tests

- Calculator: cash flow, P&L ratios, sensitivity, dry and wet schedules, against the figures in the two
  sample papers where they are internally consistent.
- Prefill builder: each section maps the right CRMS values; stale detection fires on a changed loan
  recommendation.
- Domain: Proceed blocked without a paper or with stale figures; freeze; carry-forward to a new cycle.
- PDF: renders a sample paper with every section, including hidden ones and Quill lists.

## Defaults I have assumed (change any of them)

1. ROCE = net profit ÷ total project cost; ROE = net profit ÷ FAC contribution. The samples do not
   define them and Global's ROE figure (76.47) cannot be reproduced.
2. Sensitivity scenarios as in Tallstone (base, −5%, −10%, severe 80% yield / 85% price).
3. Default risk rows: industry, production, market and offtake, default, input diversion, theft,
   monitoring, governance. Each with a default mitigant the officer edits.
4. Default conditions precedent: legal documentation of security completed, original guarantee
   received (when a bank guarantee), insurance in place, fees paid, offtake agreement executed, inputs
   paid directly to approved suppliers.
5. The paper is required for Proceed from Appraisal on every case from the release onwards; cases
   already past Appraisal are not affected.

## Out of scope

- Corporate and NAMP tracks.
- Admin-editable section templates and starter texts (the texts live in code first; can be moved to an
  admin page later).
- Recording the Minister's actual approval in the CRMS.
- Persisting bank statements outside the paper.
