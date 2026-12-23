using System.Text.RegularExpressions;
using CRMS.Application.Rhshf.Services;
using CRMS.Domain.Aggregates.Rhshf;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using S = CRMS.Domain.Aggregates.Rhshf.RhshfCreditPaperSections;

namespace CRMS.Infrastructure.Documents;

/// <summary>
/// Lays out the credit paper's body: the cover details, then each section in the paper's order with the
/// officer's formatted text and tables, then the sign-off block. Shared by the paper's own PDF and the
/// Loan Pack, so the committee reads the same paper in both.
/// </summary>
public static partial class RhshfCreditPaperPdfComposer
{
    public static void ComposeBody(ColumnDescriptor col, RhshfCreditPaperPrint print)
    {
        col.Item().Column(title =>
        {
            title.Item().Text("CREDIT PAPER").Bold().FontSize(13).FontColor(Color.FromHex(BoaBrand.Primary));
            title.Item().Text($"{print.CompanyName} · {print.Reference}").SemiBold().FontSize(10);
            title.Item().Text(print.Status == RhshfCreditPaperStatus.Frozen && print.FrozenAt is { } frozen
                    ? $"Version {print.Version}, review {print.CycleNumber}. Frozen {Wat(frozen):dd MMM yyyy HH:mm}."
                    : $"Version {print.Version}, review {print.CycleNumber}. DRAFT: still being prepared, not yet frozen.")
                .FontSize(8).FontColor(print.Status == RhshfCreditPaperStatus.Frozen ? Colors.Grey.Darken1 : Color.FromHex("#b45309"));
        });

        // The cover is the paper's details block, printed without a number.
        if (print.Content.Section(S.Cover) is { Hidden: false } cover)
            ComposeContent(col, cover, print);

        var number = 0;
        foreach (var section in print.Content.Sections.Where(s => s.Key != S.Cover))
        {
            number++;
            // A section that does not fit moves whole to the next page when too little room is left
            // for its heading and some of its content, so a heading never ends a page on its own. The
            // sign-off block is read as one, so it needs room for all of its rows.
            col.Item().EnsureSpace(section.Key == S.SignOff ? 300 : 80).Column(sec =>
            {
                sec.Spacing(6);
                sec.Item().Column(h =>
                {
                    h.Item().Text($"{number}. {section.Title}").Bold().FontSize(11).FontColor(Color.FromHex(BoaBrand.Primary));
                    h.Item().PaddingTop(2).LineHorizontal(0.75f).LineColor(Color.FromHex(BoaBrand.Subtle));
                });
                if (section.Hidden)
                    sec.Item().Text("Not applicable.").Italic().FontSize(9).FontColor(Colors.Grey.Darken1);
                else
                    ComposeContent(sec, section, print);
            });
        }
    }

    private static void ComposeContent(ColumnDescriptor col, RhshfPaperSection section, RhshfCreditPaperPrint print)
    {
        // The sign-off section's starter text tells the officer how it is filled; it is not for the reader.
        var narrative = section.Key == S.SignOff && RhshfDelta.ToPlainText(section.Narrative) == section.StarterText
            ? null
            : section.Narrative;
        ComposeNarrative(col, narrative);

        foreach (var table in section.Tables.Where(t => t.Rows.Count > 0))
            ComposeTable(col, table);

        // Said rather than left as a bare heading, so the reader knows the section was not missed in printing.
        if (section.Key is not (S.SignOff or S.Cover) && RhshfDelta.ToBlocks(narrative).Count == 0 && section.Tables.All(t => t.Rows.Count == 0))
            col.Item().Text("Nothing entered.").Italic().FontSize(8).FontColor(Colors.Grey.Darken1);

        if (section.Key == S.SignOff)
            ComposeSignOff(col, print);
    }

    private static void ComposeNarrative(ColumnDescriptor col, string? delta)
    {
        var numbered = 0;
        foreach (var block in RhshfDelta.ToBlocks(delta))
        {
            numbered = block.Kind == RhshfDeltaBlockKind.Numbered ? numbered + 1 : 0;
            switch (block.Kind)
            {
                case RhshfDeltaBlockKind.Heading:
                    col.Item().PaddingTop(4).Text(t => Runs(t, block.Runs, 10, bold: true));
                    break;
                case RhshfDeltaBlockKind.Bullet:
                case RhshfDeltaBlockKind.Numbered:
                    var marker = block.Kind == RhshfDeltaBlockKind.Bullet ? "•" : $"{numbered}.";
                    col.Item().PaddingLeft(8).Row(row =>
                    {
                        row.ConstantItem(16).Text(marker).FontSize(9);
                        row.RelativeItem().Text(t => Runs(t, block.Runs, 9));
                    });
                    break;
                default:
                    col.Item().Text(t => Runs(t, block.Runs, 9));
                    break;
            }
        }
    }

