using System.Text.Json;
using CRMS.Application.Programmes;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Booking;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Corrections;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Namp;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Corrections;
using CRMS.Infrastructure.Tests.Posting;
using CRMS.Infrastructure.Tests.Rhshf;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static CRMS.Infrastructure.Tests.Programmes.CpfHarness;

namespace CRMS.Infrastructure.Tests.Programmes;

/// <summary>
/// CRMS-LR-019 slice A: CPF repayments, corrections and attribution through the shared services (ADP-006, ADP-024, CPF-008, DOD-09), the
/// PROGRAMME_* updates and where they go (A19-EVT), and RH-SHF and #1 to #4 unchanged with the adapters wired (ADP-026, ADP-027, DOD-12).
/// </summary>
public class CpfRepaymentAndEventTests
{
    private sealed class CapturingCallback : IRhshfCallbackService
    {
        public List<(string Url, object Payload)> Sent { get; } = [];
        public Task<RhshfCallbackSendResult> SendAsync(string callbackUrl, object payload, CancellationToken ct = default)
        {
            Sent.Add((callbackUrl, payload));
            return Task.FromResult(new RhshfCallbackSendResult(true, 200, null));
        }
    }

    // ── Repayments through the shared services (ADP-006, ADP-024, DOD-09) ────────────────────

    [Fact]
    public async Task ADP_006_DOD_09_a_CPF_cash_repayment_goes_through_the_shared_approval_posting_and_read_back_once()
    {
        var p = await PostingHarness.StartAsync(track: FacilityTrack.Cpf);

        var posted = await p.PostAsync(FinancialTransactionType.CashRepayment, 250_000m, ApprovalActionType.ManualCollectionMatch, "BANK-CPF-1");

        Assert.Equal("CPF-ONION-2027", posted.Programme);
        Assert.Contains(posted.Status, new[] { PostingStatus.Confirmed, PostingStatus.Sent });
        var txn = Assert.Single(p.Sim.TransactionsOf(p.Loan.Id), t => t.Id.ToString() == posted.ExternalTransactionReference);
        Assert.Equal(250_000m, txn.Amount);
        // The same receipt again is the same instruction: nothing reaches core banking twice.
        var again = await p.SubmitAsync(p.Draft(FinancialTransactionType.CashRepayment, 250_000m,
            (posted.ApprovalRequestId!.Value, posted.ApprovalVersion!.Value), "BANK-CPF-1"));
        Assert.Equal(posted.Id, again.Value.Id);
        Assert.Single(p.Sim.TransactionsOf(p.Loan.Id), t => t.Amount == 250_000m);
        // A collection account approved for CPF collects for CPF loans, and for no other programme's.
        Assert.True(SwitchProgrammes.Covers(SwitchProgrammes.Cpf, "CPF-ONION-2027"));
        Assert.False(SwitchProgrammes.Covers(SwitchProgrammes.Rhshf, "CPF-ONION-2027"));
    }

    [Fact]
    public async Task ADP_024_a_CPF_repayment_is_reversed_only_through_the_shared_correction_service()
    {
        var h = await CorrectionHarness.StartAsync(track: FacilityTrack.Cpf);
        var original = await h.CashRepaymentAsync(300_000m, "BANK-CPF-R1");
        var txn = long.Parse(original.ExternalTransactionReference!);

        var asked = await h.ReverseAsync(original, 300_000m);
        Assert.True(asked.IsSuccess, asked.Error);
        var c = await h.ReadAsync(asked.Data!.Id);
        var approval = await h.Approvals.ReadAsync(c.ApprovalRequestId!.Value);
        Assert.Equal((ApprovalActionType.Reversal, "CPF-ONION-2027"), (approval.ActionType, approval.Programme));
        Assert.Equal(4, approval.RequiredStages.Count);
        Assert.False(h.Sim.FindTransaction(txn)!.Reversed);

        c = await h.ApproveAndRunAsync(c.Id);

        Assert.Equal(CorrectionStatus.Completed, c.Status);
        Assert.True(h.Sim.FindTransaction(txn)!.Reversed);
        Assert.Equal(1, h.Sim.FindTransaction(txn)!.UndoCount);
    }

