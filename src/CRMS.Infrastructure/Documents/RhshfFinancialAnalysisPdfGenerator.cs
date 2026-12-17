using CRMS.Application.Rhshf.Interfaces;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CRMS.Infrastructure.Documents;

/// <summary>The RH-SHF Financial Analysis report (see IRhshfFinancialAnalysisPdfGenerator). The body is
/// the same section the Loan Pack prints, so the two cannot disagree.</summary>
public class RhshfFinancialAnalysisPdfGenerator : IRhshfFinancialAnalysisPdfGenerator
{
    public Task<byte[]> GenerateAsync(RhshfFinancialAnalysisReportData data, CancellationToken ct = default)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var ccy = string.IsNullOrWhiteSpace(data.Currency) ? "NGN" : data.Currency;

        var document = Document.Create(container =>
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
                            t.Item().Text(data.BankName.ToUpperInvariant()).Bold().FontSize(14).FontColor(Color.FromHex(BoaBrand.Primary));
                            t.Item().Text("RH-SHF Financial Analysis — Audited Accounts").FontSize(10).SemiBold().FontColor(Color.FromHex(BoaBrand.Accent));
                            t.Item().Text("Renewed Hope – Smallholder Farmer Input Financing").FontSize(8).Italic().FontColor(Colors.Grey.Darken1);
                        });
                        row.ConstantItem(150).AlignRight().Column(t =>
                        {
                            t.Item().AlignRight().Text(data.Reference).Bold().FontSize(11);
                            t.Item().AlignRight().Text($"Generated {data.GeneratedAt.ToUniversalTime().AddHours(1):dd MMM yyyy HH:mm}")
                                .FontSize(8).FontColor(Colors.Grey.Darken1);
                        });
                    });
                    col.Item().PaddingTop(8).LineHorizontal(1.5f).LineColor(Color.FromHex(BoaBrand.Primary));
                });

                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(10);
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c => { c.RelativeColumn(1.2f); c.RelativeColumn(2); c.RelativeColumn(1.2f); c.RelativeColumn(2); });
                        void Kv(string label, string value)
                        {
                            table.Cell().PaddingVertical(2).Text(label).FontSize(8).FontColor(Colors.Grey.Darken1);
                            table.Cell().PaddingVertical(2).Text(value).FontSize(9);
                        }
                        Kv("FAC", data.CompanyName);
                        Kv("RC number", string.IsNullOrWhiteSpace(data.RcNumber) ? "—" : data.RcNumber);
                        Kv("Programme", string.IsNullOrWhiteSpace(data.ProgrammeName) ? "—" : data.ProgrammeName);
                        Kv("Session", string.IsNullOrWhiteSpace(data.SessionName) ? "—" : data.SessionName);
                        Kv("Loan in the pro forma", $"{ccy} {data.Accounts.RequestedLoan:N2} ({data.Accounts.RequestedLoanBasis})");
                        Kv("Prepared by", data.GeneratedBy);
                    });
                    col.Item().Column(c =>
                    {
                        c.Item().Text("Audited Accounts").Bold().FontSize(11).FontColor(Color.FromHex(BoaBrand.Primary));
                        c.Item().PaddingTop(2).LineHorizontal(0.75f).LineColor(Color.FromHex(BoaBrand.Subtle));
                    });
                    RhshfAccountsPdfSection.Compose(col, data.Accounts, ccy);
                });

                page.Footer().AlignCenter().Text(text =>
                {
                    text.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
                    text.Span($"RH-SHF Financial Analysis — {data.Reference}   ·   Page ");
                    text.CurrentPageNumber();
                    text.Span(" of ");
                    text.TotalPages();
                });
            });
        });

        return Task.FromResult(document.GeneratePdf());
    }
}
