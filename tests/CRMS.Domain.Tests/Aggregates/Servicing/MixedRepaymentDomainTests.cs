using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Domain.Tests.Aggregates.Servicing;

/// <summary>
/// CRMS-LR-011's records on their own: the per-loan reservation total holds to its cap and never goes below zero, a
/// reservation is numbered in the order it was accepted and never moves once closed, and an excess case takes only the
/// treatments its kind allows, one step at a time.
/// </summary>
public class MixedRepaymentDomainTests
{
    private static readonly DateTime At = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Loan = Guid.NewGuid();

    private static RepaymentReservation Make(string key, decimal amount, decimal outstanding, decimal? requested = null,
        ReservationChannel channel = ReservationChannel.Cash) =>
        RepaymentReservation.Make(Loan, channel, key, amount, "NGN", "FirstToReserve", 1, "FullOutstanding v1", outstanding, 0m, At,
            requestedAmount: requested);

    [Fact]
    public void MX_CALC_the_ledger_takes_reservations_up_to_what_is_owed_and_no_further()
    {
        var ledger = new FacilityReservationLedger(Loan);
        Assert.True(ledger.Add(Make("A", 7_000_000m, 10_000_000m), At).IsSuccess);
        Assert.Equal(3_000_000m, ledger.Available(10_000_000m));
        Assert.True(ledger.Add(Make("B", 6_000_000m, 10_000_000m), At).IsFailure);
        Assert.True(ledger.Add(Make("C", 3_000_000m, 10_000_000m), At).IsSuccess);
        Assert.Equal(10_000_000m, ledger.ActiveTotal);
        Assert.Equal(0m, ledger.Available(10_000_000m));
        Assert.Equal(0m, ledger.Available(9_000_000m)); // never negative (MIX-R009)
        Assert.True(ledger.ActiveTotal <= ledger.CapAmount);
    }

    [Fact]
    public void MX_PRIO_reservations_are_numbered_in_the_order_the_ledger_accepted_them()
    {
        var ledger = new FacilityReservationLedger(Loan);
        var a = Make("A", 1m, 10m);
        var b = Make("B", 1m, 10m);
        ledger.Add(a, At);
        ledger.Add(b, At);
        Assert.Equal(1, a.Sequence);
        Assert.Equal(2, b.Sequence);
        Assert.Equal(2, ledger.LastSequence);
    }

    [Fact]
    public void MX_D_consuming_lowers_the_cap_with_the_total_releasing_frees_the_room()
    {
        var ledger = new FacilityReservationLedger(Loan);
        var a = Make("A", 4m, 10m);
        var b = Make("B", 6m, 10m);
        ledger.Add(a, At);
        ledger.Add(b, At);
        a.Consume("applied", At);
        ledger.Remove(a, At);
        Assert.Equal(6m, ledger.ActiveTotal);
        Assert.Equal(6m, ledger.CapAmount);
        b.Release("refused", At);
        ledger.Remove(b, At);
        Assert.Equal(0m, ledger.ActiveTotal);
        Assert.Equal(0, ledger.ActiveCount);
    }

    [Fact]
    public void MIX_028_a_closed_reservation_never_moves_again()
    {
        var r = Make("A", 5m, 10m);
        r.Release("cancelled", At);
        r.Consume("late success", At.AddMinutes(1));
        Assert.Equal(RepaymentReservationStatus.Released, r.Status);
        Assert.True(r.AttachPosting(Guid.NewGuid()).IsFailure);
    }

    [Fact]
    public void MX_E_one_reservation_is_carried_by_one_posting()
    {
        var r = Make("A", 5m, 10m);
        var first = Guid.NewGuid();
        Assert.True(r.AttachPosting(first).IsSuccess);
        Assert.True(r.AttachPosting(first).IsSuccess);
        Assert.True(r.AttachPosting(Guid.NewGuid()).IsFailure);
    }

    [Fact]
    public void MX_REV_a_reversal_is_recorded_once_on_a_consumed_reservation_and_reopens_nothing()
    {
        var r = Make("A", 5m, 10m);
        Assert.False(r.MarkReversed(At));
        r.Consume("applied", At);
        Assert.True(r.MarkReversed(At));
        Assert.False(r.MarkReversed(At));
        Assert.Equal(RepaymentReservationStatus.Consumed, r.Status);
    }

    [Fact]
    public void MX_EX2_the_cut_is_what_the_source_asked_for_beyond_what_it_was_given()
    {
        var r = Make("G", 3_000_000m, 3_000_000m, requested: 6_000_000m, channel: ReservationChannel.Grain);
        Assert.Equal(3_000_000m, r.CutAmount);
    }

    [Fact]
    public void MX_XGRAIN_excess_grain_is_held_by_policy_and_takes_no_proposed_treatment()
    {
        var c = ExcessValueCase.Detect(Loan, "RHS-1", ExcessValueType.Grain, "SRC:Grain:G", 3_000_000m, "NGN", At).Value;
        foreach (var t in Enum.GetValues<ExcessTreatment>())
            Assert.True(c.CheckTreatment(t).IsFailure);
        Assert.True(c.HoldByPolicy("ExcessGrain CutAndHold v1", At).IsSuccess);
        Assert.Equal(ExcessCaseStatus.Held, c.Status);
        Assert.False(c.IsOpen);
    }

    [Fact]
    public void MX_OVERPAID_an_overpayment_can_only_be_refunded()
    {
        var c = ExcessValueCase.Detect(Loan, "RHS-1", ExcessValueType.Overpayment, "OVERPAID:1", 50m, "NGN", At).Value;
        Assert.True(c.CheckTreatment(ExcessTreatment.Refund).IsSuccess);
        Assert.True(c.CheckTreatment(ExcessTreatment.Suspense).IsFailure);
        Assert.True(c.HoldByPolicy("x", At).IsFailure);
    }

    [Fact]
    public void MX_XCASH_a_cash_case_moves_open_to_proposed_to_approved_to_resolved_and_back_to_open_if_refused()
    {
        var c = ExcessValueCase.Detect(Loan, "RHS-1", ExcessValueType.Cash, "SRC:Cash:B", 50m, "NGN", At).Value;
        Assert.True(c.Resolve("too soon", At).IsFailure);
        Assert.True(c.Propose(ExcessTreatment.Suspense, Guid.NewGuid(), Guid.NewGuid(), "Rita", At).IsSuccess);
        Assert.True(c.Propose(ExcessTreatment.Refund, Guid.NewGuid(), Guid.NewGuid(), "Rita", At).IsFailure);
        Assert.True(c.Withdraw("rejected", At).IsSuccess);
        Assert.Equal(ExcessCaseStatus.Open, c.Status);
        Assert.True(c.Propose(ExcessTreatment.AdvancePayment, Guid.NewGuid(), Guid.NewGuid(), "Rita", At).IsSuccess);
        Assert.True(c.MarkApproved(1, At).IsSuccess);
        Assert.True(c.Resolve("done", At).IsSuccess);
        Assert.Equal(ExcessCaseStatus.Resolved, c.Status);
    }

    [Fact]
    public void MIX_R009_an_excess_case_is_for_more_than_zero_in_two_decimal_places()
    {
        Assert.True(ExcessValueCase.Detect(Loan, "R", ExcessValueType.Cash, "k", 0m, "NGN", At).IsFailure);
        Assert.True(ExcessValueCase.Detect(Loan, "R", ExcessValueType.Cash, "k", 1.001m, "NGN", At).IsFailure);
    }
}
