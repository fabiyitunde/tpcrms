using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Mixed;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Posting;
using System.Net;

namespace CRMS.Infrastructure.Tests.Mixed;

/// <summary>
/// CRMS-LR-011 (CRMSQA#15) end to end: a cash source and a grain source register on one RH-SHF loan, are verified,
/// reserved against core banking's live outstanding, posted once each through the LR-013 orchestrator as FT-004
/// components, and consumed with core banking's own split. One balance, core banking's; no channel keeps its own.
/// </summary>
public class MixedRepaymentTests
{
    private static async Task<(MixedHarness H, RepaymentReservation R, FinancialPostingInstruction I)> ReserveAndPostAsync(MixedHarness h,
        ReservationChannel channel, string key, decimal amount)
    {
        var o = await h.ReserveAsync(channel, key, amount);
        Assert.True(o.Accepted, o.Message);
        var posted = await h.PostAsync(o.Reservation!);
        Assert.True(posted.IsSuccess, posted.Error);
        await h.CoordinateAsync();
        return (h, await h.ReservationAsync(o.Reservation!.Id), await h.PostingAsync(posted.Value.Id));
    }

    [Fact]
    public async Task MIX_001_a_cash_only_repayment_is_posted_once_and_allocated_by_core_banking()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        var (_, r, i) = await ReserveAndPostAsync(h, ReservationChannel.Cash, "BANK-001", 1_000_000m);

