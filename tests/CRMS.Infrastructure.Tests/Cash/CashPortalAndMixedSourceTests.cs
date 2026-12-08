using CRMS.Application.Cash;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Infrastructure.Tests.Approvals;

namespace CRMS.Infrastructure.Tests.Cash;

/// <summary>
/// What the RH-SHF portal reads and sends about cash (CRMS-LR-010 C1, C2, CS-HOWPAY, CT-15), and the mixed repayment's cash
/// component (CRMS-LR-011), which must be a real, matched, unreserved collection-account bank line.
/// </summary>
public class CashPortalAndMixedSourceTests
{
    private static PortalServicingRequest Ask(CashHarness h, string facId = "FAC-1") => new(h.FacilityReference, facId, null);

    [Fact]
    public async Task CS_HOWPAY_the_portal_shows_the_FACs_own_account_masked_and_the_facilitys_virtual_account_while_the_route_is_on()
    {
        var h = await CashHarness.StartAsync();
        await using (var db = h.Ctx())
            Assert.Equal(PortalServicingRefusal.NotEnabled, (await h.Portal(db).ReadAsync(Ask(h))).Refusal);

        h.Switches.On[FinancialSwitchNames.CashHowToPayOnPortal] = null;
        var va = await h.VirtualAccountAsync();
        await using (var db = h.Ctx())
        {
            var read = await h.Portal(db).ReadAsync(Ask(h));
            Assert.NotNull(read.Data);
            Assert.Equal("******6789", read.Data!.HowToPay.OwnAccountMasked);
            Assert.True(read.Data.HowToPay.CollectionRouteOn);
            Assert.Equal([va], read.Data.HowToPay.VirtualAccounts);
        }

        // Route off: only the FAC's own account.
        h.Switches.On.Remove(FinancialSwitchNames.CashCollectionAccountRoute);
        await using (var db = h.Ctx())
        {
            var read = await h.Portal(db).ReadAsync(Ask(h));
            Assert.False(read.Data!.HowToPay.CollectionRouteOn);
            Assert.Empty(read.Data.HowToPay.VirtualAccounts);
        }
    }

