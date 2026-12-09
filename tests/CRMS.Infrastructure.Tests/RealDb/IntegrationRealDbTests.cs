using CRMS.Application.Integration;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Services.Integration;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// CRMS-LR-018 INT-027 and INT-028 against real MySQL: the borrower cross-reference's unique indexes decide two writers linking at
/// the same moment, and a restarted run finds what was written. The in-memory provider does not enforce unique indexes, so only
/// this proves them. Skipped unless CRMS_REALDB_TESTS=1 with Docker running; otherwise checked on TEST
/// (docs/loan-repayment/test-environment-checks.md, LR-018 check).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class IntegrationRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public IntegrationRealDbTests(MySqlRealDbFixture db) => _db = db;

    private static readonly TestClock Clock = new(new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc));

    private static CreditFacility Facility(string facId, long loanId, long clientId)
    {
        var f = CreditFacility.Create(new CreditFacilityOrigin(FacilityTrack.Rhshf, Guid.NewGuid(), 1, $"RHS-{Guid.NewGuid():N}"[..20] + "-C1",
            $"RHS-{Guid.NewGuid():N}"[..20], "Same Name Farms Ltd", facId, FacilityBorrowerType.Fac, "RH-SHF-DRY-2026", "2026-DRY",
            null, null, null, null, null, "NGN", 1_000_000m, 1_000_000m, "0123456789")).Value;
        f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: loanId,
            CbsLoanAccountNumber: $"LN-{loanId}", CbsClientId: clientId, Principal: 1_000_000m, DisbursedOn: new DateOnly(2026, 9, 1)));
        return f;
    }

    private BorrowerPartyLinker Linker(Persistence.CRMSDbContext db) =>
        new(db, new TestSwitches(FinancialSwitchNames.CanonicalBorrowerLinks), NullLogger<BorrowerPartyLinker>.Instance, Clock);

    [SkippableFact]
    public async Task INT_028_two_FACs_linking_to_one_client_at_the_same_moment_one_link_lands_and_the_other_is_raised()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var client = Random.Shared.NextInt64(1_000_000, 9_000_000);
        var a = Facility(Guid.NewGuid().ToString(), client + 1, client);
        var b = Facility(Guid.NewGuid().ToString(), client + 2, client);
        await using (var seed = _db.CreateContext())
        {
            seed.CreditFacilities.AddRange(a, b);
            await seed.SaveChangesAsync();
        }

        await using var one = _db.CreateContext();
        await using var two = _db.CreateContext();
        // Two contexts, as two servers' nightly runs: concurrency here is the point (one context each, never shared).
        var outcomes = await Task.WhenAll(Linker(one).LinkAsync(a), Linker(two).LinkAsync(b));

        Assert.Single(outcomes, o => o == BorrowerLinkOutcome.Linked);
        Assert.Single(outcomes, o => o == BorrowerLinkOutcome.Conflict);
        await using var read = _db.CreateContext();
        Assert.Equal(1, await read.BorrowerPartyLinks.CountAsync(l => l.CbsClientId == client));
        Assert.Equal(1, await read.ServicingReconciliationExceptions.CountAsync(x =>
            (x.FacilityId == a.Id || x.FacilityId == b.Id) && x.ExceptionType == ServicingExceptionType.BorrowerIdentityConflict));
    }

    [SkippableFact]
    public async Task INT_027_and_INT_028_the_same_facility_linked_twice_at_once_and_again_after_a_restart_is_one_link()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var client = Random.Shared.NextInt64(1_000_000, 9_000_000);
        var f = Facility(Guid.NewGuid().ToString(), client + 1, client);
        await using (var seed = _db.CreateContext())
        {
            seed.CreditFacilities.Add(f);
            await seed.SaveChangesAsync();
        }

        await using var one = _db.CreateContext();
        await using var two = _db.CreateContext();
        var outcomes = await Task.WhenAll(Linker(one).LinkAsync(f), Linker(two).LinkAsync(f));
        await using var restarted = _db.CreateContext();
        var after = await Linker(restarted).LinkAsync(f);

        Assert.Single(outcomes, o => o == BorrowerLinkOutcome.Linked);
        Assert.Single(outcomes, o => o == BorrowerLinkOutcome.AlreadyLinked);
        Assert.Equal(BorrowerLinkOutcome.AlreadyLinked, after);
        Assert.Equal(1, await restarted.BorrowerPartyLinks.CountAsync(l => l.CbsClientId == client));
    }
}
