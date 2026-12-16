using CRMS.Application.Rhshf.Queries;

namespace CRMS.Application.Rhshf.Interfaces;

/// <summary>The Financial Analysis tab as a PDF the officer can download and file: the FAC's audited
/// accounts year by year, the pro forma with the requested loan, the ratios against the bank's pass
/// marks, and who audited, entered and verified each year.</summary>
public interface IRhshfFinancialAnalysisPdfGenerator
{
    Task<byte[]> GenerateAsync(RhshfFinancialAnalysisReportData data, CancellationToken ct = default);
}

public record RhshfFinancialAnalysisReportData(
    string BankName,
    string Reference,
    string CompanyName,
    string RcNumber,
    string? ProgrammeName,
    string? SessionName,
    string Currency,
    string GeneratedBy,
    DateTime GeneratedAt,
    RhshfAccountsAnalysisDto Accounts);
