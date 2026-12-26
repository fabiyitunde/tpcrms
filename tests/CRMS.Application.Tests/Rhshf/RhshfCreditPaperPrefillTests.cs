using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Queries;
using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using S = CRMS.Domain.Aggregates.Rhshf.RhshfCreditPaperSections;

namespace CRMS.Application.Tests.Rhshf;

/// <summary>
/// The credit paper as the CRMS prefills it, from a dry-season case: ₦500M loan, 1,000 ha of maize,
/// 6 months with 4 months' grace at 9% on the reducing balance.
/// </summary>
public class RhshfCreditPaperPrefillTests
{
    private const decimal Loan = 500_000_000m;
    private static readonly Guid DirectorId = Guid.NewGuid();
    private static readonly Guid MortgageId = Guid.NewGuid();
    private static readonly Guid PlanId = Guid.NewGuid();

    private static readonly RhshfProductTerms DryTerms = new(
        77, "RHSHF", 9m, new RhshfRepaymentPlan(RhshfSeason.Dry, 6, 4), "Declining Balance", "Equal installments", []);

    private static readonly RhshfBankModelLimits Limits = new(20m, 200m, 10_000_000_000m, 1m, 1m, 15m, 0.3m);

    private static RhshfCaseWorkspaceDto Workspace() => new(
        Reference: "RHSHF-2026-000200", SubmissionId: Guid.NewGuid(), Status: RhshfCaseStatus.UnderReview,
        InternalStage: RhshfInternalStage.Appraisal, CurrentProfilingStage: null, CurrentCycleNumber: 1,
        CompanyName: "Green Harvest Aggregators Ltd", RcNumber: "RC1234567", Tin: "12345678-0001",
        BoaAccountNumber: "0123456789", State: "Kano", Lga: "Nassarawa", TotalEopValue: Loan, Currency: "NGN",
        FarmerCount: 1_000, EopLines: [], BureauCheckOutcome: RhshfBureauOutcome.Cleared, BureauTotalLoans: 0,
        BureauActiveLoans: 0, BureauDelinquentFacilities: 0, BureauTotalOutstanding: 0, BureauTotalOverdue: 0,
        BureauRawJson: null, SupportingDocuments: [], Appraisals: [], RiskReviews: [], Ratifications: [],
        DecisionOutcome: null, ApprovedAmount: null, DecidedAt: null, DecidedBy: null, DecisionNotes: null,
        BranchResolutionNote: null, ReceivedAt: DateTime.UtcNow, UpdatedAt: DateTime.UtcNow,
        ProgrammeName: "Renewed Hope", SessionName: "Dry Season 2026", Season: RhshfSeason.Dry);

    private static RhshfBankModelInputs Inputs() => new(
        [new RhshfCropLine(1_000m, 3_000m, 500m)], Loan, 150_000m, 10_000_000m, 10m, 9m, 6, 1_000_000_000m, 0m,
        DryTerms.EstimatedInterest(Loan));

    private static RhshfCreditPaperSources Sources(RhshfProductTerms? terms = null, string? termsError = null) => new(
        Workspace: Workspace(),
        Directors: new RhshfDirectorsDto("ACTIVE", "Private Limited", "2019-05-15", "Agriculture", 10_000_000m, "23 Suez Crescent", null,
            [new RhshfDirectorDto(DirectorId, "Kote Ali", "Farmer", false, "DIRECTOR", 2_500_000, "Ordinary", 25m,
                true, true, false, null, null, BvnMasked: "225****9957", IsChiefPromoter: true)]),
        Bureau: [],
        Appraisal: new RhshfFinancialAppraisalDto(
            [new RhshfFarmPlanDto(PlanId, "Maize", 1_000m, 3_000m, 500m, 3_000_000m, 1_500_000_000m, Guid.NewGuid(), "Officer", DateTime.UtcNow)],
            null, new RhshfAppraisalThresholdsDto(1m, 15m, 15m, 10m, 10m), Loan, "NGN"),
        ModelInputs: Inputs(),
        ModelLimits: Limits,
        Accounts: null,
        Recommendation: null,
        Collateral:
        [
            new RhshfCollateralDto(MortgageId, RhshfCollateralType.LegalMortgage, null, null, null, Guid.NewGuid(), "FAC", DateTime.UtcNow, null,
                null, null, null, null, "Plot 6 Block A7, Ikoyi", 900_000_000m, "54/54/1999c", null, null, null, null, null, null, [],
                new RhshfCollateralValuationDto(900_000_000m, 750_000_000m, 80m, 600_000_000m, "Felix Alao", "Third party",
                    null, null, "Officer", DateTime.UtcNow)),
        ],
        Guarantors: [],
        Advisory: null,
        Terms: terms ?? (termsError is null ? DryTerms : null),
        TermsError: termsError);

