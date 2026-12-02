using CRMS.Application.Common;
using CRMS.Application.Billing;
using CRMS.Domain.Aggregates.Billing;
using CRMS.Application.CreditBureau.DTOs;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.CreditBureau.Commands;

public record RequestBureauReportCommand(
    string BVN,
    string SubjectName,
    Guid RequestedByUserId,
    CreditBureauProvider Provider = CreditBureauProvider.SmartComply,
    Guid? LoanApplicationId = null,
    bool IncludePdf = false
) : IRequest<ApplicationResult<BureauReportDto>>;

public class RequestBureauReportHandler : IRequestHandler<RequestBureauReportCommand, ApplicationResult<BureauReportDto>>
{
    private readonly IBureauReportRepository _repository;
    private readonly BureauCheckRunner _bureauChecks;
    private readonly IUnitOfWork _unitOfWork;

    public RequestBureauReportHandler(
        IBureauReportRepository repository,
        BureauCheckRunner bureauChecks,
        IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _bureauChecks = bureauChecks;
        _unitOfWork = unitOfWork;
    }

    public async Task<ApplicationResult<BureauReportDto>> Handle(RequestBureauReportCommand request, CancellationToken ct = default)
    {
        using var _billing = BillingContext.Begin(
            request.LoanApplicationId is null ? BillingFlow.Other : BillingFlow.Corporate, request.LoanApplicationId, null, "Individual", request.RequestedByUserId);
        var reportResult = BureauReport.Create(
            CreditBureauProvider.SmartComply,
            SubjectType.Individual,
            request.SubjectName,
            request.BVN,
            request.RequestedByUserId,
            request.LoanApplicationId,
            taxId: null,
            partyId: null,
            partyType: null
        );

        if (reportResult.IsFailure)
            return ApplicationResult<BureauReportDto>.Failure(reportResult.Error);

        var report = reportResult.Value;
        report.MarkProcessing();

        await _repository.AddAsync(report, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        // Consolidated SmartComply call or the older chain, by the ConsolidatedCredit switch; the
        // report comes back Completed, NotFound or Failed with its account rows.
        var outcome = await _bureauChecks.RunIndividualAsync(report, request.BVN, ct);
        _repository.Update(report);
        await _unitOfWork.SaveChangesAsync(ct);

        if (!outcome.Succeeded)
            return ApplicationResult<BureauReportDto>.Failure(outcome.Error ?? "The bureau check failed.");

        return ApplicationResult<BureauReportDto>.Success(MapToDto(report));
    }

    private static BureauReportDto MapToDto(BureauReport r) => new(
        r.Id,
        r.LoanApplicationId,
        r.Provider.ToString(),
        r.SubjectType.ToString(),
        r.Status.ToString(),
        r.BVN,
        r.RegistryId,
        r.SubjectName,
        r.CreditScore,
        r.ScoreGrade,
        r.ReportDate,
        r.TotalAccounts,
        r.ActiveLoans,
        r.PerformingAccounts,
        r.DelinquentFacilities,
        r.ClosedAccounts,
        r.TotalOutstandingBalance,
        r.TotalOverdue,
        r.TotalCreditLimit,
        r.MaxDelinquencyDays,
        r.HasLegalActions,
        r.RequestReference,
        r.RequestedAt,
        r.CompletedAt,
        r.ErrorMessage,
        r.FraudRiskScore,
        r.FraudRecommendation,
        r.PartyId,
        r.PartyType,
        r.Accounts.Select(a => new BureauAccountDto(
            a.Id, a.AccountNumber, a.CreditorName, a.AccountType, a.Status.ToString(),
            a.DelinquencyLevel.ToString(), a.CreditLimit, a.Balance, a.DateOpened,
            a.LastPaymentDate, a.PaymentProfile, a.LegalStatus.ToString()
        )).ToList(),
        r.ScoreFactors.Select(f => new BureauScoreFactorDto(
            f.Id, f.FactorCode, f.FactorDescription, f.Impact, f.Rank
        )).ToList(),
        BureauCallDto.From(r)
    );
}
