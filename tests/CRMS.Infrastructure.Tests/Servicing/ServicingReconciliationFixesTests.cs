using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.BackgroundServices;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// Review fixes on the read-back (CRMSQA #9, #10, #14, #24): closing an exception by two people, no
/// comparison against a figure core banking did not give, core banking's disbursement date on the
/// facility, the portal's allocation and reconciliation reads, the three-way debit check, the
/// debit-history watermark and the manual run off the circuit. All against the simulator.
/// </summary>
public class ServicingReconciliationFixesTests
{
    private static readonly Guid Proposer = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();
    private static readonly Guid AdminOnly = Guid.NewGuid();

    private sealed class FakeRoles(Dictionary<Guid, string[]> byUser) : IRoleRepository
    {
        public Task<IReadOnlyList<ApplicationRole>> GetUserRolesAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ApplicationRole>>(
                (byUser.TryGetValue(userId, out var names) ? names : []).Select(n => ApplicationRole.Create(n, null, RoleType.System)).ToList());
        public Task<ApplicationRole?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ApplicationRole?> GetByNameAsync(string name, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ApplicationRole>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(ApplicationRole role, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(ApplicationRole role, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static FakeRoles Roles3() => new(new()
    {
        [Proposer] = [Roles.RiskManager],
        [Checker] = [Roles.GMFinance],
        [AdminOnly] = [Roles.SystemAdmin],
    });

    private static ServicingReconciliationException Drawn(ServicingReadBackHarness h) =>
        h.Db.ServicingReconciliationExceptions.Single(x => x.ExceptionType == ServicingExceptionType.DrawnPrincipalMismatch);

    // ── 1. Two-person resolution ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_resolution_needs_a_second_person_and_then_the_next_read_is_clean()
    {
        var h = new ServicingReadBackHarness(nameof(A_resolution_needs_a_second_person_and_then_the_next_read_is_clean),
            recordedDrawn: ServicingReadBackHarness.Principal - 1_000m);
        await h.ReadAsync();
        var x = Drawn(h);
        var roles = Roles3();

        var proposed = await new RequestServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new RequestServicingExceptionResolveCommand(x.Id, "Booking keyed the fee-net amount; core banking is right.", Proposer, "Risk One"));
        var self = await new ConfirmServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new ConfirmServicingExceptionResolveCommand(x.Id, null, Proposer, "Risk One"));
        var admin = await new ConfirmServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new ConfirmServicingExceptionResolveCommand(x.Id, null, AdminOnly, "Sys Admin"));

        Assert.True(proposed.IsSuccess);
        Assert.False(self.IsSuccess);           // same user id: refused whatever the role
        Assert.False(admin.IsSuccess);          // SystemAdmin is no bypass
        Assert.Equal(ServicingExceptionStatus.Open, Drawn(h).Status);
        Assert.True(Drawn(h).HasPendingResolution);

        var confirmed = await new ConfirmServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new ConfirmServicingExceptionResolveCommand(x.Id, "Checked the booking advice.", Checker, "Finance Two"));

        Assert.True(confirmed.IsSuccess);
        var resolved = Drawn(h);
        Assert.Equal(ServicingExceptionStatus.Resolved, resolved.Status);
        Assert.Equal(Checker, resolved.ResolvedByUserId);
        var steps = await h.Repo.GetResolutionStepsAsync(x.Id);
        Assert.Equal([ServicingExceptionResolutionAction.Requested, ServicingExceptionResolutionAction.Confirmed], steps.Select(s => s.Action));
        Assert.All(steps, s => Assert.Equal(Proposer, s.RequestedByUserId));

        // Resolving wrote no balance: the facility's figure is still the CRMS's own.
        Assert.Equal(ServicingReadBackHarness.Principal - 1_000m, h.Facility.DrawnPrincipal);

