using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Queries;

namespace CRMS.Application.Rhshf.Interfaces;

/// <summary>
/// Generates the RH-SHF Loan Pack — the consolidated case dossier an approving tier reviews and files,
/// mirroring NAMP's and corporate's loan packs but for RH-SHF's data (EOP input package, crop-economics
/// appraisal, per-subject bureau, collateral/guarantors, committee votes, ratification, disbursement,
/// AI advisory, and the audit trail). It composes the existing section DTOs rather than re-deriving
/// them, so the pack always matches what the Detail tabs show.
/// </summary>
public interface IRhshfLoanPackGenerator
{
    Task<byte[]> GenerateAsync(RhshfLoanPackData data, CancellationToken ct = default);
}

public record RhshfLoanPackData(
    string BankName,
    string GeneratedBy,
    DateTime GeneratedAt,
    RhshfCaseWorkspaceDto Workspace,
    RhshfDirectorsDto? Directors,
    IReadOnlyList<RhshfBureauReportDto> BureauReports,
    RhshfFinancialAppraisalDto? FinancialAppraisal,
    IReadOnlyList<RhshfCollateralDto> Collaterals,
    IReadOnlyList<RhshfGuarantorDto> Guarantors,
    RhshfCommitteeReviewDto? CommitteeReview,
    RhshfOfferDto? Offer,
    IReadOnlyList<RhshfDisbursementDto> Disbursements,
    RhshfAdvisoryDto? Advisory,
    IReadOnlyList<RhshfStatusHistoryDto> StatusHistory,
    /// <summary>The FAC's audited accounts as the Financial Analysis tab shows them. Null leaves the
    /// section out.</summary>
    RhshfAccountsAnalysisDto? AuditedAccounts = null,
    /// <summary>The Loan Recommendation tab: this cycle's recommendation, if the Credit Officer saved one.
    /// Null prints that the case is assessed on the EOP as sent.</summary>
    RhshfLoanRecommendationDto? LoanRecommendation = null,
    /// <summary>The latest frozen credit paper, printed in full near the front of the pack. Null
    /// (no paper frozen yet) leaves it out.</summary>
    Services.RhshfCreditPaperPrint? CreditPaper = null);
