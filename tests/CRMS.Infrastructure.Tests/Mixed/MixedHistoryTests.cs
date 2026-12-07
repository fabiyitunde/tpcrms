using System.Text.Json;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.Mixed;

/// <summary>
/// History, events and corrections (CRMS-LR-011 MIX-R002, MIX-R010, MIX-020, MIX-021, MIX-025, MIX-028, MIX-030, MX-REV):
/// every source keeps its own ids, nothing is overwritten, a reversal compensates only its own component and never
/// recreates a reservation, the portal hears each step once in order, and the whole picture can be rebuilt the same way.
/// </summary>
public class MixedHistoryTests
{
    private static async Task<(RepaymentReservation Cash, RepaymentReservation Grain)> PostBothAsync(MixedHarness h, decimal cash, decimal grain)
    {
        var c = await h.ReserveAsync(ReservationChannel.Cash, "BANK-H", cash);
        var g = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-H", grain);
        Assert.True((await h.PostAsync(c.Reservation!)).IsSuccess);
        Assert.True((await h.PostAsync(g.Reservation!)).IsSuccess);
        await h.CoordinateAsync();
        return (await h.ReservationAsync(c.Reservation!.Id), await h.ReservationAsync(g.Reservation!.Id));
    }

    private static async Task ReverseAsync(MixedHarness h, RepaymentReservation r)
    {
        var txn = long.Parse(r.CbsTransactionReference!);
        var source = $"REV-{r.SourceKey}";
        var approval = await h.P.ApprovedAsync(ApprovalActionType.Reversal, r.Amount, source, original: txn.ToString());
        var submitted = await h.P.SubmitAsync(h.P.Draft(FinancialTransactionType.RepaymentReversal, r.Amount, approval, source, reverses: txn,
            reversesInstruction: r.PostingInstructionId));
        Assert.True(submitted.IsSuccess, submitted.Error);
        Assert.True((await h.SendAsync(submitted.Value.Id)).IsSuccess);
        await h.CoordinateAsync();
    }

    [Fact]
    public async Task MIX_R002_cash_and_grain_keep_their_own_source_ids_verification_and_posting_references()
    {
        var h = await MixedHarness.StartAsync();
        var (cash, grain) = await PostBothAsync(h, 100_000m, 150_000m);

        Assert.NotEqual(cash.SourceKey, grain.SourceKey);
        Assert.NotEqual(cash.PostingInstructionId, grain.PostingInstructionId);
        Assert.NotEqual(cash.CbsTransactionReference, grain.CbsTransactionReference);
        var ci = await h.PostingAsync(cash.PostingInstructionId!.Value);
        var gi = await h.PostingAsync(grain.PostingInstructionId!.Value);
        Assert.NotEqual(ci.IdempotencyKey, gi.IdempotencyKey);
        Assert.Equal(cash.SourceKey, ci.SourceTransactionId);
        Assert.Equal(grain.SourceKey, gi.SourceTransactionId);
        Assert.Equal(PostingComponent.Cash, ci.Component);
        Assert.Equal(PostingComponent.Grain, gi.Component);
    }

    [Fact]
    public async Task MIX_020_reversing_the_cash_component_compensates_only_the_cash()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        var (cash, grain) = await PostBothAsync(h, 100_000m, 150_000m);

        await ReverseAsync(h, cash);

