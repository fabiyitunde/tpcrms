using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// The portal's servicing reads (CRMS-LR-006 L6-OP01 to OP06): one FAC sees only its own booked loans,
/// figures come from the CRMS's last read of core banking with their as-of time, and a balance core
/// banking could not give is "not available", never zero.
/// </summary>
public class PortalServicingReadTests
{
    private static PortalFacilityResolver Resolver(ServicingReadBackHarness h) => new(new CreditFacilityRepository(h.Db), h.Switches);

    private static PortalServicingRequest Ask(ServicingReadBackHarness h, string? facId = null) =>
        new(h.Profile.Reference, facId ?? h.Profile.FacId.ToString());

    [Fact]
    public async Task The_FAC_reads_its_facility()
    {
        var h = new ServicingReadBackHarness(nameof(The_FAC_reads_its_facility));

        var result = await new GetPortalFacilityHandler(Resolver(h)).Handle(new GetPortalFacilityQuery(Ask(h)));

        Assert.NotNull(result.Data);
        Assert.Equal(h.Facility.FacilityReference, result.Data.FacilityReference);
        Assert.Equal("FAC", result.Data.ParticipantType);
        Assert.Equal(h.Loan.AccountNo, result.Data.LoanAccountNumber);
        Assert.Equal("******6789", result.Data.RepaymentAccountMasked);
    }

    [Fact]
    public async Task Another_FACs_case_is_answered_as_not_found()
    {
        var h = new ServicingReadBackHarness(nameof(Another_FACs_case_is_answered_as_not_found));

        var wrongFac = await new GetPortalBalanceHandler(Resolver(h), h.Repo).Handle(new GetPortalBalanceQuery(Ask(h, Guid.NewGuid().ToString())));
        var noFac = await new GetPortalBalanceHandler(Resolver(h), h.Repo).Handle(new GetPortalBalanceQuery(Ask(h, "")));
        var noCase = await new GetPortalBalanceHandler(Resolver(h), h.Repo).Handle(new GetPortalBalanceQuery(
            new PortalServicingRequest("RHSHF-NOPE", h.Profile.FacId.ToString())));

        Assert.All([wrongFac, noFac, noCase], r =>
        {
            Assert.Null(r.Data);
            Assert.Equal(PortalServicingRefusal.NotFound, r.Refusal);
        });
        Assert.Equal(wrongFac.Message, noCase.Message); // nothing tells the portal the case exists
    }