    [Fact]
    public async Task CT_15_and_PT_CASH_another_FACs_receipts_are_not_found_and_a_receipt_shows_received_applied_and_not_applied()
    {
        var h = await CashHarness.StartAsync();
        h.Switches.On[FinancialSwitchNames.CashHowToPayOnPortal] = null;
        var owed = h.Owed;
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("PT-1", owed + 50_000m, payRef: h.FacilityReference)))).IsSuccess);
        var line = await h.LineAsync("PT-1");
        Assert.True((await h.PutForwardAsync(line.Id)).IsSuccess);

        await using (var db = h.Ctx())
        {
            Assert.Equal(PortalServicingRefusal.NotFound, (await h.Portal(db).ReadAsync(Ask(h, "FAC-2"))).Refusal);
            var pending = Assert.Single((await h.Portal(db).ReadAsync(Ask(h))).Data!.Receipts);
            Assert.Equal("PENDING", pending.Status);
            Assert.Equal(0m, pending.Applied);
        }

        await h.ApproveAndPostAsync(line.Id);
        await using (var db = h.Ctx())
        {
            var r = Assert.Single((await h.Portal(db).ReadAsync(Ask(h))).Data!.Receipts);
            Assert.Equal("CONFIRMED", r.Status);
            Assert.Equal(owed + 50_000m, r.Received);
            Assert.Equal(owed, r.Applied);
            Assert.Equal(50_000m, r.NotApplied);
            Assert.Equal(r.Received, r.Applied + r.NotApplied);
            Assert.Equal("CASH", r.Source);
        }
    }

    [Fact]
    public async Task C1_a_payment_notice_is_recorded_unverified_once_per_id_never_moves_a_balance_and_only_points_at_the_bank_line()
    {
        var h = await CashHarness.StartAsync();
        var body = new PortalPaymentNoticeRequest("FAC-1", "NOTICE-1", 40_000m, "NGN", new DateOnly(2026, 12, 4), "NT-REF-1");
        await using (var db = h.Ctx())
            Assert.Equal(PortalServicingRefusal.NotEnabled, (await h.Portal(db).RecordNoticeAsync(h.FacilityReference, body)).Refusal);

        h.Switches.On[FinancialSwitchNames.CashPaymentNotices] = null;
        var owed = h.Owed;
        await using (var db = h.Ctx())
        {
            var first = await h.Portal(db).RecordNoticeAsync(h.FacilityReference, body);
            Assert.Equal("RECEIVED_NOT_A_REPAYMENT", first.Data!.Status);
        }
        await using (var db = h.Ctx())
            Assert.NotNull((await h.Portal(db).RecordNoticeAsync(h.FacilityReference, body)).Data);
        await using (var db = h.Ctx())
            Assert.Equal(PortalServicingRefusal.Conflict, (await h.Portal(db).RecordNoticeAsync(h.FacilityReference, body with { Amount = 41_000m })).Refusal);
        await using (var db = h.Ctx())
        {
            Assert.Equal(PortalServicingRefusal.NotFound,
                (await h.Portal(db).RecordNoticeAsync(h.FacilityReference, body with { FacId = "FAC-2", NoticeId = "NOTICE-2" })).Refusal);
            Assert.Single(db.CashPaymentNotices);
        }
        Assert.Equal(owed, h.Owed);
        Assert.Empty(await h.ReservationsAsync());

        // The bank line the notice names is matched by the CRMS's own rules; the notice is kept with it as a hint only.
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("NT-REF-1", 40_000m, payer: "7777777777")))).IsSuccess);
        var line = await h.LineAsync("NT-REF-1");
        Assert.Equal(CashLineStatus.Suspense, line.Status);
        Assert.NotNull(line.PaymentNoticeId);
        await using (var db = h.Ctx())
            Assert.Equal(CashPaymentNoticeStatus.LinedUp, db.CashPaymentNotices.Single().Status);
        Assert.Empty(h.P.CbsRepayments());
    }

    // ── The mixed repayment's cash component (CRMS-LR-011 review finding) ─────────────────────────

    private static async Task<(CashHarness H, CashStatementLine Line)> MatchedLineAsync(decimal amount = 50_000m)
    {
        var h = await CashHarness.StartAsync(mixedOn: true);
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("MX-FT1", amount, payRef: h.FacilityReference)))).IsSuccess);
        return (h, await h.LineAsync("MX-FT1"));
    }

    private static async Task<Application.Common.ApplicationResult<ReservationOutcomeDto>> ReserveAsync(CashHarness h, string key, decimal amount,
        string bankRef = "MX-FT1", Guid? facility = null)
    {
        await using var db = h.Ctx();
        return await new ReserveCashSourceHandler(h.Route(db), h.Approvals.RoleRepo())
            .Handle(new ReserveCashSourceCommand(facility ?? h.FacilityId, key, amount, "NGN", bankRef, null, ApprovalHarness.IcMaker, "Ike"));
    }

    [Fact]
    public async Task MIX_cash_source_free_text_or_an_unknown_line_is_refused_and_nothing_is_reserved()
    {
        var (h, _) = await MatchedLineAsync();

        Assert.False((await ReserveAsync(h, "STMT-1", 50_000m)).IsSuccess);
        Assert.False((await ReserveAsync(h, Guid.NewGuid().ToString(), 50_000m)).IsSuccess);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task MIX_cash_source_must_be_matched_to_this_loan_carry_its_bank_reference_and_be_reserved_whole()
    {
        var (h, line) = await MatchedLineAsync();
        var key = line.Id.ToString();

        Assert.False((await ReserveAsync(h, key, 50_000m, bankRef: "SOMETHING-ELSE")).IsSuccess);
        Assert.False((await ReserveAsync(h, key, 20_000m)).IsSuccess);
        Assert.False((await ReserveAsync(h, key, 50_000m, facility: h.P.OtherFacilityId)).IsSuccess);
        Assert.Empty(await h.ReservationsAsync());

        var ok = await ReserveAsync(h, CashSources.OfLine(line.Id), 50_000m);
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal("RESERVED", ok.Data!.Decision);
        line = await h.LineAsync(line.Id);
        Assert.Equal(CashLineStatus.ReservedForMixed, line.Status);
        Assert.Equal(Assert.Single(await h.ReservationsAsync()).Id, line.ReservationId);
    }

    [Fact]
    public async Task MIX_one_bank_credit_backs_one_reservation_whichever_path_asks()
    {
        var (h, line) = await MatchedLineAsync();
        Assert.True((await ReserveAsync(h, line.Id.ToString(), 50_000m)).IsSuccess);

        // Again by the mixed path: the same reservation, nothing new.
        var again = await ReserveAsync(h, line.Id.ToString(), 50_000m);
        Assert.True(again.IsSuccess);
        Assert.Equal("DUPLICATE", again.Data!.Decision);
        // By the collection route: refused, the line is already reserved.
        Assert.False((await h.PutForwardAsync(line.Id)).IsSuccess);
        Assert.Single(await h.ReservationsAsync());

        // And a line put forward on the collection route can no longer be a mixed cash source.
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("MX-FT2", 30_000m, payRef: h.FacilityReference)), "two.csv")).IsSuccess);
        var second = await h.LineAsync("MX-FT2");
        Assert.True((await h.PutForwardAsync(second.Id)).IsSuccess);
        Assert.False((await ReserveAsync(h, second.Id.ToString(), 30_000m, bankRef: "MX-FT2")).IsSuccess);
        Assert.Equal(2, (await h.ReservationsAsync()).Count);

        // The reservation service itself refuses a second key for a bank line that already backs one.
        await using var db = h.Ctx();
        var direct = await h.M.Reservations(db).ReserveAsync(new ReservationRequest(ReservationChannel.Cash, "ANOTHER-KEY", h.FacilityId, null, null, 50_000m,
            "NGN", "MX-FT1", "verified", StatementLineId: line.Id));
        Assert.Equal(ReservationDecision.Refused, direct.Decision);
    }

    [Fact]
    public async Task MIX_a_mixed_cash_component_is_posted_by_the_mixed_repayment_and_reconciled_against_its_bank_line()
    {
        var (h, line) = await MatchedLineAsync();
        var reserved = await ReserveAsync(h, line.Id.ToString(), 50_000m);
        var reservation = Assert.Single(await h.ReservationsAsync());

        var posted = await h.M.PostAsync(reservation);
        Assert.True(posted.IsSuccess, posted.Error);
        await h.M.CoordinateAsync();
        await h.WorkAsync();

        line = await h.LineAsync(line.Id);
        Assert.Equal(posted.Value.Id, line.PostingInstructionId);
        Assert.Equal(50_000m, Assert.Single(h.P.CbsRepayments()).Amount);
        var run = await h.ReconcileAsync();
        Assert.Equal(1, run.Reconciled);
        Assert.Equal(CashReconciliationState.Reconciled, (await h.LineAsync(line.Id)).ReconciliationState);
    }

    [Fact]
    public async Task CS_REV_and_MIX_a_mixed_cash_component_the_bank_returned_before_it_was_posted_is_let_go_and_never_posted()
    {
        var (h, line) = await MatchedLineAsync();
        Assert.True((await ReserveAsync(h, line.Id.ToString(), 50_000m)).IsSuccess);
        var reservation = Assert.Single(await h.ReservationsAsync());

        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("RT-MX", 50_000m, debit: true, returnOf: "MX-FT1", date: "2026-12-06")),
            "returns.csv")).IsSuccess);

        Assert.Equal(CashLineStatus.Returned, (await h.LineAsync(line.Id)).Status);
        Assert.Equal(RepaymentReservationStatus.Released, Assert.Single(await h.ReservationsAsync()).Status);
        // The mixed approval completing afterwards posts nothing.
        Assert.False((await h.M.PostAsync(reservation)).IsSuccess);
        Assert.Empty(h.P.CbsRepayments());
    }
}

