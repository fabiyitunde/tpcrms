using System.Text.Json;
using CRMS.Application.Portfolio;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Constants;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Documents;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>Roles by user, as the database would hold them.</summary>
internal sealed class PortfolioRoles(Dictionary<Guid, string[]> byUser) : IRoleRepository
{
    public Dictionary<Guid, string[]> ByUser { get; } = byUser;
    public Task<IReadOnlyList<ApplicationRole>> GetUserRolesAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ApplicationRole>>(
            (ByUser.TryGetValue(userId, out var names) ? names : []).Select(n => ApplicationRole.Create(n, null, RoleType.System)).ToList());
    public Task<ApplicationRole?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<ApplicationRole?> GetByNameAsync(string name, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<ApplicationRole>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task AddAsync(ApplicationRole role, CancellationToken ct = default) => throw new NotSupportedException();
    public Task UpdateAsync(ApplicationRole role, CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>An opening certification the test sets per facility.</summary>
internal sealed class FixedOpening : IPortfolioOpeningCertification
{
    public Dictionary<Guid, PortfolioOpeningStatus> Status { get; } = [];
    public Task<Dictionary<Guid, PortfolioOpeningStatus>> GetAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken ct = default) =>
        Task.FromResult(facilityIds.ToDictionary(id => id, id => Status.GetValueOrDefault(id, PortfolioOpeningStatus.NotHistorical)));
}

/// <summary>
/// Portfolio reporting over an in-memory database, with a fixed clock (7 December 2026, 10:00 UTC, 11:00 in Lagos) and the switch on.
/// Facilities, core banking balances (projections) and mirrored transactions are written as the repayment module would hold them. Nothing
/// here reaches core banking or the sandbox.
/// </summary>
internal sealed class PortfolioHarness
{
    public static readonly DateTime Now = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
    public static readonly DateOnly Today = new(2026, 12, 7);

    public static readonly Guid Risk = Guid.Parse("10000000-0000-0000-0000-000000000001");
    public static readonly Guid Exec = Guid.Parse("10000000-0000-0000-0000-000000000002");
    public static readonly Guid ProgrammeManager = Guid.Parse("10000000-0000-0000-0000-000000000003");
    public static readonly Guid Officer = Guid.Parse("10000000-0000-0000-0000-000000000004");
    public static readonly Guid Nobody = Guid.Parse("10000000-0000-0000-0000-000000000005");
    public static readonly Guid Admin = Guid.Parse("10000000-0000-0000-0000-000000000006");
    public static readonly Guid Auditor = Guid.Parse("10000000-0000-0000-0000-000000000007");
    public static readonly Guid FcChecker = Guid.Parse("10000000-0000-0000-0000-000000000008");

    private static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public CRMSDbContext Db { get; }
    public TestClock Clock { get; } = new(Now);
    public TestSwitches Switches { get; } = new(FinancialSwitchNames.PortfolioFinancialReportingEnabled);
    public PortfolioRoles Roles { get; }
    public FixedOpening Opening { get; } = new();
    public PortfolioRepository Repo { get; }
    public PortfolioAccessService Access { get; }
    public PortfolioSnapshotService Snapshots { get; }
    public PortfolioQueryService Queries { get; }
    public RecoveryCaseService Cases { get; }
    public PortfolioExportService Exports { get; }
    public PortfolioFeedService Feed { get; }
    private long _txn = 1000;

    public PortfolioHarness(string name, IPortfolioOpeningCertification? opening = null)
    {
        Db = FacilityTestCases.NewDb("Portfolio_" + name);
        Roles = new PortfolioRoles(new()
        {
            [Risk] = [Domain.Constants.Roles.RiskManager],
            [Exec] = [Domain.Constants.Roles.MdCeo],
            [ProgrammeManager] = [Domain.Constants.Roles.ProgrammeManager],
            [Officer] = [Domain.Constants.Roles.RecoveryOfficer],
            [Admin] = [Domain.Constants.Roles.SystemAdmin],
            [Auditor] = [Domain.Constants.Roles.Auditor],
            [FcChecker] = [Domain.Constants.Roles.FinancialControlChecker],
        });
        Repo = new PortfolioRepository(Db);
        Access = new PortfolioAccessService(Repo, Roles, Switches, Clock);
        var policy = new ServicingPolicyService(new ServicingPolicyRepository(Db), NullLogger<ServicingPolicyService>.Instance);
        Snapshots = new PortfolioSnapshotService(Repo, Access, policy, opening ?? Opening, NullLogger<PortfolioSnapshotService>.Instance) { PageSize = 2 };
        Queries = new PortfolioQueryService(Repo, Access);
        Cases = new RecoveryCaseService(Repo, Access, new UserRepository(Db), Roles);
        Exports = new PortfolioExportService(Repo, Access, new PortfolioSpreadsheetWriter(), NullLogger<PortfolioExportService>.Instance);
        Feed = new PortfolioFeedService(Repo, Access);
    }

    public CreditFacility Facility(string reference, decimal limit, decimal? drawn, string programme = "RH-SHF-DRY-2026",
        FacilityTrack track = FacilityTrack.Rhshf, FacilityBorrowerType type = FacilityBorrowerType.Fac, string? borrowerId = null, string currency = "NGN",
        string? season = "2026-DRY", string? product = "RHSHF-INPUTS", string? borrowerName = null)
    {
        var f = CreditFacility.Create(new CreditFacilityOrigin(track, Guid.NewGuid(), 1, reference, reference, borrowerName ?? $"Borrower {reference}",
            borrowerId ?? $"ID-{reference}", type, programme, season, null, null, null, 77, product, currency, limit, limit, "0123456789")).Value;
        if (drawn is { } d)
            f.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: _txn++,
                Principal: d, DisbursedOn: new DateOnly(2026, 9, 1), AttemptedAt: Now.AddMonths(-3)));
        Db.CreditFacilities.Add(f);
        Db.SaveChanges();
        return f;
    }

