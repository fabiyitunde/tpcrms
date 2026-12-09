using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Certification;
using CRMS.Domain.Aggregates.Posting;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Posting;

public enum ActivationVerdictKind
{
    /// <summary>Every switch the posting needs is on and the posting is inside any pilot scope and limits.</summary>
    Allowed,
    /// <summary>At least one switch is off (not in shadow): the orchestrator's own switch check answers.</summary>
    Off,
    /// <summary>Every switch is on or in shadow, and at least one is in shadow: record, never send.</summary>
    Shadow,
    /// <summary>On, but the posting is outside a pilot's facilities or branches, or above its limits.</summary>
    OutsidePilot,
}

public sealed record ActivationVerdict(ActivationVerdictKind Kind, string? Reason = null, IReadOnlyList<string>? ShadowSwitches = null);

/// <summary>
/// The activation phases where money moves (CRMS-LR-020 §11): the posting orchestrator asks this, for each posting, what
/// the switches it needs say in their phase, pilot scope and limits. Shadow switches read off everywhere else; a pilot's
/// facility list, branches and limits are only known here, because only here are the facility and the amount known.
/// </summary>
public interface IActivationScope
{
    /// <param name="countToday">Whether to check the pilot's daily limit (when raising), or only its scope (when sending).</param>
    Task<ActivationVerdict> CheckAsync(FinancialPostingInstruction i, CreditFacility facility, bool countToday, CancellationToken ct = default);

    /// <summary>
    /// Claims, for each pilot switch with a daily limit, one of today's numbered slots for this posting (CRMS-LR-020 §11), before its
    /// instruction is raised. The database lets each number be taken once, so concurrent raises cannot exceed the limit. Null when every
    /// slot is held; otherwise why the posting cannot be raised.
    /// </summary>
    Task<string?> ClaimDailySlotsAsync(FinancialPostingInstruction i, CreditFacility facility, string actor, CancellationToken ct = default);

    /// <summary>Booking a programme facility under its adapter switch's phase, pilot scope and limits (CRMS-LR-019 with LR-020 §11).</summary>
    /// <param name="bookingsToday">Facilities of the programme booked today, for the pilot's daily limit; null not to check it.</param>
    Task<ActivationVerdict> CheckBookingAsync(CreditFacility facility, decimal principal, int? bookingsToday, CancellationToken ct = default);

    /// <summary>Records what would have been posted while in shadow, once per source transaction and type. Posts nothing.</summary>
    Task<ShadowPostingRecord> RecordShadowAsync(FinancialPostingInstruction i, CreditFacility facility, IReadOnlyList<string> shadowSwitches,
        string actor, CancellationToken ct = default);
}

public class ActivationScope : IActivationScope
{
    private readonly IFinancialSwitchRepository _switches;
    private readonly IServicingEnvironment _environment;
    private readonly IFinancialPostingRepository _postings;
    private readonly IPortfolioRepository? _portfolio;
    private readonly IReleaseCertificationRepository _certification;
    private readonly ILogger<ActivationScope>? _logger;
    private readonly TimeProvider _clock;