    private static IEnumerable<RhshfPaperCell> Cells(RhshfPaperSection s) => s.Tables.SelectMany(t => t.Rows).SelectMany(r => r.Cells);

    private static string Fact(RhshfCreditPaperContent c, string section, string label) =>
        c.Section(section)!.Tables.SelectMany(t => t.Rows).First(r => r.Cells[0].Text == label).Cells[1].Text;

    [Fact]
    public void Every_standard_section_is_there_in_order_and_the_paper_can_be_started()
    {
        var content = RhshfCreditPaperPrefill.Build(Sources());

        Assert.Equal(S.All.Select(d => d.Key), content.Sections.Select(s => s.Key));
        Assert.True(RhshfCreditPaper.Start(Guid.NewGuid(), 1, 1, Guid.NewGuid(), content).IsSuccess);
    }

    [Fact]
    public void The_same_case_always_gives_the_same_paper()
    {
        var a = RhshfCreditPaperPrefill.Build(Sources());
        var b = RhshfCreditPaperPrefill.Build(Sources());

        Assert.Equal(a.ToJson(), b.ToJson());
        Assert.Empty(RhshfCreditPaperComparer.Compare(a, b));
    }

    [Fact]
    public void A_figure_shown_in_several_sections_reads_the_same_in_each()
    {
        var content = RhshfCreditPaperPrefill.Build(Sources());

        var clashes = content.Sections.SelectMany(Cells).Where(c => c.IsFromCrms)
            .GroupBy(c => c.SourceKey).Where(g => g.Select(c => c.Text).Distinct().Count() > 1).Select(g => g.Key);
        Assert.Empty(clashes);
    }

    [Fact]
    public void The_schedule_is_the_seasons_instalments_and_matches_the_appraisals_interest()
    {
        var content = RhshfCreditPaperPrefill.Build(Sources());
        var rows = content.Section(S.Schedule)!.Tables[0].Rows;

        Assert.Equal(["Month 5", "Month 6", "Total"], rows.Select(r => r.Cells[0].Text));
        var interest = DryTerms.EstimatedInterest(Loan);
        Assert.Equal(interest.ToString("N2", System.Globalization.CultureInfo.InvariantCulture), rows[^1].Cells[2].Text);
        Assert.Equal(interest.ToString("N2", System.Globalization.CultureInfo.InvariantCulture), Fact(content, S.ProfitAndLoss, "Interest on the loan"));
    }

    [Fact]
    public void Cash_flow_and_profit_come_from_the_saved_appraisal()
    {
        var content = RhshfCreditPaperPrefill.Build(Sources());
        var model = RhshfViabilityCalculator.ComputeBankModel(Inputs(), Limits);
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        Assert.Equal(model.NetProfit.ToString("N2", inv), Fact(content, S.ProfitAndLoss, "Net profit"));
        Assert.Equal(RhshfAppraisalProjections.CashFlow(model).NetCashBalance.ToString("N2", inv), Fact(content, S.CashFlow, "Net cash balance"));
        Assert.Equal(4, content.Section(S.Sensitivity)!.Tables[0].Rows.Count);
    }

    [Fact]
    public void Without_a_saved_appraisal_the_financial_sections_say_so()
    {
        var content = RhshfCreditPaperPrefill.Build(Sources() with { ModelInputs = null, ModelLimits = null });

        foreach (var key in new[] { S.CashFlow, S.ProfitAndLoss, S.Viability, S.Sensitivity })
        {
            Assert.Empty(content.Section(key)!.Tables);
            Assert.Contains("credit appraisal has not been saved", content.Section(key)!.StarterText);
        }
    }

    [Fact]
    public void When_core_banking_cannot_give_the_terms_the_paper_says_why()
    {
        var content = RhshfCreditPaperPrefill.Build(Sources(termsError: "Core banking did not answer."));

        Assert.Empty(content.Section(S.Schedule)!.Tables);
        Assert.Contains("Core banking did not answer.", content.Section(S.Schedule)!.StarterText);
    }

    [Fact]
    public void Directors_and_collateral_are_one_row_per_record_with_the_valuation()
    {
        var content = RhshfCreditPaperPrefill.Build(Sources());

        var holder = Assert.Single(content.Section(S.Shareholding)!.Tables[0].Rows);
        Assert.Equal($"director/{DirectorId}", holder.Key);
        Assert.Equal("25%", holder.Cells[4].Text);

        var mortgage = Assert.Single(content.Section(S.Collateral)!.Tables[0].Rows);
        Assert.Equal("600,000,000.00 (80% of FSV)", mortgage.Cells[6].Text);
        Assert.Contains("cover of 120%", content.Section(S.Collateral)!.StarterText);
        Assert.Equal("Kote Ali", Fact(content, S.Promoter, "Name"));
    }

