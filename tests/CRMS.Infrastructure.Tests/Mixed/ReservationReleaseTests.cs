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
/// The way out for a reservation that will never be posted (CRMS-LR-011 #15 §2 point 5, MX-H, MIX-026, MIX-029): a stale
/// reminder never holds the posting that cures it; staff release a reservation with two people through the LR-012 engine;
/// the portal's cancellation of a grain allocation releases its reservation; and a cured stale or over-cap reminder clears
/// by itself. Nothing is released while its posting is in flight or unknown.
/// </summary>
public class ReservationReleaseTests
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
    public async Task MX_RELEASE_two_people_release_a_stale_reservation_and_its_reminder_clears_at_once()
    {
        var h = await MixedHarness.StartAsync();
        var r = await StaleAsync(h, ReservationChannel.Cash, "BANK-RETURNED", 250_000m);

        var released = await h.ReleaseByTwoAsync(r.Id);
        Assert.True(released.IsSuccess, released.Error);

        Assert.Equal(RepaymentReservationStatus.Released, (await h.ReservationAsync(r.Id)).Status);
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);
        // Cleared in the same call, not on the next pass.
        Assert.DoesNotContain(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationStale
                                                            && e.Status == ServicingExceptionStatus.Open);
        var audit = await h.AuditAsync();
        Assert.Contains(audit, a => a.EntityId == r.Id && a.Action == ReservationReleaseService.RequestedAction && a.ActorUserId == ApprovalHarness.Requester);
        Assert.Contains(audit, a => a.EntityId == r.Id && a.Action == "Released" && a.ActorUserId == ApprovalHarness.FcChecker);
        // The loan can now settle without the reservation (MIX-026): it is no longer a blocker.
        Assert.DoesNotContain((await h.SummaryAsync()).SettlementBlockers, b => b.Contains("reservation"));
    }

    [Fact]
    public async Task MX_RELEASE_nothing_is_released_by_one_person_or_without_a_complete_approval_for_this_reservation()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-ONE", 100_000m);
        var r = o.Reservation!;

        // An administrator role gives nothing here.
        await using (var db = h.Ctx())
            Assert.True((await h.Release(db).RequestAsync(r.Id, "no reason", ApprovalHarness.Admin, "Ade Admin")).IsFailure);

        Domain.Common.Result<CreateApprovalRequestResult> asked;
        await using (var db = h.Ctx())
            asked = await h.Release(db).RequestAsync(r.Id, "Returned to the payer.", ApprovalHarness.Requester, "Rita Requester");
        Assert.True(asked.IsSuccess, asked.Error);

        // Not yet approved: refused, nothing released.
        await using (var db = h.Ctx())
            Assert.True((await h.Release(db).ReleaseApprovedAsync(r.Id, asked.Value.Id, 1, ApprovalHarness.FcChecker, "Funmi")).IsFailure);
        // A completed approval for something else is not this release.
        var other = await h.P.ApprovedAsync(ApprovalActionType.GrainOffset, 100_000m, "BANK-ONE");
        await using (var db = h.Ctx())
            Assert.True((await h.Release(db).ReleaseApprovedAsync(r.Id, other.Id, other.Version, ApprovalHarness.FcChecker, "Funmi")).IsFailure);
        Assert.Equal(RepaymentReservationStatus.Active, (await h.ReservationAsync(r.Id)).Status);

        // By default two more people sign it (FC maker, FC checker), and the person who asked is never one of them.
        Assert.Equal([ApprovalStage.FinancialControlMaker, ApprovalStage.FinancialControlChecker],
            ApprovalMatrixVersion.StartingRules().Single(x => x.Action == ApprovalActionType.ReservationRelease).Stages);
        await h.ApproveAsync(asked.Value.Id);
        await using (var db = h.Ctx())
        {
            var req = (await h.Approvals.Repo(db).ReadRequestAsync(asked.Value.Id))!;
            Assert.DoesNotContain(req.DecisionsOn(req.Version), d => d.DeciderUserId == ApprovalHarness.Requester);
            Assert.True((await h.Release(db).ReleaseApprovedAsync(r.Id, req.Id, req.Version, ApprovalHarness.FcChecker, "Funmi")).IsSuccess);
        }
        Assert.Equal(RepaymentReservationStatus.Released, (await h.ReservationAsync(r.Id)).Status);
    }

    [Fact]
    public async Task MX_RELEASE_a_collection_route_reservation_is_released_by_two_people_while_mixed_repayment_is_off()
    {
        // The LR-010-first rollout: the cash route on, mixed repayment off.
        var c = await Cash.CashHarness.StartAsync();
        var h = c.M;
        Assert.True((await c.ImportAsync(Cash.CashHarness.Csv(Cash.CashHarness.Row("REL-1", 70_000m, payRef: c.FacilityReference)))).IsSuccess);
        var line = await c.LineAsync("REL-1");
        Assert.True((await c.PutForwardAsync(line.Id)).IsSuccess);
        var r = Assert.Single(await c.ReservationsAsync());
        Assert.Equal(RepaymentReservationStatus.Active, r.Status);

        var released = await h.ReleaseByTwoAsync(r.Id);
        Assert.True(released.IsSuccess, released.Error);
        Assert.Equal(RepaymentReservationStatus.Released, (await h.ReservationAsync(r.Id)).Status);
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);
    }

    [Fact]
    public async Task MX_RELEASE_a_reservation_whose_posting_is_unknown_is_never_released()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-UNKNOWN", 100_000m);
        var real = h.Sim.CreateFineractDirectService();
        var lost = new ScriptedCoreBanking(real);
        lost.OnPost = r =>
        {
            lost.ReadsDown = true;
            return Task.FromResult(ScriptedCoreBanking.Lost(r));
        };
        await h.PostAsync(o.Reservation!, lost);

        var released = await h.ReleaseByTwoAsync(o.Reservation!.Id);
        Assert.True(released.IsFailure);
        Assert.Equal(RepaymentReservationStatus.Active, (await h.ReservationAsync(o.Reservation.Id)).Status);
    }

    [Fact]
    public async Task MIX_029_an_over_cap_difference_holds_the_loan_but_not_the_release_that_cures_it()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var grain = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-OVERCAP", decimal.Round(l * 0.6m, 2));
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, decimal.Round(l * 0.7m, 2), null, paymentType: SimPaymentType.Cash);
        await h.CoordinateAsync();
        Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationOverCap
                                                     && e.Status == ServicingExceptionStatus.Open);

        var released = await h.ReleaseByTwoAsync(grain.Reservation!.Id);
        Assert.True(released.IsSuccess, released.Error);
        Assert.DoesNotContain(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationOverCap
                                                            && e.Status == ServicingExceptionStatus.Open);
        // The portal comes back for what is left, and it posts.
        var smaller = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-OVERCAP-2", h.Owed);
        Assert.Equal(ReservationDecision.Reserved, smaller.Decision);
        Assert.True((await h.PostAsync(smaller.Reservation!)).IsSuccess);
        Assert.Equal(0m, h.Owed);
    }


    private static async Task<PortalServicingResult<ReservationCancelDto>> CancelAsync(MixedHarness h, string allocationId, string facId = MixedHarness.Borrower)
    {
        await using var db = h.Ctx();
        return await h.PortalCancel(db).Handle(new CancelPortalGrainReservationCommand(h.FacilityReference, allocationId,
            new PortalGrainCancellationRequest(facId, "Allocation cancelled by the FAC.")));
    }

    [Fact]
    public async Task MIX_026_the_portal_cancelling_an_allocation_releases_its_reservation_once()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Grain, "PORTAL-CANCEL-1", 400_000m);

        var first = await CancelAsync(h, "PORTAL-CANCEL-1");
        var again = await CancelAsync(h, "PORTAL-CANCEL-1");

        Assert.Equal(ReservationCancelDto.Released, first.Data!.Decision);
        Assert.Equal(ReservationCancelDto.AlreadyReleased, again.Data!.Decision);
        Assert.Equal(RepaymentReservationStatus.Released, (await h.ReservationAsync(o.Reservation!.Id)).Status);
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);
        Assert.Single(await h.AuditAsync(), a => a.EntityId == o.Reservation.Id && a.Action == "Released");
    }

    [Fact]
    public async Task MIX_014_the_portal_cannot_release_a_reservation_whose_offset_is_unknown_or_applied()
    {
        var h = await MixedHarness.StartAsync();
        var applied = await h.ReserveAsync(ReservationChannel.Grain, "PORTAL-APPLIED", 100_000m);
        Assert.True((await h.PostAsync(applied.Reservation!)).IsSuccess);
        await h.CoordinateAsync();
        var unknown = await h.ReserveAsync(ReservationChannel.Grain, "PORTAL-UNKNOWN", 100_000m);
        var real = h.Sim.CreateFineractDirectService();
        var lost = new ScriptedCoreBanking(real);
        lost.OnPost = async r =>
        {
            await real.PostLoanTransactionAsync(r);
            lost.ReadsDown = true;
            return ScriptedCoreBanking.Lost(r);
        };
        await h.PostAsync(unknown.Reservation!, lost);

        var u = await CancelAsync(h, "PORTAL-UNKNOWN");
        var a = await CancelAsync(h, "PORTAL-APPLIED");
        Assert.Equal(ReservationCancelDto.NotReleased, u.Data!.Decision);
        Assert.Equal(ReservationCancelDto.NotReleased, a.Data!.Decision);
        Assert.Contains("reversal", a.Data.Message);
        Assert.NotEqual(RepaymentReservationStatus.Released, (await h.ReservationAsync(unknown.Reservation!.Id)).Status);
        Assert.Equal(RepaymentReservationStatus.Consumed, (await h.ReservationAsync(applied.Reservation!.Id)).Status);
    }

    [Fact]
    public async Task MIX_024_another_FACs_cancellation_or_an_unknown_allocation_releases_nothing()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Grain, "PORTAL-MINE", 100_000m);

        var otherFac = await CancelAsync(h, "PORTAL-MINE", facId: "FAC-2");
        var unknown = await CancelAsync(h, "PORTAL-NOPE");
        h.Switches.On.Remove(FinancialSwitchNames.MixedRepaymentEnabled);
        var off = await CancelAsync(h, "PORTAL-MINE");

        Assert.Equal(PortalServicingRefusal.NotFound, otherFac.Refusal);
        Assert.Equal(ReservationCancelDto.NotFound, unknown.Data!.Decision);
        Assert.Equal(PortalServicingRefusal.NotEnabled, off.Refusal);
        Assert.Equal(RepaymentReservationStatus.Active, (await h.ReservationAsync(o.Reservation!.Id)).Status);
    }
}
