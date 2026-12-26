using System.Text.Json;

namespace CRMS.Domain.Aggregates.Rhshf;

/// <summary>
/// The credit paper's content: its sections in order, each with officer-editable narrative and
/// tables. Stored as one JSON document on <see cref="RhshfCreditPaper"/>.
/// <para>
/// A cell the CRMS filled carries a <see cref="RhshfPaperCell.SourceKey"/> and the text it was filled
/// with (<see cref="RhshfPaperCell.Prefilled"/>). The officer may change <see cref="RhshfPaperCell.Text"/>
/// freely; comparing <c>Prefilled</c> with what the CRMS says now is how a changed figure is noticed
/// (<see cref="RhshfCreditPaperComparer"/>), without the officer's text ever being overwritten.
/// </para>
/// </summary>
public sealed record RhshfCreditPaperContent(int SchemaVersion, IReadOnlyList<RhshfPaperSection> Sections)
{
    public const int CurrentSchema = 1;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static RhshfCreditPaperContent FromJson(string json) =>
        JsonSerializer.Deserialize<RhshfCreditPaperContent>(json, Json)
        ?? throw new InvalidOperationException("The credit paper's content could not be read.");

    public RhshfPaperSection? Section(string key) => Sections.FirstOrDefault(s => s.Key == key);

    public RhshfCreditPaperContent WithSection(RhshfPaperSection section) =>
        this with { Sections = Sections.Select(s => s.Key == section.Key ? section : s).ToList() };
}

/// <param name="Narrative">The section's text as a Quill Delta (JSON), the editor's own format. Kept
/// structured rather than as HTML, so nothing needs sanitising and the PDF can print it directly.</param>
/// <param name="StarterText">The CRMS's starter text the narrative was prefilled with, plain. Null for
/// a section the officer writes from scratch. Compared with today's starter text to notice that a
/// figure quoted in it has changed.</param>
public sealed record RhshfPaperSection(
    string Key,
    string Title,
    bool IsCustom,
    bool Hidden,
    string Narrative,
    string? StarterText,
    IReadOnlyList<RhshfPaperTable> Tables);

/// <param name="RowsFromCrms">The rows are the CRMS's records (one per director, per EOP line...), so
/// a record added since prefill is flagged as a missing row.</param>
/// <param name="ExcludedRowKeys">CRMS rows the officer chose to leave out. A row added in the CRMS
/// after prefill is not flagged again once the officer has decided against it.</param>
public sealed record RhshfPaperTable(
    string Key,
    string? Title,
    IReadOnlyList<string> Columns,
    IReadOnlyList<RhshfPaperRow> Rows,
    bool RowsFromCrms = false,
    IReadOnlyList<string>? ExcludedRowKeys = null);

/// <param name="IsCustom">A row the officer added. Never matched against the CRMS.</param>
public sealed record RhshfPaperRow(string Key, IReadOnlyList<RhshfPaperCell> Cells, bool IsCustom = false);

/// <param name="SourceKey">Where the CRMS took this value from, unique across the paper
/// ("eop/line/{id}/amount"). Null for text the officer types or a fixed label.</param>
/// <param name="Prefilled">The CRMS's text when this cell was last filled or accepted. Null when
/// <see cref="SourceKey"/> is.</param>
public sealed record RhshfPaperCell(string Text, string? SourceKey = null, string? Prefilled = null)
{
    public static RhshfPaperCell Label(string text) => new(text);
    public static RhshfPaperCell Crms(string sourceKey, string text) => new(text, sourceKey, text);
    public bool IsFromCrms => SourceKey is not null;
    public bool EditedByOfficer => IsFromCrms && Text != Prefilled;
}

/// <summary>Quill's Delta format, as much of it as the CRMS writes: plain paragraphs.</summary>
public static class RhshfDelta
{
    public const string Empty = """{"ops":[{"insert":"\n"}]}""";