    private static RhshfBureauReportDto Report(string name, string type, string status, int delinquent = 0) => new(
        Guid.NewGuid(), name, type, null, status, null, null, delinquent, 0, 0, 0m, 0m, 0, false, null, null, null, null, DateTime.UtcNow);

    [Fact]
    public void The_bureau_summary_says_what_each_search_actually_found()
    {
        // As on TEST case Iveren Agro: the company and a guarantor not on the bureau, two directors' searches failed.
        var content = RhshfCreditPaperPrefill.Build(Sources() with
        {
            Bureau =
            [
                Report("Iveren Agro LTD", "RhshfCompany", "NotFound"),
                Report("ABDUL & Co", "RhshfGuarantor", "NotFound"),
                Report("Abubakar Nuru", "RhshfDirector", "Failed"),
                Report("Musa Dikko", "RhshfDirector", "Failed"),
            ],
        });

        var text = content.Section(S.Bureau)!.StarterText!;
        Assert.DoesNotContain("None of the", text);
        Assert.Contains("no credit record for Iveren Agro LTD and ABDUL & Co", text);
        Assert.Contains("Abubakar Nuru and Musa Dikko did not complete", text);
        Assert.Equal(["Company", "Guarantor", "Director", "Director"],
            content.Section(S.Bureau)!.Tables[0].Rows.Select(r => r.Cells[1].Text));
    }

    [Fact]
    public void A_clean_completed_search_is_reported_as_clean_and_a_delinquent_one_is_named()
    {
        var clean = RhshfCreditPaperPrefill.Build(Sources() with { Bureau = [Report("Kote Ali", "RhshfDirector", "Completed")] });
        var flagged = RhshfCreditPaperPrefill.Build(Sources() with
        {
            Bureau = [Report("Kote Ali", "RhshfDirector", "Completed"), Report("Ade Musa", "RhshfDirector", "Completed", delinquent: 2)],
        });

        Assert.Equal("Kote Ali has no delinquent or overdue facility.", clean.Section(S.Bureau)!.StarterText);
        Assert.StartsWith("Ade Musa has delinquent or overdue facilities", flagged.Section(S.Bureau)!.StarterText);
    }

    [Fact]
    public void A_unit_that_already_says_per_farmer_is_not_repeated()
    {
        var line = (string unit) => new RhshfRecommendedLine(Guid.NewGuid(), "Item", "Supplier", PerFarmer: true, unit,
            10m, 10m, false, null, 1_000m, 1_000m, true);
        var breakdown = new RhshfRecommendationBreakdown(
            [new RhshfRecommendedEop(Guid.NewGuid(), "Maize", 10, 10, false, null, [line("Per Farmer"), line("Kg")], [], Loan, Loan)],
            0m, Loan, Loan);
        var content = RhshfCreditPaperPrefill.Build(Sources() with
        {
            Recommendation = new RhshfLoanRecommendationViewDto("NGN", 1, true,
                new RhshfRecommendationBasis(Loan, [], true), breakdown, null, []),
        });

        var quantities = content.Section(S.Eop)!.Tables[0].Rows.Take(2).Select(r => r.Cells[2].Text);
        Assert.Equal(["10 Per Farmer", "10 Kg per farmer"], quantities);
    }

    [Fact]
    public void Without_the_officers_pass_the_facility_is_presented_not_recommended()
    {
        var text = RhshfCreditPaperPrefill.Build(Sources()).Section(S.Recommendation)!.StarterText!;

        Assert.StartsWith("A facility of NGN 500,000,000.00", text);
        Assert.DoesNotContain("is recommended", text);
    }

    [Fact]
    public void An_out_of_date_appraisal_is_said_so_beside_its_figures()
    {
        var content = RhshfCreditPaperPrefill.Build(Sources() with { AppraisalProblem = "Re-save the credit appraisal." });

        foreach (var key in new[] { S.CashFlow, S.ProfitAndLoss, S.Viability, S.Sensitivity })
            Assert.StartsWith("These figures come from a credit appraisal that is out of date. Re-save the credit appraisal.",
                content.Section(key)!.StarterText);
        Assert.Null(RhshfCreditPaperPrefill.Build(Sources()).Section(S.CashFlow)!.StarterText);
    }

    [Fact]
    public void A_change_in_the_case_is_flagged_against_a_saved_paper()
    {
        var saved = RhshfCreditPaperPrefill.Build(Sources());
        var after = RhshfCreditPaperPrefill.Build(Sources() with { Workspace = Workspace() with { RecommendedLoanAmount = 400_000_000m } });

        var flags = RhshfCreditPaperComparer.Compare(saved, after);

        Assert.Contains(flags, f => f.SourceKey == "loan/amount" && f.CrmsValue == "NGN 400,000,000.00");
        Assert.Contains(flags, f => f.Kind == RhshfPaperStaleKind.StarterText && f.SectionKey == S.Summary);
    }
}
