using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// CRMS-LR-015 H-DUP, H-ACT, HIST-024, HIST-027, HIST-028, DOD-11 and DOD-13: the historical onboarding guards only real MySQL
/// can prove: one onboarding per core banking loan, one claim per (source system, source record id), one pack per (source,
/// pack id), one live certification per onboarding, and two activations racing on two hosts landing once. Skipped unless
/// CRMS_REALDB_TESTS=1 with Docker running; on TEST the same guards are checked by hand (docs/loan-repayment/test-environment-checks.md).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class HistoricalOnboardingRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public HistoricalOnboardingRealDbTests(MySqlRealDbFixture db) => _db = db;

    private static HistoricalFacilityOnboarding New(long loanId, Guid? source = null) => HistoricalFacilityOnboarding.Discover(HistoricalSources.CoreBanking,
        FacilityTrack.Rhshf, source ?? Guid.NewGuid(), 1, "RHSHF-RDB", null, "FAC-RDB", "Alliedsoft", "RH-SHF-DRY-2026", "2026-DRY", 42, loanId, $"A{loanId}", "NGN",
        HistoricalClassification.BookedInCoreBanking, HistoricalOnboardingStatus.Discovered, null, "test", DateTime.UtcNow);

    private static long Loan() => Random.Shared.NextInt64(10_000_000, 90_000_000);

    [SkippableFact]
    public async Task H_DUP_and_HIST_024_the_same_loan_discovered_on_two_hosts_at_once_is_one_onboarding()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var loan = Loan();
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        await new HistoricalOnboardingRepository(a).AddAsync(New(loan));
        await new HistoricalOnboardingRepository(b).AddAsync(New(loan));

        var saved = await Task.WhenAll(new HistoricalOnboardingRepository(a).TrySaveAsync(), new HistoricalOnboardingRepository(b).TrySaveAsync());

        Assert.Equal(1, saved.Count(s => s));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.HistoricalFacilityOnboardings.CountAsync(o => o.CbsLoanId == loan));
    }

    [SkippableFact]
    public async Task H_DUP_and_HIST_013_one_source_record_is_claimed_by_one_facility_even_from_two_hosts_at_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var record = $"TR-{Guid.NewGuid():N}";
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        await new HistoricalOnboardingRepository(a).AddClaimAsync(HistoricalSourceClaim.Claim(HistoricalSources.RhshfPortal, record, Guid.NewGuid(), DateTime.UtcNow));
        await new HistoricalOnboardingRepository(b).AddClaimAsync(HistoricalSourceClaim.Claim(HistoricalSources.RhshfPortal, record, Guid.NewGuid(), DateTime.UtcNow));

        var saved = await Task.WhenAll(new HistoricalOnboardingRepository(a).TrySaveAsync(), new HistoricalOnboardingRepository(b).TrySaveAsync());

        Assert.Equal(1, saved.Count(s => s));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.HistoricalSourceClaims.CountAsync(c => c.SourceRecordId == record));
    }

    [SkippableFact]
    public async Task H_PACK_the_same_pack_id_sent_twice_at_once_is_one_pack()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var packId = $"PK-{Guid.NewGuid():N}";
        HistoricalEvidencePack Pack() => HistoricalEvidencePack.Receive(HistoricalSources.RhshfPortal, packId, "FAC-RDB", "RH-SHF-DRY-2026", "2026-DRY", null,
            new string('a', 64), new string('b', 64), "API", "portal", DateTime.UtcNow,
            [new HistoricalEvidenceRecordDraft("EOP-1", HistoricalEvidenceRecordTypes.Eop, 1m, "NGN", new DateOnly(2026, 6, 1), null, null, null,
                new string('c', 64), null, false, null, null, null, null, null, null)]);
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        await new HistoricalOnboardingRepository(a).AddPackAsync(Pack());
        await new HistoricalOnboardingRepository(b).AddPackAsync(Pack());

        var saved = await Task.WhenAll(new HistoricalOnboardingRepository(a).TrySaveAsync(), new HistoricalOnboardingRepository(b).TrySaveAsync());

        Assert.Equal(1, saved.Count(s => s));
        await using var check = _db.CreateContext();
        Assert.Equal(1, await check.HistoricalEvidencePacks.CountAsync(p => p.PackId == packId));
    }

    [SkippableFact]
    public async Task HIST_028_DOD_11_DOD_13_H_ACT_two_activations_racing_on_two_hosts_land_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var o = New(Loan());
        o.RecordSnapshot(Guid.NewGuid(), new DateOnly(2026, 11, 30), blocked: false, null, DateTime.UtcNow);
        o.CertificationRaised(Guid.NewGuid(), "C1", DateTime.UtcNow);
        o.CertificationEnded(true, null, DateTime.UtcNow);
        await using (var seed = _db.CreateContext())
        {
            seed.HistoricalFacilityOnboardings.Add(o);
            await seed.SaveChangesAsync();
        }
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        var oa = await a.HistoricalFacilityOnboardings.SingleAsync(x => x.Id == o.Id);
        var ob = await b.HistoricalFacilityOnboardings.SingleAsync(x => x.Id == o.Id);
        Assert.True(oa.Activate(DateTime.UtcNow).IsSuccess);
        Assert.True(ob.Activate(DateTime.UtcNow).IsSuccess);

        var saved = await Task.WhenAll(new HistoricalOnboardingRepository(a).TrySaveAsync(), new HistoricalOnboardingRepository(b).TrySaveAsync());

        Assert.Equal(1, saved.Count(s => s));
    }

    [SkippableFact]
    public async Task HIST_027_and_HIST_024_two_live_certifications_of_one_onboarding_cannot_both_be_written()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var o = New(Loan());
        var s = HistoricalFinancialSnapshot.Take(o.Id, 1, new DateOnly(2026, 11, 30), 9, DateTime.UtcNow, o.CbsLoanId, "NGN",
            new HistoricalOpeningFigures(1m, 1m, 0m, 0m, 1m, 0m, null, 0m, 0m, 1m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 1m, 0m, 0m, 1m), 0, null, null,
            new string('d', 64), [], "test", null);
        await using (var seed = _db.CreateContext())
        {
            seed.HistoricalFacilityOnboardings.Add(o);
            seed.HistoricalFinancialSnapshots.Add(s);
            await seed.SaveChangesAsync();
        }
        await using var a = _db.CreateContext();
        await using var b = _db.CreateContext();
        await new HistoricalOnboardingRepository(a).AddCertificationAsync(OpeningBalanceCertification.Raise(o, s, 1, Guid.NewGuid(), "F1", Guid.NewGuid(), "AR1",
            Guid.NewGuid(), "A", DateTime.UtcNow));
        await new HistoricalOnboardingRepository(b).AddCertificationAsync(OpeningBalanceCertification.Raise(o, s, 2, Guid.NewGuid(), "F1", Guid.NewGuid(), "AR2",
            Guid.NewGuid(), "B", DateTime.UtcNow));

        var saved = await Task.WhenAll(new HistoricalOnboardingRepository(a).TrySaveAsync(), new HistoricalOnboardingRepository(b).TrySaveAsync());

        Assert.Equal(1, saved.Count(x => x));
    }
}
