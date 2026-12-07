using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using R = CRMS.Domain.Constants.Roles;

namespace CRMS.Infrastructure.Tests.Servicing.Schedules;

/// <summary>
/// CRMS-LR-004 AM-023/AM-024: an approved schedule change reaches core banking's reschedule API exactly once,
/// even when two people (or a person and a retry) act on it at the same moment, and when the CRMS loses the
/// record of a request core banking already holds.
/// </summary>
public class ScheduleAmendmentSendOnceTests
{
    /// <summary>A second unit of work on the same database: another server, or another person's page.</summary>
    private static CRMSDbContext OtherWriter(ScheduleHarness s) =>
        new((DbContextOptions<CRMSDbContext>)s.H.Db.GetService<IDbContextOptions>());

    /// <summary>Asks for a one-instalment extension and approves it without carrying it out yet.</summary>
    private static async Task<Guid> ApprovedButNotSentAsync(ScheduleHarness s)
    {
        await s.ReadAsync();
        var last = s.Active().Lines.OrderBy(l => l.Period).Last().DueDate;
        var asked = await s.RequestAsync(ScheduleAmendmentKind.TenorChange, new ScheduleAmendmentTerms(last, ExtraTerms: 1));
        var amendment = (await s.Versions.GetAmendmentAsync(asked.Data!.Id))!;
        var approved = amendment.Approve(ScheduleHarness.RiskManager, "Tunde Bakare", [R.RiskManager], s.Active(), null, s.H.Sim.UtcNow());
        Assert.True(approved.IsSuccess, approved.Error);
        Assert.True(await s.Versions.TrySaveAsync());
        return amendment.Id;
    }

    [Fact]
    public async Task AM_023_A_send_whose_claim_loses_the_race_never_reaches_core_banking()
    {
        var s = new ScheduleHarness(nameof(AM_023_A_send_whose_claim_loses_the_race_never_reaches_core_banking));
        var id = await ApprovedButNotSentAsync(s);
        var mine = (await s.Versions.GetAmendmentAsync(id))!;

        // Another server claims the send first.
        await using (var other = OtherWriter(s))
        {
            var theirs = (await new ScheduleVersionRepository(other).GetAmendmentAsync(id))!;
            theirs.RecordSent(s.H.Sim.UtcNow());
            await other.SaveChangesAsync();
        }

        var outcome = await s.Executor().ExecuteAsync(mine);

        Assert.True(outcome.IsFailure);
        Assert.Empty(s.H.Sim.Reschedules); // this server sent nothing
    }

    [Fact]
    public async Task AM_023_A_send_in_flight_cannot_be_retried_and_after_settling_is_looked_up_not_resent()
    {
        var s = new ScheduleHarness(nameof(AM_023_A_send_in_flight_cannot_be_retried_and_after_settling_is_looked_up_not_resent));
        var id = await ApprovedButNotSentAsync(s);
        var amendment = (await s.Versions.GetAmendmentAsync(id))!;

        // The approver's server claimed the send, core banking created the request, and the server died
        // before it could write the answer down.
        amendment.RecordSent(s.H.Sim.UtcNow());
        Assert.True(await s.Versions.TrySaveAsync());
        var created = await s.H.Cbs.CreateRescheduleRequestAsync(new FineractRescheduleRequest(
            s.H.Facility.CbsLoanId!.Value, amendment.RescheduleFromDate!.Value, CreditFacility.BankDate(s.H.Sim.UtcNow()), 1,
            amendment.CoreBankingComment, null, null, amendment.ExtraTerms, null, null));
        Assert.True(created.IsSuccess, created.Error);
        Assert.Single(s.H.Sim.Reschedules);

        var tooSoon = await s.RetryHandler().Handle(new RetryScheduleAmendmentCommand(id, ScheduleHarness.RiskManager, "Risk"));
        Assert.False(tooSoon.IsSuccess);
        Assert.Single(s.H.Sim.Reschedules); // not sent again while the first may still be on its way

        var start = s.H.Sim.UtcNow();
        s.H.Sim.UtcNow = () => start.AddMinutes(11);
        var retried = await s.RetryHandler().Handle(new RetryScheduleAmendmentCommand(id, ScheduleHarness.RiskManager, "Risk"));

        Assert.True(retried.IsSuccess, retried.Error);
        Assert.Single(s.H.Sim.Reschedules); // found by its reference, never resent
        Assert.Equal(created.Value, retried.Data!.CbsRescheduleRequestId);
        Assert.Equal(nameof(ScheduleAmendmentStatus.Applied), retried.Data.Status);
    }

