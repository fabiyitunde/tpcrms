using System.Text.Json;
using CRMS.Application.Rhshf.Webhooks;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Events.Handlers;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Rhshf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// FACILITY_BOOKED on the RH-SHF outbox (CRMS-LR-003, CRMSQA#10 and #14), and the loan number on the
/// final outcome: both behind the ServicingPortalEventsEnabled financial switch, which is off unless two
/// people turn it on. The one switch also holds servicing updates in the outbox while it is off.
/// </summary>
public class FacilityPortalEventTests
{
    private static TestSwitches Switches(bool on) =>
        on ? new TestSwitches(FinancialSwitchNames.ServicingPortalEventsEnabled) : new TestSwitches();

    private sealed class CapturingCallback : IRhshfCallbackService
    {
        public List<object> Sent { get; } = [];
        public Task<RhshfCallbackSendResult> SendAsync(string callbackUrl, object payload, CancellationToken ct = default)
        {
            Sent.Add(payload);
            return Task.FromResult(new RhshfCallbackSendResult(true, 200, null));
        }
    }

    private static async Task<(CRMSDbContext Db, RhshfCreditProfile Profile, CreditFacility Facility)> BookedAsync(string name)
    {
        var db = FacilityTestCases.NewDb(name);
        var profile = FacilityTestCases.RhshfDisbursed(9001, "LN-009001");
        db.RhshfCreditProfiles.Add(profile);
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, FacilityTestCases.RhshfAmount, null, null)).Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(
            FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: 9001, CbsLoanAccountNumber: "LN-009001",
            CbsClientId: 555, Principal: FacilityTestCases.RhshfAmount));
        db.CreditFacilities.Add(facility);
        await db.SaveChangesAsync();
        return (db, profile, facility);
    }

    private static FacilityBookedCallbackHandler Handler(CRMSDbContext db, bool on) =>
        new(new RhshfCallbackAttemptRepository(db), Switches(on), new CreditFacilityRepository(db), db,
            NullLogger<FacilityBookedCallbackHandler>.Instance);

    private static RhshfCallbackDispatcher Dispatcher(CRMSDbContext db, CapturingCallback callback, bool on) =>
        new(db, new RhshfCreditProfileRepository(db), new RhshfCallbackAttemptRepository(db), new RhshfOfferRepository(db),
            callback, db, new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance,
            new CreditFacilityRepository(db), Switches(on));

    [Fact]
    public async Task SwitchOff_NothingIsQueued()
    {
        var (db, profile, facility) = await BookedAsync(nameof(SwitchOff_NothingIsQueued));

        await Handler(db, on: false).HandleAsync(new CreditFacilityBookedEvent(facility.Id, FacilityTrack.Rhshf, profile.Id, 1));

        Assert.Empty(await db.RhshfCallbackAttempts.ToListAsync());
    }

    [Fact]
    public async Task SwitchOn_QueuesFacilityBooked_ForRhshfOnly()
    {
        var (db, profile, facility) = await BookedAsync(nameof(SwitchOn_QueuesFacilityBooked_ForRhshfOnly));

        await Handler(db, on: true).HandleAsync(new CreditFacilityBookedEvent(facility.Id, FacilityTrack.Rhshf, profile.Id, 1));
        await Handler(db, on: true).HandleAsync(new CreditFacilityBookedEvent(Guid.NewGuid(), FacilityTrack.Namp, Guid.NewGuid(), 1));

        var queued = Assert.Single(await db.RhshfCallbackAttempts.ToListAsync());
        Assert.Equal(RhshfCallbackEventType.FacilityBooked, queued.EventType);
        Assert.Equal(profile.Id, queued.RhshfCreditProfileId);
    }

    [Fact]
    public async Task FacilityBookedPayload_CarriesTheFacility_WithTheAccountMasked()
    {
        var (db, profile, _) = await BookedAsync(nameof(FacilityBookedPayload_CarriesTheFacility_WithTheAccountMasked));
        db.RhshfCallbackAttempts.Add(RhshfCallbackAttempt.CreateFirst(profile.Id, RhshfCallbackEventType.FacilityBooked, DateTime.UtcNow));
        await db.SaveChangesAsync();
        var callback = new CapturingCallback();

        await Dispatcher(db, callback, on: true).ProcessDueAttemptsAsync();

        var payload = Assert.IsType<RhshfWebhookPayload>(Assert.Single(callback.Sent));
        Assert.Equal("FACILITY_BOOKED", payload.EventType);
        Assert.Equal(1, payload.SchemaVersion);
        var f = payload.Facility!;
        Assert.Equal($"{profile.Reference}-C{profile.CurrentCycleNumber}", f.FacilityReference);
        Assert.Equal("ACTIVE", f.Status);
        Assert.Equal("RH-SHF-DRY-2026", f.Programme);
        Assert.Equal("2026-DRY", f.Season);
        Assert.Equal(profile.FacId.ToString(), f.FacId);
        Assert.Equal(profile.Reference, f.CaseReference);
        Assert.Equal(9001, f.CbsLoanId);
        Assert.Equal("LN-009001", f.LoanAccountNumber);
        Assert.Equal(555, f.CbsClientId);
        Assert.Equal("******6789", f.RepaymentAccountMasked);
        Assert.NotNull(f.BookingDate);
        Assert.NotNull(f.DisbursementDate);
        Assert.Equal(FacilityTestCases.RhshfAmount, f.DrawnPrincipal);

        // The full account number never leaves the CRMS.
        Assert.DoesNotContain("0123456789", JsonSerializer.Serialize(payload));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinalOutcome_CarriesTheLoanNumber_OnlyWhileTheSwitchIsOn(bool on)
    {
        var (db, profile, _) = await BookedAsync($"{nameof(FinalOutcome_CarriesTheLoanNumber_OnlyWhileTheSwitchIsOn)}_{on}");
        db.RhshfCallbackAttempts.Add(RhshfCallbackAttempt.CreateFirst(profile.Id, RhshfCallbackEventType.Decided, DateTime.UtcNow));
        await db.SaveChangesAsync();
        var callback = new CapturingCallback();

        await Dispatcher(db, callback, on).ProcessDueAttemptsAsync();

        var payload = Assert.IsType<RhshfWebhookPayload>(Assert.Single(callback.Sent));
        Assert.Null(payload.Facility);
        Assert.Equal("APPROVED", payload.Decision!.Outcome);
        if (on)
        {
            Assert.Equal("LN-009001", payload.Decision.LoanNumber);
            Assert.NotNull(payload.Decision.DisbursementDate);
        }
        else
        {
            Assert.Null(payload.Decision.LoanNumber);
            Assert.Null(payload.Decision.DisbursementDate);
            Assert.DoesNotContain("loanNumber", JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
    }

    /// <summary>ServicingPortalEventsEnabled on for one programme only, as a scoped switch reads.</summary>
    private sealed class ProgrammeSwitches(string programme) : IFinancialSwitches
    {
        public Task<bool> IsOnAsync(string name, string? p = null, string? product = null, CancellationToken ct = default) =>
            Task.FromResult(name == FinancialSwitchNames.ServicingPortalEventsEnabled && SwitchProgrammes.Canonical(p) == SwitchProgrammes.Canonical(programme));
    }

    [Fact]
    public async Task A_facility_booked_raised_before_its_id_named_the_facility_goes_under_a_switch_on_for_its_programme()
    {
        var (db, profile, facility) = await BookedAsync(nameof(A_facility_booked_raised_before_its_id_named_the_facility_goes_under_a_switch_on_for_its_programme));
        var legacy = RhshfCallbackAttempt.CreateFirst(profile.Id, RhshfCallbackEventType.FacilityBooked, DateTime.UtcNow); // evt_ + a random guid
        db.RhshfCallbackAttempts.Add(legacy);
        await db.SaveChangesAsync();
        Assert.NotNull(legacy.FacilityBookedFacilityId); // looks like a facility id, but names none
        var callback = new CapturingCallback();
        var dispatcher = new RhshfCallbackDispatcher(db, new RhshfCreditProfileRepository(db), new RhshfCallbackAttemptRepository(db),
            new RhshfOfferRepository(db), callback, db, new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance,
            new CreditFacilityRepository(db), new ProgrammeSwitches(facility.Programme!));

        Assert.True(await dispatcher.ProcessAttemptAsync(legacy.Id));

        var payload = Assert.IsType<RhshfWebhookPayload>(Assert.Single(callback.Sent));
        Assert.Equal("FACILITY_BOOKED", payload.EventType);
        Assert.Equal(facility.FacilityReference, payload.Facility!.FacilityReference);
    }

    [Fact]
    public async Task Facility_booked_for_another_facility_of_the_case_is_not_taken_for_this_ones()
    {
        var (db, profile, facility) = await BookedAsync(nameof(Facility_booked_for_another_facility_of_the_case_is_not_taken_for_this_ones));
        var next = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber + 1, FacilityTestCases.RhshfAmount, null, null)).Value;
        db.CreditFacilities.Add(next);
        await db.SaveChangesAsync();
        var repo = new RhshfCallbackAttemptRepository(db);
        var since = DateTime.UtcNow.AddDays(-1);

        // Not yet saved, then saved: either way it names the other facility.
        await repo.AddAsync(RhshfCallbackAttempt.CreateFacilityBooked(profile.Id, next.Id, DateTime.UtcNow));
        Assert.False(await repo.FacilityBookedRaisedAsync(profile.Id, facility.Id, since));
        await db.SaveChangesAsync();
        Assert.False(await repo.FacilityBookedRaisedAsync(profile.Id, facility.Id, since));
        Assert.True(await repo.FacilityBookedRaisedAsync(profile.Id, next.Id, since));

        // One from before the id named a facility still counts for the case.
        await repo.AddAsync(RhshfCallbackAttempt.CreateFirst(profile.Id, RhshfCallbackEventType.FacilityBooked, DateTime.UtcNow));
        Assert.True(await repo.FacilityBookedRaisedAsync(profile.Id, facility.Id, since));
        await db.SaveChangesAsync();
        Assert.True(await repo.FacilityBookedRaisedAsync(profile.Id, facility.Id, since));
    }
}
