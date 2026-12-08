using CRMS.Application.Servicing;
using CRMS.Application.Servicing.Statements;
using CRMS.Domain.Aggregates.Grain;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Documents;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing.Statements;

/// <summary>Opening-balance certifications for tests: whatever the test sets.</summary>
internal sealed class TestCertifications : IOpeningBalanceCertifications
{
    public Dictionary<Guid, OpeningBalanceCertificationView> Views { get; } = [];
    public Task<OpeningBalanceCertificationView?> GetAsync(Guid facilityId, CancellationToken ct = default) =>
        Task.FromResult(Views.GetValueOrDefault(facilityId));
}

/// <summary>The servicing policy's defaults, with any setting the test overrides.</summary>
internal sealed class OverridePolicy(IServicingPolicy inner) : IServicingPolicy
{
    public Dictionary<string, object> Values { get; } = [];
    public async Task<T> GetAsync<T>(string key, CancellationToken ct = default) =>
        Values.TryGetValue(key, out var v) ? (T)v : await inner.GetAsync<T>(key, ct);
    public async Task<(T Value, int Version)> GetWithVersionAsync<T>(string key, CancellationToken ct = default) =>
        Values.TryGetValue(key, out var v) ? ((T)v, 1) : await inner.GetWithVersionAsync<T>(key, ct);
}

/// <summary>
/// The FAC statement feed (CRMS-LR-016) over the servicing read-back harness: a booked RH-SHF loan in the core banking
/// simulator, read into the CRMS's mirror, with the feed, the document service and the renderer wired as in the host.
/// The clock is fixed (the loan is read at 2026-12-05 09:00 UTC; the feed asks an hour later) and moved only by the test.
/// The renderer draws no logo, so nothing is fetched.
/// </summary>
internal sealed class StatementFeedHarness
{
    public static readonly DateTime ReadAt = new(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);

