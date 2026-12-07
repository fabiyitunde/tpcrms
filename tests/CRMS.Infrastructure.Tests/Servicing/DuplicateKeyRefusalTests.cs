using System.Text.RegularExpressions;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Migrations;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>
/// The paths that run when MySQL refuses a write on a unique index, exercised in process: a save
/// interceptor throws what MySqlConnector reports for error 1062, so no database is needed. What the
/// index itself does on the real engine is checked on TEST (docs/loan-repayment/test-environment-checks.md).
/// Also the RH-SHF one-booking-per-cycle guard check and its migration (CRMSQA#7).
/// </summary>
public class DuplicateKeyRefusalTests
{
    /// <summary>Refuses every save the way the database does when another writer took the key first.</summary>
    private sealed class RefuseSaves : SaveChangesInterceptor
    {
        private readonly Func<Exception> _error;
        public RefuseSaves(Func<Exception> error) => _error = error;
        public int Refused { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Refused++;
            throw _error();
        }
    }

    private static DbUpdateException MySqlDuplicate(string key) =>
        new("An error occurred while saving the entity changes. See the inner exception for details.",
            new InvalidOperationException($"Duplicate entry 'x' for key '{key}'"));

    private static CRMSDbContext Db(string name, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<CRMSDbContext>()
            .UseInMemoryDatabase(name)
            .AddInterceptors(interceptors)
            .Options);

    private static ServicingPolicyVersion Draft(int version) =>
        ServicingPolicyVersion.Draft(ServicingPolicyKeys.All.First().Key, "1", version, DateTime.UtcNow, "test",
            Guid.NewGuid(), "Maker", [Roles.SystemAdmin]).Value;

    // ── Servicing policy: (Key, Version) unique index ─────────────────────────────────────────────

    [Fact]
    public async Task Policy_version_number_taken_by_another_maker_is_refused_and_forgotten()
    {
        var refuse = new RefuseSaves(() => MySqlDuplicate("IX_ServicingPolicyVersions_Key_Version"));
        await using var db = Db("PolicyDup_" + Guid.NewGuid(), refuse);
        var repo = new ServicingPolicyRepository(db);
        var draft = Draft(2);
        await repo.AddAsync(draft);

        Assert.False(await repo.TrySaveAsync());
        Assert.Equal(1, refuse.Refused);
        // The refused draft is dropped, so a later save in the same scope cannot write it.
        Assert.Equal(EntityState.Detached, db.Entry(draft).State);
    }

    [Fact]
    public async Task Policy_save_failing_for_another_reason_is_not_mistaken_for_a_lost_race()
    {
        var refuse = new RefuseSaves(() => new DbUpdateException("boom", new InvalidOperationException("Data too long for column 'Reason'")));
        await using var db = Db("PolicyOther_" + Guid.NewGuid(), refuse);
        var repo = new ServicingPolicyRepository(db);
        await repo.AddAsync(Draft(3));

        await Assert.ThrowsAsync<DbUpdateException>(() => repo.TrySaveAsync());
    }

    [Fact]
    public async Task Policy_concurrency_miss_is_refused_like_a_duplicate()
    {
        var refuse = new RefuseSaves(() => new DbUpdateConcurrencyException("expected to affect 1 row(s), but actually affected 0"));
        await using var db = Db("PolicyConc_" + Guid.NewGuid(), refuse);
        var repo = new ServicingPolicyRepository(db);
        var draft = Draft(4);
        await repo.AddAsync(draft);

        Assert.False(await repo.TrySaveAsync());
        Assert.Equal(EntityState.Detached, db.Entry(draft).State);
    }

    // ── Reconciliation runs: one scheduled run per night ──────────────────────────────────────────

    [Fact]
    public async Task Second_server_claiming_the_same_night_is_refused_and_forgotten()
    {
        var refuse = new RefuseSaves(() => MySqlDuplicate("IX_ServicingReconciliationRuns_ScheduledFor"));
        await using var db = Db("RunDup_" + Guid.NewGuid(), refuse);
        var repo = new LoanServicingRepository(db);
        var run = ServicingReconciliationRun.Start(ServicingReconciliationTrigger.Scheduled, new DateOnly(2026, 12, 7), "job", DateTime.UtcNow);

        Assert.False(await repo.TryStartRunAsync(run));
        Assert.Equal(EntityState.Detached, db.Entry(run).State);
    }

