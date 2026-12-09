# CRMS-LR-019: the programme financing adapter contract (CPF and NAPEIFP built)

This is the contract every programme adapter implements, how CPF (slice A) implements it (sections 5 to 8) and how NAPEIFP (slice B)
implements the same contract (section 9). Read it with the LR-019 section of `traceability.md`.

## 1. The rule

One CRMS financial engine, many programmes. An adapter says **who** a programme's participants and legal borrowers are, **which** product
policy it lends under, **how** an approved decision maps to facilities, **what** a booking sends, **where** its updates go and **what** it
refuses. It never:

- posts money (the LR-013 posting orchestrator does, from LR-012 approvals);
- keeps a ledger or a balance (core banking is the ledger; the CRMS mirrors it in `LoanFinancialEvent` and `LoanBalanceProjection`);
- makes a schedule (core banking's product does; the CRMS previews it as *Indicative* and records it through LR-004 `ScheduleVersion`);
- decides money alone (every money step is maker-checker by different people in the LR-012 engine, no SystemAdmin bypass);
- creates a second facility (a programme facility **is** the shared `CreditFacility`, sourced from its programme mapping).

## 2. The pieces (one of each, shared)

| Piece | Where | What it is |
|---|---|---|
| `IProgrammeFinancingAdapter` and its five parts | `src/CRMS.Application/Programmes/ProgrammeAdapterContracts.cs` | The contract (section 3). |
| `ProgrammeAdapterIdentity` | same | Code, track, label, switch, applicant and borrower types, portal yes/no, source system, `RoutesThroughAdapter`. |
| `IProgrammeAdapterRegistry` / `ProgrammeAdapterRegistry` | same | Finds an adapter by track (only those that route through it) or programme code; asks adapters for a subject's portal target. |
| `ServicingPortalTracks.Sends(track)` | same | Tracks whose servicing updates go to a portal through the shared outbox: RH-SHF and CPF. |
| `ProgrammeParticipant` | `src/CRMS.Domain/Aggregates/Programmes/` | A programme participant (cooperative, member, ESP, farmer) keyed on the source's id and version; two-person verification resolving its core banking client from its BOA account; eligibility. Never a borrower by being one. |
| `ProgrammeProductPolicy` | same | Versioned, two-person, effective-dated product policy; no rate; immutable once used (`FirstUsedAt`). |
| `ProgrammeFinancingApplication` (+ `ProgrammeMemberAllocation`, `ProgrammeGuaranteeReference`) | same | The programme credit application, the credit decision it carries, members asked for and sub-limits given, guarantee evidence. |
| `ProgrammeFacilityMapping` | same | The canonical contract (§8): one row per legal borrower's facility (or an *umbrella* line that is never booked). Its id is the `CreditFacility.SourceId`. |
| `ProgrammeIntegrationAudit` | same | Append-only history of every message, refusal, decision and booking step (ADP-030). |
| `ProgrammeRepaymentAttribution` | same | Whose money a repayment on a programme facility was. Moves no money. |
| `ProgrammeFinancingService` | `src/CRMS.Application/Programmes/` | Intake, verification, policies, credit decision through the engine, mapping, schedule preview, attribution, reconciliation, reads. |
| `ProgrammeFacilityBooking` | same | Booking through the shared LR-003 request, approval (FacilityBooking, GM Finance checker) and gate, then core banking once under the mapping's reference. |
| `ProgrammePortalEvents`, `ProgrammeExceptions` | `ProgrammeSupport.cs` | PROGRAMME_* updates on the shared outbox; programme exceptions in the one register. |
| `CpfProgrammeController` | `src/CRMS.API/Controllers/` | The portal's CPF endpoints (`v1/programmes/cpf`). |
| Pages | `src/CRMS.Web.Intranet/Components/Pages/Cpf/` | `/cpf`, `/cpf/applications/{id}`, `/cpf/participants`, `/cpf/policies`; NavMenu section "CPF". |

## 3. The contract

```csharp
public interface IProgrammeFinancingAdapter
    : IProgrammeBorrowerResolver, IProgrammeProductPolicyProvider, IProgrammeFacilityMapper, IProgrammeRepaymentContractMapper, IProgrammeIntegrationValidator
{
    ProgrammeAdapterIdentity Identity { get; }
}
```

| Part | Members | CPF does |
|---|---|---|
| `IProgrammeBorrowerResolver` | `LegalBorrowerType(participant, model)`, `ResolveLegalBorrowerAsync(sourceId)` | Cooperative borrows under `Cooperative`/`Both`; a member only under `Member`/`Both`; never a farmer. |
| `IProgrammeProductPolicyProvider` | `PolicyInForceAsync(programme, policyCode, on)` | The approved version in force; refusal text says missing vs waiting for approval vs none in force (ADP-019, ADP-020). |
| `IProgrammeFacilityMapper` | `MapApproved`, `BuildOriginAsync`, `ReadinessAsync`, `BookingTermsAsync`, `RepaymentAccountAsync` | One mapping per legal borrower; the facility origin; LR-003 readiness conditions with the same codes; client, product, tenor, principal, repayment account and externalId (= facility reference). Never a rate. |
| `IProgrammeRepaymentContractMapper` | `ParticipantTypeOf(facility)`, `PortalTargetAsync(subjectId)` | `COOPERATIVE` / `COOPERATIVE_MEMBER`; the cooperative's `CallbackUrl` for an application or mapping id. |
| `IProgrammeIntegrationValidator` | `ValidateProgramme`, `ValidateParticipantType`, `ValidateChannel` | Only the CPF family; cooperatives (applicants) and members; channels the policy allows, grain only when `GrainEnabled`. |

`RhshfFinancingAdapter` implements the same contract with `RoutesThroughAdapter = false`: RH-SHF is **described** by it (identity, FAC
borrower, origin identical to today's) and **never routed** through it, so no RH-SHF path changes (ADP-026 test proves the origin and
readiness are byte-for-byte the same with the adapters wired).

## 4. Where the shared code reaches an adapter

Every place below handles Corporate, NAMP and RH-SHF exactly as before and sends any other track to `IProgrammeAdapterRegistry.ForTrack`.
A new track needs nothing more here.

| Shared code | Hook |
|---|---|
| `FacilityCaseOrigins.BuildAsync` / `RepaymentAccountAsync` | `default:` branch → `adapter.BuildOriginAsync` / `RepaymentAccountAsync`. |
| `GetFacilityBookingReadinessHandler.Handle` | `_ =>` branch → `adapter.ReadinessAsync`. |
| `RaiseFacilityBookingRequestHandler`, `DecideFacilityBookingRequestHandler`, `FacilityBookingGate` | unchanged; they reach the adapter through the two above. |
| `RhshfCallbackDispatcher` | When the attempt's source is not an RH-SHF case, `registry.PortalTargetAsync(sourceId)` gives the callback URL and the programme the switch is read for. |
| `ServicingPortalEventWriter` | `ServicingPortalTracks.Sends(track)`; a CPF or NAPEIFP facility's first update is PROGRAMME_FACILITY_BOOKED (stored), never the case-status FACILITY_BOOKED. |
| `LoanServicingSync`, `ScheduleVersionRecorder`, `FinancialPostingOrchestrator.TellPortalAsync`, `FacilityBookingEvents` | `ServicingPortalTracks.Sends(track)` instead of `== Rhshf`. |
| `PostingReadiness.Static` | Grain refused on `FacilityTrack.Cpf` and `FacilityTrack.Napeifp` (ADP-021). |
| `PortfolioRepository.GetSourceAttributesAsync` | `FacilityTrack.Cpf` reads state/LGA from the borrower and crop/season from the application; `FacilityTrack.Napeifp` the same from the ESP and the asset class. |
| `SwitchProgrammes` | `Cpf = "CPF"`, `Napeifp = "NAPEIFP"` canonical families (any `CPF-…` / `NAPEIFP-…` code falls under them); `Of(FacilityTrack.Cpf)`, `Of(FacilityTrack.Napeifp)`. |
| `BookingRoles.TrackLabel` | `Cpf => "CPF"`, `Napeifp => "NAPEIFP"`. Maker role is DisbursementOfficer for both. |

## 5. The CPF flow (slice A)

1. **Portal → participants** (`POST v1/programmes/cpf/participants`): COOPERATIVE first (one per normalised registration number),
   then COOPERATIVE_MEMBER naming `cooperativeId`, with eligibility. Keyed on (programme, type, source id) + version.
2. **Two people verify** the cooperative (and, under the member structure, each member): the BOA account resolves to the core banking
   client (`GetNampBoaAccountAsync`); a different person confirms.
3. **Two people approve the product policy** (SystemAdmin or RiskManager, per LR-002 Dec 2). The onion pilot is policy `CPF-ONION`:
   6 months, 4 months' grace on principal and interest, harvest window months 4–6, balloon, cash channels; the core banking product holds
   the rate and the same grace.
4. **Portal → application** (`POST v1/programmes/cpf/applications`), keyed on its id + version, under a policy in force.
5. **Credit decision**: a CreditOfficer raises `ProgrammeCreditApproval` (amount, structure = the bank's `CpfBorrower` setting, which must
   equal the policy's, members' sub-limits, optional reused CRMS credit application of the same company). Default stages: FC maker + FC
   checker. The approval's subject (`FacilityId`) is the **application id** (no facility exists yet).
6. **Follow the decision** (`SyncCreditDecisionAsync`, also after My Approvals): gate-verify and claim the approval once
   (`CREDIT-{appId}`), approve the application, make the mappings:
   - `Cooperative`: one mapping, the cooperative, the whole amount; members' sub-limits are attribution only.
   - `Member`: an umbrella line (never booked) + one mapping per financed member (`ParentMappingId` = the line).
   - `Both`: umbrella + the cooperative's own share (approved − members) + each member.
7. **Booking**: `RaiseBookingRequestAsync` (DisbursementOfficer) → GM Finance approves → `BookAsync` checks the CBS product's tenor equals
   the policy's, passes the LR-003 gate, books once with externalId = facility reference, records through `FacilityBookingRecorder`, marks
   the mapping Booked and the policy version used. A lost answer leaves the facility PendingReconciliation; `ReadBackAsync` uses the shared
   LR-003 read-back and never books again.
8. **Repayments**: the shared cash routes (own-account standing instruction, the collection-account route for an account approved for
   programme CPF) and the posting orchestrator; reversals only through `FinancialCorrectionService`. `AttributeRepaymentAsync` records which
   member a repayment on the cooperative's loan was.
9. **Reconciliation**: the nightly LR-005 run covers CPF facilities like any other; `ReconcileAsync` compares each booked mapping with its
   facility and core banking's loan and opens `ProgrammeFacilityMismatch` / `ProgrammeCbsMismatch`.

## 6. Switches (all seeded OFF; read for programme `CPF`)

| Switch | Gates |
|---|---|
| `CpfRepaymentAdapterEnabled` | Everything CPF: intake, verification, policies, decisions, booking, previews, attribution, reconciliation. |
| `ApprovalEngineEnabled` (CPF) | Raising and deciding the programme credit approval. |
| `FacilityBookingMakerChecker` (CPF) | **Required** for any CPF booking: a programme books only through an approved booking request. |
| `FacilityBookingReconciliation` | The read-back of an unconfirmed booking (environment-wide, as today). |
| `ServicingPortalEventsEnabled` (CPF) | PROGRAMME_* and servicing updates to the cooperative's callback. |
| Posting, cash, reversal switches (CPF scope) | As for every programme. |

## 7. Events (A19-EVT)

New `RhshfCallbackEventType` members, schemaVersion 1, family `PROGRAMME` (`ServicingPortalEventFamily.Programme`), stored in
`ServicingPortalEvents` and queued as `RhshfCallbackAttempts`:

| Type | External name | Subject (`facilityId` slot) | Dedup key |
|---|---|---|---|
| `ProgrammeApplication` | PROGRAMME_APPLICATION_RECEIVED | application id | `PG:{type}:{app}:{version}:{status}:{rowVersion}` |
| `ProgrammeCredit` | PROGRAMME_CREDIT_DECIDED | application id | same pattern |
| `ProgrammeBooked` | PROGRAMME_FACILITY_BOOKED | facility id | `PB:{facility}` |
| `ProgrammeException` | PROGRAMME_EXCEPTION_RAISED | application id | `PX:{exception}` |
| `ProgrammeSubsidy` (NAPEIFP) | PROGRAMME_SUBSIDY_CONFIRMED | application id | `PS:{subsidy}:{ledger sequence}` (a confirmed receipt, or an applied treatment) |

Every envelope carries `programme`, `participantType` and the `programmeDetail` block (`PortalProgrammePayload`: every canonical id of §8).
Repayment, balance, schedule and settlement updates for a CPF facility are the existing servicing types, now raised for CPF too.

## 8. Exceptions (A19-EXC)

New `ServicingExceptionType` members, all in the one register, none cleared by the nightly read (`ServicingReconciliationRules.IsProgrammeCheck`):
`ProgrammeParticipantMissing`, `ProgrammeWrongBorrowerType`, `ProgrammeDuplicateMapping`, `ProgrammePolicyMissing`,
`ProgrammePolicyUnapproved`, `ProgrammeWrongProgramme`, `ProgrammeInvalidChannel`, `ProgrammeUnverifiedSubsidy`,
`ProgrammeMissingInstallationEvidence`, `ProgrammeFacilityMismatch`, `ProgrammeCbsMismatch`. Intake refusals answer the sender and are
audited; a resend that changes a version's content opens `ProgrammeDuplicateMapping` on the **application id** (which no facility has) and
holds that application's booking until two people resolve it. A mismatch found after booking is held on the facility.

## 9. NAPEIFP (slice B) as built

NAPEIFP finances solar irrigation kits, electric cargo tricycles and other approved energy assets through Energy Service Providers. It is a
new track (`FacilityTrack.Napeifp`); NAMP is not reused. It implements the same `IProgrammeFinancingAdapter`; nothing in the contract changed.

| Piece | Where | What it is |
|---|---|---|
| `NapeifpFinancingAdapter` | `src/CRMS.Application/Programmes/` | The contract for NAPEIFP: applicant and only legal borrower the ESP (`ProgrammeBorrowerModel.Esp`, the bank's `NapeifpBorrower` setting); a farmer is refused as borrower and applicant; one mapping, the ESP, for the whole amount; readiness needs the financed assets recorded; channels BANK_TRANSFER and VIRTUAL_ACCOUNT only, grain never. |
| `ProgrammeAsset` | `src/CRMS.Domain/Aggregates/Programmes/` | One energy asset by type and normalised serial (unique per programme and type), cost, deployment place and GPS, farmer beneficiary and lease-to-own (term, start, instalment to the ESP, transfer), its virtual account (unique), and installation evidence recorded by one person and verified by another. |
| `ProgrammeSubsidy` + `ProgrammeSubsidyEntry` | same | One asset's REA subsidy, each step apart: entitlement within the policy cap (two people), KPI completion (two people), claim (needs the KPI and the installation verified), receipt (FC maker records, FC checker confirms; one bank reference counts once), and treatment. The entries are its own ledger rows (entitlement, claimed, received, applied, pending), added through their own set, so recording a subsidy never touches the loan's balance. |
| `ProgrammeProductPolicy.SubsidyMaxPercent`, `SubsidyTreatment` | same | The policy's subsidy cap and BOA's accounting rule: `HoldSeparately` (default) or `ApplyConfirmedReceiptToPrincipal`. |
| `ApprovalActionType.ProgrammeSubsidyTreatment` | approval engine | Applying a confirmed receipt to principal: four stages by default (like an adjustment), the requester deciding none; it may authorise FT-008 only. |
| `NapeifpProgrammeService` | `src/CRMS.Application/Programmes/` | Staff intake (N1), assets, installation evidence, the subsidy steps, the treatment through the engine and the posting orchestrator (FT-008, read back), virtual-account attribution, NAPEIFP reconciliation and the lease-to-own report. |
| Pages | `src/CRMS.Web.Intranet/Components/Pages/Napeifp/` | `/napeifp`, `/napeifp/applications/{id}`, `/napeifp/participants`, `/napeifp/policies`, `/napeifp/lease-to-own`; NavMenu section "NAPEIFP". |

**The flow.**
1. **Staff intake (N1: no portal).** ESPs (`RecordEspAsync`, keyed on the ESP id, one per normalised accreditation number), farmers under their
   ESP with eligibility (`RecordFarmerAsync`) and the ESP's application (`RecordApplicationAsync`, keyed on the ESP's application id) all go
   through the shared intake, audited with the staff member's name.
2. **Two credit officers verify the ESP** to its core banking client. A farmer is never verified: it has no BOA client.
3. **Two people approve the policy** (structure Esp, channels bank transfer and virtual account, subsidy cap and rule).
4. **Credit decision**: the shared `ProgrammeCreditApproval` (FC maker + FC checker). It is the ESP's alone: farmer sub-limits are refused
   (NAP-005); the farmers on the application are beneficiaries, never sub-borrowers.
5. **Assets** are recorded by serial before booking; **booking** is the shared LR-003 booking (FacilityBookingMakerChecker required, GM
   Finance approves), one core banking loan for the ESP's client under the mapping's reference; a lost answer is read back, never re-booked.
6. **Beneficiaries, leases, virtual accounts and installation evidence** are recorded per asset (two people verify installation).
7. **Subsidy**: entitlement, KPI, claim, receipt as above. Confirmed money is held apart. Only under `ApplyConfirmedReceiptToPrincipal` may FC
   ask to apply some of it; after the four-stage approval, `SyncTreatmentAsync` submits one FT-008 (goodwill credit) to the orchestrator under
   the approval, sends it and reads it back; the subsidy is marked applied only once core banking confirms it.
8. **Collections**: the shared cash route matches a virtual-account receipt to the ESP's facility (the account names it);
   `AttributeVirtualAccountCollectionsAsync` attributes it to the asset whose virtual account it came in on and its farmer (or the ESP), once.
   A bank transfer is attributed by hand with `AttributeRepaymentAsync(..., assetId)`. Neither moves money.
9. **Reconciliation** (`NapeifpProgrammeService.ReconcileAsync`): the shared mapping-facility-core banking check, each subsidy's ledger, the
   confirmed subsidy postings against what the ledger applied (an unknown one is a `ProgrammeCbsMismatch`), and installation evidence missing
   `NapeifpInstallationEvidenceDays` (default 90) after disbursement. Subsidy and installation exceptions are held on the subsidy or asset id,
   so they never hold the ESP's loan or their own cure.

**Shared code touched for NAPEIFP** (each additive): `FacilityTrack.Napeifp`; `SwitchProgrammes.Of`; `BookingRoles.TrackLabel`;
`PostingReadiness.Static` refuses grain on NAPEIFP; `PortfolioRepository.GetSourceAttributesAsync` reads the ESP's state and LGA and the
application's asset class; `ServicingPortalTracks.Sends` includes NAPEIFP (updates are raised only while ServicingPortalEventsEnabled is on
for NAPEIFP, to the ESP's own callback if one is ever registered; under N1 none is, so the switch stays off);
`ServicingPortalEventWriter.EnsureFacilityBookedAsync` treats NAPEIFP like CPF; `ProgrammePortalEvents` gives the applicant's participant
type (COOPERATIVE or ESP) and raises the new PROGRAMME_SUBSIDY_CONFIRMED (`RhshfCallbackEventType.ProgrammeSubsidy`, dedup
`PS:{subsidy}:{sequence}`); `ProgrammeFacilityBooking` books on the adapter's own track; `ProgrammeFinancingService` takes a farmer's ESP as
its parent, maps one ESP per accreditation number, lists farmers on a NAPEIFP application, reads the borrower setting per programme, refuses
farmer sub-limits and NAPEIFP policies with other channels, refuses to verify a farmer, and accepts an optional asset on an attribution;
`ProgrammeRepaymentAttribution` accepts the ESP or its farmer (with the asset); `FinancialTransactionTypes` FT-008 may rest on
`ProgrammeSubsidyTreatment`; `ApprovalMatrix.StartingRules` adds its four-stage default; `ServicingPolicyKeys` adds
`NapeifpInstallationEvidenceDays` (90).

**Switches (all seeded OFF; read for programme NAPEIFP):** `NapeifpRepaymentAdapterEnabled` (everything NAPEIFP), `ApprovalEngineEnabled`,
`FacilityBookingMakerChecker` (required to book), `ServicingPortalEventsEnabled` (leave off under N1), and for a subsidy treatment
`PostingOrchestratorEnabled` and `LoanRepaymentEngineEnabled`, with an FT-008 account mapping Finance approved.

## 10. Schema (no migration on lr/cpf or lr/napeifp)

New tables (slice A): `ProgrammeParticipants`, `ProgrammeProductPolicies`, `ProgrammeFinancingApplications`, `ProgrammeMemberAllocations`,
`ProgrammeGuaranteeReferences`, `ProgrammeFacilityMappings`, `ProgrammeIntegrationAudits`, `ProgrammeRepaymentAttributions` (see
`Configurations/Programmes/ProgrammeConfiguration.cs` for every unique index). New tables (slice B), in
`Configurations/Programmes/NapeifpConfiguration.cs`: `ProgrammeAssets` (unique ProgrammeCode + AssetType + SerialNumber; unique
VirtualAccountNumber, nulls many; Version token), `ProgrammeSubsidies` (unique AssetId; Version token), `ProgrammeSubsidyEntries` (unique
SubsidyId + Sequence; unique ReceiptKey, nulls many). Slice B also adds columns to the slice A tables, which are not migrated yet either:
`ProgrammeProductPolicies.SubsidyMaxPercent` decimal(5,2) null and `SubsidyTreatment` varchar(40) not null (`HoldSeparately` for any existing
row), `ProgrammeRepaymentAttributions.AssetId` char(36) null and `AssetReference` varchar(120) null. No column on a pre-LR-019 table
changes; the new enum members (`FacilityTrack.Cpf` and `Napeifp`, the `ServicingExceptionType` members, `RhshfCallbackEventType` members
including `ProgrammeSubsidy` (16 of 20), `ServicingPortalEventFamily.Programme`, `ApprovalActionType.ProgrammeCreditApproval` and
`ProgrammeSubsidyTreatment` (25 of 40)) are stored by name in existing string columns.