public class CashPortalEventTests
{
    [Fact]
    public async Task CS_ALLOC_and_PT_CASH_a_collection_receipt_is_announced_through_the_outbox_with_received_applied_and_not_applied()
    {
        // Mixed repayment off: the cash route alone announces its receipts' reservations (schemaVersion 1, the repayment family).
        var h = await CashHarness.StartAsync();
        var owed = h.Owed;
        Assert.True((await h.ImportAsync(CashHarness.Csv(CashHarness.Row("EV-1", owed + 50_000m, payRef: h.FacilityReference)))).IsSuccess);
        Assert.True((await h.PutForwardAsync((await h.LineAsync("EV-1")).Id)).IsSuccess);

        var e = Assert.Single(await h.M.PortalEventsAsync(), x => x.EventType == CRMS.Domain.Enums.RhshfCallbackEventType.RepaymentReserved);
        using var doc = System.Text.Json.JsonDocument.Parse(e.PayloadJson);
        var r = FindReservation(doc.RootElement)!.Value;
        Assert.Equal("CASH", r.GetProperty("source").GetString());
        Assert.Equal(owed + 50_000m, r.GetProperty("requested").GetDecimal());
        Assert.Equal(owed, r.GetProperty("reserved").GetDecimal());
        Assert.Equal(50_000m, r.GetProperty("cut").GetDecimal());
    }

    private static System.Text.Json.JsonElement? FindReservation(System.Text.Json.JsonElement e)
    {
        if (e.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        foreach (var p in e.EnumerateObject())
        {
            if (p.Name == "reservation" && p.Value.ValueKind == System.Text.Json.JsonValueKind.Object) return p.Value;
            if (FindReservation(p.Value) is { } inner) return inner;
        }
        return null;
    }
}
