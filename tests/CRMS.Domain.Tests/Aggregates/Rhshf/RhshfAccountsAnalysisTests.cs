using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

/// <summary>
/// The bank's analysis of a FAC's audited accounts (December 2026): gearing is total debt ÷ net
/// worth, directors' loans are debt unless subordinated, net margin is profit after tax ÷ turnover,
/// and pro forma adds the requested loan to the latest year.
/// </summary>
public class RhshfAccountsAnalysisTests
{
    // A small FAC: ₦100m turnover, ₦60m of assets against ₦35m of liabilities, ₦20m of debt.
    private static RhshfAccountsYear Year(
        decimal? directorsLoans = 5_000_000m, bool subordinated = false, decimal? equityPerAccounts = 25_000_000m,
        decimal? currentLiabilities = 20_000_000m, decimal? financeCost = 2_000_000m) => new(
        2025, "31 Dec 2025",
        Turnover: 100_000_000m, ProfitBeforeTax: 10_000_000m, ProfitAfterTax: 7_000_000m,
        CurrentAssets: 30_000_000m, Inventory: 12_000_000m, NonCurrentAssets: 30_000_000m,
        CurrentLiabilities: currentLiabilities, NonCurrentLiabilities: 15_000_000m,
        BankBorrowings: 12_000_000m, LeaseLiabilities: 3_000_000m, DirectorsLoans: directorsLoans,
        DirectorsLoansSubordinated: subordinated,
        PaidUpCapital: 10_000_000m, EquityPerAccounts: equityPerAccounts, FinanceCost: financeCost);

    private static readonly RhshfAccountsPassMarks BankPassMarks = new(1.0m, 0.8m, 0m, 2.0m);

    [Fact]
    public void The_headline_figures_and_ratios_follow_the_banks_definitions()
    {
        var y = Year();

        Assert.Equal(60_000_000m, y.TotalAssets);
        Assert.Equal(35_000_000m, y.TotalLiabilities);
        Assert.Equal(25_000_000m, y.NetWorth);
        Assert.Equal(3_000_000m, y.Tax);
        Assert.Equal(20_000_000m, y.TotalDebt);           // bank 12m + leases 3m + directors 5m
        Assert.Equal(1.5m, y.CurrentRatio);               // 30m ÷ 20m
        Assert.Equal(0.9m, y.QuickRatio);                 // (30m − 12m) ÷ 20m
        Assert.Equal(7m, y.NetMarginPercent);             // 7m ÷ 100m
        Assert.Equal(0.8m, y.Gearing);                    // 20m ÷ 25m
        Assert.Equal(6m, y.InterestCover);                // (10m + 2m) ÷ 2m
        Assert.False(y.IsOutOfBalance);
    }

    [Fact]
    public void A_subordinated_directors_loan_counts_as_equity_not_debt()
    {
        var y = Year(subordinated: true);

        Assert.Equal(15_000_000m, y.TotalDebt);
        Assert.Equal(30_000_000m, y.NetWorth);
        Assert.Equal(30_000_000m, y.AdjustedLiabilities);
        Assert.Equal(0.5m, y.Gearing);
    }

    [Fact]
    public void Pro_forma_adds_the_requested_loan_to_liabilities_and_debt_but_not_to_net_worth()
    {
        var p = Year().ProForma(30_000_000m);

        Assert.Equal(65_000_000m, p.TotalLiabilities);
        Assert.Equal(25_000_000m, p.NetWorth);
        Assert.Equal(50_000_000m, p.TotalDebt);
        Assert.Equal(2.0m, p.Gearing);
        Assert.True(BankPassMarks.ProFormaGearingPasses(p));
        Assert.False(BankPassMarks.ProFormaGearingPasses(Year().ProForma(31_000_000m)));
    }

    [Fact]
    public void A_ratio_that_cannot_be_worked_out_is_left_blank_not_zero()
    {
        var y = Year(currentLiabilities: null, financeCost: null);

        Assert.Null(y.CurrentRatio);
        Assert.Null(y.QuickRatio);
        Assert.Null(y.TotalLiabilities);
        Assert.Null(y.InterestCover);
        Assert.Null(BankPassMarks.CurrentRatioPasses(y));
    }

    [Fact]
    public void Totals_that_do_not_agree_with_the_equity_the_accounts_state_are_flagged()
    {
        Assert.True(Year(equityPerAccounts: 24_000_000m).IsOutOfBalance);
        Assert.False(Year(equityPerAccounts: 25_000_500m).IsOutOfBalance);   // within ₦1,000
        Assert.False(Year(equityPerAccounts: null).IsOutOfBalance);
    }

    [Fact]
    public void A_FAC_with_no_net_worth_fails_gearing_whatever_its_debt()
    {
        var y = Year() with { NonCurrentLiabilities = 45_000_000m };   // liabilities exceed assets

        Assert.True(y.NetWorth < 0);
        Assert.Null(y.Gearing);
        Assert.False(BankPassMarks.GearingPasses(y));
    }

    [Fact]
    public void The_pass_marks_flag_each_ratio()
    {
        var y = Year();

        Assert.True(BankPassMarks.CurrentRatioPasses(y));
        Assert.True(BankPassMarks.QuickRatioPasses(y));
        Assert.True(BankPassMarks.NetMarginPasses(y));
        Assert.True(BankPassMarks.GearingPasses(y));
        Assert.False(BankPassMarks.NetMarginPasses(y with { ProfitAfterTax = -1m }));
        Assert.False(new RhshfAccountsPassMarks(1.0m, 1.0m, 0m, 2.0m).QuickRatioPasses(y));
    }

