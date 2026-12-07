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
}