    /// <summary>A schedule line: due on <paramref name="due"/>, <paramref name="total"/> due, <paramref name="paid"/> paid.</summary>
    public static ServicingScheduleRow Line(int period, DateOnly due, decimal total, decimal paid = 0m, decimal principal = 0m) =>
        new(period, due.AddMonths(-1), due, principal == 0 ? total : principal, total - (principal == 0 ? total : principal), 0, 0, total, paid, total - paid,
            paid >= total);

    /// <summary>Core banking's balance for a facility as the CRMS read it.</summary>
    public LoanBalanceProjection Balance(CreditFacility f, decimal outstandingPrincipal, decimal? drawn = null, IEnumerable<ServicingScheduleRow>? schedule = null,
        decimal interestUnpaid = 0m, decimal fees = 0m, decimal penalties = 0m, ServicingReconciliationStatus status = ServicingReconciliationStatus.Clean,
        int openExceptions = 0, DateTime? readAt = null, string? currency = null, decimal? reversed = null, decimal? repaid = null)
    {
        var rows = schedule?.ToList() ?? [];
        var version = Db.LoanBalanceProjections.Count(p => p.FacilityId == f.Id) + 1;
        var figures = new LoanBalanceFigures(currency ?? f.Currency, f.CbsLoanId, 300, "Active", f.ApprovedAmount, drawn ?? f.DrawnPrincipal, outstandingPrincipal,
            interestUnpaid, fees, penalties, outstandingPrincipal + interestUnpaid + fees + penalties, null, null, null, null, 0m, repaid,
            rows.Where(r => r.TotalOutstanding > 0).Select(r => (DateOnly?)r.DueDate).FirstOrDefault(),
            rows.FirstOrDefault(r => r.TotalOutstanding > 0)?.TotalOutstanding, rows.LastOrDefault()?.DueDate,
            rows.Count == 0 ? null : JsonSerializer.Serialize(rows, Camel), rows.Count == 0 ? null : $"hash{version}", null, interestUnpaid, reversed);
        var p = LoanBalanceProjection.Available(f.Id, version, readAt ?? Now.AddHours(-1), figures, status, openExceptions, _txn, "test");
        Db.LoanBalanceProjections.Add(p);
        Db.SaveChanges();
        return p;
    }

