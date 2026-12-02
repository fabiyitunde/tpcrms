using CRMS.Application.Common;
using CRMS.Application.Namp.Commands;
using CRMS.Application.Namp.DTOs;
using CRMS.Domain.Aggregates.CreditBureau;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CM = CRMS.Domain.Aggregates.Committee;

namespace CRMS.Application.Namp.Queries;

public record GetNampApplicationByIdQuery(Guid Id)
    : IRequest<ApplicationResult<NampApplicationDto>>;

public class GetNampApplicationByIdHandler
    : IRequestHandler<GetNampApplicationByIdQuery, ApplicationResult<NampApplicationDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly IBureauReportRepository _bureauRepo;

    public GetNampApplicationByIdHandler(INampApplicationRepository repo, IBureauReportRepository bureauRepo)
    {
        _repo = repo;
        _bureauRepo = bureauRepo;
    }

    public async Task<ApplicationResult<NampApplicationDto>> Handle(
        GetNampApplicationByIdQuery request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdWithDetailsAsync(request.Id, ct);
        if (app is null)
            return ApplicationResult<NampApplicationDto>.Failure("NAMP application not found.");

        var finReport = await _repo.GetFinancialAppraisalReportAsync(request.Id, ct);
        var bureauReports = await _bureauRepo.GetByNampApplicationIdAsync(request.Id, ct);

        return ApplicationResult<NampApplicationDto>.Success(MapToDto(app, finReport, bureauReports));
    }

    internal static NampApplicationDto MapToDto(
        NampApplication app,
        NampFinancialAppraisalReport? finReport = null,
        IReadOnlyList<BureauReport>? bureauReports = null) => new(
        app.Id,
        app.ApplicationNumber,
        app.ApplicationReference,
        app.Status.ToString(),
        app.LoanProductId,
        app.ApplicantName,
        app.BoaAccountNumber,
        app.ApplicantPhone,
        app.ApplicantEmail,
        app.ApplicantCategory.ToString(),
        app.EquipmentDescription,
        app.EquipmentValue,
        app.EquipmentCartJson,
        app.BranchId,
        app.OfficeId,
        app.LocationId,
        app.CommitteeTier.ToString(),
        app.RecalledByUserId,
        app.RecalledAt,
        app.SubmittedAt,
        // Extended applicant info
        app.Nin,
        app.Bvn,
        app.BoaAccountName,
        app.LoanPurpose,
        app.IndustrySector,
        app.RequestedTenorMonths,
        app.DateOfBirth,
        app.StateOfResidence,
        app.LocalGovernmentArea,
        app.CompanyName,
        app.RcNumber,
        // Individual credit profile
        app.Occupation,
        app.EmployerName,
        app.EmploymentStatus,
        app.YearsOfExperience,
        app.NumberOfDependants,
        app.EstimatedMonthlyIncome,
        app.OtherIncomeSource,
        app.OtherMonthlyIncome,
        app.MonthlyLivingExpenses,
        app.OwnedAssetsDescription,
        app.EstimatedNetWorth,
        app.ExistingLoanObligations,
        // Equity & loan amounts
        app.EquityPercent,
        app.CartTotal,
        app.EquityAmount,
        app.LoanAmount,
        // Workflow stages
        app.FinancialAppraisalByUserId,
        app.FinancialAppraisalAt,
        app.FinancialAppraisalNote,
        app.RiskReviewedByUserId,
        app.RiskReviewedAt,
        app.RiskReviewNote,
        app.RiskReturnNote,
        app.RiskDeclineNote,
        app.CurrentCommitteeReviewId,
        app.CommitteeDecisionAt,
        app.CommitteeDecisionNote,
        app.RatifiedByUserId,
        app.RatifiedAt,
        app.OfferLetterStoragePath,
        app.LeaseAgreementStoragePath,
        app.GpsConsentFormStoragePath,
        app.OfferGeneratedAt,
        app.OfferAcceptedAt,
        app.OfferLapsedAt,
        app.LegalClearedByUserId,
        app.LegalClearedAt,
        app.LegalClearanceNote,
        app.LegalDeclineNote,
        app.LegalReturnNote,
        app.PreDeploymentVerifiedByUserId,
        app.PreDeploymentVerifiedAt,
        app.PreDeploymentNote,
        app.DeployedByUserId,
        app.DeployedAt,
        app.GpsActivated,
        app.DeploymentNote,
        app.FineractClientId,
        app.FineractProductId,
        app.FineractProductName,
        app.FineractNominalInterestRate,
        app.ApprovedInterestRate,
        app.FineractLoanId,
        app.FineractLoanAccountNumber,
        app.FineractDisbursedOn,
        app.CreatedAt,
        app.ModifiedAt,
        app.Documents.Select(d => new NampDocumentDto(
            d.Id,
            d.Stage.ToString(),
            d.Category.ToString(),
            d.FileName,
            d.ContentType,
            d.FileSize,
            d.StoragePath,
            d.Description,
            d.UploadedAt,
            d.UploadedByUserId
        )).ToList(),
        app.StatusHistory.Select(h => new NampStatusHistoryDto(
            h.Id,
            h.Status,
            h.ChangedAt,
            h.ChangedByUserId,
            h.Note
        )).ToList(),
        app.Guarantors.Select(g => new NampGuarantorDto(
            g.Id, g.FullName, g.Bvn, g.Nin, g.DateOfBirth, g.Gender,
            g.CompanyName, g.CompanyRegistrationNumber, g.Email, g.Phone, g.Address,
            g.GuarantorType, g.GuaranteeType, g.RelationshipToApplicant,
            g.IsDirector, g.IsShareholder, g.ShareholdingPercentage,
            g.DeclaredNetWorth, g.Occupation, g.EmployerName, g.MonthlyIncome,
            g.GuaranteeLimit, g.IsUnlimited
        )).ToList(),
        app.Collaterals.Select(c => new NampCollateralDto(
            c.Id, c.CollateralType, c.Description, c.AssetIdentifier,
            c.Location, c.OwnerName, c.OwnershipType,
            c.MarketValue, c.ForcedSaleValue,
            c.LienType, c.LienReference, c.LienRegistrationAuthority,
            c.IsInsured, c.InsurancePolicyNumber, c.InsuranceCompany,
            c.InsuredValue, c.InsuranceExpiryDate
        )).ToList(),
        app.FinancialStatements.Select(f => new NampFinancialStatementDto(
            f.Id, f.FinancialYear, f.YearEndDate, f.FinancialYearType, f.Currency,
            f.Revenue, f.GrossProfit, f.Ebitda, f.NetProfit,
            f.TotalAssets, f.TotalLiabilities, f.TotalEquity,
            f.NetCashFromOperating, f.AuditorName, f.AuditorFirm, f.AuditOpinion
        )).ToList(),
        finReport != null ? SaveNampFinancialAppraisalReportHandler.MapToDto(finReport) : null,
        (bureauReports ?? []).Select(r => new NampBureauReportDto(
            r.Id,
            r.SubjectName,
            r.PartyType ?? "NampApplicant",
            r.BVN ?? "",
            r.Status.ToString(),
            r.CreditScore,
            r.ScoreGrade,
            r.DelinquentFacilities,
            r.TotalOutstandingBalance,
            r.TotalOverdue,
            r.FraudRecommendation,
            r.ErrorMessage,
            r.CreatedAt,
            r.Provider.ToString(),
            CRMS.Application.CreditBureau.DTOs.BureauCallDto.From(r)
        )).ToList(),
        app.PreDeploymentChecklist.Select(i => new NampPreDeploymentChecklistItemDto(
            i.Id,
            i.TemplateItemId,
            i.Title,
            i.Description,
            i.RequiresDocumentUpload,
            i.DocumentCategory?.ToString(),
            i.IsMandatory,
            i.SortOrder,
            i.IsConfirmed,
            i.ConfirmedByUserId,
            i.ConfirmedAt,
            i.Notes
        )).ToList(),
        // CAC company profile
        app.CacStatus,
        app.CacEntityType,
        app.CacRegistrationDate,
        app.CacNatureOfBusiness,
        app.CacShareCapital,
        app.CacCompanyId,
        app.CacAddress,
        app.CacCity,
        app.CacState,
        app.CacFetchedAt,
        app.Directors.Select(d => new NampDirectorDto(
            d.Id,
            d.CacDirectorId,
            d.SourcedFromCac,
            d.FullName,
            d.Gender,
            d.DateOfBirth,
            d.Nationality,
            d.Occupation,
            d.Email,
            d.PhoneNumber,
            d.Address,
            d.IsChairman,
            d.DateOfAppointment,
            d.AffiliateType,
            d.TypeOfShares,
            d.NumSharesAllotted,
            d.ShareholdingPercent,
            d.Bvn,
            d.IdentityNumber,
            d.BvnVerified
        )).ToList(),
        app.CommitteeReturnedAt,
        app.CommitteeReturnNote,
        app.ReviewPassNumber,
        app.FinancialAppraisalRecords
            .OrderBy(r => r.PassNumber)
            .Select(r => new NampStagePassDto(
                r.PassNumber, r.AppraisedByUserId, null, r.AppraisedAt,
                r.IsApproved ? "Approved" : "Declined", r.Note))
            .ToList(),
        app.RiskReviewRecords
            .OrderBy(r => r.PassNumber)
            .Select(r => new NampStagePassDto(
                r.PassNumber, r.ReviewedByUserId, null, r.ReviewedAt,
                r.Outcome.ToString(), r.Note))
            .ToList()
    );
}