    [Fact]
    public async Task Night_already_claimed_is_refused_without_trying_to_insert()
    {
        var name = "RunSeen_" + Guid.NewGuid();
        var day = new DateOnly(2026, 12, 7);
        await using (var first = Db(name))
            Assert.True(await new LoanServicingRepository(first).TryStartRunAsync(
                ServicingReconciliationRun.Start(ServicingReconciliationTrigger.Scheduled, day, "job", DateTime.UtcNow)));

        var refuse = new RefuseSaves(() => MySqlDuplicate("IX_ServicingReconciliationRuns_ScheduledFor"));
        await using var second = Db(name, refuse);
        Assert.False(await new LoanServicingRepository(second).TryStartRunAsync(
            ServicingReconciliationRun.Start(ServicingReconciliationTrigger.Scheduled, day, "job", DateTime.UtcNow)));
        Assert.Equal(0, refuse.Refused);
    }

    // ── RH-SHF one-booking-per-cycle guard ───────────────────────────────────────────────────────

    private static RhshfDisbursement Row(Guid profileId, int cycle, RhshfDisbursementStatus status) =>
        new(profileId, cycle, Guid.NewGuid(), 1_000_000m, status,
            status == RhshfDisbursementStatus.Booked ? 9001 : null,
            status == RhshfDisbursementStatus.Booked ? "LN-009001" : null,
            status == RhshfDisbursementStatus.Booked ? null : "refused");

    [Fact]
    public async Task Guard_probe_names_each_case_and_cycle_with_two_booked_rows()
    {
        await using var db = Db("GuardDup_" + Guid.NewGuid());
        var twice = Guid.NewGuid();
        var once = Guid.NewGuid();
        db.RhshfDisbursements.AddRange(
            Row(twice, 1, RhshfDisbursementStatus.Booked),
            Row(twice, 1, RhshfDisbursementStatus.Booked),
            Row(twice, 2, RhshfDisbursementStatus.Booked),
            Row(once, 1, RhshfDisbursementStatus.Failed),
            Row(once, 1, RhshfDisbursementStatus.Failed),
            Row(once, 1, RhshfDisbursementStatus.Booked));
        await db.SaveChangesAsync();

        var status = await new RhshfBookingGuardProbe(db).CheckAsync();

        var dup = Assert.Single(status.Duplicates);
        Assert.Equal(twice, dup.RhshfCreditProfileId);
        Assert.Equal(1, dup.CycleNumber);
        Assert.Equal(2, dup.BookedRows);
        // Not MySQL, so whether the index exists is unknown rather than guessed.
        Assert.Null(status.IndexPresent);
        Assert.Equal(RhshfBookingGuardStatus.DuplicatesWarning, status.Warning);
        Assert.Contains(twice.ToString(), status.DescribeDuplicates());
    }

    [Fact]
    public async Task Guard_probe_is_quiet_when_failed_attempts_repeat_but_bookings_do_not()
    {
        await using var db = Db("GuardClean_" + Guid.NewGuid());
        var profile = Guid.NewGuid();
        db.RhshfDisbursements.AddRange(
            Row(profile, 1, RhshfDisbursementStatus.Failed),
            Row(profile, 1, RhshfDisbursementStatus.Failed),
            Row(profile, 1, RhshfDisbursementStatus.Booked));
        await db.SaveChangesAsync();

        var status = await new RhshfBookingGuardProbe(db).CheckAsync();

        Assert.Empty(status.Duplicates);
        Assert.Null(status.Warning);
    }

    [Fact]
    public void Guard_missing_without_duplicates_says_the_index_can_be_created()
    {
        var status = new RhshfBookingGuardStatus(IndexPresent: false, Duplicates: []);
        Assert.Equal(RhshfBookingGuardStatus.IndexMissingWarning, status.Warning);
        Assert.Null(new RhshfBookingGuardStatus(true, []).Warning);
    }

