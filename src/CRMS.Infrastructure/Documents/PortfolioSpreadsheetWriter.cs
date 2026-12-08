using ClosedXML.Excel;
using CRMS.Application.Portfolio;

namespace CRMS.Infrastructure.Documents;

/// <summary>
/// Writes a portfolio report as an Excel workbook (CRMS-LR-017 exports): the table on its own sheet, and an "About" sheet with the snapshot,
/// as-of date, when the figures were read, their source, the policy, the filters and whether identifiers are masked. Every text cell goes
/// through the formula guard, so nothing a borrower typed can run as a formula; numbers and dates are written as numbers and dates.
/// </summary>
public sealed class PortfolioSpreadsheetWriter : IPortfolioSpreadsheetWriter
{
    public byte[] Write(PortfolioTable table)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(Sheet(table.Title));
        for (var c = 0; c < table.Headers.Count; c++)
        {
            var cell = ws.Cell(1, c + 1);
            Text(cell, table.Headers[c]);
            cell.Style.Font.Bold = true;
        }
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            for (var c = 0; c < row.Length; c++)
                Set(ws.Cell(r + 2, c + 1), row[c]);
        }
        ws.SheetView.FreezeRows(1);

        var about = wb.Worksheets.Add("About");
        for (var i = 0; i < table.About.Count; i++)
        {
            Text(about.Cell(i + 1, 1), table.About[i].Label);
            about.Cell(i + 1, 1).Style.Font.Bold = true;
            Text(about.Cell(i + 1, 2), table.About[i].Value);
        }
        about.Column(1).Width = 45;
        about.Column(2).Width = 80;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void Set(IXLCell cell, object? value)
    {
        switch (value)
        {
            case null: break;
            case decimal d: cell.SetValue(d); cell.Style.NumberFormat.Format = "#,##0.00"; break;
            case int i: cell.SetValue(i); break;
            case long l: cell.SetValue(l); break;
            case bool b: cell.SetValue(b ? "Yes" : "No"); break;
            case DateOnly d: cell.SetValue(d.ToDateTime(TimeOnly.MinValue)); cell.Style.DateFormat.Format = "dd/mm/yyyy"; break;
            case DateTime t: cell.SetValue(t); cell.Style.DateFormat.Format = "dd/mm/yyyy hh:mm"; break;
            default: Text(cell, value.ToString()); break;
        }
    }


    /// <summary>Text is always stored as text. One a spreadsheet would read as a formula is kept as typed and marked with Excel's quote
    /// prefix (the leading apostrophe), so it shows as typed and is never evaluated.</summary>
    private static void Text(IXLCell cell, string? text)
    {
        var value = text ?? "";
        cell.SetValue(value);
        if (PortfolioCells.Safe(value) != value)
            cell.Style.IncludeQuotePrefix = true;
    }
    private static string Sheet(string title) => string.IsNullOrWhiteSpace(title) ? "Report" : title.Length > 31 ? title[..31] : title;
}
