using CRMS.Application.Integration;
using CRMS.Application.Rhshf.Webhooks;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Services.Integration;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Corrections;
using CRMS.Infrastructure.Tests.Grain;
using CRMS.Infrastructure.Tests.Historical;
using CRMS.Infrastructure.Tests.Mixed;
using CRMS.Infrastructure.Tests.Posting;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Integration;

/// <summary>
/// CRMS-LR-018 (CRMSQA#22) INT-005 to INT-030 and the L18 rows they carry: canonical identity across the tracks, the lifecycle
/// mapped to the CRMS's real states, and each repayment channel, correction and control proven through the one shared component
/// (one facility register, one mirror and projection, one approval engine, one posting orchestrator, one exception register).
/// Against the CRMS's own components and the core banking simulator over an in-memory database; nothing reaches the sandbox.
/// Rows only core banking or real MySQL can prove are checked again on TEST (INT-027, INT-028: <c>IntegrationRealDbTests</c>).
/// </summary>
public class Lr018IntegrationTests
{
    private static readonly TestClock Clock = new(new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc));

    private static BorrowerPartyLinker Linker(CRMSDbContext db, IFinancialSwitches switches) =>
        new(db, switches, NullLogger<BorrowerPartyLinker>.Instance, Clock);

    private static TestSwitches LinksOn() => new(FinancialSwitchNames.CanonicalBorrowerLinks);

    /// <summary>A second RH-SHF case of a different FAC with the same name and phone as the harness's, booked as its own loan.</summary>
    private static CreditFacility SecondFac(CRMSDbContext db, long cbsLoanId, long cbsClientId, Guid? facId = null)
    {
        var profile = FacilityTestCases.RhshfAtDisbursement();
        if (facId is { } id) FacilityTestCases.Set(profile, nameof(profile.FacId), id);
        profile.RecordDisbursementAttempt(Guid.NewGuid(), FacilityTestCases.RhshfAmount, RhshfDisbursementStatus.Booked, cbsLoanId, $"LN-{cbsLoanId}", null);
        db.RhshfCreditProfiles.Add(profile);
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, FacilityTestCases.RhshfAmount, null, null)).Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: cbsLoanId,
            CbsLoanAccountNumber: $"LN-{cbsLoanId}", CbsClientId: cbsClientId, Principal: FacilityTestCases.RhshfAmount, DisbursedOn: new DateOnly(2026, 9, 1)));
        db.CreditFacilities.Add(facility);
        db.SaveChanges();
        return facility;
    }

    // ── INT-005, L18-IDS: existing identity reused ──────────────────────────────────────────────────

    [Fact]
    public async Task INT_005_and_L18_IDS_the_existing_borrower_identity_is_reused_and_every_identifier_resolves_to_the_one_facility()
    {
        var h = new ServicingReadBackHarness(nameof(INT_005_and_L18_IDS_the_existing_borrower_identity_is_reused_and_every_identifier_resolves_to_the_one_facility));
        var linker = Linker(h.Db, LinksOn());

        Assert.Equal(BorrowerLinkOutcome.Linked, await linker.LinkAsync(h.Facility));
        Assert.Equal(BorrowerLinkOutcome.AlreadyLinked, await linker.LinkAsync(h.Facility));

        var link = Assert.Single(h.Db.BorrowerPartyLinks.ToList());
        Assert.Equal(CanonicalSourceSystems.RhshfPortal, link.SourceSystem);
        Assert.Equal(h.Profile.FacId.ToString("D"), link.ExternalPartyId);
        Assert.Equal(h.Facility.CbsClientId, link.CbsClientId);
        Assert.Equal(FacilityBorrowerType.Fac, link.LegalBorrowerType);
        // Identifiers only: the cross-reference keeps no name, phone, email or address, so it is no second borrower record.
        Assert.DoesNotContain(typeof(BorrowerPartyLink).GetProperties(), p =>
            p.Name.Contains("Name", StringComparison.Ordinal) && p.Name != nameof(BorrowerPartyLink.FirstFacilityReference)
            || p.Name.Contains("Phone") || p.Name.Contains("Email") || p.Name.Contains("Address"));

        var resolver = new CanonicalReferenceResolver(h.Db);
        var identifiers = new (CanonicalIdentifierKind Kind, string Value)[]
        {
            (CanonicalIdentifierKind.FacilityId, h.Facility.Id.ToString()),
            (CanonicalIdentifierKind.FacilityReference, h.Facility.FacilityReference),
            (CanonicalIdentifierKind.CaseReference, h.Profile.Reference),
            (CanonicalIdentifierKind.CreditApplicationId, h.Profile.Id.ToString()),
            (CanonicalIdentifierKind.CbsLoanId, h.Loan.Id.ToString()),
            (CanonicalIdentifierKind.CbsLoanAccountNumber, h.Loan.AccountNo),
            (CanonicalIdentifierKind.CbsClientId, h.Facility.CbsClientId!.Value.ToString()),
            (CanonicalIdentifierKind.ParticipantId, h.Profile.FacId.ToString().ToUpperInvariant()),
            (CanonicalIdentifierKind.PortalSubmissionId, h.Profile.SubmissionId.ToString()),
        };
        foreach (var (kind, value) in identifiers)
        {
            var r = await resolver.ResolveAsync(kind, value);
            var match = Assert.Single(r.Matches);
            Assert.Equal(h.Facility.Id, match.FacilityId);
            Assert.Equal($"{CanonicalSourceSystems.RhshfPortal}:{h.Profile.FacId:D}", match.BorrowerKey);
            Assert.Equal(link.Id, match.BorrowerLinkId);
            Assert.Equal(SwitchProgrammes.Rhshf, match.Programme);
            Assert.Equal("RH-SHF-DRY-2026", match.ProgrammeCode);
            Assert.Equal(h.Profile.SubmissionId, match.PortalSubmissionId);
            Assert.Equal(h.Loan.Id, match.CbsLoanId);
        }
    }

    // ── INT-006, L18-IDS: duplicate borrower mapping prevented ──────────────────────────────────────

    [Fact]
    public async Task INT_006_and_L18_IDS_two_FACs_with_the_same_name_and_phone_are_never_merged_and_a_shared_client_is_raised_not_linked()
    {
        var h = new ServicingReadBackHarness(nameof(INT_006_and_L18_IDS_two_FACs_with_the_same_name_and_phone_are_never_merged_and_a_shared_client_is_raised_not_linked));
        var linker = Linker(h.Db, LinksOn());
        Assert.Equal(BorrowerLinkOutcome.Linked, await linker.LinkAsync(h.Facility));

        // Same company name, same phone, its own FAC id and its own core banking client: a different legal borrower, linked apart.
        var sameNameOwnClient = SecondFac(h.Db, cbsLoanId: 5001, cbsClientId: 9_999);
        Assert.Equal(h.Facility.BorrowerPartyName, sameNameOwnClient.BorrowerPartyName);
        Assert.Equal(BorrowerLinkOutcome.Linked, await linker.LinkAsync(sameNameOwnClient));
        Assert.Equal(2, h.Db.BorrowerPartyLinks.Count());

        // A third FAC booked against the first FAC's core banking client: two legal borrowers would share one identity.
        var sharedClient = SecondFac(h.Db, cbsLoanId: 5002, cbsClientId: h.Facility.CbsClientId!.Value);
        Assert.Equal(BorrowerLinkOutcome.Conflict, await linker.LinkAsync(sharedClient));
        Assert.Equal(BorrowerLinkOutcome.Conflict, await linker.LinkAsync(sharedClient));
        // The first FAC on a second client: one borrower would have two identities.
        var secondClientForFirstFac = SecondFac(h.Db, cbsLoanId: 5003, cbsClientId: 8_888, facId: h.Profile.FacId);
        Assert.Equal(BorrowerLinkOutcome.Conflict, await linker.LinkAsync(secondClientForFirstFac));

        Assert.Equal(2, h.Db.BorrowerPartyLinks.Count());
        var raised = h.Db.ServicingReconciliationExceptions.Where(x => x.ExceptionType == ServicingExceptionType.BorrowerIdentityConflict).ToList();
        Assert.Equal(2, raised.Count);
        Assert.Single(raised, x => x.FacilityId == sharedClient.Id); // raised once, seen again
        Assert.All(raised, x => Assert.Equal(ServicingExceptionStatus.Open, x.Status));
        // A person decides it; the nightly read never clears it (an exception must never hold its own cure).
        Assert.False(ServicingReconciliationRules.ClearsItself(ServicingExceptionType.BorrowerIdentityConflict));

        // Resolving the shared client lists both borrowers separately; nothing is merged.
        var byClient = await new CanonicalReferenceResolver(h.Db).ResolveAsync(CanonicalIdentifierKind.CbsClientId, h.Facility.CbsClientId!.Value.ToString());
        Assert.True(byClient.SpansBorrowers);
        Assert.Equal(2, byClient.Matches.Select(m => m.BorrowerKey).Distinct().Count());

        // There is no way to look a borrower up by a name, phone, email or contact person.
        Assert.DoesNotContain(Enum.GetNames<CanonicalIdentifierKind>(), n =>
            n.Contains("Name") || n.Contains("Phone") || n.Contains("Email") || n.Contains("Contact"));
        Assert.False((await new CanonicalReferenceResolver(h.Db).ResolveAsync(CanonicalIdentifierKind.ParticipantId, h.Facility.BorrowerPartyName)).Found);
    }

    // ── INT-007, INT-008, L18-LIFE: offer is not booked, booked is not drawn ────────────────────────

    [Fact]
    public void INT_007_and_L18_LIFE_every_offer_state_on_every_track_is_an_approved_offer_never_a_booked_facility()
    {
        LogicalCreditStage[] offerOrEarlier =
        [
            LogicalCreditStage.ProgrammeApplication, LogicalCreditStage.CreditApplication, LogicalCreditStage.CreditAssessment,
            LogicalCreditStage.CreditDecision, LogicalCreditStage.ApprovedOffer,
        ];
        Assert.Equal(LogicalCreditStage.ApprovedOffer, CreditLifecycleMap.OfCorporate(LoanApplicationStatus.OfferAccepted));
        Assert.Equal(LogicalCreditStage.ApprovedOffer, CreditLifecycleMap.OfNamp(NampApplicationStatus.OfferAccepted));
        Assert.Equal(LogicalCreditStage.ApprovedOffer, CreditLifecycleMap.OfRhshf(RhshfCaseStatus.UnderReview, RhshfInternalStage.AwaitingOfferAcceptance));
        Assert.Equal(LogicalCreditStage.ApprovedOffer, CreditLifecycleMap.OfRhshf(RhshfCaseStatus.UnderReview, RhshfInternalStage.PreDeploymentVerification));
        // Every state of every track is mapped (a new one fails here until someone places it).
        foreach (var s in Enum.GetValues<LoanApplicationStatus>()) _ = CreditLifecycleMap.OfCorporate(s);
        foreach (var s in Enum.GetValues<NampApplicationStatus>()) _ = CreditLifecycleMap.OfNamp(s);
        foreach (var s in Enum.GetValues<RhshfCaseStatus>())
        {
            _ = CreditLifecycleMap.OfRhshf(s, null);
            foreach (var st in Enum.GetValues<RhshfInternalStage>()) _ = CreditLifecycleMap.OfRhshf(s, st);
        }
        foreach (var s in Enum.GetValues<CreditFacilityStatus>()) _ = CreditLifecycleMap.OfFacility(s, null);
        // Names that say "offer" never map past the offer.
        Assert.All(Enum.GetValues<LoanApplicationStatus>().Where(s => s.ToString().StartsWith("Offer")),
            s => Assert.Contains(CreditLifecycleMap.OfCorporate(s), offerOrEarlier));
        Assert.All(Enum.GetValues<NampApplicationStatus>().Where(s => s.ToString().StartsWith("Offer") && s != NampApplicationStatus.OfferLapsed),
            s => Assert.Contains(CreditLifecycleMap.OfNamp(s), offerOrEarlier));

        // An RH-SHF case whose offer is accepted is told to the portal as OFFER_ACCEPTED, never CREDIT_APPROVED, and has no facility.
        var profile = FacilityTestCases.RhshfAtDisbursement();
        var accepted = RhshfWebhookPayloadBuilder.Build(profile, RhshfCallbackEventType.OfferAccepted, "evt_1", Clock.Now, FacilityTestCases.AcceptedOffer(profile));
        Assert.Equal("OFFER_ACCEPTED", accepted.CreditStatus);
        Assert.Null(accepted.Facility);
        Assert.NotEqual(LogicalCreditStage.ConfirmedDisbursement, CreditLifecycleMap.OfRhshf(profile.Status, profile.InternalStage));
    }

    [Fact]
    public void INT_008_and_L18_LIFE_a_booked_but_undisbursed_facility_has_no_drawn_principal_and_is_still_at_booking()
    {
        var profile = FacilityTestCases.RhshfAtDisbursement();
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, FacilityTestCases.RhshfAmount, null, null)).Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.CreatedNotDisbursed, Guid.NewGuid(), null,
            CbsLoanId: 7001, CbsLoanAccountNumber: "LN-7001", CbsClientId: 70, CoreBankingApproved: true));

        Assert.Equal(CreditFacilityStatus.Booked, facility.Status);
        Assert.Null(facility.DrawnPrincipal);
        Assert.Null(facility.DisbursementDate);
        Assert.Equal(LogicalCreditStage.FacilityBooking, CreditLifecycleMap.OfFacility(facility));

        // Approved for its limit only: not even booked principal until the first confirmed drawdown.
        var limitOnly = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, FacilityTestCases.RhshfAmount, null, null)).Value;
        limitOnly.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.CreatedNotDisbursed, Guid.NewGuid(), null,
            CbsLoanId: 7002, CoreBankingApproved: true, ApprovedLimitOnly: true));
        Assert.Null(limitOnly.BookedPrincipal);
        Assert.Null(limitOnly.DrawnPrincipal);

        // Only core banking's drawn principal moves it on.
        Assert.Equal(LogicalCreditStage.ConfirmedDisbursement, CreditLifecycleMap.OfFacility(CreditFacilityStatus.Active, 1m));
    }

    // ── INT-009, L18-BORROWER: RH-SHF books the right FAC ──────────────────────────────────────────

    [Fact]
    public async Task INT_009_and_L18_BORROWER_an_RH_SHF_facility_is_the_FAC_of_its_case_linked_to_its_application()
    {
        var h = new ServicingReadBackHarness(nameof(INT_009_and_L18_BORROWER_an_RH_SHF_facility_is_the_FAC_of_its_case_linked_to_its_application));

        Assert.Equal(h.Profile.FacId.ToString(), h.Facility.BorrowerPartyId);
        Assert.Equal(FacilityBorrowerType.Fac, h.Facility.BorrowerType);
        Assert.Equal(h.Profile.CompanyName, h.Facility.BorrowerPartyName);
        Assert.Equal(h.Profile.Id, h.Facility.SourceId);
        Assert.Equal(h.Profile.Reference, h.Facility.SourceReference);
        Assert.Equal("RH-SHF-DRY-2026", h.Facility.Programme);
        Assert.Equal("FAC", ServicingPortalVocabulary.ParticipantType(h.Facility.BorrowerType));
        var r = Assert.Single((await new CanonicalReferenceResolver(h.Db).ResolveAsync(CanonicalIdentifierKind.CreditApplicationId, h.Profile.Id.ToString())).Matches);
        Assert.Equal(nameof(FacilityBorrowerType.Fac), r.LegalBorrowerType);
        Assert.Equal(h.Profile.FacId.ToString("D"), r.ParticipantId);
    }

    // ── INT-010, INT-011: the canonical layer for CPF and NAPEIFP borrowers ────────────────────────

    [Fact]
    public void INT_010_and_INT_011_canonical_layer_a_cooperative_its_member_and_an_ESP_are_each_their_own_legal_borrower_and_programme()
    {
        // The borrower types CPF and NAPEIFP book (the cooperative, with member-level booking; the ESP) each speak for themselves to the
        // portal and to the switches. The adapters that book them are CRMS-LR-019's; this is the shared layer they slot into.
        Assert.Equal("COOPERATIVE", ServicingPortalVocabulary.ParticipantType(FacilityBorrowerType.Cooperative));
        Assert.Equal("COOPERATIVE_MEMBER", ServicingPortalVocabulary.ParticipantType(FacilityBorrowerType.CooperativeMember));
        Assert.Equal("ESP", ServicingPortalVocabulary.ParticipantType(FacilityBorrowerType.Esp));
        Assert.Equal("CPF", SwitchProgrammes.Canonical("cpf"));
        Assert.Equal("NAPEIFP", SwitchProgrammes.Canonical("napeifp"));
        Assert.False(FinancialSwitch.ScopesAllow("CPF", null, "NAPEIFP", null));
        Assert.False(FinancialSwitch.ScopesAllow("NAPEIFP", null, "RH-SHF-DRY-2026", null));

        // A member's liability is never inferred from the cooperative: each is its own participant and its own client.
        var coop = BorrowerPartyLink.Create("CPF_PORTAL", "COOP-1", FacilityBorrowerType.Cooperative, 100, "CPF", Guid.NewGuid(), "CPF-1", Clock.Now).Value;
        var member = BorrowerPartyLink.Create("CPF_PORTAL", "MEMBER-1", FacilityBorrowerType.CooperativeMember, 101, "CPF", Guid.NewGuid(), "CPF-2", Clock.Now).Value;
        var esp = BorrowerPartyLink.Create("NAPEIFP_PORTAL", "ESP-1", FacilityBorrowerType.Esp, 200, "NAPEIFP", Guid.NewGuid(), "NAP-1", Clock.Now).Value;
        Assert.NotEqual(coop.ExternalPartyId, member.ExternalPartyId);
        Assert.NotEqual(coop.CbsClientId, member.CbsClientId);
        Assert.Equal(FacilityBorrowerType.Esp, esp.LegalBorrowerType);
    }

    // ── INT-012, L18-BORROWER: GMP offsets reference an existing facility ──────────────────────────

    [Fact]
    public async Task INT_012_and_L18_BORROWER_a_grain_offset_references_the_existing_facility_and_a_receipt_never_creates_a_borrower()
    {
        var h = await GrainHarness.StartAsync();
        int facilities, links;
        await using (var db = h.Ctx()) { facilities = await db.CreditFacilities.CountAsync(); links = await db.BorrowerPartyLinks.CountAsync(); }

        var wrongFac = await h.AnswerAsync(h.Message("GSA-I12-A", fac: "FAC-NOT-ON-THIS-LOAN"));
        Assert.Equal("FACILITY_NOT_FOUND", wrongFac.ReasonCode);
        var ok = await h.AnswerAsync(h.Message("GSA-I12-B", ewr: "EWR-I12"));
        Assert.Equal("RESERVED", ok.Status);

        var reservation = Assert.Single(await h.ReservationsAsync());
        Assert.Equal(h.FacilityId, reservation.FacilityId);
        Assert.Equal(h.FacilityId, (await h.AllocationAsync("GSA-I12-B")).FacilityId);
        await using (var db = h.Ctx())
        {
            Assert.Equal(facilities, await db.CreditFacilities.CountAsync());
            Assert.Equal(links, await db.BorrowerPartyLinks.CountAsync());
        }
    }

    // ── INT-013, INT-014, INT-015, INT-016: one subledger, updated once ────────────────────────────

    [Fact]
    public async Task INT_013_a_cash_repayment_updates_the_one_mirror_and_projection_once_however_often_it_is_read()
    {
        var h = new ServicingReadBackHarness(nameof(INT_013_a_cash_repayment_updates_the_one_mirror_and_projection_once_however_often_it_is_read));
        var tx = h.Repay(400_000m, new DateOnly(2026, 10, 9), SimPaymentType.Cash);

        await h.ReadAsync();
        await h.ReadAsync();
        await h.ReadAsync();

        Assert.Single(h.Events(), e => e.CbsTransactionId == tx.Id && e.Revision == 0);
        Assert.Equal(400_000m, h.Projections()[^1].ConfirmedRepaymentsTotal);
        Assert.Equal(h.Loan.TotalOutstanding, h.Projections()[^1].TotalOutstanding);
        Assert.Single(h.Db.CreditFacilities.ToList());
    }

    [Fact]
    public async Task INT_014_a_grain_repayment_is_one_core_banking_repayment_mirrored_once_even_when_the_portal_sends_it_again()
    {
        var h = await GrainHarness.StartAsync();
        var a = await h.OffsetToCoreBankingAsync("GSA-I14", quantityMt: 4m, perMt: 100_000m);
        var again = await h.AnswerAsync(h.Message("GSA-I14", quantityMt: 4m, perMt: 100_000m));
        await h.M.ReconcileLoanAsync();
        await h.M.ReconcileLoanAsync();

        var tx = Assert.Single(h.CbsRepayments());
        Assert.Equal(SimPaymentType.GmpOffset.Id, tx.PaymentType?.Id);
        Assert.Equal(a.Status, (await h.AllocationAsync("GSA-I14")).Status);
        Assert.NotEqual("REJECTED", again.Outcome);
        await using var db = h.Ctx();
        Assert.Equal(1, await db.LoanFinancialEvents.CountAsync(e => e.CbsTransactionId == tx.Id && e.Revision == 0));
    }

    [Fact]
    public async Task INT_015_cash_and_grain_together_never_settle_more_than_the_loan_owes()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        var cash = decimal.Round(owed * 0.7m, 2);
        var grain = decimal.Round(owed * 0.6m, 2);

        var outcomes = new[]
        {
            await h.ReserveAsync(ReservationChannel.Cash, "BANK-I15", cash),
            await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-I15", grain),
        };
        var ledger = await h.LedgerAsync();
        Assert.Equal(owed, ledger.ActiveTotal);
        Assert.True(ledger.ActiveTotal <= ledger.CapAmount);
        Assert.Equal(cash + grain - owed, outcomes.Sum(o => o.ExcessAmount));

        foreach (var o in outcomes.Where(o => o.Reservation is not null && o.ReservedAmount > 0))
            Assert.True((await h.PostAsync(o.Reservation!)).IsSuccess);
        await h.CoordinateAsync();

        Assert.Equal(0m, h.Owed);
        Assert.NotEqual(SimLoanStatus.Overpaid, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        Assert.Equal(owed, h.P.CbsRepayments().Sum(t => t.Amount));
    }

    [Fact]
    public async Task INT_016_and_DOD_07_a_repayment_seen_again_raises_no_second_event_and_no_second_portal_update()
    {
        var h = new ServicingReadBackHarness(nameof(INT_016_and_DOD_07_a_repayment_seen_again_raises_no_second_event_and_no_second_portal_update));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        var tx = h.Repay(250_000m, new DateOnly(2026, 10, 1), SimPaymentType.Cash);

        await h.ReadAsync();
        await h.ReadAsync();

        Assert.Single(h.Events(), e => e.CbsTransactionId == tx.Id && e.Revision == 0);
        var confirmed = Assert.Single(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        Assert.Single(h.Db.RhshfCallbackAttempts.ToList(), a => a.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        // Every servicing event carries the programme and the participant type (one event type for every programme, L18-EVT).
        using var doc = System.Text.Json.JsonDocument.Parse(confirmed.PayloadJson);
        Assert.Equal("RH-SHF-DRY-2026", doc.RootElement.GetProperty("programme").GetString());
        Assert.Equal("FAC", doc.RootElement.GetProperty("participantType").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    // ── L18-EVT: the canonical events are the existing contracts, one type for every programme ─────

    [Fact]
    public void L18_EVT_each_canonical_event_maps_once_to_an_existing_event_type_and_no_type_is_named_after_a_programme()
    {
        Assert.Equal(Enum.GetValues<CanonicalEconomicEvent>().Order(), CanonicalEventMap.All.Select(m => m.Event).Order());
        foreach (var m in CanonicalEventMap.All)
        {
            if (m.CallbackType is { } type)
            {
                Assert.Equal(CanonicalEventMap.Outbound, m.Direction);
                Assert.Equal(type.ToExternalEventType(), m.ContractEventType);
            }
            else
                Assert.Equal(CanonicalEventMap.Inbound, m.Direction);
            Assert.All(m.Switches, s => Assert.NotNull(FinancialSwitchNames.Find(s)));
            // The #1 to #4 decision and offer events always go; everything the repayment module adds waits for its switch.
            if (m.Event is CanonicalEconomicEvent.CreditDecisionRecorded or CanonicalEconomicEvent.CreditOfferApproved
                or CanonicalEconomicEvent.DisbursementConfirmed or CanonicalEconomicEvent.CreditApplicationSubmitted)
                Assert.Empty(m.Switches);
            else
                Assert.Contains(FinancialSwitchNames.ServicingPortalEventsEnabled, m.Switches);
        }
        string[] programmes = ["RHSHF", "RH_SHF", "NAMP", "CPF", "NAPEIFP", "GMP", "CORPORATE"];
        Assert.DoesNotContain(Enum.GetValues<RhshfCallbackEventType>().Select(t => t.ToExternalEventType()),
            name => programmes.Any(p => name.Contains(p, StringComparison.Ordinal)));
    }

    // ── INT-017: historical onboarding finds the loan, never a second facility ─────────────────────

    [Fact]
    public async Task INT_017_and_DOD_11_historical_onboarding_links_the_existing_core_banking_loan_once_and_never_books_a_second_facility()
    {
        var h = await HistoricalHarness.StartAsync(nameof(INT_017_and_DOD_11_historical_onboarding_links_the_existing_core_banking_loan_once_and_never_books_a_second_facility));
        var loan = h.WetSeasonLoan();
        var writes = h.CbsWrites;

        var (onboarding, first) = await h.OnboardAsync();
        var second = await h.ActivatedAsync(onboarding.Id);
        var rediscovered = await h.DiscoveredAsync();

        Assert.False(first.AlreadyActivated);
        Assert.True(second.AlreadyActivated);
        Assert.Equal(onboarding.Id, rediscovered.Id);
        Assert.Equal(writes, h.CbsWrites); // nothing booked or posted in core banking
        await using var db = h.Ctx();
        Assert.Equal(1, await db.CreditFacilities.CountAsync(x => x.CbsLoanId == loan.Id));
        Assert.Equal(FacilityBookingOutcome.Linked, Assert.Single((await h.FacilityAsync())!.Attempts).Outcome);
    }

    // ── INT-018, DOD-09: one approval engine, no self-approval, no administrator bypass ────────────

    [Fact]
    public async Task INT_018_and_DOD_09_the_maker_cannot_approve_their_own_money_request_and_an_administrator_cannot_either()
    {
        var h = await PostingHarness.StartAsync();
        var request = await h.Approvals.SubmittedAsync(ApprovalActionType.ManualCollectionMatch, 100_000m, h.FacilityId);
        h.Approvals.Roles[ApprovalHarness.Requester] = [Roles.InternalControlMaker];

        var self = await h.Approvals.DecideAsync(request, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Requester);
        var admin = await h.Approvals.DecideAsync(request, ApprovalStage.InternalControlMaker, ApprovalDecisionOutcome.Recommend, ApprovalHarness.Admin);

        Assert.False(self.IsSuccess);
        Assert.False(admin.IsSuccess);
        Assert.Empty(h.PostingCalls());
    }

    // ── INT-019: core banking timeout ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task INT_019_a_core_banking_timeout_is_an_unknown_outcome_settled_by_read_back_and_never_posted_twice()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.TimeoutAfterCommit("repayment");

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, 100_000m, ApprovalActionType.ManualCollectionMatch, "BANK-I19");

        var stored = await h.ReadAsync(i.Id);
        Assert.Equal(PostingAttemptOutcome.Unknown, Assert.Single(stored.Attempts).Outcome);
        Assert.Equal(PostingStatus.Confirmed, stored.Status);
        Assert.Single(h.CbsRepayments());
        Assert.Single(h.PostingCalls());
    }

    // ── INT-020, DOD-08: the GL is core banking's and a difference is an exception ─────────────────

    [Fact]
    public async Task INT_020_and_DOD_08_a_gl_journal_that_does_not_balance_is_raised_in_the_one_register_and_holds_the_posting()
    {
        var h = await PostingHarness.StartAsync();
        h.Sim.UnbalancedJournalNext = 1;

        var i = await h.PostAsync(FinancialTransactionType.CashRepayment, 1_800_000m, ApprovalActionType.ManualCollectionMatch, "BANK-I20");

        Assert.Equal(PostingReconciliationStatus.Hold, (await h.ReadAsync(i.Id)).ReconciliationStatus);
        var x = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.PostingUnbalancedJournal);
        Assert.Equal(ServicingExceptionStatus.Open, x.Status);
        Assert.Equal(h.FacilityId, x.FacilityId);
    }

    // ── INT-021: reversal is an immutable compensation ─────────────────────────────────────────────

    [Fact]
    public async Task INT_021_a_reversal_is_a_compensating_posting_and_the_original_is_kept_as_it_was()
    {
        var h = await CorrectionHarness.StartAsync();
        var original = await h.CashRepaymentAsync(150_000m, "BANK-I21");
        var c = await h.ApproveAndRunAsync((await h.ReverseAsync(original, 150_000m)).Data!.Id);

        var kept = await h.PostingAsync(original.Id);
        Assert.Equal(150_000m, kept.Amount);
        Assert.Equal(original.ExternalTransactionReference, kept.ExternalTransactionReference);
        Assert.Equal(original.Id, c.OriginalInstructionId);
        var reversal = Assert.Single(await h.ReversalPostingsAsync());
        Assert.Equal(long.Parse(original.ExternalTransactionReference!), reversal.ReversesCbsTransactionId);
        var mirror = (await h.MirrorAsync()).Where(e => e.CbsTransactionId == c.RootCbsTransactionId).ToList();
        Assert.Contains(mirror, e => e.Revision == 0 && e.Amount == 150_000m && e.IsReversed);
    }

    // ── INT-023: permissions preserved ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task INT_023_the_existing_roles_decide_and_the_new_back_fill_refuses_anyone_without_them()
    {
        // The switch checkers are what they were; no new user store or role was added for the integration.
        Assert.Equal([Roles.SystemAdmin, Roles.RiskManager], FinancialControlRoles.Checkers);
        var h = await PostingHarness.StartAsync();
        await using var db = h.Ctx();
        var handler = new LinkBorrowerPartiesHandler(Linker(db, LinksOn()), h.Approvals.RoleRepo());

        var officer = await handler.Handle(new LinkBorrowerPartiesCommand(ApprovalHarness.Outsider));
        var risk = await handler.Handle(new LinkBorrowerPartiesCommand(ApprovalHarness.RiskManager));

        Assert.False(officer.IsSuccess);
        Assert.True(risk.IsSuccess, risk.Error);
    }

    // ── INT-024, DOD-12: cross-programme access denied ─────────────────────────────────────────────

    [Fact]
    public async Task INT_024_and_DOD_12_nothing_crosses_programmes_a_posting_a_switch_or_a_link()
    {
        var h = await PostingHarness.StartAsync();
        var approval = await h.ApprovedAsync(ApprovalActionType.GrainOffset, 100_000m, "ALLOC-I24");
        var otherProgramme = await h.SubmitAsync(h.Draft(FinancialTransactionType.GrainOffset, 100_000m, approval, "ALLOC-I24", programme: "NAMP"));
        Assert.True(otherProgramme.IsFailure);
        Assert.Empty(h.PostingCalls());

        // A switch on for RH-SHF is off for every other programme, and for work that names none.
        Assert.True(FinancialSwitch.ScopesAllow("RHSHF", null, "RH-SHF-DRY-2026", null));
        Assert.False(FinancialSwitch.ScopesAllow("RHSHF", null, "NAMP", null));
        Assert.False(FinancialSwitch.ScopesAllow("RHSHF", null, null, null));

        // A switch scoped to another programme links nothing on this one.
        var r = new ServicingReadBackHarness(nameof(INT_024_and_DOD_12_nothing_crosses_programmes_a_posting_a_switch_or_a_link));
        var namp = new ProgrammeSwitches();
        namp.On[FinancialSwitchNames.CanonicalBorrowerLinks] = ["NAMP"];
        Assert.Equal(BorrowerLinkOutcome.SwitchedOff, await Linker(r.Db, namp).LinkAsync(r.Facility));
        Assert.Empty(r.Db.BorrowerPartyLinks.ToList());
    }

    [Fact]
    public async Task INT_024_links_are_kept_per_source_system_the_same_participant_and_client_in_two_systems_are_two_links_never_crossed()
    {
        var h = new ServicingReadBackHarness(nameof(INT_024_links_are_kept_per_source_system_the_same_participant_and_client_in_two_systems_are_two_links_never_crossed));
        var party = h.Facility.BorrowerPartyId!;
        var client = h.Facility.CbsClientId!.Value;

        // A corporate facility (core banking customer numbers) whose participant id and core banking client happen to be the RH-SHF FAC's.
        var corporate = FacilityTestCases.CorporateDisbursed(9101, "LN-9101");
        h.Db.LoanApplications.Add(corporate);
        var other = CreditFacility.Create(FacilityOrigins.ForCorporate(corporate, null)).Value;
        FacilityTestCases.Set(other, nameof(CreditFacility.BorrowerPartyId), party);
        other.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: 9101,
            CbsLoanAccountNumber: "LN-9101", CbsClientId: client, Principal: 25_000_000m, DisbursedOn: new DateOnly(2026, 10, 1)));
        h.Db.CreditFacilities.Add(other);
        await h.Db.SaveChangesAsync();

        var counts = await Linker(h.Db, new ProgrammeSwitches { On = { [FinancialSwitchNames.CanonicalBorrowerLinks] = null } }).LinkAllAsync();

        // Each source system keeps its own link: two rows, no conflict raised, neither facility tied to the other system's link.
        Assert.Equal((2, 0), (counts[BorrowerLinkOutcome.Linked], counts[BorrowerLinkOutcome.Conflict]));
        var links = h.Db.BorrowerPartyLinks.AsNoTracking().ToList();
        Assert.Equal(2, links.Count);
        Assert.Equal([CanonicalSourceSystems.CoreBankingCustomer, CanonicalSourceSystems.RhshfPortal], links.Select(l => l.SourceSystem).Order().ToArray());
        Assert.All(links, l => Assert.Equal(client, l.CbsClientId));
        Assert.Equal(h.Facility.FacilityReference, links.Single(l => l.SourceSystem == CanonicalSourceSystems.RhshfPortal).FirstFacilityReference);
        Assert.Equal(other.FacilityReference, links.Single(l => l.SourceSystem == CanonicalSourceSystems.CoreBankingCustomer).FirstFacilityReference);
        Assert.DoesNotContain(h.Db.ServicingReconciliationExceptions.ToList(), x => x.ExceptionType == ServicingExceptionType.BorrowerIdentityConflict);

        // Resolved by participant id, the two are reported as two borrowers, never merged into one.
        var byParty = await new CanonicalReferenceResolver(h.Db).ResolveAsync(CanonicalIdentifierKind.ParticipantId, party);
        Assert.Equal(2, byParty.Matches.Count);
        Assert.True(byParty.SpansBorrowers);
        Assert.Equal(2, byParty.Matches.Select(m => m.BorrowerKey).Distinct().Count());
    }

    private static CreditFacility CorporateFacility(CRMSDbContext db, long loanId, long clientId, bool retail = false)
    {
        var app = FacilityTestCases.CorporateDisbursed(loanId, $"LN-{loanId}");
        if (retail) FacilityTestCases.Set(app, nameof(app.Type), LoanApplicationType.Retail);
        db.LoanApplications.Add(app);
        var f = CreditFacility.Create(FacilityOrigins.ForCorporate(app, null)).Value;
        f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: loanId,
            CbsLoanAccountNumber: $"LN-{loanId}", CbsClientId: clientId, Principal: 25_000_000m, DisbursedOn: new DateOnly(2026, 10, 1)));
        db.CreditFacilities.Add(f);
        db.SaveChanges();
        return f;
    }

    [Fact]
    public async Task INT_006_a_borrower_type_that_differs_for_the_same_borrower_and_client_is_raised_without_holding_money_and_a_real_conflict_holds()
    {
        var h = new ServicingReadBackHarness(nameof(INT_006_a_borrower_type_that_differs_for_the_same_borrower_and_client_is_raised_without_holding_money_and_a_real_conflict_holds));
        var linker = Linker(h.Db, new ProgrammeSwitches { On = { [FinancialSwitchNames.CanonicalBorrowerLinks] = null } });
        var corporate = CorporateFacility(h.Db, 9201, 9300);
        Assert.Equal(BorrowerLinkOutcome.Linked, await linker.LinkAsync(corporate));

        // The same customer number and client, on a retail application: one borrower labelled two ways.
        var retail = CorporateFacility(h.Db, 9202, 9300, retail: true);
        Assert.Equal(FacilityBorrowerType.Individual, retail.BorrowerType);
        Assert.Equal(BorrowerLinkOutcome.Conflict, await linker.LinkAsync(retail));
        var label = Assert.Single(h.Db.ServicingReconciliationExceptions.Where(x => x.FacilityId == retail.Id).ToList());
        Assert.Equal(ServicingExceptionType.BorrowerTypeDiffers, label.ExceptionType);
        Assert.False(ServicingReconciliationRules.HoldsMoney(label.ExceptionType));

        // The same customer number on another client: two identities for one borrower, which does hold its money.
        var otherClient = CorporateFacility(h.Db, 9203, 9301);
        Assert.Equal(BorrowerLinkOutcome.Conflict, await linker.LinkAsync(otherClient));
        var conflict = Assert.Single(h.Db.ServicingReconciliationExceptions.Where(x => x.FacilityId == otherClient.Id).ToList());
        Assert.Equal(ServicingExceptionType.BorrowerIdentityConflict, conflict.ExceptionType);
        Assert.True(ServicingReconciliationRules.HoldsMoney(conflict.ExceptionType));
        Assert.Single(h.Db.BorrowerPartyLinks.AsNoTracking().ToList());
    }

    [Fact]
    public async Task INT_024_a_canonical_reference_is_resolved_only_for_the_servicing_controls_and_answers_the_account_number_masked()
    {
        var r = new ServicingReadBackHarness(nameof(INT_024_a_canonical_reference_is_resolved_only_for_the_servicing_controls_and_answers_the_account_number_masked));
        var approvals = new ApprovalHarness(nameof(INT_024_a_canonical_reference_is_resolved_only_for_the_servicing_controls_and_answers_the_account_number_masked) + "-roles");
        var billing = Guid.NewGuid();
        approvals.Roles[billing] = [Roles.BillingManager];
        var handler = new ResolveCanonicalReferenceHandler(new CanonicalReferenceResolver(r.Db), approvals.RoleRepo());
        var query = (Guid who) => new ResolveCanonicalReferenceQuery(CanonicalIdentifierKind.CbsLoanId, r.Loan.Id.ToString(), who);

        // Someone signed in but outside servicing (a NAMP loan officer, the vendor's billing manager, a user with no role) is refused.
        foreach (var who in new[] { ApprovalHarness.Outsider, billing, Guid.NewGuid() })
        {
            var refused = await handler.Handle(query(who));
            Assert.False(refused.IsSuccess);
            Assert.Equal(ResolveCanonicalReferenceHandler.NotPermitted, refused.Error);
        }

        // Internal Control, Financial Control, the risk manager and the auditor resolve it; the loan account number comes back masked.
        foreach (var who in new[] { ApprovalHarness.IcMaker, ApprovalHarness.FcChecker, ApprovalHarness.RiskManager, ApprovalHarness.Auditor })
        {
            var found = await handler.Handle(query(who));
            Assert.True(found.IsSuccess, found.Error);
            var m = Assert.Single(found.Data!.Matches);
            Assert.Equal(CreditFacility.Mask(r.Loan.AccountNo), m.CbsLoanAccountNumber);
            Assert.NotEqual(r.Loan.AccountNo, m.CbsLoanAccountNumber);
        }
    }

    // ── INT-025 (CRMS half beyond the contract tests): the new switch off is the legacy behaviour ──

    [Fact]
    public async Task INT_025_with_canonical_links_off_nothing_is_written_and_the_nightly_run_is_unchanged()
    {
        var h = new ServicingReadBackHarness(nameof(INT_025_with_canonical_links_off_nothing_is_written_and_the_nightly_run_is_unchanged));
        var linker = Linker(h.Db, h.Switches);

        Assert.Equal(BorrowerLinkOutcome.SwitchedOff, await linker.LinkAsync(h.Facility));
        var counts = await linker.LinkAllAsync();
        Assert.Equal(1, counts[BorrowerLinkOutcome.SwitchedOff]);

        var job = new ServicingReconciliationJob(h.Repo, new Persistence.Repositories.Servicing.CreditFacilityRepository(h.Db), h.Sync(), h.Switches, h.Db,
            NullLogger<ServicingReconciliationJob>.Instance, linker: linker);
        await job.RunAsync(ServicingReconciliationTrigger.Manual, null, "test");

        Assert.Empty(h.Db.BorrowerPartyLinks.ToList());
        Assert.DoesNotContain(h.Db.ServicingReconciliationExceptions.ToList(), x => x.ExceptionType == ServicingExceptionType.BorrowerIdentityConflict);
    }

    /// <summary>Counts how often a facility's own switch is read.</summary>
    private sealed class CountingSwitches(bool onAnywhere) : IFinancialSwitches
    {
        public int PerFacilityReads { get; private set; }

        public Task<bool> IsOnAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default)
        {
            PerFacilityReads++;
            return Task.FromResult(onAnywhere && name == FinancialSwitchNames.CanonicalBorrowerLinks);
        }

        public Task<bool> IsOnAnywhereAsync(string name, CancellationToken ct = default) => Task.FromResult(onAnywhere);
    }

    [Fact]
    public async Task INT_025_the_link_run_reads_the_switch_once_up_front_and_the_facilities_in_one_read()
    {
        var h = new ServicingReadBackHarness(nameof(INT_025_the_link_run_reads_the_switch_once_up_front_and_the_facilities_in_one_read));
        SecondFac(h.Db, 7001, 8001);
        SecondFac(h.Db, 7002, 8002);

        // Off for every programme (the usual state): one count, no facility read one by one, nothing written.
        var off = new CountingSwitches(onAnywhere: false);
        var counts = await Linker(h.Db, off).LinkAllAsync();
        Assert.Equal(3, counts[BorrowerLinkOutcome.SwitchedOff]);
        Assert.Equal(0, off.PerFacilityReads);
        Assert.Empty(h.Db.BorrowerPartyLinks.ToList());

        // On: the switch is read once per programme and product (all three are RH-SHF dry-season), and every borrower is linked.
        var on = new CountingSwitches(onAnywhere: true);
        counts = await Linker(h.Db, on).LinkAllAsync();
        Assert.Equal(3, counts[BorrowerLinkOutcome.Linked]);
        Assert.Equal(1, on.PerFacilityReads);
        Assert.Equal(3, h.Db.BorrowerPartyLinks.Count());
    }

    // ── INT-026, L18-SWITCH: a pilot is scoped and needs two people ────────────────────────────────

    [Fact]
    public async Task INT_026_and_L18_SWITCH_a_pilot_switch_applies_only_to_its_environment_programme_and_product_and_two_people_turn_it_on()
    {
        var def = FinancialSwitchNames.Find(FinancialSwitchNames.CanonicalBorrowerLinks)!;
        var sw = FinancialSwitch.Register(def.Name, def.Description, def.DeactivationProcedure);
        var maker = Guid.NewGuid();
        var checker = Guid.NewGuid();

        Assert.True(sw.RequestChange(true, "UAT", "RH-SHF", "RHSHF-DRY", "BOA-PILOT-1", "Pilot on RH-SHF dry season", maker, "Maker",
            [Roles.RiskManager]).IsSuccess);
        Assert.False(sw.Approve(maker, "Maker", [Roles.RiskManager]).IsSuccess); // never the same person
        Assert.False(sw.Approve(checker, "Officer", [Roles.LoanOfficer]).IsSuccess); // never without the authority
        Assert.True(sw.Approve(checker, "Checker", [Roles.SystemAdmin]).IsSuccess);

        Assert.True(sw.AppliesTo("UAT", "RH-SHF-DRY-2026", "RHSHF-DRY"));
        Assert.False(sw.AppliesTo("Production", "RH-SHF-DRY-2026", "RHSHF-DRY"));
        Assert.False(sw.AppliesTo("UAT", "NAMP", "RHSHF-DRY"));
        Assert.False(sw.AppliesTo("UAT", "RH-SHF-DRY-2026", "OTHER-PRODUCT"));
        Assert.False(sw.AppliesTo("UAT", null, null));

        // The linker reads it per facility: in the pilot's programme the borrower is linked.
        var h = new ServicingReadBackHarness(nameof(INT_026_and_L18_SWITCH_a_pilot_switch_applies_only_to_its_environment_programme_and_product_and_two_people_turn_it_on));
        var pilot = new ProgrammeSwitches();
        pilot.On[FinancialSwitchNames.CanonicalBorrowerLinks] = ["RHSHF"];
        Assert.Equal(BorrowerLinkOutcome.Linked, await Linker(h.Db, pilot).LinkAsync(h.Facility));
    }

    // ── INT-027: a restart is safe ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task INT_027_a_restarted_link_run_finds_what_the_first_run_linked_and_writes_nothing_twice()
    {
        var h = new ServicingReadBackHarness(nameof(INT_027_a_restarted_link_run_finds_what_the_first_run_linked_and_writes_nothing_twice));
        var first = await Linker(h.Db, LinksOn()).LinkAllAsync();
        // The process restarts: a new linker, the same database.
        var second = await Linker(h.Db, LinksOn()).LinkAllAsync();

        Assert.Equal(1, first[BorrowerLinkOutcome.Linked]);
        Assert.Equal(1, second[BorrowerLinkOutcome.AlreadyLinked]);
        Assert.Single(h.Db.BorrowerPartyLinks.ToList());
    }

    // ── INT-029: replay gives the same projection ──────────────────────────────────────────────────

    [Fact]
    public async Task INT_029_replaying_the_stored_events_gives_the_same_projection_and_the_same_canonical_answer()
    {
        var h = new ServicingReadBackHarness(nameof(INT_029_replaying_the_stored_events_gives_the_same_projection_and_the_same_canonical_answer));
        h.Repay(300_000m, new DateOnly(2026, 10, 1), SimPaymentType.Cash);
        h.Repay(700_000m, new DateOnly(2026, 10, 15), SimPaymentType.Cash);
        await h.ReadAsync();
        var latest = h.Projections()[^1];
        var events = h.Events();

        var once = ProjectionReplay.Rebuild(latest, events, 0);
        var twice = ProjectionReplay.Rebuild(latest, events, 0);

        Assert.Equal(once, twice);
        Assert.True(latest.SameAs(once.Figures, once.Status, 0));
        var resolver = new CanonicalReferenceResolver(h.Db);
        var a = await resolver.ResolveAsync(CanonicalIdentifierKind.CbsLoanId, h.Loan.Id.ToString());
        var b = await resolver.ResolveAsync(CanonicalIdentifierKind.CbsLoanId, h.Loan.Id.ToString());
        Assert.Equal(a.Matches.Single(), b.Matches.Single());
    }

    // ── INT-030: the full trail can be rebuilt from any identifier ────────────────────────────────

    [Fact]
    public async Task INT_030_from_one_transaction_the_whole_trail_is_traced_case_facility_borrower_booking_mirror_projection_and_portal_update()
    {
        var h = new ServicingReadBackHarness(nameof(INT_030_from_one_transaction_the_whole_trail_is_traced_case_facility_borrower_booking_mirror_projection_and_portal_update));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        var tx = h.Repay(500_000m, new DateOnly(2026, 10, 1), SimPaymentType.Cash);
        await h.ReadAsync();
        await Linker(h.Db, LinksOn()).LinkAsync(h.Facility);
        var mirrored = Assert.Single(h.Events(), e => e.CbsTransactionId == tx.Id);

        var trail = Assert.Single((await new CanonicalReferenceResolver(h.Db).ResolveAsync(CanonicalIdentifierKind.FinancialEventId, mirrored.Id.ToString())).Matches);
        Assert.Equal(nameof(LogicalCreditStage.RepaymentProcessing), trail.LifecycleStage);

        // Case and borrower.
        Assert.Equal(h.Profile.Reference, trail.CaseReference);
        var link = Assert.Single(h.Db.BorrowerPartyLinks.Where(l => l.Id == trail.BorrowerLinkId).ToList());
        Assert.Equal(trail.FacilityId, link.FirstFacilityId);
        // Booking, with who and when.
        var facility = h.Db.CreditFacilities.Include(f => f.Attempts).Single(f => f.Id == trail.FacilityId);
        Assert.NotEmpty(facility.Attempts);
        Assert.All(facility.Attempts, a => Assert.NotEqual(default, a.AttemptedAt));
        // Mirror and projection, by core banking's own transaction id.
        Assert.Contains(h.Projections(), p => p.FacilityId == trail.FacilityId && p.LastCbsTransactionId >= tx.Id);
        // The portal update names the same facility, case and transaction.
        var update = Assert.Single(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        Assert.Equal(trail.FacilityId, update.FacilityId);
        Assert.Contains(tx.Id.ToString(), update.PayloadJson);
        Assert.Contains(trail.CaseReference, update.PayloadJson);
    }
}