    public LoanBalanceProjection Unreadable(CreditFacility f)
    {
        var p = LoanBalanceProjection.Unavailable(f.Id, Db.LoanBalanceProjections.Count(x => x.FacilityId == f.Id) + 1, Now.AddHours(-1), "Core banking did not answer.",
            null, "test");
        Db.LoanBalanceProjections.Add(p);
        Db.SaveChanges();
        return p;
    }

    public LoanFinancialEvent Disbursement(CreditFacility f, decimal amount, DateOnly on)
    {
        var e = LoanFinancialEvent.FromCoreBanking(f.Id, _txn++, Domain.Interfaces.FineractLoanTransaction.Disbursement, "disbursement",
            LoanFinancialEventType.Disbursement, amount, amount, 0, 0, 0, 0, amount, f.Currency, on, on, null, null, null, RepaymentChannel.Unknown, false,
            Now.AddMonths(-3), "test");
        Db.LoanFinancialEvents.Add(e);
        Db.SaveChanges();
        return e;
    }

    /// <summary>A repayment core banking posted, as the mirror holds it.</summary>
    public LoanFinancialEvent Repayment(CreditFacility f, decimal amount, DateOnly on, RepaymentChannel channel, decimal? principal = null, string? externalId = null,
        DateTime? seenAt = null, long? txn = null)
    {
        var p = principal ?? amount;
        var e = LoanFinancialEvent.FromCoreBanking(f.Id, txn ?? _txn++, Domain.Interfaces.FineractLoanTransaction.Repayment, "repayment",
            LoanFinancialEventType.Repayment, amount, p, amount - p, 0, 0, 0, null, f.Currency, on, on, externalId, null, null, channel, false,
            seenAt ?? on.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), "test");
        Db.LoanFinancialEvents.Add(e);
        Db.SaveChanges();
        return e;
    }

    public LoanFinancialEvent Reverse(LoanFinancialEvent original, DateTime seenAt)
    {
        var row = original.AppendReversal(1, original.Split, seenAt, "test");
        Db.LoanFinancialEvents.Add(row);
        Db.SaveChanges();
        return row;
    }

    public LoanFinancialEvent WriteOff(CreditFacility f, decimal amount, DateOnly on)
    {
        var e = LoanFinancialEvent.FromCoreBanking(f.Id, _txn++, Domain.Interfaces.FineractLoanTransaction.WriteOff, "writeOff",
            LoanFinancialEventType.Writeoff, amount, amount, 0, 0, 0, 0, 0, f.Currency, on, on, null, null, null, RepaymentChannel.Unknown, false,
            on.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), "test");
        Db.LoanFinancialEvents.Add(e);
        Db.SaveChanges();
        return e;
    }

    public async Task<PortfolioSnapshotDto> SnapshotAsync(DateOnly? asOf = null)
    {
        var r = await Snapshots.BuildAsync(asOf, PortfolioSnapshotTrigger.Manual, Risk, "Risk Manager");
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    public async Task<T> Ok<T>(Task<CRMS.Application.Common.ApplicationResult<T>> call)
    {
        var r = await call;
        Assert.True(r.IsSuccess, r.Error);
        return r.Data!;
    }

    public async Task GrantAsync(Guid user, string programme)
    {
        var r = await Access.GrantAsync(user, "Person", programme, "Programme lead", Admin, "Administrator");
        Assert.True(r.IsSuccess, r.Error);
    }

    public ApplicationUser User(Guid id, string first, string last)
    {
        var u = ApplicationUser.Create($"{first}@boa.test", first, first, last, UserType.Staff).Value;
        FacilityTestCases.Set(u, nameof(ApplicationUser.Id), id);
        Db.Users.Add(u);
        Db.SaveChanges();
        return u;
    }

    public List<FacilityRiskSnapshot> Rows(Guid snapshotId) => Db.FacilityRiskSnapshots.AsNoTracking().Where(r => r.PortfolioSnapshotId == snapshotId).ToList();
    public FacilityRiskSnapshot Row(Guid snapshotId, CreditFacility f) => Rows(snapshotId).Single(r => r.FacilityId == f.Id);
    public PortfolioRecoverySnapshot Recovery(Guid snapshotId, CreditFacility f) =>
        Db.PortfolioRecoverySnapshots.AsNoTracking().Single(r => r.PortfolioSnapshotId == snapshotId && r.FacilityId == f.Id);
}