    /// <summary>Paragraphs separated by blank lines become paragraphs in the editor.</summary>
    public static string FromPlainText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Empty;
        var body = text.Replace("\r\n", "\n").Trim() + "\n";
        return JsonSerializer.Serialize(new { ops = new[] { new { insert = body } } });
    }

    /// <summary>The text of a Delta without its formatting, for comparisons and previews.</summary>
    public static string ToPlainText(string? delta)
    {
        if (string.IsNullOrWhiteSpace(delta)) return string.Empty;
        using var doc = JsonDocument.Parse(delta);
        if (!doc.RootElement.TryGetProperty("ops", out var ops) || ops.ValueKind != JsonValueKind.Array)
            return string.Empty;
        var text = string.Concat(ops.EnumerateArray()
            .Where(op => op.TryGetProperty("insert", out var insert) && insert.ValueKind == JsonValueKind.String)
            .Select(op => op.GetProperty("insert").GetString()));
        return text.TrimEnd('\n');
    }

    /// <summary>
    /// The Delta as printable blocks: paragraphs, headings and list items, each a run of text with
    /// its bold, italic and underline. Quill puts a line's own format (heading, list) on the newline
    /// that ends it, and inline formats on the text. Blank lines are left out; the printer spaces blocks.
    /// </summary>
    public static IReadOnlyList<RhshfDeltaBlock> ToBlocks(string? delta)
    {
        var blocks = new List<RhshfDeltaBlock>();
        if (string.IsNullOrWhiteSpace(delta)) return blocks;
        using var doc = JsonDocument.Parse(delta);
        if (!doc.RootElement.TryGetProperty("ops", out var ops) || ops.ValueKind != JsonValueKind.Array)
            return blocks;

        var line = new List<RhshfDeltaRun>();
        foreach (var op in ops.EnumerateArray())
        {
            if (!op.TryGetProperty("insert", out var insert) || insert.ValueKind != JsonValueKind.String)
                continue;
            op.TryGetProperty("attributes", out var attributes);
            var parts = insert.GetString()!.Split('\n');
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length > 0)
                    line.Add(new RhshfDeltaRun(parts[i], Flag(attributes, "bold"), Flag(attributes, "italic"), Flag(attributes, "underline")));
                if (i == parts.Length - 1) break;

                // A newline ends the line, carrying the line's format in this op's attributes.
                if (line.Any(r => r.Text.Trim().Length > 0))
                    blocks.Add(new RhshfDeltaBlock(LineKind(attributes), line));
                line = [];
            }
        }
        if (line.Any(r => r.Text.Trim().Length > 0))
            blocks.Add(new RhshfDeltaBlock(RhshfDeltaBlockKind.Paragraph, line));
        return blocks;
    }

    private static bool Flag(JsonElement attributes, string name) =>
        attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static RhshfDeltaBlockKind LineKind(JsonElement attributes)
    {
        if (attributes.ValueKind != JsonValueKind.Object) return RhshfDeltaBlockKind.Paragraph;
        if (attributes.TryGetProperty("header", out var h) && h.ValueKind == JsonValueKind.Number) return RhshfDeltaBlockKind.Heading;
        if (attributes.TryGetProperty("list", out var l) && l.ValueKind == JsonValueKind.String)
            return l.GetString() == "ordered" ? RhshfDeltaBlockKind.Numbered : RhshfDeltaBlockKind.Bullet;
        return RhshfDeltaBlockKind.Paragraph;
    }
}

public enum RhshfDeltaBlockKind { Paragraph, Heading, Bullet, Numbered }

public sealed record RhshfDeltaRun(string Text, bool Bold, bool Italic, bool Underline);

public sealed record RhshfDeltaBlock(RhshfDeltaBlockKind Kind, IReadOnlyList<RhshfDeltaRun> Runs);

/// <summary>One difference between the paper and what the CRMS says now.</summary>
public sealed record RhshfPaperStaleFlag(
    string SectionKey,
    RhshfPaperStaleKind Kind,
    string? SourceKey,
    string? PaperValue,
    string? CrmsValue);

public enum RhshfPaperStaleKind
{
    /// <summary>The CRMS's figure is not the one the cell was filled with.</summary>
    Changed,
    /// <summary>The record the cell came from is no longer in the CRMS.</summary>
    Removed,
    /// <summary>The CRMS has a record the table has no row for.</summary>
    RowAdded,
    /// <summary>The starter text would now read differently: a figure it quotes changed, or a note was added or dropped.</summary>
    StarterText,
}

