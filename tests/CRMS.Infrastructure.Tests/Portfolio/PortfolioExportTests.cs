using System.Security.Cryptography;
using System.Text;
using ClosedXML.Excel;
using CRMS.Application.Portfolio;
using CRMS.Domain.Aggregates.Portfolio;
using CRMS.Domain.Enums;
using static CRMS.Infrastructure.Tests.Portfolio.PortfolioHarness;

namespace CRMS.Infrastructure.Tests.Portfolio;

/// <summary>CRMS-LR-017 exports (§14, DOD-12): portfolio, arrears and recovery reports in CSV and Excel, made in the background from one
/// snapshot, with where their figures came from, masked to the reader, and safe to open.</summary>
public class PortfolioExportTests
{
    [Fact]
    public async Task DOD_12_the_portfolio_arrears_and_recovery_reports_export_as_csv_and_excel_with_their_provenance()
    {
        var h = new PortfolioHarness(nameof(DOD_12_the_portfolio_arrears_and_recovery_reports_export_as_csv_and_excel_with_their_provenance));
        var f = h.Facility("X-1", 2_000_000m, 2_000_000m, borrowerName: "=HYPERLINK(\"http://x\")", borrowerId: "FAC-99887766");
        var g = h.Facility("X-2", 1_000_000m, 1_000_000m);
        h.Disbursement(f, 2_000_000m, new DateOnly(2026, 9, 1));
        h.Repayment(f, 100_000m, new DateOnly(2026, 12, 2), RepaymentChannel.Teller);
        h.Balance(f, 1_900_000m, schedule: [Line(1, Today.AddDays(-40), 200_000m, paid: 100_000m)], repaid: 100_000m);
        h.Balance(g, 1_000_000m, schedule: [Line(1, Today.AddDays(20), 200_000m)]);
        await h.SnapshotAsync();

        var csv = await h.Ok(h.Exports.RequestAsync(PortfolioExportKind.Portfolio, PortfolioExportFormat.Csv, PortfolioFilterInput.None, Exec, "MD"));
        var arrears = await h.Ok(h.Exports.RequestAsync(PortfolioExportKind.Arrears, PortfolioExportFormat.Excel, PortfolioFilterInput.None, Exec, "MD"));
        var recovery = await h.Ok(h.Exports.RequestAsync(PortfolioExportKind.Recovery, PortfolioExportFormat.Csv, PortfolioFilterInput.None, Risk, "Risk"));
        Assert.Equal("Pending", csv.Status);
        Assert.True(csv.Masked);                       // the executive's export masks identifiers
        Assert.False(recovery.Masked);

        Assert.Equal(3, await h.Exports.ProcessPendingAsync());

        var portfolioFile = await h.Ok(h.Exports.DownloadAsync(csv.Id, Exec, "MD"));
        var text = Encoding.UTF8.GetString(portfolioFile.Content);
        Assert.Equal("text/csv", portfolioFile.ContentType);
        Assert.Contains("PS-20261207-1", text);
        Assert.Contains("'=HYPERLINK", text);          // the formula guard
        Assert.DoesNotContain("FAC-99887766", text);
        Assert.Contains("********7766", text);
        Assert.Contains("1900000.00", text);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(portfolioFile.Content)).ToLowerInvariant(), portfolioFile.Sha256);

        var arrearsFile = await h.Ok(h.Exports.DownloadAsync(arrears.Id, Exec, "MD"));
        using var wb = new XLWorkbook(new MemoryStream(arrearsFile.Content));
        var sheet = wb.Worksheet("Arrears");
        Assert.Equal("X-1", sheet.Cell(2, 3).GetString());              // only the facility in arrears
        Assert.True(sheet.Cell(3, 3).IsEmpty());
        Assert.False(sheet.Cell(2, 13).HasFormula);                        // the formula guard: text, never a formula
        Assert.True(sheet.Cell(2, 13).Style.IncludeQuotePrefix);
        Assert.True(sheet.Cell(2, 13).Value.IsText);
        Assert.Equal("=HYPERLINK(\"http://x\")", sheet.Cell(2, 13).GetString());
        Assert.Equal(1_900_000m, sheet.Cell(2, 23).GetValue<decimal>());  // a number, not text
        var about = wb.Worksheet("About");
        Assert.Contains(about.RangeUsed()!.CellsUsed(), c => c.GetString() == "PS-20261207-1");
        Assert.Contains(about.RangeUsed()!.CellsUsed(), c => c.GetString().Contains("Core banking"));

        var recoveryText = Encoding.UTF8.GetString((await h.Ok(h.Exports.DownloadAsync(recovery.Id, Risk, "Risk"))).Content);
        Assert.Contains("Net recovered", recoveryText);
        Assert.Contains("100000.00", recoveryText);
        Assert.Contains("FAC-99887766", recoveryText);   // a risk manager sees identifiers in full
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+234", "'+234")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tx", "'\tx")]
    [InlineData("Plain name", "Plain name")]
    public void DOD_12_text_a_spreadsheet_would_run_as_a_formula_is_written_as_text(string input, string expected) =>
        Assert.Equal(expected, PortfolioCells.Safe(input));

    [Fact]
    public async Task DOD_12_an_export_names_its_programme_filter_and_holds_only_those_rows()
    {
        var h = new PortfolioHarness(nameof(DOD_12_an_export_names_its_programme_filter_and_holds_only_those_rows));
        var a = h.Facility("Y-1", 1_000_000m, 1_000_000m);
        var b = h.Facility("Y-2", 1_000_000m, 1_000_000m, programme: "NAMP", track: FacilityTrack.Namp, type: FacilityBorrowerType.Individual);
        h.Balance(a, 1_000_000m);
        h.Balance(b, 1_000_000m);
        await h.SnapshotAsync();

        var x = await h.Ok(h.Exports.RequestAsync(PortfolioExportKind.Portfolio, PortfolioExportFormat.Csv, new PortfolioFilterInput(Programme: "NAMP"), Risk, "Risk"));
        await h.Exports.ProcessPendingAsync();
        var lines = Encoding.UTF8.GetString((await h.Ok(h.Exports.DownloadAsync(x.Id, Risk, "Risk"))).Content).Trim().Split('\n');

        Assert.Equal(2, lines.Length);
        Assert.Contains("Y-2", lines[1]);
        Assert.Equal(1, h.Db.PortfolioExports.Single().RowCount);
    }
}
