using CRMS.Domain.Aggregates.Rhshf;
using S = CRMS.Domain.Aggregates.Rhshf.RhshfCreditPaperSections;

namespace CRMS.Domain.Tests.Aggregates.Rhshf;

public class RhshfCreditPaperTests
{
    private static readonly Guid Officer = Guid.NewGuid();

    /// <summary>Every standard section, empty, with the given ones replaced.</summary>
    internal static RhshfCreditPaperContent Paper(params RhshfPaperSection[] sections) => new(
        RhshfCreditPaperContent.CurrentSchema,
        S.All.Select(d => sections.FirstOrDefault(s => s.Key == d.Key)
            ?? new RhshfPaperSection(d.Key, d.Title, false, false, RhshfDelta.Empty, null, [])).ToList());

    internal static RhshfPaperSection Section(string key, string? starter, params RhshfPaperTable[] tables) =>
        new(key, S.TitleOf(key), false, false, RhshfDelta.FromPlainText(starter), starter, tables);

    private static RhshfCreditPaper Started() => RhshfCreditPaper.Start(Guid.NewGuid(), 1, 1, Officer, Paper()).Value;

    [Fact]
    public void A_new_paper_is_a_draft_at_revision_one()
    {
        var paper = Started();

        Assert.Equal(RhshfCreditPaperStatus.Draft, paper.Status);
        Assert.Equal(1, paper.Revision);
        Assert.Equal(S.All.Count, paper.Content().Sections.Count);
    }