    public ActivationScope(IFinancialSwitchRepository switches, IServicingEnvironment environment, IFinancialPostingRepository postings,
        IReleaseCertificationRepository certification, IPortfolioRepository? portfolio = null, ILogger<ActivationScope>? logger = null,
        TimeProvider? clock = null)
    {
        _switches = switches;
        _environment = environment;
        _postings = postings;
        _certification = certification;
        _portfolio = portfolio;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// The programme adapter's own switch for a facility's programme (CRMS-LR-019): CpfRepaymentAdapterEnabled for CPF,
    /// NapeifpRepaymentAdapterEnabled for NAPEIFP; null for a programme with no adapter switch of its own. Its phase, pilot scope and
    /// limits apply to every posting and every booking on that programme's facilities.
    /// </summary>
    public static string? AdapterSwitchFor(CreditFacility facility) => SwitchProgrammes.Of(facility) switch
    {
        SwitchProgrammes.Cpf => FinancialSwitchNames.CpfRepaymentAdapterEnabled,
        SwitchProgrammes.Napeifp => FinancialSwitchNames.NapeifpRepaymentAdapterEnabled,
        _ => null,
    };

    /// <summary>
    /// Booking or disbursing a programme facility (CRMS-LR-019 CPF-005, NAP-006) under its adapter switch's phase: in shadow nothing is
    /// booked (Shadow); in a pilot the facility must be in its facility list and branches, the principal within its per-posting limit and
    /// the day's bookings on the programme within its daily limit (OutsidePilot otherwise). Allowed for a facility with no adapter switch.
    /// </summary>
    public async Task<ActivationVerdict> CheckBookingAsync(CreditFacility facility, decimal principal, int? bookingsToday, CancellationToken ct = default)
    {
        if (AdapterSwitchFor(facility) is not { } name) return new(ActivationVerdictKind.Allowed);
        var sw = await _switches.FindStateAsync(name, ct);
        if (sw is null) return new(ActivationVerdictKind.Off);
        var env = _environment.Name;
        var programme = SwitchProgrammes.Of(facility);
        if (sw.IsShadowFor(env, programme, facility.ProductCode))
            return new(ActivationVerdictKind.Shadow,
                $"{FinancialSwitchNames.Find(name)?.Label ?? name} is in shadow: nothing is booked or disbursed in core banking.", [name]);
        if (!sw.AppliesTo(env, programme, facility.ProductCode)) return new(ActivationVerdictKind.Off);
        if (!sw.HasPilotLimits) return new(ActivationVerdictKind.Allowed);
        var why = sw.PilotRefusal(await BranchOfAsync(sw, facility, ct), facility.FacilityReference, principal, bookingsToday);
        return why is null ? new(ActivationVerdictKind.Allowed) : new(ActivationVerdictKind.OutsidePilot, why);
    }

    private async Task<IReadOnlyList<string?>> BranchOfAsync(FinancialSwitch sw, CreditFacility facility, CancellationToken ct) =>
        sw.BranchScope is not null && _portfolio is not null
        && (await _portfolio.GetSourceAttributesAsync([facility], ct)).TryGetValue(facility.Id, out var source)
            ? [source.BranchId?.ToString(), source.BranchName]
            : [];

    public async Task<ActivationVerdict> CheckAsync(FinancialPostingInstruction i, CreditFacility facility, bool countToday, CancellationToken ct = default)
    {
        var env = _environment.Name;
        var programme = SwitchProgrammes.Of(facility);
        var names = FinancialTransactionTypes.SwitchesFor(i.TransactionType, i.Component).ToList();
        // A CPF or NAPEIFP facility's postings also follow their adapter switch's phase, pilot scope and limits (CRMS-LR-019).
        if (AdapterSwitchFor(facility) is { } adapter && !names.Contains(adapter)) names.Add(adapter);
        var rows = new List<FinancialSwitch>();
        // Sequential: one DbContext.
        foreach (var name in names)
        {
            var sw = await _switches.FindStateAsync(name, ct);
            if (sw is null) return new(ActivationVerdictKind.Off);
            rows.Add(sw);
        }

        var shadow = rows.Where(s => s.IsShadowFor(env, programme, facility.ProductCode)).Select(s => s.Name).ToList();
        if (rows.Any(s => !s.AppliesTo(env, programme, facility.ProductCode) && !shadow.Contains(s.Name)))
            return new(ActivationVerdictKind.Off);
        if (shadow.Count > 0)
            return new(ActivationVerdictKind.Shadow, $"In shadow: {string.Join(", ", shadow.Select(n => FinancialSwitchNames.Find(n)?.Label ?? n))}.", shadow);

        foreach (var sw in rows.Where(s => s.HasPilotLimits))
        {
            var branch = await BranchOfAsync(sw, facility, ct);
            int? today = null;
            if (countToday && sw.MaxPostingsPerDay is not null)
            {
                var day = _clock.GetUtcNow().UtcDateTime.Date;
                if (sw.Name == AdapterSwitchFor(facility))
                    today = await _postings.CountRaisedOnTrackAsync(facility.Track, day, day.AddDays(1), ct);
                else
                {
                    var types = FinancialTransactionTypes.All.Where(r => r.Switches.Contains(sw.Name)
                            || (r.Type == FinancialTransactionType.MixedRepayment
                                && sw.Name is FinancialSwitchNames.CashRepaymentPostingEnabled or FinancialSwitchNames.GrainRepaymentPostingEnabled))
                        .Select(r => r.Type).ToList();
                    today = await _postings.CountRaisedAsync(types, day, day.AddDays(1), ct);
                }
            }
            if (today is { } counted)
                today = Math.Max(counted, await _certification.CountSlotsAsync(sw.Name, Today, ct));
            if (sw.PilotRefusal(branch, facility.FacilityReference, i.Amount, today) is { } why)
                return new(ActivationVerdictKind.OutsidePilot, why);
            // At send: a posting that holds none of its raise day's slots, on a day whose slots are all taken, was raised past the limit
            // (a race the database did not see, or a limit set after it was raised): it waits.
            if (!countToday && sw.MaxPostingsPerDay is { } perDay)
            {
                var raisedOn = DateOnly.FromDateTime(i.CreatedAt);
                if (!await _certification.HoldsSlotAsync(sw.Name, raisedOn, SlotKey(i), ct)
                    && await _certification.CountSlotsAsync(sw.Name, raisedOn, ct) >= perDay)
                    return new(ActivationVerdictKind.OutsidePilot,
                        $"The {FinancialSwitchNames.Find(sw.Name)?.Label ?? sw.Name} pilot's {perDay} posting(s) for {raisedOn:dd MMM yyyy} were taken by others.");
            }
        }
        return new(ActivationVerdictKind.Allowed);
    }

    private DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);

