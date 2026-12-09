using CRMS.Application.Programmes;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Infrastructure.Tests.Programmes;
using Microsoft.EntityFrameworkCore;
using static CRMS.Infrastructure.Tests.Programmes.NapeifpHarness;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// CRMS-LR-019 slice B, ADP-029 and DOD-13 for NAPEIFP: the guards only real MySQL proves. Two officers recording the same energy asset at
/// once land one row (unique programme, type and serial: one unit is never financed or subsidised twice), and two checkers confirming the
/// same REA payment on two subsidies at once count it once (unique receipt key). Each test uses its own ids on the shared database. Skipped
/// unless CRMS_REALDB_TESTS=1 with Docker running; on TEST the same guards are checked by hand (docs/loan-repayment/test-environment-checks.md).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class NapeifpRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public NapeifpRealDbTests(MySqlRealDbFixture db) => _db = db;

    private async Task<(NapeifpHarness H, Guid App, string Tag)> StartAsync(string name)
    {
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var h = new NapeifpHarness(name, () => _db.CreateContext());
        await h.SeedAsync($"NAP-{tag}");
        var policy = $"NP-{tag}";
        var proposed = await h.Run(s => s.ProposePolicyAsync(h.SolarPolicy() with { PolicyCode = policy }, Risk, Name(Risk)));
        Assert.True(proposed.IsSuccess, proposed.Error);
        Assert.True((await h.Run(s => s.DecidePolicyAsync(proposed.Data!.Id, true, null, Risk2, Name(Risk2)))).IsSuccess);
        var esp = $"E-{tag}";
        Assert.True((await h.Nap(s => s.RecordEspAsync(Esp(id: esp, accreditation: $"REA{tag}"), Credit, Name(Credit)))).IsSuccess);
        await h.VerifyEspAsync(esp);
        var app = await h.Nap(s => s.RecordApplicationAsync(AppRequest(id: $"A-{tag}", policy: policy, esp: esp, farmers: []), Credit, Name(Credit)));
        Assert.True(app.IsSuccess, app.Error);
        return (h, app.Data!.Id, tag);
    }

    [SkippableFact]
    public async Task ADP_029_NAP_004_two_officers_recording_the_same_asset_at_once_land_one_unit()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var (h, app, tag) = await StartAsync(nameof(ADP_029_NAP_004_two_officers_recording_the_same_asset_at_once_land_one_unit));
        var serial = $"SK-{tag}";

        var both = await Task.WhenAll(
            h.Nap(s => s.RecordAssetAsync(app, Solar(serial), Credit, Name(Credit))),
            h.Nap(s => s.RecordAssetAsync(app, Solar(serial), Credit2, Name(Credit2))));

        Assert.Single(both, r => r.IsSuccess);
        Assert.Contains(both, r => !r.IsSuccess && r.Error!.Contains("financed once"));
        await using var db = _db.CreateContext();
        Assert.Equal(1, await db.ProgrammeAssets.CountAsync(a => a.SerialNumber == ProgrammeAsset.NormaliseSerial(serial)));
    }

    [SkippableFact]
    public async Task ADP_029_NAP_SUBSIDY_one_REA_payment_confirmed_on_two_subsidies_at_once_counts_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var (h, app, tag) = await StartAsync(nameof(ADP_029_NAP_SUBSIDY_one_REA_payment_confirmed_on_two_subsidies_at_once_counts_once));
        var bank = $"REA-CR-{tag}";
        var subsidies = new List<Guid>();
        foreach (var serial in new[] { $"SK1-{tag}", $"SK2-{tag}" })
        {
            var asset = (await h.Nap(s => s.RecordAssetAsync(app, Solar(serial), Credit, Name(Credit)))).Data!;
            Assert.True((await h.Nap(s => s.RecordInstallationAsync(asset.Id, $"I-{serial}", new DateOnly(2026, 12, 6), null, "Commissioned.", Credit, Name(Credit)))).IsSuccess);
            Assert.True((await h.Nap(s => s.VerifyInstallationAsync(asset.Id, true, null, Risk, Name(Risk)))).IsSuccess);
            var sub = (await h.Nap(s => s.RecordEntitlementAsync(asset.Id, 50m, "KPIs", $"REA/{serial}", FcMaker, Name(FcMaker)))).Data!;
            Assert.True((await h.Nap(s => s.DecideEntitlementAsync(sub.Id, true, null, FcChecker, Name(FcChecker)))).IsSuccess);
            Assert.True((await h.Nap(s => s.RecordKpiAsync(sub.Id, $"K-{serial}", new DateOnly(2026, 12, 5), "Logs.", Credit, Name(Credit)))).IsSuccess);
            Assert.True((await h.Nap(s => s.VerifyKpiAsync(sub.Id, true, null, Risk, Name(Risk)))).IsSuccess);
            Assert.True((await h.Nap(s => s.ClaimAsync(sub.Id, $"C-{serial}", 1_000_000m, new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)))).IsSuccess);
            subsidies.Add(sub.Id);
        }
        // Each recorded on its own before either is confirmed: the recording check cannot see the other.
        foreach (var id in subsidies)
            Assert.True((await h.Nap(s => s.RecordReceiptAsync(id, 500_000m, bank, new DateOnly(2026, 12, 7), FcMaker, Name(FcMaker)))).IsSuccess);

        var both = await Task.WhenAll(subsidies.Select(id => h.Nap(s => s.ConfirmReceiptAsync(id, true, null, FcChecker, Name(FcChecker)))));

        Assert.Single(both, r => r.IsSuccess);
        await using var db = _db.CreateContext();
        Assert.Equal(1, await db.ProgrammeSubsidyEntries.CountAsync(e => e.ReceiptKey == $"NAPEIFP:{bank}"));
    }
}
