using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;

namespace CRMS.Application.Common;

/// <summary>
/// CRMS-LR-004 BR-001: a schedule worked out before a loan is booked is a preview, and says so. With the
/// IndicativePreviewMarking financial switch on, every such preview the CRMS issues (offer letters, Key Facts
/// Statements, schedule downloads, the NAMP portal's offer figures) carries this marking; off, previews keep
/// their wording. Only core banking's schedule of a booked loan is ever the loan's schedule.
/// </summary>
public static class IndicativePreview
{
    public const string Label = "Indicative / Not booked";

    public const string Notice =
        "INDICATIVE / NOT BOOKED. This repayment schedule is a preview worked out before the loan is booked. " +
        "The schedule that applies is the one core banking holds once the loan is booked and disbursed.";

    /// <summary>What the portal is told the figures are: INDICATIVE_NOT_BOOKED while the switch is on, else null.</summary>
    public const string PortalBasis = "INDICATIVE_NOT_BOOKED";

    public static async Task<bool> OnAsync(IFinancialSwitches? switches, CancellationToken ct) =>
        await switches.SwitchedOnAsync(FinancialSwitchNames.IndicativePreviewMarking, ct);

    /// <summary>The notice to print, or null when the switch is off.</summary>
    public static async Task<string?> NoticeAsync(IFinancialSwitches? switches, CancellationToken ct) =>
        await OnAsync(switches, ct) ? Notice : null;
}