    [Fact]
    public async Task A_loan_on_another_track_is_never_served_to_the_portal()
    {
        var h = new ServicingReadBackHarness(nameof(A_loan_on_another_track_is_never_served_to_the_portal));
        var namp = FacilityTestCases.NampDisbursed("NAMP-2026-0009", 777, "LN-777");
        h.Db.NampApplications.Add(namp);
        var facility = CreditFacility.Create(FacilityOrigins.ForNamp(namp, null)).Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, null, null, CbsLoanId: 777));
        h.Db.CreditFacilities.Add(facility);
        await h.Db.SaveChangesAsync();

        var result = await new GetPortalFacilityHandler(Resolver(h)).Handle(new GetPortalFacilityQuery(
            new PortalServicingRequest("NAMP-2026-0009", h.Profile.FacId.ToString())));

        Assert.Equal(PortalServicingRefusal.NotFound, result.Refusal);
    }

    [Fact]
    public async Task With_read_back_switched_off_the_reads_say_so()
    {
        var h = new ServicingReadBackHarness(nameof(With_read_back_switched_off_the_reads_say_so));
        h.Switches.On.Clear();

        var result = await new GetPortalFacilityHandler(Resolver(h)).Handle(new GetPortalFacilityQuery(Ask(h)));

        Assert.Equal(PortalServicingRefusal.NotEnabled, result.Refusal);
    }

    [Fact]
    public async Task A_balance_core_banking_could_not_give_is_not_available_with_no_figures()
    {
        var h = new ServicingReadBackHarness(nameof(A_balance_core_banking_could_not_give_is_not_available_with_no_figures));
        var handler = new GetPortalBalanceHandler(Resolver(h), h.Repo);

        var neverRead = await handler.Handle(new GetPortalBalanceQuery(Ask(h)));
        await h.ReadAsync();
        h.Cbs.Down = true;
        await h.ReadAsync();
        var down = await handler.Handle(new GetPortalBalanceQuery(Ask(h)));

        foreach (var b in new[] { neverRead.Data!, down.Data! })
        {
            Assert.False(b.Available);
            Assert.Equal("UNAVAILABLE", b.ReconciliationStatus);
            Assert.Null(b.TotalOutstanding);
            Assert.Null(b.OutstandingPrincipal);
            Assert.Null(b.DrawnPrincipal);
        }
        Assert.NotNull(down.Data!.LastAvailableAsOf);
    }

    [Fact]
    public async Task The_balance_carries_its_as_of_version_watermark_and_status()
    {
        var h = new ServicingReadBackHarness(nameof(The_balance_carries_its_as_of_version_watermark_and_status));
        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();

        var b = (await new GetPortalBalanceHandler(Resolver(h), h.Repo).Handle(new GetPortalBalanceQuery(Ask(h)))).Data!;

        Assert.True(b.Available);
        Assert.Equal(1, b.ProjectionVersion);
        Assert.Equal(h.Sim.TransactionsOf(h.Loan.Id).Max(t => t.Id), b.Watermark);
        Assert.Equal(h.Loan.TotalOutstanding, b.TotalOutstanding);
        Assert.Contains(b.ReconciliationStatus, new[] { "CLEAN", "STALE" });
        Assert.Equal(24, b.FreshnessHours);
    }

    [Fact]
    public async Task Repayment_history_lists_posted_repayments_and_keeps_reversed_ones_marked()
    {
        var h = new ServicingReadBackHarness(nameof(Repayment_history_lists_posted_repayments_and_keeps_reversed_ones_marked));
        var kept = h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        var undone = h.Repay(300_000m, new DateOnly(2026, 10, 2));
        await h.ReadAsync();
        h.Sim.Undo(h.Loan.Id, undone.Id);
        await h.ReadAsync();

        var history = (await new GetPortalRepaymentsHandler(Resolver(h), h.Repo).Handle(new GetPortalRepaymentsQuery(Ask(h)))).Data!;

        Assert.Equal(2, history.Repayments.Count);
        var live = history.Repayments.Single(r => r.CbsTransactionId == kept.Id);
        Assert.False(live.Reversed);
        Assert.Equal(live.Received, live.Applied + live.Unapplied);
        var reversed = history.Repayments.Single(r => r.CbsTransactionId == undone.Id);
        Assert.True(reversed.Reversed);
        Assert.Equal("REVERSED", reversed.PostingStatus);
        Assert.Equal(300_000m, reversed.Received);
    }

    [Fact]
    public async Task The_schedule_is_core_bankings_and_its_history_keeps_every_version()
    {
        var h = new ServicingReadBackHarness(nameof(The_schedule_is_core_bankings_and_its_history_keeps_every_version));
        var schedule = new GetPortalScheduleHandler(Resolver(h), h.Repo);

        var unread = (await schedule.Handle(new GetPortalScheduleQuery(Ask(h)))).Data!;
        await h.ReadAsync();
        h.Repay(500_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var current = (await schedule.Handle(new GetPortalScheduleQuery(Ask(h)))).Data!;
        var history = (await new GetPortalScheduleHistoryHandler(Resolver(h), h.Repo).Handle(new GetPortalScheduleHistoryQuery(Ask(h)))).Data!;

        Assert.False(unread.Available);
        Assert.Empty(unread.Periods);
        Assert.True(current.Available);
        Assert.Equal(h.Loan.Schedule.Count, current.Periods.Count);
        Assert.Equal(h.Loan.Schedule[0].Due, current.Periods[0].DueDate);
        Assert.Equal(1, current.ScheduleVersion);
        // Paying an instalment is not a new schedule version.
        var only = Assert.Single(history.Versions);
        Assert.Equal(1, only.FromProjectionVersion);
        Assert.Equal(2, only.ToProjectionVersion);
    }

    [Fact]
    public void A_changed_schedule_is_a_new_version_and_the_old_one_is_kept()
    {
        var facilityId = Guid.NewGuid();
        LoanBalanceProjection Snapshot(int version, string hash) => LoanBalanceProjection.Available(facilityId, version, DateTime.UtcNow,
            new LoanBalanceFigures("NGN", 1, 300, "Active", 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, false, 0, 0, null, null, null,
                "[]", hash), ServicingReconciliationStatus.Clean, 0, null, null);

        var versions = PortalScheduleVersions.Build([Snapshot(1, "a"), Snapshot(2, "a"), Snapshot(3, "b"), Snapshot(4, "b")]);

        Assert.Equal([1, 2], versions.Select(v => v.ScheduleVersion));
        Assert.Equal(("a", 1, 2), (versions[0].ScheduleHash, versions[0].FromProjectionVersion, versions[0].ToProjectionVersion));
        Assert.Equal(("b", 3, 4), (versions[1].ScheduleHash, versions[1].FromProjectionVersion, versions[1].ToProjectionVersion));
    }
}
