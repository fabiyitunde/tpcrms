# CRMS-LR-019: the programme financing adapter contract (CPF built, NAPEIFP next)

This is the contract every programme adapter implements, how CPF (slice A) implements it, and what the NAPEIFP builder (slice B) has to
add. Read it with the LR-019 section of `traceability.md`.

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
| `ServicingPortalEventWriter` | `ServicingPortalTracks.Sends(track)`; a CPF facility's first update is PROGRAMME_FACILITY_BOOKED (stored), never the case-status FACILITY_BOOKED. |
| `LoanServicingSync`, `ScheduleVersionRecorder`, `FinancialPostingOrchestrator.TellPortalAsync`, `FacilityBookingEvents` | `ServicingPortalTracks.Sends(track)` instead of `== Rhshf`. |
| `PostingReadiness.Static` | Grain refused on `FacilityTrack.Cpf` (ADP-021). Add the same line for NAPEIFP. |
| `PortfolioRepository.GetSourceAttributesAsync` | `FacilityTrack.Cpf` reads state/LGA from the borrower and crop/season from the application. Add a case for NAPEIFP. |
| `SwitchProgrammes` | `Cpf = "CPF"`, `Napeifp = "NAPEIFP"` canonical families (any `CPF-…` / `NAPEIFP-…` code falls under them); `Of(FacilityTrack.Cpf)`. Add `FacilityTrack.Napeifp => Napeifp`. |
| `BookingRoles.TrackLabel` | `Cpf => "CPF"`. Add NAPEIFP. Maker role is DisbursementOfficer for both. |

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

Every envelope carries `programme`, `participantType` and the `programmeDetail` block (`PortalProgrammePayload`: every canonical id of §8).
Repayment, balance, schedule and settlement updates for a CPF facility are the existing servicing types, now raised for CPF too.

## 8. Exceptions (A19-EXC)

New `ServicingExceptionType` members, all in the one register, none cleared by the nightly read (`ServicingReconciliationRules.IsProgrammeCheck`):
`ProgrammeParticipantMissing`, `ProgrammeWrongBorrowerType`, `ProgrammeDuplicateMapping`, `ProgrammePolicyMissing`,
`ProgrammePolicyUnapproved`, `ProgrammeWrongProgramme`, `ProgrammeInvalidChannel`, `ProgrammeUnverifiedSubsidy`,
`ProgrammeMissingInstallationEvidence`, `ProgrammeFacilityMismatch`, `ProgrammeCbsMismatch`. Intake refusals answer the sender and are
audited; a resend that changes a version's content opens `ProgrammeDuplicateMapping` on the **application id** (which no facility has) and
holds that application's booking until two people resolve it. A mismatch found after booking is held on the facility.

## 9. Adding NAPEIFP (slice B) — checklist

Defaults: the ESP is the legal borrower (`NapeifpBorrower` = `Esp`); N1 = ESPs and farmers do **not** use the portal, so NAPEIFP has no
portal events (`Identity.PortalEvents = false`) and its intake is staff-side (or a separate partner endpoint if BOA decides otherwise).

1. `FacilityTrack.Napeifp` (add, never rename) and `SwitchProgrammes.Of(FacilityTrack.Napeifp) => Napeifp`; `BookingRoles.TrackLabel`.
2. `NapeifpFinancingAdapter : IProgrammeFinancingAdapter` with `AdapterType = ProgrammeAdapterType.Napeifp`, `Track = Napeifp`,
   `SwitchName = NapeifpRepaymentAdapterEnabled`, `ApplicantTypes = [Esp]`, `LegalBorrowerTypes = [Esp]`, `RoutesThroughAdapter = true`.
   `LegalBorrowerType`: ESP → `FacilityBorrowerType.Esp`; `Farmer` → always refused (ADP-009, NAP-003).
3. Register it in `DependencyInjection.cs` beside CPF's (`services.AddScoped<IProgrammeFinancingAdapter, NapeifpFinancingAdapter>()`).
4. Participants: ESP (registration = accreditation number, NAP-001) and Farmer (parent = the ESP; eligibility and lease-to-own kept, never a
   borrower). `ProgrammeParticipant` already allows both; the service's member logic is CPF's: generalise "member of the applicant" to
   "child participant of the applicant" where you need farmer lists.
5. `ProgrammeBorrowerModel` for NAPEIFP is effectively the cooperative-style single borrower (the ESP): reuse `Cooperative` semantics in
   `MapApproved` (one mapping, the ESP, the whole amount) or add a member `Esp` to the enum (add only).
6. New records (additive): asset references (solar kit, e-tricycle, other: NAP-004, ADP-010, ADP-011), installation evidence references
   (NAP-009), and the subsidy track (NAP-SUBSIDY: gross cost, entitlement, conditions, KPI completion, claim, confirmed receipt, principal
   treatment, each separately; approval is never cash; no principal reduction without an approved rule: NAP-008, ADP-012, ADP-013). A
   confirmed receipt that changes principal must go through the LR-012 engine (an `Adjustment`/`Reversal`-style approval) and the posting
   orchestrator, never a direct write.
7. Channels: `BANK_TRANSFER`, `VIRTUAL_ACCOUNT`. A virtual account is a `CashCollectionAccount` of kind virtual with `Programme = NAPEIFP`
   and `FacilityId` = the ESP facility (ADP-014); attribute farmer collections with `ProgrammeRepaymentAttribution` (extend its member check
   to farmers of the ESP).
8. `PostingReadiness.Static`: add the grain refusal line for `FacilityTrack.Napeifp`; `PortfolioRepository`: add a source-attribute case.
9. `ServicingPortalTracks.Sends` stays RH-SHF + CPF unless N1 changes.
10. The approval action `ProgrammeCreditApproval` and the booking action `FacilityBooking` are shared; nothing new is needed in the matrix
    unless BOA sets NAPEIFP-specific rules (a rule with programme `NAPEIFP`).
11. Exceptions `ProgrammeUnverifiedSubsidy` and `ProgrammeMissingInstallationEvidence` already exist for you.
12. Tests: copy `tests/CRMS.Infrastructure.Tests/Programmes/CpfHarness.cs`; name tests after ADP-008 to ADP-014 and NAP-*. The registry test
    `A19_IFACE_DOD_02_…` asserts `ForProgramme(NAPEIFP)` is null today: update it when you register the adapter.

## 10. Schema (no migration in this branch)

New tables: `ProgrammeParticipants`, `ProgrammeProductPolicies`, `ProgrammeFinancingApplications`, `ProgrammeMemberAllocations`,
`ProgrammeGuaranteeReferences`, `ProgrammeFacilityMappings`, `ProgrammeIntegrationAudits`, `ProgrammeRepaymentAttributions` (see
`Configurations/Programmes/ProgrammeConfiguration.cs` for every unique index). No column on an existing table changes; the new enum members
(`FacilityTrack.Cpf`, the `ServicingExceptionType`, `RhshfCallbackEventType`, `ServicingPortalEventFamily.Programme` and
`ApprovalActionType.ProgrammeCreditApproval`) are stored by name in existing string columns. Check the existing columns' lengths hold the
new names (`RhshfCallbackAttempts.EventType` is 20: `ProgrammeApplication` is exactly 20).
