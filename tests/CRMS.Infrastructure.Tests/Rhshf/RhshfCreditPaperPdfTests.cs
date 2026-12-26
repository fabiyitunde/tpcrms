using System.Text;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Application.Rhshf.Queries;
using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Infrastructure.Documents;
using QuestPDF.Fluent;
using Xunit;
using S = CRMS.Domain.Aggregates.Rhshf.RhshfCreditPaperSections;

namespace CRMS.Infrastructure.Tests.Rhshf;

/// <summary>
/// The credit paper's sign-off block and its PDF. The sign-off tests live here, beside the PDF, to share
/// the Loan Pack tests' case builder. Set CREDITPAPER_DUMP to a file path to keep the rendered paper.
/// </summary>
public class RhshfCreditPaperPdfTests
{
    private static bool IsPdf(byte[] bytes) =>
        bytes.Length > 1000 && Encoding.ASCII.GetString(bytes, 0, 5) == "%PDF-";

    private static RhshfPaperSection Section(string key, string? text, params RhshfPaperTable[] tables) =>
        new(key, S.TitleOf(key), false, false, RhshfDelta.FromPlainText(text), text, tables);

    private static RhshfCreditPaperContent Content(string? supervisor = "Ada Supervisor")
    {
        var cover = Section(S.Cover, null, new RhshfPaperTable("details", null, ["Item", "Details"],
        [
            new RhshfPaperRow("c1", [RhshfPaperCell.Label("Customer"), RhshfPaperCell.Crms("cover/customer", "Green Harvest Aggregators Ltd")]),
            new RhshfPaperRow("c2", [RhshfPaperCell.Label("Supervised by"), new RhshfPaperCell(supervisor ?? "")]),
        ]));
        const string formatted = """
            {"ops":[{"insert":"Background"},{"insert":"\n","attributes":{"header":3}},
            {"insert":"The FAC has "},{"insert":"three seasons","attributes":{"bold":true}},{"insert":" of records.\n"},
            {"insert":"Off-taker agreement in place"},{"insert":"\n","attributes":{"list":"bullet"}},
            {"insert":"Inputs from approved suppliers"},{"insert":"\n","attributes":{"list":"ordered"}}]}
            """;
        var summary = Section(S.Summary, null) with { Narrative = formatted };
        var bureau = Section(S.Bureau, "No subject has an overdue facility.", new RhshfPaperTable("bureau", null,
            ["Subject", "Type", "Result", "Score", "Active loans", "Outstanding (NGN)", "Overdue (NGN)", "Delinquent", "Legal action", "Searched"],
            [new RhshfPaperRow("b1", new[] { "Green Harvest", "Company", "Completed", "712", "1", "500,000.00", "0.00", "0", "No", "24 Nov 2026" }
                .Select(RhshfPaperCell.Label).ToList())]));
        var environment = Section(S.Environment, null) with { Hidden = true };

        return new RhshfCreditPaperContent(RhshfCreditPaperContent.CurrentSchema,
            S.All.Select(d => d.Key switch
            {
                S.Cover => cover,
                S.Summary => summary,
                S.Bureau => bureau,
                S.Environment => environment,
                S.SignOff => Section(S.SignOff, "Filled in when the paper is printed."),
                _ => Section(d.Key, null),
            }).ToList());
    }

    private static RhshfCommitteeReviewDto Committee(int cycle, RhshfCommitteeDecision? decision) => new(
        cycle, 3, 2, CommitteeType.RegionalCredit, null, decision, null,
        [
            new(Guid.NewGuid(), "Member One", RhshfCommitteeVoteChoice.Approve, DateTime.UtcNow.AddDays(-2), "Sound economics."),
            new(Guid.NewGuid(), "Member Two", RhshfCommitteeVoteChoice.Approve, DateTime.UtcNow.AddDays(-1), null),
        ]);

    private static RhshfCaseWorkspaceDto DecidedCase() => RhshfLoanPackPdfTests.Workspace(withLines: false) with
    {
        Appraisals = [new(1, Guid.NewGuid(), "Chika Officer", DateTime.UtcNow.AddDays(-9), RhshfAppraisalOutcome.Proceed, null)],
        RiskReviews = [new(1, Guid.NewGuid(), "Rita Risk", DateTime.UtcNow.AddDays(-5), RhshfRiskReviewOutcome.Cleared, null)],
    };

    private static IReadOnlyList<RhshfLegalClearanceDto> Legal(int cycle) =>
        [new(cycle, Guid.NewGuid(), "Lola Legal", DateTime.UtcNow.AddDays(-7), RhshfLegalClearanceOutcome.Granted, null)];

