using CRMS.Application.Approvals;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Approvals;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Tests.Posting;

namespace CRMS.Infrastructure.Tests.Mixed;

/// <summary>
/// Stage H (CRMS-LR-011 MX-H, MIX-029, MIX-027): the loan's reservations against core banking, every pass, from stored
/// state and core banking's answer only, so a restart resumes where it stopped. A difference is held in the one exception
/// register and holds the loan's money approvals until it is resolved.
/// </summary>
public class MixedReconciliationTests
{
    [Fact]
    public async Task MIX_029_reservations_above_what_core_banking_now_says_is_owed_are_held_and_hold_the_loan()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var grain = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-029", decimal.Round(l * 0.6m, 2));
        // The nightly debit or a teller takes most of the loan in core banking, bypassing the reservation.
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, decimal.Round(l * 0.7m, 2), null, paymentType: SimPaymentType.Cash);

        var counts = await h.CoordinateAsync();
        Assert.True(counts.ExceptionsRaised > 0);
        var x = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationOverCap);
        Assert.Equal(ServicingExceptionStatus.Open, x.Status);

        // A money approval on the loan is held while the difference is open (MC-024).
        var approval = await h.P.ApprovedAsync(ApprovalActionType.GrainOffset, 1_000m, "ALLOC-HELD");
        Assert.Equal(ApprovalGateOutcome.ReconciliationHold,
            (await h.Approvals.VerifyAsync(approval.Id, approval.Version, 1_000m, h.FacilityId, ApprovalActionType.GrainOffset)).Outcome);

        // The source that no longer fits is released; the difference clears on the next pass.
        await using (var db = h.Ctx())
            Assert.True((await h.Reservations(db).ReleaseAsync(grain.Reservation!.Id, "Cut by the portal after the teller payment.", "Femi FC Maker")).Ok);
        var after = await h.CoordinateAsync();
        Assert.True(after.ExceptionsCleared > 0);
        Assert.DoesNotContain(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationOverCap
                                                            && e.Status == ServicingExceptionStatus.Open);
    }

    [Fact]
    public async Task MX_H_a_reservation_left_unposted_past_the_alert_time_is_raised_and_clears_once_released()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-STALE", 100_000m);
        await h.CoordinateAsync();
        Assert.DoesNotContain(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationStale);

        h.Clock.Now = h.Clock.Now.AddHours(73);
        await h.CoordinateAsync();
        var stale = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationStale);
        Assert.Equal(ServicingExceptionStatus.Open, stale.Status);

        await using (var db = h.Ctx())
            Assert.True((await h.Reservations(db).ReleaseAsync(o.Reservation!.Id, "Never posted.", "Femi FC Maker")).Ok);
        await h.CoordinateAsync();
        Assert.NotEqual(ServicingExceptionStatus.Open, (await h.ExceptionsAsync()).Single(e => e.Id == stale.Id).Status);
    }

    [Fact]
    public async Task MX_H_core_banking_applying_a_different_amount_from_the_reservation_is_held()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-DIFF", 200_000m);
        var real = h.Sim.CreateFineractDirectService();
        var cbs = new ScriptedCoreBanking(real)
        {
            OnPost = r => real.PostLoanTransactionAsync(r with { Amount = r.Amount - 1_000m }),
        };
        Assert.True((await h.PostAsync(o.Reservation!, cbs)).IsSuccess);
        await h.CoordinateAsync(cbs);

        var x = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationMismatch);
        Assert.Contains("199,000.00", x.Actual);
    }

    [Fact]
    public async Task MX_H_a_mismatch_survives_the_nightly_reconciling_read_and_keeps_holding_the_loan()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-DIFF-NIGHT", 200_000m);
        var real = h.Sim.CreateFineractDirectService();
        var cbs = new ScriptedCoreBanking(real) { OnPost = r => real.PostLoanTransactionAsync(r with { Amount = r.Amount - 1_000m }) };
        Assert.True((await h.PostAsync(o.Reservation!, cbs)).IsSuccess);
        await h.CoordinateAsync(cbs);
        var x = Assert.Single(await h.ExceptionsAsync(), e => e.ExceptionType == ServicingExceptionType.MixedReservationMismatch);

        // The read-back never looks at reservations: its pass must not clear what the coordination raised.
        await h.ReconcileLoanAsync();
        await h.ReconcileLoanAsync();
        Assert.Equal(ServicingExceptionStatus.Open, (await h.ExceptionsAsync()).Single(e => e.Id == x.Id).Status);
        var approval = await h.P.ApprovedAsync(ApprovalActionType.ManualCollectionMatch, 1_000m, "BANK-AFTER");
        Assert.Equal(ApprovalGateOutcome.ReconciliationHold,
            (await h.Approvals.VerifyAsync(approval.Id, approval.Version, 1_000m, h.FacilityId, ApprovalActionType.ManualCollectionMatch)).Outcome);
    }

    [Fact]
    public async Task MX_H_stale_and_over_cap_are_not_cleared_by_the_nightly_read_while_the_condition_lasts()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-NIGHT", decimal.Round(l * 0.6m, 2));
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, decimal.Round(l * 0.7m, 2), null, paymentType: SimPaymentType.Cash);
        h.Clock.Now = h.Clock.Now.AddHours(73);
        await h.CoordinateAsync();
        var raised = (await h.ExceptionsAsync()).Where(e => e.ExceptionType is ServicingExceptionType.MixedReservationStale
            or ServicingExceptionType.MixedReservationOverCap).ToList();
        Assert.Equal(2, raised.Count);

        await h.ReconcileLoanAsync();
        await h.CoordinateAsync();
        // Same rows, still open: no flapping into new ids.
        foreach (var x in raised)
            Assert.Equal(ServicingExceptionStatus.Open, (await h.ExceptionsAsync()).Single(e => e.Id == x.Id).Status);
        Assert.Equal(2, (await h.ExceptionsAsync()).Count(e => e.ExceptionType is ServicingExceptionType.MixedReservationStale
            or ServicingExceptionType.MixedReservationOverCap));
    }

    [Theory]
    [InlineData(ServicingExceptionType.MixedReservationStale)]
    [InlineData(ServicingExceptionType.MixedReservationMismatch)]
    [InlineData(ServicingExceptionType.MixedReservationOverCap)]
    public void MX_H_mixed_checks_never_clear_themselves_on_a_read(ServicingExceptionType type) =>
        Assert.False(CRMS.Application.Servicing.ServicingReconciliationRules.ClearsItself(type));

    [Fact]
    public async Task MIX_027_a_restart_mid_posting_recovers_from_stored_state_and_consumes_once()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-027", 300_000m);
        // Core banking commits the offset, then the answer is lost and core banking cannot be read: the host stops there.
        var real = h.Sim.CreateFineractDirectService();
        var dying = new ScriptedCoreBanking(real);
        dying.OnPost = async r =>
        {
            await real.PostLoanTransactionAsync(r);
            dying.ReadsDown = true;
            return ScriptedCoreBanking.Lost(r);
        };
        await h.PostAsync(o.Reservation!, dying); // answered "core banking could not be read"
        var postingId = (await h.ReservationAsync(o.Reservation!.Id)).PostingInstructionId!.Value;
        Assert.Equal(PostingStatus.Unknown, (await h.PostingAsync(postingId)).Status);
        await h.CoordinateAsync(dying);
        Assert.Equal(RepaymentReservationStatus.Active, (await h.ReservationAsync(o.Reservation!.Id)).Status);

        // A new host picks up: the posting worker reads the loan back, the coordination consumes the reservation, once.
        await h.PostingWorkAsync();
        await h.CoordinateAsync();
        await h.CoordinateAsync();

        Assert.Equal(PostingStatus.Confirmed, (await h.PostingAsync(postingId)).Status);
        Assert.Equal(RepaymentReservationStatus.Consumed, (await h.ReservationAsync(o.Reservation.Id)).Status);
        Assert.Single(h.P.CbsRepayments());
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);
        Assert.Single(await h.AuditAsync(), a => a.EntityId == o.Reservation.Id && a.Action == "Consumed");
    }

    [Fact]
    public async Task MIX_013_core_banking_reached_by_another_channel_first_stops_the_posting_before_it_overpays()
    {
        var h = await MixedHarness.StartAsync();
        var l = h.Owed;
        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-NIGHT", l);
        // The nightly debit collects everything before the CRMS's posting is sent.
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, l, null, paymentType: SimPaymentType.Cash);

        Assert.True((await h.PostAsync(o.Reservation!)).IsFailure);
        Assert.Equal(SimLoanStatus.Closed, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        Assert.Single(h.Sim.TransactionsOf(h.P.Loan.Id), t => t.Type == SimTransactionType.Repayment);
    }
}
