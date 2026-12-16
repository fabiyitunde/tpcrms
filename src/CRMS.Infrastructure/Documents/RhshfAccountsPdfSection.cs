using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CRMS.Infrastructure.Documents;

/// <summary>
/// The FAC's audited accounts as the bank analyses them, laid out for a PDF: the years side by side
/// with the pro forma column, then where each year came from and who signed the accounts. One routine
/// for the standalone Financial Analysis report and the Loan Pack, so the two always agree.
/// </summary>
internal static class RhshfAccountsPdfSection
{
    public static void Compose(ColumnDescriptor col, RhshfAccountsAnalysisDto a, string ccy)
    {
        var years = a.Years;
        var counted = years.Count(y => y.Status != "Rejected");
        col.Item().Text(
                $"{counted} of the {a.YearsRequired} years the bank asks for, keyed in from the FAC's audited accounts. "
                + $"The pro forma column adds the requested {ccy} {a.RequestedLoan:N0} ({a.RequestedLoanBasis}) to the latest year.")
            .FontSize(8).FontColor(Colors.Grey.Darken2);

        if (years.Count == 0)
        {
            col.Item().PaddingTop(3).Text("No years have been entered from the audited accounts.")
                .FontSize(8).Italic().FontColor(Colors.Grey.Darken1);
            return;
        }

        var proForma = a.ProForma;
        col.Item().Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.RelativeColumn(2.4f);
                foreach (var _ in years) c.RelativeColumn(1.5f);
                if (proForma is not null) c.RelativeColumn(1.6f);
            });

            table.Header(h =>
            {
                Th(h.Cell(), ccy, left: true);
                foreach (var y in years)
                    Th(h.Cell(), $"{y.Year.FinancialYear}{(y.Status == "Verified" ? "" : $" ({Status(y.Status)})")}");
                if (proForma is not null)
                    Th(h.Cell(), $"Pro forma {a.ProFormaYear}");
            });

            void Row(string label, Func<RhshfAccountsYearDto, string> value, string? pro = null)
            {
                Td(table, label, left: true);
                foreach (var y in years) Td(table, value(y));
                if (proForma is not null) Td(table, pro ?? "", shaded: true);
            }

            void Ratio(string label, Func<RhshfAccountsYearDto, string> value, Func<RhshfAccountsYearDto, bool?> passes,
                string? pro = null, bool? proPasses = null)
            {
                Td(table, label, left: true);
                foreach (var y in years) Td(table, WithFlag(value(y), passes(y)));
                if (proForma is not null) Td(table, pro is null ? "" : WithFlag(pro, proPasses), shaded: true);
            }

            Row("Turnover / revenue", y => Money(y.Year.Turnover));
            Row("Growth on the year before", y => y.TurnoverGrowthPercent is { } g ? $"{(g >= 0 ? "+" : "")}{g:0.0}%" : "—");
            Row("Profit before tax", y => Money(y.Year.ProfitBeforeTax));
            Row("Profit after tax", y => Money(y.Year.ProfitAfterTax));
            Row("Total assets", y => Money(y.Year.TotalAssets));
            Row("Total liabilities", y => Money(y.Year.AdjustedLiabilities), Money(proForma?.TotalLiabilities));
            Row("Net worth", y => Money(y.Year.NetWorth), Money(proForma?.NetWorth));
            Row("Paid-up share capital", y => Money(y.Year.PaidUpCapital));
            Row("Total debt", y => Money(y.Year.TotalDebt), Money(proForma?.TotalDebt));
            Ratio($"Current ratio (at least {a.PassMarks.MinCurrentRatio:0.##})", y => Times(y.Year.CurrentRatio), y => y.CurrentRatioPasses);
            Ratio($"Quick ratio (at least {a.PassMarks.MinQuickRatio:0.##})", y => Times(y.Year.QuickRatio), y => y.QuickRatioPasses);
            Ratio($"Net margin (above {a.PassMarks.MinNetMarginPercent:0.##}%)", y => Percent(y.Year.NetMarginPercent), y => y.NetMarginPasses);
            Ratio($"Gearing (at most {a.PassMarks.MaxGearing:0.##})", y => Times(y.Year.Gearing), y => y.GearingPasses,
                Times(proForma?.Gearing), a.ProFormaGearingPasses);
            Row("Interest cover", y => Times(y.Year.InterestCover));
        });

        col.Item().Text(
                "Total debt is bank loans, overdrafts, leases and directors' loans; a directors' loan subordinated to the bank "
                + "counts as equity. Gearing is total debt ÷ net worth. Net margin is profit after tax ÷ turnover. "
                + "A ratio marked FAIL is below the bank's pass mark; it does not decline the case on its own.")
            .FontSize(7).Italic().FontColor(Colors.Grey.Darken1);

        foreach (var y in years)
        {
            col.Item().EnsureSpace(90).Column(sec =>
            {
                sec.Spacing(4);
                sec.Item().PaddingTop(4).Text(
                        $"{y.Year.FinancialYear}{(y.Year.YearEndDate is { Length: > 0 } end ? $" (year to {end})" : "")}: "
                        + $"{(y.IsAuditedAccounts ? "from the audited accounts" : "from the Excel template")}, {Status(y.Status).ToLowerInvariant()}")
                    .SemiBold().FontSize(9);

                var rows = new List<(string, string)> { ("Source", y.SourceFileName ?? "—") };
                if (y.IsAuditedAccounts)
                {
                    rows.Add(("Audit firm", y.AuditorFirm ?? "—"));
                    rows.Add(("Signing partner", y.AuditorPartner ?? "—"));
                    rows.Add(("FRC number", y.AuditorFrcNumber ?? "—"));
                    rows.Add(("Date signed", y.AuditDate ?? "—"));
                    rows.Add(("Opinion", y.AuditOpinion ?? "—"));
                    rows.Add(("Signature and stamp", y.AuditorSignatureSeen ? "Seen on the accounts" : "Not confirmed"));
                }
                rows.Add(("Entered", $"{y.EnteredByName ?? "—"}, {Wat(y.EnteredAt):dd MMM yyyy}"));
                rows.Add(("Verified", y.VerifiedAt is { } at ? $"{y.VerifiedByName ?? "—"}, {Wat(at):dd MMM yyyy}" : "Not yet"));
                sec.Item().Element(c => KeyValues(c, rows));

                if (RhshfAccountsYear.IsModifiedOpinion(y.AuditOpinion))
                    Warning(sec, "The auditor did not give a clean opinion on these accounts.");
                if (y.Year.IsOutOfBalance)
                    Warning(sec, $"Assets less liabilities is {ccy} {(y.Year.TotalAssets - y.Year.TotalLiabilities):N0}, "
                                 + $"but the accounts state equity of {ccy} {y.Year.EquityPerAccounts:N0}.");
                if (y.Status is "Draft" or "PendingReview" && y.VerificationGaps.Count > 0)
                    Warning(sec, $"Not yet verifiable: missing {string.Join(", ", y.VerificationGaps)}.");
                if (!string.IsNullOrWhiteSpace(y.RejectionReason))
                    Warning(sec, $"Rejected: {y.RejectionReason}");
            });
        }
    }

    private static string Status(string status) => status == "PendingReview" ? "Pending" : status;

    private static string Money(decimal? v) => v is { } x ? x.ToString("N0") : "—";
    private static string Times(decimal? v) => v is { } x ? $"{x:0.00}x" : "—";
    private static string Percent(decimal? v) => v is { } x ? $"{x:0.0}%" : "—";
    private static string WithFlag(string value, bool? passes) =>
        passes is { } p && value != "—" ? $"{value}  {(p ? "PASS" : "FAIL")}" : value;

    // The server runs on UTC; the bank reads West Africa Time, which has no daylight saving.
    private static DateTime Wat(DateTime utc) => (utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc) + TimeSpan.FromHours(1);

    private static void Warning(ColumnDescriptor col, string text) =>
        col.Item().Background(Color.FromHex("#fffbeb")).Padding(4).Text(text).FontSize(8).FontColor(Color.FromHex("#92400e"));

    private static void Th(IContainer cell, string text, bool left = false)
    {
        cell = cell.Background(Color.FromHex(BoaBrand.Primary)).Padding(4);
        if (!left) cell = cell.AlignRight();
        cell.Text(text).SemiBold().FontSize(7.5f).FontColor(Colors.White);
    }

    private static void Td(TableDescriptor table, string text, bool left = false, bool shaded = false)
    {
        // The shading goes on before the padding, so it fills the cell rather than sitting inside it
        // as a bar.
        IContainer cell = table.Cell();
        if (shaded) cell = cell.Background(Color.FromHex(BoaBrand.PanelGreen));
        cell = cell.BorderBottom(0.5f).BorderColor(Color.FromHex(BoaBrand.MediumGray)).Padding(4);
        if (!left) cell = cell.AlignRight();
        var t = cell.Text(text).FontSize(7.5f);
        if (text.EndsWith("FAIL")) t.FontColor(Color.FromHex("#b91c1c"));
    }

    private static void KeyValues(IContainer container, IReadOnlyList<(string Label, string Value)> rows) =>
        container.Table(table =>
        {
            table.ColumnsDefinition(c => { c.RelativeColumn(1.2f); c.RelativeColumn(2); c.RelativeColumn(1.2f); c.RelativeColumn(2); });
            for (var i = 0; i < rows.Count; i += 2)
            {
                Kv(table, rows[i]);
                if (i + 1 < rows.Count) Kv(table, rows[i + 1]);
                else { table.Cell(); table.Cell(); }
            }
        });

    private static void Kv(TableDescriptor table, (string Label, string Value) row)
    {
        table.Cell().PaddingVertical(2).Text(row.Label).FontSize(8).FontColor(Colors.Grey.Darken1);
        table.Cell().PaddingVertical(2).Text(row.Value).FontSize(8.5f);
    }
}