    [Fact]
    public async Task AM_023_When_recording_a_created_request_loses_a_race_it_is_reconciled_and_never_sent_again()
    {
        var s = new ScheduleHarness(nameof(AM_023_When_recording_a_created_request_loses_a_race_it_is_reconciled_and_never_sent_again));
        var id = await ApprovedButNotSentAsync(s);
        var mine = (await s.Versions.GetAmendmentAsync(id))!;
        var versions = new RaceAfterCreate(s, id);

        var executor = new ScheduleAmendmentExecutor(versions, new CreditFacilityRepository(s.H.Db), s.H.Repo, s.H.Cbs,
            s.Recorder(), s.Portal(), s.Switches, new ServicingReadBackSettings(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduleAmendmentExecutor>.Instance, () => s.H.Sim.UtcNow());
        var outcome = await executor.ExecuteAsync(mine);

        Assert.True(outcome.IsSuccess, outcome.Error);
        Assert.Single(s.H.Sim.Reschedules);
        var after = (await new ScheduleVersionRepository(OtherWriter(s)).GetAmendmentAsync(id))!;
        Assert.Equal(s.H.Sim.Reschedules.Single().Id, after.CbsRescheduleRequestId);
        Assert.Equal(ScheduleAmendmentStatus.Applied, after.Status);
    }

    /// <summary>
    /// The schedule repository, except that just before the CRMS records the request core banking created,
    /// another writer touches the amendment (a note-free retry attempt that lost to us earlier, say), so that
    /// save loses the race.
    /// </summary>
    private sealed class RaceAfterCreate(ScheduleHarness s, Guid id) : IScheduleVersionRepository
    {
        private readonly ScheduleVersionRepository _inner = s.Versions;
        private bool _raced;

        public async Task<bool> TrySaveAsync(CancellationToken ct = default)
        {
            var pending = s.H.Db.ChangeTracker.Entries<ScheduleAmendmentRequest>()
                .Any(e => e.Entity.Id == id && e.Entity.CbsRescheduleRequestId is not null && e.State == EntityState.Modified);
            if (pending && !_raced)
            {
                _raced = true;
                await using var other = OtherWriter(s);
                var theirs = (await new ScheduleVersionRepository(other).GetAmendmentAsync(id, ct))!;
                theirs.RecordOutcomeUnknown("Another server's answer from core banking was lost.", s.H.Sim.UtcNow());
                await other.SaveChangesAsync(ct);
            }
            return await _inner.TrySaveAsync(ct);
        }

        public Task<ScheduleVersion?> GetActiveAsync(Guid facilityId, CancellationToken ct = default) => _inner.GetActiveAsync(facilityId, ct);
        public Task<ScheduleVersion?> GetLatestAsync(Guid facilityId, CancellationToken ct = default) => _inner.GetLatestAsync(facilityId, ct);
        public Task<IReadOnlyList<ScheduleVersion>> GetAllAsync(Guid facilityId, CancellationToken ct = default) => _inner.GetAllAsync(facilityId, ct);
        public Task<ScheduleVersion?> GetByIdAsync(Guid versionId, CancellationToken ct = default) => _inner.GetByIdAsync(versionId, ct);
        public Task<ScheduleVersion?> FindByLinesFingerprintAsync(Guid facilityId, string linesFingerprint, CancellationToken ct = default) =>
            _inner.FindByLinesFingerprintAsync(facilityId, linesFingerprint, ct);
        public Task<int> GetMaxVersionNumberAsync(Guid facilityId, CancellationToken ct = default) => _inner.GetMaxVersionNumberAsync(facilityId, ct);
        public Task AddAsync(ScheduleVersion version, CancellationToken ct = default) => _inner.AddAsync(version, ct);
        public Task<ScheduleAmendmentRequest?> GetAmendmentAsync(Guid requestId, CancellationToken ct = default) => _inner.GetAmendmentAsync(requestId, ct);
        public Task<IReadOnlyList<ScheduleAmendmentRequest>> GetAmendmentsAsync(Guid facilityId, CancellationToken ct = default) =>
            _inner.GetAmendmentsAsync(facilityId, ct);
        public Task<IReadOnlyList<ScheduleAmendmentRequest>> GetAmendmentsAwaitingReadBackAsync(Guid facilityId, CancellationToken ct = default) =>
            _inner.GetAmendmentsAwaitingReadBackAsync(facilityId, ct);
        public Task AddAmendmentAsync(ScheduleAmendmentRequest request, CancellationToken ct = default) => _inner.AddAmendmentAsync(request, ct);
    }
}