        Assert.Equal(owed - 150_000m, h.Owed);
        var s = await h.SummaryAsync();
        Assert.Equal(0m, s.CashConfirmed);
        Assert.Equal(150_000m, s.GrainConfirmed);
        var after = await h.ReservationAsync(cash.Id);
        Assert.Equal(RepaymentReservationStatus.Consumed, after.Status);
        Assert.NotNull(after.ReversedAt);
        Assert.Null((await h.ReservationAsync(grain.Id)).ReversedAt);
        // MX-REV: nothing is reserved again by itself.
        Assert.Equal(2, (await h.ReservationsAsync()).Count);
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);
    }

    [Fact]
    public async Task MIX_021_and_MX_REV_reversing_the_grain_component_restores_the_debt_and_releases_nothing_automatically()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        var (cash, grain) = await PostBothAsync(h, 100_000m, 150_000m);

        await ReverseAsync(h, grain);

        Assert.Equal(owed - 100_000m, h.Owed);
        var s = await h.SummaryAsync();
        Assert.Equal(100_000m, s.CashConfirmed);
        Assert.Equal(0m, s.GrainConfirmed);
        Assert.NotNull((await h.ReservationAsync(grain.Id)).ReversedAt);
        Assert.Equal(2, (await h.ReservationsAsync()).Count);
        Assert.Single(await h.AuditAsync(), a => a.EntityId == grain.Id && a.Action == "Reversed");
        // The same allocation cannot simply be reserved again: a reversed offset needs a new allocation and its own approval.
        var again = await h.ReserveAsync(ReservationChannel.Grain, grain.SourceKey, grain.RequestedAmount);
        Assert.Equal(ReservationDecision.Duplicate, again.Decision);
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);
    }

    [Fact]
    public async Task MIX_028_a_late_or_repeated_update_never_reopens_or_flips_a_settled_reservation()
    {
        var h = await MixedHarness.StartAsync();
        var (cash, _) = await PostBothAsync(h, 100_000m, 150_000m);

        // Domain: once consumed, a release (a stale failure arriving late) changes nothing.
        var r = RepaymentReservation.Make(h.FacilityId, ReservationChannel.Cash, "X", 10m, "NGN", "FirstToReserve", 1, "FullOutstanding v1", 100m, 0m, h.Clock.Now);
        r.Consume("applied", h.Clock.Now);
        r.Release("late failure", h.Clock.Now.AddSeconds(-5));
        Assert.Equal(RepaymentReservationStatus.Consumed, r.Status);
        Assert.Equal("applied", r.CloseReason);

        // End to end: passes run again and again leave the same state, the same total and the same history.
        var auditBefore = (await h.AuditAsync()).Count;
        var eventsBefore = (await h.PortalEventsAsync()).Count;
        await h.CoordinateAsync();
        await h.CoordinateAsync();
        Assert.Equal(RepaymentReservationStatus.Consumed, (await h.ReservationAsync(cash.Id)).Status);
        Assert.Equal(auditBefore, (await h.AuditAsync()).Count);
        Assert.Equal(eventsBefore, (await h.PortalEventsAsync()).Count);
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);

        // The portal's repayment family is numbered in order, without gaps, with reserved before consumed for each source.
        var family = (await h.PortalEventsAsync()).Where(e => e.Family == ServicingPortalEventFamily.Repayment).OrderBy(e => e.FamilyVersion).ToList();
        Assert.Equal(Enumerable.Range(1, family.Count), family.Select(e => e.FamilyVersion));
        var reserved = family.Where(e => e.EventType == RhshfCallbackEventType.RepaymentReserved).ToList();
        Assert.Equal(4, reserved.Count);
        Assert.True(reserved.FindIndex(e => e.DedupKey == $"RSV:{cash.Id:N}:Active") < reserved.FindIndex(e => e.DedupKey == $"RSV:{cash.Id:N}:Consumed"));
    }

    [Fact]
    public async Task Events_the_portal_hears_a_reservation_with_its_source_order_and_rule_and_never_as_a_repayment()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        await h.ReserveAsync(ReservationChannel.Cash, "BANK-EV", decimal.Round(l * 0.7m, 2));
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-EV", decimal.Round(l * 0.6m, 2));

        var events = await h.PortalEventsAsync();
        var grain = events.Single(e => e.EventType == RhshfCallbackEventType.RepaymentReserved && e.PayloadJson.Contains("ALLOC-EV"));
        using var doc = JsonDocument.Parse(grain.PayloadJson);
        var root = doc.RootElement;
        Assert.Equal("REPAYMENT_RESERVED", root.GetProperty("eventType").GetString());
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        var p = root.GetProperty("reservation");
        Assert.Equal("GRAIN", p.GetProperty("source").GetString());
        Assert.Equal(2, p.GetProperty("sequence").GetInt32());
        Assert.Equal("FirstToReserve", p.GetProperty("priorityRule").GetString());
        Assert.True(p.GetProperty("cut").GetDecimal() > 0);
        Assert.Contains(events, e => e.EventType == RhshfCallbackEventType.ExcessValueDetected);
        Assert.Contains(events, e => e.EventType == RhshfCallbackEventType.ExcessValueResolved); // held by policy
        Assert.DoesNotContain(events, e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed);
        await using var db = h.Ctx();
        Assert.Equal(events.Count, await db.RhshfCallbackAttempts.CountAsync(a => a.ServicingPortalEventId != null
            && events.Select(e => e.Id).Contains(a.ServicingPortalEventId!.Value)));
    }

    [Fact]
    public async Task Events_nothing_is_sent_to_the_portal_while_its_servicing_events_are_off()
    {
        var h = await MixedHarness.StartAsync(portalEvents: false);
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-QUIET", h.Owed + 1_000m);
        Assert.Empty(await h.PortalEventsAsync());
    }

    [Fact]
    public async Task MIX_030_and_MIX_R010_the_whole_story_of_every_source_and_excess_can_be_rebuilt_and_nothing_is_overwritten()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var cash = decimal.Round(l * 0.7m, 2);
        var c = await h.ReserveAsync(ReservationChannel.Cash, "BANK-AUD", cash);
        var g = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-AUD", decimal.Round(l * 0.6m, 2));
        Assert.True((await h.PostAsync(c.Reservation!)).IsSuccess);
        Assert.True((await h.PostAsync(g.Reservation!)).IsSuccess);
        await h.CoordinateAsync();

        var audit = await h.AuditAsync();
        foreach (var r in new[] { c.Reservation!, g.Reservation! })
        {
            var steps = audit.Where(a => a.EntityId == r.Id).Select(a => a.Action).ToList();
            Assert.Equal(["Reserved", "Posting", "Consumed"], steps);
        }
        var x = Assert.Single(await h.CasesAsync());
        Assert.Equal(["Detected", "HeldByPolicy"], audit.Where(a => a.EntityId == x.Id).Select(a => a.Action).ToList());
        Assert.All(audit, a => Assert.False(string.IsNullOrWhiteSpace(a.Actor)));

        var s = await h.SummaryAsync();
        Assert.Equal(cash, s.CashConfirmed);
        Assert.Equal(l - cash, s.GrainConfirmed);
        Assert.Equal(x.Amount, s.ExcessHeld);
        Assert.Equal(cash + (l - cash) + x.Amount, s.Sources.Sum(src => src.Requested));
        Assert.All(s.Sources, src => Assert.NotNull(src.CbsTransactionReference));

        // MIX-R010: the reservation's own figures are as they were reserved; history only grows.
        var r1 = await h.ReservationAsync(g.Reservation!.Id);
        Assert.Equal(g.Reservation.Amount, r1.Amount);
        Assert.Equal(g.Reservation.RequestedAmount, r1.RequestedAmount);
        Assert.Equal(g.Reservation.OutstandingAtReserve, r1.OutstandingAtReserve);
    }

    [Fact]
    public async Task MIX_025_rebuilding_from_the_same_records_gives_the_same_picture()
    {
        var h = await MixedHarness.StartAsync();
        await PostBothAsync(h, 100_000m, 150_000m);
        await h.ReconcileLoanAsync();
        var first = await h.SummaryAsync();

        // Read core banking again and rebuild: same figures, same sources, same cases.
        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        var second = await h.SummaryAsync();

        static string Figures(MixedRepaymentSummaryDto s) => JsonSerializer.Serialize(s with { AsOf = null, ProjectionVersion = null });
        Assert.Equal(Figures(first), Figures(second));
    }
}
