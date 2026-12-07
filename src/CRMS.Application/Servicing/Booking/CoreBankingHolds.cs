using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Servicing.Booking;

/// <summary>What core banking's command log came to for a write it held for its own checker.</summary>
public enum CoreBankingHoldVerdict
{
    /// <summary>Nothing to change: the log could not settle it either way (or it ran and the loan read-back is what counts it).</summary>
    Unchanged,
    /// <summary>Still waiting for core banking's checker.</summary>
    StillHeld,
    /// <summary>Core banking's checker rejected or deleted it: it never ran.</summary>
    Refused,
    /// <summary>The command log could not be read; nothing was concluded.</summary>
    LogUnavailable,
}

/// <summary>
/// Reads core banking's own maker-checker log (CRMS-LR-003 BI-06 follow-up) for a drawdown core banking holds, or an
/// unclear one that turns out to be held: still waiting there, it stays waiting with its age; rejected or deleted there,
/// it never ran, so the drawdown has failed and its share of the limit is free. Called only after a loan read-back that
/// did not show the drawdown, so approved-and-run is always counted by the read-back, never by the log.
/// </summary>
public static class CoreBankingHolds
{
    public static async Task<(CoreBankingHoldVerdict Verdict, string Detail)> SettleDrawdownAsync(IFineractDirectService cbs, CreditFacility facility,
        FacilityDrawdown d, CancellationToken ct)
    {
        if (facility.CbsLoanId is not { } loanId
            || d.Status is not (FacilityDrawdownStatus.AwaitingCoreBankingApproval or FacilityDrawdownStatus.PendingReconciliation))
            return (CoreBankingHoldVerdict.Unchanged, "");
        var log = await cbs.GetLoanCommandLogAsync(loanId, ct: ct);
        if (log.IsFailure)
            return (CoreBankingHoldVerdict.LogUnavailable, $"Core banking's approval queue could not be read ({log.Error}); nothing was concluded.");

        var (outcome, command) = FineractHeldCommands.Find(log.Value, d.ExternalId);
        switch (outcome)
        {
            case FineractHeldCommandOutcome.StillHeld:
            {
                var note = $"Core banking holds the disbursement for approval by a second user there (request {command!.Id}" +
                           (command.MadeOnUtc is { } made ? $", since {made:dd MMM yyyy HH:mm} UTC" : "") + ").";
                facility.ChangeDrawdown(d.Id, x => x.NoteHeldInCoreBanking(note));
                return (CoreBankingHoldVerdict.StillHeld, note);
            }
            case FineractHeldCommandOutcome.Rejected:
            {
                var note = $"Core banking's checker rejected the held disbursement (request {command!.Id}" +
                           (command.Checker is { Length: > 0 } who ? $", by {who}" : "") +
                           (command.CheckedOnUtc is { } on ? $" on {on:dd MMM yyyy HH:mm} UTC" : "") +
                           "), and the loan does not show it: it never ran. Its share of the limit is free again; it may be sent again under the same reference.";
                var r = facility.ChangeDrawdown(d.Id, x => x.MarkRefusedInCoreBanking(note));
                return r.IsSuccess ? (CoreBankingHoldVerdict.Refused, note) : (CoreBankingHoldVerdict.Unchanged, r.Error);
            }
            case FineractHeldCommandOutcome.NotInLog when d.Status == FacilityDrawdownStatus.AwaitingCoreBankingApproval && log.Value.Count == 0:
                // Core banking logs every write on a loan (its creation, approval, first disbursement), so an empty log means
                // the CRMS's core banking user cannot see this loan's commands, not that the parked one was deleted.
                return (CoreBankingHoldVerdict.Unchanged,
                    "Core banking's approval queue shows nothing at all for this loan, so whether the held disbursement was deleted cannot be told. " +
                    "Check it in core banking; the CRMS's core banking user may not see this loan's branch.");
            case FineractHeldCommandOutcome.NotInLog when d.Status == FacilityDrawdownStatus.AwaitingCoreBankingApproval:
            {
                // It was parked (core banking answered with a commandId), and the log no longer holds it: deleted there.
                const string note = "Core banking no longer holds the parked disbursement (its checker deleted it), and the loan does not show it: " +
                                    "it never ran. Its share of the limit is free again; it may be sent again under the same reference.";
                var r = facility.ChangeDrawdown(d.Id, x => x.MarkRefusedInCoreBanking(note));
                return r.IsSuccess ? (CoreBankingHoldVerdict.Refused, note) : (CoreBankingHoldVerdict.Unchanged, r.Error);
            }
            case FineractHeldCommandOutcome.Approved:
                return (CoreBankingHoldVerdict.Unchanged,
                    $"Core banking's checker approved the disbursement (request {command!.Id}), but the loan does not show it yet. Read it back again.");
            default:
                // An unclear answer with nothing in the log: only two people can conclude it never reached the loan.
                return (CoreBankingHoldVerdict.Unchanged, "");
        }
    }