    [Fact]
    public async Task CPF_008_CPF_010_a_repayment_on_the_cooperatives_loan_is_attributed_to_one_member_once_and_moves_no_money()
    {
        var h = new CpfHarness(nameof(CPF_008_CPF_010_a_repayment_on_the_cooperatives_loan_is_attributed_to_one_member_once_and_moves_no_money));
        var app = await h.ReceivedAsync();
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));
        await h.BookingApprovedAsync(mapping.Id);
        Assert.True((await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)))).IsSuccess);
        var facility = Assert.Single(await h.FacilitiesAsync());
        h.Switches.On[FinancialSwitchNames.ServicingReadBackEnabled] = null;

        // A member pays into the cooperative's account; core banking's standing instruction collects it; the CRMS mirrors it.
        h.Sim.Repay(facility.CbsLoanId!.Value, h.Sim.Today, 120_000m, "TELLER-77");
        await h.Read(async db =>
        {
            var servicing = new LoanServicingRepository(db);
            var sync = new LoanServicingSync(h.Cbs(), servicing, h.Writer(db), h.Switches, db,
                new ServicingReadBackSettings { GrainOffsetPaymentTypeId = SimPaymentType.GmpOffset.Id }, NullLogger<LoanServicingSync>.Instance, () => h.Clock.Now);
            return await sync.SyncAsync((await new CreditFacilityRepository(db).GetByIdAsync(facility.Id))!, new ServicingSyncContext(null, "corr-sync", false));
        });
        var repayment = Assert.Single(await h.Read(db => db.LoanFinancialEvents.Where(e => e.FacilityId == facility.Id && e.Amount == 120_000m).ToListAsync()));
        var balanceBefore = h.Sim.FindLoan(facility.CbsLoanId!.Value)!.PrincipalOutstanding;
        var member1 = await h.ParticipantIdAsync(ProgrammeParticipantType.CooperativeMember, Member1);
        var member2 = await h.ParticipantIdAsync(ProgrammeParticipantType.CooperativeMember, Member2);
        var key = repayment.CbsTransactionId.ToString();

        Assert.False((await h.Run(s => s.AttributeRepaymentAsync(facility.Id, ProgrammeRepaymentAttribution.CbsTransaction, key, member1, null, Officer, Name(Officer)))).IsSuccess);
        Assert.False((await h.Run(s => s.AttributeRepaymentAsync(facility.Id, ProgrammeRepaymentAttribution.CbsTransaction, key, member1, null, FcMaker, Name(FcMaker)))).IsSuccess);
        var attributed = await h.Run(s => s.AttributeRepaymentAsync(facility.Id, ProgrammeRepaymentAttribution.CbsTransaction, key, member1,
            "Amina's harvest proceeds", FcMaker, Name(FcMaker)));
        var twice = await h.Run(s => s.AttributeRepaymentAsync(facility.Id, ProgrammeRepaymentAttribution.CbsTransaction, key, member2, "Bala", FcMaker, Name(FcMaker)));
        var notOnLoan = await h.Run(s => s.AttributeRepaymentAsync(facility.Id, ProgrammeRepaymentAttribution.CbsTransaction, "999999", member1, "x", FcMaker, Name(FcMaker)));

        Assert.True(attributed.IsSuccess, attributed.Error);
        Assert.Equal((Member1, 120_000m), (attributed.Data!.MemberId, attributed.Data.Amount));
        Assert.Contains("already attributed", twice.Error);
        Assert.False(notOnLoan.IsSuccess);
        Assert.Single((await h.Run(s => s.AttributionsAsync(facility.Id))).Data!);
        Assert.Equal(balanceBefore, h.Sim.FindLoan(facility.CbsLoanId!.Value)!.PrincipalOutstanding);
    }

    // ── Updates to the programme source (A19-EVT) ─────────────────────────────────────────────

    [Fact]
    public async Task A19_EVT_every_programme_update_is_versioned_idempotent_and_carries_programme_and_participant_type_to_the_cooperatives_callback()
    {
        var h = new CpfHarness(nameof(A19_EVT_every_programme_update_is_versioned_idempotent_and_carries_programme_and_participant_type_to_the_cooperatives_callback));
        h.On(FinancialSwitchNames.ServicingPortalEventsEnabled);
        var app = await h.ReceivedAsync();
        await h.Run(s => s.ReceiveApplicationAsync(AppMessage()));
        await h.ApprovedAsync(app);
        var mapping = Assert.Single(await h.MappingsAsync(app));
        await h.BookingApprovedAsync(mapping.Id);
        Assert.True((await h.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)))).IsSuccess);

        var events = (await h.PortalEventsAsync()).Where(e => e.Family == ServicingPortalEventFamily.Programme).OrderBy(e => e.CreatedAt).ToList();
        var types = events.Select(e => e.EventType).ToList();
        Assert.Equal([RhshfCallbackEventType.ProgrammeApplication, RhshfCallbackEventType.ProgrammeCredit, RhshfCallbackEventType.ProgrammeBooked], types);
        foreach (var e in events)
        {
            var root = JsonDocument.Parse(e.PayloadJson).RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("PROGRAMME", root.GetProperty("family").GetString());
            Assert.Equal("CPF-ONION-2027", root.GetProperty("programme").GetString());
            Assert.Equal("COOPERATIVE", root.GetProperty("participantType").GetString());
            var detail = root.GetProperty("programmeDetail");
            Assert.Equal("CPF-APP-0001", detail.GetProperty("sourceApplicationId").GetString());
            Assert.Equal(CoopId, detail.GetProperty("participantId").GetString());
        }
        var booked = JsonDocument.Parse(events[2].PayloadJson).RootElement;
        Assert.Equal("PROGRAMME_FACILITY_BOOKED", booked.GetProperty("eventType").GetString());
        Assert.Equal(mapping.FacilityReference, booked.GetProperty("programmeDetail").GetProperty("facilityReference").GetString());
        // The application stream counts its own versions; the facility's starts its own.
        Assert.Equal([1, 2], events.Where(e => e.FacilityId == app).Select(e => e.FamilyVersion).ToList());

        // Every stored update is queued once and goes to the cooperative's own callback, never to an RH-SHF case's.
        var callback = new CapturingCallback();
        var attempts = await h.Read(db => db.RhshfCallbackAttempts.Where(a => a.ServicingPortalEventId != null).ToListAsync());
        Assert.Equal(events.Count, attempts.Count(a => events.Any(e => e.Id == a.ServicingPortalEventId)));
        foreach (var a in attempts)
            await h.Read(db => Dispatcher(h, db, callback).ProcessAttemptAsync(a.Id));
        Assert.Equal(attempts.Count, callback.Sent.Count);
        Assert.All(callback.Sent, s => Assert.Equal(Callback, s.Url));
    }

    [Fact]
    public async Task A19_EVT_with_portal_events_off_for_CPF_nothing_is_raised_or_sent()
    {
        var h = new CpfHarness(nameof(A19_EVT_with_portal_events_off_for_CPF_nothing_is_raised_or_sent));
        h.Switches.On[FinancialSwitchNames.ServicingPortalEventsEnabled] = [SwitchProgrammes.Rhshf];
        var app = await h.ReceivedAsync();
        await h.ApprovedAsync(app);

        Assert.Empty((await h.PortalEventsAsync()).Where(e => e.Family == ServicingPortalEventFamily.Programme));
    }

    private static RhshfCallbackDispatcher Dispatcher(CpfHarness h, CRMSDbContext db, CapturingCallback callback) =>
        new(db, new RhshfCreditProfileRepository(db), new RhshfCallbackAttemptRepository(db), new RhshfOfferRepository(db), callback, db,
            new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance, new CreditFacilityRepository(db), h.Switches, h.Registry(db));

    // ── RH-SHF and #1 to #4 unchanged (ADP-026, ADP-027, DOD-12) ─────────────────────────────

    [Fact]
    public async Task ADP_026_DOD_12_with_the_adapters_wired_RHSHF_origins_readiness_and_tracks_are_exactly_as_before()
    {
        var h = new CpfHarness(nameof(ADP_026_DOD_12_with_the_adapters_wired_RHSHF_origins_readiness_and_tracks_are_exactly_as_before));
        await h.SeedAsync();
        var profile = FacilityTestCases.RhshfAtDisbursement();
        await h.Read(async db =>
        {
            db.RhshfCreditProfiles.Add(profile);
            db.RhshfOffers.Add(FacilityTestCases.AcceptedOffer(profile));
            db.LoanProducts.Add(FacilityTestCases.RhshfProduct(77));
            await db.SaveChangesAsync();
            return 0;
        });

        await h.Read(async db =>
        {
            var plain = new FacilityCaseOrigins(new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db), new NampApplicationRepository(db),
                new LoanApplicationRepository(db), new LoanProductRepository(db), new OfferLetterRepository(db));
            var wired = h.Origins(db);
            var before = await plain.BuildAsync(FacilityTrack.Rhshf, profile.Id);
            var after = await wired.BuildAsync(FacilityTrack.Rhshf, profile.Id);
            var described = await h.Registry(db).ForProgramme(profile.ProgrammeCode)!.BuildOriginAsync(profile.Id);
            Assert.Equal(before.Value, after.Value);
            Assert.Equal(before.Value, described.Value);
            Assert.Equal(await plain.RepaymentAccountAsync(FacilityTrack.Rhshf, profile.Id), await wired.RepaymentAccountAsync(FacilityTrack.Rhshf, profile.Id));

            var readinessBefore = await new GetFacilityBookingReadinessHandler(new RhshfCreditProfileRepository(db), new RhshfOfferRepository(db),
                new NampApplicationRepository(db), new LoanApplicationRepository(db), new LoanProductRepository(db), new CreditFacilityRepository(db), h.Switches)
                .Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Rhshf, profile.Id));
            var readinessAfter = await h.Readiness(db).Handle(new GetFacilityBookingReadinessQuery(FacilityTrack.Rhshf, profile.Id));
            Assert.Equal(readinessBefore.Data!.Conditions, readinessAfter.Data!.Conditions);
            return 0;
        });

        // Programme codes and switch scopes as before for every existing programme; CPF and NAPEIFP are families of their own.
        Assert.Equal((SwitchProgrammes.Rhshf, SwitchProgrammes.Namp, SwitchProgrammes.Corporate),
            (SwitchProgrammes.Canonical("RH-SHF-DRY-2026"), SwitchProgrammes.Canonical("namp"), SwitchProgrammes.Canonical("Corporate")));
        Assert.Equal(SwitchProgrammes.Cpf, SwitchProgrammes.Canonical("CPF-ONION-2027"));
        Assert.True(ServicingPortalTracks.Sends(FacilityTrack.Rhshf));
        Assert.False(ServicingPortalTracks.Sends(FacilityTrack.Corporate));
        Assert.False(ServicingPortalTracks.Sends(FacilityTrack.Namp));
        // RH-SHF's update names are unchanged; the programme's are new types, never a change to an old one.
        Assert.Equal("FACILITY_BOOKED", RhshfCallbackEventType.FacilityBooked.ToExternalEventType());
        Assert.Equal("REPAYMENT_CONFIRMED", RhshfCallbackEventType.RepaymentConfirmed.ToExternalEventType());
        Assert.Equal("PROGRAMME_FACILITY_BOOKED", RhshfCallbackEventType.ProgrammeBooked.ToExternalEventType());
    }

    [Fact]
    public async Task ADP_027_an_RHSHF_case_update_from_CRMSQA_1_to_4_still_goes_to_the_cases_own_callback_with_the_adapters_wired()
    {
        var h = new CpfHarness(nameof(ADP_027_an_RHSHF_case_update_from_CRMSQA_1_to_4_still_goes_to_the_cases_own_callback_with_the_adapters_wired));
        await h.SeedAsync();
        var profile = FacilityTestCases.RhshfAtDisbursement();
        var attempt = RhshfCallbackAttempt.CreateFirst(profile.Id, RhshfCallbackEventType.Decided, h.Clock.Now);
        await h.Read(async db =>
        {
            db.RhshfCreditProfiles.Add(profile);
            db.RhshfCallbackAttempts.Add(attempt);
            await db.SaveChangesAsync();
            return 0;
        });
        var callback = new CapturingCallback();

        Assert.True(await h.Read(db => Dispatcher(h, db, callback).ProcessAttemptAsync(attempt.Id)));

        var sent = Assert.Single(callback.Sent);
        Assert.Equal(profile.CallbackUrl, sent.Url);
        var payload = Assert.IsType<CRMS.Application.Rhshf.Webhooks.RhshfWebhookPayload>(sent.Payload);
        Assert.Equal("DECIDED", payload.EventType);
    }
}
