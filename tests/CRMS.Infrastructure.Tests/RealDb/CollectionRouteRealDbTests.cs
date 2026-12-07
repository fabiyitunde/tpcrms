using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Tests.Cash;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// The collection-account route's database guards against real MySQL (CRMS-LR-010 CS-IDEM, DOD-04, DOD-12): the unique
/// statement line (bank, account, line reference, value date, amount), the unique file fingerprint, one reservation per bank
/// line, and the unique portal notice id hold as in production only on the real engine. Skipped unless CRMS_REALDB_TESTS=1
/// with Docker running; the same guards are checked by hand on TEST (docs/loan-repayment/test-environment-checks.md).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class CollectionRouteRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public CollectionRouteRealDbTests(MySqlRealDbFixture db) => _db = db;

    [SkippableFact]
    public async Task CS_IDEM_and_DOD_12_the_same_bank_line_imported_from_two_files_on_two_hosts_at_once_is_one_row()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await CashHarness.StartAsync(make: () => _db.CreateContext());
        var line = CashHarness.Row("RDB-1", 10_000m, payRef: h.FacilityReference);

        await Task.WhenAll(h.ImportAsync(CashHarness.Csv(line), "a.csv"), h.ImportAsync(CashHarness.Csv(line, CashHarness.Row("RDB-2", 1m)), "b.csv"));

        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.CashStatementLines.CountAsync(l => l.LineReference == "RDB-1"));
    }

    [SkippableFact]
    public async Task CT_07_and_DOD_04_the_same_file_imported_twice_at_once_is_one_import()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await CashHarness.StartAsync(make: () => _db.CreateContext());
        var file = CashHarness.Csv(CashHarness.Row("RDB-F", 10_000m, payRef: h.FacilityReference));

        await Task.WhenAll(h.ImportAsync(file, "x.csv"), h.ImportAsync(file, "x.csv"));

        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.CashStatementImports.CountAsync());
        Assert.Equal(1, await check.CashStatementLines.CountAsync(l => l.LineReference == "RDB-F"));
    }

    [SkippableFact]
    public async Task MIX_and_DOD_12_one_bank_line_backs_one_reservation_even_put_forward_on_two_hosts_at_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await CashHarness.StartAsync(make: () => _db.CreateContext());
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("RDB-R", 10_000m, payRef: h.FacilityReference)))).IsSuccess);
        var line = await h.LineAsync("RDB-R");

        await Task.WhenAll(h.PutForwardAsync(line.Id), h.PutForwardAsync(line.Id));

        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.RepaymentReservations.CountAsync(r => r.StatementLineId == line.Id));
        Assert.Equal(10_000m, (await check.FacilityReservationLedgers.SingleAsync(x => x.FacilityId == h.FacilityId)).ActiveTotal);
        Assert.Equal(1, await check.ApprovalRequests.CountAsync(a => a.SourceTransactionId == CRMS.Application.Cash.CashSources.OfLine(line.Id)));
    }

    [SkippableFact]
    public async Task MIX_the_database_refuses_a_second_reservation_for_the_same_bank_line_under_another_key()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await CashHarness.StartAsync(make: () => _db.CreateContext());
        var lineId = Guid.NewGuid();
        await using (var a = _db.CreateContext())
        {
            a.RepaymentReservations.Add(RepaymentReservation.Make(h.FacilityId, ReservationChannel.Cash, "KEY-A", 1_000m, "NGN", "FirstToReserve", 1,
                "FullOutstanding v1", 1_000_000m, 0, h.Clock.Now, statementLineId: lineId));
            await a.SaveChangesAsync();
        }
        await using var b = _db.CreateContext();
        b.RepaymentReservations.Add(RepaymentReservation.Make(h.FacilityId, ReservationChannel.Cash, "KEY-B", 1_000m, "NGN", "FirstToReserve", 1,
            "FullOutstanding v1", 1_000_000m, 0, h.Clock.Now, statementLineId: lineId));
        await Assert.ThrowsAsync<DbUpdateException>(() => b.SaveChangesAsync());
    }

    [SkippableFact]
    public async Task C1_the_same_portal_notice_sent_twice_at_once_is_one_row()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var h = await CashHarness.StartAsync(make: () => _db.CreateContext());
        h.Switches.On[FinancialSwitchNames.CashPaymentNotices] = null;
        var body = new CRMS.Application.Cash.PortalPaymentNoticeRequest("FAC-1", "RDB-NOTICE", 5_000m, "NGN", new DateOnly(2026, 12, 4), "FT-N");
        async Task Send()
        {
            await using var db = h.Ctx();
            await h.Portal(db).RecordNoticeAsync(h.FacilityReference, body);
        }

        await Task.WhenAll(Send(), Send());

        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.CashPaymentNotices.CountAsync(n => n.PortalNoticeId == "RDB-NOTICE"));
    }
}
