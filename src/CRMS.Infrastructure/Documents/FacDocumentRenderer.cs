using System.Globalization;
using ClosedXML.Excel;
using CRMS.Application.Servicing.Statements;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CRMS.Infrastructure.Documents;

/// <summary>
/// FAC loan statements and schedules as PDF (QuestPDF, BOA branding) and Excel (ClosedXML) (CRMS-LR-016 MOD-6, §9, §10).
/// Renders exactly the figures it is given: nothing is worked out here. Every text cell of a spreadsheet goes through
/// <see cref="FacExportSafety.ExcelText"/>, money is written as numbers to two decimals, and dates as dates in one
/// format (yyyy-mm-dd). Identifiers arrive already masked. Columns are sized up front, never measured row by row, so a
/// long statement is produced in time and memory proportional to its lines (FAC-023).
/// </summary>
public sealed class FacDocumentRenderer : IFacDocumentRenderer
{
    private const string Primary = BoaBrand.Primary;
    private const string Accent = BoaBrand.Accent;
    private const string DateFormat = "yyyy-MM-dd";
    private const string ExcelDateFormat = "yyyy-mm-dd";
    private const string ExcelMoney = "#,##0.00;-#,##0.00;0.00";

    private readonly Func<byte[]?> _logo;

    /// <param name="logo">The bank's logo; the default fetches BOA's once per process. Tests pass none, so nothing is fetched.</param>
    public FacDocumentRenderer(Func<byte[]?>? logo = null) => _logo = logo ?? (() => BoaBrand.Logo);

    private static string M(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);
    private static string D(DateOnly? d) => d?.ToString(DateFormat, CultureInfo.InvariantCulture) ?? "";
    private static string T(DateTime? t) => t is { } v ? v.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC" : "not available";

    // ── PDF ───────────────────────────────────────────────────────────────────────────────────────────