    /// <summary>The posting a pilot slot is held by: its source system, source transaction and type.</summary>
    public static string SlotKey(FinancialPostingInstruction i) => $"{i.SourceSystem}:{i.TransactionType}:{i.SourceTransactionId}";

    public async Task<string?> ClaimDailySlotsAsync(FinancialPostingInstruction i, CreditFacility facility, string actor, CancellationToken ct = default)
    {
        var names = FinancialTransactionTypes.SwitchesFor(i.TransactionType, i.Component).ToList();
        if (AdapterSwitchFor(facility) is { } adapter && !names.Contains(adapter)) names.Add(adapter);
        var key = SlotKey(i);
        foreach (var name in names)
        {
            var sw = await _switches.FindStateAsync(name, ct);
            if (sw is not { HasPilotLimits: true, MaxPostingsPerDay: { } perDay }) continue;
            var day = Today;
            if (await _certification.HoldsSlotAsync(name, day, key, ct)) continue;
            var label = FinancialSwitchNames.Find(name)?.Label ?? name;
            var claimed = false;
            // Each number is taken once (a unique index): losing a number to a concurrent raise means reading the count again.
            for (var attempt = 0; attempt < 5 && !claimed; attempt++)
            {
                var next = await _certification.CountSlotsAsync(name, day, ct) + 1;
                if (next > perDay) return $"The {label} pilot's limit of {perDay} posting(s) a day is reached.";
                claimed = await _certification.TryClaimSlotAsync(PilotDailySlot.Claim(name, day, next, key, actor, _clock.GetUtcNow().UtcDateTime), ct)
                          || await _certification.HoldsSlotAsync(name, day, key, ct);
            }
            if (!claimed) return $"The {label} pilot's postings for today were being taken at the same moment; try again.";
        }
        return null;
    }

    public async Task<ShadowPostingRecord> RecordShadowAsync(FinancialPostingInstruction i, CreditFacility facility, IReadOnlyList<string> shadowSwitches,
        string actor, CancellationToken ct = default)
    {
        var type = i.TransactionType.ToString();
        if (await _certification.FindShadowAsync(i.SourceSystem.ToString(), i.SourceTransactionId, type, ct) is { } existing)
            return existing;
        var record = ShadowPostingRecord.Record(i.SourceSystem.ToString(), i.SourceTransactionId, type, i.Rule.Code, facility.Id, facility.FacilityReference,
            SwitchProgrammes.Of(facility), facility.ProductCode, facility.CbsLoanId, i.Amount, i.Currency, i.ValueDate, i.ApprovalRequestId,
            shadowSwitches, _environment.Name, actor, _clock.GetUtcNow().UtcDateTime);
        await _certification.AddShadowAsync(record, ct);
        if (!await _certification.TrySaveAsync(ct))
        {
            // The unique key: the same source was recorded a moment ago.
            var winner = await _certification.FindShadowAsync(i.SourceSystem.ToString(), i.SourceTransactionId, type, ct);
            if (winner is not null) return winner;
        }
        _logger?.LogInformation("Shadow: {Code} {Amount} {Currency} on {Facility} recorded, not posted ({Switches})", i.Rule.Code, i.Amount,
            i.Currency, facility.FacilityReference, string.Join(",", shadowSwitches));
        return record;
    }
}