public record GetAllNampApplicationsQuery()
    : IRequest<ApplicationResult<List<NampApplicationSummaryDto>>>;

public class GetAllNampApplicationsHandler
    : IRequestHandler<GetAllNampApplicationsQuery, ApplicationResult<List<NampApplicationSummaryDto>>>
{
    /// <summary>The summary projection, shared so every list of NAMP applications carries the same
    /// columns — this was repeated inline in each query handler.</summary>
    internal static NampApplicationSummaryDto MapToSummary(Domain.Aggregates.Namp.NampApplication a) => new(
        a.Id,
        a.ApplicationNumber,
        a.ApplicationReference,
        a.Status.ToString(),
        a.ApplicantName,
        a.BoaAccountNumber,
        a.ApplicantCategory.ToString(),
        a.EquipmentValue,
        a.CommitteeTier.ToString(),
        a.BranchId,
        a.CreatedAt,
        a.SubmittedAt,
        a.CurrentCommitteeReviewId);

    private readonly INampApplicationRepository _repo;

    public GetAllNampApplicationsHandler(INampApplicationRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<NampApplicationSummaryDto>>> Handle(
        GetAllNampApplicationsQuery request, CancellationToken ct = default)
    {
        var apps = await _repo.GetAllAsync(ct);
        var dtos = apps.Select(a => new NampApplicationSummaryDto(
            a.Id,
            a.ApplicationNumber,
            a.ApplicationReference,
            a.Status.ToString(),
            a.ApplicantName,
            a.BoaAccountNumber,
            a.ApplicantCategory.ToString(),
            a.EquipmentValue,
            a.CommitteeTier.ToString(),
            a.BranchId,
            a.CreatedAt,
            a.SubmittedAt,
            a.CurrentCommitteeReviewId
        )).ToList();

        return ApplicationResult<List<NampApplicationSummaryDto>>.Success(dtos);
    }
}

public record GetNampApplicationsByStatusQuery(string Status, Guid? BranchId = null)
    : IRequest<ApplicationResult<List<NampApplicationSummaryDto>>>;

/// <summary>
/// Applications at a status, scoped as the bank scopes visibility: a null tier means every tier
/// (head office), and an empty branch list means every branch. A zone or region is expanded to its
/// branches by the caller, so this query never needs to know about the location hierarchy.
/// </summary>
public record GetNampApplicationsScopedQuery(
    string Status, string? Tier, IReadOnlyList<Guid>? BranchIds)
    : IRequest<ApplicationResult<List<NampApplicationSummaryDto>>>;

public class GetNampApplicationsScopedHandler
    : IRequestHandler<GetNampApplicationsScopedQuery, ApplicationResult<List<NampApplicationSummaryDto>>>
{
    private readonly INampApplicationRepository _repo;

    public GetNampApplicationsScopedHandler(INampApplicationRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<NampApplicationSummaryDto>>> Handle(
        GetNampApplicationsScopedQuery request, CancellationToken ct = default)
    {
        if (!Enum.TryParse<NampApplicationStatus>(request.Status, ignoreCase: true, out var status))
            return ApplicationResult<List<NampApplicationSummaryDto>>.Failure($"Unknown status: '{request.Status}'.");

        NampCommitteeTier? tier = null;
        if (!string.IsNullOrWhiteSpace(request.Tier))
        {
            if (!Enum.TryParse<NampCommitteeTier>(request.Tier, ignoreCase: true, out var parsed))
                return ApplicationResult<List<NampApplicationSummaryDto>>.Failure($"Unknown tier: '{request.Tier}'.");
            tier = parsed;
        }

        var apps = await _repo.GetByStatusScopedAsync(status, tier, request.BranchIds, ct);
        return ApplicationResult<List<NampApplicationSummaryDto>>.Success(
            apps.Select(GetAllNampApplicationsHandler.MapToSummary).ToList());
    }
}

public record GetNampApplicationsByStatusAndTierQuery(string Status, string Tier, Guid? BranchId = null)
    : IRequest<ApplicationResult<List<NampApplicationSummaryDto>>>;

public class GetNampApplicationsByStatusHandler
    : IRequestHandler<GetNampApplicationsByStatusQuery, ApplicationResult<List<NampApplicationSummaryDto>>>
{
    private readonly INampApplicationRepository _repo;

    public GetNampApplicationsByStatusHandler(INampApplicationRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<NampApplicationSummaryDto>>> Handle(
        GetNampApplicationsByStatusQuery request, CancellationToken ct = default)
    {
        if (!Enum.TryParse<NampApplicationStatus>(request.Status, ignoreCase: true, out var status))
            return ApplicationResult<List<NampApplicationSummaryDto>>.Failure($"Unknown status: '{request.Status}'.");

        var apps = await _repo.GetByStatusAsync(status, request.BranchId, ct);
        var dtos = apps.Select(a => new NampApplicationSummaryDto(
            a.Id,
            a.ApplicationNumber,
            a.ApplicationReference,
            a.Status.ToString(),
            a.ApplicantName,
            a.BoaAccountNumber,
            a.ApplicantCategory.ToString(),
            a.EquipmentValue,
            a.CommitteeTier.ToString(),
            a.BranchId,
            a.CreatedAt,
            a.SubmittedAt,
            a.CurrentCommitteeReviewId
        )).ToList();

        return ApplicationResult<List<NampApplicationSummaryDto>>.Success(dtos);
    }
}

public class GetNampApplicationsByStatusAndTierHandler
    : IRequestHandler<GetNampApplicationsByStatusAndTierQuery, ApplicationResult<List<NampApplicationSummaryDto>>>
{
    private readonly INampApplicationRepository _repo;

    public GetNampApplicationsByStatusAndTierHandler(INampApplicationRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<NampApplicationSummaryDto>>> Handle(
        GetNampApplicationsByStatusAndTierQuery request, CancellationToken ct = default)
    {
        if (!Enum.TryParse<NampApplicationStatus>(request.Status, ignoreCase: true, out var status))
            return ApplicationResult<List<NampApplicationSummaryDto>>.Failure($"Unknown status: '{request.Status}'.");

        if (!Enum.TryParse<NampCommitteeTier>(request.Tier, ignoreCase: true, out var tier))
            return ApplicationResult<List<NampApplicationSummaryDto>>.Failure($"Unknown tier: '{request.Tier}'.");

        var apps = await _repo.GetByStatusAndTierAsync(status, tier, request.BranchId, ct);
        var dtos = apps.Select(a => new NampApplicationSummaryDto(
            a.Id,
            a.ApplicationNumber,
            a.ApplicationReference,
            a.Status.ToString(),
            a.ApplicantName,
            a.BoaAccountNumber,
            a.ApplicantCategory.ToString(),
            a.EquipmentValue,
            a.CommitteeTier.ToString(),
            a.BranchId,
            a.CreatedAt,
            a.SubmittedAt,
            a.CurrentCommitteeReviewId
        )).ToList();

        return ApplicationResult<List<NampApplicationSummaryDto>>.Success(dtos);
    }
}

public record GetNampApplicationsByCommitteeMembershipQuery(Guid UserId)
    : IRequest<ApplicationResult<List<NampApplicationSummaryDto>>>;

public class GetNampApplicationsByCommitteeMembershipHandler
    : IRequestHandler<GetNampApplicationsByCommitteeMembershipQuery, ApplicationResult<List<NampApplicationSummaryDto>>>
{
    private readonly INampApplicationRepository _repo;

    public GetNampApplicationsByCommitteeMembershipHandler(INampApplicationRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<NampApplicationSummaryDto>>> Handle(
        GetNampApplicationsByCommitteeMembershipQuery request, CancellationToken ct = default)
    {
        var apps = await _repo.GetByCommitteeMembershipAsync(request.UserId, ct);
        var dtos = apps.Select(a => new NampApplicationSummaryDto(
            a.Id,
            a.ApplicationNumber,
            a.ApplicationReference,
            a.Status.ToString(),
            a.ApplicantName,
            a.BoaAccountNumber,
            a.ApplicantCategory.ToString(),
            a.EquipmentValue,
            a.CommitteeTier.ToString(),
            a.BranchId,
            a.CreatedAt,
            a.SubmittedAt,
            a.CurrentCommitteeReviewId
        )).ToList();

        return ApplicationResult<List<NampApplicationSummaryDto>>.Success(dtos);
    }
}

public record GetNampApplicationsByParticipationQuery(Guid UserId)
    : IRequest<ApplicationResult<List<NampApplicationSummaryDto>>>;

public class GetNampApplicationsByParticipationHandler
    : IRequestHandler<GetNampApplicationsByParticipationQuery, ApplicationResult<List<NampApplicationSummaryDto>>>
{
    private readonly INampApplicationRepository _repo;

    public GetNampApplicationsByParticipationHandler(INampApplicationRepository repo) => _repo = repo;

    public async Task<ApplicationResult<List<NampApplicationSummaryDto>>> Handle(
        GetNampApplicationsByParticipationQuery request, CancellationToken ct = default)
    {
        var apps = await _repo.GetByParticipationAsync(request.UserId, ct);
        var dtos = apps.Select(a => new NampApplicationSummaryDto(
            a.Id,
            a.ApplicationNumber,
            a.ApplicationReference,
            a.Status.ToString(),
            a.ApplicantName,
            a.BoaAccountNumber,
            a.ApplicantCategory.ToString(),
            a.EquipmentValue,
            a.CommitteeTier.ToString(),
            a.BranchId,
            a.CreatedAt,
            a.SubmittedAt,
            a.CurrentCommitteeReviewId
        )).ToList();

        return ApplicationResult<List<NampApplicationSummaryDto>>.Success(dtos);
    }
}

/// <summary>
/// Every committee round for an application, newest first — the live one plus any superseded by a
/// return for rework.
/// <para>
/// Votes from a superseded round stop counting but are deliberately kept, so that a return cannot be
/// used to quietly discard an unwanted vote and try again. This is what makes that claim visible: a
/// reader can see each round, who voted which way, and why the round was closed.
/// </para>
/// </summary>
public record GetNampCommitteeRoundsQuery(string ApplicationNumber, Guid? CurrentReviewId)
    : IRequest<ApplicationResult<List<NampCommitteeReviewDto>>>;

public class GetNampCommitteeRoundsHandler
    : IRequestHandler<GetNampCommitteeRoundsQuery, ApplicationResult<List<NampCommitteeReviewDto>>>
{
    private readonly ICommitteeReviewRepository _committeeRepo;

    public GetNampCommitteeRoundsHandler(ICommitteeReviewRepository committeeRepo) => _committeeRepo = committeeRepo;

    public async Task<ApplicationResult<List<NampCommitteeReviewDto>>> Handle(
        GetNampCommitteeRoundsQuery request, CancellationToken ct = default)
    {
        var reviews = await _committeeRepo.GetAllByApplicationNumberAsync(request.ApplicationNumber, ct);

        var dtos = reviews
            .Select(r => MapReview(r, isCurrent: request.CurrentReviewId.HasValue && r.Id == request.CurrentReviewId.Value))
            .ToList();

        return ApplicationResult<List<NampCommitteeReviewDto>>.Success(dtos);
    }

    internal static NampCommitteeReviewDto MapReview(
        Domain.Aggregates.Committee.CommitteeReview review, bool isCurrent) => new(
            review.Id,
            review.CommitteeType.ToString(),
            review.Status.ToString(),
            review.CirculatedAt,
            review.DeadlineAt,
            review.RequiredVotes,
            review.MinimumApprovalVotes,
            review.ApprovalVotes,
            review.RejectionVotes,
            review.AbstainVotes,
            review.PendingVotes,
            review.HasQuorum,
            review.HasMajorityApproval,
            review.IsOverdue,
            review.Members.Select(m => new NampCommitteeMemberViewDto(
                m.UserId, m.UserName, m.Role, m.IsChairperson, m.AssignedAt,
                m.Vote?.ToString(), m.VotedAt, m.VoteComment)).ToList(),
            review.FinalDecision?.ToString(),
            review.DecisionAt,
            review.DecisionRationale,
            isCurrent);
}

public record GetNampCommitteeReviewQuery(Guid CommitteeReviewId)
    : IRequest<ApplicationResult<NampCommitteeReviewDto>>;

public class GetNampCommitteeReviewHandler
    : IRequestHandler<GetNampCommitteeReviewQuery, ApplicationResult<NampCommitteeReviewDto>>
{
    private readonly ICommitteeReviewRepository _committeeRepo;

    public GetNampCommitteeReviewHandler(ICommitteeReviewRepository committeeRepo) => _committeeRepo = committeeRepo;

    public async Task<ApplicationResult<NampCommitteeReviewDto>> Handle(
        GetNampCommitteeReviewQuery request, CancellationToken ct = default)
    {
        var review = await _committeeRepo.GetByIdAsync(request.CommitteeReviewId, ct);
        if (review is null)
            return ApplicationResult<NampCommitteeReviewDto>.Failure("Committee review not found.");

        var dto = new NampCommitteeReviewDto(
            review.Id,
            review.CommitteeType.ToString(),
            review.Status.ToString(),
            review.CirculatedAt,
            review.DeadlineAt,
            review.RequiredVotes,
            review.MinimumApprovalVotes,
            review.ApprovalVotes,
            review.RejectionVotes,
            review.AbstainVotes,
            review.PendingVotes,
            review.HasQuorum,
            review.HasMajorityApproval,
            review.IsOverdue,
            review.Members.Select(m => new NampCommitteeMemberViewDto(
                m.UserId,
                m.UserName,
                m.Role,
                m.IsChairperson,
                m.AssignedAt,
                m.Vote?.ToString(),
                m.VotedAt,
                m.VoteComment
            )).ToList()
        );

        return ApplicationResult<NampCommitteeReviewDto>.Success(dto);
    }
}

// ── Loan Account (live from Fineract) ────────────────────────────────────

public record GetNampLoanAccountQuery(Guid NampApplicationId)
    : IRequest<ApplicationResult<NampLoanAccountDto>>;

public class GetNampLoanAccountHandler
    : IRequestHandler<GetNampLoanAccountQuery, ApplicationResult<NampLoanAccountDto>>
{
    private readonly INampApplicationRepository _repo;
    private readonly IFineractDirectService _fineract;

    public GetNampLoanAccountHandler(INampApplicationRepository repo, IFineractDirectService fineract)
    {
        _repo = repo;
        _fineract = fineract;
    }

    public async Task<ApplicationResult<NampLoanAccountDto>> Handle(
        GetNampLoanAccountQuery request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdAsync(request.NampApplicationId, ct);
        if (app is null)
            return ApplicationResult<NampLoanAccountDto>.Failure("NAMP application not found.");

        if (app.FineractLoanId is null)
            return ApplicationResult<NampLoanAccountDto>.Failure("No Core Banking loan account is linked to this application.");

        var result = await _fineract.GetLoanDetailAsync(app.FineractLoanId.Value, ct);
        if (!result.IsSuccess)
            return ApplicationResult<NampLoanAccountDto>.Failure($"Could not load loan account from Fineract: {result.Error}");

        var loan = result.Value;
        var now = DateTime.UtcNow;

        var dto = new NampLoanAccountDto(
            LoanId: loan.Id,
            AccountNo: loan.AccountNo,
            ProductName: loan.ProductName,
            Status: loan.Status,
            DisbursementDate: loan.DisbursementDate,
            MaturityDate: loan.MaturityDate,
            TotalExpectedRepayment: loan.Summary.TotalExpectedRepayment,
            TotalRepayment: loan.Summary.TotalRepayment,
            TotalOutstanding: loan.Summary.TotalOutstanding,
            PrincipalDisbursed: loan.Summary.PrincipalDisbursed,
            PrincipalPaid: loan.Summary.PrincipalPaid,
            PrincipalOutstanding: loan.Summary.PrincipalOutstanding,
            InterestCharged: loan.Summary.InterestCharged,
            InterestPaid: loan.Summary.InterestPaid,
            InterestOutstanding: loan.Summary.InterestOutstanding,
            PenaltyChargesOutstanding: loan.Summary.PenaltyChargesOutstanding,
            Schedule: loan.RepaymentSchedule
                .Where(p => p.Period > 0)   // period 0 is the disbursement row, not a repayment
                .Select(p => new NampLoanSchedulePeriodDto(
                    Period: p.Period,
                    DueDate: p.DueDate,
                    PrincipalDue: p.PrincipalDue,
                    PrincipalPaid: p.PrincipalPaid,
                    InterestDue: p.InterestDue,
                    InterestPaid: p.InterestPaid,
                    TotalDue: p.TotalDue,
                    TotalPaid: p.TotalPaid,
                    TotalOutstanding: p.TotalOutstanding,
                    Complete: p.Complete,
                    IsOverdue: !p.Complete && p.DueDate < now
                ))
                .ToList()
        );

        return ApplicationResult<NampLoanAccountDto>.Success(dto);
    }
}

public record GetNampPreDeploymentChecklistTemplatesQuery
    : IRequest<ApplicationResult<List<NampPreDeploymentChecklistTemplateDto>>>;

public class GetNampPreDeploymentChecklistTemplatesHandler
    : IRequestHandler<GetNampPreDeploymentChecklistTemplatesQuery, ApplicationResult<List<NampPreDeploymentChecklistTemplateDto>>>
{
    private readonly INampPreDeploymentChecklistTemplateRepository _repo;

    public GetNampPreDeploymentChecklistTemplatesHandler(INampPreDeploymentChecklistTemplateRepository repo)
        => _repo = repo;

    public async Task<ApplicationResult<List<NampPreDeploymentChecklistTemplateDto>>> Handle(
        GetNampPreDeploymentChecklistTemplatesQuery request, CancellationToken ct = default)
    {
        var templates = await _repo.GetAllAsync(ct);
        var dtos = templates.Select(t => new NampPreDeploymentChecklistTemplateDto(
            t.Id, t.Title, t.Description, t.RequiresDocumentUpload,
            t.DocumentCategory?.ToString(), t.IsMandatory, t.SortOrder, t.IsActive, t.CreatedAt
        )).ToList();
        return ApplicationResult<List<NampPreDeploymentChecklistTemplateDto>>.Success(dtos);
    }
}
