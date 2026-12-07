using CRMS.Application.PartyExposure;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.PartyExposure;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// The facility record as the booking paths keep it (CRMS-LR-003 FR-003, FR-011, FR-015): one per case
/// and cycle however often a booking is repeated, held by unique indexes in the database, and never
/// written onto another case's facility.
/// </summary>
public class CreditFacilityRecordingTests
{
    private static readonly Guid Officer = Guid.NewGuid();

    private static FacilityBookingRecorder Recorder(CRMSDbContext db, IPartyExposureService? exposure = null, bool exposureCheckOn = true) =>
        new(new CreditFacilityRepository(db), db, NullLogger<FacilityBookingRecorder>.Instance, exposure, switches:
            exposureCheckOn ? new TestSwitches(FinancialSwitchNames.FacilityExposureCheckAtBooking) : new TestSwitches());

    private static CreditFacilityOrigin Origin(Guid? sourceId = null, string reference = "RHSHF-2026-0001-C1") => new(
        FacilityTrack.Rhshf, sourceId ?? Guid.NewGuid(), 1, reference, "RHSHF-2026-0001", "Alliedsoft Limited",
        Guid.NewGuid().ToString(), FacilityBorrowerType.Fac, "RH-SHF-DRY-2026", "2026-DRY", null, null,
        null, 77, null, "NGN", 51_500_000m, 51_500_000m, "0123456789");

    private static FineractBookingResult Disbursed(bool resumed = false) =>
        new(9001, "LN-009001", true, true, true, "Active", Resumed: resumed);

    [Fact]
    public async Task RepeatedBooking_FindsTheSameFacility_AddsAnAttempt_NeverASecondFacility()
    {
        // Each attempt in its own context, as each officer's click is.
        var options = new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase($"Facility_repeat_{Guid.NewGuid()}").Options;
        var origin = Origin();

        CreditFacility? first, second, third;
        await using (var db = new CRMSDbContext(options))
            first = await Recorder(db).RecordAsync(origin,
                FacilityBookingAttemptFactory.FromBooking(new FineractBookingResult(9001, "", true, false, false, "Submitted",
                    OutcomeUnconfirmed: true), 51_500_000m, Officer, null));
        await using (var db = new CRMSDbContext(options))
            second = await Recorder(db).RecordAsync(origin,
                FacilityBookingAttemptFactory.FromBooking(Disbursed(resumed: true), 51_500_000m, Officer, null, cbsClientId: 555));
        await using (var db = new CRMSDbContext(options))
            third = await Recorder(db).RecordAsync(origin,
                FacilityBookingAttemptFactory.FromBooking(Disbursed(resumed: true), 51_500_000m, Officer, null));

        Assert.NotNull(first);
        Assert.Equal(first!.Id, second!.Id);
        Assert.Equal(first.Id, third!.Id);

        await using var read = new CRMSDbContext(options);
        var stored = await read.CreditFacilities.Include(f => f.Attempts).SingleAsync();
        Assert.Equal(CreditFacilityStatus.Active, stored.Status);
        Assert.Equal(9001, stored.CbsLoanId);
        Assert.Equal(555, stored.CbsClientId);
        Assert.Equal(
            [FacilityBookingOutcome.OutcomeUnconfirmed, FacilityBookingOutcome.Disbursed, FacilityBookingOutcome.Disbursed],
            stored.Attempts.OrderBy(a => a.AttemptNumber).Select(a => a.Outcome));
    }

    [Fact]
    public async Task AReferenceHeldByAnotherCase_IsNotWrittenOver()
    {
        var db = FacilityTestCases.NewDb(nameof(AReferenceHeldByAnotherCase_IsNotWrittenOver));
        await Recorder(db).RecordAsync(Origin(), FacilityBookingAttemptFactory.FromBooking(Disbursed(), 51_500_000m, Officer, null));

        var other = await Recorder(db).RecordAsync(Origin(sourceId: Guid.NewGuid()),
            FacilityBookingAttemptFactory.FromFailure("x", Officer, null));

        Assert.Null(other);
        var stored = await db.CreditFacilities.Include(f => f.Attempts).SingleAsync();
        Assert.Single(stored.Attempts);
    }