    [Fact]
    public void Saving_moves_the_revision_on_and_keeps_the_content()
    {
        var paper = Started();
        var edited = Paper(Section(S.Summary, null) with { Narrative = RhshfDelta.FromPlainText("Officer's summary") });

        var result = paper.Save(Officer, edited, expectedRevision: 1);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : null);
        Assert.Equal(2, paper.Revision);
        Assert.Equal("Officer's summary", RhshfDelta.ToPlainText(paper.Content().Section(S.Summary)!.Narrative));
    }

    [Fact]
    public void A_save_from_an_older_revision_is_refused()
    {
        var paper = Started();
        paper.Save(Officer, Paper(), 1);

        var result = paper.Save(Officer, Paper(), expectedRevision: 1);

        Assert.True(result.IsFailure);
        Assert.Equal(2, paper.Revision);
    }

    [Fact]
    public void The_standard_sections_cannot_be_dropped_or_reordered()
    {
        var paper = Started();
        var content = Paper();

        var dropped = content with { Sections = content.Sections.Where(s => s.Key != S.Risks).ToList() };
        var reordered = content with { Sections = content.Sections.Reverse().ToList() };

        Assert.True(paper.Save(Officer, dropped, 1).IsFailure);
        Assert.True(paper.Save(Officer, reordered, 1).IsFailure);
    }

    [Fact]
    public void The_officer_can_add_a_section_and_hide_one()
    {
        var paper = Started();
        var content = Paper();
        var sections = content.Sections.Select(s => s.Key == S.Environment ? s with { Hidden = true } : s).ToList();
        sections.Insert(5, new RhshfPaperSection("custom-1", "Site visit", true, false, RhshfDelta.FromPlainText("Visited."), null, []));

        var result = paper.Save(Officer, content with { Sections = sections }, 1);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error : null);
    }

    [Fact]
    public void Content_round_trips_through_json()
    {
        var content = Paper(Section(S.Terms, "Starter",
            new RhshfPaperTable("t", "Title", ["A", "B"],
                [new RhshfPaperRow("r1", [RhshfPaperCell.Label("Amount"), RhshfPaperCell.Crms("loan/amount", "NGN 10.00")])],
                RowsFromCrms: true, ExcludedRowKeys: ["gone"])));

        var back = RhshfCreditPaperContent.FromJson(content.ToJson());

        var cell = back.Section(S.Terms)!.Tables[0].Rows[0].Cells[1];
        Assert.Equal("loan/amount", cell.SourceKey);
        Assert.Equal("NGN 10.00", cell.Prefilled);
        Assert.Equal(["gone"], back.Section(S.Terms)!.Tables[0].ExcludedRowKeys!);
        Assert.Equal("Starter", RhshfDelta.ToPlainText(back.Section(S.Terms)!.Narrative));
    }

    [Fact]
    public void A_frozen_paper_cannot_be_edited_or_frozen_again()
    {
        var paper = Started();

        Assert.True(paper.Freeze(Officer).IsSuccess);

        Assert.Equal(RhshfCreditPaperStatus.Frozen, paper.Status);
        Assert.Equal(Officer, paper.FrozenByUserId);
        Assert.NotNull(paper.FrozenAt);
        Assert.True(paper.Save(Officer, Paper(), paper.Revision).IsFailure);
        Assert.True(paper.Freeze(Officer).IsFailure);
    }

    private static RhshfPaperTable AmountTable(string text) => new("terms", null, ["Item", "Details"],
        [new RhshfPaperRow("terms/0", [RhshfPaperCell.Label("Amount"), RhshfPaperCell.Crms("loan/amount", text)])]);

    private static RhshfCreditPaper StartedWith(string amount) =>
        RhshfCreditPaper.Start(Guid.NewGuid(), 1, 1, Officer, Paper(Section(S.Terms, null, AmountTable(amount)))).Value;

    [Fact]
    public void Proceeding_needs_a_paper()
    {
        Assert.Contains("Prepare the credit paper", RhshfCreditPaper.ProceedProblem(null, Paper(), null));
    }

    [Fact]
    public void Proceeding_needs_a_paper_that_agrees_with_the_case()
    {
        var problem = RhshfCreditPaper.ProceedProblem(
            StartedWith("NGN 10.00"), Paper(Section(S.Terms, null, AmountTable("NGN 8.00"))), null);

        Assert.NotNull(problem);
        Assert.Contains("1 item in Facility Terms and Conditions", problem);
    }

    [Fact]
    public void A_paper_that_agrees_with_the_case_lets_it_proceed()
    {
        var fresh = Paper(Section(S.Terms, null, AmountTable("NGN 10.00")));

        Assert.Null(RhshfCreditPaper.ProceedProblem(StartedWith("NGN 10.00"), fresh, null));
    }

    [Fact]
    public void A_paper_cannot_be_checked_when_the_case_is_unread()
    {
        Assert.Contains("could not be read", RhshfCreditPaper.ProceedProblem(StartedWith("NGN 10.00"), null, null));
    }

    private static RhshfPaperTable TermsTable(string amount, string rate) => new("terms", null, ["Item", "Details"],
    [
        new RhshfPaperRow("terms/0", [RhshfPaperCell.Label("Amount"), RhshfPaperCell.Crms("loan/amount", amount)]),
        new RhshfPaperRow("terms/1", [RhshfPaperCell.Label("Interest rate"), RhshfPaperCell.Crms("terms/rate", rate)]),
    ]);

    private static RhshfCreditPaper StartedWithTerms(string amount, string rate) =>
        RhshfCreditPaper.Start(Guid.NewGuid(), 1, 1, Officer, Paper(Section(S.Terms, null, TermsTable(amount, rate)))).Value;

    // What the prefill gives while core banking is down: no rate, a note in its place, no schedule.
    private static RhshfCreditPaperContent FreshWithoutTerms(string amount) => Paper(
        Section(S.Terms, "The loan's terms could not be read from core banking: timed out", TermsTable(amount, "")),
        Section(S.Schedule, "The repayment schedule could not be worked out: timed out."));

    [Fact]
    public void A_core_banking_outage_lets_a_paper_with_terms_proceed()
    {
        var paper = StartedWithTerms("NGN 10.00", "9% per annum");

        Assert.Null(RhshfCreditPaper.ProceedProblem(paper, FreshWithoutTerms("NGN 10.00"), "timed out"));
    }

    [Fact]
    public void A_core_banking_outage_still_checks_everything_but_the_terms()
    {
        var paper = StartedWithTerms("NGN 10.00", "9% per annum");

        var problem = RhshfCreditPaper.ProceedProblem(paper, FreshWithoutTerms("NGN 8.00"), "timed out");

        Assert.NotNull(problem);
        Assert.Contains("1 item in Facility Terms and Conditions", problem);
    }

    [Fact]
    public void A_paper_filled_during_an_outage_waits_for_core_banking()
    {
        var paper = StartedWithTerms("NGN 10.00", "");

        Assert.Contains("no loan terms from core banking", RhshfCreditPaper.ProceedProblem(paper, FreshWithoutTerms("NGN 10.00"), "timed out"));
    }

    [Fact]
    public void Plain_text_paragraphs_survive_the_delta_round_trip()
    {
        const string text = "First paragraph.\n\nSecond, with \"quotes\" and ₦.";

        Assert.Equal(text, RhshfDelta.ToPlainText(RhshfDelta.FromPlainText(text)));
        Assert.Equal("", RhshfDelta.ToPlainText(RhshfDelta.Empty));
    }
}