        // The booked principal differs too (recorded from the same figure); close it the same way.
        var booked = h.Db.ServicingReconciliationExceptions.Single(e => e.ExceptionType == ServicingExceptionType.BookedPrincipalMismatch);
        Assert.True((await new RequestServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new RequestServicingExceptionResolveCommand(booked.Id, "Same cause.", Checker, "Finance Two"))).IsSuccess);
        Assert.True((await new ConfirmServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new ConfirmServicingExceptionResolveCommand(booked.Id, null, Proposer, "Risk One"))).IsSuccess);

        // The same differences, with the same figures, are not raised again and do not hold the status.
        var next = await h.ReadAsync();
        Assert.True(next.Clean);
        Assert.Equal(ServicingReconciliationStatus.Clean, h.Projections()[^1].ReconciliationStatus);
        Assert.Single(h.Db.ServicingReconciliationExceptions.ToList(), e => e.ExceptionType == ServicingExceptionType.DrawnPrincipalMismatch);
    }

    [Fact]
    public async Task A_rejected_resolution_leaves_the_difference_open_with_the_reason_kept()
    {
        var h = new ServicingReadBackHarness(nameof(A_rejected_resolution_leaves_the_difference_open_with_the_reason_kept), recordedDrawn: 1m);
        await h.ReadAsync();
        var x = Drawn(h);
        var roles = Roles3();
        await new RequestServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new RequestServicingExceptionResolveCommand(x.Id, "Looks fine.", Proposer, "Risk One"));

        var noReason = await new RejectServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new RejectServicingExceptionResolveCommand(x.Id, " ", Checker, "Finance Two"));
        var rejected = await new RejectServicingExceptionResolveHandler(h.Repo, roles)
            .Handle(new RejectServicingExceptionResolveCommand(x.Id, "No evidence attached.", Checker, "Finance Two"));

        Assert.False(noReason.IsSuccess);
        Assert.True(rejected.IsSuccess);
        Assert.Equal(ServicingExceptionStatus.Open, Drawn(h).Status);
        Assert.False(Drawn(h).HasPendingResolution);
        var steps = await h.Repo.GetResolutionStepsAsync(x.Id);
        Assert.Equal([ServicingExceptionResolutionAction.Requested, ServicingExceptionResolutionAction.Rejected], steps.Select(s => s.Action));
        Assert.Equal("No evidence attached.", steps[^1].Note);

        var next = await h.ReadAsync();
        Assert.False(next.Clean); // still open, still holds the status
    }

    [Fact]
    public async Task Only_a_risk_manager_or_GM_Finance_can_propose_and_a_note_is_needed()
    {
        var h = new ServicingReadBackHarness(nameof(Only_a_risk_manager_or_GM_Finance_can_propose_and_a_note_is_needed), recordedDrawn: 1m);
        await h.ReadAsync();
        var x = Drawn(h);
        var handler = new RequestServicingExceptionResolveHandler(h.Repo, Roles3());

        var byAdmin = await handler.Handle(new RequestServicingExceptionResolveCommand(x.Id, "Fine.", AdminOnly, "Sys Admin"));
        var noNote = await handler.Handle(new RequestServicingExceptionResolveCommand(x.Id, "  ", Proposer, "Risk One"));

        Assert.False(byAdmin.IsSuccess);
        Assert.False(noNote.IsSuccess);
        Assert.False(Drawn(h).HasPendingResolution);
        Assert.Empty(await h.Repo.GetResolutionStepsAsync(x.Id));
    }

    [Fact]
    public async Task A_proposal_is_set_aside_when_the_figures_move_before_it_is_confirmed()
    {
        var h = new ServicingReadBackHarness(nameof(A_proposal_is_set_aside_when_the_figures_move_before_it_is_confirmed), recordedDrawn: 1m);
        await h.ReadAsync();
        var x = Drawn(h);
        x.RequestResolve(Proposer, "Risk One", [Roles.RiskManager], "Known.", DateTime.UtcNow);
        await h.Db.SaveChangesAsync();

        x.SeenAgain("2.00", x.Actual, "moved", ServicingExceptionSeverity.High, null, DateTime.UtcNow);
        await h.Db.SaveChangesAsync();

        Assert.False(x.HasPendingResolution);
        var confirm = x.ConfirmResolve(Checker, "Finance Two", [Roles.GMFinance], null, DateTime.UtcNow);
        Assert.True(confirm.IsFailure);
        var steps = await h.Repo.GetResolutionStepsAsync(x.Id);
        Assert.Equal([ServicingExceptionResolutionAction.Requested, ServicingExceptionResolutionAction.Superseded], steps.Select(s => s.Action));
    }

    // ── 2. A figure core banking did not give is unknown, never zero ─────────────────────────────

    [Fact]
    public async Task Without_a_summary_the_drawn_principal_is_not_compared_with_zero()
    {
        var h = new ServicingReadBackHarness(nameof(Without_a_summary_the_drawn_principal_is_not_compared_with_zero));
        var read = (await h.Cbs.GetLoanWithTransactionsAsync(h.Loan.Id)).Value;
        var noSummary = read with { Loan = read.Loan with { SummaryReported = false } };

        var findings = ServicingReconciliationRules.Compare(h.Facility, noSummary, [], LoanEventLedger.Apply(
            h.Facility.Id, h.Facility.Currency, [], [], _ => RepaymentChannel.Unknown, DateTime.UtcNow, "t"));

        Assert.DoesNotContain(findings, f => f.Type == ServicingExceptionType.DrawnPrincipalMismatch);
        Assert.DoesNotContain(findings, f => f.Actual == "0.00");
    }

    [Fact]
    public async Task With_a_summary_a_drawn_principal_difference_is_still_found()
    {
        var h = new ServicingReadBackHarness(nameof(With_a_summary_a_drawn_principal_difference_is_still_found), recordedDrawn: 1m);
        var read = (await h.Cbs.GetLoanWithTransactionsAsync(h.Loan.Id)).Value;
        Assert.True(read.Loan.SummaryReported);

        var findings = ServicingReconciliationRules.Compare(h.Facility, read, [], LoanEventLedger.Apply(
            h.Facility.Id, h.Facility.Currency, [], [], _ => RepaymentChannel.Unknown, DateTime.UtcNow, "t"));

        Assert.Contains(findings, f => f.Type == ServicingExceptionType.DrawnPrincipalMismatch);
    }

    // ── 3. The facility's disbursement date is core banking's ────────────────────────────────────

    private static CreditFacilityOrigin OriginFor(ServicingReadBackHarness h) =>
        FacilityOrigins.ForRhshf(h.Profile, h.Profile.CurrentCycleNumber + 1, ServicingReadBackHarness.Principal, null, null);

    private static FineractBookingResult DisbursedBooking(long loanId) => new(loanId, "LN-X", true, true, true, "Active");

    [Fact]
    public async Task A_date_the_booking_path_read_back_is_the_facilitys_disbursement_date()
    {
        var h = new ServicingReadBackHarness(nameof(A_date_the_booking_path_read_back_is_the_facilitys_disbursement_date));
        var on = new DateOnly(2026, 8, 28);
        var recorder = new FacilityBookingRecorder(new CreditFacilityRepository(h.Db), h.Db, NullLogger<FacilityBookingRecorder>.Instance);

        var f = await recorder.RecordAsync(OriginFor(h), FacilityBookingAttemptFactory.FromBooking(
            DisbursedBooking(424242), 1_000m, Proposer, null, disbursedOn: on));

        Assert.Equal(on, f!.DisbursementDate);
        Assert.True(f.DisbursementDateFromCoreBanking);
    }

    [Fact]
    public async Task A_path_that_gave_no_date_has_core_bankings_read_back_by_the_recorder()
    {
        var h = new ServicingReadBackHarness(nameof(A_path_that_gave_no_date_has_core_bankings_read_back_by_the_recorder));
        var recorder = new FacilityBookingRecorder(new CreditFacilityRepository(h.Db), h.Db, NullLogger<FacilityBookingRecorder>.Instance,
            cbs: h.Cbs);

        // As the corporate and NAMP paths call it: no date. The simulator's loan was disbursed on 1 Sep.
        var f = await recorder.RecordAsync(OriginFor(h), FacilityBookingAttemptFactory.FromBooking(
            DisbursedBooking(h.Loan.Id), 1_000m, Proposer, null));

        Assert.Equal(ServicingReadBackHarness.Disbursed, f!.DisbursementDate);
        Assert.True(f.DisbursementDateFromCoreBanking);
    }

    [Fact]
    public async Task Without_a_date_from_core_banking_the_bank_day_stands_in_and_is_flagged()
    {
        var h = new ServicingReadBackHarness(nameof(Without_a_date_from_core_banking_the_bank_day_stands_in_and_is_flagged));
        var recorder = new FacilityBookingRecorder(new CreditFacilityRepository(h.Db), h.Db, NullLogger<FacilityBookingRecorder>.Instance);

        var f = await recorder.RecordAsync(OriginFor(h), FacilityBookingAttemptFactory.FromBooking(
            DisbursedBooking(424243), 1_000m, Proposer, null));

        Assert.NotNull(f!.DisbursementDate);
        Assert.False(f.DisbursementDateFromCoreBanking);
    }

    // ── 4. Portal reads L6-OP07 and L6-OP08 ──────────────────────────────────────────────────────

    private static PortalFacilityResolver Resolver(ServicingReadBackHarness h) => new(new CreditFacilityRepository(h.Db), h.Switches);

    private static PortalServicingRequest Ask(ServicingReadBackHarness h, string? facId = null) =>
        new(h.Profile.Reference, facId ?? h.Profile.FacId.ToString());

    [Fact]
    public async Task The_allocation_of_a_repayment_is_its_split_by_transaction_id_or_event_id()
    {
        var h = new ServicingReadBackHarness(nameof(The_allocation_of_a_repayment_is_its_split_by_transaction_id_or_event_id));
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        var tx = h.Repay(1_000_000m, new DateOnly(2026, 10, 1), SimPaymentTypeCash);
        await h.ReadAsync();
        var handler = new GetPortalRepaymentAllocationHandler(Resolver(h), h.Repo);
        var eventId = h.PortalEvents().Single(e => e.EventType == RhshfCallbackEventType.RepaymentConfirmed).EventId;

        var byTx = (await handler.Handle(new GetPortalRepaymentAllocationQuery(Ask(h), tx.Id.ToString()))).Data!;
        var byEvent = (await handler.Handle(new GetPortalRepaymentAllocationQuery(Ask(h), eventId))).Data!;

        Assert.Equal(tx.Id, byTx.CbsTransactionId);
        Assert.Equal(byTx, byEvent);
        Assert.Equal(1_000_000m, byTx.Received);
        Assert.Equal(byTx.Received, byTx.Applied + byTx.Unapplied);
        Assert.Equal(byTx.Applied, byTx.Principal + byTx.Interest + byTx.Fees + byTx.Penalties);
        Assert.Equal((tx.PrincipalPortion, tx.InterestPortion), (byTx.Principal, byTx.Interest));
        Assert.Equal("CASH", byTx.Source);
        Assert.Equal("TELLER", byTx.Channel);
        Assert.Equal(eventId, byTx.EventId);
    }

    [Fact]
    public async Task The_allocation_read_answers_not_found_as_the_other_reads_do()
    {
        var h = new ServicingReadBackHarness(nameof(The_allocation_read_answers_not_found_as_the_other_reads_do));
        var tx = h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var disbursement = h.Events().First(e => e.CbsTypeId == FineractLoanTransaction.Disbursement).CbsTransactionId;
        var handler = new GetPortalRepaymentAllocationHandler(Resolver(h), h.Repo);

        var otherFac = await handler.Handle(new GetPortalRepaymentAllocationQuery(Ask(h, Guid.NewGuid().ToString()), tx.Id.ToString()));
        var notARepayment = await handler.Handle(new GetPortalRepaymentAllocationQuery(Ask(h), disbursement.ToString()));
        var unknown = await handler.Handle(new GetPortalRepaymentAllocationQuery(Ask(h), "evt_nope"));

        Assert.All([otherFac, notARepayment, unknown], r =>
        {
            Assert.Null(r.Data);
            Assert.Equal(PortalServicingRefusal.NotFound, r.Refusal);
        });
    }

    [Fact]
    public async Task The_reconciliation_read_lists_open_differences_without_staff_notes()
    {
        var h = new ServicingReadBackHarness(nameof(The_reconciliation_read_lists_open_differences_without_staff_notes), recordedDrawn: 1m);
        await h.ReadAsync();
        Drawn(h).RequestResolve(Proposer, "Risk One", [Roles.RiskManager], "internal: spoke to the branch", DateTime.UtcNow);
        await h.Db.SaveChangesAsync();
        var handler = new GetPortalReconciliationHandler(Resolver(h), h.Repo);

        var r = (await handler.Handle(new GetPortalReconciliationQuery(Ask(h)))).Data!;
        var otherFac = await handler.Handle(new GetPortalReconciliationQuery(Ask(h, Guid.NewGuid().ToString())));

        Assert.Contains(r.ReconciliationStatus, new[] { "MISMATCH", "STALE" });
        Assert.NotNull(r.AsOf);
        Assert.Equal(h.Projections()[^1].LastCbsTransactionId, r.Watermark);
        Assert.Equal(2, r.OpenExceptionCount); // the booked principal was recorded from the same figure
        Assert.Equal(["DRAWN_PRINCIPAL_MISMATCH", "BOOKED_PRINCIPAL_MISMATCH"], r.OpenExceptions.Select(x => x.Type)); // most serious first
        var open = r.OpenExceptions[0];
        Assert.Equal("HIGH", open.Severity);
        Assert.Equal(ServicingReconciliationRules.Money(1m), open.Expected);
        Assert.Equal(ServicingReconciliationRules.Money(ServicingReadBackHarness.Principal), open.Actual);
        Assert.DoesNotContain(typeof(PortalReconciliationExceptionDto).GetProperties(),
            p => p.Name is "Detail" or "ResolutionNote" or "Owner" or "Note");
        Assert.Equal(PortalServicingRefusal.NotFound, otherFac.Refusal);
    }

    // ── 5. Three-way: a debit that never reached the loan ───────────────────────────────────────

    [Fact]
    public async Task A_nightly_debit_with_no_loan_repayment_in_core_banking_is_held()
    {
        var h = new ServicingReadBackHarness(nameof(A_nightly_debit_with_no_loan_repayment_in_core_banking_is_held), savings: 100_000_000m);
        h.Sim.UtcNow = () => new DateTime(2026, 9, 30, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        h.Sim.UtcNow = () => new DateTime(2026, 10, 2, 9, 0, 0, DateTimeKind.Utc);
        var run = Assert.Single(h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1)));
        h.Sim.Undo(h.Loan.Id, run.LoanTransactionId!.Value); // the account was debited; the loan posting is gone

        await h.ReadAsync();
        await h.ReadAsync(); // the same day read again: one exception, seen twice

        var x = Assert.Single(h.Db.ServicingReconciliationExceptions.ToList(), e => e.ExceptionType == ServicingExceptionType.DebitWithoutLoanPosting);
        Assert.Equal(ServicingExceptionStatus.Open, x.Status);
        Assert.Equal(ServicingExceptionSeverity.High, x.Severity);
        Assert.Equal("no loan repayment", x.Actual);
        Assert.Equal(ServicingReconciliationStatus.Mismatch, h.Projections()[^1].ReconciliationStatus);
    }

    [Fact]
    public async Task A_nightly_debit_that_reached_the_loan_raises_nothing()
    {
        var h = new ServicingReadBackHarness(nameof(A_nightly_debit_that_reached_the_loan_raises_nothing), savings: 100_000_000m);
        h.Sim.UtcNow = () => new DateTime(2026, 9, 30, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        h.Sim.UtcNow = () => new DateTime(2026, 10, 2, 9, 0, 0, DateTimeKind.Utc);
        h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1));

        await h.ReadAsync();

        Assert.DoesNotContain(h.Db.ServicingReconciliationExceptions.ToList(), e => e.ExceptionType == ServicingExceptionType.DebitWithoutLoanPosting);
    }

    private static List<ServicingReconciliationException> UnpostedDebits(ServicingReadBackHarness h) =>
        h.Db.ServicingReconciliationExceptions.Where(e => e.ExceptionType == ServicingExceptionType.DebitWithoutLoanPosting)
            .OrderBy(e => e.FirstSeenAt).ToList();

    /// <summary>Two nightly debits that never reached the loan, on 1 and 2 October; the read on 2 October
    /// sees both. <paramref name="betweenReads"/> runs after the first is raised.</summary>
    private static async Task TwoUnpostedDebitsAsync(ServicingReadBackHarness h, Func<ServicingReconciliationException, Task> betweenReads)
    {
        h.Sim.UtcNow = () => new DateTime(2026, 9, 30, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        var first = Assert.Single(h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1)));
        h.Sim.Undo(h.Loan.Id, first.LoanTransactionId!.Value);
        h.Sim.UtcNow = () => new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        await betweenReads(Assert.Single(UnpostedDebits(h)));

        var second = Assert.Single(h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 2)));
        h.Sim.Undo(h.Loan.Id, second.LoanTransactionId!.Value);
        h.Sim.UtcNow = () => new DateTime(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync(); // reads from 1 October: both debits
        await h.ReadAsync(); // and again
    }

    [Fact]
    public async Task A_second_unposted_debit_is_its_own_exception_and_leaves_the_first_and_its_proposed_resolution_alone()
    {
        var h = new ServicingReadBackHarness(nameof(A_second_unposted_debit_is_its_own_exception_and_leaves_the_first_and_its_proposed_resolution_alone),
            savings: 100_000_000m);
        string? firstExpected = null;
        await TwoUnpostedDebitsAsync(h, async x =>
        {
            firstExpected = x.Expected;
            Assert.True(x.RequestResolve(Proposer, "Risk One", [Roles.RiskManager], "Chasing the posting with the branch.", DateTime.UtcNow).IsSuccess);
            await h.Db.SaveChangesAsync();
        });

        var both = UnpostedDebits(h);
        Assert.Equal(2, both.Count);
        Assert.All(both, x => Assert.Equal(ServicingExceptionStatus.Open, x.Status));
        Assert.All(both, x => Assert.NotNull(x.SubjectKey));
        Assert.NotEqual(both[0].SubjectKey, both[1].SubjectKey);
        Assert.Equal(firstExpected, both[0].Expected); // not overwritten by the second debit
        Assert.True(both[0].HasPendingResolution);     // and its proposal was not set aside
        Assert.Contains("2026-10-02", both[1].Expected);
        Assert.Equal(2, both[1].Occurrences);
    }

    [Fact]
    public async Task A_resolved_unposted_debit_read_again_beside_a_new_one_is_not_raised_again()
    {
        var h = new ServicingReadBackHarness(nameof(A_resolved_unposted_debit_read_again_beside_a_new_one_is_not_raised_again), savings: 100_000_000m);
        await TwoUnpostedDebitsAsync(h, async x =>
        {
            Assert.True(x.RequestResolve(Proposer, "Risk One", [Roles.RiskManager], "Posted by hand.", DateTime.UtcNow).IsSuccess);
            Assert.True(x.ConfirmResolve(Checker, "Finance Two", [Roles.GMFinance], null, DateTime.UtcNow).IsSuccess);
            await h.Db.SaveChangesAsync();
        });

        var both = UnpostedDebits(h);
        Assert.Equal(2, both.Count); // the resolved one, and one for the new debit: no joined duplicate
        Assert.Equal(ServicingExceptionStatus.Resolved, both[0].Status);
        Assert.Equal(ServicingExceptionStatus.Open, both[1].Status);
        Assert.Contains("2026-10-02", both[1].Expected);
        Assert.DoesNotContain("2026-10-01", both[1].Expected);
        Assert.Equal(1, h.Projections()[^1].OpenExceptionCount);
    }

    [Fact]
    public async Task A_refresh_that_does_not_reconcile_leaves_the_debit_history_day_where_it_was()
    {
        var h = new ServicingReadBackHarness(nameof(A_refresh_that_does_not_reconcile_leaves_the_debit_history_day_where_it_was), savings: 100_000_000m);
        h.Sim.UtcNow = () => new DateTime(2026, 9, 30, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        var run = Assert.Single(h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1)));
        h.Sim.Undo(h.Loan.Id, run.LoanTransactionId!.Value);

        h.Sim.UtcNow = () => new DateTime(2026, 10, 20, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync(reconcile: false); // a staff refresh with reconciliation off
        Assert.Equal(new DateOnly(2026, 9, 30), h.Facility.DebitHistoryReadThrough);
        Assert.Empty(UnpostedDebits(h));

        h.Sim.UtcNow = () => new DateTime(2026, 10, 21, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync(); // the nightly run still checks the 1 October debit
        Assert.Single(UnpostedDebits(h));
        Assert.Equal(new DateOnly(2026, 10, 21), h.Facility.DebitHistoryReadThrough);
    }

    // ── 6. The debit history is read from where the last read stopped ───────────────────────────

    [Fact]
    public void The_first_read_looks_back_the_configured_days_and_later_reads_start_from_the_last_day_read()
    {
        var h = new ServicingReadBackHarness(nameof(The_first_read_looks_back_the_configured_days_and_later_reads_start_from_the_last_day_read));
        var today = new DateOnly(2026, 12, 5);

        Assert.Equal(today.AddDays(-7), LoanServicingSync.DebitHistoryFrom(h.Facility, today, 7));
        h.Facility.RecordDebitHistoryRead(new DateOnly(2026, 10, 1));
        Assert.Equal(new DateOnly(2026, 10, 1), LoanServicingSync.DebitHistoryFrom(h.Facility, today, 7));
        h.Facility.RecordDebitHistoryRead(new DateOnly(2026, 9, 1)); // never moves back
        Assert.Equal(new DateOnly(2026, 10, 1), h.Facility.DebitHistoryReadThrough);
    }

    [Fact]
    public async Task A_failed_debit_is_still_found_after_the_job_was_down_longer_than_the_first_read_window()
    {
        var h = new ServicingReadBackHarness(nameof(A_failed_debit_is_still_found_after_the_job_was_down_longer_than_the_first_read_window), savings: 10m);
        h.Sim.UtcNow = () => new DateTime(2026, 9, 30, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        Assert.Equal(new DateOnly(2026, 9, 30), h.Facility.DebitHistoryReadThrough);

        h.Sim.RunStandingInstructions(new DateOnly(2026, 10, 1)); // fails: the job is down from here
        h.Sim.UtcNow = () => new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc); // 50 days later

        var counts = await h.ReadAsync();

        Assert.Equal(1, counts.DebitFailuresAdded);
        Assert.Equal(new DateOnly(2026, 10, 1), Assert.Single(h.Db.ServicingDebitFailures.ToList()).ExecutionDate);
        Assert.Equal(new DateOnly(2026, 11, 20), h.Facility.DebitHistoryReadThrough);
    }

    [Fact]
    public async Task A_history_read_that_fails_does_not_move_the_watermark()
    {
        var h = new ServicingReadBackHarness(nameof(A_history_read_that_fails_does_not_move_the_watermark));
        h.Sim.UtcNow = () => new DateTime(2026, 9, 30, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadAsync();
        h.Sim.UtcNow = () => new DateTime(2026, 10, 10, 9, 0, 0, DateTimeKind.Utc);
        h.Cbs.HistoryDown = true;

        await h.ReadAsync();

        Assert.Equal(new DateOnly(2026, 9, 30), h.Facility.DebitHistoryReadThrough);
    }

    // ── 7. Run now: in the background, one at a time ────────────────────────────────────────────

    private static (ServicingReconciliationLauncher Launcher, TaskCompletionSource Gate) Launcher(ServicingReadBackHarness h)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddSingleton<ILoanServicingRepository>(h.Repo);
        services.AddSingleton(sp =>
        {
            gate.Task.Wait(); // holds the run until the test lets it go
            return h.Job();
        });
        var launcher = new ServicingReconciliationLauncher(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<ServicingReconciliationLauncher>.Instance);
        return (launcher, gate);
    }

    [Fact]
    public async Task Run_now_returns_at_once_and_a_second_click_while_it_runs_starts_nothing()
    {
        var h = new ServicingReadBackHarness(nameof(Run_now_returns_at_once_and_a_second_click_while_it_runs_starts_nothing));
        var (launcher, gate) = Launcher(h);

        var first = await launcher.LaunchAsync("Admin");
        var second = await launcher.LaunchAsync("Admin");
        Assert.True(launcher.IsRunningHere);

        gate.SetResult();
        await launcher.Current!;

        Assert.Equal(ServicingRunLaunch.Started, first);
        Assert.Equal(ServicingRunLaunch.AlreadyRunning, second);
        Assert.False(launcher.IsRunningHere);
        var run = Assert.Single(h.Db.ServicingReconciliationRuns.ToList());
        Assert.Equal(ServicingReconciliationTrigger.Manual, run.Trigger);
        Assert.Equal(ServicingReconciliationRunStatus.Completed, run.Status);
    }

    [Fact]
    public async Task Run_now_is_refused_while_another_run_is_recorded_as_running_unless_that_run_is_stale()
    {
        var h = new ServicingReadBackHarness(nameof(Run_now_is_refused_while_another_run_is_recorded_as_running_unless_that_run_is_stale));
        var running = ServicingReconciliationRun.Start(ServicingReconciliationTrigger.Scheduled, new DateOnly(2026, 12, 5), "night", DateTime.UtcNow);
        h.Db.ServicingReconciliationRuns.Add(running);
        await h.Db.SaveChangesAsync();
        var (launcher, gate) = Launcher(h);
        gate.SetResult();

        var refused = await launcher.LaunchAsync("Admin");
        var manual = ServicingReconciliationRun.Start(ServicingReconciliationTrigger.Manual, null, "Admin", DateTime.UtcNow);
        var claimed = await h.Repo.TryStartRunAsync(manual);

        Assert.Equal(ServicingRunLaunch.AlreadyRunning, refused);
        Assert.False(claimed);
        Assert.Null(launcher.Current);

        // A run left Running by a server that died long ago does not block for ever.
        var stale = ServicingReconciliationRun.Start(ServicingReconciliationTrigger.Manual, null, "old",
            DateTime.UtcNow - ServicingReconciliationRun.StaleAfter - TimeSpan.FromMinutes(5));
        h.Db.ServicingReconciliationRuns.Remove(running);
        h.Db.ServicingReconciliationRuns.Add(stale);
        await h.Db.SaveChangesAsync();

        var started = await launcher.LaunchAsync("Admin");
        await launcher.Current!;
        Assert.Equal(ServicingRunLaunch.Started, started);
    }

    private static readonly CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator.SimPaymentType SimPaymentTypeCash =
        CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator.SimPaymentType.Cash;
}
