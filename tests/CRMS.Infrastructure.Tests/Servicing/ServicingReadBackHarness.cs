using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Common;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.ExternalServices.FineractDirect.Simulator;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests.Servicing;

/// <summary>Financial switches for tests: on only when named.</summary>
internal sealed class TestSwitches(params string[] on) : IFinancialSwitches
{
    public HashSet<string> On { get; } = [.. on];
    public Task<bool> IsOnAsync(string name, string? programme = null, string? product = null, CancellationToken ct = default) =>
        Task.FromResult(On.Contains(name));
}

/// <summary>A core banking that cannot be reached: every read fails, as on a timeout.</summary>
internal sealed class UnreachableCoreBanking(IFineractDirectService inner) : IFineractDirectService
{
    public bool Down { get; set; } = true;

    public Task<Result<FineractLoanWithTransactions>> GetLoanWithTransactionsAsync(long loanId, CancellationToken ct = default) =>
        Down ? Task.FromResult(Result.Failure<FineractLoanWithTransactions>("Core banking did not answer in time."))
             : inner.GetLoanWithTransactionsAsync(loanId, ct);

    /// <summary>Only the standing-instruction history fails; the loan still reads.</summary>
    public bool HistoryDown { get; set; }

    public Task<Result<IReadOnlyList<FineractStandingInstructionRun>>> GetStandingInstructionHistoryAsync(StandingInstructionHistoryQuery q, CancellationToken ct = default) =>
        HistoryDown ? Task.FromResult(Result.Failure<IReadOnlyList<FineractStandingInstructionRun>>("Core banking did not answer in time."))
                    : inner.GetStandingInstructionHistoryAsync(q, ct);

    public Task<Result<ProposedRepaymentSchedule>> CalculateRepaymentScheduleAsync(ScheduleCalculationRequest r, CancellationToken ct = default) => inner.CalculateRepaymentScheduleAsync(r, ct);
    public Task<Result<ClientAccountSummary>> GetClientAccountsAsync(long clientId, CancellationToken ct = default) => inner.GetClientAccountsAsync(clientId, ct);
    public Task<Result<FineractLoanDetail>> GetLoanDetailAsync(long loanId, CancellationToken ct = default) => inner.GetLoanDetailAsync(loanId, ct);
    public Task<Result<CustomerExposure>> GetCustomerExposureAsync(long c, string a, string n, CancellationToken ct = default) => inner.GetCustomerExposureAsync(c, a, n, ct);
    public Task<Result<IReadOnlyList<FineractLoanProduct>>> GetLoanProductsAsync(bool activeOnly = true, CancellationToken ct = default) => inner.GetLoanProductsAsync(activeOnly, ct);
    public Task<Result<FineractClientInfo>> GetClientByIdAsync(long clientId, CancellationToken ct = default) => inner.GetClientByIdAsync(clientId, ct);
    public Task<Result<FineractBookingResult>> BookApprovedLoanAsync(FineractLoanBookingRequest r, CancellationToken ct = default) => inner.BookApprovedLoanAsync(r, ct);
    public Task<Result<NampBoaAccountInfo>> GetNampBoaAccountAsync(string a, CancellationToken ct = default) => inner.GetNampBoaAccountAsync(a, ct);
    public Task<Result<IReadOnlyList<FineractClientMatch>>> FindClientsAsync(FineractClientSearch s, bool includeAccounts = true, CancellationToken ct = default) => inner.FindClientsAsync(s, includeAccounts, ct);
    public Task<Result<ProposedRepaymentSchedule>> PreviewBookingScheduleAsync(LoanSchedulePreviewRequest r, CancellationToken ct = default) => inner.PreviewBookingScheduleAsync(r, ct);

    // Reschedule passes through unless core banking is down.
    public Task<Result<long>> CreateRescheduleRequestAsync(FineractRescheduleRequest r, CancellationToken ct = default) =>
        Down ? Task.FromResult(Result.Failure<long>("Core banking did not answer in time.")) : inner.CreateRescheduleRequestAsync(r, ct);
    public Task<Result> ApproveRescheduleRequestAsync(long id, DateOnly on, CancellationToken ct = default) =>
        Down ? Task.FromResult(Result.Failure("Core banking did not answer in time.")) : inner.ApproveRescheduleRequestAsync(id, on, ct);
    public Task<Result<FineractRescheduleRequestState>> GetRescheduleRequestAsync(long id, CancellationToken ct = default) => inner.GetRescheduleRequestAsync(id, ct);
    public Task<Result<IReadOnlyList<FineractRescheduleRequestState>>> GetRescheduleRequestsAsync(CancellationToken ct = default) => inner.GetRescheduleRequestsAsync(ct);
}

