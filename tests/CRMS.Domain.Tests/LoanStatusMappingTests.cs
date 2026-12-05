using CRMS.Domain.Interfaces;
using Xunit;

namespace CRMS.Domain.Tests;

/// <summary>Core banking's loan statuses in the CRMS's terms, OVERPAID included (CRMSQA#15).</summary>
public class LoanStatusMappingTests
{
    [Theory]
    [InlineData(100, LoanStatus.PendingApproval)]
    [InlineData(200, LoanStatus.Approved)]
    [InlineData(300, LoanStatus.Active)]
    [InlineData(303, LoanStatus.Active)]
    [InlineData(304, LoanStatus.Active)]
    [InlineData(500, LoanStatus.Rejected)]
    [InlineData(600, LoanStatus.Closed)]
    [InlineData(601, LoanStatus.WrittenOff)]
    [InlineData(602, LoanStatus.Closed)]
    [InlineData(700, LoanStatus.Overpaid)]
    public void Each_core_banking_code_maps_to_its_status(int code, LoanStatus expected)
        => Assert.Equal(expected, LoanStatusMapping.FromCoreBankingCode(code));

    [Theory]
    [InlineData(0)]
    [InlineData(400)]
    [InlineData(999)]
    public void A_code_with_no_crms_status_maps_to_nothing(int code)
        => Assert.Null(LoanStatusMapping.FromCoreBankingCode(code));

    [Theory]
    [InlineData("loanStatusType.overpaid", LoanStatus.Overpaid)]
    [InlineData("OVERPAID", LoanStatus.Overpaid)]
    [InlineData("Overpaid", LoanStatus.Overpaid)]
    [InlineData("loanStatusType.closed.obligations.met", LoanStatus.Closed)]
    [InlineData("CLOSED_WRITTEN_OFF", LoanStatus.WrittenOff)]
    [InlineData("loanStatusType.active", LoanStatus.Active)]
    [InlineData("loanStatusType.submitted.and.pending.approval", LoanStatus.PendingApproval)]
    public void Each_core_banking_name_maps_to_its_status(string name, LoanStatus expected)
        => Assert.Equal(expected, LoanStatusMapping.FromCoreBankingName(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("loanStatusType.withdrawn.by.client")]
    public void A_name_with_no_crms_status_maps_to_nothing(string? name)
        => Assert.Null(LoanStatusMapping.FromCoreBankingName(name));

    [Fact]
    public void Every_status_core_banking_can_report_has_a_mapping_and_overpaid_is_one()
    {
        var mapped = new[] { 100, 200, 300, 303, 304, 500, 600, 601, 602, 700 }
            .Select(LoanStatusMapping.FromCoreBankingCode)
            .ToHashSet();

        // Every CRMS status is reachable from some core banking code, so nothing that switches over
        // LoanStatus can be handed a value core banking never produces, or miss one it does.
        foreach (var status in Enum.GetValues<LoanStatus>())
            Assert.Contains(status, mapped);
    }

    [Fact]
    public void Loan_detail_reports_its_status_in_crms_terms()
    {
        var loan = new FineractLoanDetail(1, "LN-1", "NAMP", "Overpaid", 700, 100m, 100m, 15m, 6, null, null,
            new FineractLoanSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), []);

        Assert.Equal(LoanStatus.Overpaid, loan.CrmsStatus);
    }
}
