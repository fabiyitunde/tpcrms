using CRMS.Application.Programmes;
using CRMS.Domain.Aggregates.Programmes;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Tests.Programmes;
using Microsoft.EntityFrameworkCore;
using static CRMS.Infrastructure.Tests.Programmes.CpfHarness;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// CRMS-LR-019 ADP-015, ADP-016, ADP-028, ADP-029, DOD-04, DOD-13: the programme adapter guards only real MySQL proves: two sends of one
/// participant or application racing land once (unique source id), one cooperative per registration record, two followers of one credit
/// approval map each borrower once (unique mapping and the application's concurrency token), two officers booking at once make one core
/// banking loan, and a restart picks up where the last process stopped. Each test uses its own ids on the shared database. Skipped unless
/// CRMS_REALDB_TESTS=1 with Docker running; on TEST the same guards are checked by hand (docs/loan-repayment/test-environment-checks.md).
/// </summary>
[Collection(MySqlRealDbCollection.Name)]
public class ProgrammeAdapterRealDbTests
{
    private readonly MySqlRealDbFixture _db;

    public ProgrammeAdapterRealDbTests(MySqlRealDbFixture db) => _db = db;

    private sealed record Started(CpfHarness H, string Tag, string Coop, string Policy);

    private async Task<Started> StartAsync(string name)
    {
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var h = new CpfHarness(() => _db.CreateContext(), name);
        await h.SeedAsync($"CPF-{tag}");
        var policy = $"P-{tag}";
        var proposed = await h.Run(s => s.ProposePolicyAsync(h.OnionPolicy() with { PolicyCode = policy }, Risk, Name(Risk)));
        Assert.True(proposed.IsSuccess, proposed.Error);
        Assert.True((await h.Run(s => s.DecidePolicyAsync(proposed.Data!.Id, true, null, Risk2, Name(Risk2)))).IsSuccess);
        var coop = $"C-{tag}";
        Assert.True((await h.Run(s => s.ReceiveParticipantAsync(Cooperative(id: coop, registration: $"RC{tag}")))).IsSuccess);
        await h.VerifyAsync(ProgrammeParticipantType.Cooperative, coop);
        return new Started(h, tag, coop, policy);
    }

    private static ProgrammeApplicationMessage App(Started s) =>
        AppMessage(id: $"A-{s.Tag}", policy: s.Policy, members: []) with { ParticipantId = s.Coop };

    private static async Task<Guid> ApprovedAsync(Started s)
    {
        var received = await s.H.Run(x => x.ReceiveApplicationAsync(App(s)));
        Assert.True(received.IsSuccess, received.Error);
        var app = received.Data!.Id;
        var proposal = new ProgrammeCreditProposalRequest(3_000_000m, [], null, null, "Assessed.");
        Assert.True((await s.H.Run(x => x.RaiseCreditApprovalAsync(app, proposal, Credit, Name(Credit)))).IsSuccess);
        Assert.True((await s.H.Run(x => x.DecideCreditAsync(app, true, "ok", FcMaker, Name(FcMaker)))).IsSuccess);
        return app;
    }

    [SkippableFact]
    public async Task ADP_015_ADP_029_two_sends_of_one_application_racing_land_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var s = await StartAsync(nameof(ADP_015_ADP_029_two_sends_of_one_application_racing_land_once));

        var both = await Task.WhenAll(s.H.Run(x => x.ReceiveApplicationAsync(App(s))), s.H.Run(x => x.ReceiveApplicationAsync(App(s))));