    public byte[] StatementPdf(FacStatementDto s)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var logo = _logo();
        var h = s.Header;
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.MarginHorizontal(30);
            page.MarginVertical(26);
            page.DefaultTextStyle(x => x.FontSize(8.5f).FontFamily("Arial"));
            page.Header().Element(c => Masthead(c, logo, h, s.Reference, "STATEMENT", s.GeneratedAt));
            page.Content().PaddingTop(10).Column(col =>
            {
                col.Item().Element(c => Parties(c, h, $"{D(h.PeriodFrom)} to {D(h.PeriodTo)}"));
                col.Item().PaddingTop(8).Element(c => Position(c, s.OpeningBasis == "CERTIFIED_OPENING" ? "Opening position (certified)" : "Opening position", s.Opening!));
                col.Item().PaddingTop(8).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(54); c.ConstantColumn(54); c.ConstantColumn(92); c.RelativeColumn(3); c.ConstantColumn(78); c.ConstantColumn(26);
                        c.ConstantColumn(62); c.ConstantColumn(56); c.ConstantColumn(54); c.ConstantColumn(52); c.ConstantColumn(66);
                    });
                    table.Header(hd =>
                    {
                        foreach (var (text, right) in new[] { ("Date", false), ("Value date", false), ("Reference", false), ("Description", false),
                                     ("Category", false), ("Dr/Cr", false), ("Principal", true), ("Interest", true), ("Charges", true), ("Unapplied", true), ("Balance", true) })
                        {
                            var cell = hd.Cell().Background(Color.FromHex(Primary)).Padding(3);
                            (right ? cell.AlignRight() : cell).Text(text).Bold().FontSize(7.5f).FontColor(Colors.White);
                        }
                    });
                    var i = 0;
                    foreach (var l in s.Lines)
                    {
                        var bg = i++ % 2 == 0 ? Colors.White : Color.FromHex(BoaBrand.LightGray);
                        IContainer Cell(bool right = false) { var c = table.Cell().Background(bg).BorderBottom(0.4f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(3); return right ? c.AlignRight() : c; }
                        Cell().Text(D(l.TransactionDate)).FontSize(7.5f);
                        Cell().Text(D(l.ValueDate)).FontSize(7.5f);
                        Cell().Text(l.Reference).FontSize(7f);
                        Cell().Column(d =>
                        {
                            d.Item().Text(l.Description).FontSize(7.5f);
                            if (l.Grain is { } g)
                                d.Item().Text($"GMP {g.BatchReference} · {g.Commodity} {g.QuantityMt:0.###} MT · valuation {g.ValuationReference ?? "n/a"}").FontSize(6.5f).FontColor(Colors.Grey.Darken2);
                            if (l.MixedGroup is { } mg)
                                d.Item().Text($"Part of mixed repayment {mg}").FontSize(6.5f).FontColor(Colors.Grey.Darken2);
                            if (l.ReversalStatus == "REVERSED")
                                d.Item().Text("Later reversed: see the reversal line").FontSize(6.5f).FontColor(Colors.Red.Darken2);
                        });
                        Cell().Text(l.Category.Replace('_', ' ')).FontSize(7f);
                        Cell().Text(l.Effect == "DEBIT" ? "Dr" : l.Effect == "CREDIT" ? "Cr" : "").FontSize(7.5f);
                        Cell(true).Text(M(l.PrincipalMovement)).FontSize(7.5f);
                        Cell(true).Text(M(l.InterestMovement)).FontSize(7.5f);
                        Cell(true).Text(M(l.FeeMovement + l.PenaltyMovement)).FontSize(7.5f);
                        Cell(true).Text(M(l.UnappliedMovement)).FontSize(7.5f);
                        Cell(true).Text(M(l.RunningBalance)).FontSize(7.5f).Bold();
                    }
                    if (s.Lines.Count == 0)
                        table.Cell().ColumnSpan(11).Padding(6).Text("No confirmed movements in this period.").Italic().FontColor(Colors.Grey.Darken1);
                });
                col.Item().PaddingTop(8).Element(c => Position(c, "Closing position", s.Closing!));
                col.Item().PaddingTop(6).Text($"Reconciliation status: {s.ReconciliationStatus}. Data as of {T(s.DataAsOf)}.").Bold().FontColor(Color.FromHex(Accent));
                if (s.Pending.Count > 0)
                {
                    col.Item().PaddingTop(8).Text("PENDING OR HELD: NOT IN ANY FIGURE ABOVE").FontSize(7f).Bold().FontColor(Colors.Grey.Darken1).LetterSpacing(0.06f);
                    foreach (var p in s.Pending)
                        col.Item().Text($"{D(p.Date)}  {p.Kind} {p.Status}  {p.Reference}  {(p.Amount is { } a ? $"{p.Currency} {M(a)}" : "")}  {p.Description}").FontSize(7f);
                }
                col.Item().PaddingTop(8).Text(s.Notes).FontSize(7f).Italic().FontColor(Colors.Grey.Darken1);
            });
            page.Footer().Element(c => Footer(c, s.Reference, s.GeneratedAt, s.DataAsOf));
        })).GeneratePdf();
    }

    public byte[] SchedulePdf(FacScheduleDocumentDto d)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var logo = _logo();
        var h = d.Header;
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.MarginHorizontal(30);
            page.MarginVertical(26);
            page.DefaultTextStyle(x => x.FontSize(8.5f).FontFamily("Arial"));
            page.Header().Element(c => Masthead(c, logo, h, d.Reference, "REPAYMENT SCHEDULE", d.GeneratedAt));
            page.Content().PaddingTop(10).Column(col =>
            {
                col.Item().Element(c => Parties(c, h, d.EffectiveDate is { } e ? $"effective {D(e)}" : "current"));
                col.Item().PaddingTop(6).Background(d.Basis == "INDICATIVE" ? Colors.Orange.Lighten4 : Color.FromHex(BoaBrand.PanelGreen)).Padding(6).Text(t =>
                {
                    t.Span(d.BasisLabel).Bold();
                    t.Span($"   Schedule version {d.ScheduleVersion?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}");
                    if (d.ScheduleId is { } id) t.Span($" · schedule id {id}");
                    if (d.Fingerprint is { } fp) t.Span($" · fingerprint {fp[..Math.Min(12, fp.Length)]}");
                    if (d.Terms is { } tm)
                        t.Span($" · {tm.AnnualInterestRate?.ToString("0.##", CultureInfo.InvariantCulture) ?? "n/a"}% a year, {tm.InterestMethod ?? "n/a"}, {tm.TenorInstalments} instalments, {tm.RepaymentFrequency ?? ""}");
                });
                col.Item().PaddingTop(8).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(30); c.ConstantColumn(62); c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn();
                        c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); c.ConstantColumn(64); c.RelativeColumn();
                    });
                    table.Header(hd =>
                    {
                        foreach (var (text, right) in new[] { ("#", false), ("Due date", false), ("Opening principal", true), ("Principal", true), ("Interest", true),
                                     ("Charges", true), ("Total due", true), ("Paid", true), ("Outstanding", true), ("Status", false), ("Closing principal", true) })
                        {
                            var cell = hd.Cell().Background(Color.FromHex(Primary)).Padding(3);
                            (right ? cell.AlignRight() : cell).Text(text).Bold().FontSize(7.5f).FontColor(Colors.White);
                        }
                    });
                    var i = 0;
                    foreach (var l in d.Lines)
                    {
                        var bg = i++ % 2 == 0 ? Colors.White : Color.FromHex(BoaBrand.LightGray);
                        IContainer Cell(bool right = false) { var c = table.Cell().Background(bg).BorderBottom(0.4f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(3); return right ? c.AlignRight() : c; }
                        Cell().Text(l.Instalment.ToString(CultureInfo.InvariantCulture));
                        Cell().Text(D(l.DueDate));
                        Cell(true).Text(l.OpeningPrincipal is { } o ? M(o) : "");
                        Cell(true).Text(M(l.PrincipalDue));
                        Cell(true).Text(M(l.InterestDue));
                        Cell(true).Text(M(l.ChargesDue));
                        Cell(true).Text(M(l.TotalDue)).Bold();
                        Cell(true).Text(M(l.Paid));
                        Cell(true).Text(M(l.Outstanding));
                        Cell().Text(l.Status.Replace('_', ' ')).FontSize(7.5f);
                        Cell(true).Text(l.ClosingPrincipal is { } cp ? M(cp) : "");
                    }
                    table.Cell().ColumnSpan(3).Padding(3).Text("Total").Bold();
                    table.Cell().Padding(3).AlignRight().Text(M(d.TotalPrincipal)).Bold();
                    table.Cell().Padding(3).AlignRight().Text(M(d.TotalInterest)).Bold();
                    table.Cell().Padding(3).AlignRight().Text(M(d.TotalCharges)).Bold();
                    table.Cell().Padding(3).AlignRight().Text(M(d.TotalDue)).Bold();
                    table.Cell().ColumnSpan(4);
                });
                col.Item().PaddingTop(6).Text($"Reconciliation status: {d.ReconciliationStatus}. Data as of {T(d.DataAsOf)}.").Bold().FontColor(Color.FromHex(Accent));
                col.Item().PaddingTop(8).Text(d.Notes).FontSize(7f).Italic().FontColor(Colors.Grey.Darken1);
            });
            page.Footer().Element(c => Footer(c, d.Reference, d.GeneratedAt, d.DataAsOf));
        })).GeneratePdf();
    }

    private static void Masthead(IContainer c, byte[]? logo, FacStatementHeaderDto h, string? reference, string kind, DateTime generated) => c.Column(col =>
    {
        col.Item().Height(4).Background(Color.FromHex(Primary));
        col.Item().PaddingTop(6).Row(row =>
        {
            row.ConstantItem(46).Element(e => BoaBrand.RenderLogo(e, 42, logo));
            row.RelativeItem().PaddingLeft(8).Column(t =>
            {
                t.Item().Text(h.BankName).Bold().FontSize(14).FontColor(Color.FromHex(Primary));
                t.Item().Text(h.Title).FontSize(10).FontColor(Color.FromHex(Accent));
            });
            row.ConstantItem(230).Column(meta =>
            {
                meta.Item().AlignRight().Text(kind).Bold().FontSize(13).FontColor(Color.FromHex(Primary));
                meta.Item().AlignRight().Text(reference ?? "").Bold().FontSize(9);
                meta.Item().AlignRight().Text($"Generated {T(generated)}").FontSize(7.5f).FontColor(Colors.Grey.Darken2);
            });
        });
        col.Item().PaddingTop(5).LineHorizontal(1.5f).LineColor(Color.FromHex(Primary));
    });

    private static void Parties(IContainer c, FacStatementHeaderDto h, string period) => c.Background(Color.FromHex(BoaBrand.PanelGreen)).Padding(6).Row(row =>
    {
        void Pair(ColumnDescriptor col, string label, string? value)
        {
            col.Item().Text(t =>
            {
                t.Span(label + ": ").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                t.Span(value ?? "n/a").FontSize(8.5f).Bold();
            });
        }
        row.RelativeItem().Column(col =>
        {
            Pair(col, "Borrower", h.BorrowerName);
            Pair(col, "Borrower id", h.BorrowerIdMasked);
            Pair(col, "Facility", h.FacilityReference);
            Pair(col, "Case", h.CaseReference);
        });
        row.RelativeItem().Column(col =>
        {
            Pair(col, "Loan account", h.LoanAccountMasked);
            Pair(col, "Product", h.Product);
            Pair(col, "Programme", h.Programme);
            Pair(col, "Season", h.Season);
        });
        row.RelativeItem().Column(col =>
        {
            Pair(col, "Currency", h.Currency);
            Pair(col, "Period", period);
        });
    });

    private static void Position(IContainer c, string title, FacStatementPositionDto p) => c.Column(col =>
    {
        col.Item().Text(title.ToUpperInvariant()).FontSize(7f).Bold().FontColor(Colors.Grey.Darken1).LetterSpacing(0.06f);
        col.Item().Row(row =>
        {
            foreach (var (label, value) in new[] { ("Principal", p.Principal), ("Interest", p.Interest), ("Fees", p.Fees), ("Penalties", p.Penalties),
                         ("Total obligation", p.Total), ("Unapplied funds", p.Unapplied) })
                row.RelativeItem().Border(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(4).Column(cell =>
                {
                    cell.Item().Text(label).FontSize(7f).FontColor(Colors.Grey.Darken1);
                    cell.Item().Text(M(value)).Bold();
                });
        });
    });

    private static void Footer(IContainer c, string? reference, DateTime generated, DateTime? asOf) => c.Row(row =>
    {
        row.RelativeItem().Text($"Statement reference {reference} · generated {T(generated)} · authoritative data as of {T(asOf)}").FontSize(7f).FontColor(Colors.Grey.Darken1);
        row.ConstantItem(80).AlignRight().Text(t => { t.DefaultTextStyle(x => x.FontSize(7f).FontColor(Colors.Grey.Darken1)); t.Span("Page "); t.CurrentPageNumber(); t.Span(" of "); t.TotalPages(); });
    });

    // ── Excel ─────────────────────────────────────────────────────────────────────────────────────────

    public byte[] StatementExcel(FacStatementDto s)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Statement");
        var r = Heading(ws, s.Header, s.Reference, s.GeneratedAt, s.DataAsOf, s.ReconciliationStatus);
        Text(ws, r, 1, "Period"); DateCell(ws, r, 2, s.Header.PeriodFrom); DateCell(ws, r, 3, s.Header.PeriodTo); r += 2;

        r = PositionRows(ws, r, s.OpeningBasis == "CERTIFIED_OPENING" ? "Opening position (certified)" : "Opening position", s.Opening!);

        string[] headers = ["Date", "Value date", "Reference", "Description", "Category", "Dr/Cr", "Principal", "Interest", "Fees", "Penalties", "Unapplied",
            "Running balance", "Source", "Channel", "Posting reference", "Reversal", "GMP batch", "Commodity", "Quantity (MT)", "Valuation reference", "Mixed group"];
        HeaderRow(ws, r, headers);
        var first = ++r;
        foreach (var l in s.Lines)
        {
            DateCell(ws, r, 1, l.TransactionDate);
            DateCell(ws, r, 2, l.ValueDate);
            Text(ws, r, 3, l.Reference);
            Text(ws, r, 4, l.Description);
            Text(ws, r, 5, l.Category);
            Text(ws, r, 6, l.Effect == "DEBIT" ? "Dr" : l.Effect == "CREDIT" ? "Cr" : "");
            Money(ws, r, 7, l.PrincipalMovement);
            Money(ws, r, 8, l.InterestMovement);
            Money(ws, r, 9, l.FeeMovement);
            Money(ws, r, 10, l.PenaltyMovement);
            Money(ws, r, 11, l.UnappliedMovement);
            Money(ws, r, 12, l.RunningBalance);
            Text(ws, r, 13, l.Source);
            Text(ws, r, 14, l.Channel);
            Text(ws, r, 15, l.PostingReference);
            Text(ws, r, 16, l.ReversalStatus);
            Text(ws, r, 17, l.Grain?.BatchReference);
            Text(ws, r, 18, l.Grain?.Commodity);
            if (l.Grain is { } g) ws.Cell(r, 19).Value = g.QuantityMt;
            Text(ws, r, 20, l.Grain?.ValuationReference);
            Text(ws, r, 21, l.MixedGroup);
            r++;
        }
        if (s.Lines.Count > 0)
            ws.Range(first, 7, r - 1, 12).Style.NumberFormat.Format = ExcelMoney;
        r++;
        r = PositionRows(ws, r, "Closing position", s.Closing!);

        Text(ws, r, 1, "Checks"); ws.Cell(r, 1).Style.Font.Bold = true; r++;
        foreach (var c in s.Checks)
        {
            Text(ws, r, 1, c.Name); Text(ws, r, 2, c.Passed ? "PASSED" : "FAILED"); Text(ws, r, 3, c.Blocking ? "blocking" : "information"); Text(ws, r, 4, c.Detail);
            r++;
        }
        if (s.Pending.Count > 0)
        {
            r++;
            Text(ws, r, 1, "Pending or held: not in any figure above"); ws.Cell(r, 1).Style.Font.Bold = true; r++;
            foreach (var p in s.Pending)
            {
                DateCell(ws, r, 1, p.Date); Text(ws, r, 2, p.Kind); Text(ws, r, 3, p.Status); Text(ws, r, 4, p.Reference);
                if (p.Amount is { } a) Money(ws, r, 5, a);
                Text(ws, r, 6, p.Description);
                r++;
            }
        }
        r++;
        Text(ws, r, 1, "Notes"); Text(ws, r, 2, s.Notes);
        Widths(ws, [12, 12, 26, 52, 18, 7, 16, 14, 12, 12, 14, 18, 9, 22, 32, 11, 16, 14, 12, 22, 18]);
        return Save(wb);
    }

    public byte[] ScheduleExcel(FacScheduleDocumentDto d)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Schedule");
        var r = Heading(ws, d.Header, d.Reference, d.GeneratedAt, d.DataAsOf, d.ReconciliationStatus);
        Text(ws, r, 1, "Basis"); Text(ws, r, 2, d.BasisLabel); r++;
        Text(ws, r, 1, "Schedule id"); Text(ws, r, 2, d.ScheduleId?.ToString()); r++;
        Text(ws, r, 1, "Schedule version"); if (d.ScheduleVersion is { } v) ws.Cell(r, 2).Value = v; r++;
        Text(ws, r, 1, "Effective date"); DateCell(ws, r, 2, d.EffectiveDate); r++;
        Text(ws, r, 1, "Fingerprint"); Text(ws, r, 2, d.Fingerprint); r += 2;

        HeaderRow(ws, r, ["Instalment", "Due date", "Opening principal", "Principal", "Interest", "Charges", "Total due", "Paid", "Outstanding", "Status", "Closing principal"]);
        var first = ++r;
        foreach (var l in d.Lines)
        {
            ws.Cell(r, 1).Value = l.Instalment;
            DateCell(ws, r, 2, l.DueDate);
            if (l.OpeningPrincipal is { } o) ws.Cell(r, 3).Value = o;
            ws.Cell(r, 4).Value = l.PrincipalDue;
            ws.Cell(r, 5).Value = l.InterestDue;
            ws.Cell(r, 6).Value = l.ChargesDue;
            ws.Cell(r, 7).Value = l.TotalDue;
            ws.Cell(r, 8).Value = l.Paid;
            ws.Cell(r, 9).Value = l.Outstanding;
            Text(ws, r, 10, l.Status);
            if (l.ClosingPrincipal is { } c) ws.Cell(r, 11).Value = c;
            r++;
        }
        Text(ws, r, 1, "Total");
        ws.Cell(r, 4).Value = d.TotalPrincipal;
        ws.Cell(r, 5).Value = d.TotalInterest;
        ws.Cell(r, 6).Value = d.TotalCharges;
        ws.Cell(r, 7).Value = d.TotalDue;
        ws.Range(r, 1, r, 11).Style.Font.Bold = true;
        ws.Range(first, 3, r, 9).Style.NumberFormat.Format = ExcelMoney;
        ws.Range(first, 11, r, 11).Style.NumberFormat.Format = ExcelMoney;
        r += 2;
        Text(ws, r, 1, "Notes"); Text(ws, r, 2, d.Notes);
        Widths(ws, [12, 12, 18, 16, 14, 12, 16, 14, 14, 12, 18]);
        return Save(wb);
    }

    private static int Heading(IXLWorksheet ws, FacStatementHeaderDto h, string? reference, DateTime generated, DateTime? asOf, string status)
    {
        Text(ws, 1, 1, h.BankName); ws.Cell(1, 1).Style.Font.Bold = true; ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(1, 1).Style.Font.FontColor = XLColor.FromHtml(Primary);
        Text(ws, 2, 1, h.Title);
        var r = 3;
        foreach (var (label, value) in new[]
                 {
                     ("Reference", reference), ("Borrower", h.BorrowerName), ("Borrower id", h.BorrowerIdMasked), ("Facility", h.FacilityReference),
                     ("Case", h.CaseReference), ("Loan account", h.LoanAccountMasked), ("Product", h.Product), ("Programme", h.Programme),
                     ("Season", h.Season), ("Currency", h.Currency), ("Reconciliation status", status),
                 })
        {
            Text(ws, r, 1, label); Text(ws, r, 2, value); ws.Cell(r, 1).Style.Font.Bold = true; r++;
        }
        Text(ws, r, 1, "Generated (UTC)"); ws.Cell(r, 1).Style.Font.Bold = true; ws.Cell(r, 2).Value = generated;
        ws.Cell(r, 2).Style.DateFormat.Format = "yyyy-mm-dd hh:mm"; r++;
        Text(ws, r, 1, "Data as of (UTC)"); ws.Cell(r, 1).Style.Font.Bold = true;
        if (asOf is { } a) { ws.Cell(r, 2).Value = a; ws.Cell(r, 2).Style.DateFormat.Format = "yyyy-mm-dd hh:mm"; }
        else Text(ws, r, 2, "not available");
        return r + 1;
    }

    private static int PositionRows(IXLWorksheet ws, int r, string title, FacStatementPositionDto p)
    {
        Text(ws, r, 1, title); ws.Cell(r, 1).Style.Font.Bold = true; r++;
        foreach (var (label, value) in new[] { ("Principal", p.Principal), ("Interest", p.Interest), ("Fees", p.Fees), ("Penalties", p.Penalties),
                     ("Total obligation", p.Total), ("Unapplied funds", p.Unapplied) })
        {
            Text(ws, r, 1, label); Money(ws, r, 2, value); r++;
        }
        return r + 1;
    }

    private static void HeaderRow(IXLWorksheet ws, int r, string[] headers)
    {
        for (var c = 0; c < headers.Length; c++)
        {
            var cell = ws.Cell(r, c + 1);
            cell.Value = FacExportSafety.ExcelText(headers[c]);
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml(Primary);
        }
    }

    /// <summary>Every text cell goes through the formula guard.</summary>
    private static void Text(IXLWorksheet ws, int r, int c, string? value) => ws.Cell(r, c).Value = FacExportSafety.ExcelText(value);

    private static void Money(IXLWorksheet ws, int r, int c, decimal value)
    {
        ws.Cell(r, c).Value = value;
        ws.Cell(r, c).Style.NumberFormat.Format = ExcelMoney;
    }

    private static void DateCell(IXLWorksheet ws, int r, int c, DateOnly? d)
    {
        if (d is not { } v) return;
        ws.Cell(r, c).Value = v.ToDateTime(TimeOnly.MinValue);
        ws.Cell(r, c).Style.DateFormat.Format = ExcelDateFormat;
    }

    private static void Widths(IXLWorksheet ws, double[] widths)
    {
        for (var i = 0; i < widths.Length; i++) ws.Column(i + 1).Width = widths[i];
    }

    private static byte[] Save(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