public class RhshfDeltaBlockTests
{
    [Fact]
    public void Headings_paragraphs_lists_and_inline_formats_come_through_and_blank_lines_drop()
    {
        const string delta = """
            {"ops":[
              {"insert":"Background"},{"insert":"\n","attributes":{"header":3}},
              {"insert":"Plain and "},{"insert":"bold","attributes":{"bold":true}},{"insert":" text.\n\nFirst point"},
              {"insert":"\n","attributes":{"list":"bullet"}},
              {"insert":"Step one","attributes":{"italic":true,"underline":true}},{"insert":"\n","attributes":{"list":"ordered"}}
            ]}
            """;

        var blocks = RhshfDelta.ToBlocks(delta);

        Assert.Equal(
            [RhshfDeltaBlockKind.Heading, RhshfDeltaBlockKind.Paragraph, RhshfDeltaBlockKind.Bullet, RhshfDeltaBlockKind.Numbered],
            blocks.Select(b => b.Kind));
        Assert.Equal("Plain and bold text.", string.Concat(blocks[1].Runs.Select(r => r.Text)));
        Assert.True(blocks[1].Runs.Single(r => r.Text == "bold").Bold);
        Assert.False(blocks[1].Runs[0].Bold);
        Assert.True(blocks[3].Runs[0].Italic && blocks[3].Runs[0].Underline);
    }

    [Fact]
    public void Plain_text_prefill_reads_as_paragraphs()
    {
        var blocks = RhshfDelta.ToBlocks(RhshfDelta.FromPlainText("One.\n\nTwo."));

        Assert.Equal(["One.", "Two."], blocks.Select(b => b.Runs.Single().Text));
        Assert.Empty(RhshfDelta.ToBlocks(RhshfDelta.Empty));
    }
}

public class RhshfMinisterThresholdTests
{
    [Fact]
    public void The_threshold_defaults_to_zero_and_refuses_a_negative_amount()
    {
        var t = RhshfAppraisalThresholds.Create(1.0m, 0m, 10m, 0m, 0m).Value;

        Assert.Equal(0m, t.MinisterApprovalThresholdOrDefault);
        Assert.True(t.SetMinisterApprovalThreshold(-1m).IsFailure);
        Assert.True(t.SetMinisterApprovalThreshold(500_000_000m).IsSuccess);
        Assert.Equal(500_000_000m, t.MinisterApprovalThresholdOrDefault);
        t.SetMinisterApprovalThreshold(0m);
        Assert.Null(t.MinisterApprovalThreshold);
    }
}

public class RhshfCreditPaperComparerTests
{
    private static RhshfPaperTable Directors(params (string Id, string Name)[] rows) => new("holders", null, ["Name"],
        rows.Select(r => new RhshfPaperRow($"director/{r.Id}", [RhshfPaperCell.Crms($"director/{r.Id}/name", r.Name)])).ToList(),
        RowsFromCrms: true);

    private static RhshfPaperTable Amount(string text) => new("terms", null, ["Item", "Details"],
        [new RhshfPaperRow("terms/0", [RhshfPaperCell.Label("Amount"), RhshfPaperCell.Crms("loan/amount", text)])]);

    private static RhshfCreditPaperContent With(params RhshfPaperSection[] s) => RhshfCreditPaperTests.Paper(s);
    private static RhshfPaperSection Sec(string key, string? starter, params RhshfPaperTable[] t) => RhshfCreditPaperTests.Section(key, starter, t);

    [Fact]
    public void Nothing_is_flagged_when_the_crms_has_not_moved()
    {
        var paper = With(Sec(S.Terms, "Loan of NGN 10", Amount("NGN 10.00")));

        Assert.Empty(RhshfCreditPaperComparer.Compare(paper, paper));
    }

    [Fact]
    public void An_officer_edit_is_not_a_change_in_the_crms()
    {
        var fresh = With(Sec(S.Terms, null, Amount("NGN 10.00")));
        var paper = With(Sec(S.Terms, null, Amount("NGN 10.00") with
        {
            Rows = [new RhshfPaperRow("terms/0", [RhshfPaperCell.Label("Amount"), RhshfPaperCell.Crms("loan/amount", "NGN 10.00") with { Text = "Ten naira" }])],
        }));

        Assert.Empty(RhshfCreditPaperComparer.Compare(paper, fresh));
    }

    [Fact]
    public void A_changed_crms_figure_is_flagged_with_both_values()
    {
        var paper = With(Sec(S.Terms, null, Amount("NGN 10.00")));
        var fresh = With(Sec(S.Terms, null, Amount("NGN 8.00")));

        var flag = Assert.Single(RhshfCreditPaperComparer.Compare(paper, fresh));

        Assert.Equal(RhshfPaperStaleKind.Changed, flag.Kind);
        Assert.Equal("loan/amount", flag.SourceKey);
        Assert.Equal("NGN 10.00", flag.PaperValue);
        Assert.Equal("NGN 8.00", flag.CrmsValue);
    }

