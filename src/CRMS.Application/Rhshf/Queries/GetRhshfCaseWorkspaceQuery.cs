using CRMS.Application.Common;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Queries;

public record GetRhshfCaseWorkspaceQuery(string Reference) : IRequest<ApplicationResult<RhshfCaseWorkspaceDto>>;

public class GetRhshfCaseWorkspaceHandler : IRequestHandler<GetRhshfCaseWorkspaceQuery, ApplicationResult<RhshfCaseWorkspaceDto>>
{
    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IUserNameResolver _names;
    private readonly IRhshfRoutingConfigRepository _routing;
    private readonly ILoanProductRepository? _products;

    public GetRhshfCaseWorkspaceHandler(
        IRhshfCreditProfileRepository repo, IUserNameResolver names, IRhshfRoutingConfigRepository routing,
        ILoanProductRepository? products = null)
    {
        _repo = repo;
        _names = names;
        _routing = routing;
        _products = products;
    }

    /// <summary>Friendly label for a committee tier — the same mapping the Committee tab will use so
    /// the two never disagree.</summary>
    private static string TierLabel(CommitteeType tier) => tier switch
    {
        CommitteeType.BranchCredit => "Branch",
        CommitteeType.ZonalCredit => "Zonal",
        CommitteeType.RegionalCredit => "Regional",
        CommitteeType.HeadOfficeCredit => "Head Office",
        CommitteeType.ManagementCredit => "Management",
        CommitteeType.BoardCredit => "Board",
        _ => tier.ToString(),
    };

