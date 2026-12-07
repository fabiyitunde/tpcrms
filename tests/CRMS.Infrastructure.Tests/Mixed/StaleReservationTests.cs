using CRMS.Application.Approvals;
using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;

namespace CRMS.Infrastructure.Tests.Mixed;
/// <summary>
/// The stale reminder (CRMS-LR-011 MX-H): a reservation left unposted past the alert time is raised in the register, but it
/// is the CRMS's own reminder, not a difference with core banking, so it never holds the posting that cures it, other
/// money on the loan or new reservations; and it clears by itself once its reservation is posted, released or consumed.
/// </summary>
public class StaleReservationTests
{
    private static async Task<RepaymentReservation> StaleAsync(MixedHarness h, ReservationChannel channel, string key, decimal amount)
    {
        var o = await h.ReserveAsync(channel, key, amount);
        Assert.True(o.Accepted, o.Message);
        h.Clock.Now = h.Clock.Now.AddHours(73);
        await h.CoordinateAsync();
        Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationStale
                                                     && e.Status == ServicingExceptionStatus.Open);
        return o.Reservation!;
    }

    [Fact]
    public async Task MX_H_a_stale_reservation_can_still_be_posted_and_the_reminder_then_clears()
    {
        var h = await MixedHarness.StartAsync();
        var r = await StaleAsync(h, ReservationChannel.Grain, "ALLOC-SLOW", 300_000m);

        // The FC approval took longer than the alert time: the reminder must not hold the very posting that cures it.
        var posted = await h.PostAsync(r);
        Assert.True(posted.IsSuccess, posted.Error);
        await h.CoordinateAsync();

        Assert.Equal(RepaymentReservationStatus.Consumed, (await h.ReservationAsync(r.Id)).Status);
        Assert.DoesNotContain(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationStale
                                                            && e.Status == ServicingExceptionStatus.Open);
    }

    [Fact]
    public async Task MX_H_a_stale_reminder_holds_neither_other_money_approvals_nor_new_reservations()
    {
        var h = await MixedHarness.StartAsync();
        await StaleAsync(h, ReservationChannel.Cash, "BANK-SLOW", 100_000m);

        var approval = await h.P.ApprovedAsync(ApprovalActionType.GrainOffset, 1_000m, "ALLOC-OTHER");
        Assert.Equal(ApprovalGateOutcome.Eligible,
            (await h.Approvals.VerifyAsync(approval.Id, approval.Version, 1_000m, h.FacilityId, ApprovalActionType.GrainOffset)).Outcome);
        var other = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-OTHER", 1_000m);
        Assert.Equal(ReservationDecision.Reserved, other.Decision);
    }

    [Fact]
    public async Task MX_H_a_stale_reminder_clears_once_its_reservation_is_handed_to_core_banking()
    {
        var h = await MixedHarness.StartAsync();
        var r = await StaleAsync(h, ReservationChannel.Cash, "BANK-QUEUED", 100_000m);
        // Raised and queued (not yet sent): the posting's own checks follow it from here.
        Assert.True((await h.PostAsync(r, sendNow: false)).IsSuccess);
        await h.CoordinateAsync();
        Assert.DoesNotContain(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationStale
                                                            && e.Status == ServicingExceptionStatus.Open);
    }

    [Fact]
    public async Task MX_H_a_reminder_on_a_loan_whose_last_reservation_was_released_is_still_followed()
    {
        var h = await MixedHarness.StartAsync();
        var r = await StaleAsync(h, ReservationChannel.Cash, "BANK-LAST", 100_000m);
        // Released outside the release service (as an older build or a direct call would): the reminder is still open.
        await using (var db = h.Ctx())
            Assert.True((await h.Reservations(db).ReleaseAsync(r.Id, "Returned.", "Funmi FC Checker")).Ok);
        await using (var db = h.Ctx())
            Assert.Contains(h.FacilityId, await new Persistence.Repositories.Servicing.RepaymentReservationRepository(db).GetFacilityIdsToCoordinateAsync(50));
        await h.CoordinateAsync();
        Assert.DoesNotContain(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationStale
                                                            && e.Status == ServicingExceptionStatus.Open);
    }

    // ── The portal cancels a grain allocation (#15 §2 point 5) ───────────────────────────────────
}
