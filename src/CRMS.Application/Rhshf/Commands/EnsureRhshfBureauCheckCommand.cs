using CRMS.Application.Billing;
using CRMS.Domain.Aggregates.Billing;
using CRMS.Application.Common;
using CRMS.Application.CreditBureau;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// Runs the automated business credit-bureau pull at the CreditBureauCheck stage (§4 stage 2).
/// Idempotent: a no-op if the check already ran for this case. The pull goes through the shared
/// <see cref="BureauCheckRunner"/> and is kept as a <see cref="BureauReport"/> on the profile, the
/// same record the officer-run checks create, so a later batch run finds it and does not pull (and
/// pay) again. The profile's own flat bureau fields are kept in step because the queue and the
/// advisory read them.
/// </summary>
public record EnsureRhshfBureauCheckCommand(string Reference) : IRequest<ApplicationResult>;

public class EnsureRhshfBureauCheckHandler : IRequestHandler<EnsureRhshfBureauCheckCommand, ApplicationResult>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IBureauReportRepository _bureauRepo;
    private readonly BureauCheckRunner _bureauChecks;
    private readonly IUnitOfWork _uow;

    public EnsureRhshfBureauCheckHandler(IRhshfCreditProfileRepository repo, IBureauReportRepository bureauRepo,
        BureauCheckRunner bureauChecks, IUnitOfWork uow)
    {
        _repo = repo;
        _bureauRepo = bureauRepo;
        _bureauChecks = bureauChecks;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(EnsureRhshfBureauCheckCommand request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");
        using var _billing = BillingContext.Begin(BillingFlow.Rhshf, profile.Id, profile.Reference, "Company");

        if (profile.BureauCheckOutcome != RhshfBureauOutcome.NotRun)
            return ApplicationResult.Success(); // already run — idempotent no-op

        // Requested by the system (no staff user): the FAC's submission triggers this stage.
        var reportResult = BureauReport.Create(
            CreditBureauProvider.SmartComply, SubjectType.Business, profile.CompanyName, null, Guid.Empty,
            loanApplicationId: null, nampApplicationId: null, taxId: profile.RcNumber,
            partyId: null, partyType: "RhshfCompany", rhshfCreditProfileId: profile.Id);
        if (reportResult.IsFailure)
        {
            profile.RecordBureauCheckFailure();
            await _uow.SaveChangesAsync(ct);
            return ApplicationResult.Success(); // failure is recorded, not surfaced as a blocking error
        }

        var report = reportResult.Value;
        report.MarkProcessing();
        var outcome = await _bureauChecks.RunBusinessAsync(report, profile.RcNumber, ct);
        await _bureauRepo.AddAsync(report, ct);

        if (!outcome.Succeeded)
        {
            // "Not found" means every bureau answered and holds nothing — not a failed pull.
            if (outcome.NotFound)
                profile.RecordBureauCheckNoRecord();
            else
                profile.RecordBureauCheckFailure();
            await _uow.SaveChangesAsync(ct);
            return ApplicationResult.Success();
        }

        // Same "has credit issues" rule already used elsewhere in this codebase (ProcessLoanCreditChecksCommand).
        profile.RecordBureauCheck(
            outcome: report.DelinquentFacilities > 0 ? RhshfBureauOutcome.Flagged : RhshfBureauOutcome.Cleared,
            totalLoans: report.TotalAccounts,
            activeLoans: report.ActiveLoans,
            delinquentFacilities: report.DelinquentFacilities,
            totalOutstanding: report.TotalOutstandingBalance,
            totalOverdue: report.TotalOverdue,
            rawJson: report.RawResponseJson ?? "{}");

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