    [Fact]
    public async Task AFailedBooking_IsRecordedAsBookingFailed_AndARetryResumesTheSameFacility()
    {
        var db = FacilityTestCases.NewDb(nameof(AFailedBooking_IsRecordedAsBookingFailed_AndARetryResumesTheSameFacility));
        var origin = Origin();

        var failed = await Recorder(db).RecordAsync(origin, FacilityBookingAttemptFactory.FromFailure("Core Banking unavailable", Officer, null));
        Assert.Equal(CreditFacilityStatus.BookingFailed, failed!.Status);

        var booked = await Recorder(db).RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(Disbursed(), 51_500_000m, Officer, null));
        Assert.Equal(failed.Id, booked!.Id);
        Assert.Equal(CreditFacilityStatus.Active, booked.Status);
    }

    [Fact]
    public async Task ExposureFindings_AreRecordedOnTheAttempt()
    {
        var db = FacilityTestCases.NewDb(nameof(ExposureFindings_AreRecordedOnTheAttempt));
        var origin = Origin();
        var exposure = new FakeExposure(Response(
            Relationship(RelationshipTypes.Borrower, "RHSHF-2026-0001", FacilityStatuses.InProcess),   // this case
            Relationship(RelationshipTypes.Borrower, "NAMP-2026-0009", FacilityStatuses.Active),
            Relationship(RelationshipTypes.Guarantor, "CORP-2026-0004", FacilityStatuses.Active),
            Relationship(RelationshipTypes.Borrower, "CORP-2025-0001", FacilityStatuses.Closed)));
        var recorder = Recorder(db, exposure);

        var found = await recorder.CheckExposureAsync(origin, new FacilityBorrowerIdentifiers(null, null, ["0123456789"]), Officer);
        var facility = await recorder.RecordAsync(origin,
            FacilityBookingAttemptFactory.FromBooking(Disbursed(), 51_500_000m, Officer, found));

        Assert.Equal(1, found!.OtherBorrowerFacilities);
        Assert.Equal(1, found.OtherRelationships);
        var attempt = facility!.Attempts.Single();
        Assert.Equal(MatchStatuses.Match, attempt.ExposureMatchStatus);
        Assert.Equal(1, attempt.ExposureOtherBorrowerFacilities);
        Assert.Equal(1, attempt.ExposureOtherRelationships);
        Assert.Equal(2_000_000m, attempt.ExposureActiveDirectOutstanding);
        Assert.Equal(FacilityBookingRecorder.ExposurePurpose, exposure.Logged!.Purpose);
        Assert.Equal(["0123456789"], exposure.LastQuery!.Nubans);
    }

    [Fact]
    public async Task AnExposureLookupThatFails_DoesNotStopTheBooking()
    {
        var db = FacilityTestCases.NewDb(nameof(AnExposureLookupThatFails_DoesNotStopTheBooking));
        var recorder = Recorder(db, new FakeExposure(null));

        var found = await recorder.CheckExposureAsync(Origin(), new FacilityBorrowerIdentifiers("22200000001", null, []), Officer);

        Assert.Equal(MatchStatuses.Error, found!.MatchStatus);
        Assert.NotNull(found.Error);
    }

    [Fact]
    public async Task WithTheExposureSwitchOff_NothingIsLookedUp_AndTheFacilityIsStillRecorded()
    {
        var db = FacilityTestCases.NewDb(nameof(WithTheExposureSwitchOff_NothingIsLookedUp_AndTheFacilityIsStillRecorded));
        var exposure = new FakeExposure(Response(Relationship(RelationshipTypes.Borrower, "NAMP-2026-0009", FacilityStatuses.Active)));
        var recorder = Recorder(db, exposure, exposureCheckOn: false);
        var origin = Origin();

        var found = await recorder.CheckExposureAsync(origin, new FacilityBorrowerIdentifiers("22200000001", null, ["0123456789"]), Officer);
        var facility = await recorder.RecordAsync(origin, FacilityBookingAttemptFactory.FromBooking(Disbursed(), 51_500_000m, Officer, found));

        Assert.Null(found);
        Assert.Null(exposure.LastQuery);
        Assert.Null(exposure.Logged);
        Assert.Equal(CreditFacilityStatus.Active, facility!.Status);
        Assert.Null(facility.Attempts.Single().ExposureMatchStatus);
    }

    [Fact]
    public void TheDatabaseHoldsOneFacilityPerReference_PerCaseAndCycle_AndPerLoan()
    {
        using var db = FacilityTestCases.NewDb(nameof(TheDatabaseHoldsOneFacilityPerReference_PerCaseAndCycle_AndPerLoan));
        var entity = db.Model.FindEntityType(typeof(CreditFacility))!;

        bool UniqueOn(params string[] columns) => entity.GetIndexes().Any(i =>
            i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(columns));

        Assert.True(UniqueOn(nameof(CreditFacility.FacilityReference)));
        Assert.True(UniqueOn(nameof(CreditFacility.Track), nameof(CreditFacility.SourceId), nameof(CreditFacility.Cycle)));
        Assert.True(UniqueOn(nameof(CreditFacility.CbsLoanId)));
        Assert.True(entity.FindProperty(nameof(CreditFacility.Version))!.IsConcurrencyToken);
        // Enums by name, so a reordered enum never re-labels stored rows.
        Assert.Equal(typeof(string), entity.FindProperty(nameof(CreditFacility.Status))!.GetProviderClrType());

        var attempts = db.Model.FindEntityType(typeof(FacilityBookingAttempt))!;
        Assert.Contains(attempts.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name)
            .SequenceEqual([nameof(FacilityBookingAttempt.CreditFacilityId), nameof(FacilityBookingAttempt.AttemptNumber)]));
    }

    [Fact]
    public async Task TwoWritersOnOneVersion_TheSecondIsRefused()
    {
        var name = $"Facility_concurrency_{Guid.NewGuid()}";
        var options = new DbContextOptionsBuilder<CRMSDbContext>().UseInMemoryDatabase(name).Options;
        await using (var seed = new CRMSDbContext(options))
        {
            await Recorder(seed).RecordAsync(Origin(), FacilityBookingAttemptFactory.FromBooking(
                new FineractBookingResult(9001, "", true, true, false, "Approved"), 51_500_000m, Officer, null));
        }

        await using var a = new CRMSDbContext(options);
        await using var b = new CRMSDbContext(options);
        var fa = await new CreditFacilityRepository(a).GetByReferenceAsync("RHSHF-2026-0001-C1");
        var fb = await new CreditFacilityRepository(b).GetByReferenceAsync("RHSHF-2026-0001-C1");
        fa!.RecordAttempt(FacilityBookingAttemptFactory.FromBooking(Disbursed(), 51_500_000m, Officer, null));
        fb!.RecordAttempt(FacilityBookingAttemptFactory.FromBooking(Disbursed(), 51_500_000m, Officer, null));

        await a.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
    }

    // ── Exposure lookup stand-in ──────────────────────────────────────────────────────────────────

    private static PartyExposureResponse Response(params ExposureRelationship[] relationships) => new(
        "req", DateTime.UtcNow, "test", MatchStatuses.Match, [], new IdentityConsistency(true, []),
        new Dictionary<string, object>(),
        new ExposureSummary(2, 1, 2_000_000m, 500_000m, null, null, "NGN", true),
        relationships, false);

    private static ExposureRelationship Relationship(string type, string caseReference, string status) => new(
        type, null, ["NUBAN"], "party", "RHSHF", caseReference, null, null, "INPUT_FINANCE",
        new ExposureObligor("CORPORATE", "Alliedsoft Limited"), status, null,
        new ExposureAmounts(null, null, null, null), null, null, null,
        new ExposureDates(null, null, null, null, null), BalanceSources.NotRequested, null, DateTime.UtcNow, null);

    private sealed class FakeExposure(PartyExposureResponse? response) : IPartyExposureService
    {
        public ExposureQuery? LastQuery { get; private set; }
        public PartyExposureLookupLog? Logged { get; private set; }

        public Task<PartyExposureResponse> LookupAsync(string requestId, ExposureQuery query, CancellationToken ct = default)
        {
            LastQuery = query;
            return response is null
                ? throw new InvalidOperationException("lookup down")
                : Task.FromResult(response);
        }

        public string HashIdentifier(string value) => "h:" + value.Length;
        public Task RecordLookupAsync(PartyExposureLookupLog log, CancellationToken ct = default)
        {
            Logged = log;
            return Task.CompletedTask;
        }
        public Task AddBatchAsync(PartyExposureBatch batch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PartyExposureBatch?> GetBatchAsync(Guid batchId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<PartyExposureBatch?> FindBatchByRequestIdAsync(string requestId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveBatchAsync(PartyExposureBatch batch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> FailInterruptedBatchesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