    public async Task<ApplicationResult<RhshfCaseWorkspaceDto>> Handle(GetRhshfCaseWorkspaceQuery request, CancellationToken ct = default)
    {
        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult<RhshfCaseWorkspaceDto>.Failure("Case not found.");

        // One resolve pass across every actor on the case — appraisers, risk officers, ratifiers.
        var actorNames = await _names.ResolveManyAsync(
            profile.Appraisals.Select(a => a.CreditOfficerId)
                .Concat(profile.RiskReviews.Select(r => r.RiskOfficerId))
                .Concat(profile.Ratifications.Select(r => r.FinalApproverId)), ct);
        string Name(Guid id) => actorNames.TryGetValue(id, out var n) ? n : "—";

        // Resolve the committee tier from the amount under review (the recommended loan, else the EOP) up front — this is the same band table the
        // committee review is sized against later, so showing it now matches where the case will land.
        var routing = await _routing.ResolveAsync(profile.AmountUnderReview, ct);
        string? tierLabel = routing is null ? null : TierLabel(routing.Tier);
        string? tierBand = routing is null ? null
            : $"{profile.Currency} {routing.MinEopValue:N0} – {(routing.MaxEopValue >= 999_999_999_999m ? "above" : $"{profile.Currency} {routing.MaxEopValue:N0}")}";

        // The terms a new offer on this case would state. An offer already issued keeps its own,
        // which the Offer tab shows.
        var plan = _products is null ? null
            : (await _products.GetActiveRhshfProductAsync(ct))?.RhshfRepaymentPlanFor(profile.Season);

        var dto = new RhshfCaseWorkspaceDto(
            Reference: profile.Reference,
            SubmissionId: profile.SubmissionId,
            Status: profile.Status,
            InternalStage: profile.InternalStage,
            CurrentProfilingStage: profile.CurrentStage,
            CurrentCycleNumber: profile.CurrentCycleNumber,
            CompanyName: profile.CompanyName,
            RcNumber: profile.RcNumber,
            Tin: profile.Tin,
            BoaAccountNumber: profile.BoaAccountNumber,
            State: profile.State,
            Lga: profile.Lga,
            TotalEopValue: profile.TotalEopValue,
            Currency: profile.Currency,
            FarmerCount: profile.FarmerCount,
            EopLines: profile.EopLines.Select(l => new RhshfEopLineDto(
                l.Commodity, l.QuantityKg, l.UnitPricePerKg, l.LineValue,
                l.Supplier, l.Product, l.UnitOfMeasurement)).ToList(),
            BureauCheckOutcome: profile.BureauCheckOutcome,
            BureauTotalLoans: profile.BureauTotalLoans,
            BureauActiveLoans: profile.BureauActiveLoans,
            BureauDelinquentFacilities: profile.BureauDelinquentFacilities,
            BureauTotalOutstanding: profile.BureauTotalOutstanding,
            BureauTotalOverdue: profile.BureauTotalOverdue,
            BureauRawJson: profile.BureauRawJson,
            SupportingDocuments: profile.SupportingDocuments
                .Select(d => new RhshfSupportingDocumentDto(d.Id, d.FileName, d.SizeBytes, d.UploadedAt)
                {
                    Category = d.Category, ReusedFromReference = d.ReusedFromReference, OriginalUploadedAt = d.OriginalUploadedAt,
                    YearsText = d.YearsText,
                    DirectorId = d.DirectorId, ManagementStaffId = d.ManagementStaffId,
                    PersonName = profile.Directors.FirstOrDefault(p => p.Id == d.DirectorId)?.FullName
                        ?? profile.ManagementStaff.FirstOrDefault(p => p.Id == d.ManagementStaffId)?.FullName,
                    VerificationStatus = d.VerificationStatus, RejectionReason = d.RejectionReason, VerifiedAt = d.VerifiedAt,
                }).ToList(),
            Appraisals: profile.Appraisals
                .Select(a => new RhshfAppraisalDto(a.CycleNumber, a.CreditOfficerId, Name(a.CreditOfficerId), a.AppraisedAt, a.Outcome, a.Notes)).ToList(),
            RiskReviews: profile.RiskReviews
                .Select(r => new RhshfRiskReviewDto(r.CycleNumber, r.RiskOfficerId, Name(r.RiskOfficerId), r.ReviewedAt, r.Outcome, r.Notes)).ToList(),
            Ratifications: profile.Ratifications
                .Select(r => new RhshfRatificationDto(r.CycleNumber, r.FinalApproverId, Name(r.FinalApproverId), r.RatifiedAt, r.Outcome, r.ApprovedAmount, r.Notes)).ToList(),
            DecisionOutcome: profile.DecisionOutcome,
            ApprovedAmount: profile.ApprovedAmount,
            DecidedAt: profile.DecidedAt,
            DecidedBy: profile.DecidedBy,
            DecisionNotes: profile.DecisionNotes,
            BranchResolutionNote: profile.BranchResolutionNote,
            ReceivedAt: profile.ReceivedAt,
            UpdatedAt: profile.UpdatedAt,
            CommitteeTier: tierLabel,
            CommitteeTierBand: tierBand,
            FinancedFarmerCount: profile.FinancedFarmerCount,
            HasItemisedFinancing: profile.HasItemisedFinancing,
            OfferGapList: profile.OfferDataGaps().ToList(),
            Amendment: profile.CurrentCycleAmendment is { } amendment
                ? new RhshfAmendmentNoticeDto(
                    amendment.AmendedAt, amendment.CycleNumber, amendment.ReplacedCycleNumber,
                    amendment.PreviousTotalEopValue, amendment.NewTotalEopValue,
                    amendment.Changes.Select(c => c.Describe()).ToList())
                : null,
            IsTestData: profile.IsTestData,
            ProgrammeCode: profile.ProgrammeCode,
            ProgrammeName: profile.ProgrammeName,
            SessionCode: profile.SessionCode,
            SessionName: profile.SessionName,
            Season: profile.Season,
            SeasonSetManually: profile.SeasonSetManually,
            SeasonTerms: plan?.Describe(),
            ContactEmail: profile.ContactEmail,
            ContactPhone: profile.ContactPhone,
            CertifiedByAdmin: string.IsNullOrWhiteSpace(profile.CertifiedByAdmin) ? null : profile.CertifiedByAdmin,
            CertifiedAt: profile.CertifiedAt,
            Financing: MapFinancing(profile),
            RecommendedLoanAmount: profile.CurrentRecommendedAmount);

        return ApplicationResult<RhshfCaseWorkspaceDto>.Success(dto);
    }