    public ServicingReadBackHarness H { get; }
    public TestClock Clock { get; } = new(new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc));
    public TestCertifications Certifications { get; } = new();
    public OverridePolicy Policy { get; }
    public FacStatementRepository Statements { get; }
    public ScheduleVersionRepository Versions { get; }
    public FacDocumentRenderer Renderer { get; } = new(() => null);

    public StatementFeedHarness(string name, decimal? recordedDrawn = null, ServicingReadBackHarness? h = null)
    {
        H = h ?? new ServicingReadBackHarness(name, recordedDrawn: recordedDrawn);
        H.Switches.On.Add(FinancialSwitchNames.FacLoanStatementsEnabled);
        Policy = new OverridePolicy(new ServicingPolicyService(new ServicingPolicyRepository(H.Db), NullLogger<ServicingPolicyService>.Instance));
        Statements = new FacStatementRepository(H.Db);
        Versions = new ScheduleVersionRepository(H.Db);
    }

    /// <summary>
    /// Core banking's read time is the machine's (the simulated service stamps each answer with the real clock), so the
    /// test clock is set from it: an hour after the latest read, never moved back. Nothing then depends on today's date.
    /// </summary>
    public void Align()
    {
        var latest = H.Projections().LastOrDefault(p => p.IsAvailable);
        if (latest is not null && latest.AsOf.AddHours(1) > Clock.Now) Clock.Now = latest.AsOf.AddHours(1);
    }

    /// <summary>The bank day core banking was last read: the latest a statement may run to.</summary>
    public DateOnly AsOfDay => H.Projections().LastOrDefault(p => p.IsAvailable) is { } p ? CreditFacility.BankDate(p.AsOf) : AsOfDayFallback;

    private static readonly DateOnly AsOfDayFallback = new(2026, 12, 5);

    public PortalFacilityResolver Resolver() => new(new CreditFacilityRepository(H.Db), H.Switches);

    public FacLoanFeedService Feed() => new(Resolver(), Statements, H.Repo, Versions, H.Switches, Policy, Certifications,
        new GrainAllocationRepository(H.Db), new RepaymentReservationRepository(H.Db), new CashRepaymentRepository(H.Db),
        new FinancialPostingRepository(H.Db), Clock);

    public FacStatementService Docs() => new(Feed(), Statements, H.Repo, Certifications, Renderer, NullLogger<FacStatementService>.Instance);

    public FacStatementStaffService Staff() => new(Feed(), Docs(), Statements, new CreditFacilityRepository(H.Db));

    public string FacId => H.Profile.FacId.ToString();
    public string CaseRef => H.Profile.Reference;
    public PortalServicingRequest Ask(string? facId = null, int? cycle = null) => new(CaseRef, facId ?? FacId, cycle);

    public FacStatementRequest Statement(string requestId, DateOnly from, DateOnly to, string? facId = null, int? cycle = null) =>
        new(facId ?? FacId, requestId, from, to, "fac-user-7", "Ada (FAC user)", cycle);

    public static FacDocumentActor StaffActor => new(FacStatementAudience.Staff, Guid.NewGuid().ToString(), "Officer");
    public FacDocumentActor PortalActor => new(FacStatementAudience.Portal, "fac-user-7", "Ada (FAC user)", FacId);

    /// <summary>A grain allocation the portal sent and core banking posted as transaction <paramref name="cbsTransactionId"/>.</summary>
    public GrainAllocation PostedGrain(long cbsTransactionId, decimal amount, string batch = "GMP-2026-0042", string commodity = "Maize", decimal mt = 2.5m)
    {
        var a = GrainAllocation.Receive(Facts($"PA-{cbsTransactionId}", batch, commodity, mt, amount), $"EQK-{batch}", ReadAt);
        a.SetFacility(H.Facility.Id, H.Facility.FacilityReference);
        a.Posted(cbsTransactionId.ToString(), amount, "test", ReadAt);
        H.Db.GrainAllocations.Add(a);
        H.Db.SaveChanges();
        return a;
    }

    /// <summary>A grain allocation the portal sent that is still held: not a repayment.</summary>
    public GrainAllocation HeldGrain(decimal amount)
    {
        var a = GrainAllocation.Receive(Facts("PA-HELD", "GMP-2026-0099", "Sorghum", 1.2m, amount), "EQK-held", ReadAt);
        a.SetFacility(H.Facility.Id, H.Facility.FacilityReference);
        H.Db.GrainAllocations.Add(a);
        H.Db.SaveChanges();
        return a;
    }

    private GrainAllocationFacts Facts(string portalId, string batch, string commodity, decimal mt, decimal amount) => new(
        portalId, GmpSettlementRoute.DebtOffset, "RHSHF", FacId, CaseRef, null, H.Facility.FacilityReference, batch, "AFEX", "EWR-1", commodity,
        "2026 Dry", mt, true, "QC-1", mt, amount / mt, amount, 0m, amount, "NGN", "PRICE-77", true, "VAL-2026-11-v3", "m1", "Maker", "c1", "Checker",
        ReadAt, null, null, null, "corr-1");

    /// <summary>A second booked facility for the same FAC, on its own core banking loan and season.</summary>
    public async Task<CreditFacility> SecondFacilityAsync(string season, string currency = "NGN", decimal principal = 10_000_000m)
    {
        var client = H.Sim.AddClient("Alliedsoft Limited 2");
        var savings = H.Sim.AddSavingsAccount(client.Id, "0222333444", 0m);
        var loan = H.Sim.CreateLoan(client.Id, 77, principal, 3, 1, 12m, ServicingReadBackHarness.Disbursed, ServicingReadBackHarness.Disbursed, null, savings.Id, true).Value!;
        H.Sim.Approve(loan.Id, ServicingReadBackHarness.Disbursed, null);
        H.Sim.Disburse(loan.Id, ServicingReadBackHarness.Disbursed, null, toSavings: false);
        var origin = FacilityOrigins.ForRhshf(H.Profile, 2, principal, null, null) with { Season = season, Currency = currency };
        var f = CreditFacility.Create(origin).Value;
        f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: loan.Id,
            CbsLoanAccountNumber: loan.AccountNo, CbsClientId: client.Id, Principal: principal, DisbursedOn: ServicingReadBackHarness.Disbursed));
        H.Db.CreditFacilities.Add(f);
        await H.Db.SaveChangesAsync();
        await H.Sync().SyncAsync(f, new ServicingSyncContext(null, "test", true));
        return f;
    }
}