    [Theory]
    [InlineData("Qualified", true)]
    [InlineData("Adverse", true)]
    [InlineData("Disclaimer of opinion", true)]
    [InlineData("Unqualified, with an emphasis of matter", false)]
    [InlineData("Unqualified (clean)", false)]
    [InlineData(null, false)]
    public void Only_a_modified_opinion_is_flagged(string? opinion, bool modified)
        => Assert.Equal(modified, RhshfAccountsYear.IsModifiedOpinion(opinion));

    // ── The statement ────────────────────────────────────────────────────────────

    private static RhshfFinancialStatement Audited() =>
        RhshfFinancialStatement.Create(Guid.NewGuid(), 2025, null, RhshfFinancialYearType.Audited,
            RhshfFinancialInputMethod.AuditedAccounts, Guid.NewGuid()).Value;

    private static RhshfAuditedAccountsFigures Figures(bool signatureSeen = true, string? frc = "FRC/2019/ICAN/00000012345") => new(
        Guid.NewGuid(), 100_000_000m, 10_000_000m, 7_000_000m, 2_000_000m,
        30_000_000m, 12_000_000m, 30_000_000m, 20_000_000m, 15_000_000m,
        12_000_000m, 3_000_000m, 5_000_000m, false, 10_000_000m, 25_000_000m,
        "Okoro & Co Chartered Accountants", "A. Okoro", frc, "14 Mar 2026", "Unqualified (clean)", signatureSeen);

    [Fact]
    public void An_audited_year_reads_back_the_figures_keyed_in_and_feeds_turnover_to_the_appraisal()
    {
        var s = Audited();
        s.SetAuditedAccounts(Figures());

        Assert.Equal(100_000_000m, s.Revenue);                 // what peak turnover reads
        Assert.Equal(0.8m, s.AccountsYear().Gearing);
        Assert.Empty(s.AuditedAccountsGaps());
        Assert.True(s.Verify(Guid.NewGuid(), null).IsSuccess);
    }

    [Fact]
    public void An_audited_year_cannot_be_verified_without_evidence_of_a_licensed_auditor()
    {
        var s = Audited();
        s.SetAuditedAccounts(Figures(signatureSeen: false, frc: null));

        var verified = s.Verify(Guid.NewGuid(), null);

        Assert.True(verified.IsFailure);
        Assert.Contains("FRC number", verified.Error);
        Assert.Contains("signature and stamp", verified.Error);
        Assert.Equal(RhshfFinancialStatementStatus.Draft, s.Status);
    }

    [Fact]
    public void A_subordinated_directors_loan_needs_a_loan()
    {
        var result = Audited().SetAuditedAccounts(Figures() with { DirectorsLoans = null, DirectorsLoansSubordinated = true });

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void A_year_from_the_old_Excel_template_is_worked_out_from_its_line_items()
    {
        var s = RhshfFinancialStatement.Create(Guid.NewGuid(), 2024, null, RhshfFinancialYearType.Audited,
            RhshfFinancialInputMethod.ExcelUpload, Guid.NewGuid()).Value;
        s.SetFigures(new RhshfFinancialStatementFigures(
            Revenue: 50m, OtherOperatingIncome: null, CostOfSales: 30m, SellingExpenses: null, AdministrativeExpenses: 10m,
            DepreciationAmortization: null, OtherOperatingExpenses: null, InterestIncome: null, InterestExpense: 2m,
            OtherFinanceCosts: null, IncomeTaxExpense: 2m, DividendsDeclared: null,
            CashAndCashEquivalents: 10m, TradeReceivables: 10m, Inventory: 5m, PrepaidExpenses: null, OtherCurrentAssets: null,
            PropertyPlantEquipment: 40m, IntangibleAssets: null, LongTermInvestments: null, DeferredTaxAssets: null,
            OtherNonCurrentAssets: null,
            TradePayables: 10m, ShortTermBorrowings: 5m, CurrentPortionLongTermDebt: null, AccruedExpenses: null,
            TaxPayable: null, OtherCurrentLiabilities: null, LongTermDebt: 15m, DeferredTaxLiabilities: null,
            Provisions: null, OtherNonCurrentLiabilities: null,
            ShareCapital: 20m, SharePremium: null, RetainedEarnings: 15m, OtherReserves: null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null,
            AuditorName: null, AuditorFirm: null, AuditDate: null, AuditOpinion: null));

        var y = s.AccountsYear();

        Assert.Equal(8m, y.ProfitBeforeTax);    // 50 − 30 − 10 − 2
        Assert.Equal(6m, y.ProfitAfterTax);
        Assert.Equal(65m, y.TotalAssets);
        Assert.Equal(30m, y.TotalLiabilities);
        Assert.Equal(20m, y.TotalDebt);         // short-term 5 + long-term 15
        Assert.Equal(35m, y.NetWorth);
        Assert.False(y.IsOutOfBalance);         // equity 20 + 15 = 35
        Assert.Empty(s.AuditedAccountsGaps());  // the audited-accounts checks do not apply to it
    }
}