    private static void Runs(TextDescriptor text, IReadOnlyList<RhshfDeltaRun> runs, float size, bool bold = false)
    {
        text.DefaultTextStyle(x => x.FontSize(size).LineHeight(1.3f));
        foreach (var run in runs)
        {
            var span = text.Span(run.Text);
            if (run.Bold || bold) span.Bold();
            if (run.Italic) span.Italic();
            if (run.Underline) span.Underline();
        }
    }

    private static void ComposeTable(ColumnDescriptor col, RhshfPaperTable table)
    {
        var columns = table.Columns.Count;
        if (columns == 0) return;
        string CellText(RhshfPaperRow row, int i) => i < row.Cells.Count ? row.Cells[i].Text ?? "" : "";

        // Wider columns for longer text. A header may wrap between its words, so only its longest word
        // counts; otherwise "Outstanding (NGN)" crowds out a short column. Figures right-aligned, as a
        // reader expects of a money column.
        var weights = Enumerable.Range(0, columns).Select(i =>
            2 + Math.Clamp(table.Rows.Select(r => CellText(r, i).Length)
                .Append(table.Columns[i].Split(' ').Max(w => w.Length)).Max(), 4, 40)).ToArray();
        var numeric = Enumerable.Range(0, columns).Select(i =>
            i > 0 && table.Rows.Select(r => CellText(r, i).Trim()).Where(t => t.Length > 0).DefaultIfEmpty("x").All(t => FigurePattern().IsMatch(t))).ToArray();
        var size = columns > 7 ? 7f : 8f;

        if (!string.IsNullOrWhiteSpace(table.Title))
            col.Item().PaddingTop(2).Text(table.Title).SemiBold().FontSize(9);

        col.Item().Table(t =>
        {
            t.ColumnsDefinition(c => { foreach (var w in weights) c.RelativeColumn(w); });
            t.Header(h =>
            {
                for (var i = 0; i < columns; i++)
                {
                    IContainer cell = h.Cell().Background(Color.FromHex(BoaBrand.Primary)).Padding(4);
                    if (numeric[i]) cell = cell.AlignRight();
                    cell.Text(table.Columns[i]).SemiBold().FontSize(size).FontColor(Colors.White);
                }
            });
            foreach (var row in table.Rows)
            {
                for (var i = 0; i < columns; i++)
                {
                    IContainer cell = t.Cell().BorderBottom(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(4);
                    if (numeric[i]) cell = cell.AlignRight();
                    cell.Text(CellText(row, i)).FontSize(size);
                }
            }
        });
    }

    private static void ComposeSignOff(ColumnDescriptor col, RhshfCreditPaperPrint print)
    {
        var signOff = print.SignOff;
        col.Item().Table(t =>
        {
            t.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(3.5f); c.RelativeColumn(2); c.RelativeColumn(2.5f); });
            t.Header(h => { foreach (var header in new[] { "Role", "Name", "Date", "Signature" }) h.Cell().Background(Color.FromHex(BoaBrand.Primary)).Padding(4).Text(header).SemiBold().FontSize(8).FontColor(Colors.White); });

            foreach (var line in signOff.Lines)
                SignOffRow(t, line.Role, line.Name, line.At, line.Detail);
            if (signOff.ShowMinister)
                SignOffRow(t, "Approved by Hon. Minister, Federal Ministry of Agriculture and Food Security", null, null, null);
        });