        Assert.Equal(owed - 1_000_000m, h.Owed);
        Assert.Equal(RepaymentReservationStatus.Consumed, r.Status);
        Assert.Equal(FinancialTransactionType.MixedRepayment, i.TransactionType);
        Assert.Equal(PostingComponent.Cash, i.Component);
        Assert.Equal(PostingReconciliationStatus.Reconciled, i.ReconciliationStatus);
        Assert.Equal(1_000_000m, (await h.SummaryAsync()).CashConfirmed);
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);
    }

    [Fact]
    public async Task MIX_002_a_grain_only_repayment_is_posted_once_and_allocated_by_core_banking()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        var (_, r, i) = await ReserveAndPostAsync(h, ReservationChannel.Grain, "ALLOC-002", 2_000_000m);

        Assert.Equal(owed - 2_000_000m, h.Owed);
        Assert.Equal(RepaymentReservationStatus.Consumed, r.Status);
        Assert.Equal(PostingComponent.Grain, i.Component);
        Assert.Equal(PostingSourceSystem.RhshfPortal, i.SourceSystem);
        var s = await h.SummaryAsync();
        Assert.Equal(2_000_000m, s.GrainConfirmed);
        Assert.Equal(0m, s.CashConfirmed);
    }

    [Fact]
    public async Task MIX_002_a_grain_component_posts_with_the_GMP_offset_payment_type_and_the_portal_is_told_grain()
    {
        var h = await MixedHarness.StartAsync();
        var (_, _, cash) = await ReserveAndPostAsync(h, ReservationChannel.Cash, "BANK-PT", 500_000m);
        var (_, _, grain) = await ReserveAndPostAsync(h, ReservationChannel.Grain, "ALLOC-PT", 2_000_000m);
        await h.ReconcileLoanAsync();

        // Each channel posts with its own mapping: grain with the grain offset's (GMP offset), cash with FT-004's.
        Assert.Equal(SimPaymentType.GmpOffset.Id, grain.CbsPaymentTypeId);
        Assert.Equal(SimPaymentType.Cash.Id, cash.CbsPaymentTypeId);
        var txns = h.Sim.TransactionsOf(h.P.Loan.Id);
        Assert.Equal(SimPaymentType.GmpOffset.Id, txns.Single(t => t.ExternalId == grain.IdempotencyKey).PaymentType!.Id);
        Assert.Equal(SimPaymentType.Cash.Id, txns.Single(t => t.ExternalId == cash.IdempotencyKey).PaymentType!.Id);

        // The mirror and the portal see grain as grain.
        await using (var db = h.Ctx())
        {
            var ev = db.LoanFinancialEvents.Single(e => e.FacilityId == h.FacilityId && e.ExternalId == grain.IdempotencyKey && e.Revision == 0);
            Assert.Equal(RepaymentChannel.GrainOffset, ev.Channel);
        }
        var confirmed = (await h.PortalEventsAsync()).Where(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed)
            .Select(e => System.Text.Json.JsonDocument.Parse(e.PayloadJson).RootElement.GetProperty("repayment"))
            .Single(r => r.GetProperty("externalId").GetString() == grain.IdempotencyKey);
        Assert.Equal("GRAIN", confirmed.GetProperty("source").GetString());
        Assert.Equal("GRAIN_OFFSET", confirmed.GetProperty("channel").GetString());
    }

    [Fact]
    public async Task MIX_003_and_MIX_R001_mixed_cash_and_grain_end_in_one_reconciled_balance_core_banking_holds()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        await ReserveAndPostAsync(h, ReservationChannel.Cash, "BANK-003", 1_500_000m);
        await ReserveAndPostAsync(h, ReservationChannel.Grain, "ALLOC-003", 2_500_000m);
        await h.ReconcileLoanAsync();

        var s = await h.SummaryAsync();
        Assert.Equal(1_500_000m, s.CashConfirmed);
        Assert.Equal(2_500_000m, s.GrainConfirmed);
        // One balance: the CRMS shows core banking's outstanding, worked out by no channel of its own.
        Assert.Equal(h.Owed, s.Outstanding);
        Assert.Equal(owed - 4_000_000m, s.Outstanding);
        Assert.Equal(nameof(ServicingReconciliationStatus.Clean), s.ReconciliationStatus);
        Assert.Equal(0m, s.CashPending + s.GrainPending);
    }

    [Fact]
    public async Task MIX_004_a_partial_cash_repayment_leaves_the_rest_owed()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        await ReserveAndPostAsync(h, ReservationChannel.Cash, "BANK-004", 250_000m);
        Assert.Equal(owed - 250_000m, h.Owed);
        Assert.Equal(SimLoanStatus.Active, h.Sim.FindLoan(h.P.Loan.Id)!.Status);
        await h.ReconcileLoanAsync();
        Assert.Equal(owed - 250_000m, (await h.SummaryAsync()).Outstanding);
    }

    [Fact]
    public async Task MIX_005_a_partial_grain_offset_leaves_the_rest_owed()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        await ReserveAndPostAsync(h, ReservationChannel.Grain, "ALLOC-005", 300_000m);
        await h.ReconcileLoanAsync();
        Assert.Equal(owed - 300_000m, h.Owed);
        Assert.Equal(owed - 300_000m, (await h.SummaryAsync()).Outstanding);
    }

    [Fact]
    public async Task MIX_017_a_source_naming_another_loan_is_refused()
    {
        var h = await MixedHarness.StartAsync();
        await using var db = h.Ctx();
        var wrongReference = await h.Reservations(db).ReserveAsync(h.Request(ReservationChannel.Cash, "BANK-017", 100_000m,
            facilityReference: "RHS-NOT-THIS-ONE"));
        var unknown = await h.Reservations(db).ReserveAsync(h.Request(ReservationChannel.Cash, "BANK-017B", 100_000m, facilityId: Guid.NewGuid()));
        var otherTrack = await h.Reservations(db).ReserveAsync(h.Request(ReservationChannel.Cash, "BANK-017C", 100_000m, facilityId: h.P.OtherFacilityId));

        Assert.Equal(ReservationDecision.Refused, wrongReference.Decision);
        Assert.Equal(ReservationDecision.Refused, unknown.Decision);
        Assert.Equal(ReservationDecision.Refused, otherTrack.Decision);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task MIX_018_a_source_naming_another_borrower_is_refused()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-018", 100_000m, borrower: "FAC-2");
        Assert.Equal(ReservationDecision.Refused, o.Decision);
        Assert.Contains("another borrower", o.Message);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task MIX_019_a_source_in_another_currency_is_held_and_nothing_reserved()
    {
        var h = await MixedHarness.StartAsync();
        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-019", 100_000m, currency: "USD");
        Assert.Equal(ReservationDecision.Held, o.Decision);
        Assert.Contains("USD", o.Message);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task MX_A_and_MX_B_a_source_is_registered_under_its_own_id_and_only_once_verified()
    {
        var h = await MixedHarness.StartAsync();
        var pending = await h.ReserveAsync(ReservationChannel.Cash, "BANK-MXB", 100_000m, verified: null);
        Assert.Equal(ReservationDecision.Held, pending.Decision);
        Assert.Empty(await h.ReservationsAsync());

        var verified = await h.ReserveAsync(ReservationChannel.Cash, "BANK-MXB", 100_000m);
        Assert.Equal(ReservationDecision.Reserved, verified.Decision);
        var r = Assert.Single(await h.ReservationsAsync());
        Assert.Equal("BANK-MXB", r.SourceKey);
        Assert.Equal("Cash-REF-BANK-MXB", r.SourceReference);
        Assert.Equal("verified", r.VerificationReference);
        Assert.Equal(MixedHarness.Borrower, r.BorrowerId);
    }

    [Fact]
    public async Task MX_C_a_loan_with_an_open_reconciliation_difference_reserves_nothing()
    {
        var h = await MixedHarness.StartAsync();
        h.Sim.Repay(h.P.Loan.Id, h.Sim.Today, h.Owed + 10_000m, null, paymentType: SimPaymentType.Cash); // overpaid at a branch
        await h.ReconcileLoanAsync();
        Assert.Contains(await h.ExceptionsAsync(), x => x.Status == ServicingExceptionStatus.Open);

        var o = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-MXC", 100_000m);
        Assert.NotEqual(ReservationDecision.Reserved, o.Decision);
        Assert.Empty(await h.ReservationsAsync());
    }

    [Fact]
    public async Task MX_D_and_MIX_R005_a_reservation_is_durable_and_reduces_nothing_before_posting()
    {
        var h = await MixedHarness.StartAsync();
        await h.ReconcileLoanAsync();
        var owed = h.Owed;
        var before = await h.SummaryAsync();

        var o = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-MXD", 400_000m);
        Assert.Equal(ReservationDecision.Reserved, o.Decision);

        // Read from a fresh context: it was saved, not held in memory.
        var r = await h.ReservationAsync(o.Reservation!.Id);
        Assert.Equal(RepaymentReservationStatus.Active, r.Status);
        Assert.Equal(owed, h.Owed);
        var after = await h.SummaryAsync();
        Assert.Equal(before.Outstanding, after.Outstanding);
        Assert.Equal(400_000m, after.GrainPending);
        Assert.Equal(0m, after.TotalConfirmed);
    }

    [Fact]
    public async Task MX_E_a_component_reaches_core_banking_only_through_the_orchestrator_under_its_own_reference()
    {
        var h = await MixedHarness.StartAsync();
        var (_, r, i) = await ReserveAndPostAsync(h, ReservationChannel.Cash, "BANK-MXE", 200_000m);

        var tx = Assert.Single(h.P.CbsRepayments());
        Assert.Equal(i.IdempotencyKey, tx.ExternalId);
        Assert.Equal(i.Id, r.PostingInstructionId);
        Assert.Equal(FinancialTransactionType.MixedRepayment, i.TransactionType);
        Assert.NotNull(i.ApprovalRequestId);
        Assert.Equal(PostingApprovalStatus.Verified, i.ApprovalStatus);
    }

    [Fact]
    public async Task MX_F_and_MIX_R003_a_consumed_reservation_carries_core_bankings_split()
    {
        var h = await MixedHarness.StartAsync();
        var (_, cash, ci) = await ReserveAndPostAsync(h, ReservationChannel.Cash, "BANK-MXF", 120_000m);
        var (_, grain, gi) = await ReserveAndPostAsync(h, ReservationChannel.Grain, "ALLOC-MXF", 130_000m);

        foreach (var (r, i) in new[] { (cash, ci), (grain, gi) })
        {
            Assert.Equal(i.ExternalTransactionReference, r.CbsTransactionReference);
            var tx = h.Sim.TransactionsOf(h.P.Loan.Id).Single(t => t.Id.ToString() == r.CbsTransactionReference);
            // Core banking's waterfall, not the CRMS's: the split is the one core banking made.
            Assert.Equal(tx.PrincipalPortion, r.PrincipalPortion);
            Assert.Equal(tx.InterestPortion, r.InterestPortion);
            Assert.Equal(r.Amount, r.PrincipalPortion + r.InterestPortion + r.FeePortion + r.PenaltyPortion);
        }
    }

    [Fact]
    public async Task MIX_014_a_posting_whose_answer_is_lost_keeps_its_reservation_until_core_banking_settles_it()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        var o = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-014", 500_000m);
        var lost = new ScriptedCoreBanking(h.Sim.CreateFineractDirectService()) { OnPost = r => Task.FromResult(ScriptedCoreBanking.Lost(r)) };

        var posted = await h.PostAsync(o.Reservation!, lost);
        Assert.Equal(PostingStatus.Unknown, (await h.PostingAsync(posted.Value.Id)).Status);
        await h.CoordinateAsync();

        Assert.Equal(RepaymentReservationStatus.Active, (await h.ReservationAsync(o.Reservation.Id)).Status);
        Assert.Equal(500_000m, (await h.LedgerAsync()).ActiveTotal);
        Assert.Equal(owed, h.Owed);
        // A second source cannot take the room the unknown posting holds.
        var other = await h.ReserveAsync(ReservationChannel.Cash, "BANK-014", owed);
        Assert.Equal(owed - 500_000m, other.ReservedAmount);
    }

    [Fact]
    public async Task MIX_015_a_grain_offset_core_banking_refuses_leaves_the_balance_unchanged_and_frees_the_room()
    {
        var h = await MixedHarness.StartAsync();
        var owed = h.Owed;
        var o = await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-015", 500_000m);
        h.Sim.RejectNext("repayment", HttpStatusCode.BadRequest, "Transaction date cannot be in the future.");

        var posted = await h.PostAsync(o.Reservation!);
        Assert.Equal(PostingStatus.Rejected, (await h.PostingAsync(posted.Value.Id)).Status);
        await h.CoordinateAsync();

        Assert.Equal(owed, h.Owed);
        Assert.Empty(h.P.CbsRepayments());
        Assert.Equal(RepaymentReservationStatus.Released, (await h.ReservationAsync(o.Reservation.Id)).Status);
        Assert.Equal(0m, (await h.LedgerAsync()).ActiveTotal);
        Assert.Equal(0m, (await h.SummaryAsync()).GrainConfirmed);
    }

    [Fact]
    public async Task MIX_024_the_portal_reads_only_its_own_FACs_RH_SHF_loan()
    {
        var h = await MixedHarness.StartAsync();
        await h.ReserveAsync(ReservationChannel.Grain, "ALLOC-024", 100_000m);
        await using var db = h.Ctx();
        var handler = new GetPortalMixedRepaymentHandler(new PortalFacilityResolver(new CreditFacilityRepository(db), h.Switches),
            new MixedRepaymentSummaryBuilder(new RepaymentReservationRepository(db), new LoanServicingRepository(db), new FinancialPostingRepository(db),
                h.Coordinator(db)));

        var own = await handler.Handle(new GetPortalMixedRepaymentQuery(new PortalServicingRequest(h.FacilityReference, MixedHarness.Borrower)));
        var otherFac = await handler.Handle(new GetPortalMixedRepaymentQuery(new PortalServicingRequest(h.FacilityReference, "FAC-2")));
        var otherProgramme = await handler.Handle(new GetPortalMixedRepaymentQuery(new PortalServicingRequest(h.P.OtherFacilityReference, "NAMP-9")));

        Assert.NotNull(own.Data);
        Assert.Equal(100_000m, own.Data!.GrainPending);
        Assert.Null(otherFac.Data);
        Assert.Null(otherProgramme.Data);
        Assert.Equal(PortalServicingRefusal.NotFound, otherFac.Refusal);
        Assert.Equal(PortalServicingRefusal.NotFound, otherProgramme.Refusal);

        // Staff without a servicing role see nothing either.
        var staff = await new GetMixedRepaymentSummaryHandler(new CreditFacilityRepository(db), h.Approvals.RoleRepo(),
            new MixedRepaymentSummaryBuilder(new RepaymentReservationRepository(db), new LoanServicingRepository(db), new FinancialPostingRepository(db),
                h.Coordinator(db))).Handle(new GetMixedRepaymentSummaryQuery(h.FacilityId, ApprovalHarness.Outsider));
        Assert.False(staff.IsSuccess);
        var admin = await new GetMixedRepaymentSummaryHandler(new CreditFacilityRepository(db), h.Approvals.RoleRepo(),
            new MixedRepaymentSummaryBuilder(new RepaymentReservationRepository(db), new LoanServicingRepository(db), new FinancialPostingRepository(db),
                h.Coordinator(db))).Handle(new GetMixedRepaymentSummaryQuery(h.FacilityId, ApprovalHarness.Admin));
        Assert.False(admin.IsSuccess);
    }

    [Fact]
    public async Task Switch_off_nothing_is_reserved_the_portal_is_told_not_enabled_and_the_orchestrator_is_unchanged()
    {
        var h = await MixedHarness.StartAsync();
        h.Switches.On.Remove(FinancialSwitchNames.MixedRepaymentEnabled);

        var o = await h.ReserveAsync(ReservationChannel.Cash, "BANK-OFF", 100_000m);
        Assert.Equal(ReservationDecision.Refused, o.Decision);
        Assert.Empty(await h.ReservationsAsync());

        await using var db = h.Ctx();
        var handler = new GetPortalMixedRepaymentHandler(new PortalFacilityResolver(new CreditFacilityRepository(db), h.Switches),
            new MixedRepaymentSummaryBuilder(new RepaymentReservationRepository(db), new LoanServicingRepository(db), new FinancialPostingRepository(db),
                h.Coordinator(db)));
        var read = await handler.Handle(new GetPortalMixedRepaymentQuery(new PortalServicingRequest(h.FacilityReference, MixedHarness.Borrower)));
        Assert.Equal(PortalServicingRefusal.NotEnabled, read.Refusal);
        var gate = await h.Coordinator(db).CheckAsync((await new CreditFacilityRepository(db).GetByIdAsync(h.FacilityId))!);
        Assert.False(gate.Applies);
    }
}