/// <summary>
/// An RH-SHF case booked as a facility against a loan in the core banking simulator, with the CRMS's
/// real read-back wired to it over an in-memory database. Nothing here reaches the sandbox.
/// </summary>
internal sealed class ServicingReadBackHarness
{
    public static readonly DateOnly Disbursed = new(2026, 9, 1);
    public const decimal Principal = FacilityTestCases.RhshfAmount;

    public CoreBankingSimulator Sim { get; } = new() { UtcNow = () => new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc) };
    public CRMSDbContext Db { get; }
    public RhshfCreditProfile Profile { get; }
    public CreditFacility Facility { get; private set; }
    public SimLoan Loan { get; }
    public SimSavingsAccount Savings { get; }
    public TestSwitches Switches { get; } = new(FinancialSwitchNames.ServicingReadBackEnabled, FinancialSwitchNames.ServicingReconciliationEnabled);
    public UnreachableCoreBanking Cbs { get; }
    public LoanServicingRepository Repo { get; }

    /// <param name="loanPrincipal">The loan core banking books; the facility's approved amount stays the case's.</param>
    public ServicingReadBackHarness(string name, decimal savings = 0m, decimal? recordedDrawn = null, int repayments = 3,
        decimal? loanPrincipal = null, decimal annualRate = 12m)
    {
        var principal = loanPrincipal ?? Principal;
        Db = FacilityTestCases.NewDb(name);
        Sim.AddLoanProduct(77, "RH-SHF Inputs", annualRate, defaultNumberOfRepayments: repayments);
        var client = Sim.AddClient("Alliedsoft Limited");
        Savings = Sim.AddSavingsAccount(client.Id, "0123456789", savings);
        Loan = Sim.CreateLoan(client.Id, 77, principal, repayments, 1, annualRate, Disbursed, Disbursed, null, Savings.Id, true).Value!;
        Sim.Approve(Loan.Id, Disbursed, null);
        Sim.Disburse(Loan.Id, Disbursed, null, toSavings: false);

        Profile = FacilityTestCases.RhshfDisbursed(Loan.Id, Loan.AccountNo);
        Db.RhshfCreditProfiles.Add(Profile);
        Facility = CreditFacility.Create(FacilityOrigins.ForRhshf(Profile, Profile.CurrentCycleNumber, Principal, null, null)).Value;
        Facility.RecordAttempt(new FacilityBookingAttemptDetails(
            FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: Loan.Id, CbsLoanAccountNumber: Loan.AccountNo,
            CbsClientId: client.Id, Principal: recordedDrawn ?? principal, DisbursedOn: Disbursed));
        Db.CreditFacilities.Add(Facility);
        Db.SaveChanges();

        Cbs = new UnreachableCoreBanking(Sim.CreateFineractDirectService()) { Down = false };
        Repo = new LoanServicingRepository(Db);
    }

    public ServicingPortalEventWriter Writer() => new(Repo, new RhshfCallbackAttemptRepository(Db));

    /// <summary>The booking check and the lifecycle updates are wired as in the host; both read their switch.</summary>
    public FacilityBookingCheck BookingCheck() => new(Repo, new RhshfCreditProfileRepository(Db), new RhshfOfferRepository(Db), Switches);

    public LoanServicingSync Sync()
    {
        var writer = Writer();
        return new(Cbs, Repo, writer, Switches, Db,
            new ServicingReadBackSettings { GrainOffsetPaymentTypeId = SimPaymentType.GmpOffset.Id },
            NullLogger<LoanServicingSync>.Instance, () => Sim.UtcNow(), null, new ServicingLifecycleUpdates(Repo, writer, Switches), BookingCheck());
    }

    public ServicingReconciliationJob Job() => new(
        Repo, new CreditFacilityRepository(Db), Sync(), Switches, Db, NullLogger<ServicingReconciliationJob>.Instance);

    public Task<ServicingFacilitySyncCounts> ReadAsync(bool reconcile = true) =>
        Sync().SyncAsync(Facility, new ServicingSyncContext(null, "test", reconcile));

    public List<LoanFinancialEvent> Events() => Db.LoanFinancialEvents.OrderBy(e => e.CbsTransactionId).ThenBy(e => e.Revision).ToList();
    public List<LoanBalanceProjection> Projections() => Db.LoanBalanceProjections.OrderBy(p => p.ProjectionVersion).ToList();
    public List<ServicingPortalEvent> PortalEvents() => Db.ServicingPortalEvents.OrderBy(e => e.OccurredAt).ThenBy(e => e.FamilyVersion).ToList();

    public SimTransaction Repay(decimal amount, DateOnly on, SimPaymentType? type = null) =>
        Sim.Repay(Loan.Id, on, amount, null, paymentType: type).Value!;
}
