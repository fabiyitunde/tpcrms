using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// CRMS-LR-003 FR-011, FR-012, BI-04, BI-05, BK-07, BK-21, BK-28, AC-06, AC-07: the booking guards only real MySQL can
/// prove: one open booking request per facility, one request per key, one count per core banking transaction, and
/// two writers on one request landing once. Skipped unless CRMS_REALDB_TESTS=1 with Docker running; on TEST the
/// same guards are checked by hand (docs/loan-repayment/test-environment-checks.md, check K).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class BookingRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public BookingRealDbTests(MySqlRealDbFixture db) => _db = db;

    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();

    private async Task<Guid> FacilityAsync(bool booked = false)
    {
        await using var db = _db.CreateContext();
        var reference = $"RDB-{Guid.NewGuid().ToString("N")[..10]}-C1";
        var f = CreditFacility.Create(new CreditFacilityOrigin(FacilityTrack.Rhshf, Guid.NewGuid(), 1, reference, reference[..^3], "Alliedsoft",
            "FAC-1", FacilityBorrowerType.Fac, "RH-SHF-DRY-2026", "2026-DRY", null, null, null, 77, "RHSHF", "NGN", 500_000_000m, 500_000_000m,
            "0123456789")).Value;
        if (booked)
            f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.CreatedNotDisbursed, Maker, null,
                CbsLoanId: Random.Shared.NextInt64(1_000_000, 9_000_000), CoreBankingApproved: true, ApprovedLimitOnly: true));
        db.CreditFacilities.Add(f);
        await db.SaveChangesAsync();
        return f.Id;
    }

    private static async Task<FacilityBookingRequest> RaiseAsync(CRMSDbContext db, Guid facilityId, string key)
    {
        var f = (await new CreditFacilityRepository(db).GetByIdAsync(facilityId))!;
        return FacilityBookingRequest.Raise(new FacilityBookingRequestDraft(f, f.ApprovedAmount, new DateOnly(2026, 12, 7),
            FacilityDrawdownBasis.FullAtBooking, null, "[]", "corr", key, Maker, "Maker", null), DateTime.UtcNow).Value;
    }

    [SkippableFact]
    public async Task BI_04_BK_07_AC_06_Two_makers_raising_at_once_leave_one_open_request()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var facilityId = await FacilityAsync();
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        var ra = new FacilityBookingRequestRepository(a);
        var rb = new FacilityBookingRequestRepository(b);
        await ra.AddAsync(await RaiseAsync(a, facilityId, "K-" + Guid.NewGuid()));
        await rb.AddAsync(await RaiseAsync(b, facilityId, "K-" + Guid.NewGuid()));

        var saved = await Task.WhenAll(ra.TrySaveAsync(), rb.TrySaveAsync());

        Assert.Equal(1, saved.Count(s => s));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.FacilityBookingRequests.CountAsync(r => r.FacilityId == facilityId && r.OpenSlot != null));
    }

    [SkippableFact]
    public async Task BK_28_FR_011_A_replayed_raise_after_a_restart_cannot_make_a_second_request_with_the_same_key()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var key = "K-" + Guid.NewGuid();
        var first = await FacilityAsync();
        var second = await FacilityAsync();
        await using (var db = _db.CreateContext())
        {
            var repo = new FacilityBookingRequestRepository(db);
            await repo.AddAsync(await RaiseAsync(db, first, key));
            Assert.True(await repo.TrySaveAsync());
        }

        await using var again = _db.CreateContext();
        var replay = new FacilityBookingRequestRepository(again);
        await replay.AddAsync(await RaiseAsync(again, second, key));
        Assert.False(await replay.TrySaveAsync());
    }

    [SkippableFact]
    public async Task BK_21_AC_07_FR_012_A_cancellation_and_a_submission_on_the_same_version_land_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var facilityId = await FacilityAsync();
        Guid requestId;
        await using (var db = _db.CreateContext())
        {
            var r = await RaiseAsync(db, facilityId, "K-" + Guid.NewGuid());
            r.MarkApproved(Checker, "Checker", null, DateTime.UtcNow);
            db.FacilityBookingRequests.Add(r);
            await db.SaveChangesAsync();
            requestId = r.Id;
        }

        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        var ra = new FacilityBookingRequestRepository(a);
        var rb = new FacilityBookingRequestRepository(b);
        (await ra.GetByIdAsync(requestId))!.MarkSubmitted(Maker, "Maker", DateTime.UtcNow);
        (await rb.GetByIdAsync(requestId))!.Cancel(Maker, "Maker", "Withdrawn", DateTime.UtcNow);

        var saved = await Task.WhenAll(ra.TrySaveAsync(), rb.TrySaveAsync());

        Assert.Equal(1, saved.Count(s => s));
        await using var check = _db.CreateContext();
        var final = await check.FacilityBookingRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);
        Assert.Contains(final.Status, new[] { FacilityBookingRequestStatus.Submitted, FacilityBookingRequestStatus.Cancelled });
    }

    [SkippableFact]
    public async Task BI_05_The_same_core_banking_transaction_cannot_be_counted_on_two_drawdowns()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var one = await FacilityAsync(booked: true);
        var two = await FacilityAsync(booked: true);
        var tx = Random.Shared.NextInt64(1_000_000, 9_000_000);
        foreach (var id in new[] { one, two })
        {
            await using var db = _db.CreateContext();
            var f = (await new CreditFacilityRepository(db).GetByIdAsync(id))!;
            var d = f.RequestDrawdown(1_000_000m, new DateOnly(2026, 12, 7), null, Maker, "Maker", DateTime.UtcNow).Value;
            f.ChangeDrawdown(d.Id, x => x.Approve(Checker, "Checker", DateTime.UtcNow));
            f.ChangeDrawdown(d.Id, x => x.MarkSubmitted(Maker, DateTime.UtcNow));
            f.ConfirmDrawdown(d.Id, tx, new DateOnly(2026, 12, 7), 1_000_000m, DateTime.UtcNow);
            if (id == one)
                await db.SaveChangesAsync();
            else
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }
}