    private static readonly string[] BookingSteps = ["APPROVE", "DISBURSE", "DISBURSETOSAVINGS"];

    /// <summary>
    /// What core banking's approval queue says about a booking that is not disbursed. With a loan: its approval or
    /// disbursement still held there (StillHeld), or the last one rejected or deleted there with nothing waiting (Refused:
    /// the loan stays, not disbursed, and booking again continues it). With no loan: the loan's creation still held there
    /// under the facility's reference (StillHeld, so it is never taken for "no loan"), or rejected there (Refused).
    /// Changes nothing; the caller records what it found.
    /// </summary>
    public static async Task<(CoreBankingHoldVerdict Verdict, string Detail, DateTime? HeldSinceUtc)> ReadBookingAsync(IFineractDirectService cbs,
        CreditFacility facility, long? loanId, CancellationToken ct)
    {
        var log = loanId is { } id
            ? await cbs.GetLoanCommandLogAsync(id, ct: ct)
            : await cbs.GetLoanCommandLogAsync(null, "CREATE", facility.CreatedAt, ct);
        if (log.IsFailure)
            return (CoreBankingHoldVerdict.LogUnavailable, $"Core banking's approval queue could not be read ({log.Error}).", null);

        if (loanId is null)
        {
            var (outcome, command) = FineractHeldCommands.Find(log.Value, facility.FacilityReference);
            return outcome switch
            {
                FineractHeldCommandOutcome.StillHeld => (CoreBankingHoldVerdict.StillHeld,
                    $"Core banking holds the loan's creation for approval by a second user there (request {command!.Id}).", command.MadeOnUtc),
                FineractHeldCommandOutcome.Rejected => (CoreBankingHoldVerdict.Refused,
                    $"Core banking's checker rejected the loan's creation (request {command!.Id}); no loan was created.", null),
                _ => (CoreBankingHoldVerdict.Unchanged, "", null),
            };
        }

        var steps = log.Value.Where(c => BookingSteps.Contains(c.ActionName, StringComparer.OrdinalIgnoreCase)).OrderByDescending(c => c.Id).ToList();
        var held = steps.FirstOrDefault(c => c.State == FineractCommandState.AwaitingApproval);
        if (held is not null)
            return (CoreBankingHoldVerdict.StillHeld,
                $"Core banking holds the loan's {held.ActionName.ToLowerInvariant()} step for approval by a second user there (request {held.Id}).",
                held.MadeOnUtc);
        if (steps.FirstOrDefault() is { State: FineractCommandState.Rejected } rejected)
            return (CoreBankingHoldVerdict.Refused,
                $"Core banking's checker rejected the loan's {rejected.ActionName.ToLowerInvariant()} step (request {rejected.Id}); it never ran.", null);
        return (CoreBankingHoldVerdict.Unchanged, "", null);
    }

    /// <summary>How long something has waited, as the dashboard shows it.</summary>
    public static string Age(DateTime sinceUtc, DateTime nowUtc)
    {
        var age = nowUtc - sinceUtc;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        return age.TotalDays >= 1 ? $"{(int)age.TotalDays} day{((int)age.TotalDays == 1 ? "" : "s")}"
            : age.TotalHours >= 1 ? $"{(int)age.TotalHours} hour{((int)age.TotalHours == 1 ? "" : "s")}"
            : $"{(int)age.TotalMinutes} min";
    }
}
