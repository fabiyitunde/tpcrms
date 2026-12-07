using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace CRMS.Infrastructure.Documents;

/// <summary>The "Indicative / Not booked" banner at the top of a pre-booking document (CRMS-LR-004 BR-001).
/// Prints nothing when the notice is null (the IndicativePreviewMarking switch off).</summary>
internal static class IndicativeBanner
{
    public static void Add(ColumnDescriptor col, string? notice)
    {
        if (string.IsNullOrWhiteSpace(notice))
            return;
        col.Item().PaddingBottom(10).Border(1.5f).BorderColor(Colors.Orange.Darken2).Background(Colors.Orange.Lighten5)
            .Padding(8).Text(notice).FontSize(9).Bold().FontColor(Colors.Orange.Darken4);
    }
}
