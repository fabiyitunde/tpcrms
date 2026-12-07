using CRMS.Application.Servicing;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// Replaying and rebuilding a balance from what the CRMS holds (CRMS-LR-005 SL-API, SL-T16, SL-T19, AC-08;
/// LR-006 INT-025, INT-020): the same stored transactions always give the same balance, a past day's audit can
/// be reconstructed, and a rebuild that would change anything visible needs a second person, never the one who
/// asked and never an administrator on that account alone.
/// </summary>
public class ProjectionRebuildTests
{
    private static readonly Guid Maker = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();
    private static readonly Guid AdminOnly = Guid.NewGuid();

    private sealed class FakeRoles : IRoleRepository
    {
        private readonly Dictionary<Guid, string[]> _byUser = new()
        {
            [Maker] = [Roles.RiskManager],
            [Checker] = [Roles.GMFinance],
            [AdminOnly] = [Roles.SystemAdmin],
        };
        public Task<IReadOnlyList<ApplicationRole>> GetUserRolesAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ApplicationRole>>(
                (_byUser.TryGetValue(userId, out var names) ? names : []).Select(n => ApplicationRole.Create(n, null, RoleType.System)).ToList());
        public Task<ApplicationRole?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ApplicationRole?> GetByNameAsync(string name, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ApplicationRole>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(ApplicationRole role, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(ApplicationRole role, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static RequestProjectionRebuildHandler Request(ServicingReadBackHarness h) =>
        new(new CreditFacilityRepository(h.Db), h.Repo, new FakeRoles(), h.Db, h.Switches);

    private static ConfirmProjectionRebuildHandler Confirm(ServicingReadBackHarness h) =>
        new(new CreditFacilityRepository(h.Db), h.Repo, new FakeRoles(), h.Db, h.Writer(), h.Switches);

    private static RejectProjectionRebuildHandler Reject(ServicingReadBackHarness h) => new(h.Repo, new FakeRoles(), h.Db);

    [Fact]
    public async Task SL_T16_and_AC_08_Rebuilding_from_the_same_events_gives_the_same_balance_and_changes_nothing()
    {
        var h = new ServicingReadBackHarness(nameof(SL_T16_and_AC_08_Rebuilding_from_the_same_events_gives_the_same_balance_and_changes_nothing));
        var undone = h.Repay(300_000m, new DateOnly(2026, 10, 1));
        h.Repay(1_000_000m, new DateOnly(2026, 10, 2));
        h.Sim.Accrue(h.Loan.Id, new DateOnly(2026, 10, 1), 515_000m);
        await h.ReadAsync();
        h.Sim.Undo(h.Loan.Id, undone.Id);
        await h.ReadAsync();
        var latest = h.Projections()[^1];
        var events = h.Events();

        var once = ProjectionReplay.Rebuild(latest, events, 0);
        var twice = ProjectionReplay.Rebuild(latest, events, 0);
        var result = await Request(h).Handle(new RequestProjectionRebuildCommand(h.Facility.Id, "Monthly check", Maker, "Maker"));

        Assert.Equal(once, twice);
        Assert.True(latest.SameAs(once.Figures, once.Status, 0));
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("NoChange", result.Data!.Status);
        Assert.Equal(latest.ProjectionVersion, h.Projections()[^1].ProjectionVersion); // nothing added
    }

    [Fact]
    public async Task SL_T19_and_INT_025_Historical_replay_reconstructs_what_the_CRMS_knew_at_each_read()
    {
        var h = new ServicingReadBackHarness(nameof(SL_T19_and_INT_025_Historical_replay_reconstructs_what_the_CRMS_knew_at_each_read));
        var t1 = new DateTime(2026, 10, 3, 9, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc);
        h.Sim.UtcNow = () => t1;
        var first = h.Repay(2_000_000m, new DateOnly(2026, 10, 1));
        h.Repay(1_000_000m, new DateOnly(2026, 10, 2));
        await h.ReadAsync();
        var atT1 = h.Projections()[^1];

        h.Sim.UtcNow = () => t2;
        h.Repay(5_000_000m, new DateOnly(2026, 11, 1));
        h.Sim.Undo(h.Loan.Id, first.Id); // core banking replays the loan: the 2 Oct repayment's split moves
        await h.ReadAsync();
        var atT2 = h.Projections()[^1];
        var events = h.Events();

        var replayT1 = ProjectionReplay.Replay(events, knownAt: t1);
        var replayT2 = ProjectionReplay.Replay(events, knownAt: t2);

        // What the CRMS knew on the first day, reversal and replay of the split not yet seen.
        Assert.Equal(atT1.ConfirmedRepaymentsTotal, replayT1.ConfirmedRepayments);
        Assert.Equal(atT1.OutstandingPrincipal, replayT1.OutstandingPrincipal);
        Assert.Equal(0m, replayT1.ReversedRepayments);
        // And now, the same as core banking's figures in force.
        Assert.Equal(atT2.ConfirmedRepaymentsTotal, replayT2.ConfirmedRepayments);
        Assert.Equal(atT2.OutstandingPrincipal, replayT2.OutstandingPrincipal);
        Assert.Equal(2_000_000m, replayT2.ReversedRepayments);
        // Replaying again changes nothing: the same events give the same projection.
        Assert.Equal(replayT2, ProjectionReplay.Replay(h.Events(), knownAt: t2));
        Assert.Contains(events, e => e.EventType == LoanFinancialEventType.RepaymentAdjustment);
    }

    [Fact]
    public async Task SL_API_and_INT_020_A_rebuild_that_changes_the_balance_needs_a_second_person_and_adds_a_version()
    {
        var h = new ServicingReadBackHarness(nameof(SL_API_and_INT_020_A_rebuild_that_changes_the_balance_needs_a_second_person_and_adds_a_version),
            recordedDrawn: FacilityTestCases.RhshfAmount - 1m);
        h.Switches.On.Add(FinancialSwitchNames.ServicingPortalEventsEnabled);
        await h.ReadAsync();
        var held = h.Projections()[^1];
        Assert.Equal(ServicingReconciliationStatus.Mismatch, held.ReconciliationStatus);
        // Two people close the difference; the snapshot in force still says Mismatch until it is read or rebuilt.
        foreach (var x in h.Db.ServicingReconciliationExceptions.Where(e => e.Status == ServicingExceptionStatus.Open).ToList())
        {
            x.RequestResolve(Maker, "Maker", [Roles.RiskManager], "Recorded amounts corrected at source.", DateTime.UtcNow);
            x.ConfirmResolve(Checker, "Checker", [Roles.GMFinance], null, DateTime.UtcNow);
        }
        await h.Db.SaveChangesAsync();

        var asked = await Request(h).Handle(new RequestProjectionRebuildCommand(h.Facility.Id, "Difference closed by two people", Maker, "Maker"));
        Assert.True(asked.IsSuccess, asked.Error);
        Assert.Equal("Requested", asked.Data!.Status);
        Assert.Contains("reconciliation Mismatch to Clean", asked.Data.Differences);
        Assert.Equal(held.ProjectionVersion, h.Projections()[^1].ProjectionVersion); // nothing visible yet

        var self = await Confirm(h).Handle(new ConfirmProjectionRebuildCommand(asked.Data.Id, null, Maker, "Maker"));
        var admin = await Confirm(h).Handle(new ConfirmProjectionRebuildCommand(asked.Data.Id, null, AdminOnly, "Admin"));
        Assert.False(self.IsSuccess);
        Assert.Contains("cannot also confirm", self.Error);
        Assert.False(admin.IsSuccess);
        Assert.Equal(ProjectionRebuildRequest.NotAllowedMessage, admin.Error);

        var confirmed = await Confirm(h).Handle(new ConfirmProjectionRebuildCommand(asked.Data.Id, "Checked", Checker, "Checker"));
        Assert.True(confirmed.IsSuccess, confirmed.Error);
        var rebuilt = h.Projections()[^1];
        Assert.Equal(held.ProjectionVersion + 1, rebuilt.ProjectionVersion);
        Assert.Equal(ServicingReconciliationStatus.Clean, rebuilt.ReconciliationStatus);
        Assert.Equal(held.TotalOutstanding, rebuilt.TotalOutstanding); // core banking's figures are untouched
        Assert.Equal(held.AsOf, rebuilt.AsOf);
        Assert.Equal(ServicingReconciliationStatus.Mismatch, h.Projections()[^2].ReconciliationStatus); // the old version is kept
        Assert.Contains(h.PortalEvents(), e => e.EventType == RhshfCallbackEventType.BalanceUpdated
                                               && e.DedupKey == ServicingPortalEventWriter.BalanceUpdatedKey(h.Facility.Id, rebuilt.ProjectionVersion));
    }

    [Fact]
    public async Task SL_API_A_rebuild_overtaken_by_a_read_of_core_banking_is_superseded_not_applied()
    {
        var h = new ServicingReadBackHarness(nameof(SL_API_A_rebuild_overtaken_by_a_read_of_core_banking_is_superseded_not_applied),
            recordedDrawn: FacilityTestCases.RhshfAmount - 1m);
        await h.ReadAsync();
        var x = h.Db.ServicingReconciliationExceptions.Single(e => e.ExceptionType == ServicingExceptionType.DrawnPrincipalMismatch);
        x.RequestResolve(Maker, "Maker", [Roles.RiskManager], "Closed.", DateTime.UtcNow);
        x.ConfirmResolve(Checker, "Checker", [Roles.GMFinance], null, DateTime.UtcNow);
        await h.Db.SaveChangesAsync();
        var asked = (await Request(h).Handle(new RequestProjectionRebuildCommand(h.Facility.Id, "Closed", Maker, "Maker"))).Data!;

        h.Repay(1_000_000m, new DateOnly(2026, 10, 1));
        await h.ReadAsync();
        var versions = h.Projections().Count;
        var confirmed = await Confirm(h).Handle(new ConfirmProjectionRebuildCommand(asked.Id, null, Checker, "Checker"));

        Assert.False(confirmed.IsSuccess);
        Assert.Equal(versions, h.Projections().Count);
        Assert.Equal(ProjectionRebuildStatus.Superseded, h.Db.ServicingProjectionRebuilds.Single().Status);
    }

    [Fact]
    public async Task SL_API_A_rejection_needs_a_reason_and_leaves_the_balance_alone()
    {
        var h = new ServicingReadBackHarness(nameof(SL_API_A_rejection_needs_a_reason_and_leaves_the_balance_alone),
            recordedDrawn: FacilityTestCases.RhshfAmount - 1m);
        await h.ReadAsync();
        var x = h.Db.ServicingReconciliationExceptions.Single(e => e.ExceptionType == ServicingExceptionType.DrawnPrincipalMismatch);
        x.RequestResolve(Maker, "Maker", [Roles.RiskManager], "Closed.", DateTime.UtcNow);
        x.ConfirmResolve(Checker, "Checker", [Roles.GMFinance], null, DateTime.UtcNow);
        await h.Db.SaveChangesAsync();
        var asked = (await Request(h).Handle(new RequestProjectionRebuildCommand(h.Facility.Id, "Closed", Maker, "Maker"))).Data!;

        var noReason = await Reject(h).Handle(new RejectProjectionRebuildCommand(asked.Id, "", Checker, "Checker"));
        var rejected = await Reject(h).Handle(new RejectProjectionRebuildCommand(asked.Id, "Wait for tonight's read.", Checker, "Checker"));

        Assert.False(noReason.IsSuccess);
        Assert.True(rejected.IsSuccess);
        Assert.Single(h.Projections());
    }

    [Fact]
    public async Task SL_API_With_reconciliation_switched_off_no_rebuild_is_asked_for()
    {
        var h = new ServicingReadBackHarness(nameof(SL_API_With_reconciliation_switched_off_no_rebuild_is_asked_for));
        await h.ReadAsync();
        h.Switches.On.Remove(FinancialSwitchNames.ServicingReconciliationEnabled);

        var asked = await Request(h).Handle(new RequestProjectionRebuildCommand(h.Facility.Id, "Check", Maker, "Maker"));

        Assert.False(asked.IsSuccess);
        Assert.Empty(h.Db.ServicingProjectionRebuilds);
    }
}