        if (signOff.Votes.Count > 0)
        {
            // The heading and at least the first votes stay together.
            col.Item().EnsureSpace(90).PaddingTop(4).Text($"Committee votes{(signOff.CommitteeTier is null ? "" : $" ({signOff.CommitteeTier})")}").SemiBold().FontSize(9);
            col.Item().Table(t =>
            {
                t.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(1.5f); c.RelativeColumn(2); c.RelativeColumn(4); });
                t.Header(h => { foreach (var header in new[] { "Member", "Vote", "Date", "Comment" }) h.Cell().Background(Color.FromHex(BoaBrand.Primary)).Padding(4).Text(header).SemiBold().FontSize(8).FontColor(Colors.White); });
                foreach (var vote in signOff.Votes)
                {
                    VoteCell(t, vote.Name);
                    VoteCell(t, vote.Vote);
                    VoteCell(t, $"{Wat(vote.At):dd MMM yyyy}");
                    VoteCell(t, vote.Comment ?? "");
                }
            });
        }
    }

    private static void SignOffRow(TableDescriptor t, string role, string? name, DateTime? at, string? detail)
    {
        Cell(t).Text(role).FontSize(8);
        Cell(t).Column(c =>
        {
            // A stage not reached prints blank, to be filled by hand if the paper is signed on paper.
            c.Item().Text(name ?? "").FontSize(8);
            if (detail is not null) c.Item().Text(detail).FontSize(7).FontColor(Colors.Grey.Darken1);
        });
        Cell(t).Text(at is { } when ? $"{Wat(when):dd MMM yyyy}" : "").FontSize(8);
        Cell(t).PaddingTop(10).LineHorizontal(0.5f).LineColor(Colors.Grey.Medium);
    }

    private static IContainer Cell(TableDescriptor t) =>
        t.Cell().BorderBottom(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).PaddingVertical(6).PaddingHorizontal(4);

    private static void VoteCell(TableDescriptor t, string text) =>
        t.Cell().BorderBottom(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(4).Text(text).FontSize(8);

    // The server runs on UTC; the bank reads West Africa Time, which has no daylight saving.
    internal static DateTime Wat(DateTime utc) => (utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc) + TimeSpan.FromHours(1);

    [GeneratedRegex(@"^[-+(]?(NGN|₦)?\s*[\d,]+(\.\d+)?\s*[)%x]?$")]
    private static partial Regex FigurePattern();
}

/// <summary>The credit paper on its own, branded, with the paper's status in the header.</summary>
public class RhshfCreditPaperPdfGenerator : CRMS.Application.Rhshf.Interfaces.IRhshfCreditPaperPdfGenerator
{
    public byte[] Generate(RhshfCreditPaperPrint print) => Build(print).GeneratePdf();

    /// <summary>The document itself, for the PDF and for tests that render its pages as images.</summary>
    public static IDocument Build(RhshfCreditPaperPrint print)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(x => x.FontSize(9).FontColor(Colors.Grey.Darken3));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.ConstantItem(54).Element(c => BoaBrand.RenderLogo(c, 48));
                        row.RelativeItem().PaddingLeft(8).Column(t =>
                        {
                            t.Item().Text(print.BankName.ToUpperInvariant()).Bold().FontSize(14).FontColor(Color.FromHex(BoaBrand.Primary));
                            t.Item().Text("Management Credit Committee: Credit Paper").FontSize(10).SemiBold().FontColor(Color.FromHex(BoaBrand.Accent));
                            t.Item().Text("Renewed Hope – Smallholder Farmer Input Financing").FontSize(8).Italic().FontColor(Colors.Grey.Darken1);
                        });
                        row.ConstantItem(150).AlignRight().Column(t =>
                        {
                            t.Item().AlignRight().Text(print.Reference).Bold().FontSize(11);
                            t.Item().AlignRight().Text($"Printed {RhshfCreditPaperPdfComposer.Wat(print.GeneratedAt):dd MMM yyyy HH:mm}").FontSize(8).FontColor(Colors.Grey.Darken1);
                            t.Item().AlignRight().Text($"by {print.GeneratedBy}").FontSize(8).FontColor(Colors.Grey.Darken1);
                        });
                    });
                    col.Item().PaddingTop(8).LineHorizontal(1.5f).LineColor(Color.FromHex(BoaBrand.Primary));
                });

                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(12);
                    RhshfCreditPaperPdfComposer.ComposeBody(col, print);
                });

                page.Footer().AlignCenter().Text(text =>
                {
                    text.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
                    text.Span($"Credit Paper — {print.Reference}, version {print.Version}"
                        + (print.Status == RhshfCreditPaperStatus.Frozen ? "" : " (DRAFT)") + "   ·   Page ");
                    text.CurrentPageNumber();
                    text.Span(" of ");
                    text.TotalPages();
                });
            });
        })
        // Shown as the title by PDF viewers, including the in-page preview, in place of a file id.
        .WithMetadata(new DocumentMetadata
        {
            Title = $"Credit Paper — {print.CompanyName} ({print.Reference}), version {print.Version}",
            Author = print.BankName,
            Subject = "Management Credit Committee credit paper",
        });
    }
}