    [Fact]
    public void Removed_and_added_records_are_flagged()
    {
        var paper = With(Sec(S.Shareholding, null, Directors(("a", "Ade"), ("b", "Bola"))));
        var fresh = With(Sec(S.Shareholding, null, Directors(("a", "Ade"), ("c", "Chidi"))));

        var flags = RhshfCreditPaperComparer.Compare(paper, fresh);

        Assert.Contains(flags, f => f.Kind == RhshfPaperStaleKind.Removed && f.SourceKey == "director/b/name");
        Assert.Contains(flags, f => f.Kind == RhshfPaperStaleKind.RowAdded && f.SourceKey == "director/c");
    }

    [Fact]
    public void A_changed_starter_text_is_flagged()
    {
        var flag = Assert.Single(RhshfCreditPaperComparer.Compare(
            With(Sec(S.Summary, "Loan of NGN 10")), With(Sec(S.Summary, "Loan of NGN 8"))));

        Assert.Equal(RhshfPaperStaleKind.StarterText, flag.Kind);
    }

    [Theory]
    [InlineData(null, "These figures come from a credit appraisal that is out of date.")]
    [InlineData("These figures come from a credit appraisal that is out of date.", null)]
    public void A_starter_text_added_or_dropped_is_flagged(string? filledWith, string? now)
    {
        var flag = Assert.Single(RhshfCreditPaperComparer.Compare(
            With(Sec(S.CashFlow, filledWith)), With(Sec(S.CashFlow, now))));

        Assert.Equal(RhshfPaperStaleKind.StarterText, flag.Kind);
        Assert.Equal(now, flag.CrmsValue);
    }

    [Fact]
    public void Keeping_the_papers_values_settles_a_dropped_starter_text()
    {
        var paper = With(Sec(S.CashFlow, "Out of date."));
        var fresh = With(Sec(S.CashFlow, null));

        var kept = RhshfCreditPaperComparer.KeepPaperValues(paper, fresh, S.CashFlow);

        Assert.Empty(RhshfCreditPaperComparer.Compare(kept, fresh));
    }

    [Fact]
    public void A_hidden_section_is_not_compared()
    {
        var paper = With(Sec(S.Terms, null, Amount("NGN 10.00")) with { Hidden = true });

        Assert.Empty(RhshfCreditPaperComparer.Compare(paper, With(Sec(S.Terms, null, Amount("NGN 8.00")))));
    }

    [Fact]
    public void Refreshing_a_section_takes_the_crms_values_and_keeps_the_officers_own_rows()
    {
        var mine = new RhshfPaperRow("mine", [RhshfPaperCell.Label("Added by me")], IsCustom: true);
        var paper = With(Sec(S.Shareholding, "Old", Directors(("a", "Ade")) with
        {
            Rows = [.. Directors(("a", "Ade")).Rows, mine],
        }));
        var fresh = With(Sec(S.Shareholding, "New", Directors(("a", "Adeola"), ("c", "Chidi"))));

        var refreshed = RhshfCreditPaperComparer.RefreshSection(paper, fresh, S.Shareholding);

        var section = refreshed.Section(S.Shareholding)!;
        Assert.Equal(["director/a", "director/c", "mine"], section.Tables[0].Rows.Select(r => r.Key));
        Assert.Equal("Adeola", section.Tables[0].Rows[0].Cells[0].Text);
        Assert.Equal("New", RhshfDelta.ToPlainText(section.Narrative));
        Assert.Empty(RhshfCreditPaperComparer.Compare(refreshed, fresh));
    }

    [Fact]
    public void Keeping_the_papers_values_settles_every_flag_without_changing_the_text()
    {
        var paper = With(Sec(S.Shareholding, "Old", Directors(("a", "Ade"), ("b", "Bola"))));
        var fresh = With(Sec(S.Shareholding, "New", Directors(("a", "Adeola"), ("c", "Chidi"))));

        var kept = RhshfCreditPaperComparer.KeepPaperValues(paper, fresh, S.Shareholding);

        var table = kept.Section(S.Shareholding)!.Tables[0];
        Assert.Equal(["Ade", "Bola"], table.Rows.Select(r => r.Cells[0].Text));
        Assert.Null(table.Rows[1].Cells[0].SourceKey);             // Bola is now the officer's own text
        Assert.Equal(["director/c"], table.ExcludedRowKeys!);      // Chidi left out on purpose
        Assert.Equal("Old", RhshfDelta.ToPlainText(kept.Section(S.Shareholding)!.Narrative));
        Assert.Empty(RhshfCreditPaperComparer.Compare(kept, fresh));
    }
}