    private sealed class FixedProbe(Func<RhshfBookingGuardStatus> status) : IRhshfBookingGuardProbe
    {
        public Task<RhshfBookingGuardStatus> CheckAsync(CancellationToken ct = default) => Task.FromResult(status());
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task Startup_check_warns_with_the_profile_ids()
    {
        var profile = Guid.NewGuid();
        var logger = new CapturingLogger();
        await RhshfBookingGuardStartupCheck.LogAsync(new FixedProbe(() => new RhshfBookingGuardStatus(false,
            [new RhshfDuplicateBooking(profile, "RHSHF-0001", 1, 2)])), logger);

        var (level, message) = Assert.Single(logger.Lines);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains(RhshfBookingGuardStatus.DuplicatesWarning, message);
        Assert.Contains(profile.ToString(), message);
        Assert.Contains("RHSHF-0001", message);
    }

    [Fact]
    public async Task Startup_check_never_stops_startup()
    {
        var logger = new CapturingLogger();
        await RhshfBookingGuardStartupCheck.LogAsync(new FixedProbe(() => throw new InvalidOperationException("db down")), logger);
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Lines).Level);

        logger.Lines.Clear();
        await RhshfBookingGuardStartupCheck.LogAsync(new FixedProbe(() => new RhshfBookingGuardStatus(true, [])), logger);
        Assert.Empty(logger.Lines);
    }

    // ── The migration's conditional index SQL (cannot be executed here; read for its shape) ─────

    [Fact]
    public void Booked_cycle_index_migration_only_creates_the_index_when_safe_and_never_writes_data()
    {
        var up = LoanRepaymentWaveA1.CreateBookedCycleIndexIfSafeSql;
        var down = LoanRepaymentWaveA1.DropBookedCycleIndexIfPresentSql;

        foreach (var sql in new[] { up, down })
        {
            Assert.DoesNotMatch(new Regex(@"\b(DELETE|UPDATE|INSERT|TRUNCATE|DROP\s+TABLE|ALTER\s+TABLE)\b", RegexOptions.IgnoreCase), sql);
            Assert.Contains("information_schema.STATISTICS", sql);
            Assert.Contains("TABLE_SCHEMA = DATABASE()", sql);
            Assert.Contains("PREPARE crms_booked_index_stmt FROM @crms_booked_index_sql;", sql);
            Assert.Contains("EXECUTE crms_booked_index_stmt;", sql);
            Assert.Contains("DEALLOCATE PREPARE crms_booked_index_stmt;", sql);
            // Every statement the IF can choose is preparable and quotes match.
            Assert.Equal(0, sql.Count(c => c == '\'') % 2);
            Assert.Equal(sql.Count(c => c == '('), sql.Count(c => c == ')'));
        }

        // Created only when no case and cycle holds two Booked rows and the index is not there yet.
        Assert.Contains("WHERE `Status` = 'Booked'", up);
        Assert.Contains("HAVING COUNT(*) > 1", up);
        Assert.Contains("IF(@crms_booked_dup_pairs = 0 AND @crms_booked_index_exists = 0,", up);
        Assert.Contains($"CREATE UNIQUE INDEX `{RhshfBookingGuardStatus.IndexName}` ON `RhshfDisbursements` (`RhshfCreditProfileId`, `BookedCycleNumber`)", up);
        Assert.Contains($"DROP INDEX `{RhshfBookingGuardStatus.IndexName}` ON `RhshfDisbursements`", down);
    }

    [Fact]
    public void Model_still_declares_the_booked_cycle_index_the_migration_creates()
    {
        using var db = Db("Model_" + Guid.NewGuid());
        var index = db.Model.FindEntityType(typeof(RhshfDisbursement))!.GetIndexes()
            .Single(i => i.GetDatabaseName() == RhshfBookingGuardStatus.IndexName);
        Assert.True(index.IsUnique);
        Assert.Equal(
            [nameof(RhshfDisbursement.RhshfCreditProfileId), Persistence.Configurations.Rhshf.RhshfDisbursementConfiguration.BookedCycleNumberColumn],
            index.Properties.Select(p => p.Name).ToArray());
    }
}