        Assert.All(both, r => Assert.True(r.IsSuccess, r.Error));
        Assert.Equal(both[0].Data!.Id, both[1].Data!.Id);
        await using var db = _db.CreateContext();
        Assert.Equal(1, await db.ProgrammeFinancingApplications.CountAsync(a => a.SourceApplicationId == $"A-{s.Tag}"));
    }

    [SkippableFact]
    public async Task ADP_016_ADP_029_one_cooperative_per_registration_record_even_when_two_ids_race()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var s = await StartAsync(nameof(ADP_016_ADP_029_one_cooperative_per_registration_record_even_when_two_ids_race));
        var registration = $"RX{s.Tag}";

        await Task.WhenAll(
            s.H.Run(x => x.ReceiveParticipantAsync(Cooperative(id: $"X1-{s.Tag}", registration: registration))),
            s.H.Run(x => x.ReceiveParticipantAsync(Cooperative(id: $"X2-{s.Tag}", registration: registration))));

        await using var db = _db.CreateContext();
        Assert.Equal(1, await db.ProgrammeParticipants.CountAsync(p => p.RegistrationNumber == registration));
    }

    [SkippableFact]
    public async Task ADP_016_ADP_029_DOD_04_two_followers_of_one_credit_approval_map_each_borrower_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var s = await StartAsync(nameof(ADP_016_ADP_029_DOD_04_two_followers_of_one_credit_approval_map_each_borrower_once));
        var app = await ApprovedAsync(s);

        // The checker's approval and a second follower (My Approvals) racing to apply it.
        await Task.WhenAll(
            s.H.Run(x => x.DecideCreditAsync(app, true, "Approved.", FcChecker, Name(FcChecker))),
            s.H.Run(x => x.SyncCreditDecisionAsync(app, FcChecker, Name(FcChecker))));
        await s.H.Run(x => x.SyncCreditDecisionAsync(app, FcChecker, Name(FcChecker)));

        await using var db = _db.CreateContext();
        Assert.Equal(1, await db.ProgrammeFacilityMappings.CountAsync(m => m.ApplicationId == app));
        Assert.Equal(ProgrammeApplicationStatus.Approved, (await db.ProgrammeFinancingApplications.SingleAsync(a => a.Id == app)).Status);
    }

    [SkippableFact]
    public async Task ADP_029_DOD_13_two_officers_booking_at_once_make_one_core_banking_loan()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var s = await StartAsync(nameof(ADP_029_DOD_13_two_officers_booking_at_once_make_one_core_banking_loan));
        var app = await ApprovedAsync(s);
        Assert.True((await s.H.Run(x => x.DecideCreditAsync(app, true, "Approved.", FcChecker, Name(FcChecker)))).IsSuccess);
        var mapping = Assert.Single(await s.H.MappingsAsync(app));
        await s.H.BookingApprovedAsync(mapping.Id);

        await Task.WhenAll(
            s.H.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer))),
            s.H.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer))));
        await s.H.Book(b => b.BookAsync(mapping.Id, Officer, Name(Officer)));

        Assert.Equal(1, s.H.LoanCreates);
        await using var db = _db.CreateContext();
        Assert.Equal(1, await db.CreditFacilities.CountAsync(f => f.SourceId == mapping.Id && f.Track == FacilityTrack.Cpf));
        Assert.Equal(CreditFacilityStatus.Active, (await db.CreditFacilities.SingleAsync(f => f.SourceId == mapping.Id)).Status);
    }

    [SkippableFact]
    public async Task ADP_028_a_restart_keeps_the_pending_decision_and_the_booking_and_resumes_them_once()
    {
        Skip.If(_db.SkipReason is not null, _db.SkipReason);
        var s = await StartAsync(nameof(ADP_028_a_restart_keeps_the_pending_decision_and_the_booking_and_resumes_them_once));
        var app = await ApprovedAsync(s);

        // A new process: every service and context built afresh over the same database.
        var restarted = new CpfHarness(() => _db.CreateContext(), "restarted");
        Assert.Equal("CreditPendingApproval", (await restarted.Run(x => x.ApplicationAsync(app))).Data!.Status);
        Assert.True((await restarted.Run(x => x.DecideCreditAsync(app, true, "Approved.", FcChecker, Name(FcChecker)))).IsSuccess);
        Assert.Single(await restarted.MappingsAsync(app));
    }
}