    [Fact]
    public void SignOff_names_each_person_recorded_on_the_papers_review()
    {
        var signOff = RhshfCreditPaperSignOffBuilder.Build(
            1, "Someone Else", Content(), DecidedCase(), Legal(1), Committee(1, RhshfCommitteeDecision.Approved), 0m);

        string? NameOf(string rolePrefix) => signOff.Lines.Single(l => l.Role.StartsWith(rolePrefix)).Name;
        Assert.Equal("Chika Officer", NameOf("Prepared by"));
        Assert.Equal("Ada Supervisor", NameOf("Supervised by"));
        Assert.Equal("Lola Legal", NameOf("Legal clearance"));
        Assert.Equal("Rita Risk", NameOf("Reviewed by"));
        Assert.Equal("Approved", NameOf("Committee decision"));
        Assert.Equal("Grace Approver", NameOf("Ratified by"));
        Assert.Equal(2, signOff.Votes.Count);
        Assert.True(signOff.ShowMinister);
    }

    [Fact]
    public void SignOff_leaves_stages_not_reached_blank_and_ignores_another_reviews_actors()
    {
        var early = RhshfLoanPackPdfTests.Workspace(withLines: false) with { Ratifications = [], ApprovedAmount = null };

        var signOff = RhshfCreditPaperSignOffBuilder.Build(
            2, "Chika Officer", Content(supervisor: null), early, Legal(1), Committee(1, RhshfCommitteeDecision.Approved), 0m);

        Assert.Equal("Chika Officer", signOff.Lines[0].Name);
        Assert.All(signOff.Lines.Skip(1), l => Assert.Null(l.Name));
        Assert.Empty(signOff.Votes);
    }

    [Fact]
    public void The_Minister_line_shows_from_the_threshold_up()
    {
        var workspace = DecidedCase(); // ratified at NGN 15,000,000

        Assert.True(RhshfCreditPaperSignOffBuilder.Build(1, "x", Content(), workspace, [], null, 15_000_000m).ShowMinister);
        Assert.False(RhshfCreditPaperSignOffBuilder.Build(1, "x", Content(), workspace, [], null, 15_000_000.01m).ShowMinister);
    }

    private static RhshfCreditPaperPrint Print(RhshfCreditPaperStatus status) => new(
        "Bank of Agriculture", "RHSHF-2026-000777", "Green Harvest Aggregators Ltd", 2, 2, status,
        status == RhshfCreditPaperStatus.Frozen ? DateTime.UtcNow : null,
        Content(),
        RhshfCreditPaperSignOffBuilder.Build(1, "Chika Officer", Content(), DecidedCase(), Legal(1), Committee(1, RhshfCommitteeDecision.Approved), 0m),
        "Credit Officer", DateTime.UtcNow);

    [Fact]
    public async Task The_paper_renders_frozen_and_as_a_draft()
    {
        var generator = new RhshfCreditPaperPdfGenerator();

        var frozen = generator.Generate(Print(RhshfCreditPaperStatus.Frozen));

        Assert.True(IsPdf(frozen));
        Assert.True(IsPdf(generator.Generate(Print(RhshfCreditPaperStatus.Draft))));
        if (Environment.GetEnvironmentVariable("CREDITPAPER_DUMP") is { Length: > 0 } dump)
        {
            await File.WriteAllBytesAsync(dump, frozen);
            // Page images beside it, for looking at the layout where no PDF viewer is to hand.
            var page = 0;
            foreach (var image in RhshfCreditPaperPdfGenerator.Build(Print(RhshfCreditPaperStatus.Frozen))
                         .GenerateImages(new QuestPDF.Infrastructure.ImageGenerationSettings { RasterDpi = 70 }))
                await File.WriteAllBytesAsync(Path.ChangeExtension(dump, $".page{++page}.png"), image);
        }
    }

    [Fact]
    public async Task The_Loan_Pack_carries_the_frozen_paper()
    {
        var data = new RhshfLoanPackData(
            BankName: "Bank of Agriculture", GeneratedBy: "Credit Officer", GeneratedAt: DateTime.UtcNow,
            Workspace: DecidedCase(), Directors: null, BureauReports: [], FinancialAppraisal: null,
            Collaterals: [], Guarantors: [], CommitteeReview: null, Offer: null, Disbursements: [],
            Advisory: null, StatusHistory: [], CreditPaper: Print(RhshfCreditPaperStatus.Frozen));

        var withPaper = await new RhshfLoanPackPdfGenerator().GenerateAsync(data);
        var without = await new RhshfLoanPackPdfGenerator().GenerateAsync(data with { CreditPaper = null });

        Assert.True(IsPdf(withPaper));
        Assert.True(withPaper.Length > without.Length);
    }
}