/// <summary>
/// Compares a saved paper with a fresh prefill of the same case, and applies the officer's two ways
/// of settling a difference: take the CRMS's value, or keep the paper's.
/// </summary>
public static class RhshfCreditPaperComparer
{
    public static IReadOnlyList<RhshfPaperStaleFlag> Compare(RhshfCreditPaperContent paper, RhshfCreditPaperContent fresh)
    {
        var flags = new List<RhshfPaperStaleFlag>();
        var freshCells = FreshCells(fresh);

        foreach (var section in paper.Sections.Where(s => !s.IsCustom && !s.Hidden))
        {
            var freshSection = fresh.Section(section.Key);

            foreach (var cell in section.Tables.SelectMany(t => t.Rows).SelectMany(r => r.Cells).Where(c => c.IsFromCrms))
            {
                if (!freshCells.TryGetValue(cell.SourceKey!, out var now))
                    flags.Add(new(section.Key, RhshfPaperStaleKind.Removed, cell.SourceKey, cell.Text, null));
                else if (now != cell.Prefilled)
                    flags.Add(new(section.Key, RhshfPaperStaleKind.Changed, cell.SourceKey, cell.Text, now));
            }

            if (freshSection is null) continue;

            foreach (var table in section.Tables.Where(t => t.RowsFromCrms))
            {
                var freshTable = freshSection.Tables.FirstOrDefault(t => t.Key == table.Key);
                if (freshTable is null) continue;
                var known = table.Rows.Select(r => r.Key).Concat(table.ExcludedRowKeys ?? []).ToHashSet();
                foreach (var row in freshTable.Rows.Where(r => !known.Contains(r.Key)))
                    flags.Add(new(section.Key, RhshfPaperStaleKind.RowAdded, row.Key, null,
                        string.Join(" | ", row.Cells.Select(c => c.Text))));
            }

            // Either side may be empty: a note the CRMS now adds, or one it has dropped, matters as much
            // as a changed figure.
            if (Blank(section.StarterText) != Blank(freshSection.StarterText))
                flags.Add(new(section.Key, RhshfPaperStaleKind.StarterText, null, section.StarterText, freshSection.StarterText));
        }

        return flags;
    }

    /// <summary>
    /// The section as the CRMS would fill it today, keeping the rows the officer added. Narrative is
    /// replaced too: refreshing a section is the officer asking for the CRMS's version of it.
    /// </summary>
    public static RhshfCreditPaperContent RefreshSection(RhshfCreditPaperContent paper, RhshfCreditPaperContent fresh, string sectionKey)
    {
        var current = paper.Section(sectionKey);
        var replacement = fresh.Section(sectionKey);
        if (current is null || replacement is null || current.IsCustom) return paper;

        var tables = replacement.Tables.Select(t =>
        {
            var custom = current.Tables.FirstOrDefault(c => c.Key == t.Key)?.Rows.Where(r => r.IsCustom) ?? [];
            return t with { Rows = t.Rows.Concat(custom).ToList() };
        }).ToList();

        return paper.WithSection(current with
        {
            Narrative = replacement.Narrative,
            StarterText = replacement.StarterText,
            Tables = tables,
        });
    }

    /// <summary>
    /// Settles the section's differences in the paper's favour: each changed cell keeps its text but
    /// takes the CRMS's value as its new reference, removed records keep their rows as officer text,
    /// new CRMS rows are left out on purpose, and the starter text is noted as seen.
    /// </summary>
    public static RhshfCreditPaperContent KeepPaperValues(RhshfCreditPaperContent paper, RhshfCreditPaperContent fresh, string sectionKey)
    {
        var current = paper.Section(sectionKey);
        if (current is null || current.IsCustom) return paper;
        var freshCells = FreshCells(fresh);
        var freshSection = fresh.Section(sectionKey);

        var tables = current.Tables.Select(t =>
        {
            var rows = t.Rows.Select(r => r with
            {
                Cells = r.Cells.Select(c => c switch
                {
                    { SourceKey: { } key } when freshCells.TryGetValue(key, out var now) => c with { Prefilled = now },
                    { SourceKey: not null } => new RhshfPaperCell(c.Text),
                    _ => c,
                }).ToList(),
            }).ToList();

            var excluded = t.ExcludedRowKeys ?? [];
            var freshTable = freshSection?.Tables.FirstOrDefault(f => f.Key == t.Key);
            if (t.RowsFromCrms && freshTable is not null)
            {
                var known = t.Rows.Select(r => r.Key).ToHashSet();
                excluded = excluded.Concat(freshTable.Rows.Select(r => r.Key).Where(k => !known.Contains(k)))
                    .Distinct().ToList();
            }
            return t with { Rows = rows, ExcludedRowKeys = excluded.Count == 0 ? null : excluded };
        }).ToList();

        return paper.WithSection(current with
        {
            StarterText = freshSection is null ? current.StarterText : freshSection.StarterText,
            Tables = tables,
        });
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static Dictionary<string, string> FreshCells(RhshfCreditPaperContent fresh) =>
        fresh.Sections
            .SelectMany(s => s.Tables).SelectMany(t => t.Rows).SelectMany(r => r.Cells)
            .Where(c => c.IsFromCrms)
            .GroupBy(c => c.SourceKey!)
            .ToDictionary(g => g.Key, g => g.First().Text);
}
