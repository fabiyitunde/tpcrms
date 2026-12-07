using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Domain.Services;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using R = CRMS.Domain.Constants.Roles;

namespace CRMS.Infrastructure.Tests.Servicing.Schedules;

/// <summary>
/// A booked RH-SHF loan on the core banking simulator (<see cref="ServicingReadBackHarness"/>) with the
/// CRMS's schedule-version recorder, the read-back that calls it, and the amendment handlers, over an
/// in-memory database. People: a credit officer who asks, a risk manager and a GM Finance who decide, a
/// system administrator with no financial role. Nothing reaches the sandbox.
/// </summary>
internal sealed class ScheduleHarness
{
    public static readonly Guid Officer = Guid.NewGuid();
    public static readonly Guid RiskManager = Guid.NewGuid();
    public static readonly Guid Finance = Guid.NewGuid();
    public static readonly Guid Admin = Guid.NewGuid();

    public ServicingReadBackHarness H { get; }
    public ScheduleVersionRepository Versions { get; }
    public IRoleRepository Roles { get; }
    public AuditService Audit { get; }
    public TestSwitches Switches => H.Switches;

    public ScheduleHarness(string name, int repayments = 3)
    {
        H = new ServicingReadBackHarness(name, repayments: repayments);
        H.Switches.On.Add(FinancialSwitchNames.ScheduleVersionsEnabled);
        Versions = new ScheduleVersionRepository(H.Db);
        var roles = new Mock<IRoleRepository>();
        roles.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) =>
                id == RiskManager ? [Role(R.RiskManager)]
                : id == Finance ? [Role(R.GMFinance)]
                : id == Admin ? [Role(R.SystemAdmin)]
                : id == Officer ? [Role(R.CreditOfficer)]
                : (IReadOnlyList<ApplicationRole>)[]);
        Roles = roles.Object;
        Audit = new AuditService(new AuditLogRepository(H.Db), new DataAccessLogRepository(H.Db), H.Db);
    }

    private static ApplicationRole Role(string name) => ApplicationRole.Create(name, name, RoleType.System);

    public ServicingPortalEventWriter Portal() => new(H.Repo, new RhshfCallbackAttemptRepository(H.Db));

    public ScheduleVersionRecorder Recorder() =>
        new(Versions, H.Repo, Portal(), Switches, NullLogger<ScheduleVersionRecorder>.Instance, () => H.Sim.UtcNow());

    public LoanServicingSync Sync() => new(
        H.Cbs, H.Repo, Portal(), Switches, H.Db,
        new ServicingReadBackSettings { GrainOffsetPaymentTypeId = Infrastructure.ExternalServices.FineractDirect.Simulator.SimPaymentType.GmpOffset.Id },
        NullLogger<LoanServicingSync>.Instance, () => H.Sim.UtcNow(), Recorder());

    public Task<ServicingFacilitySyncCounts> ReadAsync(bool reconcile = true) =>
        Sync().SyncAsync(H.Facility, new ServicingSyncContext(null, "test", reconcile));

    public ScheduleAmendmentExecutor Executor() => new(Versions, new CreditFacilityRepository(H.Db), H.Repo, H.Cbs, Recorder(), Portal(), Switches,
        new ServicingReadBackSettings(), NullLogger<ScheduleAmendmentExecutor>.Instance, () => H.Sim.UtcNow());

    public ScheduleAmendmentApproval Approval() => new(Roles);

    public RequestScheduleAmendmentHandler RequestHandler() =>
        new(new CreditFacilityRepository(H.Db), Versions, Approval(), Switches, Audit);

    public ApproveScheduleAmendmentHandler ApproveHandler() => new(Versions, Approval(), Executor(), Audit);
    public RejectScheduleAmendmentHandler RejectHandler() => new(Versions, Approval(), Audit);
    public RetryScheduleAmendmentHandler RetryHandler() => new(Versions, Approval(), Executor());

    public Task<Application.Common.ApplicationResult<ScheduleAmendmentDto>> RequestAsync(ScheduleAmendmentKind kind, ScheduleAmendmentTerms terms,
        Guid? user = null) =>
        RequestHandler().Handle(new RequestScheduleAmendmentCommand(H.Facility.Id, kind, terms, "Harvest failed; borrower asked for more time",
            "BOA/CRD/2026/118", user ?? Officer, "Ngozi Okafor"));

    public Task<Application.Common.ApplicationResult<ScheduleAmendmentDto>> ApproveAsync(Guid requestId, Guid? user = null) =>
        ApproveHandler().Handle(new ApproveScheduleAmendmentCommand(requestId, user ?? RiskManager, "Tunde Bakare"));

    public List<ScheduleVersion> AllVersions() =>
        H.Db.ScheduleVersions.Include(v => v.Lines).AsSplitQuery().OrderBy(v => v.VersionNumber).ToList();

    public ScheduleVersion Active() => AllVersions().Single(v => v.Status == ScheduleVersionStatus.Active);
}