    /// <summary>Charges in the order the programme states them: insurance, working capital, the
    /// technology fee, then anything else.</summary>
    private static int ChargeOrder(string code) => code switch
    {
        "insurance" => 0,
        "workingCapital" => 1,
        "techServicesFee" => 2,
        _ => 3,
    };

    /// <summary>The itemised breakdown as received, or null when the portal sent none.</summary>
    public static RhshfFinancingViewDto? MapFinancing(CRMS.Domain.Aggregates.Rhshf.RhshfCreditProfile profile)
    {
        if (!profile.HasItemisedFinancing)
            return null;

        return new RhshfFinancingViewDto(
            InputsTotal: profile.FinancingInputsTotal,
            PackagingExcessTotal: profile.FinancingPackagingExcessTotal,
            ChargesTotal: profile.FinancingChargesTotal,
            ApprovedEopTotal: profile.ApprovedEopTotal,
            LoanAmount: profile.FinancedLoanAmount,
            ExcludedFromLoan: profile.ExcludedFromLoan,
            Eops: profile.FinancingEops.OrderBy(e => e.EopApprovedAt).ThenBy(e => e.DisplayReference).Select(e => new RhshfFinancingEopViewDto(
                e.EopId, e.DisplayReference, e.Crop, e.State, e.Farmers, e.Inputs, e.PackagingExcess,
                e.Insurance, e.WorkingCapital, e.TechServicesFee, e.ApprovedTotal, e.LoanAmount,
                e.EopApprovedAt, e.EopRevision, e.SnapshotHashCheck)).ToList(),
            Lines: profile.FinancingLines.Select(l => new RhshfFinancingLineViewDto(
                l.EopId, l.Crop, l.Category, l.Item, l.SpecificInput, l.Supplier, l.QuantityPerFarmer,
                l.Unit, l.UnitPrice, l.Basis, l.Farmers, l.Amount, l.PackagingExcess, l.InLoan)
            {
                PackDisplay = l.PackDisplay(profile.Currency),
                BaseUnit = l.BaseUnit,
                ProcurementQuantity = l.ProcurementQuantity,
                PackagingExcessQuantity = l.PackagingExcessQuantity,
                PriceVersion = l.PriceVersion,
                PriceVersionId = l.PriceVersionId,
                SupplierProductId = l.SupplierProductId,
                ProviderName = l.ProviderName,
                ProviderServiceType = l.ProviderServiceType,
                ProviderRate = l.ProviderRate,
                ProviderRateBasis = l.ProviderRateBasis,
                ProviderRateVersion = l.ProviderRateVersion,
                ProviderBillableQuantity = l.ProviderBillableQuantity,
                ProviderAssignmentId = l.ProviderAssignmentId,
                LineId = l.LineId?.ToString(),
                SupplierCatalogueReference = l.SupplierCatalogueReference,
                ProviderStatus = l.ProviderStatus,
                ServiceInputReference = l.ServiceInputReference,
                ProviderRegistrationReference = l.ProviderRegistrationReference,
                ProviderRateId = l.ProviderRateId,
                ProviderAssignmentStatus = l.ProviderAssignmentStatus,
            }).ToList(),
            Charges: profile.FinancingCharges.OrderBy(c => ChargeOrder(c.Code)).ThenBy(c => c.Label).Select(c => new RhshfFinancingChargeViewDto(
                c.Code, c.Label, c.Rate, c.RateBasis, c.Amount, c.InLoan)).ToList())
        {
            PortalFinancedFarmerCount = profile.PortalFinancedFarmerCount,
            PortalFinancedFarmerCountBasis = profile.PortalFinancedFarmerCountBasis,
            PortalDistinctFinancedFarmerCount = profile.PortalDistinctFinancedFarmerCount,
        };
    }
}
